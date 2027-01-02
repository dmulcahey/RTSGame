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

        // Stage just the physical writer. A clock or phase comparison alone
        // cannot distinguish a newly occupied footprint within the same cut.
        internal bool RejectChangedGround()
        {
            var previous=physicalSpans;
            var surface=new RuleSurface(this,0,-1,out _);
            var held=surface.Ground;
            var epoch=(Tick,Phase,Revision);
            var actor=units[0];
            var block=new RidgeSite(-1,0,Hull.Tower,actor.MapX,actor.MapY,scale:Scale);
            try
            {
                physicalSpans=CurrentPassages.WithSites(CurrentPassages.Structures.Append(block).ToArray(),
                    CurrentPassages.Supports);
                return epoch==(Tick,Phase,Revision) && !surface.Current &&
                    physicalSpans.Structures.Contains(block) && !held.Structures.Contains(block);
            }
            finally { physicalSpans=previous; }
        }
    }

    public static partial class DuelChecks
    {
        internal static bool ExpiredRuleRead(Action read)
        {
            try { read(); }
            catch(InvalidOperationException e) when(e.Message=="Expired live rule surface.") { return true; }
            return false;
        }

        private static bool SubmitSiting(Duel game,Directive order)
        {
            int before=game.ReportConstructions;
            bool result=game.Apply(0,order);
            Require(before==game.ReportConstructions,$"{order.Action} built a report");
            return result;
        }

        internal static void RuleSitingChecks()
        {
            PlacementRangeChecks();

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
                Require(ok==(position==lead) && SubmitSiting(game,new Directive(Maneuver.FoundHome,lead.Id,
                    position.X,position.Y,flags:OrderFlags.Exact))==ok,"Opening overlap or placement changed");
            }
            Require(game.Apply(0,Ready) && game.Apply(1,Ready),"Siting readiness");
            map=game.View(0).Layout;
            int slot=FieldSlot(map);
            int near=map.SpanNearY(slot),far=map.SpanFarY(slot);
            int builder=StageBridgeWorker(game,0,slot);
            var bridge=RidgeBridgePermit.Place(map,builder,slot,near,far);
            Require(RidgeBridgePermit.Allows(game.View(0),bridge) && SubmitSiting(game,bridge),"Bridge permit changed");
            foreach(int seat in new[]{0,1})
            {
                var publicRows=game.View(seat).Passages;
                var rows=new RuleQuery(game,seat).Passages;
                Require(rows.SequenceEqual(publicRows) && rows[slot].Builder==(seat==0 ? builder : 0),
                    "Bridge work or its private reservation changed");
            }
            Require(!SubmitSiting(game,RidgeBridgePermit.Place(map,builder,slot,near+1,far+1)),"Reassigned a paid bridge");
            Scenario.ObserveDirectOutcome("RULE_SITING","paired-foundation-and-field-bridge",
                new { Slot=slot,Builder=builder,game.SeatCount,game.Tick });
            var lots=LotGame(0,false,3);
            var before=lots.View(0);
            Require(lots.RejectChangedGround(),"A live query ignored a change of physical ground in the same phase");
            // TravelOrBuild needs a known, reachable premium berth. Keep
            // the untouched lot opening as a refusal before reserving a site.
            var travel=new Directive(Maneuver.Found,0,(int)WorksAction.TravelOrBuild);
            var packet=SeatPacket(before);
            Require(before.HomeWorks.Phase==SitePhase.Cold &&
                !CampusReport.TryDestination(before,0,true,out _,out _) && !SubmitSiting(lots,travel) &&
                packet.SequenceEqual(SeatPacket(lots.View(0))),"Unavailable shop travel changed the opening");

            var workers=before.Units.Where(c=>c.Seat==0 && c.Kind==Hull.Worker).ToArray();
            int id=workers[0].Id;
            var lot=LotPoint(lots,0,id,Hull.Depot,-1);
            Require(SubmitSiting(lots,new Directive(Maneuver.PlaceDepot,id,lot.X,lot.Y)) &&
                !SubmitSiting(lots,new Directive(Maneuver.PlaceTower,workers[1].Id,lot.X,lot.Y)),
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
            // The same-tick cancellation changes the owner's reservation.
            // A suspended live query must not join the old ground to new
            // claims. The published report is still a complete historical read.
            var held=new RuleQuery(after);
            var heldPacket=SeatPacket(after);
            var rowsBefore=query.Construction;
            var cargo=query.HarvestFacts(0);
            var published=held.HarvestFacts(0);
            var builderReport=held.Contact(id)!;
            int homeNode=HomeNode(after.HomePad);
            var harvest=lots.HarvestFacts(0,homeNode);
            var remembered=new RidgeHarvestFacts(after,homeNode);
            string Unload(RidgeHarvestFacts facts) =>
                RidgeActions.CargoQuote(facts,builderReport,FieldOp.Unload,0,out _);
            // An ordinary worker is refused before any route is requested.
            // That refusal is still a ruling and requires a valid quote.
            const string refusal="Select your collector.";
            Require(cargo.Closed && published.Closed && cargo.Count>0 &&
                harvest.Reading.Known && harvest.Reading.Node==homeNode &&
                harvest.Reading.Amount==remembered.Reading.Amount &&
                Unload(cargo)==refusal && Unload(published)==refusal,
                "Missing live and published controls for the closed kiln");
            Require(cargo.Layout==query.Layout && cargo.Layout.SurveyStamp==after.Layout.SurveyStamp &&
                cargo.Config==after.Config && cargo.Layout.Scale==after.Layout.Scale &&
                RidgeCapacity.SiteCount(held)==RidgeCapacity.SiteCount(before)+1,
                "A supply quote or old report lost its authorized rule surface");
            Require(SubmitSiting(lots,new Directive(Maneuver.Stop,id)) &&
                RidgeCapacity.SiteCount(new RuleQuery(lots,0))==RidgeCapacity.SiteCount(before),
                "Cancelled site still reserved");
            var saved=lots.SaveState();
            string? stale=null;
            bool expired=ExpiredRuleRead(()=>stale=Unload(cargo));
            Require(expired,$"Expired cargo returned a ruling at tick {lots.Tick}: {stale}");
            Require(ExpiredRuleRead(()=>RidgeActions.CargoOperation(cargo,builderReport,FieldOp.Unload,0,out _)) &&
                ExpiredRuleRead(()=>RidgeActions.HarvestQuote(harvest,builderReport,homeNode,out _)) &&
                ExpiredRuleRead(()=>_=cargo.Seat) && ExpiredRuleRead(()=>_=cargo.Own) && ExpiredRuleRead(()=>_=cargo.Config) &&
                ExpiredRuleRead(()=>_=cargo.Closed) && ExpiredRuleRead(()=>_=harvest.Reading) &&
                ExpiredRuleRead(()=>_=cargo.Warnings) && ExpiredRuleRead(()=>_=cargo.Count) &&
                ExpiredRuleRead(()=>cargo.Departure(builderReport)) && ExpiredRuleRead(()=>Unload(default)),
                "Expired or missing harvest facts supplied a decision");
            var fresh=new RuleQuery(lots,0).HarvestFacts(0);
            Require(Unload(fresh)==refusal && Unload(published)==refusal && published.Closed &&
                published.Count==after.Units.Length && remembered.Reading.Node==homeNode &&
                remembered.Reading.Amount==after.Remaining[homeNode],
                "Expiring live facts invalidated the new quote or a retained report");
            Require(lots.Tick==after.Tick && ExpiredRuleRead(()=>_=query.Stock) && ExpiredRuleRead(()=>_=query.Layout) &&
                ExpiredRuleRead(()=>rowsBefore.MoveNext()) && ExpiredRuleRead(()=>_=cargo.Layout) &&
                ExpiredRuleRead(()=>query.HarvestFacts(0)) && ExpiredRuleRead(()=>_=default(RuleQuery).Layout) &&
                RidgeCapacity.SiteCount(held)==RidgeCapacity.SiteCount(before)+1 &&
                held.Contact(id)!.Placement && !new RuleQuery(lots,0).Contact(id)!.Placement &&
                heldPacket.SequenceEqual(SeatPacket(after)) && saved.SequenceEqual(lots.SaveState()),
                "A cancelled claim survived a live borrow, changed history or disturbed authority");
            Scenario.ObserveDirectOutcome("RULE_SITING","lot-cancel-and-private-works",
                new { Worker=id,Claims=claims,lots.Tick });

            RuleSitingInvestment();
            Console.WriteLine("PASS direct siting, ordered reservations, private bridge work and campus destinations");
        }

        // The keyboard command needs a positive investment opportunity,
        // which a random private deposit draw is allowed to omit.
        internal static void RuleSitingInvestment()
        {
            const int node=28;
            var survey=InvestmentGround(0,Side.FarShore);
            var rows=Enumerable.Range(0,survey.SiteTotal).Select(id=>
            {
                var site=survey.Site(id);
                return (Id:id,site.X,site.Y);
            }).ToArray();
            Require(node>=survey.FoundingSites && node<survey.DrySites &&
                !IsRare(survey.DepositClass(node).Type),"Investment fixture needs expansion alloy");
            // A proven loading face on this production survey. Anchor
            // geometry, the folded drive and the observer are checked live.
            rows[node]=(node,-1_100_782,-973_366);
            var authority=survey.WithDeposits(rows,true,new ushort[rows.Length]);
            var config=Preset((GridField("startAlloy"),1800),(GridField("startingWorkers"),3),
                (GridField("startingGuards"),0),(GridField("weatherTicks"),0));
            var shop=Scenario.Staged(new Duel(Arena.Ridge,Side.FarShore,Side.Custodians,config,false,authority));
            Require(shop.Apply(0,Ready) && shop.Apply(1,Ready),"Surveyed shop readiness");
            var first=shop.View(0);
            var travel=new Directive(Maneuver.Found,0,(int)WorksAction.TravelOrBuild);
            var hq=first.Units.Single(c=>c.Seat==0 && c.Kind==Hull.Base);
            var blocked=new Directive(Maneuver.SiteWorks,0,hq.X,hq.Y);
            var packet=SeatPacket(first);
            Require(first.Config.Fog && first.HomeWorks.Phase==SitePhase.Cold &&
                first.TryProspect(node,out _) && !first.Layout.TrySite(node,out _) &&
                !first.KnownSeam(node) && first.Remaining[node]<0 &&
                !CampusReport.TryDestination(first,0,true,out _,out _) &&
                !SubmitSiting(shop,travel) && !SubmitSiting(shop,blocked) &&
                packet.SequenceEqual(SeatPacket(shop.View(0))),
                "Undiscovered alloy or the occupied foundation admitted a site order");

            var report=SurveyInvestment(shop,0,node);
            Require(report.Layout.TrySite(node,out var seam) && seam==authority.Site(node) &&
                !report.Observed(node) && report.KnownSeam(node) &&
                report.SurveyTick(node)==report.Tick && report.Remaining[node]>0,
                "Travel requires an actual retained survey");
            Require(CampusReport.TryDestination(report,0,true,out int x,out int y),
                "Missing surveyed shop destination");
            long reach=report.Layout.Scale.Get("FS-Anchored").Width;
            long dx=(long)x-seam.X,dy=(long)y-seam.Y;
            Require(dx*dx+dy*dy<=reach*reach &&
                CampusReport.Preview(report,0,x,y).Length==0 &&
                CampusReport.AnchorPreview(report,x,y).Length==0,
                "Shop destination lacks surveyed expansion alloy or occupied ground clearance");
            Require(SubmitSiting(shop,travel),"Direct rule refused the surveyed shop destination");
            var works=shop.View(0).HomeWorks;
            Require(works.Phase==SitePhase.Moving && (works.TargetX,works.TargetY)==(x,y),
                "Campus moved to a different lot");
            Scenario.ObserveDirectOutcome("RULE_SITING","RuleSitingInvestment",
                new { Node=node,Survey=report.SurveyTick(node),shop.Tick });
            Console.WriteLine("PASS prime shop siting: absent, occupied and retained survey controls");
        }
    }
}
