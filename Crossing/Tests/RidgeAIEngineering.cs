#nullable enable
using System;
using System.Linq;

namespace Crossing
{
    public sealed partial class Duel
    {
        internal void AIFirstCut()
        {
            using var edit = new Scenario.Edit(this);
            ChangeSpan(0,false);
            ObservePassages();
        }
    }

    public static partial class DuelChecks
    {
        // Bring the first wave forward with a legal preset. A distant
        // bridge starts with a local survey leg. Commissioning the Far
        // Shore shop used to invalidate a patrol's selected first leg.
        private static void InletApproaches()
        {
            static long Gap(long x,long y,long tx,long ty)=>(x-tx)*(x-tx)+(y-ty)*(y-ty);
            int field=GridField("attackStrength");
            Require(RidgeConfig.Standard.TrySet(field,RidgeConfig.Setting(field).Min,out var rules),
                "Opening wave preset unavailable");
            foreach(var (seed,compact) in new[]{(-1241888511,false),(-76039,true)})
            {
                Require(RidgeMap.TryRollBoard(seed,compact,rules.CoverCount,null,out var map) && !map.TidalWalls.IsEmpty,
                    "Missing fresh inlet opening");
                var game=Scenario.Watch(Side.FarShore,rules,map,RidgeMap.StartsPerBank).WatchFixture;
                game.WatchTick(); // readiness
                var ready=game.Recording!.Capture();
                var before=new[]{game.View(0),game.View(1)};
                game.WatchTick(); // simultaneous plans
                var orders=game.Recording!.Capture().Inputs;
                for(int seat=0;seat<RidgeCapacity.PairedSeats;seat++)
                {
                    var v=game.View(seat);
                    Require(v.Config.Fog && v.Layout.OpenMask==RidgeMap.OriginalPassages &&
                        !v.Units.Any(c=>v.Hostile(c.Seat)),"Expected an unopposed opening");
                    var guards=before[seat].Units.Where(c=>c.Seat==seat && c.Kind==Hull.Patrol).ToArray();
                    var marches=orders.Where(r=>r.Seat==seat && r.Origin==InputOrigin.Controller &&
                        r.Order.Action==Maneuver.March && guards.Any(c=>c.Id==r.Order.Unit)).ToArray();
                    var spans=Enumerable.Range(0,v.Layout.SpanCount).Where(v.Layout.Open).ToArray();
                    Require(marches.All(r=>r.Accepted) && marches.Select(r=>r.Order.Unit).Distinct().Count()>=spans.Length,
                        $"Opening {seed} seat {seat} missed or refused a patrol leg");
                    foreach(var r in marches)
                    {
                        var from=guards.Single(c=>c.Id==r.Order.Unit);
                        var to=Actor(game,seat,from.Id);
                        long sight=RidgeAdvance.Sight(before[seat],from.Kind);
                        Require(to.State==Work.Move && (from.X,from.Y)!=(to.X,to.Y) &&
                            Gap(from.X,from.Y,to.TargetX,to.TargetY)<=sight*sight &&
                            RidgeConvoy.Fits(v.Layout,to.Kind,to.TargetX,to.TargetY) &&
                            spans.Any(i=>{
                                var exit=v.Layout.BridgeAnchor(i,1-v.BankOf(seat));
                                return Gap(to.TargetX,to.TargetY,exit.X,exit.Y)<Gap(from.X,from.Y,exit.X,exit.Y);
                            }),$"Opening {seed} seat {seat} patrol {from.Id} failed to advance locally");
                    }

                    // One staged pair per deck so either ordering of the
                    // attacking ranks must use both exits within sight.
                    var near=Scenario.Fork(ready,ready.EndTick);
                    int bank=v.BankOf(seat);
                    int step=v.Layout.Scale.Gap(Hull.Patrol,Hull.Patrol);
                    foreach(int span in spans)
                    for(int rank=1;rank<=2;rank++)
                    {
                        int x=RidgeLayout.OriginX+(bank==0 ? -1 : 1)*rank*step;
                        TerrainStand(near,map,seat,Hull.Patrol,x,(int)Math.Round(map.SpanYAt(span,x)));
                    }
                    near.WatchTick();
                    var crossing=near.View(seat);
                    foreach(int span in spans)
                    {
                        var exit=crossing.Layout.BridgeAnchor(span,1-bank);
                        Require(crossing.Units.Any(c=>c.Seat==seat && c.Kind==Hull.Patrol && c.State==Work.Move &&
                            (c.TargetX,c.TargetY)==exit),$"Opening {seed} seat {seat} left crossing {span} unused");
                    }
                }
            }
        }

