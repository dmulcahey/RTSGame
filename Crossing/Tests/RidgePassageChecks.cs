#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using static Crossing.RidgeLayout;

namespace Crossing
{
    public sealed partial class Duel
    {
        // Only reachable, known alloy can supply this load. The home seam
        // may belong to a completely different catchment. A continuing
        // gather duty must still have its ingress after the bridge loss.
        internal int PassageSupply(int seat,RidgeMap cut,(int X,int Y) start)
        {
            long Distance((int X,int Y) p)
            {
                long dx=(long)p.X-start.X,dy=(long)p.Y-start.Y;
                return dx*dx+dy*dy;
            }
            var sources=Enumerable.Range(0,cut.DrySites)
                .Where(id=>SupplyKnown(seat,id) && !RidgeLayout.IsRare(cut.Site(id).Type))
                .Select(id=>(id,stand:cut.PickupAt(id,SlotCount/2)))
                .OrderBy(row=>Distance(row.stand));
            foreach(var (id,p) in sources)
            {
                if(!OpenProjectStand(Hull.Worker,p.X,p.Y)) continue;
                if(FieldRoute(p.X,p.Y,start.X,start.Y,cut)!=null &&
                    FieldRoute(start.X,start.Y,p.X,p.Y,cut)!=null) return id;
            }
            return -1;
        }

        // Deliberately stage one inbound load after both real deployments
        // and payment for the receiving depot. Preserve its slot and load.
        internal void PassageHaul(int seat,bool bypass,int receiver,int slotId,(int X,int Y) start,int node)
        {
            const int slot=SlotCount/2;
            var depot=SiteOf(Find(receiver)!);
            Unit w;
            const int load=7;
            int before=stock[seat],delivered=study[seat].Delivered,rack=works[seat].Rack;
            int draw=sides[seat]==Side.Custodians ? Math.Min(rack,Config.WorksRelease) : 0;
            string predicate=$"PassageChecks/paid-return-{(bypass?"true":"false")}/seat-{seat}";
            bool Unpaid()=>stock[seat]==before && study[seat].Delivered==delivered && works[seat].Rack==rack;
            using (new Scenario.Edit(this))
            {
                if(!RidgeConvoy.Fits(CurrentPassages,Hull.Worker,start.X,start.Y))
                    throw new Exception($"No dry loaded approach on {layout.Code}");
                w=RidgeAdd(seat,Hull.Worker,start);
                w.Cargo=load;
                w.LoadNode=w.NodeId=node;
                w.Slot=slot;
                w.Duty=Duty.Alloy;
                RidgeReturn(w);
                if (w.Receiver!=receiver || !(w.Path?.Count>0))
                    throw new Exception($"No initial ore return to depot {receiver} on {layout.Code}, " +
                        $"expected {receiver}, got {w.Receiver} at slot {w.Slot}");
                if (bypass) ChangeSpan(slotId,true);
                for(int i=0;i<layout.PublicCount;i++) ChangeSpan(i,false);
                ObservePassages();
                if (w.Cargo!=load || !Unpaid())
                    throw new Exception("Learned closure consumed or paid a load remotely");
                if (!bypass)
                {
                    if (w.Path?.Count>0 || w.X!=start.X || w.Y!=start.Y ||
                        !w.RouteHeld || w.Standby!=Standby.Unsafe)
                        throw new Exception("Isolated crew kept an impossible path");
                    Scenario.ObserveOutcome(predicate,new { Seat=seat,Span=slotId,w.Cargo,
                        Held=w.RouteHeld,Reason=w.Standby.ToString(),Unpaid=Unpaid() },
                        "RIDGE_SCENARIOS.DuelChecks.PassageChecks");
                    return;
                }
                if (w.Receiver!=receiver || w.Path==null ||
                    !CrossesDeck(CurrentPassages,slotId,w.X,w.Y,w.Path))
                    throw new Exception($"Unserved loaded trip on {layout.Code} deck={slotId} receiver={w.Receiver}/{receiver} " +
                        $"start={start} drop=({w.DeliveryX},{w.DeliveryY}) slot={w.Slot} " +
                        $"path={string.Join("/",w.Path?.ToArray()??Array.Empty<(int,int)>())}");
            }
            var drop=(X:w.DeliveryX,Y:w.DeliveryY);
            if((drop!=depot.Delivery(slot,true) && drop!=depot.Delivery(slot,false)) ||
                !RidgeConvoy.Fits(CurrentPassages,Hull.Worker,drop.X,drop.Y))
                throw new Exception($"Unassigned receiving face {drop} on {layout.Code}, expected {depot.Delivery(slot,true)} or {depot.Delivery(slot,false)}");
            int budget=(int)Math.Ceiling(Rate*RidgeStanding.RouteLength(w.MapX,w.MapY,new(w.Path!.Reverse()))/w.Speed)+Rate;
            bool crossed=false;
            int began=Tick;
            using var gameplay=Scenario.TimedGameplay(this,predicate);
            while (w.Cargo>0 && budget-->0)
            {
                Step();
                if (CurrentPassages.Blocked(Round(w.X),Round(w.Y)))
                    throw new Exception("Worker entered a missing deck");
                if (Math.Abs(w.X-layout.SpanX(slotId))<RidgeMap.BreakHalf/2)
                {
                    if (Math.Abs(w.Y-layout.SpanYAt(slotId,w.X))>layout.LaneClearance(slotId) ||
                        !RidgeConvoy.Fits(CurrentPassages,Hull.Worker,w.MapX,w.MapY))
                        throw new Exception($"Wrong lane on the new span bank={seat}, {(w.X,w.Y)} expected lane at {layout.SpanYAt(slotId,w.X)}");
                    crossed=true;
                }
                if (w.Cargo>0 && (w.Cargo!=load || !Unpaid()))
                    throw new Exception("Remote ore credit or partial load");
            }
            // The commissioned Custodian rack releases its own inventory once,
            // at receipt. Distinguish that stock from the physical payload.
            if (!crossed || w.Cargo!=0 || stock[seat]!=before+load+draw ||
                study[seat].Delivered!=delivered+load+draw || works[seat].Rack!=rack-draw ||
                Distance2(w,drop.X,drop.Y)>1)
                throw new Exception($"Physical detour failed for seat {seat} at {w.X},{w.Y}, expected {drop}, " +
                    $"crossed {crossed}, cargo {w.Cargo}, credited {stock[seat]-before}, works {works[seat].Phase}");
            Scenario.ObserveOutcome(predicate,new { Seat=seat,Span=slotId,Receiver=depot.Id,w.Cargo,Load=load,Draw=draw,
                Credited=stock[seat]-before,Delivered=study[seat].Delivered-delivered,
                Released=rack-works[seat].Rack,Crossed=crossed,Started=began,Ended=Tick },
                "RIDGE_SCENARIOS.DuelChecks.PassageChecks");
        }

