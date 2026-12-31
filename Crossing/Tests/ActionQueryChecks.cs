#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Crossing
{
    public static partial class DuelChecks
    {
        internal static void ActionQueryChecks() => Checks.RunFamilies("ACTION_QUERY");

        internal static IEnumerable<Checks.Family> ActionQueryFamilies()
        {
            yield return new("GatherWhileCarrying.Seat0",new CourierQuery(0).Run);
            yield return new("GatherWhileCarrying.Seat1",new CourierQuery(1).Run);
            yield return new("FreightFieldActions",FreightFieldActions);
            yield return new("ServiceFieldAction",ServiceFieldAction);
            yield return new("FellingQuery",FellingQuery);
            yield return new("FormationQuery",FormationQuery);
        }

        // Bind the executable seat argument independently of a ticket's display name.
        private sealed record CourierQuery(int Seat)
        {
            internal void Run() => GatherWhileCarrying(Seat);
        }

        internal static int? ActionQueryCourierSeat(Action test) =>
            test.Target is CourierQuery courier && test == courier.Run ? courier.Seat : null;

        // These original obligations predate sharding. Keep them observable even
        // when discovery changes labels, order, or adds independent cases.
        internal static void ValidateActionQueryCoverage(Checks.Family[] cases)
        {
            var seats = cases.Select(item => ActionQueryCourierSeat(item.Test))
                .Where(seat => seat.HasValue).OrderBy(seat => seat);
            if (!seats.SequenceEqual(new int?[] { 0, 1 }))
                throw new InvalidDataException("ACTION_QUERY coverage: expected one courier case per seat.");

            Action[] originals = { FreightFieldActions, ServiceFieldAction, FellingQuery, FormationQuery };
            foreach (Action original in originals)
                if (cases.Count(item => item.Test == original) != 1)
                    throw new InvalidDataException("ACTION_QUERY coverage: expected one " + original.Method.Name + ".");
        }

        // Compare the normal preview and live query before the real command.
        private static void CheckFieldAction(Duel game,int seat,int actor,FieldOp op,int target,bool allowed)
        {
            byte[] before=game.SaveState();
            var command=new Directive(Maneuver.Operate,actor,(int)op,target);
            var report=game.View(seat);
            var reports=game.ReportConstructions;
            var query=new RuleQuery(game,seat);
            string preview=RidgeActions.Need(report,report.ReportedContact(actor)!,command);
            string live=RidgeActions.Need(query,query.Contact(actor)!,command);
            Require((preview=="")==allowed && live==preview &&
                query.Supplies==(report.PowerSupply,report.ComputeSupply) &&
                before.SequenceEqual(game.SaveState()),$"Field query {op} changed preview, grid or state: {live}");
            Require(game.Apply(seat,command)==allowed && game.ReportConstructions==reports &&
                (allowed || before.SequenceEqual(game.SaveState())),
                $"Authority disagrees on {op}, changed refused state or created a full report");
        }

        private static void FreightFieldActions()
        {
            var (freight,mover,crane,_,lot)=ProjectRoad(0,Hull.Mover);
            CheckFieldAction(freight,0,mover,FieldOp.MoveShop,crane,false);
            CheckFieldAction(freight,0,mover,FieldOp.MoveShop,lot,true);
            CheckFieldAction(freight,0,mover,FieldOp.MoveShop,lot,false);
            Console.WriteLine("PASS freight preview and authority agree before and after a real lift order");
        }

        private static void ServiceFieldAction()
        {
            const int seat=1;
            var (power,car,_,_,_)=ProjectRoad(seat,Hull.Procession);
            var before=power.View(seat);
            var unchanged=power.SaveState();
            var service=new Directive(Maneuver.Operate,car,(int)FieldOp.Service,0);
            Require(Actor(power,seat,car).Detail.Mode==FieldOp.None && !power.Apply(1-seat,service) &&
                unchanged.SequenceEqual(power.SaveState()),"An opposing seat started or changed the workshop");
            CheckFieldAction(power,seat,car,FieldOp.Service,0,true);
            var active=power.View(seat);
            Require(active.ReportedContact(car) is Contact open && open.Detail.Mode==FieldOp.Service &&
                !open.Detail.Offline && active.Stock==before.Stock &&
                active.PowerDemand==before.PowerDemand+power.Config.TrainPower &&
                active.ComputeDemand==before.ComputeDemand+power.Config.TrainCompute,
                "Accepted service failed to open the workshop and reserve grid demand");
            Console.WriteLine("PASS Procession service preview, assignment and grid agree with authority");
        }

        private static void FellingQuery()
        {
            var survey=RidgeMap.Generate(68231,false);
            int grove=CuttingStand(survey,0);
            var forest=CutBoard(survey);
            int worker=AtWood(forest,survey,0,grove,2100);
            var start=forest.View(0);
            var cutter=start.ReportedContact(worker)!;
            var visible=RidgeFelling.Preview(start,worker,grove);
            var forestReports=forest.ReportConstructions;
            Require(visible.Allowed && visible.Equals(RidgeFelling.Preview(new RuleQuery(forest,0),worker,grove)),
                "Visible cutting assignment disagrees with desk");
            var rival=new RuleQuery(forest,1);
            var cut=new Directive(Maneuver.ClearSite,worker,grove);
            var untouched=forest.SaveState();
            Require(!rival.StandingGrove(grove) && rival.Contact(worker)==null &&
                !RidgeFelling.Preview(rival,worker,grove).Allowed &&
                !forest.Apply(1,cut) && untouched.SequenceEqual(forest.SaveState()),
                "Concealed worker or grove leaked through felling or changed on the rival order");
            Require(forest.Apply(0,cut) &&
                forest.ReportConstructions==forestReports &&
                RidgeFelling.Preview(forest.View(0),worker,grove).Equals(visible),"Accepted edge was not reserved");
            var booked=Actor(forest,0,worker);
            Require(cutter.State!=Work.Fell && booked.State==Work.Fell && booked.AimSite==grove &&
                (booked.TargetX,booked.TargetY)==(visible.X,visible.Y) &&
                (booked.X,booked.Y)==(cutter.X,cutter.Y) && booked.WorkTicks==0 &&
                booked.Duty==Duty.Off && booked.Standby==Standby.Ready && !forest.View(0).Layout.Cleared(grove),
                "Accepted felling did not reserve the quoted face for the worker before movement");
            forest.Step();
            var approaching=Actor(forest,0,worker);
            Require(approaching.State==Work.Fell && approaching.AimSite==grove &&
                (approaching.TargetX,approaching.TargetY)==(visible.X,visible.Y) &&
                ((approaching.X,approaching.Y)!=(booked.X,booked.Y) || approaching.WorkTicks==visible.Ticks-1),
                "Reserved felling approach did not move or start work");
            Console.WriteLine("PASS felling queries preserve the hidden rival view and reserve the accepted edge");
        }

        internal static void FormationQuery()
        {
            // Only one valid member. The other worker is a reservation, the
            // base cannot march and the rival's ID contributes no order.
            var game=CapacityGame(CapacityRules(("fog",1)),solo:false);
            CapacityStart(game);
            var view=game.View(0);
            var hands=view.Units.Where(c=>c.Seat==0 && c.Kind==Hull.Worker).Take(2).ToArray();
            var rival=Own(game,1,Hull.Worker);
            var baseContact=Own(game,0,Hull.Base);
            int rivalId=rival.Id, hq=baseContact.Id;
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

            static (Work State,int X,int Y) Assignment(Contact unit) => (unit.State,unit.TargetX,unit.TargetY);
            var slot=expected.Assigned[0];
            int worker=hands[0].Id;
            var decided=receipt!;
            Require(decided.Complete && decided.Count==3 && decided.Orders.Count==1 &&
                decided.Outcomes.All(o=>o.Seat==0 && o.Tick==game.Tick) &&
                decided.Outcomes.Any(o=>o.Unit==worker && o.Stage==RidgeOrderStage.Accepted && o.Reason==RidgeReason.None) &&
                new[]{hq,rivalId}.All(id=>decided.Outcomes.Any(o=>o.Unit==id &&
                    o.Stage==RidgeOrderStage.Refused && o.Reason==RidgeReason.Unavailable)),
                "The gesture did not issue one accepted march and two unavailable refusals");
            var order=decided.Orders[0];
            var assigned=Actor(game,0,worker);
            Require(order.Unit==worker && order.Action==Maneuver.March && (order.X,order.Y)==(slot.X,slot.Y) &&
                Assignment(assigned)==(Work.Move,slot.X,slot.Y) && Assignment(assigned)!=Assignment(hands[0]) &&
                Assignment(Actor(game,0,hands[1].Id))==Assignment(hands[1]) &&
                Assignment(Actor(game,0,hq))==Assignment(baseContact) &&
                Assignment(Actor(game,1,rivalId))==Assignment(rival),
                "The march did not install its assigned destination or changed another actor's assignment");
            Console.WriteLine("PASS formation installs the sole accepted march and leaves unavailable actors and reservations untouched");
        }

        internal sealed record CourierQueryInputs(int Seat,int Courier,int Gun,int Node);

        internal static (Duel Game,CourierQueryInputs Inputs) AuthorCourierQuery(int seat)
        {
            // Match the established CourierBoard terms and use a sealed
            // survey authority so reauthoring reproduces both seat views.
            var rules=Preset((GridField("startAlloy"),10),(GridField("packCost"),8),
                (GridField("packTicks"),6),(GridField("magazine"),4));
            var survey=Scenario.Situation.Proposals(RidgeMap.Reference);
            var game=new Duel(Arena.Ridge,Side.FarShore,Side.Custodians,rules,solo:false,survey:survey);
            Scenario.Record(game);
            Require(game.Apply(0,Ready) && game.Apply(1,Ready) && game.AllActiveSeatsReady,"Courier deployment readiness");
            int worker=Own(game,seat,Hull.Worker).Id, gun=game.EmptyGun(seat);
            game.StageCourier(worker,gun);
            int node=RidgeLayout.HomeNode(game.View(seat).HomePad);
            return (game,new CourierQueryInputs(seat,worker,gun,node));
        }

        internal static bool AtCourierQueryCut(Duel game,CourierQueryInputs inputs,int seat)
        {
            if(inputs.Seat!=seat || game.Tick!=0 || game.Solo || game.Paused || !game.AllActiveSeatsReady) return false;
            var view=game.View(seat);
            return view.Paired && view.Stock==10 && game.Config.PackCost==8 && game.Config.PackTicks==6 &&
                game.Config.Magazine==4 && inputs.Node==RidgeLayout.HomeNode(view.HomePad) &&
                view.ReportedContact(inputs.Courier) is { Kind:Hull.Worker, AmmoPack:0, ResupplyId:0 } worker &&
                worker.Seat==seat &&
                view.ReportedContact(inputs.Gun) is { Kind:Hull.Heavy, Rounds:0 } gun && gun.Seat==seat;
        }

        // Buy the pack through live service and challenge both order entry
        // points while the courier is still travelling, so Append can queue.
        private static void GatherWhileCarrying(int seat)
        {
            var (source,inputs)=Scenario.Situation.Load<CourierQueryInputs>($"action-query-courier-{seat}");
            Require(AtCourierQueryCut(source,inputs,seat),"Changed unpaid courier situation");
            int courier=inputs.Courier, gun=inputs.Gun, node=inputs.Node;
            var start=source.View(seat);
            var empty=start.ReportedContact(courier)!;
            Require(RidgeStanding.WorkerGatherEligibility(start,empty,node)=="","Ordinary worker refused");
            Order(source,seat,Maneuver.Resupply,courier,gun);
            Advance(source,source.Config.PackTicks);
            var paid=source.CaptureCheckpoint();
            var views=Enumerable.Range(0,source.SeatCount).Select(s=>source.View(s)).ToArray();
            // Packets omit the explored terrain held by each viewer. Keep
            // that history alongside the report and check each seat locally.
            static bool SameView(DuelView expected,DuelView actual) =>
                expected.Exploration is { } prior && actual.Exploration is { } restored &&
                prior.SameCoverage(restored) && prior.Buildings.ToArray().SequenceEqual(restored.Buildings.ToArray()) &&
                ObservationBytes(expected).SequenceEqual(ObservationBytes(actual));

            var situation=new Scenario.Situation($"r55/action-query/courier/seat-{seat}",1,Scenario.Origin.Authored);
            var input=situation.Capture(source);
            Duel Fork(int? cadence=null)
            {
                var branch=situation.Restore(input,snapshotEvery:cadence,fingerprintEvery:cadence);
                Require(paid.State.SequenceEqual(branch.SaveState()) &&
                    Enumerable.Range(0,branch.SeatCount).All(s=>SameView(views[s],branch.View(s))),
                    "Restored courier changed the paid state or a player's knowledge");
                return branch;
            }

            var game=Fork(1);
            var report=game.View(seat);
            var loaded=report.ReportedContact(courier)!;
            var other=report.Units.First(c=>c.Seat==seat && c.Id!=courier && c.Kind==Hull.Worker);
            Require(loaded.ResupplyId==gun && loaded.AmmoPack==game.Config.Magazine &&
                report.Stock==start.Stock-game.Config.PackCost &&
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
            if(seat==0) StandingAssignmentCodecs(Fork(),seat,other.Id);

            void Gather(Duel branch)
            {
                foreach(var flags in new[]{OrderFlags.None,OrderFlags.Append})
                    Require(!branch.Apply(seat,new Directive(Maneuver.Gather,courier,node,flags:flags)) &&
                        !branch.Apply(1-seat,new Directive(Maneuver.Gather,other.Id,node,flags:flags)) &&
                        prior.SequenceEqual(SeatPacket(branch.View(seat))),
                        $"Gather {flags} accepted an ammunition carrier or changed the paid assignment");
                Order(branch,seat,Maneuver.Gather,other.Id,node);
                Require(branch.Apply(seat,new Directive(Maneuver.Gather,other.Id,node,flags:OrderFlags.Append)) &&
                    Actor(branch,seat,other.Id).OrderInputs.Length==1 && Actor(branch,seat,courier).AmmoPack==loaded.AmmoPack,
                    "Compatible gatherer lost direct work, the queued follow-up or the courier's pack");
                branch.Step();
            }
            Gather(source);
            Gather(game);
            var final=game.SaveState();
            Require(final.SequenceEqual(source.SaveState()) &&
                Enumerable.Range(0,game.SeatCount).All(s=>SameView(source.View(s),game.View(s))),
                "Restored Gather differed from the live paid path or player knowledge");
            var playback=RecordedMatch.Read(game.Recording!.Capture().Encode()).Open(game.Tick);
            playback.Seek(report.Tick,0);
            Require(Enumerable.Range(0,game.SeatCount).All(s=>SameView(views[s],playback.Game.View(s))),
                "The paid replay cursor changed explored terrain or observations");
            playback.Seek(report.Tick);
            CheckCut(playback.Game.View(seat));
            playback.Seek(game.Tick);
            Require(final.SequenceEqual(playback.Game.SaveState()) &&
                Enumerable.Range(0,game.SeatCount).All(s=>SameView(source.View(s),playback.Game.View(s))),
                "Gather replay lost a refusal, a queued order or the paid pack");

            // The standing controller and the fresh planner get identical
            // paid work choices in independent branches.
            var duty=Fork();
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

            var bot=Fork();
            Order(bot,seat,Maneuver.Stop,courier);
            Until(bot,bot.Config.ThinkTicks,()=>bot.Config.PlanDue(bot.Tick),"No fresh planning cut");
            Require(Actor(bot,seat,courier).AmmoPack==loaded.AmmoPack,"Planner control lost the paid pack");
            bot.Think(seat);
            var orders=bot.Recording!.Capture().Inputs.Where(i=>i.Origin==InputOrigin.Controller &&
                i.Order.Action==Maneuver.Gather).ToArray();
            Require(orders.Any(i=>i.Accepted && i.Order.Unit!=courier) && orders.All(i=>i.Order.Unit!=courier),
                $"Seat {seat} lost eligible work or proposed a courier Gather");
            Console.WriteLine($"PASS seat {seat} courier refused direct and queued Gather while another worker gathered, restored and replayed");
        }
    }
}
