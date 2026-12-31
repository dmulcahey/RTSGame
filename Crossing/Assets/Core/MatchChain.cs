#nullable enable
using System;
using System.Buffers;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace Crossing
{
    // Each frame contains an ordinary bounded recording, including its
    // opening checkpoint and legal seat knowledge. Absolute operation
    // ordinals belong to the chain. Segment-local readers stay bounded.
    internal sealed class MatchChainWriter : IDisposable
    {
        private Stream? stream;
        private BinaryWriter? output;
        private readonly Func<Stream>? create;
        private readonly Func<long?>? available;
        private readonly string? path;
        private readonly MatchLibrary? owner;
        private readonly List<(MatchChain.Frame Frame,long Offset)> frames=new();
        private (MatchChain.Frame Frame,long Offset)[] published=Array.Empty<(MatchChain.Frame,long)>();
        private byte[] previous = new byte[RecordedMatch.HashLength];
        private long applied, bytes;
        private int startTick,tick;
        private bool started, completed, writing, disposed, attached;

        internal MatchChainWriter(Stream stream)
        {
            this.stream=stream??throw new ArgumentNullException(nameof(stream));
        }

        internal MatchChainWriter(string path,Func<Stream> create,Func<long?> available,MatchLibrary? owner=null)
        {
            this.path=path;
            this.create=create;
            this.available=available;
            this.owner=owner;
        }

        internal string? Path => path;
        internal string? CreatedPath => stream!=null ? path : null;
        internal bool OwnedBy(MatchLibrary library) => ReferenceEquals(owner,library);
        internal long Applied => applied;
        internal int StartTick => startTick;
        internal bool HasSegments => started;
        internal void Attach(int at,bool freshOpening)
        {
            MatchStream.Check(!attached && !disposed && !writing && !completed &&
                (!started || freshOpening && at==tick),"The match spool cannot accept this recording.");
            attached=true;
        }
        internal MatchChain.Durable Durable =>
            completed && path!=null ? new MatchChain.Durable(path,bytes,previous) : default;
        internal MatchChain.Prefix Prefix
        {
            get
            {
                if(writing || completed)
                    throw new InvalidOperationException("Only an active match chain can authorize a new save prefix.");
                return RecoveryPrefix();
            }
        }

        // These fields advance only after the entire frame was flushed.
        // A partial later write cannot change the prefix exported for repair.
        internal MatchChain.Prefix RecoveryPrefix()
        {
            if(!started) return default;
            if(path==null) throw new InvalidOperationException("A saved prefix needs an owned match file.");
            return new MatchChain.Prefix(path,bytes,startTick,tick,applied,previous,published);
        }

        internal void Append(RecordedMatch segment)
        {
            MatchStream.Check(!completed && !writing && !disposed,"The match chain is closed or has an incomplete frame.");
            MatchStream.Check(!started || segment.StartTick==tick &&
                (segment.EndTick>tick || segment.InputCount>0),"A match segment must continue the exact last cut.");
            using var archive=segment.Compress();
            long next=checked(applied+segment.InputCount);
            var frame=new MatchChain.Frame(archive.Length,segment.StartTick,segment.EndTick,applied,next,
                previous,archive.TrailerDigest());
            Write(frame,archive);
            frames.Add((frame,bytes-archive.Length));
            published=frames.ToArray();
            if(!started) startTick=segment.StartTick;
            tick=segment.EndTick;
            applied=next;
            started=true;
        }

        internal void Complete()
        {
            MatchStream.Check(started && !completed && !writing && !disposed,"Cannot complete this match chain.");
            Write(new MatchChain.Frame(0,tick,tick,applied,applied,previous,
                new byte[RecordedMatch.HashLength]),null);
            completed=true;
        }

        private void Write(MatchChain.Frame frame,RecordedMatch.ArchiveBuffer? archive)
        {
            // An interrupted write cannot be retried over an unsealed tail.
            // Completed earlier frames remain recoverable from the same file.
            writing=true;
            long frameLength=checked(MatchChain.FrameHeader+frame.Length+RecordedMatch.HashLength);
            if(available?.Invoke()<frameLength+(output==null ? MatchChain.Header : 0))
                throw new MatchLibrary.InsufficientSpace();
            if(output==null)
            {
                Initialize();
                output!.Write(MatchChain.Magic);
                output.Write(MatchChain.Version);
                bytes=MatchChain.Header;
            }
            var header=frame.Encode();
            byte[] seal=MatchRecording.Fingerprint(header);
            output.Write(header);
            output.Write(seal);
            archive?.Drain(output);
            Flush();
            bytes=checked(bytes+frameLength);
            previous=seal;
            writing=false;
        }

        private void Initialize()
        {
            stream??=create!();
            if(!stream.CanWrite || stream.CanSeek && stream.Position!=stream.Length)
                throw new ArgumentException("A match chain requires an append-only destination.",nameof(stream));
            output=new BinaryWriter(stream,Encoding.UTF8,true);
        }

        private void Flush()
        {
            output!.Flush();
            MatchLibrary.SyncRecording(stream!);
        }

        internal void Import(MatchChainPlayback prior)
        {
            MatchStream.Check(!attached && !disposed && output==null && !writing && prior.IsSealedFile,
                "Only complete matches can continue in a new chain.");
            writing=true;
            if(available?.Invoke()<prior.PrefixBytes) throw new MatchLibrary.InsufficientSpace();
            Initialize();
            prior.CopyPrefix(output!);
            Flush();
            bytes=prior.PrefixBytes;
            previous=prior.LastSegmentSeal;
            applied=prior.EndApplied;
            startTick=prior.StartTick;
            tick=prior.EndTick;
            started=true;
            prior.CopyIndex(frames);
            published=frames.ToArray();
            writing=false;
        }

        public void Dispose()
        {
            if(disposed) return;
            disposed=true;
            try { output?.Dispose(); }
            catch(IOException) when(writing) { }
            finally
            {
                try { if(create!=null) stream?.Dispose(); }
                catch(IOException) when(writing) { }
            }
        }
    }

    internal static class MatchChain
    {
        internal const int Magic=0x314E4843; // CHN1
        internal const int Version=1;
        internal const int Header=2*sizeof(int);
        internal const int FrameHeader=3*sizeof(long)+2*sizeof(int)+2*RecordedMatch.HashLength;

        internal readonly struct Prefix
        {
            internal readonly string? Path;
            internal readonly long Bytes, Applied;
            internal readonly int Start, Tick;
            internal readonly byte[]? Seal;
            internal readonly (Frame Frame,long Offset)[] Frames;

            internal Prefix(string path,long bytes,int start,int tick,long applied,byte[] seal,(Frame,long)[] frames)
            { Path=path; Bytes=bytes; Start=start; Tick=tick; Applied=applied; Seal=seal; Frames=frames; }
        }

        internal readonly struct Durable
        {
            internal readonly string? Path;
            internal readonly long Bytes;
            internal readonly byte[]? Seal;

            internal Durable(string path,long bytes,byte[] seal)
            { Path=path; Bytes=bytes; Seal=seal; }
        }

        internal static void Copy(Stream source,BinaryWriter destination,long size) =>
            Transfer(source,destination,size,null);

        internal static byte[] Digest(Stream source,long size)
        {
            using var digest=SHA256.Create();
            Transfer(source,null,size,digest);
            return digest.Hash!;
        }

        internal static void CopyChecked(Stream source,BinaryWriter destination,long size,byte[] expected)
        {
            using var digest=SHA256.Create();
            Transfer(source,destination,size,digest);
            MatchStream.Check(digest.Hash!.AsSpan().SequenceEqual(expected),"The verified match spool changed during publication.");
        }

        private static void Transfer(Stream source,BinaryWriter? destination,long size,SHA256? digest)
        {
            byte[] page=ArrayPool<byte>.Shared.Rent(RecordedMatch.ArchiveBuffer.PageSize);
            try
            {
                while(size>0)
                {
                    int read=source.Read(page,0,(int)Math.Min(page.Length,size));
                    if(read==0) throw new EndOfStreamException("Truncated match chain.");
                    digest?.TransformBlock(page,0,read,page,0);
                    destination?.Write(page,0,read);
                    size-=read;
                }
                digest?.TransformFinalBlock(Array.Empty<byte>(),0,0);
            }
            finally { ArrayPool<byte>.Shared.Return(page,clearArray:true); }
        }

        internal static FileStream OpenPrefix(string path)
        {
            MatchLibrary.CheckRecordingPath(path);
            return new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite,1);
        }

        internal readonly struct Frame
        {
            internal readonly long Length, First, Through;
            internal readonly int Start, End;
            internal readonly byte[] Previous, Payload;

            internal Frame(long length,int start,int end,long first,long through,byte[] previous,byte[] payload)
            {
                Length=length;
                Start=start;
                End=end;
                First=first;
                Through=through;
                Previous=previous;
                Payload=payload;
            }

            internal byte[] Encode()
            {
                using var bytes=new MemoryStream(FrameHeader);
                using var writer=new BinaryWriter(bytes);
                writer.Write(Length);
                writer.Write(Start);
                writer.Write(End);
                writer.Write(First);
                writer.Write(Through);
                writer.Write(Previous);
                writer.Write(Payload);
                return bytes.ToArray();
            }

            internal static Frame Read(byte[] bytes)
            {
                using var reader=new BinaryReader(new MemoryStream(bytes,false));
                return new Frame(reader.ReadInt64(),reader.ReadInt32(),reader.ReadInt32(),
                    reader.ReadInt64(),reader.ReadInt64(),reader.ReadBytes(RecordedMatch.HashLength),
                    reader.ReadBytes(RecordedMatch.HashLength));
            }
        }

        internal readonly struct Result
        {
            internal readonly bool Complete;
            internal readonly int EndTick, Tick;
            internal readonly long Segments, EndApplied, Applied;
            internal readonly long PrefixBytes;
            internal readonly byte[] LastSegmentSeal, Seal;
            internal readonly MatchCursor Cursor;
            internal readonly RecordedMatch LastSegment;

            internal Result(bool complete,long segments,int tick,long applied,MatchCursor cursor,long selectedApplied,
                long prefixBytes,byte[] lastSegmentSeal,byte[] seal,RecordedMatch lastSegment)
            {
                Complete=complete;
                Segments=segments;
                EndTick=tick;
                EndApplied=applied;
                Tick=cursor.Tick;
                Applied=selectedApplied;
                Cursor=cursor;
                PrefixBytes=prefixBytes;
                LastSegmentSeal=lastSegmentSeal;
                Seal=seal;
                LastSegment=lastSegment;
            }
        }

        internal static void CheckTail(Prefix cut,Result proof,RecordedMatch? tail)
        {
            MatchStream.Check(!proof.Complete && proof.PrefixBytes==cut.Bytes && proof.EndApplied==cut.Applied &&
                proof.EndTick==cut.Tick && proof.LastSegmentSeal.AsSpan().SequenceEqual(cut.Seal),
                "The owned match prefix changed.");
            if(tail==null) return;
            var opening=tail.Marks[0];
            MatchStream.Check(tail.StartTick==cut.Tick &&
                SameRecording(proof.LastSegment,tail) &&
                opening.Hash.AsSpan().SequenceEqual(MatchRecording.Fingerprint(proof.Cursor.VerifiedGame)) &&
                tail.Timeline.Knowledge.MatchesWindow(proof.Cursor.VerifiedGame,opening),
                "The frozen tail changes the verified match prefix.");
        }

        private static bool SameRecording(RecordedMatch previous,RecordedMatch next) =>
            previous.Seed==next.Seed && previous.SnapshotEvery==next.SnapshotEvery &&
            previous.FingerprintEvery==next.FingerprintEvery;

        // Validate the exact chronological prefix in bounded space. A caller
        // must explicitly request recovery of an incomplete chain. A bad
        // complete frame is corruption, even during recovery.
        internal static Result Open(Stream stream,RidgeScaleSnapshot scale,int? tick=null,long applied=-1,
            bool recover=false,bool staged=false,RidgeConfig? expectedRules=null,
            Action<Frame,long>? verifiedFrame=null,long? prefixBytes=null,CancellationToken token=default,
            RidgeMap? openingTerrain=null)
        {
            token.ThrowIfCancellationRequested();
            if(!stream.CanRead || !stream.CanSeek) throw new ArgumentException("A match chain requires seekable input.",nameof(stream));
            if(tick<0 || applied < -1 || tick==null && applied!=-1) throw new ArgumentOutOfRangeException(nameof(applied));
            using var input=new BinaryReader(stream,Encoding.UTF8,true);
            long prefixStart=stream.Position, prefixEnd=prefixStart;
            long limit=prefixBytes is long bytes ? checked(prefixStart+bytes) : stream.Length;
            MatchStream.Check(limit<=stream.Length,"The sealed match prefix is missing.");
            MatchStream.Check(limit-stream.Position>=Header && input.ReadInt32()==Magic && input.ReadInt32()==Version,
                "Unknown match chain format.");
            long count=0, through=0, selectedApplied=-1;
            int end=0;
            byte[] previous=new byte[RecordedMatch.HashLength];
            byte[]? finalSeal=null;
            byte[]? state=null;
            MatchCursor? last=null, selected=null;
            RecordedMatch? lastSegment=null;
            bool complete=false;
            while(limit-stream.Position>=FrameHeader+RecordedMatch.HashLength)
            {
                token.ThrowIfCancellationRequested();
                byte[] header=input.ReadBytes(FrameHeader);
                byte[] seal=MatchRecording.Fingerprint(header);
                MatchStream.Check(seal.AsSpan().SequenceEqual(input.ReadBytes(RecordedMatch.HashLength)),
                    "Damaged match chain frame.");
                var frame=Frame.Read(header);
                MatchStream.Check(frame.Start>=0 && frame.End>=frame.Start &&
                    (count==0 || frame.Start==end) && frame.First==through && frame.Through>=frame.First &&
                    frame.Previous.AsSpan().SequenceEqual(previous),"Discontinuous match segment.");
                if(frame.Length==0)
                {
                    MatchStream.Check(count>0 && frame.Start==frame.End && frame.Through==through &&
                        Array.TrueForAll(frame.Payload,b=>b==0),"Invalid match completion.");
                }
                else
                {
                    RecordedMatch.CheckFileSize(frame.Length);
                    MatchStream.Check(frame.Through-frame.First<=RecordedMatch.MaximumEntries &&
                        (count==0 || frame.End>end || frame.Through>through),"Invalid match segment range.");
                }
                if(limit-stream.Position<frame.Length) break;
                long start=stream.Position;
                long next=checked(start+frame.Length);
                if(frame.Length==0)
                {
                    MatchStream.Check(next==limit,"Unexpected data after match completion.");
                    complete=true;
                    finalSeal=seal;
                    break;
                }
                var priorTerrain=last?.VerifiedGame.CheckpointTerrain??openingTerrain;
                var segment=RecordedMatch.ReadSegment(stream,frame.Length,scale,count==0 ? expectedRules : null,
                    frame.Payload,out var terrain,priorTerrain);
                stream.Position=next;
                MatchStream.Check((staged || !segment.Staged) && segment.StartTick==frame.Start &&
                    segment.EndTick==frame.End && segment.InputCount==frame.Through-frame.First,
                    "The match segment does not match its chain frame.");
                var opening=segment.Marks[0];
                if(last!=null)
                    MatchStream.Check(SameRecording(lastSegment!,segment) &&
                        opening.Hash.AsSpan().SequenceEqual(state) &&
                        segment.Timeline.Knowledge.MatchesWindow(last.VerifiedGame,opening),
                        "The match segment changes the previous state or seat knowledge.");
                last=new MatchCursor(segment.Timeline,segment.Timeline.At(segment.StartTick,0),terrain);
                last.Advance(segment.EndTick,segment.InputCount,token);
                lastSegment=segment;
                state=segment.Marks[segment.Marks.Length-1].Hash;
                verifiedFrame?.Invoke(frame,start);
                end=frame.End;
                through=frame.Through;
                previous=seal;
                prefixEnd=next;
                count=checked(count+1);
                if(tick is int requested && requested>=frame.Start && requested<=frame.End)
                {
                    int before=segment.Position(requested,beforeOrders:true);
                    int after=segment.Position(requested);
                    long at=applied==-1 ? frame.First+after : applied;
                    if(at>=frame.First+before && at<=frame.First+after)
                    {
                        int local=checked((int)(at-frame.First));
                        if(requested==last.Tick && local==last.Applied) selected=last;
                        else
                        {
                            selected=new MatchCursor(segment.Timeline,segment.Timeline.At(segment.StartTick,0),terrain);
                            selected.Advance(requested,local,token);
                        }
                        selectedApplied=at;
                    }
                }
            }
            MatchStream.Check(last!=null && (complete || recover),"The match chain is incomplete.");
            if(tick==null) { selected=last; selectedApplied=through; }
            if(selected==null) throw new ArgumentOutOfRangeException(nameof(applied),"The requested cut is outside the recovered match.");
            return new Result(complete,count,end,through,selected,selectedApplied,
                prefixEnd-prefixStart,previous,finalSeal??previous,lastSegment!);
        }
    }

    internal sealed class FrozenMatchChain
    {
        private readonly MatchChain.Prefix prefix;
        private readonly MatchChain.Durable durable;
        private readonly RecordedMatch? sealedTail;
        private readonly MatchChainWriter? owner;
        private readonly RidgeMap? openingTerrain;
        internal readonly MatchTimeline Tail;
        internal int StartTick => prefix.Path==null ? Tail.StartTick : prefix.Start;
        internal int EndTick => Tail.End.Tick;
        internal long EndApplied => checked(prefix.Applied+Tail.End.Applied);

        internal FrozenMatchChain(MatchChain.Prefix prefix,MatchTimeline tail,MatchChainWriter? owner=null,
            RidgeMap? openingTerrain=null)
        { this.prefix=prefix; Tail=tail; this.owner=owner; this.openingTerrain=openingTerrain; }

        private FrozenMatchChain(FrozenMatchChain capture,MatchChain.Durable durable,RecordedMatch tail)
        {
            prefix=capture.prefix;
            Tail=capture.Tail;
            this.durable=durable;
            sealedTail=tail;
            owner=capture.owner;
            openingTerrain=capture.openingTerrain;
        }

        internal RecordedMatch ExportTail() => sealedTail??Tail.Export(openingTerrain);

        // The owner may finish a terminal immutable capture after it has
        // retired the recorder. A failed write leaves this prior cut usable.
        internal FrozenMatchChain SealForDelivery(MatchChainWriter sink)
        {
            if(!ReferenceEquals(owner,sink) || sink.Path==null)
                throw new InvalidOperationException("This recording does not own that spool.");
            if(sealedTail!=null) return this;
            var current=sink.Prefix;
            MatchStream.Check(current.Path==prefix.Path && current.Bytes==prefix.Bytes &&
                current.Tick==prefix.Tick && current.Applied==prefix.Applied &&
                current.Seal.AsSpan().SequenceEqual(prefix.Seal),"The recording spool has advanced.");
            var tail=ExportTail();
            if(!sink.HasSegments || tail.InputCount!=0 || tail.EndTick!=tail.StartTick)
                sink.Append(tail);
            sink.Complete();
            return new FrozenMatchChain(this,sink.Durable,tail);
        }

        internal MatchChainPlayback OpenPlayback(int? tick=null,long applied=-1,CancellationToken token=default)
        {
            token.ThrowIfCancellationRequested();
            if(prefix.Path==null)
            {
                var playback=new MatchChainPlayback(ExportTail(),openingTerrain);
                try
                {
                    if(tick is int requested) playback.Seek(requested,applied,token);
                    return playback;
                }
                catch { playback.Dispose(); throw; }
            }
            var file=MatchChain.OpenPrefix(prefix.Path);
            try { return new MatchChainPlayback(file,prefix,Tail,tick,applied,token,openingTerrain); }
            catch { file.Dispose(); throw; }
        }

        internal PreparedMatchChain Prepare(bool complete=true)
        {
            var tail=ExportTail();
            string? path=complete ? durable.Path??prefix.Path : prefix.Path;
            if(path==null) return new PreparedMatchChain(prefix,tail,complete);
            var file=MatchChain.OpenPrefix(path);
            try
            {
                if(complete && durable.Path!=null)
                {
                    byte[] digest=MatchChain.Digest(file,durable.Bytes);
                    file.Position=0;
                    var verified=MatchChain.Open(file,tail.Scale,staged:tail.Staged,openingTerrain:openingTerrain);
                    MatchStream.Check(file.Length==durable.Bytes && verified.Complete && verified.EndTick==EndTick &&
                        verified.EndApplied==EndApplied && verified.Seal.AsSpan().SequenceEqual(durable.Seal) &&
                        MatchRecording.Fingerprint(verified.Cursor.VerifiedGame).AsSpan().SequenceEqual(tail.Marks[^1].Hash),
                        "The completed match spool changed before publication.");
                    return new PreparedMatchChain(durable,tail,file,digest);
                }
                byte[] prefixDigest=MatchChain.Digest(file,prefix.Bytes);
                file.Position=0;
                var proof=MatchChain.Open(file,tail.Scale,recover:true,staged:tail.Staged,prefixBytes:prefix.Bytes,
                    openingTerrain:openingTerrain);
                MatchChain.CheckTail(prefix,proof,tail);
                return new PreparedMatchChain(prefix,tail,complete,file,prefixDigest);
            }
            catch { file.Dispose(); throw; }
        }
    }

    // The terminal digest binds the framed prefix and tail, so the summary
    // can describe the whole chain without buffering or re-hashing it.
    internal sealed class PreparedMatchChain : IDisposable
    {
        private readonly FileStream? retained;
        private readonly byte[]? retainedDigest;
        private readonly long retainedBytes;
        private readonly bool stored;
        private readonly RecordedMatch.ArchiveBuffer? archive;
        private readonly byte[]? tail,tailSeal;
        private readonly byte[] terminal;
        internal readonly byte[] Seal;
        internal readonly long Length;
        internal readonly RecordedMatch Tail;

        internal PreparedMatchChain(MatchChain.Prefix prefix,RecordedMatch match,bool complete=true,
            FileStream? retained=null,byte[]? retainedDigest=null)
        {
            this.retained=retained;
            this.retainedDigest=retainedDigest;
            retainedBytes=prefix.Bytes;
            Tail=match;
            byte[] previous=prefix.Seal??new byte[RecordedMatch.HashLength];
            long end=checked(prefix.Applied+match.InputCount);
            long length=prefix.Path==null ? MatchChain.Header : prefix.Bytes;
            MatchStream.Check(prefix.Path==null || prefix.Tick==match.StartTick,
                "A frozen tail does not continue its sealed match prefix.");
            if(prefix.Path==null || match.InputCount!=0 || match.EndTick!=match.StartTick)
            {
                archive=match.Compress();
                try
                {
                    tail=new MatchChain.Frame(archive.Length,match.StartTick,match.EndTick,
                        prefix.Applied,end,previous,archive.TrailerDigest()).Encode();
                    tailSeal=previous=MatchRecording.Fingerprint(tail);
                    length=checked(length+tail.Length+archive.Length+tailSeal.Length);
                }
                catch { archive.Dispose(); throw; }
            }
            terminal=complete ? new MatchChain.Frame(0,match.EndTick,match.EndTick,end,end,previous,
                new byte[RecordedMatch.HashLength]).Encode() : Array.Empty<byte>();
            Seal=complete ? MatchRecording.Fingerprint(terminal) : previous;
            Length=complete ? checked(length+terminal.Length+Seal.Length) : length;
        }

        internal PreparedMatchChain(MatchChain.Durable durable,RecordedMatch match,FileStream retained,byte[] digest)
        {
            this.retained=retained;
            retainedDigest=digest;
            retainedBytes=durable.Bytes;
            stored=true;
            Tail=match;
            terminal=Array.Empty<byte>();
            Seal=durable.Seal!;
            Length=durable.Bytes;
        }

        internal void Write(BinaryWriter writer)
        {
            if(retained!=null)
            {
                retained.Position=0;
                MatchChain.CopyChecked(retained,writer,retainedBytes,retainedDigest!);
                if(stored) return;
            }
            else
            {
                writer.Write(MatchChain.Magic);
                writer.Write(MatchChain.Version);
            }
            if(archive!=null)
            {
                writer.Write(tail!);
                writer.Write(tailSeal!);
                archive.Drain(writer);
            }
            if(terminal.Length!=0)
            {
                writer.Write(terminal);
                writer.Write(Seal);
            }
        }

        public void Dispose()
        {
            try { archive?.Dispose(); }
            finally { retained?.Dispose(); }
        }
    }

    // One resident segment with a small verified file index. Continuous play
    // executes the remainder of the current segment before entering the next.
    // A seek may use the independently validated checkpoint at its segment.
    internal sealed class MatchChainPlayback : IDisposable
    {
        private readonly Stream input;
        private readonly RidgeScaleSnapshot scale;
        private readonly RidgeMap? terrain;
        private readonly long start;
        private readonly List<(MatchChain.Frame Frame,long Offset)> segments=new();
        private readonly MatchTimeline? frozenTail;
        private MatchCursor cursor=null!;
        private RecordedMatch segment=null!;
        private int current=-1;

        internal MatchChainPlayback(Stream input,RidgeScaleSnapshot scale,bool recover=false,bool staged=false,
            bool atEnd=false,RidgeMap? openingTerrain=null)
        {
            this.input=input;
            this.scale=scale;
            start=input.Position;
            var proof=MatchChain.Open(input,scale,recover:recover,staged:staged,
                verifiedFrame:(frame,offset)=>segments.Add((frame,offset)),openingTerrain:openingTerrain);
            terrain=proof.Cursor.VerifiedGame.CheckpointTerrain.DepositGround();
            Complete=IsSealedFile=proof.Complete;
            PrefixBytes=proof.PrefixBytes;
            Seal=proof.Seal;
            LastSegmentSeal=proof.LastSegmentSeal;
            if(atEnd)
            {
                current=segments.Count-1;
                segment=proof.LastSegment;
                cursor=proof.Cursor;
            }
            else Seek(StartTick,0);
        }

        internal MatchChainPlayback(Stream input,MatchChain.Prefix cut,MatchTimeline tail,int? tick,long applied,
            CancellationToken token,RidgeMap? openingTerrain=null)
        {
            this.input=input;
            scale=tail.Scale;
            terrain=openingTerrain;
            MatchStream.Check(cut.Frames.Length>0 && cut.Bytes<=input.Length && cut.Tick==tail.StartTick,
                "The sealed recording prefix is missing.");
            segments.AddRange(cut.Frames);
            Complete=true;
            PrefixBytes=cut.Bytes;
            Seal=LastSegmentSeal=cut.Seal!;
            if(tail.End.Tick!=tail.StartTick || tail.End.Applied!=0)
            {
                frozenTail=tail;
                segments.Add((new MatchChain.Frame(0,tail.StartTick,tail.End.Tick,cut.Applied,
                    checked(cut.Applied+tail.End.Applied),LastSegmentSeal,Array.Empty<byte>()),-1));
            }
            Seek(tick??StartTick,applied,token);
        }

        internal MatchChainPlayback(RecordedMatch source,RidgeMap? openingTerrain=null)
        {
            input=Stream.Null;
            scale=source.Scale;
            terrain=openingTerrain;
            Complete=true;
            Seal=LastSegmentSeal=Array.Empty<byte>();
            segments.Add((new MatchChain.Frame(0,source.StartTick,source.EndTick,0,source.InputCount,
                Array.Empty<byte>(),Array.Empty<byte>()),-1));
            segment=source;
            cursor=new MatchCursor(source.Timeline,source.Timeline.At(StartTick),terrain);
            current=0;
        }

        internal bool Complete { get; }
        internal bool IsSealedFile { get; }
        internal long PrefixBytes { get; }
        internal byte[] Seal { get; }
        internal byte[] LastSegmentSeal { get; }
        internal int SegmentCount => segments.Count;
        internal RecordedMatch CurrentSegment => segment;
        internal MatchCursor SegmentCursor => cursor;
        internal Duel.ActorLease? Columns { get=>cursor.Columns; set=>cursor.Columns=value; }
        internal int StartTick => segments[0].Frame.Start;
        internal int EndTick => segments[segments.Count-1].Frame.End;
        internal long EndApplied => segments[segments.Count-1].Frame.Through;
        internal int Tick => cursor.Tick;
        internal long Applied => checked(segments[current].Frame.First+cursor.Applied);
        internal Duel Game => cursor.VerifiedGame;
        internal DuelView Observe(int pov) => cursor.Observe(pov);

        internal void CopyPrefix(BinaryWriter destination)
        {
            input.Position=start;
            using var source=new BinaryReader(input,Encoding.UTF8,true);
            MatchStream.Check(source.ReadInt32()==MatchChain.Magic && source.ReadInt32()==MatchChain.Version,
                "The verified match chain changed before continuation.");
            destination.Write(MatchChain.Magic);
            destination.Write(MatchChain.Version);
            foreach(var (frame,offset) in segments)
            {
                var header=frame.Encode();
                var seal=MatchRecording.Fingerprint(header);
                MatchStream.Check(source.ReadBytes(header.Length).AsSpan().SequenceEqual(header) &&
                    source.ReadBytes(seal.Length).AsSpan().SequenceEqual(seal) && input.Position==offset,
                    "A verified match frame changed before continuation.");
                destination.Write(header);
                destination.Write(seal);
                MatchChain.CopyChecked(input,destination,frame.Length-RecordedMatch.HashLength,frame.Payload);
                MatchStream.Check(source.ReadBytes(RecordedMatch.HashLength).AsSpan().SequenceEqual(frame.Payload),
                    "A verified match trailer changed before continuation.");
                destination.Write(frame.Payload);
            }
            MatchStream.Check(input.Position-start==PrefixBytes,"Incorrect retained match prefix length.");
        }

        internal void CopyIndex(List<(MatchChain.Frame Frame,long Offset)> destination)
        {
            foreach(var (frame,offset) in segments)
                destination.Add((frame,checked(offset-start)));
        }

        private void Move(int index,RecordedMatch next,MatchCursor reader)
        {
            var columns=cursor?.Columns;
            columns?.Replace(reader.VerifiedGame);
            segment=next;
            cursor=reader;
            cursor.Columns=columns;
            current=index;
        }

        private RecordedMatch Read(MatchChain.Frame frame,long offset)
        {
            if(offset<0) return frozenTail?.Export(terrain)??segment;
            input.Position=offset;
            return RecordedMatch.ReadSegment(input,frame.Length,scale,null,frame.Payload,out _,terrain);
        }

        private int At(int tick,long applied)
        {
            if(tick<StartTick || tick>EndTick || applied < -1 || applied>EndApplied)
                throw new ArgumentOutOfRangeException(nameof(applied),"The requested cut is outside the match.");
            int first=0,last=segments.Count;
            while(first+1<last)
            {
                int mid=first+(last-first)/2;
                var frame=segments[mid].Frame;
                if(frame.Start<=tick && (applied==-1 || frame.First<=applied)) first=mid;
                else last=mid;
            }
            var selected=segments[first].Frame;
            if(tick>selected.End || applied!=-1 && (applied<selected.First || applied>selected.Through))
                throw new ArgumentOutOfRangeException(nameof(applied),"The input position belongs to another tick.");
            return first;
        }

        private int Local(RecordedMatch source,int index,int tick,long applied)
        {
            long first=segments[index].Frame.First;
            return source.Timeline.At(tick,applied==-1 ? -1 : checked((int)(applied-first))).Applied;
        }

        internal long Position(int tick,bool beforeOrders=false)
        {
            int index=At(tick,-1);
            if(beforeOrders)
                while(index>0 && segments[index-1].Frame.End==tick) index--;
            var (frame,offset)=segments[index];
            if(current==index) return checked(frame.First+segment.Position(tick,beforeOrders));
            var target=Read(frame,offset);
            return checked(frame.First+target.Position(tick,beforeOrders));
        }

        internal void Seek(int tick,long applied=-1,CancellationToken token=default)
        {
            token.ThrowIfCancellationRequested();
            int target=At(tick,applied);
            if(current==target)
            {
                var point=segment.Timeline.At(tick,Local(segment,target,tick,applied));
                cursor.Follow(segment.Timeline,point,null,token);
                return;
            }
            var (frame,offset)=segments[target];
            var next=Read(frame,offset);
            int local=Local(next,target,tick,applied);
            var reader=new MatchCursor(next.Timeline,next.Timeline.At(next.StartTick,0),terrain);
            reader.Advance(tick,local,token);
            Move(target,next,reader);
        }

        internal void Advance(int tick,long applied=-1,CancellationToken token=default)
        {
            token.ThrowIfCancellationRequested();
            if(tick<Tick || applied!=-1 && applied<Applied)
                throw new ArgumentOutOfRangeException(nameof(applied),"Continuous replay cannot go backwards.");
            int target=At(tick,applied);
            var (frame,offset)=segments[target];
            var last=target==current ? segment : Read(frame,offset);
            int local=Local(last,target,tick,applied);
            while(current<target)
            {
                cursor.Advance(segment.EndTick,segment.InputCount,token);
                var successor=segments[current+1];
                var next=current+1==target ? last : Read(successor.Frame,successor.Offset);
                var reader=new MatchCursor(next.Timeline,next.Timeline.At(next.StartTick,0),terrain);
                Move(current+1,next,reader);
            }
            cursor.Advance(tick,local,token);
        }

        public void Dispose()
        {
            try { cursor.Columns?.Dispose(); }
            finally { input.Dispose(); }
        }
    }
}
