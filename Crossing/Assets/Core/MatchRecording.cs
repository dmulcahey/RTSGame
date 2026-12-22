#nullable enable
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;

namespace Crossing
{
    // A viewer can receive only a DuelView. The local match owner can record a
    // Duel. None of this format is accepted by DuelWire or by Peer.Receive.
    public enum InputOrigin : byte { Player, Controller, Host, Decision, IdleStep, Fixture }

    public readonly struct MatchInput
    {
        public readonly int Tick, Seat;
        public readonly Directive Order;
        public readonly InputOrigin Origin;
        public readonly bool Accepted;
        internal readonly byte[]? Data;

        internal MatchInput(int tick, int seat, Directive order, InputOrigin origin, bool accepted, byte[]? data = null)
        {
            Tick = tick; Seat = seat; Order = order; Origin = origin; Accepted = accepted; Data = data;
        }

        // A fixture appends sorted reattached IDs, their count and a tag
        // after the canonical checkpoint. Directory generations have no
        // meaning in another Duel, so they never enter the recording.
        internal const int FixtureTag=0x31444946; // FID1
        internal ReadOnlySpan<byte> FixtureIds(out int stateLength)
        {
            var bytes=Data.AsSpan();
            int end=bytes.Length-2*sizeof(int);
            MatchStream.Check(end>0 && BinaryPrimitives.ReadInt32LittleEndian(bytes.Slice(end+sizeof(int)))==FixtureTag,
                "Invalid fixture identity record.");
            int count=BinaryPrimitives.ReadInt32LittleEndian(bytes.Slice(end));
            MatchStream.Check((uint)count<=(end-1)/sizeof(int),"Invalid fixture identity count.");
            stateLength=end-count*sizeof(int);
            return bytes.Slice(stateLength,count*sizeof(int));
        }

        internal void Validate(int index, int seats)
        {
            bool blank = Order.Action == default && Order.Unit == 0 && Order.X == 0 && Order.Y == 0 &&
                !DirectiveCodec.Extended(Order);
            bool ok = Origin switch
            {
                InputOrigin.Player or InputOrigin.Controller or InputOrigin.Host => Data == null && (!Accepted || (uint)Seat < seats),
                InputOrigin.Decision => Accepted && blank && (uint)Seat < seats && Data != null,
                InputOrigin.IdleStep => !Accepted && blank && Seat == -1 && Data == null,
                InputOrigin.Fixture => Accepted && blank && Seat == -1 && Data != null,
                _ => false
            };
            // A local negative test can submit a malformed order. Keep its
            // full bytes and require the authority to reject it again during
            // playback. Accepted inputs and non-order records stay strict.
            if (!ok || Accepted && !DirectiveCodec.ValidExtension(Order, true))
                throw new InvalidDataException($"Invalid {Origin} at tick {Tick}, operation {index}.");
            if(Origin==InputOrigin.Fixture)
            {
                int previous=0;
                for(var ids=FixtureIds(out _);!ids.IsEmpty;ids=ids.Slice(sizeof(int)))
                {
                    int id=BinaryPrimitives.ReadInt32LittleEndian(ids);
                    MatchStream.Check(id>previous,"Invalid or repeated replacement identity.");
                    previous=id;
                }
            }
        }
    }

    internal readonly struct MatchMark
    {
        internal readonly int Tick, Applied;
        internal readonly byte[] Hash;
        internal readonly byte[]? State;
        internal MatchMark(int tick, int applied, byte[] hash, byte[]? state)
        {
            Tick = tick; Applied = applied; Hash = hash; State = state;
        }
    }

    public sealed partial class Duel
    {
        internal Duel RestoreFixture(MatchInput item,RidgeScaleSnapshot scale,out HashSet<int>? replaced)
        {
            var ids=item.FixtureIds(out int length);
            MatchStream.Check(ids.Length/sizeof(int)<=units.Count,"Too many replacement identities.");
            var next=RestoreState(item.Data!,scale,length);
            replaced=null;
            for(;!ids.IsEmpty;ids=ids.Slice(sizeof(int)))
            {
                int id=BinaryPrimitives.ReadInt32LittleEndian(ids);
                MatchStream.Check(Find(id)!=null && next.Find(id)!=null,"Fixture replacement must exist on both sides.");
                (replaced??=new HashSet<int>()).Add(id);
            }
            return next;
        }

