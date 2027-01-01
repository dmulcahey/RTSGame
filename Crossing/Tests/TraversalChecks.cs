#nullable enable
using System;
using System.Linq;
using static Crossing.RidgeLayout;

namespace Crossing
{
    public sealed partial class Duel
    {
        internal string FreightPickupBlock(int id)
        {
            var actor=Find(id)!;
            var next=actor.Path is { Count:>0 } path ? path.Peek() : (actor.DeliveryX,actor.DeliveryY);
            var stride=new Stride(actor.X,actor.Y,next,actor.Speed);
            var ground=CurrentPassages;
            var blocker=Conflict(actor,stride.X,stride.Y);
            string blockedBy=blocker==null ? "none" : $"{blocker.Id}/{blocker.Seat}/{blocker.Kind} at {(blocker.MapX,blocker.MapY)}";
            return $"node={actor.NodeId}, face={actor.Slot}, delivery={(actor.DeliveryX,actor.DeliveryY)}, " +
                $"turns={actor.Path?.Count ?? 0}, next={next}, stride=({stride.X:F3},{stride.Y:F3}), " +
                $"heading={TravelHeading(actor)}, goal bearing={RidgeConvoy.Bearing(stride.VX,stride.VY)}, " +
                $"walkable={Walkable(actor,stride.X,stride.Y)}, can turn={ground.TurnClear(actor.Kind,actor.X,actor.Y,actor.X,actor.Y)}, " +
                $"blocker={blockedBy}, retry={actor.Retry}, stalled={actor.Stalled}, steering={actor.Turn}/{actor.AvoidId}, service={actor.ServiceAt}";
        }
    }

    public static partial class DuelChecks
    {
        // Keep this oracle independent of the movement tile index and
        // the engine's interval clipping. Compare the swept rectangle
        // against each actual survey triangle by separating axes.
        private static bool TravelOracle(RidgeMap map,int x,int y,int tx,int ty,int hx,int hy)
        {
            const int pitch=RidgeMap.ReliefPitch;
            var surface=map.ReliefSurface;
            int l=Math.Min(x,tx)-hx-1,t=Math.Min(y,ty)-hy-1;
            int r=Math.Max(x,tx)+hx+1,b=Math.Max(y,ty)+hy+1;
            if(l<=OriginX-map.LandMargin || r>=OriginX+map.LandMargin || t<=map.ShelfTop || b>=map.Bottom)
                throw new InvalidOperationException("Use the inland oracle away from the outer sheet.");
            if(UnsupportedTreadEdge(map,x,y,tx,ty,hx,hy)) return false;
            for(int j=surface.Top+(t-surface.Top)/pitch*pitch;j<=b;j+=pitch)
            for(int i=surface.Left+(l-surface.Left)/pitch*pitch;i<=r;i+=pitch)
            {
                int nw=map.Grade(i,j),ne=map.Grade(i+pitch,j);
                int sw=map.Grade(i,j+pitch),se=map.Grade(i+pitch,j+pitch);
                bool Blocks(bool upper,int ax,int ay)
                {
                    if((long)ax*ax+(long)ay*ay<=(long)RidgeMap.CliffRise*RidgeMap.CliffRise) return false;
                    bool Overlap(long u,long v)
                    {
                        long a=(x-i)*u+(y-j)*v,c=(tx-i)*u+(ty-j)*v;
                        long pad=(long)hx*Math.Abs(u)+(long)hy*Math.Abs(v);
                        long wing=(upper ? u : v)*pitch,tip=(u+v)*pitch;
                        return Math.Min(a,c)-pad<=Math.Max(0,Math.Max(wing,tip)) &&
                               Math.Max(a,c)+pad>=Math.Min(0,Math.Min(wing,tip));
                    }
                    return Overlap(1,0) && Overlap(0,1) && Overlap(1,-1) && Overlap(y-ty,tx-x);
                }
                if(Blocks(true,ne-nw,se-ne) || Blocks(false,se-sw,sw-nw)) return false;
            }
            return true;
        }

