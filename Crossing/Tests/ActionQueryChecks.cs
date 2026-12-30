#nullable enable
using System;
using System.Linq;

namespace Crossing
{
    public static partial class DuelChecks
    {
        // Read a normal preview, ask the simulation on the same cut, then
        // take the actual order path. Failed requests must leave it untouched.
        internal static void ActionQueryChecks()
        {
            GatherWhileCarrying();
            void CheckOrder(Duel d,int seat,int actor,FieldOp op,int target,bool allowed)
            {
                byte[] before=d.SaveState();
                var command=new Directive(Maneuver.Operate,actor,(int)op,target);
                var report=d.View(seat);
                var reports=d.ReportConstructions;
                var query=new RuleQuery(d,seat);
                string preview=RidgeActions.Need(report,report.ReportedContact(actor)!,command);
                string live=RidgeActions.Need(query,query.Contact(actor)!,command);
                Require((preview=="")==allowed && live==preview &&
                    query.Supplies==(report.PowerSupply,report.ComputeSupply) &&
                    before.SequenceEqual(d.SaveState()),$"Field query {op} changed preview, grid or state: {live}");
                Require(d.Apply(seat,command)==allowed && d.ReportConstructions==reports,
                    $"Authority disagrees on {op} or created a full report");
            }

            var (freight,mover,crane,_,lot)=ProjectRoad(0,Hull.Mover);
            CheckOrder(freight,0,mover,FieldOp.MoveShop,crane,false);
            CheckOrder(freight,0,mover,FieldOp.MoveShop,lot,true);
            CheckOrder(freight,0,mover,FieldOp.MoveShop,lot,false);
            var (power,car,_,_,_)=ProjectRoad(1,Hull.Procession);
            CheckOrder(power,1,car,FieldOp.Service,0,true);

            var survey=RidgeMap.Generate(68231,false);
            int grove=CuttingStand(survey,0);
            var forest=CutBoard(survey);
            int worker=AtWood(forest,survey,0,grove,2100);
            var visible=RidgeFelling.Preview(forest.View(0),worker,grove);
            var forestReports=forest.ReportConstructions;
            Require(visible.Allowed && visible.Equals(RidgeFelling.Preview(new RuleQuery(forest,0),worker,grove)),
                "Visible cutting assignment disagrees with desk");
            var rival=new RuleQuery(forest,1);
            Require(!rival.StandingGrove(grove) && rival.Contact(worker)==null &&
                !RidgeFelling.Preview(rival,worker,grove).Allowed &&
                !forest.Apply(1,new Directive(Maneuver.ClearSite,worker,grove)),"Concealed worker or grove leaked through felling");
            Require(forest.Apply(0,new Directive(Maneuver.ClearSite,worker,grove)) &&
                forest.ReportConstructions==forestReports &&
                RidgeFelling.Preview(forest.View(0),worker,grove).Equals(visible),"Accepted edge was not reserved");

            // Only one valid member. The other worker is a reservation, the
            // base cannot march and the rival's ID contributes no order.
            var game=CapacityGame(CapacityRules(("fog",1)),solo:false);
            CapacityStart(game);
            var view=game.View(0);
            var hands=view.Units.Where(c=>c.Seat==0 && c.Kind==Hull.Worker).Take(2).ToArray();
            int rivalId=Own(game,1,Hull.Worker).Id, hq=Own(game,0,Hull.Base).Id;
            int x=hands[1].TargetX,y=hands[1].TargetY;
            Require(view.ReportedContact(rivalId)==null && !view.Layout.Blocked(x,y),"Army query fixture");
            var expected=RidgeFormation.Prepare(view,new[]{hands[0]},x,y,RidgeFormation.DefaultPitch);
            var frame=MarchGroup(1,1,new[]{hands[0].Id,hq,rivalId},x,y);
            var armyReports=game.ReportConstructions;
            var receipt=new RidgeArmyGesture.Session(game,0,ArmyEpoch).Receive(frame);
            Require(receipt!=null && game.ReportConstructions==armyReports && expected.Assigned.Count==1 &&
                (expected.Assigned[0].X!=x || expected.Assigned[0].Y!=y) &&
                receipt.Plan.Assigned.SequenceEqual(expected.Assigned) &&
                receipt.Plan.Displaced.SequenceEqual(expected.Displaced) &&
                receipt.Plan.Unassigned.SequenceEqual(expected.Unassigned) &&
                receipt.Outcomes.Count(o=>o.Reason==RidgeReason.Unavailable && (o.Unit==hq || o.Unit==rivalId))==2,
                "Army query leaked a member or dropped a reservation");
            Console.WriteLine("PASS live field actions, grid, felling and formation agree with private previews");
        }

