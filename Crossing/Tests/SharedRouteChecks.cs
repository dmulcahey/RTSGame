#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using Crossing;
using static Crossing.RidgeLayout;
using static DrillScenarios;
using Box=System.ValueTuple<int,int,int,int>;
using Path=System.Collections.Generic.Stack<(int X,int Y)>;

namespace Crossing
{
    public static partial class DuelChecks
    {
        internal static void OwnedSkimmerRoute()
        {
            // Reuse the clear approach and bank from FleetChecks.
            var board=RidgeMap.Generate(68231,false).WithFrontier(true,true)
                .WithWilds(RidgeMap.FeederVersion).WithCoast();
            var game=new Duel(Arena.Ridge,Side.FarShore,Side.Custodians,survey:board,worldScale:false);
            Require(game.Apply(0,Ready) && game.Apply(1,Ready),"Skimmer admission");
            var slip=FleetShore(game.View(0).Layout,0);
            int dock=game.FleetActor(0,Hull.Dock,(slip.X,slip.Y));
            int boat=game.FleetActor(0,Hull.Skimmer,slip.At(35000),loaded:true);
            game.CheckSkimmerRoute(boat,dock,slip);
        }
    }

    public sealed partial class Duel
    {
        private static void RequireOwnedRoute(Action search,string label)
        {
            try { search(); }
            catch(InvalidOperationException ex) when(ex.Message=="A route search still owns the match columns.") { return; }
            throw new InvalidOperationException(label+" silently used detached route storage");
        }

        internal void CheckSkimmerRoute(int id,int dock,ShoreSite slip)
        {
            var boat=Find(id)!;
            var map=View(boat.Seat).Layout;
            Path? Preview(int seat) =>
                RidgeFleet.Route(map,boat.MapX,boat.MapY,slip.Berth.X,slip.Berth.Y,seat);
            SkimReturn(boat);
            Require(boat.Receiver==dock && boat.Path!=null && boat.Path.SequenceEqual(new[]{slip.Exit,slip.Berth}),
                "Skimmer lost its final straight approach");
            using(var held=new Battlefield.RouteStorage.Lease(Navigation))
            {
                Require(Preview(0)!.SequenceEqual(boat.Path!) && Preview(1)==null,"Changed dock permissions or turns");
                RequireOwnedRoute(()=>SkimReturn(boat),"Skimmer");
            }
        }

        internal void CheckDeliveryRoutes(int id,(int X,int Y) goal)
        {
            var worker=Find(id)!;
            int seat=worker.Seat,node=HomeNode(homePads[seat]);
            var here=(X:worker.MapX,Y:worker.MapY);
            var map=PassagePlan(worker,here.X,here.Y);
            var report=View(seat);
            var before=MatchRecording.Fingerprint(this);
            var live=new RuleQuery(this,seat);
            var preview=new RuleQuery(report);
            var contact=HarvestContact(worker);
            Path? Receiver()
            {
                if(!TryReceiver(worker,node,SlotCount/2,here.X,here.Y,out int site,out var dest,out var path,out double distance))
                    return null;
                Require(site>0 && path!=null && path.Last()==dest &&
                    distance==RidgeStanding.RouteLength(here.X,here.Y,path),"Changed delivery choice or route price");
                return path;
            }

            // A straight chute entry exercises the turn scratch independently
            // of any corner search. Three consecutive points run north.
            int radius=Scale.Gap(Hull.Sifter,Hull.Thimble);
            var source=new Contact(Scale){WorldScale=true,Seat=seat,Kind=Hull.Sifter,
                X=here.X,Y=here.Y-((int)Math.Ceiling(Math.Sqrt(2)*radius)+2)};
            var carrier=new Contact(Scale){WorldScale=true,Seat=seat,Kind=Hull.Thimble,X=here.X,Y=here.Y+1};
            var chute=RidgeConvoy.Door(new RidgeSite(source,bank:BankOf(seat)),carrier.Kind,3);
            Path? Enter(RidgeHarvestFacts facts) => facts.Approach(map,carrier,source,chute.X,chute.Y,null);
            var haul=HarvestFacts(seat);
            var shown=new RidgeHarvestFacts(report);
            var route=Receiver();
            Require(route is {Count:>1} && route.SequenceEqual(FieldRoute(here.X,here.Y,
                route.Last().X,route.Last().Y,map)!),"Receiver lost the ordered path around the cut");
            var delivery=Enter(haul);
            Require(delivery!=null && delivery.SequenceEqual(new[]{here,chute}),"Reversed or lost chute arrival");
            var across=live.WorkerRoute(map,contact,goal.X,goal.Y);
            Require(across is {Count:>1} && SafeTripFrom(worker,here,goal)==
                SafeTrip(worker,map.Route(here.X,here.Y,goal.X,goal.Y),here.X,here.Y),"Standing safety changed");

            // Every live consumer must actually acquire this match's columns.
            // A preview can run even when the match has an outstanding reader.
            using(var held=new Battlefield.RouteStorage.Lease(Navigation))
            {
                RequireOwnedRoute(()=>Receiver(),"Receiver");
                RequireOwnedRoute(()=>SafeTripFrom(worker,here,goal),"Standing");
                RequireOwnedRoute(()=>live.WorkerRoute(map,contact,goal.X,goal.Y),"Rule");
                RequireOwnedRoute(()=>haul.Approach(map,contact,null,goal.X,goal.Y,null),"Haul");
                RequireOwnedRoute(()=>Enter(haul),"Chute");
                Require(preview.WorkerRoute(map,contact,goal.X,goal.Y)!.SequenceEqual(across!) &&
                    shown.Approach(map,contact,null,goal.X,goal.Y,null)!.SequenceEqual(across!) &&
                    Enter(shown)!.SequenceEqual(delivery!),"Detached routes borrowed or changed live turns");
            }
            Require(Receiver()!.SequenceEqual(route!) && MatchRecording.Fingerprint(this).SequenceEqual(before),
                "Pricing a trip changed the active order or simulation state");
        }
    }

