#nullable enable
using System;
using System.Linq;
using Crossing;

internal static partial class NetworkChecks
{
    // Use the public shoreline and the ordering seat's own report. Neither
    // opening coordinates nor a list of pre-approved plots is sent to the host.
    private static ShoreSite DockChoice(DuelView v,int worker)
    {
        var coast=v.Layout.Coast ?? throw new InvalidOperationException("Missing shoreline");
        foreach(var edge in coast.Shores)
        {
            if(edge.Region!=v.Seat) continue;
            int first=RidgeCoast.DockHalf+317;
            for(int along=first;along<edge.Length-RidgeCoast.DockHalf;along+=3059)
            {
                var a=edge.At(along);
                var b=edge.At(along+1);
                if(coast.TryDock(a.X,a.Y,out _) && coast.TryDock(b.X,b.Y,out _) &&
                    RidgeSiting.Probe(v,worker,Hull.Dock,a.X,a.Y).Length==0 &&
                    RidgeSiting.Probe(v,worker,Hull.Dock,b.X,b.Y).Length==0) return a;
            }
        }
        throw new InvalidOperationException($"No reachable dock on bank {v.Seat} of {v.Layout.Code}");
    }

    // Exercise packet validation separately from the native order receipts.
    // A remembered dock has collision geometry but no actor or private jobs.
    private static void CoastReceipt(DuelView source,ShoreSite lip)
    {
        var frame=RoundTrip(source);
        int last=frame.Remaining.Length-1;
        Require(last==31 && frame.Layout.WetNode(last),"missing upper shoal");
        frame.Remaining[last]=7;
        Invalid(frame,"hidden shoal reported stock");
        frame.ObservedSeams|=1UL<<last;
        var visible=RoundTrip(frame);
        Require(visible.Observed(last) && visible.Remaining[last]==7,"upper shoal lost");
        frame.ObservedSeams|=1UL<<63;
        Invalid(frame,"out-of-survey observation bit");

        // A worker may still be approaching a grove after losing sight.
        // Once stopped it must no longer carry that target.
        var cutting=RoundTrip(source);
        var worker=Opening(cutting,1);
        int grove=RidgeFeature.Grove(cutting.Seat,0);
        { var updatedRow=cutting.Features[grove]; updatedRow.Seen=false; cutting.Features[grove]=updatedRow; }
        worker.State=Work.Fell;
        worker.AimSite=grove;
        Require(Actor(RoundTrip(cutting),worker.Id).AimSite==grove,"lost sight cancelled a valid felling receipt");
        worker.State=Work.Idle;
        Invalid(cutting,"worker retained a felling target after Stop");

        var memory=RoundTrip(source);
        const int id=5001;
        var dock=RidgeSiting.Site(memory.Layout,id,1-memory.Seat,Hull.Dock,lip.X,lip.Y);
        memory.Layout=memory.Layout.WithSites(new[]{dock},memory.Layout.Supports);
        var prior=RoundTrip(memory);
        var site=prior.Layout.Structures.FirstOrDefault(s=>s.Id==id);
        var box=lip.DockBounds;
        Require(!prior.Units.Exists(c=>c.Id==id) && site.Kind==Hull.Dock &&
            (site.X-site.HalfX,site.Y-site.HalfY,site.X+site.HalfX,site.Y+site.HalfY)==box,
            "remembered dock lost its axes or disclosed a live contact");
        var shifted=lip.At(1);
        memory.Layout=memory.Layout.WithSites(new[]{new RidgeSite(id,dock.Seat,Hull.Dock,shifted.X,shifted.Y)});
        Invalid(memory,"invalid remembered dock centre");
    }

