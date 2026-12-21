#nullable enable
using System;
using System.Linq;

namespace Crossing
{
    public sealed partial class Duel
    {
        // Hold the same report for several searches. A new decision per
        // query takes the exact ordered path, without a chance to index it.
        internal static void VerifyFireSearch(DuelView view,Contact[] actors,bool compareTies=false) =>
            RidgeOpponent.VerifyFireSearch(view,actors,compareTies);

        internal static void CheckFireWork(DuelView v,Contact p,Contact close,int middle) =>
            RidgeOpponent.CheckFireWork(v,p,close,middle);

        private sealed partial class RidgeOpponent
        {
            [ThreadStatic] private static int aimed,guns;
            static partial void IndexedSurface(bool gun)
            {
                if(gun) guns++;
                else aimed++;
            }

            internal static void CheckFireWork(DuelView v,Contact p,Contact close,int middle)
            {
                using var plan=new Decision(v,(_,_)=>false);
                indexedAims=indexedExposures=0;
                for(int i=0;i<v.Units.Length && indexedAims==0;i++) plan.Target(p,false);
                aimed=guns=0;
                if(plan.Target(p,false)!=close || aimed!=1 ||
                    !plan.UnderFire(p.X,p.Y) || guns!=1 || plan.UnderFire(middle,p.Y) ||
                    guns!=1 || indexedExposures!=2)
                    throw new Exception($"Expected one surface per search, got {aimed} and {guns}");
            }

            [ThreadStatic] private static int indexedAims, indexedExposures;
            static partial void IndexedQuery(bool guns)
            {
                if(guns) indexedExposures++;
                else indexedAims++;
            }

            internal static void VerifyFireSearch(DuelView v,Contact[] actors,bool compareTies)
            {
                static bool Reject(int _,Directive __) => throw new Exception("Search issued an order");
                using var plan=new Decision(v,Reject);
                indexedAims=indexedExposures=0;
                for(int i=0;i<actors.Length;i++)
                {
                    var c=actors[i];
                    foreach(bool defend in new[]{true,false})
                    {
                        using var single=new Decision(v,Reject);
                        var actual=plan.Target(c,defend);
                        var ordered=single.Target(c,defend);
                        if(actual!=ordered || compareTies && !defend && actual!=v.Units[2])
                            throw new Exception($"Report order changed for {v.Seat}/{c.Id}/{defend} " +
                                $"expected {ordered?.Id}, selected {actual?.Id}");
                    }
                    int buffer=i%2==0 ? 0 : c.Reach;
                    bool exposed=plan.Guns.Any(gun=>
                    {
                        var shot=RidgeTargeting.PointLine(gun,c.X,c.Y);
                        return shot.Square<=Squared(v.Config.Reach(gun.Kind)+buffer) &&
                            (buffer>0 || v.Layout.FireLine(shot.X,shot.Y,c.X,c.Y));
                    });
                    if(plan.UnderFire(c.X,c.Y,buffer)!=exposed)
                        throw new Exception($"Exposure changed for {v.Seat}/{c.Id} with {buffer} mm buffer");
                }
                if(indexedAims==0 || !compareTies && indexedExposures==0)
                    throw new Exception("The indexed report was never queried");
            }
        }

