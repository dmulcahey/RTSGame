#nullable enable
using System;
using System.Buffers;
using System.Collections.Generic;
using System.Threading;
using static Crossing.RidgeLayout;

namespace Crossing
{
    public sealed partial class RidgeCoast
    {
        // Extrapolated vertices include those just under water. Do not
        // substitute water level or an inland cell with a different origin.
        internal int CoastalVertex(int x,int y)=>outer.At(x,y);
    }

    public sealed partial class RidgeMap
    {
        // Off-road support is a property of the public mesh. Density,
        // roads and grass/fern samples never enter collision. A turning
        // chassis must support every yaw. For straight aligned translation,
        // resolve longitudinal and cross-slope separately. The conservative
        // high-load centre projects from the top of the mobile envelope
        // and must stay within its support rectangle. No hull scales a cliff.
        internal int TurnGrade(Hull kind)
        {
            if(!RidgeConvoy.Large(kind)) return CliffRise;
            var size=Scale.Site(kind);
            return StableGrade(Math.Min(size.HalfX,size.HalfY),size.Height);
        }

        private static int StableGrade(int half,int height)=>
            (int)Math.Min(CliffRise,(long)half*ReliefPitch/height);

        private readonly struct Footing
        {
            internal readonly double X,Y,DX,DY,Across,Along,EX,EY,C,S,Diagonal;
            internal readonly int CrossGrade,LongGrade;
            private readonly bool turning;
            internal Footing(double x,double y,double tx,double ty,int hx,int hy,int cross,int forward,
                int heading=-1)
            {
                X=x;Y=y;DX=tx-x;DY=ty-y;
                Across=hx;Along=hy;turning=heading<0;
                CrossGrade=cross;LongGrade=forward;
                C=1;S=0;
                if(heading>0)
                {
                    ref readonly var axis=ref RidgeHeading.At(heading);
                    C=axis.Cos;S=axis.Sin;
                }
                EX=Math.Abs(C)*hx+Math.Abs(S)*hy;
                EY=Math.Abs(S)*hx+Math.Abs(C)*hy;
                // Battlefield.Clip already allows half a millimetre.
                // Preserve independent X and Y rounding on a diagonal.
                Diagonal=Math.Abs(C-S)*hx+Math.Abs(C+S)*hy+Battlefield.ClipMargin;
            }

            internal long Limit=>(long)Math.Min(CrossGrade,LongGrade)*Math.Min(CrossGrade,LongGrade);

            // Clip the swept centre against the actual face expanded by
            // the footprint. X, Y, diagonal and the two local chassis axes
            // are the separating axes of the triangle and the rectangle.
            internal bool Touches(int l,int t,bool upper,double enter,double leave)
            {
                double dx=X-l,dy=Y-t;
                if(!Battlefield.Clip(dx-dy,DX-DY,upper ? -Diagonal : -ReliefPitch-Diagonal,
                    upper ? ReliefPitch+Diagonal : Diagonal,ref enter,ref leave)) return false;
                if(S==0) return true;
                return Axis(dx,dy,C,S,Across,upper,ref enter,ref leave) &&
                    Axis(dx,dy,-S,C,Along,upper,ref enter,ref leave);
            }

            private bool Axis(double x,double y,double a,double b,double extent,bool upper,
                ref double enter,ref double leave)
            {
                extent+=(Math.Abs(a)+Math.Abs(b)-1)*Battlefield.ClipMargin;
                double adjacent=upper ? a : b,far=a+b;
                double low=Math.Min(0,Math.Min(adjacent,far))*ReliefPitch-extent;
                double high=Math.Max(0,Math.Max(adjacent,far))*ReliefPitch+extent;
                return Battlefield.Clip(a*x+b*y,a*DX+b*DY,low,high,ref enter,ref leave);
            }

            internal bool Tilt(double dx,double dy)
            {
                double grade=dx*dx+dy*dy;
                if(grade<=Limit) return false;
                if(turning || grade>(long)CliffRise*CliffRise) return true;
                return Math.Abs(C*dx+S*dy)>CrossGrade || Math.Abs(C*dy-S*dx)>LongGrade;
            }
        }

        // The inner sheet has a half-cell border. The coast uses its own
        // lattice along the outer returns and beyond the northern seam.
        // Cache only tile maxima, never a second copy of the height field
        // or a per-hull obstacle mesh. Bounds are inclusive in wire mm.
        private sealed class TravelSheet
        {
            private const int Step=ReliefPitch, Cells=(1<<RidgeTileRanges.Shift)/Step, Tile=Cells*Step;
            private readonly int left,top,right,bottom,columns,rows;
            private readonly ReliefGrid? land;
            private readonly RidgeCoast? coast;
            private readonly long[] steepest;

            internal TravelSheet(RidgeMap map,bool inland)
            {
                if(inland)
                {
                    land=map.ReliefSurface;
                    left=land.Left;right=land.Right;top=land.Top;bottom=land.Bottom;
                }
                else
                {
                    coast=map.Coast;
                    left=coast.Left;right=coast.Right;top=coast.Top;bottom=coast.Bottom;
                }
                columns=(right-left+Tile-1)/Tile;
                rows=(bottom-top+Tile-1)/Tile;
                steepest=new long[checked(columns*rows)];
                for(int y=top;y<bottom;y+=Step)
                for(int x=left;x<right;x+=Step)
                {
                    if(coast!=null && y>=coast.ShelfTop && x>=OriginX-coast.SideStart &&
                        x+Step<=OriginX+coast.SideStart) continue;
                    Heights(x,y,out int a,out int b,out int c,out int d);
                    static long Sq(long value)=>value*value;
                    int k=(y-top)/Tile*columns+(x-left)/Tile;
                    steepest[k]=Math.Max(steepest[k],Math.Max(Sq(b-a)+Sq(d-b),Sq(c-a)+Sq(d-c)));
                }
            }

            private void Heights(int x,int y,out int a,out int b,out int c,out int d)
            {
                if(land!=null)
                {
                    int i=(x-left)/Step,j=(y-top)/Step;
                    a=land.Height(i,j);b=land.Height(i+1,j);
                    c=land.Height(i,j+1);d=land.Height(i+1,j+1);
                }
                else
                {
                    a=coast!.CoastalVertex(x,y);b=coast.CoastalVertex(x+Step,y);
                    c=coast.CoastalVertex(x,y+Step);d=coast.CoastalVertex(x+Step,y+Step);
                }
            }

            // A chassis entering lengthwise can still have its rear on the
            // graded approach when its nose crosses a cliff under the steel.
            // Keep the full body between the rails. Along the road only the
            // part touching this cell needs deck support. Adjacent ground
            // and wet faces still pass their own independent sweeps.
            private static bool Carried(in Footing body,ReadOnlySpan<TidalSpan> spans,int x,int y,
                double enter,double leave)
            {
                if(spans.IsEmpty) return false;
                double x0=body.X+body.DX*enter,x1=body.X+body.DX*leave;
                double y0=body.Y+body.DY*enter,y1=body.Y+body.DY*leave;
                foreach(ref readonly var span in spans)
                {
                    if(!span.Overlap(x,y,x+Step,y+Step))continue;
                    double c=span.Cos,s=span.Sin;
                    double longitudinal=Math.Abs(body.C*c+body.S*s);
                    double lateral=Math.Abs(body.C*s-body.S*c);
                    double across=lateral*body.Across+longitudinal*body.Along;
                    double along=longitudinal*body.Across+lateral*body.Along;
                    if(Math.Max(Math.Abs(span.Across(x0,y0)),Math.Abs(span.Across(x1,y1)))+across>span.HalfWidth)
                        continue;
                    // Clip support to the part of this cell under the
                    // chassis. The rest can still be on its dry approach.
                    double at=span.Along(x,y);
                    double first=at+Step*(Math.Min(c,0)+Math.Min(s,0));
                    double last=at+Step*(Math.Max(c,0)+Math.Max(s,0));
                    double start=span.Along(x0,y0),end=span.Along(x1,y1);
                    double near=Math.Min(start,end)-along,far=Math.Max(start,end)+along;
                    double lo=Math.Max(first,near),hi=Math.Min(last,far);
                    if(hi<lo)
                    {
                        // The cell test includes rounded contact just outside
                        // the physical hull. Its margin-only contact still
                        // needs support. Keep the original interval whenever
                        // the hull itself overlaps the cell.
                        double margin=Battlefield.ClipMargin*(Math.Abs(c)+Math.Abs(s));
                        lo=Math.Max(first,near-margin);
                        hi=Math.Min(last,far+margin);
                    }
                    if(lo<0 || hi>span.Length || hi<lo) continue;
                    double rise=(span.EndHeight-span.StartHeight)*((double)Step/span.Length);
                    if(!body.Tilt(c*rise,s*rise))return true;
                }
                return false;
            }

