#nullable enable
using System;
using System.Linq;
using static Crossing.RidgeLayout;

namespace Crossing
{
    public static partial class DuelChecks
    {
        // A real sampled frontage just beyond the flat radius. The defence
        // evaluator cannot use another, nearer lane to pass this check.
        internal static void ElevatedDefence()
        {
            var rules=Preset((GridField("sightPercent"),50));
            int flat=rules.Sight(Hull.Tower),gap=flat+1;
            var host=RidgeMap.Reference.WithPrivateDeposits();
            var game=ScaleBattle(rules,solo:true,map:host);
            var map=game.View(0).Layout;
            var role=new RidgeSite(0,0,Hull.Depot,0,0,scale:map.Scale);
            var gun=new RidgeSite(0,0,Hull.Tower,0,0,scale:map.Scale);
            var site=FindStation();
            var target=site.ToWorld(-site.LocalHalfX-gap,0);
            var spotter=site.ToWorld(-site.LocalHalfX-gap/2,0);
            var depot=ScalePiece(Hull.Depot,target.X-role.HalfX-2*role.ServiceOffset,target.Y);
            depot.Scale=map.Scale;

            RidgeSite FindStation()
            {
                const int pitch=RidgeMap.ReliefPitch;
                for(int x=OriginX+Bank+pitch;x<OriginX+map.LandMargin;x+=pitch)
                for(int y=map.ShelfTop+pitch;y<map.Bottom;y+=pitch)
                {
                    int edge=x-gun.HalfX,tx=edge-gap;
                    if(map.SupportGrade(x,y)<=map.SupportGrade(tx,y) ||
                        RidgeTactics.Elevated(rules,map,x,y,tx,y,flat)<gap ||
                        RidgeTactics.Elevated(rules,map,x,y,tx,y,flat)>=x-tx ||
                        !RidgeConvoy.Fits(map,Hull.Patrol,tx,y) || !map.FireLine(edge,y,tx,y) ||
                        !RidgeConvoy.Fits(map,Hull.Scout,edge-gap/2,y)) continue;
                    var tower=new RidgeSite(0,0,Hull.Tower,x,y,scale:map.Scale);
                    var producer=new RidgeSite(0,0,Hull.Depot,tx-role.HalfX-2*role.ServiceOffset,y,scale:map.Scale);
                    if(!map.Fits(tower) || !map.Fits(producer) || !map.Clear(tx-role.ServiceOffset,y,tx,y) ||
                        !producer.WorkFrontage(map).Contains((tx-role.ServiceOffset,y))) continue;
                    return tower;
                }
                throw new InvalidOperationException("No usable downhill watch over a production lane");
            }

            void Lane(Duel d,bool expected,bool scoped=false)
            {
                d.Step(); // Live Admin edits start after the opening tick.
                int id=d.StageScaleActor(0,Hull.Tower,(site.X,site.Y),hold:true);
                if(d==game)
                {
                    var blind=d.View(0);
                    var unspotted=blind.Units.Single(a=>a.Id==id);
                    Require(RidgeTargeting.Within(blind,unspotted,target.X,target.Y) &&
                        !RidgeVision.Current(blind,target.X,target.Y) &&
                        !RidgeDefence.Covers(blind,unspotted,target.X,target.Y),
                        "Downhill reach was treated as its own spotter");
                }
                d.StageScaleActor(0,Hull.Scout,spotter);
                int victim=d.StageScaleActor(1,Hull.Patrol,target,hold:true);
                if(scoped) ChangeActor(d,id,"Tower.rangeMm",flat);
                var view=d.View(0);
                var source=view.Units.Single(u=>u.Id==id);
                var enemy=view.Units.Single(u=>u.Id==victim);
                var shot=RidgeTargeting.Shot(view,source,enemy);
                var input=d.ConstructionInput();
                var actual=input.Units.Single(u=>u.Id==id);
                int score=new RidgeDefence(input,depot).Coverage(actual);
                if(scoped)
                    Require(actual.ActorStats?.Range(Hull.Tower)==flat &&
                        d.View(1).Units.All(c=>c.Seat!=0 || c.ActorStats==null),"Personal tower weapon crossed a seat boundary");
                Require(shot.TX-shot.X==-gap && shot.TY==shot.Y && shot.InReach==expected &&
                    RidgeTargeting.CanAttack(view,source,enemy)==expected &&
                    d.Apply(0,new Directive(Maneuver.Attack,id,victim))==expected,"Wrong staged lane or weapon acceptance");
                d.Step();
                Require(d.View(0).Events.Any(e=>e.Source==id && e.Target==victim && e.Damage>0)==expected,
                    "Live fire contradicted the accepted shot");
                if(expected)
                {
                    // A synthetic obstruction changes only the authorized
                    // report. A clear target never permits shooting through it.
                    var wall=new RidgeSite(victim+1,0,Hull.Tower,spotter.X,spotter.Y,scale:map.Scale);
                    view.Layout=view.Layout.WithSites(view.Layout.Structures.Append(wall).ToArray(),view.Layout.Supports);
                    Require(!view.Layout.FireLine(shot.X,shot.Y,shot.TX,shot.TY) &&
                        !RidgeDefence.Covers(view,source,target.X,target.Y),
                        "Spotting or clear weather admitted a blocked tower shot");
                }
                Console.WriteLine($"Tower approach gap={gap} reach={source.Reach} high={d.Config.HighSight} fog={d.Config.Fog} "+
                    $"scoped={scoped} shot={shot.InReach} score={score}");
                Require((score>0)==expected,"Defence score disagreed with a real commanded shot over this lane");
            }

            Lane(game,true);
            Require(rules.TrySet(GridField("highSight"),0,out var noBonus),"Missing level-range control");
            Lane(ScaleBattle(noBonus,map:host),false);
            Lane(ScaleBattle(rules,solo:true,map:host),false,scoped:true);
            Require(rules.TrySet(GridField("fog"),0,out var clear),"Missing clear visibility control");
            Lane(ScaleBattle(clear,map:host),true);
            UphillAndFlat();
            QuoteBid();
            Console.WriteLine("PASS downhill defence, level, uphill, blocked, fog and scoped weapon controls");

            void UphillAndFlat()
            {
                var v=game.View(0);
                var source=v.Units.Single(u=>u.Seat==0 && u.Kind==Hull.Tower);
                bool uphill=false,level=false;
                const int step=RidgeMap.ReliefPitch;
                for(int x=OriginX+Bank+step;x<OriginX+map.LandMargin && !(uphill && level);x+=step)
                for(int y=map.ShelfTop+step;y<map.Bottom && !(uphill && level);y+=step)
                {
                    int edge=x-gun.HalfX,tx=edge-gap;
                    int from=map.SupportGrade(x,y),to=map.SupportGrade(tx,y);
                    if(from>to || (from==to ? level : uphill) ||
                        !map.FireLine(edge,y,tx,y) || !map.FireLine(x,y,tx+1,y) ||
                        !map.Fits(new RidgeSite(0,0,Hull.Tower,x,y,scale:map.Scale))) continue;
                    var watch=source.Fork();
                    watch.X=x; watch.Y=y;
                    // A lawful spotter watches the lane. The one millimetre
                    // change can depend only on the elevation calculation.
                    var eyes=ScalePiece(Hull.Scout,edge-gap/2,y);
                    v.Layout=map;
                    v.Units=new[]{watch,eyes};
                    if(!RidgeVision.Current(v,tx,y) || !RidgeVision.Current(v,tx+1,y)) continue;
                    Require(!RidgeDefence.Covers(v,watch,tx,y) && RidgeDefence.Covers(v,watch,tx+1,y),
                        $"Uphill/flat tower radius mismatch, grade {from} to {to}");
                    if(from==to) level=true; else uphill=true;
                }
                Require(uphill && level,"Missing uphill or level tower boundary");
            }

            void QuoteBid()
            {
                const string key="Tower.rangeMm";
                int minimum=RidgeConfig.Setting(GridField(key)).Min;
                int distance=clear.Reach(Hull.Tower)*3/4;
                while(distance-gun.HalfX<=minimum) distance+=2*Clearance;
                Require(distance-gun.HalfX<=clear.Range(Hull.Tower),"No quote discriminates sampled tower lots");
                var d=ScaleBattle(clear,solo:true,map:host);
                d.Step();
                d.FundSiteBid();
                var chart=d.View(0).Layout;
                for(int x=OriginX+Bank+distance;x<OriginX+chart.LandMargin-distance;x+=RidgeMap.ReliefPitch)
                for(int y=chart.ShelfTop+RidgeMap.ReliefPitch;y<chart.Bottom;y+=RidgeMap.ReliefPitch)
                {
                    var tower=new RidgeSite(0,0,Hull.Tower,x,y,scale:chart.Scale);
                    var focus=(X:x+distance,Y:y);
                    var stand=tower.ToWorld(-tower.HalfX-tower.ServiceOffset,0);
                    if(x<chart.MainCourse(y) || !chart.Fits(tower) || !chart.FireLine(x+tower.HalfX,y,focus.X,y) ||
                        !RidgeConvoy.Fits(chart,Hull.Worker,stand.X,stand.Y) ||
                        !tower.WorkFrontage(chart).Contains(stand)) continue;
                    int worker=d.StageScaleActor(0,Hull.Worker,stand);
                    var before=d.ConstructionInput();
                    var bid=Duel.ConstructionBid(before,Hull.Tower,focus,(x,y));
                    Require(bid.HasValue && bid.Value.Unit==worker,"Clear future tower was never offered");
                    FutureTerm(d,key,minimum);
                    var after=d.ConstructionInput();
                    Require(after.FutureStats.Range(Hull.Tower)==minimum &&
                        before.FutureStats.Range(Hull.Tower)==clear.Range(Hull.Tower) &&
                        RidgeSiting.Probe(after,worker,Hull.Tower,x,y).Length==0 &&
                        !Duel.ConstructionBid(after,Hull.Tower,focus,(x,y)).HasValue &&
                        Duel.ConstructionBid(before,Hull.Tower,focus,(x,y)).HasValue,
                        "AI tower bid ignored the new weapon quote or changed a held report");
                    Console.WriteLine($"Tower proposal nominal={clear.Range(Hull.Tower)} gap={distance-gun.HalfX} quoted={minimum}");
                    return;
                }
                throw new InvalidOperationException("Missing tower quote fixture");
            }
        }
    }
}
