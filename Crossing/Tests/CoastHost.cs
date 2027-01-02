#nullable enable
using System;
using System.IO;
using System.Linq;
using Crossing;

internal static partial class NetworkChecks
{
    // Use the public shoreline and the ordering seat's own report. Neither
    // opening coordinates nor a list of pre-approved plots is sent to the host.
    private static (ShoreSite Anchor,ShoreSite Neighbour) DockChoice(DuelView v,int worker)
    {
        var hand=Actor(v,worker);
        var map=v.Layout;
        int pad=v.HomePad;
        int lips=0,lots=0,neighbours=0,stands=0,disconnected=0,unrouted=0;
        var portals=map.ConvoyWalls(hand.Kind).Portals;
        bool Reach(ShoreSite p,out (int X,int Y) face)
        {
            var lot=RidgeSiting.Site(map,0,v.Seat,Hull.Dock,p.X,p.Y,p.Heading);
            foreach(var q in RidgeSiting.WorkFaces(map,lot))
            {
                stands++;
                if(portals?.Disconnected(map,hand.X,hand.Y,q.X,q.Y)==true)
                {
                    disconnected++;
                    continue;
                }
                if((hand.X,hand.Y)==q || Duel.FieldRoute(hand.X,hand.Y,q.X,q.Y,map,hand.Kind)==null)
                {
                    unrouted++;
                    continue;
                }
                face=q;
                return true;
            }
            face=default;
            return false;
        }

        // The survey's complete coast is available. Local mainland is a
        // preference; the current worker can reach other shores by open
        // crossings or dry routes on the seat's actual reported map.
        var candidates=map.Coast.Beaches(hand.X,hand.Y,dock:true)
            .DistinctBy(p=>(p.X,p.Y,p.Heading))
            .OrderByDescending(p=>map.MainlandAccess(pad,p.Service.X,p.Service.Y))
            .ThenBy(p=>(long)(p.X-hand.X)*(p.X-hand.X)+(long)(p.Y-hand.Y)*(p.Y-hand.Y));
        var deltas=new[]{(1,0),(0,1),(-1,0),(0,-1)};
        foreach(var a in candidates)
        {
            lips++;
            if(!DuelChecks.DockAvailable(v,worker,a)) continue;
            lots++;
            bool? reachable=null;
            (int X,int Y) first=default;
            foreach(var delta in deltas)
            {
                int x=a.X+delta.Item1,y=a.Y+delta.Item2;
                if(!map.Coast.TryDock(x,y,out var b,heading:a.Heading) ||
                    (b.X,b.Y,b.Heading)!=(x,y,a.Heading) || b.Region!=a.Region ||
                    !DuelChecks.DockAvailable(v,worker,b)) continue;
                neighbours++;
                reachable??=Reach(a,out first);
                if(reachable==false) break;
                if(!Reach(b,out var second)) continue;
                Console.WriteLine($"{map.Code} seat {v.Seat} pad {pad} worker {worker}: exact docks " +
                    $"({a.X},{a.Y}) and ({b.X},{b.Y}), region {a.Region}, heading {a.Heading}, " +
                    $"service faces {first} and {second}, home access " +
                    $"{map.MainlandAccess(pad,first.X,first.Y)}/{map.MainlandAccess(pad,second.X,second.Y)}");
                return (a,b);
            }
        }
        throw new InvalidOperationException(
            $"{map.Code} seat {v.Seat} pad {pad} worker {worker} at ({hand.X},{hand.Y}): " +
            $"no working one-millimetre dock pair; {lips} chart lips, {lots} supported unreserved launch lots, " +
            $"{neighbours} exact neighbouring lots, {stands} dry work faces, {disconnected} disconnected, " +
            $"{unrouted} without a route requiring travel.");
    }

