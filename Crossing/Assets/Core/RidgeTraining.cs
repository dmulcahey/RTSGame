#nullable enable

namespace Crossing
{
    internal readonly partial struct RuleQuery
    {
        internal RidgeDesigns.Support DesignSupport()
        {
            if(game!=null) return game.ForecastSupport(Seat);
            var support=new RidgeDesigns.Support();
            foreach(var c in view!.Contacts)
                if(c.Seat==Seat && c.Health>0 && c.BuildTicks==0)
                    support.Add(c.Kind,!c.Detail.Offline && (c.Kind!=Hull.Clinic || c.GridHeld==0));
            return support;
        }

        internal LandmarkStatus ExistingLandmark(Hull kind)
        {
            if(game!=null) return game.ExistingLandmark(Seat,kind);
            foreach(var c in view!.Contacts)
            {
                if(c.Seat!=Seat || c.Health<=0) continue;
                if(c.Kind==kind) return LandmarkStatus.Deployed;
                foreach(var job in c.Jobs) if(job.Kind==kind) return LandmarkStatus.Queued;
            }
            return LandmarkStatus.None;
        }
    }

    internal enum LandmarkStatus { None, Deployed, Queued }

    public sealed partial class Duel
    {
        // Tickets are unique across a seat's producers. Neither queue position
        // nor an opponent's purchase count is part of an order's identity.
        private readonly int[] lastJobId;
        private readonly Job[] cancelledJobs;

        // A just-issued order may change the owner's clinic forecast before
        // the next allocation. Running jobs still use the committed ledger.
        internal RidgeDesigns.Support ForecastSupport(int seat)
        {
            var support=new RidgeDesigns.Support();
            bool forecast=false;
            foreach(var u in units.Sites)
            {
                if(u.Seat!=seat || u.Health<=0 || u.BuildTicks!=0) continue;
                if(u.Kind!=Hull.Clinic) support.Add(u.Kind,!u.Detail.Offline);
                else
                {
                    if(!forecast) { GridBudgetFor(seat,gridPreview); forecast=true; }
                    support.Add(u.Kind,!gridPreview.Held.ContainsKey(u.Id));
                }
            }
            return support;
        }

        internal LandmarkStatus ExistingLandmark(int seat,Hull kind)
        {
            foreach(var u in units.ForSeat(seat).Actors)
            {
                if(u.Health<=0) continue;
                if(u.Kind==kind) return LandmarkStatus.Deployed;
                foreach(var job in u.Training) if(job.Kind==kind) return LandmarkStatus.Queued;
            }
            return LandmarkStatus.None;
        }

        private sealed class TrainingOrder
        {
            internal readonly Hull Kind;
            internal readonly int Id, Duration, Alloy, Rare, DeployTicks;
            internal readonly Unit? Donor;
            internal readonly byte Bay;
            internal RidgeConfig? Stats;
            internal bool Returning;

            internal TrainingOrder(int id, Hull kind, int duration, int alloy, int rare, int deployTicks, Unit? donor, byte bay=0)
            {
                Id = id;
                Kind = kind;
                Duration = duration;
                Alloy = alloy;
                Rare = rare;
                DeployTicks = deployTicks;
                Donor = donor;
                Bay = bay;
            }

            internal Job Snapshot() => new Job
            {
                Id = this.Id, Kind = this.Kind, Duration = this.Duration,
                Alloy = this.Alloy, Rare = this.Rare, DeployTicks = this.DeployTicks,
                DonorId = Donor?.Id ?? 0, Returning = this.Returning
            };
        }

        private static void PromoteTraining(Unit producer)
        {
            producer.DeployTicks = 0;
            if (producer.Training.Count == 0)
            {
                producer.QueueTicks = 0;
                producer.State = Work.Idle;
                return;
            }
            var head = producer.Training.Peek();
            producer.QueueTicks = head.Returning ? 0 : head.Duration;
            producer.State = Work.Train;
        }

        // Observe existing transitions without a second ledger, gameplay ID
        // or serialized state. This server-side stream includes both seats and
        // must never be forwarded to an opponent.
        internal event System.Action<RidgeOrderResult>? OrderChanged;

