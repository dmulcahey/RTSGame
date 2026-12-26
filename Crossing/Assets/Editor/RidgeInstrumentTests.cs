#if UNITY_INCLUDE_TESTS
#nullable enable
using System;
using System.Linq;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.Rendering;
using Scene = Crossing.Editor.RidgeRolesPoolTests.TrayScene;

namespace Crossing.Editor
{
    public sealed class RidgeInstrumentTests
    {
        // Staged synthetic grants. The independent reference is the complete
        // direct rig, including native groups, fitted fan slices and sockets.
        [TestCase(Side.Custodians)]
        [TestCase(Side.FarShore)]
        public void InstrumentFollowsTheDisplayedSample(Side side)
        {
            using var scene=new Scene();
            var roles=scene.Roles;
            int pieces=side==Side.Custodians ? 2 : 3;
            var other=side==Side.FarShore ? Side.Custodians : Side.FarShore;
            var roster=RidgeRoster.Pair(side,other,false);
            var reference=new GameObject("Native optics");
            try
            {
                using var direct=new RidgeRoles(reference.transform);
                var native=new RidgeMotion.ReportGroups();
                var lens=scene.Lens;
                var river=scene.Mirror;
                lens.orthographicSize=1.6f;
                river.orthographicSize=120;
                river.transform.position+=Vector3.right*.5f;
                DuelView Sample(bool up,long sighting=1,int viewer=0) => DuelView.EditorAudience(roster,viewer,
                    new[]{new Contact { Id=47,Kind=Hull.Scout,Health=2,Maximum=4,WorldScale=true,Sighting=sighting,
                        Detail=new FieldDetail { Deployed=up } }});
                void Check(Camera camera,int? history)
                {
                    var submitted=scene.Commands.Where(c=>c.Draw.camera==camera).ToArray();
                    Assert.AreEqual(pieces,submitted.Length);
                    var planes=GeometryUtility.CalculateFrustumPlanes(camera);
                    float focal=.5f*Mathf.Abs(camera.projectionMatrix.m11)*QualitySettings.lodBias;
                    foreach (var group in reference.GetComponentsInChildren<LODGroup>())
                    {
                        var levels=group.GetLODs();
                        var root=group.transform;
                        var scale=root.lossyScale;
                        float height=group.size*Mathf.Max(scale.x,Mathf.Max(scale.y,scale.z))*focal;
                        if (!camera.orthographic)
                            height/=Vector3.Distance(camera.transform.position,root.TransformPoint(group.localReferencePoint));
                        int tier=Array.FindIndex(levels,l=>height>=l.screenRelativeTransitionHeight);
                        tier=Math.Max(tier,Math.Min(levels.Length-1,QualitySettings.maximumLODLevel));
                        foreach (var renderer in levels[tier].renderers)
                        {
                            var mesh=renderer.GetComponent<MeshFilter>().sharedMesh;
                            var command=submitted.Single(c=>c.Mesh.name==mesh.name);
                            if (side==Side.Custodians) Assert.AreSame(mesh,command.Mesh);
                            else CollectionAssert.AreEqual(mesh.GetIndices(0),command.Mesh.GetIndices(0));
                            Assert.AreSame(renderer.sharedMaterial,command.Draw.material);
                            Assert.AreEqual(renderer.gameObject.layer,command.Draw.layer);
                            Assert.AreEqual(renderer.renderingLayerMask,command.Draw.renderingLayerMask);
                            Assert.AreEqual(renderer.receiveShadows,command.Draw.receiveShadows);
                            bool visible=GeometryUtility.TestPlanesAABB(planes,renderer.bounds);
                            Assert.AreEqual(visible ? ShadowCastingMode.On : ShadowCastingMode.ShadowsOnly,
                                command.Draw.shadowCastingMode);
                            Assert.IsTrue(command.Pose.objectToWorld==renderer.localToWorldMatrix,
                                $"{mesh.name} at {scene.Tick}: {command.Pose.objectToWorld.ToString("G9")} vs {renderer.localToWorldMatrix.ToString("G9")}");
                            if (!visible || camera==river) Assert.AreEqual(0,command.History);
                            else if (history.HasValue) Assert.AreEqual(history.Value,command.History);
                            if (command.History!=1)
                                Assert.IsTrue(command.Pose.objectToWorld.Equals(command.Pose.prevObjectToWorld));
                        }
                    }
                }
                void Show(DuelView view,int tick,float phase,int? history=null,bool fallback=false)
                {
                    scene.Tick=tick;
                    scene.Begin(view,fallback);
                    native.Clear();
                    native.Frame=scene.Frame;
                    foreach (var unit in view.Units) native.Add(view,unit,RidgeStats.Mobile(unit.Kind));
                    direct.Begin(view,native);
                    var scout=view.Units[0];
                    Vector4 Add(RidgeRoles set) => set.Add(scout,side,new Vector3(phase*.03f,0,0),
                        Quaternion.Euler(0,phase*37,0),phase,.61f);
                    Assert.IsTrue(Add(roles).Equals(Add(direct)));
                    Assert.IsFalse(roles.SurveySocket(view,scout,true).HasValue,"Unsealed sight");
                    direct.Draw();
                    roles.Draw();
                    Assert.AreEqual(direct.DamagePoint(view,scout),roles.DamagePoint(view,scout));
                    foreach (bool right in new[] { true,false })
                    {
                        var expected=direct.SurveySocket(view,scout,right)!.Value;
                        var actual=roles.SurveySocket(view,scout,right)!.Value;
                        Assert.IsTrue(expected.position==actual.position && expected.rotation==actual.rotation,
                            $"Socket at tick {tick}: {expected.ToString("G9")} vs {actual.ToString("G9")}");
                    }
                    if (fallback)
                    {
                        Assert.AreEqual(0,scene.Commands.Count);
                        Assert.IsNotNull(scene.Owner.GetComponentInChildren<LODGroup>());
                        return;
                    }
                    Assert.AreEqual(1,roles.CollectorCount);
                    Assert.IsNull(scene.Owner.GetComponentInChildren<LODGroup>(),"Active duplicate fitting");
                    Check(lens,history);
                    Check(river,0);
                }

                var down=Sample(false);
                var up=Sample(true);
                Show(down,0,0,-1);
                var prior=scene.Commands.Where(x=>x.Draw.camera==lens).ToArray();
                Show(down,0,1,1);
                foreach (var old in prior)
                {
                    var next=scene.Commands.Single(c=>c.Mesh==old.Mesh && c.Draw.camera==lens);
                    Assert.IsTrue(next.Pose.prevObjectToWorld.Equals(old.Pose.objectToWorld));
                }
                // Per-lens re-evaluation on a held immutable roster.
                scene.Begin(down);
                Assert.IsTrue(roles.CanRetain);
                lens.orthographicSize=12;
                river.orthographicSize=1.4f;
                roles.Draw(true);
                Check(lens,-1);
                Check(river,0);
                lens.transform.position+=Vector3.right*1000;
                scene.Begin(down);
                roles.Draw(true);
                Check(lens,0);
                Check(river,0);
                lens.transform.position-=Vector3.right*1000;
                scene.Begin(down);
                roles.Draw(true);
                Check(lens,-1);
                scene.Begin(down);
                roles.Draw(true);
                Check(lens,1);
                // A river clip can exclude every colour part independently
                // while the primary retains continuous history on the same pose.
                river.orthographic=false;
                float depth=Vector3.Distance(river.transform.position,Vector3.zero);
                river.projectionMatrix=river.CalculateObliqueMatrix(new Vector4(.125f,0,-1,-2*depth));
                Assert.AreNotEqual(0,river.projectionMatrix.m20);
                void RiverPass(ShadowCastingMode expected)
                {
                    scene.Begin(down);
                    Assert.IsTrue(roles.CanRetain);
                    roles.Draw(true);
                    Check(lens,1);
                    Check(river,0);
                    Assert.AreEqual(pieces,scene.Commands.Count(x=>x.Draw.camera==river &&
                        x.Draw.shadowCastingMode==expected));
                }
                RiverPass(ShadowCastingMode.ShadowsOnly);
                river.ResetProjectionMatrix();
                RiverPass(ShadowCastingMode.On);
                RidgeMetalHistory.Cut(lens);
                scene.Begin(down);
                roles.Draw(true);
                Check(lens,-1);

                // A half-stroke crosses both paths. A fresh or resumed
                // binding cannot borrow the previous viewer's raised pose.
                Show(down,60,2);
                Show(up,64,2);
                Show(up,68,2,null,true);
                Show(up,72,2,-1);
                Show(up,83,3);
                Show(up,96,4);
                Show(up,96,4,null,true);
                Show(down,100,4,-1);
                // The returned direct rig was fully deployed. Its next
                // checkout inherits a settled numeric pose at the same time.
                Show(down,100+Duel.Rate,4);
                Show(down,100+Duel.Rate,4,null,true);
                Show(down,100+Duel.Rate,4,-1);
                var replacement=Sample(false,2);
                Show(replacement,100,4,-1);
                Assert.IsFalse(roles.SurveySocket(up,up.Units[0],true).HasValue);
                Show(Sample(true,2,1),100,4,-1);
                Show(Sample(false,2,1),90,1,-1);
                scene.Abort=true;
                Assert.Throws<InvalidOperationException>(()=>Show(down,1,0));
                Assert.IsFalse(roles.SurveySocket(down,down.Units[0],true).HasValue);
                scene.Abort=false;
                Show(down,1,0,-1);
                roles.Begin(null,native);
                Assert.IsFalse(roles.SurveySocket(down,down.Units[0],true).HasValue);
                Assert.AreEqual(0,roles.CollectorCount);
            }
            finally { RidgeRoles.DestroyOwned(reference); }
        }

