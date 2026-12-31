#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;

namespace Crossing
{
    public sealed partial class Duel
    {
        // Reuse the covered corner after the prepared-volley checks. Leave
        // four automatic HQs and the two held rivals. The patrol's stance
        // now crosses the admission threshold twice on the same roster.
        private void CheckSparseBlocked(Unit gun,Unit covered,Unit clear)
        {
            gun.AttackId=-1;
            foreach(var actor in units)
            {
                if(actor==gun || actor.Kind==Hull.Base) actor.Fire=FirePolicy.Free;
                else if(actor==covered || actor==clear) actor.Fire=FirePolicy.Hold;
                else { actor.Damage=0; actor.FiringAt=-1; }
            }
            var full=Enumerable.Range(0,units.Count).ToArray();
            var compact=full.Where(i=>units[i].Damage>0).ToArray();
            if(compact.Length!=SeatCount+3 || AimRows(gun,false,null,rank:true)!=covered ||
                AimRows(gun,false,null)!=clear)
                throw new Exception("Missing covered automatic winner or clear alternate.");
            foreach(var policy in new[]{FirePolicy.Free,FirePolicy.Hold,FirePolicy.Free})
            {
                if(!Apply(gun.Seat,new Directive(Maneuver.Stance,gun.Id,(int)policy)))
                    throw new Exception("Rejected patrol stance.");
                bool armed=policy==FirePolicy.Free;
                var sample=ObserveVolley();
                if(sample.Prepared || !sample.Shooters.SequenceEqual(armed ? compact : full) ||
                    gun.FiringAt!=(armed ? clear.Id : -1))
                    throw new Exception($"Sparse covered fallback failed at {Tick} stance={policy} " +
                        $"rows={sample.Shooters.Count} target={gun.FiringAt} expected={clear.Id}.");
            }
            Console.WriteLine($"PASS sparse covered fallback rows={compact.Length}/{full.Length}/{compact.Length}");
        }

        // Deliberate admission controls on the ordinary movement fixture.
        // Keep the deployed headquarters and force the reference through
        // ordered target, blocker and sight scans.
        internal void CheckSparseCombat(string recipe,bool reference,bool hold,bool crossfire,bool expected)
        {
            var bases=units.Where(u=>u.Damage>0 && u.BuildTicks==0).ToArray();
            if(bases.Length!=SeatCount || bases.Any(u=>u.Kind!=Hull.Base))
                throw new Exception("Expected only the deployed headquarters to be armed.");
            int a=-1,b=-1;
            if(hold || crossfire)
            {
                using var edit=new Scenario.Edit(this);
                if(hold) bases[1].Fire=FirePolicy.Hold;
                if(crossfire)
                {
                    // Each side has two equally close threats. Seed the last
                    // shot with the higher ID and require both lower IDs to
                    // fire before either fatal hit removes its source.
                    foreach(var hq in bases) hq.Fire=FirePolicy.Hold;
                    int gap=Config.Reach(Hull.Patrol)/3;
                    a=StageRosterGun(0,0,automatic:true);
                    b=StageRosterGun(1,gap,automatic:true);
                    Find(a)!.FiringAt=StageRosterGun(1,-gap);
                    Find(b)!.FiringAt=StageRosterGun(0,2*gap);
                    Find(a)!.Health=Find(b)!.Health=1;
                }
            }
            UseCandidateScans(reference,reference);
            candidates!.Sensors=!reference;
            string mode=crossfire ? "crossfire" : hold ? "held" : "free";
            using var timing=Scenario.TimedGameplay(this,$"{recipe}-{mode}-{(reference ? "scan" : "indexed")}");
            var roster=Enumerable.Range(0,units.Count).ToArray();
            var shooters=expected ? roster.Where(i=>units[i].Damage>0).ToArray() : roster;
            var hurt=expected ? roster.Where(i=>units[i].Id==a || units[i].Id==b).ToArray() : roster;
            var quiet=expected ? Array.Empty<int>() : roster;
            void Check(VolleySample sample,int[] damage)
            {
                if(sample.Prepared || !sample.Shooters.SequenceEqual(shooters) ||
                    sample.Slots!=shooters.Length || !sample.Damage.SequenceEqual(damage))
                    throw new Exception($"Sparse combat at {roster.Length} actors hold={hold} " +
                        $"expected visits={shooters.Length} actual={sample.Shooters.Count} " +
                        $"damage={sample.Damage.Count}/{damage.Length}.");
            }
            Check(ObserveVolley(),quiet);
            if(!crossfire) return;
            var launches=WatchReport(RidgeWatch.All).Events.Where(e=>e.Tick==Tick &&
                e.Phase==RidgeEventPhase.Launch).ToArray();
            if(!launches.Select(e=>e.Source).SequenceEqual(new[]{a,b}) ||
                launches.Any(e=>e.Target!=-1 || e.Damage!=0 || e.Lethal) ||
                Find(a)?.FiringAt!=b || Find(b)?.FiringAt!=a)
                throw new Exception("Sparse crossfire changed target priority or launch order.");
            for(int i=0;i<RidgeFlightPath.LongestLife;i++)
            {
                var sample=ObserveVolley();
                bool arrived=Find(a)==null || Find(b)==null;
                Check(sample,arrived ? hurt : quiet);
                if(!arrived) continue;
                var hits=WatchReport(RidgeWatch.All).Events.Where(e=>e.Tick==Tick &&
                    e.Phase==RidgeEventPhase.Impact).ToArray();
                if(Find(a)!=null || Find(b)!=null || hits.Length!=2 ||
                    hits.Count(e=>e.LaunchSerial==launches[0].Serial && e.Target==b && e.Lethal)!=1 ||
                    hits.Count(e=>e.LaunchSerial==launches[1].Serial && e.Target==a && e.Lethal)!=1)
                    throw new Exception("Sparse crossfire lost a simultaneous linked casualty.");
                return;
            }
            throw new Exception("Sparse reciprocal fire never reached either guard.");
        }