        // The courier fixture stages a gun and a clear work face only. Buy
        // the pack through service and challenge both command entry points
        // while the courier is still travelling, so Append would really queue.
        private static void GatherWhileCarrying()
        {
            foreach(int seat in new[]{0,1})
            {
                // Both seats must be legitimate player-packet recipients.
                var game=CourierBoard(seat,out int courier,out int gun,solo:false);
                var start=game.View(seat);
                var empty=start.ReportedContact(courier)!;
                int node=RidgeLayout.HomeNode(start.HomePad);
                Require(RidgeStanding.WorkerGatherEligibility(start,empty,node)=="","Ordinary worker refused");
                Order(game,seat,Maneuver.Resupply,courier,gun);
                Advance(game,game.Config.PackTicks);
                var paid=game.CaptureCheckpoint();
                game=paid.Restore();
                using var recording=Scenario.Record(game,1,1);
                var report=game.View(seat);
                var loaded=report.ReportedContact(courier)!;
                var other=report.Units.First(c=>c.Seat==seat && c.Id!=courier && c.Kind==Hull.Worker);
                Require(loaded.ResupplyId==gun && loaded.AmmoPack==game.Config.Magazine &&
                    other.AmmoPack==0 && report.Remaining[node]>0,"Missing live courier or worker control");
                var prior=SeatPacket(report,out var wire);
                void CheckCut(DuelView cut)
                {
                    var carrier=cut.ReportedContact(courier)!;
                    var hand=cut.ReportedContact(other.Id)!;
                    Require(!RidgeStanding.CanSetDuty(cut,carrier,Duty.Alloy) &&
                        !RidgeStanding.CanSetDuty(cut,carrier,Duty.Rare) &&
                        RidgeStanding.CanSetDuty(cut,carrier,Duty.Service) &&
                        RidgeStanding.CanSetDuty(cut,hand,Duty.Alloy) &&
                        RidgeStanding.CanSetDuty(cut,hand,Duty.Rare) &&
                        !RidgeStanding.CanSetDuty(cut,empty,Duty.Alloy) &&
                        RidgeStanding.CanSetDuty(start,empty,Duty.Alloy),
                        "Standing choices lost the paid pack, eligible hand or held cut");
                    Require(RidgeStanding.WorkerGatherEligibility(cut,carrier,node).Contains("ammunition") &&
                        RidgeStanding.WorkerGatherEligibility(cut,hand,node)=="" &&
                        RidgeStanding.WorkerGatherEligibility(cut,hand,-1)!="" &&
                        RidgeStanding.WorkerGatherEligibility(cut,hand,cut.Layout.SiteTotal)!="" &&
                        RidgeStanding.WorkerGatherEligibility(cut,empty,node)!="" &&
                        RidgeStanding.WorkerGatherEligibility(start,empty,node)=="",
                        "Worker eligibility lost current cargo, authorized membership or a held reader");
                }
                CheckCut(report);
                CheckCut(wire);
                Require(!RidgeStanding.CanSetDuty(game.View(1-seat),other,Duty.Alloy) &&
                    !RidgeStanding.CanSetDuty(report,other,Duty.ReturnOnContact),
                    "Foreign report or mismatched worker role enabled standing duty.");
                if(seat==0) StandingAssignmentCodecs(paid.Restore(),seat,other.Id);
                foreach(var flags in new[]{OrderFlags.None,OrderFlags.Append})
                    Require(!game.Apply(seat,new Directive(Maneuver.Gather,courier,node,flags:flags)) &&
                        !game.Apply(1-seat,new Directive(Maneuver.Gather,other.Id,node,flags:flags)) &&
                        prior.SequenceEqual(SeatPacket(game.View(seat))),
                        $"Gather {flags} accepted an ammunition carrier or changed the paid assignment");
                Order(game,seat,Maneuver.Gather,other.Id,node);
                Require(game.Apply(seat,new Directive(Maneuver.Gather,other.Id,node,flags:OrderFlags.Append)) &&
                    Actor(game,seat,other.Id).OrderInputs.Length==1 && Actor(game,seat,courier).AmmoPack==loaded.AmmoPack,
                    "Compatible gatherer lost direct work, the queued follow-up or the courier's pack");
                game.Step();
                var playback=RecordedMatch.Read(recording.Capture().Encode()).Open(game.Tick);
                playback.Seek(report.Tick);
                CheckCut(playback.Game.View(seat));
                playback.Seek(game.Tick);
                Require(game.SaveState().SequenceEqual(playback.Game.SaveState()),
                    "Gather replay lost a refusal, a queued order or the paid pack");

                // A stopped courier retains the paid pack. Give the standing
                // controller and a fresh planner the very same work choices.
                var duty=paid.Restore();
                using var duties=Scenario.Record(duty);
                Order(duty,seat,Maneuver.Stop,courier);
                var stopped=SeatPacket(duty.View(seat));
                Require(!duty.Apply(seat,new Directive(Maneuver.Duty,courier,(int)Duty.Alloy)) &&
                    !duty.Apply(seat,new Directive(Maneuver.Duty,courier,(int)Duty.Rare)) &&
                    !duty.Apply(1-seat,new Directive(Maneuver.Duty,other.Id,(int)Duty.Alloy)) &&
                    !duty.Apply(seat,new Directive(Maneuver.Duty,other.Id,(int)Duty.ReturnOnContact)) &&
                    stopped.SequenceEqual(SeatPacket(duty.View(seat))),
                    "Standing duty admitted an ammunition carrier, foreign seat or mismatched role");
                Order(duty,seat,Maneuver.Duty,other.Id,(int)Duty.Alloy);
                Until(duty,Duel.Rate,()=>Actor(duty,seat,other.Id).NodeId>=0,"Standing duty lost the eligible worker");
                Require(Actor(duty,seat,courier).AmmoPack==loaded.AmmoPack,"Duty discarded the courier's ammunition");

                var bot=paid.Restore();
                using var plan=Scenario.Record(bot);
                Order(bot,seat,Maneuver.Stop,courier);
                Until(bot,bot.Config.ThinkTicks,()=>bot.Config.PlanDue(bot.Tick),"No fresh planning cut");
                Require(Actor(bot,seat,courier).AmmoPack==loaded.AmmoPack,"Planner control lost the paid pack");
                bot.Think(seat);
                var orders=plan.Capture().Inputs.Where(i=>i.Origin==InputOrigin.Controller &&
                    i.Order.Action==Maneuver.Gather).ToArray();
                Require(orders.Any(i=>i.Accepted && i.Order.Unit!=courier) && orders.All(i=>i.Order.Unit!=courier),
                    $"Seat {seat} lost eligible work or proposed a courier Gather");
            }
            Console.WriteLine("PASS paid courier refused direct and queued Gather while another worker gathered, restored and replayed");
        }
    }
}
