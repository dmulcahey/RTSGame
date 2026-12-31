#nullable enable
using System;
using System.Buffers;
using System.IO;
using System.Text;

namespace Crossing
{
    // A connection opts into a bounded report cache. One independent anchor
    // per second of full-rate updates bounds the useful reference distance.
    public sealed class ReportPolicy
    {
        public const int AnchorInterval = Duel.Rate;
        public const int DefaultDepth = 4, DefaultPercent = 50;
        public const int FullPercent = 100;
        public static readonly ReportPolicy Standard = new ReportPolicy(DefaultDepth, DefaultPercent);

        public int Depth { get; }
        public int Percent { get; }

        internal static bool Valid(int depth, int percent) =>
            depth >= 1 && depth <= AnchorInterval && percent >= 0 && percent <= FullPercent;

        public ReportPolicy(int depth, int percent)
        {
            if (!Valid(depth, percent)) throw new ArgumentOutOfRangeException();
            Depth = depth;
            Percent = percent;
        }

        internal int PatchBudget(int full) => (int)((long)full * Percent / FullPercent) - DuelTransport.CommandBytes;
    }

    // A sender retains these completed, seat-local byte ranges through
    // the final history reference. All ownership changes run on its one
    // writer. A receiver instead owns the exact array it validated.
    internal sealed class ReportImage
    {
        internal sealed class Part
        {
            private readonly ArrayPool<byte>? pool;
            private readonly int[]? ends;
            private byte[] bytes;
            private int references = 1;
            internal int Length { get; private set; }
            internal ReadOnlySpan<byte> Data => bytes.AsSpan(0,Length);

            internal Part(byte[] data,int length) { bytes=data; Length=length; }
            internal Part(ArrayPool<byte> pool,int rows)
            {
                this.pool=pool;
                bytes=Array.Empty<byte>();
                if(rows!=0) ends=ArrayPool<int>.Shared.Rent(rows);
            }

            internal void EndRow(int row) => ends![row]=Length;
            internal ReadOnlySpan<byte> Row(int row)
            {
                int start=row==0 ? 0 : ends![row-1];
                return Data.Slice(start,ends![row]-start);
            }

            internal Memory<byte> Reserve(int hint,int limit)
            {
                if (hint<0 || Math.Max(1,hint)>limit-Length) throw new InvalidDataException("Report size exceeded.");
                int required=Length+Math.Max(1,hint);
                if(required>bytes.Length)
                {
                    int capacity=Math.Max(required,(int)Math.Min(limit,(long)bytes.Length*2));
                    var next=pool!.Rent(capacity);
                    Data.CopyTo(next);
                    if(bytes.Length!=0) pool!.Return(bytes,true);
                    bytes=next;
                }
                return bytes.AsMemory(Length,Math.Min(bytes.Length,limit)-Length);
            }

            internal void Advance(int count) => Length+=count;
            internal Part Retain() { references++; return this; }
            internal void Release()
            {
                if(--references!=0 || pool==null) return;
                if(bytes.Length!=0) pool.Return(bytes,true);
                if(ends!=null) ArrayPool<int>.Shared.Return(ends,true);
            }
        }

        internal readonly byte[]? Raw;
        private readonly Part[] parts;
        private int references=1, used;
        internal int Length { get; private set; }

        internal ReportImage(byte[] bytes,int length)
        {
            Raw=bytes;
            Length=length;
            parts=new[] { new Part(bytes,length) };
            used=1;
        }

        internal ReportImage(int count) => parts=new Part[count];
        internal Part At(int index) => parts[index];
        internal int Count => used;
        internal void Add(Part part) => parts[used++]=part;
        internal void ClosePart()
        {
            int n=parts[used-1].Length;
            if(n>DuelTransport.MaxReport-Length) throw new InvalidDataException("Report size exceeded.");
            Length+=n;
        }

