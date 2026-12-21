#nullable enable
using System;
using System.Linq;

namespace Crossing
{
    public sealed partial class Duel
    {
        internal int WorkVisits, StandingVisits, FarVisits;
        partial void DueVisit(RidgePhase phase)
        {
            if(phase==RidgePhase.Work) WorkVisits++;
            else if(phase==RidgePhase.Standing) StandingVisits++;
            else if(phase==RidgePhase.Economy) FarVisits++;
        }

        internal void CountDueWork(bool scan)
        {
            WorkVisits=StandingVisits=FarVisits=0;
            dueWork.Scan=scan;
        }

        internal void ChargeRim(int id)
        {
            using var edit=new Scenario.Edit(this);
            Find(id)!.Detail.Charge=2;
        }

        // Removing a crew and returning it changes the ordered position
        // with no change to the population or stable identity. Relabel the
        // stale selection only in the negative control.
        internal bool WakeAfterReentry(bool stale)
        {
            var crew=units.First(u=>u.Seat==0 && u.Kind==Hull.Worker);
            if(!Apply(0,new Directive(Maneuver.Duty,crew.Id,(int)Duty.Service)))
                throw new InvalidOperationException("Could not post the service crew");
            int initial=units.Count, builds=dueWork.Rebuilds;
            void Reenter(RidgePhase phase)
            {
                if(phase!=RidgePhase.Standing) return;
                if(!units.Remove(crew)) throw new InvalidOperationException("Missing due crew");
                units.Add(crew);
                if(stale) dueWork.Seal(this);
            }
            PhaseChanged+=Reenter;
            try { Step(); }
            finally { PhaseChanged-=Reenter; }
            if(units.Count!=initial || units[initial-1]!=crew ||
                dueWork.Rebuilds-builds!=(stale ? 0 : 1))
                throw new InvalidOperationException("Unexpected membership rebuild");
            return crew.CheckAt>Tick;
        }
    }

    public static partial class DuelChecks
    {
        internal static void DueWorkChecks()
        {
            // Compare identical orders, every mark, the replay and actor
            // state. Include a blocked-off interval between duty deadlines,
            // a paid spawn and a cooling cycle that becomes inactive.
            byte[] Run(bool scan)
            {
                int duration=RidgeConfig.WorldSetting(GridField("Worker.ticks")).Min;
                var rules=CapacityRules(("Worker.ticks",duration),("deployTicks",0),("startAlloy",2000));
                var game=CapacityGame(rules,solo:false,
                    survey:RidgeMap.Generate(ScenarioRules.DefaultSeed).WithFrontier(true,true));
                CapacityStart(game);
                var spot=CivicGround(game.View(1));
                int rim=game.CivicFixture(1,Hull.Eccentric,spot.X,spot.Y);
                game.ChargeRim(rim);
                game.Inherit(true,game.SourceSeed);
                game.CountDueWork(scan);
                int worker=Own(game,0,Hull.Worker).Id, hq=Own(game,0,Hull.Base).Id;
                int before=game.ActorMembership.Field;
                using var journal=Scenario.Record(game,Duel.Rate,1);
                Order(game,0,Maneuver.Train,hq,(int)Hull.Worker);
                Order(game,0,Maneuver.Duty,worker,(int)Duty.Service);
                game.Step();
                Require(Actor(game,1,rim).Detail.Charge==1 && Actor(game,0,hq).QueueTicks==duration-1,
                    "Cooling or paid work missed its first tick");
                int first=game.StandingVisits;
                game.Step();
                Require(Actor(game,1,rim).Detail.Charge==0 && (scan || first==1 && game.StandingVisits==first),
                    "Repeated a sleeping duty or missed a cooling tick");
                Scenario.Advance(game,duration-2);
                Require(game.ActorMembership.Field==before+1 && Actor(game,0,hq).Queued==0 &&
                    game.StandingVisits>first,"Lost spawn or standing deadline");
                Order(game,0,Maneuver.Stop,worker);
                int done=game.WorkVisits;
                game.Step();
                Require(scan || game.WorkVisits==done && game.FarVisits==2,
                    "Empty production or cooled equipment remained due");
                CapacityReplay(journal,game);
                Console.WriteLine($"DUE scan={scan} work={game.WorkVisits} standing={game.StandingVisits} far={game.FarVisits}");
                return journal.Capture().Encode();
            }

            byte[] Idle(bool scan)
            {
                var game=CapacityGame(CapacityRules(("capacity",Duel.IndexedRoster)),solo:false);
                CapacityStart(game);
                game.StageActiveRoster();
                game.Inherit(true,game.SourceSeed);
                game.CountDueWork(scan);
                int first=game.View(0).Units.First(c=>c.Kind==Hull.Worker && c.Seat==0).Id;
                int last=game.View(1).Units.Last(c=>c.Kind==Hull.Worker && c.Seat==1).Id;
                int count=game.ActorMembership.Field;
                using var journal=Scenario.Record(game,2,1);
                Order(game,0,Maneuver.Duty,first,(int)Duty.Service);
                Order(game,1,Maneuver.Duty,last,(int)Duty.Service);
                game.Step();
                Require(game.StandingVisits==(scan ? count : 2) && game.WorkVisits==(scan ? count : 0) &&
                    game.FarVisits==(scan ? game.View(1).Units.Count(c=>c.Seat==1) : 0),
                    "Idle rows or a final-page posting escaped the work selection");
                CapacityReplay(journal,game);
                Console.WriteLine($"DUE idle scan={scan} actors={count} work={game.WorkVisits} standing={game.StandingVisits} far={game.FarVisits}");
                return journal.Capture().Encode();
            }

            Require(Idle(true).SequenceEqual(Idle(false)),"Idle workload changed its archive");
            Require(Run(true).SequenceEqual(Run(false)),"Ordered work changed an input or fingerprint");
            Scenario.Isolated(() =>
            {
                foreach(bool stale in new[]{true,false})
                {
                    var game=CapacityGame(solo:false);
                    CapacityStart(game);
                    Require(game.WakeAfterReentry(stale)!=stale,"Stale membership was not detected");
                }
            });
            Console.WriteLine("PASS due work, deadlines, cooling, paid spawn, stale reentry control and exact replay");
        }
    }
}
