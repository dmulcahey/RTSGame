#nullable enable
using System;
using static Crossing.RidgeLayout;

namespace Crossing
{
    // Open, Health and Warning are the last observed physical values.
    // LastSeen=-1 refers to the public starting survey. Work is private.
    public struct RidgePassage
    {
        public bool Seen, Open;
        public int Health, Maximum, Warning, Left, Total, Builder, Side, LastSeen;
    }

    public sealed partial class Duel
    {
        // The survey is immutable. Replace a map only when connectivity
        // changes. Neither issuing orders nor reading a view can reveal a cut.
        private RidgeMap? physicalSpans;
        private readonly RidgeMap?[] reports = new RidgeMap?[RidgeMap.Players];
        private readonly RidgePassage?[,] lastSpan = new RidgePassage?[RidgeMap.Players, RidgeMap.PassageCount];
        private readonly int[] damageToSpan = new int[RidgeMap.PassageCount];
        private readonly int[] spanVolley = new int[RidgeMap.PassageCount];
        private readonly int[] fallAt = new int[RidgeMap.PassageCount];
        private readonly int[] sawBreak = new int[RidgeMap.Players];
        private RidgeMap CurrentPassages => physicalSpans ?? layout;
        private RidgeMap TravelFor(int seat) => reports[seat] ?? layout;
        private bool PassageHazard(int seat, int span) => lastSpan[seat, span]?.Warning > 0;

        private bool SeeSpan(int seat, int i)
        {
            // The visible edge of the missing section suffices, even at
            // minimum sight. Water is impassable but does not occlude it.
            int y = layout.SpanY(i), r = RidgeMap.GapHalf(i);
            return RidgeVisible(seat, OriginX, y) || RidgeVisible(seat, OriginX - r, y) ||
                RidgeVisible(seat, OriginX + r, y);
        }

        private RidgePassage SurveySpan(int i, bool seen)
        {
            bool open = (seen ? CurrentPassages : layout).Open(i);
            int hp = Config.SpanHP;
            return new RidgePassage
            {
                Seen = seen, Open = open, Maximum = hp, Side = -1,
                LastSeen = seen ? Tick : -1,
                Health = open ? (seen ? Math.Max(0, hp - damageToSpan[i]) : hp) : 0,
                Warning = seen ? Math.Max(0, fallAt[i] - Tick) : 0
            };
        }

        // Called after the volley and physical changes, and on an authorised
        // sight edit. Keep a warning stale under fog rather than advance it
        // as if the abandoned site were still being observed.
        private void ObservePassages()
        {
            for (int seat = 0; seat < RidgeMap.Players; seat++)
            {
                int mask = TravelFor(seat).OpenMask;
                bool changed = false;
                for (int i = 0; i < RidgeMap.PassageCount; i++)
                {
                    int bit = 1 << i;
                    if ((sawBreak[seat] & bit) == 0 && !SeeSpan(seat, i)) continue;
                    var report = SurveySpan(i, true);
                    changed |= PassageHazard(seat, i) != (report.Warning > 0);
                    lastSpan[seat, i] = report;
                    mask = report.Open ? mask | bit : mask & ~bit;
                }
                sawBreak[seat] = 0;
                if (mask != TravelFor(seat).OpenMask)
                {
                    reports[seat] = layout.WithPassages(mask);
                    changed = true;
                }
                if (changed) PassageReplan(seat);
            }
        }

        private void ChangeSpan(int span, bool open)
        {
            if (CurrentPassages.Open(span) == open) return;
            int bit = 1 << span, mask = CurrentPassages.OpenMask;
            physicalSpans = layout.WithPassages(open ? mask | bit : mask & ~bit);
            fallAt[span] = spanVolley[span] = damageToSpan[span] = 0;
            if (open) return;
            // Resolve deck risk at the same rounded centre and inclusive
            // boundary as the new collision map. Bank traffic stays put.
            foreach (var actor in units)
            {
                if (actor.Health <= 0 || !RidgeStats.Mobile(actor.Kind) ||
                    Math.Abs(Round(actor.X) - OriginX) > RidgeMap.GapHalf(span) ||
                    Math.Abs(Round(actor.Y) - layout.SpanY(span)) > LaneHalfWidth) continue;
                sawBreak[actor.Seat] |= bit;
                actor.Health = 0;
            }
        }

        private void LeaveEngineering(Unit u)
        {
            u.Span = u.SpanBank = -1;
            if (u.State == Work.Breach || u.State == Work.Engineer) u.State = Work.Idle;
        }

        private void AbortEngineering(Unit u)
        {
            if (u.Span < 0) return;
            RidgeStop(u);
            ReleaseTask(u);
        }

