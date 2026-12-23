#nullable enable
using System.Collections.Generic;

namespace Crossing
{
    public static partial class RidgeSiting
    {
        // Orders and contacts use the waterline. Navigation and collision
        // use the centre of the complete structure, including its dry apron.
        public static RidgeSite Site(RidgeMap map,int id,int seat,Hull kind,int x,int y,int heading=0,int? bank=null)
        {
            if(map.WorldScale)
            {
                if(kind!=Hull.Dock) return new RidgeSite(true,id,seat,kind,x,y,heading,map.Scale,bank);
                if(!DirectiveCodec.Bearing(heading) || map.Coast==null || !map.Coast.TryDock(x,y,out var pier,heading:heading))
                    return new RidgeSite(id,seat,kind,x,y,0,0,worldScale:true,scale:map.Scale,bank:bank);
                var center=pier.At(pier.Pier.Offset);
                return new RidgeSite(true,id,seat,kind,center.X,center.Y,heading,map.Scale,bank);
            }
            if(kind!=Hull.Dock) return new RidgeSite(id,seat,kind,x,y,bank);
            if(map.Coast==null || !map.Coast.TryDock(x,y,out var shore))
                return new RidgeSite(id,seat,kind,x,y,0,0,bank:bank);
            var box=shore.DockBounds;
            var centre=shore.At(shore.Pier.Offset);
            return new RidgeSite(id,seat,kind,centre.X,centre.Y,(box.R-box.L)/2,(box.B-box.T)/2,bank:bank);
        }

        // Packet readers know only the remembered centre. Validate the
        // exact inverse before using it, including on a differently facing bank.
        public static bool TryShore(RidgeMap map,RidgeSite site,out ShoreSite shore)
        {
            shore=default;
            int offset=RidgePier.For(map.WorldScale,map.Scale).Offset;
            if(map.WorldScale)
            {
                if(site.Kind!=Hull.Dock || !site.WorldScale || map.Coast==null) return false;
                var p=site.ToWorld(0,offset);
                return map.Coast.TryDock(p.X,p.Y,out shore,heading:site.Heading) &&
                    shore.At(offset)==(site.X,site.Y);
            }
            return site.Kind==Hull.Dock && map.Coast!=null &&
                map.Coast.TryDock(site.X,site.Y,out shore,offset) &&
                shore.At(offset)==(site.X,site.Y);
        }

        public static bool FitsDock(RidgeMap map,RidgeSite site)
        {
            if(!map.FreePlacement || (uint)site.Seat>=RidgeCapacity.Participants ||
                !TryShore(map,site,out var shore)) return false;
            if(map.WorldScale)
            {
                var size=map.Scale.Site(Hull.Dock);
                return site.LocalHalfX==size.HalfX && site.LocalHalfY==size.HalfY &&
                    map.SiteObstaclesClear(site);
            }
            var b=shore.DockBounds;
            if(site.HalfX!=(b.R-b.L)/2 || site.HalfY!=(b.B-b.T)/2 ||
                !map.SiteObstaclesClear(site) || map.Blocked(shore.Service.X,shore.Service.Y)) return false;

            // Protect both launch corridors. A new pier must not seal off
            // a previously commissioned pier across a narrow inlet.
            if(!RidgeFleet.Clear(map,-1,shore.Berth.X,shore.Berth.Y,shore.Exit.X,shore.Exit.Y)) return false;
            foreach(var existing in map.Structures)
            {
                if(!TryShore(map,existing,out var other)) continue;
                var channel=other.Bounds(RidgeCoast.BerthDistance-RidgeCoast.HullRadius,
                    RidgeCoast.ExitDistance+RidgeCoast.HullRadius,RidgeCoast.HullRadius);
                if(b.L<=channel.R && b.R>=channel.L && b.T<=channel.B && b.B>=channel.T) return false;
            }
            return true;
        }

        // Dispatch and preview must agree on the same reachable work face.
        internal static IEnumerable<(int X,int Y)> WorkFaces(RidgeMap map,RidgeSite site)
        {
            if(site.Kind==Hull.Dock)
            {
                if(TryShore(map,site,out var shore))
                {
                    var p=shore.Service;
                    if(!map.Blocked(p.X,p.Y) && map.Visible(p.X,p.Y,shore.X,shore.Y)) yield return p;
                    if(map.WorldScale)
                        for(int rank=1;rank<=3;rank++)
                            for(int sign=-1;sign<=1;sign+=2)
                            {
                                var side=shore.At(-shore.Pier.ServiceDistance,sign*rank*site.LocalHalfX/4);
                                if(!map.Blocked(side.X,side.Y) && map.Visible(side.X,side.Y,shore.X,shore.Y))
                                    yield return side;
                            }
                }
                yield break;
            }
            foreach(var p in site.WorkFrontage(map)) yield return p;
        }
    }

