#nullable enable
using System;
using System.Collections.Generic;
using static Crossing.RidgeLayout;

namespace Crossing
{
    // Millimetres in the same frame as movement. Identity is the actor,
    // independent of the position and of any surveyed start or road.
    public readonly struct RidgeSite
    {
        public readonly int Id, Seat, X, Y, HalfX, HalfY, LocalHalfX, LocalHalfY, Heading;
        // Collision-only shapes need no frontage. Surveys with more than
        // the paired seats supply the owner's declared bank for navigation.
        private readonly int bank;
        public int Bank => (uint)bank<RidgeMap.Banks ? bank :
            throw new InvalidOperationException("A site frontage requires its owner's bank.");
        private readonly RidgeScaleSnapshot? scale;
        public RidgeScaleSnapshot Scale => scale ?? RidgeScale.Default;
        private readonly double cosine, sine;
        public readonly Hull Kind;
        public const int Access=1300, Faces=4*3, ExitCount=Faces;
        internal const int StandPitch=1800;
        // The bearing plate can step down this far across the footprint.
        public const int MaxRelief=600;
        // Physical retaining skirt, in mm. Its certified cut and fill are
        // independent of the elevation, spacing or position of any terrace.
        public const int MaxRetainingDepth=1500;
        private const int RetainingRunPerRise=10;

        public RidgeSite(Contact c,int? bank=null)
            : this(c.Id,c.Seat,c.Kind,c.X,c.Y,c.Heading,c.Scale,bank) { }
        public RidgeSite(int id,int seat,Hull kind,int x,int y,int heading=0,
            RidgeScaleSnapshot? scale=null,int? bank=null)
        {
            var size=(scale??RidgeScale.Default).Site(kind);
            this=new RidgeSite(id,seat,kind,x,y,size.HalfX,size.HalfY,heading,scale,bank);
        }
        public RidgeSite(int id,int seat,Hull kind,int x,int y,int halfX,int halfY,int heading=0,
            RidgeScaleSnapshot? scale=null,int? bank=null)
        {
            if(bank.HasValue && (uint)bank.Value>=RidgeMap.Banks) throw new ArgumentOutOfRangeException(nameof(bank));
            this.bank=bank ?? ((uint)seat<RidgeCapacity.PairedSeats ? seat : -1);
            this.scale=scale;
            Id=id; Seat=seat; Kind=kind; X=x; Y=y; Heading=heading;
            LocalHalfX=halfX; LocalHalfY=halfY;
            // Ordinary combat points and unrotated pads have an exact
            // identity basis. Keep it distinct from a default (unset) site.
            if(heading==0)
            {
                cosine=1; sine=0;
                HalfX=halfX; HalfY=halfY;
                return;
            }
            ref readonly var axis=ref RidgeHeading.At(heading);
            cosine=axis.SiteCos;
            sine=axis.SiteSin;
            HalfX=(int)Math.Ceiling(Math.Abs(cosine)*halfX+Math.Abs(sine)*halfY);
            HalfY=(int)Math.Ceiling(Math.Abs(sine)*halfX+Math.Abs(cosine)*halfY);
        }

        // Identity alone misses a relocated site. Its enclosing box alone
        // misses a rotated site or a change to one local axis. The zeroed
        // default struct has no rotation basis, unlike a zero-degree site.
        // Cosmetic fits share surveyed foundations. A detached snapshot
        // must still agree on physical dimensions and actual storage caps.
        public bool SameOccupancy(in RidgeSite other) =>
            Id==other.Id && Seat==other.Seat && bank==other.bank && Kind==other.Kind && X==other.X && Y==other.Y &&
            LocalHalfX==other.LocalHalfX && LocalHalfY==other.LocalHalfY && HalfX==other.HalfX && HalfY==other.HalfY &&
            cosine==other.cosine && sine==other.sine &&
            Heading==other.Heading && (Scale==other.Scale ||
                Scale.Profile.Mobile==other.Scale.Profile.Mobile && Scale.Profile.Sites==other.Scale.Profile.Sites &&
                Scale.PhysicalRevision==other.Scale.PhysicalRevision);

        public (int X,int Y) ToWorld(int x,int y) => ToWorld((double)x,y);
        private static (int X,int Y) Rotate(int ox,int oy,double x,double y,double c,double s) =>
            (ox+(int)Math.Round(c*x-s*y),oy+(int)Math.Round(s*x+c*y));
        private static (double X,double Y) Unrotate(double dx,double dy,double c,double s) =>
            (c*dx+s*dy,c*dy-s*dx);
        private (int X,int Y) ToWorld(double x,double y) => Rotate(X,Y,x,y,cosine,sine);
        public (double X,double Y) ToLocal(double x,double y) => Unrotate(x-X,y-Y,cosine,sine);

        // Integer positions are rounded after the rotation. Project the half
        // millimetre quantization on each local axis for point and ray tests.
        internal double Rounding => (Math.Abs(cosine)+Math.Abs(sine))*.5;
        public bool Contains(int x,int y)
        {
            if (Math.Abs((long)x-X)>HalfX || Math.Abs((long)y-Y)>HalfY) return false;
            if (Heading%900==0) return true;
            var p=ToLocal(x,y);
            return Math.Abs(p.X)<=LocalHalfX+Rounding && Math.Abs(p.Y)<=LocalHalfY+Rounding;
        }

        // A firing worker needs only the already-rounded basis and local
        // half extents. The origin comes from the spatial index.
        internal readonly struct Projection
        {
            private readonly int w,h;
            private readonly double c,s;
            internal Projection(in RidgeSite site)
            { w=site.LocalHalfX; h=site.LocalHalfY; c=site.cosine; s=site.sine; }
            internal (double X,double Y) Unproject(int ox,int oy,int x,int y) =>
                Unrotate((double)x-ox,(double)y-oy,c,s);
            internal (int X,int Y) Project(int ox,int oy,double x,double y) => Rotate(ox,oy,x,y,c,s);
            internal (int X,int Y) Nearest(int ox,int oy,int x,int y)
            {
                var p=Unproject(ox,oy,x,y);
                return Project(ox,oy,Math.Clamp(p.X,-w,w),Math.Clamp(p.Y,-h,h));
            }
        }

        public (int X,int Y) Nearest(int x,int y) => new Projection(this).Nearest(X,Y,x,y);

        private double GapSquared(double x,double y)
        {
            var p=ToLocal(x,y);
            double dx=Math.Max(0,Math.Abs(p.X)-LocalHalfX);
            double dy=Math.Max(0,Math.Abs(p.Y)-LocalHalfY);
            return dx*dx+dy*dy;
        }
        public double Distance(double x,double y) => Math.Sqrt(GapSquared(x,y));
        public bool Blocks(int x,int y) => Blocks(x,y,Clearance);
        public bool Blocks(int x,int y,int clearance)
        {
            if (clearance<0) throw new ArgumentOutOfRangeException(nameof(clearance));
            if (Math.Abs((long)x-X)>(long)HalfX+clearance || Math.Abs((long)y-Y)>(long)HalfY+clearance)
                return false;
            if (clearance==0) return Contains(x,y);
            return GapSquared(x,y)<=(clearance+.5)*(clearance+.5);
        }

        // Bodies may meet on an edge. Keep the tolerance below the coordinate
        // resolution. The trigonometric coefficients are rounded to 10 places.
        private const double Epsilon=.00001;
        internal bool CoversVertex(double x,double y)
        {
            var p=ToLocal(x,y);
            return Math.Abs(p.X)<=LocalHalfX+Epsilon && Math.Abs(p.Y)<=LocalHalfY+Epsilon;
        }

        public bool Overlaps(RidgeSite other)
        {
            if (Math.Abs((long)other.X-X)>=(long)HalfX+other.HalfX ||
                Math.Abs((long)other.Y-Y)>=(long)HalfY+other.HalfY) return false;
            if (Heading%900==0 && other.Heading%900==0) return true;
            double c=Math.Abs(cosine*other.cosine+sine*other.sine);
            double s=Math.Abs(sine*other.cosine-cosine*other.sine);
            return IntersectsAxes(other,c,s) && other.IntersectsAxes(this,c,s);
        }
        private bool IntersectsAxes(in RidgeSite other,double c,double s)
        {
            var p=ToLocal(other.X,other.Y);
            return Math.Abs(p.X)+Epsilon<LocalHalfX+c*other.LocalHalfX+s*other.LocalHalfY &&
                   Math.Abs(p.Y)+Epsilon<LocalHalfY+s*other.LocalHalfX+c*other.LocalHalfY;
        }

        // Preserve half-millimetre centres of odd-width public terrain boxes.
        public bool OverlapsBox(int left,int top,int right,int bottom)
        {
            if ((long)X+HalfX<=left || (long)X-HalfX>=right ||
                (long)Y+HalfY<=top || (long)Y-HalfY>=bottom) return false;
            if (Heading%900==0) return true;
            double hx=((double)right-left)*.5, hy=((double)bottom-top)*.5;
            var p=ToLocal(left+hx,top+hy);
            return Math.Abs(p.X)+Epsilon<LocalHalfX+Math.Abs(cosine)*hx+Math.Abs(sine)*hy &&
                   Math.Abs(p.Y)+Epsilon<LocalHalfY+Math.Abs(sine)*hx+Math.Abs(cosine)*hy;
        }

        private bool SightEndpoint((double X,double Y) p,(double X,double Y) other)
        {
            if (p.X==0 && p.Y==0) return true;
            double margin=Rounding;
            if (Math.Abs(p.X)>LocalHalfX+margin || Math.Abs(p.Y)>LocalHalfY+margin) return false;
            if (Kind==Hull.Dock) return true;
            int radius=RidgeBody.RoundRadius(Kind,LocalHalfX,LocalHalfY);
            if(radius>0)
            {
                // The round combat surface sits inside its square foundation.
                // Each world coordinate was rounded by at most half a mm.
                // Exempt only rays leaving that surface in the outward half-plane.
                double distance=Math.Sqrt(p.X*p.X+p.Y*p.Y);
                return Math.Abs(distance-radius)<=Math.Sqrt(.5)+Epsilon &&
                    p.X*(other.X-p.X)+p.Y*(other.Y-p.Y)>0;
            }
            // A ray to a visible face stops at its skin. A ray to the other
            // side of the same building must still cross solid material.
            return p.X>=LocalHalfX-margin && other.X>LocalHalfX ||
                   p.X<=-LocalHalfX+margin && other.X< -LocalHalfX ||
                   p.Y>=LocalHalfY-margin && other.Y>LocalHalfY ||
                   p.Y<=-LocalHalfY+margin && other.Y< -LocalHalfY;
        }

        // The pathfinder clips a moving centre against the sum of its
        // movement envelope and the physical site. In both cases the line
        // parameter is shared across all separating axes.
        internal bool IntersectsPath(double x,double y,double tx,double ty,int hx,int hy,bool sight)
        {
            var a=ToLocal(x,y);
            var b=ToLocal(tx,ty);
            if (sight && (SightEndpoint(a,b) || SightEndpoint(b,a))) return false;
            double dx=b.X-a.X,dy=b.Y-a.Y;
            double enter=0,leave=1;
            if (hx!=hy)
            {
                // An aligned vehicle has two world axes. A rotated site
                // contributes two more. Their joint boundary is an octagon.
                double c=Math.Abs(cosine),s=Math.Abs(sine);
                double wx=c*LocalHalfX+s*LocalHalfY+hx,wy=s*LocalHalfX+c*LocalHalfY+hy;
                double lx=LocalHalfX+c*hx+s*hy,ly=LocalHalfY+s*hx+c*hy;
                return Battlefield.Clip(x-X,tx-x,-wx,wx,ref enter,ref leave) &&
                       Battlefield.Clip(y-Y,ty-y,-wy,wy,ref enter,ref leave) &&
                       Battlefield.Clip(a.X,dx,-lx,lx,ref enter,ref leave) &&
                       Battlefield.Clip(a.Y,dy,-ly,ly,ref enter,ref leave);
            }

            // A turning unit sweeps a disc. Keep its true round corners,
            // including for a zero-length segment (an occupancy query).
            int w=LocalHalfX,h=LocalHalfY;
            if (!Battlefield.Clip(a.X,dx,-w-hx,w+hx,ref enter,ref leave) ||
                !Battlefield.Clip(a.Y,dy,-h-hy,h+hy,ref enter,ref leave)) return false;
            if (hx==0) return true;
            double at=enter,start=enter,end=leave;
            if (Battlefield.Clip(a.X,dx,-w,w,ref start,ref end) ||
                Battlefield.Clip(a.Y,dy,-h,h,ref enter,ref leave)) return true;
            double length=dx*dx+dy*dy;
            // Outside both centre strips, the clipped interval lies in one
            // corner quadrant. Project its corner onto the segment.
            double ox=a.X-(a.X+dx*at<0 ? -w : w);
            double oy=a.Y-(a.Y+dy*at<0 ? -h : h);
            double t=length==0 ? 0 : Math.Clamp(-(ox*dx+oy*dy)/length,0,1);
            ox+=t*dx; oy+=t*dy;
            return ox*ox+oy*oy<=(hx+.5)*(hx+.5);
        }

        // Visit a quadrant's square corner first for a symmetric hull.
        // Its tangent pair is needed only when the square is obstructed.
        internal (int X,int Y) RouteCorner(int hx,int hy,int sx,int sy)
        {
            if(hx==hy) return ToWorld(sx*(LocalHalfX+hx+Battlefield.CornerPad),sy*(LocalHalfY+hy+Battlefield.CornerPad));
            return (X+sx*(HalfX+hx+Battlefield.CornerPad),Y+sy*(HalfY+hy+Battlefield.CornerPad));
        }

        internal ((int X,int Y) A,(int X,int Y) B) RouteTangents(int hx,int hy,int sx,int sy)
        {
            if(hx==hy)
            {
                int turn=(int)Math.Ceiling(hx*(Math.Sqrt(2)-1))+Battlefield.CornerPad;
                return (ToWorld(sx*(LocalHalfX+hx+Battlefield.CornerPad),sy*(LocalHalfY+turn)),
                    ToWorld(sx*(LocalHalfX+turn),sy*(LocalHalfY+hy+Battlefield.CornerPad)));
            }
            // Each outward normal selects a support corner of the vehicle.
            var p=ToWorld(sx*LocalHalfX,sy*LocalHalfY);
            return ((p.X+sx*Math.Sign(cosine)*(hx+Battlefield.CornerPad),p.Y+sx*Math.Sign(sine)*(hy+Battlefield.CornerPad)),
                (p.X-sy*Math.Sign(sine)*(hx+Battlefield.CornerPad),p.Y+sy*Math.Sign(cosine)*(hy+Battlefield.CornerPad)));
        }

        // An affine triangle reaches its extrema on a clipped polygon's
        // vertices. Visit the enclosed survey vertices, then all crossings
        // of the actual plate edges with the three families of mesh edges.
        public (int Low,int High) Grade(RidgeMap map)
        {
            var site=this;
            var grid=map.ReliefSurface;
            const int pitch=RidgeMap.ReliefGrid.Pitch;
            int left=OriginX-map.LandMargin,right=OriginX+map.LandMargin,north=map.ShelfTop;
            bool fringe=X-HalfX<left || X+HalfX>right || Y-HalfY<north;
            var coast=fringe ? map.Coast : null;
            int low=map.Grade(X,Y),high=low;
            void Include(int z) { low=Math.Min(low,z); high=Math.Max(high,z); }

            // A plate can enclose an extremum without crossing it.
            coast?.IncludeDryVertices(site,ref low,ref high);

            // A ghost vertex can lie a metre beyond the playable seam.
            // Never move its height onto the plate. Intersect the clipped
            // boundary with both the axial and diagonal lattice edges.
            int x0=Math.Max(left,X-HalfX),x1=Math.Min(right,X+HalfX);
            int y0=Math.Max(north,Y-HalfY),y1=Math.Min(map.Bottom,Y+HalfY);
            int First(int a,int origin,int step)=>origin+(a-origin+step-1)/step*step;
            if(x0<=x1 && y0<=y1)
            {
                for(int y=First(y0,grid.Top,pitch);y<=y1;y+=pitch)
                for(int x=First(x0,grid.Left,pitch);x<=x1;x+=pitch)
                    if(CoversVertex(x,y)) Include(grid.Height((x-grid.Left)/pitch,(y-grid.Top)/pitch));

                void Boundary(bool vertical,int fixedAxis,int from,int to,int origin)
                {
                    const int step=pitch/2;
                    for(int i=First(from,origin,step);i<=to;i+=step)
                    {
                        int x=vertical ? fixedAxis : i,y=vertical ? i : fixedAxis;
                        if(site.CoversVertex(x,y)) Include(grid.Sample(x,y));
                    }
                }
                if(x0==left) Boundary(true,left,y0,y1,grid.Top);
                if(x1==right) Boundary(true,right,y0,y1,grid.Top);
                if(y0==north) Boundary(false,north,x0,x1,grid.Left);
                if(y1==map.Bottom) Boundary(false,map.Bottom,x0,x1,grid.Left);
            }

            (double X,double Y) Corner(int x,int y) =>
                (site.X+site.cosine*x-site.sine*y,site.Y+site.sine*x+site.cosine*y);
            void Edge((double X,double Y) a,(double X,double Y) b)
            {
                double dx=b.X-a.X,dy=b.Y-a.Y;
                void Sample(double t)
                {
                    double x=a.X+dx*t,y=a.Y+dy*t;
                    if(x>=left-Epsilon && x<=right+Epsilon && y>=north-Epsilon)
                        Include(grid.Sample(x,y));
                }
                void Cross(double start,double end,int origin)
                {
                    if(start==end) return;
                    int first=(int)Math.Ceiling((Math.Min(start,end)-origin)/pitch);
                    int last=(int)Math.Floor((Math.Max(start,end)-origin)/pitch);
                    for(int i=first;i<=last;i++) Sample((origin+i*pitch-start)/(end-start));
                }
                Sample(0);
                Cross(a.X,b.X,grid.Left);
                Cross(a.Y,b.Y,grid.Top);
                Cross(a.X-a.Y,b.X-b.Y,grid.Left-grid.Top);
                if(coast is not RidgeCoast sea) return;

                // The crest can lie between grid lines, including on the
                // seam itself where the dry coast first begins to descend.
                if(dx!=0)
                {
                    double west=(left-a.X)/dx,east=(right-a.X)/dx;
                    if(west>=0 && west<=1) Sample(west);
                    if(east>=0 && east<=1) Sample(east);
                }
                if(dy!=0)
                {
                    double top=(north-a.Y)/dy;
                    if(top>=0 && top<=1) Sample(top);
                }

                // Shore edges can reach extrema between equal corners.
                // Refine to individual wire samples where the surveyed
                // bounds can still increase the range.
                (int X,int Y) Point(double t) =>
                    ((int)Math.Round(a.X+dx*t),(int)Math.Round(a.Y+dy*t));
                void Slope(double t0,double t1,(int X,int Y) p,(int X,int Y) q)
                {
                    int l=Math.Min(p.X,q.X),r=Math.Max(p.X,q.X);
                    int u=Math.Min(p.Y,q.Y),v=Math.Max(p.Y,q.Y);
                    if(l>=left && r<=right && u>=north) return;
                    bool side=r<=left || l>=right;
                    bool top=v<=north && l>=left && r<=right;
                    if(side || top)
                    {
                        var range=sea.DryBounds(l,u,r,v);
                        if(range.Low>=low && range.High<=high) return;
                    }
                    if(r-l<=1 && v-u<=1)
                    {
                        // Two coordinate roundings need not happen together.
                        if(l<r && u<v)
                        {
                            double tx=(l+.5-a.X)/dx,ty=(u+.5-a.Y)/dy;
                            var m=Point((tx+ty)*.5);
                            Include(sea.DryGrade(m.X,m.Y));
                        }
                        return;
                    }
                    double t=(t0+t1)*.5;
                    var mid=Point(t);
                    if(mid.X<=left || mid.X>=right || mid.Y<=north)
                        Include(sea.DryGrade(mid.X,mid.Y));
                    Slope(t0,t,p,mid);
                    Slope(t,t1,mid,q);
                }
                var start=Point(0);
                if(start.X<=left || start.X>=right || start.Y<=north)
                {
                    // A legal oriented plate can meet a diagonal lip less
                    // than half a millimetre from a wet integer point. Keep
                    // actual wet previews and the dock's submerged apron.
                    int z=map.Grade(start.X,start.Y);
                    if(z==RidgeCoast.Water && site.Kind!=Hull.Dock && !sea.OverlapsWater(site))
                        z=sea.DryGrade(start.X,start.Y);
                    Include(z);
                }
                Slope(0,1,start,Point(1));
            }
            var nw=Corner(-LocalHalfX,-LocalHalfY); var ne=Corner(LocalHalfX,-LocalHalfY);
            var sw=Corner(-LocalHalfX,LocalHalfY); var se=Corner(LocalHalfX,LocalHalfY);
            Edge(nw,ne); Edge(ne,se); Edge(se,sw); Edge(sw,nw);
            return (low,high);
        }

        // Level the plate at the natural centre without changing a neighbour's
        // terrain. A dry bearing must clear the tide at every point. The
        // dock has its own dry sill and submerged apron checks.
        public (int Low,int High,int Floor,int Cut,int Fill,bool Supported) Foundation(RidgeMap map)
        {
            var grade=Grade(map);
            int floor=map.Grade(X,Y),cut=Math.Max(0,grade.High-floor),fill=Math.Max(0,floor-grade.Low);
            bool supported=grade.High-grade.Low<=MaxRelief;
            if (!supported)
            {
                double reach=Math.Sqrt((double)LocalHalfX*LocalHalfX+(double)LocalHalfY*LocalHalfY);
                int capacity=Math.Min(MaxRetainingDepth,(int)Math.Ceiling(reach/RetainingRunPerRise));
                supported=cut<=capacity && fill<=capacity;
            }
            if(Kind!=Hull.Dock && grade.Low<=RidgeCoast.Water) supported=false;
            return (grade.Low,grade.High,floor,cut,fill,supported);
        }

        // Four centre stands, then two further stands on each face. Keep
        // every one within repair distance, even on a narrow watch post.
        internal int Forward => Bank==0 ? 1 : -1;
        private (int X,int Y) Stand(int index,bool build,int clearance)
        {
            if ((uint)index>=Faces) throw new ArgumentOutOfRangeException(nameof(index));
            int side=index%4;
            int shift=index<4 ? 0 : index<8 ? 1 : -1;
            int direction=(side&1)==0 ? 1 : -1;
            if ((side<2)!=build)
                return ToWorld(Forward*direction*(LocalHalfX+clearance),shift*Math.Min(StandPitch,LocalHalfY));
            int south=build && Kind==Hull.Depot ? 1 : -1;
            return ToWorld(shift*Math.Min(StandPitch,LocalHalfX),south*direction*(LocalHalfY+clearance));
        }
        internal int ServiceOffset => Scale.Service(Hull.Worker);
        public (int X,int Y) Approach(int index) => Stand(index,true,ServiceOffset);
        public (int X,int Y) Exit(int index) => Stand(index,false,ServiceOffset);
        public (int X,int Y) ExitAt(int index,int clearance) => Stand(index,false,clearance);
        public (int X,int Y) Delivery(int slot,bool north) =>
            ToWorld(RidgeMap.Lane(Bank,slot,north),(north ? -1 : 1)*(LocalHalfY+ServiceOffset));

        // Keep the original choices first. A partially obstructed frontage
        // can also have a usable interval between or beyond those samples.
        public IEnumerable<(int X,int Y)> WorkFrontage(RidgeMap map)
        {
            for (int i=0;i<Faces;i++)
            {
                var p=Approach(i);
                if (RidgeConvoy.Fits(map,Hull.Worker,p.X,p.Y) && map.Visible(p.X,p.Y,X,Y)) yield return p;
            }
            foreach (var p in map.ExposedFrontage(this))
            {
                if (!RidgeConvoy.Fits(map,Hull.Worker,p.X,p.Y)) continue;
                var contact=Nearest(p.X,p.Y);
                if (map.Visible(p.X,p.Y,contact.X,contact.Y)) yield return p;
            }
        }

        // Local reserve in ranks around all sides. The caller chooses an
        // unclaimed, reachable point on the actual known terrain.
        public (int X,int Y) Muster(int index)
        {
            if ((uint)index>=BerthCount) throw new ArgumentOutOfRangeException(nameof(index));
            const int pitch=2300;
            int rank=index/(4*SlotCount), slot=index/4%SlotCount;
            int shift=((slot+1)/2)*(slot%2==0 ? -pitch : pitch);
            int distance=ServiceOffset+2*pitch+rank*pitch;
            int direction=index%2==0 ? 1 : -1;
            return index%4<2 ? ToWorld(Forward*direction*(LocalHalfX+distance),shift)
                : ToWorld(Forward*shift,direction*(LocalHalfY+distance));
        }
    }

