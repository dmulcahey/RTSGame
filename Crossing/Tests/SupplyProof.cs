#nullable enable
using System;
using System.Linq;
using static Crossing.RidgeLayout;

namespace Crossing
{
    public static partial class DuelChecks
    {
        // Isolate raw receipts from industrial bonuses and commissioning.
        // Both tests use solo Admin edits, deployed structures and ordinary orders.
        private static Duel SupplyMatch(RidgeConfig cfg,RidgeMap survey,int draw=0)
        {
            var game=Scenario.Open(Arena.Ridge,Side.FarShore,Side.Custodians,cfg,true,survey,deployments:draw);
            Require(game.Apply(0,Ready) && game.Apply(1,Ready) && game.AllActiveSeatsReady &&
                game.View(0).Layout.FreePlacement,"Supply scenario did not deploy");
            return game;
        }

        private static int SupplyDepot(Duel d,int seat,int builder,int basis)
        {
            int before=d.View(seat).Stock;
            var (lot,node)=StudyDepot(d,seat,builder,basis);
            int budget=4*RidgeHomestead.Radius*Duel.Rate/d.MarchSpeed(builder)+d.Config.Duration(Hull.Depot);
            Until(d,budget,()=>d.View(seat).Units.Any(c=>c.Seat==seat && c.Kind==Hull.Depot &&
                At(c,lot) && c.BuildTicks==0),"Unbuilt supply depot");
            Require(d.View(seat).Stock==before-d.Config.Price(Hull.Depot),"Unpaid supply depot");
            return node;
        }

        private static bool SupplyFace(Contact receiver,(int X,int Y) point)
        {
            var site=new RidgeSite(receiver);
            return Enumerable.Range(0,SlotCount).Any(i=>site.Delivery(i,true)==point ||
                site.Delivery(i,false)==point) ||
                Enumerable.Range(0,RidgeSite.Faces).Any(i=>site.Approach(i)==point);
        }

        // Rank the actual ordered pairs. For the diversion the first
        // receiver needs a nearby HQ and the second needs a distant one.
        // Deployment still validates the occupied start for both factions.
        private static int SupplyDraw(RidgeMap survey)
        {
            long Distance(int pad,int node)
            {
                var p=survey.Pad(pad);
                var mine=survey.Site(node);
                long dx=(long)p.X-mine.X,dy=(long)p.Y-mine.Y;
                return dx*dx+dy*dy;
            }
            return Enumerable.Range(0,survey.PairedDrawCount)
                .OrderBy(i=>Distance(survey.PairedHomes(i).First,Mine(0)))
                .ThenByDescending(i=>Distance(survey.PairedHomes(i).Second,Mine(1))).First();
        }

