#nullable enable
using System;
using System.Linq;
using static Crossing.RidgeLayout;

namespace Crossing
{
    public sealed partial class Duel
    {
        // Constrain a field to its final loads without changing its location,
        // extraction quotes or ledger. Stage an exposed one-hit target and a
        // firing position, then require an actual ordered lethal volley.
        internal void HarvestRemainder(int node,int raw)
        {
            using var edit = new Scenario.Edit(this);
            int amount=InitialDeposit(layout,Config,node,SeatCount);
            if((uint)raw>amount) throw new ArgumentOutOfRangeException(nameof(raw));
            mined[node]=amount-raw;
            RefreshSeams();
        }

        // Preflight the whole withdrawal on the occupied field before
        // staging a gun. Recheck the surviving seat's actual knowledge
        // after the shot, then retreat with an ordinary movement order.
        private static (int X,int Y,int Range) HarvestRetreat(
            RidgeMap roads,int x,int y,int reach)
        {
            foreach(int range in new[]{4*reach,3*reach,2*reach})
            for(int j=0;j<32;j++)
            {
                int tx=x+(int)Math.Round(range*Math.Cos(j*Math.PI/16));
                int ty=y+(int)Math.Round(range*Math.Sin(j*Math.PI/16));
                if(RidgeConvoy.Fits(roads,Hull.Heavy,tx,ty) &&
                    RidgeConvoy.Clear(roads,Hull.Heavy,x,y,tx,ty)) return (tx,ty,range);
            }
            return default;
        }

        internal (int Gun,int X,int Y,int Range) HarvestRaid(int id,int retreat)
        {
            using var edit = new Scenario.Edit(this);
            var target=Find(id)!;
            int rival=1-target.Seat,tx=Round(target.X),ty=Round(target.Y);
            var gun=new Unit(-1,rival,Hull.Heavy,tx,ty,sides[rival]);
            for(int i=0;i<32;i++)
            {
                int x=tx+Round(11200*Math.Cos(i*Math.PI/16)),y=ty+Round(11200*Math.Sin(i*Math.PI/16));
                bool Exposed(int px,int py)
                {
                    var hit=RidgeBody.From(target.Kind,px,py,target.Heading,target.FaceX,target.FaceY,
                        sides[target.Seat],Scale).Nearest(x,y);
                    return CurrentPassages.FireLine(x,y,hit.X,hit.Y);
                }
                if(!RidgeOpen(gun,x,y) || !Exposed(tx,ty) || target.Returning && !Exposed(target.TargetX,target.TargetY))
                    continue;
                var exit=retreat>0 ? HarvestRetreat(CurrentPassages,x,y,retreat) : default;
                if(retreat>0 && exit.Range==0) continue;
                target.Health=1;
                return (RidgeAdd(rival,Hull.Heavy,(x,y)).Id,exit.X,exit.Y,exit.Range);
            }
            throw new InvalidOperationException($"No open firing position against {id}");
        }
        // Sample production counters during long travel without publishing a seat report each tick.
        internal int HarvestCredits(int id)=>CrewStatus(Find(id)!).Credits;
        internal bool HarvestArrival(int id)
        {
            var u=Find(id)!;
            double step=(double)u.Speed/Rate;
            return u.Path?.Count==1 && Distance2(u,u.DeliveryX,u.DeliveryY)<=step*step;
        }
        // A visible shell can strike the near side of the hull. Keep the
        // actual centre for this assertion through removal of the casualty.
        internal Func<bool> HarvestAtDoor(int id)
        {
            var u=Find(id)!;
            int x=u.DeliveryX,y=u.DeliveryY;
            return ()=>u.Health<=0 && Distance2(u,x,y)<=1;
        }
        internal (int Cargo,int Source,int Receiver,int WorkTicks,int Left,int Face) HarvestSample(int id)
        {
            var u=Find(id)!;
            return (u.Cargo,u.LoadNode,u.Receiver,u.WorkTicks,u.Detail.Left,u.Slot);
        }
    }

    public static partial class DuelChecks
    {
        public static void IndustrialHarvest()
        {
            var cfg=Preset((GridField("startAlloy"),1600),(GridField("startingWorkers"),1),
                (GridField("startingGuards"),0),(GridField("weatherTicks"),0),(GridField("worksEnabled"),0),
                (GridField("gatherTicks"),15),(GridField("alloyRecovery"),125),(GridField("rareRecovery"),125));
            // The western shelf lets the worker and Sluice reach the rare
            // deposit but leaves no turn for a Sifter. Keep that refusal
            // separate from real paid handoffs on both banks.
            var shelf=RidgeMap.Generate(671);
            MineWorker(shelf.WithPrivateDeposits(),cfg);
            HarvestBank(shelf,cfg,0,CollectorRun.Sluice);
            HarvestBank(shelf,cfg,0,CollectorRun.BlockedSifter);
            // The western mine on 615 supports the rear bin, both paid
            // receivers and a withdrawal clear of the surviving depot.
            HarvestBank(RidgeMap.Generate(615),cfg,0,CollectorRun.Sifter);
            var industrial=RidgeMap.Generate(IndustrialSeed);
            HarvestBank(industrial,cfg,1,CollectorRun.Sluice);
            HarvestBank(industrial,cfg,1,CollectorRun.Sifter);
        }

