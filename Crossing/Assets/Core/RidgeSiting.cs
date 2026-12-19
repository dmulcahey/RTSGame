#nullable enable
using System;
using System.Buffers;
using System.Collections.Generic;
using System.Linq;

namespace Crossing
{
    // All questions asked before dispatch have a seat report as their only
    // input. Occupation of a hidden lot is resolved by the crew on arrival.
    public static partial class RidgeSiting
    {
        public const int MaxStructures=RidgeConfig.MaxBuildingsPerSide;
        public const int MaxContacts=RidgeMap.Players*(RidgeEconomy.Capacity+MaxStructures);
        public const int MaxRemembered=4*MaxStructures;

        public static bool IsPlacement(Maneuver action) =>
            action is Maneuver.PlaceBase or Maneuver.PlaceDepot or Maneuver.PlaceTower or Maneuver.PlaceDock
                or >= Maneuver.PlaceHall and <= Maneuver.PlaceCrane;
        public static Hull Kind(Maneuver action) => action switch
        {
            Maneuver.PlaceBase => Hull.Base,
            Maneuver.PlaceDepot => Hull.Depot,
            Maneuver.PlaceTower => Hull.Tower,
            Maneuver.PlaceDock => Hull.Dock,
            >= Maneuver.PlaceHall and <= Maneuver.PlaceCrane =>
                Hull.Hall + (action - Maneuver.PlaceHall),
            _ => throw new ArgumentOutOfRangeException(nameof(action))
        };
        public static Maneuver Action(Hull kind) => kind switch
        {
            Hull.Base => Maneuver.PlaceBase,
            Hull.Depot => Maneuver.PlaceDepot,
            Hull.Tower => Maneuver.PlaceTower,
            Hull.Dock => Maneuver.PlaceDock,
            >= Hull.Hall and <= Hull.Crane => Maneuver.PlaceHall + (kind - Hull.Hall),
            _ => throw new ArgumentOutOfRangeException(nameof(kind))
        };

        // Both the authority and the decoder derive support collision
        // from the same permitted pair of reports. The guest never needs
        // the opposing order, inventory, destination or sponsor.
        public static RidgeSite[] Equipment(RidgeMap map,int seat,Side side,CampusReport own,CampusReport away)
        {
            if(own.Phase==SitePhase.None && away.Phase==SitePhase.None) return Array.Empty<RidgeSite>();
            var result=new List<RidgeSite>(3);
            for(int i=0;i<RidgeMap.Players;i++)
            {
                var report=i==seat ? own : away;
                if(report.Phase==SitePhase.None) continue;
                Side faction=i==seat ? side : side==Side.FarShore ? Side.Custodians : Side.FarShore;
                result.Add(report.Footprint(i,faction));
                if(faction==Side.Custodians)
                {
                    bool canCancel=report.Independent && !report.Committed && report.Phase==SitePhase.Seating;
                    if(canCancel) result.Add(CampusReport.Landed(i,map));
                    if(!report.Independent || canCancel) result.Add(CampusReport.Service(i,map));
                }
            }
            return result.ToArray();
        }

        private static Contact? Worker(DuelView v,int id)
        {
            foreach(var c in v.Units)
                if(c.Id==id && c.Seat==v.Seat && c.Kind==Hull.Worker && c.Health>0) return c;
            return null;
        }

        public static int Count(DuelView v,Hull kind,int exceptWorker=0)
        {
            int used=kind is Hull.Workshop or Hull.Radiator ? RidgeActions.InTransit(v,kind) : 0;
            foreach(var c in v.Units)
                if(c.Seat==v.Seat && c.Health>0 && (c.Kind==kind ||
                    c.Placement && c.FoundationId==0 && c.PlannedKind==kind && c.Id!=exceptWorker)) used++;
            return used;
        }

        public static string Ready(DuelView v,int worker,Hull kind)
        {
            if(kind==Hull.Dock && !v.Layout.Coastal) return "This chart has no coast.";
            if(RidgeDesigns.Added(kind))
            {
                string reason=RidgeDesigns.Need(v,kind);
                if(reason.Length!=0) return reason;
            }
            int cap=v.Config.BuildingLimit(kind);
            if(!v.Layout.FreePlacement || cap==0) return "Choose a building.";
            var crew=Worker(v,worker);
            if(crew==null) return "Select a worker.";
            if(Count(v,kind,worker)>=cap) return $"Building limit {cap} reached.";
            int cost=v.Config.Price(kind), rare=v.Config.RareCost(kind);
            if(v.Stock+crew.PaidAlloy<cost) return $"Need {cost} alloy.";
            if(v.Rare+crew.PaidRare<rare) return $"Need {rare} rare.";
            return "";
        }

