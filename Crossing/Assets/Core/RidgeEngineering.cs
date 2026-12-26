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
        public int Y, FarY;
        public int Health, Maximum, Warning, Left, Total, Builder, Side, LastSeen;

        // Pending proposals can show their width before a physical footing
        // exists. Never change the route map until construction completes.
        public readonly int ReportedClearance(DuelView view)
        {
            if (Cable) return RidgeMap.CableHalfWidth;
            if (Built && view.Layout.FreeSpans) return LaneHalfWidth;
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
        private readonly RidgeMap?[] reports;
        // The old state codec stores exactly five entries even on the three-
        // passage survey. Choose the backing length after layout is assigned.
        private int PassageCapacity => Math.Max(RidgeMap.LegacyMaxPassages,layout.SpanCount);
        private RidgePassage?[,]? history;
        private int[]? bridgeDamage,bridgeVolley,bridgeFalls;
        private RidgePassage?[,] lastSpan => history ??= new RidgePassage?[SeatCount,PassageCapacity];
        private int[] damageToSpan => bridgeDamage ??= new int[PassageCapacity];
        private int[] spanVolley => bridgeVolley ??= new int[PassageCapacity];
        private int[] fallAt => bridgeFalls ??= new int[PassageCapacity];
        private readonly int[] sawBreak;
        private RidgeMap CurrentPassages => physicalSpans ?? layout;
        private RidgeMap TravelFor(int seat) => reports[seat] ?? layout;
        private bool PassageHazard(int seat, int span) => lastSpan[seat, span]?.Warning > 0;

        private static (int X,int Y) SpanPoint(RidgeMap physical,int i,int edge)
        {
            int x=OriginX+edge*RidgeMap.GapHalf(i);
            return (x,edge==0 ? physical.SpanY(i) : Round(physical.SpanYAt(i,x)));
        }

        private bool SeeSpan(int seat,int i,MapSight sight)
        {
            // The visible edge of the missing section suffices, even at
            // minimum sight. Water is impassable but does not occlude it.
            if(layout.Wilds && i>=2 && (CurrentPassages.BuiltMask&(1<<i))==0) return !Config.Fog;
            for(int k=0;k<3;k++)
            {
                var p=SpanPoint(CurrentPassages,i,k==2 ? 1 : -k);
                if(SeesPoint(seat,p.X,p.Y,sight)) return true;
            }
            return false;
        }

        private RidgePassage SurveySpan(int i, bool seen)
        {
            bool open = (seen ? CurrentPassages : layout).Open(i);
            int hp = Config.SpanHP;
            return new RidgePassage
            {
                Seen=seen, Open=open, Y=(seen?CurrentPassages:layout).SpanNearY(i),
                FarY=(seen?CurrentPassages:layout).SpanFarY(i),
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
            var sensors=PrepareSensors();
            var sight=new MapSight(sensors,stackalloc uint[sensors?.Words ?? 0]);
            Span<int> sites=stackalloc int[layout.SpanCount];
            Span<int> farSites=stackalloc int[layout.FreeSpans ? layout.SpanCount : 0];
            for (int seat = 0; seat < SeatCount; seat++)
            {
                if(!InPlay(seat)) continue;
                var known=TravelFor(seat);
                int mask=known.OpenMask, built=known.BuiltMask, cables=known.CableMask;
                ulong cleared=known.ClearedMask;
                ulong changedTrees=CurrentPassages.ClearedMask&~cleared;
                if(changedTrees!=0)
                    for(int id=RidgeFeature.Fixed;id<RidgeFeature.Limit;id++)
                        if((changedTrees&(1UL<<id))!=0 && (witnessed[seat,id]==RidgeFeature.Strength(Config,id) || SeesFeature(seat,id,sight)))
                        {
                            witnessed[seat,id]=siteHits[id];
                            cleared|=1UL<<id;
                        }
                int warningChanges = 0;
                for (int i = 0; i < layout.SpanCount; i++)
                {
                    sites[i]=known.SpanNearY(i);
                    if(layout.FreeSpans) farSites[i]=known.SpanFarY(i);
                    int bit = 1 << i;
                    if ((sawBreak[seat] & bit) == 0 && !SeeSpan(seat,i,sight)) continue;
                    var report = SurveySpan(i, true);
                    if (PassageHazard(seat, i) != (report.Warning > 0)) warningChanges |= bit;
                    lastSpan[seat, i] = report;
                    if(report.Built) built|=bit;
                    cables=report.Cable ? cables|bit : cables&~bit;
                    sites[i]=report.Y;
                    if(layout.FreeSpans) farSites[i]=report.FarY;
                    mask = report.Open ? mask | bit : mask & ~bit;
                }
                sawBreak[seat] = 0;
                var observed = known.WithReportedWorks(mask,sites,built,cleared,cables,farSites);
                reports[seat] = observed;
                // A newly spotted deck, even a collapsed one, can invalidate
                // a proposal on the other strip. A paused sight edit can do
                // this without a movement tick. Release only this seat's job.
                if (observed != known)
                    foreach (var u in units)
                        if (u.Seat==seat && u.State==Work.Engineer && u.Span>=0)
                        {
                            SeparateBridgeRow(u,observed,0);
                            if (ConflictingBridge(observed,u) || RidgeBridgePermit.Full(observed,u.Span,u.SpanLimit))
                                WorkUnavailable(u);
                        }
                if (warningChanges!=0 || observed!=known) PassageReplan(seat,known,warningChanges);
            }
        }

        private void ChangeSpan(int span,bool open,int? site=null,bool cable=false,int? farY=null)
        {
            if (CurrentPassages.Open(span) == open) return;
            int bit = 1 << span, mask = CurrentPassages.OpenMask;
            physicalSpans=CurrentPassages.WithGround(open?mask|bit:mask&~bit,span,
                site??CurrentPassages.SpanNearY(span),CurrentPassages.ClearedMask,
                cable && (!layout.FreeSpans || (CurrentPassages.BuiltMask&bit)==0),
                farY??CurrentPassages.SpanFarY(span));
            fallAt[span] = spanVolley[span] = damageToSpan[span] = 0;
            if (open) return;
            // Resolve deck risk at the same rounded centre and inclusive
            // boundary as the new collision map. Bank traffic stays put.
            foreach (var actor in units)
            {
                if (actor.Health <= 0 || !RidgeStats.Mobile(actor.Kind) || RidgeStats.Marine(actor.Kind) ||
                    !CurrentPassages.OnFailedSection(span,actor.MapX,actor.MapY)) continue;
                sawBreak[actor.Seat] |= bit;
                actor.Health = 0;
            }
        }

        private void LeaveEngineering(Unit u)
        {
            u.Span = u.SpanBank = -1;
            u.SpanLimit = 0;
            u.SpanFarY = 0;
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
            if(layout.FreeSpans) return RidgeBridgePermit.Preview(new RuleQuery(this,seat),span);
            var bookings = new RidgeBridgePermit.Bookings();
            foreach (var actor in units)
            {
                if (actor.Seat == seat && actor.State == Work.Engineer && actor.Span >= 0)
                    bookings.Add(span,actor.Span,actor.Id,actor.SpanSite,actor.SpanSite,true);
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
            InPlay(seat) && RidgeVisible(seat,OriginX,y) && CurrentPassages.SpanY(span)==y &&
            CurrentPassages.Open(span) && fallAt[span]==0;

        private bool BridgeSurveyed(int seat,int span,int bank,int west,int east) =>
            RidgeBridgePermit.SurveyPair(layout,span,bank,west,east,(Game:this,Seat:seat),
                (source,x,y)=>source.Game.Surveyed(source.Seat,x,y));

        private bool EngineeringOrder(Unit u, Directive o)
        {
            int i = o.X;
            if (!InPlay(u.Seat) || (uint)i>=layout.SpanCount || !RidgeStanding.Valid(o.Action,o.Unit,i,o.Y) ||
                !RidgeBridgePermit.Shape(layout,o)) return false;
            int bank = RidgeBridgePermit.BankOf(u.X);
            int site,farY;
            if (o.Action == Maneuver.Breach)
            {
                // A scout can spot the target. The gun still needs a
                // personal in-range line of fire before it spends a shot.
                site = TravelFor(u.Seat).SpanY(i);
                farY = TravelFor(u.Seat).SpanFarY(i);
                if (!RidgeBridgePermit.Gun(u.Kind, u.Speed, u.Damage) ||
                    !BreachPresent(u.Seat,i,site)) return false;
                if (u.State == Work.Breach && u.Span == i) return true;
                int reach = LiveReach(u);
                if (RidgeSees(u, OriginX, site, reach)) RidgeStop(u);
                else
                {
                    var known=TravelFor(u.Seat);
                    int stand=Math.Min(reach-1,Math.Abs(layout.Approach(i,bank).X-OriginX));
                    int y=site;
                    if(known.FreeSpans)
                    {
                        // A short-range gun may have to enter the deck.
                        // Project the firing stand along the actual lane.
                        double slope=(known.SpanFarY(i)-known.SpanNearY(i))/(2d*Bank);
                        stand=(int)Math.Floor((reach-2)/Math.Sqrt(1+slope*slope));
                        stand=Math.Min(stand,Bank);
                        y=Round(known.SpanYAt(i,OriginX+(bank==0 ? -stand : stand)));
                    }
                    if (!RidgeRoute(u,OriginX+(bank==0 ? -stand : stand),y)) return false;
                }
                ReleaseTask(u);
                u.State = Work.Breach;
            }
            else
            {
                var permit = PermitFor(u.Seat, i);
                if (!permit.Equipped(u.Kind,u.Speed,u.Cargo,u.Scrap,u.AmmoPack,u.Detail) ||
                    !permit.TryWork(o,u.Escrow,out site,out farY)) return false;
                if (permit.Assigned) return true;
                if (u.Kind==Hull.Shuttle && !BridgeSurveyed(u.Seat,i,bank,site,farY)) return false;
                bool route=ApproachBridge(u,i,bank,site,farY);
                if(!route && !layout.FreeSpans) return false;
                ReleaseTask(u);
                if(!route) HoldEngineering(u,bank,site,farY);
                stock[u.Seat] -= permit.Alloy;
                u.SpanLimit = RidgeBridgePermit.Limit(layout,Config);
                u.Escrow = permit.Alloy;
                u.WorkTicks = u.ConstructionTicks = permit.Ticks;
                u.State = Work.Engineer;
            }
            u.Duty = Duty.Off;
            u.SpanSite = site;
            if(layout.FreeSpans) u.SpanFarY=farY;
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

        // Only the physical installation can hold a lot. A worker en route
        // has a refundable ticket. Traffic can still block either approach.
        partial void LandingVisit();
        private bool MeetsActiveBridge(RidgeSite site)
        {
            if (!CurrentPassages.FreeBanks) return false;
            bool Occupied(Unit u)
            {
                LandingVisit();
                return u.State==Work.Engineer && u.Health>0 && u.Span>=2 &&
                    u.WorkTicks<u.ConstructionTicks && (layout.FreeSpans ?
                        RidgeMap.MeetsLanding(u.SpanSite,u.SpanFarY,site) : RidgeMap.MeetsLanding(u.SpanSite,site));
            }
            // A removal invalidates every group. Retain the direct test
            // until normal roster preparation has re-established order.
            if(candidates?.Blockers!=false && units.BridgeCrews is { } crews)
            {
                foreach(var u in crews) if(Occupied(u)) return true;
            }
            else foreach(var u in units) if(Occupied(u)) return true;
            return false;
        }

        // Physical contact can stall a crew. An opponent's unseen order or
        // intended destination never reserves an anchorage.
        private bool ContestedLanding(Unit u)
        {
            foreach (var rival in units)
            {
                if (rival==u || rival.Health<=0 || !RidgeStats.Mobile(rival.Kind) ||
                    RidgeStats.Marine(rival.Kind)) continue;
                if(layout.FreeSpans)
                {
                    if(Math.Abs(rival.X-OriginX)>Bank+RidgeMap.BridgeHalfWidth+Scale.Sweep(rival.Kind) ||
                        Math.Abs(rival.Y-u.SpanSite)>Math.Abs(u.SpanFarY-u.SpanSite)+
                            RidgeMap.BridgeHalfWidth+Scale.Sweep(rival.Kind)) continue;
                    var size=Scale.For(sides[rival.Seat],rival.Kind);
                    var body=new RidgeSite(rival.Id,rival.Seat,rival.Kind,rival.MapX,rival.MapY,
                        size.HalfX,size.HalfY,rival.Heading,true,Scale,BankOf(rival.Seat));
                    if(RidgeMap.MeetsLanding(u.SpanSite,u.SpanFarY,body)) return true;
                    continue;
                }
                if (rival.Seat==u.Seat) continue;
                int radius=Scale.Radius(rival.Kind);
                var footprint=new RidgeSite(rival.Id,rival.Seat,rival.Kind,rival.MapX,rival.MapY,radius,radius,bank:BankOf(rival.Seat));
                if (RidgeMap.MeetsLanding(u.SpanSite,footprint)) return true;
            }
            return false;
        }

        private void EngineerAtBank(Unit u)
        {
            int i = u.Span;
            int x=RidgeBridgePermit.StandX(layout,i,u.SpanBank,u.Kind);
            if(layout.FreeSpans)
            {
                if(!AtBridgeStand(u)) return;
            }
            else if (Distance2(u, x, u.SpanSite) > 1)
            {
                // A visible facility can also close access between updates
                // to the passage mask. Never query physical occupancy here.
                if (!(u.Path?.Count > 0) ||
                    ConflictingBridge(TravelFor(u.Seat),u)) WorkUnavailable(u);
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
                        RidgeMap.DecksOverlap(u.SpanSite,OtherEnd(u),other.SpanSite,OtherEnd(other))) overlaps=true;
                }
            if(!overlaps)
            {
                SeparateBridgeRow(u,CurrentPassages,occupied);
                i=u.Span;
            }
            if (overlaps || (occupied & (1 << i)) != 0 ||
                CurrentPassages.FreeBanks && !layout.FreeSpans && RidgeBridgePermit.IsField(i) && ReservedLanding(u.SpanSite) ||
                ConflictingBridge(CurrentPassages,u) ||
                RidgeBridgePermit.Full(CurrentPassages, i, u.SpanLimit, occupied))
            {
                WorkUnavailable(u);
                return;
            }
            // Loss of the survey or a contested anchor pauses the reels.
            // Paid sections stay in place. Before the first section the
            // escrow remains refundable and nobody has claimed the site.
            if (u.Kind!=Hull.Worker || layout.FreeSpans)
            {
                if (u.Kind==Hull.Shuttle && !BridgeSurveyed(u.Seat,i,u.SpanBank,u.SpanSite,OtherEnd(u)) ||
                    layout.FreeSpans && ObstructedBridge(u) || ContestedLanding(u))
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
            ChangeSpan(i,true,u.SpanSite,u.Kind==Hull.Shuttle,OtherEnd(u));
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
            var active=dueWork.Field(this,spans:true);
            for(int row=active.Next();row>=0;row=active.Next())
            {
                DueVisit(RidgePhase.Engineering);
                var u=units[row];
                if (u.Span < 0) continue;
                if (!InPlay(u.Seat) || u.Health <= 0 || u.State == Work.Breach && !BreachPresent(u.Seat,u.Span,u.SpanSite))
                    AbortEngineering(u);
                else if (u.State == Work.Engineer) EngineerAtBank(u);
            }
            ObservePassages();
        }

        // A route and a full report use the same last-seen spans and
        // clearings. Builder overlays below never move the route map.
        private RidgeMap ReportedPassages(int seat,bool all,ReportRows<RidgePassage>? passages,
            ReportRows<RidgeFeature>? features,out int warnings,MapSight sight=default)
        {
            var map=all ? CurrentPassages : TravelFor(seat);
            warnings=0;
            var survey=new PassageSurvey(stackalloc int[layout.SpanCount],
                stackalloc int[layout.FreeSpans ? layout.SpanCount : 0]);
            for(int i=0;i<layout.SpanCount;i++)
            {
                var info=ReportedSpan(seat,i,all,sight);
                survey.Put(i,info);
                if(passages!=null) passages[i]=info;
                if(info.Warning>0) warnings|=1<<i;
            }
            ulong cleared=map.ClearedMask;
            if(layout.Wilds)
                for(int id=RidgeFeature.Fixed;id<RidgeFeature.Limit;id++)
                {
                    if((cleared&(1UL<<id))!=0 || !RidgeFeature.Exists(layout,id)) continue;
                    // If both possible readings show a standing grove, a
                    // route has no need to query sight at the grove.
                    if(features==null && Math.Max(siteHits[id],witnessed[seat,id])<RidgeFeature.Strength(Config,id))
                        continue;
                    if((features!=null ? features[id] : ReportedFeature(seat,all,id,sight)).Health==0)
                        cleared|=1UL<<id;
                }
            return survey.Apply(map,cleared);
        }

        // Live and frozen reports accumulate the same bounded bridge masks
        // while selecting each span. No second passage array or traversal.
        private ref struct PassageSurvey
        {
            private readonly Span<int> sites,farSites;
            private int mask,built,cables;

            internal PassageSurvey(Span<int> sites,Span<int> farSites)
            {
                this.sites=sites;
                this.farSites=farSites;
                mask=built=cables=0;
            }

            internal void Put(int i,in RidgePassage info)
            {
                if(info.Open) mask|=1<<i;
                if(info.Built) built|=1<<i;
                if(info.Cable) cables|=1<<i;
                sites[i]=info.Y;
                if(!farSites.IsEmpty) farSites[i]=info.FarY;
            }

            internal RidgeMap Apply(RidgeMap map,ulong cleared) =>
                map.WithReportedWorks(mask,sites,built,cleared,cables,farSites);
        }

        private RidgePassage ReportedSpan(int seat,int i,bool all,MapSight sight)
        {
            bool seen=all || SeeSpan(seat,i,sight);
            var info=seen ? SurveySpan(i,true) : lastSpan[seat,i] ?? SurveySpan(i,false);
            info.Seen=seen;
            return info;
        }

        internal bool RuleSurveyed(int seat,int x,int y) => Surveyed(seat,x,y);

        internal ReportRows<RidgePassage> RulePassages(int seat,RidgeMap known)
        {
            ReportRows<RidgePassage> passages=new RidgePassage[layout.SpanCount];
            for(int i=0;i<passages.Length;i++) passages[i]=ReportedSpan(seat,i,false,default);
            // A live rule has no publication membership to consult.
            OverlayBuilders(known,seat,false,passages,null,units,true);
            passages.Close(true);
            return passages;
        }

        // Builder order is roster order. For a live publication the
        // producer supplies one compact list shared by all ground surveys.
        private RidgeMap EngineeringSurvey(int seat,bool all,MapSight sight,ReportRows<RidgePassage> passages,
            ReportRows<RidgeFeature> features,DuelView? direct,System.Collections.Generic.IReadOnlyList<Unit> builders)
        {
            var terrain=ReportedPassages(seat,all,passages,features,out _,sight);
            OverlayBuilders(terrain,seat,all,passages,direct,builders,false,sight);
            return terrain;
        }

        private void OverlayBuilders(RidgeMap terrain,int seat,bool all,ReportRows<RidgePassage> passages,
            DuelView? direct,System.Collections.Generic.IReadOnlyList<Unit> builders,bool liveRule,MapSight sight=default)
        {
            // Only a crew at work can overlay a passage. Keep roster order
            // and require its exact ID in this cut before exposing progress.
            for(int i=0;i<builders.Count;i++)
            {
                if(sight.Cost!=null) sight.Cost.Builders++;
                var u=builders[i];
                if (u.Span<0 || u.State!=Work.Engineer || !RidgeBridgePermit.Builder(u.Kind)) continue;
                if (!all && u.Seat!=seat && !(liveRule ? RuleVisible(seat,u) :
                    direct!=null ? direct.ReportedContact(u.Id)!=null : KnowsActor(seat,u.Id))) continue;
                // Opposing crews can work on different unseen strips in
                // the same tick. Seeing a worker does not let its proposal
                // overwrite a footing already known to this recipient.
                if (ConflictingBridge(terrain,u)) continue;
                var row=new BuilderFact(u,OtherEnd(u));
                var info=passages[u.Span];
                bool own=all || u.Seat==seat;
                bool seen=own || info.Seen || layout.Wilds && u.Span>=2 && row.Started &&
                    info.Builder==0 && SeesPoint(seat,OriginX,row.Middle,sight);
                row.Apply(ref info,own,seen,Tick);
                passages[u.Span]=info;
            }
        }

        private readonly struct BuilderFact
        {
            internal readonly int Id,Seat,Span,Y,Far,Left,Total;
            internal BuilderFact(Unit u,int far)
            {
                Id=u.Id; Seat=u.Seat; Span=u.Span; Y=u.SpanSite; Far=far;
                Left=u.WorkTicks; Total=u.ConstructionTicks;
            }
            internal bool Started => Left<Total;
            internal int Middle => Y+(Far-Y)/2;
            internal void Apply(ref RidgePassage info,bool own,bool seen,int tick)
            {
                if(!own)
                {
                    if(info.Builder!=0 || !Started || !seen) return;
                    info.Seen=true;
                    info.LastSeen=tick;
                }
                else { info.Left=Left; info.Total=Total; }
                info.Y=Y; info.FarY=Far; info.Side=Seat; info.Builder=Id;
            }
        }
    }

    internal readonly partial struct RuleQuery
    {
        // One small span row per crossing. Borrow the authorized map already
        // resolved by the query and never inspect the physical map for crews.
        internal ReportRows<RidgePassage> Passages =>
            game!=null ? game.RulePassages(Seat,Layout) : view!.Passages;
        internal bool BridgeSurveyed(int x,int y) =>
            game!=null ? game.RuleSurveyed(Seat,x,y) : RidgeActions.Surveyed(view!,x,y);
    }
}
