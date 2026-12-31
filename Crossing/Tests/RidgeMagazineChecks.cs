#nullable enable
using System;
using System.Linq;

namespace Crossing
{
    public sealed partial class Duel
    {
        // Only the initial positions and an already exhausted magazine are
        // staged. Service must use real routes, orders and paid producer work.
        internal void StageCourier(int id,int recipient)
        {
            var worker=Find(id)!;
            var gun=Find(recipient)!;
            var hq=units.First(u=>u.Seat==worker.Seat && u.Kind==Hull.Base);
            var points=SiteOf(hq).WorkFrontage(CurrentPassages)
                .Where(p=>RidgeOpen(worker,p.X,p.Y) &&
                    RidgeConvoy.Clear(CurrentPassages,Hull.Worker,p.X,p.Y,gun.MapX,gun.MapY) &&
                    CurrentPassages.Visible(p.X,p.Y,hq.MapX,hq.MapY))
                .OrderBy(p=>Distance2(gun,p.X,p.Y));
            foreach(var p in points)
            {
                SetObserverFixture(id,p);
                if(!RepairReach(worker,hq))throw new InvalidOperationException("Courier beyond pickup reach");
                return;
            }
            throw new InvalidOperationException($"No courier pickup at HQ {hq.MapX},{hq.MapY} on {layout.Code}.");
        }

        internal void StageCourierThreat(int enemy,int recipient)
        {
            var guard=Find(enemy)!;
            var gun=Find(recipient)!;
            const int offset=2600;
            foreach(int dx in new[]{offset,-offset})
            foreach(int dy in new[]{-offset,offset})
            {
                int x=gun.MapX+dx,y=gun.MapY+dy;
                if(!RidgeOpen(guard,x,y) || !CurrentPassages.FireLine(x,y,gun.MapX,gun.MapY))continue;
                StageReach(enemy,(x,y));
                return;
            }
            throw new InvalidOperationException($"No guard stand at gun {recipient} on {layout.Code}.");
        }

