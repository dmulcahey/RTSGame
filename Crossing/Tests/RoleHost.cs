#nullable enable
using System;
using System.Collections.Generic;
using Crossing;

internal static partial class NetworkChecks
{
    // Shorten real walks, fabrication and hire times through the same preset
    // that the clients must agree to before committing. Keep commissioning,
    // escrow, collision, queues and refits on the ordinary player path.
    private static RidgeConfig RoleRules(bool fog)
    {
        var fields=RidgeConfig.Default.ToArray();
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

    private static RidgeMap RoleBoard()
    {
        var map=RidgeMap.Generate(68231,false).WithFrontier(true,true).WithWilds().WithCoast();
        Require(RidgeMap.TryBlueprint(map.Blueprint(),out var loaded) && loaded.Coastal &&
            loaded.Code==map.Code,"paired workshop coast did not reopen");
        return loaded;
    }

    // Both openings are private. Find a site and a pair of usable exits
    // from this player's public survey and visible contacts alone.
    private static RidgeSite RoleLot(DuelView v,int worker,Hull kind,Hull product)
    {
        var home=Headquarters(v);
        for(int r=17391;r<=50000;r+=3181)
        foreach(var (dx,dy) in new[]{(1,0),(-1,0),(0,-1),(0,1),(1,1),(1,-1),(-1,1),(-1,-1)})
        {
            var site=RidgeSiting.Site(v.Layout,0,v.Seat,kind,home.X+r*dx,home.Y+r*dy);
            if(RidgeSiting.InUse(v,site,worker) || site.Blocks(Actor(v,worker).X,Actor(v,worker).Y) ||
               RidgeSiting.Probe(v,worker,kind,site.X,site.Y)!="") continue;
            int doors=0;
            for(int slot=0;slot<4;slot++)
            {
                var p=RidgeConvoy.Door(site,product,slot);
                if(RidgeConvoy.Fits(v.Layout,product,p.X,p.Y) && ++doors==2) return site;
            }
        }
        throw new InvalidOperationException($"No reachable {kind} with exits for {product} on {v.Layout.Code} bank {v.Seat}");
    }

    private static void RoleOrders(RidgeMap map,RidgeConfig rules,Side west,Func<int,DuelView> view,
        Action<int,Directive> send,Action<Func<bool>,string> wait)
    {
        int cu=west==Side.Custodians ? 0 : 1, fs=1-cu;
        int[] seats={cu,fs};
        var workers=new int[2];
        var producers=new int[2];
        var actors=new int[2];
        var lots=new RidgeSite[2];
        Hull Site(int seat) => seat==cu ? Hull.Hall : Hull.Workshop;
        Hull Product(int seat) => seat==cu ? Hull.Cradle : Hull.Thimble;
        FieldOp Assignment(int seat) => seat==cu ? FieldOp.BridgeKit : FieldOp.Survey;
        int Target(int seat) => seat==cu ? producers[cu] : 0;
        Contact? Find(int seat,Hull kind) => Array.Find(view(seat).Units,c=>c.Seat==seat && c.Kind==kind);
        void Both(Func<int,bool> test,string label)
        {
            try { wait(()=>test(0) && test(1),label); }
            catch(Exception error) when(error is InvalidOperationException or TimeoutException)
            {
                string State(int seat)
                {
                    var v=view(seat);
                    var worker=Array.Find(v.Units,c=>c.Id==workers[seat]);
                    var producer=Find(seat,Site(seat));
                    return $"seat {seat} tick {v.Tick} worker {worker?.Id} {worker?.State} at {worker?.X}/{worker?.Y}" +
                        $" toward {worker?.TargetX}/{worker?.TargetY} held {worker?.RouteHeld}" +
                        $" foundation {worker?.FoundationId} build {producer?.BuildTicks} queue {producer?.QueueTicks}";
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
                v.KeepAlloy==0 && Array.TrueForAll(v.Units,c=>c.Seat==seat && c.Queued==0 &&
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
            var v=view(seat);
            var p=lots[seat]=RoleLot(v,workers[seat],Site(seat),Product(seat));
            Require(RidgeSiting.Ready(v,workers[seat],Site(1-seat))!="","foreign building preview");
            send(seat,new Directive(RidgeSiting.Action(Site(1-seat)),workers[seat],p.X,p.Y));
            send(1-seat,new Directive(RidgeSiting.Action(Site(seat)),workers[seat],p.X,p.Y));
            send(seat,new Directive(Maneuver.Train,Headquarters(v).Id,(int)Product(seat),-1));
        }
        Barrier();
        foreach(int seat in seats)
        {
            var v=view(seat);
            Require(!Actor(v,workers[seat]).Placement && v.Stock==rules.StartAlloy &&
                Headquarters(v).Queued==0,"wrong builder or invalid recruit changed a seat");
            var p=lots[seat];
            send(seat,new Directive(RidgeSiting.Action(Site(seat)),workers[seat],p.X,p.Y));
        }
        Both(s=>Actor(view(s),workers[s]).Placement,"missing specialist placement");
        foreach(int seat in seats)
        {
            var v=view(seat);
            var plan=Actor(v,workers[seat]);
            Require(plan.PlannedKind==Site(seat) && plan.PlannedX==lots[seat].X && plan.PlannedY==lots[seat].Y &&
                v.Stock==rules.StartAlloy-rules.Price(Site(seat)),"specialist footprint moved or debited incorrectly");
            PrivateView(view(1-seat));
        }
        Both(s=>Find(s,Site(s))?.BuildTicks==0,"specialist foundations did not finish");
        foreach(int seat in seats)
        {
            var v=view(seat);
            var site=Find(seat,Site(seat))!;
            producers[seat]=site.Id;
            Require(site.X==lots[seat].X && site.Y==lots[seat].Y &&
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
            Require(Array.Exists(rival.Units,c=>c.Id==h.Id)==!rules.Fog,"producer visibility");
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
            if(rules.Fog) Require(!Array.Exists(rival.Units,c=>c.Id==actors[seat]),"unseen specialist disclosed");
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

    // Regression from an actual two-client timeout on draw 1. Patrol #19
    // was parked on the preferred side of the workshop. An alternative
    // face is open. Keep both the patrol and the original payment in place.
    internal static void OccupiedWorkshopApproach()
    {
        var rules=RoleRules(true);
        var game=new Duel(Arena.Ridge,Side.FarShore,Side.Custodians,rules,false,RoleBoard(),1,worldScale:true);
        using var history=Scenario.Record(game,60,30);
        // Today's recommendation keeps the central ore lanes clear. Choose
        // the original patrol position explicitly through the deployment UI.
        Require(game.Apply(0,new Directive(Maneuver.FoundHome,19,-204282,8800,flags:OrderFlags.Exact)),
            "Could not restore the original occupied workshop approach");
        void Both(Maneuver action,int id,int x=0)
        {
            foreach(int seat in new[]{0,1})
                Require(game.Apply(seat,new Directive(action,id,x)),$"draw 1 {action} seat {seat}");
        }
        Both(Maneuver.Commit,1);
        game.Step();
        Both(Maneuver.Found,0,(int)WorksAction.Commission);
        Scenario.Advance(game,30);
        Both(Maneuver.Reserve,0,RidgeStanding.ReserveStep);
        game.Step();
        var before=RoundTrip(game.View(0));
        var guard=Actor(before,19);
        var build=new Directive(Maneuver.PlaceWorkshop,5,-204282,3309);
        int gap=RidgeScale.Gap(Hull.Worker,guard.Kind);
        Require(game.Tick==32 && guard.Kind==Hull.Patrol && guard.Seat==0 &&
            RidgeFleet.Obstructs(guard.X,guard.Y,-202482,8609,-202482,8609,gap) &&
            game.Apply(0,build) && game.Apply(1,new Directive(Maneuver.PlaceHall,6,199331,-31191)),
            "The original parked workshop approach was not reproduced");
        var paid=RoundTrip(game.View(0));
        Require(Actor(paid,5).Placement && paid.Stock==before.Stock-rules.Price(Hull.Workshop),
            "Missing workshop payment");
        Scenario.Until(game,600,()=>Array.Exists(game.View(0).Units,
            u=>u.Seat==0 && u.Kind==Hull.Workshop && u.BuildTicks==0),"Workshop with an occupied approach");
        var after=RoundTrip(game.View(0));
        var site=Array.Find(after.Units,u=>u.Seat==0 && u.Kind==Hull.Workshop)!;
        var parked=Actor(after,guard.Id);
        Require(site.X==build.X && site.Y==build.Y && after.Stock==paid.Stock &&
            (parked.X,parked.Y)==(guard.X,guard.Y),"Moved the site or parked patrol, or charged twice");
        var recorded=RecordedMatch.Decode(history.Capture().Encode());
        recorded.Verify();
        var resume=recorded.Fork(32);
        Scenario.Advance(resume,game.Tick-32);
        Require(game.SaveState().AsSpan().SequenceEqual(resume.SaveState()),"Workshop restore drift");
        Console.WriteLine($"PASS DL25 occupied workshop approach, original patrol and payment, tick {game.Tick}");
    }

    // Every private start pair must support the same script before handing
    // the draw to a real helper. No injected actors or unfiltered reports.
    internal static void RoleSurvey()
    {
        OccupiedWorkshopApproach();
        var map=RoleBoard();
        foreach(bool scaled in new[]{false,true})
        foreach(bool fog in new[]{false,true})
        {
            Side west=fog ? Side.FarShore : Side.Custodians;
            var rules=RoleRules(fog);
            int last=0;
            for(int start=0;start<RidgeMap.StartsPerBank*RidgeMap.StartsPerBank;start++)
            {
                var d=Scenario.Open(Arena.Ridge,west,fog ? Side.Custodians : Side.FarShore,rules,false,map,start,
                    freePlacement:true,worldScale:scaled);
                var orders=new[]{new Queue<Directive>(),new Queue<Directive>()};
                // Deliver one stream a few steps late. A negative control
                // cannot pass just because we read the pre-order frame.
                var lag=new int[2];
                void Send(int seat,Directive order)
                {
                    if(orders[seat].Count==0 && seat==start%2) lag[seat]=2;
                    orders[seat].Enqueue(order);
                }
                DuelView View(int seat)=>RoundTrip(d.View(seat));
                void WaitFor(Func<bool> test,string why)
                {
                    int limit=600;
                    while(!test())
                    {
                        if(--limit==0 || d.Winner!=-1)
                            throw new InvalidOperationException($"draw {start} tick {d.Tick} · {why}");
                        for(int seat=0;seat<2;seat++)
                        {
                            if(lag[seat]>0) {lag[seat]--;continue;}
                            while(orders[seat].TryDequeue(out var order)) d.Apply(seat,order);
                        }
                        if(d.BothReady && d.Winner<0) d.Step();
                    }
                }
                RoleOrders(map,rules,west,View,Send,WaitFor);
                last=Math.Max(last,d.Tick);
            }
            Console.WriteLine($"PASS DL25 paired survey {map.Code}, scaled {scaled}, {west} west, fog {fog}, every draw through tick {last}");
        }
    }

    internal static void RoleHost(string exe)
    {
        var map=RoleBoard();
        foreach(bool fog in new[]{false,true})
        {
            Side west=fog ? Side.FarShore : Side.Custodians;
            var rules=RoleRules(fog);
            using var host=new DuelSession(exe,west,Arena.Ridge,false,"127.0.0.1",rules,map);
            Wait(()=>{host.Poll();return host.Link?.Status=="Waiting for opponent";},"workshop lobby");
            using var guest=DuelSession.Join(fog ? Side.Custodians : Side.FarShore,host.Invite);
            var links=new[]{host.Link!,guest.Link!};
            Wait(()=>links[0].Latest!=null && links[1].Latest!=null,"workshop admission");
            RoleOrders(map,rules,west,s=>links[s].Latest!,
                (s,o)=>Require(links[s].Send(o),$"failed to send {o.Action} from {s}"),
                (test,why)=>Wait(test,why,20));
            Require(!links[1].Send(new Directive(Maneuver.Operate,1,(int)FieldOp.Deploy)),
                "new assignment accepted after the final result");
            Console.WriteLine($"PASS DL25 workshop pair {map.Code}, {west} west, fog {fog}, paid Cradle and Thimble actions");
        }
    }
}
