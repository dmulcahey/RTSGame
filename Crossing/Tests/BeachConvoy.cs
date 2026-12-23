#nullable enable
using System;
using System.Linq;
using static Crossing.RidgeLayout;

namespace Crossing
{
    public static partial class DuelChecks
    {
        // Start with NorthConvoy's seven alloy, a patrol and an empty ferry.
        // A friendly worker occupies the first return beach under rival sight.
        // No actors are placed, moved or repaired by the fixture after Commit.
        public static void BeachConvoy()
        {
            foreach (bool compact in new[] { false, true })
            {
                var chart = RidgeMap.Generate(68231,compact).WithFrontier(true,true).WithWilds().WithCoast();
                foreach (int seat in new[] { 0, 1 }) BeachConvoy(chart,seat);
            }
        }

        private static void BeachConvoy(RidgeMap chart,int seat)
        {
            var cfg = Preset((GridField("startAlloy"),500));
            var d = Scenario.Open(Arena.Ridge,Side.FarShore,Side.Custodians,cfg,false,chart,freePlacement:true,worldScale:false);
            var map = d.View(seat).Layout;
            var coast = map.Coast ?? throw new InvalidOperationException("Missing coastal survey");
            int rival = 1-seat;
            ShoreSite Beach(int bank,int radius)
            {
                int x = OriginX+(bank==0 ? -radius : radius);
                foreach (var edge in coast.Shores)
                    if (edge.Region==bank && edge.DY==-1 && x>=edge.X && x<=edge.X+edge.Length &&
                        RidgeFleet.TryLanding(map,x,edge.Y,out var shore)) return shore;
                throw new InvalidOperationException($"No landing on bank {bank} at {x} on {chart.Code}");
            }
            var away = Beach(rival,23851);
            var blocked = Beach(seat,18237);
            var safe = Beach(seat,44849);
            int Stage(Hull kind,(int X,int Y) p,bool load=false) =>
                d.SpanFixture(seat,kind,0,p.X-OriginX,p.Y-map.SpanY(0),load);
            int builder = Own(d,seat,Hull.Worker).Id;
            int gun = Own(d,rival,Hull.Patrol).Id;
            var lot = safe.At(-9600);
            d.StageReach(builder,new RidgeSite(0,seat,Hull.Depot,lot.X,lot.Y).Approach(0));
            d.StageReach(Own(d,rival,Hull.Worker).Id,blocked.At(-5500));
            d.StageReach(gun,away.At(-4100,7251));
            int blocker = Stage(Hull.Worker,blocked.Landing);
            int ferry = Stage(Hull.Ferry,away.Exit);
            int worker = Stage(Hull.Worker,away.At(-5300),true);
            int guard = Stage(Hull.Patrol,away.At(-8100));
            Require(d.Apply(0,Ready) && d.Apply(1,Ready) && cfg.Fog,"Beach convoy readiness");
            var initial = Actor(d,seat,worker);
            var patrol = Actor(d,seat,guard);
            Require(initial.Cargo==7 && initial.Health==initial.Maximum && initial.Crew.Lineage>0 &&
                patrol.Crew.Lineage>0 && d.View(rival).Units.All(u=>u.Id!=ferry),"Initial convoy or visibility");

            Order(d,rival,Maneuver.Stance,gun,(int)FirePolicy.Hold);
            Order(d,seat,Maneuver.Found,0,(int)WorksAction.Commission);
            Order(d,seat,Maneuver.PlaceDepot,builder,lot.X,lot.Y);
            int balance = cfg.StartAlloy-cfg.Price(Hull.Depot);
            Order(d,seat,Maneuver.Land,ferry,away.X,away.Y);
            Until(d,20*Duel.Rate,()=>At(Actor(d,seat,ferry),away.LandingBerth),"Pickup beach");
            Order(d,seat,Maneuver.Escort,guard,worker);
            Order(d,seat,Maneuver.Shelter,worker,ferry);
            Advance(d,Duel.Rate-1);
            var exposed = ShelterPacket(d,rival).Units.Single(c=>c.Id==worker);
            Require(exposed.Cargo==0 && exposed.BoardingId==0 && exposed.Crew.Lineage==0,
                "Visible boarding disclosed the load, destination or roster");
            Order(d,rival,Maneuver.Attack,gun,exposed.Id);
            d.Step();
            Order(d,rival,Maneuver.Stance,gun,(int)FirePolicy.Hold);
            var approaching = ShelterPacket(d,seat);
            var carrier = approaching.Units.Single(c=>c.Id==worker);
            Require(carrier.BoardingId==ferry && carrier.Cargo==7 && !At(carrier,away.Landing) &&
                carrier.Y<initial.Y && carrier.Health<initial.Health && carrier.Crew.Lineage==initial.Crew.Lineage &&
                approaching.Events.Any(e=>e.Tick==d.Tick && e.Source==gun && e.Target==worker &&
                    e.Damage==initial.Health-carrier.Health) && approaching.Residents.Length==0 &&
                approaching.Units.Single(c=>c.Id==guard).EscortId==worker,"Missing escorted boarding under fire");
            Until(d,6*Duel.Rate,()=>d.View(seat).Residents.Any(g=>g.Id==worker),"Worker boarding");
            Order(d,seat,Maneuver.Shelter,guard,ferry);
            Until(d,8*Duel.Rate,()=>d.View(seat).Residents.Length==2,"Patrol boarding");
            Until(d,cfg.Duration(Hull.Depot)+Duel.Rate,()=>d.View(seat).Units.Any(u=>
                u.Seat==seat && u.Kind==Hull.Depot && At(u,lot) && u.BuildTicks==0),"Receiving depot");

            void Aboard(DuelView v,bool waiting)
            {
                Require(v.Units.All(u=>u.Id!=worker && u.Id!=guard) && v.Residents.Length==2 &&
                    v.Stock==balance && v.Delivered==0 && v.Evacuated==0 && v.LostCrew==0,
                    $"Passengers or inventory changed before landing at tick {v.Tick}");
                foreach (var original in new[] { carrier,patrol })
                {
                    var rider = v.Residents.Single(g=>g.Id==original.Id);
                    Require(rider.Host==ferry && rider.Kind==original.Kind && rider.Leaving==waiting &&
                        rider.Health==original.Health && rider.Crew.Equals(original.Crew),
                        $"Wrong crew, health or release order for {original.Id} at tick {v.Tick}");
                }
            }
            var departure = ShelterPacket(d,seat);
            Aboard(departure,false);
            Require(departure.HomeWorks.Online && !d.Apply(seat,new Directive(Maneuver.March,worker,lot.X,lot.Y)),
                "Inactive receiver or independent movement from the hold");
            var watched = ShelterPacket(d,rival);
            Require(watched.Units.Any(c=>c.Id==ferry) && watched.Units.All(c=>c.Id!=guard && c.Id!=worker) &&
                watched.Residents.Length==0,"Observers still see boarded crew");

            // Resolve both legs through Land. Every underway step remains in
            // water and within the speed budget, including the change of shore.
            void Sail(ShoreSite beach)
            {
                var prev = Actor(d,seat,ferry);
                int limit = d.Tick+45*Duel.Rate;
                Order(d,seat,Maneuver.Land,ferry,beach.X,beach.Y);
                while (d.Tick<limit && d.Winner<0)
                {
                    d.Step();
                    var v = d.View(seat);
                    var boat = v.Units.Single(c=>c.Id==ferry);
                    long dx = boat.X-prev.X, dy = boat.Y-prev.Y;
                    Require(Math.Sqrt(dx*dx+dy*dy)<=prev.Speed/(double)Duel.Rate+2 &&
                        coast.Clear(prev.X,prev.Y,boat.X,boat.Y),"Illegal ferry step");
                    if (At(boat,beach.LandingBerth) && boat.State==Work.Idle) return;
                    Require(boat.State==Work.Land && v.Residents.Length==2 && v.Stock==balance &&
                        v.Evacuated==0 && v.LostCrew==0 && !boat.BlockedExit && !boat.Evacuating,
                        $"Premature landing or stale exit request at tick {d.Tick}");
                    prev = boat;
                }
                throw new InvalidOperationException($"Ferry {ferry} failed to reach {beach.LandingBerth}");
            }
            Sail(blocked);
            int arrival = d.Tick;
            Order(d,seat,Maneuver.Evacuate,ferry);
            Advance(d,Duel.Rate);
            var held = ShelterPacket(d,seat);
            Aboard(held,true);
            Require(At(held.Units.Single(u=>u.Id==blocker),blocked.Landing) &&
                held.Units.Single(u=>u.Id==ferry).BlockedExit,"Occupied beach lost its warning or blocker");
            var seen = ShelterPacket(d,rival);
            var ship = seen.Units.Single(c=>c.Id==ferry);
            Require(At(ship,blocked.LandingBerth) && !ship.BlockedExit && !ship.Evacuating &&
                seen.Residents.Length==0 && seen.Units.All(c=>c.Id!=guard && c.Id!=worker) &&
                !d.Apply(rival,new Directive(Maneuver.Evacuate,ferry)),"Visible ship leaked or ceded its occupants");
            Sail(safe);
            int release = d.Tick;
            // The same ramp is shared. Observe the first tick of each release,
            // before the ordinary walk inland creates room for the next crew.
            foreach (var original in new[] { carrier,patrol })
            {
                Until(d,4*Duel.Rate,()=>d.View(seat).Units.Any(c=>c.Id==original.Id),"Dry release");
                var c = Actor(d,seat,original.Id);
                Require(At(c,safe.Landing) && coast.Dry(c.X,c.Y,Clearance,Clearance) &&
                    c.Crew.Equals(original.Crew) && c.Health==original.Health && c.Cargo==original.Cargo &&
                    c.CargoKind==original.CargoKind && c.Kind==original.Kind && c.BoardingId==0,
                    $"Wrong landing, cargo or crew on release of {c.Id}");
            }
            var landed = ShelterPacket(d,seat);
            Require(d.Tick>release && landed.Residents.Length==0 && landed.Evacuated==2 && landed.LostCrew==0 &&
                landed.Stock==balance && landed.Delivered==0 && !landed.Units.Single(c=>c.Id==ferry).BlockedExit &&
                !d.Apply(seat,new Directive(Maneuver.Evacuate,ferry)),"Duplicate or unresolved landing");
            Order(d,seat,Maneuver.Escort,guard,worker);
            Order(d,seat,Maneuver.Gather,worker,HomeNode(landed.HomePad));
            int bonus = landed.Own==Side.Custodians ? Math.Min(landed.HomeWorks.Rack,cfg.WorksRelease) : 0;
            int gain = 7+bonus;
            var haul = d.CrewStepSample(worker,guard);
            int deadline = d.Tick+20*Duel.Rate;
            while (haul.Cargo!=0 && d.Tick<deadline)
            {
                Require(haul.Cargo==7 && haul.Stock==balance && haul.Escort==worker && haul.InSight && haul.Free,
                    $"Lost guarded load before receipt at {d.Tick}");
                d.Step();
                haul = d.CrewStepSample(worker,guard);
            }
            var paid = ShelterPacket(d,seat);
            var depot = new RidgeSite(paid.Units.Single(c=>c.Seat==seat && c.Kind==Hull.Depot && At(c,lot)));
            bool received = Enumerable.Range(0,SlotCount).Any(i=>depot.Delivery(i,true)==(haul.X,haul.Y) ||
                depot.Delivery(i,false)==(haul.X,haul.Y)) ||
                Enumerable.Range(0,RidgeSite.Faces).Any(i=>depot.Approach(i)==(haul.X,haul.Y));
            Require(received && haul.Cargo==0 && haul.Escort==worker && paid.Delivered==gain &&
                paid.Stock==balance+gain && paid.HomeWorks.Rack==landed.HomeWorks.Rack-bonus,
                "Expected one physical receipt at the completed depot");
            Order(d,seat,Maneuver.Stop,worker);
            Advance(d,Duel.Rate);
            var end = ShelterPacket(d,seat);
            var other = ShelterPacket(d,rival);
            Require(end.Stock==paid.Stock && end.Delivered==gain && end.Evacuated==2 && end.Residents.Length==0 &&
                other.Stock==cfg.StartAlloy && other.Delivered==0 && other.Units.All(c=>c.Id!=worker && c.Id!=guard),
                "Duplicated, foreign or exposed landing credit");
            Console.WriteLine($"PASS beach {chart.Code} bank={seat} ferry={ferry} crew={worker}/{guard} hit={approaching.Tick} hp={carrier.Health} loaded={departure.Tick} blocked={arrival} redirect={release} dry={landed.Tick} depot={depot.Id}@{paid.Tick} cargo=7 rack={bonus} stock={balance}->{paid.Stock}");
        }
    }
}
