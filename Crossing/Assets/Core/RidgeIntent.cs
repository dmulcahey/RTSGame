#nullable enable

namespace Crossing
{
    public static partial class RidgeActions
    {
        internal static bool WorkerMarch(Work state,bool held) =>
            state==Work.Move || state==Work.Blocked && held;

        internal static bool ReservedMarch(OrderFlags flags) =>
            (flags&(OrderFlags.Direct|OrderFlags.Append))!=0;

        public static bool Delegable(Maneuver action) => action is Maneuver.March or Maneuver.Attack;

        // A control grant alone never supplies a contact. An allied actor must
        // come from the issuer's current report, even when vision is shared.
        public static bool CanDirect(DuelView view,Contact actor) =>
            !view.IsAllSeatsObserver && view.InPlay(view.Seat) && actor.Health>0 && view.Controls(actor.Seat) &&
            (actor.Seat==view.Seat || ReferenceEquals(actor,view.ReportedContact(actor.Id)));
    }

    public sealed partial class Duel
    {
        private bool Committed(Unit u) => (u.Flags & OrderFlags.Direct) != 0;
        private RidgeMap PassagePlan(Unit u, double x, double y) =>
            Committed(u) ? TravelFor(u.Seat) : PassagePlan(u.Seat, x, y);

        // Stance, facing, training, research and other independent settings
        // must not erase an in-flight route or a producer's exact rally.
        private static bool ChangesIntent(Unit u, Maneuver action) =>
            action is Maneuver.Stop or Maneuver.Rally or Maneuver.RallyNode or Maneuver.Duty ||
            RidgeStats.Mobile(u.Kind) && (RidgeStanding.Queueable(action) || RidgeSiting.IsPlacement(action) ||
                action is Maneuver.Build or Maneuver.ResumeSite or Maneuver.SiteWorks or Maneuver.Land or
                Maneuver.Shelter or Maneuver.Recover or Maneuver.Engineer or Maneuver.SiteBridge or
                Maneuver.Breach or Maneuver.ClearSite or Maneuver.Found or Maneuver.Operate);

        // Queue only the player's original point or ID. This check is read-only.
        // Terrain can change, repairs can finish and a spotted unit can disappear
        // before activation. The real order handler makes the final decision.
        private bool CanAppend(Unit u, Directive d)
        {
            if (!AllActiveSeatsReady || !RidgeStats.Mobile(u.Kind) || u.Speed <= 0 || u.BuildTicks > 0 ||
                !DirectiveCodec.Queued(d, u.Id)) return false;
            switch (d.Action)
            {
                case Maneuver.March:
                    var known = TravelFor(u.Seat);
                    if ((d.Flags&OrderFlags.Via)!=0 &&
                        (RidgeStats.Marine(u.Kind) || !RidgeConvoy.Fits(known,u.Kind,d.X2,d.Y2))) return false;
                    return RidgeStats.Marine(u.Kind) ? RidgeFleet.Navigable(known, d.X, d.Y, u.Seat) :
                        known.Contains(d.X, d.Y) && (RidgeConvoy.Large(u.Kind) || RidgeConvoy.Fits(known, u.Kind, d.X, d.Y));
                case Maneuver.Attack:
                    return u.Damage > 0 && Find(d.X) is Unit enemy && Hostile(u.Seat,enemy.Seat) && RidgeVisible(u.Seat, enemy);
                case Maneuver.Repair:
                    return u.Kind == Hull.Worker && Find(d.X) is Unit damaged && Repairable(u, damaged);
                case Maneuver.Resupply:
                    return u.Kind == Hull.Worker && Find(d.X) is Unit gun &&
                        (NeedsRounds(u, gun) || u.AmmoPack > 0 && SupplyPoint(u, gun));
                case Maneuver.Escort:
                    return u.Kind == Hull.Patrol && Escortable(Find(d.X), u.Seat);
                case Maneuver.Gather:
                    if ((uint)d.X >= remaining.Length) return false;
                    if (u.Kind==Hull.Worker) return SupplyKnown(u.Seat,d.X,u);
                    if (RidgeDesigns.Industrial(u.Kind)) return SupplyKnown(u.Seat,d.X);
                    if (u.Kind!=Hull.Skimmer || !layout.WetNode(d.X)) return false;
                    if (u.Cargo>0 && u.LoadNode==d.X) return true;
                    return SkimKnown(u.Seat,d.X);
                default: return false;
            }
        }

        private static bool FinishedIntent(Unit u) =>
            Stationary(u) && !u.RouteHeld && u.EscortId == 0 && u.AttackId <= 0 &&
            u.AimSite < 0 && !u.AimWorks && u.NodeId < 0 && u.RepairId < 0 && u.ResupplyId == 0;