    public static partial class Battlefield
    {
        [ThreadStatic] internal static int RouteCopies,RouteBuilds,RouteUses;
        [ThreadStatic] internal static int SectorBuilds,SectorUses,PortalCount;
        static partial void PortalVisits(int visits) => PortalCount+=visits;
        static partial void SectorWork(bool built)
        {
            if(built) SectorBuilds++;
            else SectorUses++;
        }
        static partial void RouteCopied() => RouteCopies++;
        static partial void RouteGuided(bool built)
        {
            if(built) RouteBuilds++;
            RouteUses++;
        }
        internal static void ColdRoutes()
        {
            recent=null;
            RouteCopies=RouteBuilds=RouteUses=0;
            SectorBuilds=SectorUses=PortalCount=0;
        }
    }
}

internal static class SharedRouteChecks
{
    // One bank, well clear of the river. Use the same symmetric fork,
    // slalom and parked enclosure as the staged navigation trials.
    private const int X=OriginX-92000;

    internal static void Run()
    {
        var map=RidgeMap.Reference.AtScale().WithSites(Array.Empty<RidgeSite>());
        try
        {
            Batches(map);
            Sectors(map);
            Invalidation(map);
            Passages();
            Scenario.Isolated(()=>OwnedRoutes(map));
            Scenario.Isolated(DuelChecks.OwnedSkimmerRoute);
        }
        finally { Battlefield.ColdRoutes(); }
        Console.WriteLine("PASS sector corridors, exact retries, forward ties, private stacks and authorized geometry");
    }

    // No previous edges, paths or distance fields can help the reference.
    // Mutate every returned path as a mover would, including on a cache hit.
    private static void Pair(string label,int count,Func<int,Path?> query)
    {
        var expected=new Path?[count];
        for(int i=0;i<count;i++)
        {
            Battlefield.ColdRoutes();
            expected[i]=query(i);
        }
        Battlefield.ColdRoutes();
        for(int i=0;i<count;i++)
        {
            var actual=query(i);
            Require(expected[i] is { } path ? actual!=null && actual.SequenceEqual(path) : actual==null,
                $"Changed ordered path for {label} request {i}");
            actual?.Clear();
        }
    }

    private static void Batches(RidgeMap map)
    {
        var walls=Enumerable.Range(0,10).Select(i=>(X+i*1000-5000,i%2==0?-4400:-500,
            X+i*1000-4600,i%2==0?500:4400)).ToArray();
        Path? Travel(int i,int y=0,List<Box>? traffic=null) =>
            Battlefield.Route(X-7100+(i%3)*.25,i*19-600,X+6500,y,traffic,map,walls,halfX:0,halfY:0);
        const int batch=64;
        Pair("common",batch,i=>Travel(i));
        Require(Battlefield.RouteBuilds==1 && Battlefield.RouteUses>1 && Battlefield.RouteCopies==0,
            "Common goal did not reuse its reverse distances");
        Pair("repeat",batch,i=>Travel(i%3));
        Require(Battlefield.RouteCopies>=batch-4,"Repeated starts did not reuse forward results");
        Pair("distinct",batch,i=>Travel(i,i*5));
        Require(Battlefield.RouteBuilds==0 && Battlefield.RouteCopies==0,
            "One-off destinations built or reused a field");
        var prison=new List<Box> { (X+6000,-610,X+7100,-510),(X+6000,510,X+7100,610),
            (X+6000,-610,X+6100,610),(X+7000,-610,X+7100,610) };
        Pair("enclosed",batch,i=>Travel(i,traffic:prison));
        Require(Battlefield.RouteUses>1 && Travel(0,traffic:prison)==null && Travel(0,traffic:prison)==null &&
            Battlefield.RouteCopies>0,"Sealed goal failed to share reachability or a negative answer");
        prison[2]=prison[3];
        Require(Travel(0,traffic:prison)!=null,"Reopened goal retained a stale negative answer");

        // Repeat boxes to put the known equal-cost witness in the larger
        // graph. Raw reverse successors pick (X-12,28), changing the first turn.
        Box[] fork={ (X-20,20,X-20,20),(X+20,-20,X+20,-20),(X-20,-20,X+20,20) };
        var repeated=Enumerable.Repeat(fork,4).SelectMany(row=>row).ToArray();
        Path? Fork(int i)=>Battlefield.Route(X-100-i,0,X+100,0,null,map,repeated,halfX:0,halfY:0);
        Pair("forward tie",batch,Fork);
        Require(Battlefield.RouteUses>1 && Fork(0)?.Peek()==(X-28,-28),"Reverse successor owned a forward tie");
        Pair("outside precision envelope",batch,i=>Battlefield.Route(-(double)(1L<<55)-i*16,0,
            X+100,0,null,map,repeated,halfX:0,halfY:0));
        Require(Battlefield.RouteUses==0,"Distance guidance applied beyond the forward precision envelope");
    }

