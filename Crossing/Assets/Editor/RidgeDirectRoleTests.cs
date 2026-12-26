#if UNITY_INCLUDE_TESTS
#nullable enable
using System;
using System.Collections;
using System.Reflection;
using NUnit.Framework;
using UnityEngine;

namespace Crossing.Editor
{
    public sealed class RidgeDirectRoleTests
    {
        private const BindingFlags Instance = BindingFlags.NonPublic | BindingFlags.Instance;

        // The two controls use the real moving deck and mounted meshes. A
        // cold reference starts at the last folded instant, so jumping all
        // the way to deployed after a long stowed interval cannot pass.
        [Test]
        public void FoldedInstrumentsFollowTheDeck()
        {
            foreach (Side side in new[] { Side.Custodians, Side.FarShore })
            {
                int clock=Shader.PropertyToID("_FieldTime");
                float saved=Shader.GetGlobalFloat(clock);
                var root=new GameObject("Scout posture");
                try
                {
                    using var roles=new RidgeRoles(root.transform);
                    using var cold=new RidgeRoles(root.transform);
                    var roster=RidgeRoster.Pair(side,side==Side.Custodians ? Side.FarShore : Side.Custodians,false);
                    var groups=new RidgeMotion.ReportGroups();
                    DuelView Sample(bool up,long sight=1) => DuelView.EditorAudience(roster,0,new[] {
                        new Contact { Id=7,Kind=Hull.Scout,WorldScale=true,Health=1,Maximum=1,
                            Sighting=sight,Detail=new FieldDetail { Deployed=up } } });
                    UnityEngine.Pose Show(RidgeRoles target,DuelView view,float seconds,float travel)
                    {
                        Shader.SetGlobalFloat(clock,seconds);
                        target.Begin(view,groups);
                        var unit=view.Units[0];
                        target.Add(unit,side,new Vector3(0,.3f,travel),Quaternion.Euler(0,travel*13,0),travel,.8f);
                        target.Draw();
                        return target.SurveySocket(view,unit,true) ?? throw new InvalidOperationException("Missing sight");
                    }
                    var down=Sample(false);
                    var first=Show(roles,down,1,0);
                    // A parent write also sets hasChanged. Isolate the local
                    // writer after a real Add, keeping the deck stationary.
                    var rows=(IDictionary)typeof(RidgeRoles).GetField("live",Instance)!.GetValue(roles);
                    var fitting=rows[down.Units[0].Id]!;
                    var posture=fitting.GetType().GetMethod("Posture",Instance)!;
                    var joints=Array.FindAll(root.GetComponentsInChildren<Transform>(),
                        t=>t.name is "ScoutPaddleCU" or "Fan elbow" or "Gold sight");
                    Assert.AreEqual(side==Side.Custodians ? 1 : 2,joints.Length);
                    void Probe(bool deployed,float seconds,bool changed)
                    {
                        foreach (var joint in joints) joint.hasChanged=false;
                        posture.Invoke(fitting,new object[] { deployed,Vector3.zero,Quaternion.identity,
                            seconds,Resources.Load<Material>("Valley/RidgeWorks") });
                        foreach (var joint in joints) Assert.AreEqual(changed,joint.hasChanged,joint.name);
                    }
                    Probe(false,2,false);
                    var moving=Show(roles,Sample(false),8,4);
                    Assert.AreNotEqual(first.position,moving.position);
                    Assert.AreEqual(Show(cold,Sample(false),8,4),moving);
                    var up=Sample(true);
                    foreach (float stamp in new[] { 8.125f,8.5f,9f,9.75f })
                        Assert.AreEqual(Show(cold,up,stamp,5),Show(roles,up,stamp,5),"Lift or sweep at "+stamp);
                    foreach (float stamp in new[] { 10f,10.25f,11f,12f })
                        Assert.AreEqual(Show(cold,down,stamp,6),Show(roles,down,stamp,6),"Folding at "+stamp);
                    Probe(false,12,false);
                    Probe(true,12.2f,true);
                    var replacement=Sample(false,2);
                    Assert.AreEqual(Show(cold,replacement,12.2f,4),Show(roles,replacement,12.2f,4));
                    Assert.IsFalse(roles.SurveySocket(up,up.Units[0],true).HasValue);
                    roles.Begin(null,groups);
                    Assert.IsFalse(roles.SurveySocket(replacement,replacement.Units[0],true).HasValue);
                    Assert.AreEqual(moving,Show(roles,replacement,8,4));
                }
                finally
                {
                    Shader.SetGlobalFloat(clock,saved);
                    RidgeRoles.DestroyOwned(root);
                }
            }
        }

