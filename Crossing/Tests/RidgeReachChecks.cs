#nullable enable
using System;
using System.Linq;
using static Crossing.RidgeLayout;
namespace Crossing
{
    public sealed partial class RidgeMap
    {
        // Check one of the existing opening draws. Cost scales with the
        // surviving plates only. Revisit when anchor clearance changes.
        [ThreadStatic] internal static int? CampusGrades;
        partial void CampusGradeProbe(in RidgeSite plate,int slot)
        {
            if(!CampusGrades.HasValue) return;
            // A travelling shop cannot clear its destination. Fixed
            // buildings may displace roots only when actually occupied.
            if(!DryBearing(plate) || slot==1 && !TimberClear(CampusReport.Proposed(
                plate.Bank,Side.FarShore,plate.X,plate.Y,false,scale:Scale)))
                throw new InvalidOperationException($"Graded obstructed workshop {Code} {slot} at {(plate.X,plate.Y)}");
            CampusGrades++;
        }
    }

    public sealed partial class Duel
    {
        internal void StageReach(int actorId,(int X,int Y) p)
        {
            using var edit = new Scenario.Edit(this);
            var a=Find(actorId)!;
            if(!RidgeOpen(a,p.X,p.Y)) throw new Exception($"Reach staging obstructed id {actorId} at {p}");
            ReleaseTask(a);a.X=p.X;a.Y=p.Y;RidgeStop(a);
        }
        internal int ReachSiege(int id)
        {
            using var edit = new Scenario.Edit(this);
            var target=Find(id)!;
            // The sentry and its attacker have different footprints. The gun
            // must fit with all traffic still present on this live crossing.
            int reach=Math.Min(Config.Reach(Hull.Heavy),Config.Sight(target.Kind));
            int cx=target.MapX,cy=target.MapY;
            for(int r=reach;r>0;r-=Scale.Wall(Hull.Heavy))
            foreach(var p in new[]{(X:cx,Y:cy+r),(X:cx,Y:cy-r),(X:cx+r,Y:cy),(X:cx-r,Y:cy)})
            {
                if(OpenProjectStand(Hull.Heavy,p.X,p.Y) && CurrentPassages.FireLine(p.X,p.Y,cx,cy))
                    return RidgeAdd(1-target.Seat,Hull.Heavy,p).Id;
            }
            throw new Exception($"No supported Heavy firing lane against {target.Kind} #{id} at {(cx,cy)}");
        }
        internal void AskToFound(int seat)=>RidgeThink(ControllerView(seat));
    }
    public static partial class DuelChecks
    {
        // Independent expectations from the shipped command format, including
        // distinct interpretations of 2 and integers wider than a byte.
        private static void WorksPacketShape()
        {
            int[] unassigned={1,2,3,7}, assigned={2,4,5,6};
            foreach(int actor in new[]{-1,0,23})
            foreach(int action in new[]{int.MinValue,-1,0,1,2,3,4,5,6,7,8,257,int.MaxValue})
            foreach(int y in new[]{-1,0,1})
            {
                bool allowed=y==0 && actor>=0 && (actor==0 ? unassigned : assigned).Contains(action);
                Require(RidgeStanding.Valid(Maneuver.Found,actor,action,y)==allowed,
                    $"works format mismatch for actor={actor}, action={action}, y={y}");
            }
            Console.WriteLine("PASS works orders on all seven wire codes, actor and argument validation");
        }

        internal static void ReachChecks()
        {
            // End each independent recording at its own assertion boundary. A late
            // failure must not bundle every unrelated match in this selector.
            Scenario.Probe(SurveyAccess);
            Scenario.Probe(CrossingOutlets);
            Scenario.Probe(CoastalApproaches);
            Scenario.Probe(InletWorkFace);
            Scenario.Probe(WorkerAccess);
            Scenario.Probe(NarrowPassage);
            Scenario.Probe(ReachClearance);
            Scenario.Probe(WorksRecoveryEdges);
            Scenario.Probe(WorksPacketShape);
            Scenario.Probe(ReachOrders);
            Scenario.Probe(WatchParity);
            Scenario.Probe(FrontierArea);
            Scenario.Probe(FrontierRoutes);
            Scenario.Probe(WatchPressure);
            Scenario.Probe(TrailChecks);
            Scenario.Probe(CommandOpening);
            Scenario.Probe(CommandService);
            Scenario.Probe(LiveOpening);
            Scenario.Probe(RidgeAdminV2);
        }