        // A path need not have an explicit turn on the steel. Require
        // consecutive passage through both sides of the vulnerable part.
        // Touching its centre and turning back does not count.
        internal static bool CrossesDeck(RidgeMap map,int id,double x,double y,
            System.Collections.Generic.IEnumerable<(int X,int Y)> path)
        {
            int cx=map.SpanX(id),half=map.GapHalf(id),side=0;
            var a=map.BridgeAnchor(id,0);
            var b=map.BridgeAnchor(id,1);
            double slope=(double)(a.Y-b.Y)/(a.X-b.X);
            double crossWidth=map.LaneClearance(id)*Math.Sqrt(1+slope*slope);
            foreach(var p in path)
            {
                bool Intersects(int edge)=>x!=p.X && Math.Min(x,p.X)<=edge && Math.Max(x,p.X)>=edge &&
                    Math.Abs(y+(p.Y-y)*(edge-x)/(p.X-x)-map.SpanYAt(id,edge))<=crossWidth;
                bool left=Intersects(cx-half),right=Intersects(cx+half);
                if(left && right || left && side>0 || right && side<0) return true;
                if(!map.OnFailedSection(id,p.X,p.Y)) side=0;
                else if(left || right) side=left ? -1 : 1;
                x=p.X; y=p.Y;
            }
            return false;
        }

        internal bool PassageThreatOpportunity(int seat,int entry,int backup,int hazard)
        {
            const Hull hull=Hull.Patrol;
            var ground=TravelFor(seat);
            bool Eligible(int i)=>i>=0 && i<ground.SpanCount &&
                (ground.PublicSpan(i) || ground.CanBridge(i,ground.SpanNearY(i),ground.SpanFarY(i)));
            bool Independent(int a,int b)=>a!=b &&
                !ground.DecksOverlap(a,ground.SpanNearY(a),ground.SpanFarY(a),
                    b,ground.SpanNearY(b),ground.SpanFarY(b));
            if(!Eligible(entry) || !Eligible(backup) || !Eligible(hazard) ||
                !Independent(entry,backup) || !Independent(entry,hazard) || !Independent(backup,hazard))
                return false;

            var closed=ground.WithPassages(default);
            RidgeMap Only(int i)=>ground.PublicSpan(i) ? closed.WithPassages(PassageSet.Only(i)) :
                closed.WithGround(PassageSet.Only(i),i,closed.SpanNearY(i),closed.ClearedMask,
                    farY:closed.SpanFarY(i));
            var from=ground.Approach(entry,seat);
            var to=ground.Approach(entry,1-seat);
            if(!OpenProjectStand(hull,from.X,from.Y) || !OpenProjectStand(hull,to.X,to.Y) ||
                !RidgeConvoy.Clear(Only(entry),hull,from.X,from.Y,to.X,to.Y) ||
                RidgeConvoy.PlanLeg(this,closed,hull,from.X,from.Y,to.X,to.Y).Resolution!=
                    Battlefield.RouteResolution.Unreachable)
                return false;

            var threatened=Only(hazard);
            var gun=(X:threatened.SpanX(hazard),Y:threatened.SpanY(hazard));
            if(!RidgeConvoy.Fits(threatened,hull,gun.X,gun.Y) ||
                FieldRoute(from.X,from.Y,to.X,to.Y,threatened,hull,this) is not { } exposed ||
                !CrossesDeck(threatened,hazard,from.X,from.Y,exposed))
                return false;

            var safe=Only(backup);
            if(FieldRoute(from.X,from.Y,to.X,to.Y,safe,hull,this) is not { } route ||
                !CrossesDeck(safe,backup,from.X,from.Y,route))
                return false;
            int reach=Config.Reach(hull)+RidgeBody.Bound(hull,Scale);
            var start=from;
            foreach(var end in route)
            {
                if(RidgeFleet.SegmentDistanceSquared(gun.X,gun.Y,start.X,start.Y,end.X,end.Y)<=
                    (long)reach*reach) return false;
                start=end;
            }
            return true;
        }