        // The sliding CU guard keeps one local stroke across all its native
        // levels. A parent write marks the child changed, so probe the local
        // writer separately while the head is stationary.
        private static void SlidingTubeFollowsHead()
        {
            var deck=new GameObject("Sliding guard").transform;
            try
            {
                using var parts=new RidgeRigParts();
                var fit=RidgeWalkerFit.For(Side.Custodians,Hull.Patrol,true);
                var material=Resources.Load<Material>("Valley/RidgeWorks");
                var weapon=new RidgeCombatMount(deck,Hull.Patrol,Side.Custodians,material,material,fit,parts);
                var head=deck.GetChild(0);
                var tube=head.Find("Sliding tube");
                var muzzle=tube.Find("Muzzle");
                var rest=tube.localPosition;
                var origin=new Vector3(2,.5f,-3);
                var aim=new Vector3(-2,.4f,9);
                var slide=typeof(RidgeCombatMount).GetMethod("Slide",Instance)!;
                void CheckRest(bool write)
                {
                    Assert.AreEqual(rest,tube.localPosition);
                    // An equal assignment can leave hasChanged false. Stage a
                    // distinct position so both a skip and a reset are observable.
                    var displaced=rest+Vector3.back;
                    try
                    {
                        tube.localPosition=displaced;
                        slide.Invoke(weapon,new object[] {Vector3.zero,false});
                        Assert.AreEqual(write ? rest : displaced,tube.localPosition);
                    }
                    finally { tube.localPosition=rest; }
                }
                deck.SetPositionAndRotation(origin+Vector3.up,Quaternion.Euler(5,49,0));
                weapon.Track(origin,aim,0,1);
                CheckRest(false);
                var first=muzzle.position;
                deck.SetPositionAndRotation(origin+Vector3.right,Quaternion.Euler(12,-34,0));
                weapon.Track(origin,-aim,0,2);
                Assert.AreNotEqual(first,muzzle.position);
                CheckRest(false);
                var ground=origin+Vector3.forward;
                var port=weapon.Fire(ground,aim,2);
                Assert.AreEqual(ground+(muzzle.position-origin),port);
                var sight=head.localRotation;
                const float now=2.0625f;
                float t=(now-2)/.16f;
                var kick=Vector3.back*(.68f*(.014f*(4*t*(1-t))));
                weapon.Track(origin,-aim,0,now);
                Assert.AreEqual(sight,head.localRotation);
                Assert.AreEqual(rest+kick*tube.localScale.z,tube.localPosition);
                var held=tube.localPosition;
                weapon.Track(origin+Vector3.up,aim,0,now);
                Assert.AreEqual(held,tube.localPosition);
                Assert.AreEqual(sight,head.localRotation);
                var levels=head.GetComponent<LODGroup>().GetLODs();
                Assert.AreEqual(RidgeLod.Count(head.name),levels.Length);
                foreach (var level in levels)
                {
                    Assert.AreEqual(2,level.renderers.Length);
                    Assert.AreEqual(tube,level.renderers[1].transform.parent);
                }
                weapon.Track(origin,Vector3.zero,0,2.25f);
                Assert.AreEqual(rest,tube.localPosition);
                CheckRest(false);
                weapon.Reset();
                CheckRest(true);
                weapon.Fire(ground,aim,3);
                weapon.Track(origin,-aim,0,3.0625f);
                Assert.AreNotEqual(rest,tube.localPosition);
                weapon.Reset();
                weapon.Track(origin,Vector3.zero,0,3.0625f);
                Assert.AreEqual(rest,tube.localPosition);
                Assert.AreEqual(Quaternion.identity,head.localRotation);
                CheckRest(false);
            }
            finally { RidgeRoles.DestroyOwned(deck.gameObject); }
        }