        internal int EmptyGun(int seat,int otherCourier=0,(int Hand,int Gun)? paired=null)
        {
            // Preserve the delivery leg and withdrawal on an actual open
            // face of this headquarters. The two banks need not face alike.
            var hq=units.First(u=>u.Seat==seat && u.Kind==Hull.Base);
            const int leg=7300,stride=RidgeMap.ReliefPitch/2;
            var site=SiteOf(hq);
            var probe=new Unit(0,seat,Hull.Heavy,hq.MapX,hq.MapY,sides[seat]);
            int Stage(int x,int z)
            {
                using var edit=new Scenario.Edit(this);
                var u=RidgeAdd(seat,Hull.Heavy,(x,z));
                u.Fire=FirePolicy.Hold;
                u.Rounds=0;
                return u.Id;
            }
            // A parallel delivery needs its own open pickup and approach.
            // Only the interruption fixture needs an open withdrawal.
            if(otherCourier!=0)
            {
                var worker=Find(otherCourier)!;
                int clearance=Gap(worker,probe);
                // A second recipient needs its own approach. Reject a
                // parked Heavy that would block the first outbound crew,
                // or a second route through the first recipient.
                var partner=paired.HasValue ? Find(paired.Value.Hand) : null;
                var earlier=paired.HasValue ? Find(paired.Value.Gun) : null;
                var points=site.WorkFrontage(CurrentPassages);
                points=earlier==null ? points.OrderByDescending(p=>p.Y) :
                    points.OrderByDescending(p=>Distance2(earlier,p.X,p.Y));
                foreach(var p in points)
                {
                    if(!RidgeOpen(worker,p.X,p.Y) ||
                        !CurrentPassages.Visible(p.X,p.Y,hq.MapX,hq.MapY)) continue;
                    for(int run=clearance+leg;run>clearance;run-=stride)
                    foreach(var (dx,dy) in new[]{(0,1),(-1,0),(1,0),(0,-1),(-1,1),(1,1),(-1,-1),(1,-1)})
                    {
                        int tx=p.X+dx*run,ty=p.Y+dy*run;
                        if(!RidgeOpen(probe,tx,ty) ||
                            !RidgeConvoy.Clear(CurrentPassages,Hull.Worker,p.X,p.Y,tx,ty)) continue;
                        if(partner!=null && earlier!=null &&
                            (RidgeFleet.Obstructs(tx,ty,partner.X,partner.Y,earlier.X,earlier.Y,clearance) ||
                             RidgeFleet.Obstructs(earlier.X,earlier.Y,p.X,p.Y,tx,ty,clearance) ||
                             RidgeFleet.Obstructs(partner.X,partner.Y,p.X,p.Y,tx,ty,Gap(partner,worker)) ||
                             RidgeFleet.Obstructs(p.X,p.Y,partner.X,partner.Y,earlier.X,earlier.Y,Gap(partner,worker)))) continue;
                        SetObserverFixture(otherCourier,p);
                        if(!RepairReach(worker,hq)) throw new InvalidOperationException("Second courier beyond pickup reach");
                        return Stage(tx,ty);
                    }
                }
                throw new InvalidOperationException($"No parallel delivery lane on {layout.Code} seat {seat}.");
            }
            var frontage=site.WorkFrontage(CurrentPassages).ToArray();
            foreach(var (dx,dy) in new[]{(0,-1),(0,1),(-1,0),(1,0)})
            {
                int distance=(dx==0 ? site.HalfY : site.HalfX)+site.ServiceOffset+leg;
                for(int i=0;i<=2*((distance-1)/stride);i++)
                {
                    int side=((i+1)/2)*(i%2==0 ? -stride : stride);
                    int x=hq.MapX+dx*distance-dy*side,y=hq.MapY+dy*distance+dx*side;
                    if(!RidgeOpen(probe,x,y)) continue;
                    var exit=GunRetreat(hq.MapX,hq.MapY,x,y);
                    if(!RidgeConvoy.Clear(CurrentPassages,Hull.Heavy,x,y,exit.X,exit.Y) ||
                        !RidgeOpen(probe,exit.X,exit.Y)) continue;
                    if(!frontage.Any(p=>dx*(p.X-hq.MapX)+dy*(p.Y-hq.MapY)>0 &&
                        RidgeConvoy.Clear(CurrentPassages,Hull.Worker,p.X,p.Y,x,y))) continue;
                    return Stage(x,y);
                }
            }
            throw new InvalidOperationException($"No clear Heavy lane around {hq.MapX},{hq.MapY} for seat {seat} on {layout.Code}.");
        }

        internal static (int X,int Y) GunRetreat(int homeX,int homeY,int x,int y)
        {
            const int retreat=3000;
            return Math.Abs(x-homeX)>Math.Abs(y-homeY) ?
                (x+retreat*Math.Sign(x-homeX),y) : (x,y+retreat*Math.Sign(y-homeY));
        }
    }

    public static partial class DuelChecks
    {
        internal sealed record RawPreparationMarker4ec79b9b7dc75f7f(int West, int FirstHealth, int East, int Period, int Span);
        internal sealed record RawPreparationMarker9a4d998d74139b67(int Seat, int Worker, int Other, int Gun, int HqId, int HqX, int HqY);
        internal sealed record RawPreparationMarker5771552a0f6b2e3d(int Seat, int Worker, int Deposit, int Gun, int HqId, int HqX, int HqY);
        internal sealed record RawPreparationMarkerc98212da68dc6790(int Enemy, int GuardX, int GuardY, int Seat, int Gun, int Pack, int Paid, int Worker);

