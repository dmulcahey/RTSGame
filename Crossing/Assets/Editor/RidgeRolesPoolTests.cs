#if UNITY_INCLUDE_TESTS
#nullable enable
using System;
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
                var report = new DuelView { Own = Side.Custodians, Rival = Side.FarShore, Units = new[] { worker } };
                roles.Begin(report,new RidgeMotion.ReportGroups());

                void Hold()
                {
                    roles.Add(worker,report.Own,Vector3.zero,Quaternion.identity,0,0);
                    roles.Draw();
                }

                // Warm the fitting, both alternating dictionaries and both lookups in Bind.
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
                var report = new DuelView { Layout=RidgeMap.Reference.AtScale(), Own=faction, Rival=other,
                    Units=new[] {worker} };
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
                report.Seat=1;
                report.Own=other;
                report.Rival=faction;
                Present(1,pack:1);
                Assert.IsTrue(Count("AssayAlloy",true)==0 && Count("AssayRare",true)==0 && Count("QuayReel",true)==0,
                    "Hidden or empty cargo created equipment");
                report.Seat=0;
                report.Own=faction;
                report.Rival=other;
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
            var report=new DuelView { Layout=layout };
            var bailiff=new Contact { Id=1,Kind=Hull.Bailiff,WorldScale=true,Health=1,
                Detail=new FieldDetail { Mode=FieldOp.Dislodge,Target=2,Deployed=true } };
            bool Held()
            {
                groups.Clear();
                groups.Add(report,bailiff,RidgeStats.Mobile(bailiff.Kind));
                return groups.Restrained(bailiff.Detail.Target);
            }
            Assert.IsTrue(Held());
            report.Seat=1;
            Assert.IsFalse(Held());
            report.Seat=0;
            bailiff.Detail.Deployed=false;
            Assert.IsFalse(Held());
            bailiff.Detail.Deployed=true;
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
