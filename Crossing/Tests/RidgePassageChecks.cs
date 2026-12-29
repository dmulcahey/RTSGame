#nullable enable
using System;
using System.Linq;
using static Crossing.RidgeLayout;

namespace Crossing
{
    public sealed partial class Duel
    {
        // Deliberately stage one inbound load after both real deployments
        // and payment for the receiving depot. Preserve its slot and load.
        internal void PassageHaul(int seat,bool bypass,int receiver)
        {
            const int slot=SlotCount/2;
            var depot=SiteOf(Find(receiver)!);
            Unit w;
            int direction=seat==0 ? -1 : 1;
            int start=layout.SpanX(0)-direction*(Bank+Scale.Gap(Hull.Worker,Hull.Worker));
            const int load=7;
            int before=stock[seat],delivered=study[seat].Delivered,rack=works[seat].Rack;
            int draw=sides[seat]==Side.Custodians ? Math.Min(rack,Config.WorksRelease) : 0;
            bool Unpaid()=>stock[seat]==before && study[seat].Delivered==delivered && works[seat].Rack==rack;
            using (new Scenario.Edit(this))
            {
                if(!RidgeConvoy.Fits(CurrentPassages,Hull.Worker,start,layout.MainY))
                    throw new Exception($"No dry loaded approach on {layout.Code}");
                w=RidgeAdd(seat,Hull.Worker,(start,layout.MainY));
                w.Cargo=load;
                w.LoadNode=w.NodeId=HomeNode(homePads[seat]);
                w.Slot=slot;
                w.Duty=Duty.Alloy;
                RidgeReturn(w);
                if (w.Receiver!=receiver || !(w.Path?.Count>0))
                    throw new Exception($"No initial ore return to depot {receiver} on {layout.Code}, " +
                        $"expected {receiver}, got {w.Receiver} at slot {w.Slot}");
                if (bypass) ChangeSpan(2,true);
                ChangeSpan(0,false);
                ChangeSpan(1,false);
                ObservePassages();
                if (w.Cargo!=load || !Unpaid())
                    throw new Exception("Learned closure consumed or paid a load remotely");
                if (!bypass)
                {
                    if (w.Path?.Count>0 || w.X!=start ||
                        !w.RouteHeld || w.Standby!=Standby.Unsafe)
                        throw new Exception("Isolated crew kept an impossible path");
                    return;
                }
                if (w.Receiver!=receiver || w.Path==null ||
                    !CrossesDeck(layout,2,w.X,w.Y,w.Path))
                    throw new Exception("Loaded worker did not take the only safe bridge");
            }
            var drop=(X:w.DeliveryX,Y:w.DeliveryY);
            if((drop!=depot.Delivery(slot,true) && drop!=depot.Delivery(slot,false)) ||
                !RidgeConvoy.Fits(CurrentPassages,Hull.Worker,drop.X,drop.Y))
                throw new Exception($"Unassigned receiving face {drop} on {layout.Code}, expected {depot.Delivery(slot,true)} or {depot.Delivery(slot,false)}");
            int budget=(int)Math.Ceiling(Rate*RidgeStanding.RouteLength(w.MapX,w.MapY,new(w.Path!.Reverse()))/w.Speed)+Rate;
            bool crossed=false;
            while (w.Cargo>0 && budget-->0)
            {
                Step();
                if (CurrentPassages.Blocked(Round(w.X),Round(w.Y)))
                    throw new Exception("Worker entered a missing deck");
                if (Math.Abs(w.X-layout.SpanX(2))<RidgeMap.BreakHalf/2)
                {
                    if (Math.Abs(w.Y-layout.SpanY(2))>LaneHalfWidth ||
                        !RidgeConvoy.Fits(CurrentPassages,Hull.Worker,w.MapX,w.MapY))
                        throw new Exception($"Wrong lane on the new span bank={seat}, {(w.X,w.Y)} expected lane at {layout.SpanY(2)}");
                    crossed=true;
                }
                if (w.Cargo>0 && (w.Cargo!=load || !Unpaid()))
                    throw new Exception("Remote ore credit or partial load");
            }
            // The commissioned Custodian rack releases its own inventory once,
            // at receipt. Distinguish that stock from the physical payload.
            if (!crossed || w.Cargo!=0 || stock[seat]!=before+load+draw ||
                study[seat].Delivered!=delivered+load+draw || works[seat].Rack!=rack-draw ||
                Distance2(w,drop.X,drop.Y)>1)
                throw new Exception($"Physical detour failed for seat {seat} at {w.X},{w.Y}, expected {drop}, " +
                    $"crossed {crossed}, cargo {w.Cargo}, credited {stock[seat]-before}, works {works[seat].Phase}");
        }

