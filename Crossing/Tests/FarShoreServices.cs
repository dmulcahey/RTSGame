#nullable enable
using System;
using System.Linq;
using static Crossing.RidgeLayout;

namespace Crossing
{
    public sealed partial class Duel
    {
        // Fixtures shorten long walks and provide damaged vehicles and
        // a late obstruction on a held site. Jobs, extraction, hauled ore,
        // shots, cooling and releases run through the live engine.
        internal int StageFar(int seat,Hull kind,(int X,int Y) p,int damage=0)
        {
            using var edit = new Scenario.Edit(this);
            var u=RidgeAdd(seat,kind,p);
            u.Health-=damage;
            if(RidgeDesigns.Building(kind)) RefreshBuildings();
            ObservePassages();
            return u.Id;
        }
        internal void StageFarDeparture(int id)
        {
            var __semanticPoint = Scenario.SemanticSetup.Before(this);
            StageFarDepartureSemanticCore(id);
            if (__semanticPoint != null)
                Scenario.SemanticSetup.RecordGenerated(__semanticPoint, this, (tick, cursor, sha) =>
                    new Scenario.StageFarDeparturePreparation(tick, cursor, sha, id));
        }

        private void StageFarDepartureSemanticCore(int id)
        {
            using var edit = new Scenario.Edit(this);
            var u=Find(id)!;
            ReleaseTask(u);
            units.Remove(u);
            if(RidgeDesigns.Building(u.Kind)) RefreshBuildings();
        }

        // Put a concealed scout before the reserve and the next legal
        // targets in a later word. A detection query must not erase them.
        internal void CheckSweepAim()
        {
            int edge=Config.EdgeDepth, start=edge+Config.CloseDetect+1;
            // Keep the exact range boundary and the deliberate tie, but
            // choose an unobstructed ray for the actual gun footprint.
            bool SweepLane(WoodlandFace candidate)
            {
                var site=candidate.At(start);
                var probe=new Unit(0,1,Hull.Eccentric,site.X,site.Y,sides[1]);
                if(!RidgeOpen(probe,site.X,site.Y)) return false;
                RidgeApplyStats(probe);
                int span=LiveReach(probe),end=start+span+CombatBody(probe).Radius;
                var tip=candidate.At(end+1);
                var fringe=candidate.At(edge);
                var map=CurrentPassages;
                bool Fits(Hull kind,int at)
                {
                    var point=candidate.At(at);
                    return RidgeConvoy.Fits(map,kind,point.X,point.Y);
                }
                return Fits(Hull.Worker,start+span) && Fits(Hull.Patrol,end-1) &&
                    Fits(Hull.Worker,end) && Fits(Hull.Worker,end+1) &&
                    map.FireLine(fringe.X,fringe.Y,site.X,site.Y) &&
                    map.FireLine(site.X,site.Y,tip.X,tip.Y);
            }
            var face=ScreenFace(0,SweepLane);
            var gun=Find(AtScreen(0,1,Hull.Eccentric,start,0,lane:face))!;
            var scout=Find(AtScreen(0,0,Hull.Scout,edge,0,lane:face))!;
            StageSensorReserve();
            int reach=LiveReach(gun), rim=CombatBody(gun).Radius;
            Unit Target(Hull kind,int gap) => RidgeAdd(0,kind,face.At(start+gap));
            var first=Target(Hull.Worker,reach);
            Target(Hull.Worker,reach);
            units.Remove(first);
            units.Add(first); // Reverse the ID tie.
            var armed=Target(Hull.Patrol,reach+rim-1);
            var focus=Target(Hull.Worker,reach+rim);
            var beyond=Target(Hull.Worker,reach+rim+1);
            gun.FieldMode=FieldOp.Sweep;
            gun.FieldTarget=focus.Id;
            gun.Fire=FirePolicy.Hold;
            gun.Cooldown=0;
            EnterPhase(RidgePhase.Combat);
            try
            {
                // Index the focus at the more distant edge. Rebuilding
                // must restore exactly the original boundary shot.
                double x=focus.X;
                focus.X=OriginX+(gun.X<OriginX ? layout.Margin : -layout.Margin);
                PrepareCandidates(Phase);
                focus.X=x;
                var grid=candidates!;
                if(!grid.Ready(this,Phase) || SweepAim(gun,default)!=null)
                    throw new InvalidOperationException("Stale sweep selection escaped detection");
                PrepareCandidates(Phase);
                var sight=Config.Fog ? new uint[grid.Words] : null;
                var selections=new System.Collections.Generic.List<int>();
                void Compare(FirePolicy fire,int partner,Unit? expected,int cooldown=0)
                {
                    gun.Fire=fire;
                    gun.Cooldown=cooldown;
                    gun.FieldPartner=partner;
                    candidates=null;
                    var full=SweepAim(gun,default);
                    int next=gun.Detail.Partner;
                    gun.FieldPartner=partner;
                    candidates=grid;
                    var indexed=SweepAim(gun,sight==null ? default : new MapSight(grid,sight));
                    if(full!=expected || indexed!=full || gun.Detail.Partner!=next ||
                        next!=(cooldown==0 && full!=null ? full.Id : partner))
                        throw new InvalidOperationException($"Sweep fog={Config.Fog} fire={fire} last={partner} " +
                            $"expected={expected?.Id} full={full?.Id} indexed={indexed?.Id} next={gun.Detail.Partner}");
                    selections.Add(indexed?.Id ?? 0);
                }
                Compare(FirePolicy.Hold,0,focus);
                Compare(FirePolicy.Hold,focus.Id,null);
                Compare(FirePolicy.ArmedOnly,focus.Id,armed);
                Compare(FirePolicy.Free,scout.Id,first,gun.Period);
                gun.FieldTarget=beyond.Id;
                Compare(FirePolicy.Hold,0,null);
                gun.FieldTarget=scout.Id;
                Compare(FirePolicy.Free,0,Config.Fog ? first : scout);

                // With the focus spent the entire selection is exhausted.
                Compare(FirePolicy.Free,scout.Id,first);
                var scan=new CandidateRows(grid.Selection(),units.Count,grid.ExcludeNonHostile(gun.Seat));
                int visits=0;
                while(scan.Next()>=0) ++visits;
                if(visits==0 || visits>=units.Count) throw new InvalidOperationException("Sweep did not prune the roster");
                Scenario.ObserveOutcome($"SweepAim/fog-{(Config.Fog ? "on" : "off")}", new {
                    Config.Fog, Focus = focus.Id, Armed = armed.Id, First = first.Id, Scout = scout.Id,
                    Selections = selections, Visits = visits, Full = units.Count
                }, DuelChecks.FarShoreServicesCase);
                Console.WriteLine($"Sweep candidate visits fog={Config.Fog} full={units.Count} indexed={visits}");
            }
            finally { EnterPhase(RidgePhase.Idle); }
        }
    }

