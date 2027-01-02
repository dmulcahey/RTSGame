#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using static Crossing.RidgeLayout;

namespace Crossing
{
    public sealed partial class Duel
    {
        internal (CampusReport Works,int Delivered,int Drawn) FactionOpeningWorks(int seat) =>
            (RuleWorks(seat),study[seat].Delivered,reserveSpent[seat]);

        // One simulated report, with a caller-controlled live receipt.
        internal static Func<Contact,int,int,bool> SurveyOffers(DuelView view,Func<int,Directive,bool> apply)
        {
            HashSet<(int Id,int X,int Y)>? checkedStands=null;
            return (hand,x,y)=>RidgeOpponent.SendSurveyor(view,hand,x,y,ref checkedStands,apply);
        }

        internal static bool ScoutLookoutLeg(DuelView view,Contact scout,int x,int y) =>
            RidgeOpponent.ScoutLookoutLeg(view,scout,x,y);

        internal static bool ChooseScoutLookout(DuelView view,Contact scout,out Directive order) =>
            new RidgeOpponent().ChooseScoutLookout(view,scout,out order);

        private sealed partial class RidgeOpponent
        {
            internal static bool ScoutLookoutLeg(DuelView view,Contact scout,int x,int y) =>
                SurveyLeg(view,scout,ref x,ref y);

            internal bool ChooseScoutLookout(DuelView view,Contact scout,out Directive order)
            {
                using var plan=new Decision(view,null);
                Survey(view,plan.Seen,plan);
                return ScoutChoice(view,scout,null,default,out order).Slot>=0;
            }
        }

        internal int StageServiceSite(int seat,Hull kind,(int X,int Y) point)
        {
            var __semanticPoint = Scenario.SemanticSetup.Before(this);
            var __semanticResult = StageServiceSiteSemanticCore(seat, kind, point);
            if (__semanticPoint != null)
                Scenario.SemanticSetup.RecordGenerated(__semanticPoint, this, (tick, cursor, sha) =>
                    new Scenario.StageServiceSitePreparation(tick, cursor, sha, seat, kind, point.X, point.Y, __semanticResult));
            return __semanticResult;
        }

        private int StageServiceSiteSemanticCore(int seat,Hull kind,(int X,int Y) point)
        {
            using var edit = new Scenario.Edit(this);
            var actor=RidgeAdd(seat,kind,point);
            if (RidgeDesigns.Building(kind)) RefreshBuildings();
            return actor.Id;
        }
    }

    public static partial class DuelChecks
    {
        internal static IEnumerable<Checks.Family> FactionOpponentFamilies()
        {
            const string prefix="DuelChecks.FactionOpponent.";
            yield return Checks.Family.Probe(SurveyDispatch,prefix+"SurveyDispatch");
            yield return Checks.Family.Probe(FactionResponse,prefix+"FactionResponse");
            yield return Checks.Family.Probe(RunFactionDenial,prefix+"Denial");
            yield return Checks.Family.Probe(FactionCare,prefix+"FactionCare");
            yield return Checks.Family.Probe(FactionBlockade,prefix+"FactionBlockade");
            foreach (bool guided in new[]{false,true})
            foreach (var side in new[]{Side.FarShore,Side.Custodians})
                yield return Checks.Family.Probe(()=>FactionOpening(side,guided),
                    prefix+(guided ? "Guided." : "Opening.")+side);
        }

        private static (int X,int Y) ServiceBay(DuelView v)
        {
            var map=v.Layout;
            for(int px=OriginX-map.Margin+25000;px<OriginX+map.Margin-25000;px+=10000)
            for (int y=map.Top+25000;y<map.Bottom-25000;y+=10000)
            {
                if (v.Units.Any(c=>Math.Abs(c.X-px)<25000 && Math.Abs(c.Y-y)<25000) ||
                    !RidgeConvoy.Fits(map,Hull.Cradle,px,y) ||
                    !map.Fits(new RidgeSite(0,v.Seat,Hull.Workshop,px,y)) ||
                    !map.Clear(px-16000,y,px+16000,y)) continue;
                return (px,y);
            }
            throw new InvalidOperationException("No clear service bay");
        }

        // A vacant crossing slot may quote exactly the same work face
        // as its neighbour. A fit on detached ground must not interrupt
        // work. A live refusal must leave other plans and retries usable.
        private static void SurveyDispatch()
        {
            var cfg=RidgeConfig.Standard;
            var d=Scenario.Open(Arena.Ridge,Side.FarShore,Side.Custodians,cfg,false,
                RidgeMap.Generate(1228173954,false,cfg.CoverCount));
            var start=ServiceBay(d.View(0));
            int id=d.FleetActor(0,Hull.Thimble,start);
            Require(d.Apply(0,Ready) && d.Apply(1,Ready),"Survey dispatch setup");
            d.Step();
            var view=d.View(0);
            var map=view.Layout;
            var hand=Actor(d,0,id);
            var island=map.Coast.Islands.ToArray().Select(r=>(X:(r.L+r.R)/2,Y:(r.T+r.B)/2))
                .First(q=>map.Coast.Disconnected(start.X,start.Y,q.X,q.Y) &&
                    RidgeConvoy.Fits(map,hand.Kind,q.X,q.Y));
            int step=map.Scale.Gap(hand.Kind,hand.Kind);
            int x=start.X+step,y=start.Y;
            Require(RidgeConvoy.Clear(map,hand.Kind,start.X,y,x+step,y) &&
                !d.Apply(0,new Directive(Maneuver.March,id,island.X,island.Y)),
                "The isolated face must fit but refuse an actual trip");
            var hauling=new Contact { Seat=0,Id=id,Kind=hand.Kind,State=Work.Gather,
                X=hand.X,Y=hand.Y,FaceX=hand.FaceX,FaceY=hand.FaceY };
            var attempts=new List<Directive>();
            var offer=Duel.SurveyOffers(view,(s,order)=>{attempts.Add(order);return false;});
            Require(!offer(hauling,island.X,island.Y) && !offer(hand,island.X,island.Y) && attempts.Count==0,
                "Interrupted extraction or sent a surveyor to an isolated stand");
            Require(!offer(hand,x,y) && !offer(hand,x,y) && !offer(hand,x+step,y) &&
                attempts.Count==2 && attempts[0].X==x && attempts[1].X==x+step,
                "Repeated a refused face or suppressed the alternative");
            var retry=Duel.SurveyOffers(view,d.Apply);
            Require(retry(hand,x,y) && d.Apply(0,attempts[0]),"Fresh decision or deliberate player retry was lost");
            Until(d,TravelTicks(d,0,id,(x,y))+cfg.ThinkTicks,()=>At(Actor(d,0,id),(x,y)),
                "Legal survey approach failed");
            Console.WriteLine("PASS distinct survey faces, isolated rejection, live refusal and player retry");
            ScoutLookoutRefusal();
        }

