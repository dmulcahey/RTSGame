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
                var board=RidgeMap.Generate(68231,seat!=0);
                int sign=seat==0?-1:1;
                int lo=board.MainY-RidgeMap.NorthReach+RidgeMap.BridgeHalfWidth,hi=board.BypassY-2*RidgeMap.BridgeHalfWidth;
                Require(board.CanBridge(RidgeMap.NorthSite,lo) && board.CanBridge(RidgeMap.NorthSite,hi) &&
                    !board.CanBridge(RidgeMap.NorthSite,lo-1)&&!board.CanBridge(RidgeMap.NorthSite,hi+1),"north band");
                foreach(int y in new[]{lo,hi})
                foreach(int s in new[]{-1,1})
                foreach(int edge in new[]{-3600,3600})
                    Require(!board.RiverWet(OriginX+s*10001,y+edge) && board.RiverWet(OriginX,y+edge) &&
                        board.Grade(OriginX+s*10000,y+edge)==0,"upper bank approach");
                int spanY=seat==0?lo+127:hi-913;
                int dy=spanY-board.SpanY(RidgeMap.NorthSite);
                var d=FreeStart(board); var quiet=FreeStart(board);
                int crew=d.SpanFixture(seat,Hull.Worker,RidgeMap.NorthSite,sign*RidgeMap.ApproachOffset,dy);
                quiet.SpanFixture(seat,Hull.Worker,RidgeMap.NorthSite,sign*RidgeMap.ApproachOffset,dy);
                Require(!board.Clear(OriginX-18000,spanY,OriginX+18000,spanY),"upper daylight shortcut");
                Order(d,seat,Maneuver.SiteBridge,crew,RidgeMap.NorthSite,spanY);
                int cost=seat==0?120:150, ticks=seat==0?90:60;
                Advance(d,ticks);Advance(quiet,ticks);
                var v=ShelterPacket(d,seat);
                Require(SeatPacket(quiet.View(1-seat)).SequenceEqual(SeatPacket(d.View(1-seat))) &&
                    v.Layout.SpanY(RidgeMap.NorthSite)==spanY && v.Layout.Open(RidgeMap.NorthSite) && v.Stock==1000-cost,"shelf secrecy");
                d.StageReach(crew,(OriginX+sign*12000,spanY+2900));
                int tank=d.SpanFixture(seat,Hull.Heavy,RidgeMap.NorthSite,sign*18000,dy);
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
                int remote=d.SpanFixture(1-seat,Hull.Heavy,0,-sign*18000,2000);
                var faceDeck=new Directive(Maneuver.Face,remote,OriginX,spanY);
                Require(!d.Apply(1-seat,faceDeck),"facing exposed an unseen deck");
                var scout=d.SpanFixture(1-seat,Hull.Scout,RidgeMap.NorthSite,-sign*15500,dy+3000);
                var seen=ShelterPacket(d,1-seat);
                Require(seen.Layout.SpanY(RidgeMap.NorthSite)==spanY && seen.Passages[RidgeMap.NorthSite].Seen && seen.Passages[RidgeMap.NorthSite].Built,"unreported crossing");
                Require(d.Apply(1-seat,faceDeck) && Actor(d,1-seat,remote).FaceY<0,"cannot face scouted deck");
                d.StageReach(scout,(OriginX-sign*16300,board.MainY-2000));
                int siege=d.SpanFixture(seat,Hull.Heavy,RidgeMap.NorthSite,sign*RidgeMap.ApproachOffset,dy-2100);
                // The T panel aims 1.2 m from the hull, here just inside the deck.
                var across=new Directive(Maneuver.Face,siege,OriginX+sign*9800,spanY-2100);
                Require(d.Apply(seat,across),"cannot face onto commissioned deck");
                Order(d,seat,Maneuver.Breach,siege,RidgeMap.NorthSite);
                Advance(d,55);
                Require(!ShelterPacket(d,seat).Layout.Open(RidgeMap.NorthSite) && ShelterPacket(d,1-seat).Layout.Open(RidgeMap.NorthSite) &&
                    !d.Apply(seat,new Directive(Maneuver.SiteBridge,crew,RidgeMap.NorthSite,board.MainY+13500)),"lost deck, stale visibility or relocation");
                Require(Actor(d,seat,siege).State==Work.Idle && !d.Apply(seat,across) && d.Apply(1-seat,faceDeck),
                    "facing ignored a witnessed collapse or exposed it under fog");
                d.StageReach(siege,(OriginX+sign*15500,spanY));
                d.StageReach(crew,(OriginX+sign*RidgeMap.ApproachOffset,spanY));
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
            var g=CuttingBody(board,id);
            int a=g.Y+g.Depth+2100,b=g.Y;
            int fighter=d.SpanFixture(seat,Hull.Patrol,0,g.X-OriginX,a-board.MainY);
            control.SpanFixture(seat,Hull.Patrol,0,g.X-OriginX,a-board.MainY);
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
            int door=d.SpanFixture(1-seat,Hull.Scout,0,g.X+1700-OriginX,b-board.MainY);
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
            var (x,y)=OpenStrip(map,seat,run,offset+RidgeMap.ReliefPitch,accept:(px,py)=>
            {
                foreach(int side in new[]{-1,1})
                foreach(int row in new[]{py-station,py+station})
                    if(!map.Clear(px+side*offset,row,px,row) ||
                       !map.FireLine(px+side*offset,row,px,row)) return false;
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
                        Require(map.Clear(a.X,a.Y,p.X,p.Y),"Mixed route crossed an obstacle");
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
