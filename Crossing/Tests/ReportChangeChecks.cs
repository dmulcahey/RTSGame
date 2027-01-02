#nullable enable
using System;
using System.Buffers;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Crossing;

internal static partial class NetworkChecks
{
    internal static (Duel Game,DuelView First,DuelView Second) ReportCodecChecks()
    {
        SparseRoster();
        using var changes = new ReportChanges();
        var receiver = new DuelTransport.Receiver();
        var game = FrozenGame();
        var first = game.View(0);
        Require(game.Apply(0,new Directive(Maneuver.Reserve,0,20,10)), "change fixture");
        var second = game.View(0);
        byte[] Encode(DuelView view, long revision, long ack, bool replaceable = true)
        {
            using var data = new MemoryStream();
            using var gzip = new MemoryStream();
            using var writer = new BinaryWriter(data);
            DuelTransport.WriteReport(writer, 47, revision, view, view.Events.ToArray(), 0,
                Array.Empty<(long,RidgeOrderResult)>());
            var selected = changes.Select(data,gzip,47,view.Seat,revision,ack,replaceable);
            if (selected.GetBuffer()[0] == DuelTransport.Changes)
            {
                Require(gzip.Length == 0, "sparse change still compressed the discarded report");
                var full = DuelTransport.Pack(data,gzip);
                Require(selected.Length + DuelTransport.CommandBytes < full.Length,
                    "change exceeded independent cost in sparse control");
            }
            return selected.ToArray();
        }
        DuelView? Read(byte[] packet, DuelView? prior)
        {
            using var reader = new BinaryReader(new MemoryStream(packet,false));
            var result = reader.ReadByte() switch
            {
                DuelTransport.Gzip => receiver.Unpack(reader,prior,out _),
                DuelTransport.Changes => receiver.Update(reader,prior),
                _ => throw new InvalidDataException()
            };
            Require(reader.BaseStream.Position == packet.Length, "change left trailing data");
            return result;
        }

        var start = Encode(first,1,0);
        var prior = Read(start,null)!;
        var delta = Encode(second,2,receiver.Acknowledge);
        Require(start[0] == DuelTransport.Gzip && delta[0] == DuelTransport.Changes, "delta not selected");
        void Invalid(byte[] frame, DuelView? baseline = null)
        {
            long ack = receiver.Acknowledge;
            try { Read(frame,baseline ?? prior); }
            catch (Exception e) when (e is EndOfStreamException or InvalidDataException)
            {
                Require(receiver.Acknowledge == ack && prior.KeepAlloy == 0, "invalid delta advanced base");
                return;
            }
            throw new InvalidOperationException("accepted malformed change");
        }
        static byte[] Set(byte[] frame, int offset, int value)
        {
            var altered = (byte[])frame.Clone();
            BitConverter.GetBytes(value).CopyTo(altered,offset);
            return altered;
        }
        const int epoch = sizeof(byte), seat = epoch + sizeof(int), reference = seat + sizeof(int),
            distance = reference + sizeof(long), source = distance + sizeof(int), length = source + sizeof(int),
            bytes = length + sizeof(int),
            offset = bytes + sizeof(int), count = offset + sizeof(int), payload = count + sizeof(ushort);
        Invalid(delta[..^1]);
        Invalid(Set(delta,epoch,99));
        Invalid(Set(delta,seat,1));
        Invalid(Set(delta,reference,0));
        Invalid(Set(delta,distance,0));
        Invalid(Set(delta,distance,ReportPolicy.DefaultDepth+1));
        Invalid(Set(Set(delta,reference,-1),reference+sizeof(int),int.MaxValue));
        Invalid(Set(delta,source,DuelTransport.MaxReport+1));
        Invalid(Set(delta,source,BitConverter.ToInt32(delta,source)-1));
        Invalid(Set(delta,length,DuelTransport.MaxReport+1));
        Invalid(Set(delta,bytes,int.MaxValue));
        Invalid(Set(delta,offset,-1));
        Invalid(Set(delta,offset,int.MaxValue));
        Invalid(Set(delta,count,0));
        int next = payload + BitConverter.ToUInt16(delta,count);
        Require(next+sizeof(int)+sizeof(ushort) < delta.Length, "missing disjoint ranges");
        Invalid(Set(delta,next,BitConverter.ToInt32(delta,offset)));
        Invalid(Set(delta,bytes,delta.Length-offset-1));
        var updated = Read(delta,prior)!;
        Require(updated.KeepAlloy == 20 && updated.KeepRare == 10 && receiver.Acknowledge == 2 &&
            updated.Tick == prior.Tick && prior.KeepAlloy == 0, "paused delta wrong or mutable");
        // A newer publication must not be mistaken for the named reference.
        var delayed = Encode(first,3,1);
        Require(delayed[0] == DuelTransport.Changes && BitConverter.ToInt64(delayed,reference) == 1 &&
            BitConverter.ToInt32(delayed,distance) == 2, "late acknowledgement forced a full report");
        Invalid(delta,updated);                         // already published
        Invalid(Set(delayed,reference,2),updated);       // valid retained bytes, wrong absolute revision
        Invalid(delayed,prior);                         // valid byte reference, obsolete private report
        var current = Read(delayed,updated)!;
        Require(current.KeepAlloy == 0 && updated.KeepAlloy == 20 && receiver.Acknowledge == 3,
            "older reference published newer private fields");
        var noAck = Encode(second,4,0);
        Require(noAck[0] == DuelTransport.Gzip, "missing ack used for changes");
        // Drop the acknowledged report. The receiver must forget all bases,
        // including a previously usable one, until independent recovery.
        var lost = Encode(first,5,4);
        Require(lost[0] == DuelTransport.Changes && Read(lost,current) == null &&
            receiver.Acknowledge == 0 && receiver.Revision == 3, "missing predecessor was published");
        var stale = Encode(first,6,3);
        Require(stale[0] == DuelTransport.Changes && Read(stale,current) == null &&
            receiver.Acknowledge == 0 && receiver.Revision == 3, "history resurrected after miss");
        var recovered = Read(Encode(first,7,receiver.Acknowledge),current)!;
        Require(recovered.KeepAlloy == 0 && receiver.Acknowledge == 7, "full state failed to recover");
        Require(Encode(second,8,7,false)[0] == DuelTransport.Gzip, "reliable result depended on base");
        for (int i=1;i<=ReportPolicy.DefaultDepth;i++)
            Require(Encode(second,8+i,8)[0] == DuelTransport.Changes, "lost retained reference");
        Require(Encode(first,9+ReportPolicy.DefaultDepth,8)[0] == DuelTransport.Gzip,"expired ack reused");
        Require(Encode(first,Duel.Rate-1,0)[0] == DuelTransport.Gzip &&
            Encode(second,Duel.Rate,Duel.Rate-1)[0] == DuelTransport.Gzip, "periodic anchor missing");
        try
        {
            Encode(game.View(1),Duel.Rate+1,Duel.Rate);
            throw new InvalidOperationException("changed viewer reused a private encoder");
        }
        catch (InvalidDataException) { }
        ReferenceBounds(first,second);
        Console.WriteLine($"PASS full {start.Length}, changed {delta.Length} + ack {DuelTransport.CommandBytes}, " +
            $"delayed {delayed.Length}, skipped full compression, bounded references and recovery");

        ReportPolicyChecks(first);
        ReceiveBuffers();
        ResizedStorage(start,delta);
        return (game,first,second);
    }

