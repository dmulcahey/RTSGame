#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using static Crossing.RidgeLayout;

namespace Crossing
{
    public sealed partial class Duel
    {
        internal bool ProbeSeaReach(int x,int y,int reach)=>SeaWithinReach(x,y,reach);
    }

    public static partial class DuelChecks
    {
        // A reachable pier can require an inland detour or a crossing.
        // The assigned seat must actually walk it before building.
        private static (int Hand,ShoreSite Pier) WorkingPier(Duel game,int seat,
            bool requireFerryRamp,Func<ShoreSite,RidgeMap,bool>? accepts=null)
        {
            var view=game.View(seat);
            var hand=Own(game,seat,Hull.Worker);
            var board=view.Layout;
            int fit=0,faces=0,mainland=0,disconnected=0,equivalent=0,incomplete=0,unreachable=0;
            int reached=0,seatedFaceBlocked=0,seatedLaunchBlocked=0,missionRejected=0;
            ShoreSite? Find(IEnumerable<ShoreSite> options)
            {
                var home=(hand.X,hand.Y);
                var portals=board.ConvoyWalls(hand.Kind).Portals;
                var failed=new List<(int X,int Y)>();
                foreach(var dock in options)
                {
                    var lot=RidgeSiting.Site(board,0,seat,Hull.Dock,dock.X,dock.Y,dock.Heading);
                    if(!board.Fits(lot)) continue;
                    fit++;
                    RidgeMap? built=null;
                    foreach(var face in DockStations(board,dock,lot).OrderBy(q=>ShoreAccess(board,view.HomePad,dock,q)))
                    {
                        faces++;
                        if(board.MainlandAccess(view.HomePad,face.X,face.Y)) mainland++;
                        if(portals?.Disconnected(board,hand.X,hand.Y,face.X,face.Y)==true)
                        { disconnected++; continue; }
                        if(failed.Any(q=>SameApproach(board,q,face))) { equivalent++; continue; }
                        var leg=face==home ? default : RidgeConvoy.PlanLeg(game,board,hand.Kind,
                            hand.X,hand.Y,face.X,face.Y);
                        if(face!=home && leg.Resolution!=Battlefield.RouteResolution.Found)
                        {
                            if(leg.Resolution==Battlefield.RouteResolution.Unreachable)
                            { unreachable++; failed.Add(face); }
                            else incomplete++;
                            continue;
                        }
                        reached++;
                        built??=board.WithSites(board.Structures.Append(lot).ToArray(),board.Supports);
                        bool keepsAccess=face==home ? RidgeConvoy.Fits(built,hand.Kind,home.X,home.Y) :
                            SlipPaths(built,home,face,leg.AsStack())!=null;
                        if(!keepsAccess) { seatedFaceBlocked++; continue; }
                        if(!RidgeFleet.CanLaunch(built,dock,seat)) { seatedLaunchBlocked++; break; }
                        if(accepts!=null && !accepts(dock,built)) { missionRejected++; break; }
                        return dock;
                    }
                }
                return null;
            }
            if(!requireFerryRamp)
            {
                // The berth needs an occupied land approach and a launch.
                // Use every surveyed shore region and project the actual crew
                // and homeland anchors; a ferry gangway serves another job.
                int sampled=0,turned=0,launchable=0,available=0;
                var regions=new HashSet<int>();
                var reasons=new Dictionary<string,int>();
                bool Available(ShoreSite dock)
                {
                    sampled++;
                    regions.Add(dock.Region);
                    var lot=RidgeSiting.Site(board,0,seat,Hull.Dock,dock.X,dock.Y,dock.Heading);
                    if(!RidgeFleet.CanLaunch(RidgeSiting.ForPlacement(view,lot),dock,seat)) return false;
                    launchable++;
                    string reason=RidgeSiting.Probe(view,hand.Id,Hull.Dock,dock.X,dock.Y,dock.Heading);
                    if(reason.Length!=0)
                    {
                        reasons.TryGetValue(reason,out int count);
                        reasons[reason]=count+1;
                        return false;
                    }
                    available++;
                    return true;
                }
                var origins=board.Homelands.ToArray().Select(pad=>board.Pad(pad)).Prepend((hand.X,hand.Y));
                var normal=origins.SelectMany(p=>board.Coast.Beaches(p.X,p.Y,dock:true))
                    .DistinctBy(p=>(p.X,p.Y,p.Heading))
                    .OrderByDescending(p=>board.MainlandAccess(view.HomePad,p.Service.X,p.Service.Y))
                    .ThenBy(p=>Battlefield.Length(hand.X-p.Service.X,hand.Y-p.Service.Y)).ToArray();
                IEnumerable<ShoreSite> AlternateBearings()
                {
                    foreach(var lip in normal)
                    foreach(var dock in RidgeSiting.ObliqueDocks(board,lip))
                    {
                        turned++;
                        yield return dock;
                    }
                }
                // The player can rotate a dock at the same lip. The survey
                // uses these bearings when a bank-normal apron cannot connect.
                var berths=normal.Concat(AlternateBearings()).DistinctBy(p=>(p.X,p.Y,p.Heading)).Where(Available);
                if(Find(berths) is { } berth) return (hand.Id,berth);
                throw new InvalidOperationException($"{board.Code} draw {game.StartDraw} seat {seat} " +
                    $"worker {hand.Id} at {hand.X}/{hand.Y} found no usable launch berth. " +
                    $"Distinct dock samples={sampled}, rotated proposals={turned}, regions={string.Join(",",regions.OrderBy(i=>i))}, " +
                    $"launchable={launchable}, placement offers={available}, fitted lots={fit}, " +
                    $"preview rejections={string.Join(", ",reasons.OrderBy(p=>p.Key).Select(p=>$"{p.Key} {p.Value}"))}. " +
                    $"Fitted work faces={faces}, mainland={mainland}, graph-disconnected={disconnected}, " +
                    $"equivalent to unreachable={equivalent}, route unreachable={unreachable}, " +
                    $"route incomplete={incomplete}, reached={reached}, seated access failed={seatedFaceBlocked}. " +
                    $"Seated launch failed={seatedLaunchBlocked}, mission rejected={missionRejected}.");
            }
            var frontage=board.Coast.Beaches(hand.X,hand.Y,false)
                .Where(p=>RidgeConvoy.Fits(board,hand.Kind,p.Landing.X,p.Landing.Y));
            if(BoardingLinks(board,view.HomePad,frontage,hand.Kind).Any(p=>p.Turn.HasValue) &&
                Find(DockCandidates(view,hand)) is { } here)
                return (hand.Id,here);
            var (id,moves)=HomeSlip(view,board.Code+" working port",1);
            foreach(var point in moves)
            {
                Scenario.Order(game,seat,new Directive(Maneuver.March,id,point.X,point.Y,
                    flags:OrderFlags.Direct|OrderFlags.Exact));
                Until(game,Voyage(game,seat,id,point),()=>
                {
                    var step=new Duel.ScenarioPoll(game,seat).Actor(id);
                    return step!=null && At(step,point);
                },$"{board.Code} seat {seat} port approach");
            }
            // Re-read legal occupancy, including any other pier built on
            // the same frontage during the trip.
            view=game.View(seat);
            board=view.Layout;
            hand=Actor(game,seat,id);
            var options=board.Coast.Beaches(hand.X,hand.Y,true)
                .OrderBy(p=>Battlefield.Length(hand.X-p.Service.X,hand.Y-p.Service.Y))
                .Where(p=>DockAvailable(view,hand.Id,p));
            if(Find(options) is { } away) return (id,away);
            throw new InvalidOperationException($"{board.Code} seat {seat} missing reachable fishing port");
        }

