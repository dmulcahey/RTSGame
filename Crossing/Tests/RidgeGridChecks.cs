#nullable enable
using System.Linq;

namespace Crossing
{
    public sealed partial class Duel
    {
        // A staged occupied survey, actual paid tickets and the same owner
        // report used by Think. No actions are accepted by this observation.
        internal void CheckShift(int producer,bool topUp,bool expansion) =>
            RidgeOpponent.CheckShift(this,producer,topUp,expansion);

        private sealed partial class RidgeOpponent
        {
            internal static void CheckShift(Duel game,int producer,bool topUp,bool expansion)
            {
                var v=game.View(0);
                using var plan=new Decision(v,null);
                var site=plan.Team.Single(c=>c.Id==producer);
                if (NextShift(site,false,v.Config.ThinkTicks)!=topUp)
                    throw new System.InvalidOperationException($"Wrong booking at {v.Tick}: {site.Queued} jobs, {site.QueueTicks} ticks");
                var ai=new RidgeOpponent();
                var supply=new SupplyMap(plan,ai.exhausted,(_,_)=>false,ai.reconsider,null,new PlanWriter(game));
                Hull? kind=supply.Plan(plan.Workers,null,false,false,out var focus);
                if ((kind==Hull.Depot && focus.Node<0)!=expansion)
                    throw new System.InvalidOperationException($"Unexpected production expansion {kind} at {focus} · {supply.Mills} depots · {plan.Workers.Length} workers");
            }
        }

        // Deplete the selected field in one staged observation. There are
        // no intermediate player decisions between these simultaneous edits.
        internal void GridDeplete(params int[] sites)
        {
            using var edit = new Scenario.Edit(this);
            foreach (int site in sites) mined[site] = InitialDeposit(layout,Config,site,SeatCount);
            RefreshSeams();
            if(sites.Any(site=>remaining[site]!=0))
                throw new System.InvalidOperationException("Staged grid depletion left a partial deposit");
        }

        internal int GridYardTarget()
        {
            using var edit = new Scenario.Edit(this);
            var crew=units.First(u=>u.Seat==0 && u.Kind==Hull.Worker);
            var lead=units.First(u=>u.Seat==0 && u.Kind==Hull.Lead);
            var home=SiteOf(units.First(u=>u.Seat==0 && u.Kind==Hull.Base));
            var field=CurrentPassages;
            // Keep the +Y edge-service control. A live Patrol's centre gap
            // can put the collector inside the later wreck's exclusion disc.
            int stand=field.WreckRadius+Scale.Service(crew.Kind)-1;
            int shot=System.Math.Max(Scale.Gap(lead.Kind,Hull.Patrol),field.WreckRadius+Scale.Wall(lead.Kind))+1;
            if(stand<Scale.Gap(crew.Kind,Hull.Patrol) || stand<=field.WreckRadius+Scale.Wall(crew.Kind))
                throw new System.InvalidOperationException("No common live and wreck service clearance");
            // Stage only on a clear approach outside an actual HQ receiving
            // face. Keep the other workers, pickup slots and stocks untouched.
            int lanes=2*RidgeLayout.SlotCount;
            for(int i=0;i<lanes+RidgeSite.Faces;i++)
            {
                var face=i<lanes ? home.Delivery(i/2,i%2!=0) : home.Approach(i-lanes);
                int x=face.X, y=face.Y+Scale.Gap(crew.Kind,crew.Kind), target=y+stand;
                if(!RidgeOpen(crew,face.X,face.Y) || Assigned(crew,face.X,face.Y) ||
                    !field.Visible(face.X,face.Y,home.X,home.Y) ||
                    !RidgeOpen(crew,x,y) || !RidgeConvoy.Clear(field,crew.Kind,x,y,face.X,face.Y) ||
                    !OpenProjectStand(Hull.Patrol,x,target) || !field.Clear(x,y,x,target) ||
                    !field.Visible(x,y,x,target) || !field.WoodlandSight(x,y,x,target)) continue;
                foreach(int flank in new[]{x+shot,x-shot})
                {
                    if(!RidgeOpen(lead,flank,target) || !field.FireLine(flank,target,x,target)) continue;
                    crew.X=x; crew.Y=y;
                    lead.X=flank; lead.Y=target;
                    RidgeStop(crew);
                    RidgeStop(lead);
                    var guard=RidgeAdd(1,Hull.Patrol,(x,target));
                    if(!RidgeOpen(guard,x,target) || !RidgeOpen(crew,x,y) || !RidgeOpen(lead,flank,target))
                        throw new System.InvalidOperationException("Occupied recovery formation");
                    guard.Fire=FirePolicy.Hold;
                    guard.Health=1;
                    return guard.Id;
                }
            }
            throw new System.InvalidOperationException($"No clear recovery lane at HQ #{home.Id} on {field.Code}");
        }

