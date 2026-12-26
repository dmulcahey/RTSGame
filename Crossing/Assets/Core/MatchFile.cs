#nullable enable
using System;
using System.Buffers;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;

namespace Crossing
{
    // A private window owns only the authorized facts missing from its
    // opening state. No earlier world, orders, observer hints or Full rows.
    // The archive digest covers this section. State fingerprints do not.
    internal sealed partial class MatchKnowledge
    {
        private readonly byte[]? window;
        internal int WindowBytes => window?.Length??0;
        internal MatchKnowledge() { }
        private MatchKnowledge(byte[]? record) => window=record;
        internal void WriteWindow(BinaryWriter writer)
        {
            if(window!=null) writer.Write(window);
        }

        internal static MatchKnowledge Window(Duel game,MatchMark opening)
        {
            using var bytes=new MemoryStream();
            using var writer=new BinaryWriter(bytes);
            game.WindowFacts(new MatchStream(writer),opening);
            MatchStream.Check(bytes.Length<=Duel.BlockLimit,"Clip knowledge exceeds the private state budget.");
            return new MatchKnowledge(bytes.ToArray());
        }

        internal static MatchKnowledge ReadWindow(byte[] record,MatchMark opening,RidgeScaleSnapshot scale)
        {
            using var input=new BinaryReader(new MemoryStream(record,false));
            var game=Duel.RestoreState(opening.State!,scale);
            try { game.WindowFacts(new MatchStream(input),opening); }
            catch(EndOfStreamException e) { throw new InvalidDataException("Incomplete clip knowledge.",e); }
            MatchStream.Check(input.BaseStream.Position==record.Length,"Unexpected clip knowledge.");
            var knowledge=new MatchKnowledge(record);
            knowledge.Remember(0,game);
            return knowledge;
        }
    }

    public sealed partial class Duel
    {
        // Re-derive membership, grants, terrain and physical identities from
        // the canonical checkpoint. Only annotate already disclosed contacts.
        // Neither the survey plane nor historical markers participate in
        // visibility tests, command admission, targeting or path planning.
        internal void WindowFacts(MatchStream io,MatchMark opening)
        {
            const int version=1;
            MatchStream.Check(io.Number(version)==version && io.Number(Tick)==Tick && Tick==opening.Tick &&
                opening.Applied==0 && io.Number(SeatCount)==SeatCount,"Wrong clip opening.");
            foreach(byte value in opening.Hash)
                MatchStream.Check(io.Byte(value)==value,"Knowledge belongs to a different opening state.");
            PrepareKnowledge();
            for(int seat=0;seat<SeatCount;seat++)
            {
                var viewer=sightings![seat]!;
                MatchStream.Check(io.Number(seat)==seat && io.Number(SightMask(seat))==SightMask(seat) &&
                    io.Number(viewer.Through)==shotSerial[seat],"Wrong clip perspective or event cursor.");
                ulong serial=io.Bits((ulong)viewer.Serial);
                int count=viewer.Current.Active.Length;
                MatchStream.Check(serial<=(ulong)int.MaxValue*RidgeCapacity.Save.Contacts &&
                    serial>=(ulong)count && io.Number(count)==count,"Wrong clip contact count.");
                var used=io.Reading ? new HashSet<int>() : null;
                var stamps=io.Reading ? new HashSet<ulong>() : null;
                void Contact(Disclosure row)
                {
                    int id=io.Number(row.Id);
                    ulong stamp=io.Bits((ulong)row.Serial);
                    int since=io.Number(row.Since),after=io.Number(row.After);
                    if(!io.Reading) return;
                    MatchStream.Check(used!.Add(id) && stamp>0 && stamp<=serial && stamps!.Add(stamp) &&
                        (uint)since<=Tick && (uint)after<=viewer.Through,"Invalid clip contact continuity.");
                    if(!viewer.Current.TryGetValue(id,out var seen))
                        throw new InvalidDataException("Clip contact was not disclosed.");
                    seen.Serial=(long)stamp;
                    seen.Since=since;
                    seen.After=after;
                    viewer.Current.Put(this,seen);
                }
                if(io.Reading)
                {
                    // Archived contacts bind by ID regardless of original storage order.
                    for(int i=0;i<count;i++) Contact(default);
                    viewer.Serial=(long)serial;
                }
                else if(count!=0)
                {
                    // A local loss swaps the last disclosure into the vacated
                    // slot. A checkpoint rebuilds in roster order. Emit the
                    // same foreign ranks as publication without moving either.
                    var grid=dependencies.Knowledge!.Grid;
                    int written=0;
                    for(int page=0;page*PublicationWidth<units.Count;page++)
                    {
                        ulong foreign=viewer.Members(page)&~grid.PublicationOwners(seat,page);
                        while(foreign!=0)
                        {
                            int rank=page*PublicationWidth+WorldGeneration.Take(ref foreign);
                            Contact(viewer.Current[units[rank].Id]);
                            written++;
                        }
                    }
                    MatchStream.Check(written==count,"Incomplete clip disclosure ranks.");
                }
                if(viewer.Explored is RidgeExploration land) WindowLand(io,seat,viewer,land);
            }
        }

