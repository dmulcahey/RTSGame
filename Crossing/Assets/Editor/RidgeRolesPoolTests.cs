#if UNITY_INCLUDE_TESTS
#nullable enable
using System;
using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools.Constraints;
using Is = UnityEngine.TestTools.Constraints.Is;
using Object = UnityEngine.Object;

namespace Crossing.Editor
{
    public sealed class RidgeRolesPoolTests
    {
        [Test]
        public void RetainingAWarmFittingDoesNotAllocate()
        {
            var owner = new GameObject("Role pool test");
            try
            {
                using var roles = new RidgeRoles(owner.transform);
                int health = RidgeStats.Hits(Hull.Worker);
                var worker = new Contact { Id = 1, Kind = Hull.Worker, Health = health, Maximum = health, Sighting = 1 };
                var report = new DuelView { Units = new[] { worker } }.PairedView();
                roles.Begin(report,new RidgeMotion.ReportGroups());

                void Hold()
                {
                    roles.Add(worker,report.Own,Vector3.zero,Quaternion.identity,0,0);
                    roles.Draw();
                }

                // Warm the fitting, its ID lookup and both publication orders.
                Hold();
                Hold();
                Hold();
                Assert.That(roles.DamagePoint(report,worker).HasValue);
                // The constraint can report zero if its recorder is unavailable.
                Assert.That(() => GC.KeepAlive(new byte[256]),Is.AllocatingGCMemory());
                Assert.That(() =>
                {
                    for (int i=0;i<32;i++) Hold();
                },Is.Not.AllocatingGCMemory());
                Assert.That(roles.DamagePoint(report,worker).HasValue);
            }
            finally { Object.DestroyImmediate(owner); }
        }

        // Staged render-reader control. A full draw batch moves through
        // both lookup paths, a lost slot, pool reuse and a viewer reversal.
        [Test]
        public void ReorderedFittingsStayWithThePresentedWorker()
        {
            var owner = new GameObject("Dense fitting order");
            try
            {
                using var roles = new RidgeRoles(owner.transform);
                var groups = new RidgeMotion.ReportGroups();
                int count = RidgeCapacity.Render.DrawBatch;
                var workers = new Contact[count];
                var decks = new Vector4[count];
                var marks = new Vector3?[count];
                for (int i=0;i<count;i++)
                    workers[i]=new Contact { Id=count+i,Kind=Hull.Worker,Sighting=1,Health=1,Maximum=1,
                        WorldScale=true,AmmoPack=i==0 ? 1 : 0 };
                var report = new DuelView { Layout=RidgeMap.Reference.AtScale(),Units=workers }.PairedView();
                Vector4 Add(int i) => roles.Add(workers[i],Side.Custodians,Vector3.right*i,
                    Quaternion.identity,i,1);
                void Present(bool reverse=false,bool cold=false)
                {
                    roles.Begin(report,groups);
                    for (int row=0;row<count;row++)
                    {
                        int i=reverse ? count-1-row : row;
                        var deck=Add(i);
                        if (cold) decks[i]=deck;
                        else Assert.AreEqual(decks[i],deck,"Serial gait changed at "+i);
                    }
                    // The pending order must reject a second binding even
                    // when the original contact changed slots.
                    Assert.Throws<ArgumentException>(() => Add(0));
                    Assert.IsFalse(roles.DamagePoint(report,workers[0]).HasValue,"Read a partial sample");
                    roles.Draw();
                    for (int i=0;i<count;i++)
                    {
                        var mark=roles.DamagePoint(report,workers[i]);
                        Assert.IsTrue(mark.HasValue);
                        if (cold) marks[i]=mark;
                        else Assert.AreEqual(marks[i],mark,"Equipment moved to a different worker at "+i);
                    }
                    int active=Array.FindAll(owner.GetComponentsInChildren<LODGroup>(),
                        group => group.name=="QuayReel" && group.transform.parent.name=="Load").Length;
                    Assert.AreEqual(report.Seat==0 ? 1 : 0,active);
                    Assert.AreEqual(report.Seat==0,roles.SupplySocket(report,workers[0]).HasValue);
                }
                Present(cold:true);
                Present();
                report.SwitchPairedViewer(1);
                Present(reverse:true);
                report.SwitchPairedViewer(0);
                Present();
                roles.Begin(report,groups);
                for (int i=1;i<count;i++) Add(i);
                roles.Draw();
                Assert.IsFalse(roles.DamagePoint(report,workers[0]).HasValue);
                Assert.IsFalse(roles.SupplySocket(report,workers[0]).HasValue);
                Present();
                // Releasing in report order and checking out in the same
                // order forces the shared pool to change serials.
                roles.Begin(null,groups);
                Present();
            }
            finally { Object.DestroyImmediate(owner); }
        }

