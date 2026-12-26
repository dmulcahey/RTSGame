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

        // Replay the previous two writes on a sibling with the same parent.
        // The firing solution stays owned by the mount. Exercise both a
        // traversing head and a partially recoiled one with a moving origin.
        [Test]
        public void CombinedHeadMatchesSeparateWrites()
        {
            foreach (Side side in new[] { Side.Custodians,Side.FarShore })
            foreach (Hull kind in new[] { Hull.Heavy,Hull.Patrol })
            foreach (bool scaled in new[] { true,false })
            {
                if (scaled && kind==Hull.Patrol && side==Side.Custodians) continue; // Independent sliding tube.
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