        // A flat terrain triangle can still meet the side of raised steel.
        // Intersect the centre segment with the constructed rail edges and
        // compare two independently reconstructed support heights there.
        private static bool UnsupportedTreadEdge(RidgeMap map,int x,int y,int tx,int ty,int hx,int hy)
        {
            const int pitch=RidgeMap.ReliefPitch;
            var grid=map.ReliefSurface;
            double moveX=tx-x,moveY=ty-y;
            static double Cross(double ax,double ay,double bx,double by)=>ax*by-ay*bx;
            foreach(ref readonly var span in map.TidalSpans)
            {
                double runX=span.TX-span.X,runY=span.TY-span.Y;
                double divisor=Cross(moveX,moveY,runX,runY);
                if(divisor==0) continue;
                double length=Math.Sqrt(runX*runX+runY*runY);
                for(int side=-1;side<=1;side+=2)
                {
                    double nx=-side*runY/length,ny=side*runX/length;
                    double railX=span.X+span.HalfWidth*nx,railY=span.Y+span.HalfWidth*ny;
                    double ax=railX-x,ay=railY-y;
                    // A centre on the rail belongs to the tread. Moving
                    // into it from the rail does not change the support.
                    if((ax*nx+ay*ny>=0)==((railX-tx)*nx+(railY-ty)*ny>=0)) continue;
                    double axis=Cross(ax,ay,moveX,moveY)/divisor;
                    if(axis<=0 || axis>=1) continue;
                    double step=Cross(ax,ay,runX,runY)/divisor;
                    if(step<0 || step>1) continue;
                    double px=x+step*moveX-grid.Left,py=y+step*moveY-grid.Top;
                    int col=(int)px/pitch,row=(int)py/pitch;
                    double u=px/pitch-col,v=py/pitch-row;
                    double bare=(1-Math.Max(u,v))*grid.Height(col,row)+Math.Min(u,v)*grid.Height(col+1,row+1)+
                        Math.Abs(u-v)*(u>v ? grid.Height(col+1,row) : grid.Height(col,row+1));
                    bare=Math.Round(bare,MidpointRounding.AwayFromZero);
                    double steel=(1-axis)*span.StartHeight+axis*span.EndHeight;
                    double footprint=Math.Min(pitch,2*(Math.Abs(nx)*hx+Math.Abs(ny)*hy));
                    double allowed=Math.Max(1,RidgeMap.CliffRise*footprint/pitch);
                    if(Math.Abs(steel-bare)>allowed) return true;
                }
            }
            return false;
        }

        // A bank box is a search bound. A dry margin inside it permits a
        // step. Independently clip a plate to the mesh to check that step
        // and require the same body to stop where it reaches the water.
        private static void TidalFooting(RidgeMap map,string label)
        {
            const int step=RidgeMap.ReliefPitch;
            int r=map.Scale.Wall(Hull.Worker);
            int first=map.WaterWallStart+map.Coast.WaterBoxes.Length;
            bool dry=false,wet=false,vehicle=false;
            for(int i=0;i<map.TidalWalls.Length;i++)
            {
                var box=map.TidalWalls[i];
                int x=(box.L+box.R)/2;
                if(Math.Abs(x-OriginX)+step>=map.LandMargin ||
                    box.T<=map.ShelfTop+2*step || box.B>=map.Bottom-2*step) continue;
                int y=box.T-r+Math.Min(r,step/20);
                var wall=(box.L-r,box.T-r,box.R+r,box.B+r);
                if(!dry && y>=wall.Item2 && y<=wall.Item4)
                {
                    int run=step/4;
                    var floor=new RidgeSite(-1,0,Hull.Depot,x,y,r+run+1,r+1);
                    if(floor.Grade(map).Low>RidgeCoast.Water &&
                        RidgeConvoy.Clear(map,Hull.Worker,x-run,y,x+run,y))
                    {
                        Require(RidgeConvoy.Fits(map,Hull.Worker,x,y) &&
                            RidgeConvoy.Clear(map,Hull.Worker,x+run,y,x-run,y) &&
                            map.DryTidalMargin(first+i,wall,x-run,y,x+run,y,r,r,0,1) &&
                            !map.DryTidalMargin(first+i,(wall.Item1-1,wall.Item2,wall.Item3,wall.Item4),
                                x-run,y,x+run,y,r,r,0,1),"Dry tidal shoulder or unrelated wall "+label);
                        dry=true;
                    }
                }
                if(!vehicle)
                {
                    var chassis=new RidgeSite(0,0,Hull.Shuttle,x,box.T,RidgeHeading.QuarterTurn,map.Scale);
                    if(chassis.Grade(map).Low>RidgeCoast.Water &&
                        RidgeConvoy.Fits(map,Hull.Shuttle,x,box.T,RidgeHeading.QuarterTurn)) vehicle=true;
                }
                if(!wet)
                {
                    int middle=(box.T+box.B)/2;
                    if(!map.TributaryWet(x,middle)) continue;
                    int from=wall.Item2-step,to=wall.Item4+step;
                    if(!RidgeConvoy.Fits(map,Hull.Worker,x,from) ||
                        !RidgeConvoy.Fits(map,Hull.Worker,x,to)) continue;
                    Require(!RidgeConvoy.Fits(map,Hull.Worker,x,middle) && map.Blocked(x,middle) &&
                        !map.DryTidalMargin(first+i,wall,x,from,x,to,r,r,0,1) &&
                        !RidgeConvoy.Clear(map,Hull.Worker,x,from,x,to) &&
                        !RidgeConvoy.Clear(map,Hull.Worker,x,to,x,from),"Swept through tidal water "+label);
                    wet=true;
                }
                if(dry && wet && vehicle) return;
            }
            throw new Exception($"No tidal witnesses {label} dry={dry} wet={wet} vehicle={vehicle}");
        }