        internal const string FactionScoutLookoutRecipe="faction-scout-refused-lookout";
        internal sealed record FactionScoutLookoutInputs(int Seat,int Scout,int X,int Y,
            int FirstX,int FirstY,int SecondX,int SecondY);

        internal static bool AtFactionScoutLookoutCut(Duel game,FactionScoutLookoutInputs inputs)
        {
            if (!game.IsParticipantSeat(inputs.Seat) || game.Map!=Arena.Ridge || game.Solo ||
                game.StagedSource || game.Paused || game.Winner!=RidgeOutcome.Playing ||
                !game.AllActiveSeatsReady || !game.Config.Fog || !game.Config.PlanDue(game.Tick)) return false;
            var view=game.View(inputs.Seat);
            var scout=view.ReportedContact(inputs.Scout);
            return view.Own==Side.Custodians && scout is { Kind:Hull.Scout, State:Work.Idle } &&
                scout.Seat==inputs.Seat && (scout.X,scout.Y)==(inputs.X,inputs.Y) &&
                (scout.TargetX,scout.TargetY)==(inputs.X,inputs.Y) &&
                (inputs.FirstX,inputs.FirstY)!=(inputs.SecondX,inputs.SecondY);
        }

        private static void ScoutLookoutRefusal()
        {
            var (game,inputs)=Scenario.Situation.Load<FactionScoutLookoutInputs>(FactionScoutLookoutRecipe,
                startGameplay:false);
            Require(AtFactionScoutLookoutCut(game,inputs),"Wrong scout lookout decision cut");
            int seat=inputs.Seat;
            var view=game.View(seat);
            var scout=view.ReportedContact(inputs.Scout)!;
            var first=(X:inputs.FirstX,Y:inputs.FirstY);
            var second=(X:inputs.SecondX,Y:inputs.SecondY);
            foreach(var p in new[]{first,second})
            {
                bool offered=Duel.ScoutLookoutLeg(view,scout,p.X,p.Y);
                var blocked=new Directive(Maneuver.March,scout.Id,p.X,p.Y);
                bool accepted=game.Apply(seat,blocked,out var result);
                Require(RidgeConvoy.Fits(view.Layout,Hull.Scout,p.X,p.Y) &&
                    !offered && !accepted && result.Reason==RidgeReason.Position,
                    "Scout must skip the fitted but unreachable lookout");
            }

            view=game.View(seat);
            scout=view.ReportedContact(inputs.Scout)!;
            Require((scout.X,scout.Y)==(inputs.X,inputs.Y) &&
                (scout.TargetX,scout.TargetY)==(inputs.X,inputs.Y),"Refusal changed the scout's route");
            Require(Duel.ChooseScoutLookout(view,scout,out var order) && order.Action==Maneuver.March &&
                order.Unit==scout.Id && (order.X,order.Y)!=first && (order.X,order.Y)!=second &&
                game.Apply(seat,order) && Actor(game,seat,scout.Id).State==Work.Move,
                "The real scout planner did not issue a different legal march");
            Console.WriteLine("PASS scout skipped both unreachable lookouts and took a legal production alternative");
        }

        // Staged depot, light occupant and Bailiff. The blocker has no
        // orders. The AI must use the observed machine at this actual exit.
        public static void FactionBlockade()
        {
            var map=RidgeMap.Generate(68231,false);
            var cfg=RidgeConfig.Standard;
            for (int seat=0;seat<2;seat++)
            {
                var west=seat==0 ? Side.Custodians : Side.FarShore;
                var d=Scenario.Open(Arena.Ridge,west,Side.Custodians,cfg,false,map);
                // Commit the founding forces before authoring the close hostile pair.
                Require(d.Apply(0,Ready) && d.Apply(1,Ready) && d.AllActiveSeatsReady,"Exit counter setup");
                (int X,int Y) OfficerStand(RidgeSite depot)
                {
                    var exit=depot.Exit(0);
                    return (exit.X+Math.Sign(exit.X-depot.X)*RidgeSite.StandPitch,exit.Y+4000);
                }
                var point=CivicFixtureGround(d,seat,22000,18000,new[]{(Hull.Depot,0,0)},(layer,x,y)=>
                {
                    var depot=RidgeSiting.Site(layer,0,seat,Hull.Depot,x,y);
                    var exit=depot.Exit(0);
                    var officer=OfficerStand(depot);
                    return CivicStands(d,layer,(Hull.Worker,exit),(Hull.Bailiff,officer)) &&
                        RidgeActions.CivicReach(layer,
                            RidgeSiting.Site(layer,0,seat,Hull.Bailiff,officer.X,officer.Y),
                            RidgeSiting.Site(layer,0,1-seat,Hull.Worker,exit.X,exit.Y),RidgeActions.RampReach);
                });
                int host=d.StageServiceSite(seat,Hull.Depot,point);
                var builtDepot=new RidgeSite(Actor(d,seat,host));
                var door=builtDepot.Exit(0);
                int other=d.FleetActor(1-seat,Hull.Worker,door);
                int rig=d.FleetActor(seat,Hull.Bailiff,OfficerStand(builtDepot));
                const string ticket="RIDGE_OPENINGS.DuelChecks.FactionOpponent.FactionBlockade";
                string predicate=$"{nameof(FactionBlockade)}/seat-{seat}";
                int began=d.Tick;
                using var gameplay=Scenario.TimedGameplay(d,predicate,ticket);
                d.Step();
                d.Think(seat);
                var order=Actor(d,seat,rig).Detail;
                Require(order.Mode==FieldOp.Dislodge && order.Target==other,"Bailiff missed a blocked exit");
                Advance(d,cfg.CaptureTicks+cfg.ThinkTicks);
                var displaced=Actor(d,1-seat,other);
                Require((displaced.X,displaced.Y)!=door,"Bailiff did not move the blocking machine");
                Scenario.ObserveOutcome(predicate,new {
                    Started=began, Ended=d.Tick, Seat=seat, Depot=host, Bailiff=rig, order.Target, Mode=order.Mode.ToString(),
                    BeforeX=door.X, BeforeY=door.Y, AfterX=displaced.X, AfterY=displaced.Y
                },ticket);
            }
            Console.WriteLine("PASS staged observed exit blocker and physical Bailiff response for both seats");
        }

