#nullable enable
using System;
using static Crossing.RidgeLayout;

namespace Crossing
{
    public sealed partial class RidgeMap
    {
        // A public fixed crossing uses the surveyed bank heights in wire
        // millimetres. The wet channel remains underneath the road surface.
        public readonly partial struct TidalSpan
        {
            // Underside of the cross girder below the running surface, mm.
            public const int Thickness=1227;
            public readonly int X,Y,TX,TY,HalfWidth,StartHeight,EndHeight;
            public int Left=>X==TX ? X-HalfWidth : Math.Min(X,TX);
            public int Right=>X==TX ? X+HalfWidth : Math.Max(X,TX);
            public int Top=>Y==TY ? Y-HalfWidth : Math.Min(Y,TY);
            public int Bottom=>Y==TY ? Y+HalfWidth : Math.Max(Y,TY);

            internal TidalSpan(RidgeMap map,int x,int y,int tx,int ty,int width)
            {
                if((x==tx)==(y==ty) || width<=0) throw new ArgumentException("Invalid tidal road span.");
                X=x;Y=y;TX=tx;TY=ty;HalfWidth=width;
                StartHeight=map.InlandGrade(x,y);
                EndHeight=map.InlandGrade(tx,ty);
            }

            // A breach removes the middle of the public deck, never
            // reseating its two remaining ramps on the channel floor.
            internal TidalSpan(TidalSpan whole,int x,int tx)
            {
                if(whole.Y!=whole.TY || x<whole.X || tx>whole.TX || tx<=x)
                    throw new ArgumentException("Invalid surviving section.");
                X=x;TX=tx;Y=TY=whole.Y;HalfWidth=whole.HalfWidth;
                StartHeight=whole.Height(x,Y);EndHeight=whole.Height(tx,TY);
            }
            // One support plane per point, including decks planned by the
            // other bank during this same approach survey.
            internal bool ConflictsWith(TidalSpan other) =>
                other.Overlap(Left,Top,Right,Bottom);

            internal TidalSpan Surveyed(RidgeMap map)=>new TidalSpan(map,X,Y,TX,TY,HalfWidth);

            internal bool ClearDeck(RidgeMap map)=>
                Math.Min(StartHeight,EndHeight)>RidgeCoast.Water+Thickness &&
                map.DryTidalSweep(X,Y,X,Y,HalfWidth,HalfWidth) &&
                map.DryTidalSweep(TX,TY,TX,TY,HalfWidth,HalfWidth) &&
                !map.DryTidalSweep(X,Y,TX,TY,0,0) && map.SpanProfile(this,0);

            // Grade the dry approach and support the traveller on the
            // same plane. Round the final absolute elevation, as the relief
            // wire does, so swapping the endpoints cannot move the tread.
            internal int Plane(int x,int y)
            {
                int run=X==TX ? TY-Y : TX-X;
                long offset=X==TX ? (long)y-Y : (long)x-X;
                if(run<0){run=-run;offset=-offset;}
                long elevation=(long)StartHeight*run+((long)EndHeight-StartHeight)*offset;
                return (int)((elevation+(elevation<0 ? -run/2 : run/2))/run);
            }

            public int Height(int x,int y)=>Plane(Math.Clamp(x,Left,Right),Math.Clamp(y,Top,Bottom));

            // Contains tests overlap, e.g. for a building exclusion.
            // Support requires the complete body inside the actual deck.
            public bool Contains(double x,double y,int hx=0,int hy=0)=>
                x+hx>=Left && x-hx<=Right && y+hy>=Top && y-hy<=Bottom;

            internal bool Supports(double x,double y,int hx,int hy)=>
                x-hx>=Left && x+hx<=Right && y-hy>=Top && y+hy<=Bottom;

            internal bool Clip(double x,double y,double tx,double ty,int hx,int hy,
                ref double enter,ref double leave)=>
                Left+hx<=Right-hx && Top+hy<=Bottom-hy &&
                Battlefield.Clip(x,tx-x,Left+hx+.5,Right-hx-.5,ref enter,ref leave) &&
                Battlefield.Clip(y,ty-y,Top+hy+.5,Bottom-hy-.5,ref enter,ref leave);
        }