        private MatchRecording? recording;
        // A live Watch draft can check attachment while the worker advances.
        // Read the identity only. Recording contents require exclusive ownership.
        internal MatchRecording? Recording => System.Threading.Volatile.Read(ref recording);
        // Source provenance follows a restored match, even if it is recorded
        // again without any further fixture edits. Neither field affects play.
        private bool stagedSource;
        private int? recordedSeed;
        internal int? SourceSeed => recordedSeed ?? layout.SourceSeed;
        internal bool StagedSource => stagedSource;
        internal void Inherit(bool staged, int? seed)
        {
            stagedSource |= staged;
            recordedSeed = seed;
        }
        internal int StartDraw
        {
            get
            {
                MatchStream.Check(Participants.Paired, "A roster deployment has no paired starting draw.");
                int choice = 0;
                for (int seat = SeatCount - 1; seat >= 0; seat--)
                {
                    int i = 0;
                    while (i < RidgeMap.StartsPerBank && RidgeLayout.Candidate(seat, i) != homePads[seat]) i++;
                    MatchStream.Check(i < RidgeMap.StartsPerBank, "Invalid deployment.");
                    choice = choice * RidgeMap.StartsPerBank + i;
                }
                return choice;
            }
        }

        public MatchRecording Record(int snapshotEvery = MatchRecording.DefaultSnapshotEvery,
            int fingerprintEvery = MatchRecording.DefaultFingerprintEvery, bool watch = false, int? seed = null)
        {
            if (recording != null) throw new InvalidOperationException("This match is already being recorded.");
            if (snapshotEvery < 1 || fingerprintEvery < 1) throw new ArgumentOutOfRangeException("Recording intervals must be positive.");
            // A supplied seed can annotate an imported blueprint. A generated
            // survey or restored recording already owns its source identity.
            if (seed.HasValue && SourceSeed is int known && seed != known)
                throw new ArgumentException("The seed differs from the recorded survey.", nameof(seed));
            if (watch && audience == null)
            {
                if (map != Arena.Ridge) throw new InvalidOperationException("Watch requires Ridge.");
                OpenAudience();
            }
            return recording = new MatchRecording(this, snapshotEvery, fingerprintEvery, seed ?? SourceSeed);
        }

        internal void Unlink(MatchRecording owner)
        {
            System.Threading.Interlocked.CompareExchange(ref recording,null,owner);
        }

        internal bool CanWatch => audience != null;
        internal Side West => sides[0];
        internal Side East => sides[1];
        internal string BoardCode => layout.Code;
        internal bool FreeSites => layout.FreePlacement;
    }

    public sealed partial class MatchRecording : IDisposable
    {
        public const int DefaultSnapshotEvery = 900;
        public const int DefaultFingerprintEvery = 120;
        private readonly Duel game;
        private readonly int interval, frequency;
        private readonly int? seed;
        private readonly bool stagedAtStart;
        // One owner appends. A reader captures the backing array and its
        // published length together, never the mutable journal or the Duel.
        // Growth leaves earlier arrays intact until their last reader retires.
        private sealed class Journal<T>
        {
            private T[] rows=Array.Empty<T>();
            internal int Count { get; private set; }
            internal ArraySegment<T> Prefix => new ArraySegment<T>(rows,0,Count);
            internal ref T this[int i]
            {
                get
                {
                    if((uint)i>=(uint)Count) throw new ArgumentOutOfRangeException(nameof(i));
                    return ref rows[i];
                }
            }
            internal void Add(T value)
            {
                if(Count==rows.Length)
                    Array.Resize(ref rows,Math.Min(RecordedMatch.MaximumEntries,Math.Max(4,2*Count)));
                rows[Count++]=value;
            }
        }
        private readonly Journal<MatchInput> inputs = new();
        private readonly Journal<MatchMark> marks = new();
        private readonly MatchKnowledge knowledge=new();
        private readonly object identity=new();
        private int size;
        private bool closed;
        public string? Error { get; private set; }
        internal bool Records(Duel? match) => game == match;
        public int InputCount => inputs.Count;
        public MatchInput Input(int index)
        {
            var item = inputs[index];
            return item.Origin == InputOrigin.Decision ? WithState(item, Expand(inputs.Prefix,index,item)) : item;
        }
        public int StartTick => marks[0].Tick;
        public int LastCheckpoint { get; private set; }
        public int CheckpointCount { get; private set; }
        public int CapturedBytes => size;
        public int LastSealedTick => marks[marks.Count - 1].Tick;
        public int LastSealedInput => marks[marks.Count - 1].Applied;
        public int RemainingBytes => Math.Max(0, RecordedMatch.MaximumBytes - RecordedMatch.BodyBytes(seed)
            - RecordedMatch.MarkBytes - size);
        public int RemainingEntries => Math.Max(0, RecordedMatch.MaximumEntries - 1 - inputs.Count - marks.Count);

