#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;

namespace Crossing
{
    public static partial class Battlefield
    {
        // Expose the production terrain diagnostic for this fixed hull.
        // A false result does not show a route exists, and the march control
        // checks actual order handling and movement separately.
        internal static bool ClosedPatrolPocket(RidgeMap field,(int X,int Y) from,(int X,int Y) to)=>
            TerrainPocket(field,from.X,from.Y,to.X,to.Y,field.Scale.Wall(Hull.Patrol));
    }

    public sealed partial class Duel
    {
        // Keep the commercial and fleet branches on the same private data
        // and issue path as a normal decision. Leave general strategy to the
        // separate autonomous match. The test pays for the requested ferry.
        internal static void PlanHarbour(DuelView v,bool build,Func<int,Directive,bool> issue)=>
            RidgeOpponent.PlanHarbour(v,build,issue);

        private sealed partial class RidgeOpponent
        {
            internal static void PlanHarbour(DuelView v,bool build,Func<int,Directive,bool> issue)
            {
                using var plan=new Decision(v,issue);
                if(build) BeachWork(plan,v.Layout.Coast,plan.Workers,false,true,plan.Issue,out _);
                else new RidgeOpponent().FleetOrders(plan,v.Layout.Coast,plan.Army,plan.Issue);
            }
        }
    }

