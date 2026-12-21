#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;

namespace Crossing
{
    internal static class DuelHost
    {
        public static int Run(string[] args)
        {
            bool bot = args[0] == "--bot";
            IPAddress? address = args[1] == "0.0.0.0" && !bot ? IPAddress.Any : DuelWire.Address(args[1]);
            if (address == null || (bot && !IPAddress.IsLoopback(address)) ||
                !int.TryParse(args[2], out int port) || (uint)port > 65535 ||
                !DuelWire.ValidToken(args[3]) || args[4] != DuelSession.RidgeArgument) return 2;
            var config = RidgeConfig.Standard;
            if (args.Length >= 6 && !RidgeConfig.TryParse(args[5], out config)) return 2;

            RidgeMap? board=null;
            if(args.Length==7)
            {
                if(!RidgeMap.TryBlueprint(args[6],out var specified) || specified.CoverCount!=config.CoverCount) return 2;
                board=specified;
            }
            using var listener = new TcpListener(address, port);
            var players = new List<Peer>(RidgeCapacity.PairedSeats);
            try
            {
                using var owner = HostLibrary.Open(bot);
                listener.Start(8);
                Console.WriteLine("READY " + ((IPEndPoint)listener.LocalEndpoint).Port);
                Console.Out.Flush();
                if (!Lobby(listener, Encoding.ASCII.GetBytes(args[3]), bot ? 1 : RidgeCapacity.PairedSeats, players)) return 3;
                listener.Stop();
                Side first = players[0].Side;
                Side other = bot ? RidgeSeats.OtherFaction(first) : players[1].Side;
                if (bot && owner != null && first != owner.West) return 3;
                Duel game;
                if (owner?.Restored != null)
                {
                    game = owner.Restored;
                    if (!game.Participants.Paired || !game.Solo || game.Participants[0].Faction != first) return 3;
                    players[0].Resume(game.View(0).EventSerial);
                }
                else
                {
                    // Public geometry and the independent occupancy draws never share a stream.
                    // No invite, readiness order or public rules value predicts either draw.
                    var survey = board ?? RidgeMap.Generate(RandomNumberGenerator.GetInt32(int.MaxValue), false, config.CoverCount);
                    int Draw(int bank) => survey.StartBasin(bank, RandomNumberGenerator.GetInt32(survey.Slots(bank)),
                        RandomNumberGenerator.GetInt32(RidgeMap.StartsPerBank * 2));
                    int starts = Draw(0) + RidgeMap.StartsPerBank * Draw(1);
                    game = new Duel(Arena.Ridge, first, other, config, bot, survey, starts, worldScale:true);
                }
                using var recording = HostRecordings.Start(game, owner);
                void Changed(RidgeOrderResult result)
                {
                    if ((uint)result.Seat < players.Count) players[result.Seat].Notify(result);
                }
                game.OrderChanged += Changed;
                try { Play(game, players, recording, owner); }
                finally { game.OrderChanged -= Changed; }
                return 0;
            }
            catch (Exception e) when (DuelWire.NetworkError(e)) { return 3; }
            finally { foreach (Peer p in players) p.Dispose(); }
        }

        // Do not let a half-written invitation block either seat. Only authenticated
        // connections enter the match, in completion order. No mid-game replacement.
        private static bool Lobby(TcpListener listener, byte[] token, int seats, List<Peer> players)
        {
            var pending = new List<Peer>(8);
            var clock = Stopwatch.StartNew();
            long nextPulse = 0;
            try
            {
                while (clock.ElapsedMilliseconds < (players.Count == 0 ? 30000 : 900000))
                {
                    if (pending.Count < 8 && listener.Pending())
                    {
                        TcpClient client = listener.AcceptTcpClient();
                        try
                        {
                            if (client.Client.RemoteEndPoint is IPEndPoint remote &&
                                DuelWire.Address(remote.Address.ToString()) != null)
                                pending.Add(new Peer(client));
                            else client.Dispose();
                        }
                        catch (Exception e) when (DuelWire.NetworkError(e) || e is InvalidOperationException)
                        {
                            // A reset during admission affects only the new connection.
                            client.Dispose();
                        }
                    }
                    for (int i = 0; i < pending.Count;)
                    {
                        Peer peer = pending[i];
                        bool? accepted = peer.CheckInvite(token);
                        if (accepted == null) { i++; continue; }
                        pending.RemoveAt(i);
                        if (!accepted.Value) peer.Dispose();
                        else
                        {
                            players.Add(peer);
                            if (players.Count == seats) return true;
                        }
                    }
                    if (players.Count != 0 && clock.ElapsedMilliseconds >= nextPulse)
                    {
                        if (!players[0].Receive(null, 0, out _) || !players[0].Send(null)) return false;
                        nextPulse = clock.ElapsedMilliseconds + 500;
                    }
                    Thread.Sleep(15);
                }
                return false;
            }
            finally { foreach (Peer p in pending) p.Dispose(); }
        }