        // Two legal coastal economies on the same public chart. Both seats
        // commission, build, launch, survey and collect without fixture edits.
        // A probe of static dock geometry cannot establish access or payment.
        private static void ReliefFishing(RidgeMap chart,bool compact)
        {
            // On compact 68231 the first draw seats a founder inland. Keep
            // the opposed berth survey and its two confirmed coastal homes.
            if(compact) chart=Scenario.Situation.Proposals(chart);
            var d=PortTrial(chart,0,RidgeConfig.Standard.FerryCapacity,compact ? OpposedPortDraw(chart) : null);
            var cfg=d.View(0).Config;
            int[] seats={0,1};
            var moorings=new ShoreSite[seats.Length];
            var crews=new int[seats.Length];
            var boats=new int[seats.Length];
            var nodes=new int[seats.Length];
            var cash=new int[seats.Length];
            var available=new int[seats.Length];
            var goals=new (int X,int Y)[seats.Length];
            foreach(int seat in seats) Order(d,seat,Maneuver.Found,0,(int)WorksAction.Commission);
            Advance(d,cfg.WorksSeat);
            int Budget(Hull kind)=>seats.Max(i=>2*chart.Margin*Duel.Rate/cfg.Speed(kind,d.View(i).Own));
            foreach(int seat in seats)
            {
                var view=d.View(seat);
                Require(cfg.Fog && view.HomeWorks.Online,chart.Code+" missing commissioned harbor services");
                var (worker,p)=WorkingPier(d,seat,requireFerryRamp:true);
                crews[seat]=worker;
                moorings[seat]=p;
                Scenario.Order(d,seat,new Directive(Maneuver.PlaceDock,crews[seat],p.X,p.Y,p.Heading));
            }
            bool ReadyDock(int seat)
            {
                var poll=new Duel.ScenarioPoll(d,seat);
                return poll.OwnCount(Hull.Dock)==1 && poll.First(Hull.Dock).BuildTicks==0;
            }
            Until(d,Budget(Hull.Worker)+cfg.Duration(Hull.Dock),()=>seats.All(ReadyDock),chart.Code+" occupied fishing ports");
            foreach(int seat in seats)
            {
                var dock=Own(d,seat,Hull.Dock);
                var site=moorings[seat];
                Require(At(dock,(site.X,site.Y)) && dock.Heading==site.Heading,chart.Code+" dock changed bearing");
                Order(d,seat,Maneuver.Train,dock.Id,(int)Hull.Skimmer);
            }
            Advance(d,cfg.Duration(Hull.Skimmer)+cfg.DeployTicks);
            foreach(int seat in seats)
            {
                var boat=Own(d,seat,Hull.Skimmer);
                boats[seat]=boat.Id;
                var view=d.View(seat);
                // Rank legal search areas from the occupied berth, with no
                // use of the hostile chart or an undiscovered shoal centre.
                var board=view.Layout;
                var offers=Enumerable.Range(board.DrySites,board.SiteTotal-board.DrySites)
                    .Where(id=>board.WetNode(id) && !view.KnownSeam(id) && view.TryProspect(id,out _))
                    .Select(id=>(Id:id,Goal:Duel.ChartTarget(view,id))).Where(p=>p.Goal.HasValue)
                    .Select(p=>(p.Id,Goal:p.Goal!.Value))
                    .OrderBy(p=>Battlefield.Length(boat.X-p.Goal.X,boat.Y-p.Goal.Y));
                var target=offers.FirstOrDefault(p=>At(boat,p.Goal) ||
                    RidgeFleet.Route(board,boat.X,boat.Y,p.Goal.X,p.Goal.Y,seat)!=null);
                Require(board.WetNode(target.Id),chart.Code+" no navigable undiscovered shoal");
                nodes[seat]=target.Id;
                var goal=target.Goal;
                Require(At(boat,moorings[seat].Berth),chart.Code+" failed launch");
                Require(view.KnownSeam(nodes[seat]) || view.TryProspect(nodes[seat],out var area) &&
                    view.ProspectArea(goal.X,goal.Y)==area,chart.Code+" off-chart prospect");
                goals[seat]=goal;
                if(!At(boat,goal)) March(d,seat,boat.Id,goal);
            }
            Require(nodes[0]!=nodes[1],chart.Code+" private depletion control needs distinct working shoals");
            bool AtGoal(int seat)
            {
                var p=d.CrewStepSample(boats[seat],crews[seat]);
                return (p.X,p.Y)==goals[seat];
            }
            Until(d,Budget(Hull.Skimmer),()=>seats.All(AtGoal),chart.Code+" coastal prospecting");
            foreach(int seat in seats)
            {
                var view=ShelterPacket(d,seat);
                Require(view.Layout.TrySite(nodes[seat],out var site),
                    $"{chart.Code} seat {seat} failed to discover its shoal from {goals[seat]}");
                goals[seat]=(site.X,site.Y);
                if(!AtGoal(seat)) March(d,seat,boats[seat],goals[seat]);
            }
            Until(d,Budget(Hull.Skimmer),()=>seats.All(AtGoal),chart.Code+" close shoal survey");
            foreach(int seat in seats)
            {
                var own=ShelterPacket(d,seat);
                int node=nodes[seat],other=nodes[1-seat];
                available[seat]=Duel.InitialDeposit(d.ResourceFixtureMap,cfg,node,seats.Length);
                Require(own.Observed(node) && own.Remaining[node]==available[seat] &&
                    available[seat]>=cfg.SkimmerLoad && !own.Observed(other) &&
                    own.Remaining[other]==-1,chart.Code+" invalid shoal knowledge");
                cash[seat]=own.Stock;
                Order(d,seat,Maneuver.Gather,boats[seat],node);
            }
            Advance(d,cfg.SkimmerTicks);
            foreach(int seat in seats)
            {
                var view=d.View(seat);
                Require(Actor(d,seat,boats[seat]).Cargo==cfg.SkimmerLoad &&
                    view.Remaining[nodes[seat]]==available[seat]-cfg.SkimmerLoad &&
                    view.Stock==cash[seat] && view.Delivered==0 && view.Remaining[nodes[1-seat]]==-1,
                    chart.Code+" missing cargo, early credit or leaked rival extraction");
            }
            var paid=new bool[seats.Length];
            bool Credited()
            {
                foreach(int seat in seats)
                {
                    if(paid[seat]) continue;
                    var ship=d.CrewStepSample(boats[seat],crews[seat]);
                    if(ship.Cargo!=0) continue;
                    var view=ShelterPacket(d,seat);
                    int due=cfg.SkimmerLoad*cfg.RecoveryRate(false);
                    Require((ship.X,ship.Y)==moorings[seat].Berth && view.Stock==cash[seat]+due/100 &&
                        view.Delivered==due/100 && view.AlloyFraction==due%100 &&
                        view.Remaining[nodes[1-seat]]==-1,chart.Code+" coastal receipt or privacy");
                    paid[seat]=true;
                }
                return paid[0] && paid[1];
            }
            Until(d,Budget(Hull.Skimmer),Credited,chart.Code+" returning workboats");
            Console.WriteLine($"PASS {chart.Code} paid both coastal loads of {cfg.SkimmerLoad} by tick {d.Tick}");
        }

