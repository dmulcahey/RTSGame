#nullable enable
using System;
using System.IO;
using System.Linq;

namespace Crossing
{
    public sealed partial class Duel
    {
        internal void StageCadenceCasualties()
        {
            using var edit = new Scenario.Edit(this);
            foreach (var actor in units)
                if (actor.Kind == Hull.Patrol) actor.Health = 1;
        }
    }

    public static partial class DuelChecks
    {
        internal static void HostCadenceChecks()
        {
            const int step = 100;
            const int frequency = Duel.Rate * step;
            var output = new StringWriter();
            var clock = new HostCadence(frequency, output);
            long now = 10 * step;
            for (int i = 0; i < 4; ++i)
            {
                now = Math.Max(now, clock.Next);
                clock.Advance(now,0);
                Require(clock.Stride == 1, "One stall exhausted normal reporting");
            }
            Require(clock.LostClock == 6 * step && output.ToString() == "", "Single-stall accounting");
            for (int i = 1; i <= 8; ++i)
            {
                clock.Advance(clock.Next + step,0);
                Require(clock.Stride == (i < 4 ? 1 : i < 8 ? 2 : 4), "Premature or missing overload response");
            }

            // Same number of eligible reports, first on coinciding ticks,
            // then offset per seat. Exclude mandatory publications here.
            CheckDelayedWakeups();
            CadenceFences(clock);
            RosterCadence(clock);
            RevokedEffects();
            var game = DeployedMatch(solo:true);
            for (int seat = 0; seat < game.SeatCount; seat++) clock.Reported(seat, game.Tick, clock.Next);
            Require(!clock.CanWait(game, 0, clock.Next, false), "Deferred readiness at tick zero");
            int total = 0, peak = 0, aligned = 0, alignedPeak = 0;
            for (int tick = 1; tick <= 24; ++tick)
            {
                game.Step();
                clock.Advance(clock.Next + step,0);
                int work = 0;
                for (int seat = 0; seat < game.SeatCount; seat++)
                {
                    Require(!clock.CanWait(game, seat, clock.Next, true), "Deferred a changed position");
                    if (clock.CanWait(game, seat, clock.Next, false)) continue;
                    clock.Reported(seat, game.Tick, clock.Next);
                    work++;
                }
                int together = tick % clock.Stride == 0 ? game.SeatCount : 0;
                peak = Math.Max(peak, work);
                alignedPeak = Math.Max(alignedPeak, together);
                total += work;
                aligned += together;
            }
            Require(total == aligned && total == 12 && peak == 1 && alignedPeak == 2, "Staggered seat work");
            Console.WriteLine($"PASS Cadence aligned={aligned}/{alignedPeak} offset={total}/{peak} reports/peak over 24 ticks");
            for (int i = 0; i < 3; ++i) clock.Advance(clock.Next,0);
            clock.Advance(clock.Next + step/2,0);
            for (int i = 1; i <= 8; ++i)
            {
                clock.Advance(clock.Next,0);
                Require(clock.Stride == (i < 4 ? 4 : i < 8 ? 2 : 1), "Recovery hysteresis");
            }
            var lines = output.ToString().Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
            Require(lines.Length == 2 && lines[0].StartsWith("HOST_SHORTFALL ") &&
                lines[1].StartsWith("HOST_RECOVERED "), "Lost or repeated local pressure notice");
            Order(game, 0, Maneuver.Pause, 1);
            clock.Reported(0, game.Tick, clock.Next);
            Require(!clock.CanWait(game, 0, clock.Next, true) &&
                clock.CanWait(game, 0, clock.Next + frequency - 1, false) &&
                !clock.CanWait(game, 0, clock.Next + frequency, false), "Paused changes or heartbeat");
            Order(game, 0, Maneuver.Concede, 0);
            bool finalDeferred=clock.CanWait(game, 0, clock.Next, false);
            Require(!finalDeferred, "Final report deferred");
            Scenario.ObserveDirectOutcome("HOST_CADENCE","seat-cadence",
                new { Aligned=aligned, Staggered=total, AlignedPeak=alignedPeak, StaggeredPeak=peak,
                    Notices=lines.Length, FinalDeferred=finalDeferred });

            // Inject clock pressure in fractions of one budget, never elapsed
            // measurements. Real staged operations below verify authority and
            // report counts, not the runtime cost of the named workloads.
            PressureTrace("destruction", 1, 1000);
            PressureTrace("mass-orders", 14, 190);
            PressureTrace("bridge-loss", 12, 185);
            PressureTrace("reinforcements", 10, 210);
            PressureTrace("AI", 16, 145);
            PressureTrace("combat-checkpoint", 12, 250);
            Scenario.Probe(Battlefield.CheckBridgeTrafficOrder);
        }

