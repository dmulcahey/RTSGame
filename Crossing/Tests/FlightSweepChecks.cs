#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using static Crossing.RidgeFlightSweep;
using static Crossing.RidgeLayout;

namespace Crossing
{
    public static partial class DuelChecks
    {
        internal static void FlightSweep() => FlightGeometryChecks.Run();
    }

    // Geometry owner. Fast contacts can tunnel or strike after the target
    // leaves. These focused staged intervals use real bodies and surveys.
    // The independent triangle oracle is intentionally exhaustive on short
    // segments. Revisit it if the public triangulation or travel model changes.
    internal static class FlightGeometryChecks
    {
        private static void Check(bool ok,string why)
        {
            if(!ok) throw new InvalidOperationException(why);
        }

        private static void At(Hit hit,double expected,string what)
        {
            // Only the test comparison allows a rounding difference.
            Check(hit.Found && Math.Abs(hit.Time-expected)<=1e-12,
                $"{what}: expected {expected:R}, got {(hit.Found ? hit.Time : -1):R}");
        }

        private static Segment Reverse(in Segment s) => new Segment(s.TX,s.TY,s.TZ,s.X,s.Y,s.Z);

        internal static void Run()
        {
            Bodies();
            Flights();
            int contacts=0,clear=0,crests=0,slopes=0,transitions=0,misses=0,deckOnly=0,screened=0;
            foreach(int seed in new[]{68231,615})
            foreach(bool compact in new[]{false,true})
            {
                var map=RidgeMap.Generate(seed,compact).ForDeployment();
                var g=map.ReliefSurface;
                int x=g.Left+RidgeMap.ReliefPitch,y=g.Top+RidgeMap.ReliefPitch;
                int h=Math.Max(g.Height(1,1),RidgeCoast.Water);
                var vertical=new Segment(x,y,h+1,x,y,h-1);
                Check(Terrain(vertical,map,out var down)==TerrainResult.Contact,"Missed vertical surface");
                At(down,.5,"Vertical crossing");
                Terrain(Reverse(vertical),map,out var up);
                At(up,0,"Initial overlap");
                Coasts(map);
                CliffRays(map);
                TidalRays(map);
                InlandFanBounds(map);
                ShoreRays(map);
                var counts=Transitions(map);
                transitions+=counts.Hit; misses+=counts.Miss;
                Survey(map,seed,ref contacts,ref clear,ref crests,ref slopes,ref deckOnly,ref screened);
            }
            Check(contacts>0 && clear>0 && crests>0 && slopes>0,"Degenerate terrain sample");
            Check(deckOnly>0,"No deck contact above a clear surveyed bed");
            Check(screened>0,"No woodland obstruction on a clear terrain sightline");
            Console.WriteLine($"PASS exhaustive triangle oracle, both widths and banks, two seeds, {contacts} hits/{clear} clear, {crests} interior crossings, {slopes} independent sight comparisons");
            Console.WriteLine("PASS both cliff bearings, blocked and clear, downhill Guard strikes, tidal contact and prepared sight");
            Console.WriteLine("PASS outside survey refusal, water datum, actual diagonal lip and steep sight bounds");
            Console.WriteLine("PASS coastal crests, oblique ties, 1 mm clearance in both directions and warm sweep allocation");
            Console.WriteLine($"PASS mixed survey oracle, {transitions} contacts/{misses} clear across north, returns, shoulders, corner ties and reverse seams");
            Console.WriteLine($"PASS {deckOnly} flight paths intercepted by surveyed steel over clear bed");
        }

        private static RidgeBody Shape(Hull kind,int x=0,int y=0,int heading=0) =>
            RidgeBody.From(kind,x,y,heading,0,-1,Side.Custodians);

        private static void Bodies()
        {
            // Equal-coordinate crossings at different times must miss.
            int step=RidgeStats.Speed(Hull.Patrol)/Duel.Rate;
            int h=RidgeScale.For(Side.Custodians,Hull.Patrol).Height;
            var body=Shape(Hull.Patrol,0,-step/2);
            var shot=new Segment(new RidgeShotLine(-step,0,step,0),1,1);
            Check(!Actor(shot,body,0,0,0,0,h,out _) &&
                !Actor(shot,Shape(Hull.Patrol,0,step/2),0,0,0,0,h,out _),"Endpoints overlapped");
            Actor(shot,body,0,step,0,0,h,out var moving);
            At(moving,.5,"Between ticks");
            Actor(Reverse(shot),Shape(Hull.Patrol,0,step/2),0,-step,0,0,h,out var reverse);
            At(reverse,.5,"Reversed translations");
            Check(!Actor(shot,body,0,step/2,0,0,h,out _),"Late mover was hit");
            Check(!Actor(shot,body,0,step,3,0,h,out _),"Below a moving base");
            Actor(shot,body,0,step,2,0,h,out var grazing);
            At(grazing,.5,"Moving lower face");

            var tower=Shape(Hull.Tower);
            int r=tower.Radius;
            int height=RidgeScale.For(Side.Custodians,Hull.Tower).Height;
            Segment Rim(int offset)=>new Segment(-2*r,offset,height,2*r,offset,height);
            Actor(Rim(0),tower,0,0,0,0,height,out var direct);
            At(direct,.25,"Tower near face");
            Actor(Rim(r),tower,0,0,0,0,height,out var tangent);
            At(tangent,.5,"Tower tangency");
            Check(!Actor(Rim(r+1),tower,0,0,0,0,height,out _),"One mm outside tower");
            Actor(new Segment(0,0,height+1,0,0,height),tower,0,0,0,0,height,out var roof);
            At(roof,1,"Roof endpoint");
            var depot=Shape(Hull.Depot,heading:450);
            int corner=depot.Core.HalfX;
            var empty=new Segment(corner,corner,0,corner,corner,0);
            Check(!Actor(empty,depot,0,0,0,0,height,out _),"Rotated footprint accepted empty corner");
            Actor(shot,depot,0,0,0,0,height,out var inside);
            At(inside,0,"Inside rotated site");

            var keel=Shape(Hull.Cutter);
            var cap=keel.Core.ToWorld(0,keel.Core.LocalHalfY);
            var beyond=keel.Core.ToWorld(0,keel.Core.LocalHalfY+2*keel.Radius);
            Actor(new Segment(beyond.X,beyond.Y,0,cap.X,cap.Y,0),keel,0,0,0,0,
                RidgeScale.For(Side.Custodians,Hull.Cutter).Height,out var bow);
            At(bow,.5,"Keel end");
            var dock=Shape(Hull.Dock);
            var arm=dock.Part(1);
            int dockHeight=RidgeScale.For(Side.Custodians,Hull.Dock).Height;
            Segment Drop(int x)=>new Segment(x,arm.Y,dockHeight+1,x,arm.Y,dockHeight-1);
            Check(!Actor(Drop(0),dock,0,0,0,0,dockHeight,out _),"Occupied open slip");
            Actor(Drop(arm.X),dock,0,0,0,0,dockHeight,out var pier);
            At(pier,.5,"Dock arm");
            Check(pier.Part==1,"Wrong dock part");
            Console.WriteLine("PASS moving and reversing point, height, round grazing, rotated site, keel, open slip and dock arm");
        }

