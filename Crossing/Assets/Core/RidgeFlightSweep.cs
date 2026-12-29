#nullable enable
using System;
using static Crossing.RidgeLayout;

namespace Crossing
{
    // One linear interval of authoritative travel. X east, Y south in
    // gameplay map mm, Z elevation in mm above the same datum as map.Grade.
    // The caller owns launch clearance, curves, changes of pose, eligibility
    // and retirement. Split at discontinuities before comparing intervals.
    internal static class RidgeFlightSweep
    {
        internal readonly struct Segment
        {
            internal readonly int X,Y,Z,TX,TY,TZ;
            internal Segment(int x,int y,int z,int tx,int ty,int tz)
            { X=x; Y=y; Z=z; TX=tx; TY=ty; TZ=tz; }
            internal Segment(in RidgeShotLine plan,int z,int tz)
                : this(plan.X,plan.Y,z,plan.TX,plan.TY,tz) { }
        }

        internal readonly struct Hit
        {
            internal readonly bool Found;
            internal readonly int Part;
            // Time interpolates this segment. Elapsed orders contacts
            // across the tick, even if one round expires partway through.
            internal readonly double Time,Elapsed;
            internal Hit(double time,int part=0) : this(time,time,part) { }
            internal Hit(double time,double elapsed,int part)
            { Found=true; Time=time; Elapsed=elapsed; Part=part; }

            // Only a solver working entirely in segment coordinates needs
            // this conversion. Never reconstruct an elapsed-clock root.
            internal Hit FromSegment(double duration) =>
                Found && duration!=1 ? new Hit(Time,Time*duration,Part) : this;

            // No pairwise tolerance. It would make this reduction depend
            // on traversal order. Rank is frozen by the caller before sweep.
            internal bool Before(in Hit other,long stableOrder,long otherStableOrder) =>
                Found && (!other.Found || Elapsed<other.Elapsed || Elapsed==other.Elapsed &&
                    (stableOrder<otherStableOrder || stableOrder==otherStableOrder && Part<other.Part));
        }

        internal enum TerrainResult : byte { Unsupported, Clear, Contact }

        // A closed interval includes a tangency and the endpoint shared
        // with the next tick. Terminal ownership prevents a second hit.
        internal static bool Axis(double a,double b,double low,double high,ref double enter,ref double leave)
        {
            if(a==b) return a>=low && a<=high;
            double t=(low-a)/(b-a),u=(high-a)/(b-a);
            enter=Math.Max(enter,Math.Min(t,u));
            leave=Math.Min(leave,Math.Max(t,u));
            return enter<=leave;
        }

        // Intersect a ball with the time interval remaining after height
        // clipping. The cross product avoids subtracting large along-ray
        // distances at a small target. Use the stable root near entry.
        private static bool Ball(double x,double y,double z,double tx,double ty,double tz,int radius,
            double enter,double leave,out double first)
        {
            first=enter;
            if(radius==0)
                return Axis(x,tx,0,0,ref first,ref leave) && Axis(y,ty,0,0,ref first,ref leave) &&
                    Axis(z,tz,0,0,ref first,ref leave);
            double dx=tx-x,dy=ty-y,dz=tz-z;
            double length=dx*dx+dy*dy+dz*dz,r2=(double)radius*radius;
            double c=x*x+y*y+z*z-r2;
            if(length==0) return c<=0;
            double b=x*dx+y*dy+z*dz;
            double i=y*dz-z*dy,j=z*dx-x*dz,k=x*dy-y*dx;
            double disc=length*r2-(i*i+j*j+k*k);
            if(disc<0) return false;
            double root=Math.Sqrt(disc);
            // The double root at the origin is also an initial contact.
            double q=b>0 ? -b-root : -b+root;
            double lo=q==0 ? 0 : Math.Min(q/length,c/q);
            double hi=q==0 ? 0 : Math.Max(q/length,c/q);
            first=Math.Max(enter,lo);
            return first<=Math.Min(leave,hi);
        }