        private void WindowLand(MatchStream io,int seat,Sightings viewer,RidgeExploration land)
        {
            int cells=checked(RidgeExploration.Columns(layout)*RidgeExploration.Rows(layout));
            var words=land.CloneWords();
            MatchStream.Check(land.Matches(layout,seat) && words.Length==CandidateWords(cells) &&
                io.Number(cells)==cells,"Wrong clip survey.");
            for(int i=0;i<words.Length;i++)
            {
                uint bits=unchecked((uint)io.Number(unchecked((int)words[i])));
                MatchStream.Check((bits&words[i])==words[i],"Clip removed currently explored land.");
                words[i]=bits;
            }
            if((cells&31)!=0)
                MatchStream.Check((words[words.Length-1]>>(cells&31))==0,"Clip survey exceeds map bounds.");

            // A free-placement survey already owns remembered lots. Legacy
            // fixed sites may persist outside current sight after a loss.
            var current=land.Buildings;
            int count=io.Count(current.Length,RidgeCapacity.Save.SiteLayerCapacity);
            var places=io.Reading ? new RidgeExploration.Building[count] : null;
            var expected=io.Reading ? current.ToArray().ToDictionary(b=>b.Id) : null;
            var ids=io.Reading ? new HashSet<int>() : null;
            for(int i=0;i<count;i++)
            {
                var b=io.Reading ? default : current[i];
                int id=io.Number(b.Id),owner=io.Number(b.Owner);
                var kind=b.Kind;
                io.Field(ref kind);
                int x=io.Number(b.X),y=io.Number(b.Y),tick=io.Number(b.Tick);
                bool live=io.Flag(b.Live);
                if(!io.Reading) continue;
                MatchStream.Check(id>0 && ids!.Add(id) && Player(owner) && owner!=seat &&
                    RidgeDesigns.Building(kind) && layout.Contains(x,y) && tick>=-1 && tick<=Tick &&
                    (!live || tick==-1),"Invalid remembered clip site.");
                if(expected!.TryGetValue(id,out var now))
                {
                    MatchStream.Check(now.Owner==owner && now.Kind==kind && now.X==x && now.Y==y && now.Live==live,
                        "Clip changed a reported site.");
                    expected.Remove(id);
                }
                else MatchStream.Check(!layout.FreePlacement && !live && tick>=0 && id<nextId.Max() &&
                    RidgeDesigns.Supports(sides[owner],kind) && !SeesPoint(seat,x,y,default) &&
                    !viewer.Current.TryGetValue(id,out _),"Clip introduced an unauthorized site.");
                places![i]=new RidgeExploration.Building(id,owner,kind,x,y,live,tick);
            }
            if(!io.Reading) return;
            MatchStream.Check(expected!.Count==0,"Clip dropped a reported site.");
            viewer.Survey=new SurveyMemory();
            viewer.Survey.Restore(new RidgeExploration(layout,seat,words,places!),layout,seat,Tick);
        }
    }

    // Count actual canonical bytes as the serializer drains its buffer. Flush
    // must not inject a DEFLATE sync marker. The owner finishes the codec once.
    internal abstract class MatchOutput : Stream
    {
        private long length;
        protected abstract void Append(byte[] buffer, int offset, int count, long nextLength);
        public sealed override void Write(byte[] buffer, int offset, int count)
        {
            Append(buffer, offset, count, length + count);
            length += count;
        }
        public override long Length => length;
        public override long Position { get => length; set => throw new NotSupportedException(); }
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
    }

