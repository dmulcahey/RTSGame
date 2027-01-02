#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading;
using Crossing;

internal static partial class NetworkChecks
{
    private static void WriteOpening(BinaryWriter writer, DuelView view) =>
        DuelTransport.WriteReport(writer, 123, 1, view, view.Events.ToArray(), 0, Array.Empty<(long, RidgeOrderResult)>());

    private static Duel FrozenGame()
    {
        var game = Scenario.Open(Arena.Ridge, Side.FarShore, Side.Custodians, solo:true);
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
        Require(!history.Decide(game,game.SeatCount,first,train,out _,out _) &&
            !history.Decide(game,1,first,train,out _,out _) && game.Operation==applied,
            "retry returned a decision to another participant");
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
        OutcomeEnvelope(game,history,lost);
        OutcomeFields(game,repeated);
        Console.WriteLine($"PASS paused tick {lost.Tick}, lost acknowledgement, changed/gapped/expired retries, two paid tickets, neutral refusal");
    }

    // The public link still negotiates paired games. Exercise the same host
    // peers, frames and receiver below that lobby, with explicit assignments.
    private sealed class HostSeat : IDisposable
    {
        internal readonly DuelHost.Peer Peer;
        private readonly TcpClient client = new TcpClient(AddressFamily.InterNetwork) { NoDelay = true, ReceiveTimeout = 5000 };
        private readonly TcpClient socket;
        private readonly BinaryReader reader;
        private readonly BinaryWriter writer;
        private readonly DuelTransport.Receiver receiver;
        private readonly int seat;
        private readonly bool paired;
        private DuelView? prior;

        internal HostSeat(TcpListener listener, byte[] invite, Duel game, int seat, Func<long>? openingClock = null)
        {
            this.seat = seat;
            paired = game.Participants.Paired;
            receiver = new DuelTransport.Receiver(preparedSurvey:game.View(seat).Layout.Survey);
            client.Connect((IPEndPoint)listener.LocalEndpoint);
            socket = listener.AcceptTcpClient();
            Peer = new DuelHost.Peer(socket,openingClock);
            var stream = client.GetStream();
            reader = new BinaryReader(stream, Encoding.UTF8, true);
            writer = new BinaryWriter(stream, Encoding.UTF8, true);
            writer.Write(DuelWire.Version);
            writer.Write(invite);
            writer.Write((byte)game.Participants[seat].Faction);
            DuelTransport.WriteCapabilities(writer, gzip:true);
            Wait(() => Peer.CheckInvite(invite) == true, $"mixed admission {seat}");
        }

        internal int Epoch => receiver.Epoch;

        internal void Write(long sequence, Directive order, bool retry = false, int? epoch = null)
        {
            DuelTransport.WriteCommand(writer, epoch ?? Epoch, sequence, order);
            if (retry) DuelTransport.WriteCommand(writer, epoch ?? Epoch, sequence, order);
            AwaitCommands(retry ? 2 : 1);
        }

        internal void WriteBatch(params (long Sequence, Directive Order)[] orders)
        {
            foreach (var (sequence, order) in orders)
                DuelTransport.WriteCommand(writer, Epoch, sequence, order);
            // Each earlier unread frame would also satisfy a one-frame wait.
            // Fence the whole batch before the single nonblocking host poll.
            AwaitCommands(orders.Length);
        }

        private void AwaitCommands(int count) =>
            Wait(() => socket.Available >= count * DuelTransport.CommandBytes,
                $"queued {count} command frame(s) for seat {seat}");

        internal void AwaitPublicationRoom() => Wait(() =>
        {
            // A decoded packet can arrive before the host writer records
            // completion and admits another generation.
            Require(Peer.Request(out bool due), $"Publication request for {seat}: {Peer.Disconnect}");
            return due;
        }, $"publication room for seat {seat}");

        internal void Ack(bool reset = false) =>
            Write(0, new Directive((Maneuver)DuelWire.Pulse, 0, 0, reset ? 0 : checked((int)receiver.Acknowledge)));

        internal DuelView Read(bool delta, params long[] sequences)
        {
            var view = Read(delta, out var results, sequences);
            Require(results.All(x => x.Result.Stage != RidgeOrderStage.Refused), $"Unexpected refusal for {seat}");
            return view;
        }

        internal DuelView Read(bool delta, out (long Sequence, RidgeOrderResult Result)[] results, params long[] sequences)
        {
            byte tag = reader.ReadByte();
            results = Array.Empty<(long, RidgeOrderResult)>();
            var view = tag switch
            {
                DuelTransport.Report => receiver.Read(reader, prior, out results),
                DuelTransport.Gzip => receiver.Unpack(reader, prior, out results),
                DuelTransport.Changes => receiver.Update(reader, prior),
                _ => throw new InvalidDataException($"Unexpected mixed report {tag}")
            };
            Require(view != null && view.IsPublished && view.Seat == seat && !view.IsAllSeatsObserver && view.Paired == paired &&
                (tag == DuelTransport.Changes) == delta && results.Select(x => x.Sequence).SequenceEqual(sequences) &&
                results.All(x => x.Result.Seat == seat),
                $"Wrong viewer, delta or receipt sequence for {seat} at revision {receiver.Revision}");
            return prior = view!;
        }

        internal void HangUp(bool discardUnread = false)
        {
            if (discardUnread)
                Require(client.Available == 0, "A result was offered before the lost-receipt cut");
            client.Client.Shutdown(discardUnread ? SocketShutdown.Both : SocketShutdown.Send);
            Wait(() => socket.Client.Poll(0, SelectMode.SelectRead) && socket.Available == 0, "mixed close");
        }

        public void Dispose()
        {
            Peer.Dispose();
            receiver.Dispose();
            reader.Dispose();
            writer.Dispose();
            client.Dispose();
        }
    }

    internal static void MixedPeers()
    {
        const int count = RidgeCapacity.Participants, last = count - 1;
        var roles = MatchFixtures.People(count, computers:true);
        var humans = MatchFixtures.People(count);
        int other = Enumerable.Range(RidgeCapacity.PairedSeats, last - RidgeCapacity.PairedSeats)
            .First(i => roles[i].Faction == roles[last].Faction);
        roles[last] = humans[last];
        roles[other] = humans[other];
        var game = MatchFixtures.Open(new RidgeRoster(roles));
        using var log = game.Record();
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        byte[] invite = Encoding.ASCII.GetBytes(Guid.NewGuid().ToString("N"));
        using var high = new HostSeat(listener, invite, game, last);
        using var low = new HostSeat(listener, invite, game, other);
        using var peers = new DuelHost.MatchPeers(game);
        Require(!peers.Bind(-1, high.Peer) && !peers.Bind(count, high.Peer) && !peers.Bind(0, high.Peer) &&
            peers.Bind(last, high.Peer) && !peers.Bind(last, low.Peer) && !peers.Bind(other, high.Peer) &&
            peers.Bind(other, low.Peer), "mixed assignment authorized a duplicate, invalid or AI seat");
        var clock = Stopwatch.StartNew();
        var cadence = new HostCadence(Stopwatch.Frequency);
        void Publish() => Require(peers.Publish(cadence, clock, true), "lost a mixed peer");
        Publish();
        // Send a lobby heartbeat before decoding the private opening, then
        // drain it after the host has offered that revision. No timed sleep.
        high.Ack();
        game.CheckViewerRows(high.Read(false));
        Require(!peers.Receive() && high.Peer.LastPulse != 0 && high.Peer.Acknowledged == 0,
            "lobby heartbeat changed the opening");
        high.Ack();
        Require(!peers.Receive() && high.Peer.Acknowledged == 1 && low.Peer.Acknowledged == 0 &&
            high.Peer.ReceivedOrders == 0 && !high.Peer.ReportDue && log.InputCount == 0,
            "lobby heartbeat fenced the first private acknowledgement");
        game.CheckViewerRows(low.Read(false));
        var commit = new Directive(Maneuver.Commit, 1, game.BoardAgreement, game.ConfigRevision);
        high.Write(1, commit, retry:true);
        low.Write(1, commit);
        Require(peers.Receive() && log.InputCount == 2 && high.Peer.ReceivedOrders == 1, "duplicate mixed commit");
        peers.Advance(true);
        Require(game.Tick == 1 && game.AllActiveSeatsReady && log.InputCount == count, "missing host controller");
        Publish();
        var active = high.Read(false, 1, 1);
        low.Read(false, 1);
        high.Ack();
        low.Ack();
        Require(!peers.Receive() && high.Peer.Acknowledged == 2 && low.Peer.Acknowledged == 2, "mixed ack");
        Publish();
        high.Read(true);
        low.Read(true);
        high.Ack(reset:true);
        low.Ack();
        Require(!peers.Receive() && high.Peer.Acknowledged == 0 && low.Peer.Acknowledged == 3, "shared recovery");
        Publish();
        high.Read(false);
        low.Read(true);

        int producer = Headquarters(active).Id;
        high.Write(2, new Directive(Maneuver.Train, producer, (int)Hull.Worker), retry:true);
        Require(peers.Receive() && log.InputCount == count + 1, "repeated mixed payment");
        Publish();
        var paid = Headquarters(high.Read(false, 2, 2)).Jobs.Single();
        low.Read(true);
        high.Write(3, new Directive(Maneuver.CancelJob, producer, paid.Id));
        Require(peers.Receive(), "mixed cancellation");
        Publish();
        Require(high.Read(false, 3, 0).Stock == active.Stock, "missing private refund");
        var retained = low.Read(true);

        var history = new DuelHost.Commands();
        var reserve = new Directive(Maneuver.Reserve, 0, RidgeStanding.ReserveStep);
        Require(!history.Decide(game, 0, 1, reserve, out _, out _) &&
            history.Decide(game, last, 1, reserve, out bool spent, out _) && spent &&
            !history.Decide(game, other, 1, reserve, out _, out _), "forged command or retry");

        // Retire one controller after commitment. The survivors see the
        // applied human orders and the departure before any new AI orders.
        int retired = Array.FindLastIndex(roles, p => p.Controller == RidgeController.Computer);
        Require(game.Submit(retired, new Directive(Maneuver.Concede), InputOrigin.Host) && !game.InPlay(retired),
            "lost controller still active");
        // Independent homelands need not see one another. Stage one recorded
        // encounter on the open span after the real private opening and retry.
        int guard, rival;
        using (new Scenario.Edit(game))
        {
            guard = game.StageRosterGun(0, 0, automatic:true);
            rival = game.StageRosterGun(1, game.Scale.Gap(Hull.Patrol, Hull.Patrol));
        }
        int start = log.InputCount;
        int beforeTick = game.Tick;
        var before = game.SaveState();
        var inputs = game.CheckControllerCut(() => peers.Advance(true));
        var expected = Enumerable.Range(0, count)
            .Where(i => i != retired && roles[i].Controller == RidgeController.Computer).ToArray();
        var issued = Enumerable.Range(start, log.InputCount - start).Select(log.Input).ToArray();
        Require(game.Tick == beforeTick + 1 && inputs.Select(v => v.Seat).SequenceEqual(expected) &&
            issued.All(i => i.Tick == beforeTick && expected.Contains(i.Seat) &&
                i.Origin is InputOrigin.Controller or InputOrigin.Decision) &&
            issued.Select(i => i.Seat).SequenceEqual(issued.Select(i => i.Seat).OrderBy(i => i)) &&
            issued.Where(i => i.Origin == InputOrigin.Decision).Select(i => i.Seat).SequenceEqual(expected) &&
            issued.Where(i => i.Origin == InputOrigin.Controller && i.Accepted && i.Order.Action != Maneuver.Commit)
                .Select(i => i.Seat).Distinct().SequenceEqual(expected), "mixed host lost ordered controller work");
        Require(inputs.Single(v => v.Seat == 0).ReportedContact(rival)?.Seat == 1 &&
            inputs.Any(v => v.Seat != 1 && v.ReportedContact(rival) == null),
            "mixed AI lacked selective disclosure of the staged guard");
        var attacks = issued.Where(i => i.Origin == InputOrigin.Controller && i.Order.Action == Maneuver.Attack).ToArray();
        Require(attacks.Any(i => i.Accepted && i.Seat == 0 && i.Order.Unit == guard && i.Order.X == rival),
            "mixed AI failed to engage the visible guard");
        foreach (var item in attacks)
        {
            var input = inputs.Single(v => v.Seat == item.Seat);
            Require(input.ReportedContact(item.Order.X) is Contact target && input.Hostile(target.Seat),
                $"controller {item.Seat} attacked an undisclosed or protected contact");
        }
        var after = game.SaveState();

        high.HangUp();
        Require(peers.Receive() && !game.InPlay(last) && game.InPlay(other) && game.Winner == RidgeOutcome.Playing &&
            !history.Decide(game, last, 1, reserve, out _, out _) &&
            !history.Decide(game, last, 2, reserve, out _, out _), "departed seat retained authority");
        low.Write(2, reserve);
        Require(peers.Receive(), "survivor lost command history");
        Publish();
        var survivor = low.Read(false, 2);
        Require(retained.InPlay(last) && !survivor.InPlay(last) && survivor.KeepAlloy == reserve.X &&
            survivor.SightMask == (retained.SightMask & survivor.ActiveMask) &&
            survivor.ControlMask == (retained.ControlMask & survivor.ActiveMask) &&
            survivor.Units.All(c => c.Seat != last), "stale survivor or overwritten earlier grants");
        for (int i = 0; i < count; i++)
            if (game.InPlay(i) && i != other)
                Require(game.Submit(i, new Directive(Maneuver.Concede), InputOrigin.Host), "AI departure");
        Publish();
        Require(low.Read(false).Winner == other && !low.Peer.Receive(game, other, out _), "terminal authority");
        // Recreate the independent Watch turn after terminal delivery.
        // Replaying it while both test clients are idle can itself expire
        // the surviving connection before the host handles the half-close.
        var watch = Duel.RestoreState(before);
        var watched = watch.CheckControllerCut(() => watch.WatchTick());
        Require(watched.Select(v => v.Seat).SequenceEqual(expected) &&
            watch.SaveState().SequenceEqual(after), "mixed Watch and host AI diverged");

        var replay = RecordedMatch.Read(log.Capture().Encode());
        replay.Verify();
        Require(replay.Input(0).Seat == other && replay.Input(1).Seat == last &&
            replay.Fork(game.Tick).SaveState().SequenceEqual(game.SaveState()), "mixed recording order or replay drift");

        // A host routing error must fail before writing a foreign view or
        // consuming even the first input. Neither peer has a retry key here.
        var control = MatchFixtures.Open(new RidgeRoster(roles));
        using (var invalid = new HostSeat(listener, invite, control, other))
        {
            Require(invalid.Peer.Bind(control, other) && invalid.Peer.Send(control.View(other)), "pulse control");
            // Revision one exists, but a sender without its epoch cannot claim it.
            invalid.Write(0, new Directive((Maneuver)DuelWire.Pulse, 0, 0, 1));
            invalid.Read(false);
            Require(!invalid.Peer.Receive(control, other, out _) && invalid.Peer.Disconnect == "bad pulse" &&
                invalid.Peer.Acknowledged == 0 && invalid.Peer.LastPulse == 0 && control.Operation == 0,
                "lobby pulse acknowledged a private revision");
        }
        using var routes = new DuelHost.MatchPeers(control);
        using var first = new HostSeat(listener, invite, control, other);
        using var second = new HostSeat(listener, invite, control, last);
        Require(routes.Bind(other, first.Peer) && routes.Bind(last, second.Peer) &&
            !first.Peer.Send(control.View(last)) && !second.Peer.Receive(control, other, out _) &&
            control.Operation == 0 && !routes.Publish(cadence, clock, true) && !control.InPlay(other) &&
            control.InPlay(last) && routes.Receive() && !control.InPlay(last) &&
            control.Winner == RidgeOutcome.Playing && control.Operation == 2 && !routes.Receive(),
            "forged assignment delivered a private report, issued an order or released the wrong seat");
        // A paused host may receive orders while the controller clock is
        // frozen. Exactly one explicit step admits the solo opponent.
        var paused = FrozenGame();
        int tick = paused.Tick;
        using var solo = new DuelHost.MatchPeers(paused);
        Require(paused.CheckControllerCut(() => solo.Advance(true)).Length == 0 && paused.Tick == tick &&
            paused.Apply(0, new Directive(Maneuver.Step)), "paused host admitted a controller or refused a step");
        var step = paused.CheckControllerCut(() => solo.Advance(false));
        Require(step.Length == 1 && paused.Participants[step[0].Seat].Controller == RidgeController.Computer &&
            paused.Paused && !paused.StepPending && paused.Tick == tick + 1, "wrong controller or repeated solo step");
        ObserveFocusTransport("MixedPeers/paired-controller-cut",new
        {
            BeforeTick=beforeTick,game.Tick,Controllers=inputs.Length,Attacks=attacks.Length,
            ExpectedWinner=other,game.Winner
        });
        ObserveFocusTransport("MixedPeers/solo-explicit-step",new
        {
            BeforeTick=tick,paused.Tick,Controllers=step.Length,paused.Paused,paused.StepPending
        });
        Console.WriteLine($"PASS roster peers {last}, {other}, AI cut, ordered commands, retries, private decisions, delta recovery, departure and terminal replay");
    }