        private void TicketChange(Unit producer, TrainingOrder job, RidgeOrderStage stage,
            int actor = 0, RidgeReason reason = RidgeReason.None) =>
            OrderChanged?.Invoke(new RidgeOrderResult(Tick, producer.Seat, producer.Id,
                stage, reason, job.Snapshot(), actor, stage == RidgeOrderStage.Destroyed ? 0 : producer.Training.Count));

        private void DestroyOrders(Unit producer)
        {
            if (OrderChanged == null) return;
            foreach (var job in producer.Training) TicketChange(producer, job, RidgeOrderStage.Destroyed);
        }

        private Job ReserveTraining(Unit producer, TrainingOrder job)
        {
            producer.Training.Enqueue(job);
            if (producer.Training.Count == 1) PromoteTraining(producer);
            TicketChange(producer, job, RidgeOrderStage.Reserved);
            return job.Snapshot();
        }

        private bool RidgeEnqueue(Unit producer, Hull kind, int donorId, ref OrderDecision decision)
        {
            var status = RidgeEnqueue(producer, kind, donorId, Recruitment(producer.Seat), out decision.Job);
            if (status != Standby.Paid) return decision.Refuse(RidgeOrderResult.From(status));
            decision.Pending = producer.Training.Count;
            return true;
        }

        private Standby RidgeEnqueue(Unit producer, Hull kind, int donorId, RidgeRecruitment roster,
            out Job reservation, int keepStock = 0, int keepPremium = 0)
        {
            reservation = default;
            int seat = producer.Seat;
            if (donorId < 0 || lastJobId[seat] == int.MaxValue) return Standby.Capacity;
            if (producer.Detail.Offline || producer.Kind==Hull.Workshop && producer.Detail.Mode==FieldOp.Service)
                return Standby.NoReceiver;
            byte bay=0;
            if (RidgeDesigns.Added(kind))
            {
                var view=new RuleQuery(this,seat);
                var source=view.Contact(producer.Id);
                if(source==null || RidgeDesigns.Prerequisite(view,source,kind,out bay).Length!=0) return Standby.Research;
            }
            var site = new RidgeProducer(producer.Kind, producer.Id, producer.Training.Count,
                producer.Health > 0 && producer.BuildTicks == 0);
            var status = roster.Check(site, kind, donorId > 0, keepStock, keepPremium);
            if (status != Standby.Ready) return status;

            int cost = Config.Price(kind), premium = Config.RareCost(kind);
            Unit? donor = null;
            if (donorId > 0)
            {
                donor = Find(donorId);
                if (donor == null || donor.Seat != seat || donor.Health <= 0 ||
                    (donor.Kind != Hull.Patrol && donor.Kind != Hull.Heavy && donor.Kind != Hull.Scout))
                    return Standby.NoWork;
                // Move this crew into its ticket. Its one reserved place now
                // belongs to the queue, even if a later exit is obstructed.
                RidgeStop(donor);
                ReleaseTask(donor);
                donor.Duty = Duty.Off;
                donor.Standby = Standby.Ready;
                donor.FiringAt = -1;
                units.Remove(donor);
                EscortLost(donor.Id);
                cost = premium = 0;
            }
            else
            {
                stock[seat] -= cost;
                rare[seat] -= premium;
            }

            int duration = Config.Duration(kind);
            if (kind == Hull.Patrol) duration = Faster(seat, Side.Custodians, 2, duration);
            reservation = ReserveTraining(producer, new TrainingOrder(++lastJobId[seat], kind, duration,
                cost, premium, Config.DeployTicks, donor, bay) { Stats=QuoteStats(seat,kind) });
            return Standby.Paid;
        }

        private bool CancelJob(Unit producer, int id)
        {
            if (id <= 0 || producer.Health <= 0 || producer.BuildTicks != 0) return false;
            var queue = producer.Training;
            TrainingOrder? target = null;
            foreach (var order in queue)
                if (order.Id == id) { target = order; break; }
            if (target == null || target.Returning) return false;
            bool head = target == queue.Peek();
            if (target.Donor != null)
            {
                // No cash was spent. Keep the exact donor off the field until
                // a legal door opens. Repeated cancellation cannot release it.
                target.Returning = true;
                if (head) producer.QueueTicks = producer.DeployTicks = 0;
                cancelledJobs[producer.Seat] = target.Snapshot();
                TicketChange(producer, target, RidgeOrderStage.Blocked, reason:RidgeReason.Returning);
                return true;
            }

            // Filter exactly one ticket in place. Middle and tail cancellation
            // never reset the active head's clocks or change its blocked state.
            int count = queue.Count;
            for (int i = 0; i < count; ++i)
            {
                var order = queue.Dequeue();
                if (order != target) queue.Enqueue(order);
            }
            stock[producer.Seat] += target.Alloy;
            rare[producer.Seat] += target.Rare;
            if (head) PromoteTraining(producer);
            cancelledJobs[producer.Seat] = target.Snapshot();
            TicketChange(producer, target, RidgeOrderStage.Cancelled);
            return true;
        }