        // A last shot may be possible only opposite a sloping bank. The
        // rectangular projection test misses that station. Probe a tiny
        // range in wire mm and enumerate every candidate independently.
        private static void ReliefLastShot(RidgeMap map)
        {
            var game=Scenario.Open(Arena.Ridge,Side.FarShore,Side.Custodians,RidgeConfig.Standard,false,
                map);
            var sea=map.Coast!;
            int gap=sea.Marine.StandOff,checkedBanks=0;
            const int window=4;
            foreach(var edge in sea.Cuts)
            {
                if(edge.Region>=RidgeMap.Banks || (checkedBanks&(1<<edge.Region))!=0) continue;
                int dx=edge.EndX-edge.X,dy=edge.EndY-edge.Y;
                if(Math.Abs(dx)<Math.Abs(dy)) continue;
                double length=Math.Sqrt((long)dx*dx+(long)dy*dy);
                int x=edge.X+dx/2+(int)Math.Round(dy*gap/length);
                decimal lip=edge.Y+((decimal)dy*(x-edge.X)-gap*(decimal)length-.5m*(Math.Abs(dx)+Math.Abs(dy)))/dx;
                int outside=dx>0 ? (int)Math.Ceiling(lip)-1 : (int)Math.Floor(lip)+1;
                if(!sea.Navigable(x,outside)) continue;
                int y=outside+Math.Sign(dx)*window;
                int nearest=int.MaxValue;
                for(int i=-window;i<=window;i++)
                for(int j=-window;j<=window;j++)
                    if(sea.Navigable(x+i,y+j)) nearest=Math.Min(nearest,i*i+j*j);
                int range=(int)Math.Ceiling(Math.Sqrt(nearest));
                Require(range>0 && range<=window && game.ProbeSeaReach(x,y,range) &&
                    !game.ProbeSeaReach(x,y,range-1),$"{map.Code} last shot near {x}/{y} at {range} mm");
                checkedBanks|=1<<edge.Region;
            }
            Require(checkedBanks==(1<<RidgeMap.Banks)-1,map.Code+" last shot controls missed a bank");
        }

        // Compare the conservative relief bounds with every actual
        // millimetre across a transect. Interior extrema are possible even
        // when the two ends and the middle agree. A flat or purely cardinal
        // estimate must fail a real control on each surveyed bank.
        private static void CoastalReliefChecks(RidgeMap map)
        {
            var sea=map.Coast;
            const int pitch=RidgeMap.ReliefPitch;
            bool invalid=false;
            try { _=sea.SpurPeak(RidgeMap.Banks); }
            catch(ArgumentOutOfRangeException) { invalid=true; }
            Require(invalid,"Out-of-range coastal spur accepted");
            for(int bank=0;bank<RidgeMap.Banks;bank++)
            {
                int sign=bank==0 ? -1 : 1;
                var spur=sea.SpurPeak(bank);
                bool varied=false,missed=false;
                void Strip(int x,int y,bool north)
                {
                    int dx=north ? 0 : 1,dy=north ? 1 : 0;
                    int left=x-2*pitch*dx,top=y-2*pitch*dy;
                    int right=x+2*pitch*dx,bottom=y+2*pitch*dy;
                    if(!sea.Dry(x,y,2*pitch*dx,2*pitch*dy)) return;
                    int lo=int.MaxValue,hi=int.MinValue;
                    for(int t=-2*pitch;t<=2*pitch;t++)
                    {
                        int u=x+t*dx,v=y+t*dy;
                        int h=sea.DryGrade(u,v);
                        lo=Math.Min(lo,h);
                        hi=Math.Max(hi,h);
                        if(map.Grade(u,v)!=h)
                            throw new InvalidOperationException($"Inconsistent coastal grade {map.Code} at {u}/{v}");
                    }
                    int a=sea.DryGrade(left,top),b=sea.DryGrade(right,bottom);
                    var bounds=sea.DryBounds(left,top,right,bottom);
                    Require(bounds==(lo,hi) && sea.DryBounds(x,y,x,y)==(sea.DryGrade(x,y),sea.DryGrade(x,y)),
                        $"Coastal range {map.Code} bank {bank}, {left}/{top} to {right}/{bottom} expected {lo}..{hi}, got {bounds}");
                    varied|=hi-lo>RidgeTactics.SensorHeight;
                    missed|=lo<Math.Min(a,b) || hi>Math.Max(a,b);
                }
                Require(sea.RockRise(spur.X,spur.Y)>0 && !sea.Wet(spur.X,spur.Y),
                    $"{map.Code} missing rock shoulder on bank {bank}");
                Strip(spur.X,spur.Y,true);
                Strip(spur.X,spur.Y,false);
                foreach(var p in sea.OutcropPeaks)
                {
                    if((p.X-OriginX)*sign<0) continue;
                    Require(sea.RockRise(p.X,p.Y)>0 && sea.Dry(p.X,p.Y,0,0),
                        $"Submerged mineral bed {map.Code} {p}");
                    Strip(p.X,p.Y,true);
                    Strip(p.X,p.Y,false);
                }
                int face=OriginX+sign*sea.SideStart;
                for(int n=pitch;n<sea.MaximumNorthSlope && !(varied && missed);n+=pitch)
                    Strip(face-sign*RidgeCoast.DockHalf,sea.ShelfTop-n,true);
                for(int r=sea.SideStart+pitch;r<sea.MaximumSideEnd && !(varied && missed);r+=pitch)
                    Strip(OriginX+sign*r,sea.ShelfTop+RidgeCoast.DockHalf,false);
                Require(varied && missed,$"{map.Code} no coastal relief or nonmonotone control on bank {bank}");
            }
        }

        // Check both occupied crews. The port and boarding ramp may
        // lie on different faces. HomeSlip independently sweeps the
        // worker outward and back with the actual pier in place and
        // checks the sailing leg from its exit to the selected ramp.
        private static void OccupiedPort(RidgeMap map,int draw)
        {
            var pair=map.PairedHomes(draw);
            var trial=Scenario.Open(Arena.Ridge,Side.Custodians,Side.FarShore,survey:map,deployments:draw);
            Scenario.Order(trial,0,Ready);
            Scenario.Order(trial,1,Ready);
            for(int seat=0;seat<trial.SeatCount;seat++)
            {
                var view=trial.View(seat);
                string label=$"{map.Code} seat {seat} home {view.HomePad} draw {draw}";
                Require(view.HomePad==(seat==0 ? pair.First : pair.Second),label+" displaced start");
                var walk=HomeSlip(view,label,1);
                var hand=Actor(trial,seat,walk.id);
                var goal=walk.moves[^1];
                Require(goal!=(hand.X,hand.Y) && RidgeConvoy.Fits(view.Layout,hand.Kind,goal.X,goal.Y),
                    label+" missing legal port approach");
            }
        }

