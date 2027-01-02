#nullable enable
using System;
using System.Linq;

namespace Crossing
{
    public sealed partial class Duel
    {
        // Only initial positions and damage are staged. The slip, ramp,
        // passenger records, shots and repairs use ordinary player orders.
        internal int FleetActor(int seat,Hull kind,(int X,int Y) p,int hp=0,bool loaded=false)
        {
            var __semanticPoint = Scenario.SemanticSetup.Before(this);
            var __semanticResult = FleetActorSemanticCore(seat, kind, p, hp, loaded);
            if (__semanticPoint != null)
                Scenario.SemanticSetup.RecordGenerated(__semanticPoint, this, (tick, cursor, sha) =>
                    new Scenario.FleetActorPreparation(tick, cursor, sha, seat, kind, p.X, p.Y, hp, loaded, __semanticResult));
            return __semanticResult;
        }

        private int FleetActorSemanticCore(int seat,Hull kind,(int X,int Y) p,int hp=0,bool loaded=false)
        {
            using var edit = new Scenario.Edit(this);
            ShoreSite site=default;
            if(kind==Hull.Dock && !layout.Coast.TryDock(p.X,p.Y,out site)) throw new Exception("Fixture shore");
            var u=RidgeAdd(seat,kind,p,heading:site.Heading);
            // Like a non-assembly launch, publish the same initial hull
            // bearing that travel uses for the stationary obstacle.
            if(RidgeConvoy.Large(kind)) u.Heading=TravelHeading(u);
            if(hp>0) u.Health=hp;
            if(loaded) {u.Cargo=7;u.LoadNode=RidgeLayout.HomeNode(homePads[seat]);}
            if(kind==Hull.Dock) RefreshBuildings();
            return u.Id;
        }
    }

    public static partial class DuelChecks
    {
        // Occupied fixtures rank by their own public structure, never by
        // seat index. Bare scale charts have no assignment to infer.
        private static (int X,int Y) FleetOrigin(RidgeMap map,int seat)
        {
            foreach(var site in map.Structures)
                if(site.Seat==seat && site.Kind==Hull.Base) return (site.X,site.Y);
            return (RidgeLayout.OriginX,map.MainY);
        }

        private static ShoreSite FleetShore(RidgeMap m,int seat,Func<ShoreSite,bool>? accept=null)
        {
            var home=FleetOrigin(m,seat);
            foreach(var p in m.Coast.Beaches(home.X,home.Y,dock:true)
                .OrderBy(p=>(long)(p.X-home.X)*(p.X-home.X)+(long)(p.Y-home.Y)*(p.Y-home.Y)))
            {
                if(m.Blocked(p.Service.X,p.Service.Y) ||
                    !m.Fits(RidgeSiting.Site(m,0,seat,Hull.Dock,p.X,p.Y,p.Heading)) ||
                    !RidgeFleet.CanLaunch(m,p,seat)) continue;
                var far=p.At(35000);
                if(m.Coast.Clear(p.Exit.X,p.Exit.Y,far.X,far.Y) && (accept==null || accept(p))) return p;
            }
            throw new Exception("No clear trial pier or exit");
        }

        // Ferry ramps follow the exact shore normal. A dock follows a command
        // bearing quantized to tenths of a degree and needs a different apron.
        private static ShoreSite FleetLanding(RidgeMap map,int seat)
        {
            var home=FleetOrigin(map,seat);
            foreach(var beach in map.Coast.Beaches(home.X,home.Y,dock:false)
                .OrderBy(p=>(long)(p.X-home.X)*(p.X-home.X)+(long)(p.Y-home.Y)*(p.Y-home.Y)))
            {
                var berth=beach.LandingBerth;
                var start=beach.At(13500);
                if(RidgeFleet.TryLanding(map,beach.X,beach.Y,out var lip) && lip.Landing==beach.Landing &&
                    RidgeFleet.TryRamp(map,berth.X,berth.Y,out var reverse) && reverse.Landing==beach.Landing &&
                    RidgeConvoy.Fits(map,Hull.Heavy,beach.Landing.X,beach.Landing.Y) &&
                    RidgeConvoy.Fits(map,Hull.Worker,beach.Landing.X,beach.Landing.Y) &&
                    RidgeConvoy.Clear(map,Hull.Lead,beach.At(-5000).X,beach.At(-5000).Y,beach.Landing.X,beach.Landing.Y) &&
                    map.Coast.Clear(start.X,start.Y,berth.X,berth.Y)) return beach;
            }
            throw new InvalidOperationException("No trial ramp and ferry approach");
        }

