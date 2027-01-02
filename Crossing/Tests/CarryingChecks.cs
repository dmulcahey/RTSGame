#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using static Crossing.RidgeLayout;

namespace Crossing
{
    public static partial class DuelChecks
    {
        // Test windows and spacing retain the original five-row mixed control.
        private const int CarryingSeconds=60, MixedRows=5, MixedSetbackMm=2000, RowPaddingMm=100;

        private static string CarryingCase(bool compact,string leaf) => $"carrying.{(compact ? "C" : "W")}.{leaf}";

        private static void ObserveCarrying(string name,object facts) =>
            Scenario.ObserveOutcome(name,facts,"BOARD_LIBRARY."+name);

        private static void ObserveCarrying(RidgeMap map,string leaf,object facts) =>
            ObserveCarrying(CarryingCase(map.Span!=0,leaf),facts);

        // Equal-length horizontal traffic lanes compare physical travel and
        // load timing. Keep permit IDs independent of the two sample indices.
        private static int[] CarryingPair(RidgeMap m)=>Enumerable.Range(0,m.PublicCount)
            .Where(i=>m.Open(i) && m.SpanNearY(i)==m.SpanFarY(i))
            .OrderByDescending(m.SpanY).Take(2).ToArray();

        private static RidgeMap CarryingSurvey(bool compact) =>
            PassageBoard(m=>CarryingPair(m).Length==2,
                "two surveyed traffic decks",compact,compact ? 4 : ProjectSeed);

        private static void CheckCarryingSurvey(RidgeMap survey,bool compact)
        {
            Require(survey.SourceSeed is int actual && survey.SameSurvey(RidgeMap.Generate(actual,compact)) &&
                (survey.Span!=0)==compact && survey.Rich && survey.Expanded &&
                (survey.Width,survey.Height)==RidgeMap.SurveyDimensions(compact) && survey.Playable(),
                $"Unexpected capacity survey {survey.Code}");
            ObserveCarrying(survey,"survey",new { Compact=survey.Span!=0, Seed=survey.SourceSeed,
                Stamp=survey.SurveyStamp, survey.Width,survey.Height, Pair=CarryingPair(survey) });
            Console.WriteLine($"PASS carrying survey {survey.Code} stamp={survey.SurveyStamp:X16} seed={survey.SourceSeed}");
        }

        private static RidgeMap FieldReliefSurvey(bool compact) =>
            // The compact bottleneck remains in CarryingSurvey. This
            // second reach has turning space for its largest rigs.
            PassageBoard(m=>FieldSlot(m.ForDeployment(),i=>m.SpanNearY(i)==m.SpanFarY(i))>=0,
                "aligned field relief",compact,compact ? 119 : ProjectSeed).ForDeployment();

        private static IEnumerable<Checks.Family> CarryingFamilies()
        {
            yield return Checks.Family.Probe(WardUnsupportedTurn,"carrying.ward-unsupported");
            yield return Checks.Family.Probe(WardSupportedTurn,"carrying.ward-supported");
            yield return Checks.Family.Probe(SameBankFreight,"carrying.loaded-thimble");
            foreach(bool compact in new[]{false,true})
            {
                string width=compact ? "C" : "W";
                string prefix="carrying."+width+".";
                yield return Checks.Family.Probe(() => CheckCarryingSurvey(CarryingSurvey(compact),compact),prefix+"survey");
                yield return Checks.Family.Probe(() => FieldRelief(FieldReliefSurvey(compact)),prefix+"field-relief");
                yield return Checks.Family.Probe(() => CarryingThroughput(compact),prefix+"throughput");
                yield return Checks.Family.Probe(() => CarryingLeads(compact),prefix+"leads");
                foreach(var kind in Enum.GetValues<Hull>().Where(RidgeStats.Mobile))
                    yield return Checks.Family.Probe(() => CarryingArea(CarryingSurvey(compact).ForDeployment(),kind),
                        prefix+"hull."+kind);
                yield return Checks.Family.Probe(() => CarryingDetours(CarryingSurvey(compact).ForDeployment()),prefix+"detours");
                yield return Checks.Family.Probe(() => CarryingEvacuation(CarryingSurvey(compact)),prefix+"evacuation");
                yield return Checks.Family.Probe(() => CarryingExits(compact),prefix+"exits");
            }
        }

        internal static void CarryingChecks()
        {
            WardUnsupportedTurn();
            WardSupportedTurn();
            SameBankFreight();
            foreach(bool compact in new[]{false,true})
            {
                var survey=CarryingSurvey(compact);
                CheckCarryingSurvey(survey,compact);
                var map=survey.ForDeployment();
                FieldRelief(FieldReliefSurvey(compact));
                CarryingThroughput(compact);
                CarryingLeads(compact);
                foreach(var kind in Enum.GetValues<Hull>().Where(RidgeStats.Mobile))
                    CarryingArea(map,kind);
                CarryingDetours(map);
                CarryingEvacuation(survey);
                CarryingExits(compact);
                Console.WriteLine($"PASS carrying controls {survey.Code} seed={survey.SourceSeed} rules={RidgeConfig.Standard.Digest:X8}");
            }
        }

        // This compact opening has a narrow same-bank return. The
        // freight planner used to loop over the main bridge twice and
        // lose the route entirely after either bridge fell. Keep both
        // crossings closed in the public clearance query. If the survey
        // changes, retain the narrow passage and a real breach control.
        private const int SameBankFreightSeed=116658273;
        internal sealed record SameBankFreightInputs(int Tick,int Freight,int Node,int X,int Y,int Cargo);

        internal static (Duel Game,SameBankFreightInputs Inputs) AuthorSameBankFreight()
        {
            const Hull kind=Hull.Thimble;
            var field=Scenario.Situation.Proposals(RidgeMap.Generate(SameBankFreightSeed,true));
            var game=Scenario.Open(Arena.Ridge,Side.FarShore,Side.Custodians,
                survey:field);
            CapacityStart(game);
            var opening=game.View(0);
            int node=HomeNode(opening.HomePad),host=Own(game,0,Hull.Base).Id;
            Order(game,0,Maneuver.Train,host,(int)kind);
            var queued=game.View(0);
            var paid=Actor(game,0,host).Jobs.Single();
            Require(paid.Kind==kind && paid.Alloy==game.Config.Price(kind) &&
                queued.Stock==opening.Stock-paid.Alloy,
                "Freight collector did not reserve a paid training slot.");
            Until(game,game.Config.Duration(kind)+Duel.Rate,
                ()=>game.View(0).Units.Any(c=>c.Seat==0 && c.Kind==kind),"Missing freight collector");
            int id=Own(game,0,kind).Id;
            var beforeLoad=game.View(0);
            Order(game,0,Maneuver.Gather,id,node);
            Until(game,CarryingSeconds*Duel.Rate,()=>Actor(game,0,id).Cargo>0,"Missing freight load");
            Order(game,0,Maneuver.Stop,id);
            var rig=Actor(game,0,id);
            var loaded=game.View(0);
            Require(rig.Cargo==game.Config.Load(false) && loaded.Stock==beforeLoad.Stock &&
                loaded.Delivered==beforeLoad.Delivered,
                "Freight control lost its full load or credited it before delivery.");
            return (game,new SameBankFreightInputs(game.Tick,id,node,rig.X,rig.Y,rig.Cargo));
        }

        internal static bool AtSameBankFreightCut(Duel game,SameBankFreightInputs inputs)
        {
            var view=game.View(0);
            var rig=view.ReportedContact(inputs.Freight);
            return game.Tick==inputs.Tick && game.SourceSeed==SameBankFreightSeed && game.CheckpointTerrain.Span!=0 &&
                HomeNode(view.HomePad)==inputs.Node && rig!=null && rig.Seat==0 && rig.Kind==Hull.Thimble &&
                rig.State==Work.Idle && (rig.X,rig.Y,rig.Cargo)==(inputs.X,inputs.Y,inputs.Cargo) &&
                rig.Cargo==game.Config.Load(false);
        }

        private static void SameBankFreight()
        {
            const Hull kind=Hull.Thimble;
            var (game,inputs)=Scenario.Situation.Load<SameBankFreightInputs>("same-bank-freight",startGameplay:false);
            var rig=Actor(game,0,inputs.Freight);
            var known=game.View(0).Layout;
            var closed=known.WithPassages(default);
            var start=(rig.X,rig.Y);
            int span=Enumerable.Range(0,known.PublicCount).Where(known.Open)
                .OrderBy(i=>Math.Abs((long)known.SpanX(i)-rig.X)+Math.Abs((long)known.SpanY(i)-rig.Y)).First();
            int end=RidgeBridgePermit.EndOf(known,span,rig.X,rig.Y);
            var west=known.Approach(span,end);
            var east=known.Approach(span,1-end);
            Require(rig.Cargo==game.Config.Load(false) &&
                RidgeConvoy.Clear(known,kind,west.X,west.Y,east.X,east.Y) &&
                !RidgeConvoy.Clear(closed,kind,west.X,west.Y,east.X,east.Y),
                "Freight control lost its load or ignored deck damage");
            var outward=SurveyRoute(closed,start,west,kind,"Same-bank freight ");
            var inward=SurveyRoute(closed,west,start,kind,"Same-bank return ");
            ObserveCarrying("carrying.loaded-thimble",new { rig.Cargo,Span=span,Outward=outward,Inward=inward,
                Closed=closed.OpenMask.IsEmpty });
        }

        private static void WardUnsupportedTurn()
        {
            const Hull kind=Hull.Ward;
            // Retain the original false-positive fixture. Both straight
            // translations fit separately, but the second would yaw a Ward
            // on unsupported ground. An alternate legal route is allowed.
            var field=RidgeMap.Generate(615,true,RidgeConfig.Standard.CoverCount).ForDeployment();
            int id=Enumerable.Range(0,field.PublicCount).Single(i=>
                field.BridgeAnchor(i,0)==(480000,-458000) && field.BridgeAnchor(i,1)==(514000,-458000));
            var one=field.WithPassages(PassageSet.Only(id));
            var a=one.Approach(id,0);
            var b=one.Approach(id,1);
            var t=TurnAt(one,id,kind,0);
            int x=a.X+Battlefield.CornerPad,y=a.Y+one.LaneClearance(id)+Battlefield.CornerPad;
            int arrival=RidgeConvoy.Bearing(a.X-x,a.Y-y);
            bool direct=RidgeConvoy.Clear(one,kind,a.X,a.Y,b.X,b.Y,arrival);
            Require(RidgeConvoy.Fits(one,kind,x,y,arrival) && !RidgeConvoy.Fits(one,kind,x,y) &&
                !RidgeConvoy.Fits(one,kind,a.X,a.Y) && !RidgeConvoy.Fits(one,kind,t.X,t.Y) &&
                RidgeConvoy.Clear(one,kind,x,y,a.X,a.Y,arrival) &&
                RidgeConvoy.Clear(one,kind,a.X,a.Y,b.X,b.Y) &&
                !direct &&
                !RidgeConvoy.Clear(one,kind,x,y,b.X,b.Y) &&
                !RidgeConvoy.Clear(one.WithPassages(default),kind,a.X,a.Y,b.X,b.Y),
                $"Ward lost incompatible-heading control on {one.Code} {id}");
            var alternative=RidgeConvoy.Plan(one,kind,x,y,b.X,b.Y,heading:arrival);
            if(alternative!=null)
            {
                Require(alternative.Count>0 && alternative.Last()==b,"Ward alternate stopped short");
                foreach(var p in alternative)
                {
                    Require(RidgeConvoy.Clear(one,kind,x,y,p.X,p.Y,arrival),
                        $"Ward turned without clearance at {x}/{y}");
                    if((x,y)!=p)arrival=RidgeConvoy.Bearing(p.X-x,p.Y-y);
                    (x,y)=p;
                }
            }
            ObserveCarrying("carrying.ward-unsupported",new { Span=id,Direct=direct,Turns=alternative?.Count });
        }

