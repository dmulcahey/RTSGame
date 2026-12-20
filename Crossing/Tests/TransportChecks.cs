#nullable enable
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using Crossing;

internal static partial class NetworkChecks
{
    private static void WriteOpening(BinaryWriter writer, DuelView view) =>
        DuelTransport.WriteReport(writer, 123, 1, view, view.Events, 0, Array.Empty<(long, RidgeOrderResult)>());

    private static Duel FrozenGame()
    {
        var game = Scenario.Open(Arena.Ridge, Side.FarShore, Side.Custodians, solo:true, worldScale:true);
        var ready = new Directive(Maneuver.Commit, 1);
        Require(game.Apply(0, ready) && game.Apply(1, ready), "transport fixture opening");
        game.Step();
        Require(game.Apply(0, new Directive(Maneuver.Pause, 1)), "transport fixture pause");
        return game;
    }

    // Lose the acknowledgement after execution and retry against the actual
    // history. A new, intentional copy of the directive must remain a new job.
    private static void CommandHistory()
    {
        var game = FrozenGame();
        var start = game.View(0);
        var train = new Directive(Maneuver.Train, Headquarters(start).Id, (int)Hull.Worker);
        var history = new DuelHost.Commands();
        var client = new DuelOrders();
        long first = client.Enqueue(train);
        Require(history.Decide(game, 0, first, client.Dequeue().Order, out var accepted, out var lost) &&
            accepted && lost.Stage == RidgeOrderStage.Reserved && lost.Ticket > 0 && lost.Alloy > 0 && lost.Pending == 1,
            "first reservation");
        long applied = game.Operation;
        Require(client.Retry(first), "lost acknowledgement must be retryable");
        var retry = client.Dequeue();
        Require(history.Decide(game, 0, retry.Sequence, retry.Order, out accepted, out var replay) &&
            !accepted && replay.Equals(lost) && game.Operation == applied && history.Received == 1,
            "retry repeated execution");
        client.Publish(new[] { (first, replay), (first, replay) }, game.View(0));
        Require(client.TryRead(out var received) && received.Sequence == 1 && received.Result.Equals(lost) &&
            received.ReceivedAt >= received.EnqueuedAt && !client.TryRead(out _) && !client.Retry(first),
            "duplicate retry delivery");
        Require(!history.Decide(game, 0, first, new Directive(Maneuver.Concede), out _, out _) &&
            !history.Decide(game, 0, 3, train, out _, out _), "changed or gapped retry");
        long second = client.Enqueue(train);
        Require(history.Decide(game, 0, second, client.Dequeue().Order, out accepted, out var repeated) &&
            accepted && repeated.Ticket != lost.Ticket && repeated.Alloy == lost.Alloy && repeated.Pending == 2 &&
            game.View(0).Stock == start.Stock - 2 * lost.Alloy && game.Operation == applied + 1,
            "deliberate duplicate was deduplicated");
        var bad = new Directive(Maneuver.Attack, train.Unit, int.MaxValue);
        Require(history.Decide(game, 0, 3, bad, out accepted, out var refused) && !accepted &&
            refused.Stage == RidgeOrderStage.Refused && refused.Actor == 0 && refused.Ticket == 0 &&
            refused.Reason is RidgeReason.Target or RidgeReason.Unavailable &&
            refused.Tick == repeated.Tick && refused.Tick == lost.Tick, "revealing or missing refusal");
        for (long seq = 4; seq <= DuelOrders.Window + 1; ++seq)
            Require(history.Decide(game, 0, seq, bad, out _, out _), "bounded refusal history");
        Require(!history.Decide(game, 0, 1, train, out _, out _) && game.Operation == applied + 1 &&
            history.Decide(game, 0, 2, train, out accepted, out replay) && !accepted && replay.Equals(repeated),
            "oldest surviving or expired retry misidentified");
        Console.WriteLine($"PASS paused tick {lost.Tick}, lost acknowledgement, changed/gapped/expired retries, two paid tickets, neutral refusal");
    }