    public sealed partial class RecordedMatch
    {
        // These are live layouts. Unscaled arenas, standard Ridge and changed
        // physical profiles all record today. A caller cannot select a writer.
        internal const int UnscaledFileVersion = 2;
        public const int FileVersion = 3;
        public const int ProfileFileVersion = 4;
        public const int RosterFileVersion = 5;

        private static int ArchiveFor(int state) => state switch
        {
            Duel.UnscaledStateFormat => UnscaledFileVersion,
            Duel.StateFormat => FileVersion,
            Duel.ProfileStateFormat => ProfileFileVersion,
            Duel.RosterStateFormat => RosterFileVersion,
            _ => throw new InvalidDataException("Unsupported checkpoint format.")
        };
        internal static int ArchiveState(int archive, RidgeScaleSnapshot scale)
        {
            int state = archive == RosterFileVersion ? Duel.RosterStateFormat :
                Duel.StateFor(archive != UnscaledFileVersion, scale);
            MatchStream.Check(archive == ArchiveFor(state),
                "Incompatible match format or physical profile. Open it with its original game version.");
            return state;
        }
        public const int GameRevision = 1;
        private const int Magic = 0x314D4352;
        private const int HashLength = 32;
        private const byte StagedFlag=1,WindowFlag=2;
        // Uncompressed sizes under WriteBody, shared by admission and the
        // reader. Include the block length even for absent data.
        internal const int InputBytes = 3 * sizeof(int) + 2;
        internal const int MarkBytes = 3 * sizeof(int) + HashLength;
        internal static int BodyBytes(int? seed) => 5 * sizeof(int) + 2 + (seed.HasValue ? sizeof(int) : 0);
        private const int Header = 8 * sizeof(int);
        internal const int FileLimit = checked(MaximumBytes + 1024 * 1024);

        // Check every declared length before allocating its destination.
        internal static void CheckBodySize(long size) =>
            MatchStream.Check(size > 0 && size <= MaximumBytes, "Invalid match content size.");

        internal static void CheckFileSize(long size) =>
            MatchStream.Check(size > Header + HashLength && size <= FileLimit, "Invalid match length.");

        private static byte[] Exact(BinaryReader reader, int size, int limit = Duel.BlockLimit)
        {
            MatchStream.Check(size >= 0 && size <= limit &&
                size <= reader.BaseStream.Length - reader.BaseStream.Position, "Truncated match data.");
            byte[] bytes = reader.ReadBytes(size);
            MatchStream.Check(bytes.Length == size, "Incomplete match data.");
            return bytes;
        }

        private static void Block(BinaryWriter writer, byte[]? bytes)
        {
            writer.Write(bytes?.Length ?? 0);
            if (bytes != null) writer.Write(bytes);
        }

        private static byte[]? Block(BinaryReader reader, int limit)
        {
            int size = reader.ReadInt32();
            return size == 0 ? null : Exact(reader, size, limit);
        }

        private void WriteBody(BinaryWriter writer)
        {
            writer.Write(GameRevision);
            writer.Write((byte)((StagedAtStart ? StagedFlag : 0) |
                (Timeline.Knowledge.WindowBytes>0 ? WindowFlag : 0)));
            writer.Write(SnapshotEvery);
            writer.Write(FingerprintEvery);
            writer.Write(Seed.HasValue);
            if (Seed.HasValue) writer.Write(Seed.Value);
            writer.Write(Inputs.Length);
            foreach (var i in Inputs)
            {
                writer.Write(i.Tick);
                writer.Write((byte)i.Origin);
                writer.Write(i.Seat);
                DirectiveCodec.Write(writer, i.Order, WorldScale);
                writer.Write(i.Accepted);
                Block(writer, i.Data);
            }
            writer.Write(Marks.Length);
            foreach (var mark in Marks)
            {
                writer.Write(mark.Tick);
                writer.Write(mark.Applied);
                writer.Write(mark.Hash);
                Block(writer, mark.State);
            }
            Timeline.Knowledge.WriteWindow(writer);
        }