        public static string Probe(DuelView v,int worker,Hull kind,int x,int y)
        {
            string error=Ready(v,worker,kind);
            if(error.Length!=0) return error;
            RidgeSite? site=null;
            return CheckPosition(v,Worker(v,worker)!,kind,x,y,ref site,out _);
        }

        // One pointer position, one seat report. A nearer worker may be on
        // an island or across a closed span. Check routes in preference order
        // and stop at the first reachable crew, including on paid resumes.
        public static Contact? SelectBuilder(DuelView v,IReadOnlyCollection<int> selected,
            Hull kind,int x,int y,out string reason,int foundation=0)
        {
            var pool=ArrayPool<(int Rank,long Distance,int Id,int Index)>.Shared;
            var candidates=pool.Rent(v.Units.Length);
            try
            {
                int count=0;
                for(int i=0;i<v.Units.Length;i++)
                {
                    var u=v.Units[i];
                    if(u.Seat!=v.Seat || u.Kind!=Hull.Worker || u.Health<=0 || u.BuildTicks!=0 ||
                        !selected.Contains(u.Id)) continue;
                    long dx=(long)u.X-x,dy=(long)u.Y-y;
                    int rank=u.Detail.Mode!=FieldOp.None ? 3 : u.State==Work.Idle ? 0 :
                        u.State is Work.Build or Work.Repair ? 2 : 1;
                    candidates[count++]=(rank,dx*dx+dy*dy,u.Id,i);
                }
                if(count>1) Array.Sort(candidates,0,count);
                RidgeSite? site=null;
                string? unavailable=null, blocked=null;
                for(int i=0;i<count;i++)
                {
                    var crew=v.Units[candidates[i].Index];
                    reason=foundation==0 ? Ready(v,crew.Id,kind) : ResumeProbe(v,crew.Id,foundation);
                    if(reason.Length>0) { unavailable??=reason; continue; }
                    if(foundation!=0) return crew;
                    reason=CheckPosition(v,crew,kind,x,y,ref site,out bool sharedBlock);
                    if(reason.Length==0) return crew;
                    if(sharedBlock) return null;
                    blocked??=reason;
                }
                reason=blocked ?? unavailable ?? "Select a worker.";
                return null;
            }
            finally { pool.Return(candidates,clearArray:true); }
        }

        // Fit is common to the group. A reservation can be released only
        // by its own worker, and reachability depends on the worker's bank.
        private static string CheckPosition(DuelView v,Contact crew,Hull kind,int x,int y,
            ref RidgeSite? checkedSite,out bool sharedBlock)
        {
            var site=checkedSite ?? Site(v.Layout,0,v.Seat,kind,x,y);
            sharedBlock=!checkedSite.HasValue && !v.Layout.Fits(site);
            if(sharedBlock) return kind==Hull.Dock ?
                "Needs a clear shore, service face and launch lane." : "Needs clear, level land.";
            if(RidgeActions.PadReserved(v,site)) return RidgeFabrication.Reserved(v,site) ?
                "Reserved assembly bay." : "Reserved return pad.";
            checkedSite=site;
            int worker=crew.Id;
            if(RidgeBridgePermit.ReservesGround(v,worker,site)) return "Conflicts with a bridge crew.";
            foreach(var c in v.Units)
            {
                if(c.Seat!=v.Seat || c.Id==worker || !c.Placement || c.FoundationId!=0) continue;
                var other=Site(v.Layout,0,v.Seat,c.PlannedKind,c.PlannedX,c.PlannedY);
                if(Math.Abs(other.X-site.X)<=site.HalfX+other.HalfX && Math.Abs(other.Y-site.Y)<=site.HalfY+other.HalfY)
                    return "Another worker has reserved this site.";
            }
            return Access(v,crew,site,out sharedBlock);
        }

        public static string ResumeProbe(DuelView v,int worker,int id)
        {
            var crew=Worker(v,worker);
            if(crew==null || !v.Layout.FreePlacement) return "Select a worker.";
            Contact? foundation=null;
            foreach(var c in v.Units)
            {
                if(c.Seat!=v.Seat || c.Health<=0) continue;
                if(c.Id==id && c.BuildTicks>0 && !RidgeStats.Mobile(c.Kind)) foundation=c;
                if(c.Id!=worker && c.Placement && c.FoundationId==id) return "A worker is already building here.";
            }
            return foundation==null ? "Choose an unfinished building." :
                Access(v,crew,Site(v.Layout,id,v.Seat,foundation.Kind,foundation.X,foundation.Y),out _);
        }

