#nullable enable
using System;
using System.Buffers;
using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;

namespace Crossing
{
    // The delivery envelope owns session state. The independent player
    // codec describes the filtered position, including owner-only data.
    internal static class DuelTransport
    {
        // The negotiated change tag also identifies the delta layout. Refuse
        // offers for the former fixed-size header before assigning a seat.
        internal const byte Report = 5, OrderFailure = 6, Gzip = 7, Changes = 9;
        internal const int CommandBytes = sizeof(int) + sizeof(long) + DuelWire.OrderBytes;
        // This fixed-width identity is public. It excludes presentation fits
        // and is sent once at admission, never with individual frames.
        private static readonly byte[] Physical = System.Text.Encoding.ASCII.GetBytes(RidgeScale.Default.PhysicalRevision);
        internal static readonly int CapabilityBytes = 5 * sizeof(int) + 3 * sizeof(byte) + Physical.Length;
        // The declared output and source are both bounded before allocation.
        // Reserve an envelope for rules, geography, roster and ordered events
        // in addition to every contact carrying a full legal directive queue.
        internal const int MaxReport = 1024 * 1024 + RidgeCapacity.Wire.Contacts *
            (4096 + DirectiveCodec.QueueLimit * DirectiveCodec.Size);

        internal static void WriteCapabilities(BinaryWriter w, bool gzip = false, ReportPolicy? policy = null)
        {
            w.Write(RidgeCapacity.Default.Version);
            w.Write(RidgeCapacity.Mobile);
            w.Write(RidgeCapacity.Sites);
            w.Write(RidgeCapacity.Wire.Orders);
            w.Write(RidgeCapacity.Participants);
            w.Write(gzip ? Changes : Report);
            policy ??= ReportPolicy.Standard;
            w.Write(checked((byte)policy.Depth));
            w.Write(checked((byte)policy.Percent));
            w.Write(Physical);
        }

        internal static bool Compatible(BinaryReader r, out bool gzip, out ReportPolicy policy)
        {
            int version = r.ReadInt32(), mobile = r.ReadInt32(), sites = r.ReadInt32(), maximum = r.ReadInt32();
            int participants = r.ReadInt32();
            byte mode = r.ReadByte();
            gzip = mode == Changes;
            int depth = r.ReadByte(), percent = r.ReadByte();
            bool valid = ReportPolicy.Valid(depth, percent);
            policy = valid ? new ReportPolicy(depth, percent) : ReportPolicy.Standard;
            bool physical = true;
            foreach (byte expected in Physical) physical &= r.ReadByte() == expected;
            if (participants != RidgeCapacity.Participants) return false;
            return valid && physical && (gzip || mode == Report) && version == RidgeCapacity.Default.Version && mobile == RidgeCapacity.Mobile &&
                sites == RidgeCapacity.Sites && maximum == RidgeCapacity.Wire.Orders;
        }

        internal static void WriteCommand(BinaryWriter w, int epoch, long sequence, Directive order)
        {
            w.Write(epoch);
            w.Write(sequence);
            DirectiveCodec.Write(w, order);
        }

        // A resolved formation keeps the frozen seat's destinations and order.
        // The 26-byte body holds one tag, shared flags and two (id,x,y) triples.
        // Reuse the heading and secondary point fields for the second triple.
        // Neither the tag nor its packed fields reach the simulation or replay.
        private const byte MarchPair = 254;
        internal static bool FormationMember(Directive d) =>
            d.Action == Maneuver.March && d.Heading == 0 && (d.Flags & (OrderFlags.Append | OrderFlags.Exact)) == 0 &&
            DirectiveCodec.RidgeFrame(d, false, true);

        private static void ValidatePair(int epoch, long sequence, Directive first, Directive second)
        {
            if (epoch <= 0 || sequence <= 0 || sequence == long.MaxValue || first.Unit == second.Unit ||
                first.Flags != second.Flags || !FormationMember(first) || !FormationMember(second))
                throw new InvalidDataException("Invalid formation pair.");
        }

        internal static void WritePair(BinaryWriter w, int epoch, long sequence, Directive first, Directive second)
        {
            ValidatePair(epoch, sequence, first, second);
            WriteCommand(w, epoch, sequence, new Directive((Maneuver)MarchPair, first.Unit, first.X, first.Y,
                second.Unit, first.Flags, second.X, second.Y));
        }

        internal static (int Epoch, long Sequence, Directive Order, Directive? Next) ReadCommand(BinaryReader r)
        {
            int epoch = r.ReadInt32();
            long sequence = r.ReadInt64();
            var d = DirectiveCodec.Read(r);
            if ((byte)d.Action != MarchPair) return (epoch, sequence, d, null);
            var first = new Directive(Maneuver.March, d.Unit, d.X, d.Y, flags:d.Flags);
            var second = new Directive(Maneuver.March, d.Heading, d.X2, d.Y2, flags:d.Flags);
            ValidatePair(epoch, sequence, first, second);
            return (epoch, sequence, first, second);
        }

