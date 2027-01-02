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
            foreach (int seat in new[] { 0, 1 })
                TrainingChecksArm(seat);
            Console.WriteLine("PASS both banks: private refit donor, one cancellation, blocked return and same veteran on release");
            UnattendedMuster();
            foreach(int seat in new[]{0,1})
                ConstructionMusterArm(seat);
            Console.WriteLine("PASS blocked automatic post, paid hold and actual guard departure on both banks");
        }

        internal sealed record TrainingChecksArmOutputs();

        private static void TrainingChecksArm(int seat)
        {
            string __preparedRecipe=seat switch
            {
                0 => "training-checks-arm-0",
                1 => "training-checks-arm-1",
                _ => throw new ArgumentOutOfRangeException("prepared variant")
            };
            var (d,values)=Scenario.Situation.LoadTimeline<TrainingChecksArmOutputs>(__preparedRecipe);
            using var __assertions=Scenario.Situation.PreparationAssertions(__preparedRecipe);
            var setup=d.Config;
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
                Scenario.ObserveOutcome($"TrainingChecks/seat-{seat}",new {
                    Seat=seat,Tick=d.Tick,DonorId=ticket.DonorId,ReturnedId=back.Id,TicketId=ticket.Id,
                    Actor(d,seat,works).Queued,ReturnedStock=d.View(seat).Stock,
                    DonorPreserved=sameActor(),ReturningWhileBlocked=returning.Returning
                },"RIDGE_SCENARIOS.DuelChecks.TrainingChecks");
        }

        // An authorized order can overlap a future site. Automatic parking
        // and AI guard duty must then leave room for the paid foundation.
        internal sealed record ConstructionMusterArmOutputs();

        private static void ConstructionMusterArm(int seat)
        {
            string __preparedRecipe=seat switch
            {
                0 => "construction-muster-arm-0",
                1 => "construction-muster-arm-1",
                _ => throw new ArgumentOutOfRangeException("prepared variant")
            };
            var (game,values)=Scenario.Situation.LoadTimeline<ConstructionMusterArmOutputs>(__preparedRecipe);
            using var __assertions=Scenario.Situation.PreparationAssertions(__preparedRecipe);
                var first=game.View(seat);
                var crew=Own(game,seat,Hull.Worker);
                var guard=Own(game,seat,Hull.Patrol);
                var map=first.Layout;
                bool Vacant(RidgeSite site) =>
                    game.OpenForStage(guard.Id,site.X,site.Y) &&
                    RidgeSiting.WorkFaces(map,site).Any(p=>game.OpenForStage(crew.Id,p.X,p.Y)) &&
                    Enumerable.Range(0,RidgeLayout.BerthCount).Select(site.Muster).Any(p=>
                        !RidgeConvoy.Blocks(site,guard.Kind,p.X,p.Y) && game.OpenForStage(guard.Id,p.X,p.Y) &&
                        RidgeConvoy.Clear(map,guard.Kind,site.X,site.Y,p.X,p.Y));
                var point=LotPoint(game,seat,crew.Id,Hull.Tower,0,suitable:Vacant);
                var lot=RidgeSiting.Site(map,0,seat,Hull.Tower,point.X,point.Y);
                var face=RidgeSiting.WorkFaces(map,lot).First(p=>game.OpenForStage(crew.Id,p.X,p.Y));
                // Stage an already occupied stand and an adjacent worker.
                // All placement, clearance and construction use live orders.
                game.StageReach(guard.Id,point);
                game.StageReach(crew.Id,face);
                int stock=game.View(seat).Stock;
                Order(game,seat,Maneuver.PlaceTower,crew.Id,point.X,point.Y);
                Advance(game,Duel.Rate);
                var held=Actor(game,seat,crew.Id);
                Require(held.RouteHeld && held.FoundationId==0 && held.Standby==Standby.NoLane &&
                    held.PaidAlloy==game.Config.Price(Hull.Tower) && game.View(seat).Stock==stock-held.PaidAlloy &&
                    At(Actor(game,seat,guard.Id),point) && game.View(1-seat).Units.All(c=>c.Id!=crew.Id),
                    "An occupied site moved an unordered guard, lost escrow or exposed the crew");
                // One ordinary controller decision must move the blocker.
                Until(game,Duel.Rate*10,()=>game.Config.PlanDue(game.Tick),"No controller planning turn");
                game.Think(seat);
                var moving=Actor(game,seat,guard.Id);
                Require(moving.State==Work.Move &&
                    !lot.Blocks(moving.TargetX,moving.TargetY,map.Scale.Wall(guard.Kind)),
                    $"Automatic guard stayed on its own paid site, seat {seat} at {point}");
                Until(game,game.Config.Duration(Hull.Tower)+Duel.Rate*20,()=>
                    game.View(seat).Units.Any(c=>c.Seat==seat && c.Kind==Hull.Tower &&
                        At(c,point) && c.BuildTicks==0),"Paid tower never opened after the guard moved");
                Require(!Actor(game,seat,crew.Id).Placement && Actor(game,seat,crew.Id).PaidAlloy==0,
                    "Completed work retained the private claim");
        }

        // On the occupied east frontage the first unissued worker used
        // to stand in the doorway. Twelve such releases blocked order 29.
        internal sealed record UnattendedMusterOutputs();

        private static void UnattendedMuster()
        {
            var (d,values)=Scenario.Situation.LoadTimeline<UnattendedMusterOutputs>("unattended-muster");
            using var __assertions=Scenario.Situation.PreparationAssertions("unattended-muster");
            const int seat=1, recruits=29;
            var opening=d.View(seat);
            var post=Own(d,seat,Hull.Base);
            var site=new RidgeSite(post);
            var primary=Enumerable.Range(0,RidgeLayout.BerthCount).Select(site.Muster).ToArray();
            var doors=Enumerable.Range(0,RidgeSite.ExitCount).Select(site.Exit).ToArray();
            int count=opening.Units.Count(u=>u.Seat==seat && u.Kind==Hull.Worker);
            int cycle=d.Config.Duration(Hull.Worker)+d.Config.DeployTicks;
            // Keep all 29 paid releases. On open ground the nominal ranks
            // can hold more than 29, so continue to two actual overflow
            // assignments within this same roster and opening stock.
            int available=Math.Min(d.Config.Capacity-opening.Units.Count(u=>u.Seat==seat && RidgeStats.Mobile(u.Kind)),
                opening.Stock/d.Config.Price(Hull.Worker));
            int issued=0;
            var moved=new System.Collections.Generic.List<(int Id,(int X,int Y) Goal)>();
            for(int i=1;i<=recruits || i<=available && moved.Count<2;i++)
            {
                Order(d,seat,Maneuver.Train,post.Id,(int)Hull.Worker);
                issued=i;
                Advance(d,cycle);
                Until(d,cycle,()=>Actor(d,seat,post.Id).Queued==0,$"Unattended HQ stalled at worker {i}");
                var view=d.View(seat);
                var workers=view.Units.Where(u=>u.Seat==seat && u.Kind==Hull.Worker).ToArray();
                var child=workers.MaxBy(u=>u.Id)!;
                var goal=(X:child.TargetX,Y:child.TargetY);
                Require(workers.Length==count+i && view.Stock==opening.Stock-i*d.Config.Price(Hull.Worker) &&
                    !Actor(d,seat,post.Id).HasRally && doors.Contains((child.X,child.Y)),
                    $"Unattended worker {i} missed the door, payment or identity check");
                if(primary.Contains(goal) || At(child,goal)) continue;
                Require(child.State==Work.Move && !doors.Contains(goal) &&
                    RidgeConvoy.Clear(view.Layout,child.Kind,child.X,child.Y,goal.X,goal.Y) &&
                    !d.View(1-seat).Units.Any(c=>c.Id==child.Id),
                    $"Invalid or disclosed overflow destination for {child.Id}");
                moved.Add((child.Id,goal));
            }
            Require(moved.Count>=2,$"Only {moved.Count} overflow destinations after {issued} paid workers");
            Require(moved.Select(v=>v.Goal).Distinct().Count()==moved.Count,
                $"Conflicting overflow destinations after {issued} workers: {string.Join(", ",moved)}");
            Until(d,cycle*4,()=>moved.Any(v=>At(Actor(d,seat,v.Id),v.Goal)),
                "No worker physically reached a new muster point");
            Console.WriteLine($"PASS unattended HQ {post.Id}: {issued} paid workers, {moved.Count} additional stands");
        }
    }
}