    public sealed partial class Duel
    {
        private void FaceOffshore(Unit actor,ShoreSite shore)
        {
            if(shore.WorldScale)
            {
                var axis=shore.At(1000000);
                SetHull(actor,axis.X-shore.X,axis.Y-shore.Y);
                if(actor.Kind==Hull.Dock) actor.Heading=shore.Heading;
                return;
            }
            actor.FaceX=shore.DX*1000;
            actor.FaceY=shore.DY*1000;
        }

        private bool LaunchDoor(Unit dock,out (int X,int Y) exit)
        {
            exit=default;
            if(layout.Coast==null || !layout.Coast.TryDock(dock.MapX,dock.MapY,out var shore,heading:dock.Heading) ||
                (!layout.WorldScale && SkimmerInbound(dock,shore)) || !SeaLaunch(dock,shore) ||
                !Departure(dock,shore,out _)) return false;
            exit=shore.Berth;
            return true;
        }

        // Check before consuming the ticket. Reuse the same test for a
        // collector clearing its berth after the last receipt. Only friendly
        // plans and currently visible bodies can influence the departure.
        private bool Departure(Unit owner,ShoreSite site,out (int X,int Y) goal,Unit? newborn=null)
        {
            goal=default;
            int seat=owner.Seat;
            int separation=site.Marine.Separation;
            var map=TravelFor(seat);
            var b=site.Exit;
            if(!RidgeFleet.CanLaunch(map,site,seat)) return false;
            // A manual launch rally is exact. Hold the paid order if the
            // requested route cannot be reached. Another boat's future
            // intention is never a physical obstruction in this decision.
            if(layout.WorldScale && owner.Kind==Hull.Dock && owner.HasRally)
            {
                goal=(owner.RallyX,owner.RallyY);
                return RidgeFleet.Plan(map,b.X,b.Y,goal.X,goal.Y,seat,game:this)!=null;
            }
            bool Free((int X,int Y) p,bool ordered)
            {
                var turn=p;
                if(ordered)
                {
                    var route=RidgeFleet.Plan(map,b.X,b.Y,p.X,p.Y,seat,game:this);
                    if(route==null) return false;
                    if(route.Count>0) turn=route.Peek();
                }
                else
                {
                    if(!RidgeFleet.Clear(map,seat,b.X,b.Y,p.X,p.Y)) return false;
                    foreach(var building in map.Structures)
                        if(RidgeSiting.TryShore(map,building,out var slip) &&
                           RidgeFleet.InApproach(slip,p.X,p.Y)) return false;
                }
                if(BlockedApproach(site,owner,newborn,turn)) return false;
                var parking=new VesselPlans(this,seat,p);
                for(var other=parking.Next();other!=null;other=parking.Next())
                {
                    BerthPlanVisited();
                    if(other==owner || other==newborn || other.Health<=0 || !RidgeStats.Marine(other.Kind)) continue;
                    if(RidgeFleet.Obstructs(p.X,p.Y,other.TargetX,other.TargetY,other.TargetX,other.TargetY,separation)) return false;
                }
                if(ordered) return true;
                var trips=new VesselPlans(this,seat);
                for(var other=trips.Next();other!=null;other=trips.Next())
                {
                    BerthPlanVisited();
                    if(other==owner || other==newborn || other.Health<=0 || other.Kind!=Hull.Skimmer ||
                       other.NodeId<0 || other.State is not (Work.Gather or Work.Return)) continue;
                    // Do not park across a working boat's next approach,
                    // even if it is still loading while this ship launches.
                    var source=layout.Site(other.NodeId);
                    if(RidgeFleet.Obstructs(p.X,p.Y,b.X,b.Y,source.X,source.Y,separation) ||
                       other.Returning && RidgeFleet.Obstructs(p.X,p.Y,b.X,b.Y,other.X,other.Y,separation)) return false;
                }
                return true;
            }
            if(owner.Kind==Hull.Dock && owner.HasRally && Free((owner.RallyX,owner.RallyY),true))
            {
                goal=(owner.RallyX,owner.RallyY);
                return true;
            }
            foreach(var p in RidgeFleet.ExitOptions(site))
                if(Free(p,false)) { goal=p; return true; }
            if(layout.WorldScale && owner.Kind==Hull.Dock)
            {
                // Lack of an automatic parking spot cannot prevent a paid
                // launch along a physically empty slip. Stop at its mouth.
                goal=b;
                return true;
            }
            return false;
        }

        private void Launch(Unit dock,Unit ship)
        {
            // LaunchDoor checked this departure immediately before RidgeAdd.
            // The ship leaves via the mouth before turning toward the goal.
            if(layout.Coast==null || !layout.Coast.TryDock(dock.MapX,dock.MapY,out var shore,heading:dock.Heading)) return;
            FaceOffshore(ship,shore);
            if(Departure(dock,shore,out var p,ship) && SeaRoute(ship,p.X,p.Y)) ship.State=Work.Move;
        }
    }
}