        private static void Flights()
        {
            // Deliberately constructed millimetre controls, not weapon data.
            var a=new Segment(-100,0,0,100,0,0);
            var b=new Segment(0,-100,0,0,100,0);
            RidgeFlightSweep.Crossing(a,b,0,out var hit);
            At(hit,.5,"Relative crossing");
            RidgeFlightSweep.Crossing(Reverse(b),Reverse(a),0,out var reverse);
            At(reverse,.5,"Reverse crossing");
            Check(!RidgeFlightSweep.Crossing(a,new Segment(0,-100,0,0,0,0),0,out _) &&
                !RidgeFlightSweep.Crossing(a,new Segment(0,-100,1,0,100,1),0,out _),"Different instant or elevation intercepted");
            RidgeFlightSweep.Crossing(a,new Segment(0,0,0,0,0,0),50,out var early);
            At(early,.25,"First entry");
            Check(early.Before(hit,5,1) && !hit.Before(early,1,5) &&
                hit.Before(reverse,1,2) && !reverse.Before(hit,2,1) &&
                hit.Before(default,1,1) && !default(Hit).Before(hit,1,1),"Time and stable-rank ordering");
            RidgeFlightSweep.Crossing(a,new Segment(0,0,50,0,0,50),50,out var graze);
            At(graze,.5,"Vertical graze");
            RidgeFlightSweep.Crossing(a,a,0,out var same);
            At(same,0,"Coincident trajectories");
            RidgeFlightSweep.Crossing(a,new Segment(100,0,0,100,0,0),0,out var end);
            At(end,1,"Shared endpoint");
            bool refused=false;
            try { RidgeFlightSweep.Crossing(a,b,-1,out _); } catch(ArgumentOutOfRangeException) { refused=true; }
            Check(refused,"Negative contact radius accepted");
            Console.WriteLine("PASS interception crossing, wrong-time/height misses, simultaneous rank, grazing and endpoint controls");
        }

        // A fixed 325 mm rise per cell used to bound every sight fan.
        // Pick steep edges in each half of the actual terrain grid. The
        // sampled height range must cover both endpoints and the interior.
        private static void InlandFanBounds(RidgeMap map)
        {
            const int pitch=RidgeMap.ReliefPitch, obsoleteRise=325;
            var g=map.ReliefSurface;
            foreach(int side in new[]{-1,1})
            {
                bool found=false;
                for(int y=g.Top+pitch;y<g.Bottom-pitch && !found;y+=pitch)
                for(int x=OriginX+side*pitch;Math.Abs(x-OriginX)<map.LandMargin-pitch;x+=side*pitch)
                {
                    int tx=x+side*pitch;
                    int h=Math.Max(RidgeCoast.Water,g.Sample(x,y)),k=Math.Max(RidgeCoast.Water,g.Sample(tx,y));
                    if(Math.Abs(h-k)<=obsoleteRise+2) continue;
                    var a=map.FanHeight(x,y,tx,y);
                    var b=map.FanHeight(tx,y,x,y);
                    Check(a==b && a.Low<=Math.Min(h,k) && a.High>=Math.Max(h,k),
                        $"Steep fan clipped a vertex on {map.Code} {x}/{y}: {h}/{k} in {a}");
                    for(int j=0;j<=pitch;j++)
                    {
                        int z=Math.Max(RidgeCoast.Water,g.Sample(x+side*j,y));
                        Check(z>=a.Low && z<=a.High,"Steep fan missed an interior station");
                    }
                    found=true;
                    break;
                }
                Check(found,"Missing a steep inland slope on "+map.Code);
            }
        }

