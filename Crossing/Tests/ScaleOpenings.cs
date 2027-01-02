#nullable enable
using System;
using System.Linq;
using System.Collections.Generic;
using System.IO;
using static Crossing.RidgeLayout;

namespace Crossing
{
    public sealed partial class RidgeMap
    {
        // Test public support at a hypothetical position without consulting
        // the match's mineral table or changing any placement.
        internal (int X,int Y)? OpportunityPickup(int node,int x,int y)
        {
            var chart=Survey;
            if(!chart.DepositFits(node,x,y,default)) return null;
            var kind=chart.DepositClass(node);
            return chart.SurveyPickup((kind.Seat,kind.Type,x,y),SlotCount/2,node);
        }
    }

    public static partial class DuelChecks
    {
        private static void CheckOpeningCrew(DuelView v,string label)
        {
            var home=RidgeHomestead.FoundingHQ(v,v.Seat)!;
            var map=v.Layout;
            Require(home!=null && home.Scale.PhysicalRevision==map.Scale.PhysicalRevision && map.FreePlacement &&
                v.Config.Digest==RidgeConfig.Standard.Digest && v.Config.Capacity==RidgeCapacity.InitialMobile,
                "New game did not deploy the active rules "+label);
            Require(v.Units.All(c=>c.Seat==v.Seat && c.Faction==v.Own) &&
                map.Structures.All(s=>s.Seat==v.Seat),"Opening privacy "+label);
            Require(v.Units.Length==2+v.Config.StartingWorkers+v.Config.StartingGuards,
                "Missing deployment units "+label);
            var site=new RidgeSite(home!);
            Require(site.LocalHalfX==RidgeScale.For(v.Own,Hull.Base).HalfX &&
                site.LocalHalfY==RidgeScale.For(v.Own,Hull.Base).HalfY &&
                site.Foundation(map).Supported,"HQ geometry or grade "+label);
            foreach(var c in v.Units)
            {
                if(!RidgeStats.Mobile(c.Kind)) continue;
                // The actual founding equipment is a wall even if an
                // automatic or manual deployment predicate missed it.
                bool Clear(RidgeSite lot)=>!RidgeDeployment.BlocksStart(lot,v.Own,c.Kind,c.X,c.Y,c.Heading);
                Require(Clear(site) && map.Supports.All(Clear) && v.Units.All(other=>other.Id==c.Id ||
                    !Duel.TargetOverlap(c.Kind,c.X,c.Y,other.Kind,other.X,other.Y,map.Scale)),
                    $"Crew clearance {c.Kind} #{c.Id} ({c.X},{c.Y}) {label}");
                Require(RidgeHomestead.CanPlaceCrew(v,c.Id,c.X,c.Y),
                    $"Overlap {c.Kind} #{c.Id} ({c.X},{c.Y}) {label}");
            }
        }

        // Compare both private rosters only in the independent test oracle.
        // Fog and terrain must not be what prevents a first-tick shot.
        private static void CheckFoundingRange(DuelView west,DuelView east)
        {
            foreach(var a in west.Units)
            foreach(var b in east.Units)
            {
                var gap=RidgeTargeting.Line(a,b).Square;
                long westRange=west.Config.Range(a.Kind),eastRange=east.Config.Range(b.Kind);
                Require((west.Config.Damage(a.Kind)==0 || gap>westRange*westRange) &&
                    (east.Config.Damage(b.Kind)==0 || gap>eastRange*eastRange),
                    $"{west.Layout.Code} hostile founding surfaces in range {a.Id}/{b.Id}");
            }
        }

        // These are live commands before either player commits.
        private static void FreeOpening(Duel d,int seat)
        {
            using var recording=Scenario.Record(d);
            var v=d.View(seat);
            var away=d.View(1-seat);
            var home=RidgeHomestead.FoundingHQ(v,seat)!;
            var original=v.Units.Single(c=>c.Kind==Hull.Lead);
            var hidden=SeatPacket(away);
            // The legal district is a property of the assigned home.
            // Probe every excluded public anchor, even when unoccupied.
            int rejected=0;
            foreach(int pad in v.Layout.Homelands)
            {
                var p=v.Layout.Pad(pad);
                if(v.Layout.InHomeland(v.HomePad,p.X,p.Y))continue;
                Require(!RidgeHomestead.Survey(v,p.X,p.Y).Allowed &&
                    !d.Apply(seat,new Directive(Maneuver.FoundHome,0,p.X,p.Y)) &&
                    !d.Apply(seat,new Directive(Maneuver.FoundHome,original.Id,p.X,p.Y,flags:OrderFlags.Exact)),
                    "An excluded district accepted a founding choice");
                rejected++;
            }
            Require(rejected>0,"Missing excluded founding control");
            Require(d.Tick==0 && SeatPacket(d.View(seat)).SequenceEqual(SeatPacket(v)) &&
                SeatPacket(d.View(1-seat)).SequenceEqual(hidden),"Refused deployment changed private state");

            // Choose another supported site in this homeland. Retain the
            // old lead's location as an independent, remote crew choice.
            int heading=seat==0 ? 137 : 2903;
            RidgeHomestead? plan=null;
            int step=RidgeHomestead.Radius;
            for(int radius=2*step;radius<=v.Layout.Margin && plan==null;radius+=step)
            for(int i=-radius;i<=radius && plan==null;i+=step)
            foreach(var p in new[]{(home.X+i,home.Y+radius),(home.X+i,home.Y-radius),
                (home.X+radius,home.Y+i),(home.X-radius,home.Y+i)})
            {
                var (x,y)=p;
                if(!v.Layout.InHomeland(v.HomePad,x,y)) continue;
                var probe=RidgeHomestead.Survey(v,x,y,heading);
                if(!probe.Allowed) continue;
                plan=probe;
                break;
            }
            if(plan==null) throw new Exception($"No alternative supported HQ for seat {seat} on {v.Layout.Code}");
            var site=plan.Site;
            Require(d.Apply(seat,new Directive(Maneuver.FoundHome,0,site.X,site.Y,heading)),
                "Free heading refused");
            var actor=RidgeHomestead.FoundingHQ(d.View(seat),seat)!;
            Require((actor.X,actor.Y,actor.Heading)==(site.X,site.Y,heading) && actor.Id==home.Id,
                "HQ was shifted or replaced");
            var active=d.View(seat);
            Require(RidgeHomestead.CanPlaceCrew(active,original.Id,original.X,original.Y) &&
                d.Apply(seat,new Directive(Maneuver.FoundHome,original.Id,original.X,original.Y,flags:OrderFlags.Exact)),
                "A remote independent lead deployment was refused");
            Require(!d.Apply(seat,new Directive(Maneuver.FoundHome,original.Id,site.X,site.Y,flags:OrderFlags.Exact)),
                "Crew inside the HQ");
            CheckFoundingRange(d.View(0),d.View(1));
            Require(SeatPacket(d.View(1-seat)).SequenceEqual(hidden) && d.Apply(seat,Ready) &&
                d.Apply(1-seat,Ready) && d.AllActiveSeatsReady && !d.View(seat).DeploymentConflict,
                "Independent deployments leaked or did not start");
            d.Step();
            var fork=RecordedMatch.Decode(recording.Capture().Encode());
            fork.Verify();
            var resumed=fork.Fork(1).View(seat);
            Require(RidgeHomestead.FoundingHQ(resumed,seat)!.Heading==heading &&
                resumed.Units.Any(c=>c.Id==original.Id && (c.X,c.Y)==(original.X,original.Y)),
                "Restore moved an exact deployment");
            CheckFirstLoads(d,1,$"manual seat {seat} on {v.Layout.Code}",seat);
        }

        private static bool SameApproach(RidgeMap map,(int X,int Y) a,(int X,int Y) b)=>
            RidgeConvoy.Clear(map,Hull.Worker,a.X,a.Y,b.X,b.Y) &&
            RidgeConvoy.Clear(map,Hull.Worker,b.X,b.Y,a.X,a.Y);

        // A lip or work face can lie between public flood samples.
        // Prefer a supported turn inland, then a clear flank. A rank is
        // only search order. An actual worker route is always required.
        private static int ShoreAccess(RidgeMap map,int pad,ShoreSite site,(int X,int Y) point)
        {
            if(map.MainlandAccess(pad,point.X,point.Y)) return 0;
            // A turning ramp can join a nearby switchback even if a
            // full pier-length ray ends in rock or water.
            for(int r=RidgeMap.AccessPitch;r<=site.Pier.ServiceDistance;r+=RidgeMap.AccessPitch)
                for(int side=-1;side<=1;side++)
                {
                    var end=site.At(-r,side*r);
                    int tx=point.X+end.X-site.X,ty=point.Y+end.Y-site.Y;
                    if(map.MainlandAccess(pad,tx,ty) &&
                        RidgeConvoy.Clear(map,Hull.Worker,point.X,point.Y,tx,ty)) return 1;
                }
            int reach=site.Pier.DryLength+site.Pier.WetLength;
            bool lane=false;
            for(int side=-1;side<=1;side++)
            {
                var end=site.At(-reach,side*reach);
                var q=(X:point.X+end.X-site.X,Y:point.Y+end.Y-site.Y);
                if(!RidgeConvoy.Clear(map,Hull.Worker,point.X,point.Y,q.X,q.Y)) continue;
                if(map.MainlandAccess(pad,q.X,q.Y)) return 1;
                lane=true;
            }
            for(int side=-1;side<=1;side+=2)
            {
                var end=site.At(0,side*reach);
                var q=(X:point.X+end.X-site.X,Y:point.Y+end.Y-site.Y);
                if(!RidgeConvoy.Clear(map,Hull.Worker,point.X,point.Y,q.X,q.Y)) continue;
                if(map.MainlandAccess(pad,q.X,q.Y)) return 1;
                lane=true;
            }
            return lane ? 2 : 3;
        }

        // Rank narrow oblique paths from the assigned public home.
        // Try a pier length in the shore frame, including half-slope rays.
        // A public flood point is only a waypoint hint. The seated route
        // and the actual orders must still clear each directed leg.
        private static (int X,int Y)? BoardingTurn(RidgeMap map,int pad,ShoreSite site,Hull hull)
        {
            var foot=site.Landing;
            if(map.MainlandAccess(pad,foot.X,foot.Y)) return foot;
            int run=site.Pier.DryLength+site.Pier.WetLength;
            for(int depth=RidgeMap.AccessPitch;depth<=run;depth+=RidgeMap.AccessPitch)
            for(int side=-2;side<=2;side++)
            {
                var q=site.At(-site.Step-depth,side*depth/2);
                if(map.MainlandAccess(pad,q.X,q.Y) &&
                    RidgeConvoy.Clear(map,hull,foot.X,foot.Y,q.X,q.Y) &&
                    RidgeConvoy.Clear(map,hull,q.X,q.Y,foot.X,foot.Y)) return q;
            }
            return null;
        }

        // A curved grade can miss the radial hints. On an unserved
        // frontage search the actual district cells on the local shelf.
        // Keep only swept connections as hints, never as route proofs.
        private static (ShoreSite Site,(int X,int Y)? Turn)[] BoardingLinks(RidgeMap map,int pad,
            IEnumerable<ShoreSite> sites,Hull hull)
        {
            var links=sites.Select(p=>(Site:p,Turn:BoardingTurn(map,pad,p,hull))).ToArray();
            if(links.Length==0 || links.Any(r=>r.Turn.HasValue)) return links;
            const int reach=RidgeCoast.Slope;
            int Cell(int n)=>(int)Math.Floor((double)n/reach);
            var index=map.MainlandSites(pad).ToLookup(q=>(Cell(q.X),Cell(q.Y)));
            for(int k=0;k<links.Length;k++)
            {
                var lip=links[k].Site.Landing;
                for(int i=Cell(lip.X-reach);i<=Cell(lip.X+reach) && !links[k].Turn.HasValue;i++)
                for(int j=Cell(lip.Y-reach);j<=Cell(lip.Y+reach) && !links[k].Turn.HasValue;j++)
                foreach(var q in index[(i,j)])
                {
                    long dx=q.X-lip.X,dy=q.Y-lip.Y;
                    if(dx*dx+dy*dy>(long)reach*reach ||
                        !RidgeConvoy.Clear(map,hull,lip.X,lip.Y,q.X,q.Y) ||
                        !RidgeConvoy.Clear(map,hull,q.X,q.Y,lip.X,lip.Y)) continue;
                    links[k].Turn=q;
                    break;
                }
            }
            return links;
        }

        private static bool BoardingRoom(RidgeMap map,ShoreSite dock,RidgeSite lot,ShoreSite site,
            (int X,int Y) turn,Hull hull)
        {
            var foot=site.Landing;
            var stop=site.LandingBerth;
            int wall=map.Scale.Wall(hull);
            return !RidgeFleet.InApproach(dock,stop.X,stop.Y) &&
                lot.Distance(stop.X,stop.Y)>map.Marine.HullRadius &&
                !lot.IntersectsPath(foot.X,foot.Y,turn.X,turn.Y,wall,wall,false);
        }

        // Both legs meet at this occupied worker's actual starting point.
        // A seated pier can obstruct a previously successful march. Reuse
        // waypoints only if every sweep still clears in the travel direction.
        private static Stack<(int X,int Y)>? SlipPaths(RidgeMap built,
            (int X,int Y) home,(int X,int Y) goal,Stack<(int X,int Y)>? prior)
        {
            bool Clear(Stack<(int X,int Y)> legs,bool reverse)
            {
                var p=home;
                foreach(var q in legs)
                {
                    if(reverse ? !RidgeConvoy.Clear(built,Hull.Worker,q.X,q.Y,p.X,p.Y) :
                        !RidgeConvoy.Clear(built,Hull.Worker,p.X,p.Y,q.X,q.Y)) return false;
                    p=q;
                }
                return p==goal;
            }
            var path=prior!=null && Clear(prior,false) ? prior :
                Duel.FieldRoute(home.X,home.Y,goal.X,goal.Y,built,Hull.Worker);
            if(path==null || path.Count==0 || path.Last()!=goal) return null;
            if(!Clear(path,true) &&
                Duel.FieldRoute(goal.X,goal.Y,home.X,home.Y,built,Hull.Worker)==null) return null;
            return path;
        }