        // A path need not have an explicit turn on the steel. Require
        // consecutive passage through both sides of the vulnerable part.
        // Touching its centre and turning back does not count.
        internal static bool CrossesDeck(RidgeMap map,int id,double x,double y,
            System.Collections.Generic.IEnumerable<(int X,int Y)> path)
        {
            int cx=map.SpanX(id),half=RidgeMap.GapHalf(id),side=0;
            foreach(var p in path)
            {
                bool Intersects(int edge)=>x!=p.X && Math.Min(x,p.X)<=edge && Math.Max(x,p.X)>=edge &&
                    Math.Abs(y+(p.Y-y)*(edge-x)/(p.X-x)-map.SpanYAt(id,edge))<=map.LaneClearance(id);
                bool left=Intersects(cx-half),right=Intersects(cx+half);
                if(left && right || left && side>0 || right && side<0) return true;
                if(!map.OnFailedSection(id,p.X,p.Y)) side=0;
                else if(left || right) side=left ? -1 : 1;
                x=p.X; y=p.Y;
            }
            return false;
        }

        internal void PassageThreat(int seat)
        {
            int sign=seat==0 ? -1 : 1;
            Unit mover;
            using (new Scenario.Edit(this))
            {
                mover=RidgeAdd(seat,Hull.Patrol,(OriginX+sign*14000,layout.MainY));
                ChangeSpan(2,true);
                ObservePassages();
            }
            var order=new Directive(Maneuver.March,mover.Id,OriginX-sign*14000,layout.MainY);
            if (!Apply(seat,order)) throw new Exception("Initial crossing order rejected");
            using (new Scenario.Edit(this))
            {
                RidgeAdd(1-seat,Hull.Patrol,(OriginX,layout.SpanY(2)));
                ChangeSpan(0,false);
                ObservePassages();
                if (mover.RouteHeld || mover.Path==null ||
                    !CrossesDeck(layout,RidgeMap.Upstream,mover.X,mover.Y,mover.Path))
                    throw new Exception($"Detour ignored safe crossing on {layout.Code}, bank {seat}, " +
                        $"held={mover.RouteHeld}, target={mover.TargetX}/{mover.TargetY}, turns={mover.Path?.Count}");
                ChangeSpan(1,false);
                ObservePassages();
            }
            if (!mover.RouteHeld || mover.Path?.Count>0 || !Apply(seat,order) || mover.RouteHeld)
                throw new Exception("Unsafe detour did not hold or rejected explicit player override");
        }

        internal void CutWithoutWitness(int seat, int id)
        {
            var mover=Find(id)!;
            var oldPath=mover.Path!.ToArray();
            using (new Scenario.Edit(this))
            {
                ChangeSpan(0,false);
                ObservePassages();
            }
            if (CurrentPassages.Open(0) || !TravelFor(seat).Open(0) ||
                !mover.Path!.SequenceEqual(oldPath) || !Apply(seat,new Directive(Maneuver.March,
                    id,OriginX+100,layout.MainY)))
                throw new Exception("Hidden damage leaked through route planning");
            Unit scout;
            using (new Scenario.Edit(this))
            {
                scout=RidgeAdd(seat,Hull.Scout,layout.Approach(0,seat));
                ObservePassages();
            }
            if (TravelFor(seat).Open(0) || !TravelFor(1-seat).Open(0) ||
                mover.Path?.Count>0 || Apply(seat,new Directive(Maneuver.March,id,OriginX,layout.MainY)))
                throw new Exception($"Scout {scout.Id} failed to report damage privately");
        }
    }

