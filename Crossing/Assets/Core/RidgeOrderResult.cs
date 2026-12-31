#nullable enable
namespace Crossing
{
    // Keep these codes stable across the authority and the player. The host
    // owns the connection, match and retry sequence. Only the simulation
    // can issue or settle a ticket. Preview through Idle are local statuses.
    public enum RidgeOrderStage : byte
    {
        Refused = 0, Accepted = 1, Queued = 2, Reserved = 3, Active = 4,
        Blocked = 5, Completed = 6, Cancelled = 7, Destroyed = 8,
        Preview = 9, Warning = 10, Interrupted = 11, Idle = 12
    }

    public enum RidgeReason : byte
    {
        None = 0, Unavailable = 1, InvalidOrder = 2, Position = 3,
        Target = 4, Capacity = 5, Budget = 6, Prerequisite = 7,
        Study = 8, Producer = 9, Power = 10, Compute = 11, Suspended = 12,
        Exit = 13, Assembly = 14, Route = 15, Unsafe = 16, Returning = 17,
        QueueEnded = 18, QueueFull = 19, Waiting = 20, Grid = 21, Occupied = 22,
        // Local live status from the private standby byte, never a job receipt.
        EscortEnded = 23,
        SearchIncomplete = 24
    }

    // The original job ID is unique within its match and issuing seat. A
    // result contains only the issuer's facts, never a global action counter,
    // the identity of an obstruction or the reason an enemy disappeared.
    public readonly struct RidgeOrderResult
    {
        public readonly RidgeOrderStage Stage;
        public readonly RidgeReason Reason;
        public readonly int Tick, Seat, Unit, Ticket, Alloy, Rare, Actor, Pending;
        public bool Settled => Stage is RidgeOrderStage.Completed or RidgeOrderStage.Cancelled or RidgeOrderStage.Destroyed;

        public RidgeOrderResult(int tick, int seat, int unit, RidgeOrderStage stage,
            RidgeReason reason = RidgeReason.None, Job job = default, int actor = 0, int pending = 0)
        {
            Tick = tick; Seat = seat; Unit = unit; Stage = stage; Reason = reason;
            Ticket = job.Id; Alloy = job.Alloy; Rare = job.Rare; Actor = actor; Pending = pending;
        }

        public static RidgeReason From(Standby status) => status switch
        {
            Standby.Ready or Standby.Paid => RidgeReason.None,
            Standby.Capacity => RidgeReason.Capacity,
            Standby.Budget => RidgeReason.Budget,
            Standby.Study => RidgeReason.Study,
            Standby.Research => RidgeReason.Prerequisite,
            Standby.NoReceiver => RidgeReason.Producer,
            Standby.NoLane or Standby.Stalled => RidgeReason.Route,
            Standby.Unsafe => RidgeReason.Unsafe,
            _ => RidgeReason.Unavailable
        };

        public static (string Status, string Hint) Describe(RidgeReason reason) => reason switch
        {
            RidgeReason.None => ("", ""),
            RidgeReason.InvalidOrder => ("Invalid order", "Check the selected action."),
            RidgeReason.SearchIncomplete => ("Route search incomplete", "Order unchanged. Try a nearer waypoint."),
            RidgeReason.Position => ("Position unavailable", "Choose another point or heading."),
            RidgeReason.Target => ("Target unavailable", "Choose a visible target."),
            RidgeReason.QueueFull => ("Route queue full", "Wait for a leg to finish or replace the route."),
            RidgeReason.Capacity => ("No free slot", "Check the queue and crew limit."),
            RidgeReason.Budget => ("Insufficient stock", "Check the alloy and rare cost."),
            RidgeReason.Prerequisite => ("Requirements unmet", "Check the producer and unlocks."),
            RidgeReason.Study => ("Research in progress", "Wait for research or choose another site."),
            RidgeReason.Producer => ("Producer unavailable", "Check the site and its operating mode."),
            RidgeReason.Power => ("Waiting for power", "Restore power or change grid priority."),
            RidgeReason.Compute => ("Waiting for compute", "Restore compute or change grid priority."),
            RidgeReason.Grid => ("Waiting for power and compute", "Check grid supply and priority."),
            RidgeReason.Suspended => ("Grid disconnected", "Reconnect the site."),
            RidgeReason.Exit => ("Departure held", "Check the exits or cancel the job."),
            RidgeReason.Assembly => ("Assembly held", "Check the assembly area or cancel the job."),
            RidgeReason.Route => ("Route held", "Check access or choose another route."),
            RidgeReason.Unsafe => ("Route unsafe or out of sight", "Check the route or issue a direct order."),
            RidgeReason.Returning => ("Crew awaiting return", "Keep an exit clear."),
            RidgeReason.QueueEnded => ("Order ended · target unavailable", "No queued orders remain.\nSelect a new target or route."),
            RidgeReason.EscortEnded => ("Escort ended · ally unavailable", "Select a guard and one ally.\nChoose Escort to reassign."),
            RidgeReason.Waiting => ("Waiting in queue", "Check the earlier jobs."),
            RidgeReason.Occupied => ("Work area occupied", "Send the builder to wait or choose another site."),
            _ => ("Order unavailable", "Check the selected actor and action.")
        };

        // Reuse the placement and occupancy checks. Occupied ground can
        // delay work, but a visible warning is never a strategic veto.
        public static RidgeOrderResult PreviewSite(DuelView view, Directive order)
        {
            if (view.Winner >= 0 || view.Plan == 0 || !RidgeSiting.IsPlacement(order.Action) ||
                !DirectiveCodec.RidgeFrame(order, view.Solo))
                return new RidgeOrderResult(view.Tick, view.Seat, order.Unit, RidgeOrderStage.Refused, RidgeReason.InvalidOrder);
            var kind = RidgeSiting.Kind(order.Action);
            if (RidgeSiting.Probe(view, order.Unit, kind, order.X, order.Y, order.Heading, out var reason).Length != 0)
                return new RidgeOrderResult(view.Tick, view.Seat, order.Unit, RidgeOrderStage.Refused, reason);
            var site = RidgeSiting.Site(view.Layout, 0, view.Seat, kind, order.X, order.Y, order.Heading);
            bool busy = RidgeSiting.InUse(view, site, order.Unit);
            return new RidgeOrderResult(view.Tick, view.Seat, order.Unit,
                busy ? RidgeOrderStage.Warning : RidgeOrderStage.Preview,
                busy ? RidgeReason.Occupied : RidgeReason.None,
                new Job { Alloy = view.Config.Price(kind), Rare = view.Config.RareCost(kind) });
        }

        // Only an owned report can establish a hold. A job's absence from a
        // snapshot alone cannot establish delivery, cancellation or destruction.
        public static RidgeOrderResult Current(DuelView view, int unit, int ticket = 0)
        {
            foreach (var u in view.Units)
            {
                if (u.Id != unit || u.Seat != view.Seat || u.Health <= 0) continue;
                if (u.Jobs.Length != 0)
                {
                    for (int i = 0; i < u.Jobs.Length; ++i)
                    {
                        var job = u.Jobs[i];
                        if (ticket != 0 && job.Id != ticket) continue;
                        var reason = i != 0 ? RidgeReason.Waiting : Hold(view, u);
                        var stage = i != 0 ? RidgeOrderStage.Reserved :
                            reason == RidgeReason.None ? RidgeOrderStage.Active : RidgeOrderStage.Blocked;
                        return new RidgeOrderResult(view.Tick, view.Seat, unit, stage, reason, job, pending:u.Jobs.Length);
                    }
                }
                else if (ticket == 0)
                {
                    if (u.Kind == Hull.Patrol && u.Standby == Standby.EscortEnded)
                        return new RidgeOrderResult(view.Tick, view.Seat, unit, RidgeOrderStage.Interrupted,
                            RidgeReason.EscortEnded, pending:u.Orders.Length);
                    if (u.Kind == Hull.Patrol && u.Standby == Standby.NoWork && u.Orders.Length == 0)
                        return new RidgeOrderResult(view.Tick, view.Seat, unit, RidgeOrderStage.Interrupted, RidgeReason.QueueEnded);
                    var reason = u.RouteHeld ? RidgeReason.Route :
                        u.Standby is Standby.Unsafe or Standby.NoLane or Standby.Stalled ? From(u.Standby) : RidgeReason.None;
                    var stage = reason != RidgeReason.None ? RidgeOrderStage.Blocked :
                        u.State == Work.Idle ? RidgeOrderStage.Idle : RidgeOrderStage.Active;
                    return new RidgeOrderResult(view.Tick, view.Seat, unit, stage, reason,
                        new Job { Alloy = u.PaidAlloy, Rare = u.PaidRare }, pending:u.Orders.Length);
                }
                break;
            }
            return new RidgeOrderResult(view.Tick, view.Seat, unit, RidgeOrderStage.Refused, RidgeReason.Unavailable);
        }

        private static RidgeReason Hold(DuelView view, Contact u)
        {
            if (u.Jobs[0].Returning) return RidgeReason.Returning;
            if (u.GridHeld != 0)
            {
                if (u.GridMode == RidgeGrid.Suspended) return RidgeReason.Suspended;
                return u.GridHeld == RidgeGrid.Power ? RidgeReason.Power :
                    u.GridHeld == RidgeGrid.Compute ? RidgeReason.Compute : RidgeReason.Grid;
            }
            if (u.Detail.Offline || u.Kind == Hull.Workshop && u.Detail.Mode == FieldOp.Service)
                return RidgeReason.Producer;
            if (RidgeDesigns.Need(view, u.Jobs[0].Kind).Length != 0) return RidgeReason.Prerequisite;
            if (u.State == Work.Blocked) return u.Bay != 0 ? RidgeReason.Assembly : RidgeReason.Exit;
            return RidgeReason.None;
        }
    }