        // A shared ramp is a single point of denial. Verify land access
        // through the actual settlement in both directions and the sailing
        // leg from each alternative launch with that pier in place.
        private static (ShoreSite Site,Stack<(int X,int Y)> Path)? ConnectedRamp(RidgeMap built,
            int seat,ShoreSite dock,(int X,int Y) home,(ShoreSite Site,int Rank)[] beaches,
            (ShoreSite Site,Stack<(int X,int Y)> Path)? prior,
            Func<(int X,int Y),Stack<(int X,int Y)>?> approach,bool trimmed,
            Stack<(int X,int Y)> service,bool localOnly)
        {
            var start=dock.Exit;
            bool SameRamp(ShoreSite beach)=>prior.HasValue && beach.Landing==prior.Value.Site.Landing;
            bool Fits(ShoreSite beach)
            {
                var berth=beach.LandingBerth;
                var foot=beach.Landing;
                return RidgeFleet.TryLanding(built,beach.X,beach.Y,out var lip) &&
                    RidgeConvoy.Fits(built,Hull.Worker,foot.X,foot.Y) &&
                    RidgeFleet.TryRamp(built,berth.X,berth.Y,out var reverse) &&
                    lip.Landing==foot && reverse.Landing==foot && reverse.Region==beach.Region &&
                    (reverse.X,reverse.Y)==(beach.X,beach.Y);
            }
            var ordered=beaches.OrderBy(p=>SameRamp(p.Site) ? -1 : p.Rank)
                .ThenBy(p=>Battlefield.Length(p.Site.X-home.X,p.Site.Y-home.Y)).Select(p=>p.Site);
            bool SharedBeach(ShoreSite a,ShoreSite b)
            {
                var x=a.LandingBerth;
                var y=b.LandingBerth;
                return SameApproach(built,a.Landing,b.Landing) &&
                    RidgeFleet.Clear(built,seat,x.X,x.Y,y.X,y.Y) &&
                    RidgeFleet.Clear(built,seat,y.X,y.Y,x.X,x.Y);
            }
            bool Sail(ShoreSite beach)
            {
                var berth=beach.LandingBerth;
                return RidgeFleet.Clear(built,seat,start.X,start.Y,berth.X,berth.Y) ||
                    RidgeFleet.Route(built,start.X,start.Y,berth.X,berth.Y,seat)!=null;
            }

            // A winding approach can pass the shore before reaching its
            // work face. Project actual turns and both clear pier flanks.
            // Use only exact ramp contacts and sweep the assembled walk
            // after seating. This is an ordinary waypoint, never a jump.
            int reach=dock.Pier.DryLength+dock.Pier.WetLength;
            var turns=service.ToArray();
            var options=beaches.Select(b=>b.Site).ToList();
            void Project((int X,int Y) p)
            {
                if(built.Coast.TryLanding(p.X,p.Y,out var site,reach))
                    options.Add(site);
            }
            foreach(var p in turns) Project(p);
            int side=dock.Pier.DockHalf+dock.Marine.StandOff;
            Project(dock.At(0,side));
            Project(dock.At(0,-side));
            foreach(var beach in options.DistinctBy(p=>p.Landing))
            {
                var foot=beach.Landing;
                for(int i=0;i<turns.Length;i++)
                {
                    var turn=turns[i];
                    if(Math.Abs(turn.X-foot.X)>reach || Math.Abs(turn.Y-foot.Y)>reach ||
                        !SameApproach(built,turn,foot)) continue;
                    if(!Fits(beach) || !Sail(beach)) break;
                    var legs=new Stack<(int X,int Y)>(turns.Take(i+1).Reverse());
                    if(turn!=foot) Battlefield.Append(null,legs,foot);
                    if(SlipPaths(built,home,foot,legs) is { } link) return (beach,link);
                }
            }
            if(localOnly) return null;
            var sampled=new List<ShoreSite>();
            foreach(var beach in ordered)
            {
                if(!Fits(beach) || sampled.Any(p=>SharedBeach(p,beach))) continue;
                sampled.Add(beach);
                var known=SameRamp(beach) ? prior?.Path : approach(beach.Landing);
                if(known==null && !trimmed) continue;
                var path=SlipPaths(built,home,beach.Landing,known);
                if(path!=null && Sail(beach)) return (beach,path);
            }
            return null;
        }

        // Alternative ports, each measured from the same occupied opening.
        // Rank surveyed connections first, but still admit winding routes.
        // Neither a survey label nor a point-sized route proves crew access.
        private static (int id,(int X,int Y)[] moves) HomeSlip(DuelView view,string label,int requiredBerths)
        {
            Require(requiredBerths>0,"No berth requested "+label);
            int id=RidgeHomestead.OpeningId(view.Seat,SlotCount-1);
            var unit=view.ReportedContact(id)!;
            Require(unit.Seat==view.Seat && unit.Kind==Hull.Worker,"Missing slip worker "+label);
            var field=view.Layout;
            var portals=field.ConvoyWalls(unit.Kind).Portals;
            bool Possible((int X,int Y) q)=>portals?.Disconnected(field,unit.X,unit.Y,q.X,q.Y)!=true;
            var landfalls=BoardingLinks(field,view.HomePad,field.Coast.Beaches(unit.X,unit.Y,false)
                .Where(p=>Possible(p.Landing) && RidgeConvoy.Fits(field,unit.Kind,p.Landing.X,p.Landing.Y)),unit.Kind);
            return SlipOffer(view,unit,label,requiredBerths,landfalls,Possible) ??
                throw new InvalidOperationException($"{label} seat={view.Seat} insufficient verified ports and ramps");
        }

        private static (int id,(int X,int Y)[] moves)? SlipOffer(DuelView view,Contact unit,
            string label,int requiredBerths,(ShoreSite Site,(int X,int Y)? Turn)[] landfalls,
            Func<(int X,int Y),bool> possible)
        {
            var field=view.Layout;
            var coast=field.Coast;
            int seat=view.Seat,home=view.HomePad;
            int id=unit.Id;
            var linked=landfalls.Where(p=>p.Turn.HasValue).ToArray();
            var beaches=landfalls.Select(p=>(p.Site,Rank:p.Turn.HasValue ? 0 :
                ShoreAccess(field,home,p.Site,p.Site.Landing))).ToArray();
            // Preserve each surveyed projection, but evaluate the union
            // from the occupied home. Adjacent stands on a detached pier
            // should not each trigger a world search before the next pier.
            var docks=coast.Beaches(unit.X,unit.Y,true);
            foreach(int pad in field.Homelands)
            {
                var anchor=field.Pad(pad);
                docks.AddRange(coast.Beaches(anchor.X,anchor.Y,true));
            }
            var offers=new List<(ShoreSite Dock,RidgeSite Lot,(int X,int Y) Point,int Rank,int Round,bool Clear)>();
            int fits=0,launches=0,faces=0,walks=0,returns=0;
            foreach(var dock in docks.DistinctBy(p=>(p.X,p.Y,p.Heading)))
            {
                var lot=RidgeSiting.Site(field,0,seat,Hull.Dock,dock.X,dock.Y,dock.Heading);
                if(!field.Fits(lot)) continue;
                fits++;
                if(!RidgeFleet.CanLaunch(field,dock,seat) ||
                    RidgeSiting.Probe(view,id,Hull.Dock,dock.X,dock.Y,dock.Heading).Length!=0) continue;
                launches++;
                bool clear=linked.Any(p=>BoardingRoom(field,dock,lot,p.Site,p.Turn!.Value,unit.Kind));
                int round=0;
                foreach(var offer in DockStations(field,dock,lot).Where(possible)
                    .Select(p=>(Point:p,Rank:ShoreAccess(field,home,dock,p))).OrderBy(o=>o.Rank))
                    offers.Add((dock,lot,offer.Point,offer.Rank,round++,clear));
            }
            (ShoreSite Site,Stack<(int X,int Y)> Path)? prior=null;
            var occupied=(unit.X,unit.Y);
            // The occupied settlement and hull are fixed for this call.
            // Price each independent boarding approach once on the opening
            // map. A seated dock can release roots. Retry there when it
            // does, and always validate positive walks on the actual pier.
            var approaches=new Dictionary<(int X,int Y),Stack<(int X,int Y)>?>();
            Stack<(int X,int Y)>? Approach((int X,int Y) lip)
            {
                if(approaches.TryGetValue(lip,out var saved)) return saved;
                var tie=linked.FirstOrDefault(p=>p.Site.Landing==lip).Turn;
                if(!tie.HasValue)
                    foreach(var entry in approaches)
                        if(entry.Value==null && SameApproach(field,entry.Key,lip)) return null;
                var path=Duel.FieldRoute(unit.X,unit.Y,lip.X,lip.Y,field,unit.Kind);
                if(path==null && tie is { } bend && bend!=lip)
                {
                    path=Duel.FieldRoute(unit.X,unit.Y,bend.X,bend.Y,field,unit.Kind);
                    if(path!=null) Battlefield.Append(null,path,lip);
                }
                return approaches[lip]=path;
            }
            var unavailable=new HashSet<(int X,int Y,int Heading)>();
            var roots=new HashSet<(int X,int Y)>();
            var lengths=new int[requiredBerths];
            var landings=new HashSet<(int X,int Y)>();
            var lots=new List<RidgeSite>();
            // A route can pass a potential garrison on any coast.
            // Avoid public alternatives equally, even unoccupied ones.
            int clearance=RidgeHomestead.Radius+view.Config.Reach(Hull.Patrol);
            var pads=field.Homelands.ToArray().Where(pad=>pad!=home).Select(pad=>field.Pad(pad)).ToArray();
            var avoid=pads.Select(p=>(p.X-clearance,p.Y-clearance,p.X+clearance,p.Y+clearance)).ToList();
            var moves=Array.Empty<(int X,int Y)>();
            // Test a representative of each mutually reachable approach.
            // Failure here means too few verified options, not impossibility.
            var failed=new List<(int X,int Y)>();
            var ordered=offers.OrderBy(o=>o.Rank).ThenByDescending(o=>o.Clear).ThenBy(o=>o.Round)
                .ThenBy(o=>Battlefield.Length(unit.X-o.Point.X,unit.Y-o.Point.Y));
            Console.WriteLine($"SLIP OPTIONS {label} seat={seat} launches={launches} faces={offers.Count} mainland={offers.Count(o=>o.Rank==0)} ramps={beaches.Length} linked={linked.Length} clearFaces={offers.Count(o=>o.Clear)}");
            foreach(var (dock,lot,point,rank,_,_) in ordered)
            {
                var pier=(dock.X,dock.Y,dock.Heading);
                if(lots.Any(other=>other.Overlaps(lot)) ||
                    failed.Any(p=>SameApproach(field,p,point))) continue;
                int slot=lots.Count;
                string at=$"{label} seat={seat} slip={slot}";
                faces++;
                var path=Duel.FieldRoute(unit.X,unit.Y,point.X,point.Y,field,unit.Kind);
                bool NearOutpost((int X,int Y) p)=>pads.Any(q=>
                    Math.Max(Math.Abs(p.X-q.X),Math.Abs(p.Y-q.Y))<=clearance+RidgeHomestead.Radius);
                if(path==null || path.Any(NearOutpost))
                    path=RidgeConvoy.Plan(field,unit.Kind,unit.X,unit.Y,point.X,point.Y,avoid) ?? path;
                if(path==null) { failed.Add(point); continue; }
                walks++;
                var built=field.WithSites(field.Structures.Append(lot).ToArray(),field.Supports);
                Require(RidgeSiting.TryShore(built,lot,out var lip) && lip.Region==dock.Region &&
                    lip.Exit==dock.Exit && RidgeFleet.CanLaunch(built,dock,seat) &&
                    !RidgeFleet.CanLaunch(built,dock,1-seat) && !built.Fits(lot),
                    at+" unsupported launch or occupied slip accepted");
                if(!RidgeConvoy.Fits(built,unit.Kind,point.X,point.Y) ||
                    SlipPaths(built,occupied,point,path) is not { } service) continue;
                returns++;
                roots.Clear();
                field.TrimRoots(lot,roots);
                if(returns==1)
                    Console.WriteLine($"SLIP FIRST {at} face={point.X}/{point.Y} faces={faces} trims={roots.Count}");
                var ramp=ConnectedRamp(built,seat,dock,occupied,beaches,prior,Approach,roots.Count>0,
                    service,unavailable.Contains(pier));
                if(!ramp.HasValue)
                {
                    // Retry a different final walk, not the same pier's
                    // complete set of independent departure points.
                    if(unavailable.Add(pier) && unavailable.Count==1)
                        Console.WriteLine($"SLIP NO RAMP {at} walks={approaches.Count} reached={approaches.Count(p=>p.Value!=null)}");
                    continue;
                }
                // SlipPaths already proved the outward and return sweeps
                // from this occupied home. The coarse flood is only a hint.
                prior=ramp;
                Require(path.Count>0 && path.Last()==point,at+" route endpoint");
                lengths[slot]=checked((int)Math.Ceiling(RidgeStanding.RouteLength(unit.X,unit.Y,path)));
                // Exercise each alternative with a real founding crew.
                // Multiple slips can depend on the same boarding point.
                if(slot==home%requiredBerths)
                {
                    // Follow the public detour at the turns nearest the
                    // potential garrisons. Use ordinary orders between them.
                    moves=path.Where(p=>p==point || NearOutpost(p)).ToArray();
                }
                if(!built.OpenMask.IsEmpty && !field.MainlandAccess(home,point.X,point.Y))
                {
                    var cut=built.WithGround(default,-1,0,built.ClearedMask);
                    bool route=Duel.FieldRoute(unit.X,unit.Y,point.X,point.Y,cut,unit.Kind)!=null;
                    Console.WriteLine($"SLIP DETOUR {at} home={home} coast={dock.Region} decks={built.OpenMask} routeAfterLoss={route}");
                }
                landings.Add(ramp.Value.Site.Landing);
                lots.Add(lot);
                Console.WriteLine($"SLIP {at} coast={dock.Region} dock={dock.X}/{dock.Y} face={point.X}/{point.Y} "+
                    $"centre={point==dock.Service} ramp={ramp.Value.Site.X}/{ramp.Value.Site.Y} mm={lengths[slot]} "+
                    $"rampMM={Math.Ceiling(RidgeStanding.RouteLength(unit.X,unit.Y,ramp.Value.Path))} "+
                    $"rank={rank} faces={faces} boardingSearches={approaches.Count}");
                if(lots.Count==lengths.Length) break;
            }
            if(lots.Count!=lengths.Length)
            {
                Console.WriteLine($"SLIP INSUFFICIENT {label} seat={seat} home={home} slips={lots.Count} fit={fits} legal launch={launches} "+
                    $"worker faces={faces} approaches={walks} returns={returns} piersWithoutRamp={unavailable.Count} "+
                    $"boardingSearches={approaches.Count} reached={approaches.Count(p=>p.Value!=null)}");
                return null;
            }
            Console.WriteLine($"SLIPS {label} seat={seat} home={home} worker={unit.X}/{unit.Y} "+
                $"berths={lots.Count} boardingPoints={landings.Count} sharedPoint={landings.Count<lots.Count} "+
                $"distances={string.Join(",",lengths)}");
            return (id,moves);
        }