        internal void PassageThreat(int seat,int entry,int backup,int hazard)
        {
            var from=layout.Approach(entry,seat);
            var to=layout.Approach(entry,1-seat);
            Unit mover;
            using (new Scenario.Edit(this))
            {
                mover=RidgeAdd(seat,Hull.Patrol,from);
                ChangeSpan(entry,true);
                ChangeSpan(backup,true);
                ChangeSpan(hazard,true);
                for(int i=0;i<layout.PublicCount;i++)
                    if(i!=entry && i!=backup && i!=hazard) ChangeSpan(i,false);
                ObservePassages();
            }
            var order=new Directive(Maneuver.March,mover.Id,to.X,to.Y);
            if (!Apply(seat,order) || mover.Path==null ||
                !CrossesDeck(CurrentPassages,entry,mover.X,mover.Y,mover.Path))
                throw new Exception("Initial deck trip rejected or already taking a bypass");
            using (new Scenario.Edit(this))
            {
                var position=(X:layout.SpanX(hazard),Y:layout.SpanY(hazard));
                if(!OpenProjectStand(Hull.Patrol,position.X,position.Y))
                    throw new InvalidOperationException("No lawful hostile Patrol position on the threatened passage.");
                RidgeAdd(1-seat,Hull.Patrol,position);
                var safe=CurrentPassages.WithPassages(PassageSet.Only(backup));
                var rival=CurrentPassages.WithPassages(PassageSet.Only(hazard));
                if(!SafeTrip(mover,FieldRoute(mover,to.X,to.Y,safe)) ||
                    FieldRoute(mover,to.X,to.Y,rival) is not { } exposed ||
                    SafeTrip(mover,exposed) || !Threat(seat,position.X,position.Y))
                    throw new InvalidOperationException("Expected a lawful safe detour and a physically passable threatened detour.");
                ChangeSpan(entry,false);
                ObservePassages();
                if (mover.RouteHeld || mover.Path==null ||
                    !CrossesDeck(CurrentPassages,backup,mover.X,mover.Y,mover.Path))
                    throw new Exception($"Detour ignored safe crossing on {layout.Code}, seat {seat}, " +
                        $"held={mover.RouteHeld}, target={mover.TargetX}/{mover.TargetY}, turns={mover.Path?.Count}");
                ChangeSpan(backup,false);
                ObservePassages();
            }
            bool held=mover.RouteHeld;
            if (!held || mover.Path?.Count>0 || !Apply(seat,order) || mover.RouteHeld)
                throw new Exception("Unsafe detour did not hold or rejected explicit player override");
            Scenario.ObserveOutcome($"PassageChecks/threat-alternate/seat-{seat}",new { Seat=seat,
                Entry=entry,Backup=backup,Hazard=hazard,Held=held,Resumed=!mover.RouteHeld },
                "RIDGE_SCENARIOS.DuelChecks.PassageChecks");
        }

        internal void CutWithoutWitness(int seat,int id,int span)
        {
            var mover=Find(id)!;
            var oldPath=mover.Path!.ToArray();
            using (new Scenario.Edit(this))
            {
                ChangeSpan(span,false);
                ObservePassages();
            }
            bool physical=CurrentPassages.Open(span), advertised=TravelFor(seat).Open(span);
            bool unchanged=!physical && advertised && mover.Path!.SequenceEqual(oldPath);
            if (physical || !advertised || !unchanged || !Apply(seat,new Directive(Maneuver.March,
                    id,layout.SpanX(span)+1,layout.SpanY(span))))
                throw new Exception("Hidden damage leaked through route planning");
            Unit scout;
            using (new Scenario.Edit(this))
            {
                int x=layout.SpanX(span)+(seat==0?-1:1)*(layout.GapHalf(span)+1+Scale.Wall(Hull.Scout));
                scout=RidgeAdd(seat,Hull.Scout,(x,(int)Math.Round(layout.SpanYAt(span,x))));
                ObservePassages();
            }
            if (TravelFor(seat).Open(span) || !TravelFor(1-seat).Open(span) ||
                mover.Path?.Count>0 || Apply(seat,new Directive(Maneuver.March,id,layout.SpanX(span),layout.SpanY(span))))
                throw new Exception($"Scout {scout.Id} failed to report damage privately");
            Scenario.ObserveOutcome($"PassageChecks/hidden-closure/seat-{seat}",new { Seat=seat,Span=span,
                Physical=physical,Advertised=advertised,SamePath=unchanged,Scout=scout.Id,
                OwnerOpen=TravelFor(seat).Open(span),PeerOpen=TravelFor(1-seat).Open(span) },
                "RIDGE_SCENARIOS.DuelChecks.PassageChecks");
        }
    }

