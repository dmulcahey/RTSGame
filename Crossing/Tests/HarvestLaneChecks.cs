#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using static Crossing.RidgeLayout;

namespace Crossing
{
    public sealed partial class RidgeMap
    {
        // Exercise the original survey calculations independently of the
        // published rows. Only the public survey owns the field data,
        // including when a deployment or its passage mask is under test.
        internal bool DirectResources()
        {
            foreach(int pad in Homelands)
            {
                var home=Pad(pad);
                var hq=PadSite(pad);
                int node=HomeNode(pad);
                var seam=Survey.SurveyResource(node);
                if(seam.Type!=0 || !InHomeland(pad,home.X,home.Y) ||
                    hq.Kind!=Hull.Base || (hq.X,hq.Y)!=home) return false;
                int depth=Scale.DryOre(seam.Type).HalfY+Scale.Service(Hull.Worker);
                int toward=Math.Sign(home.Y-seam.Y);
                int stand=Scale.Site(Hull.Base).HalfY+Scale.Service(Hull.Worker);
                for(int lane=0;lane<SlotCount;lane++)
                    if(OpeningPickup(node,lane)!=SurveyPickup(seam,lane,node) ||
                        OpeningPickup(node,lane).Y!=seam.Y+toward*depth ||
                        DeliveryAt(pad,lane,false)!=hq.ToWorld(Lane(lane,false),stand) ||
                        DeliveryAt(pad,lane,true)!=hq.ToWorld(Lane(lane,true),-stand)) return false;
                var post=PadSite(HomePost(pad));
                if(post.Kind!=Hull.Tower || hq.Overlaps(post)) return false;
                // Neither faction is owed a campus on every homeland.
                // Where offered, both working positions must exist.
                if(TryCampusForHome(pad,CampusSites,out _)) return false;
                for(int i=0;i<CampusSites;i+=2)
                {
                    bool offered=TryCampusForHome(pad,i,out var first);
                    if(offered!=TryCampusForHome(pad,i+1,out var second)) return false;
                    if(!offered) continue;
                    if(CampusForHome(pad,i)!=first || CampusForHome(pad,i+1)!=second ||
                        !Contains(first.X,first.Y) || !Contains(second.X,second.Y) ||
                        hq.Contains(first.X,first.Y) || hq.Contains(second.X,second.Y)) return false;
                }
            }
            for(int id=0;id<SiteTotal;id++)
            {
                var p=Survey.SurveyResource(id);
                if(Site(id)!=p) return false;
                if(WetNode(id))
                {
                    var water=Coast!.Shoals[id-DrySites];
                    if(PickupAt(id,-1)!=water || PickupAt(id,SlotCount)!=water) return false;
                }
                else for(int slot=0;slot<SlotCount;slot++)
                    if(PickupAt(id,slot)!=SurveyPickup(p,slot)) return false;
            }
            return true;
        }
        internal bool SharesResources(RidgeMap other) =>
            ReferenceEquals(pads,other.pads) && ReferenceEquals(resources,other.resources);
        internal object? PickupRows=>resources.Pickups;
    }

    internal readonly partial struct RidgeHarvestFacts
    {
        [ThreadStatic] internal static int StandVisits;
        partial void StandVisited() => StandVisits++;
    }

    public sealed partial class Duel
    {
        // Adverse controls on a disposable fork of a real loaded return.
        // A stale destination is not proof the worker is at a receiving face.
        internal void MisdirectReturn(int worker,int receiver)
        {
            var u=Find(worker)!;
            if(!layout.FreePlacement || u.Kind!=Hull.Worker || !u.Returning || u.Cargo<=0 ||
                u.Path?.Count!=1 || u.Receiver<=0) throw new InvalidOperationException("Missing final haul leg.");
            if(receiver>0) u.Receiver=receiver;
            else
            {
                RidgeStop(u);
                u.DeliveryX=u.MapX;
                u.DeliveryY=u.MapY;
            }
        }

        // The private settlement boundary must reject an empty operation or
        // an otherwise identical actor key from a different restored match.
        internal void CheckDeliveryKeys(int worker,Duel other)
        {
            var u=Find(worker)!;
            if(DeliverSeam(default) ||
                DeliverSeam(new SeamDelivery(Participants.Seat(u.Seat),other.Find(worker)!,Find(u.Receiver)!)))
                throw new InvalidOperationException("Settled an empty or foreign delivery.");
        }

        internal void CorruptMaterial(int worker) => Find(worker)!.CargoKind=2;

        [ThreadStatic] private static int pickupHits,pickupSearches;
        partial void PickupScan(bool reused)
        {
            if(reused) pickupHits++;
            else pickupSearches++;
        }

        [ThreadStatic] private static int standRows,sourceRows;
        partial void CountSupplyRows(int stands,int sources)
        {
            standRows+=stands;
            sourceRows+=sources;
        }

        [ThreadStatic] private static int staticHits,staticReads,doorVisits,lotVisits,collectorVisits;
        partial void EconomicBody(bool door)
        {
            if(door) doorVisits++;
            else lotVisits++;
        }
        partial void ApproachRead(bool reused)
        {
            if(reused) staticHits++;
            else staticReads++;
        }
        [ThreadStatic] private static int deliveryWalks,deliverySurveys;
        partial void DeliverySearch(bool survey)
        {
            if(survey) deliverySurveys++;
            else deliveryWalks++;
        }
        [ThreadStatic] private static bool interruptDelivery;
        partial void DeliveryResolution(ref Battlefield.Leg leg)
        {
            if(!interruptDelivery) return;
            interruptDelivery=false;
            if(leg.Resolution!=Battlefield.RouteResolution.Found)
                throw new InvalidOperationException("The delivery interruption control requires a genuine open route");
            leg=Battlefield.Leg.Incomplete;
        }
        partial void HarvestVisit() => collectorVisits++;
        [ThreadStatic] private static int landingVisits;
        partial void LandingVisit() => landingVisits++;

        // A patrol has a wider swept body than the worker who unloads here.
        // Stay on the actual receiving face, preferring its central doors.
        internal int StageHarvestRaid(RidgeSite site,bool north)
        {
            var host=Find(site.Id)!;
            var doors=Enumerable.Range(0,SlotCount).Select(i=>site.Delivery(i,north)).ToArray();
            // The centres can all be occupied while a gap remains between two of them.
            var between=doors.Zip(doors.Skip(1),(a,b)=>(X:a.X+(b.X-a.X)/2,Y:a.Y+(b.Y-a.Y)/2));
            var centre=doors[SlotCount/2];
            // Five legal workers can leave every delivery slot free for a
            // worker yet crowd out a patrol. Include the two ends of this
            // same face, keeping the patrol's whole width inside the HQ.
            int flank=site.LocalHalfX-Scale.Wall(Hull.Patrol);
            int depth=(north ? -1 : 1)*(site.LocalHalfY+site.ServiceOffset);
            var stands=doors.Concat(between);
            if(flank>0) stands=stands.Append(site.ToWorld(-flank,depth)).Append(site.ToWorld(flank,depth));
            foreach(var stand in stands.OrderBy(p=>RidgeSpan(p.X,p.Y,centre.X,centre.Y)))
                if(GroundDoorOpen(host,host,Hull.Patrol,stand,false))
                    return StageLandmarkActor(1-site.Seat,Hull.Patrol,stand.X,stand.Y);
            return 0;
        }

        // Detached seat reports isolate job memory from physical occupancy.
        // Use the real worker wall and the first free millimetre beside it.
        internal static void CheckHarvestDoors(DuelView view,Contact incoming,RidgeSite tower) =>
            RidgeOpponent.CheckHarvestDoors(view,incoming,tower);

        private sealed partial class RidgeOpponent
        {
            internal static void CheckHarvestDoors(DuelView view,Contact incoming,RidgeSite tower)
            {
                var memory=new RidgeOpponent();
                var worker=incoming.Fork();
                var map=view.Layout;
                var receiver=new RidgeSite(view.Units.Single(u=>u.Seat==view.Seat && u.Kind==Hull.Base));
                // Keep the real pickup and the controller's chosen flank.
                // Slide its tower in a detached report to exercise both
                // sides of the physical boundary even on a wider shelf.
                int x=worker.TargetX,y=worker.TargetY;
                int dx=tower.X-x,dy=tower.Y-y;
                int wall=map.Scale.Wall(worker.Kind);
                bool across=Math.Abs(dx)-tower.HalfX>Math.Abs(dy)-tower.HalfY;
                RidgeSite Lot(int extra)=>RidgeSiting.Site(map,0,view.Seat,Hull.Tower,
                    x+(across ? Math.Sign(dx)*(tower.HalfX+wall+extra) : Math.Clamp(dx,-tower.HalfX,tower.HalfX)),
                    y+(across ? Math.Clamp(dy,-tower.HalfY,tower.HalfY) : Math.Sign(dy)*(tower.HalfY+wall+extra)),
                    tower.Heading);
                (int X,int Y)? blocked=null;
                bool Allowed(RidgeSite lot)
                {
                    view.Units=new[]{worker};
                    using var plan=new Decision(view,(_,_)=>false);
                    memory.ObservePickups(plan.Team);
                    var supply=new SupplyMap(plan,memory.exhausted,(_,_)=>false,memory.reconsider,null,default);
                    return supply.KeepsDoors(memory,lot,out blocked);
                }
                var edge=Lot(0);
                var clear=Lot(1);
                bool Fits(RidgeSite site)=>RidgeConvoy.Fits(map.WithSites(map.Structures.Append(site).ToArray(),
                    map.Supports),worker.Kind,incoming.TargetX,incoming.TargetY);
                if(!Fits(tower) || !Allowed(tower) || Fits(edge) || !Fits(clear) || Allowed(edge) || !blocked.HasValue ||
                    blocked.Value!=(incoming.TargetX,incoming.TargetY) ||
                    SupplyMap.BesideStand(edge,blocked.Value)!=(clear.X,clear.Y) || !Allowed(clear) || blocked.HasValue)
                    throw new Exception("Construction ignored a reserved pickup or rejected the clear boundary");
                worker.State=Work.Return;
                (worker.TargetX,worker.TargetY)=receiver.Delivery(SlotCount/2,receiver.ToLocal(x,y).Y<0);
                if(Allowed(edge)) throw new Exception("Loaded crew lost its remembered pickup");
                worker.State=Work.Idle;
                if(!Allowed(edge)) throw new Exception("Stopped job kept a stale pickup");
                worker.State=Work.Return;
                if(!Allowed(edge)) throw new Exception("Unobserved pickup inferred after a break");
                (worker.TargetX,worker.TargetY)=(incoming.TargetX,incoming.TargetY);
                if(Allowed(edge)) throw new Exception("Construction closed a receiving destination");
                // A loaded return and an outgoing crew met in a strip two
                // millimetres too narrow for them to pass. Reuse the owner's
                // detached report. Keep a pinched finalist as a legal backup.
                int gap=map.Scale.Gap(Hull.Worker,Hull.Worker);
                var narrow=Lot(gap-1);
                var open=Lot(gap+1);
                worker.Cargo=1;
                void CheckPreference(bool preferOpen)
                {
                    using var plan=new Decision(view,(_,_)=>false);
                    var supply=new SupplyMap(plan,memory.exhausted,(_,_)=>false,memory.reconsider,null,default);
                    var bids=new[]{(0L,narrow.X,narrow.Y),(1L,open.X,open.Y)};
                    var ordered=supply.FacilityOrder(tower,bids).ToArray();
                    if(ordered.Length!=2 || ordered[0]!=bids[preferOpen ? 1 : 0] ||
                        ordered[1]!=bids[preferOpen ? 0 : 1])
                        throw new Exception("Facility ignored active unloading, lost a narrow backup or reserved foreign ground");
                }
                if(!Allowed(narrow) || !Allowed(open)) throw new Exception("Passing room became a construction ban");
                CheckPreference(true);
                worker.Cargo=0;
                CheckPreference(false);
                worker.Cargo=1;
                worker.Seat=1-view.Seat;
                if(!Allowed(edge)) throw new Exception("Foreign destination reserved an owner pickup");
                CheckPreference(false);
            }
        }

        internal void BeginSupplyChecks(bool scan)
        {
            UseCandidateScans(scan,false);
            standRows=sourceRows=staticHits=staticReads=doorVisits=lotVisits=collectorVisits=0;
        }

        internal (int Collectors,int Hits,int Reads) SupplySelection => (collectorVisits,staticHits,staticReads);