        // An appended worker march still belongs to its itinerary when the
        // last pending leg becomes active. Keep that provenance in the saved
        // owner policy without forcing Direct travel or changing Cautious.
        private static OrderFlags ActivePolicy(Hull kind,Directive order) =>
            order.Action is Maneuver.Stop or Maneuver.Duty ? OrderFlags.None :
            kind==Hull.Worker && order.Action==Maneuver.March && (order.Flags&OrderFlags.Direct)==0 ?
                order.Flags & ~OrderFlags.Via : order.Flags & ~(OrderFlags.Append|OrderFlags.Via);

        private bool RidgeIntent(int seat, Directive order, ref OrderDecision decision,bool resuming)
        {
            // Preserve the existing reason for malformed extensions. Other
            // unavailable commands disclose no additional detail.
            if (!DirectiveCodec.ValidSubmission(order))
            {
                if (!DirectiveCodec.ValidExtension(order)) return decision.Refuse(RidgeReason.InvalidOrder);
                return false;
            }
            var flags = order.Flags;
            var action = order.Action;

            // A commit's Unit is a plan number. RidgeOrder owns its state check.
            var u = order.Unit > 0 ? OrderActor(order.Unit,ref decision) : null;
            // Activation and retry execute an already accepted leg. Only a
            // new submission may enqueue it, including during replay.
            if (!resuming && (flags & OrderFlags.Append) != 0)
            {
                if (u == null || u.Seat != seat || u.Health <= 0) return decision.Refuse(RidgeReason.Unavailable);
                if (u.Orders?.Count >= DirectiveCodec.QueueLimit) return decision.Refuse(RidgeReason.QueueFull);
                if (!CanAppend(u, order)) return false;
                if (!FinishedIntent(u) || u.Orders?.Count > 0)
                {
                    (u.Orders ??= new Unit.PendingOrders(u)).Enqueue(order);
#if CROSSING_DIAGNOSTICS || CROSSING_CHECKS
                    if(watchActivity!=null) decision.WatchTarget=u.Key;
#endif
                    decision.Queued = true;
                    decision.Pending = u.Orders.Count;
                    return true;
                }
            }
            if (u == null || u.Seat != seat || !ChangesIntent(u, action) ||
                action == Maneuver.Duty && (u.Kind == Hull.Scout || u.Duty == Duty.Off && order.X == (int)Duty.Off))
                return RidgeOrder(seat, order, ref decision);

            // Routing and return-leg selection need the new policy during
            // validation. Rejected replacements keep the previous assignment.
            var prior = u.Flags;
            var duty = u.Duty;
            u.Flags = ActivePolicy(u.Kind,order);
            if (action == Maneuver.Gather) u.Duty = Duty.Off;
            // A northern safety hold parks an empty path but keeps both
            // endpoints reserved. RidgeGather quite deliberately accepts a
            // repeated source without restarting it. Reopen this same leg
            // before clearing the hold, including an unpaid pickup.
            bool resume = action == Maneuver.Gather && u.Kind == Hull.Worker && u.NodeId == order.X &&
                u.RouteHeld && Committed(u) && !(u.Path?.Count > 0);
            if (!RidgeOrder(seat, order, ref decision) || resume && !RidgeRoute(u, u.TargetX, u.TargetY))
            {
                u.Flags = prior;
                u.Duty = duty;
                return false;
            }
            u.Orders = null;
            return true;
        }

        // A route can disappear after dispatch, during production or between
        // two accepted legs. Keep the active point separate from the queue.
        // The ordinary movement pass treats an empty Move path as arrival.
        private void HoldWaypoint(Unit u, int x, int y)
        {
            u.Path?.Clear();
            u.TargetX = x;
            u.TargetY = y;
            u.State = Work.Blocked;
            u.RouteHeld = true;
            u.Standby = Standby.NoLane;
            u.Retry = u.Stalled = u.AvoidId = u.Turn = 0;
        }

        private bool NextIntent(ref ActorRoster.Enumerator cursor)
        {
#if CROSSING_CHECKS
            if(dueWork.Scan) return cursor.MoveNext();
#endif
            return cursor.MoveNextIntent();
        }

        private sealed partial class Unit
        {
            // The head cannot change during the codec's read-only shape
            // check. A valid march uses its policy both while routing and
            // while held on refusal. Keep a matching policy across the
            // detach instead of clearing and re-publishing it. ID orders
            // must still roll back to the finished policy on refusal.
            internal Directive DetachIntentLeg(out bool valid)
            {
                var pending=report.Orders!;
                var head=pending.Peek();
                valid=DirectiveCodec.Queued(head,Id);
                if(report.Detail.Mode==FieldOp.None &&
                    (!valid || head.Action!=Maneuver.March || ActivePolicy(Kind,head)!=report.Flags))
                    report.Flags=OrderFlags.None;
                // Publish the changed queue and rank even if flags match.
                // Remove the head privately before any observer can run.
                Orders=null;
                return pending.Dequeue();
            }
        }

