#nullable enable
using System;
using System.Collections.Generic;
using static Crossing.RidgeLayout;

namespace Crossing
{
    // One crossing on a single seat's map. A rival's work (even when
    // scouted) never reserves our permit. The actual deck is checked on arrival.
    public readonly struct RidgeBridgePermit
    {
        private readonly RidgeMap known;
        private readonly Side side;
        private readonly RuleQuery? view;
        private readonly int span, seat, stock;
        private readonly Bookings bookings;
        public readonly int Alloy, Ticks, OuterCount;
        public bool LimitReached { get; }
        public bool Assigned => bookings.Builder > 0;
        public bool FieldDeck => IsField(span);
        public bool ChooseSite => known.Wilds && !Built && !known.Open(span) && !Assigned;
        private bool Built => (known.BuiltMask & (1 << span)) != 0;

        // Restoring a lost field deck still uses field equipment and rates.
        public static bool IsField(int span) => span>=2 && span<RidgeMap.MaxPassages;
        public static int BankOf(double x) => x < OriginX ? 0 : 1;

        // A lost field deck locks its original footing for future repairs.
        // Use the seat's known map except at actual physical handoff.
        internal static bool Unavailable(RidgeMap map,int span,int y,int farY,RuleQuery? report=null) => map.Open(span) ||
            (map.BuiltMask & (1 << span)) != 0 && (map.SpanNearY(span) != y ||
                map.FreeSpans && map.SpanFarY(span) != farY) ||
            map.FreeBanks && IsField(span) && map.BridgeIssueFor(span,y,map.FreeSpans ? farY : y,report).Length!=0;

        // A single new-crossing action hides empty storage rows. Start the
        // two seats at opposite ends so independent private jobs can proceed.
        public static int NextSpan(DuelView view,int planned=0)
        {
            int used=view.Layout.BuiltMask|planned;
            for(int i=2;i<view.Passages.Length;i++)
                if(view.Passages[i].Builder!=0) used|=1<<i;
            return NextSpan(view.Layout,view.BankOf(view.Seat),Limit(view.Layout,view.Config),used);
        }

        internal static int NextSpan(RidgeMap map,int bank,int limit,int used)
        {
            for(int k=2;k<map.SpanCount;k++)
            {
                int i=map.FreeSpans && bank==1 ? map.SpanCount+1-k : k;
                if((used&(1<<i))==0 && !Full(map,i,limit,used))
                    return i;
            }
            return -1;
        }

        public static Directive Place(int worker,int span,int westY,int eastY) =>
            new Directive(Maneuver.SiteBridge,worker,span,westY,flags:OrderFlags.Exact,x2:OriginX+Bank,y2:eastY);

        public static int Limit(RidgeMap map,RidgeConfig config) =>
            map.FreeSpans ? Math.Min(config.OuterLimit,map.SpanCount-RidgeMap.PassageCount) : config.OuterLimit;

        // Capture only a seat's own reservations. An overlapping job on a
        // different permit has to move or release its commitment first.
        // Reassigning the same worker releases the old job atomically.
        internal struct Bookings
        {
            internal int Owned, Builder, AssignedY, AssignedFarY;
            private List<(int Worker,int West,int East)>? spans;
            private List<RidgeSite>? lots;

            internal void Add(int requested,int other,int worker,int west,int east,bool active)
            {
                Owned |= 1 << other;
                if (other == requested)
                {
                    Builder=worker; AssignedY=west; AssignedFarY=east;
                    return;
                }
                if (active && IsField(other) && IsField(requested))
                    (spans ??= new List<(int,int,int)>()).Add((worker,west,east));
            }

            // Only a seat's own pending placements are known. A foundation
            // that has actually arrived is already in the map's footprint set.
            internal void AddLot(RidgeSite lot) => (lots ??= new List<RidgeSite>()).Add(lot);
            internal void AddLot(int worker,int seat,Hull kind,int x,int y) =>
                AddLot(new RidgeSite(worker,seat,kind,x,y));

            internal void AddFreight(int seat,FieldDetail load)
            {
                if(load.Load>0) AddLot(load.Load,seat,load.Payload,load.OriginX,load.OriginY);
            }

            internal readonly bool Overlaps(int worker,int y,int farY)
            {
                if (spans!=null)
                    foreach(var other in spans)
                        if(other.Worker!=worker && RidgeMap.DecksOverlap(other.West,other.East,y,farY))
                            return true;
                if (lots!=null)
                    foreach (var lot in lots)
                        if (lot.Id!=worker && RidgeMap.MeetsLanding(y,lot)) return true;
                return false;
            }
        }

        // Count a footing only once, even during its repair. Each seat can
        // budget against its own assignments and its last confirmed survey.
        internal static int CountOuter(int mask)
        {
            uint remaining=(uint)mask >> RidgeMap.SouthSite;
            int n=0;
            while(remaining!=0) { remaining&=remaining-1; n++; }
            return n;
        }

        internal static bool Full(RidgeMap map, int span, int limit, int pending = 0) =>
            RidgeMap.IsOuter(span) && (map.BuiltMask & (1 << span)) == 0 &&
            CountOuter(map.BuiltMask | pending) >= limit;

        internal RidgeBridgePermit(RidgeMap known, int span, RidgeConfig config, Side side,
            int seat, int stock, Bookings bookings, RuleQuery? view=null)
        {
            this.known = known;
            this.side = side;
            this.view = view;
            this.span = span;
            this.seat = seat;
            this.stock = stock;
            this.bookings = bookings;
            OuterCount = CountOuter(known.BuiltMask | bookings.Owned);
            LimitReached = bookings.Builder == 0 && Full(known, span, Limit(known,config), bookings.Owned);
            bool field = IsField(span);
            Alloy = config.BridgePrice(side, field);
            Ticks = config.BridgeTicks(side, field);
        }

        // The solo planner can include its own queued sites. These are
        // projections only and never modify the surveyed map or the purse.
        public static RidgeBridgePermit Preview(DuelView view, int span, int planned = 0) =>
            Preview(new RuleQuery(view),span,planned);

        internal static RidgeBridgePermit Preview(RuleQuery view, int span, int planned = 0)
        {
            var reservations = new Bookings { Owned=planned };
            var passages=view.Passages;
            for (int i = 0; i < passages.Length; i++)
            {
                var p=passages[i];
                if (p.Builder!=0 && p.Side==view.Seat)
                    reservations.Add(span,i,p.Builder,p.Y,view.Layout.FreeSpans ? p.FarY : p.Y,
                        !view.Layout.FreeSpans || p.Left<p.Total);
            }
            if (view.Layout.FreeBanks && !view.Layout.FreeSpans && IsField(span))
                foreach (var actor in view.OwnContacts)
                {
                    if(actor.Seat!=view.Seat) continue;
                    if(actor.Bay!=0) reservations.AddLot(RidgeFabrication.Lot(new RidgeSite(actor),actor.Bay));
                    if(actor.Kind==Hull.Mover) reservations.AddFreight(actor.Seat,actor.Detail);
                    if(actor.Placement && actor.FoundationId==0)
                        reservations.AddLot(actor.Id,actor.Seat,actor.PlannedKind,actor.PlannedX,actor.PlannedY);
                }
            return new RidgeBridgePermit(view.Layout, span, view.Config, view.Own, view.Seat,
                view.Stock, reservations, view);
        }

        public static bool Builder(Hull kind) => kind is Hull.Worker or Hull.Cradle or Hull.Shuttle;

        // Float and reel rigs stay on dry land with the full chassis clear
        // of the water. A survey marks the landing, not the driver's stand.
        internal static int StandX(RidgeMap map,int span,int bank,Hull kind) =>
            map.FreeSpans ? OriginX+(bank==0 ? -1 : 1)*(Bank+map.Scale.Service(kind)) :
            map.Approach(span,bank).X + (kind==Hull.Worker ? 0 : (bank==0 ? -1 : 1)*map.Scale.Radius(kind));

        // A Thimble certifies the bank pair from either end. On older maps
        // FarMarker already mirrors a sighting across a fixed approach. A
        // skew span must test the opposite shoe at its own latitude instead.
        internal static bool SurveyPair<T>(RidgeMap map,int span,int bank,int west,int east,
            T source,Func<T,int,int,bool> surveyed) => map.FreeSpans ?
            surveyed(source,OriginX-Bank,west) || surveyed(source,OriginX+Bank,east) :
            surveyed(source,map.Approach(span,bank).X,west);

        private bool Certified(int bank,int west,int east) => view!=null &&
            SurveyPair(known,span,bank,west,east,view.Value,(v,x,y)=>v.BridgeSurveyed(x,y));

        internal bool Equipped(Hull kind,int speed,int cargo,int scrap,int pack,FieldDetail detail) =>
            Builder(kind) && speed>0 && cargo==0 && scrap==0 && pack==0 &&
            (kind==Hull.Worker || known.FreeBanks && FieldDeck && RidgeDesigns.Supports(side,kind) &&
                detail.Mode==FieldOp.None && detail.Load==0 && detail.Partner==0 &&
                (kind!=Hull.Cradle || detail.Fitted));

        // With no pointer position yet, open a reel preview at the closest
        // certified reach. The eventual click always keeps its exact Y.
        public bool SuggestedLanding(Contact actor,out int y)
        {
            if (!known.TryBridgeSite(span,actor.Y,out y)) return false;
            if (actor.Kind!=Hull.Shuttle) return true;
            if (view==null) return false;
            int bank=BankOf(actor.X);
            if (Certified(bank,y,y)) return true;
            int best=int.MaxValue;
            foreach (var marker in view.Value.OwnContacts)
            {
                if (marker.Seat!=seat || marker.Kind!=Hull.Thimble || !marker.Detail.Deployed ||
                    !known.TryBridgeSite(span,marker.Detail.SurveyY,out int at) ||
                    !Certified(bank,at,at)) continue;
                int distance=System.Math.Abs(actor.Y-at);
                if (distance>=best) continue;
                y=at;
                best=distance;
            }
            return best!=int.MaxValue;
        }

        // Every test here uses only this seat's report. An opponent at the
        // far end can contest the real handoff without leaking via a preview.
        public string Requirement(Contact actor,int westY,int eastY) => EquipmentNeed(actor,westY,eastY);
        public string Requirement(Contact actor,int? site=null) => EquipmentNeed(actor,site,site);

        private string EquipmentNeed(Contact actor,int? westY,int? eastY)
        {
            if (actor.Seat!=seat || !Builder(actor.Kind) || actor.Kind==Hull.Worker) return "";
            if (!FieldDeck || !known.FreeBanks) return "Select a field crossing or use a worker.";
            if (actor.Kind==Hull.Cradle && !actor.Detail.Fitted) return "Fit the Cradle with floats at a Hall.";
            if (!Eligible(actor)) return "Finish the current task before laying a bridge.";
            if (actor.Kind==Hull.Shuttle && view?.HomeWorks.Online!=true)
                return "Bring the kiln online before laying cable.";
            if (!westY.HasValue && ChooseSite)
                return !known.FreeSpans && actor.Kind==Hull.Shuttle && !SuggestedLanding(actor,out _) ?
                    "Use a Thimble to survey a clear landing." : "";
            int bank=BankOf(actor.X), west=westY??known.SpanNearY(span), east=eastY??known.SpanFarY(span);
            if (actor.Kind==Hull.Shuttle && !Certified(bank,west,east))
                return "Use a Thimble to survey here with a working kiln.";
            // A blocked approach may reopen while this assignment waits.
            if (known.FreeSpans) return "";
            return RidgeConvoy.Fits(known,actor.Kind,StandX(known,span,bank,actor.Kind),west)
                ? "" : "The rig needs room on its bank.";
        }

        // A breach requires the inland approach. The coastal basin has no
        // navigable connection to the river spans.
        internal static bool Gun(Hull kind, int speed, int damage) =>
            speed > 0 && damage > 0 && RidgeStanding.Armed(kind) &&
            RidgeStats.Mobile(kind) && !RidgeStats.Marine(kind);
        public static bool Gun(Contact actor) => Gun(actor.Kind, actor.Speed, actor.Damage);

        private bool Eligible(Contact actor) => actor.Seat == seat && actor.Health > 0 && actor.BuildTicks == 0 &&
            Equipped(actor.Kind, actor.Speed, actor.Cargo, actor.Scrap, actor.AmmoPack, actor.Detail);

        // Reassignment releases only this worker's unspent reservation.
        private bool CanStart(int escrow) => !known.Open(span) && !Assigned && !LimitReached && (long)stock + escrow >= Alloy;
        public bool CanSelect(Contact actor) => Eligible(actor) && CanStart(actor.PaidAlloy) &&
            Requirement(actor).Length==0;

        // NoLane also serves other orders. Show it on the river panel only
        // for an idle worker at a landing belonging to the selected permit.
        public bool UnavailableAtBank(Contact actor)
        {
            if (actor.Standby != Standby.NoLane || actor.State != Work.Idle || actor.Duty != Duty.Off ||
                !Eligible(actor) || System.Math.Abs(actor.X - StandX(known,span,BankOf(actor.X),actor.Kind)) > 1) return false;
            return known.Wilds && FieldDeck ? known.BridgeCoordinate(span, actor.Y) :
                System.Math.Abs(actor.Y - known.SpanY(span)) <= 1;
        }

        // Facility preview consults only disclosed bridge work. Replacing a
        // worker's own assignment releases its reservation atomically.
        public static bool ReservesGround(DuelView view,int worker,RidgeSite site) =>
            ReservesGround(new RuleQuery(view),worker,site);

        internal static bool ReservesGround(RuleQuery view,int worker,RidgeSite site)
        {
            if (!view.Layout.FreeBanks) return false;
            var passages=view.Passages;
            for (int i=2;i<passages.Length;i++)
            {
                var p=passages[i];
                if (p.Builder==0 || p.Builder==worker || p.Side!=view.Seat && !p.Seen) continue;
                if(view.Layout.FreeSpans)
                {
                    if((p.Side!=view.Seat || p.Left<p.Total) && RidgeMap.MeetsLanding(p.Y,p.FarY,site)) return true;
                }
                else if(RidgeMap.MeetsLanding(p.Y,site)) return true;
            }
            return false;
        }

        // Both callers have already checked the actor and its ownership. A
        // duplicate is harmless only for the original worker at that exact site.
        internal bool TryWork(Directive order,int escrow,out int y,out int farY)
        {
            y=known.SpanNearY(span); farY=known.SpanFarY(span);
            if(order.X!=span || !Shape(known,order)) return false;
            if(order.Action==Maneuver.SiteBridge)
            {
                y=order.Y;
                farY=(order.Flags&OrderFlags.Exact)!=0 ? order.Y2 : y;
                if(!known.FreeSpans && !known.CanBridge(span,y,farY)) return false;
            }
            else if(order.Action!=Maneuver.Engineer || known.Wilds && !Built) return false;
            if(Unavailable(known,span,y,farY,view) || known.FreeBanks && bookings.Overlaps(order.Unit,y,farY))
                return false;
            return Assigned ? bookings.Builder==order.Unit && bookings.AssignedY==y &&
                bookings.AssignedFarY==farY : CanStart(escrow);
        }

        internal static bool Shape(RidgeMap map,Directive order)
        {
            if (order.Heading!=0) return false;
            if ((order.Flags&OrderFlags.Exact)==0) return order.X2==0 && order.Y2==0;
            return map.FreeSpans && order.Action==Maneuver.SiteBridge && order.X2==OriginX+Bank &&
                order.Y2>=map.ShelfTop && order.Y2<=map.Bottom;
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
                !RidgeStanding.Valid(order.Action, order.Unit, order.X, order.Y) || !Shape(view.Layout,order)) return false;
            foreach (var actor in view.Units)
            {
                if (actor.Id != order.Unit) continue;
                if (actor.Seat != view.Seat || actor.Health <= 0 || actor.BuildTicks != 0) return false;
                if (order.Action == Maneuver.Breach) return Gun(actor) && Target(view, order.X);
                var permit = Preview(view, order.X);
                return permit.Eligible(actor) && permit.TryWork(order, actor.PaidAlloy, out int site,out int far) &&
                    (permit.Assigned || permit.Requirement(actor,site,far).Length==0);
            }
            return false;
        }

