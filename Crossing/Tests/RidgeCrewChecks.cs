#nullable enable
using System;
using System.Linq;

namespace Crossing
{
    public sealed partial class Duel
    {
        // Put the participants in an isolated main-span lane. Only the test
        // sets initial positions. Combat, repairs and refits use real orders.
        internal void CrewLane(int actor, int offset)
        {
            using var edit = new Scenario.Edit(this);
            var u = Find(actor)!;
            u.X = RidgeLayout.OriginX + offset;
            u.Y = layout.MainY;
            RidgeStop(u);
            u.State = Work.Idle;
        }

        internal int CrewOpponent()
        {
            using var edit = new Scenario.Edit(this);
            return RidgeAdd(1, Hull.Heavy,
            (RidgeLayout.OriginX + 4000, layout.MainY)).Id;
        }

        internal int CrewWorkshop()
        {
            using var edit = new Scenario.Edit(this);
            var target = RidgeAdd(0, Hull.Patrol, (RidgeLayout.OriginX, layout.MainY));
            target.Health = 1;
            target.Fire = FirePolicy.Hold;
            return target.Id;
        }
    }

    public static partial class DuelChecks
    {
        private static void CrewChecks()
        {
            var cfg = Preset((GridField("fog"), 0), (GridField("startAlloy"), 10),
                (GridField("startingWorkers"), 1), (GridField("startingGuards"), 1),
                (GridField("veteranKills"), 1), (GridField("veteranWork"), 1),
                (GridField("Patrol.hp"), 120), (GridField("Heavy.damage"), 48),
                (GridField("heavyVsGuard"), 200), (GridField("repairAmount"), 96),
                (GridField("repairCost"), 1), (GridField("repairTicks"), 3),
                (GridField("Worker.hp"), 240), (GridField("Worker.ticks"), 30), (GridField("Patrol.ticks"), 30),
                (GridField("Patrol.alloy"), 5));
            var d = Match(cfg, true);
            int guard = Own(d, 0, Hull.Patrol).Id, worker = Own(d, 0, Hull.Worker).Id;
            int hq = Own(d, 0, Hull.Base).Id;
            d.CrewLane(guard, 0);
            d.CrewLane(worker, -1800);
            EarnGuardCredit(d,0);
            EarnGuardCredit(d,0);
            var veteran = Actor(d, 0, guard).Crew;
            Require(veteran.Lineage == guard && veteran.Members == 5 && veteran.Originals == 5 &&
                veteran.Rank == 2 && veteran.Honours == 2 && veteran.Credits == 2,
                "Two lethal volleys did not train the original crew");
            Order(d, 0, Maneuver.Stance, guard, (int)FirePolicy.Hold);
            int enemy = d.CrewOpponent();
            Order(d, 1, Maneuver.Attack, enemy, guard);
            d.Step();
            Order(d, 1, Maneuver.Stance, enemy, (int)FirePolicy.Hold);
            var last = Actor(d, 0, guard);
            Require(last.Health == 24 && last.Crew.Members == 1 && last.Crew.Originals == 1 &&
                last.Crew.Honours == 2 && last.Crew.Rank == 1 && last.Veteran == 1 &&
                Actor(d, 1, guard).Crew.Lineage == 0, "A surviving veteran lost identity or leaked to opponent");

            Order(d, 0, Maneuver.Pause, 1);
            Adjust(d, GridField("healthPercent"), 150);
            var scaled = Actor(d, 0, guard);
            Require(scaled.Health == 36 && scaled.Crew.Equals(last.Crew), "HP tuning altered the crew");
            Adjust(d, GridField("healthPercent"), 100);
            Order(d, 0, Maneuver.Pause, 0);
            Order(d, 0, Maneuver.Repair, worker, guard);
            Advance(d, 2);
            Require(Actor(d, 0, guard).Crew.Equals(last.Crew), "Unpaid work supplied replacements");
            d.Step();
            var repaired = Actor(d, 0, guard).Crew;
            Require(repaired.Members == 5 && repaired.Originals == 1 && repaired.Replacements == 4 &&
                repaired.Rank == 1 && repaired.Honours == 2 && repaired.Credits == 2 &&
                d.View(0).Stock == 9, "New crew inherited service or reset the surviving veteran");

            d.StrikeSite(worker);
            d.Step();
            Order(d, 0, Maneuver.Train, hq, (int)Hull.Worker, guard);
            int[] plugs = d.PlugDoors(hq);
            Advance(d, 30);
            Require(Actor(d, 0, hq).State == Work.Blocked &&
                d.View(0).Units.All(c => c.Crew.Lineage != guard) &&
                d.View(0).HonourRoll.All(c => c.Lineage != guard), "Blocked refit duplicated or retired crew");
            d.StrikeSite(plugs[0]);
            d.Step();
            var child = d.View(0).Units.Single(c => c.Crew.Lineage == guard);
            Require(child.Id != guard && child.Kind == Hull.Worker && child.Crew.Equals(repaired) &&
                child.Crew.Name(Side.FarShore) == veteran.Name(Side.FarShore), "Refit lost crew history");
            Order(d, 0, Maneuver.Stop, child.Id);
            d.CrewLane(child.Id, -1800);
            int target = d.CrewWorkshop();
            Order(d, 0, Maneuver.Repair, child.Id, target);
            Advance(d, 3);
            Require(Actor(d, 0, child.Id).Crew.Rank == 1, "Replacements jumped to expert in one job");
            Advance(d, 3);
            var trained = Actor(d, 0, child.Id);
            Require(trained.Crew.Credits == 4 && trained.Crew.Rank == 2 && trained.Veteran == 2,
                "Paid work did not teach the replacements");
            // The same heavy now takes exactly one of five stations. Its
            // first volley removed four founders from the previous vehicle.
            Order(d, 1, Maneuver.Attack, enemy, child.Id);
            d.Step();
            Order(d, 1, Maneuver.Stance, enemy, (int)FirePolicy.Hold);
            var successors = ShelterPacket(d, 0).Units.Single(c => c.Id == child.Id);
            Require(successors.Health == 192 && successors.Crew.Members == 4 && successors.Crew.Originals == 0 &&
                successors.Crew.Replacements == 4 && successors.Crew.Rank == 2 && successors.Veteran == 2 &&
                successors.Crew.Honours == 2 && successors.Crew.Credits == 4 &&
                successors.Crew.Lineage == guard && successors.Crew.Name(Side.FarShore) == veteran.Name(Side.FarShore) &&
                Actor(d, 1, child.Id).Crew.Lineage == 0 && d.View(0).HonourRoll.All(c => c.Lineage != guard),
                "Trained successors did not continue the crew after its last original fell");
            d.StrikeSite(child.Id);
            d.Step();
            var retired = d.View(0).HonourRoll.Single(c => c.Lineage == guard);
            Require(retired.Members == 0 && retired.Originals == 0 && retired.Rank == 0 &&
                retired.Honours == 2 && retired.Credits == 4 && retired.Replacements == 4 &&
                d.View(1).HonourRoll.All(c => c.Lineage != guard), "Retirement lost honours or disclosed them");
            Order(d, 0, Maneuver.Train, hq, (int)Hull.Patrol);
            Advance(d, 30);
            var fresh = d.View(0).Units.Single(c => c.Seat == 0 && c.Kind == Hull.Patrol && c.Id != target);
            Require(fresh.Crew.Lineage == fresh.Id && fresh.Crew.Lineage != guard && fresh.Crew.Originals == 5 &&
                fresh.Crew.Credits == 0 && fresh.Crew.Honours == 0 && fresh.Veteran == 0,
                "Unrelated recruits borrowed a retired crew's name or service");

            var siteTerms=cfg.ToArray();
            siteTerms[GridField("startAlloy")]=cfg.Price(Hull.Depot);
            Require(RidgeConfig.TryCreate(siteTerms,out var siteRules),"Crew shelter terms");
            int depot;
            (d, depot) = SiegePost(siteRules, 0, solo: false);
            guard = Own(d, 0, Hull.Patrol).Id;
            d.StageDoor(depot, guard);
            Order(d, 0, Maneuver.Shelter, guard, depot);
            Until(d, 90, () => d.View(0).Residents.Length == 1, "Guard failed to board");
            var resident = ShelterPacket(d, 0).Residents.Single();
            Require(resident.Crew.Lineage == guard && resident.Crew.Rank == 1 &&
                ShelterPacket(d, 1).Residents.Length == 0, "Resident identity or privacy lost");
            d.StrikeSite(depot);
            d.Step();
            var roll = ShelterPacket(d, 0).HonourRoll.Single();
            Require(roll.Lineage == guard && roll.Members == 0 && roll.Honours == 1 &&
                ShelterPacket(d, 1).HonourRoll.Length == 0, "Lost shelter failed to retire its crew privately");

            d = Match(cfg);
            d.ExtraWorks(0);
            hq = Own(d, 0, Hull.Base).Id;
            guard = Own(d, 0, Hull.Patrol).Id;
            d.StrikeSite(Own(d, 0, Hull.Worker).Id);
            d.Step();
            Order(d, 0, Maneuver.Train, hq, (int)Hull.Worker, guard);
            d.StrikeSite(hq);
            d.Step();
            Require(d.View(0).HonourRoll.Count(c => c.Lineage == guard) == 1 &&
                d.View(0).Units.All(c => c.Crew.Lineage != guard), "Lost producer retained a live donor");
            d = Match(cfg);
            Require(d.View(0).HonourRoll.Length == 0 && d.View(1).HonourRoll.Length == 0 &&
                Own(d, 0, Hull.Patrol).Crew.Rank == 0, "Crew record crossed matches");
            IndividualLeads();
            Console.WriteLine("PASS crew: five to one, retune, refit, trained successors, private retirement, individual leads, reset.");
        }

