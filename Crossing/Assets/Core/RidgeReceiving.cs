#nullable enable
using System;
using System.Collections.Generic;

namespace Crossing
{
    public sealed partial class Duel
    {
        partial void ApproachRead(bool reused);
        partial void DeliverySearch(bool survey);
        partial void DeliveryResolution(ref Battlefield.Leg leg);

        // One seat's current immutable travel map. A changed wall, bridge
        // mask or owner report replaces it. A site move or rotation changes
        // only that site's row. Unbuilt proposals share the single zero id.
        // The roster drops this scratch on removal or restore.
        private sealed class ServiceMap
        {
            internal readonly RidgeMap Map;
            private readonly Dictionary<int,Frontage> sites=new();
            internal ServiceMap(RidgeMap map) => Map=map;
            internal Frontage At(RidgeSite site)
            {
                if(!sites.TryGetValue(site.Id,out var row) || !site.SameOccupancy(row.Site))
                    sites[site.Id]=row=new Frontage(Map,site);
                return row;
            }
        }

        private sealed class Frontage
        {
            internal readonly RidgeMap Map;
            internal readonly RidgeSite Site;
            internal Frontage(RidgeMap map,RidgeSite site) { Map=map; Site=site; }
            // Evaluate only requested faces and receiving lanes. Each entry
            // is terrain only. Occupation, paid stock and safety still
            // belong to the live order.
            internal bool?[]? Clear;
            internal List<(int X,int Y)>? Construction;
            // At most one proven unreachable origin per physical stand and footprint.
            // Duplicate lane/face coordinates share a search. No path,
            // reservation, weapon or actor survives in this table.
            internal Dictionary<(int X,int Y,bool Survey),(int X,int Y)>? Misses;
            internal Dictionary<(int X,int Y,bool Survey),((int X,int Y) Origin,bool Closed)>? LoadingPockets;
        }

        private Frontage? AccessFor(RidgeMap map,RidgeSite site)
        {
            if(!map.FreePlacement || candidates?.Blockers==false) return null;
            var team=units.ForSeat(site.Seat);
            if(team.Approaches?.Map!=map) team.Approaches=new ServiceMap(map);
            return team.Approaches.At(site);
        }

        private bool StandClear(Frontage? access,RidgeMap map,in RidgeSite site,int index,int x,int y)
        {
            var rows=access==null ? null : access.Clear??=new bool?[RidgeSite.ReceivingStands];
            if(rows?[index] is bool clear)
            {
                ApproachRead(true);
                return clear;
            }
            ApproachRead(false);
            bool open=!map.Blocked(x,y) && map.Visible(x,y,site.X,site.Y);
            if(rows!=null) rows[index]=open;
            return open;
        }

        private enum StandAccess : byte { Missing, Blocked, Open }

        private StandAccess ReceivingStand(in RidgeSite site,(int X,int Y) point)
        {
            int index=site.ReceivingIndex(point);
            if(index<0) return StandAccess.Missing;
            var map=CurrentPassages;
            // Never replace the seat's planning cache with private ground.
            return StandClear(null,map,site,index,point.X,point.Y)
                ? StandAccess.Open : StandAccess.Blocked;
        }

        private IEnumerable<(int X,int Y)> ConstructionFaces(RidgeMap map,RidgeSite site)
        {
            var access=AccessFor(map,site);
            ApproachRead(access?.Construction!=null);
            if(access==null) return RidgeSiting.WorkFaces(map,site);
            return access.Construction??=new List<(int X,int Y)>(RidgeSiting.WorkFaces(map,site));
        }

        // What the planner's answer covers. Terrain is physical. Obstacles
        // adds present traffic or disclosed weapons, so its miss says nothing
        // about the ground. Invalid and Stale requests have no answer.
        private enum FaceScope : byte { Invalid, Stale, Terrain, Obstacles }

        private readonly struct DeliveryFace
        {
            internal readonly FaceScope Scope;
            internal readonly Battlefield.Leg Leg;
            internal DeliveryFace(FaceScope scope,Battlefield.Leg leg=default) { Scope=scope; Leg=leg; }
            // A default leg alone reads as unreachable. Decide from this
            // answer, which is absent when the planner examined nothing.
            internal Battlefield.RouteResolution? Resolution =>
                Scope is FaceScope.Terrain or FaceScope.Obstacles ? Leg.Resolution : null;
        }