        internal static void WriteReport(BinaryWriter w, int epoch, long revision, DuelView view,
            BattleEvent[] events, long through, (long Sequence, RidgeOrderResult Result)[] outcomes,
            SightingRows? sightings = null, long source = 0)
        {
            if (outcomes.Length > DuelOrders.OutcomeLimit) throw new InvalidDataException();
            if (view.Layout.WorldScale && view.Layout.Scale.PhysicalRevision != RidgeScale.Default.PhysicalRevision)
                throw new InvalidDataException("This match does not use the negotiated physical catalogue.");
            w.Write(Report);
            w.Write(epoch);
            w.Write(revision);
            w.Write(through);
            w.Write(outcomes.Length);
            DuelWire.WriteView(w, view, -1, events);
            // The filtered roster defines the order and length. No hidden
            // actor or index from the authoritative roster crosses this link.
            if (sightings != null) sightings.Write(w, epoch, source, view);
            else
            {
                Span<byte> mark = stackalloc byte[MarkBytes];
                foreach (var actor in view.Contacts)
                    if (!view.Reports(actor))
                    {
                        WriteMark(mark, view, actor);
                        w.Write(mark);
                    }
            }
            foreach (var (sequence, result) in outcomes)
            {
                if (result.Seat != view.Seat) throw new InvalidDataException();
                w.Write(sequence);
                w.Write(result.Tick);
                w.Write(result.Unit);
                w.Write((byte)result.Stage);
                w.Write((byte)result.Reason);
                w.Write(result.Ticket);
                w.Write(result.Alloy);
                w.Write(result.Rare);
                w.Write(result.Actor);
                w.Write(result.Pending);
            }
        }

        private const int MarkBytes = sizeof(long) + 2 * sizeof(int);

        private static void WriteMark(Span<byte> mark, DuelView view, Contact actor)
        {
            ValidateSighting(view,actor);
            BinaryPrimitives.WriteInt64LittleEndian(mark, actor.Sighting);
            BinaryPrimitives.WriteInt32LittleEndian(mark.Slice(sizeof(long)), actor.SeenFrom);
            BinaryPrimitives.WriteInt32LittleEndian(mark.Slice(sizeof(long) + sizeof(int)), actor.SeenAfter);
        }

        // A single connection's pump owns this projection and its pooled
        // buffers. Offsets name positions in the compact private selection,
        // never slots in the world. The existing report stream consumes the
        // exact written prefix before any subsequent generation can edit it.
        internal sealed class SightingRows : IBufferWriter<byte>, IDisposable
        {
            private readonly ArrayPool<byte> pool;
            private byte[]? bytes;
            private int[]? offsets;
            private int position, length, size, session, viewer = -1, tick, serial;
            private long generation;
            private DuelView.ContactRows? previous;
            private Audience audience;
            private bool disposed, producing;
            internal int Visited { get; private set; }
            internal bool Dense { get; private set; }

            internal SightingRows(ArrayPool<byte>? pool = null) => this.pool = pool ?? ArrayPool<byte>.Shared;

            Memory<byte> IBufferWriter<byte>.GetMemory(int sizeHint) => Reserve(sizeHint);
            Span<byte> IBufferWriter<byte>.GetSpan(int sizeHint) => Reserve(sizeHint).Span;
            private Memory<byte> Reserve(int hint)
            {
                if (!producing || hint < 0 || Math.Max(1,hint) > size - position || bytes == null)
                    throw new InvalidDataException("Sighting buffer outside its reservation.");
                return bytes.AsMemory(position, size - position);
            }

            void IBufferWriter<byte>.Advance(int count)
            {
                if (!producing || (uint)count > size - position) throw new InvalidDataException("Sighting buffer overflow.");
                position += count;
            }

            private static void Put(IBufferWriter<byte> target, DuelView view, Contact actor)
            {
                WriteMark(target.GetSpan(MarkBytes), view, actor);
                target.Advance(MarkBytes);
            }

            private void Release()
            {
                if (bytes != null) pool.Return(bytes, clearArray:true);
                if (offsets != null) ArrayPool<int>.Shared.Return(offsets, clearArray:true);
                bytes = null;
                offsets = null;
                previous = null;
                size = position = length = 0;
            }

