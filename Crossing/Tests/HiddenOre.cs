#nullable enable
using System;
using System.Linq;

namespace Crossing
{
    public sealed partial class Duel
    {
        internal static void InspectSurveyChoice(DuelView view) => RidgeOpponent.InspectSurveyChoice(view);

        internal static Directive? InspectFrontage(DuelView view,int node,bool deny) =>
            RidgeOpponent.InspectFrontage(view,node,deny);

        private sealed partial class RidgeOpponent
        {
            // Exercise the actual paid bid on the private report. For the
            // denial control only, mark every surrounding lot as overrun.
            internal static Directive? InspectFrontage(DuelView view,int node,bool deny)
            {
                using var plan=new Decision(view,null);
                var ai=new RidgeOpponent();
                if(!view.TryProspect(node,out var focus)) throw new InvalidOperationException("Missing public survey");
                if(view.KnownSeam(node))
                {
                    var s=view.Layout.Site(node);
                    focus=(s.X,s.Y);
                }
                var supply=new SupplyMap(plan,ai.exhausted,(x,y)=>deny && (x,y)!=focus,ai.reconsider,null,default);
                Directive? offer=null;
                supply.Dispatch(ai,Hull.Depot,(focus.X,focus.Y,0,node),plan.Workers,
                    (_,order)=>{ offer=order; return true; });
                return offer;
            }

            // A first survey is a decision over public search areas.
            // Neither this observation nor the planner creates a deposit.
            internal static void InspectSurveyChoice(DuelView view)
            {
                using var plan=new Decision(view,null);
                var ai=new RidgeOpponent();
                ai.Survey(view,plan.Seen,plan);
                var map=view.Layout;
                var areas=Enumerable.Range(0,map.DrySites)
                    .Where(i=>!view.KnownSeam(i) && view.TryProspect(i,out _))
                    .Select(i=>{ view.TryProspect(i,out var p); return p; }).ToHashSet();
                // Public alternatives include unoccupied homelands. No
                // inference about a rival's assigned pad or actual presence.
                var districts=map.Homelands.ToArray().Where(pad=>pad!=view.HomePad)
                    .Select(pad=>map.Survey.Pad(pad))
                    .Select(p=>view.ProspectArea(p.X,p.Y)).ToHashSet();
                bool prospect=false,recon=false;
                var claimed=new System.Collections.Generic.HashSet<int>();
                if(plan.Scouts.Length!=2) throw new InvalidOperationException($"Expected two field scouts, saw {plan.Scouts.Length}");
                foreach(var scout in plan.Scouts)
                {
                    int index=ai.Destination(view,scout,claimed);
                    if(index<0 || !claimed.Add(index)) throw new InvalidOperationException("Duplicate survey claim");
                    var point=ai.search[index].Point;
                    if(scout.Id==ai.prospector && areas.Contains(view.ProspectArea(point.X,point.Y)))
                    {
                        var look=ai.Lookout(view,scout,index,0,out bool blocked);
                        long dx=look.X-point.X,dy=look.Y-point.Y;
                        if(blocked || dx*dx+dy*dy>(long)view.Config.CloseDetect*view.Config.CloseDetect)
                            throw new InvalidOperationException("Scout left the prospect on the edge of sight");
                        prospect=true;
                    }
                    else if(scout.Id!=ai.prospector && districts.Contains(point)) recon=true;
                }
                if(!prospect || !recon || claimed.Count!=2)
                    throw new InvalidOperationException($"Seat {view.Seat} missed survey {prospect} or reconnaissance {recon}, "+
                        $"goals {string.Join("/",claimed.Select(i=>ai.search[i].Point))}, public areas {areas.Count}");
            }
        }
    }