        // Staged refusal. An actual return retry used to search every
        // producer again. Start inside a closed foundation so a change of
        // worker clearance cannot accidentally validate the test origin.
        // Count graph requests, never wall time. Revisit on route changes.
        internal void CheckDeliveryMisses(int seat)
        {
            var team=units.ForSeat(seat);
            var worker=team.Actors.First(u=>u.Kind==Hull.Worker);
            var host=SiteOf(team.Producers.First(u=>u.Kind==Hull.Base));
            int node=HomeNode(homePads[seat]);
            var map=PassagePlan(worker,host.X,host.Y);
            void Closed(bool scan,bool warm)
            {
                UseCandidateScans(scan,false);
                deliveryWalks=deliverySurveys=0;
                if(TryReceiver(worker,node,SlotCount/2,host.X,host.Y,out var id,out _,out var path,out var length) ||
                    id!=0 || path!=null || !double.IsPositiveInfinity(length) || (deliveryWalks==0)!=warm ||
                    (deliverySurveys==0)!=warm)
                    throw new InvalidOperationException($"Seat {seat} closed delivery scan={scan} warm={warm} " +
                        $"receiver={id} worker={deliveryWalks} survey={deliverySurveys}");
            }
            Closed(true,false);
            Closed(false,false);
            Closed(false,true);
            Closed(true,false);
            UseCandidateScans(false,false);

            var stand=Enumerable.Range(0,RidgeSite.Faces).Select(host.Approach).First(p=>
                !map.Blocked(p.X,p.Y) && map.Visible(p.X,p.Y,host.X,host.Y) &&
                !Assigned(worker,p.X,p.Y) && RidgeConvoy.Fits(map,Hull.Worker,p.X,p.Y));
            bool Trip(RidgeMap board,int x,int y,bool survey) =>
                DeliveryRoute(AccessFor(board,host),board,x,y,stand.X,stand.Y,survey).Leg.AsStack()!=null;
            // A real stand on the same site becomes usable at a new origin.
            // Closing and reopening that stand replaces only terrain data.
            var wall=new RidgeSite(-1,seat,Hull.Tower,stand.X,stand.Y,scale:Scale);
            var sealedMap=map.WithSites(map.Structures.Append(wall).ToArray(),map.Supports);
            foreach(bool survey in new[]{false,true})
            {
                if(Trip(map,host.X,host.Y,survey) || !Trip(map,stand.X,stand.Y,survey) ||
                    Trip(sealedMap,stand.X,stand.Y,survey) || !Trip(map,stand.X,stand.Y,survey))
                    throw new InvalidOperationException("Stale delivery origin or travel map");

                // Interrupt the resolver result at the receiving boundary.
                // An exact repeat must read the resolver and recover the route.
                deliveryWalks=deliverySurveys=0;
                interruptDelivery=true;
                try
                {
                    if(Trip(map,stand.X,stand.Y,survey) || interruptDelivery)
                        throw new InvalidOperationException("Incomplete delivery installed a route or missed the resolver");
                }
                finally { interruptDelivery=false; }
                if(!Trip(map,stand.X,stand.Y,survey) || deliveryWalks!=(survey ? 0 : 2) ||
                    deliverySurveys!=(survey ? 2 : 0))
                    throw new InvalidOperationException($"Incomplete delivery poisoned the warm {(survey ? "survey" : "worker")} query");
            }

            // Name every answer on one held row. Count its own profile's
            // searches and require the other profile to stay idle.
            void Demand(bool valid,string reason)
            {
                if(!valid) throw new InvalidOperationException($"Seat {seat} delivery face: {reason}");
            }
            const Battlefield.RouteResolution Open=Battlefield.RouteResolution.Found,
                Shut=Battlefield.RouteResolution.Unreachable,Cut=Battlefield.RouteResolution.Incomplete;
            Demand(default(DeliveryFace).Scope==FaceScope.Invalid && default(DeliveryFace).Resolution==null,
                "a missing answer claimed a resolution");
            foreach(bool survey in new[]{false,true})
            {
                string profile=survey ? "survey" : "worker";
                var held=AccessFor(map,host)!;
                var key=(stand.X,stand.Y,survey);
                var sealedOrigin=(X:host.X,Y:host.Y);
                deliveryWalks=deliverySurveys=0;
                void Face(Frontage access,RidgeMap board,(int X,int Y) from,(int X,int Y) to,
                    FaceScope scope,Battlefield.RouteResolution? expected,int searches,string step)
                {
                    var face=DeliveryRoute(access,board,from.X,from.Y,to.X,to.Y,survey);
                    var path=face.Leg.AsStack();
                    int own=survey ? deliverySurveys : deliveryWalks,other=survey ? deliveryWalks : deliverySurveys;
                    Demand(face.Scope==scope && face.Resolution==expected && (path!=null)==(expected==Open) &&
                        (path==null || path.Last()==to) && own==searches && other==0,
                        $"{profile} {step} was {face.Scope}/{face.Resolution} after {own}/{other} searches, " +
                        $"expected {scope}/{expected} after {searches}");
                }
                void Proof(string step) => Demand(held.Misses is { } rows && rows.TryGetValue(key,out var origin) &&
                    origin==sealedOrigin,$"{profile} {step} changed the proven origin");

                Face(held,map,sealedOrigin,stand,FaceScope.Terrain,Shut,1,"cold closed");
                Demand(ReferenceEquals(PassagePlan(worker,host.X,host.Y),map) && AccessFor(map,host)==held,
                    "an unchanged map replaced its frontage");
                Face(held,map,sealedOrigin,stand,FaceScope.Terrain,Shut,1,"warm closed");
                Face(held,map,stand,stand,FaceScope.Terrain,Open,2,"cold open");
                Face(held,map,stand,stand,FaceScope.Terrain,Open,3,"repeated open");
                Proof("open route");

                interruptDelivery=true;
                try { Face(held,map,stand,stand,FaceScope.Terrain,Cut,4,"interrupted"); }
                finally { interruptDelivery=false; }
                Proof("interruption");
                Face(held,map,stand,stand,FaceScope.Terrain,Open,5,"retry");

                var outside=(X:int.MaxValue,Y:stand.Y);
                Face(held,map,stand,outside,FaceScope.Invalid,null,5,"outside target");
                Face(held,map,outside,stand,FaceScope.Invalid,null,5,"outside origin");
                Demand(!held.Misses!.ContainsKey((outside.X,outside.Y,survey)),"an invalid target became a proof");
                Proof("invalid request");

                // The held proof and the sealed board belong to different
                // maps. Neither may answer for the other.
                Face(held,sealedMap,sealedOrigin,stand,FaceScope.Stale,null,5,"stale closed");
                Face(held,sealedMap,stand,stand,FaceScope.Stale,null,5,"stale open");
                Proof("stale request");
                Face(AccessFor(sealedMap,host)!,sealedMap,stand,stand,FaceScope.Terrain,Shut,6,"sealed");
                Face(AccessFor(map,host)!,map,stand,stand,FaceScope.Terrain,Open,7,"reopened");
            }

            // Interrupt the first face in the real receiver choice. The
            // crew takes another bay now and the original choice on retry.
            (int Id,(int X,int Y) Dest,(int X,int Y)[] Path,double Length,int Walks) Choose(string step)
            {
                deliveryWalks=deliverySurveys=0;
                bool found=TryReceiver(worker,node,SlotCount/2,stand.X,stand.Y,
                    out int id,out var dest,out var path,out double length);
                Demand(found && id==host.Id && path!=null && path.Last()==dest &&
                    length==RidgeStanding.RouteLength(stand.X,stand.Y,path),
                    $"{step} choice found={found} receiver={id} dest={dest}");
                return (id,dest,path!.ToArray(),length,deliveryWalks);
            }
            var cold=Choose("cold");
            interruptDelivery=true;
            try
            {
                var diverted=Choose("interrupted");
                Demand(!interruptDelivery && diverted.Dest!=cold.Dest,"an interrupted bay was still selected");
            }
            finally { interruptDelivery=false; }
            Demand(AccessFor(map,host)!.Misses?.ContainsKey((cold.Dest.X,cold.Dest.Y,false))!=true,
                "an interrupted bay was recorded as closed");
            void Same(string step)
            {
                var again=Choose(step);
                Demand(again.Id==cold.Id && again.Dest==cold.Dest && again.Path.SequenceEqual(cold.Path) &&
                    again.Length==cold.Length && again.Walks==cold.Walks,$"the {step} search changed the receiver choice");
            }
            Same("retried");

            // Known traffic over the whole site misses every open bay. The
            // manual crew keeps its advisory receiver and the terrain row
            // learns nothing, so the cleared site gives the first choice.
            int cover=2*(host.HalfX+host.HalfY+RidgeSite.Access);
            var crowd=new List<(int L,int T,int R,int B)>{(host.X-cover,host.Y-cover,host.X+cover,host.Y+cover)};
            int Proofs() => AccessFor(map,host)!.Misses?.Keys.Count(row=>!row.Survey) ?? 0;
            int proven=Proofs();
            deliveryWalks=deliverySurveys=0;
            bool passed=ChooseReceiver(worker,node,SlotCount/2,stand.X,stand.Y,crowd,false,
                out int waiting,out _,out var through,out _);
            Demand(!passed && through==null && waiting==host.Id && deliveryWalks==0 && deliverySurveys>0 &&
                Proofs()==proven,
                $"traffic became a closed face: found={passed} receiver={waiting} worker={deliveryWalks} survey={deliverySurveys}");
            Same("cleared");

            // The weapon detour owner must return an unfinished leg as such.
            Demand(FrontierCampus.AvoidThreats(NorthReport(worker,map),worker.Speed,stand.X,stand.Y,
                cold.Dest.X,cold.Dest.Y,Battlefield.Leg.Incomplete,null,this).Resolution==Cut,
                "an unfinished detour became a weapon refusal");
        }

        // Deliberately staged clearance and stale-read controls. Actual door
        // release, foundation commitment and reservations retain their own
        // exact predicates. Only the candidate rows may shrink.
        internal void CheckEconomicBodies(RidgeSite lot)
        {
            var site=units.ForSeat(0).Producers.First();
            var worker=units.ForSeat(0).Actors.First(u=>u.Kind==Hull.Worker);
            var rival=units.ForSeat(1).Producers.First();
            var far=(rival.MapX,rival.MapY);
            while(units.Count<CandidateGrid.MinRoster) RidgeAdd(1,Hull.Worker,far);
            var blocker=RidgeAdd(1,Hull.Worker,far);
            worker.PlannedKind=lot.Kind;
            worker.PlannedX=lot.X;
            worker.PlannedY=lot.Y;
            worker.PlannedHeading=lot.Heading;
            BeginSupplyChecks(true);
            var door=Enumerable.Range(0,RidgeSite.ExitCount).Select(i=>SiteExit(site,i))
                .First(p=>GroundDoorOpen(site,site,Hull.Worker,p,false));
            bool Door() => GroundDoorOpen(site,site,Hull.Worker,door,false);
            void Open(bool scan)
            {
                BeginSupplyChecks(scan);
#if !CROSSING_PROBE && !CROSSING_ROSTER_SHADOW
                using var visits=new OrderReads(this);
#endif
                if(!WorksClear(lot) || !CanCommitSite(worker) || !Door())
                    throw new InvalidOperationException("Empty paid bay or service door rejected");
                Console.WriteLine($"BODY scan={scan} actors={units.Count} foundation={lotVisits} exit={doorVisits}");
                if(scan ? lotVisits!=2*units.Count || doorVisits!=units.Count :
                    lotVisits>=2*units.Count || doorVisits>=units.Count)
                    throw new InvalidOperationException("Missing indexed or full clearance path");
#if !CROSSING_PROBE && !CROSSING_ROSTER_SHADOW
                long cold=visits.Rows;
                if(!WorksClear(lot) || !CanCommitSite(worker) || !Door())
                    throw new InvalidOperationException("Reused clearance changed an empty bay");
                long warm=visits.Rows-cold;
                Console.WriteLine($"BODY scan={scan} cold={cold} warm={warm}");
                if(scan ? warm!=cold : warm>=units.Count || cold>=3*units.Count)
                    throw new InvalidOperationException("Candidate setup repeated an ordered field scan");
#endif
            }
            Open(true);
            Open(false);
            // Round just inside then exactly to the separation threshold.
            blocker.X=door.X+Gap(worker,blocker)-0.25;
            blocker.Y=door.Y;
            if(Door()) throw new InvalidOperationException("Rounded centre hid a fractional overlap");
            blocker.X+=0.25;
            if(!Door()) throw new InvalidOperationException("Exact separation retained an obsolete blocker");
            blocker.X=lot.X;
            blocker.Y=lot.Y;
            if(WorksClear(lot) || CanCommitSite(worker))
                throw new InvalidOperationException("A late occupant escaped the foundation recheck");
            blocker.Health=0;
            if(!WorksClear(lot) || !CanCommitSite(worker))
                throw new InvalidOperationException("A casualty continued to hold a paid lot");
            int slot=blocker.Key.Slot;
            if(units.RetireDead()!=1 || RidgeAdd(1,Hull.Worker,door).Key.Slot!=slot || Door())
                throw new InvalidOperationException("Same-count replacement did not reoccupy the door");

            var board=TravelFor(0);
            var host=SiteOf(site);
            int index=Enumerable.Range(0,RidgeSite.Faces).First(i=>
            {
                var p=host.Approach(i);
                return !board.Blocked(p.X,p.Y) && board.Visible(p.X,p.Y,host.X,host.Y);
            });
            var stand=host.Approach(index);
            var row=AccessFor(board,host)!;
            bool Clear(Frontage? access,RidgeMap map) => StandClear(access,map,host,index,stand.X,stand.Y);
            var wall=new RidgeSite(blocker.Id,0,Hull.Tower,stand.X,stand.Y,scale:Scale);
            var blocked=board.WithSites(board.Structures.Append(wall).ToArray(),board.Supports);
            // A deliberately stale row would accept the sealed face. A real
            // map lookup must reject it, then permit a reversal immediately.
            if(!Clear(row,board) || !Clear(row,blocked) || Clear(null,blocked) ||
                Clear(AccessFor(blocked,host),blocked) || !Clear(AccessFor(board,host),board))
                throw new InvalidOperationException("Blocked face escaped stale-map detection");
            var turned=new RidgeSite(host.Id,host.Seat,host.Kind,host.X,host.Y,
                (host.Heading+1)%RidgeHeading.Turn,Scale);
            var retained=AccessFor(board,host);
            if(retained!=AccessFor(board,host) || retained==AccessFor(board,turned) ||
                retained==AccessFor(board,host)) throw new InvalidOperationException("Stale rotation or spurious rebuild");
        }

        // Check the scratch index against the authoritative actor list
        // after issue, restore and same-tick cancellation or retry.
        internal void VerifyBridgeCrews(int expected)
        {
            units.ForSeat(0);
            var crews=units.BridgeCrews!;
            if(crews.Count!=expected || !crews.SequenceEqual(units.Where(u=>u.State==Work.Engineer)))
                throw new InvalidOperationException("Bridge crew membership diverged from live roster");
        }

        // Staged at a single tick. A crew arriving at the bank, stopping
        // and restarting must be visible to a competing foundation at once.
        internal void CheckWorkingBridge()
        {
            if(!CurrentPassages.FreePlacement) throw new InvalidOperationException("Missing free banks");
            var early=units.ForSeat(0).Actors.First(u=>u.Kind==Hull.Worker);
            var late=units.ForSeat(1).Actors.First(u=>u.Kind==Hull.Worker);
            int span=Enumerable.Range(0,layout.SpanCount).First(i=>!layout.Open(i));
            var site=new RidgeSite(0,0,Hull.Depot,layout.SpanX(span),layout.SpanY(span),scale:Scale);
            void Assign(Unit u)
            {
                u.State=Work.Engineer;
                u.Span=span;
                u.SpanSite=layout.SpanNearY(span);
                u.SpanFarY=layout.SpanFarY(span);
                u.ConstructionTicks=u.WorkTicks=2;
            }
            bool Occupied(bool scan,int expected)
            {
                UseCandidateScans(scan,false);
                landingVisits=0;
                bool blocked=MeetsActiveBridge(site);
                if(landingVisits!=expected)
                    throw new InvalidOperationException($"Wrong landing work {landingVisits} vs {expected}");
                return blocked;
            }
            Assign(late);
            Assign(early);
            VerifyBridgeCrews(2);
            if(Occupied(false,2) || Occupied(true,units.Count))
                throw new InvalidOperationException("Travel reserved a bridge landing");
            late.WorkTicks--;
            if(!Occupied(false,2) || !Occupied(true,units.Hot.Rank(late.Row)+1))
                throw new InvalidOperationException("Active crew lost its landing or order");
            early.WorkTicks--;
            if(!Occupied(false,1)) throw new InvalidOperationException("Earlier crew did not precede rival");
            LeaveEngineering(early);
            LeaveEngineering(late);
            VerifyBridgeCrews(0);
            if(Occupied(false,0)) throw new InvalidOperationException("Released landing still occupied");
            Assign(early);
            early.WorkTicks--;
            var held=units.BridgeCrews!;
            held.Clear();
            if(Occupied(false,0) || !Occupied(true,units.Hot.Rank(early.Row)+1))
                throw new InvalidOperationException("Missing bridge control did not diverge");
            held.Add(early);
            if(!units.Remove(early) || held.Count!=0 || Occupied(false,units.Count))
                throw new InvalidOperationException("Removed engineer still held a landing");
            units.Add(early);
            if(!Occupied(false,units.Count)) throw new InvalidOperationException("Cold replacement ignored");
            VerifyBridgeCrews(1);
            if(!Occupied(false,1)) throw new InvalidOperationException("Regrouped replacement ignored");
            early.Health=0;
            if(Occupied(false,1) || units.RetireDead()!=1 || held.Count!=0 || Occupied(false,units.Count))
                throw new InvalidOperationException("Dead crew retained a bridge landing");
            VerifyBridgeCrews(0);
        }

        internal (int Receivers,int Stands) SupplyWork => (sourceRows,standRows);