        internal static void MagazineChecks()
        {
            var (d,span) = DeployedFieldDeck("mutual Heavy fire and retreat", new[]
                { (Hull.Heavy,-4000,0), (Hull.Heavy,4000,0), (Hull.Heavy,-5000,0) },
                Preset((GridField("magazine"), 2)));
            int west = FieldDeckActor(d, 0, Hull.Heavy, span, -4000);
            int east = FieldDeckActor(d, 1, Hull.Heavy, span, 4000);
            d.Step();
            Require(Actor(d,0,west).Rounds == 2 && Actor(d,1,east).Rounds == 2 &&
                ShelterPacket(d,1).Units.Single(c => c.Id == west).Rounds == 0,
                "Held fire spent rounds or disclosed an opposing magazine");
            Order(d,0,Maneuver.Attack,west,east);
            Order(d,1,Maneuver.Attack,east,west);
            d.Step();
            int period = d.Config.Period(Hull.Heavy);
            var first = Actor(d,0,west);
            Require(first.Rounds == 1 && first.Health < first.Maximum &&
                Actor(d,1,east).Rounds == 1, "First simultaneous salvo");
            Advance(d,period-1);
            Require(Actor(d,0,west).Rounds == 1 && Actor(d,1,east).Rounds == 1,
                "Aiming during cooldown consumed a round");
            if (Scenario.Situation.WantsPreparationMarker("raw-magazinechecks-4ec79b9b7dc75f7f"))
                Scenario.Situation.MarkPreparation("raw-magazinechecks-4ec79b9b7dc75f7f",d,new RawPreparationMarker4ec79b9b7dc75f7f(west, first.Health, east, period, span));
            d.Step();
            var last = Actor(d,0,west);
            Require(last.Rounds == 0 && last.Health < first.Health &&
                Actor(d,1,east).Rounds == 0, "Both final rounds must fire");
            long serial = d.View(0).EventSerial;
            Advance(d,period+1);
            Require(d.View(0).EventSerial == serial && Actor(d,0,west).Health == last.Health,
                "An empty Heavy fired again");
            March(d,0,west,(last.X-1000,last.Y));
            d.Step();
            Require(Actor(d,0,west).X < last.X, "Empty Heavy could not retreat");

            (d,span) = DeployedFieldDeck("last bridge round", new[]
                { (Hull.Heavy,-15000,0), (Hull.Worker,-6000,0) },
                Preset((GridField("magazine"),1)));
            int gun = FieldDeckActor(d,0,Hull.Heavy,span,-15000);
            int witness = FieldDeckActor(d,1,Hull.Worker,span,-6000);
            Order(d,0,Maneuver.Breach,gun,span);
            d.Step();
            Require(Actor(d,0,gun).Rounds == 1 && d.View(0).Passages[span].Health == d.Config.SpanHP,
                "An approach spent bridge ammunition");
            Until(d,6*Duel.Rate,()=>Actor(d,0,gun).Rounds == 0,"Last bridge shot");
            int bridge = d.View(0).Passages[span].Health;
            Advance(d,period+1);
            Require(bridge == d.Config.SpanHP-d.Config.Shot(Hull.Heavy,Hull.Depot,d.Config.Damage(Hull.Heavy)) &&
                d.View(0).Passages[span].Health == bridge && Actor(d,1,witness).Health == RidgeStats.Hits(Hull.Worker),
                "Bridge got a free, missing or duplicate shot");

            for (int seat=0;seat<RidgeCapacity.PairedSeats;seat++)
            {
                CourierTerms(seat);
                CourierInterruption(seat);
                CourierDuty(seat);
                ConcurrentAmmunition(seat);
            }
            Console.WriteLine("PASS Heavy magazines: simultaneous last shots, bridge, physical paid pickup, return, changed terms, service duty and interruption on both banks");
        }

