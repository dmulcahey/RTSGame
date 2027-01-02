#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Crossing;

internal static partial class NetworkChecks
{
    // A paused peer can send many reports without advancing the simulation.
    // Hold decisions past the old combat bound, then free exactly one slot.
    internal static void ReceiptPressure()
    {
        var game = FrozenGame();
        int tick = game.Tick;
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start(1);
        string token = Guid.NewGuid().ToString("N");
        using var link = new DuelLink("127.0.0.1", ((IPEndPoint)listener.LocalEndpoint).Port, token, Side.FarShore, true,
            preparedSurvey:game.View(0).Layout.Survey);
        Wait(listener.Pending, "receipt pressure connection");
        using var peer = new DuelHost.Peer(listener.AcceptTcpClient());
        var invite = Encoding.ASCII.GetBytes(token);
        Wait(() => peer.CheckInvite(invite) == true, "receipt pressure admission");
        Require(peer.Bind(game, 0), "receipt pressure assignment");
        void Report()
        {
            var before = link.Latest;
            Require(peer.Send(game.View(0)), $"receipt pressure send {peer.Disconnect}");
            Wait(() => link.Closed || !ReferenceEquals(before, link.Latest), "receipt pressure report");
            Require(!link.Closed && link.Latest?.Tick == tick && link.Latest.Paused, link.Status);
        }
        Report();

        // Use actual cancellations with distinct paid tickets. Only the
        // settlement goes through Notify, independent of command decisions.
        int producer = Headquarters(game.View(0)).Id;
        var settled = new List<RidgeOrderResult>();
        var tickets = new HashSet<int>();
        game.OrderChanged += result => { if (result.Settled) settled.Add(result); };
        for (int i = 0; i <= BattleEvent.Backlog; i++)
        {
            Require(game.Apply(0, new Directive(Maneuver.Train, producer, (int)Hull.Worker), out var paid) &&
                paid.Ticket > 0 && tickets.Add(paid.Ticket) && game.Apply(0, new Directive(Maneuver.CancelJob, producer, paid.Ticket)) &&
                settled.Count == i + 1 && settled[i].Ticket == paid.Ticket && settled[i].Stage == RidgeOrderStage.Cancelled,
                $"paid settlement {i + 1}");
            peer.Notify(settled[i]);
        }
        Report();
        // Retain enough transitions to expose a decision being refused at
        // the old combat boundary. Reading a transition frees no decision slot.
        int limit = DuelOrders.DecisionLimit;
        int held = Math.Clamp(limit - BattleEvent.Backlog, 1, settled.Count);
        int read = 0;
        void Settlements(int through)
        {
            while (read < through)
            {
                var expected = settled[read++];
                Require(link.TryReadReceipt(out var receipt) && !receipt.Decision && receipt.Result.Equals(expected),
                    $"lost or reordered settlement {expected.Ticket}");
            }
        }
        Settlements(settled.Count - held);
        var finish = new Directive(Maneuver.Concede);
        Directive Order(int n) => n > limit ? finish : new Directive(Maneuver.Reserve, 0, n % RidgeStanding.ReserveMax);
        void Read(int n) => Require(link.TryReadReceipt(out var r) && r.Sequence == n && r.Order.Equals(Order(n)) &&
            r.Result.Seat == 0 && r.Result.Tick == tick && r.Result.Stage == RidgeOrderStage.Accepted, $"decision {n}");
        void Full() => Require(!link.Send(finish, out long refused) && refused == 0 && !link.Closed &&
            link.SubmittedOrders == limit && peer.ReceivedOrders == limit && game.Winner < 0,
            "full decision queue admitted the terminal command");
        for (int n = 1; n <= limit + 1; n++)
        {
            if (n > limit)
            {
                Full();
                Settlements(settled.Count);
                Full();
                Read(1);
            }
            Require(link.Send(Order(n), out long sequence) && sequence == n, $"pressure submission {n}");
            if (n > limit)
                Require(!link.Send(Order(1)) && link.SubmittedOrders == n, "one read allowed two submissions");
            if (n < limit && n % RidgeCapacity.Command.Orders != 0) continue;
            Wait(() => {
                Require(peer.Receive(game, 0, out _), $"pressure admission {peer.Disconnect}");
                return peer.ReceivedOrders == n;
            }, $"receive through {n}");
            if (n <= limit) Report();
        }
        Require(game.Winner == 1 && peer.Send(game.View(0)), "missing terminal decision after drain");
        Wait(() => link.Closed, "receipt pressure terminal");
        Require(link.Consume()?.Winner == 1 && link.Consume() == null && game.Tick == tick, "terminal report lost");
        for (int n = 2; n <= limit + 1; n++) Read(n);
        Require(!link.TryReadReceipt(out _), "duplicate decision");
        Console.WriteLine($"PASS {tickets.Count} paid settlements, {held} unread with {limit} decisions, " +
            "refusal before execution and terminal after one decision read");
        ReceiptGapControl();
    }

    // Only explicitly retired serials may be omitted. A rejected report
    // must leave the last good baseline available for recovery.
    private static void ReceiptGapControl()
    {
        var game = Duel.RidgeVolleyFixture();
        var opening = game.View(0);
        game.Step();
        var first = game.View(0);
        foreach (bool zip in new[] { false, true })
        {
            var receiver = new DuelTransport.Receiver();
            DuelView Read(DuelView v, DuelView? prior, int revision, int skip, int cutoff)
            {
                var body = v.WithEvents(v.Events.Skip(skip).ToArray());
                body.EffectsThrough = cutoff;
                using var raw = new MemoryStream();
                using var gzip = new MemoryStream();
                using var writer = new BinaryWriter(raw);
                DuelTransport.WriteReport(writer, 83, revision, body, body.Events.ToArray(), 0, Array.Empty<(long,RidgeOrderResult)>());
                var packet = zip ? DuelTransport.Pack(raw, gzip) : raw;
                packet.Position = 0;
                using var input = new BinaryReader(packet);
                Require(input.ReadByte() == (zip ? DuelTransport.Gzip : DuelTransport.Report), "frame tag");
                return zip ? receiver.Unpack(input, prior, out _) : receiver.Read(input, prior, out _);
            }
            void Reject(DuelView prior, int rev, int skip, int cut)
            {
                long before = receiver.Revision;
                try { Read(first, prior, rev, skip, cut); }
                catch (InvalidDataException)
                {
                    Require(receiver.Revision == before, "rejected packet advanced baseline");
                    return;
                }
                throw new InvalidOperationException($"accepted overlap or unmarked gap skip={skip} cutoff={cut}");
            }
            var start = Read(opening, null, 1, 0, 0);
            Reject(start, 2, 1, 0);
            Reject(start, 2, 2, 1);
            var ok = Read(first, start, 3, 2, 2);
            Require(ok.EffectsThrough == 2 && ok.Events.SequenceEqual(first.Events.Skip(2)), "wrong marked suffix");
            Reject(ok, 4, 2, 2);
            Reject(ok, 4, first.Events.Length, 1);
            var fresh = Read(first, ok, 5, first.Events.Length, 2);
            Require(fresh.Events.Length == 0 && fresh.EventSerial == ok.EventSerial, "recovery after overlap");
        }
        ObserveFocusTransport(nameof(ReceiptGapControl),new
        {
            first.Tick,Events=first.Events.Length,first.EventSerial
        });
        Console.WriteLine("PASS raw and gzip marked omission, unmarked and partial gaps, overlap, rewind, valid recovery");
    }
}