        private static void Play(Duel duel, List<Peer> players, HostRecordings? recording, HostLibrary? owner)
        {
            var clock = Stopwatch.StartNew();
            var cadence = new HostCadence(Stopwatch.Frequency, Console.Error);
            bool changed = true;
            while (true)
            {
                // Finish private capture before the final report can trigger
                // disposal of this short-lived host by the session owner.
                if (duel.Winner != -1) recording?.Dispose();
                // Poll input normally during a solo pause. Publish accepted
                // changes even when Tick is frozen. The idle heartbeat is a
                // normal Playing snapshot, never a return to the lobby.
                for (int seat = 0; seat < players.Count; seat++)
                {
                    if (cadence.CanWait(duel, seat, clock.ElapsedTicks, changed) &&
                        players[seat].CanDefer(duel.WatchSerial(seat))) continue;
                    if (!players[seat].Send(duel.View(seat)) && duel.Winner == -1)
                    {
                        duel.Submit(seat, new Directive(Maneuver.Concede), InputOrigin.Host);
                        recording?.Dispose();
                        for (int other = 0; other < players.Count; other++)
                            if (other != seat) players[other].Send(duel.View(other));
                        return;
                    }
                    cadence.Reported(seat, duel.Tick, clock.ElapsedTicks);
                }
                if (duel.Winner != -1) return;
                long left = cadence.Next - clock.ElapsedTicks;
                if (left > 0) Thread.Sleep((int)Math.Ceiling(left * 1000.0 / Stopwatch.Frequency));
                cadence.Advance(clock.ElapsedTicks,left);
                changed = false;
                for (int seat = 0; seat < players.Count && duel.Winner == -1; seat++)
                {
                    if (!players[seat].Receive(duel, seat, out bool accepted))
                        changed |= duel.Submit(seat, new Directive(Maneuver.Concede), InputOrigin.Host);
                    changed |= accepted;
                }
                if (duel.Winner == -1 && (!duel.Paused || changed || duel.StepPending))
                {
                    if (players.Count == 1) duel.Think(1);
                    if (duel.BothReady) duel.Step();
                }
                owner?.Poll(duel, players[0].ReceivedOrders);
            }
        }

        // A retry key belongs to this connection and issuing seat. Cache the
        // decision, never the world. Expired, out-of-order or altered retries
        // have no safe interpretation and terminate the stream explicitly.
        internal sealed class Commands
        {
            private readonly (Directive Order, RidgeOrderResult Result)[] history =
                new (Directive, RidgeOrderResult)[DuelOrders.Window];
            private Duel? match;
            private int viewer;
            internal long Received { get; private set; }

            internal bool Decide(Duel game, int seat, long sequence, Directive order,
                out bool changed, out RidgeOrderResult result)
            {
                changed = false;
                result = default;
                if (!game.Participants.Paired || !game.Player(seat) ||
                    game.Participants[seat].Controller != RidgeController.Human ||
                    match != null && (match != game || seat != viewer) ||
                    sequence <= 0 || sequence <= Received - history.Length) return false;
                ref var entry = ref history[sequence % history.Length];
                if (sequence <= Received)
                {
                    if (!entry.Order.Equals(order)) return false;
                    result = entry.Result;
                    return true;
                }
                if (sequence != Received + 1) return false;
                match = game;
                viewer = seat;
                result = Decide(game, seat, order, out changed);
                entry = (order, result);
                Received = sequence;
                return true;
            }

