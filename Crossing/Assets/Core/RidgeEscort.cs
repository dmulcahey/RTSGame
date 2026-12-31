#nullable enable
using System;

namespace Crossing
{
    public sealed partial class Duel
    {
        partial void TraceEscort(Unit guard, Unit worker, string reason);

        // Escort is a private assignment layered on normal movement. It
        // neither owns the protected unit's orders nor assigns enemy targets.
        private static bool Escortable(Unit? target, int seat) =>
            target != null && target.Seat == seat && target.Health > 0 &&
            target.Kind != Hull.Patrol && RidgeStats.Mobile(target.Kind) && !RidgeStats.Marine(target.Kind);

        private bool EscortOrder(Unit guard, int id)
        {
            if (guard.Kind != Hull.Patrol || guard.Health <= 0 || id <= 0 ||
                !Escortable(Find(id), guard.Seat)) return false;
            if (guard.EscortId == id) return true;
            RidgeStop(guard);
            ReleaseTask(guard);
            guard.EscortId = id;
            guard.Duty = Duty.Off;
            guard.Standby = Standby.Ready;
            guard.CheckAt = Tick;
            return true;
        }

        // ReleaseTask runs AFTER a successfully plotted replacement March.
        // Do not clear that path or the player's independent fire policy.
        private static void LeaveEscort(Unit guard)
        {
            if (guard.Kind != Hull.Patrol) return;
            guard.EscortId = 0;
            guard.Standby = Standby.Ready;
            guard.CheckAt = 0;
        }

        private static void EscortHold(Unit guard, Standby reason)
        {
            RidgeStop(guard);
            guard.State = Work.Idle;
            guard.Standby = reason;
            if (reason == Standby.EscortEnded) guard.EscortId = 0;
        }

        // A donor can leave the roster in the order phase, before a tick.
        private void EscortLost(int id)
        {
            var cursor=units.GetEnumerator();
            while(NextEscort(ref cursor))
            {
                var guard=cursor.Current;
                if(guard.EscortId==id) EscortHold(guard,Standby.EscortEnded);
            }
        }

        private bool NextEscort(ref ActorRoster.Enumerator cursor)
        {
#if CROSSING_CHECKS
            if(dueWork.Scan) return cursor.MoveNext();
#endif
            return cursor.MoveNextEscort();
        }

        private void EscortStep()
        {
            var cursor=units.GetEnumerator();
            while(NextEscort(ref cursor))
            {
                var guard=cursor.Current;
                if (guard.EscortId == 0 || guard.Health <= 0) continue;
                var target = Find(guard.EscortId);
                if (!Escortable(target, guard.Seat))
                {
                    EscortHold(guard, Standby.EscortEnded);
                    continue;
                }
                FollowEscort(guard, target!);
            }
        }

        private static int EscortInterval => Math.Max(1, Rate / 5);

        // A delegated haul can wait for its close escort. March, player
        // targets and a distant, threatened or stalled guard never gate travel.
        // A closed river crossing can force the same blind bends as a
        // frontier climb. Apply the rendezvous rule on either map.
        private static bool ConvoyLeg(Unit u) => u.Kind == Hull.Worker &&
            u.Duty == Duty.Off && u.Path?.Count > 0 && !u.RouteHeld &&
            (u.State == Work.Gather || u.State == Work.Return || u.State == Work.Commission);

        // Advance no farther than the next actual corner. A turn can break
        // contact on the first step even with both centres inside the leash.
        private static (int X, int Y) EscortPreview(Unit worker, int ticks)
        {
            var p = worker.Path!.Peek();
            double x = p.X - worker.X, y = p.Y - worker.Y;
            double distance = Math.Sqrt(x*x + y*y), step = (double)worker.Speed * ticks / Rate;
            return distance <= step ? p :
                (Round(worker.X + x*step/distance), Round(worker.Y + y*step/distance));
        }