        // Production terrain generated through the ordinary fresh-map API.
        // The sweep intentionally samples the former road-only belt, real
        // roots, actual cliff tops and a legal detour on each bank. A coarse
        // "whole cell" wall fails the dry half-triangle controls.
        // Both endpoints in one district can have a long legal detour
        // over a drainage divide. Seed zero previously exhausted the survey
        // strip in both directions. Recheck the final pickup and the return.
        private static void LongWorkerPassage()
        {
            var survey=RidgeMap.Generate(0,false);
            var map=survey.ForDeployment();
            var rules=RidgeConfig.Standard;
            int pad=map.PairedHomes(0).First;
            var home=RidgeHomestead.Opening(map,0,pad,rules);
            Require(home.Allowed,"Missing founding crew "+map.Code);
            var start=home.Crew[SlotCount];
            // Select on surveyed connectivity before invoking the pathfinder.
            bool Detour(RidgeMap ground,int district,(int X,int Y) a,(int X,int Y) b) =>
                ground.MainlandAccess(district,a.X,a.Y) && ground.MainlandAccess(district,b.X,b.Y) &&
                RidgeConvoy.Fits(ground,Hull.Worker,a.X,a.Y) && RidgeConvoy.Fits(ground,Hull.Worker,b.X,b.Y) &&
                !RidgeConvoy.Clear(ground,Hull.Worker,a.X,a.Y,b.X,b.Y) &&
                !RidgeConvoy.Clear(ground,Hull.Worker,b.X,b.Y,a.X,a.Y);
            (int X,int Y)? RemotePickup(RidgeMap ground,int district,(int X,int Y) crew) =>
                Enumerable.Range(0,ground.DrySites)
                    .Where(id=>id!=HomeNode(district) && !ground.CoastNode(id) && ground.TrySite(id,out _) && ground.Active(rules,id))
                    .Select(id=>ground.PickupAt(id,SlotCount-1))
                    .OrderByDescending(p=>Math.Abs(crew.X-p.X)+Math.Abs(crew.Y-p.Y))
                    .Where(p=>Detour(ground,district,crew,p)).Select(p=>((int X,int Y)?)p).FirstOrDefault();
            var original=RemotePickup(map,pad,start);
            if(original is { } pickup) { Prove(map,start,pickup); return; }
            Console.WriteLine($"CONTROL {map.Code} first offered home {pad} has no non-direct shared-mainland remote pickup");

            var roster=RidgeRoster.Pair(Side.Custodians,Side.FarShore,false);
            var seen=new System.Collections.Generic.HashSet<(RidgeStart,RidgeStart)>();
            var authority=Scenario.Situation.Proposals(survey);
            for(int draw=0;draw<map.PairedDrawCount;draw++)
            {
                var deployment=RidgeDeployment.CreatePair(roster,authority,rules,draw);
                if(!seen.Add((deployment[0],deployment[1]))) continue;
                var occupied=OccupiedPair(deployment);
                for(int seat=0;seat<roster.Count;seat++)
                {
                    int district=deployment[seat].Pad;
                    var crew=deployment.Home(seat).Crew[SlotCount];
                    if(RemotePickup(occupied,district,crew) is not { } remote) continue;
                    Prove(occupied,crew,remote);
                    return;
                }
            }

            // Some districts have only the founding deposit. Keep a real
            // loading face and a surveyed, connected distant approach.
            var loading=map.PickupAt(HomeNode(pad),SlotCount-1);
            var approach=map.MainlandSites(pad)
                .OrderByDescending(p=>Math.Abs(loading.X-p.X)+Math.Abs(loading.Y-p.Y))
                .Where(p=>Detour(map,pad,p,loading)).Select(p=>((int X,int Y)?)p).FirstOrDefault();
            if(approach is not { } stand)
                throw new InvalidOperationException($"No worker detour to a real pickup on {map.Code} after {seen.Count} distinct occupied draws");
            Prove(map,stand,loading);

            static void Prove(RidgeMap map,(int X,int Y) start,(int X,int Y) end)
            {
                foreach(var (a,b) in new[]{(start,end),(end,start)})
                {
                    var route=RidgeConvoy.Plan(map,Hull.Worker,a.X,a.Y,b.X,b.Y);
                    if(route==null) throw new Exception($"Missed worker detour {map.Code} {a} -> {b}");
                    var previous=a;
                    foreach(var p in route)
                    {
                        Require(RidgeConvoy.Clear(map,Hull.Worker,previous.X,previous.Y,p.X,p.Y) &&
                            !map.Blocked(p.X,p.Y),$"Invalid detour leg {map.Code} {previous} -> {p}");
                        previous=p;
                    }
                    Require(previous==b,$"Wrong worker destination {map.Code} {previous} != {b}");
                }
                Console.WriteLine($"PASS {map.Code} Worker followed a surveyed detour both ways between {start} and {end}");
            }
        }

