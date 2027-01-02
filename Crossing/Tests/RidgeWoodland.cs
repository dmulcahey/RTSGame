#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using static Crossing.RidgeLayout;
namespace Crossing
{
    public sealed partial class Duel
    {
        // Private staged rules controls use one real edge for all offsets
        // in a group. A surveyed stand can be above a cut, beside another
        // stand or at the limit of the map. Seek a free flank on that bank.
        // Scouts probing the innermost fringe must stand outside the
        // closed collision wall. Leave the long and exact edge probes alone.
        private int ScreenDistance(Hull kind,int dx) =>
            kind==Hull.Scout ? Math.Max(dx,Scale.Wall(kind)+1) : dx;

        internal readonly struct WoodlandFace
        {
            internal readonly int Id;
            private readonly int x,y,normal,tangent;
            private readonly bool alongY;

            internal WoodlandFace(int id,int x,int y,int normal,int tangent,bool alongY)
            {
                Id=id;
                this.x=x;
                this.y=y;
                this.normal=normal;
                this.tangent=tangent;
                this.alongY=alongY;
            }

            internal (int X,int Y) Bearing(int outwards,int along) => alongY
                ? (along*tangent,outwards*normal)
                : (outwards*normal,along*tangent);

            internal (int X,int Y) At(int outwards,int along=0)
            {
                var direction=Bearing(outwards,along);
                return (x+direction.X,y+direction.Y);
            }
        }

        internal WoodlandFace ScreenFace(int bank,Func<WoodlandFace,bool>? supports=null,Func<string>? details=null)
        {
            var map=CurrentPassages;
            int outward=bank==0 ? -1 : 1;
            int edge=Config.EdgeDepth,scan=Config.ScanRadius;
            int faces=0,open=0,admitted=0;
            // Rigid rotations and reflections keep every bearing and range
            // on one real flank without moving the test to another map.
            for(int reverse=1;reverse>=-1;reverse-=2)
            for(int axis=0;axis<2;axis++)
            for(int flank=0;flank<2;flank++)
            for(int i=0;i<map.CoverCount;i++)
            {
                int id=bank*RidgeFeature.PerBank+i;
                if(!HasFeature(id) || FeatureHealth(id)<=0)continue;
                var body=map.Cover(bank,i);
                int side=flank==0 ? outward : -outward;
                bool alongY=axis!=0;
                int span=alongY ? body.Width : body.Depth;
                const int stride=RidgeMap.ReliefPitch/8;
                for(int step=0;step<=2*(span/stride);step++)
                {
                    int offset=((step+1)/2)*(step%2==0 ? -stride : stride);
                    int x=body.X+(alongY ? offset : side*body.Width);
                    int y=body.Y+(alongY ? side*body.Depth : offset);
                    var face=new WoodlandFace(id,x,y,side,reverse,alongY);
                    var probe=face.At(edge);
                    var eye=face.At(scan);
                    // Choose one physical edge before placing any actor.
                    // The signal pair and the two armour bearings must fit
                    // the same opening as the long and close sight controls.
                    bool Fits(Hull kind,int dx,int dy=0)
                    {
                        var site=face.At(ScreenDistance(kind,dx),dy);
                        return RidgeConvoy.Fits(map,kind,site.X,site.Y);
                    }
                    faces++;
                    if(!Fits(Hull.Scout,edge)) continue;
                    open++;
                    if(supports!=null)
                    {
                        if(!supports(face)) continue;
                    }
                    else if(!Fits(Hull.Scout,scan) ||
                        !Fits(Hull.Scout,edge+Config.CloseDetect) ||
                        !Fits(Hull.Scout,1000) || !Fits(Hull.Scout,1000,3000) ||
                        !Fits(Hull.Scout,5300) || !Fits(Hull.Patrol,8200) || !Fits(Hull.Scout,13500) ||
                        !Fits(Hull.Heavy,1900) || !Fits(Hull.Patrol,300,9000) ||
                        !Fits(Hull.Patrol,3500,9000) || !map.FireLine(probe.X,probe.Y,eye.X,eye.Y) ||
                        Participants.Paired && !ScreenShots(map,bank,face)) continue;
                    admitted++;
                    if(map.WoodedEdge(edge,probe.X,probe.Y,key=>FeatureHealth(key)>0)!=id)continue;
                    return face;
                }
            }
            throw new InvalidOperationException($"No woodland firing lane on {map.Code} bank {bank}. " +
                $"Faces {faces}, open default fringe {open}, admitted before default edge check {admitted}. {details?.Invoke()}");
        }
        // A scout's ray along the normal says nothing about either
        // diagonal shot. Use the actual slopes and Guard mount before
        // staging. Launch, impact and damage remain live assertions.
        private bool ScreenShots(RidgeMap map,int bank,WoodlandFace face)
        {
            var target=face.At(1900);
            var near=face.At(300,9000);
            var flank=face.At(3500,9000);
            var lip=RidgeFeature.Point(map,face.Id,near.X,near.Y);
            if(!map.FireLine(near.X,near.Y,lip.X,lip.Y) ||
                map.WoodedEdge(Config.EdgeDepth,near.X,near.Y,key=>FeatureHealth(key)>0)==face.Id ||
                !RidgeMountGeometry.TryPatrol(Scale,sides[1-bank],out var mount)) return false;
            bool Clear((int X,int Y) gun)
            {
                if(!map.FireLine(gun.X,gun.Y,target.X,target.Y)) return false;
                bool Aimed(Hull kind)
                {
                    var line=new RidgeFlightSweep.Segment(gun.X,gun.Y,map.SupportGrade(gun.X,gun.Y),
                        target.X,target.Y,map.SupportGrade(target.X,target.Y)+Scale.For(sides[bank],kind).Height/2);
                    return mount.TryAim(line,bank==0 ? -1 : 1,0,out var bore) &&
                        RidgeFlightSweep.Terrain(bore,map,out _)==RidgeFlightSweep.TerrainResult.Clear;
                }
                return Aimed(Hull.Worker) && Aimed(Hull.Heavy);
            }
            return Clear(near) && Clear(flank);
        }

