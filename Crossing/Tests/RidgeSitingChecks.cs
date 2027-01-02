#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using static Crossing.RidgeLayout;

namespace Crossing
{
    public static partial class DuelChecks
    {
        internal const string SiteTrialCrossingRecipe="site-trial-compact-crossing";
        internal sealed record SiteTrialCrossingLane(int Seat,int Actor,string Name,int X,int Y);
        internal sealed record SiteTrialCrossingInputs(ulong Survey,int Patrol,int StandX,int StandY,int TowerX,int TowerY,
            SiteTrialCrossingLane[] Lanes,int[] Prospects,string AfterOrder);

        internal static bool AtSiteTrialCrossingCut(Duel game,SiteTrialCrossingInputs inputs)
        {
            var land=game.CheckpointTerrain;
            var patrol=game.View(1).ReportedContact(inputs.Patrol);
            return game.Tick==0 && game.SourceSeed==615 && game.StartDraw==32 && game.SeatCount==2 &&
                !game.Solo && !game.StagedSource && !game.AllActiveSeatsReady && land.HasPrivateDeposits &&
                land.Code=="6AB2C631" && land.SurveyStamp==inputs.Survey &&
                patrol is { Seat:1, Kind:Hull.Patrol } && !At(patrol,(inputs.StandX,inputs.StandY)) &&
                inputs.Lanes.Length==6 && inputs.Prospects.Length==2 && inputs.Prospects.All(node=>node>=0) &&
                inputs.Lanes.Select(lane=>lane.Actor).Distinct().Count()==6 &&
                Enumerable.Range(0,2).All(seat=>inputs.Lanes.Count(lane=>lane.Seat==seat)==3 &&
                    inputs.Lanes.Count(lane=>lane.Seat==seat && lane.Name=="prospect")==1);
        }

        internal static (Duel Game,SiteTrialCrossingInputs Inputs) PrepareSiteTrialCrossing(RecordedMatch history)
        {
            Require(history.StartTick==0 && history.Seed==615 && !history.Staged && history.InputCount>0,
                "Expected the retained compact tower crossing history");
            var input=history.Input(0);
            var order=input.Order;
            var exact=new Directive(Maneuver.FoundHome,order.Unit,order.X,order.Y,flags:OrderFlags.Exact);
            Require(input is { Tick:0, Seat:1, Accepted:true, Origin:InputOrigin.Player } &&
                order.Unit>0 && order.Same(exact),
                "Compact crossing source did not begin with the accepted Patrol order");
            var game=history.Fork(0,0);
            var preview=game.CaptureCheckpoint().Restore();
            var view=preview.View(1);
            var patrol=view.Units.Where(c=>c.Seat==1 && c.Kind==Hull.Patrol).OrderBy(c=>c.Id).First();
            var tower=OpportunityTower(view,RidgeHomestead.FoundingHQ(view,1)!,RidgeHomestead.OpeningId(1,SlotCount),
                patrol,out var stand);
            Require(tower.HasValue && patrol.Id==order.Unit && stand==(order.X,order.Y),
                "The retained order no longer identifies the selected tower and Patrol clearance");
            Scenario.Order(preview,1,order);
            var after=history.Fork(0,1).SaveState();
            Require(At(Actor(preview,1,patrol.Id),stand) && preview.SaveState().SequenceEqual(after),
                "The Patrol must reach the exact tower stand in the retained state");
            var lanes=new System.Collections.Generic.List<(int seat,int id,string name,(int X,int Y) target)>();
            var prospects=new int[preview.SeatCount];
            for(int seat=0;seat<preview.SeatCount;seat++)
                Require(TryOpportunityLanes(preview.View(seat),lanes,out prospects[seat],out string refusal),
                    $"The retained compact draw has no complete Patrol itinerary for seat {seat}: {refusal}");
            var lot=tower!.Value;
            var inputs=new SiteTrialCrossingInputs(game.CheckpointTerrain.SurveyStamp,order.Unit,stand.X,stand.Y,lot.X,lot.Y,
                lanes.Select(lane=>new SiteTrialCrossingLane(lane.seat,lane.id,lane.name,lane.target.X,lane.target.Y)).ToArray(),
                prospects,ScenarioFiles.Hash(after));
            Require(AtSiteTrialCrossingCut(game,inputs),"The retained compact crossing has the wrong pre-order state");
            return (game,inputs);
        }

        internal static void SiteTrial()
        {
            foreach(var block in SiteTrialBlocks()) block.Run();
        }

        private static void ObserveSiting(string owner,string predicate,object facts) =>
            Scenario.ObserveOutcome(predicate,facts,$"SITING.DuelChecks.SiteTrial.{owner}");

        internal static IEnumerable<(string Name,Action Run)> SiteTrialBlocks()
        {
            yield return ("CompactCrossing",CompactCrossing);
            yield return (nameof(HaulFrontage),HaulFrontage);
            yield return (nameof(DisplacedPickup),DisplacedPickup);
            foreach(bool compact in new[]{false,true})
            foreach(bool expanded in new[]{false,true})
            foreach(bool rich in new[]{false,true})
            {
                // Both expanded compact charts exceeded the worker deadline
                // as a single case. Keep each paired draw intact and make
                // the four independent ranges resumable through the runner.
                string chart=$"{nameof(FreeDeployment)}.{(compact?"Compact":"Wide")}." +
                    $"{(expanded?"Expanded":"Standard")}.{(rich?"Rich":"Normal")}";
                int blocks=compact && expanded ? 4 : 1;
                for(int i=0;i<blocks;i++)
                {
                    int block=i;
                    yield return (blocks==1 ? chart : $"{chart}.{block}",
                        ()=>FreeDeployment(compact,expanded,rich,block,blocks));
                }
            }
            yield return (nameof(PaidDeploymentLots),PaidDeploymentLots);
            yield return (nameof(AutonomousSites),AutonomousSites);
            foreach(int seat in new[]{0,1})
            {
                yield return ($"{nameof(FreeReservations)}.{seat}",()=>FreeReservations(seat));
                yield return ($"{nameof(FreeMemory)}.{seat}",()=>FreeMemory(seat));
            }
            yield return ("FreeReservations.Held",FreeHeldReservation);
            yield return (nameof(FreeSupply),FreeSupply);
            yield return (nameof(FreeBankChecks),FreeBankChecks);
            yield return (nameof(FreeCampus),FreeCampus);
            yield return (nameof(TerrainOccupancy),TerrainOccupancy);
        }

        // The retained draw demonstrates the tower journey, but is not
        // the original first fit on these private deposits. Keep that prefix
        // as a separate adverse check without advancing either simulation.
        private static void VerifyCompactFirstFitRefusal(Duel retained)
        {
            const int requested=0;
            var survey=retained.CheckpointTerrain.DepositGround();
            var trial=new Duel(Arena.Ridge,Side.Custodians,Side.FarShore,
                survey:survey,deployments:requested);
            var deployment=trial.Deployment!;
            Require(trial.Config.Digest==retained.Config.Digest &&
                trial.CheckpointTerrain.SameSurvey(survey) && trial.CheckpointTerrain.SameDeposits(survey) &&
                deployment.RequestedDraw==requested && deployment.AssignedDraw==requested &&
                trial.StartDraw!=retained.StartDraw,"Compact first-fit control changed the opening authority");

            var initial=new[]{trial.View(0),trial.View(1)};
            var rival=initial[1];
            var patrol=rival.Units.Where(c=>c.Seat==1 && c.Kind==Hull.Patrol).OrderBy(c=>c.Id).First();
            var tower=OpportunityTower(rival,RidgeHomestead.FoundingHQ(rival,1)!,
                RidgeHomestead.OpeningId(1,SlotCount),patrol,out var stand);
            Require(tower.HasValue,"The first requested compact draw must fit the original tower and Patrol");
            bool accepted=trial.Apply(1,new Directive(Maneuver.FoundHome,patrol.Id,stand.X,stand.Y,flags:OrderFlags.Exact));
            Require(accepted && At(Actor(trial,1,patrol.Id),stand),"Inexact first-fit Patrol deployment");
            initial[1]=trial.View(1);

            for(int seat=0;seat<initial.Length;seat++)
            {
                var view=initial[seat];
                CheckOpeningCrew(view,"compact first fit");
                int home=HomeNode(view.HomePad),other=HomeNode(initial[1-seat].HomePad);
                Require(view.Remaining[home]>0 && (home==other || view.Remaining[other]==-1) &&
                    view.SightMask==(1<<seat) && view.ControlMask==(1<<seat) && trial.Apply(seat,Ready),
                    $"Compact first-fit control could not found seat {seat}");
            }
            Require(trial.AllActiveSeatsReady,"Compact first-fit control failed paired readiness");
            for(int seat=0;seat<initial.Length;seat++)
                Require(trial.Apply(seat,new Directive(Maneuver.Found,0,(int)WorksAction.Commission)),
                    $"Compact first-fit control could not commission seat {seat}");

            var admitted=new bool[initial.Length];
            var priorLanes=new int[initial.Length];
            var prospects=new int[initial.Length];
            for(int seat=0;seat<initial.Length;seat++)
            {
                var view=initial[seat];
                Require(trial.Apply(seat,new Directive(Maneuver.Gather,RidgeHomestead.OpeningId(seat,1),
                    HomeNode(view.HomePad))),$"Compact first-fit control could not gather for seat {seat}");
                var lanes=new List<(int seat,int id,string name,(int X,int Y) target)>();
                admitted[seat]=TryOpportunityLanes(view,lanes,out prospects[seat],out _);
                Require(!admitted[seat] && lanes.Count==2 && prospects[seat]==-1,
                    $"Compact first-fit control did not reach the unseen-alloy prerequisite for seat {seat}");
                priorLanes[seat]=lanes.Count;
            }
            ObserveSiting("CompactCrossing","original-first-fit-refused",new {
                Requested=requested,Assigned=deployment.AssignedDraw,Retained=retained.StartDraw,
                Accepted=accepted,PriorLanes=priorLanes,Prospects=prospects,Valid=admitted.All(ok=>ok)
            });
        }

