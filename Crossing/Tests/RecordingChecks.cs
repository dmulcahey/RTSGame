#nullable enable
using System;
using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;

namespace Crossing
{
    public sealed partial class RecordedMatch
    {
        internal static Stream BodySink(DeflateStream stream) => new CompressedBody(stream);

        // Test oracle for the original one-shot compression and envelope. Only
        // WriteBody owns field order. Compare every byte, including the digest.
        internal byte[] BufferedArchive(out int length)
        {
            using var output = new MemoryStream();
            using var writer = new BinaryWriter(output);
            writer.Write(Magic);
            writer.Write(SourceVersion);
            writer.Write(Duel.SimulationVersion);
            writer.Write(StateVersion);
            writer.Write(RidgeConfig.Version);
            writer.Write(RidgeMap.Version);
            writer.Write(Duel.Rate);
            using var body = new MemoryStream();
            using (var data = new BinaryWriter(body, System.Text.Encoding.UTF8, true)) WriteBody(data);
            MatchStream.Check(body.Length <= MaximumBytes, "Match is too large.");
            length = (int)body.Length;
            writer.Write(body.Length+Marks.Sum(m=>(long)m.Savings));
            writer.Write(length);
            using (var compressed = new DeflateStream(output, CompressionLevel.Fastest, true))
            {
                body.Position = 0;
                body.CopyTo(compressed);
            }
            writer.Write(MatchRecording.Fingerprint(output.ToArray()));
            MatchStream.Check(output.Length <= FileLimit, "Compressed match is too large.");
            return output.ToArray();
        }
    }

    public sealed partial class MatchRecording
    {
        internal static Stream FingerprintSink(SHA256 hash) => new StateDigest(hash);
        internal byte[]? DecisionStorage => decisions?.Bytes.GetBuffer();

        // Inspect private storage without changing any archive or player file.
        internal byte[] ControllerBlock(int index, byte[]? replace = null)
        {
            var item = inputs[index];
            if (replace != null) inputs.Current.SetForTest(index,WithState(item,replace));
            return item.Data!;
        }
    }

    public sealed partial class Duel
    {
        internal bool PassingWorker(int mover,int blocker,bool equipment) =>
            Find(mover) is { Kind: Hull.Worker, Stalled: > 0 } worker &&
            worker.AvoidId==blocker && Math.Abs(worker.Turn)==1 &&
            CurrentPassages.FreePlacement && (CurrentPassages.Supports.Length>0)==equipment;

        // The platform BinaryWriter remains the byte oracle. Only Transfer
        // knows the field order, collection limits and reference identities.
        internal void CheckpointOracle(Stream sink)
        {
            using var writer=new BinaryWriter(sink,System.Text.Encoding.UTF8,true);
            Transfer(new MatchStream(writer),this,Scale);
        }

        internal static void CheckAbsentOrders()
        {
            var actor=new Unit(1,0,Hull.Worker,0,0,Side.Custodians);
            var row=actor.ArchiveReport();
            using var bytes=new MemoryStream(sizeof(byte));
            using var writer=new BinaryWriter(bytes);
            var io=new MatchStream(writer);
            Unit.PendingOrders.Transfer(io,actor,ref row);
            bytes.SetLength(0);
            long start=GC.GetAllocatedBytesForCurrentThread();
            Unit.PendingOrders.Transfer(io,actor,ref row);
            if(GC.GetAllocatedBytesForCurrentThread()!=start || bytes.Length!=1 || bytes.GetBuffer()[0]!=0)
                throw new InvalidOperationException("An absent queue allocated a closure or changed its presence flag.");
        }

        internal void StageDecisionSize(int count) => (opponents[0]??=new RidgeOpponent()).StageSize(count);
        private sealed partial class RidgeOpponent
        {
            internal void StageSize(int count)
            {
                search.Clear();
                for(int i=0;i<count;i++) search.Add(new Observation(i,-i) { Last=i });
            }
        }
    }

    public static partial class DuelChecks
    {
        // The recording suite owns this bounded check. Revisit the fill
        // bound if the codec gains primitives wider than its 64-bit fields.
        private sealed class CheckpointSink : MatchOutput
        {
            private readonly byte[] reference;
            private readonly bool fail;
            internal int Calls;
            internal CheckpointSink(byte[] reference,bool fail=false)
            {
                this.reference=reference;
                this.fail=fail;
            }
            protected override void Append(byte[] buffer,int offset,int count,long nextLength)
            {
                const int page=RecordedMatch.ArchiveBuffer.PageSize;
                Require(count>0 && count<=page && nextLength<=reference.Length &&
                    (nextLength==reference.Length || count>page-sizeof(ulong)) &&
                    buffer.AsSpan(offset,count).SequenceEqual(reference.AsSpan((int)Length,count)),
                    "Checkpoint split into tiny writes, changed bytes or exposed page padding");
                if(++Calls==2 && fail) throw new InvalidDataException("Injected checkpoint write failure.");
            }
        }

        private static void CheckpointBlocks(Duel game,byte[] reference)
        {
            using var broken=new CheckpointSink(reference,fail:true);
            RejectRecording(()=>game.WriteState(broken),"failure on second checkpoint page");
            Require(broken.Calls==2,"Retried a failed page or flushed a partial checkpoint");
            using var valid=new CheckpointSink(reference);
            game.WriteState(valid);
            Require(valid.Length==reference.Length && valid.Calls>=2,"Lost a checkpoint tail after failure");
            Console.WriteLine($"PASS checkpoint bytes {valid.Length}, writes {valid.Calls}, rejected failed page and recovered");
        }

        private enum SignedCode : short { Negative=-1 }
        internal static void CheckEnumEncoding()
        {
            const int count=byte.MaxValue+1;
            using var stream=new MemoryStream((count+1)*sizeof(int));
            using var writer=new BinaryWriter(stream);
            var io=new MatchStream(writer);
            var code=Hull.Worker;
            io.Field(ref code);
            stream.SetLength(0);
            long start=GC.GetAllocatedBytesForCurrentThread();
            for(int i=0;i<count;i++)
            {
                code=(Hull)i;
                io.Field(ref code);
            }
            Require(GC.GetAllocatedBytesForCurrentThread()==start,"Boxed a byte enum while writing a checkpoint");
            var signed=SignedCode.Negative;
            io.Field(ref signed);
            for(int i=0;i<=count;i++)
                Require(BinaryPrimitives.ReadInt32LittleEndian(stream.GetBuffer().AsSpan(i*sizeof(int)))==
                    (i==count ? (int)signed : i),"Enum width, sign or byte order changed");
        }

        private static void DecisionStorageChecks()
        {
            var game=StorageGame();
            using var journal=game.Record();
            void Add(int n)
            {
                game.StageDecisionSize(n);
                journal.Decision(0);
                Require(journal.Input(journal.InputCount-1).Data!.SequenceEqual(game.OpponentBytes(0)) &&
                    journal.DecisionStorage!.All(b=>b==0),"private controller scratch leaked or changed bytes");
            }
            Add(1);
            var small=journal.DecisionStorage!;
            int many=RecordedMatch.ArchiveBuffer.PageSize/sizeof(int);
            Add(many);
            var grown=journal.DecisionStorage!;
            int large=journal.InputCount-1;
            var frozen=journal.Freeze();
            var expected=game.SaveState();
            using var oracle=new MemoryStream();
            game.CheckpointOracle(oracle);
            Require(!ReferenceEquals(small,grown) && grown.Length>small.Length && small.All(b=>b==0) &&
                expected.Length>RecordedMatch.ArchiveBuffer.PageSize && oracle.ToArray().SequenceEqual(expected),
                "checkpoint did not grow across page boundaries");
            CheckpointBlocks(game,expected);
            Add(many);
            Require(ReferenceEquals(journal.ControllerBlock(large),journal.ControllerBlock(large+1)),
                "repeated decision retained another body");
            Add(2);
            Add(many);
            Add(1);
            Require(ReferenceEquals(grown,journal.DecisionStorage) &&
                !ReferenceEquals(grown,journal.ControllerBlock(large)) &&
                frozen.Open(frozen.End).Game.SaveState().SequenceEqual(expected),
                "controller growth, shrink or retained prefix aliased scratch");

            var cut=journal.Freeze();
            var cursor=cut.Open(cut.At(game.Tick,0));
            var good=journal.ControllerBlock(large);
            Require(good[0]>1,"missing packed decision control");
            journal.ControllerBlock(large,good[..^1]);
            try
            {
                RejectRecording(()=>cursor.Seek(cut.End),"short decision in borrowed replay");
                RejectRecording(()=>cursor.Seek(cut.End),"repeated invalid borrowed replay");
            }
            finally { journal.ControllerBlock(large,good); }
            var reader=cursor.Decisions;
            Require(reader!=null && reader.Length==0,"failed replay retained controller bytes");
            cursor.Seek(cut.End);
            Require(ReferenceEquals(reader,cursor.Decisions) && reader!.Length==0,
                "replay retry allocated another reader or retained controller bytes");
            var bytes=cut.Export().Encode();
            journal.Dispose();
            Require(journal.DecisionStorage==null && grown.All(b=>b==0) &&
                cursor.Game.SaveState().SequenceEqual(game.SaveState()) &&
                cut.Export().Encode().SequenceEqual(bytes) &&
                RecordedMatch.Read(bytes).Fork(game.Tick).SaveState().SequenceEqual(game.SaveState()),
                "controller retry, disposal or archive replay changed authoritative bytes");
            Console.WriteLine($"PASS controller scratch grew {small.Length} to {grown.Length}, reused after shrink, checkpoint {expected.Length}");
        }