            private void Rebuild(DuelView view)
            {
                var rows = view.Units;
                if (rows.Length > MaxReport / MarkBytes) throw new InvalidDataException("Sighting count overflow.");
                Release();
                Dense = true;
                Visited = rows.Length;
                if (rows.Length == 0) return;
                size = rows.Length * MarkBytes;
                for (int i = 0; i < rows.Length; i++)
                {
                    var actor = rows[i];
                    if (view.Reports(actor)) continue;
                    offsets ??= ArrayPool<int>.Shared.Rent(rows.Length);
                    bytes ??= pool.Rent(size);
                    offsets[i] = position;
                    Put(this, view, actor);
                }
                length = position;
            }

            private bool Patch(DuelView view)
            {
                var rows = view.Units;
                if (previous == null || rows.Length != previous.Length) return false;
                var changes = rows.ChangesFrom(previous);
                if (changes.Dense) return false;
                Dense = false;
                Visited = changes.Affected;
                foreach (var range in changes)
                    for (int i = range.Start; i < range.End; i++)
                    {
                        var actor = rows[i];
                        if (actor.Id != previous[i].Id || actor.Seat != previous[i].Seat) return false;
                        if (view.Reports(actor)) continue;
                        position = offsets![i];
                        Put(this, view, actor);
                    }
                return true;
            }

            internal void Write(BinaryWriter output, int epoch, long source, DuelView view)
            {
                if (disposed) throw new ObjectDisposedException(nameof(SightingRows));
                if (producing || epoch <= 0 || source <= generation || view.PublicAudience || viewer != -1 &&
                    (session != epoch || viewer != view.Seat || view.Tick < tick || view.EventSerial < serial))
                    throw new InvalidDataException("Stale or foreign sighting projection.");
                try
                {
                    producing = true;
                    if (source != generation + 1 || audience.Changed(view) || !Patch(view)) Rebuild(view);
                    producing = false;
                    if (length != 0) output.Write(bytes!, 0, length);
                    previous = view.Units;
                    generation = source;
                    session = epoch;
                    viewer = view.Seat;
                    tick = view.Tick;
                    serial = view.EventSerial;
                    audience = new Audience(view);
                }
                catch
                {
                    producing = false;
                    Release();
                    throw;
                }
            }

            public void Dispose()
            {
                Release();
                disposed = true;
            }
        }

        private static void ValidateSighting(DuelView view,Contact actor)
        {
            if (actor.Sighting <= 0 || (uint)actor.SeenFrom > view.Tick || (uint)actor.SeenAfter > view.EventSerial)
                throw new InvalidDataException("Invalid rival sighting.");
        }

        // Independent anchors also supply the next sparse change budget.
        internal static MemoryStream Pack(MemoryStream body, MemoryStream encoded)
        {
            if (body.Length > MaxReport) throw new InvalidDataException();
            encoded.SetLength(0);
            using var w = new BinaryWriter(encoded, System.Text.Encoding.UTF8, true);
            w.Write(Gzip);
            w.Write((int)body.Length);
            w.Write(0);
            using (var zip = new GZipStream(encoded, CompressionLevel.Fastest, true))
                body.WriteTo(zip);
            if (encoded.Length >= body.Length) return body;
            encoded.Position = 1 + sizeof(int);
            w.Write((int)encoded.Length - 1 - 2 * sizeof(int));
            return encoded;
        }

        // An audience cut must be independently decodable even if the
        // receiver missed the last replaceable delta. Keep only grant values,
        // never a second roster, in the writer's delivery cursor.
        internal readonly struct Audience
        {
            private readonly int active, sight, control, retired;
            internal Audience(DuelView view)
            {
                active = view.ActiveMask;
                sight = view.SightMask;
                control = view.ControlMask;
                retired = view.EffectsThrough;
            }
            internal bool Changed(DuelView view) => active != view.ActiveMask || sight != view.SightMask ||
                control != view.ControlMask || retired != view.EffectsThrough;
        }

        internal sealed class Receiver
        {
            internal int Epoch { get; private set; }
            internal long Revision { get; private set; }
            private long received;
            private readonly ReportHistory history;
            private readonly bool updates;

            internal Receiver(ReportPolicy? policy = null)
            {
                history = new ReportHistory(policy);
                updates = (policy ?? ReportPolicy.Standard).Percent != 0;
            }
            // A delta may name older encoded bytes. Its private baseline must
            // still be this receiver's latest publication, including after a
            // miss. Seat and active mask alone cannot rule out a clock rewind.
            private int viewer = -1;
            private Audience audience;
            private DuelView? published;
            private bool CurrentAudience(DuelView? previous) =>
                previous != null && ReferenceEquals(previous, published) &&
                previous.Seat == viewer && !audience.Changed(previous);
            internal long Acknowledge => history.Find(Revision) == null ? 0 : Revision;