        // Locate real coastal knuckles independently of both the firing
        // query and its bounds. Exhaust the public millimetre stations,
        // including an oblique crossing, on each bank and in reverse.
        private static void ShoreRays(RidgeMap map)
        {
            var sea=map.Coast;
            const int pitch=RidgeMap.ReliefPitch,half=pitch/8;
            var rays=new RidgeMap.SurveyRays();
            foreach(int side in new[]{-1,1})
            {
                bool found=false;
                for(int y=sea.Top+pitch;y<sea.ShelfTop-pitch && !found;y+=pitch)
                for(int x=sea.Left+pitch;x<sea.Right-pitch;x+=pitch)
                {
                    if(Math.Sign(x-OriginX)!=side || !sea.Dry(x,y,pitch,pitch)) continue;
                    int z=map.Grade(x,y);
                    if(z<=map.Grade(x-half,y-half/2) || z<=map.Grade(x+half,y+half/2)) continue;
                    int peak=z;
                    for(int j=-half;j<=half;j++)
                    {
                        int v=y+j/2;
                        peak=Math.Max(peak,Math.Max(map.Grade(x+j,v),map.Grade(x+j,v+Math.Sign(j))));
                    }
                    if(peak!=z) continue;
                    var bounds=sea.DryBounds(x-half,y-half,x+half,y+half);
                    Check(bounds.High>=z && bounds.Low<=map.Grade(x-half,y-half/2),
                        "Coastal crest escaped dry bounds "+map.Code);
                    var tie=new Segment(x-half,y-half/2,z,x+half,y+half/2,z);
                    foreach(var shot in new[]{tie,Reverse(tie)})
                    {
                        string label=$"{map.Code} crest {x}/{y} from {shot.X}";
                        var expected=ShoulderOracle(map,shot,null);
                        Check(expected is >0 and <1 && Terrain(shot,map,out _)==TerrainResult.Contact,
                            "Missed tie at "+label);
                        Terrain(shot,map,out var hit);
                        At(hit,(double)expected!.Value,label);
                        var clear=new Segment(shot.X,shot.Y,z+1,shot.TX,shot.TY,z+1);
                        Check(!ShoulderOracle(map,clear,null).HasValue &&
                            Terrain(clear,map,out _)==TerrainResult.Clear,"Wrong clearance at "+label);
                        long before=GC.GetAllocatedBytesForCurrentThread();
                        bool changed=Terrain(shot,map,out var warm)!=TerrainResult.Contact || warm.Time!=hit.Time ||
                            Terrain(clear,map,out _)!=TerrainResult.Clear;
                        long bytes=GC.GetAllocatedBytesForCurrentThread()-before;
                        Check(!changed && bytes==0,$"Warm {label} changed={changed} allocated={bytes}");
                    }
                    int left=x-pitch,right=x+pitch;
                    var sight=new Segment(left,y,map.Grade(left,y)+RidgeTactics.SensorHeight,
                        right,y,map.Grade(right,y)+RidgeTactics.SensorHeight);
                    foreach(var shot in new[]{sight,Reverse(sight)})
                    {
                        var expected=ShoulderOracle(map,shot,null);
                        var result=Terrain(shot,map,out var hit);
                        Check(result==(expected.HasValue ? TerrainResult.Contact : TerrainResult.Clear),
                            "Coast visibility ray disagrees with surveyed crest");
                        if(expected.HasValue) At(hit,(double)expected.Value,"Coastal grazing ray");
                        rays.Begin(map,shot.X,y,2*pitch);
                        bool visible=!expected.HasValue && map.Visible(shot.X,y,shot.TX,y);
                        bool direct=map.FireLine(shot.X,y,shot.TX,y),cached=rays.FireLine(shot.TX,y);
                        Check(visible==direct && direct==cached &&
                            (visible || !map.SightFan(shot.X,y,shot.TX,y,shot.TX,y)),"Coastal sight disagreement");
                        long before=GC.GetAllocatedBytesForCurrentThread();
                        bool changed=map.FireLine(shot.X,y,shot.TX,y)!=direct || rays.FireLine(shot.TX,y)!=cached;
                        long bytes=GC.GetAllocatedBytesForCurrentThread()-before;
                        Check(!changed && bytes==0,$"Warm coastal sight changed={changed} allocated={bytes}");
                    }
                    found=true;
                    break;
                }
                Check(found,$"Missing coastal crest on {map.Code} side {side}");
            }
        }

        // Focused staging on the generated survey. A traversal exclusion
        // is not a wall. Both stations must be dry, off the steep cells
        // and free of other blockers. The decimal oracle, not FireLine,
        // decides whether intervening terrain actually covers the target.
        private static void CliffRays(RidgeMap map)
        {
            const int pitch=RidgeMap.ReliefPitch,eye=RidgeTactics.SensorHeight;
            var cfg=RidgeConfig.Standard;
            int range=cfg.Range(Hull.Patrol),radius=map.Scale.Radius(Hull.Patrol);
            var batch=new RidgeMap.SurveyRays();
            int sight=cfg.Sight(Hull.Patrol);
            foreach(int side in new[]{-1,1})
            {
                bool blocked=false,clear=false,physical=false;
                var faction=side<0 ? Side.Custodians : Side.FarShore;
                foreach(var wall in map.CliffWalls)
                {
                    if(blocked && clear && physical) break;
                    int cy=wall.T+pitch/2;
                    if(cy<=map.ShelfTop+3*pitch || cy>=map.Bottom-3*pitch) continue;
                    for(int cx=wall.L+pitch/2;cx<wall.R && !(blocked && clear && physical);cx+=pitch)
                    {
                        if((cx-OriginX)*side<=3*pitch || Math.Abs(cx-OriginX)>=map.LandMargin-3*pitch) continue;
                        // Both oblique diagonals of a two-by-four cell box.
                        for(int i=0;i<4;i++)
                        {
                            int dx=i<2 ? 2*pitch : pitch,dy=(i<2 ? pitch : 2*pitch)*((i&1)==0 ? 1 : -1);
                            int x=cx-dx,y=cy-dy,tx=cx+dx,ty=cy+dy;
                            if(map.CliffBank(x,y,radius,radius) || map.CliffBank(tx,ty,radius,radius)) continue;
                            int a=map.Grade(x,y),b=map.Grade(tx,ty);
                            if(Math.Abs(a-b)<FirstRise || Math.Min(a,b)<=RidgeCoast.Water ||
                               map.Blocked(x,y) || map.Blocked(tx,ty) || !map.Visible(x,y,tx,ty)) continue;
                            if(map.SupportsTravel(Hull.Patrol,x,y,tx,ty)) continue;
                            var ray=new Segment(x,y,a+eye,tx,ty,b+eye);
                            if(a<b) ray=Reverse(ray);
                            var expected=TriangleOracle(map.ReliefSurface,ray);
                            bool visible=!expected.HasValue;
                            if(visible && !physical) physical=DownhillGuard(map,ray,range,faction);
                            if(visible ? clear : blocked) continue;
                            foreach(var s in new[]{ray,Reverse(ray)})
                            {
                                var shot=new RidgeShotLine(s.X,s.Y,s.TX,s.TY);
                                batch.Begin(map,s.X,s.Y,range);
                                string label=$"{map.Code} ({s.X},{s.Y},{s.Z}) to ({s.TX},{s.TY},{s.TZ})";
                                Check(map.SupportsTravel(Hull.Patrol,s.X,s.Y,s.X,s.Y) &&
                                    !map.SupportsTravel(Hull.Patrol,s.X,s.Y,s.TX,s.TY),"Cliff traversal "+label);
                                Check(shot.Square<=(long)range*range &&
                                    shot.Within(map,range)==visible && batch.FireLine(s.TX,s.TY)==visible &&
                                    map.SightFan(s.X,s.Y,s.TX,s.TY,s.TX,s.TY)==visible,"Cliff sight "+label);
                                int reach=RidgeTactics.Elevated(cfg,map,s.X,s.Y,s.TX,s.TY,sight);
                                Check(reach==(s.Z>s.TZ ? RidgeTactics.MaximumSight(cfg,sight) : sight),
                                    "Cliff sight bonus "+label);
                                var actual=Terrain(s,map,out var hit);
                                Check(actual==(visible ? TerrainResult.Clear : TerrainResult.Contact),"Cliff sweep "+label);
                                if(!visible) At(hit,(double)TriangleOracle(map.ReliefSurface,s)!.Value,label);
                            }
                            if(visible) clear=true; else blocked=true;
                        }
                    }
                }
                Check(clear && blocked,$"No independent cliff contrast {map.Code} side {side}");
                Check(physical,$"No downhill {faction} Guard strike on {map.Code} side {side}");
            }
        }