        internal (int X,int Y) GridRecoveryApproach(int collector,Wreck wreck)
        {
            var crew=Find(collector)!;
            var physical=CurrentPassages;
            var known=TravelFor(crew.Seat);
            int service=WreckStand(known,wreck,false)-1;
            // Keep the crew outside its own sight for both steps of the
            // withdrawal control, even if it travels at full speed.
            int start=FieldSensor(crew,true).Range.Limit+2*((crew.Speed+Rate-1)/Rate)+2;
            const int bearings=16;
            for(int heading=0;heading<bearings;heading++)
            {
                var direction=RidgeHeading.At(heading*RidgeHeading.Turn/bearings);
                var from=(X:wreck.X+Round(start*direction.Cos),Y:wreck.Y+Round(start*direction.Sin));
                var stand=(X:wreck.X+Round(service*direction.Cos),Y:wreck.Y+Round(service*direction.Sin));
                if(RidgeOpen(crew,from.X,from.Y) && RidgeOpen(crew,stand.X,stand.Y) &&
                    !Assigned(crew,stand.X,stand.Y) && known.Visible(stand.X,stand.Y,wreck.X,wreck.Y) &&
                    known.WoodlandSight(stand.X,stand.Y,wreck.X,wreck.Y) &&
                    RidgeConvoy.Clear(physical,crew.Kind,from.X,from.Y,stand.X,stand.Y) &&
                    RidgeConvoy.Clear(known,crew.Kind,from.X,from.Y,stand.X,stand.Y)) return from;
            }
            throw new System.InvalidOperationException($"No remote recovery approach to wreck {wreck.Id} on {physical.Code}");
        }
    }

    public static partial class DuelChecks
    {
        private static int GridField(string key) => Enumerable.Range(0, RidgeConfig.Count)
            .Single(i => RidgeConfig.Setting(i).Key == key);

        // Stage a commissioned lab and dock on the current survey. Both
        // jobs still need a real payment and an uninterrupted grid grant.
        private static void DockDeployment()
        {
            const int seat=0;
            var config=CapacityRules(("startAlloy",1000),("startRare",100),
                ("doctrine.requiredAlloy",0),("doctrine.requiredRare",0),
                ("deployTicks",RidgeConfig.Standard.ThinkTicks));
            var game=CapacityGame(config);
            CapacityStart(game);
            var lot=ScaleLot(game,Hull.Depot,RidgeSite.Access,seat:seat);
            int lab=game.StageScaleActor(seat,Hull.Depot,(lot.X,lot.Y),lot.Heading);
            var shore=FleetShore(game.View(seat).Layout,seat);
            int dock=game.StageScaleActor(seat,Hull.Dock,(shore.X,shore.Y),shore.Heading);
            using var log=Scenario.Record(game,watch:true);
            Order(game,seat,Maneuver.Train,dock,(int)Hull.Skimmer);
            Order(game,seat,Maneuver.Research,lab,1);
            Advance(game,config.Duration(Hull.Skimmer));
            var ready=Actor(game,seat,dock);
            int study=game.View(seat).ResearchTicks;
            Require(config.PlanDue(game.Tick) && ready.QueueTicks==0 &&
                ready.DeployTicks==config.ThinkTicks && study>0 && Actor(game,seat,lab).GridHeld==RidgeGrid.Compute,
                "Expected simultaneous powered deployment and suspended study");
            game.Think(seat);
            var v=game.View(seat);
            Require(v.GridPriority==RidgeGrid.Production && Actor(game,seat,dock).GridHeld==0,
                $"Paid deployment preempted by study at {game.Tick} priority={v.GridPriority}");
            Advance(game,ready.DeployTicks);
            Require(Actor(game,seat,dock).Queued==0 &&
                game.View(seat).Units.Count(c=>c.Seat==seat && c.Kind==Hull.Skimmer)==1 &&
                game.View(seat).ResearchTicks==study,"Paid collector failed to launch exactly once");
            game.Think(seat);
            game.Step();
            Require(game.View(seat).ResearchTicks==study-1,"Lab did not resume after collector deployment");
            CapacityReplay(log,game);
        }

        private static Duel RecoveryOpening(RidgeConfig config)
        {
            var d=Scenario.Open(Arena.Ridge,Side.FarShore,Side.Custodians,config,solo:true);
            Require(d.Apply(0,Ready) && d.Apply(1,Ready) && d.AllActiveSeatsReady &&
                d.View(0).Layout.FreePlacement,"Current recovery opening");
            return d;
        }