            internal DuelView? Update(BinaryReader r, DuelView? previous)
            {
                if (!updates || !CurrentAudience(previous)) throw new InvalidDataException();
                var raw = ReportChanges.Apply(r,Epoch,viewer,Revision,history,out long next);
                if (raw == null) { history.Clear(); return null; }
                using var body = new BinaryReader(new MemoryStream(raw,false));
                if (body.ReadByte()!=Report) throw new InvalidDataException();
                var view = Read(body,previous,out _,true,next);
                history.Retain(Revision,raw.Length,raw);
                return view;
            }

            internal DuelView Unpack(BinaryReader r, DuelView? previous,
                out (long Sequence, RidgeOrderResult Result)[] outcomes)
            {
                int size = r.ReadInt32(), packed = r.ReadInt32();
                if (size <= 0 || size > MaxReport || packed <= 0 || packed >= size)
                    throw new InvalidDataException();
                byte[] payload = r.ReadBytes(packed);
                if (payload.Length != packed) throw new EndOfStreamException();
                using var input = new MemoryStream(payload, false);
                using var zip = new GZipStream(input, CompressionMode.Decompress);
                byte[] raw = history.Take(size);
                int at = 0;
                while (at < size)
                {
                    int count = zip.Read(raw, at, size - at);
                    if (count == 0) throw new InvalidDataException();
                    at += count;
                }
                if (zip.ReadByte() != -1) throw new InvalidDataException();
                using var body = new BinaryReader(new MemoryStream(raw, false));
                if (body.ReadByte() != Report) throw new InvalidDataException();
                var report = Read(body, previous, out outcomes, true);
                if (updates) history.Retain(Revision,raw.Length,raw);
                return report;
            }

            // Read after the Report byte. A missing replaceable snapshot is
            // harmless. Check both reliable cursors before publishing any data.
            internal DuelView Read(BinaryReader r, DuelView? previous,
                out (long Sequence, RidgeOrderResult Result)[] outcomes, bool bounded = false, long delta = 0)
            {
                int epoch = r.ReadInt32();
                long revision = r.ReadInt64(), through = r.ReadInt64();
                int count = r.ReadInt32();
                if (epoch <= 0 || (Epoch == 0 ? previous != null : epoch != Epoch || !CurrentAudience(previous)) ||
                    revision <= Revision ||
                    (uint)count > DuelOrders.OutcomeLimit || through < count || through - count != received)
                    throw new InvalidDataException();
                if (r.ReadByte() != DuelWire.Playing) throw new InvalidDataException();
                DuelView view = DuelWire.ReadView(r, previous);
                foreach (var actor in view.Units)
                    if (!view.Reports(actor))
                    {
                        actor.Sighting = r.ReadInt64();
                        actor.SeenFrom = r.ReadInt32();
                        actor.SeenAfter = r.ReadInt32();
                        ValidateSighting(view,actor);
                    }
                outcomes = count == 0 ? Array.Empty<(long, RidgeOrderResult)>() :
                    new (long, RidgeOrderResult)[count];
                for (int i = 0; i < count; ++i)
                {
                    long sequence = r.ReadInt64();
                    int tick = r.ReadInt32(), unit = r.ReadInt32();
                    var stage = (RidgeOrderStage)r.ReadByte();
                    var reason = (RidgeReason)r.ReadByte();
                    var job = new Job { Id = r.ReadInt32(), Alloy = r.ReadInt32(), Rare = r.ReadInt32() };
                    int actor = r.ReadInt32(), pending = r.ReadInt32();
                    if (sequence < 0 || stage > RidgeOrderStage.Destroyed || tick < 0 || tick > view.Tick ||
                        reason > RidgeReason.Occupied || job.Id < 0 || job.Alloy < 0 || job.Rare < 0 ||
                        actor < 0 || pending < 0 || sequence == 0 && job.Id == 0 && reason != RidgeReason.QueueEnded)
                        throw new InvalidDataException();
                    outcomes[i] = (sequence, new RidgeOrderResult(tick, view.Seat, unit, stage,
                        reason, job, actor, pending));
                }
                if (bounded && r.BaseStream.Position != r.BaseStream.Length) throw new InvalidDataException();
                bool cut = published != null && audience.Changed(view);
                if (delta != 0 && (cut || revision != delta || count != 0 || view.Winner != -1 || view.Events.Length != 0))
                    throw new InvalidDataException();
                if (viewer != -1 && viewer != view.Seat) throw new InvalidDataException();
                if (!bounded || cut) history.Clear();
                viewer = view.Seat;
                audience = new Audience(view);
                published = view;
                Epoch = epoch;
                Revision = revision;
                received = through;
                return view;
            }
        }
    }
}