        // A Ward has to turn on land, then drive straight through the
        // narrow throat. On this surveyed lip a dry offset lies inside the
        // longitudinal interval but outside the deck. Treating it as already
        // on the steel discarded a provably open turn in both directions.
        private static void WardSupportedTurn()
        {
            const Hull kind=Hull.Ward;
            // Choose physical prerequisites before consulting the planner. A
            // pair of aligned sweeps with incompatible headings is no turn.
            bool Fits(RidgeMap m,int i)
            {
                if(!m.Open(i) || m.SpanNearY(i)!=m.SpanFarY(i) || m.Scale.Wall(kind)<=m.LaneClearance(i))
                    return false;
                var one=m.WithPassages(PassageSet.Only(i));
                var a=TurnAt(one,i,kind,0);
                var b=TurnAt(one,i,kind,1);
                int x=a.X+Battlefield.CornerPad,y=a.Y+one.LaneClearance(i)+Battlefield.CornerPad;
                return one.TurnClear(kind,x,y,a.X,a.Y) && one.TurnClear(kind,a.X,a.Y,x,y) &&
                    RidgeConvoy.Fits(one,kind,b.X,b.Y) &&
                    RidgeConvoy.Clear(one,kind,a.X,a.Y,b.X,b.Y) &&
                    RidgeConvoy.Clear(one,kind,b.X,b.Y,a.X,a.Y) &&
                    !RidgeConvoy.Clear(one,kind,x,y,b.X,b.Y);
            }
            var survey=PassageBoard(m=>
            {
                var deployed=m.ForDeployment();
                return Enumerable.Range(0,deployed.PublicCount).Any(i=>Fits(deployed,i));
            },"Ward landing",true,615).ForDeployment();
            int span=Enumerable.Range(0,survey.PublicCount).First(i=>Fits(survey,i));
            var map=survey.WithPassages(PassageSet.Only(span));
            var west=TurnAt(map,span,kind,0);
            var east=TurnAt(map,span,kind,1);
            int width=map.LaneClearance(span);
            var offset=(X:west.X+Battlefield.CornerPad,Y:west.Y+width+Battlefield.CornerPad);
            var mid=(X:map.SpanX(span),Y:map.SpanY(span));
            int bearing=RidgeConvoy.Bearing(1,0);
            Require(map.Scale.Wall(kind)>width && offset.X>west.X && offset.X<east.X &&
                offset.Y>west.Y+width && map.TurnClear(kind,offset.X,offset.Y,west.X,west.Y) &&
                map.TurnClear(kind,west.X,west.Y,offset.X,offset.Y) &&
                RidgeConvoy.Fits(map,kind,west.X,west.Y) && RidgeConvoy.Fits(map,kind,east.X,east.Y) &&
                RidgeConvoy.Fits(map,kind,mid.X,mid.Y,bearing) && !RidgeConvoy.Fits(map,kind,mid.X,mid.Y) &&
                RidgeConvoy.Clear(map,kind,west.X,west.Y,east.X,east.Y) &&
                !RidgeConvoy.Clear(map,kind,offset.X,offset.Y,east.X,east.Y) &&
                !RidgeConvoy.Clear(map.WithPassages(default),kind,west.X,west.Y,east.X,east.Y),
                $"Lost Ward turn, narrow crossing or closed control on {map.Code}");
            Console.WriteLine($"WARD positive survey={map.SurveyStamp:X16} seed={survey.SourceSeed} span={span} "+
                $"turn={west} offset={offset} goal={east}");
            var traffic=new List<(int,int,int,int)>{(mid.X-1,mid.Y-width,mid.X+1,mid.Y+width)};
            var turns=new List<int>();
            foreach(var (start,goal) in new[]{(offset,east),(east,offset),(offset,mid),(mid,offset)})
            {
                int heading=start==mid ? RidgeConvoy.Bearing(-1,0) : -1;
                var path=RidgeConvoy.Plan(map,kind,start.X,start.Y,goal.X,goal.Y,heading:heading);
                string trace=path==null ? "null" : string.Join(" ",path);
                Require(path!=null && path.Count>0 && path.Contains(west) && path.Last()==goal,
                    $"Ward missed dry turn {west} on {start} to {goal} survey={map.SurveyStamp:X16} " +
                    $"seed={survey.SourceSeed} span={span} path={trace}");
                turns.Add(path!.Count);
                var at=start;
                foreach(var p in path!)
                {
                    Require(RidgeConvoy.Clear(map,kind,at.X,at.Y,p.X,p.Y,heading),
                        $"Ward clipped surveyed ground at {at} to {p}");
                    if(at!=p)heading=RidgeConvoy.Bearing(p.X-at.X,p.Y-at.Y);
                    at=p;
                }
                if(start!=mid && goal!=mid)
                    Require(Duel.CrossesDeck(map,span,start.X,start.Y,path!) &&
                        RidgeConvoy.Plan(map,kind,start.X,start.Y,goal.X,goal.Y,traffic)==null,
                        $"Ward missed the real deck or entered a parked hull from {start}");
            }
            ObserveCarrying("carrying.ward-supported",new { Span=span,Turns=turns,Wall=map.Scale.Wall(kind),Width=width });
            Console.WriteLine($"PASS Ward turning clearance, reciprocal deck and midpoint routes and occupied refusal on {map.Code}");
        }

        // Sample a separate square lattice at each class's own minimum spacing.
        // These are possible stationary centres on the public terrain, including
        // isolated pockets. Counts cannot be added or used as population caps.
        private static void CarryingArea(RidgeMap map,Hull kind)
        {
            bool sea=RidgeStats.Marine(kind);
            int gap=map.Scale.Gap(kind,kind), free=0, cells=0;
            int reach=RidgeBridgePermit.Gun(kind,RidgeStats.Speed(kind),RidgeConfig.Standard.Damage(kind))
                ? RidgeConfig.Standard.Reach(kind) : 0;
            int[] shots=new int[map.PublicCount];
            for(int y=map.Top+gap/2;y<map.Bottom;y+=gap)
            for(int x=OriginX-map.Margin+gap/2;x<OriginX+map.Margin;x+=gap)
            {
                cells++;
                if(sea ? !RidgeFleet.Navigable(map,x,y) : !RidgeConvoy.Fits(map,kind,x,y)) continue;
                free++;
                if(reach==0) continue;
                for(int span=0;span<map.PublicCount;span++)
                {
                    int centre=map.SpanX(span),target=map.SpanY(span);
                    if(Math.Abs(x-centre)<=reach && Math.Abs(y-target)<=reach &&
                        new RidgeShotLine(x,y,centre,target).Within(map,reach)) shots[span]++;
                }
            }
            Require(free>0 && free<cells,$"{map.Code} no distinct usable area for {kind}");
            if(kind is Hull.Patrol or Hull.Heavy or Hull.Lead)
                Require(shots.All(n=>n>0),$"{map.Code} no available {kind} firing position");
            long area=(long)map.Width*map.Height*free/cells;
            Console.WriteLine($"CARRY {map.Code} {kind} pitchMm={gap} static={free}/{cells} estM2={area} "+
                $"bridgeShots={string.Join("/",shots)}");
            var traffic=new List<CarryingFlow>();
            int? lanes=sea ? null : CarryingRoutes(map,kind,gap,traffic);
            ObserveCarrying(map,"hull."+kind,new { Kind=kind.ToString(),Sea=sea,Free=free,Cells=cells,Shots=shots,
                Lanes=lanes,Traffic=traffic });
        }

        // The two latitude samples can serve unrelated reaches. Even a
        // light crew needs both approaches, in either physical orientation.
        // Project this hull's actual turns before checking the separate legs.
        private static bool GroundLegs(RidgeMap map,Hull kind,int span,int west,int y,int east)
        {
            var a=TurnAt(map,span,kind,0);
            var b=TurnAt(map,span,kind,1);
            bool Via((int X,int Y) enter,(int X,int Y) exit) =>
                RidgeConvoy.Clear(map,kind,enter.X,enter.Y,exit.X,exit.Y) &&
                map.TurnRoute(kind,west,y,enter.X,enter.Y,null)!=null &&
                map.TurnRoute(kind,exit.X,exit.Y,east,y,null)!=null;
            return Via(a,b) || Via(b,a);
        }

        // Retain a compulsory two-way diversion on the surviving public
        // deck even if neither remote approach exists. Choose the offset by
        // three independent sweeps before asking the planner for either route.
        private static void PublicRelief(RidgeMap cut,Hull kind,int span)
        {
            int site=cut.SpanY(span),width=cut.LaneClearance(span);
            // A freight chassis can run straight closer to the rail than
            // its turn envelope permits. Start beyond its aligned clearance.
            int half=RidgeConvoy.Large(kind) ? cut.Scale.Site(kind).HalfX : cut.Scale.Wall(kind);
            int edge=width-half+Battlefield.CornerPad;
            var lost=cut.WithPassages(default);
            foreach(int direction in new[]{1,-1})
            {
                int y=site+direction*edge;
                int west=TurnAt(cut,span,kind,0).X,east=TurnAt(cut,span,kind,1).X;
                if(!cut.TurnClear(kind,west,y,west,site) || !cut.TurnClear(kind,east,y,east,site) ||
                    !cut.TurnClear(kind,west,site,east,site) || RidgeConvoy.Clear(cut,kind,west,y,east,y))
                    continue;
                int centre=cut.SpanX(span);
                Require(cut.OpenMask==PassageSet.Only(span) && cut.TidalSupport(centre,site,out _) &&
                    !lost.TidalSupport(centre,site,out _) && lost.OnFailedSection(span,centre,site) &&
                    !RidgeConvoy.Clear(lost,kind,west,site,east,site),
                    $"{cut.Code} {kind} missing public breach on {span}");
                foreach(var (x,tx) in new[]{(west,east),(east,west)})
                {
                    var path=RidgeConvoy.Plan(cut,kind,x,y,tx,y);
                    CheckBypass(cut,kind,span,x,y,tx,path);
                    CheckSurveySegments(cut,path!,(x,y),(tx,y),kind,"Public diversion ");
                    CheckLastBreach(cut,lost,kind,span,x,y,tx);
                }
                Console.WriteLine($"PUBLIC {cut.Code} {kind} two-way diversion via {span} from={west}/{y} to={east}/{y}");
                return;
            }
            throw new InvalidOperationException($"{cut.Code} {kind} missing usable turns at public span {span}");
        }