    public sealed partial class RidgeMap
    {
        public bool FreePlacement { get; }
        // A map owns each populated array. Reports expose value reads only.
        // Array.AsReadOnly over an array can still publish its SyncRoot.
        public readonly struct Rows<T> : IReadOnlyList<T>
        {
            private readonly T[]? items;
            internal Rows(T[] owned) => items=owned;
            private T[] Storage => items??Array.Empty<T>();
            internal ReadOnlySpan<T> Span => items;
            internal bool SameStorage(Rows<T> other) => ReferenceEquals(items,other.items);
            public int Length => items?.Length??0;
            int IReadOnlyCollection<T>.Count => Length;
            public T this[int index] => Storage[index];
            public ArraySegment<T>.Enumerator GetEnumerator() => new ArraySegment<T>(Storage).GetEnumerator();
            IEnumerator<T> IEnumerable<T>.GetEnumerator() => GetEnumerator();
            System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
        }

        public Rows<RidgeSite> Structures { get; }
        public Rows<RidgeSite> Supports { get; }

        // An order, a seat report and a physical collision check can each
        // have different knowledge. Never attach occupants to Survey itself.
        public RidgeMap WithSites(IReadOnlyList<RidgeSite> structures,IReadOnlyList<RidgeSite>? supports=null)
        {
            if (structures==null) throw new ArgumentNullException(nameof(structures));
            return PublishSites(Snapshot(Structures,structures),
                Snapshot(Supports,supports??Array.Empty<RidgeSite>()));
        }

