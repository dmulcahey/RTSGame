#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using static Crossing.RidgeLayout;

namespace Crossing
{
    public sealed partial class Duel
    {
        // Stage existing sites and returning loads. The normal receiving face,
        // stock ledger, study, sight and service code still resolve the work.
        internal int FieldDepot(int seat, bool forward)
        {
            using var edit = new Scenario.Edit(this);
            if (!forward) return ExtraWorks(seat);
            int pad=seat*3+1;
            var depot=RidgeAdd(seat,Hull.Depot,layout.Pad(pad));
            depot.Pad=pad;
            return depot.Id;
        }

        internal void FieldDelivery(int seat,int depot,bool mineral,int amount)
        {
            using var edit = new Scenario.Edit(this);
            var carrier=units.First(c=>c.Seat==seat && c.Kind==Hull.Worker && c.Cargo==0);
            int node=mineral ? Mine(seat)+1 : HomeNode(homePads[seat]);
            while (amount>0)
            {
                int load=Math.Min(Config.Load(mineral),amount);
                var receiver=Find(depot)!;
                var point=layout.FreePlacement
                    ? SiteOf(receiver).WorkFrontage(CurrentPassages)
                        .First(p=>CurrentPassages.Visible(p.X,p.Y,receiver.MapX,receiver.MapY))
                    : layout.DeliveryAt(receiver.Pad,2,mineral);
                carrier.X=point.X; carrier.Y=point.Y;
                RidgeStop(carrier);
                carrier.NodeId=carrier.LoadNode=node;
                carrier.Cargo=load;
                carrier.CargoKind=mineral ? 1 : 0;
                carrier.Slot=2;
                carrier.State=Work.Return;
                carrier.Returning=true;
                carrier.Receiver=depot;
                if(layout.FreePlacement)
                {
                    carrier.DeliveryX=point.X;carrier.DeliveryY=point.Y;
                    carrier.DropOnly=true;
                }
                RidgeWork(carrier);
                if (load<=0 || carrier.Cargo!=0) throw new Exception("Staged receipt failed");
                RidgeStop(carrier);
                ReleaseTask(carrier);
                amount-=load;
            }
        }

        internal void FieldPickup(int worker,int node)
        {
            using var edit = new Scenario.Edit(this);
            var u=Find(worker)!;
            // Stage at an available working face. The centre berth may be
            // blocked or reserved. The live order must still claim the lane.
            int slot=RidgeLane(u,node);
            if(slot<0) throw new InvalidOperationException($"No pickup for worker {worker} at seam {node}");
            var p=layout.PickupAt(node,slot);
            u.X=p.X; u.Y=p.Y;
            RidgeStop(u);
        }

        internal (int X,int Y) FieldFrontage(int depot)
        {
            var site=SiteOf(Find(depot)!);
            return site.WorkFrontage(CurrentPassages)
                .First(p=>OpenProjectStand(Hull.Worker,p.X,p.Y) && CurrentPassages.FireLine(p.X,p.Y,site.X,site.Y));
        }

        // A depot can sit beside a bluff or the map edge. Sample the
        // surrounding band at survey pitch, independently of the sight ray.
        private static IEnumerable<(int X,int Y)> FieldStations(int x,int y,int inner,int outer)
        {
            for(int radius=inner;radius<=outer;radius+=RidgeMap.ReliefPitch)
            for(int along=-radius;along<radius;along+=RidgeMap.ReliefPitch)
            {
                yield return (x+radius,y+along);
                yield return (x-radius,y-along);
                yield return (x-along,y+radius);
                yield return (x+along,y-radius);
            }
        }

        // Keep the sight boundary 1 mm beyond an unfitted scout. Neither
        // elevation nor another observer may reveal this worker early.
        internal int FieldScoutWitness(int seat,int depot)
        {
            var site=Find(depot)!;
            int range=Config.Sight(Hull.Scout);
            var axes=new[]{(1,0),(-1,0),(0,1),(0,-1)};
            foreach(var (x,y) in FieldStations(site.MapX,site.MapY,2*range,3*range))
            {
                if(!OpenProjectStand(Hull.Scout,x,y)) continue;
                foreach(var (sx,sy) in axes)
                {
                    int tx=x+sx*(range+1), ty=y+sy*(range+1);
                    if(RidgeSpan(site.MapX,site.MapY,tx,ty)<SquaredReach(2*range) ||
                        !OpenProjectStand(Hull.Worker,tx,ty) || !CurrentPassages.FireLine(x,y,tx,ty) ||
                        RidgeTactics.Elevated(Config,CurrentPassages,x,y,tx,ty,range)>range ||
                        CurrentPassages.Overhead(tx,ty)!=RidgeMap.Canopy.Open || RidgeVisible(seat,tx,ty)) continue;
                    StageLandmarkActor(seat,Hull.Scout,x,y);
                    return StageLandmarkActor(1-seat,Hull.Worker,tx,ty);
                }
            }
            throw new InvalidOperationException($"No clear scout witness for seat {seat}");
        }