        private static void CheckHomeSurvey(RidgeMap survey,string label)
        {
            Require(RidgeMap.TryBlueprint(survey.Blueprint(),out var round) && survey.Playable() &&
                round.Playable() && round.SameSurvey(survey),$"{label} public crossings, placements or survey round trip");
            Require(survey.Homelands.SequenceEqual(round.Homelands) && survey.PairedDrawCount>0 &&
                survey.PairedDrawCount==round.PairedDrawCount,label+" homelands changed on reload");
            foreach(int pad in survey.Homelands)
            {
                var p=survey.Pad(pad);
                var node=survey.Site(HomeNode(pad));
                Require(survey.AcceptsHome(pad) && node.Type==0 && node==round.Site(HomeNode(pad)) &&
                    survey.Coast.Dry(node.X,node.Y,0,0) && !survey.TidalBank(node.X,node.Y) &&
                    survey.Grade(p.X,p.Y)==round.Grade(p.X,p.Y),$"{label} home anchor {pad}");
            }
            long sight=RidgeConfig.Standard.Sight(Hull.Scout);
            for(int draw=0;draw<survey.PairedDrawCount;draw++)
            {
                var pair=survey.PairedHomes(draw);
                var p=survey.Pad(pair.First);
                var q=survey.Pad(pair.Second);
                long dx=(long)p.X-q.X,dy=(long)p.Y-q.Y;
                Require(round.PairedHomes(draw)==pair && survey.AcceptsHome(pair.First) &&
                    survey.AcceptsHome(pair.Second) && dx*dx+dy*dy>sight*sight,
                    $"{label} invalid or exposed opening draw {draw}, homes {pair}");
            }
        }

        // Keep the sea walk independent. On the joined run the walking
        // worker occupied the nominal tower site at the first delivery.
        private static void WalkSlips(Duel game,RidgeMap survey,string label,int requiredBerths,
            Dictionary<string,Lazy<(int id,(int X,int Y)[] moves)>> plans,
            (int X,int Y)[]? originalFirstTurns=null)
        {
            var seats=Enumerable.Range(0,game.SeatCount).ToArray();
            foreach(int seat in seats) Require(game.Apply(seat,Ready),"Sea readiness "+label);
            Require(game.AllActiveSeatsReady,"Opening conflict "+label);
            foreach(int seat in seats) Order(game,seat,Maneuver.Found,0,(int)WorksAction.Commission);
            // Only the private planning proof is reusable. Its complete
            // seat report must match within this one immutable survey.
            // Every paired deployment still plays both marches to arrival.
            (int id,(int X,int Y)[] moves) Plan(int seat)
            {
                var view=game.View(seat);
                var key=Convert.ToBase64String(ObservationBytes(view));
                // Cache either conclusion, including an actionable refusal.
                // A different occupied layout must receive its own proof.
                if(!plans.TryGetValue(key,out var ready))
                    plans[key]=ready=new Lazy<(int,(int,int)[])>(()=>HomeSlip(view,label,requiredBerths));
                return ready.Value;
            }
            var jobs=seats.Select(Plan).ToArray();
            if(originalFirstTurns!=null)
                Require(jobs.Select(job=>job.moves[0]).SequenceEqual(originalFirstTurns),
                    "The restored slip walk changed its first legal turns.");
            var homes=seats.Select(i=>Actor(game,i,jobs[i].id)).Select(c=>(c.X,c.Y)).ToArray();
            var targets=jobs.Select(job=>job.moves[^1]).ToArray();
            bool shared=Duel.TargetOverlap(Hull.Worker,targets[0].X,targets[0].Y,
                Hull.Worker,targets[1].X,targets[1].Y,survey.Scale);
            void March(int seat,(int X,int Y) p)
            {
                var id=jobs[seat].id;
                Scenario.Order(game,seat,new Directive(Maneuver.March,id,p.X,p.Y,flags:OrderFlags.Direct|OrderFlags.Exact));
                OrderedTravelTicks(game,seat,id,p);
            }
            using var timing=Scenario.TimedGameplay(game,"walk",casePrefix:"SCALE_OPENING.OpeningDeliveries.");
            using var scaleTiming=Scenario.TimedGameplay(game,"walk",casePrefix:"SCALE.OpeningDeliveries.");
            int budget=0;
            var step=new int[seats.Length];
            foreach(int seat in seats)
            {
                var view=game.View(seat);
                budget=Math.Max(budget,(survey.Width+survey.Height)*1000*Rate/view.Config.Speed(Hull.Worker,view.Own));
                March(seat,jobs[seat].moves[0]);
            }
            int left=seats.Length,returning=-1;
            while((left>0 || returning>=0) && game.Tick<budget)
            {
                game.Step();
                foreach(int seat in seats)
                {
                    var (id,moves)=jobs[seat];
                    if(step[seat]==moves.Length && seat!=returning) continue;
                    var u=Actor(game,seat,id);
                    if(u.Health!=u.Maximum)
                        throw Scenario.Timeout(game,$"Uncontested slip {label} seat={seat} at {u.X}/{u.Y}");
                    if(seat==returning)
                    {
                        if(At(u,homes[seat]))
                        {
                            returning=-1;
                            Console.WriteLine($"VACATED {label} seat={seat} home={game.Tick}@{u.X}/{u.Y}");
                        }
                        continue;
                    }
                    var p=moves[step[seat]];
                    if(!At(u,p)) continue;
                    if(++step[seat]<moves.Length) { March(seat,moves[step[seat]]); continue; }
                    var view=game.View(seat);
                    Require(view.ReportedContact(id) is Contact c && c.Seat==seat &&
                        At(c,p) && RidgeVision.Current(view,p.X,p.Y) && game.SurveyedNorth(seat,p.X,p.Y),
                        $"Slip walk {label} seat={seat} report disagrees with host");
                    left--;
                    Console.WriteLine($"WALK {label} seat={seat} slip={game.Tick}@{p.X}/{p.Y} orders={moves.Length} shared={shared}");
                    // A shared face is a single point of denial. Vacate it
                    // with an actual return march so both claims are tested.
                    if(shared && left>0) { returning=seat; March(seat,homes[seat]); }
                }
            }
            foreach(int seat in seats)
            {
                var (id,moves)=jobs[seat];
                if(step[seat]==moves.Length && seat!=returning) continue;
                var u=Actor(game,seat,id);
                var target=returning==seat ? homes[seat] : moves[step[seat]];
                throw Scenario.Timeout(game,$"Slip walk {label} seat={seat} stopped {u.X}/{u.Y}, " +
                    $"expected {target} order {step[seat]}/{moves.Length} state {u.State}/{u.Standby}");
            }
        }

        private static void SurveyHeader(RidgeMap survey,int seed,bool compact)
        {
            string label=$"seed={seed} compact={compact} code={survey.Code}";
            var failures=new List<Exception>();
            try
            {
                Require(RidgeMap.TryRollBoard(seed,compact,survey.CoverCount,null,out var fresh) &&
                    fresh.SameSurvey(survey),$"Seed {seed} compact={compact} rerolled {survey.Code} to {fresh?.Code ?? "no survey"}");
            }
            catch(Exception error) { failures.Add(error); }
            try { CheckHomeSurvey(survey,label); }
            catch(Exception error) { failures.Add(error); }
            if(failures.Count!=0) throw new AggregateException(failures);
            ReportOpeningSurvey(survey,seed,compact);
        }

        private static void ReportOpeningSurvey(RidgeMap survey,int seed,bool compact)
        {
            // Draw membership comes from the checked survey, independently
            // of how many jobs the scheduler enumerated or returned.
            Console.WriteLine($"OPENING SURVEY board={BoardLabel(seed,compact)} draws={survey.PairedDrawCount} " +
                $"survey={survey.SurveyStamp:X16} scale={survey.Scale.PhysicalRevision} " +
                $"capacity={survey.Scale.Profile.Identity} rules={RidgeConfig.Standard.Digest}");
        }

        // Search all sides of this occupied settlement. For the escrow
        // regression, brush the patrol's movement envelope exactly without
        // touching its body. A vacated or unreachable lot cannot witness it.
        private static (int X,int Y)? OpportunityTower(DuelView v,Contact hq,int builder,
            Contact? patrol,out (int X,int Y) stand)
        {
            stand=default;
            var map=v.Layout;
            var worker=v.ReportedContact(builder)!;
            const int pitch=RidgeMap.ReliefPitch;
            IEnumerable<(int X,int Y)> Lots()
            {
                for(int r=pitch;r<=2*RidgeHomestead.Radius;r+=pitch)
                for(int i=-r;i<r;i+=pitch)
                {
                    yield return (hq.X+i,hq.Y+r);
                    yield return (hq.X-i,hq.Y-r);
                    yield return (hq.X+r,hq.Y-i);
                    yield return (hq.X-r,hq.Y+i);
                }
            }
            // The first compass point can send the builder through the
            // occupied loading queue. Prefer a short move to a free face
            // from this actual worker. Keep the paid patrol hold separate.
            var lots=Lots();
            if(patrol==null) lots=lots.OrderBy(p=>Battlefield.Length(p.X-worker.X,p.Y-worker.Y));
            foreach(var p in lots)
            {
                var (x,y)=p;
                var site=RidgeSiting.Site(map,0,v.Seat,Hull.Tower,x,y);
                if(RidgeSiting.Probe(v,builder,Hull.Tower,x,y).Length!=0 || RidgeSiting.InUse(v,site,builder)) continue;
                // A vacancy between deliveries is not a free lot. Keep
                // the current loading run open after the tower seats.
                if(v.Units.Any(c=>c.Seat==v.Seat && c.Kind==Hull.Worker && (c.State is Work.Gather or Work.Return) &&
                    site.IntersectsPath(c.X,c.Y,c.TargetX,c.TargetY,map.Scale.Wall(c.Kind),map.Scale.Wall(c.Kind),false))) continue;
                if(!RidgeSiting.WorkFaces(map,site).Any(f=>
                        !v.Units.Any(c=>c.Id!=builder && Duel.TargetOverlap(worker.Kind,f.X,f.Y,c.Kind,c.X,c.Y,map.Scale)) &&
                        Duel.FieldRoute(worker.X,worker.Y,f.X,f.Y,map,worker.Kind)!=null)) continue;
                if(patrol==null) return p;
                int wall=map.Scale.Wall(patrol.Kind);
                int dx=site.HalfX+wall,dy=site.HalfY+wall;
                foreach(var point in new[]{(x,y+dy),(x,y-dy),(x+dx,y),(x-dx,y)})
                {
                    var (px,py)=point;
                    if(Duel.IndustryOverlap(site,v.Own,patrol.Kind,px,py,patrol.Heading) ||
                        !RidgeHomestead.CanPlaceCrew(v,patrol.Id,px,py)) continue;
                    stand=point;
                    return p;
                }
            }
            return null;
        }

        private sealed record CrossingOpportunity((int X,int Y) Tower,
            List<(int seat,int id,string name,(int X,int Y) target)> Lanes,int[] Prospects,int[] ExpectedAlloy);

        private static bool TryOpportunityLanes(DuelView v,
            List<(int seat,int id,string name,(int X,int Y) target)> lanes,out int prospect,out string refusal)
        {
            int seat=v.Seat;
            var m=v.Layout;
            prospect=-1;
            var patrols=v.Units.Where(u=>u.Kind==Hull.Patrol && u.Seat==seat).OrderBy(u=>u.Id).ToArray();
            if(patrols.Length<3)
            {
                refusal="fewer than three opening Patrols";
                return false;
            }
            bool CanVisit(Contact unit,(int X,int Y) p)=>RidgeConvoy.Fits(m,unit.Kind,p.X,p.Y) &&
                (At(unit,p) || Duel.FieldRoute(unit.X,unit.Y,p.X,p.Y,m,unit.Kind)!=null);

            // Price each real approach from the occupied start, with
            // either landing eligible. A public deck is not guaranteed.
            var openings=Enumerable.Range(0,m.SpanCount).Where(i=>m.PublicSpan(i) && m.Open(i))
                .SelectMany(i=>new[]{(Id:i,Point:m.Approach(i,0)),(Id:i,Point:m.Approach(i,1))})
                .ToArray();
            var selected=new HashSet<int>();
            var targets=new HashSet<(int X,int Y)>();
            foreach(var patrol in patrols.Take(2))
            {
                bool Usable((int X,int Y) p)=>!targets.Contains(p) && !At(patrol,p) &&
                    CanVisit(patrol,p);
                var linked=openings.Where(a=>!selected.Contains(a.Id))
                    .OrderBy(a=>Battlefield.Length(patrol.X-a.Point.X,patrol.Y-a.Point.Y))
                    .Where(a=>Usable(a.Point)).Take(1).ToArray();
                if(linked.Length>0)
                {
                    var end=linked[0];
                    targets.Add(end.Point);
                    selected.Add(end.Id);
                    lanes.Add((seat,patrol.Id,$"deck-{end.Id}",end.Point));
                    continue;
                }
                // Explore another inland approach when no additional
                // opening is usable. Keep this distinct in the receipt.
                var inland=m.MainlandSites(v.HomePad)
                    .Where(p=>!RidgeVision.Current(v,p.X,p.Y) && Usable(p))
                    .Select(p=>((int X,int Y)?)p).FirstOrDefault();
                if(inland is not { } point)
                {
                    refusal=$"Patrol {patrol.Id} has no further crossing or unseen inland approach";
                    return false;
                }
                targets.Add(point);
                lanes.Add((seat,patrol.Id,"inland",point));
            }
            // Start with an unseen alloy indication. No exact resource
            // location is available until the patrol actually surveys it.
            var prospectsHere=Enumerable.Range(0,m.DrySites)
                .Where(i=>v.TryProspect(i,out _) && !v.KnownSeam(i) && m.DepositClass(i).Type==3)
                .Select(i=>(Id:i,Goal:Duel.ChartTarget(v,i))).Where(p=>p.Goal.HasValue)
                .Select(p=>(p.Id,Goal:p.Goal!.Value))
                .Where(p=>!targets.Contains(p.Goal) && !RidgeVision.Current(v,p.Goal.X,p.Goal.Y))
                .OrderByDescending(p=>m.Grade(p.Goal.X,p.Goal.Y))
                .ThenBy(p=>Battlefield.Length(patrols[2].X-p.Goal.X,patrols[2].Y-p.Goal.Y));
            var reachable=prospectsHere.Where(p=>CanVisit(patrols[2],p.Goal)).Take(1).ToArray();
            if(reachable.Length==0)
            {
                refusal=$"Patrol {patrols[2].Id} has no verified route to an unseen alloy indication";
                return false;
            }
            var high=reachable[0];
            prospect=high.Id;
            lanes.Add((seat,patrols[2].Id,"prospect",high.Goal));
            refusal="";
            return true;
        }

