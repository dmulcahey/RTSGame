#nullable enable
using System;
using static Crossing.RidgeFlightSweep;
using static Crossing.RidgeLayout;

namespace Crossing
{
    public static partial class DuelChecks
    {
        // Check the ray contract separately from roster admission and hit
        // reduction. A captured launch must not home after a target departs.
        // Revisit these staged distances when the constant-speed rule changes.
        internal static void FlightPath()
        {
            var prior=RidgeMap.Generate(68231,false).WithFrontier(true,true).WithCoast().WithBights();
            var map=prior.WithRelief().AtScale().WithSites(Array.Empty<RidgeSite>());
            const int x=OriginX,y=SouthY-2000,z=3000;
            const int step=2000,speed=Duel.Rate*step;
            static void Require(bool ok,string message)
            {
                if(!ok) throw new InvalidOperationException(message);
            }
            var bore=new RidgeFlightSweep.Segment(x+500,y,z,x+3000,y,z);
            Require(RidgeFlightPath.TryPlan(map,x,y,7000,speed,bore,out var path),"Legal path");
            Require(path.Steps==4 && path.Ray.TX==x+7000 && path.Ray.TY==y &&
                !path.Interval(0,out _,out _) && !path.Interval(5,out _,out _),"No early or repeated flight");
            for(int i=1;i<=4;i++)
            {
                Require(path.Interval(i,out var span,out double live) && span.X==x+500+(i-1)*step &&
                    span.TX==x+Math.Min(7000,500+i*step) && span.Y==span.TY && span.Z==span.TZ &&
                    live==(i==4 ? .25 : 1),"Full speed then partial expiry");
            }
            // Target point is 3 m from the station. Range and aim have separate
            // origins, so a departing target cannot shorten the last step.
            Require(RidgeFlightPath.TryPlan(map,x,y,4500,speed,bore,out var integral) &&
                integral.Steps==2 && integral.Interval(2,out var end,out double last) &&
                last==1 && end.TX==x+4500,"No extra tick at exact expiry");
            // Probe every integral remainder after four whole strides.
            // The earlier end is the actual survey clip, not the requested
            // budget or the incidental rounded displacement of a diagonal.
            const int prefix=4*step;
            for(int k=1;k<step;k++)
            {
                int start=x+map.Margin-prefix-k;
                var toward=new RidgeFlightSweep.Segment(start,y,z,start+step,y,z);
                Require(RidgeFlightPath.TryPlan(map,start,y,prefix+step,speed,toward,out var clip) &&
                    clip.Steps==5 && clip.Interval(5,out var part,out double duration) &&
                    part.X==start+prefix && part.TX==x+map.Margin &&
                    duration==(double)k/step,"Exact clipped final stride "+k);
            }
            // 8040 mm at 60 m/s leaves exactly 2 mm of a staged 100 mm
            // Scout stride. Subtracting rounded tick counts loses the touch.
            var scout=RidgeScale.For(Side.Custodians,Hull.Scout);
            var towardScout=new RidgeFlightSweep.Segment(0,-8040,50,0,-4000,50);
            Require(RidgeFlightPath.TryPlan(map,0,-8040,8040,speed,towardScout,out var shortTail),
                "Scout contact ray");
            Require(shortTail.Interval(5,out var leg,out double active) && leg.Y==-40 && leg.TY==0 &&
                active==40d/step,"Scout contact lifetime");
            for(int gap=1;gap<=3;gap++)
            {
                var body=new RidgeBody(new RidgeSite(0,0,Hull.Scout,0,scout.HalfY+gap,
                    scout.HalfX,scout.HalfY,0,true,map.Scale));
                bool contact=RidgeFlightSweep.Actor(leg,body,0,-100,0,0,scout.Height,out var near,active);
                Require(contact==(gap<=2) && (!contact || (near.Time==1)==(gap==2)),
                    "Scout edge at terminal motion "+gap);
            }
            var diagonal=new RidgeFlightSweep.Segment(x,y,z,x+3000,y+4000,z);
            Require(RidgeFlightPath.TryPlan(map,x,y,5000,speed,diagonal,out var tie) &&
                tie.Steps==3 && tie.Interval(3,out var tail,out last) &&
                last==.5 && tail.X==x+2400 && tail.Y==y+3200 &&
                tail.TX==diagonal.TX && tail.TY==diagonal.TY,"Exact hypotenuse");
            var climb=new RidgeFlightSweep.Segment(x,y,z,x+3000,y,z+4000);
            Require(RidgeFlightPath.TryPlan(map,x,y,3000,speed,climb,out var raised) &&
                raised.Steps==3 && raised.Interval(1,out var first,out _) &&
                first.TX==x+1200 && first.TZ==z+1600,"Speed must follow 3D ray");
            int edge=x+map.Margin;
            var away=new RidgeFlightSweep.Segment(edge-500,y,z,edge-100,y,z);
            Require(RidgeFlightPath.TryPlan(map,edge-750,y,3000,speed,away,out var clipped) &&
                clipped.Ray.TX==edge && clipped.Steps==1 &&
                clipped.Interval(1,out _,out last) && last==.25,"Survey clipping");
            Require(!RidgeFlightPath.TryPlan(prior,x,y,7000,speed,bore,out _) &&
                !RidgeFlightPath.TryPlan(map,x,y,0,speed,bore,out _) &&
                !RidgeFlightPath.TryPlan(map,x,y,7000,0,bore,out _) &&
                !RidgeFlightPath.TryPlan(map,x,y,2999,speed,bore,out _) &&
                !RidgeFlightPath.TryPlan(map,x,y,7000,speed,new RidgeFlightSweep.Segment(x,y,z,x,y,z+1),out _) &&
                !RidgeFlightPath.TryPlan(map,edge-1,y,7000,speed,new RidgeFlightSweep.Segment(edge,y,z,edge+1,y,z),out _) &&
                !default(RidgeFlightPath).Interval(1,out _,out _),"Invalid trajectories");
            // Independent translation, reflection and distance checks use
            // the speed model, without using the clipping root a second time.
            int n=0;
            for(int dx=-100;dx<=100;dx+=5)
            for(int dy=-100;dy<=100;dy+=5)
            {
                if(dx==0 && dy==0) continue;
                int rise=(dx+dy)/10;
                var a=new RidgeFlightSweep.Segment(x+dx,y+dy,z,x+3*dx,y+3*dy,z+rise);
                var b=new RidgeFlightSweep.Segment(x-dx,y-dy,z,x-3*dx,y-3*dy,z+rise);
                const int radius=7103;
                Require(RidgeFlightPath.TryPlan(map,x,y,radius,speed,a,out var u),"Octant");
                Require(RidgeFlightPath.TryPlan(map,x,y,radius,speed,b,out var v),"Reflected octant");
                double run=Math.Sqrt((double)(u.Ray.TX-x)*(u.Ray.TX-x)+(double)(u.Ray.TY-y)*(u.Ray.TY-y));
                Require(u.Steps==v.Steps && run<=radius && run>=radius-Math.Sqrt(2) &&
                    u.Ray.TX+v.Ray.TX==2*x && u.Ray.TY+v.Ray.TY==2*y &&
                    u.Ray.TZ==v.Ray.TZ,"No asymmetric extension or off-disc endpoint");
                int px=a.X,py=a.Y,pz=a.Z;
                for(int j=1;j<=u.Steps;j++)
                {
                    Require(u.Interval(j,out var piece,out double duration) && piece.X==px &&
                        piece.Y==py && piece.Z==pz && duration>0 && duration<=1,"Unbroken travel");
                    double rx=piece.TX-piece.X,ry=piece.TY-piece.Y,rz=piece.TZ-piece.Z;
                    Require(Math.Abs(Math.Sqrt(rx*rx+ry*ry+rz*rz)-step*duration)<=Math.Sqrt(3),"Endpoint quantization");
                    px=piece.TX;py=piece.TY;pz=piece.TZ;
                }
                Require(px==u.Ray.TX && py==u.Ray.TY && pz==u.Ray.TZ,"Terminal point");
                n++;
            }
            Console.WriteLine($"PASS {n} reflected 3D rays, speed, full and partial expiry, range and survey clip");
        }
    }
}
