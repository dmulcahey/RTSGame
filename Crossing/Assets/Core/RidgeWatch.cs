#nullable enable
using System;
using System.Collections.Generic;
using System.IO;

namespace Crossing
{
    // One local match. No sockets, permissions, command sender or game time scale.
    // Only All opens the audience report. Think always calls Duel.View.
    public sealed partial class RidgeWatch
    {
        public const int All = -1, Minimum = 10, Maximum = 80, Scale = 10;
        private const long TickCost = 1000000L * Scale;
        private readonly Duel? live;
        private readonly RecordedMatch? archive;
        private readonly MatchCursor? cursor;
        // Rewinding replaces the cursor's game, including both surveys.
        private Duel game => live ?? cursor!.Game;
#if CROSSING_PROBE || CROSSING_DIAGNOSTICS
        // The headless worker and offscreen player exercise one ordinary match.
        public static RidgeMap LiveBoard(int seed, bool compact, bool lobby)
        {
            if (!lobby) return RidgeMap.Generate(seed, compact);
            if (RidgeMap.TryRollBoard(seed, compact, RidgeConfig.Standard.CoverCount, null, out var map))
                return map;
            throw new InvalidDataException("The lobby could not roll a playable board.");
        }

        public static RidgeWatch LiveControl(Side west, RidgeMap map, int starts) =>
            new RidgeWatch(west, RidgeConfig.Standard, map, starts);
#endif
#if CROSSING_DIAGNOSTICS
        public string RulesDigest => game.Config.Digest;
        public DuelView PrivateReport(int seat) => game.View(seat);
        // Pin the last observation to the same tick even if multiple steps are
        // due in that final frame. The diagnostic cycle ends at this boundary.
        public int LiveStop { get; set; } = int.MaxValue;
#endif
#if CROSSING_PROBE
        internal Duel Match => game;
        // Test the unchanged accumulator beyond the public slider range.
        internal void ProbeRate(int multiplier) => speed = checked(multiplier * Scale);
#endif
        private long credit;
        private int speed = Minimum;
        private bool paused;
        public int Tick => game.Tick;
        public int Winner => game.Winner;
        public bool Playback => archive != null;
        public int StartTick => archive?.StartTick ?? 0;
        public int EndTick => archive?.EndTick ?? Tick;
        public int Applied => cursor?.Applied ?? game.Recording?.InputCount ?? 0;
        public bool CanWatchAll => game.CanWatch;
        public int FirstAtTick => archive?.Position(Tick,true) ?? Applied;
        public int LastAtTick => archive?.Position(Tick) ?? Applied;
        public bool CanPractice => archive?.Staged == false && game.BothReady && game.Tick>0 && game.Winner<0;
        public bool Finished => archive == null ? Winner >= 0 :
            Tick == archive.EndTick && Applied == archive.InputCount;
        // This local clock is independent of the recorded player's pause orders.
        public bool PlaybackPaused
        {
            get => paused;
            set
            {
                if (!Playback) throw new InvalidOperationException("Only playback can be paused.");
                paused = value || Finished;
            }
        }
        public int SpeedTenths
        {
            get => speed;
            set => speed = Math.Clamp(value, Minimum, Maximum);
        }

        public RidgeWatch(Side west, RidgeConfig config, RidgeMap map, int starts, bool freePlacement = true, bool worldScale = true)
        {
            if (!config.TrySet(RidgeConfig.FogIndex, 1, out var rules))
                throw new InvalidOperationException("AI scouting requires fog.");
            live = new Duel(Arena.Ridge, west, RidgeSeats.OtherFaction(west),
                rules, false, map, starts, freePlacement, worldScale);
            live.OpenAudience();
        }

        public MatchRecording StartRecording()
        {
            if (Playback || Tick != 0) throw new InvalidOperationException("Start recording when opening a live match.");
            return game.Record(watch:true);
        }

        public RidgeWatch(RecordedMatch match) : this(match, false) { }

        // Only the disposable inspection partial can request a staged cursor.
        private RidgeWatch(RecordedMatch match, bool inspection)
        {
            archive = match ?? throw new ArgumentNullException(nameof(match));
            if (match.Staged != inspection)
                throw new InvalidDataException(inspection ? "Expected a staged inspection." : "Watch requires a played match.");
            cursor = match.Open(match.StartTick);
            if (inspection && !game.CanWatch) throw new InvalidDataException("Missing inspection audience.");
            if (game.Map != Arena.Ridge) throw new InvalidDataException("Watch requires Ridge.");
            paused = true;
            lens.Reset(game);
        }

