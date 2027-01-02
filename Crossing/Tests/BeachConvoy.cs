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
                var chart = RidgeMap.Generate(68231,compact);
                foreach (int seat in new[] { 0, 1 }) BeachConvoy(chart,seat);
            }
        }

        private static void BeachConvoy(RidgeMap chart,int seat)
        {
            var cfg = Preset((GridField("startAlloy"),500));
            var d = Scenario.Open(Arena.Ridge,Side.FarShore,Side.Custodians,cfg,false,chart,freePlacement:true);
            var start=d.View(seat);
            var map=start.Layout;
            var coast = map.Coast ?? throw new InvalidOperationException("Missing coastal survey");
            int rival=1-seat;
            int builder=Own(d,seat,Hull.Worker).Id;
            int gun=Own(d,rival,Hull.Patrol).Id;

            // The expanded coastline need not have cardinal landings.
            // Construct these three witnesses once per seat, off the real
            // survey. Recheck when vessel, sight or crew geometry changes.
            // Keep the troop spacing, threat and receiver relationships
            // in shore coordinates, regardless of the normal at the lip.
            bool Foot(Hull kind,(int X,int Y) q)=>RidgeConvoy.Fits(map,kind,q.X,q.Y);
            bool Walk(Hull kind,(int X,int Y) a,(int X,int Y) b)=>
                RidgeConvoy.Clear(map,kind,a.X,a.Y,b.X,b.Y);
            bool SailDirect((int X,int Y) a,(int X,int Y) b)=>RidgeFleet.Clear(map,seat,a.X,a.Y,b.X,b.Y);
            bool Ramp(ShoreSite p)=>RidgeFleet.TryLanding(map,p.X,p.Y,out _) &&
                (p.Landing.X<map.MainCourse(p.Landing.Y))==(p.Region==0) && Foot(Hull.Worker,p.Landing);
            // A guessed inland offset can put an observer behind a cliff.
            // Use the nearest hull surface, as an ordinary sight query does.
            (int X,int Y)? Observer(ShoreSite p,Hull kind)
            {
                var berth=p.LandingBerth;
                var vessel=RidgeBody.From(Hull.Ferry,berth.X,berth.Y,0,-p.DX,-p.DY,start.Own,map.Scale);
                int reach=cfg.Sight(kind)*Math.Min(cfg.NightSight,cfg.RainSight)/100;
                int gap=Math.Max(map.Scale.Gap(kind,Hull.Patrol),map.Scale.Gap(kind,Hull.Worker));
                int step=RidgeMap.AccessPitch/2;
                for(int distance=p.Step;distance<=reach-p.Marine.FerryDistance;distance+=step)
                for(int across=gap+step;across<=cfg.Reach(Hull.Patrol)-step;across+=step)
                for(int side=-1;side<=1;side+=2)
                {
                    var point=p.At(-distance,across*side);
                    var cargo=p.At(-5300);
                    var edge=vessel.Nearest(point.X,point.Y);
                    if(!Foot(kind,point) || Span(point,edge)>reach ||
                        !map.FireLine(point.X,point.Y,edge.X,edge.Y)) continue;
                    if(kind==Hull.Patrol && (Span(point,cargo)>cfg.Reach(kind) ||
                        !map.FireLine(point.X,point.Y,cargo.X,cargo.Y))) continue;
                    return point;
                }
                return null;
            }
            bool Pickup(ShoreSite p)=>Foot(Hull.Patrol,p.Landing) &&
                Walk(Hull.Worker,p.At(-5300),p.Landing) && Walk(Hull.Patrol,p.At(-8100),p.Landing) &&
                SailDirect(p.Exit,p.LandingBerth) && Observer(p,Hull.Patrol).HasValue;
            bool Block(ShoreSite p)=>Observer(p,Hull.Worker).HasValue;
            double Span((int X,int Y) a,(int X,int Y) b)=>Battlefield.Length(a.X-b.X,a.Y-b.Y);
            var across=coast.Beaches(rival,OriginX,map.ShelfTop,false).Where(Ramp).Where(Pickup).ToArray();
            var local=coast.Beaches(seat,OriginX,map.ShelfTop,false).Where(Ramp).ToArray();
            var occupied=local.Where(Block).ToArray();
            var departures=from a in across from b in occupied orderby Span(a.LandingBerth,b.LandingBerth) select (a,b);
            bool Sails(ShoreSite a,ShoreSite b)=>RidgeFleet.Route(map,a.LandingBerth.X,a.LandingBerth.Y,
                b.LandingBerth.X,b.LandingBerth.Y,seat)!=null;
            var (away,blocked)=departures.FirstOrDefault(pair=>Sails(pair.a,pair.b));
            Require(away.DX!=0 || away.DY!=0,$"No witnessed crossing on {chart.Code} bank {seat}");
            int separation=cfg.Sight(Hull.Worker)+cfg.Sight(Hull.Patrol);
            var clear=local.Where(c=>Span(blocked.Landing,c.Landing)>=separation &&
                Span(away.Landing,c.Landing)>=separation && Foot(Hull.Patrol,c.Landing) &&
                Walk(Hull.Worker,c.Landing,c.At(-c.Step-RidgeMap.AccessPitch)))
                .OrderBy(c=>Span(blocked.LandingBerth,c.LandingBerth));
            (ShoreSite,RidgeSite,(int X,int Y),int) Receive()
            {
                int trials=0;
                foreach(var p in clear)
                {
                    if(!Sails(blocked,p)) continue;
                    // Price the nearest work face per ramp. Later faces
                    // must have a straight approach to justify another bid.
                    bool surveyed=false;
                    for(int r=3*RidgeMap.AccessPitch;r<=cfg.Sight(Hull.Worker)*3;r+=RidgeMap.AccessPitch)
                    for(int side=-2;side<=2;side++)
                    {
                        var site=p.At(-r,side*r/2);
                        var yard=RidgeSiting.Site(map,0,seat,Hull.Depot,site.X,site.Y);
                        if(!map.Fits(yard) || RidgeSiting.Probe(start,builder,Hull.Depot,site.X,site.Y).Length!=0) continue;
                        var faces=RidgeSiting.WorkFaces(map,yard).OrderBy(q=>Span(q,p.Landing)).ToArray();
                        if(faces.Length<2) continue;
                        var q=faces[0];
                        if(surveyed && !Walk(Hull.Worker,p.Landing,q)) continue;
                        surveyed=true;
                        trials++;
                        var route=Duel.FieldRoute(p.Landing.X,p.Landing.Y,q.X,q.Y,map,Hull.Worker);
                        if(route==null) continue;
                        double mm=RidgeStanding.RouteLength(p.Landing.X,p.Landing.Y,route);
                        int allowance=(int)Math.Ceiling(mm*Duel.Rate/cfg.Speed(Hull.Worker,start.Own))+route.Count;
                        return (p,yard,faces[^1],allowance);
                    }
                }
                throw new InvalidOperationException($"No receiving depot on {chart.Code} bank {seat}, tried {trials}");
            }
            var (safe,receiver,stand,allowance)=Receive();
            var lot=(receiver.X,receiver.Y);
            int Stage(Hull kind,(int X,int Y) p,bool load=false)
            {
                bool open=kind==Hull.Ferry ? RidgeFleet.Navigable(d.OccupiedFixtureGround,p.X,p.Y,seat)
                    : d.OpenProjectStand(kind,p.X,p.Y);
                Require(open,$"Blocked {kind} convoy stand at {p}");
                int id=d.StageCrossingActor(seat,kind,p.X,p.Y,load);
                Require(At(Actor(d,seat,id),p),$"Displaced {kind} convoy at {p}");
                return id;
            }
            // Commit the founding crews before staging a hostile firing lane.
            Require(d.Apply(0,Ready) && d.Apply(1,Ready) && d.AllActiveSeatsReady && cfg.Fog,"Beach convoy readiness");
            d.StageReach(builder,stand);
            d.StageReach(Own(d,rival,Hull.Worker).Id,Observer(blocked,Hull.Worker)!.Value);
            d.StageReach(gun,Observer(away,Hull.Patrol)!.Value);
            int blocker = Stage(Hull.Worker,blocked.Landing);
            int ferry = Stage(Hull.Ferry,away.Exit);
            int worker = Stage(Hull.Worker,away.At(-5300),true);
            int guard = Stage(Hull.Patrol,away.At(-8100));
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