        // Deliberately corrupt a detached copy. A checkpoint cannot
        // resurrect a destroyed crown or disclose an unwitnessed loss.
        internal byte[] InvalidCrownState(int seat,int id,bool disclose)
        {
            var copy=RestoreState(SaveState(),Scale);
            ulong bit=1UL<<id;
            if(disclose)
            {
                // The checkpoint stores observed terrain with authoritative
                // deposit identity. TravelFor is the filtered query layer.
                var report=copy.HostRoute(seat);
                copy.reports[seat]=report.WithClearings(report.ClearedMask|bit);
            }
            else
            {
                var map=copy.CurrentPassages;
                copy.physicalSpans=map.WithClearings(map.ClearedMask&~bit);
            }
            return copy.SaveState();
        }

        internal int AtScreen(int bank,int owner,Hull kind,int dx,int dy,bool relay=false,WoodlandFace? lane=null)
        {
            var __semanticPoint = Scenario.SemanticSetup.Before(this);
            var __semanticResult = AtScreenSemanticCore(bank, owner, kind, dx, dy, relay, lane);
            if (__semanticPoint != null)
                Scenario.SemanticSetup.RecordGenerated(__semanticPoint, this, (tick, cursor, sha) =>
                    new Scenario.AtScreenPreparation(tick, cursor, sha, bank, owner, kind, dx, dy, relay, Scenario.PreparationWoodlandFace.From(lane), __semanticResult));
            return __semanticResult;
        }

        private int AtScreenSemanticCore(int bank,int owner,Hull kind,int dx,int dy,bool relay=false,WoodlandFace? lane=null)
        {
            (int x,int y) Site()
            {
                if(!relay)
                {
                    var face=lane??ScreenFace(bank);
                    return face.At(ScreenDistance(kind,dx),dy);
                }
                if(TryRelayPosition(bank,owner,kind,(long)dx*dx+(long)dy*dy,out var point)) return point;
                throw new InvalidOperationException($"No clear {kind} approach to relay on {layout.Code} bank {bank} offset={dx},{dy}.");
            }
            var (x,y)=Site();
            var probe=new Unit(0,owner,kind,x,y,sides[owner]);
            if(!RidgeOpen(probe,x,y))
                throw new InvalidOperationException($"No {kind} room at {x},{y} on {layout.Code} bank {bank} offset={dx},{dy} relay={relay}.");
            using var edit=new Scenario.Edit(this);
            var u=RidgeAdd(owner,kind,(x,y));
            if(RidgeStanding.Armed(kind)) u.Fire=FirePolicy.Hold;
            return u.Id;
        }

        internal int RelayTestRadius(int bank,int owner,Hull kind,int preferred)
        {
            int stride=RidgeMap.ReliefPitch/8;
            int maximum=Math.Min(Config.RelaySight,Math.Min(Config.Sight(kind),Config.Reach(kind)));
            // Retain the original ring when it fits. A surveyed relay can
            // face a different approach, so test other exact rings within
            // the same live weapon and observation envelope.
            for(int shift=0; shift<=maximum; shift+=stride)
            {
                int farther=preferred+shift,closer=preferred-shift;
                if(farther<=maximum && TryRelayPosition(bank,owner,kind,(long)farther*farther,out _))
                    return farther;
                if(shift>0 && closer>0 && closer<=maximum && TryRelayPosition(bank,owner,kind,(long)closer*closer,out _))
                    return closer;
            }
            throw new InvalidOperationException($"No isolated relay ring for {kind} on {layout.Code} bank {bank}.");
        }

