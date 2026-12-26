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
            internal readonly double Time;
            internal readonly int Part;
            internal Hit(double time,int part=0)
            { Found=true; Time=time; Part=part; }

            // No pairwise tolerance. It would make this reduction depend
            // on traversal order. Rank is frozen by the caller before sweep.
            internal bool Before(in Hit other,long stableOrder,long otherStableOrder) =>
                Found && (!other.Found || Time<other.Time || Time==other.Time &&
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

        // Closest geometry at different times is not an interception. Both
        // segments must describe the same start and end simulation times.
        internal static bool Crossing(in Segment shot,in Segment other,int combinedRadius,out Hit hit)
        {
            if(combinedRadius<0) throw new ArgumentOutOfRangeException(nameof(combinedRadius));
            hit=default;
            double x=(double)shot.X-other.X,y=(double)shot.Y-other.Y,z=(double)shot.Z-other.Z;
            double tx=(double)shot.TX-other.TX,ty=(double)shot.TY-other.TY,tz=(double)shot.TZ-other.TZ;
            if(Outside(x,tx,combinedRadius) || Outside(y,ty,combinedRadius) || Outside(z,tz,combinedRadius) ||
                !Ball(x,y,z,tx,ty,tz,combinedRadius,0,1,out double first)) return false;
            hit=new Hit(first);
            return true;
        }

        private static bool Outside(double a,double b,double bound) => a>bound && b>bound || a< -bound && b< -bound;

        // A fixed-heading body translating from its captured starting pose.
        // Restrict elevation and horizontal contact to the same time interval.
        // The owner supplies actual base elevations and the occupied height.
        internal static bool Actor(in Segment shot,in RidgeBody start,int dx,int dy,
            int baseZ,int endBaseZ,int height,out Hit hit)
        {
            if(height<0) throw new ArgumentOutOfRangeException(nameof(height));
            hit=default;
            double enter=0,leave=1;
            if(!Axis((double)shot.Z-baseZ,(double)shot.TZ-endBaseZ,0,height,ref enter,ref leave)) return false;
            double tx=(double)shot.TX-dx,ty=(double)shot.TY-dy;
            for(int i=0;i<start.Parts;i++)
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
            return hit.Found;
        }

        private static void Take(ref Hit hit,double at,int part)
        {
            if(!hit.Found || at<hit.Time || at==hit.Time && part<hit.Part) hit=new Hit(at,part);
        }

        // Unsupported is distinct from a clear interval. The original
        // survey has no relief triangles. Authority for mixed terrain and
        // coast crossings must split the interval or provide those surfaces.
        internal static TerrainResult Terrain(in Segment shot,RidgeMap survey,out Hit hit)
        {
            hit=default;
            if(!survey.Relief) return TerrainResult.Unsupported;
            int l=Math.Min(shot.X,shot.TX),r=Math.Max(shot.X,shot.TX);
            int t=Math.Min(shot.Y,shot.TY),b=Math.Max(shot.Y,shot.TY);
            if(l<OriginX-survey.Margin || r>OriginX+survey.Margin || t<survey.Top || b>survey.Bottom)
                return TerrainResult.Unsupported;
            var grid=survey.ReliefSurface;
            if(Math.Min(shot.Z,shot.TZ)>grid.Maximum) return TerrainResult.Clear;
            int west=OriginX-survey.LandMargin,east=OriginX+survey.LandMargin;
            if(survey.Coastal && (t<=survey.ShelfTop || l<west || r>east))
            {
                if(b<=survey.ShelfTop || t>survey.ShelfTop && (r<west || l>east))
                    return survey.Coast!.SweepSurface(shot,l,t,r,b,out hit);
                return TerrainResult.Unsupported;
            }
            if(l<west || r>east || t<survey.ShelfTop) return TerrainResult.Unsupported;
            return Relief(shot,grid,out hit) ? TerrainResult.Contact : TerrainResult.Clear;
        }

        // Three monotone sets of triangle edges, as in ReliefClear. Each
        // candidate is an exact rational tick fraction. Advance all tied
        // edges together, including a corner crossed on the shared diagonal.
        private struct Edges
        {
            private int next;
            private readonly int denominator;
            internal Edges(int start,int change)
            {
                denominator=Math.Abs(change);
                int offset=start%Pitch;
                if(offset<0) offset+=Pitch;
                next=change<0 && offset>0 ? offset : Pitch-offset;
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

        private static bool Relief(in Segment shot,RidgeMap.ReliefGrid grid,out Hit hit)
        {
            hit=default;
            int x=shot.X-grid.Left,y=shot.Y-grid.Top,dx=shot.TX-shot.X,dy=shot.TY-shot.Y;
            int col=x/Pitch-(dx<0 && x%Pitch==0 ? 1 : 0);
            int row=y/Pitch-(dy<0 && y%Pitch==0 ? 1 : 0);
            var columns=new Edges(x,dx);
            var rows=new Edges(y,dy);
            var diagonals=new Edges(x-y,dx-dy);
            bool initial=true;
            while(true)
            {
                int n=1,d=1;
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
                if(initial && from<=0 || from*(d-n)+to*n<=0)
                {
                    hit=new Hit(from<=0 ? 0 : (double)from/(from-to));
                    return true;
                }
                if(n==d) return false;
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
        // Use the chart's existing land rows and diagonal dry faces without
        // a navigation allowance. Water is a lower bound everywhere. The
        // apron is level. Elsewhere only accept a time proved by both bounds
        // of the curved dry surface, never interpolate through its shoulder.
        internal TerrainResult SweepSurface(in Segment ray,int l,int t,int r,int b,out Hit hit)
        {
            hit=default;
            if(!InBounds(l,t) || !InBounds(r,b) || relief==null) return TerrainResult.Unsupported;
            if(ray.Z<=Grade(ray.X,ray.Y))
            {
                hit=new Hit(0);
                return TerrainResult.Contact;
            }
            double wet=ray.TZ<=Water ? (double)(ray.Z-Water)/((double)ray.Z-ray.TZ) : double.PositiveInfinity;
            if(!OpenWater(l,t,r,b))
            {
                int low=BankHeight,high=BankHeight;
                if(b>ShelfTop-MaximumNorthSlope && l<OriginX+MaximumSideEnd && r>OriginX-MaximumSideEnd)
                {
                    // DryBounds projects onto a single side of the survey.
                    if(l<OriginX && r>OriginX && (l<OriginX-SideStart || r>OriginX+SideStart))
                        return TerrainResult.Unsupported;
                    (low,high)=DryBounds(l,t,r,b);
                }
                double first=0,last=Math.Min(1,wet);
                if(Axis(ray.Z,ray.TZ,int.MinValue,high,ref first,ref last))
                {
                    double dry=double.PositiveInfinity;
                    foreach(int id in new RidgeTileRanges.Candidates(LandIndex,l,t,r,b))
                    {
                        var face=land[id];
                        double a=first,z=last;
                        if(Axis(ray.X,ray.TX,face.L,face.R,ref a,ref z) &&
                            Axis(ray.Y,ray.TY,face.T,face.B,ref a,ref z)) dry=Math.Min(dry,a);
                    }
                    if(cutIndex!=null)
                    {
                        foreach(int id in new RidgeTileRanges.Candidates(cutIndex,l,t,r,b))
                        {
                            double a=first,z=last;
                            if(cuts[id].ClipRay(ray.X,ray.Y,ray.TX-ray.X,ray.TY-ray.Y,ref a,ref z))
                                dry=Math.Min(dry,a);
                        }
                    }
                    if(dry<wet)
                    {
                        if(low!=high && ray.Z+((double)ray.TZ-ray.Z)*dry>low) return TerrainResult.Unsupported;
                        hit=new Hit(dry);
                        return TerrainResult.Contact;
                    }
                }
            }
            if(wet>1) return TerrainResult.Clear;
            hit=new Hit(wet);
            return TerrainResult.Contact;
        }
    }
}
