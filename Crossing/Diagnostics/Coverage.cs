#nullable enable
using System;
using System.Collections.Generic;

namespace Crossing
{
    // One worker per match. No coverage state in the game or its digest.
    internal static class Coverage
    {
        private static readonly SortedDictionary<string,long> counts = new(StringComparer.Ordinal);
        private static readonly SortedDictionary<string,int> first = new(StringComparer.Ordinal);
        private static readonly string[] activities = Array.ConvertAll(Enum.GetNames<Work>(), name => "work."+name);
        private static int ticks;

        internal static void Observe(string signal, int tick)
        {
            first.TryAdd(signal,tick);
            counts[signal]=counts.GetValueOrDefault(signal)+1;
        }

        internal static void Order(int tick,int seat,Directive order,bool accepted)
        {
            if(accepted) Observe("order."+order.Action,tick);
        }

        internal static void Event(int pov,BattleEvent e)
        {
            if(pov!=-1) return; // Ignore redacted duplicates delivered to each seat.
            if(e.Damage>0) Observe("damage",e.Tick);
            if(e.Repaired>0) Observe("repair",e.Tick);
            if(e.Lethal) Observe("lethal",e.Tick);
        }

        internal static void Step(Duel game)
        {
            ticks++;
            game.ObserveActivity(activities);
        }

        internal static object Report()=>new {version=1,complete=Probe.Audit!=null,ticks,counts,first};
    }

    public sealed partial class Duel
    {
        // Work signals count active actor-ticks, including simultaneous activity.
        // They establish exposure, never completion or correctness.
        internal void ObserveActivity(string[] activities)
        {
            foreach(var unit in units)
            {
                if(unit.Health<=0) continue;
                if(unit.State!=Work.Idle) Coverage.Observe(activities[(int)unit.State],Tick);
                if(unit.Training.Count>0) Coverage.Observe("queue",Tick);
                if(unit.Capturing) Coverage.Observe("capture",Tick);
                if(unit.Emitting) Coverage.Observe("jamming",Tick);
                if(unit.Kind==Hull.Skimmer && unit.Cargo>0) Coverage.Observe("marineCargo",Tick);
            }
            foreach(var seat in study)
                if(seat.Id!=0) Coverage.Observe("study",Tick);
        }
    }
}