    // Exercise the real peer and link, including a retry crossing the original
    // in flight, a refusal while paused and the last command before closure.
    private static void ReceiptConnection()
    {
        var game = FrozenGame();
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start(1);
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        string token = Guid.NewGuid().ToString("N");
        using var link = new DuelLink("127.0.0.1", port, token, Side.FarShore, true);
        Wait(listener.Pending, "receipt connection");
        using var peer = new DuelHost.Peer(listener.AcceptTcpClient());
        var invitation = Encoding.ASCII.GetBytes(token);
        Wait(() => peer.CheckInvite(invitation) == true, "receipt admission");
        game.OrderChanged += peer.Notify;
        try
        {
            Require(peer.Send(game.View(0)), "receipt opening");
            Wait(() => link.Latest?.Paused == true, "receipt opening view");
            int tick = game.Tick;
            void Receive(long through, bool changed)
            {
                bool applied = false;
                Wait(() => {
                    Require(peer.Receive(game, 0, out bool accepted), $"receive {through} {peer.Disconnect}");
                    applied |= accepted;
                    return peer.ReceivedOrders == through;
                }, $"orders through {through}");
                Require(applied == changed && peer.ReportDue && peer.LastDecision >= peer.LastCommand &&
                    peer.LastCommand >= peer.AdmittedAt, "invalid command admission or save fence");
            }
            OrderReceipt Next()
            {
                OrderReceipt receipt = default;
                Wait(() => link.TryReadReceipt(out receipt), $"receipt at tick {game.Tick}");
                Require(receipt.Result.Seat == 0 && receipt.Result.Tick == tick, "wrong receipt audience or tick");
                return receipt;
            }
            var initial = link.Latest!;
            int baseId = Headquarters(initial).Id;
            var train = new Directive(Maneuver.Train, baseId, (int)Hull.Worker);
            Require(link.Send(train, out long sequence) && sequence == 1, "first input");
            Receive(1, true);
            Require(link.Retry(sequence), "in-flight retry");
            var denied = new Directive(Maneuver.Repair, baseId, int.MaxValue);
            Require(link.Send(denied, out long refusal) && refusal == 2, "refusal enqueue");
            Receive(2, false);
            Require(peer.Send(game.View(0)), "retry/decision batch");
            var paid = Next();
            var rejected = Next();
            Require(paid.Sequence == sequence && paid.Order.Equals(train) &&
                paid.Result.Stage == RidgeOrderStage.Reserved && paid.Result.Ticket > 0 && paid.Result.Pending == 1 &&
                rejected.Sequence == refusal && rejected.Result.Stage == RidgeOrderStage.Refused &&
                !link.TryReadReceipt(out _) && !link.Retry(sequence) && initial.Stock == game.View(0).Stock + paid.Result.Alloy,
                "lost or repeated paused receipt");
            Require(link.Send(new Directive(Maneuver.CancelJob, baseId, paid.Result.Ticket)), "cancel enqueue");
            Receive(3, true);
            Require(peer.Send(game.View(0)), "cancel batch");
            var cancel = Next();
            var settled = Next();
            Require(cancel.Sequence == 3 && cancel.Result.Stage == RidgeOrderStage.Accepted &&
                !settled.Decision && settled.Result.Stage == RidgeOrderStage.Cancelled &&
                settled.Result.Ticket == paid.Result.Ticket && initial.Stock == game.View(0).Stock, "payment settlement");
            Wait(() => {
                Require(peer.Receive(game, 0, out _), "heartbeat");
                return peer.LastPulse != 0;
            }, "missing quiet heartbeat", 3);
            Require(link.Send(new Directive(Maneuver.Concede), out sequence) && sequence == 4, "final receipt enqueue");
            Receive(4, true);
            Require(peer.Send(game.View(0)), "final receipt report");
            Wait(() => link.Closed, "receipt terminal");
            Require(Next().Sequence == 4 && !link.TryReadReceipt(out _) && link.Latest?.Winner == 1 &&
                link.SubmittedOrders == peer.ReceivedOrders, "final receipt lost");
            Console.WriteLine("PASS paid order, retry in flight, refusal, cancellation, heartbeat and final decision on one paused TCP tick");
        }
        finally { game.OrderChanged -= peer.Notify; }
    }

