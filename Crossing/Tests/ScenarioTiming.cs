#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text.Json;
using System.Threading;

namespace Crossing
{
    internal sealed partial class Scenario
    {
        private static readonly AsyncLocal<CaseTiming?> timingCase = new();

        internal enum TimingPhase { Setup, Live, Verify }

        internal static CaseTiming MeasureTiming(string caseId) => new(caseId);
        internal static void StartTimedGameplay(Duel game) => timingCase.Value?.Start(game, null);
        internal static TimingSegment TimedGameplay(Duel game, string branch, string? casePrefix = null) =>
            timingCase.Value is { } active && active.Owns(casePrefix) ? new(active, game, branch) : default;
        internal static TimingSegment TimedDrillGameplay(string branch) =>
            timingCase.Value is { } active && active.IsManagedDrill ? new(active, branch) : default;
        internal static void TimingDrillStep(Drill game, int tick, int generation, int actorRows) =>
            timingCase.Value?.DrillStep(game, tick, generation, actorRows);
        internal static void TimingDrillOrder(Drill game, Command command, bool accepted, int tick, int generation, int actorRows) =>
            timingCase.Value?.DrillOrder(game, command, accepted, tick, generation, actorRows);
        internal static TimingExclusion TimingReplay(MatchCursor cursor) => new(timingCase.Value, cursor);
        internal static TimingExclusion TimingVerification() => new(timingCase.Value, null);
        internal static TimingFixtureScope TimingFixture(Duel game) => new(timingCase.Value, game);
        internal static void TimingAuthority(Duel game) => timingCase.Value?.BeforeAuthority(game);
        internal static void TimingStep(Duel game, int before, int actorRows)
        {
            timingCase.Value?.Step(game, before, actorRows);
#if CROSSING_PROBE
            if (game.Tick > before) global::Crossing.Probe.ControlStep(game);
#endif
        }
        internal static void TimingOrder(Duel game, bool accepted) => timingCase.Value?.Order(game, accepted);

        // Only the running case supplies identity. Durable observations are separate
        // from both timing statistics and changeable human-readable diagnostics.
        internal static void ObserveOutcome(string name, object facts, string? casePrefix = null)
        {
            if (timingCase.Value is { } active) active.Observe(name, facts, casePrefix);
            else if (casePrefix == null) current.Value?.direct?.Add((name, facts));
        }

        // Only the named suite's own whole-suite scope receives these. A family
        // ticket reusing the same delegate, a nested probe or another suite never
        // does. They publish with case-complete only after the suite returns.
        internal static void ObserveDirectOutcome(string suite, string name, object facts)
        {
            string key = Checks.Resolve(suite).Key;
            if (timingCase.Value == null && current.Value is { direct: { } rows } scope && scope.suite == key)
                rows.Add((name, facts));
        }

        // A whole-suite command has no family ticket. Collect its actual
        // delegate owners, and publish only after recording validation.
        private List<(string Name, object Facts)>? direct;
        private readonly List<string> directOwners = new();

        private static void WriteObservation(string id, string name, object facts) =>
            Console.WriteLine("SCENARIO_OBSERVATION " + JsonSerializer.Serialize(
                new { Schema = 1, CaseId = id, Name = name, Facts = facts }));

        private void Returned(Delegate owner)
        {
            if (direct == null) return;
            var method = owner.Method;
            directOwners.Add($"{method.DeclaringType!.Name}.{method.Name}");
        }

        internal static void InvokeOwner<T>(Action<T> test, T arg)
        {
            test(arg);
            current.Value?.Returned(test);
        }

        internal static void InvokeOwner(Action test, bool probe = false)
        {
            if (probe) Probe(test);
            else test();
            current.Value?.Returned(test);
        }

        private void PublishDirect(string key, Action test)
        {
            if (direct == null) return;
            if (directOwners.Count == 0) Returned(test);
            foreach (var item in direct) WriteObservation(key, item.Name, item.Facts);
            if (directOwners.Count == 1)
                WriteObservation(key, "case-complete", new { Owner = directOwners[0], Passed = true });
            else
                WriteObservation(key, "case-complete", new { Owners = directOwners, Passed = true });
        }

        internal readonly struct TimingSegment : IDisposable
        {
            private readonly CaseTiming? timing;

            internal TimingSegment(CaseTiming? active, Duel game, string branch)
            {
                timing = active?.Start(game, branch) == true ? active : null;
            }

            internal TimingSegment(CaseTiming active, string branch)
            {
                timing = active.StartDrill(branch) ? active : null;
            }

            public void Dispose() => timing?.End();
        }

