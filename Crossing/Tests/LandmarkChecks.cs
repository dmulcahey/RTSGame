#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using static Crossing.RidgeLayout;

namespace Crossing
{
    public sealed partial class Duel
    {
        internal bool OpenProjectStand(Hull kind, int x, int y) =>
            RidgeConvoy.Fits(CurrentPassages, kind, x, y) &&
            !units.Exists(u => TargetOverlap(kind, x, y, u.Kind, u.MapX, u.MapY, Scale));

        // Isolate a late-game road. Stage researched actors on legal ground.
        // Movement, occupation, grid allocation and all orders use the game.
        internal int StageLandmarkActor(int seat, Hull kind, int x, int y)
        {
            var __semanticPoint = Scenario.SemanticSetup.Before(this);
            var __semanticResult = StageLandmarkActorSemanticCore(seat, kind, x, y);
            if (__semanticPoint != null)
                Scenario.SemanticSetup.RecordGenerated(__semanticPoint, this, (tick, cursor, sha) =>
                    new Scenario.ActorPreparation(tick, cursor, sha, seat, kind, x, y, __semanticResult));
            return __semanticResult;
        }

        private int StageLandmarkActorSemanticCore(int seat, Hull kind, int x, int y)
        {
            using var edit = new Scenario.Edit(this);
            if (RidgeStats.Mobile(kind))
            {
                if (!OpenProjectStand(kind, x, y))
                    throw new InvalidOperationException($"No clearance for {kind} at {x},{y}");
            }
            else
            {
                var site = new RidgeSite(0, seat, kind, x, y, scale: Scale);
                if (!CurrentPassages.Fits(site) || units.Exists(c => c.Health > 0 && OnFootprint(layout, site,
                    sides[c.Seat], c.Kind, c.MapX, c.MapY, c.Heading, c.FaceX, c.FaceY)))
                    throw new InvalidOperationException($"Illegal {kind} fixture at {x},{y}");
            }
            var u = RidgeAdd(seat, kind, (x, y));
            // Match ordinary vehicle release before the first march. The
            // doorway and the swept hull must agree at rest as well.
            if (RidgeConvoy.Large(kind)) u.Heading = TravelHeading(u);
            if (!RidgeStats.Mobile(kind)) RefreshBuildings();
            return u.Id;
        }

        internal void StageProjectCharter(int seat, int branch)
        {
            var __semanticPoint = Scenario.SemanticSetup.Before(this);
            StageProjectCharterSemanticCore(seat, branch);
            if (__semanticPoint != null)
                Scenario.SemanticSetup.RecordGenerated(__semanticPoint, this, (tick, cursor, sha) =>
                    new Scenario.CharterPreparation(tick, cursor, sha, seat, branch));
        }

        private void StageProjectCharterSemanticCore(int seat, int branch)
        {
            using var edit = new Scenario.Edit(this);
            study[seat].Branch = branch;
        }
    }

    public static partial class DuelChecks
    {
        private const int ServiceLane = 8000, WorkshopApproach = 21000;

        private static (Duel Game, int Unit, int Near, int Far, int Lot) ProjectRoad(
            int seat, Hull kind, Hull payload = Hull.Radiator, bool fog = false, bool river = false, bool solo = false,
            bool firstExit = false,RidgeMap? survey = null,bool disconnected=false)
        {
            bool custodians = kind == Hull.Procession;
            // Both widths see a contested field installation. Ordinary haul
            // controls stay on their original unmodified production draw.
            var map=survey ?? (river ? Scenario.Situation.Proposals(PassageBoard(
                m=>FreightFootings(m.ForDeployment(),seat,payload).Any(),
                "dry freight handoff with two usable bridge faces",seat==1,ProjectSeed)) : RidgeMap.Generate(ProjectSeed));
            var config = Preset((GridField("startAlloy"), 2000), (GridField("startRare"), 500),
                (GridField("fog"), fog ? 1 : 0), (GridField("weatherTicks"), 0));
            bool firstCU = (seat == 0) == custodians;
            var d = Scenario.Open(Arena.Ridge, firstCU ? Side.Custodians : Side.FarShore,
                firstCU ? Side.FarShore : Side.Custodians, config, solo, map, freePlacement: true);
            Require(d.Apply(0, Ready) && d.Apply(1, Ready), "Project readiness");
            Order(d, seat, Maneuver.Found, 0, (int)WorksAction.Commission);
            Advance(d, config.WorksSeat);
            Require(d.View(seat).HomeWorks.Online, "Commission project supply");
            d.StageProjectCharter(seat, seat + 1);
            if(custodians)
            {
                var home=d.View(seat);
                return ConcourseRoad(d,seat,home.Layout,home.HomePad);
            }
            var (unit,near,far,lot)=FreightRoad(d,seat,payload,river,firstExit,disconnected);
            return (d,unit,near,far,lot);
        }

