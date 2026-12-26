#nullable enable
using System;
using System.Linq;
using static Crossing.RidgeLayout;

namespace Crossing
{
    public static partial class DuelChecks
    {
        public static void RidgeScaledBridgeChecks()
        {
            for(int seat=0;seat<2;seat++)
            {
                var survey=RidgeMap.Generate(68231,seat!=0).WithFrontier(true,true).WithWilds();
                const int west=SouthY-156347,east=west+10501;
                Require(survey.SpanCount==5 && !survey.FreeSpans,"Legacy chart gained modern bridge rows");
                var scaled=survey.AtScale();
                ScaledBridgeGround(scaled,west,east,seat);
                ReliefRiverGround(scaled,west,seat);
                ScaledBridgeWork(scaled,west,east,seat);
                ScaledBlockedApproach(scaled,west,seat);
                ScaledSpecialistBridge(scaled,east,west,seat);
                if (seat==0) ScaledIndependentOrders(scaled,west);
            }
            Console.WriteLine("PASS free bridge anchors, angled clearance, flush obstacles, specialists, both crews, escrow, packets, restoration, collapse and repair");
        }

        // A visual bend may move a blocked feeder, never a rated shoulder
        // or the chart when a concealed deck is built, breached or repaired.
        private static void ReliefRiverGround(RidgeMap survey,int west,int seat)
        {
            const int id=RidgeMap.MaxPassages-1,bit=1<<id;
            var old=survey.WithCoast().WithBights();
            var map=old.WithRelief();
            var ground=map.WithSites(Array.Empty<RidgeSite>());
            const int edge=RidgeMap.ThirdHalf, half=RidgeMap.BridgeHalfWidth;
            const int allowance=Bank-edge;
            int angle=(int)(2d*Bank*allowance/Math.Sqrt(half*half-allowance*allowance));
            int sign=seat==0 ? -1 : 1;
            int east=west+sign*angle;
            int feed=SouthY-(RidgeMap.ShelfEntry+RidgeMap.OldNorth)/2;
            Require(ground.CanBridge(id,west,east) && !ground.CanBridge(id,west,east+sign) &&
                !ground.CanBridge(id,feed,feed),$"{map.Code} supported angle or closed feeder");
            var live=ground.WithGround(RidgeMap.OriginalPassages|bit,id,west,0,farY:east);
            var lost=live.WithPassages(RidgeMap.OriginalPassages);
            Require(live.Clear(OriginX-Bank,west,OriginX+Bank,east) &&
                !lost.Clear(OriginX-Bank,west,OriginX+Bank,east) && !ground.Open(id),
                $"{map.Code} oblique travel or hidden span");
            for(int gate=0;gate<2;gate++)
            {
                int x=OriginX+sign*map.GateRadius(gate);
                Require(!ground.RiverWet(x,feed) && ground.Clear(x,MinY,x,SouthY-RidgeMap.ShelfEntry),
                    $"{map.Code} gate {gate} lost its passage");
            }
            int moved=0;
            for(int y=map.ShelfTop;y<=map.Bottom;y+=RidgeMap.ReliefPitch/2)
            {
                bool dry=y<=SouthY-RidgeMap.ShelfEntry || y>=MinY;
                Require(old.RiverWet(OriginX+sign*Bank,y) && !old.RiverWet(OriginX+sign*(Bank+1),y),
                    $"{old.Code} legacy river chart changed at {y}");
                if(dry)
                    Require(!map.RiverWet(OriginX+sign*(edge+1),y) &&
                        map.Grade(OriginX+sign*Bank,y)==(y>=MinY ? 0 : RidgeMap.ShelfRise),
                        $"{map.Code} wet or displaced bearing at {y}");
                for(int dx=-RidgeMap.ReliefShoe;dx<=RidgeMap.ReliefShoe;dx+=1000)
                {
                    int x=OriginX+dx;
                    bool wet=map.RiverWet(x,y);
                    if(ground.RiverWet(x,y)!=wet || live.RiverWet(x,y)!=wet || lost.RiverWet(x,y)!=wet)
                        Require(false,$"{map.Code} private deck altered channel at {x},{y}");
                    if(wet && Math.Abs(dx)>edge)
                    {
                        Require(!dry && ground.Blocked(x,y),$"{map.Code} feeder on open land {x},{y}");
                        moved++;
                    }
                }
            }
            Require(moved>0,$"{map.Code} fixed-width proxy replaced the feeder");
        }

