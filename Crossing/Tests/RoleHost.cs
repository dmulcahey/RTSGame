#nullable enable
using System;
using System.Linq;
using System.Collections.Generic;
using Crossing;

internal static partial class NetworkChecks
{
    // Shorten real walks, fabrication and hire times through the same preset
    // that the clients must agree to before committing. Keep commissioning,
    // escrow, collision, queues and refits on the ordinary player path.
    private static RidgeConfig RoleRules(bool fog)
    {
        var fields=RidgeConfig.Standard.ToArray();
        for(int i=0;i<fields.Length;i++)
        {
            var setting=RidgeConfig.Setting(i);
            fields[i]=setting.Key switch
            {
                "startAlloy" => 600,
                "worksSeat" or "buildPercent" or "Hall.ticks" or "Workshop.ticks" => setting.Min,
                "speedPercent" or "Worker.speedMm" => setting.Max,
                "Thimble.ticks" or "Cradle.ticks" => 60,
                "repairTicks" => 45,
                "fog" => fog ? 1 : 0,
                _ => fields[i]
            };
        }
        Require(RidgeConfig.TryCreate(fields,out var config),"invalid paired workshop preset");
        return config;
    }

    // The blueprint keeps public terrain separate from each duel's private
    // deployment and mutable observations.
    private static readonly Lazy<RidgeMap> roleSurvey=new(()=>
    {
        var map=RidgeMap.Generate(68231,false);
        Require(RidgeMap.TryBlueprint(map.Blueprint(),out var loaded) && loaded.Coast.Shores.Length>0 &&
            loaded.Code==map.Code,"paired workshop coast did not reopen");
        return loaded;
    });

    private static RidgeMap RoleBoard() => roleSurvey.Value;

    // A 68231 opening can fit a Hall near the builder but has no room
    // there for a Cradle to exit. Inspect the production doors farther out
    // and price a real walk from this report, including turns round obstacles.
    private static RidgeSite RoleLot(DuelView v,int worker,Hull kind,Hull product,out int walkTicks)
    {
        if(TryRoleLot(v,worker,kind,product,0,out var site,out walkTicks,out var detail)) return site;
        int quarter=RidgeHeading.QuarterTurn;
        var attempts=new List<string> { $"0: {detail}" };
        foreach(int heading in new[]{quarter,quarter/2,3*quarter/2})
        {
            if(TryRoleLot(v,worker,kind,product,heading,out site,out walkTicks,out detail)) return site;
            attempts.Add($"{heading}: {detail}");
        }
        throw new InvalidOperationException($"No reachable {kind} with exits for {product} on {v.Layout.Code} seat {v.Seat} pad {v.HomePad} · " +
            string.Join(" · ",attempts));
    }

    private static bool TryRoleLot(DuelView v,int worker,Hull kind,Hull product,int heading,
        out RidgeSite selected,out int walkTicks,out string detail)
    {
        var crew=Actor(v,worker);
        var map=v.Layout;
        bool Free(Hull hull,(int X,int Y) point) =>
            RidgeConvoy.Fits(map,hull,point.X,point.Y) &&
            !v.Units.Exists(c=>c.Id!=worker && c.Speed>0 && !RidgeStats.Marine(c.Kind) &&
                RidgeFleet.Obstructs(c.X,c.Y,point.X,point.Y,point.X,point.Y,map.Scale.Gap(hull,c.Kind)));
        // Leave room to put the opening patrol on a working face without
        // displacing the builder or moving the foundation.
        int apron=map.Scale.Service(Hull.Worker)+map.Scale.Gap(Hull.Worker,Hull.Patrol);
        const int pitch=2*RidgeLayout.Clearance;
        var doors=new List<(int X,int Y)>(RidgeSite.ExitCount);
        var faces=new List<(int X,int Y)>();
        int exitGap=map.Scale.Gap(product,Hull.Worker);
        int accepted=0, oneDoor=0, twoDoors=0, anySafeFace=0;
        for(int ring=1;ring*pitch<=8*RidgeHomestead.Radius;ring++)
        for(int dx=-ring;dx<=ring;dx++)
        for(int dy=-ring;dy<=ring;dy++)
        {
            if(Math.Abs(dx)!=ring && Math.Abs(dy)!=ring) continue;
            var site=RidgeSiting.Site(map,0,v.Seat,kind,crew.X+pitch*dx,crew.Y+pitch*dy,heading);
            if(site.Blocks(crew.X,crew.Y,apron) || RidgeSiting.Probe(v,worker,kind,site.X,site.Y,heading)!="" ||
                RidgeSiting.InUse(v,site,worker)) continue;
            accepted++;
            doors.Clear();
            for(int slot=0;slot<RidgeSite.ExitCount;slot++)
            {
                var door=RidgeConvoy.Door(site,product,slot);
                if(Free(product,door)) doors.Add(door);
            }
            if(doors.Count!=0) oneDoor++;
            if(doors.Count<2) continue;
            twoDoors++;
            // The ordinary build order chooses the stand and the worker
            // stays there after construction. A corner stand can obstruct
            // two doors on adjacent walls at once.
            faces.Clear();
            foreach(var p in RidgeSiting.WorkFaces(map,site))
                if(Free(Hull.Worker,p)) faces.Add(p);
            if(faces.Exists(p=>doors.TrueForAll(door=>
                RidgeFleet.Obstructs(p.X,p.Y,door.X,door.Y,door.X,door.Y,exitGap)))) continue;
            if(faces.Count!=0) anySafeFace++;
            foreach(var p in faces)
            {
                double mm;
                if(RidgeConvoy.Clear(map,Hull.Worker,crew.X,crew.Y,p.X,p.Y))
                    mm=Battlefield.Length(p.X-crew.X,p.Y-crew.Y);
                else
                {
                    // Skip disconnected ground before invoking the exact planner.
                    if(map.ConvoyWalls(Hull.Worker).Portals?.Disconnected(map,crew.X,crew.Y,p.X,p.Y)==true) continue;
                    var route=Duel.FieldRoute(crew.X,crew.Y,p.X,p.Y,map,Hull.Worker);
                    if(route==null) continue;
                    mm=RidgeStanding.RouteLength(crew.X,crew.Y,route);
                }
                walkTicks=checked((int)Math.Ceiling(mm*Duel.Rate/v.Config.Speed(Hull.Worker,v.Own)));
                selected=site;
                detail="";
                return true;
            }
        }
        selected=default;
        walkTicks=0;
        detail=$"{accepted} fit, {oneDoor} with an exit, {twoDoors} with at least two exits, {anySafeFace} with a non-obstructing frontage";
        return false;
    }

