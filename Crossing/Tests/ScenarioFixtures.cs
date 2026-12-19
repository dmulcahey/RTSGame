#nullable enable
using System;
using System.IO;
using System.Linq;

namespace Crossing
{
    // Explicit edits exist only in the test assembly. Check the preceding
    // simulation segment before a state replacement could conceal drift.
    public sealed partial class MatchRecording
    {
        internal int EditDepth;
        internal Action? OnClose;
        partial void Closing()
        {
            if (OnClose != null) OnClose();
            else Scenario.Closing(game, this);
        }
        internal void BeforeFixture()
        {
            var previous = marks[marks.Count-1];
            if (previous.Tick != game.Tick || previous.Applied != inputs.Count) Mark(false);
        }

        internal void Staged()
        {
            byte[] state = game.SaveState();
            if (inputs.Count > 0)
            {
                var last = inputs[inputs.Count-1];
                if (last.Origin == InputOrigin.Fixture && last.Tick == game.Tick && last.Data!.SequenceEqual(state)) return;
            }
            game.Inherit(true, seed);
            Append(new MatchInput(game.Tick, -1, default, InputOrigin.Fixture, true, state));
        }
    }

    public sealed partial class RecordedMatch
    {
        // For a failed test only. Never certify a divergent mark by seeking
        // past it. Each candidate prefix replays from its original first tick.
        internal RecordedMatch VerifiedPrefix()
        {
            RecordedMatch Through(int index) => new RecordedMatch(Inputs.Take(Marks[index].Applied).ToArray(),
                Marks.Take(index + 1).ToArray(), SnapshotEvery, FingerprintEvery, Seed, StagedAtStart);
            int low = 0, high = Marks.Length;
            var valid = Through(0);
            valid.Verify();
            while (high - low > 1)
            {
                int mid = low + (high - low) / 2;
                var test = Through(mid);
                try { test.Verify(); valid = test; low = mid; }
                catch (InvalidDataException) { high = mid; }
            }
            return valid;
        }
    }
}
