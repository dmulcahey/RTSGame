#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using static Crossing.RidgeLayout;

namespace Crossing
{
    public sealed partial class Duel
    {
        internal (bool Current,bool Outbound,bool Receiver) PickupDutyCoverage(int actor,int node,int face)
        {
            var worker=Find(actor)!;
            var source=layout.Site(node);
            var q=layout.PickupAt(node,face);
            return (RidgeVisible(worker.Seat,source.X,source.Y),
                SafeTrip(worker,FieldRoute(worker,q.X,q.Y)),
                TryReceiver(worker,node,face,q.X,q.Y,out _,out _,out _,out _));
        }

        internal string PickupDutyStatus(int actor)
        {
            var worker=Find(actor)!;
            return $"tick {Tick}, check {worker.CheckAt}, duty {worker.Duty}, wait {worker.Standby}, source {worker.NodeId}";
        }

        internal static int SupplyTestReach(DuelView view) => RidgeOpponent.SupplyTestReach(view);
        internal bool ServiceBids(int seat) => RidgeOpponent.ServiceBids(ControllerView(seat).Rules);
        internal void SiteBids(bool fourth) => RidgeOpponent.SiteBids(this,ControllerView(0).Rules,fourth);

        internal (int Worker,Directive Build) DistantBid(DuelView view,int node,bool hidden=false,bool blocked=false) =>
            RidgeOpponent.DistantBid(this,view,node,hidden,blocked);

        private sealed partial class RidgeOpponent
        {
            internal static int SupplyTestReach(DuelView view) =>
                view.Config.Speed(Hull.Worker,view.Own)*LocalHaulSeconds;

            // Swap the suggested home on a detached report, leaving occupied
            // positions and the set of known deposits unchanged.
            // The host still adjudicates the unmodified world and crew.
            internal static (int Worker,Directive Build) DistantBid(Duel game,DuelView view,int node,
                bool hidden,bool blocked)
            {
                using var plan=new Decision(view,null);
                var memory=new RidgeOpponent();
                var bids=new SupplyMap(plan,memory.exhausted,(_,_)=>false,memory.reconsider,null,new PlanWriter(game));
                var worker=plan.Workers[0];
                var assigned=new int[view.Layout.SiteTotal];
                var offers=new SupplyRank[assigned.Length];
                int count=bids.Rank(worker,assigned,0,0,offers);
                var loads=offers.Take(count).Select(c=>c.Id).ToArray();
                bool pickup=bids.HasPickup(memory,worker,node,0);
                var kind=bids.Plan(plan.Workers,null,false,false,out var focus);
                if(hidden)
                {
                    if(view.KnownSeam(node) || view.Layout.TrySite(node,out _) || pickup ||
                        loads.Contains(node) || kind==Hull.Depot && focus.Node==node)
                        throw new Exception("An unknown deposit entered a supply bid.");
                    return default;
                }
                var p=view.Layout.Site(node);
                int distance=SupplyTestReach(view);
                if(plan.Workers.Any(c=>Distance(c,p.X,p.Y)<=Squared(distance)))
                    throw new Exception("Expected a distant expansion.");
                if(!bids.LocalAlloy || !blocked && (loads.Length<2 || loads[0]!=HomeNode(game.View(view.Seat).HomePad) ||
                    !loads.Contains(node) || !pickup || kind!=Hull.Depot || focus.Node!=node))
                    throw new Exception($"Home {view.HomePad}, local {bids.LocalAlloy}, loads {string.Join(",",loads)}, "+
                        $"pickup {pickup}, expected {node}, received {kind} {focus.Node}.");
                if(blocked && pickup) throw new Exception("Sealed pickup row still offered.");
                Directive offer=default;
                var builder=bids.Dispatch(memory,Hull.Depot,(p.X,p.Y,0,node),plan.Workers,
                    (_,order)=>{ offer=order; return true; });
                if((builder==null)!=blocked) throw new Exception($"Wrong distant receiver result with obstruction {blocked}.");
                return (worker.Id,offer);
            }

            internal static bool ServiceBids(DuelView view)
            {
                using var plan=new Decision(view,null);
                var memory=new RidgeOpponent();
                var bids=new SupplyMap(plan,memory.exhausted,(_,_)=>false,memory.reconsider,null,default);
                return bids.CompareService();
            }

            private sealed partial class SupplyMap
            {
                // Deliberately interrupt a real, surveyed worker lane. Place
                // only the barrier in a detached report. The chosen lot must
                // fit a normal rotated depot, including the occupied opening.
                internal bool CompareService()
                {
                    // Only the first of two haul pages admits a delivery.
                    // Both the second crew and its third face must still
                    // receive a turn while that same haul is admissible.
                    var seen=new HashSet<(int Crew,int Face)>();
                    for(int cut=0;cut<6*(SlotCount*2+RidgeSite.Faces);cut++)
                    {
                        var (haul,approach)=BidPages(cut,true);
                        if(Page(SlotCount+1,SlotCount,haul)==0)
                            seen.Add((approach%2,approach/2%3));
                    }
                    if(seen.Count!=6) throw new Exception("Haul paging lost a construction approach");
                    var map=view.Layout;
                    int node=HomeNode(view.HomePad);
                    if(!view.KnownSeam(node) || !seams.Contains(node))
                        throw new Exception("The controller has not surveyed its home seam.");
                    const int mid=SlotCount/2;
                    var centre=map.PickupAt(node,mid);
                    int wall=map.Scale.Wall(Hull.Worker);
                    int dx=Math.Abs(centre.X-map.PickupAt(node,0).X);
                    var size=map.Scale.Site(Hull.Depot);
                    int lip=size.HalfY+map.Scale.Service(Hull.Worker);
                    int fitted=0, directFits=0, alternateFits=0, isolated=0;
                    var sources=Enumerable.Range(0,SlotCount).Select(i=>map.PickupAt(node,i)).ToArray();
                    int bearing=Math.Sign(centre.Y-map.Site(node).Y);
                    foreach(int run in new[]{2*dx,local/2,2*local/3})
                    foreach(var (u,v) in new[]{(0,bearing),(1,bearing),(-1,bearing),(1,0),(-1,0),(0,-bearing)})
                    foreach(int shift in new[]{0,-3*wall,3*wall,-6*wall,6*wall})
                    foreach(int heading in new[]{RidgeHeading.QuarterTurn,RidgeHeading.QuarterTurn/2,3*RidgeHeading.QuarterTurn/2})
                    {
                        int distance=run+lip;
                        var site=new RidgeSite(0,view.Seat,Hull.Depot,centre.X+u*distance+v*shift,
                            centre.Y+v*distance-u*shift,heading,map.Scale);
                        if(!map.Fits(site)) continue;
                        fitted++;
                        bool north=site.ToLocal(centre.X,centre.Y).Y<0;
                        var plain=map.WithSites(map.Structures.Append(site).ToArray(),map.Supports);
                        bool Free(RidgeMap m,(int X,int Y) q)=>!m.Blocked(q.X,q.Y) &&
                            m.Visible(q.X,q.Y,site.X,site.Y) && RidgeConvoy.Fits(m,Hull.Worker,q.X,q.Y);
                        bool Straight(RidgeMap m,(int X,int Y) p,(int X,int Y) q)=>Free(m,q) &&
                            RidgeSpan(p.X,p.Y,q.X,q.Y)<=(long)local*local &&
                            RidgeConvoy.Clear(m,Hull.Worker,p.X,p.Y,q.X,q.Y);
                        var doors=Enumerable.Range(0,SlotCount).Select(i=>site.Delivery(i,north)).ToArray();
                        var first=(from p in sources from q in doors where Straight(plain,p,q)
                            orderby RidgeSpan(p.X,p.Y,q.X,q.Y) select (From:p,To:q)).FirstOrDefault();
                        if(first==default) continue;
                        directFits++;
                        var door=first.To;
                        RidgeMap Barrier(int x,int y,int width,int depth)
                        {
                            var block=new RidgeSite(-1,view.Seat,Hull.Tower,x,y,width,depth,scale:map.Scale);
                            return plain.WithSites(plain.Structures.Append(block).ToArray(),plain.Supports);
                        }
                        var side=Barrier(door.X,door.Y,1,1);
                        if(!side.Blocked(door.X,door.Y) ||
                            !sources.Any(p=>doors.Any(q=>q!=door && Straight(side,p,q)))) continue;
                        alternateFits++;
                        // Fit the separating obstruction to the actual
                        // projected straight lines. Then independently require
                        // a routed leg while every straight leg stays blocked.
                        var stands=doors.Concat(Enumerable.Range(0,SlotCount).Select(i=>site.Delivery(i,!north)))
                            .Concat(Enumerable.Range(0,RidgeSite.Faces).Select(site.Approach)).Distinct().ToArray();
                        var straightLegs=(from p in sources from q in stands
                            where Straight(plain,p,q) select (From:p,To:q)).ToArray();
                        RidgeMap? detourGround=null;
                        (int X,int Y) pickup=default,to=default;
                        foreach(bool across in new[]{Math.Abs(door.X-centre.X)>=Math.Abs(door.Y-centre.Y),
                            Math.Abs(door.X-centre.X)<Math.Abs(door.Y-centre.Y)})
                        foreach(int part in new[]{2,1,3})
                        {
                            if(detourGround!=null) break;
                            int Axis((int X,int Y) p)=>across ? p.X : p.Y;
                            int Cross((int X,int Y) p)=>across ? p.Y : p.X;
                            int plane=Axis(centre)+(Axis(door)-Axis(centre))*part/4;
                            if(straightLegs.Length==0 || straightLegs.Any(leg=>
                                (long)(Axis(leg.From)-plane)*(Axis(leg.To)-plane)>=0)) continue;
                            var cuts=straightLegs.Select(leg=>Cross(leg.From)+(Cross(leg.To)-Cross(leg.From))*
                                ((double)plane-Axis(leg.From))/(Axis(leg.To)-Axis(leg.From))).ToArray();
                            int lo=(int)Math.Floor(cuts.Min()),hi=(int)Math.Ceiling(cuts.Max());
                            int center=lo+(hi-lo)/2,half=(hi-lo+1)/2+1;
                            var bent=across ? Barrier(plane,center,1,half) : Barrier(center,plane,half,1);
                            if(sources.Any(p=>stands.Any(q=>Straight(bent,p,q)))) continue;
                            isolated++;
                            var routes=(from p in sources from q in doors
                                where Free(bent,q) && RidgeSpan(p.X,p.Y,q.X,q.Y)<=(long)local*local
                                orderby RidgeSpan(p.X,p.Y,q.X,q.Y)
                                select (From:p,To:q)).Take(SlotCount);
                            foreach(var leg in routes)
                            {
                                var path=FieldRoute(leg.From.X,leg.From.Y,leg.To.X,leg.To.Y,bent);
                                if(path is not {Count:>1} || RidgeStanding.RouteLength(leg.From.X,leg.From.Y,path)>local)
                                    continue;
                                detourGround=bent;
                                (pickup,to)=(leg.From,leg.To);
                                break;
                            }
                        }
                        if(detourGround==null) continue;
                        var sealedRow=Barrier(centre.X,centre.Y,dx,wall);
                        if(!Enumerable.Range(0,SlotCount).All(i=>
                            {var p=map.PickupAt(node,i);return sealedRow.Blocked(p.X,p.Y);})) continue;
                        double direct=DeliveryLeg(node,site,plain,Cut,out var straight);
                        double lateral=DeliveryLeg(node,site,side,Cut,out var shifted);
                        double detour=DeliveryLeg(node,site,detourGround,Cut,out var turned);
                        double refused=DeliveryLeg(node,site,sealedRow,Cut,out var closed);
                        Console.WriteLine($"Local {local} mm, pickup {pickup} to {to}, straight {direct}, side {lateral}, detour {detour}, sealed {refused}");
                        if(direct>local || lateral>local || detour>local || !double.IsPositiveInfinity(refused) ||
                            straight!=Bid.Accepted || shifted!=Bid.Accepted || turned!=Bid.Accepted || closed!=Bid.Refused ||
                            DeliveryLeg(node,site,plain,Cut,out _)!=direct)
                            throw new Exception("Missed an open side lane, detour, closure or reopening.");
                        if(SinglePage(detourGround,site,sources,stands,(pickup,to)) is not {} page)
                        {
                            Console.WriteLine($"No single-page detour at {(site.X,site.Y)} heading {heading}");
                            continue;
                        }
                        CompareUnfinished(node,site,page.Ground,page.AllShort,sealedRow);
                        Console.WriteLine($"PASS rotated depot on {map.Code}/{node}: alternate door, routed detour, closed and reopened frontage");
                        return true;
                    }
                    Console.WriteLine($"No rotated test frontage on {map.Code}/{node}: "+
                        $"{fitted} fitted, {directFits} direct, {alternateFits} alternate, {isolated} separated.");
                    return false;
                }