    public static partial class DuelChecks
    {
        private static void PaidReturn(int seat,bool bypass)
        {
            var clear=Preset((GridField("fog"),0),(GridField("alloyRecovery"),100),(GridField("startAlloy"),500));
            var d=Scenario.Open(Arena.Ridge,Side.FarShore,Side.Custodians,clear,false,RidgeMap.Generate(615,true));
            var m=d.View(seat).Layout;
            int builder=Own(d,seat,Hull.Worker).Id;
            var yard=ReceivingYard(d,seat,builder,m.SpanY(2),OriginX+20000,SlotCount/2);
            Require(d.Apply(0,Ready) && d.Apply(1,Ready),"Return readiness");
            Order(d,seat,Maneuver.Found,0,(int)WorksAction.Commission);
            Order(d,seat,Maneuver.PlaceDepot,builder,yard.X,yard.Y);
            Until(d,clear.Duration(Hull.Depot)+clear.WorksSeat+Rate,()=>d.View(seat).HomeWorks.Online &&
                d.View(seat).Units.Any(u=>u.Kind==Hull.Depot && u.Seat==seat && u.BuildTicks==0),
                "Receiving depot or kiln never commissioned");
            d.PassageHaul(seat,bypass,Own(d,seat,Hull.Depot).Id);
        }

