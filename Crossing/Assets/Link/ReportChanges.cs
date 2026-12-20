#nullable enable
using System;
using System.IO;
using System.Text;

namespace Crossing
{
    // The base is always the last report on this private link. Work on the
    // encoded seat view so there is no second path for disclosing actor data.
    internal sealed class ReportChanges : IDisposable
    {
        private readonly MemoryStream prior = new MemoryStream(), patch = new MemoryStream();
        private long retained;
        private const int Range = sizeof(int) + sizeof(ushort);

        internal MemoryStream Select(MemoryStream body, MemoryStream full, int epoch,
            long revision, long acknowledged, bool replaceable)
        {
            var frame = full;
            // Decisions, impacts and terminal state always stand alone. Also
            // send periodic full reports and reseed after a lost acknowledgement.
            if (replaceable && revision % Duel.Rate != 0 && acknowledged > 0 &&
                acknowledged == retained && revision == retained+1 && prior.Length == body.Length &&
                WriteChanges(body,epoch,revision,(int)full.Length-DuelTransport.CommandBytes))
                frame = patch;

            // A raw report isn't length framed. It isn't a delta base.
            retained = 0;
            prior.SetLength(0);
            if (!ReferenceEquals(frame,body))
            {
                body.WriteTo(prior);
                retained = revision;
            }
            return frame;
        }

        private bool WriteChanges(MemoryStream body, int epoch, long revision, int budget)
        {
            patch.SetLength(0);
            using var output = new BinaryWriter(patch,Encoding.UTF8,true);
            output.Write(DuelTransport.Changes);
            output.Write(epoch);
            output.Write(revision);
            output.Write((int)body.Length);
            long header = patch.Position;
            output.Write(0);
            int length = (int)body.Length;
            byte[] a=prior.GetBuffer(), b=body.GetBuffer();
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

        internal static byte[]? Apply(BinaryReader reader, int epoch, long revision,
            byte[]? prior, out long next)
        {
            int session = reader.ReadInt32();
            next = reader.ReadInt64();
            int length = reader.ReadInt32(), bytes = reader.ReadInt32();
            if (session!=epoch || epoch<=0 || next<=revision || length<=0 || length>DuelTransport.MaxReport ||
                bytes<=Range || bytes>=length) throw new InvalidDataException();
            byte[] encoded=reader.ReadBytes(bytes);
            if (encoded.Length!=bytes) throw new EndOfStreamException();
            // A missing base is recoverable. Consume exactly this envelope,
            // then request a full state without publishing or advancing it.
            if (next!=revision+1 || prior==null || prior.Length!=length) return null;
            var raw=(byte[])prior.Clone();
            using var ranges=new BinaryReader(new MemoryStream(encoded,false));
            int end=0;
            while (bytes!=0)
            {
                if (bytes<=Range) throw new InvalidDataException();
                int start=ranges.ReadInt32(), count=ranges.ReadUInt16();
                if (start<end || count==0 || start>length-count || count>bytes-Range)
                    throw new InvalidDataException();
                if (ranges.Read(raw,start,count)!=count) throw new EndOfStreamException();
                bytes-=Range+count;
                end=start+count;
            }
            return raw;
        }

        public void Dispose()
        {
            prior.Dispose();
            patch.Dispose();
        }
    }
}
