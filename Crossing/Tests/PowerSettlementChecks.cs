#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;

namespace Crossing
{
    public sealed partial class Duel
    {
        // Read the actual allocation at a phase boundary, not a fresh
        // preview after the producers have already spent their work tick.
        internal (int Supply,int Demand,int Used,int Compute,byte Held) Allocated(int seat,int actor)
        {
            var b=grid[seat];
            b.Held.TryGetValue(actor,out byte held);
            return (b.PowerSupply,b.PowerDemand,b.PowerUsed,b.ComputeUsed,held);
        }
    }

    public static partial class DuelChecks
    {
        internal static void PowerSettlementChecks()
        {
            var cfg=Preset((GridField("startAlloy"),1200),(GridField("startingGuards"),0),
                (GridField("fog"),0),(GridField("Worker.ticks"),30),
                (GridField("basePower"),2),(GridField("depotPower"),4),
                (GridField("towerPower"),2),(GridField("deployTicks"),3));
            var d=Match(cfg,true);
            var changes=new List<RidgeOrderResult>();
            d.OrderChanged+=changes.Add;
            var lane=d.GridLane();
            var home=new int[2];
            var depots=new int[2];
            var jobs=new Job[2];
            for(int s=0;s<2;s++)
            {
                home[s]=Own(d,s,Hull.Base).Id;
                depots[s]=d.ExtraWorks(s);
                Order(d,s,Maneuver.Train,home[s],(int)Hull.Worker);
                Order(d,s,Maneuver.Train,depots[s],(int)Hull.Worker);
                jobs[s]=Actor(d,s,home[s]).Jobs.Single();
                d.DamagePost(depots[s],1);
                int attacker=d.StageSiege(depots[s]);
                Order(d,1-s,Maneuver.Attack,attacker,depots[s]);
            }
            Order(d,0,Maneuver.Grid,0,RidgeGrid.Defence);
            var before=d.SaveState();
            var pre=d.View(0);
            int paid=cfg.StartAlloy-2*cfg.Price(Hull.Worker);
            bool volley=false,work=false;
            void Observe(RidgePhase phase)
            {
                if(phase==RidgePhase.Pursuit)
                    volley=d.Allocated(0,home[0])==(6,6,6,2,0) && d.Allocated(1,home[1])==(6,4,4,2,0);
                if(phase==RidgePhase.Victory)
                    work=d.Allocated(0,home[0])==(2,4,2,0,RidgeGrid.Power) && d.Allocated(1,home[1])==(2,2,2,1,0);
            }
            d.PhaseChanged+=Observe;
            d.Step();
            d.PhaseChanged-=Observe;
            var restored=Duel.RestoreState(before);
            restored.Step();
            Require(volley && work && pre.PowerUsed==6 && restored.SaveState().SequenceEqual(d.SaveState()) &&
                d.View(0).Events.Any(e=>e.Lethal && e.Target==lane.Target && e.Source==lane.Tower),
                "Pre-volley tower or post-casualty allocation changed on restore");
            for(int s=0;s<2;s++)
            {
                var bank=d.View(s);
                var producer=bank.Units.Single(c=>c.Id==home[s]);
                Require(bank.Stock==paid && bank.Rare==cfg.StartRare &&
                    bank.Events.Any(e=>e.Lethal && e.Target==depots[s] && e.Tick==d.Tick) &&
                    changes.Count(r=>r.Stage==RidgeOrderStage.Destroyed && r.Seat==s && r.Unit==depots[s])==1 &&
                    producer.Jobs.Single().Equals(jobs[s]) && producer.QueueTicks==jobs[s].Duration-s &&
                    producer.GridHeld==(s==0 ? RidgeGrid.Power : 0),
                    $"Simultaneous loss repriced a ticket or progressed the wrong producer on bank {s}");
                var cancel=new Directive(Maneuver.CancelJob,home[s],jobs[s].Id);
                Require(d.Apply(s,cancel) && !d.Apply(s,cancel) && d.View(s).Stock==paid+jobs[s].Alloy &&
                    changes.Count(r=>r.Stage==RidgeOrderStage.Cancelled && r.Seat==s && r.Ticket==jobs[s].Id)==1,
                    "Interrupted refund missing or repeated");
            }
            BlockedCircuit();
            EligibleFacility();
            Console.WriteLine("PASS volley and casualty grids, interrupted ticket and refund, blocked physical departure, identical restore");
        }

