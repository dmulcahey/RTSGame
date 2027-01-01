#nullable enable
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Threading;

namespace Crossing
{
    public static partial class DuelChecks
    {
        // The batch launcher gives every case a fresh HOME and strips CROSSING_*.
        // Pass MERIDIAN_CONTENTION=verify for an untimed rehearsal, or the absolute
        // pinned CROSSING_TOOLS directory for an isolated --jobs 1 measurement.
        private static bool? ContentionMode([CallerFilePath] string source = "")
        {
            var tools = Environment.GetEnvironmentVariable("MERIDIAN_CONTENTION");
            if (tools == null) return null;
            if (tools == "verify") return false;
            Require(Path.IsPathFullyQualified(tools),"Expected verify or absolute Crossing tools directory");
            var root = Path.GetFullPath("../..",Path.GetDirectoryName(source)!);
            var request = new ProcessStartInfo(Path.Combine(root,"Crossing/Tools/python.sh"))
            {
                UseShellExecute = false,
                ArgumentList = { "-B",Path.Combine(root,"benchmark/isolation.py"),"owned","measure","--project",root },
                Environment = { ["CROSSING_TOOLS"] = tools }
            };
            using var owner = Process.Start(request)!;
            owner.WaitForExit();
            Require(owner.ExitCode == 0,"Contention timing requires benchmark/run-comparison.sh measure ownership");
            return true;
        }

        private enum Part { Step, Views, Operation, Fixture }
        private sealed class Cost
        {
            internal readonly bool Timed;
            internal int Steps, Reports, Operations, Fixtures;
            internal Cost(bool timed) => Timed = timed;
            public long Step { get; internal set; }
            public long Views { get; internal set; }
            public long Operation { get; internal set; }
            public long Fixture { get; internal set; }
            public long ProducerBytes { get; internal set; }
            public long NestedBytes { get; internal set; }
            public long AttributedBytes => RidgePreparation.Allocations.Sum(ProducerBytes,NestedBytes);
            public int Pending { get; internal set; }
            public long Service => Step + Views + Operation;
        }

        // Assertions, log formatting, full-state comparison and replay stay outside
        // each segment. Step includes live recording, AI and the paid-ticket observer.
        // Views covers both filtered cuts and pair 5's held send. Fixture-only
        // recorder edits are separate. The delivery pump runs on another thread.
        private readonly struct Segment : IDisposable
        {
            private readonly Cost? cost;
            private readonly Part part;
            private readonly long start;
            private readonly RidgePreparation.Allocations? meter;
            internal Segment(Cost? row,Part kind)
            {
                cost = row;
                part = kind;
                meter = row == null || kind == Part.Fixture ? null : RidgePreparation.Allocations.Begin();
                start = row?.Timed == true ? Stopwatch.GetTimestamp() : 0;
            }
            public void Dispose()
            {
                if (cost == null) return;
                long elapsed = cost.Timed ? Stopwatch.GetTimestamp() - start : 0;
                if (meter != null)
                using (meter)
                {
                    var bytes = meter.Split();
                    cost.ProducerBytes = RidgePreparation.Allocations.Sum(cost.ProducerBytes,bytes.Producer);
                    cost.NestedBytes = RidgePreparation.Allocations.Sum(cost.NestedBytes,bytes.Nested);
                }
                switch (part)
                {
                    case Part.Step: cost.Step += elapsed; cost.Steps++; break;
                    case Part.Views: cost.Views += elapsed; cost.Reports++; break;
                    case Part.Operation: cost.Operation += elapsed; cost.Operations++; break;
                    case Part.Fixture: cost.Fixture += elapsed; cost.Fixtures++; break;
                }
            }
        }