                private Battlefield.Leg? serviceFault;
                private int serviceFound;
                partial void ServiceLeg(ref Battlefield.Leg leg)
                {
                    if(leg.Resolution==Battlefield.RouteResolution.Found) serviceFound++;
                    if(serviceFault is {} fault) leg=fault;
                }

                // More than one page is Deferred whatever its legs answered.
                // Close spare pickups and doors on the real detour until one
                // page reads every short leg, keeping one routed haul open.
                private (RidgeMap Ground,bool AllShort)? SinglePage(RidgeMap detour,RidgeSite site,
                    (int X,int Y)[] sources,(int X,int Y)[] stands,((int X,int Y) From,(int X,int Y) To) known)
                {
                    int wall=detour.Scale.Wall(Hull.Worker);
                    bool Free(RidgeMap m,(int X,int Y) q)=>!m.Blocked(q.X,q.Y) && RidgeConvoy.Fits(m,Hull.Worker,q.X,q.Y);
                    bool Start(RidgeMap m,(int X,int Y) p)=>!site.Blocks(p.X,p.Y,wall) && Free(m,p);
                    bool Door(RidgeMap m,(int X,int Y) q)=>Free(m,q) && m.Visible(q.X,q.Y,site.X,site.Y);
                    bool Short(RidgeMap m,(int X,int Y) p,(int X,int Y) q)=>Start(m,p) && Door(m,q) &&
                        FieldRoute(p.X,p.Y,q.X,q.Y,m) is {Count:>1} path &&
                        RidgeStanding.RouteLength(p.X,p.Y,path)<=local;
                    long limit=(long)local*local;
                    var centre=sources[SlotCount/2];
                    bool north=site.ToLocal(centre.X,centre.Y).Y<0;
                    var preferred=site.Delivery(ReceivingLane(site,centre,north,SlotCount/2),north);
                    var hauls=(from p in sources where Start(detour,p) from q in stands where Door(detour,q)
                        orderby RidgeSpan(p.X,p.Y,q.X,q.Y) select (From:p,To:q)).Take(SlotCount).ToArray();
                    foreach(var haul in hauls.Prepend(known).Distinct())
                    {
                        if(!Short(detour,haul.From,haul.To)) continue;
                        var ground=detour;
                        int id=-2;
                        foreach(var spare in sources.Concat(stands).Distinct())
                        {
                            if(spare==haul.From || spare==haul.To || !Free(ground,spare)) continue;
                            var block=new RidgeSite(id--,view.Seat,Hull.Tower,spare.X,spare.Y,1,1,scale:detour.Scale);
                            var next=ground.WithSites(ground.Structures.Append(block).ToArray(),ground.Supports);
                            if(Short(next,haul.From,haul.To)) ground=next;
                        }
                        // A clear long preferred lane is already direct proof.
                        if(RidgeConvoy.Clear(ground,Hull.Worker,centre.X,centre.Y,preferred.X,preferred.Y)) continue;
                        var spans=(from p in sources where Start(ground,p) from q in stands where Door(ground,q)
                            select RidgeSpan(p.X,p.Y,q.X,q.Y)).ToArray();
                        if(spans.Count(span=>span<=limit)>SlotCount) continue;
                        return (ground,spans.All(span=>span<=limit));
                    }
                    return null;
                }

                // One reader sees the same ground answered, interrupted and
                // denied, then a changed chart. No earlier answer may linger.
                private void CompareUnfinished(int node,RidgeSite site,RidgeMap ground,bool allShort,RidgeMap sealedRow)
                {
                    (double Cost,Bid Result) Expect(RidgeSite receiver,RidgeMap chart,Battlefield.Leg? fault,
                        Bid expected,bool routed,string step)
                    {
                        serviceFound=0;
                        serviceFault=fault;
                        try
                        {
                            double cost=DeliveryLeg(node,receiver,chart,Cut,out var result);
                            if(result!=expected || (serviceFound>0)!=routed ||
                                (expected==Bid.Accepted ? cost>local : !double.IsPositiveInfinity(cost)))
                                throw new Exception($"{step} haul was {result} at {cost} after {serviceFound} routes, expected {expected}.");
                            return (cost,result);
                        }
                        finally { serviceFault=null; }
                    }
                    var open=Expect(site,ground,null,Bid.Accepted,true,"Routed");
                    Expect(site,ground,Battlefield.Leg.Incomplete,Bid.Deferred,true,"Interrupted");
                    if(Expect(site,ground,null,Bid.Accepted,true,"Retried")!=open)
                        throw new Exception("An interrupted haul changed its retry.");
                    Expect(site,ground,default(Battlefield.Leg),allShort ? Bid.Refused : Bid.Unknown,true,"Denied");
                    Expect(site,sealedRow,null,Bid.Refused,false,"Sealed");
                    if(Expect(site,ground,null,Bid.Accepted,true,"Reopened")!=open)
                        throw new Exception("A sealed report changed the reopened haul.");
                    var centre=ground.PickupAt(node,SlotCount/2);
                    var remote=new RidgeSite(0,view.Seat,Hull.Depot,centre.X+4*ground.Margin,centre.Y,scale:ground.Scale);
                    Expect(remote,ground,null,Bid.Unknown,false,"Remote");
                    Console.WriteLine($"PASS single haul page on {ground.Code}/{node}: routed {open.Cost}, interrupted, retried, "+
                        $"denied {(allShort ? Bid.Refused : Bid.Unknown)}, sealed, reopened and remote");
                }
            }