        public void Seek(int tick, int applied = -1)
        {
            if (cursor == null) throw new InvalidOperationException("Only playback can seek.");
            cursor.Seek(tick, applied);
            credit = 0;
            lens.Reset(game);
            if (Finished) paused = true;
        }

        public void SingleStep()
        {
            PlaybackPaused = true;
            credit = 0;
            // A clip can end with more operations at the current tick.
            if (!Finished) PlayTo(Tick < EndTick ? Tick + 1 : Tick);
        }

        private void PlayTo(int tick)
        {
            // Continuous playback checks each intervening fingerprint, even
            // when a single frame spans multiple checkpoints.
            cursor!.Advance(tick, archive!.Position(tick));
            if (Finished) { paused = true; credit = 0; }
        }

        public int Advance(long elapsedMicros)
        {
            if (elapsedMicros < 0) throw new ArgumentOutOfRangeException(nameof(elapsedMicros));
            if (paused) return 0;
            int before = game.Tick;
            if (Playback)
            {
                // Cap elapsed time at the clip boundary before multiplying.
                long remaining = Math.Max(1, EndTick - before);
                elapsedMicros = Math.Min(elapsedMicros, remaining * TickCost / (speed * Duel.Rate) + 1);
            }
            // Keep fractional steps through speed changes. The desk bounds gaps
            // after focus loss. Simulation actions always use complete ticks.
            credit = checked(credit + elapsedMicros * speed * Duel.Rate);
            if (Playback)
            {
                long steps = credit / TickCost;
                credit %= TickCost;
                if (steps > 0) PlayTo((int)Math.Min(EndTick, before + steps));
                return game.Tick - before;
            }
            while (credit >= TickCost && game.Winner < 0)
            {
#if CROSSING_DIAGNOSTICS
                if (game.Tick >= LiveStop) break;
#endif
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
        public DuelView Observe(int pov) => Report(game, pov);

        private static DuelView Report(Duel match, int pov)
        {
            RidgeSeats.CheckPerspective(pov);
            // Older seat-only recordings have no audience event streams.
            // Opening one now would change the authoritative fingerprint.
            if (match.CanWatch) return match.WatchReport(pov);
            if (pov == All) throw new InvalidOperationException("This recording has no audience report.");
            return match.View(pov);
        }

        private readonly Lens lens = new Lens();
        public DuelView Display(int pov) => lens.Read(game, pov);

        internal sealed class Lens
        {
            private int? current;
            private int through;
            private (int All, int West, int East)? cut;

            internal void Reset(Duel match)
            {
                // The desk may advance before drawing its first post-seek
                // frame. Keep all events since the requested position.
                current = null;
                cut = match.WatchSerials;
                match.BeginWatchSightings();
            }

            internal DuelView Read(Duel match, int pov)
            {
                var report = Report(match, pov);
                // Serial numbers are local to the incoming stream. Full and
                // west share report.Seat but can have different histories.
                if (current != pov)
                {
                    current = pov;
                    through = cut switch
                    {
                        null => report.EventSerial,
                        { } at when pov == All => at.All,
                        { } at when pov == 0 => at.West,
                        { } at => at.East
                    };
                    cut = null;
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
        // A seat can be read for the first time after several playback
        // steps. Track disclosed endpoints from the seek fence without
        // constructing reports or attributing pre-seek events to them.
        internal void BeginWatchSightings()
        {
            sightings ??= new Sightings?[RidgeMap.Players];
            for (int seat=0;seat<sightings.Length;seat++)
                (sightings[seat] ??= new Sightings(seat)).Commit(this);
        }

        internal (int All, int West, int East) WatchSerials => (audienceSerial, shotSerial[0], shotSerial[1]);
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
                Think(RidgeSeats.Rival(first));
            }
            else if(Config.AIDue(Tick))
            {
                // Both decision inputs describe the same committed tick.
                // Apply keeps the ordinary costs, eligibility and fog checks.
                var a=View(first);
                var b=View(RidgeSeats.Rival(first));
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
            int window = BattleEvent.ObserverWindow(layout.WorldScale, Config);
            BattleEvent.Retain(log, item, window, BattleEvent.Backlog);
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
            RidgeSeats.CheckPerspective(pov);
            var log=audience[pov+1];
            while(log.Count!=0 && Tick-log.Peek().Tick>=BattleEvent.Lifetime)log.Dequeue();
            var v=pov==RidgeWatch.All ? PublishedRidgeView(0,true) : View(pov);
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