        internal static void RequireDuration(double duration,string name)
        {
            if(!(duration>0 && duration<=1)) throw new ArgumentOutOfRangeException(name);
        }

        // Recover an integral tick displacement only when every nonzero
        // component reproduces the supplied duration by division. Testing
        // on that clock keeps closed boundaries exact: e.g. 1001/2000
        // compares equal to expiry even when multiplying back falls short.
        private static bool TickMotion(in Segment s,double duration,out (double X,double Y,double Z) v)
        {
            double x=(double)s.TX-s.X,y=(double)s.TY-s.Y,z=(double)s.TZ-s.Z;
            if(duration==1) { v=(x,y,z); return true; }
            v=(Math.Round(x/duration),Math.Round(y/duration),Math.Round(z/duration));
            // Do not extrapolate a tiny interval beyond a wire step.
            return Math.Abs(v.X)<=int.MaxValue && Math.Abs(v.Y)<=int.MaxValue && Math.Abs(v.Z)<=int.MaxValue &&
                (x==0 || x/v.X==duration) && (y==0 || y/v.Y==duration) && (z==0 || z/v.Z==duration);
        }

        // A quantized diagonal may have no integral velocity. Preserve its
        // actual fractional travel unless division proves an integer step.
        private static double Partial(double delta,double fraction)
        {
            if(fraction==1 || delta==0) return delta;
            double step=delta*fraction,whole=Math.Round(step),at=whole/delta;
            if(at==fraction) return whole;
            if(step!=whole) return step;
            // Conversely, a distinct clock can multiply to that same
            // integer. Keep the adjacent representable displacement on
            // the known side of the boundary. Magnitude grows with time.
            long bits=BitConverter.DoubleToInt64Bits(step);
            return BitConverter.Int64BitsToDouble(bits+(fraction<at ? -1 : 1));
        }

        // Both segments start at the same tick boundary. Intersect only
        // their common lifetime. Return time within the first shot.
        internal static bool Crossing(in Segment shot,in Segment other,int combinedRadius,out Hit hit,
            double shotDuration=1,double otherDuration=1)
        {
            if(combinedRadius<0) throw new ArgumentOutOfRangeException(nameof(combinedRadius));
            RequireDuration(shotDuration,nameof(shotDuration));
            RequireDuration(otherDuration,nameof(otherDuration));
            hit=default;
            double overlap=Math.Min(shotDuration,otherDuration);
            double x=(double)shot.X-other.X,y=(double)shot.Y-other.Y,z=(double)shot.Z-other.Z;
            double tx,ty,tz,leave=1;
            if(shotDuration==1 && otherDuration==1)
            {
                tx=(double)shot.TX-other.TX;
                ty=(double)shot.TY-other.TY;
                tz=(double)shot.TZ-other.TZ;
            }
            else if(TickMotion(shot,shotDuration,out var u) && TickMotion(other,otherDuration,out var v))
            {
                tx=x+(u.X-v.X); ty=y+(u.Y-v.Y); tz=z+(u.Z-v.Z);
                leave=overlap;
            }
            else
            {
                // Subtract integer coordinates before adding the only
                // partial displacement. Translation must not move a tie.
                bool longer=shotDuration>otherDuration;
                double f=overlap/Math.Max(shotDuration,otherDuration);
                double End(int p,int q,int r,int s) => longer ?
                    ((double)p-s)+Partial((double)q-p,f) : ((double)q-r)-Partial((double)s-r,f);
                tx=End(shot.X,shot.TX,other.X,other.TX);
                ty=End(shot.Y,shot.TY,other.Y,other.TY);
                tz=End(shot.Z,shot.TZ,other.Z,other.TZ);
            }
            if(Outside(x,tx,combinedRadius) || Outside(y,ty,combinedRadius) || Outside(z,tz,combinedRadius) ||
                !Ball(x,y,z,tx,ty,tz,combinedRadius,0,leave,out double first)) return false;
            hit=leave==1 ? new Hit(first*(overlap/shotDuration),first*overlap,0) :
                new Hit(first/shotDuration,first,0);
            return true;
        }

