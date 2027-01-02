#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using static Crossing.RidgeLayout;

namespace Crossing
{
    public static partial class DuelChecks
    {
        // Measure live receipts at each bank's remote alloy seam.
        internal static void FreeSupply()
        {
            var proposal=RidgeMap.Generate(615,false);
            Require(proposal.Expanded && proposal.Rich && proposal.SourceSeed==615,"Remote supply survey changed");
            // Pin the exercised ore fields. Depot sites and work stands are
            // fitted around their actual geography inside each match.
            var targets=Enumerable.Range(0,RidgeMap.Banks).Select(bank=>
                Enumerable.Range(proposal.FoundingSites,proposal.DrySites-RidgeMap.MaxShoreSeams-proposal.FoundingSites)
                    .Last(i=>proposal.DepositClass(i).Seat==bank && !IsRare(proposal.DepositClass(i).Type))).ToArray();
            var map=DirectedFrontage(proposal,targets);
            // A long pickup gives the rival time to march into firing position.
            // Use a legal single-volley setup without changing travel, price or income.
            var cfg=Preset((GridField("startAlloy"),1000),(GridField("startingWorkers"),1),
                (GridField("startingGuards"),1),(GridField("weatherTicks"),0),(GridField("gatherTicks"),600),
                (GridField("Depot.hp"),30),(GridField("Patrol.damage"),48),(GridField("guardVsBuilding"),100));
            FreeSupplyBank(map,cfg,0,targets[0]);
            FreeSupplyBank(map,cfg,1,targets[1],recoverLocal:true);
        }