        private static void ProducerAllocationChecks()
        {
            var cost = new Cost(false);
            const int ranges = 2;
            var blocks = new byte[ranges+1][];
            const int payload = 4096;
            int owner = Environment.CurrentManagedThreadId;
            long remote = 0;
            using var ready = new ManualResetEventSlim();
            long before = GC.GetAllocatedBytesForCurrentThread();
            using (new Segment(cost,Part.Step))
            {
                // Force at least one off-thread range. Measure only the escaped
                // payload there so an inline range cannot satisfy the assertion.
                RidgePreparation.Allocations.Track(i => blocks[i] = new byte[payload])(ranges);
                RidgePreparation.Run(ranges,i =>
                {
                    bool worker = Environment.CurrentManagedThreadId != owner;
                    if (!worker) Require(ready.Wait(TimeSpan.FromSeconds(10)),"No preparation worker");
                    long start = GC.GetAllocatedBytesForCurrentThread();
                    blocks[i] = new byte[payload];
                    if (worker)
                    {
                        Interlocked.Add(ref remote,GC.GetAllocatedBytesForCurrentThread()-start);
                        ready.Set();
                    }
                },() => throw new InvalidOperationException("Unexpected allocation control retry"));
            }
            long upper = GC.GetAllocatedBytesForCurrentThread()-before;
            Require(remote >= payload && cost.NestedBytes >= remote && cost.NestedBytes < remote + payload &&
                cost.ProducerBytes >= payload && cost.ProducerBytes <= upper &&
                cost.AttributedBytes == cost.ProducerBytes + cost.NestedBytes &&
                RidgePreparation.Allocations.Sum(-1,cost.NestedBytes) == -1,
                $"Preparation allocations producer={cost.ProducerBytes}/{upper} nested={cost.NestedBytes}/{remote}");
            GC.KeepAlive(blocks);

            var game = Scenario.Open(Arena.Ridge,Side.FarShore,Side.Custodians);
            Scenario.Audience(game);
            var watch = new RidgeWatch(game);
            bool Empty() => watch.ProducerStepBytes == -1 && watch.ProducerReportBytes == -1 &&
                watch.NestedStepBytes == -1 && watch.NestedReportBytes == -1;
            Require(watch.PollLive((1000000L+Duel.Rate-1)/Duel.Rate) == 0 && Empty(),"Pending allocation sample");
            watch.DrainLive();
            Require(watch.PollLive(1) == 1 && watch.ProducerStepBytes >= 0 && watch.ProducerReportBytes > 0 &&
                watch.NestedStepBytes >= 0 && watch.NestedReportBytes >= 0,"Missing publication allocations");
            Require(watch.PollLive(0) == 0 && Empty(),"Repeated allocation sample");
        }

        private static void SamplePair(int pair,Arm same,Arm offset,bool timed,RidgeMap survey)
        {
            // One instrumented warm-up per schedule. Reverse the first arm on
            // every pass. Use the original two verified archives as the oracles.
            const int repeats = 4;
            for (int pass = 0; pass <= repeats; pass++)
            for (int order = 0; order < 2; order++)
            {
                int at = (pass + order) % 2 == 1 ? Together : Apart;
                var control = at == Together ? same : offset;
                var costs = Enumerable.Range(0,End).Select(_ => new Cost(timed)).ToArray();
                var trial = Exercise(pair,at,survey,costs);
                Require(trial.Archive == control.Archive && trial.Work == control.Work &&
                    trial.Drain == control.Drain && trial.Opening.SequenceEqual(control.Opening),
                    $"Pair {pair} repeat {pass}/{at} differed from the verified schedule");
                for (int i=0; i<End; i++)
                {
                    int t = i+1;
                    var row = costs[i];
                    int operations = pair == 7 ? 0 : pair == 6 && t>=at && t<at+3 ? 1 :
                        t == at ? (pair == 5 ? 2 : 1) : 0;
                    int fixtures = (pair == 6 && t<=4 || pair == 7 && t==Together) ? 1 : 0;
                    Require(row.Steps == 1 && row.Reports == (pair == 5 && t == Together ? 2 : 1) &&
                        row.Operations == operations && row.Fixtures == fixtures &&
                        row.Pending == (pair == 5 && t<at ? control.Work.other : 0),
                        $"Pair {pair} missing work or changed backlog at {pass}/{at}/{t}");
                }
                if (pass == 0) continue;
                int first = trial.Frames[0].tick;
                long worst = costs.Max(c => c.Service);
                int peak = Array.FindIndex(costs,c => c.Service == worst);
                var sample = JsonSerializer.Serialize(new {
                    pair, pass, order, first, second = first + at - 1, trial.Archive,
                    trial.Payload, trial.Drain, trial.HeapStart, trial.HeapHigh,
                    peakCount = trial.Work.peak, otherCount = trial.Work.other,
                    backlog = trial.Work.backlog, events = trial.Work.events,
                    frequency = Stopwatch.Frequency, rate = Duel.Rate,
                    worstTick = first + peak, overBudget = costs.Count(c => c.Service > Stopwatch.Frequency / Duel.Rate),
                    costs
                });
                if (timed) Console.WriteLine("CONTENTION_SAMPLE " + sample);
                else
                {
                    using var read = JsonDocument.Parse(sample);
                    var rows = read.RootElement.GetProperty("costs");
                    Require(rows.GetArrayLength() == End && rows[0].GetProperty("Service").GetInt64() == 0 &&
                        rows.EnumerateArray().All(row => row.GetProperty("ProducerBytes").GetInt64() > 0 &&
                            row.GetProperty("NestedBytes").GetInt64() >= 0 &&
                            row.GetProperty("AttributedBytes").GetInt64() == row.GetProperty("ProducerBytes").GetInt64() +
                                row.GetProperty("NestedBytes").GetInt64()),"Invalid untimed contention receipt");
                }
            }
            if (pair == 5) PressureRecovery(timed);
            Console.WriteLine($"PASS pair={pair} repeats={repeats} warmups=1 measured={timed}");
        }