        private static void GridOpponentChecks(RidgeConfig funded)
        {
            DockDeployment();
            // Dispatch through the real public Think cadence, never the
            // opponent's internal chooser. No extra simulation between orders.
            var d = DeployedMatch(funded, true);
            int lab = d.FrontierDepot(1).Id, hq = Own(d, 1, Hull.Base).Id;
            Order(d, 1, Maneuver.Train, hq, (int)Hull.Worker);
            Order(d, 1, Maneuver.Research, lab, 1);
            d.Step();
            var queued = Actor(d, 1, hq);
            int left = d.View(1).ResearchTicks;
            d.Think(1);
            Require(d.View(1).GridPriority == RidgeGrid.Research && Actor(d, 1, hq).GridHeld == RidgeGrid.Compute,
                "AI ignored affordable study on decision tick");
            d.Step();
            Require(d.View(1).ResearchTicks == left - 1 && Actor(d, 1, hq).QueueTicks == queued.QueueTicks &&
                Actor(d, 1, hq).PaidAlloy == queued.PaidAlloy, "AI replaced the held paid job");
            Order(d, 1, Maneuver.Grid, 0, RidgeGrid.Production);
            d.Think(1);
            Require(d.View(1).GridPriority == RidgeGrid.Production, "AI acted between decision ticks");

            // Three outside, one inside and one boarding still fill the
            // five opening jobs. Recruit a scout rather than a sixth worker.
            d = DeployedMatch(solo: true);
            hq = Own(d, 0, Hull.Base).Id;
            var crew = d.View(0).Units.Where(c => c.Seat == 0 && c.Kind == Hull.Worker).ToArray();
            d.StageDoor(hq, crew[4].Id);
            Order(d, 0, Maneuver.Shelter, crew[4].Id, hq);
            Advance(d, d.Config.ThinkTicks + 1);
            Require(d.View(0).Residents.Single().Id == crew[4].Id, "AI shelter fixture missing resident");
            Order(d, 0, Maneuver.Shelter, crew[3].Id, hq);
            var lane = SettlementLane(d);
            d.Think(0);
            queued = Actor(d, 0, hq);
            Require(d.View(0).GridPriority == RidgeGrid.Defence && queued.GridHeld == RidgeGrid.Power &&
                queued.Next == Hull.Scout && queued.Queued == 1 &&
                Actor(d, 0, crew[3].Id).BoardingId == hq && d.View(0).Residents.Single().Leaving,
                "AI missed tower contact, interrupted boarding or miscounted sheltered workers");
            d.Step();
            Require(d.View(0).Units.All(c => c.Id != lane.Target) &&
                Actor(d, 0, hq).QueueTicks == queued.QueueTicks, "AI failed to power the tower before production");
            Advance(d, d.Config.ThinkTicks - 1);
            d.Think(0);
            Require(d.View(0).GridPriority == RidgeGrid.Production, "AI did not relinquish defence after contact");
            d.Step();
            Require(Actor(d, 0, hq).QueueTicks == queued.QueueTicks - 1, "AI failed to resume paid training");

            // Use open vision so that actual exhaustion is observable.
            d = RecoveryOpening(Preset((GridField("fog"), 0), (GridField("startAlloy"), 0), (GridField("startingWorkers"), 1),
                (GridField("startingGuards"), 0), (GridField("salvagePercent"), 50)));
            var opening = d.View(0);
            d.GridDeplete(Enumerable.Range(0,opening.Layout.SiteTotal)
                .Where(i=>!RidgeLayout.IsRare(opening.Layout.DepositClass(i).Type)).ToArray());
            int victim = d.GridYardTarget();
            d.Step();
            var visible = d.View(0);
            Require(visible.Remaining.Length==visible.Layout.SiteTotal &&
                Enumerable.Range(0, visible.Remaining.Length).All(i =>
                RidgeLayout.IsRare(visible.Layout.DepositClass(i).Type) ||
                    visible.Observed(i) && visible.Layout.TrySite(i,out _) && visible.Remaining[i] == 0),
                "AI recovery fixture requires observed alloy exhaustion");
            Require(visible.Wrecks.Count()==1,"No first-step kill on the AI recovery lane");
            var scrap = visible.Wrecks.Single();
            var idle = Own(d, 0, Hull.Worker);
            // Along this +Y lane the worker is already within reach of the
            // edge. The standing crew can service the chassis even though
            // it is physically impossible to travel to its centre.
            int reach=visible.Layout.WreckRadius+visible.Layout.Scale.Service(Hull.Worker);
            Require(scrap.Id == victim && idle.State == Work.Idle && idle.Cargo == 0 &&
                scrap.X==idle.X && scrap.Y>idle.Y && scrap.Y-idle.Y<=reach &&
                !visible.Layout.Clear(idle.X,idle.Y,scrap.X,scrap.Y) &&
                visible.Layout.Visible(idle.X,idle.Y,scrap.X,scrap.Y) &&
                visible.Layout.WoodlandSight(idle.X,idle.Y,scrap.X,scrap.Y),
                $"Expected blocked chassis and crew in service range {idle.Id} at {idle.X},{idle.Y}, {idle.State}, wreck {scrap.X},{scrap.Y} reach {reach}");
            d.Think(0);
            var assigned = Own(d, 0, Hull.Worker);
            Require(assigned.Id == idle.Id && assigned.State == Work.Salvage &&
                assigned.WreckId == victim && d.View(0).Stock == 0,
                $"AI worker {assigned.Id} chose {assigned.State} node {assigned.NodeId} wreck {assigned.WreckId}, expected wreck {victim}");
            Until(d, Duel.Rate * 8, () => d.View(0).Salvaged > 0, "AI recovery never reached the works");
            Require(d.View(0).Stock == 8 && d.View(0).Delivered == 0,
                "AI recovered scrap did not use physical settlement");
            System.Console.WriteLine("PASS Ridge AI decision cadence, research, tower priority, boarding, evacuation and worker scrap recovery");
        }