        private static Contact[] OpportunityTraffic(DuelView view,Contact patrol) =>
            view.Units.Where(u=>u.Id!=patrol.Id && u.Health>0 && RidgeStats.Mobile(u.Kind) &&
                !RidgeStats.Marine(u.Kind)).ToArray();

        private static bool OpportunityOccupied(DuelView view,Contact patrol,Contact[] traffic,(int X,int Y) point) =>
            traffic.Any(u=>Duel.TargetOverlap(patrol.Kind,point.X,point.Y,u.Kind,u.X,u.Y,view.Layout.Scale) ||
                u.HasOwnerFacts && u.State==Work.Move &&
                Duel.TargetOverlap(patrol.Kind,point.X,point.Y,u.Kind,u.TargetX,u.TargetY,view.Layout.Scale));

        private static (int Node,(int X,int Y) Point)? OtherHighOpportunity(DuelView view,Contact patrol,
            HashSet<int> tried)
        {
            var map=view.Layout;
            var traffic=OpportunityTraffic(view,patrol);
            var sensor=RidgeAdvance.Observe(view,patrol);
            const int half=DuelView.ProspectHalfWidth,pitch=2*RidgeExploration.Cell;
            var cells=Enumerable.Range(0,2*half/pitch);
            var local=map.Homelands.ToArray().Where(pad=>map.MainlandAccess(pad,patrol.X,patrol.Y)).ToArray();
            bool Local((int X,int Y) p)=>local.Any(pad=>map.MainlandAccess(pad,p.X,p.Y));
            var plans=new List<(int Id,(int X,int Y) Point,bool Local,double Service,double Coverage,int Grade,double Distance)>();
            for(int node=0;node<map.DrySites;node++)
            {
                if(tried.Contains(node) || view.KnownSeam(node) || map.DepositClass(node).Type!=3 ||
                    !view.TryProspect(node,out var area)) continue;
                var points=(from row in cells from col in cells
                    let p=(X:area.X-half+1+pitch/2+col*pitch,Y:area.Y-half+1+pitch/2+row*pitch)
                    where map.Contains(p.X,p.Y) && view.ProspectArea(p.X,p.Y)==area
                    select p).ToArray();
                var placements=points.Select(p=>(Point:p,Face:map.OpportunityPickup(node,p.X,p.Y)))
                    .Where(q=>q.Face.HasValue).Select(q=>
                    {
                        var face=q.Face!.Value;
                        return (q.Point,Face:face,Served:map.Grade(face.X,face.Y)>=RidgeMap.ShelfRise &&
                            RidgeConvoy.Fits(map,patrol.Kind,face.X,face.Y));
                    }).ToArray();
                if(placements.Length==0 || !placements.Any(q=>q.Served)) continue;
                double service=(double)placements.Count(q=>q.Served && Local(q.Face))/placements.Length;
                var outlook=(from p in points.Concat(placements.Where(q=>q.Served).Select(q=>q.Face)).Distinct()
                    let grade=map.SupportGrade(p.X,p.Y)
                    where grade>=RidgeMap.ShelfRise &&
                        !OpportunityOccupied(view,patrol,traffic,p) && RidgeConvoy.Fits(map,patrol.Kind,p.X,p.Y)
                    let eye=new RidgeVision.Source(patrol.Id,p.X,p.Y,sensor)
                    let coverage=(double)placements.Count(q=>q.Served && eye.Covers(view,q.Point.X,q.Point.Y))/placements.Length
                    where coverage>0
                    let present=Local(p)
                    let distance=Battlefield.Length(p.X-patrol.X,p.Y-patrol.Y)
                    orderby present descending, coverage descending, grade descending, distance
                    select (Id:node,Point:p,Local:present,Service:service,Coverage:coverage,Grade:grade,Distance:distance)).Take(1);
                plans.AddRange(outlook);
            }
            (int Node,(int X,int Y) Point)? best=null;
            double shortest=double.PositiveInfinity;
            foreach(var plan in plans.OrderByDescending(p=>p.Local).ThenByDescending(p=>p.Service)
                .ThenByDescending(p=>p.Coverage).ThenBy(p=>p.Distance).ThenByDescending(p=>p.Grade).Take(3))
            {
                if(plan.Distance>=shortest) continue;
                var p=plan.Point;
                double length=plan.Distance;
                if(!At(patrol,p) && !RidgeConvoy.Clear(map,patrol.Kind,patrol.X,patrol.Y,p.X,p.Y))
                {
                    var route=Duel.FieldRoute(patrol.X,patrol.Y,p.X,p.Y,map,patrol.Kind);
                    if(route==null) continue;
                    length=RidgeStanding.RouteLength(patrol.X,patrol.Y,route);
                }
                if(length>=shortest) continue;
                shortest=length;
                best=(plan.Id,p);
            }
            return best;
        }

        private static (int X,int Y)? NextOpportunitySurvey(DuelView view,Contact patrol,int node,
            HashSet<(int X,int Y)> visited,HashSet<(int X,int Y)> observed,Queue<(int X,int Y)> route,
            HashSet<(int X,int Y)> refused,Dictionary<(int X,int Y),Battlefield.RouteResolution> upland,
            bool allowDistantRoad)
        {
            if(!view.TryProspect(node,out var area)) return null;
            var map=view.Layout;
            const int cell=RidgeExploration.Cell,half=DuelView.ProspectHalfWidth;
            var traffic=OpportunityTraffic(view,patrol);
            (bool East,bool North) Quarter((int X,int Y) p) => (p.X>=area.X,p.Y>=area.Y);
            var surveyedQuarters=visited.Select(Quarter).ToHashSet();
            // Interior tiles are [center-half+1, center+half]. At a clipped
            // boundary, keep only points owned by the map's actual public tile.
            IEnumerable<(int X,int Y)> Grid(int pitch,int fringe)
            {
                var samples=Enumerable.Range(-fringe,2*half/pitch+2*fringe);
                return from row in samples
                       from column in samples
                       let point=(X:area.X-half+1+pitch/2+column*pitch,Y:area.Y-half+1+pitch/2+row*pitch)
                       where map.Contains(point.X,point.Y)
                       select point;
            }
            double Distance((int X,int Y) p) => Battlefield.Length(p.X-patrol.X,p.Y-patrol.Y);
            bool InTile((int X,int Y) p) => view.ProspectArea(p.X,p.Y)==area;
            bool Available((int X,int Y) p) => !visited.Contains(p) && !refused.Contains(p) &&
                !OpportunityOccupied(view,patrol,traffic,p);
            bool Clear((int X,int Y) from,(int X,int Y) to) =>
                !traffic.Any(u=>RidgeFleet.Obstructs(u.X,u.Y,from.X,from.Y,to.X,to.Y,map.Scale.Gap(patrol.Kind,u.Kind))) &&
                RidgeConvoy.Clear(map,patrol.Kind,from.X,from.Y,to.X,to.Y);
            var origin=(patrol.X,patrol.Y);
            bool Direct((int X,int Y) p) => Clear(origin,p);

            // A reached cell and a patch searched by the Patrol's optics are
            // distinct. Find an actual lookout over a different part of the
            // same indication, even if it requires stepping around its edge.
            var sensor=RidgeAdvance.Observe(view,patrol);
            var eye=new RidgeVision.Source(patrol.Id,patrol.X,patrol.Y,sensor);
            var missing=Grid(cell,0).Where(InTile).Where(p=>!observed.Contains(p)).ToArray();
            foreach(var p in missing)
                if(eye.Covers(view,p.X,p.Y)) observed.Add(p);
            missing=missing.Where(p=>!observed.Contains(p)).ToArray();
            RidgeVision.Source Lookout((int X,int Y) p) => new(patrol.Id,p.X,p.Y,sensor);
            if(route.Count>0)
            {
                if(Direct(route.Peek())) return route.Dequeue();
                route.Clear();
            }
            if(missing.Length>0)
            {
                var lookouts=Grid(4*cell,2).Where(p=>Available(p) && RidgeConvoy.Fits(map,patrol.Kind,p.X,p.Y))
                    .Select(p=>(Point:p,Eye:Lookout(p)))
                    .Select(p=>(p.Point,Gain:missing.Count(q=>p.Eye.Covers(view,q.X,q.Y)))).Where(p=>p.Gain>0)
                    .OrderByDescending(p=>p.Gain).ThenBy(p=>Distance(p.Point)).ToArray();
                foreach(var lookout in lookouts)
                    if(Direct(lookout.Point)) return lookout.Point;
                // Search connected stands with bounded, hull-clear steps.
                // A lookout can require a detour around the escarpment and
                // a narrow approach can fall between the coarse samples.
                var steps=new[]{(cell,0),(-cell,0),(0,cell),(0,-cell),
                    (cell,cell),(cell,-cell),(-cell,cell),(-cell,-cell)};
                var pending=new Queue<(int X,int Y)>();
                var previous=new Dictionary<(int X,int Y),(int X,int Y)> { [origin]=origin };
                pending.Enqueue(origin);
                const int reach=4*half;
                while(pending.TryDequeue(out var from))
                {
                    var lookout=Lookout(from);
                    if(from!=origin && Available(from) && missing.Any(p=>lookout.Covers(view,p.X,p.Y)))
                    {
                        var turns=new Stack<(int X,int Y)>();
                        for(var p=from;p!=origin;p=previous[p]) turns.Push(p);
                        var start=origin;
                        var end=turns.Pop();
                        while(turns.TryPop(out var p))
                        {
                            if(!Clear(start,p)) { route.Enqueue(end); start=end; }
                            end=p;
                        }
                        route.Enqueue(end);
                        return route.Dequeue();
                    }
                    foreach(var (dx,dy) in steps)
                    {
                        var next=(X:from.X+dx,Y:from.Y+dy);
                        if(Math.Abs(next.X-area.X)>reach || Math.Abs(next.Y-area.Y)>reach ||
                            !map.Contains(next.X,next.Y) || refused.Contains(next) ||
                            previous.ContainsKey(next) || !Clear(from,next)) continue;
                        previous.Add(next,from);
                        pending.Enqueue(next);
                    }
                }

                if(!allowDistantRoad) return null;
                // A nearby lower bench can be physically separated from the
                // mineral shelf. Use public relief to choose a high lookout,
                // then let the ordinary directed resolver find an approach
                // beyond the local search window. Keep attempts per Patrol
                // bounded and distinguish incomplete work from no route.
                const int roadLimit=3;
                var upper=missing.OrderByDescending(p=>map.SupportGrade(p.X,p.Y)).Take(16).ToArray();
                int shelf=map.SupportGrade(upper[0].X,upper[0].Y);
                var roads=Grid(cell,6).Where(p=>Available(p) && !upland.ContainsKey(p) &&
                        map.SupportGrade(p.X,p.Y)>=shelf-RidgeMap.ShelfRise &&
                        RidgeConvoy.Fits(map,patrol.Kind,p.X,p.Y))
                    .Select(p=>(Point:p,Eye:Lookout(p)))
                    .Select(p=>(p.Point,Gain:upper.Count(q=>p.Eye.Covers(view,q.X,q.Y))))
                    .Where(p=>p.Gain>0)
                    .OrderByDescending(p=>map.MainlandAccess(view.HomePad,p.Point.X,p.Point.Y))
                    .ThenByDescending(p=>p.Gain).ThenBy(p=>Distance(p.Point))
                    .DistinctBy(p=>(p.Point.X/(4*cell),p.Point.Y/(4*cell)));
                foreach(var road in roads.Take(roadLimit-upland.Count))
                {
                    var p=road.Point;
                    var leg=RidgeConvoy.PlanLeg(null,map,patrol.Kind,origin.X,origin.Y,p.X,p.Y);
                    upland.Add(p,leg.Resolution);
                    if(leg.Resolution==Battlefield.RouteResolution.Found) return p;
                }
                return null;
            }
            foreach(var p in Grid(cell,0).Where(InTile).Where(Available)
                .OrderBy(p=>surveyedQuarters.Contains(Quarter(p)))
                .ThenBy(p=>view.Exploration?.Explored(p.X,p.Y)==true).ThenBy(Distance))
                if(Direct(p)) return p;
            return null;
        }