        // A clear eye ray does not guarantee gun depression. On each
        // bank also find a shot admitted by the actual unmodified mount.
        // Sweep its quantized flight, including the short last interval,
        // against terrain and a stationary opposing worker's measured hull.
        private static bool DownhillGuard(RidgeMap map,Segment eye,int reach,Side side)
        {
            const int up=RidgeTactics.SensorHeight;
            var target=side==Side.Custodians ? Side.FarShore : Side.Custodians;
            var size=map.Scale.For(target,Hull.Worker);
            int floor=eye.TZ-up;
            var station=new Segment(eye.X,eye.Y,eye.Z-up,eye.TX,eye.TY,floor+size.Height/2);
            Check(RidgeMountGeometry.TryPatrol(map.Scale,side,out var mount),"Missing Guard mount");
            if(!mount.TryAim(station,eye.TX-eye.X,eye.TY-eye.Y,out var bore)) return false;
            Check(RidgeFlightPath.TryGuard(map,eye.X,eye.Y,reach,Duel.GuardProjectileSpeed.Initial,bore,out var path),
                "Admitted cliff mount lost its firing path");
            var body=new RidgeBody(new RidgeSite(0,0,Hull.Worker,eye.TX,eye.TY,size.HalfX,size.HalfY,0,map.Scale));
            for(int tick=1;tick<=path.Steps;tick++)
            {
                Check(path.Interval(tick,out var leg,out double duration),"Missing cliff flight interval");
                var expected=TriangleOracle(map.ReliefSurface,leg);
                var result=Terrain(leg,map,out var ground);
                Check(result==(expected.HasValue ? TerrainResult.Contact : TerrainResult.Clear),"Cliff flight grounding");
                if(expected.HasValue) At(ground,(double)expected.Value,"Cliff flight contact");
                if(Actor(leg,body,0,0,floor,floor,size.Height,out var impact,duration))
                    return !ground.Found || impact.Time<ground.Time;
                if(ground.Found) return false;
            }
            return false;
        }

        // The public map stores a submerged bed for the terrain mesh.
        // Rounds and eyes meet the surface, even far from the outer coast.
        private static void TidalRays(RidgeMap map)
        {
            const int water=RidgeCoast.Water,step=RidgeMap.ReliefPitch/2;
            var cfg=RidgeConfig.Standard;
            int sight=cfg.Sight(Hull.Patrol);
            foreach(var span in map.Tributaries)
            {
                int x=span.X,y=(span.Low+span.High)/2,ty=y+step;
                int a=map.Grade(x,y),b=map.Grade(x,ty);
                if(!map.TributaryWet(x,y) || !map.TributaryWet(x,ty) ||
                    Math.Max(a,b)>=water-step || Math.Abs(a-b)<step/4 || !map.Visible(x,y,x,ty)) continue;
                var down=new Segment(x,y,water+1,x,y,water-1);
                Terrain(down,map,out var hit);
                At(hit,.5,"Submerged river bed exposed "+map.Code);
                Terrain(Reverse(down),map,out var overlap);
                At(overlap,0,"Initial water overlap");
                var skim=new Segment(x,y,water+1,x,ty,water+1);
                if(TriangleOracle(map.ReliefSurface,skim).HasValue) continue;
                Check(Terrain(skim,map,out _)==TerrainResult.Clear && map.FireLine(x,y,x,ty),
                    "Surface skim blocked");
                Check(RidgeTactics.Elevated(cfg,map,x,y,x,ty,sight)==sight &&
                    RidgeTactics.Elevated(cfg,map,x,ty,x,y,sight)==sight,
                    "Bed depth granted a downhill sight bonus");
                var range=new RidgeTactics.SightRange(cfg,sight);
                int grade=int.MinValue,back=int.MinValue;
                long outside=(long)sight*sight+1;
                Check(!range.Contains(map,x,y,outside,ref grade,new[]{b},0) &&
                    !range.Contains(map,x,ty,outside,ref back,new[]{a},0),
                    "Prepared sight disagrees over water");
                return;
            }
            throw new InvalidOperationException("Missing deep river control "+map.Code);
        }

