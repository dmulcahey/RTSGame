#nullable enable
using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Security.Cryptography;

namespace Crossing
{
    public static partial class DuelChecks
    {
        internal static void RecordingChainChecks()
        {
            var clock=System.Diagnostics.Stopwatch.StartNew();
            void Progress(string stage) => Console.WriteLine($"CHAIN {stage}: {clock.ElapsedMilliseconds} ms");

            Progress("prepare live survey");
            var game=StorageGame();
            var opening=game.CaptureCheckpoint();
            var terrain=game.CheckpointTerrain.DepositGround();
            using var file=new MemoryStream();
            using var writer=new MatchChainWriter(file);
            using var recorder=game.Record(3,2);
            recorder.ContinueIn(writer,targetBytes:1_024,targetEntries:2);
            Require(game.Apply(0,Ready),"First same-tick ready operation failed");
            var first=game.SaveState();
            Require(game.Apply(1,Ready),"Second same-tick ready operation failed");
            var second=game.SaveState();
            for(int i=0;i<9;i++) game.Step();
            Require(!game.Apply(0,new Directive(Maneuver.March,0,1000,1000)),
                "Invalid command entered the game");
            var final=game.SaveState();
            long applied=recorder.AbsoluteInputCount;
            recorder.FinishChain(completed:true);
            Require(recorder.Error==null && recorder.AbsoluteInputCount==applied,
                "Rollover stopped recording or changed the absolute operation count");
            var bytes=file.ToArray();
            Progress($"sealed live byte-rollover history, tick {game.Tick}, {applied} operations, {bytes.Length} bytes");

            MatchChain.Result Open(byte[] data,int? tick=null,long at=-1,bool recover=false)
            {
                using var input=new MemoryStream(data,false);
                return MatchChain.Open(input,game.Scale,tick,at,recover,openingTerrain:terrain);
            }

            Progress("cold full-chain reader");
            using var playback=new MatchChainPlayback(new MemoryStream(bytes,false),game.Scale,atEnd:true);
            int segmentCount=playback.SegmentCount;
            Require(playback.Complete && segmentCount>3 && playback.EndApplied==applied &&
                playback.EndTick==game.Tick && playback.Game.SaveState().SequenceEqual(final),
                "Chained replay lost the final state or cursor");
            Progress($"cold verified {segmentCount} segments, testing indexed seeks and advance");
            playback.Seek(0,0);
            var firstSegment=playback.CurrentSegment;
            playback.Advance(0,1);
            Require(playback.Applied==1 && playback.Game.SaveState().SequenceEqual(first),
                "Continuous playback missed first same-tick operation");
            playback.Advance(0,2);
            Require(playback.Applied==2 && playback.Game.SaveState().SequenceEqual(second) &&
                playback.Position(0)==2,"Continuous playback omitted a same-tick seam operation");
            var fork=playback.CurrentSegment.Timeline.Open(playback.SegmentCursor.Position,terrain).VerifiedGame;
            fork.Step();
            Require(playback.Game.SaveState().SequenceEqual(second),"A fork modified another chain reader");
            playback.Advance(game.Tick);
            Require(playback.Applied==applied && playback.Game.SaveState().SequenceEqual(final),
                "Continuous replay changed across a segment boundary");
            playback.Seek(0,1);
            Require(playback.Applied==1 && playback.Game.SaveState().SequenceEqual(first),
                "Indexed replay could not seek back across a segment boundary");

            Progress("torn frame, terminal, changed input, and wrong revision controls");
            int firstLength=checked((int)BinaryPrimitives.ReadInt64LittleEndian(bytes.AsSpan(MatchChain.Header)));
            int secondFrame=MatchChain.Header+MatchChain.FrameHeader+firstLength+RecordedMatch.HashLength;
            int secondLength=checked((int)BinaryPrimitives.ReadInt64LittleEndian(bytes.AsSpan(secondFrame)));
            var twoFrames=bytes[..(secondFrame+MatchChain.FrameHeader+RecordedMatch.HashLength+secondLength)];
            var earlier=Open(twoFrames,0,1,recover:true);
            var later=Open(twoFrames,0,recover:true);
            Require(earlier.Applied==1 && earlier.Cursor.VerifiedGame.SaveState().SequenceEqual(first) &&
                later.Applied==2 && later.Cursor.VerifiedGame.SaveState().SequenceEqual(second),
                "The standalone chain reader selected a different same-tick operation");
            var missingFrame=new byte[checked(bytes.Length-(twoFrames.Length-secondFrame))];
            bytes.AsSpan(0,secondFrame).CopyTo(missingFrame);
            bytes.AsSpan(twoFrames.Length).CopyTo(missingFrame.AsSpan(secondFrame));
            RefuseChain(missingFrame,"Discontinuous match segment.");
            var partial=bytes[..(secondFrame+MatchChain.FrameHeader+RecordedMatch.HashLength+4)];
            var recovered=Open(partial,recover:true);
            Require(!recovered.Complete && recovered.Segments==1 && recovered.EndTick==0 &&
                recovered.EndApplied==1 && recovered.Cursor.VerifiedGame.SaveState().SequenceEqual(first),
                "Interrupted write did not recover the exact preceding cut");
            RejectRecording(()=>Open(partial),"incomplete ordinary replay");
            using var shortFile=new MemoryStream();
            using(var shortWriter=new MatchChainWriter(shortFile))
            {
                shortWriter.Append(firstSegment);
                shortWriter.Complete();
            }
            var shortBytes=shortFile.ToArray();
            RejectRecording(()=>Open(shortBytes[..^1]),"unsealed completion");
            Require(!Open(shortBytes[..^1],recover:true).Complete,"Short completion looked complete");
            var wrongRevision=(byte[])shortBytes.Clone();
            int simulation=MatchChain.Header+MatchChain.FrameHeader+RecordedMatch.HashLength+2*sizeof(int);
            BinaryPrimitives.WriteInt32LittleEndian(wrongRevision.AsSpan(simulation),Duel.SimulationVersion+1);
            using(var wrongInput=new MemoryStream(wrongRevision,false))
            {
                try
                {
                    MatchChain.Open(wrongInput,game.Scale);
                    throw new InvalidOperationException("A cold reader accepted the wrong simulation revision.");
                }
                catch(InvalidDataException error) when(error.Message=="Incompatible match recording.") { }
            }
            ChainContinuationCopy(bytes,playback);
            var corrupt=(byte[])bytes.Clone();
            corrupt[secondFrame+MatchChain.FrameHeader+RecordedMatch.HashLength+4]^=1;
            RejectRecording(()=>Open(corrupt,recover:true),"damaged full segment in recovery");
            var malformed=(byte[])bytes.Clone();
            malformed[secondFrame+sizeof(long)]^=1;
            SHA256.HashData(malformed.AsSpan(secondFrame,MatchChain.FrameHeader),
                malformed.AsSpan(secondFrame+MatchChain.FrameHeader,RecordedMatch.HashLength));
            RejectRecording(()=>Open(malformed),"wrong segment opening cursor");
            var oversized=(byte[])bytes.Clone();
            BinaryPrimitives.WriteInt64LittleEndian(oversized.AsSpan(secondFrame),(long)RecordedMatch.FileLimit+1);
            SHA256.HashData(oversized.AsSpan(secondFrame,MatchChain.FrameHeader),
                oversized.AsSpan(secondFrame+MatchChain.FrameHeader,RecordedMatch.HashLength));
            RejectRecording(()=>Open(oversized,recover:true),"segment with oversized declared payload");

            Progress("independent same-survey changed-state splice");
            var other=opening.Restore();
            using var wrong=other.Record(3,2);
            Require(other.Apply(1,Ready),"Unable to prepare a valid but inconsistent opening");
            var alternative=wrong.Freeze().Export(terrain);
            alternative.Timeline.Open(alternative.Timeline.End,terrain);
            using(var splice=new MemoryStream())
            using(var forged=new MatchChainWriter(splice))
            {
                forged.Append(firstSegment);
                forged.Append(alternative);
                forged.Complete();
                RejectRecording(()=>Open(splice.ToArray()),"independently valid segments with different seam state");
            }

            Progress("well-formed frame from a different rule set");
            var preceding=earlier.Cursor.VerifiedGame;
            Require(preceding.Config.TrySet(RidgeConfig.FogIndex,preceding.Config.Fog ? 0 : 1,out var foreignRules) &&
                !foreignRules.Equals(preceding.Config),"The alternate world must change a real rule");
            var foreign=new Duel(Arena.Ridge,preceding.West,RidgeSeats.OtherFaction(preceding.West),
                foreignRules,preceding.Solo,terrain,preceding.StartDraw);
            Require(foreign.Apply(0,Ready) && foreign.Tick==firstSegment.EndTick &&
                !foreign.SaveState().SequenceEqual(first),"The foreign opening must share the seam tick but have different authority");
            using var foreignRecorder=foreign.Record(firstSegment.SnapshotEvery,firstSegment.FingerprintEvery,seed:firstSegment.Seed);
            Require(foreign.Apply(1,Ready),"The foreign successor needs a legal operation at the same tick");
            var foreignFrame=foreignRecorder.Freeze().Export(terrain);
            var foreignRead=RecordedMatch.Read(foreignFrame.Encode(),foreign.Scale,out var foreignTerrain,
                expectedRules:foreignRules,openingTerrain:terrain);
            Require(foreignRead.StartTick==firstSegment.EndTick && foreignRead.InputCount==later.Applied-earlier.Applied &&
                foreignRead.Seed==firstSegment.Seed && foreignRead.Timeline.Open(foreignRead.Timeline.End,foreignTerrain)
                    .VerifiedGame.SaveState().SequenceEqual(foreign.SaveState()),
                "The foreign frame must verify independently at the same cursor width");
            using(var splice=new MemoryStream())
            using(var foreignWriter=new MatchChainWriter(splice))
            {
                foreignWriter.Append(firstSegment);
                foreignWriter.Append(foreignRead);
                foreignWriter.Complete();
                RefuseChain(splice.ToArray(),"The match segment changes the previous state or seat knowledge.");
            }

            Progress("entry-triggered rollover and invalid exact-cursor refusal");
            var entries=opening.Restore();
            using var entryFile=new MemoryStream();
            using var entryWriter=new MatchChainWriter(entryFile);
            using var entryRecorder=entries.Record();
            entryRecorder.ContinueIn(entryWriter,targetBytes:RecordedMatch.MaximumBytes/2,targetEntries:2);
            OpenStorageGame(entries);
            entries.Step();
            entries.Step();
            Require(!entries.Apply(0,new Directive(Maneuver.March,0,1000,1000)),"Invalid later command entered the game");
            entryRecorder.FinishChain(completed:true);
            using(var indexed=new MatchChainPlayback(new MemoryStream(entryFile.ToArray(),false),entries.Scale,
                openingTerrain:terrain))
            {
                Require(indexed.SegmentCount>=3,"Entry-based rollover did not continue recording");
                indexed.Advance(0,1);
                var at=indexed.Game;
                byte[] unchanged=at.SaveState();
                try
                {
                    indexed.Advance(1,indexed.EndApplied);
                    throw new InvalidOperationException("Accepted an operation cursor from a later tick");
                }
                catch(ArgumentOutOfRangeException) { }
                Require(indexed.Applied==1 && indexed.Tick==0 && ReferenceEquals(indexed.Game,at) &&
                    indexed.Game.SaveState().SequenceEqual(unchanged),
                    "Rejected exact cursor advanced or replaced the published state");
                indexed.Advance(indexed.EndTick,indexed.EndApplied);
                Require(indexed.Game.SaveState().SequenceEqual(entries.SaveState()),
                    "Valid continuation failed after invalid cursor rejection");
            }

            Progress("mid-frame interruption and exact recovered publication");
            ChainWriteRecovery(opening,terrain,shortWrite:true);
            Progress("pre-write refusal and exact recovered publication");
            ChainWriteRecovery(opening,terrain,shortWrite:false);
            Progress("short capture terminal failure");
            ChainTerminalRecovery(opening,terrain);
            Progress("different authorized knowledge on the same canonical state");
            ChainKnowledgeSeam();
            Progress("finished controls");
            Console.WriteLine($"PASS match chain {segmentCount} segments, {applied} operations, exact cuts and recovery");

            void RefuseChain(byte[] history,string reason)
            {
                foreach(bool recover in new[]{false,true})
                {
                    try
                    {
                        Open(history,recover:recover);
                        throw new InvalidOperationException($"Accepted an invalid chain in recovery mode {recover}.");
                    }
                    catch(InvalidDataException error) when(error.Message==reason) { }
                }
            }
        }