        private static void OpportunityJourney(Duel game,bool travel,string label,CrossingOpportunity? prepared=null)
        {
            bool crossing=prepared!=null;
            var initial=new[]{game.View(0),game.View(1)};
            var loaded=new int[initial.Length];
            var paid=new int[initial.Length];
            var credit=new int[initial.Length];
            var built=new int[initial.Length];
            var seated=new int[initial.Length];
            var foundations=new int[initial.Length];
            var sites=new (int X,int Y)[initial.Length];
            var grades=new int[initial.Length];
            var bonus=new int[initial.Length];
            var seen=new int[initial.Length];
            var lanes=prepared?.Lanes.ToList()??new List<(int seat,int id,string name,(int X,int Y) target)>();
            var prospects=prepared?.Prospects.ToArray()??new int[initial.Length];
            var attemptedProspects=new HashSet<int>?[initial.Length];
            var searched=new HashSet<(int X,int Y)>?[initial.Length];
            var observedSearch=new HashSet<(int X,int Y)>?[initial.Length];
            var blockedSearch=new HashSet<(int X,int Y)>?[initial.Length];
            var firstProspectReached=new bool[initial.Length];
            var selectedAlloy=new int?[initial.Length];
            var surveyRoutes=new Queue<(int X,int Y)>?[initial.Length];
            var uplandRoutes=new Dictionary<(int X,int Y),Battlefield.RouteResolution>?[initial.Length];
            var buildLimit=new int[initial.Length];
            var approachTicks=new int[initial.Length];
            int towerTicks=game.Config.Duration(Hull.Tower),towerPrice=game.Config.Price(Hull.Tower);
            int budget=0;
            if(prepared!=null) sites[1]=prepared.Tower;
            for(int seat=0;seat<initial.Length;seat++)
            {
                var v=initial[seat];
                CheckOpeningCrew(v,label);
                int home=HomeNode(v.HomePad),other=HomeNode(initial[1-seat].HomePad);
                Require(v.Remaining[home]>0 && (home==other || v.Remaining[other]==-1) && v.SightMask==(1<<seat)
                    && v.ControlMask==(1<<seat) && game.Apply(seat,Ready),$"Opening sight/resources {seat}");
            }
            Require(game.AllActiveSeatsReady,"Paired starts failed");
            // Same legal opening as OpeningDeliveries. ColdShop holds the Far
            // Shore return before commission. Civic stores supplement the
            // Custodian load, so compare delivery time separately from yield.
            for(int seat=0;seat<initial.Length;seat++)
                Order(game,seat,Maneuver.Found,0,(int)WorksAction.Commission);
            for(int seat=0;seat<initial.Length;seat++)
            {
                var v=initial[seat];
                var m=v.Layout;
                int worker=RidgeHomestead.OpeningId(seat,1);
                Order(game,seat,Maneuver.Gather,worker,HomeNode(v.HomePad));
                buildLimit[seat]=OpeningLimit+towerTicks;
                budget=Math.Max(budget,buildLimit[seat]);
                if(!travel) continue;
                if(!crossing && !TryOpportunityLanes(v,lanes,out prospects[seat],out string refusal))
                    throw new InvalidOperationException($"{label} seat {seat} cannot exercise the travel case: {refusal}");
                var high=lanes.Single(l=>l.seat==seat && l.name=="prospect").target;
                Require(!game.SurveyedNorth(seat,high.X,high.Y),
                    $"Unexpected opening sight of high bench {seat}");
                // Allow one full board width plus height for turns and traffic.
                budget=Math.Max(budget,(m.Width+m.Height)*1000*Rate/v.Config.Speed(Hull.Patrol,v.Own));
            }
            var arrived=new int[lanes.Count];
            int passing=crossing ? lanes.First(l=>l.seat==1).id : 0;
            int held=0,resumed=0;
            var metPatrol=new bool[lanes.Count];
            var latestSurveyArrival=new int[initial.Length];
            // This measures unopposed marching, including indirect routes
            // that pass the far side of a crossing first. Hold fire by
            // ordinary order on each patrol. Keep hostile sight, collision,
            // the no-damage check and the exact private arrival reports.
            foreach(var lane in lanes)
                Order(game,lane.seat,Maneuver.Stance,lane.id,(int)FirePolicy.Hold);
            void March((int seat,int id,string name,(int X,int Y) target) lane,bool followup=false)
            {
                Scenario.Order(game,lane.seat,new Directive(Maneuver.March,lane.id,lane.target.X,lane.target.Y,
                    flags:OrderFlags.Direct|OrderFlags.Exact));
                if(!crossing || !followup) return;
                var patrol=Actor(game,lane.seat,lane.id);
                if(At(patrol,lane.target)) return;
                var path=game.OrderedNorth(lane.id);
                Require(path.Length>0 && path[^1]==lane.target && patrol.Speed>0,
                    $"The accepted prospect order for {lane.id} has no exact travel path");
                double length=RidgeStanding.RouteLength(patrol.X,patrol.Y,new Stack<(int X,int Y)>(path.Reverse()));
                // One stride rounding and one ordinary avoidance interval
                // per segment. Set the bound once, from the installed route.
                int travel=checked((int)Math.Ceiling(length*Rate/patrol.Speed)+path.Length*(Rate+1));
                latestSurveyArrival[lane.seat]=checked(game.Tick+travel);
                budget=Math.Max(budget,latestSurveyArrival[lane.seat]);
            }
            using var timing=Scenario.TimedGameplay(game,"journey",casePrefix:"SCALE_OPENING.OpeningDeliveries.");
            using var scaleTiming=Scenario.TimedGameplay(game,"journey",casePrefix:"SCALE.OpeningDeliveries.");
            foreach(var lane in lanes)
                if(!crossing || lane.id!=passing) March(lane);
            while(game.Tick<budget)
            {
                game.Step();
                for(int seat=0;seat<initial.Length;seat++)
                {
                    if(built[seat]!=0) continue;
                    int worker=RidgeHomestead.OpeningId(seat,1);
                    int builder=RidgeHomestead.OpeningId(seat,SlotCount);
                    var v=game.View(seat);
                    var crew=v.ReportedContact(worker)!;
                    if((paid[seat]==0 && game.Tick>OpeningLimit) ||
                        (seated[seat]==0 && game.Tick>buildLimit[seat]))
                    {
                        var hand=Actor(game,seat,builder);
                        throw Scenario.Timeout(game,$"{label} seat {seat} load {loaded[seat]}, paid {paid[seat]}, " +
                            $"worker {worker} {crew.State} at {crew.X}/{crew.Y}, tower {sites[seat]}, builder {builder} " +
                            $"{hand.State}/{hand.Standby} at {hand.X}/{hand.Y} to {hand.TargetX}/{hand.TargetY}, " +
                            $"foundation {hand.FoundationId}, held={held} resumed={resumed}");
                    }
                    if(loaded[seat]==0 && crew.Cargo>0)
                    {
                        int node=HomeNode(v.HomePad);
                        Require(crew.Cargo==v.Config.Load(false) && v.HomeWorks.Online &&
                            crew.CargoKind==0 && crew.State==Work.Return && crew.NodeId==node && v.Delivered==0 &&
                            v.Observed(node) && v.Remaining[node]==game.SeamStock(node) &&
                            initial[seat].Remaining[node]-game.SeamStock(node)==crew.Cargo &&
                            Enumerable.Range(0,SlotCount).Any(i=>At(crew,v.Layout.PickupAt(node,i))),
                            $"Pickup {seat} cargo {crew.Cargo} works {v.HomeWorks.Phase} tick {game.Tick}");
                        loaded[seat]=game.Tick;
                    }
                    if(paid[seat]==0)
                    {
                        if(v.Delivered==0) continue;
                        paid[seat]=game.Tick;
                        int rack=v.Own==Side.Custodians ? v.Config.WorksRelease : 0;
                        int payout=(v.Config.Load(false)+rack)*v.Config.RecoveryRate(false)+initial[seat].AlloyFraction;
                        int expected=payout/100;
                        credit[seat]=v.Delivered;
                        var hq=RidgeHomestead.FoundingHQ(v,seat)!;
                        Require(loaded[seat]>0 && crew.Cargo==0 && v.Delivered==expected && v.AlloyFraction==payout%100 &&
                            initial[seat].Remaining[HomeNode(v.HomePad)]-game.SeamStock(HomeNode(v.HomePad))==v.Config.Load(false) &&
                            v.Stock==v.Config.StartAlloy+expected && ReceivingPoints(new RidgeSite(hq)).Any(p=>At(crew,p)) &&
                            v.Layout.Visible(crew.X,crew.Y,hq.X,hq.Y),
                            $"Seat {seat} expected +{expected} at HQ from load+rack, got +{v.Delivered} at {crew.X}/{crew.Y}");
                        Require(RidgeSiting.Probe(v,worker,Hull.Tower,hq.X,hq.Y).Length>0 &&
                            !game.Apply(seat,new Directive(Maneuver.PlaceTower,worker,hq.X,hq.Y)) &&
                            game.View(seat).Stock==v.Stock,"Invalid overlapping foundation was accepted or charged");
                        Require(v.ReportedContact(builder)?.State==Work.Idle,"Tower worker already assigned");
                        // Keep independent route receipts even if no lot fits.
                        // A negative value always fails after both seats report.
                        var candidate=crossing && seat==1 ? sites[seat] : OpportunityTower(v,hq,builder,null,out _);
                        if(!candidate.HasValue)
                        {
                            built[seat]=-1;
                            continue;
                        }
                        var lot=sites[seat]=candidate.Value;
                        Order(game,seat,Maneuver.PlaceTower,builder,lot.X,lot.Y);
                        // Cover the actual path from this deployment. The
                        // return allowance also covers a local reroute around
                        // the patrol. Never budget a fixed district diameter.
                        var assigned=Actor(game,seat,builder);
                        Require(assigned.Placement && !assigned.RouteHeld &&
                            RidgeSiting.WorkFaces(v.Layout,RidgeSiting.Site(v.Layout,0,seat,Hull.Tower,
                                lot.X,lot.Y)).Contains((assigned.TargetX,assigned.TargetY)),
                            $"Builder {builder} lacks a work face for {lot} on {label}");
                        approachTicks[seat]=WorkLegTicks(game,seat,assigned);
                        buildLimit[seat]+=checked(2*approachTicks[seat]);
                        budget=Math.Max(budget,buildLimit[seat]);
                        Require(game.View(seat).Stock==v.Stock-towerPrice,"Incorrect tower charge");
                        continue;
                    }

                    var wall=v.Units.SingleOrDefault(u=>u.Seat==seat && u.Kind==Hull.Tower && At(u,sites[seat]));
                    var foreman=v.ReportedContact(builder)!;
                    if(crossing && seat==1 && resumed==0)
                    {
                        var patrol=v.ReportedContact(passing)!;
                        var site=RidgeSiting.Site(v.Layout,0,seat,Hull.Tower,sites[seat].X,sites[seat].Y);
                        // Observe the actual clearance independently of the siting predicate.
                        if(site.Distance(patrol.X,patrol.Y)<=v.Layout.Scale.Wall(patrol.Kind))
                        {
                            Require(wall==null,$"Foundation stranded passing patrol at tick {game.Tick}");
                            if(held==0 && foreman.RouteHeld && !Duel.IndustryOverlap(site,v,patrol))
                            {
                                Require(foreman.Placement && foreman.FoundationId==0 && foreman.PaidAlloy==towerPrice &&
                                    foreman.PlannedX==site.X && foreman.PlannedY==site.Y && RidgeSiting.InUse(v,site,builder),
                                    $"Waiting builder lost paid site or disclosed obstruction at tick {game.Tick}");
                                held=game.Tick;
                                March(lanes.Single(l=>l.id==passing));
                            }
                        }
                        else if(wall!=null)
                        {
                            Require(held>0 && foreman.FoundationId==wall.Id && wall.PaidAlloy==towerPrice,
                                $"Tower did not resume from escrow after the patrol cleared at tick {game.Tick}");
                            resumed=game.Tick;
                        }
                    }
                    if(wall==null)
                    {
                        Require(seated[seat]==0,$"Paid tower {foundations[seat]} disappeared before completing on seat {seat}");
                        continue;
                    }
                    if(seated[seat]==0)
                    {
                        seated[seat]=game.Tick;
                        foundations[seat]=wall.Id;
                        budget=Math.Max(budget,checked(game.Tick+towerTicks-1));
                    }
                    // A physical foundation has earned its quoted work window.
                    // Require progress on every tick rather than extend a deadline on retries.
                    int remaining=towerTicks-(game.Tick-seated[seat]+1);
                    Require(remaining>=0 && wall.Id==foundations[seat] && wall.BuildTicks==remaining,
                        $"Paid tower {wall.Id} on seat {seat} did not advance at tick {game.Tick}: " +
                        $"seated {seated[seat]}, remaining {wall.BuildTicks}, expected {remaining}");
                    if(remaining==0)
                    {
                        Require(wall.Health==wall.Maximum && new RidgeSite(wall).Foundation(v.Layout).Supported,
                            $"Paid tower {wall.Id} finished without full health or foundation support on seat {seat}");
                        built[seat]=game.Tick;
                    }
                    else Require(wall.BuildTotal==towerTicks && wall.PaidAlloy==towerPrice &&
                        foreman.FoundationId==wall.Id && foreman.WorkTicks==remaining,
                        $"Paid tower {wall.Id} changed its quote, builder or work on seat {seat}");
                }
                for(int j=0;j<lanes.Count;j++)
                {
                    if(arrived[j]!=0) continue;
                    var (seat,id,name,p)=lanes[j];
                    var unit=Actor(game,seat,id);
                    if(unit.Fire!=FirePolicy.Hold || unit.Health!=unit.Maximum || unit.AttackId>=0 || unit.FiringAt>=0)
                        throw new InvalidOperationException($"Contested probe {seat}/{name} at {unit.X}/{unit.Y} to {p} " +
                            $"tick {game.Tick} stance {unit.Fire} health {unit.Health}/{unit.Maximum} firing {unit.FiringAt}");
                    bool at=At(unit,p);
                    bool blocked=!at && crossing && name=="prospect" && firstProspectReached[seat] &&
                        game.Tick%Rate==0 && unit.State==Work.Blocked;
                    if(!at && !blocked && crossing && (name=="prospect" || name=="alloy") &&
                        latestSurveyArrival[seat]>0 && game.Tick>=latestSurveyArrival[seat])
                        throw Scenario.Timeout(game,$"{label} seat {seat} exceeded its accepted {name} route window " +
                            $"at ({unit.X}, {unit.Y}) toward {p} in {unit.State}");
                    if(at || blocked)
                    {
                        var view=game.View(seat);
                        if(at)
                            Require(view.ReportedContact(id) is Contact contact && contact.Seat==seat && At(contact,p) &&
                                RidgeVision.Current(view,p.X,p.Y) && game.SurveyedNorth(seat,p.X,p.Y),
                                $"Arrival or private sight mismatch {seat} {name} at {p.X}/{p.Y}");
                        if(name=="prospect")
                        {
                            int node=prospects[seat];
                            var visited=searched[seat]??=new HashSet<(int X,int Y)>();
                            var attempted=attemptedProspects[seat]??=new HashSet<int>();
                            attempted.Add(node);
                            var surveyRoute=surveyRoutes[seat]??=new Queue<(int X,int Y)>();
                            var refused=blockedSearch[seat]??=new HashSet<(int X,int Y)>();
                            if(blocked)
                            {
                                var report=view.ReportedContact(id);
                                Require(report is { State:Work.Blocked } && report.Seat==seat && refused.Add(p),
                                    $"{label} seat {seat} repeated an observed blocked alloy search order at {p}");
                                if(report!.RouteHeld)
                                    Require(report.Standby==Standby.NoLane && (report.TargetX,report.TargetY)==p &&
                                        game.OrderedNorth(id).Length==0,
                                        $"{label} seat {seat} held prospect order lost its destination or retained a path");
                                surveyRoute.Clear();
                            }
                            else Require(visited.Add(p) || surveyRoute.Count>0,
                                $"{label} seat {seat} repeated alloy search point {p}");
                            if(crossing && seat==1 && !firstProspectReached[seat])
                                Require(!view.KnownSeam(node) && !view.Layout.TrySite(node,out _),
                                    "The retained lower-bench visit must leave the high seam undisclosed");
                            firstProspectReached[seat]=true;
                            if(!view.KnownSeam(node))
                            {
                                // Reaching a public indication does not reveal the exact deposit.
                                // Spread visits across the tile using only reported terrain and traffic.
                                var observed=observedSearch[seat]??=new HashSet<(int X,int Y)>();
                                var upland=uplandRoutes[seat]??=new Dictionary<(int X,int Y),Battlefield.RouteResolution>();
                                var next=refused.Count<3 ?
                                    NextOpportunitySurvey(view,unit,node,visited,observed,surveyRoute,refused,upland,
                                        allowDistantRoad:!crossing || attempted.Count>=3) : null;
                                if(!next.HasValue && crossing && attempted.Count<3 &&
                                    OtherHighOpportunity(view,unit,attempted) is { } alternative)
                                {
                                    // An indication behind an inaccessible shelf need not be
                                    // visible. The public search chooses the next order. Its
                                    // positive control is fixed before the test and cannot change.
                                    Require(!view.KnownSeam(alternative.Node) && !view.Layout.TrySite(alternative.Node,out _),
                                        "The alternate alloy must be undisclosed before the Patrol order");
                                    Require(!attempted.Contains(alternative.Node),
                                        "A reached but undisclosed indication cannot count as a discovery");
                                    Require(selectedAlloy[seat]==null,
                                        "The selected high-alloy survey cannot be replaced by another discovery");
                                    if(alternative.Node==prepared!.ExpectedAlloy[seat])
                                        selectedAlloy[seat]=alternative.Node;
                                    Console.WriteLine($"SURVEY {label} seat={seat} undisclosed={node} selected={alternative.Node} stand={alternative.Point}");
                                    prospects[seat]=alternative.Node;
                                    visited.Clear(); observed.Clear(); surveyRoute.Clear(); refused.Clear(); upland.Clear();
                                    next=alternative.Point;
                                }
                                if(!next.HasValue)
                                    throw new InvalidOperationException($"{label} seat={seat} has no further verified approach " +
                                        $"to high alloy {node} from ({unit.X}, {unit.Y}), visits={visited.Count} " +
                                        $"public optical samples={observed.Count}, blocked search stands=[{string.Join(", ",refused)}], " +
                                        $"inspected indications=[{string.Join(", ",attempted)}], " +
                                        $"directed approaches=[{string.Join(", ",upland.Select(a=>$"{a.Key}:{a.Value}"))}]");
                                lanes[j]=(seat,id,name,next!.Value);
                                March(lanes[j],followup:true);
                                continue;
                            }
                            var known=view.Layout;
                            Require(view.KnownSeam(node) && (!crossing ||
                                    selectedAlloy[seat]==node && node==prepared!.ExpectedAlloy[seat]) &&
                                known.TrySite(node,out var ore) && ore.Type==3,
                                $"{label} seat={seat} did not receive the discovered high alloy {node}");
                            Console.WriteLine($"DISCOVERY {label} seat={seat} alloy={node} visits={visited.Count} tick={game.Tick}");
                            var traffic=OpportunityTraffic(view,unit);
                            var face=Enumerable.Range(0,SlotCount).Select(i=>known.PickupAt(node,i))
                                .OrderByDescending(q=>known.Grade(q.X,q.Y))
                                .Where(q=>known.Grade(q.X,q.Y)>=RidgeMap.ShelfRise &&
                                    !OpportunityOccupied(view,unit,traffic,q) &&
                                    RidgeConvoy.Fits(known,unit.Kind,q.X,q.Y) && (At(unit,q) ||
                                    RidgeConvoy.Clear(known,unit.Kind,unit.X,unit.Y,q.X,q.Y) ||
                                    Duel.FieldRoute(unit.X,unit.Y,q.X,q.Y,known,unit.Kind)!=null))
                                .Select(q=>((int X,int Y)?)q).FirstOrDefault();
                            Require(face.HasValue,$"{label} seat={seat} has no verified high approach to discovered alloy {node} at {p}");
                            grades[seat]=known.Grade(face!.Value.X,face.Value.Y);
                            lanes[j]=(seat,id,"alloy",face.Value);
                            if(!At(unit,face.Value))
                            {
                                March(lanes[j],followup:true);
                                continue;
                            }
                        }
                        if(name=="alloy")
                        {
                            int selected=prepared?.ExpectedAlloy[seat]??prospects[seat];
                            Require(at && view.KnownSeam(selected) && view.Layout.TrySite(selected,out var site) &&
                                site.Type==3 && Enumerable.Range(0,SlotCount).Any(slot=>view.Layout.PickupAt(selected,slot)==p),
                                $"{label} seat={seat} did not occupy a working face of its selected alloy {selected}");
                        }
                        arrived[j]=game.Tick;
                    }
                    else if(game.Tick%Rate==0 && name!="alloy" && name!="prospect")
                    {
                        // One real downhill point just beyond flat sight, checked
                        // against both the seat projection and host observation.
                        var view=game.View(seat);
                        if(!metPatrol[j] && view.Units.Any(c=>c.Seat!=seat && c.Kind==Hull.Patrol &&
                            RidgeTargeting.Line(unit,c).Within(view.Layout,unit.Reach)))
                        {
                            metPatrol[j]=true;
                            Console.WriteLine($"HELD FIRE {label} seat={seat} route={name} visible patrol in reach tick={game.Tick}");
                        }
                        int flat=RidgeAdvance.Sight(view,unit);
                        foreach(var (dx,dy) in new[]{(1,0),(-1,0),(0,1),(0,-1)})
                        {
                            int x=unit.X+dx*(flat+1),y=unit.Y+dy*(flat+1);
                            if(!view.Layout.Contains(x,y))continue;
                            int reach=RidgeTactics.Sight(view,unit,x,y);
                            if(reach<=flat || !view.Layout.FireLine(unit.X,unit.Y,x,y)) continue;
                            var observers=new RidgeVision.Observers(view);
                            bool actual=false;
                            while(observers.Next(out var source))
                                if(source.Id==id) actual=source.Covers(view,x,y);
                            Require(actual && RidgeVision.Current(view,x,y) && game.SurveyedNorth(seat,x,y),
                                $"Downhill sight mismatch {seat} tick {game.Tick}");
                            if(seen[seat]==0) seen[seat]=game.Tick;
                            bonus[seat]=Math.Max(bonus[seat],reach-flat);
                            break;
                        }
                    }
                }
                if(built.All(t=>t!=0) && arrived.All(t=>t>0)) break;
            }
            for(int seat=0;seat<initial.Length;seat++)
            {
                var start=RidgeHomestead.FoundingHQ(initial[seat],seat)!;
                int delivered=game.View(seat).Delivered;
                if(travel && built[seat]>0)
                    Require(delivered>credit[seat],$"{label} seat {seat} no repeat delivery while patrols travelled, received {delivered}");
                string times=string.Join(",",lanes.Select((lane,i)=>(lane,i)).Where(x=>x.lane.seat==seat)
                    .Select(x=>$"{x.lane.name}:{arrived[x.i]}@{x.lane.target.X}/{x.lane.target.Y}"));
                Console.WriteLine($"OPPORTUNITY {label} seat={seat} hq={start.X}/{start.Y} pickup={loaded[seat]} paid={paid[seat]} credit={credit[seat]} delivered={delivered} tower={built[seat]} seated={seated[seat]} approach={approachTicks[seat]} site={sites[seat].X}/{sites[seat].Y} grade={grades[seat]} downhill={seen[seat]} bonus={bonus[seat]} routes={times}");
            }
            for(int seat=0;seat<initial.Length;seat++)
                if(built[seat]<0)
                    throw new InvalidOperationException($"No suitable supported tower lot for seat {seat} after delivery {paid[seat]}");
                else if(built[seat]==0 || paid[seat]==0 || paid[seat]>OpeningLimit)
                {
                    var crew=Actor(game,seat,RidgeHomestead.OpeningId(seat,SlotCount));
                    throw new InvalidOperationException($"Seat {seat} paid {paid[seat]} tower {sites[seat]} at {game.Tick}, "+
                        $"worker {crew.Id} {crew.State} at {crew.X}/{crew.Y}");
                }
            for(int j=0;j<lanes.Count;j++)
                if(arrived[j]==0)
                {
                    var (seat,id,name,p)=lanes[j];
                    var unit=Actor(game,seat,id);
                    throw new InvalidOperationException($"Seat {seat} {name} patrol {id} stopped at {unit.X}/{unit.Y} "+
                        $"expected {p.X}/{p.Y} state {unit.State} tick {game.Tick}");
                }
            Require(!crossing || resumed>held && held>0,$"Missing patrol crossing witness: held={held}, resumed={resumed}");
            Require(!travel || grades.All(h=>h>=RidgeMap.ShelfRise) && bonus.All(mm=>mm>0),
                "Missing high alloy or actual downhill observation");
            if(crossing)
            {
                ObserveSiting(nameof(CompactCrossing),"tower-escrow",new
                {
                    Draw=game.StartDraw,Patrol=passing,Held=held,Resumed=resumed,Tick=game.Tick,
                    TowerX=sites[1].X,TowerY=sites[1].Y
                });
                for(int seat=0;seat<initial.Length;seat++)
                {
                    var arrivals=lanes.Select((lane,index)=>(lane,index)).Where(pair=>pair.lane.seat==seat)
                        .Select(pair=>arrived[pair.index]).ToArray();
                    ObserveSiting(nameof(CompactCrossing),$"opening-journey/seat-{seat}",new
                    {
                        Seat=seat,Loaded=loaded[seat],Paid=paid[seat],Credit=credit[seat],
                        Delivered=game.View(seat).Delivered,Seated=seated[seat],Built=built[seat],
                        Alloy=prospects[seat],Downhill=seen[seat],Bonus=bonus[seat],Arrivals=arrivals
                    });
                }
            }
        }