        // Staged casualties and service equipment. Think has to select the
        // patient and keep it still through a real, paid repair interval.
        public static void FactionCare()
        {
            var map=RidgeMap.Generate(68231,false);
            var cfg=RidgeConfig.Standard;
            for (int seat=0;seat<2;seat++)
            foreach (var side in new[]{Side.Custodians,Side.FarShore})
            {
                var west=seat==0 ? side : side==Side.Custodians ? Side.FarShore : Side.Custodians;
                var d=Scenario.Open(Arena.Ridge,west,Side.Custodians,cfg,false,map);
                var kind=side==Side.Custodians ? Hull.Cradle : Hull.Workshop;
                var action=side==Side.Custodians ? FieldOp.Recover : FieldOp.Service;
                Require(d.Apply(0,Ready) && d.Apply(1,Ready) && d.AllActiveSeatsReady,"Field service setup");
                int gap=d.View(seat).Layout.Scale.Gap(Hull.Cradle,Hull.Patrol)+RidgeSite.StandPitch;
                (int X,int Y) ServiceStand(RidgeSite provider)=>kind==Hull.Cradle
                    ? (provider.X+gap,provider.Y) : RidgeConvoy.Door(provider,Hull.Patrol,0);
                var positions=kind==Hull.Cradle ? new[]{(kind,0,0),(Hull.Patrol,gap,0)} : new[]{(kind,0,0)};
                var point=CivicFixtureGround(d,seat,22000,18000,positions,(layer,x,y)=>
                {
                    var site=RidgeSiting.Site(layer,0,seat,kind,x,y);
                    var stand=ServiceStand(site);
                    if (!CivicStands(d,layer,(Hull.Patrol,stand))) return false;
                    if (kind==Hull.Workshop)
                        return RidgeActions.AtFarSite(layer,kind,x,y,Hull.Patrol,stand.X,stand.Y);
                    return CivicStands(d,layer,(Hull.Cradle,(x,y)),(Hull.Patrol,stand)) &&
                        RidgeActions.CivicReach(layer,site,
                            RidgeSiting.Site(layer,0,seat,Hull.Patrol,stand.X,stand.Y),RidgeActions.RampReach);
                });
                int rig=d.StageServiceSite(seat,kind,point);
                var patientStand=ServiceStand(new RidgeSite(Actor(d,seat,rig)));
                int patient=d.FleetActor(seat,Hull.Patrol,patientStand,50);
                const string ticket="RIDGE_OPENINGS.DuelChecks.FactionOpponent.FactionCare";
                string predicate=$"{nameof(FactionCare)}/{side}/seat-{seat}";
                int began=d.Tick;
                using var gameplay=Scenario.TimedGameplay(d,predicate,ticket);
                d.Step();
                d.Think(seat);
                var provider=Actor(d,seat,rig);
                Require(provider.Detail.Mode==action && provider.Detail.Target==patient &&
                    Actor(d,seat,patient).State==Work.Idle,
                    $"Seat {seat} interrupted {kind} {provider.Detail.Mode} {Actor(d,seat,patient).State}");
                Advance(d,cfg.RepairTicks+1);
                Require(Actor(d,seat,patient).Health>50,$"Seat {seat} {kind} did not restore its patient");
                Scenario.ObserveOutcome(predicate,new {
                    Started=began, Ended=d.Tick, Seat=seat, Side=side.ToString(), Provider=rig, Patient=patient,
                    Mode=provider.Detail.Mode.ToString(), Health=Actor(d,seat,patient).Health
                },ticket);
            }
            Console.WriteLine("PASS staged Cradle and workshop orders through paid repair for both seats");
        }

        // The paid field deck and each staged traffic pair start identically.
        // After spotting, only the two ordinary Watch opponents give orders.
        // Reuse the same private deposit draw across playback rates. A
        // regenerated public survey alone does not reproduce the economy.
        private static int DenialReach(RidgeMap map,RidgeConfig cfg,Func<int,bool>? admits=null) =>
            FieldSlot(map,i=>{
                var s=map.Spans[i];
                if((map.GapHalf(i)+1)/s.Cos>=cfg.Reach(Hull.Heavy) ||
                    map.LaneClearance(i)<map.Scale.Gap(Hull.Patrol,Hull.Patrol)+map.Scale.Sweep(Hull.Patrol)) return false;
                for(int end=0;end<2;end++)
                {
                    var face=CrewStand(map,i,end);
                    if(!RidgeConvoy.Fits(map,Hull.Worker,face.X,face.Y)) return false;
                }
                return admits==null || admits(i);
            });

        private static (int X,int Y) DenialStation(RidgeMap map,int span,int along,int across=0)
        {
            var deck=map.Deck(span);
            return ((int)Math.Round((deck.X+(double)deck.TX)/2+deck.Cos*along-deck.Sin*across),
                (int)Math.Round((deck.Y+(double)deck.TY)/2+deck.Sin*along+deck.Cos*across));
        }

        private static ((int X,int Y) Left,(int X,int Y) Centre,(int X,int Y) Right)? DenialLanes(
            RidgeMap map,int span,Func<(int X,int Y),bool>? clear=null)
        {
            var centre=DenialStation(map,span,0);
            int gap=map.Scale.Gap(Hull.Patrol,Hull.Patrol)+2;
            bool Fits((int X,int Y) p)=>map.OnFailedSection(span,p.X,p.Y) &&
                RidgeConvoy.Fits(map,Hull.Patrol,p.X,p.Y) && (clear?.Invoke(p) ?? true);
            bool Separate((int X,int Y) a,(int X,int Y) b) =>
                !Duel.TargetOverlap(Hull.Patrol,a.X,a.Y,Hull.Patrol,b.X,b.Y,map.Scale);
            if(!Fits(centre)) return null;
            // Prefer the original abreast positions. Where the actual deck is
            // narrower, stagger opposite lanes inside the same failure section.
            int step=Math.Max(1,map.Scale.Sweep(Hull.Patrol)/4);
            var widths=new[]{gap}.Concat(Enumerable.Range(1,(gap-1)/step).Select(i=>gap-i*step));
            for(int along=0;along<=gap;along=Math.Min(gap,along+step))
            {
                foreach(int across in widths)
                foreach(int direction in along==0 ? new[]{1} : new[]{1,-1})
                {
                    var left=DenialStation(map,span,along*direction,-across);
                    var right=DenialStation(map,span,-along*direction,across);
                    if(Fits(left) && Fits(right) && Separate(centre,left) && Separate(centre,right) && Separate(left,right))
                        return (left,centre,right);
                }
                if(along==gap) break;
            }
            return null;
        }

        private static int DenialField(RidgeMap map,RidgeConfig cfg) => DenialReach(map,cfg,i =>
        {
            var site=map.Spans[i];
            var finished=map.WithGround(map.OpenMask.With(i),i,site.Y,map.ClearedMask,farY:site.TY);
            return DenialLanes(finished,i)!=null;
        });

        private static readonly Lazy<RidgeMap> DenialAuthority=new(() =>
        {
            var normal=DenialRules(false);
            return Scenario.Situation.Proposals(PassageBoard(m=>DenialReach(m,normal)>=0,"crew and gun range"));
        });

        internal static IEnumerable<Checks.Family> FactionDenialFamilies()
        {
            foreach(bool fast in new[]{false,true})
            foreach(int seat in new[]{0,1})
            {
                string selector=$"DuelChecks.FactionDenial.{(fast ? "Fast" : "Normal")}.{seat}";
                yield return Checks.Family.Probe(Run,selector);
                void Run()
                {
                    RidgeMap? common=null;
                    RunDenialCase(fast,seat,timed:true,ref common);
                    Console.WriteLine($"PASS {selector} paid field deck, continuous AI denial and friendly veto, Watch 1x/3.7x/8x");
                }
            }
        }

