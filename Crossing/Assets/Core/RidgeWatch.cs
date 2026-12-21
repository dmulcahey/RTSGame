#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;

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
        public DuelView PrivateReport(int seat) => advancing==null ? game.View(seat) :
            throw new InvalidOperationException("Wait for the final Watch publication.");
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
        public int Tick => shown?.AllView.Tick ?? game.Tick;
        public int Winner => shown?.AllView.Winner ?? game.Winner;
        public bool Playback => archive != null;
        public int StartTick => archive?.StartTick ?? 0;
        public int EndTick => archive?.EndTick ?? Tick;
        public int Applied => shown?.Applied ?? cursor?.Applied ?? game.Recording?.InputCount ?? 0;
        public bool CanWatchAll => shown!=null || game.CanWatch;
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
            if (Playback || shown!=null || Tick != 0) throw new InvalidOperationException("Start recording when opening a live match.");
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
            if (shown!=null) throw new InvalidOperationException("Live Watch owns the game.");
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
            RunTicks(credit/TickCost);
            credit-=(game.Tick-before)*TickCost;
            return game.Tick-before;
        }

        private void RunTicks(long count)
        {
            while (count-- > 0 && game.Winner < 0)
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
#if CROSSING_PROBE
                if(Probe.Failed) break;
#endif
            }
        }

        // The worker is the only Duel reader or writer during a live batch.
        // The desk can keep the previous generation and change perspective
        // without touching the in-progress roster, history or event queues.
        private sealed class Publication
        {
            internal readonly DuelView AllView, West, East;
            internal readonly int Applied;
            internal readonly string? Error;
#if CROSSING_DIAGNOSTICS
            internal readonly string? Verified;
            internal double StepMs, ReportMs;
#endif
            internal Publication(RidgeWatch watch, MatchRecording? journal)
            {
                var match=watch.game;
                (AllView,West,East)=match.WatchReports();
                Applied=journal?.InputCount??0;
                Error=journal?.Error;
#if CROSSING_DIAGNOSTICS
                if(watch.VerifyDisplay) Verified=RecordedMatch.Hex(MatchRecording.Fingerprint(match));
#endif
            }

            internal DuelView View(int pov) => pov switch
            {
                All => AllView, 0 => West, 1 => East,
                _ => throw new ArgumentOutOfRangeException(nameof(pov))
            };
        }

        // Bound a grant by the existing focus-loss allowance. Carry every
        // fractional tick and any work still due across rate changes.
        public const long MaxGap=250000;
        private Publication? shown;
        private Task<Publication>? advancing;
        private int batch;
        public string? RecordingError => shown!=null ? shown.Error : game.Recording?.Error;

#if CROSSING_DIAGNOSTICS
        public bool VerifyDisplay { get; set; }
        public string DisplayFingerprint => shown==null ? RecordedMatch.Hex(MatchRecording.Fingerprint(game)) :
            shown.Verified ?? throw new InvalidOperationException("Display verification was not enabled.");
        private long scheduled;
        public double WorkerStepMs { get; private set; }
        public double WorkerReportMs { get; private set; }
        public double PublishMs { get; private set; }
        private static long Stamp() => System.Diagnostics.Stopwatch.GetTimestamp();
        private static double Ms(long ticks) => 1000.0*ticks/System.Diagnostics.Stopwatch.Frequency;
