#nullable enable
using System;
using System.Linq;

namespace Crossing
{
    public static partial class DuelChecks
    {
        // Translate real surveyed bearings in millimetres. A band is only
        // an envelope. Prove the chosen pair carries the actual worker.
        public static void PlayerSpan()
        {
            var cfg=RiverSettings();
            foreach(bool compact in new[]{false,true})
            foreach(int seat in new[]{0,1})
            {
                int rival=1-seat;
                int shift=seat==0 ? 237 : -679;
                bool Usable(RidgeMap m,int i)
                {
                    int y=m.SpanNearY(i)+shift,far=m.SpanFarY(i)+shift;
                    if(!m.CanBridge(i,y,far))return false;
                    var a=RidgeBridgePermit.BridgeFace(m,i,seat,y,far,Hull.Worker,0);
                    var b=RidgeBridgePermit.BridgeFace(m,i,rival,y,far,Hull.Worker,0);
                    if(!RidgeConvoy.Fits(m,Hull.Worker,a.X,a.Y) || !RidgeConvoy.Fits(m,Hull.Worker,b.X,b.Y) ||
                        RidgeConvoy.Clear(m,Hull.Worker,a.X,a.Y,b.X,b.Y))return false;
                    var test=m.WithGround(m.OpenMask.With(i),i,y,m.ClearedMask,farY:far);
                    return RidgeConvoy.Clear(test,Hull.Worker,a.X,a.Y,b.X,b.Y);
                }
                var map=PassageBoard(m=>FieldSlot(m,k=>Usable(m,k))>=0,"player-selected bridge",compact).WithPrivateDeposits();
                int slot=FieldSlot(map,k=>Usable(map,k));
                int y=map.SpanNearY(slot)+shift,far=map.SpanFarY(slot)+shift;
                var (lo,hi)=map.BridgeBand(slot);
                Require(map.SpanCount<=RidgeMap.MaxPassages && map.DeckSiteCount==2*map.SpanCount &&
                    !map.CanBridge(map.SpanCount,y,far) && !map.TryBridgeSite(map.SpanCount,y,out _,out _) &&
                    !map.CanBridge(-1,y,far) && map.CanBridge(slot,y,far) &&
                    !map.CanBridge(slot,lo-1,far) && !map.CanBridge(slot,y,hi+1) &&
                    map.DecksOverlap(slot,y,far,slot,y,far) &&
                    Enumerable.Range(0,map.PublicCount).All(p=>!map.DecksOverlap(slot,y,far,p,map.SpanNearY(p),map.SpanFarY(p))),
                    $"Crossing {slot} lost its physical bounds or overlaps a public deck.");
                var from=RidgeBridgePermit.BridgeFace(map,slot,seat,y,far,Hull.Worker,0);
                var to=RidgeBridgePermit.BridgeFace(map,slot,rival,y,far,Hull.Worker,0);
                var live=CrossingMatch(map,cfg);
                var idle=CrossingMatch(map,cfg);
                int worker=TerrainStand(live,map,seat,Hull.Worker,from.X,from.Y);
                Require(worker==TerrainStand(idle,map,seat,Hull.Worker,from.X,from.Y),"Mismatched control crew");
                int stock=live.View(seat).Stock;
                var side=live.View(seat).Own;
                int price=cfg.BridgePrice(side,true),ticks=cfg.BridgeTicks(side,true);
                bool SameHiddenView()=>SeatPacket(live.View(rival)).SequenceEqual(SeatPacket(idle.View(rival)));
                var build=RidgeBridgePermit.Place(map,worker,slot,y,far);
                string predicate=$"PlayerSpan/{(compact ? "compact" : "wide")}/seat-{seat}";
                using (Scenario.TimedGameplay(live,predicate+"/construction","TRAIL.DuelChecks.TrailChecks.PlayerSpan"))
                {
                    VerifyAnchorOrder(map,worker,slot,y,far);
                    CheckPermit(live,rival,build,false);
                    CheckPermit(live,seat,RidgeBridgePermit.Place(map,worker,slot,lo-1,far),false);
                    CheckPermit(live,seat,RidgeBridgePermit.Place(map,worker,slot,y,hi+1),false);
                    foreach(int p in Enumerable.Range(0,map.PublicCount))
                        CheckPermit(live,seat,RidgeBridgePermit.Place(map,worker,p,map.SpanNearY(p),map.SpanFarY(p)),false);
                    CheckPermit(live,seat,new Directive(Maneuver.SiteBridge,worker,map.SpanCount,y),false);
                    Require(SameHiddenView() && live.View(seat).Stock==stock,"Invalid placement altered job or stock");
                    CheckPermit(live,seat,build,true);
                    var owner=ShelterPacket(live,seat);
                    var job=owner.Passages[slot];
                    Require(job.Builder==worker && job.Y==y && job.FarY==far &&
                        owner.Stock==stock-price && job.Total==ticks && !owner.Layout.Open(slot) &&
                        SameHiddenView(),"Private bridge quote or chosen point lost");
                    Advance(live,ticks-1);
                }
                using (Scenario.TimedGameplay(idle,predicate+"/idle-construction","TRAIL.DuelChecks.TrailChecks.PlayerSpan"))
                    Advance(idle,ticks-1);
                using (Scenario.TimedGameplay(live,predicate+"/opening","TRAIL.DuelChecks.TrailChecks.PlayerSpan"))
                {
                    Require(live.View(seat).Passages[slot].Left==1 &&
                        !RidgeConvoy.Clear(live.View(seat).Layout,Hull.Worker,from.X,from.Y,to.X,to.Y) && SameHiddenView(),
                        "A site opened early or was disclosed from under fog");
                    live.Step();
                }
                using (Scenario.TimedGameplay(idle,predicate+"/idle-opening","TRAIL.DuelChecks.TrailChecks.PlayerSpan"))
                    idle.Step();
                using var gameplay=Scenario.TimedGameplay(live,predicate+"/sight-and-crossing","TRAIL.DuelChecks.TrailChecks.PlayerSpan");
                var deck=ShelterPacket(live,seat);
                var ground=deck.Layout;
                var steel=ground.Deck(slot);
                int cx=ground.SpanX(slot),cy=ground.SpanY(slot);
                // One millimetre outside the running lane in projected
                // section space must not receive support from this span.
                int outside=(int)Math.Ceiling(ground.LaneClearance(slot)/steel.Cos)+2;
                bool hiddenAtOpening=SameHiddenView();
                Require(deck.Stock==stock-price && ground.Open(slot) && steel.Y==y && steel.TY==far &&
                    RidgeConvoy.Clear(ground,Hull.Worker,from.X,from.Y,to.X,to.Y) &&
                    steel.Contains(cx,cy) && !steel.Contains(cx,cy+outside) &&
                    hiddenAtOpening && !map.Open(slot),"Opening moved, leaked or changed the base survey");
                int step=RidgeMap.ReliefPitch;
                bool Lookout()
                {
                    int edge=cx+(rival==0 ? -1 : 1)*ground.GapHalf(slot);
                    int at=(int)Math.Round(ground.SpanYAt(slot,edge));
                    for(int n=1;n*step<cfg.Sight(Hull.Scout);n++)
                    foreach(int sideSign in new[]{-1,1})
                    {
                        int x=edge,y0=at+sideSign*n*step;
                        if(!live.OpenProjectStand(Hull.Scout,x,y0) || !ground.FireLine(x,y0,edge,at))continue;
                        int observer=TerrainStand(live,ground,rival,Hull.Scout,x,y0);
                        // Observe from the deck edge, then leave the worker's path clear.
                        if(!live.View(rival).Passages[slot].Seen)return false;
                        live.StageBeyondBridge(observer,slot,rival);
                        return true;
                    }
                    return false;
                }
                bool scouted=Lookout();
                Require(scouted,"No legal scout observation of the selected deck");
                var seen=ShelterPacket(live,rival);
                Require(seen.Layout.Open(slot) && seen.Layout.SpanNearY(slot)==y && seen.Layout.SpanFarY(slot)==far &&
                    seen.Passages[slot].Y==y && seen.Passages[slot].FarY==far &&
                    seen.Passages[slot].Total==0 && seen.Passages[slot].Left==0,
                    "Scout failed to discover the crossing or saw private costs");
                March(live,seat,worker,to);
                bool used=false;
                double dx=to.X-from.X,dy=to.Y-from.Y;
                int budget=Duel.Rate*((int)Math.Ceiling(Math.Sqrt(dx*dx+dy*dy)/Actor(live,seat,worker).Speed)+9);
                while(budget-->0)
                {
                    live.Step();
                    var a=Actor(live,seat,worker);
                    if(Math.Abs(a.X-cx)<ground.GapHalf(slot))
                    {
                        Require(steel.Contains(a.X,a.Y),"Worker used a different crossing");
                        used=true;
                    }
                    if(At(a,to))break;
                }
                Require(used && At(Actor(live,seat,worker),to),"Worker failed to traverse its new deck");
                var finished=Actor(live,seat,worker);
                ObserveTrail(predicate,
                    new { Seat=seat, Compact=compact, Shift=steel.Y-map.SpanNearY(slot),
                        FarShift=steel.TY-map.SpanFarY(slot), HiddenAtOpening=hiddenAtOpening,
                        Scouted=scouted, Paid=stock-deck.Stock,
                        ConstructionTicks=idle.Tick, Finished=At(finished,to), Used=used, Tick=live.Tick });
                Console.WriteLine($"PASS player bridge {map.Code} seat={seat} span={slot} y={y}/{far} paid={price} ticks={ticks} hidden=equal revealed=1 crossed=1");
            }
        }
    }
}
