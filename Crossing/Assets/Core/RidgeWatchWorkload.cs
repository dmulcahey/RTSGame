#if CROSSING_DIAGNOSTICS || CROSSING_CHECKS
#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using static Crossing.MatchStream;

namespace Crossing
{
    // Opening mobile lifetimes only. The first four sets overlap. An
    // authorized observer at the final knowledge cut may never have acted.
    public readonly struct RidgeWatchActivity
    {
        public readonly int Movement, Combat, Economy, Directed, Sensing;
        public readonly int Actors, Minimum, Maximum, Steps;
        public readonly long ActorTicks;

        internal RidgeWatchActivity(int movement,int combat,int economy,int directed,int sensing,
            int actors,int minimum,int maximum,int steps,long actorTicks)
        {
            Movement=movement; Combat=combat; Economy=economy; Directed=directed; Sensing=sensing;
            Actors=actors; Minimum=minimum; Maximum=maximum; Steps=steps; ActorTicks=actorTicks;
        }

        internal bool Same(in RidgeWatchActivity other) =>
            Movement==other.Movement && Combat==other.Combat && Economy==other.Economy &&
            Directed==other.Directed && Sensing==other.Sensing && Actors==other.Actors &&
            Minimum==other.Minimum && Maximum==other.Maximum && Steps==other.Steps && ActorTicks==other.ActorTicks;
    }

    public sealed partial class Duel
    {
        private ActivityWindow? watchActivity;
        private enum Participation : byte { Movement=1, Combat=2, Economy=4, Directed=8 }

        // Only the ordered writer records committed work. No per-step roster
        // scan, post-hoc reconstruction from a truncated event ring, or state
        // in saves. A reused handle slot cannot inherit the old actor's work.
        private sealed class ActivityWindow
        {
            private struct Entry
            {
                internal ulong Life;
                internal int Last;
                internal byte Roles;
            }
            private readonly ActorColumns owner;
            private readonly Entry[] cohort;
            private int movement,combat,economy,directed,actors,now,minimum=int.MaxValue,maximum,steps;
            private long actorTicks;

            internal ActivityWindow(Duel game)
            {
                owner=game.units.Hot;
                int extent=0;
                foreach(var u in game.units)
                    if(RidgeStats.Mobile(u.Kind)) extent=Math.Max(extent,checked(u.Key.Slot+1));
                cohort=new Entry[extent];
                foreach(var u in game.units)
                    if(RidgeStats.Mobile(u.Kind)) cohort[u.Key.Slot].Life=u.Generation;
            }

            private bool Member(in ActorKey key) => key.Owner==owner && key.Generation!=0 &&
                (uint)key.Slot<(uint)cohort.Length && cohort[key.Slot].Life==key.Generation;

            internal void Mark(in ActorKey key,Participation role)
            {
                if(!Member(key)) return;
                ref var entry=ref cohort[key.Slot];
                if(entry.Last!=steps+1) { entry.Last=steps+1; now++; }
                if((entry.Roles&(byte)role)!=0) return;
                if(entry.Roles==0) actors++;
                entry.Roles|=(byte)role;
                switch(role)
                {
                    case Participation.Movement:movement++; break;
                    case Participation.Combat:combat++; break;
                    case Participation.Economy:economy++; break;
                    case Participation.Directed:directed++; break;
                }
            }

            internal void FinishStep()
            {
                minimum=Math.Min(minimum,now);
                maximum=Math.Max(maximum,now);
                actorTicks+=now;
                steps++;
                now=0;
            }

            internal RidgeWatchActivity Read(Duel game)
            {
                Check(game.units.Hot==owner && steps>0 && now==0,"Incomplete or foreign activity window.");
                // Read the committed observer index once outside the live loop.
                // Do not infer sensing from hull type or request a new report.
                var index=game.dependencies.Knowledge ?? throw new InvalidDataException("No committed observer cut.");
                var eyes=index.Origins;
                int sensing=0;
                for(int i=0;i<game.units.Count;i++)
                {
                    var u=game.units[i];
                    var eye=eyes[i];
                    Check(eye.Life==u.Generation && eye.Id==u.Id,"Stale observer lifetime in workload.");
                    if(eye.Alive && eye.SensorKey>=0 && Member(u.Key)) sensing++;
                }
                return new RidgeWatchActivity(movement,combat,economy,directed,sensing,
                    actors,minimum,maximum,steps,actorTicks);
            }
        }

