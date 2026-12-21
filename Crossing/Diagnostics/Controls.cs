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
            for(int seat=0;seat<(fixture=="draw"?2:1);seat++)
            {
                var attacker=units.First(u=>u.Seat==seat && u.Kind==Hull.Patrol);
                var target=units.First(u=>u.Seat!=seat && u.Kind==Hull.Base);
                SetObserverFixture(attacker.Id,SiteExit(target,0));
                if(!Apply(seat,new Directive(Maneuver.Attack,attacker.Id,target.Id)))
                    throw new InvalidOperationException("Staged attack rejected");
            }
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