        private static void ChainContinuationCopy(byte[] source,MatchChainPlayback playback)
        {
            int content=MatchChain.Header+MatchChain.FrameHeader+RecordedMatch.HashLength;
            source[content]^=1;
            try
            {
                using var rejected=new MemoryStream();
                using var continuation=new MatchChainWriter(rejected);
                RejectRecording(()=>continuation.Import(playback),"same-length changed prefix accepted on continuation");
                Require(!continuation.HasSegments,"A rejected continuation published an unverified prefix");
            }
            finally { source[content]^=1; }
            using var destination=new MemoryStream();
            using var accepted=new MatchChainWriter(destination);
            accepted.Import(playback);
            accepted.Complete();
            Require(destination.ToArray().SequenceEqual(source),"Resealing a verified prefix changed the archive");
        }

        private static void ChainKnowledgeSeam()
        {
            var game=MatchFixtures.Create(4,teamSize:2,sight:true);
            using var recording=game.Record(2,1,watch:true);
            CommitRoster(game);
            game.Step();
            var terrain=game.CheckpointTerrain.DepositGround();
            var past=recording.Freeze().Export(terrain);
            var known=game.View(0).Units.First(unit=>unit.Seat==1);
            Require(known.SeenFrom<game.Tick,"The knowledge seam control needs an earlier allied contact");
            game.Step();
            var valid=recording.Freeze().Export(terrain).Window(past.EndTick,game.Tick,terrain);
            var opening=valid.Marks[0];
            var raw=Duel.RestoreState(opening,valid.Scale,terrain);
            var reset=MatchKnowledge.Window(raw,opening);
            var altered=new RecordedMatch(valid.Inputs,valid.Marks,valid.SnapshotEvery,valid.FingerprintEvery,
                valid.Seed,valid.StagedAtStart,valid.Scale,reset,openingTerrain:terrain);
            var standalone=RecordedMatch.Read(altered.Encode(),valid.Scale,out var verifiedTerrain,openingTerrain:terrain);
            standalone.Timeline.Open(standalone.Timeline.End,verifiedTerrain);
            var knownAfter=standalone.Timeline.Open(standalone.Timeline.At(opening.Tick,0),verifiedTerrain)
                .Observe(0).ReportedContact(known.Id);
            Require(!known.SameSighting(knownAfter) &&
                standalone.Marks[0].Hash.SequenceEqual(past.Marks[^1].Hash),
                "The adverse segment did not isolate viewer knowledge from canonical authority");

            using var bytes=new MemoryStream();
            using var writer=new MatchChainWriter(bytes);
            writer.Append(past);
            writer.Append(standalone);
            writer.Complete();
            foreach(bool recover in new[]{false,true})
            {
                bytes.Position=0;
                RejectRecording(()=>MatchChain.Open(bytes,valid.Scale,recover:recover,staged:true,openingTerrain:terrain),
                    "independently valid segment with changed same-state knowledge");
            }
        }

