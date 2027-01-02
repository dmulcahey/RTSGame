#nullable enable
using System;
using System.Linq;

namespace Crossing
{
    public static partial class DuelChecks
    {
        // Live-admission rules checked against already-paid orders. Use a real
        // opening and ordinary movement so a sheltered crew still costs one slot.
        internal sealed record LiveCommitmentsOutputs();

        internal static void LiveCommitments()
        {
            var (d,values)=Scenario.Situation.LoadTimeline<LiveCommitmentsOutputs>("live-commitments-opening");
            using var __assertions=Scenario.Situation.PreparationAssertions("live-commitments-opening");
            var preset=d.Config;
            int capacity = GridField("capacity"), crewLimit = GridField("queueLimit");
            int price = GridField("Scout.alloy"), ticks = GridField("Scout.ticks");
            int delay = GridField("deployTicks");
            int[] homes = new int[2];
            int Pop(int seat)
            {
                var v = d.View(seat);
                return v.Residents.Length + v.Units.Count(c => c.Seat == seat && RidgeStats.Mobile(c.Kind));
            }
            int paid = preset.Price(Hull.Scout);
            int initial = Pop(0);
            foreach (int seat in new[] {0,1})
            {
                int hq = homes[seat] = Own(d,seat,Hull.Base).Id;
                Order(d,seat,Maneuver.Shelter,Own(d,seat,Hull.Worker).Id,hq);
                Until(d,10*Duel.Rate,()=>d.View(seat).Residents.Length == 1,"opening worker could not board");
                Require(Pop(seat) == initial, "Housed population changed");
            }
            foreach (int seat in new[] {0,1})
                for (int i=0; i<2; ++i) Order(d,seat,Maneuver.Train,homes[seat],(int)Hull.Scout);
            d.Step();
            var before = ShelterPacket(d,0);
            int issued = before.Tick;
            Adjust(d,capacity,initial);
            Adjust(d,crewLimit,1);
            Adjust(d,price,65);
            Adjust(d,ticks,60);
            Adjust(d,delay,3);
            Require(!d.Apply(0,new Directive(Maneuver.Tune,capacity,initial+3,before.ConfigRevision)) &&
                !d.Apply(0,new Directive(Maneuver.Tune,GridField("startingWorkers"),2,d.ConfigRevision)) &&
                d.Tick==issued && d.ConfigRevision==before.ConfigRevision+5,
                "Stale revision or new-match edit affected a running game");
            bool Recruit(int s) => d.Apply(s,new Directive(Maneuver.Train,homes[s],(int)Hull.Scout));
            var opening = ShelterPacket(d,0).Units.Single(c=>c.Id==homes[0]);
            Require(opening.Queued==2 && opening.Jobs.All(j=>j.Alloy==paid &&
                j.Duration==30 && j.DeployTicks==6),"Limit reduction changed a paid order on the wire");
            Advance(d,2*(30+6)-1);
            foreach (int s in new[] {0,1})
                Require(Pop(s)==initial+2 && Actor(d,s,homes[s]).Queued==0 &&
                    d.View(s).Stock==preset.StartAlloy-2*paid && !Recruit(s),
                    "Limit reduction removed paid work, duplicated it or admitted a new recruit");
            Adjust(d,capacity,initial+2);
            Require(!Recruit(0) && !Recruit(1),"Sheltered workers freed capacity");
            Adjust(d,capacity,initial+3);
            foreach (int s in new[] {0,1})
            {
                Require(Recruit(s) && !Recruit(s),"A reopened slot did not admit exactly one unit");
                var next = Actor(d,s,homes[s]).Jobs.Single();
                Require(next.Alloy==65 && next.Duration==60 && next.DeployTicks==3,
                    "Reopened slot used an old quote");
            }
            foreach (int key in new[] {capacity,crewLimit,price,ticks,delay}) Adjust(d,key,preset[key]);
            Require(d.Config.Equals(preset) && d.Tick==issued+71,"Reverting the draft advanced time or left a changed term");
            Advance(d,62);
            foreach (int s in new[] {0,1})
                Require(Pop(s)==initial+2 && Actor(d,s,homes[s]).DeployTicks==1,
                    "Rollback changed the third order already in progress");
            d.Step();
            foreach (int s in new[] {0,1})
                Require(Pop(s)==initial+3 && d.View(s).Stock==preset.StartAlloy-2*paid-65,
                    "Third exit or original charge lost after rollback");
            Console.WriteLine("PASS live cap below roster, shelter reservation, two protected quotes per seat, exact reopening and rollback");
            LiveRecruitment();
        }

        private static void LiveRecruitment()
        {
            // One-worker openings isolate the next purchase from saving for
            // a depot. Neither opponent can afford the initial 45 alloy quote.
            var setup = Preset((GridField("startingWorkers"),1), (GridField("startAlloy"),40),
                (GridField("Worker.alloy"),45), (GridField("thinkTicks"),60));
            var d = DeployedMatch(setup, solo:true);
            d.Step();
            void Decide()
            {
                d.Think(0);
                d.Think(1);
            }
            void NoOrder()
            {
                foreach (int s in new[] {0,1})
                    Require(Own(d,s,Hull.Base).Queued==0 && d.View(s).Stock==40,
                        "An unaffordable or unscheduled recruit was paid");
            }
            Decide();
            NoOrder();
            d.Step();
            Adjust(d,GridField("Worker.alloy"),35);
            Adjust(d,GridField("thinkTicks"),15);
            for (int i=2;i<=15;i++) { Decide(); NoOrder(); d.Step(); }
            Decide();
            foreach (int s in new[] {0,1})
            {
                var job = Own(d,s,Hull.Base).Jobs.Single();
                Require(job.Kind==Hull.Worker && job.Alloy==35 &&
                    d.View(s).Stock==5 && d.View(s).Delivered==0,
                    "AI did not honour the new price on the first eligible decision");
            }
            Console.WriteLine("PASS both AI seats: 40 alloy held below 45 quote, live 35 price and new cadence applied together on tick 16");
        }
    }
}
