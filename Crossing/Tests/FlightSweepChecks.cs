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
            int contacts=0,clear=0,crests=0,slopes=0,transitions=0,misses=0;
            foreach(int seed in new[]{68231,615})
            foreach(bool compact in new[]{false,true})
            {
                var prior=RidgeMap.Generate(seed,compact).WithFrontier(true,true).WithCoast().WithBights();
                var map=prior.WithRelief().AtScale().WithSites(Array.Empty<RidgeSite>());
                var g=map.ReliefSurface;
                int x=g.Left+RidgeMap.ReliefPitch,y=g.Top+RidgeMap.ReliefPitch;
                int h=g.Height(1,1);
                var vertical=new Segment(x,y,h+1,x,y,h-1);
                Check(Terrain(vertical,prior,out _)==TerrainResult.Unsupported,"Historical grade treated as triangles");
                Check(Terrain(vertical,map,out var down)==TerrainResult.Contact,"Missed vertical surface");
                At(down,.5,"Vertical crossing");
                Terrain(Reverse(vertical),map,out var up);
                At(up,0,"Initial overlap");
                Coasts(map);
                var capes=prior.WithCapes().AtScale().WithSites(Array.Empty<RidgeSite>());
                Headlands(map,capes);
                var banks=prior.WithHeadlands().AtScale().WithSites(Array.Empty<RidgeSite>());
                SpurShots(capes,banks);
                var gullies=prior.WithGullies().AtScale().WithSites(Array.Empty<RidgeSite>());
                SpurShots(capes,gullies);
                GullyShots(banks,gullies);
                OutcropShots(gullies,prior.WithOutcrops().AtScale().WithSites(Array.Empty<RidgeSite>()));
                OutcropShots(gullies,prior.WithForeland().AtScale().WithSites(Array.Empty<RidgeSite>()));
                if(seed==68231 && !compact) GrazingSight(capes,banks);
                var counts=Transitions(map);
                transitions+=counts.Hit; misses+=counts.Miss;
                Survey(map,seed,ref contacts,ref clear,ref crests,ref slopes);
            }
            Check(contacts>0 && clear>0 && crests>0 && slopes>0,"Degenerate terrain sample");
            Console.WriteLine($"PASS exhaustive triangle oracle, both widths and banks, two seeds, {contacts} hits/{clear} clear, {crests} interior crossings, {slopes} independent sight comparisons");
            Console.WriteLine("PASS prior and outside surveys refused, open water and actual diagonal shoreline cut");
            Console.WriteLine("PASS gully ties and 1 mm clearance both directions, earlier headland blocks, retained crest");
            Console.WriteLine("PASS apron and foreland, oblique ties and 1 mm clearance, both banks, warm sweeps and sight allocation");
            Console.WriteLine($"PASS mixed survey oracle, {transitions} contacts/{misses} clear across north, returns, shoulders, corner ties and reverse seams");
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

        // Probe only changed points and recesses. A stale projectile chart
        // can pass unchanged island checks while blocking open water here.
        private static void Headlands(RidgeMap prior,RidgeMap map)
        {
            var previous=prior.Coast!;
            var sea=map.Coast!;
            int points=0,recesses=0;
            foreach(var edge in sea.Cuts)
            {
                if(edge.Region>=RidgeMap.Banks) continue;
                int x=edge.X,y=edge.Y,bit=1<<edge.Region;
                bool point=previous.Wet(x,y);
                int from=y-(point ? 1 : RidgeCoast.Draft);
                if(!sea.Wet(x,from) || previous.Wet(x,from)!=point) continue;
                var shot=new Segment(x,from,RidgeCoast.BankHeight,x,y,RidgeCoast.BankHeight);
                var old=Terrain(shot,prior,out var control);
                if(point)
                {
                    Check(old==TerrainResult.Clear,"Earlier coast blocked the future point");
                    points|=bit;
                }
                else
                {
                    At(control,0,"Earlier ground over the future cove");
                    recesses|=bit;
                }
                Terrain(shot,map,out var hit);
                At(hit,1,$"{map.Code} changed shore at {x}/{y}");
            }
            int banks=(1<<RidgeMap.Banks)-1;
            Check(points==banks && recesses==banks,$"{map.Code} missing headland flight controls");
        }

        // A ground bound left at the old flat apron can skip a full
        // ridge crossing. Exhaust the wire tie samples over the new crest
        // in both directions and require a real one-mm clearance control.
        private static void SpurShots(RidgeMap prior,RidgeMap map)
        {
            for(int bank=0;bank<RidgeMap.Banks;bank++)
            {
                var p=map.Coast!.SpurPeak(bank);
                int z=map.Grade(p.X,p.Y);
                const int span=RidgeMap.ReliefPitch;
                var shot=new Segment(p.X-span,p.Y,z-1,p.X+span,p.Y,z-1);
                foreach(var ray in new[]{shot,Reverse(shot)})
                {
                    var expected=ShoulderOracle(map,ray,null);
                    string label=$"{map.Code} headland {bank} from {ray.X}";
                    Check(Terrain(ray,prior,out _)==TerrainResult.Clear,"Old bank blocked "+label);
                    var actual=Terrain(ray,map,out var hit);
                    Check(expected is >0 and <1 && actual==TerrainResult.Contact,"Missed "+label);
                    At(hit,(double)expected!.Value,label);
                    var above=new Segment(ray.X,ray.Y,z+1,ray.TX,ray.TY,z+1);
                    Check(Terrain(above,map,out _)==TerrainResult.Clear,"Spurious "+label);
                }
            }
        }

        // The crest stays fixed on the next survey. A stale projectile
        // chart can pass there and block the new channels. The staged
        // half-metre section here crosses the outer cut on both banks.
        // Revisit its station if the surveyed folds change.
        private static void GullyShots(RidgeMap prior,RidgeMap map)
        {
            const int outward=2250,seaward=6375,span=250;
            for(int bank=0;bank<RidgeMap.Banks;bank++)
            {
                var p=map.Coast!.SpurPeak(bank);
                int x=p.X+(p.X<OriginX ? -outward : outward),y=p.Y-seaward;
                int z=Enumerable.Range(x-span,2*span+1).Max(at=>map.Grade(at,y));
                var tie=new Segment(x-span,y,z,x+span,y,z);
                string label=$"{map.Code} gully {bank} at {x},{y}";
                Check(prior.Headlands && !prior.Gullies && map.Gullies &&
                    prior.Grade(p.X,p.Y)==map.Grade(p.X,p.Y),"Changed crest or missing "+label);
                foreach(var shot in new[]{tie,Reverse(tie)})
                {
                    var expected=ShoulderOracle(map,shot,null);
                    var actual=Terrain(shot,map,out var hit);
                    Check(expected.HasValue && actual==TerrainResult.Contact,"Missed tie "+label);
                    At(hit,(double)expected!.Value,label);
                    var above=new Segment(shot.X,y,z+1,shot.TX,y,z+1);
                    Check(!ShoulderOracle(map,above,null).HasValue &&
                        Terrain(above,map,out _)==TerrainResult.Clear,"Blocked clearance "+label);
                    var old=ShoulderOracle(prior,above,null);
                    var previous=Terrain(above,prior,out var control);
                    Check(old.HasValue && previous==TerrainResult.Contact,"Missing stale-chart control "+label);
                    At(control,(double)old!.Value,"Earlier "+label);
                }
            }
        }

        // A stale apron reads clear even when a short oblique flight
        // clips the new face. Exhaust half a metre at each actual knot.
        // Keep oracle and setup allocations outside the warmed query pair.
        private static void OutcropShots(RidgeMap prior,RidgeMap map)
        {
            const int arm=RidgeMap.ReliefPitch,span=arm/8;
            var rays=new RidgeMap.SurveyRays();
            int open=0;
            foreach(var p in map.Coast!.OutcropPeaks)
            {
                int z=map.Grade(p.X,p.Y);
                var tie=new Segment(p.X-span,p.Y-span/2,z,p.X+span,p.Y+span/2,z);
                string label=$"{map.Code} outcrop {p}";
                foreach(var shot in new[]{tie,Reverse(tie)})
                {
                    var expected=ShoulderOracle(map,shot,null);
                    var status=Terrain(shot,map,out var hit);
                    Check(expected is >0 and <1 && status==TerrainResult.Contact,"Missed "+label);
                    At(hit,(double)expected!.Value,label);
                    var clear=new Segment(shot.X,shot.Y,z+1,shot.TX,shot.TY,z+1);
                    Check(Terrain(shot,prior,out _)==TerrainResult.Clear &&
                        !ShoulderOracle(map,clear,null).HasValue &&
                        Terrain(clear,map,out _)==TerrainResult.Clear,"Wrong clearance "+label);
                    int dx=shot.X<p.X ? arm : -arm;
                    int x=p.X-dx,tx=p.X+dx;
                    rays.Begin(map,x,p.Y,2*arm);
                    // The east forest already blocks some horizontal
                    // shots. Its walls and the ground are separate tests.
                    bool visible=prior.Visible(x,p.Y,tx,p.Y);
                    if(visible) open|=p.X<OriginX ? 1 : 2;
                    Check(visible==map.Visible(x,p.Y,tx,p.Y) &&
                        prior.FireLine(x,p.Y,tx,p.Y)==visible && !map.FireLine(x,p.Y,tx,p.Y) &&
                        !rays.FireLine(tx,p.Y),"Stale sight "+label);
                    long before=GC.GetAllocatedBytesForCurrentThread();
                    bool changed=Terrain(shot,map,out var warm)!=status || warm.Time!=hit.Time ||
                        Terrain(clear,map,out _)!=TerrainResult.Clear ||
                        map.FireLine(x,p.Y,tx,p.Y) || rays.FireLine(tx,p.Y);
                    long bytes=GC.GetAllocatedBytesForCurrentThread()-before;
                    Check(!changed && bytes==0,$"Warm {label} changed={changed} allocated={bytes}");
                }
            }
            Check(open==3,"Missing unoccluded crest comparison on "+map.Code);
        }

        // A legal low ray on the first ShoreRain fold could pass every
        // outer grade station but strike between them. Keep these short
        // wire oracles here with the trajectory checks. A changed survey
        // needs new witnesses, not a tolerance for missed contacts.
        private static void GrazingSight(RidgeMap prior,RidgeMap map)
        {
            const int y=-428000;
            const int tieLeft=-251326,tieRight=-244738;
            int peak=Enumerable.Range(tieLeft,tieRight-tieLeft+1).Max(x=>map.Grade(x,y));
            var local=new RidgeMap.SurveyRays();
            void Probe(int x,int tx,bool blocked,int clearance)
            {
                int z=map.Grade(x,y)+RidgeTactics.SensorHeight;
                int tz=map.Grade(tx,y)+RidgeTactics.SensorHeight;
                if(clearance>=0) Check(z==tz && z==peak+clearance,"Wrong surveyed tie or positive control");
                var shot=new Segment(x,y,z,tx,y,tz);
                foreach(var s in new[]{shot,Reverse(shot)})
                {
                    var expected=ShoulderOracle(map,s,null);
                    string label=$"Grazing survey {map.Code} {s.X} to {s.TX}";
                    Check(expected.HasValue==blocked && prior.FireLine(s.X,y,s.TX,y) &&
                        map.Clear(s.X,y,s.TX,y),label+" oracle or legal route");
                    var result=Terrain(s,map,out var hit);
                    Check(result==(blocked ? TerrainResult.Contact : TerrainResult.Clear),label+" flight");
                    if(expected.HasValue) At(hit,(double)expected.Value,label);
                    local.Begin(map,s.X,y,Math.Abs(s.TX-s.X));
                    bool direct=map.FireLine(s.X,y,s.TX,y),cached=local.FireLine(s.TX,y);
                    Check(direct==!blocked && cached==direct && (!blocked || !map.SightFan(s.X,y,s.TX,y,s.TX,y)),
                        $"{label} expected clear={!blocked} got direct={direct} cached={cached}");
                }
            }
            Probe(-257000,-244250,true,-1);
            Probe(-242750,-250197,true,-1);
            Probe(tieLeft,tieRight,true,0);
            Probe(-251322,-244742,false,1);
        }

        private static void Coasts(RidgeMap map)
        {
            var sea=map.Coast!;
            int bank=RidgeCoast.BankHeight,water=RidgeCoast.Water;
            var outside=new Segment(OriginX,map.Top-1,map.HighGround+1,OriginX,map.Top,map.HighGround+1);
            Check(Terrain(outside,map,out var invalid)==TerrainResult.Unsupported && !invalid.Found &&
                Terrain(Reverse(outside),map,out _)==TerrainResult.Unsupported,"Off-map input silently cleared");
            var mouth=new Segment(OriginX,map.ShelfTop-2,water+1,OriginX,map.ShelfTop-1,water+1);
            Check(sea.Wet(mouth.TX,mouth.TY) && Terrain(mouth,map,out _)==TerrainResult.Clear,
                "Exposed water inherited a dry face from inland");
            var inlet=new Segment(mouth.X,mouth.Y,mouth.Z,mouth.TX,map.ShelfTop+2,mouth.TZ);
            Check(Terrain(inlet,map,out var lip)==TerrainResult.Contact,"Inlet missed the inland edge");
            At(lip,.5,"Inlet starts above water");
            var shoal=sea.Shoals[0];
            var down=new Segment(shoal.X,shoal.Y,water+1,shoal.X,shoal.Y,water-1);
            Check(sea.Wet(shoal.X,shoal.Y) && Terrain(down,map,out _)==TerrainResult.Contact,"Open water missing");
            Terrain(down,map,out var seaHit);
            At(seaHit,.5,"Water datum");

            // A genuine diagonally cut island on the flat outer apron. The
            // dry half is closed. Its signed cross gives the independent time.
            foreach(var cut in sea.Cuts)
            {
                if(cut.Bounds.B>sea.ShelfTop-sea.MaximumNorthSlope) continue;
                int x=cut.X,y=cut.EndY,tx=cut.EndX,ty=cut.Y;
                if(cut.Cross(x,y)>0) { (x,tx)=(tx,x); (y,ty)=(ty,y); }
                int px=(3*x+tx)/4,py=(3*y+ty)/4,qx=(x+3*tx)/4,qy=(y+3*ty)/4;
                if(!sea.Wet(px,py) || sea.Wet(qx,qy)) continue;
                long a=cut.Cross(px,py),b=cut.Cross(qx,qy);
                if(a>=0 || b<=0 || sea.IntersectsDry(px,py,qx,qy,49,100)) continue;
                var ray=new Segment(px,py,bank,qx,qy,bank);
                Terrain(ray,map,out var edge);
                At(edge,(double)a/(a-b),"Irregular dry lip");
                Check(Terrain(new Segment(px,py,bank+1,qx,qy,bank+1),map,out _)==TerrainResult.Clear,
                    "One mm over apron blocked");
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
                int slope=north-RidgeCoast.Slope/2;
                Lane(mid,slope,mid+step,slope+step);
                int flank=edge+sign*(map.Coast!.SideEnd-map.LandMargin)/2;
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
                var sea=map.Coast!;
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

        private static void Survey(RidgeMap map,int seed,ref int contacts,ref int clear,ref int crests,ref int slopes)
        {
            var random=new Random(seed);
            const int pitch=RidgeMap.ReliefPitch,span=8*pitch;
            int inner=OriginX-map.LandMargin+span;
            var grid=map.ReliefSurface;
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
                int z=map.Grade(x,y)+eye,tz=map.Grade(tx,ty)+(i%4==1 ? -eye : eye);
                var s=new Segment(x,y,z,tx,ty,tz);
                foreach(var ray in new[]{s,Reverse(s)})
                {
                    var expected=TriangleOracle(grid,ray);
                    var result=Terrain(ray,map,out var hit);
                    string label=$"{map.Code} #{i} ({ray.X},{ray.Y},{ray.Z}) to ({ray.TX},{ray.TY},{ray.TZ})";
                    if(expected.HasValue)
                    {
                        Check(result==TerrainResult.Contact,"Missed "+label);
                        At(hit,(double)expected.Value,label);
                        contacts++;
                        if(i%4!=1 && hit.Time>0 && hit.Time<1) crests++;
                    }
                    else
                    {
                        Check(result==TerrainResult.Clear && !hit.Found,"Spurious contact "+label);
                        clear++;
                    }
                    if(eye==RidgeTactics.SensorHeight && map.Visible(ray.X,ray.Y,ray.TX,ray.TY))
                    {
                        Check(map.FireLine(ray.X,ray.Y,ray.TX,ray.TY)==!expected.HasValue,
                            "Production sight plane disagrees "+label);
                        slopes++;
                    }
                }
            }
        }

        // Independent convex clipping. Visit every triangle in the ray's
        // rectangle. Three oriented sides and the barycentric height give
        // four half spaces. No grid walk, edge selection or sampled time.
        private static decimal? TriangleOracle(RidgeMap.ReliefGrid grid,Segment s,RidgeMap? clip=null)
        {
            const int pitch=RidgeMap.ReliefPitch;
            decimal? nearest=null;
            static bool Cut(decimal a,decimal b,ref decimal low,ref decimal high)
            {
                if(a>=0 && b>=0) return true;
                if(a<0 && b<0) return false;
                decimal t=a/(a-b);
                if(a<0) low=Math.Max(low,t);
                else high=Math.Min(high,t);
                return low<=high;
            }
            (int X,int Y,int H) V(int i,int j) => (grid.Left+i*pitch,grid.Top+j*pitch,grid.Height(i,j));
            static long SideOf((int X,int Y,int H) a,(int X,int Y,int H) b,int x,int y) =>
                (long)(b.X-a.X)*(y-a.Y)-(long)(b.Y-a.Y)*(x-a.X);
            void Face((int X,int Y,int H) a,(int X,int Y,int H) b,(int X,int Y,int H) c)
            {
                decimal first=0,last=1;
                if(clip!=null)
                {
                    int west=OriginX-clip.LandMargin,east=OriginX+clip.LandMargin;
                    if(!Cut(s.X-west,s.TX-west,ref first,ref last) ||
                        !Cut(east-s.X,east-s.TX,ref first,ref last) ||
                        !Cut(s.Y-clip.ShelfTop,s.TY-clip.ShelfTop,ref first,ref last) ||
                        Math.Max(s.Y,s.TY)<=clip.ShelfTop || first==last) return;
                }
                long p=SideOf(a,b,s.X,s.Y),q=SideOf(b,c,s.X,s.Y),r=SideOf(c,a,s.X,s.Y);
                long u=SideOf(a,b,s.TX,s.TY),v=SideOf(b,c,s.TX,s.TY),w=SideOf(c,a,s.TX,s.TY);
                if(Cut(p,u,ref first,ref last) && Cut(q,v,ref first,ref last) && Cut(r,w,ref first,ref last) &&
                    Cut(p*(c.H-s.Z)+q*(a.H-s.Z)+r*(b.H-s.Z),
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