    // Stage positions only. Movement, extraction and disclosure use normal fog.
    public static partial class DuelChecks
    {
        internal static void HiddenOre()
        {
            // Both matches use one actual authority draw. The public survey
            // alone cannot reproduce undiscovered positions or starting ore.
            var host=RidgeMap.Reference.WithPrivateDeposits();
            Duel Open()
            {
                var game=Scenario.Open(Arena.Ridge,Side.FarShore,Side.Custodians,survey:host);
                Require(game.Apply(0,Ready) && game.Apply(1,Ready) && game.AllActiveSeatsReady,"Deployment readiness");
                return game;
            }
            for(int seat=0;seat<2;seat++)
            {
                var quiet=Open();
                var raid=Open();
                int other=1-seat;
                var start=raid.View(seat);
                var map=start.Layout;
                var occupied=raid.OccupiedFixtureGround;
                var rival=raid.View(other);
                // A hidden seam can have a pickup in HQ sight. Gather may
                // assign a different lane from the worker's initial position.
                bool BlindReserve(int i)
                {
                    var site=host.Site(i);
                    if(site.Type==0 || RidgeLayout.IsRare(site.Type) || map.CoastNode(i) ||
                        !map.Active(start.Config,i) || start.KnownSeam(i) || rival.KnownSeam(i)) return false;
                    int open=0;
                    for(int slot=0;slot<RidgeLayout.SlotCount;slot++)
                    {
                        var p=host.PickupAt(i,slot);
                        if(RidgeVision.Current(start,p.X,p.Y)) return false;
                        if(!occupied.Blocked(p.X,p.Y)) open++;
                    }
                    return open>=2;
                }
                int node=Enumerable.Range(0,map.DrySites).Where(BlindReserve).DefaultIfEmpty(-1).First();
                Require(start.Config.Fog && node>=0,$"Seat {seat} needs an unseen alloy reserve and pickup lanes");
                var lanes=Enumerable.Range(0,RidgeLayout.SlotCount).Select(slot=>host.PickupAt(node,slot))
                    .Where(p=>!occupied.Blocked(p.X,p.Y)).ToArray();
                var pick=lanes.First();
                int raider=Own(raid,other,Hull.Worker).Id;
                int before=Duel.InitialDeposit(host,start.Config,node,start.SeatCount);
                int home=RidgeLayout.HomeNode(start.HomePad);
                var seam=host.Site(node);
                Require(!map.TrySite(node,out _) && !start.KnownSeam(node) &&
                    start.SurveyTick(node)==-1 && start.Remaining[node]==-1 &&
                    start.TryProspect(node,out var area) &&
                    Math.Abs(area.X-seam.X)<=DuelView.ProspectHalfWidth &&
                    Math.Abs(area.Y-seam.Y)<=DuelView.ProspectHalfWidth && area!=(seam.X,seam.Y) &&
                    start.KnownSeam(home) && !start.TryProspect(home,out _) &&
                    !start.TryProspect(-1,out _) && !start.TryProspect(map.SiteTotal,out _),
                    "Undiscovered reserve exposed its seam, or home and region disclosure failed");
                int scout=Own(raid,seat,Hull.Patrol).Id;
                var origin=map.PickupAt(home,RidgeLayout.SlotCount/2);
                (int X,int Y) Ground(int x,int y,int radius,bool sight)
                {
                    for(int d=radius;d<=radius+start.Config.CloseDetect*2;d+=RidgeLayout.Clearance)
                    for(int cross=-d;cross<=d;cross+=RidgeLayout.Clearance)
                    foreach(var p in new[]{(x+d,y+cross),(x-d,y+cross),(x+cross,y+d),(x+cross,y-d)})
                        if(!occupied.Blocked(p.Item1,p.Item2) && (!sight || occupied.FireLine(p.Item1,p.Item2,x,y)))
                            return p;
                    throw new InvalidOperationException($"No open staging ground for {seat} near {x},{y} at {radius} mm");
                }
                var away=Ground(origin.X,origin.Y,0,false);
                int surveyed=-1;
                void Hidden(DuelView view)
                {
                    Require(!view.Observed(node) && !view.Units.Any(c=>c.Id==raider),
                        $"Seat {seat} saw reserve {node} or raider {raider} before scouting at tick {view.Tick}");
                    Require(view.Layout.TrySite(node,out var pin)==(surveyed>=0) &&
                        pin==(surveyed>=0 ? seam : default) &&
                        view.KnownSeam(node)==(surveyed>=0) && view.SurveyTick(node)==surveyed &&
                        view.Remaining[node]==(surveyed<0 ? -1 : before),"Hidden reserve disclosed live stock or lost its date");
                }
                // The two worlds receive the same lawful sighting. Only
                // one is mined later. Reporting has no effect on discovery.
                var sample=lanes.Last();
                var size=map.Scale.DryOre(seam.Type);
                int reach=start.Config.CloseDetect+Math.Max(size.HalfX,size.HalfY);
                var edge=Ground(seam.X,seam.Y,reach+1,true);
                Require(start.SeamSurveyRange(node)==reach,"Changed close survey scale");
                foreach(var d in new[]{quiet,raid})
                {
                    Hidden(d.View(seat));
                    d.SetObserverFixture(scout,edge);
                    d.Step();
                }
                SeatPacket(quiet.View(seat),out var discovered);
                Require(discovered.Layout.TrySite(node,out var distant) && distant==seam &&
                    discovered.KnownSeam(node) && !discovered.Observed(node) &&
                    RidgeStanding.SupplyReason(discovered,node)=="Move closer to survey this deposit." &&
                    discovered.SurveyTick(node)==-1 && discovered.Remaining[node]==-1,
                    "Distant scouting should discover the seam without a reserve reading");
                foreach(var d in new[]{quiet,raid})
                {
                    d.SetObserverFixture(scout,sample);
                    d.Step();
                }
                var found=quiet.View(seat);
                surveyed=quiet.Tick;
                Require(found.KnownSeam(node) && found.Observed(node) && found.Remaining[node]==before &&
                    found.SurveyTick(node)==surveyed,"Discovery failed to date the visible reserve");
                foreach(var d in new[]{quiet,raid})
                {
                    d.SetObserverFixture(scout,away);
                    d.SetObserverFixture(raider,pick);
                    Hidden(d.View(seat));
                    var thief=d.View(other);
                    Require(thief.Observed(node) && thief.Remaining[node]==before,"Raider needs sight of a full reserve");
                }
                Order(raid,other,Maneuver.Gather,raider,node);
                Until(raid,30*Duel.Rate,()=>
                {
                    Hidden(raid.View(seat));
                    return Actor(raid,other,raider).Cargo>0;
                },"Raid did not extract");
                Advance(quiet,raid.Tick-quiet.Tick);
                int stolen=Actor(raid,other,raider).Cargo;
                var actual=raid.View(other);
                Require(stolen>0 && actual.Observed(node) && actual.Remaining[node]==before-stolen,"No real difference in ore");
                var control=SeatPacket(quiet.View(seat),out var a);
                var taken=SeatPacket(raid.View(seat),out var b);
                Hidden(a);
                Hidden(b);
                bool samePacket=control.SequenceEqual(taken);
                Require(samePacket,"Opponent extraction disclosed outside the observer's sight");
                b.SurveyTicks[node]=raid.Tick+1;
                RejectRecording(()=>SeatPacket(b),"future stock date");
                b.SurveyTicks[node]=-1;
                RejectRecording(()=>SeatPacket(b),"undated hidden stock");
                var copy=raid.CaptureCheckpoint().Restore();
                Hidden(copy.View(seat));
                using(var journal=Scenario.Record(copy,1,1))
                {
                    int tick=copy.Tick;
                    copy.Step();
                    var bytes=journal.Capture().Encode();
                    RejectRecording(()=>RecordedMatch.Decode(bytes),"development ore fixture as player match");
                    var movie=RecordedMatch.Read(bytes);
                    var cursor=movie.Open(copy.Tick);
                    Hidden(cursor.Game.View(seat));
                    cursor.Seek(tick);
                    Hidden(cursor.Game.View(seat));
                    cursor.Seek(copy.Tick);
                    Require(cursor.Game.SaveState().SequenceEqual(copy.SaveState()),"Survey diverged after a seek");
                }
                foreach(var d in new[]{quiet,raid})
                {
                    d.SetObserverFixture(scout,sample);
                    d.Step();
                    SeatPacket(d.View(seat),out var seen);
                    Require(seen.Layout.TrySite(node,out var resurvey) && resurvey==seam &&
                        seen.KnownSeam(node) && seen.Observed(node) && seen.SurveyTick(node)==d.Tick &&
                        seen.SurveyTick(node)>surveyed && seen.Units.Any(c=>c.Id==raider) &&
                        seen.Remaining[node]==(d==quiet ? before : before-stolen),"Scouting failed to reveal the extraction");
                }
                Scenario.ObserveOutcome($"HiddenOre/seat-{seat}", new {
                    SamePacket = samePacket, Stolen = stolen, Original = before,
                    Untouched = quiet.View(seat).Remaining[node], Resurveyed = raid.View(seat).Remaining[node],
                    BeforeTick = surveyed, AfterTick = raid.View(seat).SurveyTick(node)
                }, "RIDGE_SCENARIOS.DuelChecks.HiddenOre");
            }
            Console.WriteLine("PASS both seats: area, discovery, hidden theft, dated survey, restore, seek and legal rescout");
            ScoutEconomy();
        }

