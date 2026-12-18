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
                SkimmerInbound(dock) || !SeaLaunch(dock,shore)) return false;
            exit=shore.Berth;
            return true;
        }

        private void Launch(Unit dock,Unit ship)
        {
            // LaunchDoor already certified the hull at this berth. SeaRoute
            // takes it through the mouth before turning toward any waypoint.
            if(layout.Coast==null || !layout.Coast.TryDock(Round(dock.X),Round(dock.Y),out var shore)) return;
            FaceOffshore(ship,shore);
            bool Sail((int X,int Y) p)
            {
                if(Assigned(ship,p.X,p.Y) || !SeaRoute(ship,p.X,p.Y)) return false;
                ship.State=Work.Move;
                return true;
            }
            if(dock.HasRally && Sail((dock.RallyX,dock.RallyY))) return;

            // Keep the slip free for the next launch. Spread idle hulls by
            // their actual clearance, without claiming hidden traffic.
            const int pitch=RidgeFleet.Separation;
            for(int rank=1;rank<=3;rank++)
            {
                int distance=RidgeCoast.ExitDistance+rank*pitch;
                if(Sail(shore.At(distance))) return;
                for(int side=1;side<=rank;side++)
                    if(Sail(shore.At(distance,side*pitch)) || Sail(shore.At(distance,-side*pitch))) return;
            }
            Sail(shore.Exit);
        }
    }
}
