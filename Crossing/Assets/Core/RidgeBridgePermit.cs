#nullable enable
using System.Collections.Generic;
using static Crossing.RidgeLayout;

namespace Crossing
{
    // One crossing on a single seat's map. A rival's work (even when
    // scouted) never reserves our permit. The actual deck is checked on arrival.
    public readonly struct RidgeBridgePermit
    {
        private readonly RidgeMap known;
        private readonly int span, seat, stock, builder, assignedY;
        public readonly int Alloy, Ticks, OuterCount;
        public bool LimitReached { get; }
        public bool Assigned => builder > 0;
        public bool FieldDeck => IsField(span);
        public bool ChooseSite => known.Wilds && !Built && !known.Open(span) && !Assigned;
        private bool Built => (known.BuiltMask & (1 << span)) != 0;

        // Restoring a lost field deck still uses field equipment and rates.
        public static bool IsField(int span) => (RidgeMap.OriginalPassages & (1 << span)) == 0;
        public static int BankOf(double x) => x < OriginX ? 0 : 1;

        // A lost field deck locks its original footing for future repairs.
        // Use the seat's known map except at actual physical handoff.
        internal static bool Unavailable(RidgeMap map, int span, int y) => map.Open(span) ||
            (map.BuiltMask & (1 << span)) != 0 && map.SpanY(span) != y;

        // Count a footing only once, even during its repair. Each seat can
        // budget against its own assignments and its last confirmed survey.
        internal static int CountOuter(int mask) =>
            ((mask >> RidgeMap.SouthSite) & 1) + ((mask >> RidgeMap.NorthSite) & 1);

        internal static bool Full(RidgeMap map, int span, int limit, int pending = 0) =>
            RidgeMap.IsOuter(span) && (map.BuiltMask & (1 << span)) == 0 &&
            CountOuter(map.BuiltMask | pending) >= limit;

        internal RidgeBridgePermit(RidgeMap known, int span, RidgeConfig config, Side side,
            int seat, int stock, int builder, int assignedY, int owned)
        {
            this.known = known;
            this.span = span;
            this.seat = seat;
            this.stock = stock;
            this.builder = builder;
            this.assignedY = assignedY;
            OuterCount = CountOuter(known.BuiltMask | owned);
            LimitReached = builder == 0 && Full(known, span, config.OuterLimit, owned);
            bool field = IsField(span);
            Alloy = config.BridgePrice(side, field);
            Ticks = config.BridgeTicks(side, field);
        }

        // The solo planner can include its own queued sites. These are
        // projections only and never modify the surveyed map or the purse.
        public static RidgeBridgePermit Preview(DuelView view, int span, int planned = 0)
        {
            int owned = planned;
            for (int i = 0; i < view.Passages.Length; i++)
                if (view.Passages[i].Builder != 0 && view.Passages[i].Side == view.Seat)
                    owned |= 1 << i;
            var p = view.Passages[span];
            return new RidgeBridgePermit(view.Layout, span, view.Config, view.Own, view.Seat,
                view.Stock, p.Side == view.Seat ? p.Builder : 0, p.Y, owned);
        }

        internal static bool Worker(Hull kind, int speed, int cargo, int scrap, int pack) =>
            kind == Hull.Worker && speed > 0 && cargo == 0 && scrap == 0 && pack == 0;

        internal static bool Gun(Hull kind, int speed, int damage) =>
            speed > 0 && damage > 0 && RidgeStanding.Armed(kind) && RidgeStats.Mobile(kind);
        public static bool Gun(Contact actor) => Gun(actor.Kind, actor.Speed, actor.Damage);

        private bool Eligible(Contact actor) => actor.Seat == seat && actor.Health > 0 && actor.BuildTicks == 0 &&
            Worker(actor.Kind, actor.Speed, actor.Cargo, actor.Scrap, actor.AmmoPack);

        // Reassignment releases only this worker's unspent reservation.
        private bool CanStart(int escrow) => !known.Open(span) && !Assigned && !LimitReached && (long)stock + escrow >= Alloy;
        public bool CanSelect(Contact actor) => Eligible(actor) && CanStart(actor.PaidAlloy);

        // NoLane also serves other orders. Show it on the river panel only
        // for an idle worker at a landing belonging to the selected permit.
        public bool UnavailableAtBank(Contact actor)
        {
            if (actor.Standby != Standby.NoLane || actor.State != Work.Idle || actor.Duty != Duty.Off ||
                !Eligible(actor) || System.Math.Abs(actor.X - known.Approach(span, BankOf(actor.X)).X) > 1) return false;
            return known.Wilds && FieldDeck ? known.CanBridge(span, actor.Y) :
                System.Math.Abs(actor.Y - known.SpanY(span)) <= 1;
        }

        // Both callers have already checked the actor and its ownership. A
        // duplicate is harmless only for the original worker at that exact site.
        internal bool TryWork(Directive order, int escrow, out int y)
        {
            y = known.SpanY(span);
            if (order.X != span) return false;
            if (order.Action == Maneuver.SiteBridge)
            {
                if (!known.CanBridge(span, order.Y)) return false;
                y = order.Y;
            }
            else if (order.Action != Maneuver.Engineer || known.Wilds && !Built) return false;
            if (Unavailable(known, span, y)) return false;
            return Assigned ? builder == order.Unit && assignedY == y : CanStart(escrow);
        }

        // Sight of just the lip is enough for a condition report. A breach
        // needs a current spotter at the centre, including the seat's relay.
        public static bool Target(DuelView view, int span)
        {
            if ((uint)span >= view.Passages.Length || (uint)span >= view.Layout.SpanCount) return false;
            var p = view.Passages[span];
            return p.Seen && p.Open && p.Warning == 0 &&
                RidgeVision.Current(view, OriginX, view.Layout.SpanY(span));
        }

        // Resolve by ID in the current report. Do not let a stale button or
        // saved plan substitute a new worker or reuse a stale contact.
        public static bool Allows(DuelView view, Directive order)
        {
            if ((uint)order.X >= view.Passages.Length || (uint)order.X >= view.Layout.SpanCount ||
                !RidgeStanding.Valid(order.Action, order.Unit, order.X, order.Y)) return false;
            foreach (var actor in view.Units)
            {
                if (actor.Id != order.Unit) continue;
                if (actor.Seat != view.Seat || actor.Health <= 0 || actor.BuildTicks != 0) return false;
                if (order.Action == Maneuver.Breach) return Gun(actor) && Target(view, order.X);
                var permit = Preview(view, order.X);
                return permit.Eligible(actor) && permit.TryWork(order, actor.PaidAlloy, out _);
            }
            return false;
        }

        // Until the pointer chooses a site, rank against the midpoint of
        // the requested strip. Once built, use the known footing for repairs.
        public Contact? Select(Contact[] actors, ISet<int> selected, out bool unloaded)
        {
            unloaded = false;
            int y = known.SpanY(span);
            if (ChooseSite)
            {
                var strip = known.BridgeBand(span);
                y = (strip.Min + strip.Max) / 2;
            }
            long best = long.MaxValue;
            Contact? choice = null;
            foreach (var actor in actors)
            {
                if (!selected.Contains(actor.Id) || !Eligible(actor)) continue;
                unloaded = true;
                if (!CanStart(actor.PaidAlloy)) continue;
                long dx = actor.X - known.Approach(span, BankOf(actor.X)).X, dy = actor.Y - y;
                long distance = dx * dx + dy * dy;
                if (choice != null)
                {
                    bool idle = actor.State == Work.Idle, previousIdle = choice.State == Work.Idle;
                    if (idle != previousIdle ? previousIdle : distance >= best) continue;
                }
                choice = actor;
                best = distance;
            }
            return choice;
        }
    }
}