        private static Duel CourierBoard(int seat, out int worker, out int gun, int stock = 10,bool solo=true)
        {
            var d = DeployedMatch(Preset((GridField("startAlloy"),stock),(GridField("packCost"),8),
                (GridField("packTicks"),6),(GridField("magazine"),4)),solo:solo);
            worker = Own(d,seat,Hull.Worker).Id;
            gun = d.EmptyGun(seat);
            d.StageCourier(worker,gun);
            return d;
        }

        private static void CourierTerms(int seat)
        {
            var d = CourierBoard(seat,out int worker,out int gun);
            var hq = Own(d,seat,Hull.Base);
            int other = d.View(seat).Units.First(u => u.Kind == Hull.Worker && u.Id != worker).Id;
            Contact W() => Actor(d,seat,worker);
            Contact G() => Actor(d,seat,gun);
            Order(d,seat,Maneuver.Resupply,worker,gun);
            Order(d,seat,Maneuver.Resupply,worker,gun);
            Require(d.View(seat).Stock == 2 && W().ResupplyId == gun &&
                !d.Apply(1-seat,new Directive(Maneuver.Resupply,worker,gun)) &&
                !d.Apply(seat,new Directive(Maneuver.Resupply,other,gun)) &&
                !d.Apply(seat,new Directive(Maneuver.Resupply,worker,gun,1)),
                "Ownership, duplicate charge, malformed order or competing worker");
            Advance(d,5);
            Require(W().WorkTicks == 1 && W().AmmoPack == 0 && G().Rounds == 0,
                "Pack released before the quoted work was complete");
            Order(d,seat,Maneuver.Stop,worker);
            Require(d.View(seat).Stock == 10 && W().ResupplyId == 0, "Uncollected pack did not refund");
            Order(d,seat,Maneuver.Resupply,worker,gun);
            d.Step();
            Adjust(d,GridField("magazine"),2);
            Adjust(d,GridField("packTicks"),3);
            Adjust(d,GridField("packCost"),20);
            Advance(d,4);
            Require(W().WorkTicks == 1 && W().AmmoPack == 0, "Retune shortened a paid cycle");
            if (Scenario.Situation.WantsPreparationMarker("raw-courierterms-9a4d998d74139b67"))
                Scenario.Situation.MarkPreparation("raw-courierterms-9a4d998d74139b67",d,new RawPreparationMarker9a4d998d74139b67(seat, worker, other, gun, hq.Id, hq.X, hq.Y));
            d.Step();
            Require(W().AmmoPack == 4 && G().Rounds == 0 && d.View(seat).Stock == 2,
                "Pickup changed quote or delivered remotely");
            if (seat == 0)
                Require(ShelterPacket(d,0).Units.Single(c=>c.Id==worker).AmmoPack == 4,
                    "Courier pack missing in owner packet");
            Order(d,seat,Maneuver.Stop,worker);
            var report=d.View(seat);
            int deposit=RidgeLayout.HomeNode(report.HomePad);
            Require(report.Remaining[deposit]>0 &&
                RidgeStanding.WorkerGatherEligibility(report,report.ReportedContact(other)!,deposit)=="" &&
                RidgeStanding.WorkerGatherEligibility(report,report.ReportedContact(worker)!,deposit).Contains("ammunition"),
                "Expected a live home seam that only the empty hand can gather");
            if (Scenario.Situation.WantsPreparationMarker("raw-courierterms-5771552a0f6b2e3d"))
                Scenario.Situation.MarkPreparation("raw-courierterms-5771552a0f6b2e3d",d,new RawPreparationMarker5771552a0f6b2e3d(seat, worker, deposit, gun, hq.Id, hq.X, hq.Y));
            Require(W().AmmoPack == 4 && W().ResupplyId == 0 && d.View(seat).Stock == 2 &&
                !d.Apply(seat,new Directive(Maneuver.Gather,worker,deposit)),
                "Stop refunded or dropped a collected pack, or permitted mixed loads");
            Order(d,seat,Maneuver.Resupply,worker,gun);
            var origin=W();
            var destination=(origin.TargetX,origin.TargetY);
            int original=OrderedTravelTicks(d,seat,worker,destination);
            Advance(d,Duel.Rate);
            var moving=W();
            Require(OrderedTravelTicks(d,seat,worker,destination)<original &&
                Battlefield.Length(moving.X-hq.X,moving.Y-hq.Y)>3200 && G().Rounds==0,
                "No physical delivery leg");
            Until(d,6*Duel.Rate,()=>W().ResupplyId == 0,"Courier never arrived");
            Require(G().Rounds == 2 && W().AmmoPack == 2 && W().Veteran == 0 &&
                d.View(seat).Events.All(e => e.Repaired == 0), "Overfill, lost remainder or false repair");
            Adjust(d,GridField("magazine"),4);
            Require(G().Rounds == 2 && W().AmmoPack == 2, "Raising capacity gave free rounds");
            Order(d,seat,Maneuver.Resupply,worker,hq.Id);
            Until(d,6*Duel.Rate,()=>W().AmmoPack == 0,"Unused pack did not return");
            Require(Actor(d,seat,hq.Id).AmmoPack == 2 && d.View(seat).Stock == 2,
                "Return created alloy or lost stored rounds");
            Order(d,seat,Maneuver.Resupply,worker,gun);
            Advance(d,3);
            Require(Actor(d,seat,hq.Id).AmmoPack == 0 && W().AmmoPack == 2,
                "Stored rounds were not drawn once");
            Until(d,6*Duel.Rate,()=>G().Rounds == 4,"Partial pack not reused");
            Require(W().AmmoPack == 0 && d.View(seat).Stock == 2 &&
                !d.Apply(seat,new Directive(Maneuver.Resupply,worker,gun)), "Full gun accepted a new order");
            Adjust(d,GridField("magazine"),1);
            Adjust(d,GridField("magazine"),4);
            Require(G().Rounds == 1, "Lowering and raising the magazine refilled the gun");
        }

