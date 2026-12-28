#nullable enable
using System;
using System.Linq;
using static Crossing.RidgeLayout;

namespace Crossing
{
    public sealed partial class Duel
    {
        // Exercise sight, orders, hauling and the real movement step without
        // having to march from the starting basins or play a whole match.
        internal void PassageHaul(int seat, bool bypass)
        {
            int pad=seat*3+1;
            const int slot=SlotCount/2;
            // Home ore uses the middle of the scaled depot's south face.
            // Validate the unloading point independently of the dispatch code.
            var depot=layout.Pad(pad);
            var drop=(depot.X,Y:depot.Y+Scale.Site(Hull.Depot).HalfY+Scale.Service(Hull.Worker));
            if (layout.DeliveryAt(pad,slot,false)!=drop ||
                !RidgeConvoy.Fits(CurrentPassages,Hull.Worker,drop.X,drop.Y))
                throw new Exception($"Inaccessible home-ore delivery at {drop}, pad {pad} on {layout.Code}");
            var w=units.First(a=>a.Seat==seat && a.Kind==Hull.Worker);
            int direction=seat==0 ? -1 : 1;
            int before=stock[seat];
            using (new Scenario.Edit(this))
            {
                var destination=RidgeAdd(seat,Hull.Depot,depot);
                destination.Pad=pad;
                w.X=OriginX-direction*14000;
                w.Y=layout.MainY;
                RidgeStop(w);
                w.Cargo=7;
                w.LoadNode=w.NodeId=HomeNode(homePads[seat]);
                w.Slot=slot;
                w.Duty=Duty.Alloy;
                RidgeReturn(w);
                if (w.Receiver!=destination.Id || !(w.Path?.Count>0))
                    throw new Exception($"No initial ore return to pad {pad} on {layout.Code}, " +
                        $"expected {destination.Id}, got {w.Receiver} at slot {w.Slot}");
                if (bypass) ChangeSpan(2,true);
                ChangeSpan(0,false);
                ChangeSpan(1,false);
                ObservePassages();
                if (w.Cargo!=7 || stock[seat]!=before)
                    throw new Exception("Learned closure consumed or paid a load remotely");
                if (!bypass)
                {
                    if (w.Path?.Count>0 || w.X!=OriginX-direction*14000 ||
                        !w.RouteHeld || w.Standby!=Standby.Unsafe)
                        throw new Exception("Isolated crew kept an impossible path");
                    return;
                }
                if (w.Receiver!=destination.Id || !(w.Path?.Any(p=>
                    Math.Abs(p.X-OriginX)<Bank && Math.Abs(p.Y-layout.SpanY(2))<=LaneHalfWidth) ?? false))
                    throw new Exception("Loaded worker did not take the only safe bridge");
            }
            int budget=Rate*85000/w.Speed+Rate;
            bool crossed=false;
            while (w.Cargo>0 && budget-->0)
            {
                Step();
                if (CurrentPassages.Blocked(Round(w.X),Round(w.Y)))
                    throw new Exception("Worker entered a missing deck");
                if (Math.Abs(w.X-OriginX)<1000)
                {
                    if (Math.Sign(w.Y-layout.SpanY(2))!=direction ||
                        Math.Abs(w.Y-layout.SpanY(2))>LaneHalfWidth)
                        throw new Exception("Wrong lane on the new span");
                    crossed=true;
                }
                if (w.Cargo>0 && stock[seat]!=before) throw new Exception("Remote ore credit");
            }
            if (!crossed || w.Cargo!=0 || stock[seat]!=before+7 || Distance2(w,drop.X,drop.Y)>1)
                throw new Exception($"Physical detour failed for seat {seat} at {w.X},{w.Y}, expected {drop}, " +
                    $"crossed {crossed}, cargo {w.Cargo}, credited {stock[seat]-before}, works {works[seat].Phase}");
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
                if (mover.RouteHeld || !(mover.Path?.Any(p=>Math.Abs(p.X-OriginX)<Bank &&
                    Math.Abs(p.Y-layout.BypassY)<=LaneHalfWidth) ?? false))
                    throw new Exception("Detour ignored safe bypass in favour of threatened middle");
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
        private static void PassageChecks()
        {
            // The fixed bridges lose a 4 m centre section. The middle bridge
            // loses the full 20 m channel. Keep these independent of GapHalf.
            const int brokenHalf=2000,channelHalf=10000;
            const int stand=channelHalf+Clearance+Battlefield.CornerPad;
            foreach (int station in new[]{-RidgeMap.StationSteps,RidgeMap.StationSteps})
            foreach (int inset in new[]{0,RidgeMap.CompactInset})
            {
                var plan=Enumerable.Range(0,RidgeMap.Fields).Select(i=>RidgeMap.Reference[i]).ToArray();
                plan[RidgeMap.LandFields+1]=0; // Spacing control uses the default crossing interval.
                plan[0]=inset;
                plan[63]=station;
                var survey=new RidgeMap(plan);
                for (int mask=0;mask<8;mask++)
                {
                    var map=survey.WithPassages(mask);
                    Require(survey.OpenMask==3 && map.OpenMask==mask && map.Fingerprint==survey.Fingerprint,
                        "Changing a passage modified the public survey");
                    for (int i=0;i<3;i++)
                    {
                        int y=survey.MainY-(i==0 ? 0 : i==1 ? 26000 : 13000);
                        int half=i==2 ? channelHalf : brokenHalf;
                        bool open=(mask & (1<<i))!=0;
                        Require(map.Open(i)==open && map.SpanY(i)==y &&
                            map.Visible(OriginX-11000,y,OriginX+11000,y) &&
                            map.Clear(OriginX-11000,y,OriginX+11000,y)==open,
                            $"Sight or centre path mismatch at {i}, mask {mask}");
                        for (int bank=0;bank<2;bank++)
                        {
                            int sign=bank==0 ? -1 : 1;
                            var end=map.Approach(i,bank);
                            Require(end==(OriginX+sign*stand,y) && !map.Blocked(end.X,end.Y) &&
                                map.Clear(OriginX+sign*14000,y,end.X,end.Y),
                                $"Bad passage {i} work site {end}, bank {bank}, mask {mask}");
                            int edge=OriginX+sign*half;
                            Require(map.OnFailedSection(i,edge,y) && !map.OnFailedSection(i,edge+sign,y) &&
                                map.Blocked(edge,y)!=open && !map.Blocked(edge+sign,y),
                                $"Bad passage {i} gap boundary at {edge},{y}, bank {bank}, mask {mask}");
                        }
                    }
                    int x=OriginX-14000, z=map.MainY;
                    var route=map.Route(x,z,OriginX+14000,z);
                    Require((route!=null)==(mask!=0),$"Incorrect bank connectivity for {mask}");
                    if (route==null) continue;
                    foreach (var point in route)
                    {
                        Require(map.Clear(x,z,point.X,point.Y),"Route crossed closed geometry");
                        (x,z)=point;
                    }
                    Require(x==OriginX+14000 && z==map.MainY,"Route stopped short of its bank");
                }
            }
            for(int seat=0;seat<RidgeCapacity.PairedSeats;seat++)
            {
                var d=Match();
                int id=Own(d,seat,Hull.Patrol).Id;
                March(d,seat,id,(OriginX,RidgeMap.Reference.MainY));
                d.CutWithoutWitness(seat,id);
                var clear=Preset((GridField("fog"),0),(GridField("alloyRecovery"),100));
                Match(clear).PassageThreat(seat);
                Match(clear).PassageHaul(seat,false);
                var returning=Match(clear);
                // Far Shore cannot unload at a cold kiln. Commission through
                // the player order before isolating the loaded detour.
                if (returning.View(seat).Own==Side.FarShore)
                {
                    Order(returning,seat,Maneuver.Found,0,(int)WorksAction.Commission);
                    Until(returning,clear.WorksSeat+1,()=>returning.View(seat).HomeWorks.Online,
                        "Passage delivery kiln never commissioned");
                }
                returning.PassageHaul(seat,true);
            }
            Console.WriteLine("PASS passage masks, both station extremes and sizes, private scouting, " +
                "loaded hold and physical middle-span return from both banks");
        }
    }
}
