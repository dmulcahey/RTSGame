#nullable enable
using System;
using System.Linq;

namespace Crossing
{
    public sealed partial class Duel
    {
        // Test setup only. The last two yards are out of range of each other.
        // One bank has its rear gun, one final ore unit and one study fee.
        internal int StageLastYard(int seat, int project,(int X,int Y) tower)
        {
            using var edit = new Scenario.Edit(this);
            // Reuse the actual surveyed home plots for the last depots.
            var homes=units.Where(u=>u.Kind==Hull.Base).OrderBy(u=>u.Seat)
                .Select(u=>(X:u.MapX,Y:u.MapY)).ToArray();
            units.Clear();
            RefreshBuildings();
            int yard=StageLandmarkActor(seat,Hull.Depot,homes[seat].X,homes[seat].Y);
            StageLandmarkActor(1-seat,Hull.Depot,homes[1-seat].X,homes[1-seat].Y);
            StageLandmarkActor(seat,Hull.Tower,tower.X,tower.Y);
            GridAllocate();
            stock[1 - seat] = rare[1 - seat] = 0;
            stock[seat] = Config.ProjectAlloy(project);
            rare[seat] = Config.ProjectRare(project);
            study[seat].Delivered = Config.RequiredAlloy(project);
            study[seat].Rare = Config.RequiredRare(project);
            int last=RidgeLayout.HomeNode(homePads[seat]);
            // Exhaust the exact host draw, including its private yields.
            for (int i=0; i<layout.SiteTotal; i++) mined[i]=InitialDeposit(layout,Config,i,SeatCount);
            if(mined[last]<=0) throw new InvalidOperationException("Missing viable home deposit");
            mined[last]--;
            RefreshSeams();
            if (remaining.Length!=layout.SiteTotal || remaining[last]!=1 || remaining.Sum()!=1)
                throw new InvalidOperationException("Last-yard recovery requires exactly one raw fragment");
            return yard;
        }
    }

    public static partial class DuelChecks
    {
        private const int RecoveryEdgesProject=1;
        internal sealed record RecoveryEdgesInputs(int Seat,int Lab,int Node);

        private static RidgeConfig RecoveryEdgesRules() =>
            Preset((GridField("doctrine.alloy"),RidgeConfig.Standard.Price(Hull.Worker)));

        internal static (Duel Game,RecoveryEdgesInputs Inputs) AuthorRecoveryEdges(int seat)
        {
            var survey=Scenario.Situation.Proposals(RidgeMap.Reference);
            var d=Scenario.Open(Arena.Ridge,Side.FarShore,Side.Custodians,RecoveryEdgesRules(),survey:survey);
            if(d.Recording==null) Scenario.Record(d);
            Require(d.Apply(0,Ready) && d.Apply(1,Ready) && d.AllActiveSeatsReady,"Last-yard readiness");
            var tower=LotPoint(d,seat,Own(d,seat,Hull.Worker).Id,Hull.Tower,seat==0?1:-1);
            int lab=d.StageLastYard(seat,RecoveryEdgesProject,tower);
            return (d,new RecoveryEdgesInputs(seat,lab,RidgeLayout.HomeNode(d.View(seat).HomePad)));
        }

        internal static bool AtRecoveryEdgesCut(Duel d,RecoveryEdgesInputs inputs,int seat)
        {
            if(inputs.Seat!=seat || d.SourceSeed!=0 || d.Tick!=0 || !d.AllActiveSeatsReady || !d.StagedSource || d.Solo || d.Paused ||
                d.Winner!=RidgeOutcome.Playing || !d.Config.Equals(RecoveryEdgesRules())) return false;
            var v=d.View(seat);
            return inputs.Node==RidgeLayout.HomeNode(v.HomePad) && v.Remaining[inputs.Node]==1 &&
                v.Stock==d.Config.Price(Hull.Worker) && v.Rare==d.Config.ProjectRare(RecoveryEdgesProject) &&
                v.Research==0 && v.ReportedContact(inputs.Lab) is { Kind:Hull.Depot,BuildTicks:0 } lab && lab.Seat==seat &&
                v.Units.Count(c=>c.Seat==seat)==2 && v.Units.Any(c=>c.Seat==seat && c.Kind==Hull.Tower) &&
                d.View(1-seat).Units.Count(c=>c.Seat==1-seat)==1;
        }

        internal static void VerifyRecoveryEdgesHistory(Duel d,RecordedMatch cut)
        {
            Require(cut.StartTick==0 && cut.EndTick==d.Tick && cut.InputCount==3 && cut.Staged,
                "Changed last-yard readiness and staging prefix");
            for(int seat=0;seat<RidgeCapacity.PairedSeats;seat++)
            {
                var ready=cut.Input(seat);
                Require(ready.Tick==0 && ready.Seat==seat && ready.Origin==InputOrigin.Player &&
                    ready.Accepted && ready.Order.Same(Ready),"Missing last-yard readiness");
            }
            var yard=cut.Input(2);
            Require(yard.Tick==0 && yard.Origin==InputOrigin.Fixture && yard.Accepted,"Missing last-yard staging");
        }

        // Invoke RecoveryEdges() after GridChecks() in RidgeFocus.
        internal static void RecoveryEdges()
        {
            const int project = RecoveryEdgesProject;
            int price = RidgeConfig.Standard.Price(Hull.Worker);
            RidgeMap? ground=null;
            for (int seat = 0; seat < RidgeCapacity.PairedSeats; seat++)
            {
                string leaf=$"RecoveryEdges/seat-{seat}";
                var (d,inputs)=Scenario.Situation.Load<RecoveryEdgesInputs>($"ending-recovery-{seat}",
                    startGameplay:false,openingTerrain:ground);
                Require(AtRecoveryEdgesCut(d,inputs,seat),"Changed last-yard recovery start");
                ground??=d.CheckpointTerrain.DepositGround();
                var rules=d.Config;
                int lab=inputs.Lab,node=inputs.Node;
                DuelView View() => d.View(seat);
                Contact Yard() => Actor(d, seat, lab);
                var opening = View();
                Require(opening.Remaining[node] == 1 && opening.Stock == price,
                    $"Seat {seat} needs one visible raw fragment and worker fee, got {opening.Remaining[node]}, {opening.Stock}");

                // One depot cannot supply this study. Its refund is the only way out.
                using var gameplay=Scenario.TimedGameplay(d,leaf);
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
                if(View().Own==Side.FarShore)
                    Order(d,seat,Maneuver.Found,0,(int)WorksAction.Commission);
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
                ObserveEnding(leaf,View());
                Console.WriteLine($"PASS Ending {leaf}");
            }
            Console.WriteLine("PASS both banks: last study refund, grid recovery, housed final load, empty return and concession");
        }
    }
}
