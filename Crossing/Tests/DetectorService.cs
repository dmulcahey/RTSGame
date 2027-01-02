#nullable enable
using System;
using System.Linq;

namespace Crossing
{
    public sealed partial class Duel
    {
        internal const int EdgeMarch=2000;

        // Choose a real wooded face before staging any actor. Keep the
        // outward X bearing also used by ReplayCause and every range probe.
        internal (int Hidden,int Emitter,int Eye,int Guard) WatchEdge(int seat)
        {
            var __semanticPoint = Scenario.SemanticSetup.Before(this);
            var __semanticResult = WatchEdgeSemanticCore(seat);
            if (__semanticPoint != null)
                Scenario.SemanticSetup.RecordGenerated(__semanticPoint, this, (tick, cursor, sha) =>
                    new Scenario.WatchEdgePreparation(tick, cursor, sha, seat, __semanticResult.Hidden, __semanticResult.Emitter, __semanticResult.Eye, __semanticResult.Guard));
            return __semanticResult;
        }

        private (int Hidden,int Emitter,int Eye,int Guard) WatchEdgeSemanticCore(int seat)
        {
            using var edit = new Scenario.Edit(this);
            int dir = seat == 0 ? -1 : 1;
            const int lateral=3000, gun=8000;
            int lip=ScreenDistance(Hull.Scout,Config.EdgeDepth/2);
            int scan=Config.ScanRadius,close=Config.CloseDetect,jam=Config.JamRadius;
            var map=CurrentPassages;
            bool Open(int owner,Hull kind,(int X,int Y) p) =>
                !layout.Blocked(p.X,p.Y) && RidgeOpen(new Unit(0,owner,kind,p.X,p.Y,sides[owner]),p.X,p.Y);
            bool Clear((int X,int Y) a,(int X,int Y) b) => map.FireLine(a.X,a.Y,b.X,b.Y);
            bool March(int owner,(int X,int Y) a,(int X,int Y) b) => Open(owner,Hull.Scout,b) &&
                RidgeConvoy.Clear(map,Hull.Scout,a.X,a.Y,b.X,b.Y);
            bool Supports(WoodlandFace face)
            {
                var t=face.At(lip);
                var j=face.At(lip,lateral);
                var eye=face.At(lip+scan);
                var guard=face.At(lip+gun);
                bool Wood((int X,int Y) p) => Open(seat,Hull.Scout,p) &&
                    map.WoodedEdge(Config.EdgeDepth,p.X,p.Y,id=>FeatureHealth(id)>0)==face.Id;
                bool Scan(int range) => Open(1-seat,Hull.Scout,face.At(lip+range)) && Clear(face.At(lip+range),t);
                bool Jam(int range) => Open(seat,Hull.Scout,face.At(lip+scan+range)) && Clear(face.At(lip+scan+range),eye);
                return Wood(t) && Wood(j) && Clear(t,j) && Open(1-seat,Hull.Patrol,guard) && Clear(guard,t) &&
                    Scan(scan+1) && Scan(scan) && Scan(close+1) && Scan(close) && Clear(j,eye) &&
                    Jam(jam+1) && Jam(jam) && March(seat,j,face.At(lip+EdgeMarch,lateral)) &&
                    March(1-seat,eye,face.At(lip+scan-EdgeMarch));
            }
            // The few fixed cover plots need not have a clear approach
            // extending past the detector's far jam limit. Walk the real
            // component faces instead of the stand's enclosing rectangle.
            WoodlandFace FindLane()
            {
                for(int i=0;i<map.GroveCount;i++)
                {
                    int id=RidgeFeature.Grove(seat,i);
                    if(!HasFeature(id) || FeatureHealth(id)<=0) continue;
                    foreach(var p in map.GroveBodies(seat,i))
                    for(int dy=-p.Depth;dy<=p.Depth;dy+=RidgeMap.ReliefPitch/8)
                    for(int side=1;side>=-1;side-=2)
                    {
                        var face=new WoodlandFace(id,p.X+dir*p.Width,p.Y+dy,dir,side,false);
                        if(Supports(face)) return face;
                    }
                }
                throw new InvalidOperationException($"No clear detector edge on {map.Code} bank {seat}.");
            }
            var lane=FindLane();
            return (RidgeAdd(seat,Hull.Scout,lane.At(lip)).Id,RidgeAdd(seat,Hull.Scout,lane.At(lip,lateral)).Id,
                RidgeAdd(1-seat,Hull.Scout,lane.At(lip+scan+1)).Id,RidgeAdd(1-seat,Hull.Patrol,lane.At(lip+gun)).Id);
        }
    }

