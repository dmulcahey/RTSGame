#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;

namespace Crossing
{
    public sealed partial class Duel
    {
        // Inject just the notification. The ordinary service path authors both
        // streams, including the private owner and the original repair amount.
        internal void ServiceNotice(int owner)
        {
            using var edit = new Scenario.Edit(this);
            RidgeServiceEvent(units.First(u=>u.Seat==owner && u.Kind==Hull.Worker),
                units.First(u=>u.Seat==owner && u.Kind==Hull.Base),1);
        }

        // Inspect the queues before any read can mask stale retention.
        internal (int Local,int Observer,int Full) ServiceNotices(int seat) =>
            (recentShots[seat].ToArray().Count(e=>e.Repaired>0), audience![RidgeWatch.Index(seat,SeatCount)].ToArray().Count(e=>e.Repaired>0),
                audience[0].ToArray().Count(e=>e.Repaired>0));
    }

    public static partial class DuelChecks
    {
        internal static void EventLifetime()
        {
            const int count = RidgeCapacity.Participants, owner = count-1;
            var live = MatchFixtures.Create(count);
            int seats=BattleEvent.SeatWindow(true,live.Config,live.Participants);
            Require(seats==count*(live.Config.Capacity+RidgeCapacity.Sites) && seats<=BattleEvent.Limit &&
                BattleEvent.ObserverWindow(true,live.Config,live.Participants)==Math.Max(RidgeCapacity.ObserverFloor,seats),
                "Event storage did not cover the admitted roster");
            live.OpenAudience();
            CommitRoster(live);
            live.ServiceNotice(owner);
            byte[] start=live.SaveState();
            var skipped=Duel.RestoreState(start,live.Scale);
            var cut=live.WatchReports();
            var packet=SeatPacket(cut[owner+1]);
            // Neighbouring seats can exchange real shots during deployment.
            static int Repairs(DuelView v) => v.Events.Count(e=>e.Repaired>0);
            Require(Repairs(cut[0])==1 && cut[owner+1].Events.Single(e=>e.Repaired>0).Repaired==1 &&
                cut.Skip(1).Take(owner).All(report=>Repairs(report)==0),"Service crossed a private audience");
            var lens=new RidgeWatch.Lens();
            long original=cut[owner+1].EffectsThrough;
            var displayed=lens.Cut(cut[owner+1],owner);
            Require(displayed.EffectsThrough==cut[owner+1].EventSerial &&
                cut[owner+1].EffectsThrough==original,"A perspective cut mutated a held publication");
            for(int age=1;age<=BattleEvent.RetentionTicks;age++)
            {
                live.Step();
                skipped.Step();
                int expected=age<BattleEvent.RetentionTicks ? 1 : 0;
                Require(skipped.ServiceNotices(owner)==(expected,expected,expected),
                    $"Unread event history depended on a viewer at age {age}");
                Require(Repairs(live.View(owner))==expected && Repairs(live.WatchReport(owner))==expected &&
                    Repairs(live.AudienceView())==expected,"Observer history changed at the wrong age");
            }
            Require(skipped.SaveState().SequenceEqual(live.SaveState()) &&
                packet.SequenceEqual(SeatPacket(cut[owner+1])) && Repairs(cut[0])==1 &&
                skipped.View(owner).EventSerial==live.View(owner).EventSerial && live.View(owner).EventSerial>=cut[owner+1].EventSerial,"History high-water mark or held cut changed");
            var backlog=new BattleHistory();
            for(int i=0;i<BattleEvent.Limit;i++)
                BattleEvent.Retain(backlog,new BattleEvent{Tick=1,Serial=i+1},1,BattleEvent.Limit);
            bool refused=false;
            try { BattleEvent.Retain(backlog,new BattleEvent{Tick=1},1,BattleEvent.Limit); }
            catch(InvalidOperationException) { refused=true; }
            Require(refused && backlog.Count==BattleEvent.Limit && backlog.Peek().Serial==1,
                "An oversized volley silently overwrote a current event");
            BattleEvent.Retain(backlog,new BattleEvent{Tick=2},1,BattleEvent.Limit);
            Require(backlog.Count==1 && backlog.Peek().Tick==2,"History did not release the old volley");
            const int perSecond=RidgeWatch.Maximum*Duel.Rate/RidgeWatch.Scale;
            Scenario.Isolated(()=>InterruptedWatch(new RidgeWatch(MatchFixtures.Create(count,computers:true)),
                (1_000_000L+perSecond-1)/perSecond));
            Console.WriteLine($"PASS {count} seats, read-independent expiry, retained cuts, bounded volley and failure recovery");
        }
    }
}