        private static void CompactCrossing()
        {
            var (journey,inputs)=Scenario.Situation.Load<SiteTrialCrossingInputs>(SiteTrialCrossingRecipe,startGameplay:false);
            using(var record=journey.Recording!)
            {
                Require(record.InputCount==0 && AtSiteTrialCrossingCut(journey,inputs),
                    "The compact crossing must begin before the Patrol order");
                VerifyCompactFirstFitRefusal(journey);
                Scenario.StartTimedGameplay(journey);
                var patrolOrder=new Directive(Maneuver.FoundHome,inputs.Patrol,inputs.StandX,inputs.StandY,flags:OrderFlags.Exact);
                Scenario.Order(journey,1,patrolOrder);
                Require(record.InputCount==1 && record.Input(0) is { Tick:0, Seat:1, Accepted:true, Origin:InputOrigin.Player } input &&
                    input.Order.Same(patrolOrder) && At(Actor(journey,1,inputs.Patrol),(inputs.StandX,inputs.StandY)) &&
                    ScenarioFiles.Hash(journey.SaveState())==inputs.AfterOrder,
                    "The recorded Patrol order did not reproduce the retained compact crossing");
                var lanes=inputs.Lanes.Select(lane=>(seat:lane.Seat,id:lane.Actor,name:lane.Name,target:(X:lane.X,Y:lane.Y))).ToList();
                // The original lower bench hides the first prospect. Both
                // positive witnesses come from actual visits on this recording.
                // The search sees only each seat's public indications.
                var opportunity=new CrossingOpportunity((inputs.TowerX,inputs.TowerY),lanes,inputs.Prospects,new[]{50,36});
                OpportunityJourney(journey,true,"compact crossing",opportunity);
            }
        }

        // A busy tower approach used to send the builder around the
        // same parked crew forever. Keep the original legal order even
        // when the general opening check picks a different opportunity.
        internal const string HaulFrontageRecipe="site-haul-frontage";
        private const int HaulFrontageWorker=9; // Original hauler in the retained 615W failure.
        internal sealed record HaulFrontageInputs(ulong Survey,int Hauler,int Builder,int Mine,int FirstCreditTick,
            string AfterGather);

        internal static bool AtHaulFrontageCut(Duel game,HaulFrontageInputs inputs)
        {
            var land=game.CheckpointTerrain;
            var view=game.View(0);
            return game.Tick==0 && game.SourceSeed==615 && game.StartDraw==1 && game.SeatCount==2 &&
                !game.Solo && !game.StagedSource && !game.AllActiveSeatsReady && land.HasPrivateDeposits &&
                land.Code=="4CF7589F" && land.SurveyStamp==inputs.Survey &&
                inputs.Hauler==HaulFrontageWorker && inputs.Hauler!=inputs.Builder &&
                inputs.Mine==HomeNode(view.HomePad) && view.Delivered==0 &&
                view.ReportedContact(inputs.Hauler) is { Seat:0, Kind:Hull.Worker } &&
                view.ReportedContact(inputs.Builder) is { Seat:0, Kind:Hull.Worker };
        }

        internal static (Duel Game,HaulFrontageInputs Inputs) PrepareHaulFrontage(RecordedMatch history)
        {
            Require(history.StartTick==0 && history.Seed==615 && !history.Staged && history.InputCount==6,
                "Expected the retained 615W HaulFrontage failure");
            for(int seat=0;seat<2;seat++)
            {
                var ready=history.Input(seat);
                var commission=history.Input(2+seat);
                Require(ready is { Tick:0, Accepted:true, Origin:InputOrigin.Player } && ready.Seat==seat &&
                    ready.Order.Same(Ready) && commission is { Tick:0, Accepted:true, Origin:InputOrigin.Player } &&
                    commission.Seat==seat && commission.Order.Same(new Directive(Maneuver.Found,0,(int)WorksAction.Commission)),
                    $"HaulFrontage source changed its ready or commission order for seat {seat}");
            }
            var game=history.Fork(0,0);
            var view=history.Fork(0,4).View(0);
            var home=RidgeHomestead.FoundingHQ(view,0) ??
                throw new InvalidOperationException("HaulFrontage source has no occupied headquarters after readiness");
            var gather=history.Input(4);
            int hauler=HaulFrontageWorker;
            int builder=view.Units.Last(c=>c.Seat==0 && c.Kind==Hull.Worker && c.Id!=hauler).Id;
            int mine=HomeNode(view.HomePad);
            var refusal=history.Input(5);
            Require(gather is { Tick:0, Seat:0, Accepted:true, Origin:InputOrigin.Player } &&
                gather.Order.Same(new Directive(Maneuver.Gather,hauler,mine)) &&
                view.ReportedContact(hauler) is { Seat:0, Kind:Hull.Worker } &&
                refusal is { Tick:>0, Seat:0, Accepted:false, Origin:InputOrigin.Player } &&
                refusal.Order.Same(new Directive(Maneuver.PlaceTower,builder,home.X,home.Y)),
                "HaulFrontage source changed its accepted Gather or refused overlapping foundation");
            var gathered=history.Fork(0,5);
            Require(gathered.View(0).ReportedContact(hauler) is { State:Work.Gather, NodeId:var node } && node==mine,
                "The accepted Gather source did not assign the original working deposit");
            var credited=history.Fork(refusal.Tick,5).View(0);
            Require(credited.Delivered>0 && credited.ReportedContact(hauler) is { State:Work.Gather },
                "HaulFrontage source lacks the first paid delivery and ongoing gather assignment");
            var inputs=new HaulFrontageInputs(game.CheckpointTerrain.SurveyStamp,hauler,builder,mine,refusal.Tick,
                ScenarioFiles.Hash(gathered.SaveState()));
            Require(AtHaulFrontageCut(game,inputs),"HaulFrontage source is not the retained pre-order world");
            return (game,inputs);
        }

        private static void HaulFrontage()
        {
            var (game,inputs)=Scenario.Situation.Load<HaulFrontageInputs>(HaulFrontageRecipe);
            using var recording=game.Recording!;
            Require(recording.InputCount==0 && AtHaulFrontageCut(game,inputs),
                "HaulFrontage must start before the retained opening orders");
            for(int seat=0;seat<2;seat++) Scenario.Order(game,seat,Ready);
            for(int seat=0;seat<2;seat++) Order(game,seat,Maneuver.Found,0,(int)WorksAction.Commission);
            var initial=game.View(0);
            var hq=RidgeHomestead.FoundingHQ(initial,0) ??
                throw new InvalidOperationException("HaulFrontage did not commit the occupied headquarters");
            int hauler=inputs.Hauler,builder=inputs.Builder,mine=inputs.Mine;
            Order(game,0,Maneuver.Gather,hauler,mine);
            Require(recording.InputCount==5 && ScenarioFiles.Hash(game.SaveState())==inputs.AfterGather,
                "The original Gather order did not reproduce the retained opening");
            Until(game,OpeningLimit,()=>game.View(0).Delivered>0,"Tower traffic never started");
            Require(game.Tick==inputs.FirstCreditTick,"The original haul did not reproduce its first credit");
            var paid=game.View(0);
            int first=paid.Delivered;
            var lot=OpportunityTower(paid,hq,builder,null,out _)
                ?? throw new InvalidOperationException("No supported tower alongside the 615W haul");
            Require(!game.Apply(0,new Directive(Maneuver.PlaceTower,builder,hq.X,hq.Y)) &&
                game.View(0).Stock==paid.Stock,"An overlapping tower took payment");
            // Commission while the earlier gather order is making a loaded
            // return. A complete new sortie can outlast the tower's work
            // even when construction never interrupts the haul.
            int towerTicks=paid.Config.Duration(Hull.Tower);
            int TravelWindow(Contact worker)
            {
                int turns=game.OrderedNorth(worker.Id).Length;
                int travel=OrderedTravelTicks(game,0,worker.Id,(worker.TargetX,worker.TargetY));
                return checked(travel+Math.Max(1,turns)*(Duel.Rate+1));
            }
            Contact LoadedReturn()
            {
                var worker=Actor(game,0,hauler);
                if(worker.Cargo==0)
                {
                    Require(worker.State==Work.Gather && worker.NodeId==mine,
                        "The earlier hauler no longer has its original gather order");
                    var road=game.OrderedNorth(hauler);
                    int arrival=checked(game.Tick+TravelWindow(worker));
                    bool rerouted=false;
                    while(road.Length>0 && worker.Cargo==0)
                    {
                        if(game.Tick>=arrival) throw Scenario.Timeout(game,"Hauler did not finish its measured pickup route");
                        int before=game.Tick;
                        game.Step();
                        if(game.Tick==before) throw Scenario.Timeout(game,"The pickup route stopped advancing simulation");
                        worker=Actor(game,0,hauler);
                        Require(worker.NodeId==mine && (worker.State==Work.Gather || worker.State==Work.Return),
                            "The earlier hauler abandoned its original deposit before loading");
                        if(worker.Cargo>0) break;
                        var next=game.OrderedNorth(hauler);
                        // Popping a corner is ordinary progress. The retained
                        // approach installs one real avoidance route after
                        // dispatch. Price that route once, without renewing
                        // the window for progress along the same suffix.
                        if(next.Length>road.Length || !road.AsSpan(road.Length-next.Length).SequenceEqual(next))
                        {
                            Require(!rerouted,"Hauler repeatedly replaced the measured pickup route");
                            rerouted=true;
                            arrival=checked(game.Tick+TravelWindow(worker));
                        }
                        road=next;
                    }
                    var land=game.View(0).Layout;
                    Require(Enumerable.Range(0,SlotCount).Any(slot=>At(worker,land.PickupAt(mine,slot))),
                        "The hauler loaded away from the working pickup row");
                    if(worker.Cargo==0)
                    {
                        var face=(X:worker.X,Y:worker.Y);
                        int labor=worker.WorkTicks>0 ? worker.WorkTicks : paid.Config.GatherTicks;
                        int extracting=game.Tick;
                        Until(game,labor,()=>Actor(game,0,hauler).Cargo>0,"No full physical load from the original deposit");
                        worker=Actor(game,0,hauler);
                        Require(game.Tick-extracting==labor && At(worker,face),
                            "The haul did not complete the quoted extraction at a working pickup");
                    }
                }
                Require(worker.State==Work.Return && worker.Cargo==paid.Config.Load(false) &&
                    worker.CargoKind==0 && worker.NodeId==mine && !worker.RouteHeld,
                    "The earlier hauler did not start an actual loaded return");
                return worker;
            }
            var loaded=LoadedReturn();
            Until(game,TravelWindow(loaded),()=>
            {
                var carrying=Actor(game,0,hauler);
                return carrying.State==Work.Return && carrying.Cargo==paid.Config.Load(false) &&
                    carrying.CargoKind==0 && carrying.NodeId==mine && !carrying.RouteHeld &&
                    game.OrderedNorth(hauler).Length>0 &&
                    OrderedTravelTicks(game,0,hauler,(carrying.TargetX,carrying.TargetY))<towerTicks;
            },"The earlier hauler never began a loaded return alongside the construction site");
            paid=game.View(0);
            Require(paid.Delivered==first,"The second paid load arrived before tower commission");
            Order(game,0,Maneuver.PlaceTower,builder,lot.X,lot.Y);
            var crew=Actor(game,0,builder);
            int walk=OrderedTravelTicks(game,0,builder,(crew.TargetX,crew.TargetY));
            Require(crew.Placement && game.View(0).Stock==paid.Stock-paid.Config.Price(Hull.Tower),
                "Tower reservation or fee missing");
            Until(game,2*walk+OpeningLimit+towerTicks,
                ()=>game.View(0).Units.Any(u=>u.Seat==0 && u.Kind==Hull.Tower && At(u,lot) && u.BuildTicks==0),
                "Builder circled instead of finishing beside the haul route");
            var finished=game.View(0);
            var complete=finished.Units.Single(u=>u.Seat==0 && u.Kind==Hull.Tower && At(u,lot));
            Require(complete.Health==complete.Maximum && new RidgeSite(complete).Foundation(finished.Layout).Supported,
                "The paid tower finished without its actual supported foundation");
            Require(finished.Delivered>first,"Construction starved the earlier hauler");
            var afterTower=LoadedReturn();
            Until(game,TravelWindow(afterTower),()=>game.View(0).Delivered>finished.Delivered,
                "No delivery after tower completion");
            var active=Actor(game,0,hauler);
            Require(active.NodeId==mine && active.State==Work.Gather,"Builder displaced the haul order");
        }

