#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Crossing
{
    public sealed partial class RecordedMatch
    {
        // Inclusive endpoints. An operation ordinal disambiguates multiple
        // commands and pauses at one tick. Both boundaries are checked by
        // replay. The resulting clip owns an opening state and all later orders.
        public RecordedMatch Window(int from, int through, int first = -1, int last = -1)
        {
            var cursor = Open(from, first);
            first = cursor.Applied;
            if (last == -1) last = Position(through);
            if (through < from || last < first || last < Position(through, true) || last > Position(through))
                throw new ArgumentOutOfRangeException(nameof(through));
            var state = cursor.Game.SaveState();
            var marks = new List<MatchMark> { new MatchMark(from, 0, MatchRecording.Fingerprint(state), state) };
            // A cut discards earlier operations. Keep only what each seat
            // could see or remember at this exact boundary, never its future.
            var knowledge=from==StartTick && first==0 ? Timeline.Knowledge.Fork() :
                MatchKnowledge.Window(cursor.Game,marks[0]);
            knowledge.Remember(0,cursor.Game);
            var events = new MatchInput[last - first];
            Array.Copy(Inputs, first, events, 0, events.Length);
            foreach (var mark in Marks)
            {
                if (mark.Tick < from || mark.Applied < first || mark.Tick == from && mark.Applied == first) continue;
                if (mark.Tick > through || mark.Applied > last) break;
                marks.Add(new MatchMark(mark.Tick, mark.Applied - first, mark.Hash, mark.State));
            }
            cursor.Advance(through, last);
            var end = marks[marks.Count - 1];
            if (end.Tick != through || end.Applied != events.Length)
                marks.Add(new MatchMark(through, events.Length, MatchRecording.Fingerprint(cursor.Game), null));
            return new RecordedMatch(events, marks.ToArray(), SnapshotEvery, FingerprintEvery, Seed, Staged, scale:Scale,
                knowledge:knowledge);
        }

        // A local practice game has a human on the west bank and a fresh
        // controller on the east. Existing units and accepted orders survive.
        // A solo save already has a controller and retains its decision memory.
        internal Duel Practice(int tick, int applied = -1)
        {
            if (Staged) throw new InvalidDataException("Practice needs a played match.");
            var game = Fork(tick, applied);
            game.TakeCommand();
            return game;
        }
    }

    public sealed partial class Duel
    {
        internal void TakeCommand()
        {
            if (!Participants.Paired || StagedSource || Map != Arena.Ridge || Tick == 0 || !BothReady || Winner >= 0)
                throw new InvalidOperationException("Choose a position during a Ridge match.");
            if (Solo) return;
            Solo = true;
            Participants = RidgeRoster.Pair(sides[0], sides[1], true);
            opponents[0] = opponents[1] = null;
        }

        // Continuing a solo save preserves the complete history. Require the
        // precise position at its end, including pending same-tick operations.
        internal MatchRecording Continue(RecordedMatch source)
        {
            if (recording != null) throw new InvalidOperationException("This match is already being recorded.");
            if (source.Staged != stagedSource || source.EndTick != Tick ||
                SourceSeed is int known && source.Seed != known ||
                !MatchRecording.Fingerprint(this).SequenceEqual(source.Marks[source.Marks.Length - 1].Hash))
                throw new InvalidDataException("This position does not match the end of the recording.");
            return recording = new MatchRecording(this, source);
        }
    }
}