        private const int RecordingWatchSeed=68231,RecordingWatchDraw=7;
        private const int RecordingWatchSnapshot=701,RecordingWatchFingerprint=107;
        private const int RecordingWatchCut=5*RecordingWatchSnapshot,RecordingWatchEnd=4561;
        internal sealed record RecordingWatchInputs(int Tick,int Applied);

        private static void AdvanceRecordingWatch(Duel game,int through)
        {
            for (int i=game.Tick;i<through;i++)
            {
                game.WatchTick((i & 2) != 0);
                if (i % 11 == 0) _ = game.WatchReport(i % 3 - 1);
            }
            Require(game.Tick==through,"Watch stopped before the recorded boundary");
        }

        internal static (Duel Game,RecordingWatchInputs Inputs) AuthorRecordingWatchPrefix()
        {
            var survey=Scenario.Situation.Proposals(RidgeMap.Generate(RecordingWatchSeed));
            var game=new Duel(Arena.Ridge,Side.FarShore,Side.Custodians,survey:survey,deployments:RecordingWatchDraw);
            var recorder=Scenario.Record(game,RecordingWatchSnapshot,RecordingWatchFingerprint,
                watch:true,seed:RecordingWatchSeed);
            AdvanceRecordingWatch(game,RecordingWatchCut);
            Console.WriteLine($"WATCH_PREFIX tick={game.Tick} applied={recorder.InputCount}");
            return (game,new RecordingWatchInputs(game.Tick,recorder.InputCount));
        }

        internal static bool AtRecordingWatchPrefix(Duel game,RecordingWatchInputs inputs) =>
            inputs.Tick==RecordingWatchCut && inputs.Applied>0 && game.Tick==inputs.Tick && game.Map==Arena.Ridge &&
            game.Participants.SameAs(RidgeRoster.Pair(Side.FarShore,Side.Custodians,false)) &&
            game.StartDraw==RecordingWatchDraw && game.SourceSeed==RecordingWatchSeed && !game.StagedSource &&
            game.CanWatch && !game.Paused && game.AllActiveSeatsReady && game.Winner==RidgeOutcome.Playing &&
            game.Config.Equals(RidgeConfig.Standard) &&
            game.CheckpointTerrain.MatchesDraw(RecordingWatchSeed,false,game.Config.CoverCount);

        internal static void VerifyRecordingWatchPrefixHistory(Duel game,RecordedMatch cut)
        {
            var last=cut.Marks[^1];
            Require(!cut.Staged && cut.Seed==RecordingWatchSeed && cut.StartTick==0 && cut.EndTick==game.Tick &&
                cut.SnapshotEvery==RecordingWatchSnapshot && cut.FingerprintEvery==RecordingWatchFingerprint &&
                cut.CheckpointCount==1+RecordingWatchCut/RecordingWatchSnapshot && last.HasState &&
                last.Tick==RecordingWatchCut && last.Applied==cut.InputCount &&
                cut.Inputs.All(i=>i.Origin is InputOrigin.Controller or InputOrigin.Decision) &&
                cut.Inputs.Count(i=>i.Origin==InputOrigin.Controller)>5 &&
                cut.Inputs.Count(i=>i.Origin==InputOrigin.Decision)>5,
                "The saved Watch prefix changed its real controller history or scheduled checkpoints");
            var readiness=cut.Inputs.Where(i=>i.Origin==InputOrigin.Controller &&
                i.Tick==0 && i.Order.Action==Maneuver.Commit).ToArray();
            Require(readiness.Length==2 && readiness.Select(i=>i.Seat).SequenceEqual(new[]{0,1}) &&
                readiness.All(i=>i.Accepted && i.Order.Same(Ready)),
                "The saved Watch prefix did not preserve the original controller deployment order");
        }

        internal static void RecordingChecks()
        {
            var (game,inputs)=Scenario.Situation.Load<RecordingWatchInputs>("recording-watch-prefix",
                startGameplay:false);
            using var recorder=game.Recording!;
            Require(recorder.InputCount==inputs.Applied,"Watch continuation lost the original input cursor");
            using (Scenario.TimedGameplay(game,"recording-watch-suffix")) AdvanceRecordingWatch(game,RecordingWatchEnd);
            var original = recorder.Capture();
            StreamingFingerprint(game, original);
            var bytes = CheckedArchive(original, measure:true);
            var match = RecordedMatch.Decode(bytes);
            Require(match.Seed == RecordingWatchSeed && match.StartTick == 0 && match.EndTick == game.Tick &&
                match.CheckpointCount == 7 && match.FingerprintEvery == RecordingWatchFingerprint &&
                match.SnapshotEvery == RecordingWatchSnapshot && original.FinalFingerprint == match.FinalFingerprint,
                "Lost match metadata");
            match.Verify();
            int orders = match.Inputs.Count(i => i.Origin == InputOrigin.Controller);
            int plans = match.Inputs.Count(i => i.Origin == InputOrigin.Decision);
            Require(orders > 5 && plans > 5 && match.Inputs.Any(i => i.Order.Action == Maneuver.Commit &&
                i.Origin == InputOrigin.Controller && i.Tick == 0), "Controller decisions or attempts lost");
            var cursor = match.Open(2214);
            Require(cursor.RestoredTick == 2103 && cursor.Tick == 2214 && cursor.Game.StartDraw == RecordingWatchDraw,
                "Nearest preceding checkpoint");
            var terrain=cursor.Game.CheckpointTerrain;
            cursor.Seek(73);
            Require(cursor.RestoredTick == 0 && cursor.Tick == 73, "Rewind before first checkpoint");
            cursor.Seek(match.EndTick);
            Require(cursor.Game.SaveState().SequenceEqual(game.SaveState()), "Last checkpoint suffix disagrees");
            Duel Branch(int tick) => match.Timeline.Open(match.Timeline.At(tick,-1),terrain).Game;
            var alternative = Branch(2231);
            using (Scenario.TimedGameplay(alternative,"recording-first-fork")) alternative.WatchTick();
            var expected = Branch(2231);
            using (Scenario.TimedGameplay(expected,"recording-second-fork")) expected.WatchTick();
            Require(alternative.SaveState().SequenceEqual(expected.SaveState()), "Restored controller memory");
            bool conceded;
            using (Scenario.TimedGameplay(alternative,"recording-fork-withdrawal"))
                conceded=alternative.Apply(1,new Directive(Maneuver.Concede));
            Require(conceded && alternative.Winner == 0 &&
                Branch(2232).Winner == -1 && game.Winner == -1, "Fork wrote through");
            int count = match.InputCount;
            // Keep the live recorder attached through the independent fork and archive checks.
            using (Scenario.TimedGameplay(game,"recording-live-continuation")) game.WatchTick();
            Require(match.InputCount == count && match.EndTick == RecordingWatchEnd, "Live continuation changed sealed history");

            static void Reject(byte[] bad, string reason)
            {
                try { RecordedMatch.Decode(bad); throw new Exception("Accepted " + reason); }
                catch (InvalidDataException) { }
            }
            // A stale envelope with an intact checksum must fail schema
            // admission. Plain bit flips below also exercise digest checks.
            foreach (int offset in new[]{1,2,3,4,5})
            {
                var stale = bytes.ToArray();
                int at = offset * sizeof(int);
                BinaryPrimitives.WriteInt32LittleEndian(stale.AsSpan(at),
                    BinaryPrimitives.ReadInt32LittleEndian(stale.AsSpan(at))-1);
                var digest = MatchRecording.Fingerprint(stale[..^SHA256.HashSizeInBytes]);
                digest.CopyTo(stale,stale.Length-digest.Length);
                Reject(stale,"obsolete envelope field "+offset);
            }
            Reject(bytes[..^1], "short file");
            Reject(bytes.Append((byte)1).ToArray(), "appended data");
            foreach (int n in new[]{0,4,8,12,16,20,24,28,bytes.Length / 2,bytes.Length-1})
            {
                var changed = bytes.ToArray();
                changed[n] ^= 1;
                Reject(changed, "changed archive");
            }
            var first = match.Inputs[0];
            match.Inputs.SetForTest(0,new MatchInput(first.Tick, first.Seat, first.Order, first.Origin, !first.Accepted));
            try { match.Verify(); throw new Exception("Missed divergent acceptance"); }
            catch (InvalidDataException e) { Require(e.Message.Contains("tick 0, operation 0"), "Incorrect first divergence"); }
            Scenario.ObserveOutcome("RecordingChecks",new {
                original.StartTick, original.EndTick, original.CheckpointCount, original.InputCount,
                ControllerOrders = orders, ControllerDecisions = plans,
                ArchiveFingerprint = original.FinalFingerprint, ForkWinner = alternative.Winner, LiveWinner = game.Winner
            });
            Console.WriteLine($"PASS Watch {game.BoardCode}, seed {RecordingWatchSeed}, {orders} controller inputs, {plans} decisions, " +
                $"{match.CheckpointCount} checkpoints, {match.FingerprintCount} fingerprints, {bytes.Length} bytes");
        }