        private bool TryRelayPosition(int bank,int owner,Hull kind,long squared,out (int X,int Y) position)
        {
            int node=layout.ServiceId(homePads[bank]);
            var p=layout.ServicePoint(node);
            var sensor=ServiceSensor(bank,false) ?? throw new InvalidOperationException("No live relay sensor.");
            var map=CurrentPassages;
            for(int along=0;(long)along*along<=squared;along++)
            {
                long across=squared-(long)along*along;
                int outward=(int)Math.Sqrt(across);
                if((long)outward*outward!=across) continue;
                for(int direction=1;direction>=-1;direction-=2)
                for(int side=1;side>=-1;side-=2)
                {
                    if(along==0 && side<0 || outward==0 && direction<0) break;
                    var point=(X:p.X+direction*outward,Y:p.Y+side*along);
                    var gun=TacticalProbeActor(owner,kind,point);
                    var cover=map.Overhead(point.X,point.Y);
                    // Natural canopy is lawful when the actual relay can
                    // observe through it. The battery must see and reach
                    // the relay, and nothing else may retain the target.
                    if(!RidgeOpen(gun,point.X,point.Y) || !ServiceSight(bank,point.X,point.Y) ||
                        !CrownAllows(cover,gun,sensor.X,sensor.Y,point.X,point.Y,sensor.Radius,false) ||
                        !GroundSight(gun,p.X,p.Y) || !CanFireAtSite(gun,node) || ShopSight(bank,point.X,point.Y) ||
                        units.Any(u=>u.Seat==bank && RidgeSees(u,point.X,point.Y,
                            RidgeTactics.Elevated(Config,map,u.MapX,u.MapY,point.X,point.Y,FieldSight(u))))) continue;
                    position=point;
                    return true;
                }
            }
            position=default;
            return false;
        }
    }
    public static partial class DuelChecks
    {
        // Destroy one fixed screen, leaving the underlying rock. Isolate
        // the effect at the outer fringe from an adjacent, continuous roof.
        private static void EdgeLoss(RidgeConfig settings,int bank,bool roof,ref RidgeMap? priorSurvey)
        {
            var game=DeployedMatch(settings);
            Scenario.Audience(game);
            priorSurvey=ReuseSeatSurvey(game.CheckpointSurvey,priorSurvey);
            const int stride=RidgeMap.ReliefPitch/8;
            int rival=1-bank,range=settings.Reach(Hull.Patrol);
            var map=game.OccupiedFixtureGround;
            var cleared=new RidgeMap?[RidgeFeature.Fixed];
            int depth=0,along=0;
            var cuts=new List<Directive>();
            var plants=roof ? null : map.HighlandForest().ToArray();
            var localPlants=new Dictionary<int,(int X,int Y,int Radius,int Seed)[]>();
            int worker=roof ? 0 : Own(game,rival,Hull.Worker).Id;
            int stationBlocked=0,siteRayBlocked=0,points=0,scoutBlocked=0,workerBlocked=0,
                scoutRayBlocked=0,screenAbsent=0,otherScreen=0,stoneWitness=0;
            var crowns=new int[3,3];
            var isolation=new int[9];
            bool Clear(Duel.WoodlandFace face)
            {
                var station=face.At(range);
                var lip=RidgeFeature.Point(map,face.Id,station.X,station.Y);
                if(!game.OpenProjectStand(Hull.Patrol,station.X,station.Y)) { stationBlocked++; return false; }
                if(!map.FireLine(station.X,station.Y,lip.X,lip.Y)) { siteRayBlocked++; return false; }
                // Crown projection and the legal scout footprint need not
                // meet at the old fixed offset from a screen's bounding box.
                int first=game.Scale.Wall(Hull.Scout)+1;
                var cover=map.Cover(bank,face.Id%RidgeFeature.PerBank);
                var origin=face.At(0);
                var tangent=face.Bearing(0,1);
                int half=tangent.X==0 ? cover.Depth : cover.Width;
                int offset=(origin.X-cover.X)*tangent.X+(origin.Y-cover.Y)*tangent.Y;
                int toCorner=half-Math.Abs(offset);
                // Only the outermost face samples need to fan out around
                // the corner. The intervening side is already sampled.
                int last=Math.Abs(toCorner)<stride ? settings.EdgeDepth : 0;
                int outward=offset<0 ? -1 : 1;
                for(int candidate=first;candidate<=settings.EdgeDepth;candidate+=stride)
                for(int tangentOffset=0;tangentOffset<=last;tangentOffset+=stride)
                {
                    var tip=face.At(candidate,tangentOffset*outward);
                    points++;
                    if(!game.OpenProjectStand(Hull.Scout,tip.X,tip.Y)) { scoutBlocked++; continue; }
                    if(!roof && !game.OpenProjectStand(Hull.Worker,tip.X,tip.Y)) { workerBlocked++; continue; }
                    if(!map.FireLine(station.X,station.Y,tip.X,tip.Y)) { scoutRayBlocked++; continue; }
                    if(map.WoodedEdge(settings.EdgeDepth,tip.X,tip.Y,id=>id==face.Id)!=face.Id)
                    { screenAbsent++; continue; }
                    if(map.WoodedEdge(settings.EdgeDepth,tip.X,tip.Y,id=>id!=face.Id)>=0)
                    { otherScreen++; continue; }
                    var before=map.Overhead(tip.X,tip.Y);
                    var after=cleared[face.Id]??=map.WithClearings(map.ClearedMask|1UL<<face.Id);
                    var retained=after.Overhead(tip.X,tip.Y);
                    crowns[(int)before,(int)retained]++;
                    if(!map.Blocked(cover.X,cover.Y) ||
                        map.FireLine(tip.X,tip.Y,cover.X,cover.Y) ||
                        map.WoodlandSight(tip.X,tip.Y,cover.X,cover.Y)) continue;
                    stoneWitness++;
                    var wanted=roof ? RidgeMap.Canopy.Continuous : RidgeMap.Canopy.Patchy;
                    if(before!=wanted || (retained!=RidgeMap.Canopy.Open)!=roof)
                    {
                        if(roof || retained!=RidgeMap.Canopy.Patchy) continue;
                        if(!localPlants.TryGetValue(face.Id,out var nearby))
                            localPlants[face.Id]=nearby=plants!.Where(p =>
                                Math.Abs(p.X-cover.X)<=cover.Width+settings.EdgeDepth+p.Radius+RidgeMap.ReliefPitch &&
                                Math.Abs(p.Y-cover.Y)<=cover.Depth+settings.EdgeDepth+p.Radius+RidgeMap.ReliefPitch).ToArray();
                        if(!IsolateScreen(game,worker,face.Id,tip,nearby,cuts,isolation)) continue;
                    }
                    else cuts.Clear();
                    depth=candidate;
                    along=tangentOffset*outward;
                    return true;
                }
                return false;
            }
            var lane=game.ScreenFace(bank,Clear,() =>
                $"Roof {roof}, blocked station {stationBlocked}, blocked site ray {siteRayBlocked}, " +
                $"candidate points {points}, blocked scout {scoutBlocked}, blocked worker {workerBlocked}, " +
                $"blocked scout ray {scoutRayBlocked}, missing selected screen {screenAbsent}, another screen {otherScreen}. " +
                "Canopy transition counts, Open/Patchy/Continuous before × after " +
                $"{string.Join(",",crowns.Cast<int>())}. Stone witnesses {stoneWitness}. " +
                "Background search (sites, contributing stems, blocked start, no work, root missed, " +
                $"screen clipped, blocked cut route, target rank mismatch, residual canopy) {string.Join(",",isolation)}.");
            ApplyScreenCuts(game,rival,cuts);
            var beforeStrike=game.OccupiedFixtureGround;
            var stand=lane.At(depth,along);
            Require(beforeStrike.StandingWood(lane.Id).SequenceEqual(map.StandingWood(lane.Id)) &&
                beforeStrike.Overhead(stand.X,stand.Y)==(roof ? RidgeMap.Canopy.Continuous : RidgeMap.Canopy.Patchy),
                "Background clearing changed the selected screen or failed to prepare its crown.");
            int agent=game.AtScreen(bank,bank,Hull.Scout,depth,along,lane:lane);
            int shooter=game.AtScreen(bank,rival,Hull.Patrol,range,0,lane:lane);
            var p=map.Cover(bank,lane.Id%RidgeFeature.PerBank);
            var edge=lane.At(depth,along);
            const string ticket="TACTICS.DuelChecks.Woodland";
            string predicate=$"canopy-loss/bank-{bank}-{(roof?"roof":"edge")}";
            int began=game.Tick;
            using(Scenario.TimedGameplay(game,predicate,casePrefix:ticket))
            {
                bool Hidden()=>ShelterPacket(game,rival).ReportedContact(agent)==null;
                var attack=new Directive(Maneuver.Attack,shooter,agent);
                Require(Hidden() && Actor(game,bank,agent).Concealed && !game.Apply(rival,attack),"Concealment bypass");
                var clear=new Directive(Maneuver.ClearSite,shooter,lane.Id);
                Require(game.Apply(rival,clear) && !game.Apply(bank,clear),"Illegal clear authority");
                game.Step();
                Require(!game.Apply(rival,clear),"Second clear accepted");
                var restored=Duel.RestoreState(game.SaveState(),game.Scale);
                var frozen=game.WatchReports(false);
                foreach(int seat in new[]{bank,rival})
                foreach(var view in new[]{game.View(seat),ShelterPacket(game,seat),restored.View(seat),frozen[seat+1]})
                {
                    var terrain=view.Layout;
                    Require(view.Features[lane.Id].Health==0 && !terrain.Cleared(lane.Id) && terrain.Blocked(p.X,p.Y) &&
                        !terrain.FireLine(edge.X,edge.Y,p.X,p.Y) && !terrain.WoodlandSight(edge.X,edge.Y,p.X,p.Y),
                        "Tree loss removed stone, its collision or ground fire obstruction");
                    Require(terrain.WoodedEdge(settings.EdgeDepth,edge.X,edge.Y,_=>true)<0 &&
                        (terrain.Overhead(edge.X,edge.Y)!=RidgeMap.Canopy.Open)==roof &&
                        (seat==bank ? view.ReportedContact(agent)!.Concealed==roof : (view.ReportedContact(agent)==null)==roof),
                        $"Wrong retained cover after loss of screen {lane.Id}, bank {bank}, viewer {seat}, adjacent canopy {roof}");
                }
                Require(Hidden()==roof && game.Apply(rival,attack)!=roof,
                    $"Wrong scout disclosure after loss of screen {lane.Id}, bank {bank}, adjacent canopy {roof}");
            }
            (int Started,int Ended)? memory=null;
            if(!roof) memory=RememberScreen(settings,bank,lane,edge,range,cuts,predicate,ref priorSurvey);
            Scenario.ObserveOutcome(predicate,new { Bank=bank,Roof=roof,Feature=lane.Id,Scout=agent,
                Started=began,Ended=game.Tick,MemoryStarted=memory?.Started,MemoryEnded=memory?.Ended },casePrefix:ticket);
        }

