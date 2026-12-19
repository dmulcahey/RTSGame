#nullable enable
using System;
using static Crossing.RidgeLayout;

namespace Crossing
{
    // Open, Health and Warning are the last observed physical values.
    // LastSeen=-1 refers to the public starting survey. Work is private.
    public struct RidgePassage
    {
        public bool Seen, Open, Built, Cable;
        public int Y;
        public int Health, Maximum, Warning, Left, Total, Builder, Side, LastSeen;

        // Pending proposals can show their width before a physical footing
        // exists. Never change the route map until construction completes.
        public readonly int ReportedClearance(DuelView view)
        {
            if (Cable) return RidgeMap.CableHalfWidth;
            if (!Open && Builder!=0 && (Side==view.Seat || Seen))
                foreach (var actor in view.Units)
                    if (actor.Id==Builder && actor.Seat==Side && actor.Kind==Hull.Shuttle)
                        return RidgeMap.CableHalfWidth;
            return LaneHalfWidth;
        }
    }

    public sealed partial class Duel
    {
        // The survey is immutable. Replace a map only when connectivity
        // changes. Neither issuing orders nor reading a view can reveal a cut.
        private RidgeMap? physicalSpans;
        private readonly RidgeMap?[] reports = new RidgeMap?[RidgeMap.Players];
        private readonly RidgePassage?[,] lastSpan = new RidgePassage?[RidgeMap.Players, RidgeMap.MaxPassages];
        private readonly int[] damageToSpan = new int[RidgeMap.MaxPassages];
        private readonly int[] spanVolley = new int[RidgeMap.MaxPassages];
        private readonly int[] fallAt = new int[RidgeMap.MaxPassages];
        private readonly int[] sawBreak = new int[RidgeMap.Players];
        private RidgeMap CurrentPassages => physicalSpans ?? layout;
        private RidgeMap TravelFor(int seat) => reports[seat] ?? layout;
        private bool PassageHazard(int seat, int span) => lastSpan[seat, span]?.Warning > 0;

        private bool SeeSpan(int seat, int i)
        {
            // The visible edge of the missing section suffices, even at
            // minimum sight. Water is impassable but does not occlude it.
            if(layout.Wilds && i>=2 && (CurrentPassages.BuiltMask&(1<<i))==0) return !Config.Fog;
            int y = CurrentPassages.SpanY(i), r = RidgeMap.GapHalf(i);
            return RidgeVisible(seat, OriginX, y) || RidgeVisible(seat, OriginX - r, y) ||
                RidgeVisible(seat, OriginX + r, y);
        }