    public static partial class DuelChecks
    {
        // A surviving span may only serve a tributary. Stage one gun on a
        // verified stand, then follow a real paid crossing to the lost road.
        // Recheck this draw when the watershed or hull envelopes change.
        internal static void FerryRecovery(RidgeMap board,int seat)
        {
            var cfg=RiverSettings();
            var game=Scenario.Open(Arena.Ridge,Side.FarShore,Side.Custodians,cfg,false,board);
            Scenario.Order(game,0,Ready);
            Scenario.Order(game,1,Ready);
            game.Step();
            DuelView Report()=>game.View(seat);
            var before=Report();
            int rival=1-seat;
            var map=before.Layout;
            var patrols=before.Units.Where(c=>c.Seat==seat && c.Kind==Hull.Patrol).ToArray();
            // The occupied approach chooses the end. A second public deck
            // must survive, but must not restore this particular trip.
            (int Span,int End,int X,int Y) Loss()
            {
                for(int i=0;i<map.SpanCount;i++)
                {
                    if(!map.PublicSpan(i) || !map.Open(i) || game.View(rival).Passages[i].Seen) continue;
                    var denied=map.WithPassages(map.OpenMask.Without(i));
                    if(!denied.OpenMask.Overlaps(map.PublicMask)) continue;
                    for(int end=0;end<2;end++)
                    {
                        var a=map.Approach(i,end);
                        var b=map.Approach(i,1-end);
                        int x=map.SpanX(i)+Math.Sign(a.X-map.SpanX(i))*(map.GapHalf(i)+map.Scale.Wall(Hull.Heavy));
                        int y=(int)Math.Round(map.SpanYAt(i,x));
                        if(!game.OpenProjectStand(Hull.Heavy,x,y) ||
                            Duel.FieldRoute(a.X,a.Y,b.X,b.Y,map,Hull.Patrol)==null ||
                            Duel.FieldRoute(a.X,a.Y,b.X,b.Y,denied,Hull.Patrol)!=null) continue;
                        if(patrols.Any(c=>Duel.FieldRoute(c.X,c.Y,a.X,a.Y,denied,Hull.Patrol)!=null &&
                            Duel.FieldRoute(c.X,c.Y,b.X,b.Y,map,Hull.Patrol)!=null &&
                            Duel.FieldRoute(c.X,c.Y,b.X,b.Y,denied,Hull.Patrol)==null)) return (i,end,x,y);
                    }
                }
                throw new InvalidOperationException($"{map.Code} pad {before.HomePad} has no private, consequential span loss");
            }
            var (span,approach,standX,standY)=Loss();
            var home=map.Approach(span,approach);
            var road=map.Approach(span,1-approach);
            bool Reaches(RidgeMap field,(int X,int Y) start)=>
                Duel.FieldRoute(start.X,start.Y,road.X,road.Y,field,Hull.Patrol)!=null;
            int gun=TerrainStand(game,map,seat,Hull.Heavy,standX,standY);
            Require(cfg.Fog && Reaches(map,home) && !game.View(rival).Passages[span].Seen &&
                !game.Apply(rival,new Directive(Maneuver.Breach,gun,span)),"Expected an opening road and a private gun");
            Order(game,seat,Maneuver.Breach,gun,span);
            int rounds=(cfg.SpanHP+cfg.Damage(Hull.Heavy)-1)/cfg.Damage(Hull.Heavy);
            Until(game,rounds*cfg.Period(Hull.Heavy),()=>Report().Passages[span].Warning>0,"No bridge warning");
            Until(game,cfg.CollapseTicks,()=>!Report().Passages[span].Open,"Main deck stayed open");
            var cut=Report();
            var blind=game.View(rival);
            Require(cut.Passages[span].Seen && !cut.Layout.Open(span) &&
                cut.Layout.OpenMask==map.OpenMask.Without(span) && cut.Layout.OpenMask.Overlaps(map.PublicMask) &&
                !Reaches(cut.Layout,home) && blind.Layout.Open(span) && blind.Passages[span].Open &&
                !blind.Passages[span].Seen && blind.Passages[span].Warning==0,"Wrong road or private closure report");

            Directive Pick(Maneuver need)
            {
                Directive? sent=null;
                Duel.PlanHarbour(Report(),need==Maneuver.PlaceDock,(owner,order)=>
                {
                    Require(owner==seat,"Crossed seats during recovery");
                    if(!game.Apply(owner,order)) return false;
                    Require(sent==null && order.Action==need,$"Expected one {need}, got {order.Action}");
                    sent=order;
                    return true;
                });
                return sent??throw Scenario.Timeout(game,$"No {need} on {board.Code} for seat {seat}");
            }
            int Travel(int id)
            {
                var actor=Actor(game,seat,id);
                return OrderedTravelTicks(game,seat,id,(actor.TargetX,actor.TargetY))+
                    game.OrderedNorth(id).Length+Duel.Rate;
            }

            Order(game,seat,Maneuver.Found,0,(int)WorksAction.Commission);
            Advance(game,cfg.WorksSeat);
            var build=Pick(Maneuver.PlaceDock);
            Require(cut.Layout.Coast.TryDock(build.X,build.Y,out var p,heading:build.Heading) &&
                RidgeFleet.CanLaunch(cut.Layout,p,seat) && !Actor(game,seat,build.Unit).RouteHeld,
                "Dock missing a real approach or launch");
            Until(game,Travel(build.Unit)+cfg.Duration(Hull.Dock),()=>Actor(game,seat,build.Unit).FoundationId>0,
                "Builder missed the dock");
            int pier=Actor(game,seat,build.Unit).FoundationId;
            Advance(game,Actor(game,seat,pier).BuildTicks);
            int stock=cfg.StartAlloy-cfg.Price(Hull.Dock);
            Require(Actor(game,seat,pier).Kind==Hull.Dock && Actor(game,seat,pier).BuildTicks==0 &&
                Report().Stock==stock,"Unpaid or incomplete dock");
            Order(game,seat,Maneuver.Train,pier,(int)Hull.Ferry);
            Advance(game,cfg.Duration(Hull.Ferry)+cfg.DeployTicks);
            var ship=Own(game,seat,Hull.Ferry);
            Require(At(ship,p.Berth) && Report().Stock==stock-cfg.Price(Hull.Ferry),"Wrong berth or fare");
            Until(game,Travel(ship.Id),()=>Actor(game,seat,ship.Id).State==Work.Idle,"Ferry stayed in the slip");

            var fetch=Pick(Maneuver.Land);
            Require(RidgeFleet.TryLanding(Report().Layout,fetch.X,fetch.Y,out var pickup) && fetch.Unit==ship.Id &&
                patrols.Any(c=>Duel.FieldRoute(c.X,c.Y,pickup.Landing.X,pickup.Landing.Y,
                    Report().Layout,Hull.Patrol)!=null),"Wrong pickup");
            Until(game,Travel(ship.Id),()=>At(Actor(game,seat,ship.Id),pickup.LandingBerth),"Missed pickup");
            var order=Pick(Maneuver.Shelter);
            var guard=Actor(game,seat,order.Unit);
            var start=(guard.X,guard.Y);
            Require(guard.Kind==Hull.Patrol && guard.Crew.Lineage>0 && guard.BoardingId==ship.Id &&
                Reaches(map,start) && !Reaches(cut.Layout,start),"Rider did not lose the ground route");
            int ramp=RidgeGangway.OpenTicks+Duel.Rate+
                (int)Math.Ceiling((double)RidgeGangway.Length(before.Own,0,map.Scale)*Duel.Rate/guard.Speed);
            // Allow one decision for local traffic in the occupied home.
            Until(game,Travel(guard.Id)+ramp+cfg.ThinkTicks,
                ()=>new Duel.ScenarioPoll(game,seat).Actor(guard.Id)==null,"Crew missed the ramp");
            Until(game,ramp,()=>Report().Residents.Any(c=>c.Id==guard.Id && c.Host==ship.Id && c.Ramp==0),
                "Crew failed to board");
            var manifest=ShelterPacket(game,seat);
            var watched=ShelterPacket(game,rival);
            Require(manifest.Residents.Any(c=>c.Id==guard.Id && c.Host==ship.Id && c.Crew.Lineage==guard.Crew.Lineage) &&
                manifest.Units.All(c=>c.Id!=guard.Id) && watched.Residents.All(c=>c.Id!=guard.Id) &&
                watched.Units.All(c=>c.Id!=guard.Id) && !game.Apply(rival,new Directive(Maneuver.Evacuate,ship.Id)),
                "Private crew leaked or changed authority");

            var voyage=Pick(Maneuver.Land);
            Require(RidgeFleet.TryLanding(Report().Layout,voyage.X,voyage.Y,out var beach) && voyage.Unit==ship.Id &&
                beach.Landing!=pickup.Landing && Reaches(Report().Layout,beach.Landing),"Ship chose a stranded shelf");
            var prior=Actor(game,seat,ship.Id);
            int left=Travel(ship.Id);
            while(left-->0 && !At(prior,beach.LandingBerth))
            {
                game.Step();
                var now=Actor(game,seat,ship.Id);
                long dx=now.X-prior.X,dy=now.Y-prior.Y;
                Require(Math.Sqrt(dx*dx+dy*dy)<=prior.Speed/(double)Duel.Rate+2 &&
                    map.Coast.Clear(prior.X,prior.Y,now.X,now.Y),"Ferry jumped or crossed dry land");
                prior=now;
            }
            Require(At(prior,beach.LandingBerth),"Ferry missed the opposite berth");
            Until(game,ramp,()=>Report().Units.Any(c=>c.Id==guard.Id),"Passenger did not leave the ship");
            var landed=Actor(game,seat,guard.Id);
            Require(At(landed,beach.Landing) && landed.Crew.Lineage==guard.Crew.Lineage &&
                Report().Residents.All(c=>c.Id!=guard.Id),"Wrong crew or dry handoff");
            Until(game,Travel(guard.Id),()=>Actor(game,seat,guard.Id).State==Work.Idle,"Ramp remained blocked");
            var inland=Pick(Maneuver.March);
            Require(inland.Unit==guard.Id && (inland.X,inland.Y)==road,"Patrol missed the lost bridgehead");
            Until(game,Travel(guard.Id),()=>At(Actor(game,seat,guard.Id),road),"No recovery inland");
            Console.WriteLine($"PASS {board.Code} seat {seat} cut, ferry {ship.Id}, crew {guard.Id}, road {road} t={game.Tick}");
        }

