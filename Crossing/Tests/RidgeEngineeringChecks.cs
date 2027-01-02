#nullable enable
using System;
using System.Linq;
using static Crossing.RidgeLayout;

namespace Crossing
{
    public sealed partial class Duel
    {
        // The test rig supplies a few actors at bridge scale. The ordinary
        // order, visibility, travel and casualty paths run each simulation tick.
        internal int SpanFixture(int seat, Hull kind, int span, int offset, int dy = 0, bool ore = false)
            => StageCrossingActor(seat,kind,layout.SpanX(span)+offset,layout.SpanY(span)+dy,ore);

        internal int StageCrossingActor(int seat,Hull kind,int x,int y,bool ore=false)
        {
            var __semanticPoint = Scenario.SemanticSetup.Before(this);
            var __semanticResult = StageCrossingActorSemanticCore(seat, kind, x, y, ore);
            if (__semanticPoint != null)
                Scenario.SemanticSetup.RecordGenerated(__semanticPoint, this, (tick, cursor, sha) =>
                    new Scenario.StageCrossingActorPreparation(tick, cursor, sha, seat, kind, x, y, ore, __semanticResult));
            return __semanticResult;
        }

        private int StageCrossingActorSemanticCore(int seat,Hull kind,int x,int y,bool ore=false)
        {
            using var edit = new Scenario.Edit(this);
            var u = RidgeAdd(seat,kind,(x,y));
            if (RidgeStanding.Armed(kind)) u.Fire = FirePolicy.Hold;
            if (ore)
            {
                u.Cargo = 7;
                u.LoadNode = HomeNode(homePads[seat]);
            }
            ObservePassages();
            return u.Id;
        }

        internal void CutPublicSpans()
        {
            var __semanticPoint = Scenario.SemanticSetup.Before(this);
            CutPublicSpansSemanticCore();
            if (__semanticPoint != null)
                Scenario.SemanticSetup.RecordGenerated(__semanticPoint, this, (tick, cursor, sha) =>
                    new Scenario.CutPublicSpansPreparation(tick, cursor, sha));
        }

        private void CutPublicSpansSemanticCore()
        {
            using var edit = new Scenario.Edit(this);
            for(int i=0;i<layout.PublicCount;i++) ChangeSpan(i,false);
            ObservePassages();
        }
    }

    public static partial class DuelChecks
    {
        private static RidgeConfig RiverSettings(bool fog = true) =>
            Preset((GridField("fog"), fog ? 1 : 0), (GridField("startAlloy"), 1000),
                (GridField("outerLimit"), 2), (GridField("spanHP"), 100), (GridField("collapseTicks"), 30),
                (GridField("Heavy.damage"), 48), (GridField("Heavy.periodTicks"), 12),
                (GridField("siege"), 100),
                (GridField("fs.repairBridge"), 60), (GridField("cu.repairBridge"), 80),
                (GridField("fs.newBridge"), 120), (GridField("cu.newBridge"), 150),
                (GridField("fs.repairBridgeTicks"), 60), (GridField("cu.repairBridgeTicks"), 30),
                (GridField("fs.newBridgeTicks"), 90), (GridField("cu.newBridgeTicks"), 60));

        // Keep landscape admission separate from the properties required
        // by a specific control. Search a bounded set of production inputs.
        private static RidgeMap PassageBoard(Func<RidgeMap,bool> suitable,string purpose,
            bool compact=false,int firstSeed=68231)
        {
            foreach(int seed in new[]{firstSeed,compact ? 3 : 11,compact ? 116658273 : 1228173954,119,615,-1241888511,7,1,13}.Distinct())
                if(RidgeMap.TryRollBoard(seed,compact,RidgeConfig.Standard.CoverCount,null,out var map) &&
                    suitable(map)) return map;
            throw new InvalidOperationException($"No {purpose} control on the selected {(compact ? "compact" : "wide")} surveys.");
        }