        // Replay the observed 68231C case. A foundation deliberately
        // closes the working pickup while leaving the seam accessible.
        // A legal alternate must lead to a real loaded return.
        internal const string DisplacedPickupRecipe="site-displaced-pickup";
        internal sealed record DisplacedPickupLane(int Patrol,int X,int Y);
        internal sealed record DisplacedPickupInputs(ulong Survey,int Hauler,int Builder,int Mine,
            int CenterX,int CenterY,int StandX,int StandY,int FaceX,int FaceY,DisplacedPickupLane[] Lanes);

        private static IEnumerable<RidgeSite> PickupTowerLots(RidgeMap map,(int X,int Y) pickup)
        {
            var size=map.Scale.Site(Hull.Tower);
            int wall=map.Scale.Wall(Hull.Worker);
            const int pitch=RidgeMap.ReliefPitch/4;
            for(int dx=-size.HalfX-wall;dx<=size.HalfX+wall;dx+=pitch)
            for(int dy=-size.HalfY-wall;dy<=size.HalfY+wall;dy+=pitch)
            {
                var site=RidgeSiting.Site(map,0,0,Hull.Tower,pickup.X+dx,pickup.Y+dy);
                if(RidgeConvoy.Blocks(site,Hull.Worker,pickup.X,pickup.Y)) yield return site;
            }
        }

        internal static bool AtDisplacedPickupCut(Duel game,DisplacedPickupInputs inputs)
        {
            var view=game.View(0);
            var land=game.CheckpointTerrain;
            return game.Tick==0 && game.SourceSeed==68231 && game.StartDraw==1 && game.SeatCount==2 &&
                !game.Solo && !game.StagedSource && !game.AllActiveSeatsReady && land.HasPrivateDeposits &&
                land.Code=="A8D8C49D" && land.SurveyStamp==inputs.Survey && inputs.Mine==HomeNode(view.HomePad) &&
                inputs.Hauler==9 && inputs.Builder!=inputs.Hauler && inputs.Lanes.Length==3 &&
                inputs.Lanes.Select(l=>l.Patrol).Distinct().Count()==3 &&
                view.ReportedContact(inputs.Hauler) is { Seat:0, Kind:Hull.Worker } &&
                view.ReportedContact(inputs.Builder) is { Seat:0, Kind:Hull.Worker } &&
                inputs.Lanes.All(l=>view.ReportedContact(l.Patrol) is { Seat:0, Kind:Hull.Patrol });
        }

        internal static (Duel Game,DisplacedPickupInputs Inputs) PrepareDisplacedPickup(RecordedMatch history)
        {
            Require(history.StartTick==0 && history.Seed==68231 && !history.Staged && history.InputCount==8,
                "Expected the retained 68231C displaced-pickup failure");
            for(int seat=0;seat<2;seat++)
            {
                var ready=history.Input(seat);
                var commission=history.Input(2+seat);
                Require(ready is { Tick:0, Accepted:true, Origin:InputOrigin.Player } && ready.Seat==seat &&
                    ready.Order.Same(Ready) && commission is { Tick:0, Accepted:true, Origin:InputOrigin.Player } &&
                    commission.Seat==seat && commission.Order.Same(new Directive(Maneuver.Found,0,(int)WorksAction.Commission)),
                    $"DisplacedPickup source changed its ready or commission order for seat {seat}");
            }
            var game=history.Fork(0,0);
            var view=game.View(0);
            const int hauler=9;
            int mine=HomeNode(view.HomePad);
            var original=history.Fork(0,5).View(0);
            var worker=original.ReportedContact(hauler)!;
            var center=(X:worker.TargetX,Y:worker.TargetY);
            int builder=original.Units.Last(c=>c.Seat==0 && c.Kind==Hull.Worker && c.Id!=hauler).Id;
            var gather=history.Input(4);
            Require(gather is { Tick:0, Seat:0, Accepted:true, Origin:InputOrigin.Player } &&
                gather.Order.Same(new Directive(Maneuver.Gather,hauler,mine)) && worker.NodeId==mine &&
                center==view.Layout.PickupAt(mine,SlotCount/2) && history.Fork(history.EndTick).View(0).Delivered>0,
                "The retained center slot did not service the original worker and mine");
            var paths=new List<DisplacedPickupLane>();
            for(int i=5;i<history.InputCount;i++)
            {
                var input=history.Input(i);
                var order=input.Order;
                Require(input is { Tick:0, Seat:0, Accepted:true, Origin:InputOrigin.Player } &&
                    order.Same(new Directive(Maneuver.March,order.Unit,order.X,order.Y,flags:OrderFlags.Direct|OrderFlags.Exact)),
                    "The retained pickup fixture lost an original Patrol march");
                paths.Add(new DisplacedPickupLane(order.Unit,order.X,order.Y));
            }
            var map=view.Layout;
            var row=Enumerable.Range(0,SlotCount).Select(i=>map.PickupAt(mine,i)).ToArray();
            const int pitch=RidgeMap.ReliefPitch/4;
            foreach(var face in row.Where(p=>p.X>center.X).OrderBy(p=>p.X))
            {
                if(!PickupTowerLots(map,face).Any(site=>map.Fits(site) && row.Any(p=>p!=face &&
                    !RidgeConvoy.Blocks(site,Hull.Worker,p.X,p.Y)))) continue;
                for(int step=pitch;step<=map.Scale.Wall(Hull.Worker)*2;step+=pitch)
                foreach(int side in new[]{1,-1})
                {
                    var stand=(X:face.X,Y:face.Y+side*step);
                    if(!RidgeHomestead.CanPlaceCrew(view,hauler,stand.X,stand.Y) ||
                        !RidgeConvoy.Clear(map,Hull.Worker,stand.X,stand.Y,face.X,face.Y)) continue;
                    var inputs=new DisplacedPickupInputs(game.CheckpointTerrain.SurveyStamp,hauler,builder,mine,
                        center.X,center.Y,stand.X,stand.Y,face.X,face.Y,paths.ToArray());
                    Require(AtDisplacedPickupCut(game,inputs),"DisplacedPickup source is not the original pre-order world");
                    return (game,inputs);
                }
            }
            throw new InvalidOperationException("No legal opening placement reaches an eastern pickup with a partial tower obstruction");
        }