        internal readonly struct TimingFixtureScope : IDisposable
        {
            private readonly CaseTiming? timing;

            internal TimingFixtureScope(CaseTiming? active, Duel game)
            {
                timing = active?.EnterFixture(game) == true ? active : null;
            }

            public void Dispose() => timing?.LeaveFixture();
        }

        internal readonly struct TimingExclusion : IDisposable
        {
            private readonly CaseTiming? timing;
            private readonly (TimingPhase Phase, MatchCursor? Cursor)? prior;

            internal TimingExclusion(CaseTiming? active, MatchCursor? cursor)
            {
                prior = active?.EnterVerification(cursor);
                timing = active;
            }

            public void Dispose()
            {
                if (prior is { } state) timing!.LeaveVerification(state);
            }
        }

        internal sealed class CaseTiming : IDisposable
        {
            private readonly CaseTiming? previous = timingCase.Value;
            private readonly Stopwatch clock = Stopwatch.StartNew();
            private readonly int thread = Environment.CurrentManagedThreadId;
            private readonly string caseId;
            private readonly long[] phaseTime = new long[3];
            private readonly HashSet<string> branches = new(StringComparer.Ordinal);
            private readonly Dictionary<Duel, int> measuredWorlds = new(ReferenceEqualityComparer.Instance);
            private readonly List<TimingSpan> spans = new();
            private TimingSpan? spanStart;
            private long since, setupTicks, liveTicks, heldSteps, actorRows, acceptedOrders, rejectedOrders;
            private long drillLiveStart;
            private bool drillActive;
            private TimingPhase phase;
            private int excluded, fixtureDepth, lastTick;
            private Duel? liveGame;
            private bool implicitBoundary;
            private MatchCursor? replayCursor;
            private string? gap;

            internal CaseTiming(string caseId)
            {
                this.caseId = caseId;
                timingCase.Value = this;
            }

            internal bool IsManagedDrill => caseId == "DRILL.Managed" && Drill.Hz == 30;

            internal bool Owns(string? prefix) =>
                prefix == null || caseId.StartsWith(prefix, StringComparison.Ordinal);

            internal void Observe(string name, object facts, string? casePrefix)
            {
                if (Owns(casePrefix))
                    WriteObservation(caseId, name, facts);
            }

            private void Incomplete(string reason) => Interlocked.CompareExchange(ref gap, reason, null);

            private bool OnOwnerThread()
            {
                if (thread == Environment.CurrentManagedThreadId) return true;
                Incomplete("concurrent-or-async-work");
                return false;
            }

            private void ChangePhase(TimingPhase next)
            {
                long now = clock.Elapsed.Ticks;
                if (now >= since)
                {
                    phaseTime[(int)phase] += now - since;
                    since = now;
                }
                else Incomplete("unattributed-live-work");
                phase = next;
            }

            private static bool BoundedSpanName(string name)
            {
                if (name.Length > 128 || string.IsNullOrWhiteSpace(name)) return false;
                foreach (char value in name)
                    if (value is < ' ' or > '~') return false;
                return true;
            }

            private TimingSpan ReadSpan(string name) => new(1, caseId, name,
                phaseTime[(int)TimingPhase.Live] / 10, liveTicks, heldSteps, actorRows, acceptedOrders, rejectedOrders);

            internal bool Start(Duel game, string? branch)
            {
                if (!OnOwnerThread()) return false;
                if (phase != TimingPhase.Setup || excluded != 0 || fixtureDepth != 0 || liveGame != null ||
                    implicitBoundary || (branch == null ? branches.Count != 0 :
                        !BoundedSpanName(branch) || !branches.Add(branch)))
                {
                    Incomplete("multiple-or-nested-gameplay-boundaries");
                    return false;
                }
                if (measuredWorlds.TryGetValue(game, out int priorTick) && priorTick != game.Tick)
                    Incomplete("unattributed-live-work");
                implicitBoundary = branch == null;
                liveGame = game;
                lastTick = game.Tick;
                if (branch != null) spanStart = ReadSpan(branch);
                ChangePhase(TimingPhase.Live);
                return true;
            }

            internal bool StartDrill(string branch)
            {
                if (!OnOwnerThread()) return false;
                if (phase != TimingPhase.Setup || excluded != 0 || fixtureDepth != 0 || liveGame != null ||
                    drillActive || implicitBoundary || !BoundedSpanName(branch) || !branches.Add(branch))
                {
                    Incomplete("multiple-or-nested-gameplay-boundaries");
                    return false;
                }
                drillActive = true;
                drillLiveStart = phaseTime[(int)TimingPhase.Live];
                spanStart = ReadSpan(branch);
                ChangePhase(TimingPhase.Live);
                return true;
            }