        // Authored controls use nominal amounts on a real private draw.
        // Pin only the frontage cases the test actually needs. Validate
        // each pin and the entire resulting placement through production.
        private static RidgeMap DirectedFrontage(RidgeMap survey,params int[] ids)
        {
            var generated=survey.WithPrivateDeposits();
            var rows=Enumerable.Range(0,survey.SiteTotal).Select(id=>
            {
                var site=generated.Site(id);
                return (Id:id,site.X,site.Y);
            }).ToArray();
            foreach(int id in ids)
            {
                var site=survey.Site(id);
                var pin=(Id:id,site.X,site.Y);
                try { survey.WithDeposits(new[]{pin},false); }
                catch(ArgumentException failure)
                {
                    throw new InvalidOperationException($"Invalid {survey.Code} frontage {pin}",failure);
                }
                rows[id]=pin;
            }
            return survey.Survey.WithDeposits(rows,true,new ushort[survey.SiteTotal]);
        }

        // The occupied 615W draw starts with only home ore known. Another
        // opening may already have both minerals or a pending inspection.
        private static void ScoutEconomy()
        {
            Require(RidgeMap.TryRollBoard(615,false,RidgeConfig.Standard.CoverCount,null,out var survey),
                "Prospecting survey unavailable");
            // Expansion slots follow the actual founding inventory.
            // Keep the original paired yard controls by commodity and
            // expansion order, regardless of how many pads were offered.
            var fields=Enumerable.Range(survey.FoundingSites,survey.DrySites-survey.FoundingSites)
                .Where(id=>!survey.CoastNode(id)).ToArray();
            int inner=fields.First(id=>survey.DepositClass(id).Type==3);
            int outer=fields.Last(id=>survey.DepositClass(id).Type==3);
            int lateral=fields.Last(id=>survey.DepositClass(id).Type==4);
            Require(inner!=outer && survey.ReserveBase(lateral)!=survey.ReserveBase(outer),
                "Prospecting requires independent inner, outer and rare controls");
            var map=DirectedFrontage(survey,inner,outer,lateral);
            int costs=RidgeConfig.Standard.Price(Hull.Depot)+2*RidgeConfig.Standard.Price(Hull.Scout);
            var d=Scenario.Open(Arena.Ridge,Side.FarShore,Side.Custodians,CapacityRules(("startAlloy",costs)),
                survey:map,deployments:map.PairedDrawCount-1);
            Require(d.Apply(0,Ready) && d.Apply(1,Ready) && d.AllActiveSeatsReady,"Prospecting readiness");
            for(int i=0;i<2;i++)
            {
                for(int seat=0;seat<2;seat++)
                    Order(d,seat,Maneuver.Train,Own(d,seat,Hull.Base).Id,(int)Hull.Scout);
                Advance(d,d.Config.Duration(Hull.Scout)+d.Config.DeployTicks);
            }
            for(int seat=0;seat<2;seat++)
            {
                var report=d.View(seat);
                Require(report.Config.Fog && report.Stock==d.Config.Price(Hull.Depot) &&
                    !Enumerable.Range(0,report.Layout.DrySites).Any(i=>report.KnownSeam(i) && report.Layout.Site(i).Type!=0),
                    $"Seat {seat} needs an unknown opening survey and a paid pair");
                Duel.InspectSurveyChoice(report);
            }

            // Separate crews inspect the two actual alloy frontages.
            // Sight, price and construction use the ordinary game path.
            foreach(var (seat,node,extended) in new[]{(0,inner,false),(1,outer,true)})
            {
                var before=d.View(seat);
                Require(!before.KnownSeam(node) && !Duel.InspectFrontage(before,node,false).HasValue,
                    "A public indication authorized a private depot location");
                var worker=Own(d,seat,Hull.Worker).Id;
                var pickup=map.PickupAt(node,RidgeLayout.SlotCount/2);
                var lane=Enumerable.Range(0,RidgeLayout.SlotCount).Select(i=>map.PickupAt(node,i))
                    .First(p=>!before.Layout.Blocked(p.X,p.Y));
                d.SetObserverFixture(worker,lane);
                d.Step();
                var v=d.View(seat);
                var mapNow=v.Layout;
                Require(mapNow.TrySite(node,out var actual) && actual==map.Site(node) &&
                    v.Observed(node) && v.Remaining[node]>0 && !d.View(1-seat).KnownSeam(node) &&
                    RidgeStanding.SupplyReason(v,node).Length==0,"The working survey was unavailable or leaked");
                Require(!Duel.InspectFrontage(v,node,true).HasValue,"Offered an overrun lot");
                var order=Duel.InspectFrontage(v,node,false) ??
                    throw new InvalidOperationException($"No reachable depot bid on surveyed seam {node}");
                var site=new RidgeSite(0,seat,Hull.Depot,order.X,order.Y,scale:mapNow.Scale);
                var door=site.Delivery(RidgeLayout.SlotCount/2,order.Y>pickup.Y);
                Require(order.Action==Maneuver.PlaceDepot && (Math.Abs(order.X-pickup.X)>8*RidgeLayout.Clearance)==extended &&
                    mapNow.Clear(pickup.X,pickup.Y,door.X,door.Y) &&
                    RidgeSiting.Probe(v,order.Unit,Hull.Depot,order.X,order.Y).Length==0,
                    $"Depot at {order.X},{order.Y} lost the {(extended?"outer":"inner")} haul on {node}");
                Scenario.Order(d,seat,order);
                var bidder=Actor(d,seat,order.Unit);
                Require(d.View(seat).Stock==v.Stock-v.Config.Price(Hull.Depot) &&
                    bidder.State==Work.Build && !bidder.RouteHeld,"Bid was not a funded, routed construction order");
            }
            SideFrontage(map,lateral);
            Console.WriteLine("PASS paid reconnaissance, private survey, denied lots, inner and outer bids and a paid lateral rare haul");
        }