        private static (int Unit,int Near,int Far,int Lot) FreightRoad(Duel d,int seat,Hull payload,
            bool river=false,bool firstExit=false,bool disconnected=false)
        {
            const Hull station=Hull.Crane, kind=Hull.Mover;
            var initial=d.View(seat);
            var ground=initial.Layout;
            int pad=initial.HomePad,pitch=RidgeMap.ReliefPitch;
            var footing=river ? FreightFootings(ground,seat,payload).FirstOrDefault(f=>
                d.IndustrialFootprintClear(f.Crane) && d.IndustrialFootprintClear(f.Lot) &&
                d.OpenProjectStand(Hull.Worker,f.FirstFace.X,f.FirstFace.Y) &&
                d.OpenProjectStand(Hull.Worker,f.SecondFace.X,f.SecondFace.Y) &&
                Enumerable.Range(0,RidgeSite.ExitCount).Select(i=>RidgeConvoy.Door(f.Crane,kind,i))
                    .Any(p=>d.OpenProjectStand(kind,p.X,p.Y) && !RidgeConvoy.Blocks(f.Lot,kind,p.X,p.Y))) : default;
            if(river && footing.Lot.Kind!=payload)
                throw new InvalidOperationException($"No occupied dry freight footing at home {pad} for {ground.Code}");
            // Translate the crane pair on actual ground assigned to this
            // player. Preserve the 50 m haul and both possible loading sides.
            // Packing and reversal need a clear hook. The participant's
            // starting district can lack room for both cranes and a yard.
            foreach(var home in Enumerable.Range(0,(firstExit || disconnected) && !river ? ground.ActivePads : 1)
                .Select(i=>ground.Pad((pad+i)%ground.ActivePads)))
            for(int ring=0;ring<=HomeDepth/pitch;ring++)
            for(int dx=-ring;dx<=ring;dx++)
            for(int dy=-ring;dy<=ring;dy++)
            foreach(int sign in new[]{-1,1})
            {
                if(Math.Max(Math.Abs(dx),Math.Abs(dy))!=ring || river && sign>0) continue;
                int x=home.X+dx*pitch, y=home.Y+dy*pitch;
                int px=river?footing.Crane.X:x;
                int py=river?footing.Crane.Y:y;
                var b=new RidgeSite(0,seat,station,x,y-50000,scale:d.Scale);
                if(!ground.Fits(b) || !d.IndustrialFootprintClear(b)) continue;
                var a=new RidgeSite(0,seat,station,px,py,scale:d.Scale);
                if(!ground.Fits(a) || !d.IndustrialFootprintClear(a) || a.Overlaps(b)) continue;
                var lotSite=river?footing.Lot:new RidgeSite(0,seat,payload,px+sign*18000,py,scale:d.Scale);
                if(!ground.Fits(lotSite) || !d.IndustrialFootprintClear(lotSite) || a.Overlaps(lotSite) ||
                    RidgeActions.LiftReach(b.X,b.Y,lotSite.X,lotSite.Y)) continue;
                if(river && (lotSite.Overlaps(b) ||
                    ground.MeetsLanding(footing.Span,ground.SpanNearY(footing.Span),ground.SpanFarY(footing.Span),b) ||
                    RidgeConvoy.Blocks(b,Hull.Worker,footing.FirstFace.X,footing.FirstFace.Y) ||
                    RidgeConvoy.Blocks(b,Hull.Worker,footing.SecondFace.X,footing.SecondFace.Y))) continue;
                var cranes=ground.Structures.Append(a).Append(b);
                var roads=ground.WithSites(cranes.Append(lotSite).ToArray(),ground.Supports);
                // A legal departure footprint can still strand the packed shop.
                // Test the loaded corridor after the lot leaves the live terrain.
                var loaded=river || firstExit && !disconnected ? null : ground.WithSites(cranes.ToArray(),ground.Supports);
                for(int i=0;i<RidgeSite.ExitCount;i++)
                {
                    var point=RidgeConvoy.Door(a,kind,i);
                    if((!river && point.Y>=py) || !RidgeConvoy.Fits(roads,kind,point.X,point.Y) ||
                        !d.OpenProjectStand(kind,point.X,point.Y) ||
                        river && !RidgeActions.LiftReach(a.X,a.Y,point.X,point.Y)) continue;
                    if(loaded!=null)
                    {
                        bool clear=FreightLaneClear(loaded,point,lotSite,b);
                        if(disconnected ? clear || !RidgeActions.LiftReach(a.X,a.Y,point.X,point.Y) ||
                            !FreightReceiverDisconnected(loaded,point,b) : !clear) continue;
                    }
                    int near=d.StageLandmarkActor(seat,station,a.X,a.Y);
                    int far=d.StageLandmarkActor(seat,station,b.X,b.Y);
                    int lot=d.StageLandmarkActor(seat,payload,lotSite.X,lotSite.Y);
                    int unit=d.StageLandmarkActor(seat,kind,point.X,point.Y);
                    return (unit,near,far,lot);
                }
            }
            throw new InvalidOperationException($"No {kind} test road at home {pad} for {ground.Code}");
        }

        // Grid service depends on two powered sites. Only the first needs
        // a launch bay and a straight workshop lane beside the waiting crew.
        private static (Duel,int,int,int,int) ConcourseRoad(Duel d,int seat,RidgeMap ground,int pad)
        {
            const Hull kind=Hull.Procession,station=Hull.Substation;
            var sites=ground.MainlandSites(pad);
            RidgeSite Bay((int X,int Y) p)=>new RidgeSite(0,seat,station,p.X,p.Y,scale:d.Scale);
            foreach(var site in sites)
            {
                var bay=Bay(site);
                var (x,y)=RidgeConvoy.Door(bay,kind,2);
                if(!d.OpenProjectStand(kind,x,y) || !ground.TurnClear(kind,x,y,x,y-ServiceLane) ||
                    !d.OpenProjectStand(Hull.Worker,x+WorkshopApproach,y) ||
                    !RidgeConvoy.Clear(ground,Hull.Worker,x+WorkshopApproach,y,x,y) ||
                    !ground.FireLine(x,y,x+WorkshopApproach,y) ||
                    !ground.Fits(bay) || !d.IndustrialFootprintClear(bay)) continue;
                int radius=d.Scale.Wall(kind);
                var lane=new RidgeSite(0,seat,kind,x,y,Math.Max(radius,WorkshopApproach+d.Scale.Wall(Hull.Worker)),
                    radius+ServiceLane,scale:d.Scale);
                foreach(var other in sites)
                {
                    var second=Bay(other);
                    if(second.Overlaps(bay) || second.Overlaps(lane) ||
                        !ground.Fits(second) || !d.IndustrialFootprintClear(second)) continue;
                    int near=d.StageLandmarkActor(seat,station,bay.X,bay.Y);
                    int far=d.StageLandmarkActor(seat,station,second.X,second.Y);
                    return (d,d.StageLandmarkActor(seat,kind,x,y),near,far,0);
                }
            }
            throw new InvalidOperationException($"No supported workshop lane at home {pad} for {ground.Code}");
        }

        private static bool ClearFreightSpan(RidgeMap ground,int span)
        {
            if(!ground.CanBridge(span,ground.SpanNearY(span),ground.SpanFarY(span))) return false;
            for(int end=0;end<2;end++)
            {
                var face=CrewStand(ground,span,end);
                if(!RidgeConvoy.Fits(ground,Hull.Worker,face.X,face.Y)) return false;
            }
            return true;
        }

        // Lift the shop from one of the actual dry shoes. The opposite
        // contractor needs the work face at its own surveyed latitude.
        private static IEnumerable<(int Span,RidgeSite Crane,RidgeSite Lot,(int X,int Y) FirstFace,(int X,int Y) SecondFace)>
            FreightFootings(RidgeMap ground,int seat,Hull payload)
        {
            const int reach=RidgeActions.CraneReach;
            var size=ground.Scale.Site(payload);
            int half=Math.Min(size.HalfX,size.HalfY);
            for(int span=ground.PublicCount;span<ground.SpanCount;span++)
            {
                if(!ClearFreightSpan(ground,span)) continue;
                int near=ground.SpanNearY(span),far=ground.SpanFarY(span);
                int width=ground.FullHalfWidth(span),lip=width+Math.Max(size.HalfX,size.HalfY)-1;
                var west=CrewStand(ground,span,0);
                var east=CrewStand(ground,span,1);
                var a=ground.BridgeAnchor(span,0);
                var b=ground.BridgeAnchor(span,1);
                double dx=b.X-(double)a.X,dy=b.Y-(double)a.Y,length=Math.Sqrt(dx*dx+dy*dy);
                double c=dx/length,s=dy/length;
                (int X,int Y) Along((int X,int Y) p,int forward,int across) =>
                    (p.X+(int)Math.Round(c*forward-s*across),p.Y+(int)Math.Round(s*forward+c*across));
                foreach(int end in new[]{0,1})
                foreach(int shift in new[]{0,width/2,-width/2,width,-width,lip,-lip})
                foreach(int inset in new[]{half-1,half/2,0,-half/2})
                {
                    var shoe=end==0 ? a : b;
                    int sign=end==0 ? -1 : 1;
                    var point=Along(shoe,sign*inset,shift);
                    var lot=new RidgeSite(0,seat,payload,point.X,point.Y,scale:ground.Scale);
                    if(!ground.MeetsLanding(span,near,far,lot) || !ground.Fits(lot)) continue;
                    for(int cross=-reach;cross<=reach;cross+=RidgeMap.ReliefPitch)
                    {
                        int away=(int)Math.Sqrt((long)reach*reach-(long)cross*cross);
                        var at=Along(point,sign*away,cross);
                        var crane=new RidgeSite(0,seat,Hull.Crane,at.X,at.Y,scale:ground.Scale);
                        if(!RidgeActions.LiftReach(crane.X,crane.Y,lot.X,lot.Y) || crane.Overlaps(lot) ||
                            !ground.Fits(crane) || ground.MeetsLanding(span,near,far,crane) ||
                            RidgeConvoy.Blocks(crane,Hull.Worker,west.X,west.Y) ||
                            RidgeConvoy.Blocks(crane,Hull.Worker,east.X,east.Y)) continue;
                        for(int i=0;i<RidgeSite.ExitCount;i++)
                        {
                            var p=RidgeConvoy.Door(crane,Hull.Mover,i);
                            if(RidgeActions.LiftReach(crane.X,crane.Y,p.X,p.Y) &&
                                !RidgeConvoy.Blocks(crane,Hull.Mover,p.X,p.Y) &&
                                !RidgeConvoy.Blocks(lot,Hull.Mover,p.X,p.Y) &&
                                RidgeConvoy.Fits(ground,Hull.Mover,p.X,p.Y))
                            {
                                yield return (span,crane,lot,west,east);
                                break;
                            }
                        }
                    }
                }
            }
        }