    internal static void HostElapsedPartitions()
    {
        const int seat = 0;
        const long beat = 100;
        var opening = FrozenGame().CaptureCheckpoint();
        var reserve = new Directive(Maneuver.Reserve,0,RidgeStanding.ReserveStep);
        var step = new Directive(Maneuver.Step);
        var resume = new Directive(Maneuver.Pause,0);
        var pause = new Directive(Maneuver.Pause,1);

        RecordedMatch Run(bool stalled)
        {
            var game = opening.Restore();
            int start = game.Tick;
            using var log = Scenario.Record(game);
            using var listener = new TcpListener(IPAddress.Loopback,0);
            listener.Start();
            byte[] invite = Encoding.ASCII.GetBytes(Guid.NewGuid().ToString("N"));
            using var player = new HostSeat(listener,invite,game,seat);
            using var peers = new DuelHost.MatchPeers(game);
            Require(peers.Bind(seat,player.Peer), "Solo clock binding");
            var cadence = new HostCadence(Duel.Rate * beat);
            var reportClock = Stopwatch.StartNew();
            var reportCadence = new HostCadence(Stopwatch.Frequency);
            void Publish()
            {
                player.AwaitPublicationRoom();
                Require(peers.Publish(reportCadence,reportClock,true), "Solo clock publication");
            }
            Publish();
            Require(player.Read(false).Paused && !game.StepPending, "Solo clock requires a settled pause");

            long prior = 0;
            void Poll(int beatNumber, int admitted, bool changed)
            {
                long now = beatNumber * beat;
                long due = cadence.Next;
                // Timely polls waited from the prior wake. Late polls were busy until now.
                long ready = now == due ? prior : now;
                Require(now >= due && peers.Poll(cadence,now,due - ready) == changed &&
                    game.Tick == start + admitted && !game.StepPending && player.Peer.Disconnect.Length == 0,
                    $"Solo clock {(stalled ? "stalled" : "steady")} poll {beatNumber} admitted {game.Tick - start}/{admitted}");
                prior = now;
            }

            // The same elapsed interval, partitioned into normal idle polls or
            // one long stall and a late poll. Neither admits a paused turn.
            for (int i = stalled ? 8 : 1; i <= 9; ++i) Poll(i,0,false);
            Require(game.Paused && log.InputCount == 0 && cadence.LostClock == (stalled ? 4 * beat : 0),
                "Paused backlog changed authority or its discard bound");

            player.WriteBatch((1,reserve),(2,step),(3,step));
            Poll(10,1,true);
            Publish();
            var held = player.Read(false,out var receipts,1,2,3);
            Require(held.Paused && held.Tick == start + 1 && held.KeepAlloy == reserve.X &&
                receipts.Select(x => x.Result.Stage).SequenceEqual(new[]
                    { RidgeOrderStage.Accepted, RidgeOrderStage.Accepted, RidgeOrderStage.Refused }) &&
                receipts.All(x => x.Result.Tick == start), "Pending step admitted twice or changed receipt ticks");

            Poll(11,1,false);
            player.Write(4,resume);
            Poll(12,2,true);
            Require(!game.Paused, "Resume did not open the next tick");
            Poll(stalled ? 21 : 13,3,false);
            Require(cadence.LostClock == (stalled ? 12 * beat : 0) &&
                cadence.Next == (stalled ? 19 * beat : 14 * beat), "Running backlog escaped the two-step bound");
            player.Write(5,pause);
            Poll(stalled ? 22 : 14,3,true);
            Require(game.Paused, "Pause did not close the next tick");
            if (!stalled)
                for (int i=15; i<=22; ++i) Poll(i,3,false);
            player.Write(6,step);
            Poll(23,4,true);
            Poll(24,4,false);
            Publish();
            var final = player.Read(false,4,5,6);
            Require(final.Paused && final.Tick == start + 4 && held.Tick == start + 1,
                "Retained or current paused report advanced incorrectly");

            var replay = RecordedMatch.Read(log.Capture().Encode());
            replay.Verify();
            var rows = Enumerable.Range(0,replay.InputCount).Select(replay.Input).ToArray();
            var submitted = rows.Where(i => i.Origin == InputOrigin.Player).ToArray();
            Require(submitted.Select(i => i.Order).SequenceEqual(new[] { reserve,step,step,resume,pause,step }) &&
                submitted.Select(i => i.Tick).SequenceEqual(new[] { start,start,start,start+1,start+3,start+3 }) &&
                submitted.Select(i => i.Accepted).SequenceEqual(new[] { true,true,false,true,true,true }) &&
                submitted.All(i => i.Seat == seat) &&
                rows.Any(i => i.Origin == InputOrigin.Decision && i.Tick == start && i.Seat == 1) &&
                replay.Fork(replay.EndTick).SaveState().SequenceEqual(game.SaveState()),
                "Solo clock lost a command, decision or restored state");
            return replay;
        }

        var steady = Run(false);
        var stalled = Run(true);
        Require(steady.EndTick == stalled.EndTick && steady.InputCount == stalled.InputCount &&
            steady.FinalFingerprint == stalled.FinalFingerprint &&
            steady.Fork(steady.EndTick).SaveState().SequenceEqual(stalled.Fork(stalled.EndTick).SaveState()),
            "Equivalent host time partitions produced different authority");
        for (int i = 0; i < steady.InputCount; ++i)
        {
            var a = steady.Input(i);
            var b = stalled.Input(i);
            Require(a.Tick == b.Tick && a.Seat == b.Seat && a.Origin == b.Origin && a.Accepted == b.Accepted &&
                a.Order.Equals(b.Order) && a.Data.AsSpan().SequenceEqual(b.Data), $"Host time changed journal row {i}");
        }
        Console.WriteLine($"PASS host poll partitions through paused and running backlog, one refused pending step, {steady.InputCount} ordered journal rows and exact restored state");
    }

    // The receipt is not a read from the socket. Once payment has begun,
    // a failed authority callback must never be treated as a player departure.
    private static void InterruptedPayment(Duel game, int payer, bool paid)
    {
        var folder = Directory.CreateTempSubdirectory("crossing-payment-");
        try
        {
            var fault = new InvalidDataException("Interrupted paid reservation");
            byte[] before;
            int committed = paid ? 1 : 0;
            int reservations = 0;
            bool stopped = false;
            using (new HostRecordings(folder.FullName,game,null))
            using (var listener = new TcpListener(IPAddress.Loopback,0))
            {
                listener.Start();
                byte[] invite = Encoding.ASCII.GetBytes(Guid.NewGuid().ToString("N"));
                using var owner = new HostSeat(listener,invite,game,payer);
                using var peers = new DuelHost.MatchPeers(game);
                Require(peers.Bind(payer,owner.Peer) &&
                    peers.Publish(new HostCadence(Stopwatch.Frequency),Stopwatch.StartNew(),true),
                    "Interrupted payment setup");
                var held = owner.Read(false);
                int producer = Headquarters(held).Id;
                var train = new Directive(Maneuver.Train,producer,(int)Hull.Worker);
                if (paid)
                {
                    owner.Write(1,train,retry:true);
                    Require(peers.Receive() && owner.Peer.ReceivedOrders == 1,"Missing earlier reservation");
                    game.Step();
                    Require(peers.Publish(new HostCadence(Stopwatch.Frequency),Stopwatch.StartNew(),true),
                        "Missing paid publication");
                    var confirmed = owner.Read(false,1,1);
                    Require(confirmed.Tick == held.Tick+1 && Headquarters(confirmed).Jobs.Length == 1 &&
                        confirmed.Stock == held.Stock-game.Config.Price(Hull.Worker),
                        "Already committed command changed on retry");
                    owner.Ack();
                    Require(!peers.Receive() && owner.Peer.Acknowledged > 0,"Missing report acknowledgement");
                }
                // The replay must include the recorder's observer history and
                // completed payments, including work between periodic marks.
                before = game.SaveState();
                void Interrupt(RidgeOrderResult receipt)
                {
                    if (receipt.Stage != RidgeOrderStage.Reserved) return;
                    Require(receipt.Seat == payer && receipt.Unit == producer && receipt.Ticket > 0 &&
                        receipt.Alloy == game.Config.Price(Hull.Worker), "Wrong paid reservation");
                    reservations++;
                    throw fault;
                }
                game.OrderChanged += Interrupt;
                try
                {
                    owner.Write(committed+1,train);
                    peers.Receive();
                }
                catch (InvalidDataException e) when (ReferenceEquals(e,fault)) { stopped = true; }
                finally { game.OrderChanged -= Interrupt; }
                Require(stopped && reservations == 1 && owner.Peer.ReceivedOrders == committed &&
                    owner.Peer.Disconnect.Length == 0 && game.InPlay(payer) &&
                    game.Winner == RidgeOutcome.Playing && Headquarters(held).Jobs.Length == 0,
                    $"Authority interruption became a departure or result ({reservations}, {owner.Peer.Disconnect}, {game.Winner})");
            }
            var path = Directory.GetFiles(Path.Combine(folder.FullName,"failed"),"*.rcm").Single();
            var prefix = RecordedMatch.Decode(File.ReadAllBytes(path));
            prefix.Verify();
            Require(prefix.InputCount == committed && prefix.EndTick == game.Tick &&
                prefix.Fork(prefix.EndTick).SaveState().SequenceEqual(before) &&
                !Directory.Exists(Path.Combine(folder.FullName,"completed")),
                $"Interrupted recording expected {game.Tick}/{committed}, recovered {prefix.EndTick}/{prefix.InputCount}");
        }
        finally { folder.Delete(true); }
    }

    private static void DelegatedOrderRetry(Duel game, int payer, int ally, int workerId, RidgeSite lot)
    {
        var initial = game.View(payer);
        var worker = initial.ReportedContact(workerId)!;
        var map = initial.Layout;
        var target = RidgeSiting.WorkFaces(map,lot).First(face =>
            face != (worker.X,worker.Y) && RidgeConvoy.Fits(map,worker.Kind,face.X,face.Y) &&
            (RidgeConvoy.Clear(map,worker.Kind,worker.X,worker.Y,face.X,face.Y) ||
                Duel.FieldRoute(worker.X,worker.Y,face.X,face.Y,map,worker.Kind) != null));
        var march = new Directive(Maneuver.March,workerId,target.X,target.Y);

        byte[] Packet(DuelView view)
        {
            using var stream = new MemoryStream();
            using var writer = new BinaryWriter(stream);
            WriteOpening(writer,view);
            return stream.ToArray();
        }

        using var log = Scenario.Record(game);
        using var listener = new TcpListener(IPAddress.Loopback,0);
        listener.Start();
        byte[] invite = Encoding.ASCII.GetBytes(Guid.NewGuid().ToString("N"));
        using var owner = new HostSeat(listener,invite,game,payer);
        using var observer = new HostSeat(listener,invite,game,ally);
        using var peers = new DuelHost.MatchPeers(game);
        var clock = Stopwatch.StartNew();
        var cadence = new HostCadence(Stopwatch.Frequency);
        void Publish()
        {
            if (game.InPlay(payer)) owner.AwaitPublicationRoom();
            observer.AwaitPublicationRoom();
            Require(peers.Publish(cadence,clock,true), "Delegated order publication");
        }
        Require(peers.Bind(payer,owner.Peer) && peers.Bind(ally,observer.Peer), "Delegated order binding");
        Publish();
        owner.Read(false);
        var granted = observer.Read(false);
        owner.Ack(reset:true);
        Require(!peers.Receive(), "Opening confirmation changed delegated order authority");
        Require(granted.Controls(payer) && granted.ReportedContact(workerId)?.Seat == payer &&
            (worker.TargetX,worker.TargetY) != target, "Delegated March needs a visible foreign actor and a new target");

        int tick = game.Tick;
        long operation = game.Operation;
        int epoch = observer.Epoch;
        observer.Write(1,march);
        Require(peers.Receive() && observer.Peer.ReceivedOrders == 1 && log.InputCount == 1 &&
            game.Operation == operation + 1, "Delegated March did not execute once");
        Publish();
        var moved = owner.Read(false).ReportedContact(workerId);
        var held = observer.Read(false,out var decisions,1);
        var accepted = decisions.Single().Result;
        Require(moved is { State: Work.Move } && (moved.TargetX,moved.TargetY) == target &&
            accepted.Equals(new RidgeOrderResult(tick,ally,workerId,RidgeOrderStage.Accepted)),
            "Delegated March lost its actual owner route or returned protected fields");
        byte[] heldPacket = Packet(held);

        owner.HangUp();
        Require(peers.Receive() && !game.InPlay(payer) && game.InPlay(ally) &&
            game.Winner == RidgeOutcome.Playing && !game.Controls(ally,payer) && log.InputCount == 2 &&
            game.Operation == operation + 2, "Owner departure did not revoke the live grant");
        byte[] revokedState = game.SaveState();
        observer.Write(1,march,epoch:epoch);
        Require(!peers.Receive() && observer.Peer.ReceivedOrders == 1 && log.InputCount == 2 &&
            game.Operation == operation + 2 && revokedState.SequenceEqual(game.SaveState()),
            "Delayed delegated retry reexecuted or added a journal row");
        Publish();
        var revoked = observer.Read(false,out var retry,1);
        Require(retry.Single().Result.Equals(accepted) && !revoked.Controls(payer) &&
            revoked.ControlMask == (1<<ally) && revoked.SightMask == (1<<ally) &&
            revoked.ReportedContact(workerId) == null && revoked.Stock == held.Stock && revoked.Rare == held.Rare &&
            held.Controls(payer) && heldPacket.SequenceEqual(Packet(held)),
            "Delegated retry disclosed current private facts or rewrote the held report");

        observer.Write(2,march);
        Require(!peers.Receive() && observer.Peer.ReceivedOrders == 2 && log.InputCount == 3 &&
            game.Operation == operation + 2 && revokedState.SequenceEqual(game.SaveState()),
            "Fresh sequence used the withdrawn grant or mutated authority on refusal");
        Publish();
        observer.Read(false,out var refused,2);
        Require(refused.Single().Result.Equals(new RidgeOrderResult(tick,ally,workerId,
            RidgeOrderStage.Refused,RidgeReason.Unavailable)), "Wrong refusal after grant withdrawal");
        var replay = RecordedMatch.Read(log.Capture().Encode());
        replay.Verify();
        var first = replay.Input(0);
        var withdrawal = replay.Input(1);
        var second = replay.Input(2);
        Require(replay.EndTick == tick && replay.InputCount == 3 &&
            first.Tick == tick && first.Seat == ally && first.Origin == InputOrigin.Player && first.Accepted &&
            first.Order.Equals(march) && withdrawal.Tick == tick && withdrawal.Seat == payer &&
            withdrawal.Origin == InputOrigin.Host && withdrawal.Accepted && withdrawal.Order.Action == Maneuver.Concede &&
            second.Tick == tick && second.Seat == ally && second.Origin == InputOrigin.Player && !second.Accepted &&
            second.Order.Equals(march) && replay.Fork(tick).SaveState().SequenceEqual(revokedState),
            "Delegation journal lost the true command, withdrawal or refusal order");
        Console.WriteLine($"PASS delegated March {payer}->{ally}, exact retry after withdrawal, fresh key refused and held report unchanged");
    }