        private static byte[] CheckedArchive(RecordedMatch match, bool measure = false)
        {
            long start = GC.GetAllocatedBytesForCurrentThread();
            var expected = match.BufferedArchive(out int length);
            long middle = GC.GetAllocatedBytesForCurrentThread();
            var actual = match.Encode();
            long buffered = middle - start, streamed = GC.GetAllocatedBytesForCurrentThread() - middle;
            Require(expected.SequenceEqual(actual),
                $"Streamed archive v{match.SourceVersion} changed at checkpoint interval {match.SnapshotEvery}");
            if (measure)
            {
                Require(buffered - streamed >= length, "Archive encoding still allocates an uncompressed body");
                Console.WriteLine($"PASS identical archive, body {length} bytes, file {actual.Length} bytes, " +
                    $"allocated {buffered} buffered, {streamed} streamed");
            }
            return actual;
        }

        private static void CheckSinkLimit(Stream sink, byte[] chunk, int limit, string label)
        {
            for (int remaining = limit; remaining > 0; remaining -= chunk.Length)
                sink.Write(chunk, 0, Math.Min(chunk.Length, remaining));
            Require(sink.Length == limit, label + " stopped before the last byte");
            RejectRecording(() => sink.WriteByte(0), "first byte past the " + label + " limit");
            Require(sink.Length == limit, "Rejected byte changed " + label + " length");
        }

        private static void StreamingFingerprint(Duel game, RecordedMatch match)
        {
            // Both paths have run during this match. Compare the same live state and
            // require at least the final snapshot copy to disappear from allocations.
            long start = GC.GetAllocatedBytesForCurrentThread();
            var state = game.SaveState();
            var expected = MatchRecording.Fingerprint(state);
            long middle = GC.GetAllocatedBytesForCurrentThread();
            var actual = MatchRecording.Fingerprint(game);
            long buffered = middle - start, streamed = GC.GetAllocatedBytesForCurrentThread() - middle;
            Require(SHA256.HashData(state).SequenceEqual(expected) &&
                expected.SequenceEqual(actual) && match.Marks[^1].State == null &&
                match.Marks[^1].Hash.SequenceEqual(expected), "Capture changed the canonical checkpoint fingerprint");
            Require(buffered - streamed >= state.Length, "Fingerprint still allocates a checkpoint");

            // Fill the real sink to exactly the legal byte boundary without a giant fixture.
            using var hash = SHA256.Create();
            using var sink = MatchRecording.FingerprintSink(hash);
            CheckSinkLimit(sink, state, Duel.StateLimit, "checkpoint fingerprint");
            using var codec = new DeflateStream(Stream.Null, CompressionLevel.NoCompression);
            using var body = RecordedMatch.BodySink(codec);
            CheckSinkLimit(body, state, RecordedMatch.MaximumBytes, "archive body");
            Console.WriteLine($"PASS canonical fingerprint, state {state.Length} bytes, allocated {buffered} buffered, " +
                $"{streamed} streamed, rejected bytes {Duel.StateLimit + 1} checkpoint and {RecordedMatch.MaximumBytes + 1} archive");
        }

        // An empty support array used to republish unchanged terrain on the
        // first restored tick, resetting the stalled worker's avoidance path.
        // Exercise the empty layer explicitly and repeat with ordinary works.
        internal static void BlockedTurnWithoutWorks() => BlockedTurn(Preset((GridField("worksEnabled"), 0)));
        internal static void BlockedTurnStandard() => BlockedTurn(RidgeConfig.Standard);

        private static void BlockedTurn(RidgeConfig rules)
        {
            var game = new Duel(Arena.Ridge, Side.Custodians, Side.FarShore, rules, deployments:7);
            Require(game.Apply(0, Ready) && game.Apply(1, Ready), "Traffic deployment");
            game.Step();
            // Stage just the centres on the actual surveyed deck. Avoidance
            // must be produced by the real movement order before the cut.
            var view = game.View(0);
            var workers = view.Units.Where(u => u.Seat == 0 && u.Kind == Hull.Worker).Take(2).ToArray();
            int mover = workers[0].Id, blocker = workers[1].Id;
            int gap = game.Scale.Gap(Hull.Worker, Hull.Worker);
            // Follow the surveyed deck axis. The first deck and its world-X
            // extension need not offer three worker gaps of walkable steel.
            var map=view.Layout;
            ((int X,int Y) Start,(int X,int Y) Park,(int X,int Y) Goal) Lane()
            {
                foreach(int id in Enumerable.Range(0,map.PublicCount).Where(map.Open)
                    .OrderByDescending(id=>map.Spans[id].Length))
                {
                    var span=map.Spans[id];
                    int x=map.SpanX(id), y=map.SpanY(id);
                    int Step(double axis)=>Math.Sign(axis)*(int)Math.Ceiling(gap*Math.Abs(axis));
                    int dx=Step(span.Cos), dy=Step(span.Sin);
                    int sx=x-dx, sy=y-dy, tx=x+2*dx, ty=y+2*dy;
                    if(span.Contains(sx,sy) && span.Contains(tx,ty) &&
                        RidgeConvoy.Fits(map,Hull.Worker,x,y) &&
                        RidgeConvoy.Fits(map,Hull.Worker,sx,sy) &&
                        RidgeConvoy.Fits(map,Hull.Worker,tx,ty) &&
                        RidgeConvoy.Clear(map,Hull.Worker,sx,sy,tx,ty))
                        return ((sx,sy),(x,y),(tx,ty));
                }
                throw new InvalidOperationException($"No open worker passing lane on {map.Code}");
            }
            var (start,deck,goal)=Lane();
            Order(game, 0, Maneuver.Stop, blocker);
            Order(game, 0, Maneuver.Stop, mover);
            game.StageReach(blocker, deck);
            game.StageReach(mover, start);
            using var record = game.Record(1, 1);
            March(game, 0, mover, goal);
            game.Step();
            Require(At(Actor(game, 0, blocker), deck) && game.PassingWorker(mover, blocker, rules.WorksEnabled),
                "No active turn against the parked worker");
            int turn = game.Tick;
            var recorded = record.Capture();
            recorded.Verify();
            var cursor = recorded.Open(turn);
            var path = cursor.Game;
            Require(cursor.RestoredTick == turn && path.PassingWorker(mover, blocker, rules.WorksEnabled),
                "Replay missed the active turn checkpoint");
            for (int i = 0; i < 12; ++i)
            {
                game.Step(); path.Step();
                Require(game.SaveState().SequenceEqual(path.SaveState()), $"Worker avoidance changed at {game.Tick}");
            }
            Scenario.ObserveOutcome(rules.WorksEnabled ? nameof(BlockedTurnStandard) : nameof(BlockedTurnWithoutWorks),
                new { rules.WorksEnabled, Turn = turn, cursor.RestoredTick, Live = game.Tick, Replay = path.Tick });
            Console.WriteLine($"PASS verified blocked worker continuation, works={rules.WorksEnabled}, ticks {turn}–{game.Tick}");
        }

