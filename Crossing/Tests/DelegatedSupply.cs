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
            const string owner = "RIDGE_SCENARIOS." + nameof(DuelChecks) + "." + nameof(DelegatedSupply);
            int fog = GridField("fog"), region = GridField("rareRegion");
            // Keep the entire short haul witnessed while the unworked river stays
            // outside sight. The later public fog change must expose it to both crews.
            var cfg = Preset((GridField("startAlloy"),500), (GridField("Depot.ticks"),30),
                (GridField("rareFronts"),1), (GridField("coastSeams"),1), (region,1), (GridField("rareRecovery"),100),
                (GridField("gatherTicks"),30), (fog,1),(GridField("worksEnabled"),0),(GridField("sightPercent"),60));
            for (int seat=0;seat<2;seat++)
            {
                string predicate=$"DelegatedSupply/seat-{seat}";
                var ground=Scenario.Situation.DepositSurvey(RidgeMap.Reference,$"delegated-supply-seat-{seat}",
                    $"{owner}/seat-{seat}",out var source);
                Require(ground.Scale.PhysicalRevision==source.GetProperty("PhysicalRevision").GetString(),
                    "Delegated supply physical profile changed");
                int requested=source.GetProperty("RequestedDraw").GetInt32();
                var d=SupplyMatch(cfg,ground,requested);
                var homes=source.GetProperty("HomePads").EnumerateArray().Select(value=>value.GetInt32());
                Require(d.Scale.PhysicalRevision==ground.Scale.PhysicalRevision &&
                    d.StartDraw==source.GetProperty("AssignedDraw").GetInt32() && d.Deployment?.RequestedDraw==requested &&
                    homes.SequenceEqual(Enumerable.Range(0,2).Select(participant=>d.View(participant).HomePad)) &&
                    d.CheckpointTerrain.SameSurvey(ground) && d.CheckpointTerrain.SameDeposits(ground),
                    "Delegated supply changed the realized opening");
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
                using var gameplay=Scenario.TimedGameplay(d,predicate);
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
                (int X,int Y)? carrierPost=null,sparePost=null;
                if(C(carrier).Standby==Standby.Unsafe && C(spare).Standby==Standby.Unsafe)
                {
                    // Revealed ore can still lack a route from the old yard. Prove
                    // that refusal before staging the separate, legal claim.
                    var exposed=d.View(seat);
                    var stands=(from id in rivers
                        where exposed.Observed(id) && exposed.KnownSeam(id) && exposed.Remaining[id]>0
                        from face in Enumerable.Range(0,SlotCount)
                        let point=exposed.Layout.PickupAt(id,face)
                        select (Id:id,Face:face,Point:point,
                            Carrier:d.PickupDutyCoverage(carrier,id,face),
                            Spare:d.PickupDutyCoverage(spare,id,face))).ToArray();
                    Require(stands.Length>0 && C(carrier).NodeId<0 && C(spare).NodeId<0 &&
                        C(carrier).Cargo==0 && C(spare).Cargo==0 &&
                        stands.All(x=>!(x.Carrier.Outbound && x.Carrier.Receiver) &&
                                      !(x.Spare.Outbound && x.Spare.Receiver)),
                        "An unsafe fallback hid an available haul or changed a crew claim");
                    int gap=exposed.Layout.Scale.Gap(Hull.Worker,Hull.Worker);
                    var pair=(from first in stands
                        where first.Carrier.Receiver && d.OpenForStage(carrier,first.Point.X,first.Point.Y)
                        from second in stands
                        where first.Id==second.Id && second.Spare.Receiver &&
                            d.OpenForStage(spare,second.Point.X,second.Point.Y)
                        let separation=Battlefield.Length(first.Point.X-second.Point.X,first.Point.Y-second.Point.Y)
                        where separation>=gap
                        orderby first.Id,separation descending
                        select (First:first,Second:second)).FirstOrDefault();
                    Require(pair.First.Carrier.Receiver && pair.Second.Spare.Receiver,
                        "The visible river has no independent pair of pickup and receiving approaches");
                    carrierPost=(C(carrier).X,C(carrier).Y);
                    sparePost=(C(spare).X,C(spare).Y);
                    d.StageReach(carrier,pair.First.Point);
                    d.StageReach(spare,pair.Second.Point);
                    Require(d.PickupDutyCoverage(carrier,pair.First.Id,pair.First.Face)==(true,true,true) &&
                        d.PickupDutyCoverage(spare,pair.Second.Id,pair.Second.Face)==(true,true,true),
                        "The staged fallback could not actually send both loads to a receiver");
                    Until(d,Duel.Rate,()=>C(carrier).NodeId>=0 && C(spare).NodeId>=0,
                        "Standing workers did not claim the lawful fallback");
                }
                int river=C(carrier).NodeId;
                Require(rivers.Contains(river) && C(spare).NodeId==river && d.View(seat).KnownSeam(river),
                    $"Visible fallback {river} seat {seat}: carrier {C(carrier).NodeId}/{C(carrier).Standby}, spare {C(spare).NodeId}/{C(spare).Standby}");
                Require(d.View(seat).Observed(river) && (C(spare).TargetX,C(spare).TargetY)!=(C(carrier).TargetX,C(carrier).TargetY),
                    "Both workers claimed one loading place");
                Order(d,seat,Maneuver.Stop,spare);
                if(carrierPost is {} formerCarrier && sparePost is {} formerSpare)
                {
                    Require(C(carrier).Cargo==0 && C(spare).Cargo==0,
                        "Fallback staging would move a collected load");
                    d.StageReach(carrier,formerCarrier);
                    d.StageReach(spare,formerSpare);
                }
                Adjust(d,region,1);
                Adjust(d,fog,1);
                Until(d,Duel.Rate,()=>C(carrier).NodeId==inland,"Reopened work not reclaimed");
                var end=d.View(seat);
                Require(C(spare).Duty==Duty.Off && C(spare).NodeId<0 && C(spare).State==Work.Idle &&
                    end.Remaining[inland]==start-load && end.DeliveredRare==load && end.Rare==cfg.StartRare+load,
                    "Reopening overrode Stop, replenished stock or repaid the same cargo");
                Scenario.ObserveOutcome(predicate, new {
                    end.DeliveredRare, StockGain = end.Rare-cfg.StartRare, Load = load,
                    Extracted = start-end.Remaining[inland], Duty = C(spare).Duty.ToString(),
                    Reopened = C(carrier).NodeId==inland
                }, owner);
            }
            Console.WriteLine("PASS both seats: known rare fallback only, distinct claims, delivered after closure, Stop kept, no refill");
        }
    }
}