        // Only immutable snapshots outlive the duel's observation buffers.
        internal RidgeMap WithObservedSites(List<RidgeSite> buildings,List<RidgeSite> equipment) =>
            PublishSites(Snapshot(Structures,buildings),Snapshot(Supports,equipment));

        private RidgeMap PublishSites(Rows<RidgeSite> buildings,Rows<RidgeSite> equipment)
        {
            if (FreePlacement && Structures.SameStorage(buildings) && Supports.SameStorage(equipment))
                return this;
            return new RidgeMap(this,OpenMask,deckSites,BuiltMask,ClearedMask,buildings,equipment);
        }

        private static Rows<RidgeSite> Snapshot(Rows<RidgeSite> prior,IReadOnlyList<RidgeSite> next)
        {
            if (next is Rows<RidgeSite> rows && prior.SameStorage(rows)) return prior;
            int count=next.Count;
            if (count==0) return default;
            if (prior.Length==count)
            {
                int i=0;
                while(i<count && prior[i].SameOccupancy(next[i])) i++;
                if(i==count) return prior;
            }
            var result=new RidgeSite[count];
            for(int i=0;i<count;i++) result[i]=next[i];
            return new Rows<RidgeSite>(result);
        }

        partial void FrontageIndex(ref Battlefield.WallIndex? index);
        partial void FrontageWall(bool indexed);
        partial void FrontageRiver(ref BridgePortals? portals);