        [Test]
        public void InterruptedEquipmentCannotReachARetryOrTheLobby()
        {
            var owner = new GameObject("Interrupted fitting");
            try
            {
                using var roles = new RidgeRoles(owner.transform);
                var groups = new RidgeMotion.ReportGroups();
                var a = new Contact { Id=1,Kind=Hull.Worker,Health=1,Maximum=1,AmmoPack=1 };
                var b = new Contact { Id=2,Kind=Hull.Worker,Health=1,Maximum=1,AmmoPack=1 };
                var report = new DuelView { Units=new[]{a,b} }.PairedView();
                void Add(Contact worker) => roles.Add(worker,report.Own,Vector3.zero,Quaternion.identity,0,0);
                int Active() => Array.FindAll(owner.GetComponentsInChildren<Transform>(),
                    item => item.name=="Load coupling").Length;
                roles.Begin(report,groups);
                Add(a); Add(b);
                roles.Draw();
                Assert.AreEqual(2,Active());
                roles.Begin(report,groups);
                Assert.IsFalse(roles.DamagePoint(report,a).HasValue,"Exposed the previous sample before binding");
                Add(a);
                // Simulate a failed submission. B is still outstanding in
                // the prior order and A is in the incomplete new one.
                roles.Begin(report,groups);
                Assert.AreEqual(0,Active(),"Partial equipment survived a retry");
                Add(a);
                roles.Draw();
                Assert.AreEqual(1,Active());
                Assert.IsTrue(roles.SupplySocket(report,a).HasValue);
                // Deliberately invalid passenger. Reject the replacement
                // without retaining an ID pointing into the worker pool.
                roles.Begin(report,groups);
                var invalid=new RidgeActorKey(a.Id,0,report.Own,Hull.Lead,1,3,1);
                Assert.Throws<ArgumentOutOfRangeException>(() =>
                    roles.Aboard(invalid,Vector3.zero,Quaternion.identity,0,0));
                roles.Begin(null,groups);
                roles.Begin(report,groups);
                Add(a);
                roles.Draw();
                Assert.IsTrue(roles.SupplySocket(report,a).HasValue);
                roles.Begin(report,groups);
                Add(a);
                roles.Begin(null,groups);
                Assert.AreEqual(0,Active(),"Partial equipment survived a return to the lobby");
                Assert.IsFalse(roles.SupplySocket(report,a).HasValue);
            }
            finally { Object.DestroyImmediate(owner); }
        }

        [Test]
        public void UnstartedReplacementCannotRetainThePriorReel()
        {
            var owner = new GameObject("Unbound sample");
            try
            {
                using var roles = new RidgeRoles(owner.transform);
                var groups = new RidgeMotion.ReportGroups();
                var roster=RidgeRoster.Pair(Side.Custodians,Side.FarShore,false);
                DuelView Published(int rounds) => DuelView.EditorAudience(roster,0,new[]{
                    new Contact { Id=1,Kind=Hull.Worker,Health=1,Maximum=1,AmmoPack=rounds } });
                ulong sequence=0;
                void Begin(DuelView view)
                {
                    groups.Clear();
                    groups.Add(view,view.Units[0],true);
                    groups.Frame=new RidgePresentationFrame(view,++sequence,1,0,0);
                    roles.Begin(view,groups);
                }
                void Show(DuelView view)
                {
                    roles.Add(view.Units[0],view.Own,Vector3.zero,Quaternion.identity,0,0);
                    roles.Draw();
                }
                var a=Published(1);
                var b=Published(0);
                Begin(a); Show(a);
                Assert.IsTrue(roles.SupplySocket(a,a.Units[0]).HasValue);
                Begin(b); // Interrupted before the first Add.
                Begin(b);
                Assert.IsFalse(roles.CanRetain);
                Assert.IsFalse(roles.SupplySocket(b,b.Units[0]).HasValue);
                Show(b);
                Begin(b);
                Assert.IsTrue(roles.CanRetain);
                Assert.IsTrue(roles.DamagePoint(b,b.Units[0]).HasValue);
                Assert.IsFalse(roles.SupplySocket(b,b.Units[0]).HasValue);
            }
            finally { Object.DestroyImmediate(owner); }
        }