            internal bool Clear(in Footing body,ReadOnlySpan<TidalSpan> spans=default)
            {
                double lowX=Math.Min(body.X,body.X+body.DX)-body.EX-Battlefield.ClipMargin;
                double highX=Math.Max(body.X,body.X+body.DX)+body.EX+Battlefield.ClipMargin;
                double lowY=Math.Min(body.Y,body.Y+body.DY)-body.EY-Battlefield.ClipMargin;
                double highY=Math.Max(body.Y,body.Y+body.DY)+body.EY+Battlefield.ClipMargin;
                if(highX<left || lowX>right || highY<top || lowY>bottom) return true;
                if(coast!=null && lowY>=coast.ShelfTop && lowX>=OriginX-coast.SideStart &&
                    highX<=OriginX+coast.SideStart) return true;
                // Include the cell on each side of an exact seam.
                int lo=Math.Max(0,(int)Math.Ceiling((lowY-top)/Tile)-1);
                int hi=Math.Min(rows-1,(int)Math.Floor((highY-top)/Tile));
                for(int j=lo;j<=hi;j++)
                {
                    int t=top+j*Tile;
                    double begin=0,end=1;
                    if(!Battlefield.Clip(body.Y,body.DY,t-body.EY,t+Tile+body.EY,ref begin,ref end)) continue;
                    double x0=body.X+body.DX*begin,x1=body.X+body.DX*end;
                    int first=Math.Max(0,(int)Math.Ceiling((Math.Min(x0,x1)-body.EX-left-Battlefield.ClipMargin)/Tile)-1);
                    int last=Math.Min(columns-1,(int)Math.Floor((Math.Max(x0,x1)+body.EX-left+Battlefield.ClipMargin)/Tile));
                    for(int i=first;i<=last;i++)
                    {
                        int l=left+i*Tile;
                        // Changed trial vertices invalidate every touching
                        // tile, including the one across an exact boundary.
                        // Re-test those triangles until the new sheet exists.
                        if(steepest[j*columns+i]<=body.Limit && coast?.PendingGrade(l,t,Tile)!=true) continue;
                        int xEnd=Math.Min(right,l+Tile),yEnd=Math.Min(bottom,t+Tile);
                        for(int y=t;y<yEnd;y+=Step)
                        {
                            double a0=begin,a1=end;
                            if(!Battlefield.Clip(body.Y,body.DY,y-body.EY,y+Step+body.EY,ref a0,ref a1))continue;
                            for(int x=l;x<xEnd;x+=Step)
                            {
                                double enter=a0,leave=a1;
                                if(!Battlefield.Clip(body.X,body.DX,x-body.EX,x+Step+body.EX,ref enter,ref leave)) continue;
                                if(coast!=null && y>=coast.ShelfTop && x>=OriginX-coast.SideStart &&
                                    x+Step<=OriginX+coast.SideStart) continue;
                                Heights(x,y,out int a,out int b,out int c,out int d);
                                if((body.Tilt(b-a,d-b) && body.Touches(x,y,true,enter,leave) ||
                                    body.Tilt(d-c,c-a) && body.Touches(x,y,false,enter,leave)) &&
                                    !Carried(body,spans,x,y,enter,leave)) return false;
                            }
                        }
                    }
                }
                return true;
            }
        }

        private TravelSheet? inlandTravel,coastalTravel;

        // The survey supplies both tread and ground elevations. A dry
        // shoulder can be walkable beside a deck without reaching its tread.
        // Check transitions before the flat-tile shortcut. The supported
        // longitudinal shoes still use the ordinary ground and span sweeps.
        private bool TreadTransitions(in Footing body,ReadOnlySpan<TidalSpan> spans)
        {
            if(spans.IsEmpty || body.DX==0 && body.DY==0) return true;
            double tx=body.X+body.DX,ty=body.Y+body.DY;
            double left=Math.Min(body.X,tx),right=Math.Max(body.X,tx);
            double top=Math.Min(body.Y,ty),bottom=Math.Max(body.Y,ty);
            foreach(ref readonly var deck in spans)
            {
                const double margin=Battlefield.ClipMargin;
                if(left-margin>deck.Right || right+margin<deck.Left ||
                    top-margin>deck.Bottom || bottom+margin<deck.Top) continue;
                if(!TreadSides(body,deck,body.X,body.Y,tx,ty)) return false;
                // Actor support and visibility read millimetre centres.
                // A sub-mm live stride must not switch those surfaces first.
                double rx=Math.Round(body.X),ry=Math.Round(body.Y);
                double rtx=Math.Round(tx),rty=Math.Round(ty);
                if((rx!=body.X || ry!=body.Y || rtx!=tx || rty!=ty) &&
                    !TreadSides(body,deck,rx,ry,rtx,rty)) return false;
            }
            return true;
        }

        private bool TreadSides(in Footing body,in TidalSpan deck,double x,double y,double tx,double ty)
        {
            double from=deck.Across(x,y),to=deck.Across(tx,ty);
            return TreadSide(body,deck,x,y,tx,ty,from,to) &&
                TreadSide(body,deck,x,y,tx,ty,-from,-to);
        }

        private bool TreadSide(in Footing body,in TidalSpan deck,double sx,double sy,double tx,double ty,
            double from,double to)
        {
            if((from<=deck.HalfWidth)==(to<=deck.HalfWidth)) return true;
            double fraction=(deck.HalfWidth-from)/(to-from);
            double x=sx+fraction*(tx-sx),y=sy+fraction*(ty-sy);
            double along=deck.Along(x,y);
            if(along<=0 || along>=deck.Length) return true;

            double rise=Math.Abs(deck.Elevation(x,y)-ReliefSurface.Sample(x,y));
            // As for the surveyed tread profile, allow millimetre rounding.
            // A chassis can bridge a lip only within its existing grade
            // allowance across the supporting footprint, never over a
            // longer run than the terrain cell used for that allowance.
            if(rise<=1) return true;
            double nx=-deck.Sin,ny=deck.Cos;
            double halfWidth=Math.Abs(nx*body.C+ny*body.S)*body.Across+
                Math.Abs(ny*body.C-nx*body.S)*body.Along;
            double run=Math.Min(2*halfWidth,ReliefPitch);
            if(run==0) return false;
            double grade=rise*ReliefPitch/run;
            return !body.Tilt(nx*grade,ny*grade);
        }

        private bool Supported(in Footing body)
        {
            if(BrokenGap(body.X,body.Y,body.X+body.DX,body.Y+body.DY,body.EX,body.EY)) return false;
            // Heights are immutable. The supporting road sections belong
            // to the live match or this seat's latest disclosed report.
            var spans=TidalSpans;
            if(!TreadTransitions(body,spans)) return false;
            var map=Survey;
            var land=Volatile.Read(ref map.inlandTravel) ??
                PublishGeometry(ref map.inlandTravel,new TravelSheet(map,true));
            if(!land.Clear(body,spans)) return false;
            if(Math.Min(body.Y,body.Y+body.DY)-body.EY>=ShelfTop &&
                Math.Max(Math.Abs(body.X-OriginX),Math.Abs(body.X+body.DX-OriginX))+body.EX<=LandMargin)
                return true;
            var coast=Volatile.Read(ref map.coastalTravel) ??
                PublishGeometry(ref map.coastalTravel,new TravelSheet(map,false));
            return coast.Clear(body);
        }