    private static void ReportChangeChecks()
    {
        var (game,first,second)=ReportCodecChecks();
        using var listener = new TcpListener(IPAddress.Loopback,0);
        listener.Start(1);
        string token = Guid.NewGuid().ToString("N");
        using var link = new DuelLink("127.0.0.1", ((IPEndPoint)listener.LocalEndpoint).Port, token, Side.FarShore, true,
            preparedSurvey:first.Layout.Survey);
        Wait(listener.Pending,"change connection");
        using var peer = new DuelHost.Peer(listener.AcceptTcpClient());
        var invite = Encoding.ASCII.GetBytes(token);
        Wait(() => peer.CheckInvite(invite) == true, "change admission");
        Require(peer.Bind(game, 0), "change assignment");
        void Deliver(DuelView view, int revision)
        {
            Require(peer.Send(view),"change send");
            Wait(() => {
                Require(peer.Receive(game,0,out bool applied) && !applied && peer.ReceivedOrders == 0 && !peer.ReportDue,
                    "ack counted as order");
                return peer.Acknowledged == revision;
            }, "acknowledge private report");
            Require(link.Latest?.KeepAlloy == view.KeepAlloy && link.Latest?.Tick == view.Tick,
                "incorrect acknowledged state");
        }
        Deliver(first,1);
        Deliver(second,2);
        Wait(() => peer.SentChanges == 1, "loopback skipped change encoder");
        Require(link.Send(new Directive(Maneuver.Concede),out long sequence) && sequence == 1,
            "ack consumed a command");
        Wait(() => { Require(peer.Receive(game,0,out _),"change final input"); return peer.ReceivedOrders == 1; },
            "terminal order not admitted");
        Require(peer.Send(game.View(0)),"change final report");
        Wait(() => link.Closed,"change terminal");
        Require(link.Latest?.Winner == 1 && link.TryReadReceipt(out var receipt) && receipt.Sequence == sequence &&
            peer.SentChanges == 1, "standalone terminal receipt");
        Console.WriteLine("PASS private loopback delta, same-tick recovery, standalone result and terminal command");
        DelayedFrames();
    }