        // The screen is deliberately sited within high-canopy woodland.
        // Isolate its own crown with narrow worker lanes through nearby
        // detached stems. Forecast using normal lane geometry and keep the
        // actual work and disclosure in the playable match below.
        private static bool IsolateScreen(Duel game,int worker,int id,(int X,int Y) tip,
            (int X,int Y,int Radius,int Seed)[] plants,List<Directive> orders,int[] count)
        {
            count[0]++;
            orders.Clear();
            var map=game.OccupiedFixtureGround;
            var prepared=map;
            int sample=RidgeMap.ReliefPitch/2;
            foreach(var tree in plants)
            {
                bool Covers(int x,int y) =>
                    (long)(x-tree.X)*(x-tree.X)+(long)(y-tree.Y)*(y-tree.Y)<=(long)tree.Radius*tree.Radius;
                if(Math.Abs(tree.X-tip.X)>tree.Radius+sample || Math.Abs(tree.Y-tip.Y)>tree.Radius+sample ||
                    !(Covers(tip.X,tip.Y) || Covers(tip.X-sample,tip.Y-sample) || Covers(tip.X+sample,tip.Y-sample) ||
                      Covers(tip.X-sample,tip.Y+sample) || Covers(tip.X+sample,tip.Y+sample)) ||
                    prepared.CutAt(tree.X,tree.Y)) continue;
                count[1]++;
                bool found=false;
                foreach(var (dx,dy) in new[]{(1,0),(-1,0),(0,1),(0,-1)})
                foreach(int distance in new[]{RidgeSite.Access,2*RidgeSite.Access})
                {
                    int x=tree.X-dx*distance,y=tree.Y-dy*distance;
                    if(!game.OpenProjectStand(Hull.Worker,x,y)) { count[2]++; continue; }
                    var order=new Directive(Maneuver.ClearSite,worker,x,y,RidgeFelling.MinWidth,
                        OrderFlags.Exact,tree.X,tree.Y);
                    if(!RidgeFelling.ValidLane(order,game.Scale)) continue;
                    var lane=new RidgeFelling.Lane(order);
                    var marks=new List<RidgeMap.Cut>();
                    for(int i=0;i<=lane.Steps;i++)
                    {
                        var mark=lane.At(i);
                        if(prepared.NeedsLaneWork(mark,marks)) marks.Add(mark);
                    }
                    if(marks.Count==0) { count[3]++; continue; }
                    var after=prepared.ExtendCuts(marks);
                    if(!after.CutAt(tree.X,tree.Y)) { count[4]++; continue; }
                    if(!map.StandingWood(id).SequenceEqual(after.StandingWood(id))) { count[5]++; continue; }
                    if(!RidgeConvoy.Clear(after,Hull.Worker,x,y,tree.X,tree.Y)) { count[6]++; continue; }
                    prepared=after;
                    orders.Add(order);
                    found=true;
                    break;
                }
                if(!found) return false;
            }
            if(prepared.Overhead(tip.X,tip.Y)!=RidgeMap.Canopy.Patchy) { count[7]++; return false; }
            if(prepared.WithClearings(prepared.ClearedMask|1UL<<id).Overhead(tip.X,tip.Y)!=RidgeMap.Canopy.Open)
            { count[8]++; return false; }
            return orders.Count>0;
        }