        private static void DisplacedPickup()
        {
            var (game,inputs)=Scenario.Situation.Load<DisplacedPickupInputs>(DisplacedPickupRecipe);
            using var recording=game.Recording!;
            Require(recording.InputCount==0 && AtDisplacedPickupCut(game,inputs),
                "DisplacedPickup must start on the retained board before the first order");
            int hauler=inputs.Hauler,builder=inputs.Builder,mine=inputs.Mine;
            var opening=game.View(0);
            var center=(X:inputs.CenterX,Y:inputs.CenterY);
            Require(center==opening.Layout.PickupAt(mine,SlotCount/2) &&
                !PickupTowerLots(opening.Layout,center).Any(site=>opening.Layout.Fits(site)),
                "The original center pickup no longer demonstrates the rejected tower geometry");
            var stand=(X:inputs.StandX,Y:inputs.StandY);
            Scenario.Order(game,0,new Directive(Maneuver.FoundHome,hauler,stand.X,stand.Y,flags:OrderFlags.Exact));
            Require(At(Actor(game,0,hauler),stand),"The original hauler did not legally occupy the selected eastern approach");
            for(int seat=0;seat<2;seat++) Scenario.Order(game,seat,Ready);
            for(int seat=0;seat<2;seat++) Order(game,seat,Maneuver.Found,0,(int)WorksAction.Commission);
            var initial=game.View(0);
            Order(game,0,Maneuver.Gather,hauler,mine);
            var inbound=Actor(game,0,hauler);
            var first=(X:inbound.TargetX,Y:inbound.TargetY);
            Require(first==(inputs.FaceX,inputs.FaceY) && first.X>center.X && !At(inbound,first),
                "The original hauler did not accept the real eastern pickup approach");
            var map=initial.Layout;
            foreach(var lane in inputs.Lanes)
                Scenario.Order(game,0,new Directive(Maneuver.March,lane.Patrol,lane.X,lane.Y,
                    flags:OrderFlags.Direct|OrderFlags.Exact));
            Until(game,OpeningLimit,()=>Actor(game,0,hauler).Cargo>0,
                "No physical pickup before deliberate obstruction");
            var originalLoad=Actor(game,0,hauler);
            Require(At(originalLoad,first) && originalLoad.State==Work.Return && originalLoad.NodeId==mine &&
                originalLoad.CargoKind==0 && originalLoad.Cargo==initial.Config.Load(false) && game.View(0).Delivered==0,
                "The original pickup did not produce a real loaded return from the assigned face");
            var receiver=(X:originalLoad.TargetX,Y:originalLoad.TargetY);
            int returnTurns=game.OrderedNorth(hauler).Length;
            int originalReturn=OrderedTravelTicks(game,0,hauler,receiver);
            Until(game,checked(originalReturn+returnTurns*(Duel.Rate+1)),()=>game.View(0).Delivered>0,
                "The original loaded return did not credit the actual receiver");
            // Search the actual working face. Reject a non-blocking lot,
            // a sealed row, and a site the builder cannot reach.
            var paidView=game.View(0);
            map=paidView.Layout;
            var handAt=paidView.ReportedContact(builder)!;
            var hauling=paidView.ReportedContact(hauler)!;
            var traffic=OpportunityTraffic(paidView,hauling);
            var receiving=(X:hauling.X,Y:hauling.Y);
            var pickups=Enumerable.Range(0,SlotCount).Select(i=>map.PickupAt(mine,i)).ToArray();
            var home=RidgeHomestead.FoundingHQ(paidView,0) ??
                throw new InvalidOperationException("The first delivery did not leave an active headquarters");
            var receiverSite=new RidgeSite(home);
            var receivingFaces=Enumerable.Range(0,SlotCount)
                .SelectMany(i=>new[]{receiverSite.Delivery(i,true),receiverSite.Delivery(i,false)})
                .Concat(Enumerable.Range(0,RidgeSite.Faces).Select(receiverSite.Approach)).Distinct().ToArray();
            Require(hauling.State==Work.Gather && hauling.NodeId==mine && hauling.Cargo==0 &&
                (hauling.TargetX,hauling.TargetY)==first && pickups.Contains(first),
                "The paid return must leave the original physical pickup active before displacement");
            bool WorkerLeg(RidgeMap terrain,(int X,int Y) from,(int X,int Y) to) =>
                RidgeConvoy.Clear(terrain,Hull.Worker,from.X,from.Y,to.X,to.Y) ||
                Duel.FieldRoute(from.X,from.Y,to.X,to.Y,terrain,Hull.Worker)!=null;
            ((int X,int Y) Lot,(int Actor,(int X,int Y) Target)? Clear) Obstruction()
            {
                foreach(var site in PickupTowerLots(map,first))
                {
                    int x=site.X,y=site.Y;
                    if(RidgeSiting.Probe(paidView,builder,Hull.Tower,x,y)!="") continue;
                    var after=map.WithSites(map.Structures.Append(site).ToArray(),map.Supports);
                    if(RidgeConvoy.Fits(after,Hull.Worker,first.X,first.Y) ||
                        !pickups.Any(p=>p!=first && RidgeConvoy.Fits(after,Hull.Worker,p.X,p.Y) &&
                            !OpportunityOccupied(paidView,hauling,traffic,p) &&
                            WorkerLeg(after,receiving,p) && receivingFaces.Any(q=>
                                RidgeConvoy.Fits(after,Hull.Worker,q.X,q.Y) &&
                                after.Visible(q.X,q.Y,receiverSite.X,receiverSite.Y) &&
                                !OpportunityOccupied(paidView,hauling,traffic,q) && WorkerLeg(after,p,q)))) continue;
                    if(!RidgeSiting.WorkFaces(map,site).Any(face=>WorkerLeg(map,(handAt.X,handAt.Y),face))) continue;
                    if(!RidgeSiting.InUse(paidView,site,builder)) return ((x,y),null);

                    // A moving Patrol already has its original departure.
                    // Clear the parked opening worker by an ordinary owned
                    // order. The paid tower still has to seat on the live lot.
                    var bodies=paidView.Units.Where(u=>u.Id!=builder && u.Health>0 &&
                        Duel.OnFootprint(map,site,paidView.FactionOf(u.Seat),u.Kind,u.X,u.Y,u.Heading,u.FaceX,u.FaceY)).ToArray();
                    if(bodies.Any(u=>u.Seat!=0 || u.Id==hauler || !RidgeStats.Mobile(u.Kind))) continue;
                    if(bodies.Any(u=>u.State==Work.Move && site.Blocks(u.TargetX,u.TargetY,map.Scale.Wall(u.Kind)))) continue;
                    var parked=bodies.Where(u=>u.State!=Work.Move).ToArray();
                    if(parked.Length==0) return ((x,y),null);
                    if(parked.Length!=1 || parked[0] is not { Kind:Hull.Worker,State:Work.Idle } resting) continue;
                    var nearby=OpportunityTraffic(paidView,resting);
                    int off=map.Scale.Service(resting.Kind)+map.Scale.Gap(resting.Kind,Hull.Worker);
                    foreach(var parking in Enumerable.Range(0,RidgeSite.ExitCount).Select(i=>site.ExitAt(i,off))
                        .OrderBy(p=>Battlefield.Length(resting.X-p.X,resting.Y-p.Y)))
                    {
                        if(!RidgeConvoy.Fits(after,resting.Kind,parking.X,parking.Y) ||
                            OpportunityOccupied(paidView,resting,nearby,parking) ||
                            pickups.Concat(receivingFaces).Any(p=>Duel.TargetOverlap(resting.Kind,parking.X,parking.Y,
                                Hull.Worker,p.X,p.Y,map.Scale)) || !WorkerLeg(map,(resting.X,resting.Y),parking)) continue;
                        return ((x,y),(resting.Id,parking));
                    }
                }
                throw new InvalidOperationException($"No legal partial obstruction for 68231C pickup {first}");
            }
            var (lot,clear)=Obstruction();
            if(clear is { } depart)
                Scenario.Order(game,0,new Directive(Maneuver.March,depart.Actor,depart.Target.X,depart.Target.Y,
                    flags:OrderFlags.Direct|OrderFlags.Exact));
            Order(game,0,Maneuver.PlaceTower,builder,lot.X,lot.Y);
            var crew=Actor(game,0,builder);
            int walk=OrderedTravelTicks(game,0,builder,(crew.TargetX,crew.TargetY));
            // Wait for both the crossing patrol and a loaded carrier to leave.
            Until(game,2*walk+2*OpeningLimit,
                ()=>game.View(0).Units.Any(u=>u.Seat==0 && u.Kind==Hull.Tower && At(u,lot)),
                "Builder never seated the obstruction");
            var occupied=game.View(0);
            Require(!RidgeConvoy.Fits(occupied.Layout,Hull.Worker,first.X,first.Y),
                "Tower did not close the original pickup");
            Until(game,OpeningLimit,()=>
            {
                var hand=Actor(game,0,hauler);
                return hand.NodeId==mine && hand.State==Work.Gather &&
                    (hand.TargetX,hand.TargetY)!=first && pickups.Contains((hand.TargetX,hand.TargetY));
            },"Hauler lost its job despite an open berth");
            var alternate=Actor(game,0,hauler);
            var target=(X:alternate.TargetX,Y:alternate.TargetY);
            Require(RidgeConvoy.Fits(occupied.Layout,Hull.Worker,target.X,target.Y) &&
                !occupied.Units.Any(u=>u.Seat==0 && u.Id!=hauler && RidgeStats.Mobile(u.Kind) &&
                    Duel.TargetOverlap(Hull.Worker,target.X,target.Y,u.Kind,u.TargetX,u.TargetY,map.Scale)),
                "Alternate pickup was physically blocked or already reserved");
            int paid=game.View(0).Delivered;
            // The occupied row can force a full trip around the new tower.
            // Budget one clearance perimeter per leg, once, including traffic.
            var block=new RidgeSite(occupied.Units.Single(u=>u.Seat==0 && u.Kind==Hull.Tower && At(u,lot)));
            int around=4*(block.HalfX+block.HalfY+2*map.Scale.Wall(Hull.Worker))*Duel.Rate/alternate.Speed;
            Until(game,OpeningLimit+around,()=>Actor(game,0,hauler).Cargo>0,
                "Hauler never loaded at the alternate berth");
            var loaded=Actor(game,0,hauler);
            Require(!At(loaded,first) && pickups.Contains((loaded.X,loaded.Y)) && loaded.NodeId==mine &&
                loaded.State==Work.Return && loaded.CargoKind==0 && loaded.Cargo==paidView.Config.Load(false),
                "The retained hauler did not load at a genuine alternate face of the same deposit");
            Until(game,OpeningLimit+around,()=>game.View(0).Delivered>paid,"Alternate berth produced no delivery");
            Console.WriteLine($"PASS 68231C occupied pickup {first} at {occupied.Tick}, loaded return via {target} at {game.Tick}");
        }

