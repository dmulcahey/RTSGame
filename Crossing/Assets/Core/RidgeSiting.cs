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

        // Both the authority and the decoder derive support collision from
        // the same reports in owner order. A structure keeps its actor's
        // owner even when several participants share a faction.
        public static RidgeSite[] Equipment(DuelView v)
        {
            List<RidgeSite>? result=null;
            for(int owner=0;owner<v.SeatCount;owner++)
            {
                var report=v.WorksFor(owner);
                if(report.Phase==SitePhase.None) continue;
                result??=new List<RidgeSite>();
                AddEquipment(result,v.Layout,owner,v.FactionOf(owner),report,v.HomeFor(owner));
            }
            return result?.ToArray() ?? Array.Empty<RidgeSite>();
        }

        // One works footprint, plus its landed hall and service during
        // cancellable seating. These supports have their own negative IDs.
        internal const int EquipmentPerSeat=3;

        internal static void AddEquipment(List<RidgeSite> result,RidgeMap map,int owner,Side faction,
            CampusReport report,int knownHome)
        {
            result.Add(report.Footprint(owner,faction));
            if(faction!=Side.Custodians) return;
            if(report.HasWing(faction))
            {
                // Seeing the attached hall identifies its public service wing.
                result.Add(report.Service(owner,map));
                return;
            }
            // A detached plant reveals nothing about the owner's start.
            // Reserve the return footprint only on a map that knows it.
            if(knownHome<0 || report.Committed || report.Phase!=SitePhase.Seating) return;
            result.Add(CampusReport.Landed(owner,map,knownHome));
            result.Add(CampusReport.ServiceForHome(owner,map,knownHome));
        }

        private static Contact? Worker(RuleQuery v,int id) =>
            v.Contact(id) is Contact c && c.Seat==v.Seat && c.Kind==Hull.Worker && c.Health>0 ? c : null;

        public static int Count(DuelView v,Hull kind,int exceptWorker=0) =>
            Count(new RuleQuery(v),kind,exceptWorker);

        internal static int Count(RuleQuery v,Hull kind,int exceptWorker=0)
        {
            int used=kind is Hull.Workshop or Hull.Radiator ? RidgeActions.InTransit(v,kind) : 0;
            foreach(var c in RidgeStats.Mobile(kind) ? v.OwnContacts : v.Construction)
                if(c.Seat==v.Seat && c.Health>0 && (c.Kind==kind ||
                    c.Placement && c.FoundationId==0 && c.PlannedKind==kind && c.Id!=exceptWorker)) used++;
            return used;
        }

        public static string Ready(DuelView v,int worker,Hull kind) => Ready(new RuleQuery(v),worker,kind,out _);

        internal static string Ready(RuleQuery v,int worker,Hull kind,out RidgeReason code)
        {
            code=RidgeReason.Prerequisite;
            if(RidgeDesigns.Added(kind))
            {
                string reason=RidgeDesigns.Need(v,kind);
                if(reason.Length!=0) return reason;
            }
            int cap=v.Config.BuildingLimit(kind);
            if(!v.Layout.FreePlacement || cap==0) return "Choose a building.";
            code=RidgeReason.Unavailable;
            var crew=Worker(v,worker);
            if(crew==null) return "Select a worker.";
            code=RidgeReason.Capacity;
            var profile=v.Layout.Scale.Profile;
            int sites=Math.Min(v.Config.SiteLimit,profile.Sites);
            int used=RidgeCapacity.SiteCount(v,worker);
            // Keep the indexed site-only path while even a full physical
            // army could fit. Near the joint limit count actual paid crews.
            if(used>=RidgeCapacity.CombinedPerSeat(v.SeatCount,profile)-RidgeCapacity.MobilePerSeat(v.SeatCount,profile,0))
                sites=v.Recruitment.SiteLimit;
            if(used>=sites)
                return $"Site capacity {sites} reached.";
            if(Count(v,kind,worker)>=cap) return $"Building limit {cap} reached.";
            code=RidgeReason.Budget;
            int cost=v.Config.Price(kind), rare=v.Config.RareCost(kind);
            if(v.Stock+crew.PaidAlloy<cost) return $"Need {cost} alloy.";
            if(v.Rare+crew.PaidRare<rare) return $"Need {rare} rare.";
            code=RidgeReason.None;
            return "";
        }

        public static string Probe(DuelView v,int worker,Hull kind,int x,int y,int heading=0) =>
            Probe(v,worker,kind,x,y,heading,out _);

        internal static string Probe(DuelView v,int worker,Hull kind,int x,int y,int heading,out RidgeReason code) =>
            Probe(new RuleQuery(v),worker,kind,x,y,heading,out code);

        internal static string Probe(RuleQuery v,int worker,Hull kind,int x,int y,int heading,out RidgeReason code)
        {
            string error=Ready(v,worker,kind,out code);
            if(error.Length!=0) return error;
            RidgeSite? site=null;
            error=CheckPosition(v,Worker(v,worker)!,kind,x,y,ref site,out _,heading);
            if(error.Length!=0) code=RidgeReason.Position;
            return error;
        }

        // One pointer position, one seat report. A nearer worker may be on
        // an island or across a closed span. Check each crew's eligibility.
        // Dispatch keeps the paid order if no route is available yet.
        public static Contact? SelectBuilder(DuelView v,IReadOnlyCollection<int> selected,
            Hull kind,int x,int y,out string reason,int foundation=0,int heading=0)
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
                    reason=CheckPosition(new RuleQuery(v),crew,kind,x,y,ref site,out bool sharedBlock,heading);
                    if(reason.Length==0) return crew;
                    if(sharedBlock) return null;
                    blocked??=reason;
                }
                reason=blocked ?? unavailable ?? "Select a worker.";
                return null;
            }
            finally { pool.Return(candidates,clearArray:true); }
        }

        // A last sighting still guides travel, but it cannot veto a new
        // foundation in fog. Omit only stale reports on this proposed lot.
        // CurrentPassages checks the real occupants when the crew arrives.
        internal static RidgeMap ForPlacement(DuelView v,RidgeSite lot) =>
            ForPlacement(new RuleQuery(v),lot);

        internal static RidgeMap ForPlacement(RuleQuery v,RidgeSite lot)
        {
            var map=v.Layout;
            if(!v.Config.Fog) return map;
            List<RidgeSite>? retained=null;
            for(int i=0;i<map.Structures.Length;i++)
            {
                var site=map.Structures[i];
                if(!Uncertain(v,lot,site))
                {
                    retained?.Add(site);
                    continue;
                }
                if(retained!=null) continue;
                retained=new List<RidgeSite>(map.Structures.Length-1);
                for(int j=0;j<i;j++) retained.Add(map.Structures[j]);
            }
            return retained==null ? map : map.WithSites(retained.ToArray(),map.Supports);
        }

        private static bool Uncertain(RuleQuery v,RidgeSite lot,RidgeSite prior) =>
            prior.Seat!=v.Seat && lot.Overlaps(prior) && !(v.Contact(prior.Id)?.Health>0);

        // A remembered footprint can cover every working face. Approach
        // its known perimeter first, without planning through the building.
        internal static IEnumerable<(int X,int Y)> InspectionFaces(RuleQuery v,RidgeMap chart,RidgeSite lot)
        {
            if(!v.Config.Fog || lot.Id!=0) yield break;
            foreach(var prior in chart.Structures)
                if(Uncertain(v,lot,prior))
                    foreach(var p in WorkFaces(chart,prior)) yield return p;
        }

        // Fit is common to the group. A reservation can be released only
        // by its own worker. Access is a separate dispatch decision.
        private static string CheckPosition(RuleQuery v,Contact crew,Hull kind,int x,int y,
            ref RidgeSite? checkedSite,out bool sharedBlock,int heading=0)
        {
            sharedBlock=true;
            if(!DirectiveCodec.Bearing(heading) || !v.Layout.Contains(x,y))
                return "Position or heading outside this map.";
            var site=checkedSite ?? Site(v.Layout,0,v.Seat,kind,x,y,heading);
            sharedBlock=!checkedSite.HasValue && !ForPlacement(v,site).Fits(site);
            if(sharedBlock) return kind==Hull.Dock ?
                "The dock needs a supported shore and deep water." :
                "The foundation needs unoccupied, supported ground.";
            if(RidgeFabrication.Reserved(v,site)) return "Reserved assembly bay.";
            checkedSite=site;
            int worker=crew.Id;
            if(RidgeBridgePermit.ReservesGround(v,worker,site)) return "Conflicts with a bridge crew.";
            return PendingFoundation(v,site,worker) ? "Another worker has reserved this site." : "";
        }

        // An unseated foundation is private to its owner. Keep automatic
        // parking off the proposed footprint. It is not a travel wall.
        internal static List<RidgeSite>? PlannedSites(DuelView view)
        {
            List<RidgeSite>? sites=null;
            foreach(var c in view.Units)
                if(c.Seat==view.Seat && c.Placement && c.FoundationId==0)
                    (sites??=new()).Add(Site(view.Layout,0,c.Seat,c.PlannedKind,
                        c.PlannedX,c.PlannedY,c.PlannedHeading));
            return sites;
        }

        internal static bool Claimed(List<RidgeSite>? sites,Hull kind,int x,int y)
        {
            if(sites!=null)
                foreach(var site in sites)
                    if(RidgeConvoy.Blocks(site,kind,x,y)) return true;
            return false;
        }

        internal static bool PendingFoundation(RuleQuery v,RidgeSite site,int exceptWorker=0)
        {
            foreach(var c in v.Construction)
            {
                if(c.Seat!=v.Seat || c.Id==exceptWorker || !c.Placement || c.FoundationId!=0) continue;
                var other=Site(v.Layout,0,v.Seat,c.PlannedKind,c.PlannedX,c.PlannedY,c.PlannedHeading);
                if(site.Overlaps(other)) return true;
            }
            return false;
        }

        public static string ResumeProbe(DuelView v,int worker,int id) =>
            ResumeProbe(new RuleQuery(v),worker,id);

        internal static string ResumeProbe(RuleQuery v,int worker,int id)
        {
            var crew=Worker(v,worker);
            if(crew==null || !v.Layout.FreePlacement) return "Select a worker.";
            Contact? foundation=null;
            foreach(var c in v.Construction)
            {
                if(c.Seat!=v.Seat || c.Health<=0) continue;
                if(c.Id==id && c.BuildTicks>0 && !RidgeStats.Mobile(c.Kind)) foundation=c;
                if(c.Id!=worker && c.Placement && c.FoundationId==id) return "A worker is already building here.";
            }
            return foundation==null ? "Choose an unfinished building." : "";
        }

        // A transient occupant may leave before the builder arrives. Only
        // disclosed occupants warn, and the preview never vetoes dispatch.
        public static bool InUse(DuelView v,RidgeSite site,int builder) =>
            InUse(new RuleQuery(v),site,builder);

        internal static bool InUse(RuleQuery v,RidgeSite site,int builder)
        {
            foreach(var u in v.Visible)
                if(u.Id!=builder && u.Health>0 &&
                    Duel.OnFootprint(v.Layout,site,v.FactionOf(u.Seat),u.Kind,u.X,u.Y,u.Heading,u.FaceX,u.FaceY)) return true;
            foreach(var wreck in v.Wrecks)
                if(site.Contains(wreck.X,wreck.Y)) return true;
            return false;
        }
    }

    public sealed partial class Duel
    {
        private RidgeSite SiteOf(Unit u) => RidgeSiting.Site(layout,u.Id,u.Seat,u.Kind,u.MapX,u.MapY,u.Heading);

        private bool SiteVisible(int seat,RidgeSite site,MapSight sight) => BodyVisible(seat,site,sight);

        // Physical and remembered walls are immutable map layers. Do not
        // mutate the survey or attach the opponent’s plans to a travel map.
        private readonly List<RidgeSite> siteBuffer=new();
        private readonly List<RidgeSite> supportBuffer=new();
        private readonly HashSet<int> observedIds=new();

        private RidgeMap WithObservedSites(RidgeMap map,int observer,MapSight sight=default)
        {
            supportBuffer.Clear();
            for(int owner=0;owner<SeatCount;owner++)
            {
                var report=works[owner];
                if(report.Phase==SitePhase.None) continue;
                if(observer>=0 && observer!=owner)
                {
                    if(!AllActiveSeatsReady) continue;
                    report=ReportWorks(observer,owner,sight);
                    if(report.Phase==SitePhase.None) continue;
                }
                int knownHome=observer<0 || observer==owner || !Config.Fog ? homePads[owner] :
                    Participants.Paired ? discovered[observer] : -1;
                RidgeSiting.AddEquipment(supportBuffer,map,owner,sides[owner],report,knownHome);
            }
            return map.WithObservedSites(siteBuffer,supportBuffer);
        }

        private void RefreshBuildings()
        {
            if(!layout.FreePlacement) return;
            siteBuffer.Clear();
            var physical=CurrentPassages;
            foreach(var u in units.Sites)
            {
                if(u.Health<=0) continue;
                // Docks translate a shoreline anchor into a different centre.
                // Always resolve those through the survey's pier definition.
                int i=siteBuffer.Count;
                if(i<physical.Structures.Length && u.Kind!=Hull.Dock)
                {
                    var previous=physical.Structures[i];
                    if(previous.Id==u.Id && previous.Seat==u.Seat && previous.Kind==u.Kind &&
                        previous.X==u.MapX && previous.Y==u.MapY &&
                        previous.Heading==u.Heading && previous.Scale==Scale)
                    {
                        siteBuffer.Add(previous);
                        continue;
                    }
                }
                siteBuffer.Add(SiteOf(u));
            }
            physicalSpans=WithObservedSites(physical,-1);
            ObserveBuildings();
        }

        private void ObserveBuildings()
        {
            if(!layout.FreePlacement) return;
            var sensors=AllActiveSeatsReady ? PrepareSensors() : null;
            for(int seat=0;seat<SeatCount;seat++)
                if(InPlay(seat)) Observe(seat);

            void Observe(int seat)
            {
                using var queryStorage=new RidgeCapacity.Scratch<uint>(sensors?.Words ?? 0);
                var sight=new MapSight(sensors,queryStorage.Items);
                var known=HostRoute(seat);
                siteBuffer.Clear();
                foreach(var site in CurrentPassages.Structures)
                {
                    if(site.Seat!=seat && (!AllActiveSeatsReady || !CanSeeThrough(seat,site.Seat) && !SiteVisible(seat,site,sight))) continue;
                    siteBuffer.Add(site);
                    if(Participants.Paired && site.Seat!=seat && Config.Fog &&
                        site.Id==FoundingId(site.Seat))
                        discovered[seat]=homePads[site.Seat];
                }
                // A previously spotted building out of sight persists at
                // its last reported position, even if destroyed remotely.
                if(AllActiveSeatsReady && Config.Fog)
                {
                    // Only this seat's currently observed sites count as live.
                    // Keep them all, then retain earlier reports in order. No
                    // unseen change on the physical map may force an eviction.
                    observedIds.Clear();
                    bool indexed=false;
                    foreach(var prior in known.Structures)
                    {
                        if(prior.Seat==seat) continue;
                        if(!indexed)
                        {
                            foreach(var current in siteBuffer) observedIds.Add(current.Id);
                            indexed=true;
                        }
                        // A transported shop keeps its ID. Seeing it at a new
                        // address supersedes even an unseen memory of its pad.
                        if(observedIds.Contains(prior.Id) || SiteVisible(seat,prior,sight)) continue;
                        siteBuffer.Add(prior);
                        observedIds.Add(prior.Id);
                    }
                }
                var next=WithObservedSites(known,seat,sight);
                reports[seat]=next;
                if(next!=known && AllActiveSeatsReady && Tick>0) ReplanSites(seat,known,TravelFor(seat));
            }
        }

        // A newly observed foundation can cut across a previous order. Give
        // manual travel a local detour. Standing jobs also require a safe
        // route. A failed resurvey leaves cargo on the worker.
        private void ReplanSites(int seat,RidgeMap previous,RidgeMap known)
        {
            // Geometry comes from the newly published seat layer only. The
            // new map has dropped the old footprint, including on rotation.
            // A removal by itself cannot obstruct an existing path.
            siteBuffer.Clear();
            ChangedSites(previous.Structures,known.Structures,siteBuffer);
            ChangedSites(previous.Supports,known.Supports,siteBuffer);
            if(siteBuffer.Count==0) return;
            foreach(var u in units)
            {
                if(u.Seat!=seat || u.Health<=0 || u.Speed<=0 || RidgeStats.Marine(u.Kind) || !(u.Path?.Count>0)) continue;
                double x=u.X,y=u.Y;
                foreach(var p in u.Path)
                {
                    if(!AffectedSite(siteBuffer,known.Scale.Wall(u.Kind),x,y,p.X,p.Y) ||
                        RidgeConvoy.Clear(known,u.Kind,x,y,p.X,p.Y)) { x=p.X; y=p.Y; continue; }
                    RouteObserved?.Invoke(u.Id,RidgeRouteSignal.SiteInvalidated);
                    var route=FieldRoute(u,u.TargetX,u.TargetY);
                    if(route!=null && (u.Duty==Duty.Off || SafeTrip(u,route)))
                    {
                        u.SetPath(route);
                        u.Retry=u.Stalled=u.AvoidId=u.Turn=0;
                    }
                    else if(u.Returning && RidgeDesigns.Industrial(u.Kind)) HarvestReturn(u,true);
                    else if(u.Returning && u.NodeId>=0)
                        RidgeReturn(u,true);
                    else if(u.State!=Work.Gather || !AlternatePickup(u)) HoldRoute(u);
                    break;
                }
            }
        }

        private static void ChangedSites(RidgeMap.Rows<RidgeSite> prior,RidgeMap.Rows<RidgeSite> next,List<RidgeSite> changed)
        {
            if(prior.SameStorage(next)) return;
            for(int i=0;i<next.Length;i++)
            {
                var site=next[i];
                if(i<prior.Length && site.SameOccupancy(prior[i])) continue;
                // Live reports precede stale memory. A change in reporting
                // order alone is not a change in the pathfinding surface.
                int j=0;
                while(j<prior.Length && !site.SameOccupancy(prior[j])) j++;
                if(j==prior.Length) changed.Add(site);
            }
        }

        private static bool AffectedSite(List<RidgeSite> changes,int wall,double x,double y,double tx,double ty)
        {
            foreach(var site in changes)
                if(site.IntersectsPath(x,y,tx,ty,wall,wall,false)) return true;
            return false;
        }

        private bool PlaceBuilding(Unit worker,Directive order,ref OrderDecision decision)
        {
            if(!layout.FreePlacement || worker.Kind!=Hull.Worker ||
                !RidgeStanding.Valid(order.Action,worker.Id,order.X,order.Y)) return false;
            bool resume=order.Action==Maneuver.ResumeSite;
            if(worker.State==Work.Build && (resume ? worker.Foundation==order.X :
                worker.PlannedKind==RidgeSiting.Kind(order.Action) && worker.PlannedX==order.X && worker.PlannedY==order.Y && worker.PlannedHeading==order.Heading))
                return true;
            var view=new RuleQuery(this,worker.Seat);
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
                if(RidgeSiting.Probe(view,worker.Id,kind,order.X,order.Y,order.Heading,out decision.Reason).Length!=0) return false;
                site=RidgeSiting.Site(view.Layout,0,worker.Seat,kind,order.X,order.Y,order.Heading);
            }
            bool routed=RouteBuilder(worker,site);
            ReleaseTask(worker);
            worker.Escrow=resume ? 0 : Config.Price(site.Kind);
            worker.RareEscrow=resume ? 0 : Config.RareCost(site.Kind);
            stock[worker.Seat]-=worker.Escrow;
            rare[worker.Seat]-=worker.RareEscrow;
            decision.Job.Alloy=worker.Escrow;
            decision.Job.Rare=worker.RareEscrow;
            worker.SiteTerms=resume ? null : QuoteStats(worker.Seat,site.Kind);
            worker.ConstructionTicks=foundation?.ConstructionTicks ?? Config.Duration(site.Kind);
            worker.State=Work.Build;
            worker.PlannedKind=site.Kind;
            worker.PlannedX=foundation==null ? order.X : foundation.MapX;
            worker.PlannedY=foundation==null ? order.Y : foundation.MapY;
            worker.PlannedHeading=site.Heading;
            worker.Foundation=foundation?.Id ?? -1;
            if(!routed)
            {
                RidgeStop(worker);
                HoldRoute(worker);
            }
            return true;
        }

        // Alternate work positions change only the worker's approach. A
        // moving unit never reserves its future destination against the crew.
        private int FaceRadius(Hull kind,CandidateGrid? grid)
        {
            int radius=0;
            if(grid!=null)
                for(Hull other=0;other<=RidgeDesigns.Last;other++)
                    if(!RidgeStats.Marine(other)) radius=Math.Max(radius,Scale.Gap(kind,other));
            return radius;
        }

        private bool BuilderBlocked(Unit worker)
        {
            var grid=PositionCandidates();
            using var queryStorage=new RidgeCapacity.Scratch<uint>(grid?.Words ?? 0);
            Span<uint> rows=queryStorage.Items;
            return OccupiedFace(worker,worker.TargetX,worker.TargetY,grid,rows,FaceRadius(worker.Kind,grid));
        }

        private bool OccupiedFace(Unit worker,int x,int y,CandidateGrid? grid,Span<uint> rows,int radius)
        {
            if(grid!=null)
            {
                // The centre grid rounds positions. A strict distance below
                // an integer gap cannot round outside its closed square.
                grid.Targets(rows,x,y,radius);
            }
            var scan=new CandidateRows(rows,units.Count);
            for(int i=scan.Next();i>=0;i=scan.Next())
            {
                var other=units[i];
                if(other==worker || other.Health<=0 || other.Speed<=0 ||
                   RidgeStats.Marine(other.Kind) || !HoldsPosition(worker,other)) continue;
                int gap=Gap(worker,other);
                if(Distance2(other,x,y)<(long)gap*gap &&
                   (other.Seat==worker.Seat || RidgeVisible(worker.Seat,other))) return true;
            }
            return false;
        }

        private bool RouteBuilder(Unit worker,RidgeSite site,bool inspect=true)
        {
            var map=PassagePlan(worker,worker.X,worker.Y);
            var faces=new List<(int X,int Y,double D)>(RidgeSite.Faces);
            // The roster is stable until the first route attempt. Borrow its
            // grid once and reuse selection storage for the whole frontage.
            var grid=PositionCandidates();
            using var queryStorage=new RidgeCapacity.Scratch<uint>(grid?.Words ?? 0);
            Span<uint> rows=queryStorage.Items;
            int radius=FaceRadius(worker.Kind,grid);
            for(int pass=0;pass<2;pass++)
            {
                if(pass==1 && (!inspect || !Config.Fog || site.Id!=0)) break;
                var stands=pass==0 ? ConstructionFaces(map,site) :
                    RidgeSiting.InspectionFaces(new RuleQuery(this,worker.Seat),map,site);
                faces.Clear();
                foreach(var p in stands)
                    if(!OccupiedFace(worker,p.X,p.Y,grid,rows,radius))
                        faces.Add((p.X,p.Y,Distance2(worker,p.X,p.Y)));
                faces.Sort((a,b)=>a.D!=b.D?a.D.CompareTo(b.D):a.X!=b.X?a.X.CompareTo(b.X):a.Y.CompareTo(b.Y));
                foreach(var p in faces)
                    if(RidgeRoute(worker,p.X,p.Y)) return true;
            }
            return false;
        }

        // A survey stop does not authorize construction at a distance.
        // Reacquire a legal work face using only this seat's new report.
        // The physical commit check still runs at that actual face.
        private bool ContinueInspection(Unit worker)
        {
            if(!Config.Fog || worker.Foundation>=0) return false;
            var map=PassagePlan(worker,worker.X,worker.Y);
            var lot=RidgeSiting.Site(map,0,worker.Seat,worker.PlannedKind,worker.PlannedX,
                worker.PlannedY,worker.PlannedHeading);
            foreach(var p in ConstructionFaces(map,lot))
                if(p.X==worker.TargetX && p.Y==worker.TargetY) return false;
            if(!RouteBuilder(worker,lot,inspect:false)) HoldRoute(worker);
            return true;
        }

        // A physical refusal on a long apron need not be explained by
        // anything visible from its end. Inspect from the service stand
        // using only the crew's report. Never turn or replace a paid lot.
        private bool InspectDockApron(Unit worker)
        {
            if(!Config.Fog || worker.PlannedKind!=Hull.Dock) return false;
            var view=new RuleQuery(this,worker.Seat);
            var map=view.Layout;
            var site=RidgeSiting.Site(map,0,worker.Seat,Hull.Dock,worker.PlannedX,
                worker.PlannedY,worker.PlannedHeading);
            if(!RidgeSiting.TryShore(map,site,out var pier)) return false;
            var p=pier.Service;
            if((worker.TargetX,worker.TargetY)==p || !RidgeSiting.ForPlacement(view,site).Fits(site) ||
                RidgeSiting.InUse(view,site,worker.Id) || !ConstructionFaces(map,site).Contains(p) ||
                !RidgeConvoy.Clear(map,Hull.Worker,worker.X,worker.Y,p.X,p.Y)) return false;
            var grid=PositionCandidates();
            using var queryStorage=new RidgeCapacity.Scratch<uint>(grid?.Words ?? 0);
            Span<uint> rows=queryStorage.Items;
            return !OccupiedFace(worker,p.X,p.Y,grid,rows,FaceRadius(worker.Kind,grid)) &&
                RidgeRoute(worker,p.X,p.Y);
        }

        private void RetryBuilding(Unit worker)
        {
            // Round-robin retries keep an intentionally sealed site cheap.
            // The original escrow, coordinates and quote stay on the worker.
            if((Tick+worker.Id)%Rate!=0) return;
            var site=RidgeSiting.Site(layout,0,worker.Seat,worker.PlannedKind,worker.PlannedX,
                worker.PlannedY,worker.PlannedHeading);
            // A newly observed permanent obstruction cannot be solved by
            // assigning the same stand again. Resume when the report clears.
            if(worker.Foundation<0 && worker.PlannedKind==Hull.Dock &&
                !RidgeSiting.ForPlacement(new RuleQuery(this,worker.Seat),site).Fits(site)) return;
            if(!RouteBuilder(worker,site)) return;
            worker.RouteHeld=false;
            worker.Standby=Standby.Ready;
        }

        // A normal land unit always starts a route with the same wall
        // clearance it uses in transit. Seating a foundation across that
        // clearance can strand a physically separate unit permanently.
        // Large convoys have an aligned exit at their parked bearing.
        internal static bool BlocksFoundation(RidgeSite site,Side side,Hull kind,
            int x,int y,int heading) =>
            IndustryOverlap(site,side,kind,x,y,heading) ||
            RidgeStats.Mobile(kind) &&
            !RidgeStats.Marine(kind) && !RidgeConvoy.Large(kind) && RidgeConvoy.Blocks(site,kind,x,y);

        // The preview can warn only about disclosed bodies. The builder
        // checks the physical positions again before creating the obstacle.
        internal static bool OnFootprint(RidgeMap map,RidgeSite site,Side side,Hull kind,
            int x,int y,int heading,int fx,int fy)
        {
            if(!RidgeStats.Marine(kind)) return BlocksFoundation(site,side,kind,x,y,heading);
            var ship=RidgeBody.From(kind,x,y,heading,fx,fy,side,map.Scale);
            var structure=RidgeSiting.TryShore(map,site,out var pier)
                ? RidgeBody.From(Hull.Dock,pier.X,pier.Y,site.Heading,pier.DX,pier.DY,null,map.Scale)
                : new RidgeBody(site);
            // A firing line rounds both impact points. They can coincide
            // across a real gap. Sweep the keel at its installed heading
            // and beam radius against each solid part of the foundation.
            ref readonly var axis=ref RidgeHeading.At(ship.Core.Heading);
            double dx=axis.SiteSin*ship.Core.LocalHalfY,dy=-axis.SiteCos*ship.Core.LocalHalfY;
            for(int i=0;i<structure.Parts;i++)
                if(structure.Part(i).Core.IntersectsPath(x-dx,y-dy,x+dx,y+dy,ship.Radius,ship.Radius,false))
                    return true;
            return false;
        }

        private bool CanCommitSite(Unit worker)
        {
            var site=RidgeSiting.Site(layout,0,worker.Seat,worker.PlannedKind,worker.PlannedX,worker.PlannedY,worker.PlannedHeading);
            if(!CurrentPassages.Fits(site) || MeetsActiveBridge(site) || PadReserved(site)) return false;
            var grid=site.Kind==Hull.Dock ? null : PositionCandidates();
            using var queryStorage=new RidgeCapacity.Scratch<uint>(grid?.Words ?? 0);
            Span<uint> rows=queryStorage.Items;
            var scan=SiteBodies(site,grid,rows);
            for(int i=scan.Next();i>=0;i=scan.Next())
            {
                EconomicBody(false);
                var actor=units[i];
                if(actor.Health>0 &&
                    OnFootprint(layout,site,sides[actor.Seat],actor.Kind,actor.MapX,actor.MapY,
                        actor.Heading,actor.FaceX,actor.FaceY)) return false;
            }
            foreach(var wreck in wrecks) if(site.Contains(wreck.X,wreck.Y)) return false;
            return true;
        }
    }
}