        // Exclude the opening checkpoint. Divide measured consumption by
        // elapsed simulation ticks, never wall time spent in a pause. With
        // a held clock there may only be an operation budget to report.
        public long? ProjectedTicks
        {
            get
            {
                if (Error != null || RemainingBytes == 0 || RemainingEntries == 0) return 0;
                long ticks = game.Tick - StartTick;
                int growth = size - knowledge.WindowBytes - RecordedMatch.MarkBytes - marks[0].State!.Length;
                int entries = inputs.Count + marks.Count - 1;
                if (ticks <= 0 || growth <= 0 || entries <= 0) return null;
                return Math.Min(ticks * RemainingBytes / growth, ticks * RemainingEntries / entries);
            }
        }

        internal bool NearLimit => RemainingEntries <= RidgeCapacity.Command.Orders || RemainingBytes < RecordedMatch.MarkBytes +
            marks[0].State!.Length || ProjectedTicks <= 2L * interval;

        internal MatchRecording(Duel match, int snapshotEvery, int fingerprintEvery, int? sourceSeed)
        {
            game = match;
            interval = snapshotEvery;
            frequency = fingerprintEvery;
            seed = sourceSeed;
            stagedAtStart = game.StagedSource;
            Mark(true);
        }

        internal MatchRecording(Duel match, RecordedMatch prior)
        {
            game = match;
            interval = prior.SnapshotEvery;
            frequency = prior.FingerprintEvery;
            seed = prior.Seed;
            stagedAtStart = prior.StagedAtStart;
            knowledge=prior.Timeline.Knowledge.Fork();
            size=knowledge.WindowBytes;
            foreach (var item in prior.Inputs) Append(item, true);
            foreach (var mark in prior.Marks)
            {
                if (!Reserve(RecordedMatch.MarkBytes + (mark.State?.Length ?? 0), true)) break;
                marks.Add(mark);
                if (mark.State != null) { ++CheckpointCount; LastCheckpoint = mark.Tick; }
            }
            if (Error != null) throw new InvalidDataException(Error);
        }

        internal static byte[] Fingerprint(byte[] state)
        {
            using var hash = SHA256.Create();
            return hash.ComputeHash(state);
        }

        internal static byte[] Fingerprint(Duel game)
        {
            using var hash = SHA256.Create();
            // Coalesce primitive writes and drain the last partial block before finalizing.
            using (var stream = new BufferedStream(new StateDigest(hash))) game.WriteState(stream);
            hash.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
            return hash.Hash!;
        }

        private sealed class StateDigest : MatchOutput
        {
            private readonly SHA256 hash;
            internal StateDigest(SHA256 hash) => this.hash = hash;
            protected override void Append(byte[] buffer, int offset, int count, long nextLength)
            {
                Duel.CheckStateSize(nextLength);
                hash.TransformBlock(buffer, offset, count, buffer, offset);
            }
        }

        private bool Reserve(int bytes, bool prior = false)
        {
            if (closed) return false;
            // Already sealed histories may use the last entry. Playing
            // through a full save must not invalidate its original boundary.
            int spare = prior ? 0 : 1;
            bool payload = bytes > RecordedMatch.MaximumBytes - RecordedMatch.BodyBytes(seed)
                - spare * RecordedMatch.MarkBytes - size;
            if (payload || inputs.Count + marks.Count >= RecordedMatch.MaximumEntries - spare)
            {
                string label = payload ? "byte" : "entry";
                Error = $"Recording reached the archive {label} limit. Last sealed tick {LastSealedTick}, input {LastSealedInput}.";
                Dispose();
                return false;
            }
            size += bytes;
            return true;
        }

