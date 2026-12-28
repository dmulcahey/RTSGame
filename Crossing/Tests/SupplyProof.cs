#nullable enable
using System;
using System.Linq;
using static Crossing.RidgeLayout;

namespace Crossing
{
    public static partial class DuelChecks
    {
        internal static void SupplyProof()
        {
            int rate = GridField("alloyRecovery"), region = GridField("alloyRegion");
            var cfg = Preset((GridField("startAlloy"),500), (GridField("west.yardAlloy"),200), (GridField("east.yardAlloy"),100),
                (GridField("alloyLoad"),61), (GridField("rareLoad"),5), (GridField("gatherTicks"),15),
                (GridField("alloyFronts"),1), (region,1), (rate,95), (GridField("rareRecovery"),145),
                (GridField("Depot.ticks"),30), (GridField("Depot.hp"),30), (GridField("Worker.hp"),30),
                (GridField("Patrol.damage"),35), (GridField("guardVsBuilding"),100), (GridField("startingGuards"),1));
            var d = Match(cfg,true);
            var map = d.View(0).Layout;
            int[] Crew(int s) => d.View(s).Units.Where(c=>c.Seat==s && c.Kind==Hull.Worker).Select(c=>c.Id).ToArray();
            int[] west = Crew(0), east = Crew(1);
            int yard = Yard(0), home = d.View(0).HomePad, a = Mine(0), b = Mine(1);
            int westGun = Own(d,0,Hull.Patrol).Id, eastGun = Own(d,1,Hull.Patrol).Id;
            int outer = SlotCount-1;
            // Seed positions only. The two depots are commissioned and paid for in play.
            d.SetObserverFixture(west[0],map.BuildAt(yard));
            d.SetObserverFixture(east[0],map.BuildAt(Yard(1)));
            d.SetObserverFixture(east[1],map.PickupAt(b+1,0));
            d.SetObserverFixture(west[2],map.PickupAt(a,outer));
            d.SetObserverFixture(west[3],map.PickupAt(a,outer-1));
            d.SetObserverFixture(east[2],map.PickupAt(b,outer));
            d.SetObserverFixture(east[3],map.PickupAt(b,outer-1));
            var edge = map.PickupAt(b,outer);
            d.SetObserverFixture(westGun,(edge.X+3500,edge.Y));
            Order(d,0,Maneuver.Stance,westGun,(int)FirePolicy.Hold);
            Order(d,1,Maneuver.Stance,eastGun,(int)FirePolicy.Hold);
            Order(d,0,Maneuver.Build,west[0],yard,(int)Hull.Depot);
            Order(d,1,Maneuver.Build,east[0],Yard(1),(int)Hull.Depot);
            Advance(d,cfg.Duration(Hull.Depot));
            int depot = Own(d,0,Hull.Depot).Id, cash = cfg.StartAlloy-cfg.Price(Hull.Depot);
            Require(Actor(d,0,depot).BuildTicks==0 && Own(d,1,Hull.Depot).BuildTicks==0,"unbuilt receiver");

            // Build different private balances before the edit. West has 57.95 alloy, east 7.25 rare.
            Order(d,0,Maneuver.Gather,west[1],HomeNode(home));
            Until(d,10*Duel.Rate,()=>d.View(0).Delivered>0,"missing home load");
            Order(d,0,Maneuver.Stop,west[1]);
            Order(d,1,Maneuver.Gather,east[1],b+1);
            Until(d,20*Duel.Rate,()=>d.View(1).DeliveredRare>0,"missing rare load");
            Order(d,1,Maneuver.Stop,east[1]);
            void Balance(int seat,int alloy,int fraction)
            {
                var v=d.View(seat);
                Require(v.Stock==cash+alloy && v.Delivered==alloy && v.AlloyFraction==fraction &&
                    v.Rare==cfg.StartRare+7*seat && v.DeliveredRare==7*seat && v.RareFraction==25*seat,
                    $"supply seat {seat} tick {v.Tick}: {v.Stock}+{v.AlloyFraction}/100, rare {v.Rare}+{v.RareFraction}/100");
            }
            Balance(0,57,95); Balance(1,0,0);
            Order(d,0,Maneuver.Gather,west[2],a);
            Order(d,1,Maneuver.Gather,east[2],b);
            Order(d,1,Maneuver.Gather,east[3],b);
            Advance(d,cfg.GatherTicks);
            Order(d,0,Maneuver.Gather,west[3],a);
            d.Step();
            bool Returning(int s,int id,int pad,int load)
            {
                var u=Actor(d,s,id);
                return u.State==Work.Return && u.Cargo==load && u.CargoKind==0 &&
                    Enumerable.Range(0,SlotCount).Any(i=>map.DeliveryAt(pad,i,true)==(u.TargetX,u.TargetY));
            }
            Require(Returning(0,west[2],yard,61) && Returning(1,east[2],Yard(1),61) &&
                Returning(1,east[3],Yard(1),39) && Actor(d,0,west[3]).WorkTicks>0 &&
                d.View(0).Remaining[a]==139 && d.View(1).Remaining[b]==0,"expected loaded returns and active spare");
            int edit=d.Tick;
            Adjust(d,rate,135);
            Adjust(d,region,2);
            Require(d.Tick==edit && !d.Paused && d.Config.RecoveryRate(true)==145 &&
                Actor(d,0,west[3]).NodeId<0 && Actor(d,0,west[3]).WorkTicks==0 &&
                !d.Apply(0,new Directive(Maneuver.Gather,west[3],a)) && d.View(0).Remaining[a]==0 &&
                Returning(0,west[2],yard,61) && Returning(1,east[2],Yard(1),61) &&
                Returning(1,east[3],Yard(1),39),"live edit disturbed cargo, left a claim or changed rare");
            Balance(0,57,95); Balance(1,0,0);

            d.SetObserverFixture(eastGun,new RidgeSite(Actor(d,0,depot)).ExitAt(0,3500));
            Order(d,1,Maneuver.Attack,eastGun,depot);
            Order(d,0,Maneuver.Attack,westGun,east[2]);
            d.Step();
            bool Launched(int s,int id)=>d.View(s).Events.Count(e=>e.Tick==edit+1 &&
                e.Phase==RidgeEventPhase.Launch && e.Source==id)==1;
            Require(Launched(1,eastGun) && Launched(0,westGun) && Returning(1,east[2],Yard(1),61) &&
                Returning(0,west[2],yard,61),"Cargo or receiver lost before flight");
            Until(d,RidgeFlightPath.LongestLife,()=>d.View(0).Units.All(c=>c.Id!=depot) ||
                d.View(1).Units.All(c=>c.Id!=east[2]),"Supply strikes did not arrive");
            bool Killed(int s,int id) => d.View(s).Units.All(c=>c.Id!=id) && d.Tick>edit+1 &&
                d.View(s).Events.Count(e=>e.Tick==d.Tick && e.Phase==RidgeEventPhase.Impact &&
                    e.Target==id && e.Lethal)==1;
            Require(Killed(0,depot) && Killed(1,east[2]) && Returning(0,west[2],home,61) &&
                Returning(1,east[3],Yard(1),39),"receiver loss failed to divert the physical load");
            // Reject credit on any preceding tick and require the actual receiving face at payment.
            bool Arrived(int s,int id,int pad)
            {
                var u=Actor(d,s,id);
                if(u.Cargo!=0) return false;
                Require(u.NodeId<0 && Enumerable.Range(0,SlotCount).Any(i=>At(u,map.DeliveryAt(pad,i,true))),
                    "remote unload or disabled seam reassigned");
                return true;
            }
            Until(d,10*Duel.Rate,()=>{
                Balance(0,57,95);
                if(Arrived(1,east[3],Yard(1))) return true;
                Balance(1,0,0); return false;
            },"partial load did not reach the surviving depot");
            Until(d,100*Duel.Rate,()=>{
                Balance(1,52,65);
                if(Arrived(0,west[2],home)) return true;
                Balance(0,57,95); return false;
            },"west convoy failed to divert home");
            // 57.95 + 61 * 1.35 = 140.30. East receives only 39 * 1.35 = 52.65.
            Balance(0,140,30); Balance(1,52,65);
            Adjust(d,region,1);
            Advance(d,Duel.Rate);
            Balance(0,140,30); Balance(1,52,65);
            var left=d.View(0); var right=d.View(1);
            Require(left.Observed(a) && right.Observed(b) && left.Remaining[a]==139 && right.Remaining[b]==0,
                "reopened seam restored extracted or lost cargo");
            SeatPacket(left);
            // Live edits are solo only. There is deliberately no guest
            // connection for the bot. Invited-seat packets run in JobClaims.
            bool refused=false;
            try { SeatPacket(right); }
            catch(System.IO.InvalidDataException) { refused=true; }
            Require(refused,"solo bot admission");
            Order(d,0,Maneuver.Gather,west[3],a);
            Console.WriteLine($"PASS supply edit tick {edit}, two lethal hits, west HQ 140.30 alloy, east depot 52.65 alloy + 7.25 rare, raw 139/0");
        }
    }
}