    public static partial class DuelChecks
    {
        // Staged on a surveyed stem. A spotter can report a unit at this
        // range but cannot authorize a shot through the intervening wood.
        private static void UnderstoryFire(int seat)
        {
            const string ticket="TACTICS.DuelChecks.DetectorService";
            var d=DeployedMatch();
            var map=d.View(seat).Layout;
            int wall=map.Scale.Wall(Hull.Patrol),scoutWall=map.Scale.Wall(Hull.Scout);
            int offset=wall+RidgeMap.MaxFlare+1,gap=d.Config.CloseDetect+1;
            foreach(var tree in map.HighlandForest())
            {
                if(tree.Radius<=offset || !map.StandingTree(tree.X,tree.Y)) continue;
                int x=tree.X-offset,tx=tree.X+offset,y=tree.Y,sy=y+gap;
                if(!map.Contains(x,y) || !map.Contains(tx,sy) ||
                    map.Overhead(tx,y)!=RidgeMap.Canopy.Continuous || map.Overhead(tx,sy)==RidgeMap.Canopy.Open ||
                    Math.Abs(map.SupportGrade(tx,y)-map.SupportGrade(tx,sy))+RidgeTactics.SensorHeight>=map.CanopyHeight ||
                    !map.Visible(x,y,tx,y) || map.WoodlandSight(x,y,tx,y) ||
                    !map.FireLine(tx,sy,tx,y) || !map.FireLine(tx,y,tx,sy) ||
                    !map.WoodlandClear(x,y,x,y,wall,wall) || !map.WoodlandClear(tx,y,tx,y,wall,wall) ||
                    !map.WoodlandClear(tx,sy,tx,sy,scoutWall,scoutWall) ||
                    !d.OpenProjectStand(Hull.Patrol,x,y) || !d.OpenProjectStand(Hull.Patrol,tx,y) ||
                    !d.OpenProjectStand(Hull.Scout,tx,sy)) continue;
                var rays=new RidgeMap.SurveyRays();
                rays.Begin(map,x,y,d.Config.Sight(Hull.Patrol));
                Require(!map.FireLine(x,y,tx,y) && !rays.FireLine(tx,y),"Standing stem passed direct or prepared sight");
                rays.Begin(map,tx,sy,d.Config.Sight(Hull.Scout));
                Require(rays.FireLine(tx,y),"Clear ground sight blocked beneath crown");
                int other=1-seat;
                int gun=d.StageLandmarkActor(seat,Hull.Patrol,x,y);
                int target=d.StageLandmarkActor(other,Hull.Patrol,tx,y);
                Require(!d.View(seat).Units.Any(u=>u.Id==target),"Trunk leaked concealed target");
                int eye=d.StageLandmarkActor(seat,Hull.Scout,tx,sy);
                var v=d.View(seat);
                Require(v.Units.Any(u=>u.Id==target) && Actor(d,seat,eye).Concealed &&
                    !d.View(other).Units.Any(u=>u.Id==eye),"Stationary scout lost the understory advantage");
                Require(!RidgeTargeting.Shot(v,Actor(d,seat,gun),Actor(d,seat,target)).InReach,
                    "Friendly scout made a shot through a stem legal");
                string predicate=$"forest/understory/seat-{seat}";
                int began=d.Tick;
                using var gameplay=Scenario.TimedGameplay(d,predicate,casePrefix:ticket);
                d.Step();
                Require(Actor(d,seat,gun).FiringAt!=target && !d.View(seat).Events.Any(e=>e.Source==gun),
                    "Spotting overrode the shooter's physical line");
                Order(d,seat,Maneuver.Signal,eye,1);
                Require(d.View(other).Units.Any(u=>u.Id==eye),"Silent cover survived active emission");
                Scenario.ObserveOutcome(predicate,new { Seat=seat,Eye=eye,Gun=gun,Target=target,Started=began,Ended=d.Tick },
                    casePrefix:ticket);
                Console.WriteLine($"PASS ground observer seat {seat}, stem {tree.X},{tree.Y}, automatic fire rejected");
                return;
            }
            throw new InvalidOperationException($"Missing under-crown observation lane on {map.Code}.");
        }

