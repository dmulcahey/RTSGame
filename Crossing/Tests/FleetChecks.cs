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
            using var edit = new Scenario.Edit(this);
            var u=RidgeAdd(seat,kind,p);
            if(hp>0) u.Health=hp;
            if(loaded) {u.Cargo=7;u.LoadNode=RidgeLayout.HomeNode(homePads[seat]);}
            if(kind==Hull.Dock)
            {
                if(!layout.Coast!.TryDock(p.X,p.Y,out var site)) throw new Exception("Fixture shore");
                FaceOffshore(u,site);
                RefreshBuildings();
            }
            return u.Id;
        }
    }

    public static partial class DuelChecks
    {
        private static ShoreSite FleetShore(RidgeMap m,int seat)
        {
            foreach(var edge in m.Coast!.Shores)
                if(edge.Region==seat && edge.DY==-1)
                    for(int a=13037;a<=edge.Length-13000;a+=4000)
                    {
                        var p=edge.At(a);
                        if(!RidgeFleet.TryLanding(m,p.X,p.Y,out var s) ||
                            !m.Coast!.TryDock(p.X,p.Y,out _) ||
                            !m.Fits(RidgeSiting.Site(m,0,seat,Hull.Dock,p.X,p.Y))) continue;
                        var far=s.At(35000);
                        if(m.Coast!.Clear(s.Exit.X,s.Exit.Y,far.X,far.Y)) return s;
                    }
            throw new Exception("No shared clear pier and beach trial position");
        }

        internal static void FleetChecks()
        {
            var cfg=Preset((GridField("ferryCapacity"),3));
            foreach(int seat in new[]{0,1})
            {
                int rival=1-seat;
                var board=RidgeMap.Generate(68231,seat!=0).WithFrontier(true,true)
                    .WithWilds(RidgeMap.FeederVersion).WithCoast();
                Duel Start()
                {
                    var d=Scenario.Open(Arena.Ridge,Side.FarShore,Side.Custodians,cfg,false,board,0,freePlacement:true,worldScale:false);
                    Require(d.Apply(0,Ready) && d.Apply(1,Ready),"Fleet readiness");
                    return d;
                }
                var d=Start();
                var p=FleetShore(d.View(seat).Layout,seat);
                int ferry=d.FleetActor(seat,Hull.Ferry,p.At(13500),1);
                int heavy=d.FleetActor(seat,Hull.Heavy,p.Landing);
                Order(d,seat,Maneuver.Land,ferry,p.X,p.Y);
                Require(!d.Apply(seat,new Directive(Maneuver.Shelter,heavy,ferry,0)),
                    "Moving ferry accepted boarder");
                Until(d,180,()=>At(Actor(d,seat,ferry),p.LandingBerth) &&
                    Actor(d,seat,ferry).State==Work.Idle,"Empty ferry failed to reach lip");
                Order(d,seat,Maneuver.Shelter,heavy,ferry);
                Until(d,5,()=>d.View(seat).Residents.Length==1,"Heavy admission");
                int worker=d.FleetActor(seat,Hull.Worker,p.Landing,loaded:true);
                int guard=Own(d,seat,Hull.Patrol).Id;
                Order(d,seat,Maneuver.Shelter,worker,ferry);
                Require(!d.Apply(seat,new Directive(Maneuver.Shelter,guard,ferry,0)),
                    "Two-place Heavy and one reserved place exceeded weight");
                Until(d,5,()=>d.View(seat).Residents.Length==2,"Loaded worker admission");
                var held=ShelterPacket(d,seat);
                Require(held.Residents.All(r=>r.Host==ferry && (r.Id==worker||r.Id==heavy)) &&
                    held.Units.All(c=>c.Id!=worker && c.Id!=heavy) &&
                    !d.Apply(seat,new Directive(Maneuver.Stop,worker,0,0)),"Embarked identities");
                int gun=d.FleetActor(rival,Hull.Cutter,p.Exit);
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
                pier.FleetActor(seat,Hull.Dock,(p.X,p.Y));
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
                Console.WriteLine($"PASS sea seat {seat} weighted ramp, private crew, sinking, slip round trip and paid repair");
            }
        }
    }
}