        // A turn footprint covers this point. Use the uninflated obstacle
        // rows from the same chart as the convoy layer, including standing
        // woodland after cuts. Exclude sites, traffic and separating wrecks.
        // Test the actual triangles at the most permissive grade.
        // A wet witness must be strictly submerged on the unclamped inland
        // grid and inside an installed tidal wall. Never infer water from a
        // broad-phase inlet box alone, or treat a deck as a blocked cell.
        internal bool TerrainBarrier(int x,int y,int supportHalf=0) =>
            !Battlefield.Clear(terrain,x,y,x,y,index:terrainIndex) ||
            !Supported(new Footing(x,y,x,y,supportHalf,supportHalf,CliffRise,CliffRise)) ||
            y>ShelfTop && y<Bottom && Math.Abs(x-OriginX)<LandMargin &&
            TidalBank(x,y) && InlandGrade(x,y)<RidgeCoast.Water && !TidalSupport(x,y,out _);

        // Only the fixed walls of this occupied snapshot. Unlike the
        // ordinary movement query this is a necessary condition for every
        // possible centre in the cell. Never sample traffic or wrecks here.
        internal bool BlocksCentre(int x,int y,int square,int disc,bool occupied)
        {
            if(TerrainBarrier(x,y,square) || Coast.WaterIndex.Contains(x,y) ||
                !Coast.CutsClear(x,y,x,y,square,square)) return true;
            if(!occupied) return false;
            if(disc>0 && !TimberClear(x,y,x,y,disc,disc)) return true;
            if(movementIndex==null) return false;
            var rows=new Battlefield.WallIndex.Rows(movementIndex,x-square,y-square,x+square,y+square);
            for(int i=rows.Next();i<WaterWallStart;i=rows.Next())
            {
                var box=walls[i];
                // MovementWalls pre-expands the lot and deposit rows.
                int pad=i<terrain.Length ? square : square-Clearance;
                if(x<box.L-pad || x>box.R+pad || y<box.T-pad || y>box.B+pad) continue;
                if(!SiteWall(i,out var site) || disc>=0 && site.IntersectsPath(x,y,x,y,disc,disc,false))
                    return true;
            }
            return false;
        }

        public bool SupportsTravel(Hull kind,double x,double y,double tx,double ty,int heading=-1)
        {
            bool Within(double px,double py)=>px>=OriginX-Margin && px<=OriginX+Margin && py>=Top && py<=Bottom;
            if(!Within(x,y) || !Within(tx,ty) ||
                heading< -1 || heading>=RidgeHeading.Turn) return false;
            if(heading<0 || !RidgeConvoy.Large(kind))
            {
                int extent=Scale.Wall(kind),grade=TurnGrade(kind);
                return Supported(new Footing(x,y,tx,ty,extent,extent,grade,grade));
            }
            var size=Scale.Site(kind);
            return Supported(new Footing(x,y,tx,ty,RidgeConvoy.Half(size.Width),RidgeConvoy.Half(size.Depth),
                StableGrade(size.HalfX,size.Height),StableGrade(size.HalfY,size.Height),heading));
        }

        internal bool MovementGeometry((int,int,int,int)[] geometry)=>geometry==walls;

        internal bool GroundBox(double x,double y,int hx,int hy,int grade)=>
            Supported(new Footing(x,y,x,y,hx,hy,grade,grade)) && TimberBoxClear(x,y,hx,hy) &&
            (wreckLayer==null || BoxBodies(wreckLayer.Index,false,x,y,hx,hy));

        internal bool GroundPassage(double x,double y,double tx,double ty,int hx,int hy,int grade=CliffRise)=>
            Supported(new Footing(x,y,tx,ty,hx,hy,grade,grade)) && TimberClear(x,y,tx,ty,hx,hy) &&
            WreckClear(x,y,tx,ty,hx,hy);

        internal bool SurveyApproachesStayInField()
        {
            // Corner and lattice searches already check their points.
            // Road chains and compiled deck turns go directly to sweeps.
            foreach(var road in TravelApproaches)
                if(!Contains(road.X,road.Y) || !Contains(road.TX,road.TY)) return false;
            if(CompilePortals(Clearance) is { } portals)
                foreach(var leg in portals.Forward)
                    if(leg.Turns && (!Contains(leg.From.Turn.X,leg.From.Turn.Y) ||
                        !Contains(leg.To.Turn.X,leg.To.Turn.Y))) return false;
            return true;
        }
    }

    public static partial class Battlefield
    {
        static partial void RepeatedStop();
        private static RouteResolution Trail(RidgeMap map,double sx,double sy,int tx,int ty,
            Func<double,double,double,double,bool> clear,Stack<(int X,int Y)> route,
            RidgeMap.BridgePortals? portals,out bool closed,int probeHalf=0,ConvoyLink? link=null,
            ForwardCorners? attempts=null,bool traffic=false,bool approachFirst=false)
        {
            // A different footprint, parked body, sweep or map can
            // change the order of the bounded search. Resolve afresh.
            var same=!traffic && probeHalf==0 && link==null ? attempts : null;
            if(same?.Stopped(sx,sy,tx,ty) is { } prior)
            {
                closed=false;
                RepeatedStop();
                return prior;
            }
            var terrain=TerrainTrail(map,sx,sy,tx,ty,clear,route,out closed,probeHalf,link,attempts,traffic);
            if(terrain==RouteResolution.Found || closed || portals==null || !portals.Through) return terrain;
            bool incomplete=terrain==RouteResolution.Incomplete;
            // The remaining crossing may be far outside the search strip
            // between the ends of a broken deck. Split at real turning
            // points in this seat's clearance layer. Both approaches and
            // the entire intervening run need the same directed sweeps.
            int saved=route.Count;
            var forward=portals.Forward;
            var reverse=portals.Reverse;
            Stack<(int X,int Y)>? approach=null;
            for(int i=0;i<forward.Length;i++)
            {
                if(!forward[i].Turns)continue;
                // Nearness orders the two attempts. A bend can put both
                // ends of the order near the same footing, even if only a
                // route through the far one is open.
                int first=RidgeBridgePermit.EndOf(map,forward[i].Span,sx,(int)Math.Round(sy));
                for(int pass=0;pass<2;pass++)
                {
                    ref readonly var leg=ref (pass==first ? ref forward[i] : ref reverse[i]);
                    var (entryX,entryY)=leg.From.Turn;
                    var (exitX,exitY)=leg.To.Turn;
                    if(!traffic && attempts?.FailedApproach(sx,sy,entryX,entryY) is { } failed)
                    {
                        incomplete|=failed==RouteResolution.Incomplete;
                        continue;
                    }
                    if(!clear(entryX,entryY,exitX,exitY)) continue;

                    // The two searches are independent. When known
                    // traffic crowds the start, prove it can reach this
                    // entry before searching the far approach. Preserve
                    // crossing order and assemble the same directed turns.
                    if(approachFirst && link==null && (entryX!=sx || entryY!=sy))
                    {
                        approach??=new Stack<(int X,int Y)>();
                        approach.Clear();
                        approach.Push((entryX,entryY));
                        if(!Leg(sx,sy,entryX,entryY,attempts?.BridgeSearch,approach) ||
                            !Leg(exitX,exitY,tx,ty)) continue;
                        if(exitX!=tx || exitY!=ty) route.Push((exitX,exitY));
                        Prepend(null,route,approach);
                        return RouteResolution.Found;
                    }

                    if(!Leg(exitX,exitY,tx,ty)) continue;
                    if(exitX!=tx || exitY!=ty)route.Push((exitX,exitY));
                    if(entryX!=sx || entryY!=sy)route.Push((entryX,entryY));
                    var entry=TryLeg(sx,sy,entryX,entryY,attempts?.BridgeSearch);
                    if(entry==RouteResolution.Found) return entry;
                    incomplete|=entry==RouteResolution.Incomplete;
                    if(!traffic) attempts?.RefusedApproach(sx,sy,entryX,entryY,entry);
                    while(route.Count>saved)route.Pop();
                }
            }
            var result=incomplete ? RouteResolution.Incomplete : RouteResolution.Unreachable;
            same?.StopHere(sx,sy,tx,ty,result);
            return result;

            RouteResolution TryLeg(double x,double y,int bx,int by,TrailSearch? landing=null,
                Stack<(int X,int Y)>? leg=null) => clear(x,y,bx,by) ? RouteResolution.Found :
                TerrainTrail(map,x,y,bx,by,clear,leg??route,out _,link:link,attempts:landing,traffic:traffic);

            bool Leg(double x,double y,int bx,int by,TrailSearch? landing=null,Stack<(int X,int Y)>? leg=null)
            {
                var status=TryLeg(x,y,bx,by,landing,leg);
                incomplete|=status==RouteResolution.Incomplete;
                return status==RouteResolution.Found;
            }
        }

