#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;

namespace Crossing
{
    public sealed partial class RidgeWatch
    {
        internal bool DirectReview => review!=null && review.World.Workload is { Lenses:1,Deferred:0 };
    }

    internal sealed partial class MatchKnowledge
    {
        // Stage retention pressure without allocating a state budget.
        internal void RetainForCheck(int count)
        {
            lock(saved) while(order.Count>count) EvictOldest();
        }
    }

    public static partial class DuelChecks
    {
        private static void ReviewPressure()
        {
            var game=MatchFixtures.Create(4,teamSize:2,sight:true);
            var watch=new RidgeWatch(game);
            var live=new Duel.GridAllocator();
            var history=new Duel.GridAllocator();
            using var lease=watch.OwnActorColumns(live);
            using var record=game.Record(1,1,watch:true);
            CommitRoster(game);
            int seat=game.SeatCount-1;
            var opening=watch.Position;
            var past=watch.Display(seat);
            var pinned=watch.FreezeAfterBatch(record);
            byte[] expected=record.Capture().BufferedArchive(out _);
            using var entered=new ManualResetEventSlim();
            using var resume=new ManualResetEventSlim();
            var timeout=TimeSpan.FromSeconds(15);
            int owner=Environment.CurrentManagedThreadId;
            int started=0;
            watch.ConfigureReview(()=>
            {
                if(owner==Environment.CurrentManagedThreadId) throw new InvalidOperationException("Desk owns seek");
                Interlocked.Increment(ref started);
                entered.Set();
                if(!resume.Wait(timeout)) throw new TimeoutException("Held review");
                return history;
            });
            void Read()
            {
                Require(SpinWait.SpinUntil(watch.PollReview,timeout) && watch.Reviewing &&
                    !watch.ReviewPending && !watch.PollReview(),"Review was not published exactly once");
            }
            try
            {
                Require(watch.CanReview && !watch.Reviewing,"Missing live history");
                watch.Rewind(opening.Tick);
                Require(entered.Wait(timeout),"Missing worker ownership");
                var concede=new Directive(Maneuver.Concede);
                Require(game.Apply(seat-1,concede) && !game.Apply(seat-1,concede),"Missing historical input tail");
                var tail=watch.Position;
                game.Step();
                for(int i=0;i<64;i++) watch.Rewind(game.Tick);
                watch.Rewind(opening.Tick,opening.Applied);
                Require(started==1 && watch.ReviewPending && !watch.PollReview() && !watch.PauseForIssue(record) &&
                    watch.DisplayTick==game.Tick && watch.Tick>opening.Tick && !watch.Reviewing,
                    "A held seek blocked live play, queued extra readers or leaked a speculative cut");
                resume.Set();
                Read();
                var restored=watch.Display(seat);
                Require(watch.DirectReview,"A private rewind prepared a different perspective");
                Require(watch.DisplayPosition.Equals(opening) && history.Live>0 && live.Live>0 &&
                    SeatPacket(restored).SequenceEqual(SeatPacket(past)) &&
                    restored.Exploration!.SameCoverage(past.Exploration) &&
                    restored.ActiveMask!=watch.Observe(seat).ActiveMask && !watch.PauseForIssue(record) &&
                    watch.Display(RidgeWatch.All).IsAllSeatsObserver && !watch.Display(0).IsAllSeatsObserver &&
                    pinned.Export().Encode().SequenceEqual(expected),"Mixed future inputs, authority or historical knowledge");
                int readers=started;
                watch.Rewind(tail.Tick,tail.Applied,continuous:true);
                Read();
                var selected=watch.Display(0);
                Require(watch.DirectReview && selected.Seat==0 && !selected.IsAllSeatsObserver,
                    "Playback failed to follow the historical seat switch");
                Require(watch.DisplayApplied==tail.Applied && watch.DisplayTick==opening.Tick &&
                    watch.Display(seat).ActiveMask==watch.Observe(seat).ActiveMask,
                    "Lost accepted or refused same-tick input");
                long fraction=0;
                int next=watch.NextReviewTick(long.MaxValue,ref fraction);
                Require(next==game.Tick && fraction==0,"Review exceeded the live boundary");
                watch.Rewind(next,continuous:true);
                Read();
                Require(started==readers && watch.DisplayTick==game.Tick &&
                    watch.Display(seat).Seat==seat && watch.DirectReview,"Continuous playback discarded its cursor or lens");
                Require(game.Apply(seat,concede) && watch.CanReview && watch.DisplayWinner!=watch.Winner,
                    "Terminal live metadata leaked backwards");
                watch.Rewind(game.Tick,continuous:true);
                Read();
                Require(watch.DisplayWinner==watch.Winner && history.Live==0 &&
                    watch.Display(seat).Winner==game.Winner,"Final replay retained storage or missed a terminal operation");
                watch.ReturnLive();
                var current=watch.Display(seat);
                Require(!watch.Reviewing && current.EffectsThrough==current.EventSerial,"Live cut repeated earlier effects");

                // Return while an independent restore is still stalled. Even
                // an immediate second seek must wait its turn, never reuse it.
                entered.Reset();
                resume.Reset();
                watch.Rewind(opening.Tick);
                Require(SpinWait.SpinUntil(()=>{ watch.PollReview(); return entered.IsSet; },timeout),
                    "Lost queued seek during retirement");
                watch.ReturnLive();
                Require(!watch.ReviewPending && !watch.Reviewing && watch.DisplayWinner==game.Winner,
                    "Return to live waited on the historical worker");
                resume.Set();
                watch.DrainReview();
                Require(history.Live==0 && !watch.PollReview(),"Cancelled review survived teardown");

                history.ShortMask=true;
                watch.Rewind(opening.Tick,opening.Applied);
                bool refused=false;
                try { Read(); }
                catch(InvalidOperationException e) when(e.InnerException is InvalidOperationException)
                { refused=true; }
                Require(refused && !watch.ReviewPending && !watch.Reviewing && history.Live==0,
                    "Undersized review storage published or leaked a partial generation");
                watch.Rewind(opening.Tick,opening.Applied);
                Read();
            }
            finally
            {
                resume.Set();
                watch.DrainReview();
            }
            Require(history.Live==0 && history.Issued>0 && live.Live>0 && lease.Worlds==1,
                "Historical release detached the wrong actor columns");
        }

        internal static void TimelineChecks() => Checks.RunFamilies("TIMELINE");

        internal static Checks.Family[] TimelineFamilies() => new[]
        {
            new Checks.Family(nameof(TimelineCursorChecks),TimelineCursorChecks),
            new Checks.Family(nameof(SparseCheckpointChecks),SparseCheckpointChecks),
            new Checks.Family(nameof(RetainedKnowledgeChecks),RetainedKnowledgeChecks),
            new Checks.Family(nameof(WindowKnowledgeChecks),WindowKnowledgeChecks)
        };

        private const int TimelineSeats=4;
        internal const int SparseTimelineGap=64;
        internal sealed record TimelineInputs(int Tick,int SnapshotEvery);

        internal static (Duel Game,TimelineInputs Inputs) AuthorTimeline(int snapshotEvery,int tick)
        {
            var roster=new RidgeRoster(MatchFixtures.People(TimelineSeats,teamSize:2,sight:true));
            var survey=Scenario.Situation.Proposals(RidgeMap.Reference.ForRoster(roster));
            var game=new Duel(new RidgeDeployment(roster,survey,MatchFixtures.Rules(roster.Count)));
            Scenario.Record(game,snapshotEvery,1,watch:true);
            CommitRoster(game);
            for(int i=game.Tick;i<tick;i++) game.Step();
            return (game,new TimelineInputs(game.Tick,snapshotEvery));
        }

        internal static bool AtTimelineCut(Duel game,TimelineInputs inputs,int snapshotEvery,int tick) =>
            inputs.Tick==tick && inputs.SnapshotEvery==snapshotEvery && game.Tick==tick &&
            game.CanWatch && !game.StagedSource && game.SeatCount==TimelineSeats && game.AllActiveSeatsReady &&
            game.Winner==RidgeOutcome.Playing && game.ActiveMask==(1<<TimelineSeats)-1 &&
            game.CanSeeThrough(0,1) && game.CanSeeThrough(3,2) && !game.CanSeeThrough(0,2);

        internal static bool AtTimelineHistory(RecordedMatch cut,int snapshotEvery,int tick) =>
            !cut.Staged && cut.StartTick==0 && cut.EndTick==tick && cut.SnapshotEvery==snapshotEvery &&
            cut.FingerprintEvery==1 && cut.InputCount==TimelineSeats && cut.Marks.Length==tick+1 &&
            Enumerable.Range(0,TimelineSeats).All(seat =>
            {
                var input=cut.Input(seat);
                return input.Tick==0 && input.Seat==seat && input.Origin==InputOrigin.Player &&
                    input.Accepted && input.Order.Same(Ready);
            }) &&
            Enumerable.Range(0,tick+1).All(i =>
            {
                var mark=cut.Marks[i];
                return mark.Tick==i && mark.Applied==(i==0 ? 0 : TimelineSeats) &&
                    mark.HasState==(i%snapshotEvery==0);
            });

