#nullable enable
using System;
using System.Linq;
using static Crossing.RidgeLayout;

namespace Crossing
{
    public sealed partial class Duel
    {
        internal bool IndustrialFootprintClear(RidgeSite proposed)=>WorksClear(proposed);

        internal void StageIndustrialOutage(int facility,bool offline)
        {
            using var edit=new Scenario.Edit(this);
            var receiver=Find(facility)!;
            if(receiver.Kind is not (Hull.Crane or Hull.Substation))
                throw new InvalidOperationException("Expected a landmark facility.");
            receiver.FieldOffline=offline;
        }
    }

    public static partial class DuelChecks
    {
        private const int IndustrialSeed=68231;
        private static Duel IndustrialStart(int seat,Side side,RidgeMap? board=null)
        {
            var rules=Preset((GridField("startAlloy"),1800),(GridField("startRare"),200),
                (GridField("worksSeat"),30),(GridField("worksBuild"),30),(GridField("worksSpeed"),4500),
                (GridField("basePower"),8),(GridField("baseCompute"),8),(GridField("deployTicks"),15),
                (GridField("fog"),1),(GridField("weatherTicks"),0));
            var west=seat==0 ? side : side==Side.Custodians ? Side.FarShore : Side.Custodians;
            var east=west==Side.Custodians ? Side.FarShore : Side.Custodians;
            return new Duel(Arena.Ridge,west,east,rules,false,board??ConvoyBoard(IndustrialSeed));
        }

        private static void IndustrialReady(Duel d,int seat,bool commissioned)
        {
            Require(d.Apply(0,Ready) && d.Apply(1,Ready) && d.AllActiveSeatsReady,"Industrial deployment conflict");
            if(!commissioned) return;
            Order(d,seat,Maneuver.Found,0,(int)WorksAction.Commission);
            Advance(d,d.Config.WorksSeat);
            Require(d.View(seat).HomeWorks.Online,"Commission for industry");
        }

        private const int ShopBearing=137;

        // Inspect the actual folded body at every bearing, including
        // standing roots on the survey underneath the original rig.
        private static bool ShopArc(Duel d,DuelView view,int x,int y,int goal)
        {
            for(int bearing=0;bearing<=goal;bearing++)
            {
                var body=CampusReport.Proposed(view.Seat,view.Own,x,y,false,bearing,view.Layout.Scale);
                if(!view.Layout.Survey.TimberClear(body) || !view.Layout.Fits(body) ||
                    !d.IndustrialFootprintClear(body)) return false;
            }
            return true;
        }

        private static (RidgeMap Board,(int X,int Y) Parking) ShopCourse(int seat)
        {
            // Real travel witnesses on both banks. The initial parking
            // manoeuvre and a later right-angle turn need different space.
            int seed=seat==0 ? 25619 : 4;
            Require(RidgeMap.TryRollBoard(seed,false,RidgeConfig.Standard.CoverCount,null,out var board),
                $"Unplayable workshop course {seed}");
            var d=IndustrialStart(seat,Side.FarShore,board);
            var view=d.View(seat);
            var map=view.Layout;
            var shop=view.HomeWorks;
            Require(ShopArc(d,view,shop.X,shop.Y,ShopBearing),$"No clear parking turn on {board.Code}");
            var folded=CampusReport.Proposed(seat,view.Own,shop.X,shop.Y,false,ShopBearing,map.Scale);
            int gap=map.Scale.Wall(Hull.Worker)+RidgeMap.ReliefPitch;
            foreach(var (dx,dy) in new[]{(1,0),(-1,0),(0,1),(0,-1),(1,1),(-1,1),(1,-1),(-1,-1)})
            {
                var p=folded.ToWorld(dx*(folded.LocalHalfX+gap),dy*(folded.LocalHalfY+gap));
                var sweep=Duel.ShopSweep(folded,p.X,p.Y);
                var goal=CampusReport.Proposed(seat,view.Own,p.X,p.Y,false,ShopBearing,map.Scale);
                if(map.Fits(goal) && map.Fits(sweep) && board.TimberClear(sweep) &&
                    d.IndustrialFootprintClear(sweep) && d.OpenProjectStand(Hull.Worker,p.X,p.Y))
                    return (board,p);
            }
            throw new InvalidOperationException($"No clear folded travel on {board.Code}, bank {seat}");
        }