    // The public lobby has no mid-match replacement. Exercise the production
    // assignment, command and report readers below that lobby, including refusal
    // of a fresh connection after the host has recorded a departure.
    internal static void RemappedPaidOrders()
    {
        const int count = 3, hostile = 1;
        RidgeRoster Roster(int payer, int ally)
        {
            var seats = new RidgeParticipant[count];
            seats[payer] = new RidgeParticipant(payer,0,Side.Custodians,RidgeController.Human);
            seats[ally] = new RidgeParticipant(ally,0,Side.FarShore,RidgeController.Human,
                sight:1<<payer,control:1<<payer);
            seats[hostile] = new RidgeParticipant(hostile,1,Side.Custodians,RidgeController.Human);
            return new RidgeRoster(seats);
        }

        var standard = MatchFixtures.Rules(count);
        // Give the depot control legal funding through the opening preset so
        // its denial exercises ownership rather than the construction budget.
        int startAlloy = Math.Max(standard.StartAlloy,standard.Price(Hull.Depot));
        Require(standard.TrySet(RidgeConfig.IndexOf("startAlloy"),startAlloy,out var rules),
            "Unable to fund the authored depot control");
        var opening = new RidgeDeployment(Roster(0,2),RidgeMap.Reference,standard);
        foreach (int payer in new[] { 0, 2 })
        {
            int ally = 2 - payer;
            // Geography and faction stay with the role when the participant ID
            // changes. The production restore path validates these exact sites.
            var starts = new RidgeStart[count];
            starts[payer] = opening[0];
            starts[ally] = opening[2];
            starts[hostile] = opening[hostile];
            var game = new Duel(RidgeDeployment.Restore(Roster(payer,ally),opening.Map,rules,starts));
            for (int seat = 0; seat < count; seat++)
                Require(game.Apply(seat,new Directive(Maneuver.Commit,1)), "Remap readiness");
            Require(game.AllActiveSeatsReady, "Remapped opening could not deploy");
            game.Step();
            int tick = game.Tick;
            Require(tick == 1 && game.Winner == RidgeOutcome.Playing, "Remapped opening did not start");

            var openingCut = game.CaptureCheckpoint();
            Scenario.Isolated(() => InterruptedPayment(openingCut.Restore(),hostile,payer != 0));
            var funded = game.View(payer);
            var baseId = Headquarters(funded).Id;
            var worker = funded.Units.ToArray().First(c => c.Seat == payer && c.Kind == Hull.Worker);
            string readiness = RidgeSiting.Ready(funded,worker.Id,Hull.Depot);
            Require(readiness.Length == 0,$"Owner seat {payer} cannot place a depot: {readiness}");
            var lot = RoleLot(funded,worker.Id,Hull.Depot,Hull.Worker,out _);
            var train = new Directive(Maneuver.Train,baseId,(int)Hull.Worker);
            var build = new Directive(Maneuver.PlaceDepot,worker.Id,lot.X,lot.Y,lot.Heading);
            Require(RidgeOrderResult.PreviewSite(funded,build).Stage == RidgeOrderStage.Preview,
                "Foreign build control needs an admissible owner lot");
            var reserve = new Directive(Maneuver.Reserve,0,RidgeStanding.ReserveStep);
            var soloOnly = new Directive(Maneuver.Pause,1);
            int price = funded.Config.Price(Hull.Worker), rare = funded.Config.RareCost(Hull.Worker);
            Require(price > 0 && funded.Stock >= price && funded.Rare >= rare, "Paid control cannot afford training");
            long operation = game.Operation;
            Scenario.Probe(() => DelegatedOrderRetry(openingCut.Restore(),payer,ally,worker.Id,lot),
                $"{nameof(DelegatedOrderRetry)}.{payer}");

            using var log = game.Record();
            using var listener = new TcpListener(IPAddress.Loopback,0);
            listener.Start();
            byte[] invite = Encoding.ASCII.GetBytes(Guid.NewGuid().ToString("N"));
            using var owner = new HostSeat(listener,invite,game,payer);
            using var observer = new HostSeat(listener,invite,game,ally);
            using var peers = new DuelHost.MatchPeers(game);
            var clock = Stopwatch.StartNew();
            var cadence = new HostCadence(Stopwatch.Frequency);
            void Publish() => Require(peers.Publish(cadence,clock,true), "Remapped host missed a private publication");
            Require(peers.Bind(payer,owner.Peer) && peers.Bind(ally,observer.Peer), "Remapped host assignments");
            Publish();
            var ownerView = owner.Read(false);
            var allyView = observer.Read(false);
            owner.Ack(reset:true);
            Require(!peers.Receive(), "Opening confirmation changed remapped seat authority");
            var ownerHeadquarters = Headquarters(ownerView);
            var allyHeadquarters = Headquarters(allyView);
            Require(ownerView.Layout.SameSurvey(opening.Map) && allyView.Layout.SameSurvey(opening.Map) &&
                (ownerHeadquarters.X,ownerHeadquarters.Y,ownerView.HomePad) ==
                    (opening[0].X,opening[0].Y,opening[0].Pad) &&
                (allyHeadquarters.X,allyHeadquarters.Y,allyView.HomePad) ==
                    (opening[2].X,opening[2].Y,opening[2].Pad) &&
                ownerView.SightMask == (1<<payer) && ownerView.ControlMask == (1<<payer) &&
                allyView.SightMask == ((1<<ally)|(1<<payer)) && allyView.ControlMask == allyView.SightMask &&
                allyView.Friendly(payer) && allyView.Hostile(hostile) && allyView.ReportedContact(worker.Id)?.Seat == payer,
                "Seat, geography or grants changed at report admission");
            game.CheckViewerRows(ownerView);
            game.CheckViewerRows(allyView);

            // Use the same local sequence on both players. The ally may direct
            // movement and fire but can neither spend nor inspect the owner's queue.
            observer.WriteBatch((1,reserve),(2,train),(3,build),(4,soloOnly));
            bool decisionsChanged = peers.Receive();
            int decisionInputs = log.InputCount;
            long operationDelta = game.Operation - operation;
            long receivedOrders = observer.Peer.ReceivedOrders;
            Require(decisionsChanged && decisionInputs == 3 && operationDelta == 1 && receivedOrders == 4,
                $"Remap {payer}->{ally} decision fence: changed {decisionsChanged}/True, " +
                $"journal {decisionInputs}/3, operation delta {operationDelta}/1, sequences {receivedOrders}/4, " +
                $"payer active {game.InPlay(payer)}, ally active {game.InPlay(ally)}, " +
                $"payer disconnect '{owner.Peer.Disconnect}', ally disconnect '{observer.Peer.Disconnect}'");
            Publish();
            owner.Read(false);
            var denied = observer.Read(false,out var decisions,1,2,3,4);
            Require(decisions[0].Result.Stage == RidgeOrderStage.Accepted,
                $"Remap {payer}->{ally} own reserve: {decisions[0].Result.Stage}/{decisions[0].Result.Reason}");
            foreach (var (sequence, result) in decisions.Skip(1))
                Require(result.Stage == RidgeOrderStage.Refused && result.Reason == RidgeReason.Unavailable &&
                    result.Ticket == 0 && result.Alloy == 0 && result.Rare == 0,
                    $"Remap {payer}->{ally} denied sequence {sequence}: {result.Stage}/{result.Reason}, " +
                    $"ticket {result.Ticket}, alloy {result.Alloy}, rare {result.Rare}");
            var payerAfterDenial = game.View(payer);
            int unpaidJobs = Headquarters(payerAfterDenial).Jobs.Length;
            Require(denied.Stock == allyView.Stock && denied.Rare == allyView.Rare &&
                denied.KeepAlloy == reserve.X && payerAfterDenial.Stock == ownerView.Stock && unpaidJobs == 0,
                $"Remap {payer}->{ally} after denial: ally stock {denied.Stock}/{allyView.Stock}, " +
                $"rare {denied.Rare}/{allyView.Rare}, reserve {denied.KeepAlloy}/{reserve.X}, " +
                $"payer stock {payerAfterDenial.Stock}/{ownerView.Stock}, jobs {unpaidJobs}/0");
            var expectedInputs = new[] { (Order:reserve, Accepted:true), (Order:train, Accepted:false),
                (Order:build, Accepted:false) };
            for (int i = 0; i < expectedInputs.Length; i++)
            {
                var expected = expectedInputs[i];
                var actual = log.Input(i);
                Require(actual.Order.Equals(expected.Order) && actual.Accepted == expected.Accepted &&
                    actual.Seat == ally && actual.Origin == InputOrigin.Player,
                    $"Remap {payer}->{ally} journal row {i}: {actual.Order.Action}/{expected.Order.Action}, " +
                    $"accepted {actual.Accepted}/{expected.Accepted}, seat {actual.Seat}/{ally}, " +
                    $"origin {actual.Origin}/Player, same payload {actual.Order.Equals(expected.Order)}");
            }

            // The equivalent permutation sends the exact frame twice and
            // reads both receipts. The first closes without requesting a result.
            owner.Write(1,train,retry:payer != 0);
            Require(peers.Receive() && owner.Peer.ReceivedOrders == 1 && owner.Peer.ReportDue &&
                log.InputCount == 4 && log.Input(3).Accepted && log.Input(3).Seat == payer &&
                log.Input(3).Origin == InputOrigin.Player && log.Input(3).Order.Equals(train) &&
                game.Operation == operation + 2,"Missing or repeated authoritative payment");
            var paid = game.View(payer);
            var job = Headquarters(paid).Jobs.Single();
            Require(job.Id > 0 && job.Alloy == price && job.Rare == rare &&
                paid.Stock == ownerView.Stock - price && paid.Rare == ownerView.Rare - rare,
                "Paid ticket does not match the owner's exact debit");
            if (payer != 0)
            {
                Publish();
                var paidView = owner.Read(false,out var receipts,1,1);
                var reserved = receipts[0].Result;
                var shared = observer.Read(false);
                game.CheckViewerRows(shared);
                Require(reserved.Stage == RidgeOrderStage.Reserved && reserved.Ticket == job.Id &&
                    reserved.Alloy == price && reserved.Rare == rare && reserved.Equals(receipts[1].Result) &&
                    paidView.Stock == paid.Stock && Headquarters(paidView).Jobs.Single().Id == job.Id &&
                    shared.ReportedContact(baseId)?.Jobs.Length == 0 &&
                    shared.Stock == allyView.Stock && shared.Rare == allyView.Rare,
                    "Paid receipt was lost, duplicated on authority or disclosed to the ally");
            }
            byte[] paidCut = game.SaveState();
            int oldEpoch = owner.Epoch;
            owner.HangUp(discardUnread:payer == 0);
            Require(peers.Receive() && !game.InPlay(payer) && game.InPlay(ally) &&
                game.Winner == RidgeOutcome.Playing && log.InputCount == 5 &&
                log.Input(4).Seat == payer && log.Input(4).Origin == InputOrigin.Host &&
                log.Input(4).Accepted && log.Input(4).Order.Action == Maneuver.Concede,
                "The postcommit close did not withdraw only the payer");

            using var fresh = new HostSeat(listener,invite,game,payer);
            Require(!peers.Bind(payer,fresh.Peer),"The withdrawn seat could rebind");
            fresh.Write(1,train,epoch:oldEpoch);
            Require(!fresh.Peer.Receive(game,payer,out bool rejoined) && !rejoined &&
                fresh.Peer.Disconnect == "invalid command authority" && fresh.Peer.ReceivedOrders == 0 &&
                log.InputCount == 5,"A fresh connection acquired the withdrawn seat's command history or authority");
            observer.Write(1,reserve);
            Require(!peers.Receive() && log.InputCount == 5 && game.Operation == operation + 3,
                "Surviving connection replayed its own sequence under changed grants");
            Publish();
            var revoked = observer.Read(false,out var repeated,1);
            Require(repeated.Single().Result.Equals(decisions[0].Result) &&
                revoked.SightMask == (1<<ally) && revoked.ControlMask == (1<<ally) &&
                !revoked.InPlay(payer) && revoked.ReportedContact(baseId) == null &&
                revoked.Stock == allyView.Stock && revoked.Rare == allyView.Rare,
                "Grant change disclosed the departed job or changed the surviving receipt");
            game.CheckViewerRows(revoked);
            observer.Write(1,train,epoch:oldEpoch);
            // Inspect admission before the host records a separate Concede.
            // Even an equal generated epoch cannot replace the ally's own seq 1.
            string staleReason = oldEpoch == observer.Epoch ? "retry refused" : "bad command";
            Require(!observer.Peer.Receive(game,ally,out bool changed) && !changed &&
                observer.Peer.Disconnect == staleReason && log.InputCount == 5 &&
                game.Operation == operation + 3,"A stale paid frame crossed connections");

            var restored = Duel.RestoreState(paidCut);
            var recorded = RecordedMatch.Read(log.Capture().Encode());
            recorded.Verify();
            var beforeDebit = recorded.Fork(tick,3);
            var paidAgain = recorded.Fork(tick,4);
            var departed = recorded.Fork(tick,5);
            Require(game.Tick == tick && recorded.InputCount == 5 &&
                beforeDebit.View(payer).Stock == ownerView.Stock &&
                Headquarters(beforeDebit.View(payer)).Jobs.Length == 0 &&
                Headquarters(restored.View(payer)).Jobs.Single().Id == job.Id &&
                restored.SaveState().SequenceEqual(paidAgain.SaveState()) &&
                paidAgain.View(payer).Stock == ownerView.Stock - price &&
                paidAgain.View(payer).Rare == ownerView.Rare - rare &&
                departed.SaveState().SequenceEqual(game.SaveState()),
                "Exact paid and departed cursors did not restore the two wallets and job");
            ObserveFocusTransport($"RemappedPaidOrders/payer-{payer}",new
            {
                Payer=payer,Ally=ally,game.Tick,InitialStock=ownerView.Stock,
                PaidStock=paidAgain.View(payer).Stock,Price=price,recorded.InputCount,InPlay=game.InPlay(payer)
            });
            string delivery = payer == 0 ? "discarded before publication" : "equivalent retry delivered";
            Console.WriteLine($"PASS remapped paid orders {payer}->{ally}, one debit at tick {tick}, {delivery}, grant withdrawn");
        }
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
        using var link = new DuelLink("127.0.0.1", port, token, Side.FarShore, true,
            preparedSurvey:game.View(0).Layout.Survey);
        Wait(listener.Pending, "receipt connection");
        using var peer = new DuelHost.Peer(listener.AcceptTcpClient());
        var invitation = Encoding.ASCII.GetBytes(token);
        Wait(() => peer.CheckInvite(invitation) == true, "receipt admission");
        Require(peer.Bind(game, 0), "receipt assignment");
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
            Require(initial.IsPublished && link.Consume() == initial && link.Consume() == null,
                "opening report was mutable or redelivered");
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
            var held = link.Consume() ?? throw new InvalidOperationException("missing paid publication");
            Require(held.IsPublished && held == link.Latest && Headquarters(held).Jobs.Closed,
                "mutable or detached quiet receipt");
            Require(link.Send(new Directive(Maneuver.CancelJob, baseId, paid.Result.Ticket)), "cancel enqueue");
            Receive(3, true);
            Require(peer.Send(game.View(0)), "cancel batch");
            var cancel = Next();
            var settled = Next();
            Require(cancel.Sequence == 3 && cancel.Result.Stage == RidgeOrderStage.Accepted &&
                !settled.Decision && settled.Result.Stage == RidgeOrderStage.Cancelled &&
                settled.Result.Ticket == paid.Result.Ticket && initial.Stock == game.View(0).Stock, "payment settlement");
            var refund = link.Consume() ?? throw new InvalidOperationException("missing refund publication");
            Require(refund.IsPublished && refund == link.Latest && held != refund && refund.Tick == held.Tick &&
                Headquarters(held).Jobs.Single().Id == paid.Result.Ticket && Headquarters(refund).Jobs.Length == 0 &&
                Headquarters(initial).Jobs.Length == 0, "reused a mutable receipt across same-tick replacement");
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

    private static void CloseBetweenTagAndBody()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start(1);
        using var client = new TcpClient();
        client.Connect((IPEndPoint)listener.LocalEndpoint);
        using var peer = listener.AcceptTcpClient();
        using var input = DuelLink.OpenTransport(client);
        using var output = DuelLink.OpenTransport(client);
        using var reader = new BinaryReader(new BufferedStream(input));
        using var remote = peer.GetStream();
        output.WriteByte(DuelWire.Pulse);
        Require(remote.ReadByte()==DuelWire.Pulse, "duplex control did not send");
        remote.WriteByte(DuelTransport.Report);
        Require(reader.ReadByte()==DuelTransport.Report, "duplex control did not read");
        // End the link at an exact byte boundary, without relying on a race.
        client.Close();
        Require(input.CanRead && output.CanWrite, "closing a link disposed a worker's stream");
        try
        {
            new DuelTransport.Receiver().Read(reader,null,out _);
            throw new InvalidOperationException("published a cancelled report");
        }
        catch (Exception error) when (DuelWire.NetworkError(error)) { }
        Console.WriteLine("PASS cancellation after report tag leaves stream disposal to each worker");
    }

