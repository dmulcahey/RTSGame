#nullable enable
using System.Collections.Generic;
using System;
using System.Linq;

namespace Crossing
{
    public static partial class RidgeSiting
    {
        // Orders and contacts use the waterline. Navigation and collision
        // use the centre of the complete structure, including its dry apron.
        public static RidgeSite Site(RidgeMap map,int id,int seat,Hull kind,int x,int y,int heading=0)
        {
            if(kind!=Hull.Dock) return new RidgeSite(id,seat,kind,x,y,heading,map.Scale);
            if(!DirectiveCodec.Bearing(heading) || !map.Coast.TryDock(x,y,out var pier,heading:heading))
                return new RidgeSite(id,seat,kind,x,y,0,0,scale:map.Scale);
            var center=pier.At(pier.Pier.Offset);
            return new RidgeSite(id,seat,kind,center.X,center.Y,heading,map.Scale);
        }

        // Packet readers know only the remembered centre. Validate the
        // exact inverse before using it, including on a differently facing bank.
        public static bool TryShore(RidgeMap map,RidgeSite site,out ShoreSite shore)
        {
            shore=default;
            if(site.Kind!=Hull.Dock) return false;
            int offset=map.Coast.Pier.Offset;
            var p=site.ToWorld(0,offset);
            return map.Coast.TryDock(p.X,p.Y,out shore,heading:site.Heading) &&
                shore.At(offset)==(site.X,site.Y);
        }

        public static bool FitsDock(RidgeMap map,RidgeSite site)
        {
            if(!map.FreePlacement || (uint)site.Seat>=RidgeCapacity.Participants ||
                !TryShore(map,site,out var shore)) return false;
            var size=map.Scale.Site(Hull.Dock);
            return site.LocalHalfX==size.HalfX && site.LocalHalfY==size.HalfY &&
                map.SiteObstaclesClear(site) && RidgeFleet.ServiceSlip(map,shore,site) &&
                DryApron(map,shore) && WorkFaces(map,site).Any();
        }

        // Both shells occupy the same dry sill. Their deck is tied to the
        // tide, not the natural height of a lot centre in the wet slip.
        // Bound the entire clipped plate, including interior ridge vertices.
        internal static bool DryApron(RidgeMap map,ShoreSite shore)
        {
            var pier=shore.Pier;
            var sill=shore.Strip(-pier.DryLength,-1,pier.DockHalf);
            return sill.Grade(map).High<=RidgeCoast.BankHeight;
        }

        // Price a work stand on the finished footprint: it must stay dry
        // beyond the new wall and admit a worker's full turn at the sill.
        internal static bool DockStand(RidgeMap map,RidgeSite lot,(int X,int Y) q)
        {
            int radius=map.Scale.Wall(Hull.Worker);
            int grade=map.Grade(q.X,q.Y);
            return grade>RidgeCoast.Water && Math.Abs(grade-RidgeCoast.BankHeight)<=RidgeSite.MaxRelief &&
                !lot.IntersectsPath(q.X,q.Y,q.X,q.Y,radius,radius,false) &&
                map.Coast.Dry(q.X,q.Y,radius,radius) &&
                map.GroundPassage(q.X,q.Y,q.X,q.Y,radius,radius,map.TurnGrade(Hull.Worker));
        }

        // Common dry work faces, from the central service point to
        // alternate approaches on each side of the dock apron.
        internal static IEnumerable<(int X,int Y)> DockFaces(ShoreSite shore,int half)
        {
            yield return shore.Service;
            for(int rank=1;rank<=3;rank++)
                for(int sign=-1;sign<=1;sign+=2)
                    yield return shore.At(-shore.Pier.ServiceDistance,sign*rank*half/4);

            // A cliff can block the quarter-width stations but leave a
            // shelf between them or beside the apron. Sample the survey
            // half-cells at the same stand-off, stopping short of water.
            var pier=shore.Pier;
            int side=half+(pier.ServiceDistance-pier.DryLength);
            const int pitch=RidgeMap.ReliefPitch/2;
            for(int across=pitch/2;across<half;across+=pitch)
            {
                if(across==half/4 || across==half/2 || across==3*half/4) continue;
                for(int sign=-1;sign<=1;sign+=2)
                    yield return shore.At(-pier.ServiceDistance,sign*across);
            }
            for(int back=pitch/2;back<=pier.DryLength;back+=pitch)
                for(int sign=-1;sign<=1;sign+=2)
                    yield return shore.At(-back,sign*side);
        }

        // Check the same surveyed lip at the ordinary one-degree aiming
        // increment. The crew, clearance and launch remain caller checks.
        internal static IEnumerable<ShoreSite> ObliqueDocks(RidgeMap map,ShoreSite pier)
        {
            const int degree=RidgeHeading.Turn/360;
            for(int delta=degree;delta<RidgeHeading.QuarterTurn;delta+=degree)
                for(int side=-1;side<=1;side+=2)
                {
                    int heading=(pier.Heading+side*delta+RidgeHeading.Turn)%RidgeHeading.Turn;
                    if(map.Coast.TryDock(pier.X,pier.Y,out var turned,heading:heading) &&
                        turned.Region==pier.Region) yield return turned;
                }
        }