        internal void StartWatchActivity() => watchActivity=new ActivityWindow(this);
        internal RidgeWatchActivity WatchActivity => watchActivity?.Read(this) ??
            throw new InvalidOperationException("No staged activity window.");

        // Diagnostic only. A restored opening starts a new interval, even
        // if its audience already contains damage from the deployment tick.
        internal long WatchDamage { get; private set; }

        // Restoring the survey validates its recorded starts. A generic
        // fixture edit can still move the actual actors away from them.
        // Check the authoritative bodies before advancing the first workload tick.
        internal void CheckWatchOpening(int active,RidgeController controller=RidgeController.Computer)
        {
            Check(controller is RidgeController.Human or RidgeController.Computer,
                "Unknown staged workload controller.");
            var deployment=Deployment ?? throw new InvalidDataException("Expected a roster deployment.");
            var counts=new int[SeatCount];
            for(int seat=0;seat<SeatCount;seat++)
            {
                var site=deployment.Home(seat).Site;
                var hq=Find(site.Id);
                Check(hq!=null && hq.Health>0 && hq.Kind==Hull.Base && hq.Seat==seat &&
                    site.SameOccupancy(SiteOf(hq)), $"Founding HQ differs from deployment for seat {seat}.");
            }

            // Use the travel pass's blocker test and broad phase. Never
            // publish this read-only scratch as a live phase's work.
            var grid=units.Count>=CandidateGrid.MinRoster && FitsCandidateGrid(units.Count) ? new CandidateGrid() : null;
            grid?.Build(this,RidgePhase.Travel);
            foreach(var u in units)
            {
                if(!RidgeStats.Mobile(u.Kind)) continue;
                Check(Player(u.Seat) && u.Health>0 && !RidgeStats.Marine(u.Kind) &&
                    RidgeConvoy.Fits(CurrentPassages,u.Kind,u.MapX,u.MapY) &&
                    ConflictRows(u,u.X,u.Y,false,default,grid)==null,
                    $"Obstructed mobile {u.Id} in workload opening.");
                if(u.State==Work.Move)
                    Check(ClearWatchLane(u.Seat,u.Kind,u.MapX,u.MapY,u.TargetX,u.TargetY),
                        $"Unreachable opening lane for actor {u.Id}.");
                counts[u.Seat]++;
            }
            for(int seat=0;seat<SeatCount;seat++)
                Check(InPlay(seat) && Participants[seat].Controller==controller &&
                    counts[seat]==RidgeWatchWorkload.MobileAt(active,SeatCount,seat),
                    $"Invalid controller or opening population for seat {seat}.");
        }