        private sealed class CompressedBody : MatchOutput
        {
            private readonly DeflateStream compressed;
            internal CompressedBody(DeflateStream compressed) => this.compressed = compressed;
            protected override void Append(byte[] buffer, int offset, int count, long nextLength)
            {
                CheckBodySize(nextLength);
                compressed.Write(buffer, offset, count);
            }
        }

        private static byte[] ArchiveDigest(byte[] data, int length)
        {
            using var hash = System.Security.Cryptography.SHA256.Create();
            return hash.ComputeHash(data, 0, length);
        }

        // The envelope length precedes its compressed bytes. Retain only
        // pooled pages until length and digest are known, then drain directly
        // to the private writer. A 64 KiB pool bucket stays below the LOH.
        internal sealed class ArchiveBuffer : MatchOutput
        {
            internal const int PageSize=64*1024;
            private readonly List<byte[]> pages=new();
            private readonly bool checkpoint;
            private bool closed;
            internal ArchiveBuffer(bool checkpoint=false) => this.checkpoint=checkpoint;
            protected override void Append(byte[] buffer,int offset,int count,long nextLength)
            {
                if(closed) throw new ObjectDisposedException(nameof(ArchiveBuffer));
                if(checkpoint) Duel.CheckStateSize(nextLength);
                else MatchStream.Check(nextLength<=FileLimit,"Compressed match is too large.");
                var remaining=buffer.AsSpan(offset,count);
                int position=(int)Length%PageSize;
                while(!remaining.IsEmpty)
                {
                    if(position==0) pages.Add(ArrayPool<byte>.Shared.Rent(PageSize));
                    int take=Math.Min(remaining.Length,PageSize-position);
                    remaining.Slice(0,take).CopyTo(pages[pages.Count-1].AsSpan(position,take));
                    remaining=remaining.Slice(take);
                    position=0;
                }
            }

            internal void SetBodyLength(int bytes) =>
                BinaryPrimitives.WriteInt32LittleEndian(pages[0].AsSpan(Header-sizeof(int)),bytes);
            internal void Drain(BinaryWriter writer)
            {
                if(closed) throw new ObjectDisposedException(nameof(ArchiveBuffer));
                for(int i=0;i<pages.Count;i++)
                    writer.Write(pages[i],0,Math.Min(PageSize,(int)Length-i*PageSize));
            }
            // Only the final exact image escapes. Page padding and unused
            // capacity never enter a checkpoint, an archive or a digest.
            internal byte[] Own()
            {
                if(closed) throw new ObjectDisposedException(nameof(ArchiveBuffer));
                var bytes=new byte[(int)Length];
                for(int i=0;i<pages.Count;i++)
                {
                    int offset=i*PageSize;
                    pages[i].AsSpan(0,Math.Min(PageSize,bytes.Length-offset)).CopyTo(bytes.AsSpan(offset));
                }
                return bytes;
            }
            internal byte[] Digest()
            {
                if(closed) throw new ObjectDisposedException(nameof(ArchiveBuffer));
                using var hash=System.Security.Cryptography.SHA256.Create();
                for(int i=0;i<pages.Count;i++)
                    hash.TransformBlock(pages[i],0,Math.Min(PageSize,(int)Length-i*PageSize),pages[i],0);
                hash.TransformFinalBlock(Array.Empty<byte>(),0,0);
                return hash.Hash!;
            }
            protected override void Dispose(bool disposing)
            {
                if(disposing && !closed)
                {
                    closed=true;
                    // The pool also serves readers outside this match.
                    foreach(var page in pages) ArrayPool<byte>.Shared.Return(page,clearArray:true);
                    pages.Clear();
                }
                base.Dispose(disposing);
            }
        }

        public byte[] Encode()
        {
            using var archive=Compress();
            return archive.Own();
        }

        internal ArchiveBuffer Compress()
        {
            var output=new ArchiveBuffer();
            try { Encode(output); return output; }
            catch { output.Dispose(); throw; }
        }