        private static int FieldSlot(RidgeMap map,Func<int,bool>? suitable=null)
        {
            for(int i=map.PublicCount;i<map.SpanCount;i++)
                if(map.CanBridge(i,map.SpanNearY(i),map.SpanFarY(i)) && (suitable==null || suitable(i))) return i;
            return -1;
        }

        private static Duel CrossingMatch(RidgeMap survey,RidgeConfig config,bool solo=false)
        {
            var game=Scenario.Open(Arena.Ridge,Side.FarShore,Side.Custodians,config,solo,survey);
            Require(game.Apply(0,Ready) && game.Apply(1,Ready),"Crossing readiness");
            return game;
        }

        private static void VerifyAnchorOrder(RidgeMap map,int actor,int i,int first,int second)
        {
            var exact=RidgeBridgePermit.Place(map,actor,i,first,second);
            var mixed=new Directive(Maneuver.SiteBridge,actor,i,first,flags:OrderFlags.Exact|OrderFlags.Direct,
                x2:exact.X2,y2:second);
            var shifted=new Directive(Maneuver.SiteBridge,actor,i,first,flags:OrderFlags.Exact,
                x2:exact.X2-1,y2:second);
            Require(DirectiveCodec.ValidExtension(exact) && RidgeBridgePermit.Shape(map,exact) &&
                !DirectiveCodec.ValidExtension(mixed) && !RidgeBridgePermit.Shape(map,mixed) &&
                DirectiveCodec.ValidExtension(shifted) && !RidgeBridgePermit.Shape(map,shifted),
                "Wire or survey accepted mixed flags or a reassigned work face");
        }

        private static (int X,int Y) CrewStand(RidgeMap map,int span,int end,Hull kind=Hull.Worker) =>
            RidgeBridgePermit.BridgeFace(map,span,end,map.SpanNearY(span),map.SpanFarY(span),kind,0);

        private static int StageBridgeWorker(Duel d,int seat,int span)
        {
            var view=d.View(seat);
            var map=view.Layout;
            var crew=Own(d,seat,Hull.Worker);
            int end=RidgeBridgePermit.EndOf(map,span,crew.X,crew.Y);
            var p=CrewStand(map,span,end);
            Require(d.OpenProjectStand(Hull.Worker,p.X,p.Y),"Missing worker clearance at a surveyed end");
            return d.StageCrossingActor(seat,Hull.Worker,p.X,p.Y);
        }