        private static void LocalCommandHistory(RecordedMatch opening)
        {
            // Continue the real four-seat Ready history on its own mutable world.
            var local=opening.Fork(opening.EndTick);
            using var journal=local.Continue(opening);
            var hand=Own(local,0,Hull.Worker);
            var p=LotPoint(local,0,hand.Id,Hull.Tower,0);
            var place=new Directive(Maneuver.PlaceTower,hand.Id,p.X,p.Y);
            var malformed=new Directive(Maneuver.March,0,hand.X,hand.Y);
            var row=new PlanRow { Revision=local.ConfigRevision };
            row.Orders.Add(place);
            using var plan=new BinaryReader(new MemoryStream(PlanRow.Encode(new[]{row}),false));
            var pause=new Directive(Maneuver.Pause,1);
            Require(PlanRow.Read(plan).Single().Orders.Single().Same(place) &&
                !PlanRow.Valid(malformed) && !PlanRow.Valid(Ready) && !PlanRow.Valid(pause) &&
                DirectiveCodec.RidgeFrame(pause,true) && !DirectiveCodec.RidgeFrame(pause,false),
                "Plan or host admission changed an order's audience");
            int stock=local.View(0).Stock;
            Require(local.Apply(0,place) && !local.Apply(0,malformed),"Unexpected local order decisions");
            var read=RecordedMatch.Decode(journal.Capture().Encode(),opening.Scale);
            var paid=read.Input(opening.InputCount);
            var refused=read.Input(opening.InputCount+1);
            Require(read.Input(0).Accepted && read.Input(0).Order.Same(Ready) &&
                paid.Accepted && paid.Order.Same(place) && !refused.Accepted && refused.Order.Same(malformed),
                "Commit, paid order or refused payload changed in the recording");
            read.Verify();
            var restored=read.Fork(read.EndTick);
            Require(restored.View(0).Stock==stock-local.Config.Price(Hull.Tower) &&
                Actor(restored,0,hand.Id).Placement && restored.SaveState().SequenceEqual(local.SaveState()),
                "Restored local construction lost its worker, payment or exact state");
        }

        private static void TimelineCursorChecks()
        {
            static bool Reject(Action attempt)
            {
                try { attempt(); return false; }
                catch(ArgumentException) { return true; }
            }

            const int seats=TimelineSeats,last=seats-1;
            var (game,_)=Scenario.Situation.Load<TimelineInputs>("timeline-ready",startGameplay:false);
            var terrain=game.CheckpointTerrain;
            using var journal=game.Recording!;
            var watch=new RidgeWatch(game);
            var prefix=watch.History;
            var opening=watch.Position;
            var early=watch.Observe(last);
            var captured=journal.Capture();
            var bytes=captured.Encode();
            var reader=prefix.Open(opening,terrain);
            // Equal ordinals in another archive never identify this journal.
            Require(Reject(()=>reader.Follow(prefix,opening,captured.Timeline.End,default)) &&
                Reject(()=>reader.Seek(prefix.Stamp(opening.Tick,opening.Applied-1))) &&
                Reject(()=>reader.Seek(prefix.Stamp(opening.Tick,-1))) &&
                reader.Position.Equals(opening),"Accepted a foreign rolling cursor or an invalid exact boundary");
            reader.Follow(prefix,opening,opening,default);
            using var gameplay=Scenario.TimedGameplay(game,"cursor-publication");
            var surrender=new Directive(Maneuver.Concede);
            Require(game.Apply(last-1,surrender),"Expected an accepted surrender");
            var middle=watch.Position;
            var checkpoint=MatchRecording.Checkpoint(game,middle.Applied);
            var permitted=SeatPacket(watch.Observe(last));
            Require(!game.Apply(last-1,surrender),"Repeated surrender must be refused");
            var after=watch.Position;
            Require(after.Tick==opening.Tick && after.Applied==opening.Applied+2 &&
                Reject(()=>reader.Seek(after)) && Reject(()=>prefix.Open(default)) &&
                Reject(()=>prefix.At(after.Tick,after.Applied)) && Reject(()=>reader.Observe(seats)),
                "History accepted future operations, missing source or an invalid audience");
            // Insert a real checkpoint between the commands without giving the
            // replay a different input, clock, permission or world state.
            using (Scenario.TimingVerification())
            {
                var pair=journal.Capture();
                var marks=pair.Marks.ToList();
                marks.Insert(marks.Count-1,checkpoint);
                var archive=new RecordedMatch(pair.Inputs,marks.ToArray(),
                    pair.SnapshotEvery,pair.FingerprintEvery,pair.Seed,scale:pair.Scale,openingTerrain:terrain).Encode();
                var restart=RecordedMatch.Decode(archive,pair.Scale);
                Scenario.VerifyHistory(restart,null,terrain);

                LocalCommandHistory(captured);
                // A seek can skip the accepted order before this checkpoint.
                // Re-encode a separate copy with an intact envelope for each bad command.
                var altered=RecordedMatch.Decode(archive,pair.Scale);
                var issued=altered.Input(opening.Applied);

                // Codec-only control. The fixed-pad local Build is representable
                // but cannot execute on this free-placement map or travel on the link.
                int pad=RidgeLayout.Yard(0),worker=Own(game,0,Hull.Worker).Id;
                var build=new Directive(Maneuver.Build,worker,pad,(int)Hull.Depot);
                altered.Inputs.SetForTest(opening.Applied,new MatchInput(issued.Tick,0,build,issued.Origin,true));
                var fixedRow=RecordedMatch.Decode(altered.Encode(),pair.Scale).Input(opening.Applied);
                Require(fixedRow.Accepted && fixedRow.Order.Same(build) && !DirectiveCodec.RidgeFrame(build,false),
                    "Local fixed-pad Build was lost or admitted on the wire");
                var unknown=new Directive((Maneuver)byte.MaxValue);
                foreach(var order in new[]{unknown,default(Directive),new Directive(Maneuver.Commit,1,1),
                    new Directive(Maneuver.Concede,1),new Directive(Maneuver.Concede,heading:1),
                    new Directive(Maneuver.March,0),new Directive(Maneuver.Pause,2),
                    new Directive(Maneuver.Tune,RidgeConfig.FogIndex,int.MaxValue),
                    new Directive(Maneuver.Reserve,worker),new Directive(Maneuver.Gather,worker,-1),
                    new Directive(Maneuver.Build,worker,RidgeLayout.PadCount,(int)Hull.Depot),
                    new Directive(Maneuver.Build,worker,pad,(int)Hull.Tower),
                    new Directive(Maneuver.Train,worker,int.MaxValue),new Directive(Maneuver.Stop,worker,1)})
                {
                    altered.Inputs.SetForTest(opening.Applied,new MatchInput(issued.Tick,issued.Seat,order,issued.Origin,true));
                    var malformed=altered.Encode();
                    try { RecordedMatch.Decode(malformed,pair.Scale); }
                    catch(InvalidDataException e) when(e.Message.Contains($"tick {issued.Tick}, operation {opening.Applied}")) { continue; }
                    throw new InvalidOperationException($"Decoded accepted action {order.Action} with unit {order.Unit}.");
                }
                // A deliberately malformed refusal must still replay as refused.
                altered.Inputs.SetForTest(opening.Applied,issued);
                var refused=altered.Input(middle.Applied);
                altered.Inputs.SetForTest(middle.Applied,new MatchInput(refused.Tick,refused.Seat,unknown,refused.Origin,false));
                RecordedMatch.Decode(altered.Encode(),pair.Scale).Verify();

                var replay=restart.Timeline.Open(restart.Timeline.At(middle.Tick,middle.Applied),terrain);
                int expected=early.ActiveMask & ~(1<<(last-1));
                Require(middle.Applied==opening.Applied+1 && restart.Input(opening.Applied).Accepted &&
                    !restart.Input(middle.Applied).Accepted && replay.LoadedMark==marks.Count-2 &&
                    replay.Applied==middle.Applied && replay.Observe(last).ActiveMask==expected &&
                    SeatPacket(replay.Observe(last)).SequenceEqual(permitted),"Lost the mid-tick checkpoint or its private facts");
                replay.Seek(after.Tick,after.Applied);
                Require(replay.Applied==after.Applied && replay.Observe(last).ActiveMask==expected &&
                    replay.Game.SaveState().SequenceEqual(game.SaveState()) && watch.Position.Equals(after) &&
                    Reject(()=>replay.Seek(middle)),"Restart changed the surrender, live journal or cursor scope");
                replay.Seek(opening.Tick,opening.Applied);
                Require(SeatPacket(replay.Observe(last)).SequenceEqual(SeatPacket(early)),
                    "Restart leaked a later operation into the opening view");
                var publication=watch.History;
                // Observe the binding through the public seek fence. The cursor
                // position alone cannot distinguish two prefixes of one journal.
                bool wrongTargetRejected=Reject(()=>reader.Follow(publication,captured.Timeline.End,null,default));
                bool wrongTargetKeptPrefix=reader.Position.Equals(opening) && Reject(()=>reader.Seek(after));
                var later=prefix.Open(opening,terrain);
                using var cancellation=new CancellationTokenSource();
                cancellation.Cancel();
                bool cancelled=false;
                try { later.Follow(publication,after,null,cancellation.Token); }
                catch(OperationCanceledException error) when(error.CancellationToken==cancellation.Token) { cancelled=true; }
                bool cancellationKeptPrefix=later.Position.Equals(opening) && Reject(()=>later.Seek(after));
                Require(wrongTargetRejected && wrongTargetKeptPrefix && cancelled && cancellationKeptPrefix,
                    $"Rejected discontinuous follow changed its cursor binding: target rejected={wrongTargetRejected}, " +
                    $"target kept prefix={wrongTargetKeptPrefix}, cancelled={cancelled}, cancellation kept prefix={cancellationKeptPrefix}");
                later.Follow(publication,after,null,default);
                Require(later.Position.Equals(after) && later.Observe(last).ActiveMask==expected &&
                    reader.Observe(last).ActiveMask==early.ActiveMask && reader.Position.Equals(opening),
                    "Discontinuous follow lost a same-tick operation or changed an independent reader");
                later.Seek(opening);
                Require(SeatPacket(later.Observe(last)).SequenceEqual(SeatPacket(early)) &&
                    later.Observe(RidgeWatch.All).IsAllSeatsObserver && !later.Observe(0).IsAllSeatsObserver,
                    "Rewind borrowed a future permission or mixed Full with seat zero");
            }
            for(int i=0;i<4;i++) game.Step();
            var current=watch.Observe(last);
            using var verification=Scenario.TimingVerification();
            var file=journal.Capture().Encode();
            var decoded=RecordedMatch.Decode(file);
            var cold=decoded.Open(game.Tick);
            var warm=decoded.Timeline.Open(decoded.Timeline.At(game.Tick,-1),terrain);
            var past=cold.Observe(last);
            Require(current.Exploration!=null && current.Exploration.SameCoverage(past.Exploration) &&
                current.Exploration.SameCoverage(warm.Observe(last).Exploration) &&
                SeatPacket(current).SequenceEqual(SeatPacket(past)) && cold.RestoredTick==journal.LastCheckpoint &&
                cold.RestoredWorlds==1 && warm.RestoredWorlds==1 &&
                cold.Applied==warm.Applied && cold.Game.SaveState().SequenceEqual(warm.Game.SaveState()) &&
                warm.Game.SaveState().SequenceEqual(game.SaveState()) && Reject(()=>cold.Seek(after)),
                "Cold seek, checkpoint reuse or match stamp isolation drifted");
            cold.Seek(opening.Tick,opening.Applied);
            Require(early.Exploration!=null && early.Exploration.SameCoverage(cold.Observe(last).Exploration) &&
                SeatPacket(early).SequenceEqual(SeatPacket(cold.Observe(last))) &&
                prefix.Export(terrain).Encode().SequenceEqual(bytes) && journal.Capture().Encode().SequenceEqual(file),
                "A rewind retained future knowledge, mutated live history or exported later inputs");
            journal.Dispose();
            reader.Seek(opening);
            Require(SeatPacket(early).SequenceEqual(SeatPacket(reader.Observe(last))),
                "Closing the journal invalidated an independent reader");
            Console.WriteLine("PASS timeline operation fences, held readers, seat knowledge, cold seek and byte parity");
        }