            private static RidgeOrderResult Decide(Duel game, int seat, Directive order, out bool changed)
            {
                changed = false;
                RidgeOrderResult Refused() => new RidgeOrderResult(game.Tick, seat, order.Unit,
                    RidgeOrderStage.Refused, RidgeReason.Unavailable);
                if (game.Tick == 0 && order.Action is not (Maneuver.Commit or Maneuver.Concede or Maneuver.FoundHome))
                    return Refused();
                if (order.Action == Maneuver.Commit)
                {
                    if (!DirectiveCodec.ValidExtension(order, game.ScaledMatch) || order.Unit != 1 ||
                        order.X != game.BoardAgreement || order.Y != game.ConfigRevision)
                        return Refused();
                    changed = game.Submit(seat, new Directive(Maneuver.Commit, 1), InputOrigin.Host);
                    return changed ? new RidgeOrderResult(game.Tick, seat, order.Unit, RidgeOrderStage.Accepted) : Refused();
                }
                if (!DirectiveCodec.RidgeFrame(order, game.Solo && seat == 0, game.ScaledMatch))
                    return Refused();
                changed = game.Apply(seat, order, out var decision);
                return decision;
            }
        }

        internal sealed class Peer : IDisposable
        {
            private readonly TcpClient socket;
            private readonly NetworkStream stream;
            private readonly BinaryReader input;
            private readonly ViewWriter views = new ViewWriter();
            private readonly Stopwatch idle = Stopwatch.StartNew();
            public Side Side { get; private set; }
            private readonly Commands commands = new Commands();
            private readonly List<RidgeOrderResult> transitions = new List<RidgeOrderResult>();
            private bool invited, deciding;
            private (long Sequence, Directive Order)? pairTail;
            public long ReceivedOrders => commands.Received;
            public bool ReportDue { get; private set; }
            internal bool CanDefer(int serial) => !ReportDue && views.CanDefer(serial);
            internal long AdmittedAt { get; private set; }
            internal long LastPulse { get; private set; }
            internal long Acknowledged => views.Acknowledged;
            internal long SentChanges => Interlocked.Read(ref views.SentChanges);
            internal long LastCommand { get; private set; }
            internal long LastDecision { get; private set; }
            internal string Disconnect { get; private set; } = "";

            public void Notify(RidgeOrderResult change)
            {
                if (deciding && transitions.Count < DuelOrders.TransitionReserve) transitions.Add(change);
                else views.Outcome(0, change);
            }

            public void Resume(int serial) => views.Resume(serial);

            public Peer(TcpClient client)
            {
                socket = client;
                socket.NoDelay = true;
                // Keep stale views out of TCP's unreplaceable send backlog.
                socket.SendBufferSize = 4096;
                socket.SendTimeout = 1000;
                socket.ReceiveTimeout = 1000;
                stream = socket.GetStream();
                input = new BinaryReader(stream);
            }

            private int Available()
            {
                int bytes = socket.Available;
                if (bytes == 0 && socket.Client.Poll(0, SelectMode.SelectRead) && socket.Available == 0)
                    throw new EndOfStreamException();
                return bytes;
            }

            public bool? CheckInvite(byte[] token)
            {
                try
                {
                    if (idle.ElapsedMilliseconds >= 3000) return Stop("admission timeout");
                    if (!invited)
                    {
                        if (Available() < DuelWire.HelloBytes) return null;
                        uint version = input.ReadUInt32();
                        byte[] invite = input.ReadBytes(token.Length);
                        Side = (Side)input.ReadByte();
                        if (version != DuelWire.Version || Side > Side.FarShore ||
                            !CryptographicOperations.FixedTimeEquals(invite, token))
                            return Deny();
                        invited = true;
                    }
                    if (Available() < DuelTransport.CapabilityBytes) return null;
                    if (!DuelTransport.Compatible(input, out bool gzip, out var policy)) return Deny();
                    idle.Restart();
                    AdmittedAt = Stopwatch.GetTimestamp();
                    views.Start(stream, gzip, policy);
                    return true;
                }
                catch (Exception e) when (DuelWire.NetworkError(e)) { return Stop("admission closed"); }
            }