        // Select occupied legal ground from the production survey. Only the
        // initial cast is staged. Contacts, volleys and timers run normally.
        private static (int Gun,int Watch) HillPair(Duel game,int seat,RidgeMap.Canopy cover)
        {
            var map=game.View(seat).Layout;
            int wall=map.Scale.Wall(Hull.Patrol),reach=game.Config.Range(Hull.Patrol);
            int near=RidgeTactics.Lit(RidgeTactics.MaximumSight(game.Config,game.Config.Sight(Hull.Patrol)),game.Config.PatchySight);
            int gap=reach-RidgeMap.ReliefPitch;
            Require(gap>near && gap<=game.Config.Sight(Hull.Patrol),"Canopy witness outside detection band");
            bool Free(Hull kind,int x,int y)
            {
                int width=map.Scale.Wall(kind);
                return map.WoodlandClear(x,y,x,y,width,width) && game.OpenProjectStand(kind,x,y);
            }
            var dirs=new (int X,int Y)[]{(1,0),(0,1),(-1,0),(0,-1)};
            foreach(var tree in map.HighlandForest())
            {
                if(tree.Radius<=wall+RidgeMap.MaxFlare || !map.StandingTree(tree.X,tree.Y)) continue;
                foreach(var dir in dirs)
                {
                    int offset=cover==RidgeMap.Canopy.Patchy?tree.Radius:Math.Max(wall+RidgeMap.MaxFlare+1,tree.Radius/2);
                    int x=tree.X+dir.X*offset,y=tree.Y+dir.Y*offset;
                    int u=x+dir.X*gap,v=y+dir.Y*gap;
                    if(!map.Contains(u,v) || !map.Contains(x,y) ||
                        map.SupportGrade(u,v)+RidgeTactics.SensorHeight<map.SupportGrade(x,y)+map.CanopyHeight ||
                        map.Overhead(x,y)!=cover || !Free(Hull.Patrol,x,y) || !Free(Hull.Heavy,u,v) ||
                        !map.FireLine(x,y,u,v) || !map.FireLine(u,v,x,y)) continue;
                    return (game.StageLandmarkActor(seat,Hull.Patrol,x,y),game.StageLandmarkActor(1-seat,Hull.Heavy,u,v));
                }
            }
            throw new InvalidOperationException($"Missing high {cover} observation lane on {map.Code}.");
        }