    public static partial class DuelChecks
    {
        internal const string FarShoreServicesCase = "RIDGE_ROLES.DuelChecks.FarShoreServices";

        private static (int X,int Y) KilnGround(DuelView v) => CivicGround(v,22000,18000,
            (Hull.Workshop,-12500,0),(Hull.Workshop,12500,0),(Hull.Depot,-10000,21000),
            (Hull.Radiator,10000,21000),(Hull.Workshop,0,0));

        public static void FarShoreServices()
        {
            foreach(int fog in new[]{0,1})
            {
                var field=CapacityGame(CapacityRules(("fog",fog)),false);
                CapacityStart(field);
                field.StageScaleDuel();
                field.CheckSweepAim();
            }
            var cfg=Preset((GridField("startAlloy"),1000),(GridField("startRare"),100),
                (GridField("worksSeat"),30),(GridField("worksSpeed"),4500),(GridField("worksHP"),50),
                (GridField("Heavy.damage"),48),(GridField("siege"),200),(GridField("repairTicks"),6),
                (GridField("veteranWork"),2),(GridField("doctrine.ticks"),30),
                (GridField("doctrine.requiredAlloy"),0),(GridField("doctrine.requiredRare"),0),
                (GridField("kilnDuty"),30),(GridField("basePower"),8),(GridField("baseCompute"),8));
            foreach(int seat in new[]{0,1})
            {
                int rival=1-seat;
                var board=ShopSurvey(seat);
                Duel Start(RidgeConfig? rules=null)
                {
                    var d=Scenario.Open(Arena.Ridge,seat==0 ? Side.FarShore : Side.Custodians,
                        seat==1 ? Side.FarShore : Side.Custodians,rules ?? cfg,false,board);
                    Require(d.Apply(0,Ready) && d.Apply(1,Ready),"Far Shore readiness");
                    return d;
                }
                var cold=Start();
                var opening=cold.View(seat);
                var folded=opening.HomeWorks.Point(board,seat);
                var ring=FreeBerth(cold,seat);
                void Anchor(Duel d,bool late=false)
                {
                    var from=d.View(seat).HomeWorks.Point(board,seat);
                    Order(d,seat,Maneuver.SiteWorks,0,ring.X,ring.Y);
                    Until(d,DriveTicks(cfg,from,ring),()=>d.View(seat).HomeWorks.Phase==SitePhase.Cold,"Folded shop travel");
                    Require(d.View(seat).HomeWorks.Point(board,seat)==ring,"Shop missed its requested berth");
                    Order(d,seat,Maneuver.Found,0,(int)WorksAction.Commission);
                    if(late)
                    {
                        Advance(d,cfg.WorksSeat-1);
                        // Deliberate overlap in the last tick. Only the
                        // enlarged support plate touches this intruder.
                        int obstruction=d.StageFar(rival,Hull.Worker,(ring.X,ring.Y+board.Scale.Get("FS-Anchored").HalfY-Clearance));
                        d.Step();
                        var held=d.View(seat).HomeWorks;
                        Require(!held.Committed && held.Phase==SitePhase.Seating && held.Left==0 && held.Rack==0 &&
                            held.Point(board,seat)==ring &&
                            !d.Apply(seat,new Directive(Maneuver.Found,0,(int)WorksAction.Commission)),
                            "Late encroachment consumed or duplicated the founding kit");
                        d.StageFarDeparture(obstruction);
                        d.Step();
                    }
                    else Advance(d,cfg.WorksSeat);
                    Require(d.View(seat).HomeWorks.Online && RidgeActions.FarCooling(d.View(seat))==1,
                        "The committed kiln needs exactly one fixed radiator");
                }
                Contact Actor(Duel d,int id) => d.View(seat).Units.Single(c=>c.Id==id);
                Contact Packet(Duel d,int observer,int id) => ShelterPacket(d,observer).Units.Single(c=>c.Id==id);
                Directive Action(int id,FieldOp op,int target=0) => new Directive(Maneuver.Operate,id,(int)op,target);
                void Do(Duel d,int id,FieldOp op,int target=0)
                {
                    var before=d.View(seat);
                    var actor=before.Units.Single(c=>c.Id==id);
                    string reason=RidgeActions.FarNeed(before,actor,op,target);
                    Require(reason=="" && !d.Apply(rival,Action(id,op,target)) && d.Apply(seat,Action(id,op,target)),
                        $"Seat {seat} cannot {op} {actor.Kind} {id} against {target} at {d.Tick} · {reason}");
                }

                // Non-deployment ground cannot open an occupied match. Check the startup
                // refusal and the same reserve rule used by Operate without staging an illegal game.
                var hq=Own(cold,seat,Hull.Base);
                int pad=board.PairedHome(0,seat);
                Require(board.AcceptsHome(pad),"Missing valid district on the fixed survey");
                var fixedOpening=RidgeHomestead.Opening(board,seat,pad,cfg);
                var fixedView=new DuelView { Seat=seat, HomePad=opening.HomePad, Layout=board,
                    Config=cfg, HomeWorks=opening.HomeWorks, Units=opening.Units }
                    .WithRoster(cold.Participants,cold.ActiveMask);
                var reserveOrder=Action(hq.Id,FieldOp.Recover);
                bool fixedEligible=RidgeActions.Need(fixedView,hq,reserveOrder)=="";
                bool liveEligible=RidgeActions.Need(opening,hq,reserveOrder)=="";
                Require(!board.FreePlacement && !fixedOpening.Allowed && !fixedEligible && liveEligible,
                    "The reserve bypassed the free-placement roster");
                Scenario.ObserveOutcome($"FixedMapReserve/seat-{seat}", new {
                    Admitted = fixedOpening.Allowed, FixedEligible = fixedEligible,
                    LiveEligible = liveEligible, board.FreePlacement
                }, FarShoreServicesCase);
                string coldCase=$"ColdWorks/seat-{seat}";
                var coldGameplay=Scenario.TimedGameplay(cold,coldCase);
                // Keep the capacity guard valid if a later carrier can house
                // a Thimble. Today's transports cannot accept this chassis.
                var occupied=new DuelView { Seat=seat, HomePad=opening.HomePad, Layout=opening.Layout,
                    Config=cfg, HomeWorks=opening.HomeWorks, Units=opening.Units,
                    Residents=new[]{new Resident { Kind=Hull.Thimble, Host=hq.Id }} }
                    .WithRoster(cold.Participants,cold.ActiveMask);
                Require(RidgeActions.FarNeed(occupied,hq,FieldOp.Recover,0)!="","A housed surveyor was ignored");
                var eyePoint=opening.HomeWorks.Door(board,seat);
                int eye=cold.CivicFixture(rival,Hull.Worker,eyePoint.X,eyePoint.Y);
                Require(cold.View(seat).Units.Any(c=>c.Id==eye) &&
                    RidgeVision.Current(cold.View(seat),eyePoint.X,eyePoint.Y),"Folded shop failed to scout its actual position");
                cold.StageFarDeparture(eye);
                Do(cold,hq.Id,FieldOp.Recover);
                Require(!cold.Apply(seat,Action(hq.Id,FieldOp.Recover)) && Packet(cold,seat,hq.Id).Jobs.Single().Alloy==0,
                    "Reserve surveyor duplicated or charged");
                int ticket=Actor(cold,hq.Id).Jobs.Single().Id;
                Order(cold,seat,Maneuver.CancelJob,hq.Id,ticket);
                Require(cold.View(seat).Stock==cfg.StartAlloy && !Actor(cold,hq.Id).Detail.Deployed,
                    "Cancelled reserve paid alloy or spent its berth");
                Do(cold,hq.Id,FieldOp.Recover);
                Until(cold,cfg.Duration(Hull.Thimble)+10,()=>Actor(cold,hq.Id).Queued==0,"Reserve release");
                int reserve=Own(cold,seat,Hull.Thimble).Id;
                cold.StageFarDeparture(reserve);
                Require(!cold.Apply(seat,Action(hq.Id,FieldOp.Recover)) && cold.View(seat).Stock==cfg.StartAlloy,
                    "Repeat reserve after loss");
                // Work alongside the travelling body. Its depth differs
                // from the seated foundation, and the truck must stay in reach.
                var shell=opening.HomeWorks.Footprint(seat,opening.Own);
                int gap=board.Scale.Service(Hull.Thimble);
                var stand=Math.Abs(ring.X-folded.X)>Math.Abs(ring.Y-folded.Y)
                    ? shell.ToWorld(0,(ring.Y>=folded.Y?1:-1)*(shell.HalfY+gap))
                    : shell.ToWorld((ring.X>=folded.X?1:-1)*(shell.HalfX+gap),0);
                int hurt=cold.StageFar(seat,Hull.Thimble,stand,4);
                Order(cold,seat,Maneuver.SiteWorks,0,ring.X,ring.Y);
                Do(cold,hurt,FieldOp.Repair);
                Advance(cold,cfg.RepairTicks);
                Require(Actor(cold,hurt).Health==Actor(cold,hurt).Maximum && cold.View(seat).Stock==cfg.StartAlloy &&
                    cold.View(seat).HomeWorks.Phase==SitePhase.Moving && cold.View(seat).HomeWorks.Point(board,seat)!=folded,
                    "Cold mend while traveling failed");
                Order(cold,seat,Maneuver.Found,0,(int)WorksAction.Cancel);
                cold.StageFarDeparture(hurt);
                Anchor(cold,true);
                var active=cold.View(seat).HomeWorks;
                var door=active.Door(board,seat);
                int gun=cold.CivicFixture(rival,Hull.Heavy,door.X,door.Y);
                Order(cold,rival,Maneuver.Found,gun,(int)WorksAction.Attack);
                cold.Step();
                Require(cold.View(seat).HomeWorks.Phase==SitePhase.Disabled && RidgeActions.FarCooling(cold.View(seat))==0,
                    "Broken rim retained cooling");
                cold.StageFarDeparture(gun);
                Order(cold,seat,Maneuver.Train,hq.Id,(int)Hull.Thimble);
                Until(cold,cfg.Duration(Hull.Thimble)+10,()=>Actor(cold,hq.Id).Queued==0,"Paid Thimble in cold workshop");
                int hauler=Own(cold,seat,Hull.Thimble).Id;
                int node=HomeNode(cold.View(seat).HomePad);
                var mine=cold.View(seat);
                int raw=mine.Remaining[node];
                // A nearby seam can require a long drive around the deployed
                // kiln. Measure each issued route and allow turns and loading.
                int Travel((int X,int Y) goal) => OrderedTravelTicks(cold,seat,hauler,goal)+
                    (cold.OrderedNorth(hauler).Length+1)*2*Duel.Rate;
                Require(RidgeActions.HarvestQuote(new RidgeHarvestFacts(mine,node),Actor(cold,hauler),node,
                    out var pickup)=="","No working face for the paid Thimble");
                Order(cold,seat,Maneuver.Gather,hauler,node);
                Until(cold,Travel((pickup.X,pickup.Y))+cfg.GatherTicks,
                    ()=>cold.HarvestSample(hauler).Cargo>=cfg.Load(false),"No ore for the disabled kiln");
                Require(cold.View(seat).Remaining[node]==raw-cfg.Load(false) &&
                    !cold.Apply(seat,Action(hauler,FieldOp.Recover)),"Restart used undebited or remote ore");
                Order(cold,seat,Maneuver.March,hauler,door.X,door.Y);
                Until(cold,Travel(door),()=>Actor(cold,hauler).State==Work.Idle &&
                    At(Actor(cold,hauler),door),"No physical path back to the disabled kiln");
                Require(!cold.Apply(seat,Action(hauler,FieldOp.Survey)) && !cold.Apply(seat,Action(hauler,FieldOp.Unload)),
                    "Loaded Thimble surveyed or refined at the broken drum");
                Do(cold,hauler,FieldOp.Recover);
                Advance(cold,cfg.WorksSeat-1);
                Do(cold,hauler,FieldOp.StandDown);
                Require(Packet(cold,seat,hauler).Cargo==cfg.Load(false) && !cold.View(seat).HomeWorks.Online,
                    "Interrupted restart spent the load");
                Do(cold,hauler,FieldOp.Recover);
                int denial=cold.StageFar(rival,Hull.Worker,(door.X+3000,door.Y));
                Advance(cold,cfg.WorksSeat);
                Require(Actor(cold,hauler).Cargo==cfg.Load(false) && !cold.View(seat).HomeWorks.Online,
                    "Contested restart spent the load");
                cold.StageFarDeparture(denial);
                Do(cold,hauler,FieldOp.Recover);
                Advance(cold,cfg.WorksSeat);
                var rebuilt=cold.View(seat);
                int recoveredCargo=Actor(cold,hauler).Cargo;
                Require(rebuilt.HomeWorks.Online && rebuilt.HomeWorks.Committed && rebuilt.HomeWorks.Point(board,seat)==ring &&
                    rebuilt.HomeWorks.Rack==active.Rack && rebuilt.HomeWorks.Health==active.Max &&
                    rebuilt.Stock==cfg.StartAlloy-cfg.Price(Hull.Thimble) &&
                    rebuilt.Delivered==0 && Actor(cold,hauler).Cargo==0 && Actor(cold,hauler).Standby==Standby.Ready &&
                    !cold.Apply(seat,Action(hauler,FieldOp.Recover)),
                    "Restart changed ore, site or reserve provenance");

                var field=cold.View(seat).Layout;
                var landing=(from id in Enumerable.Range(0,field.SpanCount)
                             from end in new[]{0,1}
                             let point=field.Approach(id,end)
                             where cold.OpenForStage(hauler,point.X,point.Y) &&
                                 cold.OpenProjectStand(Hull.Worker,point.X+3000,point.Y) &&
                                 field.FireLine(point.X,point.Y,point.X+3000,point.Y) &&
                                 Battlefield.Length(point.X-door.X,point.Y-door.Y)>cfg.ScanRadius
                             orderby Battlefield.Length(point.X-door.X,point.Y-door.Y)
                             select (point,other:field.Approach(id,1-end))).First();
                var marker=landing.point;
                bool coversFar=Battlefield.Length(marker.X-landing.other.X,marker.Y-landing.other.Y)<=cfg.ScanRadius;
                cold.StageReach(hauler,marker);
                Do(cold,hauler,FieldOp.Survey);
                int claim=cold.StageFar(rival,Hull.Worker,(marker.X+3000,marker.Y));
                Advance(cold,Actor(cold,hauler).Detail.Total);
                Require(!RidgeActions.Surveyed(cold.View(seat),marker.X,marker.Y),"Contested survey took effect");
                cold.StageFarDeparture(claim);
                Do(cold,hauler,FieldOp.Survey);
                Advance(cold,Actor(cold,hauler).Detail.Total);
                var signed=Packet(cold,seat,hauler);
                int watcher=cold.StageFar(rival,Hull.Worker,(marker.X+3000,marker.Y));
                var observed=Packet(cold,rival,hauler);
                Require((signed.Detail.SurveyX,signed.Detail.SurveyY)==marker &&
                    observed.Detail.SurveyX==0 && observed.Detail.SurveyY==0,"Survey marker leaked or failed to travel");
                cold.StageFarDeparture(watcher);
                cold.StageReach(hauler,door);
                Require(RidgeActions.Surveyed(cold.View(seat),marker.X,marker.Y) &&
                    RidgeActions.Surveyed(cold.View(seat),landing.other.X,landing.other.Y)==coversFar &&
                    RidgeActions.Surveyed(cold.View(seat),marker.X,marker.Y+cfg.ScanRadius) &&
                    !RidgeActions.Surveyed(cold.View(seat),door.X,door.Y) &&
                    !RidgeActions.Surveyed(cold.View(seat),marker.X,marker.Y+cfg.ScanRadius+1),
                    "The marker followed its carrier or certified distant ground");
                int probe=board.Scale.Radius(Hull.Thimble);
                var slope=OpenStrip(cold.View(seat).Layout,probe,probe,anchor:door,accept:(x,y)=>
                    cold.OpenForStage(hauler,x,y) && board.Grade(x-probe,y)!=board.Grade(x+probe,y));
                cold.StageReach(hauler,slope);
                Do(cold,hauler,FieldOp.Survey);
                int veteranTicks=Actor(cold,hauler).Detail.Total;
                Require(Actor(cold,hauler).Veteran>0 && veteranTicks==cfg.RepairTicks,
                    "Qualified operator did not survey a slope in one pass");
                cold.StageFarDeparture(hauler);
                Require(!RidgeActions.Surveyed(cold.View(seat),marker.X,marker.Y),"A dead surveyor still certified land");
                int novice=cold.StageFar(seat,Hull.Thimble,slope);
                Do(cold,novice,FieldOp.Survey);
                Require(Actor(cold,novice).Veteran==0 && Actor(cold,novice).Detail.Total==2*cfg.RepairTicks,
                    "A replacement inherited the lost surveyor's qualification");

                coldGameplay.Dispose();
                Scenario.ObserveOutcome(coldCase, new {
                    rebuilt.HomeWorks.Online, rebuilt.HomeWorks.Committed, rebuilt.Delivered,
                    Cargo = recoveredCargo,
                    VeteranTicks = veteranTicks, NoviceTicks = Actor(cold,novice).Detail.Total,
                    PeerX = observed.Detail.SurveyX, PeerY = observed.Detail.SurveyY
                }, FarShoreServicesCase);

                var heat=Start();
                string heatCase=$"HeatAndDuty/seat-{seat}";
                var firstHeat=Scenario.TimedGameplay(heat,heatCase+"/production");
                Anchor(heat);
                // Use a real, clear service block. A radiator can cool
                // remotely, a deployed comb must touch the working kiln.
                var (x,y)=KilnGround(heat.View(seat));
                int Workshop(Duel game,int sign) => game.CivicFixture(seat,Hull.Workshop,x+sign*12500,y);
                int Yard(Duel game) => game.CivicFixture(seat,Hull.Radiator,x+10000,y+21000);
                int Lab(Duel game) => game.CivicFixture(seat,Hull.Depot,x-10000,y+21000);
                int first=Workshop(heat,-1);
                int second=Workshop(heat,1);
                Require(!heat.Apply(seat,new Directive(Maneuver.Train,first,(int)Hull.Eccentric)),
                    "An Eccentric skipped its radiator yard");
                Order(heat,seat,Maneuver.Train,first,(int)Hull.Sifter);
                Order(heat,seat,Maneuver.Train,second,(int)Hull.Sifter);
                int duration=Actor(heat,first).QueueTicks;
                heat.Step();
                Require(Actor(heat,first).QueueTicks==duration-1 && Actor(heat,second).QueueTicks==duration &&
                    Actor(heat,first).Detail.Charge==1 && Actor(heat,second).Detail.Charge==0,
                    "The folding radiator ran two simultaneous hot batches");
                int yard=Yard(heat);
                heat.Step();
                Require(Actor(heat,first).QueueTicks==duration-2 && Actor(heat,second).QueueTicks==duration-1 &&
                    RidgeActions.FarCooling(heat.View(seat))==2 && RidgeDesigns.Need(heat.View(seat),Hull.Eccentric)=="",
                    "Working yard did not release a second batch and the assault specialist");
                Advance(heat,cfg.KilnDuty-2);
                var threshold=Packet(heat,seat,first);
                Require(threshold.Detail.Returning && threshold.Detail.Charge==cfg.KilnDuty &&
                    !Actor(heat,second).Detail.Returning,"Heat threshold not per running job");
                heat.Step();
                Require(Actor(heat,first).QueueTicks==duration-cfg.KilnDuty && Actor(heat,second).Detail.Returning,
                    "Hot production bypassed its cooling interval");
                int lab=Lab(heat);
                Order(heat,seat,Maneuver.Research,lab,2);
                Advance(heat,cfg.ProjectTicks(2));
                int heavyDuty=RidgeActions.FarDuty(heat.View(seat));
                Require(heavyDuty>cfg.KilnDuty &&
                    !heat.Apply(seat,new Directive(Maneuver.Research,lab,1)),"Footings lost their fixed duty choice");
                heat.StageFarDeparture(lab);
                Until(heat,2*cfg.KilnDuty,()=>Actor(heat,first).Detail.Charge>cfg.KilnDuty,
                    "Production did not sustain the longer duty after depot loss");
                firstHeat.Dispose();
                var light=Start();
                int frameLab=Lab(light);
                using (Scenario.TimedGameplay(light,heatCase+"/alternate-doctrine"))
                {
                    Order(light,seat,Maneuver.Research,frameLab,1);
                    Advance(light,cfg.ProjectTicks(1));
                    Require(light.View(seat).Doctrine==1 && RidgeActions.FarDuty(light.View(seat))==cfg.KilnDuty,
                        "Light frames improved fixed duty");
                }
                var resumedHeat=Scenario.TimedGameplay(heat,heatCase+"/refit");
                var yardSite=new RidgeSite(Actor(heat,yard));
                var service=yardSite.ExitAt(0,board.Scale.Service(Hull.Parasol));
                int parasol=heat.CivicFixture(seat,Hull.Parasol,service.X,service.Y);
                Do(heat,parasol,FieldOp.Cooling,yard);
                Require(!heat.Apply(seat,Action(parasol,FieldOp.Deploy)),"Deployed mid-refit");
                Do(heat,parasol,FieldOp.StandDown);
                Require(!Actor(heat,parasol).Detail.Fitted,"Interrupted refit changed kit");
                Do(heat,parasol,FieldOp.Cooling,yard);
                Advance(heat,cfg.RepairTicks);
                Require(Actor(heat,parasol).Detail.Fitted,"Fitted cooling comb missing");
                Do(heat,parasol,FieldOp.Deploy);
                Advance(heat,cfg.RepairTicks);
                Require(RidgeActions.FarCooling(heat.View(seat))==2,"Remote cooling reached the kiln");
                Do(heat,parasol,FieldOp.Pack);
                var heating=heat.View(seat);
                var kiln=heating.HomeWorks.Footprint(seat,Side.FarShore);
                // The yard may be in a different district. Walk one stand
                // from the kiln to isolate packing from cross-country travel.
                int offset=board.Scale.Service(Hull.Parasol);
                var (local,away)=Enumerable.Range(0,RidgeSite.ExitCount)
                    .Select(i=>(Here:kiln.ExitAt(i,offset),Next:kiln.ExitAt(i,offset+RidgeSite.StandPitch)))
                    .First(p=>heat.OpenForStage(parasol,p.Here.X,p.Here.Y) &&
                        heat.OpenForStage(parasol,p.Next.X,p.Next.Y) &&
                        RidgeConvoy.Clear(heating.Layout,Hull.Parasol,p.Here.X,p.Here.Y,p.Next.X,p.Next.Y) &&
                        RidgeActions.AtFarShop(heating.Layout,seat,heating.HomeWorks,p.Here.X,p.Here.Y,cfg.CanopyRadius));
                heat.StageReach(parasol,local);
                Do(heat,parasol,FieldOp.Deploy);
                Advance(heat,cfg.RepairTicks);
                Require(RidgeActions.FarCooling(heat.View(seat))==3 &&
                    !heat.Apply(seat,Action(parasol,FieldOp.Cover,yard)),"Deployed comb refitted or gave no local cooling");
                heat.StageFarDeparture(yard);
                Require(RidgeActions.FarCooling(heat.View(seat))==2,"Destroyed yard retained cooling");
                March(heat,seat,parasol,away);
                Require(Actor(heat,parasol).State==Work.Move && !Actor(heat,parasol).Detail.Deployed &&
                    RidgeActions.FarCooling(heat.View(seat))==1,"March left the cooling comb deployed");

                resumedHeat.Dispose();
                Scenario.ObserveOutcome(heatCase, new {
                    LightDoctrine = light.View(seat).Doctrine, LightDuty = RidgeActions.FarDuty(light.View(seat)),
                    HeavyDuty = heavyDuty, BaseDuty = cfg.KilnDuty,
                    Cooling = RidgeActions.FarCooling(heat.View(seat)),
                    Deployed = Actor(heat,parasol).Detail.Deployed
                }, FarShoreServicesCase);

                Require(cfg.TrySet(GridField("baseCompute"),1,out var shortGrid),"Grid fixture");
                var limited=Start(shortGrid);
                string computeCase=$"ComputeLimited/seat-{seat}";
                var computeGameplay=Scenario.TimedGameplay(limited,computeCase);
                Anchor(limited);
                int running=Workshop(limited,-1);
                int held=Workshop(limited,1);
                Yard(limited);
                Order(limited,seat,Maneuver.Train,running,(int)Hull.Sifter);
                Order(limited,seat,Maneuver.Train,held,(int)Hull.Sifter);
                limited.Step();
                var budget=limited.View(seat);
                Require(RidgeActions.FarCooling(budget)==2 && budget.ComputeDemand==2*cfg.TrainCompute &&
                    Actor(limited,running).Detail.Charge==1 && Actor(limited,held).GridHeld!=0 &&
                    Actor(limited,held).Detail.Charge==0 && Actor(limited,held).QueueTicks==duration,
                    "A cooling slot bypassed compute allocation or a suspended producer accumulated heat");
                Order(limited,seat,Maneuver.CancelJob,running,Actor(limited,running).Jobs.Single().Id);
                limited.Step();
                Require(Actor(limited,running).Detail.Charge==0 && Actor(limited,held).Detail.Charge==1,
                    "An empty queue consumed a cooling or grid slot");

                computeGameplay.Dispose();
                Scenario.ObserveOutcome(computeCase, new {
                    budget.ComputeDemand, cfg.TrainCompute, Running = Actor(limited,running).Detail.Charge,
                    Released = Actor(limited,held).Detail.Charge
                }, FarShoreServicesCase);

                var aid=Start();
                int shop=aid.CivicFixture(seat,Hull.Workshop,x,y);
                var serviceLot=new RidgeSite(Actor(aid,shop));
                int patient=aid.StageFar(seat,Hull.Thimble,serviceLot.ExitAt(0,board.Scale.Service(Hull.Thimble)),5);
                int intact=aid.StageFar(seat,Hull.Worker,serviceLot.ExitAt(3,board.Scale.Service(Hull.Worker)));
                string aidCase=$"WorkshopAid/seat-{seat}";
                var aidGameplay=Scenario.TimedGameplay(aid,aidCase);
                Require(!aid.Apply(seat,Action(shop,FieldOp.Service,intact)),"Repair accepted intact target");
                Do(aid,shop,FieldOp.Service,patient);
                Advance(aid,cfg.RepairTicks-1);
                Do(aid,shop,FieldOp.StandDown);
                Require(aid.View(seat).Stock==cfg.StartAlloy,"Stand-down charged for an unfinished patch");
                Do(aid,shop,FieldOp.Service,patient);
                Advance(aid,cfg.RepairTicks);
                Require(Actor(aid,patient).Health==Actor(aid,patient).Maximum && aid.View(seat).Stock==cfg.StartAlloy-cfg.RepairCost &&
                    aid.View(seat).Events.Any(e=>e.Source==shop && e.Target==patient && e.Repaired==5),
                    "Workshop failed to restore the exact paid damage");

                aidGameplay.Dispose();
                Scenario.ObserveOutcome(aidCase, new {
                    Health = Actor(aid,patient).Health, Maximum = Actor(aid,patient).Maximum,
                    Paid = cfg.StartAlloy-aid.View(seat).Stock, Quoted = cfg.RepairCost,
                    Repaired = aid.View(seat).Events.First(e=>e.Source==shop && e.Target==patient && e.Repaired==5).Repaired
                }, FarShoreServicesCase);

                int Incoming(bool deploy,bool moving,Hull kind=Hull.Worker,bool hold=false)
                {
                    var screen=Start();
                    var p=(X:x,Y:y);
                    int fan=screen.StageFar(seat,Hull.Parasol,(p.X,p.Y-4000));
                    int crew=screen.StageFar(seat,kind,p);
                    if(deploy) Do(screen,fan,FieldOp.Deploy);
                    if(hold) Order(screen,seat,Maneuver.Operate,crew,(int)FieldOp.Deploy);
                    Advance(screen,cfg.RepairTicks);
                    int firer=screen.StageFar(rival,Hull.Heavy,(p.X,p.Y+7000));
                    Order(screen,rival,Maneuver.Attack,firer,crew);
                    if(moving) Order(screen,seat,Maneuver.March,crew,p.X+4500,p.Y);
                    screen.Step();
                    var view=screen.View(seat);
                    var hit=RidgeTactics.Incoming(view,view.Units.Single(c=>c.Id==crew));
                    Require(hit.Source==firer && hit.Covered==(!moving && (deploy || hold)),
                        "Cover report disagrees with deployed positions");
                    int damage=view.Events.Single(e=>e.Source==firer && e.Target==crew).Damage;
                    string posture=hold ? (deploy ? "stacked" : "planted") :
                        moving ? "moving" : deploy ? "deployed" : "exposed";
                    Scenario.ObserveOutcome($"Incoming/seat-{seat}/{kind}/{posture}", new {
                        hit.Source, Firer = firer, hit.Covered, Damage = damage, cfg.CoverGuard
                    }, FarShoreServicesCase);
                    return damage;
                }
                int exposed=Incoming(false,false);
                Require(Incoming(true,false)==Math.Max(1,(exposed*(100-cfg.CoverGuard)+50)/100) &&
                    Incoming(true,true)==exposed,"Parasol failed to protect only a stationary crew");
                foreach(var kind in new[]{Hull.Patrol,Hull.Heavy})
                {
                    int planted=Incoming(false,false,kind,true);
                    Require(planted<Incoming(false,false,kind) && planted==Incoming(true,false,kind,true),
                        "Deployed posture did not guard or stacked with the canopy");
                }

                var pass=Start();
                var origin=(X:x,Y:y);
                int rim=pass.StageFar(seat,Hull.Eccentric,origin,5);
                int a=pass.StageFar(rival,Hull.Worker,(origin.X,origin.Y+6000));
                int b=pass.StageFar(rival,Hull.Worker,(origin.X+2300,origin.Y+6000));
                string sweepCase=$"SweepPass/seat-{seat}";
                using var sweepGameplay=Scenario.TimedGameplay(pass,sweepCase);
                Require(!pass.Apply(seat,Action(rim,FieldOp.Sweep,rim)) && !pass.Apply(seat,Action(rim,FieldOp.Sweep,
                    Own(pass,rival,Hull.Base).Id)),"Sweep accepted a hidden or friendly target");
                Do(pass,rim,FieldOp.Sweep,a);
                Advance(pass,Actor(pass,rim).Period+1);
                var shots=pass.View(seat).Events.Where(e=>e.Source==rim).ToArray();
                Require(shots.Length>=2 && shots[0].Target==a && shots[1].Target==b && Actor(pass,rim).X!=origin.X,
                    "Moving sweep did not reach successive legal targets");
                var own=Packet(pass,seat,rim).Detail;
                var enemy=Packet(pass,rival,rim).Detail;
                Require(own.Partner==b && own.Target==a && own.Left>0 && enemy.Mode==FieldOp.Sweep &&
                    enemy.Partner==0 && enemy.Target==0 && enemy.OriginX==0 && enemy.OriginY==0 && enemy.Left==0,
                    "Sweep exposed the next private order or dropped owner state");
                Order(pass,seat,Maneuver.Stop,rim);
                int heatLeft=Actor(pass,rim).Detail.Charge;
                Require(heatLeft>1 && Packet(pass,rival,rim).Detail.Charge==1 &&
                    !pass.Apply(seat,Action(rim,FieldOp.Sweep,a)),"Stopping erased heat or revealed the exact interval");
                var parked=Actor(pass,rim);
                int repairShop=pass.StageFar(seat,Hull.Workshop,(parked.X,parked.Y-7650));
                Do(pass,repairShop,FieldOp.Service,rim);
                Advance(pass,cfg.RepairTicks);
                Require(Actor(pass,rim).Health==Actor(pass,rim).Maximum && Actor(pass,rim).Detail.Charge==heatLeft,
                    "Workshop repair discharged crawler heat");
                Order(pass,seat,Maneuver.March,rim,parked.X+1500,parked.Y);
                Advance(pass,3);
                Require(Actor(pass,rim).Detail.Charge==heatLeft && Actor(pass,rim).X!=parked.X,"Travel cooled an attacking rim");
                Order(pass,seat,Maneuver.Stop,rim);
                Advance(pass,heatLeft-1);
                Require(Actor(pass,rim).Detail.Charge==1 && !pass.Apply(seat,Action(rim,FieldOp.Sweep,a)),
                    "A partial interval restored the attack");
                pass.Step();
                Do(pass,rim,FieldOp.Sweep,a);
                Advance(pass,Actor(pass,rim).Detail.Total);
                Require(Actor(pass,rim).Detail.Mode==FieldOp.None && Actor(pass,rim).Detail.Charge>0,
                    "Completed attack did not stop to cool");
                Scenario.ObserveOutcome(sweepCase, new {
                    First = shots[0].Target, Second = shots[1].Target, ExpectedFirst = a, ExpectedSecond = b,
                    EnemyTarget = enemy.Target, EnemyPartner = enemy.Partner, Heat = Actor(pass,rim).Detail.Charge,
                    Mode = Actor(pass,rim).Detail.Mode.ToString()
                }, FarShoreServicesCase);
                Console.WriteLine($"PASS Far Shore seat {seat} staged opposition, reserve, public ore haul and restart, " +
                    "survey qualification, grid, heat, doctrines, refit, service, deployed cover, sweep and seat packets");
            }
        }
    }
}