        private static void RunFactionDenial()
        {
            RidgeMap? common=null;
            foreach(bool fast in new[]{false,true})
            for(int seat=0;seat<2;seat++)
                RunDenialCase(fast,seat,timed:false,ref common);
            Console.WriteLine("PASS paid field deck, continuous AI denial and friendly veto, both seats, Watch 1x/3.7x/8x");
        }

        private static void RunDenialCase(bool fast,int seat,bool timed,ref RidgeMap? common)
        {
            string key=FactionDenialKey(fast,seat);
            var authority=DenialAuthority.Value;
            var (setup,input)=Scenario.Situation.Load<FactionDenialInputs>(key,startGameplay:false,openingTerrain:authority);
            using var first=setup.Recording!;
            var terrain=setup.CheckpointTerrain;
            common??=terrain;
            Require(authority.SameSurvey(terrain) && authority.SameDeposits(terrain) &&
                common.SameSurvey(terrain) && common.SameDeposits(terrain),
                "Denial variants did not share the authoritative survey and private deposits");
            // Export may add the final fingerprint at a same-tick fixture cursor.
            // Continue that exact sealed journal at every rate, including 1x.
            var prefix=first.Capture();
            byte[]? traffic=null;
            foreach(bool friend in new[]{false,true})
            {
                byte[]? baseline=null;
                foreach(int speed in new[]{10,37,80})
                {
                    string mode=$"{(friend ? "friendly" : "hostile")}-{speed}";
                    var d=prefix.Timeline.Open(prefix.Timeline.End,terrain).VerifiedGame;
                    using var sibling=Scenario.Situation.ContinueBranch(key,d,prefix,mode);
                    var bytes=DenialWatch(d,sibling,input,key,mode,friend,speed,timed,out var staged,out var transition);
                    traffic??=staged;
                    baseline??=bytes;
                    string label=$"seat={seat} plan={d.Config.ThinkTicks} friend={friend} rate={speed}/10";
                    Require(traffic.SequenceEqual(staged),$"Denial setup changed {label}");
                    Require(baseline.SequenceEqual(bytes),$"Denial Watch archive changed {label}");
                    if(timed)
                        Scenario.ObserveOutcome("denial/"+mode,new
                        {
                            Seat=seat, Plan=d.Config.ThinkTicks, Friend=friend, Rate=speed,
                            Archive=ScenarioFiles.Hash(bytes), Transition=transition
                        },casePrefix:"SCENARIOS.DuelChecks.FactionDenial.");
                    if(speed!=10) Console.WriteLine($"PASS denial {label} archive matched 10/10");
                }
            }
        }

        internal sealed record FactionDenialInputs(bool Fast,int Seat,int Tick,int Span,int Gun,int Scout,
            int Left,int Right,int LeftX,int LeftY,int CentreX,int CentreY,int RightX,int RightY);

        private static string FactionDenialKey(bool fast,int seat)=>$"faction-denial-{(fast ? "fast" : "normal")}-{seat}";

        private static RidgeConfig DenialRules(bool fast)
        {
            var normal=RiverSettings();
            if(!fast) return normal;
            int plan=GridField("thinkTicks");
            Require(normal.TrySet(plan,RidgeConfig.Setting(plan).Min,out var rules),"Faster planning");
            return rules;
        }

        internal static (Duel Game,FactionDenialInputs Inputs) AuthorFactionDenial(bool fast,int seat)
        {
            // Stage observers and defenders around the field crossing chosen on this survey.
            var map=DenialAuthority.Value;
            var cfg=DenialRules(fast);
            var watch=new RidgeWatch(Side.FarShore,cfg,map,0);
            var d=watch.WatchFixture;
            Scenario.Record(d,snapshotEvery:cfg.ThinkTicks,fingerprintEvery:1);
            var v=d.View(seat);
            int span=DenialField(v.Layout,cfg);
            Require(span>=0,"No affordable surveyed field deck in range");
            var builder=Own(d,seat,Hull.Worker);
            int end=HomeLanding(v,span);
            var stand=CrewStand(v.Layout,span,end,builder.Kind);
            var site=v.Layout.Spans[span];
            d.StageReach(builder.Id,stand);
            Require(d.Apply(0,Ready) && d.Apply(1,Ready),"Field counter setup");
            Scenario.Order(d,seat,RidgeBridgePermit.Place(v.Layout,builder.Id,span,site.Y,site.TY));
            Advance(d,1+cfg.ThinkTicks*((cfg.BridgeTicks(v.Own,true)+cfg.ThinkTicks-1)/cfg.ThinkTicks));
            var live=d.View(seat);
            Require(live.Layout.Open(span) && live.Layout.SpanNearY(span)==site.Y &&
                live.Layout.SpanFarY(span)==site.TY && live.Stock==v.Stock-cfg.BridgePrice(v.Own,true),
                $"Paid deck failed {v.Layout.Code} seat={seat} span={span}, left={live.Passages[span].Left}");
            var terrain=live.Layout;
            int gap=terrain.Scale.Gap(Hull.Patrol,Hull.Patrol)+2;
            var lanes=DenialLanes(terrain,span,p=>d.OpenProjectStand(Hull.Patrol,p.X,p.Y)) ??
                throw new InvalidOperationException($"Paid deck {terrain.Code} span {span} has no clear three-Patrol setup");
            var (leftLane,centre,rightLane)=lanes;
            var traffic=new[]{leftLane,centre,rightLane};
            int Stage(Hull kind,int radius)
            {
                // Stay clear of the failing material and the working crew.
                int dir=end==0 ? -1 : 1;
                for(int reach=radius;reach>0;reach-=Math.Max(1,terrain.Scale.Service(kind)/2))
                foreach(int side in new[]{0,1,-1})
                {
                    var point=DenialStation(terrain,span,dir*reach,side*terrain.LaneClearance(span)/2);
                    long dx=point.X-centre.X,dy=point.Y-centre.Y;
                    if(dx*dx+dy*dy>(long)radius*radius || terrain.OnFailedSection(span,point.X,point.Y) ||
                        !terrain.FireLine(point.X,point.Y,centre.X,centre.Y) ||
                        traffic.Any(p=>Duel.TargetOverlap(Hull.Patrol,p.X,p.Y,kind,point.X,point.Y,terrain.Scale)) ||
                        !d.OpenProjectStand(kind,point.X,point.Y)) continue;
                    return d.FleetActor(seat,kind,point);
                }
                throw new InvalidOperationException($"No legal {kind} position on {terrain.Code} reach {span}");
            }
            int gun=Stage(Hull.Heavy,cfg.Reach(Hull.Heavy));
            int scout=Stage(Hull.Scout,cfg.Sight(Hull.Scout)-gap);
            int Traffic(int owner,(int X,int Y) point)
            {
                Require(terrain.OnFailedSection(span,point.X,point.Y) &&
                    d.OpenProjectStand(Hull.Patrol,point.X,point.Y),"Traffic must occupy a distinct supported lane");
                return d.FleetActor(owner,Hull.Patrol,point);
            }
            int left=Traffic(1-seat,leftLane);
            int right=Traffic(1-seat,rightLane);
            Require(d.OpenProjectStand(Hull.Patrol,centre.X,centre.Y),"No independent friendly control lane");
            return (d,new FactionDenialInputs(fast,seat,d.Tick,span,gun,scout,left,right,
                leftLane.X,leftLane.Y,centre.X,centre.Y,rightLane.X,rightLane.Y));
        }