        private static RouteResolution TerrainTrail(RidgeMap map,double sx,double sy,int tx,int ty,
            Func<double,double,double,double,bool> clear,Stack<(int X,int Y)> route,
            out bool closed,int probeHalf=0,ConvoyLink? link=null,TrailSearch? attempts=null,bool traffic=false)
        {
            var ground=GroundTrail(map,sx,sy,tx,ty,clear,route,out closed,probeHalf,link,attempts,traffic);
            if(ground==RouteResolution.Found || closed) return ground;
            bool incomplete=ground==RouteResolution.Incomplete;
            // A route into a distant valley can hit the search bound even
            // though the survey already provides a continuous switchback.
            // Use those turns as hints only. Recheck all segments against
            // this traveller, its authorized obstacles and the live spans.
            var roads=map.TravelApproaches;
            int saved=route.Count;
            for(int first=0;first<roads.Length;first++)
            {
                int last=first;
                while(last+1<roads.Length && roads[last].X==roads[last+1].TX &&
                    roads[last].Y==roads[last+1].TY) last++;
                var tip=roads[first];
                var near=roads[last];
                // Enter a surveyed chain at the nearer end when the
                // destination favours the other end.
                bool inward=Length(sx-tip.TX,sy-tip.TY)<Length(sx-near.X,sy-near.Y);
                if(first!=last && inward!=(Length(tx-tip.TX,ty-tip.TY)<Length(tx-near.X,ty-near.Y)))
                {
                    int exitX=inward ? near.X : tip.TX,exitY=inward ? near.Y : tip.TY;
                    int entryX=inward ? tip.TX : near.X,entryY=inward ? tip.TY : near.Y;
                    bool supported=true;
                    for(int i=first;i<=last;i++)
                    {
                        var r=roads[i];
                        if(!(inward ? clear(r.TX,r.TY,r.X,r.Y) : clear(r.X,r.Y,r.TX,r.TY)))
                        { supported=false;break; }
                    }
                    if(supported && Leg(exitX,exitY,tx,ty))
                    {
                        if(exitX!=tx || exitY!=ty) route.Push((exitX,exitY));
                        for(int i=0;i<last-first;i++)
                        {
                            var r=roads[inward ? last-i : first+i];
                            route.Push(inward ? (r.TX,r.TY) : (r.X,r.Y));
                        }
                        if(entryX!=sx || entryY!=sy) route.Push((entryX,entryY));
                        if(Leg(sx,sy,entryX,entryY)) return RouteResolution.Found;
                        while(route.Count>saved) route.Pop();
                    }
                }
                first=last;
            }
            return incomplete ? RouteResolution.Incomplete : RouteResolution.Unreachable;

            bool Leg(double x,double y,int bx,int by)
            {
                if(clear(x,y,bx,by)) return true;
                var result=GroundTrail(map,x,y,bx,by,clear,route,out _,link:link);
                incomplete|=result==RouteResolution.Incomplete;
                return result==RouteResolution.Found;
            }
        }

        private const int TrailCells=(1<<RidgeTileRanges.Shift)/RidgeMap.ReliefPitch;
        private const int TrailSide=CornerRows.Limit*TrailCells*TrailCells;
        private const int LocalTrailPitch=RidgeMap.ReliefPitch/8;

        // A small dry shelf may be a long way from its crew. Search from
        // the shelf, using the same possible terrain cells plus the coast's
        // actual water walls. This is a negative proof only. No seat data,
        // crew positions or conclusions survive the current quote.
        internal static bool IsolatedApron(RidgeMap map,int sx,int sy,(int X,int Y) face,int budget=TrailSide) =>
            map.FreePlacement && !RidgeConvoy.Large(Hull.Worker) && budget>0 && budget<=TrailSide &&
            TerrainPocket(map,face.X,face.Y,sx,sy,map.Scale.Wall(Hull.Worker),budget);

        // Loaded service uses the installed turning layer, including the
        // occupied chart's supports and current passage geometry.
        internal static bool IsolatedWorkerApproach(RidgeMap map,(int X,int Y) origin,(int X,int Y) stand,
            bool survey=false)
        {
            if(!map.FreePlacement) return false;
            // The advisory uses the survey walls and fixed clearance.
            // Its component must close without assuming inset field walls.
            if(survey) return !map.Clear(origin.X,origin.Y,stand.X,stand.Y) &&
                map.SurveyApproachesStayInField() &&
                TerrainPocket(map,origin.X,origin.Y,stand.X,stand.Y,Clearance,surveyBoundary:true);
            if(RidgeConvoy.Large(Hull.Worker)) return false;
            var layer=map.ConvoyWalls(Hull.Worker);
            int half=map.Scale.Wall(Hull.Worker);
            return layer.Boxes.Length>CornerRows.Limit && map.LandPortals(layer.Boxes,half,half,layer)!=null &&
                !map.GroundPassage(origin.X,origin.Y,stand.X,stand.Y,half,half,layer.Grade) &&
                TerrainPocket(map,origin.X,origin.Y,stand.X,stand.Y,half);
        }