        [Test]
        public void FirstDeploymentAddsThePatrolScreensToPicking()
        {
            var owner = new GameObject("Guard picking");
            var sources = new List<Mesh>();
            var slices = new List<Mesh>();
            void Capture(string key,int parts)
            {
                var source = RidgeKit.RequirePrefab(key).GetComponent<LODGroup>().GetLODs();
                var group = Array.Find(owner.GetComponentsInChildren<LODGroup>(true), item => item.name==key);
                var bound = group.GetLODs();
                Assert.AreEqual(RidgeLod.Count(key),bound.Length);
                for (int level=0;level<bound.Length;level++)
                {
                    var original = source[level].renderers[0].GetComponent<MeshFilter>().sharedMesh;
                    sources.Add(original);
                    Assert.AreEqual(parts,bound[level].renderers.Length);
                    foreach (var part in bound[level].renderers)
                    {
                        var mesh = part.GetComponent<MeshFilter>().sharedMesh;
                        if (mesh==null) throw new InvalidOperationException("Missing rig slice for "+key);
                        Assert.IsTrue(mesh!=original && !slices.Contains(mesh));
                        slices.Add(mesh);
                    }
                }
            }
            try
            {
                using var roles = new RidgeRoles(owner.transform);
                var groups = new RidgeMotion.ReportGroups();
                var guard = new Contact { Id=1,Kind=Hull.Patrol,Health=1,Maximum=1,WorldScale=true };
                var report = new DuelView { Layout=RidgeMap.Reference.AtScale(),Units=new[]{guard} }.PairedView();
                var camera=new GameObject("Guard probe").AddComponent<Camera>();
                camera.enabled=false;
                camera.transform.SetParent(owner.transform,false);
                camera.orthographic=true;
                camera.orthographicSize=.1f;
                RidgeIndustry.PickKit Present(bool deployed)
                {
                    guard.Detail=new FieldDetail { Deployed=deployed };
                    roles.Begin(report,groups);
                    roles.Add(guard,report.Own,Vector3.zero,Quaternion.identity,0,0);
                    roles.Draw();
                    return roles.GuardParts(report,guard) ?? throw new InvalidOperationException("Missing guard");
                }
                var stowed=Present(false);
                // Omission control. Only the newly mounted screens may project.
                foreach(var part in owner.GetComponentsInChildren<MeshRenderer>(true)) part.enabled=false;
                Assert.IsFalse(stowed.Project(camera,1).HasValue);
                var planted=Present(true);
                Assert.IsTrue(planted.Project(camera,2).HasValue);
                Assert.IsFalse(Present(false).Project(camera,3).HasValue);
                Assert.AreSame(planted,Present(true));
                Assert.IsTrue(planted.Project(camera,4).HasValue);
                Capture("CombatPatrolCU",2); // Seat and sliding barrel.

                // The scout uses the same rig pool with an extra moving foil.
                var scout = new Contact { Id=2,Seat=1,Kind=Hull.Scout,Health=1,Maximum=1,WorldScale=true };
                var next = new DuelView { Layout=report.Layout,Units=new[]{scout} }.PairedView();
                roles.Begin(next,groups);
                roles.Add(scout,next.FactionOf(scout.Seat),Vector3.zero,Quaternion.identity,0,0);
                roles.Draw();
                Capture("ScoutFanFS",3);
                roles.Begin(null,groups);
                Assert.IsTrue(slices.TrueForAll(mesh => mesh!=null),"Pooling destroyed a reusable slice");
            }
            finally { RidgeRoles.DestroyOwned(owner); }
            Assert.IsTrue(sources.TrueForAll(mesh => mesh!=null),"Released an imported mesh");
            // Edit Mode must retire every slice immediately. In Play Mode
            // Destroy defers removal until the end of the frame.
            Assert.IsTrue(slices.TrueForAll(mesh => (mesh!=null)==Application.isPlaying),
                "Wrong lifetime for a generated rig slice");
        }