        // Directed approach evidence measured on immutable geography.
        // District identifiers are private flood labels during preparation.
        // Public bridge IDs bind only to final millimetre coordinates.
        private readonly struct LandingSite
        {
            internal readonly int District,Area;
            internal readonly bool Turn,Exit;
            internal LandingSite(int id,int area,bool turn,bool exit)=>
                (District,Area,Turn,Exit)=(id,area,turn,exit);
        }
        private readonly struct CrossingSite
        {
            internal readonly TidalSpan Span;
            internal readonly LandingSite West,East;
            internal readonly int Work;
            internal CrossingSite(TidalSpan span,LandingSite west,LandingSite east,int work)=>
                (Span,West,East,Work)=(span,west,east,work);
        }

        // Survey natural narrows at the terrain pitch. A plausible shape,
        // a sound pair of footings and a useful exit are different tests.
        private System.Collections.Generic.List<CrossingSite> SurveyNarrows()
        {
            var sites=new System.Collections.Generic.List<CrossingSite>();
            const int step=ReliefPitch,half=LaneHalfWidth,edge=half+step*2;
            int radius=Scale.Wall(Hull.Thimble);
            int turnRise=TurnGrade(Hull.Thimble);
            int clear=FixedTerrain().Count;
            LandingSite Land(int bank,int x,int y)
            {
                int id=access.District(bank,x,y);
                int area=0;
                if(id!=0)
                    foreach(var r in access.Regions(bank))
                        if(r.Id==id){area=r.Area;break;}
                int end=x+BankSign(bank)*(edge+radius*2);
                bool Safe(int to)=>access.DrySegment(x,y,to,y,radius) &&
                    GroundPassage(x,y,to,y,radius,radius,turnRise);
                bool turn=Safe(x);
                return new LandingSite(id,area,turn,turn && Safe(end));
            }
            for(int y=ShelfTop+edge*2;y<=MainY-DrainageStart-edge*2;y+=step)
            {
                int axis=MainCourse(y);
                if(!TributaryWet(axis,y))continue;
                int mid=OriginX+(axis-OriginX)/step*step;
                int Seat(int sign)
                {
                    // Stop at the first bank. Do not span two separated
                    // channels or a dry island in search of a better exit.
                    bool found=false;
                    for(int r=step;r+edge<LandMargin-Math.Abs(mid-OriginX);r+=step)
                    {
                        int x=mid+sign*r;
                        if(TributaryWet(x,y))
                        {
                            if(found)break;
                            continue;
                        }
                        found=true;
                        if(r<Bank || TidalBank(x,y,edge,edge) || InlandGrade(x,y)<=RidgeCoast.Water+TidalSpan.Thickness ||
                           !DryTidalSweep(x,y,x,y,edge,edge))continue;
                        return x;
                    }
                    return int.MinValue;
                }
                int a=Seat(-1),b=Seat(1);
                if(a==int.MinValue || b==int.MinValue)continue;
                CrossingSite? best=null;
                // Approach slabs may move back along the bank by the
                // width of their dry seat. Never change the waterline.
                for(int left=0;left<=edge;left+=step)
                for(int right=0;right<=edge;right+=step)
                {
                    int w=a-left,e=b+right;
                    if(!DryTidalSweep(a,y,w,y,edge,edge) || !DryTidalSweep(b,y,e,y,edge,edge) ||
                       MeetsWorkyard((w+e)/2,y,(e-w)/2+half,half) ||
                       !access.ClearApproach(w,y,e,y,half,clear,half+RootPlate))continue;
                    var deck=new TidalSpan(this,w,y,e,y,half);
                    int rise=Math.Abs(deck.EndHeight-deck.StartHeight);
                    if(Math.Min(deck.StartHeight,deck.EndHeight)<=RidgeCoast.Water+TidalSpan.Thickness ||
                       (long)rise*step>(long)Math.Min(RoadRise,turnRise)*(e-w) ||
                       !SpanProfile(deck,half))continue;
                    var west=Land(0,w,y);
                    var east=Land(1,e,y);
                    int work=e-w+2*(TidalSeatWork(deck,w,y)+TidalSeatWork(deck,e,y));
                    var site=new CrossingSite(deck,west,east,work);
                    static int Feasible(CrossingSite c)=>
                        (c.West.Area>0 && c.East.Area>0 ? 4 : 0) +
                        (c.West.Turn && c.East.Turn ? 1 : 0) +
                        (c.West.Exit && c.East.Exit ? 2 : 0);
                    if(best==null || Feasible(site)>Feasible(best.Value) ||
                        Feasible(site)==Feasible(best.Value) && work<best.Value.Work)best=site;
                }
                if(best.HasValue) sites.Add(best.Value);
            }
            return sites;
        }

