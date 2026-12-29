#nullable enable
using System;
using System.Linq;
using static Crossing.RidgeLayout;

namespace Crossing
{
    public static partial class DuelChecks
    {
        // SupplyProof exercises direct orders. Repeat the interruption with the
        // player's standing policy, an empty hauler and a load already aboard.
        internal static void DelegatedSupply()
        {
            int fog = GridField("fog"), region = GridField("rareRegion");
            // Keep the entire short haul witnessed while the unworked river stays
            // outside sight. The later public fog change must expose it to both crews.
            var cfg = Preset((GridField("startAlloy"),500), (GridField("Depot.ticks"),30),
                (GridField("rareFronts"),1), (GridField("coastSeams"),1), (region,1), (GridField("rareRecovery"),100),
                (GridField("gatherTicks"),30), (fog,1),(GridField("worksEnabled"),0),(GridField("sightPercent"),60));
            for (int seat=0;seat<2;seat++)
            {
                var d=SupplyMatch(cfg,RidgeMap.Reference);
                var ids=d.View(seat).Units.Where(c=>c.Seat==seat && c.Kind==Hull.Worker).Select(c=>c.Id).ToArray();
                int builder=ids[0], carrier=ids[1], spare=ids[2];
                int inland=SupplyDepot(d,seat,builder,Mine(seat)+1);
                var map=d.View(seat).Layout;
                // Both river catchments are possible. The public class
                // identifies the resource without revealing a hidden site.
                var rivers=Enumerable.Range(0,map.DrySites)
                    .Where(i=>!map.CoastNode(i) && map.DepositClass(i).Type==2).ToArray();
                bool Hidden(DuelView v)=>rivers.Length>0 && rivers.All(i=>
                    !v.Observed(i) && !v.KnownSeam(i) && v.Remaining[i]<0);
                Contact C(int id) => Actor(d,seat,id);
                int edge=SlotCount-1;
                d.StageReach(carrier,map.PickupAt(inland,edge));
                d.StageReach(spare,map.PickupAt(inland,edge-1));
                var opening=d.View(seat);
                Require(opening.Observed(inland) && Hidden(opening),
                    "Supply scenario needs a witnessed mine and an unseen fallback");
                int start=opening.Remaining[inland], load=cfg.Load(true);
                Order(d,seat,Maneuver.Duty,carrier,(int)Duty.Rare);
                Until(d,Duel.Rate,()=>C(carrier).WorkTicks>0,"Carrier never began");
                Order(d,seat,Maneuver.Duty,spare,(int)Duty.Rare);
                Until(d,cfg.GatherTicks,()=>C(carrier).Cargo==load,"First carrier never collected");
                Require(C(spare).WorkTicks>0 && C(spare).Cargo==0 && C(spare).NodeId==inland &&
                    d.View(seat).Remaining[inland]==start-load && Hidden(d.View(seat)),
                    "Need two staggered workers at a witnessed inland deposit and a hidden river");
                int edit=d.Tick;
                Adjust(d,region,2);
                Require(d.Tick==edit && C(spare).Duty==Duty.Rare && C(spare).NodeId<0 && C(spare).WorkTicks==0 &&
                    C(carrier).Cargo==load && C(carrier).State==Work.Return && d.View(seat).DeliveredRare==0,
                    "Closing the yard canceled a load, paid early or retained a worker");
                Advance(d,Duel.Rate);
                Require(C(spare).NodeId<0 && C(spare).Standby==Standby.NoWork && Hidden(d.View(seat)),
                    "Automatic worker learned a hidden source");
                Until(d,20*Duel.Rate,()=>d.View(seat).DeliveredRare==load,"Could not return ore after closure");
                Adjust(d,fog,0);
                Advance(d,Duel.Rate);
                int river=C(carrier).NodeId;
                Require(rivers.Contains(river) && C(spare).NodeId==river && d.View(seat).KnownSeam(river),
                    $"Visible fallback {river} seat {seat}: carrier {C(carrier).NodeId}/{C(carrier).Standby}, spare {C(spare).NodeId}/{C(spare).Standby}");
                Require(d.View(seat).Observed(river) && (C(spare).TargetX,C(spare).TargetY)!=(C(carrier).TargetX,C(carrier).TargetY),
                    "Both workers claimed one loading place");
                Order(d,seat,Maneuver.Stop,spare);
                Adjust(d,region,1);
                Adjust(d,fog,1);
                Until(d,Duel.Rate,()=>C(carrier).NodeId==inland,"Reopened work not reclaimed");
                var end=d.View(seat);
                Require(C(spare).Duty==Duty.Off && C(spare).NodeId<0 && C(spare).State==Work.Idle &&
                    end.Remaining[inland]==start-load && end.DeliveredRare==load && end.Rare==cfg.StartRare+load,
                    "Reopening overrode Stop, replenished stock or repaid the same cargo");
            }
            Console.WriteLine("PASS both seats: known rare fallback only, distinct claims, delivered after closure, Stop kept, no refill");
        }
    }
}