        // Admission runs once, off the timed path. A directed order can count
        // toward participation even when its recipient never leaves the origin.
        // Independently verify each physical stride before accepting that history.
        internal void CheckMovementRows(RecordedMatch source,int active,int stride,int elapsed)
        {
            const int leg=RidgeWatchWorkload.MovementLegTicks;
            int phase=elapsed%(2*leg);
            int row=0;
            foreach(var u in units)
            {
                if(!RidgeStats.Mobile(u.Kind)) continue;
                Check(row<active && u.Kind==Hull.Worker && u.Health==u.Maximum && u.Stalled==0 &&
                    u.Speed==stride*Rate,"Invalid formation worker.");
                int dx=BankOf(u.Seat)==0 ? -stride : stride;
                var home=source.Input(active+row).Order;
                if(elapsed==0)
                {
                    Check(u.State==Work.Idle && !(u.Orders?.Count>0) && u.X==home.X && u.Y==home.Y,
                        "Movement origin differs from the worker's return point.");
                    int turn=checked(home.X+dx*leg);
                    var hq=Deployment!.Home(u.Seat).Site;
                    Check(RidgeConvoy.Fits(CurrentPassages,u.Kind,turn,home.Y) &&
                        !(layout.Coast is { } sea && (sea.Island(home.X,home.Y) || sea.Island(turn,home.Y) ||
                            sea.Disconnected(home.X,home.Y,hq.X,hq.Y))) &&
                        ClearWatchLane(u.Seat,u.Kind,home.X,home.Y,turn,home.Y) &&
                        ClearWatchLane(u.Seat,u.Kind,turn,home.Y,home.X,home.Y),
                        "Blocked movement lane.");
                    for(int cut=0;cut<RidgeWatchWorkload.MovementLegs;cut++)
                    {
                        bool back=(cut&1)!=0;
                        var flags=back ? OrderFlags.Direct|OrderFlags.Append : OrderFlags.Direct;
                        int due=Tick+(cut/2)*(2*leg)+(back ? leg/2 : 0);
                        var order=new Directive(Maneuver.March,u.Id,back ? home.X : turn,home.Y,flags:flags);
                        var input=source.Input(cut*active+row);
                        Check(input.Origin==InputOrigin.Player && input.Tick==due && input.Seat==u.Seat &&
                            input.Accepted && input.Data==null && input.Order.Same(order),
                            "Wrong player, order, timing or admission in the movement formation.");
                    }
                }
                else
                {
                    int steps=Math.Min(phase,2*leg-phase);
                    Check(home.Unit==u.Id && u.X==home.X+steps*dx && u.Y==home.Y &&
                        u.State==(phase==0 ? Work.Idle : Work.Move) &&
                        (u.Orders?.Count??0)==(phase>leg/2 && phase<leg ? 1 : 0),
                        "Movement formation stalled, changed order or failed to renew.");
                }
                row++;
            }
            Check(row==active,"Incomplete movement formation.");
        }

        internal bool ClearWatchLane(int seat,Hull kind,int x,int y,int targetX,int targetY) =>
            RidgeConvoy.Clear(CurrentPassages,kind,x,y,targetX,targetY) &&
            RidgeConvoy.Clear(TravelFor(seat),kind,x,y,targetX,targetY) && !RampOccupied(kind,x,y);
    }

    public sealed partial class RidgeWatch
    {
        // This immutable command source stays on the sole live writer. A reader
        // receives only the journal prefix published by the normal Watch batch.
        private MatchTimeline? movementOrders;
        internal static RidgeWatch MovementControl(Duel game,MatchTimeline commands) =>
            new RidgeWatch(game) { movementOrders=commands };

        private void DispatchPlayerOrders()
        {
            var source=movementOrders!;
            var journal=game.Recording ?? throw new InvalidDataException("Missing movement journal.");
            int next=journal.InputCount;
            Check(next==source.Position(game.Tick,true),"Movement cursor slipped.");
            int through=source.Position(game.Tick);
            while(next<through) source.Dispatch(game,ref next,through,default);
            Check(journal.InputCount==through,"Incomplete movement command cut.");
        }

        public long WorkloadDamage => !Playback && advancing==null ? game.WatchDamage :
            throw new InvalidOperationException("Wait for the final live Watch publication.");
        public RidgeWatchActivity WorkloadActivity => !Playback && advancing==null ? game.WatchActivity :
            throw new InvalidOperationException("Wait for the final live Watch publication.");

