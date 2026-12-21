#nullable enable
using System;

namespace Crossing.Editor
{
    public sealed class RidgeFlightTests
    {
#if UNITY_INCLUDE_TESTS
        [NUnit.Framework.Test]
#endif
        public void CaptureWindowFollowsOnlyTheAuthorizedCursor()
        {
            var recorder=new DuelDesk.IssueFlight();
            object owner=new object();
            var v=new DuelView { Map=Arena.Ridge, Solo=true, Tick=10, Paused=true,
                Units=new[]{new Contact { Id=7 }}, EventSerial=13, EffectsThrough=12 }.PairedView();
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
            v.SwitchPairedViewer(1);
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

            v.SwitchPairedViewer(0);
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