            // Refuse earlier dispatches without modifying the report. The
            // first accepted order must still pass the real authority.
            internal static void SiteBids(Duel game,DuelView view,bool fourth)
            {
                using var plan=new Decision(view,null);
                var memory=new RidgeOpponent();
                var bids=new SupplyMap(plan,memory.exhausted,(_,_)=>false,memory.reconsider,null,new PlanWriter(game));
                var home=plan.Base!;
                const Hull kind=Hull.Tower;
                var lots=new HashSet<(int,int)>();
                var hands=new HashSet<int>();
                int before=view.Stock;
                bool Issue(int seat,Directive d)
                {
                    if(!view.Units.Any(u=>u.Id==d.Unit && u.Seat==seat && u.Kind==Hull.Worker && !u.Placement) ||
                        RidgeSiting.Probe(view,d.Unit,kind,d.X,d.Y).Length!=0)
                        throw new Exception("Invalid construction finalist.");
                    lots.Add((d.X,d.Y));
                    hands.Add(d.Unit);
                    return (fourth ? lots.Count==4 : hands.Count==3) && game.Apply(seat,d);
                }
                // On this surveyed flank a watch can cover the exposed
                // approach beyond the first settlement. Staging the objective
                // leaves actual lots, fit, crews and dispatch to the game.
                var plate=view.Layout.Scale.Site(kind);
                var point=(X:home.X-2*plate.Width,Y:home.Y+3*plate.Depth);
                var builder=bids.Dispatch(memory,kind,(point.X,point.Y,0,-1),plan.Workers,Issue);
                Console.WriteLine($"Fourth lot {fourth}, distinct lots {lots.Count}, crews {hands.Count}, issued {builder?.Id}");
                if(builder==null || game.View(view.Seat).Stock!=before-view.Config.Price(kind) ||
                    !game.View(view.Seat).Units.Any(c=>c.Id==builder.Id && c.Placement && c.PaidAlloy==view.Config.Price(kind)))
                    throw new Exception(fourth ? "A fourth legal lot was never offered." : "A third legal worker was never offered.");
                Console.WriteLine(fourth ? "PASS paid fourth construction lot" : "PASS paid third construction crew");
            }
        }
    }

    public static partial class DuelChecks
    {
        // Staged 68231W regression on an occupied opening. Place a legal
        // tower by the realized pickup row, where it leaves generic clearance
        // but clips this worker's turn. Verify direct and standing orders.
        internal sealed record HarvestPickupChoiceInputs(int Worker,int Node,int Blocked,int Alternate);

        private static readonly Lazy<RidgeScaleSnapshot> PickupChoiceScale=new(()=>
        {
            var basis=RidgeScale.Default;
            var chassis=basis.For(Side.FarShore,Hull.Worker);
            return basis.With(new RidgeScaleEdit(chassis.Key,width:3*basis.Wall(Hull.Worker)));
        });

        internal static RidgeScaleSnapshot HarvestPickupChoiceScale() => PickupChoiceScale.Value;

        private static RidgeConfig PickupChoiceRules() => CapacityRules(("fog",1),("startAlloy",2000),
            ("startingWorkers",1),("startingGuards",0),("worksEnabled",0));

        private static RidgeMap HarvestPickupChoiceSurvey() =>
            RidgeMap.Generate(68231,false).WithScale(HarvestPickupChoiceScale());

        private static readonly Lazy<RidgeMap> PickupChoiceGround=new(()=>
        {
            // The wider worker changes every seam's required frontage.
            // Accept only a private draw realized on this scaled survey.
            var authority=Scenario.Situation.DepositSurvey(HarvestPickupChoiceSurvey(),"harvest-pickup-choice",
                "HARVEST_LANES.PickupChoice");
            Require(Enumerable.Range(0,authority.SiteTotal).All(id=>authority.DepositYield(id)!=0),
                "The pickup witness requires realized private deposits.");
            return authority;
        });

        internal static (Duel Game,HarvestPickupChoiceInputs Inputs) AuthorHarvestPickupChoice()
        {
            var field=PickupChoiceGround.Value;
            var scale=field.Scale;
            int wall=scale.Wall(Hull.Worker);
            Require(wall>Clearance,"Wider worker did not exceed general clearance");
            var rules=PickupChoiceRules();
            var checkedHomes=new HashSet<int>();
            for(int draw=0;draw<field.PairedDrawCount;draw++)
            {
                var game=new Duel(Arena.Ridge,Side.Custodians,Side.FarShore,rules,
                    survey:field,deployments:draw);
                CapacityStart(game);
                var view=game.View(0);
                if(checkedHomes.Add(view.HomePad) && PreparePickupChoice(game,view,scale,wall) is {} cut)
                {
                    Scenario.Record(cut.Game,Duel.Rate,1,seed:68231,openingTerrain:field);
                    return cut;
                }
            }
            throw new InvalidOperationException("No legal tower exposing a worker-width pickup failure on 68231W.");
        }

        private static (Duel Game,HarvestPickupChoiceInputs Inputs)? PreparePickupChoice(
            Duel game,DuelView view,RidgeScaleSnapshot scale,int wall)
        {
            var map=view.Layout;
            int worker=Own(game,0,Hull.Worker).Id,node=HomeNode(view.HomePad);
            var seam=map.Site(node);
            foreach(int slot in new[]{0,SlotCount-1})
            foreach(int inset in new[]{(wall+Clearance)/2,Clearance+1,wall-1}.Distinct())
            foreach(int end in new[]{wall/2,0,wall})
            {
                int offset=-scale.Site(Hull.Tower).HalfY-end;
                var p=map.PickupAt(node,slot);
                int dx=Math.Sign(p.X-seam.X),dy=Math.Sign(p.Y-seam.Y);
                int x=p.X+dx*(scale.Site(Hull.Tower).HalfX+inset);
                var tower=new RidgeSite(0,0,Hull.Tower,x,p.Y+dy*offset,scale:scale);
                if(!map.Fits(tower) || RidgeSiting.Probe(view,worker,Hull.Tower,x,tower.Y).Length!=0) continue;
                var start=(X:p.X-dx*(wall-Clearance)/2,Y:p.Y+dy*2*wall);
                if(!game.OpenForStage(worker,start.X,start.Y)) continue;
                int next=slot==0 ? 1 : slot-1;
                var q=map.PickupAt(node,next);
                var placed=map.WithSites(map.Structures.Append(tower).ToArray(),map.Supports);
                if(!RidgeConvoy.Fits(map,Hull.Worker,p.X,p.Y) || placed.Blocked(p.X,p.Y) ||
                    RidgeConvoy.Fits(placed,Hull.Worker,p.X,p.Y) ||
                    !RidgeConvoy.Fits(placed,Hull.Worker,q.X,q.Y) ||
                    RidgeConvoy.Plan(placed,Hull.Worker,start.X,start.Y,q.X,q.Y)==null) continue;
                game.StageReach(worker,start);
                game.StageConvoyTowers(new[]{tower});
                var inputs=new HarvestPickupChoiceInputs(worker,node,slot,next);
                Require(PickupChoiceClearance(game,inputs),
                    $"Expected the nearest pickup blocked only for this worker and the next open. {p} / {q}");
                var opening=WatchPickupRoutes(game,worker,node,next,q);
                return (opening,inputs);
            }
            return null;
        }

        private static bool PickupChoiceClearance(Duel game,HarvestPickupChoiceInputs inputs)
        {
            var view=game.View(0);
            if(inputs.Node!=HomeNode(view.HomePad) ||
                !((inputs.Blocked==0 && inputs.Alternate==1) ||
                    (inputs.Blocked==SlotCount-1 && inputs.Alternate==SlotCount-2)) ||
                view.ReportedContact(inputs.Worker) is not {Seat:0,Kind:Hull.Worker,State:Work.Idle,Cargo:0} worker)
                return false;
            var known=view.Layout;
            var p=known.PickupAt(inputs.Node,inputs.Blocked);
            var q=known.PickupAt(inputs.Node,inputs.Alternate);
            return !known.Blocked(p.X,p.Y) && !RidgeConvoy.Fits(known,Hull.Worker,p.X,p.Y) &&
                RidgeConvoy.Fits(known,Hull.Worker,q.X,q.Y) &&
                RidgeConvoy.Plan(known,Hull.Worker,worker.X,worker.Y,q.X,q.Y)!=null;
        }