        private static void CheckBypass(RidgeMap map,Hull kind,int span,int x,int y,int goal,
            Stack<(int X,int Y)>? path)
        {
            Require(path!=null && RidgeStanding.RouteLength(x,y,path)>Math.Abs(goal-x) &&
                Duel.CrossesDeck(map,span,x,y,path),
                $"{map.Code} {kind} missing detour via {span} from {x}/{y} to {goal}/{y}");
            int targetY=y;
            foreach(var turn in path!)
            {
                Require(RidgeConvoy.Clear(map,kind,x,y,turn.X,turn.Y),
                    $"{map.Code} {kind} clipped a turn on ({x},{y}) -> {turn}");
                (x,y)=turn;
            }
            Require(x==goal && y==targetY,$"{map.Code} {kind} detour stopped short of its bank");
        }

        // A breach removes the deck, not a dry road around its headwater.
        // Test every turn on the closed report, including incoming heading,
        // and reject even a partial intrusion into a missing span.
        private static void CheckLandDetour(RidgeMap closed,Hull kind,int x,int y,int tx,
            Stack<(int X,int Y)> path)
        {
            double length=CheckSurveySegments(closed,path,(x,y),(tx,y),kind,"After breach ");
            Require(closed.OpenMask.IsEmpty && length>Math.Abs(tx-x),
                $"{closed.Code} {kind} did not take a land detour");
            var p=(X:x,Y:y);
            foreach(var q in path)
            {
                Require(!closed.AffectedPassage(closed.BuiltMask,0,p.X,p.Y,q.X,q.Y),
                    $"{closed.Code} {kind} crossed a failed section from {p} to {q}");
                p=q;
            }
            Console.WriteLine($"LAND {closed.Code} {kind} survey={closed.SurveyStamp:X16} seed={closed.SourceSeed} "+
                $"from={x}/{y} to={tx}/{y} turns={path.Count} lengthMm={length:F0}");
        }

        // Test actual loss on the same supported endpoints. A real land
        // bypass requires a second matched pair with staged traffic closing
        // both ends of the transverse cut. Its only opening is in the gap.
        private static bool CheckLastBreach(RidgeMap built,RidgeMap lost,Hull kind,int span,int x,int y,int tx)
        {
            var alternate=RidgeConvoy.Plan(lost,kind,x,y,tx,y);
            if(alternate==null) return false;
            CheckLandDetour(lost,kind,x,y,tx,alternate);
            int centre=built.SpanX(span),site=built.SpanY(span),width=built.LaneClearance(span);
            var cordon=new List<(int,int,int,int)> {
                (centre,built.Top,centre,site-width),
                (centre,site+width,centre,built.Bottom)
            };
            var through=RidgeConvoy.Plan(built,kind,x,y,tx,y,cordon);
            CheckBypass(built,kind,span,x,y,tx,through);
            var walls=cordon.ToArray();
            var p=(X:x,Y:y);
            foreach(var q in through!)
            {
                Require(Battlefield.Clear(walls,p.X,p.Y,q.X,q.Y),
                    $"{built.Code} {kind} crossed the cordon from {p} to {q}");
                p=q;
            }
            Require(RidgeConvoy.Plan(lost,kind,x,y,tx,y,cordon)==null,
                $"{built.Code} {kind} escaped the isolated breach on {span}");
            return true;
        }

        // Close the dry alternatives without moving either endpoint. An
        // intact deck has to carry the original line through this cordon.
        private static void CheckIsolatedReturn(RidgeMap broken,Hull kind,int span,int west,int y,int east)
        {
            int cx=broken.SpanX(span),cy=broken.SpanY(span),width=broken.LaneClearance(span);
            var cordon=new List<(int,int,int,int)> {
                (cx,broken.Top,cx,cy-width),(cx,cy+width,cx,broken.Bottom)
            };
            var restored=broken.WithPassages(PassageSet.Only(span));
            var through=RidgeConvoy.Plan(restored,kind,west,y,east,y,cordon);
            Require(RidgeConvoy.Fits(broken,kind,west,y) && RidgeConvoy.Fits(broken,kind,east,y) &&
                through!=null && through.Count==1 && through.Peek()==(east,y) &&
                Duel.CrossesDeck(restored,span,west,y,through) &&
                Battlefield.Clear(cordon.ToArray(),west,y,east,y) &&
                RidgeConvoy.Plan(broken,kind,west,y,east,y,cordon)==null,
                $"{broken.Code} {kind} failed isolated return control at {span}");
        }

        // Every vehicle narrow enough for the field deck must complete a
        // real crossing. Pick the starts by independent physical sweeps,
        // before asking for a route.
        private static void FieldRelief(RidgeMap map)
        {
            var kinds=Enum.GetValues<Hull>().Where(RidgeConvoy.Large).ToArray();
            var widths=Enumerable.Range(map.PublicCount,map.FieldCount).Select(i=>2*map.LaneClearance(i)).ToArray();
            var eligible=kinds.Where(kind=>widths.Any(width=>map.Scale.Site(kind).Width<=width)).ToArray();
            var sites=eligible.Select(kind=>FieldRelief(map,kind)).ToArray();
            ObserveCarrying(map,"field-relief",new { Sites=sites,Widths=widths,
                Hulls=kinds.Select(kind=>new { Kind=kind.ToString(),Width=map.Scale.Site(kind).Width }) });
        }

        private sealed record CarryingField(string Kind,int Span,int Site,int Outward,int Return,int Overland);

        private static CarryingField FieldRelief(RidgeMap map,Hull kind)
        {
            for(int field=map.PublicCount;field<map.SpanCount;field++)
            {
                foreach(var band in map.BridgeRanges(field))
                foreach(int site in new[]{(band.Min+band.Max)/2,band.Min,band.Max})
                {
                    if(!map.CanBridge(field,site)) continue;
                    int margin=map.Scale.Wall(kind)+Battlefield.CornerPad;
                    int west=map.Spans[field].X-margin,east=map.Spans[field].TX+margin;
                    var built=map.WithGround(PassageSet.Only(field),field,site,map.ClearedMask);
                    if(!RidgeConvoy.Clear(built,kind,west,site,east,site)) continue;
                    foreach(int direction in new[]{1,-1})
                    {
                        int y=site+direction*(built.LaneClearance(field)-map.Scale.Site(kind).HalfX+Battlefield.CornerPad);
                        if(!built.TurnClear(kind,west,y,west,site) || !built.TurnClear(kind,east,y,east,site) ||
                            RidgeConvoy.Clear(built,kind,west,y,east,y)) continue;
                        var lost=built.WithPassages(default);
                        int centre=built.SpanX(field);
                        Require(built.TidalSupport(centre,site,out _) && !lost.TidalSupport(centre,site,out _) &&
                            lost.OnFailedSection(field,centre,site) && !RidgeConvoy.Clear(lost,kind,west,site,east,site),
                            $"{map.Code} {kind} missing measured field breach at {centre}/{site}");
                        int overland=0;
                        var turns=new List<int>();
                        foreach(var (x,tx) in new[]{(west,east),(east,west)})
                        {
                            var path=RidgeConvoy.Plan(built,kind,x,y,tx,y);
                            CheckBypass(built,kind,field,x,y,tx,path);
                            turns.Add(path!.Count);
                            if(CheckLastBreach(built,lost,kind,field,x,y,tx)) overland++;
                        }
                        if(kind==Hull.Bailiff && map.Span==0)
                            Require(overland>0,$"{map.Code} lost the Bailiff land bypass");
                        Console.WriteLine($"FIELD {map.Code} {kind} site={site} starts={west}/{y} to {east}/{y} land={overland}");
                        return new CarryingField(kind.ToString(),field,site,turns[0],turns[1],overland);
                    }
                }
            }
            throw new InvalidOperationException($"{map.Code} {kind} lacks a field crossing with usable turns");
        }