        // An off-axis span long enough to approach on the tread exposes
        // wrong-ID and clipped-lip errors that a centred installation hides.
        private static void SurveyedDeckWork()
        {
            var cfg=RiverSettings(false);
            bool Suitable(RidgeMap m,int slot)
            {
                var s=m.Spans[slot];
                if(s.Y!=s.TY || m.SpanX(slot)==OriginX ||
                    m.SpanHalfLength(slot)<=cfg.Range(Hull.Heavy)+RidgeSite.Access) return false;
                var face=CrewStand(m,slot,0);
                return RidgeConvoy.Clear(m,Hull.Worker,face.X-RidgeSite.Access,face.Y,face.X,face.Y);
            }
            var source=PassageBoard(m=>Enumerable.Range(0,m.PublicCount).Any(k=>Suitable(m,k)),"off-axis bridge");
            var d=Scenario.Open(Arena.Ridge,Side.FarShore,Side.Custodians,cfg,false,source,freePlacement:true);
            Require(d.Apply(0,Ready) && d.Apply(1,Ready),"Surveyed deck readiness");
            var map=d.View(0).Layout;
            int i=Enumerable.Range(0,map.PublicCount).First(k=>Suitable(map,k));
            var deck=map.Spans[i];
            int x=deck.X+(deck.TX-deck.X)/2,y=deck.Y;
            int west=deck.X-map.Scale.Service(Hull.Worker);
            int east=deck.TX+map.Scale.Service(Hull.Worker);
            int gap=map.GapHalf(i);
            Require(x!=OriginX && map.SpanX(i)==x && map.BridgeAnchor(i,0)==(deck.X,y) &&
                map.BridgeAnchor(i,1)==(deck.TX,y),"Lost surveyed off-axis deck");
            int range=d.Config.Range(Hull.Heavy);
            int start=x-range-RidgeSite.Access;
            int gun=d.StageCrossingActor(0,Hull.Heavy,start,y);
            int lost=d.StageCrossingActor(0,Hull.Worker,x+gap,y);
            int crew=d.StageCrossingActor(1,Hull.Worker,west-RidgeSite.Access,y);
            const string predicate="EngineeringChecks/SurveyedDeckWork";
            int began=d.Tick;
            using var gameplay=Scenario.TimedGameplay(d,predicate);
            CheckPermit(d,1,new Directive(Maneuver.Engineer,crew,i),false);
            CheckPermit(d,0,new Directive(Maneuver.Breach,gun,i),true);
            var moving=Actor(d,0,gun);
            Require(moving.TargetX>start && moving.TargetX<x-gap && moving.TargetY==y &&
                x-moving.TargetX<=range,"The firing approach missed the surveyed lane");
            int walk=RidgeSite.Access*Duel.Rate/moving.Speed+1;
            Until(d,walk+3*d.Config.Period(Hull.Heavy)+d.Config.CollapseTicks,()=>!d.View(0).Layout.Open(i),
                "A gun approaching on the surveyed deck failed to breach the span");
            var cut=PermitView(d,1);
            Require(cut.Layout.OpenMask==map.OpenMask.Without(i) && !cut.Layout.TidalSupport(x,y,out _) &&
                cut.Layout.TidalSupport(x-3*gap,y,out _) && d.View(0).Units.All(u=>u.Id!=lost),
                "The missing section lost its supporting ramps, spared a casualty or damaged another crossing");
            foreach(int side in new[]{-1,1})
            {
                int fallen=x+side*gap,lip=fallen+side;
                Require(!cut.Layout.TidalSupport(fallen,y,out _) &&
                    cut.Layout.TidalSupport(lip,y,out int tread) && tread==deck.Height(lip,y) &&
                    cut.Layout.SupportGrade(lip,y)==tread && cut.Layout.FireLine(x+side*3*gap,y,lip,y),
                    $"Surveyed ramp {side} lost its exposed running surface");
            }
            CheckPermit(d,1,new Directive(Maneuver.Engineer,crew,i),true);
            Until(d,Duel.Rate*2,()=>Actor(d,1,crew).Standby==Standby.Unsafe,
                "A real obstruction on the remaining surveyed ramp did not pause the repair");
            var held=PermitView(d,1);
            int ticks=held.Passages[i].Total;
            Require(At(Actor(d,1,crew),(west,y)) && held.Passages[i].Left==ticks &&
                Actor(d,1,crew).PaidAlloy>0,"A contested landing charged the order or moved the work face");
            d.StrikeSite(gun);
            Until(d,ticks+Duel.Rate,()=>d.View(1).Layout.Open(i),"The paid crew did not finish after the ramp cleared");
            var repaired=PermitView(d,1);
            Require(repaired.Layout.TidalSupport(x,y,out int z) && z==deck.Height(x,y) &&
                repaired.Layout.Clear(west,y,east,y) && repaired.Stock==held.Stock &&
                Actor(d,1,crew).PaidAlloy==0 && !cut.Layout.Open(i),
                "Commissioning lost the original support, charged twice or changed the old report");
            ObserveFocusEngineering(nameof(EngineeringChecks),predicate,new { Span=i,Started=began,Ended=d.Tick,
                OldReportClosed=!cut.Layout.Open(i),Reopened=repaired.Layout.Open(i),Casualty=!d.View(0).Units.Any(u=>u.Id==lost),
                Held=held.Passages[i].Left,Total=ticks,ExtraDebit=held.Stock-repaired.Stock,
                Support=z,ExpectedSupport=deck.Height(x,y) });
        }