        // Core does not grant the Editor access to internal flight types.
        // Compare the real neutral Fire and LastPort producers to the host
        // without adding an engine dependency or a second client rule.
        private static void NeutralPatrolBores()
        {
            const BindingFlags hidden=BindingFlags.NonPublic|BindingFlags.Static;
            var core=typeof(RidgeScale).Assembly;
            var mount=core.GetType("Crossing.RidgeMountGeometry",true)!;
            var segment=core.GetType("Crossing.RidgeFlightSweep+Segment",true)!;
            var fitMount=mount.GetMethod("TryPatrol",hidden)!;
            var solve=mount.GetMethod("TryAim",Instance)!;
            var socket=typeof(RidgeRoles).GetNestedType("Fitting",BindingFlags.NonPublic)!.GetMethod("Socket",hidden)!;
            var basis=RidgeScale.Default.With(new RidgeScaleEdit("CU-Patrol",940,1300,1010),
                new RidgeScaleEdit("FS-Patrol",1020,1520,840));
            var changed=basis.With(new RidgeScaleEdit("CU-Patrol",depth:1700,height:1300),
                new RidgeScaleEdit("FS-Patrol",depth:2000,height:920));
            foreach (Side side in new[]{Side.Custodians,Side.FarShore})
            foreach (var scale in new[]{basis,changed})
            {
                var args=new object?[]{scale,side,null};
                Assert.IsTrue((bool)fitMount.Invoke(null,args)!);
                var fitting=RidgeWalkerFit.For(side,Hull.Patrol,true,scale);
                var station=(Vector3)socket.Invoke(null,new object[]{Hull.Patrol,side})!;
                var deck=new GameObject("Neutral Patrol bearing").transform;
                try
                {
                    using var parts=new RidgeRigParts();
                    var paint=Resources.Load<Material>("Valley/RidgeWorks");
                    var weapon=new RidgeCombatMount(deck,Hull.Patrol,side,paint,paint,fitting,parts);
                    var head=deck.GetChild(0);
                    var muzzle=head.Find(side==Side.Custodians ? "Sliding tube/Muzzle" : "Muzzle");
                    foreach (var face in new[]{(x:0,y:-1),(x:3,y:4)})
                    foreach (int z in new[]{0,1800})
                    {
                        var aim=new Vector3(3,z*.001f,8);
                        var line=Activator.CreateInstance(segment,Instance,null,new object[]{0,0,0,3000,-8000,z},null)!;
                        var request=new object?[]{line,face.x,face.y,null};
                        Assert.IsTrue((bool)solve.Invoke(args[2],request)!);
                        int Field(string name) => (int)segment.GetField(name,Instance)!.GetValue(request[3])!;
                        var expected=new Vector3(Field("X"),Field("Z"),-Field("Y"));
                        var heading=Quaternion.LookRotation(new Vector3(face.x,0,-face.y));
                        deck.SetPositionAndRotation(heading*Vector3.Scale(station,fitting.Body),heading);
                        weapon.Reset();
                        weapon.Track(Vector3.zero,aim,0,1);
                        var live=weapon.Fire(Vector3.zero,aim,1);
                        // Sub-mm seat and port rounding, integer world position
                        // and the angular change induced at this range.
                        Assert.Less((live*1000-expected).magnitude,3f,side+" mounted port");
                        // Stage only a direction from the authoritative line.
                        // Neither the launch point nor an actor is an aim target.
                        var direction=(aim-expected*.001f).normalized;
                        short Encode(float v) => (short)Mathf.RoundToInt(v*short.MaxValue);
                        var shot=new BattleEvent { Phase=RidgeEventPhase.Launch, Source=1, Target=-1,
                            Serial=1, LaunchSerial=1, BoreX=Encode(direction.x), BoreY=Encode(-direction.z),
                            BoreZ=Encode(direction.y) };
                        var bore=RidgeField.PatrolBore(shot);
                        weapon.PatrolLaunch(bore,1,0);
                        Assert.Less((head.forward-direction).magnitude,.00004f,side+" launch axis");
                        Assert.Less((muzzle.position*1000-expected).magnitude,3f,side+" launch port");
                        var rest=muzzle.position;
                        weapon.Track(Vector3.zero,-aim,0,1.0625f);
                        var kick=rest-muzzle.position;
                        Assert.Greater(Vector3.Dot(kick,bore),0,side+" recoil");
                        Assert.Less(Vector3.Cross(kick,bore).magnitude,.00001f,side+" recoil transverse");
                        deck.SetPositionAndRotation(Vector3.left,Quaternion.Euler(5,-31,3));
                        weapon.Track(Vector3.left,-aim,0,1.125f);
                        Assert.Less((head.forward-direction).magnitude,.00004f,side+" moving launch axis");
                        // LastPort has no heading input. Check it in its
                        // declared neutral frame, without synthesizing a pose.
                        if (face.x!=0) continue;
                        var last=RidgeCombatMount.LastPort(Hull.Patrol,side,station,Vector3.zero,aim,true,scale);
                        Assert.Less((last*1000-expected).magnitude,3f,side+" neutral port");
                    }
                }
                finally { RidgeRoles.DestroyOwned(deck.gameObject); }
            }
        }