    private static void LostTerminal(Duel duel, DuelLink link, Stream stream)
    {
        using var writer = new BinaryWriter(stream, Encoding.UTF8, true);
        WriteOpening(writer, duel.View(0));
        Wait(() => link.Latest != null, "truncated terminal opening");
        var opening = link.Latest!;
        duel.Step();
        Require(duel.Apply(1, new Directive(Maneuver.Concede)), "truncated terminal fixture");
        var end = duel.View(0);
        using var data = new MemoryStream();
        using var output = new BinaryWriter(data);
        DuelTransport.WriteReport(output, 123, 2, end, end.Events.ToArray(), 0, Array.Empty<(long, RidgeOrderResult)>());
        stream.Write(data.GetBuffer(), 0, (int)data.Length - 1);
        stream.Dispose();
        Wait(() => link.Closed, "lost final volley remained live");
        Require(link.Status.Contains("lost") && link.Latest!.Winner == -1 && link.Latest.EventSerial == 0 &&
            opening.IsPublished && link.Consume() == opening && opening.Events.Length == 0,
            "partial terminal published or silent loss");
        ObserveFocusTransport(nameof(LostTerminal),new
        {
            end.Tick,Sent=end.Winner,Received=link.Latest!.Winner,
            SentEvents=end.Events.Length,ReceivedEvents=link.Latest.Events.Length
        });
        Console.WriteLine("PASS missing final byte disconnects before any launches or the result publish");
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

    // Stage a legitimate widening on a detached opening. Check the player
    // packet independently of the save codec and of the row reader itself.
    private static void WoodlandFrames(DuelView opening)
    {
        var view=RoundTrip(opening,previous:opening);
        int id=Enumerable.Range(0,RidgeFeature.WoodLimit)
            .First(i=>RidgeFeature.IsGrove(i) && RidgeFeature.Exists(view.Layout,i));
        var wood=RidgeFeature.Woodlot(view.Layout,id);
        var cut=new RidgeMap.Cut(wood.X,wood.Y,RidgeFelling.MinWidth);
        var work=new RidgeMap.Cut(cut.X,cut.Y,view.Layout.Scale.MaximumLaneWidth,1);
        view.Layout=view.Layout.ExtendCuts(new[]{cut});
        view.LaneWork=new[]{work};
        var features=view.Features.ToArray();
        features[id]=new RidgeFeature{Seen=true,Health=RidgeFeature.Strength(view.Config,id),WorkTicks=1};
        view.Features=features;
        byte[] bytes=Array.Empty<byte>();
        var copy=RoundTrip(view,w=>bytes=((MemoryStream)w.BaseStream).ToArray(),opening);
        Require(copy.Layout.Cuts.Cuts.Length==1 && copy.Layout.Cuts.Cuts[0].Same(cut) &&
            copy.LaneWork.Length==1 && copy.LaneWork[0].Same(work) && copy.LaneWork[0].Left==1 &&
            copy.Features[id].WorkTicks==1,"widening or grove progress lost on wire");

        using var payload=new MemoryStream();
        using var expected=new BinaryWriter(payload);
        // Finished and pending cuts have signed 32-bit row counts. The
        // feature rows before them still carry 16-bit health and work.
        expected.Write(1); expected.Write(cut.X); expected.Write(cut.Y); expected.Write(cut.Width);
        int pending=checked((int)payload.Length);
        expected.Write(1); expected.Write(work.X); expected.Write(work.Y); expected.Write(work.Width);
        expected.Write(work.Left);
        var rows=payload.ToArray();
        int offset=bytes.AsSpan().IndexOf(rows);
        const int feature=2*sizeof(ushort)+sizeof(byte);
        Require(offset>=RidgeFeature.Limit*feature && offset==bytes.AsSpan().LastIndexOf(rows),
            "missing or ambiguous woodland wire rows");
        int start=offset-RidgeFeature.Limit*feature;
        void BadFeature(int slot,ushort health,byte flags,ushort work,string why)
        {
            Invalid(view,why,w=>
            {
                w.BaseStream.Position=start+slot*feature;
                w.Write(health); w.Write(flags); w.Write(work);
            },copy);
        }
        int own=view.Layout.ServiceId(view.HomePad);
        Require(own>=0 && RidgeFeature.Relay(own),"Expected own service terrain");
        int relay=view.Layout.Homelands.ToArray().Select(p=>view.Layout.ServiceId(p))
            .First(i=>i>=0 && i!=own);
        BadFeature(own,1,3,0,"own relay marked hostile");
        BadFeature(relay,1,0,0,"unseen relay health");
        BadFeature(relay,1,2,0,"hostile relay without sight");
        BadFeature(relay,0,3,0,"disabled hostile relay");
        BadFeature(relay,1,1,1,"clearing progress on relay");
        BadFeature(id,1,3,0,"hostile flag on a grove");
        BadFeature(relay,1,5,0,"foreign relay without a sight grant");
        BadFeature(relay,1,7,0,"relay both friendly and hostile");
        BadFeature(relay,1,9,0,"unknown observation flags");
        BadFeature(id,1,5,0,"sight grant on a grove");
        BadFeature(own,0,5,0,"dead relay still transmitting sight");
        Require(copy.Features[own].RelaySight && copy.Features[own].Seen &&
            !copy.Features[own].HostileRelay,"Own live relay lost sight permission");
        // Deliberate wire staging. Sight of a disabled relay conveys
        // neither firing nor shared sight. A live hostility bit is anonymous.
        DuelView Station(ushort hp,byte flags)=>RoundTrip(view,w=>
        {
            w.BaseStream.Position=start+relay*feature;
            w.Write(hp); w.Write(flags); w.Write((ushort)0);
        },copy);
        var hidden=Station(0,0).Features[relay];
        var dark=Station(0,1).Features[relay];
        Require(!hidden.Seen && !hidden.HostileRelay && !hidden.RelaySight &&
            dark.Seen && !dark.HostileRelay && !dark.RelaySight,"Relay absence or outage granted sight");
        var spotted=Station(1,3);
        Require(spotted.Features[relay].HostileRelay && spotted.Features[relay].Seen &&
            spotted.HomeFor(PairedOpponent(spotted))==-1,"Relay permission revealed a private homeland");
        int progress=offset-(RidgeFeature.Limit-id-1)*feature-sizeof(ushort);
        Require(bytes[progress-1]==1 && bytes[progress]==1 && bytes[progress+1]==0,"grove work width");
        Invalid(view,"hidden grove work",w=>{w.BaseStream.Position=progress-1; w.Write(false);},copy);
        Invalid(view,"woodland report byte overflow",w=>{w.BaseStream.Position=offset+pending; w.Write(int.MaxValue);},copy);
        Invalid(view,"work on an already open lane",w=>{w.BaseStream.Position=offset+rows.Length-2*sizeof(int); w.Write(cut.Width);},copy);
        Invalid(view,"finished work still pending",w=>{w.BaseStream.Position=offset+rows.Length-sizeof(int); w.Write(0);},copy);
        features[id].WorkTicks=ushort.MaxValue+1;
        view.Features=features;
        Invalid(view,"work wrapped to zero before transmission");
        var fresh=RoundTrip(opening,previous:copy);
        Require(fresh.LaneWork.Length==0 && fresh.Layout.Cuts.Cuts.Length==0 && fresh.Features[id].WorkTicks==0 &&
            copy.LaneWork.Length==1 && copy.Features[id].WorkTicks==1,"woodland work escaped its report");
    }

    private static void StateRecovery()
    {
        var game = FrozenGame();
        var start = game.View(0);
        // Solo records both viewpoints, but only its human seat may
        // receive a lobby report. Paired admission exercises both humans.
        var bot=game.View(PairedOpponent(start));
        Require(bot.Solo && RidgeRoster.PairedReport(bot) && !RidgeRoster.PairedLobby(bot,bot.Own,true),
            "Expected a private Solo bot projection");
        Invalid(bot,"Accepted a Solo bot as a live network viewer",previous:bot);
        ParticipantFrames(start);
        WoodlandFrames(start);
        Require(game.Apply(0,new Directive(Maneuver.Reserve,0,20,10)), "same-tick update");
        var middle = game.View(0);
        Require(game.Apply(0,new Directive(Maneuver.Reserve,0,40,10)), "same-tick replacement");
        var last = game.View(0);
        byte[] Packet(DuelView view, long revision, bool gzip, int epoch = 83, long through = 0)
        {
            using var data = new MemoryStream();
            using var compressed = new MemoryStream();
            using var output = new BinaryWriter(data);
            DuelTransport.WriteReport(output, epoch, revision, view, view.Events.ToArray(), through,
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
        Require(game.Apply(0, new Directive(Maneuver.Step)), "prepare newer private report");
        game.Step();
        var later = game.View(0);
        Require(later.Tick > last.Tick && later.ActiveMask == last.ActiveMask, "expected unchanged audience");
        foreach (bool compressed in new[] { false, true })
        {
            var receiver = new DuelTransport.Receiver();
            var first = Packet(start,1,compressed);
            var missing = Packet(middle,2,compressed);
            var current = Packet(last,3,compressed);
            Require(first[0] == (compressed ? DuelTransport.Gzip : DuelTransport.Report), "wrong negotiated codec");
            var prior = Receive(receiver,first,null);
            Reject(() => Receive(receiver,current[..^1],prior),"truncated report");
            Reject(() => Receive(receiver,current,null),"missing private baseline");
            Require(receiver.Revision==1, "partial input advanced baseline");
            Reject(() => Receive(receiver,Packet(last,3,compressed,through:1),prior),"missing outcome");
            var recovered = Receive(receiver,current,prior);
            Require(recovered.Tick==prior.Tick && recovered.KeepAlloy==40 && recovered.KeepRare==10 &&
                prior.KeepAlloy==0 && receiver.Revision==3, "skipped or mutable report");
            Reject(() => Receive(receiver,missing,recovered),"stale report");
            Reject(() => Receive(receiver,current,recovered),"duplicate report");
            Reject(() => Receive(receiver,Packet(last,4,compressed,84),recovered),"changed epoch");
            var published = Receive(receiver,Packet(later,4,compressed),recovered);
            Reject(() => Receive(receiver,Packet(last,5,compressed),recovered),"tick rollback with obsolete private baseline");
            Reject(() => Receive(new DuelTransport.Receiver(),Packet(last,1,compressed),recovered),"foreign opening baseline");
            Require(receiver.Revision == 4 && Receive(receiver,Packet(later,5,compressed),published).Tick == later.Tick,
                "Rejected predecessor displaced the latest report");
            var restart = Receive(new DuelTransport.Receiver(),Packet(last,1,compressed,84),null);
            Require(restart.KeepAlloy==40 && restart.Config.Equals(last.Config), "session did not reset to a full report");
            if (compressed)
            {
                using var body=new MemoryStream();
                body.Write(Packet(start,1,false));
                body.WriteByte(0);
                using var encoded=new MemoryStream();
                var trailing=DuelTransport.Pack(body,encoded).ToArray();
                Require(trailing[0]==DuelTransport.Gzip,"trailing report was not compressed");
                using var clean=new DuelTransport.Receiver();
                Reject(()=>Receive(clean,trailing,null),"bytes past the compressed report body");
                Require(clean.Revision==0 && Receive(clean,first,null).Seat==start.Seat,
                    "malformed report displaced the opening");
                BitConverter.GetBytes(DuelTransport.MaxReport+1).CopyTo(current,1);
                Reject(() => Receive(new DuelTransport.Receiver(),current,null),"oversized output");
            }
        }
        ObserveFocusTransport("StateRecovery/newer-private-report",new
        {
            BeforeTick=last.Tick,later.Tick,BeforeAudience=last.ActiveMask,Audience=later.ActiveMask
        });
        var (seen,returned,scout) = DuelChecks.ScoutSightings();
        foreach (bool gzip in new[] { false, true })
        {
            var receiver = new DuelTransport.Receiver();
            var before = Receive(receiver,Packet(seen,1,gzip),null);
            var after = Receive(receiver,Packet(returned,3,gzip),before);
            Require(before.IsPublished && after.IsPublished && Actor(seen,scout).SameSighting(Actor(before,scout)) &&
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
        void BadSighting(long serial, int tick, long through)
        {
            // Deliberately corrupt a detached sender. Receiver output is
            // sealed, including the validated sighting used for recovery.
            var isolated = returned.WithEvents(returned.Events);
            var rows = returned.Units.ToArray();
            int index = Array.FindLastIndex(rows,c=>!isolated.Reports(c));
            var lastRival = rows[index] = rows[index].Fork();
            isolated.Units = rows;
            lastRival.Sighting=serial;
            lastRival.SeenFrom=tick;
            lastRival.SeenAfter=through;
            Reject(() => Packet(isolated,3,false),"invalid outgoing sighting");
            var corrupt = (byte[])valid.Clone();
            using var patch = new BinaryWriter(new MemoryStream(corrupt));
            patch.Seek(-2*sizeof(long)-sizeof(int),SeekOrigin.End);
            patch.Write(serial);
            patch.Write(tick);
            patch.Write(through);
            Reject(() => Receive(reader,corrupt,initial),"invalid incoming sighting");
            Require(reader.Revision==1 && initial.IsPublished && Actor(initial,scout).SameSighting(Actor(seen,scout)),
                "bad sighting changed the published baseline");
        }
        BadSighting(0,0,0);
        BadSighting(-1,0,0);
        BadSighting(1,-1,0);
        BadSighting(1,returned.Tick+1,0);
        BadSighting(1,0,-1);
        BadSighting(1,0,checked(returned.EventSerial+1));
        BadSighting(1,0,(long)uint.MaxValue+1);
        Require(Actor(Receive(reader,valid,initial),scout).SameSighting(Actor(returned,scout)),
            "valid sighting failed after rejected reports");
        ObserveFocusTransport("StateRecovery/ScoutSightings",new
        {
            BeforeTick=seen.Tick,returned.Tick,Scout=scout,
            BeforeSighting=Actor(seen,scout).Sighting,AfterSighting=Actor(returned,scout).Sighting
        });
        Console.WriteLine("PASS paused scout loss and reacquisition across skipped observation and raw or compressed delivery");
        Scenario.Audience(game);
        var spectator = game.WatchReport(RidgeWatch.All);
        Reject(() => Packet(spectator,1,true),"unfiltered spectator packet");
        OrderOverflow(last);
        Console.WriteLine("PASS full and compressed gap recovery, stale, partial, duplicate, epoch, oversized, spectator and outcome-overflow refusal");
    }

    private static void OrderOverflow(DuelView last)
    {
        var writer = new DuelHost.ViewWriter();
        var ticket = new RidgeOrderResult(last.Tick,0,Headquarters(last).Id,RidgeOrderStage.Destroyed,
            job:new Job{Id=1});
        using var stream = new MemoryStream();
        writer.Start(stream);
        int admission=DuelOrders.OutcomeLimit-DuelOrders.TransitionReserve;
        for (int i=0;i<DuelOrders.OutcomeLimit;i++)
        {
            if (i==admission-1 || i==admission)
                Require(writer.CanDecide==(i<admission),"incorrect admission backpressure");
            Require(writer.Outcome(0,ticket), "premature decision overflow");
        }
        Require(!writer.Outcome(0,ticket) && !writer.CanDecide && !writer.Send(last), "silent decision loss");
        writer.Complete();
        Require(stream.Length==1 && stream.GetBuffer()[0]==DuelTransport.OrderFailure,"missing order delivery failure");
    }

    // The planner ran on the displayed tick. Advance the authority before
    // delivery and compare with individual submissions of those exact slots.
    internal static void FormationConnection(Duel game, Duel control, Directive[] slots, int unknown)
    {
        using var log = Scenario.Record(game,seed:68231);
        using var reference = Scenario.Record(control,seed:68231);
        using var listener = new TcpListener(IPAddress.Loopback,0);
        listener.Start(1);
        string token = Guid.NewGuid().ToString("N");
        using var link = new DuelLink("127.0.0.1", ((IPEndPoint)listener.LocalEndpoint).Port, token, game.View(0).Own,
            false, preparedSurvey:game.View(0).Layout.Survey);
        Wait(listener.Pending,"formation connection");
        using var socket = listener.AcceptTcpClient();
        using var peer = new DuelHost.Peer(socket);
        var invite = Encoding.ASCII.GetBytes(token);
        Wait(() => peer.CheckInvite(invite) == true,"formation admission");
        Require(peer.Bind(game, 0), "formation assignment");
        Require(peer.Send(game.View(0)), "formation opening");
        Wait(() => {
            Require(peer.Receive(game,0,out _) && peer.ReceivedOrders == 0, "formation opening ack");
            return peer.Acknowledged == 1;
        },"formation opening report");
        game.OrderChanged += peer.Notify;
        try
        {
            var issued = slots.ToList();
            var first = slots[0];
            issued.Insert(1,new Directive(Maneuver.March,unknown,first.X,first.Y,flags:first.Flags));
            Require(link.SendFormation(issued,out long sequence)==issued.Count && sequence==1 &&
                link.SubmittedOrders==issued.Count,"formation submission fence");
            int bytes=(issued.Count+1)/2*DuelTransport.CommandBytes;
            Wait(()=>socket.Available>=bytes,"formation burst");
            Require(socket.Available==bytes,"formation expanded into ordinary frames");
            game.Step();
            control.Step();
            Require(peer.Receive(game,0,out bool applied) && applied && peer.ReceivedOrders==issued.Count &&
                peer.ReportDue && link.Latest!.Tick<game.Tick,"formation reordered or assigned at the wrong tick");
            // Delay every receipt until the refused suffix and accepted prefix
            // have both been retried, then submit an independent stop.
            var stop=new Directive(Maneuver.Stop,first.Unit);
            Require(link.Retry(2) && link.Retry(1) && link.Retry(issued.Count) &&
                link.Send(stop,out long last) && last==issued.Count+1,"formation retry enqueue");
            issued.Add(stop);
            Wait(()=>{
                Require(peer.Receive(game,0,out _),"formation retry rejected");
                return peer.ReceivedOrders==issued.Count;
            },"formation retry fence");
            Require(peer.Send(game.View(0)),"formation decision report");
            Wait(()=>link.Latest?.Tick==game.Tick,"formation decisions");
            int accepted=0;
            for (int i=0;i<issued.Count;i++)
            {
                if (control.Apply(0,issued[i],out var expected)) accepted++;
                Require(link.TryReadReceipt(out var item) && item.Sequence==i+1 && item.Order.Equals(issued[i]) &&
                    item.Result.Equals(expected) && item.Result.Seat==0 && item.Result.Tick==game.Tick &&
                    !link.Retry(i+1),"lost, reordered or repeated formation decision "+i);
                if (i==1) Require(expected.Stage==RidgeOrderStage.Refused && expected.Reason==RidgeReason.Unavailable &&
                    expected.Actor==0 && expected.Ticket==0,"unknown member disclosure");
            }
            Require(accepted>=slots.Length && !link.TryReadReceipt(out _) && link.SubmittedOrders==peer.ReceivedOrders &&
                log.InputCount==issued.Count,"formation count, acceptance or duplicate mismatch");
            game.Step();
            control.Step();
            var archive=log.Capture().Encode();
            var restored=RecordedMatch.Read(archive);
            restored.Verify();
            Require(archive.SequenceEqual(reference.Capture().Encode()) &&
                game.SaveState().SequenceEqual(restored.Fork(game.Tick).SaveState()) &&
                game.SaveState().SequenceEqual(control.SaveState()),"formation replay, state or RCM drift");
            Console.WriteLine($"PASS {WireLabel} TCP frozen formation {slots.Length} + 1 unavailable, {bytes} bytes vs "+
                $"{(issued.Count-1)*DuelTransport.CommandBytes}, 3 retries, stop, ordered decisions and byte-identical RCM");
        }
        finally { game.OrderChanged -= peer.Notify; }
    }

    internal static void FormationBudget(Duel game, Directive first, Directive second, bool malformed)
    {
        using var log=Scenario.Record(game,seed:68231);
        using var listener=new TcpListener(IPAddress.Loopback,0);
        listener.Start(1);
        using var client=new TcpClient(AddressFamily.InterNetwork) { NoDelay=true,ReceiveTimeout=2500 };
        client.Connect((IPEndPoint)listener.LocalEndpoint);
        using var socket=listener.AcceptTcpClient();
        using var peer=new DuelHost.Peer(socket);
        var token=Encoding.ASCII.GetBytes(Guid.NewGuid().ToString("N"));
        using var stream=client.GetStream();
        using var writer=new BinaryWriter(stream,Encoding.UTF8,true);
        writer.Write(DuelWire.Version); writer.Write(token); writer.Write((byte)game.View(0).Own);
        DuelTransport.WriteCapabilities(writer);
        Wait(()=>peer.CheckInvite(token)==true, "formation admission");
        Require(peer.Bind(game, 0), "formation budget assignment");
        Require(peer.Send(game.View(0)),"initial formation view");
        using var reader=new BinaryReader(stream,Encoding.UTF8,true);
        Require(reader.ReadByte()==DuelTransport.Report,"initial formation report type");
        using var report=new DuelTransport.Receiver(preparedSurvey:game.View(0).Layout.Survey);
        _=report.Read(reader,null,out _);
        using var frame=new MemoryStream();
        using var encode=new BinaryWriter(frame);
        DuelTransport.WritePair(encode,report.Epoch,1,first,second);
        var pair=frame.ToArray();
        if (malformed)
        {
            // Corrupt the second Y only. No first member can be admitted.
            BitConverter.GetBytes(int.MinValue).CopyTo(pair,pair.Length-sizeof(int));
            writer.Write(pair,0,pair.Length-1);
            Wait(()=>socket.Available==pair.Length-1,"partial formation frame");
            Require(peer.Receive(game,0,out bool changed) && !changed && log.InputCount==0,"accepted short pair");
            writer.Write(pair[^1]);
            Wait(()=>socket.Available==pair.Length,"invalid formation frame");
            Require(!peer.Receive(game,0,out _) && peer.ReceivedOrders==0 && log.InputCount==0,
                "malformed suffix admitted a prefix");
            return;
        }
        // Leave just one slot for a pair, followed by its two exact retries
        // and a fresh order. A complete frame survives an orderly half-close.
        encode.Write(pair);
        DuelTransport.WriteCommand(encode,report.Epoch,3,new Directive(Maneuver.Stop,second.Unit));
        frame.WriteTo(stream);
        client.Client.Shutdown(SocketShutdown.Send);
        Wait(()=>socket.Available>=DuelTransport.CommandBytes,"first formation pair");
        foreach (int invalid in new[]{-1,0,DuelOrders.Window+1})
        {
            try { peer.Receive(game,0,out _,invalid); }
            catch (ArgumentOutOfRangeException error) when (error.ParamName=="allowance") { continue; }
            throw new InvalidOperationException($"Accepted invalid poll allowance {invalid}");
        }
        Require(peer.ReceivedOrders==0 && log.InputCount==0,"invalid allowance consumed a command");
        Require(peer.Receive(game,0,out bool split,allowance:1) && split &&
            peer.ReceivedOrders==1 && log.InputCount==1,"pair exceeded per-poll command budget");
        game.Step();
        Wait(()=>{
            Require(peer.Receive(game,0,out _,DuelOrders.Window),"pair tail or exact retry lost");
            return peer.ReceivedOrders==3;
        },"fresh order after split pair");
        Wait(()=>!peer.Receive(game,0,out _),"formation half-close");
        Require(peer.Disconnect=="input closed" && log.InputCount==3,"pair retry or disconnect fence lost");
        var replay=RecordedMatch.Read(log.Capture().Encode());
        replay.Verify();
        Require(game.SaveState().SequenceEqual(replay.Fork(game.Tick).SaveState()),"split pair restore drift");
        Console.WriteLine($"PASS {WireLabel} pair split at host budget, retries, independent stop and disconnect");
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
        // Corrupt one field of a complete hello. A hand-written frame can
        // silently become a short read when a capability is added.
        using var hello=new MemoryStream();
        using var offer=new BinaryWriter(hello);
        DuelTransport.WriteCapabilities(offer);
        var wrongCapacity=hello.ToArray();
        Require(wrongCapacity.Length==DuelTransport.CapabilityBytes &&
            BitConverter.ToInt32(wrongCapacity,sizeof(int))==RidgeCapacity.Mobile,
            "Capacity test requires a complete live offer");
        var wrongRoster=(byte[])wrongCapacity.Clone();
        BitConverter.GetBytes(RidgeCapacity.Participants-1).CopyTo(wrongRoster,4*sizeof(int));
        using(var probe=new BinaryReader(new MemoryStream(wrongRoster,false)))
            Require(!DuelTransport.Compatible(probe,out _,out _),"undersized participant catalogue admitted");
        BitConverter.GetBytes(RidgeCapacity.Mobile+1).CopyTo(wrongCapacity,sizeof(int));
        send.Write(wrongCapacity);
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

        // Same complete offer as the accepted sender below, differing only
        // in wire version. A short hello could be rejected for the wrong reason.
        using(var legacy=new TcpClient(AddressFamily.InterNetwork) {NoDelay=true,ReceiveTimeout=1500})
        {
            legacy.Connect((IPEndPoint)listener.LocalEndpoint);
            using var denied=new DuelHost.Peer(listener.AcceptTcpClient());
            using var old=new BinaryWriter(legacy.GetStream());
            old.Write(0x36334C44u); old.Write(token); old.Write((byte)Side.Custodians);
            DuelTransport.WriteCapabilities(old);
            Wait(()=>denied.CheckInvite(token)==false,"retired woodland packet accepted");
            Require(denied.AdmittedAt==0 && legacy.GetStream().ReadByte()==DuelWire.Denied,
                "retired peer occupied a seat");
        }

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

    private static void OutcomeEnvelope(Duel game,DuelHost.Commands history,RidgeOrderResult paid)
    {
        var owner=game.View(0);
        using var frame=new MemoryStream();
        using var writer=new BinaryWriter(frame);
        using var reader=new BinaryReader(frame);
        DuelTransport.WriteReport(writer,1,1,owner,owner.Events.ToArray(),1,new[]{(1L,paid)});
        using var receiver=new DuelTransport.Receiver();
        // Advertise a legal cursor without its rows. Reject before accepting
        // a revision or reserving the advertised result table.
        void Set(int count)
        {
            frame.Position=sizeof(byte)+sizeof(int)+sizeof(long);
            writer.Write((long)count);
            writer.Write(count);
            frame.Position=0;
            Require(reader.ReadByte()==DuelTransport.Report,"outcome frame");
        }
        Set(DuelOrders.OutcomeLimit);
        bool rejected=false;
        try { receiver.Read(reader,null,out _,bounded:true); }
        catch(InvalidDataException) { rejected=true; }
        Require(rejected && receiver.Revision==0,"undersized result table advanced report");
        // Pin the deployed 38-byte row independently of the codec.
        long row=frame.Length-38;
        frame.Position=row;
        Require(reader.ReadInt64()==1 && reader.ReadInt32()==paid.Tick && reader.ReadInt32()==paid.Unit &&
            reader.ReadByte()==3 && reader.ReadByte()==0 && reader.ReadInt32()==paid.Ticket &&
            reader.ReadInt32()==paid.Alloy && reader.ReadInt32()==paid.Rare &&
            reader.ReadInt32()==0 && reader.ReadInt32()==1,"JOB1 paid row changed");
        void Origin(long sequence,byte stage)
        {
            frame.Position=row;
            writer.Write(sequence);
            frame.Position=row+16;
            writer.Write(stage);
            Set(1);
        }
        void Reject(long sequence,byte stage)
        {
            Origin(sequence,stage);
            try { receiver.Read(reader,null,out _,bounded:true); }
            catch(InvalidDataException) when(receiver.Epoch==0 && receiver.Revision==0) { return; }
            throw new InvalidOperationException("JOB1 receipt crossed decision and job origins");
        }
        Reject(1,7); // A cancellation settlement cannot answer a submission.
        Reject(0,1); // An ordinary acceptance needs a submission sequence.
        Origin(1,3);
        receiver.Read(reader,null,out var rows,bounded:true);
        Require(receiver.Revision==1 && rows.Length==1 && rows[0].Sequence==1 && rows[0].Result.Equals(paid),
            "paid receipt changed after exact frame recovery");

        // Exercise the real authority for a quoted cancellation and its settlement.
        var transitions=new List<RidgeOrderResult>();
        var cancel=new Directive(Maneuver.CancelJob,paid.Unit,paid.Ticket);
        long submission=history.Received+1;
        game.OrderChanged+=transitions.Add;
        bool decided=history.Decide(game,0,submission,cancel,out bool accepted,out var decision);
        game.OrderChanged-=transitions.Add;
        Require(decided && accepted && transitions.Count==1,"JOB1 cancellation did not issue one transition");
        var settlement=transitions[0];
        var afterCancellation=game.View(0);
        frame.SetLength(0);
        frame.Position=0;
        bool senderRefused=false;
        try { DuelTransport.WriteReport(writer,1,1,afterCancellation,afterCancellation.Events.ToArray(),1,
            new[]{(submission,settlement)}); }
        catch(InvalidDataException) { senderRefused=true; }
        Require(senderRefused,"JOB1 sender labelled a settlement as a decision");
        frame.SetLength(0);
        frame.Position=0;
        DuelTransport.WriteReport(writer,1,1,afterCancellation,afterCancellation.Events.ToArray(),2,
            new[]{(submission,decision),(0L,settlement)});
        frame.Position=0;
        Require(reader.ReadByte()==DuelTransport.Report,"JOB1 cancellation frame");
        using var cancelled=new DuelTransport.Receiver();
        var after=cancelled.Read(reader,null,out rows,bounded:true);
        Require(rows.Length==2 && rows[0].Sequence==submission && rows[1].Sequence==0 &&
            rows[0].Result.Stage==RidgeOrderStage.Accepted && !rows[0].Result.Settled &&
            rows[1].Result.Stage==RidgeOrderStage.Cancelled && rows[1].Result.Settled &&
            rows[0].Result.Ticket==paid.Ticket && rows[1].Result.Ticket==paid.Ticket &&
            rows[0].Result.Alloy==paid.Alloy && rows[1].Result.Alloy==paid.Alloy &&
            after.Stock==owner.Stock+paid.Alloy && after.Rare==owner.Rare+paid.Rare &&
            !Headquarters(after).Jobs.ToArray().Any(j=>j.Id==paid.Ticket),
            "JOB1 cancellation acceptance and settlement lost their distinct origins");
    }

    private static void OutcomeFields(Duel game,RidgeOrderResult earlier)
    {
        byte[] Packet(DuelView view,long revision,params (long Sequence,RidgeOrderResult Result)[] results)
        {
            using var stream=new MemoryStream();
            using var writer=new BinaryWriter(stream);
            DuelTransport.WriteReport(writer,1,revision,view,view.Events.ToArray(),results.Length,results);
            return stream.ToArray();
        }

        DuelView Read(DuelTransport.Receiver receiver,DuelView? prior,byte[] bytes,
            out (long Sequence,RidgeOrderResult Result)[] results)
        {
            using var reader=new BinaryReader(new MemoryStream(bytes,false));
            Require(reader.ReadByte()==DuelTransport.Report,"JOB1 field frame");
            return receiver.Read(reader,prior,out results,bounded:true);
        }

        int queue=RidgeConfig.IndexOf("queueLimit");
        Require(game.Apply(0,new Directive(Maneuver.Tune,queue,1,game.ConfigRevision)),"JOB1 reduce future queue");
        var opening=game.View(0);
        int producer=Headquarters(opening).Id;
        var job=Headquarters(opening).Jobs.Single();
        Require(earlier.Unit==producer && earlier.Ticket==job.Id && earlier.Pending==2 &&
            opening.Config.QueueLimit==1,"JOB1 historical queue fixture");
        using var equivalent=new DuelTransport.Receiver(preparedSurvey:opening.Layout.Survey);
        Read(equivalent,null,Packet(opening,1,(2L,earlier)),out var lowered);
        Require(lowered.Single().Result.Equals(earlier),"JOB1 historical depth was mistaken for the new setting");

        // A refusal may echo a malformed request field. A later job
        // transition always names an actor in the physical ID domain.
        var client=new DuelOrders();
        var history=new DuelHost.Commands();
        long sequence=client.Enqueue(new Directive(Maneuver.Stop,int.MinValue));
        Require(history.Decide(game,0,sequence,client.Dequeue().Order,out bool applied,out var refusal) &&
            !applied && refusal.Unit==int.MinValue && refusal.Stage==RidgeOrderStage.Refused,
            "JOB1 refused request did not preserve the submitted field");

        var changes=new List<RidgeOrderResult>();
        game.OrderChanged+=changes.Add;
        try
        {
            Require(game.Apply(0,new Directive(Maneuver.Pause,0)),"JOB1 resume paid work");
            for(int i=0;i<job.Duration+job.DeployTicks+Duel.Rate && changes.Count==0;i++) game.Step();
            var completed=changes.Single();
            var occupied=game.View(0);
            Require(completed.Stage==RidgeOrderStage.Completed && completed.Unit==producer &&
                completed.Ticket==job.Id && completed.Pending==0 && completed.Actor!=producer &&
                occupied.Units.Any(c=>c.Id==completed.Actor && c.Seat==0 && c.Kind==Hull.Worker),
                "JOB1 actual deployment");
            using var immediate=new DuelTransport.Receiver(preparedSurvey:opening.Layout.Survey);
            Read(immediate,null,Packet(occupied,1,(0L,completed)),out var timely);
            Require(timely.Single().Result.Equals(completed),"JOB1 live deployment round trip");

            Require(game.Apply(0,new Directive(Maneuver.Train,producer,(int)Hull.Worker)),"JOB1 replacement ticket");
            var replacement=changes.Last();
            // Stage both casualties, then let the production tick settle
            // the replacement ticket and remove the producer and recruit.
            game.StrikeSite(producer);
            game.StrikeSite(completed.Actor);
            game.Step();
            var destroyed=changes.Last();
            var late=game.View(0);
            Require(destroyed.Stage==RidgeOrderStage.Destroyed && destroyed.Unit==producer &&
                destroyed.Ticket==replacement.Ticket && destroyed.Pending==0 &&
                late.Units.All(c=>c.Id!=producer && c.Id!=completed.Actor),"JOB1 producer loss and expired recruit");

            using var receiver=new DuelTransport.Receiver(preparedSurvey:opening.Layout.Survey);
            var prior=Read(receiver,null,Packet(opening,1),out _);
            byte[] good=Packet(late,2,(sequence,refusal),(0L,completed),(0L,destroyed));
            // The two last outcomes are 38-byte rows. Mutate just one field
            // in each control after an earlier good outcome has been decoded.
            int completedAt=good.Length-2*38, destroyedAt=good.Length-38;
            void Reject(int at,int value,string field)
            {
                byte[] bad=(byte[])good.Clone();
                System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(bad.AsSpan(at),value);
                try
                {
                    var view=Read(receiver,prior,bad,out var results);
                    client.Publish(results,view);
                }
                catch(InvalidDataException error) when(error.Message=="Invalid order outcome.")
                {
                    Require(receiver.Epoch==1 && receiver.Revision==1 && !client.TryRead(out _),
                        $"JOB1 {field} partially advanced the report or receipts");
                    return;
                }
                throw new InvalidOperationException($"JOB1 accepted an impossible {field}");
            }
            int beyondId=checked(late.ActorIdLimit+1);
            int beyondPaid=checked(1+RidgeCapacity.MobilePerSeat(late.SeatCount,late.Layout.Scale.Profile,0));
            Reject(completedAt+12,beyondId,"producer encoding");
            Reject(completedAt+30,beyondId,"deployed actor encoding");
            Reject(completedAt+30,producer,"deployed actor aliasing the producer");
            Reject(completedAt+34,beyondPaid,"paid queue depth");
            Reject(destroyedAt+34,1,"queue depth on a destroyed producer");

            var accepted=Read(receiver,prior,good,out var decoded);
            client.Publish(decoded,accepted);
            Require(receiver.Revision==2 && client.TryRead(out var rejected) && rejected.Result.Equals(refusal) &&
                client.TryRead(out var delivery) && !delivery.Decision && delivery.Result.Equals(timely[0].Result) &&
                client.TryRead(out var loss) && !loss.Decision && loss.Result.Equals(destroyed) &&
                !client.TryRead(out _),"JOB1 valid batch lost a decision or expired origin after refusal");
            ObserveFocusTransport("CommandHistory/paid-completion-and-destruction",new
            {
                late.Tick,CompletionTick=occupied.Tick,Completed=completed.Stage.ToString(),
                Destroyed=destroyed.Stage.ToString(),Worker=completed.Actor,Producer=producer,
                CompletedTicket=completed.Ticket,DestroyedTicket=destroyed.Ticket
            });
        }
        finally { game.OrderChanged-=changes.Add; }
        Console.WriteLine("PASS JOB1 role-specific actor and queue fields, delayed settlements, and rejection before publication");
    }

    // Exercise the real client queue and packet codec. These are command
    // IDs, not a synthetic population or evidence of sustained simulation.
    private static void FormationWindow()
    {
        int members=RidgeCapacity.Walkers;
        var rows=Enumerable.Range(1,members)
            .Select(id=>new Directive(Maneuver.March,id,id,0)).ToList();
        var pending=new DuelOrders();
        rows.Add(new Directive(Maneuver.March,members+1));
        Require(pending.EnqueueFormation(rows,out _)==0 && pending.Submitted==0,
            "oversized formation reached wire");
        rows.RemoveAt(members);
        Require(pending.EnqueueFormation(rows,out long first)==members && first==1 &&
            pending.Fits(1),"last shared formation or reserved resume slot lost");
        var resume=new Directive(Maneuver.Pause,0);
        while(pending.Count<RidgeCapacity.Wire.Orders) pending.Enqueue(resume);
        bool refused=false;
        try { pending.Enqueue(resume); } catch(InvalidOperationException) { refused=true; }
        Require(refused && pending.Submitted==RidgeCapacity.Wire.Orders && !pending.Fits(1),
            "queue overclaim advanced the sequence");
        using var bytes=new MemoryStream(DuelTransport.CommandBytes);
        using var output=new BinaryWriter(bytes);
        using var reader=new BinaryReader(bytes);
        long sequence=1;
        while(pending.Count>0)
        {
            bytes.SetLength(0);
            pending.WriteNext(output,1);
            bytes.Position=0;
            var pair=DuelTransport.ReadCommand(reader);
            Require(pair.Sequence==sequence && pair.Epoch==1 && bytes.Position==bytes.Length &&
                pair.Order.Equals(sequence<=members ? rows[(int)sequence-1] : resume),
                "split formation order drift");
            ++sequence;
            if(pair.Next is Directive second)
            {
                Require(sequence<=members && second.Equals(rows[(int)sequence-1]),"split formation tail drift");
                ++sequence;
            }
        }
        Require(sequence==pending.Submitted+1 && !pending.Retry(sequence) &&
            pending.Retry(1) && pending.Dequeue().Order.Equals(rows[0]) &&
            pending.Retry(members) && pending.Dequeue().Order.Equals(rows[^1]) &&
            pending.Retry(sequence-1) && pending.Dequeue().Order.Equals(resume),
            "unissued retry or wrong member in client retry history");
    }

    internal static void TransportChecks()
    {
        FormationWindow();
        DuelChecks.WireSeatBounds();
        CommandHistory();
        MixedPeers();
        Scenario.Probe(HostElapsedPartitions);
        RemappedPaidOrders();
        StateRecovery();
        DuelChecks.SightShot();
        AdmissionChecks();
        ReceiptConnection();
        ReceiptPressure();
        CloseBetweenTagAndBody();
        VolleyConnection(Duel.RidgeVolleyFixture(), LostTerminal);
        ZeroProgress();
    }
}

namespace Crossing
{
    public sealed partial class Duel
    {
        // Operation advances on accepted orders even when an observer cannot
        // see their effects. Comparing just the tick or resulting packets can
        // therefore miss a controller reading after an earlier bot submitted.
        private static readonly ConditionalWeakTable<Duel,Action<DuelView>> controllerChecks = new();

        partial void PreparedController(ControllerInput input)
        {
            if (controllerChecks.TryGetValue(this, out var check)) check(input.Retain().Rules);
        }

        internal DuelView[] CheckControllerCut(Action advance)
        {
            int tick = Tick;
            long cut = Operation;
            var inputs = new List<DuelView>();
            controllerChecks.Add(this, view =>
            {
                if (view.Tick != tick || Operation != cut)
                    throw new InvalidOperationException($"Controller {view.Seat} read tick {view.Tick}, operation {Operation}, expected {tick}/{cut}");
                CheckViewerRows(view);
                inputs.Add(view);
            });
            try { advance(); }
            finally { controllerChecks.Remove(this); }
            return inputs.ToArray();
        }
    }

    public static partial class DuelChecks
    {
        // A smaller reader can admit every mobile and every building
        // separately but still be one place short for the issuing owner.
        internal static void WireSeatBounds()
        {
            var profile=RidgeCapacity.Resolve(16,2);
            var scale=RidgeScale.Default.WithProfile(profile);
            var rules=profile.Settings(CapacityRules(("capacity",10),("siteLimit",2)));
            var game=new Duel(new RidgeDeployment(new RidgeRoster(MatchFixtures.People(3)),
                RidgeMap.Reference.WithScale(scale),rules));
            CommitRoster(game);
            game.StageSiteRows();
            Order(game,0,Maneuver.Train,Own(game,0,Hull.Base).Id,(int)Hull.Worker);
            var owner=game.View(0);
            byte[] packet=SeatPacket(owner,out var accepted);
            Require(accepted.Units.Count(c=>c.Seat==0)==11 &&
                accepted.Units.Where(c=>c.Seat==0).Sum(c=>c.Queued)==1,
                "three-seat final paid place changed");

            // Require rejection inside the actual contact section before
            // any unrelated mismatch in later profile fields can mask it.
            using var section=new MemoryStream();
            using var writer=new BinaryWriter(section);
            int last=0;
            foreach(var actor in owner.Contacts)
            {
                DuelWire.WriteContact(writer,owner,actor);
                if(actor.Seat==0) last=checked((int)section.Length);
            }
            int offset=packet.AsSpan().IndexOf(section.ToArray());
            Require(offset>0 && last>0,"missing production contact section");
            var smaller=RidgeCapacity.Resolve(15,2);
            Require(smaller.Walkers/3==10 && smaller.Sites==2 && smaller.Contacts/3==11,
                "combined-only control must admit both separate limits");
            using var bytes=new MemoryStream(packet,false);
            using var reader=new BinaryReader(bytes);
            Require(reader.ReadByte()==DuelWire.Playing,"missing publication tag");
            try { DuelWire.ReadView(reader,scale:RidgeScale.Default.WithProfile(smaller)); }
            catch(InvalidDataException) when(bytes.Position==offset+last) { return; }
            throw new InvalidOperationException("Undersized reader accepted the final paid owner claim");
        }

        private const int SightShotSeed=615;
        private const string SightShotRecipe="sight-shot-approach";
        internal sealed record SightShotInputs(int Tick,int Draw,int West,int East,(int X,int Y) Left,
            (int X,int Y) Centre,(int X,int Y) Right,ulong Survey);

        private static RidgeConfig SightShotRules()
        {
            int sight=GridField("sightPercent");
            int speed=GridField("Patrol.speedMm");
            // The surveyed deck can slope. Neutralize the downhill sight bonus
            // for this simultaneous first-contact control, keeping real terrain.
            return Preset((sight,50),(GridField("rangePercent"),150),(GridField("weatherTicks"),0),
                (GridField("highSight"),0),(speed,RidgeConfig.Setting(speed).Max),(GridField("speedPercent"),200));
        }

        internal static (Duel Game,SightShotInputs Inputs) AuthorSightShot()
        {
            var config=SightShotRules();
            var survey=Scenario.Situation.Proposals(RidgeMap.Generate(SightShotSeed,true,config.CoverCount));
            int half=(config.Sight(Hull.Patrol)+config.Range(Hull.Patrol))/4;
            Require(config.TrySet(GridField("highSight"),RidgeConfig.Standard.HighSight,out var downhill),
                "Could not prepare downhill sight rules");
            var original=new Duel(Arena.Ridge,Side.FarShore,Side.Custodians,config,survey:survey);
            var originalLane=NetworkChecks.FiringLane(original.View(0).Layout,Hull.Patrol,half,crossing:true);
            if(TrySightShotApproach(original,downhill,originalLane.West,originalLane.Middle,originalLane.East) is { } first)
                return first;

            // A ray-clear crossing does not imply a traversable approach.
            // Keep the original draw and deck above as the explicit control,
            // then rank alternatives on the same survey and private deposits.
            // A flat or east-facing deck can support the reciprocal
            // control but cannot test a first shot from higher ground.
            // Keep offset choices within one clearance cell of each
            // reciprocal lane, using the actual deck line for both actors.
            var spans=(from i in Enumerable.Range(0,survey.SpanCount)
                where survey.Open(i)
                let x=survey.SpanX(i)
                from offset in new[]{0,-RidgeLayout.Clearance,RidgeLayout.Clearance}
                let left=x-half+offset
                let right=x+half+offset
                let lane=(Left:(X:left,Y:(int)Math.Round(survey.SpanYAt(i,left))),
                    Centre:(X:x,Y:survey.SpanY(i)),Right:(X:right,Y:(int)Math.Round(survey.SpanYAt(i,right))))
                where SightShotLane(survey,config,lane.Left,lane.Centre,lane.Right)
                let lead=DownhillSightLead(survey,downhill,lane.Left,lane.Centre,lane.Right)
                where lead>0
                orderby lead descending
                select lane).ToArray();
            Require(spans.Length>0,$"No reciprocal firing deck with a west downhill opportunity on {survey.Code}");
            long Distance(int draw,((int X,int Y) Left,(int X,int Y) Centre,(int X,int Y) Right) lane)
            {
                var (west,east)=survey.PairedHomes(draw);
                var a=survey.Pad(west);
                var b=survey.Pad(east);
                return Math.Max(Math.Abs((long)a.X-lane.Left.X)+Math.Abs((long)a.Y-lane.Left.Y),
                    Math.Abs((long)b.X-lane.Right.X)+Math.Abs((long)b.Y-lane.Right.Y));
            }
            foreach(int draw in Enumerable.Range(0,survey.PairedDrawCount).OrderBy(i=>spans.Min(lane=>Distance(i,lane))))
            {
                Duel d;
                try
                {
                    d=draw==original.StartDraw ? original :
                        new Duel(Arena.Ridge,Side.FarShore,Side.Custodians,config,survey:survey,deployments:draw);
                }
                catch(ArgumentException error) when(RidgeMap.IsUnavailable(error))
                {
                    Console.WriteLine($"Sight-shot control {survey.Code}/{draw}: {error.Message}");
                    continue;
                }
                if(d.StartDraw!=draw)
                {
                    Console.WriteLine($"Sight-shot control {survey.Code}/{draw}: assigned draw {d.StartDraw}");
                    continue;
                }
                foreach(var lane in spans.OrderBy(lane=>Distance(draw,lane)))
                {
                    if(ReferenceEquals(d,original) && (lane.Left,lane.Centre,lane.Right)==originalLane) continue;
                    if(TrySightShotApproach(d,downhill,lane.Left,lane.Centre,lane.Right) is { } candidate) return candidate;
                }
            }
            throw new InvalidOperationException($"No sight-shot deck on {survey.Code} has legal Guard approaches for both seats.");
        }

        private static bool SightShotLane(RidgeMap map,RidgeConfig config,(int X,int Y) left,
            (int X,int Y) centre,(int X,int Y) right)
        {
            long dx=right.X-left.X,dy=right.Y-left.Y,range=config.Range(Hull.Patrol),sight=config.Sight(Hull.Patrol);
            return RidgeConvoy.Fits(map,Hull.Patrol,left.X,left.Y) && RidgeConvoy.Fits(map,Hull.Patrol,centre.X,centre.Y) &&
                RidgeConvoy.Fits(map,Hull.Patrol,right.X,right.Y) && map.Clear(left.X,left.Y,right.X,right.Y) &&
                map.FireLine(left.X,left.Y,right.X,right.Y) && map.FireLine(right.X,right.Y,left.X,left.Y) &&
                dx*dx+dy*dy>sight*sight && dx*dx+dy*dy<range*range;
        }

        private static int DownhillSightLead(RidgeMap map,RidgeConfig config,(int X,int Y) left,
            (int X,int Y) centre,(int X,int Y) right)
        {
            int sight=config.Sight(Hull.Patrol);
            int dx=centre.X-left.X,dy=centre.Y-left.Y;
            int samples=1+Math.Max(Math.Abs(dx),Math.Abs(dy))/(RidgeLayout.Clearance/4);
            int lead=0;
            for(int i=1;i<=samples;i++)
            {
                int x=left.X+dx*i/samples,y=left.Y+dy*i/samples;
                int ahead=right.X-x-sight;
                if(ahead<=lead) continue;
                long rx=right.X-x,ry=right.Y-y;
                int reach=RidgeTactics.Elevated(config,map,x,y,right.X,right.Y,sight);
                if(rx*rx+ry*ry<=(long)reach*reach && map.Clear(x,y,right.X,right.Y) &&
                    map.FireLine(x,y,right.X,right.Y)) lead=ahead;
            }
            return lead;
        }

        private static (Duel Game,SightShotInputs Inputs)? TrySightShotApproach(Duel d,RidgeConfig downhill,(int X,int Y) left,
            (int X,int Y) centre,(int X,int Y) right)
        {
            var map=d.View(0).Layout;
            if(!SightShotLane(map,d.Config,left,centre,right))
            {
                Console.WriteLine($"Sight-shot control {map.Code}/{d.StartDraw} deck {centre}: invalid firing lane");
                return null;
            }
            int west=Own(d,0,Hull.Patrol).Id, east=Own(d,1,Hull.Patrol).Id;
            (int X,int Y)? Start(int seat,int id,(int X,int Y) goal)
            {
                var view=d.View(seat);
                var guard=Actor(d,seat,id);
                var route=RidgeConvoy.PlanLeg(null,view.Layout,Hull.Patrol,guard.X,guard.Y,goal.X,goal.Y);
                if(route.AsStack() is not { } trail)
                {
                    Console.WriteLine($"Sight-shot control {map.Code}/{d.StartDraw} deck {centre} seat {seat}: " +
                        $"{route.Resolution} from {(guard.X,guard.Y)} to {goal}");
                    return null;
                }
                var points=trail.ToArray();
                for(int j=points.Length-1;j>=0;j--)
                {
                    var prior=j==0 ? (guard.X,guard.Y) : points[j-1];
                    int dx=points[j].X-prior.X,dy=points[j].Y-prior.Y;
                    int count=1+Math.Max(Math.Abs(dx),Math.Abs(dy))/RidgeLayout.Clearance;
                    for(int i=count;i>0;i--)
                    {
                        int x=prior.X+(int)((long)i*dx/count),y=prior.Y+(int)((long)i*dy/count);
                        if(RidgeHomestead.CanPlaceCrew(view,id,x,y) &&
                            RidgeConvoy.Clear(view.Layout,Hull.Patrol,x,y,points[j].X,points[j].Y)) return (x,y);
                    }
                }
                Console.WriteLine($"Sight-shot control {map.Code}/{d.StartDraw} deck {centre} seat {seat}: no legal founding stand");
                return null;
            }
            if(Start(0,west,left) is not { } a || Start(1,east,right) is not { } b) return null;
            if(DownhillSightLead(map,downhill,left,centre,right)==0)
            {
                Console.WriteLine($"Sight-shot control {map.Code}/{d.StartDraw} deck {centre}: no west downhill sight");
                return null;
            }

            // Only the selected pair starts a journal and issues orders.
            // Both Guards must reach the actual deck by ordinary marching.
            Scenario.Record(d,seed:SightShotSeed,openingTerrain:d.CheckpointTerrain);
            Scenario.Order(d,0,new Directive(Maneuver.FoundHome,west,a.X,a.Y,flags:OrderFlags.Exact));
            Scenario.Order(d,1,new Directive(Maneuver.FoundHome,east,b.X,b.Y,flags:OrderFlags.Exact));
            Require(d.Apply(0,Ready) && d.Apply(1,Ready) && d.AllActiveSeatsReady,"Guard deployment failed");
            int budget=Math.Max(NetworkChecks.GuardMarchTicks(d.View(0),west,left.X,left.Y),
                NetworkChecks.GuardMarchTicks(d.View(1),east,right.X,right.Y));
            March(d,0,west,left);
            March(d,1,east,right);
            Until(d,budget+Rate,()=>At(Actor(d,0,west),left) && At(Actor(d,1,east),right),"guard approach");
            // Settle any earlier live approach exchanges using the normal event lifetime.
            // The observation test starts with neither Guard in sight and no old effects.
            Until(d,BattleEvent.RetentionTicks,()=>d.View(0).Events.Length==0 &&
                d.View(1).Events.Length==0,"opening battle events expire");
            Console.WriteLine($"Sight-shot opening {map.Code}/{d.StartDraw} deck {centre} arrived at {d.Tick}");
            return (d,new SightShotInputs(d.Tick,d.StartDraw,west,east,left,centre,right,d.CheckpointTerrain.SurveyStamp));
        }

        internal static bool AtSightShotCut(Duel game,SightShotInputs inputs)
        {
            if(game.Tick!=inputs.Tick || game.Tick<=0 || game.Solo || game.StagedSource ||
                !game.AllActiveSeatsReady || game.Winner!=RidgeOutcome.Playing || game.SourceSeed!=SightShotSeed || game.StartDraw!=inputs.Draw ||
                game.CheckpointTerrain.SurveyStamp!=inputs.Survey || !game.Config.Equals(SightShotRules())) return false;
            var view=game.View(0);
            var rival=game.View(1);
            var map=view.Layout;
            var left=inputs.Left;
            var right=inputs.Right;
            var centre=inputs.Centre;
            long dx=right.X-left.X,dy=right.Y-left.Y,range=game.Config.Range(Hull.Patrol),sight=game.Config.Sight(Hull.Patrol);
            return view.Events.Length==0 && rival.Events.Length==0 &&
                game.Config.TrySet(GridField("highSight"),RidgeConfig.Standard.HighSight,out var downhill) &&
                DownhillSightLead(map,downhill,left,centre,right)>0 &&
                view.ReportedContact(inputs.West) is {Seat:0,Kind:Hull.Patrol} west && At(west,left) &&
                rival.ReportedContact(inputs.East) is {Seat:1,Kind:Hull.Patrol} east && At(east,right) &&
                view.ReportedContact(inputs.East)==null && rival.ReportedContact(inputs.West)==null &&
                left.X<centre.X && centre.X<right.X &&
                Enumerable.Range(0,map.SpanCount).Any(i=>map.Open(i) && (map.SpanX(i),map.SpanY(i))==centre) &&
                map.Clear(left.X,left.Y,right.X,right.Y) && map.FireLine(left.X,left.Y,right.X,right.Y) &&
                map.FireLine(right.X,right.Y,left.X,left.Y) && dx*dx+dy*dy>sight*sight && dx*dx+dy*dy<range*range;
        }

        internal static void VerifySightShotHistory(Duel game,RecordedMatch cut)
        {
            Require(!cut.Staged && cut.Seed==SightShotSeed && cut.StartTick==0 && cut.EndTick==game.Tick && cut.InputCount==6,
                "Sight shot lost its natural deployment and approach prefix");
            for(int seat=0;seat<RidgeCapacity.PairedSeats;seat++)
            {
                var placed=cut.Input(seat);
                var ready=cut.Input(2+seat);
                var march=cut.Input(4+seat);
                var guard=Own(game,seat,Hull.Patrol);
                Require(new[]{placed,ready,march}.All(row=>row.Tick==0 && row.Seat==seat && row.Accepted &&
                    row.Origin==InputOrigin.Player) && placed.Order.Action==Maneuver.FoundHome &&
                    placed.Order.Unit==guard.Id && placed.Order.Flags==OrderFlags.Exact && ready.Order.Same(Ready) &&
                    march.Order.Same(new Directive(Maneuver.March,guard.Id,guard.X,guard.Y)),
                    $"Sight shot lost exact opening and march commands for seat {seat}");
            }
        }

        // The first shot can precede the first published contact. Replay
        // the same fight with and without the intermediate observation.
        internal static void SightShot()
        {
            var (d,inputs)=Scenario.Situation.Load<SightShotInputs>(SightShotRecipe,startGameplay:false);
            using var journal=d.Recording!;
            var (_,_,west,east,left,centre,_,_)=inputs;
            int sight=GridField("sightPercent");
            var map=d.View(0).Layout;
            bool Hidden(DuelView v) => v.Units.All(c=>c.Id!=east);
            Contact Rival(DuelView v) => v.Units.Single(c=>c.Id==east);
            int approach;
            BattleEvent shot;
            DuelView host;
            using(Scenario.TimedGameplay(d,"sight-shot-first-contact"))
            {
                Require(Hidden(d.View(0)),"guards started in sight");
                March(d,0,west,centre);
                approach=d.Tick;
                Until(d,360,()=>!Hidden(d.View(0)),"first sight");
                var first=d.View(0);
                Require(d.View(1).ReportedContact(west)!=null,
                    $"Guard first sight was one-way at tick {first.Tick} on {map.Code}");
                shot=first.Events.Single(e=>e.Tick==first.Tick && e.Phase==RidgeEventPhase.Launch && e.Source==east && e.Target==-1);
                d.Step();
                host=d.View(0);
                Require(Rival(host).SameSighting(Rival(first)) && Rival(host).InSighting(shot),"ordinary host lost first shot");
            }
            // Scenario verifies the full tracked journal from its opening.
            // Short playback and each branch retain the verified approach
            // boundary and its permitted knowledge, including the pending March.
            var ground=d.CheckpointTerrain.DepositGround();
            RecordedMatch history,encounter;
            using(Scenario.TimingVerification())
            {
                history=journal.Freeze().Export(ground);
                int before=history.Position(approach,true);
                encounter=history.Window(approach,history.EndTick,ground,first:before);
                Require(encounter.StartTick==approach && encounter.EndTick==history.EndTick &&
                    before==history.InputCount-1 && encounter.InputCount==1 &&
                    encounter.Input(0).Order.Same(new Directive(Maneuver.March,west,centre.X,centre.Y)) &&
                    encounter.Input(0).Tick==approach && encounter.Input(0).Seat==0 &&
                    encounter.Input(0).Origin==InputOrigin.Player && encounter.Input(0).Accepted &&
                    encounter.FinalFingerprint==history.FinalFingerprint,
                    "Sight playback lost its exact pre-March boundary or confirmed outcome");
            }

            Duel BranchAt(int tick,bool practice=false)
            {
                using var verification=Scenario.TimingVerification();
                var cursor=encounter.Timeline.Open(encounter.Timeline.At(tick),ground);
                return practice ? encounter.Practice(tick,verified:cursor) : cursor.VerifiedGame;
            }

            bool Check(RecordedMatch clip,DuelView live,BattleEvent hit,bool keeps,string path,bool slow=false,bool deferred=false)
            {
                using var verification=Scenario.TimingVerification();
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
                return actual.InSighting(hit);
            }
            NetworkChecks.ObserveFocusTransport("SightShot/natural",new
            {
                host.Tick,LaunchTick=shot.Tick,Shooter=shot.Source,Target=shot.Target
            });

            // Replay the same legal approach with normal downhill vision.
            // The higher Guard shoots first. Withdraw before the round lands
            // so neither seat can use the impact to track a hidden opponent.
            var slope=BranchAt(approach,practice:true);
            using(var hillside=Scenario.Record(slope,openingTerrain:ground))
            {
                Scenario.Situation.CompareBranch(SightShotRecipe,slope,"downhill-visibility");
                using var gameplay=Scenario.TimedGameplay(slope,"sight-shot-downhill");
                Order(slope,0,Maneuver.Tune,GridField("highSight"),RidgeConfig.Standard.HighSight,slope.ConfigRevision);
                Require(Hidden(slope.View(0)) && slope.View(1).ReportedContact(west)==null,"Guards already in sight at approach");
                Until(slope,shot.Tick-approach,()=>!Hidden(slope.View(0)),"downhill sight");
                var high=slope.View(0);
                var low=slope.View(1);
                var gun=Actor(slope,0,west);
                var victim=Actor(slope,1,east);
                var launches=high.Events.Where(e=>e.Tick==high.Tick && e.Phase==RidgeEventPhase.Launch).ToArray();
                Require(high.Tick<shot.Tick && launches.Length==1,
                    $"Downhill first contact at {high.Tick} (flat {shot.Tick}) has {launches.Length} launches on {map.Code} at {centre}");
                var launch=launches[0];
                Require(map.SupportGrade(gun.X,gun.Y)>map.SupportGrade(victim.X,victim.Y) &&
                    victim.X-gun.X>slope.Config.Sight(Hull.Patrol) && launch.Source==west && launch.Target==-1 &&
                    Rival(high).InSighting(launch) && low.ReportedContact(west)==null && low.Events.Length==0,
                    "Downhill first shot lost its asymmetric sight or leaked to the defender");
                March(slope,0,west,left);
                FinishGuard(slope,1,()=>
                {
                    slope.Step();
                    Require(Hidden(slope.View(0)) && slope.View(1).ReportedContact(west)==null,
                        "Retreat did not break contact before impact");
                });
                var defender=slope.View(1);
                var impact=defender.Events.Single();
                Require(impact.Phase==RidgeEventPhase.Impact && impact.Tick>launch.Tick &&
                    impact.Source==-1 && impact.LaunchSerial==0 && impact.Target==east && impact.Damage>0 &&
                    Actor(slope,1,east).Health==victim.Health-impact.Damage &&
                    (impact.X,impact.Y,impact.Z)==(victim.X,victim.Y,map.SupportGrade(victim.X,victim.Y)) &&
                    (impact.X,impact.Y,impact.Z)==(impact.TX,impact.TY,impact.TZ) &&
                    slope.View(0).Events.All(e=>e.Tick<=launch.Tick ||
                        e.Phase==RidgeEventPhase.Segment && e.LaunchSerial==launch.Serial && e.Target==-1),
                    "Hidden Guard impact lost damage, identified the shooter or exposed the victim");
                NetworkChecks.ObserveFocusTransport("SightShot/downhill",new
                {
                    slope.Tick,LaunchTick=launch.Tick,ImpactTick=impact.Tick,impact.Damage,impact.Source
                });
                Console.WriteLine($"PASS downhill shot {launch.Tick}, contact lost, private impact {impact.Tick} damage {impact.Damage}");
            }

            Check(history,host,shot,true,"single steps",true);
            Check(encounter,host,shot,true,"8x march");
            Check(encounter,host,shot,true,"8x before first display",deferred:true);

            // Exercise sighting time for a newly visible shooter and a
            // newly visible rival while only the observer fires. No launch
            // may disclose the intended target.
            foreach (int hold in new[] {0,1})
            {
                var one=BranchAt(shot.Tick-1);
                using var record=Scenario.Record(one,openingTerrain:ground);
                string mode=hold==0 ? "shooter" : "target";
                Scenario.Situation.CompareBranch(SightShotRecipe,one,mode);
                using var gameplay=Scenario.TimedGameplay(one,$"sight-shot-single-{mode}");
                Order(one,hold,Maneuver.Stance,hold==0?west:east,(int)FirePolicy.Hold);
                one.Step();
                var volley=one.View(0);
                var lone=volley.Events.Single(e=>e.Tick==one.Tick);
                Require(lone.Phase==RidgeEventPhase.Launch && lone.Source==(hold==0?east:west) && lone.Target==-1,
                    "one-way launch exposed a target or named the wrong shooter");
                one.Step();
                bool retained=Check(record.Freeze().Export(ground),one.View(0),lone,true,mode);
                NetworkChecks.ObserveFocusTransport($"SightShot/hold-seat-{hold}",new
                {
                    one.Tick,LaunchTick=lone.Tick,HeldSeat=hold,Shooter=lone.Source,Target=lone.Target,Retained=retained
                });
            }

            // An unrelated same-tick order must not exclude the new hit.
            // Walking out of sight for one whole tick must exclude it.
            var branch=BranchAt(shot.Tick-1);
            using var orders=Scenario.Record(branch,openingTerrain:ground);
            Scenario.Situation.CompareBranch(SightShotRecipe,branch,"retreat-and-return");
            using(Scenario.TimedGameplay(branch,"sight-shot-retreat"))
            {
                branch.Step();
                Require(Rival(branch.View(0)).InSighting(shot),"branch did not repeat first shot");
                Order(branch,0,Maneuver.Reserve,0,20,10);
                Check(orders.Freeze().Export(ground),branch.View(0),shot,true,"Reserve");
                March(branch,0,west,left);
                branch.Step();
                Require(Hidden(branch.View(0)),"retreat did not lose sight");
                March(branch,0,west,centre);
                branch.Step();
                var returned=orders.Freeze().Export(ground);
                Check(returned,branch.View(0),shot,false,"retreat and return");
                bool retained=Check(returned,branch.View(0),shot,false,"unread retreat and return",deferred:true);
                NetworkChecks.ObserveFocusTransport("SightShot/retreat-and-return",new
                {
                    branch.Tick,LaunchTick=shot.Tick,Retained=retained
                });
            }

            // Stop one step short and open sight with the live solo rules.
            // Narrow and reopen after the volley on the very same tick.
            var paused=BranchAt(shot.Tick-1,practice:true);
            using var edits=Scenario.Record(paused,openingTerrain:ground);
            Scenario.Situation.CompareBranch(SightShotRecipe,paused,"paused-visibility");
            using var pausedGameplay=Scenario.TimedGameplay(paused,"sight-shot-paused");
            Order(paused,0,Maneuver.Stop,west);
            Order(paused,0,Maneuver.Tune,sight,60,paused.ConfigRevision);
            paused.Step();
            var fired=paused.View(0);
            var hit=fired.Events.Single(e=>e.Tick==paused.Tick && e.Phase==RidgeEventPhase.Launch && e.Source==east && e.Target==-1);
            Require(Rival(fired).InSighting(hit),"paused control lost first shot");
            Order(paused,0,Maneuver.Pause,1);
            Order(paused,0,Maneuver.Tune,sight,50,paused.ConfigRevision);
            Require(Hidden(paused.View(0)),"paused sight did not narrow");
            Order(paused,0,Maneuver.Tune,sight,60,paused.ConfigRevision);
            var narrowed=edits.Freeze().Export(ground);
            Check(narrowed,paused.View(0),hit,false,"paused loss");
            bool afterPause=Check(narrowed,paused.View(0),hit,false,"unread paused loss",deferred:true);
            NetworkChecks.ObserveFocusTransport("SightShot/paused-tune",new
            {
                paused.Tick,LaunchTick=hit.Tick,Retained=afterPause,paused.Paused
            });
            Console.WriteLine("PASS first launches survive 8x Watch and Reserve, retire on a hidden tick or paused sight loss");
        }

        // At this wooded edge the stationary scanner can detect the rival.
        // Broadcasting disables its long scan, even between two paused orders.
        internal static (DuelView Before,DuelView After,int Scout) ScoutSightings()
        {
            var rules=Preset((GridField("Scout.ticks"),30),(GridField("weatherTicks"),0),
                (GridField("speedPercent"),200),(GridField("Scout.speedMm"),3000),
                (GridField("startingGuards"),0));
            var d=Scenario.Open(Arena.Ridge,Side.FarShore,Side.Custodians,rules,solo:true);
            // Train on the two home sites. Stage only the later encounter,
            // after commitment, on an actual covered edge with a clear scan.
            Require(d.Apply(0,Ready) && d.Apply(1,Ready) && d.AllActiveSeatsReady,"Scout deployment conflict");
            for(int seat=0;seat<2;seat++)
            {
                int hq=Own(d,seat,Hull.Base).Id;
                Order(d,seat,Maneuver.Stance,hq,(int)FirePolicy.Hold);
                Order(d,seat,Maneuver.Train,hq,(int)Hull.Scout);
            }
            Advance(d,d.Config.Duration(Hull.Scout));
            int eye=Own(d,0,Hull.Scout).Id, rival=Own(d,1,Hull.Scout).Id;
            var map=d.View(0).Layout;
            int gap=(rules.CloseDetect+rules.ScanRadius)/2;
            ((int X,int Y) Sensor,(int X,int Y) Lip) Rendezvous()
            {
                for(int bank=0;bank<RidgeMap.Banks;bank++)
                for(int i=0;i<map.CoverCount;i++)
                foreach(int side in new[]{-1,1})
                {
                    var p=map.Cover(bank,i);
                    int x=p.X,y=p.Y+side*(p.Depth+rules.EdgeDepth),sy=y+side*gap;
                    // A clear terrain ray can still meet the crown from
                    // above. Exercise the scanner under the canopy.
                    int rise=RidgeTactics.Surface(map.SupportGrade(x,sy))-RidgeTactics.Surface(map.SupportGrade(x,y));
                    if(rise+RidgeTactics.SensorHeight<map.CanopyHeight && d.OpenForStage(eye,x,sy) &&
                        d.OpenForStage(rival,x,y) && map.FireLine(x,sy,x,y))
                        return ((x,sy),(x,y));
                }
                throw new InvalidOperationException($"No supported scout rendezvous on {map.Code}");
            }
            var (sensor,lip)=Rendezvous();
            d.StageReach(eye,sensor);
            d.StageReach(rival,lip);
            d.Step();
            Require(Actor(d,1,rival).Concealed,"Rival scout did not settle in cover");
            Order(d,0,Maneuver.Pause,1);
            var original=Actor(d,0,rival);
            March(d,0,eye,sensor);
            Order(d,0,Maneuver.Stop,eye);
            var active=Actor(d,0,rival);
            Require(!original.SameSighting(active) && active.SeenFrom==d.Tick,"paused scanner bridged a march");
            Order(d,0,Maneuver.Reserve,0,20,10);
            Order(d,0,Maneuver.Reserve,0);
            Require(active.Sighting>0 && active.SameSighting(Actor(d,0,rival)),"uninterrupted scout was reset");
            Order(d,0,Maneuver.Signal,eye,1);
            Require(d.View(0).Units.All(c=>c.Id!=rival),"broadcast still scanning");
            Order(d,0,Maneuver.Signal,eye,0);
            var before=d.View(0);
            var prior=before.Units.Find(c=>c.Id==rival) ?? throw new InvalidDataException("rival absent on rescan");
            Require(!prior.SameSighting(active) && prior.SeenFrom==d.Tick,"observed loss was bridged");
            // Omit even the intermediate View call. Both seat positions are identical.
            Order(d,0,Maneuver.Signal,eye,1);
            Order(d,0,Maneuver.Signal,eye,0);
            var after=d.View(0);
            var next=after.Units.Find(c=>c.Id==rival) ?? throw new InvalidDataException("rival absent after skipped observation");
            Require(next.Sighting!=prior.Sighting && next.SeenFrom==d.Tick &&
                SeatPacket(before).AsSpan().SequenceEqual(SeatPacket(after)),"unobserved scout loss was bridged");
            return (before,after,rival);
        }
    }
}