    private static void RoleOrders(RidgeMap map,RidgeConfig rules,Side west,Func<int,DuelView> view,
        Action<int,Directive> send,Action<Func<bool>,string,int> wait)
    {
        int cu=west==Side.Custodians ? 0 : 1, fs=1-cu;
        int[] seats={cu,fs};
        var workers=new int[2];
        var producers=new int[2];
        var actors=new int[2];
        var lots=new RidgeSite[2];
        int maxWalk=0;
        Hull Site(int seat) => seat==cu ? Hull.Hall : Hull.Workshop;
        Hull Product(int seat) => seat==cu ? Hull.Cradle : Hull.Thimble;
        FieldOp Assignment(int seat) => seat==cu ? FieldOp.BridgeKit : FieldOp.Survey;
        int Target(int seat) => seat==cu ? producers[cu] : 0;
        Contact? Find(int seat,Hull kind) => view(seat).Units.Find(c=>c.Seat==seat && c.Kind==kind);
        RidgeSite SurveyLot(int seat,out int walk)
        {
            var v=view(seat);
            var scout=Actor(v,workers[seat]);
            var home=(scout.X,scout.Y);
            bool Walk((int X,int Y) point,SeamMask? initial)
            {
                var current=view(seat);
                var observer=Actor(current,scout.Id);
                if((observer.X,observer.Y)==point)
                {
                    if(initial==null && observer.State!=Work.Idle)
                    {
                        send(seat,new Directive(Maneuver.Stop,scout.Id));
                        wait(()=>Actor(view(seat),scout.Id).State==Work.Idle,$"seat {seat} could not stop after scouting",0);
                    }
                    return true;
                }
                if(current.Units.Exists(c=>c.Id!=observer.Id && c.Health>0 && c.Speed>0 && !RidgeStats.Marine(c.Kind) &&
                    RidgeFleet.Obstructs(c.X,c.Y,point.X,point.Y,point.X,point.Y,current.Layout.Scale.Gap(observer.Kind,c.Kind)))) return false;
                var route=Duel.FieldRoute(observer.X,observer.Y,point.X,point.Y,current.Layout,observer.Kind);
                if(route==null) return false;
                double span=RidgeStanding.RouteLength(observer.X,observer.Y,route);
                int ticks=checked((int)Math.Ceiling(span*Duel.Rate/rules.Speed(observer.Kind,current.Own)));
                send(seat,new Directive(Maneuver.March,scout.Id,point.X,point.Y));
                wait(() =>
                {
                    var seen=view(seat);
                    var moving=Actor(seen,scout.Id);
                    return (moving.X,moving.Y)==point || initial is { } known && seen.Layout.DisclosedDeposits!=known;
                },$"seat {seat} could not inspect the proposed specialist lot from {point.X}/{point.Y}",ticks);
                return true;
            }

            var product=Product(seat);
            while(true)
            {
                v=view(seat);
                var lot=RoleLot(v,workers[seat],Site(seat),product,out walk);
                if(!rules.Fog) return lot;
                // Scout the footprint and the actual release area before
                // paying. An observed deposit can invalidate the proposal.
                var known=v.Layout.DisclosedDeposits;
                var points=new List<(int X,int Y)> { (lot.X,lot.Y) };
                for(int i=0;i<RidgeSite.ExitCount;i++)
                {
                    var door=RidgeConvoy.Door(lot,product,i);
                    if(RidgeConvoy.Fits(v.Layout,product,door.X,door.Y)) points.Add(door);
                }
                bool inspected=false;
                foreach(var point in points)
                {
                    inspected|=Walk(point,known);
                    if(view(seat).Layout.DisclosedDeposits!=known) break;
                }
                Require(inspected && Walk(home,null),$"seat {seat} could not inspect or leave the specialist lot");
                if(view(seat).Layout.DisclosedDeposits==known) return lot;
            }
        }
        void Both(Func<int,bool> test,string label,int walkTicks=0)
        {
            try { wait(()=>test(0) && test(1),label,walkTicks); }
            catch(Exception error) when(error is InvalidOperationException or TimeoutException)
            {
                string State(int seat)
                {
                    var v=view(seat);
                    var worker=v.Units.Find(c=>c.Id==workers[seat]);
                    var producer=Find(seat,Site(seat));
                    string clearance="";
                    if(producer is { State: Work.Blocked, BuildTicks: 0, Queued: >0 })
                    {
                        var site=new RidgeSite(producer);
                        Hull product=Product(seat);
                        string exits=string.Join(" ",Enumerable.Range(0,RidgeSite.ExitCount).Select(index=>
                        {
                            var p=RidgeConvoy.Door(site,product,index);
                            if(!RidgeConvoy.Fits(v.Layout,product,p.X,p.Y)) return $"{index}:terrain";
                            return $"{index}:"+string.Join(",",v.Units.Where(c=>c.Health>0 && c.Speed>0 &&
                                !RidgeStats.Marine(c.Kind) && RidgeFleet.Obstructs(c.X,c.Y,p.X,p.Y,p.X,p.Y,
                                    v.Layout.Scale.Gap(product,c.Kind))).Select(c=>c.Id));
                        }));
                        clearance=$" exits [{exits}]";
                    }
                    else if(worker is { Placement: true } && producer==null)
                    {
                        var site=lots[seat];
                        clearance=$" lot {site.X}/{site.Y}/{site.Heading} visible fit {v.Layout.Fits(site)}" +
                            $" occupied {RidgeSiting.InUse(v,site,worker.Id)} work distance {site.Distance(worker.X,worker.Y):F1}";
                    }
                    return $"seat {seat} tick {v.Tick} worker {worker?.Id} {worker?.State} at {worker?.X}/{worker?.Y}" +
                        $" toward {worker?.TargetX}/{worker?.TargetY} held {worker?.RouteHeld}" +
                        $" foundation {worker?.FoundationId} producer {producer?.Id} {producer?.State}" +
                        $" build {producer?.BuildTicks} jobs {producer?.Queued} queue {producer?.QueueTicks}" +
                        $" deploy {producer?.DeployTicks} paid {producer?.PaidAlloy}{clearance}";
                }
                throw new InvalidOperationException($"{error.Message} · {State(0)} · {State(1)}",error);
            }
        }
        void Operate(int seat,int actor,FieldOp op,int target=0) =>
            send(seat,new Directive(Maneuver.Operate,actor,(int)op,target));

        // A changed reserve acknowledges every preceding order on that seat's
        // stream. Also wait for both reports to reach the later receipt tick.
        int reserve=0;
        void Barrier()
        {
            reserve+=RidgeStanding.ReserveStep;
            foreach(int seat in seats) send(seat,new Directive(Maneuver.Reserve,0,reserve));
            Both(s=>view(s).KeepAlloy==reserve,"missing role order receipt");
            int tick=Math.Max(view(0).Tick,view(1).Tick);
            Both(s=>view(s).Tick>=tick,"unsynchronized role order receipts");
        }

        RidgePair(view(0),view(1));
        foreach(int seat in seats)
        {
            var v=view(seat);
            Require(v.Tick==0 && v.Plan==0 && v.Own==(seat==cu ? Side.Custodians : Side.FarShore) &&
                v.Config.Equals(rules) && v.Layout.Blueprint()==map.Blueprint() && v.Stock==rules.StartAlloy &&
                v.KeepAlloy==0 && v.Units.All(c=>c.Seat==seat && c.Queued==0 &&
                    !RidgeDesigns.Added(c.Kind) && c.Detail.Equals(default(FieldDetail))),
                "new role lobby retained a rival, plan, assignment or purchase");
            workers[seat]=Opening(v,1).Id;
            send(seat,new Directive(Maneuver.Commit,1));
        }
        Both(s=>view(s).Tick>0,"role match readiness");
        foreach(int seat in seats) send(seat,new Directive(Maneuver.Found,0,(int)WorksAction.Commission));
        Both(s=>view(s).HomeWorks.Online,"home works did not commission");

        foreach(int seat in seats)
        {
            lots[seat]=SurveyLot(seat,out int walk);
            maxWalk=Math.Max(maxWalk,walk);
        }
        foreach(int seat in seats)
        {
            var p=lots[seat];
            var v=view(seat);
            Require(RidgeSiting.Ready(v,workers[seat],Site(1-seat))!="","foreign building preview");
            send(seat,new Directive(RidgeSiting.Action(Site(1-seat)),workers[seat],p.X,p.Y,p.Heading));
            send(1-seat,new Directive(RidgeSiting.Action(Site(seat)),workers[seat],p.X,p.Y,p.Heading));
            send(seat,new Directive(Maneuver.Train,Headquarters(v).Id,(int)Product(seat),-1));
        }
        Barrier();
        foreach(int seat in seats)
        {
            var v=view(seat);
            Require(!Actor(v,workers[seat]).Placement && v.Stock==rules.StartAlloy &&
                Headquarters(v).Queued==0,"wrong builder or invalid recruit changed a seat");
            var p=lots[seat];
            send(seat,new Directive(RidgeSiting.Action(Site(seat)),workers[seat],p.X,p.Y,p.Heading));
        }
        Both(s=>Actor(view(s),workers[s]).Placement,"missing specialist placement");
        foreach(int seat in seats)
        {
            var v=view(seat);
            var plan=Actor(v,workers[seat]);
            Require(plan.PlannedKind==Site(seat) && plan.PlannedX==lots[seat].X && plan.PlannedY==lots[seat].Y &&
                plan.PlannedHeading==lots[seat].Heading &&
                v.Stock==rules.StartAlloy-rules.Price(Site(seat)),"specialist footprint moved or debited incorrectly");
            PrivateView(view(1-seat));
        }
        Both(s=>Find(s,Site(s))?.BuildTicks==0,"specialist foundations did not finish",maxWalk);
        foreach(int seat in seats)
        {
            var v=view(seat);
            var site=Find(seat,Site(seat))!;
            producers[seat]=site.Id;
            Require(site.X==lots[seat].X && site.Y==lots[seat].Y && site.Heading==lots[seat].Heading &&
                RidgeDesigns.Eligible(v,site,Product(seat))=="" && RidgeDesigns.Eligible(v,site,Product(1-seat))!="",
                "producer identity or owner preview");
            send(seat,new Directive(Maneuver.Train,site.Id,(int)Product(1-seat)));
            send(1-seat,new Directive(Maneuver.Train,site.Id,(int)Product(seat)));
            send(seat,new Directive(Maneuver.Train,site.Id,256+(int)Product(seat)));
        }
        Barrier();
        foreach(int seat in seats)
        {
            var v=view(seat);
            Require(Actor(v,producers[seat]).Queued==0 && v.Stock==rules.StartAlloy-rules.Price(Site(seat)),
                "foreign or truncated recruit accepted");
            send(seat,new Directive(Maneuver.Train,producers[seat],(int)Product(seat)));
        }
        Both(s=>Actor(view(s),producers[s]).Queued==1,"missing specialist job");
        foreach(int seat in seats)
        {
            var v=view(seat);
            var h=Actor(v,producers[seat]);
            var job=h.Jobs[0];
            Require(job.Kind==Product(seat) && job.Duration==rules.Duration(job.Kind) &&
                job.Alloy==rules.Price(job.Kind) && h.PaidAlloy==job.Alloy &&
                v.Stock==rules.StartAlloy-rules.Price(Site(seat))-job.Alloy,"wrong specialist quote");
            send(1-seat,new Directive(Maneuver.CancelJob,h.Id,job.Id));
            var rival=view(1-seat);
            PrivateView(rival);
            Require(rival.Units.Exists(c=>c.Id==h.Id)==!rules.Fog,"producer visibility");
        }

        Both(s=>Find(s,Product(s))!=null,"specialists did not clear their doors");
        foreach(int seat in seats)
        {
            actors[seat]=Find(seat,Product(seat))!.Id;
            send(seat,new Directive(Maneuver.Stop,actors[seat]));
        }
        Barrier();
        foreach(int seat in seats)
        {
            var v=view(seat);
            var actor=Actor(v,actors[seat]);
            string reason=RidgeActions.Need(v,actor,Assignment(seat),Target(seat));
            Require(reason=="",$"{Product(seat)} action unavailable at its own door · {reason}");
            Operate(1-seat,actor.Id,Assignment(seat),Target(seat));
            Operate(seat,actor.Id,Assignment(seat),producers[1-seat]);
            Operate(seat,actor.Id,(FieldOp)255,Target(seat));
            send(seat,new Directive(Maneuver.Operate,actor.Id,256+(int)Assignment(seat),Target(seat)));
        }
        Barrier();
        foreach(int seat in seats)
        {
            var d=Actor(view(seat),actors[seat]).Detail;
            Require(d.Mode==FieldOp.None && !d.Deployed && !d.Fitted,"foreign, invalid or wrong-target action applied");
            Operate(seat,actors[seat],Assignment(seat),Target(seat));
        }
        Both(s=>{
            var d=Actor(view(s),actors[s]).Detail;
            return d.Mode==Assignment(s) && d.Left<d.Total;
        },"missing specialist assignment");
        Barrier();
        foreach(int seat in seats)
        {
            var d=Actor(view(seat),actors[seat]).Detail;
            Require(d.Target==Target(seat) && d.Left>0 && d.Left<d.Total && d.Total>=rules.RepairTicks,
                "private action receipt lost");
            var rival=view(1-seat);
            PrivateView(rival);
            if(rules.Fog) Require(!rival.Units.Exists(c=>c.Id==actors[seat]),"unseen specialist disclosed");
            else
            {
                var publicPose=new FieldDetail { Mode=Assignment(seat), Deployed=d.Deployed };
                Require(Actor(rival,actors[seat]).Detail.Equals(publicPose),
                    "visible rival received hidden progress, identity or survey");
            }
            Operate(1-seat,actors[seat],FieldOp.StandDown);
        }
        Both(s=>s==cu ? Actor(view(s),actors[s]).Detail.Fitted : Actor(view(s),actors[s]).Detail.Deployed,
            "foreign interruption or missing completion");
        var scout=Actor(view(fs),actors[fs]);
        Require(scout.Detail.SurveyX==scout.X && scout.Detail.SurveyY==scout.Y,
            "Thimble did not certify its own position");
        send(cu,new Directive(Maneuver.Concede));
        Both(s=>view(s).Winner==fs,"paired workshop result");
        RidgePair(view(0),view(1));
        foreach(int seat in seats)
        {
            var v=view(seat);
            Require(v.Stock==rules.StartAlloy-rules.Price(Site(seat))-rules.Price(Product(seat)) &&
                v.Rare==rules.StartRare && Actor(v,producers[seat]).Queued==0 &&
                Actor(v,actors[seat]).Detail.Mode==FieldOp.None,"final role accounting");
            if(!rules.Fog)
            {
                var remote=Actor(view(1-seat),actors[seat]).Detail;
                Require(remote.SurveyX==0 && remote.SurveyY==0 && remote.Target==0 &&
                    (seat==cu ? remote.Fitted : remote.Deployed),"wrong final public posture");
            }
        }
    }