        private static void ProgressionCapacity()
        {
            // A clinic + two substations and a radiator + two cranes
            // each need room for one surviving settlement as well.
            void Check(RidgeConfig rules,bool procession,bool mover,bool paired=true)
            {
                string names=RidgeAdvance.SetupExclusions(rules,paired);
                Require(names.Contains("Procession")!=procession && names.Contains("House mover")!=mover,
                    $"Wrong simultaneous prerequisites at {rules.SiteLimit} sites, {rules.Digest}: [{names}]");
            }
            foreach(int total in new[]{2,3,4})
                Check(CapacityRules(("siteLimit",total)),total>=4,total>=4);
            Check(CapacityRules(("siteLimit",4),("Crane.limit",1)),true,false);
            Check(CapacityRules(("siteLimit",4),("Substation.limit",1)),false,true);
            var linked=CapacityRules(("siteLimit",2),("baseCompute",4),("depotCompute",1),("studyCompute",3));
            Require(RidgeAdvance.StudySetupIssue(linked)=="" &&
                RidgeAdvance.SetupExclusions(linked,true).Contains("Depot links") &&
                !RidgeAdvance.SetupExclusions(CapacityRules(("siteLimit",3),("baseCompute",4),
                    ("depotCompute",1),("studyCompute",3)),true).Contains("Depot links"),
                "A single research depot was counted in place of a working pair");
            var future=CapacityRules(("siteLimit",4),("basePower",2),("depotPower",2),
                ("worksPower",8),("clinicPower",5));
            Check(future,true,true); // commissioning could supply the clinic
            Check(future,false,true,paired:false);
            var rules=CapacityRules(("siteLimit",4),("basePower",2),("depotPower",2),("clinicPower",5),
                ("trainPower",2),("startAlloy",1800),("startRare",200),("worksEnabled",0));
            Check(rules,false,true);

            // Stage only the researched lots. The forecast, payment, live
            // supply, reservation, progress and replay all use the normal game.
            var d=new Duel(Arena.Ridge,Side.Custodians,Side.FarShore,rules,true,
                RidgeMap.Generate(68231,false),freePlacement:true);
            Require(d.Apply(0,Ready) && d.Apply(1,Ready),"Progression readiness");
            // Reserve an actual production bay, not the separate convoy
            // exercise's tower, secondary exit and 30 m rally corridor.
            // Train still chooses its own position against the occupied map.
            static RidgeSite Assembly(RidgeSite producer)=>RidgeFabrication.Lot(producer,1);
            int host=d.StageConvoy(0,Hull.Procession,Assembly),crane=d.StageConvoy(1,Hull.Mover,Assembly);
            d.Step();
            using var recording=Scenario.Record(d,watch:true);
            var recruit=new Directive(Maneuver.Train,host,(int)Hull.Procession);
            string Eligibility() => RidgeDesigns.Eligible(d.View(0),Actor(d,0,host),Hull.Procession);
            int stock=d.View(0).Stock;
            Require(Eligibility().Contains("clinic") && !d.Apply(0,recruit) && d.View(0).Stock==stock,
                "An unpowered clinic unlocked or charged for assembly");
            Adjust(d,GridField("basePower"),5);
            Require(Eligibility()=="" && d.Apply(0,recruit) &&
                d.Apply(1,new Directive(Maneuver.Train,crane,(int)Hull.Mover)),
                "Working project sites could not begin a paid assembly");
            int paid=d.View(0).Stock, left=Actor(d,0,host).QueueTicks, east=Actor(d,1,crane).QueueTicks;
            d.Step();
            Require(paid==stock-rules.Price(Hull.Procession) &&
                Own(d,0,Hull.Clinic).GridHeld==RidgeGrid.Power && Actor(d,0,host).QueueTicks==left &&
                Actor(d,1,crane).QueueTicks==east-1,"A denied clinic allocation changed paid work or the other grid");
            Adjust(d,GridField("basePower"),7);
            d.Step();
            Require(Actor(d,0,host).QueueTicks==left-1 && d.View(0).Stock==paid &&
                Eligibility().Contains("in production") && !d.Apply(0,recruit),
                "Restored clinic failed to resume the paid project or duplicated a unique landmark");
            int worker=Own(d,0,Hull.Worker).Id;
            Adjust(d,GridField("siteLimit"),5);
            Adjust(d,GridField("Substation.limit"),1);
            Require(RidgeSiting.Ready(d.View(0),worker,Hull.Substation).Contains("limit"),
                "Explicit substation cap failed to block a new order");
            Adjust(d,GridField("Substation.limit"),0);
            Require(RidgeSiting.Ready(d.View(0),worker,Hull.Substation)=="" &&
                d.Config.BuildingLimit(Hull.Substation)==5 && Actor(d,0,host).Jobs.Length==1,
                "Removing a type cap failed to restore the shared pool or disturbed the paid landmark");
            CapacityReplay(recording,d);
            System.Console.WriteLine("PASS joint site prerequisites, live power loss, paid recovery, uniqueness and cap removal");
        }

