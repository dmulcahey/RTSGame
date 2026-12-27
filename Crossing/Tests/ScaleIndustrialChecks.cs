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
        private static Duel IndustrialStart(int seat,Side side)
        {
            var rules=Preset((GridField("startAlloy"),1800),(GridField("startRare"),200),
                (GridField("worksSeat"),30),(GridField("worksBuild"),30),(GridField("worksSpeed"),4500),
                (GridField("basePower"),8),(GridField("baseCompute"),8),(GridField("deployTicks"),15),
                (GridField("fog"),1),(GridField("weatherTicks"),0));
            var west=seat==0 ? side : side==Side.Custodians ? Side.FarShore : Side.Custodians;
            var east=west==Side.Custodians ? Side.FarShore : Side.Custodians;
            return new Duel(Arena.Ridge,west,east,rules,false,ConvoyBoard(IndustrialSeed),worldScale:true);
        }

        private static void IndustrialReady(Duel d,int seat,bool commissioned)
        {
            Require(d.Apply(0,Ready) && d.Apply(1,Ready) && d.BothReady,"Industrial deployment conflict");
            if(!commissioned) return;
            Order(d,seat,Maneuver.Found,0,(int)WorksAction.Commission);
            Advance(d,d.Config.WorksSeat);
            Require(d.View(seat).HomeWorks.Online,"Commission for industry");
        }

        // Ordinary orders only. The player archive must accept this history,
        // including a restore while the folded body is still turning.
        private static void RecordWorksTurn(int seat)
        {
            var d=IndustrialStart(seat,Side.FarShore);
            using var capture=Scenario.Record(d,35,17,seed:IndustrialSeed);
            IndustrialReady(d,seat,false);
            var first=d.View(seat).HomeWorks;
            Scenario.Order(d,seat,new Directive(Maneuver.SiteWorks,0,first.X,first.Y,900,OrderFlags.Direct));
            Advance(d,47);
            var turning=d.View(seat).HomeWorks;
            int resumeAt=d.Tick;
            Require(turning.Phase==SitePhase.Moving && turning.Heading>0 && turning.Heading<900,
                "Missing intermediate bearing");
            Until(d,300,()=>d.View(seat).HomeWorks.Phase==SitePhase.Cold,"Right-angle turn");
            Order(d,seat,Maneuver.Found,0,(int)WorksAction.Commission);
            Advance(d,d.Config.WorksSeat);
            var landed=ShelterPacket(d,seat);
            Require(landed.HomeWorks.Online && landed.HomeWorks.Heading==900 &&
                landed.HomeWorks.Ore(landed.Layout,seat).X>first.X,"Ore tray failed to rotate with the works");
            var match=RecordedMatch.Decode(capture.Capture().Encode());
            match.Verify();
            var replay=match.Open(resumeAt);
            Require(replay.Game.View(seat).HomeWorks.Heading==turning.Heading,"Player restore lost the partial turn");
            replay.Seek(d.Tick);
            Require(replay.Game.SaveState().SequenceEqual(d.SaveState()),"Player restore changed the commissioned works");
        }

        private static void ScaleWorksChecks(int seat)
        {
            var d=IndustrialStart(seat,Side.Custodians);
            using var capture=Scenario.Record(d,17,11,seed:IndustrialSeed);
            IndustrialReady(d,seat,false);
            var start=d.View(seat);
            var m=start.Layout;
            var worker=Own(d,seat,Hull.Worker);
            var target=m.SurveyPoint(seat,166483,196729);
            const int heading=137;
            var plant=CampusReport.Proposed(seat,start.Own,target.X,target.Y,false,true,heading);
            var door=CampusReport.DoorAt(m,start.Own,target.X,target.Y,heading:heading);
            Require(door==plant.ToWorld(0,plant.LocalHalfY+CampusReport.StandOff),"Rotated works door");
            var gap=plant.ToWorld(0,plant.LocalHalfY+RidgeScale.Site(Hull.Tower).HalfY+5);
            var obstacle=new RidgeSite(true,99,seat,Hull.Tower,gap.X,gap.Y,heading);
            var sealedYard=m.WithSites(m.Structures.Append(obstacle).ToArray(),m.Supports);
            Require(sealedYard.Blocked(door.X,door.Y) && CampusReport.Fits(sealedYard,plant,start.Own,false),
                "A service door reserved open land outside the foundation");
            var sponsor=Own(d,seat,Hull.Base);
            var backup=m.SurveyPoint(seat,151000,143000);
            d.StageLandmarkActor(seat,Hull.Depot,backup.X,backup.Y);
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

            var shop=IndustrialStart(seat,Side.FarShore);
            using var drive=Scenario.Record(shop,20,15,seed:IndustrialSeed);
            IndustrialReady(shop,seat,false);
            var first=shop.View(seat).HomeWorks;
            var turn=new Directive(Maneuver.SiteWorks,0,first.X,first.Y,heading,OrderFlags.Direct);
            Require(first.Width(Side.FarShore)==RidgeScale.Get("FS-Travelling").Width &&
                first.Depth(Side.FarShore)==RidgeScale.Get("FS-Travelling").Depth &&
                shop.Apply(seat,turn) && !shop.Apply(seat,turn),"Turn folded works in place");
            shop.Step();
            var turning=ShelterPacket(shop,seat).HomeWorks;
            Require(turning.Heading>0 && turning.Heading<heading && turning.TargetHeading==heading,
                "Folded shop skipped its swept turn");
            Until(shop,120,()=>shop.View(seat).HomeWorks.Phase==SitePhase.Cold,"Turn halted");
            var rotated=shop.View(seat).HomeWorks;
            Require(rotated.Heading==heading && rotated.Point(m,seat)==first.Point(m,seat) &&
                rotated.Ore(m,seat)==rotated.Footprint(seat,Side.FarShore).ToWorld(0,-30000),
                "Changing the door moved the works or left the tray behind");
            var parked=Own(shop,seat,Hull.Worker);
            var destination=m.SurveyPoint(seat,149137,198743);
            shop.StageReach(parked.Id,destination);
            var move=new Directive(Maneuver.SiteWorks,0,destination.X,destination.Y,heading,OrderFlags.Direct);
            Require(shop.Apply(seat,move),"A parked vehicle remotely vetoed folded travel");
            Advance(shop,240);
            var waiting=shop.View(seat).HomeWorks;
            Require(waiting.Phase==SitePhase.Moving && (waiting.TargetX,waiting.TargetY)==destination &&
                waiting.Point(m,seat)!=rotated.Point(m,seat) && !waiting.Footprint(seat,Side.FarShore).Contains(destination.X,destination.Y),
                "Travel crossed an occupied footprint or discarded its order");
            shop.StageReach(parked.Id,(parked.X,parked.Y));
            Until(shop,360,()=>shop.View(seat).HomeWorks.Phase==SitePhase.Cold,"Folded works did not resume");
            var landed=shop.View(seat).HomeWorks;
            Require(landed.Point(m,seat)==destination && landed.Heading==heading,"Folded works lost the requested final pose");
            drive.Capture().Verify();
        }

        private static void ScaleAssemblyChecks(int seat,Hull kind)
        {
            var d=IndustrialStart(seat,RidgeDesigns.Get(kind).Side);
            using var capture=Scenario.Record(d,95,53,seed:IndustrialSeed);
            IndustrialReady(d,seat,true);
            int host=d.StageConvoy(seat,kind);
            d.Step();
            var producer=Actor(d,seat,host);
            int x=producer.X+1387,y=producer.Y-(kind==Hull.Procession?25763:17654);
            const int heading=73;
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
            var beyond=new RidgeSite(0,seat,Hull.Tower,edge.X,edge.Y,1000,1000,heading,true);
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
            int sign=seat==0?-1:1,x=OriginX+sign*150000,y=SouthY-120000;
            int near=d.StageLandmarkActor(seat,Hull.Crane,x,y);
            int far=d.StageLandmarkActor(seat,Hull.Crane,x,y-50000);
            int source=d.StageLandmarkActor(seat,Hull.Workshop,x+sign*18000,y);
            int mover=d.StageLandmarkActor(seat,Hull.Mover,x,y-19100);
            int guard=d.StageLandmarkActor(1-seat,Hull.Heavy,x-sign*11500,y);
            Order(d,1-seat,Maneuver.Stance,guard,(int)FirePolicy.Hold);
            var original=Actor(d,seat,source);
            d.DamagePost(source,original.Health-17);
            var cautious=new Directive(Maneuver.Operate,mover,(int)FieldOp.MoveShop,source,0,OrderFlags.Cautious);
            Require(!d.Apply(seat,cautious) &&
                d.Apply(seat,new Directive(Maneuver.Operate,mover,(int)FieldOp.MoveShop,source,0,OrderFlags.Direct)),
                "Risk posture at an exposed crane");
            d.StageReach(guard,d.View(seat).Layout.SurveyPoint(1-seat,151000,143000));
            Until(d,2*d.Config.Duration(Hull.Workshop),()=>Actor(d,seat,mover).Detail.Load==source,"Pack workshop");
            var vehicle=Actor(d,seat,mover);
            Require(vehicle.Detail.Destination==near && vehicle.Detail.Mode==FieldOp.None &&
                !RidgeActions.PadReserved(d.View(seat),new RidgeSite(original)),"Direct lift silently chose an address");
            int replacement=d.StageLandmarkActor(seat,Hull.Radiator,original.X,original.Y);
            var returning=Scenario.Fork(capture.Capture(),d.Tick);
            var sendHome=new Directive(Maneuver.Operate,mover,(int)FieldOp.Return,flags:OrderFlags.Direct);
            Require(returning.Apply(seat,sendHome),"Request voluntary return");
            Advance(returning,12);
            var refused=Actor(returning,seat,mover);
            Require(refused.Detail.Load==source && refused.Detail.Returning && refused.RouteHeld &&
                refused.Detail.Left==refused.Detail.Total && !returning.View(seat).Units.Any(c=>c.Id==source),
                "Reused origin forced a relocation or double occupation");
            int dx=x+sign*18137,dy=y-50113;
            const int heading=127;
            const OrderFlags flags=OrderFlags.Direct|OrderFlags.Exact;
            var local=new Directive(Maneuver.Operate,mover,(int)FieldOp.Unload,0,heading,flags,x-sign*18137,y+113);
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
            var survey=ConvoyBoard(IndustrialSeed).WithEstuary();
            var game=Scenario.Open(Arena.Ridge,Side.Custodians,Side.FarShore,survey:survey);
            for(int seat=0;seat<RidgeMap.Banks;seat++)
            {
                var v=game.View(seat);
                int sign=seat==0 ? -1 : 1;
                var scale=v.Layout.Scale;
                var patrol=v.Units.Where(u=>u.Seat==seat && u.Kind==Hull.Patrol)
                    .OrderByDescending(u=>sign*u.X).First();
                int wall=scale.Wall(patrol.Kind);
                var sample=CampusReport.Proposed(seat,v.Own,0,0,true,true,scale:scale);
                RidgeSite AtGap(int gap)=>CampusReport.Proposed(seat,v.Own,
                    patrol.X+sign*(sample.HalfX+gap),patrol.Y,true,true,scale:scale);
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
            foreach(int seat in new[]{0,1})
            {
                RecordWorksTurn(seat);
                ScaleWorksChecks(seat);
                ScaleAssemblyChecks(seat,Hull.Mover);
                ScaleAssemblyChecks(seat,Hull.Procession);
                ScaleFreightChecks(seat);
            }
            Console.WriteLine("PASS both banks industrial rotation, held payment, exact assembly and recoverable freight");
        }
    }
}