        // A successful trip can detour around a broken road. Sweep each
        // published, permanent approach in both directions on the same
        // draw, before a player can occupy it. Compact 676 exposed a
        // switchback blocked only where the last turn meets the mainland.
        private static void ApproachSweeps(RidgeMap field)
        {
            Require(!field.CrossingApproaches.IsEmpty,$"No public approaches {field.Code}");
            foreach(var road in field.CrossingApproaches)
                Require(RidgeConvoy.Clear(field,Hull.Worker,road.X,road.Y,road.TX,road.TY) &&
                    RidgeConvoy.Clear(field,Hull.Worker,road.TX,road.TY,road.X,road.Y),
                    $"Broken approach {field.Code} {(road.X,road.Y)} -> {(road.TX,road.TY)}");
        }

        // Seed 7 had a traversable road whose last graded triangles
        // isolated every eastern door. Check both production widths at
        // actual home positions, independently of the siting survey.
        private static void CrossingOutlets()
        {
            foreach(bool compact in new[]{false,true})
            {
                var field=RidgeMap.Generate(7,compact).ForDeployment();
                var west=RidgeHomestead.Opening(field,0,Candidate(0,0),RidgeConfig.Standard);
                var east=RidgeHomestead.Opening(field,1,Candidate(1,0),RidgeConfig.Standard);
                Require(west.Allowed && east.Allowed,$"Missing opening {field.Code}");
                var map=field.WithSites(new[]{west.Site,east.Site});
                var closed=map.WithPassages(0);
                foreach(var home in new[]{west,east})
                {
                    void Reach(Hull kind,(int X,int Y) from)
                    {
                        var route=RidgeConvoy.Plan(map,kind,from.X,from.Y,OriginX,map.MainY);
                        if(route==null) throw new Exception($"Isolated outlet {field.Code} {kind} {from}");
                        var p=from;
                        foreach(var q in route)
                        {
                            Require(RidgeConvoy.Clear(map,kind,p.X,p.Y,q.X,q.Y) &&
                                RidgeConvoy.Clear(map,kind,q.X,q.Y,p.X,p.Y),
                                $"Unsupported {field.Code} {kind} {p} -> {q}");
                            p=q;
                        }
                        Require(p==(OriginX,map.MainY) && !RidgeConvoy.Fits(closed,kind,p.X,p.Y),
                            $"Wrong or unsupported crossing {field.Code} {kind} {p}");
                    }
                    var door=Enumerable.Range(0,RidgeSite.ExitCount)
                        .Select(i=>RidgeConvoy.Door(home.Site,Hull.Scout,i))
                        .First(p=>RidgeConvoy.Fits(map,Hull.Scout,p.X,p.Y));
                    Reach(Hull.Scout,door);
                    Reach(Hull.Worker,home.Crew[1]);
                }
            }
        }