    public static partial class DuelChecks
    {
        private static void PaidReturn(int seat,bool bypass)
        {
            var (game,receiver,span,from,node)=PaidReturnSetup(seat);
            game.PassageHaul(seat,bypass,receiver,span,from,node);
        }

        // The diagnostic carrier trace shares the occupied, commissioned
        // setup. The gameplay case keeps its own movement and stock assertions.
        internal static (Duel Game,int Receiver,int Span,(int X,int Y) From,int Node) PaidReturnSetup(int seat,
            Func<RidgeMap,Side,RidgeMap>? opening=null)
        {
            var clear=Preset((GridField("fog"),0),(GridField("alloyRecovery"),100),(GridField("startAlloy"),500));
            const int seed=615;
            Require(RidgeMap.TryRollBoard(seed,true,RidgeConfig.Standard.CoverCount,null,out var survey),
                $"Paid return premise unmet at survey admission for compact seed {seed}");
            Require(survey.PublicCount>0 && FieldSlot(survey)>=0,
                $"Paid return premise unmet at crossing selection on {survey.Code} for compact seed {seed}");
            if(opening!=null) survey=opening(survey,Side.FarShore);
            var d=CrossingMatch(survey,clear);
            if(opening!=null) Require(d.CheckpointTerrain.SameDeposits(survey),"Paid return changed private deposits");
            Order(d,seat,Maneuver.Found,0,(int)WorksAction.Commission);
            Until(d,clear.WorksSeat+Rate,()=>d.View(seat).HomeWorks.Online,"Home works never commissioned");

            // The ready seat now sees both settlements, every active seam and
            // the commissioned works. Select a complete physical arrangement
            // before moving a worker or spending anything on the depot.
            var view=d.View(seat);
            var m=view.Layout;
            int builder=Own(d,seat,Hull.Worker).Id;
            string reason=RidgeSiting.Ready(view,builder,Hull.Depot);
            Require(reason.Length==0,$"Cannot fund a receiving depot on {m.Code}: {reason}");
            var cut=m.WithPassages(default);
            int gap=m.Scale.Gap(Hull.Worker,Hull.Worker);
            int landings=0,publicLandings=0,isolated=0,pickups=0,lots=0,faces=0,isolatedReceivers=0,crews=0;
            int incompleteLandingIsolation=0,incompleteReceiverIsolation=0;
            (int Span,(int X,int Y) Start,RidgeSite Yard,(int X,int Y) Stand,int Node) FindReturn()
            {
                // Try both directions on this one occupied survey. Neither
                // end belongs to a faction. Never infer isolation from X.
                for(int span=m.PublicCount;span<m.SpanCount;span++)
                {
                    if(!m.CanBridge(span,m.SpanNearY(span),m.SpanFarY(span))) continue;
                    var alternate=SeatedSpan(cut,span);
                    for(int side=0;side<2;side++)
                    {
                        var start=m.Approach(span,side);
                        var landing=m.Approach(span,1-side);
                        if(!d.OpenProjectStand(Hull.Worker,start.X,start.Y) ||
                            !d.OpenProjectStand(Hull.Worker,landing.X,landing.Y) ||
                            alternate.CheckLandPassage(Hull.Worker,start.X,start.Y,landing.X,landing.Y)
                                !=RidgeMap.LandPassage.Clear) continue;
                        landings++;
                        if(Duel.FieldRoute(start.X,start.Y,landing.X,landing.Y,m)==null) continue;
                        publicLandings++;
                        var landingIsolation=RidgeConvoy.PlanLeg(null,cut,Hull.Worker,
                            start.X,start.Y,landing.X,landing.Y).Resolution;
                        if(landingIsolation==Battlefield.RouteResolution.Incomplete) incompleteLandingIsolation++;
                        if(landingIsolation!=Battlefield.RouteResolution.Unreachable) continue;
                        isolated++;
                        int node=d.PassageSupply(seat,cut,start);
                        if(node<0) continue;
                        pickups++;
                        var pickup=m.PickupAt(node,SlotCount/2);
                        // Existing local placement rings. Check the future
                        // footprint as well as the approach to each face.
                        foreach(var p in SurveyStands(m,landing))
                        {
                            if(Math.Max(Math.Abs(p.X-landing.X),Math.Abs(p.Y-landing.Y))>RidgeHomestead.Radius) break;
                            var site=RidgeSiting.Site(m,0,seat,Hull.Depot,p.X,p.Y);
                            if(RidgeConvoy.Blocks(site,Hull.Worker,landing.X,landing.Y) ||
                                !m.Fits(site) || RidgeSiting.InUse(view,site,builder) ||
                                RidgeSiting.Probe(view,builder,Hull.Depot,p.X,p.Y)!="") continue;
                            lots++;
                            bool north=site.ToLocal(pickup.X,pickup.Y).Y<0;
                            // A loaded order may reserve a different slot after a cut.
                            // Place the receiving frontage inland beyond the far end
                            // plate. A legal early exit onto dry ground cannot witness
                            // a full traverse, even if its opposite stand could.
                            var far=m.BridgeAnchor(span,1-side);
                            long dx=landing.X-start.X,dy=landing.Y-start.Y;
                            bool Inland((int X,int Y) point) =>
                                (point.X-far.X)*dx+(point.Y-far.Y)*dy>=0;
                            if(!Inland(site.Delivery(0,north)) ||
                                !Inland(site.Delivery(SlotCount-1,north))) continue;
                            int lane=Duel.ReceivingLane(site,pickup,north,SlotCount/2);
                            var face=site.Delivery(lane,north);
                            if(!d.OpenProjectStand(Hull.Worker,face.X,face.Y) ||
                                !m.Visible(face.X,face.Y,p.X,p.Y)) continue;
                            faces++;
                            var occupied=m.WithSites(m.Structures.Append(site).ToArray(),m.Supports);
                            if(!occupied.CanBridge(span,m.SpanNearY(span),m.SpanFarY(span)) ||
                                !RidgeConvoy.Fits(occupied,Hull.Worker,face.X,face.Y)) continue;
                            var lost=occupied.WithPassages(default);
                            if(Duel.FieldRoute(landing.X,landing.Y,face.X,face.Y,lost)==null ||
                                Duel.FieldRoute(pickup.X,pickup.Y,start.X,start.Y,lost)==null) continue;
                            // The initial load, denial, and replacement
                            // must concern the same accessible receiver.
                            var detour=SeatedSpan(lost,span);
                            var route=Duel.FieldRoute(start.X,start.Y,face.X,face.Y,detour);
                            if(route==null || !Duel.CrossesDeck(detour,span,start.X,start.Y,route) ||
                                Duel.FieldRoute(start.X,start.Y,face.X,face.Y,occupied)==null) continue;
                            var receiverIsolation=RidgeConvoy.PlanLeg(null,lost,Hull.Worker,
                                start.X,start.Y,face.X,face.Y).Resolution;
                            if(receiverIsolation==Battlefield.RouteResolution.Incomplete) incompleteReceiverIsolation++;
                            if(receiverIsolation!=Battlefield.RouteResolution.Unreachable) continue;
                            isolatedReceivers++;
                            foreach(var stand in RidgeSiting.WorkFaces(m,site))
                            {
                                crews++;
                                if(!d.OpenForStage(builder,stand.X,stand.Y) ||
                                    !RidgeConvoy.Fits(occupied,Hull.Worker,stand.X,stand.Y) ||
                                    Math.Max(Math.Abs(stand.X-face.X),Math.Abs(stand.Y-face.Y))<gap ||
                                    Math.Max(Math.Abs(stand.X-landing.X),Math.Abs(stand.Y-landing.Y))<gap) continue;
                                return (span,start,site,stand,node);
                            }
                        }
                    }
                }
                string stage=landings==0 ? "alternate crossing landings"
                    : publicLandings==0 ? "public crossing route"
                    : isolated==0 ? "landing isolation"
                    : pickups==0 ? "reachable alloy pickup"
                    : lots==0 ? "depot placement"
                    : faces==0 ? "receiving frontage"
                    : isolatedReceivers==0 ? "receiver approach and isolation"
                    : "construction crew stand";
                string cause=incompleteLandingIsolation>0 || incompleteReceiverIsolation>0
                    ? $"isolation search incomplete (landing: {incompleteLandingIsolation}, receiver: {incompleteReceiverIsolation})"
                    : $"premise unmet at {stage}";
                throw new InvalidOperationException($"No paid return on {m.Code} for seat {seat}: {cause}. " +
                    $"{m.FieldCount} sites, {landings} landings, {isolated} isolated, {lots} lots, {faces} faces, {crews} stands");
            }
            var choice=FindReturn();
            d.StageReach(builder,choice.Stand);
            int before=d.View(seat).Stock;
            Order(d,seat,Maneuver.PlaceDepot,builder,choice.Yard.X,choice.Yard.Y);
            Require(d.View(seat).Stock==before-clear.Price(Hull.Depot),"Depot payment changed");
            Until(d,clear.Duration(Hull.Depot)+Rate,()=>d.View(seat).Units.Any(u=>
                u.Kind==Hull.Depot && u.Seat==seat && u.BuildTicks==0 && u.X==choice.Yard.X && u.Y==choice.Yard.Y),
                "Receiving depot never commissioned");
            return (d,Own(d,seat,Hull.Depot).Id,choice.Span,choice.Start,choice.Node);
        }

