#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using static Crossing.RidgeLayout;

namespace Crossing
{
    public static partial class DuelChecks
    {
        // The fixture places actors directly. Verify physical clearance
        // on the current board before introducing any traffic or observer.
        private static int TerrainStand(Duel d,RidgeMap board,int seat,Hull role,int x,int y)
        {
            Require(d.OpenProjectStand(role,x,y),$"No open {role} stand at {(x,y)} on {board.Code}");
            return d.StageCrossingActor(seat,role,x,y);
        }

        // The unchanged seats, commands and disclosed reports do all the work
        // after staging. Never copy the server's dynamic map into a seat.
        public static void FreeTerrain()
        {
            foreach(int seat in new[]{0,1})
            {
                // Keep an exact, non-sampled order as a separate control
                // from the generated suggestions in the specialist suite.
                int sign=seat==0 ? -1 : 1;
                int displacement=seat==0 ? 127 : -113;
                bool Suitable(RidgeMap m,int id)
                {
                    var span=m.Spans[id];
                    int y=span.Y+displacement;
                    if(span.Y!=span.TY || !m.CanBridge(id,y,y)) return false;
                    var deck=m.WithGround(m.OpenMask.With(id),id,y,m.ClearedMask,farY:y);
                    var a=CrewStand(deck,id,0,Hull.Heavy);
                    var b=CrewStand(deck,id,1,Hull.Heavy);
                    var face=CrewStand(deck,id,seat);
                    return RidgeConvoy.Fits(m,Hull.Worker,face.X,face.Y) &&
                        RidgeConvoy.Clear(deck,Hull.Heavy,a.X,a.Y,b.X,b.Y) &&
                        !RidgeConvoy.Clear(m,Hull.Heavy,a.X,a.Y,b.X,b.Y);
                }
                var board=PassageBoard(m=>FieldSlot(m,k=>Suitable(m,k))>=0,
                    "supported off-grid heavy crossing",true).WithPrivateDeposits();
                int slot=FieldSlot(board,k=>Suitable(board,k));
                int spanY=board.SpanNearY(slot)+displacement;
                var (lo,hi)=board.BridgeBand(slot);
                Require(!board.CanBridge(slot,lo-1,lo-1) && !board.CanBridge(slot,hi+1,hi+1),
                    "Unbounded field landing");
                var d=CrossingMatch(board,RiverSettings()); var quiet=CrossingMatch(board,RiverSettings());
                var proposed=board.WithGround(board.OpenMask.With(slot),slot,spanY,board.ClearedMask,farY:spanY);
                var foot=CrewStand(proposed,slot,seat);
                var start=CrewStand(proposed,slot,seat,Hull.Heavy);
                var target=CrewStand(proposed,slot,1-seat,Hull.Heavy);
                int cx=board.SpanX(slot),gap=board.GapHalf(slot);
                // A parked unit must be beyond the real steel and outside
                // the withdrawal path. Verify the actual moving footprint.
                (int X,int Y) Park(int id,int end)
                {
                    var anchor=proposed.BridgeAnchor(slot,end);
                    int step=RidgeMap.ReliefPitch;
                    for(int n=1;n<=16;n++)
                    foreach(int side in new[]{-1,1})
                    {
                        var at=(X:anchor.X+(end==0 ? -1 : 1)*n*step,
                            Y:anchor.Y+side*(board.FullHalfWidth(slot)+n*step));
                        if(d.OpenForStage(id,at.X,at.Y)) return at;
                    }
                    throw new InvalidOperationException($"No open stand by {board.Code} crossing {slot}");
                }
                int crew=TerrainStand(d,board,seat,Hull.Worker,foot.X,foot.Y);
                TerrainStand(quiet,board,seat,Hull.Worker,foot.X,foot.Y);
                string predicate=$"FreeTerrain/span/{seat}";
                int cost=seat==0?120:150, ticks=seat==0?90:60;
                using (Scenario.TimedGameplay(d,predicate+"/construction","TRAIL.DuelChecks.TrailChecks.FreeTerrain"))
                {
                    VerifyAnchorOrder(board,crew,slot,spanY,spanY);
                    CheckPermit(d,seat,RidgeBridgePermit.Place(board,crew,slot,spanY,spanY),true);
                    Advance(d,ticks);
                }
                using (Scenario.TimedGameplay(quiet,predicate+"/control","TRAIL.DuelChecks.TrailChecks.FreeTerrain"))
                    Advance(quiet,ticks);

                using (Scenario.TimedGameplay(d,predicate+"/crossing-and-repair","TRAIL.DuelChecks.TrailChecks.FreeTerrain"))
                {
                    var v=ShelterPacket(d,seat);
                    Require(SeatPacket(quiet.View(1-seat)).SequenceEqual(SeatPacket(d.View(1-seat))) &&
                        v.Layout.SpanNearY(slot)==spanY && v.Layout.SpanFarY(slot)==spanY &&
                        v.Layout.Open(slot) && v.Stock==1000-cost,"shelf secrecy");
                    d.StageReach(crew,Park(crew,seat));
                    int tank=TerrainStand(d,board,seat,Hull.Heavy,start.X,start.Y);
                    March(d,seat,tank,target);
                    bool used=false;
                    int budget=Rate*((Math.Abs(target.X-start.X)/Actor(d,seat,tank).Speed)+5);
                    while(budget-->0)
                    {
                        d.Step();var c=Actor(d,seat,tank);
                        if(Math.Abs(c.X-cx)<gap)
                        {
                            Require(Math.Abs(c.Y-spanY)<=v.Layout.LaneClearance(slot),"heavy left deck");
                            used=true;
                        }
                        if(At(c,target)) break;
                    }
                    Require(used && budget>0,"heavy failed surveyed crossing");
                    d.StageReach(tank,Park(tank,1-seat));
                    var away=OpenStrip(board,RidgeMap.ReliefPitch,Clearance,anchor:board.Pad(d.View(1-seat).HomePad),
                        accept:(x,z)=>Math.Abs(z-spanY)>d.Config.Sight(Hull.Heavy)+board.FullHalfWidth(slot) &&
                            d.OpenProjectStand(Hull.Heavy,x,z));
                    int remote=TerrainStand(d,board,1-seat,Hull.Heavy,away.X,away.Y);
                    var faceDeck=new Directive(Maneuver.Face,remote,cx,spanY);
                    Require(!d.Apply(1-seat,faceDeck),"facing exposed an unseen deck");
                    int scoutX=cx-sign*(gap+board.Scale.Wall(Hull.Scout)+1);
                    int scout=TerrainStand(d,board,1-seat,Hull.Scout,scoutX,spanY);
                    var seen=ShelterPacket(d,1-seat);
                    Require(seen.Layout.SpanY(slot)==spanY && seen.Passages[slot].Seen &&
                        seen.Passages[slot].Built,"unreported crossing");
                    Require(d.Apply(1-seat,faceDeck) && Math.Sign(Actor(d,1-seat,remote).FaceY)==Math.Sign(spanY-away.Y),
                        "cannot face scouted deck");
                    d.StageReach(scout,OpenStrip(board,RidgeMap.ReliefPitch,Clearance,
                        anchor:board.Pad(d.View(1-seat).HomePad),
                        accept:(x,z)=>Math.Abs(z-spanY)>d.Config.Sight(Hull.Scout)+board.FullHalfWidth(slot) &&
                            d.OpenForStage(scout,x,z)));
                    int siegeX=cx+sign*(gap+board.Scale.Wall(Hull.Heavy)+1);
                    int siege=TerrainStand(d,board,seat,Hull.Heavy,siegeX,spanY);
                    var across=new Directive(Maneuver.Face,siege,cx,spanY);
                    Require(d.Apply(seat,across),"cannot face onto commissioned deck");
                    Order(d,seat,Maneuver.Breach,siege,slot);
                    Until(d,30*Rate,()=>!d.View(seat).Layout.Open(slot),"Demolition failed");
                    Require(ShelterPacket(d,1-seat).Layout.Open(slot),"Hidden collapse disclosed to the other side");
                    Require(!d.Apply(seat,RidgeBridgePermit.Place(board,crew,slot,spanY+1,spanY+1)),
                        "Relocated a breached crossing");
                    Require(Actor(d,seat,siege).State==Work.Idle && !d.Apply(seat,across) && d.Apply(1-seat,faceDeck),
                        "facing ignored a witnessed collapse or exposed it under fog");
                    d.StageReach(siege,Park(siege,seat));
                    d.StageReach(crew,foot);
                    Order(d,seat,Maneuver.Engineer,crew,slot);
                    Advance(d,ticks);
                    Require(ShelterPacket(d,seat).Layout.Open(slot) && d.View(seat).Stock==1000-2*cost &&
                        d.View(seat).Layout.SpanY(slot)==spanY,"field restoration");
                    var restored=ShelterPacket(d,seat);
                    ObserveTrail(predicate,
                        new { Seat=seat, Displacement=restored.Layout.SpanNearY(slot)-board.SpanNearY(slot),
                            HeavyCrossed=used, Scouted=seen.Passages[slot].Seen, Restored=restored.Layout.Open(slot),
                            Paid=1000-restored.Stock, ControlTicks=quiet.Tick, Tick=d.Tick });
                    Console.WriteLine($"PASS surveyed field crossing {slot}, seat {seat}, {spanY} mm, heavy, scouting, hidden loss and repair");
                }
                OpenGrove(seat,board);
                FreeTurns(seat,board);
            }
        }
        private static void OpenGrove(int seat,RidgeMap board)
        {
            var d=CrossingMatch(board,RiverSettings());var control=CrossingMatch(board,RiverSettings());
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
            d.StageReach(door,OpenStrip(board,RidgeMap.ReliefPitch,Clearance,anchor:board.Pad(d.View(1-seat).HomePad),
                accept:(x,y)=>Math.Abs(x-g.X)>d.Config.Sight(Hull.Scout)+g.Depth && d.OpenForStage(door,x,y)));
            Require(ShelterPacket(d,1-seat).Layout.Cleared(id),"forgot lawful clearing");
            for(int tick=0;tick<700 && !At(Actor(d,seat,fighter),(g.X,b));tick++)d.Step();
            Require(At(Actor(d,seat,fighter),(g.X,b)),"failed to use cleared grove");
            ObserveTrail($"FreeTerrain/OpenGrove/{seat}",
                new { Seat=seat, Feature=id, Depleted=v.Features[id].Health, OwnerCleared=v.Layout.Cleared(id),
                    Hidden=!unseen.Cleared(id), Scouted=scouted.Cleared(id), Traversed=At(Actor(d,seat,fighter),(g.X,b)),
                    ControlTicks=control.Tick, Tick=d.Tick });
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
            var (x,y)=OpenStrip(map,run,offset+RidgeMap.ReliefPitch,anchor:map.Pad(map.PairedHome(0,seat)),accept:(px,py)=>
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
                var view=new FrontierCampus.Survey(map,cfg,1<<(1-seat),guns.ToArray());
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