        // Paired Watch drives both seats independently of the lobby's role labels.
        // Prove that from the journal, then replay from the original checkpoint.
        public Duel VerifyOrdinary(RecordedMatch saved,RidgeMap board,Side west,int starts,
            out int decisions,out string fullHash)
        {
            Check(!Playback && advancing==null && game.Participants.Paired && !saved.Staged &&
                saved.StartTick==0 && saved.EndTick==Tick && saved.InputCount==Applied &&
                saved.Seed.HasValue && saved.Seed==board.SourceSeed &&
                saved.FinalFingerprint==RecordedMatch.Hex(MatchRecording.Fingerprint(game)),
                "Wrong live Watch recording or cursor.");
            var cursor=saved.Open(0,0);
            var replay=cursor.Game;
            Check(replay.Participants.Paired && !replay.Solo && replay.CanWatch && replay.West==west &&
                replay.StartDraw==starts && replay.BoardCode==board.Code && replay.BoardVersion==board.BoardVersion &&
                replay.Config.Digest==game.Config.Digest &&
                replay.CombatRules==game.CombatRules && replay.GuardSpeedMmPerSecond==game.GuardSpeedMmPerSecond,
                "Wrong recorded Watch deployment.");
            decisions=0;
            int committed=0, planned=0;
            foreach(var input in saved.Inputs)
            {
                Check(replay.Player(input.Seat) && input.Tick<Tick &&
                    input.Origin is InputOrigin.Controller or InputOrigin.Decision,
                    "Unexpected live Watch input.");
                if(input.Tick==0)
                {
                    Check(input.Origin==InputOrigin.Controller && input.Accepted &&
                        input.Order.Action==Maneuver.Commit,"Expected a Watch controller commitment.");
                    committed|=1<<input.Seat;
                }
                if(input.Origin!=InputOrigin.Decision) continue;
                decisions++;
                if(input.Tick==1) planned|=1<<input.Seat;
            }
            Check(committed==replay.Participants.All && planned==committed,
                "Missing opening Watch controller decisions.");
            // Same traversal as RecordedMatch.Verify. Keep the result for the
            // independent Full and private packet comparisons, without a seek.
            cursor.Advance(Tick,Applied);
            var full=Observe(All);
            fullHash=RidgeWatchWorkload.ObservationHash(full);
            Check(replay.Winner==Winner && replay.WatchDamage==WorkloadDamage &&
                full.Paired && full.Layout.Code==board.Code && full.Layout.BoardVersion==board.BoardVersion &&
                full.Config.Digest==game.Config.Digest &&
                full.CombatRules==game.CombatRules && full.GuardSpeedMmPerSecond==game.GuardSpeedMmPerSecond &&
                fullHash==RidgeWatchWorkload.ObservationHash(replay.WatchReport(All)),
                "Live Watch Full observation differs from the verified replay.");
            return replay;
        }
    }

    public sealed partial class RecordedMatch
    {
        // Compare the same canonical archive across runtimes, independent of
        // DEFLATE block choices. Keep the exact input file hash separately.
        internal string WorkloadHash() => RidgeWatchWorkload.Digest(WriteBody);
    }

    // Privileged local controls only. Player imports still use Decode, which
    // refuses staged data. An accepted source never becomes a playback desk.
    public sealed class RidgeWatchWorkload
    {
        private readonly RecordedMatch source;
        private readonly Dictionary<int,(int X,int Y)> opening = new();
        private readonly long openingSerial;
        // Lower seat IDs receive the remainder. Seat zero determines
        // the required per-seat capacity even for unequal populations.
        internal static int MobileAt(int active,int participants,int seat) =>
            active/participants+(seat<active%participants ? 1 : 0);