        private static void CourierInterruption(int seat)
        {
            var d = CourierBoard(seat,out int worker,out int gun,100);
            var field=d.OccupiedFixtureGround;
            var home=Own(d,seat,Hull.Base);
            var stand=SurveyStands(field,(home.X,home.Y)).First(p=>d.OpenProjectStand(Hull.Worker,p.X,p.Y) &&
                Battlefield.Length(p.X-home.X,p.Y-home.Y)>d.Config.Reach(Hull.Heavy));
            int loaded=d.StageCrossingActor(seat,Hull.Worker,stand.X,stand.Y,ore:true);
            Require(!d.Apply(seat,new Directive(Maneuver.Resupply,loaded,gun)) &&
                Actor(d,seat,loaded).Cargo == 7, "Loaded hauler lost ore on a courier assignment");
            Order(d,seat,Maneuver.Resupply,worker,gun);
            int second = d.View(seat).Units.First(c=>c.Kind==Hull.Worker && c.Id!=worker && c.Id!=loaded).Id;
            Require(!d.Apply(seat,new Directive(Maneuver.Resupply,second,gun)),
                "Two funded workers claimed the same gun");
            var old = Actor(d,seat,gun);
            March(d,seat,gun,Duel.GunRetreat(home.X,home.Y,old.X,old.Y));
            d.Step();
            Require(Actor(d,seat,worker).ResupplyId == 0 && d.View(seat).Stock == 100 &&
                Actor(d,seat,gun).Rounds == 0, "Moving gun kept an uncollected claim");
            Order(d,seat,Maneuver.Stop,gun);
            Order(d,seat,Maneuver.Resupply,worker,gun);
            Advance(d,7);
            d.StrikeSite(gun);
            d.Step();
            var courier = Actor(d,seat,worker);
            Require(courier.ResupplyId == 0 && courier.AmmoPack == 4 && d.View(seat).Stock == 92,
                "Dead recipient erased a pack, held a claim or refunded the purchase");
            int replacement = d.EmptyGun(seat);
            Order(d,seat,Maneuver.Resupply,worker,replacement);
            d.StrikeSite(worker);
            d.Step();
            Require(Actor(d,seat,replacement).Rounds == 0 && d.View(seat).Stock == 92,
                "Killed courier delivered or refunded");
        }