    public sealed partial class Duel
    {
        // Keep the same resolution points through delegation, dispatch and
        // dependencies. A route or order callback can remove, rebind or
        // replace the actor. Recheck the local generation at every use and
        // fall back to the current ID lookup after any change. The normal
        // handler still owns seat, health, availability and target checks.
        private Unit? OrderActor(int id,ref OrderDecision decision)
        {
#if CROSSING_CHECKS
            if(dueWork.Scan) return Find(id);
#endif
            if(id<=0) return null;
            if(decision.Subject.Generation!=0 && units.Hot.Resolve(decision.Subject) is Unit actor && actor.Id==id)
            {
#if CROSSING_ROSTER_SHADOW
                if(Find(id)!=actor) throw new System.InvalidOperationException("Stale command actor.");
#endif
                return actor;
            }
            var current=Find(id);
            decision.Subject=current?.Key??default;
            return current;
        }

        // Local to one command, including commands issued at the same paused
        // tick. Never store this on a unit, in a checkpoint or in a retry cache.
        private struct OrderDecision
        {
#if CROSSING_DIAGNOSTICS || CROSSING_CHECKS
            internal ActorKey WatchTarget;
#endif
            internal bool Queued, LocalSight, Delegated;
            internal Unit? Scanner;
            internal ActorKey Subject;
            internal int Pending;
            internal Job Job;
            internal RidgeReason Reason;
            internal bool Refuse(RidgeReason reason) { Reason = reason; return false; }