    private static void LostTerminal(DuelLink link, Stream stream)
    {
        var duel = Duel.RidgeVolleyFixture();
        using var writer = new BinaryWriter(stream, Encoding.UTF8, true);
        WriteOpening(writer, duel.View(0));
        Wait(() => link.Latest != null, "truncated terminal opening");
        duel.Step();
        Require(duel.Apply(1, new Directive(Maneuver.Concede)), "truncated terminal fixture");
        var end = duel.View(0);
        using var data = new MemoryStream();
        using var output = new BinaryWriter(data);
        DuelTransport.WriteReport(output, 123, 2, end, end.Events, 0, Array.Empty<(long, RidgeOrderResult)>());
        stream.Write(data.GetBuffer(), 0, (int)data.Length - 1);
        stream.Dispose();
        Wait(() => link.Closed, "lost final volley remained live");
        Require(link.Status.Contains("lost") && link.Latest!.Winner == -1 && link.Latest.EventSerial == 0 &&
            link.Consume()?.Events.Length == 0, "partial terminal published or silent loss");
        Console.WriteLine("PASS missing final byte disconnects before any of 70 impacts or the result publish");
    }

    private static void ZeroProgress()
    {
        using var gate = new DelayedStream();
        var writer = new DuelHost.ViewWriter();
        var game = FrozenGame();
        writer.Start(gate);
        Require(writer.Send(game.View(0)) && gate.Entered.Task.Wait(2000), "zero progress entry");
        writer.Complete();
        Require(writer.Failure == "write timeout" && !writer.Send(game.View(0)) && writer.SentFrames == 0,
            "zero progress writer accepted another state");
        Console.WriteLine("PASS zero-progress stream refused after bounded drain");
    }