        private static void RosterCadence(HostCadence clock)
        {
            var game = MatchFixtures.Create(RidgeCapacity.Participants);
            CommitRoster(game);
            for (int seat = 0; seat < game.SeatCount; seat++)
            {
                clock.Reported(seat, game.Tick, clock.Next);
                bool due = game.Tick % clock.Stride == seat * clock.Stride / game.SeatCount;
                Require(clock.CanWait(game, seat, clock.Next, true) == !due, $"Wrong cadence for seat {seat}");
            }
            int last = game.SeatCount - 1;
            Require(clock.CanWait(game, last, clock.Next, false) &&
                game.Apply(last, new Directive(Maneuver.Concede)) && game.Winner == RidgeOutcome.Playing &&
                !clock.CanWait(game, last, clock.Next, false), "Deferred final report for a withdrawn viewer");
            try { clock.CanWait(game, game.SeatCount, clock.Next, false); }
            catch (ArgumentOutOfRangeException) { return; }
            throw new InvalidOperationException("Cadence accepted an unknown viewer");
        }

        private static void RevokedEffects()
        {
            const int viewer = 0, ally = 1, enemy = 2;
            var game = MatchFixtures.Create(4, teamSize:2, sight:true);
            CommitRoster(game);
            game.StageRosterGun(ally, 0, automatic:true);
            game.StageRosterGun(enemy, game.Config.Reach(Hull.Patrol) / 2);
            game.Step();
            var shared = game.View(viewer);
            Require(shared.Events.Length > 0 && game.Apply(ally, new Directive(Maneuver.Concede)),
                "Missing shared impact or withdrawal");
            var cut = game.View(viewer);
            Require(cut.EffectsThrough == shared.EventSerial && cut.Events.Length == 0 &&
                !game.CanSeeThrough(viewer, ally), "Missing sight cut");
            foreach (bool queued in new[] { false, true })
            {
                var writer = new DuelHost.ViewWriter();
                if (queued) Require(writer.Send(shared), "Failed to enqueue shared impact");
                Require(writer.Send(cut), "A revoked cue gap disconnected a survivor");
                using var packet = new MemoryStream();
                writer.Start(packet);
                writer.Complete();
                packet.Position = 0;
                using var reader = new BinaryReader(packet);
                Require(reader.ReadByte() == DuelTransport.Report, "Missing sight cut report");
                var decoded = new DuelTransport.Receiver().Read(reader, null, out _);
                Require(decoded.Events.Length == 0 && decoded.EffectsThrough == shared.EventSerial &&
                    decoded.EventSerial == shared.EventSerial && !decoded.InPlay(ally),
                    "A retired impact crossed a revoked sight grant");
            }
        }

        private static void CheckDelayedWakeups()
        {
            // Reproduce a host that finishes well before its deadlines but
            // repeatedly wakes ~11 ms late at 30 Hz. Separate busy neighbors.
            const long step = 300;
            var clock = new HostCadence(Duel.Rate * step);
            for (int i = 0; i < 8; ++i) clock.Advance(clock.Next + step,0);
            clock.Advance(clock.Next,0);
            for (int i = 0; i < 8; ++i) clock.Advance(clock.Next + step / 3,0);
            Require(clock.Stride == 4,"A busy host recovered without headroom");
            for (int i = 0; i < 8; ++i) clock.Advance(clock.Next + step / 3,step / 4);
            Require(clock.Stride == 4,"An insufficient wait counted as headroom");
            // Even a requested wait must not excuse a missed tick.
            for (int i = 0; i < 3; ++i) clock.Advance(clock.Next + step / 3,step / 2);
            clock.Advance(clock.Next + step,step / 2);
            Require(clock.Stride == 4,"A full tick of lag counted toward recovery");
            clock.Advance(clock.Next,0);
            clock.Advance(clock.Next + step / 2,0);
            long lost = clock.LostClock;
            for (int i = 1; i <= 8; ++i)
            {
                long due = clock.Next;
                clock.Advance(due + step / 3,step / 2);
                Require(clock.Stride == (i < 4 ? 4 : i < 8 ? 2 : 1) &&
                    clock.Next == due + step && clock.LostClock == lost,
                    "Timer delay prevented normal reporting or moved a deadline");
            }
        }

