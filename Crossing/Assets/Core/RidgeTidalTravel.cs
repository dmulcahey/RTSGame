#nullable enable
using System;
using static Crossing.RidgeLayout;

namespace Crossing
{
    public sealed partial class RidgeMap
    {
        // A straight chassis keeps its local axes through the water test
        // and the steel test. A world-aligned enclosure is only a broad phase.
        private static (double C,double S) WaterAxes(int heading)
        {
            if(heading==0)return (1,0);
            ref readonly var axis=ref RidgeHeading.At(heading);
            return heading%RidgeHeading.QuarterTurn==0 ?
                (axis.SiteCos,axis.SiteSin) : (axis.Cos,axis.Sin);
        }

        private static double WaterRadius(double u,double v,double c,double s,int hx,int hy)=>
            Math.Abs(u*c+v*s)*hx+Math.Abs(v*c-u*s)*hy;

        // Public steel follows surveyed footings in wire millimetres.
        // The same oriented rectangle supports travel and intercepts rays.
        public readonly partial struct TidalSpan
        {
            public const int Thickness=1227;
            public readonly int X,Y,TX,TY,HalfWidth,StartHeight,EndHeight;
            private long Square
            {
                get
                {
                    long dx=(long)TX-X,dy=(long)TY-Y;
                    return checked(dx*dx+dy*dy);
                }
            }
            internal bool HasRoomForBreach=>Square>4L*BrokenLip*BrokenLip;

            // The current passage record orders the endpoints by X and slices
            // surviving sections on the integral X grid. Each section needs
            // positive projected length after its lip is removed.
            internal bool FitsBrokenSections=>HasRoomForBreach && ((long)TX-X)/2>BrokenLip;

            internal double Length=>Math.Sqrt(Square);
            internal double Cos=>(TX-X)/Length;
            internal double Sin=>(TY-Y)/Length;
            private int PadX=>(int)Math.Ceiling(Math.Abs(Sin)*HalfWidth);
            private int PadY=>(int)Math.Ceiling(Math.Abs(Cos)*HalfWidth);
            public int Left=>Math.Min(X,TX)-PadX;
            public int Right=>Math.Max(X,TX)+PadX;
            public int Top=>Math.Min(Y,TY)-PadY;
            public int Bottom=>Math.Max(Y,TY)+PadY;

            internal TidalSpan(RidgeMap map,int x,int y,int tx,int ty,int width)
            {
                if(x==tx && y==ty || width<=0) throw new ArgumentException("Invalid tidal road span.");
                X=x;Y=y;TX=tx;TY=ty;HalfWidth=width;
                StartHeight=map.InlandGrade(x,y);
                EndHeight=map.InlandGrade(tx,ty);
            }

            // A breach keeps the heights of the original steel. Never
            // reseat either ramp on the channel floor.
            internal TidalSpan(TidalSpan whole,int x,int tx)
            {
                if(x<whole.X || tx>whole.TX || tx<=x)
                    throw new ArgumentException("Invalid surviving section.");
                X=x;TX=tx;HalfWidth=whole.HalfWidth;
                int width=whole.TX-whole.X;
                int At(int u,int a,int b)=>Rounded((long)a*(whole.TX-u)+(long)b*(u-whole.X),width);
                Y=At(x,whole.Y,whole.TY);TY=At(tx,whole.Y,whole.TY);
                StartHeight=At(x,whole.StartHeight,whole.EndHeight);
                EndHeight=At(tx,whole.StartHeight,whole.EndHeight);
            }

            private double Dot(double x,double y)=>(x-X)*((double)TX-X)+(y-Y)*((double)TY-Y);
            private double Cross(double x,double y)=>(y-Y)*(TX-X)-(x-X)*(TY-Y);
            internal double Along(double x,double y)=>Dot(x,y)/Length;
            internal double Across(double x,double y)=>Cross(x,y)/Length;

            // Positive separation on any of the four axes excludes contact.
            // A shared point cannot have two different support heights.
            private bool Separated(TidalSpan other)
            {
                double along=Along((other.X+other.TX)*.5,(other.Y+other.TY)*.5);
                double across=Across((other.X+other.TX)*.5,(other.Y+other.TY)*.5);
                double c=Math.Abs(Cos*other.Cos+Sin*other.Sin);
                double s=Math.Abs(Cos*other.Sin-Sin*other.Cos);
                double extent=other.Length*.5*c+other.HalfWidth*s;
                return along < -extent || along>Length+extent ||
                    Math.Abs(across)>HalfWidth+other.Length*.5*s+other.HalfWidth*c;
            }

            internal bool ConflictsWith(TidalSpan other)=>
                other.Overlap(Left,Top,Right,Bottom) && !Separated(other) && !other.Separated(this);

            internal TidalSpan Surveyed(RidgeMap map)=>new TidalSpan(map,X,Y,TX,TY,HalfWidth);

            internal bool ClearDeck(RidgeMap map)=>
                Math.Min(StartHeight,EndHeight)>RidgeCoast.Water+Thickness &&
                map.DryFooting(X,Y,X,Y,HalfWidth) &&
                map.DryFooting(TX,TY,TX,TY,HalfWidth) &&
                !map.DryFooting(X,Y,TX,TY,0) && map.SpanProfile(this,0);

            // Extend the same plane through both shoes. Project along the
            // deck so each cross girder is level, even over an oblique reach.
            public double Elevation(double x,double y)
            {
                if(double.IsNaN(x) || double.IsInfinity(x)) throw new ArgumentOutOfRangeException(nameof(x));
                if(double.IsNaN(y) || double.IsInfinity(y)) throw new ArgumentOutOfRangeException(nameof(y));
                long span=Square;
                if(span<=0) throw new InvalidOperationException("Invalid tidal road span.");
                double rise=(double)EndHeight-StartHeight;
                double height=StartHeight+rise*Dot(x,y)/span;
                if(double.IsNaN(height) || double.IsInfinity(height))
                    throw new OverflowException("Non-finite tidal span elevation.");
                return height;
            }
            private static int Rounded(long value,long divisor)=>
                checked((int)((value+(value<0 ? -divisor/2 : divisor/2))/divisor));
            private int At(int x,int y,bool clamp)
            {
                long span=Square;
                if(span<=0) throw new InvalidOperationException("Invalid tidal road span.");
                long p=checked(((long)x-X)*((long)TX-X)+((long)y-Y)*((long)TY-Y));
                if(clamp)
                {
                    if(p<=0) return StartHeight;
                    if(p>=span) return EndHeight;
                }
                long delta=(long)EndHeight-StartHeight;
                return Rounded(checked((long)StartHeight*span+delta*p),span);
            }
            internal int Plane(int x,int y)=>At(x,y,false);
            public int Height(int x,int y)=>At(x,y,true);

            // Keep projections unnormalised so an exact endpoint stays
            // inside even for diagonal girders of irrational length.
            private double LongPad(int hx,int hy)=>(double)Math.Abs(TX-X)*hx+(double)Math.Abs(TY-Y)*hy;
            public bool Contains(double x,double y,int hx=0,int hy=0)
            {
                if(x+hx<Left || x-hx>Right || y+hy<Top || y-hy>Bottom) return false;
                double u=Dot(x,y),pad=LongPad(hx,hy);
                return u>=-pad && u<=Square+pad && Math.Abs(Cross(x,y))<=HalfWidth*Length+LongPad(hy,hx);
            }

            internal bool Supports(double x,double y,int hx,int hy)
            {
                double u=Dot(x,y),pad=LongPad(hx,hy);
                return u>=pad && u<=Square-pad && Math.Abs(Cross(x,y))<=HalfWidth*Length-LongPad(hy,hx);
            }

            internal bool Clip(double x,double y,double tx,double ty,int hx,int hy,
                ref double enter,ref double leave,int seat=0,int heading=0)
            {
                var (c,s)=WaterAxes(heading);
                double length=Length;
                double pad=WaterRadius(TX-X,TY-Y,c,s,hx,hy)+seat*length;
                double rail=HalfWidth*length-WaterRadius(Y-TY,TX-X,c,s,hx,hy);
                return rail>=0 && pad*2<=Square &&
                    RidgeFlightSweep.Axis(Dot(x,y),Dot(tx,ty),pad,Square-pad,ref enter,ref leave) &&
                    RidgeFlightSweep.Axis(Cross(x,y),Cross(tx,ty),-rail,rail,ref enter,ref leave);
            }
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

        // Enumerate actual inundated runs on the relief lattice. A heading
        // describes the steel, not a side of the map or a player. Each run
        // ends at the first dry land, even on a small island. No structure
        // is required when the draw has no useful pair of approaches.
        private System.Collections.Generic.List<CrossingSite> SurveyNarrows()
        {
            var sites=new System.Collections.Generic.List<CrossingSite>();
            const int step=ReliefPitch,half=LaneHalfWidth,edge=BridgeHalfWidth+2*step;
            int radius=Scale.Wall(Hull.Thimble),turnRise=TurnGrade(Hull.Thimble);
            int clear=FixedTerrain().Count;
            var grid=ReliefSurface;
            var areas=new System.Collections.Generic.Dictionary<int,int>();
            foreach(var region in access.Regions())areas[region.Id]=region.Area;
            if(areas.Count==0)return sites;

            bool Inside(int x,int y)=>x>=OriginX-LandMargin+edge && x<=OriginX+LandMargin-edge &&
                y>=ShelfTop+edge && y<=Bottom-edge;
            bool Wet(int x,int y)=>InlandGrade(x,y)<=RidgeCoast.Water || RiverWet(x,y);
            bool Seat(int x,int y,int dx,int dy,out (int X,int Y) at)
            {
                for(;Inside(x,y) && !Wet(x,y);x+=dx,y+=dy)
                {
                    if(InlandGrade(x,y)<=RidgeCoast.Water+TidalSpan.Thickness ||
                       !DryFooting(x,y,x,y,edge))continue;
                    at=(x,y);
                    return true;
                }
                at=default;
                return false;
            }
            LandingSite Land(int x,int y,int sign,int lean)
            {
                int id=access.District(x,y);
                if(!areas.TryGetValue(id,out int area))return default;
                int reach=edge+2*radius;
                int delta=sign*(int)Math.Ceiling(reach/Math.Sqrt(1+lean*lean));
                int tx=x+delta,ty=y+lean*delta;
                bool Safe(int u,int v,int a,int b)=>access.DrySegment(u,v,a,b,radius) && GroundPassage(u,v,a,b,radius,radius,turnRise);
                bool turn=Safe(x,y,x,y);
                bool exit=turn && Safe(x,y,tx,ty) && Safe(tx,ty,x,y) && access.District(tx,ty)==id;
                return new LandingSite(id,area,turn,exit);
            }

            // Both diagonal traversals let a horizontal channel receive a
            // crossing. Use a canonical increasing X for wire endpoint IDs.
            // Trim neither forest nor relief to create an apparent opening.
            void Reach(int x,int y,int lean)
            {
                int dy=lean*step;
                if(!Inside(x-step,y-dy) || Wet(x-step,y-dy))return;
                int u=x+step,v=y+dy;
                while(Inside(u,v) && Wet(u,v)){u+=step;v+=dy;}
                if(!Seat(x-step,y-dy,-step,-dy,out var a) ||
                   !Seat(u,v,step,dy,out var b))return;
                CrossingSite? best=null;
                // Move either slab back within one dry seating apron if a
                // rise, tree or turn prevents service at the first position.
                for(int left=0;left<=edge;left+=step)
                {
                    int ax=a.X-left,ay=a.Y-lean*left;
                    if(!Inside(ax,ay) || left!=0 && !DryFooting(a.X,a.Y,ax,ay,edge))break;
                    var start=Land(ax,ay,-1,lean);
                    if(!start.Exit)continue;
                    for(int right=0;right<=edge;right+=step)
                    {
                        int bx=b.X+right,by=b.Y+lean*right;
                        if(!Inside(bx,by) || right!=0 && !DryFooting(b.X,b.Y,bx,by,edge))break;
                        var deck=new TidalSpan(this,ax,ay,bx,by,half);
                        if(best.HasValue && deck.Length>=best.Value.Work)break;
                        int rise=Math.Abs(deck.EndHeight-deck.StartHeight);
                        if(Math.Min(deck.StartHeight,deck.EndHeight)<=RidgeCoast.Water+TidalSpan.Thickness ||
                           (long)rise*step>Math.Min(RoadRise,turnRise)*deck.Length ||
                           !access.ClearApproach(ax,ay,bx,by,BridgeHalfWidth,clear,BridgeHalfWidth+RootPlate) ||
                           !SpanProfile(deck,half))continue;
                        var end=Land(bx,by,1,lean);
                        if(!end.Exit || MeetsWorkyard(deck))continue;
                        int work=(int)Math.Ceiling(deck.Length)+2*(TidalSeatWork(deck,ax,ay)+TidalSeatWork(deck,bx,by));
                        if(!best.HasValue || work<best.Value.Work)best=new CrossingSite(deck,start,end,work);
                    }
                }
                if(best.HasValue)sites.Add(best.Value);
            }
            for(int j=1;grid.Top+j*step<=Bottom-edge;j++)
            for(int i=1;grid.Left+i*step<=OriginX+LandMargin-edge;i++)
            {
                int x=grid.Left+i*step,y=grid.Top+j*step;
                if(!Inside(x,y) || grid.Height(i,j)>RidgeCoast.Water && (SurveyedDrainage(y) || !RiverWet(x,y)))continue;
                for(int heading=0;heading<CrossingHeadings;heading++) Reach(x,y,heading-CrossingHeadings/2);
            }
            return sites;
        }

        // A field crew can seat the end of the steel in firm, sloped
        // ground. Only the two supported dry shoes can enter the surface.
        // Everywhere between them the whole tread must clear the survey.
        private bool FieldProfile(TidalSpan deck)
        {
            if(Math.Min(deck.StartHeight,deck.EndHeight)<=RidgeCoast.Water+TidalSpan.Thickness ||
               DryFooting(deck.X,deck.Y,deck.TX,deck.TY,0) || !SpanProfile(deck,deck.HalfWidth))return false;
            int radius=Scale.Wall(Hull.Worker),grade=Math.Min(RoadRise,TurnGrade(Hull.Worker));
            int reach=BridgeHalfWidth+2*radius;
            int dx=(int)Math.Round(deck.Cos*reach),dy=(int)Math.Round(deck.Sin*reach);
            bool Shoe(int x,int y,int sign)
            {
                // The full dry plate carries both rails. Limit the local
                // cut/fill by the same rise available over one shoe apron.
                if(!DryFooting(x,y,x,y,BridgeHalfWidth) ||
                   !GroundPassage(x,y,x,y,BridgeHalfWidth,BridgeHalfWidth,grade) ||
                   (long)TidalSeatWork(deck,x,y)*ReliefPitch>(long)(deck.HalfWidth+ReliefPitch)*grade)
                    return false;
                int tx=x+sign*dx,ty=y+sign*dy;
                return access.DrySegment(x,y,tx,ty,radius) && access.DrySegment(tx,ty,x,y,radius) &&
                    GroundPassage(x,y,tx,ty,radius,radius,grade) && GroundPassage(tx,ty,x,y,radius,radius,grade);
            }
            return Shoe(deck.X,deck.Y,-1) && Shoe(deck.TX,deck.TY,1);
        }

        private bool DryFooting(int x,int y,int tx,int ty,int radius)=>
            !CrossesWake(x,y,tx,ty,radius,radius) && DryTidalSweep(x,y,tx,ty,radius,radius);

        // Reuse the exhausted switchback survey. A short public span is
        // useful only if both dry approaches can actually reach it. A dry
        // line is never replaced by a bridge to avoid a slope or a grove.
        private bool TryTidalSpan(int firstX,int firstY,int width,int columns,int rows,int[] parent,
            Func<int,int,double> weight,Func<int,bool> exit,
            System.Collections.Generic.List<TidalSpan> installed,out TidalSpan span)
        {
            span=default;
            const int step=ReliefPitch;
            int count=checked(columns*rows);
            int X(int i)=>firstX+i%columns*step;
            int Y(int i)=>firstY+i/columns*step;
            int Shift(int i,int d)=>d==-1 && i%columns==0 || d==1 && i%columns==columns-1 ? -1 : i+d;
            bool Inside(int i)=>i>=0 && i<count &&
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
                    DryFooting(x,y,x,y,buffer) &&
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
            for(int i=0;i<count;i++)
            {
                if(parent[i]==-2 || !Inside(i) || Math.Abs(X(i)-OriginX)>LandMargin) continue;
                foreach(int dir in axes)
                {
                    int first=Shift(i,dir);
                    if(!Inside(first) || parent[first]!=-2) continue;
                    int x=X(i),y=Y(i);
                    if(DryFooting(x,y,X(first),Y(first),width)) continue;
                    int a=i;
                    while(Inside(a) && parent[a]!=-2 && !Landing(a)) a=Shift(a,-dir);
                    if(!Inside(a) || parent[a]==-2) continue;
                    int b=first;
                    bool wet=false,shore=false;
                    for(;Inside(b) && parent[b]==-2;b=Shift(b,dir))
                    {
                        bool water=RiverWet(X(b),Y(b));
                        if(water)
                        {
                            if(shore) break;
                            wet=true;
                        }
                        else
                        {
                            if(!wet && DryFooting(X(b),Y(b),X(b),Y(b),width)) break;
                            if(wet) shore=true;
                        }
                        if(!shore || water || !Landing(b)) continue;
                        // Move the seats to the next patch of sound rock
                        // if a higher inner bank would pierce the road.
                        for(int i0=0;i0*step<=lane+2*step;i0++)
                        {
                            int left=a-dir*i0;
                            if(Math.Abs(dir)==1 && left/columns!=a/columns) break;
                            if(!Inside(left) || parent[left]==-2) break;
                            if(i0!=0 && !Landing(left)) continue;
                            for(int i1=0;i1*step<=lane+2*step;i1++)
                            {
                                int right=b+dir*i1;
                                if(Math.Abs(dir)==1 && right/columns!=b/columns) break;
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
                        if(node%columns+c<0 || node%columns+c>=columns)continue;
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

        // The difference of a surveyed triangle and the tread plane is
        // linear. Check every vertex of their intersection: the four steel
        // corners, clipped grid lines (including NW-SE) and enclosed vertices.
        // Before grading omit only the dry abutment seats.
        private bool SpanProfile(TidalSpan deck,int seat)
        {
            var grid=ReliefSurface;
            const int pitch=ReliefPitch;
            int left=deck.Left,right=deck.Right,top=deck.Top,bottom=deck.Bottom;
            if(left<grid.Left || right>grid.Right || top<grid.Top || bottom>grid.Bottom ||
                deck.Length<2*seat) return false;
            bool Clear(double x,double y)=>grid.Sample(x,y)<=Math.Round(deck.Elevation(x,y),
                MidpointRounding.AwayFromZero)+1;
            double c=deck.Cos,s=deck.Sin;
            for(int i=-1;i<=1;i+=2)
            {
                double dx=i*deck.HalfWidth*s,dy=-i*deck.HalfWidth*c;
                if(!Clear(deck.X+seat*c+dx,deck.Y+seat*s+dy) ||
                   !Clear(deck.TX-seat*c+dx,deck.TY-seat*s+dy)) return false;
            }
            bool Line(int x,int y,int tx,int ty)
            {
                double a=0,b=1;
                if(!deck.Clip(x,y,tx,ty,0,0,ref a,ref b,seat)) return true;
                double dx=tx-x,dy=ty-y;
                if(!Clear(x+a*dx,y+a*dy) || !Clear(x+b*dx,y+b*dy)) return false;
                if(ty==y)
                {
                    int first=(int)Math.Ceiling((x+a*dx-grid.Left)/pitch);
                    for(int p=grid.Left+first*pitch;p<=x+b*dx;p+=pitch)
                        if(!Clear(p,y)) return false;
                }
                return true;
            }
            int row=grid.Top+(top-grid.Top+pitch-1)/pitch*pitch;
            int col=grid.Left+(left-grid.Left+pitch-1)/pitch*pitch;
            for(int y=row;y<=bottom;y+=pitch)
                if(!Line(left,y,right,y))return false;
            for(int x=col;x<=right;x+=pitch)
                if(!Line(x,top,x,bottom))return false;
            int diagonal=row+left-col;
            diagonal-=((diagonal-top+right-left)/pitch)*pitch;
            if(diagonal+right-left<top)diagonal+=pitch;
            for(int y=diagonal;y<=bottom;y+=pitch)
                if(!Line(left,y,right,y+right-left))return false;
            return true;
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

        private bool DryTidalPassage(double x,double y,double tx,double ty,int hx,int hy,
            double enter=0,double leave=1,int heading=0)
        {
            // Dry shoulders remain passable. Across water, the entire
            // vehicle must fit on the disclosed deck for every wet contact.
            foreach(var deck in TidalSpans)
            {
                double a=enter,b=leave;
                if(!deck.Clip(x,y,tx,ty,hx,hy,ref a,ref b,heading:heading)) continue;
                if((a<=enter || DryTidalSweep(x,y,tx,ty,hx,hy,enter,a,heading)) &&
                   (b>=leave || DryTidalSweep(x,y,tx,ty,hx,hy,b,leave,heading))) return true;
            }
            return DryTidalSweep(x,y,tx,ty,hx,hy,enter,leave,heading);
        }

        // Surveyed approaches query the same waterline before a travel
        // layer exists. The chart only identifies a possible contact.
        internal bool DryTidalSweep(double x,double y,double tx,double ty,
            int hx,int hy,double enter=0,double leave=1,int heading=0)
        {
            const int step=ReliefPitch;
            var grid=ReliefSurface;
            var (c,s)=WaterAxes(heading);
            double ex=WaterRadius(1,0,c,s,hx,hy),ey=WaterRadius(0,1,c,s,hx,hy);
            double dx=tx-x,dy=ty-y;
            static int Cell(double at,int origin)=>Math.Max(0,(int)((at-origin)/step));
            int first=Cell(y+Math.Min(dy*enter,dy*leave)-ey-.5,grid.Top);
            double last=Math.Min(grid.Bottom-1,y+Math.Max(dy*enter,dy*leave)+ey+.5);
            for(int j=first;grid.Top+j*step<=last;j++)
            {
                int top=grid.Top+j*step;
                double start=enter,end=leave;
                if(!Battlefield.Clip(y,dy,top-ey,top+step+ey,ref start,ref end)) continue;
                int left=Cell(x+Math.Min(dx*start,dx*end)-ex-.5,grid.Left);
                double right=Math.Min(grid.Right-1,x+Math.Max(dx*start,dx*end)+ex+.5);
                for(int k=left;grid.Left+k*step<=right;k++)
                {
                    int nw=grid.Height(k,j),ne=grid.Height(k+1,j);
                    int sw=grid.Height(k,j+1),se=grid.Height(k+1,j+1);
                    double a=x-grid.Left-k*step,b=y-top;
                    if(WetSweep(nw,ne,se,true,a,b,dx,dy,hx,hy,c,s,start,end) ||
                       WetSweep(nw,sw,se,false,a,b,dx,dy,hx,hy,c,s,start,end)) return false;
                }
            }
            return true;
        }

        // Clip the triangle at the wire's rounded waterline, leaving at
        // most four vertices. Separate the moving box on both box axes
        // and each wet edge normal, using a single shared time interval.
        private static bool WetSweep(int nw,int mid,int se,bool upper,double x,double y,
            double dx,double dy,int hx,int hy,double c,double s,double enter,double leave)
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
                double u=i==-2 ? c : -s,v=i==-2 ? s : c;
                if(i>=0)
                {
                    u=edge.Y-wet[i].Y;v=wet[i].X-edge.X;edge=wet[i];
                    if((c==0 || s==0) && (u==0 || v==0)) continue;
                }
                // Clip adds .5 mm in projected coordinates. Preserve
                // that allowance independently on both world axes.
                double scale=Math.Abs(u)+Math.Abs(v);
                if(scale==0)continue;
                u/=scale;v/=scale;
                double low=double.PositiveInfinity,high=double.NegativeInfinity;
                for(int k=0;k<count;k++)
                {
                    double at=u*wet[k].X+v*wet[k].Y;
                    low=Math.Min(low,at);high=Math.Max(high,at);
                }
                double pad=WaterRadius(u,v,c,s,hx,hy);
                if(!Battlefield.Clip(u*x+v*y,u*dx+v*dy,low-pad,high+pad,ref enter,ref leave)) return false;
            }
            return true;
        }
    }
}