    private static void StateRecovery()
    {
        var game = FrozenGame();
        var start = game.View(0);
        Require(game.Apply(0,new Directive(Maneuver.Reserve,0,20,10)), "same-tick update");
        var middle = game.View(0);
        Require(game.Apply(0,new Directive(Maneuver.Reserve,0,40,10)), "same-tick replacement");
        var last = game.View(0);
        byte[] Packet(DuelView view, long revision, bool gzip, int epoch = 83, long through = 0)
        {
            using var data = new MemoryStream();
            using var compressed = new MemoryStream();
            using var output = new BinaryWriter(data);
            DuelTransport.WriteReport(output, epoch, revision, view, view.Events, through,
                Array.Empty<(long, RidgeOrderResult)>());
            return (gzip ? DuelTransport.Pack(data, compressed) : data).ToArray();
        }
        static DuelView Receive(DuelTransport.Receiver receiver, byte[] bytes, DuelView? prior)
        {
            using var input = new BinaryReader(new MemoryStream(bytes, false));
            var view = input.ReadByte() switch
            {
                DuelTransport.Gzip => receiver.Unpack(input, prior, out _),
                DuelTransport.Report => receiver.Read(input, prior, out _),
                _ => throw new InvalidDataException()
            };
            Require(input.BaseStream.Position == bytes.Length, "trailing report data");
            return view;
        }
        static void Reject(Action read, string why)
        {
            try { read(); }
            catch (Exception e) when (e is EndOfStreamException or InvalidDataException) { return; }
            throw new InvalidOperationException("accepted " + why);
        }
        foreach (bool compressed in new[] { false, true })
        {
            var receiver = new DuelTransport.Receiver();
            var first = Packet(start,1,compressed);
            var missing = Packet(middle,2,compressed);
            var current = Packet(last,3,compressed);
            Require(first[0] == (compressed ? DuelTransport.Gzip : DuelTransport.Report), "wrong negotiated codec");
            var prior = Receive(receiver,first,null);
            Reject(() => Receive(receiver,current[..^1],prior),"truncated report");
            Require(receiver.Revision==1, "partial input advanced baseline");
            Reject(() => Receive(receiver,Packet(last,3,compressed,through:1),prior),"missing outcome");
            var recovered = Receive(receiver,current,prior);
            Require(recovered.Tick==prior.Tick && recovered.KeepAlloy==40 && recovered.KeepRare==10 &&
                prior.KeepAlloy==0 && receiver.Revision==3, "skipped or mutable report");
            Reject(() => Receive(receiver,missing,recovered),"stale report");
            Reject(() => Receive(receiver,current,recovered),"duplicate report");
            Reject(() => Receive(receiver,Packet(last,4,compressed,84),recovered),"changed epoch");
            var restart = Receive(new DuelTransport.Receiver(),Packet(last,1,compressed,84),null);
            Require(restart.KeepAlloy==40 && restart.Config.Equals(last.Config), "session did not reset to a full report");
            if (compressed)
            {
                BitConverter.GetBytes(DuelTransport.MaxReport+1).CopyTo(current,1);
                Reject(() => Receive(new DuelTransport.Receiver(),current,null),"oversized output");
            }
        }
        var (seen,returned,scout) = DuelChecks.ScoutSightings();
        foreach (bool gzip in new[] { false, true })
        {
            var receiver = new DuelTransport.Receiver();
            var before = Receive(receiver,Packet(seen,1,gzip),null);
            var after = Receive(receiver,Packet(returned,3,gzip),before);
            Require(Actor(seen,scout).SameSighting(Actor(before,scout)) &&
                Actor(returned,scout).SameSighting(Actor(after,scout)) &&
                !Actor(before,scout).SameSighting(Actor(after,scout)), "sighting lost across skipped report");
            var contact = Actor(after,scout);
            var cue = new BattleEvent { Tick=contact.SeenFrom, Serial=contact.SeenAfter+1 };
            Require(contact.InSighting(cue), "new cue refused on the reacquisition tick");
            cue.Serial--;
            Require(!contact.InSighting(cue), "old cue survived a same-tick loss");
            cue.Serial++;
            cue.Tick--;
            Require(!contact.InSighting(cue), "earlier tick attached to a new sighting");
        }
        // Without receipts the last rival's metadata ends the raw report.
        // Neither an invalid sender nor damaged input may advance the stream.
        var valid = Packet(returned,3,false);
        var reader = new DuelTransport.Receiver();
        var initial = Receive(reader,Packet(seen,1,false),null);
        void BadSighting(long serial, int tick, int through)
        {
            var isolated = Receive(new DuelTransport.Receiver(),valid,null);
            var lastRival = Array.FindLast(isolated.Units,c=>!isolated.Reports(c))!;
            lastRival.Sighting=serial;
            lastRival.SeenFrom=tick;
            lastRival.SeenAfter=through;
            Reject(() => Packet(isolated,3,false),"invalid outgoing sighting");
            var corrupt = (byte[])valid.Clone();
            using var patch = new BinaryWriter(new MemoryStream(corrupt));
            patch.Seek(-sizeof(long)-2*sizeof(int),SeekOrigin.End);
            patch.Write(serial);
            patch.Write(tick);
            patch.Write(through);
            Reject(() => Receive(reader,corrupt,initial),"invalid incoming sighting");
            Require(reader.Revision==1,"bad sighting advanced baseline");
        }
        BadSighting(0,0,0);
        BadSighting(-1,0,0);
        BadSighting(1,-1,0);
        BadSighting(1,returned.Tick+1,0);
        BadSighting(1,0,-1);
        BadSighting(1,0,returned.EventSerial+1);
        Require(Actor(Receive(reader,valid,initial),scout).SameSighting(Actor(returned,scout)),
            "valid sighting failed after rejected reports");
        Console.WriteLine("PASS paused scout loss and reacquisition across skipped observation and raw or compressed delivery");
        Scenario.Audience(game);
        var spectator = game.WatchReport(RidgeWatch.All);
        Reject(() => Packet(spectator,1,true),"unfiltered spectator packet");
        var writer = new DuelHost.ViewWriter();
        var ticket = new RidgeOrderResult(last.Tick,0,Headquarters(last).Id,RidgeOrderStage.Completed,
            job:new Job{Id=1});
        using var stream = new MemoryStream();
        writer.Start(stream);
        for (int i=0;i<DuelOrders.OutcomeLimit;i++) Require(writer.Outcome(0,ticket), "premature decision overflow");
        Require(!writer.Outcome(0,ticket) && !writer.Send(last), "silent decision loss");
        writer.Complete();
        Require(stream.Length==1 && stream.GetBuffer()[0]==DuelTransport.OrderFailure,"missing order delivery failure");
        Console.WriteLine("PASS full and compressed gap recovery, stale, partial, duplicate, epoch, oversized, spectator and outcome-overflow refusal");
    }