        // Exercise a real personal move. The proposed site must leave a
        // supported HQ, room for this crew and access to the assigned ore.
        private static (int X,int Y) PersonalHome(DuelView view)
        {
            var pad=view.Layout.Pad(view.HomePad);
            var ore=view.Layout.Site(HomeNode(view.HomePad));
            var home=RidgeHomestead.FoundingHQ(view,view.Seat) ??
                throw new InvalidOperationException("The personal placement control needs an occupied headquarters");
            bool Legal(int x,int y) => (x,y)!=(home.X,home.Y) && x!=ore.X &&
                RidgeHomestead.Survey(view,x,y).Allowed;
            foreach(int scale in new[]{1,2,3})
            foreach(int dx in new[]{931,-931})
            foreach(int dy in new[]{-327,327})
            {
                int x=pad.X+scale*dx,y=pad.Y+scale*dy;
                if(Legal(x,y)) return (x,y);
            }
            // A narrow shelf can support a cardinal move beside the occupied
            // HQ even when all diagonal samples cross a grade or crew limit.
            // Keep exact millimetre positions and validate every candidate.
            const int pitch=RidgeMap.ReliefPitch/4;
            var directions=new[]{(1,0),(-1,0),(0,1),(0,-1),(1,1),(1,-1),(-1,1),(-1,-1)};
            for(int distance=pitch;distance<=RidgeHomestead.Radius;distance+=pitch)
            foreach(var (dx,dy) in directions)
            {
                int x=home.X+dx*distance+1,y=home.Y+dy*distance+1;
                if(Legal(x,y)) return (x,y);
            }
            throw new InvalidOperationException($"No personal HQ on {view.Layout.Code}, pad {view.HomePad}");
        }

        private static void FreeDeployment(bool compact,bool expanded,bool rich,int partition,int partitions)
        {
            int reports=0;
            bool progress=compact && expanded;
            if(progress) Console.WriteLine($"FreeDeployment compact expanded rich={rich} chart {partition+1}/{partitions} generation");
            var chart=RidgeMap.Generate(compact?615:0,compact,expanded:expanded,rich:rich);
            string save=chart.Blueprint();
            Require(RidgeMap.TryBlueprint(save,out var restored) && restored.Expanded==expanded && restored.Rich==rich,
                "Saved layout refused or changed resource settings");
            // Paired surveys stop at the last real post, even when
            // the storage envelope can accommodate a larger roster.
            int last=restored.Homelands.ToArray().Max(HomePost);
            Require(restored.Homelands.SequenceEqual(chart.Homelands) &&
                restored.ActivePads==chart.ActivePads && last+1==restored.ActivePads &&
                restored.Pad(last)==chart.Pad(last),"Invalid paired pad boundary after reopening");
            try
            {
                restored.Pad(restored.ActivePads);
                throw new InvalidOperationException("Paired survey exposed an unallocated pad");
            }
            catch(ArgumentOutOfRangeException e) when(e.ParamName=="id") { }
            // Remove only the reserved structures. Deposits,
            // service yards and steep or wooded ground still exist.
            var neutral=restored.WithSites(Array.Empty<RidgeSite>());
            foreach(int margin in new[]{0,Clearance})
            {
                var lots=restored.Footprints(margin);
                var free=neutral.Footprints(margin);
                Require(lots.Length-free.Length==restored.ActivePads &&
                    lots.Skip(restored.ActivePads).SequenceEqual(free),
                    $"Vacating lots on {restored.Code} changed non-building footprints at margin {margin}");
            }
            int draws=restored.PairedDrawCount;
            Require(partitions>0 && partitions<=draws && (uint)partition<(uint)partitions,
                "Invalid paired deployment partition");
            int firstDraw=draws*partition/partitions;
            int endDraw=draws*(partition+1)/partitions;
            var requestedDraws=new List<int>(endDraw-firstDraw);
            var assignedDraws=new List<int>(endDraw-firstDraw);
            var recordedDraws=new List<int>(endDraw-firstDraw);
            var substitutedDraws=new List<int>();
            for(int start=firstDraw;start<endDraw;start++)
            {
                bool sample=progress && ((start-firstDraw)%15==0 || start==endDraw-1);
                if(sample) Console.WriteLine($"FreeDeployment {chart.Code} draws {firstDraw}–{endDraw-1} opening {start} " +
                    $"({start-firstDraw}/{endDraw-firstDraw} complete)");
                var game=Scenario.Open(Arena.Ridge,start%2==0?Side.FarShore:Side.Custodians,Side.Custodians,
                    null,false,restored,start);
                if(sample) Console.WriteLine($"FreeDeployment {chart.Code} draw {start} private HQ and commitment");
                var streams=new[]{new SeatReceiver(),new SeatReceiver()};
                for(int seat=0;seat<2;seat++)
                {
                    streams[seat].Read(game.View(seat),out var v);
                    var home=Own(game,seat,Hull.Base);
                    Require(v.Layout.FreePlacement && v.Layout.Blueprint()==save && home.Pad==-1 &&
                        v.Layout.Structures.Length==1 && v.Layout.Structures[0].Id==home.Id &&
                        v.Layout.Blocked(home.X,home.Y) && v.Units.All(c=>c.Seat==seat &&
                            (c.Kind==Hull.Base || !v.Layout.Blocked(c.X,c.Y))),"A generated start became inoperable");
                    Require(!neutral.Blocked(home.X,home.Y) && neutral.Structures.Length==0,
                        "Unoccupied pad rectangles still blocked movement");
                    var hidden=streams[1-seat].Read(game.View(1-seat));
                    var (x,y)=PersonalHome(v);
                    var choose=new Directive(Maneuver.FoundHome,0,x,y);
                    var other=restored.Pad(restored.Homelands.ToArray().First(p=>p!=v.HomePad));
                    Require(!RidgeHomestead.Survey(v,other.X,other.Y).Allowed &&
                        !game.Apply(seat,new Directive(Maneuver.FoundHome,0,other.X,other.Y)) &&
                        !game.Apply(seat,new Directive(Maneuver.FoundHome,home.Id,x,y)) &&
                        game.Apply(seat,choose),$"No exact personal HQ change board={chart.Code} start={start} seat={seat} {x}/{y}");
                    streams[seat].Read(game.View(seat),out var fresh);
                    var changed=fresh.Units.Single(c=>c.Id==home.Id);
                    Require(changed.X==x && changed.Y==y && fresh.Layout.Structures.Single().X==x &&
                        fresh.Stock==v.Stock && fresh.Tick==0 && v.Layout.Structures.Single().X==home.X &&
                        streams[1-seat].Read(game.View(1-seat)).SequenceEqual(hidden),"Hidden choice, history or starting stock changed");
                    Require(game.Apply(seat,Ready) && !game.Apply(seat,choose),"Commit did not lock this HQ");
                    reports++;
                }
                var deployment=game.Deployment!;
                requestedDraws.Add(deployment.RequestedDraw);
                assignedDraws.Add(game.StartDraw);
                if(deployment.DrawChange.Length!=0) substitutedDraws.Add(deployment.RequestedDraw);
                if(game.Recording!=null) recordedDraws.Add(deployment.RequestedDraw);
            }
            Require(reports==2*(endDraw-firstDraw),"Missing paired personal HQ check");
            var evidence=new
            {
                Board=restored.Code, Survey=restored.SurveyStamp, Seed=chart.SourceSeed,
                Compact=compact, restored.Expanded, restored.Rich,
                Partition=partition, Partitions=partitions, DrawCount=draws, SeatCommitments=reports,
                RequestedDraws=requestedDraws, AssignedDraws=assignedDraws, RecordedDraws=recordedDraws,
                SubstitutedDraws=substitutedDraws
            };
            foreach(string suite in new[]{"SITING","RIDGE_FOCUS","RIDGE_MANAGED"})
                Scenario.ObserveOutcome("site-deployment-draws",evidence,
                    casePrefix:$"{suite}.DuelChecks.SiteTrial.FreeDeployment.");
            Console.WriteLine($"PASS {chart.Code} {reports} exact personal HQ changes, private preview and commitment " +
                $"for draws {firstDraw}–{endDraw-1} of {draws}");
        }

