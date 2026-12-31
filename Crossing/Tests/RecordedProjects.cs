#nullable enable
using System.Linq;

namespace Crossing
{
    public static partial class DuelChecks
    {
        private const int ProjectSeed = 68231;

        private static MatchRecording RecordProject(Duel d, int interval = Duel.Rate, RidgeMap? openingTerrain = null) =>
            Scenario.Record(d, snapshotEvery: interval, fingerprintEvery: 7, seed: ProjectSeed,
                openingTerrain: openingTerrain);

        // A fixture replaces the entire state. Compare the live result just
        // before that edit so it cannot hide a divergence between fingerprints.
        private static (int Tick, int Applied, byte[] State) BeforeFixture(Duel d, MatchRecording recording) =>
            (d.Tick, recording.InputCount, d.SaveState());

        // The fixture edits are private simulation inputs. Exercise the file
        // round trip and both playback paths, including every intervening mark.
        private static RecordedMatch ReplayProject(Duel live, MatchRecording recording,
            int tick, int applied, (int Tick, int Applied, byte[] State) before, string scenario,
            RidgeMap? openingTerrain = null)
        {
            var (match, cold) = Scenario.ReplayExport(live, recording, openingTerrain);
            Require(match.Staged && match.Seed == ProjectSeed && match.EndTick == live.Tick,
                $"{scenario} lost fixture, seed or final tick");
            // The intermediate restore owns independent state on the same
            // verified ground as the complete replay of the decoded journal.
            var ground = cold.VerifiedGame.CheckpointTerrain.DepositGround();
            var cursor = match.Timeline.Open(match.Timeline.At(tick, applied), ground);
            Require(ReferenceEquals(cursor.VerifiedGame.CheckpointSurvey, ground.Survey) &&
                !ReferenceEquals(cursor.VerifiedGame, cold.VerifiedGame),
                $"{scenario} did not reuse verified ground in an independent replay world");
            Require(cursor.RestoredTick > match.StartTick && cursor.RestoredTick <= tick,
                $"{scenario} did not restore an intermediate checkpoint at tick {tick}");
            // Seek(end) could skip the critical event by picking a later snapshot.
            cursor.Advance(before.Tick, before.Applied);
            Require(cursor.Game.SaveState().SequenceEqual(before.State),
                $"{scenario} diverged before fixture at tick {before.Tick}, input {before.Applied}");
            cursor.Advance(match.EndTick, match.InputCount);
            Require(cursor.Game.SaveState().SequenceEqual(live.SaveState()),
                $"{scenario} diverged after restoring tick {cursor.RestoredTick}");
            return match;
        }
    }
}
