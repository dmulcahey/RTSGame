#nullable enable
using System;
using System.Linq;

namespace Crossing
{
    public sealed partial class Duel
    {
        // Compare the actual planner inputs against a direct scan of the
        // private report and the host's relationships. Preserve report order.
        internal void CheckBotContacts(DuelView view)
        {
            CheckViewerRows(view);
            using var plan=new RidgeOpponent.Decision(view,BotOrder);
            var enemies=view.Units.Where(c=>Hostile(view.Seat,c.Seat)).ToArray();
            if(!plan.Team.SequenceEqual(view.Units.Where(c=>c.Seat==view.Seat)) ||
                !plan.Seen.SequenceEqual(enemies) ||
                !plan.Guns.SequenceEqual(enemies.Where(c=>c.BuildTicks==0 && Config.Damage(c.Kind)>0)))
                throw new Exception($"Wrong planner contacts for seat {view.Seat} at tick {view.Tick}");
        }
    }

    public static partial class DuelChecks
    {
        internal static void RosterAIOrders()
        {
            const int seats=RidgeCapacity.Participants;
            CheckControllerOrders(ActiveRoster(100,seats,2),allBots:true);
            var mixed=MatchFixtures.Open(new RidgeRoster(MatchFixtures.People(seats,mixed:true)));
            using(var history=Scenario.Record(mixed,watch:true))
            {
                ReadyHumans(mixed);
                mixed.WatchTick();
                mixed.WatchTick();
                CheckControllerOrders(history.Capture(),allBots:false);
            }

            var first=BotFocus(sameCloser:true,hiddenDirection:1);
            var hidden=BotFocus(sameCloser:true,hiddenDirection:-1);
            Require(first.Report.SequenceEqual(hidden.Report) && first.Commands.SequenceEqual(hidden.Commands) &&
                first.Memory.SequenceEqual(hidden.Memory),"Unseen movement influenced AI orders or memory");
            BotFocus(sameCloser:false,hiddenDirection:1);
            Console.WriteLine("PASS 100 active actors across eight AI seats, mixed controllers, private orders and multi-hostile focus");
        }

        private static void ReadyHumans(Duel game)
        {
            for(int seat=0;seat<game.SeatCount;seat++)
                if(game.Participants[seat].Controller==RidgeController.Human) Scenario.Order(game,seat,Ready);
        }

        // Inspect both sides of the first planning cut. A Commit, a decision
        // marker or a rejected or redundant order cannot satisfy this check.
        private static void CheckControllerOrders(RecordedMatch match,bool allBots)
        {
            int tick=match.Inputs.First(i=>i.Origin==InputOrigin.Decision).Tick;
            var before=match.Fork(tick,match.Position(tick,true));
            var after=match.Fork(tick);
            Require(tick>0 && before.BothReady && !before.Participants.Paired &&
                before.SeatCount==RidgeCapacity.Participants,"Missing live roster decision");
            int bots=0;
            for(int seat=0;seat<before.SeatCount;seat++)
            {
                var inputs=match.Inputs.Where(i=>i.Seat==seat && i.Tick==tick &&
                    i.Origin is InputOrigin.Controller or InputOrigin.Decision).ToArray();
                if(before.Participants[seat].Controller==RidgeController.Human)
                {
                    Require(inputs.Length==0,$"AI acted for human seat {seat}");
                    continue;
                }
                ++bots;
                var view=before.View(seat);
                before.CheckBotContacts(view);
                var changed=after.View(seat);
                bool attacked=false,gathered=false;
                foreach(var input in inputs.Where(i=>i.Origin==InputOrigin.Controller))
                {
                    var order=input.Order;
                    if(order.Action is not (Maneuver.Attack or Maneuver.Gather)) continue;
                    var actor=view.ReportedContact(order.Unit);
                    var updated=changed.ReportedContact(order.Unit);
                    Require(actor?.Seat==seat && updated?.Seat==seat,$"Seat {seat} ordered another owner's crew");
                    if(order.Action==Maneuver.Attack)
                    {
                        Require(view.ReportedContact(order.X) is Contact target && view.Hostile(target.Seat),
                            $"Seat {seat} ordered an attack on undisclosed or protected actor {order.X}");
                        attacked|=input.Accepted && actor!.AttackId!=order.X && updated!.AttackId==order.X;
                    }
                    else gathered|=input.Accepted && actor!.NodeId!=order.X && updated!.NodeId==order.X;
                }
                Require(inputs.Count(i=>i.Origin==InputOrigin.Decision)==1 && (attacked || !allBots && gathered),
                    $"Seat {seat} did not execute a post-commit order at tick {tick}");
            }
            Require(allBots ? bots==before.SeatCount : bots>0 && bots<before.SeatCount,"Wrong controller mix");
        }