        // The focused large roster is staged. Exercise the live quotation,
        // including a carrier lookup. No contact from another owner may leak.
        internal void CheckSupplyVolume()
        {
            units.Clear();
            var p=layout.PickupAt(HomeNode(homePads[0]),0);
            var home=RidgeAdd(0,Hull.Base,p);
            var carrier=RidgeAdd(0,Hull.Thimble,p);
            var rival=RidgeAdd(1,Hull.Thimble,p);
            while(units.Count<CandidateGrid.MinRoster) RidgeAdd(0,Hull.Worker,p);
            var team=units.ForSeat(0);
            int rows=team.Actors.Count;
            foreach(bool scan in new[]{true,false})
            {
                BeginSupplyChecks(scan);
                var facts=HarvestFacts(0,carrier:carrier.Id);
                if(facts.Count!=1 || !facts.Receiver(0,out var receiver) || receiver.Id!=home.Id ||
                    facts.Carrier(carrier.Id)?.Id!=carrier.Id || HarvestFacts(0,carrier:rival.Id).Carrier(rival.Id)!=null)
                    throw new InvalidOperationException("Supplier ownership or seat order changed");
                Console.WriteLine($"SUPPLY scan={scan} actors={rows} standRows={standRows}");
                if(standRows!=2*(scan ? rows : 1))
                    throw new InvalidOperationException("A sparse delivery quote visited unrelated actors");
            }

            // A hidden target reserves the reported position. A deliberately
            // lost member must produce a different answer on the same tick.
            var actors=team.Actors.Where(u=>u.Kind==Hull.Worker).ToArray();
            var worker=actors[0];
            var mover=HarvestContact(carrier);
            int gap=Gap(worker,carrier);
            worker.X=worker.MapX+4*gap;
            worker.TargetX=worker.MapX+4*gap;
            bool Reported() => HarvestFacts(0).Taken(mover,null,worker.MapX,worker.MapY);
            bool Actual() => HarvestFacts(0).Taken(mover,null,worker.TargetX,worker.TargetY);
            if(Reported() || !Actual()) throw new InvalidOperationException("Wrong initial stand");
            worker.RepairId=int.MaxValue;
            if(!Reported() || Actual()) throw new InvalidOperationException("Unreported repair endpoint");
            team.Sensitive.Clear();
            if(Reported()) throw new InvalidOperationException("Missing-claim control went undetected");
            team.Sensitive.Add(worker);
            worker.State=Work.Salvage;
            worker.RepairId=-1;
            if(!Reported() || Actual()) throw new InvalidOperationException("Salvage claim lost on repair release");
            worker.State=Work.Idle;
            if(Reported() || !Actual()) throw new InvalidOperationException("Salvage cancellation kept a hidden claim");

            // Dense claim motion and bulk release. Repeated ordinary target
            // changes must not enumerate the team or resurrect a released row.
            foreach(var u in actors) u.State=Work.Salvage;
            BeginSupplyChecks(false);
            if(HarvestFacts(0).Count!=actors.Length+1 || standRows!=actors.Length+1)
                throw new InvalidOperationException("Dense claim list skipped a row");
            for(int i=0;i<actors.Length-1;i++) actors[i].State=Work.Idle;
            int changes=team.DestinationRefreshes;
            foreach(var u in actors)
            {
                u.X++;
                u.TargetY++;
                if(u!=actors[^1]) u.State=Work.Move;
            }
            if(team.DestinationRefreshes!=changes)
                throw new InvalidOperationException("Ordinary movement invalidated unrelated claims");
            BeginSupplyChecks(false);
            if(HarvestFacts(0).Count!=2 || standRows!=2 || team.Sensitive.Single()!=actors[^1])
                throw new InvalidOperationException("Bulk cancellation left a stale or sparse claim list");
            var last=actors[^1];
            // Only the published cut may outlive these roster edits. Confirm
            // the live quote and that report start from the same actors.
            var held=new RidgeHarvestFacts(View(0));
            var borrowed=HarvestFacts(0,carrier:carrier.Id);
            if(borrowed.Carrier(carrier.Id)?.Id!=carrier.Id || !borrowed.Receiver(0,out var first) ||
                first.Id!=home.Id || held.Carrier(carrier.Id)?.Id!=carrier.Id ||
                !held.Receiver(0,out var shown) || shown.Id!=first.Id)
                throw new InvalidOperationException("Live and published supply actors disagreed");
            home.BuildTicks=1;
            if(HarvestFacts(0).Count!=1) throw new InvalidOperationException("Foundation accepted a load");
            home.BuildTicks=0;
            if(HarvestFacts(0).Count!=2) throw new InvalidOperationException("Newly commissioned receiver missed");
            int slot=last.Key.Slot;
            last.Health=0;
            if(units.RetireDead()!=1 || RidgeAdd(1,Hull.Worker,p).Key.Slot!=slot ||
                HarvestFacts(0).Count!=1 || HarvestFacts(1).Count!=0)
                throw new InvalidOperationException("Replacement inherited a hidden destination");
            if(!units.Remove(home) || !units.Remove(carrier) ||
                HarvestFacts(0,carrier:carrier.Id).Carrier(carrier.Id)!=null || HarvestFacts(0).Count!=0 ||
                held.Carrier(carrier.Id)?.Id!=carrier.Id || !held.Receiver(0,out var previous) || previous.Id!=home.Id)
                throw new InvalidOperationException("Detached actor crossed a quote boundary");
            if(!DuelChecks.ExpiredRuleRead(()=>borrowed.Carrier(carrier.Id)) ||
                !DuelChecks.ExpiredRuleRead(()=>borrowed.Receiver(0,out _)))
                throw new InvalidOperationException("A live quote outlasted its roster");
            units.Add(home);
            units.Add(carrier);
            if(!HarvestFacts(0).Receiver(0,out var current) || current.Id!=home.Id)
                throw new InvalidOperationException("Reattached receiver was lost");

            // Staged dense yard. One probe per available face exposes any
            // quadratic return to testing stationary sites for mobile claims.
            for(int i=1;i<RidgeSite.Faces;i++) RidgeAdd(0,Hull.Depot,p);
            foreach(bool scan in new[]{true,false})
            {
                BeginSupplyChecks(scan);
                var facts=HarvestFacts(0);
                RidgeHarvestFacts.StandVisits=0;
                for(int i=0;i<facts.Count;i++)
                    if(facts.Taken(mover,null,p.X+2*gap,p.Y))
                        throw new InvalidOperationException("Stationary producer reserved an empty stand");
                int visits=RidgeHarvestFacts.StandVisits;
                if(facts.Count!=RidgeSite.Faces || visits!=(scan ? facts.Count*facts.Count : 0))
                    throw new InvalidOperationException("Repeated stationary-stand scan");
                Console.WriteLine($"SUPPLY dense scan={scan} producers={facts.Count} visits={visits}");
            }
        }

        internal void CheckPickupChanges()
        {
            // A synthetic surveyed yard isolates the reservation geometry.
            // The separate recorded control exercises a deployed free yard.
            units.Clear();
            RefreshBuildings();
            int node=HomeNode(homePads[0]);
            var left=layout.PickupAt(node,0);
            var right=layout.PickupAt(node,SlotCount-1);
            var worker=RidgeAdd(0,Hull.Worker,left);
            var owners=Enumerable.Range(0,SlotCount)
                .Select(i=>RidgeAdd(0,Hull.Worker,layout.PickupAt(node,i))).ToArray();
            while(units.Count<CandidateGrid.MinRoster) RidgeAdd(1,Hull.Worker,left);
            void Expect(int slot)
            {
                if(RidgeLane(worker,node)!=slot) throw new InvalidOperationException($"Expected pickup lane {slot}");
            }
            Expect(-1);
            pickupHits=pickupSearches=0;
            Expect(-1);
            if(pickupHits!=SlotCount || pickupSearches!=0)
                throw new InvalidOperationException("Repeated refusal rescanned the roster");

            var first=owners[0];
            worker.TargetY+=Gap(worker,first);
            if(RidgeLane(first,node)!=0) throw new InvalidOperationException("Worker blocked itself");
            first.TargetY+=Gap(worker,first)-1;
            Expect(-1);
            first.TargetY++;
            Expect(0);
            first.NodeId=node;
            first.Slot=0;
            first.Returning=true;
            Expect(-1);
            units.Remove(first);
            RidgeAdd(1,Hull.Worker,left);
            Expect(0);
            owners[^1].TargetY+=Gap(worker,owners[^1]);
            worker.X=(left.X+right.X)*.5;
            Expect(0);
            worker.X=right.X;
            Expect(SlotCount-1);
            worker.Slot=SlotCount-1;
            worker.NodeId=node;
            Expect(0);
        }

        internal byte[] CheckReservationStorage()
        {
            units.Clear();
            RefreshBuildings();
            int node=HomeNode(homePads[0]);
            var point=layout.PickupAt(node,0);
            var worker=RidgeAdd(0,Hull.Worker,point);
            var owner=RidgeAdd(0,Hull.Worker,point);
            while(units.Count<CandidateGrid.MinRoster) RidgeAdd(1,Hull.Worker,point);
            bool Blocked() => Assigned(worker,point.X,point.Y);
            if(!Blocked() || Assigned(worker,point.X,point.Y,owner))
                throw new InvalidOperationException("Missing claim or ignored exemption");

            // A prepared opening can migrate to the player allocator. A short
            // membership block must fail before use and release exactly once.
            var storage=new GridAllocator();
            byte[] outcome;
            using(var lease=OwnActorColumns(storage))
            {
                int prior=storage.Live;
                storage.ShortMask=true;
                bool rejected=false;
                try { Blocked(); }
                catch(InvalidOperationException ex) when(ex.Message=="Incomplete phase column.") { rejected=true; }
                if(!rejected || storage.Live!=prior || storage.ShortMask || !Blocked())
                    throw new InvalidOperationException("Invalid reservation block was published or leaked");
                var lanes=units.Reservations!;
                int builds=lanes.Builds,changes=lanes.Changes;
                int gap=Gap(worker,owner);
                owner.TargetX+=gap;
                owner.TargetY++;
                owner.TargetY--;
                owner.NodeId=node;
                owner.Slot=0;
                owner.Returning=true;
                if(Blocked() || RidgeLane(worker,node)==0 || lanes.Changes!=changes+1)
                    throw new InvalidOperationException("A returning worker lost its pickup or retained its old endpoint");
                owner.Slot=-1;
                if(RidgeLane(worker,node)!=0)
                    throw new InvalidOperationException("Released pickup was retained");
                owner.Slot=0;
                if(RidgeLane(worker,node)==0)
                    throw new InvalidOperationException("Rebooked pickup was ignored");
                owner.NodeId=-1;
                if(RidgeLane(worker,node)!=0)
                    throw new InvalidOperationException("Released seam was retained");
                owner.TargetX--;
                if(!Blocked()) throw new InvalidOperationException("Missed one millimetre of overlap");
                // A hidden repair target resets the owner's reported claim to
                // the actor's location. Physical assignment still uses Target.
                owner.TargetX=point.X+4*gap;
                var mover=HarvestContact(worker);
                bool Taken(int x) => HarvestFacts(0).Taken(mover,null,x,point.Y);
                if(Blocked() || Taken(point.X) || !Taken(owner.TargetX))
                    throw new InvalidOperationException("Delivery retained the old endpoint");
                owner.RepairId=int.MaxValue;
                if(Blocked() || !Taken(point.X) || Taken(owner.TargetX))
                    throw new InvalidOperationException("Delivery exposed an unavailable repair target");
                owner.RepairId=-1;
                owner.TargetX=point.X;
                if(!Blocked()) throw new InvalidOperationException("Restored endpoint missing");
                // Approach reserves the target but does not interrupt cooling.
                // The work clock and service mode change without a new target.
                owner.RepairId=worker.Id;
                if(!CoolingStop(worker) || !VisibleRepairClaim(0,worker.Id) ||
                    VisibleRepairClaim(1,worker.Id)) throw new InvalidOperationException("Repair disclosure or approach");
                owner.State=Work.Repair;
                owner.WorkTicks=1;
                if(CoolingStop(worker)) throw new InvalidOperationException("Repair failed to pause cooling");
                var saved=SaveState();
                var restored=RestoreState(saved,Scale);
                if(restored.units.Services!=null || restored.CoolingStop(restored.Find(worker.Id)!) ||
                    restored.units.Services==null || !saved.SequenceEqual(restored.SaveState()))
                    throw new InvalidOperationException("Service index must rebuild from the saved order alone");
                restored.Find(owner.Id)!.RepairId=-1;
                if(!restored.CoolingStop(restored.Find(worker.Id)!) || CoolingStop(worker))
                    throw new InvalidOperationException("Service claims crossed restored world ownership");
                owner.WorkTicks=0;
                if(!CoolingStop(worker)) throw new InvalidOperationException("Idle repair blocked cooling");
                owner.FieldMode=FieldOp.Service;
                if(CoolingStop(worker)) throw new InvalidOperationException("Service lost the active claim");
                owner.FieldMode=FieldOp.None;
                owner.State=Work.Idle;
                owner.RepairId=-1;
                owner.ResupplyId=worker.Id;
                worker.AmmoPack=1;
                owner.Receiver=worker.Id;
                if(!ClaimedGun(worker,worker.Id,null) || ClaimedGun(owner,worker.Id,null) ||
                    StoredPack(worker,worker,null)) throw new InvalidOperationException("Missing delivery or stock claim");
                owner.Escrow=1;
                if(!StoredPack(worker,worker,null)) throw new InvalidOperationException("Escrow consumed existing stock");
                owner.Escrow=0;
                owner.Receiver=-1;
                if(!StoredPack(worker,worker,null)) throw new InvalidOperationException("Released store remained reserved");
                owner.ResupplyId=0;
                worker.AmmoPack=0;
                if(ClaimedGun(worker,worker.Id,null)) throw new InvalidOperationException("Released gun remained reserved");
#if !CROSSING_PROBE && !CROSSING_ROSTER_SHADOW
                using(var reads=new OrderReads(this))
                {
                    if(!CoolingStop(worker) || reads.Rows!=0) throw new InvalidOperationException("Indexed cooling scanned roster");
                    UseCandidateScans(true,false);
                    if(!CoolingStop(worker) || reads.Rows!=units.Count)
                        throw new InvalidOperationException("Missing full-scan cooling control");
                    UseCandidateScans(false,false);
                }
#endif
                owner.RepairId=worker.Id;
                owner.FieldMode=FieldOp.Service;
                if(CoolingStop(worker)) throw new InvalidOperationException("Reacquired service missing");
                // Changing every unrelated destination cannot flush those
                // edits through a service-only query, or lose them later.
                var services=units.Services!;
                var destinations=PreparedLanes()!;
                int laneEdits=destinations.Changes,claimEdits=services.Changes;
                foreach(var u in units) if(u.Seat!=worker.Seat) u.TargetY++;
                if(CoolingStop(worker) || services.Changes!=claimEdits ||
                    destinations.Changes!=laneEdits)
                    throw new InvalidOperationException("Service drained unrelated lane changes");
                PreparedLanes();
                if(destinations.Changes-laneEdits!=units.Count-2)
                    throw new InvalidOperationException("Deferred lane changes were lost");
                // A pending write followed by death compacts an unrelated
                // dense row. Reuse the exact stable slot for a different seat.
                int slot=owner.Key.Slot,issued=storage.Issued;
                owner.TargetY+=gap;
                owner.Health=0;
                if(units.RetireDead()!=1) throw new InvalidOperationException("Reservation casualty setup");
                var replacement=RidgeAdd(1,Hull.Worker,point);
                if(!CoolingStop(worker) || VisibleRepairClaim(0,worker.Id))
                    throw new InvalidOperationException("New slot occupant inherited a service claim");
                if(replacement.Key.Slot!=slot || Blocked() || lanes.Builds!=builds || storage.Issued!=issued)
                    throw new InvalidOperationException("Stale destination or whole-index rebuild after compaction");
                units.Remove(replacement);
                owner=RidgeAdd(0,Hull.Worker,point);
                if(owner.Key.Slot!=slot || !Blocked())
                    throw new InvalidOperationException("Replacement did not acquire its reservation");
                // Force directory and hash growth. The new last slot must
                // participate immediately, and release on the same tick.
                owner.TargetX+=gap;
                var last=RidgeAdd(0,Hull.Worker,point);
                if(!Blocked() || lanes.Builds!=builds+1)
                    throw new InvalidOperationException("Growth lost the last reservation");
                last.TargetX-=gap;
                if(Blocked()) throw new InvalidOperationException("Last reservation failed to release");
                changes=lanes.Changes;
                last.TargetY=RidgeMap.LowestY;
                if(!Assigned(worker,last.TargetX,last.TargetY) || lanes.Changes!=changes+1)
                    throw new InvalidOperationException("Isolated target Y change was not indexed");
                int x=last.TargetX,y=last.TargetY;
                if(!units.Remove(last) || Assigned(worker,x,y))
                    throw new InvalidOperationException("Detaching a carrier left its claim behind");
                units.Add(last);
                if(!Assigned(worker,x,y))
                    throw new InvalidOperationException("Reattaching a carrier lost its new claim");
                // Disposing the lease releases the backing actor columns.
                using var evidence=new MemoryStream();
                using var writer=new BinaryWriter(evidence);
                writer.Write(storage.Issued);
                writer.Write(lanes.Builds);
                writer.Write(lanes.Changes);
                writer.Write(units.Count);
                writer.Write(worker.Id);
                writer.Write(owner.Id);
                writer.Write(last.Id);
                writer.Write(last.Key.Slot);
                writer.Write(last.TargetX);
                writer.Write(last.TargetY);
                outcome=evidence.ToArray();
            }
            if(storage.Live!=0) throw new InvalidOperationException("Reservation columns outlived the match");
            return outcome;
        }