        // A sparse legal history exercises both seek and terrain warm-up.
        // Check retained offsets against the full journal independently.
        private static void SparseCheckpointChecks()
        {
            const int gap=SparseTimelineGap,seats=TimelineSeats;
            var (game,_)=Scenario.Situation.Load<TimelineInputs>("timeline-sparse",startGameplay:false);
            var terrain=game.CheckpointTerrain;
            using var journal=game.Recording!;
            var held=journal.Freeze();
            var prior=held.End;
            byte[] changed;
            int after;
            using (Scenario.TimedGameplay(game,"sparse-publication"))
            {
                Require(game.Apply(seats-1,new Directive(Maneuver.Concede)),"Missing same-tick operation");
                changed=game.SaveState();
                after=journal.InputCount;
                for(int i=1;i<gap;++i) game.Step();
            }
            var live=journal.Freeze();
            var saved=live.Export(terrain);
            var file=saved.Encode();
            var decoded=RecordedMatch.Decode(file);
            int[] offsets;
            MatchCursor warm;
            using (Scenario.TimingVerification())
            {
                offsets=Enumerable.Range(0,decoded.Marks.Length).Where(i=>decoded.Marks[i].State!=null).ToArray();
                Require(offsets.Length==2 && decoded.Marks.Length==2*gap &&
                    decoded.Timeline.Checkpoints.Span.SequenceEqual(offsets) &&
                    held.Checkpoints.Equals(live.Checkpoints) && live.Checkpoints.Equals(saved.Timeline.Checkpoints),
                    "Hash-only marks entered the index or a publication rebuilt it");
                // Direct workload callers bypass CLI normalization. A poisoned
                // opening makes a missing guard fail immediately instead of
                // advancing indefinitely toward an unreachable endpoint.
                var invalid=RecordedMatch.Decode(file);
                invalid.Marks[0].Hash[0]^=1;
                void RejectEndpoint(int from,int tick,int applied)
                {
                    try { ReplayWork.Query(invalid,0,from,tick,applied,0); }
                    catch(ArgumentOutOfRangeException error) when(error.ParamName=="applied") { return; }
                    throw new Exception("Accepted an unreachable workload endpoint");
                }
                RejectEndpoint(invalid.EndTick,invalid.EndTick,invalid.InputCount+1);
                RejectEndpoint(prior.Tick-1,prior.Tick-1,after);
                RejectEndpoint(prior.Tick,prior.Tick+1,prior.Applied);
                var cold=decoded.Open(game.Tick);
                warm=decoded.Timeline.Open(decoded.Timeline.At(game.Tick,-1),terrain);
                Require(cold.RestoredTick==prior.Tick && warm.RestoredTick==prior.Tick &&
                    cold.LoadedMark==0 && warm.LoadedMark==offsets[1] &&
                    cold.VerifiedMarks==decoded.Marks.Length && warm.VerifiedMarks==decoded.Marks.Length-offsets[1] &&
                    cold.RestoredBytes==decoded.Marks[0].State!.Length && warm.RestoredBytes==decoded.Marks[offsets[1]].State!.Length &&
                    cold.Game.SaveState().SequenceEqual(game.SaveState()) &&
                    warm.Game.SaveState().SequenceEqual(game.SaveState()) &&
                    cold.Observe(0).Exploration!.SameCoverage(warm.Observe(0).Exploration),
                    "Sparse checkpoint restore changed state or terrain");
            }
            var branch=decoded.Timeline.Open(decoded.Timeline.At(game.Tick,-1),terrain).VerifiedGame;
            using var resumed=branch.Continue(decoded);
            using (Scenario.TimedGameplay(branch,"sparse-continuation")) branch.Step();
            using var verification=Scenario.TimingVerification();
            var next=resumed.Freeze();
            Require(next.Checkpoints.Length==offsets.Length+1 && live.Checkpoints.Length==offsets.Length &&
                next.Open(next.End,terrain).Game.SaveState().SequenceEqual(branch.SaveState()) &&
                held.Open(prior,terrain).Applied==prior.Applied && saved.Encode().SequenceEqual(file),
                "A resumed branch reused or extended the wrong checkpoint prefix");
            try { warm.Seek(next.At(game.Tick)); throw new Exception("Accepted a foreign branch stamp"); }
            catch(ArgumentException) { }

            // Stage a second valid checkpoint at a later operation of the
            // same tick. A tick-only index would select it before surrender.
            var marks=decoded.Marks.ToList();
            marks.Insert(offsets[1]+1,new MatchMark(prior.Tick,after,MatchRecording.Fingerprint(changed),changed));
            var paired=new RecordedMatch(decoded.Inputs,marks.ToArray(),gap,1,decoded.Seed,scale:decoded.Scale,openingTerrain:terrain);
            Scenario.VerifyHistory(paired,null,terrain);
            var earlier=ReplayWindow.Open(paired,0,prior.Tick,prior.Applied,prior.Tick,after,out int left);
            var later=ReplayWindow.Open(paired,0,prior.Tick,after,prior.Tick,after,out int right);
            Require(paired.Timeline.Checkpoint(prior.Tick,prior.Applied)==1 &&
                paired.Timeline.Checkpoint(prior.Tick,after)==2 &&
                left==offsets[1] && right==left+1 && earlier.LoadedMark==left && later.LoadedMark==right &&
                earlier.Game.SaveState().SequenceEqual(held.Open(prior,terrain).Game.SaveState()) &&
                later.Game.SaveState().SequenceEqual(changed),
                "Crossed the applied-input fence at a shared checkpoint tick");

            // Neither cold reconstruction nor a warm retry may skip a
            // damaged hash just because it is absent from the seek index.
            var broken=RecordedMatch.Decode(file);
            broken.Marks[offsets[1]-1].Hash[0]^=1;
            RejectRecording(()=>broken.Open(game.Tick),"missing cold digest verification");
            decoded.Marks[^1].Hash[0]^=1;
            RejectRecording(()=>decoded.Open(game.Tick),"missing warm digest verification");
        }