    private static void ReportPolicyChecks(DuelView first)
    {
        // Exercise both byte boundaries in a complete capability message.
        // A truncated byte should not be able to negotiate a different policy.
        var controls=new RidgeLocalSettings(new[] { "-batchmode" });
        var defaults=controls.Reports;
        Require(defaults.Depth==ReportPolicy.DefaultDepth && defaults.Percent==ReportPolicy.DefaultPercent,
            "Device and link defaults disagree");
        Require(!controls.TrySet("referenceFrames",0) && !controls.TrySet("patchPercent",ReportPolicy.FullPercent+1) &&
            controls.TrySet("referenceFrames",ReportPolicy.AnchorInterval) && controls.TrySet("patchPercent",0),
            "Device link ranges");
        var settings=controls.Reports;
        using var hello=new MemoryStream();
        using var writer=new BinaryWriter(hello);
        DuelTransport.WriteCapabilities(writer,true,settings);
        var bytes=hello.ToArray();
        using var input=new BinaryReader(hello);
        hello.Position=0;
        Require(DuelTransport.Compatible(input,out bool compressed,out var disabled) && compressed &&
            disabled.Percent==0 && disabled.Depth==ReportPolicy.AnchorInterval &&
            settings.Depth==disabled.Depth && bytes.Length==DuelTransport.CapabilityBytes,
            "Link negotiation changed a setting");
        const int retiredChanges=8;
        foreach (var (index, bad) in new[] { (-1,retiredChanges), (0,0), (0,ReportPolicy.AnchorInterval+1), (1,ReportPolicy.FullPercent+1) })
        {
            var malformed=(byte[])bytes.Clone();
            int policy=bytes.Length-Encoding.ASCII.GetByteCount(RidgeScale.Default.PhysicalRevision)-2;
            Require(bytes[policy-1]==DuelTransport.Changes && bytes[policy]==settings.Depth &&
                bytes[policy+1]==settings.Percent,"Wrong policy offset");
            malformed[policy+index]=(byte)bad;
            using var reader=new BinaryReader(new MemoryStream(malformed));
            Require(!DuelTransport.Compatible(reader,out _,out _),"Invalid report policy admitted");
        }
        using var encoder=new ReportChanges(disabled);
        var receiver=new DuelTransport.Receiver(disabled);
        using var raw=new MemoryStream();
        using var gzip=new MemoryStream();
        using var body=new BinaryWriter(raw);
        DuelView? previous=null;
        for (int i=1; i<=2; ++i)
        {
            raw.SetLength(0);
            DuelTransport.WriteReport(body,47,i,first,first.Events.ToArray(),0,Array.Empty<(long,RidgeOrderResult)>());
            var full=encoder.Select(raw,gzip,47,first.Seat,i,i-1,true);
            using var reader=new BinaryReader(new MemoryStream(full.ToArray()));
            Require(reader.ReadByte()==DuelTransport.Gzip,"Disabled policy sent a delta");
            previous=receiver.Unpack(reader,previous,out _);
            Require(receiver.Acknowledge==0 && previous.Tick==first.Tick,"Disabled references were retained");
        }
        controls.Reset();
        Require(controls.Reports.Depth==defaults.Depth && controls.Reports.Percent==defaults.Percent &&
            settings.Percent==0,"An active connection followed a device edit");
        Console.WriteLine("PASS link settings, negotiation bounds, independent reports and next-session reset");
    }