        internal static bool AtHarvestPickupChoiceCut(Duel game,HarvestPickupChoiceInputs inputs)
        {
            var survey=PickupChoiceGround.Value;
            return game.SourceSeed==68231 && game.Tick==1 && game.StagedSource && !game.Solo &&
                game.AllActiveSeatsReady && game.Config.Equals(PickupChoiceRules()) &&
                survey.SameSurvey(game.CheckpointTerrain) && survey.SameDeposits(game.ResourceFixtureMap) &&
                PickupChoiceClearance(game,inputs);
        }

        internal static void PickupChoice()
        {
            const string id="harvest-pickup-choice";
            var (opening,inputs)=Scenario.Situation.Load<HarvestPickupChoiceInputs>(id,startGameplay:false,
                compareRecording:false);
            using var setup=opening.Recording!;
            var ground=opening.CheckpointTerrain.DepositGround();
            var checkpoint=opening.CaptureCheckpoint();
            var knowledge=opening.CaptureKnowledge();
            var (worker,node,slot,next)=inputs;
            foreach(bool duty in new[]{false,true})
            {
                var trial=checkpoint.Restore();
                trial.RestoreKnowledge(knowledge);
                using var recording=Scenario.Record(trial,Duel.Rate,1,openingTerrain:ground);
                string mode=duty ? "standing-duty" : "direct-gather";
                Scenario.Situation.CompareDirect(id,inputs,trial,mode,()=>
                {
                    int before=trial.View(0).Stock;
                    using(Scenario.TimedGameplay(trial,mode))
                    {
                        if(duty) Order(trial,0,Maneuver.Duty,worker,(int)Duty.Alloy);
                        else Require(trial.Apply(0,new Directive(Maneuver.Gather,worker,node)),"Direct gather rejected despite open second face");
                        trial.Step();
                        int actual=trial.HarvestSample(worker).Face;
                        Require(actual==next,$"Wrong pickup {actual} expected {next} on duty {duty}, {trial.PickupDutyStatus(worker)}");
                        Until(trial,30*Duel.Rate,()=>trial.HarvestSample(worker).Cargo>0,"Empty alternate pickup");
                        Until(trial,30*Duel.Rate,()=>trial.View(0).Stock>before,"Alternate pickup did not deliver");
                    }
                    var (match,replayed)=Scenario.ReplayExport(trial,recording,duty ? ground : null);
                    Require(replayed.VerifiedGame.SaveState().SequenceEqual(trial.SaveState()),
                        "Restored alternate pickup changed the worker or its assignment.");
                    Console.WriteLine($"PASS duty={duty} rejected face {slot}, alternative {next} delivered {trial.View(0).Stock-before} at {trial.Tick}.");
                    return (match.Encode(),match.InputCount);
                },validEndReport:true);
            }
        }

        // Automatic work also needs current sight on the ore and both legs.
        // Add a legal scout only when the occupied opening lacks that sight.
        // Both order branches restore the same authored state.
        private static Duel WatchPickupRoutes(Duel game,int worker,int node,int face,(int X,int Y) pickup)
        {
            var previous=game.CaptureCheckpoint();
            var order=new Directive(Maneuver.Duty,worker,(int)Duty.Alloy);
            (bool Current,bool Outbound,bool Receiver) Coverage(Duel.RecordingCheckpoint point)
            {
                var check=point.Restore();
                Require(check.Apply(0,order),"Duty order rejected before pickup coverage check");
                return check.PickupDutyCoverage(worker,node,face);
            }
            var complete=(Current:true,Outbound:true,Receiver:true);
            var solo=Coverage(previous);
            Console.WriteLine($"Standing pickup {node}/{face} with original observers: ore {solo.Current}, outward {solo.Outbound}, receiver {solo.Receiver}");
            if(solo==complete) return game;
            var hq=Own(game,0,Hull.Base);
            int step=game.Scale.Gap(Hull.Scout,Hull.Worker);
            var middle=(X:pickup.X+(hq.X-pickup.X)/2,Y:pickup.Y+(hq.Y-pickup.Y)/2);
            foreach(var centre in new[]{pickup,middle})
            foreach(int ring in new[]{1,2,4})
            foreach(int dx in new[]{-ring,0,ring})
            foreach(int dy in new[]{-ring,0,ring})
            {
                if(dx==0 && dy==0) continue;
                int x=centre.X+dx*step,y=centre.Y+dy*step;
                if(!game.OpenProjectStand(Hull.Scout,x,y)) continue;
                var watched=previous.Restore();
                watched.StageLandmarkActor(0,Hull.Scout,x,y);
                var observed=watched.CaptureCheckpoint();
                if(Coverage(observed)!=complete) continue;
                Console.WriteLine($"Standing pickup {node}/{face} observed from scout at {(x,y)}");
                return watched;
            }
            throw new InvalidOperationException($"No observed outward and receiving trip for pickup {node}/{face}.");
        }

        // Freeze the generated positions through the authority reader.
        // Authored amounts and exact coordinates are stable between runs.
        private static RidgeMap SupplyBidSurvey()
        {
            return FreezeSupplyGeometry(RidgeMap.Generate(615,true));
        }

        internal static RidgeMap FreezeSupplyGeometry(RidgeMap survey)
        {
            var rows=Enumerable.Range(0,survey.SiteTotal).Select(id=>
            {
                var site=survey.Site(id);
                return (Id:id,site.X,site.Y);
            }).ToArray();
            return survey.WithDeposits(rows,true,new ushort[rows.Length]);
        }

        private static IEnumerable<RidgeMap> SupplyWitnessSurveys(RidgeMap first)
        {
            yield return first;
            foreach(var (seed,compact) in new[]{(68231,false),(615,false),(47,true)})
            {
                if(!RidgeMap.TryRollBoard(seed,compact,RidgeConfig.Standard.CoverCount,null,out var survey))
                    continue;
                RidgeMap accepted;
                try { accepted=FreezeSupplyGeometry(survey); }
                catch(ArgumentException e) when(e.ParamName=="rows")
                {
                    Console.WriteLine($"No authored mineral table for {survey.Code}: {e.Message}");
                    continue;
                }
                yield return accepted;
            }
        }

        internal sealed record HarvestDistantSupplyInputs(int Seed,ulong Survey,int Node,int Home,int Relabel,
            int Observer,int X,int Y);

        internal static (Duel Game,HarvestDistantSupplyInputs Inputs) AuthorHarvestDistantSupply()
        {
            foreach(var map in SupplyWitnessSurveys(SupplyBidSurvey()))
            {
                if(PrepareDistantService(map) is not {} cut) continue;
                Scenario.Record(cut.Game,Duel.Rate,1,seed:cut.Inputs.Seed,openingTerrain:map);
                return cut;
            }
            throw new InvalidOperationException("No independently fitted distant workfront with one newly observed alloy source.");
        }

        internal static bool AtHarvestDistantSupplyCut(Duel game,HarvestDistantSupplyInputs inputs)
        {
            const int seat=0;
            if(game.Tick!=1 || !game.AllActiveSeatsReady || !game.StagedSource || game.Solo ||
                game.SourceSeed!=inputs.Seed || game.CheckpointSurvey.SurveyStamp!=inputs.Survey ||
                !game.Config.Equals(CapacityRules(("startAlloy",2000),("progression",0)))) return false;
            var hidden=game.HeldResourceCut(seat);
            var map=game.ResourceFixtureMap;
            return (uint)inputs.Node<(uint)map.DrySites && map.Active(game.Config,inputs.Node) &&
                !IsRare(map.DepositClass(inputs.Node).Type) && hidden.HomePad==inputs.Home && inputs.Relabel!=inputs.Home &&
                !hidden.KnownSeam(inputs.Node) && hidden.Remaining[HomeNode(inputs.Home)]>0 &&
                map.PickupAt(inputs.Node,SlotCount/2)==(inputs.X,inputs.Y) &&
                hidden.ReportedContact(inputs.Observer) is {Seat:seat,Kind:Hull.Patrol} &&
                game.OpenForStage(inputs.Observer,inputs.X,inputs.Y);
        }

        internal static void DistantSupply()
        {
            const string id="harvest-distant-supply";
            const int seat=0;
            var (opening,inputs)=Scenario.Situation.Load<HarvestDistantSupplyInputs>(id,startGameplay:false,compareRecording:false);
            using var setup=opening.Recording!;
            var game=opening.CaptureCheckpoint().Restore();
            game.RestoreKnowledge(opening.CaptureKnowledge());
            Scenario.Situation.CompareDirect(id,inputs,opening,"distant-supply",()=>
            {
                var hidden=game.HeldResourceCut(seat);
                game.SetObserverFixture(inputs.Observer,(inputs.X,inputs.Y));
                var sight=game.HeldResourceCut(seat);
                Require(DistantDisclosure(game,inputs.Node,hidden,sight),"The one lawful distant deposit was not disclosed on arrival.");
                return (DistantService(game,inputs.Node,hidden,sight,(inputs.X,inputs.Y),inputs.Relabel),2);
            },validEndReport:true);
        }