        private static void PaidDeploymentLots()
        {
            foreach(bool compact in new[]{false,true})
            {
                foreach(int seed in compact ? new[]{0,615,119} : new[]{0,68231,905595137})
                {
                    var survey=RidgeMap.Generate(seed,compact);
                    string save=survey.Blueprint();
                    Require(RidgeMap.TryBlueprint(save,out var restored) && restored.Blueprint()==save &&
                        restored.Code==survey.Code && restored.SameSurvey(survey) &&
                        restored.SpanCount==survey.SpanCount && Enumerable.Range(0,survey.SpanCount).All(i=>
                            restored.BridgeAnchor(i,0)==survey.BridgeAnchor(i,0) &&
                            restored.BridgeAnchor(i,1)==survey.BridgeAnchor(i,1)),"Survey identity changed");
                    var game=Scenario.Open(Arena.Ridge,Side.FarShore,Side.Custodians,
                        Preset((GridField("startAlloy"),1800)),false,restored);
                    var streams=new[]{new SeatReceiver(),new SeatReceiver()};
                    foreach(int seat in new[]{0,1})
                    {
                        var hidden=streams[1-seat].Read(game.View(1-seat));
                        var (x,y)=PersonalHome(game.View(seat));
                        Require(game.Apply(seat,new Directive(Maneuver.FoundHome,0,x,y)) &&
                            streams[1-seat].Read(game.View(1-seat)).SequenceEqual(hidden) && game.Apply(seat,Ready),
                            $"seed {seed} private deployment {seat}");
                    }
                    game.Step();
                    string predicate=$"FreeSites/PaidDeploymentLots/{(compact?"compact":"wide")}/{seed}";
                    using var gameplay=Scenario.TimedGameplay(game,predicate);
                    var builders=new (int Seat,int Id,(int X,int Y) Site)[2];
                    var debits=new int[2];
                    foreach(int seat in new[]{0,1})
                    {
                        var view=game.View(seat);
                        var workers=view.Units.Where(u=>u.Seat==seat && u.Kind==Hull.Worker).Select(u=>u.Id).ToArray();
                        var p=LotPoint(game,seat,workers.First(),Hull.Depot,0,selected:workers);
                        var hand=RidgeSiting.SelectBuilder(view,workers,Hull.Depot,p.X,p.Y,out var reason) ??
                            throw new InvalidOperationException($"No builder on {survey.Code} seat {seat}: {reason}");
                        int cash=game.View(seat).Stock;
                        Require(game.Apply(seat,new Directive(Maneuver.PlaceDepot,hand.Id,p.X,p.Y)),
                            $"seed {seed} seat {seat} unmarked site {p}");
                        streams[seat].ReadSnapshot(game.View(seat),out var report);
                        var builder=report.Units.Single(c=>c.Id==hand.Id);
                        builders[seat]=(seat,hand.Id,p);
                        debits[seat]=cash-report.Stock;
                        Require(report.Stock==cash-report.Config.Price(Hull.Depot) && builder.Placement &&
                            builder.PlannedX==p.X && builder.PlannedY==p.Y && report.Layout.FreePlacement &&
                            report.Layout.Structures.All(s=>s.Id>0),"Paid ground order");
                    }
                    // Time the approach from the actual ordered turns.
                    // Once both builders arrive, require the exact remaining
                    // paid work, even when one seat reached the site first.
                    var foundations=PaidDepotFoundations(game,builders);
                    Advance(game,foundations.Max(c=>c.BuildTicks));
                    var completed=new Contact[2];
                    foreach(var (seat,_,site) in builders)
                    {
                        streams[seat].ReadSnapshot(game.View(seat),out var built);
                        Require(built.Layout.Structures.Length==2 && built.Units.Any(c=>c.Seat==seat &&
                            c.Kind==Hull.Depot && c.BuildTicks==0 && c.Pad==-1 && At(c,site)),
                            "Completed walls must match built sites");
                        completed[seat]=built.Units.Single(c=>c.Seat==seat && c.Kind==Hull.Depot && At(c,site));
                    }
                    ObserveSiting(nameof(PaidDeploymentLots),predicate,new { Seed=survey.SourceSeed,Compact=compact,
                        Ids=completed.Select(c=>c.Id),Pads=completed.Select(c=>c.Pad),WorkLeft=completed.Select(c=>c.BuildTicks),
                        Paid=debits,Quote=game.Config.Price(Hull.Depot) });
                    Console.WriteLine($"PASS seed {seed} {survey.Code} compact={compact} real reloaded HQ and paid off-lot depot built by workers on each seat");
                }
            }
        }

        private static Contact[] PaidDepotFoundations(Duel game,params (int Seat,int Id,(int X,int Y) Site)[] builders)
        {
            int ApproachTicks(int seat,Contact crew) =>
                OrderedTravelTicks(game,seat,crew.Id,(crew.TargetX,crew.TargetY));
            int initialDeadline=checked(game.Tick+10*Duel.Rate);
            var progress=builders.Select(b=>
            {
                var crew=Actor(game,b.Seat,b.Id);
                return (Road:game.OrderedNorth(b.Id), Deadline:initialDeadline, Measured:false, Replanned:false,
                    HeldAt:-1, Alloy:crew.PaidAlloy, Rare:crew.PaidRare);
            }).ToArray();
            var foundations=new Contact[builders.Length];
            while(true)
            {
                for(int i=0;i<builders.Length;i++)
                {
                    if(foundations[i]!=null)continue;
                    var (seat,id,site)=builders[i];
                    var view=game.View(seat);
                    var wall=view.Units.FirstOrDefault(c=>c.Seat==seat && c.Kind==Hull.Depot && c.Pad==-1 && At(c,site));
                    if(wall!=null)
                    {
                        foundations[i]=wall;
                        continue;
                    }
                    var crew=view.Units.Single(c=>c.Id==id);
                    Require(crew.Placement && crew.PlannedKind==Hull.Depot && (crew.PlannedX,crew.PlannedY)==site,
                        $"Builder {id} lost its paid depot at {site}");
                    var next=game.OrderedNorth(id);
                    ref var state=ref progress[i];
                    if(game.Tick>=state.Deadline)
                        throw Scenario.Timeout(game,$"Builder {id} did not seat its paid depot at {site} on {view.Layout.Code}");
                    // A newly disclosed footprint can invalidate a work
                    // stand. The worker retains payment and retries; there
                    // is no installed travel leg to measure while held.
                    if(crew.RouteHeld)
                    {
                        Require(crew.State==Work.Build && next.Length==0 && crew.FoundationId==0 &&
                            crew.PaidAlloy==state.Alloy && crew.PaidRare==state.Rare,
                            $"Held builder {id} lost its paid reservation at {site}");
                        if(state.HeldAt<0) state.HeldAt=game.Tick;
                        continue;
                    }
                    // A newly disclosed obstruction can replace the ordered
                    // approach. Count the replacement once; advancing along
                    // its suffix cannot renew the arrival window.
                    if(!state.Measured)
                    {
                        // Initial waits consume the same grace window.
                        state.Deadline=checked(state.Deadline+ApproachTicks(seat,crew));
                        state.Measured=true;
                    }
                    else if(next.Length>state.Road.Length ||
                        !state.Road.AsSpan(state.Road.Length-next.Length).SequenceEqual(next))
                    {
                        Require(!state.Replanned,$"Builder {id} repeatedly replaced its depot approach to {site}");
                        state.Replanned=true;
                        state.Deadline=checked(game.Tick+10*Duel.Rate+ApproachTicks(seat,crew));
                    }
                    if(state.HeldAt>=0)
                    {
                        Console.WriteLine($"Paid depot builder {id} resumed after {game.Tick-state.HeldAt} held ticks " +
                            $"at {site}, by tick {state.Deadline}");
                        state.HeldAt=-1;
                    }
                    state.Road=next;
                }
                if(foundations.All(c=>c!=null))
                    return builders.Select((b,i)=>Actor(game,b.Seat,foundations[i].Id)).ToArray();
                int before=game.Tick;
                game.Step();
                if(game.Tick==before)throw Scenario.Timeout(game,"Paid depot approaches stopped advancing");
            }
        }

        private static void AutonomousSites()
        {
            foreach(bool compact in new[]{true,false})
            {
                var board=RidgeMap.Generate(compact?615:68231,compact);
                var game=Scenario.Open(Arena.Ridge,compact?Side.FarShore:Side.Custodians,
                    compact?Side.Custodians:Side.FarShore,Preset((GridField("startAlloy"),1500)),false,board);
                var starts=new int[2];var built=new int[2];var shipped=new int[2];
                var paidFoundations=new[]{new HashSet<int>(),new HashSet<int>()};
                // A paid harbor expedition is a different job. Each
                // seat must dispatch its own land builder promptly. Measure
                // its ordered approach and the quoted construction separately.
                const int openingWindow=Duel.Rate*90;
                var deadline=new[]{openingWindow,openingWindow};
                int cadence=game.Config.ThinkTicks;
                string predicate=$"FreeSites/AutonomousSites/{(compact?"compact":"wide")}";
                using var gameplay=Scenario.TimedGameplay(game,predicate);
                for(int n=0;n<Math.Max(deadline[0],deadline[1]);n++)
                {
                    game.Think(0);game.Think(1);game.Step();
                    if(n%cadence!=0 && game.Tick!=openingWindow)continue;
                    for(int seat=0;seat<2;seat++)
                    {
                        var v=game.View(seat);
                        if(built[seat]!=0 && shipped[seat]!=0)continue;
                        Require(built[seat]!=0 || game.Tick<=deadline[seat],
                            $"No land structure on {board.Code} seat {seat} by {deadline[seat]}");
                        // Starting stock can fund the site before the first haul.
                        // A completed purchase never satisfies the shipment requirement.
                        if(shipped[seat]==0 && v.Delivered>0)shipped[seat]=game.Tick;
                        Require(game.Tick<openingWindow || shipped[seat]>0 && shipped[seat]<=openingWindow,
                            $"No paid first alloy shipment on {board.Code} seat {seat} by {openingWindow}");
                        if(starts[seat]==0 && v.Units.FirstOrDefault(c=>c.Seat==seat && c.Placement &&
                            (c.PlannedKind is Hull.Depot or Hull.Tower)) is Contact builder)
                        {
                            starts[seat]=game.Tick;
                            int travel=OrderedTravelTicks(game,seat,builder.Id,(builder.TargetX,builder.TargetY));
                            deadline[seat]=Math.Max(openingWindow,game.Tick+travel+
                                v.Config.Duration(builder.PlannedKind)+cadence+Duel.Rate);
                        }
                        if(built[seat]!=0)continue;
                        Contact? post=null;
                        foreach(var site in v.Units)
                        {
                            if(site.Seat!=seat || site.Kind is not (Hull.Depot or Hull.Tower))continue;
                            if(site.BuildTicks==0) post??=site;
                            else if(site.PaidAlloy>0 && site.PaidAlloy==v.Config.Price(site.Kind) &&
                                site.PaidRare==v.Config.RareCost(site.Kind)) paidFoundations[seat].Add(site.Id);
                        }
                        if(post==null)continue;
                        Require(paidFoundations[seat].Contains(post.Id),
                            $"First completed {post.Kind} #{post.Id} on {board.Code} seat {seat} was not observed as a paid foundation");
                        Require(post.Pad==-1 && !Enumerable.Range(0,v.Layout.ActivePads).Any(i=>v.Layout.Pad(i)==(post.X,post.Y)) &&
                            ShelterPacket(game,seat).Layout.Structures.Any(s=>s.Id==post.Id),"CPU built on a historical pad");
                        built[seat]=game.Tick;
                        Console.WriteLine($"AI {board.Code} {v.Own} seat {seat} actual {post.Kind} #{post.Id} at {post.X},{post.Y} ordered by {starts[seat]} completed by {built[seat]}");
                    }
                    if(built.All(t=>t>0) && shipped.All(t=>t>0))break;
                }
                Require(starts.All(t=>t>0) && built.All(t=>t>0) && shipped.All(t=>t>0),
                    $"Autonomous physical opening {board.Code} dispatch {string.Join("/",starts)} " +
                    $"built {string.Join("/",built)} first paid shipment {string.Join("/",shipped)}");
                ObserveSiting(nameof(AutonomousSites),predicate,new { Seed=board.SourceSeed,Compact=compact,
                    Dispatch=starts,Completion=built,Delivery=shipped,Tick=game.Tick });
                Console.WriteLine($"AI {board.Code} first paid shipment by {string.Join("/",shipped)}");
            }
            Console.WriteLine("PASS both funded unassisted CPU openings through first free structure on both widths and seats");
        }