            internal RidgeOrderResult Result(int tick, int seat, Directive order, bool accepted)
            {
                // Queued versus immediate, queue depth and refusal details
                // belong to the owner. Keep Queued intact for simulation use.
                if (Delegated)
                    return new RidgeOrderResult(tick, seat, order.Unit,
                        accepted ? RidgeOrderStage.Accepted : RidgeOrderStage.Refused,
                        accepted ? RidgeReason.None : RidgeReason.Unavailable);
                var stage = !accepted ? RidgeOrderStage.Refused : Queued ? RidgeOrderStage.Queued :
                    order.Action != Maneuver.CancelJob && (Job.Id > 0 || Job.Alloy > 0 || Job.Rare > 0) ?
                        RidgeOrderStage.Reserved : RidgeOrderStage.Accepted;
                if (!accepted && Reason == RidgeReason.None)
                    Reason = order.Action switch
                    {
                        Maneuver.Attack or Maneuver.Escort or Maneuver.Repair or Maneuver.Resupply => RidgeReason.Target,
                        Maneuver.March or Maneuver.Rally => RidgeReason.Position,
                        _ => RidgeReason.Unavailable
                    };
                return new RidgeOrderResult(tick, seat, order.Unit, stage, Reason, Job, pending:Pending);
            }
        }
    }
}