        // An untouched recommendation should work from any starting slot.
        // Leave the patrols, lead and four idle neighbours exactly where they
        // spawned. A player can still deliberately obstruct the same trip.
        private static void OpeningDelivery(Duel game,int slot,string label)
        {
            ReadyDeliveryOpening(game);
            CheckSelectedOpeningLoads(game,slot,label);
        }

        private static void CheckSelectedOpeningLoads(Duel game,int slot,string label)
        {
            using var timing=Scenario.TimedGameplay(game,"delivery",casePrefix:"SCALE_OPENING.OpeningDeliveries.");
            using var scaleTiming=Scenario.TimedGameplay(game,"delivery",casePrefix:"SCALE.OpeningDeliveries.");
            CheckFirstLoads(game,slot,label);
        }

        private static void ReadyDeliveryOpening(Duel game) =>
            Require(game.Apply(0,Ready) && game.Apply(1,Ready) && game.AllActiveSeatsReady,"Default delivery readiness");

        private static Duel OpenPairedCase(RidgeMap survey,int draw,string identity,int? recordedSeed=null)
        {
            // Each original case drew its own private deposit realization.
            // Keep it distinct even when another request receives the same pads.
            Duel game;
            if(recordedSeed.HasValue)
            {
                game=new Duel(Arena.Ridge,Side.Custodians,Side.FarShore,survey:survey,deployments:draw);
                Scenario.Record(game,seed:recordedSeed,origin:identity);
            }
            else game=Scenario.Open(Arena.Ridge,Side.Custodians,Side.FarShore,
                survey:survey,deployments:draw,origin:identity);
            var deployment=game.Deployment!;
            var terrain=game.CheckpointTerrain;
            Require(terrain.SameSurvey(survey) && deployment.RequestedDraw==draw &&
                deployment.AssignedDraw==game.StartDraw &&
                (deployment.AssignedDraw==draw)==string.IsNullOrEmpty(deployment.DrawChange),
                $"Incorrect paired opening identity {identity}");
            Console.WriteLine($"OPENING CASE {identity} requested={deployment.RequestedDraw} " +
                $"assigned={deployment.AssignedDraw} substitution={ScenarioFiles.Json(deployment.DrawChange).TrimEnd()} " +
                $"homes={game.View(0).HomePad},{game.View(1).HomePad} survey={terrain.SurveyStamp:X16} " +
                $"scale={terrain.Scale.PhysicalRevision} capacity={terrain.Scale.Profile.Identity} rules={game.Config.Digest} " +
                $"opening={RecordedMatch.Hex(MatchRecording.Fingerprint(game))}");
            return game;
        }

        private sealed record OpeningCase(string Name,Action Test,string? FailureContext=null);

        private const int DeliverySeed=68231;
        private const string DeliveryFamily="OpeningDeliveries.delivery.68231W";
        private const string OpportunityFamily="OpeningDeliveries.opportunity";
        private sealed record OpeningSurvey(int Seed,bool Compact,int Berths)
        {
            internal string Label => BoardLabel(Seed,Compact);
            internal readonly Lazy<RidgeMap> Public = new(()=>RidgeMap.Generate(Seed,Compact));
        }

        // Each worker builds only the selected physical survey and shares it
        // with other cases on this board. Private placements are never cached.
        private static readonly OpeningSurvey DeliverySurvey = new(DeliverySeed,false,3);
        private static readonly OpeningSurvey[] OpportunitySurveys =
            { DeliverySurvey,new(DeliverySeed,true,3),new(615,false,1),new(615,true,1) };
        private static readonly Lazy<OpeningCase[]> ListedOpenings=new(()=>OpeningCases().ToArray());

        // Only the existing selected family may use a retained private
        // source. The runner owns the immutable inputs and their provenance.
        internal sealed record OpeningDeliveryArchive(string Family,string Origin,string Sha256,byte[] Bytes,
            ulong SurveyStamp,int AssignedDraw);

        // The automatic bundle reader already verified this whole history.
        // Reuse only its validated terrain and the exact readiness cut.
        internal sealed record OpeningDeliveryReplay(string Family,string Origin,string Sha256,RecordedMatch Source,
            RidgeMap Terrain,int Readiness);

        private static string CheckedDeliveryOrigin(string? origin,int draw,int slot) =>
            origin!=null && origin==DeliveryIdentity(draw,slot) ? origin :
                throw new InvalidDataException("Changed opening request or worker in recorded case.");