        // This fixture needs a straight, reversible approach between the cranes,
        // turning room at both hooks and a pad not occupied by the loaded truck.
        private static bool FreightLaneClear(RidgeMap loaded,(int X,int Y) start,RidgeSite origin,RidgeSite receiver)
        {
            const Hull truck=Hull.Mover;
            if(RidgeConvoy.Blocks(origin,truck,start.X,start.Y)) return false;
            for(int j=0;j<RidgeSite.ExitCount;j++)
            {
                var goal=RidgeConvoy.Door(receiver,truck,j);
                if(goal.X!=start.X || goal.Y<=receiver.Y || goal.Y>=start.Y ||
                    !RidgeConvoy.Fits(loaded,truck,goal.X,goal.Y) ||
                    !RidgeConvoy.Clear(loaded,truck,start.X,start.Y,goal.X,goal.Y) ||
                    !RidgeConvoy.Clear(loaded,truck,goal.X,goal.Y,start.X,start.Y)) continue;
                return RidgeActions.DropSites(receiver,origin.Kind,origin.Id).Any(pad=>
                    loaded.Fits(pad) && !RidgeConvoy.Blocks(pad,truck,goal.X,goal.Y));
            }
            return false;
        }

        // The blocked fixture needs more than a missing straight leg.
        // Even a freely turning truck must have no route to the crane's
        // hook positions. An incomplete search cannot select this fixture.
        private static bool FreightReceiverDisconnected(RidgeMap map,(int X,int Y) start,RidgeSite receiver)
        {
            const Hull truck=Hull.Mover;
            const int reach=RidgeActions.CraneReach;
            bool Unreachable((int X,int Y) point) =>
                !RidgeActions.LiftReach(receiver.X,receiver.Y,point.X,point.Y) ||
                RidgeConvoy.PlanLeg(null,map,truck,start.X,start.Y,point.X,point.Y).Resolution==
                    Battlefield.RouteResolution.Unreachable;
            if(RidgeActions.LiftReach(receiver.X,receiver.Y,start.X,start.Y) ||
                !Enumerable.Range(0,RidgeSite.ExitCount).All(i=>Unreachable(RidgeConvoy.Door(receiver,truck,i))))
                return false;
            int points=(int)Math.Ceiling(2*Math.PI*reach/RidgeSite.Access);
            return Enumerable.Range(0,points).All(i=>
            {
                double angle=i*2*Math.PI/points;
                return Unreachable((receiver.X+(int)Math.Round((reach-1)*Math.Cos(angle)),
                    receiver.Y+(int)Math.Round((reach-1)*Math.Sin(angle))));
            });
        }

        private static void ProjectOp(Duel d, int seat, int id, FieldOp op, int target = 0) =>
            Order(d, seat, Maneuver.Operate, id, (int)op, target);

        private static bool RejectProject(Duel d, int seat, int id, FieldOp op, int target = 0) =>
            !d.Apply(seat, new Directive(Maneuver.Operate, id, (int)op, target));

        internal sealed record ConcourseCheckOutputs(int Car, int Far);

        private static void ConcourseCheck(int seat)
        {
            string __preparedRecipe=seat switch
            {
                0 => "landmark-concourse-check-0",
                1 => "landmark-concourse-check-1",
                _ => throw new ArgumentOutOfRangeException("prepared variant")
            };
            var (d,values)=Scenario.Situation.LoadTimeline<ConcourseCheckOutputs>(__preparedRecipe);
            using var __assertions=Scenario.Situation.PreparationAssertions(__preparedRecipe);
            var car=values.Car;
            var far=values.Far;
            var start = Actor(d, seat, car);
            var substation = Actor(d, seat, far);
            int lane = start.Y - ServiceLane;
            Require(!Go(d, seat, car, start.X, lane), "Parked concourse took a route");
            int worker = d.StageLandmarkActor(seat, Hull.Worker, start.X + WorkshopApproach, start.Y);
            int hp = Actor(d, seat, worker).Maximum - 4;
            d.DamagePost(worker, hp);
            var before = d.View(seat);
            ProjectOp(d, seat, car, FieldOp.Service);
            var service = d.View(seat);
            Require(service.PowerDemand == before.PowerDemand + d.Config.TrainPower &&
                service.ComputeDemand == before.ComputeDemand + d.Config.TrainCompute, "Missing workshop demand");
            Advance(d, d.Config.RepairTicks - 1);
            Require(Actor(d, seat, worker).Health == hp && d.View(seat).Stock == before.Stock, "Early service");
            Order(d, seat, Maneuver.Reserve, 0, before.Stock);
            d.Step();
            Require(Actor(d, seat, car).Standby == Standby.Budget && d.View(seat).Stock == before.Stock &&
                Actor(d, seat, worker).Health == hp, "Procession spent the alloy reserve");
            Order(d, seat, Maneuver.Reserve, 0, 0);
            d.Step();
            Require(Actor(d, seat, worker).Health > hp && d.View(seat).Stock == before.Stock - d.Config.RepairCost,
                "Missing paid workshop service");
            Order(d, seat, Maneuver.Shelter, worker, car);
            var assigned=Actor(d,seat,worker);
            int bearing=RidgeConvoy.Bearing(start.FaceX,start.FaceY);
            var body=RidgeConvoy.SweepBody(start.Kind,start.X,start.Y,start.X,start.Y,bearing,d.Scale);
            var wall=d.Scale.Wall(Hull.Worker);
            Require(start.Heading==bearing &&
                !body.IntersectsPath(assigned.X,assigned.Y,assigned.TargetX,assigned.TargetY,wall,wall,false) &&
                body.IntersectsPath(assigned.X,assigned.Y,start.X,start.Y,wall,wall,false),
                "Boarding crossed the parked chassis or an empty body was accepted");
            Until(d, 180, () => d.View(seat).Residents.Any(r => r.Id == worker && r.Host == car),
                "Procession did not board a real worker");
            March(d, seat, car, (start.X, lane));
            Advance(d, 30);
            d.DamagePost(far, 0);
            d.Step();
            var parked = Actor(d, seat, car);
            var report = ShelterPacket(d, seat);
            Require(parked.Y < start.Y && parked.Y > lane && parked.Detail.Offline &&
                parked.Detail.Mode == FieldOp.None && parked.TargetY == parked.Y &&
                report.Units.Single(c => c.Id == car).Detail.Offline &&
                report.Residents.Any(r => r.Id == worker && r.Host == car) &&
                d.View(seat).ComputeDemand == before.ComputeDemand && RejectProject(d, seat, car, FieldOp.Service),
                "Disconnected Procession retained an order or demand");
            Order(d, seat, Maneuver.Evacuate, car, worker);
            Until(d, 120, () => d.View(seat).Units.Any(c => c.Id == worker), "Parked exits sealed");
            Require(!d.View(seat).Residents.Any(r => r.Id == worker) &&
                Actor(d, seat, worker).Health > hp, "Evacuation lost or duplicated the repaired worker");
            d.StageLandmarkActor(seat, Hull.Substation, substation.X, substation.Y);
            Advance(d, 12);
            Require(Actor(d, seat, car).Y == parked.Y, "Restoration replayed a stale order");
            ProjectOp(d, seat, car, FieldOp.Service);
            March(d, seat, car, (start.X, lane));
            Until(d, 480, () => Actor(d, seat, car).Y == lane, "Restored concourse did not march");
            ProjectOp(d, seat, car, FieldOp.StandDown);
            Require(d.View(seat).ComputeDemand == before.ComputeDemand, "Paid for a parked workshop");
        }

