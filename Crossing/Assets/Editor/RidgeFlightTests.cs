#nullable enable
using System;
using System.Runtime.Serialization;
using UnityEngine;

namespace Crossing.Editor
{
    public sealed class RidgeFlightTests
    {
        // Staged public observations isolate the chassis from a contrary
        // gun target and displacement. Exercise the actual motion reader on
        // the same flat support used by RidgeMotionTests, without a scene.
#if UNITY_INCLUDE_TESTS
        [NUnit.Framework.Test]
#endif
        public static void TransitGuardFollowsTheDisclosedChassis()
        {
            const int t=Duel.Rate, guard=16, target=17, step=100;
            var map=RidgeMap.Reference;
            var valley=(ValleyScene)FormatterServices.GetUninitializedObject(typeof(ValleyScene));
            using var motion=new RidgeMotion();
            Contact Actor(int dx,int dy,int offset=0) => new Contact {
                Id=guard, Seat=1, Kind=Hull.Patrol, Health=1, Maximum=1,
                X=RidgeLayout.OriginX+37500+offset, Y=map.MainY,
                FaceX=dx, FaceY=dy, Sighting=1, FiringAt=target
            };
            DuelView Report(int tick,params Contact[] actors) =>
                new DuelView { Tick=tick, Map=Arena.Ridge, Layout=map, Units=actors }.PairedView();
            void Sample(DuelView view) => motion.Advance(view,valley,0,0,true);
            void Check(bool ok,string what)
            {
                if(!ok) throw new InvalidOperationException("Transit chassis: "+what);
            }
            void Facing(float expected,string what)
            {
                var p=motion[guard];
                Check(Mathf.Abs(Mathf.DeltaAngle(p.Heading,expected))<.01f &&
                    Mathf.Abs(Mathf.DeltaAngle(p.Facing,expected))<.01f,
                    $"{what}, expected {expected} degrees, got {p.Heading}/{p.Facing}.");
            }

            var other=Actor(-1,0,-4*step);
            other.Id=target;
            other.Seat=0;
            other.FiringAt=guard;
            var idle=Actor(1,0);
            var start=Report(t,idle,other);
            Check(!start.Reports(idle),"foreign control unexpectedly owns the Guard.");
            Sample(start);
            Facing(90,"a seek used the bank instead of the observed face");
            Sample(Report(t+1,Actor(1,0),other));
            Facing(90,"the gun turned its chassis toward a visible target");
            var reverse=Actor(1,0,-step);
            reverse.State=Work.Move;
            var move=Report(t+2,reverse);
            Sample(move);
            Facing(90,"reverse travel or a vanished target turned the chassis");
            Check(!motion.Visible(target) && motion[guard].Travel<0 && motion.Visible(move,reverse),
                "lost reverse stride or retained a hidden actor.");
            var turned=Report(t+3,Actor(0,-1,-2*step));
            var from=motion[guard].Position.x;
            motion.Advance(turned,valley,.5f/t,0,false);
            float fraction=(from-motion[guard].Position.x)/(step*.001f);
            Check(fraction>0 && fraction<1,"interpolation did not visit the turn.");
            Facing(Mathf.LerpAngle(90,0,fraction),"rotation and position sampled different intervals");
            Sample(turned);
            Facing(0,"the turn lagged the reported contact");
            var corrected=Report(t+3,Actor(-1,-1,-2*step));
            corrected.Paused=true;
            Sample(corrected);
            Facing(-45,"same-tick hold ignored a replacement");
            var atRest=motion[guard];
            motion.Advance(corrected,valley,1,0,false);
            Check(motion[guard].Heading==atRest.Heading && motion[guard].Travel==atRest.Travel &&
                motion[guard].Position==atRest.Position,"a repeated hold advanced the walker.");

            var dead=Actor(1,0);
            dead.Health=0;
            Sample(Report(t+4,dead));
            Check(!motion.Visible(guard) && !motion.Actor(guard).HasValue,"death retained a firing pose.");
            Sample(Report(t+5,Actor(0,0)));
            Facing(90,"zero face did not use the contact fallback");
            Check(motion[guard].Travel==0,"reveal inherited hidden travel.");
            Sample(start);
            Facing(90,"rewind inherited a future bearing");
            // A newly disclosed shore Guard has a world bearing even if
            // its prior samples belonged to a ferry's local coordinate frame.
            motion.Clear();
            var ship=Actor(1,0);
            ship.Id=target;
            ship.Seat=0;
            ship.Kind=Hull.Ferry;
            ship.FiringAt=-1;
            var deck=Report(t,ship);
            deck.Residents=new[] { new Resident { Id=guard,Host=ship.Id,Kind=Hull.Patrol,
                DeckSlot=1,Health=1,Maximum=1 } };
            Sample(deck);
            Check(motion.Rider(ship.Id,guard,out _),"resident control missing.");
            var landed=Actor(1,0);
            landed.Seat=0;
            landed.FiringAt=-1;
            var shore=Report(t+1,ship,landed);
            motion.Advance(shore,valley,.5f/t,0,false);
            Facing(90,"a ramp release interpolated from local zero");
            Check(!motion.Rider(ship.Id,guard,out _) && motion.Visible(shore,landed),
                "the Guard occupied both the ferry and the shore.");

            motion.Clear();
            Sample(Report(t,Actor(-1,0)));
            Facing(-90,"a fresh motion history retained a previous bearing");
        }

#if UNITY_INCLUDE_TESTS
        [NUnit.Framework.Test]
#endif
        public void CaptureWindowFollowsOnlyTheAuthorizedCursor()
        {
            var recorder=new DuelDesk.IssueFlight();
            object owner=new object();
            var game=new Duel(Arena.Ridge,Side.Custodians,Side.FarShore,solo:true);
            var commit=new Directive(Maneuver.Commit,1);
            if (!game.Apply(0,commit) || !game.Apply(1,commit))
                throw new InvalidOperationException("Could not open the paired capture fixture.");
            game.Step();
            if (!game.Apply(0,new Directive(Maneuver.Pause,1)))
                throw new InvalidOperationException("Could not pause the capture fixture.");

            // Stage one contact and exact event cursors for the recorder.
            // Each seat's deposit knowledge comes from its own published view.
            DuelView FrameView(int seat)
            {
                var shown=game.View(seat);
                return new DuelView {
                    Map=shown.Map, Solo=shown.Solo, Tick=shown.Tick, Paused=shown.Paused,
                    Seat=shown.Seat, Config=shown.Config, HomePad=shown.HomePad, Layout=shown.Layout,
                    Remaining=shown.Remaining, SurveyTicks=shown.SurveyTicks, ObservedSeams=shown.ObservedSeams,
                    Units=new[]{new Contact { Id=7 }}, EventSerial=13, EffectsThrough=12
                }.WithRoster(game.Participants,shown.ActiveMask);
            }
            var v=FrameView(0);
            int frame=0;
            double wall=0;
            void Sample(bool paused=false,double gap=.015,int applied=-1,int viewer=0)
            {
                recorder.Observe(owner,viewer,v,applied,paused,new MatchIssue.FlightFrame {
                    frame=++frame, wall=wall+=gap, x=frame, pendingOrders=3 });
            }
            MatchIssue Capture(int applied=-1,int viewer=0)
            {
                var issue=new MatchIssue(v,viewer,Array.Empty<int>(),0,IssueTest.None,applied);
                recorder.Attach(owner,issue);
                return issue;
            }

            const int history=MatchIssue.HistoryFrames, recovery=MatchIssue.RecoveryFrames;
            for (int i=0;i<2*history+17;++i) Sample();
            var before=Capture();
            if (before.hitchFrame!=-1 || before.flight.Length!=history || before.flight[0].frame!=frame-history+1 ||
                before.flight[history-1].frame!=frame) throw new InvalidOperationException("Lost rolling order.");
            Sample(gap:.125);
            int hitch=frame;
            for (int i=0;i<recovery+history;++i) Sample();
            Sample(true);
            for (int i=0;i<history;++i) Sample(true,1);
            var fault=Capture();
            if (fault.hitchFrame!=hitch || fault.flight.Length!=history+recovery ||
                fault.flight[history-1].gapMs!=125 || fault.flight[history].gapMs!=15)
                throw new InvalidOperationException("Lost the hitch or its recovery.");
            for (int i=0;i<fault.flight.Length;++i)
            {
                var f=fault.flight[i];
                if (f.frame!=hitch-history+i+1 || f.x!=f.frame || f.contacts!=1 || f.eventSerial!=13 ||
                    f.effectsThrough!=12 || f.pendingOrders!=3 || f.applied!=-1 || f.viewer!=0 || f.tick!=v.Tick)
                    throw new InvalidOperationException("Mixed frame, report, camera or cursor.");
            }

            recorder.Reset();
            Sample();
            Sample(true);
            for (int i=0;i<history;++i) Sample(true,1);
            Sample(gap:2);
            var resume=Capture();
            if (resume.flight.Length!=3 || !resume.flight[1].paused || resume.flight[2].gapMs!=0 || resume.hitchFrame!=-1)
                throw new InvalidOperationException("Paused frames obscured the issue or invented a hitch.");
            owner=new object();
            if (Capture().flight.Length!=0) throw new InvalidOperationException("Branch inherited previous history.");
            Sample(applied:4);
            Sample(applied:5,gap:.2);
            if (Capture(4).flight.Length!=0) throw new InvalidOperationException("Exported a future replay cursor.");
            Sample(applied:4);
            var rewind=Capture(4);
            if (rewind.flight.Length!=1 || rewind.hitchFrame!=-1 || rewind.flight[0].applied!=4)
                throw new InvalidOperationException("Same-tick rewind retained a later incident.");
            v=FrameView(1);
            if (Capture(4,1).flight.Length!=0) throw new InvalidOperationException("Foreign viewer inherited a window.");
            Sample(applied:4,viewer:1);
            if (Capture(4,1).flight.Length!=1) throw new InvalidOperationException("New seat lost its own sample.");
            Sample(applied:4,viewer:0);
            if (Capture(4,1).flight.Length!=0) throw new InvalidOperationException("Mismatched report was retained.");
            Sample(applied:4,viewer:1);
            recorder.Reset();
            if (Capture(4,1).flight.Length!=0 || fault.flight[history-1].frame!=hitch ||
                before.flight[history-1].frame!=hitch-1)
                throw new InvalidOperationException("A cut retained history or changed an in-flight export.");

            v=FrameView(0);
            var settings=new RidgeLocalSettings(new[]{"-batchmode"});
            if (!settings.TrySet("historyFrames",3) || !settings.TrySet("recoveryFrames",1) ||
                !settings.TrySet("hitchMs",50) || settings.TrySet("historyFrames",0) ||
                settings.TrySet("historyFrames",history+1) || settings.TrySet("recoveryFrames",recovery+1))
                throw new InvalidOperationException("Invalid diagnostic window contract.");
            for (int i=0;i<7;++i)
            {
                recorder.Configure(settings);
                Sample();
            }
            Sample(gap:.06);
            int trigger=frame;
            Sample();
            Sample();
            var shortWindow=Capture();
            if (shortWindow.hitchFrame!=trigger || shortWindow.flight.Length!=4 ||
                shortWindow.flight[0].frame!=trigger-2 || shortWindow.flight[3].frame!=trigger+1)
                throw new InvalidOperationException("Missed the configured stall or recovery.");
            settings.TrySet("historyFrames",1);
            settings.TrySet("recoveryFrames",0);
            recorder.Configure(settings);
            if (Capture().flight.Length!=0) throw new InvalidOperationException("Retained the preceding settings.");
            Sample();
            Sample(gap:.06);
            var single=Capture();
            if (single.flight.Length!=1 || single.hitchFrame!=frame || shortWindow.flight[2].frame!=trigger)
                throw new InvalidOperationException("A one-frame history lost its trigger.");
        }
    }
}