#endif

        private Publication Produce()
        {
            // A failed recorder detaches itself. Retain its error for the
            // returning frame, without handing mutable history to the reader.
            var journal=game.Recording;
#if CROSSING_DIAGNOSTICS
            long start=Stamp();
#endif
            RunTicks(batch);
#if CROSSING_DIAGNOSTICS
            long stepped=Stamp();
#endif
            var ready=new Publication(this,journal);
#if CROSSING_DIAGNOSTICS
            ready.StepMs=Ms(stepped-start);
            ready.ReportMs=Ms(Stamp()-stepped);
#endif
            return ready;
        }

        // An explicit capture can wait for ownership, but must never present
        // that future tick. Leaving the desk also joins before closing history.
        public void DrainLive() => advancing?.GetAwaiter().GetResult();

        // The desk owns the recorder only between batches. A diagnostic
        // failure retains the last completed batch, even if it has not been
        // shown. If the worker failed, only sealed marks can be trusted.
        public RecordedMatch CaptureAfterBatch(MatchRecording owner, bool recover=false)
        {
            if(!owner.Records(live)) throw new InvalidOperationException("Foreign Watch history.");
            try { DrainLive(); }
            catch(Exception) when(recover) { return owner.LastValid(); }
            if(recover && owner.Error!=null) return owner.LastValid();
            return owner.Capture();
        }

        public int PollLive(long elapsedMicros)
        {
            if(Playback) throw new InvalidOperationException("Playback uses a cursor.");
            if(elapsedMicros<0) throw new ArgumentOutOfRangeException(nameof(elapsedMicros));
#if CROSSING_DIAGNOSTICS
            WorkerStepMs=WorkerReportMs=PublishMs=0;
#endif
            if(paused || elapsedMicros==0 || Finished) return 0;
            credit=checked(credit+elapsedMicros*speed*Duel.Rate);
            int before=Tick;
            if(advancing!=null)
            {
                if(!advancing.IsCompleted) return 0;
                // A fault must remain visible to recovery. Never certify the
                // partly mutated game if a scheduled tick failed.
                shown=advancing.GetAwaiter().GetResult();
                advancing=null;
#if CROSSING_DIAGNOSTICS
                WorkerStepMs=shown.StepMs;
                WorkerReportMs=shown.ReportMs;
                PublishMs=Ms(Stamp()-scheduled);
#endif
            }
            if(!Finished && credit>=TickCost)
            {
                batch=(int)Math.Min(credit/TickCost,MaxGap*Maximum*Duel.Rate/TickCost);
#if CROSSING_DIAGNOSTICS
                batch=Math.Min(batch,Math.Max(0,LiveStop-Tick));
#endif
                if(batch>0)
                {
                    shown??=new Publication(this,game.Recording);
                    credit-=batch*TickCost;
#if CROSSING_DIAGNOSTICS
                    scheduled=Stamp();
#endif
                    advancing=Task.Run(Produce);
                }
            }
            return Tick-before;
        }

        // Both surveys update even when neither is on screen. These reads must
        // leave the active perspective and its presentation cutoff untouched.
        public DuelView Observe(int pov) => shown?.View(pov) ?? Report(game, pov);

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
        public DuelView Display(int pov)
        {
            if(shown==null) return lens.Read(game,pov);
            var report=shown.View(pov);
            return lens.Cut(report.WithEvents(report.Events),pov);
        }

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

            internal DuelView Read(Duel match,int pov) => Cut(Report(match,pov),pov);
            internal DuelView Cut(DuelView report,int pov)
            {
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
            var hit=damage>0 ? AimCentre(source,target) : (X:target.MapX,Y:target.MapY);
            WatchRecord(-1,new BattleEvent {
                Tick=Tick, Serial=++audienceSerial, Source=source.Id, Target=target.Id,
                X=source.MapX, Y=source.MapY, TX=hit.X, TY=hit.Y,
                Damage=damage, Lethal=lethal, Repaired=repair
            });
        }

        internal DuelView AudienceView()=>WatchReport(-1);

        // One synchronous cut on the sole writer. The unfiltered rows
        // are valid only for Full and for the unit's own seat. Keep the
        // ordinary single-view path for players, replay and issue capture.
        internal (DuelView All,DuelView West,DuelView East) WatchReports()
        {
            if(audience==null) throw new InvalidOperationException();
            var owners=DescribeOwners();
            return (WatchReport(RidgeWatch.All,owners),WatchReport(0,owners),WatchReport(1,owners));
        }

        internal DuelView WatchReport(int pov) => WatchReport(pov,default);

        private DuelView WatchReport(int pov,ReadOnlySpan<Contact> owners)
        {
            if(audience==null)throw new InvalidOperationException();
            RidgeSeats.CheckPerspective(pov);
            var log=audience[pov+1];
            while(log.Count!=0 && Tick-log.Peek().Tick>=BattleEvent.Lifetime)log.Dequeue();
            bool all=pov==RidgeWatch.All;
            var v=PublishedRidgeView(all ? 0 : pov,all,owners);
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