            private bool Deny()
            {
                stream.WriteByte(DuelWire.Denied);
                return Stop("refused");
            }

            private bool Stop(string cause)
            {
                Disconnect = cause;
                return false;
            }

            // Only consume complete fixed-size frames. A slow sender never blocks
            // simulation and a flooded connection cannot monopolize a tick.
            public bool Receive(Duel? duel, int seat, out bool changed)
            {
                changed = false;
                try
                {
                    // A full window can arrive with delayed acknowledgements
                    // and retries. Bound work per poll, leaving remaining frames
                    // on the socket until there is room for their decisions.
                    int frames = (pairTail.HasValue ? socket.Available : Available()) / DuelTransport.CommandBytes;
                    if (idle.ElapsedMilliseconds >= 6000) return Stop("idle");
                    if (frames != 0) idle.Restart();
                    for (int i = 0; i < DuelOrders.Window && (pairTail.HasValue || frames > 0); i++)
                    {
                        // A pair consumes two decision slots. Keep its validated
                        // suffix ahead of all later frames across a budget cut
                        // or writer stall. Never execute without room to reply.
                        if (!views.CanDecide) break;
                        int epoch = views.Epoch;
                        long sequence;
                        Directive order;
                        if (pairTail is { } tail)
                        {
                            (sequence, order) = tail;
                            pairTail = null;
                        }
                        else
                        {
                            frames--;
                            Directive? next;
                            (epoch, sequence, order, next) = DuelTransport.ReadCommand(input);
                            if (next is { } second)
                            {
                                if (duel == null || !duel.ScaledMatch || epoch != views.Epoch)
                                    return Stop("bad formation");
                                pairTail = (sequence + 1, second);
                            }
                        }
                        if ((byte)order.Action == DuelWire.Pulse)
                        {
                            long revision = ((long)order.X << 32) | (uint)order.Y;
                            if (sequence != 0 || (epoch != views.Epoch && (epoch != 0 || revision != 0)) ||
                                order.Unit != 0 || DirectiveCodec.Extended(order) || !views.Acknowledge(revision))
                                return Stop("bad pulse");
                            LastPulse = Stopwatch.GetTimestamp();
                            continue;
                        }
                        LastCommand = Stopwatch.GetTimestamp();
                        if (duel == null || order.Action > RidgeStanding.Last || epoch != views.Epoch)
                            return Stop("bad command");
                        deciding = true;
                        bool ok = commands.Decide(duel, seat, sequence, order, out bool applied, out var result);
                        deciding = false;
                        LastDecision = Stopwatch.GetTimestamp();
                        if (!ok) { views.Fail(DuelTransport.OrderFailure); return Stop("retry refused"); }
                        changed |= applied;
                        ReportDue = true;
                        if (!views.Outcome(sequence, result)) return Stop("order overflow");
                        foreach (var transition in transitions)
                        {
                            // Reservation was the command decision itself.
                            if (transition.Stage == RidgeOrderStage.Reserved &&
                                result.Stage == transition.Stage && result.Ticket == transition.Ticket) continue;
                            if (!views.Outcome(0, transition)) return Stop("order overflow");
                        }
                        transitions.Clear();
                        if (duel.Winner != -1) break;
                    }
                    return true;
                }
                catch (Exception e) when (DuelWire.NetworkError(e)) { return Stop("input closed"); }
            }

            public bool Send(DuelView? view)
            {
                if (view != null && !RidgeRoster.PairedLobby(view,Side,view.Solo)) return Stop("invalid lobby assignment");
                ReportDue = false;
                return views.Send(view) || Stop(views.Failure);
            }

            public void Dispose()
            {
                views.Complete();
                socket.Dispose();
                input.Dispose();
            }
        }