    // Use the opening's own accepted order to identify the preferred
    // approach. On a fresh copy of that draw, park a patrol there through
    // the normal deployment order. Only the worker's destination may change.
    internal static void OccupiedWorkshopApproach()
    {
        var rules=RoleRules(true);
        var game=new Duel(Arena.Ridge,Side.FarShore,Side.Custodians,rules,false,RoleBoard(),1);
        using var history=Scenario.Record(game,60,30);
        void Commission(Duel d)
        {
            void Both(Maneuver action,int id,int x=0)
            {
                foreach(int seat in new[]{0,1})
                    Require(d.Apply(seat,new Directive(action,id,x)),$"draw 1 {action} seat {seat}");
            }
            Both(Maneuver.Commit,1);
            d.Step();
            Both(Maneuver.Found,0,(int)WorksAction.Commission);
            Scenario.Advance(d,Duel.Rate);
            Both(Maneuver.Reserve,0,RidgeStanding.ReserveStep);
            d.Step();
        }
        var control=Scenario.Fork(history.Capture(),0);
        Commission(control);
        var west=control.View(0);
        var east=control.View(1);
        int builder=Opening(west,1).Id,opponent=Opening(east,1).Id;
        var lot=RoleLot(west,builder,Hull.Workshop,Hull.Thimble,out int walk);
        var hall=RoleLot(east,opponent,Hull.Hall,Hull.Cradle,out _);
        var build=new Directive(Maneuver.PlaceWorkshop,builder,lot.X,lot.Y,lot.Heading);
        Require(control.Apply(0,build),"Unobstructed workshop order");
        var preferred=Actor(control.View(0),builder);
        var guard=west.Units.Last(c=>c.Seat==0 && c.Kind==Hull.Patrol);
        Require(!preferred.RouteHeld && preferred.Placement &&
            game.Apply(0,new Directive(Maneuver.FoundHome,guard.Id,preferred.TargetX,preferred.TargetY,flags:OrderFlags.Exact)),
            $"Could not occupy the preferred workshop approach {preferred.TargetX}/{preferred.TargetY} with #{guard.Id}");
        Commission(game);
        var before=RoundTrip(game.View(0));
        var blocking=Actor(before,guard.Id);
        int gap=before.Layout.Scale.Gap(Hull.Worker,blocking.Kind);
        int began=game.Tick;
        DuelView paid;
        Contact parked;
        int paidTick;
        using(Scenario.TimedGameplay(game,"occupied-workshop-approach",casePrefix:"ROLE_SURVEY.OccupiedWorkshopApproach"))
        {
            Require(game.Tick==control.Tick && blocking.Kind==Hull.Patrol && blocking.Seat==0 &&
                RidgeFleet.Obstructs(blocking.X,blocking.Y,preferred.TargetX,preferred.TargetY,preferred.TargetX,preferred.TargetY,gap) &&
                game.Apply(0,build) && game.Apply(1,new Directive(Maneuver.PlaceHall,opponent,hall.X,hall.Y,hall.Heading)),
                "Occupied workshop approach was not reproduced");
            paid=RoundTrip(game.View(0),previous:before);
            var redirected=Actor(paid,builder);
            Require(redirected.Placement && !redirected.RouteHeld &&
                !RidgeFleet.Obstructs(blocking.X,blocking.Y,redirected.TargetX,redirected.TargetY,redirected.TargetX,redirected.TargetY,gap) &&
                paid.Stock==before.Stock-rules.Price(Hull.Workshop),"Missing alternate approach or workshop payment");
            paidTick=game.Tick;
            Scenario.Until(game,600+walk,()=>game.View(0).Units.Exists(u=>u.Seat==0 && u.Kind==Hull.Workshop && u.BuildTicks==0),"Workshop with an occupied approach");
            var after=RoundTrip(game.View(0),previous:paid);
            var site=after.Units.Find(u=>u.Seat==0 && u.Kind==Hull.Workshop)!;
            parked=Actor(after,guard.Id);
            Require(site.X==build.X && site.Y==build.Y && after.Stock==paid.Stock &&
                (parked.X,parked.Y)==(blocking.X,blocking.Y),"Moved the site or parked patrol, or charged twice");
        }
        var recorded=RecordedMatch.Decode(history.Capture().Encode());
        recorded.Verify();
        var resume=recorded.Fork(paidTick);
        Scenario.Advance(resume,game.Tick-paidTick);
        Require(game.SaveState().AsSpan().SequenceEqual(resume.SaveState()),"Workshop restore drift");
        Scenario.ObserveOutcome("occupied-workshop-approach",new { Patrol=parked.Id, Paid=before.Stock-paid.Stock,
            Started=began, Tick=game.Tick });
        Console.WriteLine($"PASS {WireLabel} occupied workshop approach, parked patrol #{guard.Id} and payment, tick {game.Tick}");
    }