        private static string Access(DuelView v,Contact crew,RidgeSite site,out bool noFace)
        {
            // Check cheap geometry first. A narrow approach can be enough.
            // Moving actors and unreported rivals cannot reserve land by
            // causing a global connectivity test to fail.
            var map=v.Layout;
            // No land route crosses the sea. Use the public shore boxes to
            // avoid a full corner search for each member of a stranded group.
            static bool Island(RidgeCoast coast,int x,int y)
            {
                foreach(var box in coast.Islands)
                    if(x>=box.L && x<=box.R && y>=box.T && y<=box.B) return true;
                return false;
            }
            var sea=map.Coast;
            bool offshore=sea!=null && Island(sea,crew.X,crew.Y);
            noFace=true;
            foreach(var p in WorkFaces(map,site))
            {
                noFace=false;
                if(sea!=null && Island(sea,p.X,p.Y)!=offshore) continue;
                if(map.Clear(crew.X,crew.Y,p.X,p.Y) || Duel.FieldRoute(crew.X,crew.Y,p.X,p.Y,map)!=null)
                    return "";
            }
            return "No reachable work face.";
        }

        // A transient occupant may leave before the builder arrives. Only
        // disclosed occupants warn, and the preview never vetoes dispatch.
        public static bool InUse(DuelView v,RidgeSite site,int builder)
        {
            foreach(var u in v.Units)
                if(u.Id!=builder && u.Health>0 && Duel.OccupiesSite(site,u.Kind,u.X,u.Y)) return true;
            foreach(var wreck in v.Wrecks)
                if(site.Contains(wreck.X,wreck.Y)) return true;
            return false;
        }
    }

    public sealed partial class Duel
    {
        private RidgeSite SiteOf(Unit u) => RidgeSiting.Site(layout,u.Id,u.Seat,u.Kind,Round(u.X),Round(u.Y));

        private bool SiteVisible(int seat,RidgeSite site)
        {
            if(RidgeSiting.TryShore(layout,site,out var shore))
                return RidgeVisible(seat,shore.X,shore.Y);
            if(RidgeDesigns.Added(site.Kind)) return BodyVisible(seat,site.Kind,site.X,site.Y);
            return RidgeVisible(seat,site.X,site.Y);
        }

        // Physical and remembered walls are immutable map layers. Do not
        // mutate the survey or attach the opponent’s plans to a travel map.
        private readonly List<RidgeSite> siteBuffer=new List<RidgeSite>(RidgeSiting.MaxRemembered);
        private void RefreshBuildings()
        {
            if(!layout.FreePlacement) return;
            siteBuffer.Clear();
            foreach(var u in units)
                if(u.Health>0 && !RidgeStats.Mobile(u.Kind)) siteBuffer.Add(SiteOf(u));
            physicalSpans=CurrentPassages.WithSites(siteBuffer.ToArray(),
                RidgeSiting.Equipment(layout,0,sides[0],works[0],works[1]));
            ObserveBuildings();
        }

        private void ObserveBuildings()
        {
            if(!layout.FreePlacement) return;
            for(int seat=0;seat<RidgeMap.Players;seat++)
            {
                var known=TravelFor(seat);
                siteBuffer.Clear();
                foreach(var site in CurrentPassages.Structures)
                {
                    if(site.Seat!=seat && (!BothReady || !SiteVisible(seat,site))) continue;
                    siteBuffer.Add(site);
                    if(site.Seat!=seat && Config.Fog && site.Id==RidgeHomestead.OpeningId(site.Seat,0)+RidgeMap.Players)
                        discovered[seat]=homePads[site.Seat];
                }
                // A previously spotted building out of sight persists at
                // its last reported position, even if destroyed remotely.
                if(BothReady && Config.Fog)
                    foreach(var prior in known.Structures)
                    {
                        if(siteBuffer.Count==RidgeSiting.MaxRemembered) break;
                        if(prior.Seat==seat || SiteVisible(seat,prior)) continue;
                        // A transported shop keeps its ID. Seeing it at a new
                        // address supersedes even an unseen memory of its pad.
                        if(prior.Kind is Hull.Workshop or Hull.Radiator &&
                            siteBuffer.Exists(site=>site.Id==prior.Id)) continue;
                        siteBuffer.Add(prior);
                    }
                var rival=BothReady ? ReportWorks(seat,1-seat) : default;
                var next=known.WithSites(siteBuffer.ToArray(),
                    RidgeSiting.Equipment(layout,seat,sides[seat],works[seat],rival));
                reports[seat]=next;
                if(next!=known && BothReady && Tick>0) ReplanSites(seat,next);
            }
        }