    private static void Sectors(RidgeMap map)
    {
        // Use the production worker planner around the eastern cut. Price
        // every portal visited by both corridor construction and searches.
        const int count=RidgeFormation.RegionalMinimum;
        Path Move(int i)=>Duel.FieldRoute(26000+i*.25,7000+i,49000+i,7000-i,map)
            ?? throw new Exception("Missing eastern formation route");
        int cold=0;
        var orders=new Path[count];
        for(int i=0;i<count;i++)
        {
            Battlefield.ColdRoutes();
            orders[i]=Move(i);
            cold+=Battlefield.PortalCount;
        }
        Battlefield.ColdRoutes();
        for(int i=0;i<count;i++)
            Require(Move(i).SequenceEqual(orders[i]),$"Sector changed formation route {i}");
        Require(Battlefield.SectorBuilds==1 && Battlefield.SectorUses>1 && Battlefield.RouteCopies==0 &&
            Battlefield.PortalCount<cold,"Distinct formation slots failed to save portal visits");

        // Both turns lie outside even the sector-wide ellipse. A local
        // failure must retry the entire graph, in forward order.
        var wall=(X-8,-40000,X+8,35000);
        var boxes=Enumerable.Repeat(wall,10).ToArray();
        Path? Go(int i, RidgeMap board,int clearance=0,List<Box>? traffic=null) =>
            Battlefield.Route(X-100-i,0,X+100+i,0,traffic,board,boxes,halfX:clearance,halfY:clearance);
        Pair("unrestricted retry",8,i=>Go(i,map));
        Require(Battlefield.SectorUses>0 && Go(8,map)?.Peek().Y==35008,
            "Sector corridor became an authoritative exclusion");
        int uses=Battlefield.SectorUses;
        var parked=new List<Box>{(X-20,35000,X+20,35020)};
        Require(Go(9,map,traffic:parked)!=null && Go(9,map,1)!=null &&
            Go(9,map.WithPassages(0))!=null && Battlefield.SectorUses==uses,
            "Traffic, larger clearance or another report inherited the old corridor");
        Array.Fill(boxes,(X-8,-20,X+8,20));
        Require(Go(10,map)?.Peek().Y==-28 && Battlefield.SectorUses==uses,
            "Revised terrain reused a sector with no local turn");
    }