        // The occupied guard used to move a few millimetres and
        // appear 4.48 m higher on the side of the deck. Both endpoints
        // were free, and the prepared travel box also certified the hop.
        private static void RaisedDeckApproach(RidgeMap survey)
        {
            var game=Scenario.Open(Arena.Ridge,Side.Custodians,Side.FarShore,
                survey:Scenario.Situation.Proposals(survey));
            Require(game.Apply(0,Ready) && game.Apply(1,Ready),"Bridge approach readiness");
            Advance(game,1);
            const int x=-279515,y=-377600;
            const Hull kind=Hull.Patrol;
            var start=(X:-279053,Y:-380719);
            var goal=(X:x,Y:y+1);
            int id=Own(game,0,kind).Id;
            game.StageReach(id,start);
            var actual=game.OccupiedFixtureGround;
            foreach(var map in new[]{actual,game.View(0).Layout,game.View(1).Layout})
            {
                int wall=map.Scale.Wall(kind);
                Require(map.TidalSupport(x,y,out int tread) && !map.TidalSupport(x,y-1,out _) &&
                    tread-map.Grade(x,y)>2*RidgeMap.CliffRise &&
                    map.Grade(x,y-1)>RidgeCoast.Water && RidgeConvoy.Fits(map,kind,x,y-1) &&
                    RidgeConvoy.Fits(map,kind,x,y+1),"Lost the dry, raised bridge witness");
                Require(RidgeConvoy.Clear(map,kind,start.X,start.Y,x,start.Y) &&
                    RidgeConvoy.Clear(map,kind,x,start.Y,start.X,start.Y) &&
                    map.SupportsTravel(kind,x,y+2*wall,x+wall,y+2*wall),"Blocked the shoulder or tread");
                Require(!map.OpenTravel(kind,x,y-1,x,y+1) &&
                    !map.SupportsTravel(kind,x,y-.6,x,y-.4) &&
                    !map.SupportsTravel(kind,x,y-.4,x,y-.6) &&
                    !map.GroundPassage(x,y-1,x,y+1,wall,wall) &&
                    !map.GroundPassage(x,y+1,x,y-1,wall,wall) &&
                    !RidgeConvoy.Clear(map,kind,start.X,start.Y,x,y+1) &&
                    !RidgeConvoy.Clear(map,kind,x,y+1,start.X,start.Y),
                    "Crossed an unsupported deck side or certified it for batch movement");
            }

            Scenario.Order(game,0,new Directive(Maneuver.March,id,goal.X,goal.Y,flags:OrderFlags.Direct|OrderFlags.Exact));
            int budget=OrderedTravelTicks(game,0,id,goal)+Duel.Rate;
            var current=Actor(game,0,id);
            for(int i=0;i<budget && !At(current,goal);i++)
            {
                int before=actual.SupportGrade(current.X,current.Y);
                game.Step();
                current=Actor(game,0,id);
                Require(Math.Abs(actual.SupportGrade(current.X,current.Y)-before)<=RidgeMap.CliffRise,
                    $"Patrol climbed an exposed bridge side on tick {game.Tick}");
            }
            Require(At(current,goal),"Patrol could not reach the deck by a fitted approach");
            game.CheckPreparedTreadStride(id,(-279514,-377603),goal);
            Console.WriteLine($"PASS {survey.Code} occupied Patrol reached the raised deck at {game.Tick} without a side entry");
        }