        // Reuse the exhausted switchback survey. A short public span is
        // useful only if both dry approaches can actually reach it. A dry
        // line is never replaced by a bridge to avoid a slope or a grove.
        private bool TryTidalSpan(int bank,int startX,int width,int columns,int rows,int[] parent,
            Func<int,int,double> weight,Func<int,bool> exit,
            System.Collections.Generic.List<TidalSpan> installed,out TidalSpan span)
        {
            span=default;
            const int step=ReliefPitch;
            int side=BankSign(bank),count=checked(columns*rows);
            int X(int i)=>OriginX+side*(startX+i%columns*step);
            int Y(int i)=>ShelfTop+i/columns*step;
            bool Inside(int i)=>i>=0 && i<count && i%columns!=0 &&
                Y(i)>ShelfTop+LaneHalfWidth && Y(i)<Bottom-LaneHalfWidth;
            int lane=Math.Max(width,LaneHalfWidth);
            int timberFrom=FixedTerrain().Count;
            int turn=TurnGrade(Hull.Thimble);
            int grade=Math.Min(RoadRise,2*turn/3);
            if(grade<=0) return false;

            // The survey can follow the outer coastline on foot. The
            // bridge and both dry grade stencils must stay on the inland
            // triangles used to test and support this structure.
            bool Inland(int node)
            {
                if(!Inside(node)) return false;
                int border=lane+2*step;
                return Math.Abs(X(node)-OriginX)<=LandMargin-border &&
                    Y(node)>=ShelfTop+border && Y(node)<=Bottom-border;
            }
            bool Landing(int node)
            {
                int x=X(node),y=Y(node);
                int buffer=lane+2*step;
                return Inland(node) && InlandGrade(x,y)>RidgeCoast.Water+TidalSpan.Thickness &&
                    !MeetsWorkyard(x,y,lane,lane) && Coast.Dry(x,y,buffer,buffer) &&
                    DryTidalSweep(x,y,x,y,buffer,buffer) &&
                    access.DrySegment(x,y,x,y,lane,timberFrom,lane+RootPlate);
            }

            // Convert both the ramp length and the flaring footprint of
            // its two shoulders to equivalent metres of approach road.
            long Earthwork(int change)
            {
                long run=(long)change*step/grade;
                return 2*run+run*run/width;
            }

            // Search across the actual channel only. Never extend an
            // abutment over a second arm, a standing obstacle or the sea.
            var choices=new System.Collections.Generic.List<(long Score,int A,int B)>();
            ReadOnlySpan<int> axes=stackalloc int[4]{-1,1,-columns,columns};
            for(int i=1;i<count;i++)
            {
                if(parent[i]==-2 || !Inside(i) || Math.Abs(X(i)-OriginX)>LandMargin) continue;
                foreach(int dir in axes)
                {
                    int first=i+dir;
                    if(!Inside(first) || parent[first]!=-2) continue;
                    int x=X(i),y=Y(i);
                    if(!TidalBank(x,y,step+width,step+width) ||
                        DryTidalSweep(x,y,X(first),Y(first),width,width)) continue;
                    int a=i;
                    while(Inside(a) && parent[a]!=-2 && !Landing(a)) a-=dir;
                    if(!Inside(a) || parent[a]==-2) continue;
                    int b=first;
                    bool wet=false,shore=false;
                    for(;Inside(b) && parent[b]==-2;b+=dir)
                    {
                        bool water=TributaryWet(X(b),Y(b));
                        if(water)
                        {
                            if(shore) break;
                            wet=true;
                        }
                        else
                        {
                            if(!wet && !TidalBank(X(b),Y(b),width,width)) break;
                            if(wet) shore=true;
                        }
                        if(!shore || water || !Landing(b)) continue;
                        // Move the seats to the next patch of sound rock
                        // if a higher inner bank would pierce the road.
                        for(int i0=0;i0*step<=lane+2*step;i0++)
                        {
                            int left=a-dir*i0;
                            if(!Inside(left) || parent[left]==-2) break;
                            if(i0!=0 && !Landing(left)) continue;
                            for(int i1=0;i1*step<=lane+2*step;i1++)
                            {
                                int right=b+dir*i1;
                                if(!Inside(right) || parent[right]!=-2) break;
                                if(i1!=0 && !Landing(right)) continue;
                                int dx=Math.Abs(X(right)-X(left)),dy=Math.Abs(Y(right)-Y(left));
                                int cx=(X(left)+X(right))/2,cy=(Y(left)+Y(right))/2;
                                int hx=dx/2+lane,hy=dy/2+lane;
                                int rise=Math.Abs(InlandGrade(X(left),Y(left))-InlandGrade(X(right),Y(right)));
                                if(MeetsWorkyard(cx,cy,hx,hy) || !Coast.Dry(cx,cy,hx,hy) ||
                                   !access.ClearApproach(X(left),Y(left),X(right),Y(right),lane,timberFrom,lane+RootPlate) ||
                                   (long)rise*step>(long)Math.Min(RoadRise,turn)*(dx+dy)) continue;
                                var trial=new TidalSpan(this,X(left),Y(left),X(right),Y(right),lane);
                                bool conflict=false;
                                foreach(var other in installed)
                                    if(other.Overlap(trial.Left-ReliefPitch*2,trial.Top-ReliefPitch*2,
                                        trial.Right+ReliefPitch*2,trial.Bottom+ReliefPitch*2))
                                    {conflict=true;break;}
                                if(!conflict && SpanProfile(trial,lane))
                                {
                                    int trim=TimberClear(X(left),Y(left),X(right),Y(right),lane,lane) ? 0 : 2*lane;
                                    // The dry seats will be cut before the road
                                    // is tested. Reject work beyond the rise
                                    // available across either grading apron.
                                    int near=TidalSeatWork(trial,trial.X,trial.Y);
                                    int far=TidalSeatWork(trial,trial.TX,trial.TY);
                                    if((long)Math.Max(near,far)*step>2L*(lane+step)*RoadRise) continue;
                                    long cost=dx+dy+2L*rise*step/grade+trim+Earthwork(near)+Earthwork(far);
                                    choices.Add((cost,left,right));
                                }
                            }
                        }
                        break;
                    }
                }
            }

            choices.Sort();
            if(choices.Count==0) return false;
            // Reachability under the exact same road rules. A small island
            // on the opposite shore is not a legitimate destination.
            var queue=new System.Collections.Generic.Queue<int>();
            // Only the seat is graded to the running plane. A hairpin can
            // approach from the hollow under the girder. Keep the incoming
            // road footprint within the dry seat wherever it meets the deck.
            bool EntersSeat(int a,TidalSpan deck)
            {
                for(int node=parent[a];node>=0;node=parent[node])
                {
                    int x=X(node),y=Y(node);
                    if(!deck.Contains(x,y,width,width)) break;
                    int along=deck.X==deck.TX ? (y-deck.Y)*Math.Sign(deck.TY-deck.Y) :
                        (x-deck.X)*Math.Sign(deck.TX-deck.X);
                    if(along+width>deck.HalfWidth) return false;
                }
                return true;
            }
            foreach(var (_,a,b) in choices)
            {
                if(parent[b]!=-2) continue;
                var trial=new TidalSpan(this,X(a),Y(a),X(b),Y(b),lane);
                if(!EntersSeat(a,trial)) continue;
                parent[b]=-3;
                queue.Enqueue(b);
                while(queue.Count>0)
                {
                    int node=queue.Dequeue();
                    if(exit(node))
                    {
                        span=trial;
                        return true;
                    }
                    for(int r=-1;r<=1;r++)
                    for(int c=-1;c<=1;c++)
                    {
                        int next=node+columns*r+c;
                        if(!Inside(next) || parent[next]!=-2 || double.IsPositiveInfinity(weight(node,next))) continue;
                        parent[next]=-3;
                        queue.Enqueue(next);
                    }
                }
            }
            return false;
        }

