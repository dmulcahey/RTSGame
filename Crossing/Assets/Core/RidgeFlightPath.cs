#nullable enable
using System;
using static Crossing.RidgeFlightSweep;
using static Crossing.RidgeLayout;

namespace Crossing
{
    // A Patrol round is unguided. Its bore is resolved once at launch. Range
    // is horizontal from the firing station, speed is along the 3D path.
    // Both are fixed for the shot, including during a live rules change.
    internal readonly struct RidgeFlightPath
    {
        internal readonly Segment Ray;
        internal readonly int Steps;
        private readonly int speed;
        private readonly double scaledLength;

        private RidgeFlightPath(in Segment ray,int speed)
        {
            Ray=ray;
            double dx=ray.TX-ray.X,dy=ray.TY-ray.Y,dz=(double)ray.TZ-ray.Z;
            // Use the clipped, quantized ray for every interval. Keep
            // length times ticks/s until subtracting the full strides.
            this.speed=speed;
            scaledLength=Math.Sqrt(dx*dx+dy*dy+dz*dz)*Duel.Rate;
            Steps=checked((int)Math.Ceiling(scaledLength/speed));
        }

        // Continue through a vacated aim point to the first of maximum
        // reach or the survey edge. Clipping cannot extend a legal shot.
        internal static bool TryPlan(RidgeMap map,int x,int y,int reach,int speed,
            in Segment bore,out RidgeFlightPath path)
        {
            path=default;
            if(speed<=0 || reach<=0 || !map.Relief || !Inside(map,x,y) ||
                !Inside(map,bore.X,bore.Y) || !Inside(map,bore.TX,bore.TY)) return false;
            long limit=(long)reach*reach;
            long mx=bore.X-x,my=bore.Y-y,ax=bore.TX-x,ay=bore.TY-y;
            long remaining=limit-mx*mx-my*my;
            if(remaining<=0 || ax*ax+ay*ay>limit) return false;
            int dx=bore.TX-bore.X,dy=bore.TY-bore.Y;
            long flat=(long)dx*dx+(long)dy*dy;
            if(flat==0) return false;
            long dot=mx*dx+my*dy;
            // Opposite signs of the two roots follow from remaining>0.
            // Use the conjugate when the forward root is close to zero.
            double root=Math.Sqrt((double)dot*dot+(double)flat*remaining);
            double end=dot>=0 ? remaining/(root+dot) : (root-dot)/flat;
            if(dx!=0) end=Math.Min(end,(double)(OriginX+(dx>0 ? map.Margin : -map.Margin)-bore.X)/dx);
            if(dy!=0) end=Math.Min(end,(double)((dy>0 ? map.Bottom : map.Top)-bore.Y)/dy);
            // The validated aim is in the closed disc. A rounded endpoint
            // must not shorten to the near side of an exact boundary hit.
            end=Math.Max(1,end);
            int tx=checked(x+(int)Math.Round(mx+dx*end));
            int ty=checked(y+(int)Math.Round(my+dy*end));
            // Round toward the centre on axes that would exceed the disc.
            // Keep an exact on-boundary aim even on a diagonal.
            long u=tx-x,v=ty-y;
            if(u*u+v*v>limit)
            {
                tx=x+(int)(mx+dx*end);
                ty=y+(int)(my+dy*end);
            }
            double z=bore.Z+((double)bore.TZ-bore.Z)*end;
            if(z<int.MinValue || z>int.MaxValue || tx==bore.X && ty==bore.Y) return false;
            path=new RidgeFlightPath(new Segment(bore.X,bore.Y,bore.Z,tx,ty,(int)Math.Round(z)),speed);
            return true;
        }

        private static bool Inside(RidgeMap map,int x,int y) =>
            x>=OriginX-map.Margin && x<=OriginX+map.Margin && y>=map.Top && y<=map.Bottom;

        // Age one is the first travel phase AFTER the launch. Compute both
        // endpoints from the original wire coordinates, never an accumulated
        // delta. Partial expiry shortens the moving-actor and interception
        // clock as well as the round's displacement.
        internal bool Interval(int age,out Segment step,out double duration)
        {
            if(age<=0 || age>Steps)
            {
                step=default; duration=0; return false;
            }
            double used=(double)(age-1)*speed;
            duration=age==Steps ? (scaledLength-used)/speed : 1;
            double a=used/scaledLength,b=age==Steps ? 1 : (used+speed)/scaledLength;
            step=new Segment(At(Ray.X,Ray.TX,a),At(Ray.Y,Ray.TY,a),At(Ray.Z,Ray.TZ,a),
                At(Ray.X,Ray.TX,b),At(Ray.Y,Ray.TY,b),At(Ray.Z,Ray.TZ,b));
            return true;
        }

        internal static int At(int start,int end,double t) =>
            checked((int)Math.Round(start+((double)end-start)*t));
    }
}