        // The scale formation can start on an island. A refusal here must
        // mean a full yard, not an unreachable seam. Keep the entire roster
        // and give each caller an unobstructed approach to every pickup.
        internal (int Seat,int Node) StageHarvestQueue()
        {
            // A narrow yard can support ordinary traffic without having
            // direct sight of every lane from an entire stress formation.
            // Fit the full crew at a real deployed home before moving it.
            int gap=Scale.Gap(Hull.Worker,Hull.Worker),half=gap/2;
            int rise=(int)Math.Ceiling(Math.Sqrt((long)gap*gap-(long)half*half));
            int extent=RidgeHomestead.Radius/rise+(int)Math.Ceiling(Math.Sqrt(Config.Capacity));
            var stands=new (int X,int Y)[Config.Capacity];
            int best=0;
            for(int seat=0;seat<SeatCount;seat++)
            {
                int node=HomeNode(View(seat).HomePad);
                var lanes=Enumerable.Range(0,SlotCount).Select(i=>layout.PickupAt(node,i)).ToArray();
                var center=lanes[SlotCount/2];
                var crew=units.Where(u=>u.Seat==seat && u.Kind==Hull.Worker).ToArray();
                if(crew.Length!=stands.Length) throw new InvalidOperationException("Incomplete harvest roster");
                // Stagger ranks as in StagedBank, testing both orientations
                // against the real terrain and the issuing seat's knowledge.
                foreach(bool across in new[]{true,false})
                {
                    int next=0;
                    for(int r=1;r<=extent && next<crew.Length;r++)
                    for(int y=-r;y<=r && next<crew.Length;y++)
                    for(int x=-r;x<=r && next<crew.Length;x++)
                    {
                        if(Math.Max(Math.Abs(x),Math.Abs(y))!=r) continue;
                        int dx=x*gap+(y&1)*half,dy=y*rise;
                        int px=center.X+(across ? dx : dy),py=center.Y+(across ? dy : dx);
                        if(!RidgeOpen(crew[next],px,py) || lanes.Any(p=>
                            PickupsOverlap(p,(px,py),Scale) ||
                            !ClearWatchLane(seat,Hull.Worker,px,py,p.X,p.Y))) continue;
                        stands[next++]=(px,py);
                    }
                    best=Math.Max(best,next);
                    if(next!=crew.Length) continue;
                    for(int i=0;i<crew.Length;i++) StageReach(crew[i].Id,stands[i]);
                    CheckStagedBanks();
                    Console.WriteLine($"Full yard seat={seat} node={node} workers={next} lanes={lanes.Length}");
                    return (seat,node);
                }
            }
            throw new InvalidOperationException($"Only {best}/{stands.Length} workers face a home yard.");
        }

        internal int CheckRepeatedRefusals(int id,int node,bool scan)
        {
            var actor=Find(id)??throw new InvalidOperationException("Missing carrier");
            var order=new Directive(Maneuver.Gather,id,node,flags:OrderFlags.Direct);
            // Prime the lane that was released and reclaimed, then require
            // actual command refusals to reuse every unobstructed slot.
            pickupHits=pickupSearches=0;
            if(Apply(actor.Seat,order)) throw new InvalidOperationException("Reclaimed lane was still open");
            int expected=(pickupHits+pickupSearches)*CandidateGrid.MinRoster;
            pickupHits=pickupSearches=0;
            for(int i=0;i<CandidateGrid.MinRoster;i++)
                if(Apply(actor.Seat,order)) throw new InvalidOperationException("Repeated refusal accepted");
            if(expected==0 || pickupHits!=(scan ? 0 : expected) || pickupSearches!=(scan ? expected : 0))
                throw new InvalidOperationException($"Refusal work changed, scan={scan}, hits={pickupHits}, searches={pickupSearches}");
            return CandidateGrid.MinRoster+1;
        }

        internal void CheckLoadedPickup(int id,int node)
        {
            var actor=Find(id)??throw new InvalidOperationException("Missing carrier");
            actor.Cargo=1;
            actor.LoadNode=node;
            if(!Apply(actor.Seat,new Directive(Maneuver.Gather,id,node)) || actor.Cargo!=1 || !actor.DropOnly)
                throw new InvalidOperationException("Occupied lanes prevented delivery of an existing load");
        }
    }

    public static partial class DuelChecks
    {
        private const int HarvestSurveySeed=47;

        // One survey owns both the cold and warm resource rows exercised here.
        private static void ResourceGeometry()
        {
            // New resource caches must not change the persisted state
            // contract. Catch drift in the owning suite before integration.
            MatchSchema.Verify();
            static void Reject(Action read,string parameter)
            {
                try { read(); }
                catch(ArgumentOutOfRangeException e) when(e.ParamName==parameter) { return; }
                throw new InvalidOperationException("Resource boundary accepted for "+parameter);
            }
            var full=RidgeMap.Generate(HarvestSurveySeed);
            Require(full.SiteTotal==full.ResourceSlots && full.DrySites+RidgeMap.MaxWaterShoals==full.SiteTotal,
                "Missing full coastal resource coverage");
            Require(full.PickupRows==null,"Opening search published dry pickups");
            Reject(()=>full.OpeningPickup(full.DrySites,0),"node");
            Reject(()=>full.OpeningPickup(0,SlotCount),"slot");
            var proposed=full.OpeningPickup(0,SlotCount-1);
            Require(full.PickupRows==null,"Home probe built rows for the whole survey");
            Reject(()=>full.Site(-1),"id");
            Reject(()=>full.PickupAt(full.SiteTotal,0),"id");
            _ = full.Pad(full.ActivePads-1);
            Reject(()=>full.Pad(full.ActivePads),"id");
            Reject(()=>full.PickupAt(0,-1),"slot");
            Reject(()=>full.PickupAt(full.DrySites-1,SlotCount),"slot");
            Require(full.PickupAt(full.SiteTotal-1,SlotCount)==full.Coast!.Shoals[^1] &&
                full.PickupRows==null,"Shoal or invalid read activated dry pickups");

            var cosmetic=full.WithScale(full.Scale.WithFits(
                new RidgeScaleFit("CU-Base/gun","Elevation","Muzzle",RidgeFitPolicy.Battery,null,null,null)));
            var deployed=cosmetic.ForDeployment().WithPassages(default);
            Require(full.SharesResources(cosmetic) && full.SharesResources(deployed) &&
                full.PickupRows==null,"Cold public geometry changed on presentation or deployment");
            var edge=deployed.PickupAt(0,SlotCount-1);
            var warm=full.PickupRows;
            Require(warm!=null && ReferenceEquals(warm,deployed.PickupRows) &&
                proposed==edge && full.OpeningPickup(0,SlotCount-1)==edge &&
                full.PickupAt(0,SlotCount-1)==edge,"Cold deployment lost the shared pickup rows");

            var tray=full.Scale.DryOre(full.Site(0).Type);
            var resized=full.WithScale(full.Scale.With(new RidgeScaleEdit(tray.Key,
                width:tray.SourceWidth+tray.SourceWidth/2,depth:tray.Depth+tray.Depth/2)));
            var restored=resized.WithScale(full.Scale);
            var smaller=RidgeMap.Generate(HarvestSurveySeed,expanded:false,rich:false);
            var expanded=RidgeMap.Generate(HarvestSurveySeed,expanded:true,rich:false);
            var rich=RidgeMap.Generate(HarvestSurveySeed,expanded:false,rich:true);
            Require(!resized.SharesResources(full) && resized.PickupRows==null &&
                !restored.SharesResources(resized) && !smaller.SharesResources(full),
                "Changed physical survey kept stale resource geometry");
            var changed=resized.PickupAt(0,SlotCount-1);
            // Compare each pickup with its own physical seam. A changed
            // tray can move the seam as well as the loading face.
            var original=full.Site(0);
            var moved=resized.Site(0);
            var larger=resized.Scale.DryOre(moved.Type);
            Require(Math.Abs(changed.X-moved.X)>Math.Abs(edge.X-original.X) &&
                Math.Abs(moved.Y-changed.Y)==larger.HalfY+resized.Scale.Service(Hull.Worker) &&
                Math.Abs(moved.Y-changed.Y)>Math.Abs(original.Y-edge.Y) && restored.PickupAt(0,SlotCount-1)==edge,
                "Changed or restored ore dimensions produced stale pickups");
            Require(smaller.SiteTotal<expanded.SiteTotal && expanded.SiteTotal==rich.SiteTotal &&
                rich.SiteTotal<full.SiteTotal && !expanded.SameSurvey(rich),
                "Distinct resource settings lost an increment or aliased surveys");
            Reject(()=>smaller.Site(smaller.SiteTotal),"id");
            foreach(var map in new[]{RidgeMap.Reference,full,cosmetic,deployed,resized,restored,
                smaller,expanded,rich})
            {
                Require(map.DirectResources(),"Direct and published resource geometry differ");
                var rows=map.PickupRows;
                Require(rows!=null && map.DirectResources() && ReferenceEquals(rows,map.PickupRows),
                    "Warm resource read changed or rebuilt pickup geometry");
            }
            Require(ReferenceEquals(full.PickupRows,warm),"A changed survey replaced the original rows");
            CoastalResources(full);
            SurveyObservations(full);
        }

        // The production survey sets the wire width. Check the byte order
        // independently so a matching encoder/decoder wrap cannot hide itself.
        private static void SurveyObservations(RidgeMap paired)
        {
            var roster=new RidgeRoster(MatchFixtures.People(RidgeCapacity.Participants));
            var survey=paired.ForRoster(roster);
            int last=survey.SiteTotal-1;
            Require(survey.SiteTotal>SeamMask.WordBits && survey.SiteTotal<=MaxSites &&
                survey.SiteTotal==survey.ResourceSlots && survey.WetNode(last) &&
                MaxSites<=SeamMask.Capacity,"Missing extended resource survey");
            var view=new DuelView { Layout=survey,ObservedSeams=default(SeamMask).With(last) }.WithRoster(roster);
            Require(view.Observed(last) && !view.Observed(last%SeamMask.WordBits) &&
                !view.Observed(-1) && !view.Observed(last+1),"Upper shoal aliased a starter seam");

            static byte[] Encode(SeamMask mask,int count)
            {
                using var stream=new MemoryStream();
                using var writer=new BinaryWriter(stream);
                DuelWire.WriteSeams(writer,mask,count);
                return stream.ToArray();
            }
            static SeamMask Decode(byte[] bytes,int count)
            {
                using var reader=new BinaryReader(new MemoryStream(bytes,false));
                var mask=DuelWire.ReadSeams(reader,count);
                Require(reader.BaseStream.Position==bytes.Length,"Unread observation word");
                return mask;
            }

            for(int count=1;count<=SeamMask.Capacity;count++)
            {
                int id=count-1;
                var mask=default(SeamMask).With(id);
                var expected=new byte[(id/(8*sizeof(ulong))+1)*sizeof(ulong)];
                expected[id/8]=(byte)(1<<(id%8));
                Require(expected.SequenceEqual(Encode(mask,count)) && Decode(expected,count)==mask &&
                    mask.With(id,false)==default && !mask.Contains(-1) && !mask.Contains(SeamMask.Capacity),
                    $"Observation bit {id} wrapped or changed wire position");
                if(count<SeamMask.Capacity)
                {
                    RejectRecording(()=>Encode(mask.With(count),count),"bit beyond survey on write");
                    if(count%SeamMask.WordBits!=0)
                    {
                        expected[count/8]|=(byte)(1<<(count%8));
                        RejectRecording(()=>Decode(expected,count),"unused observation bit on read");
                    }
                }
            }
            var both=default(SeamMask).With(0).With(SeamMask.WordBits);
            Require(Decode(Encode(both,MaxSites),MaxSites).With(0,false)==default(SeamMask).With(SeamMask.WordBits),
                "Clearing one observation erased its neighbour in the other word");
            foreach(int width in new[]{0,SeamMask.Capacity+1})
            {
                RejectRecording(()=>Encode(default,width),"invalid observation width on write");
                RejectRecording(()=>Decode(Array.Empty<byte>(),width),"invalid observation width on read");
            }
            foreach(int id in new[]{-1,SeamMask.Capacity})
            {
                try { _=both.With(id); }
                catch(ArgumentOutOfRangeException) { continue; }
                throw new InvalidOperationException($"Accepted observation outside storage {id}");
            }
        }