        internal static bool AtFactionDenialCut(Duel game,FactionDenialInputs input,bool fast,int seat)
        {
            if(input.Fast!=fast || input.Seat!=seat || input.Tick!=game.Tick || !game.StagedSource ||
                !game.CanWatch || game.Solo || !game.AllActiveSeatsReady || !game.Config.Equals(DenialRules(fast)))
                return false;
            var view=game.View(seat);
            var map=view.Layout;
            int span=input.Span;
            if(span<map.PublicCount || span>=map.SpanCount || !map.Open(span) ||
                DenialStation(map,span,0)!=(input.CentreX,input.CentreY) ||
                !map.OnFailedSection(span,input.CentreX,input.CentreY) ||
                !game.OpenProjectStand(Hull.Patrol,input.CentreX,input.CentreY) ||
                !RidgeBridgePermit.Target(view,span))
                return false;
            var deck=map.Deck(span);
            double Across(int x,int y)=>(y-input.CentreY)*deck.Cos-(x-input.CentreX)*deck.Sin;
            bool Patrol(int id,int x,int y) => view.ReportedContact(id) is Contact actor && actor.Seat==1-seat &&
                actor.Kind==Hull.Patrol && (actor.X,actor.Y)==(x,y) && map.OnFailedSection(span,x,y) &&
                RidgeConvoy.Fits(map,Hull.Patrol,x,y);
            return view.ReportedContact(input.Gun) is { Kind:Hull.Heavy } gun && gun.Seat==seat &&
                view.ReportedContact(input.Scout) is { Kind:Hull.Scout } scout && scout.Seat==seat &&
                input.Left!=input.Right && Across(input.LeftX,input.LeftY)<0 && Across(input.RightX,input.RightY)>0 &&
                !Duel.TargetOverlap(Hull.Patrol,input.LeftX,input.LeftY,Hull.Patrol,input.RightX,input.RightY,map.Scale) &&
                Patrol(input.Left,input.LeftX,input.LeftY) && Patrol(input.Right,input.RightX,input.RightY);
        }

        internal static void VerifyFactionDenialHistory(Duel game,RecordedMatch cut,bool fast,int seat)
        {
            var cfg=DenialRules(fast);
            Require(cut.StartTick==0 && cut.EndTick==game.Tick && cut.Staged && !cut.StagedAtStart &&
                cut.SnapshotEvery==cfg.ThinkTicks && cut.FingerprintEvery==1 && cut.InputCount==8,
                "Denial lost the original paid deck or staging history");
            bool Fixture(int index,int tick)
            {
                var row=cut.Input(index);
                return row.Tick==tick && row.Origin==InputOrigin.Fixture && row.Seat==-1 && row.Accepted && row.Data!=null;
            }
            Require(Fixture(0,0),"Denial lost its original builder placement");
            for(int s=0;s<RidgeCapacity.PairedSeats;s++)
            {
                var ready=cut.Input(s+1);
                Require(ready.Origin==InputOrigin.Player && ready.Seat==s && ready.Tick==0 &&
                    ready.Accepted && ready.Order.Same(Ready),"Denial lost its original readiness");
            }
            var timeline=cut.Timeline;
            var cursor=timeline.Open(timeline.At(0,3),game.CheckpointTerrain);
            var before=cursor.VerifiedGame.View(seat);
            int span=DenialField(before.Layout,cfg);
            Require(span>=0 && cursor.VerifiedGame.AllActiveSeatsReady,"Replayed denial has no lawful deck");
            var builder=Own(cursor.VerifiedGame,seat,Hull.Worker);
            var site=before.Layout.Spans[span];
            var permit=cut.Input(3);
            Require(permit.Origin==InputOrigin.Player && permit.Seat==seat && permit.Tick==0 && permit.Accepted &&
                permit.Order.Same(RidgeBridgePermit.Place(before.Layout,builder.Id,span,site.Y,site.TY)),
                "Denial replay lost its actual paid construction order");
            int ticks=1+cfg.ThinkTicks*((cfg.BridgeTicks(before.Own,true)+cfg.ThinkTicks-1)/cfg.ThinkTicks);
            Require(ticks==cut.EndTick,"Denial replay changed the paid construction interval");
            cursor.Advance(ticks,4);
            var live=cursor.VerifiedGame.View(seat);
            Require(live.Layout.Open(span) && live.Layout.SpanNearY(span)==site.Y &&
                live.Layout.SpanFarY(span)==site.TY && live.Stock==before.Stock-cfg.BridgePrice(before.Own,true),
                "Denial replay changed construction cost, support or endpoints");
            for(int i=4;i<8;i++) Require(Fixture(i,ticks),"Denial lost an original staged observer or Patrol");
            cursor.Advance(ticks,cut.InputCount);
            Require(cursor.VerifiedGame.SaveState().SequenceEqual(game.SaveState()),
                "Denial replay changed the common pre-traffic authority");
        }

        private sealed record DenialTransition(int Start,int Plans,int Shots,int Warning,bool Open,int End);