        // A stranded crew retries every receiving lane and work face.
        // The warning uses the public survey clearance, which can give a
        // different answer from the worker's swept footprint. Keep both
        // failures separate. Never retain a path or an incomplete search.
        private DeliveryFace DeliveryRoute(Frontage? access,RidgeMap map,int x,int y,
            int tx,int ty,bool survey)
        {
            // The planner reports an off-map point like a sealed one. Neither
            // that nor another map's frontage may answer for this face.
            if(!map.Contains(x,y) || !map.Contains(tx,ty)) return default;
            if(access!=null && access.Map!=map) return new DeliveryFace(FaceScope.Stale);
            var key=(tx,ty,survey);
            if(access?.Misses is { } rows && rows.TryGetValue(key,out var origin) && origin==(x,y))
                return new DeliveryFace(FaceScope.Terrain);
            DeliverySearch(survey);
            var leg=survey ? map.RouteLeg(x,y,tx,ty,game:this) :
                FieldLeg(x,y,tx,ty,map,Hull.Worker,this);
            DeliveryResolution(ref leg);
            if(access!=null && leg.Resolution==Battlefield.RouteResolution.Unreachable)
                (access.Misses??=new())[key]=(x,y);
            return new DeliveryFace(FaceScope.Terrain,leg);
        }

        private static bool ClosedReceivingLane(Frontage? access,RidgeMap map,
            (int X,int Y) origin,(int X,int Y) stand,bool survey=false)
        {
            if(access==null || access.Map!=map || Battlefield.CornerRows.WithinReach(origin.X,origin.Y,stand.X,stand.Y))
                return false;
            var rows=access.LoadingPockets??=new();
            var key=(stand.X,stand.Y,survey);
            if(rows.TryGetValue(key,out var prior) && prior.Origin==origin) return prior.Closed;
            bool closed=false;
            foreach(var (end,proof) in rows)
            {
                // Reaching this stand would also reach the certified closed
                // end through a directed sweep on the same clearance layer.
                if(end.Survey!=survey || !proof.Closed || proof.Origin!=origin) continue;
                if(!(survey ? map.Clear(stand.X,stand.Y,end.X,end.Y) :
                    map.TurnClear(Hull.Worker,stand.X,stand.Y,end.X,end.Y))) continue;
                closed=true;
                break;
            }
            // Remember that the bounded probe ran. A non-proof still goes
            // through the same planner and retry path on every request.
            if(!closed) closed=Battlefield.IsolatedWorkerApproach(map,origin,stand,survey);
            rows[key]=(origin,closed);
            return closed;
        }

        // Keep distinct row lanes on parallel frontages. At a transverse
        // frontage numbered slots run along the incoming route, so the same
        // index can send a carrier through the entire crew. Match the
        // nearest physical lane instead. Ties retain the original index.
        internal static int ReceivingLane(in RidgeSite site,(int X,int Y) pickup,bool north,int slot)
        {
            ref readonly var axis=ref RidgeHeading.At(site.Heading);
            if(Math.Abs(axis.SiteSin)<=Math.Abs(axis.SiteCos)) return slot;
            int best=slot;
            long bound=long.MaxValue;
            for(int i=0;i<RidgeLayout.SlotCount;i++)
            {
                int lane=(slot+i)%RidgeLayout.SlotCount;
                var p=site.Delivery(lane,north);
                long span=RidgeSpan(pickup.X,pickup.Y,p.X,p.Y);
                if(span<bound) { bound=span; best=lane; }
            }
            return best;
        }

        // The pickup slot stays reserved. At each producer prefer the
        // facing lane, then compare other lanes by route
        // cost before trying the remaining service stands. A nearby
        // yard with only one usable side still competes with a distant HQ.
        // The selected stack belongs to the caller, so committing a loaded
        // trip never substitutes another route after the safety check.
        private enum ReceiverSearch { Survey, Loaded, Retry }

