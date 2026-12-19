#nullable enable
using System;
using System.Linq;

namespace Crossing
{
    public sealed partial class Duel
    {
        // Use the real controller command path, including a denied purchase.
        // This fixture stops after checking the first accepted purchase.
        internal bool DecisionBudget(int seat,int home)
        {
            var v=View(seat);
            var plan=new RidgeOpponent.Decision(v,BotOrder);
            var purchase=new Directive(Maneuver.Train,home,(int)Hull.Worker);
            var denied=new Directive(Maneuver.Train,home,(int)Hull.Base);
            int before=plan.Quote(v.ResearchSite).Queued;
            if(!plan.Priced || plan.Issue(RidgeSeats.Rival(seat),purchase) || plan.Issue(seat,denied) ||
                !plan.Priced || plan.Alloy!=v.Stock || plan.Roster.Queued!=before ||
                !plan.Issue(seat,purchase) || plan.Priced) return false;
            var current=View(seat);
            var fresh=plan.Quote(current.ResearchSite);
            return plan.Priced && plan.Alloy==current.Stock && plan.Rare==current.Rare &&
                v.Stock-current.Stock==v.Config.Price(Hull.Worker) && fresh.Queued==before+1 &&
                fresh.Queued==RidgeRecruitment.From(current).Queued &&
                plan.Team.SequenceEqual(v.Units.Where(c=>c.Seat==seat)) &&
                plan.Seen.SequenceEqual(v.Units.Where(c=>c.Seat==RidgeSeats.Rival(seat))) &&
                plan.Team.All(c=>plan.Own(c.Id)==c) && plan.Seen.All(c=>plan.Own(c.Id)==null);
        }
    }

    public static partial class DuelChecks
    {
        internal static void RidgeDecisionChecks()
        {
            var cfg=CapacityRules(("startAlloy",1200),("fog",1),("thinkTicks",30),("reactionTicks",15));
            var d=CapacityGame(cfg,solo:false);
            using var tape=Scenario.Record(d,30,15,seed:68231);
            CapacityStart(d);
            d.Step();
            Until(d,cfg.ThinkTicks,()=>cfg.PlanDue(d.Tick),"No planning boundary");
            var source=tape.Capture();
            source.Verify();
            int tick=d.Tick;
            Require(cfg.PlanDue(tick),"Expected the common planning boundary");
            foreach(int seat in new[]{0,1})
            {
                int other=RidgeSeats.Rival(seat);
                int home=Own(d,seat,Hull.Base).Id;
                int rival=Own(d,other,Hull.Base).Id;
                var report=d.View(seat);
                var packet=SeatPacket(report);
                var workers=report.Units.Where(c=>c.Seat==seat && c.Kind==Hull.Worker).Select(c=>c.Id).ToHashSet();
                Require(!report.Units.Any(c=>c.Id==rival) && workers.Count!=0,"Opening needs hidden opponent and local workers");
                var price=Scenario.Fork(source,tick);
                Require(price.DecisionBudget(seat,home),"Stale price, ownership or queue after accepted command");

                var active=source.Fork(tick);
                var hidden=source.Fork(tick);
                var cancelled=source.Fork(tick);
                using var normal=Scenario.Record(active,15,15);
                using var privateJob=Scenario.Record(hidden,15,15);
                using var refund=Scenario.Record(cancelled,15,15);
                Order(hidden,other,Maneuver.Train,rival,(int)Hull.Worker);
                Order(cancelled,seat,Maneuver.Train,home,(int)Hull.Worker);
                int job=Actor(cancelled,seat,home).Jobs.Single().Id;
                Order(cancelled,seat,Maneuver.CancelJob,home,job);
                Require(SeatPacket(hidden.View(seat)).SequenceEqual(packet) &&
                    cancelled.View(seat).Stock==report.Stock && cancelled.View(seat).Rare==report.Rare &&
                    Actor(cancelled,seat,home).Queued==0,"Hidden order disclosed or cancellation changed available funds");
                for(int i=0;i<cfg.ThinkTicks*2;i++)
                {
                    active.Think(seat); hidden.Think(seat); cancelled.Think(seat);
                    active.Step(); hidden.Step(); cancelled.Step();
                }
                (int Tick,Directive Order,bool Accepted)[] Orders(MatchRecording history)
                {
                    var m=history.Capture();
                    m.Verify();
                    return m.Inputs.Where(x=>x.Seat==seat && x.Origin==InputOrigin.Controller)
                        .Select(x=>(x.Tick,x.Order,x.Accepted)).ToArray();
                }
                var expected=Orders(normal);
                var assignments=expected.Where(x=>x.Accepted && workers.Contains(x.Order.Unit)).ToArray();
                Require(assignments.Any(x=>x.Tick==tick) && expected.SequenceEqual(Orders(privateJob)) &&
                    expected.SequenceEqual(Orders(refund)) &&
                    active.OpponentBytes(seat).SequenceEqual(hidden.OpponentBytes(seat)) &&
                    active.OpponentBytes(seat).SequenceEqual(cancelled.OpponentBytes(seat)) &&
                    active.View(seat).Stock==cancelled.View(seat).Stock &&
                    active.View(seat).Rare==cancelled.View(seat).Rare &&
                    SeatPacket(report).SequenceEqual(packet),
                    "Hidden rival or cancelled job changed autonomous decisions, timing, memory or funds");
                Console.WriteLine($"PASS seat {seat}, seed 68231, {expected.Length} autonomous attempts, " +
                    $"{assignments.Length} worker orders, first at {assignments[0].Tick}, hidden and cancelled branches identical");
            }
        }
    }
}