        private static void IndustryChecks()
        {
            ProgressionCapacity();
            // Boundary from a real rejected competitive setup. A single
            // free site cannot host both the founding HQ and its lab.
            RidgeConfig Rules(int compute,int sites=4,int depots=2,int progress=1) =>
                CapacityRules(("hqLimit",1),("depotLimit",depots),("siteLimit",sites),
                    ("baseCompute",1),("depotCompute",1),("studyCompute",compute),
                    ("progression",progress),("startAlloy",1000),("startRare",100),
                    ("doctrine.requiredAlloy",0),("doctrine.requiredRare",0));
            var impossible=Rules(4);
            string issue=RidgeAdvance.StudySetupIssue(impossible);
            Require(issue.Contains("4 compute") && issue.Contains("3") &&
                RidgeAdvance.SetupExclusions(impossible,paired:true).Contains(issue) &&
                RidgeAdvance.StudySetupIssue(Rules(3))=="" &&
                RidgeAdvance.StudySetupIssue(Rules(4,3,3))!="" &&
                RidgeAdvance.StudySetupIssue(Rules(4,4,3))=="" &&
                RidgeAdvance.StudySetupIssue(Rules(0,1))!="" &&
                RidgeAdvance.StudySetupIssue(Rules(4,1,1,0))=="","Invalid progression ceiling");
            try
            {
                _=new Duel(Arena.Ridge,Side.FarShore,Side.Custodians,impossible);
                throw new System.InvalidOperationException("Impossible competitive research admitted");
            }
            catch (System.ArgumentException ex) when (ex.Message.Contains(issue)) { }
            _=DeployedMatch(Rules(4,1,1,0));

            // Stage a lab. A currently underpowered project is legal if
            // another depot can supply it. Live edits do not void its fee.
            var game=DeployedMatch(Rules(3),true);
            int lab=game.FrontierDepot(0).Id;
            game.Step();
            var ticket=new Directive(Maneuver.Research,lab,1);
            var opening=game.View(0);
            int charge=opening.Config.ProjectAlloy(1),premium=opening.Config.ProjectRare(1);
            Require(opening.ComputeSupply<opening.Config.StudyCompute && game.Apply(0,ticket),
                "Recoverable study shortage rejected");
            int ticks=game.View(0).ResearchTicks;
            Adjust(game,GridField("studyCompute"),4);
            game.Step();
            var paid=game.View(0);
            Require(paid.Stock==opening.Stock-charge && paid.Rare==opening.Rare-premium &&
                paid.ResearchTicks==ticks && Actor(game,0,lab).GridHeld==RidgeGrid.Compute,
                "Shortage consumed or refunded the paid ticket");
            var restored=Duel.RestoreState(game.SaveState());
            Adjust(restored,GridField("baseCompute"),3);
            restored.Step();
            Require(restored.View(0).ResearchTicks==ticks-1 && restored.View(0).Stock==paid.Stock &&
                restored.View(0).Rare==paid.Rare,"Restored study lost progress or paid twice");
            Order(game,0,Maneuver.CancelResearch,lab);
            var check=game.View(0);
            Require(RidgeAdvance.Need(check,check.ReportedContact(lab)!,1)==issue &&
                !game.Apply(0,ticket) && game.View(0).Stock==opening.Stock && game.View(0).Rare==opening.Rare,
                "Permanently infeasible replacement charged");

            // An idle trainer is usable capacity. Only a busy settlement
            // should consider another local mill. Preserve every paid tail.
            var live=CapacityGame(Rules(2));
            CapacityStart(live);
            var lot=ScaleLot(live,Hull.Depot,RidgeSite.Access,seat:0);
            int yard=live.StageScaleActor(0,Hull.Depot,(lot.X,lot.Y),lot.Heading);
            int hq=Own(live,0,Hull.Base).Id;
            using var log=Scenario.Record(live,watch:true);
            Order(live,0,Maneuver.Train,hq,(int)Hull.Patrol);
            live.CheckShift(hq,false,false);
            Order(live,0,Maneuver.Train,yard,(int)Hull.Patrol);
            live.CheckShift(hq,false,true);
            Advance(live,Actor(live,0,hq).QueueTicks-live.Config.ThinkTicks);
            live.CheckShift(hq,true,true);
            Order(live,0,Maneuver.Train,hq,(int)Hull.Worker);
            live.CheckShift(hq,false,true);
            Require(RidgeRecruitment.From(live.View(0)).Strength(Hull.Worker)==live.Config.StartingWorkers+1,
                "Paid tail worker absent from staffing");
            CapacityReplay(log,live);
            System.Console.WriteLine("PASS study feasibility, live shortage, restore, trainer utilization and paid tail");
        }

