#nullable enable
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Crossing
{
    public sealed partial class RecordedMatch
    {
        // Give a short real archive a valid digest and a false size. A limit
        // rejection or a short stream must precede allocation of that body.
        internal static void DamageBodyLength(byte[] file,int length)
        {
            System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(Header-sizeof(int)),length);
            int end=file.Length-HashLength;
            ArchiveDigest(file,end).CopyTo(file,end);
        }
    }

    public sealed partial class Duel
    {
        // Stage only the serializer boundary. Salvage and visibility behavior
        // belong to gameplay checks. A larger count must fail before transfer.
        internal void FillSavedWrecks(int count)
        {
            wrecks.Clear();
            for(int i=0;i<count;i++)
                wrecks.Add(new Wreck { Id=i+1, Kind=Hull.Patrol, X=RidgeLayout.OriginX, Y=layout.MainY });
        }

        // Measure on a private copy so the first worker slot remains clear
        // for the full formation. A raw sample is never a recording source.
        internal int SampleWorkerBytes()
        {
            var sample=RestoreState(SaveState());
            int before=sample.ActorBytes().Length;
            sample.StorageSlots(0,Hull.Worker,1);
            return sample.ActorBytes().Length-before;
        }

        // Codec stress only. Use the same pending directive shape on every
        // mobile, without simulating the path or inventing legal deployment.
        internal void StageCapacityQueues(int count)
        {
            foreach (var actor in units)
                if (RidgeStats.Mobile(actor.Kind))
                {
                    var order = new Directive(Maneuver.March, actor.Id, RidgeLayout.OriginX, 0,
                        flags: OrderFlags.Append);
                    // Add the rejected leg to the retained queues. Do not
                    // allocate a second full population for the negative.
                    var orders=actor.Orders ?? new Unit.PendingOrders(actor);
                    for(int i=orders.Count;i<count;i++) orders.Enqueue(order);
                    actor.Orders=orders;
                }
        }
    }

    public static partial class DuelChecks
    {
        // Explicit schema control. Count the production FIFO rows in both
        // directions without materializing a roster or a single order payload.
        // CheckActorOrderCodec verifies the actual bytes and detached ownership.
        internal static void CapacityBudgets()
        {
            const int depth=DirectiveCodec.QueueLimit;
            const int live=RidgeCapacity.Walkers;
            const int row=sizeof(int)+depth*DirectiveCodec.Size;
            long pending=(long)live*depth;
            Require((long)live*row<Duel.StateLimit && 2L*Duel.StateLimit==RecordedMatch.MaximumBytes &&
                RecordedMatch.MaximumBytes<RecordedMatch.FileLimit, "Missing full roster archive reserve");
            void Last(Action<long> admit,int limit,string name)
            {
                admit(limit);
                RejectRecording(()=>admit((long)limit+1),name);
            }
            Scenario.Isolated(()=>
            {
                var game=CapacityGame();
                byte[] empty=game.SaveState();
                game.FillSavedWrecks(RidgeEconomy.WreckLimit);
                byte[] full=game.SaveState();
                Require(Duel.RestoreState(full).SaveState().SequenceEqual(full),"Lost full salvage list");
                // Only the wreck list changed. Locate its length from the two
                // actual checkpoints and forge one extra row without padding.
                int offset=0;
                while(offset<empty.Length && empty[offset]==full[offset]) ++offset;
                Require(BinaryPrimitives.ReadInt32LittleEndian(full.AsSpan(offset))==RidgeEconomy.WreckLimit,
                    "Wrong salvage list length");
                BinaryPrimitives.WriteInt32LittleEndian(full.AsSpan(offset),RidgeEconomy.WreckLimit+1);
                RejectRecording(()=>Duel.RestoreState(full),"oversized salvage list in checkpoint");
                game.FillSavedWrecks(RidgeEconomy.WreckLimit+1);
                RejectRecording(()=>game.SaveState(),"oversized live salvage list");
            });
            Last(Duel.CheckStateSize,Duel.StateLimit,"oversized state");
            Last(RecordedMatch.CheckBodySize,RecordedMatch.MaximumBytes,"oversized archive body");
            Last(RecordedMatch.CheckFileSize,RecordedMatch.FileLimit,"oversized archive file");
            void ShortBody(int limit)
            {
                using var record=CapacityGame().Record();
                var file=record.Capture().Encode();
                RecordedMatch.Read(file).Verify();
                void Reject(int claim,string reason)
                {
                    RecordedMatch.DamageBodyLength(file,claim);
                    long before=GC.GetAllocatedBytesForCurrentThread();
                    try { RecordedMatch.Read(file); throw new InvalidOperationException("Accepted a false body length."); }
                    catch(InvalidDataException error) when(error.Message==reason) { }
                    Require(GC.GetAllocatedBytesForCurrentThread()-before<claim,"Allocated an unverified archive body");
                }
                Reject(limit+1,"Invalid match content size.");
                if(limit>2*Duel.BlockLimit) Reject(limit,"Incomplete match file.");
            }
            Scenario.Isolated(()=>ShortBody(RecordedMatch.MaximumBytes));
            void Counts(MatchStream stream)
            {
                var queue=new Queue<Directive>(Enumerable.Repeat(default(Directive),depth+1));
                void Row() => stream.Pending(queue,static d=>d,depth);
                RejectRecording(Row,"overlong queue");
                queue.Dequeue();
                for(int i=0;i<live;i++) Row();
                Require(queue.Count==depth,"Truncated last actor queue");
                queue.Clear();
                queue.Enqueue(default);
                RejectRecording(Row,"one excess aggregate order");
                int included=checked((int)(pending-(Duel.StateLimit-Duel.BlockLimit)/row*depth));
                stream.Count(MatchStream.CollectionBudget-included,int.MaxValue);
                RejectRecording(()=>stream.Count(1),"spent collection budget");
                stream.ResetRecord();
                stream.Count(MatchStream.CollectionBudget,int.MaxValue);
                RejectRecording(()=>stream.Count(1),"pending credit on an unrelated collection");
                stream.ResetRecord();
                Row();
            }
            using var data=new MemoryStream();
            using(var writer=new BinaryWriter(data,System.Text.Encoding.UTF8,true))
                Counts(new MatchStream(writer));
            data.Position=0;
            using var reader=new BinaryReader(data);
            Counts(new MatchStream(reader));
            Require(data.Position==data.Length,"Unread collection boundary");
            Console.WriteLine($"PASS pending={pending} checkpoint={Duel.StateLimit} body={RecordedMatch.MaximumBytes} " +
                $"file={RecordedMatch.FileLimit} rejected={depth+1} aggregate={pending+1}");
        }

        internal static void MatchCapacityChecks()
        {
            Scenario.Isolated(CapacityEnvelope);
            CapacityDecisions();
        }

        // The whole-roster checks need both banks on a current playable
        // survey. Use the same spread formation as the movement controls.
        private static Duel FullStorageGame(RidgeConfig config)
        {
            var game=MarchingField(config,dense:false,perSeat:RidgeCapacity.Mobile);
            Require(!game.Solo && game.Participants.Paired && game.Config.Capacity==RidgeCapacity.Mobile,
                "Storage fixture requires the full two-bank population");
            return game;
        }

        private static void CapacityEnvelope()
        {
            var game = FullStorageGame(CapacityRules(("fog", 0), ("capacity", RidgeCapacity.Mobile),
                ("queueLimit", RidgeCapacity.Queue)));
            CapacityStart(game);
            int worker = game.SampleWorkerBytes();
            game.FillStorage();
            game.MarkStagedFixture();
            int roster = game.ActorBytes().Length, baseline = game.SaveState().Length;
            int live = RidgeCapacity.Walkers;
            const int queue = DirectiveCodec.QueueLimit;
            const int entry = DirectiveCodec.Size + RecordedMatch.InputBytes;
            long State(int mobile, int depth) => baseline + (long)(mobile - live) * worker +
                (long)mobile * (sizeof(int) + depth * DirectiveCodec.Size);

            // Include one Int32 per pending queue. Check before allocation.
            long expected=State(live,queue);
            long opening=RecordedMatch.BodyBytes(game.SourceSeed)+2L*RecordedMatch.MarkBytes+expected;
            Require(worker>0 && expected<=Duel.StateLimit && opening<=RecordedMatch.MaximumBytes,
                $"Full staged checkpoint needs {expected}/{Duel.StateLimit} bytes and {opening}/{RecordedMatch.MaximumBytes} archive bytes");
            game.StageCapacityQueues(queue);
            byte[] full = game.SaveState();
            Require(full.Length == State(live, queue) && Duel.RestoreState(full).SaveState().SequenceEqual(full),
                "Maximum pending orders lost on checkpoint restore");
            using (var recording = game.Record())
            {
                var archive = RecordedMatch.Read(recording.Capture().Encode());
                archive.Verify();
                Require(archive.Staged && archive.Fork(game.Tick).SaveState().SequenceEqual(full),
                    "Full roster replay drift");
            }
            Require(game.Recording==null,"Full roster recorder retained a closed session");
            var view = game.View(0);
            using var body = new MemoryStream();
            using var writer = new BinaryWriter(body);
            DuelTransport.WriteReport(writer, 1, 1, view, view.Events.ToArray(), 0, Array.Empty<(long, RidgeOrderResult)>());
            using var packed = new MemoryStream();
            var delivery = DuelTransport.Pack(body, packed);
            delivery.Position = 0;
            using var reader = new BinaryReader(delivery);
            var receiver = new DuelTransport.Receiver();
            var restored = reader.ReadByte() switch
            {
                DuelTransport.Gzip => receiver.Unpack(reader, null, out _),
                DuelTransport.Report => receiver.Read(reader, null, out _),
                _ => throw new InvalidDataException("Unexpected recovery frame")
            };
            Require(restored.Units.Length == RidgeCapacity.Contacts &&
                restored.Units.Sum(u => u.Orders.Length) == RidgeCapacity.Mobile * queue &&
                restored.Units.All(u => u.Seat == 0 || u.Orders.Length == 0), "Recovery lost or leaked a queue");
            game.StageCapacityQueues(queue + 1);
            RejectRecording(() => game.SaveState(), "oversized actor queue");
            Console.WriteLine($"PASS staged {live} mobiles, {view.Units.Length} contacts, worker {worker}, " +
                $"actors {roster}, state {baseline}, full {full.Length}, recovery {body.Length}/{delivery.Length}, " +
                $"order {DirectiveCodec.Size}, input {entry}, rejected {queue + 1}");
            // Fixed map, fixed sites, added workers. These are projections,
            // independent of available deployment, terrain and active routes.
            foreach (int n in new[] { 256, 1000, 4000, 10000, 25000, 50000 })
            {
                long depth = (Duel.StateLimit - State(n, 0)) / (DirectiveCodec.Size * (long)n);
                Console.WriteLine($"Projected mobiles {n}, state with empty queues {State(n, 0)}, " +
                    $"full {State(n, queue)}, queue depth by bytes {Math.Min(queue, depth)}, " +
                    $"one order per mobile costs {(long)n * entry} bytes, {n} input entries");
            }
        }

        // Test-only byte splice. An empty block reuses the previous decision
        // for that seat. The input ordinal survives even when no bytes change.
        private static byte[] DecisionChange(byte[] prior, byte[] next)
        {
            if (prior.AsSpan().SequenceEqual(next)) return Array.Empty<byte>();
            int prefix = 0, suffix = 0, shorter = Math.Min(prior.Length, next.Length);
            while (prefix < shorter && prior[prefix] == next[prefix]) ++prefix;
            while (suffix < shorter - prefix && prior[^(suffix + 1)] == next[^(suffix + 1)]) ++suffix;
            using var data = new MemoryStream();
            using var writer = new BinaryWriter(data);
            writer.Write(prefix);
            writer.Write(suffix);
            writer.Write(next, prefix, next.Length - prefix - suffix);
            return data.ToArray();
        }

        private static byte[] ApplyDecisionChange(byte[] prior, byte[] change)
        {
            if (change.Length == 0) return prior;
            using var reader = new BinaryReader(new MemoryStream(change));
            int prefix = reader.ReadInt32(), suffix = reader.ReadInt32();
            var next = new byte[checked(prefix + change.Length - 2 * sizeof(int) + suffix)];
            prior.AsSpan(0, prefix).CopyTo(next);
            change.AsSpan(2 * sizeof(int)).CopyTo(next.AsSpan(prefix));
            prior.AsSpan(prior.Length - suffix).CopyTo(next.AsSpan(next.Length - suffix));
            return next;
        }

        private static void CapacityDecisions()
        {
            var game = CapacityGame(CapacityRules(("thinkTicks", 60), ("reactionTicks", 15)), solo:false);
            using var recording = Scenario.Record(game, MatchRecording.DefaultSnapshotEvery,
                MatchRecording.DefaultFingerprintEvery);
            int opening = recording.CapturedBytes;
            const int minute = 60 * Duel.Rate;
            for (int i = 0; i < minute; ++i) game.WatchTick();
            Require(game.Tick == minute, "AI capacity case failed to advance");
            byte[] file = recording.Capture().Encode();
            var match = RecordedMatch.Decode(file);
            var inputs = match.Inputs.ToArray();
            var totals = new (int Count, int Changed, int Bytes, int Delta)[2];
            var previous = new byte[RidgeCapacity.PairedSeats][];
            var issued = new bool[RidgeCapacity.PairedSeats];
            // Decode each segment from its own checkpoint. Preserve orders
            // and marks verbatim so the normal reader can prove byte parity.
            foreach (var mark in match.Marks.Where(m => m.State != null))
            {
                var anchor = Duel.RestoreState(mark.State!);
                for (int seat = 0; seat < previous.Length; ++seat) previous[seat] = anchor.OpponentBytes(seat);
                int end = Math.Min(mark.Tick + match.SnapshotEvery, match.EndTick);
                int stop = match.Position(end, true);
                for (int i = mark.Applied; i < stop; ++i)
                {
                    var item = inputs[i];
                    int seat = item.Seat;
                    if (item.Origin == InputOrigin.Controller && item.Tick != 0) issued[seat] = true;
                    if (item.Origin != InputOrigin.Decision) continue;
                    byte[] next = item.Data!;
                    var delta = DecisionChange(previous[seat], next);
                    ref var sum = ref totals[issued[seat] ? 1 : 0];
                    ++sum.Count;
                    if (delta.Length > 0) ++sum.Changed;
                    sum.Bytes += next.Length;
                    sum.Delta += delta.Length;
                    previous[seat] = ApplyDecisionChange(previous[seat], delta);
                    Require(previous[seat].SequenceEqual(next), $"Decision changed at tick {item.Tick}, seat {seat}");
                    inputs[i] = new MatchInput(item.Tick, seat, item.Order, item.Origin, item.Accepted, previous[seat]);
                    issued[seat] = false;
                }
            }
            Require(totals[0].Count > totals[0].Changed && totals[0].Changed > 0 && totals[1].Count > 0 &&
                totals.Sum(t => t.Count) == inputs.Count(i => i.Origin == InputOrigin.Decision),
                "Missing changed, unchanged or order-issuing decisions");
            var rebuilt = new RecordedMatch(inputs, match.Marks, match.SnapshotEvery, match.FingerprintEvery,
                match.Seed, scale:match.Scale);
            rebuilt.Verify();
            Require(rebuilt.Encode().SequenceEqual(file), "Decision reconstruction changed the original archive");
            int resume = match.SnapshotEvery + 2 * Duel.Rate;
            var cursor = rebuilt.Open(resume);
            Require(cursor.RestoredTick == match.SnapshotEvery, "Skipped midpoint checkpoint");
            using var continuation = cursor.Game.Record();
            for (int tick = resume; tick < minute; ++tick) cursor.Game.WatchTick();
            var tail = continuation.Capture();
            Require(cursor.Game.SaveState().SequenceEqual(game.SaveState()) &&
                tail.InputCount == match.InputCount - cursor.Applied, "Resumed controller state or count changed");
            for (int i = 0; i < tail.InputCount; ++i)
            {
                var a = tail.Input(i);
                var b = match.Input(i + cursor.Applied);
                Require(a.Tick == b.Tick && a.Seat == b.Seat && a.Order.Equals(b.Order) && a.Origin == b.Origin &&
                    a.Accepted == b.Accepted && a.Data.AsSpan().SequenceEqual(b.Data), "Resumed AI decision differs");
            }
            Console.WriteLine($"PASS one minute, opening {opening}, growth {recording.CapturedBytes - opening}, " +
                $"file {file.Length}, {match.InputCount} inputs, {match.FingerprintCount} marks, " +
                $"AI decisions (count, changed, full, splice) idle {totals[0]}, issued {totals[1]}, " +
                $"checkpoint {cursor.RestoredTick}, resumed {resume}, matched {tail.InputCount} inputs");
        }
    }
}