        // A rival can see a physical wall before the centre. Survey the
        // replacement primary together with a truly one-way observation line.
        internal (int Depot,int X,int Y) FieldRelay(int seat,int builder)
        {
            var v=View(seat);
            var home=v.Units.First(c=>c.Seat==seat && c.Kind==Hull.Base);
            int normal=Config.Sight(Hull.Depot), linked=normal*(100+Config.NetworkPercent)/100;
            foreach(var (x,y) in FieldStations(home.X,home.Y,2*normal,6*normal))
            {
                var site=RidgeSiting.Site(layout,0,seat,Hull.Depot,x,y,bank:BankOf(seat));
                if(!CurrentPassages.Fits(site) || RidgeSiting.Probe(v,builder,Hull.Depot,x,y)!="" ||
                    SiteVisible(1-seat,site,default) ||
                    units.Exists(u=>u.Health>0 && OnFootprint(layout,site,sides[u.Seat],u.Kind,u.MapX,u.MapY,u.Heading,u.FaceX,u.FaceY))) continue;
                // Use the narrow face. The worker must remain beyond sight
                // of the actual wall even when looking downhill.
                foreach(int dir in new[]{-1,1})
                {
                    int ty=y+dir*linked,wall=y+dir*site.HalfY;
                    if(!OpenProjectStand(Hull.Worker,x,ty) || !CurrentPassages.FireLine(x,y,x,ty) ||
                        CurrentPassages.Overhead(x,ty)!=RidgeMap.Canopy.Open || RidgeVisible(seat,x,ty) ||
                        RidgeTactics.Elevated(Config,CurrentPassages,x,y,x,ty,normal)>=linked ||
                        RidgeTactics.Elevated(Config,CurrentPassages,x,ty,x,wall,Config.Sight(Hull.Worker))>=linked-site.HalfY) continue;
                    return (StageLandmarkActor(seat,Hull.Depot,x,y),x,ty);
                }
            }
            throw new InvalidOperationException($"No clear network witness for seat {seat}");
        }
    }