        private static void ApplyScreenCuts(Duel game,int seat,List<Directive> cuts)
        {
            if(cuts.Count==0) return;
            var worker=Own(game,seat,Hull.Worker);
            var witness=Own(game,1-seat,Hull.Worker);
            foreach(var order in cuts)
            {
                game.SetObserverFixture(worker.Id,(order.X,order.Y));
                var offer=RidgeFelling.PreviewLane(game.View(seat),worker.Id,
                    order.X,order.Y,order.X2,order.Y2,RidgeFelling.Width(order));
                Require(offer.Allowed,$"Screen background clearing refused: {offer.Reason}.");
                Scenario.Order(game,seat,offer.Order);
                int steps=new RidgeFelling.Lane(order).Steps;
                Until(game,offer.TravelTicks+offer.Ticks+steps+Duel.Rate,
                    ()=>Actor(game,seat,worker.Id).State!=Work.Fell,"Screen background clearing stalled.");
                Require(game.OccupiedFixtureGround.CutAt(order.X2,order.Y2),"Screen background stem remained.");
                game.SetObserverFixture(worker.Id,(worker.X,worker.Y));
                game.SetObserverFixture(witness.Id,(order.X,order.Y));
                game.Step();
                Require(ShelterPacket(game,1-seat).Layout.CutAt(order.X2,order.Y2),"Screen background clearing was not witnessed.");
                game.SetObserverFixture(witness.Id,(witness.X,witness.Y));
            }
        }

