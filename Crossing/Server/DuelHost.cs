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
        private const int LobbyPulseMs = 500;

        public static int Run(string[] args, Func<string,long?>? freeSpace = null)
        {
            bool bot = args[0] == "--bot";
            IPAddress? address = args[1] == "0.0.0.0" && !bot ? IPAddress.Any : DuelWire.Address(args[1]);
            if (address == null || (bot && !IPAddress.IsLoopback(address)) ||
                !int.TryParse(args[2], out int port) || (uint)port > 65535 ||
                !DuelWire.ValidToken(args[3]) || args[4] != DuelSession.RidgeArgument) return 2;
            var config = RidgeConfig.Standard;
            if (args.Length >= 6 && !RidgeConfig.TryParse(args[5], out config)) return 2;
            if (RidgeAdvance.StudySetupIssue(config).Length!=0) return 2;

            RidgeMap? board=null;
            if(args.Length>=7)
            {
                if (!TryPublicOpening(args[6], config, out var specified)) return 2;
                board=specified;
            }
            int? guardSpeed=null;
            if (args.Length==8)
            {
                if (!DuelSession.ReadTransit(bot,board,args[7],out int speed)) return 2;
                guardSpeed=speed;
            }
            using var listener = new TcpListener(address, port);
            var players = new List<Peer>(RidgeCapacity.PairedSeats);
            try
            {
                using var owner = HostLibrary.Open(bot, freeSpace);
                if (guardSpeed.HasValue && owner?.Restored != null) return 2;
                // READY offers a playable public board. Resolve a fresh
                // survey before opening the socket, as for a chosen board,
                // so no peer spends its first-frame deadline generating it
                // twice in series (first here, then validating its report).
                if (owner?.Restored == null && board == null)
                {
                    int seed=RandomNumberGenerator.GetInt32(int.MaxValue);
                    if (!RidgeMap.TryRollBoard(seed,false,config.CoverCount,null,out board) || !board.Playable(config))
                    {
                        // The owner can reproduce a failed public draw.
                        // No socket, invitation or private seat exists yet.
                        Console.WriteLine(DuelSession.SurveyBlocked+" "+seed.ToString(System.Globalization.CultureInfo.InvariantCulture));
                        return 3;
                    }
                }
                try { listener.Start(8); }
                catch (SocketException) { Console.WriteLine(DuelSession.AddressBlocked); return 3; }
                Console.WriteLine("READY " + ((IPEndPoint)listener.LocalEndpoint).Port);
                Console.Out.Flush();
                if (!Lobby(listener, Encoding.ASCII.GetBytes(args[3]), bot ? 1 : RidgeCapacity.PairedSeats, players)) return 3;
                listener.Stop();
                var preparation = Stopwatch.StartNew();
                long Elapsed() => preparation.ElapsedMilliseconds;
                Side first = players[0].Side;
                if (bot && owner != null && first != owner.West) return 3;
                Duel game;
                if (owner?.Restored != null)
                {
                    game = owner.Restored;
                    if (!game.Participants.Paired || !game.Solo || game.Participants[0].Faction != first) return 3;
                }
                else
                {
                    // Draw occupancy only for the authenticated seats.
                    var survey = board!;
                    if(survey.PairedDrawCount<=0) return 2;
                    int starts=RandomNumberGenerator.GetInt32(survey.PairedDrawCount);
                    if (FreshOpening(survey, config, bot, players, starts, guardSpeed, Elapsed) is not Duel opened)
                        return 3;
                    game = opened;
                }
                // Only the public paired lobby assigns seats by invitation order.
                using var peers = new MatchPeers(game);
                for (int seat = 0; seat < players.Count; seat++)
                    if (!players[seat].CanBind(game, seat)) return 3;
                HostRecordings? recording = null;
                try
                {
                    // Restored capture can import multiple saved segments. Do
                    // that under the same admission clock as fresh deployment.
                    if (!PrepareOpening(players, () => recording = HostRecordings.Start(game, owner, freeSpace), Elapsed))
                        return 3;
                    for (int seat = 0; seat < players.Count; seat++)
                        if (!peers.Bind(seat, players[seat])) return 3;
                    var local = players[0];
                    if (owner?.Restored != null) local.Resume(game.WatchSerial(0));
                    peers.Play(recording, owner == null ? null : () => owner.Poll(game, local.ReceivedOrders));
                    return 0;
                }
                finally { recording?.Dispose(); }
            }
            catch (Exception e) when (DuelWire.NetworkError(e)) { return 3; }
            finally { foreach (Peer p in players) p.Dispose(); }
        }

        internal static bool TryPublicOpening(string blueprint, RidgeConfig rules, out RidgeMap survey) =>
            RidgeMap.TryBlueprint(blueprint, out survey) && survey.Playable(rules);

        // Public survey admission happens before READY. The private authority
        // resolves the actual opening only after the lobby authenticates its seats.
        internal static Duel? FreshOpening(RidgeMap survey, RidgeConfig rules, bool solo,
            IReadOnlyList<Peer> players, int draw, int? guardSpeed = null, Func<long>? elapsed = null)
        {
            if (players.Count != (solo ? 1 : RidgeCapacity.PairedSeats))
                throw new ArgumentException("Wrong number of authenticated participants.", nameof(players));

            Side first = players[0].Side;
            if (players.Count == RidgeCapacity.PairedSeats && ReferenceEquals(players[0], players[1]))
                throw new ArgumentException("The lobby needs two distinct peers.", nameof(players));
            // Solo supplies one request. The paired game assigns both factions,
            // including when two players ask for the same one.
            Side secondRequest = solo ? first : players[1].Side;
            Duel? opened = null;
            if (!PrepareOpening(players, () =>
            {
                try
                {
                    opened = new Duel(Arena.Ridge, first, secondRequest, rules, solo, survey, draw,
                        guardProjectileSpeed:guardSpeed);
                }
                catch (ArgumentException error) when (RidgeMap.IsUnavailable(error)) { }
            }, elapsed)) return null;
            if (opened == null)
                foreach (var player in players) player.RefuseOpening();
            return opened;
        }

        // The private deployment is synchronous. Give the unbound peers one
        // owner while it runs, then join that owner before binding the game.
        // Liveness pulses never extend the absolute preparation deadline.
        internal static bool PrepareOpening(IReadOnlyList<Peer> players, Action prepare, Func<long>? elapsedMs = null)
        {
            foreach (var player in players)
                if (!player.AwaitingOpening)
                    throw new InvalidOperationException("Opening requires an authenticated lobby participant.");
            var clock = Stopwatch.StartNew();
            Func<long> elapsed = elapsedMs ?? (() => clock.ElapsedMilliseconds);
            bool Retire()
            {
                foreach (var player in players) _ = player.Release();
                return false;
            }
            bool Live()
            {
                if (elapsed() >= DuelSession.StartupTimeoutMs) return false;
                foreach (var player in players)
                    if (!player.Receive(null, 0, out _)) return false;
                return elapsed() < DuelSession.StartupTimeoutMs;
            }
            if (!Live()) return Retire();
            using var prepared = new ManualResetEventSlim();
            var pulses = Task.Factory.StartNew(() =>
            {
                while (!prepared.Wait(LobbyPulseMs))
                {
                    if (!Live()) return Retire();
                    foreach (var player in players)
                        if (!player.SendPreparing()) return Retire();
                }
                return Live() || Retire();
            }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
            bool connected;
            bool started = elapsed() < DuelSession.StartupTimeoutMs;
            try { if (started) prepare(); }
            finally
            {
                prepared.Set();
                connected = pulses.GetAwaiter().GetResult();
            }
            return started && connected;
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
                        nextPulse = clock.ElapsedMilliseconds + LobbyPulseMs;
                    }
                    Thread.Sleep(15);
                }
                return false;
            }
            finally { foreach (Peer p in pending) p.Dispose(); }
        }

        // The host assigns authenticated peers, never a client-supplied seat or
        // faction. Poll in roster order even when connections arrive out of order.
        internal sealed class MatchPeers : IDisposable
        {
            private readonly Duel game;
            private readonly Peer?[] bySeat;
            private readonly Func<int,Duel.WorldGeneration> publish;

            internal MatchPeers(Duel game)
            {
                this.game = game;
                bySeat = new Peer?[game.SeatCount];
                publish = game.NetworkPublisher();
                game.OrderChanged += Changed;
            }

            public void Dispose() => game.OrderChanged -= Changed;

            internal bool Bind(int seat, Peer peer)
            {
                if (!game.IsParticipantSeat(seat) || bySeat[seat] != null || !peer.Bind(game, seat)) return false;
                bySeat[seat] = peer;
                return true;
            }

            private void Changed(RidgeOrderResult result)
            {
                if (game.IsParticipantSeat(result.Seat)) bySeat[result.Seat]?.Notify(result);
            }

            private bool Depart(int seat, Peer peer)
            {
                bySeat[seat] = null;
                peer.Release();
                return Commands.CanIssue(game, seat) &&
                    game.Submit(seat, new Directive(Maneuver.Concede), InputOrigin.Host);
            }

            internal bool Publish(HostCadence cadence, Stopwatch clock, bool changed)
            {
                int requested = 0;
                for (int seat = 0; seat < bySeat.Length; seat++)
                {
                    if (bySeat[seat] is not Peer peer) continue;
                    if (cadence.CanWait(game, seat, clock.ElapsedTicks, changed) && peer.CanDefer()) continue;
                    if (!peer.Request(out bool due))
                    {
                        if (Depart(seat, peer)) return false;
                        continue;
                    }
                    if (due) requested |= 1 << seat;
                }
                if (requested == 0) return true;

                // One committed generation for exactly the readers with room.
                // The transport owns only their immutable private projections.
                var world = publish(requested);
                for (int seat = 0; seat < bySeat.Length; seat++)
                {
                    if ((requested & (1 << seat)) == 0) continue;
                    var peer = bySeat[seat]!;
                    if (!peer.Send(world.View(seat), world.Number))
                    {
                        // A lost connection may change the result. Re-enter
                        // publication through the recording fence in that case.
                        if (Depart(seat, peer)) return false;
                        continue;
                    }
                    cadence.Reported(seat, game.Tick, clock.ElapsedTicks);
                    if (!game.InPlay(seat)) Depart(seat, peer);
                }
                return true;
            }

            internal bool Receive()
            {
                bool changed = false;
                for (int seat = 0; seat < bySeat.Length && game.Winner == RidgeOutcome.Playing; seat++)
                {
                    if (bySeat[seat] is not Peer peer || !game.InPlay(seat)) continue;
                    if (!peer.Receive(game, seat, out bool accepted)) changed |= Depart(seat, peer);
                    changed |= accepted;
                }
                return changed;
            }

            internal void Advance(bool changed)
            {
                if (game.Winner != RidgeOutcome.Playing || game.Paused && !changed && !game.StepPending) return;
                game.ThinkControllers();
                if (game.AllActiveSeatsReady) game.Step();
            }

            internal bool Poll(HostCadence cadence, long now, long leftBeforeWait)
            {
                cadence.Advance(now, leftBeforeWait);
                // Paused Solo still accepts orders at the frozen tick.
                bool changed = Receive();
                Advance(changed);
                return changed;
            }

            internal void Play(HostRecordings? recording, Action? pollOwner)
            {
                var clock = Stopwatch.StartNew();
                var cadence = new HostCadence(Stopwatch.Frequency, Console.Error);
                bool changed = true;
                while (true)
                {
                    // Pin the immutable recording prefix before the final
                    // report. Its write drains during host teardown.
                    if (game.Winner != RidgeOutcome.Playing) recording?.Seal();
                    if (!Publish(cadence, clock, changed)) { changed = true; continue; }
                    if (game.Winner != RidgeOutcome.Playing) return;
                    long left = cadence.Next - clock.ElapsedTicks;
                    if (left > 0) Thread.Sleep((int)Math.Ceiling(left * 1000.0 / Stopwatch.Frequency));
                    changed = Poll(cadence, clock.ElapsedTicks, left);
                    pollOwner?.Invoke();
                }
            }
        }

        // A retry key belongs to this connection and issuing seat. Cache the
        // decision, never the world. Expired, out-of-order or altered retries
        // have no safe interpretation and terminate the stream explicitly.
        internal sealed class Commands
        {
            private readonly DuelOrders.RetryWindow<(Directive Order,RidgeOrderResult Result)> history=new();
            private Duel? match;
            private int viewer;
            internal long Received { get; private set; }

            internal static bool CanIssue(Duel game, int seat) =>
                game.Winner == RidgeOutcome.Playing && game.InPlay(seat) &&
                game.Participants[seat].Controller == RidgeController.Human;

            internal bool Decide(Duel game, int seat, long sequence, Directive order,
                out bool changed, out RidgeOrderResult result)
            {
                changed = false;
                result = default;
                if (!CanIssue(game, seat) ||
                    match != null && (match != game || seat != viewer) ||
                    sequence <= 0 || sequence <= Received - DuelOrders.Window) return false;
                if (sequence <= Received)
                {
                    ref var entry=ref history[sequence];
                    if (!entry.Order.Equals(order)) return false;
                    result = entry.Result;
                    return true;
                }
                if (sequence != Received + 1) return false;
                match = game;
                viewer = seat;
                result = Decide(game, seat, order, out changed);
                history[sequence] = (order, result);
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
                    if (!DirectiveCodec.ValidExtension(order) || order.Unit != 1 ||
                        order.X != game.BoardAgreement || order.Y != game.ConfigRevision)
                        return Refused();
                    changed = game.Submit(seat, new Directive(Maneuver.Commit, 1), InputOrigin.Host);
                    return changed ? new RidgeOrderResult(game.Tick, seat, order.Unit, RidgeOrderStage.Accepted) : Refused();
                }
                if (!DirectiveCodec.RidgeFrame(order, game.Solo && seat == 0))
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
            private Duel? match;
            private int viewer;
            private Task? release;
            private bool invited, deciding;
            private bool preparingOpening, openingConfirmed;
            private long openingQueuedAt;
            private readonly Func<long> openingClock;
            private (long Sequence, Directive Order)? pairTail;
            public long ReceivedOrders => commands.Received;
            public bool ReportDue { get; private set; }
            internal bool CanDefer() => !ReportDue && match != null && views.CanDefer(match, viewer);
            internal long AdmittedAt { get; private set; }
            internal long LastPulse { get; private set; }
            internal long Acknowledged => views.Acknowledged;
            internal long SentChanges => Interlocked.Read(ref views.SentChanges);
            internal long LastCommand { get; private set; }
            internal long LastDecision { get; private set; }
            internal string Disconnect { get; private set; } = "";

            internal bool AwaitingOpening =>
                AdmittedAt != 0 && match == null && release == null && Disconnect.Length == 0;

            internal void RefuseOpening()
            {
                if (!AwaitingOpening)
                    throw new InvalidOperationException("Opening refusal requires an authenticated lobby participant.");
                views.Fail(DuelWire.OpeningUnavailable);
                Stop("opening unavailable");
            }

            internal bool CanBind(Duel game, int seat) => AwaitingOpening &&
                Commands.CanIssue(game, seat) &&
                (game.Participants.Paired && seat != 0 || game.Participants[seat].Faction == Side);

            internal bool Bind(Duel game, int seat)
            {
                if (!CanBind(game, seat)) return false;
                match = game;
                viewer = seat;
                return true;
            }

            public void Notify(RidgeOrderResult change)
            {
                if (release != null || match == null || change.Seat != viewer) return;
                if (!deciding) views.Outcome(0, change);
                else if (transitions.Count < DuelOrders.TransitionReserve) transitions.Add(change);
                else views.Fail(DuelTransport.OrderFailure);
            }

            public void Resume(long serial) => views.Resume(serial);

            public Peer(TcpClient client, Func<long>? openingClock = null)
            {
                socket = client;
                this.openingClock = openingClock ?? Stopwatch.GetTimestamp;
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
            internal bool Receive(Duel? duel, int seat, out bool changed, int allowance = DuelOrders.Window)
            {
                if (allowance < 1 || allowance > DuelOrders.Window)
                    throw new ArgumentOutOfRangeException(nameof(allowance));
                changed = false;
                if (release != null || Disconnect.Length != 0) return false;
                if (duel != match || duel != null &&
                    (seat != viewer || !Commands.CanIssue(duel, seat))) return Stop("invalid command authority");
                try
                {
                    // A full window can arrive with delayed acknowledgements
                    // and retries. Bound work per poll, leaving remaining frames
                    // on the socket until there is room for their decisions.
                    int frames = (pairTail.HasValue ? socket.Available : Available()) / DuelTransport.CommandBytes;
                    if (idle.ElapsedMilliseconds >= 6000) return Stop("idle");
                    if (frames != 0) idle.Restart();
                    for (int i = 0; i < allowance && (pairTail.HasValue || frames > 0); i++)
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
                                if (duel == null || epoch != views.Epoch)
                                    return Stop("bad formation");
                                pairTail = (sequence + 1, second);
                            }
                        }
                        if ((byte)order.Action == DuelWire.Pulse)
                        {
                            long revision = ((long)order.X << 32) | (uint)order.Y;
                            // The client can still be validating its first report when
                            // a lobby heartbeat arrives. Only a session pulse can
                            // reset the reference or acknowledge an offered revision.
                            if (sequence != 0 || order.Unit != 0 || DirectiveCodec.Extended(order) ||
                                (epoch == 0 ? revision != 0 : epoch != views.Epoch || !views.Acknowledge(revision)))
                                return Stop("bad pulse");
                            if (epoch != 0 && views.HasOfferedReport) openingConfirmed = true;
                            LastPulse = Stopwatch.GetTimestamp();
                            continue;
                        }
                        LastCommand = Stopwatch.GetTimestamp();
                        if (duel == null || order.Action > RidgeStanding.Last || epoch != views.Epoch)
                            return Stop("bad command");
                        if (views.HasOfferedReport) openingConfirmed = true;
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
                        if (!Commands.CanIssue(duel, seat)) break;
                    }
                    // Settle the bounded prefix already buffered before judging
                    // the opening deadline. An epoch-zero pulse cannot renew it.
                    return openingConfirmed || openingQueuedAt == 0 || openingClock() - openingQueuedAt <
                        (DuelSession.StartupTimeoutMs + DuelLink.FrameTimeoutMs) * Stopwatch.Frequency / 1000 ||
                        Stop("opening report not confirmed");
                }
                // A simulation failure during a decision must reach the host.
                // Only a peer input failure can withdraw the issuing player.
                catch (Exception e) when (!deciding && DuelWire.NetworkError(e)) { return Stop("input closed"); }
            }

            internal bool Request(out bool due)
            {
                due = false;
                if (match == null || release != null || Disconnect.Length != 0) return false;
                return views.Request(match, viewer, out due, awaitingOpening: !openingConfirmed) || Stop(views.Failure);
            }

            public bool Send(DuelView? view, long source = 0)
            {
                if (release != null || Disconnect.Length != 0) return false;
                if (view == null && preparingOpening) return false;
                if ((view == null) != (match == null) || view != null &&
                    (view.IsAllSeatsObserver || view.Seat != viewer || view.SeatCount != match!.SeatCount ||
                     view.Paired != match.Participants.Paired || view.Own != match.Participants[viewer].Faction ||
                     view.ActiveMask != match.ActiveMask || view.Winner != match.Winner ||
                     view.SightMask != match.SightMask(viewer) ||
                     view.ControlMask != (match.InPlay(viewer) ? match.Participants.ControlMask(viewer) & match.ActiveMask : 0) ||
                     view.Paired && !RidgeRoster.PairedLobby(view, Side, match.Solo)))
                    return Stop("invalid viewer assignment");
                ReportDue = false;
                if (!views.Send(view, source))
                    return Stop(views.Failure.Length == 0 ? "invalid publication" : views.Failure);
                if (view != null && openingQueuedAt == 0) openingQueuedAt = openingClock();
                return true;
            }

            internal bool SendPreparing()
            {
                if (!AwaitingOpening) return false;
                if (!views.Send(null, prelude:DuelWire.Preparing)) return Stop(views.Failure);
                preparingOpening = true;
                return true;
            }

            // Drain a departing seat's final decision without blocking survivors
            // on its socket. The owning lobby joins every drain on shutdown.
            internal Task Release() => release ??= Close();

            private async Task Close()
            {
                try { await views.CompleteAsync().ConfigureAwait(false); }
                finally { socket.Dispose(); input.Dispose(); }
            }

            public void Dispose() => Release().GetAwaiter().GetResult();
        }

        internal sealed class ViewWriter
        {
            // A replaceable state fences reliable decisions and the newest
            // authorized effects. Only the latter can expire under pressure.
            private readonly Channel<(DuelView? View, long Through, long At, long Generation, long Source, byte Prelude)> views =
                Channel.CreateBounded<(DuelView?, long, long, long, long, byte)>(new BoundedChannelOptions(1)
                {
                    SingleReader = true,
                    AllowSynchronousContinuations = false,
                    FullMode = BoundedChannelFullMode.DropOldest
                });
            private readonly Queue<(BattleEvent Event, long At)> pending = new Queue<(BattleEvent, long)>();
            private readonly Queue<(long Sequence, RidgeOrderResult Result)> outcomes =
                new Queue<(long, RidgeOrderResult)>();
            private long queuedSerial, sentSerial, expired, revoked;
            private int eventTick;
            private long queuedOrders, sentOrders, queuedGeneration, releasedGeneration, lastSource;
            private int viewer = -1, active, speed;
            private object? issuer;
            private int sight, control;
            private bool deferred, completed;
            private volatile byte failed;
            private Task? pump;
            internal readonly int Epoch = RandomNumberGenerator.GetInt32(1, int.MaxValue);
            internal long SentBytes, SentFrames, LastSend, MaxAge, MaxEventAge, DrainTicks;
            private long selected, offered, acknowledged, resetThrough;
            private DuelTransport.Audience? granted;
            internal long SentChanges;
            // Local writer diagnostics only. Times are Stopwatch ticks. Wire
            // totals count completed reports, excluding lobby pulses. History
            // is the logical charge, including shared pages at their full size.
            internal long FullBytes, DeltaBytes, RowCopyBytes, EncodeTicks, MaxQueueTicks, MaxWriteTicks;
            internal int HistoryBytes, PeakHistoryBytes, InFlightBytes;
            internal int EncodedRows { get; private set; }
            internal int EncodedBytes { get; private set; }
            internal int SharedBytes { get; private set; }
            internal int CopiedBytes { get; private set; }
            internal long ComparedBytes { get; private set; }
            internal int SkippedBytes { get; private set; }
            internal bool Queued => views.Reader.TryPeek(out _);
            internal long Acknowledged => Interlocked.Read(ref acknowledged);
            internal bool HasOfferedReport => Volatile.Read(ref offered) != 0;

            // The simulation owns the acknowledgement cursor. Under the
            // existing handoff lock include a cut already selected for encode,
            // even before it is offered. A discarded queue entry has no revision.
            private void RetireGrant()
            {
                resetThrough = selected;
                Interlocked.Exchange(ref acknowledged, 0);
            }

            internal bool Acknowledge(long revision)
            {
                long sent = Volatile.Read(ref offered);
                if (revision < 0 || revision > sent || Volatile.Read(ref completed) || failed != 0) return false;
                // The input thread owns the reset fence. A late pulse cannot
                // undo a recovery request or rewind a newer acknowledgement.
                if (revision == 0) resetThrough = Math.Max(resetThrough, sent);
                else if (revision <= resetThrough || revision <= Acknowledged) return true;
                Interlocked.Exchange(ref acknowledged, revision);
                return true;
            }
            internal string Failure { get; private set; } = "";

            public void Start(Stream stream, bool gzip = false, ReportPolicy? policy = null) =>
                pump = WriteViews(stream, gzip, policy);

            internal bool CanDefer(Duel game, int seat) =>
                issuer == game.ReportIdentity && seat == viewer && game.GuardSpeedMmPerSecond == speed &&
                active == game.ActiveMask && revoked == game.EventsRetired(seat) &&
                CanDefer(game.WatchSerial(seat));

            internal bool CanDefer(long serial)
            {
                lock (pending)
                    return !deferred && failed == 0 && Failure.Length == 0 && serial == queuedSerial &&
                        pending.Count == 0 && outcomes.Count == 0;
            }

            internal bool CanDecide
            {
                get { lock (pending) return !completed && failed == 0 && outcomes.Count < DuelOrders.OutcomeLimit - DuelOrders.TransitionReserve; }
            }

            public void Resume(long serial)
            {
                lock (pending) queuedSerial = sentSerial = serial;
            }

            internal bool Fail(byte error)
            {
                lock (pending)
                {
                    if (failed == 0)
                    {
                        Failure = error switch
                        {
                            DuelWire.OpeningUnavailable => "opening unavailable",
                            DuelWire.EventFailure => "combat delivery",
                            _ => "order delivery"
                        };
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
                    if (completed || failed != 0) return false;
                    if (outcomes.Count == DuelOrders.OutcomeLimit) return Fail(DuelTransport.OrderFailure);
                    outcomes.Enqueue((sequence, result));
                    queuedOrders++;
                    return true;
                }
            }

            // Only the simulation writer requests a projection. Keep ordered
            // facts even when the socket is busy. The next poll retries demand
            // against the current world, including on a paused tick. A final
            // cut cannot wait for another poll, so it gets the single tail slot.
            internal bool Request(Duel game, int seat, out bool due, bool awaitingOpening = false)
            {
                due = false;
                if (!game.IsParticipantSeat(seat) || issuer != null && issuer != game.ReportIdentity ||
                    viewer >= 0 && (seat != viewer || game.GuardSpeedMmPerSecond != speed))
                    return Fail(DuelWire.EventFailure);
                long serial = game.WatchSerial(seat), retired = game.EventsRetired(seat);
                if (serial < queuedSerial || retired < revoked) return Fail(DuelWire.EventFailure);
                // Sample outside the writer lock. The simulation owns
                // queuedSerial, and the pump only advances sentSerial.
                bool changed = serial != queuedSerial || retired != revoked;
                var batch = changed ? game.EventsSince(seat, queuedSerial) : default;
                lock (pending)
                {
                    if (completed || failed != 0) return false;
                    if (changed && (batch.Seat != seat || batch.Tick != game.Tick || batch.Through != serial ||
                        batch.Revoked != retired || batch.Retired < retired || batch.Retired > serial ||
                        !Append(batch.Tick, serial, batch.Retired > queuedSerial ? batch.Retired : retired,
                            batch.Events, Stopwatch.GetTimestamp())))
                        return Fail(DuelWire.EventFailure);
                    // Fixed roster grants shrink with the active mask. Retire
                    // at demand, even when a slow reader defers the new view.
                    if (viewer >= 0 && (active != game.ActiveMask || revoked != retired)) RetireGrant();
                    viewer = seat;
                    issuer = game.ReportIdentity;
                    sight = game.Participants.SightMask(seat);
                    control = game.Participants.ControlMask(seat);
                    speed = game.GuardSpeedMmPerSecond;
                    active = game.ActiveMask;
                    revoked = retired;
                    // Keep the demand live across skipped or failed preparation.
                    // Only a successful handoff consumes it.
                    deferred = true;
                    // A guest can spend its local startup window decoding the
                    // first public survey. Pre-session pulses keep the seat
                    // alive, but must not fill TCP with unacknowledged updates.
                    // A revoked queued view releases its generation without offering a report.
                    due = (queuedGeneration == releasedGeneration && (!awaitingOpening || !HasOfferedReport)) ||
                        game.Winner != RidgeOutcome.Playing || !game.InPlay(seat);
                    return true;
                }
            }

            // A later generation can withdraw grants without another poll.
            // It cannot restore a retired participant or change its issuer.
            private bool Requested(DuelView view)
            {
                if (view.Seat != viewer || view.IsAllSeatsObserver || (view.ActiveMask & ~active) != 0) return false;
                int live = view.InPlay(viewer) ? view.ActiveMask : 0;
                return view.SightMask == (sight & live) && view.ControlMask == (control & live);
            }

            public bool Send(DuelView? view, long source = 0, byte prelude = DuelWire.Waiting)
            {
                long now = Stopwatch.GetTimestamp();
                lock (pending)
                {
                    if (completed || failed != 0) return false;
                    // Check even a zero claim so a numbered publication
                    // cannot enter through the direct-report path.
                    if (source < 0 || view != null && !view.MatchesSource(issuer, source) ||
                        source != 0 && (view == null || source <= lastSource || !view.Units.Closed || !Requested(view)) ||
                        source == 0 && lastSource != 0) return false;
                    if (view != null)
                    {
                        if (view.IsAllSeatsObserver || viewer >= 0 && (view.Seat != viewer ||
                            view.GuardSpeedMmPerSecond != speed) ||
                            view.EffectsThrough < revoked ||
                            !Append(view.Tick, view.EventSerial, view.EffectsThrough, view.Events, now))
                            return Fail(DuelWire.EventFailure);
                        if (granted?.Changed(view) == true) RetireGrant();
                        granted = new DuelTransport.Audience(view);
                        viewer = view.Seat;
                        speed = view.GuardSpeedMmPerSecond;
                        active = view.ActiveMask;
                        revoked = view.EffectsThrough;
                        queuedGeneration++;
                    }
                    if (!views.Writer.TryWrite((view, queuedOrders, now, queuedGeneration, source, prelude))) return false;
                    lastSource = source;
                    deferred = false;
                    return true;
                }
            }

            private bool Append(int tick, long through, long cut, ReportRows<BattleEvent> events, long now)
            {
                if (through < queuedSerial || cut < 0 || cut > through || events.Length > BattleEvent.HistoryLimit ||
                    (events.Length != 0 && events[^1].Serial != through)) return false;
                // A lost sight grant retires cues even if this peer skipped the
                // report containing them. Do not shorten our own backlog just
                // because the authority rolled off an already captured prefix.
                if (cut > expired)
                {
                    expired = cut;
                    queuedSerial = Math.Max(queuedSerial, expired);
                    while (pending.Count != 0 && pending.Peek().Event.Serial <= expired) pending.Dequeue();
                }
                long due = through - queuedSerial;
                if (due > events.Length) return false;
                int first = events.Length - (int)due;
                int backlog = BattleEvent.NetworkLimit;
                for (int i = first; i < events.Length; i++)
                {
                    var e = events[i];
                    if (e.Serial != queuedSerial + 1 || e.Tick < eventTick || e.Tick > tick ||
                        tick - e.Tick >= BattleEvent.NetworkTicks) return false;
                    if (pending.Count == backlog) expired = pending.Dequeue().Event.Serial;
                    pending.Enqueue((e, now));
                    queuedSerial = e.Serial;
                    eventTick = e.Tick;
                }
                while (pending.Count != 0 && tick - pending.Peek().Event.Tick >= BattleEvent.NetworkTicks)
                    expired = pending.Dequeue().Event.Serial;
                return true;
            }

            private DuelView? Batch(DuelView view, long generation, long through, out BattleEvent[] events,
                out (long, RidgeOrderResult)[] decisions)
            {
                lock (pending)
                {
                    // Once selected, the writer owns an immutable cut through
                    // actual socket completion. A still-queued grant may have
                    // expired before selection. Release only the view in that
                    // case, carrying every unsent decision into the next poll.
                    if (view.ActiveMask != active || view.EffectsThrough < revoked || granted?.Changed(view) == true)
                    {
                        releasedGeneration = generation;
                        events = Array.Empty<BattleEvent>();
                        decisions = Array.Empty<(long, RidgeOrderResult)>();
                        return null;
                    }
                    selected = SentFrames + 1;
                    long serial = view.EventSerial;
                    long cut = Math.Min(serial, expired);
                    long count = serial - Math.Max(sentSerial,cut);
                    long orders = through - sentOrders;
                    if (count < 0 || count > pending.Count || orders < 0 || orders > outcomes.Count)
                        throw new InvalidDataException();
                    events = count == 0 ? Array.Empty<BattleEvent>() : new BattleEvent[(int)count];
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
                    // The event range is passed separately to WriteReport.
                    // Preserve immutable rows even when retiring a prefix.
                    return cut <= view.EffectsThrough ? view : view.WithEvents(view.Events, cut);
                }
            }

            private async Task WriteViews(Stream stream, bool gzip, ReportPolicy? policy)
            {
                using var output = new MemoryStream();
                using var changes = gzip ? new ReportChanges(policy) : null;
                using var body = new DuelTransport.ReportBody();
                using var deadline = new CancellationTokenSource();
                try
                {
                    DuelTransport.Audience? audience = null;
                    await foreach (var (view, through, at, generation, source, prelude) in views.Reader.ReadAllAsync())
                    {
                        if (failed != 0) break;
                        long started = Stopwatch.GetTimestamp();
                        MaxQueueTicks = Math.Max(MaxQueueTicks, started - at);
                        output.SetLength(0);
                        var frame = output;
                        if (view == null) output.WriteByte(prelude);
                        else
                        {
                            var packet = Batch(view, generation, through, out var events, out var decisions);
                            if (packet == null) continue;
                            bool cut = audience?.Changed(packet) == true;
                            if (cut) changes?.Revoke();
                            audience = new DuelTransport.Audience(packet);
                            bool replaceable = !cut && events.Length == 0 && decisions.Length == 0 && packet.Winner == -1;
                            long encoding = Stopwatch.GetTimestamp();
                            var image = body.Build(Epoch, selected, packet, events, through, decisions, source);
                            if (changes == null) image.WriteTo(output);
                            else frame = changes.Select(image, output, Epoch, view.Seat, selected, Acknowledged, replaceable);
                            EncodeTicks += Stopwatch.GetTimestamp() - encoding;
                            RowCopyBytes += body.CopiedBytes;
                            HistoryBytes = changes?.RetainedBytes ?? 0;
                            PeakHistoryBytes = Math.Max(PeakHistoryBytes, HistoryBytes);
                            Volatile.Write(ref offered, selected);
                        }
                        deadline.CancelAfter(5000);
                        int length = (int)frame.Length;
                        InFlightBytes = length;
                        long writing = Stopwatch.GetTimestamp(), finished;
                        try { await stream.WriteAsync(frame.GetBuffer().AsMemory(0, length), deadline.Token); }
                        finally
                        {
                            finished = Stopwatch.GetTimestamp();
                            MaxWriteTicks = Math.Max(MaxWriteTicks, finished - writing);
                            InFlightBytes = 0;
                        }
                        deadline.CancelAfter(Timeout.Infinite);
                        LastSend = finished;
                        SentBytes += frame.Length;
                        MaxAge = Math.Max(MaxAge, LastSend - at);
                        if (view != null)
                        {
                            if (frame.GetBuffer()[0] == DuelTransport.Changes)
                            {
                                DeltaBytes += frame.Length;
                                Interlocked.Increment(ref SentChanges);
                            }
                            else FullBytes += frame.Length;
                            EncodedRows = body.Visited;
                            EncodedBytes = body.EncodedBytes;
                            SharedBytes = body.SharedBytes;
                            CopiedBytes = body.CopiedBytes;
                            ComparedBytes = changes?.ComparedBytes ?? 0;
                            SkippedBytes = changes?.ReusedBytes ?? 0;
                            lock (pending)
                            {
                                while (pending.Count != 0 && pending.Peek().Event.Serial <= view.EventSerial)
                                {
                                    MaxEventAge = Math.Max(MaxEventAge, LastSend - pending.Dequeue().At);
                                }
                                releasedGeneration = generation;
                                sentSerial = view.EventSerial;
                                while (sentOrders < through) { outcomes.Dequeue(); sentOrders++; }
                                Interlocked.Increment(ref SentFrames);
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
                    lock (pending)
                    {
                        Failure = e is OperationCanceledException ? "write timeout" : "write failed";
                        completed = true;
                        views.Writer.TryComplete();
                    }
                }
                finally { HistoryBytes = 0; }
            }

            public void Complete() => CompleteAsync().GetAwaiter().GetResult();

            internal async Task CompleteAsync()
            {
                long start = Stopwatch.GetTimestamp();
                lock (pending)
                {
                    completed = true;
                    views.Writer.TryComplete();
                }
                try
                {
                    if (pump != null) await pump.ConfigureAwait(false);
                }
                finally
                {
                    // The lobby can outlive a departed seat. After the sole
                    // reader exits, release even a terminal cut stranded by
                    // a failed write, plus this connection's private backlog.
                    while (views.Reader.TryRead(out _)) { }
                    lock (pending)
                    {
                        pending.Clear();
                        pending.TrimExcess();
                        outcomes.Clear();
                        outcomes.TrimExcess();
                        Interlocked.Exchange(ref acknowledged, 0);
                    }
                    DrainTicks = Stopwatch.GetTimestamp() - start;
                }
            }
        }
    }
}
