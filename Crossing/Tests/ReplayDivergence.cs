#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;

namespace Crossing
{
    // Checks assembly only. Configure a fresh instance of the candidate on each
    // replay (e.g. the worker count and scheduling seed). Never trust a failed
    // checkpoint, or infer equality of a prefix from its final state alone.
    internal static class ReplayDivergence
    {
        internal sealed record Field(int? Actor, string Name, object Expected, object Actual);
        internal sealed record Difference(int Tick, int Applied, RidgePhase Phase, Field Field,
            int? RelatedInput, RecordedMatch Window);

        private static void Replay(RecordedMatch source, MatchCursor cursor, Action<Duel> configure, int tick, int applied)
        {
            configure(cursor.Game);
            // A fixture replaces the Duel and its observers.
            if (source.Staged)
                for (int i = 0; i < applied; i++)
                    if (source.Input(i).Origin == InputOrigin.Fixture)
                    {
                        cursor.Advance(source.Input(i).Tick, i + 1);
                        configure(cursor.Game);
                    }
            cursor.Advance(tick, applied);
        }

        // Held steps and edits are operations even when the clock does not move.
        internal static (int End, int Count, bool Input) Next(RecordedMatch source, MatchCursor cursor)
        {
            int tick = cursor.Tick, applied = cursor.Applied;
            bool input = applied < source.InputCount && source.Input(applied).Tick == tick;
            return input ? (tick, applied + 1, true) : (tick + 1, applied, false);
        }

        internal static bool Addresses(MatchInput item, int? actor) =>
            item.Accepted && item.Order.Unit == actor &&
            (PlanRow.Allowed(item.Order.Action) || item.Order.Action is Maneuver.TuneActor or Maneuver.FoundHome);

        internal static Difference? First(RecordedMatch source, Action<Duel> configure, RidgeMap? terrain = null)
        {
            // This diagnostic compares every operation. A normal replay can
            // pass all recorded marks after a later order repairs a transient.
            var expected = Open(source, source.StartTick, 0, terrain);
            var actual = Open(source, source.StartTick, 0, terrain);
            configure(actual.Game);
            while (expected.Tick < source.EndTick || expected.Applied < source.InputCount)
            {
                int tick = expected.Tick, applied = expected.Applied;
                var (end, count, input) = Next(source, expected);
                expected.Advance(end, count);
                try { actual.Advance(end, count); }
                catch (InvalidDataException) when (actual.Tick == end && actual.Applied == count)
                {
                    // Only a mismatched state at a mark can be localized below.
                    if (expected.Game.SaveState().AsSpan().SequenceEqual(actual.Game.SaveState())) throw;
                }
                if (input && source.Input(applied).Origin == InputOrigin.Fixture) configure(actual.Game);
                var observed = actual.Game.SaveState();
                if (expected.Game.SaveState().AsSpan().SequenceEqual(observed)) continue;

                // Reject a broken control before attribution.
                Scenario.VerifyHistory(source, null, terrain);
                var (phase, field) = Locate(source, configure, tick, applied, end, count, terrain);
                // For a simulation step the most recent accepted actor order is
                // context only. A matching actor ID does not establish causality.
                int? related = input ? applied : null;
                for (int i = applied - 1; related == null && i >= 0; i--)
                {
                    var item = source.Input(i);
                    if (item.Origin == InputOrigin.Fixture) break;
                    if (Addresses(item, field.Actor)) related = i;
                }
                return new Difference(end, count, phase, field, related,
                    Reduce(source, configure, related ?? applied, end, count, observed, terrain));
            }
            return null;
        }

        // Restore each cursor separately. The checkpoint reader validates
        // the shared ground against this recording before restoring its world.
        private static MatchCursor Open(RecordedMatch source, int tick, int applied, RidgeMap? terrain) =>
            source.Timeline.Open(source.Timeline.At(tick, applied), terrain);