        private static void Coasts(RidgeMap map)
        {
            var sea=map.Coast;
            int water=RidgeCoast.Water;
            var outside=new Segment(OriginX,map.Top-1,map.HighGround+1,OriginX,map.Top,map.HighGround+1);
            Check(Terrain(outside,map,out var invalid)==TerrainResult.Unsupported && !invalid.Found &&
                Terrain(Reverse(outside),map,out _)==TerrainResult.Unsupported,"Off-map input silently cleared");
            var shoal=sea.Shoals[0];
            var down=new Segment(shoal.X,shoal.Y,water+1,shoal.X,shoal.Y,water-1);
            Check(sea.Wet(shoal.X,shoal.Y) && Terrain(down,map,out _)==TerrainResult.Contact,"Open water missing");
            Terrain(down,map,out var seaHit);
            At(seaHit,.5,"Water datum");

            // A genuine diagonal shore cut above the water datum. The
            // dry half is closed. Its signed cross gives the independent time.
            foreach(var cut in sea.Cuts)
            {
                int x=cut.X,y=cut.EndY,tx=cut.EndX,ty=cut.Y;
                if(cut.Cross(x,y)>0) { (x,tx)=(tx,x); (y,ty)=(ty,y); }
                int px=(3*x+tx)/4,py=(3*y+ty)/4,qx=(x+3*tx)/4,qy=(y+3*ty)/4;
                if(!sea.Wet(px,py) || sea.Wet(qx,qy)) continue;
                long a=cut.Cross(px,py),b=cut.Cross(qx,qy);
                if(a>=0 || b<=0 || sea.IntersectsDry(px,py,qx,qy,49,100)) continue;
                int bank=water+1;
                var bounds=sea.DryBounds(Math.Min(px,qx),Math.Min(py,qy),Math.Max(px,qx),Math.Max(py,qy));
                if(bounds.Low<bank) continue;
                var ray=new Segment(px,py,bank,qx,qy,bank);
                Terrain(ray,map,out var edge);
                At(edge,(double)a/(a-b),"Irregular dry lip");
                int above=bounds.High+1;
                Check(Terrain(new Segment(px,py,above,qx,qy,above),map,out _)==TerrainResult.Clear,
                    "One mm over the dry upper bound blocked");
                return;
            }
            throw new InvalidOperationException($"Missing diagonal apron control for {map.Code}");
        }

        // The shoulder is nonlinear between the terrain and the lip. Local
        // lanes stay on exposed dry ground, apart from the explicit mouth
        // and open-water checks above. Opposite exterior endpoints can enclose
        // a short inland span. Exercise a true corner and a one-mm near tie.
        private static (int Hit,int Miss) Transitions(RidgeMap map)
        {
            int hits=0,misses=0;
            const int step=RidgeMap.ReliefPitch/2;
            int north=map.ShelfTop;
            var grid=map.ReliefSurface;
            void Verify(Segment s)
            {
                var expected=ShoulderOracle(map,s,TriangleOracle(grid,s,map));
                var actual=Terrain(s,map,out var hit);
                string label=$"mixed {map.Code} ({s.X},{s.Y},{s.Z}) to ({s.TX},{s.TY},{s.TZ})";
                if(expected.HasValue)
                {
                    Check(actual==TerrainResult.Contact,"Missed "+label);
                    At(hit,(double)expected.Value,label);
                    hits++;
                }
                else
                {
                    Check(actual==TerrainResult.Clear && !hit.Found,"Spurious or unsupported "+label);
                    misses++;
                }
            }
            void Lane(int x,int y,int tx,int ty)
            {
                int a=map.Grade(x,y),b=map.Grade(tx,ty);
                foreach(var path in new[]{
                    new Segment(x,y,a+1,tx,ty,b-1),
                    new Segment(x,y,a+1,tx,ty,b+1),
                    new Segment(x,y,a+RidgeTactics.SensorHeight,tx,ty,b+RidgeTactics.SensorHeight)})
                {
                    Verify(path);
                    Verify(Reverse(path));
                }
            }
            foreach(int sign in new[]{-1,1})
            {
                int edge=OriginX+sign*map.LandMargin,mid=OriginX+sign*(map.LandMargin/2);
                int side=(north+map.Bottom)/2;
                Lane(mid-step,north-step,mid+step+1,north+step);
                Lane(edge-sign*step,side-step,edge+sign*step,side+step+1);
                Lane(edge+sign*step,north-step,edge-sign*step,north+step);
                Lane(edge-sign*step,north-step,edge+sign*step,north+step);
                Lane(edge-sign*(step+1),north-step,edge+sign*step,north+step);
                Lane(edge-sign*2*step,north-step,edge+sign*step,north+2*step);
                Lane(edge,north-step,edge,north+step);
                Lane(edge-sign*step,north,edge+sign*step,north);
                // The surveyed lip can fall inside the nominal shoulder.
                // Move inward to the first fully dry lane, staying outside
                // the inland grid on each axis. Open-water cuts are separate.
                int slope=north-RidgeCoast.Slope/2;
                while(slope+step<north && !map.Coast.Dry(mid,slope,step,step)) slope+=step;
                Check(slope+step<north,"No dry northern shoulder on "+map.Code);
                Lane(mid,slope,mid+step,slope+step);
                int flank=edge+sign*(map.Coast.SideEnd-map.LandMargin)/2;
                while(Math.Abs(flank-edge)>step && !map.Coast.Dry(flank,side,step,step)) flank-=sign*step;
                Check(Math.Abs(flank-edge)>step,"No dry return shoulder on "+map.Code);
                Lane(flank,side,flank-sign*step,side+step);
            }
            Check(hits>0 && misses>0,"No mixed contact contrast");
            return (hits,misses);
        }