        // Stage two depleted magazines in reach of the same producer.
        // The normal controller and command path must keep both reservations
        // through a second decision and finish without double billing.
        private static void ConcurrentAmmunition(int seat)
        {
            var d=CourierBoard(seat,out int first,out int gun,20);
            int hand=d.View(seat).Units.First(c=>c.Seat==seat && c.Kind==Hull.Worker && c.Id!=first).Id;
            int second=d.EmptyGun(seat,hand,(first,gun));
            var brain=Duel.TrialOpponent();
            int accepted=0;
            void Decide()=>brain(d.View(seat),(owner,order)=>
            {
                if(!d.Apply(owner,order)) return false;
                if(order.Action==Maneuver.Resupply) accepted++;
                return true;
            });
            Decide();
            var claimed=d.View(seat).Units.Where(c=>c.Seat==seat && c.State==Work.Resupply)
                .OrderBy(c=>c.ResupplyId).ToArray();
            Require(accepted==2 && claimed.Length==2 && claimed[0].ResupplyId==gun &&
                claimed[1].ResupplyId==second && d.View(seat).Stock==d.Config.StartAlloy-2*d.Config.PackCost,
                $"seat {seat} did not reserve both ammunition deliveries, sent {accepted}");
            foreach(var entry in claimed)
            {
                var aim=Actor(d,seat,entry.ResupplyId);
                Console.WriteLine($"Delivery seat={seat} #{entry.Id} {entry.X},{entry.Y} to #{aim.Id} {aim.X},{aim.Y}");
            }
            Decide();
            Require(accepted==2 && claimed.All(c=>Actor(d,seat,c.Id).ResupplyId==c.ResupplyId),
                "A second decision interrupted a paid crew or reserved a magazine twice");
            Until(d,25*Duel.Rate,()=>Actor(d,seat,gun).Rounds==d.Config.Magazine &&
                Actor(d,seat,second).Rounds==d.Config.Magazine,"Parallel couriers never delivered");
            Console.WriteLine($"PASS seat={seat} parallel paid packs={accepted} delivered tick={d.Tick}");
        }