        // The road shoulders cost grade in two directions. Price the
        // worst actual cut or fill at each end, including the supporting
        // triangles under both rails. A flat approach beats a shorter
        // crossing which would need to climb a cliff.
        private int TidalSeatWork(TidalSpan deck,int x,int y)
        {
            const int step=ReliefPitch;
            var grid=ReliefSurface;
            int extent=deck.HalfWidth+step,worst=0;
            int row=(y-extent-grid.Top+step-1)/step;
            int col=(x-extent-grid.Left+step-1)/step;
            for(int j=row;grid.Top+j*step<=y+extent;j++)
            for(int i=col;grid.Left+i*step<=x+extent;i++)
            {
                int plane=deck.Plane(grid.Left+i*step,grid.Top+j*step);
                worst=Math.Max(worst,Math.Abs(grid.Height(i,j)-plane));
            }
            return worst;
        }

        // The difference between the road plane and a surveyed triangle
        // is linear. Its extrema lie on a covered vertex or at an edge
        // crossing, including the NW-SE diagonal. Before grading, leave
        // only the two surveyed abutment seats for the road cut.
        private bool SpanProfile(TidalSpan deck,int seat)
        {
            var grid=ReliefSurface;
            const int pitch=ReliefPitch;
            bool Clear(int x,int y)=>grid.Sample(x,y)<=deck.Height(x,y)+1;
            // Integer heights round on each relief vertex and on the
            // deck. Allow the one millimetre wire difference at the join.
            static int First(int from,int origin)
            {
                int phase=(from-origin)%pitch;
                return from+(phase>0 ? pitch-phase : -phase);
            }
            bool vertical=deck.X==deck.TX;
            int left=deck.Left+(vertical ? 0 : seat),right=deck.Right-(vertical ? 0 : seat);
            int top=deck.Top+(vertical ? seat : 0),bottom=deck.Bottom-(vertical ? seat : 0);
            if(left>right || top>bottom) return false;

            for(int y=First(top,grid.Top);y<=bottom;y+=pitch)
            {
                if(!Clear(left,y) || !Clear(right,y)) return false;
                for(int x=First(left,grid.Left);x<=right;x+=pitch)
                    if(!Clear(x,y)) return false;
            }
            for(int x=First(left,grid.Left);x<=right;x+=pitch)
                if(!Clear(x,top) || !Clear(x,bottom)) return false;
            bool End(int x)
            {
                if(!Clear(x,top) || !Clear(x,bottom)) return false;
                for(int y=First(top,grid.Top+x-grid.Left);y<=bottom;y+=pitch)
                    if(!Clear(x,y)) return false;
                return true;
            }
            bool Edge(int y)
            {
                for(int x=First(left,grid.Left+y-grid.Top);x<=right;x+=pitch)
                    if(!Clear(x,y)) return false;
                return true;
            }
            return End(left) && End(right) && Edge(top) && Edge(bottom);
        }