    // Separate staged boundary control. Both Cradles and the registered
    // transit hall fit real ground. The paid pairs below remain unstaged.
    internal static void RotatedRamp(RidgeMap map)
    {
        var rules=RoleRules(true);
        var game=Scenario.Open(Arena.Ridge,Side.Custodians,Side.FarShore,rules,false,map,1,freePlacement:true);
        foreach(int seat in new[]{0,1})
            Require(game.Apply(seat,new Directive(Maneuver.Commit,1)),"rotated ramp admission");
        game.Step();
        var view=game.View(0);
        var crew=Opening(view,1);
        var ground=view.Layout;
        int limit=ground.Scale.Radius(Hull.Cradle)+RidgeActions.RampReach;
        const int pitch=2*RidgeLayout.Clearance;
        bool Free((int X,int Y) p) =>
            RidgeConvoy.Fits(ground,Hull.Cradle,p.X,p.Y) &&
            !view.Units.Exists(c=>c.Speed>0 && !RidgeStats.Marine(c.Kind) &&
                RidgeFleet.Obstructs(c.X,c.Y,p.X,p.Y,p.X,p.Y,ground.Scale.Gap(Hull.Cradle,c.Kind)));
        for(int ring=1;ring*pitch<=8*RidgeHomestead.Radius;ring++)
        for(int dx=-ring;dx<=ring;dx++)
        for(int dy=-ring;dy<=ring;dy++)
        {
            if(Math.Abs(dx)!=ring && Math.Abs(dy)!=ring) continue;
            var site=RidgeSiting.Site(ground,0,0,Hull.Hall,crew.X+pitch*dx,crew.Y+pitch*dy,
                RidgeHeading.QuarterTurn);
            if(!ground.Fits(site) || RidgeSiting.InUse(view,site,-1)) continue;
            bool Clear((int X,int Y) p)=>Free(p) && ground.Visible(site.X,site.Y,p.X,p.Y);
            int slot=Clear(RidgeConvoy.Door(site,Hull.Cradle,0)) ? 0 : 1;
            var door=RidgeConvoy.Door(site,Hull.Cradle,slot);
            int offset=site.LocalHalfY+limit+1;
            var beyond=site.ToWorld(0,offset);
            if(!Clear(beyond)) beyond=site.ToWorld(0,-offset);
            if(!Clear(door) || !Clear(beyond) ||
                RidgeFleet.Obstructs(door.X,door.Y,beyond.X,beyond.Y,beyond.X,beyond.Y,
                    ground.Scale.Gap(Hull.Cradle,Hull.Cradle))) continue;
            int target=game.StageScaleActor(0,Hull.Hall,(site.X,site.Y),site.Heading);
            int at=game.StageScaleActor(0,Hull.Cradle,door);
            int outOfRange=game.StageScaleActor(0,Hull.Cradle,beyond);
            int began=game.Tick;
            using var gameplay=Scenario.TimedGameplay(game,"rotated-ramp",casePrefix:"ROLE_SURVEY.RotatedRamp");
            game.Step();
            var own=RoundTrip(game.View(0));
            var rival=RoundTrip(game.View(1));
            var hall=Actor(own,target);
            var near=Actor(own,at);
            var far=Actor(own,outOfRange);
            var registered=new RidgeSite(hall);
            double nearDistance=registered.Distance(near.X,near.Y),farDistance=registered.Distance(far.X,far.Y);
            Require(registered.Heading==site.Heading && RidgeConvoy.Door(registered,Hull.Cradle,slot)==(near.X,near.Y) &&
                nearDistance<=limit && farDistance==limit+1 &&
                own.Layout.Visible(near.X,near.Y,hall.X,hall.Y) && own.Layout.Visible(far.X,far.Y,hall.X,hall.Y) &&
                !rival.Units.Exists(c=>c.Id==target || c.Id==at || c.Id==outOfRange),"rotated ramp geometry or disclosure");
            string Need(Contact c,int id)=>RidgeActions.Need(own,c,FieldOp.BridgeKit,id);
            bool Order(int actor,int id)=>game.Apply(0,new Directive(Maneuver.Operate,actor,(int)FieldOp.BridgeKit,id));
            int hidden=Headquarters(rival).Id;
            Require(own.ReportedContact(hidden)==null && Need(near,hidden)!="" &&
                Need(near,hidden)==Need(near,int.MaxValue) && !Order(at,hidden),"hidden civic target disclosed");
            Require(Need(far,target)!="" && !Order(outOfRange,target),"accepted a Cradle beyond the short face");
            Require(Need(near,target)=="" && Order(at,target),"refused a Cradle at the long-axis door");
            Scenario.Advance(game,rules.RepairTicks+1);
            var after=RoundTrip(game.View(0),previous:own);
            bool fitted=Actor(after,at).Detail.Fitted,farFitted=Actor(after,outOfRange).Detail.Fitted;
            Require(fitted && !farFitted,
                "rotated ramp order and completion disagree");
            Scenario.ObserveOutcome("rotated-ramp",new { Reach=limit, NearDistance=nearDistance, FarDistance=farDistance,
                Fitted=fitted, FarFitted=farFitted, Started=began, Tick=game.Tick });
            Console.WriteLine($"PASS {WireLabel} rotated Hall, registered door, hidden target and one mm beyond reach");
            return;
        }
        throw new InvalidOperationException($"No supported rotated ramp control on {map.Code}");
    }