        // Use a paid opening so the occupied ground, known starter pickup
        // and hull are those of an ordinary freight order.
        private static void FreightPassage(int seed)
        {
            const int bank=1;
            const Hull kind=Hull.Thimble;
            var survey=RidgeMap.Generate(seed,false);
            if(seed==68231) RaisedDeckApproach(survey);
            var authority=Scenario.Situation.Proposals(survey);
            Duel Open(int draw)
            {
                var live=Scenario.Open(Arena.Ridge,Side.Custodians,Side.FarShore,survey:authority,deployments:draw);
                Require(live.Apply(0,Ready) && live.Apply(1,Ready),"Freight readiness");
                Advance(live,1);
                return live;
            }
            (int Span,(int X,int Y) Near,(int X,int Y) Far)? Footing(RidgeMap m,int home,(int X,int Y) source) =>
                (from i in Enumerable.Range(0,m.PublicCount)
                 from e in new[]{0,1}
                 let near=m.Approach(i,e)
                 let far=m.Approach(i,1-e)
                 where m.Open(i) && m.MainlandAccess(home,near.X,near.Y) &&
                     RidgeConvoy.Clear(m,kind,near.X,near.Y,far.X,far.Y) &&
                     RidgeConvoy.Clear(m,kind,far.X,far.Y,near.X,near.Y) &&
                     !RidgeConvoy.Clear(m,Hull.Procession,near.X,near.Y,far.X,far.Y)
                 orderby Math.Abs(near.X-source.X)+Math.Abs(near.Y-source.Y)
                 select ((int,(int,int),(int,int))?)(i,near,far)).FirstOrDefault();

            var game=Open(0);
            var initial=game.View(bank);
            if(Footing(initial.Layout,initial.HomePad,initial.Layout.Pad(initial.HomePad))==null)
            {
                Console.WriteLine($"CONTROL {seed}/{initial.Layout.Code} requested draw 0, occupied home {initial.HomePad}: no fitted public crossing in its mainland");
                var original=game.Deployment!;
                var seen=new System.Collections.Generic.HashSet<(RidgeStart,RidgeStart)> { (original[0],original[1]) };
                int chosen=-1,home=-1;
                for(int draw=1;draw<authority.PairedDrawCount;draw++)
                {
                    var deployment=RidgeDeployment.CreatePair(game.Participants,authority,game.Config,draw);
                    int district=deployment[bank].Pad;
                    if(!seen.Add((deployment[0],deployment[1]))) continue;
                    var occupied=OccupiedPair(deployment);
                    if(Footing(occupied,district,occupied.Pad(district))==null) continue;
                    chosen=draw;
                    home=district;
                    break;
                }
                Require(chosen>=0,$"{seed} has no fitted public approach after checking {seen.Count} distinct occupied draws");
                game=Open(chosen);
                Require(game.View(bank).HomePad==home && game.View(bank).Layout.SurveyStamp==initial.Layout.SurveyStamp,
                    "Selected freight draw changed its survey or occupied district");
            }
            Order(game,bank,Maneuver.Train,Own(game,bank,Hull.Base).Id,(int)kind);
            Until(game,game.Config.Duration(kind)+Duel.Rate,
                ()=>game.View(bank).Units.Any(c=>c.Seat==bank && c.Kind==kind),"Thimble was not trained");
            int id=Own(game,bank,kind).Id;
            var view=game.View(bank);
            int ore=HomeNode(view.HomePad);
            string quote=RidgeActions.HarvestQuote(new RidgeHarvestFacts(view,ore),Actor(game,bank,id),ore,out var pickup);
            Require(view.KnownSeam(ore) && quote.Length==0 && pickup.Path!=null,
                $"{seed} home {view.HomePad} has no authorized Thimble pickup: {quote}");
            var parked=seed==4 ? view.ReportedContact(14) : null;
            Require(seed!=4 || parked is { Seat:bank, Kind:Hull.Worker, X:1195100, Y:26900 },
                "Lost the original seed-4 allied blocker");
            Order(game,bank,Maneuver.Gather,id,ore);
            var loaded=Actor(game,bank,id);
            Require(loaded.NodeId==ore && loaded.State==Work.Gather &&
                (loaded.TargetX,loaded.TargetY)==(pickup.X,pickup.Y) && game.HarvestSample(id).Face==pickup.Face,
                "Initial Gather did not commit the quoted pickup");
            int Travel((int X,int Y) goal)=>OrderedTravelTicks(game,bank,id,goal)+
                (game.OrderedNorth(id).Length+1)*2*Duel.Rate;
            int pickupBudget=Math.Max(60*Duel.Rate,Travel((pickup.X,pickup.Y))+game.Config.GatherTicks);
            int lastMotion=game.Tick;
            var selected=(pickup.X,pickup.Y);
            string? arrival=null;
            for(int tick=0;tick<pickupBudget && loaded.Cargo==0;tick++)
            {
                game.Step();
                var next=Actor(game,bank,id);
                if((next.X,next.Y)!=(loaded.X,loaded.Y)) lastMotion=game.Tick;
                loaded=next;
                if(loaded.Cargo==0 && loaded.NodeId==ore) selected=(loaded.TargetX,loaded.TargetY);
                if(arrival==null && Battlefield.Length(loaded.TargetX-loaded.X,loaded.TargetY-loaded.Y)<=
                    (double)loaded.Speed/Duel.Rate)
                    arrival=$"tick {game.Tick} at {(loaded.X,loaded.Y)}, work={loaded.WorkTicks}; {game.FreightPickupBlock(id)}";
            }
            if(loaded.Cargo<=0)
                throw new InvalidOperationException($"{seed} home {view.HomePad} pickup {(pickup.X,pickup.Y)} stalled after {pickupBudget} ticks: " +
                    $"position {(loaded.X,loaded.Y)}, target {(loaded.TargetX,loaded.TargetY)}, {loaded.State}/{loaded.Standby}, " +
                    $"held={loaded.RouteHeld}, work={loaded.WorkTicks}, last motion tick {lastMotion} of {game.Tick}; {game.FreightPickupBlock(id)}. " +
                    $"First approach within one stride: {arrival ?? "not reached"}");
            Require(At(loaded,selected),"Thimble did not pick up at the last admitted loading face");
            if(parked!=null)
            {
                var ally=Actor(game,bank,parked.Id);
                Require(selected!=(pickup.X,pickup.Y) && (ally.X,ally.Y,ally.TargetX,ally.TargetY,ally.State,ally.Duty)==
                    (parked.X,parked.Y,parked.TargetX,parked.TargetY,parked.State,parked.Duty),
                    "Thimble did not change its blocked face or displaced the allied worker");
            }
            Order(game,bank,Maneuver.Stop,id);
            var truck=Actor(game,bank,id);
            var known=game.View(bank);
            var m=known.Layout;
            var source=(truck.X,truck.Y);
            var (span,end,other)=Footing(m,known.HomePad,source) ??
                throw new InvalidOperationException($"{seed} occupied home {known.HomePad} has no fitted public freight approach at loading");
            Require(truck.Cargo>0 && truck.Cargo==view.Remaining[ore]-known.Remaining[ore] &&
                RidgeConvoy.Clear(m,kind,end.X,end.Y,other.X,other.Y) &&
                !RidgeConvoy.Clear(m.WithPassages(m.OpenMask.Without(span)),kind,end.X,end.Y,other.X,other.Y) &&
                !RidgeConvoy.Clear(m,Hull.Procession,end.X,end.Y,other.X,other.Y),
                $"Wrong load, lost bridge or oversized passage {m.Code}");
            foreach(var (a,b) in new[]{(source,end),(end,source)})
            {
                var route=RidgeConvoy.Plan(m,kind,a.X,a.Y,b.X,b.Y) ??
                    throw new InvalidOperationException($"Freight route missed {m.Code} {a} to {b}");
                int heading=-1;
                var at=a;
                foreach(var p in route)
                {
                    Require(RidgeConvoy.Fits(m,kind,p.X,p.Y) &&
                        RidgeConvoy.Clear(m,kind,at.X,at.Y,p.X,p.Y,heading) &&
                        RidgeConvoy.Clear(m,kind,p.X,p.Y,at.X,at.Y),$"Unsafe freight turn {m.Code} {at} to {p}");
                    heading=RidgeConvoy.Bearing(p.X-at.X,p.Y-at.Y);
                    at=p;
                }
                Require(at==b,$"Wrong freight destination {m.Code} {at} expected {b}");
            }
            foreach(var point in new[]{end,source})
            {
                Scenario.Order(game,bank,new Directive(Maneuver.March,id,point.X,point.Y,
                    flags:OrderFlags.Direct|OrderFlags.Exact));
                Until(game,Travel(point),()=>At(Actor(game,bank,id),point),
                    $"Loaded Thimble could not reach {point} on {m.Code} span {span}");
                Require(Actor(game,bank,id).Cargo==truck.Cargo,$"Freight changed cargo before returning on {m.Code}");
            }
            Console.WriteLine($"PASS {seed}/{m.Code} home {known.HomePad} carried {truck.Cargo} raw to span {span} and back");
        }