        private static int ShopTicks(Duel d,int heading)
        {
            int radius=RidgeScale.Sweep(d.Scale.Get("FS-Travelling"));
            double arc=heading*Math.Ceiling(radius*Math.PI/RidgeHeading.HalfTurn);
            return (int)Math.Ceiling(arc*Duel.Rate/d.Config.WorksSpeed);
        }

        // The original 68231 order has a clear endpoint but encounters
        // an obstruction on the arc. Neither skip it nor lose the order.
        private static void BlockedWorksTurn()
        {
            const int seat=0,goal=RidgeHeading.QuarterTurn;
            var d=IndustrialStart(seat,Side.FarShore);
            using var capture=Scenario.Record(d,seed:IndustrialSeed);
            IndustrialReady(d,seat,false);
            var first=d.View(seat).HomeWorks;
            Scenario.Order(d,seat,new Directive(Maneuver.SiteWorks,0,first.X,first.Y,goal,OrderFlags.Direct));
            Advance(d,ShopTicks(d,goal)+1);
            var view=d.View(seat);
            var held=view.HomeWorks;
            var next=CampusReport.Proposed(seat,view.Own,first.X,first.Y,false,held.Heading+1,d.Scale);
            Require(held.Phase==SitePhase.Moving && held.TargetHeading==goal && held.Heading>0 &&
                held.Heading<goal && (held.X,held.Y)==(first.X,first.Y) &&
                (!view.Layout.Fits(next) || !d.IndustrialFootprintClear(next)) &&
                !d.Apply(seat,new Directive(Maneuver.Found,0,(int)WorksAction.Commission)),
                $"Skipped a blocked turn or stopped short of contact at {held.Heading} on {view.Layout.Code}");
            capture.Capture().Verify();
        }

        // Ordinary orders only. The player archive must accept this history,
        // including a restore while the folded body is still turning.
        private static void RecordWorksTurn(int seat,RidgeMap board)
        {
            const int goal=RidgeHeading.QuarterTurn;
            var d=IndustrialStart(seat,Side.FarShore,board);
            using var capture=Scenario.Record(d,35,17,seed:board.SourceSeed);
            IndustrialReady(d,seat,false);
            var view=d.View(seat);
            var bay=view.HomeWorks;
            // A short parking turn may fit at home while a quarter turn or
            // the larger seated plate does not. Drive to a second berth
            // through the real command stream before recording the turn.
            if(CampusReport.AnchorPreview(view,bay.X,bay.Y,goal)!="" ||
                !ShopArc(d,view,bay.X,bay.Y,goal))
            {
                Require(CampusReport.TryDestination(view,0,true,out int x,out int y),
                    $"No alternative berth on {board.Code}");
                var sweep=Duel.ShopSweep(bay.Footprint(seat,view.Own),x,y);
                Require(board.TimberClear(sweep) && view.Layout.Fits(sweep) && d.IndustrialFootprintClear(sweep) &&
                    CampusReport.AnchorPreview(view,x,y,goal)=="" && ShopArc(d,view,x,y,goal),
                    $"No clear approach, turn and foundation on {board.Code} at {(x,y)}");
                Scenario.Order(d,seat,new Directive(Maneuver.SiteWorks,0,x,y,0,OrderFlags.Direct));
                double dx=x-bay.X,dy=y-bay.Y;
                Advance(d,(int)Math.Ceiling(Math.Sqrt(dx*dx+dy*dy)*Duel.Rate/d.Config.WorksSpeed));
                var arrived=d.View(seat).HomeWorks;
                Require(arrived.Phase==SitePhase.Cold && (arrived.X,arrived.Y,arrived.Heading)==(x,y,0),
                    "Shop did not reach the turning site");
            }
            var first=d.View(seat).HomeWorks;
            int ticks=ShopTicks(d,goal);
            Scenario.Order(d,seat,new Directive(Maneuver.SiteWorks,0,first.X,first.Y,goal,OrderFlags.Direct));
            Advance(d,ticks/2);
            var turning=d.View(seat).HomeWorks;
            int resumeAt=d.Tick;
            Require(turning.Phase==SitePhase.Moving && turning.Heading>0 && turning.Heading<goal &&
                turning.TargetHeading==goal && (turning.X,turning.Y)==(first.X,first.Y),
                "Missing intermediate bearing");
            Until(d,ticks-ticks/2,()=>d.View(seat).HomeWorks.Phase==SitePhase.Cold,"Right-angle turn");
            Order(d,seat,Maneuver.Found,0,(int)WorksAction.Commission);
            Advance(d,d.Config.WorksSeat);
            var landed=ShelterPacket(d,seat);
            Require(landed.HomeWorks.Online && landed.HomeWorks.Heading==goal &&
                (landed.HomeWorks.X,landed.HomeWorks.Y)==(first.X,first.Y) &&
                landed.HomeWorks.Ore(landed.Layout,seat).X>first.X,"Ore tray failed to rotate with the works");
            var match=RecordedMatch.Decode(capture.Capture().Encode());
            match.Verify();
            var replay=match.Open(resumeAt);
            Require(replay.Game.View(seat).HomeWorks.Heading==turning.Heading,"Player restore lost the partial turn");
            replay.Seek(d.Tick);
            Require(replay.Game.SaveState().SequenceEqual(d.SaveState()),"Player restore changed the commissioned works");
        }