        internal sealed record PartialLiftCheckOutputs(int Id, int Near, int Far, int Lot);

        private static void PartialLiftCheck(int seat)
        {
            string __preparedRecipe=seat switch
            {
                0 => "landmark-partial-lift-check-0",
                1 => "landmark-partial-lift-check-1",
                _ => throw new ArgumentOutOfRangeException("prepared variant")
            };
            var (d,values)=Scenario.Situation.LoadTimeline<PartialLiftCheckOutputs>(__preparedRecipe);
            using var __assertions=Scenario.Situation.PreparationAssertions(__preparedRecipe);
            var id=values.Id;
            var near=values.Near;
            var far=values.Far;
            var lot=values.Lot;
            Require(RidgeActions.FarCooling(d.View(seat)) == 2, "Missing secondary cooling before packing");
            Require(RejectProject(d, seat, id, FieldOp.MoveShop, Own(d, seat, Hull.Base).Id),
                "Packed the founding plant");
            Require(d.Apply(seat, new Directive(Maneuver.Operate, id, (int)FieldOp.MoveShop, lot,
                flags: OrderFlags.Cautious)), "Cautious lift denied at a clear crane");
            Advance(d, 22);
            var pack = Actor(d, seat, id).Detail;
            Require(pack.Mode == FieldOp.Pack && pack.Load == 0 && Actor(d, seat, lot).Detail.Offline &&
                RidgeActions.FarCooling(d.View(seat)) == 1 &&
                (seat == 0 ? pack.Total < d.Config.Duration(Hull.Radiator) : pack.Total == d.Config.Duration(Hull.Radiator)),
                "Yard still running or Light Frames ignored");
            var crawler = Actor(d, seat, id);
            Require(!Go(d, seat, id, crawler.X, crawler.Y - 1000) && RejectProject(d, seat, id, FieldOp.MoveShop, lot),
                "An in-progress lift accepted another job");
            // A remote outage cannot reverse a local lift. A visible
            // threat at this crane suspends cautious handling without
            // discarding time. Only the player's return reverses the lift.
            d.DamagePost(far, 0);
            d.Step();
            var working = Actor(d, seat, id).Detail;
            Require(working.Mode == FieldOp.Pack && working.Left == pack.Left - 1,
                "Losing the remote crane interrupted a local lift");
            int hookHealth=Actor(d,seat,near).Health;
            int rival=d.StageSiege(near);
            Order(d, 1 - seat, Maneuver.Stance, rival, (int)FirePolicy.Hold);
            d.Step();
            var paused = Actor(d, seat, id);
            Require(paused.RouteHeld && paused.Detail.Mode == FieldOp.Pack && paused.Detail.Left == working.Left &&
                paused.Standby == Standby.NoReceiver && Actor(d,seat,near).Health==hookHealth,
                "Cautious lift ran under a held gun or the crane took damage");
            ProjectOp(d, seat, id, FieldOp.Return);
            var reverse = Actor(d, seat, id).Detail;
            Require(reverse.Mode == FieldOp.Unload && reverse.Returning && reverse.Load == 0 &&
                Actor(d, seat, lot).Detail.Offline && reverse.Total == working.Total - working.Left,
                "Return failed to reverse the elapsed lifting work");
            Advance(d, reverse.Left - 1);
            Require(Actor(d, seat, lot).Detail.Offline && RidgeActions.FarCooling(d.View(seat)) == 1,
                "Last secondary yard restarted before unlatching");
            d.Step();
            Require(!Actor(d, seat, lot).Detail.Offline && RidgeActions.FarCooling(d.View(seat)) == 2 &&
                Actor(d, seat, id).Detail.Mode == FieldOp.None &&
                !d.Apply(seat, new Directive(Maneuver.Operate, id, (int)FieldOp.MoveShop, lot, flags: OrderFlags.Cautious)) &&
                d.Apply(seat, new Directive(Maneuver.Operate, id, (int)FieldOp.MoveShop, lot, flags: OrderFlags.Direct)),
                "A restored shop lost local authority or ignored the selected risk policy");
        }

        private static FieldDetail DispatchShop(Duel d, int seat, int id, int lot)
        {
            var site = Actor(d, seat, lot);
            ProjectOp(d, seat, id, FieldOp.MoveShop, lot);
            Until(d, 600, () => Actor(d, seat, id).Detail.Load == lot, "No freight handoff");
            var v = ShelterPacket(d, seat);
            var load = Actor(d, seat, id).Detail;
            var owned = v.Units.Single(c => c.Id == id).Detail;
            Require(owned.Equals(load) && load.Payload == site.Kind && load.Health == site.Health && load.Maximum == site.Maximum &&
                RidgeActions.FarCooling(v) == 1 &&
                !v.Units.Any(c => c.Id == lot) && !v.Layout.Structures.Any(c => c.Id == lot) &&
                RidgeSiting.Count(v, site.Kind) == 1 && !RidgeFabrication.Reserved(v, new RidgeSite(site)) &&
                v.Layout.Fits(new RidgeSite(site)) && (load.OriginX, load.OriginY) == (site.X, site.Y) &&
                RejectProject(d, seat, id, FieldOp.MoveShop, lot), "Freight lost its origin, occupied a free pad or duplicated its permit");
            if (!v.Config.Fog)
            {
                var seen = ShelterPacket(d, 1 - seat).Units.Single(c => c.Id == id).Detail;
                Require(seen.Mode == load.Mode && seen.Load == 1 && seen.Payload == site.Kind &&
                    seen.Target == 0 && seen.Partner == 0 && seen.Destination == 0 && seen.Health == 0 &&
                    seen.Maximum == 0 && seen.OriginX == 0 && seen.OriginY == 0,
                    "Exposed freight revealed its destination, origin, identity or condition");
            }
            return load;
        }