        internal (int[] Founders,int[] Workers) SparseRoster() =>
            (units.Where(u=>u.Kind==Hull.Base && u.Health>0 && u.BuildTicks==0 && u.Damage>0)
                .Select(u=>u.Id).ToArray(),
             units.Where(u=>u.Kind==Hull.Worker && u.Health>0 && u.BuildTicks==0 && u.Damage==0 &&
                u.State==Work.Idle && u.Path==null).Select(u=>u.Id).ToArray());
    }

    public static partial class DuelChecks
    {
        internal sealed record SparseCombatInputs(int Seats,int Count,bool Crossfire,int Tick,
            ulong Survey,string Rules,int[] Founders,int[] Workers);

        private sealed record SparseCombatStart(Duel.RecordingCheckpoint World,Duel.KnowledgeSnapshot Knowledge);

        internal static string SparseCombatRecipe(int seats,int count,bool crossfire) =>
            $"sparse-combat-{seats}-{count}"+(crossfire ? "-crossfire" : "");

        private static RidgeConfig SparseCombatRules(int active,int seats)
        {
            int capacity=RidgeWatchWorkload.RequiredCapacity(active,seats,shares:null);
            if(!RidgeConfig.Standard.TrySet(RidgeConfig.IndexOf("capacity"),capacity,out var rules))
                throw new ArgumentException("Invalid sparse combat mobile capacity.");
            return rules;
        }

        internal static (Duel Game,SparseCombatInputs Inputs) AuthorSparseCombat(int seats,int count,bool crossfire)
        {
            int active=count-seats;
            var rules=SparseCombatRules(active,seats);
            const int seed=ScenarioRules.DefaultSeed;
            if(!RidgeMap.TryRollBoard(seed,false,rules.CoverCount,null,out var map))
                throw new InvalidOperationException("No integrated sparse combat survey.");
            Require(map.SourceSeed is int accepted && map.SameSurvey(RidgeMap.Generate(accepted,false,rules.CoverCount)),
                $"Sparse combat opening lost its generated survey {map.Code}.");
            var roster=new RidgeRoster(MatchFixtures.People(seats,computers:false));
            var survey=Scenario.Situation.Proposals(map.ForRoster(roster));
            var game=new Duel(new RidgeDeployment(roster,survey,rules));
            game.OpenAudience();
            CommitRoster(game);
            game.StageMovementRoster(crossfire ? active-4 : active);
            var (founders,workers)=game.SparseRoster();
            return (game,new SparseCombatInputs(seats,count,crossfire,game.Tick,
                game.CheckpointTerrain.SurveyStamp,game.Config.Digest,founders,workers));
        }