        // Only the live recorder sees these blocks. OpponentState begins with
        // a Boolean. A different first byte identifies a span replacement
        // relative to a full decision in the same seat, never another change.
        private const byte Change = 2;
        private const int AnchorAt = 1, LengthAt = AnchorAt + sizeof(int);
        private const int PrefixAt = LengthAt + sizeof(int), SuffixAt = PrefixAt + sizeof(int);
        private const int ChangeHeader = SuffixAt + sizeof(int);
        // Last is one-based so a new seat cannot borrow the first input.
        private (int Anchor, int Last)[]? controllers;

        private static MatchInput WithState(MatchInput item, byte[] data) =>
            new MatchInput(item.Tick, item.Seat, item.Order, item.Origin, item.Accepted, data);

        private byte[] Retain(int seat, byte[] next, bool prior)
        {
            MatchStream.Check(game.Player(seat) && next.Length != 0 && next[0] <= 1,
                "Invalid decision state.");
            controllers ??= new (int, int)[game.SeatCount];
            ref var row = ref controllers[seat];
            int last = row.Last - 1;
            row.Last = inputs.Count + 1;
            if (last >= 0)
            {
                var basis = inputs[row.Anchor].Data!;
                int prefix = 0, suffix = 0, common = Math.Min(basis.Length, next.Length);
                while (prefix < common && basis[prefix] == next[prefix]) ++prefix;
                if (prefix == basis.Length && prefix == next.Length) return basis;
                while (suffix < common - prefix &&
                    basis[basis.Length - 1 - suffix] == next[next.Length - 1 - suffix]) ++suffix;
                if (prefix + suffix > ChangeHeader)
                {
                    Span<byte> header = stackalloc byte[ChangeHeader];
                    header[0] = Change;
                    BinaryPrimitives.WriteInt32LittleEndian(header.Slice(AnchorAt), row.Anchor);
                    BinaryPrimitives.WriteInt32LittleEndian(header.Slice(LengthAt), next.Length);
                    BinaryPrimitives.WriteInt32LittleEndian(header.Slice(PrefixAt), prefix);
                    BinaryPrimitives.WriteInt32LittleEndian(header.Slice(SuffixAt), suffix);
                    var middle = next.AsSpan(prefix, next.Length - prefix - suffix);
                    var previous = inputs[last].Data!;
                    if (previous.Length == ChangeHeader + middle.Length &&
                        header.SequenceEqual(previous.AsSpan(0, ChangeHeader)) &&
                        middle.SequenceEqual(previous.AsSpan(ChangeHeader))) return previous;
                    var block = new byte[ChangeHeader + middle.Length];
                    header.CopyTo(block);
                    middle.CopyTo(block.AsSpan(ChangeHeader));
                    return block;
                }
            }
            row.Anchor = inputs.Count;
            return prior ? (byte[])next.Clone() : next;
        }