        // Deliberately staged reports. No target exists. Reacquiring the same
        // source ID or receiving a delayed packet must not restart the stroke.
        private static void DisclosedGuardLaunch()
        {
            var root=new GameObject("Launch sighting");
            int clock=Shader.PropertyToID("_FieldTime");
            float saved=Shader.GetGlobalFloat(clock);
            try
            {
                using var roles=new RidgeRoles(root.transform);
                var groups=new RidgeMotion.ReportGroups();
                var roster=RidgeRoster.Pair(Side.Custodians,Side.FarShore,false);
                const int tick=90;
                DuelView Show(long sight,long after)
                {
                    var unit=new Contact { Id=7, Kind=Hull.Patrol, WorldScale=true, Health=1, Maximum=1,
                        Sighting=sight, SeenAfter=after };
                    var view=new DuelView { Tick=tick, Seat=0, Layout=RidgeMap.Reference, Map=Arena.Ridge,
                        CombatRules=RidgeCombatRules.Transit, EventSerial=3, Units=new[]{unit} }.WithRoster(roster);
                    roles.Begin(view,groups);
                    roles.Add(unit,Side.Custodians,Vector3.zero,Quaternion.identity,0,0);
                    roles.Draw();
                    return view;
                }
                Shader.SetGlobalFloat(clock,tick/(float)Duel.Rate);
                var first=Show(1,0);
                var tube=Array.Find(root.GetComponentsInChildren<Transform>(),p=>p.name=="Sliding tube")!;
                var rest=tube.localPosition;
                var shot=new BattleEvent { Phase=RidgeEventPhase.Launch, Source=7, Target=-1,
                    Tick=tick-1, Serial=2, LaunchSerial=2, BoreX=short.MaxValue };
                roles.PatrolLaunch(first,first.Units[0],shot);
                Assert.Less((tube.forward-Vector3.right).magnitude,.00001f);
                Assert.Less(tube.localPosition.z,rest.z,"coalesced launch began at zero age");
                var replacement=Show(2,2);
                var held=tube.localToWorldMatrix;
                Assert.AreEqual(rest,tube.localPosition);
                roles.PatrolLaunch(first,first.Units[0],shot);
                roles.PatrolLaunch(replacement,replacement.Units[0],shot);
                Assert.AreEqual(held,tube.localToWorldMatrix,"reacquired prior launch");
                shot.Serial=shot.LaunchSerial=3;
                shot.Tick=tick-Duel.Rate;
                roles.PatrolLaunch(replacement,replacement.Units[0],shot);
                Assert.AreEqual(held,tube.localToWorldMatrix,"expired recoil");
                shot.Tick=tick;
                shot.Source=-1;
                roles.PatrolLaunch(replacement,replacement.Units[0],shot);
                Assert.AreEqual(held,tube.localToWorldMatrix,"hidden source");
                shot.Source=7;
                roles.PatrolLaunch(replacement,replacement.Units[0],shot);
                Assert.Less((tube.forward-Vector3.right).magnitude,.00001f,"current launch");
            }
            finally
            {
                Shader.SetGlobalFloat(clock,saved);
                RidgeRoles.DestroyOwned(root);
            }
        }

