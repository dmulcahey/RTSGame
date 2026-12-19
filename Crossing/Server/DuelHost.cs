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
                !DuelWire.ValidToken(args[3]) || (args[4] != "0" && args[4] != "1" && args[4] != "2")) return 2;
            var map = (Arena)(args[4][0] - '0');
            var config = RidgeConfig.Default;
            if (args.Length >= 6 && (map != Arena.Ridge || !RidgeConfig.TryParse(args[5], out config))) return 2;

            RidgeMap? board=null;
            if(args.Length==7)
            {
                if(!RidgeMap.TryBlueprint(args[6],out var specified) || specified.CoverCount!=config.CoverCount) return 2;
                board=specified;
            }
            using var listener = new TcpListener(address, port);
            var players = new List<Peer>(2);
            try
            {
                using var owner = HostLibrary.Open(map, bot);
                listener.Start(8);
                Console.WriteLine("READY " + ((IPEndPoint)listener.LocalEndpoint).Port);
                Console.Out.Flush();
                if (!Lobby(listener, Encoding.ASCII.GetBytes(args[3]), bot ? 1 : 2, players)) return 3;
                listener.Stop();
                Side first = players[0].Side;
                Side other = bot ? (first == Side.Custodians ? Side.FarShore : Side.Custodians) : players[1].Side;
                if (bot && owner != null && first != owner.West) return 3;
                Duel game;
                if (owner?.Restored != null)
                {
                    game = owner.Restored;
                    players[0].Resume(game.View(0).EventSerial);
                }
                else
                {
                    // Public geometry and the independent occupancy draws never share a stream.
                    // No invite, readiness order or public rules value predicts either draw.
                    var survey = map == Arena.Ridge ? board ?? RidgeMap.Generate(RandomNumberGenerator.GetInt32(int.MaxValue),false,config?.CoverCount ?? RidgeMap.Breaks) : null;
                    int Draw(int bank) => survey!.StartBasin(bank,RandomNumberGenerator.GetInt32(survey.Slots(bank)),RandomNumberGenerator.GetInt32(RidgeMap.StartsPerBank*2));
                    int starts = survey == null ? 0 : Draw(0) + RidgeMap.StartsPerBank*Draw(1);
                    game = new Duel(map, first, other, config, bot, survey, starts);
                }
                using var recording = HostRecordings.Start(game, owner);
                Play(game, players, recording, owner);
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
            long step = Stopwatch.Frequency / Duel.Rate, next = step, heartbeat = 0;
            bool changed = true;
            while (true)
            {
                // Finish private capture before the final report can trigger
                // disposal of this short-lived host by the session owner.
                if (duel.Winner != -1) recording?.Dispose();
                // Poll input normally during a solo pause. Publish accepted
                // changes even when Tick is frozen. The idle heartbeat is a
                // normal Playing snapshot, never a return to the lobby.
                if (!duel.Paused || changed || duel.Winner != -1 || clock.ElapsedTicks >= heartbeat)
                {
                    for (int seat = 0; seat < players.Count; seat++)
                        if (!players[seat].Send(duel.View(seat)) && duel.Winner == -1)
                        {
                            duel.Submit(seat, new Directive(Maneuver.Concede), InputOrigin.Host);
                            recording?.Dispose();
                            if (players.Count == 2)
                                players[1 - seat].Send(duel.View(1 - seat));
                            return;
                        }
                    heartbeat = clock.ElapsedTicks + Stopwatch.Frequency;
                }
                if (duel.Winner != -1) return;
                long left = next - clock.ElapsedTicks;
                if (left > 0) Thread.Sleep((int)Math.Ceiling(left * 1000.0 / Stopwatch.Frequency));
                next = Math.Max(next + step, clock.ElapsedTicks - 2 * step);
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

        private sealed class Peer : IDisposable
        {
            private readonly TcpClient socket;
            private readonly NetworkStream stream;
            private readonly BinaryReader input;
            private readonly ViewWriter views = new ViewWriter();
            private readonly Stopwatch idle = Stopwatch.StartNew();
            public Side Side { get; private set; }
            public long ReceivedOrders { get; private set; }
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
                    if (idle.ElapsedMilliseconds >= 3000) return false;
                    if (Available() < DuelWire.HelloBytes) return null;
                    uint version = input.ReadUInt32();
                    byte[] invite = input.ReadBytes(token.Length);
                    Side = (Side)input.ReadByte();
                    if (version == DuelWire.Version && Side <= Side.FarShore &&
                        CryptographicOperations.FixedTimeEquals(invite, token))
                    {
                        idle.Restart();
                        views.Start(stream);
                        return true;
                    }
                    stream.WriteByte(DuelWire.Denied);
                }
                catch (Exception e) when (DuelWire.NetworkError(e)) { }
                return false;
            }

            // Only consume complete fixed-size frames. A slow sender never blocks
            // simulation and a flooded connection cannot monopolize a tick.
            public bool Receive(Duel? duel, int seat, out bool changed)
            {
                changed = false;
                try
                {
                    int orders = Available() / DuelWire.OrderBytes;
                    if (orders > 256 || idle.ElapsedMilliseconds >= 6000) return false;
                    if (orders != 0) idle.Restart();
                    for (int i = 0; i < orders; i++)
                    {
                        byte action = input.ReadByte();
                        int unit = input.ReadInt32(), x = input.ReadInt32(), y = input.ReadInt32();
                        if (action == DuelWire.Pulse) continue;
                        ReceivedOrders++;
                        if (duel == null || action > (byte)RidgeStanding.Last) return false;
                        // Both clients must have been sent the first live tick before
                        // orders can count, even for a batch containing the last commit.
                        if (duel.Tick == 0 && action != (byte)Maneuver.Commit &&
                            action != (byte)Maneuver.Concede && action != (byte)Maneuver.FoundHome) continue;
                        if (duel.Map == Arena.Ridge && action == (byte)Maneuver.Commit)
                        {
                            if (unit != 1 || x != duel.BoardAgreement || y != duel.ConfigRevision) continue;
                            changed |= duel.Submit(seat, new Directive(Maneuver.Commit, 1), InputOrigin.Host);
                            continue;
                        }
                        // Follow each directive’s typed frame. Do not
                        // interpret IDs, costs or rule values as destinations.
                        if (duel.Map == Arena.Ridge
                            ? !RidgeFrame((Maneuver)action, unit, x, y, duel.Solo && seat == 0)
                            : action > (byte)Maneuver.Concede || (uint)x > 1000 || (uint)y > 600) continue;
                        changed |= duel.Apply(seat, new Directive((Maneuver)action, unit, x, y));
                        if (duel.Winner != -1) break;
                    }
                    return true;
                }
                catch (Exception e) when (DuelWire.NetworkError(e)) { return false; }
            }

            // The host determines solo mode from its launch, never from a
            // client field. Duel still checks ownership, visibility and cost.
            private static bool RidgeFrame(Maneuver action, int unit, int x, int y, bool solo) => action switch
            {
                Maneuver.Concede => true,
                Maneuver.March or Maneuver.Rally => unit > 0 && x >= RidgeLayout.MinX && x <= RidgeLayout.MaxX && y >= RidgeMap.LowestY && y <= RidgeLayout.MaxY,
                Maneuver.Stance or Maneuver.Duty or Maneuver.Maintain or Maneuver.RallyNode or Maneuver.Reserve
                    or Maneuver.Grid or Maneuver.Shelter or Maneuver.HoldPost or Maneuver.Evacuate or Maneuver.Recover or Maneuver.CancelJob or Maneuver.Breach or Maneuver.Engineer or Maneuver.Escort
                    or Maneuver.Face or Maneuver.Signal or Maneuver.Resupply or Maneuver.ClearSite or Maneuver.Found or Maneuver.SiteBridge
                    or Maneuver.PlaceBase or Maneuver.PlaceDepot or Maneuver.PlaceTower or Maneuver.ResumeSite
                    or Maneuver.SiteWorks or Maneuver.FoundHome or Maneuver.PlaceDock or Maneuver.Land
                    or >= Maneuver.PlaceHall and <= Maneuver.PlaceCrane or Maneuver.Operate
                    => RidgeStanding.Valid(action,unit,x,y),
                Maneuver.Gather => unit > 0 && (uint)x < RidgeLayout.MaxSites && y == 0,
                Maneuver.Attack or Maneuver.Repair => unit > 0 && x > 0 && y == 0,
                Maneuver.Research => unit > 0 && x>=1 && x<=RidgeAdvance.LastProject && y==0,
                Maneuver.CancelResearch => unit>0 && x==0 && y==0,
                Maneuver.Train => unit > 0 && (uint)x <= (int)RidgeDesigns.Last &&
                    RidgeStanding.Recruit((Hull)x) &&
                    (y == 0 || (x == (int)Hull.Worker && y > 0)),
                Maneuver.Build => false, // the public host accepts world-space orders only
                Maneuver.Stop => unit > 0 && x == 0 && y == 0,
                Maneuver.TuneActor => solo && unit>0 && RidgeScope.Supported(RidgeScope.Index(x)) && y>=0,
                Maneuver.TuneFuture => solo && RidgeScope.Renewable(unit) && y>=0,
                Maneuver.Tune => solo && (uint)unit < RidgeConfig.Count && y >= 0,
                Maneuver.Pause => solo && (uint)unit <= 1 && x == 0 && y == 0,
                Maneuver.Step => solo && unit == 0 && x == 0 && y == 0,
                _ => false
            };

            public bool Send(DuelView? view) => views.Send(view);

            public void Dispose()
            {
                views.Complete();
                socket.Dispose();
                input.Dispose();
            }
        }

        internal sealed class ViewWriter
        {
            // The latest state replaces unsent state. Event delivery has a
            // separate ordered queue per connection, including the final volley.
            private readonly Channel<DuelView?> views = Channel.CreateBounded<DuelView?>(
                new BoundedChannelOptions(1)
                {
                    SingleReader = true,
                    AllowSynchronousContinuations = false,
                    FullMode = BoundedChannelFullMode.DropOldest
                });
            private readonly Queue<BattleEvent> pending = new Queue<BattleEvent>();
            private int queuedSerial, sentSerial, eventTick;
            private volatile bool deliveryFailed;
            private Task? pump;

            public void Start(Stream stream) => pump = WriteViews(stream);

            // Begin delivery after the history already present in the restored
            // game. Newly generated events continue at the next exact serial.
            public void Resume(int serial)
            {
                lock (pending) queuedSerial = sentSerial = serial;
            }

            public bool Send(DuelView? view)
            {
                lock (pending)
                {
                    if (deliveryFailed) return false;
                    if (view != null && view.Map == Arena.Ridge && !Append(view))
                    {
                        // A lost serial or sustained pressure is a failed
                        // connection. Do not publish a state missing its hits.
                        deliveryFailed = true;
                        views.Writer.TryComplete();
                        return false;
                    }
                    return views.Writer.TryWrite(view);
                }
            }

            private bool Append(DuelView view)
            {
                // Bound the entire unacknowledged window including any batch
                // already being written. Copy only the new tail of local history.
                int through = view.EventSerial;
                if (through < queuedSerial || through - sentSerial > BattleEvent.Backlog ||
                    view.Events.Length > BattleEvent.Limit ||
                    (view.Events.Length != 0 && view.Events[view.Events.Length - 1].Serial != through)) return false;
                int first = view.Events.Length - (through - queuedSerial);
                if (first < 0) return false;
                for (int i = first; i < view.Events.Length; i++)
                {
                    var e = view.Events[i];
                    if (e.Serial != queuedSerial + 1 || e.Tick < eventTick || e.Tick > view.Tick ||
                        view.Tick - e.Tick >= BattleEvent.Lifetime) return false;
                    pending.Enqueue(e);
                    queuedSerial = e.Serial;
                    eventTick = e.Tick;
                }
                return true;
            }

            private BattleEvent[] Batch(int through)
            {
                lock (pending)
                {
                    // A newer state may already be waiting behind this one.
                    // Events beyond this frame's serial belong to that state.
                    int count = through - sentSerial;
                    if ((uint)count > pending.Count) throw new InvalidDataException();
                    if (count == 0) return Array.Empty<BattleEvent>();
                    var batch = new BattleEvent[count];
                    for (int i = 0; i < count; i++) batch[i] = pending.Dequeue();
                    return batch;
                }
            }

            private async Task WriteViews(Stream stream)
            {
                using var output = new MemoryStream();
                using var writer = new BinaryWriter(output);
                using var deadline = new CancellationTokenSource();
                int sentRevision = -1;
                try
                {
                    await foreach (var view in views.Reader.ReadAllAsync())
                    {
                        if (deliveryFailed) break;
                        output.SetLength(0);
                        if (view == null) writer.Write(DuelWire.Waiting);
                        else DuelWire.WriteView(writer, view, sentRevision, Batch(view.EventSerial));
                        deadline.CancelAfter(5000);
                        await stream.WriteAsync(output.GetBuffer().AsMemory(0, (int)output.Length), deadline.Token);
                        deadline.CancelAfter(Timeout.Infinite);
                        // A queued view can disappear under pressure. Never
                        // reference its settings until a write actually succeeds.
                        if (view != null)
                        {
                            sentRevision = view.ConfigRevision;
                            lock (pending) sentSerial = view.EventSerial;
                        }
                    }
                    if (deliveryFailed)
                    {
                        deadline.CancelAfter(5000);
                        await stream.WriteAsync(new byte[] { DuelWire.EventFailure }, deadline.Token);
                    }
                }
                catch (Exception e) when (DuelWire.NetworkError(e) || e is OperationCanceledException)
                {
                    // Refuse the next enqueue so the other seat gets its result.
                    views.Writer.TryComplete();
                }
            }

            public void Complete()
            {
                // Drain the last view only after authority has stopped.
                views.Writer.TryComplete();
                pump?.GetAwaiter().GetResult();
            }
        }
    }
}