        private static void RetainedKnowledgeChecks()
        {
            const int middle=4,last=2*middle;
            var (game,_)=Scenario.Situation.Load<TimelineInputs>("timeline-retained",startGameplay:false);
            var terrain=game.CheckpointTerrain;
            using var journal=game.Recording!;
            // Continuation carries the opening facts, not later cache entries.
            // Let the real reader re-earn the first live checkpoint's knowledge.
            var ready=journal.Freeze();
            var restored=ready.Open(ready.End);
            Require(restored.Applied==TimelineSeats && ready.Knowledge.At(ready.Checkpoints.Span[^1])!=null &&
                SeatPacket(restored.Observe(0)).SequenceEqual(SeatPacket(game.WatchReport(0))),
                "Ready checkpoint did not restore its original observation and retention entry");
            MatchTimeline cut;
            byte[] expected;
            using (Scenario.TimedGameplay(game,"knowledge-publication"))
            {
                for(int i=game.Tick;i<last-1;++i) game.Step();
                cut=journal.Freeze();
                expected=SeatPacket(game.WatchReport(0));
                game.Step();
            }
            using var verification=Scenario.TimingVerification();
            var retained=cut.Knowledge;
            void Expect(int through,int basis)
            {
                // One state per tick makes the mark offset independently known.
                var prefix=cut.Checkpoints.Span.Slice(0,through+1);
                var actual=retained.Nearest(prefix,default,out int at);
                Require(at==basis && actual!=null && actual==retained.At(basis),
                    $"Wrong retained basis {at} for checkpoint {through}, expected {basis}");
            }
            Expect(cut.End.Tick,cut.End.Tick);
            retained.RetainForCheck(last-1);
            Expect(1,0); // Short prefix, many future entries.
            retained.RetainForCheck(1);
            Require(retained.At(last)!=null,"Missing future knowledge control");
            Expect(cut.End.Tick,0); // Long prefix, only a future entry.
            cut.Open(cut.At(middle),terrain);
            Expect(cut.End.Tick,middle);
            retained.RetainForCheck(2);
            cut.Open(cut.At(1),terrain); // The most recent insertion is now older.
            Expect(cut.End.Tick,middle);
            Require(SeatPacket(cut.Open(cut.End,terrain).Observe(0)).SequenceEqual(expected),
                "A rewind after eviction restored the wrong seat or knowledge");
        }

        private static void WindowKnowledgeChecks()
        {
            var (game,_)=Scenario.Situation.Load<TimelineInputs>("timeline-ready",startGameplay:false);
            var terrain=game.CheckpointTerrain;
            using var journal=game.Recording!;
            DuelView observed;
            Contact ally;
            using (Scenario.TimedGameplay(game,"window-publication"))
            {
                game.Step();
                observed=game.WatchReport(0);
                ally=observed.Units.First(c=>c.Seat==1);
                Require(ally.SeenFrom<game.Tick,"Expected an earlier allied sighting");
                game.Step();
            }
            MatchCursor cursor;
            RecordedMatch cut;
            using (Scenario.TimingVerification())
            {
                var played=journal.Capture();
                var full=played.Encode();
                cut=RecordedMatch.Decode(full).Window(observed.Tick,game.Tick);
                var file=cut.Encode();
                var opened=RecordedMatch.Decode(file);
                Scenario.VerifyHistory(opened,null,terrain);
                cursor=opened.Timeline.Open(opened.Timeline.At(opened.StartTick,0),terrain);
                var report=cursor.Observe(0);
                Require(ally.SameSighting(report.ReportedContact(ally.Id)) &&
                    observed.Exploration!.SameCoverage(report.Exploration) &&
                    observed.Exploration!.Buildings.ToArray().SequenceEqual(report.Exploration!.Buildings.ToArray()) &&
                    cut.FinalFingerprint==played.FinalFingerprint && opened.Encode().SequenceEqual(file) &&
                    journal.Capture().Encode().SequenceEqual(full) && cursor.RestoredWorlds==1,
                    "Window lost contact continuity, changed replay bytes or restored a duplicate world");
                var continued=opened.Timeline.Open(opened.Timeline.End,terrain).VerifiedGame;
                using(var next=continued.Continue(opened))
                    Require(next.Capture().Encode().SequenceEqual(file),"Continuation dropped the window opening");
            }

            // A closed private clip keeps neither pre-cut orders nor a way to
            // open an earlier cursor. A later exploration cannot backfill it.
            var observer=observed.Units.First(c=>c.Seat==0 && c.Kind==Hull.Lead);
            var before=game.View(0).Exploration!;
            var map=observed.Layout;
            int x=0,y=0;
            bool found=false;
            const int cell=RidgeExploration.Cell;
            for(int row=0;row<RidgeExploration.Rows(map) && !found;row++)
            for(int col=0;col<RidgeExploration.Columns(map);col++)
            {
                x=RidgeLayout.OriginX-map.Margin+col*cell+cell/2;
                y=map.Bottom-row*cell-cell/2;
                if(before.Explored(x,y) || !map.Contains(x,y) || !RidgeConvoy.Fits(map,observer.Kind,x,y)) continue;
                found=true;
                break;
            }
            Require(found,"Missing an unexplored clip control");
            game.KnowledgePose(observer.Id,x,y);
            game.KnowledgePose(observer.Id,observer.X,observer.Y);
            var learned=game.View(0).Exploration!;
            using (Scenario.TimingVerification())
            {
                var single=journal.Capture().Window(game.Tick,game.Tick);
                var reopened=RecordedMatch.Read(single.Encode(),game.Scale,out _,openingTerrain:terrain);
                var held=reopened.Timeline.Open(reopened.Timeline.End,terrain).Observe(0);
                Require(!before.Explored(x,y) && learned.Explored(x,y) && learned.SameCoverage(held.Exploration) &&
                    !Duel.RestoreState(game.SaveState()).View(0).Exploration!.Explored(x,y) &&
                    !cursor.Observe(0).Exploration!.Explored(x,y) &&
                    reopened.InputCount==0 && reopened.StartTick==game.Tick && reopened.EndTick==game.Tick &&
                    reopened.Window(game.Tick,game.Tick).Encode().SequenceEqual(single.Encode()),
                    "Window did not retain exclusively its pre-cut observations");

                using var data=new MemoryStream();
                using var writer=new BinaryWriter(data);
                cut.Timeline.Knowledge.WriteWindow(writer);
                var mark=cut.Marks[0];
                var facts=data.ToArray();
                void Refuse(int offset,int value,string label)
                {
                    var altered=facts.ToArray();
                    System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(altered.AsSpan(offset),value);
                    RejectRecording(()=>MatchKnowledge.ReadWindow(altered,mark,cut.Scale,out _),label);
                }
                int seat=3*sizeof(int)+mark.Hash.Length;
                int contact=seat+4*sizeof(int)+sizeof(ulong);
                Refuse(sizeof(int),mark.Tick+1,"wrong clip cursor");
                Refuse(seat,1,"foreign clip perspective");
                Refuse(contact,observer.Id,"undisclosed contact in clip");
                Refuse(contact+sizeof(int)+sizeof(ulong),mark.Tick+1,"future sighting in clip");
                RejectRecording(()=>MatchKnowledge.ReadWindow(facts,single.Marks[0],cut.Scale,out _),"foreign opening state");
            }
            // The two staged poses precede the next checkpoint. A cold
            // reader installs both fixtures to reconstruct private terrain.
            // Counting from the selected mark would miss both replacements.
            using (Scenario.TimedGameplay(game,"window-after-fixtures")) game.Step();
            using var verification=Scenario.TimingVerification();
            var staged=RecordedMatch.Read(journal.Capture().Encode(),game.Scale,out _,openingTerrain:terrain);
            var fixtures=staged.Inputs.Where(i=>i.Origin==InputOrigin.Fixture).ToArray();
            long bytes=staged.Marks[0].State!.Length+fixtures.Sum(i=>i.Data!.LongLength);
            JsonElement Work() => JsonSerializer.SerializeToElement(
                ReplayWork.Query(staged,0,game.Tick,game.Tick,staged.InputCount,0));
            var cold=Work();
            var warm=Work();
            Require(fixtures.Length==2 && cold.GetProperty("restores").GetInt32()==1+fixtures.Length &&
                cold.GetProperty("restoredBytes").GetInt64()==bytes &&
                cold.GetProperty("catchupInputs").GetInt32()==staged.InputCount &&
                warm.GetProperty("restores").GetInt32()==1 &&
                warm.GetProperty("restoredBytes").GetInt64()==staged.Marks[^1].State!.Length &&
                warm.GetProperty("catchupInputs").GetInt32()==0 &&
                cold.GetProperty("outputs").GetRawText()==warm.GetProperty("outputs").GetRawText() &&
                cold.GetProperty("outputs").GetProperty("final").GetString()==ScenarioFiles.Hash(game.SaveState()),
                "Cold fixture loads or warm knowledge reuse were incorrectly attributed");
            Console.WriteLine("PASS private window exploration, contact continuity, opening validation and continuation");
        }

