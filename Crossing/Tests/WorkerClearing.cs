#nullable enable
using System;
using System.Linq;
using static Crossing.RidgeLayout;

namespace Crossing
{
    public static partial class DuelChecks
    {
        public static void WorkerClearing()
        {
            for (int bank=0;bank<2;bank++)
            {
                var survey=RidgeMap.Generate(68231,bank!=0);
                int id=CuttingStand(survey,bank);
                FellAndBuild(survey,bank,id);
                FellRace(survey,bank,id);
                // A second actual stand has its own health and clearing
                // bit. Unknown feature IDs must never share a valid slot.
                var other=CutBoard(survey);
                int second=CuttingStand(survey,bank,id);
                int hand=AtWood(other,survey,bank,second,RidgeSite.Access);
                Order(other,bank,Maneuver.ClearSite,hand,second);
                Advance(other,other.Config.FellTicks);
                var map=ShelterPacket(other,bank).Layout;
                Require(map.Cleared(second) && !map.Cleared(id) && map.Blueprint()==survey.Blueprint() &&
                    !other.Apply(bank,new Directive(Maneuver.ClearSite,hand,RidgeFeature.Limit)),
                    "Clearing changed a neighbouring stand or accepted an invalid feature");
                Console.WriteLine($"PASS worker clearing bank {bank}, wood {id}, approach, Stop, dry access, paid depot, " +
                    "hidden seat, simultaneous volley and competing hands");
            }
            FellTerms();
            HiddenFelling();
            PublicationChecks();
        }

        private static Duel CutBoard(RidgeMap map,bool solo=false,bool fog=true)
        {
            var config=Preset((GridField("fellTicks"),6),(GridField("treeHealth"),5),
                (GridField("Worker.hp"),20),(GridField("Patrol.damage"),48),(GridField("guardVsBuilding"),100),
                (GridField("Depot.ticks"),30),(GridField("startAlloy"),1000),(GridField("weatherTicks"),0),
                (GridField("fog"),fog?1:0));
            var game=Scenario.Open(Arena.Ridge,Side.FarShore,Side.Custodians,config,solo,map,freePlacement:true);
            Require(game.Apply(0,Ready) && game.Apply(1,Ready),"Woodland readiness");
            return game;
        }

        // A compound stand's centre and bounding corner can be empty.
        // Use the most southerly real face, independent of the order preview.
        private static (int X,int Y,int Width,int Depth) CuttingBody(RidgeMap survey,int id)
        {
            var bodies=RidgeFeature.WoodlotBodies(survey,id);
            var body=bodies[0];
            foreach(var p in bodies)
                if(p.Y+p.Depth>body.Y+body.Depth) body=p;
            return body;
        }

        // Select a real outer face by geometry alone. A compound wood's
        // southernmost body can end on a cliff, with other exposed faces
        // and supported ground within the same wood. Test the two crews,
        // loaded bystander, guard and cleared lane before issuing any order.
        private static (int X,int Y,int Depth)? WorkingFace(RidgeMap map,int id)
        {
            RidgeMap? open=null;
            foreach(var body in RidgeFeature.WoodlotBodies(map,id))
            for(int i=0;;i++)
            {
                int dx=((i+1)/2)*RidgeMap.ReliefPitch*(i%2==0?1:-1);
                if(Math.Abs(dx)+3900>body.Width) break;
                int x=body.X+dx,y=body.Y+body.Depth,stand=y+RidgeSite.Access;
                if(!RidgeConvoy.Clear(map,Hull.Worker,x,y+2100,x,stand) ||
                    !RidgeConvoy.Fits(map,Hull.Worker,x+1900,stand) ||
                    !RidgeConvoy.Fits(map,Hull.Worker,x-2200,y+1900) ||
                    !RidgeConvoy.Fits(map,Hull.Patrol,x+3900,y+1900) ||
                    !RidgeConvoy.Fits(map,Hull.Patrol,x,y+2100) ||
                    !map.FireLine(x+3900,y+1900,x,stand) || !map.FireLine(x,stand,x,y+1) ||
                    !map.FireLine(x,y+2100,x,y+1) || RidgeFeature.Point(map,id,x,stand)!=(x,y+1)) continue;
                open??=map.WithClearings(1UL<<id);
                var depot=new RidgeSite(0,RidgeFeature.Bank(id),Hull.Depot,x+137,body.Y-219,scale:map.Scale);
                if(open.Clear(x,y+2100,x,body.Y) && RidgeConvoy.Clear(open,Hull.Patrol,x,y+2100,x,body.Y) &&
                    RidgeConvoy.Fits(open,Hull.Scout,x+1700,body.Y) &&
                    !map.SiteObstaclesClear(depot) && open.Fits(depot)) return (x,body.Y,body.Depth);
            }
            return null;
        }