        // Keep the same physical strike off the other seat's sight.
        // Its observer arrives later, then withdraws into fog again.
        private static (int Started,int Ended) RememberScreen(RidgeConfig settings,int bank,Duel.WoodlandFace lane,(int X,int Y) edge,int range,
            List<Directive> cuts,string predicate,ref RidgeMap? priorSurvey)
        {
            var game=DeployedMatch(settings);
            Scenario.Audience(game);
            priorSurvey=ReuseSeatSurvey(game.CheckpointSurvey,priorSurvey);
            int rival=1-bank,id=lane.Id;
            ApplyScreenCuts(game,rival,cuts);
            int shooter=game.AtScreen(bank,rival,Hull.Patrol,range,0,lane:lane);
            var observer=Own(game,bank,Hull.Worker);
            int began=game.Tick;
            using var gameplay=Scenario.TimedGameplay(game,predicate+"/memory",casePrefix:"TACTICS.DuelChecks.Woodland");
            game.SetObserverFixture(observer.Id,edge);
            game.Step();
            var intact=ShelterPacket(game,bank);
            Require(intact.Features[id].Seen && intact.Features[id].Health>0,"Unseen initial screen");
            game.SetObserverFixture(observer.Id,(observer.X,observer.Y));
            game.Step();
            var before=ShelterPacket(game,bank);
            Require(!before.Features[id].Seen && before.Features[id].Health==intact.Features[id].Health,
                "Screen still visible after withdrawal");
            Order(game,rival,Maneuver.ClearSite,shooter,id);
            game.Step();
            var hidden=ShelterPacket(game,bank);
            var frozen=game.WatchReports(false);
            Require(frozen[bank+1].Layout.ClearedMask==before.Layout.ClearedMask &&
                frozen[rival+1].Features[id].Health==0 && !hidden.Features[id].Seen && hidden.Features[id].Health==before.Features[id].Health &&
                hidden.Layout.ClearedMask==before.Layout.ClearedMask &&
                hidden.Layout.Overhead(edge.X,edge.Y)==RidgeMap.Canopy.Patchy &&
                ShelterPacket(game,rival).Features[id].Health==0,"Unseen crown loss leaked");
            foreach(bool disclose in new[]{true,false})
            {
                var bad=game.InvalidCrownState(bank,id,disclose);
                string expected=disclose ? "Unobserved woodland loss." : "Saved crowns disagree with feature damage.";
                try { _=Duel.RestoreState(bad,game.Scale); }
                catch(System.IO.InvalidDataException error) when(error.Message==expected) { continue; }
                throw new InvalidOperationException($"Accepted inconsistent saved screen. Expected {expected}");
            }
            game.SetObserverFixture(observer.Id,edge);
            game.Step();
            var known=ShelterPacket(game,bank);
            var updated=game.WatchReports(false)[bank+1];
            Require(updated.Features[id].Seen && updated.Features[id].Health==0 &&
                updated.Layout.Overhead(edge.X,edge.Y)==RidgeMap.Canopy.Open && known.Features[id].Seen && known.Features[id].Health==0 &&
                known.Layout.Overhead(edge.X,edge.Y)==RidgeMap.Canopy.Open,"Observed crown loss missed");
            game.SetObserverFixture(observer.Id,(observer.X,observer.Y));
            game.Step();
            var saved=Duel.RestoreState(game.SaveState(),game.Scale);
            foreach(var report in new[]{ShelterPacket(game,bank),saved.View(bank),game.WatchReports(false)[bank+1]})
                Require(!report.Features[id].Seen && report.Features[id].Health==0 &&
                    report.Layout.Overhead(edge.X,edge.Y)==RidgeMap.Canopy.Open,"Last known crown loss forgotten");
            return (began,game.Tick);
        }