        internal static void ReplayWatchChecks()
        {
            static void Refuse<T>(Action attempt) where T : Exception
            {
                try { attempt(); }
                catch (T) { return; }
                throw new InvalidOperationException($"Expected {typeof(T).Name} from {attempt.Method.Name}");
            }

            var live = new RidgeWatch(Side.FarShore, RidgeConfig.Standard, RidgeMap.Generate(68231), 7);
            Require(!live.Playback && !live.CanPractice && live.CanWatchAll && !live.PlaybackPaused, "Live clock");
            Refuse<InvalidOperationException>(() => live.Seek(0));
            Refuse<InvalidOperationException>(() => live.SingleStep());
            using var capture = live.StartRecording();
            Refuse<InvalidOperationException>(() => live.StartRecording());
            // Explicit 30 Hz contract, independent of the accumulator.
            Require(live.Tick==0 && live.Advance(0)==0 && live.Tick==0 &&
                live.Advance(10_000_000)==300 && live.Tick==300 &&
                live.Advance(21_000_000)==630 && live.Tick==930,
                "Watch confused elapsed microseconds, tick duration and absolute position.");
            var match = RecordedMatch.Decode(capture.Capture().Encode());
            Require(match.SourceVersion == RecordedMatch.FileVersion &&
                match.CheckpointCount > 1 && match.InputCount > 0,
                "Missing recorded AI history");
            var player = new RidgeWatch(match);
            Require(player.Playback && player.PlaybackPaused && !player.Finished && player.CanWatchAll &&
                !player.CanPractice && player.StartTick == 0 && player.Tick == 0 && player.Applied == match.Position(0) &&
                player.EndTick == live.Tick && player.Advance(long.MaxValue) == 0, "Playback opening");
            Refuse<InvalidOperationException>(() => player.StartRecording());
            Refuse<ArgumentOutOfRangeException>(() => player.Advance(-1));
            Refuse<ArgumentOutOfRangeException>(() => player.Seek(-1));
            Refuse<ArgumentOutOfRangeException>(() => player.Seek(match.EndTick + 1));
            Refuse<ArgumentOutOfRangeException>(() => player.Seek(0, match.InputCount + 1));

            player.PlaybackPaused = false;
            long credit = 0;
            for (int rate = RidgeWatch.Minimum; rate <= RidgeWatch.Maximum; rate++)
            {
                player.SpeedTenths = rate;
                int before = player.Tick;
                credit += 13789L * rate * Duel.Rate;
                int steps = player.Advance(13789);
                Require(player.Tick == credit / (1_000_000L * RidgeWatch.Scale) && steps == player.Tick - before &&
                    player.Applied == match.Position(player.Tick), $"Lost playback time at rate {rate}");
                player.PlaybackPaused = true;
                Require(player.Advance(long.MaxValue) == 0, "Paused clock advanced");
                player.PlaybackPaused = false;
            }
            player.SpeedTenths = 1;
            player.Seek(30);
            Require(player.CanPractice && player.FirstAtTick == match.Position(30,true) &&
                player.LastAtTick == match.Position(30) && player.LastAtTick == player.Applied, "Practice playhead");
            var tryWest = match.Practice(player.Tick, player.RecordingApplied);
            Require(tryWest.Solo && tryWest.Tick == 30 && tryWest.CanWatch && !player.WatchFixture.Solo,
                "Practice did not isolate the AI observation");
            Require(player.SpeedTenths == RidgeWatch.Minimum && player.Advance(33333) == 0 &&
                player.Advance(1) == 1, "Seek retained fractional time or changed playback mode");
            player.SpeedTenths = 100;
            Require(player.SpeedTenths == RidgeWatch.Maximum && player.Advance(long.MaxValue) == match.EndTick - 31 &&
                player.Finished && player.PlaybackPaused && player.Applied == match.InputCount &&
                player.WatchFixture.SaveState().SequenceEqual(live.WatchFixture.SaveState()), "Playback drifted from live Watch");
            foreach (int seat in new[] { 0, 1 })
                Require(SeatPacket(player.Observe(seat)).SequenceEqual(SeatPacket(live.Observe(seat))), "Report drift");
            var all = player.Display(RidgeWatch.All);
            Require(all.IsAllSeatsObserver && all.Units.Any(u => u.Seat == 0) && all.Units.Any(u => u.Seat == 1),
                "Missing local field");
            Refuse<InvalidDataException>(() => SeatPacket(all));
            player.Seek(12);
            player.SingleStep();
            Require(player.Tick == 13 && player.PlaybackPaused && !player.Finished && live.Tick == match.EndTick &&
                match.FinalFingerprint == capture.Capture().FinalFingerprint, "Playback modified live match");
            LiveWatchIssueChecks(live, capture, match);
            Require(live.Tick > player.EndTick && player.Tick == 13, "Live continuation modified replay");
            capture.Dispose();
            Require(!live.PauseForIssue(capture) && !live.PlaybackPaused, "Detached live recorder held the clock");
            Refuse<InvalidOperationException>(() => live.StartRecording());

            // A long frame must validate the earlier fingerprints even when
            // a subsequent checkpoint is available. Leave the archive intact.
            var marks = match.Marks.ToArray();
            var point = marks[1];
            marks[1] = new MatchMark(point.Tick, point.Applied, new byte[point.Hash.Length], point.State);
            var altered = new RecordedMatch(match.Inputs, marks, match.SnapshotEvery, match.FingerprintEvery, match.Seed);
            var verify = new RidgeWatch(altered) { PlaybackPaused = false };
            Refuse<InvalidDataException>(() => verify.Advance(long.MaxValue));
            Require(verify.ReplayPosition == (point.Tick, point.Applied) && point.Tick < match.EndTick,
                "Skipped first divergent fingerprint");
            Refuse<InvalidDataException>(() => _ = verify.Tick);
            Refuse<InvalidDataException>(() => verify.Display(RidgeWatch.All));
            Refuse<InvalidDataException>(() => verify.Observe(0));
            verify.Seek(match.StartTick);
            Require(verify.Tick == match.StartTick && verify.Display(RidgeWatch.All).Tick == match.StartTick,
                "Failed to restore a verified view");
            Refuse<InvalidDataException>(() => verify.Advance(long.MaxValue));
            Require(verify.ReplayPosition == (point.Tick, point.Applied), "Retry skipped the first divergence");

            // Seat-only clips cannot synthesize the missing audience stream.
            var solo = DeployedMatch(solo:true);
            Advance(solo, 7);
            using var record = solo.Record(3, 1);
            var empty = new RidgeWatch(record.Capture());
            empty.PlaybackPaused = false;
            empty.SingleStep();
            Require(empty.StartTick == 7 && empty.Finished && empty.PlaybackPaused && empty.Advance(100000) == 0,
                "Empty clip");
            Advance(solo, 6);
            var quiet = new RidgeWatch(record.Capture());
            CheckWatchAudiences(quiet,solo.SeatCount,false);
            Refuse<InvalidOperationException>(() => quiet.Display(RidgeWatch.All));
            Refuse<ArgumentOutOfRangeException>(() => quiet.Observe(2));
            quiet.PlaybackPaused = false;
            Require(!quiet.CanWatchAll && quiet.Advance(1_000_000) == 6 && quiet.Finished && quiet.Applied == 0 &&
                quiet.Tick == 13 && quiet.WatchFixture.SaveState().SequenceEqual(solo.SaveState()), "Orderless clip");
            foreach (int seat in new[] { 0, 1 })
            {
                var bank = quiet.Display(seat);
                var expected = solo.View(seat);
                Require(!bank.IsAllSeatsObserver && bank.Seat == seat && bank.Own == expected.Own &&
                    bank.Units.Select(u => u.Id).SequenceEqual(expected.Units.Select(u => u.Id)), $"Seat-only report {seat}");
            }

            // The AI bank is local only. Solo transport accepts the human seat.
            Require(SeatPacket(quiet.Observe(0)).SequenceEqual(SeatPacket(solo.View(0))), "Solo playback packet");
            Refuse<InvalidDataException>(() => SeatPacket(quiet.Observe(1)));
            Order(solo, 0, Maneuver.Pause, 1);
            int held = record.InputCount;
            solo.Step();
            Order(solo, 0, Maneuver.Step, 0);
            solo.Step();
            Order(solo, 0, Maneuver.Pause, 0);
            int prior = record.InputCount;
            Order(solo, 0, Maneuver.Concede, 0);
            var archive = RecordedMatch.Decode(record.Capture().Encode());
            var replay = new RidgeWatch(archive);
            replay.Seek(13, held);
            Require(replay.Observe(0).Paused && replay.Applied == held && replay.Tick == 13 &&
                replay.CanPractice && replay.FirstAtTick < replay.Applied && replay.LastAtTick > replay.Applied,
                "Paused prefix");
            replay.PlaybackPaused = false;
            Require(replay.Advance(33334) == 1 && replay.Tick == 14 && replay.Winner == 1 &&
                replay.Finished && replay.PlaybackPaused, "Held step or terminal command lost");
            replay.Seek(14, prior);
            Require(!replay.Finished && replay.CanPractice && replay.Winner < 0 && !replay.Observe(0).Paused, "Terminal rewind");
            replay.SingleStep();
            Require(replay.Tick == 14 && replay.Winner == 1 && replay.Finished && !replay.CanPractice, "Last same-tick operation");
            replay.Seek(13, 0);
            Require(!replay.Observe(0).Paused && replay.Winner < 0 && !replay.Finished, "Earlier controls leaked");
            replay.Seek(13);
            Require(replay.Applied == archive.Position(13) && replay.Observe(0).Paused, "Whole tick scrub");
            replay.SingleStep();
            Require(replay.Finished && replay.PlaybackPaused &&
                replay.WatchFixture.SaveState().SequenceEqual(solo.SaveState()), "Terminal step diverged");
            var terminal = new RidgeWatch(archive.Window(14, 14, prior));
            Require(terminal.Finished && terminal.Winner == 1, "Command-only clip opening");
            terminal.Seek(14, 0);
            terminal.PlaybackPaused = false;
            Require(terminal.Advance(33334) == 0 && terminal.Finished && terminal.Winner == 1 && terminal.Applied == 1,
                "Lost command-only clip");
            record.Staged();
            Refuse<InvalidDataException>(() => new RidgeWatch(record.Capture()));
            Scenario.ObserveOutcome("seat-only-clip-and-pending-terminal",new {
                ClipStart = quiet.StartTick, ClipEnd = quiet.EndTick, quiet.CanWatchAll,
                Held = held, Prior = prior, TerminalTick = terminal.Tick, terminal.Winner, terminal.Applied
            });
            Console.WriteLine("PASS Watch v2 AI clock, controls, live isolation, bank-only clips, terminal rewind and fixture rejection");
            ReplayWatchCues();
            LivePublicationChecks();
            LiveSuccessorChecks();
            Scenario.Isolated(InterruptedWatchChecks);
        }