        private static int CuttingStand(RidgeMap survey,int seat,int exclude=-1)
        {
            var map=survey.WithSites(Array.Empty<RidgeSite>());
            for(int i=0;i<map.GroveCount;i++)
            {
                int id=RidgeFeature.Grove(seat,i);
                if(id!=exclude && WorkingFace(map,id).HasValue) return id;
            }
            throw new InvalidOperationException($"No exposed compound stand for worker controls on {map.Code} bank {seat}");
        }

        private static (int X,int Y,int Depth) CuttingPoint(RidgeMap survey,int id) =>
            WorkingFace(survey.WithSites(Array.Empty<RidgeSite>()),id) ??
            throw new InvalidOperationException($"No working face on {survey.Code} wood {id}");

        // Stage the approach only. Ownership, contact, work, death and
        // construction after dispatch use normal orders and public reports.
        private static int AtWood(Duel d,RidgeMap survey,int seat,int id,int outside,
            Hull kind=Hull.Worker,int dx=0,bool loaded=false)
        {
            var g=CuttingPoint(survey,id);
            int x=g.X+dx, y=g.Y+g.Depth+outside;
            Require(!d.View(seat).Layout.Blocked(x,y) && d.OpenProjectStand(kind,x,y),
                $"Wood {id} needs a free {kind} approach {x} {y}");
            return d.SpanFixture(seat,kind,0,x-OriginX,y-survey.MainY,loaded);
        }

        private static void FellAndBuild(RidgeMap survey,int seat,int id)
        {
            var g=CuttingPoint(survey,id);
            int rival=1-seat, edge=g.Y+g.Depth;
            var d=CutBoard(survey);
            var quiet=CutBoard(survey);
            int worker=AtWood(d,survey,seat,id,2100);
            Require(worker==AtWood(quiet,survey,seat,id,2100),"Paired worker identity");
            var start=ShelterPacket(d,seat);
            var offer=RidgeFelling.Preview(start,worker,id);
            Require(offer.Allowed && offer.Ticks==6 && offer.X==g.X && offer.Y==edge+RidgeSite.Access &&
                !start.Layout.Clear(g.X,edge+2100,g.X,g.Y),"Offer is not the physical exterior edge");
            var lot=(X:g.X+137,Y:g.Y-219);
            var build=new Directive(Maneuver.PlaceDepot,worker,lot.X,lot.Y);
            var clear=new Directive(Maneuver.ClearSite,worker,id);
            Require(!d.Apply(seat,build) && !d.Apply(rival,clear) &&
                !d.Apply(rival,new Directive(Maneuver.ClearSite,Own(d,rival,Hull.Worker).Id,id)) &&
                !d.Apply(seat,new Directive(Maneuver.ClearSite,worker,RidgeFeature.Service(rival))) &&
                !d.Apply(seat,new Directive(Maneuver.ClearSite,worker,seat*RidgeFeature.PerBank)) &&
                !d.Apply(seat,new Directive(Maneuver.ClearSite,worker,id,1)),
                "A standing wood, unknown target, rock or relay accepted the wrong order");
            bool Hidden()
            {
                Advance(quiet,d.Tick-quiet.Tick);
                return SeatPacket(quiet.View(rival)).SequenceEqual(SeatPacket(d.View(rival)));
            }
            Require(d.Apply(seat,clear),"Approach rejected");
            d.Step();
            var walking=Actor(d,seat,worker);
            Require(walking.State==Work.Fell && walking.AimSite==id && walking.WorkTicks==0 &&
                walking.Y>offer.Y && Hidden(),"Clearance started before contact or exposed a worker");
            Until(d,420,()=>Actor(d,seat,worker).WorkTicks>0,"No worker contact");
            var cutting=ShelterPacket(d,seat).Units.Single(c=>c.Id==worker);
            Require(cutting.WorkTicks==5 && At(cutting,(offer.X,offer.Y)) && d.Apply(seat,clear) &&
                Actor(d,seat,worker).WorkTicks==5,"Duplicate restarted the quoted work");
            Advance(d,4);
            Order(d,seat,Maneuver.Stop,worker);
            d.Step();
            var stopped=ShelterPacket(d,seat);
            var idle=stopped.Units.Single(c=>c.Id==worker);
            Require(idle.AimSite==-1 && idle.WorkTicks==0 && idle.State==Work.Idle &&
                stopped.Features[id].Health==5 && stopped.Layout.Blocked(g.X,g.Y) && Hidden(),
                "Last-tick Stop cut a tree or disclosed the plan");
            Require(d.Apply(seat,clear),"Reissue after Stop");
            Advance(d,5);
            Require(!d.View(seat).Layout.Cleared(id) && !d.Apply(seat,build),"Early cut or building");
            d.Step();
            var open=ShelterPacket(d,seat);
            Require(open.Layout.ClearedMask==(1UL<<id) && open.Features[id].Health==0 &&
                open.Layout.Clear(g.X,edge+2100,g.X,g.Y) && !open.Layout.Blocked(g.X,g.Y) &&
                open.Stock==start.Stock && open.Delivered==start.Delivered && open.Rare==start.Rare &&
                !d.Apply(seat,clear) && Hidden() && !ShelterPacket(d,rival).Layout.Cleared(id),
                "Bad physical opening, repeated action, free resources or remote discovery");
            Require(RidgeSiting.Probe(open,worker,Hull.Depot,lot.X,lot.Y).Length==0 && d.Apply(seat,build),
                "Cleared land did not accept a depot at the requested point");
            Until(d,450,()=>d.View(seat).Units.Any(c=>c.Kind==Hull.Depot && c.Seat==seat &&
                At(c,lot) && c.BuildTicks==0),"Exact cleared lot never commissioned");
            var finished=ShelterPacket(d,seat);
            Require(finished.Stock==start.Stock-d.Config.Price(Hull.Depot) &&
                finished.Delivered==start.Delivered && finished.Layout.Blocked(lot.X,lot.Y),
                "Depot must cost one payment and occupy the new land");
            AtWood(d,survey,rival,id,1900,Hull.Scout,3700);
            d.Step();
            Require(ShelterPacket(d,rival).Layout.Cleared(id),"A scout failed to learn the opened grove");
        }