    private static void ReferenceBounds(DuelView first,DuelView second)
    {
        const int width = 16, slots = 3, budget = width*slots;
        var history = new ReportHistory(byteBudget:budget);
        for (int i=1;i<=slots;i++) history.Retain(i,width);
        var oldest = history.Find(1);
        Require(oldest?.Length == width && slots < ReportPolicy.DefaultDepth, "byte budget precondition");
        Array.Fill(oldest!,(byte)0x7F);
        var reused=history.Retain(slots+1,width);
        Require(ReferenceEquals(reused,oldest) && history.Find(1) == null &&
            history.RetainedBytes==budget && Array.TrueForAll(reused,value=>value==0),
            "added a reference over the byte budget or reused uncleared bytes");
        var displaced = history.Find(2);
        history.Retain(slots+2,width,new byte[width]);
        Require(displaced != null && !ReferenceEquals(history.Take(width),displaced), "spare exceeded the history byte budget");
        history.Retain(slots+3,width-1);
        Require(history.Find(slots+2)?.Length==width && history.Find(slots+3)?.Length==width-1 &&
            history.Find(3)==null,"mixed lengths exceeded the byte budget or lost a retained revision");
        try
        {
            history.Retain(slots+4,budget+1);
            throw new InvalidOperationException("oversized history admitted");
        }
        catch (InvalidDataException) { }
        Require(history.Find(slots+2)?.Length==width && history.Find(slots+3)?.Length==width-1 &&
            history.RetainedBytes+history.SpareBytes<=budget,"Oversized reference changed existing history");
        foreach(int invalid in new[]{0,-1,DuelTransport.MaxReport+1})
        {
            try
            {
                _=new ReportHistory(byteBudget:invalid);
                throw new InvalidOperationException("Invalid history budget accepted");
            }
            catch(ArgumentOutOfRangeException) { }
        }
        var ordinary=new ReportHistory();
        ordinary.Retain(1,budget+1);
        try
        {
            ordinary.Retain(2,DuelTransport.MaxReport+1);
            throw new InvalidOperationException("Oversized reference admitted by ordinary receiver");
        }
        catch(InvalidDataException) { }
        Require(ordinary.Find(1)?.Length==budget+1 && ordinary.Find(slots+2)==null &&
            history.Find(1)==null,"Reduced history budget or storage escaped its owner");
        ordinary.Clear();
        history.Clear();

        using var stream = new MemoryStream();
        var writer = new DuelHost.ViewWriter();
        Require(!writer.Acknowledge(-1) && !writer.Acknowledge(1) && writer.Acknowledge(0), "impossible ack");
        writer.Start(stream,true);
        void Send(DuelView view,long revision)
        {
            Require(writer.Send(view),"writer refused reset fixture");
            Wait(() => writer.Acknowledge(revision),"writer did not offer revision");
        }
        try
        {
            Send(first,1);
            Send(second,2);
            Require(writer.Acknowledge(1) && writer.Acknowledged == 2, "late ack rewound sender");
            Require(writer.Acknowledge(0) && writer.Acknowledge(2) && writer.Acknowledged == 0,
                "late ack cancelled full recovery");
            Send(first,3);
            Send(second,4);
        }
        finally { writer.Complete(); }
        Require(writer.SentFrames == 4 && writer.SentChanges == 2,"reset did not force one independent anchor");
        stream.Position=0;
        using var r = new BinaryReader(stream);
        var rx = new DuelTransport.Receiver();
        DuelView? prior = null;
        foreach (var tag in new[] { DuelTransport.Gzip, DuelTransport.Changes, DuelTransport.Gzip, DuelTransport.Changes })
        {
            Require(r.ReadByte() == tag, "unexpected reset packet");
            prior = tag == DuelTransport.Gzip ? rx.Unpack(r,prior,out _) : rx.Update(r,prior);
            Require(prior != null && prior.KeepAlloy == (tag == DuelTransport.Gzip ? first : second).KeepAlloy,
                "bad publication after reset");
        }
        Require(stream.Position == stream.Length && rx.Acknowledge == 4, "reset lost cursor");
    }