        private static void ServiceFrontage(RidgeMap first)
        {
            foreach(var survey in SupplyWitnessSurveys(first))
            {
                var game=CapacityGame(CapacityRules(("startAlloy",2000)),solo:false,survey:survey);
                CapacityStart(game);
                for(int seat=0;seat<game.SeatCount;seat++)
                    if(game.ServiceBids(seat)) return;
            }
            throw new InvalidOperationException("No validated short-haul depot frontage supported all four controls.");
        }
        private static long ServiceDistance(int ax,int ay,int bx,int by)
        {
            long dx=(long)ax-bx,dy=(long)ay-by;
            return checked(dx*dx+dy*dy);
        }

        // Give this distant expansion a real nearby workfront beyond the
        // short-haul range. The home producer and its measured starter seam
        // stay in place. Change only the observer across the two knowledge cuts.
        private static (Duel Game,HarvestDistantSupplyInputs Inputs)? PrepareDistantService(RidgeMap map)
        {
            var game=CapacityGame(CapacityRules(("startAlloy",2000),("progression",0)),solo:false,survey:map);
            CapacityStart(game);
            const int seat=0;
            var baseline=game.HeldResourceCut(seat);
            var chart=game.ResourceFixtureMap;
            var hands=baseline.Units.Where(u=>u.Seat==seat && u.Kind==Hull.Worker).OrderBy(u=>u.Id).ToArray();
            Require(hands.Length>=4,"Distant depot control requires an ordinary work crew");
            int observer=Own(game,seat,Hull.Patrol).Id;
            int home=HomeNode(baseline.HomePad),enemyHome=HomeNode(game.View(1-seat).HomePad);
            int reach=Duel.SupplyTestReach(baseline),gap=chart.Scale.Gap(Hull.Worker,Hull.Worker)+1;
            long reach2=(long)reach*reach;
            var hq=Own(game,seat,Hull.Base);
            var opening=game.CaptureCheckpoint();
            int fitted=0,concealed=0,measured=0;
            Console.WriteLine($"Distant setup: occupied {chart.Code}, short haul {reach} mm, crew {hands.Length}");
            foreach(int node in Enumerable.Range(0,chart.DrySites).Where(id=>id!=home && id!=enemyHome &&
                chart.Active(game.Config,id) && !IsRare(chart.DepositClass(id).Type) && !baseline.KnownSeam(id))
                .OrderBy(id=>ServiceDistance(hq.X,hq.Y,chart.Site(id).X,chart.Site(id).Y)))
            {
                var ore=chart.Site(node);
                var face=chart.PickupAt(node,SlotCount/2);
                if(chart.InHomeland(baseline.HomePad,ore.X,ore.Y) ||
                    chart.InHomeland(baseline.HomePad,face.X,face.Y)) continue;
                int relabel=chart.Homelands.ToArray().FirstOrDefault(pad=>pad!=baseline.HomePad &&
                    chart.InHomeland(pad,ore.X,ore.Y) && chart.InHomeland(pad,face.X,face.Y),-1);
                if(relabel<0) continue;
                if(!game.OpenForStage(observer,face.X,face.Y)) continue;
                foreach(int distance in new[]{5*reach/4,3*reach/2})
                foreach(var (dx,dy) in new[]{(0,1),(0,-1),(1,0),(-1,0),(1,1),(-1,1),(1,-1),(-1,-1)})
                {
                    int extent=dx!=0 && dy!=0 ? 7*distance/10 : distance;
                    int x=ore.X+dx*extent,y=ore.Y+dy*extent;
                    var stands=new List<(int X,int Y)>();
                    for(int forward=0;forward<2 && stands.Count<hands.Length;forward++)
                    for(int row=-hands.Length;row<=hands.Length && stands.Count<hands.Length;row++)
                    {
                        int px=x+(forward*dx+row*dy)*gap,py=y+(forward*dy-row*dx)*gap;
                        if(ServiceDistance(px,py,ore.X,ore.Y)<=reach2 ||
                            !stands.All(p=>ServiceDistance(p.X,p.Y,px,py)>=(long)gap*gap) ||
                            !game.OpenForStage(hands[stands.Count].Id,px,py) ||
                            !RidgeConvoy.Clear(chart,Hull.Worker,px,py,face.X,face.Y)) continue;
                        stands.Add((px,py));
                    }
                    if(stands.Count!=hands.Length) continue;
                    fitted++;
                    var staged=opening.Restore();
                    bool complete=true;
                    for(int i=0;i<hands.Length;i++)
                    {
                        if(!staged.OpenForStage(hands[i].Id,stands[i].X,stands[i].Y)) { complete=false; break; }
                        staged.StageReach(hands[i].Id,stands[i]);
                    }
                    if(!complete) continue;
                    var hidden=staged.HeldResourceCut(seat);
                    if(hidden.KnownSeam(node) || hidden.Remaining[home]<=0) continue;
                    concealed++;
                    if(!staged.OpenForStage(observer,face.X,face.Y)) continue;
                    var checkpoint=staged.CaptureCheckpoint();
                    var knowledge=staged.CaptureKnowledge();
                    staged.SetObserverFixture(observer,face);
                    var sight=staged.HeldResourceCut(seat);
                    if(!DistantDisclosure(staged,node,hidden,sight)) continue;
                    measured++;
                    var first=sight.ReportedContact(hands[0].Id)!;
                    Console.WriteLine($"Distant workfront {chart.Code}/{node}, hand {first.Id}, {(first.X,first.Y)} -> {face}");
                    var cut=checkpoint.Restore();
                    cut.RestoreKnowledge(knowledge);
                    return (cut,new HarvestDistantSupplyInputs(map.SourceSeed!.Value,map.SurveyStamp,node,hidden.HomePad,
                        relabel,observer,face.X,face.Y));
                }
            }
            Console.WriteLine($"No distant workfront on {chart.Code}: {fitted} fitted, {concealed} hidden, {measured} measured");
            return null;
        }

        private static bool DistantDisclosure(Duel game,int node,DuelView hidden,DuelView sight)
        {
            var map=game.ResourceFixtureMap;
            return sight.Observed(node) && sight.Remaining[node]>0 &&
                !Enumerable.Range(0,map.DrySites).Any(id=>id!=node && !hidden.KnownSeam(id) &&
                    sight.KnownSeam(id) && map.Active(game.Config,id));
        }

        private static byte[] DistantService(Duel game,int node,DuelView hidden,DuelView sight,
            (int X,int Y) face,int relabel)
        {
            const int seat=0;
            var ore=sight.Layout.Site(node);
            Require(sight.Observed(node) && sight.Remaining[node]>0 &&
                !sight.Layout.InHomeland(sight.HomePad,ore.X,ore.Y) &&
                !sight.Layout.InHomeland(sight.HomePad,face.X,face.Y) &&
                sight.Layout.InHomeland(relabel,ore.X,ore.Y) &&
                sight.Layout.InHomeland(relabel,face.X,face.Y),
                "Expected a surveyed workfront outside the occupied homeland and inside the alternate label.");
            game.DistantBid(hidden,node,hidden:true);
            var bid=game.DistantBid(sight,node);
            var detached=game.View(seat);
            var labels=detached.HomePads.ToArray();
            labels[seat]=relabel;
            detached.HomePad=labels[seat];
            detached.HomePads=labels;
            var second=game.DistantBid(detached,node);
            Require(bid.Worker==second.Worker && bid.Build.Equals(second.Build),"District alone changed the paid proposal.");
            var chart=detached.Layout;
            int width=Math.Abs(chart.PickupAt(node,0).X-face.X);
            var wall=new RidgeSite(-1,seat,Hull.Tower,face.X,face.Y,width,chart.Scale.Wall(Hull.Worker),scale:chart.Scale);
            detached.Layout=chart.WithSites(chart.Structures.Append(wall).ToArray(),chart.Supports);
            var row=Enumerable.Range(0,SlotCount).Select(i=>chart.PickupAt(node,i)).ToArray();
            Require(row.Any(p=>RidgeConvoy.Fits(chart,Hull.Worker,p.X,p.Y)) &&
                row.All(p=>detached.Layout.Blocked(p.X,p.Y)),
                "Expected the adverse report to seal an otherwise usable pickup row.");
            game.DistantBid(detached,node,blocked:true);
            var gather=new Directive(Maneuver.Gather,bid.Worker,node);
            var branch=game.CaptureCheckpoint();
            var mine=branch.Restore();
            var depot=branch.Restore();
            Require(mine.Apply(seat,gather) && Actor(mine,seat,bid.Worker).NodeId==node &&
                depot.Apply(seat,bid.Build) && Actor(depot,seat,bid.Build.Unit).PaidAlloy==sight.Config.Price(Hull.Depot),
                "Authority refused a distant pickup or paid receiver.");
            Console.WriteLine($"PASS distant {node} at {face} outside home {sight.HomePad}, depot {bid.Build.X},{bid.Build.Y}, "+
                $"same bid inside label {relabel}, hidden and blocked refused");
            using var evidence=new MemoryStream();
            using var writer=new BinaryWriter(evidence);
            DirectiveCodec.Write(writer,gather);
            DirectiveCodec.Write(writer,bid.Build);
            foreach(var applied in new[]{mine,depot})
            {
                var state=applied.SaveState();
                writer.Write(state.Length);
                writer.Write(state);
            }
            return evidence.ToArray();
        }