        // A full-size mover can still be on a clear leg when a fixed
        // timeout expires. Budget the surveyed loaded trip and the actual
        // transfer time separately, with one second for arrival.
        private static int HaulTicks(Duel d,int seat,int id)
        {
            var mover=Actor(d,seat,id);
            var distance=SurveyRoute(d.View(seat).Layout,(mover.X,mover.Y),(mover.TargetX,mover.TargetY),mover.Kind);
            return (int)Math.Ceiling(distance*Rate/mover.Speed)+Rate;
        }

        internal sealed record HouseTripCheckOutputs(int Id, int Far, int Lot);

        private static void HouseTripCheck(int seat)
        {
            string __preparedRecipe=seat switch
            {
                0 => "landmark-house-trip-check-0",
                1 => "landmark-house-trip-check-1",
                _ => throw new ArgumentOutOfRangeException("prepared variant")
            };
            var (d,values)=Scenario.Situation.LoadTimeline<HouseTripCheckOutputs>(__preparedRecipe);
            using var __assertions=Scenario.Situation.PreparationAssertions(__preparedRecipe);
            var id=values.Id;
            var far=values.Far;
            var lot=values.Lot;
            var home = Actor(d, seat, lot);
            Order(d, seat, Maneuver.Train, lot, (int)Hull.Thimble);
            Require(RejectProject(d, seat, id, FieldOp.MoveShop, lot), "Packed paid workshop jobs");
            Order(d, seat, Maneuver.CancelJob, lot, Actor(d, seat, lot).Jobs.Single().Id);
            d.DamagePost(lot, home.Health - 29);
            var dispatched = DispatchShop(d, seat, id, lot);
            Require(dispatched.Mode == FieldOp.Relocate, "Known safe route not used");
            Advance(d, 100);
            Order(d, seat, Maneuver.Stop, id);
            var stopped = Actor(d, seat, id);
            Require(stopped.Detail.Load == lot && stopped.Detail.Offline && stopped.RouteHeld &&
                !RidgeFabrication.Reserved(d.View(seat), new RidgeSite(home)), "Stop erased freight or reserved its origin");
            March(d, seat, id, (stopped.X, stopped.Y - 1000));
            Advance(d, 60);
            Require(Actor(d, seat, id).Detail.Load == lot && !Actor(d, seat, id).Detail.Offline,
                "Manual detour discarded freight");
            ProjectOp(d, seat, id, FieldOp.Relocate, far);
            Until(d,HaulTicks(d,seat,id),()=>Actor(d,seat,id).Detail.Mode==FieldOp.Unload,"No unloading");
            d.Step();
            var opening = Actor(d, seat, id).Detail;
            var repeat = new Directive(Maneuver.Operate, id, (int)FieldOp.Relocate, far, Actor(d, seat, id).PlannedHeading,
                OrderFlags.Exact | OrderFlags.Direct, opening.SurveyX, opening.SurveyY);
            Require(opening.Left < opening.Total && d.Apply(seat, repeat) &&
                Actor(d, seat, id).Detail.Left == opening.Left, "Repeating an exact destination restarted unloading");
            Advance(d, opening.Left - 1);
            Require(!d.View(seat).Units.Any(c => c.Id == lot), "Restored a shop early");
            d.Step();
            var end = Actor(d, seat, lot);
            var crane = Actor(d, seat, far);
            Require(end.Health == home.Health - 29 && !end.Detail.Offline && (end.X, end.Y) != (home.X, home.Y) &&
                RidgeActions.LiftReach(end.X, end.Y, crane.X, crane.Y) && Actor(d, seat, id).Detail.Load == 0 &&
                !RidgeFabrication.Reserved(d.View(seat), new RidgeSite(home)) &&
                d.View(seat).Layout.Structures.Count(s => s.Id == lot) == 1, "Shop identity, damage or release");
        }

        // Select an independently checked inaccessible receiver, then keep
        // the packed cargo recoverable by a deliberate local return.
        internal sealed record UnsafeFreightCheckOutputs(int Id, int Near, int Far, int Lot);

        private static void UnsafeFreightCheck()
        {
            var (d,values)=Scenario.Situation.LoadTimeline<UnsafeFreightCheckOutputs>("unsafe-freight-check");
            using var __assertions=Scenario.Situation.PreparationAssertions("unsafe-freight-check");
            var id=values.Id;
            var near=values.Near;
            var far=values.Far;
            var lot=values.Lot;
            var shop=Actor(d,0,lot);
            var start=Actor(d,0,id);
            DispatchShop(d,0,id,lot);
            var held=Actor(d,0,id);
            Require(FreightReceiverDisconnected(d.View(0).Layout,(held.X,held.Y),new RidgeSite(Actor(d,0,far))),
                "Occupied field did not preserve the disconnected receiving crane");
            Require(held.RouteHeld && held.Standby==Standby.Unsafe && held.Detail.Load==lot &&
                held.Detail.Offline && held.Detail.Mode==FieldOp.None && held.Detail.Destination==far &&
                At(held,(start.X,start.Y)),
                "Unreachable receiving crane moved or discarded the packed shop");
            Require(RejectProject(d,0,id,FieldOp.Relocate,far),"Accepted a shipment to the disconnected crane");
            ProjectOp(d,0,id,FieldOp.Return);
            d.Step();
            var lift=Actor(d,0,id).Detail;
            Require(lift.Mode==FieldOp.Unload && lift.Returning && lift.Destination==near && lift.Load==lot &&
                lift.Left==d.Config.Duration(shop.Kind),"No local recovery after a refused delivery");
            Advance(d,lift.Left);
            var restored=Actor(d,0,lot);
            Require(At(restored,(shop.X,shop.Y)) && restored.Detail.Equals(shop.Detail) &&
                Actor(d,0,id).Detail.Load==0 && RidgeSiting.Count(d.View(0),shop.Kind)==1,
                "Unsafe departure stranded or duplicated the returned shop");
        }

        internal sealed record ReturnTripCheckOutputs(int Id, int Near, int Far, int Lot);

