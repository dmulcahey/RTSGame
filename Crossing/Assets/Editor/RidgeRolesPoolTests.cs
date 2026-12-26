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
        // Staged camera controls intercept only the final Unity call, as
        // RidgeCompanyTests does. A lensless direct fitting supplies the
        // independent native group, socket, material and transform reference.
        internal sealed class TrayScene : IDisposable
        {
            internal readonly GameObject Owner=new("Instanced worker checks");
            internal readonly Camera Lens,Mirror;
            internal readonly RidgeRoles Roles;
            internal readonly List<(RenderParams Draw,Mesh Mesh,RidgeRoles.CollectorTransform Pose,float History,int Width)> Commands=new();
            private readonly RidgeMotion.ReportGroups groups=new();
            internal RidgePresentationFrame Frame => groups.Frame;
            private readonly int clock=Shader.PropertyToID("_FieldTime");
            private readonly float saved;
            private ulong sequence;
            internal bool Abort;
            internal int Tick;

            internal TrayScene()
            {
                saved=Shader.GetGlobalFloat(clock);
                Lens=View("Primary");
                Mirror=View("River");
                Roles=new RidgeRoles(Owner.transform) { InspectCollector=Capture };
            }

            private Camera View(string label)
            {
                var obj=new GameObject(label);
                obj.SetActive(false);
                obj.transform.SetParent(Owner.transform,false);
                var lens=obj.AddComponent<Camera>();
                lens.targetTexture=new RenderTexture(128,128,0);
                lens.orthographic=true;
                lens.orthographicSize=2;
                lens.aspect=1;
                lens.transform.position=new Vector3(0,1,-10);
                lens.depthTextureMode=DepthTextureMode.MotionVectors;
                return lens;
            }

            private void Capture(RenderParams draw,Mesh mesh,RidgeRoles.CollectorTransform[] rows,int n)
            {
                if (Abort) throw new InvalidOperationException("Interrupted collector submission");
                Assert.IsTrue(n>0 && n<=rows.Length && rows.Length<=RidgeCapacity.Render.DrawBatch);
                var history=draw.matProps?.GetFloatArray("_RidgeRoleHistory");
                for (int i=0;i<n;i++) Commands.Add((draw,mesh,rows[i],history?[i] ?? 0,n));
                if (history!=null)
                    for (int i=n;i<history.Length;i++) Assert.AreEqual(0,history[i],"Stale motion tail");
            }

            internal void Begin(DuelView view,bool direct=false)
            {
                Commands.Clear();
                groups.Clear();
                foreach(var item in view.Units) groups.Add(view,item,true);
                float now=Tick/(float)Duel.Rate;
                Shader.SetGlobalFloat(clock,now);
                groups.Frame=new RidgePresentationFrame(view,++sequence,1,now,0);
                Roles.CollectorDisplayFrame=(int)sequence;
                Roles.Begin(view,groups,direct ? null : Lens,direct ? null : Mirror);
            }

            public void Dispose()
            {
                Shader.SetGlobalFloat(clock,saved);
                Roles.Dispose();
                var primary=Lens.targetTexture;
                var reflection=Mirror.targetTexture;
                Lens.targetTexture=null;
                Mirror.targetTexture=null;
                Object.DestroyImmediate(primary);
                Object.DestroyImmediate(reflection);
                Object.DestroyImmediate(Owner);
            }
        }

        [TestCase(Side.Custodians)]
        [TestCase(Side.FarShore)]
        public void CollectorUsesBothLensesAndTheDisplayedSocket(Side faction)
        {
            using var scene=new TrayScene();
            var roles=scene.Roles;
            var other=faction==Side.Custodians ? Side.FarShore : Side.Custodians;
            var roster=RidgeRoster.Pair(faction,other,false);
            DuelView Report(long seen,int seat=0) => DuelView.EditorAudience(roster,seat,new[] {
                new Contact { Id=17,Kind=Hull.Worker,WorldScale=true,Health=1,Maximum=1,Sighting=seen } });
            var view=Report(1);
            var lens=scene.Lens;
            var mirror=scene.Mirror;
            var reference=new GameObject("Direct Worker");
            try
            {
                using var native=new RidgeRoles(reference.transform);
                var subject=view.Units[0];
                var yaw=Quaternion.Euler(0,53,0);
                Vector4 Pose(RidgeRoles owner,Vector3 position) => owner.Add(subject,faction,position,yaw,2.75f,.6f);
                scene.Begin(view);
                native.Begin(view,new RidgeMotion.ReportGroups());
                var gait=Pose(native,Vector3.zero);
                native.Draw();
                var group=reference.GetComponentInChildren<LODGroup>();
                var levels=group.GetLODs();
                Vector3 scale=group.transform.lossyScale;
                float extent=group.size*Mathf.Max(scale.x,Mathf.Max(scale.y,scale.z))*QualitySettings.lodBias;
                float Size(float boundary,float factor) => .5f*extent/(boundary*factor);
                lens.orthographicSize=Size(levels[0].screenRelativeTransitionHeight,1.1f);
                mirror.orthographicSize=Size(levels[1].screenRelativeTransitionHeight,.9f);
                Assert.IsTrue(gait.Equals(Pose(roles,Vector3.zero)));
                Assert.IsFalse(roles.DamagePoint(view,subject).HasValue);
                roles.Draw();
                Assert.AreEqual(1,roles.CollectorCount);
                Assert.IsNull(scene.Owner.GetComponentInChildren<LODGroup>(),"Allocated a per-actor tray");
                Assert.AreEqual(native.DamagePoint(view,subject),roles.DamagePoint(view,subject));
                void Check(int index,Camera camera,int tier,int history)
                {
                    var command=scene.Commands[index];
                    var renderer=levels[tier].renderers[0];
                    Assert.AreSame(camera,command.Draw.camera);
                    Assert.AreSame(renderer.GetComponent<MeshFilter>().sharedMesh,command.Mesh);
                    Assert.AreSame(renderer.sharedMaterial,command.Draw.material);
                    Assert.AreEqual(renderer.gameObject.layer,command.Draw.layer);
                    Assert.AreEqual(renderer.renderingLayerMask,command.Draw.renderingLayerMask);
                    Assert.AreEqual(renderer.shadowCastingMode,command.Draw.shadowCastingMode);
                    Assert.AreEqual(renderer.receiveShadows,command.Draw.receiveShadows);
                    Assert.AreEqual(history,command.History);
                    if (history!=1) Assert.IsTrue(command.Pose.objectToWorld.Equals(command.Pose.prevObjectToWorld));
                }
                Assert.AreEqual(2,scene.Commands.Count);
                Check(0,lens,0,-1);
                Check(1,mirror,levels.Length-1,0);
                var world=scene.Commands[0].Pose.objectToWorld;
                Assert.IsTrue(world==levels[0].renderers[0].localToWorldMatrix,
                    $"Tray transform {world.ToString("G9")} differs from native {levels[0].renderers[0].localToWorldMatrix.ToString("G9")}");
                Assert.IsTrue(world.Equals(scene.Commands[1].Pose.objectToWorld));
                scene.Begin(view);
                Assert.IsTrue(roles.CanRetain);
                Pose(roles,Vector3.right*.1f);
                roles.Draw();
                Check(0,lens,0,1);
                Assert.IsTrue(world.Equals(scene.Commands[0].Pose.prevObjectToWorld));
                Assert.IsFalse(world.Equals(scene.Commands[0].Pose.objectToWorld));
                lens.orthographicSize=Size(levels[0].screenRelativeTransitionHeight,.98f);
                mirror.orthographicSize=Size(levels[1].screenRelativeTransitionHeight,1.02f);
                scene.Begin(view);
                Assert.IsTrue(roles.CanRetain);
                roles.Draw(true);
                Check(0,lens,1,-1);
                Check(1,mirror,1,0);
                mirror.enabled=false;
                lens.transform.position+=Vector3.right*1000;
                scene.Begin(view);
                roles.Draw(true);
                Assert.AreEqual(1,scene.Commands.Count);
                Assert.AreEqual(UnityEngine.Rendering.ShadowCastingMode.ShadowsOnly,scene.Commands[0].Draw.shadowCastingMode);
                Assert.AreEqual(0,scene.Commands[0].History);
                lens.transform.position-=Vector3.right*1000;
                scene.Begin(view);
                roles.Draw(true);
                Check(0,lens,1,-1);
                lens.cullingMask=0;
                scene.Begin(view);
                roles.Draw(true);
                Assert.AreEqual(0,scene.Commands.Count);
                lens.cullingMask=~0;
                scene.Begin(view);
                roles.Draw(true);
                Check(0,lens,1,-1);
                // An offset perspective eye must use the authored group
                // centre and radial distance, not camera-axis body depth.
                lens.orthographic=false;
                lens.fieldOfView=90;
                var centre=group.transform.TransformPoint(group.localReferencePoint);
                float range=.5f*extent/(.98f*levels[0].screenRelativeTransitionHeight);
                lens.transform.position=centre-new Vector3(.6f,0,.8f)*range;
                scene.Begin(view);
                Pose(roles,Vector3.zero);
                roles.Draw();
                Check(0,lens,1,-1);
                scene.Begin(view);
                roles.Draw(true);
                Check(0,lens,1,1);
                // The render-time reset is armed after the draw. A cut at the
                // same view and an equal-size target swap must each break it.
                RidgeMetalHistory.Cut(lens);
                scene.Begin(view);
                roles.Draw(true);
                Check(0,lens,1,-1);
                scene.Begin(view);
                roles.Draw(true);
                Check(0,lens,1,1);
                var old=lens.targetTexture;
                lens.targetTexture=new RenderTexture(old.descriptor);
                Object.DestroyImmediate(old);
                scene.Begin(view);
                roles.Draw(true);
                Check(0,lens,1,-1);
                scene.Begin(view);
                roles.Draw(true);
                Check(0,lens,1,1);
                var lost=Report(2);
                scene.Begin(lost);
                subject=lost.Units[0];
                Pose(roles,Vector3.zero);
                roles.Draw();
                Check(0,lens,1,-1);
                Assert.IsFalse(roles.DamagePoint(view,view.Units[0]).HasValue);
                scene.Begin(Report(2,1));
                Assert.IsFalse(roles.CanRetain);
                Assert.IsFalse(roles.DamagePoint(lost,subject).HasValue);
                roles.Begin(null,new RidgeMotion.ReportGroups());
                Assert.AreEqual(0,roles.CollectorCount);
            }
            finally { Object.DestroyImmediate(reference); }
        }

        [TestCase(Side.Custodians)]
        [TestCase(Side.FarShore)]
        public void CollectorFollowsTheLastParcel(Side faction)
        {
            using var scene=new TrayScene();
            scene.Mirror.enabled=false;
            var roles=scene.Roles;
            var roster=RidgeRoster.Pair(faction,faction==Side.Custodians ? Side.FarShore : Side.Custodians,false);
            DuelView Report(int amount,int pack=0) => DuelView.EditorAudience(roster,0,new[] {
                new Contact { Id=1,Kind=Hull.Worker,Health=1,Maximum=1,WorldScale=true,Sighting=1,Cargo=amount,AmmoPack=pack } });
            var loaded=Report(1);
            var empty=Report(0);
            var worker=empty.Units[0];
            void Present(DuelView view)
            {
                scene.Begin(view);
                roles.Add(view.Units[0],faction,Vector3.zero,Quaternion.identity,0,0);
                Assert.IsFalse(roles.HasReceipts);
                roles.Draw();
                Assert.IsTrue(roles.DamagePoint(view,view.Units[0]).HasValue);
                Assert.AreEqual(roles.CollectorCount,scene.Commands.Count);
                int trays=Array.FindAll(scene.Owner.GetComponentsInChildren<LODGroup>(),
                    item=>item.name.StartsWith("Collector",StringComparison.Ordinal)).Length;
                Assert.AreEqual(1,trays+roles.CollectorCount,"Missing or double drawn collector");
            }
            Present(empty);
            Assert.AreEqual(1,roles.CollectorCount);
            var pack=Report(0,1);
            Present(pack);
            Assert.IsTrue(roles.SupplySocket(pack,pack.Units[0]).HasValue);
            Present(empty);
            Assert.AreEqual(1,roles.CollectorCount);
            Present(loaded);
            Present(empty);
            Assert.AreEqual(0,roles.CollectorCount,"Lost the observed unloading edge");
            Present(empty);
            Assert.AreEqual(1,roles.CollectorCount,"Uncredited delivery pinned the old tray");
            Present(loaded);
            Present(empty);
            Assert.IsTrue(roles.Handoff(empty,worker,Vector3.up,false,2,Quaternion.identity));
            for (int i=0;i<2*Duel.Rate && !roles.HasReceipts;i++)
            {
                ++scene.Tick;
                Present(empty);
                Assert.AreEqual(0,roles.CollectorCount,"Discarded in-flight cargo");
            }
            Assert.IsTrue(roles.HasReceipts);
            scene.Begin(empty);
            Assert.IsTrue(roles.CanRetain);
            roles.Draw(true);
            Assert.AreEqual(2,roles.TakeReceipt(empty,worker)?.Site);
            Assert.IsFalse(roles.TakeReceipt(empty,worker).HasValue);
            scene.Tick+=Duel.Rate;
            Present(empty);
            Present(empty);
            Assert.AreEqual(1,roles.CollectorCount,"Expired handoff pinned the old tray");
            Assert.IsFalse(roles.TakeReceipt(empty,worker).HasValue);
            var hidden=new Contact { Id=1,Kind=Hull.Worker,WorldScale=true,Health=1,Maximum=1,Sighting=1,AmmoPack=1,Cargo=1 };
            var privateView=new DuelView { Layout=RidgeMap.Reference.AtScale(),Units=new[]{hidden} }
                .PairedView(faction,faction==Side.Custodians ? Side.FarShore : Side.Custodians);
            privateView.SwitchPairedViewer(1);
            Present(privateView);
            Assert.AreEqual(1,roles.CollectorCount);
            Assert.IsFalse(roles.SupplySocket(privateView,hidden).HasValue);
            Assert.IsFalse(roles.Handoff(privateView,hidden,Vector3.up,false,2,Quaternion.identity));
        }

        [Test]
        public void CollectorJobsJoinBeforeEitherLens()
        {
            // Staged at both sides of the shared chassis limit. A full
            // immediate pass is the independent reference for both lenses.
            using var scene=new TrayScene();
            var roles=scene.Roles;
            // Keep the shared single-tray fixture unchanged. These active
            // offscreen lenses must carry independent body projections.
            scene.Mirror.transform.position+=.5f*Vector3.right;
            scene.Lens.gameObject.SetActive(true);
            scene.Mirror.gameObject.SetActive(true);
            Assert.IsTrue(scene.Lens.isActiveAndEnabled && scene.Mirror.isActiveAndEnabled);
            Assert.AreNotSame(scene.Lens,scene.Mirror);
            Assert.AreNotSame(scene.Lens.targetTexture,scene.Mirror.targetTexture);
            Assert.IsFalse(scene.Lens.worldToCameraMatrix.Equals(scene.Mirror.worldToCameraMatrix));
            int count=RidgeCapacity.Render.Walkers;
            void CheckLenses()
            {
                int primary=0,reflection=0;
                foreach (var c in scene.Commands)
                {
                    if (ReferenceEquals(c.Draw.camera,scene.Lens)) primary++;
                    if (ReferenceEquals(c.Draw.camera,scene.Mirror)) reflection++;
                }
                Assert.AreEqual(count,primary);
                Assert.AreEqual(count,reflection);
            }
            var units=new Contact[count];
            for (int i=0;i<count;i++)
                units[i]=new Contact { Id=i+1,Seat=i%2,Health=1,Maximum=1,WorldScale=true,
                    Kind=Hull.Worker,Sighting=i+1 };
            var roster=RidgeRoster.Pair(Side.Custodians,Side.FarShore,false);
            var view=DuelView.EditorAudience(roster,0,units);
            var expected=new Vector4[count];
            using var company=new RidgeCompany((_,_,_)=>{},false);
            using var audited=new RidgeCompany((_,_,_)=>{});
            bool jobs=Unity.Jobs.LowLevel.Unsafe.JobsUtility.JobWorkerCount>0 && count>=2*RidgeMotion.StrokeBatch;
            void Collect(RidgeCompany target,bool reversed=false,bool wrong=false)
            {
                scene.Begin(view);
                target.InspectionFrame=(int)scene.Frame.Sequence;
                target.Begin(scene.Lens,scene.Mirror,scene.Frame);
                using var scope=roles.StageTrays(target);
                for (int j=0;j<count;j++)
                {
                    int i=reversed ? count-1-j : j;
                    var unit=view.Units[i];
                    var key=new RidgeActorKey(view,unit);
                    var position=new Vector3(i%11*.01f,0,i%3*.01f);
                    var rotation=Quaternion.Euler(0,i%359,0);
                    float travel=i*.037f,weight=(i%5)*.25f;
                    var deck=roles.Add(unit,key.Faction,position,rotation,travel,weight);
                    if (roles.ImmediateTrays) expected[i]=deck;
                    if (wrong && j==count-1) key=new RidgeActorKey(key.Id,key.Seat,key.Faction,key.Kind,key.Sighting+1);
                    target.Add(key,position,rotation,travel,weight,deck,false,
                        worldScale:true,snapshot:view.Layout.Scale);
                }
            }
            roles.ImmediateTrays=true;
            Collect(company);
            company.Draw();
            roles.Draw();
            var commands=scene.Commands.ToArray();
            Assert.AreEqual(2*count,commands.Length);
            CheckLenses();
            roles.ImmediateTrays=false;
            Collect(company);
            if (jobs) Assert.Throws<InvalidOperationException>(()=>roles.Draw(),"Published a pending tray.");
            company.Draw();
            roles.Draw();
            Assert.AreEqual(jobs ? count : 0,roles.ScheduledTrays,"Missing scheduled tray poses.");
            Assert.AreEqual(roles.ScheduledTrays,roles.PreparedTrays);
            CheckLenses();
            Assert.AreEqual(0,roles.VerifiedTrays,"Direct reference masked production output.");
            Assert.AreEqual(commands.Length,scene.Commands.Count);
            for (int i=0;i<count;i++)
                if (!company.PresentedDeck(i).Equals(expected[i])) Assert.Fail($"Incorrect chassis deck {i}.");
            for (int i=0;i<commands.Length;i++)
            {
                var actual=scene.Commands[i];
                var prior=commands[i];
                if (!ReferenceEquals(prior.Mesh,actual.Mesh) || !ReferenceEquals(prior.Draw.camera,actual.Draw.camera) ||
                    !prior.Pose.objectToWorld.Equals(actual.Pose.objectToWorld) ||
                    !prior.Pose.objectToWorld.Equals(actual.Pose.prevObjectToWorld))
                    Assert.Fail($"Changed tray or history at {i}.");
            }
            Debug.Log($"Collector jobs scheduled={roles.ScheduledTrays} joined={roles.PreparedTrays} offThread={roles.WorkerTrays} slots={count}");
            if (!jobs) return;
            scene.Begin(view);
            company.Begin(scene.Lens,scene.Mirror,scene.Frame);
            Assert.IsTrue(roles.CanRetain && company.TryRetain(count));
            company.Draw();
            roles.Draw(true);
            CheckLenses();
            Assert.AreEqual(commands.Length,scene.Commands.Count);

            // Reject a changed key even with an identical slot count. Drain
            // both independent readers on an interrupted projection, then
            // verify reordered rows with the real dirty-range auditor active.
            Collect(company,wrong:true);
            Assert.Throws<InvalidOperationException>(()=>company.Draw());
            Collect(audited);
            audited.BeforeMirrorSchedule=()=>throw new InvalidOperationException("Interrupted projection");
            Assert.Throws<InvalidOperationException>(()=>audited.Draw());
            audited.BeforeMirrorSchedule=null;
            Collect(audited,true);
            audited.Draw();
            roles.Draw();
            Assert.AreEqual(count,roles.VerifiedTrays);
            CheckLenses();
            for (int i=0;i<count;i++)
                if (!audited.PresentedDeck(i).Equals(expected[count-1-i]))
                    Assert.Fail($"Reordered tray leaked a stale deck at {i}.");
            Debug.Log($"Collector jobs byte-confirmed={roles.VerifiedTrays}");
        }

        [Test]
        public void CollectorRejectsDuplicateAndOverflowRows()
        {
            using var scene=new TrayScene();
            scene.Mirror.enabled=false;
            var roles=scene.Roles;
            var worker=new Contact { Id=1,Kind=Hull.Worker,WorldScale=true,Health=1,Maximum=1,Sighting=1 };
            var view=new DuelView { Layout=RidgeMap.Reference.AtScale(),Units=new[]{worker} }.PairedView();
            void Add() => roles.Add(worker,view.Own,Vector3.zero,Quaternion.identity,0,0);
            void Rider() => roles.Aboard(new RidgeActorKey(worker.Id,0,view.Own,Hull.Worker,1,2,1),
                Vector3.zero,Quaternion.identity,0,0,true);
            scene.Begin(view);
            Add();
            Assert.Throws<ArgumentException>(Add);
            Assert.Throws<ArgumentException>(Rider);
            scene.Begin(view);
            Rider();
            Assert.Throws<ArgumentException>(Add);
            scene.Begin(view);
            Add();
            scene.Abort=true;
            Assert.Throws<InvalidOperationException>(() => roles.Draw());
            Assert.IsFalse(roles.DamagePoint(view,worker).HasValue);
            scene.Abort=false;
            scene.Begin(view);
            Add();
            roles.Draw();
            Assert.AreEqual(1,scene.Commands.Count);
            Assert.AreEqual(-1,scene.Commands[0].History);
            scene.Begin(view);
            // Staged overflow. The order uses sparse identities unrelated
            // to the number of physical storage rows.
            int limit=RidgeCapacity.Render.Walkers;
            for(int i=0;i<limit;i++) { worker.Id=int.MaxValue-i; Add(); }
            worker.Id=int.MaxValue-limit;
            Assert.Throws<InvalidOperationException>(Add);
            roles.Draw();
            Assert.AreEqual(limit,scene.Commands.Count);
            Assert.AreEqual(limit,roles.CollectorCount);
            Assert.IsFalse(roles.DamagePoint(view,worker).HasValue);
            worker.Id++;
            Assert.IsTrue(roles.DamagePoint(view,worker).HasValue);
            scene.Begin(view);
            Add();
            roles.Draw();
            Assert.AreEqual(1,scene.Commands.Count);
            Assert.AreEqual(1,roles.CollectorCount);
            worker.Id++;
            Assert.IsFalse(roles.DamagePoint(view,worker).HasValue);
            scene.Begin(view);
            Add();
            roles.Begin(null,new RidgeMotion.ReportGroups());
            Assert.AreEqual(0,roles.CollectorCount);
            Assert.IsFalse(roles.DamagePoint(view,worker).HasValue);
        }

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