        public int Active => opening.Count;
        public int SeatCount { get; }
        public int StartTick => source.StartTick;
        public int EndTick => source.EndTick;
        public int InputCount => source.InputCount;
        public long Damage { get; }
        public RidgeWatchActivity Activity { get; }
        public int Decisions { get; }
        public int Controllers => InputCount-Decisions-Players;
        public int Players { get; }
        // The fixed diagnostic covers two complete outbound/return journeys.
        // Each return is queued halfway through the preceding outbound leg.
        public const int MovementLegTicks=2*Duel.Rate/3;
        public const int MovementLegs=4;
        public string? MovementProof { get; }
        internal static int MovementStrideMm(Duel game)
        {
            int speed=game.Config.Speed(Hull.Worker,game.Participants[0].Faction);
            Check(speed>0 && speed%Duel.Rate==0,"Movement needs an integral worker stride.");
            for(int seat=1;seat<game.SeatCount;seat++)
                Check(speed==game.Config.Speed(Hull.Worker,game.Participants[seat].Faction),
                    "Movement needs equal worker speeds.");
            return speed/Duel.Rate;
        }
        public int Seed { get; }
        public int Survey { get; }
        public int Winner { get; }
        public string Board { get; }
        public string Rules { get; }
        public bool Staged => source.StagedAtStart;
        public bool Paired { get; }
        public string Controller { get; }
        public string SourceSha256 { get; }
        public string CanonicalHash { get; }
        public string OpeningFingerprint => RecordedMatch.Hex(source.Marks[0].Hash);
        public string FinalFingerprint => source.FinalFingerprint;

        public static RidgeWatchWorkload Read(string path,int active,int participants,int ticks,bool movement=false)
        {
            var bytes=ReadBytes(path);
            return movement ? Movement(bytes,active,participants,ticks,out _) : Read(bytes,active,participants,ticks);
        }

        private static byte[] ReadBytes(string path)
        {
            using var reader=new BinaryReader(File.OpenRead(path));
            long size=reader.BaseStream.Length;
            Check(size>0 && size<=RecordedMatch.FileLimit,"Invalid workload file length.");
            var bytes=reader.ReadBytes((int)size);
            Check(bytes.Length==size && reader.BaseStream.ReadByte()==-1,"Workload length changed while reading.");
            return bytes;
        }

        public static RidgeWatchWorkload Read(byte[] source,int active,int participants,int ticks) =>
            new RidgeWatchWorkload(source,active,participants,ticks,out _);

        internal static RidgeWatchWorkload Movement(byte[] bytes,int active,int participants,int ticks,
            out Duel end,Action<Duel,int>? observe=null) =>
            new RidgeWatchWorkload(bytes,active,participants,ticks,out end,true,observe);