        // The land and sea survey owns placement. These small controls
        // inspect real sites, independent of AI, route and balance checks.
        private static void CoastalResources(RidgeMap map)
        {
            var coast=map.Coast!;
            int last=map.SiteTotal-1;
            int expected=MaxSites-(RidgeMap.MaxHomelands-map.Homelands.Length);
            Require(map.ResourceSlots==expected && map.SiteTotal==expected &&
                map.SiteTotal<=SeamMask.Capacity && map.DrySites==expected-RidgeMap.MaxWaterShoals &&
                coast.Shoals.Length==RidgeMap.MaxWaterShoals && coast.Seams.Length==RidgeMap.MaxShoreSeams,
                "Incomplete coastal resource survey");
            var packet=new DuelView { Layout=map, ObservedSeams=default(SeamMask).With(last) }.WithRoster(RidgeRoster.Pair(Side.Custodians,Side.FarShore,false));
            Require(packet.Observed(last) && !packet.Observed(0) && !packet.Observed(last+1) &&
                map.WetNode(last) && map.PickupAt(last,0)==coast.Shoals[^1] && map.DirectResources(),
                "Coastal resource identity, pickup or observation aliased");
            bool refused=false;
            try { map.Site(last+1); }
            catch(ArgumentOutOfRangeException) { refused=true; }
            Require(refused,"Accepted a site beyond the last observation bit");
            var all=RidgeConfig.Standard;
            var limited=Preset((GridField("coastSeams"),1),(GridField("shoalPairs"),1));
            var seen=new System.Collections.Generic.HashSet<(int X,int Y)>();
            // The surveyed land and water positions, material mix and
            // configured shoal groups matter regardless of any tray label.
            int land=0, sea=0, limitedSea=0, limitedLand=0;
            int shoalsPerPair=RidgeCoast.ShoalCount/RidgeConfig.MaxShoalPairs;
            var centers=new System.Collections.Generic.Dictionary<int,(int X,int Y)>();
            static bool OuterThird(long distance2,long extent2) =>
                extent2>0 && checked(9*distance2>4*extent2);
            var deployed=map.ForDeployment();
            // A dry crop boundary is not a shoreline. Use an independently
            // verified dry strip whose unclipped query extends off the map.
            const int reach=2*RidgeCoast.DockHalf;
            bool testedRim=false;
            for(int r=map.NearEdge+reach;r<map.LandMargin-reach;r+=reach)
            {
                int x=OriginX+r,y=map.Bottom;
                if(!coast.Dry(x,y-reach,reach,reach) || map.TidalBank(x,y,reach,reach)) continue;
                Require(!coast.Dry(x,y,reach,reach) && !map.MineralWaterEdge(x,y,reach),
                    "Survey rewarded the dry map border as a mineral water edge");
                testedRim=true;
                break;
            }
            Require(testedRim,"Missing dry boundary negative control");
            for(int i=0;i<map.SiteTotal;i++)
            {
                if(!map.CoastNode(i)) continue;
                var p=map.Site(i);
                Require(seen.Add((p.X,p.Y)) && map.Active(all,i) && map.Deposit(all,i,RidgeCapacity.PairedSeats)>0,
                    $"Missing or duplicate resource {i} at {p.X},{p.Y}");
                if(map.WetNode(i))
                {
                    Require(coast.Wet(p.X,p.Y) && map.MineralWaterEdge(p.X,p.Y,reach) &&
                        coast.Navigable(p.X,p.Y) && coast.Depth(p.X,p.Y)>=RidgeCoast.Draft &&
                        map.Deposit(all,i,RidgeCapacity.PairedSeats)==ExpectedShoal(all) &&
                        map.Active(limited,i)==((i-map.DrySites)%RidgeCoast.ShoalCount<limited.ShoalPairs*shoalsPerPair),
                        $"Stranded shoal or wrong stock {i}");
                    sea++;
                    if(map.Active(limited,i)) limitedSea++;
                }
                else
                {
                    var size=map.Scale.DryOre(p.Type);
                    int w=size.HalfX,d=size.HalfY;
                    Require(coast.Dry(p.X,p.Y,w,d) && !map.RiverWet(p.X,p.Y) && !map.TidalBank(p.X,p.Y,w,d) &&
                        !map.CliffBank(p.X,p.Y,w,d) && map.Active(limited,i)!=IsRare(p.Type) &&
                        map.Deposit(all,i,RidgeCapacity.PairedSeats)==ExpectedShore(all,IsRare(p.Type)),
                        $"Submerged seam or wrong material {i}");
                    var left=map.PickupAt(i,0);
                    var center=map.PickupAt(i,SlotCount/2);
                    var right=map.PickupAt(i,SlotCount-1);
                    Require(map.ExtractionAccess(center.X,center.Y) &&
                        RidgeConvoy.Clear(deployed,Hull.Worker,left.X,left.Y,right.X,right.Y) &&
                        RidgeConvoy.Clear(deployed,Hull.Worker,right.X,right.Y,left.X,left.Y),
                        $"Seam {i} has no connected, traversable worker frontage");
                    land++;
                    if(map.Active(limited,i)) limitedLand++;
                    centers.Add(i,center);
                }
            }
            Require(land==coast.Seams.Length && sea==coast.Shoals.Length &&
                limitedSea*all.ShoalPairs==sea*limited.ShoalPairs &&
                limitedLand*all.CoastSeams==land*limited.CoastSeams,
                "Incomplete coastal resource coverage or configured material mix");
            foreach(var point in coast.Seams) Require(seen.Contains(point),"Missing surveyed seam");
            foreach(var point in coast.Shoals) Require(seen.Contains(point),"Missing surveyed shoal");

            // Measure the whole survey against the nearest reachable founding
            // option. A small homeland need not duplicate a large one's
            // opportunities. A disconnected field is no proof of land access.
            var pads=map.Homelands.ToArray();
            var unlinked=centers.Keys.ToHashSet();
            long outer2=0,extent2=0,starter2=0;
            foreach(int pad in pads)
            {
                var starts=pads.Select(p=>map.Pad(p)).Where(p=>map.MainlandAccess(pad,p.X,p.Y)).ToArray();
                Require(starts.Length>0,$"No founding point on pad {pad}'s connected ground");
                long Distance((int X,int Y) point)
                {
                    long nearest=long.MaxValue;
                    foreach(var home in starts)
                    {
                        long dx=(long)point.X-home.X,dy=(long)point.Y-home.Y;
                        nearest=Math.Min(nearest,dx*dx+dy*dy);
                    }
                    return nearest;
                }
                long frontier2=0,seam2=0;
                foreach(var cell in map.MainlandSites(pad)) frontier2=Math.Max(frontier2,Distance(cell));
                Require(frontier2>0,$"No usable mainland beyond home {pad}");
                int reached=0;
                foreach(var pair in centers)
                {
                    if(!map.MainlandAccess(pad,pair.Value.X,pair.Value.Y)) continue;
                    unlinked.Remove(pair.Key);
                    reached++;
                    seam2=Math.Max(seam2,Distance(pair.Value));
                }
                var starter=map.PickupAt(HomeNode(pad),SlotCount/2);
                Require(map.MainlandAccess(pad,starter.X,starter.Y),$"Home {pad} lost its starting frontage");
                starter2=Math.Max(starter2,Distance(starter));
                outer2=Math.Max(outer2,seam2);
                extent2=Math.Max(extent2,frontier2);
                Console.WriteLine($"Home {pad} reachable seams={reached} outer={Math.Sqrt(seam2):F0} mm "+
                    $"mainland={Math.Sqrt(frontier2):F0} mm");
            }
            Console.WriteLine($"Resource survey {map.Code} land={map.DrySites} shoals={sea} "+
                $"outside founding ground={string.Join(",",unlinked.OrderBy(id=>id))}");
            Require(!OuterThird(starter2,extent2),"Home pickups counted as external opportunity");
            Require(OuterThird(outer2,extent2),$"Missing outer resources, seam {Math.Sqrt(outer2):F0} mm, "+
                $"mainland reach {Math.Sqrt(extent2):F0} mm");
        }

        // The two-seat opening is production play. Reuse the ready cut,
        // compare the old site scan to the new selection, and check actual
        // payment against the amount removed from the home deposit.
        internal sealed record HarvestRecordedSupplyInputs(int Tick,int Rig,int Trainer);

        internal static (Duel Game,HarvestRecordedSupplyInputs Inputs) AuthorHarvestRecordedSupply()
        {
            var survey=Scenario.Situation.Proposals(ConvoyBoard(IndustrialSeed));
            var game=IndustrialStart(1,Side.FarShore,survey);
            Scenario.Record(game,Duel.Rate,1,seed:IndustrialSeed);
            IndustrialReady(game,0,false);
            for(int seat=0;seat<game.SeatCount;seat++)
                Order(game,seat,Maneuver.Found,0,(int)WorksAction.Commission);
            int trainer=Own(game,1,Hull.Base).Id;
            Order(game,1,Maneuver.Train,trainer,(int)Hull.Thimble);
            Until(game,game.Config.Duration(Hull.Thimble)+Duel.Rate,
                ()=>game.View(1).Units.Any(c=>c.Seat==1 && c.Kind==Hull.Thimble),"Missing trained Thimble");
            return (game,new HarvestRecordedSupplyInputs(game.Tick,Own(game,1,Hull.Thimble).Id,trainer));
        }

        internal static bool AtHarvestRecordedSupplyCut(Duel game,HarvestRecordedSupplyInputs inputs)
        {
            if(game.Tick!=inputs.Tick || game.Tick<=0 || game.Solo || !game.AllActiveSeatsReady ||
                game.StagedSource || game.SourceSeed!=IndustrialSeed) return false;
            var west=game.View(0);
            var east=game.View(1);
            return west.Own==Side.Custodians && east.Own==Side.FarShore &&
                west.Delivered==0 && east.Delivered==0 &&
                west.ReportedContact(RidgeHomestead.OpeningId(0,1)) is {Seat:0,Kind:Hull.Worker,Cargo:0} &&
                east.ReportedContact(inputs.Trainer) is {Seat:1,Kind:Hull.Base} &&
                east.ReportedContact(inputs.Rig) is {Seat:1,Kind:Hull.Thimble,Cargo:0};
        }

        internal static void VerifyHarvestRecordedSupplyHistory(Duel game,RecordedMatch prefix)
        {
            VerifyHarvestReadiness(game,prefix,inputs:5);
            Require(!prefix.Staged && prefix.Seed==IndustrialSeed &&
                prefix.SnapshotEvery==Duel.Rate && prefix.FingerprintEvery==1,
                "Recorded supply lost its natural start, survey or delivery cadence");
            int trainer=Own(game,1,Hull.Base).Id;
            void Command(int index,int seat,Directive expected)
            {
                var entry=prefix.Input(index);
                Require(entry.Origin==InputOrigin.Player && entry.Accepted && entry.Tick==0 &&
                    entry.Seat==seat && entry.Order.Same(expected),"Missing original industrial setup command");
            }
            for(int seat=0;seat<RidgeCapacity.PairedSeats;seat++)
                Command(RidgeCapacity.PairedSeats+seat,seat,new Directive(Maneuver.Found,0,(int)WorksAction.Commission));
            Command(4,1,new Directive(Maneuver.Train,trainer,(int)Hull.Thimble));
        }

        private static int SupplyTravel(Duel game,int seat,int id)
        {
            int speed=Actor(game,seat,id).Speed;
            Require(speed>0,"Expected a mobile home hauler");
            return (RidgeHomestead.SearchReach*Duel.Rate+speed-1)/speed;
        }

        // Reissue the actual Gather through the host, then restore immediately
        // before and after settlement. The recorded scan is the independent
        // control for the entire ordered state, including both banks.
        private static void CheckSupplySettlement(RecordedMatch match,int beforeOrder,int delivered)
        {
            var input=match.Input(beforeOrder);
            int worker=RidgeHomestead.OpeningId(0,1);
            var game=match.Fork(input.Tick,beforeOrder);
            var opening=game.View(0);
            int node=HomeNode(opening.HomePad);
            var gather=new Directive(Maneuver.Gather,worker,node);
            Require(input.Accepted && input.Seat==0 && input.Origin==InputOrigin.Player && input.Order.Same(gather) &&
                RidgeStanding.WorkerGatherEligibility(opening,opening.ReportedContact(worker)!,node)=="",
                "Missing the permitted recorded worker and home seam");
            var stream=new DuelHost.Commands();
            Require(stream.Decide(game,0,1,gather,out bool changed,out var receipt) && changed &&
                receipt.Stage==RidgeOrderStage.Accepted && receipt.Tick==input.Tick &&
                receipt.Seat==0 && receipt.Unit==worker,"Host refused the previewed Gather");
            int applied=beforeOrder+1;
            Advance(game,delivered-input.Tick-1);
            var restored=match.Open(delivered-1,applied);
            var loaded=game.View(0);
            var hand=loaded.ReportedContact(worker)!;
            var home=Own(game,0,Hull.Base);
            Require(restored.Applied==applied && restored.Game.SaveState().SequenceEqual(game.SaveState()) &&
                hand.State==Work.Return && hand.Cargo==8 && loaded.Delivered==0 && loaded.Stock==opening.Stock &&
                opening.Remaining[node]-loaded.Remaining[node]==8 && game.HarvestSample(worker).Receiver==home.Id &&
                SupplyFace(home,(hand.TargetX,hand.TargetY)) && !SupplyFace(home,(hand.X,hand.Y)),
                "Saved last leg lost its eight units, unpaid balance, or actual receiving face");
            var cut=game.CaptureCheckpoint();
            game.CheckDeliveryKeys(worker,restored.Game);
            game.Step();
            var paid=game.View(0);
            restored.Seek(delivered,applied);
            var final=game.SaveState();
            Require(final.SequenceEqual(restored.Game.SaveState()) && paid.Stock-opening.Stock==10 &&
                paid.Delivered==10 && loaded.HomeWorks.Rack-paid.HomeWorks.Rack==2 &&
                paid.Remaining[node]==loaded.Remaining[node] && paid.ReportedContact(worker)!.Cargo==0 &&
                hand.Cargo==8 && loaded.Delivered==0,"One return must post eight ore and two from the rack once");
            long operation=game.Operation;
            var stop=new Directive(Maneuver.Stop,worker);
            Require(stream.Decide(game,0,1,gather,out changed,out var retry) && !changed && retry.Equals(receipt) &&
                !stream.Decide(game,0,1,stop,out _,out _) && !stream.Decide(game,1,1,gather,out _,out _) &&
                !stream.Decide(restored.Game,0,1,gather,out _,out _) && stream.Received==1 &&
                game.Operation==operation && final.SequenceEqual(game.SaveState()),"Gather retry changed a settled load");

            var cancelled=cut.Restore();
            Order(cancelled,0,Maneuver.Stop,worker);
            void Unpaid(Duel fork,string why)
            {
                fork.Step();
                var v=fork.View(0);
                Require(v.Delivered==0 && v.Stock==loaded.Stock && v.Rare==loaded.Rare &&
                    v.HomeWorks.Rack==loaded.HomeWorks.Rack &&
                    v.Remaining[node]==loaded.Remaining[node] && v.ReportedContact(worker)!.Cargo==8,why);
            }
            Unpaid(cancelled,"Stopped return settled or lost its earned cargo");
            Order(cancelled,0,Maneuver.Gather,worker,node);
            Until(cancelled,SupplyTravel(cancelled,0,worker),()=>cancelled.HarvestSample(worker).Cargo==0,
                "Reauthorized return never settled");
            Require(cancelled.View(0).Delivered==10 && cancelled.View(0).Stock==paid.Stock &&
                cancelled.View(0).Remaining[node]==paid.Remaining[node],"Reauthorization lost or duplicated earned work");
            var foreign=cut.Restore();
            foreign.MisdirectReturn(worker,Own(foreign,1,Hull.Base).Id);
            Unpaid(foreign,"Foreign receiver earned a credit");
            var ineligible=cut.Restore();
            ineligible.MisdirectReturn(worker,worker);
            Unpaid(ineligible,"The carrier doubled as its own receiving yard");
            var malformed=cut.Restore();
            malformed.CorruptMaterial(worker);
            Unpaid(malformed,"An unknown material tag paid at a valid receiving face");
            var stale=cut.Restore();
            stale.MisdirectReturn(worker,0);
            Unpaid(stale,"A stale destination outside the receiving face paid remotely");
            Until(stale,SupplyTravel(stale,0,worker),()=>stale.HarvestSample(worker).Cargo==0,
                "The stale destination prevented a fresh lawful return");
            Require(stale.View(0).Delivered==10 && stale.View(0).Stock==paid.Stock,
                "Replanning the final approach changed the amount due");
            Console.WriteLine($"PASS host Gather, retry, cancellation and receiving face at {delivered}/{applied}");
        }