        private static void ScaleWorksChecks(int seat,RidgeMap board,(int X,int Y) destination)
        {
            var d=IndustrialStart(seat,Side.Custodians);
            using var capture=Scenario.Record(d,17,11,seed:IndustrialSeed);
            IndustrialReady(d,seat,false);
            d.FrontierDepot(seat);
            var start=d.View(seat);
            var m=start.Layout;
            var worker=Own(d,seat,Hull.Worker);
            const int heading=ShopBearing;
            RidgeSite Plant(int x,int y)=>CampusReport.Proposed(seat,start.Own,x,y,false,heading,m.Scale);
            var size=Plant(0,0);
            var target=OpenStrip(m,size.HalfY+CampusReport.StandOff,size.HalfX,anchor:m.Pad(start.HomePad),accept:(x,y)=>
            {
                var lot=Plant(x,y);
                var face=CampusReport.DoorAt(m,start.Own,x,y,heading:heading);
                return m.Fits(lot) && d.IndustrialFootprintClear(lot) &&
                    d.OpenProjectStand(Hull.Worker,x,y) && d.OpenProjectStand(Hull.Worker,face.X,face.Y);
            });
            var plant=Plant(target.X,target.Y);
            var door=CampusReport.DoorAt(m,start.Own,target.X,target.Y,heading:heading);
            Require(door==plant.ToWorld(0,plant.LocalHalfY+CampusReport.StandOff),"Rotated works door");
            var gap=plant.ToWorld(0,plant.LocalHalfY+m.Scale.Site(Hull.Tower).HalfY+5);
            var obstacle=new RidgeSite(99,seat,Hull.Tower,gap.X,gap.Y,heading,m.Scale);
            var sealedYard=m.WithSites(m.Structures.Append(obstacle).ToArray(),m.Supports);
            Require(sealedYard.Blocked(door.X,door.Y) && sealedYard.Fits(plant),
                "A service door reserved open land outside the foundation");
            var sponsor=Own(d,seat,Hull.Base);
            d.StageReach(worker.Id,door);
            var blocker=d.StageLandmarkActor(1-seat,Hull.Worker,target.X,target.Y);
            var buy=new Directive(Maneuver.SiteWorks,worker.Id,target.X,target.Y,heading,OrderFlags.Direct);
            Require(CampusReport.Preview(d.View(seat),worker.Id,target.X,target.Y,heading)=="" &&
                !d.Apply(1-seat,buy) && d.Apply(seat,buy),"Direct order for occupied plant");
            Advance(d,4);
            var held=ShelterPacket(d,seat);
            Require(held.HomeWorks.Pending && held.HomeWorks.TargetHeading==heading &&
                held.HomeWorks.Left==d.Config.WorksBuild && held.Stock==start.Stock-d.Config.WorksBuildPrice &&
                held.Units.Single(c=>c.Id==worker.Id).RouteHeld,"Occupied plant lost a paid order");
            Require(ShelterPacket(d,1-seat).WorksFor(seat).TargetHeading==0,"Leaked pending plant heading");
            d.DamagePost(sponsor.Id,0);
            d.StageReach(blocker,(worker.X,worker.Y));
            Advance(d,d.Config.WorksBuild);
            var active=ShelterPacket(d,seat);
            Require(active.HomeWorks.Phase==SitePhase.Isolated && active.HomeWorks.Point(m,seat)==target &&
                active.HomeWorks.Heading==heading && active.Stock==held.Stock && active.Units.All(c=>c.Id!=sponsor.Id),
                "Plant receipt or placement changed after a sponsor was lost");
            capture.Capture().Verify();

            var shop=IndustrialStart(seat,Side.FarShore,board);
            using var drive=Scenario.Record(shop,20,15,seed:board.SourceSeed);
            IndustrialReady(shop,seat,false);
            var preview=shop.View(seat);
            var field=preview.Layout;
            var first=preview.HomeWorks;
            var turn=new Directive(Maneuver.SiteWorks,0,first.X,first.Y,heading,OrderFlags.Direct);
            Require(first.Width(Side.FarShore)==field.Scale.Get("FS-Travelling").Width &&
                first.Depth(Side.FarShore)==field.Scale.Get("FS-Travelling").Depth &&
                shop.Apply(seat,turn) && !shop.Apply(seat,turn),"Turn folded works in place");
            shop.Step();
            var turning=ShelterPacket(shop,seat).HomeWorks;
            Require(turning.Heading>0 && turning.Heading<heading && turning.TargetHeading==heading,
                "Folded shop skipped its swept turn");
            Until(shop,ShopTicks(shop,heading),()=>shop.View(seat).HomeWorks.Phase==SitePhase.Cold,"Turn halted");
            var rotated=shop.View(seat).HomeWorks;
            Require(rotated.Heading==heading && rotated.Point(field,seat)==first.Point(field,seat) &&
                rotated.Ore(field,seat)==rotated.Footprint(seat,Side.FarShore).ToWorld(0,-30000),
                "Changing the door moved the works or left the tray behind");
            var parked=Own(shop,seat,Hull.Worker);
            shop.StageReach(parked.Id,destination);
            var move=new Directive(Maneuver.SiteWorks,0,destination.X,destination.Y,heading,OrderFlags.Direct);
            Require(shop.Apply(seat,move),"A parked vehicle remotely vetoed folded travel");
            double dx=destination.X-rotated.X,dy=destination.Y-rotated.Y;
            int trip=(int)Math.Ceiling(Math.Sqrt(dx*dx+dy*dy)*Duel.Rate/shop.Config.WorksSpeed);
            Advance(shop,trip+1);
            var waiting=shop.View(seat).HomeWorks;
            Require(waiting.Phase==SitePhase.Moving && (waiting.TargetX,waiting.TargetY)==destination &&
                waiting.Point(field,seat)!=rotated.Point(field,seat) && !waiting.Footprint(seat,Side.FarShore).Contains(destination.X,destination.Y),
                "Travel crossed an occupied footprint or discarded its order");
            shop.StageReach(parked.Id,(parked.X,parked.Y));
            Until(shop,trip+1,()=>shop.View(seat).HomeWorks.Phase==SitePhase.Cold,"Folded works did not resume");
            var landed=shop.View(seat).HomeWorks;
            Require(landed.Point(field,seat)==destination && landed.Heading==heading,"Folded works lost the requested final pose");
            drive.Capture().Verify();
        }