            internal void End()
            {
                if (!OnOwnerThread()) return;
                if (implicitBoundary || excluded != 0 || fixtureDepth != 0 || spanStart is not { } start ||
                    (!drillActive && (liveGame == null || liveGame.Tick != lastTick)))
                {
                    Incomplete("unattributed-live-work");
                    return;
                }
                if (liveGame != null) measuredWorlds[liveGame] = lastTick;
                liveGame = null;
                ChangePhase(TimingPhase.Setup);
                spanStart = null;
                if (drillActive && liveTicks == start.LiveTicks)
                {
                    // An order-only exercise can pass its assertions but has no 30 Hz rate.
                    phaseTime[(int)TimingPhase.Setup] += phaseTime[(int)TimingPhase.Live] - drillLiveStart;
                    phaseTime[(int)TimingPhase.Live] = drillLiveStart;
                    acceptedOrders = start.AcceptedOrders;
                    rejectedOrders = start.RejectedOrders;
                    branches.Remove(start.Name);
                    drillActive = false;
                    return;
                }
                drillActive = false;
                var end = ReadSpan(start.Name);
                if (end.LiveUs < start.LiveUs || end.LiveTicks < start.LiveTicks || end.HeldSteps < start.HeldSteps ||
                    end.ActorRows < start.ActorRows || end.AcceptedOrders < start.AcceptedOrders ||
                    end.RejectedOrders < start.RejectedOrders)
                {
                    Incomplete("unattributed-live-work");
                    return;
                }
                // Subtract rounded cumulative times so adjacent spans add
                // up exactly to the case's published live microseconds.
                spans.Add(end with
                {
                    LiveUs = end.LiveUs - start.LiveUs,
                    LiveTicks = end.LiveTicks - start.LiveTicks,
                    HeldSteps = end.HeldSteps - start.HeldSteps,
                    ActorRows = end.ActorRows - start.ActorRows,
                    AcceptedOrders = end.AcceptedOrders - start.AcceptedOrders,
                    RejectedOrders = end.RejectedOrders - start.RejectedOrders
                });
            }

            internal (TimingPhase Phase, MatchCursor? Cursor)? EnterVerification(MatchCursor? cursor)
            {
                if (!OnOwnerThread()) return null;
                var prior = (phase, replayCursor);
                excluded++;
                replayCursor = cursor;
                // Restoration is setup. A replay during the live transition
                // is verification work, including the elapsed wall time.
                if (phase != TimingPhase.Verify && (cursor == null || phase == TimingPhase.Live))
                    ChangePhase(TimingPhase.Verify);
                return prior;
            }

            internal void LeaveVerification((TimingPhase Phase, MatchCursor? Cursor) prior)
            {
                if (!OnOwnerThread()) return;
                excluded--;
                replayCursor = prior.Cursor;
                if (phase != prior.Phase) ChangePhase(prior.Phase);
            }

            internal bool EnterFixture(Duel game)
            {
                if (!OnOwnerThread()) return false;
                if (excluded != 0)
                {
                    if (OwnsLiveWorld(game) || measuredWorlds.ContainsKey(game))
                        Incomplete("fixture-edit-during-gameplay");
                    return false;
                }
                if (phase != TimingPhase.Live && fixtureDepth == 0) return false;
                if (!OwnsLiveWorld(game) || game.Tick != lastTick)
                {
                    Incomplete("fixture-edit-during-gameplay");
                    return false;
                }
                if (fixtureDepth++ == 0) ChangePhase(TimingPhase.Setup);
                return true;
            }

            internal void LeaveFixture()
            {
                if (!OnOwnerThread()) return;
                if (liveGame?.Tick != lastTick) Incomplete("fixture-edit-during-gameplay");
                if (--fixtureDepth == 0) ChangePhase(TimingPhase.Live);
            }

            internal void Step(Duel game, int before, int rows)
            {
                if (!OnOwnerThread() || excluded != 0 || fixtureDepth != 0) return;
                long advanced = (long)game.Tick - before;
                if (phase == TimingPhase.Setup)
                {
                    if (measuredWorlds.ContainsKey(game)) Incomplete("unattributed-live-step");
                    else if (advanced == 1) setupTicks++;
                    return;
                }
                if (!OwnsLiveWorld(game) || before != lastTick || advanced is < 0 or > 1 || rows < 0)
                {
                    Incomplete("unattributed-live-step");
                    return;
                }
                if (advanced == 0)
                {
                    heldSteps++;
                    return;
                }
                lastTick = game.Tick;
                liveTicks++;
                actorRows += rows;
            }

