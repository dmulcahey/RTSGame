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
        public readonly int ReportedClearance(DuelView view,int span)
        {
            if (Cable) return RidgeMap.CableHalfWidth;
            if (Built) return view.Layout.LaneClearance(span);
            if (!Open && Builder!=0 && (Side==view.Seat || Seen))
                foreach (var actor in view.Units)
                    if (actor.Id==Builder && actor.Seat==Side && actor.Kind==Hull.Shuttle)
                        return RidgeMap.CableHalfWidth;
            return view.Layout.LaneClearance(span);
        }
    }

    public sealed partial class Duel
    {
        // The survey is immutable. Replace a map only when connectivity
        // changes. Neither issuing orders nor reading a view can reveal a cut.
        private RidgeMap? physicalSpans;
        private readonly RidgeMap?[] reports;
        // Match storage and digest snapshots use the same surveyed slot count.
        private int PassageCapacity => layout.SpanCount;
        private RidgePassage?[,]? history;
        private int[]? bridgeDamage,bridgeVolley,bridgeFalls;
        private RidgePassage?[,] lastSpan => history ??= new RidgePassage?[SeatCount,PassageCapacity];
        private int[] damageToSpan => bridgeDamage ??= new int[PassageCapacity];
        private int[] spanVolley => bridgeVolley ??= new int[PassageCapacity];
        private int[] fallAt => bridgeFalls ??= new int[PassageCapacity];
        private readonly PassageSet[] sawBreak;
        private RidgeMap CurrentPassages => physicalSpans ?? layout;
        // Only the host holds all seams. Reuse the same occupied layer as
        // the basis of travel and publication, filtering before a planner or
        // an order may query its geometry. A report may additionally see a
        // newly visible location before the observation phase commits it.
        private RidgeMap HostRoute(int seat) => reports[seat] ?? layout;
        private sealed class TravelDeposits
        {
            internal readonly RidgeMap Source,Ground;
            internal readonly RidgeConfig Rules;
            internal readonly int Home;
            internal readonly bool Ready;
            internal TravelDeposits(Duel game,int seat,RidgeMap source)
            {
                Source=source;
                Rules=game.Config;
                Home=RidgeLayout.HomeNode(game.homePads[seat]);
                Ready=game.AllActiveSeatsReady;
                var known=default(SeamMask).With(Home);
                for(int i=0;Ready && i<source.SiteTotal;i++)
                    if(game.seamHistory[seat,i].Tick>=0 && source.Active(Rules,i)) known=known.With(i);
                Ground=source.WithDisclosedDeposits(known);
            }
        }
        private readonly TravelDeposits?[] travelDeposits;

        private void RefreshTravelDeposits(int seat) =>
            System.Threading.Volatile.Write(ref travelDeposits[seat],null);

        private RidgeMap TravelFor(int seat)
        {
            var source=HostRoute(seat);
            var cache=System.Threading.Volatile.Read(ref travelDeposits[seat]);
            if(cache==null || cache.Source!=source || cache.Rules!=Config ||
                cache.Home!=RidgeLayout.HomeNode(homePads[seat]) || cache.Ready!=AllActiveSeatsReady)
            {
                cache=new TravelDeposits(this,seat,source);
                System.Threading.Volatile.Write(ref travelDeposits[seat],cache);
            }
            return cache.Ground;
        }
        private bool PassageHazard(int seat, int span) => lastSpan[seat, span]?.Warning > 0;

        private static (int X,int Y) SpanPoint(RidgeMap physical,int i,int edge)
        {
            // The failure interval includes its boundary. A sight ray to
            // the last lost millimetre can land behind the surviving ramp.
            int lip=physical.GapHalf(i)+1;
            int x=physical.SpanX(i)+edge*lip;
            return (x,edge==0 ? physical.SpanY(i) : Round(physical.SpanYAt(i,x)));
        }

        private bool SeeSpan(int seat,int i,MapSight sight)
        {
            // The visible edge of the missing section suffices, even at
            // minimum sight. Water is impassable but does not occlude it.
            if(CurrentPassages.IsField(i) && !CurrentPassages.BuiltMask.Contains(i)) return !Config.Fog;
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
                Built=(seen?CurrentPassages:layout).BuiltMask.Contains(i), Maximum = hp, Side = -1,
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
            using var queryStorage=new RidgeCapacity.Scratch<uint>(sensors?.Words ?? 0);
            var sight=new MapSight(sensors,queryStorage.Items);
            using var scratch=new RidgeCapacity.Scratch<int>(layout.DeckSiteCount);
            var sites=scratch.Items.Slice(0,layout.SpanCount);
            var farSites=scratch.Items.Slice(layout.SpanCount);
            for (int seat = 0; seat < SeatCount; seat++)
            {
                if(!InPlay(seat)) continue;
                var known=HostRoute(seat);
                PassageSet mask=known.OpenMask, built=known.BuiltMask, cables=known.CableMask;
                ulong cleared=known.ClearedMask;
                ulong changedTrees=CurrentPassages.ClearedMask&~cleared;
                if(changedTrees!=0)
                    for(int id=0;id<RidgeFeature.WoodLimit;id++)
                        if((changedTrees&(1UL<<id))!=0 && (witnessed[seat,id]==RidgeFeature.Strength(Config,id) || SeesFeature(seat,id,sight)))
                        {
                            witnessed[seat,id]=siteHits[id];
                            cleared|=1UL<<id;
                        }
                PassageSet warningChanges=default;
                for (int i = 0; i < layout.SpanCount; i++)
                {
                    sites[i]=known.SpanNearY(i);
                    farSites[i]=known.SpanFarY(i);
                    if (!sawBreak[seat].Contains(i) && !SeeSpan(seat,i,sight)) continue;
                    var report = SurveySpan(i, true);
                    if (PassageHazard(seat, i) != (report.Warning > 0)) warningChanges=warningChanges.With(i);
                    lastSpan[seat, i] = report;
                    if(report.Built) built=built.With(i);
                    cables=report.Cable ? cables.With(i) : cables.Without(i);
                    sites[i]=report.Y;
                    farSites[i]=report.FarY;
                    mask=report.Open ? mask.With(i) : mask.Without(i);
                }
                sawBreak[seat]=default;
                var observed = known.WithReportedWorks(mask,sites,built,cleared,cables,farSites);
                observed=ObserveCuts(observed,seat,sight);
                observed=ObserveWrecks(observed,seat,sight);
                reports[seat] = observed;
                // A newly spotted deck, even a collapsed one, can invalidate
                // a proposal on the other strip. A paused sight edit can do
                // this without a movement tick. Release only this seat's job.
                if (observed != known)
                    foreach (var u in units)
                        if (u.Seat==seat && u.State==Work.Engineer && u.Span>=0)
                        {
                            if (ConflictingBridge(observed,u) || RidgeBridgePermit.Full(observed,u.Span,u.SpanLimit))
                                WorkUnavailable(u);
                        }
                if (!warningChanges.IsEmpty || observed!=known) PassageReplan(seat,known,warningChanges);
            }
        }

        private void ChangeSpan(int span,bool open,int? site=null,bool cable=false,int? farY=null)
        {
            if (CurrentPassages.Open(span) == open) return;
            var mask=CurrentPassages.OpenMask;
            physicalSpans=CurrentPassages.WithGround(open ? mask.With(span) : mask.Without(span),span,
                site??CurrentPassages.SpanNearY(span),CurrentPassages.ClearedMask,
                cable && !CurrentPassages.BuiltMask.Contains(span),
                farY??CurrentPassages.SpanFarY(span));
            fallAt[span] = spanVolley[span] = damageToSpan[span] = 0;
            if (open) return;
            // Resolve deck risk at the same rounded centre and inclusive
            // boundary as the new collision map. Bank traffic stays put.
            foreach (var actor in units)
            {
                if (actor.Health <= 0 || !RidgeStats.Mobile(actor.Kind) || RidgeStats.Marine(actor.Kind) ||
                    !CurrentPassages.OnFailedSection(span,actor.MapX,actor.MapY)) continue;
                sawBreak[actor.Seat]=sawBreak[actor.Seat].With(span);
                actor.Health = 0;
            }
        }

        private void LeaveEngineering(Unit u)
        {
            u.Span = u.SpanEnd = -1;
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

        // Only a seat's own jobs can reserve a permit. Use its disclosed
        // footing geometry, exactly as the player-side equipment preview does.
        private RidgeBridgePermit PermitFor(int seat,int span) =>
            RidgeBridgePermit.Preview(new RuleQuery(this,seat),span);

        // Check sight before consulting a private warning or a physical
        // change. Empty magazines skip the combat loop, but never this
        // check in EngineeringStep. Losing the spotter cancels either way.
        private bool BreachPresent(int seat,int span,int y) =>
            InPlay(seat) && RidgeVisible(seat,layout.SpanX(span),y) && CurrentPassages.SpanY(span)==y &&
            CurrentPassages.Open(span) && fallAt[span]==0;

        private bool BridgeSurveyed(int seat,int span,int end,int west,int east) =>
            RidgeBridgePermit.SurveyPair(layout,span,end,west,east,(Game:this,Seat:seat),
                (source,x,y)=>source.Game.Surveyed(source.Seat,x,y));

        private bool BreachInRange(Unit u,int span,int y,RidgeFireRange gun) =>
            gun.Within(Config,CurrentPassages,u.MapX,u.MapY,new RidgeShotLine(u.MapX,u.MapY,layout.SpanX(span),y));

        private bool EngineeringOrder(Unit u, Directive o)
        {
            int i = o.X;
            if (!InPlay(u.Seat) || (uint)i>=layout.SpanCount || !RidgeStanding.Valid(o.Action,o.Unit,i,o.Y) ||
                !RidgeBridgePermit.Shape(layout,o)) return false;
            var known=TravelFor(u.Seat);
            int end,site,farY;
            if (o.Action == Maneuver.Breach)
            {
                // A scout can spot the target. The gun still needs a
                // personal in-range line of fire before it spends a shot.
                end=RidgeBridgePermit.EndOf(known,i,u.X,u.MapY);
                site = known.SpanY(i);
                farY = known.SpanFarY(i);
                if (!RidgeBridgePermit.Gun(u.Kind, u.Speed, u.Damage) ||
                    !BreachPresent(u.Seat,i,site)) return false;
                if (u.State == Work.Breach && u.Span == i) return true;
                var gun=LiveFireRange(u);
                if (BreachInRange(u,i,site,gun)) RidgeStop(u);
                else
                {
                    // Approach along the reported span, including a skew
                    // crossing. Short-range guns may need to enter the deck.
                    int centre=known.SpanX(i);
                    var a=known.BridgeAnchor(i,0);
                    var b=known.BridgeAnchor(i,1);
                    double slope=(double)(b.Y-a.Y)/(b.X-a.X);
                    int stand=(int)Math.Floor(Math.Max(0,gun.Flat-2)/Math.Sqrt(1+slope*slope));
                    int x=end==0 ? Math.Max(a.X,centre-stand) : Math.Min(b.X,centre+stand);
                    if (!RidgeRoute(u,x,Round(known.SpanYAt(i,x)))) return false;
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
                end=RidgeBridgePermit.EndOf(known,i,u.X,u.MapY,site,farY);
                if (u.Kind==Hull.Shuttle && !BridgeSurveyed(u.Seat,i,end,site,farY)) return false;
                bool route=ApproachBridge(u,i,ref end,site,farY);
                if(!route && !layout.FreePlacement) return false;
                ReleaseTask(u);
                if(!route) HoldEngineering(u,i,end,site,farY);
                stock[u.Seat] -= permit.Alloy;
                u.SpanLimit = RidgeBridgePermit.Limit(layout,Config);
                u.Escrow = permit.Alloy;
                u.WorkTicks = u.ConstructionTicks = permit.Ticks;
                u.State = Work.Engineer;
            }
            u.Duty = Duty.Off;
            u.SpanSite = site;
            u.SpanFarY=farY;
            u.Span = i;
            u.SpanEnd = end;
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
            if (!BreachInRange(u,i,y,LiveFireRange(u)))
            {
                if (!(u.Path?.Count > 0)) AbortEngineering(u);
                return true;
            }
            RidgeStop(u);
            if (u.Cooldown == 0)
            {
                spanVolley[i] += SiteRound(u);
            }
            return true;
        }

        // Only the physical installation can hold a lot. A worker en route
        // has a refundable ticket. Traffic can still block either approach.
        partial void LandingVisit();
        private bool MeetsActiveBridge(RidgeSite site)
        {
            bool Occupied(Unit u)
            {
                LandingVisit();
                return u.State==Work.Engineer && u.Health>0 && CurrentPassages.IsField(u.Span) &&
                    u.WorkTicks<u.ConstructionTicks && MeetsWorkDeck(u,site);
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
            var a=layout.BridgeAnchor(u.Span,0);
            var b=layout.BridgeAnchor(u.Span,1);
            int width=layout.FullHalfWidth(u.Span);
            int top=Math.Min(u.SpanSite,u.SpanFarY),bottom=Math.Max(u.SpanSite,u.SpanFarY);
            foreach (var rival in units)
            {
                if (rival==u || rival.Health<=0 || !RidgeStats.Mobile(rival.Kind) ||
                    RidgeStats.Marine(rival.Kind)) continue;
                int margin=width+Scale.Sweep(rival.Kind);
                if(rival.MapX<a.X-margin || rival.MapX>b.X+margin ||
                    rival.MapY<top-margin || rival.MapY>bottom+margin) continue;
                var size=Scale.For(sides[rival.Seat],rival.Kind);
                // A moving hull follows its actual bearing. Construction
                // headings can remain unchanged across later steering.
                int heading=RidgeConvoy.Bearing(rival.FaceX,rival.FaceY);
                var body=new RidgeSite(rival.Id,rival.Seat,rival.Kind,rival.MapX,rival.MapY,
                    size.HalfX,size.HalfY,heading,Scale);
                if(MeetsWorkDeck(u,body)) return true;
            }
            return false;
        }

        private void EngineerAtLanding(Unit u)
        {
            int i=u.Span;
            if(!AtBridgeStand(u)) return;
            // One physical handoff per crossing, including the original
            // bridges. Ordinary travel does not claim a site. When the
            // live limit drops, an older paid field order keeps its slot
            // against a new lower-limit order, even while travelling.
            // Resolve only here, never on a remote reservation request.
            PassageSet occupied=default;
            bool overlaps = false;
            if (u.WorkTicks == u.ConstructionTicks)
                foreach (var other in units)
                {
                    if (other.Health<=0 || other.State!=Work.Engineer || other.Span<0) continue;
                    bool earlierTerms = layout.IsField(i) && layout.IsField(other.Span) &&
                        other.SpanLimit>u.SpanLimit && other.Escrow>0;
                    if (other.WorkTicks<other.ConstructionTicks || earlierTerms)
                        occupied=occupied.With(other.Span);
                    // Intersect installed work only at handoff. Walking
                    // crews do not reserve ground through a hidden intent.
                    if(other.WorkTicks<other.ConstructionTicks &&
                        CurrentPassages.DecksOverlap(i,u.SpanSite,u.SpanFarY,
                            other.Span,other.SpanSite,other.SpanFarY)) overlaps=true;
                }
            if (overlaps || occupied.Contains(i) ||
                ConflictingBridge(CurrentPassages,u) ||
                RidgeBridgePermit.Full(CurrentPassages, i, u.SpanLimit, occupied))
            {
                WorkUnavailable(u);
                return;
            }
            // Loss of the survey or a contested anchor pauses the reels.
            // Paid sections stay in place. Before the first section the
            // escrow remains refundable and nobody has claimed the site.
            if (u.Kind==Hull.Shuttle && !BridgeSurveyed(u.Seat,i,u.SpanEnd,u.SpanSite,u.SpanFarY) ||
                ObstructedBridge(u) || ContestedLanding(u))
            {
                u.Standby=Standby.Unsafe;
                return;
            }
            u.Standby=Standby.Ready;
            // Stop, death and reassignment after handoff lose materials.
            // Cancelling before a deck opens releases its unfinished site.
            u.Escrow = 0;
            if (--u.WorkTicks > 0) return;
            ChangeSpan(i,true,u.SpanSite,u.Kind==Hull.Shuttle,u.SpanFarY);
            sawBreak[u.Seat]=sawBreak[u.Seat].With(i);
            RidgeCredit(u);
            AbortEngineering(u);
        }

        private void EngineeringStep()
        {
            BindWrecks(observationFollows:true);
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
                else if (u.State == Work.Engineer) EngineerAtLanding(u);
            }
            ObservePassages();
        }

        // A route and a full report use the same last-seen spans and
        // clearings. Builder overlays below never move the route map.
        private RidgeMap ReportedPassages(int seat,bool all,ReportRows<RidgePassage>? passages,
            ReportRows<RidgeFeature>? features,out PassageSet warnings,MapSight sight=default)
        {
            var map=all ? CurrentPassages : HostRoute(seat);
            warnings=default;
            using var scratch=new RidgeCapacity.Scratch<int>(layout.DeckSiteCount);
            var survey=new PassageSurvey(scratch.Items.Slice(0,layout.SpanCount),scratch.Items.Slice(layout.SpanCount));
            for(int i=0;i<layout.SpanCount;i++)
            {
                var info=ReportedSpan(seat,i,all,sight);
                survey.Put(i,info);
                if(passages!=null) passages[i]=info;
                if(info.Warning>0) warnings=warnings.With(i);
            }
            ulong cleared=map.ClearedMask;
            for(int id=0;id<RidgeFeature.WoodLimit;id++)
            {
                ulong crown=RidgeFeature.CrownBit(layout,id);
                if(crown==0 || (cleared&crown)!=0) continue;
                // If both possible readings show a standing screen, a
                // route has no need to query sight at the screen.
                if(features==null && Math.Max(siteHits[id],witnessed[seat,id])<RidgeFeature.Strength(Config,id))
                    continue;
                if((features!=null ? features[id] : ReportedFeature(seat,all,id,sight)).Health==0)
                    cleared|=crown;
            }
            return survey.Apply(map,cleared);
        }

        // Live and frozen reports accumulate the same bounded bridge masks
        // while selecting each span. No second passage array or traversal.
        private ref struct PassageSurvey
        {
            private readonly Span<int> sites,farSites;
            private PassageSet mask,built,cables;

            internal PassageSurvey(Span<int> sites,Span<int> farSites)
            {
                this.sites=sites;
                this.farSites=farSites;
                mask=built=cables=default;
            }

            internal void Put(int i,in RidgePassage info)
            {
                if(info.Open) mask=mask.With(i);
                if(info.Built) built=built.With(i);
                if(info.Cable) cables=cables.With(i);
                sites[i]=info.Y;
                farSites[i]=info.FarY;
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
                var row=new BuilderFact(u);
                var info=passages[u.Span];
                bool own=all || u.Seat==seat;
                bool seen=own || info.Seen || row.NeedsSight(terrain,info) &&
                    SeesPoint(seat,terrain.SpanX(row.Span),row.Middle,sight);
                row.Apply(ref info,own,seen,Tick);
                passages[u.Span]=info;
            }
        }

        private readonly struct BuilderFact
        {
            internal readonly int Id,Seat,Span,Y,Far,Left,Total;
            internal BuilderFact(Unit u)
            {
                Id=u.Id; Seat=u.Seat; Span=u.Span; Y=u.SpanSite; Far=u.SpanFarY;
                Left=u.WorkTicks; Total=u.ConstructionTicks;
            }
            private bool Started => Left<Total;
            internal bool NeedsSight(RidgeMap map,in RidgePassage info) =>
                map.IsField(Span) && Started && info.Builder==0;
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