    // Exercise packet validation separately from the native order receipts.
    // A remembered dock has collision geometry but no actor or private jobs.
    private static void CoastReceipt(DuelView source,ShoreSite lip)
    {
        var frame=RoundTrip(source);
        int last=frame.Remaining.Length-1;
        Require(last==frame.Layout.ResourceSlots-1 && frame.Layout.WetNode(last),"missing upper shoal");
        frame.Remaining[last]=7;
        Invalid(frame,"hidden shoal reported stock");
        frame.ObservedSeams=frame.ObservedSeams.With(last);
        Invalid(frame,"observation without the required position");

        // A worker may still be approaching a grove after losing sight.
        // Once stopped it must no longer carry that target.
        var cutting=RoundTrip(source);
        var worker=Opening(cutting,1);
        int grove=Enumerable.Range(0,RidgeFeature.WoodLimit)
            .First(i=>RidgeFeature.IsGrove(i) && RidgeFeature.Exists(cutting.Layout,i));
        { var updatedRow=cutting.Features[grove]; updatedRow.Seen=false; cutting.Features[grove]=updatedRow; }
        worker.State=Work.Fell;
        worker.AimSite=grove;
        Require(Actor(RoundTrip(cutting),worker.Id).AimSite==grove,"lost sight cancelled a valid felling receipt");
        worker.State=Work.Idle;
        Invalid(cutting,"worker retained a felling target after Stop");

        var memory=RoundTrip(source);
        const int id=5001;
        var dock=RidgeSiting.Site(memory.Layout,id,1-memory.Seat,Hull.Dock,lip.X,lip.Y,lip.Heading);
        memory.Layout=memory.Layout.WithSites(new[]{dock},memory.Layout.Supports);
        var prior=RoundTrip(memory);
        var site=prior.Layout.Structures.FirstOrDefault(s=>s.Id==id);
        Require(!prior.Units.Exists(c=>c.Id==id) && site.Kind==Hull.Dock &&
            site.SameOccupancy(dock) && DuelChecks.DockFootprint(prior.Layout,site,lip),
            "remembered dock lost its axes or disclosed a live contact");
        // Move the remembered centre by the same offset as an illegal
        // offshore lip, keeping the real dimensions and bearing intact.
        var sea=lip.At(1);
        var shifted=new RidgeSite(id,dock.Seat,Hull.Dock,dock.X+sea.X-lip.X,dock.Y+sea.Y-lip.Y,
            dock.Heading,memory.Layout.Scale);
        memory.Layout=memory.Layout.WithSites(new[]{shifted},memory.Layout.Supports);
        Invalid(memory,"invalid remembered dock centre");
    }

    // Exercise a real discovery before staging loss of sight on a detached
    // packet. An invented observation bit alone cannot disclose a position.
    private static void SurveyedShoal(DuelView source)
    {
        int last=source.Layout.SiteTotal-1;
        Require(source.Layout.WetNode(last) && source.Observed(last) && source.Remaining[last]>0,
            "open survey did not observe the upper shoal");
        var visible=RoundTrip(source);
        Require(visible.Layout.Site(last)==source.Layout.Site(last) &&
            visible.Remaining[last]==source.Remaining[last] && visible.SurveyTick(last)==visible.Tick,
            "upper shoal lost");
        int observedAt=visible.Tick;
        int advanced=checked(observedAt+1);
        visible.ObservedSeams=visible.ObservedSeams.With(last,false);
        Require(Enumerable.Range(0,visible.Passages.Length).Any(i=>visible.Passages[i].Seen &&
            visible.Passages[i].LastSeen==observedAt),"expected a currently seen crossing at the observed tick");
        visible.Tick=advanced;
        Invalid(visible,"writer accepted stale time for a currently observed crossing");
        StampPacket(visible,advanced);
        var survey=source.Layout.Survey;
        var remembered=RoundTrip(visible,preparedSurvey:survey);
        Require(!remembered.Observed(last) && remembered.SurveyTick(last)==observedAt &&
            remembered.Remaining[last]==visible.Remaining[last] &&
            remembered.Layout.Site(last)==visible.Layout.Site(last),"Dated shoal reading lost or reported live");

        // Corrupt exactly the last survey date in an otherwise valid packet.
        // This reaches the reader independently of the writer's date check.
        using var rows=new MemoryStream();
        using var readings=new BinaryWriter(rows);
        readings.Write(remembered.Remaining.Length);
        for (int i=0;i<remembered.Remaining.Length;i++)
        {
            readings.Write(remembered.Remaining[i]);
            readings.Write(remembered.Observed(i) ? remembered.Tick : remembered.SurveyTicks[i]);
        }
        readings.Flush();
        var block=rows.ToArray();
        Invalid(remembered,"reader accepted shoal sight from a future tick",writer=>
        {
            var packet=((MemoryStream)writer.BaseStream).ToArray();
            int at=packet.AsSpan().IndexOf(block);
            Require(at>0 && at==packet.AsSpan().LastIndexOf(block),"Ambiguous encoded survey dates");
            writer.BaseStream.Position=at+block.Length-sizeof(int);
            writer.Write(advanced+1);
        },preparedSurvey:survey);
        remembered.SurveyTicks[last]=advanced+1;
        Invalid(remembered,"writer accepted shoal sight from a future tick");
    }