    private static void AdmissionChecks()
    {
        using var listener = new TcpListener(IPAddress.Loopback,0);
        listener.Start(1);
        var token=Encoding.ASCII.GetBytes(Guid.NewGuid().ToString("N"));
        using var client=new TcpClient(AddressFamily.InterNetwork) { NoDelay=true,ReceiveTimeout=1500 };
        client.Connect((IPEndPoint)listener.LocalEndpoint);
        using var peer=new DuelHost.Peer(listener.AcceptTcpClient());
        using var send=new BinaryWriter(client.GetStream());
        send.Write(DuelWire.Version); send.Write(token); send.Write((byte)Side.Custodians);
        Require(peer.CheckInvite(token)==null, "partial hello committed a seat");
        send.Write(RidgeCapacity.Default.Version); send.Write(RidgeCapacity.Mobile+1);
        send.Write(RidgeCapacity.Sites); send.Write(RidgeCapacity.Wire.Orders); send.Write(DuelTransport.Report);
        send.Write(Encoding.ASCII.GetBytes(RidgeScale.Default.PhysicalRevision));
        Wait(()=> peer.CheckInvite(token)==false,"incompatible capacity admitted");
        Require(client.GetStream().ReadByte()==DuelWire.Denied && peer.AdmittedAt==0, "incompatible peer got a view");

        using var other=new TcpClient(AddressFamily.InterNetwork) { NoDelay=true,ReceiveTimeout=1500 };
        other.Connect((IPEndPoint)listener.LocalEndpoint);
        using var mismatch=new DuelHost.Peer(listener.AcceptTcpClient());
        using var request=new BinaryWriter(other.GetStream());
        request.Write(DuelWire.Version); request.Write(token); request.Write((byte)Side.Custodians);
        using var capabilities=new MemoryStream();
        using var buffer=new BinaryWriter(capabilities);
        DuelTransport.WriteCapabilities(buffer,true);
        var bytes=capabilities.ToArray();
        var different=Encoding.ASCII.GetBytes(RidgeScale.Default.With(new RidgeScaleEdit("CU-Tower",
            height:RidgeScale.Get("CU-Tower").Height+1)).PhysicalRevision);
        Require(bytes.Length==DuelTransport.CapabilityBytes,"capability width");
        different.CopyTo(bytes,bytes.Length-different.Length);
        request.Write(bytes,0,bytes.Length-1);
        Require(mismatch.CheckInvite(token)==null,"incomplete physical catalogue admitted");
        request.Write(bytes[bytes.Length-1]);
        Wait(()=>mismatch.CheckInvite(token)==false,"different physical catalogue admitted");
        Require(other.GetStream().ReadByte()==DuelWire.Denied && mismatch.AdmittedAt==0,"physical mismatch occupied a seat");

        using var sender=new TcpClient(AddressFamily.InterNetwork) {NoDelay=true};
        sender.Connect((IPEndPoint)listener.LocalEndpoint);
        using var stalled=new DuelHost.Peer(listener.AcceptTcpClient());
        using var output=new BinaryWriter(sender.GetStream());
        output.Write(DuelWire.Version); output.Write(token); output.Write((byte)Side.Custodians);
        DuelTransport.WriteCapabilities(output);
        Wait(()=>stalled.CheckInvite(token)==true,"partial-frame sender admission");
        output.Write((byte)0);
        Wait(()=>!stalled.Receive(null,0,out _),"partial sender renewed heartbeat",8);
        Require(stalled.Disconnect=="idle" && stalled.ReceivedOrders==0,"partial sender counted as progress");
        Console.WriteLine("PASS incompatible capacity and physical dimensions rejected and idle partial sender disconnected without occupying the command queue");
    }

    internal static void TransportChecks()
    {
        CommandHistory();
        StateRecovery();
        DuelChecks.SightShot();
        AdmissionChecks();
        ReceiptConnection();
        ReceiptPressure();
        VolleyConnection(LostTerminal);
        ZeroProgress();
    }
}

