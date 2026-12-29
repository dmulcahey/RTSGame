#nullable enable
using System;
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
        private static void SurveySeatChecks()
        {
            // Compare two independent readers of exactly one private draw.
            var people=MatchFixtures.People(RidgeCapacity.Participants,teamSize:2);
            var ally=people[1];
            people[1]=new RidgeParticipant(ally.Id,ally.Team,ally.Faction,ally.Controller,sight:1<<0);
            var roster=new RidgeRoster(people);
            var deployment=new RidgeDeployment(roster,RidgeMap.Reference,MatchFixtures.Rules(roster.Count));
            Duel Open(bool serial)
            {
                var game=new Duel(deployment);
                game.CandidateKernel=new RidgeCandidateKernel(null,serial,false);
                CommitRoster(game);
                game.StageSensorReserve();
                game.PrepareKnowledge();
                return game;
            }
            var live=Open(false);
            var direct=Open(true);
            Require(live.ResourceFixtureMap.SameDeposits(direct.ResourceFixtureMap),
                "Seat survey oracle received a different private deposit draw");
            var initial=live.CaptureKnowledge();
            var held=Enumerable.Range(0,live.SeatCount).Select(seat=>live.View(seat).Exploration!).ToArray();
            var before=Enumerable.Range(0,direct.SeatCount).Select(seat=>direct.View(seat).Exploration!).ToArray();
            var allocator=new Duel.GridAllocator();
            bool advanced=false;
            var lease=live.OwnActorColumns(allocator);
            using(lease)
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
                        Require(live.SurveyAttempts(seat)>0 && held[seat].SameCoverage(before[seat]) &&
                            a.Exploration!.SameCoverage(b.Exploration) &&
                            a.Exploration.Buildings.ToArray().SequenceEqual(b.Exploration!.Buildings.ToArray()) &&
                            ObservationBytes(a).SequenceEqual(ObservationBytes(b)),
                            $"Survey changed private history or coverage for seat {seat}");
                        advanced|=!held[seat].SameCoverage(a.Exploration);
                    }
                }
                live.RestoreKnowledge(initial);
                for(int seat=0;seat<live.SeatCount;seat++)
                    Require(held[seat].SameCoverage(live.View(seat).Exploration),"Rewind retained future exploration");
            }
            Require(advanced && (lease.WrittenLists&Duel.ColumnUse.Knowledge)!=0,
                "Dense survey failed to explore new cells through native storage");
            Require(allocator.Live==0 && held[0].SameCoverage(before[0]),"Survey retained a native lease");
        }

        internal static void HarvestSightChecks()
        {
            SurveySeatChecks();
            foreach(int fog in new[]{0,1})
            {
                var survey=RidgeMap.Generate(68231).WithPrivateDeposits();
                Duel Start()
                {
                    var match=CapacityGame(CapacityRules(("fog",fog)),solo:false,survey:survey);
                    CapacityStart(match);
                    return match;
                }
                var fast=Start();
                var observed=Start();
                Require(survey.SameDeposits(fast.ResourceFixtureMap) && survey.SameDeposits(observed.ResourceFixtureMap),
                    "Observer control received a different private deposit draw");
                var fastReaders=Enumerable.Range(0,fast.SeatCount).Select(_=>new SeatReceiver()).ToArray();
                var observedReaders=Enumerable.Range(0,observed.SeatCount).Select(_=>new SeatReceiver()).ToArray();
                void Compare()
                {
                    Require(fast.SaveState().SequenceEqual(observed.SaveState()),"Gather changed authoritative state");
                    for(int seat=0;seat<fast.SeatCount;++seat)
                        Require(fastReaders[seat].ReadSnapshot(fast.View(seat)).SequenceEqual(
                            observedReaders[seat].ReadSnapshot(observed.View(seat))),
                            $"Gather changed contact continuity for seat {seat} with fog {fog}");
                }
                Compare();
                for(int seat=0;seat<fast.SeatCount;++seat)
                {
                    var start=observed.View(seat);
                    int node=RidgeLayout.HomeNode(start.HomePad);
                    if(fog==0) Require(start.Units.Any(c=>c.Seat!=seat),"Sight test has no opposing contact");
                    int accepted=0;
                    foreach(var actor in start.Units.Where(c=>c.Seat==seat && c.Kind==Hull.Worker))
                    {
                        var order=new Directive(Maneuver.Gather,actor.Id,node,flags:OrderFlags.Direct);
                        bool ok=fast.Apply(seat,order);
                        Require(observed.Apply(seat,order)==ok,"Observation changed harvest acceptance");
                        if(ok) ++accepted;
                        for(int viewer=0;viewer<fast.SeatCount;++viewer)
                        {
                            observed.View(viewer);
                            Require(!fast.HasSightGap(viewer),"Worker redirect discarded the committed observer origin");
                        }
                    }
                    Require(accepted>0,"No gather orders accepted");
                }
                Compare();
                long prior=fast.KnowledgeUpdates(0);
                fast.Step();
                observed.Step();
                for(int viewer=0;viewer<fast.SeatCount;++viewer)
                    Require(!fast.HasSightGap(viewer) && fast.KnowledgeUpdates(viewer)==prior+1 &&
                        fast.KnowledgeUpdates(viewer)==observed.KnowledgeUpdates(viewer),
                        "A tick failed to commit exactly once for each viewer");
                Compare();
            }
            Console.WriteLine("PASS worker redirects retain sight until movement, continuous versus omitted reports");
        }
    }
}