        // A bridge can leave a single service position. Project the same
        // ordered centre and lane limits used by pedestrian route search.
        private void BridgeCuts((int X,int Y) a,double dx,double dy,double begin,double end,List<double> cuts)
        {
            var portals=CompilePortals(Clearance);
            FrontageRiver(ref portals);
            void Project((int X,int Y) p)
            {
                double t=((p.X-a.X)*dx+(p.Y-a.Y)*dy)/(dx*dx+dy*dy);
                if(t>begin && t<end) cuts.Add(t);
            }
            if(portals!=null)
                foreach(var p in portals.Corners) Project(p);
            else
                foreach(var p in RiverCorners(Clearance,Clearance)) Project(p);
        }

        // Keep work positions in narrow intervals cut by a diagonal shore.
        // Use the pedestrian sweep, including its coordinate rounding.
        private static void ShoreCuts(RidgeCoast coast,(int X,int Y) a,double dx,double dy,
            double begin,double end,List<double> cuts)
        {
            if(coast.CutsClear(a.X,a.Y,a.X+dx,a.Y+dy,Clearance,Clearance)) return;
            foreach(var cut in coast.Cuts)
            {
                double first=begin,last=end;
                if(!cut.Clip(a.X,a.Y,dx,dy,Clearance,Clearance,false,ref first,ref last)) continue;
                cuts.Add(first); cuts.Add(last);
            }
        }

