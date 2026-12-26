#nullable enable
using System;

namespace Crossing
{
    public sealed partial class Duel
    {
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
            if (reason == Standby.NoWork) guard.EscortId = 0;
        }

        // A donor can leave the roster in the order phase, before a tick.
        private void EscortLost(int id)
        {
            var cursor=units.GetEnumerator();
            while(NextEscort(ref cursor))
            {
                var guard=cursor.Current;
                if(guard.EscortId==id) EscortHold(guard,Standby.NoWork);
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
                    EscortHold(guard, Standby.NoWork);
                    continue;
                }
                FollowEscort(guard, target!);
            }
        }

        private static int EscortInterval => Math.Max(1, Rate / 5);

        // A delegated haul can wait for its close escort. March, player
        // targets and a distant, threatened or held guard never gate travel.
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
                if (guard.EscortId != worker.Id || guard.Health <= 0 || guard.Standby != Standby.Ready ||
                    guard.Stalled > 0) continue;
                int x = worker.MapX, y = worker.MapY, gap = Config.EscortGap;
                long reach = gap + (worker.Speed + guard.Speed) * EscortInterval / Rate;
                double distance = Distance2(guard, x, y);
                if (distance > reach*reach || !RidgeSees(guard, x, y, FieldSight(guard))) continue;
                var step = EscortPreview(worker, 1);
                bool closing = Distance2(guard, step.X, step.Y) < distance;
                if ((closing || distance <= (long)gap*gap) &&
                    TravelFor(guard.Seat).FireLine(guard.MapX, guard.MapY, step.X, step.Y))
                    continue;
                // Wake steering immediately. Keep the carrier's existing
                // path, load, job and reservations through this movement tick.
                if (!(guard.Path?.Count > 0)) guard.CheckAt = Tick;
                return true;
            }
            return false;
        }

        private void FollowEscort(Unit guard, Unit target)
        {
            int x = target.MapX, y = target.MapY;
            int sight = FieldSight(guard);
            // A committed guard can use the friendly roster to catch up.
            // The delegated screen stays within its own sight.
            bool direct = Committed(guard);
            if (!direct && !RidgeSees(guard, x, y, sight))
            {
                EscortHold(guard, Standby.Unsafe);
                return;
            }
            if (guard.CheckAt > Tick) return;
            int interval = EscortInterval;
            guard.CheckAt = Tick + interval;
            if (!direct && (Threat(guard.Seat, guard.MapX, guard.MapY) || Threat(guard.Seat, x, y)))
            {
                EscortHold(guard, Standby.Unsafe);
                return;
            }
            if (guard.Stalled >= Rate / 2)
            {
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
                    bearing = heading + (BankOf(guard.Seat) == 0 ? 1 : -1) * Math.PI / 2;
                }
            }
            var plan = PassagePlan(guard, guard.X, guard.Y);
            var preview = convoy ? EscortPreview(target, interval) : (X:x, Y:y);
            bool blind = convoy && !plan.FireLine(guard.MapX, guard.MapY, preview.X, preview.Y);
            if (!ahead && !blind && Distance2(guard, x, y) <= (long)leash * leash &&
                plan.Clear(guard.X, guard.Y, x, y))
            {
                EscortHold(guard, Standby.Ready);
                return;
            }

            // Use the same alternating near-side ring as RidgeApproach.
            // No hidden blockers are queried in deciding a guard's slot.
            bool unsafeTrip = false;
            const int slots = 16;
            // At a turnaround in a one-wide loading aisle, take point
            // within sight before trying to step through a parked crew.
            int first = convoy && ahead && !blind ? -1 : 0;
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
                    if (slot >= 0 && (px-x)*vx + (py-y)*vy > 0 &&
                        Math.Abs((px-x)*vy - (py-y)*vx) < Gap(guard,target)*Math.Sqrt(vx*vx + vy*vy)) continue;
                    if (!plan.FireLine(px,py,preview.X,preview.Y)) continue;
                }
                if (plan.Blocked(px, py) || Assigned(guard, px, py) || !plan.Clear(px, py, x, y) ||
                    !direct && !RidgeSees(guard, px, py, sight)) continue;
                var route = FieldRoute(guard, px, py, plan);
                if (route == null) continue;
                if (!direct && !SafeTrip(guard, route))
                {
                    unsafeTrip = true;
                    continue;
                }
                guard.SetPath(route);
                guard.TargetX = px;
                guard.TargetY = py;
                guard.State = Work.Move;
                guard.Standby = Standby.Ready;
                return;
            }
            EscortHold(guard, unsafeTrip ? Standby.Unsafe : Standby.NoLane);
        }
    }
}