        private static void ReturnTripCheck(int seat)
        {
            string __preparedRecipe=seat switch
            {
                0 => "landmark-return-trip-check-0",
                1 => "landmark-return-trip-check-1",
                _ => throw new ArgumentOutOfRangeException("prepared variant")
            };
            var (d,values)=Scenario.Situation.LoadTimeline<ReturnTripCheckOutputs>(__preparedRecipe);
            using var __assertions=Scenario.Situation.PreparationAssertions(__preparedRecipe);
            var id=values.Id;
            var near=values.Near;
            var far=values.Far;
            var lot=values.Lot;
            var origin = Actor(d, seat, lot);
            var start = Actor(d, seat, id);
            DispatchShop(d, seat, id, lot);
            Advance(d, 420);
            int attacker = d.StageSiege(far);
            d.DamagePost(far, 1);
            Order(d, 1 - seat, Maneuver.Attack, attacker, far);
            d.Step();
            var turn = Actor(d, seat, id);
            Require(!d.View(seat).Units.Any(c => c.Id == far) && turn.Y < start.Y - 7000 &&
                turn.RouteHeld && turn.Standby == Standby.NoReceiver && turn.Detail.Mode == FieldOp.None &&
                turn.Detail.Load == lot && !d.View(seat).Units.Any(c => c.Id == lot) &&
                RejectProject(d, seat, id, FieldOp.Relocate, far),
                "Lost landing teleported freight or allowed another delivery to a destroyed crane");
            ProjectOp(d, seat, id, FieldOp.Return);
            var returning = Actor(d, seat, id).Detail;
            Require(returning.Mode == FieldOp.Return && returning.Destination == near &&
                returning.Returning && returning.Load == lot, "Explicit return lost its origin or cargo");
            Until(d, 1100, () => Actor(d, seat, id).Detail.Mode == FieldOp.Unload, "No return unloading");
            var landing = Actor(d, seat, id);
            Require(landing.Y > turn.Y && landing.Detail.Returning && landing.Detail.Load == lot, "No physical return");
            Advance(d, landing.Detail.Left);
            var end = Actor(d, seat, lot);
            Require((end.X, end.Y) == (origin.X, origin.Y) && !end.Detail.Offline &&
                RidgeSiting.Count(d.View(seat), end.Kind) == 1 &&
                d.Apply(seat, new Directive(Maneuver.Operate, id, (int)FieldOp.MoveShop, lot, flags: OrderFlags.Direct)),
                "Returning or repacking required an unrelated far crane");
        }

        internal sealed record FreightLossCheckOutputs(int Id, int Near, int Far, int Lot);

        private static void FreightLossCheck(int seat)
        {
            string __preparedRecipe=seat switch
            {
                0 => "landmark-freight-loss-check-0",
                1 => "landmark-freight-loss-check-1",
                _ => throw new ArgumentOutOfRangeException("prepared variant")
            };
            var (d,values)=Scenario.Situation.LoadTimeline<FreightLossCheckOutputs>(__preparedRecipe);
            using var __assertions=Scenario.Situation.PreparationAssertions(__preparedRecipe);
            var id=values.Id;
            var near=values.Near;
            var far=values.Far;
            var lot=values.Lot;
            var home = Actor(d, seat, lot);
            DispatchShop(d, seat, id, lot);
            Require(!ShelterPacket(d, 1 - seat).Units.Any(c => c.Id == id || c.Id == lot),
                "Unseen freight leaked to the other player");
            d.DamagePost(near, 0);
            d.DamagePost(far, 0);
            d.Step();
            var held = Actor(d, seat, id);
            Require(held.RouteHeld && held.Detail.Offline && held.Detail.Load == lot &&
                RejectProject(d, seat, id, FieldOp.Return), "Unattended cargo should hold and warn");
            int attacker = d.ReachSiege(id);
            d.DamagePost(id, 1);
            Order(d, 1 - seat, Maneuver.Attack, attacker, id);
            d.Step();
            var v = d.View(seat);
            Require(!v.Units.Any(c => c.Id == lot || c.Id == id) && !RidgeFabrication.Reserved(v, new RidgeSite(home)) &&
                RidgeSiting.Count(v, home.Kind) == 0, "Lost cargo duplicated a site or kept a permit");
        }

        internal sealed record LocalRecoveryCheckOutputs(int Id, int Near, int Far, int Lot);

        private static void LocalRecoveryCheck(int seat)
        {
            string __preparedRecipe=seat switch
            {
                0 => "landmark-local-recovery-check-0",
                1 => "landmark-local-recovery-check-1",
                _ => throw new ArgumentOutOfRangeException("prepared variant")
            };
            var (d,values)=Scenario.Situation.LoadTimeline<LocalRecoveryCheckOutputs>(__preparedRecipe);
            using var __assertions=Scenario.Situation.PreparationAssertions(__preparedRecipe);
            var id=values.Id;
            var near=values.Near;
            var far=values.Far;
            var lot=values.Lot;
            var crane = Actor(d, seat, near);
            ProjectOp(d, seat, id, FieldOp.MoveShop, lot);
            Advance(d, 24);
            var pack = Actor(d, seat, id).Detail;
            Require(pack.Mode == FieldOp.Pack && pack.Left < pack.Total, "No lift progress to recover");
            d.DamagePost(near, 0);
            Advance(d, 48);
            var interrupted = Actor(d, seat, id);
            Require(interrupted.Detail.Offline && interrupted.RouteHeld && interrupted.Detail.Load == 0 &&
                interrupted.Detail.Mode == FieldOp.Pack && interrupted.Detail.Left == pack.Left && Actor(d, seat, lot).Detail.Offline,
                "Missing local crane did not hold the partly folded yard");
            ProjectOp(d, seat, id, FieldOp.Return);
            var reverse = Actor(d, seat, id).Detail;
            Require(reverse.Returning && reverse.Left == pack.Total - pack.Left, "Wrong amount to reverse");
            d.StageLandmarkActor(seat, Hull.Crane, crane.X, crane.Y);
            Advance(d, reverse.Left);
            Require(!Actor(d, seat, lot).Detail.Offline && Actor(d, seat, id).Detail.Mode == FieldOp.None,
                "Replacement origin did not complete reversal");
            ProjectOp(d, seat, id, FieldOp.MoveShop, lot);
            Advance(d, 17);
            d.DamagePost(id, 0);
            Advance(d, 16);
            Require(Actor(d, seat, lot).Detail.Offline, "Lost mover restarted a partly folded yard immediately");
            // The roster retired the truck, but the active reverse lift
            // still owns its payload, pose and recovery countdown.
            var checkpoint=d.SaveState();
            d.CheckRetiredLift(checkpoint,id,near,far);
            var fork=Duel.RestoreState(checkpoint,d.Scale);
            Require(checkpoint.SequenceEqual(fork.SaveState()),"Lost the removed mover during a reverse lift");
            d.Step();
            fork.Step();
            Require(d.SaveState().SequenceEqual(fork.SaveState()),"Reversal diverged after restoring a retired mover");
            Require(!Actor(d, seat, lot).Detail.Offline && RidgeSiting.Count(d.View(seat), Hull.Radiator) == 1,
                "Predeparture mover loss destroyed the separately targetable yard");
        }