        private static byte[] Expand(ArraySegment<MatchInput> inputs,int index, MatchInput item)
        {
            var data = item.Data!;
            // Archives and callers own their copies, even for repeated states.
            if (data.Length > 0 && data[0] <= 1) return (byte[])data.Clone();
            MatchStream.Check(data.Length >= ChangeHeader && data[0] == Change, "Invalid decision block.");
            int anchor = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(AnchorAt));
            int length = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(LengthAt));
            int prefix = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(PrefixAt));
            int suffix = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(SuffixAt));
            MatchStream.Check((uint)anchor < index && inputs[anchor].Origin == InputOrigin.Decision &&
                inputs[anchor].Seat == item.Seat, "Invalid decision anchor.");
            var basis = inputs[anchor].Data!;
            MatchStream.Check(basis.Length > ChangeHeader && basis[0] == 1 && length > data.Length &&
                length <= Duel.StateLimit && (uint)prefix <= basis.Length &&
                (uint)suffix <= basis.Length - prefix && length - prefix - suffix == data.Length - ChangeHeader,
                "Invalid decision change.");
            var state = new byte[length];
            basis.AsSpan(0, prefix).CopyTo(state);
            data.AsSpan(ChangeHeader).CopyTo(state.AsSpan(prefix));
            basis.AsSpan(basis.Length - suffix).CopyTo(state.AsSpan(length - suffix));
            return state;
        }

        internal static MatchInput ReplayInput(ArraySegment<MatchInput> source,int index)
        {
            var item=source[index];
            return item.Origin==InputOrigin.Decision && item.Data is { Length: >0 } block && block[0]==Change ?
                WithState(item,Expand(source,index,item)) : item;
        }

        internal static MatchInput[] Snapshot(ArraySegment<MatchInput> source)
        {
            var result=source.ToArray();
            for(int i=0;i<result.Length;i++)
                if(result[i].Origin==InputOrigin.Decision) result[i]=WithState(result[i],Expand(source,i,result[i]));
            return result;
        }

        private void Append(MatchInput item, bool prior = false)
        {
            int width = game.ScaledMatch ? DirectiveCodec.Size : DirectiveCodec.LegacySize;
            // Archive admission always charges the full canonical decision.
            if (!Reserve(RecordedMatch.InputBytes + width + (item.Data?.Length ?? 0), prior)) return;
            if (item.Origin == InputOrigin.Decision) item = WithState(item, Retain(item.Seat, item.Data!, prior));
            inputs.Add(item);
        }

        internal void Order(int tick, int seat, Directive order, InputOrigin origin, bool accepted) =>
            Append(new MatchInput(tick, seat, order, origin, accepted));

        private bool CannotRecord(Exception error)
        {
            if (!(error is IOException or InvalidDataException or InvalidOperationException or ArgumentException or OverflowException))
                return false;
            Error = $"Recording stopped at tick {game.Tick}. {error.Message}";
            Dispose();
            return true;
        }

        internal void Decision(int seat)
        {
            try { Append(new MatchInput(game.Tick, seat, default, InputOrigin.Decision, true, game.OpponentBytes(seat))); }
            catch (Exception e) when (CannotRecord(e)) { }
        }

        internal void AfterStep(int from)
        {
            // Successful steps are implicit between tick stamps. A no-op step
            // during pause or before readiness has a distinct position.
            if (game.Tick == from)
            {
                Append(new MatchInput(from, -1, default, InputOrigin.IdleStep, false));
                return;
            }
            int elapsed = game.Tick - StartTick;
            try
            {
                if (elapsed % interval == 0) Mark(true);
                else if (elapsed % frequency == 0) Mark(false);
            }
            catch (Exception e) when (CannotRecord(e)) { }
        }

        private void Mark(bool checkpoint)
        {
            var state = checkpoint ? game.SaveState() : null;
            var hash = state == null ? Fingerprint(game) : Fingerprint(state);
            if (!Reserve(RecordedMatch.MarkBytes + (state?.Length ?? 0))) return;
            marks.Add(new MatchMark(game.Tick, inputs.Count, hash, state));
            if(checkpoint) knowledge.Remember(marks.Count-1,game);
            if (checkpoint) { CheckpointCount++; LastCheckpoint = game.Tick; }
        }

        // Recovery never certifies the half-applied step that raised an
        // exception. Trim any operations after the last sealed fingerprint.
        internal MatchTimeline LastValidPrefix()
        {
            var last = marks[marks.Count - 1];
            return Prefix(last.Tick,last.Applied,last.Hash);
        }
        internal RecordedMatch LastValid() => LastValidPrefix().Export();

        private MatchTimeline Prefix(int tick,int count,byte[]? hash=null) =>
            new MatchTimeline(identity,inputs.Prefix.Slice(0,count),marks.Prefix,tick,game.StagedSource,
                seed,game.Scale,knowledge,interval,frequency,packed:true,openingStaged:stagedAtStart,finalHash:hash);

        // Call on the producer at the publication boundary, after complete
        // operations. Overflow closes the journal without certifying its tail.
        internal MatchTimeline? PublishTimeline() => closed || Error!=null ? null : Prefix(game.Tick,inputs.Count);

        // The producer alone can certify the current cut. Expansion of packed
        // controller history and all archive work can run after handoff, even
        // after this recorder has grown, stopped, or been disposed.
        internal MatchTimeline Freeze()
        {
            if (Error != null) throw new InvalidOperationException(Error);
            if (closed) throw new ObjectDisposedException(nameof(MatchRecording));
            var last = marks[marks.Count - 1];
            var current = Fingerprint(game);
            if (last.Tick == game.Tick && last.Applied == inputs.Count && !last.Hash.AsSpan().SequenceEqual(current))
                throw new InvalidDataException($"Unrecorded edit at tick {game.Tick}, operation {inputs.Count}.");
            return Prefix(game.Tick,inputs.Count,current);
        }

        public RecordedMatch Capture() => Freeze().Export();

        // Implemented only by the checks assembly for explicitly scoped runs.
        partial void Closing();

        public void Dispose()
        {
            if (closed) return;
            Closing();
            game.Unlink(this);
            closed = true;
        }
    }
}
