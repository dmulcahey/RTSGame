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

            var survey=RidgeMap.Generate(68231,false).WithFrontier(true,true).WithWilds().WithCoast();
            int grove=RidgeFeature.Grove(0,5+2*survey.Pairs);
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
    }
}