        private bool EscortRegroup(Unit worker)
        {
            if (Committed(worker) || !ConvoyLeg(worker)) return false;
            int link=units.Screen(worker.Id);
            while(link!=0)
            {
                var guard=units.TravelActor(ref link);
                if (guard.EscortId != worker.Id || guard.Health <= 0 ||
                    guard.Standby is not (Standby.Ready or Standby.NoLane) ||
                    guard.Stalled > 0) continue;
                int x = worker.MapX, y = worker.MapY, gap = Config.EscortGap;
                long reach = gap + (worker.Speed + guard.Speed) * EscortInterval / Rate;
                double distance = Distance2(guard, x, y);
                if (distance > reach*reach || !RidgeSees(guard, x, y, FieldSight(guard))) continue;
                var step = EscortPreview(worker, 1);
                // NoLane leaves a live screen without a reachable shoulder.
                // Let the haul move inside that screen, but never let it
                // cross the next known blind lip while the guard replans.
                bool waiting = guard.Standby == Standby.NoLane;
                bool closing = !waiting && Distance2(guard, step.X, step.Y) < distance;
                // Yield one stride to a lead screen turning out of the
                // aisle. Use the same rounding allowance as movement.
                if (closing && guard.Path?.Count > 0)
                {
                    long separation = Gap(guard, worker) + 2;
                    if (Distance2(guard, step.X, step.Y) < separation * separation) return true;
                }
                if ((waiting || closing || distance <= (long)gap*gap) &&
                    TravelFor(guard.Seat).FireLine(guard.MapX, guard.MapY, step.X, step.Y))
                    continue;
                // Wake steering immediately. Keep the carrier's existing
                // state intact and retain the retry cadence for a missing lane.
                if (!waiting && !(guard.Path?.Count > 0)) guard.CheckAt = Tick;
                return true;
            }
            return false;
        }

        // When a straight point would run into the bank, look the same
        // distance along the carrier's next actual bend. Never send a guard
        // back through the carrier just to reach the other shoulder.
        private static bool BendPoint(Unit worker, int gap, out int px, out int py)
        {
            px = py = 0;
            double remaining = gap, x = worker.X, y = worker.Y;
            foreach (var corner in worker.Path!)
            {
                double dx = corner.X - x, dy = corner.Y - y;
                double length = Math.Sqrt(dx*dx + dy*dy);
                if (length >= remaining)
                {
                    if (remaining == gap) return false;
                    px = Round(x + dx*remaining/length);
                    py = Round(y + dy*remaining/length);
                    return true;
                }
                remaining -= length;
                x = corner.X;
                y = corner.Y;
            }
            return false;
        }

        // A near shoulder can require a long walk around an outcrop.
        // Check the actual turns while already screening a close worker.
        // A separated guard still needs its ordinary approach route.
        private static bool LeavesScreen(RouteSteps route, int x, int y, int px, int py, long reach2)
        {
            foreach (var turn in route)
                if (turn != (px,py) && RidgeSpan(x,y,turn.X,turn.Y) > reach2) return true;
            return false;
        }

        // A nearby guard can pivot its sight around a lip without reaching
        // a full shoulder on the worker-centred ring. Search only its local
        // swept approaches on the same authorized map, at escort cadence.
        private bool TryEscortSidestep(Unit guard, Unit worker, RidgeMap plan, (int X,int Y) next,
            double heading, int interval)
        {
            TraceEscort(guard,worker,"local search");
            if (guard.Speed <= 0)
            { TraceEscort(guard,worker,"local guard speed"); return false; }
            if (!RidgeConvoy.Clear(plan, worker.Kind, worker.X, worker.Y, next.X, next.Y))
            { TraceEscort(guard,worker,"local worker sweep"); return false; }
            int clearance = Gap(guard, worker) + 2;
            int cadence = Math.Max(1, (guard.Speed * interval + Rate - 1) / Rate);
            int limit = Math.Max(cadence, clearance);
            long leash = (long)Config.EscortGap * Config.EscortGap;
            int wx = worker.MapX, wy = worker.MapY;
            double stride = (double)guard.Speed / Rate;
            const int directions = 16;
            Span<(int X,int Y)> route = stackalloc (int,int)[1];
            for (int offset = cadence;; offset = Math.Min(limit, offset + cadence))
            {
                for (int i = 0; i < directions; i++)
                {
                    double angle = heading + i * (2 * Math.PI / directions);
                    int px = Round(guard.X + offset * Math.Cos(angle));
                    int py = Round(guard.Y + offset * Math.Sin(angle));
                    if (RidgeSpan(wx,wy,px,py) > leash)
                    { TraceEscort(guard,worker,"local leash"); continue; }
                    if (RidgeFleet.Obstructs(worker.X,worker.Y,guard.X,guard.Y,px,py,clearance))
                    { TraceEscort(guard,worker,"local guard crosses worker"); continue; }
                    if (RidgeFleet.Obstructs(px,py,worker.X,worker.Y,next.X,next.Y,clearance))
                    { TraceEscort(guard,worker,"local worker crosses guard"); continue; }
                    if (!plan.FireLine(px,py,wx,wy))
                    { TraceEscort(guard,worker,"local current ray"); continue; }
                    if (!plan.FireLine(px,py,next.X,next.Y))
                    { TraceEscort(guard,worker,"local next ray"); continue; }
                    if (!RidgeConvoy.Clear(plan, guard.Kind, guard.X, guard.Y, px, py))
                    { TraceEscort(guard,worker,"local guard sweep"); continue; }
                    if (Assigned(guard, px, py))
                    { TraceEscort(guard,worker,"local reservation"); continue; }

                    // Keep the carrier in sight at each ordinary guard
                    // position on the straight approach to this offset.
                    double dx = px - guard.X, dy = py - guard.Y;
                    double length = Math.Sqrt(dx*dx + dy*dy);
                    bool screened = true;
                    for (double step = stride; step < length; step += stride)
                    {
                        if (plan.FireLine(Round(guard.X + dx*step/length),Round(guard.Y + dy*step/length),wx,wy))
                            continue;
                        screened = false;
                        break;
                    }
                    if (!screened)
                    { TraceEscort(guard,worker,"local moving ray"); continue; }
                    if (!SafeTrip(guard,new RouteSteps((px,py),null,1),guard.MapX,guard.MapY))
                    { TraceEscort(guard,worker,"local safe trip"); continue; }
                    route[0] = (px,py);
                    guard.SetPreparedPath(route);
                    guard.TargetX = px;
                    guard.TargetY = py;
                    guard.State = Work.Move;
                    guard.Standby = Standby.Ready;
                    TraceEscort(guard,worker,"local accepted");
                    return true;
                }
                if (offset == limit) return false;
            }
        }