        // An arm's chart box covers both shoulders. Treat it as a broad
        // phase. Only the wet part of the two surveyed triangles blocks a
        // turn or a translation. A parked vehicle, wall or closed deck
        // never gets this exception, even in a custom route layer.
        internal bool DryTidalMargin(int i,(int L,int T,int R,int B) wall,
            double x,double y,double tx,double ty,int hx,int hy,double enter,double leave)
        {
            int row=i-TidalWallStart;
            var water=TidalWalls;
            if((uint)row>=(uint)water.Length) return false;
            var bank=water[row];
            if(wall!=(bank.L-hx,bank.T-hy,bank.R+hx,bank.B+hy)) return false;

            return DryTidalPassage(x,y,tx,ty,hx,hy,enter,leave);
        }

        internal bool DryTidalPassage(double x,double y,double tx,double ty,int hx,int hy,
            double enter=0,double leave=1)
        {
            // Dry shoulders remain passable. Across water, the entire
            // vehicle must fit on the disclosed deck for every wet contact.
            foreach(var deck in TidalSpans)
            {
                double a=enter,b=leave;
                if(!deck.Clip(x,y,tx,ty,hx,hy,ref a,ref b)) continue;
                if((a<=enter || DryTidalSweep(x,y,tx,ty,hx,hy,enter,a)) &&
                   (b>=leave || DryTidalSweep(x,y,tx,ty,hx,hy,b,leave))) return true;
            }
            return DryTidalSweep(x,y,tx,ty,hx,hy,enter,leave);
        }