        private static bool Outside(double a,double b,double bound) => a>bound && b>bound || a< -bound && b< -bound;

        // A fixed-heading body translating from its captured starting pose.
        // Restrict elevation and horizontal contact to the same time interval.
        // The owner supplies the entire tick's motion and elevations. A
        // short final shot spans only the matching prefix of that motion.
        internal static bool Actor(in Segment shot,in RidgeBody start,int dx,int dy,
            int baseZ,int endBaseZ,int height,out Hit hit,double duration=1,RidgeFlightPlate? plate=null,
            in RidgePatrolPose grade=default)
        {
            if(height<0) throw new ArgumentOutOfRangeException(nameof(height));
            RequireDuration(duration,nameof(duration));
            hit=default;
            double enter=0,limit=1;
            double tx,ty,relativeZ;
            if(duration==1)
            {
                tx=(double)shot.TX-dx; ty=(double)shot.TY-dy; relativeZ=(double)shot.TZ-endBaseZ;
            }
            else if(TickMotion(shot,duration,out var v))
            {
                tx=shot.X+v.X-dx; ty=shot.Y+v.Y-dy; relativeZ=shot.Z+v.Z-endBaseZ;
                limit=duration;
            }
            else
            {
                tx=shot.TX-Partial(dx,duration); ty=shot.TY-Partial(dy,duration);
                relativeZ=(double)shot.TZ-baseZ-Partial((double)endBaseZ-baseZ,duration);
            }
            if(plate!=null)
            {
                var a=start.Core.ToLocal(shot.X,shot.Y);
                var b=start.Core.ToLocal(tx,ty);
                // The body and planted Sweep share the same fixed survey
                // rotation. Transform both ends once, before clipping parts.
                var startYaw=(R:a.X,F:-a.Y,U:(double)shot.Z-baseZ);
                var endYaw=(R:b.X,F:-b.Y,U:relativeZ);
                bool inclined=grade.Up!=0;
                var p0=inclined ? grade.Local(startYaw.R,startYaw.F,startYaw.U) : startYaw;
                var p1=inclined ? grade.Local(endYaw.R,endYaw.F,endYaw.U) : endYaw;
                var sections=plate.Sections;
                // The Ward shell occupies the first two section slots,
                // even on level land. Keep the saddle and every support
                // ordinal stable for the contact ledger.
                bool shell=plate.HasShell;
                if(shell && plate.EnterShell(p0,p1,limit,out double entry)) Take(ref hit,entry,0);
                for(int i=shell ? 2 : 0;i<sections.Length;i++)
                {
                    double first=0,last=limit;
                    ref readonly var p=ref sections[i];
                    if(Axis(p0.U,p1.U,p.Low,p.High,ref first,ref last) &&
                       Axis(p0.R,p1.R,p.Left,p.Right,ref first,ref last) &&
                       Axis(p0.F,p1.F,p.Rear,p.Nose,ref first,ref last))
                        Take(ref hit,first,i);
                }
                // The same relative interval and timing govern every part.
                // Ordinals follow the fixed body, then port, then starboard.
                if(plate.Braces is { } braces)
                {
                    // Ward plates stay level on their articulated shoulders.
                    bool planted=inclined && braces.Shin;
                    if(!planted) { p0=startYaw; p1=endYaw; }
                    int part=sections.Length;
                    for(int side=-1;side<=1;side+=2)
                    {
                        var stroke=planted ? braces.Set(side,grade) : default;
                        var v0=braces.Native(p0.R,p0.F,p0.U,side,stroke);
                        var v1=braces.Native(p1.R,p1.F,p1.U,side,stroke);
                        foreach(ref readonly var p in braces.Sections)
                        {
                            double first=0,last=limit;
                            if(Axis(v0.R,v1.R,p.Left,p.Right,ref first,ref last) &&
                               Axis(v0.F,v1.F,p.Rear,p.Nose,ref first,ref last) &&
                               Axis(v0.U-v0.R*p.Slope,v1.U-v1.R*p.Slope,p.Low,p.High,ref first,ref last))
                                Take(ref hit,first,part);
                            part++;
                        }
                    }
                }
            }
            double leave=limit;
            if(plate==null && !Axis((double)shot.Z-baseZ,relativeZ,0,height,ref enter,ref leave)) return false;
            for(int i=0;plate==null && i<start.Parts;i++)
            {
                var p=start.Part(i);
                var site=p.Core;
                int r=p.Radius;
                if(Outside((double)shot.X-site.X,tx-site.X,(double)site.HalfX+r) ||
                    Outside((double)shot.Y-site.Y,ty-site.Y,(double)site.HalfY+r)) continue;
                var a=site.ToLocal(shot.X,shot.Y);
                var b=site.ToLocal(tx,ty);
                double w=site.LocalHalfX,h=site.LocalHalfY;
                if(r==0)
                {
                    // Match the rotated integer site convention. Point targets
                    // have no clearance radius and no artificial volume.
                    if(site.Heading%900!=0) { w+=site.Rounding; h+=site.Rounding; }
                }
                else
                {
                    // RidgeBody represents a round tower or a ship's local
                    // Y-axis keel. Its ends are discs, never a box corner.
                    if(w!=0) throw new ArgumentException("Expected a round or keel firing body.",nameof(start));
                    if(Ball(a.X,a.Y+h,0,b.X,b.Y+h,0,r,enter,leave,out double at))
                        Take(ref hit,at,i);
                    if(h==0) continue;
                    if(Ball(a.X,a.Y-h,0,b.X,b.Y-h,0,r,enter,leave,out at))
                        Take(ref hit,at,i);
                    w=r;
                }
                double first=enter,last=leave;
                if(r==0 && site.Heading%900!=0 &&
                    (!Axis((double)shot.X-site.X,tx-site.X,-site.HalfX,site.HalfX,ref first,ref last) ||
                     !Axis((double)shot.Y-site.Y,ty-site.Y,-site.HalfY,site.HalfY,ref first,ref last))) continue;
                if(Axis(a.X,b.X,-w,w,ref first,ref last) && Axis(a.Y,b.Y,-h,h,ref first,ref last))
                    Take(ref hit,first,i);
            }
            if(hit.Found && duration!=1)
                hit=limit==1 ? hit.FromSegment(duration) : new Hit(hit.Time/limit,hit.Time,hit.Part);
            return hit.Found;
        }

