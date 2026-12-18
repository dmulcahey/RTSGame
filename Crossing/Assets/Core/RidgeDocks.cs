#nullable enable
using System.Collections.Generic;

namespace Crossing
{
    public static partial class RidgeSiting
    {
        // Orders and contacts use the waterline. Navigation and collision
        // use the centre of the complete structure, including its dry apron.
        private const int PierOffset=(RidgeCoast.WetLength-RidgeCoast.DryLength)/2;

        public static RidgeSite Site(RidgeMap map,int id,int seat,Hull kind,int x,int y)
        {
            if(kind!=Hull.Dock) return new RidgeSite(id,seat,kind,x,y);
            if(map.Coast==null || !map.Coast.TryDock(x,y,out var shore))
                return new RidgeSite(id,seat,kind,x,y,0,0);
            var box=shore.DockBounds;
            var centre=shore.At(PierOffset);
            return new RidgeSite(id,seat,kind,centre.X,centre.Y,(box.R-box.L)/2,(box.B-box.T)/2);
        }

        // Packet readers know only the remembered centre. Validate the
        // exact inverse before using it, including on a differently facing bank.
        public static bool TryShore(RidgeMap map,RidgeSite site,out ShoreSite shore)
        {
            shore=default;
            return site.Kind==Hull.Dock && map.Coast!=null &&
                map.Coast.TryDock(site.X,site.Y,out shore,PierOffset) &&
                shore.At(PierOffset)==(site.X,site.Y);
        }

        public static bool FitsDock(RidgeMap map,RidgeSite site)
        {
            if(!map.FreePlacement || (uint)site.Seat>=RidgeMap.Players ||
                !TryShore(map,site,out var shore)) return false;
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
                }
                yield break;
            }
            for(int i=0;i<RidgeSite.Faces;i++)
            {
                var p=site.Approach(i);
                if(!map.Blocked(p.X,p.Y) && map.Visible(p.X,p.Y,site.X,site.Y)) yield return p;
            }
        }
    }

    public sealed partial class Duel
    {
        private static void FaceOffshore(Unit actor,ShoreSite shore)
        {
            actor.FaceX=shore.DX*1000;
            actor.FaceY=shore.DY*1000;
        }

        private bool LaunchDoor(Unit dock,out (int X,int Y) exit)
        {
            exit=default;
            if(layout.Coast==null || !layout.Coast.TryDock(Round(dock.X),Round(dock.Y),out var shore) ||
                SkimmerInbound(dock,shore) || !SeaLaunch(dock,shore) ||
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
            var map=TravelFor(seat);
            var a=site.Berth;
            var b=site.Exit;
            if(!RidgeFleet.Clear(map,seat,a.X,a.Y,b.X,b.Y)) return false;
            bool Free((int X,int Y) p,bool ordered)
            {
                var turn=p;
                if(ordered)
                {
                    var route=RidgeFleet.Plan(map,b.X,b.Y,p.X,p.Y,seat);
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
                foreach(var other in units)
                {
                    if(other==owner || other==newborn || other.Health<=0 || !RidgeStats.Marine(other.Kind)) continue;
                    if(other.Seat!=seat && !RidgeVisible(seat,other)) continue;
                    if(HullConflict(other,a.X,a.Y,b.X,b.Y) || HullConflict(other,b.X,b.Y,turn.X,turn.Y)) return false;
                    if(other.Seat!=seat) continue;
                    if(RidgeFleet.Obstructs(p.X,p.Y,other.TargetX,other.TargetY,other.TargetX,other.TargetY)) return false;
                    if(ordered || other.Kind!=Hull.Skimmer || other.NodeId<0 ||
                       other.State is not (Work.Gather or Work.Return)) continue;
                    // Do not park across a working boat's next approach,
                    // even if it is still loading while this ship launches.
                    var source=layout.Site(other.NodeId);
                    if(RidgeFleet.Obstructs(p.X,p.Y,b.X,b.Y,source.X,source.Y) ||
                       other.Returning && RidgeFleet.Obstructs(p.X,p.Y,b.X,b.Y,other.X,other.Y)) return false;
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
            return false;
        }

        private void Launch(Unit dock,Unit ship)
        {
            // LaunchDoor checked this departure immediately before RidgeAdd.
            // The ship leaves via the mouth before turning toward the goal.
            if(layout.Coast==null || !layout.Coast.TryDock(Round(dock.X),Round(dock.Y),out var shore)) return;
            FaceOffshore(ship,shore);
            if(Departure(dock,shore,out var p,ship) && SeaRoute(ship,p.X,p.Y)) ship.State=Work.Move;
        }
    }
}