        private void Encode(ArchiveBuffer output)
        {
            using var writer = new BinaryWriter(output,System.Text.Encoding.UTF8,true);
            writer.Write(Magic);
            writer.Write(SourceVersion);
            writer.Write((int)CombatRules);
            writer.Write(StateVersion);
            writer.Write(RidgeConfig.Version);
            writer.Write(RidgeMap.Version);
            writer.Write(Duel.Rate);
            writer.Write(0); // Backfill the uncompressed length before hashing the envelope.
            int length;
            using (var compressed = new DeflateStream(output, CompressionLevel.Fastest, true))
            {
                var body = new CompressedBody(compressed);
                using var data = new BinaryWriter(new BufferedStream(body));
                WriteBody(data);
                data.Flush();
                length = (int)body.Length;
            }
            MatchStream.Check(output.Length <= FileLimit - HashLength, "Compressed match is too large.");
            output.SetBodyLength(length);
            writer.Write(output.Digest());
        }

        public static RecordedMatch Decode(byte[] file) => Decode(file, RidgeScale.Default);

        public static RecordedMatch Decode(byte[] file, RidgeScaleSnapshot scale, RidgeConfig? expectedRules = null)
        {
            var recording = Read(file, scale, expectedRules);
            MatchStream.Check(!recording.Staged, "Development fixtures cannot be loaded as player matches.");
            return recording;
        }

        internal static RecordedMatch Read(byte[] file) => Read(file, RidgeScale.Default);

        internal static RecordedMatch Read(byte[] file, RidgeScaleSnapshot scale, RidgeConfig? expectedRules = null)
        {
            if (scale == null) throw new ArgumentNullException(nameof(scale));
            using var reader = OpenEnvelope(file);
            int stateVersion = ArchiveState(reader.ReadInt32(), scale);
            using var input = OpenBody(file, reader, stateVersion, out var combat);
            var io = new MatchStream(input);
            MatchStream.Check(io.Number() == GameRevision, "Incompatible game revision.");
            byte flags=io.Byte();
            MatchStream.Check((flags&~(StagedFlag|WindowFlag))==0,"Invalid match history flags.");
            return ReadHistory(input,stateVersion,(flags&StagedFlag)!=0,scale,expectedRules,combat,(flags&WindowFlag)!=0);
        }

        private static BinaryReader OpenEnvelope(byte[] file)
        {
            CheckFileSize(file.Length);
            var reader = new BinaryReader(new MemoryStream(file, 0, file.Length - HashLength, false));
            MatchStream.Check(reader.ReadInt32() == Magic, "Unknown match format.");
            return reader;
        }

        private static BinaryReader OpenBody(byte[] file, BinaryReader reader, int stateVersion, out RidgeCombatRules combat)
        {
            int end = file.Length - HashLength;
            combat=Duel.ReadCombatRules(reader.ReadInt32(),stateVersion);
            MatchStream.Check(
                reader.ReadInt32() == stateVersion && reader.ReadInt32() == RidgeConfig.Version &&
                reader.ReadInt32() == RidgeMap.Version && reader.ReadInt32() == Duel.Rate,
                "Incompatible match. Open it with its original version of The Crossing.");
            MatchStream.Check(ArchiveDigest(file, end).SequenceEqual(file.Skip(end)), "Damaged match file.");
            int length = reader.ReadInt32();
            CheckBodySize(length);
            // A valid digest does not prove the advertised expansion. Before
            // allocating more than the original archive budget, prove the
            // exact body length with one pooled page. Keep small reads single-pass.
            var source=reader.BaseStream;
            if(length>2*Duel.BlockLimit)
            {
                long start=source.Position;
                var page=ArrayPool<byte>.Shared.Rent(ArchiveBuffer.PageSize);
                try { Inflate(page,true); }
                finally { ArrayPool<byte>.Shared.Return(page,clearArray:true); }
                source.Position=start;
            }
            byte[] raw = new byte[length];
            Inflate(raw,false);
            return new BinaryReader(new MemoryStream(raw, false));

            void Inflate(byte[] buffer,bool probe)
            {
                using var deflate = new DeflateStream(source, CompressionMode.Decompress,leaveOpen:true);
                int pos = 0;
                while (pos < length)
                {
                    int offset=probe ? 0 : pos;
                    int n = deflate.Read(buffer, offset, Math.Min(buffer.Length-offset,length-pos));
                    MatchStream.Check(n > 0, "Incomplete match file.");
                    pos += n;
                }
                MatchStream.Check(deflate.ReadByte() == -1, "Extra data after match.");
            }
        }