        private static byte[] DenialWatch(Duel d,MatchRecording recording,FactionDenialInputs input,
            string key,string mode,bool friend,int speed,bool timed,out byte[] staged,out DenialTransition? transition)
        {
            transition=null;
            var cfg=d.Config;
            var verifiedTerrain=d.CheckpointTerrain;
            var (seat,span,gun,scout,left,right)=(input.Seat,input.Span,input.Gun,input.Scout,
                input.Left,input.Right);
            var centre=(X:input.CentreX,Y:input.CentreY);
            var watch=new RidgeWatch(d){SpeedTenths=speed};
            staged=d.SaveState();
            int ally=-1;
            if(friend)
            {
                var terrain=d.View(seat).Layout;
                var point=DenialStation(terrain,span,0);
                Require(terrain.OnFailedSection(span,point.X,point.Y) &&
                    d.OpenProjectStand(Hull.Patrol,point.X,point.Y),"Traffic must occupy a distinct supported lane");
                ally=d.FleetActor(seat,Hull.Patrol,point);
            }
            var before=d.View(seat);
            int first=recording.InputCount;
            Require(RidgeBridgePermit.Target(before,span) && before.Units.Count(u=>u.Id==left || u.Id==right)==2,
                $"Seat {seat} needs a live spotter and two visible hostile patrols");

            // Three volleys and the complete warning. Vary real frame batching
            // independently of the opponents' planning cadence.
            int ticks=1+2*cfg.Period(Hull.Heavy)+cfg.CollapseTicks;
            int perSecond=speed*Duel.Rate;
            long micros=(10000000L*ticks+perSecond-1)/perSecond;
            string label=$"seat={seat} plan={cfg.ThinkTicks} friend={friend} rate={speed}/10";
            string branchName=$"{key}/{mode}";
            using (timed ? Scenario.TimedGameplay(d,branchName) : default)
            {
                for(long t=0;t<micros;t+=20000)
                {
                    watch.Advance(Math.Min(20000,micros-t));
                    _=watch.Display(watch.Tick%3-1);
                }
                Require(d.Tick==before.Tick+ticks && d.Winner<0,$"Denial {label} stopped at {d.Tick}");
            }
            byte[] bytes;
            RecordedMatch archive;
            var due=Enumerable.Range(before.Tick,ticks).Where(cfg.AIDue).ToArray();
            using (Scenario.TimingVerification())
            {
                bytes=recording.Capture().Encode();
                if(speed!=10) return bytes; // All other rates must match this entire archive byte for byte.
                archive=RecordedMatch.Read(bytes);
                archive.Verify();
                var issued=archive.Inputs.Skip(first).ToArray();
                var attacks=issued.Where(i=>i.Order.Action==Maneuver.Breach).ToArray();
                for(int side=0;side<RidgeCapacity.PairedSeats;side++)
                    Require(issued.Where(i=>i.Origin==InputOrigin.Decision && i.Seat==side).Select(i=>i.Tick).SequenceEqual(due),
                        $"Denial {label} controller {side} missed its decision clock");
                Require(archive.Staged && issued.All(i=>i.Origin is InputOrigin.Controller or InputOrigin.Decision) &&
                    attacks.Length==(friend?0:1) && attacks.All(i=>i.Accepted && i.Seat==seat && i.Tick==before.Tick &&
                        i.Order.Unit==gun && i.Order.X==span),$"Wrong autonomous breach orders {label}");
            }

            // Retain the original one-sided decision and first shot check.
            // A deployed scout keeps the same occupied, visible field
            // crossing only while safe. Stage a legal siege position on
            // one fork. Both commanders see the same traffic on the deck.
            Duel RestoreDecision()
            {
                var timeline=archive.Timeline;
                return timeline.Open(timeline.At(before.Tick,first),verifiedTerrain).VerifiedGame;
            }
            if(!friend)
            foreach(bool threatened in new[]{false,true})
            {
                var sentry=RestoreDecision();
                using var journal=Scenario.Record(sentry);
                Scenario.Situation.CompareBranch(key,sentry,$"{mode}/sentry-{threatened}");
                using (timed ? Scenario.TimedGameplay(sentry,$"{branchName}/sentry-{threatened}") : default)
                {
                    Order(sentry,seat,Maneuver.Operate,scout,(int)FieldOp.Service);
                    int enemy=threatened ? sentry.ReachSiege(scout) : -1;
                    var cut=sentry.View(seat);
                    var eye=Actor(sentry,seat,scout);
                    Require(eye.Detail.Deployed && cut.Passages[span].Seen && cut.Layout.Open(span) &&
                        cut.Units.Any(u=>u.Id==left) && cut.Units.Any(u=>u.Id==right),"Missing deployed sentry control");
                    if(threatened)
                    {
                        var hostile=cut.Units.Single(c=>c.Id==enemy);
                        var shot=RidgeTargeting.PointLine(hostile,eye.X,eye.Y);
                        long reach=cut.Config.Reach(hostile.Kind);
                        Require(hostile.Kind==Hull.Heavy &&
                            RidgeConvoy.Fits(cut.Layout,Hull.Heavy,hostile.X,hostile.Y),
                            "Scout clearance admitted an unsupported Heavy");
                        Require(cut.Hostile(hostile.Seat) && shot.Square<=reach*reach &&
                            cut.Layout.FireLine(shot.X,shot.Y,eye.X,eye.Y),"Missing direct hostile fire");
                    }
                    sentry.Think(seat);
                    Require(Actor(sentry,seat,scout).Detail.Deployed!=threatened,
                        $"Deployed scout failed danger check {label} threatened={threatened}");
                }
                using var verification=Scenario.TimingVerification();
                var result=journal.Capture();
                result.Verify();
                Require(result.Inputs.Count(i=>i.Origin==InputOrigin.Controller && i.Seat==seat &&
                    i.Order.Unit==scout && i.Order.Action==Maneuver.Operate &&
                    i.Order.X==(int)FieldOp.StandDown && i.Accepted)==(threatened ? 1 : 0),
                    "Scout failed to issue the expected stand-down");
            }
            var solo=RestoreDecision();
            using (timed ? Scenario.TimedGameplay(solo,$"{branchName}/first-shot") : default)
            {
                solo.Think(seat);
                Require(Actor(solo,seat,scout).Detail.Deployed && (Actor(solo,seat,gun).State==Work.Breach)!=friend,
                    $"Missing spotter or wrong breach decision {label}");
                solo.Step();
                Require((solo.View(seat).Passages[span].Health<before.Passages[span].Health)!=friend,
                    $"First shot disagreed with the controller {label}");
            }

            // Fork before both decisions. Run fresh opponents every turn,
            // including the faster plan that falls between salvos.
            var branch=RestoreDecision();
            using var replan=timed ? Scenario.TimedGameplay(branch,$"{branchName}/replan") : default;
            int warning=0,shots=0,health=before.Passages[span].Health;
            for(int turn=before.Tick+1;turn<=d.Tick;turn++)
            {
                branch.WatchTick();
                Require(branch.Tick==turn,$"Denial fork {label} stopped at {branch.Tick}, winner={branch.Winner}");
                var report=branch.View(seat);
                var deck=report.Passages[span];
                if(branch.Tick==before.Tick+1)
                    Require(Actor(branch,seat,scout).Detail.Deployed &&
                        (Actor(branch,seat,gun).State==Work.Breach)!=friend && (deck.Health<health)!=friend,
                        $"Spotting or first shot {label}");
                if(friend)
                    Require(deck.Seen && deck.Open && deck.Warning==0 && deck.Health==health &&
                        At(Actor(branch,seat,ally),centre),$"Friendly veto {label} failed at {branch.Tick}");
                else
                {
                    if(deck.Health<health) shots++;
                    if(deck.Warning>0 && warning==0) warning=branch.Tick;
                    Require(deck.Seen && deck.Open==(branch.Tick<d.Tick) && (warning==0 ||
                        deck.Health==0 && deck.Warning==d.Tick-branch.Tick),
                        $"Denial {label} tick={branch.Tick} open={deck.Open} hp={deck.Health} warning={deck.Warning}");
                    health=deck.Health;
                }
            }
            Require((friend || shots==3 && warning==d.Tick-cfg.CollapseTicks) &&
                branch.SaveState().SequenceEqual(d.SaveState()),$"Replanned denial differs {label} at {d.Tick}");
            transition=new(before.Tick,due.Length,shots,warning,branch.View(seat).Layout.Open(span),d.Tick);
            Console.WriteLine($"PASS denial {label} start={before.Tick} plans={due.Length} shots={shots} warning={warning} " +
                $"open={transition.Open} at {d.Tick}");
            return bytes;
        }