        private static void ScaledSpecialistBridge(RidgeMap survey,int west,int east,int seat)
        {
            const int id=11;
            var cfg=RiverSettings();
            var game=Scenario.Open(Arena.Ridge,Side.FarShore,Side.Custodians,cfg,false,survey,worldScale:true);
            Require(game.Apply(0,Ready) && game.Apply(1,Ready),"Scaled specialist readiness");
            bool cable=seat==0;
            int sign=cable ? -1 : 1, anchor=cable ? west : east;
            int Add(Hull kind,int distance,int offset=0) =>
                game.SpanFixture(seat,kind,id,sign*distance,anchor+offset-survey.SpanY(id));
            var kind=cable ? Hull.Shuttle : Hull.Cradle;
            int start=Bank+RidgeScale.Service(kind)+6000;
            int rig=Add(kind,start);
            var order=RidgeBridgePermit.Place(rig,id,west,east);
            CheckPermit(game,seat,order,false);
            if(cable)
            {
                // A Thimble on the opposite shore certifies the same pair.
                // Neither a reflected latitude nor the crew's own shoe is in range.
                int marker=Add(Hull.Thimble,-(Bank+RidgeScale.Service(Hull.Thimble)),east-west-9000);
                Order(game,seat,Maneuver.Operate,marker,(int)FieldOp.Survey);
                Until(game,300,()=>Actor(game,seat,marker).Detail.Deployed,"Missing Thimble survey");
                CheckPermit(game,seat,order,false);
                Order(game,seat,Maneuver.Found,0,(int)WorksAction.Commission);
                Advance(game,cfg.WorksSeat);
                var surveyReport=ShelterPacket(game,seat);
                Require(!RidgeActions.Surveyed(surveyReport,OriginX-Bank,west) &&
                    !RidgeActions.Surveyed(surveyReport,OriginX+Bank,west) &&
                    RidgeActions.Surveyed(surveyReport,OriginX+Bank,east),"Wrong bank surveyed");
                CheckPermit(game,seat,RidgeBridgePermit.Place(rig,id,west,west),false);
            }
            else
            {
                int hall=Add(Hull.Hall,start+RidgeScale.Site(Hull.Hall).HalfX+RidgeScale.Service(kind));
                Order(game,seat,Maneuver.Operate,rig,(int)FieldOp.BridgeKit,hall);
                Advance(game,cfg.RepairTicks);
            }
            var before=ShelterPacket(game,seat);
            CheckPermit(game,seat,order,true);
            Until(game,600,()=>game.View(seat).Layout.Open(id),"Specialist missed its sloping work face");
            var after=ShelterPacket(game,seat);
            Require(after.Layout.SpanNearY(id)==west && after.Layout.SpanFarY(id)==east &&
                after.Layout.Cable(id)==cable && after.Stock==before.Stock-cfg.BridgePrice(before.Own,true),
                "Specialist bridge changed its alignment, rating or payment");
        }

        private static void ScaledBlockedApproach(RidgeMap survey,int y,int seat)
        {
            var game=Scenario.Open(Arena.Ridge,Side.FarShore,Side.Custodians,RiverSettings(),false,survey,worldScale:true);
            Require(game.Apply(0,Ready) && game.Apply(1,Ready),"Sealed approach readiness");
            int sign=seat==0 ? -1 : 1;
            int wall=game.CivicFixture(seat,Hull.Tower,OriginX+sign*(Bank+RidgeScale.Site(Hull.Tower).HalfX),y);
            int worker=game.SpanFixture(seat,Hull.Worker,5,sign*(Bank+15000),y-survey.SpanY(5));
            var before=game.View(seat);
            var order=RidgeBridgePermit.Place(worker,5,y,y);
            Require(RidgeBridgePermit.Allows(before,order) && game.Apply(seat,order),"A remote route vetoed a valid site");
            Advance(game,150);
            var held=game.View(seat);
            int cost=before.Config.BridgePrice(before.Own,true);
            Require(held.Passages[5].Builder==worker && held.Passages[5].Left==held.Passages[5].Total &&
                Actor(game,seat,worker).PaidAlloy==cost && Actor(game,seat,worker).RouteHeld &&
                held.Stock==before.Stock-cost && !held.Layout.Open(5),"The inaccessible bridge moved or lost payment");
            game.DamagePost(wall,0);
            Until(game,900,()=>game.View(seat).Layout.Open(5),"Reopened approach did not resume the same paid project");
            var result=game.View(seat);
            Require(result.Layout.SpanNearY(5)==y && result.Layout.SpanFarY(5)==y && result.Stock==held.Stock,
                "Resumed project moved or consumed another payment");
        }