        internal ReportImage Retain() { references++; return this; }
        internal void Release()
        {
            if(--references!=0) return;
            for(int i=0;i<used;i++) parts[i].Release();
        }

        internal void WriteTo(Stream stream)
        {
            for(int i=0;i<used;i++) if(parts[i].Length!=0) stream.Write(parts[i].Data);
        }

        // Two cursors may point at the same immutable part even when a
        // preceding job grew or a different acknowledged revision was chosen.
        internal struct Cursor
        {
            private readonly Part[] parts;
            private int index, offset;
            internal Cursor(ReportImage image,int position)
            {
                parts=image.parts;
                index=offset=0;
                Advance(position);
            }
            internal ReadOnlySpan<byte> Span => parts[index].Data.Slice(offset);
            internal bool Same(in Cursor other) => parts[index]==other.parts[other.index] && offset==other.offset;
            internal void Advance(int count)
            {
                offset+=count;
                while(index<parts.Length && offset>=parts[index].Length)
                    offset-=parts[index++].Length;
            }
        }
    }

    // Each private revision has its exact serialized length. Keep delayed
    // acknowledgements usable across resizes within the shared byte ceiling.
    internal sealed class ReportHistory
    {
        private readonly (long Revision, ReportImage? Image, int Budget)[] entries;
        private readonly int byteBudget;
        internal int Depth => entries.Length;

        internal ReportHistory(ReportPolicy? policy = null,int byteBudget=DuelTransport.MaxReport)
        {
            if(byteBudget<=0 || byteBudget>DuelTransport.MaxReport)
                throw new ArgumentOutOfRangeException(nameof(byteBudget));
            this.byteBudget=byteBudget;
            entries = new (long, ReportImage?, int)[(policy ?? ReportPolicy.Standard).Depth];
        }
        private int retained;
        internal int RetainedBytes => retained;
        // Released receiver arrays stay private to this connection. Keep a
        // bounded set of exact sizes so alternating shapes do not repeatedly
        // discard the only useful spare. They share the history byte ceiling.
        private readonly System.Collections.Generic.List<byte[]> spares=new();
        private int spareBytes;
        internal int Allocations { get; private set; }
        internal int SpareBytes => spareBytes;

        private void Trim(int reserved)
        {
            while(spares.Count!=0 && (spares.Count>=Depth || spareBytes>byteBudget-retained-reserved))
            {
                spareBytes-=spares[0].Length;
                spares.RemoveAt(0);
            }
        }

        internal void Discard(byte[] bytes)
        {
            Array.Clear(bytes,0,bytes.Length);
            StoreCleared(bytes);
        }

        private void StoreCleared(byte[] bytes)
        {
            if(bytes.Length>byteBudget-retained) return;
            Trim(bytes.Length);
            spares.Add(bytes);
            spareBytes+=bytes.Length;
        }

        internal void Clear()
        {
            for(int i=0;i<Depth;i++) Remove(i);
            spares.Clear();
            spareBytes=0;
        }

        internal byte[] Take(int length)
        {
            if (length <= 0 || length > byteBudget) throw new InvalidDataException();
            for(int i=spares.Count-1;i>=0;i--)
                if(spares[i].Length==length)
                {
                    var bytes=spares[i];
                    spares.RemoveAt(i);
                    spareBytes-=length;
                    return bytes;
                }
            Allocations++;
            return new byte[length];
        }

        internal byte[]? Find(long revision) => FindImage(revision,out _)?.Raw;

        internal ReportImage? FindImage(long revision, out int budget)
        {
            budget = 0;
            if (revision <= 0) return null;
            ref var entry = ref entries[revision % Depth];
            if (entry.Revision != revision) return null;
            budget = entry.Budget;
            return entry.Image;
        }

        private byte[]? Remove(int index)
        {
            var image=entries[index].Image;
            if(image==null) return null;
            retained-=image.Length;
            entries[index]=default;
            image.Release();
            if(image.Raw!=null) Array.Clear(image.Raw,0,image.Length);
            return image.Raw;
        }