        private static RidgeConfig RareCrewRules() =>
            // Keep working crews on their assignments before the measured
            // decision. The occupied HQ and depot exhaust the two site slots.
            CapacityRules(("sightPercent",50),("startingGuards",0),("worksEnabled",0),
                ("progression",0),("depotLimit",1),("siteLimit",2),
                ("thinkTicks",RidgeConfig.Setting(GridField("thinkTicks")).Min));

        internal sealed record RareAlloyReading(int Node,int Partner,int X,int Y,int ReturnX,int ReturnY);
        internal sealed record HarvestRareCrewInputs(int Home,int Rare,int Observer,int Service,int Receiver,
            int Candidate,RareAlloyReading? Alloy);

        internal static (Duel Game,HarvestRareCrewInputs Inputs) AuthorHarvestRareCrew(bool concentrated)
        {
            Require(RidgeMap.TryRollBoard(615,false,RidgeConfig.Standard.CoverCount,null,out var survey),
                "Rare crew regression needs the admitted wide 615 survey");
            var map=FreezeSupplyGeometry(survey);
            var cut=concentrated ? PrepareConcentratedRareCrew(map) : PrepareSplitRareCrew(map) ??
                throw new InvalidOperationException("The verified inland alloy and rare pair could not be prepared.");
            Scenario.Record(cut.Game,Duel.Rate,1,seed:615,openingTerrain:map);
            return cut;
        }

        internal static bool AtHarvestRareCrewCut(Duel game,HarvestRareCrewInputs inputs,bool concentrated)
        {
            const int seat=1;
            if((inputs.Alloy==null)!=concentrated || inputs.Rare!=43 ||
                (inputs.Alloy!=null && inputs.Alloy.Node!=24) || game.Tick!=1 || !game.StagedSource || game.SourceSeed!=615 ||
                !game.AllActiveSeatsReady || !game.Config.Equals(RareCrewRules()) ||
                !game.CheckpointSurvey.MatchesDraw(615,false,game.Config.CoverCount)) return false;
            var view=game.HeldResourceCut(seat);
            var map=game.ResourceFixtureMap;
            return inputs.Home==HomeNode(view.HomePad) && (uint)inputs.Rare<(uint)map.DrySites &&
                IsRare(map.DepositClass(inputs.Rare).Type) && !view.KnownSeam(inputs.Rare) &&
                (inputs.Alloy==null || ((uint)inputs.Alloy.Node<(uint)map.DrySites && inputs.Alloy.Node!=inputs.Home &&
                    !IsRare(map.DepositClass(inputs.Alloy.Node).Type) && !view.KnownSeam(inputs.Alloy.Node))) &&
                view.ReportedContact(inputs.Observer) is {Seat:seat,Kind:Hull.Worker,State:Work.Idle} &&
                view.ReportedContact(inputs.Service) is {Seat:seat,Kind:Hull.Worker,State:Work.Idle} &&
                view.ReportedContact(inputs.Receiver) is {Seat:seat,Kind:Hull.Depot,BuildTicks:0} &&
                view.Units.Count(u=>u.Seat==seat && u.Kind==Hull.Worker && u.State==Work.Idle && u.Cargo==0)==5;
        }

        // Keep the witnessed 615W receiver and its near delivery face. On
        // this survey the default opening's starter ore is 1.28 km away.
        // Pick an admitted homeland with actual access to this workfront;
        // the distant crew's founding claims must come from normal orders.
        private static (Duel Game,HarvestRareCrewInputs Inputs) PrepareConcentratedRareCrew(RidgeMap draw)
        {
            const int seat=1,rare=43;
            var config=RareCrewRules();
            Require(rare<draw.DrySites && IsRare(draw.DepositClass(rare).Type) && draw.Active(config,rare),
                "Missing the supported 615W rare site for the four-carrier control.");
            var ore=draw.Site(rare);
            const int receiverOffset=17000; // matched m656 completed rare haul
            int x=ore.X,y=ore.Y+receiverOffset;
            var lot=new RidgeSite(0,seat,Hull.Depot,x,y,scale:draw.Scale);
            var stand=lot.Delivery(1,true);
            var rivals=draw.Homelands.ToArray();
            var origin=rivals.Where(p=>draw.MainlandAccess(p,stand.X,stand.Y))
                .Select(p=>(Pad:p,Ore:draw.Site(HomeNode(p))))
                .OrderBy(p=>ServiceDistance(stand.X,stand.Y,p.Ore.X,p.Ore.Y)).ToArray();
            var attempts=new List<string>();
            foreach(var p in origin.Take(4))
            {
                int far=rivals.Where(other=>other!=p.Pad).OrderByDescending(other=>
                {
                    var h=draw.Pad(other);
                    return ServiceDistance(x,y,h.X,h.Y);
                }).First();
                int index=Enumerable.Range(0,draw.PairedDrawCount)
                    .First(i=>draw.PairedHomes(i)==(far,p.Pad));
                Duel game;
                try { game=new Duel(Arena.Ridge,Side.Custodians,Side.FarShore,config,false,draw,index); }
                catch(ArgumentException e) when(RidgeMap.IsUnavailable(e))
                {
                    attempts.Add($"home {p.Pad}: deployment unavailable");
                    continue;
                }
                CommitRoster(game);
                var map=game.ResourceFixtureMap;
                var view=game.HeldResourceCut(seat);
                if(view.HomePad!=p.Pad || !map.Fits(lot))
                {
                    attempts.Add($"home {p.Pad}: assigned {view.HomePad}, receiver fit {map.Fits(lot)}");
                    continue;
                }
                var crew=view.Units.Where(w=>w.Seat==seat && w.Kind==Hull.Worker).OrderBy(w=>w.Id).ToArray();
                Require(crew.Length==5,"Rare crew control needs four carriers and one observer.");
                int observer=crew[2].Id,stationary=crew[0].Id,candidate=crew[4].Id;
                int receiver=game.StageLandmarkActor(seat,Hull.Depot,x,y);
                if(!game.OpenForStage(candidate,stand.X,stand.Y))
                {
                    attempts.Add($"home {p.Pad}: blocked near stance");
                    continue;
                }
                game.StageReach(candidate,stand);
                int home=HomeNode(view.HomePad);
                var inputs=new HarvestRareCrewInputs(home,rare,observer,stationary,receiver,candidate,null);
                var trial=game.CaptureCheckpoint().Restore();
                trial.RestoreKnowledge(game.CaptureKnowledge());
                if(!PrepareRareAssignments(trial,inputs,out _))
                {
                    attempts.Add($"home {p.Pad}: founding assignment or rare survey refused");
                    continue;
                }
                Console.WriteLine($"Concentrated rare witness {map.Code}, home {p.Pad}/{home}, rare {rare}, "+
                    $"worker {candidate} from {stand}, receiver {receiver}");
                return (game,inputs);
            }
            throw new InvalidOperationException($"No occupied four-carrier founding seam for rare {rare} on {draw.Code}: "+
                $"{origin.Length} physically connected homelands, {string.Join("; ",attempts)}.");
        }