        internal static OpeningDeliveryReplay? DeliveryReplay(string family,string? origin,string digest,RecordedMatch source,
            RidgeMap terrain)
        {
            if(source.StartTick!=0) return null;
            if(!ReadDeliveryFamily(family,out int draw,out int slot))
            {
                var design=ReadOpportunityFamily(family,out draw,out bool walk);
                if(design==null || source.InputCount<3*RidgeCapacity.PairedSeats) return null;
                string identity=CheckedOpportunityOrigin(origin,design,draw,walk);
                // Keep the original full setup for a failure during dispatch.
                for(int i=0;i<3*RidgeCapacity.PairedSeats;i++)
                    if(!source.Input(i).Accepted) return null;
                return new OpeningDeliveryReplay(family,identity,digest,source,terrain,0);
            }
            // The match stores the assigned homes. Distinct requests may legally
            // resolve to those same homes, so recover the actual request from the trace.
            origin=CheckedDeliveryOrigin(origin,draw,slot);
            int seats=RidgeCapacity.PairedSeats;
            if(source.InputCount==3*seats)
                return new OpeningDeliveryReplay(family,origin,digest,source,terrain,seats);
            // A retry of this same case records from its ready cut. Earlier
            // readiness/commission failures still use their whole live path.
            if(source.InputCount==2*seats && source.Input(0).Order.Same(Commission))
                return new OpeningDeliveryReplay(family,origin,digest,source,terrain,0);
            return null;
        }

        internal static Checks.Family ReplayOpeningDelivery(OpeningDeliveryReplay replay,string family)
        {
            if(replay.Family!=family)
                throw new ArgumentException("The verified opening must belong to this exact case.");
            if(ReadDeliveryFamily(family,out int draw,out int slot))
                return OpeningFamily(family,()=>ContinueOpeningDelivery(replay.Source,replay.Origin,replay.Sha256,draw,slot,
                    replay.Readiness,replay.Terrain));
            var design=ReadOpportunityFamily(family,out draw,out bool walk);
            if(design==null || replay.Readiness!=0)
                throw new ArgumentException("The verified opportunity must start before readiness.");
            return OpeningFamily(family,()=>ContinueOpeningOpportunity(replay.Source,replay.Origin,replay.Sha256,
                design,draw,walk,replay.Terrain));
        }

        internal static IEnumerable<Checks.Family> OpeningDeliveryFamilies(string? familyName=null,
            OpeningDeliveryArchive? saved=null)
        {
            if(saved!=null)
            {
                if(familyName!=saved.Family)
                    throw new ArgumentException("The saved opening must belong to one selected family.");
                if(ReadDeliveryFamily(saved.Family,out int draw,out int slot))
                    yield return OpeningFamily(saved.Family,()=>RunSavedOpeningDelivery(saved,draw,slot));
                else
                {
                    var design=ReadOpportunityFamily(saved.Family,out draw,out bool walk);
                    if(design==null) throw new ArgumentException("The saved opening must belong to a delivery, walk or journey.");
                    yield return OpeningFamily(saved.Family,()=>ContinueOpeningOpportunity(
                        ReadSavedOpening(saved),saved.Origin,saved.Sha256,design,draw,walk,
                        stamp:saved.SurveyStamp,assigned:saved.AssignedDraw));
                }
                yield break;
            }
            if(familyName==null)
            {
                foreach(var item in ListedOpenings.Value) yield return OpeningFamily(item.Name,item.Test);
                yield break;
            }
            if(!IsOpeningDeliveryFamily(familyName)) yield break;

            // Ticket validation can resolve a canonical key without drawing
            // the board. Execution proves that the requested ordinal exists
            // on this actual survey before creating an occupied game.
            yield return OpeningFamily(familyName,()=>
            {
                var item=OpeningCases(familyName).SingleOrDefault() ??
                    throw new InvalidOperationException("Opening case is outside the actual production draw range.");
                item.Test();
            });
        }

        private static Checks.Family OpeningFamily(string name,Action test) =>
            Checks.Family.Probe(()=>
            {
                test();
                Console.WriteLine("PASS "+name);
            },name);

        private static string DeliveryName(int draw,int slot)=>$"{DeliveryFamily}.request-{draw}.slot-{slot}";
        private static string DeliveryIdentity(int draw,int slot)=>$"case:r55/delivery/68231W/request-{draw}/slot-{slot}";
        private static string OpportunityKind(bool walk)=>walk ? "walk" : "journey";
        private static string OpportunityIdentity(OpeningSurvey design,int draw,bool walk)=>
            $"case:r55/opportunity/{design.Label}/request-{draw}/{OpportunityKind(walk)}";
        private static string OpportunityLabel(OpeningSurvey design,RidgeMap survey,int draw)=>
            $"seed={design.Seed} compact={design.Compact} code={survey.Code} v={RidgeMap.Version} draw={draw}";
        private static string CheckedOpportunityOrigin(string? origin,OpeningSurvey design,int draw,bool walk) =>
            origin!=null && origin==OpportunityIdentity(design,draw,walk) ? origin :
                throw new InvalidDataException("Changed opening request or opportunity in recorded case.");
        private static string BoardLabel(int seed,bool compact)=>$"{seed}{(compact ? "C" : "W")}";
        private static bool ReadOpeningDraw(string name,out int draw)
        {
            const string prefix="request-";
            draw=-1;
            return name.StartsWith(prefix,StringComparison.Ordinal) &&
                int.TryParse(name.AsSpan(prefix.Length),out draw) && draw>=0 &&
                draw<RidgeMap.MaxHomelands*(RidgeMap.MaxHomelands-1) && name==prefix+draw;
        }

        private static bool ReadDeliveryFamily(string name,out int draw,out int slot)
        {
            draw=slot=-1;
            var columns=name.Split('.');
            return columns.Length==5 && ReadOpeningDraw(columns[3],out draw) &&
                columns[4].StartsWith("slot-",StringComparison.Ordinal) &&
                int.TryParse(columns[4].AsSpan("slot-".Length),out slot) && slot>=1 && slot<=SlotCount &&
                name==DeliveryName(draw,slot);
        }

        internal static bool IsOpeningDeliveryFamily(string name) => OpeningCaseSurvey(name)!=null;

        // Resolve a cohort's common public survey before materializing it.
        private static OpeningSurvey? OpeningCaseSurvey(string name)
        {
            if(ReadDeliveryFamily(name,out _,out _)) return DeliverySurvey;
            var design=ReadOpportunityFamily(name,out _,out _);
            return design ?? Array.Find(OpportunitySurveys,board=>name==$"{OpportunityFamily}.{board.Label}.header");
        }

        private static OpeningSurvey? ReadOpportunityFamily(string name,out int draw,out bool walk)
        {
            draw=-1;
            walk=false;
            foreach(var board in OpportunitySurveys)
            {
                string prefix=$"{OpportunityFamily}.{board.Label}.";
                if(!name.StartsWith(prefix,StringComparison.Ordinal)) continue;
                string[] suffix=name[prefix.Length..].Split('.');
                if(suffix.Length!=2 || !ReadOpeningDraw(suffix[0],out draw) ||
                    suffix[1] is not ("walk" or "journey")) return null;
                walk=suffix[1]=="walk";
                return board;
            }
            return null;
        }

        internal static string? OpeningSurveyLabel(string name) => OpeningCaseSurvey(name)?.Label;
        internal static bool OpeningCaseExists(string name) =>
            IsOpeningDeliveryFamily(name) && OpeningCases(name).Any();

        private static Directive Commission=>new(Maneuver.Found,0,(int)WorksAction.Commission);

        private static RecordedMatch ReadSavedOpening(OpeningDeliveryArchive input)
        {
            var bytes=(byte[])input.Bytes.Clone();
            Require(string.Equals(ScenarioFiles.Hash(bytes),input.Sha256,StringComparison.OrdinalIgnoreCase),
                "The saved opening differs from its qualified case input.");
            return RecordedMatch.Read(bytes);
        }

        private static Duel RunSavedOpeningDelivery(OpeningDeliveryArchive input,int draw,int slot) =>
            ContinueOpeningDelivery(ReadSavedOpening(input),input.Origin,input.Sha256,draw,slot,
                RidgeCapacity.PairedSeats,stamp:input.SurveyStamp,assigned:input.AssignedDraw);

        private static bool OpeningInput(RecordedMatch source,int index,int seat,Directive order)
        {
            var row=source.Input(index);
            return row.Tick==0 && row.Seat==seat && row.Origin==InputOrigin.Player &&
                row.Accepted && row.Order.Same(order);
        }

        private static void ContinueOpeningOpportunity(RecordedMatch source,string origin,string digest,OpeningSurvey design,
            int draw,bool walk,RidgeMap? verifiedTerrain=null,ulong? stamp=null,int? assigned=null)
        {
            string identity=CheckedOpportunityOrigin(origin,design,draw,walk);
            int seats=RidgeCapacity.PairedSeats;
            Require(!source.Staged && source.StartTick==0 && source.InputCount>=3*seats &&
                (!source.Seed.HasValue || source.Seed==design.Seed),
                "The saved opportunity has a different production origin.");
            var game=source.Timeline.Open(source.Timeline.At(0,0),verifiedTerrain).VerifiedGame;
            var map=game.CheckpointTerrain;
            Require(game.Tick==0 && !game.AllActiveSeatsReady && game.SeatCount==seats &&
                game.Map==Arena.Ridge && game.Participants.Paired && !game.Solo &&
                game.View(0).Own==Side.Custodians && game.View(1).Own==Side.FarShore &&
                (uint)draw<(uint)map.PairedDrawCount &&
                (!assigned.HasValue || game.StartDraw==assigned.Value) &&
                (!stamp.HasValue || map.SurveyStamp==stamp.Value) && map.FreePlacement && map.HasPrivateDeposits &&
                map.MatchesDraw(design.Seed,design.Compact,RidgeConfig.Standard.CoverCount) &&
                game.Config.Equals(RidgeConfig.Standard),"The saved opportunity changed its survey, assignment or rules.");
            var originalFirstTurns=walk ? new (int X,int Y)[seats] : null;
            for(int seat=0;seat<seats;seat++)
            {
                var next=source.Input(2*seats+seat).Order;
                int worker=RidgeHomestead.OpeningId(seat,walk ? SlotCount-1 : 1);
                var intent=walk ? new Directive(Maneuver.March,worker,next.X,next.Y,flags:OrderFlags.Direct|OrderFlags.Exact)
                    : new Directive(Maneuver.Gather,worker,HomeNode(game.View(seat).HomePad));
                Require(OpeningInput(source,seat,seat,Ready) && OpeningInput(source,seats+seat,seat,Commission) &&
                    OpeningInput(source,2*seats+seat,seat,intent),
                    "The saved opportunity changed readiness, commission, or the selected worker order.");
                if(originalFirstTurns!=null) originalFirstTurns[seat]=(next.X,next.Y);
            }
            Scenario.Record(game,seed:source.Seed,origin:identity);
            Console.WriteLine($"OPENING CASE {identity} requested={draw} assigned={game.StartDraw} " +
                $"homes={game.View(0).HomePad},{game.View(1).HomePad} survey={map.SurveyStamp:X16} " +
                $"scale={map.Scale.PhysicalRevision} capacity={map.Scale.Profile.Identity} rules={game.Config.Digest} " +
                $"source={digest} cursor=0/0");
            string label=OpportunityLabel(design,map,draw);
            if(walk) WalkSlips(game,map,label,design.Berths,new(),originalFirstTurns);
            else OpportunityJourney(game,true,label);
        }

        private static Duel ContinueOpeningDelivery(RecordedMatch source,string origin,string digest,int draw,int slot,
            int readyCursor,RidgeMap? verifiedTerrain=null,ulong? stamp=null,int? assigned=null)
        {
            string identity=CheckedDeliveryOrigin(origin,draw,slot);
            int seats=RidgeCapacity.PairedSeats;
            Require(!source.Staged && source.Seed==DeliverySeed && source.StartTick==0 &&
                (readyCursor==0 || readyCursor==seats) && source.InputCount==readyCursor+2*seats,
                "The saved delivery has a different production origin.");
            // Verify the genuine selected worker before replaying the prefix.
            // Run commission, gather and the first-load assertions anew.
            for(int seat=0;seat<seats;seat++)
            {
                int gatherIndex=readyCursor+seats+seat;
                var gather=source.Input(gatherIndex).Order;
                Require((readyCursor==0 || OpeningInput(source,seat,seat,Ready)) &&
                    OpeningInput(source,readyCursor+seat,seat,Commission) &&
                    OpeningInput(source,gatherIndex,seat,new Directive(Maneuver.Gather,RidgeHomestead.OpeningId(seat,slot),gather.X)),
                    "The saved delivery changed readiness, commission or the selected worker.");
            }
            var cut=source.Timeline.At(0,readyCursor);
            var game=source.Timeline.Open(cut,verifiedTerrain).VerifiedGame;
            var map=game.CheckpointTerrain;
            Require(game.Tick==0 && game.AllActiveSeatsReady && game.SeatCount==seats &&
                game.Map==Arena.Ridge && game.Participants.Paired && !game.Solo &&
                game.View(0).Own==Side.Custodians && game.View(1).Own==Side.FarShore &&
                (uint)draw<(uint)map.PairedDrawCount &&
                (!assigned.HasValue || game.StartDraw==assigned.Value) &&
                (!stamp.HasValue || map.SurveyStamp==stamp.Value) && map.FreePlacement &&
                map.MatchesDraw(DeliverySeed,false,RidgeConfig.Standard.CoverCount) &&
                game.Config.Equals(RidgeConfig.Standard),"The saved delivery changed its survey, assignment or rules.");
            for(int seat=0;seat<seats;seat++)
                Require(source.Input(readyCursor+seats+seat).Order.X==HomeNode(game.View(seat).HomePad),
                    "The saved delivery changed the retained opening seam.");
            Scenario.Record(game,seed:source.Seed,origin:identity);
            Console.WriteLine($"OPENING CASE {identity} requested={draw} assigned={game.StartDraw} " +
                $"homes={game.View(0).HomePad},{game.View(1).HomePad} survey={map.SurveyStamp:X16} " +
                $"scale={map.Scale.PhysicalRevision} capacity={map.Scale.Profile.Identity} rules={game.Config.Digest} " +
                $"source={digest} cursor=0/{readyCursor}");
            CheckSelectedOpeningLoads(game,slot,$"{map.Code} draw {draw} worker {slot}");
            return game;
        }