        private static void BreachGeometry(RidgeMap map)
        {
            int threshold=2*RidgeMap.BrokenLip;
            var origin=(X:OriginX,Y:SouthY);
            RidgeMap.TidalSpan Span(int dx,int dy)=>new RidgeMap.TidalSpan(map,origin.X,origin.Y,
                origin.X+dx,origin.Y+dy,RidgeMap.BridgeHalfWidth);
            foreach(int length in new[]{threshold-1,threshold,threshold+1,threshold+2})
            {
                var straight=Span(length,0);
                var rotated=Span(0,length);
                var reversed=new RidgeMap.TidalSpan(map,straight.TX,straight.TY,straight.X,straight.Y,straight.HalfWidth);
                Require(straight.HasRoomForBreach==(length>threshold) &&
                    rotated.HasRoomForBreach==straight.HasRoomForBreach &&
                    reversed.HasRoomForBreach==straight.HasRoomForBreach,
                    "Physical breach clearance changed with heading or endpoint order");
                Require(straight.FitsBrokenSections==(length>=threshold+2) &&
                    !rotated.FitsBrokenSections && !reversed.FitsBrokenSections,
                    "Passage representation accepted an empty or noncanonical broken section");
            }

            var minimum=Span(threshold+2,0);
            var near=new RidgeMap.TidalSpan(minimum,minimum.X,minimum.X+1);
            var far=new RidgeMap.TidalSpan(minimum,minimum.TX-1,minimum.TX);
            Require(near.Length==1 && far.Length==1,"First representable reach lost a surviving section");
        }

