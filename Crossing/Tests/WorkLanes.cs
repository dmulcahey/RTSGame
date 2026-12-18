#nullable enable
using System;
using System.Linq;
using static Crossing.RidgeLayout;

namespace Crossing
{
    public static partial class DuelChecks
    {
        // A real recruit reaches an already-full ore face. No units, money,
        // damage or map positions are injected after setup.
        internal static void WorkLanes()
        {
            for(int seat=0;seat<RidgeMap.Players;seat++)
            {
                int fog=GridField("fog");
                var cfg=Preset((GridField("Worker.ticks"),30),(GridField("startingWorkers"),SlotCount),
                    (GridField("startingGuards"),0),(GridField("alloyFronts"),2),(fog,1));
                var d=Match(cfg,true);
                var initial=d.View(seat);
                int home=Own(d,seat,Hull.Base).Id, node=HomeNode(initial.HomePad);
                var starters=initial.Units.Where(a=>a.Seat==seat && a.Kind==Hull.Worker).Select(a=>a.Id).ToArray();
                Contact Get(int id)=>Actor(d,seat,id);
                Order(d,seat,Maneuver.Train,home,(int)Hull.Worker);
                Until(d,cfg.Duration(Hull.Worker)+Duel.Rate,()=>Get(home).Queued==0,"New hauler blocked");
                int reserve=d.View(seat).Units.Single(a=>a.Seat==seat && a.Kind==Hull.Worker && !starters.Contains(a.Id)).Id;
                foreach(int id in starters.Append(reserve)) Order(d,seat,Maneuver.Duty,id,(int)Duty.Alloy);
                d.Step();
                var full=starters.Select(Get).ToArray();
                Require(full.All(u=>u.NodeId==node) && full.Select(u=>(u.TargetX,u.TargetY)).Distinct().Count()==SlotCount,
                    "Two allied haulers owned one pickup");
                Require(Get(reserve).NodeId<0 && Get(reserve).Standby==Standby.NoLane &&
                    !d.Apply(seat,new Directive(Maneuver.Gather,reserve,node)) && Get(reserve).Duty==Duty.Alloy,
                    "Overbooked a full yard or canceled duty on a refused order");
                int left=starters[0];
                Order(d,seat,Maneuver.Stop,left);
                Until(d,Duel.Rate,()=>Get(reserve).NodeId==node,"Released job remained reserved");
                Require(Get(left).Duty==Duty.Off && Get(left).NodeId<0 && Get(reserve).TargetX==full[0].TargetX &&
                    Get(reserve).TargetY==full[0].TargetY,"Reassigned the wrong vacancy");

                // Give this worker two known alternatives to the busy home.
                Adjust(d,fog,0);
                Order(d,seat,Maneuver.Duty,left,(int)Duty.Alloy);
                d.Step();
                Require(Get(left).NodeId==Mine(seat),"Ignored closer inland seam under identical safe supply");
                Adjust(d,fog,1);
                Until(d,Duel.Rate,()=>Get(left).NodeId<0 && Get(left).Standby==Standby.Unsafe,
                    "Lost visibility of a queued trip but kept following it");
                foreach(int id in starters.Append(reserve)) Order(d,seat,Maneuver.Stop,id);
                Adjust(d,fog,0);
                Advance(d,2*Duel.Rate);
                Require(starters.Append(reserve).Select(Get).All(u=>u.Duty==Duty.Off && u.State==Work.Idle && u.NodeId<0) &&
                    d.View(seat).Stock==initial.Stock-cfg.Price(Hull.Worker),"Revealing work restarted a canceled task");
            }
            Console.WriteLine("PASS home berths on both banks: full, refused order, single vacancy, nearer safe source, fog interrupted and group Stop");
        }
    }
}