    private static void DockOrders(DuelLink owner,DuelLink peer)
    {
        var initial=owner.Latest!;
        int worker=Opening(initial,1).Id;
        int alloy=initial.Config.Price(Hull.Dock),rare=initial.Config.RareCost(Hull.Dock);
        var a=DockChoice(initial,worker);
        CoastReceipt(initial,a);
        var sea=a.At(1);
        var b=a.At(0,1);
        Require(alloy>0 && !initial.Layout.Coast!.TryDock(sea.X,sea.Y,out _) &&
            owner.Send(new Directive(Maneuver.PlaceDock,worker,sea.X,sea.Y)) &&
            owner.Send(new Directive(Maneuver.Land,worker,a.X,a.Y)) &&
            owner.Send(new Directive(Maneuver.Train,Headquarters(initial).Id,(int)Hull.Skimmer)) &&
            owner.Send(new Directive(Maneuver.Reserve,0,RidgeStanding.ReserveStep,0)),"dock negative orders");
        Wait(()=>owner.Latest!.KeepAlloy==RidgeStanding.ReserveStep,"dock rejection barrier");
        var denied=owner.Latest!;
        Require(!Actor(denied,worker).Placement && denied.Stock==initial.Stock && denied.Rare==initial.Rare &&
            Headquarters(denied).Queued==0,"offshore building, invalid landing or land-based ship training accepted");

        foreach(var point in new[]{(X:a.X,Y:a.Y),b})
        {
            Require(owner.Send(new Directive(Maneuver.PlaceDock,worker,point.X,point.Y)),"dock order");
            Wait(()=>Actor(owner.Latest!,worker).Placement,"dock reservation");
            var paid=owner.Latest!;
            var plan=Actor(paid,worker);
            Require(plan.State==Work.Build && plan.PlannedKind==Hull.Dock && plan.FoundationId==0 &&
                plan.PlannedX==point.X && plan.PlannedY==point.Y && plan.PaidAlloy==alloy &&
                plan.PaidRare==rare && paid.Stock==initial.Stock-alloy && paid.Rare==initial.Rare-rare,
                "dock snapped, committed early or used the wrong price");
            int prior=peer.Latest!.KeepAlloy;
            int next=prior==0 ? RidgeStanding.ReserveStep : 0;
            Require(peer.Send(new Directive(Maneuver.Stop,worker)) &&
                peer.Send(new Directive(Maneuver.Reserve,0,next,0)),"foreign dock orders");
            Wait(()=>peer.Latest!.KeepAlloy==next && peer.Latest!.Tick>=paid.Tick,"foreign dock barrier");
            var remote=peer.Latest!;
            PrivateView(remote);
            Require(!remote.Units.Exists(c=>c.Id==worker || c.Kind==Hull.Dock) &&
                !remote.Layout.Structures.Any(s=>s.Kind==Hull.Dock),"undisclosed dock reservation");
            Wait(()=>owner.Latest!.Tick>remote.Tick,"foreign stop receipt");
            Require(Actor(owner.Latest!,worker).Placement && owner.Latest!.Stock==paid.Stock,
                "foreign stop cancelled a dock");
            Require(owner.Send(new Directive(Maneuver.Stop,worker)),"owner dock cancellation");
            Wait(()=>!Actor(owner.Latest!,worker).Placement && owner.Latest!.Stock==initial.Stock &&
                owner.Latest!.Rare==initial.Rare,"dock escrow did not return");
        }
    }

    // Use the local Solo launch contract and actual host. No invite or
    // historical map may turn a draft speed into a live rule change.
    private static void TransitSolo(string exe)
    {
        const string address="127.0.0.1";
        var config=RidgeConfig.Standard;
        var original=RidgeMap.Generate(68231,false,config.CoverCount).WithFrontier(true,true).WithCoast().WithBights();
        Require(!original.Relief && original.Playable(),"Original coastal launch board");
        var chart=original.WithCapes();
        Require(RidgeMap.TryRollBoard(68231,false,config.CoverCount,null,out var current) &&
            current.Estuary && current.SameSurvey(original.WithEstuary()),"Default coastal launch board");
        var rule=Duel.GuardProjectileSpeed;
        string Option(int speed) => rule.Key+"="+speed.ToString(System.Globalization.CultureInfo.InvariantCulture);
        Require(!DuelSession.ValidTransit(false,chart,rule.Initial) &&
            !DuelSession.ValidTransit(true,original,rule.Initial) &&
            !DuelSession.ValidTransit(true,null,rule.Initial) &&
            !DuelSession.ValidTransit(true,chart,rule.Min+1) &&
            !DuelSession.ReadTransit(true,chart,Option(rule.Max+rule.Step),out _,out _) &&
            !DuelSession.ReadTransit(true,chart,Option(rule.Min-rule.Step),out _,out _) &&
            !DuelSession.ReadTransit(true,chart,Option(rule.Min)+" ",out _,out _) &&
            !DuelSession.ReadTransit(true,chart,"speed=1",out _,out _) &&
            !DuelSession.ReadTransit(false,chart,Option(rule.Min),out _,out _) &&
            DuelSession.ReadTransit(true,chart,Option(rule.Max),out int hi,out var pilot) &&
            hi==rule.Max && pilot==RidgeCombatRules.Transit &&
            !DuelSession.ReadTransit(false,chart,"braced."+Option(rule.Max),out _,out _) &&
            !DuelSession.ReadTransit(true,chart,"braced.braced."+Option(rule.Max),out _,out _) &&
            !DuelSession.ReadTransit(true,original,"braced."+Option(rule.Max),out _,out _) &&
            DuelSession.ReadTransit(true,chart,"braced."+Option(rule.Min),out var lo,out pilot) &&
            lo==rule.Min && pilot==RidgeCombatRules.Braced &&
            !DuelSession.ReadTransit(false,chart,"grounded."+Option(rule.Min),out _,out _) &&
            !DuelSession.ReadTransit(true,original,"grounded."+Option(rule.Min),out _,out _) &&
            !DuelSession.ReadTransit(true,chart,"grounded.braced."+Option(rule.Min),out _,out _) &&
            !DuelSession.ReadTransit(true,chart,"grounded."+Option(rule.Min+1),out _,out _) &&
            DuelSession.ReadTransit(true,chart,"grounded."+Option(rule.Max),out hi,out pilot) &&
            hi==rule.Max && pilot==RidgeCombatRules.Grounded,"Solo pilot boundary");
        foreach(var invalid in new[]{(RidgeCombatRules.District,rule.Min),(RidgeCombatRules.Grounded,rule.Min+1)})
        {
            try
            {
                _=new DuelSession.GuardPilot(invalid.Item1,invalid.Item2);
                throw new Exception("Invalid Solo pilot accepted");
            }
            catch(ArgumentOutOfRangeException) {}
        }
        foreach(var (survey,profile) in new[]{(chart,RidgeCombatRules.Transit),(chart,RidgeCombatRules.Braced),
            (chart,RidgeCombatRules.Grounded),(current,RidgeCombatRules.Grounded)})
        {
            using var solo=new DuelSession(exe,Side.FarShore,Arena.Ridge,true,address,config,survey,
                pilot:new DuelSession.GuardPilot(profile,rule.Min));
            Wait(()=>{solo.Poll();return solo.Link?.Latest!=null;},"Solo Transit launch");
            var lobby=solo.Link!.Latest!;
            Require(lobby.Solo && lobby.Layout.Blueprint()==survey.Blueprint() && lobby.Layout.WorldScale &&
                lobby.CombatRules==profile && lobby.GuardSpeedMmPerSecond==rule.Min &&
                lobby.Config.Equals(config) && lobby.ConfigRevision==0 && solo.Invite=="" &&
                solo.Link.Send(new Directive(Maneuver.Commit,1)),"Solo pilot startup rule missing");
            Wait(()=>{solo.Poll();return solo.Link?.Latest?.Tick>2;},"Solo Transit start");
            var running=solo.Link.Latest!;
            Require(running.GuardSpeedMmPerSecond==rule.Min && running.CombatRules==profile &&
                running.Config.Equals(config),"Solo pilot setting changed on commit");
        }
        Console.WriteLine("PASS native Solo Guard launch, relief map, saved preset boundaries and actual progress");
    }