        // Dry meadow hints leave roots standing. A fixed deck has a
        // physical footprint even though its route required no earthworks.
        // Audit the projected root flare independently of the tile index.
        private static void ApproachCover(RidgeMap field)
        {
            var lanes=field.CrossingApproaches.ToArray();
            var route=field.TravelApproaches.ToArray();
            var spans=field.TidalSpans.ToArray();
            var publicDeck=spans.Single(s=>s.Equals(field.UpstreamDeck));
            // Switchback decks are surveyed as route hints. The separate
            // public crossing is a physical obstacle and can be breached
            // even where no switchback construction was necessary.
            foreach(var span in spans.Where(s=>!s.Equals(publicDeck)))
                Require(route.Count(r=>TidalLink(r,span) && r.Natural && r.HalfWidth==span.HalfWidth)==1,
                    $"Missing or mismatched deck hint {field.Code}");
            var footprint=route.Select(leg=>(leg,meadow:leg.Natural &&
                !spans.Any(deck=>TidalLink(leg,deck)))).ToArray();
            Require(footprint.Any(p=>p.meadow) && route.Where(r=>!r.Natural).SequenceEqual(lanes),
                $"Natural approaches published as earthworks {field.Code}");
            var removed=new System.Collections.Generic.HashSet<(int,int)>();
            for(int i=0;i<field.SpanCount;i++) field.TrimDeckRoots(i,removed);
            int retained=0,cleared=0;
            foreach(var tree in field.HighlandForest())
            {
                int root=Math.Clamp((2*tree.Radius*RidgeMap.FlareMmPerMetre+500)/1000,
                    RidgeMap.MinFlare,RidgeMap.MaxFlare);
                if(Math.Abs(tree.X-OriginX)<=Bank+root &&
                    Math.Abs(tree.Y-field.MainY)<=RidgeMap.BridgeHalfWidth+root) continue;
                double dxDeck=tree.X-Math.Clamp(tree.X,publicDeck.X,publicDeck.TX);
                double dyDeck=tree.Y-publicDeck.Y;
                double clearance=publicDeck.HalfWidth+root;
                bool contact=dxDeck*dxDeck+dyDeck*dyDeck<=clearance*clearance,near=false;
                foreach(var (r,meadow) in footprint)
                {
                    int w=r.HalfWidth+root,margin=w+LaneHalfWidth;
                    if(tree.X<Math.Min(r.X,r.TX)-margin || tree.X>Math.Max(r.X,r.TX)+margin ||
                       tree.Y<Math.Min(r.Y,r.TY)-margin || tree.Y>Math.Max(r.Y,r.TY)+margin) continue;
                    double dx=r.TX-r.X,dy=r.TY-r.Y,u=tree.X-r.X,v=tree.Y-r.Y;
                    double t=Math.Clamp((u*dx+v*dy)/(dx*dx+dy*dy),0,1);
                    double d=(u-dx*t)*(u-dx*t)+(v-dy*t)*(v-dy*t);
                    if(meadow) near|=d<=margin*margin;
                    else contact|=d<=w*w;
                }
                Require(removed.Contains((tree.X,tree.Y))==contact,
                    $"Unexpected clearance at {tree.X},{tree.Y} on {field.Code}");
                if(contact) cleared++;
                else if(near) retained++;
            }
            Require(retained>0 && cleared>0,$"No mixed natural and occupied cover {field.Code}");
            Console.WriteLine($"PASS retained {retained} route neighbours, cleared {cleared} footprints on {field.Code}");
        }

        // This ordinary Watch draw exposed 60 apparently usable west
        // slips. None belonged to the same land as the selected crews.
        // A work-face or a district identifier alone is insufficient.
        private static void CoastalApproaches()
        {
            const int seed=-1241888511;
            var cfg=RidgeConfig.Standard;
            Require(RidgeMap.TryRollBoard(seed,false,cfg.CoverCount,null,out var survey) &&
                survey.SourceSeed==(seed&int.MaxValue),"Missing coastal approach survey");
            var field=survey.ForDeployment();
            ApproachCover(field);
            var west=RidgeHomestead.Opening(field,0,Candidate(0,0),cfg);
            var east=RidgeHomestead.Opening(field,1,Candidate(1,0),cfg);
            Require(west.Allowed && east.Allowed,"Missing coastal opening");
            var map=field.WithSites(new[]{west.Site,east.Site});
            for(int bank=0;bank<RidgeMap.Banks;bank++)
            {
                // A walking route over an escarpment need not support
                // the loaded hauler. Check a genuine turning exit and
                // every swept leg to both spans on the occupied board.
                var home=bank==0 ? west : east;
                var door=Enumerable.Range(0,RidgeSite.ExitCount)
                    .Select(i=>RidgeConvoy.Door(home.Site,Hull.Thimble,i))
                    .First(p=>RidgeConvoy.Fits(map,Hull.Thimble,p.X,p.Y));
                foreach(int span in new[]{0,RidgeMap.Upstream})
                    SurveyRoute(map,door,(map.SpanX(span),map.SpanY(span)),Hull.Thimble);
                var crew=home.Crew[1];
                bool Reach((int X,int Y) point)
                {
                    var path=RidgeConvoy.Plan(map,Hull.Worker,crew.X,crew.Y,point.X,point.Y);
                    if(path==null) return false;
                    var p=crew;
                    foreach(var q in path)
                    {
                        Require(RidgeConvoy.Clear(map,Hull.Worker,p.X,p.Y,q.X,q.Y),
                            $"Unsupported coast approach {map.Code} {bank} {p} -> {q}");
                        p=q;
                    }
                    return p==point;
                }
                var faces=map.Coast.Beaches(bank,crew.X,crew.Y,true)
                    .Where(pier=>RidgeFleet.CanLaunch(map,pier,bank))
                    .Select(pier=>RidgeSiting.Site(map,0,bank,Hull.Dock,pier.X,pier.Y,pier.Heading,bank))
                    .Where(lot=>RidgeSiting.FitsDock(map,lot))
                    .SelectMany(lot=>RidgeSiting.WorkFaces(map,lot))
                    .Where(p=>map.MainlandAccess(bank,p.X,p.Y) && RidgeConvoy.Fits(map,Hull.Worker,p.X,p.Y))
                    .OrderBy(p=>(long)(p.X-crew.X)*(p.X-crew.X)+(long)(p.Y-crew.Y)*(p.Y-crew.Y));
                Require(faces.Any(Reach),$"Unreachable slips {map.Code} bank {bank}");
                Require(Reach((map.SpanX(0),map.SpanY(0))) &&
                    Reach((map.SpanX(RidgeMap.Upstream),map.SpanY(RidgeMap.Upstream))),
                    $"Coast disconnected from crossing {map.Code} bank {bank}");
            }
        }

