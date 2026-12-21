#nullable enable
using System;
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
                var point=layout.DeliveryAt(Find(depot)!.Pad,2,mineral);
                carrier.X=point.X; carrier.Y=point.Y;
                RidgeStop(carrier);
                carrier.NodeId=carrier.LoadNode=node;
                carrier.Cargo=load;
                carrier.CargoKind=mineral ? 1 : 0;
                carrier.Slot=2;
                carrier.State=Work.Return;
                carrier.Returning=true;
                carrier.Receiver=depot;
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
            var p=layout.PickupAt(node,2);
            u.X=p.X; u.Y=p.Y;
            RidgeStop(u);
        }

        internal int FieldWitness(int seat)
        {
            using var edit = new Scenario.Edit(this);
            var p=layout.Pad(Yard(seat));
            int dir=seat==0?-1:1;
            int original=p.X+dir*(Config.Sight(Hull.Depot)+1);
            int x=p.X+dir*22000;
            Console.WriteLine($"Network witness {p.X}->{original} grade {RidgeTactics.Ground(original)-RidgeTactics.Ground(p.X)}mm returnsight {RidgeTactics.Downhill(Config,original,p.X,Config.Sight(Hull.Worker))} shift {x}");
            if(!layout.FireLine(p.X,p.Y,x,p.Y) || RidgeTactics.Downhill(Config,x,p.X,Config.Sight(Hull.Worker))>=22000)
                throw new Exception("Network witness has a reciprocal observer");
            if (layout.Blocked(x,p.Y) || !layout.Visible(p.X,p.Y,x,p.Y) || RidgeVisible(seat,x,p.Y))
                throw new Exception("Need a clear, unobserved point beyond normal depot sight");
            return RidgeAdd(1-seat,Hull.Worker,(x,p.Y)).Id;
        }
    }

    public static partial class DuelChecks
    {
        private static void FieldProjectChecks()
        {
            var cfg=Preset((GridField("fog"),1),(GridField("startAlloy"),2000),
                (GridField("startRare"),500),(GridField("doctrine.ticks"),30),
                (GridField("doctrine.requiredAlloy"),10),(GridField("doctrine.requiredRare"),5),
                (GridField("fit.ticks"),30),(GridField("fit.alloy"),100),(GridField("fit.rare"),10),
                (GridField("fit.requiredAlloy"),20),(GridField("fit.requiredRare"),10),
                (GridField("network.ticks"),60),(GridField("network.alloy"),200),(GridField("network.rare"),20),
                (GridField("network.requiredAlloy"),30),(GridField("network.requiredRare"),15),
                (GridField("repairTicks"),30),(GridField("toolsPercent"),25),
                (GridField("opticsPercent"),25),(GridField("networkPercent"),25));
            for (int seat=0;seat<RidgeCapacity.PairedSeats;seat++)
            {
                var d=Match(cfg);
                int branch=seat+1, sign=seat==0 ? -1 : 1;
                bool front=seat==1;
                int lab=d.FieldDepot(seat,front);
                DuelView V() => d.View(seat);
                bool Study(int project) => d.Apply(seat,new Directive(Maneuver.Research,lab,project));
                void Supply(int alloy,int rare)
                {
                    d.FieldDelivery(seat,lab,false,alloy);
                    d.FieldDelivery(seat,lab,true,rare);
                }
                var uncommitted=Match(cfg);
                int paid=uncommitted.FieldDepot(seat,front);
                uncommitted.FieldDepot(seat,!front);
                uncommitted.FieldDelivery(seat,paid,false,30);
                uncommitted.FieldDelivery(seat,paid,true,15);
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
                d.SpanFixture(seat,Hull.Scout,0,sign*13000);
                int witness=d.SpanFixture(1-seat,Hull.Worker,0,-sign*13001);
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
                int faster=(cfg.GatherTicks*100+62)/125;
                Advance(d,faster-1);
                Require(Actor(d,seat,worker).WorkTicks==1 && Actor(d,seat,worker).Cargo==0,
                    "Tools did not quote the expected extraction time");
                d.Step();
                Require(Actor(d,seat,worker).Cargo>0,"Tools did not complete a real pickup");
                Order(d,seat,Maneuver.Stop,worker);

                int partner=d.FieldDepot(seat,!front);
                Require(V().NetworkReady && !Study(6),"Network ignored delivered requirements");
                Supply(10,5);
                d.StrikeSite(partner);
                d.Step();
                Require(!V().NetworkReady && !Study(6),"Single depot started network");
                partner=d.FieldDepot(seat,!front);
                void Stage(int expected)
                {
                    var snapshot=ShelterPacket(d,seat);
                    var depots=snapshot.Units.Where(c=>c.Seat==seat && c.Kind==Hull.Depot).ToArray();
                    Require(depots.Length>0 && depots.All(c=>c.FieldStage==expected),
                        $"Network stage {expected} mismatch at seat {seat}, tick {d.Tick}");
                    var site=depots.FirstOrDefault(c=>c.Id==lab)??depots[0];
                    var observer=Actor(d,1-seat,witness);
                    d.SetObserverFixture(witness,V().Layout.ExitAt(site.Pad,0));
                    var other=ShelterPacket(d,1-seat);
                    var visible=other.Units.Single(c=>c.Id==site.Id);
                    Require(visible.FieldStage==expected && other.Research==0 && other.ResearchTicks==0 &&
                        other.StudyPaidAlloy==0 && other.StudyPaidRare==0 && !other.NetworkBuilt &&
                        visible.PaidAlloy==0 && visible.PaidRare==0 && visible.WorkTicks==0,
                        "Observed works lacked a public phase or exposed private terms");
                    d.SetObserverFixture(witness,(observer.X,observer.Y));
                    Require(!ShelterPacket(d,1-seat).Units.Any(c=>c.Id==site.Id),
                        "Report followed a depot outside sight");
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
                lab=d.FieldDepot(seat,front);
                Require(Study(6),"Replacement primary cannot commission network");
                Advance(d,7);
                var started=V();
                d.StrikeSite(partner);
                Advance(d,4);
                Require(V().Research==6 && V().ResearchTicks==started.ResearchTicks &&
                    !V().NetworkReady && !V().NetworkBuilt,"Partner loss did not suspend work");
                Stage(2);
                partner=d.FieldDepot(seat,!front);
                int spot=seat==0 ? d.FieldWitness(seat) : 0;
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
                    d.PatchSite(mechanic,lab);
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
                d.FieldDepot(seat,!front);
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