        // The reference writer can consume the fully verified cursor directly.
        internal RidgeWatchWorkload(byte[] bytes,int active,int participants,int ticks,out Duel end,
            bool movement=false,Action<Duel,int>? observe=null)
        {
            Check(active>0 && (participants==RidgeCapacity.PairedSeats || participants==RidgeCapacity.Participants)
                && ticks>0,"Missing or invalid workload counts.");
            source=RecordedMatch.Read(bytes);
            Check(Staged && source.WorldScale && StartTick==1 && source.Marks[0].Applied==0 &&
                EndTick-StartTick==ticks,"Expected a complete staged Watch cut from tick one.");
            Seed=source.Seed ?? throw new InvalidDataException("Missing workload seed.");
            // The default fork already includes that tick's orders. Verification
            // and live execution both start before the first order or decision.
            var cursor=source.Open(StartTick,0);
            var game=cursor.Game;
            SeatCount=game.SeatCount;
            Paired=game.Participants.Paired;
            Check(SeatCount==participants && !Paired && game.CanWatch && game.BothReady &&
                game.Map==Arena.Ridge && !game.Solo && game.Winner==RidgeOutcome.Playing &&
                game.Config.Capacity==MobileAt(active,participants,0),
                "Wrong deployment, capacity or Watch audience.");
            game.CheckWatchOpening(active,movement ? RidgeController.Human : RidgeController.Computer);
            Board=game.BoardCode;
            Rules=game.Config.Digest;
            Controller=game.Participants[0].Controller.ToString();
            var initial=game.WatchReport(RidgeWatch.All);
            Survey=initial.Layout.BoardVersion;
            openingSerial=initial.EventSerial;
            foreach(var unit in initial.Contacts)
            {
                if(!RidgeStats.Mobile(unit.Kind)) continue;
                Check((uint)unit.Seat<SeatCount && unit.Health>0 && opening.TryAdd(unit.Id,(unit.X,unit.Y)),
                    "Invalid mobile in workload opening.");
            }
            Check(opening.Count==active,"Incomplete Full opening roster.");
            if(movement)
            {
                Check(active>=SeatCount && ticks==MovementLegs*MovementLegTicks &&
                    InputCount==(long)active*MovementLegs && source.SnapshotEvery==2*MovementLegTicks &&
                    source.FingerprintEvery==MovementLegTicks,"Incomplete movement workload.");
                int stride=MovementStrideMm(game);
                Players=InputCount;
                for(int seat=0;seat<SeatCount;seat++)
                {
                    var p=game.Participants[seat];
                    Check(p.Team==p.Bank && p.Control==0 && p.Sight==0 && p.Neutral==0,
                        "Movement requires bank teams without grants.");
                }
                game.StartWatchActivity();
                for(int elapsed=0;elapsed<=ticks;elapsed++)
                {
                    int at=StartTick+elapsed;
                    if(elapsed!=0) cursor.Advance(at,source.Position(at,beforeOrders:true));
                    game.CheckMovementRows(source,active,stride,elapsed);
                    observe?.Invoke(game,elapsed);
                }
                long distance=checked((long)active*ticks*stride);
                MovementProof=FormattableString.Invariant($"{Players},{MovementLegTicks},{stride},{Players},{Players},{distance}");
            }
            else
            {
                var decided=new bool[SeatCount];
                foreach(var input in source.Inputs)
                {
                    Check((uint)input.Seat<SeatCount && input.Tick<EndTick &&
                        (input.Origin is InputOrigin.Decision or InputOrigin.Controller),
                        "Expected only AI inputs before the final tick.");
                    if(input.Origin!=InputOrigin.Decision) continue;
                    Decisions++;
                    if(input.Tick==StartTick) decided[input.Seat]=true;
                }
                for(int seat=0;seat<SeatCount;seat++)
                    Check(decided[seat],$"Missing opening AI decision for seat {seat}.");
                game.StartWatchActivity();
                cursor.Advance(EndTick,InputCount);
            }
            end=cursor.Game;
            Activity=end.WatchActivity;
            Check(Activity.Steps==ticks,"Incomplete staged activity interval.");
            Winner=end.Winner;
            var last=end.WatchReport(RidgeWatch.All);
            Damage=end.WatchDamage;
            if(movement)
                Check(Winner==RidgeOutcome.Playing && Moved(last)==0 && EventDelta(last)==0 && Damage==0 &&
                    Activity.Movement==active && Activity.Directed==active && Activity.Sensing==active &&
                    Activity.Minimum==active && Activity.Maximum==active && Activity.Actors==active &&
                    Activity.ActorTicks==(long)active*ticks && Activity.Combat==0 && Activity.Economy==0,
                    "Movement requires every worker on every step without combat or economic actions.");
            else
                Check(Moved(last)>0 && EventDelta(last)>0 && Damage>0,
                    "The workload must include movement and positive combat damage.");
            SourceSha256=RecordedMatch.Hex(MatchRecording.Fingerprint(bytes)).ToLowerInvariant();
            CanonicalHash=source.WorkloadHash();
        }

        public RidgeWatch Open(out MatchRecording journal)
        {
            var game=source.Fork(StartTick,0);
            game.StartWatchActivity();
            var watch=Players>0 ? RidgeWatch.MovementControl(game,source.Timeline) : new RidgeWatch(game);
            watch.LiveStop=EndTick;
            journal=game.Record(source.SnapshotEvery,source.FingerprintEvery,watch:true);
            return watch;
        }