        private static (RidgeWatch Live,RidgeWatch Reference) MatchedWatchOpening()
        {
            // A survey fixes public geography. Realize its private deposits
            // once so both independent matches start from the same position.
            var map=RidgeMap.Generate(68231).WithPrivateDeposits();
            var live=new RidgeWatch(Side.FarShore,RidgeConfig.Standard,map,7);
            var reference=new RidgeWatch(Side.FarShore,RidgeConfig.Standard,map,7);
            Require(!ReferenceEquals(live.WatchFixture,reference.WatchFixture) &&
                MatchRecording.Fingerprint(live.WatchFixture).AsSpan()
                    .SequenceEqual(MatchRecording.Fingerprint(reference.WatchFixture)),
                "Matched Watch fixtures must own separate games with identical opening state.");
            return (live,reference);
        }

        private static void LiveSuccessorChecks()
        {
            var (live,scalar)=MatchedWatchOpening();
            live.StampTicksPerStep=System.Diagnostics.Stopwatch.Frequency;
            using var journal=live.StartRecording();
            using var baseline=scalar.StartRecording();
            const long first=(1_000_000L+Duel.Rate-1)/Duel.Rate;
            const int ticks=3;
            const long grant=(ticks*1_000_000L+Duel.Rate-1)/Duel.Rate;
            Require(live.Advance(first)==1 && scalar.Advance(first)==1 && scalar.Advance(grant)==ticks,
                "Watch successor opening");
            int opening=live.Tick;
            live.Display(0);
            Require(live.PollLive(grant)==0,"Live grant collected before polling");
            var owed=live.LiveBacklog;
            // No poll between the two steps. A serial producer stops at one.
            // An unbounded producer runs the third before the desk retires a cut.
            var joined=live.CaptureAfterBatch(journal);
            Require(joined.EndTick==opening+2 && live.Tick==opening && live.History.End.Tick==opening &&
                live.LiveBacklog==owed,"Watch failed to prepare exactly one successor");
            live.SpeedTenths=scalar.SpeedTenths=RidgeWatch.Maximum;
            Require(live.PauseForIssue(journal) && live.PollLive(long.MaxValue)==0 &&
                live.LiveBacklog==owed && live.Tick==opening,"Paused Watch spent a queued grant");
            live.ResumeAfterIssue();
            try
            {
                Require(live.PollLive(1)==1 && live.Tick==opening+1 && live.ProducerReportBytes>0 &&
                    live.Display(0).Tick==opening+1 && live.DisplayedWorld.Materialized==1,
                    "Watch bypassed the offered report");
            }
            finally { live.DrainLive(); }
            var prefix=live.History;
            var held=live.Observe(1);
            var bytes=SeatPacket(held);
            Require(live.WatchFixture.Tick==opening+ticks && prefix.End.Tick==opening+1 &&
                live.PollLive(0)==0 && live.ProducerReportBytes==-1 && live.Tick==opening+1,
                "Delayed Watch stalled, overspent or replayed a sample");
            Require(live.PollLive(1)==1 && live.Tick==opening+2 && live.ProducerReportBytes>0 &&
                live.Display(1).Tick==opening+2 && live.PollLive(1)==1 && live.Tick==opening+ticks &&
                live.ProducerReportBytes>0 && scalar.Advance(ticks)==0 &&
                live.LiveBacklog==scalar.LiveBacklog && !live.LiveBacklog.Pending &&
                journal.Capture().Encode().SequenceEqual(baseline.Capture().Encode()),
                "Successors lost a cut, changed rates or advanced beyond paid ticks");
            journal.Dispose();
            Require(bytes.SequenceEqual(SeatPacket(held)) &&
                bytes.SequenceEqual(SeatPacket(prefix.Open(prefix.End).Observe(1))),
                "Late private reader lost the unselected seat or crossed a history cut");
            Console.WriteLine("PASS Watch bounded successor, delayed private history, paused credit and ordered reports");
        }

        private static void InterruptedWatchChecks()
        {
            InterruptedWatch(new RidgeWatch(Side.FarShore, RidgeConfig.Standard, RidgeMap.Generate(68231), 7),RidgeWatch.MaxGap);
            InterruptedSuccessor(false);
            InterruptedSuccessor(true);
        }

        private static void InterruptedSuccessor(bool pollDuringStep)
        {
            var live=new RidgeWatch(Side.FarShore,RidgeConfig.Standard,RidgeMap.Generate(68231),7);
            live.StampTicksPerStep=System.Diagnostics.Stopwatch.Frequency;
            var match=live.WatchFixture;
            using var journal=match.Record(1,1,watch:true);
            using var entered=new ManualResetEventSlim();
            using var resume=new ManualResetEventSlim(!pollDuringStep);
            var timeout=TimeSpan.FromSeconds(15);
            void Interrupt(RidgePhase phase)
            {
                if(phase!=RidgePhase.Travel || match.Tick!=2) return;
                entered.Set();
                Require(resume.Wait(timeout),"Watch poll waited on an unpublished successor");
                throw new InvalidDataException("Injected Watch successor interruption");
            }
            void CollectFirst()
            {
                Require(live.PollLive(1)==1 && live.Tick==1 && live.History.End.Tick==1 &&
                    live.Display(1).Tick==1 && live.LiveBacklog.Pending,
                    "Interrupted successor concealed the preceding report");
            }
            match.PhaseChanged+=Interrupt;
            try
            {
                Require(live.PollLive(RidgeWatch.MaxGap)==0 && entered.Wait(timeout),
                    "Successor never entered without a poll");
                if(pollDuringStep) CollectFirst();
            }
            finally
            {
                resume.Set();
                try { RejectRecording(live.DrainLive,"unreported successor exception"); }
                finally { match.PhaseChanged-=Interrupt; }
            }
            var held=live.CaptureAfterBatch(journal,recover:true);
            if(!pollDuringStep) CollectFirst();
            var first=live.History;
            var next=first.Export().Fork(1);
            next.ThinkControllers(watch:true);
            var authority=journal.LastValid();
            authority.Verify();
            Require(authority.EndTick==1 && authority.InputCount>first.End.Applied &&
                authority.Fork(1).SaveState().SequenceEqual(next.SaveState()),
                "Authority lost completed decisions waiting for the next publication");
            RejectRecording(()=>live.PollLive(1),"lost successor exception");
            RejectRecording(()=>live.CaptureAfterBatch(journal),"certified a failed successor");
            var recovered=live.CaptureAfterBatch(journal,recover:true);
            recovered.Verify();
            Require(live.Tick==1 && first==live.History && recovered.EndTick==1 &&
                recovered.InputCount==first.End.Applied && recovered.FinalFingerprint==first.Export().FinalFingerprint &&
                held.InputCount==first.End.Applied && held.EndTick==1 && held.FinalFingerprint==recovered.FinalFingerprint,
                "Recovery crossed the last complete publication");
        }