        private static void HiddenPassage(int seat)
        {
            Duel? selected=null;
            int hidden=-1,actor=0,opened=0,unseen=0,incomplete=0;
            (int X,int Y) target=default;
            bool Prepare(RidgeMap survey)
            {
                if(survey.PublicCount==0) return false;
                var candidate=Scenario.Open(Arena.Ridge,Side.Custodians,Side.FarShore,survey:survey);
                CapacityStart(candidate);
                opened++;
                var own=candidate.View(seat);
                var other=candidate.View(1-seat);
                var patrol=Own(candidate,seat,Hull.Patrol);
                for(int i=0;i<own.Layout.PublicCount;i++)
                {
                    if(own.Passages[i].Seen || other.Passages[i].Seen) continue;
                    unseen++;
                    int x=own.Layout.SpanX(i),y=own.Layout.SpanY(i);
                    var route=RidgeConvoy.PlanLeg(candidate,own.Layout,Hull.Patrol,patrol.X,patrol.Y,x,y);
                    if(route.Resolution==Battlefield.RouteResolution.Incomplete) incomplete++;
                    if(route.Resolution!=Battlefield.RouteResolution.Found) continue;
                    (selected,hidden,actor,target)=(candidate,i,patrol.Id,(x,y));
                    return true;
                }
                Console.WriteLine($"No hidden Patrol route on {own.Layout.Code} for seat {seat}: " +
                    $"openings={opened} unseen={unseen} incomplete={incomplete}");
                return false;
            }
            _=PassageBoard(Prepare,$"unseen reachable public passage for seat {seat}");
            var game=selected ?? throw new InvalidOperationException("Selected passage has no prepared game.");
            March(game,seat,actor,target);
            game.CutWithoutWitness(seat,actor,hidden);
            Console.WriteLine($"PASS hidden passage seat={seat} survey={game.View(seat).Layout.Code} " +
                $"span={hidden} openings={opened} unseen={unseen} incomplete={incomplete}");
        }

        // These are the exact original seed/width domains, in order. Slices
        // partition all span indices; each worker uses the original field-fit
        // filter against its private production survey.
        private static class PassageGeometryPlan
        {
            internal const int Width=8;
            internal static readonly (int Seed,bool Compact,ulong Stamp,int Spans,int FirstField)[] Surveys=
            {
                (3,false,0x067E32AD4FCDE774UL,24,19),
                (3,true,0xE9BCB9FF56CCB134UL,16,10),
                (11,false,0xC1AD51FE0408E113UL,19,12),
                (11,true,0x2655356ABF284FC9UL,18,17)
            };
            internal static readonly (int Domain,int First,int End)[] Slices=Surveys
                .SelectMany((survey,domain)=>Enumerable.Range(0,(survey.Spans+Width-1)/Width)
                    .Select(slice=>(domain,slice*Width,Math.Min(survey.Spans,(slice+1)*Width)))).ToArray();

            internal static bool Covers(IEnumerable<(int Domain,int First,int End)> slices)
            {
                var next=new int[Surveys.Length];
                foreach(var (domain,first,end) in slices)
                {
                    if((uint)domain>=Surveys.Length || first!=next[domain] || end<=first ||
                        end>Surveys[domain].Spans) return false;
                    next[domain]=end;
                }
                return next.Select((count,domain)=>count==Surveys[domain].Spans).All(complete=>complete);
            }
        }

        internal static IEnumerable<Checks.Family> PassageFamilies()
        {
            const string prefix="DuelChecks.PassageChecks.";
            yield return Checks.Family.Probe(PassageThreatPair,prefix+"Threat");
            yield return Checks.Family.Probe(PassageHiddenPair,prefix+"Hidden");
            yield return Checks.Family.Probe(PassageGeometryCoverage,prefix+"Coverage");
            foreach(var slice in PassageGeometryPlan.Slices)
            {
                var (domain,first,end)=slice;
                var plan=PassageGeometryPlan.Surveys[domain];
                yield return Checks.Family.Probe(()=>PassageGeometry(domain,first,end),
                    prefix+$"Geometry.{plan.Seed}.{(plan.Compact?"Compact":"Wide")}.{first}");
            }
            for(int seat=0;seat<RidgeCapacity.PairedSeats;seat++)
            {
                int owner=seat;
                yield return Checks.Family.Probe(()=>PassageRecovery(owner),prefix+$"Recovery.{owner}");
            }
        }

        private static void PassageThreatPair()
        {
            for(int seat=0;seat<RidgeCapacity.PairedSeats;seat++) PassageThreatChecks(seat);
        }

        private static void PassageHiddenPair()
        {
            for(int seat=0;seat<RidgeCapacity.PairedSeats;seat++) HiddenPassage(seat);
        }