        // A rare seam is not part of the founding supply guarantee. Stage
        // an independently fitted depot and crew on actual generated ground.
        // The blind and sighted branches differ only in observer and duty.
        private static (Duel Game,HarvestRareCrewInputs Inputs)? PrepareSplitRareCrew(RidgeMap draw)
        {
            const int seat=1;
            var config=RareCrewRules();
            var start=new Duel(Arena.Ridge,Side.Custodians,Side.FarShore,config,false,draw);
            CommitRoster(start);
            var map=start.ResourceFixtureMap;
            var view=start.HeldResourceCut(seat);
            int home=HomeNode(view.HomePad);
            Contact[] Crew(Duel game)=>game.View(seat).Units.Where(w=>w.Seat==seat && w.Kind==Hull.Worker)
                .OrderBy(w=>w.Id).ToArray();
            var crew=Crew(start);
            Require(crew.Length==5,"Rare crew control needs four potential carriers and one observer");
            int observer=crew[2].Id,spare=crew[4].Id,partner=crew[3].Id;
            var observerHome=(X:crew[2].X,Y:crew[2].Y);
            long reach=Duel.SupplyTestReach(view),reach2=reach*reach;
            var initial=start.CaptureCheckpoint();
            int shortHauls=0,alloyPairs=0;
            // The 615 wide diagnostic measured this specific inland
            // pair. Unlike its neighbouring coastal example, the dated
            // alloy survey remains usable once the observer withdraws.
            const int rare=43,alloy=24;
            Require(rare<map.DrySites && alloy<map.DrySites && alloy!=home &&
                IsRare(map.DepositClass(rare).Type) && !IsRare(map.DepositClass(alloy).Type) &&
                !map.CoastNode(alloy) && map.Active(config,rare) && map.Active(config,alloy) &&
                !view.KnownSeam(rare),"Missing the previously measured inland alloy and rare pair");
            var ore=map.Site(rare);
            var pickup=map.PickupAt(rare,0);
            var row=Enumerable.Range(1,SlotCount-1).Select(i=>map.PickupAt(rare,i)).ToArray();
            Require(start.OpenForStage(observer,pickup.X,pickup.Y),"Rare observer has no supported stand");
            foreach(int distance in new[]{2*(int)reach/3,(int)reach/2,5*(int)reach/6})
            foreach(var (dx,dy) in new[]{(1,0),(-1,0),(0,1),(0,-1),(1,1),(-1,1),(1,-1),(-1,-1)})
            {
                int length=dx!=0 && dy!=0 ? 7*distance/10 : distance;
                int x=ore.X+dx*length,y=ore.Y+dy*length;
                var lot=new RidgeSite(0,seat,Hull.Depot,x,y,scale:map.Scale);
                if(!map.Fits(lot) || view.Units.Any(u=>Duel.BlocksFoundation(lot,view.Own,u.Kind,u.X,u.Y,u.Heading)))
                    continue;
                var ground=map.WithSites(map.Structures.Append(lot).ToArray(),map.Supports);
                bool north=lot.ToLocal(ore.X,ore.Y).Y<0;
                var doors=Enumerable.Range(0,SlotCount).Select(i=>lot.Delivery(i,north)).ToArray();
                var open=row.Where(p=>doors.Any(door=>ServiceDistance(p.X,p.Y,door.X,door.Y)<=reach2 &&
                    RidgeConvoy.Clear(ground,Hull.Worker,p.X,p.Y,door.X,door.Y) &&
                    RidgeConvoy.Clear(ground,Hull.Worker,door.X,door.Y,p.X,p.Y))).ToArray();
                if(open.Length==0) continue;
                shortHauls++;
                var shoulders=doors.Where(p=>ServiceDistance(p.X,p.Y,ore.X,ore.Y)<=reach2 &&
                    open.Any(q=>RidgeConvoy.Clear(ground,Hull.Worker,p.X,p.Y,q.X,q.Y)) &&
                    RidgeConvoy.Fits(ground,Hull.Worker,p.X,p.Y)).ToArray();
                if(shoulders.Length<2) continue;
                var allotment=Enumerable.Range(0,SlotCount).Select(i=>map.PickupAt(alloy,i)).ToArray();
                var near=shoulders.Where(p=>allotment.Any(q=>
                    RidgeConvoy.Clear(ground,Hull.Worker,p.X,p.Y,q.X,q.Y))).Take(2).ToArray();
                if(near.Length!=2) continue;
                alloyPairs++;
                var game=initial.Restore();
                int receiver=game.StageLandmarkActor(seat,Hull.Depot,x,y);
                if(!game.OpenForStage(spare,near[0].X,near[0].Y)) continue;
                game.StageReach(spare,near[0]);
                if(!game.OpenForStage(partner,near[1].X,near[1].Y)) continue;
                game.StageReach(partner,near[1]);
                var surveyPoint=allotment[SlotCount/2];
                if(!game.OpenForStage(observer,surveyPoint.X,surveyPoint.Y)) continue;
                var prior=game.HeldResourceCut(seat);
                if(prior.KnownSeam(alloy) || prior.KnownSeam(rare)) continue;
                var inputs=new HarvestRareCrewInputs(home,rare,observer,spare,receiver,-1,
                    new RareAlloyReading(alloy,partner,surveyPoint.X,surveyPoint.Y,observerHome.X,observerHome.Y));
                var trial=game.CaptureCheckpoint().Restore();
                trial.RestoreKnowledge(game.CaptureKnowledge());
                if(!PrepareRareAssignments(trial,inputs,out _)) continue;
                Console.WriteLine($"Rare witness {map.Code}, rare {rare}, alloy {alloy} and {home}, receiver {receiver}");
                return (game,inputs);
            }
            Console.WriteLine($"No occupied rare witness on {map.Code}: {shortHauls} local round trips, "+
                $"{alloyPairs} fitted alternate alloy approaches.");
            return null;
        }

        private static bool PrepareRareAssignments(Duel game,HarvestRareCrewInputs inputs,out Duel sighted)
        {
            const int seat=1;
            var (home,rare,observer,spare,_,candidate,alloy)=inputs;
            var map=game.ResourceFixtureMap;
            var crew=game.View(seat).Units.Where(w=>w.Seat==seat && w.Kind==Hull.Worker).OrderBy(w=>w.Id).ToArray();
            var cfg=game.Config;
            sighted=game;
            if(alloy!=null)
            {
                game.SetObserverFixture(observer,(alloy.X,alloy.Y));
                var survey=game.HeldResourceCut(seat);
                if(!survey.Observed(alloy.Node) || survey.Remaining[alloy.Node]<=0 || survey.KnownSeam(rare)) return false;
                var immediate=game.CaptureCheckpoint().Restore();
                immediate.SetObserverFixture(observer,(alloy.ReturnX,alloy.ReturnY));
                var noTick=immediate.HeldResourceCut(seat);
                Require(!noTick.KnownSeam(alloy.Node) && noTick.SurveyTick(alloy.Node)<0 && !noTick.KnownSeam(rare),
                    "Same-tick withdrawal committed an unrecorded resource reading");
                int measuredAt=game.Tick+1;
                game.Step();
                var measured=game.HeldResourceCut(seat);
                Require(measured.Observed(alloy.Node) && measured.SurveyTick(alloy.Node)==measuredAt &&
                    measured.Remaining[alloy.Node]==survey.Remaining[alloy.Node],"Real observation tick missed the alloy reading");
                game.SetObserverFixture(observer,(alloy.ReturnX,alloy.ReturnY));
                Until(game,cfg.ThinkTicks,()=>cfg.PlanDue(game.Tick),"No legal rare-crew decision tick");
                var hidden=game.HeldResourceCut(seat);
                Require(!hidden.KnownSeam(rare) && !hidden.Observed(alloy.Node) &&
                    hidden.SurveyTick(alloy.Node)==measuredAt && hidden.Remaining[alloy.Node]==survey.Remaining[alloy.Node] &&
                    RidgeStanding.WorkerGatherEligibility(hidden,hidden.ReportedContact(spare)!,alloy.Node).Length==0 &&
                    RidgeStanding.WorkerGatherEligibility(hidden,hidden.ReportedContact(alloy.Partner)!,alloy.Node).Length==0,
                    "Committed inland alloy should stay actionable without revealing rare");
                Console.WriteLine($"Rare inland reading {map.Code}/{alloy.Node} at tick {measuredAt}, currently hidden and actionable at {game.Tick}");
                foreach(var hand in crew.Take(2)) Order(game,seat,Maneuver.Gather,hand.Id,home);
                Order(game,seat,Maneuver.Duty,observer,(int)Duty.Service);
                if(!game.Apply(seat,new Directive(Maneuver.Gather,spare,alloy.Node,flags:OrderFlags.Direct)) ||
                    !game.Apply(seat,new Directive(Maneuver.Gather,alloy.Partner,alloy.Node,flags:OrderFlags.Direct))) return false;
            }
            else
            {
                Until(game,cfg.ThinkTicks,()=>cfg.PlanDue(game.Tick),"No legal rare-crew decision tick");
                if(game.HeldResourceCut(seat).KnownSeam(rare)) return false;
                Order(game,seat,Maneuver.Duty,observer,(int)Duty.Service);
                if(crew.Where(w=>w.Id!=observer).Select(w=>game.Apply(seat,new Directive(Maneuver.Gather,w.Id,home)))
                    .ToArray().Any(accepted=>!accepted)) return false;
            }
            if(!RevealRareCrew(game,seat,rare,observer,map.PickupAt(rare,0),out sighted)) return false;
            if(alloy==null)
            {
                var ore=map.Site(rare);
                var hand=Actor(sighted,seat,candidate);
                var fixtureMap=sighted.ResourceFixtureMap;
                int reach=Duel.SupplyTestReach(game.HeldResourceCut(seat));
                Require(ServiceDistance(hand.X,hand.Y,ore.X,ore.Y)<=(long)reach*reach &&
                    Enumerable.Range(1,SlotCount-1).Select(i=>map.PickupAt(rare,i)).Any(q=>
                        RidgeConvoy.Clear(fixtureMap,Hull.Worker,hand.X,hand.Y,q.X,q.Y)),
                    "The same empty carrier must have a genuine rare approach in both surveyed branches.");
            }
            return true;
        }