    private static void OwnedRoutes(RidgeMap map)
    {
        var game=new Duel(Arena.Ridge,Side.Custodians,Side.FarShore);
        var commit=new Directive(Maneuver.Commit,1);
        Require(game.Apply(0,commit) && game.Apply(1,commit),"Route admission");
        int worker=game.StageScaleActor(1,Hull.Worker,(26000,7000));
        Require(game.Navigation.Search.Span.IsEmpty &&
            game.Apply(1,new Directive(Maneuver.March,worker,49000,7000)) &&
            !game.Navigation.Search.Span.IsEmpty,"March bypassed its match search columns");

        game.CheckDeliveryRoutes(worker,(49000,7000));

        // Populate a second, slalom-shaped graph before binding the actor
        // allocator. Its existing edge words must survive a failed handoff.
        var walls=Enumerable.Range(0,10).Select(i=>(X+i*1000-5000,i%2==0?-4400:-500,
            X+i*1000-4600,i%2==0?500:4400)).ToArray();
        Path? Travel(int i,Duel? owner) => Battlefield.Route(X-7100+(i%3)*.25,i*19-600,
            X+6500,0,null,map,walls,halfX:0,halfY:0,game:owner);
        void Compare(int i)
        {
            Battlefield.ColdRoutes();
            var expected=Travel(i,null);
            var actual=Travel(i,game);
            Require(expected!=null && actual!=null && actual.SequenceEqual(expected),
                $"Owned slalom diverged at {i}");
            actual!.Clear();
        }
        Compare(0);
        Compare(1);
        var allocator=new Duel.GridAllocator();
        using(game.OwnActorColumns(allocator))
        {
            int live=allocator.Live;
            allocator.ShortMask=true;
            try
            {
                Travel(2,game);
                throw new InvalidOperationException("Accepted a truncated route mask");
            }
            catch(InvalidOperationException error) when(error.Message=="Incomplete phase column.") { }
            Require(!allocator.ShortMask && allocator.Live==live,"Failed route binding leaked a block");
            using(var held=new Battlefield.RouteStorage.Lease(game.Navigation))
            {
                bool refused=false;
                try { Travel(2,game); }
                catch(InvalidOperationException) { refused=true; }
                Require(refused && Travel(2,null)!=null,"Nested search borrowed a live phase");
            }
            for(int i=2;i<64;i++) Compare(i);
            Require(Battlefield.RouteUses>0 && Battlefield.SectorUses>0 &&
                !game.Navigation.Closed.Span.IsEmpty,"Missing owned reverse or sector field");
            int issued=allocator.Issued;
            Compare(64);
            Require(allocator.Issued==issued,"Unchanged graph reallocated search columns");
        }
        Require(allocator.Live==0,"Route storage survived the actor lease");
        try
        {
            _=game.Navigation.Search.Span.Length;
            throw new InvalidOperationException("A closed search retained readable storage");
        }
        catch(ObjectDisposedException) { }
    }

    private static void Invalidation(RidgeMap map)
    {
        var centre=(X-20,-20,X+20,20);
        var above=(X-1,-31,X+1,-29);
        var touching=(X-1,-31,X+1,-28);
        var walls=Enumerable.Repeat(centre,10).Append(above).ToArray();
        var parked=new List<Box>{above};
        int? Turn(RidgeMap board,Box[] boxes,int size=0,List<Box>? traffic=null) =>
            Battlefield.Route(X-100,0,X+100,0,traffic,board,boxes,halfX:size,halfY:size)?.Peek().Y;
        Battlefield.ColdRoutes();
        for(int i=0;i<3;i++) Require(Turn(map,walls,traffic:parked)==-28,"Unexpected initial turn");
        Require(Battlefield.RouteCopies>0,"Traffic control never exercised a shared path");
        parked[0]=touching;
        Require(Turn(map,walls,traffic:parked)==28,"Changed traffic reused a clear edge");
        parked[0]=above;
        Require(Turn(map,walls,traffic:parked)==-28,"Cleared traffic retained a blocked edge");
        walls[^1]=touching;
        Require(Turn(map,walls,traffic:parked)==28,"Changed terrain retained a shared path");

        RidgeSite Site(int y)=>new RidgeSite(1,0,Hull.Base,X,y,1,2,worldScale:true);
        var known=map.WithSites(new[]{Site(-31)});
        var report=known;
        var lots=Enumerable.Repeat(centre,report.Terrain().Length+1).ToArray();
        lots[^1]=(X-3,-35,X+3,-24);
        Battlefield.ColdRoutes();
        for(int i=0;i<3;i++) Require(Turn(report,lots)==-28,"Unexpected reported clearance");
        Require(Battlefield.RouteCopies>0 && Turn(report,lots,1)==28,"Larger hull reused narrow clearance");
        report=known.WithSites(new[]{Site(-30)});
        Require(Turn(report,lots)==28 && Turn(known,lots)==-28,"Replacement site affected its preceding survey");
        Require(Battlefield.RouteBuilds==0,"Changing clearance or reports built a reverse field");
    }

    private static void Passages()
    {
        var open=RidgeMap.Generate(68231,false).WithFrontier(true,true).WithWilds()
            .AtScale().WithSites(Array.Empty<RidgeSite>());
        int y=open.MainY;
        var barrier=Enumerable.Repeat((OriginX-Bank,y+8,OriginX+Bank,y+5000),10).ToArray();
        Path? Across(RidgeMap board)=>Battlefield.Route(OriginX-Bank-5000,y+1000,OriginX+Bank+5000,
            y+1000,null,board,barrier,halfX:0,halfY:0);
        Battlefield.ColdRoutes();
        var initial=Across(open);
        Require(initial!=null && Across(open)?.SequenceEqual(initial)==true && Across(open)?.SequenceEqual(initial)==true &&
            Battlefield.RouteCopies>0 && Across(open.WithPassages(0))==null &&
            Across(open)?.SequenceEqual(initial)==true,"Closed deck reused an open passage or changed another report");
    }
}