        // Rate the actual deck independently of woodland beyond its
        // footings. Test the same crossing closed, then ask for the real
        // alternate route from a supported pair of bank positions.
        private static int CarryingRoutes(RidgeMap map,Hull kind,int gap,List<CarryingFlow> outcomes)
        {
            int commonLanes=int.MaxValue;
            int heading=RidgeConvoy.Bearing(1,0);
            var pair=CarryingPair(map);
            map=map.WithPassages(PassageSet.Only(pair[0]).With(pair[1]));
            foreach(int span in pair)
            {
                int backup=pair.First(i=>i!=span);
                int y=map.SpanY(span),centre=map.SpanX(span),half=map.SpanHalfLength(span);
                int probe=map.GapHalf(span)+Battlefield.CornerPad;
                var cut=map.WithPassages(map.OpenMask.Without(span));
                int lanes=1+2*map.LaneClearance(span)/gap;
                while(lanes>0)
                {
                    int first=y-(lanes-1)*gap/2;
                    if(Enumerable.Range(0,lanes).All(i=>RidgeConvoy.Clear(map,kind,centre-probe,
                        first+i*gap,centre+probe,first+i*gap,heading))) break;
                    lanes--;
                }
                bool fits=map.Scale.Site(kind).Width<=2*map.LaneClearance(span);
                Require((lanes>0)==fits && !RidgeConvoy.Clear(cut,kind,centre-probe,y,centre+probe,y,heading),
                    $"{map.Code} {kind} incorrect rating or gap at span {span}, lanes={lanes}");
                int reach=half+map.Scale.Wall(kind)+1000;
                if(fits)
                {
                    while(reach>=half && !TryBankLine(map,span,kind,reach,out y)) reach-=RowPaddingMm;
                    Require(reach>=half,$"{map.Code} {kind} no bank-to-bank approach on span {span}");
                }
                int west=map.SpanX(span)-reach,east=map.SpanX(span)+reach;
                var detour=RidgeConvoy.Plan(cut,kind,west,y,east,y);
                int mm=detour==null ? 0 : (int)RidgeStanding.RouteLength(west,y,detour);
                Require(!RidgeConvoy.Clear(cut,kind,west,y,east,y) &&
                    (detour!=null ? fits && mm>2*reach : !fits || !GroundLegs(cut,kind,backup,west,y,east)),
                    $"{map.Code} {kind} lost alternate crossing {span} at {west}/{y} to {east}/{y}, lanes={lanes}, detour={mm}");
                if(detour!=null)
                {
                    Require(!Duel.CrossesDeck(cut,span,west,y,detour),
                        $"{map.Code} {kind} used the lost crossing {span}");
                    if(Duel.CrossesDeck(cut,backup,west,y,detour))
                        CheckBypass(cut,kind,backup,west,y,east,detour);
                    else
                    {
                        // A natural return can be shorter than a usable
                        // bridge approach. Verify this same route with all
                        // decks broken, then deny only the isolated crossing.
                        var broken=cut.WithPassages(default);
                        CheckLandDetour(broken,kind,west,y,east,detour);
                        CheckIsolatedReturn(broken,kind,span,west,y,east);
                    }
                }
                else if(fits)
                {
                    Require(RidgeConvoy.Plan(cut,kind,east,y,west,y)==null &&
                        !GroundLegs(cut,kind,backup,east,y,west) &&
                        RidgeConvoy.Plan(map,kind,west,y,east,y) is { Count:1 } restored &&
                        restored.Peek()==(east,y) && RidgeConvoy.Clear(map,kind,west,y,east,y),
                        $"{map.Code} {kind} false reverse detour or failed restored crossing");
                    Console.WriteLine($"BLOCKED {map.Code} {kind} no paired approach from {span} to {backup}");
                    if(!RidgeConvoy.Large(kind)) PublicRelief(cut,kind,backup);
                }
                // The freight positive uses independently swept approaches
                // on the surviving public span, even when the traffic pair
                // serves different districts. Retain any remote round trip.
                if(kind==Hull.Thimble && map.Span==0 && span==pair[1])
                {
                    PublicRelief(cut,kind,backup);
                    if(detour!=null)
                    {
                        var back=RidgeConvoy.Plan(cut,kind,east,y,west,y);
                        Require(back!=null && !Duel.CrossesDeck(cut,span,east,y,back),
                            $"{map.Code} missing freight return via {backup}");
                        CheckBypass(cut,kind,backup,east,y,west,back);
                        CheckSurveySegments(cut,detour,(west,y),(east,y),kind,"Freight detour ");
                        CheckSurveySegments(cut,back!,(east,y),(west,y),kind,"Freight return ");
                        var lost=cut.WithPassages(default);
                        if(RidgeConvoy.Plan(lost,kind,east,y,west,y) is { } road)
                            CheckLandDetour(lost,kind,east,y,west,road);
                    }
                }
                commonLanes=Math.Min(commonLanes,lanes);
                Console.WriteLine($"ROUTE {map.Code} {kind} span={span} straightLanes={lanes} afterLossMm={mm}");
            }
            if(commonLanes==0 || kind==Hull.Lead) return commonLanes;
            outcomes.Add(CarryingTraffic(map,kind,commonLanes));
            if(kind==Hull.Patrol)
                for(int width=1;width<=commonLanes;width++) outcomes.Add(CarryingTraffic(map,kind,width,mixed:true));
            return commonLanes;
        }

        // Require two distinct off-road bearings on each bank. Select an
        // exposed strip by direct sweeps, independently of the planner. A
        // parked body must force a longer journey on the same terrain.
        private static void CarryingDetours(RidgeMap map)
        {
            int half=map.Scale.Gap(Hull.Worker,Hull.Worker);
            int length=4*half;
            var turns=new List<int>();
            for(int seat=0;seat<RidgeCapacity.PairedSeats;seat++)
            foreach(bool across in new[]{false,true})
            {
                var (x,y)=OpenStrip(map,length,half+Battlefield.CornerPad,across,
                    anchor:map.Pad(map.PairedHome(0,seat)));
                var a=across ? (X:x-length,Y:y) : (X:x,Y:y-length);
                var b=across ? (X:x+length,Y:y) : (X:x,Y:y+length);
                var closed=new List<(int,int,int,int)> { (x-half,y-half,x+half,y+half) };
                var parked=closed.ToArray();
                var path=RidgeConvoy.Plan(map,Hull.Worker,a.X,a.Y,b.X,b.Y,closed);
                int mm=path==null ? 0 : (int)RidgeStanding.RouteLength(a.X,a.Y,path);
                Require(RidgeConvoy.Clear(map,Hull.Worker,a.X,a.Y,b.X,b.Y) &&
                    !Battlefield.Clear(parked,a.X,a.Y,b.X,b.Y) && mm>2*length,
                    $"{map.Code} bank {seat} no worker detour at {x},{y}");
                foreach(var point in path!)
                {
                    Require(RidgeConvoy.Clear(map,Hull.Worker,a.X,a.Y,point.X,point.Y) &&
                        Battlefield.Clear(parked,a.X,a.Y,point.X,point.Y),"Detour clipped ground or traffic");
                    a=point;
                }
                Require(a==b,"Worker detour ended short of its destination");
                turns.Add(mm);
                Console.WriteLine($"DETOUR {map.Code} bank={seat} across={across} workerDetourMm={mm}");
            }
            ObserveCarrying(map,"detours",new { Direct=2*length,Distances=turns });
        }

        // A surveyed bridge can have trees beside its shoes. Find an actual
        // full bank-to-bank line and retain its exact offset for both goals.
        private static int CarryingLine(RidgeMap map,int span,Hull kind,int reach)
        {
            if(TryBankLine(map,span,kind,reach,out int y)) return y;
            throw new InvalidOperationException($"{map.Code} missing clear {kind} bank approach at span {span}, reach={reach}");
        }

        private static bool TryBankLine(RidgeMap map,int span,Hull kind,int reach,out int y)
        {
            int west=map.SpanX(span)-reach,east=map.SpanX(span)+reach;
            for(int step=0;step<=map.LaneClearance(span);step+=RowPaddingMm)
                foreach(int sign in new[]{1,-1})
                {
                    y=map.SpanY(span)+sign*step;
                    if(!map.Blocked(west,y) && !map.Blocked(east,y) &&
                        RidgeConvoy.Fits(map,kind,west,y) && RidgeConvoy.Fits(map,kind,east,y) &&
                        RidgeConvoy.Clear(map,kind,west,y,east,y)) return true;
                }
            y=map.SpanY(span);
            return false;
        }

        // Withdraw the observed main crossing before ordering a loaded
        // survivor home. Seeing the backup from the far bank isn't enough.
        private static void CarryingEvacuation(RidgeMap survey)
        {
            var d=Scenario.Open(Arena.Ridge,Side.Custodians,Side.FarShore,RidgeConfig.Standard,
                survey:survey);
            CapacityStart(d);
            var map=d.View(0).Layout;
            int entry=CarryingPair(map)[0];
            int reachMm=map.SpanHalfLength(entry)+MixedSetbackMm;
            int y=CarryingLine(map,entry,Hull.Worker,reachMm);
            var goal=(X:map.SpanX(entry)-reachMm,Y:y);
            int origin=map.SpanX(entry)+reachMm;
            int id=d.StageCrossingActor(0,Hull.Worker,origin,y,ore:true);
            int load=Actor(d,0,id).Cargo;
            // Keep the closure witnessed even when the actual tread is too
            // long to see the break from the dry entrance.
            int lip=map.GapHalf(entry)+map.Scale.Wall(Hull.Scout)+Battlefield.CornerPad;
            if(reachMm-lip>map.Scale.Gap(Hull.Scout,Hull.Worker))
                d.SpanFixture(0,Hull.Scout,entry,lip);
            d.CutObservedSpans(entry);
            var cut=d.View(0).Layout;
            Require(cut.OpenMask==map.OpenMask.Without(entry),$"{survey.Code} missing breach at {entry}");
            int started=d.Tick;
            using var gameplay=Scenario.TimedGameplay(d,CarryingCase(survey.Span!=0,"evacuation"));
            March(d,0,id,goal);
            // The second horizontal traffic sample need not serve this
            // evacuation. Follow each crossing in the actual issued order.
            var order=d.OrderedNorth(id);
            var via=Enumerable.Range(0,cut.PublicCount)
                .Where(i=>cut.Open(i) && Duel.CrossesDeck(cut,i,origin,y,order)).ToArray();
            Require(!Duel.CrossesDeck(cut,entry,origin,y,order),
                $"{survey.Code} evacuation used the missing deck {entry}");
            var severed=cut.WithPassages(default);
            bool land=via.Length==0;
            if(land)
            {
                // Keep the wide bridge evacuation mandatory. A compact
                // headwater bypass must work even with every deck down.
                Require(survey.Span!=0,$"{survey.Code} wide evacuation lost its alternate crossing");
                CheckLandDetour(severed,Hull.Worker,origin,y,goal.X,new Stack<(int,int)>(order.Reverse()));
            }
            var missing=land ? severed.BuiltMask : PassageSet.Only(entry);
            var entered=new int[cut.PublicCount];
            PassageSet crossed=default;
            var previous=(X:origin,Y:y);
            int crossing=0;
            // Each separate leg can round up to its own arrival tick.
            int turns=order.Length;
            int budget=OrderedTravelTicks(d,0,id,goal)+turns+Duel.Rate;
            int deadline=d.Tick+budget;
            Until(d,budget,()=>
            {
                var crew=Actor(d,0,id);
                Require(crew.Cargo==load && !cut.AffectedPassage(missing,0,
                    previous.X,previous.Y,crew.X,crew.Y),$"{survey.Code} lost cargo or used failed lane at {d.Tick}");
                if(land && crossing==0 && crew.X<=cut.SpanX(entry))
                {
                    Require(Math.Abs(crew.Y-cut.SpanY(entry))>cut.LaneClearance(entry) &&
                        RidgeConvoy.Fits(severed,Hull.Worker,crew.X,crew.Y),
                        $"{survey.Code} evacuation missed dry ground at {d.Tick}");
                    crossing=d.Tick;
                }
                previous=(crew.X,crew.Y);
                foreach(int i in via)
                {
                    if(!cut.OnFailedSection(i,crew.X,crew.Y)) { entered[i]=0; continue; }
                    var now=d.TestTravelDeposits(0);
                    var deck=now.Deck(i);
                    Require(now.Open(i) && deck.Contains(crew.X,crew.Y) &&
                        now.TidalSupport(crew.X,crew.Y,out int h) && h==deck.Height(crew.X,crew.Y),
                        $"{survey.Code} evacuation lost support on {i} at {d.Tick}");
                    int side=Math.Sign(deck.Along(crew.X,crew.Y)-deck.Length*.5);
                    if(entered[i]==0) entered[i]=side;
                    else if(side*entered[i]<0) crossed=crossed.With(i);
                    if(crossing==0) crossing=d.Tick;
                }
                if(!At(crew,goal) && d.Tick>=deadline)
                    throw Scenario.Timeout(d,$"{survey.Code} evacuation {id} at {crew.X}/{crew.Y} to {goal}, "+
                        $"state {crew.State}, turns {d.OrderedNorth(id).Length}/{turns}, crossing {crossing}");
                return At(crew,goal);
            },$"{survey.Code} evacuation stalled");
            Require(crossing>0 && via.All(crossed.Contains) && load>0 && Actor(d,0,id).Cargo==load,
                $"{survey.Code} lost load or bypass, expected {string.Join(",",via)} crossed={crossed}");
            // Witness each loss from a legal surviving ramp, including skew
            // ones. Never issue the denial against private host knowledge.
            foreach(int i in cut.OpenMask)
            {
                bool witness=false;
                int wall=cut.Scale.Wall(Hull.Scout);
                for(int offset=cut.GapHalf(i)+wall+Battlefield.CornerPad;
                    !witness && offset<=cut.SpanHalfLength(i);offset+=RowPaddingMm)
                foreach(int sign in new[]{1,-1})
                {
                    int x=cut.SpanX(i)+sign*offset,at=(int)Math.Round(cut.SpanYAt(i,x));
                    if(!d.OpenProjectStand(Hull.Scout,x,at) || !RidgeConvoy.Fits(severed,Hull.Scout,x,at)) continue;
                    d.StageCrossingActor(0,Hull.Scout,x,at);
                    witness=true;
                    break;
                }
                Require(witness,$"{survey.Code} no surviving witness at {i}");
            }
            d.CutPublicSpans();
            var broken=d.View(0).Layout;
            Require(broken.OpenMask.IsEmpty,$"{survey.Code} scout failed to observe breach, known={broken.OpenMask}");
            // Isolate the horizontal opening with the same traffic limits
            // on both reports. Keep both dry endpoints and the load fixed.
            CheckIsolatedReturn(broken,Hull.Worker,entry,goal.X,y,origin);
            // Without the cordon a real land route must still be usable.
            var back=RidgeConvoy.Plan(broken,Hull.Worker,goal.X,y,origin,y);
            if(back==null)
                Require(!Go(d,0,id,origin,y),$"{survey.Code} accepted a severed return");
            else
            {
                CheckLandDetour(broken,Hull.Worker,goal.X,y,origin,back);
                March(d,0,id,(origin,y));
                CheckLandDetour(broken,Hull.Worker,goal.X,y,origin,new Stack<(int,int)>(d.OrderedNorth(id).Reverse()));
                Require(!Go(d,0,id,broken.SpanX(entry),broken.SpanY(entry)),$"{survey.Code} accepted the missing deck as a destination");
            }
            Require(Actor(d,0,id).Cargo==load,$"{survey.Code} lost cargo on refusal");
            ObserveCarrying(survey,"evacuation",new { Entry=entry,Via=via,Crossed=Enumerable.Range(0,cut.PublicCount).Where(crossed.Contains),Land=land,
                StartTick=started,CrossingTick=crossing,ArrivalTick=d.Tick,Cargo=load,Retained=Actor(d,0,id).Cargo,
                LandReturn=back!=null,Closed=broken.OpenMask.IsEmpty });
            Console.WriteLine($"PASS EVAC {survey.Code} closed={entry} via={(land?"land":string.Join(",",via))} bypassTick={crossing} "+
                $"homeBankTick={d.Tick} cargo={load} return={(back==null?"denied":"land")}");
        }