        internal static void SyntheticInputs()
        {
            var game = new Duel(Arena.Ridge, Side.Custodians, Side.FarShore);
            using var recorder = game.Record(watch:true);
            game.Step();
            for (int i = 0; i < 121; i++) game.WatchTick();
            recorder.Staged();
            foreach (var kind in new[]{ InputOrigin.IdleStep, InputOrigin.Decision, InputOrigin.Fixture })
            {
                var bad = recorder.Capture();
                int index = bad.Inputs.FindIndex(i => i.Origin == kind);
                Require(index >= 0, "Missing " + kind);
                var old = bad.Input(index);
                bad.Inputs.SetForTest(index,new MatchInput(old.Tick, old.Seat, old.Order, old.Origin, !old.Accepted, old.Data));
                foreach (Action check in new Action[]{ bad.Verify, () => RecordedMatch.Read(bad.Encode()) })
                {
                    try { check(); throw new Exception("Accepted changed " + kind); }
                    catch (InvalidDataException e)
                    { Require(e.Message.Contains($"tick {old.Tick}, operation {index}"), "No divergence location"); }
                }
            }
            Console.WriteLine("PASS rejected changed held step, decision and fixture results");
        }

        private const int ControllerHistorySeed=68231;
        private static readonly string[] ControllerHistoryModes={"normal","wide-base","slow-guard"};
        private static readonly Lazy<RidgeScaleSnapshot> ControllerHistoryWideScale=
            new(() => RidgeScale.Default.With(new RidgeScaleEdit("CU-Base",width:16010)));
        internal sealed record ControllerHistoryInputs(string Mode,int Tick,int Applied,int ChangedWithoutOrders);

        internal static RidgeScaleSnapshot ControllerHistoryScale(string mode) => mode switch
        {
            "normal" or "slow-guard" => RidgeScale.Default,
            "wide-base" => ControllerHistoryWideScale.Value,
            _ => throw new ArgumentException("Unknown controller history arm.",nameof(mode)),
        };

        private static int ControllerHistorySpeed(string mode) =>
            mode=="slow-guard" ? Duel.GuardProjectileSpeed.Min : Duel.GuardProjectileSpeed.Initial;

        private static RidgeConfig ControllerHistoryRules() =>
            CapacityRules(("thinkTicks",60),("reactionTicks",15));

        private sealed class ControllerHistoryProgress
        {
            private readonly byte[][] prior=new byte[RidgeCapacity.PairedSeats][];
            internal int ChangedWithoutOrders { get; private set; }

            internal void Observe(int seat,byte[] state,bool quiet)
            {
                if(quiet && prior[seat]!=null && !state.SequenceEqual(prior[seat])) ++ChangedWithoutOrders;
                prior[seat]=state;
            }

            internal static ControllerHistoryProgress FromPrefix(int count,Func<int,MatchInput> read)
            {
                var progress=new ControllerHistoryProgress();
                MatchInput? previous=null;
                for(int i=0;i<count;i++)
                {
                    var input=read(i);
                    if(input.Origin==InputOrigin.Decision)
                    {
                        bool issued=previous is MatchInput order && order.Origin==InputOrigin.Controller &&
                            order.Tick==input.Tick && order.Seat==input.Seat;
                        progress.Observe(input.Seat,input.Data!,quiet:!issued);
                    }
                    previous=input;
                }
                return progress;
            }
        }

        private static void PlayControllerHistory(Duel game,MatchRecording recording,ControllerHistoryProgress? progress)
        {
            for(int seat=0;seat<RidgeCapacity.PairedSeats;seat++)
            {
                int first=recording.InputCount;
                game.Think(seat);
                if(progress==null || recording.InputCount==first) continue;
                var input=recording.Input(recording.InputCount-1);
                if(input.Origin!=InputOrigin.Decision) continue;
                var state=game.OpponentBytes(seat);
                Require(input.Seat==seat && state.SequenceEqual(input.Data!), "Live controller snapshot drift");
                progress.Observe(seat,state,quiet:recording.InputCount==first+1);
            }
            game.Step();
        }

        internal static (Duel Game,ControllerHistoryInputs Inputs) AuthorControllerHistory(string mode)
        {
            var scale=ControllerHistoryScale(mode);
            var survey=Scenario.Situation.Proposals(RidgeMap.Generate(ControllerHistorySeed).WithScale(scale));
            var game=new Duel(Arena.Ridge,Side.Custodians,Side.FarShore,ControllerHistoryRules(),false,survey,
                guardProjectileSpeed:ControllerHistorySpeed(mode));
            var recording=Scenario.Record(game,MatchRecording.DefaultSnapshotEvery,MatchRecording.DefaultFingerprintEvery,
                seed:ControllerHistorySeed);
            var progress=new ControllerHistoryProgress();
            for(int tick=0;tick<MatchRecording.DefaultSnapshotEvery;tick++) PlayControllerHistory(game,recording,progress);
            return (game,new ControllerHistoryInputs(mode,game.Tick,recording.InputCount,progress.ChangedWithoutOrders));
        }

        internal static bool AtControllerHistoryCut(Duel game,ControllerHistoryInputs inputs,string mode) =>
            inputs.Mode==mode && inputs.Tick==MatchRecording.DefaultSnapshotEvery && game.Tick==inputs.Tick &&
            inputs.Applied>0 && inputs.ChangedWithoutOrders>=0 && game.SourceSeed==ControllerHistorySeed &&
            game.Map==Arena.Ridge && !game.StagedSource && !game.Solo && !game.Paused && game.AllActiveSeatsReady &&
            game.Winner==RidgeOutcome.Playing && game.Participants.SameAs(RidgeRoster.Pair(Side.Custodians,Side.FarShore,false)) &&
            game.Config.Equals(ControllerHistoryRules()) && game.Scale.PhysicalRevision==ControllerHistoryScale(mode).PhysicalRevision &&
            game.GuardSpeedMmPerSecond==ControllerHistorySpeed(mode) &&
            game.CheckpointTerrain.MatchesDraw(ControllerHistorySeed,false,game.Config.CoverCount);

        internal static void VerifyControllerHistoryPrefix(Duel game,RecordedMatch tape,string mode)
        {
            var last=tape.Marks[^1];
            Require(!tape.Staged && tape.Seed==ControllerHistorySeed && tape.StartTick==0 &&
                tape.EndTick==game.Tick && tape.CheckpointCount==2 && last.HasState &&
                last.Tick==game.Tick && last.Applied==tape.InputCount &&
                tape.SnapshotEvery==MatchRecording.DefaultSnapshotEvery &&
                tape.FingerprintEvery==MatchRecording.DefaultFingerprintEvery &&
                tape.Scale.PhysicalRevision==ControllerHistoryScale(mode).PhysicalRevision &&
                tape.GuardSpeedMmPerSecond==ControllerHistorySpeed(mode) &&
                tape.Inputs.All(i=>i.Origin is InputOrigin.Controller or InputOrigin.Decision),
                "Controller setup lost its exact first checkpoint or input history");
            Require(tape.InputCount>RidgeCapacity.PairedSeats,"Controller setup did not reach its real decisions");
            for(int seat=0;seat<RidgeCapacity.PairedSeats;seat++)
            {
                var ready=tape.Input(seat);
                Require(ready.Tick==0 && ready.Seat==seat && ready.Origin==InputOrigin.Controller &&
                    ready.Accepted && ready.Order.Same(Ready),"Controller deployment order changed");
            }
        }

