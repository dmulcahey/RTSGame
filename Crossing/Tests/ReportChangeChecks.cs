#nullable enable
using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Crossing;

internal static partial class NetworkChecks
{
    private static void ReportChangeChecks()
    {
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
            DuelTransport.WriteReport(writer, 47, revision, view, view.Events, 0,
                Array.Empty<(long,RidgeOrderResult)>());
            var full = DuelTransport.Pack(data,gzip);
            var selected = changes.Select(data,full,47,revision,ack,replaceable);
            Require(selected == full || selected.Length + DuelTransport.CommandBytes < full.Length,
                "delta exceeded independent packet cost");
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
        void Invalid(byte[] frame)
        {
            try { Read(frame,prior); }
            catch (Exception e) when (e is EndOfStreamException or InvalidDataException)
            {
                Require(receiver.Acknowledge == 1 && prior.KeepAlloy == 0, "invalid delta advanced base");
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
        Invalid(delta[..^1]);
        Invalid(Set(delta,1,99));                 // epoch
        Invalid(Set(delta,5,1));                  // stale revision
        Invalid(Set(delta,13,DuelTransport.MaxReport+1));
        Invalid(Set(delta,17,int.MaxValue));      // unbounded payload
        Invalid(Set(delta,21,-1));                // bad start
        Invalid(Set(delta,21,int.MaxValue));
        Invalid(Set(delta,25,0));                 // zero run
        int next = 27 + BitConverter.ToUInt16(delta,25);
        Require(next+6 < delta.Length, "missing disjoint ranges");
        Invalid(Set(delta,next,BitConverter.ToInt32(delta,21)));
        Invalid(Set(delta,17,delta.Length-22));   // partial last run
        var updated = Read(delta,prior)!;
        Require(updated.KeepAlloy == 20 && updated.KeepRare == 10 && receiver.Acknowledge == 2 &&
            updated.Tick == prior.Tick && prior.KeepAlloy == 0, "paused delta wrong or mutable");
        var noAck = Encode(second,3,0);
        Require(noAck[0] == DuelTransport.Gzip, "missing ack used for changes");
        // Simulate losing our predecessor. Never publish a partial state.
        var lost = Encode(first,4,3);
        Require(lost[0] == DuelTransport.Changes && Read(lost,updated) == null &&
            receiver.Acknowledge == 0 && receiver.Revision == 2, "missing predecessor was published");
        var recovered = Read(Encode(first,5,receiver.Acknowledge),updated)!;
        Require(recovered.KeepAlloy == 0 && receiver.Acknowledge == 5, "full state failed to recover");
        Require(Encode(second,6,5,false)[0] == DuelTransport.Gzip, "reliable result depended on base");
        Require(Encode(first,Duel.Rate-1,0)[0] == DuelTransport.Gzip &&
            Encode(second,Duel.Rate,Duel.Rate-1)[0] == DuelTransport.Gzip, "periodic anchor missing");
        var writer = new DuelHost.ViewWriter();
        Require(!writer.Acknowledge(-1) && !writer.Acknowledge(1) && writer.Acknowledge(0), "impossible ack");
        Console.WriteLine($"PASS full {start.Length}, changed {delta.Length} + ack {DuelTransport.CommandBytes}, " +
            "bounded malformed runs, unacknowledged, dropped, reliable and periodic reports");

        using var listener = new TcpListener(IPAddress.Loopback,0);
        listener.Start(1);
        string token = Guid.NewGuid().ToString("N");
        using var link = new DuelLink("127.0.0.1", ((IPEndPoint)listener.LocalEndpoint).Port, token, Side.FarShore, true);
        Wait(listener.Pending,"change connection");
        using var peer = new DuelHost.Peer(listener.AcceptTcpClient());
        var invite = Encoding.ASCII.GetBytes(token);
        Wait(() => peer.CheckInvite(invite) == true, "change admission");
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
        using var link = new DuelLink("127.0.0.1",((IPEndPoint)listener.LocalEndpoint).Port,token,Side.FarShore,true);
        Wait(listener.Pending,"window connection");
        using var socket = listener.AcceptTcpClient();
        using var peer = new DuelHost.Peer(socket);
        var invite = Encoding.ASCII.GetBytes(token);
        Wait(() => peer.CheckInvite(invite) == true,"window admission");
        Require(peer.Send(game.View(0)),"opening");
        Wait(() => {
            Require(peer.Receive(game,0,out var applied) && !applied,"initial ack");
            return peer.Acknowledged == 1;
        },"initial ack");
        void Frames(int n) => Wait(() => socket.Available >= n*DuelTransport.CommandBytes, $"queued frames {n}");
        for (int i=1;i<=delayed;i++)
        {
            game.Step();
            Require(peer.Send(game.View(0)), "held state");
            Frames(i);
            Require(link.Latest?.Tick == game.Tick && link.SubmittedOrders == 0 && !link.Closed, "ack drift");
        }
        int cap = DuelOrders.Window;
        var before = game.Operation;
        for (int n=1;n<=cap;n++)
        {
            Require(link.Send(new Directive(Maneuver.Reserve,0,n%100),out long seq) && seq==n, $"send {n}");
            if (n%RidgeCapacity.Wire.Orders==0) Frames(delayed+n);
        }
        Require(!link.Send(new Directive(Maneuver.Reserve,0,77)), "accepted a new command above window");
        Require(link.Retry(1), "accepted retry missing");
        Frames(delayed+cap+1);
        Require(peer.Receive(game,0,out var changed) && changed && peer.ReceivedOrders < cap,
            "first poll disconnected or exceeded its budget");
        Wait(() => {
            Require(peer.Receive(game,0,out _), "deferred pulse or retry disconnected");
            return peer.ReceivedOrders == cap && socket.Available < DuelTransport.CommandBytes;
        }, "deferred commands did not drain");
        Require(game.Operation-before==cap,"admission order or repeated execution");
        Require(peer.Send(game.View(0)), "decisions");
        for(int n=1;n<=cap;n++)
        {
            OrderReceipt r=default;
            Wait(() => link.TryReadReceipt(out r), $"decision {n}");
            Require(r.Sequence==n && r.Result.Seat==0 && r.Result.Stage==RidgeOrderStage.Accepted, "unexpected decision");
        }
        Require(!link.TryReadReceipt(out _) && !link.Closed, "extra receipt");
        Console.WriteLine($"PASS bounded polls, {delayed} delayed acknowledgements, {cap} ordered decisions and one retry");
    }
}
