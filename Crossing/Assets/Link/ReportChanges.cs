#nullable enable
using System;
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

    // Keep only same-sized reports for a single private connection. The
    // aggregate byte reserve can reduce the requested depth. Resizing resets it.
    internal sealed class ReportHistory
    {
        private readonly (long Revision, byte[]? Bytes)[] entries;
        internal int Depth => entries.Length;

        internal ReportHistory(ReportPolicy? policy = null) =>
            entries = new (long, byte[]?)[(policy ?? ReportPolicy.Standard).Depth];
        private int slots;
        private byte[]? spare;
        internal int Length { get; private set; }

        internal void Clear()
        {
            Array.Clear(entries,0,entries.Length);
            Length = slots = 0;
            spare = null;
        }

        // The reader fully overwrites this exact-sized buffer before decoding.
        // Never lend a live reference, even when a depth-one update would
        // displace its own base. A failed decode leaves all revisions intact.
        internal byte[] Take(int length)
        {
            if (length <= 0 || length > DuelTransport.MaxReport) throw new InvalidDataException();
            var bytes = spare;
            spare = null;
            return bytes != null && bytes.Length == length ? bytes : new byte[length];
        }

        internal byte[]? Find(long revision)
        {
            if (revision <= 0 || slots == 0) return null;
            ref var entry = ref entries[revision % slots];
            return entry.Revision == revision ? entry.Bytes : null;
        }

        // Senders reuse the displaced slot for their next copy. Receivers
        // can transfer ownership of an already validated independent buffer.
        internal byte[] Retain(long revision, int length, byte[]? owned = null)
        {
            if (length <= 0 || length > DuelTransport.MaxReport || revision <= 0 ||
                owned != null && owned.Length != length) throw new InvalidDataException();
            if (length != Length)
            {
                Clear();
                Length = length;
                slots = Math.Min(Depth,DuelTransport.MaxReport / length);
            }
            ref var entry = ref entries[revision % slots];
            // Only a successful receiver commit can retire the previous slot.
            // Preserve the byte ceiling and the full negotiated reference depth.
            if (owned != null && slots < DuelTransport.MaxReport / length) spare = entry.Bytes;
            entry.Revision = revision;
            return entry.Bytes = owned ?? entry.Bytes ?? new byte[length];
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

        private readonly MemoryStream patch = new MemoryStream();
        private const int Range = sizeof(int) + sizeof(ushort);
        private int session, viewer, independentBytes;
        private long last;

        internal MemoryStream Select(MemoryStream body, MemoryStream encoded, int epoch, int seat,
            long revision, long acknowledged, bool replaceable)
        {
            if (body.Length <= 0 || body.Length > DuelTransport.MaxReport || epoch <= 0 || (uint)seat > 1 ||
                revision <= last || last != 0 && (epoch != session || seat != viewer))
                throw new InvalidDataException();
            session = epoch;
            viewer = seat;
            last = revision;

            // Keep independent decisions, effects, final results and periodic
            // anchors. On a sparse change bypass GZip entirely, accounting
            // for the acknowledgement and the selected compression margin.
            var prior = history.Find(acknowledged);
            MemoryStream frame;
            if (replaceable && revision % ReportPolicy.AnchorInterval != 0 && prior != null &&
                revision - acknowledged <= history.Depth && prior.Length == body.Length &&
                WriteChanges(body,prior,revision,acknowledged,policy.PatchBudget(independentBytes)))
                frame = patch;
            else
            {
                frame = DuelTransport.Pack(body,encoded);
                independentBytes = (int)frame.Length;
            }

            // Unframed raw reports cannot be referenced. Do keep independent
            // compressed frames even before their acknowledgements arrive.
            if (policy.Percent == 0 || ReferenceEquals(frame,body)) history.Clear();
            else body.GetBuffer().AsSpan(0,(int)body.Length).CopyTo(history.Retain(revision,(int)body.Length));
            return frame;
        }

        private bool WriteChanges(MemoryStream body, byte[] prior, long revision, long reference, int budget)
        {
            patch.SetLength(0);
            using var output = new BinaryWriter(patch,Encoding.UTF8,true);
            output.Write(DuelTransport.Changes);
            output.Write(session);
            output.Write(viewer);
            output.Write(reference);
            // The reconstructed seat report independently carries its absolute
            // revision. Substituting another retained reference must not work.
            output.Write((int)(revision-reference));
            output.Write((int)body.Length);
            long header = patch.Position;
            output.Write(0);
            int length = (int)body.Length;
            byte[] a=prior, b=body.GetBuffer();
            int i=0;
            while (i<length)
            {
                if (a[i]==b[i]) { i++; continue; }
                int start=i, last=i++;
                // Bridge a short unchanged gap only if it costs less than
                // opening another run. Runs never overlap or extend the base.
                while (i<length && i-start<ushort.MaxValue && i-last<=Range)
                {
                    if (a[i]!=b[i]) last=i;
                    i++;
                }
                int count=last-start+1;
                if (patch.Length+Range+count>=budget) return false;
                output.Write(start);
                output.Write((ushort)count);
                output.Write(b,start,count);
            }
            patch.Position=header;
            output.Write((int)(patch.Length-header-sizeof(int)));
            return patch.Length<budget;
        }

        internal static byte[]? Apply(BinaryReader reader, int epoch, int seat, long revision,
            ReportHistory history, out long next)
        {
            int session = reader.ReadInt32(), viewer = reader.ReadInt32();
            long reference = reader.ReadInt64();
            int distance = reader.ReadInt32();
            int length = reader.ReadInt32(), bytes = reader.ReadInt32();
            if (session!=epoch || epoch<=0 || viewer!=seat || reference<=0 ||
                distance<=0 || distance>history.Depth || reference>long.MaxValue-distance ||
                reference+distance<=revision || length<=0 || length>DuelTransport.MaxReport ||
                bytes<=Range || bytes>=length) throw new InvalidDataException();
            next = reference+distance;
            byte[] encoded=reader.ReadBytes(bytes);
            if (encoded.Length!=bytes) throw new EndOfStreamException();
            // A missing base is recoverable. Consume and validate exactly
            // this envelope without publishing a partial replacement.
            byte[]? prior=history.Find(reference);
            byte[]? raw=null;
            if (prior != null && prior.Length == length)
            {
                raw = history.Take(length);
                prior.CopyTo(raw,0);
            }
            using var ranges=new BinaryReader(new MemoryStream(encoded,false));
            int end=0;
            while (bytes!=0)
            {
                if (bytes<=Range) throw new InvalidDataException();
                int start=ranges.ReadInt32(), count=ranges.ReadUInt16();
                if (start<end || count==0 || start>length-count || count>bytes-Range)
                    throw new InvalidDataException();
                if (raw == null) ranges.BaseStream.Position += count;
                else if (ranges.Read(raw,start,count)!=count) throw new EndOfStreamException();
                bytes-=Range+count;
                end=start+count;
            }
            return raw;
        }

        public void Dispose()
        {
            history.Clear();
            patch.Dispose();
        }
    }
}