    private sealed class PacketPool : ArrayPool<byte>
    {
        private byte[]? buffer;
        internal int Active,Allocated,Returns;
        public override byte[] Rent(int minimumLength)
        {
            Require(Active==0,"overlapping envelope checkout");
            Active++;
            if(buffer==null || buffer.Length<minimumLength)
            {
                buffer=new byte[minimumLength+1];
                Allocated++;
            }
            Array.Fill(buffer,byte.MaxValue);
            return buffer;
        }

        public override void Return(byte[] array,bool clearArray=false)
        {
            Require(Active==1 && ReferenceEquals(array,buffer) && clearArray,"uncleared or foreign envelope");
            Array.Clear(array,0,array.Length);
            Active--;
            Returns++;
        }
    }

    private static void ResizedStorage(byte[] anchor,byte[] delta)
    {
        var pool=new PacketPool();
        using var rx=new DuelTransport.Receiver(payloads:pool);
        DuelView Open(byte[] bytes)
        {
            using var input=new BinaryReader(new ShortReads(bytes));
            Require(input.ReadByte()==DuelTransport.Gzip,"missing gzip control");
            return rx.Unpack(input,null,out _);
        }
        for(int attempt=0;attempt<2;attempt++)
        {
            try { Open(anchor[..^1]); throw new InvalidOperationException("truncated envelope used padding"); }
            catch(EndOfStreamException) { }
            Require(rx.Acknowledge==0 && pool.Active==0,"failed envelope retained bytes or advanced history");
        }
        var first=Open(anchor);
        Require(pool.Allocated==1 && pool.Returns==3 && pool.Active==0 && rx.Acknowledge==1,
            "envelope storage grew on retry");
        try
        {
            using var shortInput=new BinaryReader(new ShortReads(delta[..^1]));
            Require(shortInput.ReadByte()==DuelTransport.Changes,"missing patch control");
            rx.Update(shortInput,first);
            throw new InvalidOperationException("truncated patch applied");
        }
        catch(EndOfStreamException) { }
        using var retry=new BinaryReader(new ShortReads(delta));
        Require(rx.Acknowledge==1 && retry.ReadByte()==DuelTransport.Changes &&
            rx.Update(retry,first)!=null && rx.Acknowledge==2 && pool.Returns==3,
            "failed patch displaced a retained reference or borrowed an envelope");
        rx.Dispose();
        Require(rx.Acknowledge==0,"closed receiver retained a private reference");

        var history=new ReportHistory();
        int depth=history.Depth;
        // Alternating adjacent lengths defeat a single mutable spare at
        // even depth. Probe exact sizes, zeroed returns and the warm count.
        int warm=0;
        for(int i=1;i<=4*depth;i++)
        {
            int n=sizeof(long)+(i&1);
            var raw=history.Take(n);
            Require(raw.Length==n && Array.TrueForAll(raw,b=>b==0),"stale receiver padding or private bytes");
            Array.Fill(raw,(byte)i);
            history.Retain(i,n,raw);
            if(i==2*depth) warm=history.Allocations;
            if(i>depth)
                Require(history.Find(i-depth)==null && history.Find(i-depth+1)?[0]==(byte)(i-depth+1),
                    "delayed reader lost or retained the wrong reference");
        }
        var last=history.Find(4*depth)!;
        Require(history.Allocations==warm && history.SpareBytes>0,"repeated resize still allocated a body");
        history.Clear();
        Require(history.SpareBytes==0 && Array.TrueForAll(last,b=>b==0),"stale private history survived recovery");
        Console.WriteLine($"PASS alternating report lengths, {warm} arrays across {4*depth} deliveries, short retry and reset");
    }