        private static void EligibleFacility()
        {
            var cfg=Preset((GridField("startAlloy"),1200),(GridField("queueLimit"),2),(GridField("fog"),0));
            var d=Match(cfg);
            int depot=d.ExtraWorks(0), hq=Own(d,0,Hull.Base).Id, enemy=Own(d,1,Hull.Base).Id;
            d.Step();
            int Next(params int[] ids)
            {
                var v=ShelterPacket(d,0);
                var facility=RidgeRecruitment.From(v).Next(v,ids,Hull.Worker,out int donor);
                Require(donor==0,"Unexpected refit on a paid order");
                return facility?.Id ?? 0;
            }
            Require(Next(enemy)==0 && Next(enemy,depot,hq)==hq && Next(depot)==depot,
                "A visible rival or unselected site replaced the requested producer");
            Order(d,0,Maneuver.Train,hq,(int)Hull.Worker);
            int first=Actor(d,0,hq).Jobs.Single().Id;
            Require(Next(hq,depot)==depot && Next(hq)==hq,"Busier producer became unavailable to its owner");
            Order(d,0,Maneuver.Train,hq,(int)Hull.Worker);
            int stock=cfg.StartAlloy-2*cfg.Price(Hull.Worker);
            Require(Next(hq)==0 && Next(hq,depot)==depot && Actor(d,0,depot).Jobs.Length==0 &&
                d.View(0).Stock==stock,"A busy queue stole or redirected a purchase");
            Order(d,0,Maneuver.CancelJob,hq,first);
            Require(Next(hq)==hq && Actor(d,0,hq).Jobs.Single().Id!=first &&
                d.View(0).Stock==stock+cfg.Price(Hull.Worker),"Cancelled slot remained stale");
        }

        private static void BlockedCircuit()
        {
            var cfg=Preset((GridField("startAlloy"),1200),(GridField("startingGuards"),0),
                (GridField("basePower"),2),(GridField("depotPower"),2),(GridField("towerPower"),4),
                (GridField("Worker.ticks"),30),(GridField("deployTicks"),3));
            var d=Match(cfg,true);
            int yard=d.ExtraWorks(0);
            var lane=d.GridLane();
            var occupants=d.PlugDoors(yard);
            var receipts=new List<RidgeOrderResult>();
            d.OrderChanged+=receipts.Add;
            Order(d,0,Maneuver.Train,yard,(int)Hull.Worker);
            var job=Actor(d,0,yard).Jobs.Single();
            int stock=cfg.StartAlloy-job.Alloy;
            d.Step();
            Order(d,0,Maneuver.Grid,0,RidgeGrid.Defence);
            Advance(d,3);
            var held=Actor(d,0,yard);
            Require(held.QueueTicks==job.Duration-1 && held.GridHeld==RidgeGrid.Power &&
                held.Jobs.Single().Equals(job) && d.View(0).Stock==stock,"Interrupted work changed its quote");
            Order(d,0,Maneuver.Grid,0,RidgeGrid.Production);
            Advance(d,held.QueueTicks+job.DeployTicks);
            Order(d,0,Maneuver.Grid,0,RidgeGrid.Defence);
            Advance(d,3);
            var blocked=d.View(0);
            var state=RidgeOrderResult.Current(blocked,yard,job.Id);
            Require(state.Stage==RidgeOrderStage.Blocked && state.Reason==RidgeReason.Exit &&
                blocked.Stock==stock && blocked.PowerUsed==cfg.TowerPower &&
                blocked.PowerDemand==cfg.TowerPower && Actor(d,0,lane.Tower).GridHeld==0,
                "Completed work consumed a live circuit or bypassed a blocked exit");
            int occupant=occupants[occupants.Length-1];
            var face=Actor(d,0,occupant);
            int count=blocked.Units.Count(u=>u.Seat==0 && u.Kind==Hull.Worker);
            March(d,0,occupant,(face.X+2600,face.Y));
            Until(d,150,()=>Actor(d,0,yard).Queued==0,"One manual departure failed to release the blocked job");
            var released=d.View(0);
            var delivered=receipts.Single(r=>r.Stage==RidgeOrderStage.Completed && r.Ticket==job.Id);
            Require(released.Stock==stock && At(Actor(d,0,delivered.Actor),(face.X,face.Y)) &&
                !d.Apply(0,new Directive(Maneuver.CancelJob,yard,job.Id)),
                "Release used an occupied exit, recharged or allowed a late refund");
            Advance(d,Duel.Rate);
            Require(d.View(0).Stock==stock && receipts.Count(r=>r.Settled)==1 &&
                d.View(0).Units.Count(u=>u.Seat==0 && u.Kind==Hull.Worker)==count+1,
                "Blocked departure produced an extra recruit or payment");
        }
    }
}