        private static void InterruptedWatch(RidgeWatch live,long elapsedMicros)
        {
            // Recovery can race the next write even if the player never
            // polls again. A good batch belongs in a diagnostic history.
            using var journal = live.StartRecording();
            live.SpeedTenths = RidgeWatch.Maximum;
            live.StampTicksPerStep = 0; // A cheap grant completes together, before fault injection.
            live.PollLive(elapsedMicros);
            var good = live.CaptureAfterBatch(journal, recover:true);
            good.Verify();
            int due = (int)(elapsedMicros * live.SpeedTenths * Duel.Rate / (1_000_000L * RidgeWatch.Scale));
            Require(due > 0 && good.EndTick == due && live.PollLive(1) == due &&
                !live.LiveBacklog.Pending && live.Applied == good.InputCount,
                "Recovery did not join the unfinished Watch batch");
            void Interrupt(RidgePhase phase)
            {
                if (phase == RidgePhase.Travel) throw new InvalidDataException("Injected Watch interruption");
            }
            var match = live.WatchFixture;
            match.PhaseChanged += Interrupt;
            var held = live.Observe(live.SeatCount-1);
            var packet = SeatPacket(held);
            try
            {
                live.PollLive(RidgeWatch.MaxGap);
                RejectRecording(live.DrainLive, "unreported worker exception");
                RejectRecording(() => live.PollLive(1), "unreported polling exception");
                CheckWatchAudiences(live,match.SeatCount,true);
                Require(held.Tick==good.EndTick && packet.SequenceEqual(SeatPacket(held)) &&
                    packet.SequenceEqual(SeatPacket(live.Observe(held.Seat))),
                    "Worker failure replaced or mutated a completed Watch generation");
                var saved = live.CaptureAfterBatch(journal, recover:true);
                saved.Verify();
                Require(saved.EndTick == good.EndTick && saved.InputCount == good.InputCount &&
                    saved.FinalFingerprint == good.FinalFingerprint,
                    "Recovery lost a completed Watch batch or certified a partial tick");
            }
            finally { match.PhaseChanged -= Interrupt; }
            Console.WriteLine("PASS Watch failure keeps completed history and rejects a partial worker step");
        }

        private static void LivePublicationChecks()
        {
            var (live,reference)=MatchedWatchOpening();
            // Deliberately overshoot the budget on every tick. Advance must
            // stay synchronous even under that same worker clock.
            reference.StampTicksPerStep = live.StampTicksPerStep = System.Diagnostics.Stopwatch.Frequency;
            using var baseline = reference.StartRecording();
            using var capture = live.StartRecording();
            const long first = (1_000_000 + Duel.Rate - 1) / Duel.Rate;
            Require(reference.Advance(first) == 1 && live.Advance(first) == 1, "Watch opening grant");
            int tick = live.Tick, recordingApplied = live.RecordingApplied;
            long applied = live.Applied;
            bool refused = false;
            try { live.CaptureAfterBatch(baseline, recover:true); }
            catch (InvalidOperationException) { refused = true; }
            Require(refused, "Watch captured another match's history");
            var expected = baseline.Capture();
            var west = SeatPacket(reference.Observe(0));
            var east = SeatPacket(reference.Observe(1));
            // Cold-decode each seat once, then use its own ordered wire
            // receiver. Each held report still has to match all reference
            // bytes. Rebuilding the survey on every poll can time out Hold.
            var westStream = new SeatReceiver();
            var eastStream = new SeatReceiver();
            var retained = live.Observe(0);
            var match = live.WatchFixture;
            using var entered = new ManualResetEventSlim();
            using var resume = new ManualResetEventSlim();
            var timeout = TimeSpan.FromSeconds(15);
            int owner = Environment.CurrentManagedThreadId;
            void Hold(RidgePhase phase)
            {
                if (phase != RidgePhase.Clock) return;
                Require(owner != Environment.CurrentManagedThreadId, "Watch ran the batch on the desk");
                entered.Set();
                Require(resume.Wait(timeout), "Watch worker never released");
            }
            // Switch lenses, change speed and pin an issue while live inputs
            // are already changing. A hold cannot borrow the next generation.
            const int grant = 100_000, slices = 5, slice = 10_000;
            match.PhaseChanged += Hold;
            try
            {
                live.SpeedTenths = reference.SpeedTenths = RidgeWatch.Maximum;
                Require(live.PollLive(grant) == 0 && entered.Wait(timeout), "Watch worker never entered");
                var cut=live.History;
                var history=cut.Open(live.Position);
                Require(history.Tick==tick && history.Applied==recordingApplied && history.Applied==applied,
                    $"Held history returned tick {history.Tick}, local input {history.Applied}; " +
                    $"expected tick {tick}, local input {recordingApplied}, absolute input {applied}. " +
                    $"Published end is {cut.End.Tick}/{cut.End.Applied}.");
                bool RejectFuture()
                {
                    try { history.Seek(tick+1); return false; }
                    catch(ArgumentOutOfRangeException) { return true; }
                }
                var restored=SeatPacket(history.Observe(0));
                bool refusedFuture=RejectFuture();
                if (!restored.AsSpan().SequenceEqual(west))
                {
                    int offset=0;
                    int shared=Math.Min(restored.Length,west.Length);
                    while (offset<shared && restored[offset]==west[offset]) offset++;
                    Require(false,$"Held history changed the authorized seat packet at byte {offset} " +
                        $"({restored.Length} restored bytes, {west.Length} expected, future refused={refusedFuture}).");
                }
                Require(refusedFuture,"Held history accepted an unpublished tick.");
                CheckWatchAudiences(live,reference.SeatCount,true);
                live.SpeedTenths = RidgeWatch.Minimum;
                for (int i = 0; i < slices; i++)
                {
                    Require(live.PollLive(slice) == 0 && live.Tick == tick && live.Applied == applied &&
                        live.Display(RidgeWatch.All).Tick == tick &&
                        west.SequenceEqual(westStream.ReadSnapshot(live.Observe(0))) &&
                        east.SequenceEqual(eastStream.ReadSnapshot(live.Observe(1))) &&
                        live.Display(i % 2).Tick == tick, "Watch exposed an unpublished tick");
                }
                Require(live.PauseForIssue(capture), "Watch hold during a live batch");
            }
            finally
            {
                resume.Set();
                live.DrainLive();
                match.PhaseChanged -= Hold;
            }
            Require(live.PollLive(long.MaxValue) == 0 && live.Tick == tick && live.Applied == applied &&
                match.Tick == tick + 1 && live.LiveBacklog.Pending, "Watch hold moved the desk or lost its partial grant");
            var temp = Directory.CreateTempSubdirectory("crossing-watch-publication-");
            try
            {
                string home = PhysicalFolder(temp);
                var local = new MatchLibrary(Path.Combine(home, "library"));
                string id = live.CaptureIssue(local, 0, tick, applied).GetAwaiter().GetResult() ??
                    throw new InvalidOperationException("Watch refused held publication");
                var note = new MatchIssue(live.Display(0), 0, Array.Empty<int>(), 0, IssueTest.None, recordingApplied);
                local.FinishIssue(id, note, item => JsonSerializer.Serialize(item,
                    new JsonSerializerOptions { IncludeFields=true, IgnoreReadOnlyProperties=true }));
                var saved = RecordedMatch.Decode(File.ReadAllBytes(Path.Combine(home, MatchLibrary.IssueFolder, id, "match.rcm")));
                saved.Verify();
                Require(saved.EndTick == tick && saved.InputCount == recordingApplied &&
                    saved.FinalFingerprint == expected.FinalFingerprint, "Watch issue included future actions");
            }
            finally { temp.Delete(true); }
            live.ResumeAfterIssue();
            Require(live.PollLive(0) == 0 && live.Tick == tick, "Watch charged time returning from an issue");
            int fast = reference.Advance(grant);
            reference.SpeedTenths = RidgeWatch.Minimum;
            int slow = reference.Advance(slices * slice);
            Require(fast > 1 && slow > 0 && live.LiveBacklog.Credit ==
                reference.LiveBacklog.Credit + (fast + slow) * (1_000_000L * RidgeWatch.Scale),
                "A hold dropped, charged or repriced an outstanding Watch grant");
            for (int remaining = fast + slow; remaining > 0; --remaining)
            {
                live.DrainLive();
                Require(reference.Advance(1) == 0 && live.PollLive(1) == 1 &&
                    live.Tick == reference.Tick - remaining + 1 && live.LiveBacklog ==
                        (reference.LiveBacklog.Credit + (remaining - 1) * (1_000_000L * RidgeWatch.Scale),remaining > 1),
                    "Long tick did not yield with the exact remaining credit");
            }
            Require(live.Applied == reference.Applied && live.Tick == reference.Tick &&
                west.SequenceEqual(SeatPacket(retained)) &&
                baseline.Capture().Encode().SequenceEqual(capture.Capture().Encode()), "Watch lost credit or changed history");
            capture.Dispose();
            Require(!live.CanCaptureLiveIssue(capture) && !live.PauseForIssue(capture),
                "Detached Watch recorder retained access");
            Console.WriteLine("PASS Live Watch held batch, seat publication, exact issue cursor, speed credit and detach");
        }