        // This scenario needs two mainland ports. Neither a permitted
        // foundation nor a dry lip alone proves a route for a home crew.
        // Check one real approach per role before spending a full match.
        // Revisit these probes when worker or patrol clearance changes.
        private static Contact OwnCrew(DuelView v,Hull kind)=>v.Units.First(c=>c.Seat==v.Seat && c.Kind==kind);

        // Found needs a real worker route to a dock work face and a real Patrol
        // route to a legal boarding lip on the same view. Nearness and ground
        // separation only order the candidates. Every physically eligible target
        // is queried before Unreachable; any Incomplete search stays Incomplete.
        private static (Battlefield.RouteResolution Result,(int X,int Y)? Face,(int X,int Y)? Lip)
            ExpeditionAccess(DuelView v,Contact hand,Contact guard)
        {
            var map=v.Layout;
            static long Near((int X,int Y) a,(int X,int Y) b)=>(long)(a.X-b.X)*(a.X-b.X)+(long)(a.Y-b.Y)*(a.Y-b.Y);
            Battlefield.RouteResolution Scan(Contact crew,(int X,int Y) near,IEnumerable<(int X,int Y)> targets,
                out (int X,int Y)? hit)
            {
                hit=null;
                var result=Battlefield.RouteResolution.Unreachable;
                foreach(var q in targets.Distinct()
                    .OrderBy(t=>map.Coast.Disconnected(crew.X,crew.Y,t.X,t.Y)).ThenBy(t=>Near(t,near)))
                {
                    if(!RidgeConvoy.Fits(map,crew.Kind,q.X,q.Y)) continue;
                    var found=RidgeConvoy.PlanLeg(null,map,crew.Kind,crew.X,crew.Y,q.X,q.Y).Resolution;
                    if(found==Battlefield.RouteResolution.Found)
                    {
                        hit=q;
                        return found;
                    }
                    if(found==Battlefield.RouteResolution.Incomplete) result=found;
                }
                return result;
            }
            var work=Scan(hand,(hand.X,hand.Y),DockCandidates(v,hand).SelectMany(p=>
                RidgeSiting.WorkFaces(map,RidgeSiting.Site(map,0,v.Seat,Hull.Dock,p.X,p.Y,p.Heading))),out var face);
            if(face is not { } start) return (work,null,null);
            var boarding=Scan(guard,start,map.Coast.Beaches(guard.X,guard.Y,false)
                .Where(p=>RidgeFleet.TryLanding(map,p.X,p.Y,out _)).Select(p=>p.Landing),out var lip);
            return (boarding,face,lip);
        }