        private static void RecordedSupply()
        {
            const string id="harvest-recorded-supply";
            var (game,inputs)=Scenario.Situation.Load<HarvestRecordedSupplyInputs>(id,startGameplay:false);
            using var journal=game.Recording!;
            var baseline=ForkHarvestComparison(game,journal,out var reference);
            using var controlJournal=reference;
            int rig=inputs.Rig;
            int firstDelivery=0;
            byte[] Delivery(Duel branch,MatchRecording recording,bool scan,out (int Receivers,int Stands) visited,
                out (int Collectors,int Hits,int Reads) work)
            {
                using var timing=Scenario.TimedGameplay(branch,scan ? "scan" : "indexed");
                var initial=branch.View(0);
                int worker=RidgeHomestead.OpeningId(0,1),node=HomeNode(initial.HomePad);
                branch.BeginSupplyChecks(scan);
                // A second cycle starts at the receiving face. Its route
                // can be longer than the opening worker's short first leg.
                // Bound travel separately from the real extraction clock.
                DuelView Drop(DuelView prior,int seat,int id,int seam,bool home,int cycle)
                {
                    int travel=SupplyTravel(branch,seat,id);
                    Until(branch,travel+branch.Config.GatherTicks,()=>branch.HarvestSample(id).Cargo>0,
                        $"No load on seat {seat} haul {cycle}");
                    var carrier=Actor(branch,seat,id);
                    int load=carrier.Cargo;
                    var loaded=branch.View(seat);
                    Require(load>0 && (!home || load==branch.Config.Load(false)) &&
                        prior.Remaining[seam]-loaded.Remaining[seam]==load && prior.Stock==loaded.Stock &&
                        branch.HarvestSample(id).Source==seam,
                        $"Incorrect extraction or early credit on seat {seat} haul {cycle}");
                    Until(branch,travel,()=>branch.HarvestSample(id).Cargo==0,
                        $"No loaded return on seat {seat} haul {cycle}");
                    var delivered=branch.View(seat);
                    int paid=delivered.Delivered-prior.Delivered;
                    int mined=prior.Remaining[seam]-delivered.Remaining[seam];
                    int released=prior.HomeWorks.Rack-delivered.HomeWorks.Rack;
                    Require(mined==load && paid==mined+(home ? released : 0) &&
                        delivered.Stock-prior.Stock==paid && Actor(branch,seat,id).Cargo==0,
                        $"Incorrect delivery, stock or rack accounting on seat {seat} haul {cycle}");
                    Console.WriteLine($"PASS supply scan={scan}, seat={seat}, haul={cycle}, load={load}, paid={paid}, tick={branch.Tick}");
                    return delivered;
                }
                Order(branch,0,Maneuver.Gather,worker,node);
                var first=Drop(initial,0,worker,node,true,1);
                if(scan) firstDelivery=first.Tick;
                Drop(first,0,worker,node,true,2);
                Order(branch,0,Maneuver.Stop,worker);
                var east=branch.View(1);
                int seam=HomeNode(east.HomePad);
                Order(branch,1,Maneuver.Gather,rig,seam);
                Drop(east,1,rig,seam,false,1);
                visited=branch.SupplyWork;
                work=branch.SupplySelection;
                CapacityReplay(recording,branch);
                return recording.Capture().Encode();
            }
            (int Receivers,int Stands) full=default;
            (int Collectors,int Hits,int Reads) all=default;
            byte[] control=Array.Empty<byte>();
            int preDispatch=controlJournal.InputCount;
            Scenario.Situation.CompareDirect(id,inputs,baseline,"scan",()=>
            {
                control=Delivery(baseline,controlJournal,true,out full,out all);
                return (control,controlJournal.InputCount-preDispatch);
            },validEndReport:true);
            var indexed=Delivery(game,journal,false,out var scoped,out var selected);
            RequireHarvestCut(game,baseline);
            Console.WriteLine($"HARVEST collectors/hits/reads scan={all} indexed={selected}");
            Require(selected.Collectors>0 && selected.Collectors<all.Collectors && all.Hits==0 &&
                selected.Hits>0 && selected.Reads<all.Reads,"Industrial sleep or approach reuse missing");
            Console.WriteLine($"SUPPLY receivers/stands scan={full} indexed={scoped}");
            Require(control.SequenceEqual(indexed) && scoped.Receivers>0 && scoped.Receivers<full.Receivers &&
                scoped.Stands>0 && scoped.Stands<full.Stands,
                "The producer selection changed recorded orders or retained the all-seat scan");
            CheckSupplySettlement(RecordedMatch.Read(control),preDispatch,firstDelivery);

            // Compare the completed host cut with the actual, independently
            // decoded player inputs. These are also the fields returned by
            // the native history verifier, in seat order.
            var state=game.SaveState();
            for(int seat=0;seat<game.SeatCount;seat++)
            {
                var report=game.View(seat);
                var packet=SeatPacket(report,out var decoded);
                int seam=HomeNode(report.HomePad);
                var facts=game.HarvestFacts(seat,seam);
                var reading=Duel.SeamObservation.From(decoded,seam);
                Require(decoded.Seat==seat && decoded.Tick==game.Tick &&
                    facts.Layout.SameSurvey(decoded.Layout) && facts.Layout.SameDeposits(decoded.Layout) &&
                    reading.Known && reading.Node==seam && reading.Knowledge==facts.Reading.Knowledge &&
                    reading.Tick==facts.Reading.Tick && reading.Amount==facts.Reading.Amount &&
                    decoded.Stock==report.Stock && decoded.Delivered==report.Delivered,
                    $"Host and player disagreed about the completed haul on seat {seat}");
                if(seat==0)
                {
                    int worker=RidgeHomestead.OpeningId(seat,1);
                    Require(RidgeStanding.WorkerGatherEligibility(decoded,decoded.ReportedContact(worker)!,seam)=="" &&
                        RidgeStanding.WorkerGatherEligibility(decoded,report.ReportedContact(worker)!,seam)!="",
                        "The player lost a legal worker or borrowed one from another report");
                }
                Console.WriteLine($"SUPPLY seat={seat} survey={decoded.Layout.SurveyStamp:X16} packet={ScenarioFiles.Hash(packet)}");
            }
            Require(state.SequenceEqual(game.SaveState()) && indexed.SequenceEqual(journal.Capture().Encode()),
                "Inspecting the delivered supply changed command history or game state");
            Console.WriteLine($"SUPPLY recorded={ScenarioFiles.Hash(indexed)} tick={game.Tick} applied={journal.InputCount} state={ScenarioFiles.Hash(state)}");
        }

        // Staged competition at a single yard covers manual and automatic
        // orders, cancellation, paid stores and same-poll reassignment.
        private static void SupplyCompetition()
        {
            var opening=DeployedMatch();
            // The input is a legal occupied opening. ServiceCompetition
            // creates deliberately overlapping ties inside each detached branch.
            var checkpoint=opening.CaptureCheckpoint();
            byte[] Dispatch(bool scan)
            {
                var match=checkpoint.Restore();
                match.BeginSupplyChecks(scan);
                match.ServiceCompetition(0,true);
                Require(match.SupplyWork.Receivers>0,"No ammunition source was checked");
                return match.SaveState();
            }
            Require(Dispatch(true).SequenceEqual(Dispatch(false)),"Changed ammunition dispatch after cancellation");
        }

        // Repeated paid dispatch to the identical lot reuses only terrain.
        // Verify the charge, refund, repeat payment and exact final build.
        internal sealed record HarvestPaidDepotInputs(int Tick,int Crew,int X,int Y);

        private static RidgeConfig HarvestPaidDepotRules() => CapacityRules(("startAlloy",2000),("Depot.ticks",30));

        internal static (Duel Game,HarvestPaidDepotInputs Inputs) AuthorHarvestPaidDepot()
        {
            var survey=Scenario.Situation.Proposals(RidgeMap.Generate(IndustrialSeed));
            var game=CapacityGame(HarvestPaidDepotRules(),solo:false,survey:survey);
            Scenario.Record(game,Duel.Rate,1,seed:IndustrialSeed);
            CapacityStart(game);
            int crew=Own(game,0,Hull.Worker).Id;
            var lot=LotPoint(game,0,crew,Hull.Depot,1);
            return (game,new HarvestPaidDepotInputs(game.Tick,crew,lot.X,lot.Y));
        }

        internal static bool AtHarvestPaidDepotCut(Duel game,HarvestPaidDepotInputs inputs)
        {
            if(game.Tick!=1 || inputs.Tick!=game.Tick || game.Solo || !game.AllActiveSeatsReady ||
                game.StagedSource || game.SourceSeed!=IndustrialSeed || !game.Config.Equals(HarvestPaidDepotRules()))
                return false;
            var view=game.View(0);
            return view.ReportedContact(inputs.Crew) is {Seat:0,Kind:Hull.Worker,Placement:false,PaidAlloy:0} &&
                !view.Units.Any(c=>c.Seat==0 && c.Kind==Hull.Depot) &&
                RidgeSiting.Probe(view,inputs.Crew,Hull.Depot,inputs.X,inputs.Y).Length==0;
        }

        internal static void VerifyHarvestPaidDepotHistory(Duel game,RecordedMatch prefix)
        {
            Require(game.Tick==1 && !prefix.Staged && prefix.Seed==IndustrialSeed &&
                prefix.SnapshotEvery==Duel.Rate && prefix.FingerprintEvery==1,
                "Paid depot lost its natural start, survey or dispatch cadence");
            VerifyHarvestReadiness(game,prefix,inputs:2);
        }

        private static void PaidSite()
        {
            const string id="harvest-paid-depot";
            var (game,inputs)=Scenario.Situation.Load<HarvestPaidDepotInputs>(id,startGameplay:false);
            using var indexed=game.Recording!;
            var baseline=ForkHarvestComparison(game,indexed,out var reference);
            using var control=reference;
            int crew=inputs.Crew;
            var lot=(inputs.X,inputs.Y);
            byte[] Build(Duel branch,MatchRecording journal,bool scan)
            {
                using var timing=Scenario.TimedGameplay(branch,scan ? "scan" : "indexed");
                branch.BeginSupplyChecks(scan);
                int stock=branch.View(0).Stock;
                int paid=stock-branch.Config.Price(Hull.Depot);
                var place=new Directive(Maneuver.PlaceDepot,crew,lot.X,lot.Y);
                Scenario.Order(branch,0,place);
                Require(branch.View(0).Stock==paid && Actor(branch,0,crew).Placement,"Missing paid claim");
                Order(branch,0,Maneuver.Stop,crew);
                Require(branch.View(0).Stock==stock && !Actor(branch,0,crew).Placement,"Wrong uncommitted refund");
                Scenario.Order(branch,0,place);
                Require(branch.View(0).Stock==paid && (branch.SupplySelection.Hits>0)==!scan,
                    "A repeated dispatch lost its fee or approach");
                Until(branch,60*Duel.Rate,()=>branch.View(0).Units.Any(c=>c.Seat==0 && c.Kind==Hull.Depot &&
                    At(c,lot) && c.BuildTicks==0),"No committed depot");
                Require(branch.View(0).Stock==paid && Actor(branch,0,crew).State==Work.Idle,
                    "The delivered foundation lost escrow or retained its builder");
                CapacityReplay(journal,branch);
                return journal.Capture().Encode();
            }
            byte[] controlBytes=Array.Empty<byte>();
            int preDispatch=control.InputCount;
            Scenario.Situation.CompareDirect(id,inputs,baseline,"scan",()=>
            {
                controlBytes=Build(baseline,control,true);
                return (controlBytes,control.InputCount-preDispatch);
            },validEndReport:true);
            Require(controlBytes.SequenceEqual(Build(game,indexed,false)),"Paid dispatch or construction replay changed");
            RequireHarvestCut(game,baseline);
            Console.WriteLine("PASS paid depot approach, one charge, released builder and exact replay under both supply selectors");
        }

        internal sealed record HarvestBridgeRetryInputs(int Crew,int Span,int West,int East,int Stock);

        internal static (Duel Game,HarvestBridgeRetryInputs Inputs) AuthorHarvestBridgeRetry()
        {
            var survey=Scenario.Situation.Proposals(RidgeMap.Generate(IndustrialSeed,false));
            var game=new Duel(Arena.Ridge,Side.FarShore,Side.Custodians,RiverSettings(),false,survey);
            Scenario.Record(game,seed:IndustrialSeed);
            CapacityStart(game);
            var worker=Own(game,0,Hull.Worker);
            // Bound the approach independently of the opening's position.
            // The order must still enter through the live field permit.
            var order=StageDueEngineering(game,worker);
            return (game,new HarvestBridgeRetryInputs(worker.Id,order.X,order.Y,order.Y2,game.View(0).Stock));
        }

        internal static bool AtHarvestBridgeRetryCut(Duel game,HarvestBridgeRetryInputs inputs)
        {
            if(game.Tick!=1 || game.SourceSeed!=IndustrialSeed || !game.StagedSource || game.Solo ||
                !game.AllActiveSeatsReady || !game.Config.Equals(RiverSettings())) return false;
            var view=game.View(0);
            return view.Own==Side.FarShore && view.Stock==inputs.Stock &&
                view.Stock>=game.Config.BridgePrice(view.Own,true) && inputs.West!=inputs.East &&
                view.Layout.IsField(inputs.Span) && view.Layout.CanBridge(inputs.Span,inputs.West,inputs.East) &&
                view.ReportedContact(inputs.Crew) is { Seat:0,Kind:Hull.Worker,State:Work.Idle,PaidAlloy:0 };
        }

        internal static void VerifyHarvestBridgeRetryHistory(Duel game,RecordedMatch cut)
        {
            Require(cut.Staged && !cut.StagedAtStart && cut.Seed==IndustrialSeed && cut.StartTick==0 &&
                cut.EndTick==game.Tick && cut.InputCount==RidgeCapacity.PairedSeats+1,
                "The paid bridge retry lost its original readiness and fitted approach.");
            for(int seat=0;seat<RidgeCapacity.PairedSeats;seat++)
            {
                var ready=cut.Input(seat);
                Require(ready.Origin==InputOrigin.Player && ready.Seat==seat && ready.Tick==0 &&
                    ready.Accepted && ready.Order.Same(Ready),"Missing original bridge retry readiness order.");
            }
            var fixture=cut.Input(RidgeCapacity.PairedSeats);
            Require(fixture.Origin==InputOrigin.Fixture && fixture.Seat==-1 && fixture.Tick==game.Tick &&
                fixture.Accepted && fixture.Data!=null && fixture.FixtureIds(out _).IsEmpty,
                "Missing fitted engineer approach before the first paid bridge order.");
        }

        private static void PaidBridgeRetry()
        {
            const string id="harvest-paid-bridge-retry";
            var (game,inputs)=Scenario.Situation.Load<HarvestBridgeRetryInputs>(id,startGameplay:false);
            using var capture=game.Recording!;
            int crew=inputs.Crew;
            var before=game.View(0);
            var order=RidgeBridgePermit.Place(before.Layout,crew,inputs.Span,inputs.West,inputs.East);
            int fee=game.Config.BridgePrice(before.Own,true);
            int paid=before.Stock-fee;
            Console.WriteLine($"CHECK paid bridge retry on {before.Layout.Code}, span {order.X}, tick {game.Tick}");
            game.VerifyBridgeCrews(0);
            Scenario.Order(game,0,order);
            game.VerifyBridgeCrews(1);
            var booked=Actor(game,0,crew);
            Require(game.View(0).Stock==paid && booked.PaidAlloy==fee && !booked.RouteHeld &&
                (booked.X,booked.Y)!=(booked.TargetX,booked.TargetY),
                "Bridge approach did not route and take escrow before handoff");
            var ground=game.CheckpointTerrain.DepositGround();
            var pending=capture.Capture();
            var fork=pending.Timeline.Open(pending.Timeline.End,ground).VerifiedGame;
            using var retry=Scenario.Situation.ContinueBranch(id,fork,pending,"paid-retry");
            RequireHarvestCut(game,fork);
            fork.VerifyBridgeCrews(1);
            Order(fork,0,Maneuver.Stop,crew);
            fork.VerifyBridgeCrews(0);
            Require(fork.View(0).Stock==before.Stock && Actor(fork,0,crew).PaidAlloy==0,
                "Paid approach did not refund");
            Scenario.Order(fork,0,order);
            fork.VerifyBridgeCrews(1);
            game.VerifyBridgeCrews(1);
            Require(fork.View(0).Stock==paid && Actor(fork,0,crew).PaidAlloy==fee,"Retry charged twice");
            using(Scenario.TimedGameplay(fork,"paid-retry-first-stride")) Advance(fork,1);
            var walking=Actor(fork,0,crew);
            Require(walking.State==Work.Engineer && walking.PaidAlloy==fee && !walking.RouteHeld &&
                walking.WorkTicks==booked.WorkTicks && (walking.X,walking.Y)!=(booked.X,booked.Y),
                "Retried engineer did not advance toward the landing before work");
            CapacityReplay(retry,fork).VerifyBridgeCrews(1);
            Console.WriteLine("PASS paid bridge approach, refund, retry and restored crew membership");
        }