        internal static string CarryingExitRecipe(bool compact) => $"carrying-exits-{(compact ? "compact" : "wide")}";
        internal static string CarryingLeadRecipe(bool compact) => $"carrying-leads-{(compact ? "compact" : "wide")}";

        private static Duel OpenCarryingCase(bool compact)
        {
            var ground=Scenario.Situation.Proposals(CarryingSurvey(compact));
            var d=Scenario.Open(Arena.Ridge,Side.Custodians,Side.FarShore,RidgeConfig.Standard,survey:ground);
            CapacityStart(d);
            return d;
        }

        private static bool AtCarryingOpening(Duel d,bool compact) =>
            d.Map==Arena.Ridge && !d.Solo && !d.Paused && d.Tick==1 && d.AllActiveSeatsReady &&
            d.Config.Equals(RidgeConfig.Standard) &&
            d.Participants.SameAs(RidgeRoster.Pair(Side.Custodians,Side.FarShore,false)) &&
            (d.CheckpointTerrain.Span!=0)==compact && d.CheckpointTerrain.HasPrivateDeposits;

        private static void VerifyCarryingOpening(Duel d,RecordedMatch cut,bool staged)
        {
            Require(cut.StartTick==0 && cut.EndTick==1 && d.Tick==1 && !cut.StagedAtStart &&
                cut.Staged==staged && cut.InputCount==(staged ? 3 : 2),
                "Carrying case lost its original opening prefix");
            for(int seat=0;seat<RidgeCapacity.PairedSeats;seat++)
            {
                var ready=cut.Input(seat);
                Require(ready.Origin==InputOrigin.Player && ready.Seat==seat && ready.Tick==0 &&
                    ready.Accepted && ready.Order.Same(Ready),"Carrying case lost a readiness order");
            }
        }

        internal sealed record CarryingExitInputs(int Host,int HomePad,int Stock,int[] InitialScouts);

        internal static (Duel Game,CarryingExitInputs Inputs) AuthorCarryingExits(bool compact)
        {
            var d=OpenCarryingCase(compact);
            var view=d.View(0);
            return (d,new CarryingExitInputs(Own(d,0,Hull.Base).Id,view.HomePad,view.Stock,CarryingScoutIds(view)));
        }

        private static int[] CarryingScoutIds(DuelView view) =>
            view.Units.Where(u=>u.Seat==view.Seat && u.Kind==Hull.Scout).Select(u=>u.Id).ToArray();

        internal static bool AtCarryingExitCut(Duel d,CarryingExitInputs input,bool compact)
        {
            if(!AtCarryingOpening(d,compact) || d.StagedSource || input.InitialScouts==null) return false;
            var view=d.View(0);
            return view.HomePad==input.HomePad && view.Stock==input.Stock &&
                input.Stock>=2*d.Config.Price(Hull.Scout) &&
                view.ReportedContact(input.Host) is { Kind:Hull.Base,Seat:0,Queued:0 } host &&
                host.Jobs.Length==0 && CarryingScoutIds(view).SequenceEqual(input.InitialScouts);
        }

        internal static void VerifyCarryingExitHistory(Duel d,RecordedMatch cut) =>
            VerifyCarryingOpening(d,cut,staged:false);

        private static void CarryingExits(bool compact)
        {
            var (d,input)=Scenario.Situation.Load<CarryingExitInputs>(CarryingExitRecipe(compact),startGameplay:false);
            var survey=d.CheckpointTerrain;
            const Hull kind=Hull.Scout;
            int host=input.Host;
            int Count()=>CarryingScoutIds(d.View(0)).Length;
            int before=Count(),started=d.Tick;
            using var gameplay=Scenario.TimedGameplay(d,$"carrying.{(compact ? "C" : "W")}.exits");
            Order(d,0,Maneuver.Train,host,(int)kind);
            Order(d,0,Maneuver.Train,host,(int)kind);
            var jobs=Actor(d,0,host).Jobs;
            var clear=d.OccupyConvoyDoors(host,kind);
            int budget=jobs.Sum(j=>j.Duration+j.DeployTicks)+Duel.Rate;
            Until(d,budget,()=>Actor(d,0,host).State==Work.Blocked,$"{survey.Code} ignored blocked HQ");
            Advance(d,Duel.Rate);
            Require(jobs.Length==2 && Count()==before && Actor(d,0,host).Jobs.SequenceEqual(jobs),$"{survey.Code} changed paid queue");
            int release=d.Tick;
            clear();
            Until(d,budget,()=>Actor(d,0,host).Queued==0,$"{survey.Code} failed to clear HQ");
            Require(Count()==before+jobs.Length,$"{survey.Code} wrong deployments after clearance");
            ObserveCarrying(survey,"exits",new { Before=before,After=Count(),Paid=jobs.Length,
                Left=Actor(d,0,host).Queued,StartTick=started,ReleaseTick=release,ArrivalTick=d.Tick });
            Console.WriteLine($"EXIT {survey.Code} blockedTicks={Duel.Rate} released={jobs.Length} afterTicks={d.Tick-release}");
            Console.WriteLine($"PASS carrying.{(compact ? "C" : "W")}.exits");
        }

        private const int ThroughputOrders=RidgeSite.ExitCount+2;

        internal sealed record CarryingThroughputInputs(int Start,int Requested,int Assigned,int HomePad,int Host,int Stock,
            int[] InitialScouts,(int X,int Y)[] Supported,(int X,int Y)[] Doors,Job[] Paid);

        private sealed record ThroughputOpening(int Requested,int Assigned,int Supported,int Usable,int FirstHeldOrder);

        private static RidgeConfig CarryingThroughputRules() =>
            CapacityRules(("startAlloy",ThroughputOrders*RidgeConfig.Standard.Price(Hull.Scout)));

        private static bool CoversScoutExit(RidgeScaleSnapshot scale,Contact unit,(int X,int Y) point)
        {
            long dx=unit.X-point.X,dy=unit.Y-point.Y,gap=scale.Gap(Hull.Scout,unit.Kind);
            return dx*dx+dy*dy<gap*gap;
        }

        private static ((int X,int Y)[] Supported,(int X,int Y)[] Doors) ScoutExits(
            DuelView view,Contact host,int arrived=0)
        {
            var terrain=view.Layout;
            var hq=new RidgeSite(host);
            var founders=view.Units.Where(u=>u.Speed>0 && !RidgeStats.Marine(u.Kind) && u.Id!=arrived).ToArray();
            var supported=Enumerable.Range(0,RidgeSite.ExitCount)
                .Select(i=>RidgeConvoy.Door(hq,Hull.Scout,i))
                .Where(p=>RidgeConvoy.Fits(terrain,Hull.Scout,p.X,p.Y)).ToArray();
            return (supported,supported.Where(p=>!founders.Any(u=>CoversScoutExit(terrain.Scale,u,p))).ToArray());
        }

        private static (Duel Game,CarryingThroughputInputs Inputs) PrepareCarryingThroughput(RidgeMap survey,int draw)
        {
            var cfg=CarryingThroughputRules();
            var d=Scenario.Open(Arena.Ridge,Side.Custodians,Side.FarShore,cfg,
                survey:survey,deployments:draw,origin:nameof(CarryingThroughput));
            CapacityStart(d);
            Require(d.CheckpointTerrain.SameDeposits(survey) && d.Deployment?.RequestedDraw==draw,
                "Exit controls need the same occupied terrain and requested draw");
            int start=d.Tick,host=Own(d,0,Hull.Base).Id;
            var initialScouts=d.View(0).Units.Where(u=>u.Seat==0 && u.Kind==Hull.Scout).Select(u=>u.Id).ToArray();
            for(int i=0;i<ThroughputOrders;i++) Order(d,0,Maneuver.Train,host,(int)Hull.Scout);
            var view=d.View(0);
            var producer=Actor(d,0,host);
            var paid=producer.Jobs.ToArray();
            Require(paid.Length==ThroughputOrders,$"{survey.Code} lost initial paid capacity");
            var exits=ScoutExits(view,producer);
            Require(exits.Doors.Length>0 && exits.Doors.Distinct().Count()==exits.Doors.Length,
                $"{survey.Code} no scout stands or overlapping exits");
            var inputs=new CarryingThroughputInputs(start,draw,d.StartDraw,view.HomePad,host,view.Stock,
                initialScouts,exits.Supported,exits.Doors,paid);
            Advance(d,paid[0].Duration+paid[0].DeployTicks);
            return (d,inputs);
        }