        // Use the real controller command path, including a denied purchase.
        // This fixture stops after checking the first accepted purchase.
        internal bool DecisionBudget(int seat,int home)
        {
            var v=View(seat);
            using var plan=new RidgeOpponent.Decision(v,BotOrder);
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
        private static void FireSearchChecks(RidgeConfig cfg,int seat)
        {
            var view=ScaleBattle(cfg).View(seat);
            int rival=RidgeSeats.Rival(seat);
            var board=view.Layout;
            var random=new Random(68231+seat);
            int n=Duel.IndexedRoster;
            var actors=new Contact[n];
            var enemies=new Contact[2*n+1];
            int id=0;
            Contact Place(Hull kind,int side)
            {
                var c=ScalePiece(kind,RidgeLayout.OriginX+random.Next(-board.Margin,board.Margin),
                    random.Next(board.Top,board.Bottom),random.Next(3600),side);
                c.Id=++id;
                c.FaceX=random.Next(-1000,1001);
                c.FaceY=random.Next(-1000,1001);
                c.Reach=cfg.Reach(kind);
                return c;
            }
            var hulls=Enum.GetValues<Hull>();
            for(int i=0;i<n;i++)
            {
                actors[i]=Place(hulls[i%hulls.Length],seat);
                enemies[2*i]=Place(Hull.Patrol,rival);
                enemies[2*i+1]=Place(hulls[i%hulls.Length],rival);
            }
            enemies[^1]=Place(Hull.Scout,rival);
            actors[0].JammerId=enemies[^1].Id;
            view.Units=enemies.Concat(actors).ToArray();
            Duel.VerifyFireSearch(view,actors);
            // A newly disclosed report on the same tick has a different
            // shooter set, different order and a different jammer.
            Array.Reverse(enemies);
            actors[0].JammerId=0;
            enemies[1].BuildTicks=1;
            view.Units=actors.Concat(enemies).ToArray();
            Duel.VerifyFireSearch(view,actors);

            // A working bay outranks a closed bay on the same design.
            // A third design instead breaks a tie by ID. With these IDs the
            // winner depends on report order, even at identical distance.
            var p=actors.First(c=>c.Kind==Hull.Patrol);
            var open=actors.First(c=>board.FireLine(c.X,c.Y,c.X,c.Y));
            p.X=open.X; p.Y=open.Y;
            var maker=view.Rival==Side.Custodians ? Hull.Substation : Hull.Crane;
            var idle=Place(maker,rival);
            var other=Place(Hull.Depot,rival);
            var active=Place(maker,rival);
            active.Bay=1;
            foreach(var c in new[]{idle,other,active}) { c.X=p.X; c.Y=p.Y; }
            Require(view.Layout.FireLine(p.X,p.Y,p.X,p.Y),"Missing clear bay control");
            var distractors=Enumerable.Range(0,n).Select(_=>
            {
                var c=Place(Hull.Scout,rival);
                c.X=p.X+2*p.Reach; c.Y=p.Y;
                return c;
            }).ToArray();
            foreach(var order in new[]{new[]{active,other,idle},new[]{other,idle,active},new[]{idle,active,other}})
            {
                view.Units=order.Concat(distractors).Append(p).ToArray();
                Duel.VerifyFireSearch(view,Enumerable.Repeat(p,n).ToArray(),true);
            }
            // One close rival and a remote cluster. The gap is inside the
            // overall gun envelope so only branch pruning can skip the rows.
            int direction=p.X<RidgeLayout.OriginX ? 1 : -1;
            int middle=p.X+direction*2*p.Reach;
            var close=Place(Hull.Patrol,rival);
            close.X=p.X; close.Y=p.Y;
            foreach(var c in distractors)
            {
                c.Kind=Hull.Patrol;
                c.Reach=p.Reach;
                c.X=middle+direction*2*p.Reach;
            }
            view.Units=distractors.Append(close).Append(p).ToArray();
            Duel.CheckFireWork(view,p,close,middle);

            // The scale guard reserves room for opposing sweeps. Coordinates
            // can still overflow a signed subtraction between opposite edges.
            // These synthetic surfaces overlap across the home bank boundary.
            int width=int.MaxValue-4*RidgeSite.Access;
            var wide=RidgeScale.Default.With(new RidgeScaleEdit("CU-Base",width,RidgeSite.Access),
                new RidgeScaleEdit("FS-Base",width,RidgeSite.Access));
            var anchor=Place(Hull.Base,seat);
            anchor.X=RidgeLayout.OriginX; anchor.Y=board.MainY;
            anchor.Scale=wide; anchor.Heading=0;
            foreach(var c in distractors)
            {
                c.Kind=Hull.Base; c.Scale=wide; c.Heading=0;
                c.X=anchor.X+(seat==0 ? -1 : 1)*8*RidgeSite.Access;
                c.Y=anchor.Y;
            }
            view.Units=distractors.Append(anchor).ToArray();
            Require(RidgeTargeting.Line(anchor,distractors[0]).Square==0,"Non-overlapping wide control");
            Duel.VerifyFireSearch(view,Enumerable.Repeat(anchor,n).ToArray());
            Console.WriteLine($"PASS seat {seat} ordered vs indexed targeting, exposure, cut, wide overlap, pruning and three firing ties");
        }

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
                FireSearchChecks(cfg,seat);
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
