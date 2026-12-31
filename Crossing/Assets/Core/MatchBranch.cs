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
                    a.StateBytes!=b.StateBytes || !a.Block.AsSpan().SequenceEqual(b.Block))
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
        public RecordedMatch Window(int from, int through, int first = -1, int last = -1) =>
            Window(from,through,openingTerrain:null,first:first,last:last);

        internal RecordedMatch Window(int from,int through,RidgeMap? openingTerrain,int first=-1,int last=-1)
        {
            var window = new WindowReader(this,from,first,openingTerrain);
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
            private readonly RidgeMap? openingTerrain;
            internal Duel Game => cursor.VerifiedGame;
            internal int EndTick => source.EndTick;

            internal WindowReader(RecordedMatch source, int from, int applied, RidgeMap? openingTerrain=null)
            {
                this.source=source;
                this.openingTerrain=openingTerrain?.DepositGround();
                cursor=source.Timeline.Open(source.Timeline.At(from,applied),this.openingTerrain);
                first=cursor.Applied;
                opening=MatchRecording.Checkpoint(Game,0);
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
                var events=new MatchInputJournal();
                // A partial clip must not disclose proposals beyond its cut.
                for(int i=first;i<last;i++)
                {
                    var row=source.Inputs[i];
                    if(row.Origin==InputOrigin.Controller && row.Data!=null &&
                       new MarchPlan(row.Data).Attempts>last-i)
                        row=new MatchInput(row.Tick,row.Seat,row.Order,row.Origin,row.Accepted);
                    events.Add(row);
                }
                foreach(var mark in source.Marks)
                {
                    if(mark.Tick<opening.Tick || mark.Applied<first || mark.Tick==opening.Tick && mark.Applied==first) continue;
                    if(mark.Tick>through || mark.Applied>last) break;
                    marks.Add(mark.Rebase(first));
                }
                var end=marks[marks.Count-1];
                if(end.Tick!=through || end.Applied!=events.Count)
                    marks.Add(new MatchMark(through,events.Count,MatchRecording.Fingerprint(Game),null));
                return new RecordedMatch(events.Prefix,marks.ToArray(),source.SnapshotEvery,source.FingerprintEvery,
                    source.Seed,source.Staged,scale:source.Scale,knowledge:knowledge,openingTerrain:openingTerrain);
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
            if (!Participants.Paired || StagedSource || Map != Arena.Ridge || Tick == 0 || !AllActiveSeatsReady || Winner >= 0)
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
