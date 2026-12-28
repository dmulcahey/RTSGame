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
        // A single search point used to send both attacking patrols down
        // one lane on these ordinary openings. Bring the first wave forward
        // with a legal preset so this needs just the first Watch decision.
        private static void InletApproaches()
        {
            int field=GridField("attackStrength");
            Require(RidgeConfig.Standard.TrySet(field,RidgeConfig.Setting(field).Min,out var rules),
                "Opening wave preset unavailable");
            foreach(var (seed,compact) in new[]{(-1241888511,false),(-76039,true)})
            {
                Require(RidgeMap.TryRollBoard(seed,compact,rules.CoverCount,null,out var map) && !map.TidalWalls.IsEmpty,
                    "Missing fresh inlet opening");
                var game=Scenario.Watch(Side.FarShore,rules,map,RidgeMap.StartsPerBank).WatchFixture;
                game.WatchTick(); // readiness
                game.WatchTick(); // simultaneous plans
                for(int seat=0;seat<RidgeCapacity.PairedSeats;seat++)
                {
                    var v=game.View(seat);
                    Require(v.Config.Fog && v.Layout.OpenMask==RidgeMap.OriginalPassages &&
                        !v.Units.Any(c=>v.Hostile(c.Seat)),"Expected an unopposed opening");
                    for(int span=0;span<v.Layout.SpanCount;span++)
                    {
                        if(!v.Layout.Open(span)) continue;
                        var exit=v.Layout.BridgeAnchor(span,1-v.BankOf(seat));
                        Require(v.Units.Any(c=>c.Seat==seat && c.Kind==Hull.Patrol && c.State==Work.Move &&
                            (c.TargetX,c.TargetY)==exit),$"Opening {seed} seat {seat} left crossing {span} unused");
                    }
                }
            }
        }

        private static void AIEngineeringChecks()
        {
            InletApproaches();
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