        private bool EngineeringOrder(Unit u, Directive o)
        {
            int i = o.X;
            if ((uint)i >= RidgeMap.PassageCount || o.Y != 0 || u.Health <= 0 || u.Speed <= 0) return false;
            int bank = u.X < OriginX ? 0 : 1;
            if (o.Action == Maneuver.Breach)
            {
                // A scout can spot the target. The gun still needs a
                // personal in-range line of fire before it spends a shot.
                int y = layout.SpanY(i);
                if (u.Damage <= 0 || !RidgeVisible(u.Seat, OriginX, y) ||
                    !CurrentPassages.Open(i) || fallAt[i] != 0) return false;
                if (u.State == Work.Breach && u.Span == i) return true;
                int reach = LiveReach(u);
                if (RidgeSees(u, OriginX, y, reach)) RidgeStop(u);
                else
                {
                    int stand = Math.Min(reach - 1, Math.Abs(layout.Approach(i, bank).X - OriginX));
                    if (!RidgeRoute(u, OriginX + (bank == 0 ? -stand : stand), y)) return false;
                }
                ReleaseTask(u);
                u.State = Work.Breach;
            }
            else
            {
                if (o.Action != Maneuver.Engineer || u.Kind != Hull.Worker || u.Cargo > 0 ||
                    TravelFor(u.Seat).Open(i)) return false;
                if (u.State == Work.Engineer && u.Span == i) return true;
                foreach (var other in units)
                    if (other.Seat == u.Seat && other.State == Work.Engineer && other.Span == i) return false;
                bool fresh = (RidgeMap.OriginalPassages & (1 << i)) == 0;
                int cost = Config.BridgePrice(sides[u.Seat], fresh);
                var p = layout.Approach(i, bank);
                if (stock[u.Seat] + u.Escrow < cost || !RidgeRoute(u, p.X, p.Y)) return false;
                ReleaseTask(u);
                stock[u.Seat] -= cost;
                u.Escrow = cost;
                u.WorkTicks = u.ConstructionTicks = Config.BridgeTicks(sides[u.Seat], fresh);
                u.State = Work.Engineer;
            }
            u.Duty = Duty.Off;
            u.Span = i;
            u.SpanBank = bank;
            return true;
        }

        // Called once per armed actor after the ordinary cooldown decrement.
        // Return true to consume this actor's target selection for the tick.
        private bool BreachVolley(Unit u)
        {
            if (u.State != Work.Breach || u.Span < 0) return false;
            int i = u.Span, y = layout.SpanY(i);
            if (!RidgeVisible(u.Seat, OriginX, y) || !CurrentPassages.Open(i) || fallAt[i] != 0)
            {
                AbortEngineering(u);
                return true;
            }
            if (!RidgeSees(u, OriginX, y, LiveReach(u)))
            {
                if (!(u.Path?.Count > 0)) AbortEngineering(u);
                return true;
            }
            RidgeStop(u);
            if (u.Cooldown == 0)
            {
                SpendRound(u);
                spanVolley[i] += Config.Shot(u.Kind, Hull.Depot, VeteranBonus(u, u.Damage));
                u.Cooldown = u.Period;
            }
            return true;
        }

        private void EngineerAtBank(Unit u)
        {
            int i = u.Span;
            var p = layout.Approach(i, u.SpanBank);
            if (Distance2(u, p.X, p.Y) > 1)
            {
                // En-route reservations are refundable. Seeing a completed
                // bridge cancels the order without consulting unseen works.
                if (CurrentPassages.Open(i) && SeeSpan(u.Seat, i) || !(u.Path?.Count > 0))
                    AbortEngineering(u);
                return;
            }
            if (CurrentPassages.Open(i))
            {
                AbortEngineering(u);
                return;
            }
            // A private competing job at the opposite landing cannot refuse
            // this order. Only the actual open deck ends the other attempt.
            // Stop, death and reassignment also lose committed materials.
            u.Escrow = 0;
            if (--u.WorkTicks > 0) return;
            ChangeSpan(i, true);
            RidgeCredit(u);
            AbortEngineering(u);
        }

        private void EngineeringStep()
        {
            for (int i = 0; i < RidgeMap.PassageCount; i++)
            {
                if (fallAt[i] != 0)
                {
                    if (Tick >= fallAt[i]) ChangeSpan(i, false);
                }
                else if (spanVolley[i] > 0)
                {
                    damageToSpan[i] = Math.Min(Config.SpanHP, damageToSpan[i] + spanVolley[i]);
                    if (damageToSpan[i] == Config.SpanHP) fallAt[i] = Tick + Config.CollapseTicks;
                }
                spanVolley[i] = 0;
            }
            foreach (var u in units)
            {
                if (u.Span < 0) continue;
                if (u.Health <= 0 || u.State == Work.Breach && fallAt[u.Span] != 0)
                    AbortEngineering(u);
                else if (u.State == Work.Engineer) EngineerAtBank(u);
            }
            ObservePassages();
        }

        private void EngineeringView(DuelView v,bool all)
        {
            v.Layout = all ? CurrentPassages : TravelFor(v.Seat);
            v.Passages = new RidgePassage[RidgeMap.PassageCount];
            for (int i = 0; i < v.Passages.Length; i++)
            {
                bool seen = all || SeeSpan(v.Seat, i);
                var info = seen ? SurveySpan(i, true) : lastSpan[v.Seat, i] ?? SurveySpan(i, false);
                info.Seen = seen;
                v.Passages[i] = info;
            }
            foreach (var c in v.Units)
            {
                if (c.Kind != Hull.Worker && c.State != Work.Breach) continue;
                var u = Find(c.Id);
                if (u == null || u.Span < 0) continue;
                if (all || c.Seat == v.Seat) c.Span = u.Span;
                if (u.State != Work.Engineer) continue;
                ref var info = ref v.Passages[u.Span];
                if (!all && u.Seat != v.Seat)
                {
                    // The seat view has already filtered this worker by
                    // sight. Also require the span itself and actual work.
                    if (info.Seen && info.Builder == 0 && u.WorkTicks < u.ConstructionTicks)
                    {
                        info.Side = u.Seat;
                        info.Builder = u.Id;
                    }
                    continue;
                }
                info.Side = u.Seat;
                info.Builder = u.Id;
                info.Left = u.WorkTicks;
                info.Total = u.ConstructionTicks;
            }
        }
    }
}