        private static void ChainWriteRecovery(Duel.RecordingCheckpoint opening,RidgeMap terrain,bool shortWrite)
        {
            var folder=Directory.CreateTempSubdirectory("Crossing-ChainRecovery-");
            try
            {
                string physical=PhysicalChainDirectory(folder);
                string spool=Path.Combine(physical,"spool.rcmc");
                string destination=Path.Combine(physical,"recovered.rcmc");
                var game=opening.Restore();
                ChainWriteCut? output=null;
                long? available=null;
                using var writer=new MatchChainWriter(spool,()=>output=new ChainWriteCut(spool),()=>available);
                using var recording=game.Record(3,2);
                recording.ContinueIn(writer,targetBytes:1_024,targetEntries:2);
                Require(game.Apply(0,Ready),"Unable to prepare exact interruption cut");
                var sealedState=game.SaveState();
                Require(game.Apply(1,Ready) && writer.HasSegments && output!=null,
                    "First streamed segment did not complete");
                var completedState=game.SaveState();
                if(shortWrite) output!.CutNextFrame();
                else available=0;
                game.Step();
                Require(game.Tick==1 && recording.Error!=null && game.Recording==null,
                    "A failed archive write interrupted valid gameplay or was hidden");
                using(var raw=MatchChain.OpenPrefix(spool))
                {
                    var survived=MatchChain.Open(raw,game.Scale,recover:true,openingTerrain:terrain);
                    Require(!survived.Complete && survived.EndApplied==1 &&
                        survived.Cursor.VerifiedGame.SaveState().SequenceEqual(sealedState),
                        "The raw spool lost its preceding durable segment");
                }
                var frozen=recording.RecoverChain();
                Require(frozen.EndApplied==2 && frozen.EndTick==0,
                    "Recovery omitted a completed operation from the in-memory tail");
                using(var data=frozen.Prepare(complete:false))
                    MatchLibrary.WriteNew(destination,data.Length,data.Length,data.Write);
                using var recovered=MatchChain.OpenPrefix(destination);
                var proof=MatchChain.Open(recovered,game.Scale,recover:true,openingTerrain:terrain);
                Require(!proof.Complete && proof.EndApplied==2 && proof.EndTick==0 &&
                    proof.Cursor.VerifiedGame.SaveState().SequenceEqual(completedState),
                    "The published recovery changed the last completed state or certified an unrecorded tail");
                recovered.Position=0;
                RejectRecording(()=>MatchChain.Open(recovered,game.Scale,openingTerrain:terrain),"recovered archive offered as complete replay");
            }
            finally { folder.Delete(true); }
        }