        internal static void SupplyProof()
        {
            int rate = GridField("alloyRecovery"), region = GridField("alloyRegion");
            // Use the single occupied survey. Scale the two regional budgets so
            // the first inland alloy seams still hold 200 and 100 after division.
            // This regression diverts a west load to a nearby HQ and
            // services both east minerals at a single depot. Keep those
            // three validated work faces when the rest of the draw varies.
            var survey=DirectedFrontage(RidgeMap.Reference,Mine(0),Mine(1),Mine(1)+1);
            int shares=survey.Shares(Mine(0));
            var cfg = Preset((GridField("frontierReserve"),0), (GridField("startAlloy"),500), (GridField("west.yardAlloy"),200*shares), (GridField("east.yardAlloy"),100*shares),
                (GridField("alloyLoad"),61), (GridField("rareLoad"),5), (GridField("gatherTicks"),15),
                (GridField("alloyFronts"),1), (region,1), (rate,95), (GridField("rareRecovery"),145),
                (GridField("Depot.ticks"),30), (GridField("Depot.hp"),30), (GridField("Worker.hp"),30),
                (GridField("worksEnabled"),0),(GridField("Patrol.damage"),48), (GridField("guardVsBuilding"),100), (GridField("startingGuards"),1));
            var d=SupplyMatch(cfg,survey,SupplyDraw(survey));
            var map=d.ResourceFixtureMap;
            int[] Crew(int s) => d.View(s).Units.Where(c=>c.Seat==s && c.Kind==Hull.Worker).Select(c=>c.Id).ToArray();
            int[] west = Crew(0), east = Crew(1);
            var home=Own(d,0,Hull.Base);
            int westGun=Own(d,0,Hull.Patrol).Id,eastGun=Own(d,1,Hull.Patrol).Id;
            Order(d,0,Maneuver.Stance,westGun,(int)FirePolicy.Hold);
            Order(d,1,Maneuver.Stance,eastGun,(int)FirePolicy.Hold);
            int a=SupplyDepot(d,0,west[0],Mine(0));
            int b=SupplyDepot(d,1,east[0],Mine(1));
            var yard=Own(d,0,Hull.Depot);
            var eastern=Own(d,1,Hull.Depot);
            int depot=yard.Id,cash=cfg.StartAlloy-cfg.Price(Hull.Depot);
            Require(d.SeamStock(a)==200 && d.SeamStock(b)==100,
                "Depletion control requires independent 200 and 100 alloy seams");
            // Build different private balances before the edit. West has 57.95 alloy, east 7.25 rare.
            Order(d,0,Maneuver.Gather,west[1],HomeNode(d.View(0).HomePad));
            Until(d,10*Duel.Rate,()=>d.View(0).Delivered>0,"missing home load");
            Order(d,0,Maneuver.Stop,west[1]);
            d.StageReach(east[1],map.PickupAt(b+1,0));
            Order(d,1,Maneuver.Gather,east[1],b+1);
            Until(d,60*Duel.Rate,()=>d.View(1).DeliveredRare>0,"missing rare load");
            Order(d,1,Maneuver.Stop,east[1]);
            void Balance(int seat,int alloy,int fraction)
            {
                var v=d.View(seat);
                Require(v.Stock==cash+alloy && v.Delivered==alloy && v.AlloyFraction==fraction &&
                    v.Rare==cfg.StartRare+7*seat && v.DeliveredRare==7*seat && v.RareFraction==25*seat,
                    $"supply seat {seat} tick {v.Tick}: {v.Stock}+{v.AlloyFraction}/100, rare {v.Rare}+{v.RareFraction}/100");
            }
            Balance(0,57,95); Balance(1,0,0);
            // Stagger the west extraction by exactly one pickup. Start on
            // legal, distinct lanes, letting production choose the receiver.
            int outer=SlotCount-1;
            for(int i=0;i<2;i++)
            {
                d.StageReach(west[2+i],map.PickupAt(a,outer-i));
                d.StageReach(east[2+i],map.PickupAt(b,outer-i));
            }
            Order(d,0,Maneuver.Gather,west[2],a);
            Order(d,1,Maneuver.Gather,east[2],b);
            Order(d,1,Maneuver.Gather,east[3],b);
            Advance(d,cfg.GatherTicks);
            Order(d,0,Maneuver.Gather,west[3],a);
            d.Step();
            bool Returning(int s,int id,Contact receiver,int load)
            {
                var u=Actor(d,s,id);
                return u.State==Work.Return && u.Cargo==load && u.CargoKind==0 &&
                    d.HarvestSample(id).Receiver==receiver.Id && SupplyFace(receiver,(u.TargetX,u.TargetY));
            }
            string Dispatch(int seat,int id)
            {
                var w=Actor(d,seat,id);
                return $"#{id} {w.State} node {w.NodeId} cargo {w.Cargo} work {w.WorkTicks} at ({w.X},{w.Y}) to ({w.TargetX},{w.TargetY}) receiver {d.HarvestSample(id).Receiver}";
            }
            Require(Returning(0,west[2],yard,61) && Returning(1,east[2],eastern,61) &&
                Returning(1,east[3],eastern,39) && Actor(d,0,west[3]).WorkTicks>0 &&
                d.View(0).Remaining[a]==139 && d.View(1).Remaining[b]==0,$"Expected loaded returns and active spare at {d.Tick}. " +
                $"{Dispatch(0,west[2])} {Dispatch(0,west[3])} {Dispatch(1,east[2])} {Dispatch(1,east[3])} ore {d.View(0).Remaining[a]}/{d.View(1).Remaining[b]}");
            var surveyed=d.View(0).Layout;
            int edit=d.Tick;
            // Ordinary trips stop for a newly sighted patrol. Commit the partial
            // load while its source is open and keep the same unpaid journey as
            // a safety control. The closed source cannot take a new order.
            var ordinary=Scenario.Staged(d.CaptureCheckpoint().Restore());
            int carrier=east[3];
            var direct=new Directive(Maneuver.Gather,carrier,b,flags:OrderFlags.Direct);
            Scenario.Order(d,1,direct);
            Require(Actor(d,1,carrier).Flags==OrderFlags.Direct && Returning(1,carrier,eastern,39),
                "Direct commitment replaced the loaded return");
            foreach(var game in new[]{d,ordinary})
            {
                Adjust(game,rate,135);
                Adjust(game,region,2);
            }
            Require(d.Tick==edit && !d.Paused && d.Config.RecoveryRate(true)==145 &&
                Actor(d,0,west[3]).NodeId<0 && Actor(d,0,west[3]).WorkTicks==0 &&
                !d.Apply(0,new Directive(Maneuver.Gather,west[3],a)) && d.SeamStock(a)==0 &&
                d.View(0).Remaining[a]==-1 && !d.View(0).Layout.TrySite(a,out _) &&
                Returning(0,west[2],yard,61) && Returning(1,east[2],eastern,61) &&
                Returning(1,east[3],eastern,39),"live edit disturbed cargo, left a claim or changed rare");
            Balance(0,57,95); Balance(1,0,0);

            // Place the two held patrols on open lines at the same projectile
            // stride. Firing, movement, impacts and casualties stay authoritative.
            int stride=d.GuardSpeedMmPerSecond/Duel.Rate;
            var site=new RidgeSite(yard);
            var westMap=d.View(0).Layout;
            var stand=Enumerable.Range(0,RidgeSite.ExitCount).Select(i=>site.ExitAt(i,stride))
                .First(p=>{
                    var wall=site.Nearest(p.X,p.Y);
                    return d.OpenForStage(eastGun,p.X,p.Y) && westMap.FireLine(p.X,p.Y,wall.X,wall.Y);
                });
            var target=Actor(d,1,east[2]);
            var eastMap=d.View(1).Layout;
            var ambush=new (int X,int Y)[]{(target.X+stride,target.Y),(target.X-stride,target.Y),
                (target.X,target.Y+stride),(target.X,target.Y-stride)}
                .First(p=>d.OpenForStage(westGun,p.X,p.Y) &&
                    eastMap.FireLine(p.X,p.Y,target.X,target.Y));
            foreach(var game in new[]{d,ordinary})
            {
                game.StageReach(eastGun,stand);
                game.StageReach(westGun,ambush);
                Order(game,1,Maneuver.Attack,eastGun,depot);
                Order(game,0,Maneuver.Attack,westGun,east[2]);
            }
            Until(ordinary,Duel.Rate,()=>Actor(ordinary,1,carrier).RouteHeld,
                "Ordinary return continued under an exposed patrol");
            var held=Actor(ordinary,1,carrier);
            Require(held.Standby==Standby.Unsafe && held.Flags==OrderFlags.None &&
                ordinary.View(1).Units.Any(c=>c.Id==westGun) && !ordinary.Apply(1,direct),
                "Unsafe return missed the visible threat or accepted a closed seam");
            Advance(ordinary,Duel.Rate);
            var parked=Actor(ordinary,1,carrier);
            Require(parked.RouteHeld && parked.Standby==Standby.Unsafe && At(parked,(held.X,held.Y)) &&
                parked.State==Work.Return && parked.Cargo==39 && parked.NodeId==b &&
                ordinary.HarvestSample(carrier).Receiver==eastern.Id && ordinary.View(1).Stock==cash &&
                ordinary.View(1).Delivered==0 && ordinary.View(1).AlloyFraction==0,
                "Safety hold lost the reserved load, moved or paid early");
            d.Step();
            bool Launched(int s,int id)=>d.View(s).Events.Count(e=>e.Tick==edit+1 &&
                e.Phase==RidgeEventPhase.Launch && e.Source==id)==1;
            Require(Launched(1,eastGun) && Launched(0,westGun) && Returning(1,east[2],eastern,61) &&
                Returning(0,west[2],yard,61),"Cargo or receiver lost before flight");
            Until(d,RidgeFlightPath.LongestLife,()=>d.View(0).Units.All(c=>c.Id!=depot) ||
                d.View(1).Units.All(c=>c.Id!=east[2]),"Supply strikes did not arrive");
            bool Killed(int s,int id) => d.View(s).Units.All(c=>c.Id!=id) && d.Tick>edit+1 &&
                d.View(s).Events.Count(e=>e.Tick==d.Tick && e.Phase==RidgeEventPhase.Impact &&
                    e.Target==id && e.Lethal)==1;
            Require(Killed(0,depot) && Killed(1,east[2]) && Returning(0,west[2],home,61) &&
                Returning(1,east[3],eastern,39),"receiver loss failed to divert the physical load");
            // The two real routes can finish in either order. On every tick,
            // require the complete balance and witness each first payment on
            // the receiving face. The killed carrier can never earn credit.
            bool Arrived(int seat,int id,Contact receiver,int load)
            {
                var u=Actor(d,seat,id);
                if(u.Cargo!=0)
                {
                    Require(u.Cargo==load && u.State==Work.Return &&
                        (seat!=1 || !u.RouteHeld && u.Flags==OrderFlags.Direct) &&
                        d.HarvestSample(id).Receiver==receiver.Id,"Cargo changed in transit");
                    return false;
                }
                Require(u.NodeId<0 && SupplyFace(receiver,(u.X,u.Y)),
                    "Remote unload or disabled seam reassigned");
                return true;
            }
            // Keep the short-haul limit. Verify the assigned paths reach
            // their receiving faces within it before waiting for payment.
            const int limit=100*Duel.Rate;
            Require(WorkLegTicks(d,0,Actor(d,0,west[2]))<=limit &&
                WorkLegTicks(d,1,Actor(d,1,east[3]))<=limit,
                $"Supply return exceeds the short-haul window on {map.Code}. {Dispatch(0,west[2])} {Dispatch(1,east[3])}");
            int westPaid=-1,eastPaid=-1;
            Until(d,limit,()=>{
                if(westPaid<0 && Arrived(0,west[2],home,61)) westPaid=d.Tick;
                if(eastPaid<0 && Arrived(1,east[3],eastern,39)) eastPaid=d.Tick;
                // 57.95 + 61 * 1.35 = 140.30. East receives only 39 * 1.35 = 52.65.
                if(westPaid<0) Balance(0,57,95); else Balance(0,140,30);
                if(eastPaid<0) Balance(1,0,0); else Balance(1,52,65);
                return westPaid>=0 && eastPaid>=0;
            },"Diverted alloy or partial delivery did not reach its receiver");
            // The unloaded worker can occupy the former seam while it is
            // closed. Reopening must not put a solid wall through that crew.
            // Walk to a clear, previously surveyed face after both receipts.
            var survivor=Actor(d,0,west[2]);
            var ore=surveyed.Site(a);
            var size=surveyed.Scale.DryOre(ore.Type);
            int margin=surveyed.Scale.Wall(survivor.Kind);
            bool Inside(int x,int y)=>Math.Abs(x-ore.X)<=size.HalfX+margin && Math.Abs(y-ore.Y)<=size.HalfY+margin;
            if(Inside(survivor.X,survivor.Y))
            {
                int revision=d.ConfigRevision;
                Require(!d.Apply(0,new Directive(Maneuver.Tune,region,1,revision)) &&
                    d.ConfigRevision==revision && d.Config[region]==2,"Reopening buried the unloaded crew");
                var now=d.View(0);
                var exit=Enumerable.Range(0,SlotCount).Select(i=>surveyed.PickupAt(a,i))
                    .Where(p=>!Inside(p.X,p.Y) && RidgeConvoy.Fits(now.Layout,survivor.Kind,p.X,p.Y) &&
                        !now.Units.Any(c=>c.Id!=survivor.Id && RidgeConvoy.LandMobile(c.Kind) &&
                            Duel.TargetOverlap(survivor.Kind,p.X,p.Y,c.Kind,c.X,c.Y,surveyed.Scale)))
                    .OrderBy(p=>Battlefield.Length(p.X-survivor.X,p.Y-survivor.Y)).First();
                Scenario.Order(d,0,new Directive(Maneuver.March,survivor.Id,exit.X,exit.Y,
                    flags:OrderFlags.Direct|OrderFlags.Exact));
                Until(d,Voyage(d,0,survivor.Id,exit),()=>At(Actor(d,0,survivor.Id),exit),
                    "Paid crew did not clear the disabled seam");
            }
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
            Scenario.ObserveOutcome("SupplyProof/direct-and-ordinary", new {
                Held = parked.RouteHeld, Standby = parked.Standby.ToString(), Preserved = parked.Cargo,
                DirectPaid = right.Delivered, DirectFraction = right.AlloyFraction,
                OrdinaryPaid = ordinary.View(1).Delivered
            }, "RIDGE_SCENARIOS.DuelChecks.SupplyProof");
            Scenario.ObserveOutcome("SupplyProof/depletion-and-return", new {
                WestRaw = left.Remaining[a], EastRaw = right.Remaining[b],
                WestPaid = left.Delivered, WestFraction = left.AlloyFraction,
                EastPaid = right.Delivered, EastFraction = right.AlloyFraction,
                Rare = right.DeliveredRare, right.RareFraction, PrivateAdmissionRefused = refused
            }, "RIDGE_SCENARIOS.DuelChecks.SupplyProof");
            Console.WriteLine($"PASS supply edit tick {edit}, unsafe return held, two lethal hits, west HQ 140.30 alloy at {westPaid}, east depot 52.65 alloy + 7.25 rare at {eastPaid}, raw 139/0");
        }
    }
}