        private static void WorkingBridge()
        {
            var crossing=IndustrialStart(1,Side.FarShore);
            IndustrialReady(crossing,0,false);
            crossing.CheckWorkingBridge();
        }

        internal sealed record HarvestSitingInputs(bool Compact,bool Reversed,int FirstHome,int SecondHome);

        internal static string HarvestSitingRecipe(bool compact,bool reversed) =>
            $"harvest-siting-{(compact ? "compact" : "wide")}-{(reversed ? "reversed" : "original")}";

        internal static (Duel Game,HarvestSitingInputs Inputs) AuthorHarvestSiting(bool compact,bool reversed)
        {
            const int seats=RidgeCapacity.PairedSeats;
            var people=MatchFixtures.People(seats,computers:true);
            var roster=new RidgeRoster(people);
            var survey=Scenario.Situation.Proposals(RidgeMap.Generate(HarvestSurveySeed,compact).ForRoster(roster));
            var deployment=new RidgeDeployment(roster,survey,MatchFixtures.Rules(seats));
            var starts=Enumerable.Range(0,seats).Select(seat=>deployment[seat]).ToArray();
            if(reversed)
            {
                var exchanged=new RidgeRoster(people.Select(p=>new RidgeParticipant(p.Id,p.Team,
                    RidgeSeats.OtherFaction(p.Faction),p.Controller)).ToArray());
                deployment=RidgeDeployment.Restore(exchanged,deployment.Map,deployment.Config,starts);
            }
            var game=new Duel(deployment);
            Scenario.Record(game,watch:true,seed:HarvestSurveySeed,openingTerrain:survey);
            game.WatchTick();
            return (game,new HarvestSitingInputs(compact,reversed,starts[0].Pad,starts[1].Pad));
        }

        internal static bool AtHarvestSitingCut(Duel game,HarvestSitingInputs inputs,bool compact,bool reversed)
        {
            const int seats=RidgeCapacity.PairedSeats;
            if(inputs.Compact!=compact || inputs.Reversed!=reversed || game.Tick!=1 || game.SourceSeed!=HarvestSurveySeed ||
                game.SeatCount!=seats || game.Participants.Paired || !game.CanWatch || game.StagedSource ||
                !game.AllActiveSeatsReady || game.Deployment==null || inputs.FirstHome==inputs.SecondHome ||
                !game.Config.Equals(MatchFixtures.Rules(seats)) ||
                !game.CheckpointTerrain.MatchesDraw(HarvestSurveySeed,compact,game.Config.CoverCount)) return false;
            for(int seat=0;seat<seats;seat++)
            {
                var participant=game.Participants[seat];
                var view=game.View(seat);
                int home=seat==0 ? inputs.FirstHome : inputs.SecondHome;
                Side faction=(seat==0)!=reversed ? Side.Custodians : Side.FarShore;
                if(participant.Faction!=faction || participant.Controller!=RidgeController.Computer ||
                    view.HomePad!=home || game.Deployment[seat].Pad!=home ||
                    view.Units.Count(u=>u.Seat==seat && u.Kind==Hull.Worker && u.State==Work.Idle)!=SlotCount)
                    return false;
            }
            return true;
        }

        internal static void VerifyHarvestSitingHistory(Duel game,RecordedMatch cut)
        {
            if(cut.Staged || cut.Seed!=HarvestSurveySeed || cut.StartTick!=0 || cut.EndTick!=1 ||
                cut.InputCount!=RidgeCapacity.PairedSeats || game.Tick!=cut.EndTick)
                throw new InvalidDataException("Harvest siting lost its original two-controller Watch opening.");
            for(int seat=0;seat<RidgeCapacity.PairedSeats;seat++)
            {
                var input=cut.Input(seat);
                if(input.Seat!=seat || input.Tick!=0 || input.Origin!=InputOrigin.Controller || !input.Accepted ||
                    !input.Order.Same(new Directive(Maneuver.Commit,1)))
                    throw new InvalidDataException($"Harvest siting changed the opening commitment for seat {seat}.");
            }
        }

        // Stage visible threats at both receiving fronts. Reverse the
        // factions on the same accepted starts and keep the original
        // ore-side attack as a distinct posture. The controller chooses
        // whether to buy a tower. Require each physical start to witness a
        // genuine paid tower and run the independent blocked-door controls.
        private static void HarvestSiting(bool compact)
        {
            const int seats=RidgeCapacity.PairedSeats;
            var witnessed=new HashSet<Side>();
            var witnessedStarts=new HashSet<int>();
            RidgeStart[]? starts=null;
            RidgeMap? survey=null;
            foreach(bool reversed in new[]{false,true})
            {
                string key=HarvestSitingRecipe(compact,reversed);
                var (source,_)=Scenario.Situation.Load<HarvestSitingInputs>(key,startGameplay:false,openingTerrain:survey);
                using var setup=source.Recording!;
                var ground=source.CheckpointTerrain.DepositGround();
                survey??=ground;
                Require(survey.SameSurvey(ground) && survey.SameDeposits(ground),"Harvest factions used different ground or deposits");
                var deployment=source.Deployment!;
                starts??=Enumerable.Range(0,seats).Select(seat=>deployment[seat]).ToArray();
                for(int seat=0;seat<seats;seat++)
                {
                    var a=starts[seat];
                    var b=deployment[seat];
                    Require((a.Pad,a.X,a.Y,a.Heading)==(b.Pad,b.X,b.Y,b.Heading),
                        $"Harvest reversal moved the physical starting site for seat {seat}");
                }
                var prefix=setup.Capture();
                var sibling=prefix.Timeline.Open(prefix.Timeline.End,ground).VerifiedGame;
                using var otherRecording=Scenario.Situation.ContinueBranch(key,sibling,prefix,"opposite-front");
                RequireHarvestCut(source,sibling);
                Witness(source,opposite:false,ground,cold:!reversed);
                Witness(sibling,opposite:true,ground,cold:false);
            }
            foreach(var start in starts!)
                Require(witnessedStarts.Contains(start.Pad),
                    $"No paid harvest-defence tower on physical home {start.Pad} of {survey!.Code} across both fronts");
            foreach(var faction in new[]{Side.Custodians,Side.FarShore})
                Require(witnessed.Contains(faction),
                    $"No paid harvest-defence tower for {faction} on {survey!.Code} across both deployments");

            void Witness(Duel field,bool opposite,RidgeMap ground,bool cold)
            {
                for(int seat=0;seat<seats;seat++)
                {
                    var view=field.View(seat);
                    int node=HomeNode(view.HomePad);
                    foreach(var u in view.Units.Where(u=>u.Seat==seat && u.Kind==Hull.Worker))
                        Scenario.Order(field,seat,new Directive(Maneuver.Gather,u.Id,node,flags:OrderFlags.Direct));
                    var site=new RidgeSite(Own(field,seat,Hull.Base));
                    var pickup=view.Layout.PickupAt(node,SlotCount/2);
                    bool oreSide=site.ToLocal(pickup.X,pickup.Y).Y<0;
                    int attacker=field.StageHarvestRaid(site,opposite ? !oreSide : oreSide);
                    if(opposite && attacker==0)
                    {
                        Console.WriteLine($"No physically clear patrol stand opposite the ore at {view.Layout.Code}, home {view.HomePad}");
                        attacker=field.StageHarvestRaid(site,oreSide);
                    }
                    Require(attacker>0 && field.View(seat).ReportedContact(attacker)!=null,
                        $"No legal visible raid on home {view.HomePad}, seat {seat}");
                }
                field.CheckWatchOpening(seats*(RidgeCapacity.OpeningMobiles(field.Config)+1));
                var recording=field.Recording!;
                int beforeRaidResponse=recording.InputCount;
                using(Scenario.TimedGameplay(field,opposite ? "opposite-front-response" : "ore-front-response"))
                    field.WatchTick();
                var (history,_)=Scenario.ReplayExport(field,recording,cold ? null : ground);
                var replay=history.Timeline.Open(history.Timeline.At(history.StartTick,0),ground);
                for(int index=beforeRaidResponse;index<history.InputCount;index++)
                {
                    var input=history.Inputs[index];
                    var order=input.Order;
                    if(input.Origin!=InputOrigin.Controller || order.Action!=Maneuver.PlaceTower || !input.Accepted)
                        continue;
                    int seat=input.Seat;
                    replay.Seek(input.Tick,index);
                    var view=replay.Game.View(seat);
                    var map=view.Layout;
                    var tower=RidgeSiting.Site(map,0,seat,Hull.Tower,order.X,order.Y,order.Heading);
                    var built=map.WithSites(map.Structures.Append(tower).ToArray(),map.Supports);
                    var crew=view.Units.Where(u=>u.Seat==seat && u.Kind==Hull.Worker && u.State==Work.Gather).ToArray();
                    var targets=crew.Select(u=>(u.TargetX,u.TargetY)).ToHashSet();
                    int node=HomeNode(view.HomePad);
                    Require(crew.Length==SlotCount && crew.Any(u=>(u.X,u.Y)!=(u.TargetX,u.TargetY)) &&
                        targets.Count==SlotCount && Enumerable.Range(0,SlotCount).All(i=>targets.Contains(map.PickupAt(node,i))) &&
                        crew.All(u=>RidgeConvoy.Fits(built,u.Kind,u.TargetX,u.TargetY) &&
                            RidgeConvoy.Plan(built,u.Kind,u.X,u.Y,u.TargetX,u.TargetY)!=null),
                        $"Tower would close a reserved pickup or approach for seat {seat} on {map.Code}");
                    replay.Seek(input.Tick,index+1);
                    var after=replay.Game.View(seat);
                    var builder=after.ReportedContact(order.Unit);
                    Require(builder!=null && builder.Seat==seat && builder.Placement &&
                        builder.PlannedKind==Hull.Tower && (builder.PlannedX,builder.PlannedY)==(order.X,order.Y) &&
                        builder.PaidAlloy==view.Config.Price(Hull.Tower) && after.Stock==view.Stock-builder.PaidAlloy,
                        $"Tower bid did not become a paid claim for seat {seat} on {map.Code}");
                    var incoming=crew.Where(u=>(u.X,u.Y)!=(u.TargetX,u.TargetY))
                        .OrderBy(u=>tower.Distance(u.TargetX,u.TargetY)).First();
                    Duel.CheckHarvestDoors(view,incoming,tower);
                    witnessed.Add(view.Own);
                    witnessedStarts.Add(view.HomePad);
                    Console.WriteLine($"PASS {view.Own} paid tower preserves every pickup on {map.Code}, home {view.HomePad}, opposite={opposite}");
                }
            }
        }

        internal static void HarvestLaneChecks() => Checks.RunFamilies("HARVEST_LANES");

        internal static IEnumerable<Checks.Family> HarvestLaneFamilies()
        {
            yield return new("FrontierReceivingTraffic",FrontierReceivingTraffic);
            yield return new("PickupChoice",PickupChoice);
            yield return new("PickupRecovery",PortablePickupRecoveryMatched);
            yield return new("RareCrewSupply.SplitSeams",new HarvestRareCrew(false).Run);
            yield return new("RareCrewSupply.SingleSeam",new HarvestRareCrew(true).Run);
            yield return new("DistantSupply",DistantSupply);
            yield return new("ConstructionSupply.ServiceFrontage",HarvestServiceFrontage);
            yield return new("ConstructionSupply.FourthLot",new HarvestConstructionBid(true).Run);
            yield return new("ConstructionSupply.ThirdCrew",new HarvestConstructionBid(false).Run);
            yield return new("ConstructionSupply.PaidTower",HarvestPaidTower);
            yield return new("DeliveryMisses.Seat0",new HarvestDeliveryMiss(0).Run);
            yield return new("DeliveryMisses.Seat1",new HarvestDeliveryMiss(1).Run);
            yield return new("ResourceGeometry",ResourceGeometry);
            yield return new("HarvestSiting.Wide",new HarvestSitingWidth(false).Run);
            yield return new("HarvestSiting.Compact",new HarvestSitingWidth(true).Run);
            yield return new("PaidBridgeRetry",PaidBridgeRetry);
            yield return new("PaidSite",PaidSite);
            yield return new("EconomicBodies",EconomicBodies);
            yield return new("WorkingBridge",WorkingBridge);
            yield return new("SupplyCompetition",SupplyCompetition);
            yield return new("RecordedSupply",RecordedSupply);
            yield return new("SupplyVolume",SupplyVolume);
            yield return new("PickupChanges",PickupChanges);
            yield return new("ReservationStorage",ReservationStorage);
            yield return new("ReservationOrders",ReservationOrders);
        }

        private sealed record HarvestRareCrew(bool Concentrated)
        {
            internal void Run() => RunHarvestRareCrew(Concentrated);
        }

        private static Duel HarvestConstructionField() =>
            CapacityGame(CapacityRules(("startAlloy",2000)),solo:false,survey:SupplyBidSurvey());

        internal sealed record HarvestConstructionInputs(int Tick,int Home,int Stock);

        internal static (Duel Game,HarvestConstructionInputs Inputs) AuthorHarvestConstructionOpening()
        {
            // The authored survey keeps its original exact mineral rows.
            // Readiness still runs through the two real player commands.
            var game=HarvestConstructionField();
            game.MarkStagedFixture();
            Scenario.Record(game,Duel.Rate,1);
            CapacityStart(game);
            var owner=game.View(0);
            return (game,new HarvestConstructionInputs(game.Tick,Own(game,0,Hull.Base).Id,owner.Stock));
        }

        internal static bool AtHarvestConstructionOpeningCut(Duel game,HarvestConstructionInputs inputs)
        {
            if(game.Tick!=1 || inputs.Tick!=game.Tick || game.Solo || !game.AllActiveSeatsReady ||
                !game.StagedSource || !game.FreeSites || game.SourceSeed!=615 ||
                !game.Config.Equals(CapacityRules(("startAlloy",2000)))) return false;
            var owner=game.View(0);
            return owner.Stock==inputs.Stock &&
                owner.ReportedContact(inputs.Home) is {Seat:0,Kind:Hull.Base} &&
                owner.Units.Count(u=>u.Seat==0 && u.Kind==Hull.Worker && !u.Placement)>=3 &&
                !owner.Units.Any(u=>u.Seat==0 && (u.Placement || u.Kind==Hull.Tower));
        }

