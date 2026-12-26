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

    public sealed partial class Duel
    {
        [ThreadStatic] private static int pickupHits,pickupSearches;
        partial void PickupScan(bool reused)
        {
            if(reused) pickupHits++;
            else pickupSearches++;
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

        internal static void HarvestLaneChecks()
        {
            ResourceGeometry();
            Scenario.Isolated(()=>new Duel(Arena.Ridge,Side.Custodians,Side.FarShore,
                freePlacement:false,worldScale:false).CheckPickupChanges());
            Scenario.Isolated(()=>new Duel(Arena.Ridge,Side.Custodians,Side.FarShore,
                freePlacement:false,worldScale:false).CheckReservationStorage());
            byte[] Orders(bool scan)
            {
                var game=CapacityGame(CapacityRules(("capacity",Duel.IndexedRoster)),solo:false);
                CapacityStart(game);
                game.StageActiveRoster();
                game.Inherit(true,game.SourceSeed);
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