        public Contact? Select(DuelView.ContactList actors, ISet<int> selected, out bool unloaded) =>
            SelectWorker(actors, selected, null, out unloaded);

        public Contact? SelectAt(DuelView.ContactList actors, ISet<int> selected, int y, out bool unloaded) =>
            SelectWorker(actors, selected, y, out unloaded);

        // With no pointer position, prefer a worker near any legal landing.
        // The midpoint on previous surveys and a known repair stay unchanged.
        private Contact? SelectWorker(DuelView.ContactList actors, ISet<int> selected, int? target, out bool unloaded)
        {
            unloaded = false;
            int y = target ?? known.SpanY(span);
            if (target.HasValue && (ChooseSite ? !known.CanBridge(span,y) : y!=known.SpanY(span))) return null;
            long best = long.MaxValue;
            Contact? choice = null;
            foreach (var actor in actors)
            {
                if (!selected.Contains(actor.Id) || !Eligible(actor)) continue;
                unloaded = true;
                if (!CanStart(actor.PaidAlloy)) continue;
                if (ChooseSite && known.FreePlacement)
                {
                    if (!target.HasValue && !SuggestedLanding(actor,out y))
                    {
                        if(!known.FreeSpans) continue;
                        y=actor.Y;
                    }
                    if (target.HasValue && bookings.Overlaps(actor.Id,y,y)) continue;
                }
                if ((!ChooseSite || target.HasValue || known.FreeSpans) && Requirement(actor,target).Length!=0) continue;
                if(known.FreeSpans && !ChooseSite) y=known.BridgeAnchor(span,BankOf(actor.X)).Y;
                long dx = actor.X - StandX(known,span,BankOf(actor.X),actor.Kind), dy = actor.Y - y;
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
