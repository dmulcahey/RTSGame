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
            target.Kind != Hull.Patrol && RidgeStats.Mobile(target.Kind);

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
            foreach (var u in units)
                if (u.EscortId == id) EscortHold(u, Standby.NoWork);
        }

        private void EscortStep()
        {
            foreach (var guard in units)
            {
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

        private void FollowEscort(Unit guard, Unit target)
        {
            int x = Round(target.X), y = Round(target.Y);
            int sight = FieldSight(guard);
            // Allied roster knowledge is broader than the guard's own
            // sight. Losing contact stops movement even when fog is off.
            if (!RidgeSees(guard, x, y, sight))
            {
                EscortHold(guard, Standby.Unsafe);
                return;
            }
            if (guard.CheckAt > Tick) return;
            int interval = Math.Max(1, Rate / 5);
            guard.CheckAt = Tick + interval;
            if (Threat(guard.Seat, Round(guard.X), Round(guard.Y)) || Threat(guard.Seat, x, y))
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
            int radius = Math.Max(Gap(guard, target) + 2,
                Config.EscortGap - (target.Speed * interval + Rate - 1) / Rate);
            double dx = guard.X - x, dy = guard.Y - y;
            double bearing = Math.Atan2(dy, dx);
            bool ahead = false;
            if (target.Path != null && target.Path.Count > 0)
            {
                var next = target.Path.Peek();
                double vx = next.X - target.X, vy = next.Y - target.Y;
                // Clear the aisle when the protected actor turns back.
                if (dx * vx + dy * vy > 0 && Math.Abs(dx * vy - dy * vx) <
                    Gap(guard, target) * Math.Sqrt(vx * vx + vy * vy))
                {
                    ahead = true;
                    bearing = Math.Atan2(vy, vx) + (guard.Seat == 0 ? 1 : -1) * Math.PI / 2;
                }
            }
            var plan = PassagePlan(guard.Seat, guard.X, guard.Y);
            if (!ahead && Distance2(guard, x, y) <= (long)Config.EscortGap * Config.EscortGap &&
                plan.Clear(guard.X, guard.Y, x, y))
            {
                EscortHold(guard, Standby.Ready);
                return;
            }

            // Use the same alternating near-side ring as RidgeApproach.
            // No hidden blockers are queried in deciding a guard's slot.
            bool unsafeTrip = false;
            const int slots = 16;
            for (int slot = 0; slot < slots; slot++)
            {
                double angle = bearing + (slot % 2 == 0 ? slot / 2 : -(slot + 1) / 2) * (2 * Math.PI / slots);
                int px = x + Round(radius * Math.Cos(angle)), py = y + Round(radius * Math.Sin(angle));
                if (plan.Blocked(px, py) || Assigned(guard, px, py) || !plan.Clear(px, py, x, y) ||
                    !RidgeSees(guard, px, py, sight)) continue;
                var route = FieldRoute(guard, px, py, plan);
                if (route == null) continue;
                if (!SafeTrip(guard, route))
                {
                    unsafeTrip = true;
                    continue;
                }
                guard.Path = route;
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