        private static void ForestContact()
        {
            var exposure=RidgeConfig.Setting(GridField("shotRevealTicks"));
            var patchy=RidgeConfig.Setting(GridField("patchySight"));
            foreach(var setting in new[]{exposure,patchy})
                Require(setting.Accepts(setting.Min) && setting.Accepts(setting.Max) &&
                    !setting.Accepts(setting.Min-1) && !setting.Accepts(setting.Max+1),"Forest rule boundary");
            var cfg=Preset((GridField("weatherTicks"),0),(GridField("rangePercent"),150),
                (GridField("Patrol.rangeMm"),RidgeStats.Range(Hull.Heavy)),(GridField("patchySight"),50),
                (GridField("shotRevealTicks"),RidgeStats.Period(Hull.Patrol)+1));
            for(int home=0;home<2;home++)
            {
                UnderstoryFire(home);
                int other=1-home;
                var d=DeployedMatch(cfg);
                // Both heavy weapons can return fire at this depression.
                // A Far Shore Guard's mount cannot, even with a legal sighting.
                var broken=HillPair(d,home,RidgeMap.Canopy.Patchy);
                var full=HillPair(d,home,RidgeMap.Canopy.Continuous);
                var group=new[]{broken,full};
                const string ticket="TACTICS.DuelChecks.DetectorService";
                string predicate=$"forest/patchy-continuous/seat-{home}";
                int began=d.Tick;
                using var gameplay=Scenario.TimedGameplay(d,predicate,casePrefix:ticket);
                bool Seen(int id) => d.View(other).Units.Any(u=>u.Id==id);
                bool Fired(int seat,int gun,int tick) => d.View(seat).Events.Any(e=>e.Source==gun &&
                    e.Tick==tick && e.Phase is RidgeEventPhase.Launch or RidgeEventPhase.Instant);
                foreach(var pair in group)
                {
                    Require(!Seen(pair.Gun) && !d.Apply(other,new Directive(Maneuver.Attack,pair.Watch,pair.Gun)),
                        $"Overhead contact leaked before launch, seat {home}, gun {pair.Gun}.");
                    Order(d,home,Maneuver.Stance,pair.Gun,(int)FirePolicy.Hold);
                }
                d.Step();
                foreach(var pair in group)
                {
                    Require(!Fired(home,pair.Gun,d.Tick) && !Seen(pair.Gun),"Held gun gave away its location");
                    Order(d,home,Maneuver.Attack,pair.Gun,pair.Watch);
                }
                d.Step();
                int first=d.Tick;
                foreach(var pair in group)
                    Require(Fired(home,pair.Gun,first) && !Fired(other,pair.Watch,first) &&
                        Actor(d,home,pair.Gun).Fire==FirePolicy.Hold,"Explicit held-group first shot or same-volley response");
                Require(Seen(broken.Gun) && !Seen(full.Gun),"Firing exposure ignored crown depth");
                d.Step();
                Require(Fired(other,broken.Watch,d.Tick) && !Fired(other,full.Watch,d.Tick),
                    "Only the capable observer may answer the salvo");
                int next=first+cfg.Period(Hull.Patrol);
                Advance(d,next-d.Tick);
                Require(Fired(home,broken.Gun,next),"Missing renewed discharge");
                foreach(var pair in group) Order(d,home,Maneuver.Stop,pair.Gun);
                Advance(d,cfg.ShotRevealTicks-1);
                Require(Seen(broken.Gun) && !Seen(full.Gun),"Renewed exposure ended early or exposed the wrong gun");
                d.Step();
                Require(!Seen(broken.Gun) && !Seen(full.Gun) &&
                    !d.Apply(other,new Directive(Maneuver.Attack,broken.Watch,broken.Gun)),
                    "Expired firing contact remained targetable");
                Scenario.ObserveOutcome(predicate,new { Seat=home,Patchy=broken.Gun,Continuous=full.Gun,
                    Started=began,First=first,Renewed=next,Ended=d.Tick },casePrefix:ticket);
                Console.WriteLine($"PASS forest first volley seat {home}, reply {first+1}, renewal {next}, expiry {d.Tick}");
            }
        }

        internal static void DetectorService()
        {
            Scenario.Probe(ForestContact);
            RidgeMap? priorSurvey=null;
            foreach (int home in new[]{0,1})
                DetectorServiceArm(home,ref priorSurvey);
            Console.WriteLine("PASS mirrored scout detector: scan, jam and close limits, explicit lock loss, automatic fire, emitter exposure, Stop and motion");
        }

        internal sealed record DetectorServiceArmOutputs();