        private static void IndividualLeads()
        {
            var d = Match(Preset((GridField("fog"), 0), (GridField("Lead.hp"), 120), (GridField("frontalGuard"), 0),
                (GridField("Lead.damage"), 20), (GridField("Lead.periodTicks"), 12),
                (GridField("Heavy.hp"), 20), (GridField("Heavy.damage"), 48), (GridField("veteranKills"), 1),
                (GridField("repairTicks"), 3), (GridField("repairAmount"), 96)), true);
            d.Step();
            for (int seat = 0; seat < 2; seat++)
            {
                var lead = Own(d, seat, Hull.Lead);
                Require(lead.Crew.Lineage == lead.Id && lead.Crew.Members == 1 && lead.Crew.Originals == 1 &&
                    Actor(d, 1 - seat, lead.Id).Crew.Lineage == 0, "A unique lead gained a crew or leaked its record");
            }
            int id = Own(d, 0, Hull.Lead).Id, worker = Own(d, 0, Hull.Worker).Id;
            d.CrewLane(id, 0);
            d.CrewLane(worker, -2200);
            // Two lethal volleys train one occupant. The second exchange
            // leaves 24/120 HP, with no fictitious casualty or replacement.
            for (int i = 0; i < 2; i++)
            {
                int foe = d.CrewOpponent();
                Order(d, 1, Maneuver.Attack, foe, id);
                Order(d, 0, Maneuver.Attack, id, foe);
                d.Step();
                if (i == 0) Advance(d, 11);
            }
            var wounded = Actor(d, 0, id);
            Require(wounded.Health == 24 && wounded.Crew.Rank == 2 && wounded.Crew.Members == 1 &&
                wounded.Crew.Credits == 2 && wounded.Crew.Replacements == 0, "Lead rank or health used squad size");
            Order(d, 0, Maneuver.Pause, 1);
            Adjust(d, GridField("healthPercent"), 150);
            Require(Actor(d, 0, id).Health == 36 && Actor(d, 0, id).Crew.Equals(wounded.Crew),
                "Retune altered the individual record");
            Adjust(d, GridField("healthPercent"), 100);
            Order(d, 0, Maneuver.Pause, 0);
            Order(d, 0, Maneuver.Repair, worker, id);
            Advance(d, 3);
            var restored = ShelterPacket(d, 0).Units.Single(c => c.Id == id);
            Require(restored.Health == 120 && restored.Crew.Equals(wounded.Crew),
                "Lead repair recruited a replacement or reset personal service");
        }
    }
}