        private static RecordedMatch ReadHistory(BinaryReader input, int stateVersion, bool staged,
            RidgeScaleSnapshot scale, RidgeConfig? expectedRules,RidgeCombatRules combat,bool window=false)
        {
            int length = (int)input.BaseStream.Length;
            bool scaled = stateVersion != Duel.UnscaledStateFormat;
            var io = new MatchStream(input);
            int snapshot = io.Number(), frequency = io.Number();
            MatchStream.Check(snapshot > 0 && frequency > 0, "Invalid recording intervals.");
            int? seed = io.Flag() ? io.Number() : null;
            int orderSize = scaled ? DirectiveCodec.Size : DirectiveCodec.LegacySize;
            int count = io.Count(0, Math.Min(MaximumEntries, length / (InputBytes + orderSize)));
            var events = new MatchInput[count];
            int prior = 0;
            for (int i = 0; i < events.Length; ++i)
            {
                int tick = io.Number();
                var kind = (InputOrigin)io.Byte();
                int seat = io.Number();
                var action = DirectiveCodec.Read(input, scaled);
                bool ok = io.Flag();
                var payload = Block(input, kind == InputOrigin.Fixture ? Duel.StateLimit : Duel.BlockLimit);
                MatchStream.Check(tick >= prior, "Unordered input history.");
                events[i] = new MatchInput(tick, seat, action, kind, ok, payload);
                prior = tick;
            }
            count = io.Count(0, Math.Min(MaximumEntries - count, length / MarkBytes));
            MatchStream.Check(count > 0, "No opening checkpoint.");
            var marks = new MatchMark[count];
            RidgeDeployment? opening = null;
            int lastTick = 0, lastPosition = 0;
            for (int i = 0; i < marks.Length; ++i)
            {
                int tick = io.Number(), applied = io.Number();
                MatchStream.Check(tick >= lastTick && applied >= lastPosition && applied <= events.Length &&
                    (applied == 0 || events[applied - 1].Tick <= tick) &&
                    (applied == events.Length || events[applied].Tick >= tick), "Invalid checkpoint index.");
                var hash = Exact(input, HashLength);
                var state = Block(input, Duel.StateLimit);
                MatchStream.Check(i > 0 || state != null && applied == 0, "Incomplete opening checkpoint.");
                if (state != null) MatchStream.Check(MatchRecording.Fingerprint(state).SequenceEqual(hash) &&
                    Duel.InspectCheckpoint(state, scale, i == 0 ? expectedRules : null, opening, out opening, out var atMark) == stateVersion && atMark==combat,
                    "Damaged or incompatible checkpoint.");
                marks[i] = new MatchMark(tick, applied, hash, state);
                lastTick = tick;
                lastPosition = applied;
            }
            var knowledge=window ? MatchKnowledge.ReadWindow(Exact(input,
                checked((int)(input.BaseStream.Length-input.BaseStream.Position))),marks[0],scale) : null;
            MatchStream.Check(lastPosition == events.Length &&
                input.BaseStream.Position == input.BaseStream.Length, "Incomplete match history.");
            // Inputs precede the opening mark on disk. Validate against that
            // exact roster, including records a later checkpoint could skip.
            int seats = opening?.Roster.Count ?? RidgeCapacity.PairedSeats;
            for (int i = 0; i < events.Length; ++i)
            {
                events[i].Validate(i, seats);
                if (events[i].Origin == InputOrigin.Controller && events[i].Data != null)
                {
                    MatchStream.Check(scaled,"Scout preparation requires a current survey.");
                    new MarchPlan(events[i].Data).Check(events.AsSpan(i));
                }
                if (events[i].Origin == InputOrigin.Fixture)
                    MatchStream.Check(Duel.InspectCheckpoint(events[i].Data!, scale, null, opening, out _, out var atEdit) == stateVersion && atEdit==combat,
                        "Fixture format changed during replay.");
            }
            return new RecordedMatch(events, marks, snapshot, frequency, seed, staged, scale,knowledge);
        }
    }
}
