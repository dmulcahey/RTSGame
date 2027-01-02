#nullable enable
using System;
using System.Linq;

namespace Crossing
{
    public sealed partial class Duel
    {
        internal void CutObservedSpans(params int[] slots)
        {
            using var edit = new Scenario.Edit(this);
            foreach(int slot in slots)
            {
                if(!CurrentPassages.PublicSpan(slot) || !CurrentPassages.Open(slot))
                    throw new ArgumentOutOfRangeException(nameof(slots),"Expected an open surveyed crossing");
                ChangeSpan(slot,false);
            }
            ObservePassages();
        }
    }

    public static partial class DuelChecks
    {
        // Use the real physical deck frame even on a skew crossing.
        private static (int X,int Y) DeckStation(RidgeMap map,int i,int along,int across=0)
        {
            var section=map.Spans[i];
            return (map.SpanX(i)+(int)Math.Round(section.Cos*along-section.Sin*across),
                map.SpanY(i)+(int)Math.Round(section.Sin*along+section.Cos*across));
        }

        private static int HomeLanding(DuelView v,int span)
        {
            var origin=v.Layout.Pad(v.HomePad);
            return RidgeBridgePermit.EndOf(v.Layout,span,origin.X,origin.Y);
        }

        // Bring the first wave forward with a legal preset. A distant
        // bridge starts with a local survey leg. Commissioning the Far
        // Shore shop used to invalidate a patrol's selected first leg.
        private static void InletApproaches()
        {
            static long Gap(long x,long y,long tx,long ty)=>(x-tx)*(x-tx)+(y-ty)*(y-ty);
            int field=GridField("attackStrength");
            Require(RidgeConfig.Standard.TrySet(field,RidgeConfig.Setting(field).Min,out var rules),
                "Opening wave preset unavailable");
            foreach(var (seed,compact) in new[]{(-1241888511,false),(615,true)})
            {
                Require(RidgeMap.TryRollBoard(seed,compact,rules.CoverCount,null,out var map) && !map.TidalWalls.IsEmpty,
                    "Missing fresh inlet opening");
                var pair=map.PairedHomes(0);
                int reverse=RidgeDeployment.PairedDraw(map,pair.Second,pair.First);
                var game=Scenario.Watch(Side.FarShore,rules,map,reverse).WatchFixture;
                game.WatchTick(); // readiness
                var ready=game.Recording!.Capture();
                var before=new[]{game.View(0),game.View(1)};
                game.WatchTick(); // simultaneous plans
                var orders=game.Recording!.Capture().Inputs;
                for(int seat=0;seat<RidgeCapacity.PairedSeats;seat++)
                {
                    var v=game.View(seat);
                    Require(v.Config.Fog && v.Layout.OpenMask==v.Layout.PublicMask &&
                        !v.Units.Any(c=>v.Hostile(c.Seat)),"Expected an unopposed opening");
                    var guards=before[seat].Units.Where(c=>c.Seat==seat && c.Kind==Hull.Patrol).ToArray();
                    var marches=orders.Where(r=>r.Seat==seat && r.Origin==InputOrigin.Controller &&
                        r.Order.Action==Maneuver.March && guards.Any(c=>c.Id==r.Order.Unit)).ToArray();
                    var spans=Enumerable.Range(0,v.Layout.SpanCount).Where(v.Layout.Open).ToArray();
                    Require(marches.All(r=>r.Accepted) && spans.Length>0 && marches.Select(r=>r.Order.Unit).Distinct().Count()>=Math.Min(2,spans.Length),
                        $"Opening {seed} seat {seat} missed or refused a patrol leg");
                    // An assigned home guard may head for a genuine muster
                    // berth. Keep it out of the outbound patrol count.
                    var home=new RidgeSite(Own(game,seat,Hull.Base));
                    var outbound=new System.Collections.Generic.HashSet<int>();
                    foreach(var r in marches)
                    {
                        var from=guards.Single(c=>c.Id==r.Order.Unit);
                        var to=Actor(game,seat,from.Id);
                        long sight=RidgeAdvance.Sight(before[seat],from.Kind);
                        // Check the accepted order as well as the resulting
                        // goal. A short first stride on a kilometre-long
                        // command is not a local survey decision.
                        Require(to.State==Work.Move && (from.X,from.Y)!=(to.X,to.Y) &&
                            Gap(from.X,from.Y,r.Order.X,r.Order.Y)<=sight*sight &&
                            Gap(from.X,from.Y,to.TargetX,to.TargetY)<=sight*sight &&
                            RidgeConvoy.Fits(v.Layout,to.Kind,to.TargetX,to.TargetY),
                            $"Opening {seed} seat {seat} patrol {from.Id} missed its local step "+
                            $"from {from.X},{from.Y} via {r.Order.X},{r.Order.Y} to {to.X},{to.Y} "+
                            $"state {to.State}, goal {to.TargetX},{to.TargetY}, sight {sight} mm");
                        if(Enumerable.Range(0,RidgeLayout.BerthCount).Any(n=>home.Muster(n)==(to.TargetX,to.TargetY))) continue;
                        Require(spans.Any(i=>{
                            var exit=v.Layout.BridgeAnchor(i,1-HomeLanding(v,i));
                            return Gap(to.TargetX,to.TargetY,exit.X,exit.Y)<Gap(from.X,from.Y,exit.X,exit.Y);
                        }),$"Opening {seed} seat {seat} patrol {from.Id} failed to advance toward an open crossing");
                        outbound.Add(from.Id);
                    }
                    Require(outbound.Count>=Math.Min(2,spans.Length),$"Opening {seed} seat {seat} left too few outward patrols");

                    // Use two genuine positions per sampled approach. A
                    // roster has no obligation to deploy on every open span.
                    var near=Scenario.Fork(ready,ready.EndTick);
                    int step=v.Layout.Scale.Gap(Hull.Patrol,Hull.Patrol)+2;
                    var staged=new System.Collections.Generic.List<(int Id,int Span,int X,int Y)>();
                    foreach(int span in spans)
                    {
                        int sign=HomeLanding(v,span)==0 ? -1 : 1;
                        var p=DeckStation(v.Layout,span,sign*step);
                        var q=DeckStation(v.Layout,span,sign*2*step);
                        if(v.Layout.Spans[span].Length<4*step || !near.OpenProjectStand(Hull.Patrol,p.X,p.Y) ||
                            !near.OpenProjectStand(Hull.Patrol,q.X,q.Y)) continue;
                        foreach(var point in new[]{p,q})
                            staged.Add((TerrainStand(near,v.Layout,seat,Hull.Patrol,point.X,point.Y),span,point.X,point.Y));
                        if(staged.Count==4) break;
                    }
                    Require(staged.Count>=2,"No supported public patrol pair on "+v.Layout.Code);
                    near.WatchTick();
                    var crossing=near.View(seat);
                    long radius=RidgeAdvance.Sight(crossing,Hull.Patrol);
                    foreach(int span in staged.Select(row=>row.Span).Distinct())
                    {
                        var exit=crossing.Layout.BridgeAnchor(span,1-HomeLanding(crossing,span));
                        bool Advanced((int Id,int Span,int X,int Y) from)
                        {
                            if(from.Span!=span) return false;
                            var unit=Actor(near,seat,from.Id);
                            long remaining=Gap(from.X,from.Y,exit.X,exit.Y);
                            return unit.State==Work.Move && !unit.RouteHeld &&
                                Gap(unit.X,unit.Y,exit.X,exit.Y)<remaining &&
                                Gap(from.X,from.Y,unit.TargetX,unit.TargetY)<=radius*radius &&
                                (remaining<=radius*radius ? (unit.TargetX,unit.TargetY)==exit :
                                    Gap(unit.TargetX,unit.TargetY,exit.X,exit.Y)<remaining &&
                                    RidgeConvoy.Clear(crossing.Layout,unit.Kind,from.X,from.Y,unit.TargetX,unit.TargetY));
                        }
                        Require(staged.Any(Advanced),$"Opening {seed} seat {seat} left crossing {span} unused");
                    }
                }
            }
        }