        private static void FreeSupplyBank(RidgeMap survey,RidgeConfig cfg,int seat,int node,bool recoverLocal=false)
        {
            int rival=1-seat;
            var d=Scenario.Open(Arena.Ridge,Side.FarShore,Side.Custodians,cfg,false,survey,freePlacement:true);
            // Only this deliberate pre-match staging needs exact positions.
            var m=d.ResourceFixtureMap;
            int worker=Own(d,seat,Hull.Worker).Id, lead=Own(d,seat,Hull.Lead).Id;
            int enemy=Own(d,rival,Hull.Worker).Id, gun=Own(d,rival,Hull.Patrol).Id;
            var home=Own(d,seat,Hull.Base);
            Require(d.Apply(0,Ready) && d.Apply(1,Ready) && d.AllActiveSeatsReady,"Supply readiness");
            var ore=m.Site(node);
            int basis=m.ReserveBase(node), shares=m.Shares(node);
            int allocation=ExpectedExpansion(cfg,false,cfg.Deposit(basis),d.SeatCount);
            int share=allocation/shares;
            int expected=node==basis ? allocation-share*(shares-1) : share;
            Require(m.FreePlacement && ore==survey.Site(node) && !IsRare(ore.Type) &&
                m.Active(cfg,node) && m.Deposit(cfg,node,d.SeatCount)==expected,
                "Remote inland alloy share was lost or reassigned");
            // Orient the off-grid works from the real slot furthest from this HQ.
            var edge=Enumerable.Range(0,SlotCount).Select(i=>m.PickupAt(node,i))
                .OrderByDescending(p=>Math.Abs((long)p.X-home.X)).First();
            int sign=Math.Sign(edge.X-ore.X);
            // The centre slot sits within the worker's close survey range
            // even when the scaled outside slot is beyond it.
            var pickup=m.PickupAt(node,SlotCount/2);
            // Unequal off-grid offsets. The firing lane runs on the opposite
            // side of the works from the loaded worker's reserved lane.
            var near=(X:ore.X+sign*347,Y:ore.Y+11731);
            var spare=(X:ore.X+sign*11247,Y:ore.Y+9509);
            var rivalAnchor=(X:ore.X-sign*6619,Y:ore.Y-10843);
            // Keep the unequal off-grid frontages and the shorter primary
            // haul. Survey relief and actual ore may rule out an old offset.
            int pitch=RidgeMap.ReliefPitch;
            var berths=Enumerable.Range(0,SlotCount).Select(i=>m.PickupAt(node,i)).ToArray();
            int workerWall=m.Scale.Wall(Hull.Worker);
            int crewGap=m.Scale.Gap(Hull.Worker,Hull.Worker);
            const int haulRatio=2;
            var fixedPads=Enumerable.Range(0,survey.ActivePads).Select(survey.Pad).ToHashSet();
            ((int X,int Y) Lot,(int X,int Y) Builder) Fit(int owner,int builder,(int X,int Y) anchor,
                (int X,int Y)? start,RidgeSite? nearer=null,RidgeSite? farther=null,bool receiving=false)
            {
                using var fixture=Scenario.TimingFixture(d);
                var physical=d.OccupiedFixtureGround;
                var view=d.View(owner);
                string readiness=RidgeSiting.Ready(view,builder,Hull.Depot);
                Require(readiness.Length==0,$"Depot builder {builder} for seat {owner} is unavailable: {readiness}");
                int unsupported=0,obstructed=0,berthConflict=0,spacing=0,pad=0,noFaces=0,noApproach=0,noReceiving=0;
                var previewRefusals=new SortedDictionary<string,int>();
                for(int ring=0;ring<=16;ring++)
                for(int dx=-ring;dx<=ring;dx++)
                for(int dy=-ring;dy<=ring;dy++)
                {
                    if(Math.Max(Math.Abs(dx),Math.Abs(dy))!=ring) continue;
                    var p=(X:anchor.X+dx*pitch,Y:anchor.Y+dy*pitch);
                    var lot=RidgeSiting.Site(physical,0,owner,Hull.Depot,p.X,p.Y);
                    if(!lot.Foundation(physical).Supported) { unsupported++; continue; }
                    if(!physical.Fits(lot)) { obstructed++; continue; }
                    if(berths.Any(q=>lot.Distance(q.X,q.Y)<=workerWall)) { berthConflict++; continue; }
                    if(nearer is { } primary && (primary.Overlaps(lot) || berths.Any(q=>lot.Distance(q.X,q.Y)<=
                        (recoverLocal ? haulRatio*primary.Distance(q.X,q.Y)+workerWall : primary.Distance(q.X,q.Y)))))
                    { spacing++; continue; }
                    if(farther is { } backup && berths.Any(q=>lot.Distance(q.X,q.Y)>=backup.Distance(q.X,q.Y)))
                    { spacing++; continue; }
                    if(fixedPads.Contains(p)) { pad++; continue; }
                    string refusal=RidgeSiting.Probe(view,builder,Hull.Depot,p.X,p.Y);
                    if(refusal.Length!=0)
                    {
                        previewRefusals[refusal]=previewRefusals.GetValueOrDefault(refusal)+1;
                        continue;
                    }
                    if(receiving)
                    {
                        var occupied=physical.WithSites(physical.Structures.Append(lot).ToArray(),physical.Supports);
                        bool Door((int X,int Y) face)=>occupied.Visible(face.X,face.Y,lot.X,lot.Y) &&
                            RidgeConvoy.Clear(occupied,Hull.Worker,pickup.X,pickup.Y,face.X,face.Y) &&
                            RidgeConvoy.Clear(occupied,Hull.Worker,face.X,face.Y,pickup.X,pickup.Y);
                        if(!Enumerable.Range(0,RidgeSite.Faces).Select(lot.Approach)
                            .Concat(Enumerable.Range(0,SlotCount).SelectMany(i=>new[]{lot.Delivery(i,true),lot.Delivery(i,false)}))
                            .Any(Door)) { noReceiving++; continue; }
                    }
                    bool hasFace=false;
                    foreach(var face in RidgeSiting.WorkFaces(physical,lot))
                    {
                        hasFace=true;
                        if(start is { } departure)
                        {
                            if(RidgeConvoy.Clear(physical,Hull.Worker,departure.X,departure.Y,face.X,face.Y) ||
                                RidgeConvoy.Plan(physical,Hull.Worker,departure.X,departure.Y,face.X,face.Y)!=null)
                                return (p,departure);
                        }
                        else if(d.OpenForStage(builder,face.X,face.Y) &&
                            berths.All(q=>CrossingGap(q,face)>crewGap)) return (p,face);
                    }
                    if(hasFace) noApproach++; else noFaces++;
                }
                throw new InvalidOperationException($"No off-grid depot for {owner} near {anchor} from {start}, " +
                    $"unsupported {unsupported}, obstructed {obstructed}, berth conflicts {berthConflict}, " +
                    $"depot spacing {spacing}, fixed pads {pad}, no work face {noFaces}, no work approach {noApproach}, " +
                    $"no receiving sweep {noReceiving}, " +
                    $"preview refusals [{string.Join(", ",previewRefusals.Select(row=>$"{row.Value} × {row.Key}"))}]");
            }
            d.StageReach(worker,pickup);
            var (rivalPlace,rivalBuilder)=Fit(rival,enemy,rivalAnchor,null);
            d.StageReach(enemy,rivalBuilder);
            // Fit the ambush once the paid footprints are actually present.
            ((int X,int Y) Hold,(int X,int Y) Flank) Assault(Contact target)
            {
                using var fixture=Scenario.TimingFixture(d);
                var mark=Own(d,rival,Hull.Patrol);
                var occupied=d.OccupiedFixtureGround;
                var enemyView=d.View(rival);
                for(int ring=4;ring>0;ring--)
                for(int ix=-ring;ix<=ring;ix++)
                foreach(int iy in new[]{ring,-ring})
                foreach(var (dx,dy) in new[]{(ix,iy),(iy,ix)})
                {
                    var aim=(X:near.X+dx*pitch,Y:near.Y+dy*pitch);
                    var gunner=new Contact(m.Scale){Seat=rival,Kind=Hull.Patrol,Reach=mark.Reach,X=aim.X,Y=aim.Y};
                    if(!d.OpenForStage(gun,aim.X,aim.Y) || !m.FireLine(aim.X,aim.Y,near.X,near.Y) ||
                        !RidgeTargeting.Shot(enemyView,gunner,target).InReach) continue;
                    var origin=(X:aim.X+Math.Sign(dx)*pitch,Y:aim.Y+Math.Sign(dy)*pitch);
                    if(d.OpenForStage(gun,origin.X,origin.Y) &&
                        RidgeConvoy.Clear(occupied,Hull.Patrol,origin.X,origin.Y,aim.X,aim.Y)) return (origin,aim);
                }
                throw new InvalidOperationException($"No legal guard approach on {survey.Code} bank {seat} at {near}");
            }
            string predicate=$"FreeSupply/{seat}";
            using var gameplay=Scenario.TimedGameplay(d,predicate);
            Order(d,rival,Maneuver.Stance,gun,(int)FirePolicy.Hold);
            Order(d,seat,Maneuver.Found,0,(int)WorksAction.Commission);
            Order(d,rival,Maneuver.Found,0,(int)WorksAction.Commission);
            Advance(d,cfg.WorksSeat);
            Require(d.View(seat).HomeWorks.Online && d.View(rival).HomeWorks.Online,"Commissioning failed");

            var report=d.View(seat);
            Require(report.Observed(node) && report.Layout.TrySite(node,out var located) && located==ore &&
                report.Remaining[node]>0,$"No survey from bank {seat} at {pickup} for {ore}, "+
                $"range {report.SeamSurveyRange(node)} known {report.KnownSeam(node)} observed {report.Observed(node)} stock {report.Remaining[node]}");
            int initial=report.Remaining[node];
            Contact Place(int owner,int id,(int X,int Y) p)
            {
                var before=d.View(owner);
                string reason=RidgeSiting.Probe(before,id,Hull.Depot,p.X,p.Y);
                Require(reason.Length==0 && !fixedPads.Contains(p),
                    $"Supply bank {seat}, owner {owner}, refused or fixed site {p} {reason}");
                Order(d,owner,Maneuver.PlaceDepot,id,p.X,p.Y);
                int balance=before.Stock-cfg.Price(Hull.Depot);
                var order=Actor(d,owner,id);
                Require(order.Placement && order.PlannedKind==Hull.Depot &&
                    (order.PlannedX,order.PlannedY)==p && d.View(owner).Stock==balance,
                    "Free order changed its coordinates or cost");
                bool Here(Contact u)=>u.Seat==owner && u.Kind==Hull.Depot && At(u,p);
                Until(d,30*Duel.Rate,()=>d.View(owner).Units.Any(Here),$"No foundation at {p}");
                var foundation=d.View(owner).Units.Single(Here);
                Require(foundation.BuildTicks>0 && Actor(d,owner,id).FoundationId==foundation.Id,
                    "A real paid foundation must precede service");
                Advance(d,foundation.BuildTicks);
                var v=ShelterPacket(d,owner);
                var complete=v.Units.Single(Here);
                Require(complete.Id==foundation.Id && complete.BuildTicks==0 && complete.Health==complete.Maximum &&
                    v.Stock==balance && v.Delivered==before.Delivered && v.Layout.Blocked(p.X,p.Y),
                    $"Unfinished, moved, unpaid or nonblocking depot {p}");
                return complete;
            }

            int raw=cfg.Load(false), stride=cfg.Speed(Hull.Worker,d.View(seat).Own)/Duel.Rate;
            Contact Carrier()=>Actor(d,seat,worker);
            void Load(int number,bool restart)
            {
                // The trap is deliberate. A normal worker may reroute to
                // the more distant depot to avoid the visible guard.
                if(restart) Scenario.Order(d,seat,new Directive(Maneuver.Gather,worker,node,flags:OrderFlags.Direct));
                // The worker returns from construction on another bearing.
                // Pin the berth actually granted before extraction starts.
                int lane=d.HarvestSample(worker).Face;
                Require((uint)lane<SlotCount,"No pickup berth assigned");
                pickup=m.PickupAt(node,lane);
                Until(d,cfg.GatherTicks+30*Duel.Rate,()=>d.CrewStepSample(worker,lead).Cargo>0,
                    "Worker did not load");
                var v=d.View(seat);
                var w=v.Units.Single(c=>c.Id==worker);
                Require(At(w,pickup) && d.HarvestSample(worker).Face==lane && w.State==Work.Return && w.Cargo==raw &&
                    v.Observed(node) && v.Remaining[node]==initial-number*raw,
                    $"Wrong bank {seat} load {number} berth {lane} {pickup} actual {w.X},{w.Y} cargo {w.Cargo} "+
                    $"observed {v.Observed(node)} stock {v.Remaining[node]}/{initial-number*raw}");
            }
            static bool Face(Contact building,int x,int y)
            {
                var site=new RidgeSite(building);
                return Enumerable.Range(0,SlotCount).Any(i=>site.Delivery(i,true)==(x,y) ||
                    site.Delivery(i,false)==(x,y)) ||
                    Enumerable.Range(0,RidgeSite.Faces).Any(i=>site.Approach(i)==(x,y));
            }

            // Follow each actual step, not just the planned corners. The existing
            // sampler avoids allocating whole seat reports on long empty legs.
            (double Loaded,double Empty) Cycle(Contact receiver,Contact? lose=null)
            {
                var start=d.View(seat);
                int bonus=start.Own==Side.Custodians ? Math.Min(cfg.WorksRelease,start.HomeWorks.Rack) : 0;
                int gain=raw+bonus;
                var w=Carrier();
                Require(Face(lose??receiver,w.TargetX,w.TargetY),
                    $"Bank {seat} expected receiver {(lose??receiver).Id} at {near} or {spare}, got face ({w.TargetX},{w.TargetY}) from ({w.X},{w.Y})");
                var prev=d.CrewStepSample(worker,lead);
                double loaded=0,empty=0;
                bool paid=false;
                int shotTick=-1,lossTick=-1;
                long launch=0;
                int limit=d.Tick+(receiver.Kind==Hull.Base ?
                    2*OrderedTravelTicks(d,seat,worker,(w.TargetX,w.TargetY))+5000 : 60*Duel.Rate);
                while(d.Tick<limit && d.Winner<0)
                {
                    // Let the worker leave the ore face with the load and
                    // travel toward this particular depot before the shot.
                    if(lose!=null && shotTick<0 && loaded>=stride*Duel.Rate)
                    {
                        Require(prev.Cargo==raw && (prev.X,prev.Y)!=pickup && !paid,
                            "Expected a loaded worker already in transit");
                        Order(d,rival,Maneuver.Attack,gun,lose.Id);
                        shotTick=d.Tick+1;
                    }
                    d.Step();
                    var now=d.CrewStepSample(worker,lead);
                    int dx=now.X-prev.X,dy=now.Y-prev.Y;
                    double length=Math.Sqrt((double)dx*dx+(double)dy*dy);
                    Require(length<=stride+2,"Carrier moved farther than a legal step");
                    if(paid) empty+=length; else loaded+=length;
                    if(lose!=null && shotTick>=0 && lossTick<0)
                    {
                        var after=d.View(seat);
                        if(d.Tick==shotTick)
                        {
                            launch=after.Events.Single(e=>e.Source==gun && e.Tick==d.Tick &&
                                e.Phase==RidgeEventPhase.Launch).Serial;
                            Require(launch>0,"Guard did not launch a shot");
                        }
                        // The shooter can leave sight after launch. The
                        // victim's event still ties the hit to that volley.
                        if(!after.Events.Any(e=>e.LaunchSerial==launch && e.Target==lose.Id && e.Lethal &&
                            e.Tick==d.Tick && e.Phase==RidgeEventPhase.Impact))
                        {
                            Require(now.Cargo==raw && now.Stock==start.Stock && d.Tick-shotTick<RidgeFlightPath.LongestLife,
                                "Carrier paid before impact or shot missed");
                            prev=now;
                            continue;
                        }
                        lossTick=d.Tick;
                        var diverted=Carrier();
                        Require(lossTick>shotTick &&
                            after.Units.All(u=>u.Id!=lose.Id) && !after.NetworkReady &&
                            now.Cargo==raw && now.Stock==start.Stock && Face(receiver,diverted.TargetX,diverted.TargetY),
                            "Receiver destruction lost cargo, gave credit or failed to switch sites");
                    }
                    if(!paid && now.Cargo==0)
                    {
                        var receipt=ShelterPacket(d,seat);
                        var actual=receipt.Units.Single(u=>u.Id==receiver.Id);
                        Require((lose==null || lossTick>shotTick && d.Tick>lossTick) &&
                            actual.Seat==seat && actual.BuildTicks==0 && actual.Health>0 &&
                            Face(actual,now.X,now.Y) && receipt.Delivered==start.Delivered+gain &&
                            receipt.HomeWorks.Rack==start.HomeWorks.Rack-bonus,"Wrong physical receipt or rack credit");
                        paid=true;
                    }
                    Require(now.Cargo==(paid?0:raw) && now.Stock==start.Stock+(paid?gain:0),
                        "Premature, missing or duplicated payment");
                    if(paid && (now.X,now.Y)==pickup && Carrier().WorkTicks>0)
                        return (loaded,empty);
                    prev=now;
                }
                throw new InvalidOperationException($"Bank {seat} stalled at {prev} paid={paid} on route via {receiver.Id}");
            }

            // A hostile player's finished depot can be nearer to our ore berth
            // than our HQ. Test the actual home receipt before we add any own depot.
            var outsider=Place(rival,enemy,rivalPlace);
            var beforeLoad=d.View(seat);
            Load(1,true);
            double foreignDistance=new RidgeSite(outsider).Distance(pickup.X,pickup.Y);
            double homeDistance=new RidgeSite(home).Distance(pickup.X,pickup.Y);
            Require(d.View(seat).Hostile(outsider.Seat) && foreignDistance<homeDistance,
                $"Expected a nearer hostile depot at {rivalPlace} for actual pickup {pickup}, " +
                $"depot {foreignDistance:F0} mm, HQ {homeDistance:F0} mm");
            Console.WriteLine($"Supply {survey.Code} seat={seat} berth={pickup} foreign={rivalPlace} " +
                $"footprint gap mm foreign={foreignDistance:F0} home={homeDistance:F0}");
            Contact first,backup;
            (double Loaded,double Empty) control;
            int nextLoad=2;
            if(recoverLocal)
            {
                var carrier=Carrier();
                int receiver=d.HarvestSample(worker).Receiver;
                Require(receiver>0 ? receiver==home.Id : (carrier.TargetX,carrier.TargetY)==pickup,
                    "A loaded worker must hold or choose its own HQ, even beside a hostile depot");
                Advance(d,Duel.Rate);
                var after=d.View(seat);
                Require(Carrier().Cargo==raw && after.Stock==beforeLoad.Stock && after.Delivered==beforeLoad.Delivered &&
                    d.View(rival).Delivered==0,"A held or en route load credited the wrong player or paid early");
                Console.WriteLine($"PASS supply standby seat={seat} node={node} initialReceiver={receiver} " +
                    $"retryReceiver={d.HarvestSample(worker).Receiver} cargo={Carrier().Cargo}");
                // The same worker may replace the held job by building a paid
                // receiver. The held ore must survive both the build and reissue.
                var atWork=Carrier();
                near=Fit(seat,worker,near,(atWork.X,atWork.Y),receiving:true).Lot;
                var planned=RidgeSiting.Site(d.OccupiedFixtureGround,0,seat,Hull.Depot,near.X,near.Y);
                spare=(spare.X+sign*m.Scale.Site(Hull.Depot).Width,spare.Y);
                spare=Fit(seat,worker,spare,(atWork.X,atWork.Y),nearer:planned,receiving:true).Lot;
                backup=Place(seat,worker,spare);
                Require(Carrier().Cargo==raw && d.View(seat).Delivered==beforeLoad.Delivered &&
                    d.View(seat).Remaining[node]==initial-raw,"Buying a receiver changed the held load or mined stock");
                Scenario.Order(d,seat,new Directive(Maneuver.Gather,worker,node,flags:OrderFlags.Direct));
                int lane=d.HarvestSample(worker).Face;
                Require((uint)lane<SlotCount && Carrier().Cargo==raw && d.HarvestSample(worker).Receiver==backup.Id,
                    "The retained load did not select the paid receiver");
                pickup=m.PickupAt(node,lane);
                Cycle(backup);
                Load(nextLoad++,false);
                control=Cycle(backup);
                Order(d,seat,Maneuver.Stop,worker);
                atWork=Carrier();
                near=Fit(seat,worker,near,(atWork.X,atWork.Y),farther:new RidgeSite(backup),receiving:true).Lot;
                first=Place(seat,worker,near);
            }
            else
            {
                control=Cycle(home);
                Order(d,seat,Maneuver.Stop,worker);
                var atWork=Carrier();
                near=Fit(seat,worker,near,(atWork.X,atWork.Y)).Lot;
                first=Place(seat,worker,near);
                atWork=Carrier();
                spare=Fit(seat,worker,spare,(atWork.X,atWork.Y),new RidgeSite(first)).Lot;
                backup=Place(seat,worker,spare);
            }
            Require(first.Id!=backup.Id && d.View(seat).NetworkReady,"Second depot aliased the first");
            var (hold,flank)=Assault(first);
            d.StageReach(gun,hold);
            Load(nextLoad++,true);
            var local=Cycle(first);
            Require(local.Loaded>0 && local.Empty>0 && haulRatio*local.Loaded<control.Loaded &&
                haulRatio*(local.Loaded+local.Empty)<control.Loaded+control.Empty,
                "Buying the local depot did not halve both the loaded and round trip distances");
            March(d,rival,gun,flank);
            Load(nextLoad,false);
            Require(At(Actor(d,rival,gun),flank),"Guard did not reach its firing position");
            var redirected=Cycle(backup,first);
            Require(d.View(rival).Stock==cfg.StartAlloy-cfg.Price(Hull.Depot) && d.View(rival).Delivered==0,
                "Foreign depot received our cargo");
            ObserveSiting(nameof(FreeSupply),predicate,new { Seat=seat,Primary=first.Id,Backup=backup.Id,
                LocalLoaded=local.Loaded,LocalEmpty=local.Empty,ControlLoaded=control.Loaded,ControlEmpty=control.Empty,
                RedirectedLoaded=redirected.Loaded,Delivered=d.View(seat).Delivered,ForeignDelivered=d.View(rival).Delivered });
            Console.WriteLine($"PASS supply {survey.Code} bank={seat} node={node} pickup={pickup} near={near} backup={spare} "+
                $"loaded+empty mm {(recoverLocal ? "backup" : "home")}={control.Loaded:F0}+{control.Empty:F0} " +
                $"local={local.Loaded:F0}+{local.Empty:F0} "+
                $"loss={redirected.Loaded:F0}+{redirected.Empty:F0} delivered={d.View(seat).Delivered}");
        }
    }
}