        // Independent exhaustive oracle for these bounded dry lanes. Enumerate
        // all X/Y half-mm stations and seams as rational numbers. Check each
        // tie and the entire open interval to the next one, with no DryBounds
        // pruning and no reuse of the sweep's integer projection or recursion.
        private static decimal? ShoulderOracle(RidgeMap map,Segment s,decimal? nearest)
        {
            int west=OriginX-map.LandMargin,east=OriginX+map.LandMargin;
            int dx=s.TX-s.X,dy=s.TY-s.Y,dz=s.TZ-s.Z;
            var times=new List<(int N,int D)>{(0,1),(1,1)};
            void Cuts(int length)
            {
                int d=2*Math.Abs(length);
                for(int i=1;i<d;i+=2) times.Add((i,d));
            }
            void Seam(int change,int length)
            {
                if(Math.Sign(change)==Math.Sign(length) && Math.Abs(change)<Math.Abs(length))
                    times.Add((Math.Abs(change),Math.Abs(length)));
            }
            Cuts(dx); Cuts(dy);
            Seam(west-s.X,dx); Seam(east-s.X,dx); Seam(map.ShelfTop-s.Y,dy);
            times.Sort((a,b)=>((long)a.N*b.D).CompareTo((long)b.N*a.D));
            decimal AtTime((int N,int D) q)=>(decimal)q.N/q.D;
            void Sample((int N,int D) a,(int N,int D) b)
            {
                int n=a.N+b.N,d=a.D+b.D;
                decimal x=((decimal)s.X*d+(decimal)dx*n)/d,y=((decimal)s.Y*d+(decimal)dy*n)/d;
                if(x>=west && x<=east && y>map.ShelfTop) return;
                int px=(int)Math.Round(x),py=(int)Math.Round(y);
                var sea=map.Coast;
                Check(!sea.Wet(px,py),"Shoulder control unexpectedly touched open water");
                int z=sea.DryGrade(px,py);
                decimal from=(decimal)(s.Z-z)*a.D+(decimal)dz*a.N;
                decimal to=(decimal)(s.Z-z)*b.D+(decimal)dz*b.N;
                decimal entry;
                if(from<0 || from==0 && to<=0) entry=AtTime(a);
                else if(to<0) entry=(decimal)(z-s.Z)/dz;
                else return;
                nearest=nearest.HasValue ? Math.Min(nearest.Value,entry) : entry;
            }
            var previous=times[0];
            Sample(previous,previous);
            foreach(var current in times)
            {
                if((long)previous.N*current.D==(long)current.N*previous.D) continue;
                Sample(previous,current);
                Sample(current,current);
                previous=current;
            }
            return nearest;
        }

        private static void Survey(RidgeMap map,int seed,ref int contacts,ref int clear,ref int crests,ref int slopes,
            ref int deckOnly,ref int screened)
        {
            var random=new Random(seed);
            const int pitch=RidgeMap.ReliefPitch,span=8*pitch;
            int inner=OriginX-map.LandMargin+span;
            var grid=map.ReliefSurface;
            Check(!map.HasWrecks,"The unoccupied sight control unexpectedly contains wrecks");
            int before=screened;
            for(int i=0;i<96;i++)
            {
                int x=random.Next(inner,2*OriginX-inner),y=random.Next(map.ShelfTop+span+1,map.Bottom-span);
                int tx=x+random.Next(-span,span+1),ty=y+random.Next(-span,span+1);
                if(i%6==0) tx=x;
                if(i%6==1) ty=y;
                if(i%6==2) ty=y+tx-x;
                if(i%6==3)
                {
                    // Exact grid vertices and shared diagonal, both ways.
                    x=grid.Left+(x-grid.Left)/pitch*pitch;
                    y=grid.Top+(y-grid.Top)/pitch*pitch;
                    tx=x+pitch; ty=y+pitch;
                }
                int eye=i%4==0 ? RidgeTactics.SensorHeight : 1;
                int z=Math.Max(map.Grade(x,y),RidgeCoast.Water)+eye;
                int tz=Math.Max(map.Grade(tx,ty),RidgeCoast.Water)+(i%4==1 ? -eye : eye);
                var s=new Segment(x,y,z,tx,ty,tz);
                foreach(var ray in new[]{s,Reverse(s)})
                {
                    var bed=TriangleOracle(grid,ray);
                    var deck=DeckOracle(map,ray);
                    var expected=Earliest(bed,deck);
                    var result=Terrain(ray,map,out var hit);
                    string label=$"{map.Code} #{i} ({ray.X},{ray.Y},{ray.Z}) to ({ray.TX},{ray.TY},{ray.TZ})";
                    string evidence=$"{label} bed={bed} deck={deck} actual={result}/{(hit.Found ? hit.Time : -1):R}";
                    if(expected.HasValue)
                    {
                        Check(result==TerrainResult.Contact,"Missed "+evidence);
                        At(hit,(double)expected.Value,evidence);
                        contacts++;
                        if(!bed.HasValue && deckOnly++==0)
                        {
                            int highest=RidgeCoast.Water;
                            foreach(ref readonly var bridge in map.TidalSpans)
                                highest=Math.Max(highest,Math.Max(bridge.StartHeight,bridge.EndHeight));
                            int lift=highest-Math.Min(ray.Z,ray.TZ)+1;
                            var above=new Segment(ray.X,ray.Y,ray.Z+lift,ray.TX,ray.TY,ray.TZ+lift);
                            Check(lift>0 && !DeckOracle(map,above).HasValue && !TriangleOracle(grid,above).HasValue &&
                                Terrain(above,map,out var air)==TerrainResult.Clear && !air.Found,
                                "Clearance above the same deck failed "+evidence);
                            Console.WriteLine($"PASS steel contact and raised clear control {evidence}");
                        }
                        if(i%4!=1 && bed is >0 and <1) crests++;
                    }
                    else
                    {
                        Check(result==TerrainResult.Clear && !hit.Found,"Spurious contact "+evidence);
                        clear++;
                    }
                    if(eye==RidgeTactics.SensorHeight && map.Visible(ray.X,ray.Y,ray.TX,ray.TY))
                    {
                        // The same observer height is measured from the occupied
                        // support, including an endpoint on an existing deck.
                        var eyeRay=new Segment(ray.X,ray.Y,SightHeight(map,ray.X,ray.Y),
                            ray.TX,ray.TY,SightHeight(map,ray.TX,ray.TY));
                        var eyeBed=TriangleOracle(grid,eyeRay);
                        var eyeDeck=DeckOracle(map,eyeRay);
                        var obstruction=Earliest(eyeBed,eyeDeck);
                        var wood=WoodOracle(map,eyeRay);
                        bool woodClear=map.WoodlandSight(ray.X,ray.Y,ray.TX,ray.TY);
                        bool fire=map.FireLine(ray.X,ray.Y,ray.TX,ray.TY);
                        var terrain=Terrain(eyeRay,map,out var terrainHit);
                        string sight=$"{label} eyes={eyeRay.Z}/{eyeRay.TZ} bed={eyeBed} deck={eyeDeck} " +
                            $"wood={wood??"clear"} terrain={terrain}/{(terrainHit.Found ? terrainHit.Time : -1):R} " +
                            $"woodClear={woodClear} fire={fire}";
                        Check(terrain==(obstruction.HasValue ? TerrainResult.Contact : TerrainResult.Clear),
                            "Eye terrain sweep disagrees "+sight);
                        if(obstruction.HasValue) At(terrainHit,(double)obstruction.Value,sight);
                        else Check(!terrainHit.Found,"Unreported eye terrain contact "+sight);
                        Check(woodClear==(wood==null),"Woodland sight disagrees "+sight);
                        Check(fire==(!obstruction.HasValue && wood==null),"Production sight plane disagrees "+sight);
                        if(wood==null) slopes++;
                        else if(!obstruction.HasValue && screened++==before)
                            Console.WriteLine($"PASS woodland screens a clear terrain eye ray {sight}");
                    }
                }
            }
        }