            internal void DrillStep(Drill game, int tick, int generation, int rows)
            {
                if (!drillActive || !OnOwnerThread()) return;
                if (phase != TimingPhase.Live || game.Generation != generation || game.Tick - (long)tick != 1 || rows < 0)
                {
                    Incomplete("unattributed-live-step");
                    return;
                }
                liveTicks++;
                actorRows += rows;
            }

            internal void DrillOrder(Drill game, Command command, bool accepted, int tick, int generation, int rows)
            {
                if (!drillActive || !OnOwnerThread()) return;
                if (accepted) acceptedOrders++;
                else rejectedOrders++;
                if (accepted && command == Command.Advance)
                {
                    DrillStep(game, tick, generation, rows);
                    return;
                }
                bool reset = accepted && command is Command.Restart or Command.Replay;
                if (phase != TimingPhase.Live || (reset ? game.Generation - (long)generation != 1 || game.Tick != 0
                                                        : game.Generation != generation || game.Tick != tick))
                    Incomplete("unattributed-live-order");
            }

            private bool OwnsLiveWorld(Duel game) => ReferenceEquals(game, liveGame);

            internal void BeforeAuthority(Duel game)
            {
                if (!OnOwnerThread()) return;
                if (excluded != 0)
                {
                    // A cursor can install a replacement world while replaying a fixture.
                    // Only its currently owned world may do replay work without attribution.
                    if (!ReferenceEquals(game, replayCursor?.Game) || OwnsLiveWorld(game) ||
                        measuredWorlds.ContainsKey(game))
                        Incomplete("unattributed-live-work");
                }
                else if (fixtureDepth != 0)
                    Incomplete("fixture-edit-during-gameplay");
            }

            internal void Order(Duel game, bool accepted)
            {
                if (!OnOwnerThread() || excluded != 0 || fixtureDepth != 0) return;
                if (phase != TimingPhase.Live)
                {
                    if (measuredWorlds.ContainsKey(game)) Incomplete("unattributed-live-order");
                    return;
                }
                if (!OwnsLiveWorld(game))
                {
                    Incomplete("unattributed-live-order");
                    return;
                }
                if (accepted) acceptedOrders++;
                else rejectedOrders++;
            }

            internal TimingResult Read(bool passed)
            {
                ChangePhase(phase);
                string? reason = !passed ? "case-failed" : gap;
                if (reason == null)
                {
                    if (!implicitBoundary && branches.Count == 0) reason = "no-gameplay-boundary";
                    else if (excluded != 0 || fixtureDepth != 0 || spans.Count != branches.Count ||
                             drillActive || (!implicitBoundary && liveGame != null) ||
                             (liveGame != null && liveGame.Tick != lastTick))
                        reason = "unattributed-live-work";
                    else if (liveTicks == 0 || phaseTime[(int)TimingPhase.Live] < 10) reason = "no-measurable-live-ticks";
                }
                return new TimingResult(2, caseId, passed, reason == null, reason, reason == null ? spans.Count : 0, since / 10,
                    phaseTime[(int)TimingPhase.Setup] / 10, phaseTime[(int)TimingPhase.Live] / 10,
                    phaseTime[(int)TimingPhase.Verify] / 10, setupTicks, liveTicks, heldSteps,
                    actorRows, acceptedOrders, rejectedOrders);
            }

            internal void Report(bool passed)
            {
                var result = Read(passed);
                Console.WriteLine("SCENARIO_TIMING " + JsonSerializer.Serialize(result));
                if (!result.Passed || !result.Complete) return;
                foreach (var span in spans)
                    Console.WriteLine("SCENARIO_SPAN " + JsonSerializer.Serialize(span));
            }

            public void Dispose() => timingCase.Value = previous;
        }

        // Actor rows are a workload proxy sampled before each committed step.
        // Rates use live wall time, which also includes orders, decisions and assertions.
        internal sealed record TimingResult(int Schema, string CaseId, bool Passed, bool Complete, string? Reason,
            int SpanCount, long WallUs, long SetupUs, long LiveUs, long VerifyUs, long SetupTicks, long LiveTicks,
            long HeldSteps, long ActorRows, long AcceptedOrders, long RejectedOrders);

        private sealed record TimingSpan(int Schema, string CaseId, string Name, long LiveUs, long LiveTicks,
            long HeldSteps, long ActorRows, long AcceptedOrders, long RejectedOrders);
    }
}