        // Bisect the removable input prefix. Keep a cut only when replaying the
        // window reproduces the same bad bytes. Never drop the related command.
        private static RecordedMatch Reduce(RecordedMatch source, Action<Duel> configure, int limit,
            int tick, int count, byte[] failed, RidgeMap? terrain)
        {
            int lo = 0, hi = limit + 1;
            var clip = source.Window(source.StartTick, tick, terrain, 0, count);
            while (hi - lo > 1)
            {
                int mid = lo + (hi - lo) / 2;
                int from = mid < count ? source.Input(mid).Tick : tick - 1;
                var test = source.Window(from, tick, terrain, mid, count);
                var cursor = Open(test, from, 0, terrain);
                try { Replay(test, cursor, configure, tick, test.InputCount); }
                catch (InvalidDataException) when (cursor.Tick == tick && cursor.Applied == test.InputCount)
                {
                    if (cursor.Game.SaveState().AsSpan().SequenceEqual(failed))
                    { clip = test; lo = mid; continue; }
                }
                hi = mid;
            }
            return clip;
        }

        // A boundary observes the phase that just finished. Retain only hashes
        // for one operation, then revisit the mismatching boundary for its fields.
        private static (RidgePhase, Field) Locate(RecordedMatch source, Action<Duel> configure,
            int tick, int applied, int end, int count, RidgeMap? terrain)
        {
            var reference = Open(source, tick, applied, terrain);
            var trial = Open(source, source.StartTick, 0, terrain);
            Replay(source, trial, configure, tick, applied);
            var phases = new Queue<(RidgePhase Next, byte[] Hash)>();
            reference.Game.PhaseChanged += next =>
                phases.Enqueue((next, MatchRecording.Fingerprint(reference.Game.PhaseBytes())));
            reference.Advance(end, count);
            RidgePhase phase = RidgePhase.Idle;
            Field? field = null;
            trial.Game.PhaseChanged += next =>
            {
                if (field != null) return;
                if (!phases.TryDequeue(out var point) || point.Next != next)
                {
                    field = new Field(null, "Phase", point.Next, next);
                    return;
                }
                if (point.Hash.AsSpan().SequenceEqual(MatchRecording.Fingerprint(trial.Game.PhaseBytes())))
                { phase = next; return; }
                var prior = Open(source, tick, applied, terrain);
                prior.Game.PhaseChanged += boundary =>
                {
                    if (boundary == next) field = prior.Game.FirstDifference(trial.Game);
                };
                prior.Advance(end, count);
            };
            try { trial.Advance(end, count); }
            catch (InvalidDataException) when (trial.Tick == end && trial.Applied == count) { }
            return (phase, field ?? reference.Game.FirstDifference(trial.Game));
        }
    }

    public sealed partial class Duel
    {
        // Inspect an exact diagnostic boundary. These are deliberately not
        // restorable checkpoints or recording marks.
        internal byte[] PhaseBytes()
        {
            if (Phase==RidgePhase.Interrupted) throw new InvalidOperationException("Interrupted diagnostic phase.");
            using var rows=new RecordedMatch.ArchiveBuffer(checkpoint:true);
            WriteStateRows(rows);
            return rows.Own();
        }

        // Compare roster membership by stable ID, then scalar actor fields. For
        // other state report the actual checkpoint offset, never guess a name.
        internal ReplayDivergence.Field FirstDifference(Duel other)
        {
            var fields = typeof(Unit).GetFields(BindingFlags.NonPublic | BindingFlags.Instance)
                .Where(f => f.FieldType.IsPrimitive || f.FieldType.IsEnum).ToArray();
            var cold=typeof(Unit.ReportValues).GetFields(BindingFlags.NonPublic|BindingFlags.Instance)
                .Where(f=>f.FieldType.IsPrimitive || f.FieldType.IsEnum).ToArray();
            foreach (var actor in units)
            {
                var peer = other.Find(actor.Id);
                if (peer == null) return new(actor.Id, "Present", true, false);
                foreach (var f in fields)
                {
                    var a = f.GetValue(actor)!;
                    var b = f.GetValue(peer)!;
                    if (!a.Equals(b)) return new(actor.Id, f.Name, a, b);
                }
                object leftRow=actor.ArchiveReport(),rightRow=peer.ArchiveReport();
                foreach(var f in cold)
                {
                    var a=f.GetValue(leftRow)!;
                    var b=f.GetValue(rightRow)!;
                    if(!a.Equals(b)) return new(actor.Id,f.Name,a,b);
                }
            }
            foreach (var actor in other.units)
                if (Find(actor.Id) == null) return new(actor.Id, "Present", false, true);
            byte[] left = PhaseBytes(), right = other.PhaseBytes();
            for (int i = 0; i < Math.Min(left.Length, right.Length); i++)
                if (left[i] != right[i]) return new(null, $"Checkpoint[{i}]", left[i], right[i]);
            if (left.Length != right.Length) return new(null, "Length", left.Length, right.Length);
            throw new InvalidDataException("No reproducible field difference.");
        }