        // All guards stand on the same open span. A teammate and a neutral
        // are closer than either enemy. Keep actor IDs and insertion order
        // fixed while swapping which hostile is nearer.
        private static (byte[] Report,(Directive,bool)[] Commands,byte[] Memory) BotFocus(
            bool sameCloser,int hiddenDirection)
        {
            const int shooter=3,same=0,other=4,ally=5,neutral=2,hidden=6;
            var people=MatchFixtures.People(RidgeCapacity.Participants);
            foreach(int seat in new[]{shooter,ally,neutral})
            {
                var p=people[seat];
                int truce=seat==shooter ? 1<<neutral : seat==neutral ? 1<<shooter : 0;
                people[seat]=new RidgeParticipant(seat,seat==ally ? shooter : seat,p.Faction,
                    seat==shooter ? RidgeController.Computer : RidgeController.Human,p.Bank,truce);
            }
            var game=MatchFixtures.Open(new RidgeRoster(people));
            ReadyHumans(game);
            game.WatchTick();
            int gap=game.Scale.Gap(Hull.Patrol,Hull.Patrol);
            int gun=game.StageRosterGun(shooter,0,automatic:true);
            int friend=game.StageRosterGun(ally,gap);
            int bystander=game.StageRosterGun(neutral,-gap);
            int a=game.StageRosterGun(same,-(sameCloser ? 2 : 3)*gap);
            int b=game.StageRosterGun(other,(sameCloser ? 3 : 2)*gap);
            int unseen=game.StageRosterGun(hidden,hiddenDirection*(game.Config.Sight(Hull.Patrol)+gap));
            game.Inherit(true,game.SourceSeed);
            var view=game.View(shooter);
            game.CheckBotContacts(view);
            Require(view.Config.Fog && view.Friendly(ally) && !view.Hostile(neutral) && !view.Friendly(neutral) &&
                view.Hostile(same) && view.Hostile(other) && view.Hostile(hidden) &&
                view.Own==view.FactionOf(same) && view.Own!=view.FactionOf(other) &&
                view.ReportedContact(unseen)==null && game.View(hidden).ReportedContact(unseen)!=null &&
                new[]{friend,bystander,a,b}.All(id=>view.ReportedContact(id)!=null),
                "Focus fixture did not establish two hostile choices and a hidden guard");
            var report=SeatPacket(view);
            using var journal=Scenario.Record(game,watch:true);
            game.WatchTick();
            var inputs=journal.Capture().Inputs.Where(i=>i.Seat==shooter).ToArray();
            var commands=inputs.Where(i=>i.Origin==InputOrigin.Controller).Select(i=>(i.Order,i.Accepted)).ToArray();
            int expected=sameCloser ? a : b;
            var focus=commands.Single(i=>i.Order.Unit==gun && i.Order.Action==Maneuver.Attack);
            Require(focus.Accepted && focus.Order.X==expected &&
                game.View(shooter).Events.Any(e=>e.Source==gun && e.Target==expected && e.Damage>0),
                $"Guard {gun} chose {focus.Order.X} instead of visible enemy {expected}");
            return (report,commands,inputs.Single(i=>i.Origin==InputOrigin.Decision).Data!);
        }
    }
}
