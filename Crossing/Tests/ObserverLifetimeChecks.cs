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

        internal bool HasFreshServiceNotice(int seat) => ServiceNotices(seat)==(1,1,1) &&
            recentShots[seat].ToArray().Any(e=>e.Tick==Tick && e.Repaired==1);
    }

    public static partial class DuelChecks
    {
        internal static void EventLifetime() => Checks.RunFamilies("ROSTER_LIFETIME");

        internal static IEnumerable<Checks.Family> EventLifetimeFamilies()
        {
            yield return Checks.Family.Probe(ServiceEventAge,"service-event-age");
            yield return Checks.Family.Probe(BoundedVolleyHistory,"bounded-volley");
            yield return Checks.Family.Probe(InterruptedRosterWatch,"interrupted-watch");
        }

        internal sealed record ServiceEventAgeInputs(int Tick,int Owner);

        internal static (Duel Game,ServiceEventAgeInputs Inputs) AuthorServiceEventAge()
        {
            const int count = RidgeCapacity.Participants, owner = count-1;
            var roster=new RidgeRoster(MatchFixtures.People(count));
            var survey=Scenario.Situation.Proposals(RidgeMap.Reference.ForRoster(roster));
            var game=new Duel(new RidgeDeployment(roster,survey,MatchFixtures.Rules(count)));
            Scenario.Record(game,watch:true);
            CommitRoster(game);
            game.ServiceNotice(owner);
            return (game,new ServiceEventAgeInputs(game.Tick,owner));
        }

        internal static bool AtServiceEventAgeCut(Duel game,ServiceEventAgeInputs inputs) =>
            inputs.Tick==1 && inputs.Owner==RidgeCapacity.Participants-1 && game.Tick==inputs.Tick &&
            game.SeatCount==RidgeCapacity.Participants && game.AllActiveSeatsReady && game.CanWatch &&
            game.StagedSource && game.HasFreshServiceNotice(inputs.Owner);

        private static void ServiceEventAge()
        {
            var (live,inputs)=Scenario.Situation.Load<ServiceEventAgeInputs>("service-event-age",startGameplay:false);
            int count=live.SeatCount,owner=inputs.Owner;
            int seats=BattleEvent.SeatWindow(live.Config,live.Participants);
            Require(seats==count*(live.Config.Capacity+live.Config.SiteLimit) && seats<=BattleEvent.Limit &&
                BattleEvent.ObserverWindow(live.Config,live.Participants)==Math.Max(RidgeCapacity.ObserverFloor,seats),
                "Event storage did not cover the admitted roster");
            byte[] start=live.SaveState();
            var skipped=Duel.RestoreState(start,live.Scale);
            // Neighbouring seats can exchange real shots during deployment.
            static int Repairs(DuelView v) => v.Events.Count(e=>e.Repaired>0);
            DuelView[] cut;
            byte[] packet;
            using(Scenario.TimedGameplay(live,"observed-service-expiry"))
            {
                cut=live.WatchReports();
                packet=SeatPacket(cut[owner+1]);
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
                    int expected=age<BattleEvent.RetentionTicks ? 1 : 0;
                    Require(Repairs(live.View(owner))==expected && Repairs(live.WatchReport(owner))==expected &&
                        Repairs(live.AudienceView())==expected,"Observer history changed at the wrong age");
                }
            }
            using(Scenario.TimedGameplay(skipped,"unread-service-expiry"))
            {
                for(int age=1;age<=BattleEvent.RetentionTicks;age++)
                {
                    skipped.Step();
                    int expected=age<BattleEvent.RetentionTicks ? 1 : 0;
                    Require(skipped.ServiceNotices(owner)==(expected,expected,expected),
                        $"Unread event history depended on a viewer at age {age}");
                }
                Require(skipped.SaveState().SequenceEqual(live.SaveState()) &&
                    packet.SequenceEqual(SeatPacket(cut[owner+1])) && Repairs(cut[0])==1 &&
                    skipped.View(owner).EventSerial==live.View(owner).EventSerial && live.View(owner).EventSerial>=cut[owner+1].EventSerial,"History high-water mark or held cut changed");
            }
            Scenario.ObserveOutcome("service-event-expiry",new
            {
                Seats=count,Owner=owner,Deadline=BattleEvent.RetentionTicks,
                Elapsed=live.Tick-inputs.Tick,UnreadElapsed=skipped.Tick-inputs.Tick,
                CurrentRepairs=Repairs(live.View(owner)),HeldFullRepairs=Repairs(cut[0]),HeldPrivateRepairs=Repairs(cut[owner+1]),
                LiveSerial=live.View(owner).EventSerial,UnreadSerial=skipped.View(owner).EventSerial,
                HeldSerial=cut[owner+1].EventSerial
            });
            Console.WriteLine($"PASS {count} seats, read-independent service expiry and retained cuts");
        }

        private static void BoundedVolleyHistory()
        {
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
            Console.WriteLine("PASS full volley rejection and expired volley retirement");
        }

        private static void InterruptedRosterWatch()
        {
            const int count=RidgeCapacity.Participants;
            const int perSecond=RidgeWatch.Maximum*Duel.Rate/RidgeWatch.Scale;
            Scenario.Isolated(()=>InterruptedWatch(new RidgeWatch(MatchFixtures.Create(count,computers:true)),
                (1_000_000L+perSecond-1)/perSecond));
            Console.WriteLine($"PASS {count} seats, interrupted Watch recovery");
        }
    }
}