        // Check current production surveys at both widths and resource
        // densities. A rectangle-only implementation mislabels the two
        // half-cells of every oblique cut.
        private static void ReliefContours()
        {
            foreach(int seed in new[]{68231,615,972,25619})
            foreach(bool compact in new[]{false,true})
            foreach(bool expanded in new[]{false,true})
            {
                var map=RidgeMap.Generate(seed,compact,expanded:expanded);
                var sea=map.Coast;
                Require(!sea.Cuts.IsEmpty && RidgeMap.TryBlueprint(map.Blueprint(),out var copy) &&
                    copy.SameSurvey(map) && copy.Coast.Cuts.ToArray().SequenceEqual(sea.Cuts.ToArray()) &&
                    copy.Coast.OutcropPeaks.SequenceEqual(sea.OutcropPeaks) &&
                    copy.Coast.Seams.SequenceEqual(sea.Seams) && copy.Coast.Shoals.SequenceEqual(sea.Shoals),
                    map.Code+" coast or resource drift after reload");
                CoastalReliefChecks(map);
                if(seed==68231 && expanded)
                {
                    ReliefLastShot(map);
                    ReliefFishing(map,compact);
                }
                foreach(var p in sea.Seams)
                    Require(sea.Dry(p.X,p.Y,Clearance,Clearance),map.Code+" submerged resource");
                foreach(var p in sea.Shoals)
                    Require(sea.Navigable(p.X,p.Y),map.Code+" stranded fishing slip");
                // Cover every offered home with a real occupied draw.
                // WalkSlips separately exercises every pairing in full.
                var checkedHomes=new System.Collections.Generic.HashSet<int>();
                for(int draw=0;draw<map.PairedDrawCount;draw++)
                {
                    var pair=map.PairedHomes(draw);
                    if(checkedHomes.Contains(pair.First) && checkedHomes.Contains(pair.Second))continue;
                    OccupiedPort(map,draw);
                    checkedHomes.Add(pair.First);
                    checkedHomes.Add(pair.Second);
                }
                Require(checkedHomes.Count>0,map.Code+" no occupied port draws");
                // Measure the two actual junctions between the northern
                // shelf and the flanks. A shelf-wide box also catches
                // promontories and returning folds well beyond each join.
                // Either a cardinal elbow or a reversal at the tie fails.
                int rounded=0;
                var incoming=sea.Cuts.ToArray().ToDictionary(c=>(c.EndX,c.EndY));
                foreach(var b in sea.Cuts)
                {
                    if(b.Region>=RidgeMap.Banks || b.Y>=sea.ShelfTop ||
                        Math.Abs(b.X-OriginX)!=sea.SideStart || !incoming.TryGetValue((b.X,b.Y),out var a))
                        continue;
                    long dot=(long)(a.EndX-a.X)*(b.EndX-b.X)+(long)(a.EndY-a.Y)*(b.EndY-b.Y);
                    Require(dot>0 && a.Region==b.Region,
                        $"{map.Code} squared or detached headland at {b.X}/{b.Y}");
                    rounded|=1<<b.Region;
                }
                Require(rounded==(1<<RidgeMap.Banks)-1,map.Code+" missing headland turn");
                int inside=0,nearJoin=0;
                foreach(var edge in sea.Cuts)
                {
                    int dx=edge.EndX-edge.X,dy=edge.EndY-edge.Y;
                    Require(dx!=0 && dy!=0 && !sea.Wet(edge.X,edge.Y) && !sea.Wet(edge.EndX,edge.EndY) &&
                        map.Grade(edge.X,edge.Y)==sea.DryGrade(edge.X,edge.Y) &&
                        map.Grade(edge.EndX,edge.EndY)==sea.DryGrade(edge.EndX,edge.EndY),
                        map.Code+" discontinuous bank");
                    // Interpolate the middle station independently. Round
                    // towards dry ground, then step a single mm seaward.
                    bool horizontal=Math.Abs(dx)>=Math.Abs(dy);
                    int run=horizontal ? dx : dy,rise=horizontal ? dy : dx;
                    int axis=run/2,sign=horizontal ? Math.Sign(run) : -Math.Sign(run);
                    decimal line=(decimal)rise*axis/run;
                    int off=(int)(sign>0 ? Math.Ceiling(line) : Math.Floor(line));
                    int x=edge.X+(horizontal ? axis : off),y=edge.Y+(horizontal ? off : axis);
                    int wx=x-(horizontal ? 0 : sign),wy=y-(horizontal ? sign : 0);
                    Require(!sea.Wet(x,y) && sea.Dry(x,y,0,0) && sea.Depth(x,y)==0 &&
                        map.Grade(x,y)==sea.DryGrade(x,y) && sea.Wet(wx,wy) && !sea.Dry(wx,wy,0,0) &&
                        sea.Depth(wx,wy)==RidgeCoast.Sounding(1) && map.Grade(wx,wy)==RidgeCoast.Water &&
                        sea.IntersectsDry(wx,wy,x,y) && !sea.IntersectsDry(wx,wy,x,y,0,1) &&
                        sea.IntersectsDry(x,y,wx,wy),$"{map.Code} shore split {x}/{y} to {wx}/{wy}");
                    if(!sea.LandIndex.Contains(x,y) && !sea.WaterIndex.Contains(wx,wy)) inside++;
                    // The old shortcut assumed that everything within
                    // the slope strip was dry. Exercise both directions.
                    if(wy>sea.ShelfTop-RidgeCoast.Slope && Math.Abs(wx-OriginX)<sea.SideEnd)
                    {
                        Require(!sea.CutsClear(wx,wy,wx,wy,0,0) && !sea.CutsClear(x,y,x,y,0,0,true) &&
                            !sea.CutsClear(x,y,wx,wy,0,0) && !sea.CutsClear(wx,wy,x,y,0,0,true),
                            $"{map.Code} missed a submerged triangle at {wx}/{wy}");
                        nearJoin++;
                    }
                }
                Require(inside>0 && nearJoin>0,map.Code+" missing rectangle-only or slope-strip rejection control");
            }
        }

        // A survey may end in a dry sill. Independently test the actual
        // bed, sailing chart and both lips, including a falsely claimed
        // closure or opening and a one-cell width error on the same world.
        private static void OutletContact(RidgeMap map)
        {
            var sea=map.Coast;
            const int pitch=RidgeMap.ReliefPitch;
            int top=sea.ShelfTop,entry=map.MainY-RidgeMap.DrainageStart;
            bool Cut(int x,int y)=>map.ReliefSurface.Sample(x,y)<=RidgeCoast.Water;
            bool North(int half)
            {
                if(half<0 || half%pitch!=0)return false;
                if(half==0)return !Cut(OriginX,top) && !sea.Wet(OriginX,top-1) &&
                    map.Grade(OriginX,top)>RidgeCoast.Water;
                bool Contact(int x)=>!sea.Wet(x,top) && sea.Wet(x,top-1) && !sea.Navigable(x,top) &&
                    map.Grade(x,top)==sea.Bed(x,top) && map.Grade(x,top)<RidgeCoast.Water &&
                    map.Grade(x,top-1)==RidgeCoast.Water &&
                    map.Grade(x,top+1)==map.ReliefSurface.Sample(x,top+1);
                for(int x=OriginX-half+pitch;x<OriginX+half;x+=pitch)
                    if(!Cut(x,top) || !Contact(x))return false;
                return Contact(OriginX+1-half) && Contact(OriginX+half-1) &&
                    !sea.Wet(OriginX-half,top-1) && !sea.Wet(OriginX+half,top-1);
            }
            bool South(int half)
            {
                if(half<0 || half%pitch!=0)return false;
                if(half==0)return !Cut(OriginX,entry) && !map.RiverWet(OriginX,entry+1) && map.SoundSpine==0;
                if(map.SoundSpine<half)return false;
                for(int x=OriginX-half+pitch;x<OriginX+half;x+=pitch)
                    if(!Cut(x,entry) || !map.RiverWet(x,entry+1))return false;
                return map.RiverWet(OriginX-half,map.MainY) && map.RiverWet(OriginX+half,map.MainY) &&
                    !map.RiverWet(OriginX-half-1,map.MainY) && !map.RiverWet(OriginX+half+1,map.MainY);
            }
            int n=map.NorthOutletHalf,s=map.SouthOutletHalf;
            Require(North(n) && !North(n==0 ? pitch : 0) && !North(n+pitch),
                $"{map.Code} north contact at {top}, half width {n} mm");
            Require(South(s) && !South(s==0 ? pitch : 0) && !South(s+pitch),
                $"{map.Code} south contact at {entry}, half width {s} mm");
        }

