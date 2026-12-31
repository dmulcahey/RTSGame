#nullable enable
using System;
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
        internal static void StartTimedGameplay(Duel game) => timingCase.Value?.Start(game);
        internal static TimingExclusion TimingReplay() => new(timingCase.Value, replay: true);
        internal static TimingExclusion TimingVerification() => new(timingCase.Value, replay: false);
        internal static void TimingFixture() => timingCase.Value?.Fixture();
        internal static void TimingStep(Duel game, int before, int actorRows) =>
            timingCase.Value?.Step(game, before, actorRows);
        internal static void TimingOrder(Duel game, bool accepted) => timingCase.Value?.Order(game, accepted);

        internal readonly struct TimingExclusion : IDisposable
        {
            private readonly CaseTiming? timing;
            private readonly TimingPhase? phase;

            internal TimingExclusion(CaseTiming? active, bool replay)
            {
                phase = active?.EnterVerification(replay);
                timing = active;
            }

            public void Dispose()
            {
                if (phase is TimingPhase prior) timing!.LeaveVerification(prior);
            }
        }

        internal sealed class CaseTiming : IDisposable
        {
            private readonly CaseTiming? previous = timingCase.Value;
            private readonly Stopwatch clock = Stopwatch.StartNew();
            private readonly int thread = Environment.CurrentManagedThreadId;
            private readonly string caseId;
            private readonly long[] phaseTime = new long[3];
            private long since, setupTicks, liveTicks, heldSteps, actorRows, acceptedOrders, rejectedOrders;
            private TimingPhase phase;
            private int excluded, lastTick;
            private Duel? liveGame;
            private string? gap;

            internal CaseTiming(string caseId)
            {
                this.caseId = caseId;
                timingCase.Value = this;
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
                phaseTime[(int)phase] += now - since;
                since = now;
                phase = next;
            }

            internal void Start(Duel game)
            {
                if (!OnOwnerThread()) return;
                if (phase != TimingPhase.Setup || excluded != 0 || liveGame != null)
                {
                    Incomplete("multiple-or-nested-gameplay-boundaries");
                    return;
                }
                liveGame = game;
                lastTick = game.Tick;
                ChangePhase(TimingPhase.Live);
            }

            internal TimingPhase? EnterVerification(bool replay)
            {
                if (!OnOwnerThread()) return null;
                var prior = phase;
                excluded++;
                // Restoration is setup. A replay during the live transition
                // is verification work, including the elapsed wall time.
                if (phase != TimingPhase.Verify && (!replay || phase == TimingPhase.Live))
                    ChangePhase(TimingPhase.Verify);
                return prior;
            }

            internal void LeaveVerification(TimingPhase prior)
            {
                excluded--;
                if (phase != prior) ChangePhase(prior);
            }

            internal void Fixture()
            {
                if (OnOwnerThread() && excluded == 0 && phase == TimingPhase.Live)
                    Incomplete("fixture-edit-during-gameplay");
            }

            internal void Step(Duel game, int before, int rows)
            {
                if (!OnOwnerThread() || excluded != 0) return;
                long advanced = (long)game.Tick - before;
                if (phase == TimingPhase.Setup)
                {
                    if (advanced == 1) setupTicks++;
                    return;
                }
                if (!OwnsLiveWorld(game) || before != lastTick || advanced is < 0 or > 1)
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

            private bool OwnsLiveWorld(Duel game) => ReferenceEquals(game, liveGame);

            internal void Order(Duel game, bool accepted)
            {
                if (!OnOwnerThread() || excluded != 0 || phase != TimingPhase.Live) return;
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
                    if (liveGame == null) reason = "no-gameplay-boundary";
                    else if (excluded != 0 || liveGame.Tick != lastTick) reason = "unattributed-live-work";
                    else if (liveTicks == 0 || phaseTime[(int)TimingPhase.Live] < 10) reason = "no-measurable-live-ticks";
                }
                return new TimingResult(1, caseId, passed, reason == null, reason, since / 10,
                    phaseTime[(int)TimingPhase.Setup] / 10, phaseTime[(int)TimingPhase.Live] / 10,
                    phaseTime[(int)TimingPhase.Verify] / 10, setupTicks, liveTicks, heldSteps,
                    actorRows, acceptedOrders, rejectedOrders);
            }

            internal void Report(bool passed) => Console.WriteLine("SCENARIO_TIMING " + JsonSerializer.Serialize(Read(passed)));

            public void Dispose() => timingCase.Value = previous;
        }

        // Actor rows are a workload proxy sampled before each committed step.
        // Rates use live wall time, which also includes orders, decisions and assertions.
        internal sealed record TimingResult(int Schema, string CaseId, bool Passed, bool Complete, string? Reason,
            long WallUs, long SetupUs, long LiveUs, long VerifyUs, long SetupTicks, long LiveTicks,
            long HeldSteps, long ActorRows, long AcceptedOrders, long RejectedOrders);
    }
}