        private int SiteExitCount => layout.FreePlacement ? RidgeSite.ExitCount : RidgeLayout.SlotCount;
        private (int X,int Y) SiteExit(Unit site,int index,Hull kind=Hull.Worker) =>
            layout.WorldScale ? RidgeConvoy.Door(SiteOf(site),kind,index) :
            site.Kind==Hull.Procession ? RidgeConvoy.Door(SiteOf(site),Hull.Worker,index) :
            layout.FreePlacement ? SiteOf(site).Exit(index) : layout.ExitAt(site.Pad,index);

        // Evacuation and training use the same physical openings. A rally
        // influences the door, never whether a crew can get out. A route
        // cut after the rally was set still permits local deployment.
        private bool ReleaseDoor(Unit host,Unit occupant,Hull kind,bool protect,
            out (int X,int Y) exit)
        {
            if(RidgeConvoy.Large(kind) || RidgeConvoy.Large(host.Kind))
                return ConvoyDoor(host,occupant,kind,protect,out exit);
            exit=default;
            bool directs=layout.FreePlacement && host.HasRally;
            int x=host.RallyX,y=host.RallyY;
            if(layout.FreePlacement && kind==Hull.Worker && host.RallyNode>=0)
            {
                (x,y)=layout.PickupAt(host.RallyNode,RidgeLayout.SlotCount/2);
                directs=true;
            }
            bool clear=false;
            double best=double.PositiveInfinity;
            for(int i=0;i<SiteExitCount;i++)
            {
                var door=SiteExit(host,i,kind);
                if (layout.WorldScale)
                {
                    if (!GroundDoorOpen(host,occupant,kind,door,protect)) continue;
                }
                else if (!RidgeOpen(occupant,door.X,door.Y) ||
                         layout.FreePlacement && Assigned(occupant,door.X,door.Y) ||
                         protect && Threat(host.Seat,door.X,door.Y)) continue;
                if(!clear) { exit=door; clear=true; }
                if(!directs) return true;
                double dx=door.X-x,dy=door.Y-y;
                if(dx*dx+dy*dy>=best*best) continue;
                var route=FieldRoute(door.X,door.Y,x,y,PassagePlan(host.Seat,door.X,door.Y),kind,this);
                if(route==null) continue;
                double length=RidgeStanding.RouteLength(door.X,door.Y,route);
                if(length<best) { best=length; exit=door; }
            }
            return clear;
        }

        // Observe deliberate waits at the actual decision. Cooling reserves a
        // slot, so a monitor cannot safely call FarProduction a second time.
        partial void ProductionWait(Unit producer,string reason);