        internal static IEnumerable<Checks.Family> CoastExpeditionFamilies()
        {
            yield return Checks.Family.Probe(()=>RequireFerryRecovery(0), "FerryRecovery.0");
            yield return Checks.Family.Probe(()=>RequireFerryRecovery(1), "FerryRecovery.1");
            yield return Checks.Family.Probe(DetachedRamp);
            yield return Checks.Family.Probe(AutonomousExpedition);
        }

        public static void CoastExpedition() => global::Checks.RunFamilies("COAST_EXPEDITION");

        private static void RequireFerryRecovery(int seat)
        {
            var choke=RidgeMap.Generate(119,true,RidgeConfig.Standard.CoverCount);
            FerryRecovery(choke,seat);
        }

        internal const string RampRecipe = "coast-ramp-access";
        internal sealed record RampOpening(int Seed,int Draw);
        internal static readonly RampOpening RampControl=new(0,22);

        internal static bool AtRampOpening(Duel game,RampOpening inputs)=>
            inputs==RampControl && game.Tick==1 && game.Participants.Paired &&
            game.StartDraw==inputs.Draw && !game.Solo && !game.StagedSource &&
            game.Participants[0].Faction==Side.FarShore && game.Participants[1].Faction==Side.Custodians &&
            game.AllActiveSeatsReady && game.Config.Equals(RidgeConfig.Standard) &&
            game.CheckpointSurvey.SameSurvey(RidgeMap.Generate(inputs.Seed,false,game.Config.CoverCount));

        // A public seed alone cannot restore occupied approaches. Keep the
        // exact two opening commits and recheck all three routes live.
        private static void DetachedRamp()
        {
            var (control,inputs)=Scenario.Situation.Load<RampOpening>(RampRecipe);
            int seed=inputs.Seed;
            var inland=control.CheckpointSurvey;
            bool rejected=false;
            var unproved=new List<string>();
            for(int seat=0;seat<control.SeatCount && !rejected;seat++)
            {
                var view=control.View(seat);
                var hand=OwnCrew(view,Hull.Worker);
                var patrol=OwnCrew(view,Hull.Patrol);
                var map=view.Layout;
                // The occupied view must first offer a real work face and boarding walk.
                var (positive,face,boarding)=ExpeditionAccess(view,hand,patrol);
                if(positive!=Battlefield.RouteResolution.Found || face is not { } work || boarding is not { } connected)
                {
                    unproved.Add($"seat {seat} positive {positive}");
                    continue;
                }
                // Then a legal, physically detached lip needs a completed travel rejection.
                foreach(var p in map.Coast.Beaches(patrol.X,patrol.Y,false))
                {
                    var lip=p.Landing;
                    if(!RidgeFleet.TryLanding(map,p.X,p.Y,out _) || !RidgeConvoy.Fits(map,Hull.Patrol,lip.X,lip.Y) ||
                        !map.Coast.Disconnected(patrol.X,patrol.Y,lip.X,lip.Y)) continue;
                    var negative=RidgeConvoy.PlanLeg(null,map,Hull.Patrol,patrol.X,patrol.Y,lip.X,lip.Y).Resolution;
                    Require(negative!=Battlefield.RouteResolution.Found,$"{inland.Code} detached pickup admitted at {lip}");
                    if(negative==Battlefield.RouteResolution.Incomplete)
                    {
                        unproved.Add($"seat {seat} detached {lip} incomplete");
                        continue;
                    }
                    Scenario.ObserveOutcome("detached-ramp",new
                    {
                        Board=inland.Code,
                        Survey=inland.SurveyStamp,
                        Seed=seed,Draw=control.StartDraw,Seat=seat,
                        Worker=hand.Id,WorkerX=hand.X,WorkerY=hand.Y,
                        Patrol=patrol.Id,PatrolX=patrol.X,PatrolY=patrol.Y,
                        FaceX=work.X,FaceY=work.Y,
                        LipX=connected.X,LipY=connected.Y,
                        DetachedX=lip.X,DetachedY=lip.Y,
                        Positive=positive.ToString(),Negative=negative.ToString()
                    });
                    rejected=true;
                    break;
                }
            }
            Require(rejected,$"{inland.Code} missing connected and detached pickup controls {string.Join(", ",unproved)}");
        }