        // Derive work faces from real occupied districts and the current
        // shoreline. An arbitrary point on the old shoreline might now be
        // dry land. Select by physical evidence before either path query.
        private static void InletWorkFace()
        {
            CheckInlet(119,side:true);
            CheckInlet(7634,side:false);
        }

        private static void CheckInlet(int seed,bool side)
        {
            var cfg=RidgeConfig.Standard;
            var field=RidgeMap.Generate(seed,true,cfg.CoverCount).ForDeployment();
            var west=RidgeHomestead.Opening(field,0,Candidate(0,0),cfg);
            Require(west.Allowed,"Missing inlet opening "+field.Code);
            (RidgeMap Map,(int X,int Y) Crew,(int X,int Y) Face) Select()
            {
                for(int i=0;i<RidgeMap.StartsPerBank;i++)
                {
                    var east=RidgeHomestead.Opening(field,1,Candidate(1,i),cfg);
                    Require(east.Allowed,"Missing inlet opening "+field.Code);
                    var occupied=field.WithSites(new[]{west.Site,east.Site});
                    var start=east.Crew[1];
                    foreach(var pier in occupied.Coast.Beaches(1,start.X,start.Y,true))
                    {
                        var lot=RidgeSiting.Site(occupied,0,1,Hull.Dock,pier.X,pier.Y,pier.Heading,1);
                        var end=side ? pier.At(-pier.Pier.ServiceDistance,7*lot.LocalHalfX/8) : pier.Service;
                        long dx=end.X-start.X,dy=end.Y-start.Y;
                        int length=(int)Math.Sqrt(dx*dx+dy*dy);
                        if(length==0 || length>=500000 || !RidgeFleet.CanLaunch(occupied,pier,1) ||
                            !RidgeSiting.FitsDock(occupied,lot) || !RidgeSiting.WorkFaces(occupied,lot).Contains(end) ||
                            !occupied.MainlandAccess(1,end.X,end.Y) ||
                            RidgeConvoy.Clear(occupied,Hull.Worker,start.X,start.Y,end.X,end.Y)) continue;
                        int arms=0;
                        bool previous=false;
                        for(int step=0;step<length;step+=RidgeMap.ReliefPitch/2)
                        {
                            int x=start.X+(int)(dx*step/length),y=start.Y+(int)(dy*step/length);
                            bool wet=(occupied.RiverWet(x,y) || occupied.Coast.Wet(x,y)) &&
                                !occupied.TidalSupport(x,y,out _);
                            if(wet && !previous) arms++;
                            previous=wet;
                        }
                        if(arms<(side ? 1 : 2)) continue;
                        Require(occupied.Coast.TryDock(pier.X,pier.Y,out var dock,heading:pier.Heading) &&
                            dock.Service==pier.Service,"Selected dock lost its exact bearing "+occupied.Code);
                        return (occupied,start,end);
                    }
                }
                throw new InvalidOperationException($"Missing obstructed inlet approach {field.Code} side={side}");
            }
            var (map,crew,face)=Select();
            foreach(var (a,b) in new[]{(crew,face),(face,crew)})
            {
                var route=RidgeConvoy.Plan(map,Hull.Worker,a.X,a.Y,b.X,b.Y);
                if(route==null) throw new Exception($"No worker path {map.Code} {a} -> {b}");
                var prior=a;
                foreach(var p in route)
                {
                    Require(RidgeConvoy.Clear(map,Hull.Worker,prior.X,prior.Y,p.X,p.Y) && !map.Blocked(p.X,p.Y),
                        $"Invalid inlet leg {map.Code} {prior} -> {p}");
                    prior=p;
                }
                Require(prior==b,"Incomplete inlet route "+map.Code);
            }
            int r=map.Scale.Wall(Hull.Worker)*2;
            Require(RidgeConvoy.Plan(map,Hull.Worker,crew.X,crew.Y,face.X,face.Y,
                new(){(face.X-r,face.Y-r,face.X+r,face.Y+r)})==null,"Occupied inlet face "+map.Code);
        }