        // The occupied 615W rare shelf has ground beside the seam but no
        // supported lot on either end of the usual service axis. Stage the
        // observer only. The bidder, payment, foundation and haul are live.
        private static void SideFrontage(RidgeMap map,int node)
        {
            const int seat=1;
            int price=RidgeConfig.Standard.Price(Hull.Depot);
            var d=Scenario.Open(Arena.Ridge,Side.FarShore,Side.Custodians,CapacityRules(("startAlloy",price)),
                survey:map,deployments:map.PairedDrawCount-1);
            Require(d.Apply(0,Ready) && d.Apply(seat,Ready) && d.AllActiveSeatsReady,"Side frontage readiness");
            var before=d.View(seat);
            Require(!before.KnownSeam(node) && !Duel.InspectFrontage(before,node,false).HasValue,
                "Lateral depot inferred a hidden survey");
            var pickup=map.PickupAt(node,RidgeLayout.SlotCount/2);
            int id=Own(d,seat,Hull.Worker).Id;
            d.SetObserverFixture(id,pickup);
            d.Step();
            var v=d.View(seat);
            Require(v.Observed(node) && v.Remaining[node]>0 && !d.View(0).KnownSeam(node) &&
                !Duel.InspectFrontage(v,node,true).HasValue,"Private or denied lateral survey");
            var bid=Duel.InspectFrontage(v,node,false) ??
                throw new InvalidOperationException("No supported offer beside the surveyed rare shelf");
            var lot=new RidgeSite(0,seat,Hull.Depot,bid.X,bid.Y,bid.Heading,v.Layout.Scale);
            Require(bid.Unit==id && bid.Action==Maneuver.PlaceDepot &&
                Math.Abs(pickup.X-lot.X)>lot.HalfX && Math.Abs(pickup.Y-lot.Y)<lot.HalfY &&
                RidgeSiting.Probe(v,id,Hull.Depot,bid.X,bid.Y,bid.Heading).Length==0,
                $"Invalid side frontage bid #{bid.Unit} for #{id}: {bid.X},{bid.Y} vs {pickup}");
            for(int i=0;i<RidgeLayout.SlotCount;i++)
            {
                var hand=v.Layout.PickupAt(node,i);
                Require(!RidgeConvoy.Blocks(lot,Hull.Worker,hand.X,hand.Y),"Lot obstructs the pickup row");
            }
            Scenario.Order(d,seat,bid);
            Require(d.View(seat).Stock==v.Stock-price && !Actor(d,seat,id).RouteHeld,"Unfunded or stranded builder");
            Until(d,d.Config.Duration(Hull.Depot)+60*Duel.Rate,()=>d.View(seat).Units.Any(c=>c.Seat==seat &&
                c.Kind==Hull.Depot && c.BuildTicks==0 && c.Heading==bid.Heading),"Side frontage unfinished");
            int receiver=Own(d,seat,Hull.Depot).Id;
            Order(d,seat,Maneuver.Gather,id,node);
            Until(d,60*Duel.Rate,()=>d.HarvestSample(id).Cargo>0 && d.HarvestSample(id).Receiver==receiver,
                "No loaded route to the new side frontage");
            Until(d,60*Duel.Rate,()=>d.View(seat).DeliveredRare>v.DeliveredRare,"No spendable rare return");
        }
    }
}