        // The hull fits on the other side of a cliff but has no approach.
        // Locate one such ledge on this survey and leave room for a full
        // sight step inland. The actual order must independently refuse it.
        private static (int X,int Y,int TX,int TY,int Step) StrandedLedge(Duel game,int seat,Hull kind,int ranks)
        {
            var v=game.View(seat);
            var map=v.Layout;
            var origin=map.Pad(v.HomePad);
            int sight=RidgeAdvance.Sight(v,kind);
            int step=map.Scale.Gap(kind,kind)+1;
            int reach=sight-step*(ranks-1);
            int pitch=RidgeMap.ReliefPitch;
            foreach(var cliff in map.CliffWalls.ToArray().OrderBy(c=>Math.Abs(c.L-origin.X)+Math.Abs(c.T-origin.Y)))
            foreach(int sign in new[]{-1,1})
            {
                int y=(cliff.T+cliff.B)/2;
                int tx=sign<0 ? cliff.R+pitch : cliff.L-pitch;
                if(!map.Contains(tx,y,sight) ||
                    !map.CliffBank(tx-sign*2*pitch,y) || !map.CliffBank(tx,y+2*pitch) ||
                    !map.CliffBank(tx,y-2*pitch) || !RidgeConvoy.Fits(map,kind,tx,y)) continue;
                int x=tx+sign*reach;
                int rear=x+sign*step*(ranks-1);
                if(!RidgeConvoy.Clear(map,kind,x,y,rear,y) ||
                    !RidgeConvoy.Clear(map,kind,x,y,x,y+sight) ||
                    !game.OpenProjectStand(kind,x,y) || !game.OpenProjectStand(kind,rear,y) ||
                    Duel.FieldRoute(x,y,tx,y,map,kind)!=null) continue;
                return (x,y,tx,y,sign*step);
            }
            throw new Exception($"Missing inaccessible ledge for {kind} on {map.Code}");
        }

