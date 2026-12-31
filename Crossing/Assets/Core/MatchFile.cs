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

        internal bool MatchesWindow(Duel game,MatchMark opening) =>
            window.AsSpan().SequenceEqual(Window(game,opening).window);

        internal static MatchKnowledge Window(Duel game,MatchMark opening)
        {
            using var bytes=new MemoryStream();
            using var writer=new BinaryWriter(bytes);
            game.WindowFacts(new MatchStream(writer),opening);
            MatchStream.Check(bytes.Length<=Duel.BlockLimit,"Clip knowledge exceeds the private state budget.");
            return new MatchKnowledge(bytes.ToArray());
        }

        internal static MatchKnowledge ReadWindow(byte[] record,MatchMark opening,RidgeScaleSnapshot scale,
            out RidgeMap? checkpointTerrain,RidgeMap? priorTerrain=null)
        {
            using var input=new BinaryReader(new MemoryStream(record,false));
            var game=Duel.RestoreState(opening,scale,priorTerrain);
            try { game.WindowFacts(new MatchStream(input),opening); }
            catch(EndOfStreamException e) { throw new InvalidDataException("Incomplete clip knowledge.",e); }
            MatchStream.Check(input.BaseStream.Position==record.Length,"Unexpected clip knowledge.");
            var knowledge=new MatchKnowledge(record);
            knowledge.Remember(0,game);
            checkpointTerrain=game.CheckpointTerrain;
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
                    EventCursor(io,viewer.Through)==shotSerial[seat],"Wrong clip perspective or event cursor.");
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
                    int since=io.Number(row.Since);
                    long after=EventCursor(io,row.After);
                    if(!io.Reading) return;
                    MatchStream.Check(used!.Add(id) && stamp>0 && stamp<=serial && stamps!.Add(stamp) &&
                        (uint)since<=Tick && after<=viewer.Through,"Invalid clip contact continuity.");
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

            // A deployed layer owns its remembered lots. On raw terrain a
            // fixed site can persist outside current sight after a loss.
            var current=land.Buildings;
            int count=io.FixedRows(current.Length,RidgeCapacity.Save.MarkRows,RidgeCapacity.Save.MarkBytes);
            var places=io.Reading ? new RidgeExploration.Building[count] : null;
            var expected=io.Reading ? current.ToArray().ToDictionary(b=>b.Id) : null;
            var ids=io.Reading ? new HashSet<int>() : null;
            for(int i=0;i<count;i++)
            {
                var b=io.Reading ? default : current[i];
                int id=io.Number(b.Id),owner=io.Number(b.ObservedOwnerSeat);
                var kind=b.Kind;
                io.Field(ref kind);
                int x=io.Number(b.X),y=io.Number(b.Y),tick=io.Number(b.LastSeenTick);
                bool live=io.Flag(b.VisibleNow);
                if(!io.Reading) continue;
                MatchStream.Check(id>0 && ids!.Add(id) && IsParticipantSeat(owner) && owner!=seat &&
                    RidgeDesigns.Building(kind) && layout.Contains(x,y) && tick>=-1 && tick<=Tick &&
                    (!live || tick==-1),"Invalid remembered clip site.");
                if(expected!.TryGetValue(id,out var now))
                {
                    MatchStream.Check(now.ObservedOwnerSeat==owner && now.Kind==kind && now.X==x && now.Y==y && now.VisibleNow==live,
                        "Clip changed a reported site.");
                    expected.Remove(id);
                }
                else MatchStream.Check(!layout.FreePlacement && !live && tick>=0 && RidgeCapacity.Issued(id,nextId) &&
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
            long next=checked(length+count);
            Append(buffer,offset,count,next);
            length=next;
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
        public const int FileVersion = 7;
        public const int GameRevision = 1;
        private const int Magic = 0x314D4352;
        internal const int HashLength = 32;
        private const byte StagedFlag=1,WindowFlag=2;
        // Packed-body sizes under WriteBody. Marks also declare the length of
        // the canonical checkpoint. Both lengths are zero for a digest alone.
        internal const int InputBytes = 3 * sizeof(int) + 2;
        internal const int MarkBytes = 4 * sizeof(int) + HashLength;
        internal static int BodyBytes(int? seed) => 5 * sizeof(int) + 2 + (seed.HasValue ? sizeof(int) : 0);
        private const int Header = 8 * sizeof(int) + sizeof(long);
        internal const int ArchiveFrameBytes = 1024 * 1024;
        internal const int FileLimit = checked(MaximumBytes + ArchiveFrameBytes);

        // Check every declared length before allocating its destination.
        internal static void CheckBodySize(long size) =>
            MatchStream.Check(size > 0 && size <= MaximumBytes, "Invalid match content size.");

        internal static void CheckExpandedSize(long size) =>
            MatchStream.Check(size > 0 && size <= ExpandedLimit, "Invalid expanded match size.");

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
                DirectiveCodec.Write(writer, i.Order);
                writer.Write(i.Accepted);
                Block(writer, i.Data);
            }
            writer.Write(Marks.Length);
            foreach (var mark in Marks)
            {
                writer.Write(mark.Tick);
                writer.Write(mark.Applied);
                writer.Write(mark.Hash);
                writer.Write(mark.StateBytes);
                Block(writer, mark.Block);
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

            internal void SetLengths(int bytes,long expanded)
            {
                CheckBodySize(bytes);
                CheckExpandedSize(expanded);
                BinaryPrimitives.WriteInt64LittleEndian(pages[0].AsSpan(Header-sizeof(int)-sizeof(long)),expanded);
                BinaryPrimitives.WriteInt32LittleEndian(pages[0].AsSpan(Header-sizeof(int)),bytes);
            }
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
            internal byte[] TrailerDigest()
            {
                if(closed) throw new ObjectDisposedException(nameof(ArchiveBuffer));
                long first=Length-HashLength;
                MatchStream.Check(first>=0,"Missing match archive digest.");
                var digest=new byte[HashLength];
                for(int i=0;i<digest.Length;i++)
                {
                    int position=checked((int)(first+i));
                    digest[i]=pages[position/PageSize][position%PageSize];
                }
                return digest;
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
            writer.Write(Duel.SimulationVersion);
            writer.Write(StateVersion);
            writer.Write(RidgeConfig.Version);
            writer.Write(RidgeMap.Version);
            writer.Write(Duel.Rate);
            writer.Write(0L); // Canonical byte count, including expanded checkpoints.
            writer.Write(0);  // Packed body before the outer DEFLATE stream.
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
            long expanded=length;
            foreach(var mark in Marks) expanded=checked(expanded+mark.Savings);
            output.SetLengths(length,expanded);
            writer.Write(output.Digest());
        }

        public static RecordedMatch Decode(byte[] file) => Decode(file, RidgeScale.Default);

        public static RecordedMatch Decode(byte[] file, RidgeScaleSnapshot scale, RidgeConfig? expectedRules = null)
        {
            using var source=new MemoryStream(file,false);
            return Decode(source,scale,expectedRules);
        }

        internal static RecordedMatch Decode(Stream source,RidgeScaleSnapshot scale,RidgeConfig? expectedRules=null)
        {
            var recording = Read(source, scale, out _, expectedRules);
            MatchStream.Check(!recording.Staged, "Development fixtures cannot be loaded as player matches.");
            return recording;
        }

        internal static RecordedMatch Read(byte[] file) => Read(file, RidgeScale.Default);

        internal static RecordedMatch Read(byte[] file, RidgeScaleSnapshot scale, RidgeConfig? expectedRules = null) =>
            Read(file, scale, out _, expectedRules);

        // The immediate caller can seed a separate cursor with the terrain
        // just validated during decoding. The archive retains no live world.
        internal static RecordedMatch Read(byte[] file, RidgeScaleSnapshot scale, out RidgeMap? checkpointTerrain,
            RidgeConfig? expectedRules = null,RidgeMap? openingTerrain=null)
        {
            using var source=new MemoryStream(file,false);
            return Read(source,scale,out checkpointTerrain,expectedRules,openingTerrain);
        }

        // A library slot contains a summary followed by the same envelope
        // used for stand-alone matches. Borrow the caller's handle, exposing
        // only the hashed region to DEFLATE. No whole-file copy.
        private sealed class ArchiveSection : Stream
        {
            private readonly Stream source;
            private readonly long start;
            private readonly byte[]? expectedDigest;
            public override long Length { get; }
            internal ArchiveSection(Stream source,long length,byte[]? expectedDigest)
            {
                this.source=source;
                start=source.Position;
                this.expectedDigest=expectedDigest;
                CheckFileSize(length);
                MatchStream.Check(length<=source.Length-start,"Truncated match file.");
                Length=length-HashLength;
            }
            public override long Position
            {
                get=>source.Position-start;
                set
                {
                    if(value<0 || value>Length) throw new ArgumentOutOfRangeException(nameof(value));
                    source.Position=checked(start+value);
                }
            }
            public override int Read(byte[] buffer,int offset,int count) =>
                source.Read(buffer,offset,Math.Min(count,checked((int)(Length-Position))));
            public override int Read(Span<byte> buffer) =>
                source.Read(buffer.Slice(0,Math.Min(buffer.Length,checked((int)(Length-Position)))));
            public override int ReadByte() => Position==Length ? -1 : source.ReadByte();
            internal void Verify()
            {
                long resume=Position;
                Position=0;
                byte[] digest=MatchRecording.Fingerprint(this);
                using var trailer=new BinaryReader(source,System.Text.Encoding.UTF8,true);
                MatchStream.Check(Position==Length && digest.AsSpan().SequenceEqual(trailer.ReadBytes(HashLength)) &&
                    source.Position==checked(start+Length+HashLength) &&
                    (expectedDigest==null || digest.AsSpan().SequenceEqual(expectedDigest)),"Damaged match file.");
                Position=resume;
            }
            public override bool CanRead=>true;
            public override bool CanSeek=>false;
            public override bool CanWrite=>false;
            public override void Flush() { }
            public override long Seek(long offset,SeekOrigin origin)=>throw new NotSupportedException();
            public override void SetLength(long value)=>throw new NotSupportedException();
            public override void Write(byte[] buffer,int offset,int count)=>throw new NotSupportedException();
        }

        private static RecordedMatch Read(Stream source,RidgeScaleSnapshot scale,out RidgeMap? checkpointTerrain,
            RidgeConfig? expectedRules,RidgeMap? openingTerrain=null) =>
            ReadSegment(source,source.Length-source.Position,scale,expectedRules,null,out checkpointTerrain,openingTerrain);

        internal static RecordedMatch ReadSegment(Stream source,long length,RidgeScaleSnapshot scale,
            RidgeConfig? expectedRules,byte[]? digest,out RidgeMap? checkpointTerrain,RidgeMap? openingTerrain=null)
        {
            if (scale == null) throw new ArgumentNullException(nameof(scale));
            using var section=new ArchiveSection(source,length,digest);
            using var reader=new BinaryReader(section);
            MatchStream.Check(reader.ReadInt32() == Magic, "Unknown match format.");
            using var input = OpenBody(section,reader,out long expanded);
            var io = new MatchStream(input);
            MatchStream.Check(io.Number() == GameRevision, "Incompatible game revision.");
            byte flags=io.Byte();
            MatchStream.Check((flags&~(StagedFlag|WindowFlag))==0,"Invalid match history flags.");
            return ReadHistory(input,(flags&StagedFlag)!=0,scale,expectedRules,(flags&WindowFlag)!=0,expanded,
                out checkpointTerrain,openingTerrain);
        }

        private static BinaryReader OpenBody(ArchiveSection section,BinaryReader reader,out long expanded)
        {
            MatchStream.Check(reader.ReadInt32() == FileVersion && reader.ReadInt32() == Duel.SimulationVersion &&
                reader.ReadInt32() == Duel.StateFormat && reader.ReadInt32() == RidgeConfig.Version &&
                reader.ReadInt32() == RidgeMap.Version && reader.ReadInt32() == Duel.Rate,
                "Incompatible match recording.");
            section.Verify();
            expanded=reader.ReadInt64();
            int length = reader.ReadInt32();
            CheckBodySize(length);
            CheckExpandedSize(expanded);
            var source=reader.BaseStream;
            if(length>2*Duel.BlockLimit) Probe(source,length);
            MatchStream.Check(expanded>=length,"Invalid expanded match size.");
            return new BinaryReader(new InflatedBody(source,length));
        }

        // A valid envelope digest is not a promise of a valid expansion.
        // Establish the exact length before trusting a large claim. The
        // ordinary reader streams rows, retaining just their indexed blocks.
        private static void Probe(Stream source,int length)
        {
            long start=source.Position;
            var page=ArrayPool<byte>.Shared.Rent(ArchiveBuffer.PageSize);
            try
            {
                using var body=new InflatedBody(source,length);
                while(body.Read(page,0,page.Length)!=0) { }
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(page,clearArray:true);
                source.Position=start;
            }
        }

        internal static byte[] ExpandCheckpoint(byte[] block,int length)
        {
            Duel.CheckStateSize(length);
            using var source=new MemoryStream(block,false);
            using var body=new InflatedBody(source,length);
            var state=new byte[length];
            int position=0;
            while(position<length) position+=body.Read(state,position,length-position);
            return state;
        }

        // MatchStream and the codec require a precise remaining length. Never
        // expose seeking or permit unread output beyond the declared boundary.
        internal sealed class InflatedBody : Stream
        {
            private readonly BufferedStream data;
            private int position;
            public override long Length { get; }
            public override long Position { get=>position; set=>throw new NotSupportedException(); }
            internal InflatedBody(Stream source,int length)
            {
                Length=length;
                data=new BufferedStream(new DeflateStream(source,CompressionMode.Decompress,true),
                    ArchiveBuffer.PageSize);
            }
            public override int Read(byte[] buffer,int offset,int count)
            {
                int requested=Math.Min(count,(int)Length-position);
                if(requested==0) return 0;
                return Consume(data.Read(buffer,offset,requested));
            }
            public override int Read(Span<byte> buffer)
            {
                int requested=Math.Min(buffer.Length,(int)Length-position);
                if(requested==0) return 0;
                return Consume(data.Read(buffer.Slice(0,requested)));
            }
            public override int ReadByte()
            {
                if(position==Length) return -1;
                int value=data.ReadByte();
                Consume(value<0 ? 0 : 1);
                return value;
            }
            private int Consume(int count)
            {
                MatchStream.Check(count>0,"Incomplete match file.");
                position=checked(position+count);
                if(position==Length) MatchStream.Check(data.ReadByte()==-1,"Extra data after match.");
                return count;
            }
            protected override void Dispose(bool disposing)
            {
                if(disposing) data.Dispose();
                base.Dispose(disposing);
            }
            public override bool CanRead=>true;
            public override bool CanSeek=>false;
            public override bool CanWrite=>false;
            public override void Flush() { }
            public override long Seek(long offset,SeekOrigin origin)=>throw new NotSupportedException();
            public override void SetLength(long value)=>throw new NotSupportedException();
            public override void Write(byte[] buffer,int offset,int count)=>throw new NotSupportedException();
        }

        private static RecordedMatch ReadHistory(BinaryReader input, bool staged,
            RidgeScaleSnapshot scale, RidgeConfig? expectedRules,bool window,long expanded,
            out RidgeMap? checkpointTerrain,RidgeMap? openingTerrain)
        {
            int length = (int)input.BaseStream.Length;
            var io = new MatchStream(input);
            int snapshot = io.Number(), frequency = io.Number();
            MatchStream.Check(snapshot > 0 && frequency > 0, "Invalid recording intervals.");
            int? seed = io.Flag() ? io.Number() : null;
            int count = io.Count(0, Math.Min(MaximumEntries, length / (InputBytes + DirectiveCodec.Size)));
            var journal=new MatchInputJournal();
            int prior = 0;
            for (int i = 0; i < count; ++i)
            {
                int tick = io.Number();
                var kind = (InputOrigin)io.Byte();
                int seat = io.Number();
                var action = DirectiveCodec.Read(input);
                bool ok = io.Flag();
                var payload = Block(input, kind == InputOrigin.Fixture ? Duel.StateLimit : Duel.BlockLimit);
                MatchStream.Check(tick >= prior, "Unordered input history.");
                journal.Add(new MatchInput(tick, seat, action, kind, ok, payload));
                prior = tick;
            }
            var events=journal.Prefix;
            int remaining=checked(length-(int)input.BaseStream.Position-sizeof(int));
            count = io.Count(0, Math.Min(MaximumEntries - count, remaining / MarkBytes));
            MatchStream.Check(count > 0, "No opening checkpoint.");
            var marks = new MatchMark[count];
            Duel.CheckpointIdentity opening=default;
            long canonical=length;
            int lastTick = 0, lastPosition = 0;
            for (int i = 0; i < marks.Length; ++i)
            {
                int tick = io.Number(), applied = io.Number();
                MatchStream.Check(tick >= lastTick && applied >= lastPosition && applied <= events.Length &&
                    (applied == 0 || events[applied - 1].Tick <= tick) &&
                    (applied == events.Length || events[applied].Tick >= tick), "Invalid checkpoint index.");
                var hash = Exact(input, HashLength);
                int stateBytes=io.Number();
                var block = Block(input, Duel.StateLimit);
                var mark=new MatchMark(tick,applied,hash,block,stateBytes);
                canonical=checked(canonical+mark.Savings);
                MatchStream.Check(canonical<=expanded,"Invalid expanded match size.");
                MatchStream.Check(i > 0 || mark.HasState && applied == 0, "Incomplete opening checkpoint.");
                if(mark.HasState)
                    MatchStream.Check(mark.Digest().SequenceEqual(hash) &&
                        mark.Inspect(scale,i==0 ? expectedRules : null,ref opening,
                            i==0 ? openingTerrain : null)==Duel.StateFormat,
                        "Damaged or incompatible checkpoint.");
                marks[i]=mark;
                lastTick = tick;
                lastPosition = applied;
            }
            MatchStream.Check(canonical==expanded,"Invalid expanded match size.");
            var priorTerrain=opening.Deployment?.Map??opening.PairedTerrain;
            checkpointTerrain=priorTerrain;
            var knowledge=window ? MatchKnowledge.ReadWindow(Exact(input,
                checked((int)(input.BaseStream.Length-input.BaseStream.Position))),marks[0],scale,
                out checkpointTerrain,priorTerrain) : null;
            MatchStream.Check(lastPosition == events.Length &&
                input.BaseStream.Position == input.BaseStream.Length, "Incomplete match history.");
            // Inputs precede the opening mark on disk. Validate against that
            // exact roster, including records a later checkpoint could skip.
            int seats = opening.Roster!.Count;
            for (int i = 0; i < events.Length; ++i)
            {
                events[i].Validate(i, seats);
                if (events[i].Origin == InputOrigin.Controller && events[i].Data != null)
                    new MarchPlan(events[i].Data!).Check(events.Slice(i));
                if (events[i].Origin == InputOrigin.Fixture)
                    MatchStream.Check(Duel.InspectCheckpoint(events[i].Data!,scale,null,ref opening)==Duel.StateFormat,
                        "Fixture format changed during replay.");
            }
            // The parser already inspected this exact opening at its scale
            // and required the current state format. Retain only its metadata.
            return new RecordedMatch(events, marks, snapshot, frequency, seed, staged, scale,knowledge,
                (Duel.StateFormat,opening.Speed));
        }
    }
}
