#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using static Crossing.RidgeLayout;

namespace Crossing
{
    public static partial class DuelChecks
    {
        private static Duel FreeStart(RidgeMap board)
        {
            var d=Scenario.Open(Arena.Ridge,Side.FarShore,Side.Custodians,RiverSettings(),false,board, freePlacement:false);
            Require(d.Apply(0, Ready) && d.Apply(1,Ready),"free survey deployment");
            return d;
        }

        // SpanFixture places actors directly. Verify physical clearance
        // on the current board before introducing any traffic or observer.
        private static int TerrainStand(Duel d,RidgeMap board,int seat,Hull role,int x,int y)
        {
            Require(d.OpenProjectStand(role,x,y),$"No open {role} stand at {(x,y)} on {board.Code}");
            return d.SpanFixture(seat,role,0,x-OriginX,y-board.MainY);
        }

        // The unchanged seats, commands and disclosed reports do all the work
        // after staging. Never copy the server's dynamic map into a seat.
        public static void FreeTerrain()
        {
            foreach(int seat in new[]{0,1})
            {
                var board=BridgeSurvey(seat!=0);
                int sign=seat==0?-1:1;
                var (lo,hi)=board.NorthBand;
                const int slot=RidgeMap.NorthSite;
                Require(!board.CanBridge(slot,lo-1) && !board.CanBridge(slot,hi+1) &&
                    !board.CanBridge(slot,board.SpanY(RidgeMap.Upstream)),"north band");
                int foot=RidgeBridgePermit.StandX(board,slot,seat,Hull.Worker);
                var d=FreeStart(board); var quiet=FreeStart(board);
                // The public envelope can include unsupported land. Select
                // an off-grid work face by testing the installed steel and
                // both turning pads on a detached copy, then build it live.
                bool Fits(int y)
                {
                    if(!board.CanBridge(slot,y) || !d.OpenProjectStand(Hull.Worker,foot,y)) return false;
                    foreach(int side in new[]{-1,1})
                    foreach(int edge in new[]{-LaneHalfWidth,LaneHalfWidth})
                        if(board.RiverWet(OriginX+side*Bank,y+edge) ||
                            board.Grade(OriginX+side*Bank,y+edge)<=RidgeCoast.Water) return false;
                    var deck=board.WithGround(board.OpenMask|1<<slot,slot,y,0);
                    int west=OriginX-18000,east=OriginX+18000;
                    return RidgeConvoy.Fits(deck,Hull.Heavy,west,y) && RidgeConvoy.Fits(deck,Hull.Heavy,east,y) &&
                        RidgeConvoy.Clear(deck,Hull.Heavy,west,y,east,y) &&
                        RidgeConvoy.Fits(deck,Hull.Worker,OriginX+sign*12000,y+2900) &&
                        RidgeConvoy.Fits(deck,Hull.Heavy,OriginX+sign*RidgeMap.ApproachOffset,y-2100);
                }
                int step=RidgeMap.ReliefPitch/8;
                int spanY=Enumerable.Range(0,(hi-lo)/step+1).Select(k=>seat==0?lo+127+k*step:hi-113-k*step)
                    .First(y=>y>=lo && y<=hi && Fits(y));
                foreach(int s in new[]{-1,1})
                foreach(int edge in new[]{-LaneHalfWidth,LaneHalfWidth})
                    Require(!board.RiverWet(OriginX+s*(RidgeMap.ThirdHalf+1),spanY+edge) &&
                        board.RiverWet(OriginX+s*RidgeMap.ThirdHalf,spanY+edge) &&
                        board.RiverWet(OriginX,spanY+edge) &&
                        board.SupportsTravel(Hull.Worker,OriginX+s*Bank,spanY+edge,
                            OriginX+s*(Bank+Clearance),spanY+edge),
                        $"Unsupported upper approach {board.Code} at {spanY+edge} bank {s}");
                // Survey the actual bank before adding a lookout or
                // moving the gun clear. A valid deck need not have clear
                // ground beyond its footings. Preserve the chosen alignment.
                int Shore(int bank,Hull kind,int y,int clearance)
                {
                    int edge=RidgeBridgePermit.StandX(board,RidgeMap.NorthSite,bank,Hull.Worker);
                    for(int i=0;i<=RidgeMap.BridgeHalfWidth;i+=RidgeMap.ReliefPitch/2)
                    {
                        int x=edge+(bank==0?-1:1)*(clearance+i);
                        if(d.OpenProjectStand(kind,x,y)) return x;
                    }
                    throw new InvalidOperationException($"No clear {kind} approach on {board.Code}, bank {bank} at {y}");
                }
                int crew=TerrainStand(d,board,seat,Hull.Worker,foot,spanY);
                TerrainStand(quiet,board,seat,Hull.Worker,foot,spanY);
                Require(!board.Clear(OriginX-18000,spanY,OriginX+18000,spanY),"upper daylight shortcut");
                Order(d,seat,Maneuver.SiteBridge,crew,RidgeMap.NorthSite,spanY);
                int cost=seat==0?120:150, ticks=seat==0?90:60;
                Advance(d,ticks);Advance(quiet,ticks);
                var v=ShelterPacket(d,seat);
                Require(SeatPacket(quiet.View(1-seat)).SequenceEqual(SeatPacket(d.View(1-seat))) &&
                    v.Layout.SpanY(RidgeMap.NorthSite)==spanY && v.Layout.Open(RidgeMap.NorthSite) && v.Stock==1000-cost,"shelf secrecy");
                d.StageReach(crew,(OriginX+sign*12000,spanY+2900));
                int tank=TerrainStand(d,board,seat,Hull.Heavy,OriginX+sign*18000,spanY);
                var target=(X:OriginX-sign*18000,Y:spanY);
                March(d,seat,tank,target);
                bool used=false;
                int budget=1800;
                while(budget-->0)
                {
                    d.Step();var c=Actor(d,seat,tank);
                    if(Math.Abs(c.X-OriginX)<10000)
                    {
                        Require(Math.Abs(c.Y-spanY)<=3600,"heavy left deck");
                        used=true;
                    }
                    if(At(c,target)) break;
                }
                Require(used && budget>0,"heavy failed northern crossing");
                // A distant compass target must not disclose either construction
                // or collapse. Only scouting changes the other seat's answer.
                int remote=TerrainStand(d,board,1-seat,Hull.Heavy,OriginX-sign*18000,board.MainY+2000);
                var faceDeck=new Directive(Maneuver.Face,remote,OriginX,spanY);
                Require(!d.Apply(1-seat,faceDeck),"facing exposed an unseen deck");
                int watch=spanY+WatchLane;
                var scout=TerrainStand(d,board,1-seat,Hull.Scout,Shore(1-seat,Hull.Scout,watch,0),watch);
                var seen=ShelterPacket(d,1-seat);
                Require(seen.Layout.SpanY(RidgeMap.NorthSite)==spanY && seen.Passages[RidgeMap.NorthSite].Seen && seen.Passages[RidgeMap.NorthSite].Built,"unreported crossing");
                Require(d.Apply(1-seat,faceDeck) && Actor(d,1-seat,remote).FaceY<0,"cannot face scouted deck");
                // Leave the whole deck beyond the scout's live sight.
                // The southern crossing can now be close enough to see it.
                var away=OpenStrip(board,1-seat,RidgeMap.ReliefPitch,Clearance,
                    accept:(x,z)=>Math.Abs(z-spanY)>d.Config.Sight(Hull.Scout)+RidgeMap.BridgeHalfWidth &&
                        d.OpenForStage(scout,x,z));
                d.StageReach(scout,away);
                int siege=TerrainStand(d,board,seat,Hull.Heavy,OriginX+sign*RidgeMap.ApproachOffset,spanY-2100);
                // The T panel aims 1.2 m from the hull, here just inside the deck.
                var across=new Directive(Maneuver.Face,siege,OriginX+sign*9800,spanY-2100);
                Require(d.Apply(seat,across),"cannot face onto commissioned deck");
                Order(d,seat,Maneuver.Breach,siege,RidgeMap.NorthSite);
                Until(d,3*d.Config.Period(Hull.Heavy)+d.Config.CollapseTicks,()=>!d.View(seat).Layout.Open(slot),
                    "Demolition did not breach the northern span");
                Require(ShelterPacket(d,1-seat).Layout.Open(slot),"Hidden collapse disclosed to the other side");
                Require(!d.Apply(seat,new Directive(Maneuver.SiteBridge,crew,slot,board.MainY+13500)),
                    "Relocated a breached crossing");
                Require(Actor(d,seat,siege).State==Work.Idle && !d.Apply(seat,across) && d.Apply(1-seat,faceDeck),
                    "facing ignored a witnessed collapse or exposed it under fog");
                int park=Shore(seat,Hull.Heavy,spanY,board.Scale.Gap(Hull.Worker,Hull.Heavy));
                d.StageReach(siege,(park,spanY));
                d.StageReach(crew,(foot,spanY));
                Order(d,seat,Maneuver.Engineer,crew,RidgeMap.NorthSite);
                Advance(d,ticks);
                Require(ShelterPacket(d,seat).Layout.Open(RidgeMap.NorthSite) && d.View(seat).Stock==1000-2*cost &&
                    d.View(seat).Layout.SpanY(RidgeMap.NorthSite)==spanY,"upper restoration");
                Console.WriteLine($"PASS upper field bridge bank {seat}, {spanY} mm, unseen, heavy crossed, scouted, cut out of sight and restored at reserved footings");
                OpenGrove(seat,board);
                FreeTurns(seat,board);
            }
        }
        private static void OpenGrove(int seat,RidgeMap board)
        {
            var d=FreeStart(board);var control=FreeStart(board);
            int id=CuttingStand(board,seat);
            var g=CuttingPoint(board,id);
            int a=g.Y+g.Depth+2100,b=g.Y;
            int fighter=TerrainStand(d,board,seat,Hull.Patrol,g.X,a);
            TerrainStand(control,board,seat,Hull.Patrol,g.X,a);
            var own=ShelterPacket(d,seat);
            Require(own.Features[id].Seen && !board.Clear(g.X,a,g.X,b) &&
                !d.Apply(1-seat,new Directive(Maneuver.ClearSite,fighter,id)),"screen fixture");
            Order(d,seat,Maneuver.ClearSite,fighter,id);
            int budget=1800;
            while(budget-->0 && !d.View(seat).Layout.Cleared(id)){ d.Step();control.Step(); }
            var v=ShelterPacket(d,seat);
            Require(budget>0 && v.Features[id].Health==0 && v.Layout.Clear(g.X,a,g.X,b) &&
                !v.Layout.Blocked(g.X,g.Y) && !ShelterPacket(d,1-seat).Layout.Cleared(id) &&
                SeatPacket(d.View(1-seat)).SequenceEqual(SeatPacket(control.View(1-seat))),"grove sight or permission");
            var probe=new RidgeSite(-1,seat,Hull.Depot,g.X,g.Y,1,1);
            var unseen=ShelterPacket(d,1-seat).Layout;
            Require(!own.Layout.SiteObstaclesClear(probe) && v.Layout.SiteObstaclesClear(probe) &&
                !unseen.SiteObstaclesClear(probe),"Placement disclosed the clearing to a held or unobserved seat");
            March(d,seat,fighter,(g.X,b));
            Require(d.OrderedNorth(fighter).Length==1,"new ground still detours");
            int door=TerrainStand(d,board,1-seat,Hull.Scout,g.X+1700,b);
            var scouted=ShelterPacket(d,1-seat).Layout;
            Require(scouted.Cleared(id) && scouted.SiteObstaclesClear(probe) &&
                !unseen.SiteObstaclesClear(probe),"Scouting failed to refresh the observing seat alone");
            d.StageReach(door,(OriginX+(seat==0?17000:-17000),board.MainY));
            Require(ShelterPacket(d,1-seat).Layout.Cleared(id),"forgot lawful clearing");
            for(int tick=0;tick<700 && !At(Actor(d,seat,fighter),(g.X,b));tick++)d.Step();
            Require(At(Actor(d,seat,fighter),(g.X,b)),"failed to use cleared grove");
            Console.WriteLine($"PASS grove bank {seat} feature {id}, real attack, unseen packets equal, visible opening, one direct march through centre and stale report");
        }
        private static void FreeTurns(int seat,RidgeMap map)
        {
            var cfg=RiverSettings();
            int speed=cfg.Speed(Hull.Worker,Side.FarShore);
            int reach=cfg.Range(Hull.Patrol)+speed*FrontierCampus.ReactionSeconds;
            int offset=reach/2,station=reach+offset,run=3*reach;
            // A clear centre and two rails do not guarantee that the
            // worker can cross between opposite flanks. Verify both
            // mirrored corridors on public geometry before planning.
            int radius=reach+RidgeBody.Bound(Hull.Patrol,map.Scale)+Battlefield.CornerPad;
            bool Leg(int x0,int y0,int x1,int y1)=>
                RidgeConvoy.Clear(map,Hull.Worker,x0,y0,x1,y1) &&
                RidgeConvoy.Clear(map,Hull.Worker,x1,y1,x0,y0);
            var (x,y)=OpenStrip(map,seat,run,offset+RidgeMap.ReliefPitch,accept:(px,py)=>
            {
                foreach(int side in new[]{-1,1})
                {
                    int north=px+side*(radius-offset),south=px-side*(radius-offset);
                    if(!Leg(px,py-run,north,py-station-radius) ||
                       !Leg(north,py-station-radius,north,py-station+radius) ||
                       !Leg(north,py-station+radius,south,py+station-radius) ||
                       !Leg(south,py+station-radius,south,py+station+radius) ||
                       !Leg(south,py+station+radius,px,py+run)) return false;
                    foreach(int row in new[]{py-station,py+station})
                        if(!RidgeConvoy.Fits(map,Hull.Patrol,px+side*offset,row) ||
                           !map.Clear(px+side*offset,row,px,row) ||
                           !map.FireLine(px+side*offset,row,px,row)) return false;
                }
                return true;
            });
            var from=(X:x,Y:y+run);var to=(X:x,Y:y-run);
            var guns=new List<Contact>();
            Stack<(int X,int Y)>? Plan((int X,int Y) a,(int X,int Y) b)
            {
                var view=new FrontierCampus.Survey(map,cfg,seat,1<<(1-seat),guns.ToArray());
                return FrontierCampus.Plan(view,speed,a.X,a.Y,b.X,b.Y);
            }
            var baseline=map.Route(from.X,from.Y,to.X,to.Y);
            Require(baseline?.Count==1 && Plan(from,to)!.SequenceEqual(baseline),"Unopposed route changed");
            foreach(int side in new[]{-1,1})
            {
                guns.Clear();
                Contact Gun(int dx,int dy)=>new Contact{Seat=1-seat,Kind=Hull.Patrol,Health=100,X=x+dx,Y=y+dy};
                guns.Add(Gun(side*offset,station));
                guns.Add(Gun(-side*offset,-station));
                foreach(bool reverse in new[]{false,true})
                {
                    var a=reverse?to:from; var b=reverse?from:to;
                    var path=Plan(a,b);
                    Require(path!=null && path.Count>1,$"Missing mixed detour {seat}/{side}/{reverse}");
                    int crossings=0;
                    foreach(var p in path!)
                    {
                        Require(map.Clear(a.X,a.Y,p.X,p.Y) &&
                            RidgeConvoy.Clear(map,Hull.Worker,a.X,a.Y,p.X,p.Y),"Mixed route crossed an obstacle");
                        for(int i=0;i<guns.Count;i++)
                        {
                            var gun=guns[i];
                            if((a.Y<gun.Y)==(p.Y<gun.Y)) continue;
                            double cross=a.X+(double)(p.X-a.X)*(gun.Y-a.Y)/(p.Y-a.Y);
                            Require((cross-gun.X)*(i==0 ? side : -side)< -reach,
                                $"Missed the open side at {gun.X},{gun.Y}: {cross}");
                            crossings|=1<<i;
                        }
                        a=p;
                    }
                    Require(a==b && crossings==3,"Incomplete mixed route");
                }
                guns.Add(Gun(0,run));
                Require(Plan(from,to)==null && Plan(to,from)==null,"A covered terminal allowed a trip");
            }
            Console.WriteLine($"PASS open ground bank {seat}, both mixed detours in both directions, held at a covered terminal");
        }
    }
}
