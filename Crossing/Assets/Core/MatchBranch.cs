#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Crossing
{
#if CROSSING_DIAGNOSTICS || CROSSING_CHECKS
    internal sealed partial class MatchKnowledge
    {
        internal bool SameWindow(MatchKnowledge prior) => window.AsSpan().SequenceEqual(prior.window);
    }
#endif

    public sealed partial class RecordedMatch
    {
#if CROSSING_DIAGNOSTICS || CROSSING_CHECKS
        // Both archives have passed Verify. Continue retains the whole journal,
        // including the last mark and any commands at the restore tick. Compare
        // it in place rather than replaying or recompressing another window.
        public MatchInput[] VerifiedPlayerSuffix(RecordedMatch prior,int seat,IReadOnlyList<Directive> expected)
        {
            if (prior.InputCount>InputCount || prior.Marks.Length>Marks.Length ||
                Seed!=prior.Seed || SnapshotEvery!=prior.SnapshotEvery || FingerprintEvery!=prior.FingerprintEvery ||
                StateVersion!=prior.StateVersion || StagedAtStart!=prior.StagedAtStart ||
                !Timeline.Knowledge.SameWindow(prior.Timeline.Knowledge))
                throw new InvalidDataException("Host save lost the restored recording.");
            for (int i=0;i<prior.Marks.Length;i++)
            {
                var a=prior.Marks[i];
                var b=Marks[i];
                if (a.Tick!=b.Tick || a.Applied!=b.Applied || !a.Hash.AsSpan().SequenceEqual(b.Hash) ||
                    !a.State.AsSpan().SequenceEqual(b.State))
                    throw new InvalidDataException($"Changed restored mark {i}.");
            }
            for (int i=0;i<prior.InputCount;i++)
            {
                var a=prior.Inputs[i];
                var b=Inputs[i];
                if (a.Tick!=b.Tick || a.Seat!=b.Seat || a.Origin!=b.Origin || a.Accepted!=b.Accepted ||
                    !a.Order.Equals(b.Order) || !a.Data.AsSpan().SequenceEqual(b.Data))
                    throw new InvalidDataException($"Changed restored input {i}.");
            }
            var result=new MatchInput[expected.Count];
            int n=0;
            for (int i=prior.InputCount;i<InputCount;i++)
            {
                var input=Inputs[i];
                if (input.Origin!=InputOrigin.Player || input.Seat!=seat) continue;
                if (n>=expected.Count || !input.Accepted || !input.Order.Equals(expected[n]))
                    throw new InvalidDataException($"Unexpected post-restore input {i}.");
                result[n++]=input;
            }
            if (n!=expected.Count) throw new InvalidDataException($"Missing post-restore input {n+1}.");
            return result;
        }
#endif

        // Inclusive endpoints. An operation ordinal disambiguates multiple
        // commands and pauses at one tick. Both boundaries are checked by
        // replay. The resulting clip owns an opening state and all later orders.
        public RecordedMatch Window(int from, int through, int first = -1, int last = -1)
        {
            var window = new WindowReader(this, from, first);
            window.Advance(through, last);
            return window.Capture();
        }

        // A scenario may inspect several stops before choosing to branch.
        // Keep the verified cursor and the opening knowledge cut. Capturing
        // this prefix must never seek back or run the commands a second time.
        internal sealed class WindowReader
        {
            private readonly RecordedMatch source;
            private readonly MatchCursor cursor;
            private readonly MatchMark opening;
            private readonly MatchKnowledge knowledge;
            private readonly int first;
            internal Duel Game => cursor.VerifiedGame;
            internal int EndTick => source.EndTick;

            internal WindowReader(RecordedMatch source, int from, int applied)
            {
                this.source=source;
                cursor=source.Open(from,applied);
                first=cursor.Applied;
                var state=Game.SaveState();
                opening=new MatchMark(from,0,MatchRecording.Fingerprint(state),state);
                // Keep only what each seat could know at this exact boundary.
                knowledge=from==source.StartTick && first==0 ? source.Timeline.Knowledge.Fork() :
                    MatchKnowledge.Window(Game,opening);
                knowledge.Remember(0,Game);
            }

            internal void Advance(int through, int last=-1)
            {
                var target=source.Timeline.At(through,last);
                if(through<cursor.Tick || target.Applied<cursor.Applied)
                    throw new ArgumentOutOfRangeException(nameof(through));
                cursor.Advance(through,target.Applied);
            }

            internal RecordedMatch Capture()
            {
                int through=Game.Tick,last=cursor.Applied;
                var marks=new List<MatchMark> { opening };
                var events=new MatchInput[last-first];
                Array.Copy(source.Inputs,first,events,0,events.Length);
                // A partial clip must not disclose proposals beyond its cut.
                for(int i=0;i<events.Length;i++)
                {
                    ref var row=ref events[i];
                    if(row.Origin==InputOrigin.Controller && row.Data!=null &&
                       new MarchPlan(row.Data).Attempts>events.Length-i)
                        row=new MatchInput(row.Tick,row.Seat,row.Order,row.Origin,row.Accepted);
                }
                foreach(var mark in source.Marks)
                {
                    if(mark.Tick<opening.Tick || mark.Applied<first || mark.Tick==opening.Tick && mark.Applied==first) continue;
                    if(mark.Tick>through || mark.Applied>last) break;
                    marks.Add(new MatchMark(mark.Tick,mark.Applied-first,mark.Hash,mark.State));
                }
                var end=marks[marks.Count-1];
                if(end.Tick!=through || end.Applied!=events.Length)
                    marks.Add(new MatchMark(through,events.Length,MatchRecording.Fingerprint(Game),null));
                return new RecordedMatch(events,marks.ToArray(),source.SnapshotEvery,source.FingerprintEvery,
                    source.Seed,source.Staged,scale:source.Scale,knowledge:knowledge);
            }
        }

        // A local practice game has a human on the west bank and a fresh
        // controller on the east. Existing units and accepted orders survive.
        // A solo save already has a controller and retains its decision memory.
        internal Duel Practice(int tick, int applied = -1, MatchCursor? verified = null)
        {
            if (Staged) throw new InvalidDataException("Practice needs a played match.");
            var cursor = verified ?? new MatchCursor(this);
            // A cursor from any other history must reject this position.
            cursor.Seek(Timeline.At(tick, applied));
            var game = cursor.VerifiedGame;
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