        private bool TryReceiver(Unit worker,int node,int slot,int x,int y,out int id,
            out (int X,int Y) dest,out Stack<(int X,int Y)>? path,out double length,
            ReceiverSearch search=ReceiverSearch.Survey)
        {
            if(search==ReceiverSearch.Survey)
                return ChooseReceiver(worker,node,slot,x,y,null,false,out id,out dest,out path,out length);
            bool skipTerminal=search==ReceiverSearch.Retry;

            // A loaded trip is choosing a new destination. A parked crew near
            // the previous target can block the first door just as on a retry.
            // Only use visible traffic and never cache temporary obstruction.
            using var lease=new DetourScratch(this);
            Parked(worker,x,y,PositionCandidates(),lease.Boxes,keepDestination:false);
            if(lease.Boxes.Count!=0 || skipTerminal)
            {
                bool found=ChooseReceiver(worker,node,slot,x,y,lease.Boxes,skipTerminal,
                    out id,out dest,out path,out length,advisory:skipTerminal,probeLoading:true);
                if(found || skipTerminal) return found;
            }
            // Keep a viable static approach when the only route must queue.
            return ChooseReceiver(worker,node,slot,x,y,null,false,out id,out dest,out path,out length,probeLoading:true);
        }

        private bool ChooseReceiver(Unit worker,int node,int slot,int x,int y,
            List<(int L,int T,int R,int B)>? traffic,bool skipTerminal,out int id,out (int X,int Y) dest,
            out Stack<(int X,int Y)>? path,out double length,bool advisory=true,bool probeLoading=false)
        {
            id=-1;
            dest=default;
            path=null;
            length=double.PositiveInfinity;
            // Salvage carries the home node as a stock tag. It reserves no
            // ore pickup, so compare all receiving lanes from the wreck.
            bool looseScrap=worker.Scrap>0 && worker.DropOnly && worker.Slot<0;
            var pickup=looseScrap ? (X:x,Y:y) : layout.PickupAt(node,slot);
            bool automatic=worker.Duty!=Duty.Off, direct=Committed(worker);
            var map=PassagePlan(worker,x,y);
            using var edges=Navigation.Receive(this,map,worker.Kind,traffic);
            FrontierCampus.Survey? report=null;
            // Only search the graph for producers which can beat the best
            // route so far, including the full span of their receiving lanes.
            var receivers=new List<(Unit Site,RidgeSite Footprint,double Bound)>();
            foreach(var site in SupplySites(worker.Seat))
            {
                if(!CanReceiveSeam(worker,site)) continue;
                var box=SiteOf(site);
                int reach=Math.Max(box.HalfX+RidgeSite.Access,Math.Max(
                    Math.Abs(box.Delivery(0,true).X-box.X),Math.Abs(box.Delivery(0,false).X-box.X)));
                double dx=Math.Max(0,Math.Abs(box.X-x)-reach);
                double dy=Math.Max(0,Math.Abs(box.Y-y)-box.HalfY-RidgeSite.Access);
                receivers.Add((site,box,dx*dx+dy*dy));
            }
            if(receivers.Count==0) return false;
            id=0;
            receivers.Sort((a,b)=>a.Bound!=b.Bound ? a.Bound.CompareTo(b.Bound) :
                a.Site.Id.CompareTo(b.Site.Id));
            var choices=new List<(int X,int Y,double Bound)>();
            List<(Frontage? Access,int Receiver,int X,int Y,bool WorkerClosed)>? warnings=null;
            foreach(var receiver in receivers)
            {
                if(receiver.Bound>length*length) break;
                var site=receiver.Site;
                var footprint=receiver.Footprint;
                // Match the founding survey in the producer's local frame.
                // A blocked stand does not justify circling the whole
                // building to the same numbered bay on its far side.
                bool north=footprint.ToLocal(pickup.X,pickup.Y).Y<0;
                int preferred=looseScrap ? -1 : ReceivingLane(footprint,pickup,north,slot);
                var access=AccessFor(map,footprint);
                void Consider((int X,int Y) p,int index)
                {
                    if(skipTerminal && p.X==worker.DeliveryX && p.Y==worker.DeliveryY) return;
                    if(!StandClear(access,map,footprint,index,p.X,p.Y) || Assigned(worker,p.X,p.Y)) return;
                    double dx=p.X-x,dy=p.Y-y;
                    choices.Add((p.X,p.Y,dx*dx+dy*dy));
                }
                void Lane(int lane,bool upper)
                {
                    var point=footprint.Delivery(lane,upper);
                    Consider(point,RidgeSite.DeliveryIndex(lane,upper));
                }
                bool preferredDetoured=false;
                for(int pass=looseScrap ? 1 : 0;pass<3;pass++)
                {
                    choices.Clear();
                    if(pass==2)
                    {
                        for(int i=0;i<RidgeSite.Faces;i++) Consider(footprint.Approach(i),i);
                    }
                    else if(pass==0) Lane(preferred,north);
                    else for(int lane=0;lane<RidgeLayout.SlotCount;lane++)
                    {
                        if(lane!=preferred) Lane(lane,north);
                        Lane(lane,!north);
                    }
                    choices.Sort((a,b) => a.Bound!=b.Bound ? a.Bound.CompareTo(b.Bound) :
                        a.X!=b.X ? a.X.CompareTo(b.X) : a.Y.CompareTo(b.Y));
                    bool usable=false;
                    foreach(var p in choices)
                    {
                        if((usable || preferredDetoured) && p.Bound>length*length) break;
                        bool closed=probeLoading && worker.Kind==Hull.Worker &&
                            ClosedReceivingLane(access,map,(x,y),(p.X,p.Y));
                        var face=closed ? new DeliveryFace(FaceScope.Terrain) : traffic is {Count:>0} ?
                            new DeliveryFace(FaceScope.Obstacles,
                                RidgeConvoy.PlanLeg(this,map,worker.Kind,x,y,p.X,p.Y,traffic)) :
                            DeliveryRoute(access,map,x,y,p.X,p.Y,survey:false);
                        // An unexamined face supports neither a trip nor an
                        // advisory about its approach.
                        if(face.Resolution==null) continue;
                        bool manual=!direct && !automatic && FrontierCampus.Applies(x,y,p.X,p.Y);
                        if(manual)
                        {
                            if(face.Resolution==Battlefield.RouteResolution.Found)
                            {
                                report??=NorthReport(worker,map);
                                face=new DeliveryFace(FaceScope.Obstacles,FrontierCampus.AvoidThreats(report.Value,
                                    worker.Speed,x,y,p.X,p.Y,face.Leg,traffic,this));
                            }
                            // An advisory route is only useful when no real
                            // receiving lane succeeds. Keep its original order.
                            if(advisory && face.Resolution!=Battlefield.RouteResolution.Found && id<=0)
                                (warnings??=new()).Add((access,site.Id,p.X,p.Y,closed));
                        }
                        if(face.Resolution!=Battlefield.RouteResolution.Found) continue;
                        var route=face.Leg.AsStack()!;
                        if(!manual && automatic && !SafeTrip(worker,route,x,y)) continue;
                        usable=true;
                        if(pass==0) preferredDetoured=traffic is { Count:>0 } && route.Count>1;
                        double cost=RidgeStanding.RouteLength(x,y,route);
                        if(cost>length || cost==length && site.Id>=id) continue;
                        length=cost;
                        id=site.Id;
                        dest=(p.X,p.Y);
                        path=route;
                    }
                    // The preferred bay keeps a direct approach. If parked
                    // traffic forces a detour, look for a shorter valid bay
                    // before committing. Side stands remain the fallback.
                    if(usable && !preferredDetoured || pass==1 && preferredDetoured) break;
                }
            }
            if(path==null && warnings!=null)
                foreach(var warning in warnings)
                {
                    if(warning.WorkerClosed && ClosedReceivingLane(warning.Access,map,(x,y),(warning.X,warning.Y),
                        survey:true)) continue;
                    if(DeliveryRoute(warning.Access,map,x,y,warning.X,warning.Y,survey:true).Resolution!=
                        Battlefield.RouteResolution.Found) continue;
                    id=warning.Receiver;
                    dest=(warning.X,warning.Y);
                    break;
                }
            // id<0: no working receiver. id==0: receiver without a clear
            // lane. id>0 on failure: manual northern job awaiting safe travel.
            return path!=null;
        }
    }
}