        // Far openings can start beyond the inland sheet. Reconstruct
        // the contact from the actual three vertices of the outer bank
        // there. Sampling the clamped inland edge would verify the wrong
        // landscape (first observed on the north-west slope of 675).
        private static int ContactHeight(RidgeMap map,int x,int y)
        {
            if(y>=map.ShelfTop && Math.Abs(x-OriginX)<=map.LandMargin)
                return map.ReliefSurface.Sample((double)x,y);
            var coast=map.Coast;
            const int step=RidgeMap.ReliefPitch;
            int u=(x-coast.Left)%step,v=(y-coast.Top)%step;
            int west=x-u,north=y-v;
            int a=coast.CoastalVertex(west,north);
            int d=coast.CoastalVertex(west+step,north+step);
            int b=u>v ? coast.CoastalVertex(west+step,north) : coast.CoastalVertex(west,north+step);
            long dz=(long)Math.Max(u,v)*(b-a)+(long)Math.Min(u,v)*(d-b);
            return (int)Math.Round(((long)a*step+dz)/(double)step,MidpointRounding.AwayFromZero);
        }

        // Start at the actual occupied opening. Bare survey yard exits can
        // lie inside a hypothetical pad and are not crew spawn positions.
        private static void SurveyAccess()
        {
            bool expansion=false;
            for(int seed=0;seed<16;seed++)
            {
                RidgeMap m;
                if(seed==0) RidgeMap.CampusGrades=0;
                try
                {
                    m=RidgeMap.Generate(671+seed,seed%2==1,2+seed%3).WithCapacity(2+seed%5);
                    if(seed==0) Require(RidgeMap.CampusGrades>0,"Workshop grading probe did not run");
                }
                finally { RidgeMap.CampusGrades=null; }
                Require(m.Height*1000==RidgeMap.BasinDepth+RidgeCoast.Reach && m.Top==RidgeMap.LowestY &&
                    m.Bottom==MaxY && m.ShelfTop==MaxY-RidgeMap.BasinDepth,"survey depth");
                Require(m.Playable() && RidgeMap.TryBlueprint(m.Blueprint(),out var r) && SameOpeningSurvey(m,r),"public board");
                var field=m.ForDeployment();
                ApproachSweeps(field);
                expansion|=FrontierAnchorage(field);
                var west=RidgeHomestead.Opening(field,0,Candidate(0,0),RidgeConfig.Standard);
                var east=RidgeHomestead.Opening(field,1,Candidate(1,0),RidgeConfig.Standard);
                Require(west.Allowed && east.Allowed,"No production crew opening "+m.Code);
                var occupied=field.WithSites(new[]{west.Site,east.Site});
                foreach(var home in new[]{west,east})
                {
                    var worker=home.Crew[1];
                    Require(RidgeConvoy.Fits(occupied,Hull.Worker,worker.X,worker.Y),
                        $"Crew opening obstructed {m.Code} {worker}");
                    foreach(int span in new[]{0,RidgeMap.Upstream})
                    {
                        int x=m.SpanX(span),y=m.SpanY(span);
                        var route=RidgeConvoy.Plan(occupied,Hull.Worker,worker.X,worker.Y,x,y);
                        if(route==null) throw new Exception($"No worker access {m.Code} seed={671+seed} {worker} -> {(x,y)}");
                        var a=worker;
                        foreach(var p in route)
                        {
                            Require(RidgeConvoy.Clear(occupied,Hull.Worker,a.X,a.Y,p.X,p.Y) &&
                                !occupied.Blocked(p.X,p.Y) && occupied.Grade(p.X,p.Y)==
                                ContactHeight(occupied,p.X,p.Y),
                                $"Obstructed or unsupported approach {m.Code} {a} -> {p}");
                            a=p;
                        }
                        Require(a==(x,y),$"Wrong crossing {m.Code} {a}");
                    }
                }
            }
            Require(expansion,"Survey sweep has lost its occupied-root expansion control");
            Console.WriteLine("PASS 16 catchments, both occupied openings and 64 worker routes to surveyed crossings");
        }

