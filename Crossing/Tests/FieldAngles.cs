#nullable enable
using System;
using System.Linq;
using static Crossing.RidgeLayout;

namespace Crossing
{
    public static partial class DuelChecks
    {
        // Reuse the engineering fixture to isolate armour on a clear, level
        // deck. Only public orders change aim. Compare actual damage from
        // both wire views with the quoted guard counter and one final rounding.
        internal static void FieldAngles()
        {
            for(int seat=0;seat<RidgeCapacity.PairedSeats;seat++)
            {
                foreach(int side in new[]{-1,1})
                {
                    FaceHit(seat, 2000, side*2000, 1); // included 45 degree boundary
                    FaceHit(seat, 1999, side*2000, 0);
                    FaceHit(seat,-1999, side*2000, 0);
                    FaceHit(seat,-2000, side*2000,-1);
                }
                FaceHit(seat,0,0,1); // default points towards the opposing bank
                FaceHit(seat,-2000,0,-1);
                FaceOnMove(seat);
                CrestSight(seat);
            }
            Console.WriteLine("PASS mirrored front and rear inclusive edges, side armour, turret independence, movement, crest, observed elevation and level fire");
        }

        private static void FaceHit(int seat,int dx,int dy,int sector)
        {
            var d=Match();
            int dir=seat==0?1:-1, other=1-seat;
            int h=d.SpanFixture(seat,Hull.Heavy,0,0);
            int g=d.SpanFixture(other,Hull.Patrol,0,dir*6000);
            var initial=Actor(d,seat,h);
            if(dx!=0 || dy!=0) Order(d,seat,Maneuver.Face,h,initial.X+dir*dx,initial.Y+dy);
            // A turret aiming back at the shooter must not spin the hull.
            Order(d,seat,Maneuver.Attack,h,g);
            Order(d,other,Maneuver.Attack,g,h);
            d.Step();
            int raw=d.Config.Shot(Hull.Patrol,Hull.Heavy,d.Config.Damage(Hull.Patrol));
            int pct=100+(sector>0 ? -d.Config[GridField("frontalGuard")] :
                sector<0 ? d.Config[GridField("flankExposure")] : 0);
            int expected=Math.Max(1,(raw*pct+50)/100);
            Require((sector==0 || (sector>0?expected<raw:expected>raw)) && Actor(d,seat,h).Health==initial.Health-expected,
                $"Armour seat {seat} {dx}/{dy} sector {sector}: expected {expected}, lost {initial.Health-Actor(d,seat,h).Health}");
            foreach(int view in new[]{seat,other})
            {
                var v=ShelterPacket(d,view);
                Require(v.Events.Count(e=>e.Source==g && e.Target==h && e.Damage==expected)==1 &&
                    v.Events.Any(e=>e.Source==h && e.Target==g) &&
                    v.Units.Single(c=>c.Id==h).Health==initial.Health-expected,"Shot, HP or turret mismatch");
            }
        }

        private static void FaceOnMove(int seat)
        {
            var d=Match();
            int dir=seat==0?1:-1;
            int h=d.SpanFixture(seat,Hull.Heavy,0,0);
            int g=d.SpanFixture(1-seat,Hull.Patrol,0,dir*6000);
            var p=Actor(d,seat,h);
            var back=new Directive(Maneuver.Face,h,p.X-2000*dir,p.Y);
            Require(!d.Apply(1-seat,back) && !d.Apply(seat,new Directive(Maneuver.Face,h,p.X+dir*999,p.Y)) &&
                !d.Apply(1-seat,new Directive(Maneuver.Face,g,p.X,p.Y)) && d.Apply(seat,back),
                "Wrong owner, hull or aim threshold on Face");
            March(d,seat,h,(p.X+dir*2000,p.Y));
            d.Step();
            var u=Actor(d,seat,h);
            Require((u.X-p.X)*dir>0 && !d.Apply(seat,back),"Parked-only facing interrupted a march");
            Order(d,seat,Maneuver.Stop,h);
            Order(d,1-seat,Maneuver.Attack,g,h);
            d.Step();
            int raw=d.Config.Shot(Hull.Patrol,Hull.Heavy,d.Config.Damage(Hull.Patrol));
            Require(Actor(d,seat,h).Health==p.Health-(raw*(100-d.Config[GridField("frontalGuard")])+50)/100,
                "Motion did not turn the armour towards travel");
        }

        private static void CrestSight(int seat)
        {
            var d=Match();
            var map=d.View(seat).Layout;
            int dir=seat==0?-1:1;
            int X(int metres)=>OriginX+dir*metres*1000;
            // Find a clear transect on each bank. Keep height predictions
            // independent of the implementation of the new ray test.
            int Line(int near,int far) =>
                Enumerable.Range(0,(MaxY-MinY)/1000+1).Select(i=>MinY+1000*i)
                    .First(y=>map.Clear(X(near),y,X(far),y) && map.Visible(X(near),y,X(far),y));
            int row=Line(162,194);
            Require(map.FireLine(X(164),row,X(184),row) && map.FireLine(X(184),row,X(164),row) &&
                !map.FireLine(X(164),row,X(194),row) && !map.FireLine(X(194),row,X(164),row) &&
                !map.FireLine(X(162),row,X(186),row) && !map.FireLine(X(186),row,X(162),row),
                "600 mm sight ray must clear a short lip and stop at a tangent or a higher crest");
            int hi=Own(d,seat,Hull.Patrol).Id, lo=Own(d,1-seat,Hull.Patrol).Id;
            int y=Line(129,149);
            d.SetObserverFixture(hi,(X(149),y));
            d.SetObserverFixture(lo,(X(129),y));
            Order(d,seat,Maneuver.Stance,hi,(int)FirePolicy.Hold);
            Order(d,1-seat,Maneuver.Stance,lo,(int)FirePolicy.Hold);
            d.Step();
            Require(d.Config.Fog && d.Config.Sight(Hull.Patrol)<20000 && d.Config.Range(Hull.Patrol)<20000 &&
                ShelterPacket(d,seat).Units.Any(c=>c.Id==lo) && !ShelterPacket(d,1-seat).Units.Any(c=>c.Id==hi) &&
                !d.Apply(1-seat,new Directive(Maneuver.Attack,lo,hi)),
                $"Seat {seat} failed asymmetric observation at a legal 20 m slope transect");
            Order(d,seat,Maneuver.Attack,hi,lo);
            d.Step();
            Require(d.View(seat).Events.Length==0 && (X(149)-Actor(d,seat,hi).X)*dir>0,
                "An uphill sight advantage must start an approach without granting weapon range");
        }
    }
}