        // A newly observed foundation can cut across a previous order. Give
        // manual travel a local detour. Standing jobs also require a safe
        // route. A failed resurvey leaves cargo on the worker.
        private void ReplanSites(int seat,RidgeMap known)
        {
            foreach(var u in units)
            {
                if(u.Seat!=seat || u.Health<=0 || u.Speed<=0 || RidgeStats.Marine(u.Kind) || !(u.Path?.Count>0)) continue;
                double x=u.X,y=u.Y;
                foreach(var p in u.Path)
                {
                    if(RidgeConvoy.Clear(known,u.Kind,x,y,p.X,p.Y)) { x=p.X; y=p.Y; continue; }
                    var route=FieldRoute(u,u.TargetX,u.TargetY);
                    if(route!=null && (u.Duty==Duty.Off || SafeTrip(u,route)))
                    {
                        u.Path=route;
                        u.Retry=u.Stalled=u.AvoidId=u.Turn=0;
                    }
                    else if(u.Returning && RidgeDesigns.Industrial(u.Kind)) HarvestReturn(u,true);
                    else if(u.Returning && u.NodeId>=0)
                        RidgeReturn(u,true);
                    else HoldRoute(u);
                    break;
                }
            }
        }

        private bool PlaceBuilding(Unit worker,Directive order)
        {
            if(!layout.FreePlacement || worker.Kind!=Hull.Worker ||
                !RidgeStanding.Valid(order.Action,worker.Id,order.X,order.Y)) return false;
            bool resume=order.Action==Maneuver.ResumeSite;
            if(worker.State==Work.Build && (resume ? worker.Foundation==order.X :
                worker.PlannedKind==RidgeSiting.Kind(order.Action) && worker.PlannedX==order.X && worker.PlannedY==order.Y))
                return true;
            var view=RidgeView(worker.Seat);
            Unit? foundation=null;
            RidgeSite site;
            if(resume)
            {
                if(RidgeSiting.ResumeProbe(view,worker.Id,order.X).Length!=0) return false;
                foundation=Find(order.X);
                if(foundation==null) return false;
                site=SiteOf(foundation);
            }
            else
            {
                var kind=RidgeSiting.Kind(order.Action);
                if(RidgeSiting.Probe(view,worker.Id,kind,order.X,order.Y).Length!=0) return false;
                site=RidgeSiting.Site(view.Layout,0,worker.Seat,kind,order.X,order.Y);
            }
            var map=PassagePlan(worker.Seat,worker.X,worker.Y);
            var faces=new List<(int X,int Y,double D)>(RidgeSite.Faces);
            foreach(var p in RidgeSiting.WorkFaces(map,site))
            {
                if(!Assigned(worker,p.X,p.Y))
                    faces.Add((p.X,p.Y,Distance2(worker,p.X,p.Y)));
            }
            faces.Sort((a,b)=>a.D!=b.D?a.D.CompareTo(b.D):a.X!=b.X?a.X.CompareTo(b.X):a.Y.CompareTo(b.Y));
            foreach(var p in faces)
            {
                if(!RidgeRoute(worker,p.X,p.Y)) continue;
                ReleaseTask(worker);
                worker.Escrow=resume ? 0 : Config.Price(site.Kind);
                worker.RareEscrow=resume ? 0 : Config.RareCost(site.Kind);
                stock[worker.Seat]-=worker.Escrow;
                rare[worker.Seat]-=worker.RareEscrow;
                worker.SiteTerms=resume ? null : QuoteStats(worker.Seat,site.Kind);
                worker.ConstructionTicks=foundation?.ConstructionTicks ?? Config.Duration(site.Kind);
                worker.State=Work.Build;
                worker.PlannedKind=site.Kind;
                worker.PlannedX=foundation==null ? order.X : Round(foundation.X);
                worker.PlannedY=foundation==null ? order.Y : Round(foundation.Y);
                worker.Foundation=foundation?.Id ?? -1;
                return true;
            }
            return false;
        }

        internal static bool OccupiesSite(RidgeSite site,Hull kind,double x,double y)
        {
            if(!RidgeStats.Mobile(kind)) return false;
            return RidgeStats.Marine(kind) ?
                Math.Abs(x-site.X)<=site.HalfX+RidgeCoast.HullRadius &&
                Math.Abs(y-site.Y)<=site.HalfY+RidgeCoast.HullRadius :
                RidgeConvoy.Blocks(site,kind,x,y);
        }

        private bool CanCommitSite(Unit worker)
        {
            var site=RidgeSiting.Site(layout,0,worker.Seat,worker.PlannedKind,worker.PlannedX,worker.PlannedY);
            if(!CurrentPassages.Fits(site) || MeetsActiveBridge(site) || PadReserved(site)) return false;
            foreach(var actor in units)
                if(actor.Health>0 && OccupiesSite(site,actor.Kind,actor.X,actor.Y)) return false;
            foreach(var wreck in wrecks) if(site.Contains(wreck.X,wreck.Y)) return false;
            return true;
        }
    }
}