        private static void FellRace(RidgeMap survey,int seat,int id)
        {
            var redirect=CutBoard(survey);
            int moving=AtWood(redirect,survey,seat,id,RidgeSite.Access);
            Order(redirect,seat,Maneuver.ClearSite,moving,id);
            redirect.Step();
            var stand=Actor(redirect,seat,moving);
            March(redirect,seat,moving,(stand.X,stand.Y+700));
            var order=ShelterPacket(redirect,seat).Units.Single(c=>c.Id==moving);
            Require(order.AimSite==-1 && order.WorkTicks==0 && order.State==Work.Move,
                "An accepted march retained the old cutting job");
            Advance(redirect,6);
            Require(!redirect.View(seat).Layout.Cleared(id),"A displaced worker finished remotely");
            var killed=CutBoard(survey);
            int hand=AtWood(killed,survey,seat,id,RidgeSite.Access);
            int gun=AtWood(killed,survey,1-seat,id,1900,Hull.Patrol,3900);
            Order(killed,seat,Maneuver.ClearSite,hand,id);
            // Launch one tick before the final cut. Damage must land on
            // that exact work tick, not on the decision to fire.
            Advance(killed,4);
            Order(killed,1-seat,Maneuver.Attack,gun,hand);
            killed.Step();
            Require(Actor(killed,seat,hand).WorkTicks==1,"No final tick to interrupt");
            int final=killed.Tick+1;
            var strike=CompleteGuardStrike(killed,1-seat,gun,hand);
            Require(strike.Tick==final && strike.Lethal,"Guard missed the final cut");
            var lost=ShelterPacket(killed,seat);
            Require(lost.Units.All(u=>u.Id!=hand) && !lost.Layout.Cleared(id) && lost.Features[id].Health==5,
                "Dead worker completed the cut");

            var together=CutBoard(survey);
            int a=AtWood(together,survey,seat,id,RidgeSite.Access);
            int b=AtWood(together,survey,seat,id,RidgeSite.Access,Hull.Worker,1900);
            int loaded=AtWood(together,survey,seat,id,1900,Hull.Worker,-2200,true);
            Require(!together.Apply(seat,new Directive(Maneuver.ClearSite,loaded,id)) &&
                Actor(together,seat,loaded).Cargo==7,"Clearing discarded a load");
            Order(together,seat,Maneuver.ClearSite,a,id);
            together.Step();
            Order(together,seat,Maneuver.ClearSite,b,id);
            Advance(together,5);
            var single=ShelterPacket(together,seat);
            Require(single.Layout.ClearedMask==(1UL<<id) && single.Stock==1000 &&
                single.Units.Where(c=>c.Id==a || c.Id==b).All(c=>c.State==Work.Idle && c.AimSite==-1),
                "A competing hand continued after visible completion");

            var armed=CutBoard(survey);
            int cutter=AtWood(armed,survey,seat,id,RidgeSite.Access);
            int guard=AtWood(armed,survey,seat,id,1900,Hull.Patrol,3900);
            Order(armed,seat,Maneuver.ClearSite,cutter,id);
            Advance(armed,5);
            Order(armed,seat,Maneuver.ClearSite,guard,id);
            armed.Step();
            var volley=ShelterPacket(armed,seat);
            Require(volley.Layout.ClearedMask==(1UL<<id) && volley.Stock==1000 &&
                Actor(armed,seat,cutter).AimSite==-1 && Actor(armed,seat,guard).AimSite==-1,
                "Gun and worker contest changed the single terrain result");
        }