        // The outlines and terrain cells are public. Check the edge itself
        // and one millimetre to either side, including the short island faces.
        private static (bool Rock,bool Shoulder) ShoreContours(RidgeMap map,RidgeCoast? original=null)
        {
            var sea=map.Coast ?? throw new InvalidOperationException("Missing shore in seat report");
            if(original!=null)
                Require(sea.Land.SequenceEqual(original.Land) && sea.Rocks.SequenceEqual(original.Rocks) &&
                    sea.Shores.ToArray().SequenceEqual(original.Shores.ToArray()) &&
                    sea.Cuts.ToArray().SequenceEqual(original.Cuts.ToArray()),map.Code+" changed coastal survey");
            foreach(var edge in sea.Shores)
            {
                var lip=edge.At(edge.Length/2);
                var dry=lip.At(-1);
                var wet=lip.At(1);
                Require(sea.Dry(dry.X,dry.Y,0,0) && sea.Dry(lip.X,lip.Y,0,0) &&
                    map.Grade(lip.X,lip.Y)==sea.DryGrade(lip.X,lip.Y) && sea.Wet(wet.X,wet.Y) &&
                    sea.Depth(wet.X,wet.Y)>0 && sea.Bed(wet.X,wet.Y)<RidgeCoast.Water &&
                    map.Grade(wet.X,wet.Y)==RidgeCoast.Water && map.Blocked(wet.X,wet.Y) &&
                    !sea.Navigable(wet.X,wet.Y),map.Code+$" wet/dry split at {lip.X}/{lip.Y}");
            }
            // Choose the rock, raised shoulder and clear water independently.
            // The same navigable endpoints need not straddle all three.
            var barriers=map.TerrainRows.ToArray().Concat(map.LotRows.ToArray()).ToArray();
            bool IslandRay(int x,int y,bool raised)
            {
                if(!sea.Island(x,y) || !sea.Dry(x,y,0,0) ||
                    raised && map.Grade(x,y)<=RidgeCoast.Water+RidgeTactics.SensorHeight) return false;
                foreach(bool across in new[]{false,true})
                {
                    (int X,int Y) Point(int offset)=>across ? (x+offset,y) : (x,y+offset);
                    (int X,int Y) Water(int sign)
                    {
                        var p=(X:x,Y:y);
                        while(p.X>=sea.Left && p.X<=sea.Right && p.Y>=sea.Top && p.Y<=sea.Bottom &&
                            !sea.Navigable(p.X,p.Y))
                            p=Point((across ? p.X-x : p.Y-y)+sign*RidgeMap.ReliefPitch);
                        return p;
                    }
                    var a=Water(-1);
                    var b=Water(1);
                    if(!sea.Navigable(a.X,a.Y) || !sea.Navigable(b.X,b.Y)) continue;
                    if(raised && barriers.Any(r=>a.X<=r.R && b.X>=r.L && a.Y<=r.B && b.Y>=r.T)) continue;
                    Require(map.Visible(a.X,a.Y,b.X,b.Y)==raised && map.Visible(b.X,b.Y,a.X,a.Y)==raised &&
                        !map.FireLine(a.X,a.Y,b.X,b.Y) && !map.FireLine(b.X,b.Y,a.X,a.Y) &&
                        !sea.Clear(a.X,a.Y,b.X,b.Y),$"{map.Code} island {x}/{y} raised={raised} {a} to {b}");
                    return true;
                }
                return false;
            }
            bool rock=false,shoulder=false;
            foreach(var r in sea.Rocks)
            {
                rock|=IslandRay((r.L+r.R)/2,(r.T+r.B)/2,false);
                if(rock) break;
            }
            foreach(var area in sea.Islands)
            {
                for(int x=area.L;x<=area.R && !shoulder;x+=RidgeMap.ReliefPitch)
                for(int row=area.T;row<=area.B && !shoulder;row+=RidgeMap.ReliefPitch)
                    shoulder=IslandRay(x,row,true);
                if(shoulder) break;
            }
            bool OpenWater()
            {
                int gap=sea.Marine.StandOff;
                for(int y=sea.Top+gap;y<sea.ShelfTop;y+=gap)
                for(int x=sea.Left+gap;x+gap<sea.Right;x+=gap)
                {
                    if(!sea.Navigable(x,y) || !sea.Navigable(x+gap,y) ||
                        !sea.Navigable(x+gap/2,y) ||
                        barriers.Any(r=>x<=r.R && x+gap>=r.L && r.T<=y && r.B>=y)) continue;
                    Require(sea.Clear(x,y,x+gap,y) && map.FireLine(x,y,x+gap,y) &&
                        map.FireLine(x+gap,y,x,y),$"{map.Code} clear water fire {x}/{y}");
                    return true;
                }
                return false;
            }
            Require(OpenWater(),map.Code+" missing navigable open water");
            for(int id=0;id<map.SpanCount;id++)
                Require(!map.BridgeCoordinate(id,sea.ShelfTop-1,sea.ShelfTop-1),
                    map.Code+" allowed a bridge beyond the bank");
            Require(!map.BridgeCoordinate(map.SpanCount,sea.ShelfTop),map.Code+" unknown bridge");
            OutletContact(map);
            return (rock,shoulder);
        }

