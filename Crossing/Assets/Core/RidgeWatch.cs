#nullable enable
using System;
using System.Collections.Generic;

namespace Crossing
{
    // One local match. No sockets, permissions, command sender or game time scale.
    // Only All opens the audience report. Think always calls Duel.View.
    public sealed partial class RidgeWatch
    {
        public const int All = -1, Minimum = 10, Maximum = 80, Scale = 10;
        private const long TickCost = 1000000L * Scale;
        private readonly Duel game;
#if CROSSING_DIAGNOSTICS
        public DuelView PrivateReport(int seat) => game.View(seat);
#endif
#if CROSSING_PROBE
        internal Duel Match => game;
        // Test the unchanged accumulator beyond the public slider range.
        internal void ProbeRate(int multiplier) => speed = checked(multiplier * Scale);
#endif
        private long credit;
        private int speed = Minimum;
        public int Tick => game.Tick;
        public int Winner => game.Winner;
        public int SpeedTenths
        {
            get => speed;
            set => speed = Math.Clamp(value, Minimum, Maximum);
        }

        public RidgeWatch(Side west, RidgeConfig config, RidgeMap map, int starts, bool freePlacement = true)
        {
            if (!config.TrySet(RidgeConfig.FogIndex, 1, out var rules))
                throw new InvalidOperationException("AI scouting requires fog.");
            game = new Duel(Arena.Ridge, west, west == Side.FarShore ? Side.Custodians : Side.FarShore,
                rules, false, map, starts, freePlacement);
            game.OpenAudience();
        }

        public int Advance(long elapsedMicros)
        {
            if (elapsedMicros < 0) throw new ArgumentOutOfRangeException(nameof(elapsedMicros));
            int before = game.Tick;
            // Keep fractional steps through speed changes. The desk bounds gaps
            // after focus loss. Simulation actions always use complete ticks.
            credit = checked(credit + elapsedMicros * speed * Duel.Rate);
            while (credit >= TickCost && game.Winner < 0)
            {
#if CROSSING_PROBE
                Probe.Before(game);
                Probe.PlayStep(game);
                Probe.After(game);
#else
                game.WatchTick();
#endif
                credit -= TickCost;
#if CROSSING_PROBE
                if(Probe.Failed) break;
#endif
            }
            return game.Tick - before;
        }

        // Both surveys update even when neither is on screen. These reads must
        // leave the active perspective and its presentation cutoff untouched.
        public DuelView Observe(int pov) => game.WatchReport(pov);

        private readonly Lens lens = new Lens();
        public DuelView Display(int pov) => lens.Read(game, pov);

        internal sealed class Lens
        {
            private int? current;
            private int through;

            internal DuelView Read(Duel match, int pov)
            {
                var report = match.WatchReport(pov);
                // Serial numbers are local to the incoming stream. Full and
                // west share report.Seat but can have different histories.
                if (current != pov)
                {
                    current = pov;
                    through = report.EventSerial;
                }
                // Retain the history. Every cue consumer, including a newly
                // visible turret, must skip events predating the switch.
                report.EffectsThrough = Math.Max(report.EffectsThrough, through);
                return report;
            }
        }
    }

    public sealed partial class Duel
    {
        // Only the local observer has a report backlog. The regular view is
        // still bounded by the existing packet format and wire limits.
        private Queue<BattleEvent>[]? audience;
        private int audienceSerial;
        internal void OpenAudience()
        {
            audience=new Queue<BattleEvent>[3];
            for(int i=0;i<audience.Length;i++) audience[i]=new Queue<BattleEvent>(BattleEvent.Limit);
        }

        internal void WatchTick(bool reversed=false)
        {
            if(Winner>=0)return;
            int first=reversed?1:0;
            if(Tick==0)
            {
                Think(first);
                Think(1-first);
            }
            else if((Tick-1)%Config.ThinkTicks==0)
            {
                // Both decision inputs describe the same committed tick.
                // Apply keeps the ordinary costs, eligibility and fog checks.
                var a=View(first);
                var b=View(1-first);
                RidgeThink(a);
                RidgeThink(b);
            }
#if CROSSING_PROBE
            Probe.StepBoundary(Tick);
#endif
            if(!BothReady) throw new InvalidOperationException("The two opponents could not deploy.");
            Step();
        }

        private void WatchRecord(int pov,BattleEvent item)
        {
            if(audience==null)return;
#if CROSSING_PROBE
            Probe.Event(pov,item);
#endif
            var log=audience[pov+1];
            if(log.Count==BattleEvent.Backlog) log.Dequeue();
            log.Enqueue(item);
        }

        private void AudienceEvent(Unit source,Unit target,int damage,bool lethal,int repair)
        {
            if(audience==null)return;
            var hit=damage>0 ? AimCentre(source,target) : (X:Round(target.X),Y:Round(target.Y));
            WatchRecord(-1,new BattleEvent {
                Tick=Tick, Serial=++audienceSerial, Source=source.Id, Target=target.Id,
                X=Round(source.X), Y=Round(source.Y), TX=hit.X, TY=hit.Y,
                Damage=damage, Lethal=lethal, Repaired=repair
            });
        }

        internal DuelView AudienceView()=>WatchReport(-1);

        internal DuelView WatchReport(int pov)
        {
            if(audience==null)throw new InvalidOperationException();
            if(pov < -1 || pov>1)throw new ArgumentOutOfRangeException(nameof(pov));
            var log=audience[pov+1];
            while(log.Count!=0 && Tick-log.Peek().Tick>=BattleEvent.Lifetime)log.Dequeue();
            var v=pov<0 ? RidgeView(0,true) : View(pov);
            v.Events=log.ToArray();
            if(pov<0)
            {
                v.EventSerial=audienceSerial;
                v.EffectsThrough=0;
            }
            return v;
        }
    }
}