    private static void DockOrders(DuelLink owner,DuelLink peer)
    {
        var initial=owner.Latest!;
        int worker=Opening(initial,1).Id;
        int alloy=initial.Config.Price(Hull.Dock),rare=initial.Config.RareCost(Hull.Dock);
        var (a,b)=DockChoice(initial,worker);
        CoastReceipt(initial,a);
        var sea=a.At(1);
        Require(Math.Abs(a.X-b.X)+Math.Abs(a.Y-b.Y)==1 && a.Heading==b.Heading,"not a one-millimetre shift");
        Require(alloy>0 && !initial.Layout.Coast.TryDock(sea.X,sea.Y,out _) &&
            owner.Send(new Directive(Maneuver.PlaceDock,worker,sea.X,sea.Y,a.Heading)) &&
            owner.Send(new Directive(Maneuver.Land,worker,a.X,a.Y)) &&
            owner.Send(new Directive(Maneuver.Train,Headquarters(initial).Id,(int)Hull.Skimmer)) &&
            owner.Send(new Directive(Maneuver.Reserve,0,RidgeStanding.ReserveStep,0)),"dock negative orders");
        Wait(()=>owner.Latest!.KeepAlloy==RidgeStanding.ReserveStep,"dock rejection barrier");
        var denied=owner.Latest!;
        Require(!Actor(denied,worker).Placement && denied.Stock==initial.Stock && denied.Rare==initial.Rare &&
            Headquarters(denied).Queued==0,"offshore building, invalid landing or land-based ship training accepted");

        foreach(var point in new[]{a,b})
        {
            var start=Actor(owner.Latest!,worker);
            Require(owner.Send(new Directive(Maneuver.PlaceDock,worker,point.X,point.Y,point.Heading)),"dock order");
            Wait(()=>Actor(owner.Latest!,worker).Placement,"dock reservation");
            var paid=owner.Latest!;
            var plan=Actor(paid,worker);
            Require(plan.State==Work.Build && plan.PlannedKind==Hull.Dock && plan.FoundationId==0 &&
                plan.PlannedX==point.X && plan.PlannedY==point.Y && plan.PlannedHeading==point.Heading &&
                !plan.RouteHeld && plan.PaidAlloy==alloy &&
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
            Wait(()=>
            {
                var current=owner.Latest!;
                var hand=Actor(current,worker);
                return current.Tick>remote.Tick && (hand.X,hand.Y)!=(start.X,start.Y);
            },"no builder travel after the foreign stop");
            Require(Actor(owner.Latest!,worker).Placement && owner.Latest!.Stock==paid.Stock,
                "foreign stop cancelled a dock");
            Require(owner.Send(new Directive(Maneuver.Stop,worker)),"owner dock cancellation");
            Wait(()=>!Actor(owner.Latest!,worker).Placement && owner.Latest!.Stock==initial.Stock &&
                owner.Latest!.Rare==initial.Rare,"dock escrow did not return");
        }
    }

    // A custom launch speed belongs only to a fresh Solo game.
    private static void TransitSolo(string exe)
    {
        const string address="127.0.0.1";
        var config=RidgeConfig.Standard;
        Require(RidgeMap.TryRollBoard(68231,false,config.CoverCount,null,out var survey),"Solo launch board");
        var rule=Duel.GuardProjectileSpeed;
        string Option(int speed) => "grounded."+rule.Key+"="+speed.ToString(System.Globalization.CultureInfo.InvariantCulture);
        Require(!DuelSession.ValidTransit(false,rule.Initial) &&
            !DuelSession.ValidTransit(true,rule.Min+1) &&
            !DuelSession.ReadTransit(true,null,Option(rule.Max),out _) &&
            !DuelSession.ReadTransit(true,survey,Option(rule.Max+rule.Step),out _) &&
            !DuelSession.ReadTransit(true,survey,Option(rule.Min-rule.Step),out _) &&
            !DuelSession.ReadTransit(true,survey,Option(rule.Min)+" ",out _) &&
            !DuelSession.ReadTransit(true,survey,"speed=1",out _) &&
            !DuelSession.ReadTransit(false,survey,Option(rule.Min),out _) &&
            !DuelSession.ReadTransit(true,survey,rule.Key+"="+rule.Min,out _) &&
            !DuelSession.ReadTransit(true,survey,"braced."+rule.Key+"="+rule.Min,out _) &&
            !DuelSession.ReadTransit(true,survey,"grounded."+Option(rule.Min),out _) &&
            !DuelSession.ReadTransit(true,survey,Option(rule.Min+1),out _) &&
            DuelSession.ReadTransit(true,survey,Option(rule.Min),out int lo) && lo==rule.Min &&
            DuelSession.ReadTransit(true,survey,Option(rule.Max),out int hi) && hi==rule.Max,
            "Solo speed boundary or retired pilot option");
        try
        {
            _=new DuelSession.GuardPilot(rule.Min+1);
            throw new Exception("Invalid Solo speed accepted");
        }
        catch(ArgumentOutOfRangeException) {}
        using var solo=new DuelSession(exe,Side.FarShore,Arena.Ridge,true,address,config,survey,
            pilot:new DuelSession.GuardPilot(rule.Min));
        WaitForHost(solo, link => link.Latest != null, "Solo Guard launch");
        var lobby=solo.Link!.Latest!;
        Require(lobby.Solo && lobby.Layout.Blueprint()==survey.Blueprint() &&
            lobby.GuardSpeedMmPerSecond==rule.Min &&
            lobby.Config.Equals(config) && lobby.ConfigRevision==0 && solo.Invite=="" &&
            solo.Link.Send(new Directive(Maneuver.Commit,1)),"Solo speed setting missing");
        Wait(() => solo.Link!.Latest?.Tick > 2, "Solo Guard start");
        var running=solo.Link.Latest!;
        Require(running.GuardSpeedMmPerSecond==rule.Min && running.Config.Equals(config),
            "Solo speed setting changed on commit");
        Scenario.ObserveOutcome("TransitSolo",new
        {
            running.Tick, running.Solo, running.GuardSpeedMmPerSecond, Board=running.Layout.Code,
            Survey=running.Layout.SurveyStamp
        },"RIDGE_FOCUS.NetworkChecks.Run.CoastHost");
        Console.WriteLine("PASS native Solo Guard launch, relief map, saved preset boundaries and actual progress");
    }

    internal static void CoastHost(string exe)
    {
        TransitSolo(exe);
        var values=RidgeConfig.Standard.ToArray();
        for(int i=0;i<values.Length;i++)
            if(RidgeConfig.Setting(i).Key is "startAlloy" or "startRare") values[i]=RidgeConfig.Setting(i).Max;
        Require(RidgeConfig.TryCreate(values,out var config),"coastal funding");
        // Only this survey can define the observation range. The
        // first unused bit is still representable and must be refused.
        var lean=RidgeMap.Generate(68231,false,config.CoverCount,expanded:false,rich:false);
        var control=Scenario.Open(Arena.Ridge,Side.FarShore,Side.Custodians,config,survey:lean);
        var frame=RoundTrip(control.View(0));
        Require(frame.Layout.SiteTotal<frame.Layout.ResourceSlots,"expected a reduced resource survey");
        frame.ObservedSeams=frame.ObservedSeams.With(frame.Layout.SiteTotal);
        Invalid(frame,"out-of-survey observation bit");
        foreach(bool compact in new[]{false,true})
        {
            var map=RidgeMap.Generate(68231,compact,config.CoverCount);
            Require(RidgeMap.TryBlueprint(map.Blueprint(),out var loaded) &&
                loaded.SameSurvey(map) && loaded.SiteTotal==loaded.ResourceSlots,"coastal save and load");
            using var host=new DuelSession(exe,Side.FarShore,Arena.Ridge,false,"127.0.0.1",config,loaded);
            WaitForLobby(host, "coastal host");
            using var guest=DuelSession.Join(Side.Custodians,host.Invite);
            var a=host.Link!;
            var b=guest.Link!;
            WaitForOpenings("coastal admission",a,b);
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
            var report=a.Latest!;
            Scenario.ObserveOutcome(compact ? "DockOrders/compact" : "DockOrders/wide",new
            {
                report.Tick, report.Winner, PeerWinner=b.Latest!.Winner, Board=report.Layout.Code,
                Survey=report.Layout.SurveyStamp
            },"RIDGE_FOCUS.NetworkChecks.Run.CoastHost");
            Console.WriteLine($"PASS {WireLabel} coastal native pair {map.Code}, both seats exact 1 mm dock shifts, hidden orders, payments and refunds");
        }
    }
}