        internal static void ControllerHistory()
        {
            // Exercise default dimensions, a distinct physical revision and a
            // launch speed edit under the same current controller protocol.
            foreach(string mode in ControllerHistoryModes)
            {
                var (game,inputs)=Scenario.Situation.Load<ControllerHistoryInputs>("controller-history-"+mode,
                    startGameplay:false);
                using var recording=game.Recording!;
                var scale=game.Scale;
                int speed=ControllerHistorySpeed(mode);
                var progress=ControllerHistoryProgress.FromPrefix(recording.InputCount,recording.Input);
                Require(recording.InputCount==inputs.Applied && progress.ChangedWithoutOrders==inputs.ChangedWithoutOrders,
                    "Controller continuation lost its exact prior decisions or quiet memory changes");
                var bytes = CheckedArchive(recording.Capture());
                var history = RecordedMatch.Decode(bytes, scale);
                history.Verify();
                Require(history.SourceVersion == RecordedMatch.FileVersion && history.GuardSpeedMmPerSecond == speed &&
                    history.Scale.PhysicalRevision == scale.PhysicalRevision && history.Encode().SequenceEqual(bytes),
                    "Controller archive drift");
                var fork = history.Fork(history.EndTick);
                using var loaded = fork.Continue(history);
                Require(loaded.Capture().Encode().SequenceEqual(bytes), "History changed on Continue");
                // Preserve the original Think and Step interleaving across independent worlds.
                for(int t=0;t<MatchRecording.DefaultSnapshotEvery;t++)
                {
                    using(Scenario.TimedGameplay(game,$"controller-{mode}-source-{t}"))
                        PlayControllerHistory(game,recording,progress);
                    using(Scenario.TimedGameplay(fork,$"controller-{mode}-continued-{t}"))
                        PlayControllerHistory(fork,loaded,null);
                }
                var end = recording.Capture();
                var file = end.Encode();
                var continued = loaded.Capture();
                continued.Verify();
                Require(continued.Encode().SequenceEqual(file) && history.Encode().SequenceEqual(bytes) &&
                    fork.SaveState().SequenceEqual(game.SaveState()), "Continued controller history changed");
                var decisions = Enumerable.Range(0, end.InputCount)
                    .Where(i => end.Input(i).Origin == InputOrigin.Decision).ToArray();
                int full = decisions.Sum(i => end.Input(i).Data!.Length);
                var blocks = decisions.Select(i => recording.ControllerBlock(i)).Distinct().ToArray();
                int retained = blocks.Sum(b => b.Length);
                int inputWidth = RecordedMatch.InputBytes + DirectiveCodec.Size;
                int budget = full + end.InputCount * inputWidth +
                    end.Marks.Sum(m => RecordedMatch.MarkBytes + (m.State?.Length ?? 0));
                Require(progress.ChangedWithoutOrders > 0 && blocks.Length < decisions.Length && retained < full &&
                    decisions.Select(i => end.Input(i).Data).Distinct().Count() == decisions.Length &&
                    decisions.All(i => !ReferenceEquals(end.Input(i).Data, recording.ControllerBlock(i))) &&
                    decisions.Where(i => i < history.InputCount).All(i =>
                        !ReferenceEquals(history.Input(i).Data, loaded.ControllerBlock(i))) &&
                    recording.CapturedBytes == budget && loaded.CapturedBytes == budget,
                    "Missing idle memory, mutable alias, unchanged storage or incorrect canonical cost");
                Console.WriteLine($"PASS v{history.SourceVersion} speed {speed} {decisions.Length} decisions, {progress.ChangedWithoutOrders} changed " +
                    $"without orders, {full} canonical, {retained} retained in {blocks.Length} blocks");
                Console.WriteLine($"Controller v{history.SourceVersion} prior {RecordedMatch.Hex(MatchRecording.Fingerprint(bytes))} " +
                    $"complete {RecordedMatch.Hex(MatchRecording.Fingerprint(file))}");
                using(Scenario.TimedGameplay(game,$"controller-{mode}-unsealed"))
                {
                    PlayControllerHistory(game,recording,progress);
                    PlayControllerHistory(game,recording,progress);
                }
                Require(recording.InputCount > end.InputCount, "Expected unsealed decision");
                RejectControllerChanges(recording, end.InputCount, decisions, file);
                recording.Dispose();
                Require(recording.LastValid().Encode().SequenceEqual(file), "Aborted capture changed its sealed prefix");
                Scenario.ObserveOutcome($"ControllerHistory/{mode}",new {
                    Speed = history.GuardSpeedMmPerSecond, Initial = history.InputCount, Final = end.InputCount,
                    Decisions = decisions.Length, progress.ChangedWithoutOrders, Canonical = full,
                    Retained = retained, Blocks = blocks.Length, Fingerprint = end.FinalFingerprint
                });
            }
        }

        private static void RejectControllerChanges(MatchRecording recorder, int start, int[] decisions, byte[] sealedFile)
        {
            int index = Enumerable.Range(start, recorder.InputCount - start)
                .First(i => recorder.Input(i).Origin == InputOrigin.Decision && recorder.ControllerBlock(i)[0] > 1);
            byte[] good = recorder.ControllerBlock(index);
            void Reject(byte[] bad)
            {
                recorder.ControllerBlock(index, bad);
                try
                {
                    RejectRecording(() => recorder.Input(index), "malformed live decision");
                    RejectRecording(() => recorder.Capture(), "malformed decision in archive");
                    Require(recorder.LastValid().Encode().SequenceEqual(sealedFile), "Malformed tail spoiled sealed history");
                }
                finally { recorder.ControllerBlock(index, good); }
            }
            Reject(good[..^1]);
            Reject(good[..1]);
            int seat = recorder.Input(index).Seat;
            int rival = decisions.First(i => recorder.Input(i).Seat != seat);
            int chain = decisions.First(i => recorder.Input(i).Seat == seat && recorder.ControllerBlock(i)[0] > 1);
            foreach (var (field, value) in new[] { (0, index), (0, rival), (0, chain), (1, int.MaxValue),
                (2, -1), (3, int.MaxValue) })
            {
                var bad = good.ToArray();
                BinaryPrimitives.WriteInt32LittleEndian(bad.AsSpan(1 + field * sizeof(int)), value);
                Reject(bad);
            }
        }

        internal static void ReplayRecovery()
        {
            var game = new Duel(Arena.Ridge, Side.Custodians, Side.FarShore);
            using var recording = game.Record(2, 1, watch:true);
            game.WatchTick();
            var good = recording.Capture();
            var changed = RecordedMatch.Decode(good.Encode());
            // A complete archive can have a divergent non-snapshot fingerprint.
            // Seeking the same endpoint twice must check it twice.
            var end = changed.Marks.Last();
            Require(end.State == null && end.Tick == 1, "Expected a fingerprint after the opening checkpoint");
            end.Hash[0] ^= 1;
            var damaged = RecordedMatch.Decode(changed.Encode());
            var cursor = damaged.Open(0);
            RejectRecording(() => cursor.Seek(end.Tick), "divergent fingerprint");
            RejectRecording(() => cursor.Seek(end.Tick), "repeated divergent seek");
            RejectRecording(() => cursor.Advance(end.Tick, end.Applied), "repeated divergent advance");
            cursor.Seek(0);
            Require(cursor.Game.SaveState().SequenceEqual(good.Fork(0).SaveState()), "Retry poisoned an earlier position");
            var watch = new RidgeWatch(damaged);
            RejectRecording(() => watch.SingleStep(), "divergent Watch step");
            RejectRecording(() => watch.Observe(0), "publication after failed Watch step");
            watch.Seek(0);
            Require(watch.Observe(0).Tick == 0, "Watch did not recover at an earlier position");
            good.Verify();
            var valid = good.Open(0);
            valid.Seek(end.Tick);
            valid.Seek(end.Tick);
            Require(valid.Game.SaveState().SequenceEqual(game.SaveState()), "Valid repeated seek changed state");
            Console.WriteLine("PASS failed cursor retries, Watch recovery and identical repeated seeks");
        }