        // Clamped near and far faces used to erase every erosion station
        // across 60 m of the inner arm and 44 m of the outer headland.
        // Trace the production chords in their own alongshore direction.
        private static bool FoldedReach(RidgeMap map,bool outer,int start,int end,bool original)
        {
            var sea=map.Coast;
            // A return has two oppositely directed lips over the same
            // station interval. Reject mixed cuts from adjacent landforms.
            var lips=new System.Collections.Generic.List<(int A,int U,int B,int V,bool Front)>();
            void Face(int x,int y,int u,int v,int region)
            {
                if(outer)
                {
                    if(region!=0 || Math.Min(x,u)<OriginX-sea.SideStart ||
                        Math.Max(y,v)>=sea.ShelfTop || x==u)return;
                    lips.Add(x<u ? (x,y,u,v,true) : (u,v,x,y,false));
                }
                else
                {
                    if(region!=1 || Math.Min(x,u)<OriginX+sea.SideStart || y==v)return;
                    lips.Add(v<y ? (v,u,y,x,true) : (y,x,v,u,false));
                }
            }
            foreach(var face in sea.Shores)
            {
                var p=face.At(face.Length);
                Face(face.X,face.Y,p.X,p.Y,face.Region);
            }
            foreach(var face in sea.Cuts)Face(face.X,face.Y,face.EndX,face.EndY,face.Region);
            var opposite=lips.Where(p=>!p.Front).ToLookup(p=>(p.A,p.B));
            var chain=lips.Where(p=>p.Front && (!outer || Math.Max(p.U,p.V)<sea.BaseY) &&
                opposite[(p.A,p.B)].Any(q=>q.U>=p.U && q.V>=p.V && (q.U>p.U || q.V>p.V)))
                .OrderBy(p=>p.A).ToArray();
            int length=end-start;
            if(chain.Length==0 || chain[^1].B-chain[0].A<length)
            {
                Console.WriteLine($"FOLD no matching reach {map.SurveyStamp:X16} outer={outer} edges={chain.Length}");
                return false;
            }
            for(int j=1;j<chain.Length;j++)
                Require((chain[j-1].B,chain[j-1].V)==(chain[j].A,chain[j].U),
                    $"{map.Code} disconnected or overlapping fold at {chain[j].A}");
            // Keep the prior range if the same arm covers it. Otherwise
            // fix the window by extent alone, before measuring any result.
            bool retained=original && chain[0].A<=start && chain[^1].B>=end;
            if(!retained)
            {
                start=chain[0].A+(chain[^1].B-chain[0].A-length)/2;
                end=start+length;
            }
            // Both selected lips are dry at increasing transverse mm.
            int Cross((int A,int U,int B,int V,bool Front) p,int at)
            {
                long n=(long)(p.V-p.U)*(at-p.A);
                int d=p.B-p.A;
                return p.U+(int)(n/d+(n%d>0 ? 1 : 0));
            }
            int At(int s)=>Cross(chain.First(p=>p.A<=s && s<=p.B),s);
            var points=chain.Where(p=>p.A>start && p.A<end).ToDictionary(p=>p.A,p=>p.U);
            points.Add(start,At(start));
            points.Add(end,At(end));
            Console.WriteLine($"FOLD witness {map.SurveyStamp:X16} seed={map.SourceSeed} outer={outer} interval={start}/{end}");

            // A translated or tilted wall also fails. Look for more than
            // one cell of transverse relief between the end bearings.
            bool Curved(Func<int,int> across)
            {
                int first=across(start),span=across(end)-first;
                return points.Keys.Any(s=>Math.Abs((long)(across(s)-first)*(end-start)-
                    (long)span*(s-start))>(long)RidgeMap.ReliefPitch*(end-start));
            }
            bool haveEnds=points.ContainsKey(start) && points.ContainsKey(end);
            long pitchArea=(long)RidgeMap.ReliefPitch*(end-start);
            long deviation=haveEnds ? points.Max(p=>Math.Abs((long)(p.Value-points[start])*(end-start)-
                (long)(points[end]-points[start])*(p.Key-start))) : -1;
            string stations=string.Join(" ",points.OrderBy(p=>p.Key).Select(p=>$"{p.Key}/{p.Value}"));
            Require(points.ContainsKey(start) && points.ContainsKey(end) &&
                Curved(s=>points[s]) && !Curved(s=>points[start]+(s-start)/2),
                $"{map.Code} loss of shoreline curvature survey={map.SurveyStamp:X16} outer={outer} " +
                $"start={start}/{points.ContainsKey(start)} end={end}/{points.ContainsKey(end)} " +
                $"deviationMm2={deviation} thresholdMm2={pitchArea} stations={stations}");
            foreach(var (at,across) in points)
            {
                bool Wet(int offset)=>outer ? sea.Wet(at,across+offset) : sea.Wet(across+offset,at);
                Require(Wet(-1) && !Wet(1),map.Code+" detached waterline");
            }
            if(outer)
            {
                Console.WriteLine($"PASS {map.Code} headland curvature and opposing tide contacts at {points.Count} stations");
                return true;
            }
            // A new arm has a new fairway. Fix it midway to the mainland
            // at the centre row. Never search by sailing or draft results.
            int lane=1391116;
            if(!retained)
            {
                int row=start+length/2,lee=At(row);
                var shore=lips.Where(p=>!p.Front && p.A<=row && row<p.B)
                    .Select(p=>Cross(p,row)).Where(x=>x<lee).ToArray();
                Require(shore.Length==1,$"{map.Code} missing or ambiguous opposing mainland");
                lane=shore[0]+(lee-shore[0])/2;
            }
            Require(sea.Clear(lane,start,lane,end) && sea.Clear(lane,end,lane,start) &&
                points.Keys.All(s=>sea.Depth(lane,s)>=RidgeCoast.Draft),
                $"{map.Code} return passage silted up at {lane}/{start} to {lane}/{end}");
            Console.WriteLine($"PASS {map.Code} inner shore, opposing tide contacts and two-way draft at {points.Count} stations");
            return true;
        }

        private static void CheckFold(int seed,bool outer,int start,int end)
        {
            var original=RidgeMap.Generate(seed,false,RidgeConfig.Standard.CoverCount);
            if(FoldedReach(original,outer,start,end,true))return;
            // Only structurally absent reaches return false. A real
            // straight, detached or silted reach must stop immediately.
            PassageBoard(m=>FoldedReach(m,outer,start,end,false),
                outer ? "44 m exposed headland" : "60 m sheltered return");
        }

        private static void ReturnShore()=>CheckFold(-512811929,false,-850000,-790000);
        private static void OuterHeadland()=>CheckFold(57040387,true,-44000,0);

        internal static void ShoreAgreement()
        {
            ReturnShore();
            OuterHeadland();
            ShoreDispatch();
        }

        internal static IEnumerable<Checks.Family> ShoreAgreementFamilies()
        {
            yield return Checks.Family.Probe(ReturnShore,"shore.return-fold");
            yield return Checks.Family.Probe(OuterHeadland,"shore.outer-headland");
            // Both widths supply the actual rock and shoulder witnesses for
            // each seat. Keep their four saved dispatches in one verdict.
            yield return Checks.Family.Probe(ShoreDispatch,"shore.dispatch");
        }

        internal sealed record ShoreDispatchLot(int X,int Y,int Heading);
        internal sealed record ShoreDispatchInputs(int Seed,bool Compact,int Seat,int Tick,int Worker,
            ShoreDispatchLot Mainland,ShoreDispatchLot Refused,ShoreDispatchLot Coast,ShoreDispatchLot Island,
            int PointerX,int PointerY,int DryLength,int BeachDx,int BeachDy,string CoastIdentity);

        private static string CoastIdentity(RidgeCoast coast) =>
            ScenarioFiles.Hash(System.Text.Encoding.UTF8.GetBytes(ScenarioFiles.Json(new
            {
                coast.Left,coast.Right,coast.Top,coast.Bottom,coast.ShelfTop,
                land=coast.Land.ToArray().Select(r=>new{r.L,r.T,r.R,r.B}),
                rocks=coast.Rocks.ToArray().Select(r=>new{r.L,r.T,r.R,r.B}),
                shores=coast.Shores.ToArray().Select(r=>new{r.X,r.Y,r.DX,r.DY,r.Length,r.Region}),
                cuts=coast.Cuts.ToArray().Select(r=>new{r.X,r.Y,r.EndX,r.EndY,r.Region,r.ApronDepth})
            })));

        internal static (Duel Game,ShoreDispatchInputs Inputs) AuthorShoreDispatch(bool compact,int seat)
        {
            if((uint)seat>=RidgeCapacity.PairedSeats) throw new ArgumentOutOfRangeException(nameof(seat));
            int seed=compact ? 615 : 68231;
            var cfg=Preset((GridField("startAlloy"),1200),(GridField("startingWorkers"),1),
                (GridField("startingGuards"),0),(GridField("weatherTicks"),0));
            var original=RidgeMap.Generate(seed,compact);
            var survey=Scenario.Situation.Proposals(original);
            var game=Scenario.Open(Arena.Ridge,Side.FarShore,Side.Custodians,cfg,false,survey);
            Require(game.Apply(0,Ready) && game.Apply(1,Ready),"Shore readiness");
            game.Step();
            // The old second-seat branch inherits the first foundation.
            // Reproduce that exact occupied prefix while authoring its cut.
            if(seat==1)
            {
                var prefix=PrepareShoreDispatch(game,original,seed,compact,0);
                CheckShoreDispatch(game,prefix.Inputs,prefix.Contours);
            }
            return (game,PrepareShoreDispatch(game,original,seed,compact,seat).Inputs);
        }