        private static void Take(ref Hit hit,double at,int part)
        {
            if(!hit.Found || at<hit.Time || at==hit.Time && part<hit.Part) hit=new Hit(at,part);
        }

        // Clip the same inclined slab against the ray clock used by the
        // terrain sweep. The river still owns the water below its soffit.
        internal static bool TidalDeck(in Segment ray,RidgeMap map,ref Hit hit)
        {
            bool crossed=false;
            foreach(ref readonly var span in map.TidalSpans)
            {
                if(!span.Overlap(Math.Min(ray.X,ray.TX),Math.Min(ray.Y,ray.TY),
                    Math.Max(ray.X,ray.TX),Math.Max(ray.Y,ray.TY))) continue;
                double enter=0,leave=hit.Found ? hit.Time : 1;
                if(!Axis(ray.X,ray.TX,span.Left,span.Right,ref enter,ref leave) ||
                   !Axis(ray.Y,ray.TY,span.Top,span.Bottom,ref enter,ref leave) ||
                   !Axis(ray.Z-span.Elevation(ray.X,ray.Y),ray.TZ-span.Elevation(ray.TX,ray.TY),
                       -RidgeMap.TidalSpan.Thickness,0,ref enter,ref leave)) continue;
                if(!hit.Found || enter<hit.Time) hit=new Hit(enter);
                crossed=true;
            }
            return crossed;
        }