        internal static void RecordingProvenance()
        {
            const int seed = 5139;
            var map = RidgeMap.Generate(seed);
            var game = new Duel(Arena.Ridge, Side.Custodians, Side.FarShore, survey:map);
            static void RejectSeed(Duel match)
            {
                try
                {
                    using var wrong = match.Record(watch:true, seed:seed + 1);
                    throw new Exception("Overrode the known survey seed");
                }
                catch (ArgumentException e) when (e.ParamName == "seed") { }
                Require(!match.CanWatch && match.Recording == null, "Rejected seed changed the recording audience");
            }
            RejectSeed(game);
            using var owner = game.Record(seed:seed);
            var saved = RecordedMatch.Decode(owner.Capture().Encode());
            var replay = saved.Fork(0);
            RejectSeed(replay);
            var unrelated = new RecordedMatch(saved.Inputs, saved.Marks, saved.SnapshotEvery, saved.FingerprintEvery,
                seed + 1, scale:saved.Scale);
            RejectRecording(() => replay.Continue(unrelated), "continuation with conflicting provenance");
            using var resumed = replay.Continue(saved);
            Require(resumed.Capture().Encode().SequenceEqual(saved.Encode()), "Matching seed changed archive bytes");
            Require(RidgeMap.TryBlueprint(map.Blueprint(),out var chart) && !chart.SourceSeed.HasValue &&
                chart.SameSurvey(map),"Saved public survey changed geometry or inferred a roll seed");
            var imported = new Duel(Arena.Ridge, Side.Custodians, Side.FarShore, survey:chart);
            // The public chart has no private deposit draw. Fork the actual
            // occupied position before the recorder adds any seed annotation.
            var occupied=imported.CaptureCheckpoint();
            using var annotated = imported.Record(seed:seed);
            Require(imported.SourceSeed == null && annotated.Capture().Seed == seed,
                "Lost supplied provenance for an unseeded blueprint");
            var local=imported.CaptureCheckpoint().Restore();
            using var continuation=local.Record();
            Require(imported.SourceSeed==null && local.SourceSeed==seed &&
                continuation.Capture().Encode().SequenceEqual(annotated.Capture().Encode()),
                "Checkpoint lost the annotation or relabeled the original blueprint");
            var journal=annotated.Capture();
            var changed=occupied.Restore();
            Require(changed.Apply(0,Ready) && changed.Tick==journal.EndTick, "Same-tick provenance control");
            var denied=changed.SaveState();
            RejectRecording(()=>changed.Continue(journal),"an unrelated same-tick position on the same survey");
            Require(changed.Recording==null && changed.SourceSeed==null && changed.SaveState().SequenceEqual(denied),
                "Refused continuation changed the position or its provenance");
            var replacement=occupied.Restore();
            using var attached=replacement.Continue(journal);
            Require(replacement.SourceSeed==null && replacement.CaptureCheckpoint().Restore().SourceSeed==seed,
                "Checkpoint lost a resumed journal annotation");
            Console.WriteLine("PASS generated and restored survey identity, continuation and archive bytes");
        }

        internal static void BranchChecks()
        {
            var game = new Duel(Arena.Ridge, Side.Custodians, Side.FarShore, solo:true, survey:RidgeMap.Generate(5139));
            using var capture = game.Record(60, 20, true);
            Require(game.Apply(0, Ready) && game.Apply(1, Ready), "Solo start");
            Advance(game, 119);
            Order(game, 0, Maneuver.Pause, 1);
            int held = capture.InputCount;
            Order(game, 0, Maneuver.Step, 0);
            var saved = RecordedMatch.Decode(capture.Capture().Encode());
            var resumed = saved.Fork(119);
            using var again = resumed.Continue(saved);
            Require(resumed.SourceSeed == 5139, "Lost seed after load");
            game.Step(); resumed.Step();
            Order(game, 0, Maneuver.Pause, 0);
            Order(resumed, 0, Maneuver.Pause, 0);
            Advance(game, 10); Advance(resumed, 10);
            var continued = again.Capture();
            continued.Verify();
            FieldContinuation(continued);
            Require(continued.FinalFingerprint == capture.Capture().FinalFingerprint &&
                continued.InputCount == capture.InputCount && saved.EndTick == 119, "Lost solo history or pending step");
            try { resumed.Continue(saved); throw new Exception("Expected active recorder refusal"); }
            catch (InvalidOperationException) { }
            var mid = continued.Window(119, 127, held);
            mid.Verify();
            Require(mid.Input(0).Order.Action == Maneuver.Step &&
                mid.FinalFingerprint == continued.Window(127, 127).FinalFingerprint, "Held step cut out of clip");
            PressureOpening();
            PreparedPressure();
            var a = continued.Fork(122);
            try { a.Continue(saved); throw new Exception("Accepted an unrelated recording"); }
            catch (InvalidDataException) { }
            var sealedPart = again.LastValid();
            sealedPart.Verify();
            Require(sealedPart.EndTick == 120 && sealedPart.InputCount == held + 1, "Wrong last good operation");

            Scenario.ObserveOutcome("BranchChecks/solo-pending-step-continuation",new {
                Original = saved.EndTick, Final = continued.EndTick, LastValid = sealedPart.EndTick,
                Held = held, SealedInputs = sealedPart.InputCount, continued.FinalFingerprint
            });

            var watched = new Duel(Arena.Ridge, Side.Custodians, Side.FarShore);
            using var watch = watched.Record(watch:true);
            for (int n=0; n<71; n++) watched.WatchTick();
            var position = watch.Capture();
            var practice = position.Practice(70);
            Require(practice.Solo && !position.Fork(70).Solo && practice.Apply(0, new Directive(Maneuver.Pause, 1)),
                "Practice leaked through the source");
            watch.Staged();
            var staged = RecordedMatch.Read(watch.Capture().Encode());
            staged.Verify();
            RejectRecording(() => staged.PressureControl(RidgeMap.Reference, Side.Custodians, RidgeConfig.Standard, 0),
                "staged field pressure source");
            var fork = staged.Fork(71);
            using var replay = fork.Record();
            var copy = replay.Capture();
            Require(copy.Staged && copy.InputCount == 0, "Lost fixture provenance");
            try { RecordedMatch.Decode(copy.Encode()); throw new Exception("Re-recorded fixture reached player"); }
            catch (InvalidDataException) { }
            try { staged.Practice(70); throw new Exception("Accepted fixture as practice"); }
            catch (InvalidDataException) { }
            Scenario.ObserveOutcome("BranchChecks/watch-practice-isolation",new {
                practice.Solo, practice.Tick, Staged = copy.Staged,
                copy.InputCount, Source = position.EndTick
            });
            Console.WriteLine("PASS save continuation, pending step, recorded window, sealed prefix, practice and fixture isolation");
        }