        private static (ShoreDispatchInputs Inputs,(bool Rock,bool Shoulder) Contours) PrepareShoreDispatch(
            Duel game,RidgeMap original,int seed,bool compact,int seat)
        {
            var sea=original.Coast;
            var contours=ShoreContours(ShelterPacket(game,seat).Layout,sea);
            Require(original.ShelfTop==sea.ShelfTop &&
                original.Grade(OriginX,original.ShelfTop)==sea.Bed(OriginX,original.ShelfTop),
                original.Code+" disconnected inland drainage");
            var ground=game.View(seat).Layout;
            var map=ground.Survey;
            var depot=ground.Scale.Site(Hull.Depot);
            int id=Own(game,seat,Hull.Worker).Id;
            // A rotated footing may need an inland setback. Locate
            // the first supported station and the next millimetre
            // outside it, using the matching physical shore normal.
            (ShoreSite lip,RidgeSite valid,RidgeSite refused) Mainland()
            {
                var hand=Own(game,seat,Hull.Worker);
                foreach(var p in sea.Beaches(OriginX,sea.Top,true)
                    .Where(p=>!sea.Disconnected(hand.X,hand.Y,p.Service.X,p.Service.Y)).OrderBy(p=>p.Y))
                {
                    RidgeSite Lot(int distance)
                    {
                        var q=p.At(-distance);
                        return new RidgeSite(0,seat,Hull.Depot,q.X,q.Y,p.Heading,ground.Scale);
                    }
                    int rejected=0;
                    for(int depth=depot.HalfY;depth<=depot.HalfY+p.Pier.WetLength;depth+=RidgeMap.ReliefPitch)
                    {
                        if(!ground.Fits(Lot(depth))) { rejected=depth;continue; }
                        int low=rejected,high=depth;
                        while(high-low>1)
                        {
                            int mid=(low+high)/2;
                            if(ground.Fits(Lot(mid))) high=mid; else low=mid;
                        }
                        var planned=Lot(high);
                        var invalid=Lot(low);
                        if(!RidgeSiting.WorkFaces(ground,planned).Contains(planned.Approach(0)) ||
                            Math.Abs(planned.X-invalid.X)+Math.Abs(planned.Y-invalid.Y)!=1) break;
                        return (p,planned,invalid);
                    }
                }
                throw new InvalidOperationException($"{map.Code} missing supported shore depot {seat}");
            }
            var (shore,site,bad)=Mainland();
            game.StageReach(id,site.Approach(0));
            var v=ShelterPacket(game,seat);
            // An island row is a rib of dry ground. Its centre can
            // be a rock, a steep slope or the tip of the island.
            // Use only the worker's decoded survey to fix a legal
            // destination before testing selection or dispatch.
            var hand=v.Units.Single(c=>c.Id==id);
            RidgeSite IslandLot()
            {
                var chart=v.Layout;
                var coast=chart.Coast;
                int detached=0,supported=0;
                bool Suitable(RidgeSite candidate)
                {
                    if(!coast.Disconnected(hand.X,hand.Y,candidate.X,candidate.Y)) return false;
                    detached++;
                    if(!chart.Fits(candidate)) return false;
                    supported++;
                    var faces=RidgeSiting.WorkFaces(chart,candidate).ToArray();
                    return faces.Length>0 && faces.All(f=>coast.Disconnected(hand.X,hand.Y,f.X,f.Y));
                }
                foreach(var a in coast.Islands)
                {
                    var middle=RidgeSiting.Site(chart,0,seat,Hull.Depot,(a.L+a.R)/2,(a.T+a.B)/2);
                    if(Suitable(middle)) return middle;
                }
                Console.WriteLine($"ISLAND {map.Code} seat={seat} rib centres detached={detached} supported={supported}");
                foreach(var a in coast.Islands)
                for(int y=a.T;y<=a.B;y+=RidgeMap.ReliefPitch)
                for(int x=a.L;x<=a.R;x+=RidgeMap.ReliefPitch)
                for(int h=0;h<RidgeHeading.HalfTurn;h+=RidgeHeading.QuarterTurn)
                {
                    var candidate=RidgeSiting.Site(chart,0,seat,Hull.Depot,x,y,h);
                    if(Suitable(candidate)) return candidate;
                }
                throw new InvalidOperationException($"{map.Code} seat {seat} no isolated depot with a work face, "+
                    $"ribs={coast.Islands.Length} detached={detached} supported={supported} from {hand.X}/{hand.Y}");
            }
            var pointer=shore.At(shore.Pier.DryLength-1);
            static ShoreDispatchLot Point(RidgeSite lot)=>new(lot.X,lot.Y,lot.Heading);
            var inputs=new ShoreDispatchInputs(seed,compact,seat,game.Tick,id,Point(site),Point(bad),
                new ShoreDispatchLot(shore.X,shore.Y,shore.Heading),Point(IslandLot()),pointer.X,pointer.Y,
                shore.Pier.DryLength,shore.DX,shore.DY,CoastIdentity(sea));
            return (inputs,contours);
        }

        internal static void ShoreDispatch()
        {
            var rock=new bool[RidgeCapacity.PairedSeats];
            var raised=new bool[RidgeCapacity.PairedSeats];
            foreach(bool compact in new[]{false,true})
            for(int seat=0;seat<RidgeCapacity.PairedSeats;seat++)
            {
                var (game,inputs)=Scenario.Situation.Load<ShoreDispatchInputs>(
                    $"shore-dispatch-{(compact ? "compact" : "wide")}-{seat}");
                Require(inputs.Compact==compact && inputs.Seat==seat && inputs.Seed==(compact ? 615 : 68231),
                    "Saved shore branch changed its survey or seat");
                var cover=CheckShoreDispatch(game,inputs);
                rock[seat]|=cover.Rock;
                raised[seat]|=cover.Shoulder;
            }
            // Require each independent physical control in both seat reports.
            Require(rock.All(ok=>ok) && raised.All(ok=>ok),"Generated charts lack island rock or exposed shoulder controls");
        }

