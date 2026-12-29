#nullable enable
using System;
using System.Linq;
using static Crossing.RidgeLayout;

namespace Crossing
{
    public sealed partial class Duel
    {
        internal long RuleRowsVisited;
        partial void RuleRowVisited() => RuleRowsVisited++;
    }

    public static partial class DuelChecks
    {
        internal static void RuleSitingChecks()
        {
            PlacementRangeChecks();
            static bool Submit(Duel game,Directive order)
            {
                int before=game.ReportConstructions;
                bool result=game.Apply(0,order);
                Require(before==game.ReportConstructions,$"{order.Action} built a report");
                return result;
            }

            var map=PassageBoard(m=>FieldSlot(m)>=0,"legal field construction");
            var game=Scenario.Open(Arena.Ridge,Side.FarShore,Side.Custodians,RiverSettings(),false,map);
            int initial=game.ReportConstructions;
            var opening=game.View(0);
            Require(game.ReportConstructions>initial,"Missing direct report control");
            var lead=opening.Units.First(c=>c.Kind==Hull.Lead);
            var home=opening.Units.First(c=>c.Kind==Hull.Base);
            foreach(var position in new[]{lead,home})
            {
                bool ok=RidgeHomestead.CanPlaceCrew(opening,lead.Id,position.X,position.Y);
                Require(ok==(position==lead) && Submit(game,new Directive(Maneuver.FoundHome,lead.Id,
                    position.X,position.Y,flags:OrderFlags.Exact))==ok,"Opening overlap or placement changed");
            }
            Require(game.Apply(0,Ready) && game.Apply(1,Ready),"Siting readiness");
            map=game.View(0).Layout;
            int slot=FieldSlot(map);
            int near=map.SpanNearY(slot),far=map.SpanFarY(slot);
            int builder=StageBridgeWorker(game,0,slot);
            var bridge=RidgeBridgePermit.Place(map,builder,slot,near,far);
            Require(RidgeBridgePermit.Allows(game.View(0),bridge) && Submit(game,bridge),"Bridge permit changed");
            foreach(int seat in new[]{0,1})
            {
                var publicRows=game.View(seat).Passages;
                var rows=new RuleQuery(game,seat).Passages;
                Require(rows.SequenceEqual(publicRows) && rows[slot].Builder==(seat==0 ? builder : 0),
                    "Bridge work or its private reservation changed");
            }
            Require(!Submit(game,RidgeBridgePermit.Place(map,builder,slot,near+1,far+1)),"Reassigned a paid bridge");
            var lots=LotGame(0,false,3);
            var before=lots.View(0);
            var workers=before.Units.Where(c=>c.Seat==0 && c.Kind==Hull.Worker).ToArray();
            int id=workers[0].Id;
            var lot=LotPoint(lots,0,id,Hull.Depot,-1);
            Require(Submit(lots,new Directive(Maneuver.PlaceDepot,id,lot.X,lot.Y)) &&
                !Submit(lots,new Directive(Maneuver.PlaceTower,workers[1].Id,lot.X,lot.Y)),
                "Placement reservation failed");
            var after=lots.View(0);
            var query=new RuleQuery(lots,0);
            Require(RidgeCapacity.SiteCount(query)==RidgeCapacity.SiteCount(after) &&
                RidgeSiting.Count(query,Hull.Depot)==RidgeSiting.Count(after,Hull.Depot),"Pending site count changed");

            // A query about an assembly bay must not disclose an unrelated
            // actor or project every visible soldier merely to ignore it.
            foreach(Hull kind in Enum.GetValues(typeof(Hull)))
                if(RidgeFabrication.Product(kind)!=default)
                    Require(!RidgeStats.Mobile(kind),"Mobile producer omitted by the site index");
            int claims=after.Units.Count(c=>c.Seat==0 && (!RidgeStats.Mobile(c.Kind) || c.Placement));
            long start=lots.RuleRowsVisited;
            Require(RidgeCapacity.SiteCount(query,id)==RidgeCapacity.SiteCount(after,id) &&
                lots.RuleRowsVisited-start==claims,"Capacity enumerated unrelated mobiles");
            var footprint=RidgeSiting.Site(after.Layout,0,0,Hull.Depot,lot.X,lot.Y);
            start=lots.RuleRowsVisited;
            Require(!RidgeFabrication.Reserved(query,footprint) && lots.RuleRowsVisited==start,
                "Empty assembly query described non-producers");
            foreach(var actor in query.Visible) Require(actor.Health>0,"Invalid disclosure control");
            Require(lots.RuleRowsVisited-start>claims,"Full rule scan failed to expose excess work");
            Require(Submit(lots,new Directive(Maneuver.Stop,id)) &&
                RidgeCapacity.SiteCount(new RuleQuery(lots,0))==RidgeCapacity.SiteCount(before),
                "Cancelled site still reserved");

            var shop=LotGame(0,false,3);
            var report=shop.View(0);
            Require(CampusReport.TryDestination(report,0,true,out int x,out int z) &&
                Submit(shop,new Directive(Maneuver.Found,0,(int)WorksAction.TravelOrBuild)),
                "Campus destination or order changed");
            var works=shop.View(0).HomeWorks;
            Require((works.TargetX,works.TargetY)==(x,z),"Campus moved to a different lot");
            Console.WriteLine("PASS direct siting, ordered reservations, private bridge work and campus destinations");
        }
    }
}