        // Replay the previous two writes on a sibling with the same parent.
        // The firing solution stays owned by the mount. Exercise both a
        // traversing head and a partially recoiled one with a moving origin.
        [Test]
        public void CombinedHeadMatchesSeparateWrites()
        {
            NeutralPatrolBores();
            DisclosedGuardLaunch();
            foreach (Side side in new[] { Side.Custodians,Side.FarShore })
            foreach (Hull kind in new[] { Hull.Heavy,Hull.Patrol })
            foreach (bool scaled in new[] { true,false })
            {
                if (scaled && kind==Hull.Patrol && side==Side.Custodians)
                {
                    SlidingTubeFollowsHead();
                    continue;
                }
                var deck=new GameObject("Moving bearing").transform;
                try
                {
                    using var parts=new RidgeRigParts();
                    var fit=RidgeWalkerFit.For(side,kind,scaled);
                    var material=Resources.Load<Material>("Valley/RidgeWorks");
                    var weapon=new RidgeCombatMount(deck,kind,side,material,material,fit,parts);
                    var head=deck.GetChild(0);
                    var muzzle=head.Find("Muzzle");
                    var seat=head.localPosition;
                    var reference=new GameObject("Independent bearing").transform;
                    reference.SetParent(deck,false);
                    reference.localScale=head.localScale;
                    var position=new Vector3(2,.5f,-3);
                    var aim=new Vector3(-2,.4f,9);
                    deck.SetPositionAndRotation(position+Vector3.up,Quaternion.Euler(5,49,0));
                    void Compare(Vector3 point,Quaternion turn)
                    {
                        reference.localRotation=turn;
                        reference.localPosition=point;
                        Assert.AreEqual(reference.localPosition,head.localPosition);
                        Assert.AreEqual(reference.localRotation,head.localRotation);
                        Assert.AreEqual(reference.localToWorldMatrix,head.localToWorldMatrix);
                    }
                    weapon.Track(position,aim,1,1);
                    var local=deck.InverseTransformDirection(new Vector3(aim.x,0,aim.z));
                    local.y=0;
                    var yaw=Quaternion.LookRotation(local);
                    Compare(seat,yaw);
                    position+=Vector3.right;
                    weapon.Track(position,Vector3.zero,0,2);
                    Compare(seat,Quaternion.identity);
                    var ground=position+Vector3.forward;
                    var port=weapon.Fire(ground,aim,2);
                    // Legacy firing traverses only in yaw, without the raised pivot.
                    var firing=scaled
                        ? (Quaternion)typeof(RidgeCombatMount).GetField("firingTurn",Instance)!.GetValue(weapon)
                        : yaw;
                    var pivot=scaled && kind==Hull.Heavy ? Vector3.up*(RidgeCombatMount.Bearing*fit.Head.y) : Vector3.zero;
                    var station=seat+(pivot-firing*pivot);
                    Compare(station,firing);
                    Assert.AreEqual(ground+(muzzle.position-position),port);
                    const float now=2.0625f;
                    weapon.Track(position,Vector3.zero,1,now);
                    float t=(now-2)/.16f;
                    float kick=(side==Side.Custodians ? .68f : .86f);
                    // The unscaled Custodian Patrol has a fixed tube. Far
                    // Shore Patrols use a shorter stroke on the armoured seat.
                    if (kind==Hull.Patrol) kick*=side==Side.FarShore ? .5f : 0;
                    var slide=Vector3.back*(kick*(.014f*(4*t*(1-t))));
                    Compare(station+firing*(slide*reference.localScale.z),firing);
                    weapon.Reset();
                    weapon.Track(position,Vector3.zero,1,now);
                    Compare(seat,Quaternion.identity);
                }
                finally { RidgeRoles.DestroyOwned(deck.gameObject); }
            }
        }
    }
}
#endif