        private static (bool Rock,bool Shoulder) CheckShoreDispatch(Duel game,ShoreDispatchInputs inputs,
            (bool Rock,bool Shoulder)? authoredContours=null)
        {
            int seat=inputs.Seat,id=inputs.Worker;
            Require(game.Tick==inputs.Tick && game.Tick==1+seat && game.SourceSeed==inputs.Seed &&
                game.AllActiveSeatsReady && game.StagedSource,
                "Saved shore dispatch missed its occupied pre-order boundary");
            var cfg=game.Config;
            var ground=game.View(seat).Layout;
            var map=ground.Survey;
            var sea=map.Coast;
            Require(map.ShelfTop==sea.ShelfTop && map.Grade(OriginX,map.ShelfTop)==sea.Bed(OriginX,map.ShelfTop),
                map.Code+" disconnected inland drainage");
            var v=ShelterPacket(game,seat);
            var coast=v.Layout.Coast;
            Require(CoastIdentity(coast)==inputs.CoastIdentity,
                map.Code+" restored seat coastline differs from the independently generated coast");
            var cover=authoredContours??ShoreContours(v.Layout);
            var hand=v.Units.Single(c=>c.Id==id && c.Seat==seat && c.Kind==Hull.Worker);
            var hidden=SeatPacket(game.View(1-seat));
            RidgeSite Lot(ShoreDispatchLot p)=>new(0,seat,Hull.Depot,p.X,p.Y,p.Heading,ground.Scale);
            var site=Lot(inputs.Mainland);
            var bad=Lot(inputs.Refused);
            var coastLot=Lot(inputs.Coast);
            var island=Lot(inputs.Island);
            var lot=(site.X,site.Y);
            var pointer=(X:inputs.PointerX,Y:inputs.PointerY);
            var candidates=coast.Beaches(OriginX,coast.Top,true);
            int sourceIndex=candidates.FindIndex(shore=>
                (shore.X,shore.Y,shore.Heading)==(coastLot.X,coastLot.Y,coastLot.Heading) &&
                (shore.DX,shore.DY)==(inputs.BeachDx,inputs.BeachDy) &&
                shore.Pier.DryLength==inputs.DryLength && shore.At(inputs.DryLength-1)==pointer);
            Require(sourceIndex>=0,map.Code+" restored source beach, pier or snap pointer changed");
            var source=candidates[sourceIndex];
            Require(!coast.Disconnected(hand.X,hand.Y,source.Service.X,source.Service.Y),
                map.Code+" restored source beach, pier or snap pointer changed");
            Require(At(hand,site.Approach(0)) && v.Stock==cfg.StartAlloy && hand.FoundationId==0 &&
                !hand.Placement && Math.Abs(site.X-bad.X)+Math.Abs(site.Y-bad.Y)==1 &&
                (seat==0 || game.View(0).Units.Any(c=>c.Seat==0 && c.Kind==Hull.Depot && c.BuildTicks>0)),
                "Saved shore cut lost the worker, 1 mm edge or earlier foundation");
            void Reject(RidgeSite denied)
            {
                Require(!v.Layout.Fits(denied) &&
                    RidgeSiting.SelectBuilder(v,new[]{id},Hull.Depot,denied.X,denied.Y,out var why,heading:denied.Heading)==null &&
                    why.Length>0 && !game.Apply(seat,new Directive(Maneuver.PlaceDepot,id,denied.X,denied.Y,denied.Heading)) &&
                    game.View(seat).Stock==v.Stock,map.Code+$" accepted invalid lot {denied.X}/{denied.Y}");
            }
            Reject(bad);
            Reject(coastLot);
            var islandFaces=RidgeSiting.WorkFaces(v.Layout,island).ToArray();
            Require(v.Layout.Fits(island) && v.Layout.Coast.Disconnected(hand.X,hand.Y,island.X,island.Y) &&
                islandFaces.Length>0 && islandFaces.All(f=>v.Layout.Coast.Disconnected(hand.X,hand.Y,f.X,f.Y)),
                map.Code+" saved island lot lost its detached work frontage");
            var face=islandFaces[0];
            Require(Duel.FieldRoute(hand.X,hand.Y,face.X,face.Y,v.Layout,Hull.Worker)==null,
                $"{map.Code} seat {seat} reached detached island work face {face}");
            Require(RidgeSiting.SelectBuilder(v,new[]{id},Hull.Depot,island.X,island.Y,
                out var reason,heading:island.Heading)?.Id==id && reason.Length==0,
                $"{map.Code} seat {seat} refused supported island lot {island.X}/{island.Y}: {reason}");
            Scenario.Order(game,seat,new Directive(Maneuver.PlaceDepot,id,island.X,island.Y,island.Heading));
            var awaiting=ShelterPacket(game,seat);
            var assigned=awaiting.Units.Single(c=>c.Id==id);
            Require(assigned.RouteHeld && assigned.Standby==Standby.NoLane && assigned.FoundationId==0 &&
                assigned.Placement && assigned.State==Work.Build && assigned.PlannedKind==Hull.Depot &&
                (assigned.PlannedX,assigned.PlannedY,assigned.PlannedHeading)==(island.X,island.Y,island.Heading) &&
                assigned.PaidAlloy==cfg.Price(Hull.Depot) &&
                awaiting.Stock==v.Stock-cfg.Price(Hull.Depot) && hidden.SequenceEqual(SeatPacket(game.View(1-seat))),
                map.Code+" unreachable island advanced, leaked or charged incorrectly");
            Order(game,seat,Maneuver.Stop,id);
            Require(game.View(seat).Stock==v.Stock,map.Code+" held job did not release payment");
            Order(game,seat,Maneuver.Stop,id);
            Require(game.View(seat).Stock==v.Stock && hidden.SequenceEqual(SeatPacket(game.View(1-seat))),
                map.Code+" repeated stop paid twice or disclosed the island reservation");
            Require(v.Layout.Coast!.TryDock(pointer.X,pointer.Y,out var dock,inputs.DryLength) &&
                dock.Region==source.Region && dock.Heading==coastLot.Heading &&
                v.Layout.Coast.TryDock(dock.X,dock.Y,out _,0,dock.Heading) &&
                !v.Layout.Coast.TryDock(pointer.X,pointer.Y,out _,0,dock.Heading) &&
                !game.Apply(seat,new Directive(Maneuver.PlaceDock,id,pointer.X,pointer.Y,dock.Heading)) &&
                game.View(seat).Stock==v.Stock,map.Code+" preview assistance changed a submitted order");
            Require(RidgeSiting.SelectBuilder(v,new[]{id},Hull.Depot,lot.X,lot.Y,out var need,heading:site.Heading)?.Id==id &&
                need.Length==0 && RidgeSiting.WorkFaces(v.Layout,site).Contains(site.Approach(0)),
                map.Code+" dry lip has no builder or service face");
            var order=new Directive(Maneuver.PlaceDepot,id,lot.X,lot.Y,site.Heading);
            Scenario.Order(game,seat,order);
            var paid=ShelterPacket(game,seat);
            var worker=paid.Units.Single(c=>c.Id==id);
            Require((worker.PlannedX,worker.PlannedY)==lot && paid.Stock==v.Stock-cfg.Price(Hull.Depot) &&
                hidden.SequenceEqual(SeatPacket(game.View(1-seat))),map.Code+" quote, location or disclosure");
            Order(game,seat,Maneuver.Stop,id);
            Require(game.View(seat).Stock==v.Stock,map.Code+" cancelled site charged");
            Scenario.Order(game,seat,order);
            game.Step();
            var built=ShelterPacket(game,seat);
            var foundation=built.Units.Single(c=>c.Seat==seat && c.Kind==Hull.Depot);
            Require(At(foundation,lot) && foundation.Heading==site.Heading && foundation.BuildTicks>0 && built.Stock==paid.Stock &&
                !built.Layout.Fits(site) && built.Layout.Structures.Any(b=>b.Id==foundation.Id &&
                    (b.X,b.Y,b.HalfX,b.HalfY)==(lot.X,lot.Y,site.HalfX,site.HalfY)),
                map.Code+" moved, resized, overlapping or unpaid foundation");
            Console.WriteLine($"PASS {map.Code} seat {seat}, {sea.Shores.Length} straight edges and {sea.Cuts.Length} cuts, inlet seam, island rock={cover.Rock} shoulder={cover.Shoulder}, open water, dock snap, depot {lot} and 1 mm denial");
            return cover;
        }
    }
}
