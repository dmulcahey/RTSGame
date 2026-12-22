#nullable enable
using System;
using System.Reflection;
using System.Runtime.Serialization;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Crossing.Editor
{
    public sealed class RidgeMotionTests
    {
        private static void Check(bool valid,string message)
        {
            if(!valid) throw new InvalidOperationException("Ridge motion: "+message);
        }

#if UNITY_INCLUDE_TESTS
        [NUnit.Framework.Test]
#endif
        public static void Verify()
        {
            HeldFramesDistinguishReplacementsLateReadersAndRewinds();
            PicksUseTheDisplayedWalkerAndRampOverride();
            ReassignedAndRevealedWalkersLoseTheirStride(1,Hull.Worker,0,false);
            ReassignedAndRevealedWalkersLoseTheirStride(0,Hull.Scout,0,false);
            ReassignedAndRevealedWalkersLoseTheirStride(0,Hull.Worker,(long)int.MaxValue+1,false);
            ReassignedAndRevealedWalkersLoseTheirStride(0,Hull.Worker,0,true);
            OnlyContinuousFerryAndBerthCanCarryAStance();
            FittingsRejectTransferredOwnersAndSkippedFrames();
        }

        // As in RidgeApertureTests, use level ground away from the origin.
        private static T Empty<T>() where T:class => (T)FormatterServices.GetUninitializedObject(typeof(T));
        private static readonly RidgeMap Map=RidgeMap.Reference.AtScale();
        private const int Tick=Duel.Rate;
        private static Contact Actor(int x=0,int seat=0,Hull kind=Hull.Worker,long sighting=0,int id=1) =>
            new() { Id=id,Seat=seat,Kind=kind,X=RidgeLayout.OriginX+3*RidgeLayout.Bank+x,Y=Map.MainY,
                WorldScale=true,Health=1,Maximum=1,Sighting=sighting };

        // Deliberately give both seats the same faction. ID, role, paint and
        // sighting alone cannot distinguish a transfer between these owners.
        private static DuelView Report(int tick,params Contact[] actors) =>
            new DuelView { Tick=tick,Map=Arena.Ridge,Layout=Map,Units=actors }.PairedView(Side.Custodians,Side.Custodians);

        private static void HeldFramesDistinguishReplacementsLateReadersAndRewinds()
        {
            var motion=new RidgeMotion();
            var valley=Empty<ValleyScene>();
            RidgePresentationFrame Sample(DuelView report)
            {
                var delta=motion.Advance(report,valley,0,0,true);
                var frame=motion.Frame;
                Check(ReferenceEquals(report,frame.Report) && motion.Seconds==frame.Seconds && delta==frame.Delta,"Frame differs from sampled pose.");
                return frame;
            }
            var view=Report(Tick,Actor());
            var first=Sample(view);
            var repeated=Sample(view);
            Check(repeated.Follows(first) && !repeated.Follows(repeated),"Repeated tick or duplicated sample.");
            var events=view.WithEvents(Array.Empty<BattleEvent>());
            events.Layout=RidgeMap.Reference.AtScale();
            Check(motion.Visible(events,view.Units[0]),"Detached survey rejected an event-only update.");
            var attached=Sample(events);
            Check(attached.Follows(repeated) && !attached.Follows(first),"Reader missed a frame.");

            var replacement=Report(Tick,Actor(100));
            Check(!motion.Visible(replacement,replacement.Units[0]),"Replacement inherited a stale pick.");
            var corrected=Sample(replacement);
            Check(corrected.Follows(attached) && corrected.Delta==0 &&
                motion[1].Position.x==RidgeField.World(replacement.Units[0].X,Map.MainY,Map.Station).x,
                "Held position correction missed.");
            Check(!motion.Visible(view.Units[0]) && !motion.Visible(view,view.Units[0]),"Old row picked the new pose.");

            var viewer=Report(Tick,Actor());
            viewer.SwitchPairedViewer(1);
            Check(!motion.Visible(viewer,viewer.Units[0]),"Pose crossed viewers.");
            var switched=Sample(viewer);
            Check(!switched.Follows(corrected),"Viewer kept prior history.");
            var grants=viewer.WithEvents(Array.Empty<BattleEvent>());
            grants.ControlMask=0;
            var revoked=Sample(grants);
            Check(!revoked.Follows(switched),"Mask change kept prior history.");
            var rewind=grants.WithEvents(Array.Empty<BattleEvent>());
            rewind.Tick--;
            Check(!motion.Visible(rewind,rewind.Units[0]),"Rewind picked a future pose.");
            var earlier=Sample(rewind);
            Check(!earlier.Follows(revoked) && earlier.Session!=revoked.Session,"Rewind kept motion history.");
            motion.Clear();
            Check(motion.Frame.Report==null && !motion.Visible(1),"Clear retained the report or walker.");
            var resumed=Sample(rewind);
            Check(resumed.Sequence>earlier.Sequence && !resumed.Follows(earlier),"Reused session after clearing.");
            var faction=rewind.WithEvents(Array.Empty<BattleEvent>()).PairedView(Side.FarShore,Side.Custodians);
            faction.ControlMask=rewind.ControlMask;
            Check(!Sample(faction).Follows(resumed) && motion[1].Faction==Side.FarShore,"Seat faction was stale.");
            var lost=Actor();
            lost.Health=0;
            Sample(Report(Tick,lost));
            Check(!motion.Visible(1) && motion.Groups.Company.Count==0,"A casualty remained visible.");
        }

        private static void PicksUseTheDisplayedWalkerAndRampOverride()
        {
            var valley=Empty<ValleyScene>();
            var motion=new RidgeMotion();
            var start=Report(Tick,Actor());
            var end=Report(Tick+1,Actor(1000));
            motion.Advance(start,valley,0,0,true);
            float x=motion[1].Position.x;
            Check(motion.Visible(end,end.Units[0]),"Continuous input lost its pick before the next render.");
            motion.Advance(end,valley,.5f/Duel.Rate,0,false);
            var pose=motion[1];
            Check(pose.Position.x>x && pose.Position.x<x+1 && pose.Travel>0,"Walker failed to interpolate.");
            var window=pose.Interpolation;
            Check(window.From.x==x && window.To.x==RidgeField.World(end.Units[0].X,Map.MainY,Map.Station).x &&
                window.Fraction>0 && window.Fraction<1 &&
                Vector2.Lerp(window.From,window.To,window.Fraction).Equals(new Vector2(pose.Position.x,pose.Position.z)),
                "Metal endpoints lost the pick's authorized samples or clock.");
            var owner=new GameObject("Sampled walker pick");
            try
            {
                var lens=owner.AddComponent<Camera>();
                lens.enabled=false;
                lens.transform.position=pose.Position-Vector3.forward*10;
                var rig=Empty<ViewRig>();
                var field=Empty<RidgeField>();
                const BindingFlags fields=BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic;
                typeof(ViewRig).GetField(nameof(ViewRig.Tactical),fields)!.SetValue(rig,lens);
                typeof(RidgeField).GetField("rig",fields)!.SetValue(field,rig);
                typeof(RidgeField).GetField("motion",fields)!.SetValue(field,motion);
                Vector3 Pixel() => RidgeSelection.Pixel(field,end,0);
                Check(lens.WorldToScreenPoint(pose.Position+Vector3.up*pose.Height)==Pixel(),"Pick missed the interpolated walker.");
                var ramp=new RidgeMotion.Passenger { Pose=pose };
                ramp.Pose.Position+=Vector3.right;
                motion.Disembark(1,ramp);
                Check(motion[1].Interpolation.Fraction==0,"The ramp reused a ground interpolation.");
                Check(lens.WorldToScreenPoint(ramp.Pose.Position+Vector3.up*pose.Height)==Pixel(),"Pick missed the ramp override.");
                motion.Advance(end,valley,0,0,false);
                Check(pose.Position==motion[1].Position,"Override changed the interpolation track.");
            }
            finally { Object.DestroyImmediate(owner); }
        }

        private static void ReassignedAndRevealedWalkersLoseTheirStride(int owner,Hull kind,long sighting,bool gap)
        {
            var motion=new RidgeMotion();
            var valley=Empty<ValleyScene>();
            void Sample(DuelView view) => motion.Advance(view,valley,0,0,true);
            Sample(Report(Tick,Actor()));
            Sample(Report(Tick+1,Actor(100)));
            Check(motion[1].Travel>0,"Expected a moving walker.");
            if(gap) Sample(Report(Tick+1));
            var next=Actor(100,owner,kind,sighting);
            var view=Report(Tick+1,next);
            Check(!motion.Visible(view,next),"Previous body supplied a pick.");
            Sample(view);
            Check(motion.Visible(view,next) && motion.Actor(1) is RidgeActorKey key && key.Equals(new RidgeActorKey(view,next)) &&
                motion[1].Travel==0 && motion[1].ContactPlane==Vector4.zero && motion[1].Interpolation.Fraction==0,
                $"Stale stride after owner {owner}, {kind}, sighting {sighting}, gap {gap}.");
        }

        private static void OnlyContinuousFerryAndBerthCanCarryAStance()
        {
            var motion=new RidgeMotion();
            var valley=Empty<ValleyScene>();
            var ship=Actor(kind:Hull.Ferry,id:2);
            void Sample(DuelView view) => motion.Advance(view,valley,0,0,true);
            RidgeMotion.Pose Deck(Contact boat,int slot,int tick=Tick+1,int ramp=0)
            {
                var view=Report(tick,boat);
                var rider=new Resident { Id=1,Host=boat.Id,Kind=Hull.Worker,DeckSlot=slot,Health=1,Maximum=1,Ramp=ramp };
                view.Residents=new[] {rider};
                Sample(view);
                Check(motion.Rider(boat.Id,1,out var pose) && !motion.Visible(1) &&
                    motion.Actor(1) is RidgeActorKey key && key.Equals(RidgeActorKey.Passenger(view,rider)),
                    "Passenger missing, exposed to picks or bound to the wrong ship.");
                return pose;
            }
            Sample(Report(Tick,Actor(),ship));
            Sample(Report(Tick+1,ship,Actor(100)));
            var stride=motion[1].Travel;
            Check(stride>0 && Deck(ship,1).Travel==stride,"Lost gait during boarding.");
            Sample(Report(Tick+1,Actor(100),ship));
            Check(stride==motion[1].Travel && !motion.Rider(ship.Id,1,out _) &&
                stride==Deck(ship,1).Travel,"Landing or reboarding interrupted the stance.");
            var replaced=Actor(kind:Hull.Ferry,id:ship.Id,sighting:1);
            Check(Deck(replaced,1).Travel==0 && Deck(replaced,1,Tick+2,100).Travel>0,
                "Ship sighting retained old motion or failed to resume.");
            Check(Deck(replaced,2,Tick+2).Travel==0 && Deck(replaced,2,Tick+3,100).Travel>0,
                "Berth change retained old motion or failed to resume.");
            var second=Actor(kind:Hull.Ferry,id:3,sighting:1);
            Check(Deck(second,2,Tick+3).Travel==0 && Deck(second,2,Tick+4,100).Travel>0,
                "Host change retained old motion or failed to resume.");
            Sample(Report(Tick+4,Actor(100)));
            Check(motion[1].Travel==0 && !motion.Rider(second.Id,1,out _),"A vanished host supplied a release pose.");
        }

        private static void FittingsRejectTransferredOwnersAndSkippedFrames()
        {
            var root=new GameObject("Fitting history");
            try
            {
                using var roles=new RidgeRoles(root.transform);
                var motion=new RidgeMotion();
                var valley=Empty<ValleyScene>();
                DuelView Present(int cargo)
                {
                    var actor=Actor();
                    actor.Cargo=cargo;
                    var view=Report(Tick,actor);
                    motion.Advance(view,valley,0,0,true);
                    roles.Begin(view,motion.Groups);
                    roles.Add(actor,view.Own,Vector3.zero,Quaternion.identity,0,0);
                    roles.Draw();
                    return view;
                }
                bool Unload(DuelView v) => roles.Handoff(v,v.Units[0],Vector3.up,false,2,Quaternion.identity);
                var loaded=Present(1);
                Check(roles.DamagePoint(loaded,loaded.Units[0]).HasValue,"Missing current equipment.");
                var transferred=Report(Tick+1,Actor(seat:1));
                Check(!roles.DamagePoint(transferred,transferred.Units[0]).HasValue,"Equipment crossed same-faction owners.");
                Check(Unload(Present(0)),"Lost a valid handoff.");
                Present(1);
                motion.Advance(Report(Tick),valley,0,0,true);
                Check(!Unload(Present(0)),"Handoff survived a missed frame.");
            }
            finally { Object.DestroyImmediate(root); }
        }
    }
}