        private static void ScaleAssemblyChecks(int seat,Hull kind)
        {
            var d=IndustrialStart(seat,RidgeDesigns.Get(kind).Side);
            using var capture=Scenario.Record(d,95,53,seed:IndustrialSeed);
            IndustrialReady(d,seat,true);
            const int heading=73;
            // Exercise the original off-centre, angled launch on real ground.
            RidgeSite Assembly(RidgeSite bay)=>new RidgeSite(bay.Id,seat,kind,
                bay.X+1387,bay.Y-(kind==Hull.Procession ? 25763 : 17654),heading,bay.Scale);
            int host=d.StageConvoy(seat,kind,Assembly);
            d.Step();
            var producer=Actor(d,seat,host);
            var release=Assembly(new RidgeSite(producer));
            int x=release.X,y=release.Y;
            const OrderFlags flags=OrderFlags.Direct|OrderFlags.Exact;
            var order=new Directive(Maneuver.Train,host,(int)kind,0,heading,flags,x,y);
            var worker=Own(d,seat,Hull.Worker);
            d.StageReach(worker.Id,(x,y));
            var initial=d.View(seat);
            Require(!d.Apply(seat,new Directive(Maneuver.Train,host,(int)kind,0,heading,flags,int.MinValue,int.MaxValue)) &&
                !d.Apply(seat,new Directive(Maneuver.Train,host,(int)kind,0,heading,flags,producer.X,producer.Y)) &&
                !d.Apply(1-seat,order) && RidgeDesigns.Eligible(initial,producer,kind,order)=="" &&
                d.Apply(seat,order) && !d.Apply(seat,order),$"{kind} exact assembly eligibility");
            Advance(d,5);
            var stalled=ShelterPacket(d,seat);
            var assembly=stalled.Units.Single(c=>c.Id==host);
            var job=assembly.Jobs.Single();
            var area=RidgeFabrication.Lot(assembly);
            Require(assembly.State==Work.Blocked && assembly.QueueTicks==job.Duration && area.Heading==heading &&
                (area.X,area.Y)==(x,y) && !RidgeFabrication.Reserved(stalled,area) &&
                stalled.Stock==initial.Stock-job.Alloy && stalled.Rare==initial.Rare-job.Rare,
                "Paid assembly redirected or advanced over an occupied body");
            d.StageReach(worker.Id,(worker.X,worker.Y));
            d.Step();
            var begun=d.View(seat);
            var edge=area.ToWorld(area.LocalHalfX+3000,0);
            var beyond=new RidgeSite(0,seat,Hull.Tower,edge.X,edge.Y,1000,1000,heading);
            Require(RidgeFabrication.Reserved(begun,area) && !RidgeFabrication.Reserved(begun,beyond) &&
                begun.Units.Single(c=>c.Id==host).Jobs.Single().Equals(job),"Turning envelope still reserved");
            int other=begun.Units.Single(c=>c.Kind==producer.Kind && c.Seat==seat && c.Id!=host).Id;
            d.StageIndustrialOutage(other,true);
            Advance(d,20);
            var interrupted=Actor(d,seat,host);
            Require(interrupted.QueueTicks==begun.Units.Single(c=>c.Id==host).QueueTicks &&
                interrupted.Jobs.Single().Equals(job) && RidgeFabrication.Location(interrupted)==(x,y),
                "Losing the paired facility advanced or replaced the paid assembly");
            d.StageIndustrialOutage(other,false);
            Until(d,job.Duration*3+job.DeployTicks,()=>Actor(d,seat,host).Queued==0,"Paid landmark did not emerge");
            var released=d.View(seat);
            var child=released.Units.Single(c=>c.Seat==seat && c.Kind==kind);
            Require((child.X,child.Y)==(x,y) && child.Heading==heading &&
                released.Stock==stalled.Stock && released.Rare==stalled.Rare &&
                !d.Apply(seat,new Directive(Maneuver.CancelJob,host,job.Id)),"Landmark issued twice or redirected");
            capture.Capture().Verify();
        }