        internal static void FleetChecks()
        {
            var cfg=Preset((GridField("ferryCapacity"),3));
            foreach(int seat in new[]{0,1})
            {
                int rival=1-seat;
                var board=RidgeMap.Generate(68231,seat!=0).WithPrivateDeposits();
                Duel Start()
                {
                    var d=Scenario.Open(Arena.Ridge,Side.FarShore,Side.Custodians,cfg,false,board,0,freePlacement:true);
                    Require(d.Apply(0,Ready) && d.Apply(1,Ready),"Fleet readiness");
                    return d;
                }
                var d=Start();
                var field=d.View(seat).Layout;
                var p=FleetShore(field,seat);
                var beach=FleetLanding(field,seat);
                int ferry=d.FleetActor(seat,Hull.Ferry,beach.At(13500),1);
                int heavy=d.FleetActor(seat,Hull.Heavy,beach.Landing);
                Order(d,seat,Maneuver.Land,ferry,beach.X,beach.Y);
                Require(!d.Apply(seat,new Directive(Maneuver.Shelter,heavy,ferry,0)),
                    "Moving ferry accepted boarder");
                Until(d,180,()=>At(Actor(d,seat,ferry),beach.LandingBerth) &&
                    Actor(d,seat,ferry).State==Work.Idle,"Empty ferry failed to reach lip");
                Order(d,seat,Maneuver.Shelter,heavy,ferry);
                void Board(int actor,int slot)
                {
                    int walk=RidgeGangway.Length(d.View(seat).Own,slot,d.Scale)*Duel.Rate/Actor(d,seat,actor).Speed;
                    Until(d,RidgeGangway.OpenTicks+walk+5,()=>d.View(seat).Residents.Any(r=>r.Id==actor && r.Ramp==0),
                        $"Stowed passenger {actor}");
                }
                Board(heavy,0);
                int worker=d.FleetActor(seat,Hull.Worker,beach.Landing,loaded:true);
                int guard=Own(d,seat,Hull.Patrol).Id;
                Order(d,seat,Maneuver.Shelter,worker,ferry);
                Require(!d.Apply(seat,new Directive(Maneuver.Shelter,guard,ferry,0)),
                    "Two-place Heavy and one reserved place exceeded weight");
                Board(worker,1);
                var held=ShelterPacket(d,seat);
                Require(held.Residents.Length==2 && held.Residents.All(r=>r.Host==ferry && (r.Id==worker||r.Id==heavy)) &&
                    held.Units.All(c=>c.Id!=worker && c.Id!=heavy) &&
                    !d.Apply(seat,new Directive(Maneuver.Stop,worker,0,0)),"Embarked identities");
                int gun=d.FleetActor(rival,Hull.Cutter,beach.Exit);
                var seen=ShelterPacket(d,rival);
                Require(seen.Residents.Length==0 && seen.Units.Any(c=>c.Id==ferry) &&
                    seen.Units.All(c=>c.Id!=heavy && c.Id!=worker),"Passenger disclosure");
                Order(d,rival,Maneuver.Attack,gun,ferry);
                Until(d,5,()=>d.View(seat).LostCrew==2,"Cutter failed to sink occupied ferry");
                Advance(d,2);
                var end=ShelterPacket(d,seat);
                Require(end.Residents.Length==0 && end.LostCrew==2 && end.Stock==held.Stock &&
                    end.Units.All(c=>c.Id!=ferry && c.Id!=worker && c.Id!=heavy) &&
                    end.Events.Count(e=>e.Target==ferry && e.Lethal)==1,"Duplicate loss, reward or passenger escape");

                var pier=Start();
                pier.StageEstuaryDock(seat,p);
                int boat=pier.FleetActor(seat,Hull.Cutter,p.Berth,50);
                var known=pier.View(seat).Layout;
                var far=p.At(35000);
                var path=RidgeFleet.Route(known,p.Berth.X,p.Berth.Y,far.X,far.Y,seat);
                Require(path!=null && path.Peek()==p.Exit &&
                    !RidgeFleet.Navigable(known,p.Berth.X,p.Berth.Y,rival) &&
                    !pier.Apply(seat,new Directive(Maneuver.March,boat,p.Service.X,p.Service.Y)),
                    "Departure turn, foreign berth or dry destination");
                March(pier,seat,boat,far);
                Until(pier,450,()=>At(Actor(pier,seat,boat),far),"Ship did not clear slip");
                int hand=Own(pier,seat,Hull.Worker).Id;
                pier.StageReach(hand,p.Service);
                Require(!pier.Apply(seat,new Directive(Maneuver.Repair,hand,boat,0)),"Offshore remote repair");
                March(pier,seat,boat,p.Berth);
                Until(pier,450,()=>At(Actor(pier,seat,boat),p.Berth) &&
                    Actor(pier,seat,boat).State==Work.Idle,"Ship did not return to berth");
                int money=pier.View(seat).Stock;
                Order(pier,seat,Maneuver.Repair,hand,boat);
                Until(pier,cfg.RepairTicks+3,()=>Actor(pier,seat,boat).Health>50,"Pier service");
                March(pier,seat,boat,far);
                Advance(pier,cfg.RepairTicks+3);
                Require(pier.View(seat).Stock==money-cfg.RepairCost,"Repair paid after departure");
                Scenario.ObserveOutcome($"fleet/seat-{seat}",
                    new { Seat=seat, board.SurveyStamp, MapSpan=board.Span, Ferry=ferry, Held=held.Residents.Length, end.LostCrew,
                         Boat=boat, BoardingEnd=d.Tick, RepairEnd=pier.Tick, RepairSpend=money-pier.View(seat).Stock }, casePrefix: "ESTUARY.");
                Console.WriteLine($"PASS sea seat {seat} weighted ramp, private crew, sinking, slip round trip and paid repair");
            }
        }
    }
}