        // Cut the stand line at the actual movement walls. A graph corner
        // or a fixed grid of nominal doors can miss a narrow working gap.
        internal IEnumerable<(int X,int Y)> ExposedFrontage(RidgeSite site)
        {
            var index=movementIndex;
            FrontageIndex(ref index);
            var cuts=new List<double>();
            for (int side=0;side<4;side++)
            {
                bool across=side<2;
                int half=across ? site.LocalHalfX : site.LocalHalfY;
                int offset=((across ? site.LocalHalfY : site.LocalHalfX)+site.ServiceOffset)*(side%2==0 ? -1 : 1);
                (int X,int Y) At(int t)=>across ? site.ToWorld(t,offset) : site.ToWorld(offset,t);
                var a=At(-half); var b=At(half);
                double dx=(double)b.X-a.X,dy=(double)b.Y-a.Y;
                cuts.Clear();
                double begin=0,end=1;
                if (!Battlefield.Clip(a.X,dx,OriginX-Margin,OriginX+Margin,ref begin,ref end) ||
                    !Battlefield.Clip(a.Y,dy,Top,Bottom,ref begin,ref end)) continue;
                cuts.Add(begin); cuts.Add(end);
                // Closed broad boxes include the same half-millimetre
                // margin as Clip. Keep the original order and refine each
                // candidate against its actual rotated wall.
                var rows=index==null ? default : new Battlefield.WallIndex.Rows(index,a.X,a.Y,b.X,b.Y);
                for(int i=index==null ? 0 : rows.Next();i<walls.Length;i=index==null ? i+1 : rows.Next())
                {
                    FrontageWall(index!=null);
                    var w=walls[i];
                    double first=begin,last=end;
                    if (!Battlefield.Clip(a.X,dx,w.L,w.R,ref first,ref last) ||
                        !Battlefield.Clip(a.Y,dy,w.T,w.B,ref first,ref last)) continue;
                    if (SiteWall(i,out var wall))
                    {
                        bool Hit(double lo,double hi)=>wall.IntersectsPath(a.X+dx*lo,a.Y+dy*lo,
                            a.X+dx*hi,a.Y+dy*hi,Clearance,Clearance,false);
                        if (!Hit(first,last)) continue;
                        // A convex occupied interval has exactly one entry
                        // and one exit. Refine each to sub-millimetre accuracy.
                        double Boundary(double from,double to)
                        {
                            if (Hit(from,from)) return from;
                            double lo=from,hi=to;
                            while (Math.Abs(hi-lo)*half>.125)
                            {
                                double mid=(lo+hi)*.5;
                                if (Hit(from,mid)) hi=mid; else lo=mid;
                            }
                            return hi;
                        }
                        (first,last)=(Boundary(first,last),Boundary(last,first));
                    }
                    cuts.Add(first); cuts.Add(last);
                }
                TimberCuts(a,b,Scale.Wall(Hull.Worker),begin,end,cuts);
                ShoreCuts(Coast,a,dx,dy,begin,end,cuts);
                if(!RiverClear(a.X,a.Y,b.X,b.Y,Clearance,Clearance))
                    BridgeCuts(a,dx,dy,begin,end,cuts);
                cuts.Sort();
                int previous=int.MinValue;
                for (int j=0;j<cuts.Count*2-1;j++)
                {
                    int k=j/2;
                    double f=j%2==0 ? cuts[k] : (cuts[k]+cuts[k+1])*.5;
                    int t=(int)Math.Round((2*f-1)*half);
                    if (previous==t || t==0 || Math.Abs(t)==Math.Min(RidgeSite.StandPitch,half)) continue;
                    previous=t;
                    yield return At(t);
                }
            }
        }