namespace Crossing
{
    public static partial class DuelChecks
    {
        // The first shot can precede the first published contact. Replay
        // the same fight with and without the intermediate observation.
        internal static void SightShot()
        {
            int sight=GridField("sightPercent");
            var d=Match(Preset((sight,50),(GridField("rangePercent"),150),(GridField("weatherTicks"),0)));
            int west=Own(d,0,Hull.Patrol).Id, east=Own(d,1,Hull.Patrol).Id;
            var left=(RidgeLayout.OriginX-6000,RidgeLayout.SouthY);
            var right=(RidgeLayout.OriginX+6000,RidgeLayout.SouthY);
            var centre=(RidgeLayout.OriginX,RidgeLayout.SouthY);
            March(d,0,west,left);
            March(d,1,east,right);
            Until(d,3300,()=>At(Actor(d,0,west),left) && At(Actor(d,1,east),right),"guard approach");
            bool Hidden(DuelView v) => v.Units.All(c=>c.Id!=east);
            Contact Rival(DuelView v) => v.Units.Single(c=>c.Id==east);
            Require(Hidden(d.View(0)),"guards started in sight");
            March(d,0,west,centre);
            Until(d,360,()=>!Hidden(d.View(0)),"first sight");
            var first=d.View(0);
            var shot=first.Events.Single(e=>e.Tick==first.Tick && e.Source==east && e.Target==west);
            d.Step();
            var host=d.View(0);
            Require(Rival(host).SameSighting(Rival(first)) && Rival(host).InSighting(shot),"ordinary host lost first shot");
            var history=d.Recording!.Capture();
            history.Verify();

            void Check(RecordedMatch clip,DuelView live,BattleEvent hit,bool keeps,string path,bool slow=false,bool deferred=false)
            {
                var watch=new RidgeWatch(clip);
                watch.Seek(hit.Tick-1,clip.Position(hit.Tick-1,true));
                if (!deferred) Require(Hidden(watch.Display(0)),"early sight during "+path);
                if(slow)
                {
                    watch.SingleStep();
                    Require(Rival(watch.Display(0)).InSighting(hit),"single step lost first shot");
                    watch.SingleStep();
                }
                else if(clip.EndTick==hit.Tick) watch.SingleStep();
                else
                {
                    watch.SpeedTenths=RidgeWatch.Maximum;
                    watch.PlaybackPaused=false;
                    // Up to three ticks, clamped at the end of this clip.
                    int steps=clip.EndTick-watch.Tick;
                    Require(watch.Advance(12500)==steps,"incomplete fast step");
                }
                var report=watch.Display(0);
                var actual=Rival(report);
                var expected=Rival(live);
                Require(!clip.Staged && watch.Finished && report.Tick==live.Tick && report.Events.Contains(hit) &&
                    (!keeps || hit.Serial>report.EffectsThrough) && expected.InSighting(hit)==keeps &&
                    actual.InSighting(hit)==keeps && actual.SeenFrom==expected.SeenFrom && actual.SeenAfter==expected.SeenAfter,
                    $"{path} shot {hit.Tick}/{hit.Serial}, host {expected.SeenFrom}/{expected.SeenAfter}, " +
                    $"Watch {actual.SeenFrom}/{actual.SeenAfter}");
            }
            Check(history,host,shot,true,"single steps",true);
            Check(history,host,shot,true,"8x march");
            Check(history,host,shot,true,"8x before first display",deferred:true);

            // Reciprocal fire alone cannot distinguish a newly visible
            // shooter from a newly visible target. Exercise both separately.
            foreach (int hold in new[] {0,1})
            {
                var one=history.Fork(shot.Tick-1);
                using var record=Scenario.Record(one);
                Order(one,hold,Maneuver.Stance,hold==0?west:east,(int)FirePolicy.Hold);
                one.Step();
                var volley=one.View(0);
                var lone=volley.Events.Single(e=>e.Tick==one.Tick);
                Require(lone.Source==(hold==0?east:west) && lone.Target==(hold==0?west:east),"one-way shot");
                one.Step();
                Check(record.Capture(),one.View(0),lone,true,hold==0?"shooter":"target");
            }

            // An unrelated same-tick order must not exclude the new hit.
            // Walking out of sight for one whole tick must exclude it.
            var branch=history.Fork(shot.Tick-1);
            using var orders=Scenario.Record(branch);
            branch.Step();
            Require(Rival(branch.View(0)).InSighting(shot),"branch did not repeat first shot");
            Order(branch,0,Maneuver.Reserve,0,20,10);
            Check(orders.Capture(),branch.View(0),shot,true,"Reserve");
            March(branch,0,west,left);
            branch.Step();
            Require(Hidden(branch.View(0)),"retreat did not lose sight");
            March(branch,0,west,centre);
            branch.Step();
            Check(orders.Capture(),branch.View(0),shot,false,"retreat and return");
            Check(orders.Capture(),branch.View(0),shot,false,"unread retreat and return",deferred:true);

            // Stop one step short and open sight with the live solo rules.
            // Narrow and reopen after the volley on the very same tick.
            var paused=history.Practice(shot.Tick-1);
            using var edits=Scenario.Record(paused);
            Order(paused,0,Maneuver.Stop,west);
            Order(paused,0,Maneuver.Tune,sight,60,paused.ConfigRevision);
            paused.Step();
            var fired=paused.View(0);
            var hit=fired.Events.Single(e=>e.Tick==paused.Tick && e.Source==east && e.Target==west);
            Require(Rival(fired).InSighting(hit),"paused control lost first shot");
            Order(paused,0,Maneuver.Pause,1);
            Order(paused,0,Maneuver.Tune,sight,50,paused.ConfigRevision);
            Require(Hidden(paused.View(0)),"paused sight did not narrow");
            Order(paused,0,Maneuver.Tune,sight,60,paused.ConfigRevision);
            Check(edits.Capture(),paused.View(0),hit,false,"paused loss");
            Check(edits.Capture(),paused.View(0),hit,false,"unread paused loss",deferred:true);
            Console.WriteLine("PASS first shooter and target survive 8x Watch and Reserve, retire on a hidden tick or paused sight loss");
        }