        // Dispatch and preview must agree on the same reachable work face.
        internal static IEnumerable<(int X,int Y)> WorkFaces(RidgeMap map,RidgeSite site)
        {
            if(site.Kind==Hull.Dock)
            {
                if(TryShore(map,site,out var shore))
                {
                    foreach(var p in DockFaces(shore,site.LocalHalfX))
                        if(DockStand(map,site,p) && RidgeConvoy.Fits(map,Hull.Worker,p.X,p.Y) &&
                            map.Visible(p.X,p.Y,shore.X,shore.Y)) yield return p;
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
            var axis=shore.At(1000000);
            SetHull(actor,axis.X-shore.X,axis.Y-shore.Y);
            if(actor.Kind==Hull.Dock) actor.Heading=shore.Heading;
        }

        private bool LaunchDoor(Unit dock,out (int X,int Y) exit)
        {
            exit=default;
            if(!layout.Coast.TryDock(dock.MapX,dock.MapY,out var shore,heading:dock.Heading) ||
                BerthClaimed(dock,dock.Id,shore) || !SeaLaunch(dock,shore) ||
                !Departure(dock,shore,out _)) return false;
            exit=shore.Berth;
            return true;
        }

        private static List<(int X,int Y)>? KnownSlipSources(RidgeMap chart,RidgeConfig rules,
            int seat,ShoreSite site,Func<int,bool> hasStock)
        {
            List<(int X,int Y)>? sources=null;
            var mouth=site.Exit;
            for(int node=chart.DrySites;node<chart.SiteTotal;node++)
            {
                if(!chart.Active(rules,node) || !chart.TrySite(node,out var source) ||
                    !RidgeFleet.InApproach(site,source.X,source.Y) || !hasStock(node)) continue;
                // A surveyed deposit can still be covered by a completed
                // pier. Only a usable direct service leg reserves parking.
                if(!RidgeFleet.Navigable(chart,source.X,source.Y,seat) ||
                    !RidgeFleet.Clear(chart,seat,mouth.X,mouth.Y,source.X,source.Y)) continue;
                (sources??=new()).Add((source.X,source.Y));
            }
            return sources;
        }

        private static bool BlocksSlipService(ShoreSite site,(int X,int Y) stop,double x,double y)
        {
            var mouth=site.Exit;
            return RidgeFleet.Obstructs(stop.X,stop.Y,mouth.X,mouth.Y,x,y,site.Marine.Separation);
        }

        private static bool KeepsSlipSourcesClear(ShoreSite site,(int X,int Y) stop,List<(int X,int Y)>? sources)
        {
            if(sources==null) return true;
            foreach(var source in sources)
                if(BlocksSlipService(site,stop,source.X,source.Y)) return false;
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
            if(owner.Kind==Hull.Dock && owner.HasRally)
            {
                goal=(owner.RallyX,owner.RallyY);
                return RidgeFleet.Plan(map,b.X,b.Y,goal.X,goal.Y,seat,game:this)!=null;
            }
            // A Skimmer that yielded to this launch may temporarily have
            // no task. Its disclosed working approach stays open.
            var sources=KnownSlipSources(map,Config,seat,site,
                node=>ReportedReading(seat,node,false,false,default).Amount>0);
            bool Free((int X,int Y) p)
            {
                if(!RidgeFleet.Clear(map,seat,b.X,b.Y,p.X,p.Y)) return false;
                foreach(var building in map.Structures)
                    if(RidgeSiting.TryShore(map,building,out var slip) &&
                       RidgeFleet.InApproach(slip,p.X,p.Y)) return false;
                if(BlockedApproach(site,owner,newborn,p)) return false;
                var parking=new VesselPlans(this,seat,p);
                for(var other=parking.Next();other!=null;other=parking.Next())
                {
                    BerthPlanVisited();
                    if(other==owner || other==newborn || other.Health<=0 || !RidgeStats.Marine(other.Kind)) continue;
                    if(RidgeFleet.Obstructs(p.X,p.Y,other.TargetX,other.TargetY,other.TargetX,other.TargetY,separation)) return false;
                }
                var trips=new VesselPlans(this,seat);
                for(var other=trips.Next();other!=null;other=trips.Next())
                {
                    BerthPlanVisited();
                    if(other==owner || other==newborn || other.Health<=0 || other.Kind!=Hull.Skimmer ||
                       other.NodeId<0 || other.State is not (Work.Gather or Work.Return)) continue;
                    // Do not park across a working boat's next approach,
                    // even if it is still loading while this ship launches.
                    var source=layout.Site(other.NodeId);
                    if(BlocksSlipService(site,p,source.X,source.Y) ||
                       other.Returning && BlocksSlipService(site,p,other.X,other.Y)) return false;
                }
                return true;
            }
            (int X,int Y)? fallback=null;
            foreach(var p in RidgeFleet.ExitOptions(site))
            {
                if(!KeepsSlipSourcesClear(site,p,sources))
                {
                    if(owner.Kind==Hull.Skimmer && fallback==null && Free(p)) fallback=p;
                    continue;
                }
                if(Free(p)) { goal=p; return true; }
            }
            if(fallback is { } stop) { goal=stop; return true; }
            if(owner.Kind==Hull.Dock && !BerthClaimed(owner,owner.Id))
            {
                // A clear slip can launch to its mouth when there is no
                // off-lane parking. An inbound load already owns the mouth
                // for its whole trip, so keep the paid ticket until it clears.
                goal=b;
                return true;
            }
            return false;
        }

        private void Launch(Unit dock,Unit ship)
        {
            // LaunchDoor checked this departure immediately before RidgeAdd.
            // The ship leaves via the mouth before turning toward the goal.
            if(!layout.Coast.TryDock(dock.MapX,dock.MapY,out var shore,heading:dock.Heading)) return;
            FaceOffshore(ship,shore);
            if(Departure(dock,shore,out var p,ship) && SeaRoute(ship,p.X,p.Y)) ship.State=Work.Move;
        }
    }
}