        private static void PassageChecks()
        {
            // The fixed bridges lose a 4 m centre section. The middle bridge
            // loses the full 20 m channel. Keep these independent of GapHalf.
            const int brokenHalf=2000,channelHalf=10000;
            const int stand=channelHalf+Clearance+Battlefield.CornerPad;
            foreach (int station in new[]{-RidgeMap.StationSteps,RidgeMap.StationSteps})
            foreach (int inset in new[]{0,RidgeMap.CompactInset})
            {
                // Natural draws at both station extremes, without rewriting
                // the public field array or assuming a second parallel deck.
                int seed=station<0 ? 1 : 13;
                var survey=RidgeMap.Generate(seed,inset!=0,RidgeConfig.Standard.CoverCount).ForDeployment();
                Require(survey.Station==station*RidgeMap.StationStep && survey.Span==inset,
                    $"Lost extreme station on {survey.Code}, seed {seed}");
                var fitted=survey.WithGround(survey.OpenMask,2,survey.SpanY(2),survey.ClearedMask);
                for (int mask=0;mask<8;mask++)
                {
                    var map=fitted.WithPassages(mask);
                    Require(survey.OpenMask==3 && map.OpenMask==mask && map.Fingerprint==survey.Fingerprint,
                        "Changing a passage modified the public survey");
                    for (int i=0;i<3;i++)
                    {
                        var left=survey.BridgeAnchor(i,0);
                        var right=survey.BridgeAnchor(i,1);
                        int y=left.Y,centre=(left.X+right.X)/2;
                        bool upstream=i==RidgeMap.Upstream;
                        Require(left.Y==right.Y && centre==map.SpanX(i) &&
                            (upstream ? left==(survey.UpstreamDeck.X,survey.UpstreamDeck.Y) &&
                                right==(survey.UpstreamDeck.TX,survey.UpstreamDeck.TY) :
                                i==0 ? y==survey.MainY : survey.CanBridge(i,y)),
                            $"Invalid public crossing {i} on {survey.Code}");
                        int half=i==2 ? channelHalf : brokenHalf;
                        bool open=(mask & (1<<i))!=0;
                        Require(map.Open(i)==open && map.SpanY(i)==y &&
                            map.Visible(left.X,y,right.X,y) &&
                            map.Clear(left.X,y,right.X,y)==open,
                            $"Sight or centre path mismatch at {i}, mask {mask}");
                        if(open)
                            Require(Duel.CrossesDeck(map,i,left.X,y,new[]{(centre,y),right}) &&
                                !Duel.CrossesDeck(map,i,left.X,y,new[]{(centre,y),left}),
                                $"Incomplete trip counted on span {i}");
                        for (int bank=0;bank<2;bank++)
                        {
                            int sign=bank==0 ? -1 : 1;
                            var end=map.Approach(i,bank);
                            int lip=bank==0 ? left.X : right.X;
                            int arrival=upstream ? lip+sign*map.Scale.Wall(Hull.Worker) : centre+sign*stand;
                            Require(end==(arrival,y) && !map.Blocked(end.X,end.Y) &&
                                map.Clear(lip,y,end.X,end.Y),
                                $"Bad passage {i} work site {end}, bank {bank}, mask {mask}");
                            int edge=centre+sign*half;
                            int dry=edge+sign*(Clearance+1);
                            Require(map.OnFailedSection(i,edge,y) && !map.OnFailedSection(i,edge+sign,y) &&
                                map.Blocked(edge,y)!=open && !map.Blocked(dry,y) &&
                                map.Blocked(dry-sign,y)!=open && map.RiverClear(edge+sign,y,edge+sign,y) &&
                                (!upstream || map.TidalSupport(edge,y,out _)==open &&
                                    map.TidalSupport(edge+sign,y,out _)),
                                $"Bad passage {i} gap boundary at {edge},{y}, bank {bank}, mask {mask}");
                        }
                    }
                    // A tributary by itself may not connect the lower road.
                    // Probe its own landings. The carrying checks exercise
                    // loss of a crossing and end-to-end diversion separately.
                    int span=mask==(1<<RidgeMap.Upstream) ? RidgeMap.Upstream : 0;
                    var (x,z)=map.Approach(span,0);
                    var goal=map.Approach(span,1);
                    var route=map.Route(x,z,goal.X,goal.Y);
                    Require((route!=null)==(mask!=0),$"Incorrect bank connectivity for {map.Code}, mask {mask}");
                    if (route==null) continue;
                    Require(Enumerable.Range(0,3).Any(i=>map.Open(i) && Duel.CrossesDeck(map,i,x,z,route)),
                        $"No working span in the ordered route on {map.Code}, mask {mask}");
                    foreach (var point in route)
                    {
                        Require(map.Clear(x,z,point.X,point.Y),"Route crossed closed geometry");
                        (x,z)=point;
                    }
                    Require((x,z)==goal,"Route stopped short of its bank");
                }
            }
            for(int seat=0;seat<RidgeCapacity.PairedSeats;seat++)
            {
                var d=Scenario.Open(Arena.Ridge,Side.Custodians,Side.FarShore,
                    survey:RidgeMap.Generate(68231,false));
                CapacityStart(d);
                int id=Own(d,seat,Hull.Patrol).Id;
                March(d,seat,id,(OriginX,d.View(seat).Layout.MainY));
                d.CutWithoutWitness(seat,id);
                var clear=Preset((GridField("fog"),0),(GridField("alloyRecovery"),100));
                var threat=Scenario.Open(Arena.Ridge,Side.Custodians,Side.FarShore,clear,
                    survey:RidgeMap.Generate(68231,false));
                CapacityStart(threat);
                threat.PassageThreat(seat);
                // Only fixed-pad orders have opposing reserved lanes. Keep
                // their directional assertion independent of free placement.
                var fixedMap=RidgeMap.Reference;
                var only=fixedMap.WithGround(1<<2,2,fixedMap.SpanY(2),fixedMap.ClearedMask);
                int dir=seat==0 ? -1 : 1;
                var path=Duel.FieldRoute(OriginX-dir*14000,only.MainY,OriginX+dir*14000,only.MainY,only);
                Require(path!=null && path.Any(p=>Math.Abs(p.X-OriginX)<Bank &&
                    Math.Sign(p.Y-only.SpanY(2))==dir && Math.Abs(p.Y-only.SpanY(2))<=LaneHalfWidth),
                    $"Fixed receiving convoy lost directional lane for bank {seat}");
                PaidReturn(seat,false);
                PaidReturn(seat,true);
            }
            Console.WriteLine("PASS passage masks, both station extremes and sizes, private scouting, " +
                "loaded hold and physical middle-span return from both banks");
        }
    }
}