        // Staged dawn positions from the coastal expedition. A nearer
        // waypoint fits across each ridge, yet its approach fails. Keep
        // actual controllers and travel in this check. An accepted loop
        // or an idle crew would otherwise make refusals disappear too.
        private static void DetourLegs()
        {
            int attack=GridField("attackStrength"),weather=GridField("weatherTicks");
            var rules=Preset((attack,RidgeConfig.Setting(attack).Min),
                (weather,RidgeConfig.Setting(weather).Step));
            var map=RidgeMap.Generate(615,false);
            var game=Scenario.Open(Arena.Ridge,Side.FarShore,Side.Custodians,rules,false,map);
            game.Think(0);
            game.Think(1);
            game.Step();
            game.Think(0);
            game.Think(1);
            Advance(game,3*rules.WeatherTicks);
            var poses=new[]{
                (Seat:0,Id:TerrainStand(game,map,0,Hull.Scout,-661290,-352610)),
                (Seat:1,Id:TerrainStand(game,map,1,Hull.Patrol,903750,-415250)),
                (Seat:1,Id:TerrainStand(game,map,1,Hull.Patrol,896625,-422375))
            };
            // The next patrol's legal local leg ends on the settled
            // patrol in this pass. Both must break out, not queue forever.
            var stopped=Actor(game,1,poses[2].Id);
            int incoming=TerrainStand(game,map,1,Hull.Patrol,898750,-422375);
            Require(game.Apply(1,new Directive(Maneuver.March,incoming,stopped.X,stopped.Y)),
                "Missing incoming patrol leg");
            int start=game.Tick;
            var before=new[]{game.View(0),game.View(1)};
            foreach(var (seat,id) in poses)
            {
                var view=before[seat];
                var actor=view.Units.Single(u=>u.Id==id);
                int x=seat==0 ? -638670 : 890355,y=seat==0 ? -352610 : -423515;
                Require(RidgeConvoy.Fits(view.Layout,actor.Kind,x,y) &&
                    !game.Apply(seat,new Directive(Maneuver.March,id,x,y),out var result) &&
                    result.Reason==RidgeReason.Position,$"Missing obstructed survey leg for {id}");
            }
            // Eight normal plans give the slowest crew time to clear one
            // dawn sight radius, including its initial turn away from goal.
            for(int i=0;i<8;i++)
            {
                game.Think(0);
                game.Think(1);
                Advance(game,rules.ThinkTicks);
            }
            var history=game.Recording!.Capture();
            Require(history.Inputs.Any(r=>r.Tick==start && r.Seat==1 &&
                r.Origin==InputOrigin.Controller && r.Order.Action==Maneuver.March &&
                r.Order.Unit==incoming && r.Accepted && (r.Order.X,r.Order.Y)!=(stopped.X,stopped.Y)),
                $"Patrol {incoming} stayed on a settled ally's survey stop");
            foreach(var (seat,id) in poses)
            {
                var actor=Actor(game,seat,id);
                var origin=before[seat].Units.Single(u=>u.Id==id);
                long dx=actor.X-origin.X,dy=actor.Y-origin.Y,sight=RidgeAdvance.Sight(before[seat],actor.Kind);
                var legs=history.Inputs.Where(r=>r.Tick>=start && r.Seat==seat && r.Order.Unit==id &&
                    r.Origin==InputOrigin.Controller && r.Order.Action==Maneuver.March).ToArray();
                Require(legs.Length>0 && legs.All(r=>r.Accepted) && dx*dx+dy*dy>sight*sight,
                    $"Survey {map.Code} seat {seat} actor {id} refused or stalled after {legs.Length} orders");
            }
        }