    internal static void RoleSurvey() => Checks.RunFamilies("ROLE_SURVEY");

    internal static int RoleSurveyDrawCount() => RoleBoard().PairedDrawCount;

    internal static void RoleSurveyRotatedRamp() => RotatedRamp(RoleBoard());

    // These draws exposed physical deposits under proposed foundations or
    // exits. Re-run the same hidden world before the first legal observation.
    internal static IReadOnlyList<int> RecordedRoleDraws { get; } = Array.AsReadOnly(new[]{9,33,94,101,154,184,190,207,220});
    internal static string WorkshopRecipe(int draw) => $"workshop-fog-{draw}";
    internal sealed record WorkshopOpening(int Draw, int West, int East);

    internal static bool AtWorkshopOpening(Duel game, WorkshopOpening expected, int draw)
    {
        var map=RoleBoard();
        return expected.Draw==draw && !game.StagedSource && game.Tick==0 &&
            expected.West==map.PairedHome(draw,0) && expected.East==map.PairedHome(draw,1) &&
            game.View(0).HomePad==expected.West && game.View(1).HomePad==expected.East &&
            game.Config.Equals(RoleRules(true));
    }

    // Every private start pair must support the same script before handing
    // the draw to a real helper. No injected actors or unfiltered reports.
    internal static void RoleSurveyDraw(int start,bool fog)
    {
        var map=RoleBoard();
        if((uint)start>=map.PairedDrawCount) throw new ArgumentOutOfRangeException(nameof(start));
        Side west=fog ? Side.FarShore : Side.Custodians;
        var rules=RoleRules(fog);
        Duel d;
        if(fog && RecordedRoleDraws.Contains(start))
        {
            var (restored,expected)=Scenario.Situation.Load<WorkshopOpening>(WorkshopRecipe(start),startGameplay:false);
            Require(AtWorkshopOpening(restored,expected,start),"Recorded homes do not select the requested role draw");
            d=restored;
        }
        else d=Scenario.Open(Arena.Ridge,west,fog ? Side.Custodians : Side.FarShore,rules,false,map,start,
            freePlacement:true);
        var orders=new[]{new Queue<Directive>(),new Queue<Directive>()};
        // Deliver one stream a few steps late. A negative control cannot
        // pass just because we read the pre-order frame.
        var lag=new int[2];
        void Send(int seat,Directive order)
        {
            if(orders[seat].Count==0 && seat==start%2) lag[seat]=2;
            orders[seat].Enqueue(order);
        }
        var previous=new DuelView?[orders.Length];
        DuelView View(int seat)=>previous[seat]=RoundTrip(d.View(seat),previous:previous[seat],
            preparedSurvey:map.Survey);
        void WaitFor(Func<bool> test,string why,int walkTicks)
        {
            int limit=600+walkTicks;
            while(!test())
            {
                if(--limit==0 || d.Winner!=-1)
                    throw new InvalidOperationException($"draw {start} fog {fog} tick {d.Tick} · {why}");
                for(int seat=0;seat<2;seat++)
                {
                    if(lag[seat]>0) {lag[seat]--;continue;}
                    while(orders[seat].TryDequeue(out var order)) d.Apply(seat,order);
                }
                if(d.AllActiveSeatsReady && d.Winner<0) d.Step();
            }
        }
        DuelView result;
        using(Scenario.TimedGameplay(d,"paired-role-survey"))
        {
            RoleOrders(map,rules,west,View,Send,WaitFor);
            result=previous[0]!;
            Require(result.Tick==d.Tick && previous[1]?.Tick==d.Tick && d.Tick>0,
                "The role reports did not reach the same final authoritative tick");
        }
        Scenario.ObserveOutcome("paired-role-survey",new { Board=result.Layout.Code, Survey=result.Layout.SurveyStamp,
            Fog=result.Config.Fog, West=result.Own.ToString(), Draw=start, DrawCount=map.PairedDrawCount, Tick=d.Tick });
        Console.WriteLine($"PASS {WireLabel} paired survey {map.Code}, {west} west, fog {fog}, draw {start}/{map.PairedDrawCount} through tick {d.Tick}");
    }