        private void FollowEscort(Unit guard, Unit target)
        {
            TraceEscort(guard,target,"follow");
            int x = target.MapX, y = target.MapY;
            int sight = FieldSight(guard);
            // A committed guard can use the friendly roster to catch up.
            // The delegated screen stays within its own sight.
            bool direct = Committed(guard);
            if (!direct && !RidgeSees(guard, x, y, sight))
            {
                TraceEscort(guard,target,"follow outside sight");
                EscortHold(guard, Standby.Unsafe);
                return;
            }
            if (guard.CheckAt > Tick)
            { TraceEscort(guard,target,"follow timer"); return; }
            int interval = EscortInterval;
            guard.CheckAt = Tick + interval;
            if (!direct && (Threat(guard.Seat, guard.MapX, guard.MapY) || Threat(guard.Seat, x, y)))
            {
                TraceEscort(guard,target,"follow threat");
                EscortHold(guard, Standby.Unsafe);
                return;
            }
            if (guard.Stalled >= Rate / 2)
            {
                TraceEscort(guard,target,"follow stalled guard");
                EscortHold(guard, Standby.Stalled);
                return;
            }

            // Reserve one update of motion inside the configured leash. Use
            // the real mixed-hull gap, including the wider lead clearance.
            bool convoy = ConvoyLeg(target);
            int stride = (target.Speed * interval + Rate - 1) / Rate;
            int leash = convoy ? Config.EscortGap - stride : Config.EscortGap;
            int radius = Math.Max(Gap(guard, target) + 2, leash - stride);
            double dx = guard.X - x, dy = guard.Y - y;
            double bearing = Math.Atan2(dy, dx);
            double heading = 0;
            bool ahead = false;
            if (target.Path != null && target.Path.Count > 0)
            {
                var next = target.Path.Peek();
                double vx = next.X - target.X, vy = next.Y - target.Y;
                heading = Math.Atan2(vy, vx);
                // Clear the aisle when the protected actor turns back.
                if (dx * vx + dy * vy > 0 && Math.Abs(dx * vy - dy * vx) <
                    Gap(guard, target) * Math.Sqrt(vx * vx + vy * vy))
                {
                    ahead = true;
                    bearing = heading + (vx * dy >= vy * dx ? 1 : -1) * Math.PI / 2;
                }
            }
            var plan = PassagePlan(guard, guard.X, guard.Y);
            var preview = convoy ? EscortPreview(target, interval) : (X:x, Y:y);
            bool blind = convoy && !plan.FireLine(guard.MapX, guard.MapY, preview.X, preview.Y);
            if (!ahead && !blind && Distance2(guard, x, y) <= (long)leash * leash &&
                plan.Clear(guard.X, guard.Y, x, y))
            {
                TraceEscort(guard,target,"follow holds in screen");
                EscortHold(guard, Standby.Ready);
                return;
            }

            // Use the same alternating near-side ring as RidgeApproach.
            // No hidden blockers are queried in deciding a guard's slot.
            bool unsafeTrip = false;
            long reach2 = (long)Config.EscortGap * Config.EscortGap;
            bool screening = convoy && Distance2(guard, x, y) <= reach2;
            if (!direct && screening && blind)
            {
                var next = EscortPreview(target, 1);
                if (plan.FireLine(guard.MapX,guard.MapY,next.X,next.Y))
                    TraceEscort(guard,target,"local ineligible clear stride");
                else if (TryEscortSidestep(guard,target,plan,next,heading,interval)) return;
            }
            else
            {
                if(direct) TraceEscort(guard,target,"local ineligible direct");
                else if(!screening) TraceEscort(guard,target,convoy ? "local ineligible leash" : "local ineligible convoy");
                else TraceEscort(guard,target,"local ineligible clear preview");
            }
            TraceEscort(guard,target,"ring search");
            const int slots = 16;
            // At a turnaround in a one-wide loading aisle, take point
            // straight ahead, then around a bend before trying either side.
            int first = convoy && ahead && !blind ? -2 : 0;
            for (int slot = first; slot < slots + (convoy ? 1 : 0); slot++)
            {
                // A receiving lane can be narrower than the gap between
                // radial samples. Also try trailing the actual haul line.
                double angle = slot < 0 ? heading : slot == slots ? heading + Math.PI :
                    bearing + (slot % 2 == 0 ? slot / 2 : -(slot + 1) / 2) * (2 * Math.PI / slots);
                int offset = slot < 0 ? Config.EscortGap : radius;
                int px = x + Round(offset * Math.Cos(angle)), py = y + Round(offset * Math.Sin(angle));
                // At a blind bend choose the open shoulder, never a slot
                // in the worker's outgoing aisle or behind the next lip.
                if (convoy)
                {
                    double vx = preview.X - x, vy = preview.Y - y;
                    if (slot == -1 && (!BendPoint(target, offset, out px, out py) ||
                        RidgeSpan(x,y,px,py) < (long)Gap(guard,target)*Gap(guard,target)))
                    { TraceEscort(guard,target,"ring bend gap"); continue; }
                    if (slot >= 0 && (px-x)*vx + (py-y)*vy > 0 &&
                        Math.Abs((px-x)*vy - (py-y)*vx) < Gap(guard,target)*Math.Sqrt(vx*vx + vy*vy))
                    { TraceEscort(guard,target,"ring in outgoing lane"); continue; }
                    if (!plan.FireLine(px,py,preview.X,preview.Y))
                    { TraceEscort(guard,target,"ring preview ray"); continue; }
                }
                if (plan.Blocked(px, py)) { TraceEscort(guard,target,"ring blocked point"); continue; }
                if (Assigned(guard, px, py)) { TraceEscort(guard,target,"ring reservation"); continue; }
                if (!plan.Clear(px, py, x, y)) { TraceEscort(guard,target,"ring current line"); continue; }
                if (!direct && !RidgeSees(guard, px, py, sight))
                { TraceEscort(guard,target,"ring outside guard sight"); continue; }
                var route = FieldRoute(guard, px, py, plan);
                if (route == null) { TraceEscort(guard,target,"ring no route"); continue; }
                if (screening && route.Count > 1 && LeavesScreen(route, x, y, px, py, reach2))
                { TraceEscort(guard,target,"ring outside leash"); continue; }
                if (!direct && !SafeTrip(guard, route))
                {
                    unsafeTrip = true;
                    TraceEscort(guard,target,"ring safe trip");
                    continue;
                }
                // An open shoulder can still send the lead patrol
                // through the worker on its way to the first turn.
                if (screening && ahead && route.Count > 0)
                {
                    var turn = route.Peek();
                    if (RidgeFleet.Obstructs(target.X, target.Y, guard.X, guard.Y,
                        turn.X, turn.Y, Gap(guard, target)))
                    { TraceEscort(guard,target,"ring guard crosses worker"); continue; }
                }
                guard.SetPath(route);
                guard.TargetX = px;
                guard.TargetY = py;
                guard.State = Work.Move;
                guard.Standby = Standby.Ready;
                TraceEscort(guard,target,"ring accepted");
                return;
            }
            EscortHold(guard, unsafeTrip ? Standby.Unsafe : Standby.NoLane);
        }
    }
}
