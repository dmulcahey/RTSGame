#nullable enable
using System;
using System.Linq;
using Limit = Crossing.RidgeCapacity;

namespace Crossing
{
    public sealed partial class Duel
    {
        internal bool RosterMatches()
        {
            if (Find(0) != null || Find(-1) != null || Find(int.MaxValue) != null) return false;
            foreach (var actor in units)
            {
                if (Find(actor.Id) != actor || units.Scan(actor.Id) != actor) return false;
                foreach (var job in actor.Training)
                    if (job.Donor != null && Find(job.Donor.Id) != null) return false;
            }
            foreach (var room in quarters)
                foreach (var guest in room.Guests)
                    if (Find(guest.Crew.Id) != null) return false;
            return true;
        }

        internal bool RosterEdges()
        {
            // Isolated malformed input and failed construction must leave
            // the old actor (and the next generated ID) alone.
            if (units.Indexed != 0) return false;
            while (units.Count < ActorRoster.IndexFrom-1) RidgeAdd(0,Hull.Worker,(0,0));
            nextId[0] += 1_000_000;
            var pivot = RidgeAdd(0,Hull.Worker,(0,0));
            if (units.Indexed != units.Count || Find(pivot.Id) != pivot) return false;
            if (!units.Remove(pivot) || units.Indexed != 0 || Find(pivot.Id) != null) return false;
            units.Add(pivot);
            if (units.Indexed != units.Count || !RosterMatches()) return false;
            var original = units[0];
            int size = units.Count, next = nextId[0];
            var duplicate = new Unit(original.Id,original.Seat,original.Kind,0,0);
            try { units.Add(duplicate); return false; }
            catch (InvalidOperationException) { }
            if (units.Remove(duplicate) || Find(original.Id) != original) return false;
            try { RidgeAdd(0,Hull.Dock,(0,0)); return false; }
            catch (InvalidOperationException) { }
            if (units.Count != size || nextId[0] != next || !RosterMatches()) return false;
            nextId[0] += 1_000_000;
            var gap = RidgeAdd(0,Hull.Worker,(0,0));
            gap.Health = 0;
            if (Find(next) != null || Find(gap.Id) != gap || Find(gap.Id - 1) != null) return false;
            units.RemoveAll(u => u.Health <= 0);
            if (Find(gap.Id) != null || !RosterMatches()) return false;
            units.Clear();
            return Find(original.Id) == null && ActorMembership == (0,0);
        }
    }

    public static partial class DuelChecks
    {
        internal static void RosterChecks()
        {
            Scenario.Isolated(() => Require(Match().RosterEdges(),"Invalid, duplicate, gap, casualty or teardown lookup"));
            var game = CapacityGame(CapacityRules(("fog",0)),solo:false);
            using var history = Scenario.Record(game,2,1,seed:68231);
            CapacityStart(game);
            for (int seat=0; seat<RidgeMap.Players; ++seat)
            {
                var view = game.View(seat);
                game.CapacityFixture(seat,Hull.Tower,Limit.Sites - Limit.SiteCount(view));
                game.CapacityFixture(seat,Hull.Worker,Limit.Mobile - RidgeRecruitment.From(view).Live);
            }
            Require(game.ActorMembership == (Limit.Contacts,Limit.Contacts) && game.RosterMatches(),
                "Capacity fixture did not index every deployed actor");
            var scan = CapacityReplay(history,game);
            scan.UseActorScan();
            int commands = 0;
            for (int seat=0; seat<RidgeMap.Players; ++seat)
            {
                var view = game.View(seat);
                foreach (var actor in view.Units.Where(u => u.Seat == seat && RidgeStats.Mobile(u.Kind)))
                {
                    var order = new Directive(Maneuver.Stop,actor.Id);
                    Require(game.Apply(seat,order) && scan.Apply(seat,order), "Lost mobile order " + actor.Id);
                    ++commands;
                }
            }
            Require(commands == Limit.Walkers && scan.ActorMembership == (Limit.Contacts,0) &&
                scan.RosterMatches() && scan.SaveState().SequenceEqual(game.SaveState()), "Ordered scan diverged");
            var branch = CapacityReplay(history,game);
            Require(branch.ActorMembership == game.ActorMembership && branch.RosterMatches(), "Failed index restoration");
            int id = Own(branch,0,Hull.Worker).Id;
            branch.StrikeSite(id);
            branch.Step();
            Require(branch.ActorMembership.Field == Limit.Contacts-1 && branch.RosterMatches() &&
                game.ActorMembership == (Limit.Contacts,Limit.Contacts) && game.RosterMatches(),
                "Branch casualty changed source or left a stale field entry");
            var rematch = CapacityGame(solo:false);
            CapacityStart(rematch);
            Require(rematch.ActorMembership.Indexed==0 && rematch.RosterMatches() &&
                game.ActorMembership.Field == Limit.Contacts, "New match reused old roster");
            Console.WriteLine($"PASS roster index, sparse IDs, failed insertions, {Limit.Contacts} actors, " +
                $"{commands} same-tick orders, scan parity, restore, branch, casualty and fresh match");
        }
    }
}