        private static void AIEngineeringChecks()
        {
            InletApproaches();
            DetourLegs();
            for(int seat=0;seat<RidgeCapacity.PairedSeats;seat++)
            {
                int sign=seat==0 ? -1 : 1;
                int fee=seat==0 ? 60 : 80;
                var cfg=Preset((GridField("fog"),1),(GridField("thinkTicks"),15),
                    (GridField("startAlloy"),fee),(GridField("startingWorkers"),1),
                    (GridField("fs.repairBridge"),60),(GridField("cu.repairBridge"),80),
                    (GridField("fs.repairBridgeTicks"),60),(GridField("cu.repairBridgeTicks"),30));

                // The only witness covers the main span. An unseen loss of
                // the bypass must not produce a different decision or packet.
                var one=Match(cfg);
                var both=Match(cfg);
                foreach(var battle in new[]{one,both})
                {
                    battle.SpanFixture(seat,Hull.Worker,0,sign*13000);
                    if (battle==one) battle.AIFirstCut(); else battle.CutBoth();
                    battle.Step();
                    battle.Think(seat);
                }
                Require(both.View(seat).Layout.OpenMask==2 &&
                    both.View(seat).Units.All(c=>c.State!=Work.Engineer) &&
                    SeatPacket(both.View(seat)).SequenceEqual(SeatPacket(one.View(seat))),
                    "Bot acted on a hidden closure");

                var d=Match(cfg,true);
                int worker=d.SpanFixture(seat,Hull.Worker,0,sign*13000);
                d.SpanFixture(seat,Hull.Scout,1,sign*11000);
                d.CutBoth();
                d.Step();
                Require(d.View(seat).Layout.OpenMask==0,"Repair fixture requires two observed losses");
                d.Think(seat);
                var start=d.View(seat);
                var approach=start.Layout.Approach(0,seat);
                var actor=Actor(d,seat,worker);
                Require(start.Stock==0 && actor.State==Work.Engineer && actor.Span==0 &&
                    (actor.TargetX,actor.TargetY)==approach && actor.X!=approach.X &&
                    start.Passages[0].Builder==worker && start.Passages[0].Total==(seat==0 ? 60 : 30),
                    "Bot failed to reserve the nearby free worker and actual faction fee");
                int steps=0;
                while(!d.View(seat).Layout.Open(0) && ++steps<=150)
                {
                    d.Step();
                    if (d.View(seat).Layout.Open(0)) break;
                    d.Think(seat);
                    Require(d.View(seat).Passages[0].Builder==worker &&
                        d.View(seat).Units.Count(c=>c.State==Work.Engineer)==1,
                        "AI interrupted or duplicated paid restoration");
                }
                Require(d.View(seat).Layout.OpenMask==1 && At(Actor(d,seat,worker),approach) &&
                    Actor(d,seat,worker).State!=Work.Engineer && steps>start.Passages[0].Total,
                    "AI did not physically complete restoration");
            }

            // Saturated crews: retain five actual haul orders and issue
            // one normal recruit through the queue instead of retasking.
            var busy=Match(Preset((GridField("fog"),1),(GridField("thinkTicks"),15),
                (GridField("startAlloy"),100),(GridField("fs.repairBridge"),60),
                (GridField("Worker.alloy"),40),(GridField("startingWorkers"),5)),true);
            busy.SpanFixture(0,Hull.Scout,0,-11000);
            busy.SpanFixture(0,Hull.Scout,1,-11000);
            busy.CutBoth();
            int node=RidgeLayout.HomeNode(busy.View(0).HomePad);
            var workers=busy.View(0).Units.Where(c=>c.Seat==0 && c.Kind==Hull.Worker).ToArray();
            foreach(var w in workers) Order(busy,0,Maneuver.Gather,w.Id,node);
            busy.Step();
            busy.Think(0);
            Advance(busy,busy.Config.ThinkTicks);
            busy.Think(0);
            var jobs=Own(busy,0,Hull.Base).Jobs;
            Require(jobs.Length==1 && jobs[0].Kind==Hull.Worker && busy.View(0).Stock==60 &&
                workers.All(w=>Actor(busy,0,w.Id).NodeId==node),
                "Repair staffing poached a hauler or duplicated a paid recruit");
            Console.WriteLine("PASS filtered bot restoration, both banks, physical work and occupied workforce");
        }
    }
}