        private static RidgeConfig LotRules(int count)=>Preset((GridField("startAlloy"),1800),
            (GridField("startingWorkers"),count),(GridField("startingGuards"),0),(GridField("weatherTicks"),0));

        private static Duel LotGame(int seat,bool solo,int count)
        {
            var d=Scenario.Open(Arena.Ridge,seat==0?Side.FarShore:Side.Custodians,Side.Custodians,
                LotRules(count),solo,RidgeMap.Generate(68231));
            Require(d.Apply(0,Ready)&&d.Apply(1,Ready),"Free sites readiness");
            d.Step();
            return d;
        }

        private static (int X,int Y) LotPoint(Duel d,int seat,int worker,Hull type,int direction,Contact? priorHQ=null,
            Func<RidgeSite,bool>? suitable=null,int[]? selected=null,bool anyFlank=false)
        {
            var v=d.View(seat);
            var centre=priorHQ??Own(d,seat,Hull.Base);
            const int radius=36000; // local worker-site tests, millimetres
            if(selected==null)
            {
                string reason=RidgeSiting.Ready(v,worker,type);
                if(reason.Length!=0) throw new InvalidOperationException($"Unavailable lot {seat} {worker} {type}: {reason}");
            }

            bool Open(int x,int y)
            {
                var site=RidgeSiting.Site(v.Layout,0,seat,type,x,y);
                if(v.Units.Any(c=>site.Blocks(c.X,c.Y) || site.Blocks(c.TargetX,c.TargetY) ||
                        c.Seat==seat && Duel.BlocksFoundation(site,v.Own,c.Kind,c.X,c.Y,c.Heading)) ||
                    Enumerable.Range(0,v.Layout.ActivePads).Any(i=>v.Layout.Pad(i)==(x,y))) return false;
                if(selected==null)
                    return RidgeSiting.Probe(v,worker,type,x,y).Length==0 && (suitable==null || suitable(site));
                if(suitable!=null && !suitable(site))return false;
                var hand=RidgeSiting.SelectBuilder(v,selected,type,x,y,out _);
                if(hand==null) return false;
                var faces=RidgeSiting.WorkFaces(v.Layout,site).Where(face=>!v.Units.Any(c=>
                    c.Id!=hand.Id && Duel.TargetOverlap(hand.Kind,face.X,face.Y,c.Kind,c.X,c.Y,v.Layout.Scale))).ToArray();
                return faces.Any(face=>RidgeConvoy.Clear(v.Layout,hand.Kind,hand.X,hand.Y,face.X,face.Y)) ||
                    faces.Any(face=>Duel.FieldRoute(hand.X,hand.Y,face.X,face.Y,v.Layout,hand.Kind)!=null);
            }

            // Prefer the dispersed off-grid sites tested by the placement
            // cases. All can miss usable ground on the requested flank.
            for(int offset=14383;offset<=radius && (direction!=0 || offset==14383);offset+=2997)
            foreach(int shift in new[]{0,-6231,5991,-12201,13851})
            {
                int x=centre.X+direction*offset, y=centre.Y+shift-847;
                if(Open(x,y)) return (x,y);
            }
            // Recovery on a narrow shelf can leave usable strips between
            // samples. Search the same flank at survey pitch, near first.
            const int pitch=RidgeMap.ReliefPitch;
            for(int ring=1;ring<=radius/pitch;ring++)
            for(int dx=direction==0 ? -ring : 1;dx<=ring;dx++)
            for(int dy=-ring;dy<=ring;dy++)
            {
                if(Math.Max(Math.Abs(dx),Math.Abs(dy))!=ring) continue;
                int x=centre.X+(direction==0 ? dx : direction*dx)*pitch,y=centre.Y+dy*pitch;
                if(Open(x,y)) return (x,y);
            }
            if(anyFlank && direction!=0)
                for(int ring=1;ring<=radius/pitch;ring++)
                for(int dx=-ring;dx<=ring;dx++)
                for(int dy=-ring;dy<=ring;dy++)
                {
                    if(direction*dx>0 || Math.Max(Math.Abs(dx),Math.Abs(dy))!=ring)continue;
                    int x=centre.X+dx*pitch,y=centre.Y+dy*pitch;
                    if(Open(x,y))return (x,y);
                }
            // The paid off-pad case needs a working lot, not a fixed
            // distance from a manually relocated headquarters.
            if(selected!=null)
                foreach(var lot in v.Layout.MainlandSites(v.HomePad)
                    .Where(p=>v.Layout.InHomeland(v.HomePad,p.X,p.Y))
                    .OrderBy(p=>Battlefield.Length(p.X-centre.X,p.Y-centre.Y)))
                    if(Open(lot.X,lot.Y)) return lot;
            throw new InvalidOperationException($"Missing local lot {seat} {worker} {type} {direction} on {v.Layout.Code} " +
                $"home {v.HomePad} at ({centre.X},{centre.Y})");
        }

        internal const string SiteHeldReservationRecipe="site-held-reservation";
        internal sealed record SiteHeldReservationInputs(ulong Survey,int Seat,int FirstBuilder,int SecondBuilder,
            int ThirdBuilder,int FirstX,int FirstY,int SecondX,int SecondY);

        // The original failure retained its commands at tick 48. Keep the
        // legal opening cut before either lot is bought and issue them normally.
        internal static (Duel Game,SiteHeldReservationInputs Inputs) PrepareSiteHeldReservation(RecordedMatch history)
        {
            Require(history is { StartTick:0, EndTick:1, InputCount:2, Seed:68231, Staged:false },
                "Expected the original held reservation opening through its two commitments");
            for(int seat=0;seat<2;seat++)
            {
                var input=history.Input(seat);
                Require(input is { Tick:0, Accepted:true, Origin:InputOrigin.Player } &&
                    input.Seat==seat && input.Order.Same(Ready),$"Changed held reservation commitment for seat {seat}");
            }
            var game=history.Fork(1,2);
            var inputs=new SiteHeldReservationInputs(0xC707320596B5D5A0UL,0,5,7,9,1550617,-928078,1549000,-937000);
            Require(AtSiteHeldReservationCut(game,inputs),"Held reservation history changed its original occupied opening");
            return (game,inputs);
        }

        internal static bool AtSiteHeldReservationCut(Duel game,SiteHeldReservationInputs inputs)
        {
            var terrain=game.CheckpointTerrain;
            if(game.Tick!=1 || game.SourceSeed!=68231 || game.StartDraw!=10 || game.SeatCount!=2 ||
                !game.Solo || game.StagedSource || !game.AllActiveSeatsReady || !terrain.HasPrivateDeposits ||
                terrain.Code!="51B2E7A5" || terrain.SurveyStamp!=inputs.Survey || !game.Config.Equals(LotRules(3)) ||
                inputs is not { Seat:0, FirstBuilder:5, SecondBuilder:7, ThirdBuilder:9,
                    FirstX:1550617, FirstY:-928078, SecondX:1549000, SecondY:-937000 }) return false;
            var view=game.View(inputs.Seat);
            return view.Own==Side.FarShore && game.View(1).Own==Side.Custodians && view.Stock==1800 &&
                view.Units.Where(c=>c.Seat==inputs.Seat && c.Kind==Hull.Worker)
                    .Select(c=>c.Id).SequenceEqual(new[]{inputs.FirstBuilder,inputs.SecondBuilder,inputs.ThirdBuilder}) &&
                view.Units.Where(c=>c.Seat==inputs.Seat).All(c=>c.Kind!=Hull.Depot && !c.Placement && c.PaidAlloy==0);
        }

        private static void FreeHeldReservation()
        {
            var (game,inputs)=Scenario.Situation.Load<SiteHeldReservationInputs>(SiteHeldReservationRecipe);
            using var recording=game.Recording!;
            Require(AtSiteHeldReservationCut(game,inputs),"Wrong held reservation cut");
            FreeReservations(game,inputs.Seat,inputs);
        }

        private static void FreeReservations(int seat)=>FreeReservations(LotGame(seat,true,3),seat);