        // A displaced far shoe used to survive the frame reader, and a
        // straight-row report could erase it later. Exercise the same worker,
        // money and seat packets through commissioning on both shapes.
        private static void CommissionReach(bool skew)
        {
            bool Fits(RidgeMap m,int i)
            {
                if((m.SpanNearY(i)!=m.SpanFarY(i))!=skew) return false;
                var p=CrewStand(m,i,0);
                var q=CrewStand(m,i,1,Hull.Scout);
                return RidgeConvoy.Fits(m,Hull.Worker,p.X,p.Y) && RidgeConvoy.Fits(m,Hull.Scout,q.X,q.Y);
            }
            var source=PassageBoard(m=>FieldSlot(m,i=>Fits(m,i))>=0,"crew and observer",true,skew ? 3 : 68231);
            var cfg=Preset((GridField("fs.newBridgeTicks"),30));
            var d=CrossingMatch(source,cfg);
            var baseline=PermitView(d,0);
            var m=baseline.Layout;
            int i=FieldSlot(m,k=>Fits(m,k));
            Require(i>=0,"No actual field project on occupied control");
            var s=m.Spans[i];
            var face=CrewStand(m,i,0);
            int crew=TerrainStand(d,m,0,Hull.Worker,face.X,face.Y);
            var legal=RidgeBridgePermit.Place(m,crew,i,s.Y,s.TY);
            VerifyAnchorOrder(m,crew,i,s.Y,s.TY);
            string predicate=$"EngineeringChecks/CommissionReach-{(skew?"true":"false")}";
            int began=d.Tick;
            using var gameplay=Scenario.TimedGameplay(d,predicate);
            CheckPermit(d,0,new Directive(Maneuver.SiteBridge,crew,i,s.Y,flags:OrderFlags.Exact|OrderFlags.Direct,
                x2:s.TX,y2:s.TY),false);
            CheckPermit(d,0,new Directive(Maneuver.SiteBridge,crew,i,s.Y,flags:OrderFlags.Exact,
                x2:s.TX-1,y2:s.TY),false);
            CheckPermit(d,0,new Directive(Maneuver.SiteBridge,crew,m.SpanCount,s.Y),false);
            CheckPermit(d,0,new Directive(Maneuver.Engineer,crew,i),false);
            CheckPermit(d,1,legal,false);
            CheckPermit(d,0,legal,true);
            CheckPermit(d,0,legal,true);
            var pending=PermitView(d,0);
            var hidden=PermitView(d,1);
            int cost=cfg.BridgePrice(Side.FarShore,true);
            Require(pending.Passages[i].Builder==crew && !pending.Layout.Open(i) &&
                pending.Stock==baseline.Stock-cost && !hidden.Passages[i].Seen &&
                hidden.Passages[i].Builder==0 && !hidden.Layout.Open(i),"Escrow or concealed reservation changed");
            Advance(d,cfg.BridgeTicks(Side.FarShore,true));
            var complete=PermitView(d,0);
            var blind=PermitView(d,1);
            Require(complete.Layout.Open(i) && complete.Passages[i].Y==s.Y && complete.Passages[i].FarY==s.TY &&
                complete.Stock==pending.Stock && !baseline.Layout.Open(i) && !blind.Layout.Open(i) &&
                !blind.Passages[i].Seen,"Wrong footprint, fee or premature disclosure");
            var scout=CrewStand(m,i,1,Hull.Scout);
            TerrainStand(d,m,1,Hull.Scout,scout.X,scout.Y);
            var informed=PermitView(d,1);
            Require(informed.Layout.Open(i) && informed.Passages[i].Seen && informed.Passages[i].FarY==s.TY &&
                !blind.Layout.Open(i),"Last-seen or fresh deck used the wrong endpoint");
            ObserveFocusEngineering(nameof(EngineeringChecks),predicate,new { Span=i,Skew=skew,
                Near=complete.Passages[i].Y,Far=complete.Passages[i].FarY,PeerFar=informed.Passages[i].FarY,
                Paid=baseline.Stock-pending.Stock,Quote=cost,ExtraDebit=pending.Stock-complete.Stock,
                Concealed=!blind.Passages[i].Seen,Discovered=informed.Passages[i].Seen,
                Started=began,Ended=d.Tick });
        }