    internal static void RoleHost(string exe)
    {
        var map=RoleBoard();
        foreach(bool fog in new[]{false,true})
        {
            Side west=fog ? Side.FarShore : Side.Custodians;
            var rules=RoleRules(fog);
            using var host=new DuelSession(exe,west,Arena.Ridge,false,"127.0.0.1",rules,map);
            WaitForLobby(host, "workshop lobby");
            using var guest=DuelSession.Join(fog ? Side.Custodians : Side.FarShore,host.Invite);
            var links=new[]{host.Link!,guest.Link!};
            WaitForOpenings("workshop admission",links);
            RoleOrders(map,rules,west,s=>links[s].Latest!,
                (s,o)=>Require(links[s].Send(o),$"failed to send {o.Action} from {s}"),
                (test,why,walkTicks)=>Wait(test,why,20+(walkTicks+Duel.Rate-1)/Duel.Rate));
            Require(!links[1].Send(new Directive(Maneuver.Operate,1,(int)FieldOp.Deploy)),
                "new assignment accepted after the final result");
            var report=links[0].Latest!;
            Scenario.ObserveOutcome(fog ? "RoleOrders/fog" : "RoleOrders/open",new
            {
                report.Tick, report.Winner, PeerWinner=links[1].Latest!.Winner,
                Board=report.Layout.Code, Survey=report.Layout.SurveyStamp, report.Config.Fog, West=report.Own.ToString()
            },"RIDGE_FOCUS.NetworkChecks.Run.RoleHost");
            Console.WriteLine($"PASS {WireLabel} workshop pair {map.Code}, {west} west, fog {fog}, paid Cradle and Thimble actions");
        }
    }
}
