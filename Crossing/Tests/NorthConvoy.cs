#nullable enable
using System;
using System.Linq;
using static Crossing.RidgeLayout;

namespace Crossing
{
    public static partial class DuelChecks
    {
        // Three paid installations. No control may borrow another deck's
        // geometry, a spare permit or an undisclosed footing from the host.
        public static void NorthConvoy()
        {
            const int permits=3;
            Require(RiverSettings().TrySet(GridField("outerLimit"),permits,out var cfg),"Three field permits");
            foreach(bool compact in new[]{false,true})
            foreach(int seat in new[]{0,1})
            {
                var survey=PassageBoard(m=>m.FieldCount>=permits,"three field permits",compact,compact ? 119 : 68231);
                var d=CrossingMatch(survey,cfg);
                var view=d.View(seat);
                var map=view.Layout;
                int sign=seat==0 ? -1 : 1;
                bool Free(int i)
                {
                    var pair=map.Spans[i];
                    var stand=CrewStand(map,i,seat);
                    return map.CanBridge(i,pair.Y,pair.TY) && d.OpenProjectStand(Hull.Worker,stand.X,stand.Y);
                }
                var slots=Enumerable.Range(map.PublicCount,map.FieldCount).Where(Free).ToArray();
                Require(slots.Length>=permits,"Missing independent, legal service faces on "+map.Code);
                // Find a full run through the physical deck plus the dry
                // approach, keeping the original 40 m minimum in both widths.
                (int Link,(int X,int Y) Start,(int X,int Y) End,(int X,int Y) Guard) Lane()
                {
                    foreach(int i in slots)
                    {
                        var p=map.Spans[i];
                        var preview=map.WithGround(map.OpenMask.With(i),i,p.Y,map.ClearedMask,farY:p.TY);
                        var foot=map.BridgeAnchor(i,seat);
                        var far=map.BridgeAnchor(i,1-seat);
                        var stand=CrewStand(map,i,seat);
                        int spacing=map.Scale.Gap(Hull.Patrol,Hull.Worker)+RidgeSite.Access;
                        (int X,int Y) Extend((int X,int Y) at,int mm)=>
                            (at.X+(int)Math.Round(mm*p.Cos),at.Y+(int)Math.Round(mm*p.Sin));
                        int clearance=map.Scale.Service(Hull.Worker)+map.Scale.Gap(Hull.Worker,Hull.Worker);
                        int minimum=Math.Max(clearance,(int)Math.Ceiling((40000-p.Length)/2));
                        for(int offset=minimum;offset<=minimum+4*RidgeMap.ReliefPitch;offset+=RidgeMap.ReliefPitch/8)
                        {
                            var a=Extend(foot,sign*offset);
                            var b=Extend(far,-sign*offset);
                            var guard=Extend(a,sign*spacing);
                            if(map.RiverWet(a.X,a.Y) || map.RiverWet(b.X,b.Y) ||
                                !d.OpenProjectStand(Hull.Worker,a.X,a.Y) || !d.OpenProjectStand(Hull.Patrol,guard.X,guard.Y) ||
                                !RidgeConvoy.Clear(preview,Hull.Worker,a.X,a.Y,b.X,b.Y) ||
                                !RidgeConvoy.Clear(preview,Hull.Patrol,guard.X,guard.Y,b.X,b.Y) ||
                                RidgeConvoy.Clear(map,Hull.Worker,a.X,a.Y,b.X,b.Y) ||
                                !RidgeConvoy.Fits(preview,Hull.Worker,stand.X,stand.Y)) continue;
                            return (i,a,b,guard);
                        }
                    }
                    throw new InvalidOperationException($"No supported paid convoy lane on {map.Code} for seat {seat}");
                }
                var (link,here,there,escort)=Lane();
                int worker=d.StageCrossingActor(seat,Hull.Worker,here.X,here.Y,true);
                int guard=d.StageCrossingActor(seat,Hull.Patrol,escort.X,escort.Y);
                var chosen=slots.Where(i=>i!=link).Take(permits-1).Append(link).ToArray();
                var expected=map.OpenMask;
                int engineer=-1;
                foreach(int slot in chosen)
                {
                    var pair=map.Spans[slot];
                    var limits=map.BridgeBand(slot);
                    Require(!map.BridgeCoordinate(slot,limits.Min-1,pair.TY) &&
                        !map.BridgeCoordinate(slot,pair.Y,limits.Max+1),"Unsurveyed field bearing");
                    foreach(int other in chosen.Where(j=>j!=slot))
                        Require(!map.DecksOverlap(slot,pair.Y,pair.TY,other,map.SpanNearY(other),map.SpanFarY(other)),
                            "Overlapping field installations");
                    var face=CrewStand(map,slot,seat);
                    int crew=d.StageCrossingActor(seat,Hull.Worker,face.X,face.Y);
                    if(slot==link) engineer=crew;
                    CheckPermit(d,seat,RidgeBridgePermit.Place(map,crew,slot,pair.Y,pair.TY),true);
                    expected=expected.With(slot);
                }
                int paid=permits*cfg.BridgePrice(view.Own,true);
                Advance(d,cfg.BridgeTicks(view.Own,true));
                var state=ShelterPacket(d,seat);
                Require(state.Stock==view.Stock-paid && state.Layout.OpenMask==expected &&
                    chosen.All(i=>state.Layout.Open(i) && state.Layout.BridgeAnchor(i,0)==map.BridgeAnchor(i,0) &&
                        state.Layout.BridgeAnchor(i,1)==map.BridgeAnchor(i,1)) &&
                    state.Layout.Clear(here.X,here.Y,there.X,there.Y) &&
                    !d.Apply(seat,RidgeBridgePermit.Place(map,engineer,link,map.SpanNearY(link)+1,map.SpanFarY(link))),
                    "Field crossing changed its quote, opening or surveyed bearings");
                var deck=state.Layout.Deck(link);
                var stand=CrewStand(map,link,seat);
                var rest=new[]{1,-1}.Select(side=>
                    (X:stand.X-(int)Math.Round(side*deck.Sin*5000),Y:stand.Y+(int)Math.Round(side*deck.Cos*5000)))
                    .First(p=>d.OpenForStage(engineer,p.X,p.Y));
                March(d,seat,engineer,rest);
                Until(d,Duel.Rate*20,()=>At(Actor(d,seat,engineer),rest),"Engineer could not clear landing");
                Order(d,seat,Maneuver.Escort,guard,worker);
                March(d,seat,worker,there);
                int speed=cfg.Speed(Hull.Worker,view.Own);
                double run=Math.Sqrt(Math.Pow(there.X-here.X,2)+Math.Pow(there.Y-here.Y,2));
                int budget=Duel.Rate*((int)Math.Ceiling(run/speed)+12),maxGap=0;
                int clearance=map.Scale.Gap(Hull.Worker,Hull.Patrol);
                int courierTick=-1,escortTick=-1;
                void CheckTread(int x,int y,ref int tick)
                {
                    double at=deck.Along(x,y);
                    if(at<0 || at>deck.Length) return;
                    Require(Math.Abs(deck.Across(x,y))<=deck.HalfWidth && state.Layout.TidalSupport(x,y,out _),
                        "Convoy left the actual deck");
                    if(tick<0 && sign*(at-deck.Length*.5)<=0) tick=d.Tick;
                }
                while(budget-->0)
                {
                    d.Step();
                    var sample=d.CrewStepSample(worker,guard);
                    long dx=sample.X-sample.GX,dy=sample.Y-sample.GY;
                    int gap=(int)Math.Ceiling(Math.Sqrt(dx*dx+dy*dy));
                    maxGap=Math.Max(maxGap,gap);
                    Require(sample.Cargo==7 && sample.Stock==view.Stock-paid && sample.Escort==worker &&
                        sample.Free && sample.InSight && dx*dx+dy*dy>=(long)clearance*clearance &&
                        gap<=cfg.EscortGap+speed/5+2,$"Convoy lost formation or cargo at {d.Tick}, {sample}");
                    CheckTread(sample.X,sample.Y,ref courierTick);
                    CheckTread(sample.GX,sample.GY,ref escortTick);
                    if((sample.X,sample.Y)==there && sign*(deck.Along(sample.GX,sample.GY)-deck.Length*.5)<-deck.Length*.5) break;
                }
                Require(courierTick>0 && escortTick>0 && budget>=0,"Both actors must traverse the selected installation");
                Console.WriteLine($"PASS field convoy compact={compact} seat={seat} slot={link} carrier={courierTick} guard={escortTick} cargo=7 maxGap={maxGap} openMask={expected} paid={paid}");
            }
        }
    }
}
