#nullable enable
using System;
using System.Collections.Generic;

namespace Crossing
{
    public static class RidgeShelter
    {
        public static bool ProvidesCover(Hull kind, Side faction, CampusReport works) =>
            RidgeStanding.Armed(kind) || kind==Hull.Worker && works.LinkedCivic(faction) && works.Arrears==0;

        // Protection affects the post, never a passenger's damage or sight.
        public static int Reduction(int guards, RidgeConfig cfg) =>
            (int)Math.Min(50L, (long)Math.Max(0, guards) * cfg.CoverPerGuard);
    }

    public sealed partial class Duel
    {
        // As in the rescue drill, store the same crew through arrival and exit.
        // Unlike the drill, a Ridge site has actual traffic on its doors. Only
        // deployed units belong in sight, fire, movement and work iteration.
        private sealed class Guest
        {
            internal readonly Unit Crew;
            internal bool Manual, Automatic, Blocked;
            internal Guest(Unit crew) { Crew = crew; }
            internal bool Leaving => Manual || Automatic;
        }

        private sealed class Quarters
        {
            internal readonly Unit Host;
            internal readonly List<Guest> Guests = new List<Guest>();
            internal bool Hold;
            internal int NoticeUntil;
            internal Quarters(Unit host) { Host = host; }
        }

        private readonly List<Quarters> quarters = new List<Quarters>();
        private readonly int[] evacuated = new int[RidgeMap.Players], lostCrew = new int[RidgeMap.Players];

        private int HousedCount(int seat, Hull? kind = null)
        {
            int total = 0;
            foreach (var q in quarters)
                if (q.Host.Seat == seat && q.Host.Health > 0)
                    foreach (var g in q.Guests)
                        if (kind == null || g.Crew.Kind == kind) total++;
            return total;
        }

        private void ShelterRetune()
        {
            foreach (var q in quarters)
                foreach (var g in q.Guests) RidgeApplyStats(g.Crew);
        }

        private Quarters? Post(Unit host)
        {
            foreach (var q in quarters) if (q.Host == host) return q;
            return null;
        }

        private int PostDamage(Unit target, int incoming)
        {
            if (incoming <= 1 || !RidgeStanding.Producer(target.Kind)) return incoming;
            var q = Post(target);
            if (q == null || !q.Hold) return incoming;
            int guards = 0;
            foreach (var g in q.Guests)
                if (RidgeShelter.ProvidesCover(g.Crew.Kind, sides[target.Seat], works[target.Seat])) guards++;
            int reduction = RidgeShelter.Reduction(guards, Config);
            return Math.Max(1, (int)(((long)incoming * (100 - reduction) + 50) / 100));
        }

        private bool AtRisk(Unit host) =>
            (long)host.Health * 100 < (long)host.Maximum * Config.EvacPercent;

        private static bool Boarding(Unit u, int host) =>
            u.State == Work.Board && u.Receiver == host;

        private static void CancelBoarding(Unit u)
        {
            RidgeStop(u);
            u.Receiver = u.Slot = -1;
            u.State = Work.Idle;
            u.Standby = Standby.Ready;
        }

        // Reserve a door by friendly destination only. A hidden enemy near
        // a gate cannot change order acceptance. Normal traffic handles it.
        private bool ApproachDoor(Unit crew, Unit host, int avoid = -1)
        {
            int slot = -1;
            double best = double.PositiveInfinity;
            for (int i = 0; i < RidgeLayout.SlotCount; i++)
            {
                if (i == avoid) continue;
                var p = layout.ExitAt(host.Pad, i);
                double d = Distance2(crew, p.X, p.Y);
                if (d >= best || Assigned(crew, p.X, p.Y) || layout.Blocked(p.X, p.Y)) continue;
                best = d;
                slot = i;
            }
            if (slot < 0) return false;
            var door = layout.ExitAt(host.Pad, slot);
            if (!RidgeRoute(crew, door.X, door.Y)) return false;
            ReleaseTask(crew);
            crew.State = Work.Board;
            crew.Receiver = host.Id;
            crew.Slot = slot;
            crew.Duty = Duty.Off;
            crew.Standby = Standby.Ready;
            return true;
        }