        // At this wooded edge the stationary scanner can detect the rival.
        // Broadcasting disables its long scan, even between two paused orders.
        internal static (DuelView Before,DuelView After,int Scout) ScoutSightings()
        {
            var d=Match(Preset((GridField("Scout.ticks"),30),(GridField("weatherTicks"),0),
                (GridField("speedPercent"),200),(GridField("Scout.speedMm"),3000),
                (GridField("startingGuards"),0)),solo:true);
            for(int seat=0;seat<2;seat++)
                Order(d,seat,Maneuver.Train,Own(d,seat,Hull.Base).Id,(int)Hull.Scout);
            Advance(d,d.Config.Duration(Hull.Scout));
            int eye=Own(d,0,Hull.Scout).Id, rival=Own(d,1,Hull.Scout).Id;
            var wood=d.View(0).Layout.Cover(0,0);
            var sensor=(wood.X-wood.Width-13500,wood.Y);
            var lip=(wood.X-wood.Width-1000,wood.Y);
            March(d,0,eye,sensor);
            March(d,1,rival,lip);
            Until(d,5000,()=>At(Actor(d,0,eye),sensor) && At(Actor(d,1,rival),lip),"scout rendezvous");
            Order(d,0,Maneuver.Pause,1);
            var active=Actor(d,0,rival);
            Order(d,0,Maneuver.Reserve,0,20,10);
            Order(d,0,Maneuver.Reserve,0);
            Require(active.Sighting>0 && active.SameSighting(Actor(d,0,rival)),"uninterrupted scout was reset");
            Order(d,0,Maneuver.Signal,eye,1);
            Require(Array.TrueForAll(d.View(0).Units,c=>c.Id!=rival),"broadcast still scanning");
            Order(d,0,Maneuver.Signal,eye,0);
            var before=d.View(0);
            var prior=Array.Find(before.Units,c=>c.Id==rival) ?? throw new InvalidDataException("rival absent on rescan");
            Require(!prior.SameSighting(active) && prior.SeenFrom==d.Tick,"observed loss was bridged");
            // Omit even the intermediate View call. Both seat positions are identical.
            Order(d,0,Maneuver.Signal,eye,1);
            Order(d,0,Maneuver.Signal,eye,0);
            var after=d.View(0);
            var next=Array.Find(after.Units,c=>c.Id==rival) ?? throw new InvalidDataException("rival absent after skipped observation");
            Require(next.Sighting!=prior.Sighting && next.SeenFrom==d.Tick &&
                SeatPacket(before).AsSpan().SequenceEqual(SeatPacket(after)),"unobserved scout loss was bridged");
            return (before,after,rival);
        }
    }
}