        [Test]
        public void InstrumentRequiresTheCurrentLandGrant()
        {
            using var scene=new Scene();
            var roles=scene.Roles;
            var scout=new Contact { Id=59,Seat=1,Kind=Hull.Scout,Health=1,Maximum=1,Sighting=4,
                WorldScale=true,Detail=new FieldDetail { Deployed=true } };
            var worker=new Contact { Id=61,Kind=Hull.Worker,Health=1,Maximum=1,WorldScale=true };
            var bailiff=new Contact { Id=63,Kind=Hull.Bailiff,Health=1,WorldScale=true,
                Detail=new FieldDetail { Deployed=true,Mode=FieldOp.Dislodge,Target=scout.Id } };
            DuelView View(int viewer)
            {
                var sample=new DuelView { Layout=RidgeMap.Reference.AtScale(),Units=new[]{scout,worker,bailiff} }.PairedView();
                sample.SwitchPairedViewer(viewer);
                return sample;
            }
            var seen=View(0);
            var privateView=View(1);
            void Add() => roles.Add(scout,Side.FarShore,Vector3.zero,Quaternion.identity,0,0);
            void Rider() => roles.Aboard(new RidgeActorKey(scout.Id,1,Side.FarShore,Hull.Scout,4,2,1),
                Vector3.zero,Quaternion.identity,0,0,true);
            Vector3 Both(DuelView view,bool reverse)
            {
                scene.Begin(view);
                if (!reverse) Add();
                roles.Add(worker,Side.Custodians,Vector3.one,Quaternion.identity,0,0);
                if (reverse) Add();
                roles.Draw();
                Assert.AreEqual(2,roles.CollectorCount);
                Assert.AreEqual(8,scene.Commands.Count);
                return roles.SurveySocket(view,scout,false)!.Value.position;
            }

            var down=Both(seen,false);
            var up=Both(privateView,true);
            Assert.Greater(up.y,down.y,"A hidden restraint reached a different viewer");
            Assert.IsFalse(roles.SurveySocket(seen,scout,true).HasValue);
            Assert.AreEqual(down,Both(seen,true));
            scene.Begin(seen);
            Add();
            Assert.Throws<ArgumentException>(Rider);
            scene.Begin(seen);
            Rider();
            Assert.Throws<ArgumentException>(Add);
            roles.Draw();
            Assert.AreEqual(0,roles.CollectorCount);
            Assert.AreEqual(0,scene.Commands.Count);
            Assert.IsFalse(roles.SurveySocket(seen,scout,false).HasValue);
            Assert.IsFalse(roles.DamagePoint(seen,scout).HasValue);
            Assert.AreEqual(up,Both(privateView,false));
        }