        private static void CadenceFences(HostCadence clock)
        {
            // Keep the pump stopped until all pending states have been observed.
            var game = Duel.RidgeVolleyFixture();
            var opening = game.View(0);
            var decisions = new DuelHost.ViewWriter();
            Require(decisions.Send(opening) && decisions.CanDefer(0), "Quiet state was not replaceable");
            var outcome = new RidgeOrderResult(0, 0, 1, RidgeOrderStage.Refused, RidgeReason.Unavailable);
            Require(decisions.Outcome(1, outcome) && !decisions.CanDefer(0), "Deferred pending refusal");
            decisions.Complete();
            var transition = new DuelHost.ViewWriter();
            Require(transition.Outcome(0, outcome) && !transition.CanDefer(0), "Deferred unsequenced transition");
            transition.Complete();
            game.Step();
            clock.Reported(0, 0, clock.Next);
            Require(!game.Solo && clock.CanWait(game, 0, clock.Next, true),
                "Rival acknowledgement signalled through an off-cycle report");
            var volley = game.View(0);
            var events = new DuelHost.ViewWriter();
            Require(volley.EventSerial > 0 && !events.CanDefer(volley.EventSerial) &&
                events.Send(volley) && !events.CanDefer(volley.EventSerial), "Deferred unseen or pending volley");
            using var packet = new MemoryStream();
            events.Start(packet);
            events.Complete();
            Require(events.SentFrames == 1 && events.CanDefer(volley.EventSerial), "Event fence never cleared");
            var failed = new DuelHost.ViewWriter();
            Require(!failed.Fail(DuelWire.EventFailure) && !failed.CanDefer(0), "Hidden writer failure");
            failed.Complete();
        }

        // This close grid puts the first contacts within one flight interval.
        // Check each viewer against its own launch IDs and witnessed removals.
        private static void CadenceImpacts(DuelView launch, DuelView after, bool mass)
        {
            var guards = launch.Units.Where(c => c.Kind == Hull.Patrol).ToArray();
            Require(after.Tick == launch.Tick + 1 && launch.Events.Length == guards.Length &&
                launch.Events.All(e => e.Tick == launch.Tick && e.Phase == RidgeEventPhase.Launch &&
                    e.Target == -1 && e.Damage == 0 && !e.Lethal) &&
                launch.Events.Select(e => e.Source).OrderBy(id => id).SequenceEqual(guards.Select(c => c.Id).OrderBy(id => id)) &&
                guards.Count(c => c.Health == 1) == (mass ? guards.Length : 1),
                $"Seat {after.Seat} lost the staged volley or settled a shot on launch");
            var hits = after.Events.Where(e => e.Tick == after.Tick && e.Lethal).ToArray();
            Require((mass ? hits.Length >= 8 : hits.Length == 1) &&
                hits.Select(e => e.Target).Distinct().Count() == hits.Length,
                $"Seat {after.Seat} tick {after.Tick} expected {(mass ? "mass casualties" : "one casualty")}, saw {hits.Length}");
            foreach (var hit in hits)
            {
                var shot = launch.Events.Single(e => e.Serial == hit.LaunchSerial);
                Require(hit.Phase == RidgeEventPhase.Impact && hit.Damage > 0 &&
                    launch.ReportedContact(hit.Target) is { Kind: Hull.Patrol, Health: 1 } &&
                    after.ReportedContact(hit.Target) == null &&
                    GuardTrace(after, shot.Source, hit.Target, shot.Serial).Serial == hit.Serial,
                    $"Seat {after.Seat} lost flight or removal for casualty {hit.Target}");
            }
            Console.WriteLine($"Cadence seat {after.Seat} tick {launch.Tick} launches={guards.Length} tick {after.Tick} casualties={hits.Length}");
        }

