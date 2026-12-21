#nullable enable
using System;
using System.Linq;

namespace Crossing
{
    public sealed partial class Duel
    {
        // Test setup only. The last two yards are out of range of each other.
        // One bank has its rear gun, one final ore unit and one study fee.
        internal int StageLastYard(int seat, int project)
        {
            using var edit = new Scenario.Edit(this);
            units.Clear();
            int yard = ExtraWorks(seat);
            ExtraWorks(1 - seat);
            int pad = RidgeLayout.HomePost(homePads[seat]);
            RidgeAdd(seat, Hull.Tower, layout.Pad(pad)).Pad = pad;
            stock[1 - seat] = rare[1 - seat] = 0;
            stock[seat] = Config.ProjectAlloy(project);
            rare[seat] = Config.ProjectRare(project);
            study[seat].Delivered = Config.RequiredAlloy(project);
            study[seat].Rare = Config.RequiredRare(project);
            for (int i = 0; i < mined.Length; i++) mined[i] = Config.Deposit(i);
            mined[RidgeLayout.Mine(seat)]--;
            RefreshSeams();
            return yard;
        }
    }

    public static partial class DuelChecks
    {
        // Invoke RecoveryEdges() after GridChecks() in RidgeFocus.
        internal static void RecoveryEdges()
        {
            const int project = 1;
            int price = RidgeConfig.Default.Price(Hull.Worker);
            var rules = Preset((GridField("doctrine.alloy"), price));
            for (int seat = 0; seat < RidgeCapacity.PairedSeats; seat++)
            {
                var d = Match(rules);
                int lab = d.StageLastYard(seat, project);
                int node = RidgeLayout.Mine(seat);
                DuelView View() => d.View(seat);
                Contact Yard() => Actor(d, seat, lab);
                var opening = View();
                Require(opening.Remaining[node] == 1 && opening.Stock == price,
                    "Recovery needs a visible final fragment and exactly one worker fee");

                // One depot cannot supply this study. Its refund is the only way out.
                Order(d, seat, Maneuver.Grid, 0, RidgeGrid.Research);
                Order(d, seat, Maneuver.Research, lab, project);
                d.Step();
                var held = ShelterPacket(d, seat);
                Require(held.Winner < 0 && !held.DeadPosition && held.Stock == 0 &&
                    held.ResearchTicks == rules.ProjectTicks(project) && Yard().GridHeld == RidgeGrid.Compute &&
                    !d.Apply(1 - seat, new Directive(Maneuver.CancelResearch, lab)),
                    "Suspended research advanced, drew, or yielded to the opponent");
                Order(d, seat, Maneuver.CancelResearch, lab);
                d.Step();
                Require(d.Winner < 0 && View().Stock == price && View().Rare == opening.Rare &&
                    !d.Apply(seat, new Directive(Maneuver.CancelResearch, lab)),
                    "Refund must restore a legal purchase exactly once before the draw check");

                // Defence consumes the yard's power. Reprioritise the paid ticket.
                Order(d, seat, Maneuver.Grid, 0, RidgeGrid.Defence);
                Order(d, seat, Maneuver.Train, lab, (int)Hull.Worker);
                var ticket = Yard().Jobs.Single();
                d.Step();
                Require(d.Winner < 0 && View().Stock == 0 && Yard().GridHeld == RidgeGrid.Power &&
                    Yard().QueueTicks == ticket.Duration, "Unpowered last ticket advanced or ended play");
                Order(d, seat, Maneuver.Grid, 0, RidgeGrid.Production);
                Advance(d, ticket.Duration + ticket.DeployTicks);
                int worker = Own(d, seat, Hull.Worker).Id;
                Require(Yard().Queued == 0 && View().Stock == 0, "Grid switch replaced or rebilled the ticket");

                // Divert the last physical load into shelter before it can pay.
                Order(d, seat, Maneuver.Gather, worker, node);
                int travelBudget = 30 * Duel.Rate;
                Until(d, travelBudget + rules.GatherTicks, () => Actor(d, seat, worker).Cargo == 1,
                    "New worker missed the final partial load");
                Order(d, seat, Maneuver.Shelter, worker, lab);
                Until(d, travelBudget, () => View().Residents.Any(r => r.Id == worker && r.Host == lab),
                    "Loaded last worker never reached the yard");
                d.Step();
                var inside = ShelterPacket(d, seat);
                Require(inside.Winner < 0 && !inside.DeadPosition && inside.Stock == 0 &&
                    inside.Remaining[node] == 0 && inside.Units.All(c => !RidgeStats.Mobile(c.Kind)) &&
                    ShelterPacket(d, 1 - seat).Residents.Length == 0,
                    "An exhausted seam and last resident caused a draw, early payment or disclosure");
                Order(d, seat, Maneuver.Evacuate, lab, worker);
                d.Step();
                Require(View().Residents.Length == 0 && Actor(d, seat, worker).Cargo == 1,
                    "Evacuation lost identity or cargo");
                Order(d, seat, Maneuver.Gather, worker, node);
                Until(d, travelBudget, () => View().Stock > 0, "Empty seam prevented a loaded return");
                var paid = ShelterPacket(d, seat);
                Require(paid.Winner < 0 && paid.Stock == 1 && paid.Delivered == opening.Delivered + 1 &&
                    Actor(d, seat, worker).Cargo == 0 && !d.Apply(seat, new Directive(Maneuver.Gather, worker, node)),
                    "Final delivery must pay once at default processing and leave the seam empty");
                Order(d, seat, Maneuver.Concede, 0);
                Require(d.Winner == 1 - seat && !View().DeadPosition, "Player resolution lost to a draw");
            }
            Console.WriteLine("PASS both banks: last study refund, grid recovery, housed final load, empty return and concession");
        }
    }
}