        private static void ScaleFreightChecks(int seat)
        {
            var d=IndustrialStart(seat,Side.FarShore);
            using var capture=Scenario.Record(d,31,17,seed:IndustrialSeed);
            IndustrialReady(d,seat,true);
            d.StageProjectCharter(seat,seat+1);
            // Preserve the two 50 m crane centres and both directed unloads
            // as a group. Select by foundations and a loaded turn and sweep
            // before any orders. Neither crane may cover the other source.
            const int separation=50000,sourceOffset=18000,dropOffset=18137,dropY=113;
            const int start=19100,guardOffset=11500,heading=127;
            int sign=seat==0?-1:1;
            var ground=d.View(seat).Layout;
            bool Supported(int a,int b)
            {
                var origin=new RidgeSite(0,seat,Hull.Crane,a,b,scale:d.Scale);
                var receiver=new RidgeSite(0,seat,Hull.Crane,a,b-separation,scale:d.Scale);
                var shop=new RidgeSite(0,seat,Hull.Workshop,a+sign*sourceOffset,b,scale:d.Scale);
                var replacementLot=new RidgeSite(0,seat,Hull.Radiator,shop.X,shop.Y,scale:d.Scale);
                var redirect=new RidgeSite(0,seat,Hull.Workshop,a-sign*dropOffset,b+dropY,heading,d.Scale);
                var delivery=new RidgeSite(0,seat,Hull.Workshop,a+sign*dropOffset,receiver.Y-dropY,heading,d.Scale);
                int gun=a-sign*guardOffset;
                if(!ground.Fits(origin) || !ground.Fits(receiver) || !ground.Fits(shop) ||
                    !ground.Fits(replacementLot) || !ground.Fits(redirect) || !ground.Fits(delivery) ||
                    !d.OpenProjectStand(Hull.Heavy,gun,b) || !ground.FireLine(gun,b,a,b) ||
                    !d.OpenProjectStand(Hull.Mover,a,b-start)) return false;
                var hook=RidgeConvoy.Door(receiver,Hull.Mover,3);
                var lane=ground.WithSites(ground.Structures.Append(origin).Append(receiver)
                    .Append(replacementLot).ToArray(),ground.Supports);
                return lane.Fits(redirect) && lane.Fits(delivery) &&
                    RidgeConvoy.Fits(lane,Hull.Heavy,gun,b) &&
                    lane.TurnClear(Hull.Mover,a,b-start,hook.X,hook.Y);
            }
            var centre=OpenStrip(ground,separation/2,d.Scale.Wall(Hull.Mover),anchor:ground.Pad(d.View(seat).HomePad),
                accept:(a,b)=>Supported(a,b+separation/2));
            int x=centre.X,y=centre.Y+separation/2;
            int near=d.StageLandmarkActor(seat,Hull.Crane,x,y);
            int far=d.StageLandmarkActor(seat,Hull.Crane,x,y-separation);
            int source=d.StageLandmarkActor(seat,Hull.Workshop,x+sign*sourceOffset,y);
            int mover=d.StageLandmarkActor(seat,Hull.Mover,x,y-start);
            int guard=d.StageLandmarkActor(1-seat,Hull.Heavy,x-sign*guardOffset,y);
            Order(d,1-seat,Maneuver.Stance,guard,(int)FirePolicy.Hold);
            var original=Actor(d,seat,source);
            d.DamagePost(source,original.Health-17);
            var cautious=new Directive(Maneuver.Operate,mover,(int)FieldOp.MoveShop,source,0,OrderFlags.Cautious);
            Require(!d.Apply(seat,cautious) &&
                d.Apply(seat,new Directive(Maneuver.Operate,mover,(int)FieldOp.MoveShop,source,0,OrderFlags.Direct)),
                "Risk posture at an exposed crane");
            int wall=d.Scale.Wall(Hull.Heavy);
            var retreat=d.View(1-seat);
            d.StageReach(guard,OpenStrip(retreat.Layout,wall,wall,anchor:retreat.Layout.Pad(retreat.HomePad),
                accept:(a,b)=>d.OpenForStage(guard,a,b)));
            Until(d,2*d.Config.Duration(Hull.Workshop),()=>Actor(d,seat,mover).Detail.Load==source,"Pack workshop");
            var vehicle=Actor(d,seat,mover);
            Require(vehicle.Detail.Destination==near && vehicle.Detail.Mode==FieldOp.None &&
                !RidgeFabrication.Reserved(d.View(seat),new RidgeSite(original)),"Direct lift silently chose an address");
            int replacement=d.StageLandmarkActor(seat,Hull.Radiator,original.X,original.Y);
            var returning=Scenario.Fork(capture.Capture(),d.Tick);
            var sendHome=new Directive(Maneuver.Operate,mover,(int)FieldOp.Return,flags:OrderFlags.Direct);
            Require(returning.Apply(seat,sendHome),"Request voluntary return");
            Advance(returning,12);
            var refused=Actor(returning,seat,mover);
            Require(refused.Detail.Load==source && refused.Detail.Returning && refused.RouteHeld &&
                refused.Detail.Left==refused.Detail.Total && !returning.View(seat).Units.Any(c=>c.Id==source),
                "Reused origin forced a relocation or double occupation");
            int dx=x+sign*dropOffset,dy=y-separation-dropY;
            const OrderFlags flags=OrderFlags.Direct|OrderFlags.Exact;
            var local=new Directive(Maneuver.Operate,mover,(int)FieldOp.Unload,0,heading,flags,x-sign*dropOffset,y+dropY);
            Require(returning.Apply(seat,local),"Redirect held return to an exact in-reach unloading point");
            Advance(returning,d.Config.Duration(Hull.Workshop));
            var replaced=Actor(returning,seat,source);
            Require((replaced.X,replaced.Y)==(local.X2,local.Y2) && replaced.Heading==local.Heading,
                "In-reach unload substituted a preset");
            var send=new Directive(Maneuver.Operate,mover,(int)FieldOp.Relocate,far,heading,flags,dx,dy);
            Require(!d.Apply(1-seat,send) &&
                !d.Apply(seat,new Directive(Maneuver.Operate,mover,(int)FieldOp.Relocate,far,heading,flags,x,y)) &&
                d.Apply(seat,send),"Freight reach or authority");
            Until(d,2000,()=>Actor(d,seat,mover).Detail.Mode==FieldOp.Unload,"Approach receiving hook");
            Advance(d,9);
            var before=Actor(d,seat,mover);
            d.StageIndustrialOutage(far,true);
            Advance(d,15);
            var held=ShelterPacket(d,seat).Units.Single(c=>c.Id==mover);
            Require(held.RouteHeld && held.Detail.Load==source && held.Detail.Left==before.Detail.Left &&
                !held.Detail.Returning && held.PlannedHeading==heading && (held.Detail.SurveyX,held.Detail.SurveyY)==(dx,dy),
                "Receiver loss discarded elapsed work, address or load");
            var history=RecordedMatch.Read(capture.Capture().Encode());
            history.Verify();
            var detour=Scenario.Fork(history,d.Tick);
            Order(detour,seat,Maneuver.Stop,mover);
            var escape=new Directive(Maneuver.March,mover,held.X,held.Y+1500,0,OrderFlags.Direct|OrderFlags.Exact);
            Require(detour.Apply(seat,escape),"Manual detour after a crane was lost");
            Until(detour,180,()=>At(Actor(detour,seat,mover),(escape.X,escape.Y)),"Stale receiver cancelled manual movement");
            Require(Actor(detour,seat,mover).Detail.Load==source && !detour.View(seat).Units.Any(c=>c.Id==source),
                "Manual detour duplicated or lost freight");
            var restored=Scenario.Fork(history,d.Tick);
            foreach(var game in new[]{d,restored})
            {
                game.StageIndustrialOutage(far,false);
                Advance(game,held.Detail.Left);
                var end=game.View(seat);
                var lot=end.Units.Single(c=>c.Id==source);
                Require(lot.Health==original.Health-17 && lot.Heading==heading && (lot.X,lot.Y)==(dx,dy) &&
                    end.Units.Count(c=>c.Id==replacement)==1 && end.Units.Single(c=>c.Id==mover).Detail.Load==0 &&
                    !game.Apply(seat,send),"Unpacking duplicated, repaired or redirected the shop");
            }
            Require(d.SaveState().SequenceEqual(restored.SaveState()),"Interrupted lift diverged after restore");
            capture.Capture().Verify();
        }