        private static void FellTerms()
        {
            var survey=RidgeMap.Generate(68231,false);
            int id=CuttingStand(survey,0);
            var d=CutBoard(survey,solo:true);
            int worker=AtWood(d,survey,0,id,2100);
            Order(d,0,Maneuver.ClearSite,worker,id);
            d.Step();
            Order(d,0,Maneuver.Tune,GridField("fellTicks"),15,d.ConfigRevision);
            Until(d,390,()=>Actor(d,0,worker).WorkTicks>0,"Retuned approach");
            Require(Actor(d,0,worker).WorkTicks==14,"Travel incorrectly locked the quote");
            Order(d,0,Maneuver.Tune,GridField("fellTicks"),3,d.ConfigRevision);
            Advance(d,13);
            Require(Actor(d,0,worker).WorkTicks==1 && !d.View(0).Layout.Cleared(id),
                "Retune shortened an active cut");
            d.Step();
            Require(ShelterPacket(d,0).Layout.Cleared(id),"Pinned quote failed");
            Console.WriteLine("PASS worker clearing, live terms at arrival and retained final tick");
        }

        private static void HiddenFelling()
        {
            var survey=RidgeMap.Generate(68231,false);
            int id=CuttingStand(survey,0);
            var live=CutBoard(survey,true,false);
            var control=CutBoard(survey,true,false);
            int worker=Own(live,0,Hull.Worker).Id;
            int guard=AtWood(live,survey,1,id,1900,Hull.Patrol,3900);
            Require(guard==AtWood(control,survey,1,id,1900,Hull.Patrol,3900),"Fog fixture identity");
            foreach (var d in new[]{live,control})
            {
                d.Step();
                Order(d,0,Maneuver.ClearSite,worker,id);
                Order(d,0,Maneuver.Tune,GridField("fog"),1,d.ConfigRevision);
                var hidden=ShelterPacket(d,0);
                Require(!hidden.Features[id].Seen && !RidgeFelling.Visible(hidden,id) &&
                    !d.Apply(0,new Directive(Maneuver.ClearSite,worker,id)),
                    "New orders require sight even for previously identified ground");
            }
            Order(live,1,Maneuver.ClearSite,guard,id);
            Advance(live,3);
            Advance(control,3);
            Require(live.View(1).Layout.Cleared(id) && !control.View(1).Layout.Cleared(id) &&
                Actor(live,0,worker).State==Work.Fell &&
                SeatPacket(live.View(0)).SequenceEqual(SeatPacket(control.View(0))),
                "An unobserved clearance changed an accepted approach or leaked through a packet");
            Order(live,0,Maneuver.Tune,GridField("fog"),0,live.ConfigRevision);
            live.Step();
            Require(ShelterPacket(live,0).Layout.Cleared(id) && Actor(live,0,worker).State==Work.Idle,
                "Revealed empty grove did not release the approach");
            Console.WriteLine("PASS accepted worker route survives unseen rival clearing, matched packet, released on legal sight");
        }
    }
}