        private static void MineWorker(RidgeMap map,RidgeConfig cfg)
        {
            var d=Scenario.Open(Arena.Ridge,Side.Custodians,Side.FarShore,cfg,false,map,deployments:SupplyDraw(map),freePlacement:true);
            int worker=Own(d,0,Hull.Worker).Id,node=Mine(0);
            // Stage the original worker at a real distant sight line. The
            // ordered walk, survey, load and return use only the seat report.
            var occupied=d.ResourceFixtureMap;
            var mine=occupied.Site(node);
            int near=d.View(0).SeamSurveyRange(node);
            int range=near+(cfg.Sight(Hull.Worker)-near)/2;
            Require(range>near,"Worker cannot distinguish a sighting from a close survey");
            var post=(from face in Enumerable.Range(0,SlotCount)
                      let goal=occupied.PickupAt(node,face)
                      from p in new[]{(X:mine.X+range,Y:mine.Y),(X:mine.X-range,Y:mine.Y),
                                     (X:mine.X,Y:mine.Y+range),(X:mine.X,Y:mine.Y-range)}
                      where d.OpenForStage(worker,p.X,p.Y) && occupied.Visible(p.X,p.Y,mine.X,mine.Y) &&
                          RidgeConvoy.Clear(occupied,Hull.Worker,p.X,p.Y,goal.X,goal.Y)
                      select (face,p)).First();
            d.StageReach(worker,post.p);
            Require(d.Apply(0,Ready) && d.Apply(1,Ready),"Mine worker readiness");
            var start=d.View(0);
            var packet=SeatPacket(start);
            Require(start.SurveyTick(node)<0 && start.Remaining[node]<0 && start.TryProspect(node,out _) &&
                !d.Apply(0,new Directive(Maneuver.Gather,worker,node)) && SeatPacket(d.View(0)).SequenceEqual(packet),
                $"An unmeasured deposit authorized extraction or changed the worker's orders on {map.Code}");
            var origin=Actor(d,0,worker);
            int stock=start.Stock;
            var receiver=Own(d,0,Hull.Base);
            Require(start.KnownSeam(node) && start.Layout.TrySite(node,out var seen) && seen==mine,
                "Expected the worker to identify the deposit without measuring it");
            March(d,0,worker,start.Layout.PickupAt(node,post.face));
            Until(d,1800,()=>d.View(0).Observed(node),"No close observation on the walk to the mine");
            var report=d.View(0);
            Require(report.SurveyTick(node)==d.Tick && report.Remaining[node]>0 &&
                RidgeStanding.SupplyReason(report,node).Length==0,"Inland mine never surveyed");
            Order(d,0,Maneuver.Gather,worker,node);
            Until(d,1800,()=>d.HarvestSample(worker).WorkTicks>0,"Worker did not reach the mine");
            var c=Actor(d,0,worker);
            Require(!At(c,(origin.X,origin.Y)) && At(c,report.Layout.PickupAt(node,d.HarvestSample(worker).Face)) &&
                c.WorkTicks==cfg.GatherTicks-1 && c.Cargo==0 && d.View(0).Stock==stock,"Mine work location or payment");
            Until(d,cfg.GatherTicks,()=>d.HarvestSample(worker).Cargo>0,"Worker could not extract ore");
            int load=Actor(d,0,worker).Cargo;
            var returnTrip=Actor(d,0,worker);
            Require(d.View(0).Stock==stock && d.HarvestSample(worker).Receiver==receiver.Id &&
                SupplyFace(receiver,(returnTrip.TargetX,returnTrip.TargetY)),"Mine pickup paid early or misdirected");
            Until(d,1800,()=>d.HarvestSample(worker).Cargo==0,"Worker could not return from the mine");
            int credit=load*125/100;
            var paid=Actor(d,0,worker);
            Require(SupplyFace(receiver,(paid.X,paid.Y)) && d.View(0).Delivered==credit &&
                d.View(0).Stock==stock+credit,"Mine delivery location or amount");
            Console.WriteLine($"PASS mine worker {worker} loaded {load} credited {credit} at {d.Tick}");
        }

        // A fresh controller chooses from its own view before the final-load
        // fixture below. Competing workers must not deplete that tiny staged
        // remainder before the industrial hull reaches its first work face.
        private static void CollectorChoice(Duel ai,int rig)
        {
            Until(ai,ai.Config.ThinkTicks,()=>ai.Config.PlanDue(ai.Tick),"Collector planning");
            var v=ai.View(0);
            var idle=Actor(ai,0,rig);
            ai.Think(0);
            var sent=Actor(ai,0,rig);
            int node=sent.NodeId;
            Require(sent.State==Work.Gather && node>=0 && v.Remaining[node]>0 &&
                !IsRare(v.Layout.Site(node).Type) && RidgeActions.HarvestAccess(v,idle,node),
                $"No authorized {sent.Kind} deposit selected");
            Console.WriteLine($"AI choice {sent.Kind} #{node} t={ai.Tick}");
            Until(ai,2400,()=>ai.HarvestSample(rig).Cargo>0,$"AI {sent.Kind} did not extract from {node}");
            Require(ai.HarvestSample(rig).Source==node && !At(Actor(ai,0,rig),(idle.X,idle.Y)),
                "AI collector credited the wrong source");
            Console.WriteLine($"PASS fresh {sent.Kind} gathered at {node} t={ai.Tick}");
        }

