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

    // Each private revision has its exact serialized length. Keep delayed
    // acknowledgements usable across resizes within the shared byte ceiling.
    internal sealed class ReportHistory
    {
        private readonly (long Revision, byte[]? Bytes, int Budget)[] entries;
        internal int Depth => entries.Length;

        internal ReportHistory(ReportPolicy? policy = null) =>
            entries = new (long, byte[]?, int)[(policy ?? ReportPolicy.Standard).Depth];
        private int retained;
        private byte[]? spare;

        internal void Clear()
        {
            Array.Clear(entries,0,entries.Length);
            retained = 0;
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

        internal byte[]? Find(long revision) => Find(revision,out _);

        internal byte[]? Find(long revision, out int budget)
        {
            budget = 0;
            if (revision <= 0) return null;
            ref var entry = ref entries[revision % Depth];
            if (entry.Revision != revision) return null;
            budget = entry.Budget;
            return entry.Bytes;
        }

        // Senders reuse the displaced slot for their next copy. Receivers
        // can transfer ownership of an already validated independent buffer.
        internal byte[] Retain(long revision, int length, byte[]? owned = null, int budget = 0)
        {
            if (length <= 0 || length > DuelTransport.MaxReport || revision <= 0 ||
                owned != null && owned.Length != length) throw new InvalidDataException();
            ref var entry = ref entries[revision % Depth];
            var displaced = entry.Bytes;
            retained -= displaced?.Length ?? 0;
            entry = default;
            // The ring normally evicts one entry. A larger report can also
            // displace older revisions before the negotiated depth is reached.
            while (retained > DuelTransport.MaxReport - length)
            {
                int oldest = -1;
                for (int i = 0; i < Depth; i++)
                    if (entries[i].Bytes != null && (oldest < 0 || entries[i].Revision < entries[oldest].Revision))
                        oldest = i;
                var retired = entries[oldest].Bytes!;
                retained -= retired.Length;
                entries[oldest] = default;
                if (displaced == null || retired.Length == length) displaced = retired;
            }
            var bytes = owned ?? (displaced?.Length == length ? displaced : new byte[length]);
            entry = (revision, bytes, budget);
            retained += length;
            spare = owned != null && displaced != null && displaced.Length <= DuelTransport.MaxReport - retained
                ? displaced : null;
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

        private readonly MemoryStream patch = new MemoryStream();
        private const int Range = sizeof(int) + sizeof(ushort);
        private int session, viewer;
        private long last;

        internal MemoryStream Select(MemoryStream body, MemoryStream encoded, int epoch, int seat,
            long revision, long acknowledged, bool replaceable)
        {
            if (body.Length <= 0 || body.Length > DuelTransport.MaxReport || epoch <= 0 || (uint)seat >= RidgeCapacity.Participants ||
                revision <= last || last != 0 && (epoch != session || seat != viewer))
                throw new InvalidDataException();
            session = epoch;
            viewer = seat;
            last = revision;

            // Keep decisions, effects, final results and periodic anchors
            // independent. Preserve the no-compression path for sparse updates
            // of the same size. A resize must beat the actual new full report.
            // A late acknowledgement may name a much smaller base than the
            // latest independent report. Inherit only that base's budget.
            int budget = 0;
            var prior = replaceable && revision % ReportPolicy.AnchorInterval != 0 &&
                revision - acknowledged <= history.Depth ? history.Find(acknowledged,out budget) : null;
            MemoryStream frame;
            if (prior != null && prior.Length == body.Length &&
                WriteChanges(body,prior,revision,acknowledged,budget))
                frame = patch;
            else
            {
                frame = DuelTransport.Pack(body,encoded);
                budget = policy.PatchBudget((int)frame.Length);
                if (prior != null && prior.Length != body.Length &&
                    WriteChanges(body,prior,revision,acknowledged,budget))
                    frame = patch;
            }

            // Unframed raw reports cannot be referenced. Do keep independent
            // compressed frames even before their acknowledgements arrive.
            if (policy.Percent == 0 || ReferenceEquals(frame,body)) history.Clear();
            else body.GetBuffer().AsSpan(0,(int)body.Length).CopyTo(history.Retain(revision,(int)body.Length,budget:budget));
            return frame;
        }

        // One insertion or removal accounts for the length difference. Choose
        // the split maximizing unchanged bytes, then encode the remaining
        // differences as ordinary sparse runs. Shifting the split by one byte
        // trades a suffix comparison for a prefix comparison. Ties stay left.
        private static int Split(ReadOnlySpan<byte> shorter, ReadOnlySpan<byte> longer)
        {
            int extra = longer.Length - shorter.Length, best = 0, gain = 0, split = 0;
            for (int i = 0; i < shorter.Length; i++)
            {
                if (shorter[i] == longer[i]) gain++;
                if (shorter[i] == longer[i+extra]) gain--;
                if (gain > best) { best = gain; split = i+1; }
            }
            return split;
        }

        private bool WriteChanges(MemoryStream body, byte[] prior, long revision, long reference, int budget)
        {
            patch.SetLength(0);
            using var output = new BinaryWriter(patch,Encoding.UTF8,true);
            output.Write(DuelTransport.Changes);
            output.Write(session);
            output.Write(viewer);
            output.Write(reference);
            // The reconstructed report independently carries its absolute
            // revision. Validate both byte lengths even if the base is lost.
            output.Write((int)(revision-reference));
            int length = (int)body.Length;
            output.Write(prior.Length);
            output.Write(length);
            long header = patch.Position;
            output.Write(0);
            byte[] current = body.GetBuffer();
            int start = 0, shift = prior.Length - length;
            if (shift != 0)
            {
                int growth = Math.Max(0,-shift);
                if (patch.Length + sizeof(int) + growth >= budget) return false;
                var target = current.AsSpan(0,length);
                int split = shift < 0 ? Split(prior,target) : Split(target,prior);
                output.Write(split);
                output.Write(current,split,growth);
                if (!Runs(output,prior,current,0,split,0,budget)) return false;
                start = split + growth;
            }
            if (!Runs(output,prior,current,start,length,shift,budget)) return false;
            patch.Position=header;
            output.Write((int)(patch.Length-header-sizeof(int)));
            return patch.Length<budget;
        }

        private bool Runs(BinaryWriter output, byte[] a, byte[] b, int i, int limit, int shift, int budget)
        {
            while (i<limit)
            {
                if (a[i+shift]==b[i]) { i++; continue; }
                int start=i, last=i++;
                // Bridge a short unchanged gap only if it costs less than
                // opening another run. Never cross the inserted bytes.
                while (i<limit && i-start<ushort.MaxValue && i-last<=Range)
                {
                    if (a[i+shift]!=b[i]) last=i;
                    i++;
                }
                int count=last-start+1;
                if (patch.Length+Range+count>=budget) return false;
                output.Write(start);
                output.Write((ushort)count);
                output.Write(b,start,count);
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
            byte[] encoded=reader.ReadBytes(bytes);
            if (encoded.Length!=bytes) throw new EndOfStreamException();
            using var ranges=new BinaryReader(new MemoryStream(encoded,false));
            int split=resize ? ranges.ReadInt32() : length;
            if (split<0 || split>Math.Min(source,length)) throw new InvalidDataException();
            // A missing reference is recoverable. Check the same layout either
            // way. Every output byte comes from the named base or the patch,
            // including when an exact-sized receiver buffer is recycled.
            byte[]? raw=null;
            if (prior!=null)
            {
                raw=history.Take(length);
                prior.AsSpan(0,split).CopyTo(raw);
                if (resize)
                {
                    encoded.AsSpan(sizeof(int),added).CopyTo(raw.AsSpan(split));
                    prior.AsSpan(split+removed).CopyTo(raw.AsSpan(split+added));
                }
            }
            if (resize)
            {
                ranges.BaseStream.Position+=added;
                bytes-=sizeof(int)+added;
            }
            int end=0;
            while (bytes!=0)
            {
                if (bytes<=Range) throw new InvalidDataException();
                int start=ranges.ReadInt32(), count=ranges.ReadUInt16();
                if (start<end || count==0 || start>length-count || count>bytes-Range ||
                    start<split+added && start+count>split) throw new InvalidDataException();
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