        private static IEnumerable<int> CarryingThroughputAlternatives(RidgeMap map,RidgeConfig cfg,int applied)
        {
            const Hull kind=Hull.Scout;
            var roster=RidgeRoster.Pair(Side.Custodians,Side.FarShore,false);
            var visited=new HashSet<int>{applied};
            var ground=map.ForDeployment().WithActiveDeposits(cfg);
            var requested=new HashSet<int>{map.PairedHomes(0).First};
            for(int draw=0;draw<map.PairedDrawCount;draw++)
            {
                if(!requested.Add(map.PairedHomes(draw).First)) continue;
                var offer=RidgeDeployment.CreatePair(roster,map,cfg,draw);
                if(!visited.Add(offer[0].Pad)) continue;
                var home=offer.Home(0);
                bool Ready((int X,int Y) p)
                {
                    if(!RidgeConvoy.Fits(ground,kind,p.X,p.Y)) return false;
                    for(int k=0;k<home.Crew.Length;k++)
                        if(RidgeHomestead.Included(cfg,k) && Duel.TargetOverlap(kind,p.X,p.Y,
                            RidgeHomestead.Role(k),home.Crew[k].X,home.Crew[k].Y,ground.Scale)) return false;
                    return true;
                }
                if(Enumerable.Range(0,RidgeSite.ExitCount)
                    .Select(i=>RidgeConvoy.Door(home.Site,kind,i)).All(Ready))
                    yield return draw;
            }
        }

        internal static (Duel Game,CarryingThroughputInputs Inputs) AuthorCarryingThroughput(bool compact,bool full)
        {
            var ground=CarryingSurvey(compact);
            ThroughputOpening[]? original=null;
            RidgeMap survey;
            if(compact) survey=Scenario.Situation.Proposals(ground);
            else
            {
                survey=Scenario.Situation.DepositSurvey(ground,"carrying-throughput-wide-offered",
                    "BOARD_LIBRARY.carrying.W.throughput",out var evidence);
                original=evidence.GetProperty("Openings").Deserialize<ThroughputOpening[]>();
                Require(original is { Length:2 },"Wide throughput requires both original opening controls.");
            }
            void CheckOriginal(CarryingThroughputInputs inputs,bool alternate)
            {
                if(original==null) return;
                var expected=original[alternate ? 1 : 0];
                Require(inputs.Requested==expected.Requested && inputs.Assigned==expected.Assigned &&
                    inputs.Supported.Length==expected.Supported && inputs.Doors.Length==expected.Usable &&
                    inputs.Doors.Length+1==expected.FirstHeldOrder,
                    "The original wide throughput draw changed its assigned home or blocked exits.");
            }
            var offered=PrepareCarryingThroughput(survey,0);
            CheckOriginal(offered.Inputs,false);
            if(!full || offered.Inputs.Doors.Length==RidgeSite.ExitCount) return offered;
            foreach(int draw in CarryingThroughputAlternatives(survey,offered.Game.Config,offered.Inputs.HomePad))
            {
                var alternative=PrepareCarryingThroughput(survey,draw);
                if(alternative.Inputs.Doors.Length!=RidgeSite.ExitCount) continue;
                CheckOriginal(alternative.Inputs,true);
                return alternative;
            }
            throw new InvalidOperationException($"{survey.Code} missing full scout capacity control");
        }

        internal static bool AtCarryingThroughputCut(Duel d,CarryingThroughputInputs inputs,bool compact,bool full)
        {
            var view=d.View(0);
            var producer=view.ReportedContact(inputs.Host);
            if(d.Solo || (d.CheckpointTerrain.Span!=0)!=compact || d.Paused || inputs.Start!=1 ||
                d.StartDraw!=inputs.Assigned || (uint)inputs.Requested>=d.CheckpointTerrain.PairedDrawCount ||
                !d.Config.Equals(CarryingThroughputRules()) || producer==null || producer.Seat!=0 ||
                producer.Kind!=Hull.Base || view.HomePad!=inputs.HomePad || view.Stock!=inputs.Stock ||
                inputs.Paid.Length!=ThroughputOrders || inputs.Paid.Any(p=>p.Kind!=Hull.Scout) ||
                (full ? inputs.Doors.Length!=RidgeSite.ExitCount : inputs.Requested!=0) ||
                (!compact && !full && (inputs.Supported.Length!=10 || inputs.Doors.Length!=10)) ||
                d.Tick!=inputs.Start+inputs.Paid[0].Duration+inputs.Paid[0].DeployTicks ||
                !producer.Jobs.SequenceEqual(inputs.Paid.Skip(1)))
                return false;
            var scouts=view.Units.Where(u=>u.Seat==0 && u.Kind==Hull.Scout).Select(u=>u.Id).ToArray();
            var arrived=scouts.Except(inputs.InitialScouts).ToArray();
            if(arrived.Length!=1 || !scouts.Intersect(inputs.InitialScouts).SequenceEqual(inputs.InitialScouts))
                return false;
            var exits=ScoutExits(view,producer,arrived[0]);
            return inputs.Doors.Length>0 && inputs.Doors.Distinct().Count()==inputs.Doors.Length &&
                exits.Supported.SequenceEqual(inputs.Supported) && exits.Doors.SequenceEqual(inputs.Doors);
        }

        // Both branches share the first paid release. The parked branch
        // stops Scouts in their real exits. Later production and recovery
        // still run every tick under the unchanged ticket schedule.
        private static void CarryingThroughput(bool compact)
        {
            string key=$"carrying-throughput-{(compact ? "compact" : "wide")}";
            var (offered,first)=Scenario.Situation.Load<CarryingThroughputInputs>(key+"-offered",startGameplay:false);
            string predicate=CarryingCase(compact,"throughput");
            var outcomes=new List<CarryingCadence>();
            var survey=offered.CheckpointTerrain;
            const Hull kind=Hull.Scout;
            const int count=ThroughputOrders;
            void Compare(Duel natural,CarryingThroughputInputs inputs,bool saved)
            {
                var (start,draw,assigned,_,host,stock,initialScouts,supported,doors,paid)=inputs;
                // The uninterrupted control starts before both Ready calls and
                // all paid tickets. Only a rebased journal may start at release.
                bool rebased=saved && natural.Recording?.StartTick==natural.Tick;
                int applied=rebased ? 0 : 2+count;
                var heldGame=natural.CaptureCheckpoint().Restore();
                heldGame.RestoreKnowledge(natural.CaptureKnowledge());
                Scenario.Record(heldGame,origin:"carrying/scout-throughput/first-release");
                Require(natural.Tick==start+paid[0].Duration+paid[0].DeployTicks &&
                    heldGame.Tick==natural.Tick && natural.StartDraw==assigned &&
                    (natural.Deployment==null || natural.Deployment.RequestedDraw==draw) &&
                    natural.Recording?.StartTick==(rebased ? natural.Tick : 0) &&
                    natural.Recording.InputCount==applied && heldGame.Recording?.InputCount==0 &&
                    heldGame.Recording.StartTick==natural.Tick &&
                    heldGame.CheckpointTerrain.SameDeposits(natural.CheckpointTerrain) &&
                    heldGame.SaveState().SequenceEqual(natural.SaveState()),
                    $"{survey.Code} changed the paid departure before the fork");
                for(int seat=0;seat<natural.SeatCount;seat++)
                {
                    var before=natural.View(seat);
                    var after=heldGame.View(seat);
                    Require(SeatPacket(before).SequenceEqual(SeatPacket(after)) &&
                        after.Units.All(u=>u.Seat==seat || u.Jobs.Length==0),
                        $"{survey.Code} changed or disclosed seat {seat} knowledge at the fork");
                }

                CarryingRelease Run(bool park,Duel d)
                {
                    int sinceCut=d.Tick;
                    using var gameplay=Scenario.TimedGameplay(d,$"{predicate}/{draw}/{(park ? "park" : "open")}");
                    var existing=initialScouts.ToHashSet();
                    int blockedAt=0,delay=0;
                    var parked=new List<int>();
                    for(int i=0;i<paid.Length;i++)
                    {
                        int cycle=paid[i].Duration+paid[i].DeployTicks;
                        if(i!=0) Advance(d,cycle);
                        var producer=Actor(d,0,host);
                        if(producer.State==Work.Blocked)
                        {
                            Require(park && i==doors.Length && parked.Count==i && blockedAt==0 &&
                                producer.Queued==count-i && producer.QueueTicks==0 && producer.DeployTicks==0,
                                $"{survey.Code} unexpected exit blockage park={park} released={i} tick={d.Tick}");
                            // Each expected scout must be on a distinct stand. Independently
                            // account for every remaining supported door with a present body.
                            var bodies=d.View(0).Units.Where(u=>u.Speed>0 && !RidgeStats.Marine(u.Kind)).ToArray();
                            Require(supported.All(p=>bodies.Any(u=>CoversScoutExit(d.Scale,u,p))) &&
                                doors.All(p=>bodies.Any(u=>parked.Contains(u.Id) && At(u,p))),
                                $"{survey.Code} held an open exit or lost a parked scout at {d.Tick}");
                            blockedAt=i;
                            int since=d.Tick;
                            Advance(d,Duel.Rate);
                            Require(Actor(d,0,host).Jobs.SequenceEqual(paid.Skip(i)) && d.View(0).Stock==stock,
                                $"{survey.Code} changed held claims at {d.Tick}");
                            // Clear with player orders. No removing actors or rewinding clocks.
                            var report=d.View(0);
                            var map=report.Layout;
                            var traffic=report.Units.Where(u=>u.Speed>0 && !RidgeStats.Marine(u.Kind)).ToArray();
                            bool ordered=false;
                            foreach(int id in parked)
                            {
                                var unit=Actor(d,0,id);
                                int gap=map.Scale.Gap(unit.Kind,kind);
                                // A deposit can block the radial step away from a door.
                                // An adjacent clear shoulder is just as useful for a player.
                                var options=Enumerable.Range(0,RidgeSite.Faces).Select(i=>
                                {
                                    var heading=RidgeHeading.At(i*RidgeHeading.Turn/RidgeSite.Faces);
                                    return (X:unit.X+(int)Math.Round(heading.Cos*2*gap),
                                            Y:unit.Y+(int)Math.Round(heading.Sin*2*gap));
                                }).OrderByDescending(p=>(long)(p.X-unit.X)*(unit.X-producer.X)+
                                    (long)(p.Y-unit.Y)*(unit.Y-producer.Y));
                                foreach(var goal in options)
                                {
                                    if(doors.Any(p=>Battlefield.Length(p.X-goal.X,p.Y-goal.Y)<gap) ||
                                        traffic.Any(other=>other.Id!=id && RidgeFleet.Obstructs(other.X,other.Y,
                                            unit.X,unit.Y,goal.X,goal.Y,map.Scale.Gap(unit.Kind,other.Kind))) ||
                                        !RidgeConvoy.Clear(map,unit.Kind,unit.X,unit.Y,goal.X,goal.Y)) continue;
                                    March(d,0,id,goal);
                                    ordered=true;
                                    break;
                                }
                            }
                            Require(ordered,$"{survey.Code} no reachable shoulder at {d.Tick}");
                            Until(d,cycle,()=>Actor(d,0,host).Queued<count-i,
                                $"{survey.Code} no legal recovery from {i} occupied exits");
                            delay=d.Tick-since;
                        }
                        var view=d.View(0);
                        var born=view.Units.Where(u=>u.Seat==0 && u.Kind==kind && !existing.Contains(u.Id)).ToArray();
                        Require(born.Length==1 && Actor(d,0,host).Jobs.SequenceEqual(paid.Skip(i+1)) &&
                            view.Stock==stock,$"{survey.Code} release {i+1} lost a ticket, charged twice or duplicated a scout");
                        existing.Add(born[0].Id);
                        if(park && blockedAt==0)
                        {
                            parked.Add(born[0].Id);
                            Order(d,0,Maneuver.Stop,born[0].Id);
                        }
                    }
                    Require(paid.Length==count && (park ? blockedAt==doors.Length : blockedAt==0) &&
                        d.Tick-start==paid.Sum(j=>j.Duration+j.DeployTicks)+delay,
                        $"{survey.Code} exit comparison incomplete park={park} blockedAt={blockedAt}");
                    Console.WriteLine($"FLOW {survey.Code} rules={d.Config.Digest:X8} park={park} released={count} "+
                        $"draw={draw} supported={supported.Length} usable={doors.Length} firstHeldOrder={(park?blockedAt+1:0)} "+
                        $"elapsedTicks={d.Tick-start} delayTicks={delay} recoveryTicks={(park?delay-Duel.Rate:0)}");
                    return new CarryingRelease(d.Tick-sinceCut,d.Tick-start,delay,blockedAt,existing.Count-initialScouts.Length);
                }
                var open=Run(false,natural);
                var recovered=Run(true,heldGame);
                Require(open.Elapsed-open.Delay==recovered.Elapsed-recovered.Delay,
                    $"{survey.Code} production cadence changed after clearing a door");
                outcomes.Add(new CarryingCadence(draw,assigned,supported.Length,doors.Length,paid.Length,
                    paid[0].Duration+paid[0].DeployTicks,open,recovered));
            }

            Compare(offered,first,saved:true);
            if(first.Doors.Length<RidgeSite.ExitCount)
            {
                var (full,expected)=Scenario.Situation.Load<CarryingThroughputInputs>(key+"-full",startGameplay:false);
                Require(full.CheckpointTerrain.SameSurvey(survey) && full.CheckpointTerrain.SameDeposits(survey),
                    "Full exit control changed the occupied survey");
                bool reached=false;
                foreach(int draw in CarryingThroughputAlternatives(survey,offered.Config,first.HomePad))
                {
                    if(draw==expected.Requested)
                    {
                        Compare(full,expected,saved:true);
                        reached=true;
                        break;
                    }
                    var (alternative,inputs)=PrepareCarryingThroughput(survey,draw);
                    Compare(alternative,inputs,saved:false);
                    Require(inputs.Doors.Length<RidgeSite.ExitCount,$"{survey.Code} a preceding draw now fills all exits");
                }
                Require(reached,$"{survey.Code} missing full scout capacity control");
            }
            ObserveCarrying(predicate,new { Capacity=RidgeSite.ExitCount,Draws=outcomes });
            Console.WriteLine($"PASS {survey.Code} open cadence, occupied exits and recovery");
        }