        private static void PassageGeometryCoverage()
        {
            foreach(int i in new[]{-1,0,RidgeMap.MaxPassages-1,RidgeMap.MaxPassages})
                Require(RidgeStanding.Valid(Maneuver.SiteBridge,1,i,0)==(i>=0 && i<RidgeMap.MaxPassages),
                    "Site command index bounds");
            var shards=PassageGeometryPlan.Slices;
            Require(PassageGeometryPlan.Covers(shards) &&
                !PassageGeometryPlan.Covers(shards.Skip(1)) &&
                !PassageGeometryPlan.Covers(shards.Prepend(shards[0])),
                "Missing or overlapping original passage geometry");
        }

        internal static void PassageChecks()
        {
            PassageThreatPair();
            PassageHiddenPair();
            PassageGeometryCoverage();
            int tested=0,skewArms=0;
            bool testedFootings=false;
            foreach(var (domain,first,end) in PassageGeometryPlan.Slices)
            {
                var checkedSlice=PassageGeometry(domain,first,end);
                tested+=checkedSlice.Tested;
                skewArms+=checkedSlice.SkewArms;
                testedFootings|=checkedSlice.Footing;
            }
            Require(tested>0 && skewArms>0 && testedFootings,"Missing skew passage or footing controls");
            for(int seat=0;seat<RidgeCapacity.PairedSeats;seat++) PassageRecovery(seat);
            Console.WriteLine($"PASS {tested} actual passage geometries, private scouting, loaded hold and return");
        }

        private static (int Tested,int SkewArms,bool Footing) PassageGeometry(int domain,int first,int end)
        {
            var plan=PassageGeometryPlan.Surveys[domain];
            var survey=RidgeMap.Generate(plan.Seed,plan.Compact,RidgeConfig.Standard.CoverCount).ForDeployment();
            Require(survey.SurveyStamp==plan.Stamp && survey.SpanCount==plan.Spans,
                $"Passage geometry input changed for {plan.Seed}, compact={plan.Compact}");
            if(domain==0 && first==0) BreachGeometry(survey);
            Require(survey.OpenMask==survey.PublicMask && survey.BuiltMask==survey.PublicMask &&
                survey.Spans.Length==survey.PublicCount+survey.FieldCount,"Invented starting crossing");
            Require(!RidgeBridgePermit.Shape(survey,new Directive(Maneuver.Engineer,1,survey.SpanCount)),
                "Permit accepted a missing span");
            int tested=0,skewArms=0;
            var included=new List<int>();
            var incomplete=new List<int>();
            bool testedFootings=false;
            for(int i=first;i<end;i++)
            {
                bool field=survey.IsField(i);
                var s=survey.Spans[i];
                if(field && !survey.CanBridge(i,s.Y,s.TY)) continue;
                if(domain==0 && i==plan.FirstField)
                {
                    var obstacle=new RidgeSite(73,0,Hull.Tower,survey.SpanX(i),survey.SpanY(i),100,100,0);
                    Require(survey.BridgeCoordinate(i,s.Y,s.TY) &&
                        !survey.BridgeCoordinate(i,s.Y,int.MaxValue) &&
                        !survey.WithSites(new[]{obstacle}).CanBridge(i,s.Y,s.TY),
                        "A long enough reach ignored an unsupported or occupied position");
                    testedFootings=true;
                }
                var fitted=field ? survey.WithGround(survey.OpenMask.With(i),i,s.Y,survey.ClearedMask,farY:s.TY) :
                    survey;
                int cx=s.X+(s.TX-s.X)/2;
                int half=field ? Math.Max(RidgeMap.BreakHalf,(s.TX-s.X)/2-Math.Max(s.HalfWidth,RidgeMap.BridgeHalfWidth)) :
                    RidgeMap.BreakHalf;
                foreach(bool open in new[]{true,false})
                {
                    var map=fitted.WithPassages(open ? fitted.OpenMask : fitted.OpenMask.Without(i));
                    Require(survey.OpenMask==survey.PublicMask && map.Fingerprint==survey.Fingerprint &&
                        map.Open(i)==open && map.SpanX(i)==cx && map.BridgeAnchor(i,0)==(s.X,s.Y) &&
                        map.BridgeAnchor(i,1)==(s.TX,s.TY),"Changing one reach mutated the survey");
                    var centre=(X:cx,Y:map.SpanY(i));
                    var a=(X:s.X,Y:s.Y);var b=(X:s.TX,Y:s.TY);
                    Require(Duel.CrossesDeck(map,i,a.X,a.Y,new[]{centre,b}) &&
                        !Duel.CrossesDeck(map,i,a.X,a.Y,new[]{centre,a}),"Partial crossing counted as a trip");
                    if(open)
                    {
                        var wrongWidth=new RidgeMap.TidalSpan(map,s.X,s.Y,s.TX,s.TY,s.HalfWidth+1);
                        Require(map.DeckSection(wrongWidth)<0,"Different steel inherited a surveyed slot");
                    }
                    else
                    {
                        int arms=0;
                        foreach(var arm in map.TidalSpans)
                        {
                            if(map.DeckSection(arm)!=i) continue;
                            arms++;
                            if(s.Y==s.TY) continue;
                            // For a skew deck a transverse step changes
                            // X without changing progress down the deck.
                            bool left=arm.X==s.X;
                            int tx=left ? arm.TX : arm.X,ty=left ? arm.TY : arm.Y;
                            foreach(int side in new[]{-1,1})
                            {
                                double lateral=side*arm.HalfWidth/2.0,inward=left ? -100 : 100;
                                int x=tx+(int)Math.Round(arm.Cos*inward-arm.Sin*lateral);
                                int y=ty+(int)Math.Round(arm.Sin*inward+arm.Cos*lateral);
                                Require(arm.Contains(x,y) && !map.OnFailedSection(i,x,y) &&
                                    map.TidalSupport(x,y,out _),"Surviving angled ramp was counted as a casualty");
                            }
                            skewArms++;
                        }
                        Require(arms==2,"Broken slot did not resolve to two real arms");
                    }
                    foreach(int sign in new[]{-1,1})
                    {
                        int edge=cx+sign*half,lip=edge+sign;
                        int Height(int x)=>s.Y+(int)Math.Round((s.TY-(double)s.Y)*(x-s.X)/(s.TX-s.X));
                        Require(map.OnFailedSection(i,edge,Height(edge)) &&
                            !map.OnFailedSection(i,lip,Height(lip)) &&
                            map.TidalSupport(edge,Height(edge),out _)==open &&
                            map.TidalSupport(lip,Height(lip),out _),
                            $"Wrong collapse edge {map.Code} #{i} at {edge}");
                    }
                    if(!open)
                        Require(!map.Clear(a.X,a.Y,b.X,b.Y),"A broken deck admitted a direct local crossing");
                    var leg=map.RouteLeg(a.X,a.Y,b.X,b.Y);
                    if(leg.Resolution!=Battlefield.RouteResolution.Found)
                    {
                        Require(!open,$"Unsupported open crossing ({leg.Resolution})");
                        if(leg.Resolution==Battlefield.RouteResolution.Incomplete) incomplete.Add(i);
                        continue;
                    }
                    var route=leg.AsStack() ?? throw new InvalidOperationException("A found passage has no path.");
                    Require(open || !Duel.CrossesDeck(map,i,a.X,a.Y,route),"Route crossed a missing deck");
                    var p=a;
                    foreach(var next in route)
                    {
                        Require(map.Clear(p.X,p.Y,next.X,next.Y),"Route crossed closed geometry");
                        p=next;
                    }
                    Require(p==b,"Route stopped short of its landing");
                }
                tested++;
                included.Add(i);
            }
            Scenario.ObserveOutcome("PassageGeometry",new {
                plan.Seed, plan.Compact, Survey=survey.SurveyStamp.ToString("X16"), First=first, End=end,
                Spans=included, Tested=tested, SkewArms=skewArms, Footing=testedFootings, Incomplete=incomplete
            },"RIDGE_SCENARIOS.DuelChecks.PassageChecks");
            return (tested,skewArms,testedFootings);
        }

