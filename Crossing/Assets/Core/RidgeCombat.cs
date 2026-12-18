#nullable enable
using System;
using System.Collections.Generic;

namespace Crossing
{
    // Ridge alone uses millimetres and millimetres per second. Period is in
    // simulation ticks. A heavy can engage a tower from outside its range.
    public static class RidgeStats
    {
        private static (int Hits, int Range, int Damage, int Period, int Speed) For(Hull kind) => kind switch
        {
            Hull.Lead   => (200, 10000,  7, 30,  450),
            Hull.Scout  => ( 65,     0,  0,  0, 2400),
            Hull.Worker => ( 75,     0,  0,  0, 1500),
            Hull.Patrol => (120,  9000,  5, 30, 1500),
            Hull.Heavy  => (180, 12500,  8, 36, 1000),
            Hull.Base   => (900, 12000, 22, 21,    0),
            Hull.Depot  => (480,     0,  0,  0,    0),
            Hull.Tower  => (360, 11500, 25, 18,    0),
            Hull.Dock   => (600,     0,  0,  0,    0),
            Hull.Skimmer=> (100,     0,  0,  0, 2400),
            Hull.Cutter => (175, 24000, 10, 30, 3000),
            Hull.Ferry  => (200,     0,  0,  0, 2200),
            _ => throw new ArgumentOutOfRangeException(nameof(kind))
        };

        public static int Hits(Hull kind) => For(kind).Hits;
        public static int Range(Hull kind) => For(kind).Range;
        public static int Damage(Hull kind) => For(kind).Damage;
        public static int Period(Hull kind) => For(kind).Period;
        public static int Speed(Hull kind) => For(kind).Speed;
        public static bool Mobile(Hull kind) => Speed(kind) > 0;
        public static bool Marine(Hull kind) => kind is Hull.Skimmer or Hull.Cutter or Hull.Ferry;
        public static int Sight(Hull kind) => kind switch
        {
            Hull.Scout => 26000, Hull.Cutter => 28000,
            Hull.Skimmer or Hull.Ferry => 24000, _ => 19000
        };
    }

    public sealed partial class Duel
    {
        // At most one shot or repair per live actor per tick. The history keeps a full
        // volley even at capacity so a writer observing each step can extract
        // every new serial before replacing an unsent state snapshot.
        private readonly Queue<BattleEvent>[] recentShots =
            { new Queue<BattleEvent>(BattleEvent.Limit), new Queue<BattleEvent>(BattleEvent.Limit) };
        private readonly int[] shotSerial = new int[2], retiredEffects = new int[2];

        private static long RidgeSpan(int x, int y, int tx, int ty)
        {
            long dx = (long)x - tx, dy = (long)y - ty;
            return dx * dx + dy * dy;
        }

        // Use the same rounded positions as the snapshots and pad footprints.
        private bool RidgeSees(Unit observer, int x, int y, int reach)
        {
            if (Math.Abs(observer.X - x) > reach + 1 || Math.Abs(observer.Y - y) > reach + 1)
                return false;
            int ox = Round(observer.X), oy = Round(observer.Y);
            return RidgeSpan(ox, oy, x, y) <= (long)reach * reach &&
                CurrentPassages.FireLine(ox, oy, x, y);
        }

        private bool RidgeVisible(int seat, int x, int y)
        {
            if (!Config.Fog) return true;
            foreach (var observer in units)
                if (observer.Seat == seat && observer.Health > 0 && observer.BuildTicks == 0 &&
                    RidgeSees(observer, x, y, ObserverSight(observer,x,y))) return true;
            return ServiceSight(seat,x,y);
        }

        private bool RidgeVisible(int seat, Unit u) =>
            u.Health > 0 && (u.Seat == seat || Detect(seat,u));

        // Dock orders refer to the waterline. A boat shoots the real pier
        // centre, which is reachable broadside outside the launch clearance.
        private (int X,int Y) AimCentre(Unit source,Unit other)
        {
            if(other.Kind==Hull.Dock && RidgeStats.Marine(source.Kind))
            {
                var pier=SiteOf(other);
                return (pier.X,pier.Y);
            }
            return (Round(other.X),Round(other.Y));
        }

        // Scouts may guide an approach. A shot still requires the firer's own
        // sightline. A building may focus in range without disturbing production.
        private bool RidgeAttack(Unit u, int targetId)
        {
            if (u.Health <= 0 || u.BuildTicks > 0 || u.Damage == 0 || targetId <= 0) return false;
            var target = Find(targetId);
            if (target == null || target.Seat == u.Seat || !RidgeVisible(u.Seat, target)) return false;
            if (u.Speed == 0 && !RidgeSees(u, Round(target.X), Round(target.Y), LiveReach(u)))
                return false;
            if (u.AttackId == targetId) return true;
            if (u.Speed > 0)
            {
                RidgeStop(u);
                LeaveEngineering(u);
                LeaveEscort(u);
                u.RouteHeld=false;
                u.State = Work.Attack;
            }
            u.AttackId = targetId;
            u.PursueAt = 0;
            return true;
        }