        // Reject off-survey inputs before any altitude shortcut. Unsupported
        // is distinct from a clear interval.
        internal static TerrainResult Terrain(in Segment shot,RidgeMap survey,out Hit hit)
        {
            hit=default;
            int l=Math.Min(shot.X,shot.TX),r=Math.Max(shot.X,shot.TX);
            int t=Math.Min(shot.Y,shot.TY),b=Math.Max(shot.Y,shot.TY);
            if(l<OriginX-survey.Margin || r>OriginX+survey.Margin || t<survey.Top || b>survey.Bottom)
                return TerrainResult.Unsupported;
            // The sea, tributaries and drowned valleys share one datum.
            // Compare the water crossing with the earliest solid contact
            // on the original clock, including paths through both surveys.
            if(shot.Z<=RidgeCoast.Water)
            {
                hit=new Hit(0);
                return TerrainResult.Contact;
            }
            var grid=survey.ReliefSurface;
            bool inland=survey.InlandBounds(l,t,r,b);
            int floor=Math.Min(shot.Z,shot.TZ);
            if(floor>RidgeTactics.Surface(grid.Maximum) && (inland || floor>survey.Coast.Maximum))
                return TerrainResult.Clear;
            var result=Solid(shot,survey,grid,inland,out hit);
            if(result!=TerrainResult.Unsupported && TidalDeck(shot,survey,ref hit))
                result=TerrainResult.Contact;
            if(shot.TZ<=RidgeCoast.Water)
            {
                double time=(shot.Z-(double)RidgeCoast.Water)/(shot.Z-(double)shot.TZ);
                if(!hit.Found || time<hit.Time) hit=new Hit(time);
                return TerrainResult.Contact;
            }
            return result;
        }

        private static TerrainResult Solid(in Segment shot,RidgeMap survey,RidgeMap.ReliefGrid grid,
            bool inland,out Hit hit)
        {
            hit=default;
            int west=OriginX-survey.LandMargin,east=OriginX+survey.LandMargin;
            if(inland)
                return Relief(shot,grid,0,1,1,1,out hit) ? TerrainResult.Contact : TerrainResult.Clear;
            var sea=survey.Coast;

            // Keep the original clock through every clipped interval. A
            // diagonal may leave and re-enter the outer surface, and two
            // boundary crossings at a corner can have the same time.
            int dx=shot.TX-shot.X,dy=shot.TY-shot.Y;
            int start=0,scale=1;
            while(start<scale)
            {
                int n=1,d=1;
                Boundary(west-shot.X,dx,start,scale,ref n,ref d);
                Boundary(east-shot.X,dx,start,scale,ref n,ref d);
                Boundary(survey.ShelfTop-shot.Y,dy,start,scale,ref n,ref d);
                // The mediant lies strictly between successive fractions.
                long u=start+n,v=scale+d;
                long x=shot.X*v+dx*u,y=shot.Y*v+dy*u;
                if(x>=west*v && x<=east*v && y>survey.ShelfTop*v)
                {
                    if(Relief(shot,grid,start,scale,n,d,out hit)) return TerrainResult.Contact;
                }
                else
                {
                    var result=sea.SweepDry(shot,(double)start/scale,(double)n/d,out hit);
                    if(result!=TerrainResult.Clear) return result;
                }
                start=n; scale=d;
            }
            return TerrainResult.Clear;
        }

        private static void Boundary(int distance,int change,int start,int scale,ref int n,ref int d)
        {
            if(change<0) { distance=-distance; change=-change; }
            if((long)distance*scale>(long)start*change && (long)distance*d<(long)n*change)
            { n=distance; d=change; }
        }

