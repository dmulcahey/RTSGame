#nullable enable
using System;
using System.Buffers;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;

namespace Crossing
{
    // A viewer can receive only a DuelView. The local match owner can record a
    // Duel. None of this format is accepted by DuelWire or by Peer.Receive.
    public enum InputOrigin : byte { Player, Controller, Host, Decision, IdleStep, Fixture }

    // An ordinary scout run is its own list of proposals. A crossing duty,
    // blocked site or refusal can change the issued orders. Keep the original
    // proposals only for such a run, inside its first private controller block.
    // Neither the wire nor the simulation state contains this annotation.
    internal readonly ref struct MarchPlan
    {
        private const int Tag=0x3148434D; // MCH1
        private const int Header=2*sizeof(int), Row=3*sizeof(int);
        private readonly ReadOnlySpan<byte> data;
        internal int Attempts => BinaryPrimitives.ReadInt32LittleEndian(data.Slice(sizeof(int)));
        internal int Count => (data.Length-Header)/Row;
        internal static int Size(int count) => checked(Header+count*Row);
        internal MarchPlan(ReadOnlySpan<byte> data)
        {
            this.data=data;
            MatchStream.Check(data.Length>=Size(2) && data.Length<=Duel.BlockLimit &&
                data.Length==Size(Count) && BinaryPrimitives.ReadInt32LittleEndian(data)==Tag &&
                Attempts>0 && Attempts<=RecordedMatch.MaximumEntries,"Invalid scout plan.");
        }

        internal static byte[] Encode(int attempts,ReadOnlySpan<Directive> planned)
        {
            var bytes=new byte[Size(planned.Length)];
            BinaryPrimitives.WriteInt32LittleEndian(bytes,Tag);
            BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(sizeof(int)),attempts);
            int offset=Header;
            foreach(var order in planned)
            {
                MatchStream.Check(order.Action==Maneuver.March && !DirectiveCodec.Extended(order),
                    "Unexpected scout proposal.");
                BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(offset),order.Unit);
                BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(offset+sizeof(int)),order.X);
                BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(offset+2*sizeof(int)),order.Y);
                offset+=Row;
            }
            return bytes;
        }

        internal Directive this[int index]
        {
            get
            {
                var row=data.Slice(Header+index*Row,Row);
                return new Directive(Maneuver.March,BinaryPrimitives.ReadInt32LittleEndian(row),
                    BinaryPrimitives.ReadInt32LittleEndian(row.Slice(sizeof(int))),
                    BinaryPrimitives.ReadInt32LittleEndian(row.Slice(2*sizeof(int))));
            }
        }

        internal void Check(MatchInputs run)
        {
            MatchStream.Check(Attempts<=run.Length,"Incomplete scout plan.");
            for(int i=0;i<Attempts;i++)
                MatchStream.Check(run[i].Tick==run[0].Tick && run[i].Seat==run[0].Seat &&
                    run[i].Origin==InputOrigin.Controller && (i==0 || run[i].Data==null) &&
                    (run[i].Order.Action is Maneuver.March or Maneuver.Stop ||
                     run[i].Order.Action==Maneuver.Operate &&
                     (FieldOp)run[i].Order.X is FieldOp.Service or FieldOp.StandDown),
                    "Scout plan crosses a command boundary.");
            for(int i=0;i<Count;i++)
            {
                var order=this[i];
                MatchStream.Check(order.Unit>0 && DirectiveCodec.Point(order.X,order.Y),"Invalid scout destination.");
            }
        }
    }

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
                InputOrigin.Player or InputOrigin.Host => Data == null && (!Accepted || (uint)Seat < seats),
                InputOrigin.Controller => (!Accepted && Data == null) || (uint)Seat < seats,
                InputOrigin.Decision => Accepted && blank && (uint)Seat < seats && Data != null,
                InputOrigin.IdleStep => !Accepted && blank && Seat == -1 && Data == null,
                InputOrigin.Fixture => Accepted && blank && Seat == -1 && Data != null,
                _ => false
            };
            // A local negative test can submit a malformed order. Keep its
            // full bytes and require the authority to reject it again during
            // playback. Accepted inputs and non-order records stay strict.
            if (!ok || Accepted && !DirectiveCodec.ValidExtension(Order))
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
        // Each index entry owns a self-contained block. Only the requested
        // checkpoint expands. No predecessor chain, shared scratch or seat
        // knowledge is needed to decode its canonical simulation state.
        internal readonly byte[]? Block;
        internal readonly int StateBytes;
        internal int StoredBytes => Block?.Length ?? 0;
        internal int Savings => StateBytes - StoredBytes;
        internal bool HasState => Block != null;
        internal byte[]? State => Savings == 0 ? Block : RecordedMatch.ExpandCheckpoint(Block!,StateBytes);

        internal MatchMark(int tick, int applied, byte[] hash, byte[]? state)
            : this(tick,applied,hash,state,state?.Length??0) { }

        internal MatchMark(int tick,int applied,byte[] hash,byte[]? block,int expanded)
        {
            Duel.CheckStateSize(expanded);
            MatchStream.Check(block==null ? expanded==0 : block.Length>0 && block.Length<=expanded,
                "Invalid checkpoint block size.");
            Tick=tick; Applied=applied; Hash=hash; Block=block; StateBytes=expanded;
        }

        internal BinaryReader Open()
        {
            if(Block==null) throw new InvalidDataException("Missing checkpoint.");
            var source=new MemoryStream(Block,false);
            return new BinaryReader(Savings==0 ? (Stream)source : new RecordedMatch.InflatedBody(source,StateBytes));
        }

        internal int Inspect(RidgeScaleSnapshot scale,RidgeConfig? expectedRules,ref Duel.CheckpointIdentity opening,
            RidgeMap? openingTerrain=null)
        {
            using var reader=Open();
            return Duel.InspectCheckpoint(reader,scale,expectedRules,ref opening,openingTerrain);
        }

        internal byte[] Digest()
        {
            using var reader=Open();
            return MatchRecording.Fingerprint(reader.BaseStream);
        }

        internal MatchMark Rebase(int first) => new MatchMark(Tick,checked(Applied-first),Hash,Block,StateBytes);
    }

    public sealed partial class Duel
    {
        internal Duel RestoreFixture(MatchInput item,MatchTimeline history,out HashSet<int>? replaced)
        {
            var ids=item.FixtureIds(out int length);
            MatchStream.Check(ids.Length/sizeof(int)<=units.Count,"Too many replacement identities.");
            var next=RestoreState(item.Data!,history.Scale,length,true,history.Seed,layout);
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
        // Raw checkpoint bytes carry neither the fixture flag nor the seed.
        // An archive or a captured checkpoint must supply that identity.
        private bool? stagedSource=false;
        private int? recordedSeed;
        internal int? SourceSeed => recordedSeed ?? layout.SourceSeed;
        internal bool StagedSource => stagedSource ??
            throw new InvalidOperationException("Cannot record a raw checkpoint without its source.");
        internal int StartDraw
        {
            get
            {
                MatchStream.Check(Participants.Paired, "A roster deployment has no paired starting draw.");
                int choice=RidgeDeployment.PairedDraw(layout,homePads[0],homePads[1]);
                MatchStream.Check(choice>=0,"Invalid paired deployment on the recorded survey.");
                return choice;
            }
        }

        public MatchRecording Record(int snapshotEvery = MatchRecording.DefaultSnapshotEvery,
            int fingerprintEvery = MatchRecording.DefaultFingerprintEvery, bool watch = false, int? seed = null)
        {
            RequireAuthority();
            if (recording != null) throw new InvalidOperationException("This match is already being recorded.");
            if (snapshotEvery < 1 || fingerprintEvery < 1) throw new ArgumentOutOfRangeException("Recording intervals must be positive.");
            _=StagedSource; // Reject an unbound restore before opening an audience.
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
        internal int? SourceSeed => seed;
        private bool stagedAtStart;
        private int startTick;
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
        private MatchInputJournal inputs = new();
        private Journal<MatchMark> marks = new();
        private Journal<int> checkpoints = new();
        private MatchKnowledge knowledge;
        private object identity=new();
        private MatchChainWriter? chain;
        private RidgeMap? chainTerrain;
        private long segmentBytes,segmentFirstInput;
        private int segmentEntries;
        private long size,expanded;
        private bool closed,segmentRolled;
        public string? Error { get; private set; }
        internal bool Records(Duel? match) => game == match;
        public int InputCount => inputs.Count;
        public MatchInput Input(int index)
        {
            var item = inputs[index];
            return item.Origin == InputOrigin.Decision ? WithState(item, Expand(inputs.Current,index)) : item;
        }
        public int StartTick => startTick;
        internal int SegmentStartTick => marks[0].Tick;
        internal long AbsoluteInputCount => checked(segmentFirstInput+inputs.Count);
        internal bool HasRolled => segmentRolled;
        public int LastCheckpoint => marks[checkpoints[CheckpointCount-1]].Tick;
        public int CheckpointCount => checkpoints.Count;
        // Logical bytes include every full checkpoint. Admission separately
        // protects retained storage and cumulative decode work.
        public long CapturedBytes => expanded;
        internal long RetainedBytes => size;
        public int LastSealedTick => marks[marks.Count - 1].Tick;
        public int LastSealedInput => marks[marks.Count - 1].Applied;
        public long RemainingBytes => Math.Max(0, RecordedMatch.MaximumBytes - RecordedMatch.BodyBytes(seed)
            - RecordedMatch.MarkBytes - size);
        private long RemainingExpanded => Math.Max(0,RecordedMatch.ExpandedLimit - RecordedMatch.BodyBytes(seed)
            - RecordedMatch.MarkBytes - expanded);
        public int RemainingEntries => Math.Max(0, RecordedMatch.MaximumEntries - 1 - inputs.Count - marks.Count);

        // Exclude the opening checkpoint. Divide measured consumption by
        // elapsed simulation ticks, never wall time spent in a pause. With
        // a held clock there may only be an operation budget to report.
        public long? ProjectedTicks
        {
            get
            {
                if (Error != null || RemainingBytes == 0 || RemainingExpanded == 0 || RemainingEntries == 0) return 0;
                long ticks = game.Tick - marks[0].Tick;
                long growth = size - knowledge.WindowBytes - RecordedMatch.MarkBytes - marks[0].StoredBytes;
                long work = expanded - knowledge.WindowBytes - RecordedMatch.MarkBytes - marks[0].StateBytes;
                int entries = inputs.Count + marks.Count - 1;
                if (ticks <= 0 || growth <= 0 || entries <= 0) return null;
                long estimate=Math.Min(checked(ticks*RemainingBytes)/growth,checked(ticks*RemainingEntries)/entries);
                // ticks * expanded bytes can exceed Int64 for a long pause or a
                // very late first input. Decimal is exact for this bounded product.
                decimal workEstimate=decimal.Floor((decimal)ticks*RemainingExpanded/work);
                return workEstimate>=estimate ? estimate : (long)workEstimate;
            }
        }

        internal bool NearLimit => RemainingEntries <= RidgeCapacity.Command.Orders || RemainingBytes < RecordedMatch.MarkBytes +
            marks[0].StoredBytes || RemainingExpanded < RecordedMatch.MarkBytes + marks[0].StateBytes ||
            ProjectedTicks <= 2L * interval;

        internal MatchRecording(Duel match, int snapshotEvery, int fingerprintEvery, int? sourceSeed)
        {
            game = match;
            interval = snapshotEvery;
            frequency = fingerprintEvery;
            seed = sourceSeed;
            stagedAtStart = game.StagedSource;
            var opening=Checkpoint(game,0);
            startTick=opening.Tick;
            // Only a pristine opening can synthesize its initial visibility.
            // An authored world can already have seat knowledge at tick zero,
            // even when restoring it reset the presentation revision.
            knowledge=!stagedAtStart && opening.Tick==0 && game.Revision==0 ? new MatchKnowledge() :
                MatchKnowledge.Window(game,opening);
            expanded=size=knowledge.WindowBytes;
            RetainMark(opening);
        }

        internal MatchRecording(Duel match, RecordedMatch prior)
        {
            game = match;
            interval = prior.SnapshotEvery;
            frequency = prior.FingerprintEvery;
            seed = prior.Seed;
            stagedAtStart = prior.StagedAtStart;
            startTick=prior.StartTick;
            knowledge=prior.Timeline.Knowledge.Fork();
            expanded=size=knowledge.WindowBytes;
            foreach (var item in prior.Inputs) Append(item, true);
            foreach (var mark in prior.Marks)
            {
                if (!Reserve(RecordedMatch.MarkBytes + mark.StoredBytes, true, savings:mark.Savings)) break;
                AppendMark(mark);
            }
            if (Error != null) throw new InvalidDataException(Error);
        }

#if UNITY_STANDALONE_OSX && ENABLE_IL2CPP && !UNITY_EDITOR
        // CommandPost loads CrossingWindow on the main thread before scenes.
        // The owner of each mark or verification holds exactly one digest.
        private static SHA256 CreateDigest() => new MacDigest();

        private sealed class MacDigest : SHA256
        {
            [System.Runtime.InteropServices.DllImport("CrossingWindow")]
            internal static extern IntPtr CrossingDigestCreate();
            [System.Runtime.InteropServices.DllImport("CrossingWindow")]
            internal static extern int CrossingDigestUpdate(IntPtr context,byte[] data,int length,int offset,int count);
            [System.Runtime.InteropServices.DllImport("CrossingWindow")]
            internal static extern int CrossingDigestFinal(IntPtr context,[System.Runtime.InteropServices.Out] byte[] digest,int length);
            [System.Runtime.InteropServices.DllImport("CrossingWindow")]
            internal static extern void CrossingDigestClose(IntPtr context);

            private IntPtr context;
            private IntPtr Active()
            {
                // ComputeHash can reset after finalization. Allocate lazily
                // so resetting or disposing never starts a second digest.
                if(context==IntPtr.Zero) context=CrossingDigestCreate();
                if(context==IntPtr.Zero) throw new InvalidOperationException("Cannot start the match digest.");
                return context;
            }

            protected override void HashCore(byte[] array,int offset,int count)
            {
                if(CrossingDigestUpdate(Active(),array,array.Length,offset,count)!=1)
                    throw new InvalidOperationException("Cannot append to the match digest.");
            }

            protected override byte[] HashFinal()
            {
                var digest=new byte[HashSize/8];
                if(CrossingDigestFinal(Active(),digest,digest.Length)!=1)
                    throw new InvalidOperationException("Cannot complete the match digest.");
                return digest;
            }

            public override void Initialize()
            {
                if(context==IntPtr.Zero) return;
                CrossingDigestClose(context);
                context=IntPtr.Zero;
            }

            protected override void Dispose(bool disposing)
            {
                Initialize();
                base.Dispose(disposing);
            }
        }
#else
        private static SHA256 CreateDigest() => SHA256.Create();
#endif

        internal static byte[] Fingerprint(byte[] state)
        {
            using var hash = CreateDigest();
            return hash.ComputeHash(state);
        }

        internal static byte[] Fingerprint(Stream state)
        {
            using var hash=CreateDigest();
            return hash.ComputeHash(state);
        }

        internal static byte[] Fingerprint(Duel game)
        {
            using var hash = CreateDigest();
            // WriteState drains its final partial page before returning.
            using (var stream = new StateDigest(hash)) game.WriteState(stream);
            hash.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
            return hash.Hash!;
        }

        // Stream full states through the canonical digest and a bounded
        // checkpoint sink together. Small states use one page directly.
        internal static MatchMark Checkpoint(Duel source,int applied)
        {
            using var hash=CreateDigest();
            using var pages=new RecordedMatch.ArchiveBuffer();
            using var output=new StateDigest(hash,pages);
            source.WriteState(output);
            hash.TransformFinalBlock(Array.Empty<byte>(),0,0);
            var block=output.Complete();
            if(block==null)
            {
                // A valid incompressible state still has an exact raw slot.
                block=source.SaveState();
                MatchStream.Check(Fingerprint(block).AsSpan().SequenceEqual(hash.Hash),
                    "Checkpoint changed during capture.");
            }
            return new MatchMark(source.Tick,applied,hash.Hash!,block,checked((int)output.Length));
        }

        private sealed class StateDigest : MatchOutput
        {
            private readonly SHA256 hash;
            private readonly RecordedMatch.ArchiveBuffer? pages;
            private byte[]? first;
            private DeflateStream? encoder;
            internal StateDigest(SHA256 hash,RecordedMatch.ArchiveBuffer? pages=null)
            {
                this.hash=hash;
                this.pages=pages;
                if(pages!=null) first=ArrayPool<byte>.Shared.Rent(RecordedMatch.ArchiveBuffer.PageSize);
            }
            protected override void Append(byte[] buffer, int offset, int count, long nextLength)
            {
                Duel.CheckStateSize(nextLength);
                hash.TransformBlock(buffer, offset, count, buffer, offset);
                if(pages==null) return;
                if(nextLength<RecordedMatch.ArchiveBuffer.PageSize)
                {
                    buffer.AsSpan(offset,count).CopyTo(first.AsSpan((int)Length));
                    return;
                }
                if(encoder==null)
                {
                    encoder=new DeflateStream(pages,CompressionLevel.Fastest,leaveOpen:true);
                    if(Length>0) encoder.Write(first!,0,(int)Length);
                }
                encoder.Write(buffer,offset,count);
            }
            internal byte[]? Complete()
            {
                if(encoder==null) return first.AsSpan(0,(int)Length).ToArray();
                encoder.Dispose();
                encoder=null;
                return pages!.Length<Length ? pages.Own() : null;
            }
            protected override void Dispose(bool disposing)
            {
                if(disposing)
                {
                    try { encoder?.Dispose(); }
                    finally
                    {
                        if(first!=null) ArrayPool<byte>.Shared.Return(first,clearArray:true);
                        first=null;
                    }
                }
                base.Dispose(disposing);
            }
        }

        private bool Reserve(int bytes, bool prior = false, int entries = 1, int savings = 0)
        {
            if (closed) return false;
            // Already sealed histories may use the last entry. Playing
            // through a full save must not invalidate its original boundary.
            int spare = prior ? 0 : 1;
            bool payload = bytes > RecordedMatch.MaximumBytes - RecordedMatch.BodyBytes(seed)
                - spare * RecordedMatch.MarkBytes - size;
            long work=checked((long)bytes+savings);
            payload |= work > RecordedMatch.ExpandedLimit - RecordedMatch.BodyBytes(seed)
                - spare * RecordedMatch.MarkBytes - expanded;
            if (payload || entries > RecordedMatch.MaximumEntries - spare - inputs.Count - marks.Count)
            {
                string label = payload ? "byte" : "entry";
                if (marks.Count==0)
                    throw new InvalidDataException($"Opening exceeds the archive {label} limit.");
                Error = $"Recording reached the archive {label} limit. Last sealed tick {LastSealedTick}, input {LastSealedInput}.";
                if(chain!=null) interrupted=this.prior.Marks!=0;
                Dispose();
                return false;
            }
            expanded=checked(expanded+work);
            size=checked(size+bytes);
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

        private byte[] Retain(int seat,ReadOnlySpan<byte> next)
        {
            MatchStream.Check(game.IsParticipantSeat(seat) && next.Length != 0 && next[0] <= 1,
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
                    var middle = next.Slice(prefix, next.Length - prefix - suffix);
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
            // The source can be the live writer or an imported archive.
            // Only this exact owning block may escape into the journal.
            return next.ToArray();
        }

        // A live decision is either one full record or three exact slices
        // of immutable journal storage. Only an export needs an owning copy.
        private readonly struct DecisionParts
        {
            internal readonly ReadOnlyMemory<byte> Prefix,Middle,Suffix;
            internal int Length => Prefix.Length+Middle.Length+Suffix.Length;

            internal DecisionParts(MatchInputs source,int index,bool packed)
            {
                var item=source[index];
                var data=item.Data!;
                if(!packed || data.Length>0 && data[0]<=1)
                {
                    Prefix=Suffix=default;
                    Middle=data;
                    return;
                }
                MatchStream.Check(data.Length>=ChangeHeader && data[0]==Change,"Invalid decision block.");
                int anchor=BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(AnchorAt));
                int length=BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(LengthAt));
                int prefix=BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(PrefixAt));
                int suffix=BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(SuffixAt));
                MatchStream.Check((uint)anchor<index && source[anchor].Origin==InputOrigin.Decision &&
                    source[anchor].Seat==item.Seat,"Invalid decision anchor.");
                var basis=source[anchor].Data!;
                MatchStream.Check(basis.Length>ChangeHeader && basis[0]==1 && length>data.Length &&
                    length<=Duel.BlockLimit && (uint)prefix<=basis.Length &&
                    (uint)suffix<=basis.Length-prefix && length-prefix-suffix==data.Length-ChangeHeader,
                    "Invalid decision change.");
                Prefix=basis.AsMemory(0,prefix);
                Middle=data.AsMemory(ChangeHeader);
                Suffix=basis.AsMemory(basis.Length-suffix);
            }

            internal int Read(int position,Span<byte> target)
            {
                if(Prefix.IsEmpty && Suffix.IsEmpty)
                {
                    int length=Math.Min(target.Length,Middle.Length-position);
                    Middle.Span.Slice(position,length).CopyTo(target);
                    return length;
                }
                int count=0;
                Copy(Prefix.Span,ref position,target,ref count);
                Copy(Middle.Span,ref position,target,ref count);
                Copy(Suffix.Span,ref position,target,ref count);
                return count;
            }

            private static void Copy(ReadOnlySpan<byte> source,ref int position,Span<byte> target,ref int count)
            {
                if(count==target.Length) return;
                if(position>=source.Length) { position-=source.Length; return; }
                int n=Math.Min(source.Length-position,target.Length-count);
                source.Slice(position,n).CopyTo(target.Slice(count));
                count+=n;
                position=0;
            }
        }

        private static byte[] Expand(MatchInputs inputs,int index)
        {
            var parts=new DecisionParts(inputs,index,true);
            var state=new byte[parts.Length];
            parts.Read(0,state);
            return state;
        }

        // One reusable reader per cursor. Never point the controller at
        // another journal's bytes, even on failed seeks or a short record.
        internal sealed class DecisionReader : Stream
        {
            private readonly MatchStream record;
            private DecisionParts parts;
            private int position;
            internal DecisionReader() => record=new MatchStream(new BinaryReader(this));
            internal void Load(Duel game,MatchInputs inputs,int index,bool packed)
            {
                record.ResetRecord();
                parts=new DecisionParts(inputs,index,packed);
                try { game.LoadOpponent(inputs[index].Seat,record); }
                finally { position=0; parts=default; }
            }
            public override int Read(byte[] bytes,int offset,int count) => Read(bytes.AsSpan(offset,count));
            public override int Read(Span<byte> destination)
            {
                int n=parts.Read(position,destination);
                position+=n;
                return n;
            }
            public override int ReadByte()
            {
                Span<byte> value=stackalloc byte[1];
                return Read(value)==0 ? -1 : value[0];
            }
            public override long Length => parts.Length;
            public override long Position { get=>position; set=>throw new NotSupportedException(); }
            public override bool CanRead => true;
            public override bool CanSeek => false;
            public override bool CanWrite => false;
            public override void Flush() { }
            public override long Seek(long offset,SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();
            public override void Write(byte[] bytes,int offset,int count) => throw new NotSupportedException();
        }

        internal static MatchInputs Snapshot(MatchInputs source)
        {
            var result=new MatchInputJournal();
            for(int i=0;i<source.Length;i++)
            {
                var item=source[i];
                result.Add(item.Origin==InputOrigin.Decision ? WithState(item,Expand(source,i)) : item);
            }
            return result.Prefix;
        }

        private void Append(MatchInput item,bool prior=false,ReadOnlySpan<byte> decision=default)
        {
            if(decision.IsEmpty) decision=item.Data;
            // Charge the full canonical size before retaining a block.
            if(!Reserve(RecordedMatch.InputBytes+DirectiveCodec.Size+decision.Length,prior)) return;
            if(item.Origin==InputOrigin.Decision) item=WithState(item,Retain(item.Seat,decision));
            inputs.Add(item);
        }

        internal void Order(int tick, int seat, Directive order, InputOrigin origin, bool accepted) =>
            Append(new MatchInput(tick, seat, order, origin, accepted));

        internal void CompleteMarch(int start,ReadOnlySpan<Directive> planned)
        {
            if(closed || start==inputs.Count) return;
            int count=inputs.Count-start;
            bool identical=count==planned.Length;
            for(int i=0;identical && i<count;i++)
            {
                var actual=inputs[start+i].Order;
                var hint=planned[i];
                identical=actual.Action==Maneuver.March && actual.Unit==hint.Unit &&
                    actual.X==hint.X && actual.Y==hint.Y && !DirectiveCodec.Extended(actual);
            }
            if(identical || !Reserve(MarchPlan.Size(planned.Length),entries:0)) return;
            AttachMarch(start,MarchPlan.Encode(count,planned));
        }

        // The first attempt is published unannotated until every ordered
        // submission and check returns. A cut taken earlier stays immutable.
        internal void CompleteMarch(int start,byte[] bytes)
        {
            if(closed || inputs.Count-start!=new MarchPlan(bytes).Attempts ||
               !Reserve(bytes.Length,entries:0)) return;
            AttachMarch(start,(byte[])bytes.Clone());
        }

        private void AttachMarch(int start,byte[] bytes)
        {
            new MarchPlan(bytes).Check(inputs.Current.Slice(start));
            inputs.Amend(start,WithState(inputs[start],bytes));
        }

        // One writer, one recoverable prefix. Keep indices only. A failure
        // may follow a published command between periodic marks, or happen
        // partway through a controller decision with several nested orders.
        private (int Tick,int Inputs,int Marks,int Checkpoints) prior;
        private bool interrupted;
        private MatchTimeline? rolloverRecovery;
        private FrozenMatchChain? deliveryRecovery;
        private FrozenMatchChain? sealedDelivery;
        internal void BeforeWrite()
        {
            if(chain!=null && Error==null && !closed &&
                (inputs.Count!=0 || game.Tick!=marks[0].Tick) &&
                (size>=segmentBytes || expanded>=segmentBytes || inputs.Count+marks.Count>=segmentEntries))
            {
                try { SealSegment(); }
                catch(Exception e) when(CannotRecord(e)) { }
            }
            prior=(game.Tick,inputs.Count,marks.Count,checkpoints.Count);
        }

        // Rotate only before a top-level authoritative operation. Commands
        // nested in one controller turn and its decision payload cannot land
        // in different files. The format's hard budgets still apply.
        internal void ContinueIn(MatchChainWriter sink,
            long targetBytes=64L*1024*1024,int targetEntries=65_536)
        {
            game.RequireAuthority();
            if(closed || chain!=null || targetBytes<=0 || targetBytes>RecordedMatch.MaximumBytes/2 ||
                targetEntries<2 || targetEntries>RecordedMatch.MaximumEntries/2)
                throw new ArgumentOutOfRangeException(nameof(targetBytes),"Invalid match segment budget or owner.");
            if(sink==null) throw new ArgumentNullException(nameof(sink));
            sink.Attach(marks[0].Tick,inputs.Count==0 && marks.Count==1);
            chain=sink;
            chainTerrain=game.CheckpointTerrain.DepositGround();
            segmentFirstInput=chain.Applied;
            if(chain.HasSegments)
            {
                startTick=chain.StartTick;
                segmentRolled=true;
            }
            segmentBytes=targetBytes;
            segmentEntries=targetEntries;
        }

        internal void FinishChain(bool completed)
        {
            if(chain==null) throw new InvalidOperationException("No active match chain.");
            var history=completed ? FreezeSegment() : LastValidPrefix();
            if(!chain.HasSegments || history.End.Applied!=0 || history.End.Tick!=history.StartTick)
                chain.Append(history.Export(chainTerrain));
            if(completed) chain.Complete();
        }

        private void SealSegment()
        {
            var old=FreezeSegment();
            // The cut predates the next operation. Its exact final digest
            // remains usable even if the storage write damages the spool tail.
            rolloverRecovery=old;
            var opening=Checkpoint(game,0);
            var next=MatchKnowledge.Window(game,opening);
            long bytes=checked(next.WindowBytes+RecordedMatch.MarkBytes+(long)opening.StoredBytes);
            RecordedMatch.CheckBodySize(checked(bytes+RecordedMatch.BodyBytes(seed)+RecordedMatch.MarkBytes));
            RecordedMatch.CheckExpandedSize(checked(bytes+opening.Savings+RecordedMatch.BodyBytes(seed)+RecordedMatch.MarkBytes));
            var nextInputs=new MatchInputJournal();
            var nextMarks=new Journal<MatchMark>();
            var nextCheckpoints=new Journal<int>();
            var nextIdentity=new object();
            nextMarks.Add(opening);
            nextCheckpoints.Add(0);
            next.Remember(0,game);

            chain!.Append(old.Export(chainTerrain));
            segmentFirstInput=chain.Applied;
            segmentRolled=true;
            inputs=nextInputs;
            marks=nextMarks;
            checkpoints=nextCheckpoints;
            controllers=null;
            identity=nextIdentity;
            knowledge=next;
            stagedAtStart=game.StagedSource;
            size=bytes;
            expanded=checked(bytes+opening.Savings);
            rolloverRecovery=null;
        }

        internal void Interrupt()
        {
            // A capacity or storage failure keeps its stricter sealed cutoff.
            if (Error!=null || closed) return;
            interrupted=prior.Marks!=0;
            Error="Interrupted match. Only completed operations can be recovered.";
        }

        private bool CannotRecord(Exception error)
        {
            if (!(error is IOException or InvalidDataException or InvalidOperationException or ArgumentException or OverflowException
                or UnauthorizedAccessException or NotSupportedException or System.Security.SecurityException))
                return false;
            Error = $"Recording stopped at tick {game.Tick}. {error.Message}";
            if(chain!=null) interrupted=prior.Marks!=0;
            Dispose();
            return true;
        }

        // One simulation owner reuses this writer. Retain examines a
        // synchronous borrow and copies only a new anchor or changed middle.
        private DecisionWriter? decisions;
        private sealed class DecisionBytes : MemoryStream
        {
            public override int Capacity
            {
                get => base.Capacity;
                set
                {
                    if(value==base.Capacity) return;
                    MatchStream.Check(value<=Duel.BlockLimit,"Decision block too large.");
                    var old=GetBuffer();
                    int count=(int)Length;
                    base.Capacity=value;
                    old.AsSpan(0,count).Clear();
                }
            }
        }

        private sealed class DecisionWriter : IDisposable
        {
            internal readonly MemoryStream Bytes=new DecisionBytes();
            private readonly BinaryWriter writer;
            private readonly MatchStream record;
            internal DecisionWriter()
            {
                // Reserve can close the recorder inside Write. Keep the
                // owned memory accessible until its finally clears it.
                writer=new BinaryWriter(Bytes,System.Text.Encoding.UTF8,leaveOpen:true);
                record=new MatchStream(writer);
            }

            internal void Write(MatchRecording owner,int seat)
            {
                record.ResetRecord();
                try
                {
                    owner.game.OpponentState(record,seat);
                    var data=Bytes.GetBuffer().AsSpan(0,checked((int)Bytes.Length));
                    owner.Append(new MatchInput(owner.game.Tick,seat,default,InputOrigin.Decision,true),decision:data);
                }
                finally
                {
                    Bytes.GetBuffer().AsSpan(0,(int)Bytes.Length).Clear();
                    Bytes.SetLength(0);
                }
            }
            public void Dispose() => writer.Dispose();
        }

        internal void Decision(int seat)
        {
            if(closed) return;
            try { (decisions??=new DecisionWriter()).Write(this,seat); }
            catch (Exception e) when (CannotRecord(e)) { }
        }

        internal void AfterStep(int from)
        {
            // Successful steps are implicit between tick stamps. A no-op step
            // during pause or before readiness has a distinct position.
            if (game.Tick == from)
            {
                Append(new MatchInput(from, -1, default, InputOrigin.IdleStep, false));
                ObserveRecent();
                return;
            }
            int elapsed = game.Tick - StartTick;
            try
            {
                if (elapsed % interval == 0) Mark(true);
                else if (elapsed % frequency == 0) Mark(false);
            }
            catch (Exception e) when (CannotRecord(e)) { }
            ObserveRecent();
        }

        private void AppendMark(MatchMark mark)
        {
            if(mark.HasState) checkpoints.Add(marks.Count);
            marks.Add(mark);
        }

        // Decoded archives and clips have their own mark numbering. Use
        // actual states, never the advertised cadence or another branch.
        internal static ReadOnlyMemory<int> IndexCheckpoints(MatchMark[] source)
        {
            var index=new Journal<int>();
            for(int i=0;i<source.Length;++i)
                if(source[i].HasState) index.Add(i);
            return index.Prefix;
        }

        private void Mark(bool checkpoint)
        {
            var mark=checkpoint ? Checkpoint(game,inputs.Count) :
                new MatchMark(game.Tick,inputs.Count,Fingerprint(game),null);
            RetainMark(mark);
        }

        private void RetainMark(MatchMark mark)
        {
            if (!Reserve(RecordedMatch.MarkBytes + mark.StoredBytes,savings:mark.Savings)) return;
            AppendMark(mark);
            if(mark.HasState) knowledge.Remember(marks.Count-1,game);
        }

        // The interrupted writer cannot supply a new fingerprint. Export
        // replays the exact prior cursor, including unmarked completed work.
        internal MatchTimeline LastValidPrefix()
        {
            if(rolloverRecovery!=null) return rolloverRecovery;
            if (interrupted)
                return new MatchTimeline(identity,inputs.Prefix.Slice(0,prior.Inputs),
                    marks.Prefix.Slice(0,prior.Marks),checkpoints.Prefix.Slice(0,prior.Checkpoints),
                    prior.Tick,game.StagedSource,seed,game.Scale,knowledge,interval,frequency,
                    packed:true,openingStaged:stagedAtStart);
            var last = marks[marks.Count - 1];
            return Prefix(last.Tick,last.Applied,last.Hash);
        }
        internal RecordedMatch LastValid() => LastValidPrefix().Export();

        // A Watch batch may have journalled the next controller turn before
        // its world report failed. Only a report from this recording commits
        // that turn for this reader.
        internal MatchTimeline RecoverPublication(MatchTimeline? history)
        {
            if (history == null) return LastValidPrefix();
            if (history.End.Source != identity) throw new InvalidOperationException("Foreign Watch history.");
            return history;
        }

        private MatchTimeline Prefix(int tick,int count,byte[]? hash=null)
        {
            return new MatchTimeline(identity,inputs.Prefix.Slice(0,count),marks.Prefix,checkpoints.Prefix,
                tick,game.StagedSource,
                seed,game.Scale,knowledge,interval,frequency,packed:true,openingStaged:stagedAtStart,finalHash:hash);
        }

        // Call on the producer at the publication boundary, after complete
        // operations. Overflow closes the journal without certifying its tail.
        internal MatchTimeline? PublishTimeline()
        {
            CheckFixtureComplete();
            if (closed || Error!=null) return null;
            if (chain?.HasSegments==true) return null;
            game.RequireAuthority();
            return Prefix(game.Tick,inputs.Count);
        }

        internal FrozenMatchChain? PublishChain()
        {
            CheckFixtureComplete();
            if(closed || Error!=null || !HasRolled) return null;
            game.RequireAuthority();
            return new FrozenMatchChain(chain!.Prefix,Prefix(game.Tick,inputs.Count),chain,chainTerrain);
        }

        internal FrozenMatchChain FreezeChain() =>
            new FrozenMatchChain(chain?.Prefix??default,FreezeSegment(),chain,chainTerrain);

        internal FrozenMatchChain SealForDelivery()
        {
            if(sealedDelivery!=null) return sealedDelivery;
            var capture=FreezeChain();
            if(chain?.Path==null) return capture;
            deliveryRecovery=capture;
            try
            {
                sealedDelivery=capture.SealForDelivery(chain);
                deliveryRecovery=null;
                return sealedDelivery;
            }
            catch(Exception e) when(CannotRecord(e)) { throw; }
        }

        internal FrozenMatchChain RecoverChain()
        {
            if(deliveryRecovery!=null || sealedDelivery!=null) return (deliveryRecovery??sealedDelivery)!;
            if(chain!=null && !closed && Error==null)
            {
                // A clean exit can occur between periodic checkpoints.
                // Preserve the exact current operation without certifying a
                // terminal result. A failed authority falls back below.
                try { return FreezeChain(); }
                catch(Exception error) when(CannotRecord(error)) { }
            }
            return new FrozenMatchChain(chain?.RecoveryPrefix()??default,LastValidPrefix(),chain,chainTerrain);
        }

        // The producer alone can certify the current cut. Expansion of packed
        // controller history and all archive work can run after handoff, even
        // after this recorder has grown, stopped, or been disposed.
        internal MatchTimeline Freeze()
        {
            if(chain?.HasSegments==true)
                throw new InvalidOperationException("This recording is a match chain. Save the complete chain.");
            return FreezeSegment();
        }

        private MatchTimeline FreezeSegment()
        {
            CheckFixtureComplete();
            if (Error != null) throw new InvalidOperationException(Error);
            if (closed) throw new ObjectDisposedException(nameof(MatchRecording));
            var last = marks[marks.Count - 1];
            var current = Fingerprint(game);
            if (last.Tick == game.Tick && last.Applied == inputs.Count && !last.Hash.AsSpan().SequenceEqual(current))
                throw new InvalidDataException($"Unrecorded edit at tick {game.Tick}, operation {inputs.Count}.");
            return Prefix(game.Tick,inputs.Count,current);
        }

        public RecordedMatch Capture() => Freeze().Export(game.Participants.Paired ? null : game.CheckpointTerrain);

        // Implemented only by the checks assembly for explicitly scoped runs.
        partial void CheckFixtureComplete();
        partial void ObserveRecent();
        partial void Closing();

        public void Dispose()
        {
            if (closed) return;
            Closing();
            game.Unlink(this);
            decisions?.Dispose();
            decisions=null;
            closed = true;
        }
    }
}