        // Read standing geometry from the unoccupied survey. The exhaustive
        // check shares neither the wall index nor the game's sweep routines.
        private static string? WoodOracle(RidgeMap map,Segment ray)
        {
            string? InStand(int id)
            {
                foreach(var box in map.StandingWood(id))
                {
                    decimal first=0,last=1;
                    if(Clip(ray.X-box.L,ray.TX-box.L,ref first,ref last) &&
                        Clip(box.R-ray.X,box.R-ray.TX,ref first,ref last) &&
                        Clip(ray.Y-box.T,ray.TY-box.T,ref first,ref last) &&
                        Clip(box.B-ray.Y,box.B-ray.TY,ref first,ref last))
                        return $"stand {id} ({box.L},{box.T})–({box.R},{box.B})";
                }
                return null;
            }
            for(int bank=0;bank<RidgeMap.Banks;bank++)
            {
                for(int slot=0;slot<map.CoverCount;slot++)
                    if(InStand(bank*RidgeFeature.PerBank+slot) is string cover) return cover;
                for(int grove=0;grove<map.GroveCount;grove++)
                    if(InStand(RidgeFeature.Grove(bank,grove)) is string stand) return stand;
            }
            decimal dx=ray.TX-ray.X,dy=ray.TY-ray.Y,length=dx*dx+dy*dy;
            foreach(var plant in map.HighlandForest())
            {
                int flare=Math.Clamp((2*plant.Radius*RidgeMap.FlareMmPerMetre+500)/1000,
                    RidgeMap.MinFlare,RidgeMap.MaxFlare);
                if(plant.X<Math.Min(ray.X,ray.TX)-flare-1 || plant.X>Math.Max(ray.X,ray.TX)+flare+1 ||
                    plant.Y<Math.Min(ray.Y,ray.TY)-flare-1 || plant.Y>Math.Max(ray.Y,ray.TY)+flare+1) continue;
                decimal x=plant.X-ray.X,y=plant.Y-ray.Y,along=x*dx+y*dy,cross=x*dy-y*dx;
                decimal reach=(flare+.5m)*(flare+.5m);
                bool intersects=along<=0 ? x*x+y*y<=reach :
                    along>=length ? (x-dx)*(x-dx)+(y-dy)*(y-dy)<=reach : cross*cross<=reach*length;
                if(!intersects) continue;
                // The survey enumerates sockets independently of the tile index.
                // A missing socket cannot be counted as a legitimately trimmed root.
                Check(map.HighlandRoot(plant.X,plant.Y),
                    $"Survey root missing from the timber index at ({plant.X},{plant.Y})");
                if(map.StandingTree(plant.X,plant.Y))
                    return $"root ({plant.X},{plant.Y}) radius={flare} mm";
            }
            return null;
        }

        private static decimal? Earliest(decimal? first,decimal? second) =>
            first.HasValue && second.HasValue ? Math.Min(first.Value,second.Value) : first??second;

