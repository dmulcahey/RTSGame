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
        internal int Speed => speed;

        // A Guard fires along a straight, unguided path. A round leaves play at
        // the edge of the survey or the horizontal firing envelope. Give
        // very steep missed shots at most one diameter of that envelope
        // in 3D travel. A steeper bore cannot acquire an unlimited tail.
        private static long Travel(int reach) => 2L*reach;
        // The permitted horizontal station range can admit a point above
        // the 3D travel envelope. The round starts at the fitted muzzle.
        internal bool AimInTravel(int reach,int x,int y,int z)
        {
            long dx=(long)x-Ray.X,dy=(long)y-Ray.Y,dz=(long)z-Ray.Z,limit=Travel(reach);
            return Math.Abs(dz)<=limit && dx*dx+dy*dy+dz*dz<=limit*limit;
        }

        internal static int LongestLife => checked((int)((Travel(RidgeConfig.MaximumGuardReach)*
            Duel.Rate+Duel.GuardProjectileSpeed.Min-1)/Duel.GuardProjectileSpeed.Min));

        internal static bool TryGuard(RidgeMap map,int x,int y,int reach,int speed,
            in Segment bore,out RidgeFlightPath path)
        {
            if(!TryPlan(map,x,y,reach,speed,bore,out path)) return false;
            var ray=path.Ray;
            long distance=Travel(reach);
            if(path.scaledLength<=distance*Duel.Rate) return true;
            double part=distance*Duel.Rate/path.scaledLength;
            // Shorten towards the muzzle on all three axes. The old aim
            // point is no longer authoritative once the round is travelling.
            int tx=ray.X+(int)((ray.TX-ray.X)*part);
            int ty=ray.Y+(int)((ray.TY-ray.Y)*part);
            int tz=ray.Z+(int)(((double)ray.TZ-ray.Z)*part);
            var clipped=new Segment(ray.X,ray.Y,ray.Z,tx,ty,tz);
            return FromRay(map,x,y,reach,speed,clipped,out path);
        }

        private static bool FromRay(RidgeMap map,int x,int y,int reach,int speed,
            in Segment ray,out RidgeFlightPath path)
        {
            path=default;
            if(!Inside(map,x,y) || !Inside(map,ray.X,ray.Y) ||
                !Inside(map,ray.TX,ray.TY) || reach<=0 || reach>RidgeConfig.MaximumGuardReach ||
                !Duel.GuardProjectileSpeed.Accepts(speed)) return false;
            long radius=(long)reach*reach,run=Travel(reach);
            long ax=ray.X-x,ay=ray.Y-y,bx=ray.TX-x,by=ray.TY-y;
            long dx=bx-ax,dy=by-ay,dz=(long)ray.TZ-ray.Z;
            if(ax*ax+ay*ay>=radius || bx*bx+by*by>radius ||
                Math.Abs(dz)>run || dx*dx+dy*dy+dz*dz>run*run ||
                dx==0 && dy==0) return false;
            // TryPlan rounds toward the station if the nearest integer
            // lies outside range. Each horizontal axis can lose <1 mm.
            // A very steep shot can instead be shortened toward the muzzle
            // on all three axes. No other interior endpoint is a live ray.
            bool edge=dx<=0 && ray.TX<=OriginX-map.Margin+1 ||
                dx>=0 && ray.TX>=OriginX+map.Margin-1 ||
                dy<=0 && ray.TY<=map.Top+1 || dy>=0 && ray.TY>=map.Bottom-1;
            if(!edge && Math.Sqrt(bx*bx+by*by)+Math.Sqrt(2)<reach &&
                Math.Sqrt(dx*dx+dy*dy+dz*dz)+Math.Sqrt(3)<run) return false;
            path=new RidgeFlightPath(ray,speed);
            return true;
        }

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
            if(speed<=0 || reach<=0 || !Inside(map,x,y) ||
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

        internal static bool Inside(RidgeMap map,int x,int y) =>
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