        // Portable control. Recreate the entire synthetic origin from this
        // checkout using the surveyed placements and production validators.
        internal static void CheckOpeningReplay()
        {
            const int draw=0,slot=1;
            string identity=DeliveryIdentity(draw,slot);
            Scenario.Probe(()=>
            {
                var survey=DeliverySurvey.Public.Value;
                var ids=Enumerable.Range(0,survey.SiteTotal);
                var rows=ids.Select(id=>(id,survey.Site(id).X,survey.Site(id).Y)).ToArray();
                var yields=new ushort[rows.Length];
                var field=survey.WithDeposits(rows,true,yields);
                var natural=OpenPairedCase(field,draw,identity,DeliverySeed);
                ReadyDeliveryOpening(natural);
                CheckFirstLoads(natural,slot,"checkout delivery");
                var bytes=natural.Recording!.Capture().Encode();
                string digest=ScenarioFiles.Hash(bytes);
                var history=RecordedMatch.Read(bytes);
                var reader=new MatchCursor(history);
                reader.Advance(history.EndTick,history.InputCount);

                string name=DeliveryName(draw,slot);
                var verified=DeliveryReplay(name,identity,digest,history,reader.VerifiedGame.CheckpointTerrain) ??
                    throw new InvalidOperationException("The actual first loads lost their established readiness cut.");
                var saved=ContinueOpeningDelivery(verified.Source,verified.Origin,verified.Sha256,draw,slot,
                    verified.Readiness,verified.Terrain);
                Require(saved.Tick==natural.Tick && saved.StartDraw==natural.StartDraw &&
                    saved.SaveState().SequenceEqual(natural.SaveState()) &&
                    Enumerable.Range(0,saved.SeatCount).All(seat=>saved.View(seat).Delivered>0 &&
                        ObservationBytes(saved.View(seat)).SequenceEqual(ObservationBytes(natural.View(seat)))),
                    "The saved case changed the two independently observed first payments.");
                var rebased=saved.Recording!.Capture();
                Require(DeliveryReplay(name,identity,ScenarioFiles.Hash(rebased.Encode()),rebased,saved.CheckpointTerrain)?.Readiness==0,
                    "Repeating this exact branch would reroll its occupied start.");

                void Refuses(Action action,string message)
                {
                    try { action(); }
                    catch(Exception error) when ((error is InvalidDataException or InvalidOperationException) &&
                        error.Message.Contains(message,StringComparison.Ordinal)) { return; }
                    throw new InvalidOperationException("Missing opening refusal: "+message);
                }
                string other=DeliveryName(draw+1,slot);
                Require(draw+1<field.PairedDrawCount,"Missing second legal opening request.");
                Refuses(()=>DeliveryReplay(other,identity,digest,history,verified.Terrain),"Changed opening request");
                Refuses(ReplayOpeningDelivery(verified with { Family=other },other).Test,"Changed opening request");
                var archive=new OpeningDeliveryArchive(other,identity,digest,bytes,field.SurveyStamp,natural.StartDraw);
                Refuses(OpeningDeliveryFamilies(other,archive).Single().Test,"Changed opening request");
                string wrong=DeliveryName(draw,slot+1);
                Refuses(ReplayOpeningDelivery(verified with { Family=wrong, Origin=DeliveryIdentity(draw,slot+1) },wrong).Test,
                    "selected worker");
                yields[0]=1;
                var stale=survey.WithDeposits(rows,true,yields);
                Refuses(ReplayOpeningDelivery(verified with { Terrain=stale },name).Test,
                    "Private deposits changed during replay");

                string journeyFamily=$"{OpportunityFamily}.{DeliverySurvey.Label}.request-{draw}.journey";
                string journeyOrigin=OpportunityIdentity(DeliverySurvey,draw,walk:false);
                var wrongOpportunity=new OpeningDeliveryArchive(journeyFamily,identity,digest,bytes,
                    field.SurveyStamp,natural.StartDraw);
                Refuses(OpeningDeliveryFamilies(journeyFamily,wrongOpportunity).Single().Test,
                    "Changed opening request or opportunity");
                string walkFamily=$"{OpportunityFamily}.{DeliverySurvey.Label}.request-{draw}.walk";
                var wrongWalk=wrongOpportunity with { Family=walkFamily, Origin=OpportunityIdentity(DeliverySurvey,draw,walk:true) };
                Refuses(OpeningDeliveryFamilies(walkFamily,wrongWalk).Single().Test,"selected worker order");
                var otherWorker=history.Timeline.Open(history.Timeline.At(0,0),verified.Terrain).VerifiedGame;
                var wrongWorkerCapture=Scenario.Record(otherWorker,seed:DeliverySeed,origin:journeyOrigin);
                ReadyDeliveryOpening(otherWorker);
                for(int seat=0;seat<otherWorker.SeatCount;seat++) Order(otherWorker,seat,Maneuver.Found,0,(int)WorksAction.Commission);
                for(int seat=0;seat<otherWorker.SeatCount;seat++)
                    Order(otherWorker,seat,Maneuver.Gather,RidgeHomestead.OpeningId(seat,slot+1),HomeNode(otherWorker.View(seat).HomePad));
                byte[] wrongWorkerBytes=wrongWorkerCapture.Capture().Encode();
                var wrongWorker=wrongOpportunity with { Origin=journeyOrigin, Bytes=wrongWorkerBytes,
                    Sha256=ScenarioFiles.Hash(wrongWorkerBytes) };
                Refuses(OpeningDeliveryFamilies(journeyFamily,wrongWorker).Single().Test,"selected worker order");

                var interrupted=OpenPairedCase(field,draw,identity+"/interrupted",DeliverySeed);
                ReadyDeliveryOpening(interrupted);
                var negative=new FirstLoads(interrupted,slot,"checkout stopped worker");
                Order(interrupted,0,Maneuver.Stop,RidgeHomestead.OpeningId(0,slot));
                Refuses(()=>negative.Finish(),"checkout stopped worker seat 0 worker");
                Require(interrupted.View(0).Delivered==0 && interrupted.View(1).Delivered>0,
                    "The failing delivery control never isolated the stopped worker.");
                Console.WriteLine($"PASS exact saved first deliveries for both seats at tick {saved.Tick}; wrong request, stale terrain, wrong worker and stopped delivery rejected");
            },"OpeningDeliveryReplay");
        }

        private static IEnumerable<OpeningCase> OpeningCases(string? selected=null,bool reuseSlipPlans=false)
        {
            bool Includes(string prefix)=>selected==null || selected.StartsWith(prefix+".",StringComparison.Ordinal);
            bool Matches(string candidate)=>selected==null || selected==candidate;
            if(Includes(DeliveryFamily))
            {
                var survey=DeliverySurvey.Public.Value;
                for(int index=0;index<survey.PairedDrawCount;index++)
                for(int worker=1;worker<=SlotCount;worker++)
                {
                    int draw=index,slot=worker;
                    string name=DeliveryName(draw,slot);
                    if(!Matches(name)) continue;
                    string identity=DeliveryIdentity(draw,slot);
                    yield return new OpeningCase(name,()=>OpeningDelivery(OpenPairedCase(survey,draw,identity),slot,
                        $"{survey.Code} draw {draw} worker {slot}"));
                }
            }
            // These fixtures independently require three distinct pier sites
            // on the broad coast, and a real transfer on the constrained one.
            foreach(var design in OpportunitySurveys)
            {
                var (seed,compact,berths)=design;
                string board=design.Label;
                string prefix=$"{OpportunityFamily}.{board}";
                if(!Includes(prefix)) continue;
                var survey=design.Public.Value;
                string header=prefix+".header";
                if(Matches(header))
                    yield return new OpeningCase(header,()=>SurveyHeader(survey,seed,compact),
                        $"SITES FAILED seed={seed} compact={compact} code={survey.Code}");
                var serialPlans=reuseSlipPlans ? new Dictionary<string,Lazy<(int id,(int X,int Y)[] moves)>>() : null;
                for(int index=0;index<survey.PairedDrawCount;index++)
                {
                    int draw=index;
                    string name=$"{prefix}.request-{draw}";
                    string label=OpportunityLabel(design,survey,draw);
                    if(Matches(name+".walk"))
                        yield return new OpeningCase(name+".walk",
                            ()=>WalkSlips(OpenPairedCase(survey,draw,OpportunityIdentity(design,draw,walk:true)),survey,label,berths,
                                serialPlans ?? new()),
                            "SLIP FAILED "+label);
                    if(Matches(name+".journey"))
                        yield return new OpeningCase(name+".journey",
                            ()=>OpportunityJourney(OpenPairedCase(survey,draw,OpportunityIdentity(design,draw,walk:false)),true,label),
                            "OPPORTUNITY FAILED "+label);
                }
            }
        }

        internal static void OpeningDeliveries()
        {
            var failures=new List<Exception>();
            int deliveries=0;
            foreach(var item in OpeningCases(reuseSlipPlans:true))
            {
                if(item.FailureContext==null)
                {
                    item.Test();
                    deliveries+=RidgeCapacity.PairedSeats;
                    continue;
                }
                if(deliveries!=0)
                {
                    Console.WriteLine($"PASS {deliveries} unassisted starting worker deliveries on the default layout");
                    deliveries=0;
                }
                try { item.Test(); }
                catch(Exception error)
                {
                    Console.Error.WriteLine(item.FailureContext+" "+error.Message);
                    failures.Add(new Exception(item.FailureContext,error));
                }
            }
            if(failures.Count!=0) throw new AggregateException(failures);
            Console.WriteLine("PASS generated private openings, first loads, construction, surveyed approaches and high alloy access");
        }

        // A remembered foundation remains useful for navigation. The player
        // may still send a worker to a lot they can no longer see, whether
        // the original occupant has gone or is waiting to be rediscovered.
        private static void RememberedLot()
        {
            var map=RidgeMap.Generate(68231,false);
            var d=new Duel(Arena.Ridge,Side.Custodians,Side.FarShore,
                CapacityRules(("startAlloy",2000),("Depot.ticks",30)),false,map);
            using var recording=Scenario.Record(d,30,5,seed:68231);
            CapacityStart(d);
            var crew=Own(d,0,Hull.Worker);
            var lot=ScaleLot(d,Hull.Depot,5700,137,1);
            var order=new Directive(Maneuver.PlaceDepot,crew.Id,lot.X,lot.Y,137,OrderFlags.Direct);
            bool Allowed(Duel game) => RidgeSiting.Probe(game.View(0),crew.Id,Hull.Depot,lot.X,lot.Y,137)=="";
            Require(Allowed(d),"Unexplored ground refused");
            int id=d.StageScaleActor(1,Hull.Depot,(lot.X,lot.Y),137);
            Require(!d.View(0).Units.Any(c=>c.Id==id) && Allowed(d),"Unseen lot blocked placement");
            d.StageReach(crew.Id,lot.ToWorld(-lot.LocalHalfX-5700,0));
            d.Step();
            Require(d.View(0).Units.Any(c=>c.Id==id) && !Allowed(d) && !d.Apply(0,order),
                "Occupied lot accepted in sight");
            d.StageReach(crew.Id,(crew.X,crew.Y));
            d.Step();
            var history=recording.Capture();
            history.Verify();
            var empty=Scenario.Fork(history,d.Tick);
            empty.StrikeSite(id);
            d.Step();
            empty.Step();
            Require(Actor(d,1,id).Health>0 && empty.View(1).Units.All(c=>c.Id!=id) &&
                SeatPacket(d.View(0)).SequenceEqual(SeatPacket(empty.View(0))),"Hidden destruction disclosed");
            foreach(var branch in new[]{d,empty})
            {
                var view=branch.View(0);
                Require(view.Units.All(c=>c.Id!=id) && view.Layout.Structures.Any(s=>s.Id==id) &&
                    Allowed(branch) && branch.Apply(0,order),"Remembered footprint vetoed a remote order");
                Require(branch.View(0).Layout.Structures.Any(s=>s.Id==id) &&
                    branch.View(0).Stock==view.Stock-view.Config.Price(Hull.Depot),
                    "Order erased route memory or did not reserve exactly one depot");
            }
            Require(SeatPacket(d.View(0)).SequenceEqual(SeatPacket(empty.View(0))),
                "Remote order revealed the occupant");
            Console.WriteLine("PASS live contact, stale memory and paired undisclosed construction sites");
        }

        internal static void ScaleOpenings()
        {
            RememberedLot();
            var survey=ConvoyBoard(68231);
            for(int seat=0;seat<RidgeCapacity.PairedSeats;seat++)
                FreeOpening(new Duel(Arena.Ridge,Side.Custodians,Side.FarShore,
                    survey:survey,deployments:survey.PairedDrawCount-1),seat);
            Console.WriteLine("PASS both seats, rotated HQ, hostile refusals, remote crew, delivery and replay");
        }

        // Keep every draw of a shared survey together. Enumerating work must
        // never generate the map or start even the first deployment.
        internal static IEnumerable<Checks.Family> OpeningProfiles()
        {
            foreach(int seed in new[]{68231,615,890,0,1,7721})
            foreach(bool compact in new[]{false,true})
                yield return Checks.Family.Probe(() => OpeningProfile(seed,compact),
                    $"OpeningProfile.{seed}.{(compact ? "compact" : "wide")}");
        }

        private static void OpeningProfile(int seed,bool compact)
        {
            // The normal constructor is intentional. No fixture switch can
            // activate the new rules.
            var map=RidgeMap.Generate(seed,compact);
            var checkedDraws=new List<int>();
            for(int starts=0;starts<map.PairedDrawCount;++starts)
            {
                var first=starts%2==0 ? Side.Custodians : Side.FarShore;
                var d=new Duel(Arena.Ridge,first,first,survey:map,deployments:starts);
                var pair=map.PairedHomes(starts);
                for(int seat=0;seat<d.SeatCount;seat++)
                {
                    var view=d.View(seat);
                    Require(view.HomePad==(seat==0 ? pair.First : pair.Second),
                        $"{map.Code} opening {starts} displaced seat {seat} from {pair}");
                    CheckOpeningCrew(view,$"{seed} {map.Code} draw {starts} seat {seat}");
                    Require(view.Layout.Width>=map.Width && view.Layout.Height>=map.Height,
                        "Map shrank at deployment");
                }
                CheckFoundingRange(d.View(0),d.View(1));
                Require(d.Apply(0,Ready) && d.Apply(1,Ready) && d.AllActiveSeatsReady,
                    $"Suggested homes in conflict on {map.Code} draw {starts}");
                d.Step();
                checkedDraws.Add(starts);
            }
            ReportOpeningSurvey(map,seed,compact);
            Console.WriteLine("OPENING PROFILE "+string.Join(",",checkedDraws));
            Console.WriteLine($"PASS {map.PairedDrawCount} current openings on {seed} {map.Code}");
        }
    }
}
