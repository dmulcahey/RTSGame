#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Crossing
{
    public sealed partial class Duel
    {
        // Registered simulator inputs only. The test assembly owns the recipe.
        // Physical scale, rules, survey, mutable world and each seat's knowledge
        // pass through the real readers. No file or simulation header is imported.
        internal sealed record OccupiedRows(int Format,int State,int Rules,int Map,string Recipe,
            int Seed,int Tick,bool Staged,int SnapshotEvery,int FingerprintEvery,
            int WorldBytes,byte[] World,int ObservationBytes,byte[] Observations);

        private static Duel SituationWorld(MatchStream io,Duel? game)
        {
            var scale=RidgeScale.Default;
            io.Scale=scale;
            io.Physical(scale);
            int speed=TransitProfile(io,scale,game?.GuardSpeedMmPerSecond??0);
            return TransferWorld(io,game,scale,Arena.Ridge,speed,null);
        }

        private static MatchMark SituationOpening(int tick,byte[] world) =>
            new MatchMark(tick,0,System.Security.Cryptography.SHA256.HashData(world),null);

        internal OccupiedRows OccupiedInput(string id,int snapshotEvery,int fingerprintEvery)
        {
            RequireAuthority();
            using var world=new MemoryStream();
            using(var writer=new BinaryWriter(world,System.Text.Encoding.UTF8,true))
                SituationWorld(new MatchStream(writer),this);
            byte[] state=world.ToArray();
            using var known=new MemoryStream();
            using(var writer=new BinaryWriter(known,System.Text.Encoding.UTF8,true))
                WindowFacts(new MatchStream(writer),SituationOpening(Tick,state));
            return new OccupiedRows(1,StateFormat,RidgeConfig.Version,RidgeMap.Version,id,
                SourceSeed ?? throw new InvalidDataException("Missing situation seed."),Tick,StagedSource,
                snapshotEvery,fingerprintEvery,state.Length,Pack(state),checked((int)known.Length),Pack(known.ToArray()));

            static byte[] Pack(byte[] values)
            {
                using var compressed=new MemoryStream();
                using(var encoder=new System.IO.Compression.DeflateStream(compressed,
                    System.IO.Compression.CompressionLevel.Optimal,leaveOpen:true))
                    encoder.Write(values,0,values.Length);
                return compressed.ToArray();
            }
        }

        internal static Duel OccupiedStart(OccupiedRows rows,string id,int seed,int tick,bool staged)
        {
            MatchStream.Check(rows.Format==1 && rows.State==StateFormat &&
                rows.Rules==RidgeConfig.Version && rows.Map==RidgeMap.Version &&
                rows.Recipe==id && rows.Seed==seed && rows.Staged==staged && rows.Tick==tick &&
                rows.SnapshotEvery>0 && rows.FingerprintEvery>0 &&
                rows.WorldBytes is >0 and <=BlockLimit && rows.ObservationBytes is >0 and <=BlockLimit &&
                rows.World is {Length:>0} && rows.Observations is {Length:>0},
                "Wrong occupied situation version, origin or cursor.");
            var state=RecordedMatch.ExpandCheckpoint(rows.World,rows.WorldBytes);
            using var world=new BinaryReader(new MemoryStream(state,false));
            var game=SituationWorld(new MatchStream(world),null);
            MatchStream.Check(world.BaseStream.Position==world.BaseStream.Length &&
                game.Tick==tick && (game.SourceSeed==null || game.SourceSeed==seed),"Incorrect occupied situation world.");
            var disclosures=RecordedMatch.ExpandCheckpoint(rows.Observations,rows.ObservationBytes);
            using var known=new BinaryReader(new MemoryStream(disclosures,false));
            game.WindowFacts(new MatchStream(known),SituationOpening(tick,state));
            MatchStream.Check(known.BaseStream.Position==known.BaseStream.Length,
                "Extra occupied situation observations.");
            game.stagedSource=staged;
            game.recordedSeed=seed;
            return game;
        }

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
        // Exact opening-to-marker prefix, not a later practice clip. The
        // cursor must have verified this very journal from its original
        // opening. Preserve its original initial authority and marks.
        internal RecordedMatch PreparedPrefix(MatchCursor cursor)
        {
            var point=cursor.Position;
            Timeline.Check(point);
            if (cursor.LoadedMark!=0)
                throw new InvalidDataException("Preparation prefix requires forward verification from the original opening.");
            var marks=Marks.TakeWhile(mark => mark.Tick<=point.Tick && mark.Applied<=point.Applied).ToList();
            if (marks.Count==0 || cursor.VerifiedMarks!=marks.Count)
                throw new InvalidDataException("Unverified preparation prefix marks.");
            var digest=MatchRecording.Fingerprint(cursor.VerifiedGame);
            var last=marks[marks.Count-1];
            if (last.Tick!=point.Tick || last.Applied!=point.Applied)
                marks.Add(new MatchMark(point.Tick,point.Applied,digest,null));
            else if (!last.Hash.SequenceEqual(digest))
                throw new InvalidDataException("Changed preparation prefix endpoint.");
            return new RecordedMatch(Inputs.Slice(0,point.Applied),marks.ToArray(),SnapshotEvery,
                FingerprintEvery,Seed,StagedAtStart,scale:Scale,knowledge:Timeline.Knowledge.Fork());
        }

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