        private static void CollectorRefusals(RecordedMatch cut,int worker,int rig)
        {
            var d=Scenario.Fork(cut,cut.EndTick);
            var v=d.View(0);
            var mover=Actor(d,0,rig);
            // Select by the obstacle itself, independently of Fits and
            // the collector's planner. A coast row has no guaranteed forest.
            // Select the hidden obstacle from the occupied test fixture.
            // Every refusal and the eventual discovery use the player's view.
            var map=d.ResourceFixtureMap;
            int radius=map.Scale.Wall(mover.Kind);
            (int X,int Y) Door(int id,int face)
            {
                var ore=map.Site(id);
                var size=map.Scale.DryOre(ore.Type);
                var box=new RidgeSite(id,0,Hull.Worker,ore.X,ore.Y,size.HalfX,size.HalfY,scale:map.Scale);
                return RidgeConvoy.Door(box,mover.Kind,face);
            }
            int node=-1;
            (int X,int Y) sight=default;
            foreach(int id in Enumerable.Range(0,map.DrySites))
            {
                if(!map.CoastNode(id) || !map.Active(v.Config,id) || v.KnownSeam(id)) continue;
                var target=map.Site(id);
                int reach=v.SeamSurveyRange(id);
                bool Clear((int X,int Y) p)
                {
                    long dx=p.X-target.X,dy=p.Y-target.Y;
                    return dx*dx+dy*dy<=(long)reach*reach && d.OpenForStage(worker,p.X,p.Y) &&
                        map.FireLine(p.X,p.Y,target.X,target.Y);
                }
                var stand=Enumerable.Range(0,SlotCount).Select(k=>map.PickupAt(id,k)).FirstOrDefault(Clear);
                if(stand==default) continue;
                bool Wooded(int face)
                {
                    var q=Door(id,face);
                    return map.SupportsTravel(mover.Kind,q.X,q.Y,q.X,q.Y) &&
                        !map.TimberBoxClear(q.X,q.Y,radius,radius);
                }
                if(!Enumerable.Range(0,RidgeSite.Faces).All(Wooded)) continue;
                (node,sight)=(id,stand);
                break;
            }
            Require(node>=0,$"{map.Code} missing an observable shore with timber on every collector face");
            void Denied(int id,string reason)
            {
                var report=d.View(0);
                string offer=RidgeActions.HarvestReason(report,mover,id);
                Require(offer==reason && !d.Apply(0,new Directive(Maneuver.Gather,rig,id),out var receipt) &&
                    receipt.Stage==RidgeOrderStage.Refused && receipt.Reason==RidgeReason.Unavailable &&
                    receipt.Unit==rig && receipt.Ticket==0 && receipt.Alloy==0 && receipt.Rare==0 &&
                    SeatPacket(report).SequenceEqual(SeatPacket(d.View(0))),
                    $"Deposit {id} changed owner state or gave the wrong refusal '{offer}'");
            }
            // Root flares on this shore block every turning face. The owner
            // cannot learn that from a quote until a worker has seen the seam.
            Require(!v.Observed(node) && !v.KnownSeam(node) && !v.Layout.TrySite(node,out _) &&
                v.Remaining[node]==-1,"Unexpected coastal sight");
            Denied(node,"Bring this deposit into sight.");
            d.StageReach(worker,sight);
            d.Step();
            v=d.View(0);
            Require(v.Observed(node) && v.Remaining[node]>0 && v.Layout.Site(node)==map.Site(node),
                $"Worker did not expose wooded shore {node} from {sight}, remaining {v.Remaining[node]}");
            for(int i=0;i<RidgeSite.Faces;i++)
            {
                var q=Door(node,i);
                Require(!RidgeConvoy.Fits(v.Layout,mover.Kind,q.X,q.Y),
                    $"Missing timber obstruction at face {i} of deposit {node}");
            }
            Denied(node,"No open approach for this collector.");
            // Park a real worker inside each offered turning envelope.
            // The exact destination can overlap the idle collector itself,
            // which the collector's own route quote correctly excludes.
            bool Occupy(int x,int y)
            {
                int gap=map.Scale.Gap(mover.Kind,Hull.Worker);
                foreach(int distance in new[]{0,gap/2,gap-1})
                for(int angle=0;angle<(distance==0?1:16);angle++)
                {
                    int px=x+(int)Math.Round(distance*Math.Cos(Math.PI*angle/8));
                    int py=y+(int)Math.Round(distance*Math.Sin(Math.PI*angle/8));
                    if(!d.OpenProjectStand(Hull.Worker,px,py)) continue;
                    d.StageScaleActor(0,Hull.Worker,(px,py));
                    return new RidgeHarvestFacts(d.View(0),Mine(0)).Taken(mover,null,x,y);
                }
                return false;
            }
            int occupied=0;
            while(RidgeActions.HarvestQuote(new RidgeHarvestFacts(d.View(0),Mine(0)),mover,Mine(0),out var leg)=="")
                Require(++occupied<=RidgeSite.Faces && Occupy(leg.X,leg.Y),
                    $"Cannot occupy offered turn {(leg.X,leg.Y)} with collector at {(mover.X,mover.Y)}");
            Require(occupied>0,"Inland mine was already blocked");
            Denied(Mine(0),"No open approach for this collector.");
            Console.WriteLine($"PASS timber {node} and {occupied} occupied mine stands");
        }