        // Test physical rectangles, not a movement-clearance sample at the
        // cursor. Worker access and mobile obstruction are separate decisions.
        public bool Fits(RidgeSite candidate)
        {
            if (candidate.Kind==Hull.Dock) return RidgeSiting.FitsDock(this,candidate);
            int x=candidate.X,y=candidate.Y,hx=candidate.HalfX,hy=candidate.HalfY;
            if ((uint)candidate.Seat>=RidgeCapacity.Participants ||
                (candidate.Id>=0 && !RidgeDesigns.Building(candidate.Kind)) ||
                candidate.LocalHalfX<=0 || candidate.LocalHalfY<=0 ||
                hx<=0 || hy<=0 || hx>Margin || hy>(Bottom-Top)/2 ||
                x<OriginX-Margin+hx || x>OriginX+Margin-hx || y<Top+hy || y>Bottom-hy) return false;
            if (!DryBearing(candidate)) return false;
            if (FreePlacement && BridgeOverlap(candidate)) return false;
            if (!SiteObstaclesClear(candidate)) return false;
            return candidate.Foundation(this).Supported;
        }

        private bool DryBearing(in RidgeSite candidate)
        {
            // The fixed wake ends where the relief mesh takes over. From
            // there the water follows its surveyed bed, including islands.
            // Steel beyond the wake is tested by its actual deck geometry.
            if (candidate.OverlapsBox(OriginX-ThirdHalf,MainY-DrainageStart,OriginX+ThirdHalf,Bottom)) return false;
            if (candidate.Y-candidate.HalfY<=Coast.Bottom && Coast.OverlapsWater(candidate)) return false;
            return true;
        }