        // Opt in to the longer opening. No fixture actors, privileged orders,
        // extra resources or idle rival. Sample the same two private reports
        // that the running opponents receive. End on decisions, not a winner.
        private static void AutonomousExpedition()
        {
            var cfg=RidgeConfig.Standard;
            var board=RidgeMap.Generate(905595137,false,cfg.CoverCount);
            var d=Scenario.Open(Arena.Ridge,Side.FarShore,Side.Custodians,cfg,false,board);
            d.Think(0);
            d.Think(1);
            Require(d.AllActiveSeatsReady && cfg.Fog && cfg.ThinkTicks<=BattleEvent.RetentionTicks,"Coast expedition setup");
            var evidence=new[]{new Expedition(),new Expedition()};
            d.Step();
            for(int seat=0;seat<2;seat++)
            {
                var view=d.View(seat);
                Require(ExpeditionAccess(view,OwnCrew(view,Hull.Worker),OwnCrew(view,Hull.Patrol)).Result==
                    Battlefield.RouteResolution.Found,
                    $"{board.Code} seat {seat} lost mainland port or ramp");
            }
            while(d.Winner<0 && evidence.All(e=>e.Ready || d.Tick<=e.Deadline))
            {
                for(int seat=0;seat<2;seat++)
                {
                    var before=d.View(seat);
                    d.Think(seat);
                    evidence[seat].Observe(d,before,d.View(seat));
                }
                if(evidence.All(e=>e.Ready))
                {
                    for(int i=0;i<2;i++)
                        Console.WriteLine($"PASS autonomous {board.Code} seat {i} {d.View(i).Own} {evidence[i]}");
                    return;
                }
                Advance(d,cfg.ThinkTicks);
            }
            throw new InvalidOperationException($"Coast expedition stopped t={d.Tick} on {board.Code} " +
                $"0 {evidence[0]}, 1 {evidence[1]}");
        }

        private sealed class Expedition
        {
            private int dock,receipt,volley,guard,lineage,boarded,landed,acting,target,x,y;
            private int pickup,walking,rider,ship;
            // Retain the original decision and combat budget. Only the
            // first committed trip of each kind earns its actual travel
            // time. Waiting, repeated orders and stalls cannot extend it.
            internal int Deadline { get; private set; }=40000;
            private bool skimmer,cutter,ferry;
            internal bool Ready=>dock!=0 && skimmer && cutter && ferry && receipt!=0 && volley!=0 && acting!=0;