        private byte[]? MakeRoom(long revision,int length)
        {
            if (length <= 0 || length > byteBudget || revision <= 0)
                throw new InvalidDataException();
            var displaced=Remove((int)(revision%Depth));
            // Charge the full logical size even for shared bytes. The decoder
            // holds independent arrays and must evict exactly the same bases.
            while (retained > byteBudget - length)
            {
                int oldest = -1;
                for (int i = 0; i < Depth; i++)
                    if (entries[i].Image != null && (oldest < 0 || entries[i].Revision < entries[oldest].Revision))
                        oldest = i;
                var retired = Remove(oldest);
                if (displaced == null || retired?.Length == length) displaced = retired;
            }
            retained+=length;
            if(spareBytes>byteBudget-retained) Trim(0);
            return displaced;
        }

        internal void Retain(long revision,ReportImage image,int budget)
        {
            MakeRoom(revision,image.Length);
            entries[revision%Depth]=(revision,image.Retain(),budget);
        }

        internal byte[] Retain(long revision, int length, byte[]? owned = null, int budget = 0)
        {
            if (owned != null && owned.Length != length) throw new InvalidDataException();
            var displaced=MakeRoom(revision,length);
            var bytes = owned ?? (displaced?.Length==length ? displaced : Take(length));
            entries[revision%Depth]=(revision,new ReportImage(bytes,length),budget);
            if(displaced!=null && displaced!=bytes) StoreCleared(displaced);
            return bytes;
        }
    }

    // Compare only serialized seat views. Never construct a change from the
    // authoritative roster or from another connection's observation.
    internal sealed class ReportChanges : IDisposable
    {
        private readonly ReportHistory history;
        private readonly ReportPolicy policy;
        internal ReportChanges(ReportPolicy? policy = null)
        {
            this.policy = policy ?? ReportPolicy.Standard;
            history = new ReportHistory(this.policy);
        }

        // A late acknowledgement cannot revive a pre-revocation baseline.
        internal void Revoke() => history.Clear();
        internal int RetainedBytes => history.RetainedBytes;

        private readonly MemoryStream patch = new MemoryStream();
        private const int Range = sizeof(int) + sizeof(ushort);
        private int session, viewer;
        private long last;

        internal long ComparedBytes { get; private set; }
        internal int ReusedBytes { get; private set; }

        internal MemoryStream Select(MemoryStream body, MemoryStream encoded, int epoch, int seat,
            long revision, long acknowledged, bool replaceable) =>
            Select(new ReportImage(body.GetBuffer(),checked((int)body.Length)),encoded,epoch,seat,
                revision,acknowledged,replaceable,body);

        internal MemoryStream Select(ReportImage body, MemoryStream encoded, int epoch, int seat,
            long revision, long acknowledged, bool replaceable, MemoryStream? raw=null)
        {
            if (body.Length <= 0 || body.Length > DuelTransport.MaxReport || epoch <= 0 || (uint)seat >= RidgeCapacity.Participants ||
                revision <= last || last != 0 && (epoch != session || seat != viewer))
                throw new InvalidDataException();
            session = epoch;
            viewer = seat;
            last = revision;
            ComparedBytes=ReusedBytes=0;
            encoded.SetLength(0);
            int budget = 0;
            var prior = replaceable && revision % ReportPolicy.AnchorInterval != 0 &&
                revision - acknowledged <= history.Depth ? history.FindImage(acknowledged,out budget) : null;
            bool independentRaw = false;
            MemoryStream frame;
            if (prior != null && prior.Length == body.Length &&
                WriteChanges(body,prior,revision,acknowledged,budget))
                frame = patch;
            else
            {
                // A resized patch must beat the true independent wire price.
                // Compress the existing pieces directly. Gather bytes only
                // when the selected transmission itself must be raw.
                bool compressed = DuelTransport.Pack(body,encoded);
                budget = policy.PatchBudget(compressed ? (int)encoded.Length : body.Length);
                if (prior != null && prior.Length != body.Length &&
                    WriteChanges(body,prior,revision,acknowledged,budget))
                    frame = patch;
                else if (compressed) frame = encoded;
                else
                {
                    independentRaw = true;
                    frame = raw ?? encoded;
                    if (raw == null) { encoded.SetLength(0); body.WriteTo(encoded); }
                }
            }

            if (policy.Percent == 0 || independentRaw) history.Clear();
            else if(body.Raw != null)
                body.Raw.AsSpan(0,body.Length).CopyTo(history.Retain(revision,body.Length,budget:budget));
            else history.Retain(revision,body,budget);
            return frame;
        }