        // Stage dawn positions on the real map, keeping the
        // actual controllers and travel in this check. An accepted loop
        // or an idle crew would otherwise make refusals disappear too.
        private static void DetourLegs()
        {
            int attack=GridField("attackStrength"),weather=GridField("weatherTicks");
            var rules=Preset((attack,RidgeConfig.Setting(attack).Min),
                (weather,RidgeConfig.Setting(weather).Step));
            var map=RidgeMap.Reference;
            var game=Scenario.Open(Arena.Ridge,Side.FarShore,Side.Custodians,rules,false,map);
            game.Think(0);
            game.Think(1);
            game.Step();
            game.Think(0);
            game.Think(1);
            Advance(game,3*rules.WeatherTicks);
            var west=StrandedLedge(game,0,Hull.Scout,1);
            var east=StrandedLedge(game,1,Hull.Patrol,3);
            var poses=new[]{
                (Seat:0,Id:TerrainStand(game,map,0,Hull.Scout,west.X,west.Y)),
                (Seat:1,Id:TerrainStand(game,map,1,Hull.Patrol,east.X,east.Y)),
                (Seat:1,Id:TerrainStand(game,map,1,Hull.Patrol,east.X+east.Step,east.Y))
            };
            // The next patrol's legal local leg ends on the settled
            // patrol in this pass. Both must break out, not queue forever.
            var stopped=Actor(game,1,poses[2].Id);
            int incoming=TerrainStand(game,map,1,Hull.Patrol,east.X+2*east.Step,east.Y);
            Require(game.Apply(1,new Directive(Maneuver.March,incoming,stopped.X,stopped.Y)),
                "Missing incoming patrol leg");
            int start=game.Tick;
            var before=new[]{game.View(0),game.View(1)};
            foreach(var (seat,id) in poses)
            {
                var view=before[seat];
                var actor=view.Units.Single(u=>u.Id==id);
                int x=seat==0 ? west.TX : east.TX,y=seat==0 ? west.TY : east.TY;
                Require(RidgeConvoy.Fits(view.Layout,actor.Kind,x,y) &&
                    !game.Apply(seat,new Directive(Maneuver.March,id,x,y),out var result) &&
                    result.Reason==RidgeReason.Position,$"Missing obstructed survey leg for {id}");
            }
            // Allow one sight step, a full reversal around a cliff and
            // another forward leg at each hull's actual movement speed.
            // Require net displacement. A loop with accepted orders fails.
            var attempts=poses.Select(p=>{
                var v=before[p.Seat];
                var origin=v.Units.Single(c=>c.Id==p.Id);
                long sight=RidgeAdvance.Sight(v,origin.Kind);
                int budget=(int)Math.Ceiling(3.0*sight*Rate/origin.Speed);
                return (p.Seat,p.Id,origin,sight,budget);
            }).ToArray();
            var advanced=new System.Collections.Generic.HashSet<int>();
            while(advanced.Count<attempts.Length)
            {
                game.Think(0);
                game.Think(1);
                Advance(game,rules.ThinkTicks);
                foreach(var (seat,id,origin,sight,budget) in attempts)
                {
                    if(advanced.Contains(id)) continue;
                    var actor=Actor(game,seat,id);
                    long dx=actor.X-origin.X,dy=actor.Y-origin.Y;
                    if(dx*dx+dy*dy>sight*sight) advanced.Add(id);
                    else Require(game.Tick-start<budget,$"Survey {map.Code} seat {seat} actor {id} stalled at {actor.X},{actor.Y}");
                }
            }
            var history=game.Recording!.Capture();
            Require(history.Inputs.Any(r=>r.Tick==start && r.Seat==1 &&
                r.Origin==InputOrigin.Controller && r.Order.Action==Maneuver.March &&
                r.Order.Unit==incoming && r.Accepted && (r.Order.X,r.Order.Y)!=(stopped.X,stopped.Y)),
                $"Patrol {incoming} stayed on a settled ally's survey stop");
            foreach(var (seat,id) in poses)
            {
                var legs=history.Inputs.Where(r=>r.Tick>=start && r.Seat==seat && r.Order.Unit==id &&
                    r.Origin==InputOrigin.Controller && r.Order.Action==Maneuver.March).ToArray();
                Require(legs.Length>0 && legs.All(r=>r.Accepted),
                    $"Survey {map.Code} seat {seat} actor {id} refused a detour among {legs.Length} orders");
            }
        }