        private static void ScaledIndependentOrders(RidgeMap survey,int y)
        {
            var game=Scenario.Open(Arena.Ridge,Side.FarShore,Side.Custodians,RiverSettings(),false,survey,worldScale:true);
            Require(game.Apply(0,Ready) && game.Apply(1,Ready),"Opposing bridge orders readiness");
            const int slot=7;
            for(int seat=0;seat<2;seat++)
            {
                int at=y-36000*seat;
                int worker=game.SpanFixture(seat,Hull.Worker,slot,(seat==0 ? -1 : 1)*
                    (Bank+RidgeScale.Service(Hull.Worker)),at-survey.SpanY(slot));
                var order=RidgeBridgePermit.Place(worker,slot,at,at);
                Require(RidgeBridgePermit.Allows(game.View(seat),order) && game.Apply(seat,order),
                    "An unobserved private order affected the opposite seat");
            }
            Advance(game,120);
            for(int seat=0;seat<2;seat++)
            {
                var report=game.View(seat);
                int at=y-36000*seat;
                Require(report.Passages.Count(p=>p.Built && p.Open && p.Y==at && p.FarY==at)==1 &&
                    !report.Passages.Any(p=>p.Built && p.Y==y-36000*(1-seat)) &&
                    report.Stock==1000-report.Config.BridgePrice(report.Own,true),
                    "Independent sites collided on a storage row, moved, leaked or charged twice");
            }
        }