        // HOST_CADENCE checks the policy and its fences against a scripted clock.
        // Here we also run a real clock through an explicitly blocked host loop.
        // Keep these induced stalls out of the natural pair samples.
        private static void PressureRecovery(bool timed)
        {
            const int blocked = 12, polls = blocked + 20; // HOST_CADENCE combat pressure and drain
            long frequency = Stopwatch.Frequency, step = frequency / Duel.Rate;
            var game = Duel.RidgeVolleyFixture(repair:true);
            var reference = Duel.RestoreState(game.SaveState());
            var cadence = new HostCadence(frequency);
            var through = new long[game.SeatCount];
            var pending = new bool[game.SeatCount];
            game.OrderChanged += result => { if ((uint)result.Seat < pending.Length) pending[result.Seat] = true; };
            var stride = new int[polls];
            var lag = new long[polls];
            var left = new long[polls];
            int reports = 0, recovered = -1;
            long start = timed ? Stopwatch.GetTimestamp() : 0, now = 0, released = 0, elapsed = 0;
            for (int i=0; i<polls; i++)
            {
                long due = i < blocked ? now + step * 2 : cadence.Next;
                // The forced stall represents busy service, never idle time.
                if (i >= blocked) left[i] = cadence.Next - (timed ? Stopwatch.GetTimestamp() - start : now);
                if (timed)
                {
                    while ((now = Stopwatch.GetTimestamp() - start) < due)
                        Thread.Sleep((int)Math.Ceiling((due - now) * 1000.0 / frequency));
                }
                else now = Math.Max(now,due);
                lag[i] = now - cadence.Next;
                cadence.Advance(now,left[i]);
                stride[i] = cadence.Stride;
                game.Step();
                for (int seat=0; seat<game.SeatCount; seat++)
                {
                    long serial = game.WatchSerial(seat);
                    if (cadence.CanWait(game,seat,now,false) && through[seat] == serial && !pending[seat]) continue;
                    var view = game.View(seat);
                    Require(view.EventSerial == serial && view.Events.Length >= serial-through[seat],
                        "Missed authority during pressure recovery");
                    through[seat] = serial;
                    pending[seat] = false;
                    cadence.Reported(seat,game.Tick,now);
                    reports++;
                }
                if (i == blocked - 1) released = timed ? Stopwatch.GetTimestamp() - start : now;
                if (i >= blocked && recovered < 0 && cadence.Stride == 1 && cadence.Next > now)
                {
                    recovered = game.Tick;
                    elapsed = (timed ? Stopwatch.GetTimestamp() - start : now) - released;
                }
            }
            Advance(reference,polls);
            var recovery = JsonSerializer.Serialize(new {
                blocked, polls, frequency, step, stride, lag, left, cadence.LostClock, reports, recovered, elapsed,
                West=game.WatchSerial(0), East=game.WatchSerial(1)
            });
            if (timed) Console.WriteLine("CONTENTION_PRESSURE " + recovery);
            Require(stride[blocked-1] == 4 && cadence.Stride == 1 && recovered > blocked &&
                reports < polls * game.SeatCount, "Host failed to recover after forced stalls: " + recovery);
            Require(through.Select((serial,seat) => serial==game.WatchSerial(seat)).All(ok=>ok) &&
                !pending.Any(p => p), "Pending authority after forced stalls");
            Require(game.SaveState().SequenceEqual(reference.SaveState()),"Host state changed after forced stalls");
        }
    }
}
