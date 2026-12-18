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
                game.OpenAudience();
                Probe.CaptureEvents=true;
                var expected=new List<BattleEvent>();
                for(int i=0;i<gap;i++)
                {
                    game.Step();
                    expected.AddRange(game.WatchReport(-1).Events.Where(e=>e.Tick==game.Tick));
                }
                Probe.CaptureEvents=false;
                Require(expected.Count>0 && expected.SequenceEqual(Probe.Collected),"Source event loss");
                var delayed=game.WatchReport(-1).Events;
                Require(delayed.SequenceEqual(expected.Where(e=>game.Tick-e.Tick<BattleEvent.Lifetime)
                    .TakeLast(BattleEvent.Backlog)),"Wrong retention window");
                Console.WriteLine($"gap={gap} captured={expected.Count} retained={delayed.Length}");
                Probe.Collected.Clear();
            }
        }
    }

    public sealed partial class Duel
    {
        internal void DamageProbe()=>units[0].Health--;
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

        // Inject a frozen paid job, or the same delay with a legitimate grid hold.
        internal void StageWait(bool hold)
        {
            if(Tick==0) return;
            var u=units.First(x=>x.Seat==0 && x.Kind==Hull.Base);
            if(Tick==1 && u.Training.Count==0 && !Apply(0,new Directive(Maneuver.Train,u.Id,(int)Hull.Worker)))
                throw new InvalidOperationException("Could not stage paid job");
            if(u.QueueTicks>0 && !hold && GridRuns(u)) u.QueueTicks++;
        }

        private static readonly Dictionary<int,(int job,int remaining,int last,int age)> progress=new();
        internal string? BlockedJob()
        {
            foreach(var u in units)
            {
                if(u.Training.Count==0 || u.QueueTicks<=0 || !GridRuns(u)) continue;
                int job=u.Training.Peek().Id;
                progress.TryGetValue(u.Id,out var prior);
                int age=prior.job==job && prior.remaining==u.QueueTicks && prior.last==Tick-1?prior.age+1:0;
                progress[u.Id]=(job,u.QueueTicks,Tick,age);
                if(age>=Rate) return $"producer {u.Id} job {job} unchanged for {age} powered ticks";
            }
            return null;
        }
    }
}