        private static void ScaledBridgeGround(RidgeMap survey,int west,int east,int seat)
        {
            const int id=RidgeMap.MaxPassages-1,bit=1<<id;
            var ground=survey.WithSites(Array.Empty<RidgeSite>());
            var plan=new DuelView { Seat=seat, Layout=ground, Config=RidgeConfig.Standard }.WithRoster(RidgeRoster.Pair(Side.Custodians,Side.FarShore,false));
            int booked=1<<2 | 1<<3 | 1<<4;
            Require(RidgeBridgePermit.Limit(ground,plan.Config)==ground.SpanCount-RidgeMap.PassageCount &&
                RidgeBridgePermit.NextSpan(plan,booked)>=5,"Standard still restricts construction to the legacy rows");
            plan.Config=RiverSettings();
            Require(RidgeBridgePermit.Limit(ground,plan.Config)==2 &&
                RidgeBridgePermit.NextSpan(plan,booked)==-1,"Explicit outer limit lost");
            Require(ground.FreeSpans && ground.SpanCount==30 && ground.DeckSiteCount==60 &&
                ground.CanBridge(id,west,east) && ground.CanBridge(2,west,east) &&
                ground.CanBridge(15,west,east) && ground.CanBridge(id,ground.Bottom-5750) &&
                !ground.CanBridge(id,ground.Bottom-5749) && !ground.CanBridge(id,west,west+13000) &&
                !ground.CanBridge(id,west,int.MaxValue) && !ground.CanBridge(id,int.MinValue,east) &&
                !ground.CanBridge(id,SouthY-82000,SouthY-81000),"Shore coverage or unsupported sloping ramp");
            var bridge=ground.WithGround(3|bit,id,west,0,farY:east);
            var broken=bridge.WithPassages(3);
            var middle=new RidgeSite(-1,seat,Hull.Tower,OriginX,bridge.SpanY(id),100,100,0,true);
            Require(bridge.BridgeOverlap(middle) && !broken.BridgeOverlap(middle),
                "Collapsed field bridge still occupied open water");
            Require(bridge.SpanY(id)==west+(east-west)/2 && bridge.SpanNearY(id)==west &&
                bridge.SpanFarY(id)==east && bridge.BridgeAnchor(id,0)==(OriginX-Bank,west) &&
                bridge.BridgeAnchor(id,1)==(OriginX+Bank,east) && !broken.CanBridge(id,west,east+1) &&
                !broken.CanBridge(3,west+6000,east-6000) && broken.CanBridge(id,west,east) &&
                !ground.Open(id) && ground.BuiltMask==3,"Rotated span lost either anchor, identity or permanent support");
            int left=OriginX-Bank,right=OriginX+Bank;
            int heading=900+(int)Math.Round(Math.Atan2(east-west,2*Bank)*1800/Math.PI);
            Require(bridge.Clear(left,west,right,east) && !bridge.Clear(left,west,right,west) &&
                bridge.RiverClear(left,west,right,east,2300,4000,heading) &&
                !bridge.RiverClear(left,west,right,east,2300,4000,0) &&
                !bridge.RiverClear(left,west,right,east,3700,3700) &&
                !broken.Clear(left,west,right,east) && bridge.Route(left-5000,west,right+5000,east)!=null,
                "Deck clipping used the midpoint, joined shoulders or admitted a vehicle sideways");
            int sign=seat==0 ? -1 : 1,anchor=seat==0 ? west : east;
            RidgeSite Thin(int angle) => new RidgeSite(73,seat,Hull.Tower,OriginX+sign*(Bank+1580),
                anchor-sign*1500,2000,100,angle,true);
            var penetrating=Thin(450); var clear=Thin(3150);
            Require(penetrating.HalfX==clear.HalfX && penetrating.HalfY==clear.HalfY &&
                bridge.BridgeOverlap(penetrating) && broken.BridgeOverlap(penetrating) &&
                !bridge.BridgeOverlap(clear) && !broken.BridgeOverlap(clear) &&
                !survey.WithSites(new[]{penetrating}).CanBridge(id,west,east) &&
                survey.WithSites(new[]{clear}).CanBridge(id,west,east),
                "The same broad box must permit only the clear oriented lot, including after collapse");
            var memory=survey.WithSites(new[]{penetrating});
            var report=new DuelView { Seat=1-seat,Layout=memory }.WithRoster(RidgeRoster.Pair(Side.Custodians,Side.FarShore,false));
            Require(memory.BridgeIssue(id,west,east,report).Length==0,"A stale address vetoed a remote order");
            report.Units=new[]{new Contact { Seat=seat,Id=penetrating.Id,Health=1,Kind=Hull.Tower }};
            Require(memory.BridgeIssue(id,west,east,report).Length!=0,"A disclosed obstruction was ignored");
            var straight=ground.WithGround(3|bit,id,west,0);
            var narrow=straight.WithGround(3|bit,id,west,0,cable:true);
            var closed=straight.WithPassages(0);
            CheckBridgePortals(bridge.WithPassages(bit),id,west,east,seat);
            int edge=OriginX+RidgeMap.BreakHalf;
            Require(closed.RiverClear(right,ground.MainY,edge+1,ground.MainY) &&
                !closed.RiverClear(right,ground.MainY,edge,ground.MainY) &&
                !closed.RiverClear(right,west,edge+1,west) &&
                closed.RiverCorners().SequenceEqual(ground.RiverCorners()) &&
                closed.WithPassages(3|bit).RiverCorners().SequenceEqual(straight.RiverCorners()),
                "Broken fixed and field spans retained the wrong approaches");
            int wide=RidgeMap.CableHalfWidth+1;
            Require(straight.RiverClear(left,west,right,west,wide,wide) &&
                !narrow.RiverClear(left,west,right,west,wide,wide) &&
                narrow.RiverClear(left,west,right,west,RidgeMap.CableHalfWidth,RidgeMap.CableHalfWidth) &&
                !narrow.RiverCorners(wide,wide).Any(c=>c.Y==west) &&
                straight.RiverCorners(wide,wide).Any(c=>c.Y==west) &&
                !ground.WithPassages(3|bit).RiverClear(left,west,right,west),
                "A passage reused another report's rating, alignment or build state");
            var tower=new RidgeSite(true,97,seat,Hull.Tower,
                OriginX+sign*(Bank+RidgeScale.Site(Hull.Tower).HalfX),west);
            var wall=survey.WithSites(new[]{tower});
            Require(straight.Fits(tower) && straight.WithPassages(3).Fits(tower) &&
                wall.CanBridge(id,west) && wall.TryBridgeSite(id,west,out int proposed) && proposed==west &&
                !straight.WithSites(new[]{tower}).Clear(OriginX,west,tower.X,west),
                "A blocked approach moved or reserved otherwise legal steel");
            var more=bridge.WithGround(3|bit|1<<6,6,west-26000,0,farY:west-23589);
            more=more.WithGround(more.OpenMask|1<<19,19,west-56000,0,farY:west-61003);
            Require(more.SpanFarY(6)==west-23589 && more.SpanNearY(id)==west &&
                more.SpanFarY(id)==east && more.Open(19) && !bridge.Open(6) &&
                RidgeBridgePermit.CountOuter(more.BuiltMask)==3,"New outer crossing replaced an unrelated footing");
            int[] ys=Enumerable.Range(0,ground.SpanCount).Select(ground.SpanNearY).ToArray();
            int[] far=(int[])ys.Clone();
            ys[6]=west; far[6]=east;
            ys[19]=east; far[19]=west;
            bool refused=false;
            try { ground.WithWorks(3|1<<6|1<<19,ys,3|1<<6|1<<19,0,0,far); }
            catch(ArgumentException) { refused=true; }
            Require(refused,"Packet accepted intersecting decks in one report");
        }