        internal sealed class ViewWriter
        {
            // A replaceable state fences reliable decisions and the newest
            // authorized effects. Only the latter can expire under pressure.
            private readonly Channel<(DuelView? View, long Through, long At)> views =
                Channel.CreateBounded<(DuelView?, long, long)>(new BoundedChannelOptions(1)
                {
                    SingleReader = true,
                    AllowSynchronousContinuations = false,
                    FullMode = BoundedChannelFullMode.DropOldest
                });
            private readonly Queue<(BattleEvent Event, long At)> pending = new Queue<(BattleEvent, long)>();
            private readonly Queue<(long Sequence, RidgeOrderResult Result)> outcomes =
                new Queue<(long, RidgeOrderResult)>();
            private int queuedSerial, sentSerial, eventTick, expired;
            private long queuedOrders, sentOrders;
            private volatile byte failed;
            private Task? pump;
            internal readonly int Epoch = RandomNumberGenerator.GetInt32(1, int.MaxValue);
            internal long SentBytes, SentFrames, LastSend, MaxAge, MaxEventAge, DrainTicks;
            private long offered, acknowledged, resetThrough;
            internal long SentChanges;
            internal long Acknowledged => Interlocked.Read(ref acknowledged);
            internal bool Acknowledge(long revision)
            {
                long sent = Volatile.Read(ref offered);
                if (revision < 0 || revision > sent) return false;
                // The input thread owns the reset fence. A late pulse cannot
                // undo a recovery request or rewind a newer acknowledgement.
                if (revision == 0) resetThrough = sent;
                else if (revision <= resetThrough || revision <= Acknowledged) return true;
                Interlocked.Exchange(ref acknowledged, revision);
                return true;
            }
            internal string Failure { get; private set; } = "";

            public void Start(Stream stream, bool gzip = false, ReportPolicy? policy = null) =>
                pump = WriteViews(stream, gzip, policy);

            internal bool CanDefer(int serial)
            {
                lock (pending)
                    return failed == 0 && Failure.Length == 0 && serial == queuedSerial &&
                        pending.Count == 0 && outcomes.Count == 0;
            }

            internal bool CanDecide
            {
                get { lock (pending) return failed == 0 && outcomes.Count < DuelOrders.OutcomeLimit - DuelOrders.TransitionReserve; }
            }

            public void Resume(int serial)
            {
                lock (pending) queuedSerial = sentSerial = serial;
            }

            internal bool Fail(byte error)
            {
                lock (pending)
                {
                    if (failed == 0)
                    {
                        Failure = error == DuelWire.EventFailure ? "combat delivery" : "order delivery";
                        failed = error;
                        views.Writer.TryComplete();
                    }
                    return false;
                }
            }

            internal bool Outcome(long sequence, RidgeOrderResult result)
            {
                lock (pending)
                {
                    if (failed != 0) return false;
                    if (outcomes.Count == DuelOrders.OutcomeLimit) return Fail(DuelTransport.OrderFailure);
                    outcomes.Enqueue((sequence, result));
                    queuedOrders++;
                    return true;
                }
            }

            public bool Send(DuelView? view)
            {
                long now = Stopwatch.GetTimestamp();
                lock (pending)
                {
                    if (failed != 0) return false;
                    if (view != null && !Append(view, now))
                        return Fail(DuelWire.EventFailure);
                    return views.Writer.TryWrite((view, queuedOrders, now));
                }
            }

            private bool Append(DuelView view, long now)
            {
                int through = view.EventSerial;
                if (through < queuedSerial || view.EffectsThrough < 0 || view.EffectsThrough > through ||
                    view.Events.Length > BattleEvent.Limit ||
                    (view.Events.Length != 0 && view.Events[view.Events.Length - 1].Serial != through)) return false;
                int first = view.Events.Length - (through - queuedSerial);
                if (first < 0) return false;
                for (int i = first; i < view.Events.Length; i++)
                {
                    var e = view.Events[i];
                    if (e.Serial != queuedSerial + 1 || e.Tick < eventTick || e.Tick > view.Tick ||
                        view.Tick - e.Tick >= BattleEvent.Lifetime) return false;
                    if (pending.Count == BattleEvent.Backlog) expired = pending.Dequeue().Event.Serial;
                    pending.Enqueue((e, now));
                    queuedSerial = e.Serial;
                    eventTick = e.Tick;
                }
                while (pending.Count != 0 && view.Tick - pending.Peek().Event.Tick >= BattleEvent.Lifetime)
                    expired = pending.Dequeue().Event.Serial;
                return true;
            }