        internal static void ConcurrentLiftRestoreCheck()
        {
            // The ordinary pair picks opposite factions. A supported custom
            // roster lets both seats place and operate their own Far Shore lift.
            var roster = new RidgeRoster(new RidgeParticipant(0, 0, Side.FarShore, RidgeController.Human),
                new RidgeParticipant(1, 1, Side.FarShore, RidgeController.Human));
            var config = Preset((GridField("fog"), 0), (GridField("weatherTicks"), 0));
            var d = Scenario.Staged(new Duel(new RidgeDeployment(roster, RidgeMap.Generate(ProjectSeed), config)));
            Require(d.Apply(0, Ready) && d.Apply(1, Ready), "Concurrent lift readiness");
            var lifts = new[] { FreightRoad(d, 0, Hull.Radiator, firstExit: true),
                FreightRoad(d, 1, Hull.Radiator, firstExit: true) };
            for (int seat = 0; seat < lifts.Length; seat++)
            {
                d.StageProjectCharter(seat, seat + 1);
                ProjectOp(d, seat, lifts[seat].Unit, FieldOp.MoveShop, lifts[seat].Lot);
                Advance(d, 6);
            }

            var before = lifts.Select((lift, seat) => Actor(d, seat, lift.Unit).Detail).ToArray();
            Require(before[0].Total - before[0].Left > before[1].Total - before[1].Left,
                "Concurrent lifts need distinct amounts of completed work");
            var state = d.SaveState();
            var fork = Duel.RestoreState(state, d.Scale);
            Require(state.SequenceEqual(fork.SaveState()), "Concurrent lift checkpoint changed on restore");
            d.Step();
            fork.Step();
            Require(d.SaveState().SequenceEqual(fork.SaveState()), "Concurrent lifts diverged one tick after restore");

            var reverseTicks = new int[lifts.Length];
            for (int seat = 0; seat < lifts.Length; seat++)
            {
                var lift = lifts[seat];
                var mover = Actor(fork, seat, lift.Unit).Detail;
                var yard = Actor(fork, seat, lift.Lot).Detail;
                Require(before[seat].Mode == FieldOp.Pack && before[seat].Left > 1 &&
                    before[seat].Left < before[seat].Total && mover.Mode == FieldOp.Pack &&
                    mover.Target == lift.Lot && mover.Partner == lift.Near && mover.Load == 0 &&
                    mover.Total == before[seat].Total && mover.Left == before[seat].Left - 1 &&
                    yard.Offline && yard.Partner == lift.Unit,
                    $"Restored seat {seat} advanced the wrong yard, timer or carrier");
                reverseTicks[seat] = before[seat].Total - before[seat].Left + 1;
                ProjectOp(d, seat, lift.Unit, FieldOp.Return);
                ProjectOp(fork, seat, lift.Unit, FieldOp.Return);
                var returning = Actor(fork, seat, lift.Unit).Detail;
                Require(returning.Mode == FieldOp.Unload && returning.Returning && returning.Left == reverseTicks[seat],
                    $"Restored seat {seat} could not return its own lift");
            }

            Advance(d, reverseTicks.Max());
            Advance(fork, reverseTicks.Max());
            Require(d.SaveState().SequenceEqual(fork.SaveState()), "Concurrent reversals diverged after restore");
            for (int seat = 0; seat < lifts.Length; seat++)
            {
                var lift = lifts[seat];
                Require(Actor(fork, seat, lift.Unit).Detail.Mode == FieldOp.None &&
                    !Actor(fork, seat, lift.Lot).Detail.Offline &&
                    fork.View(seat).Layout.Structures.Count(site => site.Id == lift.Lot) == 1,
                    $"Restored seat {seat} lost or duplicated its original yard");
            }
            Scenario.ObserveOutcome(nameof(ConcurrentLiftRestoreCheck),new { Seats=lifts.Length, Seat0ReverseTicks=reverseTicks[0], Seat1ReverseTicks=reverseTicks[1], SourceTick=d.Tick, RestoreTick=fork.Tick },
                "RIDGE_ROLES.DuelChecks.LandmarkChecks");
            Console.WriteLine("PASS both Far Shore seats restore, advance and reverse distinct lifts");
        }

        internal sealed record DestroyedLiftRestoreCheckOutputs(int Id, int Lot);

        internal static void DestroyedLiftRestoreCheck()
        {
            var (d,values)=Scenario.Situation.LoadTimeline<DestroyedLiftRestoreCheckOutputs>("landmark-destroyed-lift-restore-check",startGameplay:false);
            using var __assertions=Scenario.Situation.PreparationAssertions("landmark-destroyed-lift-restore-check");
            var id=values.Id;
            var lot=values.Lot;
            FieldDetail lifting;
            Duel terminal;
            using(Scenario.TimedGameplay(d,"DestroyedLiftRestoreCheck/ordinary"))
            {
                ProjectOp(d, 0, id, FieldOp.MoveShop, lot);
                Advance(d, 6);
                lifting = Actor(d, 0, id).Detail;
                Require(lifting.Mode == FieldOp.Pack && lifting.Load == 0 && lifting.Left < lifting.Total &&
                    Actor(d, 0, lot).Detail.Offline, "No unpacked yard under active lift");

                using(Scenario.TimingVerification())
                    terminal = Duel.RestoreState(d.SaveState(), d.Scale);
                d.StageFatalHit(lot);
                d.Step();
                Require(d.Winner == RidgeOutcome.Playing && Actor(d, 0, id).Detail.Mode == FieldOp.None &&
                    !d.View(0).Units.Any(c => c.Id == lot), "Ordinary settlement retained a destroyed yard lift");
            }

            // Casualties retire both sites before victory can stop Economy.
            // The remaining lift owns a dead, unpacked yard at this cut.
            using(Scenario.TimedGameplay(terminal,"DestroyedLiftRestoreCheck/terminal"))
            {
                terminal.StageFatalHit(lot);
                terminal.StageFatalHit(Own(terminal, 1, Hull.Base).Id);
                terminal.Step();
                Require(terminal.Winner == 0 && !terminal.View(0).Units.Any(c => c.Id == lot) &&
                    !terminal.View(0).Layout.Structures.Any(site => site.Id == lot) &&
                    Actor(terminal, 0, id).Detail.Equals(lifting), "Victory did not freeze the destroyed unpacked lift");
            }

            byte[] state;
            Duel restored;
            using(Scenario.TimingVerification())
            {
                state = terminal.SaveState();
                restored = Duel.RestoreState(state, terminal.Scale);
            }
            using(Scenario.TimedGameplay(restored,"DestroyedLiftRestoreCheck/held-after-restore"))
            {
                restored.Step();
                Require(restored.Winner == 0 && restored.Tick == terminal.Tick &&
                    Actor(restored, 0, id).Detail.Equals(lifting) && !restored.View(0).Units.Any(c => c.Id == lot) &&
                    state.SequenceEqual(restored.SaveState()), "Restore lost or revived the terminal destroyed yard");
            }

            Console.WriteLine("PASS destroyed yard clears during ordinary play and restores at the terminal cut");
        }

        internal sealed record BlockedLandingCheckOutputs(int Id, int Lot);