        // Independent decimal half-space clipping of the six finite faces.
        // Use only the published supports, width, end heights and thickness.
        // Do not share the flight solver's broad phase, clipping or height query.
        private readonly struct DeckSlab
        {
            private readonly RidgeMap.TidalSpan span;
            private readonly decimal dx,dy,square,rail;
            internal DeckSlab(in RidgeMap.TidalSpan span)
            {
                this.span=span;
                dx=(decimal)span.TX-span.X;
                dy=(decimal)span.TY-span.Y;
                square=dx*dx+dy*dy;
                decimal length=(decimal)Math.Sqrt((double)square);
                rail=span.HalfWidth*(length+square/length)/2;
            }
            private decimal Longitudinal(int x,int y)=>((decimal)x-span.X)*dx+((decimal)y-span.Y)*dy;
            private decimal Transverse(int x,int y)=>((decimal)y-span.Y)*dx-((decimal)x-span.X)*dy;
            private decimal Roof(decimal along)=>(decimal)span.StartHeight*square+
                ((decimal)span.EndHeight-span.StartHeight)*along;

            internal bool Support(int x,int y,out int height)
            {
                decimal along=Longitudinal(x,y);
                height=0;
                if(along<0 || along>square || Math.Abs(Transverse(x,y))>rail) return false;
                height=(int)Math.Round(Roof(along)/square,MidpointRounding.AwayFromZero);
                return true;
            }

            internal decimal? Enter(in Segment ray)
            {
                decimal a=Longitudinal(ray.X,ray.Y),b=Longitudinal(ray.TX,ray.TY);
                decimal c=Transverse(ray.X,ray.Y),d=Transverse(ray.TX,ray.TY);
                decimal u=Roof(a)-ray.Z*square,v=Roof(b)-ray.TZ*square;
                decimal thickness=RidgeMap.TidalSpan.Thickness*square;
                decimal first=0,last=1;
                return Clip(a,b,ref first,ref last) && Clip(square-a,square-b,ref first,ref last) &&
                    Clip(rail+c,rail+d,ref first,ref last) && Clip(rail-c,rail-d,ref first,ref last) &&
                    Clip(u,v,ref first,ref last) && Clip(thickness-u,thickness-v,ref first,ref last) ? first : null;
            }
        }

        private static int SightHeight(RidgeMap map,int x,int y)
        {
            foreach(ref readonly var span in map.TidalSpans)
                if(new DeckSlab(span).Support(x,y,out int height))
                    return Math.Max(height,RidgeCoast.Water)+RidgeTactics.SensorHeight;
            return Math.Max(map.Grade(x,y),RidgeCoast.Water)+RidgeTactics.SensorHeight;
        }

        private static decimal? DeckOracle(RidgeMap map,in Segment ray)
        {
            decimal? first=null;
            foreach(ref readonly var span in map.TidalSpans)
                first=Earliest(first,new DeckSlab(span).Enter(ray));
            return first;
        }

        private static bool Clip(decimal a,decimal b,ref decimal low,ref decimal high)
        {
            if(a>=0 && b>=0) return true;
            if(a<0 && b<0) return false;
            decimal t=a/(a-b);
            if(a<0) low=Math.Max(low,t);
            else high=Math.Min(high,t);
            return low<=high;
        }

        // Independent convex clipping. Visit every triangle in the ray's
        // rectangle. Three oriented sides and the barycentric height give
        // four half spaces. No grid walk, edge selection or sampled time.
        internal static decimal? TriangleOracle(RidgeMap.ReliefGrid grid,Segment s,RidgeMap? clip=null)
        {
            const int pitch=RidgeMap.ReliefPitch;
            // Clip against the exposed water independently of the
            // triangular bed, on the whole interval including seams.
            decimal? nearest=s.Z<=RidgeCoast.Water ? 0 : s.TZ<=RidgeCoast.Water ?
                (s.Z-(decimal)RidgeCoast.Water)/(s.Z-(decimal)s.TZ) : null;
            (int X,int Y,int H) V(int i,int j) => (grid.Left+i*pitch,grid.Top+j*pitch,grid.Height(i,j));
            static long SideOf((int X,int Y,int H) a,(int X,int Y,int H) b,int x,int y) =>
                (long)(b.X-a.X)*(y-a.Y)-(long)(b.Y-a.Y)*(x-a.X);
            void Face((int X,int Y,int H) a,(int X,int Y,int H) b,(int X,int Y,int H) c)
            {
                decimal first=0,last=1;
                if(clip!=null)
                {
                    int west=OriginX-clip.LandMargin,east=OriginX+clip.LandMargin;
                    if(!Clip(s.X-west,s.TX-west,ref first,ref last) ||
                        !Clip(east-s.X,east-s.TX,ref first,ref last) ||
                        !Clip(s.Y-clip.ShelfTop,s.TY-clip.ShelfTop,ref first,ref last) ||
                        Math.Max(s.Y,s.TY)<=clip.ShelfTop || first==last) return;
                }
                long p=SideOf(a,b,s.X,s.Y),q=SideOf(b,c,s.X,s.Y),r=SideOf(c,a,s.X,s.Y);
                long u=SideOf(a,b,s.TX,s.TY),v=SideOf(b,c,s.TX,s.TY),w=SideOf(c,a,s.TX,s.TY);
                if(Clip(p,u,ref first,ref last) && Clip(q,v,ref first,ref last) && Clip(r,w,ref first,ref last) &&
                    Clip(p*(c.H-s.Z)+q*(a.H-s.Z)+r*(b.H-s.Z),
                        u*(c.H-s.TZ)+v*(a.H-s.TZ)+w*(b.H-s.TZ),ref first,ref last) &&
                    (!nearest.HasValue || first<nearest.Value)) nearest=first;
            }
            int right=Math.Min(grid.Right-1,Math.Max(s.X,s.TX)),bottom=Math.Min(grid.Bottom-1,Math.Max(s.Y,s.TY));
            for(int i=Math.Max(0,(Math.Min(s.X,s.TX)-grid.Left)/pitch);i<=(right-grid.Left)/pitch;i++)
            for(int j=Math.Max(0,(Math.Min(s.Y,s.TY)-grid.Top)/pitch);j<=(bottom-grid.Top)/pitch;j++)
            {
                Face(V(i,j),V(i+1,j),V(i+1,j+1));
                Face(V(i,j),V(i+1,j+1),V(i,j+1));
            }
            return nearest;
        }
    }
}