        private static void EngineeringChecks()
        {
            CommissionReach(true);
            CommissionReach(false);
            SurveyedDeckWork();
            var cfg = RiverSettings();
            bool Plate(RidgeMap m,int k)=>m.SpanNearY(k)==m.SpanFarY(k) &&
                m.SpanHalfLength(k)>6000 && m.LaneClearance(k)>=1800;
            var survey=PassageBoard(m=>Enumerable.Range(0,m.PublicCount).Any(i=>Plate(m,i)),
                "gun and casualty");
            int deckId=Enumerable.Range(0,survey.PublicCount).First(i=>Plate(survey,i));
            int gap=survey.GapHalf(deckId),cx=survey.SpanX(deckId),cy=survey.SpanY(deckId);
            var d=CrossingMatch(survey,cfg,true);
            int gun = d.SpanFixture(0, Hull.Heavy, deckId, -6000);
            int lost = d.SpanFixture(0, Hull.Worker, deckId, gap, -1800, true);
            int safe = d.SpanFixture(0, Hull.Worker, deckId, gap+1, 1800, true);
            const string predicate="EngineeringChecks/live-collapse-and-repair";
            int initial=d.Tick;
            var breachClock=Scenario.TimedGameplay(d,predicate+"/warning");
            Require(!d.Apply(1, new Directive(Maneuver.Breach, gun, deckId)) &&
                !d.Apply(0, new Directive(Maneuver.Breach, gun, -1)) &&
                !d.Apply(0, new Directive(Maneuver.Breach, gun, deckId, 1)) &&
                !d.Apply(0, new Directive(Maneuver.Breach, safe, deckId)) &&
                !d.Apply(0, new Directive(Maneuver.Engineer, safe, survey.SpanCount)) &&
                !d.Apply(0, new Directive(Maneuver.Engineer, gun, survey.SpanCount)) &&
                !d.Apply(1, new Directive(Maneuver.Breach, Own(d, 1, Hull.Patrol).Id, deckId)),
                "Accepted illicit, hidden, malformed or loaded engineering order");
            d.StartWatchActivity();
            Order(d, 0, Maneuver.Breach, gun, deckId);
            d.Step();
            Require(d.View(0).Passages[deckId].Health == 52 && Actor(d, 0, gun).Span == deckId,
                "Span did not take the first shot from the selected gun");
            Require(d.WatchActivity.Combat==1,"Bridge shooter missing from actor activity");
            d.StartWatchActivity();
            Advance(d, 11);
            Require(d.View(0).Passages[deckId].Health == 52, "Bridge ignored weapon cooldown");
            Require(d.WatchActivity.Combat==0,"Counted a breach on cooldown as firing");
            d.Step();
            Require(d.View(0).Passages[deckId].Health == 4 && d.WatchActivity.Combat==1, "Second bridge hit wrong");
            Advance(d, 12);
            var before = d.View(0);
            Require(before.Passages[deckId].Warning == 30 && before.Layout.Open(deckId) &&
                before.Passages[deckId].Open && before.Passages[deckId].Health == 0,
                "No last-chance warning before physical collapse");
            Order(d, 0, Maneuver.Pause, 1);
            d.Step();
            Require(d.Tick == before.Tick && d.View(0).Passages[deckId].Warning == 30,
                "Paused time consumed the deck evacuation window");
            Order(d, 0, Maneuver.Pause, 0);
            Advance(d, 29);
            Require(Actor(d, 0, lost).Cargo == 7 && d.View(0).Passages[deckId].Warning == 1,
                "Occupied span failed before warning elapsed");
            d.Step();
            var after = d.View(0);
            Require(!after.Layout.Open(deckId) && after.Layout.OpenMask==survey.PublicMask.Without(deckId) && !after.Passages[deckId].Open &&
                !after.Layout.TidalSupport(cx+gap,cy,out _) &&
                after.Layout.TidalSupport(cx+gap+1,cy,out _) &&
                after.Units.All(a => a.Id != lost) && after.HonourRoll.Count(c => c.Lineage == lost) == 1 &&
                Actor(d, 0, safe).Cargo == 7 && after.Stock == 1000 && after.Delivered == 0,
                "Collapse casualty boundary, retirement, adjacent span or lost cargo mismatch");
            Require(before.Layout.Open(deckId) && before.Passages[deckId].Warning == 30, "Old survey mutated in place");
            breachClock.Dispose();
            int warningTicks=d.Tick-initial, safeCargo=Actor(d,0,safe).Cargo;

            // A hidden cut must be byte-identical to an intact world until
            // legitimate observation. A shot never discloses a hidden actor.
            d = CrossingMatch(survey,cfg);
            int hidden = d.SpanFixture(0, Hull.Heavy, deckId, -6000);
            var ground = d.CheckpointTerrain.DepositGround();
            var cut = d.Recording!.Capture().Window(d.Tick, d.Tick, ground);
            var intact = Scenario.Fork(cut, cut.EndTick, openingTerrain: ground);
            var preBreach = d.View(0);
            var preHidden = d.View(1);
            Require(d.Tick == intact.Tick &&
                preBreach.Layout.Open(deckId) && preBreach.Passages[deckId].Open &&
                preBreach.Passages[deckId].Health == 100 && preBreach.Passages[deckId].Warning == 0 &&
                preBreach.Layout.TidalSupport(cx, cy, out _) &&
                preHidden.Layout.Open(deckId) && !preHidden.Passages[deckId].Seen &&
                preHidden.Units.All(u => u.Id != hidden) &&
                PermitPacket(d, 0, out _).SequenceEqual(PermitPacket(intact, 0, out _)) &&
                PermitPacket(d, 1, out _).SequenceEqual(PermitPacket(intact, 1, out _)),
                "Forked intact control was not physically free or wire-identical before the hidden collapse");
            using(Scenario.TimedGameplay(d,predicate+"/private-cut"))
            {
                Order(d, 0, Maneuver.Breach, hidden, deckId);
                Advance(d, 55);
            }
            using(Scenario.TimedGameplay(intact,predicate+"/intact-fork"))
                Advance(intact, 55);
            var witness=d.View(0);
            var untouched=intact.View(0);
            var blind=d.View(1);
            Require(witness.Passages[deckId].Seen && !witness.Layout.Open(deckId) &&
                !witness.Layout.TidalSupport(cx, cy, out _) && witness.Passages[deckId].Warning==0 &&
                untouched.Layout.Open(deckId) && untouched.Passages[deckId].Open &&
                untouched.Passages[deckId].Health == 100 && untouched.Layout.TidalSupport(cx, cy, out _) &&
                untouched.Passages[deckId].Warning == 0,
                "A gun watching the surviving surveyed edge missed the collapse or mutated the intact fork");
            bool samePrivate=PermitPacket(d,1,out _).SequenceEqual(PermitPacket(intact,1,out _));
            Require(blind.Layout.Open(deckId) && !blind.Passages[deckId].Seen &&
                blind.Units.All(u => u.Id != hidden) && samePrivate,
                "Unknown collapse or lane masks leaked through the server packet");
            d.SpanFixture(1, Hull.Scout, deckId, gap+2*survey.Scale.Wall(Hull.Scout));
            var scouted = PermitView(d, 1);
            Require(!scouted.Layout.Open(deckId) && scouted.Passages[deckId].Seen &&
                !scouted.Passages[deckId].Open && scouted.Passages[deckId].LastSeen == d.Tick,
                "Scout did not discover the actual loss of the surveyed deck");

            bool WorkerFace(RidgeMap m,int id)
            {
                var face=CrewStand(m,id,0);
                return RidgeConvoy.Clear(m,Hull.Worker,face.X-RidgeSite.Access,face.Y,face.X,face.Y);
            }
            survey=PassageBoard(m=>m.PublicCount>1 &&
                Enumerable.Range(0,m.PublicCount).Any(k=>WorkerFace(m,k)),"independent repairs");
            int one=Enumerable.Range(0,survey.PublicCount).First(k=>WorkerFace(survey,k));
            int two=Enumerable.Range(0,survey.PublicCount).First(k=>k!=one);
            var stand=CrewStand(survey,one,0);
            d=CrossingMatch(survey,RiverSettings(false));
            d.CutPublicSpans();
            int west = d.StageCrossingActor(0,Hull.Worker,stand.X-RidgeSite.Access,stand.Y);
            int east = StageBridgeWorker(d,1,two);
            Require(d.View(0).Layout.OpenMask.IsEmpty, "Fixture expected complete severance");
            int restoring=d.Tick;
            var bothRepairs=Scenario.TimedGameplay(d,predicate+"/independent-repairs");
            Order(d, 0, Maneuver.Engineer, west, one);
            Order(d, 0, Maneuver.Engineer, west, one);
            Advance(d, 5);
            var enRoute = d.View(0);
            Require(enRoute.Stock == 940 && enRoute.Passages[one].Left == 60 &&
                Actor(d, 0, west).X < stand.X,
                "Repeated dispatch double charged or construction began off site");
            Order(d, 0, Maneuver.Stop, west);
            Require(d.View(0).Stock == 1000 && d.View(0).Passages[one].Builder == 0,
                "Uncommitted bridge materials did not return on Stop");
            Order(d, 0, Maneuver.Engineer, west, one);
            Until(d, 90, () => d.View(0).Passages[one].Left == 59, "Worker never reached the landing");
            var rival = PermitView(d, 1).Passages[one];
            Require(rival.Seen && rival.Side == 0 && rival.Builder == west && rival.Total == 0 &&
                rival.Left == 0 && Actor(d, 1, west).Span == -1, "Sighted work leaked private timing");
            Order(d, 1, Maneuver.Engineer, east, two);
            var booked = d.View(1);
            Require(booked.Passages[two].Builder == east && booked.Passages[two].Total == 30 &&
                booked.Passages[two].Left == 30 && At(Actor(d,1,east),CrewStand(survey,two,RidgeBridgePermit.EndOf(survey,two,Actor(d,1,east).X,Actor(d,1,east).Y))),
                "Second repair did not start at its quoted landing");
            Advance(d, 29);
            Require(d.View(1).Stock == 920 && d.View(1).Passages[two].Left == 1 &&
                d.View(1).Layout.OpenMask.IsEmpty, "Wrong second repair terms or premature route");
            d.Step();
            Require(d.View(1).Layout.OpenMask == PassageSet.Only(two) && d.View(0).Passages[one].Left == 29,
                "Independent repairs shared a timer");
            Advance(d, 29);
            Require(d.View(0).Layout.OpenMask == PassageSet.Only(two).With(one) && d.View(0).Passages[one].Health == 100 &&
                d.View(0).Stock == 940 && !d.Apply(0, new Directive(Maneuver.Engineer, west, one)),
                "Original deck did not reopen cleanly after a paid repair");
            bothRepairs.Dispose();
            int repairTicks=d.Tick-restoring;
            int westPaid=d.Config.StartAlloy-d.View(0).Stock, eastPaid=d.Config.StartAlloy-d.View(1).Stock;
            bool bothOpen=d.View(0).Layout.OpenMask==PassageSet.Only(two).With(one);

            survey=PassageBoard(m=>FieldSlot(m,k=>m.SpanNearY(k)==m.SpanFarY(k))>=0,"paid installation",true);
            int field=FieldSlot(survey,k=>survey.SpanNearY(k)==survey.SpanFarY(k));
            d=CrossingMatch(survey,RiverSettings(false));
            d.CutPublicSpans();
            east = StageBridgeWorker(d,1,field);
            int first=survey.SpanNearY(field),last=survey.SpanFarY(field);
            VerifyAnchorOrder(survey,east,field,first,last);
            Directive Place(int id)=>RidgeBridgePermit.Place(survey,id,field,first,last);
            // An unbuilt crossing needs a site. A broken one keeps its footings.
            int building=d.Tick;
            using var fieldClock=Scenario.TimedGameplay(d,predicate+"/field-relay");
            CheckPermit(d,1,new Directive(Maneuver.Engineer,east,field),false);
            CheckPermit(d,1,Place(east),true);
            Advance(d, 59);
            Require(d.View(1).Passages[field].Left == 1 && d.View(1).Layout.OpenMask.IsEmpty,
                "New bridge was not one tick short of opening at interruption");
            d.StrikeSite(east);
            d.Step();
            Require(d.View(1).Stock == 850 && d.View(1).Passages[field].Builder == 0 &&
                d.View(1).Layout.OpenMask.IsEmpty, "Dead engineer opened the crossing or refunded spent materials");
            west = StageBridgeWorker(d,0,field);
            CheckPermit(d,0,Place(west),true);
            Advance(d, 89);
            Require(d.View(0).Stock == 880 && d.View(0).Passages[field].Left == 1 &&
                d.View(0).Layout.OpenMask.IsEmpty, "New bridge inherited old progress");
            d.Step();
            var link = PermitView(d, 1).Layout;
            Require(link.OpenMask == PassageSet.Only(field) && link.SpanNearY(field)==first && link.SpanFarY(field)==last &&
                link.Clear(link.BridgeAnchor(field,0).X,first,link.BridgeAnchor(field,1).X,last),
                "New paid bridge did not create a real route");
            int firingX=link.SpanX(field)-link.GapHalf(field)-link.Scale.Wall(Hull.Heavy);
            gun=d.StageCrossingActor(0,Hull.Heavy,firingX,(int)Math.Round(link.SpanYAt(field,firingX)));
            int deck = d.SpanFixture(0,Hull.Scout,field,0);
            Order(d, 0, Maneuver.Breach, gun, field);
            Until(d,Rate*30,()=>!d.View(0).Layout.Open(field),"Field demolition never finished");
            Require(d.View(0).Layout.OpenMask.IsEmpty && d.View(0).Units.All(c => c.Id != deck) &&
                Actor(d, 0, west).Health > 0, "Fresh alignment used the original short gap");
            if(d.View(0).Units.Any(c=>c.Id==gun)) d.StrikeSite(gun);
            Order(d, 0, Maneuver.Engineer, west, field);
            Advance(d, 90);
            Require(d.View(0).Layout.OpenMask == PassageSet.Only(field) && d.View(0).Stock == 760,
                "Rebuilding the new alignment skipped material cost or stayed sealed");
            ObserveFocusEngineering(nameof(EngineeringChecks),predicate,new { Warning=before.Passages[deckId].Warning,
                WarningTicks=warningTicks,Retired=after.HonourRoll.Count(c=>c.Lineage==lost),SafeCargo=safeCargo,
                PrivateCut=witness.Layout.Open(deckId),Intact=untouched.Layout.Open(deckId),SamePrivate=samePrivate,
                Scouted=scouted.Passages[deckId].Seen,BothOpen=bothOpen,WestPaid=westPaid,EastPaid=eastPaid,
                RepairTicks=repairTicks,FieldTicks=d.Tick-building,FieldOpen=d.View(0).Layout.Open(field),
                FieldDebit=d.Config.StartAlloy-d.View(0).Stock });
            Console.WriteLine("PASS engineering: firing, warning, cut boundary, fog, two repairs, paid field link, interruption and rebuild.");
        }
    }
}
