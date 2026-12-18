#nullable enable
using System;
using System.Linq;

namespace Crossing
{
    public sealed partial class Duel
    {
        // A copy with the same public fields would pass an ID comparison.
        // Retain the actual reference only inside the test assembly.
        internal Func<bool> TrackDonor(int id)
        {
            var actor = Find(id) ?? throw new InvalidOperationException("Missing donor");
            return () => ReferenceEquals(Find(id), actor);
        }
    }

    public static partial class DuelChecks
    {
        private static void TrainingChecks()
        {
            var setup = Preset((GridField("startAlloy"), 0), (GridField("startingWorkers"), 1),
                (GridField("startingGuards"), 1), (GridField("deployTicks"), 3), (GridField("fog"), 0));
            foreach (int seat in new[] { 0, 1 })
            {
                var d = Match(setup);
                int works = Own(d, seat, Hull.Base).Id;
                int guard = Own(d, seat, Hull.Patrol).Id;
                d.StrikeSite(Own(d, seat, Hull.Worker).Id);
                d.Step();
                d.StageDoor(works, guard);
                var veteran = Actor(d, seat, guard);
                var sameActor = d.TrackDonor(guard);
                Require(sameActor() && RidgeEconomy.RetrainId(d.View(seat)) == guard,
                    "Expected an eligible stranded guard");
                Order(d, seat, Maneuver.Train, works, (int)Hull.Worker, guard);
                d.Step();
                var ticket = ShelterPacket(d, seat).Units.Single(c => c.Id == works).Jobs.Single();
                Require(ticket.Id > 0 && ticket.DonorId == guard && ticket.Kind == Hull.Worker &&
                    ticket.Alloy == 0 && ticket.Rare == 0 && !ticket.Returning && !sameActor() &&
                    d.View(seat).Units.All(c => c.Id != guard) &&
                    ShelterPacket(d, 1 - seat).Units.Single(c => c.Id == works).Jobs.Length == 0,
                    "Refit failed to sequester the exact crew privately");

                var plugs = d.PlugDoors(works);
                var cancel = new Directive(Maneuver.CancelJob, works, ticket.Id);
                Require(!d.Apply(1 - seat, cancel) && d.Apply(seat, cancel) && !d.Apply(seat, cancel),
                    "Another owner or a repeated cancellation could return the donor");
                d.Step();
                var blocked = ShelterPacket(d, seat);
                var held = blocked.Units.Single(c => c.Id == works);
                var returning = held.Jobs.Single();
                Require(held.State == Work.Blocked && held.QueueTicks == 0 && held.DeployTicks == 0 &&
                    returning.Id == ticket.Id && returning.DonorId == guard && returning.Returning &&
                    blocked.Cancelled.Id == ticket.Id && blocked.Cancelled.DonorId == guard &&
                    blocked.Cancelled.Returning && ShelterPacket(d, 1 - seat).Cancelled.Id == 0 &&
                    !ticket.Returning && !sameActor() && d.View(seat).Stock == 0 &&
                    d.View(seat).Units.All(c => c.Id != guard) && !d.Apply(seat, cancel),
                    "Blocked refit cancellation lost the slot, cloned the donor or minted stock");

                d.StrikeSite(plugs[0]);
                d.Step();
                var back = ShelterPacket(d, seat).Units.Single(c => c.Id == guard);
                Require(sameActor() && back.Seat == seat && back.Kind == veteran.Kind &&
                    back.Health == veteran.Health && back.Veteran == veteran.Veteran &&
                    Actor(d, seat, works).Queued == 0 && !d.Apply(seat, cancel) &&
                    d.View(seat).Stock == 0 && d.View(seat).Rare == setup.StartRare &&
                    d.View(seat).Units.Where(c => c.Seat == seat && c.Kind == Hull.Worker)
                        .All(c => plugs.Contains(c.Id)), "Reopened exit replaced the donor or paid twice");
            }
            Console.WriteLine("PASS both banks: private refit donor, one cancellation, blocked return and same veteran on release");
        }
    }
}