        [TestCase(Side.Custodians)]
        [TestCase(Side.FarShore)]
        public void WorkerUsesOnlyReportedCargoAndRetiresHandoffs(Side faction)
        {
            var owner = new GameObject("Cargo binding");
            try
            {
                using var roles = new RidgeRoles(owner.transform);
                var groups = new RidgeMotion.ReportGroups();
                int health = RidgeStats.Hits(Hull.Worker);
                var worker = new Contact { Id = 1, Kind = Hull.Worker, Health = health, Maximum = health,
                    WorldScale = true, Sighting = 1 };
                var other = faction==Side.Custodians ? Side.FarShore : Side.Custodians;
                var report = new DuelView { Layout=RidgeMap.Reference.AtScale(),
                    Units=new[] {worker} }.PairedView(faction,other);
                void Present(int amount=0, bool rare=false, int pack=0)
                {
                    worker.Cargo = amount;
                    worker.CargoKind = rare ? 1 : 0;
                    worker.AmmoPack = pack;
                    roles.Begin(report,groups);
                    roles.Add(worker,faction,Vector3.right,Quaternion.identity,0,0);
                    roles.Draw();
                }
                bool Unload() => roles.Handoff(report,worker,Vector3.up,false,2,Quaternion.identity);
                int Count(string key, bool all=false) => Array.FindAll(owner.GetComponentsInChildren<LODGroup>(all),
                    group => group.name==key && group.transform.parent.name=="Load").Length;

                // Reject a fully populated but unauthorized contact before creating parts.
                report.SwitchPairedViewer(1);
                Present(1,pack:1);
                Assert.IsTrue(Count("AssayAlloy",true)==0 && Count("AssayRare",true)==0 && Count("QuayReel",true)==0,
                    "Hidden or empty cargo created equipment");
                report.SwitchPairedViewer(0);
                Present(1);
                Assert.IsTrue(Count("AssayAlloy")==1 && Count("AssayRare",true)==0 && Count("QuayReel",true)==0,
                    "First load created unrelated equipment");
                Present();
                Assert.IsTrue(Count("AssayAlloy")==0 && Unload() && Count("AssayAlloy")==1,
                    "Released cargo did not ride the handoff");
                Present(1,rare:true);
                Assert.IsTrue(Count("AssayRare")==1 && Count("AssayAlloy")==0 && !Unload(),"Old handoff survived a new pickup");
                Present(pack:RidgeConfig.MagazineLimit);
                Assert.IsTrue(Count("AssayRare")==0 && Count("QuayReel")==1 && roles.SupplySocket(report,worker).HasValue,
                    "Full reel or current socket missing");
                worker.Sighting++;
                Assert.IsTrue(!roles.SupplySocket(report,worker).HasValue,"Stale socket served a new sighting");
                Present(1);
                worker.Sighting++;
                Present();
                Assert.IsTrue(!Unload() && !roles.SupplySocket(report,worker).HasValue,"New sighting released old cargo");
                Present(1);
                roles.Begin(null,groups);
                worker.Id++;
                worker.Sighting=0;
                Present();
                Assert.IsTrue(!Unload() && Count("AssayAlloy")==0 && Count("QuayReel")==0,"Pooled load leaked across contacts");
                Present(1);
                Assert.IsTrue(Count("AssayAlloy",true)==1 && Count("AssayRare",true)==1 && Count("QuayReel",true)==1,
                    "A repeated load allocated duplicate equipment");

                var draft=RidgeConfig.Standard.ToArray();
                for (int i=0;i<RidgeConfig.Count;i++)
                {
                    var rule=RidgeConfig.Setting(i);
                    if (rule.Key is "yieldPercent" or "alloyLoad" or "rareLoad") draft[i]=rule.Max;
                }
                Assert.IsTrue(RidgeConfig.TryCreate(draft,true,out var rich));
                Present(rich.Load(false));
                Assert.IsTrue(Count("AssayAlloy")==2 && Count("AssayRare")==0,"Full alloy did not sit in a pair");
                Present(rich.Load(true),rare:true);
                Assert.IsTrue(Count("AssayRare")==2 && Count("AssayAlloy")==0,"Rare pair retained alloy");
                Present();
                Assert.IsTrue(Count("AssayRare")==0 && !Unload(),"Unloaded a rare pair as alloy");
                Assert.IsTrue(roles.Handoff(report,worker,Vector3.up,true,2,Quaternion.identity) &&
                    Count("AssayRare")==2,"Handoff lost the companion");
                roles.Begin(null,groups);
                Assert.IsTrue(Count("AssayRare")==0,"Cut kept a moving pair");
            }
            finally { Object.DestroyImmediate(owner); }
        }

        [Test]
        public void OnlyCurrentDisclosedRestraintsReachTheScout()
        {
            var groups=new RidgeMotion.ReportGroups();
            var layout=RidgeMap.Reference.AtScale();
            var report=new DuelView { Layout=layout }.PairedView();
            var bailiff=new Contact { Id=1,Kind=Hull.Bailiff,WorldScale=true,Health=1,
                Detail=new FieldDetail { Mode=FieldOp.Dislodge,Target=2,Deployed=true } };
            bool Held()
            {
                groups.Clear();
                groups.Add(report,bailiff,RidgeStats.Mobile(bailiff.Kind));
                return groups.Restrained(bailiff.Detail.Target);
            }
            Assert.IsTrue(Held());
            report.SwitchPairedViewer(1);
            Assert.IsFalse(Held());
            report.SwitchPairedViewer(0);
            { var pose=bailiff.Detail; pose.Deployed=false; bailiff.Detail=pose; }
            Assert.IsFalse(Held());
            { var pose=bailiff.Detail; pose.Deployed=true; bailiff.Detail=pose; }
            bailiff.Health=0;
            Assert.IsFalse(Held());
            bailiff.Health=1;
            report.Layout=layout.AtScale(false);
            Assert.IsFalse(Held());
            report.Layout=layout;
            Assert.IsTrue(Held());
            groups.Clear();
            Assert.IsFalse(groups.Restrained(bailiff.Detail.Target));
        }
    }
}
#endif
