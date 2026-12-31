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
                FaceHit(seat,0,0,1); // the zero-heading constructor faces east for either seat
                FaceHit(seat,2000,0,1);
                FaceHit(seat,-2000,0,-1);
                FaceHit(seat,0,0,1,zero:true);
                FaceOnMove(seat);
                CrestSight(seat);
            }
            Console.WriteLine("PASS mirrored front and rear inclusive edges, side armour, instant turret fire, Guard travel, zero hull damage, movement, crest, observed elevation and level fire");
        }

        // The distances below isolate combat, facing and service rules. Find
        // those exact offsets on real steel, away from the occupied starts.
        private static (Duel Game,int Span) DeployedFieldDeck(string purpose,
            (Hull Kind,int DX,int DY)[] stands,RidgeConfig? rules=null,bool solo=false,RidgeMap? occupiedSurvey=null)
        {
            bool Suitable(RidgeMap map,int span)
            {
                if(!map.Open(span)) return false;
                int x=map.SpanX(span), y=map.SpanY(span);
                var deck=map.Spans[span];
                for(int i=0;i<stands.Length;i++)
                {
                    var stand=stands[i];
                    int px=x+stand.DX, py=y+stand.DY, wall=map.Scale.Wall(stand.Kind);
                    if(!deck.Supports(px,py,wall,wall) || !RidgeConvoy.Fits(map,stand.Kind,px,py))
                        return false;
                    for(int j=0;j<i;j++)
                        if(!map.FireLine(px,py,x+stands[j].DX,y+stands[j].DY) ||
                            !map.FireLine(x+stands[j].DX,y+stands[j].DY,px,py)) return false;
                }
                return true;
            }

            int FindSpan(RidgeMap map) =>
                Enumerable.Range(0,map.PublicCount).FirstOrDefault(i=>Suitable(map,i),-1);
            var game=occupiedSurvey==null ? DeployedMatch(rules,solo) :
                CrossingMatch(occupiedSurvey,rules??RidgeConfig.Standard,solo);
            var terrain=game.View(0).Layout;
            int selected=FindSpan(terrain);
            if(selected<0 && occupiedSurvey==null)
            {
                var survey=PassageBoard(m=>FindSpan(m)>=0,purpose);
                game=CrossingMatch(survey,rules??RidgeConfig.Standard,solo);
                terrain=game.View(0).Layout;
                selected=FindSpan(terrain);
            }
            Require(selected>=0 && game.Deployment!=null &&
                stands.All(p=>game.OpenProjectStand(p.Kind,terrain.SpanX(selected)+p.DX,terrain.SpanY(selected)+p.DY)),
                $"No occupied-map support for {purpose} on {terrain.Code}");
            return (game,selected);
        }

        private static int FieldDeckActor(Duel game,int seat,Hull kind,int span,int dx,int dy=0,bool ore=false)
        {
            var map=game.View(seat).Layout;
            Require(game.OpenProjectStand(kind,map.SpanX(span)+dx,map.SpanY(span)+dy),
                $"Blocked {kind} stand on {map.Code} deck {span} at {dx}/{dy}");
            return game.SpanFixture(seat,kind,span,dx,dy,ore);
        }

        private static void FaceHit(int seat,int dx,int dy,int sector,bool zero=false)
        {
            var rules=zero ? Preset((GridField("Patrol.damage"),1),(GridField("guardVsHeavy"),50),
                (GridField("frontalGuard"),60)) : RidgeConfig.Standard;
            int dir=dx==0 && dy==0 ? 1 : seat==0 ? 1 : -1, other=1-seat;
            var (d,span)=DeployedFieldDeck("armour and return fire",new[]
                { (Hull.Heavy,0,0), (Hull.Patrol,dir*6000,0) },rules);
            int h=FieldDeckActor(d,seat,Hull.Heavy,span,0);
            int g=FieldDeckActor(d,other,Hull.Patrol,span,dir*6000);
            var initial=Actor(d,seat,h);
            int guardHP=Actor(d,other,g).Health;
            if(dx!=0 || dy!=0) Order(d,seat,Maneuver.Face,h,initial.X+dir*dx,initial.Y+dy);
            // A turret aiming back at the shooter must not spin the hull.
            Order(d,seat,Maneuver.Attack,h,g);
            Order(d,other,Maneuver.Attack,g,h);
            d.Step();
            int raw=d.Config.Shot(Hull.Patrol,Hull.Heavy,d.Config.Damage(Hull.Patrol));
            int pct=100+(sector>0 ? -d.Config[GridField("frontalGuard")] :
                sector<0 ? d.Config[GridField("flankExposure")] : 0);
            int expected=(raw*pct+50)/100;
            int instant=d.Config.Shot(Hull.Heavy,Hull.Patrol,d.Config.Damage(Hull.Heavy));
            int launch=d.Tick;
            foreach(int view in new[]{seat,other})
            {
                var v=ShelterPacket(d,view);
                Require(v.Events.Count(e=>e.Tick==launch && e.Source==h && e.Target==g &&
                    e.Phase==RidgeEventPhase.Instant && e.Damage==instant)==1 &&
                    v.Units.Single(c=>c.Id==g).Health==guardHP-instant &&
                    v.Units.Single(c=>c.Id==h).Health==initial.Health,
                    "Heavy return or Guard launch damage mismatch");
            }
            var hit=CompleteGuardStrike(d,other,g,h);
            Require((sector==0 || (sector>0?expected<raw:expected>raw)) && (expected==0)==zero &&
                hit.Tick>launch && hit.Damage==expected && !hit.Lethal &&
                hit.Outcome==(zero ? RidgeImpactOutcome.ZeroHull : RidgeImpactOutcome.Hull) &&
                Actor(d,seat,h).Health==initial.Health-expected,
                $"Armour seat {seat} {dx}/{dy} sector {sector}: expected {expected}, lost {initial.Health-Actor(d,seat,h).Health}");
            foreach(int view in new[]{seat,other})
            {
                var v=ShelterPacket(d,view);
                Require(GuardTrace(v,g,h).Equals(hit) && v.Units.Single(c=>c.Id==h).Health==initial.Health-expected,
                    "Guard travel, impact or HP mismatch");
            }
        }

        private static void FaceOnMove(int seat)
        {
            int dir=seat==0?1:-1;
            var (d,span)=DeployedFieldDeck("march and face",new[]
                { (Hull.Heavy,0,0), (Hull.Heavy,dir*2000,0), (Hull.Patrol,dir*6000,0) });
            int h=FieldDeckActor(d,seat,Hull.Heavy,span,0);
            int g=FieldDeckActor(d,1-seat,Hull.Patrol,span,dir*6000);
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
            int expected=(raw*(100-d.Config[GridField("frontalGuard")])+50)/100;
            Require(Actor(d,seat,h).Health==p.Health,"Moving armour took damage before contact");
            var hit=CompleteGuardStrike(d,1-seat,g,h);
            Require(hit.Damage==expected && Actor(d,seat,h).Health==p.Health-expected,
                "Motion did not turn the armour towards travel");
        }

        private static void CrestSight(int seat)
        {
            var d=DeployedMatch();
            var map=d.View(seat).Layout;
            int dir=seat==0?-1:1;
            // On a survey row the terrain is linear between consecutive
            // knots. Compare each knot to the chord in integer millimetres
            // times the number of intervals. No query of FireLine selects
            // its own positive, tangent or over-crest test.
            const int pitch=RidgeMap.ReliefPitch, eye=600;
            var grid=map.ReliefSurface;
            (int High,int Low,int Y) Line(int span,int? crest=null)
            {
                int count=span/pitch;
                Require(span%pitch==0,"Crest spacing must end at a survey knot");
                int outer=dir<0 ? grid.Left : grid.Right;
                for(int y=grid.Bottom-pitch;y>map.ShelfTop;y-=pitch)
                for(int x=outer-dir*pitch;(x-OriginX)*dir>span;x-=dir*pitch)
                {
                    int tx=x-dir*span,a=map.Grade(x,y),b=map.Grade(tx,y);
                    if(Math.Min(a,b)<=RidgeCoast.Water || (crest==null && a-b<FirstRise)) continue;
                    int peak=int.MinValue;
                    for(int i=1;i<count;i++)
                        peak=Math.Max(peak,(map.Grade(x-i*dir*pitch,y)-a)*count-(b-a)*i);
                    // A null crest requests a walkable downhill observation lane.
                    if(crest==null ? peak>=eye*count : peak<=0 || Math.Sign(peak-eye*count)!=crest) continue;
                    if(!map.Clear(x,y,tx,y) || !map.Visible(x,y,tx,y) ||
                        !map.WoodlandSight(x,y,tx,y) || !map.WoodlandSight(tx,y,x,y)) continue;
                    if(crest==null && (!d.OpenProjectStand(Hull.Patrol,x,y) || !d.OpenProjectStand(Hull.Patrol,tx,y) ||
                        !map.SupportsTravel(Hull.Patrol,x,y,tx,y))) continue;
                    return (x,tx,y);
                }
                throw new InvalidOperationException($"Missing {(crest==null ? "slope" : "crest "+crest)} control at {span} mm for seat {seat} on {map.Code}");
            }
            foreach(var (span,kind) in new[]{(20000,-1),(24000,0),(30000,1)})
            {
                var (x,tx,y)=Line(span,kind);
                Require(map.FireLine(x,y,tx,y)==(kind<0) && map.FireLine(tx,y,x,y)==(kind<0),
                    $"600 mm ray on {map.Code}, {x} to {tx} at {y}, crest class {kind}");
            }
            int hi=Own(d,seat,Hull.Patrol).Id, lo=Own(d,1-seat,Hull.Patrol).Id;
            var slope=Line(20000);
            Require(d.OpenForStage(hi,slope.High,slope.Y) && d.OpenForStage(lo,slope.Low,slope.Y),
                $"Occupied observer stand on {map.Code}");
            d.SetObserverFixture(hi,(slope.High,slope.Y));
            d.SetObserverFixture(lo,(slope.Low,slope.Y));
            Order(d,seat,Maneuver.Stance,hi,(int)FirePolicy.Hold);
            Order(d,1-seat,Maneuver.Stance,lo,(int)FirePolicy.Hold);
            d.Step();
            Require(d.Config.Fog && d.Config.Sight(Hull.Patrol)<20000 && d.Config.Range(Hull.Patrol)<20000 &&
                ShelterPacket(d,seat).Units.Any(c=>c.Id==lo) && !ShelterPacket(d,1-seat).Units.Any(c=>c.Id==hi) &&
                !d.Apply(1-seat,new Directive(Maneuver.Attack,lo,hi)),
                $"Seat {seat} failed asymmetric observation at a legal 20 m slope transect");
            Order(d,seat,Maneuver.Attack,hi,lo);
            d.Step();
            Require(d.View(seat).Events.Length==0 && (slope.High-Actor(d,seat,hi).X)*dir>0,
                "An uphill sight advantage must start an approach without granting weapon range");
        }
    }
}
