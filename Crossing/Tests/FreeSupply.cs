#nullable enable
using System;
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
            // The off-grid crossfire and opposed depots depend on these
            // particular adjacent fields. Validate only those coordinates.
            var targets=Enumerable.Range(0,RidgeMap.Banks).Select(bank=>
                Enumerable.Range(proposal.FoundingSites,proposal.DrySites-RidgeMap.MaxShoreSeams-proposal.FoundingSites)
                    .Last(i=>proposal.DepositClass(i).Seat==bank && !IsRare(proposal.DepositClass(i).Type))).ToArray();
            var map=DirectedFrontage(proposal,targets.SelectMany(i=>new[]{i,i+1}).ToArray());
            // A long pickup gives the rival time to march into firing position.
            // Use a legal single-volley setup without changing travel, price or income.
            var cfg=Preset((GridField("startAlloy"),1000),(GridField("startingWorkers"),1),
                (GridField("startingGuards"),1),(GridField("weatherTicks"),0),(GridField("gatherTicks"),600),
                (GridField("Depot.hp"),30),(GridField("Patrol.damage"),48),(GridField("guardVsBuilding"),100));
            for(int seat=0;seat<RidgeMap.Banks;seat++)
                FreeSupplyBank(map,cfg,seat,targets[seat]);
        }

        private static void FreeSupplyBank(RidgeMap survey,RidgeConfig cfg,int seat,int node)
        {
            int rival=1-seat;
            var d=Scenario.Open(Arena.Ridge,Side.FarShore,Side.Custodians,cfg,false,survey,freePlacement:true);
            // Only this deliberate pre-match staging needs exact positions.
            var m=d.ResourceFixtureMap;
            var ore=m.Site(node);
            Require(m.FreePlacement && ore==survey.Site(node) && ore.Seat==seat && !IsRare(ore.Type) &&
                m.Active(cfg,node) && m.Deposit(cfg,node,d.SeatCount)==
                ExpectedExpansion(cfg,false,cfg.Deposit(Mine(seat)),d.SeatCount)/(m.Pairs+1),
                "Remote inland alloy share was lost or reassigned");
            int worker=Own(d,seat,Hull.Worker).Id, lead=Own(d,seat,Hull.Lead).Id;
            int enemy=Own(d,rival,Hull.Worker).Id, gun=Own(d,rival,Hull.Patrol).Id;
            var home=Own(d,seat,Hull.Base);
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
            var other=m.Site(node+1);
            var rivalPlace=(X:other.X-sign*619,Y:other.Y+10843);
            // Keep the unequal off-grid frontages and the shorter primary
            // haul. Survey relief and actual ore may rule out an old offset.
            int pitch=RidgeMap.ReliefPitch;
            var physical=m.WithActiveDeposits(cfg);
            (int X,int Y) Fit(int owner,(int X,int Y) anchor,(int X,int Y) start,
                params RidgeSite[] otherLots)
            {
                int supported=0,clear=0,faces=0;
                for(int ring=0;ring<=16;ring++)
                for(int dx=-ring;dx<=ring;dx++)
                for(int dy=-ring;dy<=ring;dy++)
                {
                    if(Math.Max(Math.Abs(dx),Math.Abs(dy))!=ring) continue;
                    var p=(X:anchor.X+dx*pitch,Y:anchor.Y+dy*pitch);
                    var lot=RidgeSiting.Site(physical,0,owner,Hull.Depot,p.X,p.Y);
                    if(!lot.Foundation(physical).Supported) continue;
                    supported++;
                    if(!physical.Fits(lot)) continue;
                    clear++;
                    if(otherLots.Any(b=>b.Overlaps(lot)) ||
                        lot.Distance(start.X,start.Y)<=physical.Scale.Wall(Hull.Worker)) continue;
                    if(owner==seat && otherLots.Length!=0 &&
                        Enumerable.Range(0,SlotCount).Select(i=>physical.PickupAt(node,i)).Any(q=>
                            lot.Distance(q.X,q.Y)<=otherLots[0].Distance(q.X,q.Y))) continue;
                    foreach(var face in RidgeSiting.WorkFaces(physical,lot))
                    {
                        faces++;
                        if(RidgeConvoy.Clear(physical,Hull.Worker,start.X,start.Y,face.X,face.Y) ||
                            RidgeConvoy.Plan(physical,Hull.Worker,start.X,start.Y,face.X,face.Y)!=null)
                            return p;
                    }
                }
                throw new InvalidOperationException($"No off-grid depot for {owner} near {anchor}, supported {supported}, clear {clear}, construction faces {faces}");
            }
            var rivalPickup=m.PickupAt(node+1,SlotCount/2);
            near=Fit(seat,near,pickup);
            var primary=RidgeSiting.Site(physical,0,seat,Hull.Depot,near.X,near.Y);
            spare=Fit(seat,spare,pickup,primary);
            rivalPlace=Fit(rival,rivalPlace,rivalPickup,primary,
                RidgeSiting.Site(physical,0,seat,Hull.Depot,spare.X,spare.Y));
            // Move only existing opening actors, once before either seat commits.
            d.StageReach(worker,pickup);
            d.StageReach(enemy,rivalPickup);
            // Resolve the ambush from a real guard-sized stand, clear of
            // both workers. Crossing through the ore itself is not legal.
            ((int X,int Y) Hold,(int X,int Y) Flank) Assault()
            {
                var mark=Own(d,rival,Hull.Patrol);
                var target=new Contact(m.Scale){Seat=seat,Kind=Hull.Depot,X=near.X,Y=near.Y};
                var lot=RidgeSiting.Site(m,0,seat,Hull.Depot,near.X,near.Y);
                var rear=RidgeSiting.Site(m,0,seat,Hull.Depot,spare.X,spare.Y);
                int clearance=m.Scale.Wall(Hull.Patrol);
                for(int ring=4;ring>0;ring--)
                for(int ix=-ring;ix<=ring;ix++)
                foreach(int iy in new[]{ring,-ring})
                foreach(var (dx,dy) in new[]{(ix,iy),(iy,ix)})
                {
                    var aim=(X:near.X+dx*pitch,Y:near.Y+dy*pitch);
                    var gunner=new Contact(m.Scale){Seat=rival,Kind=Hull.Patrol,Reach=mark.Reach,X=aim.X,Y=aim.Y};
                    if(!d.OpenForStage(gun,aim.X,aim.Y) || lot.Distance(aim.X,aim.Y)<=clearance ||
                        rear.Distance(aim.X,aim.Y)<=clearance || !m.FireLine(aim.X,aim.Y,near.X,near.Y) ||
                        !RidgeTargeting.Shot(d.View(rival),gunner,target).InReach) continue;
                    var origin=(X:aim.X+Math.Sign(dx)*pitch,Y:aim.Y+Math.Sign(dy)*pitch);
                    if(d.OpenForStage(gun,origin.X,origin.Y) &&
                        RidgeConvoy.Clear(m,Hull.Patrol,origin.X,origin.Y,aim.X,aim.Y)) return (origin,aim);
                }
                throw new InvalidOperationException($"No legal guard approach on {survey.Code} bank {seat} at {near}");
            }
            var (hold,flank)=Assault();
            d.StageReach(gun,hold);
            Require(d.Apply(0,Ready) && d.Apply(1,Ready),"Supply readiness");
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
                Require(reason.Length==0 && Enumerable.Range(0,survey.ActivePads).All(i=>survey.Pad(i)!=p),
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

            Load(1,true);
            var control=Cycle(home);
            Order(d,seat,Maneuver.Stop,worker);
            // A player can establish works across the river on the same bank as
            // the first player. That foreign building is never our receiver.
            var outsider=Place(rival,enemy,rivalPlace);
            Require((outsider.X<OriginX)==(seat==0),"Opponent did not build on this bank");
            var backup=Place(seat,worker,spare);
            var first=Place(seat,worker,near);
            Require(first.Id!=backup.Id && d.View(seat).NetworkReady,"Second depot aliased the first");
            Load(2,true);
            var local=Cycle(first);
            Require(local.Loaded>0 && local.Empty>0 && 2*local.Loaded<control.Loaded &&
                2*(local.Loaded+local.Empty)<control.Loaded+control.Empty,
                "Buying the local depot did not halve both the loaded and round trip distances");
            March(d,rival,gun,flank);
            Load(3,false);
            Require(At(Actor(d,rival,gun),flank),"Guard did not reach its firing position");
            var redirected=Cycle(backup,first);
            Require(d.View(rival).Stock==cfg.StartAlloy-cfg.Price(Hull.Depot) && d.View(rival).Delivered==0,
                "Foreign depot received our cargo");
            Console.WriteLine($"PASS supply {survey.Code} bank={seat} node={node} pickup={pickup} near={near} backup={spare} "+
                $"loaded+empty mm home={control.Loaded:F0}+{control.Empty:F0} local={local.Loaded:F0}+{local.Empty:F0} "+
                $"loss={redirected.Loaded:F0}+{redirected.Empty:F0} delivered={d.View(seat).Delivered}");
        }
    }
}