        private sealed record CarryingRelease(int Ticks,int Elapsed,int Delay,int HeldAt,int Released);
        private sealed record CarryingCadence(int Requested,int Assigned,int Supported,int Doors,int Paid,int Prefix,
            CarryingRelease Open,CarryingRelease Park);
        internal sealed record CarryingLeadLane(int Lead,int Span,int Y,int West,int East);
        internal sealed record CarryingLeadInputs(CarryingLeadLane First,CarryingLeadLane Second,int SecondStartX,int SecondStartY);

        internal static (Duel Game,CarryingLeadInputs Inputs) AuthorCarryingLeads(bool compact)
        {
            var d=OpenCarryingCase(compact);
            var map=d.View(0).Layout;
            var pair=CarryingPair(map);
            CarryingLeadLane Lane(int seat)
            {
                int span=pair[seat],reach=map.SpanHalfLength(span)+map.Scale.Wall(Hull.Lead);
                return new CarryingLeadLane(Own(d,seat,Hull.Lead).Id,span,CarryingLine(map,span,Hull.Lead,reach),
                    map.SpanX(span)-reach,map.SpanX(span)+reach);
            }
            var first=Lane(0);
            var second=Lane(1);
            var standby=Actor(d,1,second.Lead);
            d.SetObserverFixture(first.Lead,(first.East,first.Y));
            return (d,new CarryingLeadInputs(first,second,standby.X,standby.Y));
        }

        internal static bool AtCarryingLeadCut(Duel d,CarryingLeadInputs input,bool compact)
        {
            if(!AtCarryingOpening(d,compact) || !d.StagedSource || input.First==null || input.Second==null)
                return false;
            var view=d.View(0);
            var map=view.Layout;
            var pair=CarryingPair(map);
            bool LegalLane(CarryingLeadLane row,int span)
            {
                int reach=map.SpanHalfLength(span)+map.Scale.Wall(Hull.Lead);
                return row.Span==span && row.West==map.SpanX(span)-reach && row.East==map.SpanX(span)+reach &&
                    Math.Abs((long)row.Y-map.SpanY(span))<=map.LaneClearance(span) &&
                    !map.Blocked(row.West,row.Y) && !map.Blocked(row.East,row.Y) &&
                    RidgeConvoy.Fits(map,Hull.Lead,row.West,row.Y) && RidgeConvoy.Fits(map,Hull.Lead,row.East,row.Y) &&
                    RidgeConvoy.Clear(map,Hull.Lead,row.West,row.Y,row.East,row.Y);
            }
            return pair.Length==2 && LegalLane(input.First,pair[0]) && LegalLane(input.Second,pair[1]) &&
                view.ReportedContact(input.First.Lead) is { Kind:Hull.Lead,Seat:0,State:Work.Idle } first &&
                At(first,(input.First.East,input.First.Y)) &&
                d.View(1).ReportedContact(input.Second.Lead) is { Kind:Hull.Lead,Seat:1 } second &&
                At(second,(input.SecondStartX,input.SecondStartY));
        }

        internal static void VerifyCarryingLeadHistory(Duel d,RecordedMatch cut)
        {
            VerifyCarryingOpening(d,cut,staged:true);
            var placement=cut.Input(2);
            Require(placement.Origin==InputOrigin.Fixture && placement.Seat==-1 && placement.Tick==1 &&
                placement.Accepted && placement.Data!=null,"Carrying Lead lost its initial placement");
        }

        // Both unique leads use their original actors, one per seat and deck.
        // There is no legal column of duplicate commanders to load-test.
        private static void CarryingLeads(bool compact)
        {
            var (d,input)=Scenario.Situation.Load<CarryingLeadInputs>(CarryingLeadRecipe(compact),startGameplay:false);
            var survey=d.CheckpointTerrain;
            var rows=new[]{input.First,input.Second};
            int finish=0,started=d.Tick;
            using var gameplay=Scenario.TimedGameplay(d,$"carrying.{(compact ? "C" : "W")}.leads");
            for(int seat=0;seat<RidgeCapacity.PairedSeats;seat++)
            {
                var row=rows[seat];
                var lead=Actor(d,seat,row.Lead);
                if(seat==1) d.SetObserverFixture(lead.Id,(row.East,row.Y));
                March(d,seat,lead.Id,(row.West,row.Y));
                finish=Math.Max(finish,(int)Math.Ceiling((row.East-row.West)*(double)Duel.Rate/lead.Speed));
            }
            int window=CarryingSeconds*Duel.Rate;
            Advance(d,window);
            for(int seat=0;seat<RidgeCapacity.PairedSeats;seat++)
            {
                var row=rows[seat];
                var lead=Actor(d,seat,row.Lead);
                int remaining=Math.Max(0,row.East-row.West-CarryingSeconds*lead.Speed);
                Require(At(lead,(row.West+remaining,row.Y)),
                    $"{survey.Code} lead {seat} lost ground at {lead.X},{lead.Y}");
                Console.WriteLine($"TRAFFIC {survey.Code} Lead seat={seat} span={row.Span} "+
                    $"seconds={CarryingSeconds} shortOfGoalMm={remaining}");
            }
            // A long span can take more than one minute even at full speed.
            Advance(d,Math.Max(0,finish-window)+1);
            for(int seat=0;seat<RidgeCapacity.PairedSeats;seat++)
                Require(At(Actor(d,seat,rows[seat].Lead),(rows[seat].West,rows[seat].Y)),
                    $"Lead {seat} failed to reach the opposite landing");
            var ends=rows.Select((row,seat)=>Actor(d,seat,row.Lead)).ToArray();
            ObserveCarrying(survey,"leads",new { Actors=ends.Select(lead=>lead.Id),Spans=rows.Select(row=>row.Span),
                AtLanding=ends.Select((lead,seat)=>At(lead,(rows[seat].West,rows[seat].Y))),StartTick=started,Tick=d.Tick });
            Console.WriteLine($"PASS carrying.{(compact ? "C" : "W")}.leads");
        }

        // A supported straight lane must stay supported when split where
        // the rounded leading edge first touches a relief cell. Exercise
        // both travel bearings and reverse the exact same short segment.
        private static void HeavyDeckSubsteps(RidgeMap map,int span,int y,int west,int east,int speed)
        {
            const Hull kind=Hull.Heavy;
            const int pitch=RidgeMap.ReliefPitch;
            const double quarterMillimetre=.25;
            int wall=map.Scale.Wall(kind);
            double step=(double)speed/Duel.Rate;
            int origin=map.ReliefSurface.Left;
            int start=origin+(west-origin)/pitch*pitch;
            for(int cell=start;cell<=east;cell+=pitch)
            for(int direction=-1;direction<=1;direction+=2)
            {
                double touch=cell+direction*(wall+quarterMillimetre);
                double approach=touch+direction*step;
                if(Math.Min(touch,approach)<west || Math.Max(touch,approach)>east) continue;
                Require(map.SupportsTravel(kind,approach,y,touch,y) &&
                    map.SupportsTravel(kind,touch,y,approach,y),
                    $"{map.Code} Heavy span {span} lost supported substep at relief seam {cell}/{y}, direction {direction}");
            }
        }