        public RecordedMatch Validate(RidgeWatch live,MatchRecording journal,out RidgeWatchActivity activity)
        {
            // The final state can agree even if a fresh controller now skips a
            // refused command. Keep the recorded and live cursors distinct.
            InvalidDataException Mismatch(string detail) => new InvalidDataException(
                FormattableString.Invariant($"Staged {(Players==0 ? "fresh AI" : "human orders")} mismatch. Actual tick={live.Tick} inputs={live.Applied} winner={live.Winner} seats={live.SeatCount} playback={live.Playback}. Expected tick={EndTick} inputs={InputCount} winner={Winner} seats={SeatCount} playback=False. {detail}"));
            if(live.Playback || live.SeatCount!=SeatCount || live.Tick!=EndTick ||
                live.Applied!=InputCount || live.Winner!=Winner) throw Mismatch("Publication or input position.");
            var result=live.CaptureAfterBatch(journal);
            activity=live.WorkloadActivity;
            if(!Activity.Same(activity)) throw Mismatch($"Actor activity differs. Actor steps {activity.ActorTicks}, expected {Activity.ActorTicks}.");
            if(live.WorkloadDamage!=Damage) throw Mismatch($"Damage {live.WorkloadDamage}, expected {Damage}.");
            if(result.FinalFingerprint!=FinalFingerprint)
                throw Mismatch($"Final state {result.FinalFingerprint}, expected {FinalFingerprint}.");
            string canonical=result.WorkloadHash();
            if(canonical!=CanonicalHash)
                throw Mismatch($"Inputs or checkpoints {canonical}, expected {CanonicalHash}.");
            return result;
        }

        // Replay the reference once at admission. A completed file must decode
        // to that same canonical body, including every order and checkpoint.
        // Read from disk before issuing its receipt, outside the live clock.
        public byte[] ReadCompletedCycle(string path)
        {
            var bytes=ReadBytes(path);
            CheckSaved(bytes,CanonicalHash);
            return bytes;
        }

        private static RecordedMatch CheckSaved(byte[] data,string expected)
        {
            var saved=RecordedMatch.Read(data);
            Check(saved.StagedAtStart && expected==saved.WorkloadHash(),
                "Saved workload differs from the captured staged journal.");
            return saved;
        }

        // A failed worker may recover only its opening checkpoint or an
        // earlier complete prefix. Verify the bytes without returning a
        // playable archive or treating a prefix as a completed workload.
        public static void VerifySaved(RecordedMatch expected,byte[] data)
        {
            Check(expected.StagedAtStart,"Expected a staged workload.");
            CheckSaved(data,expected.WorkloadHash()).Verify();
        }

        private void RequireFull(DuelView full)
        {
            Check(full.PublicAudience && full.Tick==EndTick && full.SeatCount==SeatCount &&
                full.Winner==Winner && full.Paired==Paired && full.Layout.Code==Board &&
                full.Layout.BoardVersion==Survey && full.Config.Digest==Rules && full.CombatRules==source.CombatRules &&
                full.GuardSpeedMmPerSecond==source.GuardSpeedMmPerSecond,
                "Expected the final Full observation for this workload.");
        }

        public int Mobile(DuelView full)
        {
            RequireFull(full);
            int count=0;
            foreach(var actor in full.Contacts)
                if(RidgeStats.Mobile(actor.Kind) && actor.Health>0) count++;
            return count;
        }

        public int Moved(DuelView full)
        {
            RequireFull(full);
            int count=0;
            foreach(var actor in full.Contacts)
                if(RidgeStats.Mobile(actor.Kind) && actor.Health>0 && opening.TryGetValue(actor.Id,out var old) &&
                    (actor.X!=old.X || actor.Y!=old.Y)) count++;
            return count;
        }

        public long EventDelta(DuelView full)
        {
            RequireFull(full);
            return full.EventSerial-openingSerial;
        }

        internal static string Digest(Action<BinaryWriter> write)
        {
            using var hash=SHA256.Create();
            using(var sink=new CryptoStream(Stream.Null,hash,CryptoStreamMode.Write))
            using(var writer=new BinaryWriter(new BufferedStream(sink)))
                write(writer);
            return RecordedMatch.Hex(hash.Hash!);
        }

        // A local observation control, separate from the authoritative archive
        // and each private wire packet. Full is never sent through DuelWire.
        public string FullDigest(DuelView full)
        {
            RequireFull(full);
            return ObservationHash(full);
        }