        // A negative proof for the installed square clearance layer only.
        // Every position in a cell covers its centre, with room for wire
        // rounding. Use closed cells. Even a diagonal through an exact
        // corner touches both side cells at that instant, so a continuous
        // clear sweep must have an edge-connected chain of possible cells.
        // Only a wall containing every possible centre can close a
        // cell. A route hint or an obstacle near the centre cannot.
        // The installed convoy walls keep centres at least half-.5 mm
        // inside the map. Survey routes can also reach the closed field
        // edge, so retain their clipped cells even without an in-field
        // midpoint. A full queue still proves nothing.
        private static bool TerrainPocket(RidgeMap map,double sx,double sy,int tx,int ty,int half,
            int budget=2*TrailSide,bool surveyBoundary=false)
        {
            const int coarse=RidgeMap.ReliefPitch;
            int left=OriginX-map.Margin,right=OriginX+map.Margin;
            if(half<=coarse/2+1 || !(sx>=left && sx<=right &&
               sy>=map.Top && sy<=map.Bottom) || !map.Contains(tx,ty)) return false;
            // Anchor cells to the actual travel bounds, as in CrossSections.
            // The inland relief grid can be shifted by half a cell, leaving
            // false openings between obstacles on the occupied chart.
            // The same two-sided budget as the final survey search.
            // A FIFO needs only coordinates and a hash chain, so even
            // that many cells fit inside the previous scratch allowance.
            var heads=ArrayPool<int>.Shared.Rent(TrailSide);
            var points=ArrayPool<(int X,int Y,int Next)>.Shared.Rent(budget);
            try
            {
                // Exhaustion on a broad plain says nothing about a small
                // basin at the other end. Only a full search may reuse
                // this scratch from there. Keep short apron quotes one-way.
                var first=Sealed(sx,sy,tx,ty,coarse);
                if(first==true || budget<=TrailSide) return first==true;
                if(!first.HasValue && Sealed(tx,ty,sx,sy,coarse)==true) return true;
                // Coarse cells can connect across a gap too narrow for
                // this hull. Failure to disprove a route cannot certify it.
                // Reuse the queue at finer resolution. A full queue
                // still cannot establish separation.
                if(Sealed(sx,sy,tx,ty,coarse/2) ?? Sealed(tx,ty,sx,sy,coarse/2)==true) return true;
                // A narrow gap at a loading lot may still join the coarse
                // cells. Resolve small pockets at the local detour pitch
                // with at most one tile of cells per end, in the same queue.
                const int cells=(1<<RidgeTileRanges.Shift)/LocalTrailPitch+1;
                int local=Math.Min(budget,cells*cells);
                return Sealed(sx,sy,tx,ty,LocalTrailPitch,local)==true ||
                    Sealed(tx,ty,sx,sy,LocalTrailPitch,local)==true;
            }
            finally
            {
                ArrayPool<(int,int,int)>.Shared.Return(points);
                ArrayPool<int>.Shared.Return(heads);
            }

            // Null means this queue filled. Reverse only the undirected
            // necessary condition, never a movement sweep. A moving
            // worker's original position remains exact on either pass.
            bool? Sealed(double ax,double ay,double goalX,double goalY,int pitch,int? cap=null)
            {
                int offset=pitch/2;
                // A legal square sweep covers this central square even
                // at a cell corner, allowing a millimetre for rounding.
                // Oriented sites test a turning disc instead. Erode its
                // radius by the greatest possible distance to the centre.
                int support=half-offset-1;
                int disc=half-(int)Math.Ceiling(Math.Sqrt(2)*offset)-1;
                int limit=cap??budget;
                bool Barrier(int x,int y,int radius) =>
                    (!surveyBoundary || map.Contains(x,y)) && map.BlocksCentre(x,y,support,radius,budget>TrailSide);
                bool CellInField(int x,int y) => surveyBoundary ?
                    x+offset>left && x-offset<right && y+offset>map.Top && y-offset<map.Bottom :
                    map.Contains(x,y);
                int columns=(2*map.Margin/pitch+1)|1;
                // An exact outer endpoint belongs to the last positive-area
                // cell, even when its far face coincides with the field edge.
                int Centre(double p,int lo,int hi)=>lo+pitch*(surveyBoundary && p==hi ?
                    (hi-lo-1)/pitch : (int)Math.Floor((p-lo)/pitch))+offset;
                int Bucket(int x,int y)=>((y-map.Top)/pitch*columns+(x-left)/pitch)%TrailSide;
                int startX=Centre(ax,left,right),startY=Centre(ay,map.Top,map.Bottom);
                if(!CellInField(startX,startY) ||
                    (map.Contains(startX,startY) && map.TerrainBarrier(startX,startY))) return false;
                Array.Clear(heads,0,TrailSide);
                int count=1;
                points[0]=(startX,startY,0);
                heads[Bucket(startX,startY)]=1;
                for(int from=0;from<count;from++)
                {
                    int x=points[from].X,y=points[from].Y;
                    if(Math.Abs(goalX-x)<=offset && Math.Abs(goalY-y)<=offset) return false;
                    if(from!=0 && Barrier(x,y,disc)) continue;
                    for(int j=-1;j<=1;j++)
                    for(int i=-1;i<=1;i++)
                    {
                        if(Math.Abs(i)+Math.Abs(j)!=1) continue;
                        int a=x+i*pitch,b=y+j*pitch;
                        if(!CellInField(a,b)) continue;
                        int bucket=Bucket(a,b),id=heads[bucket]-1;
                        while(id>=0 && (points[id].X!=a || points[id].Y!=b)) id=points[id].Next-1;
                        if(id>=0) continue;
                        // At a shared edge every crossing point is at most
                        // offset from its midpoint, even for a turning disc.
                        if(pitch<coarse && Barrier(x+i*offset,y+j*offset,support)) continue;
                        if(count==limit) return null;
                        points[count]=(a,b,heads[bucket]);
                        heads[bucket]=++count;
                    }
                }
                return true;
            }
        }

        // Only first visits receive indices. Discovery order is stable,
        // and the integer turn heap resolves equal costs by that index.
        // A narrow search normally finds a way around stems and cliffs.
        // A ridge or inlet may require a wider detour. If the first search
        // fills its strip, retry with a tile on each side per relief cell.
        // Bound each side by one tile per corner-cache entry. Never
        // allocate a map per actor or bypass the exact wall-graph retry.
        private static RouteResolution GroundTrail(RidgeMap map,double sx,double sy,int tx,int ty,
            Func<double,double,double,double,bool> clear,Stack<(int X,int Y)> route,
            out bool closed,int probeHalf=0,ConvoyLink? link=null,TrailSearch? attempts=null,bool traffic=false)
        {
            const int interval=1<<RidgeTileRanges.Shift,cells=TrailCells;
            int strips=1+(int)((Math.Abs(tx-sx)+Math.Abs(ty-sy))/interval);
            int limit=Math.Max(CornerRows.Limit,strips*cells*cells);
            // Different sub-cell positions can expose different openings.
            // Seek from both endpoints before treating one exhausted grid
            // as a failure. All sweeps use the actual direction of travel.
            closed=false;
            // A bridge or a surveyed approach splits one order into
            // separate searches. Carry the same chassis and traffic into
            // both legs, but begin each with ordinary turning clearance.
            if(link!=null) link.Runs=link.ReverseFull=false;
            if(Seek(limit,false,out bool front)) return RouteResolution.Found;
            // Prepared marches often finish on the first strip. If that
            // misses, a certified closure makes every other lattice, road
            // and corner retry impossible for this particular traveller.
            if(probeHalf>0 && TerrainPocket(map,sx,sy,tx,ty,probeHalf))
            {
                closed=true;
                return RouteResolution.Unreachable;
            }
            if(Seek(limit,true,out bool back)) return RouteResolution.Found;
            const int side=TrailSide;
            int width=Math.Min(side,limit*(2*cells+1));
            // A worker and its goal can both miss a narrow passage seen
            // on the public survey lattice, even with the same spacing.
            // Recheck its alignment against the actual body and occupancy.
            // The endpoints can have different legal approaches.
            // Exhaustion on one says nothing about the other. Preserve each
            // frontier independently and sweep only in the ordered direction.
            if(Seek(width,false,out bool full,RidgeMap.AccessPitch,link,paired:true,owner:attempts,dynamicTraffic:traffic)) return RouteResolution.Found;
            bool other;
            if(link!=null) other=link.ReverseFull;
            else if(Seek(width,true,out other,RidgeMap.AccessPitch,paired:true,owner:attempts,dynamicTraffic:traffic)) return RouteResolution.Found;
            // On a long detour the full strip can fill before reaching a
            // distant shore. Skip alternate lattice points without increasing
            // storage. Each longer segment still needs the exact same sweep.
            bool coarseFront=false,coarseBack=false;
            if(full && Seek(width,false,out coarseFront,2*RidgeMap.AccessPitch,finalAttempt:true) ||
                other && Seek(width,true,out coarseBack,2*RidgeMap.AccessPitch,finalAttempt:true))
                return RouteResolution.Found;
            bool widenFine=front && back;
            if(width>limit && (front && Seek(width,false,out front,finalAttempt:true) ||
                back && Seek(width,true,out back,finalAttempt:true))) return RouteResolution.Found;
            // A narrow pass can have several separate turning pockets.
            // Only after the normal join fails, search the same lattice
            // with straight approaches between certified turns.
            bool runs=false;
            if(link!=null)
            {
                link.Runs=true;
                if(Seek(width,false,out bool aligned,RidgeMap.AccessPitch,link)) return RouteResolution.Found;
                runs=aligned || link.ReverseFull;
                // Check a second alignment through the survey cell centres.
                if(Seek(width,false,out bool offset,RidgeMap.AccessPitch,link,opposite:true))
                    return RouteResolution.Found;
                runs|=offset || link.ReverseFull;
            }
            // A gap between coarse samples may be the only way out of a
            // valley. When both searches filled their strips, give the
            // denser half-cell search the full survey budget too. Keep a
            // shorter probe when either frontier emptied near its endpoint.
            int fine=widenFine ? width : Math.Min(width,limit*cells);
            if(SeekFineTrail(map,sx,sy,tx,ty,clear,route,fine,link==null && !traffic && widenFine,
                out bool fineFront,out bool fineBack))
                return RouteResolution.Found;
            // Nearby points across an inlet can be several valleys apart
            // on foot. If the survey search filled its strip, use both
            // full sides of the existing budget. Their straight-line
            // distance is not a bound on the extent of a drainage divide.
            // A completed retry on the same lattice supersedes its short
            // attempt. When both ordinary strips filled, retain the forward
            // cells through the reverse retry so their paths can meet.
            bool joined=link!=null && (full || other);
            var opposing=link==null && !traffic && full && other ? new OpposingTrail() : null;
            if(full && Seek(2*side,false,out full,RidgeMap.AccessPitch,finalAttempt:true,owner:attempts,
                dynamicTraffic:traffic,opposing:opposing))
                return RouteResolution.Found;
            if(opposing?.Searched==true) other=opposing.Full;
            else if(other && Seek(2*side,true,out other,RidgeMap.AccessPitch,finalAttempt:true,
                owner:attempts,dynamicTraffic:traffic))
                return RouteResolution.Found;
            return front || back || full || other || coarseFront || coarseBack || fineFront || fineBack || runs || joined
                ? RouteResolution.Incomplete : RouteResolution.Unreachable;

            bool Seek(int budget,bool reverse,out bool filled,int spacing=0,ConvoyLink? convoy=null,
                bool opposite=false,bool finalAttempt=false,bool paired=false,TrailSearch? owner=null,bool dynamicTraffic=false,
                OpposingTrail? opposing=null) =>
                SeekTrail(map,sx,sy,tx,ty,clear,route,budget,reverse,out filled,spacing,convoy,
                    opposite:opposite,finalAttempt:finalAttempt,paired:paired,attempts:owner,traffic:dynamicTraffic,opposing:opposing);
        }

