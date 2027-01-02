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
        private const int OutcomeBytes = sizeof(long) + 7*sizeof(int) + 2*sizeof(byte);
        // This fixed-width identity is public. It excludes presentation fits
        // and is sent once at admission, never with individual frames.
        private static readonly byte[] Physical = System.Text.Encoding.ASCII.GetBytes(RidgeScale.Default.PhysicalRevision);
        internal static readonly int CapabilityBytes = 6 * sizeof(int) + 3 * sizeof(byte) + Physical.Length;
        // The declared output and source are both bounded before allocation.
        // Reserve an envelope for rules, geography, roster and ordered events
        // plus a full directive queue for every legal mobile. Additional
        // report slots for buildings and reserved rows never own a queue.
        internal const int MaxReport = 1024 * 1024 + RidgeCapacity.Wire.Contacts * 4096 +
            RidgeCapacity.Walkers * DirectiveCodec.QueueLimit * DirectiveCodec.Size;
        internal const int MaxSiteRows = (MaxReport-sizeof(int))/RidgeCapacity.Wire.SiteBytes;

        internal static void WriteCapabilities(BinaryWriter w, bool gzip = false, ReportPolicy? policy = null)
        {
            w.Write(RidgeCapacity.Default.Version);
            w.Write(RidgeCapacity.Mobile);
            w.Write(RidgeCapacity.Sites);
            w.Write(RidgeCapacity.Wire.Orders);
            w.Write(RidgeCapacity.Participants);
            // A public plan can encode identical fields on peers which
            // derive different terrain, resource locations or initial sites.
            w.Write(RidgeMap.Version);
            w.Write(gzip ? Changes : Report);
            policy ??= ReportPolicy.Standard;
            w.Write(checked((byte)policy.Depth));
            w.Write(checked((byte)policy.Percent));
            w.Write(Physical);
        }

        internal static bool Compatible(BinaryReader r, out bool gzip, out ReportPolicy policy)
        {
            int version = r.ReadInt32(), mobile = r.ReadInt32(), sites = r.ReadInt32(), maximum = r.ReadInt32();
            int participants = r.ReadInt32(), survey = r.ReadInt32();
            byte mode = r.ReadByte();
            gzip = mode == Changes;
            int depth = r.ReadByte(), percent = r.ReadByte();
            bool valid = ReportPolicy.Valid(depth, percent);
            policy = valid ? new ReportPolicy(depth, percent) : ReportPolicy.Standard;
            bool physical = true;
            foreach (byte expected in Physical) physical &= r.ReadByte() == expected;
            if (participants != RidgeCapacity.Participants) return false;
            if (survey != RidgeMap.Version) return false;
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
            d.Action == Maneuver.March && d.Heading == 0 && (d.Flags & (OrderFlags.Append | OrderFlags.Exact | OrderFlags.Via)) == 0 &&
            DirectiveCodec.RidgeFrame(d, false);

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

        // Positive sequences answer submitted directives. Zero carries a
        // later job transition or the end of a queued leg. In particular,
        // a decision cannot deploy an actor or settle a reservation.
        private static bool ValidOutcome(long sequence, in RidgeOrderResult result, DuelView view)
        {
            int lastId = view.ActorIdLimit;
            if (result.Seat != view.Seat || sequence < 0 || result.Tick < 0 || result.Tick > view.Tick ||
                result.Reason > RidgeReason.Occupied && result.Reason != RidgeReason.SearchIncomplete || result.Ticket < 0 || result.Alloy < 0 || result.Rare < 0 ||
                (result.Actor != 0 && !ActorId.TryCreate(result.Actor,lastId,out _)) || result.Pending < 0) return false;
            bool actorOrder = ActorId.TryCreate(result.Unit,lastId,out _);
            if (result.Reason == RidgeReason.SearchIncomplete &&
                (!actorOrder || sequence <= 0 || result.Stage != RidgeOrderStage.Refused ||
                 result.Alloy != 0 || result.Rare != 0)) return false;
            if (sequence > 0)
            {
                if (result.Actor != 0 || result.Reason == RidgeReason.QueueEnded ||
                    result.Stage is not (RidgeOrderStage.Refused or RidgeOrderStage.Accepted or
                        RidgeOrderStage.Queued or RidgeOrderStage.Reserved)) return false;
                if (result.Stage == RidgeOrderStage.Queued)
                    return actorOrder && result.Ticket == 0 && result.Pending > 0 &&
                        result.Pending <= DirectiveCodec.QueueLimit;
                if (result.Stage == RidgeOrderStage.Refused)
                    return result.Ticket == 0 && result.Pending == 0;
                // Ordinary replies echo the request field, including a
                // non-actor selector or the invalid ID of a refused order.
                if (result.Stage != RidgeOrderStage.Reserved && result.Ticket == 0)
                    return result.Pending == 0;
                if (!actorOrder) return false;
                if (result.Ticket == 0) return result.Pending == 0; // Placement escrow.
                if (result.Stage == RidgeOrderStage.Reserved && result.Pending == 0) return false;
            }
            else if (!actorOrder) return false;
            if (result.Ticket == 0)
                return result.Stage == RidgeOrderStage.Refused && result.Reason == RidgeReason.QueueEnded &&
                    result.Actor == 0 && result.Alloy == 0 && result.Rare == 0 && result.Pending == 0;
            // These are historical counts. Paid claims survive lower live
            // settings, and their actors can be gone by the next publication.
            int paidLimit = RidgeCapacity.MobilePerSeat(view.SeatCount, view.Layout.Scale.Profile, 0);
            if (result.Pending > paidLimit) return false;
            if (sequence > 0) return true;
            if (result.Stage == RidgeOrderStage.Blocked)
                return result.Reason == RidgeReason.Returning && result.Actor == 0 && result.Pending > 0;
            if (result.Reason != RidgeReason.None) return false;
            return result.Stage switch
            {
                RidgeOrderStage.Reserved => result.Actor == 0 && result.Pending > 0,
                RidgeOrderStage.Destroyed => result.Actor == 0 && result.Pending == 0,
                RidgeOrderStage.Completed => result.Actor > 0 && result.Actor != result.Unit,
                RidgeOrderStage.Cancelled => result.Actor != result.Unit, // A returned donor retains its actor ID.
                _ => false
            };
        }

        internal static void WriteReport(BinaryWriter w, int epoch, long revision, DuelView view,
            BattleEvent[] events, long through, (long Sequence, RidgeOrderResult Result)[] outcomes)
        {
            if (outcomes.Length > DuelOrders.OutcomeLimit) throw new InvalidDataException();
            if (view.Layout.Scale.PhysicalRevision != RidgeScale.Default.PhysicalRevision)
                throw new InvalidDataException("This match does not use the negotiated physical catalogue.");
            w.Write(Report);
            w.Write(epoch);
            w.Write(revision);
            w.Write(through);
            w.Write(outcomes.Length);
            DuelWire.WriteView(w, view, -1, events);
            // The filtered roster defines the order and length. No hidden
            // actor or index from the authoritative roster crosses this link.
            WriteRows(w,view,Section.Sighting);
            foreach (var (sequence, result) in outcomes)
            {
                if (!ValidOutcome(sequence, result, view)) throw new InvalidDataException("Invalid order outcome.");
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

        private const int MarkBytes = sizeof(long) + sizeof(int) + sizeof(long);
        private const int MarkPrefix = MarkBytes - sizeof(long);

        private static void WriteMark(Span<byte> mark, DuelView view, Contact actor)
        {
            ValidateSighting(view,actor);
            BinaryPrimitives.WriteInt64LittleEndian(mark, actor.Sighting);
            BinaryPrimitives.WriteInt32LittleEndian(mark.Slice(sizeof(long)), actor.SeenFrom);
            BinaryPrimitives.WriteInt64LittleEndian(mark.Slice(MarkPrefix), actor.SeenAfter);
        }

        internal enum Section { Contact, Roster, Detail, Sighting }

        // The independent codec and the incremental sender use the same
        // section order, validation, redaction and per-contact encoding.
        internal static void WriteRows(BinaryWriter writer,DuelView view,Section section)
        {
            if(writer.BaseStream is ReportBody body) body.Rows(view,section);
            else foreach(var actor in view.Contacts) WriteRow(writer,view,section,actor);
        }

        private static void WriteRow(BinaryWriter writer,DuelView view,Section section,Contact actor)
        {
            switch(section)
            {
                case Section.Contact: DuelWire.WriteContact(writer,view,actor); break;
                case Section.Roster: DuelWire.WriteMember(writer,view,actor); break;
                case Section.Detail: DuelWire.WriteActorOperations(writer,view,actor); break;
                case Section.Sighting:
                    if(view.Reports(actor)) break;
                    if(writer.BaseStream is IBufferWriter<byte> target)
                    {
                        WriteMark(target.GetSpan(MarkBytes),view,actor);
                        target.Advance(MarkBytes);
                    }
                    else
                    {
                        Span<byte> mark=stackalloc byte[MarkBytes];
                        WriteMark(mark,view,actor);
                        writer.Write(mark);
                    }
                    break;
                default: throw new InvalidDataException();
            }
        }

        // One connection, one writer. The immutable page directory follows
        // the exact wire order. Metadata between contact blocks is encoded
        // once. A linked block borrows untouched pages and copies clean rows
        // only inside a modified page. History entries pin the same pages.
        internal sealed class ReportBody : Stream, IBufferWriter<byte>
        {
            private const int Width=sizeof(ulong)*8;
            private readonly ArrayPool<byte> pool;
            private readonly BinaryWriter writer;
            private ReportImage? current, staging;
            private ReportImage.Part? part;
            private DuelView.ContactRows? previous;
            private RidgeConfig? rules;
            private Audience audience;
            private ulong[]? dirty;
            private long generation, published, serial;
            private int session, viewer=-1, tick, speed, pages, capacity;
            private bool solo, disposed;
            internal DuelWire.SiteLedger? Sites { get; set; }
            internal int Visited { get; private set; }
            internal int EncodedBytes { get; private set; }
            internal int SharedBytes { get; private set; }
            internal int CopiedBytes { get; private set; }
            internal bool Dense { get; private set; }

            internal ReportBody(ArrayPool<byte>? pool=null)
            {
                this.pool=pool??ArrayPool<byte>.Shared;
                writer=new BinaryWriter(this,System.Text.Encoding.UTF8,true);
            }

            private bool Link(DuelView view,long source)
            {
                var rows=view.Units;
                if(source==0 || source!=generation+1 || previous==null || current==null ||
                    audience.Changed(view) || rules!=view.Config ||
                    solo!=view.Solo || previous.Length!=rows.Length) return false;
                var changes=rows.ChangesFrom(previous);
                if(changes.Dense) return false;
                if(changes.Affected!=0)
                {
                    dirty=ArrayPool<ulong>.Shared.Rent(pages);
                    dirty.AsSpan(0,pages).Clear();
                    foreach(var range in changes)
                        for(int i=range.Start;i<range.End;i++)
                        {
                            var actor=rows[i];
                            var old=previous[i];
                            // Reassignment or rekey can also change ownership,
                            // the site ledger and the private sighting shape.
                            if(actor.Id!=old.Id || actor.Seat!=old.Seat || actor.Kind!=old.Kind)
                                return false;
                            dirty[i/Width]|=1UL<<(i%Width);
                        }
                }
                return true;
            }

            internal ReportImage Build(int epoch,long revision,DuelView view,BattleEvent[] events,
                long through,(long Sequence,RidgeOrderResult Result)[] outcomes,long source)
            {
                if(disposed) throw new ObjectDisposedException(nameof(ReportBody));
                if(staging!=null || epoch<=0 || revision<=published || view.IsAllSeatsObserver ||
                    source<0 || (source!=0 || generation!=0) && source<=generation ||
                    viewer!=-1 && (epoch!=session || viewer!=view.Seat ||
                        view.GuardSpeedMmPerSecond!=speed || view.Tick<tick || view.EventSerial<serial))
                    throw new InvalidDataException("Stale or foreign report body.");
                try
                {
                    pages=(view.Units.Length+Width-1)/Width;
                    Dense=!Link(view,source);
                    if(Dense) Sites=null;
                    Visited=EncodedBytes=SharedBytes=CopiedBytes=0;
                    int pieces=checked(((int)Section.Sighting+1)*(pages+1)+1);
                    staging=new ReportImage(pieces);
                    Open(0);
                    WriteReport(writer,epoch,revision,view,events,through,outcomes);
                    ClosePart();
                    if(staging.Count!=pieces) throw new InvalidDataException("Incomplete private report.");
                    current?.Release();
                    current=staging;
                    staging=null;
                    generation=source;
                    published=revision;
                    session=epoch;
                    viewer=view.Seat;
                    tick=view.Tick;
                    serial=view.EventSerial;
                    audience=new Audience(view);
                    previous=source==0 ? null : view.Units;
                    rules=view.Config;
                    speed=view.GuardSpeedMmPerSecond;
                    solo=view.Solo;
                    return current;
                }
                catch
                {
                    // No partially overwritten directory can serve a retry.
                    staging?.Release();
                    staging=null;
                    part=null;
                    ResetBasis();
                    throw;
                }
                finally
                {
                    if(dirty!=null) ArrayPool<ulong>.Shared.Return(dirty,true);
                    dirty=null;
                }
            }

            private void Open(int rows)
            {
                part=new ReportImage.Part(pool,rows);
                staging!.Add(part);
            }

            private void ClosePart()
            {
                staging!.ClosePart();
                part=null;
                capacity=0;
            }

            internal void Rows(DuelView view,Section section)
            {
                ClosePart();
                var image=staging!;
                if(image.Count!=(int)section*(pages+1)+1) throw new InvalidDataException("Out of order wire section.");
                for(int page=0;page<pages;page++)
                {
                    ulong bits=Dense ? ulong.MaxValue : dirty?[page]??0;
                    var old=Dense ? null : current!.At(image.Count);
                    if(bits==0)
                    {
                        SharedBytes+=old!.Length;
                        image.Add(old!.Retain());
                        image.ClosePart();
                        continue;
                    }
                    int start=page*Width, rows=Math.Min(Width,view.Units.Length-start);
                    Open(rows);
                    for(int k=0;k<rows;k++)
                    {
                        if((bits&(1UL<<k))!=0)
                        {
                            // Count actual actors once, at the first of the
                            // four sections, and bytes across every section.
                            if(section==Section.Contact) Visited++;
                            WriteRow(writer,view,section,view.Units[start+k]);
                        }
                        else
                        {
                            var bytes=old!.Row(k);
                            Write(bytes);
                            CopiedBytes+=bytes.Length;
                            EncodedBytes-=bytes.Length;
                        }
                        part!.EndRow(k);
                    }
                    ClosePart();
                }
                Open(0);
            }

            private void ResetBasis()
            {
                current?.Release();
                current=null;
                previous=null;
                rules=null;
                Sites=null;
            }

            public Memory<byte> GetMemory(int sizeHint=0)
            {
                if(part==null || staging==null) throw new InvalidDataException("No open report.");
                var memory=part.Reserve(sizeHint,MaxReport-staging.Length);
                capacity=memory.Length;
                return memory;
            }

            public Span<byte> GetSpan(int sizeHint=0) => GetMemory(sizeHint).Span;
            public void Advance(int count)
            {
                if(part==null || (uint)count>capacity) throw new InvalidDataException("Report overflow.");
                part.Advance(count);
                EncodedBytes+=count;
                capacity=0;
            }

            public override void Write(byte[] buffer,int offset,int count) => Write(buffer.AsSpan(offset,count));
            public override void Write(ReadOnlySpan<byte> buffer)
            {
                if(buffer.IsEmpty) return;
                buffer.CopyTo(GetSpan(buffer.Length));
                Advance(buffer.Length);
            }

            public override void WriteByte(byte value)
            {
                GetSpan(1)[0]=value;
                Advance(1);
            }

            public override bool CanRead => false;
            public override bool CanSeek => false;
            public override bool CanWrite => !disposed;
            public override long Length => throw new NotSupportedException();
            public override long Position { get=>throw new NotSupportedException(); set=>throw new NotSupportedException(); }
            public override void Flush() { }
            public override int Read(byte[] buffer,int offset,int count) => throw new NotSupportedException();
            public override long Seek(long offset,SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();

            protected override void Dispose(bool disposing)
            {
                if(disposing && !disposed)
                {
                    disposed=true;
                    writer.Dispose();
                    ResetBasis();
                }
                base.Dispose(disposing);
            }
        }

        private static void ValidateSighting(DuelView view,Contact actor)
        {
            if (actor.Sighting <= 0 || (uint)actor.SeenFrom > view.Tick ||
                actor.SeenAfter < 0 || actor.SeenAfter > view.EventSerial)
                throw new InvalidDataException("Invalid rival sighting.");
        }

        // Independent anchors also supply the next sparse change budget.
        internal static MemoryStream Pack(MemoryStream body, MemoryStream encoded) =>
            Pack(null,body,encoded) ? encoded : body;

        internal static bool Pack(ReportImage body, MemoryStream encoded) => Pack(body,null,encoded);

        private static bool Pack(ReportImage? body,MemoryStream? raw,MemoryStream encoded)
        {
            long length=body!=null ? body.Length : raw!.Length;
            if (length > MaxReport) throw new InvalidDataException();
            encoded.SetLength(0);
            using var w = new BinaryWriter(encoded, System.Text.Encoding.UTF8, true);
            w.Write(Gzip);
            w.Write((int)length);
            w.Write(0);
            using (var zip = new GZipStream(encoded, CompressionLevel.Fastest, true))
            {
                if(body!=null) body.WriteTo(zip);
                else raw!.WriteTo(zip);
            }
            if (encoded.Length >= length) return false;
            encoded.Position = 1 + sizeof(int);
            w.Write((int)encoded.Length - 1 - 2 * sizeof(int));
            return true;
        }

        // An audience cut must be independently decodable even if the
        // receiver missed the last replaceable delta. Keep only grant values,
        // never a second roster, in the writer's delivery cursor.
        internal readonly struct Audience
        {
            private readonly int active, sight, control;
            private readonly long retired;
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

        internal sealed class Receiver : IDisposable
        {
            internal int Epoch { get; private set; }
            internal long Revision { get; private set; }
            private long received;
            private readonly ReportHistory history;
            private readonly bool updates;

            private readonly ArrayPool<byte> payloads;
            private RidgeMap? openingSurvey;
            private readonly DuelLink.FrameDeadline? deadline;
            internal Receiver(ReportPolicy? policy = null,ArrayPool<byte>? payloads=null,RidgeMap? preparedSurvey=null,
                DuelLink.FrameDeadline? deadline=null)
            {
                this.deadline=deadline;
                openingSurvey=preparedSurvey?.Survey;
                this.payloads=payloads??ArrayPool<byte>.Shared;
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
            public void Dispose()
            {
                openingSurvey=null;
                history.Clear();
            }

            internal DuelView? Update(BinaryReader r, DuelView? previous)
            {
                if (!updates || !CurrentAudience(previous)) throw new InvalidDataException();
                var raw = ReportChanges.Apply(r,Epoch,viewer,Revision,history,out long next);
                if (raw == null) { history.Clear(); return null; }
                return Decode(raw,previous,out _,next);
            }

            internal DuelView Unpack(BinaryReader r, DuelView? previous,
                out (long Sequence, RidgeOrderResult Result)[] outcomes)
            {
                int size = r.ReadInt32(), packed = r.ReadInt32();
                if (size <= 0 || size > MaxReport || packed <= 0 || packed >= size)
                    throw new InvalidDataException();
                // Only the compressed envelope is borrowed. The decoded
                // image can outlive this call as a delayed reference.
                var payload=payloads.Rent(packed);
                byte[] raw;
                try
                {
                    Fill(r.BaseStream,payload,packed,true);
                    using var input=new MemoryStream(payload,0,packed,false);
                    using var zip=new GZipStream(input,CompressionMode.Decompress);
                    raw=history.Take(size);
                    try
                    {
                        Fill(zip,raw,size);
                        if(zip.ReadByte()!=-1) throw new InvalidDataException();
                    }
                    catch
                    {
                        history.Discard(raw);
                        throw;
                    }
                }
                finally { payloads.Return(payload,clearArray:true); }
                return Decode(raw,previous,out outcomes,0);
            }

            private static void Fill(Stream source,byte[] target,int size,bool envelope=false)
            {
                for(int at=0;at<size;)
                {
                    int count=source.Read(target,at,size-at);
                    if(count==0 && envelope) throw new EndOfStreamException();
                    if(count==0) throw new InvalidDataException("Short compressed report.");
                    at+=count;
                }
            }

            private DuelView Decode(byte[] raw,DuelView? previous,
                out (long Sequence,RidgeOrderResult Result)[] outcomes,long next)
            {
                try
                {
                    using var body=new BinaryReader(new MemoryStream(raw,false));
                    if(body.ReadByte()!=Report) throw new InvalidDataException();
                    var report=Read(body,previous,out outcomes,true,next);
                    if(updates) history.Retain(Revision,raw.Length,raw);
                    else history.Discard(raw);
                    return report;
                }
                catch
                {
                    history.Discard(raw);
                    throw;
                }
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
                DuelView view = DuelWire.ReadView(r,previous,preparedSurvey:openingSurvey,deadline:deadline);
                foreach (var actor in view.Units)
                    if (!view.Reports(actor))
                    {
                        actor.Sighting = r.ReadInt64();
                        actor.SeenFrom = r.ReadInt32();
                        actor.SeenAfter = r.ReadInt64();
                        ValidateSighting(view,actor);
                    }
                // Only a full decoded envelope has an exact end. Check it
                // before allocating the declared outcome table. Raw socket
                // reports can be followed immediately by the next packet.
                if(bounded && checked((long)count*OutcomeBytes)!=r.BaseStream.Length-r.BaseStream.Position)
                    throw new InvalidDataException("Outcome length differs from the report.");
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
                    var result = new RidgeOrderResult(tick, view.Seat, unit, stage, reason, job, actor, pending);
                    if (!ValidOutcome(sequence, result, view)) throw new InvalidDataException("Invalid order outcome.");
                    outcomes[i] = (sequence, result);
                }
                if (bounded && r.BaseStream.Position != r.BaseStream.Length) throw new InvalidDataException();
                bool cut = published != null && audience.Changed(view);
                if (delta != 0 && (cut || revision != delta || count != 0 || view.Winner != -1 || view.Events.Length != 0))
                    throw new InvalidDataException();
                if (viewer != -1 && viewer != view.Seat) throw new InvalidDataException();
                // ReadView builds fresh rows, including private orders and jobs.
                // Freeze only after sighting stamps and the entire envelope pass.
                // No borrowed packet storage crosses this publication barrier.
                view.PublishDetached(ownsInspection:true);
                if (!bounded || cut) history.Clear();
                viewer = view.Seat;
                audience = new Audience(view);
                published = view;
                openingSurvey=null;
                Epoch = epoch;
                Revision = revision;
                received = through;
                return view;
            }
        }
    }
}