        private static void RidgeEndAttack(Unit u)
        {
            u.AttackId = -1;
            if (u.Speed == 0 || u.State != Work.Attack) return;
            RidgeStop(u);
            u.State = Work.Idle;
        }

        private void RidgePursuit()
        {
            foreach (var u in units)
            {
                if (u.AttackId <= 0) continue;
                var target = Find(u.AttackId);
                if (target == null || !RidgeVisible(u.Seat, target))
                {
                    RidgeEndAttack(u);
                    continue;
                }
                var (tx,ty)=AimCentre(u,target);
                int reach = LiveReach(u);
                if (RidgeSees(u, tx, ty, reach))
                {
                    if (u.Path?.Count > 0) RidgeStop(u);
                    continue;
                }
                if (u.Speed == 0 || Tick < u.PursueAt) continue;
                u.PursueAt = Tick + Rate / 2;
                // Keep a valid route while its endpoint still covers the target.
                if (u.Path?.Count > 0 &&
                    RidgeSpan(u.TargetX, u.TargetY, tx, ty) <= (long)reach * reach &&
                    CurrentPassages.FireLine(u.TargetX, u.TargetY, tx, ty)) continue;
                RidgeApproach(u, target, reach);
            }
        }

        // As in Siege, try near-side firing positions first, alternating sides
        // around a blocked lane. Only reserve known friendly destinations.
        private void RidgeApproach(Unit u, Unit target, int reach)
        {
            var (tx,ty)=AimCentre(u,target);
            int gap=Gap(u,target);
            double bearing = Math.Atan2(u.Y - ty, u.X - tx);
            // At the shortest setting a half-metre inset would put the
            // near-side approach inside the HQ's reserved apron. At long
            // range allow closer rings when the outer one lies off the bank.
            int apron = RidgeLayout.PadHalfX + RidgeLayout.Clearance;
            int inset = Math.Min(500, Math.Max(0, (reach - apron) / 2));
            int spacing = Math.Max(2200, reach / 4);
            for (int radius = reach - inset; radius > gap; radius -= spacing)
            for (int slot = 0; slot < 16; slot++)
            {
                double angle = bearing + (slot % 2 == 0 ? slot / 2 : -(slot + 1) / 2) * Math.PI / 8;
                int x = tx + Round(radius * Math.Cos(angle));
                int y = ty + Round(radius * Math.Sin(angle));
                var known=TravelFor(u.Seat);
                if (RidgeStats.Marine(u.Kind) ? !RidgeFleet.Navigable(known,x,y,u.Seat) : known.Blocked(x,y)) continue;
                if (!known.FireLine(x,y,tx,ty)) continue;
                if (!Assigned(u, x, y) && RidgeRoute(u, x, y)) return;
            }
        }

        // Explicit focus wins. Otherwise defend against nearby armed threats
        // first. Automatic fire never replaces a march or starts a pursuit.
        private Unit? RidgeAim(Unit u,bool potential=false)
        {
            Unit? best = null;
            long nearest = long.MaxValue;
            bool danger = false;
            int x = Round(u.X), y = Round(u.Y), reach = potential && Config.WeatherTicks>0 && Config.Fog
                ? Math.Min(u.Range,FieldSight(u,true)) : LiveReach(u);
            foreach (var other in units)
            {
                if (other.Seat == u.Seat || other.Health <= 0) continue;
                bool focus = other.Id == u.AttackId;
                bool armed = other.Damage > 0 && other.BuildTicks == 0;
                if(!potential && !focus && (u.Fire==FirePolicy.Hold ||
                    u.Fire==FirePolicy.ArmedOnly && !armed)) continue;
                if (!focus && danger && !armed) continue;
                var (tx,ty)=AimCentre(u,other);
                long d = RidgeSpan(x, y, tx, ty);
                if (d > (long)reach * reach) continue;
                if (!focus && armed == danger && best != null &&
                    (d > nearest || (d == nearest && other.Id > best.Id))) continue;
                // Reach includes the gun's own sight under fog. Even with
                // full disclosure no projectile can travel through terrain.
                if (!CurrentPassages.FireLine(x, y, tx, ty) ||
                    !potential && (Concealed(other) || other.Kind==Hull.Dock && RidgeStats.Marine(u.Kind)) &&
                    !Detect(u.Seat,other)) continue;
                if (focus) return other;
                danger = armed;
                nearest = d;
                best = other;
            }
            return best;
        }