        private static void PressureTrace(string name, int duration, int cost)
        {
            const int budget = 100;
            var game = name switch
            {
                "destruction" or "combat-checkpoint" => Duel.RidgeVolleyFixture(),
                "AI" => Scenario.Open(Arena.Ridge, Side.Custodians, Side.FarShore, solo:true),
                "bridge-loss" => Scenario.Open(Arena.Ridge, Side.Custodians, Side.FarShore,
                    CapacityRules(("fog", 0))),
                _ => ScaleBattle(RidgeConfig.Standard)
            };
            DuelView[]? launch = null;
            switch (name)
            {
                case "destruction":
                    game.StageCadenceCasualties();
                    // Fork with rounds in flight. The one pressured poll still
                    // exercises the casualties, at the first travel cut.
                    game.Step();
                    launch = Enumerable.Range(0, game.SeatCount).Select(game.View).ToArray();
                    break;
                case "mass-orders":
                    Require(game.StageMarchingLines(64, false) == 64, "Missing mass movement orders");
                    break;
                case "bridge-loss":
                    CapacityStart(game);
                    var publicDecks = game.View(0).Layout.PublicMask;
                    Require(!publicDecks.IsEmpty && publicDecks.IsSubsetOf(game.View(0).Layout.OpenMask),
                        "Expected intact public bridges before staging the breach");
                    game.CutPublicSpans();
                    var breached = game.View(0).Layout;
                    Require(breached.PublicMask == publicDecks && !breached.OpenMask.Overlaps(publicDecks),
                        "Failed to cut all public bridges");
                    break;
                case "reinforcements":
                    Require(game.CapacityFixture(0, Hull.Worker, 48).Length == 48, "Missing arriving workers");
                    break;
                case "AI": CapacityStart(game); break;
            }

            // The reference publishes every step. Only the test game may
            // coalesce complete snapshots. Compare the full state every tick.
            var reference = game.CaptureCheckpoint().Restore();
            using var capture = Scenario.Record(reference, 10, 3);
            var clock = new HostCadence(Duel.Rate * budget);
            int seats = game.Solo ? 1 : game.SeatCount;
            var through = new long[seats];
            var pending = new bool[seats];
            game.OrderChanged += result => { if ((uint)result.Seat < seats) pending[result.Seat] = true; };
            long now = 0, next = budget;
            int recovered = -1, reports = 0, peakStride = 0;
            int start = game.Tick;
            int polls = duration + 20;
            for (int i = 0; i < polls; ++i)
            {
                long ready = now + (i < duration ? cost : budget / 2);
                long left = next - ready;
                now = Math.Max(next, ready);
                next = Math.Max(next + budget, now - 2 * budget);
                clock.Advance(now,left);
                Require(clock.Next == next, "Changed fixed-step scheduling");
                peakStride = Math.Max(peakStride, clock.Stride);
                if (game.Solo) { game.Think(1); reference.Think(1); }
                game.Step();
                reference.Step();
                for (int seat = 0; seat < seats; seat++)
                {
                    _ = reference.View(seat);
                    long serial = game.WatchSerial(seat);
                    if (clock.CanWait(game, seat, now, i == 0) && serial == through[seat] && !pending[seat])
                    {
                        Require(launch == null, "Deferred the first impact report");
                        continue;
                    }
                    var report = game.View(seat);
                    Require(report.EventSerial == serial && report.Events.Length >= serial - through[seat],
                        "Missing visible event across deferred views");
                    if (launch != null) CadenceImpacts(launch[seat], report, name == "destruction");
                    through[seat] = serial;
                    pending[seat] = false;
                    clock.Reported(seat, game.Tick, now);
                    reports++;
                }
                launch = null;
                if (i == 0 && name == "combat-checkpoint")
                {
                    Require(game.WatchSerial(0) > 0, "Checkpoint missed combat");
                    launch = Enumerable.Range(0, seats).Select(game.View).ToArray();
                    capture.Capture().Verify();
                }
                Require(game.Tick == start + i + 1 && game.Winner == -1,
                    $"Stopped {name} at tick {game.Tick} poll {i}, outcome {game.Winner}");
                Require(game.SaveState().SequenceEqual(reference.SaveState()),
                    $"Divergent authority in {name} at poll {i}");
                if (i >= duration && recovered < 0 && next - now == budget && clock.Stride == 1)
                    recovered = i - duration + 1;
            }
            var replay = capture.Capture();
            replay.Verify();
            var actual = game.Recording!.Capture();
            actual.Verify();
            Require(actual.FinalFingerprint == replay.FinalFingerprint &&
                (name != "AI" || replay.Inputs.Any(input => input.Origin == InputOrigin.Controller)),
                "Lost decision or changed final fingerprint");
            // From two budgets in arrears to one free budget takes six
            // half-cost polls. The sixth already counts toward restoration.
            int bound = duration == 1 ? 6 : 6 + 8 - 1;
            Require(recovered > 0 && recovered <= bound &&
                (duration == 1 ? peakStride == 1 && reports == seats * polls :
                    peakStride == 4 && reports < seats * polls), $"Unbounded or ineffective {name} recovery={recovered} stride={peakStride} reports={reports}/{seats*polls}");
            Scenario.ObserveDirectOutcome("HOST_CADENCE","pressure-"+name,
                new { StartTick=start, EndTick=game.Tick, ReferenceTick=reference.Tick, Reports=reports,
                    Seats=seats, PeakStride=peakStride, RecoveryPolls=recovered,
                    SameReplay=actual.FinalFingerprint==replay.FinalFingerprint });
            Console.WriteLine($"PASS Cadence {name} polls={polls} pressure={duration}x{cost}/{budget} reports={reports}/{seats*polls} " +
                $"peakStride={peakStride} lostClock={clock.LostClock} recoveryPolls={recovered} fingerprint={actual.FinalFingerprint}");
        }
    }
}