        // Three monotone sets of triangle edges, as in ReliefClear. Each
        // candidate is an exact rational tick fraction. Advance all tied
        // edges together, including a corner crossed on the shared diagonal.
        private struct Edges
        {
            private int next;
            private readonly int denominator;
            internal Edges(int start,int change,int from,int scale)
            {
                denominator=Math.Abs(change);
                int offset=start%Pitch;
                if(offset<0) offset+=Pitch;
                next=change<0 && offset>0 ? offset : Pitch-offset;
                long passed=(long)denominator*from-(long)next*scale;
                if(passed>=0) next+=Pitch*(1+(int)(passed/((long)Pitch*scale)));
            }
            internal readonly void Bound(ref int n,ref int d)
            {
                if((long)next*d<(long)n*denominator) { n=next; d=denominator; }
            }
            internal bool Step(int n,int d)
            {
                if((long)next*d!=(long)n*denominator) return false;
                next+=Pitch;
                return true;
            }
        }

        private const int Pitch=RidgeMap.ReliefGrid.Pitch;

        private static int FirstCell(int start,int delta,int n,int d)
        {
            long position=(long)start*d+(long)delta*n,width=(long)Pitch*d;
            return (int)(position/width)-(delta<0 && position%width==0 ? 1 : 0);
        }

        private static bool Relief(in Segment shot,RidgeMap.ReliefGrid grid,
            int start,int scale,int stop,int limit,out Hit hit)
        {
            hit=default;
            int x=shot.X-grid.Left,y=shot.Y-grid.Top,dx=shot.TX-shot.X,dy=shot.TY-shot.Y;
            int col=FirstCell(x,dx,start,scale),row=FirstCell(y,dy,start,scale);
            var columns=new Edges(x,dx,start,scale);
            var rows=new Edges(y,dy,start,scale);
            var diagonals=new Edges(x-y,dx-dy,start,scale);
            bool initial=true;
            while(true)
            {
                int n=stop,d=limit;
                columns.Bound(ref n,ref d);
                rows.Bound(ref n,ref d);
                diagonals.Bound(ref n,ref d);
                // Choose the face just before this edge. NW to SE is
                // shared by both faces. A ray along it has the same height.
                int a=x-col*Pitch,b=y-row*Pitch;
                long side=(long)(a-b)*d+(long)(dx-dy)*n;
                bool upper=side>0 || side==0 && dx<dy;
                int h=grid.Height(col,row),end=grid.Height(col+1,row+1);
                int u=upper ? grid.Height(col+1,row)-h : end-grid.Height(col,row+1);
                int v=end-h-u;
                // Pitch times signed clearance at both original endpoints
                // against this face's plane. The validated map extents bound
                // d by width+height. Compare before rounding the hit time.
                long from=((long)shot.Z-h)*Pitch-(long)a*u-(long)b*v;
                long to=((long)shot.TZ-h)*Pitch-(long)(a+dx)*u-(long)(b+dy)*v;
                if(initial && from*(scale-start)+to*start<=0)
                {
                    hit=new Hit((double)start/scale);
                    return true;
                }
                if(from*(d-n)+to*n<=0)
                {
                    hit=new Hit((double)from/(from-to));
                    return true;
                }
                if(n==stop && d==limit) return false;
                initial=false;
                if(columns.Step(n,d)) col+=Math.Sign(dx);
                if(rows.Step(n,d)) row+=Math.Sign(dy);
                diagonals.Step(n,d);
            }
        }
    }
}

namespace Crossing
{
    using static RidgeFlightSweep;