            private DuelView Batch(DuelView view, long through, out BattleEvent[] events,
                out (long, RidgeOrderResult)[] decisions)
            {
                lock (pending)
                {
                    // The main thread can retire an entire prefix after the
                    // pump selects a view. Fence the cut to this view's serial.
                    int serial = view.EventSerial;
                    int cut = Math.Min(serial, expired);
                    int count = serial - Math.Max(sentSerial,cut);
                    long orders = through - sentOrders;
                    if ((uint)count > pending.Count || orders < 0 || orders > outcomes.Count)
                        throw new InvalidDataException();
                    events = count == 0 ? Array.Empty<BattleEvent>() : new BattleEvent[count];
                    decisions = orders == 0 ? Array.Empty<(long, RidgeOrderResult)>() :
                        new (long, RidgeOrderResult)[orders];
                    int i = 0;
                    foreach (var entry in pending)
                    {
                        if (i == count) break;
                        events[i++] = entry.Event;
                    }
                    i = 0;
                    foreach (var entry in outcomes)
                    {
                        if (i == orders) break;
                        decisions[i++] = entry;
                    }
                    if (cut <= view.EffectsThrough) return view;
                    var packet = view.WithEvents(events);
                    packet.EffectsThrough = cut;
                    return packet;
                }
            }

            private async Task WriteViews(Stream stream, bool gzip, ReportPolicy? policy)
            {
                using var output = new MemoryStream();
                using var encoded = gzip ? new MemoryStream() : null;
                using var changes = gzip ? new ReportChanges(policy) : null;
                using var writer = new BinaryWriter(output);
                using var deadline = new CancellationTokenSource();
                try
                {
                    await foreach (var (view, through, at) in views.Reader.ReadAllAsync())
                    {
                        if (failed != 0) break;
                        output.SetLength(0);
                        bool replaceable = false;
                        if (view == null) writer.Write(DuelWire.Waiting);
                        else
                        {
                            var packet = Batch(view, through, out var events, out var decisions);
                            replaceable = events.Length == 0 && decisions.Length == 0 && packet.Winner == -1;
                            DuelTransport.WriteReport(writer, Epoch, SentFrames + 1, packet, events, through, decisions);
                        }
                        var frame = output;
                        if (view != null)
                        {
                            if (changes != null)
                                frame = changes.Select(output, encoded!, Epoch, view.Seat, SentFrames + 1, Acknowledged, replaceable);
                            Volatile.Write(ref offered, SentFrames + 1);
                        }
                        deadline.CancelAfter(5000);
                        await stream.WriteAsync(frame.GetBuffer().AsMemory(0, (int)frame.Length), deadline.Token);
                        deadline.CancelAfter(Timeout.Infinite);
                        LastSend = Stopwatch.GetTimestamp();
                        SentBytes += frame.Length;
                        MaxAge = Math.Max(MaxAge, LastSend - at);
                        if (view != null)
                        {
                            if (frame.GetBuffer()[0] == DuelTransport.Changes) Interlocked.Increment(ref SentChanges);
                            SentFrames++;
                            lock (pending)
                            {
                                while (pending.Count != 0 && pending.Peek().Event.Serial <= view.EventSerial)
                                {
                                    MaxEventAge = Math.Max(MaxEventAge, LastSend - pending.Dequeue().At);
                                }
                                sentSerial = view.EventSerial;
                                while (sentOrders < through) { outcomes.Dequeue(); sentOrders++; }
                            }
                        }
                    }
                    if (failed != 0)
                    {
                        deadline.CancelAfter(5000);
                        await stream.WriteAsync(new byte[] { failed }, deadline.Token);
                    }
                }
                catch (Exception e) when (DuelWire.NetworkError(e) || e is OperationCanceledException)
                {
                    Failure = e is OperationCanceledException ? "write timeout" : "write failed";
                    views.Writer.TryComplete();
                }
            }

            public void Complete()
            {
                long start = Stopwatch.GetTimestamp();
                views.Writer.TryComplete();
                pump?.GetAwaiter().GetResult();
                DrainTicks = Stopwatch.GetTimestamp() - start;
            }
        }
    }
}
