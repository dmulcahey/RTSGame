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
                var survey=BridgeSurvey(seat!=0);
                int west=SkewWest(survey),east=west+ObliqueRise;
                Require(survey.SpanCount==RidgeMap.MaxPassages && survey.DeckSiteCount==2*survey.SpanCount &&
                    !survey.FreePlacement && !survey.BridgeCoordinate(survey.SpanCount-1,west),
                    "Public survey lost its span capacity or acquired field permits");
                ServiceDetours(seat==0 ? survey : RidgeMap.Generate(615,true));
                ScaledBridgeGround(survey,west,east,seat);
                ReliefRiverGround(survey,seat);
                InletArmTravel(seat!=0);
                ScaledBridgeWork(survey,west,east,seat);
                // Seal a genuine work face without changing the approach
                // relief or deleting the roots behind it.
                var field=survey.ForDeployment();
                int sign=seat==0 ? -1 : 1;
                int tower=field.Scale.Site(Hull.Tower).HalfX;
                int service=OriginX+sign*(Bank+field.Scale.Service(Hull.Worker));
                int blocked=WorkFace(survey,5,y=>
                    field.Fits(new RidgeSite(-1,seat,Hull.Tower,OriginX+sign*(Bank+tower),y,0,field.Scale)) &&
                    RidgeConvoy.Clear(field,Hull.Worker,service+sign*2*tower,y,service,y));
                ScaledBlockedApproach(survey,blocked,seat);
                ScaledSpecialistBridge(survey,east,west,seat);
                if (seat==0) ScaledIndependentOrders(survey,west);
            }
            Console.WriteLine("PASS free bridge anchors, angled clearance, flush obstacles, specialists, both crews, escrow, packets, restoration, collapse and repair");
        }

        // An aligned deck alone does not establish a usable crossing.
        // Exercise the land-side turn and the other deck under a real
        // closure. Both end points must fit and every planned sweep must
        // pass the same published clearance as an ordinary field order.
        private static void ServiceDetours(RidgeMap survey)
        {
            var open=survey.ForDeployment();
            // Stage one worker-cut lane on each bank of an installed
            // field span, then remove both public decks. The ground and
            // the turning room still have to support every commercial rig.
            int away=RidgeMap.ThirdHalf+RidgeMap.BridgeHalfWidth+Battlefield.CornerPad;
            int site=open.BridgeRanges(2).First(r=>r.Max<open.MainY).Max;
            var cuts=new System.Collections.Generic.List<RidgeMap.Cut>();
            foreach(int x in new[]{OriginX-away,OriginX+away})
            for(int z=open.MainY;z>=site;z-=RidgeSite.Access)
                cuts.Add(new RidgeMap.Cut(x,z,2*RidgeMap.BridgeHalfWidth));
            var bypass=open.ExtendCuts(cuts).WithGround(1<<2,2,site,0);
            foreach(var hull in new[]{Hull.Worker,Hull.Ward,Hull.Sluice})
            for(int lost=0;lost<2;lost++)
            {
                int y=open.SpanY(lost);
                // The graded seats serve the remote crossing. On the
                // southern wake, start beyond both banks so the largest
                // rig can turn away from a newly breached approach.
                int west=lost==0 ? OriginX-away : open.Approach(lost,0).X;
                int east=lost==0 ? OriginX+away : open.Approach(lost,1).X;
                var field=open.WithPassages(RidgeMap.OriginalPassages^(1<<lost));
                var a=open.BridgeAnchor(lost,0);
                var b=open.BridgeAnchor(lost,1);
                Require(RidgeConvoy.Clear(open,hull,a.X,y,b.X,y) &&
                    !RidgeConvoy.Clear(field,hull,a.X,y,b.X,y) &&
                    RidgeConvoy.Fits(field,hull,west,y) && RidgeConvoy.Fits(field,hull,east,y) &&
                    RidgeConvoy.Clear(open,hull,west,y,east,y) && !RidgeConvoy.Clear(field,hull,west,y,east,y),
                    $"Physical turn or breach {open.Code} {hull} bridge {lost}");
                if(lost==RidgeMap.Upstream)
                {
                    int centre=open.SpanX(lost),radius=open.Scale.Wall(hull);
                    Require(open.TurnClear(hull,centre,y,centre,y)==(radius<=open.UpstreamDeck.HalfWidth) &&
                        !RidgeConvoy.Fits(field,hull,centre,y,RidgeHeading.QuarterTurn),
                        $"Turn or breach admitted the wrong body {hull} on {open.Code}");
                    if(hull==Hull.Worker)
                    {
                        foreach(int sign in new[]{-1,1})
                        {
                            int edge=centre+sign*RidgeMap.BreakHalf;
                            Require(open.OnFailedSection(lost,edge,y+open.UpstreamDeck.HalfWidth) &&
                                !open.OnFailedSection(lost,edge+sign,y) &&
                                !field.TidalSupport(edge,y,out _) && field.TidalSupport(edge+sign,y,out _),
                                $"Breach cut the ramp or retained a false lip on {open.Code}");
                        }
                    }
                    if(hull==Hull.Ward)
                    {
                        var row=open.ConvoyWalls(hull).Portals!.Straight.ToArray().Single(p=>p.Id==lost);
                        Require(row.WestX==west && row.EastX==east && row.West==y && row.East==y &&
                            !field.ConvoyWalls(hull).Portals!.Straight.ToArray().Any(p=>p.Id==lost),
                            "In-line turns did not follow the surveyed and breached landings");
                    }
                }
                // An aligned heavy vehicle must be able to traverse each
                // installed span. An end-to-end heavy route between remote
                // valleys is a separate question from crossing clearance.
                var direct=RidgeConvoy.Plan(open,hull,west,y,east,y);
                Require(direct is { Count:1 } && direct.Peek()==(east,y),
                    $"Unavailable aligned crossing {hull} bridge {lost} on {open.Code}");
                if(lost==0)
                {
                    Require(RidgeConvoy.Clear(bypass,hull,west,y,west,site) &&
                        RidgeConvoy.Clear(bypass,hull,east,y,east,site) &&
                        RidgeConvoy.Clear(bypass,hull,west,site,east,site),
                        $"Unsupported bypass on {bypass.Code} for {hull} y={y},{site}");
                    Detour(bypass,2);
                }
                // This wide survey also has independent worker approaches
                // to a remote crossing in the other valley in both directions.
                if(hull==Hull.Worker && open.Span==0) Detour(field,1-lost);
                void Detour(RidgeMap route,int via)
                {
                    var path=RidgeConvoy.Plan(route,hull,west,y,east,y);
                    Require(path!=null,$"Missing {route.Code} {hull} detour around {lost} via {via}");
                    int x=west,z=y;
                    bool crossed=false;
                    foreach(var point in path!)
                    {
                        Require(RidgeConvoy.Clear(route,hull,x,z,point.X,point.Y),
                            $"Unsupported detour segment {hull} bridge {lost}");
                        crossed|=CrossesDeck(route,via,x,z,point.X,point.Y);
                        x=point.X;z=point.Y;
                    }
                    Require(crossed && x==east && z==y,$"Missed alternate crossing {hull} bridge {lost}");
                }
            }
        }

        // A fresh survey supplies the water. Probe its public geometry before
        // deployment, with deliberately invalid travel, sites and bridge shoes.
        // A route to the far side must use dry land without blocking vision.
        private static void InletArmTravel(bool compact)
        {
            const int span=RidgeMap.MaxPassages-1;
            // Both surveys have a dry loop around an isolated tongue,
            // as well as channels that cannot be tiptoed around locally.
            int seed=compact ? 7634 : 905595137;
            Require(RidgeMap.TryRollBoard(seed,compact,RidgeConfig.Standard.CoverCount,null,out var board)
                && !board.Tributaries.IsEmpty,"Missing fresh inlet for arm travel");
            var map=board.WithSites(Array.Empty<RidgeSite>());
            Require(!map.TidalWalls.IsEmpty && map.TidalWalls.SequenceEqual(board.TidalWalls) &&
                map.TidalWalls.SequenceEqual(map.Survey.TidalWalls),"Changed or missing public arm water");
            var runs=map.BridgeRanges(span);
            int radius=map.Scale.Wall(Hull.Worker);
            var van=map.Scale.Site(Hull.Shuttle);
            bool bearing=false,landing=false;
            int reach=0,at=0,from=0,to=0;
            foreach(var w in map.TidalWalls)
            {
                int x=(w.L+w.R)/2,y=(w.T+w.B)/2;
                if(w.L<OriginX+Bank && w.R>OriginX-Bank)
                {
                    Require(!map.BridgeCoordinate(span,y,y) && !map.CanBridge(span,y) &&
                        !runs.Any(run=>run.Min<=y && y<=run.Max),"Proposed an unsupported ramp over an arm");
                    landing=true;
                }
                int offset=Math.Abs(x-OriginX);
                if(offset<=Bank+van.HalfY || !map.TributaryWet(x,y)) continue;
                if(!bearing)
                {
                    // Same parked centre. A lengthwise body clips the water,
                    // a broadside body clears it, a turn needs the full sweep.
                    for(int side=-1;side<=1;side+=2)
                    {
                        int edge=side<0 ? w.T : w.B;
                        for(int cy=edge+side*(van.HalfX+1);side*(cy-y)>0;cy-=side*(RidgeMap.ReliefPitch/4))
                        {
                            var longBody=new RidgeSite(-1,0,Hull.Shuttle,x,cy,0,scale:map.Scale);
                            var broad=new RidgeSite(-1,0,Hull.Shuttle,x,cy,RidgeHeading.QuarterTurn,scale:map.Scale);
                            if(longBody.Grade(map).Low>RidgeCoast.Water || broad.Grade(map).Low<=RidgeCoast.Water ||
                                !RidgeConvoy.Fits(map,Hull.Shuttle,x,cy,RidgeHeading.QuarterTurn)) continue;
                            Require(!RidgeConvoy.Fits(map,Hull.Shuttle,x,cy,0) &&
                                !RidgeConvoy.Fits(map,Hull.Shuttle,x,cy),"Lost the occupied width at an arm");
                            bearing=true;
                            break;
                        }
                        if(bearing) break;
                    }
                }
                int a=w.T-2*radius,b=w.B+2*radius;
                // The independent corner-cache probe must reach the water
                // obstacle, not finish earlier on a local forest or cliff path.
                if(offset<=reach || !map.Visible(x,a,x,b) || !map.GroundPassage(x,a,x,b,radius,radius) ||
                    !RidgeConvoy.Fits(map,Hull.Worker,x,a) || !RidgeConvoy.Fits(map,Hull.Worker,x,b)) continue;
                // Select a local tongue of water with a demonstrably dry
                // way around it. A detached island is a different case.
                bool flank=false;
                for(int n=1;n<=24 && !flank;n++)
                for(int sign=-1;sign<=1;sign+=2)
                {
                    int u=x+sign*n*RidgeMap.ReliefPitch/2;
                    flank|=RidgeConvoy.Clear(map,Hull.Worker,x,a,u,a) &&
                        RidgeConvoy.Clear(map,Hull.Worker,u,a,u,b) &&
                        RidgeConvoy.Clear(map,Hull.Worker,u,b,x,b);
                }
                if(!flank) continue;
                reach=offset; at=x; from=a; to=b;
            }
            Require(landing && bearing && reach>0 && map.TryBridgeSite(span,map.MainY,out int dry) &&
                map.CanBridge(span,dry),$"{map.Code} arm controls landing={landing} bearing={bearing} reach={reach}");
            int middle=(from+to)/2;
            var lot=new RidgeSite(1,0,Hull.Tower,at,middle,RidgeHeading.QuarterTurn/2,map.Scale);
            Require(map.Blocked(at,middle) && !lot.Foundation(map).Supported && !map.Fits(lot) &&
                !map.Clear(at,from,at,to) && !map.OpenTravel(Hull.Worker,at,from,at,to) &&
                !RidgeConvoy.Clear(map,Hull.Worker,at,from,at,to) &&
                !RidgeConvoy.Clear(map,Hull.Shuttle,at,from,at,to,0),
                $"{map.Code} dry movement or foundation crossed arm at {at},{middle}");
            var route=RidgeConvoy.Plan(map,Hull.Worker,at,from,at,to);
            Require(route is {Count:>1},$"{map.Code} no dry flank around arm at {at},{middle}");
            var prev=(X:at,Y:from);
            foreach(var p in route!)
            {
                Require(map.Clear(prev.X,prev.Y,p.X,p.Y),"Detour cut through an arm");
                prev=p;
            }
            Require(prev==(at,to),"Detour did not reach the opposite bank");
            var layer=map.ConvoyWalls(Hull.Worker);
            if(layer.Boxes.Length>Battlefield.CornerRows.Limit || layer.Forward!=null)
                InletDetourReuse(map,layer,at,from,to,route!.Peek());
        }

        // The ordered forward fallback stays outside the dense matrix.
        // Compare a new goal with ordinary uncached A*, then obstruct a
        // previously selected corner. A moving blocker must rebuild turns.
        private static void InletDetourReuse(RidgeMap map,RidgeMap.ClearanceLayer layer,
            int x,int from,int to,(int X,int Y) bend)
        {
            var saved=layer.Forward;
            Require(saved!=null && map.WithPassages(0).ConvoyWalls(Hull.Worker).Forward==null &&
                map.ConvoyWalls(Hull.Shuttle).Forward==null,"A deck report or wider hull inherited arm turns");
            int uses=Battlefield.GraphUses;
            var back=RidgeConvoy.Plan(map,Hull.Worker,x,to,x,from);
            Require(Battlefield.GraphUses==uses+1,"A repeated arm detour rebuilt all static corners");
            // An unregistered clearance has no installed portals or
            // cached forward search. Supply the terrain clearance too,
            // otherwise a valid cliff detour has no independent witness.
            var cold=new RidgeMap.ClearanceLayer(map,layer.Slot,layer.HalfX,layer.HalfY,layer.Boxes);
            var expected=Battlefield.Route(x,to,x,from,null,map,cold.Boxes,
                halfX:cold.HalfX,halfY:cold.HalfY,index:cold.Index,land:cold);
            Require(back!=null && expected!=null && back.SequenceEqual(expected),
                "Ordered arm detour depended on the previous goal");
            var parked=new System.Collections.Generic.List<(int,int,int,int)>{(bend.X,bend.Y,bend.X,bend.Y)};
            uses=Battlefield.GraphUses;
            var detour=RidgeConvoy.Plan(map,Hull.Worker,x,from,x,to,parked);
            Require(Battlefield.GraphUses==uses && layer.Forward==saved &&
                (detour==null || !detour.Contains(bend)),"Parked traffic reused or replaced static turns");
        }

        // A visual bend may move a blocked feeder, never a rated shoulder
        // or the chart when a concealed deck is built, breached or repaired.
        private static void ReliefRiverGround(RidgeMap survey,int seat)
        {
            const int id=RidgeMap.MaxPassages-1,bit=1<<id;
            var map=survey;
            var ground=map.WithSites(Array.Empty<RidgeSite>());
            const int edge=RidgeMap.ThirdHalf, half=RidgeMap.BridgeHalfWidth;
            const int allowance=Bank-edge;
            int angle=(int)(2d*Bank*allowance/Math.Sqrt(half*half-allowance*allowance));
            int sign=seat==0 ? -1 : 1;
            // Centre the limiting angle on a full straight interval so
            // only the inner shoe can invalidate the next millimetre.
            var strips=ground.BridgeRanges(id);
            var strip=strips.First(r=>r.Max-r.Min>angle);
            int west=(strip.Min+strip.Max-sign*angle)/2;
            int east=west+sign*angle;
            int feed=SouthY-(RidgeMap.ShelfEntry+RidgeMap.OldNorth)/2;
            int retired=Enumerable.Range(1,(map.MainY-RidgeMap.DrainageStart-map.ShelfTop)/RidgeMap.ReliefPitch)
                .Select(i=>map.MainY-RidgeMap.DrainageStart-i*RidgeMap.ReliefPitch)
                .First(y=>!ground.RiverWet(OriginX,y));
            Require(!ground.RiverWet(OriginX,retired) && !ground.CanBridge(id,retired,retired+sign*angle) &&
                !ground.BridgeCoordinate(id,retired,retired+sign*angle) &&
                !strips.Any(r=>retired>=r.Min && retired<=r.Max),
                $"{map.Code} accepted a deck over the former river axis");
            Require(ground.CanBridge(id,west,east) && !ground.CanBridge(id,west,east+sign) &&
                !ground.CanBridge(id,feed,feed),$"{map.Code} supported angle or closed feeder");
            var live=ground.WithGround(RidgeMap.OriginalPassages|bit,id,west,0,farY:east);
            var lost=live.WithPassages(RidgeMap.OriginalPassages);
            Require(ground.RiverWet(OriginX,(west+east)/2) &&
                !ground.Clear(OriginX-Bank,west,OriginX+Bank,east) &&
                live.Clear(OriginX-Bank,west,OriginX+Bank,east) &&
                !lost.Clear(OriginX-Bank,west,OriginX+Bank,east) && !ground.Open(id),
                $"{map.Code} oblique travel or hidden span");
            // The unbuilt chart must still allow ordinary dry movement
            // away from the channel on both bearings. No private bridge
            // state may move this route or manufacture dry land.
            foreach(bool across in new[]{false,true})
            {
                int offset=4*RidgeMap.ReliefPitch;
                var (x,y)=OpenStrip(ground,seat,offset,Clearance,across);
                int dx=across ? offset : 0,dy=across ? 0 : offset;
                foreach(var chart in new[]{ground,live,lost})
                    Require(!chart.RiverWet(x,y) && chart.Clear(x-dx,y-dy,x+dx,y+dy),
                        $"{map.Code} dry approach changed at {x},{y}");
            }
            // The last metres before the surveyed channel blend the wet
            // edge into the two banks. The steel still needs dry shoes at
            // both limits of each offered strip. Only the fixed wake has
            // a waterline exactly one millimetre inside the dry shoulder.
            foreach(var run in strips)
            foreach(int y in new[]{run.Min,run.Max})
                Require(ground.CanBridge(id,y) && ground.RiverWet(OriginX,y) &&
                    !ground.RiverWet(OriginX+sign*(edge+1),y) &&
                    !ground.RiverWet(OriginX+sign*Bank,y),
                    $"{map.Code} unsupported surveyed landing at {y} bank {seat}");
            int moved=0;
            for(int y=map.ShelfTop;y<=map.Bottom;y+=RidgeMap.ReliefPitch/2)
            {
                if (y>=map.MainY-RidgeMap.WakeEnd*1000)
                    Require(map.RiverWet(OriginX+sign*edge,y) && !map.RiverWet(OriginX+sign*(edge+1),y),
                        $"{map.Code} wet or displaced wake bearing at {y}");
                for(int dx=-RidgeMap.ReliefShoe;dx<=RidgeMap.ReliefShoe;dx+=1000)
                {
                    int x=OriginX+dx;
                    bool wet=map.RiverWet(x,y);
                    if(ground.RiverWet(x,y)!=wet || live.RiverWet(x,y)!=wet || lost.RiverWet(x,y)!=wet)
                        Require(false,$"{map.Code} private deck altered channel at {x},{y}");
                    if(wet && Math.Abs(dx)>edge && !ground.TidalSupport(x,y,out _))
                    {
                        Require(ground.Blocked(x,y) && (!map.SurveyedDrainage(y) ||
                            map.TidalBank(x,y) && map.InlandGrade(x,y)<=RidgeCoast.Water),
                            $"{map.Code} feeder on open land {x},{y}");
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
            var game=Scenario.Open(Arena.Ridge,Side.FarShore,Side.Custodians,cfg,false,survey);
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
            var game=Scenario.Open(Arena.Ridge,Side.FarShore,Side.Custodians,RiverSettings(),false,survey);
            Require(game.Apply(0,Ready) && game.Apply(1,Ready),"Sealed approach readiness");
            int sign=seat==0 ? -1 : 1;
            int wall=game.CivicFixture(seat,Hull.Tower,OriginX+sign*(Bank+RidgeScale.Site(Hull.Tower).HalfX),y);
            int worker=game.SpanFixture(seat,Hull.Worker,5,sign*(Bank+2*RidgeScale.Site(Hull.Tower).HalfX+RidgeScale.Service(Hull.Worker)),y-survey.SpanY(5));
            var before=game.View(seat);
            int service=OriginX+sign*(Bank+before.Layout.Scale.Service(Hull.Worker));
            int origin=service+sign*2*before.Layout.Scale.Site(Hull.Tower).HalfX;
            Require(RidgeConvoy.Fits(before.Layout,Hull.Worker,origin,y) &&
                !RidgeConvoy.Fits(before.Layout,Hull.Worker,service,y) &&
                RidgeConvoy.Clear(survey.ForDeployment(),Hull.Worker,origin,y,service,y),
                "Tower did not close an otherwise usable bridge work face");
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
            var game=Scenario.Open(Arena.Ridge,Side.FarShore,Side.Custodians,RiverSettings(),false,survey);
            Require(game.Apply(0,Ready) && game.Apply(1,Ready),"Opposing bridge orders readiness");
            const int slot=7;
            for(int seat=0;seat<2;seat++)
            {
                int at=seat==0 ? y : HighExtra;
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
                int at=seat==0 ? y : HighExtra;
                Require(report.Passages.Count(p=>p.Built && p.Open && p.Y==at && p.FarY==at)==1 &&
                    !report.Passages.Any(p=>p.Built && p.Y==(seat==0 ? HighExtra : y)) &&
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
            Require(ground.FreePlacement && ground.SpanCount==30 && ground.DeckSiteCount==60 &&
                ground.CanBridge(id,west,east) && ground.CanBridge(2,west,east) &&
                ground.CanBridge(15,west,east) && ground.CanBridge(id,ground.Bottom-5750) &&
                !ground.CanBridge(id,ground.Bottom-5749) && !ground.CanBridge(id,west,west+13000) &&
                !ground.CanBridge(id,west,int.MaxValue) && !ground.CanBridge(id,int.MinValue,east) &&
                !ground.CanBridge(id,SouthY-82000,SouthY-81000),"Shore coverage or unsupported sloping ramp");
            var bridge=ground.WithGround(3|bit,id,west,0,farY:east);
            var broken=bridge.WithPassages(3);
            var middle=new RidgeSite(-1,seat,Hull.Tower,OriginX,bridge.SpanY(id),100,100,0);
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
                anchor-sign*1500,2000,100,angle);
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
            // This surveyed strip also leaves turning room beyond both steel ends.
            var edgeRun=ground.BridgeRanges(id).First(r=>r.Min<=west && east<=r.Max);
            int portalWest=seat==0 ? edgeRun.Min+347 : west,portalEast=portalWest+east-west;
            CheckBridgePortals(ground.WithGround(bit,id,portalWest,0,farY:portalEast),id,portalWest,portalEast,seat);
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
            var tower=new RidgeSite(97,seat,Hull.Tower,
                OriginX+sign*(Bank+1150),west,1150,1150);
            var wall=survey.WithSites(new[]{tower});
            Require(straight.Fits(tower) && straight.WithPassages(3).Fits(tower) &&
                wall.CanBridge(id,west) && wall.TryBridgeSite(id,west,out int proposed) && proposed==west &&
                !straight.WithSites(new[]{tower}).Clear(OriginX,west,tower.X,west),
                "A blocked approach moved or reserved otherwise legal steel");
            var south=bridge.BridgeRanges(6).First(r=>r.Min>ground.MainY);
            int lower=south.Min;
            int rise=(south.Max-south.Min-2*RidgeMap.BridgeHalfWidth)/2;
            Require(rise>501,"Two oblique shoes no longer fit on the selected southern bank");
            var more=bridge.WithGround(3|bit|1<<6,6,lower,0,farY:lower+rise);
            more=more.WithGround(more.OpenMask|1<<19,19,south.Max,0,farY:south.Max-501);
            Require(more.SpanFarY(6)==lower+rise && more.SpanNearY(19)==south.Max &&
                more.SpanFarY(19)==south.Max-501 && more.SpanNearY(id)==west &&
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
            var lot=open.WithSites(new[]{new RidgeSite(97,seat,Hull.Tower,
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
            int x=entry+(int)side*1200,tx=exit-(int)side*1200;
            int a=(int)Math.Round(centre+side*reach*slope),b=(int)Math.Round(centre-side*reach*slope);
            int y=a+1200,ty=b+1200;
            Require(!narrow.Through && narrow.Straight.Length==1 &&
                narrow.Straight[0].WestX==OriginX-reach && narrow.Straight[0].EastX==OriginX+reach &&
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

            // Force a real turn for the worker as well. Its disc can cut
            // the shorter cable approach directly on the wider road.
            const Hull walker=Hull.Worker;
            y=a+4000; ty=b+4000;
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
                        (exact!=null)==(map!=shut),$"Exact bridge detour open={map!=shut} legs={exact?.Count} direct={Battlefield.DirectPortals} visits={Battlefield.PortalCount}");
                    Battlefield.ColdRoutes();
                    var fast=map.TurnRoute(walker,x,y,tx,ty,null);
                    // A bent mouth may touch the chart's centre line.
                    // Only a certified division may elide the closed-bank
                    // search. Otherwise the full search must prove failure.
                    bool divided=map==shut && map.Coast.RiverDivides(x,y,tx,ty);
                    Require(Battlefield.DirectPortals==0 && (map==shut ?
                        fast==null && Battlefield.CompiledPortals==(divided ? 0 : 1) &&
                            (divided ? Battlefield.PortalCount==0 : Battlefield.PortalCount>0) :
                        fast!=null && Battlefield.CompiledPortals==1 && fast.SequenceEqual(exact!)),
                        "Published portals changed route order or claimed an unproved shortcut");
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
            var game=Scenario.Open(Arena.Ridge,Side.FarShore,Side.Custodians,RiverSettings(),false,survey);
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
            var exit=(OriginX-sign*(Bank+survey.Scale.Service(Hull.Worker)),other);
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