    private sealed class ShortReads : MemoryStream
    {
        internal ShortReads(byte[] data) : base(data,false) { }
        public override int Read(byte[] data,int start,int count) => base.Read(data,start,Math.Min(3,count));
        public override int Read(Span<byte> data) => base.Read(data[..Math.Min(3,data.Length)]);
    }

    private static void ReceiveBuffers()
    {
        var game = Scenario.Open(Arena.Ridge,Side.FarShore,Side.Custodians);
        var ready = new Directive(Maneuver.Commit,1);
        Require(game.Apply(0,ready) && game.Apply(1,ready),"paired buffer fixture");
        game.Step();
        var first = game.View(0);
        var east = game.View(1);
        Require(game.Apply(0,new Directive(Maneuver.Reserve,0,20,10)) &&
            game.Apply(1,new Directive(Maneuver.Reserve,0,30,5)),"distinct private reserves");
        var second = game.View(0);
        var changedEast = game.View(1);
        var policy = new ReportPolicy(1,ReportPolicy.FullPercent);
        var history = new ReportHistory(policy);
        const int width = sizeof(long);
        try
        {
            history.Take(DuelTransport.MaxReport+1);
            throw new InvalidOperationException("oversized receive buffer admitted");
        }
        catch (InvalidDataException) { }
        var retired = history.Take(width);
        history.Retain(1,width,retired);
        var live = history.Take(width);
        Require(!ReferenceEquals(live,retired),"checked out the active reference");
        history.Retain(2,width,live);
        Require(ReferenceEquals(history.Take(width),retired) && ReferenceEquals(history.Find(2),live),
            "receiver did not reuse just the displaced slot");
        history.Retain(3,width,retired);
        Require(history.Take(width-1).Length == width-1,"resized frame exposed a stale tail");

        // Hold two independent seat writes in flight. The depth-one changes
        // replace the very reference required to decode each next frame.
        using var left = new DelayedStream();
        using var right = new DelayedStream();
        var westWriter = new DuelHost.ViewWriter();
        var eastWriter = new DuelHost.ViewWriter();
        westWriter.Start(left,true,policy);
        eastWriter.Start(right,true,policy);
        try
        {
            Require(westWriter.Send(first) && eastWriter.Send(east) &&
                left.Entered.Task.Wait(2000) && right.Entered.Task.Wait(2000),"two private writes did not overlap");
            for (int revision=2;revision<=5;++revision)
            {
                Wait(() => westWriter.Acknowledge(revision-1) && eastWriter.Acknowledge(revision-1),
                    "missing overlapping frame");
                if (revision==5)
                    Require(westWriter.Acknowledge(0) && eastWriter.Acknowledge(0),"failed to request anchors");
                Require(westWriter.Send(revision%2==0 ? second : first) && eastWriter.Send(revision%2==0 ? changedEast : east),"replacement refused");
                left.Release.TrySetResult();
                right.Release.TrySetResult();
            }
        }
        finally
        {
            left.Release.TrySetResult();
            right.Release.TrySetResult();
            westWriter.Complete();
            eastWriter.Complete();
        }
        Require(!westWriter.Send(first) && !eastWriter.Send(east),"completed write queue reopened");

        void Check(DelayedStream stream,DuelHost.ViewWriter writer,DuelView opening,DuelView changed)
        {
            var receiver = new DuelTransport.Receiver(policy);
            using var reader = new BinaryReader(new ShortReads(stream.ToArray()));
            DuelView? previous = null;
            for (int revision=1;revision<=5;++revision)
            {
                if (revision==3)
                {
                    // A valid gzip member one byte short must not complete
                    // from the tail of an old same-sized seat report.
                    using var raw = new MemoryStream();
                    using var body = new BinaryWriter(raw);
                    DuelTransport.WriteReport(body,writer.Epoch,revision,opening,opening.Events.ToArray(),0,
                        Array.Empty<(long,RidgeOrderResult)>());
                    int size = (int)raw.Length;
                    raw.SetLength(size-1);
                    using var gzip = new MemoryStream();
                    Require(ReferenceEquals(DuelTransport.Pack(raw,gzip),gzip),"short anchor fixture");
                    BitConverter.GetBytes(size).CopyTo(gzip.GetBuffer(),sizeof(byte));
                    gzip.Position = 1;
                    using var shortFrame = new BinaryReader(gzip);
                    try
                    {
                        receiver.Unpack(shortFrame,previous,out _);
                        throw new InvalidOperationException("short anchor used stale bytes");
                    }
                    catch (InvalidDataException) { }
                    Require(receiver.Acknowledge==2 && previous?.KeepAlloy==changed.KeepAlloy,
                        "bad anchor displaced a valid change base");
                }
                bool anchor = revision==1 || revision==5;
                Require(reader.ReadByte()==(anchor ? DuelTransport.Gzip : DuelTransport.Changes),"report framing");
                var view = anchor ? receiver.Unpack(reader,previous,out _) : receiver.Update(reader,previous);
                var expected = revision%2==0 ? changed : opening;
                Require(view!=null && view.Seat==expected.Seat && view.KeepAlloy==expected.KeepAlloy &&
                    view.KeepRare==expected.KeepRare && receiver.Acknowledge==revision,"private seat buffer reused early");
                PrivateView(view!);
                previous = view;
            }
            Require(reader.BaseStream.Position==stream.Length && writer.SentFrames==5 &&
                writer.SentChanges==3 && writer.Failure=="","shutdown lost or extended a frame");
        }
        Check(left,westWriter,first,second);
        Check(right,eastWriter,east,changedEast);
        Console.WriteLine("PASS private concurrent writes, short reads, stale tail rejection, depth-one reuse and drain");
    }