        private struct TrailPoint : IFrontierEntry
        {
            internal double Cost;
            internal int X,Y,Via,Next;
            public int Heap { get; set; }
            public int Position { get; set; }
        }

        private sealed class OpposingTrail
        {
            internal bool Searched,Full;
        }

        private static bool SeekFineTrail(RidgeMap map,double sx,double sy,int tx,int ty,
            Func<double,double,double,double,bool> clear,Stack<(int X,int Y)> route,int limit,bool connect,
            out bool forwardFull,out bool reverseFull)
        {
            const int pitch=RidgeMap.ReliefPitch/2;
            var opposing=connect ? new OpposingTrail() : null;
            reverseFull=false;
            // The two existing fine searches can each hit their bound and
            // still share a turn in a gap the coarser lattice cannot cross.
            // Keep their pooled strips together only for this quote.
            bool found=SeekTrail(map,sx,sy,tx,ty,clear,route,limit,false,out forwardFull,pitch,
                finalAttempt:true,opposing:opposing);
            if(opposing is { Searched:true })
            {
                reverseFull=opposing.Full;
                return found;
            }
            return found || SeekTrail(map,sx,sy,tx,ty,clear,route,limit,true,out reverseFull,pitch,
                finalAttempt:true);
        }

        // A chassis can drive straight across ground on which it cannot
        // turn. Keep the ordinary survey searches alive together, using at
        // most TrailSide points each. Connect two actual turning positions
        // with a directed body sweep, including this order's known traffic.
        private sealed class ConvoyLink
        {
            private readonly RidgeMap map;
            private readonly Hull kind;
            private readonly (int L,int T,int R,int B)[] walls;
            private readonly int first,stride;
            private const int Shift=RidgeTileRanges.Shift;
            internal bool ReverseFull,Runs;

            internal ConvoyLink(RidgeMap map,Hull kind,(int,int,int,int)[] walls,int first)
            {
                this.map=map; this.kind=kind; this.walls=walls; this.first=first;
                stride=1+(map.Margin*2>>Shift);
            }

            private bool Straight(double ax,double ay,double bx,double by) =>
                (first==walls.Length || Clear(walls,ax,ay,bx,by,first:first)) &&
                RidgeConvoy.Clear(map,kind,ax,ay,bx,by);

            // Do not install waypoints that require a turn inside the
            // passage. Extend the axial edge to the first turnable cell
            // within two neighbouring tiles. Certify the entire sweep.
            internal bool Advance(int ax,int ay,ref int x,ref int y,bool reverse,
                Func<double,double,double,double,bool> clear)
            {
                bool Fits(int bx,int by) => reverse ? Straight(bx,by,ax,ay) : Straight(ax,ay,bx,by);
                int dx=x-ax,dy=y-ay;
                if(dx!=0 && dy!=0 || !Fits(x,y)) return false;
                for(int i=2;i<=2*TrailCells;i++)
                {
                    x+=dx;y+=dy;
                    if(!map.Contains(x,y)) return false;
                    if(clear(x,y,x,y)) return Fits(x,y);
                }
                return false;
            }

            // Reuse the completed side's hash table. Check the surrounding
            // tiles in a fixed order and reject collisions by exact distance.
            internal bool Connect(TrailPoint[] points,int[] heads,int used,int limit,
                double sx,double sy,double tx,double ty,Func<double,double,double,double,bool> clear,
                Stack<(int X,int Y)> route,int spacing,bool opposite,out int joined)
            {
                int left=OriginX-map.Margin;
                int Bucket(int i,int j)=>(j*stride+i)%limit;
                Array.Clear(heads,0,limit);
                for(int i=1;i<used;i++)
                {
                    ref var p=ref points[i];
                    int key=Bucket((p.X-left)>>Shift,(p.Y-map.Top)>>Shift);
                    p.Next=heads[key];heads[key]=i;
                }
                int hit=0;
                bool Link(int x,int y)
                {
                    int u=(x-left)>>Shift,v=(y-map.Top)>>Shift;
                    for(int j=Math.Max(0,v-1);j<=v+1;j++)
                    for(int i=Math.Max(0,u-1);i<=u+1;i++)
                    for(int row=heads[Bucket(i,j)];row!=0;row=points[row].Next)
                    {
                        ref var p=ref points[row];
                        if(Math.Abs(p.X-x)>1<<Shift || Math.Abs(p.Y-y)>1<<Shift ||
                            !Straight(p.X,p.Y,x,y)) continue;
                        hit=row;
                        return true;
                    }
                    return false;
                }
                bool found=SeekTrail(map,sx,sy,tx,ty,clear,route,limit,true,out ReverseFull,spacing,this,Link);
                // Let a destination offset meet the original frontier.
                if(!found && Runs && !opposite)
                {
                    found=SeekTrail(map,sx,sy,tx,ty,clear,route,limit,true,out bool offsetFull,
                        spacing,this,Link,opposite:true);
                    ReverseFull|=offsetFull;
                }
                joined=hit;
                return found;
            }
        }

        // Parked units can leave substantially less turning space than a
        // relief sample. Keep both the reach and scratch local to one tile.
        // The full planner still runs when no short bypass is available.
        internal static bool RejoinTrail(RidgeMap map,double sx,double sy,(int X,int Y) stop,
            Func<double,double,double,double,bool> clear,Stack<(int X,int Y)> leg)
        {
            const int pitch=LocalTrailPitch;
            const int tile=1<<RidgeTileRanges.Shift;
            const int cells=tile/pitch;
            bool Local(double x,double y,double tx,double ty) =>
                (tx==stop.X && ty==stop.Y || Math.Abs(tx-sx)<=tile && Math.Abs(ty-sy)<=tile) &&
                clear(x,y,tx,ty);
            return SeekTrail(map,sx,sy,stop.X,stop.Y,Local,leg,cells*cells,false,out _,pitch);
        }