    public static partial class DuelChecks
    {
        private static void FieldProjectChecks()
        {
            var cfg=Preset((GridField("fog"),1),(GridField("startAlloy"),2000),
                (GridField("startRare"),500),(GridField("worksSeat"),30),(GridField("doctrine.ticks"),30),
                (GridField("doctrine.requiredAlloy"),10),(GridField("doctrine.requiredRare"),5),
                (GridField("fit.ticks"),30),(GridField("fit.alloy"),100),(GridField("fit.rare"),10),
                (GridField("fit.requiredAlloy"),20),(GridField("fit.requiredRare"),10),
                (GridField("network.ticks"),60),(GridField("network.alloy"),200),(GridField("network.rare"),20),
                (GridField("network.requiredAlloy"),30),(GridField("network.requiredRare"),15),
                (GridField("repairTicks"),30),(GridField("toolsPercent"),25),
                (GridField("opticsPercent"),25),(GridField("networkPercent"),25));
            var map=RidgeMap.Generate(68231);
            for (int seat=0;seat<RidgeCapacity.PairedSeats;seat++)
            {
                // Stage completed buildings on surveyed lots. Support, delivery
                // credit, research and service still use ordinary game rules.
                int Depot(Duel game)
                {
                    int builder=Own(game,seat,Hull.Worker).Id;
                    var p=LotPoint(game,seat,builder,Hull.Depot,seat==0?1:-1);
                    return game.StageLandmarkActor(seat,Hull.Depot,p.X,p.Y);
                }
                (Duel Game,int Lab) Start()
                {
                    var game=Scenario.Open(Arena.Ridge,Side.FarShore,Side.Custodians,cfg,false,map);
                    Require(game.Apply(0,Ready) && game.Apply(1,Ready) && game.BothReady,"Field readiness");
                    Order(game,seat,Maneuver.Found,0,(int)WorksAction.Commission);
                    Advance(game,cfg.WorksSeat);
                    Require(game.View(seat).HomeWorks.Online,"Field supply not commissioned");
                    return (game,Depot(game));
                }
                var (d,lab)=Start();
                int branch=seat+1;
                DuelView V() => d.View(seat);
                bool Study(int project) => d.Apply(seat,new Directive(Maneuver.Research,lab,project));
                void Supply(int alloy,int rare)
                {
                    d.FieldDelivery(seat,lab,false,alloy);
                    d.FieldDelivery(seat,lab,true,rare);
                }
                var (uncommitted,paid)=Start();
                Depot(uncommitted);
                var empty=uncommitted.View(seat);
                uncommitted.FieldDelivery(seat,paid,false,30);
                uncommitted.FieldDelivery(seat,paid,true,15);
                var supplied=uncommitted.View(seat);
                // A live Custodian rack adds raw alloy to each worker return.
                int receipts=30+empty.HomeWorks.Rack-supplied.HomeWorks.Rack;
                Require(supplied.NetworkReady && supplied.Delivered==receipts && supplied.DeliveredRare==15 &&
                    supplied.Stock==empty.Stock+receipts && supplied.Rare==empty.Rare+15,
                    "Uncommitted doctrine control lacked paid deliveries or a partner");
                foreach(int project in new[]{4,5,6})
                    Require(!uncommitted.Apply(seat,new Directive(Maneuver.Research,paid,project)),
                        "Completed sites and deliveries bypassed permanent doctrine");
                Supply(10,5);
                Require(!Study(4) && !Study(5) && !Study(6) && Study(branch),"Field prerequisites");
                Advance(d,30);
                Require(V().Doctrine==branch && !Study(3-branch) && !Study(4),"Doctrine and delivery gate");
                Supply(10,4);
                Require(!Study(4),"Fit accepted insufficient rare delivery");
                Supply(0,1);
                int witness=d.FieldScoutWitness(seat,lab);
                bool Seen() => V().Units.Any(c=>c.Id==witness);
                var before=V();
                Require(!Seen() && !d.Apply(1-seat,new Directive(Maneuver.Research,lab,4)) &&
                    Study(4) && !Study(5) && !V().Siege && V().Fit==0,"Optics bypass or private study");
                Advance(d,30);
                Require(V().Fit==4 && Seen() && !Study(4) && V().Stock==before.Stock-100 &&
                    V().Rare==before.Rare-10 && d.View(1-seat).Fit==0,"Paid scout range or visibility");
                var optics=V();
                Require(Study(5) && V().StudyPaidAlloy==100 && V().StudyPaidRare==10,"Missing Tools quote");
                Advance(d,29);
                var cancel=new Directive(Maneuver.CancelResearch,lab);
                Require(V().Fit==4 && Seen() && d.Apply(seat,cancel) && !d.Apply(seat,cancel) &&
                    V().Stock==optics.Stock && V().Rare==optics.Rare && Study(5),"Fit cancellation/refund");
                Advance(d,30);
                Require(V().Fit==5 && !Seen() && V().Doctrine==branch && !Study(3-branch) &&
                    V().Stock==optics.Stock-100 && V().Rare==optics.Rare-10,"Replacement cost or stale Optics");
                int worker=Own(d,seat,Hull.Worker).Id;
                int node=HomeNode(V().HomePad);
                d.FieldPickup(worker,node);
                Order(d,seat,Maneuver.Gather,worker,node);
                int rate=100+cfg.ToolsPercent;
                int faster=(cfg.GatherTicks*100+rate/2)/rate;
                d.Step();
                var quote=Actor(d,seat,worker);
                Require(quote.NodeId==node && quote.WorkTicks==faster-1 && quote.Cargo==0,
                    $"Seat {seat} Tools pickup at {quote.X},{quote.Y} bound for {quote.TargetX},{quote.TargetY}, " +
                    $"expected {faster-1} ticks, got {quote.WorkTicks} with cargo {quote.Cargo}");
                Advance(d,faster-2);
                Require(Actor(d,seat,worker).WorkTicks==1 && Actor(d,seat,worker).Cargo==0,
                    "Tools did not quote the expected extraction time");
                d.Step();
                Require(Actor(d,seat,worker).Cargo>0,"Tools did not complete a real pickup");
                Order(d,seat,Maneuver.Stop,worker);

                int partner=Depot(d);
                Require(V().NetworkReady && !Study(6),"Network ignored delivered requirements");
                Supply(10,5);
                d.StrikeSite(partner);
                d.Step();
                Require(!V().NetworkReady && !Study(6),"Single depot started network");
                partner=Depot(d);
                void Stage(int expected)
                {
                    var snapshot=ShelterPacket(d,seat);
                    var depots=snapshot.Units.Where(c=>c.Seat==seat && c.Kind==Hull.Depot).ToArray();
                    Require(depots.Length>0 && depots.All(c=>c.FieldStage==expected),
                        $"Network stage {expected} mismatch at seat {seat}, tick {d.Tick}");
                    var site=depots.FirstOrDefault(c=>c.Id==lab)??depots[0];
                    var observer=Actor(d,1-seat,witness);
                    d.SetObserverFixture(witness,d.FieldFrontage(site.Id));
                    var other=ShelterPacket(d,1-seat);
                    var visible=other.Units.Single(c=>c.Id==site.Id);
                    Require(visible.FieldStage==expected && other.Research==0 && other.ResearchTicks==0 &&
                        other.StudyPaidAlloy==0 && other.StudyPaidRare==0 && !other.NetworkBuilt &&
                        visible.PaidAlloy==0 && visible.PaidRare==0 && visible.WorkTicks==0,
                        "Observed works lacked a public phase or exposed private terms");
                    d.SetObserverFixture(witness,(observer.X,observer.Y));
                    Require(!ShelterPacket(d,1-seat).Units.Any(c=>c.Id==site.Id),
                        $"Report followed a depot outside sight at seat {seat}, stage {expected}, tick {d.Tick}");
                }
                Stage(0);
                var funded=V();
                Require(!funded.NetworkBuilt && !funded.NetworkActive && Study(6) && !Study(6) &&
                    V().Stock==funded.Stock-200 && V().Rare==funded.Rare-20,"Network charge/automatic unlock");
                Stage(1);
                Advance(d,59);
                d.StrikeSite(lab);
                d.Step();
                Require(V().Research==0 && !V().NetworkBuilt && !d.Apply(seat,cancel) &&
                    V().Stock==funded.Stock-200 && V().Rare==funded.Rare-20,"Lost primary paid out or completed");
                Stage(0);
                (int Depot,int X,int Y) relay=seat==0 ? d.FieldRelay(seat,worker) : (Depot(d),0,0);
                lab=relay.Depot;
                Require(Study(6),"Replacement primary cannot commission network");
                Advance(d,7);
                var started=V();
                d.StrikeSite(partner);
                Advance(d,4);
                Require(V().Research==6 && V().ResearchTicks==started.ResearchTicks &&
                    !V().NetworkReady && !V().NetworkBuilt,"Partner loss did not suspend work");
                Stage(2);
                partner=Depot(d);
                int spot=seat==0 ? d.StageLandmarkActor(1-seat,Hull.Worker,relay.X,relay.Y) : 0;
                Advance(d,started.ResearchTicks-1);
                Require(V().ResearchTicks==1 && !V().NetworkActive && V().Units.All(c=>c.Id!=spot),
                    "Partner replacement reset paid work or granted early sight");
                Stage(1);
                d.Step();
                var active=V();
                Require(active.NetworkBuilt && active.NetworkActive && active.Research==0 && !Study(6) &&
                    active.Stock==started.Stock && active.Rare==started.Rare && active.Fit==5 &&
                    !d.View(1-seat).NetworkBuilt,"Network repaid, leaked or failed to activate");
                Stage(3);
                if (seat==0)
                    Require(RidgeAdvance.Sight(active,Hull.Depot)>cfg.Sight(Hull.Depot) &&
                        active.Units.Any(c=>c.Id==spot),
                        "Far Shore network did not extend depot sight");
                else
                {
                    int mechanic=active.Units.First(c=>c.Seat==seat && c.Kind==Hull.Worker && c.Cargo==0).Id;
                    d.DamagePost(lab,Actor(d,seat,lab).Health-3*cfg.RepairAmount);
                    d.SetObserverFixture(mechanic,d.FieldFrontage(lab));
                    int health=Actor(d,seat,lab).Health;
                    Order(d,seat,Maneuver.Repair,mechanic,lab);
                    Advance(d,23);
                    Require(Actor(d,seat,lab).Health==health && V().Stock==active.Stock,"Early network patch");
                    d.Step();
                    Require(Actor(d,seat,lab).Health==health+cfg.RepairAmount &&
                        V().Stock==active.Stock-cfg.RepairCost,"CU network did not accelerate paid service");
                    Order(d,seat,Maneuver.Stop,mechanic);
                }
                d.StrikeSite(partner);
                d.Step();
                Require(V().NetworkBuilt && !V().NetworkActive && V().Units.All(c=>c.Id!=spot) &&
                    RidgeAdvance.Sight(V(),Hull.Depot)==cfg.Sight(Hull.Depot),
                    "Network persisted through territorial loss");
                Stage(4);
                var offline=V();
                Depot(d);
                d.Step();
                Require(V().NetworkActive && !Study(6) && V().Stock==offline.Stock && V().Rare==offline.Rare,
                    "Recovery charged a second fee");
                Stage(3);
            }
            Console.WriteLine("PASS both field fits, quoted cancellation, physical sight and gathering, " +
                "network losses, suspension, reactivation and faction service");
        }
    }
}