        private static void HeavyDeckDenials(RidgeMap map,int span,int speed)
        {
            const Hull kind=Hull.Heavy;
            const int pitch=RidgeMap.ReliefPitch;
            var deck=map.Deck(span);
            int x=map.SpanX(span),y=map.SpanY(span),wall=map.Scale.Wall(kind);
            double step=(double)speed/Duel.Rate;
            var broken=map.WithPassages(map.OpenMask.Without(span));
            Require(map.SupportsTravel(kind,x,y,x+step,y) &&
                !broken.SupportsTravel(kind,x,y,x+step,y),
                $"{map.Code} Heavy span {span} did not refuse the breached deck");

            // Pick a real face by its slopes and footprint relative to the
            // installed steel. Its raw mesh must be steep and the entire
            // face must lack a deck. This does not use a failed route or
            // movement decision to select the expected refusal.
            var grid=map.ReliefSurface;
            int firstX=Math.Max(0,(deck.Left-grid.Left)/pitch);
            int lastX=Math.Min((grid.Right-grid.Left)/pitch,(deck.Right-grid.Left)/pitch+1);
            int band=wall+4*pitch;
            int firstY=Math.Max(0,(deck.Top-band-grid.Top)/pitch);
            int lastY=Math.Min((grid.Bottom-grid.Top)/pitch,(deck.Bottom+band-grid.Top)/pitch+1);
            static bool Steep(long dx,long dy)=>dx*dx+dy*dy>(long)RidgeMap.CliffRise*RidgeMap.CliffRise;
            for(int row=firstY;row<lastY;++row)
            for(int col=firstX;col<lastX;++col)
            {
                int nw=grid.Height(col,row),ne=grid.Height(col+1,row);
                int sw=grid.Height(col,row+1),se=grid.Height(col+1,row+1);
                bool upper=Steep(ne-nw,se-ne);
                if(!upper && !Steep(se-sw,sw-nw)) continue;
                int left=grid.Left+col*pitch,top=grid.Top+row*pitch;
                bool steel=false;
                foreach(ref readonly var other in map.TidalSpans)
                    if(other.Overlap(left,top,left+pitch,top+pitch)) { steel=true; break; }
                if(steel) continue;
                int px=left+(upper?3:1)*pitch/4,py=top+(upper?1:3)*pitch/4;
                double shortStep=Math.Min(step,pitch/8d);
                Require(!map.SupportsTravel(kind,px,py,px+shortStep,py) &&
                    !map.SupportsTravel(kind,px+shortStep,py,px,py),
                    $"{map.Code} Heavy accepted a short step on an unsupported steep face at {px}/{py}");
                return;
            }
            throw new InvalidOperationException($"{map.Code} Heavy span {span} lost its unsupported steep-face control");
        }

        // Repeat the original mixed journey at increasing concurrent loads.
        // Other ground classes run full-width rows on both bridges. Bound the
        // column by unobstructed travel in the same one-minute leg window.
        private sealed record CarryingLeg(int Direction,int Arrival,int[] First,int[] Last,int[] Cargo,int Local);
        private sealed record CarryingFlow(int Lanes,int Rows,int Staged,bool Mixed,CarryingLeg[] Legs);

        private static CarryingFlow CarryingTraffic(RidgeMap survey, Hull kind, int lanes, bool mixed=false)
        {
            const int budget=CarryingSeconds*Duel.Rate;
            int seat=RidgeDesigns.Supports(Side.Custodians,kind)?0:1;
            var d=Scenario.Open(Arena.Ridge,Side.Custodians,Side.FarShore,RidgeConfig.Standard,
                survey:survey);
            CapacityStart(d);
            if(mixed)
            {
                Order(d,0,Maneuver.Found,0,(int)WorksAction.Commission);
                Order(d,0,Maneuver.Gather,RidgeHomestead.OpeningId(0,1),HomeNode(d.View(0).HomePad));
            }
            var view=d.View(seat);
            var map=view.Layout;
            int gap=map.Scale.Gap(kind,kind),pitch=gap+RowPaddingMm;
            var pair=CarryingPair(map);
            int common=pair.Min(map.SpanHalfLength);
            int reach=common+(mixed?MixedSetbackMm:map.Scale.Wall(kind)+1000);
            int heading=RidgeConvoy.Bearing(-1,0);
            var align=new int[map.SpanCount];
            int speed=d.Config.Speed(kind,view.Own);
            string label=$"{survey.Code} {(mixed?"Patrol+Worker":kind.ToString())} lanes={lanes}";
            Hull Role(int row)=>mixed && (row&1)!=0?Hull.Worker:kind;
            int LaneOffset(int span,int lane)=>align[span]+lane*gap-(lanes-1)*gap/2;
            // Stage the load on supported ground, facing down its real lane.
            // The measured column may straddle a bank while queuing. Every
            // member has to clear the full failure gap in every direction.
            bool Line(int span,int count)
            {
                int outside=reach+pitch*(count-1);
                for(int delta=0;delta<=map.LaneClearance(span);delta+=RowPaddingMm)
                for(int sign=1;sign>=-1;sign-=2)
                {
                    align[span]=sign*delta;
                    bool open=true;
                    for(int i=0;i<lanes && open;i++)
                    {
                        int y=map.SpanY(span)+LaneOffset(span,i);
                        open=RidgeConvoy.Clear(map,kind,map.SpanX(span)+outside,y,map.SpanX(span)-outside,y,heading);
                    }
                    if(open) return true;
                }
                return false;
            }
            int minimum=mixed ? MixedRows : 1;
            while(reach>RidgeMap.BreakHalf &&
                (!Line(pair[0],minimum) || !Line(pair[1],minimum))) reach-=RowPaddingMm;
            Require(reach>RidgeMap.BreakHalf,$"{label} missing legal staging for {minimum} rows");
            int measure=reach>=common ? common : RidgeMap.BreakHalf;
            // Increase depth one row at a time. Both directions must accept
            // every actual footprint, including the reversed order of rows.
            string? Obstruction(int count)
            {
                if((2*reach+(count-1)*pitch)*Duel.Rate>budget*speed) return "travel-window";
                foreach(int span in pair)
                for(int lane=0;lane<lanes;lane++)
                for(int row=0;row<count;row++)
                {
                    int y=map.SpanY(span)+LaneOffset(span,lane);
                    int east=map.SpanX(span)+reach+pitch*row,west=map.SpanX(span)-reach-pitch*(count-1-row);
                    var role=Role(row);
                    if(!RidgeConvoy.Fits(map,role,east,y,heading) || !RidgeConvoy.Fits(map,role,west,y,heading) ||
                        !RidgeConvoy.Clear(map,role,east,y,west,y,heading))
                        return $"approach(span={span},lane={lane},row={row},role={role},west={west},east={east},y={y})";
                }
                return null;
            }
            int rows=0;
            string? blocked;
            while((blocked=Obstruction(rows+1))==null) rows++;
            Console.WriteLine($"LOAD {label} rows={rows} reachMm={reach} measureMm={measure} next={blocked}");
            Require(rows>0 && (!mixed || rows>=MixedRows),$"{label} insufficient legal rows");
            label+=$" rows={rows}";
            var column=new Dictionary<int,(int Span,int Y,int West,int East)>();
            using(new Scenario.Edit(d))
            foreach(int span in pair)
            for(int lane=0;lane<lanes;lane++)
            for(int row=0;row<rows;row++)
            {
                var role=Role(row);
                int dy=LaneOffset(span,lane);
                int y=map.SpanY(span)+dy;
                int east=map.SpanX(span)+reach+pitch*row,west=map.SpanX(span)-reach-pitch*(rows-1-row);
                int id=d.SpanFixture(seat,role,span,east-map.SpanX(span),dy,ore:role==Hull.Worker);
                column.Add(id,(span,y,west,east));
            }
            if(kind==Hull.Heavy)
            {
                foreach(var c in column.Values.Distinct())
                    HeavyDeckSubsteps(map,c.Span,c.Y,c.West,c.East,speed);
                HeavyDeckDenials(map,pair[1],speed);
            }
            int staged=d.View(seat).Units.Where(a=>column.TryGetValue(a.Id,out var c) && c.Span==pair[0]).Sum(a=>a.Cargo);
            Require((staged>0)==(mixed || kind==Hull.Worker),$"{label} unexpected starting load");
            var legs=new List<CarryingLeg>();
            string predicate=CarryingCase(survey.Span!=0,"hull."+kind);
            using var gameplay=Scenario.TimedGameplay(d,$"{predicate}/{(mixed ? "mixed" : "formed")}-{lanes}");
            (int Arrival,int First,int Last)? previous=null;
            foreach(int direction in new[]{-1,1,-1})
            {
                int start=d.Tick,delivered=d.View(seat).Delivered;
                foreach(var (id,c) in column) March(d,seat,id,(direction<0?c.West:c.East,c.Y));
                var cleared=new HashSet<int>();
                int[] first=new int[pair.Length],last=new int[pair.Length],cargo=new int[pair.Length];
                Until(d,budget,()=>
                {
                    int arrived=0;
                    foreach(var actor in d.View(seat).Units)
                    {
                        if(!column.TryGetValue(actor.Id,out var c)) continue;
                        if(At(actor,(direction<0?c.West:c.East,c.Y))) arrived++;
                        if(Math.Abs(actor.X-map.SpanX(c.Span))<map.SpanHalfLength(c.Span) && actor.Y!=c.Y)
                            throw Scenario.Timeout(d,$"{label} #{actor.Id} left assigned lane at {actor.X},{actor.Y}");
                        if(direction*(actor.X-map.SpanX(c.Span))<measure || !cleared.Add(actor.Id)) continue;
                        int index=Array.IndexOf(pair,c.Span);
                        if(first[index]==0) first[index]=d.Tick;
                        last[index]=d.Tick;
                        cargo[index]+=actor.Cargo;
                    }
                    return arrived==column.Count;
                },$"{label} stalled from tick {start}");
                int local=d.View(seat).Delivered-delivered;
                var leg=(d.Tick-start,first[0]-start,last[0]-start);
                Require(cleared.Count==column.Count && cargo.All(n=>n==staged) &&
                    first[0]==first[1] && last[0]==last[1] && (rows==1 || first[0]<last[0]) &&
                    (!mixed || local>0) && (previous==null || previous==leg),
                    $"{label} inconsistent traffic or supply from tick {start}");
                previous=leg;
                legs.Add(new CarryingLeg(direction,leg.Item1,first.Select(t=>t-start).ToArray(),
                    last.Select(t=>t-start).ToArray(),cargo,local));
                Console.WriteLine($"TRAFFIC {label} from={start} to={d.Tick} direction={direction} "+
                    $"perDeck={column.Count/2} first={string.Join("/",first)} last={string.Join("/",last)} "+
                    $"cargo={string.Join("/",cargo)} localDelivered={local}");
            }
            return new CarryingFlow(lanes,rows,staged,mixed,legs.ToArray());
        }
    }
}