        partial void PlacementRanges(ref RidgeTileRanges? tiles,ref Battlefield.WallIndex? lots);
        partial void PlacementProbe(bool terrainRow,bool indexed);

        // Dry lots and shoreline slips share the same observed or physical
        // obstacles. Their bearing surfaces have different requirements.
        internal bool SiteObstaclesClear(RidgeSite candidate,
            (double X,double Y,double TX,double TY)? travel=null)
        {
            if(!WreckClear(candidate)) return false;
            int x=candidate.X,y=candidate.Y,hx=candidate.HalfX,hy=candidate.HalfY;
            int l=x-hx,r=x+hx,t=y-hy,b=y+hy;
            bool Touches((int L,int T,int R,int B) box) =>
                candidate.OverlapsBox(box.L,box.T,box.R,box.B);
            // Tidal boxes surround entire cells, including high and dry
            // corners. A foundation tests every clipped triangle below.
            // Mobile bodies and clearances cannot displace standing trees.
            // Only the exact surveyed anchor plates and civic wings may
            // displace roots. The folded vehicle still needs clear travel.
            bool mobile=RidgeStats.Mobile(candidate.Kind);
            if(!mobile)
                foreach(ref readonly var span in TidalSpans)
                    if(candidate.OverlapsBox(span.Left,span.Top,span.Right,span.Bottom)) return false;
            if((mobile || candidate.Id<0) && !TimberClear(candidate) &&
                (mobile || !Survey.access.CanExpand(candidate))) return false;
            if((mobile || candidate.Kind==Hull.Dock) && Survey.tidal is { } water)
            {
                foreach(int i in new RidgeTileRanges.Candidates(water,l,t,r,b))
                {
                    if(!Touches(water.Boxes[i])) continue;
                    // A straight vehicle's oriented swept body already
                    // encloses the whole translation. A dock has its own
                    // open-water rules. Keep its slip clear of tributaries.
                    if(!mobile) return false;
                    if(candidate.Grade(this).Low<=RidgeCoast.Water)
                    {
                        if(travel is not { } leg) return false;
                        // The box above includes the full translation. Clip
                        // the actual vehicle, not that long box, to the deck.
                        // Stopped assemblies use the real plan. Moving ones
                        // retain the same rounding margin as SweepBody.
                        var hull=leg.X==leg.TX && leg.Y==leg.TY ? candidate :
                            RidgeConvoy.SweepBody(candidate.Kind,0,0,0,0,candidate.Heading,Scale);
                        if(TidalSpans.IsEmpty || !DryTidalPassage(leg.X,leg.Y,leg.TX,leg.TY,
                            hull.HalfX,hull.HalfY)) return false;
                    }
                    break;
                }
            }
            RidgeTileRanges? tiles=TerrainTiles;
            var lots=footprintIndex;
            PlacementRanges(ref tiles,ref lots);
            if(tiles!=null && tiles.Covers(l,t,r,b))
            {
                var boxes=tiles.Boxes;
                foreach(int i in new RidgeTileRanges.Candidates(tiles,l,t,r,b))
                {
                    int id=ground.Wood(i);
                    if(id>=0 && Cleared(id)) continue;
                    PlacementProbe(true,true);
                    if(!Touches(boxes[i])) continue;
                    // A local lane can split a single survey wall. Keep
                    // the original spatial buckets as the broad phase.
                    if(id<0 || !HasWoodCut(id)) return false;
                    foreach(var part in WoodAfterCuts(id))
                        if(Touches(part)) return false;
                }
            }
            else
                foreach(var box in terrain)
                {
                    PlacementProbe(true,false);
                    if(Touches(box)) return false;
                }

            // Only the occupied map has structures. Skip the raw survey pads.
            int first=FreePlacement ? 0 : ActivePads;
            var rows=lots==null ? default : new Battlefield.WallIndex.Rows(lots,l,t,r,b);
            for(int i=lots==null ? first : rows.Next();i<footprints.Length;i=lots==null ? i+1 : rows.Next())
            {
                if(i<first) continue;
                PlacementProbe(false,lots!=null);
                if(i<Structures.Length ? candidate.Overlaps(Structures[i]) : Touches(footprints[i]))
                    return false;
            }
            foreach (var site in Supports)
            {
                // A moving workshop replaces its own prior bounds. Other
                // equipment, including its separate service wing, still counts.
                if (candidate.Id<0 && candidate.Id==site.Id && candidate.Seat==site.Seat) continue;
                if (candidate.Overlaps(site)) return false;
            }
            return true;
        }
    }
}
