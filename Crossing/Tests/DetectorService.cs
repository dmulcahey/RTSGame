#nullable enable
using System;
using System.Linq;

namespace Crossing
{
    public sealed partial class Duel
    {
        // Use a real wooded edge and the board's outward normal. Stage only
        // initial positions and the range samples. All effects and contacts
        // come from the authority and the normal serialized seat view.
        internal (int Hidden,int Emitter,int Eye,int Guard) WatchEdge(int seat)
        {
            using var edit = new Scenario.Edit(this);
            int dir = seat == 0 ? -1 : 1;
            var p = layout.Cover(seat, 0);
            int x = p.X + dir * (p.Width + Config.EdgeDepth / 2);
            int Add(int owner, Hull kind, int dx, int dy)
            {
                int ax = x + dx * dir, ay = p.Y + dy;
                if (layout.Blocked(ax,ay) || !layout.FireLine(x,p.Y,ax,ay))
                    throw new Exception("Need clear surveyed edge");
                return RidgeAdd(owner,kind,(ax,ay)).Id;
            }
            return (Add(seat,Hull.Scout,0,0),Add(seat,Hull.Scout,0,3000),
                Add(1-seat,Hull.Scout,Config.ScanRadius+1,0),Add(1-seat,Hull.Patrol,8000,0));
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
                Require(!d.View(rival).Events.Any(e=>e.Target==target) &&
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
                Require(d.View(rival).Events.Any(e=>e.Target==target && e.Source==guard),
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
                Order(d,home,Maneuver.March,emitter,j.X+dir*2000,j.Y);
                d.Step();
                Require(Seen(target) && Seen(emitter) && !Actor(d,home,emitter).Jamming &&
                    !d.Apply(home,new Directive(Maneuver.Signal,emitter,1)), "Moving scout jammed or stayed hidden");
                Order(d,rival,Maneuver.March,eye,sensor.X-dir*2000,sensor.Y);
                d.Step();
                Require(!Seen(target) && !d.Apply(rival,shoot),"Moving detector retained long scan");
                Order(d,rival,Maneuver.Stop,eye);
                Require(Seen(target),"Stopping failed to restore scan");
            }
            Console.WriteLine("PASS mirrored scout detector: scan, jam and close limits, explicit lock loss, automatic fire, emitter exposure, Stop and motion");
        }
    }
}
