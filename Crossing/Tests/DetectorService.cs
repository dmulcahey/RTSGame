#nullable enable
using System;
using System.Linq;

namespace Crossing
{
    public sealed partial class Duel
    {
        internal const int EdgeMarch=2000;

        // Choose a real wooded face before staging any actor. Keep the
        // outward X bearing also used by ReplayCause and every range probe.
        internal (int Hidden,int Emitter,int Eye,int Guard) WatchEdge(int seat)
        {
            using var edit = new Scenario.Edit(this);
            int dir = seat == 0 ? -1 : 1;
            const int lateral=3000, gun=8000;
            int lip=ScreenDistance(Hull.Scout,Config.EdgeDepth/2);
            int scan=Config.ScanRadius,close=Config.CloseDetect,jam=Config.JamRadius;
            var map=CurrentPassages;
            bool Open(int owner,Hull kind,(int X,int Y) p) =>
                !layout.Blocked(p.X,p.Y) && RidgeOpen(new Unit(0,owner,kind,p.X,p.Y,sides[owner]),p.X,p.Y);
            bool Clear((int X,int Y) a,(int X,int Y) b) => map.FireLine(a.X,a.Y,b.X,b.Y);
            bool March(int owner,(int X,int Y) a,(int X,int Y) b) => Open(owner,Hull.Scout,b) &&
                RidgeConvoy.Clear(map,Hull.Scout,a.X,a.Y,b.X,b.Y);
            bool Supports(WoodlandFace face)
            {
                var t=face.At(lip);
                var j=face.At(lip,lateral);
                var eye=face.At(lip+scan);
                var guard=face.At(lip+gun);
                bool Wood((int X,int Y) p) => Open(seat,Hull.Scout,p) &&
                    map.WoodedEdge(Config.EdgeDepth,p.X,p.Y,id=>FeatureHealth(id)>0)==face.Id;
                bool Scan(int range) => Open(1-seat,Hull.Scout,face.At(lip+range)) && Clear(face.At(lip+range),t);
                bool Jam(int range) => Open(seat,Hull.Scout,face.At(lip+scan+range)) && Clear(face.At(lip+scan+range),eye);
                return Wood(t) && Wood(j) && Clear(t,j) && Open(1-seat,Hull.Patrol,guard) && Clear(guard,t) &&
                    Scan(scan+1) && Scan(scan) && Scan(close+1) && Scan(close) && Clear(j,eye) &&
                    Jam(jam+1) && Jam(jam) && March(seat,j,face.At(lip+EdgeMarch,lateral)) &&
                    March(1-seat,eye,face.At(lip+scan-EdgeMarch));
            }
            // The few fixed cover plots need not have a clear approach
            // extending past the detector's far jam limit. Walk the real
            // component faces instead of the stand's enclosing rectangle.
            WoodlandFace FindLane()
            {
                for(int i=0;i<map.GroveCount;i++)
                {
                    int id=RidgeFeature.Grove(seat,i);
                    if(!HasFeature(id) || FeatureHealth(id)<=0) continue;
                    foreach(var p in map.GroveBodies(seat,i))
                    for(int dy=-p.Depth;dy<=p.Depth;dy+=RidgeMap.ReliefPitch/8)
                    for(int side=1;side>=-1;side-=2)
                    {
                        var face=new WoodlandFace(id,p.X+dir*p.Width,p.Y+dy,dir,side,false);
                        if(Supports(face)) return face;
                    }
                }
                throw new InvalidOperationException($"No clear detector edge on {map.Code} bank {seat}.");
            }
            var lane=FindLane();
            return (RidgeAdd(seat,Hull.Scout,lane.At(lip)).Id,RidgeAdd(seat,Hull.Scout,lane.At(lip,lateral)).Id,
                RidgeAdd(1-seat,Hull.Scout,lane.At(lip+scan+1)).Id,RidgeAdd(1-seat,Hull.Patrol,lane.At(lip+gun)).Id);
        }
    }