        private static void AIEngineeringChecks()
        {
            InletApproaches();
            DetourLegs();
            var survey=PassageBoard(m=>m.PublicCount>=2,"isolated and observed public repairs",firstSeed:0)
                .WithPrivateDeposits();
            for(int seat=0;seat<RidgeCapacity.PairedSeats;seat++)
            {
                int fee=seat==0 ? 60 : 80;
                var cfg=Preset((GridField("fog"),1),(GridField("thinkTicks"),15),
                    (GridField("startAlloy"),fee),(GridField("startingWorkers"),1),
                    (GridField("fs.repairBridge"),60),(GridField("cu.repairBridge"),80),
                    (GridField("fs.repairBridgeTicks"),60),(GridField("cu.repairBridgeTicks"),30));

                // Same private deposit draw and crew, different unseen loss.
                var one=CrossingMatch(survey,cfg);
                var both=CrossingMatch(survey,cfg);
                var open=one.View(seat);
                var map=open.Layout;
                var sites=Enumerable.Range(0,map.PublicCount).Where(i=>!open.Passages[i].Seen).ToArray();
                Require(sites.Length>=2,"Need two unobserved crossings");
                int primary=-1;
                (int X,int Y) start=default,approach=default;
                foreach(int i in sites)
                {
                    int end=HomeLanding(open,i);
                    var face=CrewStand(map,i,end);
                    var x=face.X+(end==0 ? -1 : 1)*map.Scale.Service(Hull.Worker);
                    if(!one.OpenProjectStand(Hull.Worker,x,face.Y) ||
                        !RidgeConvoy.Clear(map,Hull.Worker,x,face.Y,face.X,face.Y) ||
                        !map.FireLine(x,face.Y,map.SpanX(i),map.SpanY(i)) ||
                        Battlefield.Length(x-map.SpanX(i),face.Y-map.SpanY(i))>cfg.Sight(Hull.Worker)) continue;
                    primary=i; start=(x,face.Y); approach=face; break;
                }
                Require(primary>=0,"No visible and supported approach");
                var hidden=sites.Where(i=>i!=primary).OrderByDescending(i=>
                    Battlefield.Length(map.SpanX(i)-start.X,map.SpanY(i)-start.Y)).First();
                foreach(var battle in new[]{one,both})
                {
                    TerrainStand(battle,map,seat,Hull.Worker,start.X,start.Y);
                    if(battle==one) battle.CutObservedSpans(primary);
                    else battle.CutObservedSpans(primary,hidden);
                    battle.Step();
                    battle.Think(seat);
                }
                var report=both.View(seat);
                bool sameReports=SeatPacket(report).SequenceEqual(SeatPacket(one.View(seat)));
                Require(report.Layout.OpenMask==map.PublicMask.Without(primary) && report.Passages[primary].Seen &&
                    !report.Passages[hidden].Seen &&
                    report.Units.All(c=>c.State!=Work.Engineer || c.Span==primary) &&
                    sameReports,"Bot acted on a hidden closure");

                // With complete information this player knows every public
                // option is lost. Choose the nearby worker and pay exactly once.
                Require(cfg.TrySet(GridField("fog"),0,out var clear),"No disclosed repair control");
                var d=CrossingMatch(survey,clear,true);
                int worker=TerrainStand(d,map,seat,Hull.Worker,start.X,start.Y);
                d.CutPublicSpans();
                d.Step();
                Require(d.View(seat).Layout.OpenMask.IsEmpty,"Not all public losses observed");
                string predicate=$"AIEngineeringChecks/seat-{seat}";
                int began=d.Tick;
                using var gameplay=Scenario.TimedGameplay(d,predicate);
                d.Think(seat);
                var pending=d.View(seat);
                var actor=Actor(d,seat,worker);
                Require(pending.Stock==0 && actor.State==Work.Engineer && actor.Span==primary &&
                    (actor.TargetX,actor.TargetY)==approach && !At(actor,approach) &&
                    pending.Passages[primary].Builder==worker &&
                    pending.Passages[primary].Total==cfg.BridgeTicks(pending.Own,false),
                    "Bot failed to reserve the nearby free worker and actual faction fee");
                int steps=0;
                int budget=pending.Passages[primary].Total+OrderedTravelTicks(d,seat,worker,approach)+Rate;
                while(!d.View(seat).Layout.Open(primary) && ++steps<=budget)
                {
                    d.Step();
                    if(d.View(seat).Layout.Open(primary)) break;
                    d.Think(seat);
                    Require(d.View(seat).Passages[primary].Builder==worker &&
                        d.View(seat).Units.Count(c=>c.State==Work.Engineer)==1,
                        "AI interrupted or duplicated paid restoration");
                }
                Require(d.View(seat).Layout.OpenMask==PassageSet.Only(primary) && At(Actor(d,seat,worker),approach) &&
                    Actor(d,seat,worker).State!=Work.Engineer && steps>pending.Passages[primary].Total,
                    "AI did not physically complete restoration");
                var complete=d.View(seat);
                ObserveFocusEngineering(nameof(AIEngineeringChecks),predicate,new { Seat=seat,Primary=primary,HiddenSpan=hidden,
                    Hidden= !report.Passages[hidden].Seen,Observed=report.Passages[primary].Seen,
                    SameReports=sameReports,
                    Debit=fee-pending.Stock,Quote=pending.Passages[primary].Total,
                    Builder=actor.Id,AtApproach=At(Actor(d,seat,worker),approach),
                    Reopened=complete.Layout.Open(primary),Started=began,Ended=d.Tick });
            }

            // Dedicated haulers keep their existing delivery jobs. Empty
            // discretionary gatherers also bid on clearing a coastal apron
            // after isolation, which is a separate transport response.
            var busy=CrossingMatch(survey,Preset((GridField("fog"),0),(GridField("thinkTicks"),15),
                (GridField("startAlloy"),100),(GridField("fs.repairBridge"),60),
                (GridField("Worker.alloy"),40),(GridField("startingWorkers"),5)),true);
            busy.CutPublicSpans();
            int node=RidgeLayout.HomeNode(busy.View(0).HomePad);
            var workers=busy.View(0).Units.Where(c=>c.Seat==0 && c.Kind==Hull.Worker).ToArray();
            foreach(var w in workers) Order(busy,0,Maneuver.Gather,w.Id,node);
            busy.Step();
            foreach(var w in workers) Order(busy,0,Maneuver.Duty,w.Id,(int)Duty.Alloy);
            var staffed=busy.View(0);
            var hq=staffed.Units.Single(c=>c.Seat==0 && c.Kind==Hull.Base);
            Require(staffed.Layout.OpenMask.IsEmpty && workers.Length==RidgeLayout.SlotCount &&
                workers.All(w=>staffed.ReportedContact(w.Id) is { Duty:Duty.Alloy,State:Work.Gather } hand && hand.NodeId==node) &&
                RidgeRecruitment.From(staffed).Check(hq,Hull.Worker)==Standby.Ready &&
                staffed.Stock==staffed.Config.BridgePrice(staffed.Own,false)+staffed.Config.Price(Hull.Worker),
                "Need committed alloy haulers and a funded recruit after observed crossing loss");
            busy.Think(0);
            Advance(busy,busy.Config.ThinkTicks);
            busy.Think(0);
            var jobs=Own(busy,0,Hull.Base).Jobs;
            Require(jobs.Length==1 && jobs[0].Kind==Hull.Worker && busy.View(0).Stock==60 &&
                workers.All(w=>Actor(busy,0,w.Id).NodeId==node),
                "Repair staffing poached a hauler or duplicated a paid recruit");
            Console.WriteLine("PASS filtered bot restoration, both seats, physical work and occupied workforce");
        }
    }
}