        // The autonomous pair uses only Think. The separate guided pair
        // changes orders, keeping stock, costs, site rules and fog intact.
        private static void FactionOpening(Side west,bool guided=false)
        {
            var map=RidgeMap.Generate(68231,false);
            var cfg=RidgeConfig.Standard;
            var d=Scenario.Open(Arena.Ridge,west,west==Side.FarShore ? Side.Custodians : Side.FarShore,cfg,false,map);
            d.Think(0);
            d.Think(1);
            Require(d.AllActiveSeatsReady && cfg.Fog,"Faction opening must use two committed, screened opponents");
            d.Step();
            var reports=new[]{new FactionReport(d.View(0),guided),new FactionReport(d.View(1),guided)};
            string mode=guided ? "guided" : "autonomous";
            const int openingTickLimit=40_000;
            const int statusInterval=openingTickLimit/4;
            int nextStatusTick=statusInterval;
            while (d.Tick<=openingTickLimit && d.Winner<0)
            {
                bool statusDue=guided && d.Tick>=nextStatusTick;
                for (int seat=0;seat<2;seat++)
                {
                    var before=d.View(seat);
                    if (guided) reports[seat].Guide(d,before);
                    else d.Think(seat);
                    var after=d.View(seat);
                    reports[seat].Observe(before,after);
                    if (guided) reports[seat].ReportGuidedProgress(after,statusDue);
                }
                if (statusDue) nextStatusTick+=statusInterval;
                if (reports.All(r=>r.Complete))
                {
                    if (guided)
                    {
                        int clinicSeat=west==Side.Custodians ? 0 : 1;
                        Console.WriteLine($"GUIDED_OPENING phase=clinic-circuit tick={d.Tick} seat={clinicSeat}");
                        reports[clinicSeat].ShareCircuit(d);
                    }
                    foreach(var report in reports) Console.WriteLine($"PASS {mode} {map.Code} {report}");
                    return;
                }
                for(int tick=0;tick<cfg.ThinkTicks;tick++)
                {
                    d.Step();
                    foreach(var report in reports) report.ObserveCommission(d);
                }
            }
            throw new InvalidOperationException($"Incomplete {mode} opening at {d.Tick} on {map.Code}: " +
                string.Join(" / ",reports.Select((report,seat)=>report.Status(d.View(seat)))));
        }

        private sealed partial class FactionReport
        {
            private readonly int seat;
            private readonly Side side;
            private readonly HashSet<Hull> orders=new();
            private readonly Dictionary<Hull,int> arrived=new();
            private readonly Dictionary<string,int> actions=new();
            private readonly Dictionary<int,(int Credits,int Delivered)> transfers=new();
            private int shop,originX,originY,destination;
            private int supports;
            private (string Site,string Receipt,string Study,string Choice,string Effect)? reportedGuidedBranches;
            internal FactionReport(DuelView start,bool guided)
            {
                seat=start.Seat;
                side=start.Own;
                if (guided) planner=Duel.TrialOpponent();
                Require(start.Stock==start.Config.StartAlloy && start.Rare==0 && start.Doctrine==0 &&
                    start.Delivered==0 && start.DeliveredRare==0 && start.Research==0 &&
                    start.HomeWorks.Phase==SitePhase.Cold && !start.HomeWorks.Committed &&
                    !start.Units.Any(c=>RidgeDesigns.Added(c.Kind)),"Expected an ordinary economic opening");
            }
            internal bool Complete=>BranchesComplete && (planner!=null || CatalogueComplete);
            internal void ReportGuidedProgress(DuelView view,bool periodic)
            {
                var earned=(site,receipt,study,choice,effect);
                if (!periodic && reportedGuidedBranches is {} previous && earned==previous) return;
                reportedGuidedBranches=earned;
                Console.WriteLine($"GUIDED_OPENING phase=opening tick={view.Tick} {Status(view)}");
            }
            private bool AllDesignsArrived()
            {
                foreach (var design in RidgeDesigns.All)
                    if (design.Side==side && (!orders.Contains(design.Kind) || !arrived.ContainsKey(design.Kind))) return false;
                return true;
            }
            private bool CatalogueComplete=>supports==2 && AllDesignsArrived() &&
                (side==Side.Custodians ? actions.ContainsKey("clinic") && actions.ContainsKey("ward") &&
                    actions.ContainsKey("sluice receipt") && actions.ContainsKey("service") :
                    actions.ContainsKey("survey") && actions.ContainsKey("transfer receipt") &&
                    actions.ContainsKey("canopy") && actions.ContainsKey("relocated"));
            internal void Observe(DuelView before,DuelView after)
            {
                ObserveBranches(before,after);
                if (planner!=null) return;
                int tick=before.Tick;
                void Seen(string label) { if (!actions.ContainsKey(label)) actions.Add(label,tick); }
                int links=0;
                foreach (var c in after.Units)
                {
                    if (c.Seat!=seat) continue;
                    if (c.Placement && RidgeDesigns.Added(c.PlannedKind))
                    {
                        Require(RidgeDesigns.Supports(side,c.PlannedKind),"Wrong faction foundation");
                        orders.Add(c.PlannedKind);
                    }
                    foreach (var j in c.Jobs)
                    {
                        if (!RidgeDesigns.Added(j.Kind)) continue;
                        Require(RidgeDesigns.Supports(side,j.Kind) && RidgeDesigns.CanProduce(c.Kind,j.Kind) &&
                            j.Alloy==after.Config.Price(j.Kind) && j.Rare==after.Config.RareCost(j.Kind),
                            $"Invalid specialist receipt at {c.Kind} for {j.Kind}");
                        orders.Add(j.Kind);
                    }
                    if (!RidgeDesigns.Added(c.Kind)) continue;
                    if (c.BuildTicks>0) { orders.Add(c.Kind); continue; }
                    if (!arrived.ContainsKey(c.Kind)) arrived[c.Kind]=tick;
                    if (c.Kind is Hull.Substation or Hull.Crane) links++;
                    if (c.Kind==Hull.Clinic && c.Detail.Deployed && !c.Detail.Offline && after.Units.Any(w=>
                        w.Seat==seat && w.Kind==Hull.Worker && w.Detail.Mode==FieldOp.Service && w.Detail.Target==c.Id))
                        Seen("clinic");
                    if (c.Kind==Hull.Ward && c.Detail.Deployed) Seen("ward");
                    if (c.Kind==Hull.Sluice && c.Crew.Credits>0) Seen("sluice receipt");
                    if (c.Kind==Hull.Procession && c.Detail.Mode==FieldOp.Service && !c.Detail.Offline &&
                        c.GridHeld==0 && before.Units.Any(p=>p.Id==c.Id && p.Detail.Mode==FieldOp.Service))
                        Seen("service");
                    if (c.Kind==Hull.Thimble && c.Detail.Deployed) Seen("survey");
                    if (c.Kind==Hull.Sifter && c.Detail.Mode==FieldOp.Transfer) Seen("transfer");
                    if (c.Kind==Hull.Thimble && c.Detail.Mode==FieldOp.Transfer)
                    {
                        if (transfers.TryGetValue(c.Id,out var paid) && c.Crew.Credits>paid.Credits &&
                            after.Delivered>paid.Delivered) Seen("transfer receipt");
                        if (c.Cargo>0) transfers[c.Id]=(c.Crew.Credits,after.Delivered);
                    }
                    if (c.Kind==Hull.Parasol && c.Detail.Deployed) Seen("canopy");
                    if (c.Kind==Hull.Mover && c.Detail.Load!=0 && !c.Detail.Returning)
                    {
                        Seen("lifting");
                        shop=c.Detail.Load;
                        originX=c.Detail.OriginX;
                        originY=c.Detail.OriginY;
                        destination=c.Detail.Destination;
                    }
                    if (c.Kind==Hull.Workshop && c.Id==shop && (c.X,c.Y)!=(originX,originY) &&
                        after.Units.Any(p=>p.Id==destination && p.Kind==Hull.Crane &&
                            RidgeActions.LiftReach(c.X,c.Y,p.X,p.Y))) Seen("relocated");
                    if (c.State==Work.Engineer) Seen(c.Kind+" bridge");
                    if (c.Detail.Mode==FieldOp.Sweep) Seen("sweep");
                    if (c.Detail.Mode==FieldOp.Dislodge) Seen("dislodge");
                    if (c.Detail.Mode is FieldOp.Sweep or FieldOp.Dislodge &&
                        !before.Units.Any(p=>p.Id==c.Id && p.Detail.Mode==c.Detail.Mode))
                        Require(before.Units.Any(e=>e.Seat!=seat && e.Id==c.Detail.Target),
                            "Specialist order selected a hidden opponent");
                }
                supports=Math.Max(supports,links);
            }
            public override string ToString()=>$"seat {seat} {side}, {Branches}" +
                (planner!=null ? "" : $" ordered {string.Join(",",orders)} " +
                $"released {string.Join(",",arrived.Select(p=>p.Key+"@"+p.Value))} links {supports} " +
                $"actions {string.Join(",",actions.Select(p=>p.Key+"@"+p.Value))}");
        }

