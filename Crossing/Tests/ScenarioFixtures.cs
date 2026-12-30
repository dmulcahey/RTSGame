#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Crossing
{
    public sealed partial class Duel
    {
        // Fixture edits cannot certify the origin of a bare byte restore.
        internal void MarkStagedFixture(int? seed=null)
        {
            if (!stagedSource.HasValue) return;
            stagedSource=true;
            recordedSeed=seed ?? recordedSeed;
        }

        // Only an outer scenario edit borrows this directory. The writer
        // records identity discontinuities, never actor references or slots.
        internal void FixtureDirectory(Dictionary<int,ulong> before)
        {
            before.Clear();
            foreach(var actor in units) before.Add(actor.Id,actor.Generation);
        }

        internal void FixtureReplacements(Dictionary<int,ulong> before,List<int> replaced)
        {
            foreach(var actor in units)
                if(before.TryGetValue(actor.Id,out ulong prior) && prior!=actor.Generation)
                    replaced.Add(actor.Id);
            before.Clear();
            replaced.Sort();
        }
    }

    // Explicit edits exist only in the test assembly. Check the preceding
    // simulation segment before a state replacement could conceal drift.
    public sealed partial class MatchRecording
    {
        internal int EditDepth;
        partial void CheckFixtureComplete()
        {
            if (EditDepth != 0) throw new InvalidOperationException("Cannot publish an incomplete fixture.");
        }
        private Dictionary<int,ulong>? fixtureActors;
        private List<int>? replacements;
        internal Action? OnClose;
        private ScenarioRecent? recent;

        internal void ObserveRecent(ScenarioRecent observer)
        {
            recent = observer;
            ObserveRecent();
        }

        partial void ObserveRecent()
        {
            if (EditDepth == 0) recent?.Observe(game);
        }

        partial void Closing()
        {
            recent = null;
            if (OnClose != null) OnClose();
            else Scenario.Closing(game, this);
        }
        private void SealPosition()
        {
            var previous = marks[marks.Count-1];
            if (previous.Tick != game.Tick || previous.Applied != inputs.Count) Mark(false);
        }

        // A verified source can have extra fingerprints where a script
        // took control, including between two commands on the same tick.
        // Retain only their positions. Seal the new game's own state.
        internal RecordedMatch ReplayPlayerPrefix(RecordedMatch source,int through,int cut)
        {
            if (game.Tick!=0 || InputCount!=0 || source.StartTick!=0 || source.Staged ||
                through<0 || through>source.EndTick || cut<source.Position(through,true) ||
                cut>source.Position(through) || source.Inputs.Take(cut).Any(i=>i.Origin!=InputOrigin.Player))
                throw new InvalidDataException("Expected a fresh match and a reachable player-only prefix.");
            int next=0,mark=0;
            void AtPosition()
            {
                while(mark<source.Marks.Length)
                {
                    var point=source.Marks[mark];
                    if(point.Tick>game.Tick || point.Applied>next) return;
                    if(point.Tick!=game.Tick || point.Applied!=next)
                        throw new InvalidDataException($"Missed source position {point.Tick}/{point.Applied}.");
                    SealPosition();
                    ++mark;
                }
            }
            Action afterCommand=AtPosition;
            for(;;)
            {
                int tick=game.Tick;
                AtPosition();
                while(next<cut && source.Input(next).Tick==tick)
                    source.Timeline.Dispatch(game,ref next,cut,default,afterCommand);
                if(tick==through) break;
                game.Step();
                if(game.Tick!=tick+1) throw new InvalidDataException($"Clock held at {tick}/{next}.");
            }
            if(next!=cut || InputCount!=cut) throw new InvalidDataException("Changed prefix.");
            return Capture();
        }

        internal void BeforeFixture()
        {
            SealPosition();
            game.FixtureDirectory(fixtureActors??=new Dictionary<int,ulong>());
        }

        internal void Staged()
        {
            game.PrepareKnowledge();
            var changed=replacements??=new List<int>();
            changed.Clear();
            if(fixtureActors?.Count>0) game.FixtureReplacements(fixtureActors,changed);
            using var buffer=new MemoryStream();
            game.WriteState(buffer);
            if(changed.Count==0 && inputs.Count>0)
            {
                var last = inputs[inputs.Count-1];
                if(last.Origin==InputOrigin.Fixture && last.Tick==game.Tick)
                {
                    last.FixtureIds(out int length);
                    if(last.Data.AsSpan(0,length).SequenceEqual(buffer.GetBuffer().AsSpan(0,(int)buffer.Length))) return;
                }
            }
            using var writer=new BinaryWriter(buffer);
            foreach(int id in changed) writer.Write(id);
            writer.Write(changed.Count);
            writer.Write(MatchInput.FixtureTag);
            Duel.CheckStateSize(buffer.Length);
            game.MarkStagedFixture(seed);
            Append(new MatchInput(game.Tick, -1, default, InputOrigin.Fixture, true, buffer.ToArray()));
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
            RecordedMatch Through(int index) => new RecordedMatch(Inputs.Slice(0,Marks[index].Applied),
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