        // RidgeOrder has already authenticated the actor, its owner and state.
        private bool ShelterOrder(Unit u, Directive o)
        {
            if (o.Y != 0) return false;
            if (o.Action == Maneuver.Shelter)
            {
                if (!RidgeStats.Mobile(u.Kind)) return false;
                var host = Find(o.X);
                if (host == null || host.Seat != u.Seat || host.Health <= 0 ||
                    host.BuildTicks != 0 || !RidgeStanding.Producer(host.Kind)) return false;
                var post = Post(host);
                if (AtRisk(host) && post?.Hold != true) return false;
                if (Boarding(u, host.Id)) return true;
                int taken = post?.Guests.Count ?? 0;
                foreach (var other in units)
                    if (Boarding(other, host.Id)) taken++;
                return taken < Config.Bunks && ApproachDoor(u, host);
            }

            if (!RidgeStanding.Producer(u.Kind)) return false;
            var q = Post(u);
            if (o.Action == Maneuver.HoldPost)
            {
                if ((uint)o.X > 1) return false;
                if (q == null) quarters.Add(q = new Quarters(u));
                q.Hold = o.X == 1;
                if (q.Hold)
                {
                    // Hold cancels automatic departure only. An explicit
                    // instruction to extract a specific crew still stands.
                    foreach (var g in q.Guests)
                    {
                        g.Automatic = false;
                        if (!g.Manual) g.Blocked = false;
                    }
                }
                return true;
            }

            if (o.Action != Maneuver.Evacuate || o.X < 0) return false;
            bool found = false;
            if (q != null)
                foreach (var g in q.Guests)
                    if (o.X == 0 || g.Crew.Id == o.X)
                    {
                        g.Manual = true;
                        found = true;
                    }
            if (o.X == 0)
                foreach (var incoming in units)
                    if (Boarding(incoming, u.Id))
                    {
                        CancelBoarding(incoming);
                        found = true;
                    }
            return found;
        }

        private void Admit(Unit crew)
        {
            var host = Find(crew.Receiver);
            if (host == null || host.Health <= 0 || host.BuildTicks != 0 || host.Seat != crew.Seat ||
                !RidgeStanding.Producer(host.Kind) || (uint)crew.Slot >= RidgeLayout.SlotCount)
            {
                CancelBoarding(crew);
                return;
            }
            var q = Post(host);
            if ((AtRisk(host) && q?.Hold != true) || (q?.Guests.Count ?? 0) >= Config.Bunks)
            {
                CancelBoarding(crew);
                return;
            }
            var p = layout.ExitAt(host.Pad, crew.Slot);
            if (crew.Path?.Count > 0)
            {
                if (crew.Stalled >= Rate)
                {
                    crew.Standby = Standby.Stalled;
                    if (crew.ServiceAt <= Tick)
                    {
                        crew.ServiceAt = Tick + Rate;
                        ApproachDoor(crew, host, crew.Slot);
                    }
                }
                else crew.Standby = Standby.Ready;
                return;
            }
            // A cleared route or an intervening stop is never an arrival.
            if (Distance2(crew, p.X, p.Y) > 1)
            {
                CancelBoarding(crew);
                return;
            }
            if (q == null) quarters.Add(q = new Quarters(host));
            CancelBoarding(crew);
            crew.FiringAt = -1;
            units.Remove(crew);
            q.Guests.Add(new Guest(crew));
        }