        // A closed report may cut the unheaded search only. A narrow
        // bridge can still take a vehicle moving in line. Compare the
        // actual order of every turn against a fresh, uncached graph.
        private static void CheckBridgePortals(RidgeMap open,int id,int west,int east,int seat)
        {
            var shut=open.WithPassages(0);
            var reopened=shut.WithPassages(open.OpenMask);
            var cable=open.WithGround(open.OpenMask,id,west,0,cable:true,farY:east);
            var cleared=open.WithClearings(1UL<<RidgeFeature.Grove(0,0));
            var lot=open.WithSites(new[]{new RidgeSite(true,97,seat,Hull.Tower,
                OriginX-Bank*3,west,0,open.Scale)});
            for(int h=0;h<RidgeConfig.RoleCount;h++)
            {
                var kind=(Hull)h;
                if(!RidgeStats.Mobile(kind) || RidgeStats.Marine(kind)) continue;
                var saved=open.ConvoyWalls(kind).Portals!;
                Require(saved!=null && saved==cleared.ConvoyWalls(kind).Portals &&
                    saved==lot.ConvoyWalls(kind).Portals && saved!=shut.ConvoyWalls(kind).Portals &&
                    saved!=cable.ConvoyWalls(kind).Portals,"A placement edit rebuilt portals or an altered bridge reused them");
                int r=open.Scale.Wall(kind);
                foreach(var map in new[]{open,shut,cable,reopened})
                {
                    var p=map.ConvoyWalls(kind).Portals!;
                    Require(p.Matches(map,r,r) && !p.Matches(map,r+1,r) &&
                        p.Through==(map.Open(id) && map.LaneClearance(id)>=r) &&
                        p.Corners.SequenceEqual(map.RiverCorners(r,r).ToArray()) &&
                        p.Straight.Length==(map.Open(id) && map.LaneClearance(id)<r ? 1 : 0),
                        $"Wrong installed approaches for {kind}");
                }
            }

            const Hull van=Hull.Shuttle;
            var narrow=cable.ConvoyWalls(van).Portals!;
            int reach=RidgeMap.ThirdHalf+open.Scale.Wall(van)+Battlefield.CornerPad;
            double slope=(east-west)/(2.0*Bank),centre=(west+east)*.5;
            double side=seat==0 ? -1 : 1;
            int entry=OriginX+(int)side*reach,exit=OriginX-(int)side*reach;
            int x=entry+(int)side*6000,tx=exit-(int)side*6000;
            int a=(int)Math.Round(centre+side*reach*slope),b=(int)Math.Round(centre-side*reach*slope);
            int y=a+4000,ty=b+4000;
            Require(narrow.Reach==reach && !narrow.Through && narrow.Straight.Length==1 &&
                narrow.Straight[0].Id==id && narrow.Straight[0].Width==RidgeMap.CableHalfWidth &&
                Math.Abs(narrow.Straight[0].West-(centre-reach*slope))<1e-7 &&
                Math.Abs(narrow.Straight[0].East-(centre+reach*slope))<1e-7 &&
                cable.TurnRoute(van,x,y,tx,ty,null)==null &&
                RidgeConvoy.Plan(cable,van,x,y,tx,ty) is { } across &&
                across.SequenceEqual(new[]{(entry,a),(exit,b),(tx,ty)}),
                "In-line traversal lost an angled cable or the turning disc fitted through it");
            int offset=seat==0 ? 61 : -61;
            int nearY=(int)Math.Round(centre+offset);
            double bias=nearY-centre;
            int farY=(int)Math.Round(centre-side*reach*slope+bias);
            Require(RidgeConvoy.Plan(cable,van,OriginX,nearY,tx,ty) is { } resume &&
                resume.SequenceEqual(new[]{(exit,farY),(tx,ty)}),
                "A vehicle resuming on a slope lost its displacement before rounding");

            const Hull walker=Hull.Worker;
            var withdrawn=shut.ConvoyWalls(walker);
            var stale=withdrawn.Portals!;
            Require(!stale.Disconnected(shut,x,shut.ShelfTop-1,tx,ty) &&
                !stale.Disconnected(shut,x,y,tx,shut.Bottom+1),"A point outside the map claimed connectivity");
            try
            {
                foreach(var map in new[]{open,shut,reopened})
                {
                    int r=map.Scale.Wall(walker);
                    var layer=map.ConvoyWalls(walker);
                    Battlefield.ColdRoutes();
                    var exact=Battlefield.Route(x,y,tx,ty,null,map,layer.Boxes,halfX:r,halfY:r,index:layer.Index);
                    Require(Battlefield.DirectPortals==1 && Battlefield.PortalCount>0 &&
                        (exact!=null)==(map!=shut),"The exact resolver did not traverse the intended detour");
                    Battlefield.ColdRoutes();
                    var fast=map.TurnRoute(walker,x,y,tx,ty,null);
                    Require(Battlefield.DirectPortals==0 && (map==shut ?
                        fast==null && Battlefield.CompiledPortals==0 && Battlefield.PortalCount==0 :
                        fast!=null && Battlefield.CompiledPortals==1 && fast.SequenceEqual(exact!)),
                        "Published portals changed route order or searched a sealed bank");
                    if(map==shut) continue;
                    Battlefield.ColdRoutes();
                    var recovered=Battlefield.Route(x,y,tx,ty,null,map,layer.Boxes,halfX:r,halfY:r,
                        index:layer.Index,land:withdrawn);
                    Require(Battlefield.DirectPortals==1 && recovered!=null && recovered.SequenceEqual(exact!),
                        "A stale closed bridge stranded a legal order");
                }
            }
            finally { Battlefield.ColdRoutes(); }
        }