        private static void LiveWatchIssueChecks(RidgeWatch live, MatchRecording capture, RecordedMatch match)
        {
            var temp = Directory.CreateTempSubdirectory("crossing-live-issues-");
            try
            {
                string home = PhysicalFolder(temp);
                var local = new MatchLibrary(Path.Combine(home, "library"));
                int tick = live.Tick, recordingApplied = live.RecordingApplied;
                long applied = live.Applied;
                var replay = new RidgeWatch(match);
                replay.Seek(tick, applied);
                replay.ResumeAfterIssue();
                Require(replay.PlaybackPaused && !replay.PauseForIssue(capture) &&
                    !live.PauseForIssue(null) && !live.PlaybackPaused &&
                    live.CaptureIssue(local, 0, tick, applied).Result == null, "Unowned or moving cursor admitted");
                Require(live.PauseForIssue(capture) && !live.PauseForIssue(capture) && live.PlaybackPaused &&
                    live.Advance(long.MaxValue) == 0 && !live.WatchFixture.Paused &&
                    live.Tick == tick && live.Applied == applied, "Live issue moved the clock or changed the game");
                Require(live.CaptureIssue(local, 2, tick, applied).Result == null &&
                    live.CaptureIssue(local, 0, tick - 1, applied).Result == null &&
                    live.CaptureIssue(local, 1, tick, applied - 1).Result == null,
                    "Live issue admitted a foreign viewer or stale cursor");
                var all = live.Display(RidgeWatch.All);
                RejectRecording(() => new MatchIssue(all, RidgeWatch.All, Array.Empty<int>(), 0, IssueTest.Position, recordingApplied),
                    "full-map issue test");
                var saves = new[] { RidgeWatch.All, 0, 1 }.Select(viewer =>
                {
                    var report = live.Display(viewer);
                    var note = new MatchIssue(report, viewer, Array.Empty<int>(), 0,
                        viewer == 1 ? IssueTest.Position : IssueTest.None, recordingApplied);
                    return (note, report, request:live.CaptureIssue(local, viewer, tick, applied));
                }).ToArray();
                live.ResumeAfterIssue();
                Require(!live.PlaybackPaused && live.Advance(100000) == Duel.Rate / 10 &&
                    live.CanCaptureLiveIssue(capture), "Live issue lost the recorder or accrued paused time");
                foreach (var (note, report, request) in saves)
                {
                    string id = request.GetAwaiter().GetResult() ??
                        throw new InvalidOperationException("Recorded live Watch issue refused at the displayed cursor");
                    local.FinishIssue(id, note, item => JsonSerializer.Serialize(item,
                        new JsonSerializerOptions { IncludeFields=true, IgnoreReadOnlyProperties=true }));
                    string folder = Path.Combine(home, MatchLibrary.IssueFolder, id);
                    var bytes = File.ReadAllBytes(Path.Combine(folder, "match.rcm"));
                    var saved = RecordedMatch.Decode(bytes);
                    saved.Verify();
                    Require(bytes.SequenceEqual(match.Encode()) && note.replay && !note.paused && note.tick == tick &&
                        note.applied == recordingApplied && note.commands.Length == 0 && note.admin.Length == 0 &&
                        note.contacts.Select(c => c.id).SequenceEqual(report.Units.Select(u => u.Id)),
                        "Live issue changed its recording, captured the future or mixed reports");
                    string steps = Path.Combine(folder, "steps.json");
                    if (note.Test == IssueTest.None) Require(!File.Exists(steps), "Unexpected live Watch scenario");
                    else ScenarioScript.Run(File.ReadAllText(steps), saved).Verify();
                }
                Require(!Directory.Exists(local.Folder), "Unfinished observer match leaked into the library");
                Console.WriteLine("PASS private live Watch exports, audience and both seats, stale cursor, clock and archive isolation");
            }
            finally { temp.Delete(true); }
        }

        // Save and Watch consume the same unmodified, legally played tape.
        private static (RecordedMatch Tape,int Launch,Duel Played) RecordedGuardVolley(Action<Duel>? onLaunch=null)
        {
            int launch=-1;
            Duel? live=null;
            var tape=LegalGuardTransit(current=>{
                live=current;
                if(launch>=0) return;
                var view=current.View(0);
                if(view.Events.Any(e=>e.Tick==current.Tick && e.Phase==RidgeEventPhase.Launch &&
                    view.ReportedContact(e.Source)?.Kind==Hull.Patrol))
                {
                    launch=current.Tick;
                    onLaunch?.Invoke(current);
                }
            });
            Require(live!=null && launch>tape.StartTick && launch<tape.EndTick,
                "Guard tape needs a launch and later flight");
            return (tape,launch,live!);
        }

        private static void ReplayWatchCues()
        {
            int[] perspectives={RidgeWatch.All,0,1};
            DuelView[]? atLaunch=null;
            var (tape,first,game)=RecordedGuardVolley(live=>atLaunch=perspectives.Select(live.WatchReport).ToArray());
            Require(atLaunch!=null && game.Tick==tape.EndTick && game.Tick-first<=Duel.Rate,
                "Guard cues missing from the live recorded window");
            var endSerials=new long[perspectives.Length];
            var watch = new RidgeWatch(tape);
            for(int i=0;i<perspectives.Length;i++)
            {
                int pov=perspectives[i];
                var launched=atLaunch![i];
                var finished=game.WatchReport(pov);
                long cut=launched.EventSerial;
                Require(cut>0 && launched.Events.Any(e=>e.Tick==first && e.Phase==RidgeEventPhase.Launch) &&
                    finished.EventSerial>cut && finished.Events.Any(e=>e.Tick>first && e.Serial>cut),
                    $"Missing live launch or subsequent cue for {pov}");

                watch.Seek(first);
                var sought=watch.Display(pov);
                Require(sought.EventSerial==cut && sought.EffectsThrough==cut, "Stale seek cues");
                watch.Seek(first - 1);
                watch.SingleStep();
                var fresh = watch.Display(pov);
                Require(fresh.EffectsThrough==0 && fresh.EventSerial==cut && fresh.Events.SequenceEqual(launched.Events),
                    $"Lost first volley after rewind for {pov}");
                int other = pov == 1 ? RidgeWatch.All : pov + 1;
                watch.Display(other);
                Require(watch.Display(pov).EffectsThrough == cut, "Perspective replayed old effects");
                watch.Observe(other);
                watch.PlaybackPaused = false;
                watch.Advance(1_000_000);
                var end = watch.Display(pov);
                Require(watch.Finished && end.EffectsThrough==cut && end.EventSerial==finished.EventSerial &&
                    end.Events.SequenceEqual(finished.Events), $"Subsequent replay cue lost for {pov}");
                endSerials[i]=finished.EventSerial;
            }
            Scenario.ObserveOutcome("ReplayWatchCues",new {
                Launch = first, tape.StartTick, tape.EndTick, tape.InputCount,
                Perspectives = perspectives, LaunchSerials = atLaunch!.Select(view=>view.EventSerial).ToArray(),
                EndSerials = endSerials
            });
            Console.WriteLine($"PASS Watch launch at {first} and later cues through {game.Tick} across all three perspectives");
        }
    }
}