        // A fresh menu solo on the same public seed redraws private deposits.
        // Field pressure reproduces the production host opening on the played
        // deposits: no Watch audience, West player commit, East controller.
        private static void PressureOpening()
        {
            var rules = RidgeConfig.Standard;
            int seed = ScenarioRules.DefaultSeed;
            var survey = RidgeMap.Generate(seed, coverCount:rules.CoverCount);
            var played = RecordedMatch.Decode(ScenarioRules.Capture(rules, seed, 0, 2, true).Encode());
            played.Verify();
            var evidence = played.Encode();
            Require(played.InputCount > 2 && played.Inputs[0].Origin == InputOrigin.Player &&
                played.Inputs[1].Origin == InputOrigin.Controller, "Host opening lost its controller role or later input");
            static RecordedMatch Stored(RecordedMatch r) => RecordedMatch.Decode(r.Encode());
            var control = played.PressureControl(survey, Side.Custodians, rules, 0);
            Require(control.Seed == seed && control.EndTick == 1 && control.InputCount == 2 &&
                control.Marks[^1].Applied == 2, "Pressure control lost its applied cursor");
            Require(played.Encode().SequenceEqual(evidence), "Pressure check changed the host recording");

            // Independent oracle: the host capture itself, one tick, on the
            // played opening's rows bound to the same seeded survey.
            var identity = default(Duel.CheckpointIdentity);
            played.Marks[0].Inspect(played.Scale, rules, ref identity);
            var terrain = identity.Terrain!.RestoreOpening(survey);
            RecordedMatch Host(RidgeMap map, Side west = Side.Custodians, int starts = 0, int ticks = 1) =>
                Stored(ScenarioRules.Capture(new Duel(Arena.Ridge, west, RidgeSeats.OtherFaction(west), rules, true, map, starts), ticks));
            Require(terrain.SourceSeed == seed && Host(terrain).Encode().SequenceEqual(control.Encode()),
                "Pressure control differs from the host capture");
            played.RequirePressureControl(Stored(control));

            // Each control states its deliberate difference independently,
            // then the typed refusal must follow.
            void Declined(RecordedMatch variant, bool sameOpening, string label)
            {
                Require(variant.Marks[0].Hash.AsSpan().SequenceEqual(played.Marks[0].Hash) == sameOpening,
                    "Pressure control precondition: " + label);
                RejectRecording(() => played.RequirePressureControl(variant), label);
            }
            Declined(Host(terrain, west:Side.FarShore), false, "the other West faction");
            Declined(Host(terrain, starts:1), false, "another start draw");
            Declined(Host(terrain, ticks:2), true, "a later cursor");
            // Distinct fixed private rows on the same seeded survey.
            var rows = new (int Id, int X, int Y)[terrain.SiteTotal];
            var yields = new ushort[terrain.SiteTotal];
            for (int i = 0; i < rows.Length; i++)
            {
                var p = terrain.Site(i);
                rows[i] = (i, p.X, p.Y);
                yields[i] = terrain.DepositYield(i);
            }
            Require(terrain.SameDeposits(survey.WithDeposits(rows, true, yields)), "Reconstructed pressure deposits");
            int other = Array.FindIndex(yields, y => y != yields[0]);
            Require(other > 0, "Pressure deposits need two distinct yields");
            (yields[0], yields[other]) = (yields[other], yields[0]);
            var moved = survey.WithDeposits(rows, true, yields);
            Require(moved.SameSurvey(survey) && !moved.SameDeposits(terrain) && moved.SourceSeed == seed,
                "Fixed pressure deposits are not distinct on the same survey");
            Declined(Host(moved), false, "other fixed private deposits");
            // The former menu writer on the same realized deposits: East as a
            // direct player commit, with and without the Watch audience.
            RecordedMatch Menu(bool watch)
            {
                var menu = new Duel(Arena.Ridge, Side.Custodians, Side.FarShore, rules, solo:true, survey:terrain);
                using var writer = menu.Record(played.SnapshotEvery, played.FingerprintEvery, watch);
                var commit = new Directive(Maneuver.Commit, 1);
                Require(menu.Apply(0, commit) && menu.Apply(1, commit), "Menu opening commits");
                menu.Step();
                return Stored(writer.Capture());
            }
            var direct = Menu(false);
            Require(direct.Inputs[1].Origin == InputOrigin.Player, "Menu East commit origin");
            Declined(direct, true, "an East player commit");
            Declined(Menu(true), false, "the menu Watch audience");
            // Deliberately adversarial copies of the valid control.
            static RecordedMatch Tamper(RecordedMatch r, Func<MatchInput, MatchInput> change)
            {
                var copy = Stored(r);
                copy.Inputs.SetForTest(1, change(copy.Inputs[1]));
                return copy;
            }
            Declined(Tamper(control, e => new MatchInput(e.Tick, 0, e.Order, e.Origin, e.Accepted, e.Data)), true,
                "the wrong seat");
            Declined(Tamper(control, e => new MatchInput(e.Tick, e.Seat, e.Order, InputOrigin.Player, e.Accepted, e.Data)), true,
                "a player in the controller seat");
            Declined(Tamper(control, e => new MatchInput(e.Tick, e.Seat, e.Order, e.Origin, e.Accepted,
                e.Data is { Length: > 0 } d ? d.Select((b, k) => k == 0 ? (byte)(b ^ 1) : b).ToArray() : new byte[] { 1 })), true,
                "altered controller bytes");
            var end = control.Marks[^1];
            Declined(new RecordedMatch(control.Inputs, new[] { control.Marks[0],
                new MatchMark(end.Tick, end.Applied, control.Marks[0].Hash, null) },
                control.SnapshotEvery, control.FingerprintEvery, control.Seed, scale:control.Scale), true,
                "a wrong state at the applied cursor");
            // Factory preconditions, each declined before any control exists.
            var elsewhere = RidgeMap.Generate(seed + 1, coverCount:rules.CoverCount);
            Require(elsewhere.SourceSeed != seed, "Other survey control");
            RejectRecording(() => played.PressureControl(elsewhere, Side.Custodians, rules, 0), "another seeded survey");
            RejectRecording(() => played.PressureControl(survey, Side.Custodians, Preset((GridField("worksEnabled"), 0)), 0),
                "other rules");
            RejectRecording(() => played.PressureControl(survey, Side.FarShore, rules, 0), "another roster");
            var clip = played.Window(1, played.EndTick);
            Require(clip.StartTick == 1, "Rebased pressure control");
            RejectRecording(() => clip.PressureControl(survey, Side.Custodians, rules, 0), "a rebased nonzero start");
            Console.WriteLine("PASS field pressure host control on realized deposits with seat, origin, deposit and cursor controls");
        }

        private static void PreparedPressure()
        {
            var (original, contact) = ScenarioCase.PressureInputs();
            var played = RecordedMatch.ReadPressure(original, false);
            var staged = RecordedMatch.ReadPressure(contact, true);
            var rules = RidgeConfig.Standard;
            var survey = RidgeMap.Generate(ScenarioRules.DefaultSeed, coverCount:rules.CoverCount);
            var control = played.PressureControl(survey, Side.Custodians, rules, 0);
            var paired = staged.PressureControl(survey, Side.Custodians, rules, 0, true);
            Require(paired.Encode().AsSpan().SequenceEqual(control.Encode()), "Different field pressure opening bytes");
            var calm = control.Fork(1).View(0);
            var live = staged.Fork(2).View(0);
            var crew = calm.Units.Where(u => u.Seat == 0 && u.Kind == Hull.Worker).ToArray();
            Require(crew.Length == rules.StartingWorkers && crew.Any(u => u.Id == 5 && u.X == -1298900 && u.Y == -651000)
                && crew.All(u => live.Units.Any(v => v.Id == u.Id && v.Seat == 0 && v.Kind == Hull.Worker &&
                    v.X == u.X && v.Y == u.Y && v.Heading == u.Heading))
                && live.Units.Any(u => u.Id == 22 && u.Seat == 1 && u.Kind == Hull.Depot && u.X == -1281000 && u.Y == -666000),
                "Contact changed the West crew or the requested depot is not visible");
            RejectRecording(() => RecordedMatch.Decode(contact), "staged pressure as ordinary player history");
            RejectRecording(() => RecordedMatch.ReadPressure(original, true), "ordinary pressure as staged");
            RejectRecording(() => RecordedMatch.ReadPressure(contact, false), "staged pressure as unforced combat");
            RejectRecording(() => staged.RequirePressureControl(control), "staged pressure as an ordinary comparison");
            var root = ScenarioFiles.NewFolder("pressure-library");
            try
            {
                var ordinary = new MatchLibrary(Path.Combine(root, "RidgeMatches"));
                var prepared = MatchLibrary.FieldPreparation(Path.Combine(root, "PressureFixture"));
                RejectRecording(() => ordinary.Store("staged", staged), "pressure fixture in a player library");
                RejectRecording(() => prepared.Store("calm", played), "player save in a pressure library");
                var entry = prepared.Store("contact", staged);
                Require(entry.CanResume && prepared.Read(entry.Id).Encode().AsSpan().SequenceEqual(contact),
                    "Field pressure library changed the archive");
                RejectRecording(() => new MatchLibrary(prepared.Folder).Read(entry.Id), "staged container as a player save");
            }
            finally { Directory.Delete(root, true); }
        }

