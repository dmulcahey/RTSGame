#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Crossing
{
    public static partial class DuelChecks
    {
        private const int ArmyEpoch=5;
        private static byte[] MarchGroup(long first,int revision,int[] ids,int x,int y,
            int heading=900,int spacing=RidgeFormation.DefaultPitch,int turns=0,OrderFlags flags=OrderFlags.Direct) =>
            RidgeArmyGesture.Encode(ArmyEpoch,first,1,revision,ids,x,y,heading,spacing,turns,flags);

        internal static void ArmyMoveChecks()
        {
            FormationFrames();
            WoodlandMarch();
            WoodlandAmbush();
            WoodlandDiscovery();
            WoodlandAdmin();
            ArmyFrames();
            ArmyOrders(0);
            ArmyOrders(48);
            ArmyOrders(64);
        }

        // A real crossing and its surrounding forest. Legal initial actors are
        // staged deliberately. The game owns all subsequent positions, sight,
        // weapons and clearing work. Store both seats at the exact input cut.
        private sealed class AmbushProof
        {
            private readonly Duel game;
            private readonly MatchRecording log;
            private readonly List<(int Tick,int Input,int Seat,byte[] Packet)> frames=new();
            internal AmbushProof(Duel game,MatchRecording log) { this.game=game;this.log=log; }
            // Compare serialized projections without rebuilding a fresh map for each frame.
            private static byte[] Packet(Duel d,int seat)
            {
                using var bytes=new MemoryStream();
                using(var writer=new BinaryWriter(bytes,System.Text.Encoding.UTF8,true))
                    DuelWire.WriteView(writer,d.WatchReport(seat));
                return bytes.ToArray();
            }
            internal void Mark()
            {
                for(int seat=0;seat<2;seat++)
                    frames.Add((game.Tick,log.InputCount,seat,Packet(game,seat)));
            }
            internal void Verify()
            {
                Mark();
                var archive=RecordedMatch.Read(log.Capture().Encode());
                Require(archive.Staged,"Staged crossing was misidentified as an ordinary match.");
                archive.Verify();
                var cursor=archive.Open(game.Tick);
                Require(cursor.Game.SaveState().SequenceEqual(game.SaveState()),"Crossing replay changed the final state.");
                foreach(var frame in frames)
                {
                    cursor.Seek(frame.Tick,frame.Input);
                    Require(Packet(cursor.Game,frame.Seat).SequenceEqual(frame.Packet),
                        $"Ambush report changed at tick {frame.Tick}, input {frame.Input}, seat {frame.Seat}.");
                }
            }
        }

        // Place the same drill beside the nearest usable upstream approach.
        // All offsets are local survey mm. Reflect or rotate the entire party,
        // never the landscape. Select by physical fit before issuing any order.
        private readonly struct AmbushStand
        {
            internal readonly (int X,int Y) Stem,Spot,Mouth,Finish,Turn,Reserve,Clearing,
                Pullout,Opposite,First,Last,Gun;
            internal readonly int Span;
            private readonly int dx,dy;
            internal AmbushStand(int span,int x,int y,int gap,int along,int across,bool vertical)
            {
                this=default;
                Span=span;
                Stem=(x,y);
                Spot=vertical ? (x+across*gap,y) : (x,y+across*gap);
                dx=vertical ? 0 : along;
                dy=vertical ? along : 0;
                Mouth=Point(-6200); Finish=Point(6200);
                Reserve=Point(-10300); Clearing=Point(10300);
                Turn=Point(0,3400);
                Pullout=Point(-6200,-4300); Opposite=Point(6200,-4300);
                First=Point(-2000); Last=Point(2000);
                Gun=Point(-2300,-3900);
            }
            internal (int X,int Y) Point(int run,int side=0) =>
                (Spot.X+dx*run+Math.Sign(Spot.X-Stem.X)*side,
                 Spot.Y+dy*run+Math.Sign(Spot.Y-Stem.Y)*side);
        }

        private static (AmbushStand Stand,(int X,int Y) Scout) AmbushGround(RidgeMap map,RidgeConfig rules)
        {
            static long D2((int X,int Y) a,(int X,int Y) b)
            {
                long x=a.X-b.X,y=a.Y-b.Y;
                return x*x+y*y;
            }
            bool Clear(Hull k,(int X,int Y) a,(int X,int Y) b)=>RidgeConvoy.Clear(map,k,a.X,a.Y,b.X,b.Y);
            bool Sight((int X,int Y) a,(int X,int Y) b)=>map.FireLine(a.X,a.Y,b.X,b.Y);
            long scan=(long)rules.ScanRadius*rules.ScanRadius;
            long close=(long)rules.CloseDetect*rules.CloseDetect;
            long shot=(long)rules.Range(Hull.Patrol)*rules.Range(Hull.Patrol);
            int small=map.Scale.Wall(Hull.Scout),big=map.Scale.Wall(Hull.Heavy);
            // Keep the approach within one thirty-second staged march on
            // either side. Check the actual swept route as well as distance.
            int reach=30*Math.Min(rules.Speed(Hull.Scout,Side.Custodians),rules.Speed(Hull.Scout,Side.FarShore));
            int gaps=0,detours=0,stations=0,targets=0,linked=0;
            foreach(int span in Enumerable.Range(0,map.PublicCount).Where(map.Open).OrderBy(map.SpanY))
            {
                var west=map.BridgeAnchor(span,0);
                var east=map.BridgeAnchor(span,1);
                var deck=(X:map.SpanX(span),Y:map.SpanY(span));
                Require(RidgeConvoy.Fits(map,Hull.Scout,deck.X,deck.Y) &&
                    !RidgeConvoy.Fits(map.WithPassages(map.OpenMask.Without(span)),Hull.Scout,deck.X,deck.Y),
                    $"Missing live or denied crossing {span} on {map.Code} at {deck}.");
                long Distance((int X,int Y) p)=>Math.Min(D2(west,p),D2(east,p));
                // The head of the graded road can be bare. Require an actual
                // route from the gap to the bridge, even around a bend or scarp.
                foreach(var tree in map.HighlandForest().OrderBy(t=>Distance((t.X,t.Y))))
                {
                    if(Distance((tree.X,tree.Y))>(long)reach*reach) break;
                    if(!map.StandingTree(tree.X,tree.Y)) continue;
                    int root=Math.Clamp((2*tree.Radius*RidgeMap.FlareMmPerMetre+500)/1000,
                        RidgeMap.MinFlare,RidgeMap.MaxFlare);
                    for(int axis=0;axis<2;axis++)
                    for(int side=1;side>=-1;side-=2)
                    for(int along=1;along>=-1;along-=2)
                    {
                        var p=new AmbushStand(span,tree.X,tree.Y,root+(small+big)/2,along,side,axis!=0);
                        if(map.Overhead(p.Spot.X,p.Spot.Y)!=RidgeMap.Canopy.Continuous ||
                            !Clear(Hull.Scout,p.Mouth,p.Clearing) || Clear(Hull.Heavy,p.Mouth,p.Finish)) continue;
                        gaps++;
                        if(!Clear(Hull.Heavy,p.Reserve,p.Mouth) || !Clear(Hull.Heavy,p.Reserve,p.Turn) ||
                            !Clear(Hull.Heavy,p.Turn,p.Finish)) continue;
                        detours++;
                        if(!Clear(Hull.Worker,p.Pullout,p.First) || !Clear(Hull.Worker,p.Opposite,p.Finish) ||
                            !Sight(p.Opposite,p.First) || !RidgeConvoy.Fits(map,Hull.Patrol,p.Gun.X,p.Gun.Y)) continue;
                        stations++;
                        // The silent scout must be outside the starting scan,
                        // inside the stopped scout's scan, and beyond close contact.
                        (int X,int Y)? target=null;
                        for(int back=10000;target==null && back>=8000;back-=500)
                        for(int run=3000;run<=5500;run+=500)
                        {
                            var q=p.Point(run,-back);
                            if(D2(p.Mouth,q)<=scan || D2(p.Spot,q)>scan || D2(p.Gun,q)<=close || D2(p.Gun,q)>shot ||
                                map.Overhead(q.X,q.Y)==RidgeMap.Canopy.Open || !RidgeConvoy.Fits(map,Hull.Scout,q.X,q.Y) ||
                                !Sight(p.Spot,q) || !Sight(p.Gun,q)) continue;
                            target=q;
                            break;
                        }
                        if(target==null) continue;
                        targets++;
                        // The root must be the removable obstruction. Model only
                        // the proposed stations, leaving grade and water intact.
                        var width=RidgeFelling.GroupWidth(map.Scale,Hull.Heavy);
                        var lane=new RidgeFelling.Lane(new Directive(Maneuver.ClearSite,1,
                            p.First.X,p.First.Y,width,OrderFlags.Exact,p.Last.X,p.Last.Y));
                        var cuts=Enumerable.Range(0,lane.Steps+1).Select(lane.At).Where(map.NeedsCut).ToArray();
                        var opened=map.ExtendCuts(cuts);
                        if(!opened.CutAt(tree.X,tree.Y) ||
                            !RidgeConvoy.Clear(opened,Hull.Heavy,p.Reserve.X,p.Reserve.Y,p.Finish.X,p.Finish.Y)) continue;
                        var path=RidgeConvoy.Plan(map,Hull.Scout,p.Clearing.X,p.Clearing.Y,deck.X,deck.Y);
                        if(path==null) continue;
                        linked++;
                        double length=CheckSurveySegments(map,path,p.Clearing,deck,Hull.Scout,"Ambush approach ");
                        if(length>reach) continue;
                        Console.WriteLine($"AMBUSH {map.Code} crossing {span} at {deck}, stem {p.Stem}, spot {p.Spot}, " +
                            $"target {target}, scout exit to deck {length/1000:F1} m, {path.Count} legs");
                        return (p,target.Value);
                    }
                }
            }
            throw new InvalidOperationException($"No woodland ambush at {map.PublicCount} public crossings on {map.Code}: " +
                $"{gaps} gaps, {detours} detours, {stations} working stands, {targets} targets, {linked} routes, {reach} mm reach.");
        }

        internal static void WoodlandAmbush()
        {
            const int seed=615;
            foreach(int seat in new[]{0,1})
            {
                int other=1-seat;
                // Admin speeds shorten the exercise. Keep a measured gap
                // between close detection and a stopped scout's survey.
                var rules=CapacityRules(("speedPercent",200),("Heavy.speedMm",1500),("Scout.speedMm",3000),
                    ("scanRadius",12500),("weatherTicks",0),("Scout.hp",20),("Patrol.damage",48),
                    ("rangePercent",150),("Patrol.rangeMm",RidgeStats.Range(Hull.Heavy)),("patchySight",50));
                var d=CapacityGame(rules,false,RidgeMap.Generate(seed,compact:true));
                using var log=Scenario.Record(d,watch:true,seed:seed);
                CapacityStart(d);
                // Keep the actual opening and both seats' original actors.
                var map=d.View(seat).Layout;
                var proof=new AmbushProof(d,log);
                var (site,hidden)=AmbushGround(map,rules);
                var (x,y)=site.Stem;
                var spot=site.Spot;
                var mouth=site.Mouth;
                var finish=site.Finish;
                var reserve=site.Reserve;
                var turn=site.Turn;
                var pullout=site.Pullout;
                var opposite=site.Opposite;
                var clearing=site.Clearing;
                int wall=map.Scale.Wall(Hull.Heavy);
                Require(map.StandingTree(x,y) &&
                    RidgeConvoy.Clear(map,Hull.Scout,mouth.X,mouth.Y,finish.X,finish.Y) &&
                    !RidgeConvoy.Clear(map,Hull.Heavy,mouth.X,mouth.Y,finish.X,finish.Y) &&
                    !map.TimberClear(spot.X,spot.Y,spot.X,spot.Y,wall,wall,out var root) && (root.X,root.Y)==site.Stem &&
                    RidgeConvoy.Clear(map,Hull.Heavy,reserve.X,reserve.Y,turn.X,turn.Y) &&
                    RidgeConvoy.Clear(map,Hull.Heavy,turn.X,turn.Y,finish.X,finish.Y),
                    $"Missing scout gap, blocking stem or intact heavy detour at {site.Stem} on {map.Code}.");
                int heavy=d.StageLandmarkActor(seat,Hull.Heavy,reserve.X,reserve.Y);
                int scout=d.StageLandmarkActor(seat,Hull.Scout,mouth.X,mouth.Y);
                int crew=d.StageLandmarkActor(seat,Hull.Worker,pullout.X,pullout.Y);
                int rival=d.StageLandmarkActor(other,Hull.Worker,opposite.X,opposite.Y);
                // A silent enemy scout is concealed from ordinary hulls on
                // the opposite shoulder. Hold both guns while finding the contact.
                int gun=d.StageLandmarkActor(seat,Hull.Patrol,site.Gun.X,site.Gun.Y);
                int target=d.StageLandmarkActor(other,Hull.Scout,hidden.X,hidden.Y);
                var column=StageCoveredColumn(d,seat,site);
                var patchy=HillPair(d,seat,RidgeMap.Canopy.Patchy);
                var full=HillPair(d,seat,RidgeMap.Canopy.Continuous);
                var ground=ApproachCover(d,seat,full.Gun);
                foreach(int id in new[]{column.Heavy,patchy.Gun,full.Gun}) Order(d,seat,Maneuver.Stance,id,(int)FirePolicy.Hold);
                foreach(int id in new[]{patchy.Watch,full.Watch}) Order(d,other,Maneuver.Stance,id,(int)FirePolicy.Hold);
                bool Seen()=>d.View(seat).ReportedContact(target)!=null;
                bool Fired(int id)=>d.View(seat).Events.Any(e=>e.Source==id &&
                    e.Phase is RidgeEventPhase.Launch or RidgeEventPhase.Instant);
                Order(d,seat,Maneuver.Stance,gun,(int)FirePolicy.Hold);
                Order(d,seat,Maneuver.Stance,heavy,(int)FirePolicy.Hold);
                d.Step();
                Require(Actor(d,seat,heavy).Fire==FirePolicy.Hold && !d.View(seat).Events.Any(e=>e.Source==heavy),
                    "Holding heavy fired before the decision.");
                Require(!Seen() && Actor(d,other,target).Concealed && !Fired(gun) &&
                    !d.Apply(seat,new Directive(Maneuver.Attack,gun,target)),
                    "Concealed scout leaked before the ambush.");
                proof.Mark();
                var start=d.View(seat);
                var offer=RidgeFormation.Chart(start,new[]{start.ReportedContact(heavy)!,start.ReportedContact(scout)!},
                    spot.X,spot.Y,RidgeFormation.RouteChoice.ScoutsAhead);
                Require(offer.Available && offer.Eligible==2 && offer.Moving==1 && offer.CanScout,
                    "No explicit scout-only crossing choice.");
                Scenario.Order(d,seat,offer.Guide(new Directive(Maneuver.March,scout,spot.X,spot.Y,flags:OrderFlags.Direct)));
                Until(d,6*Duel.Rate,()=>At(Actor(d,seat,scout),spot),"Scout did not take the concealed stand.");
                d.Step();
                Require(Seen() && Actor(d,seat,scout).Concealed && map.Overhead(spot.X,spot.Y)==RidgeMap.Canopy.Continuous &&
                    !Fired(gun) && !Fired(heavy),$"Stopped spot={Seen()}, concealed={Actor(d,seat,scout).Concealed}, crown={map.Overhead(spot.X,spot.Y)}, shots={Fired(gun)}/{Fired(heavy)}.");
                proof.Mark();
                Order(d,seat,Maneuver.Attack,gun,target);
                d.Step();
                Require(Fired(gun) && !Fired(heavy) && Actor(d,seat,gun).Fire==FirePolicy.Hold,
                    "Explicit first shot was not confined to the selected guard.");
                proof.Mark();
                var strike=CompleteGuardStrike(d,seat,gun,target);
                Require(strike.Lethal && strike.Damage>0 && d.View(other).ReportedContact(target)==null &&
                    !d.Apply(seat,new Directive(Maneuver.Attack,gun,target)),"Missing terminal loss or a stale target remained legal.");
                proof.Mark();
                Console.WriteLine($"PASS seat {seat} stationary scout, under-canopy first shot and loss at tick {d.Tick}");
                March(d,seat,scout,finish);
                Until(d,20*Duel.Rate,()=>At(Actor(d,seat,scout),finish),"Scout did not fit the gap.");
                Require(At(Actor(d,seat,heavy),reserve) && d.View(seat).Layout.CutPatches.IsEmpty,
                    "Sending the scout moved the heavy or opened the forest.");
                March(d,seat,scout,clearing);
                Until(d,10*Duel.Rate,()=>At(Actor(d,seat,scout),clearing),"Scout did not release the exit.");
                proof.Mark();
                Console.WriteLine($"PASS seat {seat} scout through intact gap on {map.Code}, tick {d.Tick}");
                CompareCrownSight(d,seat,proof,patchy,full,ground);
                MarchCoveredColumn(d,seat,proof,column);
                var alternative=log.Capture().Fork(d.Tick);
                using(var otherLog=Scenario.Record(alternative,watch:true,seed:seed))
                {
                    var alt=new AmbushProof(alternative,otherLog);
                    var bypass=new Directive(Maneuver.March,heavy,finish.X,finish.Y,flags:OrderFlags.Via|OrderFlags.Direct,x2:turn.X,y2:turn.Y);
                    Scenario.Order(alternative,seat,bypass);
                    Require(alternative.KnowledgePath(heavy).Contains(turn),"Player's detour lost its turn.");
                    alt.Mark();
                    Until(alternative,30*Duel.Rate,()=>At(Actor(alternative,seat,heavy),finish),"Heavy missed the intact detour.");
                    Require(alternative.View(seat).Layout.StandingTree(x,y) && alternative.View(seat).Layout.CutPatches.IsEmpty,
                        "Detour silently cleared a stem.");
                    alt.Verify();
                    Console.WriteLine($"PASS seat {seat} held heavy took the uncut detour, tick {alternative.Tick}");
                }
                var initial=d.View(seat);
                int width=RidgeFelling.GroupWidth(initial,new[]{heavy,crew});
                RidgeLaneOffer Quote(DuelView v)=>RidgeFelling.PreviewLane(v,crew,site.First.X,site.First.Y,site.Last.X,site.Last.Y,width,new[]{crew,heavy});
                var lane=Quote(initial);
                Require(lane.Allowed && lane.Ticks>1 && !d.Apply(other,lane.Order),"Crossing work refusal or seat error: "+lane.Reason);
                Scenario.Order(d,seat,lane.Order);
                Until(d,20*Duel.Rate,()=>Actor(d,seat,crew).WorkTicks>0,"Cutting crew did not reach the gap.");
                var observed=d.View(other);
                var pending=d.View(seat).LaneWork.Single();
                Require(observed.LaneWork.Length==1 && observed.LaneWork[0].Same(pending) &&
                    observed.LaneWork[0].Left==pending.Left && observed.LaneWork[0].FaceX==0 && observed.LaneWork[0].FaceY==0 &&
                    d.View(seat).Layout.StandingTree(x,y) && pending.Left==Actor(d,seat,crew).WorkTicks,
                    $"Unexpected visible work or early cut: {observed.LaneWork.Length}, {pending.Left} at {d.Tick}.");
                Order(d,seat,Maneuver.Stop,crew);
                d.Step();
                var resume=Quote(d.View(seat));
                Require(resume.Allowed && resume.Ticks==lane.Ticks-1 && d.View(seat).Layout.CutPatches.IsEmpty,
                    "The interrupted cut lost progress or opened early.");
                proof.Mark();
                // One stem can occupy several adjacent stations. Count actual
                // labor, excluding travel and dispatch. A newly completed
                // cap contributes its last tick even when WorkTicks is zero.
                var state=d.SaveState();
                var restored=Duel.RestoreState(state);
                Require(restored.SaveState().SequenceEqual(state) && Quote(restored.View(seat)).Ticks==resume.Ticks,
                    "Interrupted lane changed across save and load.");
                Scenario.Order(d,seat,resume.Order);
                Scenario.Order(restored,seat,resume.Order);
                int spent=0;
                var oldCuts=d.View(seat).Layout.Cuts;
                for(int i=0;i<30*Duel.Rate && Actor(d,seat,crew).State==Work.Fell;i++)
                {
                    d.Step();
                    restored.Step();
                    var now=d.View(seat).Layout.Cuts;
                    if(Actor(d,seat,crew).WorkTicks>0 || !now.Matches(oldCuts)) spent++;
                    oldCuts=now;
                }
                Require(Actor(d,seat,crew).State!=Work.Fell && d.SaveState().SequenceEqual(restored.SaveState()),
                    "Clearing failed to resume identically after restoration.");
                Require(resume.Ticks==spent && lane.Ticks==spent+1,
                    $"Overlap charged work twice. Predicted {lane.Ticks}, after stop {resume.Ticks}, worked {spent+1}.");
                var after=d.View(seat).Layout;
                Require(after.CutAt(x,y) && !after.StandingTree(x,y) && initial.Layout.StandingTree(x,y) &&
                    RidgeConvoy.Clear(after,Hull.Heavy,mouth.X,mouth.Y,finish.X,finish.Y),
                    "A completed cut did not admit the larger hull.");
                proof.Mark();
                March(d,seat,crew,pullout);
                Until(d,20*Duel.Rate,()=>At(Actor(d,seat,crew),pullout),"Cutter did not release the lane.");
                March(d,seat,heavy,finish);
                Until(d,30*Duel.Rate,()=>At(Actor(d,seat,heavy),finish),"Heavy failed to take the opening.");
                March(d,seat,heavy,turn);
                Until(d,20*Duel.Rate,()=>At(Actor(d,seat,heavy),turn),"Heavy did not release the exit.");
                March(d,other,rival,finish);
                Until(d,20*Duel.Rate,()=>At(Actor(d,other,rival),finish),"Rival missed the exit.");
                Require(d.View(other).Layout.CutAt(x,y),"Rival did not observe the physical gap.");
                March(d,other,rival,mouth);
                Until(d,30*Duel.Rate,()=>At(Actor(d,other,rival),mouth),"Rival did not traverse the cut.");
                proof.Verify();
                Console.WriteLine($"PASS crossing seat {seat} seed {seed}, scout, detour, interrupted cut {lane.Ticks} to {resume.Ticks}, heavy and rival tick {d.Tick}");
            }
        }

        internal static void WoodlandMarch()
        {
            // Deliberate mixed staging on a real generated woodland. The
            // authority, report, body sweeps and both orders are production.
            const int seed=905595137;
            var game=CapacityGame(solo:false,survey:RidgeMap.Generate(seed));
            using var history=Scenario.Record(game,seed:seed,watch:true);
            CapacityStart(game);
            game.StageScaleDuel();
            var map=game.View(0).Layout;
            int big=map.Scale.Wall(Hull.Heavy),small=map.Scale.Wall(Hull.Scout);
            int gap=Math.Max(map.Scale.Gap(Hull.Heavy,Hull.Scout),3000);
            (int X,int Y) mouth=default,goal=default,narrow=default;
            foreach(var tree in map.HighlandForest())
            {
                // Prove a real stem admits the scout but not the heavy.
                int offset=Math.Clamp((2*tree.Radius*RidgeMap.FlareMmPerMetre+500)/1000,
                    RidgeMap.MinFlare,RidgeMap.MaxFlare)+(small+big)/2;
                int tx=tree.X+offset;
                if(narrow==default && RidgeConvoy.Fits(map,Hull.Scout,tx,tree.Y) &&
                    !map.TimberClear(tx,tree.Y,tx,tree.Y,big,big) &&
                    !RidgeConvoy.Fits(map,Hull.Heavy,tx,tree.Y)) narrow=(tx,tree.Y);
                int y=tree.Y+tree.Radius,a=tree.X-7000,b=tree.X+7000;
                if(mouth==default && RidgeConvoy.Clear(map,Hull.Heavy,a,y,b,y) &&
                    RidgeConvoy.Clear(map,Hull.Scout,a,y+gap,b,y+gap))
                {
                    var group=new[]{new RidgeFormation.Member(1,Hull.Heavy,a,y),
                        new RidgeFormation.Member(2,Hull.Scout,a,y+gap)};
                    var direct=RidgeFormation.PlanRoute(map,group,b,y,RidgeFormation.RouteChoice.Fastest,0);
                    var hidden=RidgeFormation.PlanRoute(map,group,b,y,RidgeFormation.RouteChoice.Covered,0);
                    if(direct.Available && direct.Guided && hidden.Guided && hidden.ExposedMm<direct.ExposedMm)
                    { mouth=(a,y); goal=(b,y); }
                }
                if(mouth!=default && narrow!=default) break;
            }
            Require(mouth!=default && narrow!=default,"Missing real mixed-group gap or cover alternative.");
            int heavy=game.StageScaleActor(0,Hull.Heavy,mouth),
                scout=game.StageScaleActor(0,Hull.Scout,(mouth.X,mouth.Y+gap));
            var view=game.View(0);
            var groupRows=new[]{view.ReportedContact(heavy)!,view.ReportedContact(scout)!};
            RidgeFormation.MarchReport Ask(RidgeFormation.RouteChoice choice,OrderFlags flags=0)=>
                RidgeFormation.Chart(view,groupRows,goal.X,goal.Y,choice,flags);
            var route=Ask(RidgeFormation.RouteChoice.Fastest);
            var covered=Ask(RidgeFormation.RouteChoice.Covered);
            var alone=Ask(RidgeFormation.RouteChoice.ScoutsAhead);
            Require(route.Available && route.CanScout && route.Narrowed && route.Guided &&
                route.Eligible==2 && route.Moving==2 && route.Exposed && route.Gaps.Count>0 &&
                covered.Available && covered.ExposedMm<route.ExposedMm &&
                covered.Path[0]==mouth && covered.Path[^1]==goal &&
                alone.Moving==1 && alone.Eligible==2 && alone.Path[0].Y==mouth.Y+gap,
                "Mixed, covered and scout-only previews were not distinct.");
            Require(!Ask(RidgeFormation.RouteChoice.Covered,OrderFlags.Exact).Available &&
                !Ask(RidgeFormation.RouteChoice.Covered,OrderFlags.Append).Available &&
                !RidgeFormation.Chart(view,new[]{groupRows[0],groupRows[0]},goal.X,goal.Y,
                    RidgeFormation.RouteChoice.Fastest).Available &&
                !RidgeFormation.Chart(game.AudienceView(),groupRows,goal.X,goal.Y,
                    RidgeFormation.RouteChoice.Fastest).Available &&
                !RidgeFormation.Chart(game.View(1),groupRows,goal.X,goal.Y,
                    RidgeFormation.RouteChoice.Fastest).Available &&
                !RidgeFormation.Chart(view,groupRows,narrow.X,narrow.Y,
                    RidgeFormation.RouteChoice.Fastest).Available,
                "Invalid, repeated, rival or impossibly narrow march previewed.");
            var guide=covered.Guide(new Directive(Maneuver.March,heavy,goal.X,goal.Y,flags:OrderFlags.Direct));
            Require(guide.Flags==(OrderFlags.Via|OrderFlags.Direct) && covered.Path.Contains((guide.X2,guide.Y2)),
                "Cover turn or explicit direct policy lost.");
            WoodlandFrames(game,guide);
            var baseline=history.Capture();
            var script=ScenarioFiles.Json(new
            {
                version=ScenarioScript.Version,tick=game.Tick,
                steps=new object[] {
                    new { order=new { action="March",unit=heavy,x=guide.X,y=guide.Y,x2=guide.X2,y2=guide.Y2,
                        flags=new[]{"Direct","Via"} } },
                    new { expect=new Dictionary<string,int>{{"view.Tick",game.Tick}} }
                }
            });
            var scripted=ScenarioScript.Run(script,baseline);
            Require(scripted.Input(scripted.InputCount-1).Order.Equals(guide),"Scenario script dropped the route anchor.");
            scripted.Verify();
            RejectSeat(()=>ScenarioScript.Assertions(script.Replace("Via","Cautious")),
                "conflicting direct and cautious route flags");
            var mixed=baseline.Fork(game.Tick);
            using(var replay=Scenario.Record(mixed,seed:seed))
            {
                var session=new RidgeArmyGesture.Session(mixed,0,ArmyEpoch);
                var frame=MarchGroup(1,1,new[]{scout,heavy},goal.X,goal.Y,heading:0,spacing:gap);
                var receipt=session.Receive(frame) ?? throw new InvalidOperationException("Mixed formation refused");
                Require(receipt.Complete && receipt.Plan.Route.Narrowed && receipt.Orders.Count==2 &&
                    receipt.Orders.All(o=>(o.Flags&OrderFlags.Via)!=0) &&
                    receipt.Orders.Select(o=>(o.X2,o.Y2)).Distinct().Count()==1 &&
                    receipt.Orders.Select(o=>(o.X,o.Y)).Distinct().Count()==2 &&
                    receipt.Outcomes.All(o=>o.Stage==RidgeOrderStage.Accepted),"Mixed turn or slots not retained.");
                Require(receipt.Orders.All(o=>mixed.KnowledgePath(o.Unit).Contains((o.X2,o.Y2))),
                    "The host discarded the planned common turn.");
                Until(mixed,600,()=>receipt.Orders.All(o=>At(Actor(mixed,0,o.Unit),(o.X,o.Y))),
                    "Mixed formation never reformed at its ordered slots");
                CapacityReplay(replay,mixed);
                Console.WriteLine($"PASS shared woodland turn and two distinct arrival slots at tick {mixed.Tick}");
            }
            var host=new DuelHost.Commands();
            Require(host.Decide(game,0,1,guide,out bool changed,out var result) && changed &&
                result.Stage==RidgeOrderStage.Accepted &&
                host.Decide(game,0,1,guide,out changed,out var retry) && !changed && retry.Equals(result) &&
                !host.Decide(game,1,1,guide,out _,out _) && !game.Apply(1,guide) &&
                Actor(game,0,heavy).Flags==OrderFlags.Direct,"Host duplicated, delegated or lost a turn.");
            var queued=new Directive(Maneuver.March,heavy,mouth.X,mouth.Y,
                flags:OrderFlags.Append|OrderFlags.Via|OrderFlags.Direct,x2:guide.X2,y2:guide.Y2);
            Require(host.Decide(game,0,2,queued,out changed,out var accepted) && changed &&
                accepted.Stage==RidgeOrderStage.Queued && Actor(game,0,heavy).Orders.Single().Equals(queued),
                "Queued turn lost its anchors.");
            var packet=SeatPacket(game.View(0));
            Require(DecodeSeat(packet).ReportedContact(heavy)!.Orders.Single().Equals(queued),
                "Private seat lost its queued turning point.");
            using(var bytes=new MemoryStream())
            {
                using var writer=new BinaryWriter(bytes);
                DirectiveCodec.Write(writer,queued);
                int at=packet.AsSpan().IndexOf(bytes.ToArray());
                Require(at>=0,"Missing queued turn in the seat packet");
                var malformed=packet.ToArray();
                Array.Clear(malformed,at+DirectiveCodec.Size-2*sizeof(int),2*sizeof(int));
                RejectSeat(()=>DecodeSeat(malformed),"queued turn without a waypoint");
            }
            var bad=new Directive(Maneuver.March,heavy,goal.X,goal.Y,flags:OrderFlags.Via,x2:narrow.X,y2:narrow.Y);
            Require(!game.Apply(0,bad) && Actor(game,0,heavy).Orders.Single().Equals(queued),
                "A rejected turn replaced the accepted route.");
            var restored=CapacityReplay(history,game);
            Require(Actor(restored,0,heavy).Orders.Single().Equals(queued),"Restore lost queued turn");
            Until(game,600,()=>At(Actor(game,0,heavy),goal),"Covered route never reached exit");
            Until(game,600,()=>At(Actor(game,0,heavy),mouth),"Queued turn never reformed");
            CapacityReplay(history,game);
            Console.WriteLine($"PASS exposed {route.ExposedMm}→{covered.ExposedMm} mm, large/scout root clearance, host, retry, refusal, queue and replay tick {game.Tick}");
        }

        // Two identical requests must produce the same preview and
        // initial paths until the obstruction is legally discovered.
        internal static void WoodlandDiscovery()
        {
            const int seed=905595137,seat=1;
            var config=CapacityRules(("weatherTicks",0),("sightPercent",50),("highSight",0),
                ("speedPercent",200),("Heavy.speedMm",1500),("Scout.sightMm",10000));
            var d=CapacityGame(config,false,RidgeMap.Generate(seed));
            using var log=Scenario.Record(d,seed:seed);
            CapacityStart(d);
            d.StageScaleDuel();
            var map=d.View(seat).Layout;
            int width=map.Scale.Wall(Hull.Heavy);
            int span=Math.Max(3000,map.Scale.Gap(Hull.Heavy,Hull.Scout));
            int reach=Math.Max(config.Sight(Hull.Heavy),config.Sight(Hull.Scout))+RidgeMap.ReliefPitch*2;
            (int X,int Y) start=default,end=default;
            RidgeSite screen=default;
            for(int y=RidgeLayout.MinY+12000;start==default && y<=RidgeLayout.MaxY-12000;y+=RidgeMap.ReliefPitch)
            for(int x=RidgeLayout.OriginX+30000;x<=RidgeLayout.OriginX+map.LandMargin;x+=RidgeMap.ReliefPitch)
            {
                var candidate=new RidgeSite(0,0,Hull.Depot,x,y);
                int left=x-candidate.HalfX-reach,right=x+candidate.HalfX+3*width;
                if(!map.Fits(candidate) ||
                    !RidgeConvoy.Clear(map,Hull.Heavy,left,y,right,y) ||
                    !RidgeConvoy.Clear(map,Hull.Scout,left,y+span,right,y+span)) continue;
                screen=candidate; start=(left,y); end=(right,y); break;
            }
            Require(start!=default,"No supported hidden-depot crossing");
            int heavy=d.StageScaleActor(seat,Hull.Heavy,start,hold:true);
            int scout=d.StageScaleActor(seat,Hull.Scout,(start.X,start.Y+span));
            var empty=log.Capture().Fork(d.Tick);
            using var clear=Scenario.Record(empty,seed:seed);
            int depot=d.StageScaleActor(0,Hull.Depot,(screen.X,screen.Y));
            var ids=new[]{heavy,scout};
            RidgeFormation.MarchReport Chart(Duel match)
            {
                var v=match.View(seat);
                return RidgeFormation.Chart(v,ids.Select(id=>v.ReportedContact(id)!).ToArray(),
                    end.X,end.Y,RidgeFormation.RouteChoice.Fastest);
            }
            var a=Chart(d); var b=Chart(empty);
            Require(a.Available && a.Path.SequenceEqual(b.Path) && a.Gaps.SequenceEqual(b.Gaps) && a.Hint==b.Hint &&
                SeatPacket(d.View(seat)).SequenceEqual(SeatPacket(empty.View(seat))) &&
                d.View(0).ReportedContact(depot)!=null,"Unseen occupancy changed the seat's march preview");
            var detoured=new HashSet<int>();
            d.RouteObserved+=(actor,signal)=>{ if(signal==RidgeRouteSignal.SiteInvalidated) detoured.Add(actor); };
            foreach(int id in ids)
            {
                var order=new Directive(Maneuver.March,id,end.X,end.Y+(id==heavy ? 0 : span),
                    flags:OrderFlags.Direct|OrderFlags.Via,x2:screen.X,y2:screen.Y);
                Require(d.Apply(seat,order) && empty.Apply(seat,order) &&
                    d.KnowledgePath(id).SequenceEqual(empty.KnowledgePath(id)) &&
                    d.KnowledgePath(id).Contains((screen.X,screen.Y)),
                    "A hidden depot changed a guided march");
            }
            Require(detoured.Count==0,"Formation replanned before sight");
            Until(d,600,()=>d.View(seat).ReportedContact(depot)!=null,"Formation never observed the depot");
            Require(detoured.SetEquals(ids) && ids.All(id=>!d.KnowledgePath(id).Contains((screen.X,screen.Y))) &&
                d.View(seat).Layout.Blocked(screen.X,screen.Y),"Discovery did not replace both obstructed paths");
            Until(d,1000,()=>At(Actor(d,seat,heavy),end) && At(Actor(d,seat,scout),(end.X,end.Y+span)),
                "Detour lost the formation's distinct exit slots");
            CapacityReplay(log,d);
            Console.WriteLine($"PASS hidden depot in seat {seat}, both replanned and reformed at tick {d.Tick}");
        }

        internal static void WoodlandAdmin()
        {
            const int seed=905595137;
            var game=CapacityGame(survey:RidgeMap.Generate(seed));
            using var log=Scenario.Record(game,seed:seed);
            CapacityStart(game);
            Require(!game.Apply(0,new Directive(Maneuver.Pause,1,flags:OrderFlags.Via,x2:1)) &&
                !game.Apply(0,new Directive(Maneuver.Pause,1,heading:1)) && !game.Paused &&
                game.Apply(0,new Directive(Maneuver.Pause,1)) && game.Paused &&
                !game.Apply(0,new Directive(Maneuver.Step,flags:OrderFlags.Direct)) && !game.StepPending &&
                game.Apply(0,new Directive(Maneuver.Step)) && game.StepPending,
                "Malformed administrative extension or legitimate pause/step rejected");
            game.Step();
            Require(game.Paused && !game.StepPending && game.Apply(0,new Directive(Maneuver.Pause)),
                "Legitimate resume failed after a single step.");
            CapacityReplay(log,game);
            Console.WriteLine("PASS invalid movement flags on administrative orders and legal solo pause, step and resume");
        }

        private static void WoodlandFrames(Duel game,Directive via)
        {
            using var data=new MemoryStream();
            using var writer=new BinaryWriter(data);
            using var reader=new BinaryReader(data);
            Directive Read(Directive d)
            {
                data.SetLength(0);
                DuelTransport.WriteCommand(writer,ArmyEpoch,1,d);
                data.Position=0;
                var frame=DuelTransport.ReadCommand(reader);
                Require(frame.Next==null && data.Position==DuelTransport.CommandBytes && frame.Order.Equals(d),
                    "Changed raw route bits or framing.");
                return frame.Order;
            }
            Require(DirectiveCodec.RidgeFrame(Read(via),false) && !DirectiveCodec.KnownFlags(via.Flags) && !DuelTransport.FormationMember(via),
                "Valid turn lost or packed as a second member.");
            foreach(var invalid in new[]
            {
                new Directive(Maneuver.March,via.Unit,via.X,via.Y,flags:OrderFlags.Via),
                new Directive(Maneuver.March,via.Unit,via.X,via.Y,x2:via.X2,y2:via.Y2),
                new Directive(Maneuver.March,via.Unit,via.X,via.Y,flags:OrderFlags.Via,x2:via.X,y2:via.Y),
                new Directive(Maneuver.March,via.Unit,via.X,via.Y,flags:OrderFlags.Via,x2:int.MaxValue),
                new Directive(Maneuver.March,via.Unit,via.X,via.Y,flags:OrderFlags.Via|OrderFlags.Exact,x2:via.X2,y2:via.Y2),
                new Directive(Maneuver.Attack,via.Unit,1,flags:OrderFlags.Via,x2:via.X2,y2:via.Y2)
            })
            {
                var raw=Read(invalid);
                Require(!DirectiveCodec.RidgeFrame(raw,false) && !game.Apply(0,raw) &&
                    new DuelHost.Commands().Decide(game,0,1,raw,out bool applied,out var refused) &&
                    !applied && refused.Stage==RidgeOrderStage.Refused,"Malformed woodland march admitted");
            }
            var first=new Directive(Maneuver.March,via.Unit,via.X,via.Y);
            var second=new Directive(Maneuver.March,via.Unit+1,via.X2,via.Y2);
            data.SetLength(0);
            DuelTransport.WritePair(writer,ArmyEpoch,1,first,second);
            data.Position=DuelTransport.CommandBytes-2*sizeof(int)-1;
            writer.Write((byte)OrderFlags.Via);
            data.Position=0;
            try { _=DuelTransport.ReadCommand(reader); }
            catch(InvalidDataException) { return; }
            throw new InvalidOperationException("Packed pair admitted a shared turn");
        }

        private static void FormationFrames()
        {
            var flags=OrderFlags.AttackMove|OrderFlags.Cautious;
            var a=new Directive(Maneuver.March,int.MaxValue,RidgeLayout.MinX,RidgeMap.LowestY,flags:flags);
            var b=new Directive(Maneuver.March,1,RidgeLayout.MaxX,RidgeLayout.MaxY,flags:flags);
            using var data=new MemoryStream();
            using var output=new BinaryWriter(data);
            DuelTransport.WritePair(output,ArmyEpoch,long.MaxValue-1,a,b);
            data.Position=0;
            using var input=new BinaryReader(data);
            var pair=DuelTransport.ReadCommand(input);
            Require(data.Length==DuelTransport.CommandBytes && data.Position==data.Length &&
                pair.Epoch==ArmyEpoch && pair.Sequence==long.MaxValue-1 && pair.Order.Equals(a) &&
                pair.Next?.Equals(b)==true,"Paired command lost member bits or order");
            void Reject(byte[] bytes)
            {
                using var reader=new BinaryReader(new MemoryStream(bytes,false));
                try { _=DuelTransport.ReadCommand(reader); }
                catch(Exception ex) when(ex is InvalidDataException or EndOfStreamException) { return; }
                throw new InvalidOperationException("Malformed pair accepted");
            }
            var original=data.ToArray();
            Reject(original[..^1]);
            var bad=(byte[])original.Clone();
            BitConverter.GetBytes(long.MaxValue).CopyTo(bad,sizeof(int));
            Reject(bad);
            foreach (var invalid in new[]{a,new Directive(Maneuver.Stop,1),
                new Directive(Maneuver.March,1,heading:1,flags:flags),
                new Directive(Maneuver.March,1,flags:flags|OrderFlags.Exact),
                new Directive(Maneuver.March,1,flags:flags|OrderFlags.Append),
                new Directive(Maneuver.March,1,flags:OrderFlags.Direct),
                new Directive(Maneuver.March,1,flags:flags,x2:42)})
            {
                var queue=new DuelOrders();
                Require(queue.EnqueueFormation(new[]{a,invalid},out long seq)==0 && seq==0 &&
                    queue.Count==0 && queue.Submitted==0,"Malformed formation reached the queue");
            }
            var pending=new DuelOrders();
            Require(pending.EnqueueFormation(new[]{a,b,a},out _)==0 && pending.Submitted==0,
                "Duplicate member across frames entered a formation");
            for(int i=1;i<RidgeCapacity.Wire.Orders;i++) pending.Enqueue(new Directive(Maneuver.Stop,1));
            Require(pending.EnqueueFormation(new[]{a,b},out long first)==1 && first==RidgeCapacity.Wire.Orders &&
                !pending.Fits(1),"Last slot dropped or overbooked");
            for(int i=1;i<RidgeCapacity.Wire.Orders;i++) _=pending.Dequeue();
            data.SetLength(0);
            pending.WriteNext(output,ArmyEpoch);
            data.Position=0;
            var single=DuelTransport.ReadCommand(input);
            Require(single.Next==null && single.Order.Equals(a) && single.Sequence==first &&
                pending.Count==0 && !pending.Retry(first+1) && pending.Retry(first),
                "Unsent suffix acquired an acknowledgement or retry slot");
            Console.WriteLine($"PASS {NetworkChecks.WireLabel} pair limits, flags, truncation, one-slot admission and unsent suffix");
        }

        private static void ArmyFrames()
        {
            bool Refused(Action test)
            {
                try { test(); }
                catch (InvalidDataException) { return true; }
                catch (ArgumentException) { return true; }
                catch (EndOfStreamException) { return true; }
                return false;
            }
            int limit=RidgeArmyGesture.MaximumMembers;
            Require(limit==RidgeCapacity.Walkers && Refused(()=>RidgeArmyGesture.FrameLength(-1)) &&
                Refused(()=>RidgeArmyGesture.FrameLength(limit+1)) &&
                Refused(()=>MarchGroup(1,1,Enumerable.Range(1,limit+1).ToArray(),0,0)) &&
                Refused(()=>MarchGroup(1,1,new[]{1,1},0,0)) &&
                Refused(()=>MarchGroup(1,1,new[]{1},0,0,flags:OrderFlags.Exact)),
                "Army membership ceiling, duplicate or exact order validation drifted");
            // The 33 + 4N byte journal used to wrap between these two
            // counts. Exercise both when admitted, and every profile's last slot.
            foreach (int count in new[]{16_375,16_376,limit}.Where(n=>n<=limit).Distinct())
            {
                var ids=Enumerable.Range(1,count).ToArray();
                var frame=MarchGroup(1,1,ids,0,0);
                Require(RidgeArmyGesture.TryDecode(frame,out var parsed) && parsed!=null &&
                    parsed.Members.SequenceEqual(ids) && frame.Length==RidgeArmyGesture.FrameLength(count) &&
                    !RidgeArmyGesture.TryDecode(frame.Append((byte)0).ToArray(),out _) &&
                    !RidgeArmyGesture.TryDecode(frame.Take(frame.Length-1).ToArray(),out _),
                    "Incorrect, truncated or oversized army frame");
                using var bytes=new MemoryStream();
                using var writer=new BinaryWriter(bytes);
                using var reader=new BinaryReader(bytes);
                var invalid=(byte[])frame.Clone();
                void ReplaceInt(byte[] data,int offset,int value)
                {
                    using var stream=new MemoryStream(data);
                    stream.Position=offset;
                    using var edit=new BinaryWriter(stream);
                    edit.Write(value);
                }
                int at=RidgeArmyGesture.FrameLength(0)-sizeof(int);
                ReplaceInt(invalid,at,-1);
                Require(!RidgeArmyGesture.TryDecode(invalid,out _),"Negative membership accepted");
                ReplaceInt(invalid,at,limit+1);
                Require(Refused(()=>RidgeArmyGesture.WriteJournal(writer,1,invalid)) &&
                    bytes.Length==0,"Oversize journal record partially written");
                ReplaceInt(invalid,at,count);
                ReplaceInt(invalid,0,ArmyEpoch);
                Require(!RidgeArmyGesture.TryDecode(invalid,out _),"Unversioned army frame accepted");
                RidgeArmyGesture.WriteJournal(writer,1,frame);
                bytes.Position=0;
                var entry=RidgeArmyGesture.ReadJournal(reader);
                Require(entry.Tick==1 && entry.Frame.SequenceEqual(frame) && bytes.Position==bytes.Length,
                    "Army journal changed membership or lost framing");
                var damaged=bytes.ToArray();
                ReplaceInt(damaged,2*sizeof(int),int.MaxValue);
                using var bad=new BinaryReader(new MemoryStream(damaged));
                Require(Refused(()=>RidgeArmyGesture.ReadJournal(bad)) &&
                    bad.BaseStream.Position==3*sizeof(int),"Unbounded army journal read");
                ReplaceInt(damaged,0,1);
                bad.BaseStream.Position=0;
                Require(Refused(()=>RidgeArmyGesture.ReadJournal(bad)) &&
                    bad.BaseStream.Position==sizeof(int),"Unversioned journal accepted");
                bytes.SetLength(bytes.Length-1);
                bytes.Position=0;
                Require(Refused(()=>RidgeArmyGesture.ReadJournal(reader)),"Truncated journal replayed");
                Console.WriteLine($"PASS checked army framing, {count} members, {frame.Length} bytes");
            }
        }

        private static void ArmyReceipts(DuelOrders queue,RidgeArmyGesture.Receipt receipt,DuelView report)
        {
            Require(queue.Fits(receipt.Count),"Receipt window exhausted");
            var batch=new (long Sequence,RidgeOrderResult Result)[receipt.Count];
            for (int i=0;i<batch.Length;i++)
            {
                var outcome=receipt.Outcomes[i];
                long number=queue.Enqueue(new Directive(Maneuver.March,outcome.Unit));
                Require(number==receipt.FirstSequence+i && queue.Dequeue().Sequence==number,"Sequence gap");
                batch[i]=(number,outcome);
            }
            queue.Publish(batch,report);
            queue.Publish(batch,report);
            foreach (var entry in batch)
                Require(queue.TryRead(out var item) && item.Sequence==entry.Sequence && item.Result.Equals(entry.Result),
                    "Missing, reordered or mismatched army decision");
            Require(!queue.TryRead(out _),"A duplicate decision escaped the retry filter");
        }

        private static void ArmySessions(Duel game,int[] ids,int x,int y)
        {
            using var history=Scenario.Record(game,seed:68231);
            var session=new RidgeArmyGesture.Session(game,0,ArmyEpoch,retryWindow:DuelOrders.Window);
            byte[] Frame(int group,int revision,int[]? members=null,int spacing=RidgeFormation.DefaultPitch) =>
                RidgeArmyGesture.Encode(session.Epoch,session.Through+1,group,revision,
                    members ?? Array.Empty<int>(),x,y,spacing:spacing);
            // Record host boundaries separately. A compact payload alone
            // cannot tell a resume from a retry or establish a fresh epoch.
            var recovered=history.Capture().Fork(game.Tick);
            var script=new List<(int Tick,Action<RidgeArmyGesture.Session> Replay)>();
            RidgeArmyGesture.Receipt? Track(Func<RidgeArmyGesture.Session,RidgeArmyGesture.Receipt?> operation)
            {
                var reply=operation(session);
                var decisions=reply?.Outcomes.ToArray();
                long through=session.Through;
                script.Add((game.Tick,target=>
                {
                    var again=operation(target);
                    Require(target.Through==through && (decisions==null ? again==null :
                        again!=null && again.Outcomes.SequenceEqual(decisions)),"Recovery changed a decision prefix");
                }));
                return reply;
            }
            RidgeArmyGesture.Receipt? Receive(byte[] frame,int budget=RidgeCapacity.Walkers) =>
                Track(s=>s.Receive(frame,budget));
            bool Reset(int epoch,long through=0)
            {
                bool accepted=session.Resync(epoch,through);
                script.Add((game.Tick,s=>Require(s.Resync(epoch,through)==accepted,"Epoch boundary drift")));
                return accepted;
            }
            var first=Frame(1,1,ids);
            var split=Receive(first,2) ?? throw new InvalidOperationException("Missing partial receipt");
            int inputs=history.InputCount;
            Require(!split.Complete && session.Through==2 && split.Outcomes.Count==2 &&
                Receive(first)==split && Receive(Frame(2,1,ids))==null &&
                !Reset(ArmyEpoch+1) && history.InputCount==inputs,"Retry or reconnect advanced a partial gesture");
            game.Step();
            Require(Track(s=>s.Continue())==split && split.Complete && session.Through==ids.Length &&
                split.Outcomes.Select(o=>o.Unit).SequenceEqual(ids.OrderBy(id=>id)) &&
                split.Outcomes[0].Tick+1==split.Outcomes[2].Tick,"Lost frozen prefix on continuation");
            var other=Frame(2,1,ids.Skip(1).ToArray());
            var cut=Receive(other,1) ?? throw new InvalidOperationException("Interrupted receipt");
            int sent=history.InputCount;
            Require(Track(s=>s.Interrupt())==cut && cut.Complete && cut.Orders.Count==1 &&
                cut.Outcomes.Skip(1).All(o=>o.Stage==RidgeOrderStage.Refused) &&
                Receive(other)==cut && history.InputCount==sent,"Interrupted suffix applied or lost");
            var reduced=ids.Take(2).ToArray();
            Require(Receive(Frame(1,2,reduced))?.Count==2 && Receive(Frame(1,1))==null &&
                Receive(Frame(2,1))?.Count==ids.Length-1 &&
                Receive(Frame(1,2))?.Outcomes.Select(o=>o.Unit).SequenceEqual(reduced)==true,
                "Overlapping groups lost independent revisions");
            Require(Reset(ArmyEpoch+1) && session.Through==0 && Receive(first)==null &&
                Receive(Frame(1,1))==null && Receive(Frame(2,1))==null,
                "Reconnection reused an old epoch or cached group");
            var blocked=RidgeArmyGesture.Encode(session.Epoch,1,1,1,ids,RidgeLayout.MinX,RidgeMap.LowestY);
            var narrow=Receive(blocked) ?? throw new InvalidOperationException("Fresh full resync");
            Require(narrow.Plan.Unassigned.Count==ids.Length && narrow.Orders.Count==0 &&
                narrow.Outcomes.Where(o=>o.Reason==RidgeReason.Position).Select(o=>o.Unit)
                    .SequenceEqual(narrow.Plan.Unassigned),"Unassigned IDs did not receive position failures");
            ArmyReceipts(new DuelOrders(),narrow,game.View(0));
            var stale=Frame(1,1);
            Require(Receive(stale)!=null,"New epoch lost member cache");
            var obsolete=Enumerable.Range(1_000_000,RidgeArmyGesture.MaximumMembers).ToArray();
            var large=Frame(3,1,obsolete);
            var pending=Receive(large,RidgeCapacity.Mobile) ?? throw new InvalidOperationException("Missing unavailable group");
            Require(!pending.Complete && Receive(large)==pending && pending.Outcomes.Count==RidgeCapacity.Mobile &&
                Track(s=>s.Interrupt())==pending && pending.Complete && pending.Orders.Count==0 &&
                pending.Outcomes.Select(o=>o.Unit).SequenceEqual(obsolete) && Receive(large)==pending,
                "Full-roster retry lost the prefix or interrupted suffix");
            while (session.Through<=DuelOrders.Window+ids.Length)
                Require(Receive(Frame(3,1))!=null,"Lost retry window progress");
            Require(Receive(stale)==null && Reset(ArmyEpoch+2,long.MaxValue-1) &&
                Receive(Frame(1,1,reduced))==null,"Expired replay or sequence overflow");
            using var check=Scenario.Record(recovered,seed:68231);
            var replay=new RidgeArmyGesture.Session(recovered,0,ArmyEpoch,retryWindow:DuelOrders.Window);
            foreach (var entry in script)
            {
                Advance(recovered,entry.Tick-recovered.Tick);
                entry.Replay(replay);
            }
            Require(recovered.SaveState().SequenceEqual(game.SaveState()) &&
                history.Capture().Encode().SequenceEqual(check.Capture().Encode()),"Recovery changed RCM or game state");
            CapacityReplay(history,game);
            Console.WriteLine("PASS independent groups, partial continuation, interrupted suffix, reductions, resync and retry expiry");
        }

        private static int[] ArmyLine(Duel game,int count)
        {
            using var edit=new Scenario.Edit(game);
            game.StageScaleDuel();
            var map=game.View(0).Layout;
            int gap=Math.Max(1950,map.Scale.Gap(Hull.Worker,Hull.Worker));
            for (int y=map.Bottom-18000;y>map.Top+10000;y-=8000)
            for (int x=RidgeLayout.OriginX-map.Margin+13000;x<RidgeLayout.OriginX-55000;x+=8000)
            {
                if (!Enumerable.Range(0,(count+7)/8).All(i=>RidgeConvoy.Clear(map,Hull.Worker,
                    x-7000,y+i*gap,x+7*gap+7000,y+i*gap))) continue;
                return Enumerable.Range(0,count).Select(i=>game.StageScaleActor(0,Hull.Worker,
                    (x+i%8*gap,y+i/8*gap))).ToArray();
            }
            throw new InvalidOperationException("No legal staged formation");
        }

        private static void ArmyOrders(int count)
        {
            bool staged=count>0;
            var opening=CapacityGame(solo:false);
            using var setup=Scenario.Record(opening,seed:68231);
            CapacityStart(opening);
            var ids=staged ? ArmyLine(opening,count) :
                opening.View(0).Units.Where(c=>c.Seat==0 && c.Kind==Hull.Worker).Select(c=>c.Id).ToArray();
            Require(ids.Length>=3,"Expected selectable crews");
            var start=setup.Capture();
            var game=start.Fork(opening.Tick);
            var ordinary=start.Fork(opening.Tick);
            // The same candidate ID is missing on one branch, alive under
            // enemy fog on the other. Neither case may reveal its owner.
            var rivalMap=opening.View(1).Layout;
            var point=Enumerable.Range(0,50).Select(i=>(X:RidgeLayout.OriginX+53000+i*2000,Y:6000))
                .First(p=>RidgeConvoy.Fits(rivalMap,Hull.Worker,p.X,p.Y));
            int hidden=opening.StageScaleActor(1,Hull.Worker,point);
            Require(opening.View(1).Units.Any(c=>c.Id==hidden) &&
                !game.View(1).Units.Any(c=>c.Id==hidden) &&
                SeatPacket(opening.View(0)).SequenceEqual(SeatPacket(game.View(0))),"Blind counterpart differs");
            using var history=Scenario.Record(game,seed:68231);
            using var direct=Scenario.Record(ordinary,seed:68231);
            var session=new RidgeArmyGesture.Session(game,0,ArmyEpoch,retryWindow:DuelOrders.Window);
            var blind=new RidgeArmyGesture.Session(opening,0,ArmyEpoch);
            var loopback=new DuelOrders();
            var before=game.View(0);
            int unavailable=Own(game,0,Hull.Base).Id;
            var origin=before.Units.Where(c=>ids.Contains(c.Id)).ToArray();
            int mx=(int)origin.Average(c=>c.X),my=(int)origin.Average(c=>c.Y);
            var aims=Enumerable.Range(0,31*31).Select(i=>(X:mx+(i%31-15)*2000,Y:my+(i/31-15)*2000))
                .OrderBy(p=>(long)(p.X-mx)*(p.X-mx)+(long)(p.Y-my)*(p.Y-my))
                .Where(p=>Math.Abs(p.X-mx)+Math.Abs(p.Y-my)>=6000 &&
                    !before.Layout.Blocked(p.X,p.Y) && RidgeConvoy.Fits(before.Layout,Hull.Worker,p.X,p.Y))
                .Take(3).ToArray();
            Require(aims.Length==3,"Need three land targets");
            var a=aims[0]; var b=aims[1]; var c=aims[2];
            int[] reduced=ids.Skip(1).Append(hidden).Append(unavailable).ToArray();
            var packets=new[]{
                MarchGroup(1,1,ids,a.X,a.Y),
                MarchGroup(1+ids.Length,1,Array.Empty<int>(),b.X,b.Y,2700,3000,2,OrderFlags.Direct|OrderFlags.Append),
                MarchGroup(1+2*ids.Length,2,reduced,c.X,c.Y)
            };
            Require(packets[0].SequenceEqual(MarchGroup(1,1,ids.Reverse().ToArray(),a.X,a.Y)),
                "Membership enumeration changed bytes");
            using var journal=new MemoryStream();
            using var save=new BinaryWriter(journal);
            long wire=0,work=0,pairs=0,growth=0;
            int repairs=0,tick=game.Tick,movement=-1;
            for (int n=0;n<packets.Length;n++)
            {
                byte[] frame=packets[n];
                long startBytes=history.CapturedBytes;
                var receipt=session.Receive(frame) ?? throw new InvalidOperationException("Gesture refused");
                var other=blind.Receive(frame);
                Require(other!=null && other.Orders.SequenceEqual(receipt.Orders) &&
                    other.Outcomes.SequenceEqual(receipt.Outcomes),"Hidden actor changed assignment or result");
                Require(receipt.Outcomes.All(o=>o.Tick==game.Tick) && receipt.Outcomes.Any(o=>o.Stage!=RidgeOrderStage.Refused),
                    $"No same-tick acceptance at command {n+1}, orders {receipt.Orders.Count}, reasons " +
                    string.Join(',',receipt.Outcomes.Select(o=>o.Reason).Distinct()));
                if (n==1) Require(receipt.Orders.All(d=>d.Heading==2700 && (d.Flags&OrderFlags.Append)!=0) &&
                    receipt.Outcomes.Any(o=>o.Stage==RidgeOrderStage.Queued),"Reversal dropped facing or queued intent");
                if (n==2) Require(receipt.Orders.All(d=>d.Unit!=ids[0] && d.Unit!=hidden && d.Unit!=unavailable) &&
                    receipt.Outcomes.Count(o=>o.Reason==RidgeReason.Unavailable && (o.Unit==hidden || o.Unit==unavailable))==2,
                    "Removed or unavailable member received an order");
                Require(receipt.Complete && receipt.Count==(n==2 ? reduced.Length : ids.Length) &&
                    receipt.Outcomes.Select(o=>o.Unit).SequenceEqual((n==2 ? reduced : ids).OrderBy(id=>id)),
                    "Receipt sequence no longer follows the complete membership");
                ArmyReceipts(loopback,receipt,game.View(0));
                var state=game.SaveState();
                int inputs=history.InputCount;
                Require(session.Receive(frame)==receipt && session.Receive(frame.SkipLast(1).ToArray())==null &&
                    (n==0 ? session.Receive(packets[2])==null : session.Receive(packets[0])?.FirstSequence==1),
                    "Duplicate, old, future or short sequence");
                if (n==0)
                {
                    if (count==RidgeFormation.RegionalMinimum)
                    {
                        var slots=receipt.Orders.Select(d=>new Directive(Maneuver.March,d.Unit,d.X,d.Y,flags:d.Flags))
                            .Reverse().ToArray();
                        Require(slots.Length==count,"Live formation requires a full control");
                        NetworkChecks.FormationConnection(start.Fork(tick),start.Fork(tick),slots,hidden);
                        foreach (bool malformed in new[]{true,false})
                            NetworkChecks.FormationBudget(start.Fork(tick),slots[0],slots[1],malformed);
                    }
                    var stale=MarchGroup(1+ids.Length,1,reduced,b.X,b.Y);
                    var duplicate=MarchGroup(1+ids.Length,2,new[]{ids[0],ids[1]},b.X,b.Y);
                    Buffer.BlockCopy(duplicate,duplicate.Length-8,duplicate,duplicate.Length-4,4);
                    var wrongEpoch=RidgeArmyGesture.Encode(ArmyEpoch+1,1+ids.Length,1,1,Array.Empty<int>(),
                        b.X,b.Y,2700,3000,2,OrderFlags.Direct|OrderFlags.Append);
                    Require(session.Receive(stale)==null && session.Receive(duplicate)==null &&
                        session.Receive(wrongEpoch)==null &&
                        session.Receive(MarchGroup(1,1,ids,b.X,b.Y))==null,
                        "Changed membership, retry bytes or stale connection accepted");
                }
                Require(inputs==history.InputCount && state.SequenceEqual(game.SaveState()),"Retry mutated history or match");
                growth=checked(growth+history.CapturedBytes-startBytes);
                work+=receipt.Plan.Probes; pairs+=receipt.Plan.Comparisons; repairs+=receipt.Plan.Displaced.Count;
                // A coalesced socket write contains the same epoch, sequence
                // and extended directive for every actor, with no delimiter.
                using var burst=new MemoryStream();
                using var writer=new BinaryWriter(burst);
                foreach (var order in receipt.Orders)
                {
                    DuelTransport.WriteCommand(writer,ArmyEpoch,
                        direct.InputCount+burst.Position/DuelTransport.CommandBytes+1,order);
                }
                Require(burst.Length==receipt.Orders.Count*DuelTransport.CommandBytes,"Batch changed payload size");
                burst.Position=0;
                using var decoder=new BinaryReader(burst);
                foreach (var order in receipt.Orders)
                {
                    var received=DuelTransport.ReadCommand(decoder);
                    Require(received.Epoch==ArmyEpoch && received.Sequence==direct.InputCount+1 &&
                        received.Order.Equals(order),"Ordinary frame lost order or sequence");
                    ordinary.Apply(0,received.Order);
                }
                wire+=burst.Length;
                Require(state.SequenceEqual(ordinary.SaveState()),"Direct operations diverged");
                RidgeArmyGesture.WriteJournal(save,game.Tick,frame);
                game.Step(); ordinary.Step(); opening.Step();
                if (movement<0 && game.View(0).Units.Any(m=>origin.Any(p=>p.Id==m.Id && (p.X!=m.X || p.Y!=m.Y))))
                    movement=game.Tick-tick;
            }
            Require(movement>0 && (!staged || repairs>0) && game.SaveState().SequenceEqual(ordinary.SaveState()),
                $"No progress, displacement or direct parity for {ids.Length} members, movement {movement}, repairs {repairs}");
            var recovered=start.Fork(tick);
            using var recovery=Scenario.Record(recovered,seed:68231);
            var retry=new RidgeArmyGesture.Session(recovered,0,ArmyEpoch);
            journal.Position=0;
            using var reader=new BinaryReader(journal);
            while (journal.Position<journal.Length)
            {
                var (at,command)=RidgeArmyGesture.ReadJournal(reader);
                Advance(recovered,at-recovered.Tick);
                Require(recovered.Tick==at && retry.Receive(command)!=null,"Compact replay lost a gesture");
            }
            Advance(recovered,game.Tick-recovered.Tick);
            var encoded=history.Capture().Encode();
            var replay=RecordedMatch.Read(encoded);
            replay.Verify();
            Require(encoded.SequenceEqual(direct.Capture().Encode()) && encoded.SequenceEqual(recovery.Capture().Encode()) &&
                game.SaveState().SequenceEqual(recovered.SaveState()) && game.SaveState().SequenceEqual(replay.Fork(game.Tick).SaveState()),
                "Compact replay changed operations, RCM bytes or restored state");
            // Once expanded, a member still accepts its own replacement.
            var split=replay.Fork(game.Tick);
            using var individual=Scenario.Record(split,seed:68231);
            var peer=Actor(split,0,ids[1]);
            Require(split.Apply(0,new Directive(Maneuver.Stop,ids[0])) &&
                Actor(split,0,ids[0]).Orders.Length==0,"Individual stop refused after formation");
            var unchanged=Actor(split,0,ids[1]);
            Require(peer.State==unchanged.State && peer.TargetX==unchanged.TargetX && peer.TargetY==unchanged.TargetY &&
                peer.Orders.SequenceEqual(unchanged.Orders),"Individual stop disturbed another member");
            Require((long)history.InputCount*(RecordedMatch.InputBytes+DirectiveCodec.Size)==growth &&
                (long)history.InputCount*DuelTransport.CommandBytes==wire,"Input or wire accounting drift");
            if (!staged) ArmySessions(start.Fork(tick),ids,a.X,a.Y);
            Console.WriteLine($"PASS army commands staged={staged} members={ids.Length} inputs={history.InputCount} "+
                $"individualBytes={wire} coalescedBytes={wire} gestureBytes={string.Join(',',packets.Select(p=>p.Length))} "+
                $"inputGrowth={growth} archiveBytes={encoded.Length} journalBytes={journal.Length} probes={work} pairs={pairs} displaced={repairs} "+
                $"acceptTicks=0 firstMotionTicks={movement} restored={replay.FinalFingerprint}");
        }
    }
}