        internal static bool AtSparseCombatCut(Duel game,SparseCombatInputs inputs,int seats,int count,bool crossfire)
        {
            if(inputs.Seats!=seats || inputs.Count!=count || inputs.Crossfire!=crossfire ||
                inputs.Tick!=1 || game.Tick!=inputs.Tick || game.Solo || !game.StagedSource ||
                game.SeatCount!=seats || !game.AllActiveSeatsReady || game.Winner!=RidgeOutcome.Playing ||
                game.CheckpointTerrain.SurveyStamp!=inputs.Survey || game.Config.Digest!=inputs.Rules ||
                !game.Config.Equals(SparseCombatRules(count-seats,seats))) return false;
            int staged=crossfire ? count-4 : count;
            var (founders,workers)=game.SparseRoster();
            return game.ActorMembership.Field==staged && founders.Length==seats && workers.Length==staged-seats &&
                founders.SequenceEqual(inputs.Founders) && workers.SequenceEqual(inputs.Workers);
        }

        private static void SparseCombat()
        {
            var starts=new Dictionary<string,SparseCombatStart>();
            // Every recipe uses the same generated survey and realized
            // deposits. The reader still checks each archive's terrain,
            // effective rules and independent occupied state.
            RidgeMap? ground=null;
            void Compare(int seats,int count,bool enabled,bool hold=false,bool crossfire=false)
            {
                string recipe=SparseCombatRecipe(seats,count,crossfire);
                Duel? first=null;
                if(!starts.TryGetValue(recipe,out var start))
                {
                    var (game,inputs)=Scenario.Situation.Load<SparseCombatInputs>(recipe,startGameplay:false,
                        openingTerrain:ground);
                    Require(AtSparseCombatCut(game,inputs,seats,count,crossfire),"Wrong sparse combat starting ranks");
                    var terrain=game.CheckpointTerrain;
                    if(ground==null) ground=terrain.DepositGround();
                    else Require(ReferenceEquals(ground.Scale,terrain.Scale) && ground.SameSurvey(terrain) &&
                        ground.SameDeposits(terrain),"Sparse combat changed the shared survey or deposits");
                    starts.Add(recipe,start=new SparseCombatStart(game.CaptureCheckpoint(),game.CaptureKnowledge()));
                    first=game;
                }
                Duel Run(bool reference,Duel? original=null)
                {
                    var game=original ?? start.World.Restore();
                    if(original==null) game.RestoreKnowledge(start.Knowledge);
                    using var recording=original==null ? Scenario.Record(game,openingTerrain:ground) : null;
                    string mode=crossfire ? "crossfire" : hold ? "held" : "free";
                    if(recording!=null)
                        Scenario.Situation.CompareBranch(recipe,game,$"{mode}-{(reference ? "scan" : "indexed")}");
                    game.CheckSparseCombat(recipe,reference,hold,crossfire,enabled && !reference);
                    return game;
                }
                var direct=Run(true,first);
                var indexed=Run(false);
                Require(direct.SaveState().SequenceEqual(indexed.SaveState()),"Sparse combat changed authority.");
                for(int seat=0;seat<seats;seat++)
                    Require(SeatPacket(direct.View(seat)).SequenceEqual(SeatPacket(indexed.View(seat))),
                        $"Sparse combat changed private view for seat {seat}.");
                Console.WriteLine($"PASS sparse combat {count} seats={seats} hold={hold} crossfire={crossfire} grid={enabled}");
            }

            // Pin the existing minimum indexed workload independently. One
            // search alone cannot amortize the full membership gather.
            const int visits=12*64;
            foreach(int seats in new[]{2,8})
            {
                Compare(seats,visits/seats-1,false);
                Compare(seats,visits/seats,true);
            }
            Compare(2,visits/2,false,hold:true);
            Compare(2,visits,false,hold:true);
            Compare(2,visits/2,true,crossfire:true);
        }
    }
}