        private static void PassageRecovery(int seat)
        {
            var survey=PassageBoard(m=>m.PublicCount>=2 && FieldSlot(m)>=0,"denial and recovery");
            // The opposing-lane policy belongs only to fixed pads.
            int field=FieldSlot(survey);
            var only=survey.WithGround(PassageSet.Only(field),field,survey.SpanNearY(field),survey.ClearedMask,
                farY:survey.SpanFarY(field));
            var from=only.Approach(field,seat);
            var to=only.Approach(field,1-seat);
            var path=Duel.FieldRoute(from.X,from.Y,to.X,to.Y,only);
            Require(path!=null && path.Any(p=>Math.Abs(p.X-only.SpanX(field))==only.GapHalf(field) &&
                Math.Sign(p.Y-only.SpanYAt(field,p.X))==Math.Sign(to.X-from.X)),
                $"Fixed receiving convoy lost directional lane for seat {seat}");
            PaidReturn(seat,false);
            PaidReturn(seat,true);
        }

        private static void PassageThreatChecks(int seat)
        {
            // Both directions of this exact production survey supplied the
            // original threat and safe-detour controls, before any test edit.
            const int seed=68231,entry=28,backup=27,hazard=10;
            Require(RidgeMap.TryRollBoard(seed,false,RidgeConfig.Standard.CoverCount,null,out var survey) &&
                survey.SurveyStamp==0xC707320596B5D5A0UL,
                "The retained passage opportunity survey changed");
            var clear=Preset((GridField("fog"),0),(GridField("alloyRecovery"),100));
            var threat=Scenario.Open(Arena.Ridge,Side.Custodians,Side.FarShore,clear,survey:survey);
            CapacityStart(threat);
            Require(!threat.PassageThreatOpportunity(seat,entry,backup,backup),
                "One deck cannot be both the safe and threatened alternative");
            Require(threat.PassageThreatOpportunity(seat,entry,backup,hazard),
                $"Retained passage opportunity no longer fits on {survey.Code}, seat {seat}");
            threat.PassageThreat(seat,entry,backup,hazard);
            Console.WriteLine($"PASS safe detour and threatened hold seat={seat} survey={threat.View(seat).Layout.Code} " +
                $"entry={entry} backup={backup} hazard={hazard}");
        }
    }
}
