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
        // Stage the in-play convoy at tick zero before any gameplay orders.
        public static void BeachConvoy()
        {
            foreach (bool compact in new[] { false, true })
            {
                foreach (int seat in new[] { 0, 1 })
                {
                    string recipe=$"beach-convoy-{(compact ? "compact" : "wide")}-{seat}";
                    var (game,inputs)=Scenario.Situation.LoadTimeline<BeachConvoyInputs>(recipe,startGameplay:false);
                    using var assertions=Scenario.Situation.PreparationAssertions(recipe);
                    BeachConvoy(game,inputs);
                }
            }
        }

        internal sealed record BeachShore(int X,int Y,int DX,int DY,int Region,int Heading)
        {
            internal BeachShore(ShoreSite p) : this(p.X,p.Y,p.DX,p.DY,p.Region,p.Heading) { }
            internal bool Resolve(RidgeMap map,out ShoreSite p) =>
                RidgeFleet.TryLanding(map,X,Y,out p) && (DX!=0 || DY!=0) && new BeachShore(p)==this;
        }

        internal sealed record BeachConvoyInputs(int Seat,ulong SurveyStamp,BeachShore Away,BeachShore Blocked,BeachShore Safe,
            int LotX,int LotY,int StandX,int StandY,int Allowance,int Builder,int Observer,int Gun,int Blocker,int Ferry,int Worker,int Guard,
            int ObserverX,int ObserverY,int GunX,int GunY);

        internal static bool AtBeachConvoySetup(Duel d,BeachConvoyInputs p,bool compact,int seat)
        {
            if (p.Seat!=seat || d.Tick!=0 || !d.AllActiveSeatsReady || !d.Config.Fog ||
                !d.Config.Equals(Preset((GridField("startAlloy"),500))))
                return false;
            var own=d.View(seat);
            var rival=d.View(1-seat);
            var map=own.Layout;
            if (map.SurveyStamp!=p.SurveyStamp || (map.Span==RidgeMap.CompactInset)!=compact ||
                own.Stock!=d.Config.StartAlloy || own.Delivered!=0 || own.Residents.Length!=0 ||
                p.Away==null || p.Blocked==null || p.Safe==null ||
                !p.Away.Resolve(map,out var away) || !p.Blocked.Resolve(map,out var blocked) || !p.Safe.Resolve(map,out var safe))
                return false;
            static bool ContactAt(DuelView view,int id,Hull kind,(int X,int Y) point) =>
                view.ReportedContact(id) is { } c && c.Seat==view.Seat && c.Kind==kind && At(c,point);
            if (new[]{p.Builder,p.Observer,p.Gun,p.Blocker,p.Ferry,p.Worker,p.Guard}.Distinct().Count()!=7 ||
                !ContactAt(own,p.Builder,Hull.Worker,(p.StandX,p.StandY)) ||
                !ContactAt(rival,p.Observer,Hull.Worker,(p.ObserverX,p.ObserverY)) ||
                !ContactAt(rival,p.Gun,Hull.Patrol,(p.GunX,p.GunY)) ||
                !ContactAt(own,p.Blocker,Hull.Worker,blocked.Landing) || !ContactAt(own,p.Ferry,Hull.Ferry,away.Exit) ||
                !ContactAt(own,p.Worker,Hull.Worker,away.At(-5300)) || !ContactAt(own,p.Guard,Hull.Patrol,away.At(-8100)))
                return false;
            // The recorded placement must still satisfy the original fixture
            // admission rules. Ignore only the actor already at that stand.
            var physical=d.OccupiedFixtureGround;
            var occupants=own.Units.Where(c=>c.Seat==seat).Concat(rival.Units.Where(c=>c.Seat!=seat));
            bool StandOpen(int id,Hull kind,(int X,int Y) point) =>
                RidgeConvoy.Fits(physical,kind,point.X,point.Y) &&
                occupants.All(c=>c.Id==id || !Duel.TargetOverlap(kind,point.X,point.Y,c.Kind,c.X,c.Y,physical.Scale));
            if (!RidgeFleet.Navigable(physical,away.Exit.X,away.Exit.Y,seat) ||
                !StandOpen(p.Blocker,Hull.Worker,blocked.Landing) ||
                !StandOpen(p.Worker,Hull.Worker,away.At(-5300)) || !StandOpen(p.Guard,Hull.Patrol,away.At(-8100)))
                return false;
            var lot=RidgeSiting.Site(map,0,seat,Hull.Depot,p.LotX,p.LotY);
            if (!map.Fits(lot) || RidgeSiting.Probe(own,p.Builder,Hull.Depot,p.LotX,p.LotY).Length!=0)
                return false;
            var faces=RidgeSiting.WorkFaces(map,lot).OrderBy(q=>Battlefield.Length(q.X-safe.Landing.X,q.Y-safe.Landing.Y)).ToArray();
            if (faces.Length<2 || faces[^1]!=(p.StandX,p.StandY)) return false;
            var q=faces[0];
            var route=Duel.FieldRoute(safe.Landing.X,safe.Landing.Y,q.X,q.Y,map,Hull.Worker);
            return route!=null && p.Allowance==(int)Math.Ceiling(
                RidgeStanding.RouteLength(safe.Landing.X,safe.Landing.Y,route)*Duel.Rate/d.Config.Speed(Hull.Worker,own.Own))+route.Count;
        }

        private static void BeachConvoy(Duel d,BeachConvoyInputs p)
        {
            int seat=p.Seat,rival=1-seat,builder=p.Builder,gun=p.Gun,blocker=p.Blocker,ferry=p.Ferry,worker=p.Worker,guard=p.Guard;
            var lot=(X:p.LotX,Y:p.LotY);
            int allowance=p.Allowance;
            var cfg=d.Config;
            var start=d.View(seat);
            var map=start.Layout;
            var chart=map;
            var coast=map.Coast;
            bool pickup=p.Away.Resolve(map,out var away), obstructed=p.Blocked.Resolve(map,out var blocked),
                clear=p.Safe.Resolve(map,out var safe);
            Require(pickup && obstructed && clear,"Changed the pre-Stance convoy beaches");
            var initial = Actor(d,seat,worker);
            var patrol = Actor(d,seat,guard);
            Require(initial.Cargo==7 && initial.Health==initial.Maximum && initial.Crew.Lineage>0 &&
                patrol.Crew.Lineage>0 && d.View(rival).Units.All(u=>u.Id!=ferry),"Initial convoy or visibility");

            string predicate=$"beach-convoy/{(chart.Span==RidgeMap.CompactInset ? "C" : "W")}-seat-{seat}";
            using var gameplay=Scenario.TimedGameplay(d,predicate);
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
            // A Guard launches a physical round. Observe the actual
            // impact during loading, with its original visible launch.
            Until(d,Duel.Rate,()=>Actor(d,seat,worker).Health<initial.Health ||
                At(Actor(d,seat,worker),away.Landing),"Escorted worker hit during approach");
            Order(d,rival,Maneuver.Stop,gun);
            Order(d,rival,Maneuver.Stance,gun,(int)FirePolicy.Hold);
            var approaching = ShelterPacket(d,seat);
            var carrier = approaching.Units.Single(c=>c.Id==worker);
            var hit=GuardTrace(approaching,gun,worker);
            Require(carrier.BoardingId==ferry && carrier.Cargo==7 && !At(carrier,away.Landing) &&
                away.Along(carrier.X,carrier.Y)>away.Along(initial.X,initial.Y) &&
                carrier.Health<initial.Health && carrier.Crew.Lineage==initial.Crew.Lineage &&
                hit.Tick==d.Tick && hit.Damage==initial.Health-carrier.Health && approaching.Residents.Length==0 &&
                approaching.Units.Single(c=>c.Id==guard).EscortId==worker,"Missing escorted boarding under fire");
            // First entering the gate and reaching a deck station are
            // different events. The shared ramp serves one rider at a time.
            int WalkTicks(Contact c,int slot)=>(int)Math.Ceiling(
                (double)RidgeGangway.Length(start.Own,slot,map.Scale)*Duel.Rate/c.Speed);
            Until(d,6*Duel.Rate,()=>d.View(seat).Residents.Any(g=>g.Id==worker && g.Ramp>0),"Worker boarding");
            Order(d,seat,Maneuver.Shelter,guard,ferry);
            Until(d,8*Duel.Rate+WalkTicks(carrier,0)+WalkTicks(patrol,1),()=>
            {
                var crew=d.View(seat).Residents;
                return crew.Length==2 && crew.All(c=>c.Ramp==0);
            },"Patrol and worker stowed");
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
            Require(watched.Units.Any(c=>c.Id==ferry),$"Rival lost the ferry at pickup on {chart.Code} seat {seat}");
            Require(watched.Units.All(c=>c.Id!=guard && c.Id!=worker) &&
                watched.Residents.Length==0,"Observers still see boarded crew");

            // Resolve both legs through Land. Every underway step remains in
            // water and within the speed budget, including the change of shore.
            void Sail(ShoreSite beach)
            {
                var prev = Actor(d,seat,ferry);
                var end=beach.LandingBerth;
                var route=RidgeFleet.Route(map,prev.X,prev.Y,end.X,end.Y,seat);
                if(route==null) throw new InvalidOperationException($"No trip to {end}");
                double distance=RidgeStanding.RouteLength(prev.X,prev.Y,route);
                int limit=d.Tick+(int)Math.Ceiling(distance*Duel.Rate/prev.Speed)+route.Count+Duel.Rate;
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
            Require(seen.Units.Any(c=>c.Id==ferry),$"Rival lost the blocked ferry on {chart.Code} seat {seat}");
            var ship=seen.Units.Single(c=>c.Id==ferry);
            Require(At(ship,blocked.LandingBerth) && !ship.BlockedExit && !ship.Evacuating &&
                seen.Residents.Length==0 && seen.Units.All(c=>c.Id!=guard && c.Id!=worker) &&
                !d.Apply(rival,new Directive(Maneuver.Evacuate,ferry)),"Visible ship leaked or ceded its occupants");
            Sail(safe);
            int release = d.Tick;
            // The same ramp is shared. Observe the first tick of each release,
            // before the ordinary walk inland creates room for the next crew.
            foreach (var original in new[] { carrier,patrol })
            {
                int slot=held.Residents.Single(g=>g.Id==original.Id).DeckSlot-1;
                Until(d,4*Duel.Rate+WalkTicks(original,slot),()=>d.View(seat).Units.Any(c=>c.Id==original.Id),"Dry release");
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
            int deadline = d.Tick+allowance+20*Duel.Rate;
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
            Scenario.ObserveOutcome(predicate,
                new { Seat=seat, chart.SurveyStamp, MapSpan=chart.Span, Ferry=ferry, Worker=worker, Guard=guard,
                     LoadedTick=departure.Tick, ReleaseTick=release, LandedTick=landed.Tick,
                     PaidTick=paid.Tick, end.Delivered, end.Evacuated }, casePrefix: "ESTUARY.");
            Console.WriteLine($"PASS beach {chart.Code} bank={seat} ferry={ferry} crew={worker}/{guard} hit={approaching.Tick} hp={carrier.Health} loaded={departure.Tick} blocked={arrival} redirect={release} dry={landed.Tick} depot={depot.Id}@{paid.Tick} cargo=7 rack={bonus} stock={balance}->{paid.Stock}");
        }
    }
}