        // A dry, unoccupied apron alone does not prove access. These two
        // catchments exposed routes cut by an unharvested stand and a narrow
        // approach missed by both worker- and goal-centred sampling. Check
        // the public production path, including the loaded opening sites.
        private static void WorkerAccess()
        {
            int trips=0;
            foreach(bool compact in new[]{false,true})
            {
                var field=BridgeSurvey(compact).ForDeployment();
                var west=RidgeHomestead.Opening(field,0,Candidate(0,0),RidgeConfig.Standard);
                var east=RidgeHomestead.Opening(field,1,Candidate(1,0),RidgeConfig.Standard);
                Require(west.Allowed && east.Allowed,"No worker access control "+field.Code);
                var map=field.WithSites(new[]{west.Site,east.Site});
                for(int node=0;node<map.DrySites;node++)
                {
                    var resource=map.Site(node);
                    var start=(resource.Seat==0 ? west : east).Crew[1];
                    for(int slot=0;slot<SlotCount;slot++)
                    {
                        var pickup=map.PickupAt(node,slot);
                        Require(RidgeConvoy.Fits(map,Hull.Worker,pickup.X,pickup.Y),
                            $"Obstructed pickup {map.Code} node {node} slot {slot} at {pickup}");
                    }
                    var end=map.PickupAt(node,0);
                    var turns=RidgeConvoy.Plan(map,Hull.Worker,start.X,start.Y,end.X,end.Y);
                    if(turns==null) throw new Exception($"No worker route {map.Code} node {node} {start} -> {end}");
                    var a=start;
                    foreach(var b in turns)
                    {
                        Require(RidgeConvoy.Clear(map,Hull.Worker,a.X,a.Y,b.X,b.Y) &&
                            !map.Blocked(b.X,b.Y),$"Obstructed pickup leg {map.Code} node {node} {a} -> {b}");
                        a=b;
                    }
                    Require(a==end,$"Wrong pickup {map.Code} node {node} {a} != {end}");
                    trips++;
                }
            }
            Require(trips>0,"No dry pickups tested");
            Console.WriteLine($"PASS {trips} worker routes, {trips*SlotCount} contacts across both catchments");
        }

        // A physically open stand edge can fall between every sample on
        // the two-metre lattice. Exercise both approaches and the actual
        // scout and worker bodies. A rejected detour must never authorise
        // a straight crossing of an intervening obstacle.
        private static void NarrowPassage()
        {
            var map=RidgeMap.Generate(613,false).ForDeployment();
            var bank=map.Approach(RidgeMap.Upstream,1);
            var target=map.PickupAt(HomeNode(Candidate(1,1)),SlotCount/2);
            foreach(var kind in new[]{Hull.Scout,Hull.Worker})
            foreach(bool returnTrip in new[]{false,true})
            {
                var p=returnTrip ? target : bank;
                var q=returnTrip ? bank : target;
                var route=RidgeConvoy.Plan(map,kind,p.X,p.Y,q.X,q.Y);
                if(route==null) throw new Exception($"Missed narrow {kind} passage {map.Code} {p} -> {q}");
                foreach(var next in route)
                {
                    Require(RidgeConvoy.Clear(map,kind,p.X,p.Y,next.X,next.Y) &&
                        !map.Blocked(next.X,next.Y),$"Unsupported {kind} turn {map.Code} {p} -> {next}");
                    p=next;
                }
                Require(p==q,$"Wrong narrow passage destination {map.Code} {p} vs {q}");
            }
        }

        // Exercise the same public orders in the small terrain run and the
        // packaged helper suite, including both banks of the escorted trip.
        internal static void TrailChecks()
        {
            // Each subcase verifies and releases its recordings before the next.
            // A later failure must never bundle unrelated completed histories.
            Scenario.Probe(BridgePermits);
            Scenario.Probe(RecruitmentChecks);
            Scenario.Probe(WildChecks);
            Scenario.Probe(PlayerSpan);
            Scenario.Probe(FreeTerrain);
            Scenario.Probe(NorthConvoy);
            Scenario.Probe(CrewThrough);
            Scenario.Probe(ConvoyDecision);
        }
    }
}