        private static void DetectorServiceArm(int home,ref RidgeMap? priorSurvey)
        {
            string __preparedRecipe=home switch
            {
                0 => "detector-service-arm-0",
                1 => "detector-service-arm-1",
                _ => throw new ArgumentOutOfRangeException("prepared variant")
            };
            var (d,values)=Scenario.Situation.LoadTimeline<DetectorServiceArmOutputs>(__preparedRecipe,startGameplay:false);
            priorSurvey=ReuseSeatSurvey(d.CheckpointSurvey,priorSurvey);
            using var __assertions=Scenario.Situation.PreparationAssertions(__preparedRecipe);
                int rival=1-home, dir=home==0?-1:1;
                var (target,emitter,eye,guard)=d.WatchEdge(home);
                var t=Actor(d,home,target);
                var j=Actor(d,home,emitter);
                bool Seen(int id)=>ShelterPacket(d,rival).Units.Any(c=>c.Id==id);
                void EyeAt(int range)=>d.SetObserverFixture(eye,(t.X+dir*range,t.Y));
                var shoot=new Directive(Maneuver.Attack,guard,target);
                const string ticket="TACTICS.DuelChecks.DetectorService";
                string predicate=$"detector/seat-{home}";
                int began=d.Tick;
                using var gameplay=Scenario.TimedGameplay(d,predicate,casePrefix:ticket);
                Require(t.Concealed && j.Concealed && !Seen(target) && !Seen(emitter) &&
                    !d.Apply(rival,shoot),"Scout leaked one millimetre beyond scan range");
                Require(!d.Apply(rival,new Directive(Maneuver.Signal,emitter,1)) &&
                    !d.Apply(home,new Directive(Maneuver.Signal,emitter,2)) &&
                    !d.Apply(rival,new Directive(Maneuver.Signal,guard,1)), "Unauthorized signal");
                EyeAt(d.Config.ScanRadius);
                Require(Seen(target) && !Seen(emitter),"Stationary detector boundary or off-axis target");
                Order(d,rival,Maneuver.Stance,guard,(int)FirePolicy.Hold);
                Require(d.Apply(rival,shoot) && Actor(d,rival,guard).AttackId==target,"Visible target refused");
                Order(d,home,Maneuver.Signal,emitter,1);
                var owner=ShelterPacket(d,home).Units.Single(c=>c.Id==emitter);
                Require(owner.Jamming && !owner.Concealed && Seen(emitter) && !Seen(target) &&
                    Actor(d,rival,guard).AttackId!=target && !d.Apply(rival,shoot),
                    "Signal failed to expose emitter, cancel lock or hide the second scout");
                d.Step();
                Require(!d.View(rival).Events.Any(e=>e.Target==target || e.Source==guard && e.Phase==RidgeEventPhase.Launch) &&
                    Actor(d,home,target).Health==t.Health, "Shot landed on lost target");
                EyeAt(d.Config.CloseDetect+1);
                Require(!Seen(target),"Close observation extended past its limit");
                EyeAt(d.Config.CloseDetect);
                Require(Seen(target),"Jamming defeated close observation");
                EyeAt(d.Config.ScanRadius);
                Require(!Seen(target),"Remote sight ignored active jammer");
                Order(d,home,Maneuver.Signal,emitter,0);
                Require(Seen(target) && !Seen(emitter),"Remote sight failed to recover");
                Order(d,rival,Maneuver.Stance,guard,(int)FirePolicy.Free);
                d.Step();
                var hit=CompleteGuardStrike(d,rival,guard,target);
                Require(hit.Damage>0 && Actor(d,home,target).Health==t.Health-hit.Damage,
                    "Restored detector did not guide automatic fire");

                // Move the emitting end to the far side of the detector,
                // one millimetre outside the envelope and exactly on it.
                var sensor=Actor(d,rival,eye);
                void PlaceSignal(int range)=>d.SetObserverFixture(emitter,(sensor.X+dir*range,sensor.Y));
                PlaceSignal(d.Config.JamRadius+1);
                Order(d,home,Maneuver.Signal,emitter,1);
                Require(Seen(target),"Counter-signal extended past its radius");
                PlaceSignal(d.Config.JamRadius);
                Require(!Seen(target),"Counter-signal boundary");
                Order(d,home,Maneuver.Stop,emitter);
                Require(Seen(target) && !Actor(d,home,emitter).Jamming,"Stop kept jamming");
                d.SetObserverFixture(emitter,(j.X,j.Y));
                Order(d,home,Maneuver.Signal,emitter,1);
                Order(d,home,Maneuver.March,emitter,j.X+dir*Duel.EdgeMarch,j.Y);
                d.Step();
                Require(Seen(target) && Seen(emitter) && !Actor(d,home,emitter).Jamming &&
                    !d.Apply(home,new Directive(Maneuver.Signal,emitter,1)), "Moving scout jammed or stayed hidden");
                Order(d,rival,Maneuver.March,eye,sensor.X-dir*Duel.EdgeMarch,sensor.Y);
                d.Step();
                Require(!Seen(target) && !d.Apply(rival,shoot),"Moving detector retained long scan");
                Order(d,rival,Maneuver.Stop,eye);
                Require(Seen(target),"Stopping failed to restore scan");
                Scenario.ObserveOutcome(predicate,new { Seat=home,Recipe=__preparedRecipe,Eye=eye,Emitter=emitter,
                    Guard=guard,Target=target,Started=began,Ended=d.Tick },casePrefix:ticket);
        }
    }
}