        internal static string ObservationHash(DuelView full)
        {
            Check(full.PublicAudience,"Expected a Full Watch observation.");
            // Preserve prior digests. Even a quiet flight profile must
            // identify the launch speed and mounted geometry in effect.
            RidgeImpactResult.Validate(full.CombatRules);
            bool typed=full.CombatRules!=RidgeCombatRules.Original;
            bool transit=full.CombatRules.Travels();
            Check(transit ? Duel.SupportsTransitSurvey(full.Layout) && Duel.GuardProjectileSpeed.Accepts(full.GuardSpeedMmPerSecond) :
                full.GuardSpeedMmPerSecond==0,"Wrong projectile profile in Full observation.");
            return Digest(w=>{
                if(typed) w.Write((byte)full.CombatRules);
                if(transit)
                {
                    w.Write(full.Layout.BoardVersion);
                    w.Write(RidgeMountGeometry.AimRevision);
                    w.Write(RidgeMountGeometry.Identity);
                    w.Write(full.GuardSpeedMmPerSecond);
                }
                w.Write(full.Tick); w.Write(full.Winner); w.Write(full.ActiveMask);
                w.Write(full.Layout.Code); w.Write(full.Config.Digest); w.Write(full.SeatCount);
                foreach(var p in full.Participants)
                {
                    w.Write(p.Team); w.Write(p.Bank); w.Write((int)p.Faction); w.Write((int)p.Controller);
                }
                w.Write(full.Contacts.Length);
                foreach(var a in full.Contacts)
                {
                    w.Write(a.Id); w.Write(a.Seat); w.Write((int)a.Kind); w.Write((int)a.Detail.Mode);
                    w.Write(a.Detail.Target); w.Write(a.Detail.Left); w.Write(a.Detail.Total);
                    w.Write(a.Detail.Deployed); w.Write(a.Detail.Fitted); w.Write(a.Detail.Offline);
                    if(full.CombatRules==RidgeCombatRules.Braced && a.Kind==Hull.Patrol)
                        w.Write((byte)a.Detail.DamagedBraces);
                    w.Write(a.X); w.Write(a.Y); w.Write(a.Heading); w.Write(a.FaceX); w.Write(a.FaceY);
                    w.Write(a.Health); w.Write(a.Maximum); w.Write(a.TargetX); w.Write(a.TargetY);
                    w.Write(a.FiringAt); w.Write(a.AttackId); w.Write((int)a.State); w.Write((int)a.Duty);
                    w.Write(a.BuildTicks); w.Write(a.FieldStage); w.Write(a.QueueTicks); w.Write(a.Queued);
                    w.Write(a.WorkTicks); w.Write(a.Cargo); w.Write(a.CargoKind); w.Write(a.RepairId);
                }
                // Original and District hashed signed 32-bit cursors. Reject
                // an impossible legacy value instead of truncating its high bits.
                void Cursor(long value)
                {
                    if(transit) w.Write(value);
                    else w.Write(checked((int)value));
                }
                Cursor(full.EventSerial); Cursor(full.EffectsThrough); w.Write(full.Events.Length);
                foreach(var e in full.Events)
                {
                    Cursor(e.Serial); w.Write(e.Tick); w.Write(e.Source); w.Write(e.Target);
                    w.Write(e.X); w.Write(e.Y); w.Write(e.TX); w.Write(e.TY);
                    w.Write(e.Damage); w.Write(e.Repaired); w.Write(e.Lethal);
                    if(typed) w.Write((byte)e.Outcome);
                    if(full.CombatRules==RidgeCombatRules.Braced) w.Write((byte)e.Brace);
                    if(transit)
                    {
                        w.Write((byte)e.Phase); w.Write(e.LaunchSerial);
                        w.Write(e.Z); w.Write(e.TZ);
                        if(e.Phase==RidgeEventPhase.Launch)
                        {
                            w.Write(e.BoreX); w.Write(e.BoreY); w.Write(e.BoreZ);
                        }
                    }
                }
            });
        }
    }
}
#endif