        private static void GridChecks()
        {
            IndustryChecks();
            var config = Preset((GridField("startAlloy"), 1000), (GridField("startRare"), 100),
                (GridField("fog"), 0), (GridField("doctrine.requiredAlloy"), 0),
                (GridField("doctrine.requiredRare"), 0));
            var d = DeployedMatch(config, true);
            int hq = Own(d, 0, Hull.Base).Id, lab = d.FrontierDepot(0).Id;
            Order(d, 0, Maneuver.Train, hq, (int)Hull.Worker);
            Order(d, 0, Maneuver.Research, lab, 1);
            var paid = d.View(0);
            int job = Actor(d, 0, hq).QueueTicks;
            Require(paid.Stock == 810 && paid.Rare == 80 && paid.PowerSupply == 5 &&
                paid.PowerUsed == 2 && paid.PowerDemand == 4 && paid.ComputeSupply == 2 &&
                paid.ComputeUsed == 1 && paid.ComputeDemand == 3 &&
                Actor(d, 0, lab).GridHeld == RidgeGrid.Compute, "Ridge compute contention or changed quote");
            d.Step();
            Require(Actor(d, 0, hq).QueueTicks == job - 1 && d.View(0).ResearchTicks == paid.ResearchTicks,
                "suspended research ran");
            Order(d,0,Maneuver.Grid,hq,RidgeGrid.First);
            Require(!d.Apply(0,new Directive(Maneuver.Grid,Own(d,0,Hull.Worker).Id,RidgeGrid.First)) &&
                !d.Apply(0,new Directive(Maneuver.Grid,hq,RidgeGrid.Suspended+1)) &&
                Actor(d,0,hq).GridMode==RidgeGrid.First &&
                !d.Apply(0, new Directive(Maneuver.Grid, 0, -1)) &&
                !d.Apply(0, new Directive(Maneuver.Grid, 0, 256)) &&
                !d.Apply(0, new Directive(Maneuver.Grid, 0, 1, 1)), "invalid grid directive");
            Order(d,0,Maneuver.Grid,hq,RidgeGrid.Normal);
            var paired = DeployedMatch(config);
            int producer = Own(paired, 0, Hull.Base).Id, peerLab=paired.FrontierDepot(0).Id;
            Order(paired,0,Maneuver.Train,producer,(int)Hull.Worker);
            Order(paired,0,Maneuver.Research,peerLab,1);
            byte[] other = SeatPacket(paired.View(1));
            Order(paired,0,Maneuver.Grid,0,RidgeGrid.Research);
            Order(d, 0, Maneuver.Grid, 0, RidgeGrid.Research);
            Require(other.SequenceEqual(SeatPacket(paired.View(1))) && Actor(paired, 1, producer).GridHeld == 0 &&
                Actor(d, 0, hq).GridHeld == RidgeGrid.Compute, "grid reservation leaked under open vision");
            d.Step();
            Require(Actor(d, 0, hq).QueueTicks == job - 1 && d.View(0).ResearchTicks == paid.ResearchTicks - 1,
                "research priority did not preempt production");
            Order(d, 0, Maneuver.Pause, 1);
            Adjust(d, GridField("baseCompute"), 2);
            d.Step();
            Require(d.View(0).ComputeUsed == 3 && Actor(d, 0, hq).GridHeld == 0 &&
                Actor(d, 0, hq).QueueTicks == job - 1, "live compute change advanced paused queue");
            Order(d, 0, Maneuver.Step, 0);
            d.Step();
            Require(Actor(d, 0, hq).QueueTicks == job - 2 && d.View(0).ResearchTicks == paid.ResearchTicks - 2 &&
                d.View(0).Stock == paid.Stock && d.View(0).Rare == paid.Rare, "resume charged twice or lost progress");
            Order(d, 0, Maneuver.Pause, 0);
            d.StrikeSite(lab);
            d.Step();
            Require(d.View(0).PowerSupply == 3 && d.View(0).Research == 0 && Actor(d, 0, hq).QueueTicks == job - 3,
                "destroyed depot still supplied the grid");
            Scenario.ObserveOutcome("GridChecks/power-priority-and-pause",new {
                paid.Stock, paid.Rare, paid.PowerSupply, paid.PowerDemand, paid.ComputeDemand,
                PowerAfterLoss=d.View(0).PowerSupply, StudyAfterLoss=d.View(0).Research,
                QueueProgress=job-Actor(d,0,hq).QueueTicks });

            d = DeployedMatch(solo: true);
            hq = Own(d, 0, Hull.Base).Id;
            var lane = SettlementLane(d);
            Order(d, 0, Maneuver.Train, hq, (int)Hull.Worker);
            d.Step();
            Require(Actor(d, 0, lane.Tower).GridHeld == RidgeGrid.Power && Actor(d, 0, lane.Target).Health == 1,
                "unpowered tower fired");
            int before = d.View(0).Stock;
            job = Actor(d, 0, hq).QueueTicks;
            Adjust(d, GridField("salvagePercent"), 50);
            Adjust(d, GridField("Patrol.alloy"), 140);
            Order(d, 0, Maneuver.Grid, 0, RidgeGrid.Defence);
            d.Step();
            var kill = d.View(0);
            Require(kill.Units.All(u => u.Id != lane.Target) && kill.Salvaged == 0 &&
                kill.Stock == before && kill.Delivered == 0 && d.View(1).Wrecks.Length == 0 &&
                kill.Wrecks.Single().Amount == 35 && kill.Wrecks.Single().Id == lane.Target &&
                Actor(d, 0, hq).QueueTicks == job, "salvage repriced, leaked or paid on lethal hit");
            var restored=Duel.RestoreState(d.SaveState());
            Require(kill.Layout.HasWrecks && ShelterPacket(d,0).Layout.HasWrecks &&
                !d.View(1).Layout.HasWrecks &&
                ShelterPacket(restored,0).Layout.HasWrecks && !restored.View(1).Layout.HasWrecks,
                "An unobserved wreck disclosed its position through movement geometry");
            Adjust(d, GridField("basePower"), 4);
            int collector = Own(d, 0, Hull.Worker).Id;
            var wreck=kill.Wrecks.Single();
            d.StageReach(collector,d.GridRecoveryApproach(collector,wreck));
            Order(d, 0, Maneuver.Recover, collector, lane.Target);
            d.Step();
            Require(Actor(d, 0, hq).QueueTicks == job - 1 && d.View(0).Stock == kill.Stock &&
                Actor(d, 0, collector).WreckId == lane.Target && Actor(d, 0, collector).Cargo == 0,
                "power restoration failed or remote pickup");
            d.StrikeSite(lane.Tower);
            d.Step();
            Require(d.View(0).Wrecks.Length == 0 && Actor(d, 0, collector).WreckId == 0 &&
                Actor(d, 0, collector).State == Work.Idle &&
                !d.Apply(0, new Directive(Maneuver.Recover, collector, lane.Target)),
                "recovery persisted after losing sight of the wreck");

            d = RecoveryOpening(Preset((GridField("salvagePercent"), 50), (GridField("alloyRecovery"), 300)));
            int victim = d.GridYardTarget();
            d.Step();
            var yard = d.View(0);
            var crews = yard.Units.Where(c => c.Seat == 0 && c.Kind == Hull.Worker).ToArray();
            collector = crews[0].Id;
            Require(yard.Wrecks.Count()==1 && yard.Wrecks.Single().Id==victim &&
                yard.Wrecks.Single().Amount == 35 && yard.Stock == d.Config.StartAlloy, "missing yard wreck");
            Order(d, 0, Maneuver.Recover, collector, victim);
            Require(!d.Apply(0, new Directive(Maneuver.Recover, crews[1].Id, victim)) &&
                !d.Apply(1, new Directive(Maneuver.Recover, collector, victim)) &&
                !d.Apply(0, new Directive(Maneuver.Recover, Own(d, 0, Hull.Base).Id, victim)),
                "two crews, wrong seat or immobile recovery");
            Until(d, 2 * Duel.Rate, () => Actor(d, 0, collector).WorkTicks > 0, "recovery crew did not approach");
            Order(d, 0, Maneuver.Stop, collector);
            Require(d.View(0).Wrecks.Single().Amount == 35 && Actor(d, 0, collector).WreckId == 0,
                "interrupting disassembly consumed material");
            Order(d, 0, Maneuver.Recover, collector, victim);
            d.Step();
            Adjust(d, GridField("yieldPercent"), 200);
            Advance(d, d.Config.SalvageTicks - 1);
            Require(Actor(d, 0, collector).Scrap == 8 && d.View(0).Wrecks.Single().Amount == 27 &&
                d.View(0).Salvaged == 0 && d.View(0).Stock == yard.Stock, "scrap load changed, duplicated or paid early");
            Order(d, 0, Maneuver.Stop, collector);
            Require(!d.Apply(0, new Directive(Maneuver.Recover, collector, victim)) &&
                Actor(d, 0, collector).Scrap == 8, "loaded crew abandoned or stacked scrap");
            Scenario.ObserveOutcome("GridChecks/wreck-recovery-and-salvage",new {
                Wreck=kill.Wrecks.Single().Amount, RivalMovementWreck=restored.View(1).Layout.HasWrecks,
                Scrap=Actor(d,0,collector).Scrap, RawRemaining=d.View(0).Wrecks.Single().Amount,
                d.View(0).Salvaged, StockGain=d.View(0).Stock-yard.Stock });
            Order(d, 0, Maneuver.Gather, collector, RidgeLayout.HomeNode(yard.HomePad));
            Until(d, 5 * Duel.Rate, () => d.View(0).Salvaged > 0, "salvage failed to reach receiver");
            var returned = d.View(0);
            Require(returned.Stock == yard.Stock + 8 && returned.Salvaged == 8 && returned.Delivered == 0 &&
                returned.AlloyFraction == 0 && Actor(d, 0, collector).Cargo == 0,
                "salvage refined twice, paid into research or retained");
            Scenario.ObserveOutcome("GridChecks/reroute-to-receiving-yard",new {
                StockGain=returned.Stock-yard.Stock,returned.Salvaged,returned.Delivered,
                returned.AlloyFraction,Actor(d,0,collector).Cargo });

            d = AdminEconomy(RidgeConfig.Standard);
            var start = d.View(0);
            int node = RidgeLayout.HomeNode(start.HomePad);
            d.GridDeplete(node);
            Advance(d, Duel.Rate);
            Require(d.View(0).Remaining[node] == 0 && d.Config.SalvagePercent == 0 &&
                d.Config.RenewTicks == 0, "default exhaustion bypass");
            Adjust(d, GridField("renewTicks"), Duel.Rate);
            Advance(d, Duel.Rate - 1);
            Require(d.View(0).Remaining[node] == 0, "premature renewal");
            d.Step();
            Require(d.View(0).Remaining[node] == 1 && d.View(1).Remaining[node] == -1 &&
                d.View(0).Stock == start.Stock && d.View(0).Delivered == 0, "renewal leaked or paid passively");
            Adjust(d, GridField("renewTicks"), 0);
            int worker = Own(d, 0, Hull.Worker).Id;
            Order(d, 0, Maneuver.Gather, worker, node);
            Until(d, Duel.Rate * 30, () => d.View(0).Delivered != 0, "regenerated ore never delivered");
            Require(d.View(0).Stock == start.Stock + 1 && d.View(0).Delivered == 1 &&
                d.View(0).Remaining[node] == 0, "renewed ore bypassed normal settlement");
            System.Console.WriteLine("PASS Ridge paid grid priority, paused supply, private holds, tower fire, visible wreck claim, interrupted recovery, physical scrap delivery and raw renewal");
            GridOpponentChecks(config);
        }
    }
}