        internal static void Woodland()
        {
            const string ticket="TACTICS.DuelChecks.Woodland";
            RidgeMap? priorSurvey=null;
            var settings=Preset((GridField("treeHealth"),5),(GridField("relayHealth"),5),
                (GridField("Patrol.damage"),25),(GridField("Patrol.rangeMm"),10500),(GridField("guardVsBuilding"),100));
            foreach(int bank in new[]{0,1})
            {
                var rival=1-bank;
                foreach(bool flank in new[]{false,true})
                {
                    // Use the same seed and requested draw, with the production
                    // deployment check for each faction's industrial opening.
                    var d=DeployedMatch(settings);
                    priorSurvey=ReuseSeatSurvey(d.CheckpointSurvey,priorSurvey);
                    int tip=d.AtScreen(bank,bank,Hull.Worker,1900,0);
                    int gun=d.AtScreen(bank,rival,Hull.Patrol,flank?3500:300,9000);
                    var victim=Actor(d,bank,tip);
                    var attack=d.View(rival);
                    string predicate=$"edge/bank-{bank}-{(flank?"flank":"frontal")}";
                    int began=d.Tick;
                    using var gameplay=Scenario.TimedGameplay(d,predicate,casePrefix:ticket);
                    Require(attack.ReportedContact(tip) is {} seen &&
                        RidgeTargeting.Shot(attack,Actor(d,rival,gun),seen).InReach,
                        $"No disclosed woodland shot on bank {bank}, flank {flank}");
                    Order(d,rival,Maneuver.Attack,gun,tip);
                    d.Step();
                    Require(d.View(rival).Events.Any(e=>e.Source==gun && e.Phase==RidgeEventPhase.Launch),
                        $"No woodland launch on bank {bank}, flank {flank}");
                    var hit=CompleteGuardStrike(d,rival,gun,tip);
                    int raw=settings.Shot(Hull.Patrol,Hull.Worker,25);
                    int scaled=flank?raw:(raw*80+50)/100;
                    Require(hit.Damage==scaled && Actor(d,bank,tip).Health==victim.Health-scaled &&
                        ShelterPacket(d,rival).Events.Single(q=>q.Target==tip).Damage==scaled,"Soft edge failed side test");
                    Scenario.ObserveOutcome(predicate,new { Bank=bank,Flank=flank,Target=tip,Gun=gun,
                        Started=began,Ended=d.Tick },casePrefix:ticket);
                }
                EdgeLoss(settings,bank,false,ref priorSurvey);
                EdgeLoss(settings,bank,true,ref priorSurvey);
                // Stage a short-range, stationary garrison with isolated
                // station sight. Real weapons and both private reports
                // must agree before, during and after the strike.
                var relay=DeployedMatch(Preset((GridField("relayHealth"),5),(GridField("Patrol.damage"),25),
                    (GridField("Patrol.rangeMm"),10500),(GridField("guardVsBuilding"),100),
                    (GridField("sightPercent"),50),(GridField("highSight"),0)));
                priorSurvey=ReuseSeatSurvey(relay.CheckpointSurvey,priorSurvey);
                relay.StageScaleDuel();
                var home=ShelterPacket(relay,bank);
                var map=home.Layout;
                int node=map.ServiceId(home.HomePad);
                Require(RidgeFeature.Relay(node) && home.Features[node].Seen &&
                    home.Features[node].RelaySight && !home.Features[node].HostileRelay &&
                    home.Features[node].Health==relay.Config.RelayHealth,"Missing occupied service eye");
                var other=ShelterPacket(relay,rival);
                int theirNode=map.ServiceId(other.HomePad);
                Require(theirNode!=node && other.Features[node].Equals(default(RidgeFeature)) &&
                    home.Features[theirNode].Equals(default(RidgeFeature)),
                    "Unseen occupancy, health or targeting grants exposed");
                foreach(int pad in map.Homelands)
                {
                    int id=map.ServiceId(pad);
                    if(id==node || id==theirNode) continue;
                    Require(!relay.HasFeature(id) && home.Features[id].Equals(default(RidgeFeature)) &&
                        other.Features[id].Equals(default(RidgeFeature)),"Unused proposal acquired a station");
                }
                int range=relay.RelayTestRadius(bank,rival,Hull.Patrol,7000);
                int attacker=relay.AtScreen(bank,rival,Hull.Patrol,range,0,true);
                var post=map.ServicePoint(node);
                var patrol=Actor(relay,rival,attacker);
                long dx=patrol.X-post.X,dy=patrol.Y-post.Y;
                Require(dx*dx+dy*dy==(long)range*range,"Patrol left the measured relay ring");
                var hostile=ShelterPacket(relay,rival).Features[node];
                Require(hostile.Seen && hostile.HostileRelay && !hostile.RelaySight &&
                    ShelterPacket(relay,bank).Units.Any(u=>u.Id==attacker),"Missing hostile relay contact");
                string relayCase=$"relay/bank-{bank}";
                int relayStart=relay.Tick;
                using var relayGameplay=Scenario.TimedGameplay(relay,relayCase,casePrefix:ticket);
                Order(relay,rival,Maneuver.ClearSite,attacker,node);
                relay.Step();
                var watch=ShelterPacket(relay,bank);
                Require(watch.Features[node].Seen && watch.Features[node].Health==0 &&
                    !watch.Features[node].RelaySight && watch.Units.All(u=>u.Id!=attacker) &&
                    watch.Layout.ClearedMask==map.ClearedMask &&
                    !relay.Apply(rival,new Directive(Maneuver.ClearSite,attacker,node)),
                    "A broken signal kept coverage, accepted fire or removed a grove");
                var restored=Duel.RestoreState(relay.SaveState(),relay.Scale);
                for(int observer=0;observer<relay.SeatCount;observer++)
                    Require(ShelterPacket(restored,observer).Features.SequenceEqual(ShelterPacket(relay,observer).Features),
                        "Relay observation or grants changed across restore");
                Scenario.ObserveOutcome(relayCase,new { Bank=bank,Relay=node,Attacker=attacker,
                    Started=relayStart,Ended=relay.Tick },casePrefix:ticket);
            }
            for(int seat=0;seat<2;seat++)
            {
                var d=CourierBoard(seat,out _,out int gun);
                string predicate=$"paid-heavy-courier/seat-{seat}";
                int began=d.Tick;
                using var gameplay=Scenario.TimedGameplay(d,predicate,casePrefix:ticket);
                var brain=Duel.TrialOpponent();
                int dispatch=0;
                void Decide()=>brain(d.View(seat),(side,order)=>{
                    bool ok=d.Apply(side,order);
                    if(ok && order.Action==Maneuver.Resupply && order.X==gun) dispatch++;
                    return ok;
                });
                Decide();
                Require(dispatch==1,"AI never dispatched a courier");
                for(int tick=0;tick<25*Duel.Rate && Actor(d,seat,gun).Rounds==0;tick++)
                {
                    d.Step();
                    if(tick%Duel.Rate==0) Decide();
                }
                Require(Actor(d,seat,gun).Rounds==4 && dispatch==1 && d.View(seat).Stock==2,
                    "AI interrupted or overpaid a dispatched courier");
                Scenario.ObserveOutcome(predicate,new { Seat=seat,Gun=gun,Dispatch=dispatch,Started=began,Ended=d.Tick },
                    casePrefix:ticket);
            }
            Console.WriteLine("PASS both AI seats supply an empty Heavy through a single paid delivery under repeated decisions");
            Console.WriteLine("PASS both banks: 20% incoming edge, unprotected flank, physical canopy loss, exposed scout, retained stone and destroyed civilian watch");
        }
    }
}