        private static void ChainTerminalRecovery(Duel.RecordingCheckpoint opening,RidgeMap terrain)
        {
            var folder=Directory.CreateTempSubdirectory("Crossing-ChainTerminal-");
            try
            {
                string spool=Path.Combine(PhysicalChainDirectory(folder),"short.rcmc");
                var game=opening.Restore();
                int writes=0;
                using var writer=new MatchChainWriter(spool,()=>new ChainWriteCut(spool),
                    ()=>++writes==1 ? null : 0L);
                using var recording=game.Record();
                recording.ContinueIn(writer);
                OpenStorageGame(game);
                var frozen=recording.FreezeChain();
                var expected=game.SaveState();
                Require(!writer.HasSegments && frozen.EndApplied>0,"Short capture must finish before first rotation");
                recording.Dispose();
                try
                {
                    frozen.SealForDelivery(writer);
                    throw new InvalidOperationException("No publication refusal for the terminal write");
                }
                catch(MatchLibrary.InsufficientSpace) { }
                using var raw=MatchChain.OpenPrefix(spool);
                var recovered=MatchChain.Open(raw,game.Scale,recover:true,openingTerrain:terrain);
                Require(!recovered.Complete && recovered.EndApplied==frozen.EndApplied &&
                    recovered.Cursor.VerifiedGame.SaveState().SequenceEqual(expected),
                    "Sealing a short capture lost the final operation after a completion error");
                raw.Position=0;
                RejectRecording(()=>MatchChain.Open(raw,game.Scale,openingTerrain:terrain),"failed terminal write exposed a complete chain");
            }
            finally { folder.Delete(true); }
        }

        private static string PhysicalChainDirectory(DirectoryInfo folder) =>
            folder.LinkTarget!=null ? folder.ResolveLinkTarget(true)!.FullName :
                folder.Parent==null ? folder.FullName : Path.Combine(PhysicalChainDirectory(folder.Parent),folder.Name);

        private sealed class ChainWriteCut : FileStream
        {
            private int budget=-1;

            internal ChainWriteCut(string path) : base(path,new FileStreamOptions
            {
                Mode=FileMode.CreateNew,Access=FileAccess.Write,Share=FileShare.Read,BufferSize=1
            }) { }

            internal void CutNextFrame() => budget=MatchChain.FrameHeader+RecordedMatch.HashLength+4;

            public override void Write(byte[] buffer,int offset,int count)
            {
                if(budget<0) { base.Write(buffer,offset,count); return; }
                int written=Math.Min(budget,count);
                base.Write(buffer,offset,written);
                budget-=written;
                if(written!=count) throw new IOException("Injected partial archive write.");
            }

            public override void Write(ReadOnlySpan<byte> bytes)
            {
                byte[] block=bytes.ToArray();
                Write(block,0,block.Length);
            }
        }

    }
}
