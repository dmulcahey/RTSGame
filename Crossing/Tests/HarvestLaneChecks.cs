#nullable enable
using System;
using System.Linq;
using static Crossing.RidgeLayout;

namespace Crossing
{
    public sealed partial class RidgeMap
    {
        // Exercise the original survey calculations independently of the
        // published rows. No live state or alternate gameplay implementation.
        internal bool DirectResources()
        {
            for(int id=0;id<PadCount;id++)
                if(Pad(id)!=SurveyPad(id)) return false;
            for(int id=0;id<SiteTotal;id++)
            {
                var p=SurveySite(id);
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
        partial void HarvestVisit() => collectorVisits++;
        [ThreadStatic] private static int landingVisits;
        partial void LandingVisit() => landingVisits++;

        // Detached seat reports isolate job memory from physical occupancy.
        // Use the real worker wall and the first free millimetre beside it.
        internal static void CheckHarvestDoors(DuelView view,Contact incoming) =>
            RidgeOpponent.CheckHarvestDoors(view,incoming);

        private sealed partial class RidgeOpponent
        {
            internal static void CheckHarvestDoors(DuelView view,Contact incoming)
            {
                var memory=new RidgeOpponent();
                var worker=incoming.Fork();
                var map=view.Layout;
                int bank=view.BankOf(view.Seat);
                var shape=RidgeSiting.Site(map,0,view.Seat,Hull.Tower,0,0,bank:bank);
                int distance=shape.HalfY+map.Scale.Wall(worker.Kind);
                RidgeSite Lot(int extra)=>RidgeSiting.Site(map,0,view.Seat,Hull.Tower,
                    incoming.TargetX,incoming.TargetY+distance+extra,bank:bank);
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
                if(Fits(edge) || !Fits(clear) || Allowed(edge) || !blocked.HasValue ||
                    blocked.Value!=(incoming.TargetX,incoming.TargetY) ||
                    SupplyMap.BesideStand(edge,blocked.Value)!=(clear.X,clear.Y) || !Allowed(clear) || blocked.HasValue)
                    throw new Exception("Construction ignored a reserved pickup or rejected the clear boundary");
                worker.State=Work.Return;
                (worker.TargetX,worker.TargetY)=map.ServicePoint(1-bank);
                if(Allowed(edge)) throw new Exception("Loaded crew lost its remembered pickup");
                worker.State=Work.Idle;
                if(!Allowed(edge)) throw new Exception("Stopped job kept a stale pickup");
                worker.State=Work.Return;
                if(!Allowed(edge)) throw new Exception("Unobserved pickup inferred after a break");
                (worker.TargetX,worker.TargetY)=(incoming.TargetX,incoming.TargetY);
                if(Allowed(edge)) throw new Exception("Construction closed a receiving destination");
                worker.Seat=1-view.Seat;
                if(!Allowed(edge)) throw new Exception("Foreign destination reserved an owner pickup");
            }
        }

        internal void BeginSupplyChecks(bool scan)
        {
            UseCandidateScans(scan,false);
            standRows=sourceRows=staticHits=staticReads=doorVisits=lotVisits=collectorVisits=0;
        }

        internal (int Collectors,int Hits,int Reads) SupplySelection => (collectorVisits,staticHits,staticReads);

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
            var door=Enumerable.Range(0,SiteExitCount).Select(i=>SiteExit(site,i))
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
            var wall=new RidgeSite(true,blocker.Id,0,Hull.Tower,stand.X,stand.Y,scale:Scale);
            var blocked=board.WithSites(board.Structures.Append(wall).ToArray(),board.Supports);
            // A deliberately stale row would accept the sealed face. A real
            // map lookup must reject it, then permit a reversal immediately.
            if(!Clear(row,board) || !Clear(row,blocked) || Clear(null,blocked) ||
                Clear(AccessFor(blocked,host),blocked) || !Clear(AccessFor(board,host),board))
                throw new InvalidOperationException("Blocked face escaped stale-map detection");
            var turned=new RidgeSite(true,host.Id,host.Seat,host.Kind,host.X,host.Y,
                (host.Heading+1)%RidgeHeading.Turn,Scale,host.Bank);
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
            if(!CurrentPassages.FreeBanks) throw new InvalidOperationException("Missing free banks");
            var early=units.ForSeat(0).Actors.First(u=>u.Kind==Hull.Worker);
            var late=units.ForSeat(1).Actors.First(u=>u.Kind==Hull.Worker);
            var site=new RidgeSite(true,0,0,Hull.Depot,OriginX,layout.MainY,scale:Scale);
            void Assign(Unit u)
            {
                u.State=Work.Engineer;
                u.Span=2;
                u.SpanSite=u.SpanFarY=site.Y;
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
            var held=HarvestFacts(0,carrier:carrier.Id);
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

        internal void CheckReservationStorage()
        {
            units.Clear();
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
            }
            if(storage.Live!=0) throw new InvalidOperationException("Reservation columns outlived the match");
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
        // RidgeMap owns these short geometry checks. Keep them next to the
        // recorded occupancy controls while resource rows may outlive a match.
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
            var shelf=RidgeMap.Generate(47);
            var frontier=shelf.WithFrontier(true,true);
            var wild=frontier.WithWilds();
            var coast=wild.WithCoast();
            var flanks=coast.WithFlanks();
            var full=flanks.WithBights().AtScale();
            Require(full.SiteTotal==MaxSites && full.DrySites+RidgeCoast.ShoalCount==MaxSites,
                "Missing full resource boundary");
            Reject(()=>full.Site(-1),"id");
            Reject(()=>full.PickupAt(full.SiteTotal,0),"id");
            Reject(()=>full.Pad(PadCount),"id");
            Reject(()=>full.PickupAt(0,-1),"slot");
            Reject(()=>full.PickupAt(full.DrySites-1,SlotCount),"slot");
            Require(full.PickupAt(full.SiteTotal-1,SlotCount)==full.Coast!.Shoals[^1] &&
                full.PickupRows==null,"Shoal or invalid read activated dry pickups");

            var cosmetic=full.WithScale(full.Scale.WithFits(
                new RidgeScaleFit("CU-Base/gun","Elevation","Muzzle",RidgeFitPolicy.Battery,null,null,null)));
            var deployed=cosmetic.ForDeployment(true).WithPassages(0);
            Require(full.SharesResources(cosmetic) && full.SharesResources(deployed) &&
                full.PickupRows==null,"Cold public geometry changed on presentation or deployment");
            var edge=deployed.PickupAt(0,SlotCount-1);
            var warm=full.PickupRows;
            Require(warm!=null && ReferenceEquals(warm,deployed.PickupRows) &&
                full.PickupAt(0,SlotCount-1)==edge,"Cold deployment lost the shared pickup rows");

            var tray=full.Scale.DryOre(full.Site(0).Type);
            var resized=full.WithScale(full.Scale.With(new RidgeScaleEdit(tray.Key,
                width:tray.SourceWidth+tray.SourceWidth/2,depth:tray.Depth+tray.Depth/2)));
            var legacy=resized.AtScale(false);
            var smaller=full.WithFrontier(false,false);
            Require(!resized.SharesResources(full) && resized.PickupRows==null &&
                !legacy.SharesResources(resized) && !smaller.SharesResources(full),
                "Changed physical survey kept stale resource geometry");
            var changed=resized.PickupAt(0,SlotCount-1);
            Require(changed.X!=edge.X && changed.Y!=edge.Y &&
                legacy.PickupAt(0,SlotCount-1)!=changed && smaller.SiteTotal<full.SiteTotal,
                "Scale or district edit did not exercise a changed pickup");
            Reject(()=>smaller.Site(smaller.SiteTotal),"id");
            foreach(var map in new[]{RidgeMap.Reference,shelf,frontier,wild,coast,flanks,full,
                cosmetic,deployed,resized,legacy,smaller})
            {
                Require(map.DirectResources(),"Direct and published resource geometry differ");
                var rows=map.PickupRows;
                Require(rows!=null && map.DirectResources() && ReferenceEquals(rows,map.PickupRows),
                    "Warm resource read changed or rebuilt pickup geometry");
            }
            Require(ReferenceEquals(full.PickupRows,warm),"A changed survey replaced the original rows");
        }

        // The two-seat opening is production play. Reuse the ready cut,
        // compare the old site scan to the new selection, and check actual
        // payment against the amount removed from the home deposit.
        private static void RecordedSupply()
        {
            var game=IndustrialStart(1,Side.FarShore);
            using var setup=Scenario.Record(game,seed:IndustrialSeed);
            IndustrialReady(game,0,false);
            for(int seat=0;seat<game.SeatCount;seat++)
                Order(game,seat,Maneuver.Found,0,(int)WorksAction.Commission);
            Order(game,1,Maneuver.Train,Own(game,1,Hull.Base).Id,(int)Hull.Thimble);
            Until(game,game.Config.Duration(Hull.Thimble)+Duel.Rate,
                ()=>game.View(1).Units.Any(c=>c.Seat==1 && c.Kind==Hull.Thimble),"Missing trained Thimble");
            int rig=Own(game,1,Hull.Thimble).Id;
            var ready=setup.Capture();
            ready.Verify();
            byte[] Delivery(bool scan,out (int Receivers,int Stands) visited,
                out (int Collectors,int Hits,int Reads) work)
            {
                var branch=ready.Fork(game.Tick,ready.InputCount);
                using var recording=Scenario.Record(branch,Duel.Rate,1);
                var initial=branch.View(0);
                int worker=RidgeHomestead.OpeningId(0,1),node=HomeNode(initial.HomePad);
                branch.BeginSupplyChecks(scan);
                Order(branch,0,Maneuver.Gather,worker,node);
                Until(branch,20*Duel.Rate,()=>branch.View(0).Delivered>initial.Delivered,"Missing home delivery");
                var final=branch.View(0);
                int paid=final.Delivered-initial.Delivered;
                int mined=initial.Remaining[node]-final.Remaining[node];
                int released=initial.HomeWorks.Rack-final.HomeWorks.Rack;
                Require(mined==branch.Config.Load(false) && paid==mined+released &&
                    final.Stock-initial.Stock==paid && Actor(branch,0,worker).Cargo==0,
                    "The recorded home delivery changed stock, cargo or extraction");
                Until(branch,20*Duel.Rate,()=>branch.View(0).Delivered>final.Delivered,"Missing repeat delivery");
                Order(branch,0,Maneuver.Stop,worker);
                var east=branch.View(1);
                int seam=HomeNode(east.HomePad);
                Order(branch,1,Maneuver.Gather,rig,seam);
                Until(branch,60*Duel.Rate,()=>branch.View(1).Delivered>east.Delivered,"Missing industrial delivery");
                var delivered=branch.View(1);
                int received=delivered.Delivered-east.Delivered;
                Require(received>0 && delivered.Stock-east.Stock==received &&
                    east.Remaining[seam]-delivered.Remaining[seam]==received && Actor(branch,1,rig).Cargo==0,
                    "The Thimble credited an incorrect delivery");
                visited=branch.SupplyWork;
                work=branch.SupplySelection;
                CapacityReplay(recording,branch);
                return recording.Capture().Encode();
            }
            var control=Delivery(true,out var full,out var all);
            var indexed=Delivery(false,out var scoped,out var selected);
            Console.WriteLine($"HARVEST collectors/hits/reads scan={all} indexed={selected}");
            Require(selected.Collectors>0 && selected.Collectors<all.Collectors && all.Hits==0 &&
                selected.Hits>0 && selected.Reads<all.Reads,"Industrial sleep or approach reuse missing");
            Console.WriteLine($"SUPPLY receivers/stands scan={full} indexed={scoped}");
            Require(control.SequenceEqual(indexed) && scoped.Receivers>0 && scoped.Receivers<full.Receivers &&
                scoped.Stands>0 && scoped.Stands<full.Stands,
                "The producer selection changed recorded orders or retained the all-seat scan");
        }

        // Staged competition at a single yard covers manual and automatic
        // orders, cancellation, paid stores and same-poll reassignment.
        private static void SupplyCompetition()
        {
            var opening=Match();
            var checkpoint=opening.SaveState();
            byte[] Dispatch(bool scan)
            {
                var match=Duel.RestoreState(checkpoint,opening.Scale);
                match.BeginSupplyChecks(scan);
                match.ServiceCompetition(0,true);
                Require(match.SupplyWork.Receivers>0,"No ammunition source was checked");
                return match.SaveState();
            }
            Require(Dispatch(true).SequenceEqual(Dispatch(false)),"Changed ammunition dispatch after cancellation");
        }

        // Repeated paid dispatch to the identical lot reuses only terrain.
        // Verify the charge, refund, repeat payment and exact final build.
        private static void PaidSite()
        {
            var game=CapacityGame(CapacityRules(("startAlloy",2000),("Depot.ticks",30)),solo:false);
            using var setup=Scenario.Record(game,seed:IndustrialSeed);
            CapacityStart(game);
            int crew=Own(game,0,Hull.Worker).Id;
            var lot=LotPoint(game,0,crew,Hull.Depot,1);
            var ready=setup.Capture();
            ready.Verify();
            byte[] Build(bool scan)
            {
                var branch=ready.Fork(game.Tick,ready.InputCount);
                using var journal=Scenario.Record(branch,Duel.Rate,1);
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
            Require(Build(true).SequenceEqual(Build(false)),"Paid dispatch or construction replay changed");
        }

        private static void PaidBridgeRetry()
        {
            var survey=RidgeMap.Generate(IndustrialSeed,false).WithFrontier(true,true).WithWilds().AtScale();
            var game=new Duel(Arena.Ridge,Side.FarShore,Side.Custodians,RiverSettings(),false,survey,worldScale:true);
            using var capture=Scenario.Record(game,seed:IndustrialSeed);
            CapacityStart(game);
            var before=game.View(0);
            int crew=Own(game,0,Hull.Worker).Id;
            int span=RidgeBridgePermit.NextSpan(before);
            int paid=before.Stock-game.Config.BridgePrice(before.Own,true);
            const int west=SouthY-156347;
            var order=RidgeBridgePermit.Place(crew,span,west,west+10501);
            game.VerifyBridgeCrews(0);
            Scenario.Order(game,0,order);
            game.VerifyBridgeCrews(1);
            Require(game.View(0).Stock==paid,"Bridge approach did not take escrow");
            var journal=capture.Capture();
            journal.Verify();
            var fork=journal.Fork(game.Tick,journal.InputCount);
            using var retry=Scenario.Record(fork);
            fork.VerifyBridgeCrews(1);
            Order(fork,0,Maneuver.Stop,crew);
            fork.VerifyBridgeCrews(0);
            Require(fork.View(0).Stock==before.Stock,"Paid approach did not refund");
            Scenario.Order(fork,0,order);
            fork.VerifyBridgeCrews(1);
            game.VerifyBridgeCrews(1);
            Require(fork.View(0).Stock==paid,"Retry charged twice");
            Advance(fork,1);
            CapacityReplay(retry,fork).VerifyBridgeCrews(1);
        }

        // This staged opening exposes both crews' outer lanes before either
        // tower commits. A legal footprint can still strand an arriving worker.
        private static void HarvestSiting()
        {
            var history=ActiveRoster(256,RidgeCapacity.PairedSeats,Duel.Rate,maneuvers:true);
            history.Verify();
            var game=history.Fork(history.StartTick,0);
            for(int seat=0;seat<game.SeatCount;seat++)
            {
                var view=game.View(seat);
                var order=history.Inputs.Single(r=>r.Tick==history.StartTick && r.Seat==seat &&
                    r.Origin==InputOrigin.Controller && r.Order.Action==Maneuver.PlaceTower && r.Accepted).Order;
                var map=view.Layout;
                var tower=RidgeSiting.Site(map,0,seat,Hull.Tower,order.X,order.Y,order.Heading,view.BankOf(seat));
                var built=map.WithSites(map.Structures.Append(tower).ToArray(),map.Supports);
                var crew=view.Units.Where(u=>u.Seat==seat && u.Kind==Hull.Worker && u.State==Work.Gather).ToArray();
                Require(crew.Any(u=>(u.X,u.Y)!=(u.TargetX,u.TargetY)) &&
                    crew.All(u=>RidgeConvoy.Fits(built,u.Kind,u.TargetX,u.TargetY)),
                    $"Tower would close a reserved pickup for seat {seat}");
                // Here the coarse samples on this entire front conflict with
                // the crew. A guard alone falls back across headquarters.
                var home=view.Units.Single(u=>u.Seat==seat && u.Kind==Hull.Base);
                Require(crew.Any(u=>Math.Sign(u.TargetY-home.Y)==Math.Sign(tower.Y-home.Y)),
                    $"Abandoned the clear pickup front for seat {seat}");
                Duel.CheckHarvestDoors(view,crew.First(u=>(u.X,u.Y)!=(u.TargetX,u.TargetY)));
            }
        }

        internal static void HarvestLaneChecks()
        {
            HarvestSiting();
            ResourceGeometry();
            PaidBridgeRetry();
            PaidSite();
            Scenario.Isolated(()=>
            {
                var field=CapacityGame(CapacityRules(("capacity",Duel.IndexedRoster)),solo:false);
                CapacityStart(field);
                field.CheckEconomicBodies(ScaleLot(field,Hull.Depot,field.Scale.Gap(Hull.Heavy,Hull.Worker),
                    heading:137,seat:0));
            });
            Scenario.Isolated(()=>
            {
                var crossing=IndustrialStart(1,Side.FarShore);
                IndustrialReady(crossing,0,false);
                crossing.CheckWorkingBridge();
            });
            Scenario.Isolated(SupplyCompetition);
            RecordedSupply();
            Scenario.Isolated(()=>CapacityGame(solo:false).CheckSupplyVolume());
            Scenario.Isolated(()=>new Duel(Arena.Ridge,Side.Custodians,Side.FarShore,
                freePlacement:false,worldScale:false).CheckPickupChanges());
            Scenario.Isolated(()=>new Duel(Arena.Ridge,Side.Custodians,Side.FarShore,
                freePlacement:false,worldScale:false).CheckReservationStorage());
            byte[] Orders(bool scan)
            {
                var game=CapacityGame(CapacityRules(("capacity",Duel.IndexedRoster)),solo:false);
                CapacityStart(game);
                game.StageActiveRoster();
                game.MarkStagedFixture();
                game.UseCandidateScans(scan,false);
                var view=game.View(0);
                int node=HomeNode(view.HomePad);
                var crew=view.Units.Where(c=>c.Seat==0 && c.Kind==Hull.Worker).ToArray();
                bool Gather(int id)=>game.Apply(0,new Directive(Maneuver.Gather,id,node,flags:OrderFlags.Direct));
                byte[] bytes;
                int first=-1,last=-1,rejected=0;
                using(var record=Scenario.Record(game))
                {
                    foreach(var actor in crew)
                    {
                        if(Gather(actor.Id)) { if(first<0) first=actor.Id; }
                        else { last=actor.Id; rejected++; }
                    }
                    Require(first>0 && rejected>1 && Gather(first) && !Gather(last),"Full yard changed prior orders");
                    Require(game.Apply(0,new Directive(Maneuver.Stop,first)) && Gather(last),
                        "Released pickup was not reclaimed");
                    int repeated=game.CheckRepeatedRefusals(first,node,scan);
                    var history=record.Capture();
                    Require(history.Inputs.Count(i=>!i.Accepted && i.Order.Action==Maneuver.Gather)==rejected+1+repeated,
                        "Refused Gather commands disappeared from the recording");
                    bytes=history.Encode();
                    CapacityReplay(record,game);
                }
                Scenario.Isolated(()=>game.CheckLoadedPickup(first,node));
                return bytes;
            }
            Require(Orders(true).SequenceEqual(Orders(false)),"Pickup hints changed recorded orders or match state");
            Console.WriteLine("PASS full yard, destination rekeys, slot reuse, allocation rollback, loaded delivery and recorded refusals");
        }
    }
}