        // Test only. Corrupt the completed phase before the observer sees its result.
        internal void InjectRallyOffset(int actor, int tick, RidgePhase boundary)
        {
            PhaseChanged += phase =>
            {
                if (phase == boundary && Tick == tick && Find(actor) is { HasRally: true } unit)
                    ++unit.RallyX;
            };
        }
    }

    public static partial class DuelChecks
    {
        internal static void DivergenceChecks()
        {
            var game = IntentRiver();
            using var recording = Scenario.Record(game, 8, 4, seed:68231);
            CapacityStart(game);
            Advance(game, 4);
            int actor = Own(game, 0, Hull.Base).Id;
            int x = RidgeLayout.OriginX + 18000, y = game.View(0).Layout.MainY;
            int at = recording.InputCount;
            Order(game, 0, Maneuver.Rally, actor, x, y);
            Order(game, 1, Maneuver.Stop, Own(game, 1, Hull.Base).Id);
            Advance(game, 8);
            var match = RecordedMatch.Read(recording.Capture().Encode());
            Require(ReplayDivergence.First(match, _ => { }) == null, "Identical replay flagged");
            var command = ReplayDivergence.First(match, d => d.InjectRallyOffset(actor, 5, RidgePhase.Idle));
            Require(command != null && command.Phase == RidgePhase.Command && command.Tick == 5 &&
                command.Applied == at + 1 && command.RelatedInput == at && command.Window.InputCount == 1 &&
                command.Field == new ReplayDivergence.Field(actor, "RallyX", x, x + 1),
                $"Missed the first of two same-tick inputs {command}");
            Scenario.ObserveOutcome("divergence-command",new { Tick=command!.Tick,
                Phase=command.Phase.ToString(), Applied=command.Applied-at,
                Inputs=command.Window.InputCount, Related=command.RelatedInput==at });
            void Fault(Duel d) => d.InjectRallyOffset(actor, 7, RidgePhase.Combat);
            var diff = ReplayDivergence.First(match, Fault);
            Require(diff != null && diff.Tick == 7 && diff.Phase == RidgePhase.Travel &&
                diff.Field == new ReplayDivergence.Field(actor, "RallyX", x, x + 1) &&
                diff.RelatedInput == at && diff.Applied == at + 2 && diff.Window.InputCount == 2 &&
                diff.Window.Input(0).Order.Action == Maneuver.Rally, $"First divergence lost {diff}");
            var reduced = RecordedMatch.Read(diff!.Window.Encode());
            reduced.Verify();
            var again = ReplayDivergence.First(reduced, Fault);
            Require(again?.Field == diff.Field && again.Tick == diff.Tick && again.Phase == diff.Phase &&
                again.RelatedInput == 0, "Reduced input window lost the fault");
            match.Verify();
            ReplayCauseChecks(match, actor, at);
            Scenario.ObserveOutcome("divergence-travel-and-reduced-replay",
                new { diff.Tick, Phase=diff.Phase.ToString(), Applied=diff.Applied-at,
                    Inputs=reduced.InputCount, ReducedRelated=again!.RelatedInput, SameField=again.Field==diff.Field });
            Console.WriteLine($"PASS identical replay, first command at tick 5 and tick {diff.Tick} {diff.Phase} actor {actor} " +
                $"RallyX {x}->{x+1} input {at}, {match.InputCount}->{reduced.InputCount} inputs");
        }
    }
}