        private bool TryLeave(Quarters q, Unit crew)
        {
            for (int i = 0; i < RidgeLayout.SlotCount; i++)
            {
                var p = layout.ExitAt(q.Host.Pad, i);
                // Probe with the actual evacuee. Leads need a different gap.
                if (!RidgeOpen(crew, p.X, p.Y)) continue;
                RidgeApplyStats(crew);
                crew.X = p.X;
                crew.Y = p.Y;
                RidgeStop(crew);
                units.Add(crew);
                // Clear one footprint beyond the doorway at normal speed.
                // Never inherit a production rally, discard cargo or restart
                // an old task merely because the crew has left a building.
                int direction = Math.Sign(p.X - q.Host.X);
                bool ClearTo(int dx, int dy)
                {
                    int x = p.X + direction * dx, y = p.Y + dy;
                    return layout.Clear(p.X,p.Y,x,y) && !Assigned(crew,x,y) &&
                        !Threat(crew.Seat,x,y) && RidgeRoute(crew,x,y);
                }
                // The neighbouring gun pad can leave less than a full
                // footprint straight ahead. Try both open diagonals too.
                int diagonal = (int)Math.Ceiling((MixedGap + 1) / Math.Sqrt(2));
                if (ClearTo(MixedGap + 1,0) || ClearTo(diagonal,diagonal) ||
                    ClearTo(diagonal,-diagonal)) crew.State = Work.Move;
                evacuated[crew.Seat]++;
                q.NoticeUntil = Tick + BattleEvent.Lifetime;
                return true;
            }
            return false;
        }

        // After the entire volley and before production. Even a pending
        // evacuation cannot outrun lethal fire or release a casualty twice.
        private void ShelterStep()
        {
            for (int i = units.Count - 1; i >= 0; i--)
                if (units[i].State == Work.Board) Admit(units[i]);
            for (int i = quarters.Count - 1; i >= 0; i--)
            {
                var q = quarters[i];
                if (q.Host.Health <= 0 || Find(q.Host.Id) != q.Host)
                {
                    foreach(var g in q.Guests) CrewLost(g.Crew);
                    lostCrew[q.Host.Seat] += q.Guests.Count;
                    quarters.RemoveAt(i);
                    continue;
                }
                bool danger = !q.Hold && AtRisk(q.Host);
                for (int j = 0; j < q.Guests.Count;)
                {
                    var g = q.Guests[j];
                    if (danger) g.Automatic = true;
                    if (g.Leaving && TryLeave(q, g.Crew))
                    {
                        q.Guests.RemoveAt(j);
                        continue;
                    }
                    g.Blocked = g.Leaving;
                    j++;
                }
                if (!q.Hold && q.Guests.Count == 0 && Tick >= q.NoticeUntil) quarters.RemoveAt(i);
            }
        }

        private void ShelterView(DuelView v)
        {
            v.Evacuated = evacuated[v.Seat];
            v.LostCrew = lostCrew[v.Seat];
            int count = HousedCount(v.Seat);
            if (count > 0) v.Residents = new Resident[count];
            int index = 0;
            foreach (var c in v.Units)
            {
                if (c.Seat != v.Seat) continue;
                if (c.State == Work.Board) c.BoardingId = Find(c.Id)?.Receiver ?? 0;
                if (!RidgeStanding.Producer(c.Kind)) continue;
                foreach (var q in quarters)
                {
                    if (q.Host.Id != c.Id) continue;
                    c.HoldPost = q.Hold;
                    c.Evacuating = Tick < q.NoticeUntil;
                    foreach (var g in q.Guests)
                    {
                        var p = g.Crew;
                        c.BlockedExit |= g.Blocked;
                        c.Evacuating |= g.Leaving;
                        v.Residents[index++] = new Resident
                        {
                            Id = p.Id, Kind = p.Kind, Host = c.Id, Veteran = p.Veteran, Crew=CrewStatus(p),
                            Health = p.Health, Maximum = p.Maximum, Leaving = g.Leaving
                        };
                    }
                }
            }
        }
    }
}