        internal static void TraversalChecks(int seed,bool compact)
        {
            if(!compact)
            {
                LongWorkerPassage();
                FreightPassage(68231);
                FreightPassage(4);
            }
            const int pitch=RidgeMap.ReliefPitch;
            const Hull walker=Hull.Worker;
            Require(RidgeMap.TryRollBoard(seed,compact,RidgeMap.Breaks,null,out var survey),"Fresh travel map");
            var map=survey.WithSites(Array.Empty<RidgeSite>());
            int extent=map.Scale.Wall(walker);
            string label=$"{seed}/{map.Width}";
            Require(!map.SupportsTravel(walker,double.NaN,0,0,0) &&
                !map.SupportsTravel(walker,OriginX,0,OriginX,0,RidgeHeading.Turn) &&
                !map.SupportsTravel(walker,OriginX-map.Margin-1,0,OriginX,0),"Invalid sweep "+label);
            TidalFooting(map,label);
            int traversed=0,closed=0,detours=0,forest=0,opens=0,large=0;
            int crossed=0,split=0,ascent=0;
            var rng=new Random(seed);
            for(int i=0;i<1024;i++)
            {
                int x=OriginX+rng.Next(-map.LandMargin+10*pitch,map.LandMargin-10*pitch);
                int y=rng.Next(map.ShelfTop+10*pitch,map.Bottom-10*pitch);
                int tx=x+rng.Next(-5,6)*pitch,ty=y+rng.Next(-5,6)*pitch;
                bool expected=TravelOracle(map,x,y,tx,ty,extent,extent);
                bool actual=map.SupportsTravel(walker,x,y,tx,ty);
                if(expected!=actual || actual!=map.SupportsTravel(walker,tx,ty,x,y))
                    throw new Exception($"Swept triangle disagreement {label} ({x},{y})→({tx},{ty}) expected {expected}");
                if(expected)traversed++;else closed++;
                if(!expected && map.SupportsTravel(walker,x,y,x,y) && map.SupportsTravel(walker,tx,ty,tx,ty))crossed++;
                int l=Math.Min(x,tx),t=Math.Min(y,ty),r=Math.Max(x,tx),b=Math.Max(y,ty);
                if(map.OpenTravel(walker,l,t,r,b))
                {
                    opens++;
                    Require(expected && RidgeConvoy.Clear(map,walker,x,y,tx,ty) &&
                        RidgeConvoy.Clear(map,walker,x,ty,tx,y),"Whole travel box bypassed obstacle "+label);
                }
            }

            void Detour(int x,int y,int tx,int ty)
            {
                Require(!map.OpenTravel(walker,Math.Min(x,tx),Math.Min(y,ty),Math.Max(x,tx),Math.Max(y,ty)),
                    "OpenTravel crossed obstruction "+label);
                var route=RidgeConvoy.Plan(map,walker,x,y,tx,ty);
                if(route==null || route.Count<2) throw new Exception($"No terrain detour {label} ({x},{y})→({tx},{ty})");
                Require(route.SequenceEqual(RidgeConvoy.Plan(map,walker,x,y,tx,ty)!),"Terrain route order "+label);
                foreach(var p in route)
                {
                    Require(RidgeConvoy.Clear(map,walker,x,y,p.X,p.Y) &&
                        TravelOracle(map,x,y,p.X,p.Y,extent,extent),"Route cut a cliff corner "+label);
                    x=p.X;y=p.Y;
                }
                Require(x==tx && y==ty,"Wrong route endpoint "+label);
                detours++;
            }

            int station=SouthY-(RidgeMap.OldNorth+RidgeMap.ShelfEntry)/2;
            foreach(int sign in new[]{-1,1})
            {
                int before=ascent;
                for(int r=RidgeMap.ShelfNear;r<map.LandMargin-15*pitch;r+=pitch)
                {
                    if(Math.Abs(r-map.GateRadius(0))<=RidgeMap.GateHalf ||
                        Math.Abs(r-map.GateRadius(1))<=RidgeMap.GateHalf)continue;
                    int x=OriginX+sign*r,y=station-pitch,ty=station+pitch;
                    if(!RidgeConvoy.Clear(map,walker,x,y,x,ty))continue;
                    Require(!map.Blocked(x,y) && map.Clear(x,y,x,ty) &&
                        RidgeConvoy.Clear(map,walker,x,ty,x,y),"Missing off-road ascent or descent "+label);
                    if(Math.Abs(map.Grade(x,y)-map.Grade(x,ty))>pitch/4)
                    {
                        ascent++;
                        Require(RidgeConvoy.Plan(map,walker,x,y,x,ty)?.Count==1 &&
                            RidgeConvoy.Plan(map,walker,x,ty,x,y)?.Count==1,"Direct climb blocked "+label);
                    }
                }
                Require(ascent>before,"No climbable off-road rise on bank "+sign+" "+label);

                bool found=false;
                foreach(var box in map.CliffWalls)
                {
                    int x=box.L-2*pitch,tx=box.R+2*pitch,y=box.T+pitch/2;
                    if(sign*(x-OriginX)<0 || tx-x>7*pitch || y<map.ShelfTop+10*pitch || y>map.Bottom-10*pitch ||
                        Math.Abs(x-OriginX)>map.LandMargin-10*pitch || Math.Abs(tx-OriginX)>map.LandMargin-10*pitch)continue;
                    if(TravelOracle(map,x,y,tx,y,extent,extent))continue;
                    Require(!map.SupportsTravel(walker,x,y,tx,y) && !RidgeConvoy.Clear(map,walker,x,y,tx,y) &&
                        !RidgeConvoy.Clear(map,walker,tx,y,x,y),"Traversed actual cliff "+label);
                    for(int dy=-3*pitch;dy<=3*pitch;dy+=6*pitch)
                    {
                        if(!RidgeConvoy.Clear(map,walker,x,y,x,y+dy) ||
                            !RidgeConvoy.Clear(map,walker,x,y+dy,tx,y+dy) ||
                            !RidgeConvoy.Clear(map,walker,tx,y+dy,tx,y))continue;
                        Detour(x,y,tx,y);
                        found=true;
                        break;
                    }
                    if(found)break;
                }
                Require(found,"No legal cliff detour "+sign+" "+label);
            }
            foreach(var tree in map.HighlandForest())
            {
                int x=tree.X-2*pitch,tx=tree.X+2*pitch,y=tree.Y;
                if(!map.Contains(tree.X,y,6*pitch) || y<map.ShelfTop+6*pitch ||
                    Math.Abs(tree.X-OriginX)>map.LandMargin-6*pitch) continue;
                if(!map.SupportsTravel(walker,x,y,tx,y) ||
                    !RidgeConvoy.Clear(map,walker,x,y,x,y+2*pitch) ||
                    !RidgeConvoy.Clear(map,walker,x,y+2*pitch,tx,y+2*pitch) ||
                    !RidgeConvoy.Clear(map,walker,tx,y+2*pitch,tx,y))continue;
                Require(map.Blocked(tree.X,y) && !RidgeConvoy.Clear(map,walker,x,y,tx,y),"Standing trunk lost "+label);
                Detour(x,y,tx,y);
                forest++;
                break;
            }
            foreach(var box in map.CliffWalls)
            {
                int x=box.R+extent-1,y=box.T-extent+1;
                if(x<OriginX-map.LandMargin+4*pitch || x>OriginX+map.LandMargin-4*pitch ||
                    y<map.ShelfTop+4*pitch || y>map.Bottom-4*pitch)continue;
                if(map.CliffBank(x,y,extent,extent) && TravelOracle(map,x,y,x,y,extent,extent))
                {
                    Require(map.SupportsTravel(walker,x,y,x,y),"Blocked dry half of mixed cell "+label);
                    split++;
                }
                if(map.SupportsTravel(walker,x,y,x,y) && !map.SupportsTravel(Hull.Mover,x,y,x,y)) large++;
                if(split>0 && large>0) break;
            }
            Console.WriteLine($"Travel {label} supported/blocked={traversed}/{closed} open={opens} interior={crossed} dryHalf={split} largerBlocked={large} offroad={ascent} detours={detours}");
            Require(traversed>0 && closed>0 && crossed>0 && split>0 && large>0 && forest>0 && opens>0,
                "Missing support witnesses "+label);
        }
    }
}