    public sealed partial class RidgeCoast
    {
        // Positions on a dry shoulder use the same nearest wire mm as
        // RidgeSite.ReliefGrade. At a half-mm cut, evaluate both open
        // neighbours separately from the point itself (ties to even).
        // Compare the crossing times so simultaneous X and Y changes do
        // not acquire an artificial intermediate sample through rounding.
        private readonly struct ShoulderRay
        {
            private readonly RidgeCoast coast;
            private readonly Segment ray;
            private readonly int dx,dy;

            internal ShoulderRay(RidgeCoast coast,in Segment ray)
            {
                this.coast=coast;
                this.ray=ray;
                dx=ray.TX-ray.X; dy=ray.TY-ray.Y;
            }

            private static int Wire(int start,int delta,double time,int side)
            {
                if(delta==0) return start;
                int low=(int)Math.Floor(start+delta*time);
                double cut=(low+.5-start)/delta;
                if(time==cut)
                    return side==0 ? low+(low&1) : side*delta>0 ? low+1 : low;
                return (time>cut)==(delta>0) ? low+1 : low;
            }

            private bool At(double t,out double first)
            {
                int x=Wire(ray.X,dx,t,0),y=Wire(ray.Y,dy,t,0);
                first=t;
                return Axis(ray.Z,ray.TZ,int.MinValue,coast.DryGrade(x,y),ref first,ref t);
            }

            internal bool Dry(double a,double b,out double first) =>
                At(a,out first) || a<b && (Inside(a,b,out first) || At(b,out first));

            // Clip to a real dry rectangle or cut before asking for grade.
            // DryBounds reads the actual coastal grid. Each split halves
            // the longer wire range, so even a grazing chord
            // has depth bounded by the coordinate bit widths. Constant and
            // out-of-reach intervals finish without visiting their samples.
            private bool Inside(double a,double b,out double first)
            {
                int x=Wire(ray.X,dx,a,1),y=Wire(ray.Y,dy,a,1);
                int tx=Wire(ray.X,dx,b,-1),ty=Wire(ray.Y,dy,b,-1);
                int l=Math.Min(x,tx),r=Math.Max(x,tx),t=Math.Min(y,ty),u=Math.Max(y,ty);
                int low,high;
                if(x==tx && y==ty) low=high=coast.DryGrade(x,y);
                else (low,high)=coast.DryBounds(l,t,r,u);
                first=a;
                double last=b;
                if(!Axis(ray.Z,ray.TZ,int.MinValue,high,ref first,ref last) || first>=b || last<=a) return false;
                if(low==high) return true;
                if(first==a && Axis(ray.Z,ray.TZ,int.MinValue,low,ref first,ref last) && first==a && last>a)
                    return true;
                double cut=r-l>=u-t ? (l+(r-l-1)/2+.5-ray.X)/dx : (t+(u-t-1)/2+.5-ray.Y)/dy;
                if(!(a<cut && cut<b)) throw new InvalidOperationException("Non-progressing survey clip.");
                return Inside(a,cut,out first) || At(cut,out first) || Inside(cut,b,out first);
            }
        }

        // The coast owns dry exposure at the exact shoreline, including
        // diagonal lips. Terrain compares the result with the shared tide.
        internal TerrainResult SweepDry(in Segment ray,double start,double end,out Hit hit)
        {
            hit=default;
            double best=double.PositiveInfinity;
            int dx=ray.TX-ray.X,dy=ray.TY-ray.Y;
            double x=ray.X+dx*start,y=ray.Y+dy*start;
            double tx=ray.X+dx*end,ty=ray.Y+dy*end;
            int l=(int)Math.Floor(Math.Min(x,tx)),r=(int)Math.Ceiling(Math.Max(x,tx));
            int t=(int)Math.Floor(Math.Min(y,ty)),b=(int)Math.Ceiling(Math.Max(y,ty));
            var slope=new ShoulderRay(this,ray);
            foreach(int id in new RidgeTileRanges.Candidates(LandIndex,l,t,r,b))
            {
                var face=land[id];
                double a=start,z=Math.Min(best,end);
                if(Axis(ray.X,ray.TX,face.L,face.R,ref a,ref z) &&
                    Axis(ray.Y,ray.TY,face.T,face.B,ref a,ref z) && slope.Dry(a,z,out double dry))
                    best=dry;
            }
            if(best>start)
            {
                foreach(int id in new RidgeTileRanges.Candidates(cutIndex,l,t,r,b))
                {
                    double a=start,z=Math.Min(best,end);
                    if(cuts[id].ClipRay(ray.X,ray.Y,dx,dy,ref a,ref z) && slope.Dry(a,z,out double dry))
                        best=dry;
                }
            }
            if(best>end) return TerrainResult.Clear;
            hit=new Hit(best);
            return TerrainResult.Contact;
        }
    }
}