    // Use the production link and peer. Let the real client acknowledge each report.
    // Hold the host input read until the cohort arrives. No link or host internals are changed.
    private static void DelayedFrames()
    {
        const int delayed = Duel.Rate + 1;
        var game = FrozenGame();
        Require(game.Apply(0,new Directive(Maneuver.Pause,0)) && !game.Paused,"unpause");
        using var listener = new TcpListener(IPAddress.Loopback,0);
        listener.Start(1);
        string token = Guid.NewGuid().ToString("N");
        var policy=new ReportPolicy(ReportPolicy.DefaultDepth+1, ReportPolicy.FullPercent);
        using var link = new DuelLink("127.0.0.1",((IPEndPoint)listener.LocalEndpoint).Port,token,Side.FarShore,true,
            policy:policy,preparedSurvey:game.View(0).Layout.Survey);
        Wait(listener.Pending,"window connection");
        using var socket = listener.AcceptTcpClient();
        using var peer = new DuelHost.Peer(socket);
        var invite = Encoding.ASCII.GetBytes(token);
        Wait(() => peer.CheckInvite(invite) == true,"window admission");
        Require(peer.Bind(game, 0), "window assignment");
        Require(peer.Send(game.View(0)),"opening");
        Wait(() => {
            Require(peer.Receive(game,0,out var applied) && !applied,"initial ack");
            return peer.Acknowledged == 1;
        },"initial ack");
        for (int i=1;i<=delayed;i++)
        {
            game.Step();
            Require(peer.Send(game.View(0)), "held state");
            Wait(() => link.Latest?.Tick == game.Tick && socket.Available >= i*DuelTransport.CommandBytes,
                $"queued acknowledgement {i}");
            Require(link.SubmittedOrders == 0 && !link.Closed, "ack drift");
        }
        Require(peer.SentChanges == policy.Depth,
            "held acknowledgement did not reuse exactly its bounded history");
        int cap = DuelOrders.Window;
        var before = game.Operation;
        // Hold decisions for the entire window, but let TCP drain between
        // submissions. The kernel need only buffer the pulses and one command.
        Directive Order(int n) => new Directive(Maneuver.Reserve,0,n%RidgeStanding.ReserveMax);
        for (int n=1;n<=cap;n++)
        {
            Require(link.Send(Order(n),out long seq) && seq==n, $"send {n}");
            if (n%RidgeCapacity.Wire.Orders!=0 && n!=cap) continue;
            if (n==RidgeCapacity.Wire.Orders)
            {
                Wait(() => socket.Available >= (delayed+1)*DuelTransport.CommandBytes, "first queued command");
                Require(peer.Receive(game,0,out bool applied,delayed) && !applied && peer.ReceivedOrders==0,
                    "poll exceeded its acknowledgement allowance");
            }
            Wait(() => {
                Require(peer.Receive(game,0,out _), $"admission {n} {peer.Disconnect}");
                return peer.ReceivedOrders==n;
            }, $"receive through {n}");
        }
        Require(peer.Acknowledged==delayed+1 && peer.ReportDue && !link.TryReadReceipt(out _) && !link.Closed,
            "delayed pulse or pending decisions lost");
        Require(!link.Send(Order(cap+1),out long refused) && refused==0 && link.SubmittedOrders==cap,
            "accepted a new command above window");
        long decided=peer.LastDecision;
        Require(link.Retry(1), "accepted retry missing");
        Wait(() => {
            Require(peer.Receive(game,0,out bool changed) && !changed, "oldest retry disconnected or reapplied");
            return peer.LastDecision>decided;
        }, "oldest retry did not drain");
        Require(peer.ReceivedOrders==cap && game.Operation-before==cap,"admission order or repeated execution");
        Require(peer.Send(game.View(0)), "decisions");
        for(int n=1;n<=cap;n++)
        {
            OrderReceipt r=default;
            Wait(() => link.TryReadReceipt(out r), $"decision {n}");
            Require(r.Sequence==n && r.Order.Equals(Order(n)) && r.Result.Seat==0 &&
                r.Result.Stage==RidgeOrderStage.Accepted, "unexpected decision");
        }
        Require(!link.TryReadReceipt(out _) && !link.Retry(1) && !link.Closed, "extra receipt or stale retry");
        ObserveFocusTransport("ReportChange/DelayedFrames",new
        {
            game.Tick,DelayTicks=delayed,Commands=peer.ReceivedOrders,Operations=game.Operation-before
        });
        Console.WriteLine($"PASS bounded polls, {delayed} delayed acknowledgements, {cap} ordered decisions and one retry");
    }
}