        private void AdvanceIntents()
        {
            var cursor=units.GetEnumerator();
            while(NextIntent(ref cursor))
            {
                var u=cursor.Current;
                var pending = u.Orders;
                if (u.RouteHeld && u.State == Work.Blocked && RidgeStats.Mobile(u.Kind))
                {
                    // Revalidate the original point through normal, seat-known
                    // routing. Stop or a replacement has already cleared this
                    // hold. A successful replacement clears its queue, so keep
                    // the remaining accepted legs across this internal retry.
                    // Stagger graph searches when a cut affects a formation.
                    if ((Tick + u.Id) % (Rate / 2) == 0 &&
                        Execute(u, new Directive(Maneuver.March, u.Id, u.TargetX, u.TargetY, flags:u.Flags)))
                        u.Orders = pending;
                    continue;
                }
                if (pending == null && u.Flags == OrderFlags.None || !RidgeStats.Mobile(u.Kind) || !FinishedIntent(u)) continue;
                if (pending == null || pending.Count == 0)
                {
                    if (u.Detail.Mode == FieldOp.None) u.Flags = OrderFlags.None;
                    continue;
                }
                Directive d;
                bool valid;
#if CROSSING_CHECKS
                // Independent reference, including the original transient
                // policy clear before command execution.
                if(dueWork.Scan)
                {
                    if (u.Detail.Mode == FieldOp.None) u.Flags = OrderFlags.None;
                    d=pending.Dequeue();
                    u.Orders=null;
                    valid=DirectiveCodec.Queued(d,u.Id);
                }
                else
#endif
                    d=u.DetachIntentLeg(out valid);
                // Never submit a second recorded input, reinterpret an ID as a
                // location, or run a second leg in the same simulation tick.
                if (!valid)
                {
                    u.Standby = Standby.NoWork;
                    continue;
                }
                if (!Execute(u, d))
                {
                    if (d.Action != Maneuver.March)
                    {
                        // The failed ID leg ends the whole route, including a
                        // valid later return. Do not disclose why the ID failed.
                        u.Standby = Standby.NoWork;
                        OrderChanged?.Invoke(new RidgeOrderResult(Tick, u.Seat, u.Id,
                            RidgeOrderStage.Refused, RidgeReason.QueueEnded));
                        continue;
                    }
                    u.Flags = ActivePolicy(u.Kind,d);
                    HoldWaypoint(u, d.X, d.Y);
                }
                if (pending.Count != 0) u.Orders = pending;
            }
        }

        // A cautious route waits with its actual path and cargo intact. An
        // attack-move pauses for legal local fire, without acquiring a pursuit
        // or losing its endpoint. Only RidgeCombat may spend rounds or hit.
        private bool IntentHold(Unit u)
        {
            if (!(u.Path?.Count > 0)) return false;
            if ((u.Flags & OrderFlags.Cautious) != 0)
            {
                if (!SafeTrip(u, u.Path))
                {
                    u.Standby = Standby.Unsafe;
                    return true;
                }
                if (u.Standby == Standby.Unsafe) u.Standby = Standby.Ready;
            }
            return (u.Flags & OrderFlags.AttackMove) != 0 && u.State == Work.Move &&
                u.Damage > 0 && HasRound(u) && u.Fire != FirePolicy.Hold && RidgeAim(u) != null;
        }

        // An exact rally is a single destination. The ordinary production
        // exit, turn and collision checks still apply. No replacement node,
        // nearby muster or alternative berth is selected on failure.
        private bool DispatchIntent(Unit producer, Unit child)
        {
            if ((producer.Flags & OrderFlags.Exact) == 0 ||
                !producer.HasRally && (producer.RallyNode < 0 || child.Kind != Hull.Worker)) return false;
            child.Flags = producer.Flags;
            if ((child.Flags & OrderFlags.Cautious) == 0) child.Flags |= OrderFlags.Direct;
            if (producer.RallyNode >= 0)
            {
                if (!RidgeGather(child, producer.RallyNode)) child.Standby = Standby.NoWork;
                return true;
            }
            if (producer.Kind == Hull.Dock && RidgeSiting.TryShore(layout, SiteOf(producer), out var shore))
                FaceOffshore(child, shore);
            if (RidgeRoute(child, producer.RallyX, producer.RallyY)) child.State = Work.Move;
            else HoldWaypoint(child, producer.RallyX, producer.RallyY);
            return true;
        }
    }
}