        // Called only after casualty removal and the normal grid allocation.
        // A zero-delay job may leave on its final production tick. Otherwise
        // the first tick of deployment is the following simulation step.
        private void RidgeProduce(Unit producer)
        {
            var job = producer.Training.Peek();
            if (producer.Detail.Offline) { ProductionWait(producer,"offline"); return; }
            if (producer.Kind==Hull.Workshop && producer.Detail.Mode==FieldOp.Service)
            {
                ProductionWait(producer,"service");
                return;
            }
            if (RidgeDesigns.Added(job.Kind) && !ProjectReady(producer.Seat,job.Kind))
            {
                ProductionWait(producer,"project");
                return;
            }
            if (!FarProduction(producer)) { ProductionWait(producer,"cooling"); return; }
            bool assembly = layout.WorldScale && job.Bay!=0;
            RidgeSite area=default;
            if (assembly)
            {
                if (!AssemblyLot(producer,out area) || !AssemblyClear(producer))
                {
                    producer.State=Work.Blocked;
                    ProductionWait(producer,"assembly");
                    return;
                }
                producer.State=Work.Train;
            }
            if (producer.QueueTicks > 0)
            {
                if (--producer.QueueTicks > 0) return;
                producer.DeployTicks = job.DeployTicks;
                if (producer.DeployTicks > 0) return;
            }
            else if (producer.DeployTicks > 0 && --producer.DeployTicks > 0) return;

            // Paid orders keep their reservation while an exit is obstructed.
            // A returning donor has the additional hostile-fire check.
            Hull kind=job.Returning ? job.Donor!.Kind : job.Kind;
            (int X,int Y) exit=(area.X,area.Y);
            // AssemblyClear tested the actual oriented body at this tick.
            bool clear=assembly || (producer.Kind==Hull.Dock ? LaunchDoor(producer,out exit) :
                job.Bay!=0 ? ConvoyDoor(producer,producer,kind,false,out exit,job.Bay) :
                ReleaseDoor(producer,job.Donor ?? producer,kind,job.Returning,out exit));
            if (!clear)
            {
                producer.State = Work.Blocked;
                return;
            }
            Unit child;
            if (job.Returning)
            {
                child = job.Donor!;
                RidgeApplyStats(child);
                child.X = exit.X;
                child.Y = exit.Y;
                RidgeStop(child);
                units.Add(child);
            }
            else
            {
                child = RidgeAdd(producer.Seat, job.Kind, exit,job.Stats);
                if (assembly)
                {
                    child.Heading=area.Heading;
                    var forward=area.ToWorld(0,-1000000);
                    SetHull(child,forward.X-area.X,forward.Y-area.Y);
                }
                else if (layout.WorldScale && RidgeConvoy.Large(child.Kind))
                    child.Heading=TravelHeading(child);
                child.SalvageBasis = job.Alloy;
                if(job.Kind==Hull.Thimble && job.Alloy==0) SpendSurveyor(producer.Seat);
                if (job.Donor != null) CrewTransfer(job.Donor, child);
            }
            producer.Training.Dequeue();
            PromoteTraining(producer);
            RidgeDispatch(producer, child);
            TicketChange(producer, job, job.Returning ? RidgeOrderStage.Cancelled : RidgeOrderStage.Completed, child.Id);
        }

        // Called only while projecting an owned actor. Copy the queue so a
        // later cancellation cannot rewrite an earlier snapshot.
        private Contact.InspectionRows<Job> TrainingView(Unit u,ref Contact.OwnerValues c,
            Contact.InspectionRows<Job> prior,bool publication)
        {
            if (u.BuildTicks > 0) c.BuildTotal = u.ConstructionTicks;
            c.QueueTicks = u.QueueTicks;
            c.DeployTicks = u.DeployTicks;
            c.Queued = u.Training.Count;
            if (c.Queued != 0)
            {
                // A paid quote belongs to the pinned head. Reading it does
                // not require opening the rest of the inspection queue.
                if(publication) c.QuotedJob=true;
                else c.Quote(u.Training.Peek().Snapshot());
                int i=0;
                if(prior.Length==c.Queued)
                {
                    foreach(var job in u.Training)
                    {
                        var value=job.Snapshot();
                        var old=prior[i];
                        if(old.Id!=value.Id || old.Duration!=value.Duration || old.Alloy!=value.Alloy ||
                            old.Rare!=value.Rare || old.DeployTicks!=value.DeployTicks || old.DonorId!=value.DonorId ||
                            old.Kind!=value.Kind || old.Returning!=value.Returning) break;
                        i++;
                    }
                    if(i==prior.Length) return prior;
                }
                if(publication && c.Queued==1)
                    return new Contact.InspectionRows<Job>(u.Training.Peek().Snapshot());
                i=0;
                var jobs=new Job[c.Queued];
                foreach(var job in u.Training) jobs[i++]=job.Snapshot();
                return publication ? new Contact.InspectionRows<Job>(jobs) :
                    new Contact.InspectionRows<Job>((ReportRows<Job>)jobs);
            }
            else if (u.State is Work.Engineer or Work.Build or Work.Resupply or Work.Commission)
            {
                // Only refundable money held by this worker is available
                // on reassignment. Ammunition already loaded is physical.
                if (u.State is Work.Build or Work.Engineer) c.BuildTotal = u.ConstructionTicks;
                c.PaidAlloy = u.Escrow;
                c.PaidRare = u.RareEscrow;
            }
            return default;
        }
    }
}