        private static void FreeReservations(Duel d,int seat,SiteHeldReservationInputs? saved=null)
        {
            var before=d.View(seat);
            var crew=before.Units.Where(c=>c.Kind==Hull.Worker).ToArray();
            int a=crew[0].Id,b=crew[1].Id,c=crew[2].Id;
            int price=before.Config.Price(Hull.Depot), total=before.Config.Duration(Hull.Depot);
            var land=before.Layout;
            bool Service(RidgeMap map,Contact hand,RidgeSite site)
            {
                var faces=RidgeSiting.WorkFaces(map,site).Where(p=>!before.Units.Any(u=>u.Id!=hand.Id &&
                    Duel.TargetOverlap(hand.Kind,p.X,p.Y,u.Kind,u.X,u.Y,map.Scale))).ToArray();
                return faces.Any(p=>RidgeConvoy.Clear(map,hand.Kind,hand.X,hand.Y,p.X,p.Y)) ||
                    faces.Any(p=>Duel.FieldRoute(hand.X,hand.Y,p.X,p.Y,map,hand.Kind)!=null);
            }
            var first=saved==null ? LotPoint(d,seat,a,Hull.Depot,-1,suitable:s=>Service(land,crew[0],s),anyFlank:true)
                : (X:saved.FirstX,Y:saved.FirstY);
            var firstLot=RidgeSiting.Site(land,0,seat,Hull.Depot,first.X,first.Y);
            var withFirst=land.WithSites(land.Structures.Append(firstLot).ToArray(),land.Supports);
            var second=saved==null ? LotPoint(d,seat,b,Hull.Depot,1,suitable:s=>!firstLot.Overlaps(s) &&
                Service(withFirst,crew[1],s) &&
                Service(land.WithSites(land.Structures.Append(s).ToArray(),land.Supports),crew[0],firstLot),anyFlank:true)
                : (X:saved.SecondX,Y:saved.SecondY);
            var paid=new Directive(Maneuver.PlaceDepot,a,first.X,first.Y);
            var other=new Directive(Maneuver.PlaceDepot,b,second.X,second.Y);
            byte[] RivalReport()
            {
                var rival=d.View(1-seat);
                if(rival.Seat==0) return SeatPacket(rival);
                // An AI has no TCP socket. Compare the projection itself
                // without presenting a solo AI report as a player login.
                using var bytes=new System.IO.MemoryStream();
                using(var w=new System.IO.BinaryWriter(bytes,System.Text.Encoding.UTF8,true)) DuelWire.WriteView(w,rival);
                return bytes.ToArray();
            }
            var visible=RivalReport();
            var occupied=Own(d,seat,Hull.Base);
            Require(!d.Apply(1-seat,paid) && !d.Apply(seat,new Directive(Maneuver.Build,a,Yard(0),(int)Hull.Depot)) &&
                !d.Apply(seat,new Directive(Maneuver.PlaceTower,a,occupied.X,occupied.Y)) &&
                d.Apply(seat,paid) && d.Apply(seat,paid) && d.Apply(seat,other) &&
                !d.Apply(seat,new Directive(Maneuver.PlaceTower,c,first.X,first.Y)) &&
                RivalReport().SequenceEqual(visible),"Denied or duplicated dispatch changed the rival report");
            var stream=new SeatReceiver();
            DuelView Read()
            {
                var current=d.View(seat);
                if(seat!=0) return current;
                stream.ReadSnapshot(current,out var wire);
                return wire;
            }
            var promised=Read();
            int wallet=before.Stock-price*2;
            Require(RidgeSiting.Count(promised,Hull.Depot)==2 && promised.Stock==wallet &&
                !promised.Layout.Blocked(first.X,first.Y) &&
                promised.Units.Count(u=>u.Placement && u.FoundationId==0 && u.PaidAlloy==price)==2,
                "Payment did not create two private, non-physical claims");
            Order(d,seat,Maneuver.Stop,b);
            Require(Read().Stock==wallet+price && d.Apply(seat,other),"Pre-commit refund or replacement");
            Adjust(d,GridField("depotLimit"),1);
            Adjust(d,GridField("Depot.alloy"),price+5);
            Adjust(d,GridField("Depot.ticks"),total+30);
            Require(!d.Apply(seat,new Directive(Maneuver.PlaceDepot,c,first.X+30591,first.Y)) &&
                d.Apply(seat,paid) && Read().Stock==wallet,"Cap edit lost, re-priced or expanded the paid work");
            PaidDepotFoundations(d,(seat,a,first));
            var wall=Read().Units.Single(u=>u.Kind==Hull.Depot && At(u,first));
            Require(wall.BuildTotal==total && wall.BuildTicks>0 && wall.PaidAlloy==price && wall.Pad==-1 &&
                Read().Layout.Blocked(first.X,first.Y) && RidgeSiting.Count(Read(),Hull.Depot)==2,
                "Foundation did not inherit the original terms or site");
            Order(d,seat,Maneuver.Stop,a);
            Advance(d,10);
            Require(Actor(d,seat,wall.Id).BuildTicks==wall.BuildTicks && Read().Stock==wallet,
                "Stopping after commitment paid money back or advanced the work");
            Order(d,seat,Maneuver.ResumeSite,a,wall.Id);
            Require(!d.Apply(seat,new Directive(Maneuver.ResumeSite,c,wall.Id)), "Second active builder claimed one job");
            var secondCrew=Read().Units.Single(u=>u.Id==b);
            var secondWall=Read().Units.FirstOrDefault(u=>u.Kind==Hull.Depot && At(u,second));
            if(saved!=null)
            {
                Require(d.Tick==48 && wall.Id==21 && secondWall==null && b==saved.SecondBuilder &&
                    secondCrew.State==Work.Build && secondCrew.RouteHeld && secondCrew.Standby==Standby.NoLane &&
                    secondCrew.FoundationId==0 && secondCrew.PaidAlloy==price && d.OrderedNorth(b).Length==0 &&
                    At(secondCrew,(1563150,-932920)) && (secondCrew.TargetX,secondCrew.TargetY)==(1555800,-933000) &&
                    RidgeConvoy.Blocks(new RidgeSite(wall),Hull.Worker,secondCrew.TargetX,secondCrew.TargetY) &&
                    Read().Stock==wallet,"The retained footprint must hold the exact paid builder at tick 48");
                Console.WriteLine($"PASS held paid depot builder {b} at tick {d.Tick}, escrow {secondCrew.PaidAlloy}, " +
                    $"approach blocked by foundation {wall.Id}");
            }
            if(secondWall==null)
            {
                Require(secondCrew.Placement && (secondCrew.PlannedX,secondCrew.PlannedY)==second &&
                    secondCrew.PaidAlloy==price,"Second builder lost its paid approach");
                secondWall=PaidDepotFoundations(d,(seat,b,second))[0];
            }
            Require(secondWall.BuildTicks==0 || secondWall.BuildTotal==total && secondWall.PaidAlloy==price,
                "Second foundation lost its original paid terms");
            int remaining=Math.Max(Actor(d,seat,wall.Id).BuildTicks,secondWall.BuildTicks);
            Until(d,remaining,()=>Read().Units.Count(u=>u.Kind==Hull.Depot && u.BuildTicks==0)==2,
                "Paid concurrent work failed to survive a capacity decrease");
            Require(Read().Stock==wallet && Actor(d,seat,wall.Id).Health==wall.Maximum,"Duplicate fee or wrong completion");
            var rally=LotPoint(d,seat,c,Hull.Tower,seat==0?1:-1,anyFlank:true);
            Order(d,seat,Maneuver.Rally,wall.Id,rally.X,rally.Y);
            Order(d,seat,Maneuver.Train,wall.Id,(int)Hull.Patrol);
            // A free lot on the opposite flank can require a long bend
            // around both depots. Separate the paid exit from that walk.
            Until(d,d.Config.Duration(Hull.Patrol)+d.Config.DeployTicks,
                ()=>Read().Units.Any(u=>u.Seat==seat && u.Kind==Hull.Patrol),"A purchased guard failed to exit");
            int guard=Read().Units.Single(u=>u.Seat==seat && u.Kind==Hull.Patrol).Id;
            int road=OrderedTravelTicks(d,seat,guard,rally);
            Until(d,road+10*Duel.Rate,()=>Read().Units.Any(u=>u.Id==guard && At(u,rally)),
                "The purchased guard failed to reach its exact rally");
            var oldHQ=Own(d,seat,Hull.Base);
            d.StrikeSite(oldHQ.Id);
            d.Step();
            var newHome=LotPoint(d,seat,c,Hull.Base,0,oldHQ);
            Order(d,seat,Maneuver.PlaceBase,c,newHome.X,newHome.Y);
            Until(d,1600,()=>Read().Units.Any(u=>u.Kind==Hull.Base && At(u,newHome) && u.BuildTicks==0),
                "Headquarters did not rebuild at the new point");
            Console.WriteLine($"PASS seat {seat} exact {first}/{second}, paid reserves and foundations survive live 6→1, re-quote, stop, resume and rally, replacement HQ {newHome}");
        }

        private static void FreeMemory(int seat)
        {
            var d=LotGame(seat,false,1);
            var home=Own(d,seat,Hull.Base);
            int rival=1-seat;
            var scout=Own(d,rival,Hull.Worker);
            var original=d.View(rival);
            var site=new RidgeSite(home);
            var p=Enumerable.Range(0,RidgeSite.Faces).Select(site.Approach).First(point=>
                !d.View(seat).Layout.Blocked(point.X,point.Y) &&
                d.View(seat).Units.All(c=>Math.Abs(c.X-point.X)>2400 || Math.Abs(c.Y-point.Y)>2400));
            Require(!original.Layout.Blocked(home.X,home.Y),"Hidden site blocked a private route");
            d.StageReach(scout.Id,p);
            d.Step();
            var seen=ShelterPacket(d,rival);
            Require(seen.Units.Any(u=>u.Id==home.Id) && seen.Layout.Blocked(home.X,home.Y),
                "Visible site did not enter the navigation record");
            d.StageReach(scout.Id,(scout.X,scout.Y));d.Step();
            var lost=ShelterPacket(d,rival);
            Require(lost.Units.All(u=>u.Id!=home.Id) && lost.Layout.Blocked(home.X,home.Y) &&
                lost.Layout.Structures.Any(s=>s.Id==home.Id),"Stale report lost or live opponent retained");
            Console.WriteLine($"PASS seat {seat} unseen → visible → remembered actor {home.Id}, exact footprint via seat wire");
        }
    }
}