        private static void CourierDuty(int seat)
        {
            var broke = CourierBoard(seat,out int idle,out int empty,0);
            Require(!broke.Apply(seat,new Directive(Maneuver.Resupply,idle,empty)) &&
                Actor(broke,seat,idle).ResupplyId == 0, "Unfunded order started");
            var d = CourierBoard(seat,out int worker,out int gun);
            Order(d,seat,Maneuver.Reserve,0,10);
            Order(d,seat,Maneuver.Duty,worker,(int)Duty.Service);
            d.Step();
            Require(Actor(d,seat,worker).Standby == Standby.Budget && d.View(seat).Stock == 10,
                "Standing service spent the reserve");
            Order(d,seat,Maneuver.Reserve,0,0);
            Contact Crew()=>Actor(d,seat,worker);
            Contact Gun()=>Actor(d,seat,gun);
            int pack=d.Config.Magazine,paid=d.Config.StartAlloy-d.Config.PackCost;
            Require(pack==4 && paid==2,"Unexpected service quote");
            Until(d,Duel.Rate,()=>Crew().ResupplyId==gun,"Duty never dispatched");
            Require(d.View(seat).Stock==paid && Crew().AmmoPack==0 && Gun().Rounds==0,
                "Standing dispatch missed the debit or delivered before pickup");
            Until(d,Duel.Rate,()=>Crew().AmmoPack==pack,"Standing pickup never finished");
            var loaded=Crew();
            Require(loaded.ResupplyId==gun && loaded.Duty==Duty.Service && Gun().Rounds==0 &&
                d.View(seat).Stock==paid && !At(loaded,(loaded.TargetX,loaded.TargetY)),
                "Expected a paid, moving courier before introducing danger");
            // A real opening guard returns to its concealed home stand
            // after the deliberate threat. It cannot hold up a paid journey from there.
            var guard=Own(d,1-seat,Hull.Patrol);
            int enemy=guard.Id;
            Order(d,1-seat,Maneuver.Stance,enemy,(int)FirePolicy.Hold);
            Require(d.View(seat).ReportedContact(enemy)==null,"Courier threat requires a concealed origin");
            d.StageCourierThreat(enemy,gun);
            Require(d.View(seat).ReportedContact(enemy)!=null,"Courier guard was unseen");
            Until(d,Duel.Rate,()=>Crew().Standby==Standby.Unsafe,
                "Automatic courier ignored a known threat");
            var held=Crew();
            Require(held.ResupplyId==0 && held.AmmoPack==pack && held.Duty==Duty.Service &&
                Gun().Rounds==0 && d.View(seat).Stock==paid && !At(held,(loaded.X,loaded.Y)),
                "Interrupted shipment stalled at pickup, lost cargo, paid twice or delivered early");
            if (Scenario.Situation.WantsPreparationMarker("raw-courierduty-c98212da68dc6790"))
                Scenario.Situation.MarkPreparation("raw-courierduty-c98212da68dc6790",d,new RawPreparationMarkerc98212da68dc6790(enemy, guard.X, guard.Y, seat, gun, pack, paid, worker));
            d.SetObserverFixture(enemy,(guard.X,guard.Y));
            Require(d.View(seat).ReportedContact(enemy)==null,"Courier guard remained visible");
            int clear=d.Tick;
            Until(d,Duel.Rate,()=>Crew().ResupplyId==gun,"Duty failed to resume after clearance");
            var resumed=Crew();
            Require(resumed.AmmoPack==pack && Gun().Rounds==0 && d.View(seat).Stock==paid,
                "Duty repurchased the interrupted pack or delivered remotely");
            // Keep the six-second recovery deadline where physically
            // possible, including the wait for a new order. If the actual
            // journey alone needs longer, allow only travel and corner
            // rounding. A worker must keep moving the same paid load.
            int depart=d.Tick;
            var goal=(resumed.TargetX,resumed.TargetY);
            int travel=OrderedTravelTicks(d,seat,worker,goal);
            int turns=d.OrderedNorth(worker).Length;
            Require(travel>0 && turns>0,"Missing physical delivery after clearance");
            int budget=Math.Max(travel+turns,6*Duel.Rate-(depart-clear));
            int progress=depart;
            var last=(resumed.X,resumed.Y);
            Until(d,budget,()=>
            {
                if(Gun().Rounds==pack) return true;
                var crew=Crew();
                if(!At(crew,last)) { last=(crew.X,crew.Y); progress=d.Tick; }
                Require(crew.ResupplyId==gun && crew.AmmoPack==pack && crew.Duty==Duty.Service &&
                    d.View(seat).Stock==paid && Gun().Rounds==0 && d.Tick-progress<Duel.Rate/2,
                    $"Service broke down at {last} en route to {goal} on seat {seat} at tick {d.Tick}");
                return false;
            },"Duty never delivered");
            var arrived=Crew();
            Require(d.View(seat).Stock==paid && arrived.Duty==Duty.Service && arrived.AmmoPack==0 &&
                arrived.ResupplyId==0 && At(arrived,goal) && d.Tick-depart>=travel-1,
                "Standing shipment lost its post, missed the handoff or billed twice");
            Console.WriteLine($"PASS seat={seat} paid {d.Config.PackCost} held={clear} resumed={depart} "+
                $"route={travel} delivered {pack} at {d.Tick}");
        }
    }
}