        // Same maximum-match split as the contiguous format. Walk three
        // private ranges without expanding either generation to scratch.
        private static int Split(ReportImage shorter, ReportImage longer)
        {
            var a=new ReportImage.Cursor(shorter,0);
            var b=new ReportImage.Cursor(longer,0);
            var c=new ReportImage.Cursor(longer,longer.Length-shorter.Length);
            int best=0,gain=0,split=0,at=0;
            while(at<shorter.Length)
            {
                var x=a.Span; var y=b.Span; var z=c.Span;
                int n=Math.Min(x.Length,Math.Min(y.Length,z.Length));
                for(int i=0;i<n;i++)
                {
                    if(x[i]==y[i]) gain++;
                    if(x[i]==z[i]) gain--;
                    if(gain>best) { best=gain; split=at+i+1; }
                }
                at+=n;
                a.Advance(n); b.Advance(n); c.Advance(n);
            }
            return split;
        }

        private bool WriteChanges(ReportImage body, ReportImage prior, long revision, long reference, int budget)
        {
            patch.SetLength(0);
            using var output = new BinaryWriter(patch,Encoding.UTF8,true);
            output.Write(DuelTransport.Changes);
            output.Write(session);
            output.Write(viewer);
            output.Write(reference);
            output.Write((int)(revision-reference));
            int length = body.Length;
            output.Write(prior.Length);
            output.Write(length);
            long header = patch.Position;
            output.Write(0);
            int start = 0, shift = prior.Length - length;
            if (shift != 0)
            {
                int growth = Math.Max(0,-shift);
                if (patch.Length + sizeof(int) + growth >= budget) return false;
                // Count the two candidate alignments in the resize pass
                // as well as the final comparison of unmatched pieces.
                ComparedBytes+=2L*Math.Min(prior.Length,body.Length);
                int split = shift < 0 ? Split(prior,body) : Split(body,prior);
                output.Write(split);
                var insert=new ReportImage.Cursor(body,split);
                for(int left=growth;left>0;)
                {
                    int n=Math.Min(left,insert.Span.Length);
                    output.Write(insert.Span.Slice(0,n));
                    insert.Advance(n);
                    left-=n;
                }
                if (!Runs(output,prior,body,0,split,0,budget)) return false;
                start = split + growth;
            }
            if (!Runs(output,prior,body,start,length,shift,budget)) return false;
            patch.Position=header;
            output.Write((int)(patch.Length-header-sizeof(int)));
            return patch.Length<budget;
        }

        private bool Runs(BinaryWriter output, ReportImage prior, ReportImage body, int at, int limit, int shift, int budget)
        {
            var left=new ReportImage.Cursor(prior,at+shift);
            var right=new ReportImage.Cursor(body,at);
            while (at<limit)
            {
                int size=Math.Min(limit-at,Math.Min(left.Span.Length,right.Span.Length));
                if(left.Same(right)) ReusedBytes+=size;
                else
                {
                    ComparedBytes+=size;
                    if(!Differences(output,left.Span,right.Span,at,size,budget)) return false;
                }
                at+=size;
                left.Advance(size);
                right.Advance(size);
            }
            return true;
        }