            internal void Observe(Duel game,DuelView before,DuelView after)
            {
                int tick=before.Tick;
                bool Away(int x,int y)=>!after.Layout.InHomeland(after.HomePad,x,y);
                void AllowTrip(Contact actor)
                {
                    Deadline+=OrderedTravelTicks(game,after.Seat,actor.Id,(actor.TargetX,actor.TargetY));
                }
                bool present=false;
                foreach(var u in after.Units)
                {
                    if(u.Seat!=after.Seat) continue;
                    if(u.Kind==Hull.Dock && u.BuildTicks==0)
                    {
                        if(dock==0) dock=tick;
                        foreach(var job in u.Jobs)
                        {
                            Require(job.Alloy==after.Config.Price(job.Kind),"Wrong ship quote");
                            skimmer|=job.Kind==Hull.Skimmer;
                            cutter|=job.Kind==Hull.Cutter;
                            ferry|=job.Kind==Hull.Ferry;
                        }
                    }
                    if(u.Kind==Hull.Skimmer && u.Crew.Credits>0 && receipt==0)
                    {
                        Require(after.Delivered>=after.Config.SkimmerLoad,"Unpaid skimmer receipt");
                        receipt=tick;
                    }
                    if(u.Kind==Hull.Cutter && volley==0)
                        foreach(var e in after.Events)
                            if(e.Source==u.Id && e.Damage>0 && after.Units.Any(c=>c.Id==e.Target &&
                                c.Seat!=u.Seat && c.Kind==Hull.Cutter))
                            {
                                long dx=e.TX-e.X,dy=e.TY-e.Y;
                                Require(Math.Sqrt(dx*dx+dy*dy)>=RidgeFleet.Separation-2,
                                    "Opposing cutter centres overlapped during fire");
                                volley=e.Tick;
                                break;
                            }
                    if(u.Kind==Hull.Patrol && u.State==Work.Board && walking==0 &&
                        after.Units.Any(c=>c.Id==u.BoardingId && c.Seat==u.Seat && c.Kind==Hull.Ferry))
                    {
                        walking=tick; rider=u.Id; ship=u.BoardingId;
                        AllowTrip(u);
                    }
                    if(u.Kind==Hull.Ferry && u.State==Work.Land && boarded==0 &&
                        RidgeFleet.TryRamp(after.Layout,u.TargetX,u.TargetY,out var p))
                    {
                        if(pickup==0 && !after.Residents.Any(r=>r.Host==u.Id))
                        {
                            pickup=tick;
                            AllowTrip(u);
                        }
                        if(Away(p.Landing.X,p.Landing.Y))
                            foreach(var r in after.Residents)
                                if(r.Host==u.Id && r.Kind==Hull.Patrol)
                                {
                                    Require(r.Crew.Lineage>0 && after.Units.All(c=>c.Id!=r.Id),"Invalid passenger");
                                    guard=r.Id; lineage=r.Crew.Lineage; boarded=tick;
                                    AllowTrip(u);
                                    break;
                                }
                    }
                    if(u.Id!=guard || acting!=0) continue;
                    present=true;
                    Require(u.Crew.Lineage==lineage && after.Residents.All(r=>r.Id!=u.Id),
                        "Lost or duplicated expedition crew");
                    if(landed==0)
                    {
                        Require(Away(u.X,u.Y) && tick>boarded &&
                            after.Layout.Coast.Dry(u.X,u.Y,RidgeLayout.Clearance,RidgeLayout.Clearance),
                            "Crew did not disembark beyond its homeland");
                        landed=tick;
                    }
                    // An inland walk off the ramp does not establish a
                    // tactical decision. Require a real attack on a sighting
                    // and subsequent movement or fire from the same unit.
                    if(target!=0 && (u.FiringAt==target || u.AttackId==target && (u.X!=x || u.Y!=y)))
                        acting=tick;
                    if(acting==0 && target!=u.AttackId && u.AttackId>0 &&
                        before.Units.Any(c=>c.Id==u.AttackId && c.Seat!=u.Seat))
                    {
                        target=u.AttackId; x=u.X; y=u.Y;
                    }
                }
                // A replacement cannot complete the first crew's voyage.
                // Fail at the actual loss while its orders are still recent.
                if(guard!=0 && acting==0 && !present && !after.Residents.Any(r=>r.Id==guard))
                    throw new InvalidOperationException($"Expedition lost crew at t={tick} seat={after.Seat} {this}");
                if(tick==dock || tick==receipt || tick==walking || tick==boarded || tick==landed ||
                    tick==acting || volley>tick-after.Config.ThinkTicks && volley>0)
                    Console.WriteLine($"EXPEDITION {after.Layout.Code} t={tick} seat={after.Seat} {this}");
            }

            public override string ToString()=>$"dock={dock} paid={skimmer}/{cutter}/{ferry} " +
                $"receipt={receipt} opposing volley={volley} pickup={pickup} patrol={rider} to ferry={ship} at={walking} " +
                $"crew={guard}/{lineage} sailed={boarded} landed={landed} target={target} acted={acting} deadline={Deadline}";
        }
    }
}
