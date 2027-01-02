#nullable enable
using System;
using System.Collections.Generic;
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
                plate.Seat,Side.FarShore,plate.X,plate.Y,false,scale:Scale)))
                throw new InvalidOperationException($"Graded obstructed workshop {Code} {slot} at {(plate.X,plate.Y)}");
            CampusGrades++;
        }
    }

    public sealed partial class Duel
    {
        internal void StageReach(int actorId,(int X,int Y) p)
        {
            var __semanticPoint = Scenario.SemanticSetup.Before(this);
            StageReachSemanticCore(actorId, p);
            if (__semanticPoint != null)
                Scenario.SemanticSetup.RecordGenerated(__semanticPoint, this, (tick, cursor, sha) =>
                    new Scenario.StageReachPreparation(tick, cursor, sha, actorId, p.X, p.Y));
        }

        private void StageReachSemanticCore(int actorId,(int X,int Y) p)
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
            foreach (var probe in ReachProbes()) Scenario.Probe(probe);
        }

        internal static IEnumerable<Action> ReachProbes()
        {
            yield return SurveyAccess;
            yield return CrossingOutlets;
            yield return CoastalApproaches;
            yield return InletWorkFace;
            yield return WorkerAccess;
            yield return NarrowPassage;
            yield return ReachClearance;
            yield return WorksRecoveryEdges;
            yield return WorksPacketShape;
            yield return ReachOrdersFirst;
            yield return ReachOrdersSecond;
            yield return WatchParity;
            foreach(var block in FrontierAreaBlocks()) yield return block;
            yield return FrontierRoutes;
            yield return WatchPressure;
            yield return TrailChecks;
            yield return CommandOpeningFirstShore;
            yield return CommandOpeningFirstCustodians;
            yield return CommandOpeningSecondShore;
            yield return CommandOpeningSecondCustodians;
            yield return CommandService;
            yield return LiveOpening;
            yield return RidgeAdminV2;
        }

        // A successful trip can detour around a broken road. Sweep each
        // published, permanent approach in both directions on the same
        // draw, before a player can occupy it. Compact 676 exposed a
        // switchback blocked only where the last turn meets the mainland.
        private static void ApproachSweeps(RidgeMap field)
        {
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
                var field=PassageBoard(m=>m.PublicCount>0,"public outlet",compact,7).ForDeployment();
                var west=RidgeHomestead.Opening(field,0,field.PairedHomes(0).First,RidgeConfig.Standard);
                var east=RidgeHomestead.Opening(field,1,field.PairedHomes(0).Second,RidgeConfig.Standard);
                Require(west.Allowed && east.Allowed,$"Missing opening {field.Code}");
                var map=field.WithSites(new[]{west.Site,east.Site});
                var closed=map.WithPassages(default);
                foreach(var home in new[]{west,east})
                {
                    bool Reach(Hull kind,(int X,int Y) from)
                    {
                        if(!RidgeConvoy.Fits(map,kind,from.X,from.Y)) return false;
                        for(int span=0;span<map.PublicCount;span++)
                        {
                            var goal=(X:map.SpanX(span),Y:map.SpanY(span));
                            var route=RidgeConvoy.Plan(map,kind,from.X,from.Y,goal.X,goal.Y);
                            if(route==null) continue;
                            var p=from;
                            foreach(var q in route)
                            {
                                Require(RidgeConvoy.Clear(map,kind,p.X,p.Y,q.X,q.Y) &&
                                    RidgeConvoy.Clear(map,kind,q.X,q.Y,p.X,p.Y),
                                    $"Unsupported {field.Code} {kind} {p} -> {q}");
                                p=q;
                            }
                            Require(p==goal && !RidgeConvoy.Fits(closed,kind,p.X,p.Y),
                                $"Wrong or unsupported crossing {field.Code} {kind} {p}");
                            return true;
                        }
                        return false;
                    }
                    Require(Enumerable.Range(0,RidgeSite.ExitCount)
                        .Any(i=>Reach(Hull.Scout,RidgeConvoy.Door(home.Site,Hull.Scout,i))) &&
                        Reach(Hull.Worker,home.Crew[1]),$"Isolated occupied outlet {field.Code} {home.Site.X}");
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
            foreach(var span in spans.Where(s=>field.DeckSection(s)<0))
                Require(route.Count(r=>TidalLink(r,span) && r.Natural && r.HalfWidth==span.HalfWidth)==1,
                    $"Missing or mismatched deck hint {field.Code}");
            var footprint=route.Select(leg=>(leg,meadow:leg.Natural &&
                !spans.Any(deck=>TidalLink(leg,deck)))).ToArray();
            Require(route.Where(r=>!r.Natural).SequenceEqual(lanes),
                $"Natural approaches published as earthworks {field.Code}");
            var removed=new System.Collections.Generic.HashSet<(int,int)>();
            field.TrimSpurRoots(removed);
            for(int i=0;i<field.SpanCount;i++) field.TrimDeckRoots(i,removed);
            // A surveyed deck can end directly on dry ground, without
            // a graded approach or any hint at all. Check both edges of
            // each surviving installation even on a treeless shoreline.
            var decks=spans.Select(deck=>
            {
                int i=field.DeckSection(deck);
                int width=i<0 ? deck.HalfWidth : Math.Max(deck.HalfWidth,RidgeMap.BridgeHalfWidth);
                double dx=deck.TX-deck.X,dy=deck.TY-deck.Y;
                double length=Math.Sqrt(dx*dx+dy*dy);
                Require(length>0,$"Empty approach section on {field.Code}");
                if(i>=0)
                {
                    bool Touches(double edge)
                    {
                        int x=(int)Math.Round((deck.X+deck.TX)*.5-dy*edge/length);
                        int y=(int)Math.Round((deck.Y+deck.TY)*.5+dx*edge/length);
                        return field.DeckMeetsStem(i,x,y,RidgeMap.MinFlare);
                    }
                    foreach(int sign in new[]{-1,1})
                        Require(Touches(sign*(width+RidgeMap.MinFlare/2)) &&
                            !Touches(sign*(width+2*RidgeMap.MinFlare)),
                            $"Root flare edge mismatch {field.Code} slot {i}");
                }
                return (deck,width,length,cos:dx/length,sin:dy/length);
            }).ToArray();
            int retained=0,cleared=0;
            foreach(var tree in field.HighlandForest())
            {
                int root=Math.Clamp((2*tree.Radius*RidgeMap.FlareMmPerMetre+500)/1000,
                    RidgeMap.MinFlare,RidgeMap.MaxFlare);
                bool contact=false,near=false;
                foreach(var (deck,width,length,cos,sin) in decks)
                {
                    double x=tree.X-deck.X,y=tree.Y-deck.Y;
                    double along=x*cos+y*sin,across=x*sin-y*cos;
                    double u=along-Math.Clamp(along,0,length),v=Math.Max(0,Math.Abs(across)-width);
                    if(u*u+v*v<=root*root) { contact=true; break; }
                    double end=Math.Min(Math.Abs(along),Math.Abs(along-length));
                    double margin=width+root+LaneHalfWidth;
                    if(end*end+across*across<=margin*margin && !field.RiverWet(tree.X,tree.Y)) near=true;
                }
                foreach(var (r,meadow) in footprint)
                {
                    int w=r.HalfWidth+root,margin=w+LaneHalfWidth;
                    if(tree.X<Math.Min(r.X,r.TX)-margin || tree.X>Math.Max(r.X,r.TX)+margin ||
                       tree.Y<Math.Min(r.Y,r.TY)-margin || tree.Y>Math.Max(r.Y,r.TY)+margin) continue;
                    double dx=r.TX-r.X,dy=r.TY-r.Y,u=tree.X-r.X,v=tree.Y-r.Y;
                    double t=Math.Clamp((u*dx+v*dy)/(dx*dx+dy*dy),0,1);
                    double d=(u-dx*t)*(u-dx*t)+(v-dy*t)*(v-dy*t);
                    if(meadow) near|=d<=margin*margin;
                    else if(!r.Natural) contact|=d<=w*w;
                }
                Require(removed.Contains((tree.X,tree.Y))==contact,
                    $"Unexpected clearance at {tree.X},{tree.Y} on {field.Code}");
                if(contact) cleared++;
                else if(near) retained++;
            }
            Require(removed.Count==cleared && (retained>0 || decks.Length==0 && route.Length==0),
                $"Missing dry neighbours or unaccounted root clearance {field.Code}");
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
            var authority=Scenario.Situation.Proposals(survey);
            var roster=RidgeRoster.Pair(Side.Custodians,Side.FarShore,false);
            var seen=new HashSet<(RidgeStart,RidgeStart)>();
            for(int draw=0;draw<survey.PairedDrawCount;draw++)
            {
                var opening=RidgeDeployment.CreatePair(roster,authority,cfg,draw);
                if(!seen.Add((opening[0],opening[1]))) continue;
                var map=OccupiedPair(opening);
                bool first=CoastAccess(map,opening,0),second=CoastAccess(map,opening,1);
                if(first && second)
                {
                    Console.WriteLine($"PASS {map.Code} paired shore service and crossing approaches on occupied draw {opening.AssignedDraw}");
                    return;
                }
            }
            throw new InvalidOperationException($"No occupied pair with two connected coasts on {survey.Code} across {seen.Count} distinct draws");

            bool CoastAccess(RidgeMap map,RidgeDeployment opening,int seat)
            {
                // Use any supported exit. One doorway or a particular
                // public deck need not serve an entire catchment.
                var home=opening.Home(seat);
                int pad=opening[seat].Pad;
                bool Haul(int exit)
                {
                    var door=RidgeConvoy.Door(home.Site,Hull.Thimble,exit);
                    if(!RidgeConvoy.Fits(map,Hull.Thimble,door.X,door.Y)) return false;
                    for(int span=0;span<map.PublicCount;span++)
                    {
                        int x=map.SpanX(span),y=map.SpanY(span);
                        if(RidgeConvoy.Plan(map,Hull.Thimble,door.X,door.Y,x,y)==null) continue;
                        SurveyRoute(map,door,(x,y),Hull.Thimble);
                        return true;
                    }
                    return false;
                }
                var crew=home.Crew[1];
                bool Reach((int X,int Y) point)
                {
                    var path=RidgeConvoy.Plan(map,Hull.Worker,crew.X,crew.Y,point.X,point.Y);
                    if(path==null) return false;
                    var p=crew;
                    foreach(var q in path)
                    {
                        Require(RidgeConvoy.Clear(map,Hull.Worker,p.X,p.Y,q.X,q.Y) &&
                            RidgeConvoy.Clear(map,Hull.Worker,q.X,q.Y,p.X,p.Y),
                            $"Unsupported coast approach {map.Code} {seat} {p} -> {q}");
                        p=q;
                    }
                    return p==point;
                }
                var faces=ShoreBearings(map,crew)
                    .Where(pier=>RidgeFleet.CanLaunch(map,pier,seat))
                    .Select(pier=>RidgeSiting.Site(map,0,seat,Hull.Dock,pier.X,pier.Y,pier.Heading))
                    .Where(lot=>RidgeSiting.FitsDock(map,lot))
                    .SelectMany(lot=>RidgeSiting.WorkFaces(map,lot))
                    .Where(p=>map.MainlandAccess(pad,p.X,p.Y) && RidgeConvoy.Fits(map,Hull.Worker,p.X,p.Y));
                bool shore=faces.Any(Reach);
                bool crossings=shore && (map.PublicCount==0 || Enumerable.Range(0,RidgeSite.ExitCount).Any(Haul) &&
                    Enumerable.Range(0,map.PublicCount).Any(i=>Reach((map.SpanX(i),map.SpanY(i)))));
                if(opening.RequestedDraw==0 && !crossings)
                    Console.WriteLine($"CONTROL {map.Code} draw 0 seat {seat}: reachable slip={shore}, paired crossing access={crossings}");
                return crossings;
            }
        }

        private static IEnumerable<ShoreSite> ShoreBearings(RidgeMap map,(int X,int Y) origin)
        {
            var shores=map.Coast.Beaches(origin.X,origin.Y,true).DistinctBy(p=>(p.X,p.Y,p.Heading)).ToArray();
            foreach(var pier in shores) yield return pier;
            foreach(var pier in shores)
                foreach(var bearing in RidgeSiting.ObliqueDocks(map,pier)) yield return bearing;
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
            var survey=RidgeMap.Generate(seed,true,cfg.CoverCount);
            var authority=Scenario.Situation.Proposals(survey);
            var roster=RidgeRoster.Pair(Side.Custodians,Side.FarShore,false);
            (RidgeMap Map,(int X,int Y) Origin,(int X,int Y) Crew,(int X,int Y) Face) Select()
            {
                var seen=new HashSet<(RidgeStart,RidgeStart)>();
                var openings=new List<RidgeDeployment>();
                for(int i=0;i<survey.PairedDrawCount;i++)
                {
                    var opening=RidgeDeployment.CreatePair(roster,authority,cfg,i);
                    if(!seen.Add((opening[0],opening[1]))) continue;
                    openings.Add(opening);
                    var occupied=OccupiedPair(opening);
                    // The first east worker is still the first witness. A
                    // real occupied district can expose a different frontage
                    // from another founding worker or another shore region.
                    for(int seat=RidgeCapacity.PairedSeats-1;seat>=0;seat--)
                    for(int worker=1;worker<=cfg.StartingWorkers;worker++)
                    {
                        var start=opening.Home(seat).Crew[worker];
                        foreach(var pier in occupied.Coast.Beaches(start.X,start.Y,true))
                        {
                            if(InletFace(occupied,opening[seat].Pad,seat,start,pier) is { } end)
                                return (occupied,start,start,end);
                        }
                    }
                }

                Console.WriteLine($"CONTROL {survey.Code} side={side}: no qualifying direct obstruction from a founding spawn in {seen.Count} occupied draws");
                foreach(var opening in openings)
                {
                    var occupied=OccupiedPair(opening);
                    for(int seat=RidgeCapacity.PairedSeats-1;seat>=0;seat--)
                    {
                        int pad=opening[seat].Pad;
                        var crew=opening.Home(seat).Crew[1];
                        var adjacent=occupied.Coast.Beaches(crew.X,crew.Y,false).Select(shore=>shore.Landing)
                            .Concat(occupied.Coast.Beaches(crew.X,crew.Y,true).Select(pier=>pier.Service)).Distinct();
                        foreach(var start in adjacent)
                        {
                            if(!occupied.MainlandAccess(pad,start.X,start.Y) ||
                                !RidgeConvoy.Fits(occupied,Hull.Worker,start.X,start.Y)) continue;
                            foreach(var pier in ShoreBearings(occupied,start))
                                if(InletFace(occupied,pad,seat,start,pier) is { } end) return (occupied,crew,start,end);
                        }
                    }
                }
                throw new InvalidOperationException($"Missing obstructed inlet approach {survey.Code} side={side} across {seen.Count} occupied draws and their connected coasts");
            }

            (int X,int Y)? InletFace(RidgeMap map,int pad,int seat,(int X,int Y) start,ShoreSite pier)
            {
                var lot=RidgeSiting.Site(map,0,seat,Hull.Dock,pier.X,pier.Y,pier.Heading);
                var end=side ? pier.At(-pier.Pier.ServiceDistance,7*lot.LocalHalfX/8) : pier.Service;
                long dx=end.X-start.X,dy=end.Y-start.Y;
                int length=(int)Math.Sqrt(dx*dx+dy*dy);
                if(length==0 || length>=500000 || !map.MainlandAccess(pad,end.X,end.Y)) return null;
                int arms=0;
                bool previous=false;
                for(int step=0;step<length;step+=RidgeMap.ReliefPitch/2)
                {
                    int x=start.X+(int)(dx*step/length),y=start.Y+(int)(dy*step/length);
                    bool wet=(map.RiverWet(x,y) || map.Coast.Wet(x,y)) && !map.TidalSupport(x,y,out _);
                    if(wet && !previous) arms++;
                    previous=wet;
                }
                if(arms<(side ? 1 : 2) || !RidgeFleet.CanLaunch(map,pier,seat) || !RidgeSiting.FitsDock(map,lot) ||
                    !RidgeSiting.WorkFaces(map,lot).Contains(end) || RidgeConvoy.Clear(map,Hull.Worker,start.X,start.Y,end.X,end.Y) ||
                    RidgeConvoy.Clear(map,Hull.Worker,end.X,end.Y,start.X,start.Y)) return null;
                Require(map.Coast.TryDock(pier.X,pier.Y,out var dock,heading:pier.Heading) && dock.Service==pier.Service,
                    "Selected dock lost its exact bearing "+map.Code);
                Console.WriteLine($"CHECK {map.Code} inlet seat {seat} from {start} to {end} crosses {arms} wet arms directly");
                return end;
            }

            var (map,origin,crew,face)=Select();
            void Route((int X,int Y) a,(int X,int Y) b)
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
            if(origin!=crew) { Route(origin,crew); Route(crew,origin); }
            Route(crew,face);
            Route(face,crew);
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
        internal static IEnumerable<int> SurveyAccessSeeds => Enumerable.Range(671,16);

        internal static void SurveyAccess()
        {
            bool expansion=false;
            int reached=0,unavailable=0,incomplete=0;
            foreach(int seed in SurveyAccessSeeds)
            {
                var facts=SurveyAccessSeed(seed);
                expansion|=facts.Expansion;
                reached+=facts.Reached;
                unavailable+=facts.Unavailable;
                incomplete+=facts.Incomplete;
            }
            Require(expansion,"Survey sweep has lost its occupied-root expansion control");
            Require(reached>0,"No occupied routes to a public crossing across the control surveys");
            Console.WriteLine($"PASS 16 catchments, occupied openings and {reached} swept worker routes, " +
                $"{unavailable} unavailable, {incomplete} incomplete");
        }

        internal static (bool Expansion,int Reached,int Unavailable,int Incomplete) SurveyAccessSeed(int seed)
        {
            int index=seed-671;
            if((uint)index>=16) throw new ArgumentOutOfRangeException(nameof(seed));
            bool compact=index%2==1;
            int cover=2+index%3,districts=2+index%5;
            RidgeMap m;
            if(index==0) RidgeMap.CampusGrades=0;
            try
            {
                m=RidgeMap.Generate(seed,compact,cover).WithCapacity(districts);
                if(index==0) Require(RidgeMap.CampusGrades>0,"Workshop grading probe did not run");
            }
            finally { RidgeMap.CampusGrades=null; }
            Require(m.Height*1000==RidgeMap.BasinDepth+RidgeCoast.Reach && m.Top==RidgeMap.LowestY &&
                m.Bottom==MaxY && m.ShelfTop==MaxY-RidgeMap.BasinDepth,"survey depth");
            Require(m.Playable() && RidgeMap.TryBlueprint(m.Blueprint(),out var r) && SameOpeningSurvey(m,r),"public board");
            var field=m.ForDeployment();
            ApproachSweeps(field);
            bool expansion=FrontierAnchorage(field);
            var pair=field.PairedHomes(0);
            var west=RidgeHomestead.Opening(field,0,pair.First,RidgeConfig.Standard);
            var east=RidgeHomestead.Opening(field,1,pair.Second,RidgeConfig.Standard);
            Require(west.Allowed && east.Allowed,"No production crew opening "+m.Code);
            var occupied=field.WithSites(new[]{west.Site,east.Site});
            int reached=0,unavailable=0,incomplete=0;
            foreach(var home in new[]{west,east})
            {
                var worker=home.Crew[1];
                Require(RidgeConvoy.Fits(occupied,Hull.Worker,worker.X,worker.Y),
                    $"Crew opening obstructed {m.Code} {worker}");
                for(int span=0;span<m.PublicCount;span++)
                {
                    int x=m.SpanX(span),y=m.SpanY(span);
                    var leg=RidgeConvoy.PlanLeg(null,occupied,Hull.Worker,worker.X,worker.Y,x,y);
                    if(leg.Resolution==Battlefield.RouteResolution.Incomplete) { incomplete++; continue; }
                    if(leg.Resolution==Battlefield.RouteResolution.Unreachable) { unavailable++; continue; }
                    var route=leg.AsStack() ?? throw new InvalidOperationException($"Missing worker route {m.Code} {worker} -> {(x,y)}");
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
                    reached++;
                }
            }
            Scenario.ObserveOutcome("survey-access",new { Seed=seed, Board=m.Code, Survey=m.SurveyStamp,
                Expansion=expansion, Reached=reached, Unavailable=unavailable, Incomplete=incomplete, m.PublicCount },
                casePrefix:"REACH.DuelChecks.SurveyAccess.");
            return (expansion,reached,unavailable,incomplete);
        }

        // A dry, unoccupied apron alone does not prove access. These two
        // catchments exposed routes cut by an unharvested stand and a narrow
        // approach missed by both worker- and goal-centred sampling. Check
        // the public production path, including the loaded opening sites.
        private static void WorkerAccess()
        {
            int trips=0,contacts=0,remote=0;
            foreach(bool compact in new[]{false,true})
            {
                var source=RidgeMap.Generate(compact ? 119 : 68231,compact);
                var game=CrossingMatch(source,RidgeConfig.Standard);
                var deployment=game.Deployment!;
                var map=game.OccupiedFixtureGround;
                bool Route(int node,(int X,int Y) start,(int X,int Y) end)
                {
                    var turns=RidgeConvoy.Plan(map,Hull.Worker,start.X,start.Y,end.X,end.Y);
                    if(turns==null) return false;
                    var a=start;
                    foreach(var b in turns)
                    {
                        Require(RidgeConvoy.Clear(map,Hull.Worker,a.X,a.Y,b.X,b.Y) &&
                            !map.Blocked(b.X,b.Y),$"Obstructed pickup leg {map.Code} node {node} {a} -> {b}");
                        a=b;
                    }
                    Require(a==end,$"Wrong pickup {map.Code} node {node} {a} != {end}");
                    trips++;
                    return true;
                }
                // Exercise the assigned crew, pickup and return face on
                // the same private geology and fully occupied ground.
                var seats=Enumerable.Range(0,game.SeatCount).ToArray();
                foreach(int seat in seats)
                {
                    var home=deployment.Home(seat);
                    int node=HomeNode(deployment[seat].Pad);
                    Require(home.Hauler>0 && home.Hauler<=game.Config.StartingWorkers &&
                        Enumerable.Range(0,SlotCount).Any(slot=>map.PickupAt(node,slot)==home.Pickup) &&
                        Route(node,home.Crew[home.Hauler],home.Pickup) && Route(node,home.Pickup,home.Receiver),
                        $"No occupied opening round trip {map.Code} seat {seat} node {node}");
                }
                for(int node=0;node<map.DrySites;node++)
                {
                    if(!map.Active(game.Config,node)) continue;
                    for(int slot=0;slot<SlotCount;slot++)
                    {
                        var pickup=map.PickupAt(node,slot);
                        Require(RidgeConvoy.Fits(map,Hull.Worker,pickup.X,pickup.Y),
                            $"Obstructed pickup {map.Code} node {node} slot {slot} at {pickup}");
                        contacts++;
                    }
                    var end=map.PickupAt(node,0);
                    // A geological class is not a worker assignment. An
                    // unoccupied landmass can require deliberate transport.
                    var local=seats.Where(s=>map.MainlandAccess(deployment[s].Pad,end.X,end.Y)).ToArray();
                    if(local.Length==0) { remote++; continue; }
                    Require(local.Any(s=>Route(node,deployment.Home(s).Crew[1],end)),
                        $"No worker from a connected home reaches {map.Code} node {node} at {end}");
                }
            }
            Require(contacts>0 && trips>0,"No dry pickups tested");
            Console.WriteLine($"PASS {trips} worker routes, {contacts} contacts, {remote} outside settled regions");
        }

        // A physically open stand edge can fall between every sample on
        // the two-metre lattice. Exercise both approaches and the actual
        // scout and worker bodies. A rejected detour must never authorise
        // a straight crossing of an intervening obstacle.
        private static void NarrowPassage()
        {
            var map=PassageBoard(m=>m.PublicCount>0,"narrow passage",firstSeed:613).ForDeployment();
            var bank=map.Approach(Enumerable.Range(0,map.PublicCount)
                .OrderBy(i=>map.LaneClearance(i)).First(),1);
            var target=map.PickupAt(HomeNode(map.PairedHomes(0).Second),SlotCount/2);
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
            foreach (var family in TrailFamilies())
                Scenario.Probe(family.Test, family.ProbeTitle ?? family.Name);
        }

        private static void ObserveTrail(string predicate, object facts) =>
            Scenario.ObserveOutcome(predicate,facts,"TRAIL.DuelChecks.TrailChecks.");

        internal static IEnumerable<Checks.Family> TrailFamilies()
        {
            // Keep the unpartitioned owners and the original probe scopes.
            foreach (Action probe in new Action[] { BridgePermits, RecruitmentChecks, WildChecks, PlayerSpan, FreeTerrain })
                yield return Checks.Family.Probe(probe, $"DuelChecks.TrailChecks.{probe.Method.Name}")
                    with { ProbeTitle=probe.Method.Name };
            foreach (var family in NorthConvoyFamilies()) yield return family;
            foreach (var family in CrewThroughFamilies()) yield return family;
            yield return Checks.Family.Probe(ConvoyDecision, "DuelChecks.TrailChecks.ConvoyDecision")
                with { ProbeTitle=nameof(ConvoyDecision) };
        }
    }
}