        // Surveyed approaches query the same waterline before a travel
        // layer exists. The chart only identifies a possible contact.
        internal bool DryTidalSweep(double x,double y,double tx,double ty,
            int hx,int hy,double enter=0,double leave=1)
        {
            const int step=ReliefPitch;
            var grid=ReliefSurface;
            double dx=tx-x,dy=ty-y;
            static int Cell(double at,int origin)=>Math.Max(0,(int)((at-origin)/step));
            int first=Cell(y+Math.Min(dy*enter,dy*leave)-hy-.5,grid.Top);
            double last=Math.Min(grid.Bottom-1,y+Math.Max(dy*enter,dy*leave)+hy+.5);
            for(int j=first;grid.Top+j*step<=last;j++)
            {
                int top=grid.Top+j*step;
                double start=enter,end=leave;
                if(!Battlefield.Clip(y,dy,top-hy,top+step+hy,ref start,ref end)) continue;
                int left=Cell(x+Math.Min(dx*start,dx*end)-hx-.5,grid.Left);
                double right=Math.Min(grid.Right-1,x+Math.Max(dx*start,dx*end)+hx+.5);
                for(int k=left;grid.Left+k*step<=right;k++)
                {
                    int nw=grid.Height(k,j),ne=grid.Height(k+1,j);
                    int sw=grid.Height(k,j+1),se=grid.Height(k+1,j+1);
                    double a=x-grid.Left-k*step,b=y-top;
                    if(WetSweep(nw,ne,se,true,a,b,dx,dy,hx,hy,start,end) ||
                       WetSweep(nw,sw,se,false,a,b,dx,dy,hx,hy,start,end)) return false;
                }
            }
            return true;
        }

        // Clip the triangle at the wire's rounded waterline, leaving at
        // most four vertices. Separate the moving box on both box axes
        // and each wet edge normal, using a single shared time interval.
        private static bool WetSweep(int nw,int mid,int se,bool upper,double x,double y,
            double dx,double dy,int hx,int hy,double enter,double leave)
        {
            const int water=RidgeCoast.Water,pitch=ReliefPitch;
            if(nw>water && mid>water && se>water) return false;
            ReadOnlySpan<(int X,int Y,int Z)> face=stackalloc (int,int,int)[3]
                { (0,0,nw),(upper ? pitch : 0,upper ? 0 : pitch,mid),(pitch,pitch,se) };
            Span<(double X,double Y)> wet=stackalloc (double,double)[4];
            int count=0;
            var prev=face[2];
            foreach(var next in face)
            {
                if((prev.Z<=water)!=(next.Z<=water))
                {
                    double t=(water+.5-prev.Z)/(next.Z-prev.Z);
                    wet[count++]=(prev.X+t*(next.X-prev.X),prev.Y+t*(next.Y-prev.Y));
                }
                if(next.Z<=water) wet[count++]=(next.X,next.Y);
                prev=next;
            }
            var edge=wet[count-1];
            for(int i=-2;i<count;i++)
            {
                double u=i==-2 ? 1 : 0,v=i==-1 ? 1 : 0;
                if(i>=0)
                {
                    u=edge.Y-wet[i].Y;v=wet[i].X-edge.X;edge=wet[i];
                    if(u==0 || v==0) continue;
                    // Clip adds .5 mm in projected coordinates. Preserve
                    // that allowance independently on both world axes.
                    double scale=Math.Abs(u)+Math.Abs(v);
                    u/=scale;v/=scale;
                }
                double low=double.PositiveInfinity,high=double.NegativeInfinity;
                for(int k=0;k<count;k++)
                {
                    double at=u*wet[k].X+v*wet[k].Y;
                    low=Math.Min(low,at);high=Math.Max(high,at);
                }
                double pad=Math.Abs(u)*hx+Math.Abs(v)*hy;
                if(!Battlefield.Clip(u*x+v*y,u*dx+v*dy,low-pad,high+pad,ref enter,ref leave)) return false;
            }
            return true;
        }
    }
}