        [Test]
        public void InstrumentSlotsShareTheCompanyJoin()
        {
            using var scene=new Scene();
            scene.Mirror.transform.position+=Vector3.right*.5f;
            scene.Lens.gameObject.SetActive(true);
            scene.Mirror.gameObject.SetActive(true);
            var roles=scene.Roles;
            int count=RidgeCapacity.Render.Walkers;
            var roster=RidgeRoster.Pair(Side.Custodians,Side.FarShore,false);
            var actors=new Contact[count];
            for (int i=0;i<count;i++)
                actors[i]=new Contact { Id=int.MaxValue-i,Seat=i%2,Kind=Hull.Scout,Health=1,Maximum=1,
                    WorldScale=true,Sighting=i+1,Detail=new FieldDetail { Deployed=i%3==1 } };
            var view=DuelView.EditorAudience(roster,0,actors);
            using var company=new RidgeCompany((_,_,_)=>{},false);
            var decks=new Vector4[count];
            void Collect(bool immediate)
            {
                roles.ImmediateTrays=immediate;
                scene.Begin(view);
                company.InspectionFrame=(int)scene.Frame.Sequence;
                company.Begin(scene.Lens,scene.Mirror,scene.Frame);
                using var scope=roles.StageTrays(company);
                for (int i=0;i<count;i++)
                {
                    var unit=view.Units[i];
                    var key=new RidgeActorKey(view,unit);
                    var point=new Vector3(.01f*(i%7),0,.02f*(i%11));
                    var turn=Quaternion.Euler(0,i%359,0);
                    var deck=roles.Add(unit,key.Faction,point,turn,i*.037f,.5f);
                    if (immediate) decks[i]=deck;
                    company.Add(key,point,turn,i*.037f,.5f,deck,false,worldScale:true,snapshot:view.Layout.Scale);
                }
                if (immediate)
                {
                    var extra=new Contact { Id=1,Kind=Hull.Scout,Health=1,Maximum=1,WorldScale=true };
                    Assert.Throws<InvalidOperationException>(()=>roles.Add(extra,Side.Custodians,
                        Vector3.zero,Quaternion.identity,0,0));
                }
                company.Draw();
                roles.Draw();
                Assert.AreEqual(count,roles.CollectorCount);
                Assert.AreEqual(2*(2*count+count/2),scene.Commands.Count);
                Assert.AreEqual(3,scene.Owner.GetComponentsInChildren<LODGroup>(true).Length,
                    "Only the two inactive templates may own Scout groups");
            }
            Collect(true);
            var expected=scene.Commands.ToArray();
            Collect(false);
            bool jobs=Unity.Jobs.LowLevel.Unsafe.JobsUtility.JobWorkerCount>0 && count>=2*RidgeMotion.StrokeBatch;
            Assert.AreEqual(jobs ? count : 0,roles.ScheduledTrays);
            Assert.AreEqual(roles.ScheduledTrays,roles.PreparedTrays);
            for (int i=0;i<count;i++)
                if (!company.PresentedDeck(i).Equals(decks[i])) Assert.Fail($"Wrong instrument deck {i}");
            for (int i=0;i<expected.Length;i++)
            {
                var a=expected[i]; var b=scene.Commands[i];
                if (a.Draw.camera!=b.Draw.camera || a.Mesh!=b.Mesh ||
                    !a.Pose.objectToWorld.Equals(b.Pose.objectToWorld) ||
                    !a.Pose.objectToWorld.Equals(b.Pose.prevObjectToWorld))
                    Assert.Fail($"Changed instrument command {i}");
            }
        }
    }
}
#endif