        // A last leg must start on this exact lattice within one tile
        // of the endpoint. Walk incoming edges in their original direction.
        // If the pocket can include a first step or fills this small budget,
        // the ordered search decides. No conclusion survives this call.
        private static bool ClosedTrailEnd(RidgeMap map,int gx,int gy,int pitch,double tx,double ty,
            Func<double,double,double,double,bool> open)
        {
            const int reach=1<<RidgeTileRanges.Shift;
            Span<(int X,int Y)> pocket=stackalloc (int,int)[SmallGraph];
            int count=0;
            int cx=gx+pitch*(int)Math.Round((tx-gx)/pitch);
            int cy=gy+pitch*(int)Math.Round((ty-gy)/pitch);
            int radius=reach/pitch+1;
            for(int j=-radius;j<=radius;j++)
            for(int i=-radius;i<=radius;i++)
            {
                int x=cx+i*pitch,y=cy+j*pitch;
                if(Math.Abs(x-tx)>reach || Math.Abs(y-ty)>reach ||
                    !map.Contains(x,y) || !open(x,y,tx,ty)) continue;
                if(count==pocket.Length) return false;
                pocket[count++]=(x,y);
            }
            for(int k=0;k<count;k++)
            {
                var (x,y)=pocket[k];
                if(Math.Abs(x-gx)<=pitch && Math.Abs(y-gy)<=pitch) return false;
                for(int j=-1;j<=1;j++)
                for(int i=-1;i<=1;i++)
                {
                    int a=x+i*pitch,b=y+j*pitch;
                    if(!map.Contains(a,b) || pocket[..count].IndexOf((a,b))>=0 || !open(a,b,x,y)) continue;
                    if(count==pocket.Length) return false;
                    pocket[count++]=(a,b);
                }
            }
            return true;
        }

        // Only an exhausted survey lattice is closed under its directed
        // steps. We need membership near the endpoints, not the whole map.
        // Store two 64 by 64 bit windows for this phase and direction.
        internal class TrailSearch
        {
            private TrailCut? toward,away;
            internal TrailCut? TraceCut(bool reverse) =>
                reverse ? Volatile.Read(ref away) : Volatile.Read(ref toward);
            internal void SaveCut(bool reverse,TrailCut value)
            {
                if(reverse) Volatile.Write(ref away,value);
                else Volatile.Write(ref toward,value);
            }
        }

        internal sealed class TrailCut
        {
            private const int Pitch=RidgeMap.AccessPitch,Size=sizeof(ulong)*8;
            private const int Reach=1<<RidgeTileRanges.Shift,Steps=Reach/Pitch+1;
            private readonly ulong[] rows=new ulong[2*Size];
            private readonly int gx,gy,ex,ey;
            private readonly double x,y;
            internal readonly int Count;

            internal TrailCut(double sx,double sy,int ax,int ay,double tx,double ty,int count)
            {
                Count=count; x=sx; y=sy; gx=ax; gy=ay;
                ex=gx+Pitch*(int)Math.Round((tx-gx)/Pitch);
                ey=gy+Pitch*(int)Math.Round((ty-gy)/Pitch);
            }

            internal void Mark(int px,int py)
            {
                int i=(px-gx)/Pitch+Size/2,j=(py-gy)/Pitch+Size/2;
                if((uint)i<Size && (uint)j<Size) rows[j]|=1UL<<i;
                i=(px-ex)/Pitch+Size/2; j=(py-ey)/Pitch+Size/2;
                if((uint)i<Size && (uint)j<Size) rows[Size+j]|=1UL<<i;
            }

            internal bool Denies(RidgeMap map,double sx,double sy,int ax,int ay,double tx,double ty,
                Func<double,double,double,double,bool> open,bool paired)
            {
                if((ax-gx)%Pitch!=0 || (ay-gy)%Pitch!=0) return false;
                // A changed first step may visit fewer points, so never
                // infer a paired search's overflow from a different start.
                if(sx!=x || sy!=y)
                {
                    if(paired) return false;
                    int col=(ax-gx)/Pitch+Size/2,row=(ay-gy)/Pitch+Size/2;
                    if(col<1 || col>=Size-1 || row<1 || row>=Size-1) return false;
                    for(int j=-1;j<=1;j++)
                    for(int i=-1;i<=1;i++)
                    {
                        if((rows[row+j]&(1UL<<(col+i)))!=0) continue;
                        int px=ax+i*Pitch,py=ay+j*Pitch;
                        if(map.Contains(px,py) && open(sx,sy,px,py)) return false;
                    }
                }
                int cx=(int)Math.Round((tx-ex)/Pitch),cy=(int)Math.Round((ty-ey)/Pitch);
                if(Math.Abs(cx)+Steps>=Size/2 || Math.Abs(cy)+Steps>=Size/2) return false;
                for(int j=cy-Steps;j<=cy+Steps;j++)
                for(int i=cx-Steps;i<=cx+Steps;i++)
                {
                    if((rows[Size+Size/2+j]&(1UL<<(Size/2+i)))==0) continue;
                    int px=ex+i*Pitch,py=ey+j*Pitch;
                    if(Math.Abs(px-tx)<=Reach && Math.Abs(py-ty)<=Reach && open(px,py,tx,ty)) return false;
                }
                return true;
            }
        }