        // Isolate the body check from grade, work orders and escrow. Move
        // the proposed support along the outside of a real opening. The
        // last blocked millimetre clears the body but would trap its owner.
        private static void IndustrialWall()
        {
            var survey=ConvoyBoard(IndustrialSeed);
            var game=Scenario.Open(Arena.Ridge,Side.Custodians,Side.FarShore,survey:survey);
            for(int seat=0;seat<RidgeMap.Banks;seat++)
            {
                var v=game.View(seat);
                int sign=seat==0 ? -1 : 1;
                var scale=v.Layout.Scale;
                var patrol=v.Units.Where(u=>u.Seat==seat && u.Kind==Hull.Patrol)
                    .OrderByDescending(u=>sign*u.X).First();
                int wall=scale.Wall(patrol.Kind);
                var sample=CampusReport.Proposed(seat,v.Own,0,0,true,scale:scale);
                RidgeSite AtGap(int gap)=>CampusReport.Proposed(seat,v.Own,
                    patrol.X+sign*(sample.HalfX+gap),patrol.Y,true,scale:scale);
                var limit=AtGap(wall);
                Require(scale.MaximumFoundationExtent>=wall &&
                    !Duel.IndustryOverlap(limit,v,patrol) && !game.IndustrialFootprintClear(limit) &&
                    game.IndustrialFootprintClear(AtGap(wall+1)),
                    $"Works movement clearance on bank {seat} at {wall} mm");
            }
        }

        internal static void ScaleIndustrialChecks()
        {
            IndustrialWall();
            BlockedWorksTurn();
            foreach(int seat in new[]{0,1})
            {
                var course=ShopCourse(seat);
                RecordWorksTurn(seat,course.Board);
                ScaleWorksChecks(seat,course.Board,course.Parking);
                ScaleAssemblyChecks(seat,Hull.Mover);
                ScaleAssemblyChecks(seat,Hull.Procession);
                ScaleFreightChecks(seat);
            }
            Console.WriteLine("PASS both banks industrial rotation, held payment, exact assembly and recoverable freight");
        }
    }
}