        // One test-only edit places a supported East depot in sight of the
        // existing West battery. The host owns the next decision and all fire.
        internal static RecordedMatch PrepareFieldPressure(RecordedMatch source, int x, int y)
        {
            var rules = RidgeConfig.Standard;
            var survey = RidgeMap.Generate(ScenarioRules.DefaultSeed, coverCount:rules.CoverCount);
            var control = source.PressureControl(survey, Side.Custodians, rules, 0);
            var game = control.Fork(1);
            using var history = game.Continue(control);
            int target = game.StageLandmarkActor(1, Hull.Depot, x, y);
            game.ThinkControllers();
            if (!game.AllActiveSeatsReady) throw new InvalidDataException("Field pressure lost seat readiness.");
            game.Step();
            var prepared = history.Capture();
            prepared.RequirePressureControl(control, true);
            if (game.View(0).Units.SingleOrDefault(u => u.Id == target) is not { Kind: Hull.Depot, Seat: 1 } site ||
                site.X != x || site.Y != y)
                throw new InvalidDataException("The prepared depot is not visible to West at the requested site.");
            return prepared;
        }

        // Watch compares just this link's commands. The same player may have
        // moved and paused before restoring, even at the new order's tick.
        private static void FieldContinuation(RecordedMatch seed)
        {
            var game=seed.Fork(seed.EndTick);
            using var history=game.Continue(seed);
            var crew=game.View(0).Units.Where(u=>u.Seat==0 && u.Kind==Hull.Worker).Take(2).ToArray();
            var march=new Directive(Maneuver.March,crew[0].Id,crew[1].X,crew[1].Y,flags:OrderFlags.Direct);
            var pause=new Directive(Maneuver.Pause,1);
            var resume=new Directive(Maneuver.Pause,0);
            Require(game.Apply(0,march) && game.Apply(0,pause) && game.Apply(0,resume),"Prior field controls");
            var prior=RecordedMatch.Decode(history.Capture().Encode());
            prior.Verify();
            var live=prior.Fork(prior.EndTick);
            using var capture=live.Continue(prior);
            Require(live.Apply(0,march) && live.Apply(0,pause) && live.Apply(0,resume),"Fresh field controls");
            var saved=RecordedMatch.Decode(capture.Capture().Encode());
            saved.Verify();
            var expected=new[]{march,pause,resume};
            var fresh=saved.VerifiedPlayerSuffix(prior,0,expected);
            Require(fresh.Length==3 && fresh.All(row=>row.Tick==prior.EndTick),"Lost same-tick continuation");
            RejectRecording(()=>prior.VerifiedPlayerSuffix(prior,0,expected),"historical orders masking no new input");
            RejectRecording(()=>saved.VerifiedPlayerSuffix(prior,1,expected),"other seat masking no new input");
            var plain=new Directive(Maneuver.March,march.Unit,march.X,march.Y);
            RejectRecording(()=>saved.VerifiedPlayerSuffix(prior,0,new[]{plain,pause,resume}),"lost March intent");
            RejectRecording(()=>saved.VerifiedPlayerSuffix(prior,0,new[]{march,resume,pause}),"reordered continuation");
            Require(live.Apply(0,new Directive(Maneuver.Stop,crew[0].Id)),"Unrelated post-restore order");
            var extra=capture.Capture();
            extra.Verify();
            RejectRecording(()=>extra.VerifiedPlayerSuffix(prior,0,expected),"extra unrelated player input");
            RejectRecording(()=>extra.VerifiedPlayerSuffix(prior,0,new[]{march,pause,resume,march}),
                "unrelated input replacing a missing move");
            // Deliberately corrupt an old directive without touching the
            // published endpoint. Equality of end ticks and hashes is insufficient.
            var wrong=RecordedMatch.Decode(prior.Encode());
            wrong.Inputs.SetForTest(wrong.InputCount-1,wrong.Inputs[^2]);
            RejectRecording(()=>saved.VerifiedPlayerSuffix(wrong,0,expected),"changed restored prefix");
            Console.WriteLine("PASS exact restored field history and same-tick player suffix");
        }

        internal static void PausedRecording()
        {
            var game = new Duel(Arena.Ridge, Side.Custodians, Side.FarShore, solo:true, deployments:7);
            using var recorder = game.Record(10, 2);
            game.Step();
            Require(game.Apply(0, Ready) && game.Apply(1, Ready), "Recording deployment");
            game.Step();
            Order(game, 0, Maneuver.Pause, 1);
            int held = recorder.InputCount;
            game.Step();
            Require(!game.Apply(1, new Directive(Maneuver.Pause)), "Unauthorized unpause");
            bool fog = game.Config.Fog;
            Order(game, 0, Maneuver.Tune, RidgeConfig.FogIndex, fog ? 0 : 1, 0);
            Require(!game.Apply(0, new Directive(Maneuver.Tune, RidgeConfig.FogIndex, fog ? 1 : 0, 0)), "Stale edit accepted");
            Order(game, 0, Maneuver.Step, 0);
            int pending = recorder.InputCount;
            byte[] before = game.SaveState();
            Require(recorder.Capture().Marks[^1].Hash.SequenceEqual(MatchRecording.Fingerprint(before)),
                "Paused admin edit or pending step missing from fingerprint");
            game.Think(1);
            game.Step();
            Require(game.Tick == 2 && game.Paused, "Single step while paused");
            var mark = recorder.LastValid().Marks[^1];
            Require(mark.Tick == game.Tick && mark.State == null &&
                mark.Hash.SequenceEqual(MatchRecording.Fingerprint(game.SaveState())), "Paused fingerprint mark drift");
            Order(game, 0, Maneuver.Pause, 0);
            Advance(game, 27);
            Require(game.Apply(0, new Directive(Maneuver.Concede)), "Terminal recording");
            var archive = RecordedMatch.Decode(CheckedArchive(recorder.Capture()));
            archive.Verify();
            int left = archive.Position(1, true), right = archive.Position(1);
            for (int n = left; n <= right; n++)
                Require(ScenarioCommand.Position(archive, 1, n, -1) == (left, n, right) &&
                    ScenarioCommand.Position(archive, 1, -1, n - left) == (left, n, right),
                    "Watch and replay disagree on a paused operation");
            foreach (var (absolute, relative) in new[] { (left, 0), (right+1, -1), (left-1, -1), (-1, right-left+1) })
            {
                try { ScenarioCommand.Position(archive, 1, absolute, relative); }
                catch (ArgumentException) { continue; }
                throw new InvalidOperationException("Invalid cursor conversion accepted.");
            }
            var first = archive.Fork(1, held);
            Require(first.Paused && first.ConfigRevision == 0 && first.Config.Fog == fog, "Same-tick rewind");
            first.Step();
            Require(first.Tick == 1, "Unrequested step");
            var last = archive.Fork(1, pending);
            Require(last.Paused && last.ConfigRevision == 1 && before.SequenceEqual(last.SaveState()), "Pending-step restore");
            last.Think(1);
            last.Step();
            Require(last.Tick == 2 && last.Paused && last.SaveState().SequenceEqual(
                archive.Fork(2, archive.Position(2, true)).SaveState()), "Step not consumed exactly once");
            Require(archive.Fork(game.Tick).Winner == 1 && archive.Fork(game.Tick, archive.Position(game.Tick,true)).Winner == -1,
                "Terminal branch ordering");
            Scenario.ObserveOutcome("PausedRecording/pause-tune-one-step-and-terminal",new {
                Held = held, Pending = pending, first.ConfigRevision, Stepped = last.Tick,
                Winner = game.Winner, archive.EndTick, archive.InputCount
            });
            Console.WriteLine($"PASS pause, tune, refused edit, pending step, concession, {archive.InputCount} ordered operations");
        }
    }
}
