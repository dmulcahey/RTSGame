#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Crossing
{
    public sealed partial class Duel
    {
        private sealed partial class SurveyMemory
        {
            internal int Attempts,Failures;
            internal bool Retired => draft==null && Collect==null;
            partial void Painted()
            {
                Attempts++;
                if(Failures==0) return;
                Failures--;
                draft=Array.Empty<uint>();
                throw new InvalidOperationException("Injected seat survey failure");
            }
        }

        internal void SurveyFault(int seat,int failures) => sightings![seat]!.Survey.Failures=failures;
        internal int SurveyAttempts(int seat)
        {
            var survey=sightings![seat]!.Survey;
            if(!survey.Retired) throw new Exception("Retained a failed or joined survey");
            return survey.Attempts;
        }

        // The check reads the same pending boundary as the next command.
        internal bool HasSightGap(int seat) => sightings?[seat]?.Pending(this)==true;
    }

    public static partial class DuelChecks
    {
        internal sealed record HarvestSightSurveyInputs(int Tick,int Actors);
        internal sealed record HarvestSightGatherInputs(bool Fog,int Tick);
        private const int HarvestSightSeed=68231;

        internal static (Duel Game,HarvestSightSurveyInputs Inputs) AuthorHarvestSightSurvey()
        {
            var people=MatchFixtures.People(RidgeCapacity.Participants,teamSize:2);
            var ally=people[1];
            people[1]=new RidgeParticipant(ally.Id,ally.Team,ally.Faction,ally.Controller,sight:1<<0);
            var roster=new RidgeRoster(people);
            var survey=Scenario.Situation.Proposals(RidgeMap.Reference.ForRoster(roster));
            var game=new Duel(new RidgeDeployment(roster,survey,MatchFixtures.Rules(roster.Count)));
            game.CandidateKernel=new RidgeCandidateKernel(null,false,false);
            Scenario.Record(game);
            CommitRoster(game);
            game.StageSensorReserve();
            game.PrepareKnowledge();
            return (game,new HarvestSightSurveyInputs(game.Tick,game.ActorMembership.Field));
        }

        internal static bool AtHarvestSightSurveyCut(Duel game,HarvestSightSurveyInputs inputs) =>
            game.StagedSource && game.AllActiveSeatsReady && game.SeatCount==RidgeCapacity.Participants &&
            game.Tick==1 && game.Tick==inputs.Tick && game.ActorMembership.Field==inputs.Actors &&
            inputs.Actors>Duel.IndexedRoster && game.CheckpointTerrain.HasPrivateDeposits &&
            game.CanSeeThrough(1,0) && !game.CanSeeThrough(0,1);

        private static void SurveySeatChecks()
        {
            const string id="harvest-sight-survey";
            var (source,inputs)=Scenario.Situation.Load<HarvestSightSurveyInputs>(id,startGameplay:false,compareRecording:false);
            // The deliberately failed paint never enters the opening journal.
            // Give both the native owner and the serial oracle private state.
            var opening=source.Recording!.Capture().Timeline;
            var state=source.SaveState();
            var knowledge=source.CaptureKnowledge();
            Duel Open(bool serial)
            {
                var game=opening.Open(opening.End,source.CheckpointTerrain).VerifiedGame;
                game.CandidateKernel=new RidgeCandidateKernel(null,serial,false);
                game.RestoreKnowledge(knowledge);
                game.PrepareKnowledge();
                return game;
            }
            var live=Open(false);
            var direct=Open(true);
            Require(state.SequenceEqual(live.SaveState()) && state.SequenceEqual(direct.SaveState()) &&
                live.ResourceFixtureMap.SameDeposits(direct.ResourceFixtureMap),
                "Seat survey oracle received different authority or private deposits");
            var initial=live.CaptureKnowledge();
            var held=Enumerable.Range(0,live.SeatCount).Select(seat=>live.View(seat).Exploration!).ToArray();
            var before=Enumerable.Range(0,direct.SeatCount).Select(seat=>direct.View(seat).Exploration!).ToArray();
            var allocator=new Duel.GridAllocator();
            bool advanced=false;
            var lease=live.OwnActorColumns(allocator);
            Scenario.Situation.CompareDirect(id,inputs,direct,"serial-survey",() =>
            {
                using var serialBytes=new MemoryStream();
                using var serialEvidence=new BinaryWriter(serialBytes);
                using(lease)
                    Scenario.Situation.CompareDirect(id,inputs,live,"native-fault-and-rewind",() =>
                    {
                        using var nativeBytes=new MemoryStream();
                        using var nativeEvidence=new BinaryWriter(nativeBytes);
                        Exercise(nativeEvidence,serialEvidence);
                        return (nativeBytes.ToArray(),0);
                    },validEndReport:true);
                return (serialBytes.ToArray(),0);
            },validEndReport:true);
            Require(advanced && (lease.WrittenLists&Duel.ColumnUse.Knowledge)!=0,
                "Dense survey failed to explore new cells through native storage");
            Require(allocator.Live==0 && held[0].SameCoverage(before[0]),"Survey retained a native lease");

            void Exercise(BinaryWriter nativeEvidence,BinaryWriter serialEvidence)
            {
                int shift=-RidgeExploration.Cell;
                foreach(int faults in new[]{0,1,0,2})
                {
                    shift=-shift;
                    int attempts=live.SurveyAttempts(0);
                    live.SurveyFault(0,faults);
                    bool failed=false;
                    try
                    {
                        using var control=RidgePreparation.Control(live.SeatCount,reverse:shift>0);
                        live.KnowledgePose(0,shift,0);
                    }
                    catch(InvalidOperationException e) when(e.Message=="Injected seat survey failure")
                    {
                        failed=true;
                    }
                    Require(failed==(faults==2) && live.SurveyAttempts(0)==attempts+(faults==0 ? 1 : 2),
                        "Wrong survey retry count or incomplete retirement");
                    nativeEvidence.Write(faults);
                    nativeEvidence.Write(failed);
                    nativeEvidence.Write(live.SurveyAttempts(0)-attempts);
                    // Failure of both attempts must force a full recovery.
                    live.PrepareKnowledge();
                    direct.KnowledgePose(0,shift,0);
                    live.CheckKnowledgeRows();
                    Require(direct.SurveyAttempts(0)==0,
                        "Missing seat painting, discarded retry or serial oracle");
                    for(int seat=0;seat<live.SeatCount;seat++)
                    {
                        var a=live.View(seat);
                        var b=direct.View(seat);
                        var nativePacket=ObservationBytes(a);
                        var serialPacket=ObservationBytes(b);
                        Require(live.SurveyAttempts(seat)>0 && held[seat].SameCoverage(before[seat]) &&
                            a.Exploration!.SameCoverage(b.Exploration) &&
                            a.Exploration.Buildings.ToArray().SequenceEqual(b.Exploration!.Buildings.ToArray()) &&
                            nativePacket.SequenceEqual(serialPacket),
                            $"Survey changed private history or coverage for seat {seat}");
                        nativeEvidence.Write(nativePacket.Length);
                        nativeEvidence.Write(nativePacket);
                        serialEvidence.Write(serialPacket.Length);
                        serialEvidence.Write(serialPacket);
                        advanced|=!held[seat].SameCoverage(a.Exploration);
                    }
                }
                live.RestoreKnowledge(initial);
                for(int seat=0;seat<live.SeatCount;seat++)
                    Require(held[seat].SameCoverage(live.View(seat).Exploration),"Rewind retained future exploration");
            }
        }

        private static RidgeConfig HarvestSightGatherRules(bool fog) => CapacityRules(("fog",fog ? 1 : 0));

        internal static (Duel Game,HarvestSightGatherInputs Inputs) AuthorHarvestSightGather(bool fog)
        {
            var survey=Scenario.Situation.Proposals(RidgeMap.Generate(HarvestSightSeed));
            var game=CapacityGame(HarvestSightGatherRules(fog),solo:false,survey:survey);
            Scenario.Record(game,seed:HarvestSightSeed);
            CapacityStart(game);
            return (game,new HarvestSightGatherInputs(fog,game.Tick));
        }

        internal static bool AtHarvestSightGatherCut(Duel game,HarvestSightGatherInputs inputs) =>
            game.Tick==1 && game.Tick==inputs.Tick && game.SourceSeed==HarvestSightSeed &&
            !game.StagedSource && !game.Solo && game.Participants.Paired && game.AllActiveSeatsReady &&
            game.Config.Equals(HarvestSightGatherRules(inputs.Fog)) && game.CheckpointTerrain.HasPrivateDeposits;

        private static void GatherSightChecks(bool fog)
        {
            var id=fog ? "harvest-sight-fog" : "harvest-sight-open";
            var (observed,inputs)=Scenario.Situation.Load<HarvestSightGatherInputs>(id,startGameplay:false);
            Require(inputs.Fog==fog,"Gather sight cut changed fog");
            // Publication counts belong to the live observer, not the serialized
            // knowledge window. Both arms must enter by the same path.
            var (fast,second)=Scenario.Situation.Load<HarvestSightGatherInputs>(id,startGameplay:false,
                openingTerrain:observed.CheckpointTerrain,compareRecording:false);
            Require(second==inputs && observed.ResourceFixtureMap.SameDeposits(fast.ResourceFixtureMap),
                "Observer control received a different private deposit draw");
            for(int viewer=0;viewer<observed.SeatCount;viewer++)
                Require(observed.KnowledgeUpdates(viewer)==fast.KnowledgeUpdates(viewer),
                    "Gather branches did not start with matching publication counts");
            // Keep an independent cold packet reader in the fog control. Open
            // sight models a local receiver which already verified the survey.
            var preparedSurvey=fog ? null : observed.CheckpointSurvey;
            var fastReaders=Enumerable.Range(0,fast.SeatCount).Select(_=>new SeatReceiver(preparedSurvey)).ToArray();
            var observedReaders=Enumerable.Range(0,observed.SeatCount).Select(_=>new SeatReceiver(preparedSurvey)).ToArray();
            if(preparedSurvey!=null)
                observedReaders[0].RejectWrongSurvey(observed.View(0));
            static byte[][] Packets(Duel game,SeatReceiver[] readers) =>
                readers.Select((reader,seat)=>reader.ReadSnapshot(game.View(seat))).ToArray();
            void Compare(Duel game,byte[] state,byte[][] expected)
            {
                Require(game.SaveState().SequenceEqual(state),"Gather changed authoritative state");
                var actual=Packets(game,fastReaders);
                for(int seat=0;seat<actual.Length;seat++)
                    Require(actual[seat].SequenceEqual(expected[seat]),
                        $"Gather changed contact continuity for seat {seat} with fog {fog}");
            }
            Compare(fast,observed.SaveState(),Packets(observed,observedReaders));
            var commands=new List<(int Seat,Directive Order,bool Accepted)>();
            byte[] stateBefore;
            byte[][] reportsBefore;
            using(Scenario.TimedGameplay(observed,"continuous-reports"))
            {
                for(int seat=0;seat<observed.SeatCount;seat++)
                {
                    var start=observed.View(seat);
                    int node=RidgeLayout.HomeNode(start.HomePad);
                    if(!fog) Require(start.Units.Any(c=>c.Seat!=seat),"Sight test has no opposing contact");
                    int accepted=0;
                    foreach(var actor in start.Units.Where(c=>c.Seat==seat && c.Kind==Hull.Worker))
                    {
                        var order=new Directive(Maneuver.Gather,actor.Id,node,flags:OrderFlags.Direct);
                        bool ok=observed.Apply(seat,order);
                        commands.Add((seat,order,ok));
                        if(ok) ++accepted;
                        for(int viewer=0;viewer<observed.SeatCount;viewer++) observed.View(viewer);
                    }
                    Require(accepted>0,"No gather orders accepted");
                }
                using(Scenario.TimingVerification())
                {
                    stateBefore=observed.SaveState();
                    reportsBefore=Packets(observed,observedReaders);
                }
                long prior=observed.KnowledgeUpdates(0);
                observed.Step();
                for(int viewer=0;viewer<observed.SeatCount;viewer++)
                    Require(observed.KnowledgeUpdates(viewer)==prior+1,
                        "A tick failed to commit exactly once for each continuously observed seat");
            }
            Scenario.Situation.CompareDirect(id,inputs,fast,"omitted-reports",() =>
            {
                Duel.RecordingCheckpoint preStep;
                Duel.KnowledgeSnapshot committed;
                using(Scenario.TimedGameplay(fast,"omitted-reports"))
                {
                    foreach(var (seat,order,accepted) in commands)
                    {
                        Require(fast.Apply(seat,order)==accepted,"Observation changed harvest acceptance");
                        for(int viewer=0;viewer<fast.SeatCount;viewer++)
                            Require(!fast.HasSightGap(viewer),"Worker redirect discarded the committed observer origin");
                    }
                    // Save only committed data. Read the checkpoint's reports
                    // after the real omitted-report branch has finished moving.
                    using(Scenario.TimingVerification())
                    {
                        preStep=fast.CaptureCheckpoint();
                        committed=new Duel.KnowledgeSnapshot(fast);
                    }
                    long prior=fast.KnowledgeUpdates(0);
                    fast.Step();
                    for(int viewer=0;viewer<fast.SeatCount;viewer++)
                        Require(!fast.HasSightGap(viewer) && fast.KnowledgeUpdates(viewer)==prior+1 &&
                            fast.KnowledgeUpdates(viewer)==observed.KnowledgeUpdates(viewer),
                            "Continuous and omitted reports must commit exactly once to the same publication count");
                }
                using var verification=Scenario.TimingVerification();
                var witness=preStep.Restore();
                witness.RestoreKnowledge(committed);
                Compare(witness,stateBefore,reportsBefore);
                Compare(fast,observed.SaveState(),Packets(observed,observedReaders));
                using var bytes=new MemoryStream();
                using var writer=new BinaryWriter(bytes);
                foreach(var (seat,order,accepted) in commands)
                {
                    writer.Write(seat);
                    DirectiveCodec.Write(writer,order);
                    writer.Write(accepted);
                }
                return (bytes.ToArray(),commands.Count);
            },validEndReport:true);
            Console.WriteLine($"PASS worker redirects retain sight until movement with fog {fog}, continuous versus omitted reports");
        }

        internal static void HarvestSightChecks() => Checks.RunFamilies("HARVEST_SIGHT");

        internal static IEnumerable<Checks.Family> HarvestSightFamilies()
        {
            yield return Checks.Family.Probe(SurveySeatChecks);
            yield return Checks.Family.Probe(()=>GatherSightChecks(false),"GatherOpen");
            yield return Checks.Family.Probe(()=>GatherSightChecks(true),"GatherFog");
        }
    }
}
