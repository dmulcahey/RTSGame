#nullable enable
using System;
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
        internal void CheckSparseCombat(bool reference,bool hold,bool crossfire,bool expected)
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
            var roster=Enumerable.Range(0,units.Count).ToArray();
            var shooters=expected ? roster.Where(i=>units[i].Damage>0).ToArray() : roster;
            var hurt=expected ? roster.Where(i=>units[i].Id==a || units[i].Id==b).ToArray() : roster;
            var sample=ObserveVolley();
            if(sample.Prepared || !sample.Shooters.SequenceEqual(shooters) ||
                sample.Slots!=shooters.Length || !sample.Damage.SequenceEqual(hurt))
                throw new Exception($"Sparse combat at {roster.Length} actors hold={hold} " +
                    $"expected visits={shooters.Length} actual={sample.Shooters.Count} damage={sample.Damage.Count}.");
            if(crossfire && (Find(a)!=null || Find(b)!=null ||
                !WatchReport(RidgeWatch.All).Events.Where(e=>e.Tick==Tick)
                    .Select(e=>(e.Source,e.Target,e.Lethal)).SequenceEqual(new[]{(a,b,true),(b,a,true)})))
                throw new Exception("Sparse crossfire changed target priority, shot order or casualties.");
        }
    }

    public static partial class DuelChecks
    {
        private static void SparseCombat()
        {
            void Compare(int seats,int count,bool enabled,bool hold=false,bool crossfire=false)
            {
                Duel Run(bool reference)
                {
                    int active=count-seats;
                    var game=RosterOpening(active,seats,computers:false);
                    CommitRoster(game);
                    game.StageMovementRoster(crossfire ? active-4 : active);
                    game.CheckSparseCombat(reference,hold,crossfire,enabled && !reference);
                    return game;
                }
                var direct=Run(true);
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