        private static void ScaledBridgeWork(RidgeMap survey,int west,int east,int seat)
        {
            var game=Scenario.Open(Arena.Ridge,Side.FarShore,Side.Custodians,RiverSettings(),false,survey,worldScale:true);
            Require(game.Apply(0,Ready) && game.Apply(1,Ready),"Scaled bridge readiness");
            var before=game.View(seat);
            int id=RidgeBridgePermit.NextSpan(before);
            int sign=seat==0 ? -1 : 1;
            int anchor=seat==0 ? west : east;
            int worker=game.SpanFixture(seat,Hull.Worker,id,sign*16500,anchor-survey.SpanY(id));
            int cost=before.Config.BridgePrice(before.Own,true);
            var order=RidgeBridgePermit.Place(worker,id,west,east);
            void Try(Directive action,bool expected) => CheckPermit(game,seat,action,expected);
            Try(new Directive(Maneuver.SiteBridge,worker,id,west,flags:OrderFlags.Exact,x2:int.MinValue,y2:east),false);
            Try(RidgeBridgePermit.Place(worker,id,west,int.MaxValue),false);
            Try(order,true);
            Try(order,true);
            Try(RidgeBridgePermit.Place(worker,id,west,east-1),false);
            var pending=ShelterPacket(game,seat).Passages[id];
            var hidden=ShelterPacket(game,1-seat).Passages[id];
            Require(pending.Builder==worker && pending.Y==west && pending.FarY==east &&
                game.View(seat).Stock==before.Stock-cost && hidden.Builder==0 && !hidden.Built &&
                hidden.Y==survey.SpanY(id) && hidden.FarY==survey.SpanY(id),
                "Duplicate payment, moved proposal or remote disclosure");
            Order(game,seat,Maneuver.Stop,worker);
            Require(game.View(seat).Stock==before.Stock,"Cancelled approach did not release exactly one reservation");
            Try(order,true);
            var escrow=game.CaptureCheckpoint();
            var fork=escrow.Restore();
            using var restored=Scenario.Record(fork);
            Require(fork.StagedSource && escrow.State.SequenceEqual(fork.SaveState()),"Paid bridge changed during restoration");
            Until(game,600,()=>game.View(seat).Layout.Open(id),"Crew did not open the exact requested sloping bridge");
            Advance(fork,game.Tick-fork.Tick);
            Require(fork.SaveState().SequenceEqual(game.SaveState()),"Paid bridge diverged after restoration");
            var open=ShelterPacket(game,seat);
            Require(open.Stock==before.Stock-cost && open.Layout.SpanNearY(id)==west &&
                open.Layout.SpanFarY(id)==east && open.Passages[id].Builder==0,"Completion changed payment or shore");
            int other=seat==0 ? east : west;
            var exit=(OriginX-sign*15500,other);
            March(game,seat,worker,exit);
            Until(game,1200,()=>At(Actor(game,seat,worker),exit),"Actual worker did not cross the skew span");
            int offset=-sign*9000;
            int exposedY=(int)Math.Round(open.Layout.SpanYAt(id,OriginX+offset))-sign*800;
            int exposed=game.SpanFixture(seat,Hull.Worker,id,offset,exposedY-survey.SpanY(id));
            Require(Math.Abs(exposedY-open.Layout.SpanY(id))>LaneHalfWidth &&
                !open.Layout.Blocked(OriginX+offset,exposedY),"Collapse witness outside the actual sloping deck");
            int gun=game.SpanFixture(seat,Hull.Heavy,id,sign*14500,anchor-survey.SpanY(id));
            Try(new Directive(Maneuver.Breach,gun,id),true);
            Until(game,360,()=>!game.View(seat).Layout.Open(id),"Skew bridge did not collapse");
            Require(!game.View(seat).Units.Any(c=>c.Id==exposed) && Actor(game,seat,worker).Health>0,
                "Collapse missed a skewed lane occupant or removed a dry-bank actor");
            var broken=ShelterPacket(game,seat);
            Require(broken.Passages[id].Built && !broken.Layout.Open(id) &&
                broken.Layout.SpanNearY(id)==west && broken.Layout.SpanFarY(id)==east,
                "Collapsed span lost its permanent footings in transit");
            Try(RidgeBridgePermit.Place(worker,id,west,east+1),false);
            Try(new Directive(Maneuver.Engineer,worker,id),true);
            // The gun fired from the opposite shoe. Its physical hull must
            // hold the paid repair until the player clears that exact end.
            Until(game,300,()=>Actor(game,seat,worker).Standby==Standby.Unsafe,"Crew built over the gun");
            Advance(game,120);
            Require(Actor(game,seat,worker).PaidAlloy==cost && !game.View(seat).Layout.Open(id) &&
                game.View(seat).Stock==before.Stock-cost*2,"Blocked work consumed or refunded its ticket");
            March(game,seat,gun,(OriginX+sign*18000,anchor));
            Until(game,600,()=>game.View(seat).Layout.Open(id),"Opposite-bank repair failed");
            var repaired=ShelterPacket(game,seat);
            Require(repaired.Layout.SpanNearY(id)==west && repaired.Layout.SpanFarY(id)==east &&
                repaired.Stock==before.Stock-cost*2,"Repair changed original anchors or billed twice");
        }
    }
}