        // Staged positions only. A deployed support is worth countering
        // despite a closer guard. Against the same pair beyond detection,
        // the command and serialized seat report must agree with no support.
        public static void FactionResponse()
        {
            var map=RidgeMap.Generate(68231,false).WithPrivateDeposits();
            var cfg=RidgeConfig.Standard;
            for(int seat=0;seat<2;seat++)
            {
                int other=1-seat;
                Hull role=seat==0 ? Hull.Ward : Hull.Parasol;
                Duel Start() => Scenario.Open(Arena.Ridge,Side.FarShore,Side.Custodians,cfg,false,map);
                var shown=Start();
                var hidden=Start();
                var absent=Start();
                var v=shown.View(seat);
                var own=v.Layout.Pad(v.HomePad);
                var direction=shown.View(other).Layout.Pad(shown.View(other).HomePad);
                int dir=own.X>direction.X ? -1 : 1;
                (int X,int Y) FindSite(int viewer,int sign,(int X,int Y)? avoid=null)
                {
                    var local=shown.View(viewer);
                    for(int px=OriginX-map.Margin+24000;px<OriginX+map.Margin-24000;px+=7000)
                    for(int y=map.Top+15000;y<map.Bottom-15000;y+=7000)
                    {
                        int end=px+sign*6000;
                        if(avoid is {} last && Battlefield.Length(last.X-px,last.Y-y)<2*cfg.Sight(Hull.Heavy) ||
                            !v.Layout.Clear(px,y,end,y) || !v.Layout.FireLine(px,y,end,y) ||
                            !shown.OpenProjectStand(role,end,y) || !shown.OpenProjectStand(Hull.Heavy,px,y) ||
                            !shown.OpenProjectStand(Hull.Patrol,px-sign*3000,y) ||
                            local.Units.Any(c=>Math.Abs(c.X-px)<30000 && Math.Abs(c.Y-y)<30000) ||
                            avoid!=null && v.Units.Any(c=>Math.Abs(c.X-end)<30000 && Math.Abs(c.Y-y)<30000)) continue;
                        return (px,y);
                    }
                    throw new InvalidOperationException("No unoccupied counterplay lane");
                }
                var spot=FindSite(seat,dir);
                var far=FindSite(other,-dir,spot);
                int gun=0,target=0;
                foreach(var d in new[]{shown,hidden,absent})
                {
                    gun=d.FleetActor(seat,Hull.Heavy,spot);
                    int decoy=d.FleetActor(other,Hull.Patrol,(spot.X-dir*3000,spot.Y));
                    int plant=d==absent ? 0 : d.FleetActor(other,role,d==shown ?
                        (spot.X+dir*6000,spot.Y) : (far.X-dir*6000,far.Y));
                    Require(d.Apply(0,Ready) && d.Apply(1,Ready),"Faction counter setup");
                    Order(d,seat,Maneuver.Stance,gun,(int)FirePolicy.Hold);
                    Order(d,other,Maneuver.Stance,decoy,(int)FirePolicy.Hold);
                    if (plant>0) Order(d,other,Maneuver.Operate,plant,(int)FieldOp.Deploy);
                    Advance(d,1+cfg.ThinkTicks*((cfg.RepairTicks+cfg.ThinkTicks-1)/cfg.ThinkTicks));
                    if (d==shown)
                    {
                        target=plant;
                        Require(Actor(d,seat,target).Detail.Deployed,"Visible field support failed to deploy");
                    }
                    else if (d==hidden) Require(!d.View(seat).Units.Any(c=>c.Id==plant),"Hidden field support was visible");
                    Order(d,seat,Maneuver.Stance,gun,(int)FirePolicy.Free);
                    d.Think(seat);
                }
                Require(Actor(shown,seat,gun).AttackId==target,$"No legal {role} counter from seat {seat}");
                Require(SeatPacket(hidden.View(seat)).SequenceEqual(SeatPacket(absent.View(seat))),
                    $"A hidden {role} altered the seat {seat} decision");
            }
            Console.WriteLine("PASS staged support counter and hidden/absent comparison for both seats");
        }
    }
}