        internal static void RunHarvestRareCrew(bool concentrated)
        {
            const int seat=1;
            string id=concentrated ? "harvest-rare-single" : "harvest-rare-split";
            var (opening,inputs)=Scenario.Situation.Load<HarvestRareCrewInputs>(id,startGameplay:false,compareRecording:false);
            using var setup=opening.Recording!;
            var game=opening.CaptureCheckpoint().Restore();
            game.RestoreKnowledge(opening.CaptureKnowledge());
            Scenario.Situation.CompareDirect(id,inputs,game,"rare-crew",()=>
            {
                Require(PrepareRareAssignments(game,inputs,out var sighted),"The fitted known and hidden rare crew could not be reproduced.");
                var outcome=CheckRareCrew(game,sighted,seat,inputs.Home,inputs.Alloy?.Node,inputs.Rare,
                    inputs.Observer,inputs.Service,inputs.Receiver,inputs.Candidate);
                return (outcome,0);
            },validEndReport:true);
        }

        private static bool RevealRareCrew(Duel game,int seat,int rare,int observer,(int X,int Y) pickup,out Duel sighted)
        {
            sighted=game.CaptureCheckpoint().Restore();
            if(!sighted.OpenForStage(observer,pickup.X,pickup.Y)) return false;
            sighted.SetObserverFixture(observer,pickup);
            var report=sighted.HeldResourceCut(seat);
            return report.Observed(rare) && report.Remaining[rare]>0;
        }

        private static byte[] CheckRareCrew(Duel blind,Duel revealed,int seat,int home,int? alternate,int rare,
            int observer,int service,int receiver,int candidate=-1)
        {
            Contact[] Crew(Duel game)=>game.View(seat).Units.Where(w=>w.Seat==seat && w.Kind==Hull.Worker).ToArray();
            bool Alloy(Contact w)=>w.NodeId==home || w.NodeId==alternate;
            Require(Actor(blind,seat,receiver).BuildTicks==0,"Rare short haul has no finished receiver");
            var hidden=blind.HeldResourceCut(seat);
            Require(!hidden.KnownSeam(rare) && !hidden.Layout.TrySite(rare,out _) && hidden.Remaining[rare]<0 &&
                Crew(blind).Count(Alloy)==4 && Crew(blind).Count(w=>w.NodeId==home)==(alternate.HasValue ? 2 : 4),
                "Expected four assigned alloy carriers with the rare seam undisclosed.");
            if(!alternate.HasValue)
            {
                var claims=Crew(blind).Where(Alloy).Select(w=>blind.HarvestSample(w.Id).Face).ToArray();
                Require(claims.Distinct().Count()==4 && claims.All(i=>i>=0 && i<SlotCount),
                    "All four carriers must reserve different physical slots on the founding seam.");
            }
            blind.ThinkSelectedControllers(new[]{seat});
            Require(!Crew(blind).Any(w=>w.NodeId==rare),"A prospect alone diverted an alloy worker.");
            var observed=revealed.CaptureCheckpoint();
            using var outcomes=new MemoryStream();
            using var writer=new BinaryWriter(outcomes);
            foreach(bool spare in new[]{false,true})
            {
                var next=observed.Restore();
                Order(next,seat,Maneuver.Duty,observer,(int)Duty.Service);
                if(!spare) Order(next,seat,Maneuver.Duty,service,(int)Duty.Service);
                var report=next.HeldResourceCut(seat);
                int alloy=spare ? 4 : 3;
                Require(report.Observed(rare) && report.Remaining[rare]>0 &&
                    Crew(next).Count(Alloy)==alloy &&
                    Crew(next).Where(Alloy).All(w=>w.Cargo==0 && w.WorkTicks==0 && w.State==Work.Gather) &&
                    (candidate<0 || Crew(next).Single(w=>w.Id==candidate).NodeId==home),
                    "No real rare survey or mismatched empty alloy shift.");
                int bidder=Crew(next).First(w=>w.NodeId==(alternate ?? home)).Id;
                var port=new RuleQuery(report);
                string radiator=RidgeSiting.Ready(port,bidder,Hull.Radiator,out var refused);
                Require(port.Recruitment.SiteClaims==2 && refused==RidgeReason.Capacity,
                    $"The occupied HQ and Depot must bar the unrelated Radiator: {radiator}");
                using var journal=Scenario.Record(next,Duel.Rate,1);
                next.ThinkSelectedControllers(new[]{seat});
                var revised=Crew(next);
                int moved=spare ? 1 : 0;
                string Accepted() => string.Join(",",journal.Capture().Inputs
                    .Where(i=>i.Seat==seat && i.Origin==InputOrigin.Controller && i.Accepted)
                    .Select(i=>$"{i.Order.Action}/{i.Order.Unit}/{i.Order.X}"));
                Require(revised.Count(w=>w.NodeId==rare)==moved && revised.Count(Alloy)==alloy-moved &&
                    revised.Count(w=>w.NodeId==home)==(alternate.HasValue ? 2 : alloy-moved) &&
                    (candidate<0 || revised.Single(w=>w.Id==candidate).NodeId==(spare ? rare : home)) &&
                    revised.Single(w=>w.Id==observer).Duty==Duty.Service,
                    $"Rare dispatch {rare}, spare {spare}, assigned {revised.Count(w=>w.NodeId==rare)}, "+
                    $"alloy {revised.Count(Alloy)}, expected rare {moved} and alloy {alloy-moved}; accepted [{Accepted()}]");
                if(spare)
                {
                    int carrier=revised.Single(w=>w.NodeId==rare).Id,stock=report.Rare;
                    using var timing=Scenario.TimedGameplay(next,"rare-paid-haul");
                    Until(next,90*Duel.Rate,()=>next.HarvestSample(carrier).Cargo>0,"Rare crew never loaded");
                    Require(next.HarvestSample(carrier).Receiver==receiver,"Rare crew did not select the local receiver");
                    Until(next,90*Duel.Rate,()=>next.View(seat).Rare>stock,"Rare crew never delivered to spendable stock");
                }
                var commands=journal.Capture().Encode();
                writer.Write(commands.Length);
                writer.Write(commands);
                var state=next.SaveState();
                writer.Write(state.Length);
                writer.Write(state);
            }
            Console.WriteLine($"PASS hidden rare {rare}, three essential alloy hands, one spare dispatch and paid stock at receiver {receiver} "+
                $"with four carriers initially on {(alternate.HasValue ? $"seams {home}/{alternate}" : $"the founding seam {home}")}");
            return outcomes.ToArray();
        }

        private static void PaidBidCheck(Duel game)
        {
            using var journal=Scenario.Record(game,Duel.Rate,1);
            int worker=Own(game,0,Hull.Worker).Id;
            var lot=LotPoint(game,0,worker,Hull.Tower,0);
            Scenario.Order(game,0,new Directive(Maneuver.PlaceTower,worker,lot.X,lot.Y));
            var paid=Actor(game,0,worker);
            Require(paid.Placement && paid.PaidAlloy==game.Config.Price(Hull.Tower),"Missing first paid approach");
            game.Think(0);
            var next=game.View(0);
            var prior=Actor(game,0,worker);
            Require(prior.Placement && prior.PaidAlloy==paid.PaidAlloy && prior.PlannedKind==Hull.Tower &&
                (prior.PlannedX,prior.PlannedY)==lot,"A second order displaced the paid worker.");
            Require(next.Units.Any(c=>c.Seat==0 && c.Id!=worker && c.Placement && c.PlannedKind==Hull.Depot &&
                c.PaidAlloy==game.Config.Price(Hull.Depot)),"A pending tower prevented an independent depot.");
            game.Step();
            var commands=journal.Capture().Inputs.Where(i=>i.Accepted && i.Origin==InputOrigin.Controller && i.Seat==0).ToArray();
            Require(commands.Count(i=>i.Order.Action==Maneuver.PlaceDepot)==1 && !commands.Any(i=>i.Order.Unit==worker),
                "The controller replaced a paid claim or issued the depot twice.");
            CapacityReplay(journal,game);
            Console.WriteLine("PASS occupied paid tower preserved beside a fresh independent depot and matching replay");
        }
    }
}
