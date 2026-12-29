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
            var map=RidgeMap.Generate(615,false);
            Require(map.Expanded && map.Rich && map.SourceSeed==615,"Remote supply survey changed");
            // A long pickup gives the rival time to march into firing position.
            // Use a legal single-volley setup without changing travel, price or income.
            var cfg=Preset((GridField("startAlloy"),1000),(GridField("startingWorkers"),1),
                (GridField("startingGuards"),1),(GridField("weatherTicks"),0),(GridField("gatherTicks"),600),
                (GridField("Depot.hp"),30),(GridField("Patrol.damage"),48),(GridField("guardVsBuilding"),100));
            for(int seat=0;seat<RidgeMap.Banks;seat++)
            {
                int remote=Enumerable.Range(map.FoundingSites,map.DrySites-RidgeMap.MaxShoreSeams-map.FoundingSites)
                    .Last(i=>map.Site(i).Seat==seat && !IsRare(map.Site(i).Type));
                FreeSupplyBank(map,cfg,seat,remote);
            }
        }

        private static void FreeSupplyBank(RidgeMap survey,RidgeConfig cfg,int seat,int node)
        {
            int rival=1-seat;
            var d=Scenario.Open(Arena.Ridge,Side.FarShore,Side.Custodians,cfg,false,survey,freePlacement:true);
            var m=d.View(seat).Layout;
            var ore=m.Site(node);
            Require(m.FreePlacement && ore==survey.Site(node) && ore.Seat==seat && !IsRare(ore.Type) &&
                m.Active(cfg,node) && m.Deposit(cfg,node,d.SeatCount)==
                ExpectedExpansion(cfg,false,cfg.Deposit(Mine(seat)),d.SeatCount)/(m.Pairs+1),
                "Remote inland alloy share was lost or reassigned");
            int worker=Own(d,seat,Hull.Worker).Id, lead=Own(d,seat,Hull.Lead).Id;
            int enemy=Own(d,rival,Hull.Worker).Id, gun=Own(d,rival,Hull.Patrol).Id;
            var home=Own(d,seat,Hull.Base);
            var pickup=m.PickupAt(node,m.Outer(node)?SlotCount-1:0);
            int sign=Math.Sign(pickup.X-ore.X);
            // Unequal off-grid offsets. The firing lane runs on the opposite
            // side of the works from the loaded worker's reserved lane.
            var near=(X:ore.X+sign*347,Y:ore.Y+11731);
            var spare=(X:ore.X+sign*11247,Y:ore.Y+9509);
            var flank=(X:near.X-sign*7027,Y:near.Y+4751);
            var other=m.Site(node+1);
            var rivalPlace=(X:other.X-sign*619,Y:other.Y+10843);
            // Move only existing opening actors, once before either seat commits.
            d.StageReach(worker,pickup);
            d.StageReach(gun,(flank.X,ore.Y-9679));
            d.StageReach(enemy,(other.X,other.Y+6451));
            Require(d.Apply(0,Ready) && d.Apply(1,Ready),"Supply readiness");
            Order(d,rival,Maneuver.Stance,gun,(int)FirePolicy.Hold);
            Order(d,seat,Maneuver.Found,0,(int)WorksAction.Commission);
            Order(d,rival,Maneuver.Found,0,(int)WorksAction.Commission);
            Advance(d,cfg.WorksSeat);
            Require(d.View(seat).HomeWorks.Online && d.View(rival).HomeWorks.Online,"Commissioning failed");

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
                if(restart) Order(d,seat,Maneuver.Gather,worker,node);
                Until(d,cfg.GatherTicks+30*Duel.Rate,()=>d.CrewStepSample(worker,lead).Cargo>0,
                    "Worker did not load");
                var v=d.View(seat);
                var w=v.Units.Single(c=>c.Id==worker);
                Require(At(w,pickup) && w.State==Work.Return && w.Cargo==raw &&
                    v.Observed(node) && v.Remaining[node]==m.Deposit(cfg,node,d.SeatCount)-number*raw,
                    "Wrong pickup lane, cargo or depletion");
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
                Require(Face(lose??receiver,w.TargetX,w.TargetY),"Wrong receiver at dispatch");
                var prev=d.CrewStepSample(worker,lead);
                double loaded=0,empty=0;
                bool paid=false;
                int shotTick=-1;
                int limit=d.Tick+(receiver.Kind==Hull.Base?600:60)*Duel.Rate;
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
                    if(lose!=null && d.Tick==shotTick)
                    {
                        var after=d.View(seat);
                        var diverted=Carrier();
                        Require(after.Events.Any(e=>e.Source==gun && e.Target==lose.Id && e.Lethal && e.Tick==d.Tick) &&
                            after.Units.All(u=>u.Id!=lose.Id) && !after.NetworkReady &&
                            now.Cargo==raw && now.Stock==start.Stock && Face(receiver,diverted.TargetX,diverted.TargetY),
                            "Receiver destruction lost cargo, gave credit or failed to switch sites");
                    }
                    if(!paid && now.Cargo==0)
                    {
                        var receipt=ShelterPacket(d,seat);
                        var actual=receipt.Units.Single(u=>u.Id==receiver.Id);
                        Require((lose==null || shotTick>0 && d.Tick>shotTick) &&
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