        static partial void LatticeCut(bool reverse,bool paired,bool reused);
        private static bool SeekTrail(RidgeMap map,double sx,double sy,double tx,double ty,
            Func<double,double,double,double,bool> clear,Stack<(int X,int Y)> route,int limit,bool reverse,out bool full,
            int spacing=0,ConvoyLink? link=null,Func<int,int,bool>? meet=null,bool opposite=false,
            bool finalAttempt=false,bool paired=false,TrailSearch? attempts=null,bool traffic=false,OpposingTrail? opposing=null)
        {
            if(reverse) { (sx,tx)=(tx,sx); (sy,ty)=(ty,sy); }
            bool Open(double ax,double ay,double bx,double by)=>
                reverse ? clear(bx,by,ax,ay) : clear(ax,ay,bx,by);
            const int interval=1<<RidgeTileRanges.Shift;
            int pitch=spacing>0 ? spacing : RidgeMap.ReliefPitch;
            int originX=(int)Math.Round(sx),originY=(int)Math.Round(sy);
            (int X,int Y) Origin(int step,int phase=0)
            {
                // Align to the same survey nodes used by the access flood.
                int half=step/2;
                int west=OriginX-map.Margin+(opposite || (phase&1)!=0 ? half : 0);
                int north=map.Top+(opposite || (phase&2)!=0 ? half : 0);
                return (west+step*(int)Math.Round((sx-west)/step),
                    north+step*(int)Math.Round((sy-north)/step));
            }
            var (gx,gy)=spacing>0 ? Origin(pitch) : (originX,originY);
            full=false;
            // Parked boxes only remove lattice edges. A closed static
            // set still bounds the last retry, with both endpoint sweeps
            // checked against the live boxes. A shorter frontier can
            // change overflow and later searches, so run paired strips.
            if(link!=null || meet!=null || opposing!=null || opposite || spacing!=RidgeMap.AccessPitch ||
                !paired && !finalAttempt || paired && (traffic || limit<CornerRows.Limit+9)) attempts=null;
            if(attempts?.TraceCut(reverse) is { } prior &&
                prior.Denies(map,sx,sy,gx,gy,tx,ty,Open,paired))
            {
                // Overflow enables a coarser retry. Preserve the original
                // terminal test before reporting that the strip filled.
                if(paired && prior.Count>limit)
                {
                    var other=Origin(2*pitch);
                    full=!ClosedTrailEnd(map,gx,gy,pitch,tx,ty,Open) ||
                        !ClosedTrailEnd(map,other.X,other.Y,2*pitch,tx,ty,Open);
                }
                LatticeCut(reverse,paired,true);
                return false;
            }
            bool check=(finalAttempt || paired) && link==null && meet==null;
            bool ClosedTerminal()
            {
                if(!ClosedTrailEnd(map,gx,gy,pitch,tx,ty,Open)) return false;
                if(!paired) return true;
                // A filled paired strip earns the same lattice at full
                // budget and a coarser try. Certify both before dropping it.
                var other=Origin(2*pitch);
                return ClosedTrailEnd(map,other.X,other.Y,2*pitch,tx,ty,Open);
            }

            // Parked traffic can seal the destination before the search
            // starts. Use the exact incoming proof before exploring the
            // strip. On uncertainty, preserve all ordered searches.
            if(check && traffic)
            {
                if(ClosedTerminal()) return false;
                check=false;
            }

            // Keep only visited cells, with one-based chains so clearing
            // heads is sufficient on pool reuse. Compare exact coordinates
            // even at the off-lattice origin. Never enumerate hash order.
            int left=OriginX-map.Margin,columns=(2*map.Margin/pitch+1)|1;
            int Bucket(int x,int y)=>((y-map.Top)/pitch*columns+(x-left)/pitch)%limit;
            var heads=ArrayPool<int>.Shared.Rent(limit);
            var price=ArrayPool<double>.Shared.Rent(limit);
            var points=ArrayPool<TrailPoint>.Shared.Rent(limit);
            try
            {
                Array.Clear(heads,0,limit);
                var open=new Frontier<TrailPoint>(points.AsSpan(0,limit),price.AsSpan(0,limit));
                int count=1;
                points[0]=new TrailPoint { X=originX,Y=originY,Via=-1,Position=-1 };
                heads[Bucket(originX,originY)]=1;
                int from=0,phase=0;
                bool coarseRoot=finalAttempt && spacing==2*RidgeMap.AccessPitch &&
                    link==null && meet==null && !traffic && !opposite;
                // Convoys and joins can leave the lattice or terminate on
                // another point. The first strips also set later budgets.
                while(from>=0)
                {
                    if(check && count>=CornerRows.Limit)
                    {
                        check=false;
                        if(ClosedTerminal()) return false;
                    }
                    ref var current=ref points[from];
                    double ax=from==0 ? sx : current.X,ay=from==0 ? sy : current.Y;
                    if(from!=0 && Math.Abs(tx-ax)<=interval && Math.Abs(ty-ay)<=interval && Open(ax,ay,tx,ty))
                    {
                        Trace(from,tx,ty);
                        return true;
                    }
                    if(from!=0 && meet!=null && meet(current.X,current.Y))
                    {
                        Trace(from,ax,ay);
                        route.Push((current.X,current.Y));
                        return true;
                    }
                    for(int j=-1;j<=1;j++)
                    for(int i=-1;i<=1;i++)
                    {
                        int x=(from==0?gx:current.X)+i*pitch,y=(from==0?gy:current.Y)+j*pitch;
                        if(x==current.X && y==current.Y) continue;
                        if(!map.Contains(x,y)) continue;
                        double cost=current.Cost+Length(x-ax,y-ay);
                        if(!Improves(x,y,cost,out int bucket,out int id)) continue;
                        // Once a legal edge overflowed, further new rows
                        // cannot contribute to a simple lattice frontier.
                        // A convoy run can still reach an admitted turn.
                        if(full && id<0 && (link==null || !link.Runs)) continue;
                        if(!Open(ax,ay,x,y))
                        {
                            if(from==0 || link==null || !link.Runs ||
                                !link.Advance(current.X,current.Y,ref x,ref y,reverse,clear)) continue;
                            cost=current.Cost+Length(x-ax,y-ay);
                            if(!Improves(x,y,cost,out bucket,out id)) continue;
                        }
                        if(id<0)
                        {
                            // Stop admitting rows when scratch is full. The existing frontier
                            // can still reach the terminal or complete a directed join.
                            if(count==limit) { full=true; continue; }
                            id=count++;
                            // id is beyond the active heap. Its Heap field
                            // cannot contain a queued index yet.
                            points[id]=new TrailPoint { X=x,Y=y,Next=heads[bucket] };
                            heads[bucket]=id+1;
                        }
                        points[id].Cost=cost;
                        points[id].Via=from;
                        // Weighted A* prioritises progress through long
                        // catchments. A plain Euclidean priority spends the
                        // whole strip on small starting-area alternatives.
                        // This is a feasible route, never an optimality proof.
                        price[id]=cost+2*Length(tx-x,ty-y);
                        open.Decrease(id);
                    }
                    // A coarse retry can have no legal first edge, even
                    // when the door has a clear exit on the survey grid.
                    // Try its other survey phases only while still at the
                    // root. Search at most one nonempty coarse frontier.
                    if(coarseRoot && from==0 && count==1 && phase<3)
                    {
                        (gx,gy)=Origin(pitch,++phase);
                        continue;
                    }
                    from=open.Take();
                }
                // A rounded origin that occupies a lattice vertex can
                // suppress that vertex. It cannot certify another search.
                if(!full && !traffic && attempts!=null && count>=CornerRows.Limit && (originX!=gx || originY!=gy))
                {
                    var cut=new TrailCut(sx,sy,gx,gy,tx,ty,count);
                    for(int i=1;i<count;i++) cut.Mark(points[i].X,points[i].Y);
                    attempts.SaveCut(reverse,cut);
                    LatticeCut(reverse,paired,false);
                }
                return Join(count);

                bool Improves(int x,int y,double cost,out int bucket,out int id)
                {
                    bucket=Bucket(x,y);
                    id=heads[bucket]-1;
                    while(id>=0 && (points[id].X!=x || points[id].Y!=y))
                        id=points[id].Next-1;
                    return id<0 || points[id].Position>=0 && points[id].Cost>cost;
                }

                // Erase stair steps only after sweeping each shortcut.
                // For a goal-first search, link the turns back into stack order.
                void Trace(int row,double x,double y)
                {
                    int last=0;
                    while(row>0)
                    {
                        int prev=points[row].Via;
                        if((link==null || !link.Runs || x!=points[row].X || y!=points[row].Y) &&
                            !Open(prev==0 ? sx : points[prev].X,prev==0 ? sy : points[prev].Y,x,y))
                        {
                            x=points[row].X;y=points[row].Y;
                            if(reverse) { points[row].Next=last; last=row; }
                            else route.Push((points[row].X,points[row].Y));
                        }
                        row=prev;
                    }
                    for(;last!=0;last=points[last].Next)
                        route.Push((points[last].X,points[last].Y));
                }

                bool Join(int used)
                {
                    if(reverse) return false;
                    int join;
                    if(link!=null)
                    {
                        if(!link.Connect(points,heads,used,limit,sx,sy,tx,ty,
                            clear,route,spacing,opposite,out join)) return false;
                    }
                    else
                    {
                        if(opposing==null) return false;
                        int hit=0;
                        bool Meet(int x,int y)
                        {
                            int row=heads[Bucket(x,y)]-1;
                            while(row>0 && (points[row].X!=x || points[row].Y!=y)) row=points[row].Next-1;
                            if(row<=0) return false;
                            hit=row;
                            return true;
                        }
                        // Both searches use the same survey lattice. An
                        // exact shared turn needs no extra connecting sweep.
                        opposing.Searched=true;
                        if(!SeekTrail(map,sx,sy,tx,ty,clear,route,limit,true,out opposing.Full,
                            spacing,meet:Meet,finalAttempt:true)) return false;
                        join=hit;
                    }
                    if(join!=0)
                    {
                        var p=points[join];
                        if(route.Peek()!=(p.X,p.Y)) route.Push((p.X,p.Y));
                        Trace(join,p.X,p.Y);
                    }
                    return true;
                }
            }
            finally
            {
                ArrayPool<TrailPoint>.Shared.Return(points);
                ArrayPool<double>.Shared.Return(price);
                ArrayPool<int>.Shared.Return(heads);
            }
        }
    }
}
