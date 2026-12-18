#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;

namespace Crossing
{
    internal static class Loopback
    {
        private static void Wait(Func<bool> complete, string phase)
        {
            var timer = Stopwatch.StartNew();
            while (!complete())
            {
                if (timer.Elapsed.TotalSeconds > 12) throw new TimeoutException("Loopback " + phase);
                Thread.Sleep(1);
            }
        }

        private static void Send(DuelLink seat, Directive order)
        {
            if (!seat.Send(order)) throw new IOException("Loopback order rejected. " + seat.Status);
        }

        private static long Resident(Process process)
        {
            process.Refresh();
            return process.WorkingSet64;
        }

        // Exercise the real native listener, client queues and private reports.
        // One fresh server per cycle, both clients in the same long-lived process.
        internal static void Run(string exe, string outputDirectory, int cycles)
        {
            if (cycles < 1) throw new ArgumentOutOfRangeException(nameof(cycles));
            Directory.CreateDirectory(outputDirectory);
            string target = Path.Combine(outputDirectory, "host.json");
            using var client = Process.GetCurrentProcess();
            var config = RidgeConfig.Default;
            var board = RidgeMap.Generate(68231, false, config.CoverCount);
            var runs = new List<object>();
            string binaryHash;
            using (var file = File.OpenRead(exe)) binaryHash = Convert.ToHexString(SHA256.HashData(file));

            for (int cycle = 1; cycle <= cycles; cycle++)
            {
                long clientBefore = Resident(client);
                var samples = new List<object>();
                int[] pads;
                long hostBefore, hostAfter;
                int pid, startTick, endTick;
                double elapsedMs;
                using (var owner = new DuelSession(exe, Side.FarShore, Arena.Ridge, false, "127.0.0.1", config, board))
                {
                    // Read only the process owned by this session. Avoid process
                    // scans and keep the production session API unchanged.
                    var host = typeof(DuelSession).GetField("host", BindingFlags.Instance | BindingFlags.NonPublic)
                        ?.GetValue(owner) as Process ?? throw new InvalidOperationException("Missing session process");
                    pid = host.Id;
                    Wait(() => { owner.Poll(); return owner.Link?.Status == "Waiting for opponent"; }, "admission");
                    using var guest = DuelSession.Join(Side.Custodians, owner.Invite);
                    var a = owner.Link!;
                    var b = guest.Link!;
                    Wait(() => a.Latest != null && b.Latest != null, "private reports");
                    var west = a.Latest!;
                    var east = b.Latest!;
                    if (west.Seat != 0 || east.Seat != 1 || west.Own != Side.FarShore ||
                        east.Own != Side.Custodians) throw new InvalidDataException("Unexpected seats");
                    pads = new[] { west.HomePad, east.HomePad };
                    Send(a, new Directive(Maneuver.Commit, 1));
                    Send(b, new Directive(Maneuver.Commit, 1));
                    Wait(() => a.Latest!.Tick > 0 && b.Latest!.Tick > 0, "start");
                    hostBefore = Resident(host);
                    startTick = a.Latest!.Tick;
                    var clock = Stopwatch.StartNew();
                    // Unique values give an unambiguous acknowledgement even
                    // when an intermediate snapshot is coalesced in transit.
                    for (int i = 1; i <= Duel.Rate; i++)
                    {
                        var link = i % 2 == 1 ? a : b;
                        var before = link.Latest!;
                        int amount = i * RidgeStanding.ReserveStep;
                        if (before.KeepAlloy == amount) throw new InvalidDataException("Unchanged order");
                        var order = new Directive(Maneuver.Reserve, 0, amount, 0);
                        long sent = Stopwatch.GetTimestamp();
                        Send(link, order);
                        DuelView? observed = null;
                        Wait(() => (observed = link.Latest)!.KeepAlloy == amount, "reserve acknowledgement");
                        double dispatchToReportMs = Stopwatch.GetElapsedTime(sent).TotalMilliseconds;
                        Probe.Beat((cycle-1)*Duel.Rate+i,"host-ack");
                        samples.Add(new { before.Seat, amount, sentTick = before.Tick,
                            observedTick = observed!.Tick, dispatchToReportMs });
                    }
                    endTick = a.Latest!.Tick;
                    elapsedMs = clock.Elapsed.TotalMilliseconds;
                    hostAfter = Resident(host);
                    if (endTick <= startTick || b.Latest!.Tick <= 0) throw new InvalidDataException("Clock stalled");
                }
                runs.Add(new { cycle, pid, pads, startTick, endTick, elapsedMs, samples,
                    hostBeforeBytes = hostBefore, hostAfterBytes = hostAfter,
                    clientBeforeBytes = clientBefore, clientAfterBytes = Resident(client),
                    clientManagedBytes = GC.GetTotalMemory(false) });
            }
            File.WriteAllText(target, JsonSerializer.Serialize(new
            {
                binaryHash, board = board.Blueprint(), rules = config.Encode(), tickRate = Duel.Rate,
                measurement = "Dispatch to matching private report including client polling, no display",
                memory = "Working set. Fresh host per cycle. Managed client sample without forced GC.",
                runs
            }, new JsonSerializerOptions { WriteIndented = true }));
        }
    }
}