        internal static void VerifyHarvestConstructionOpeningHistory(Duel game,RecordedMatch prefix)
        {
            Require(game.Tick==1 && prefix.StagedAtStart && prefix.Seed==615 &&
                prefix.SnapshotEvery==Duel.Rate && prefix.FingerprintEvery==1,
                "Construction bids lost their staged occupied opening or original cadence");
            VerifyHarvestReadiness(game,prefix,inputs:2);
        }

        private static void VerifyHarvestReadiness(Duel game,RecordedMatch prefix,int inputs)
        {
            Require(prefix.StartTick==0 && prefix.EndTick==game.Tick && prefix.InputCount==inputs,
                "Harvest cut lost its original player prefix");
            for(int seat=0;seat<RidgeCapacity.PairedSeats;seat++)
            {
                var ready=prefix.Input(seat);
                Require(ready.Origin==InputOrigin.Player && ready.Seat==seat && ready.Tick==0 &&
                    ready.Accepted && ready.Order.Same(Ready),"Missing original harvest readiness");
            }
        }

        private sealed record HarvestConstructionBid(bool FourthLot)
        {
            internal void Run()
            {
                var (game,_)=Scenario.Situation.Load<HarvestConstructionInputs>("harvest-construction-opening");
                using var recording=game.Recording!;
                // The independent dispatch control alone chooses which bids to refuse.
                game.SiteBids(FourthLot);
            }
        }

        private static void HarvestServiceFrontage() =>
            Scenario.Isolated(()=>ServiceFrontage(SupplyBidSurvey()));

        private static void HarvestPaidTower() => Scenario.Isolated(()=>
        {
            var game=HarvestConstructionField();
            CapacityStart(game);
            PaidBidCheck(game);
        });

        private sealed record HarvestDeliveryMiss(int Seat)
        {
            internal void Run() => Scenario.Isolated(()=>
            {
                var game=CapacityGame(solo:false,survey:RidgeMap.Generate(615,false));
                CapacityStart(game);
                game.CheckDeliveryMisses(Seat);
            });
        }

        private sealed record HarvestSitingWidth(bool Compact)
        {
            internal void Run() => HarvestSiting(Compact);
        }

        internal static void ValidateHarvestLaneCoverage(Checks.Family[] cases)
        {
            Action[] originals={FrontierReceivingTraffic,PickupChoice,PortablePickupRecoveryMatched,DistantSupply,
                HarvestServiceFrontage,HarvestPaidTower,ResourceGeometry,
                PaidBridgeRetry,PaidSite,EconomicBodies,WorkingBridge,
                SupplyCompetition,RecordedSupply,SupplyVolume,PickupChanges,ReservationStorage,ReservationOrders};
            foreach(Action original in originals)
                if(cases.Count(item=>item.Test==original)!=1)
                    throw new InvalidDataException("HARVEST_LANES coverage: expected one "+original.Method.Name+".");

            var seats=cases.Select(item=>item.Test.Target is HarvestDeliveryMiss check && item.Test==check.Run
                    ? check.Seat : (int?)null).Where(seat=>seat.HasValue).OrderBy(seat=>seat);
            var widths=cases.Select(item=>item.Test.Target is HarvestSitingWidth check && item.Test==check.Run
                    ? check.Compact : (bool?)null).Where(width=>width.HasValue).OrderBy(width=>width);
            if(!seats.SequenceEqual(new int?[]{0,1}) || !widths.SequenceEqual(new bool?[]{false,true}))
                throw new InvalidDataException("HARVEST_LANES coverage: expected both delivery seats and both siting widths.");

            var rare=cases.Select(item=>item.Test.Target is HarvestRareCrew check && item.Test==check.Run
                    ? check.Concentrated : (bool?)null).Where(value=>value.HasValue).OrderBy(value=>value);
            var construction=cases.Select(item=>item.Test.Target is HarvestConstructionBid check && item.Test==check.Run
                    ? check.FourthLot : (bool?)null).Where(value=>value.HasValue).OrderBy(value=>value);
            if(!rare.SequenceEqual(new bool?[]{false,true}) || !construction.SequenceEqual(new bool?[]{false,true}))
                throw new InvalidDataException("HARVEST_LANES coverage: expected both rare crew and construction variants.");
        }

        private static void EconomicBodies() => Scenario.Isolated(()=>
        {
            var field=CapacityGame(CapacityRules(("capacity",Duel.IndexedRoster)),solo:false);
            CapacityStart(field);
            field.CheckEconomicBodies(ScaleLot(field,Hull.Depot,field.Scale.Gap(Hull.Heavy,Hull.Worker),
                heading:137,seat:0));
        });

        private static void SupplyVolume() => Scenario.Isolated(()=>CapacityGame(solo:false).CheckSupplyVolume());

        private static void PickupChanges() => ReservationControl("pickup-changes",game=>
        {
            game.CheckPickupChanges();
            return game.SaveState();
        });

        private static void ReservationStorage() => ReservationControl("reservation-storage",game=>game.CheckReservationStorage());

        internal sealed record HarvestReservationOpeningInputs(int WestHome,int EastHome);

        internal static (Duel Game,HarvestReservationOpeningInputs Inputs) AuthorHarvestReservationOpening()
        {
            var map=Scenario.Situation.Proposals(RidgeMap.Generate(IndustrialSeed));
            var opening=ReservationOpening(map,recordReady:true);
            return (opening,new HarvestReservationOpeningInputs(opening.View(0).HomePad,opening.View(1).HomePad));
        }

        internal static bool AtHarvestReservationOpeningCut(Duel game,HarvestReservationOpeningInputs inputs)
        {
            if(game.Tick!=1 || game.SourceSeed!=IndustrialSeed || game.StagedSource || game.Solo ||
                !game.Participants.Paired || !game.AllActiveSeatsReady || !game.FreeSites ||
                !game.Config.Equals(CapacityRules(("capacity",Duel.IndexedRoster)))) return false;
            for(int seat=0;seat<RidgeCapacity.PairedSeats;seat++)
            {
                var view=game.View(seat);
                if(view.HomePad!=(seat==0 ? inputs.WestHome : inputs.EastHome) ||
                    view.HomeWorks.Phase==SitePhase.None ||
                    !view.Units.Any(u=>u.Seat==seat && u.Kind==Hull.Worker && u.State==Work.Idle)) return false;
            }
            return true;
        }

        internal static void VerifyHarvestReservationOpeningHistory(Duel game,RecordedMatch prefix)
        {
            Require(!prefix.Staged && prefix.Seed==IndustrialSeed,"Reservation controls lost the natural occupied opening.");
            VerifyHarvestReadiness(game,prefix,RidgeCapacity.PairedSeats);
        }

        private static void ReservationControl(string mode,Func<Duel,byte[]> check)
        {
            const string id="harvest-reservation-opening";
            var (opening,inputs)=Scenario.Situation.Load<HarvestReservationOpeningInputs>(id,startGameplay:false,
                compareRecording:false);
            using var recording=opening.Recording!;
            var game=opening.CaptureCheckpoint().Restore();
            game.RestoreKnowledge(opening.CaptureKnowledge());
            RequireHarvestCut(opening,game);
            // The opening remains valid while its detached branch exercises
            // overlapping actors and, in storage, the allocator's whole lifetime.
            Scenario.Situation.CompareDirect(id,inputs,opening,mode,()=>(check(game),0),validEndReport:true);
        }

        private static Duel ReservationOpening(RidgeMap orderMap,bool recordReady=false)
        {
            var rules=CapacityRules(("capacity",Duel.IndexedRoster));
            var nominal=orderMap.PairedHomes(0);
            Require(!CampusReport.TryOpening(orderMap,nominal.First,Side.Custodians,rules,out _) ||
                !CampusReport.TryOpening(orderMap,nominal.Second,Side.FarShore,rules,out _),
                "The forced nominal-opening control no longer demonstrates the unsupported campus");
            var opening=CapacityGame(rules,solo:false,survey:orderMap);
            if(recordReady) Scenario.Record(opening,seed:IndustrialSeed,openingTerrain:opening.CheckpointTerrain.DepositGround());
            CapacityStart(opening);
            for(int viewer=0;viewer<opening.SeatCount;viewer++)
            {
                var view=opening.View(viewer);
                Require(view.Layout.FreePlacement && view.HomeWorks.Phase!=SitePhase.None &&
                    CampusReport.TryOpening(orderMap,view.HomePad,view.Own,view.Config,out _),
                    $"Missing served occupied opening for reservation seat {viewer}");
            }
            RequireReservationDeposits(orderMap,opening);
            return opening;
        }

        private static void RequireReservationDeposits(RidgeMap expected,Duel opening)
        {
            if(!expected.SameDeposits(opening.ResourceFixtureMap))
                throw new InvalidDataException("Gather scan control changed private deposits");
        }

        private static void CheckReservationPrivateAuthority()
        {
            var publicSurvey=RidgeMap.Generate(IndustrialSeed);
            var authority=publicSurvey.WithPrivateDeposits();
            // Exercise the denied nominal campus and occupied fallback with
            // production's private draw independently of the saved fixture.
            var opening=ReservationOpening(authority);
            RejectRecording(()=>RequireReservationDeposits(publicSurvey,opening),"public reservation survey as authority");
            var proposal=Scenario.Situation.Proposals(publicSurvey);
            RejectRecording(()=>RequireReservationDeposits(proposal,opening),"proposed deposits in the occupied reservation world");
        }

        private static void RequireHarvestCut(Duel live,Duel restored)
        {
            // Compare complete authorized reports. This uses the normal wire
            // writer without rebuilding the public survey in a second reader.
            static byte[] Report(DuelView view)
            {
                using var bytes=new MemoryStream();
                using var writer=new BinaryWriter(bytes);
                DuelWire.WriteView(writer,view);
                return bytes.ToArray();
            }

            Require(live.Tick==restored.Tick && live.CanWatch==restored.CanWatch &&
                live.SeatCount==restored.SeatCount,"Harvest situation changed its live clock, audience or roster");
            for(int seat=0;seat<live.SeatCount;seat++)
                Require(Report(live.View(seat)).SequenceEqual(Report(restored.View(seat))),
                    $"Harvest situation changed the allowed view for seat {seat}");
        }

        private static Duel ForkHarvestComparison(Duel game,MatchRecording journal,out MatchRecording reference)
        {
            using var verification=Scenario.TimingVerification();
            var cut=journal.Capture();
            var checkpoint=game.CaptureCheckpoint();
            var baseline=checkpoint.Restore();
            baseline.RestoreKnowledge(game.CaptureKnowledge());
            Require(checkpoint.State.SequenceEqual(baseline.SaveState()),"Harvest cut changed authoritative state");
            RequireHarvestCut(game,baseline);
            reference=baseline.Continue(cut);
            return baseline;
        }

        internal sealed record HarvestReservationOrderInputs(int Seat,int Node,int WorkerTotal);

        internal static (Duel Game,HarvestReservationOrderInputs Inputs) AuthorHarvestReservationOrders()
        {
            var map=Scenario.Situation.Proposals(RidgeMap.Generate(IndustrialSeed));
            var opening=ReservationOpening(map);
            // These helpers author the roster and legal worker stands before
            // the recorder opens. Neither edit is part of the live order stream.
            opening.StageActiveRoster();
            var (seat,node)=opening.StageHarvestQueue();
            Scenario.Record(opening,seed:IndustrialSeed,openingTerrain:opening.CheckpointTerrain.DepositGround());
            return (opening,new HarvestReservationOrderInputs(seat,node,opening.Config.Capacity));
        }

        internal static bool AtHarvestReservationOrdersCut(Duel game,HarvestReservationOrderInputs inputs)
        {
            if(game.Tick!=1 || game.SourceSeed!=IndustrialSeed || !game.StagedSource || game.Solo ||
                !game.Participants.Paired || !game.AllActiveSeatsReady || !game.FreeSites ||
                (uint)inputs.Seat>=RidgeCapacity.PairedSeats || inputs.WorkerTotal!=Duel.IndexedRoster ||
                !game.Config.Equals(CapacityRules(("capacity",Duel.IndexedRoster)))) return false;
            for(int seat=0;seat<RidgeCapacity.PairedSeats;seat++)
            {
                var view=game.View(seat);
                if(view.HomeWorks.Phase==SitePhase.None ||
                    view.Units.Count(u=>u.Seat==seat && u.Kind==Hull.Worker && u.State==Work.Idle && u.Cargo==0 &&
                        (u.X,u.Y)==(u.TargetX,u.TargetY))!=inputs.WorkerTotal) return false;
                if(seat==inputs.Seat && (inputs.Node!=HomeNode(view.HomePad) || !view.Layout.TrySite(inputs.Node,out _)))
                    return false;
            }
            return true;
        }

        private static void ReservationOrders()
        {
            const string id="harvest-reservation-orders";
            Scenario.Isolated(CheckReservationPrivateAuthority);
            var (yard,inputs)=Scenario.Situation.Load<HarvestReservationOrderInputs>(id,startGameplay:false);
            using var indexed=yard.Recording!;
            var ground=yard.CheckpointTerrain.DepositGround();
            var prefix=indexed.Capture();
            var fullScan=prefix.Timeline.Open(prefix.Timeline.End,ground).VerifiedGame;
            using var scanRecording=Scenario.Situation.ContinueBranch(id,fullScan,prefix,"scan");
            RequireHarvestCut(yard,fullScan);
            int seat=inputs.Seat,node=inputs.Node;
            // Only the candidate query may vary between these two runs.
            byte[] Orders(Duel game,MatchRecording record,bool scan)
            {
                game.UseCandidateScans(scan,false);
                var view=game.View(seat);
                var crew=view.Units.Where(c=>c.Seat==seat && c.Kind==Hull.Worker).ToArray();
                Require(crew.Length==inputs.WorkerTotal,"The prepared yard lost workers before the first order");
                bool Gather(int id)=>game.Apply(seat,new Directive(Maneuver.Gather,id,node,flags:OrderFlags.Direct));
                int first=-1,last=-1,rejected=0;
                foreach(var actor in crew)
                {
                    if(Gather(actor.Id)) { if(first<0) first=actor.Id; }
                    else { last=actor.Id; rejected++; }
                }
                Require(first>0 && rejected==crew.Length-SlotCount && rejected>1 && Gather(first) && !Gather(last),
                    $"Full yard changed prior orders. Accepted {crew.Length-rejected} of {SlotCount} lanes.");
                Require(game.Apply(seat,new Directive(Maneuver.Stop,first)) && Gather(last),
                    "Released pickup was not reclaimed");
                int repeated=game.CheckRepeatedRefusals(first,node,scan);
                var history=record.Capture();
                Require(history.Inputs.Count(i=>!i.Accepted && i.Order.Action==Maneuver.Gather)==rejected+1+repeated,
                    "Refused Gather commands disappeared from the recording");
                var verified=CapacityReplay(record,game,scan ? null : ground);
                // Seal the legal order stream before forcing cargo. The live
                // branch has warm refusal caches that the replay does not.
                record.Dispose();
                Require(game.Recording==null,"The adverse pickup would enter the legal recording");
                verified.UseCandidateScans(scan,false);
                Scenario.Isolated(()=>
                {
                    game.CheckLoadedPickup(first,node);
                    verified.CheckLoadedPickup(first,node);
                    Require(game.SaveState().SequenceEqual(verified.SaveState()),
                        "A warmed pickup lane and its replay disagreed on loaded delivery");
                });
                return history.Encode();
            }
            Require(Orders(fullScan,scanRecording,true).SequenceEqual(Orders(yard,indexed,false)),
                "Pickup hints changed recorded orders or match state");
            Console.WriteLine("PASS full yard, destination rekeys, slot reuse, allocation rollback, loaded delivery and recorded refusals");
        }
    }
}