        private static void BlockedLandingCheck(int seat)
        {
            string __preparedRecipe=seat switch
            {
                0 => "landmark-blocked-landing-check-0",
                1 => "landmark-blocked-landing-check-1",
                _ => throw new ArgumentOutOfRangeException("prepared variant")
            };
            var (d,values)=Scenario.Situation.LoadTimeline<BlockedLandingCheckOutputs>(__preparedRecipe);
            using var __assertions=Scenario.Situation.PreparationAssertions(__preparedRecipe);
            var id=values.Id;
            var lot=values.Lot;
            var origin = new RidgeSite(Actor(d, seat, lot));
            DispatchShop(d, seat, id, lot);
            Until(d,HaulTicks(d,seat,id),()=>Actor(d,seat,id).Detail.Mode==FieldOp.Unload,"No receiving hook");
            var landing = Actor(d, seat, id).Detail;
            Advance(d, landing.Left - 1);
            int worker = d.StageLandmarkActor(seat, Hull.Worker, landing.SurveyX, landing.SurveyY);
            d.Step();
            var waiting = Actor(d, seat, id);
            Require(waiting.Standby == Standby.NoLane && waiting.RouteHeld && waiting.Detail.Load == lot &&
                !RidgeFabrication.Reserved(d.View(seat), origin) && waiting.Detail.Mode == FieldOp.Unload &&
                waiting.Detail.Left == 1 && (waiting.Detail.SurveyX, waiting.Detail.SurveyY) == (landing.SurveyX, landing.SurveyY) &&
                !d.View(seat).Units.Any(c => c.Id == lot),
                "An occupied pad swallowed a worker or duplicated a shop");
            Advance(d, 3);
            Require(Actor(d, seat, id).Detail.Left == 1 && !d.View(seat).Units.Any(c => c.Id == lot),
                "Blocked unloading consumed work or produced a second shop");
            d.DamagePost(worker, 0);
            d.Step();
            var released = Actor(d, seat, lot);
            Require(!released.Detail.Offline && (released.X, released.Y) == (landing.SurveyX, landing.SurveyY) &&
                Actor(d, seat, id).Detail.Load == 0 && RidgeActions.FarCooling(d.View(seat)) == 2 &&
                !RidgeFabrication.Reserved(d.View(seat), origin),
                "Clearing the landing failed to recover waiting cargo");
        }

        internal sealed record FreightBridgeCheckOutputs(int Id, int Lot);

        private static void FreightBridgeCheck(int seat)
        {
            string __preparedRecipe=seat switch
            {
                0 => "landmark-freight-bridge-check-0",
                1 => "landmark-freight-bridge-check-1",
                _ => throw new ArgumentOutOfRangeException("prepared variant")
            };
            var (d,values)=Scenario.Situation.LoadTimeline<FreightBridgeCheckOutputs>(__preparedRecipe);
            using var __assertions=Scenario.Situation.PreparationAssertions(__preparedRecipe);
            var id=values.Id;
            var lot=values.Lot;
            var origin=new RidgeSite(Actor(d,seat,lot));
            var occupied=d.View(seat).Layout;
            var proposal=occupied.WithSites(occupied.Structures.Where(s=>s.Id!=lot).ToArray(),occupied.Supports);
            int span=FieldSlot(proposal,i=>proposal.MeetsLanding(i,proposal.SpanNearY(i),proposal.SpanFarY(i),origin) &&
                ClearFreightSpan(proposal,i));
            Require(span>=0,"No supported unloaded crossing at the shop");
            int near=proposal.SpanNearY(span),far=proposal.SpanFarY(span);
            Require(occupied.MeetsLanding(span,near,far,origin) && !occupied.CanBridge(span,near,far),
                "Loaded lot never occupied the bridge footing");
            DispatchShop(d, seat, id, lot);
            Order(d, seat, Maneuver.Stop, id);
            int other = 1 - seat;
            var chart = d.View(seat).Layout;
            Require(chart.CanBridge(span,near,far), "Empty pad persisted as an artificial physical wall");
            int Crew(int owner,int end)
            {
                var stand=CrewStand(chart,span,end);
                return d.StageLandmarkActor(owner,Hull.Worker,stand.X,stand.Y);
            }
            int local=RidgeBridgePermit.EndOf(chart,span,origin.X,origin.Y);
            int rival=Crew(other,1-local),crew=Crew(seat,local);
            var order=RidgeBridgePermit.Place(chart,crew,span,near,far);
            // A detached building makes no invisible bridge reservation.
            // Both seats may commit, and only the first real crew retains
            // its payment when the competing jobs meet on the same deck.
            int stock = d.View(seat).Stock;
            CheckPermit(d, seat, order, true);
            CheckPermit(d, other, RidgeBridgePermit.Place(chart,rival,span,near,far), true);
            d.Step();
            Require(Actor(d, seat, crew).Standby == Standby.NoLane && d.View(seat).Stock == stock &&
                d.View(other).Passages[span].Builder == rival && Actor(d, seat, id).Detail.Load == lot,
                "Freight reserved the empty origin or prevented the competing crew's refund");
        }

        internal sealed record RelocatedSurveyCheckOutputs(int Id, int Lot);

        private static void RelocatedSurveyCheck(int seat)
        {
            string __preparedRecipe=seat switch
            {
                0 => "landmark-relocated-survey-check-0",
                1 => "landmark-relocated-survey-check-1",
                _ => throw new ArgumentOutOfRangeException("prepared variant")
            };
            var (d,values)=Scenario.Situation.LoadTimeline<RelocatedSurveyCheckOutputs>(__preparedRecipe);
            using var __assertions=Scenario.Situation.PreparationAssertions(__preparedRecipe);
            var id=values.Id;
            var lot=values.Lot;
            var old = Actor(d, seat, lot);
            int rival = 1 - seat;
            int Observe(Contact shop)
            {
                var gate=Enumerable.Range(0,RidgeSite.ExitCount).Select(new RidgeSite(shop).Exit)
                    .First(p=>d.OpenProjectStand(Hull.Worker,p.X,p.Y));
                return d.StageLandmarkActor(rival,Hull.Worker,gate.X,gate.Y);
            }
            int observer = Observe(old);
            d.Step();
            Require(d.View(rival).Layout.Structures.Any(s => s.Id == lot), "Observer missed original site");
            d.DamagePost(observer, 0);
            d.Step();
            DispatchShop(d, seat, id, lot);
            Until(d,HaulTicks(d,seat,id)+d.Config.Duration(old.Kind),
                ()=>Actor(d,seat,id).Detail.Load==0,"Surveyed freight failed to arrive");
            var moved = Actor(d, seat, lot);
            var before = ShelterPacket(d, rival);
            Require(before.Layout.Structures.Single(s => s.Id == lot).Y == old.Y &&
                !before.Units.Any(c => c.Id == lot), "Unseen relocation changed a rival's memory");
            Observe(moved);
            d.Step();
            var known = ShelterPacket(d, rival).Layout.Structures.Single(s => s.Id == lot);
            Require((known.X, known.Y) == (moved.X, moved.Y), "Seeing a new address retained an obsolete wall");
        }

        public static void LandmarkChecks()
        {
            FreightProfiles();
            UnsafeFreightCheck();
            ConcurrentLiftRestoreCheck();
            DestroyedLiftRestoreCheck();
            for (int seat = 0; seat < 2; seat++)
            {
                ConcourseCheck(seat);
                PartialLiftCheck(seat);
                HouseTripCheck(seat);
                ReturnTripCheck(seat);
                FreightLossCheck(seat);
                LocalRecoveryCheck(seat);
                BlockedLandingCheck(seat);
                FreightBridgeCheck(seat);
                RelocatedSurveyCheck(seat);
                Console.WriteLine($"PASS landmark road {seat}, service, evacuation, contested packing, private freight, " +
                    "detour, damaged arrival, return, loss, local recovery, blocked landing and shared bridge access");
            }
        }
    }
}