        private RidgePassage SurveySpan(int i, bool seen)
        {
            bool open = (seen ? CurrentPassages : layout).Open(i);
            int hp = Config.SpanHP;
            return new RidgePassage
            {
                Seen = seen, Open = open, Y=(seen?CurrentPassages:layout).SpanY(i),
                Built=((seen?CurrentPassages:layout).BuiltMask&(1<<i))!=0, Maximum = hp, Side = -1,
                Cable=(seen?CurrentPassages:layout).Cable(i),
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
            Span<int> sites=stackalloc int[layout.SpanCount];
            for (int seat = 0; seat < RidgeMap.Players; seat++)
            {
                var known=TravelFor(seat);
                int mask=known.OpenMask, built=known.BuiltMask, cables=known.CableMask;
                ulong cleared=known.ClearedMask;
                ulong changedTrees=CurrentPassages.ClearedMask&~cleared;
                if(changedTrees!=0)
                    for(int id=RidgeFeature.Fixed;id<RidgeFeature.Limit;id++)
                        if((changedTrees&(1UL<<id))!=0 && (witnessed[seat,id]==RidgeFeature.Strength(Config,id) || SeesFeature(seat,id)))
                        {
                            witnessed[seat,id]=siteHits[id];
                            cleared|=1UL<<id;
                        }
                bool changed = false;
                for (int i = 0; i < layout.SpanCount; i++)
                {
                    sites[i]=known.SpanY(i);
                    int bit = 1 << i;
                    if ((sawBreak[seat] & bit) == 0 && !SeeSpan(seat, i)) continue;
                    var report = SurveySpan(i, true);
                    changed |= PassageHazard(seat, i) != (report.Warning > 0);
                    lastSpan[seat, i] = report;
                    if(report.Built) built|=bit;
                    cables=report.Cable ? cables|bit : cables&~bit;
                    sites[i]=report.Y;
                    mask = report.Open ? mask | bit : mask & ~bit;
                }
                sawBreak[seat] = 0;
                var observed = known.WithReportedWorks(mask,sites,built,cleared,cables);
                reports[seat] = observed;
                // A newly spotted deck, even a collapsed one, can invalidate
                // a proposal on the other strip. A paused sight edit can do
                // this without a movement tick. Release only this seat's job.
                if (observed != known)
                    foreach (var u in units)
                        if (u.Seat == seat && u.State == Work.Engineer && u.Span >= 0 &&
                            (RidgeBridgePermit.Unavailable(observed, u.Span, u.SpanSite) ||
                             RidgeBridgePermit.Full(observed, u.Span, u.SpanLimit)))
                            WorkUnavailable(u);
                if (changed || observed!=known) PassageReplan(seat);
            }
        }

        private void ChangeSpan(int span, bool open, int? site=null, bool cable=false)
        {
            if (CurrentPassages.Open(span) == open) return;
            int bit = 1 << span, mask = CurrentPassages.OpenMask;
            physicalSpans=CurrentPassages.WithGround(open?mask|bit:mask&~bit,span,
                site??CurrentPassages.SpanY(span),CurrentPassages.ClearedMask,cable);
            fallAt[span] = spanVolley[span] = damageToSpan[span] = 0;
            if (open) return;
            // Resolve deck risk at the same rounded centre and inclusive
            // boundary as the new collision map. Bank traffic stays put.
            foreach (var actor in units)
            {
                if (actor.Health <= 0 || !RidgeStats.Mobile(actor.Kind) || RidgeStats.Marine(actor.Kind) ||
                    Math.Abs(Round(actor.X) - OriginX) > RidgeMap.GapHalf(span) ||
                    Math.Abs(Round(actor.Y) - CurrentPassages.SpanY(span)) > CurrentPassages.LaneClearance(span)) continue;
                sawBreak[actor.Seat] |= bit;
                actor.Health = 0;
            }
        }

        private void LeaveEngineering(Unit u)
        {
            u.Span = u.SpanBank = -1;
            u.SpanLimit = 0;
            if (u.State == Work.Breach || u.State == Work.Engineer) u.State = Work.Idle;
        }

        private void AbortEngineering(Unit u)
        {
            if (u.Span < 0) return;
            RidgeStop(u);
            ReleaseTask(u);
        }

        private void WorkUnavailable(Unit u)
        {
            AbortEngineering(u);
            // The worker can report a failed approach or handoff. Never
            // identify a competing crew, a hidden deck or its alignment.
            u.Standby = Standby.NoLane;
        }

        private RidgeBridgePermit PermitFor(int seat, int span)
        {
            // Only an owned assignment blocks a second dispatch. Never use
            // CurrentPassages or an opponent's order to answer a permit query.
            var bookings = new RidgeBridgePermit.Bookings();
            foreach (var actor in units)
            {
                if (actor.Seat == seat && actor.State == Work.Engineer && actor.Span >= 0)
                    bookings.Add(span,actor.Span,actor.Id,actor.SpanSite);
                if (actor.Seat==seat && actor.Kind==Hull.Worker && actor.State==Work.Build &&
                    actor.Foundation<0 && layout.FreeBanks && RidgeBridgePermit.IsField(span))
                    bookings.AddLot(actor.Id,seat,actor.PlannedKind,actor.PlannedX,actor.PlannedY);
                if(actor.Seat==seat && actor.Kind==Hull.Mover && layout.FreeBanks && RidgeBridgePermit.IsField(span))
                    bookings.AddFreight(seat,actor.Detail);
                if(actor.Seat==seat && layout.FreeBanks && RidgeBridgePermit.IsField(span) && AssemblyLot(actor,out var area))
                    bookings.AddLot(area);
            }
            return new RidgeBridgePermit(TravelFor(seat), span, Config, sides[seat], seat,
                stock[seat], bookings);
        }

        // Check sight before consulting a private warning or a physical
        // change. Empty magazines skip the combat loop, but never this
        // check in EngineeringStep. Losing the spotter cancels either way.
        private bool BreachPresent(int seat,int span,int y) =>
            RidgeVisible(seat,OriginX,y) && CurrentPassages.SpanY(span)==y &&
            CurrentPassages.Open(span) && fallAt[span]==0;

        private bool EngineeringOrder(Unit u, Directive o)
        {
            int i = o.X;
            if ((uint)i >= layout.SpanCount || !RidgeStanding.Valid(o.Action, o.Unit, i, o.Y)) return false;
            int bank = RidgeBridgePermit.BankOf(u.X);
            int site;
            if (o.Action == Maneuver.Breach)
            {
                // A scout can spot the target. The gun still needs a
                // personal in-range line of fire before it spends a shot.
                site = TravelFor(u.Seat).SpanY(i);
                if (!RidgeBridgePermit.Gun(u.Kind, u.Speed, u.Damage) ||
                    !BreachPresent(u.Seat,i,site)) return false;
                if (u.State == Work.Breach && u.Span == i) return true;
                int reach = LiveReach(u);
                if (RidgeSees(u, OriginX, site, reach)) RidgeStop(u);
                else
                {
                    int stand = Math.Min(reach - 1, Math.Abs(layout.Approach(i, bank).X - OriginX));
                    if (!RidgeRoute(u, OriginX + (bank == 0 ? -stand : stand), site)) return false;
                }
                ReleaseTask(u);
                u.State = Work.Breach;
            }
            else
            {
                var permit = PermitFor(u.Seat, i);
                if (!permit.Equipped(u.Kind,u.Speed,u.Cargo,u.Scrap,u.AmmoPack,u.Detail) ||
                    !permit.TryWork(o, u.Escrow, out site)) return false;
                if (permit.Assigned) return true;
                if (u.Kind==Hull.Shuttle && !Surveyed(u.Seat,layout.Approach(i,bank).X,site)) return false;
                if (!RidgeRoute(u, RidgeBridgePermit.StandX(layout,i,bank,u.Kind), site)) return false;
                ReleaseTask(u);
                stock[u.Seat] -= permit.Alloy;
                u.SpanLimit = Config.OuterLimit;
                u.Escrow = permit.Alloy;
                u.WorkTicks = u.ConstructionTicks = permit.Ticks;
                u.State = Work.Engineer;
            }
            u.Duty = Duty.Off;
            u.SpanSite = site;
            u.Span = i;
            u.SpanBank = bank;
            return true;
        }

        // Called once per armed actor after the ordinary cooldown decrement.
        // Return true to consume this actor's target selection for the tick.
        private bool BreachVolley(Unit u)
        {
            if (u.State != Work.Breach || u.Span < 0) return false;
            int i = u.Span, y = u.SpanSite;
            if (!BreachPresent(u.Seat,i,y))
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

        // Physical building handoff only. A hidden worker en route never
        // claims ground. An installed first section holds its clear approach.
        private bool MeetsActiveBridge(RidgeSite site)
        {
            if (!CurrentPassages.FreeBanks) return false;
            foreach (var u in units)
                if (u.State==Work.Engineer && u.Health>0 && u.Span>=2 &&
                    u.WorkTicks<u.ConstructionTicks && RidgeMap.MeetsLanding(u.SpanSite,site))
                    return true;
            return false;
        }

        // Only physical contact can stall a specialist. The opponent's
        // unseen order or intended destination never reserves an anchorage.
        private bool ContestedLanding(Unit u)
        {
            foreach (var rival in units)
            {
                if (rival.Seat==u.Seat || rival.Health<=0 || !RidgeStats.Mobile(rival.Kind) ||
                    RidgeStats.Marine(rival.Kind)) continue;
                int radius=RidgeConvoy.Radius(rival.Kind);
                var footprint=new RidgeSite(rival.Id,rival.Seat,rival.Kind,Round(rival.X),Round(rival.Y),radius,radius);
                if (RidgeMap.MeetsLanding(u.SpanSite,footprint)) return true;
            }
            return false;
        }

        private void EngineerAtBank(Unit u)
        {
            int i = u.Span;
            int x=RidgeBridgePermit.StandX(layout,i,u.SpanBank,u.Kind);
            if (Distance2(u, x, u.SpanSite) > 1)
            {
                // A visible facility can also close access between updates
                // to the passage mask. Never query physical occupancy here.
                if (!(u.Path?.Count > 0) ||
                    RidgeBridgePermit.Unavailable(TravelFor(u.Seat),i,u.SpanSite)) WorkUnavailable(u);
                return;
            }
            // One physical handoff per crossing, including the original
            // bridges. Ordinary travel does not claim a site. When the
            // live limit drops, an older paid outer order keeps its slot
            // against a new lower-limit order, even while travelling.
            // Resolve only here, never on a remote reservation request.
            int occupied = 0;
            bool overlaps = false;
            if (u.WorkTicks == u.ConstructionTicks)
                foreach (var other in units)
                {
                    if (other.Health<=0 || other.State!=Work.Engineer || other.Span<0) continue;
                    bool earlierTerms = RidgeMap.IsOuter(i) && RidgeMap.IsOuter(other.Span) &&
                        other.SpanLimit>u.SpanLimit && other.Escrow>0;
                    if (other.WorkTicks<other.ConstructionTicks || earlierTerms)
                        occupied |= 1 << other.Span;
                    // Distinct free permits can intersect physically. An
                    // unseen walking crew does not reserve a piece of bank.
                    if (CurrentPassages.FreeBanks && i>=2 && other.Span>=2 && other.WorkTicks<other.ConstructionTicks &&
                        RidgeMap.DecksOverlap(u.SpanSite,other.SpanSite)) overlaps=true;
                }
            if (overlaps || (occupied & (1 << i)) != 0 ||
                CurrentPassages.FreeBanks && RidgeBridgePermit.IsField(i) && ReservedLanding(u.SpanSite) ||
                RidgeBridgePermit.Unavailable(CurrentPassages, i, u.SpanSite) ||
                RidgeBridgePermit.Full(CurrentPassages, i, u.SpanLimit, occupied))
            {
                WorkUnavailable(u);
                return;
            }
            // Loss of the survey or a contested anchor pauses the reels.
            // Paid sections stay in place. Before the first section the
            // escrow remains refundable and nobody has claimed the site.
            if (u.Kind!=Hull.Worker)
            {
                if (u.Kind==Hull.Shuttle && !Surveyed(u.Seat,layout.Approach(i,u.SpanBank).X,u.SpanSite) ||
                    ContestedLanding(u))
                {
                    u.Standby=Standby.Unsafe;
                    return;
                }
                u.Standby=Standby.Ready;
            }
            // Stop, death and reassignment after handoff lose materials.
            // Cancelling before a deck opens releases its unfinished site.
            u.Escrow = 0;
            if (--u.WorkTicks > 0) return;
            ChangeSpan(i,true,u.SpanSite,u.Kind==Hull.Shuttle);
            sawBreak[u.Seat]|=1<<i;
            RidgeCredit(u);
            AbortEngineering(u);
        }

        private void EngineeringStep()
        {
            for (int i = 0; i < layout.SpanCount; i++)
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
                if (u.Health <= 0 || u.State == Work.Breach && !BreachPresent(u.Seat,u.Span,u.SpanSite))
                    AbortEngineering(u);
                else if (u.State == Work.Engineer) EngineerAtBank(u);
            }
            ObservePassages();
        }

        private void EngineeringView(DuelView v,bool all)
        {
            v.Layout = all ? CurrentPassages : TravelFor(v.Seat);
            v.Passages = new RidgePassage[layout.SpanCount];
            int mask=0,built=0,cables=0;
            Span<int> sites=stackalloc int[layout.SpanCount];
            for (int i = 0; i < v.Passages.Length; i++)
            {
                bool seen = all || SeeSpan(v.Seat, i);
                var info = seen ? SurveySpan(i, true) : lastSpan[v.Seat, i] ?? SurveySpan(i, false);
                info.Seen = seen;
                v.Passages[i] = info;
                if (info.Open) mask|=1<<i;
                if (info.Built) built|=1<<i;
                if (info.Cable) cables|=1<<i;
                sites[i]=info.Y;
            }
            ulong cleared=v.Layout.ClearedMask;
            if(layout.Wilds)
                for(int id=RidgeFeature.Fixed;id<v.Features.Length;id++)
                    if(v.Features[id].Health==0 && RidgeFeature.Exists(layout,id))cleared|=1UL<<id;
            v.Layout=v.Layout.WithReportedWorks(mask,sites,built,cleared,cables);
            foreach (var c in v.Units)
            {
                if (!RidgeBridgePermit.Builder(c.Kind) && c.State != Work.Breach) continue;
                var u = Find(c.Id);
                if (u == null || u.Span < 0) continue;
                if (all || c.Seat == v.Seat) c.Span = u.Span;
                if (u.State != Work.Engineer) continue;
                // Opposing crews can work on different unseen strips in
                // the same tick. Seeing a worker does not let its proposal
                // overwrite a footing already known to this recipient.
                if (RidgeBridgePermit.Unavailable(v.Layout, u.Span, u.SpanSite)) continue;
                ref var info = ref v.Passages[u.Span];
                if (!all && u.Seat != v.Seat)
                {
                    // The seat view has already filtered this worker by
                    // sight. Also require the span itself and actual work.
                    if (info.Builder == 0 && u.WorkTicks < u.ConstructionTicks &&
                        (info.Seen || layout.Wilds && u.Span>=2 && RidgeVisible(v.Seat,OriginX,u.SpanSite)))
                    {
                        info.Seen=true;
                        info.LastSeen=Tick;
                        info.Y=u.SpanSite;
                        info.Side = u.Seat;
                        info.Builder = u.Id;
                    }
                    continue;
                }
                info.Y=u.SpanSite;
                info.Side = u.Seat;
                info.Builder = u.Id;
                info.Left = u.WorkTicks;
                info.Total = u.ConstructionTicks;
            }
        }
    }
}