        private void RidgeCombat()
        {
            foreach (var u in units)
            {
                u.FiringAt = -1;
                if (u.Health <= 0 || u.BuildTicks != 0 || u.Damage == 0) continue;
                if (u.Kind==Hull.Tower && !GridRuns(u)) continue;
                if (u.Cooldown > 0) u.Cooldown--;
                if(!HasRound(u)) continue;
                if(FireOnWorks(u) || FireOnFeature(u) || BreachVolley(u)) continue;
                var target = RidgeAim(u);
                if (target == null) continue;
                u.FiringAt = target.Id;
                if (u.Cooldown != 0) continue;
                SpendRound(u);
                int damage = PostDamage(target, Protection(u,target,Config.Shot(u.Kind, target.Kind, VeteranBonus(u, u.Damage))));
                bool lethal = target.Pending < target.Health && target.Pending + damage >= target.Health;
                target.Pending += damage;
                if (lethal) GridSalvage(u,target);
                if (lethal && RidgeStats.Mobile(u.Kind)) RidgeCredit(u);
                u.Cooldown = u.Period;
                RidgeShot(u, target, damage, lethal);
            }

            // Every actor alive at the start of the volley can fire. One lethal
            // cue per victim, even when multiple shots land on that same tick.
            foreach (var u in units)
            {
                u.Health -= u.Pending;
                if(u.Health>0 && u.Pending>0 && RidgeStats.Mobile(u.Kind)) CrewDamage(u);
                u.Pending = 0;
            }

            RidgeReviewFire(false);
        }

        // Clear focus after a death or lost scout. A paused tune can also
        // change sight or range before the next simulation step. Do not
        // advance movement, shoot, or restart the current cooldown here.
        private void RidgeReviewFire(bool tuning = true)
        {
            foreach (var u in units)
            {
                if (u.Health <= 0) continue;
                if (tuning && u.FiringAt > 0)
                {
                    var aimed = Find(u.FiringAt);
                    if (aimed == null || !Detect(u.Seat,aimed) || aimed.Health <= 0)
                        u.FiringAt = -1;
                    else
                    {
                        var p=AimCentre(u,aimed);
                        if(!RidgeSees(u,p.X,p.Y,LiveReach(u))) u.FiringAt=-1;
                    }
                }
                if (u.AttackId <= 0) continue;
                var target = Find(u.AttackId);
                if (target == null || !RidgeVisible(u.Seat, target))
                    RidgeEndAttack(u);
                else if (tuning)
                {
                    if (u.Speed == 0 && !RidgeSees(u, Round(target.X), Round(target.Y), LiveReach(u)))
                        RidgeEndAttack(u);
                    else u.PursueAt = 0;
                }
            }
        }

        // Keep paid service on the same ordered channel as impacts. A complete
        // three-tick job can fall between two ordinary state snapshots.
        private void RidgeServiceEvent(Unit worker, Unit target, int restored)
        {
            AudienceEvent(worker,target,0,false,restored);
            RidgeRecord(worker.Seat, new BattleEvent
            {
                Source = worker.Id, Target = target.Id,
                X = Round(worker.X), Y = Round(worker.Y),
                TX = Round(target.X), TY = Round(target.Y), Repaired = restored
            });
        }

        private void RidgeRecord(int seat, BattleEvent item)
        {
            var events = recentShots[seat];
            if (events.Count == BattleEvent.Limit) events.Dequeue();
            item.Serial = ++shotSerial[seat];
            item.Tick = Tick;
            events.Enqueue(item);
            WatchRecord(seat,item);
        }

        // Capture disclosure before casualties are removed. Later fog changes
        // cannot reveal a redacted shooter or alter a past position.
        private void RidgeShot(Unit source, Unit target, int damage, bool lethal)
        {
            AudienceEvent(source,target,damage,lethal,0);
            for (int seat = 0; seat < 2; seat++)
            {
                if (!RidgeVisible(seat, target)) continue;
                bool seen = RidgeVisible(seat, source);
                var (tx,ty)=AimCentre(source,target);
                RidgeRecord(seat, new BattleEvent
                {
                    Source = seen ? source.Id : -1, Target = target.Id,
                    X = seen ? Round(source.X) : tx, Y = seen ? Round(source.Y) : ty,
                    TX = tx, TY = ty, Damage = damage, Lethal = lethal
                });
            }
        }

        // A local observer receives an independent array of value records.
        // Reading a view does not consume another observer's events or reset
        // the high-water mark when the most recent shot ages out.
        private BattleEvent[] RidgeEvents(int seat)
        {
            var events = recentShots[seat];
            while (events.Count != 0 && Tick - events.Peek().Tick >= BattleEvent.Lifetime)
                events.Dequeue();
            return events.Count == 0 ? Array.Empty<BattleEvent>() : events.ToArray();
        }
    }
}
