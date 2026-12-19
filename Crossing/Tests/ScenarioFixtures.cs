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
        internal RecordedMatch VerifiedPrefix() => VerifiedPrefix(out _);

        internal RecordedMatch VerifiedPrefix(out (int Tick, int Applied)? failure)
        {
            failure = null;
            RecordedMatch Through(int index) => new RecordedMatch(Inputs.Take(Marks[index].Applied).ToArray(),
                Marks.Take(index + 1).ToArray(), SnapshotEvery, FingerprintEvery, Seed, StagedAtStart, scale:Scale);
            int low = 0, high = Marks.Length;
            var valid = Through(0);
            valid.Verify();
            while (high - low > 1)
            {
                int mid = low + (high - low) / 2;
                var test = Through(mid);
                var cursor = new MatchCursor(test);
                try { cursor.Advance(test.EndTick, test.InputCount); valid = test; low = mid; }
                catch (InvalidDataException)
                {
                    // Use the actual replay position. A divergent order may
                    // precede the next stored checkpoint or fingerprint.
                    failure = (cursor.Tick, cursor.Applied);
                    high = mid;
                }
            }
            return valid;
        }
    }
}