        private enum CollectorRun { Sluice, Sifter, BlockedSifter }

        // Stage the opening worker near the deposits. Both receivers, every
        // collector, all extraction, travel and deliveries use regular orders.
        private static void HarvestBank(RidgeMap map,RidgeConfig cfg,int seat,CollectorRun run)
        {
            bool far=run!=CollectorRun.Sluice,blocked=run==CollectorRun.BlockedSifter;
            var collector=far ? Hull.Sifter : Hull.Sluice;
            var side=far ? Side.FarShore : Side.Custodians;
            var d=Scenario.Open(Arena.Ridge,seat==0 ? side : far ? Side.Custodians : Side.FarShore,
                side,cfg,false,map,freePlacement:true);
            int node=Mine(seat)+(far ? 1 : 0),raw=cfg.Load(far)+(far ? 2 : -1);
            var occupied=d.ResourceFixtureMap;
            var ore=occupied.Site(node);
            int sign=ore.X<Own(d,seat,Hull.Base).X ? -1 : 1;
            int worker=Own(d,seat,Hull.Worker).Id;
            var berth=occupied.PickupAt(node,SlotCount/2);
            Require(map.Active(cfg,node) && ore.Seat==seat && IsRare(ore.Type)==far &&
                RidgeConvoy.Fits(occupied,Hull.Worker,berth.X,berth.Y),
                $"{map.Code} deposit {node} has no open worker berth at {berth}");
            // The paired fields can be well outside each other's sight.
            // Survey both through the opening worker. The AI and each
            // later order must use the seat's real dated observations.
            int other=Mine(seat)+(far ? 0 : 1);
            d.StageReach(worker,occupied.PickupAt(other,SlotCount/2));
            Require(d.Apply(0,Ready) && d.Apply(1,Ready) && d.AllActiveSeatsReady &&
                d.View(seat).Observed(other),$"Collector readiness or survey of {other}");
            d.StageReach(worker,berth);
            d.Step();
            var sight=d.View(seat);
            Require(sight.Observed(node) && sight.Remaining[node]>0 &&
                sight.SurveyTick(other)>=0 && sight.Remaining[other]>0 &&
                sight.Layout.Site(node)==ore && sight.Layout.Site(other)==occupied.Site(other),
                $"Seat {seat} missing the live or retained survey for {node}/{other}");
            map=sight.Layout;
            DuelView V()=>d.View(seat);
            Contact A(int id)=>Actor(d,seat,id);
            Contact Packet(int id)=>ShelterPacket(d,seat).Units.Single(c=>c.Id==id);
            bool Refused(Maneuver action,int id,int x,int y=0)=>!d.Apply(seat,new Directive(action,id,x,y));
            int reach=cfg.Range(Hull.Heavy)+FrontierCampus.ReactionSeconds*cfg.Speed(far ? Hull.Thimble : Hull.Sluice,side);
            (int Gun,int X,int Y,int Range) Raid(int target,bool retreat=true)
            {
                var raid=d.HarvestRaid(target,retreat ? reach : 0);
                int gun=raid.Gun;
                var exposed=ShelterPacket(d,1-seat).Units.Single(c=>c.Id==target);
                Require(exposed.Cargo==0 && exposed.Detail.Partner==0 && exposed.Detail.Target==0 &&
                    exposed.Detail.Left==0 && exposed.Detail.Total==0 && exposed.Detail.Charge==0,
                    "Visible target disclosed private cargo, contact clock or recipient");
                Order(d,1-seat,Maneuver.Stance,gun,(int)FirePolicy.Hold);
                Order(d,1-seat,Maneuver.Attack,gun,target);
                d.Step();
                var v=V();
                Require(!v.Units.Any(c=>c.Id==target) && v.Events.Any(e=>e.Tick==d.Tick && e.Target==target && e.Lethal),
                    "The staged raid never resolved its lethal hit");
                return raid;
            }
            // Retain the staged escape. Searching again in the shooter's
            // fog can instead select a destination inside an unseen yard.
            void Withdraw((int Gun,int X,int Y,int Range) raid,bool beforeNext=false)
            {
                var (gun,x,y,range)=raid;
                var shooter=Actor(d,1-seat,gun);
                var roads=d.View(1-seat).Layout;
                Require(range>0 && RidgeConvoy.Fits(roads,Hull.Heavy,x,y) &&
                    RidgeConvoy.Clear(roads,Hull.Heavy,shooter.X,shooter.Y,x,y) &&
                    d.Apply(1-seat,new Directive(Maneuver.March,gun,x,y,flags:OrderFlags.Direct)),
                    $"No legal withdrawal for raider {gun} on {map.Code}");
                if(beforeNext)
                    Until(d,Duel.Rate*range*3/shooter.Speed,()=>d.PassageLocation(gun)==(x,y),
                        "Raider did not withdraw before replacement handoff");
            }
            int Place((int X,int Y) p)
            {
                var reason=RidgeSiting.Probe(V(),worker,Hull.Depot,p.X,p.Y);
                Require(reason.Length==0,$"Bank {seat} {side} collector depot {p} blocked {reason}");
                int before=V().Stock;
                Order(d,seat,Maneuver.PlaceDepot,worker,p.X,p.Y);
                Require(V().Stock==before-cfg.Price(Hull.Depot),"Depot escrow was not charged exactly once");
                bool Here(Contact c)=>c.Seat==seat && c.Kind==Hull.Depot && At(c,p) && c.BuildTicks==0;
                Until(d,1800,()=>V().Units.Any(Here),$"Depot at {p} never opened");
                return V().Units.Single(Here).Id;
            }
            RidgeSite Field(int id)
            {
                var seam=map.Site(id);
                var size=map.Scale.DryOre(seam.Type);
                return new RidgeSite(id,seat,Hull.Worker,seam.X,seam.Y,size.HalfX,size.HalfY,
                    scale:map.Scale);
            }
            // Sifters load head-on. Check the four cardinal stands before
            // either depot can obstruct a turn or change a release point.
            const int sifterFaces=4;
            if(blocked)
            {
                var field=Field(node);
                for(int face=0;face<sifterFaces;face++)
                {
                    var stand=RidgeConvoy.Door(field,Hull.Sifter,face);
                    Require(!RidgeConvoy.Fits(sight.Layout,Hull.Sifter,stand.X,stand.Y),
                        $"Expected a blocked Sifter face {face} before construction on {map.Code}");
                }
            }
            int launch=blocked ? Mine(seat) : node;
            // A clear door can still lead into an isolated pocket. Plan
            // both paid yards on the occupied survey, after adding the
            // proposed footprint. Require a real swept approach from a
            // mine face, independently of the collector route planner.
            (int X,int Y)? Approach(RidgeMap roads,RidgeSite yard,Hull kind,int source)
            {
                var field=Field(source);
                for(int i=0;i<(kind==Hull.Sifter?sifterFaces:RidgeSite.Faces);i++)
                {
                    var q=RidgeConvoy.Door(field,kind,i);
                    if(!RidgeConvoy.Fits(roads,kind,q.X,q.Y) || !roads.Visible(q.X,q.Y,field.X,field.Y)) continue;
                    for(int j=0;j<RidgeSite.ExitCount;j++)
                    {
                        var p=RidgeConvoy.Door(yard,kind,j);
                        if(RidgeConvoy.Fits(roads,kind,p.X,p.Y) && roads.Visible(p.X,p.Y,yard.X,yard.Y) &&
                            RidgeConvoy.Clear(roads,kind,p.X,p.Y,q.X,q.Y)) return q;
                    }
                }
                return null;
            }
            (int X,int Y) Yard(int across,bool second=false)
            {
                var v=V();
                var crew=A(worker);
                bool Possible((int X,int Y) p)
                {
                    if(RidgeSiting.Probe(v,worker,Hull.Depot,p.X,p.Y)!="") return false;
                    var yard=RidgeSiting.Site(v.Layout,0,seat,Hull.Depot,p.X,p.Y);
                    if(RidgeSiting.InUse(v,yard,worker)) return false;
                    var roads=v.Layout.WithSites(v.Layout.Structures.Append(yard).ToArray(),v.Layout.Supports);
                    var first=second ? new RidgeSite(v.Units.Single(c=>c.Kind==Hull.Depot && c.Seat==seat)) : yard;
                    if(!Approach(roads,first,collector,launch).HasValue) return false;
                    if((second || far) && !Approach(roads,yard,far ? Hull.Thimble : Hull.Sluice,node).HasValue)
                        return false;
                    return RidgeSiting.WorkFaces(v.Layout,yard).Any(f=>
                        RidgeConvoy.Plan(v.Layout,Hull.Worker,crew.X,crew.Y,f.X,f.Y)!=null);
                }
                foreach(int centre in second ? new[]{across,-across,0} : new[]{0})
                foreach(int dy in new[]{14500,-14500,17500,-17500,21000,-21000})
                foreach(int dx in new[]{0,4200,-4200,8800,-8800})
                {
                    var p=(X:ore.X+sign*(centre+dx),Y:ore.Y+dy);
                    if(Possible(p)) return p;
                }
                // Allow for neighboring full bays where the depot spans the beach.
                var size=v.Layout.Scale.Site(Hull.Depot);
                for(int row=0;row<=4;row++)
                foreach(int offset in new[]{0,1,-1,2,-2})
                {
                    var p=(X:ore.X+sign*(across+offset*(size.Width+2*Clearance)),
                        Y:ore.Y+22500+row*(size.Depth+2*Clearance));
                    if(Possible(p)) return p;
                }
                throw new InvalidOperationException(
                    $"No {(second ? "backup" : "first")} {run} yard on {map.Code} near deposit {node}");
            }
            var near=Yard(0);
            int depot=Place(near);
            int Train(int producer,Hull kind,int source=-1)
            {
                if(source>=0)
                {
                    var rally=Approach(V().Layout,new RidgeSite(A(producer)),kind,source)
                        ?? throw new InvalidOperationException($"No live collector frontage on {map.Code} at {source}");
                    Order(d,seat,Maneuver.Rally,producer,rally.X,rally.Y);
                }
                int previous=V().Stock;
                Order(d,seat,Maneuver.Train,producer,(int)kind);
                Require(V().Stock==previous-cfg.Price(kind),$"Unpaid {kind}");
                bool ReadyCrew(Contact c)=>c.Seat==seat && c.Kind==kind;
                Until(d,cfg.Duration(kind)+Duel.Rate,()=>V().Units.Any(ReadyCrew),$"No {kind} exit");
                var u=V().Units.Single(ReadyCrew);
                Order(d,seat,Maneuver.Stop,u.Id);
                Require(RidgeConvoy.Fits(V().Layout,kind,u.X,u.Y),$"{kind} spawned inside the depot");
                return u.Id;
            }
            if(blocked)
            {
                int alloyRig=Train(depot,Hull.Sifter,launch);
                var v=V();
                var before=SeatPacket(v);
                Require(v.SurveyTick(node)>=0 && v.Remaining[node]>0 &&
                    RidgeActions.HarvestReason(v,A(alloyRig),node)=="No open approach for this collector." &&
                    !d.Apply(seat,new Directive(Maneuver.Gather,alloyRig,node)) &&
                    before.SequenceEqual(SeatPacket(V())),
                    $"Sifter on {map.Code} expected an inaccessible rare face");
                Console.WriteLine($"PASS Sifter refused surveyed deposit {node} on {map.Code} without changing orders");
                CollectorChoice(d,alloyRig);
                return;
            }
            // Offset the backup from the first yard’s actual paid position.
            var spare=Yard(sign*(near.X-ore.X)+(far ? -16000 : 16000),true);
            int backup=Place(spare);
            int rig=Train(depot,collector,launch);
            if(seat==0 && !far)
            {
                var cut=(d.Recording??Scenario.Record(d)).Capture().Window(d.Tick,d.Tick);
                CollectorRefusals(cut,worker,rig);
                CollectorChoice(Scenario.Fork(cut,cut.EndTick),rig);
            }
            d.HarvestRemainder(node,raw);
            var start=Packet(rig);
            var report=V();
            int unseen=Enumerable.Range(0,map.DrySites).First(i=>
                map.CoastNode(i) && map.Active(cfg,i) && !report.KnownSeam(i));
            Require(!report.Observed(unseen) && report.Remaining[unseen]==-1 &&
                !report.Observed(map.DrySites) && report.Remaining[map.DrySites]==-1,"Coastal stock disclosed");
            var claims=new RidgeHarvestFacts(report,node);
            string offer=RidgeActions.HarvestQuote(claims,start,node,out var preview);
            Require(!RidgeActions.HarvestAccess(report,start,unseen) &&
                Refused(Maneuver.Gather,rig,unseen) && Refused(Maneuver.Gather,rig,map.DrySites) &&
                Refused(Maneuver.Gather,rig,node,1) && !d.Apply(1-seat,new Directive(Maneuver.Gather,rig,node)) &&
                Refused(Maneuver.Operate,rig,(int)FieldOp.Unload),$"Collector authority on bank {seat} {side}");
            Require(offer=="" && preview.Path!=null,$"{map.Code} {start.Kind} cannot approach deposit {node}: {offer}");
            Order(d,seat,Maneuver.Gather,rig,node);
            Require(preview.Face==d.HarvestSample(rig).Face && preview.Path!.SequenceEqual(d.OrderedNorth(rig)),
                "Industrial pickup departed from the authorized route preview");
            if(!far && seat==1)
            {
                // The east Sluice on the industrial draw took a 146 m detour
                // to the nominally nearest face despite a 14 m open approach.
                // Bound the real order by any unreserved, straight approach
                // in this unopposed opening, without rerunning the planner.
                var roads=report.Layout;
                var size=roads.Scale.DryOre(ore.Type);
                var seam=new RidgeSite(node,seat,Hull.Worker,ore.X,ore.Y,size.HalfX,size.HalfY,scale:roads.Scale);
                double direct=double.PositiveInfinity;
                for(int i=0;i<RidgeSite.Faces;i++)
                {
                    var q=RidgeConvoy.Door(seam,start.Kind,i);
                    if(claims.Taken(start,null,q.X,q.Y) || !roads.Visible(q.X,q.Y,ore.X,ore.Y) ||
                        !RidgeConvoy.Fits(roads,start.Kind,q.X,q.Y) ||
                        !RidgeConvoy.Clear(roads,start.Kind,start.X,start.Y,q.X,q.Y,start.Heading)) continue;
                    double dx=q.X-start.X,dy=q.Y-start.Y;
                    direct=Math.Min(direct,Math.Sqrt(dx*dx+dy*dy));
                }
                double traveled=0,x=start.X,y=start.Y;
                var routePoints=d.OrderedNorth(rig);
                foreach(var q in routePoints)
                {
                    double dx=q.X-x,dy=q.Y-y;
                    traveled+=Math.Sqrt(dx*dx+dy*dy);
                    x=q.X;y=q.Y;
                }
                Require(routePoints.Length>0 && double.IsFinite(direct) && traveled<=direct,
                    $"Sluice ordered {traveled:F0} mm with a {direct:F0} mm direct approach");
            }
            Until(d,2400,()=>d.HarvestSample(rig).WorkTicks>0,$"{side} rig did not reach seam {node}");
            var quote=Packet(rig);
            Require(quote.WorkTicks==cfg.GatherTicks-1 && quote.Detail.Total==cfg.GatherTicks &&
                !At(quote,(start.X,start.Y)) && V().Remaining[node]==raw && quote.Cargo==0,"Premature debit");
            Order(d,seat,Maneuver.Stop,rig);
            Advance(d,cfg.GatherTicks);
            Require(V().Remaining[node]==raw && A(rig).Cargo==0 && A(rig).WorkTicks==0,"Stopped scoop took ore");
            Order(d,seat,Maneuver.Gather,rig,node);
            Until(d,90,()=>d.HarvestSample(rig).WorkTicks==1,"No final scoop tick");
            Order(d,seat,Maneuver.Gather,rig,node);
            Require(A(rig).WorkTicks==1 && V().Remaining[node]==raw,"Repeat gather changed a quote");
            d.Step();
            int first=Math.Min(raw,cfg.Load(far));
            var load=Packet(rig);
            Require(load.Cargo==first && load.CargoKind==(far ? 1 : 0) && d.HarvestSample(rig).Source==node &&
                V().Remaining[node]==raw-first && V().DeliveredRare==0 && V().Delivered==0,
                "Raw load changed kind, source, amount or credited remotely");
            int rider=rig;
            if(far)
            {
                rider=Train(depot,Hull.Thimble);
                const int transfer=(int)FieldOp.Transfer;
                Require(Refused(Maneuver.Operate,rig,(int)FieldOp.Unload) &&
                    Refused(Maneuver.Operate,rig,transfer,worker) &&
                    Refused(Maneuver.Operate,rig,transfer,Own(d,1-seat,Hull.Worker).Id) &&
                    RidgeActions.HarvestNeed(V(),A(rig),FieldOp.Transfer,rider)=="","Wrong transfer target rules");
                Order(d,seat,Maneuver.Operate,rig,transfer,rider);
                Require(A(rider).State==Work.Move && A(rig).Detail.Partner==rider && A(rider).Detail.Partner==rig &&
                    A(rider).Cargo==0 && Refused(Maneuver.Operate,rig,transfer,rider),"Duplicate or remote handoff");
                Until(d,1800,()=>d.HarvestSample(rig).Left==1,"Waiting Thimble never reached bin");
                var rear=RidgeConvoy.Door(new RidgeSite(A(rig)),Hull.Thimble,d.HarvestSample(rider).Face);
                var receiving=Packet(rider);
                int delta=Math.Abs(A(rig).Heading-receiving.Heading);
                Require(d.HarvestSample(rider).Face==3 && Math.Min(delta,3600-delta)<=1,
                    $"Bay alignment {A(rig).Heading} / {receiving.Heading} face {d.HarvestSample(rider).Face}");
                Require(At(receiving,rear) && receiving.Detail.Left==1 && receiving.Detail.Partner==rig &&
                    receiving.Detail.Mode==FieldOp.Transfer && receiving.Cargo==0 && Packet(rig).Cargo==first,
                    "Thimble received material before physical handoff");
                Order(d,seat,Maneuver.Stop,rider);
                Advance(d,2);
                Require(A(rig).Detail.Mode==FieldOp.None && A(rider).Detail.Partner==0 &&
                    A(rig).Cargo==first && A(rider).Cargo==0,"Interrupted transfer lost or duplicated load");
                Order(d,seat,Maneuver.Operate,rig,transfer,rider);
                Until(d,90,()=>d.HarvestSample(rig).Left==1,"Handoff could not restart");
                var raider=Raid(rider);
                Require(A(rig).Cargo==first && A(rig).Detail.Partner==0 && A(rig).Detail.Left==0 &&
                    A(rig).Crew.Credits==0 && Refused(Maneuver.Operate,rig,transfer,rider),
                    "Killed Thimble took material or awarded service at handoff");
                Withdraw(raider,true);
                rider=Train(depot,Hull.Thimble);
                Order(d,seat,Maneuver.Operate,rig,transfer,rider);
                Until(d,1800,()=>d.HarvestSample(rider).Cargo!=0,"Replacement Thimble could not collect");
                Require(A(rig).Cargo==0 && A(rider).Cargo==first && A(rider).CargoKind==1 &&
                    Packet(rig).Detail.Charge==d.Tick && d.HarvestSample(rider).Source==node &&
                    V().DeliveredRare==0,"Transfer minted, lost or refined material");
            }
            else
            {
                Require(load.Detail.Charge==d.Tick,"Sluice did not mark its committed scoop");
                Order(d,seat,Maneuver.Stop,rig);
                Advance(d,Duel.Rate);
                Require(A(rig).Cargo==first && A(rig).State==Work.Idle && V().Delivered==0 &&
                    RidgeActions.HarvestNeed(V(),A(rig),FieldOp.Unload,0)=="","Held load was lost");
                Order(d,seat,Maneuver.Operate,rig,(int)FieldOp.Unload);
            }

            int stock=V().Stock,premium=V().Rare;
            // The working face determines the nearer depot. Destroy the
            // assigned receiver, and require the other actual paid building.
            int receiver=d.HarvestSample(rider).Receiver;
            Require(A(rider).State==Work.Return && (receiver==depot || receiver==backup),"Wrong original receiver");
            if(receiver==backup) (backup,depot)=(depot,backup);
            var route=A(rider);
            Require((route.TargetX,route.TargetY)==RidgeConvoy.Door(new RidgeSite(A(depot)),route.Kind,
                d.HarvestSample(rider).Face),"Carrier not aimed at the assigned door");
            var attacker=Raid(depot);
            Require(Packet(rider).Cargo==first && (d.HarvestSample(rider).Receiver==backup ||
                    d.HarvestSample(rider).Receiver<0 && A(rider).Standby==Standby.NoLane) &&
                V().Stock==stock && V().Rare==premium,"Destroyed receiver settled or duplicated a load");
            Withdraw(attacker);
            Until(d,1800,()=>d.HarvestSample(rider).Receiver==backup,"No route to the surviving paid depot");
            Require(Packet(rider).Cargo==first && V().Stock==stock && V().Rare==premium,
                "Rerouting credited or discarded the undelivered load");
            Until(d,2400,()=>d.HarvestSample(rider).Cargo==0,"No delivery to backup");
            Require(Enumerable.Range(0,RidgeSite.Faces).Any(i=>At(A(rider),
                RidgeConvoy.Door(new RidgeSite(A(backup)),A(rider).Kind,i))),"Credit away from receiver");
            if(far)
            {
                Require(A(rig).Cargo==raw-first && A(rig).Detail.Partner==rider && V().DeliveredRare==first*125/100,
                    "Standing Sifter did not prepare the second load");
                Until(d,3600,()=>d.HarvestCredits(rider)==2,"Last partial load never reached depot");
            }
            Advance(d,Duel.Rate);
            int credit=raw*125/100,fraction=raw*125%100;
            var end=V();
            Require(A(rig).State==Work.Idle && A(rig).Detail.Partner==0 && A(rider).Cargo==0 &&
                A(rider).Crew.Lineage==rider && A(rider).Crew.Credits==(far ? 2 : 1) &&
                A(rig).Crew.Lineage==rig && A(rig).Crew.Credits==(far ? 2 : 1) &&
                end.Stock==stock+(far ? 0 : credit) && end.Rare==premium+(far ? credit : 0) &&
                (far ? end.RareFraction : end.AlloyFraction)==fraction &&
                (far ? end.DeliveredRare : end.Delivered)==credit && (far || A(rider).Detail.Charge==0) &&
                Refused(Maneuver.Operate,rider,(int)FieldOp.Unload),"Final fractional receipt or release");
            if(far)
            {
                // The same named surveyor can hold a standing haul without a
                // Sifter. Its certified point must survive both deliveries.
                int alloy=node-1,amount=cfg.Load(false)+1;
                d.HarvestRemainder(alloy,amount);
                Order(d,seat,Maneuver.Operate,rider,(int)FieldOp.Survey);
                Require(Refused(Maneuver.Gather,rider,alloy),"A working surveyor was reassigned");
                Until(d,900,()=>A(rider).Detail.Deployed,"Survey never completed");
                var survey=A(rider);
                Order(d,seat,Maneuver.Gather,rider,alloy);
                Until(d,6500,()=>d.HarvestCredits(rider)==survey.Crew.Credits+2,"Standing Thimble haul stalled");
                var after=Packet(rider);
                Require(after.Detail.Deployed && (after.Detail.SurveyX,after.Detail.SurveyY)==(survey.X,survey.Y) &&
                    after.Crew.Lineage==survey.Crew.Lineage && after.Crew.Credits==survey.Crew.Credits+2 &&
                    after.Cargo==0 && after.State==Work.Idle && V().Delivered==amount*125/100 && V().DeliveredRare==credit &&
                    V().AlloyFraction==amount*125%100,"Standing haul lost survey, qualification or material");
            }
            else
            {
                // The carrier would unload this tick. Casualties resolve first.
                int rare=node+1;
                d.HarvestRemainder(rare,2);
                Order(d,seat,Maneuver.Gather,rig,rare);
                Until(d,4200,()=>d.HarvestSample(rig).Cargo==2 && d.HarvestArrival(rig),
                    "Loaded Sluice never reached the last delivery step");
                var atDoor=d.HarvestAtDoor(rig);
                Raid(rig,retreat:false);
                Require(atDoor(),"Sluice was killed away from the delivery face");
                Advance(d,Duel.Rate);
                Require(V().DeliveredRare==0 && V().Rare==premium,"Lethal arrival credited the cargo");
            }
            Console.WriteLine($"PASS bank {seat} {side} paid collectors, interrupted scoop and delivery, {raw} raw, {credit}.{fraction:00} refined");
        }
    }
}