    public static partial class DuelChecks
    {
        internal static void DetectorService()
        {
            foreach (int home in new[]{0,1})
            {
                var d=Match();
                int rival=1-home, dir=home==0?-1:1;
                var (target,emitter,eye,guard)=d.WatchEdge(home);
                var t=Actor(d,home,target);
                var j=Actor(d,home,emitter);
                bool Seen(int id)=>ShelterPacket(d,rival).Units.Any(c=>c.Id==id);
                void EyeAt(int range)=>d.SetObserverFixture(eye,(t.X+dir*range,t.Y));
                var shoot=new Directive(Maneuver.Attack,guard,target);
                Require(t.Concealed && j.Concealed && !Seen(target) && !Seen(emitter) &&
                    !d.Apply(rival,shoot),"Scout leaked one millimetre beyond scan range");
                Require(!d.Apply(rival,new Directive(Maneuver.Signal,emitter,1)) &&
                    !d.Apply(home,new Directive(Maneuver.Signal,emitter,2)) &&
                    !d.Apply(rival,new Directive(Maneuver.Signal,guard,1)), "Unauthorized signal");
                EyeAt(d.Config.ScanRadius);
                Require(Seen(target) && !Seen(emitter),"Stationary detector boundary or off-axis target");
                Order(d,rival,Maneuver.Stance,guard,(int)FirePolicy.Hold);
                Require(d.Apply(rival,shoot) && Actor(d,rival,guard).AttackId==target,"Visible target refused");
                Order(d,home,Maneuver.Signal,emitter,1);
                var owner=ShelterPacket(d,home).Units.Single(c=>c.Id==emitter);
                Require(owner.Jamming && !owner.Concealed && Seen(emitter) && !Seen(target) &&
                    Actor(d,rival,guard).AttackId!=target && !d.Apply(rival,shoot),
                    "Signal failed to expose emitter, cancel lock or hide the second scout");
                d.Step();
                Require(!d.View(rival).Events.Any(e=>e.Target==target || e.Source==guard && e.Phase==RidgeEventPhase.Launch) &&
                    Actor(d,home,target).Health==t.Health, "Shot landed on lost target");
                EyeAt(d.Config.CloseDetect+1);
                Require(!Seen(target),"Close observation extended past its limit");
                EyeAt(d.Config.CloseDetect);
                Require(Seen(target),"Jamming defeated close observation");
                EyeAt(d.Config.ScanRadius);
                Require(!Seen(target),"Remote sight ignored active jammer");
                Order(d,home,Maneuver.Signal,emitter,0);
                Require(Seen(target) && !Seen(emitter),"Remote sight failed to recover");
                Order(d,rival,Maneuver.Stance,guard,(int)FirePolicy.Free);
                d.Step();
                var hit=CompleteGuardStrike(d,rival,guard,target);
                Require(hit.Damage>0 && Actor(d,home,target).Health==t.Health-hit.Damage,
                    "Restored detector did not guide automatic fire");

                // Move the emitting end to the far side of the detector,
                // one millimetre outside the envelope and exactly on it.
                var sensor=Actor(d,rival,eye);
                void PlaceSignal(int range)=>d.SetObserverFixture(emitter,(sensor.X+dir*range,sensor.Y));
                PlaceSignal(d.Config.JamRadius+1);
                Order(d,home,Maneuver.Signal,emitter,1);
                Require(Seen(target),"Counter-signal extended past its radius");
                PlaceSignal(d.Config.JamRadius);
                Require(!Seen(target),"Counter-signal boundary");
                Order(d,home,Maneuver.Stop,emitter);
                Require(Seen(target) && !Actor(d,home,emitter).Jamming,"Stop kept jamming");
                d.SetObserverFixture(emitter,(j.X,j.Y));
                Order(d,home,Maneuver.Signal,emitter,1);
                Order(d,home,Maneuver.March,emitter,j.X+dir*Duel.EdgeMarch,j.Y);
                d.Step();
                Require(Seen(target) && Seen(emitter) && !Actor(d,home,emitter).Jamming &&
                    !d.Apply(home,new Directive(Maneuver.Signal,emitter,1)), "Moving scout jammed or stayed hidden");
                Order(d,rival,Maneuver.March,eye,sensor.X-dir*Duel.EdgeMarch,sensor.Y);
                d.Step();
                Require(!Seen(target) && !d.Apply(rival,shoot),"Moving detector retained long scan");
                Order(d,rival,Maneuver.Stop,eye);
                Require(Seen(target),"Stopping failed to restore scan");
            }
            Console.WriteLine("PASS mirrored scout detector: scan, jam and close limits, explicit lock loss, automatic fire, emitter exposure, Stop and motion");
        }
    }
}
