#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;

namespace Crossing
{
    public static partial class DuelChecks
    {
        internal static byte[] Packet(DuelView view)=>SeatPacket(view);
        internal static RidgeConfig StrikeRules()=>Preset((GridField("Base.hp"),20),
            (GridField("Patrol.damage"),48),(GridField("guardVsBuilding"),100),(GridField("startingGuards"),1));

        internal static void EventWindows()
        {
            foreach(int gap in new[]{59,60,61,75})
            {
                var game=Duel.RidgeVolleyFixture(repair:true);
                Scenario.Audience(game);
                var expected=new List<BattleEvent>();
                Probe.CaptureEvents=true;
                try
                {
                    for(int i=0;i<gap;i++)
                    {
                        game.Step();
                        expected.AddRange(game.WatchReport(-1).Events.Where(e=>e.Tick==game.Tick));
                    }
                }
                finally { Probe.CaptureEvents=false; }
                Require(expected.Count>0 && expected.SequenceEqual(Probe.Collected),"Source event loss");
                var delayed=game.WatchReport(-1).Events;
                Require(delayed.SequenceEqual(expected.Where(e=>game.Tick-e.Tick<BattleEvent.RetentionTicks)
                    .TakeLast(BattleEvent.Backlog)),"Wrong retention window");
                Console.WriteLine($"gap={gap} captured={expected.Count} retained={delayed.Length}");
                Probe.Collected.Clear();
            }
        }
    }

    public sealed partial class Duel
    {
        internal void StageProbe(string fixture)
        {
            var attacks=Enumerable.Range(0,fixture=="draw"?RidgeCapacity.PairedSeats:1)
                .Select(seat=>(Seat:seat, Attacker:units.First(u=>u.Seat==seat && u.Kind==Hull.Patrol),
                    Target:units.First(u=>u.Seat!=seat && u.Kind==Hull.Base))).ToArray();
            var stands=attacks.Select(a=>ProbeFiringStands(a.Attacker,a.Target)).ToArray();
            int arrival=stands[0].Keys.Where(age=>stands.All(s=>s.ContainsKey(age))).DefaultIfEmpty().Min();
            if(arrival==0) throw new InvalidOperationException("No clear staged Patrol volley with a common arrival tick");
            for(int i=0;i<attacks.Length;i++) StageReach(attacks[i].Attacker.Id,stands[i][arrival]);
            foreach(var attack in attacks)
                if(!Apply(attack.Seat,new Directive(Maneuver.Attack,attack.Attacker.Id,attack.Target.Id)))
                    throw new InvalidOperationException("Staged attack rejected");
        }

        private Dictionary<int,(int X,int Y)> ProbeFiringStands(Unit attacker,Unit target)
        {
            var stands=new Dictionary<int,(int X,int Y)>();
            var map=CurrentPassages;
            var body=CombatBody(target);
            var range=LiveFireRange(attacker);
            int floor=map.SupportGrade(target.MapX,target.MapY);
            int height=Scale.For(sides[target.Seat],target.Kind).Height;
            // Match real flight intervals. A worker's service door is too
            // close for the Patrol mount to elevate to an HQ's firing face.
            int stride=GuardSpeedMmPerSecond/Rate;
            for(int gap=stride;gap<=range.Limit;gap+=stride)
            for(int i=0;i<RidgeSite.ExitCount;i++)
            {
                var stand=body.Core.ExitAt(i,gap);
                if(!OpenForStage(attacker.Id,stand.X,stand.Y)) continue;
                var line=AimSurface(attacker.Kind,RidgeBody.Point(stand.X,stand.Y),target,body,out _);
                if(!range.Within(Config,map,stand.X,stand.Y,line) || units.Any(u=>
                    u.Id!=attacker.Id && u.Id!=target.Id && u.Health>0 &&
                    RidgeFleet.Obstructs(u.MapX,u.MapY,line.X,line.Y,line.TX,line.TY,Scale.Sweep(u.Kind)+2))) continue;
                var round=new GuardRound{Seat=attacker.Seat,StationX=stand.X,StationY=stand.Y,
                    FaceX=attacker.FaceX,FaceY=attacker.FaceY,AimX=line.TX,AimY=line.TY,AimZ=floor+height/2,
                    Reach=range.Radius(Config,layout,stand.X,stand.Y,line)};
                if(!FitGuard(map,round,out var path) || !path.AimInTravel(round.Reach,round.AimX,round.AimY,round.AimZ)) continue;
                for(int age=1;path.Interval(age,out var step,out double duration);age++)
                {
                    if(RidgeFlightSweep.Terrain(step,map,out var ground)==RidgeFlightSweep.TerrainResult.Unsupported) break;
                    if(RidgeFlightSweep.Actor(step,body,0,0,floor,floor,height,out var hit,duration) &&
                        (!ground.Found || hit.Time<ground.Time))
                    {
                        stands.TryAdd(age,stand);
                        break;
                    }
                    if(ground.Found) break;
                }
            }
            return stands;
        }

        private static readonly Dictionary<int,(int job,int remaining,int last,int age,string? wait)> diagnosticJobs=new();

        partial void ProductionWait(Unit producer,string reason) =>
            Probe.Wait(this,producer.Id,producer.Training.Peek().Id,reason);

        internal string? CheckActors()
        {
            foreach(var u in units)
            {
                if(u.Health>u.Maximum)
                {
                    Probe.Signal=new {kind="health-range",actor=u.Id,health=u.Health,maximum=u.Maximum};
                    return $"actor {u.Id} health {u.Health} exceeds maximum {u.Maximum}";
                }
                if(u.Training.Count==0 || u.QueueTicks<=0) continue;
                int job=u.Training.Peek().Id;
                string? wait=GridRuns(u) ? Probe.WaitFor(this,u.Id,job) : "power";
                diagnosticJobs.TryGetValue(u.Id,out var prior);
                int age=prior.job==job && prior.remaining==u.QueueTicks && prior.last==Tick-1 &&
                    prior.wait==wait ? prior.age+1 : 0;
                diagnosticJobs[u.Id]=(job,u.QueueTicks,Tick,age,wait);
                if(age!=Rate) continue;
                if(wait!=null)
                {
                    Probe.Denied.Add(new {actor=u.Id,job,seat=u.Seat,tick=Tick,since=Tick-age,remaining=u.QueueTicks,reason=wait});
                    continue;
                }
                Probe.Signal=new {kind="production-stall",actor=u.Id,job,seat=u.Seat,age};
                return $"producer {u.Id} job {job} unchanged for {age} powered ticks";
            }
            return null;
        }
    }
}