    internal static void CoastHost(string exe)
    {
        TransitSolo(exe);
        var values=RidgeConfig.Default.ToArray();
        for(int i=0;i<values.Length;i++)
            if(RidgeConfig.Setting(i).Key is "startAlloy" or "startRare") values[i]=RidgeConfig.Setting(i).Max;
        Require(RidgeConfig.TryCreate(values,out var config),"coastal funding");
        foreach(bool compact in new[]{false,true})
        {
            var map=RidgeMap.Generate(68231,compact).WithFrontier(true,true).WithWilds().WithCoast();
            Require(RidgeMap.TryBlueprint(map.Blueprint(),out var loaded) && loaded.Coastal &&
                loaded.BoardVersion==11 && loaded.SiteTotal==32,"coastal save and load");
            using var host=new DuelSession(exe,Side.FarShore,Arena.Ridge,false,"127.0.0.1",config,loaded);
            Wait(()=>{host.Poll();return host.Link?.Status=="Waiting for opponent";},"coastal host");
            using var guest=DuelSession.Join(Side.Custodians,host.Invite);
            var a=host.Link!;
            var b=guest.Link!;
            Wait(()=>a.Latest!=null && b.Latest!=null,"coastal admission");
            RidgePair(a.Latest!,b.Latest!);
            foreach(var v in new[]{a.Latest!,b.Latest!})
            {
                Require(v.Layout.Blueprint()==map.Blueprint() && v.Layout.FreePlacement && v.Config.Equals(config),
                    "coastal board agreement");
                for(int i=0;i<v.Remaining.Length;i++)
                    if(v.Layout.CoastNode(i)) Require(!v.Observed(i) && v.Remaining[i]==-1,"coastal opening leaked stock");
            }
            Require(a.Send(new Directive(Maneuver.Commit,1)) && b.Send(new Directive(Maneuver.Commit,1)),"coastal ready");
            Wait(()=>a.Latest!.Tick>0 && b.Latest!.Tick>0,"coastal play");
            DockOrders(a,b);
            DockOrders(b,a);
            Require(a.Send(new Directive(Maneuver.Concede)),"coastal concession");
            Wait(()=>a.Latest!.Winner==1 && b.Latest!.Winner==1,"coastal result");
            RidgePair(a.Latest!,b.Latest!);
            Console.WriteLine($"PASS {WireLabel} coastal native pair {map.Code}, both shores exact 1 mm dock shifts, hidden orders, payments and refunds");
        }
    }
}