        private bool Differences(BinaryWriter output, ReadOnlySpan<byte> a, ReadOnlySpan<byte> b, int origin, int limit, int budget)
        {
            int i=0;
            while (i<limit)
            {
                if (a[i]==b[i]) { i++; continue; }
                int start=i, last=i++;
                while (i<limit && i-start<ushort.MaxValue && i-last<=Range)
                {
                    if (a[i]!=b[i]) last=i;
                    i++;
                }
                int count=last-start+1;
                if (patch.Length+Range+count>=budget) return false;
                output.Write(origin+start);
                output.Write((ushort)count);
                output.Write(b.Slice(start,count));
            }
            return true;
        }

        internal static byte[]? Apply(BinaryReader reader, int epoch, int seat, long revision,
            ReportHistory history, out long next)
        {
            int session = reader.ReadInt32(), viewer = reader.ReadInt32();
            long reference = reader.ReadInt64();
            int distance = reader.ReadInt32();
            int source = reader.ReadInt32(), length = reader.ReadInt32(), bytes = reader.ReadInt32();
            if (session!=epoch || epoch<=0 || (uint)seat>=RidgeCapacity.Participants || viewer!=seat || reference<=0 ||
                distance<=0 || distance>history.Depth || reference>long.MaxValue-distance ||
                reference+distance<=revision || source<=0 || source>DuelTransport.MaxReport ||
                length<=0 || length>DuelTransport.MaxReport || bytes<=0 || bytes>=length)
                throw new InvalidDataException();
            next = reference+distance;
            int added = Math.Max(0,length-source), removed = Math.Max(0,source-length);
            bool resize = source!=length;
            if (resize ? bytes<sizeof(int)+added : bytes<=Range) throw new InvalidDataException();
            byte[]? prior=history.Find(reference);
            if (prior!=null && prior.Length!=source) throw new InvalidDataException("Incorrect reference size.");
            // The socket already has a bounded buffered reader. Consume each
            // canonical run directly into an unpublished, exact length image.
            // A missing base must still consume and validate the entire patch.
            int split=resize ? reader.ReadInt32() : length;
            if(split<0 || split>Math.Min(source,length)) throw new InvalidDataException();
            byte[]? raw=prior==null ? null : history.Take(length);
            try
            {
                if(prior!=null)
                {
                    prior.AsSpan(0,split).CopyTo(raw);
                    if(resize) prior.AsSpan(split+removed).CopyTo(raw.AsSpan(split+added));
                }
                if(resize)
                {
                    Transfer(reader,raw,split,added);
                    bytes-=sizeof(int)+added;
                }
                int end=0;
                while(bytes!=0)
                {
                    if(bytes<=Range) throw new InvalidDataException();
                    int start=reader.ReadInt32(), count=reader.ReadUInt16();
                    if(start<end || count==0 || start>length-count || count>bytes-Range ||
                        start<split+added && start+count>split) throw new InvalidDataException();
                    Transfer(reader,raw,start,count);
                    bytes-=Range+count;
                    end=start+count;
                }
                return raw;
            }
            catch
            {
                if(raw!=null) history.Discard(raw);
                throw;
            }
        }

        private static void Transfer(BinaryReader reader,byte[]? raw,int start,int count)
        {
            if(raw==null)
            {
                Span<byte> skip=stackalloc byte[byte.MaxValue+1];
                while(count!=0)
                {
                    int got=reader.Read(skip.Slice(0,Math.Min(count,skip.Length)));
                    if(got==0) throw new EndOfStreamException();
                    count-=got;
                }
                return;
            }
            while(count!=0)
            {
                int got=reader.Read(raw,start,count);
                if(got==0) throw new EndOfStreamException();
                start+=got;
                count-=got;
            }
        }

        public void Dispose()
        {
            history.Clear();
            patch.Dispose();
        }
    }
}
