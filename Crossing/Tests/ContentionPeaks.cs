#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using static Crossing.RidgeLayout;

namespace Crossing
{
    public static partial class DuelChecks
    {
        // Exercise the same lens calculations and filtered cut that precede a draw.
        // No image, GPU upload or presentation is simulated by this check.
        private static void Cut(Peak p, bool zoom)
        {
            var d=p.Game;
            DuelView initial, west;
            float far, near;
            using (p.Time(Part.Operation))
            {
                var lens=new RidgeWatch.Lens();
                initial=lens.Read(d,1);
                west=lens.Read(d,0);
                var map=west.Layout;
                far=RidgeLensFit.Board(.001f*map.Margin,.0005f*(map.Bottom-map.Top),
                    RidgeLensFit.PublicHeight(.25f,map.Scale),65,39,16f/9);
                near=RidgeLensFit.Body(map.Scale.For(west.Own,zoom?Hull.Scout:Hull.Patrol),1,41,39,16f/9);
            }
            Require(initial.Seat==1 && west.Seat==0 && !west.IsAllSeatsObserver &&
                west.EffectsThrough==west.EventSerial && west.Units.Select(c=>c.Id)
                    .SequenceEqual(d.View(0).Units.Select(c=>c.Id)), "Cut carried prior seat's cues or roster");
            Require(far>near && near>0, "Camera travel");
            p.OtherCount++;
            p.Detail=$"lens={(zoom?"zoom":"cut")} near={near} far={far}";
        }

        private static void BridgePeak(Peak p,int at)
        {
            var d=p.Game;
            var map=d.View(0).Layout;
            int gap=map.Scale.Gap(Hull.Patrol,Hull.Patrol)+50;
            const int columnDepth=15500;
            int size=(columnDepth+gap-1)/gap;
            var (span,exit,starts,gunStand)=BridgePeakSite(d,map,gap,size);
            var deck=map.Deck(span);
            int heading=RidgeConvoy.Bearing(deck.TX-deck.X,deck.TY-deck.Y);
            var march=new Dictionary<int,double>();
            int gun;
            using (new Scenario.Edit(d))
            {
                foreach(var start in starts)
                    march.Add(d.StageScaleActor(0,Hull.Patrol,start,heading:heading,hold:true),deck.Along(start.X,start.Y));
                gun=d.StageScaleActor(1,Hull.Heavy,gunStand,hold:true);
            }
            var east=d.View(1);
            var shooter=east.Units.Single(c=>c.Id==gun);
            var shot=new RidgeShotLine(shooter.X,shooter.Y,map.SpanX(span),map.SpanY(span));
            Require(RidgeBridgePermit.Target(east,span) &&
                RidgeTargeting.GunRange(east,shooter).Within(east.Config,east.Layout,shooter.X,shooter.Y,shot),
                $"{map.Code} deck {span} is outside the gun's visible firing solution");
            foreach(var id in march.Keys) March(d,0,id,exit);
            Order(d,1,Maneuver.Breach,gun,span);
            int hp=east.Passages[span].Health;
            p.After=(t,w,e)=>
            {
                if (t==Together)
                {
                    var moving=w.Units.Where(c=>march.TryGetValue(c.Id,out double start) && deck.Along(c.X,c.Y)>start).ToArray();
                    p.PeakCount=moving.Length;
                    Require(p.PeakCount>=3 && moving.Any(c=>deck.Contains(c.X,c.Y)) &&
                        e.Passages[span].Health<hp && e.Passages[span].Open,
                        $"Breach while crossing moved {p.PeakCount}/{march.Count}, deck {span} {hp}->{e.Passages[span].Health}");
                }
                if(t==at) Cut(p,false);
            };
        }

        private static (int Span,(int X,int Y) Exit,(int X,int Y)[] Starts,(int X,int Y) Gun) BridgePeakSite(
            Duel d,RidgeMap map,int gap,int size)
        {
            const int step=RidgeMap.ReliefPitch/2;
            int spacing=map.Scale.Gap(Hull.Patrol,Hull.Heavy)+50;
            int reach=Math.Min(d.Config.Sight(Hull.Heavy),d.Config.Range(Hull.Heavy));
            for(int span=0;span<map.PublicCount;span++)
            {
                if(!map.Open(span)) continue;
                var deck=map.Deck(span);
                var exit=map.Approach(span,1);
                if(!d.OpenProjectStand(Hull.Patrol,exit.X,exit.Y)) continue;
                int front=Math.Min(3000,(int)deck.Length/4);
                for(int lead=front;lead>=-front;lead-=step)
                {
                    var starts=Enumerable.Range(0,size).Select(i=>DenialStation(map,span,lead-i*gap)).ToArray();
                    if(starts.Any(s=>!d.OpenProjectStand(Hull.Patrol,s.X,s.Y) ||
                        !RidgeConvoy.Clear(map,Hull.Patrol,s.X,s.Y,exit.X,exit.Y))) continue;

                    int cx=map.SpanX(span),cy=map.SpanY(span);
                    for(int along=step;along<reach;along+=step)
                    foreach(int across in new[]{spacing,-spacing,0})
                    {
                        var point=DenialStation(map,span,along,across);
                        if(across==0 && deck.Along(point.X,point.Y)<deck.Along(exit.X,exit.Y)+spacing) continue;
                        long dx=point.X-(long)cx,dy=point.Y-(long)cy;
                        if(dx*dx+dy*dy>=(long)reach*reach || !d.OpenProjectStand(Hull.Heavy,point.X,point.Y) ||
                            !map.FireLine(point.X,point.Y,cx,cy)) continue;
                        return (span,exit,starts,point);
                    }
                }
            }
            throw new InvalidOperationException($"{map.Code} has no open crossing for the contention column and gun");
        }

        private static void SeaPeak(Peak p,int at)
        {
            var d=p.Game;
            var map=d.View(0).Layout;
            int gap=map.Marine.Separation;
            var sea=map.Coast;
            var spawn=(from edge in sea.Shores.ToArray() where edge.DY==-1
                from j in Enumerable.Range(1,8)
                let q=edge.At(j*edge.Length/9)
                let x=q.X let y=q.Y-30000
                where sea.Navigable(x,y) && sea.Navigable(x+gap,y) && sea.Clear(x,y,x+gap,y)
                select (x,y)).First();
            int a=d.FleetActor(0,Hull.Cutter,spawn), b=d.FleetActor(1,Hull.Cutter,(spawn.x+gap,spawn.y));
            Order(d,0,Maneuver.Attack,a,b);
            Order(d,1,Maneuver.Attack,b,a);
            p.After=(t,w,e)=>
            {
                if(t==Together)
                {
                    p.PeakCount=w.Events.Count(ev=>ev.Tick==w.Tick && ev.Damage>0 && (ev.Source==a || ev.Source==b));
                    Require(p.PeakCount==2, $"Naval crossfire {p.PeakCount} at gap {gap}");
                }
                if(t!=at) return;
                byte[] checkpoint;
                Duel restored;
                using (p.Time(Part.Operation))
                {
                    checkpoint=d.SaveState();
                    restored=Duel.RestoreState(checkpoint,d.Scale);
                }
                Require(restored.SaveState().SequenceEqual(checkpoint) &&
                    SeatPacket(w).SequenceEqual(SeatPacket(restored.View(0))) &&
                    SeatPacket(e).SequenceEqual(SeatPacket(restored.View(1))), "Naval checkpoint drift");
                p.OtherCount++;
                p.Bytes=checkpoint.Length;
                p.Detail=$"cutterX={spawn.x} cutterY={spawn.y} spacing={gap}";
            };
        }

        private static void ReinforcementPeak(Peak p,int at)
        {
            var d=p.Game;
            var tickets=new HashSet<(int,int)>();
            var arrivals=new HashSet<int>();
            bool validTickets=true;
            d.OrderChanged+=r=>
            {
                if(r.Stage==RidgeOrderStage.Reserved) validTickets &= tickets.Add((r.Seat,r.Ticket));
                if(r.Stage==RidgeOrderStage.Completed)
                    validTickets &= tickets.Remove((r.Seat,r.Ticket)) && arrivals.Add(r.Actor);
            };
            for(int seat=0;seat<2;seat++)
            {
                int id=Own(d,seat,Hull.Base).Id;
                Order(d,seat,Maneuver.Train,id,(int)Hull.Patrol);
            }
            var job=Own(d,0,Hull.Base).Jobs.Single();

            var salvo=new Dictionary<int,int>();
            using(new Scenario.Edit(d))
            {
                var m=d.View(0).Layout;
                int gap=RidgeScale.Gap(Hull.Heavy,Hull.Heavy)+500;
                for(int x=OriginX-71000;x<OriginX-26000 && salvo.Count<8;x+=15000)
                for(int y=m.Top+12000;y<m.Bottom-3000 && salvo.Count<8;y+=gap)
                {
                    if(!RidgeConvoy.Fits(m,Hull.Heavy,x,y) || !RidgeConvoy.Fits(m,Hull.Worker,x+6700,y)
                        || !m.FireLine(x,y,x+6700,y)) continue;
                    var gun=d.StageScaleActor(0,Hull.Heavy,(x,y),hold:true);
                    var target=d.StageScaleActor(1,Hull.Worker,(x+6700,y));
                    salvo.Add(gun,target);
                }
            }
            Advance(d,job.Duration+job.DeployTicks-1);
            Require(validTickets && tickets.Count==2 && arrivals.Count==0,"Arrival window");
            Require(salvo.Count==8 && salvo.Values.All(id=>d.View(0).Units.Any(u=>u.Id==id)), $"Missing gun target, staged {salvo.Count}, visible {salvo.Values.Count(id=>d.View(0).Units.Any(u=>u.Id==id))}");
            p.Before=t=>
            {
                if(t==at) using (p.Time(Part.Operation))
                    foreach(var s in salvo) Order(d,0,Maneuver.Attack,s.Key,s.Value);
            };
            p.After=(t,w,e)=>
            {
                Require(validTickets,"Duplicate purchase, lost or repeated arrival");
                if(t==Together)
                {
                    p.PeakCount=arrivals.Count;
                    Require(tickets.Count==0 && arrivals.Count==2 &&
                        w.Units.Concat(e.Units).Where(c=>arrivals.Contains(c.Id) && c.Kind==Hull.Patrol)
                        .Select(c=>c.Id).Distinct().Count()==2,"Paid deployments lost");
                }
                if(t==at)
                {
                    p.OtherCount=w.Events.Count(hit=>hit.Tick==w.Tick && hit.Damage>0 &&
                        salvo.TryGetValue(hit.Source,out var target) && target==hit.Target);
                    Require(p.OtherCount==salvo.Count,$"Heavy volley {p.OtherCount}/{salvo.Count}");
                    var hits=w.Events.Where(hit=>hit.Tick==w.Tick && salvo.ContainsKey(hit.Source));
                    p.Detail=$"impactX={(int)hits.Average(hit=>hit.X)} impactY={(int)hits.Average(hit=>hit.Y)}";
                }
            };
        }

        private static void YardPeak(Peak p,int at)
        {
            var d=p.Game;
            var lot=ScaleLot(d,Hull.Depot,5000);
            int depot=d.StageScaleActor(1,Hull.Depot,(lot.X,lot.Y));
            d.DamagePost(depot,1);
            int gun=d.StageScaleActor(0,Hull.Heavy,lot.ToWorld(-lot.LocalHalfX-5000,0),hold:true);
            Order(d,0,Maneuver.Attack,gun,depot);
            int gap=RidgeScale.Gap(Hull.Patrol,Hull.Patrol)+100;
            var army=new Dictionary<int,(int X,int Y)>();
            using(new Scenario.Edit(d))
            {
                var m=d.View(0).Layout;
                for(int y=m.Top+12000;y<m.Bottom-12000 && army.Count<32;y+=gap)
                for(int x=OriginX-65000;x<OriginX-38000 && army.Count<32;x+=gap)
                {
                    if(!RidgeConvoy.Fits(m,Hull.Patrol,x,y) || !RidgeConvoy.Fits(m,Hull.Patrol,x+1300,y) ||
                        !m.Clear(x,y,x+1300,y)) continue;
                    army.Add(d.StageScaleActor(0,Hull.Patrol,(x,y),hold:true),(x,y));
                }
            }
            Require(army.Count==32, "Staged march population");
            p.Before=t=>
            {
                if(t==at) using (p.Time(Part.Operation))
                    foreach(var unit in army) March(d,0,unit.Key,(unit.Value.X+1300,unit.Value.Y));
            };
            p.After=(t,w,e)=>
            {
                if(t==Together)
                {
                    p.PeakCount=e.Events.Count(hit=>hit.Tick==e.Tick && hit.Target==depot && hit.Lethal);
                    Require(p.PeakCount==1 && e.Units.All(c=>c.Id!=depot),"Industrial loss");
                    p.Detail=$"depotX={lot.X} depotY={lot.Y}";
                }
                if(t==at)
                {
                    p.OtherCount=w.Units.Count(c=>army.TryGetValue(c.Id,out var pos) && c.X>pos.X);
                    Require(p.OtherCount==army.Count,$"Only {p.OtherCount} of {army.Count} advanced on order");
                }
            };
        }

        private static void RevealPeak(Peak p,int at)
        {
            var d=p.Game;
            var map=d.View(0).Layout;
            int gap=map.Scale.Gap(Hull.Worker,Hull.Worker)+50;
            int radius=3*gap;
            // The full worker grid needs contiguous ground and a clear
            // line to the central scout. The observer starts out of sight.
            var target=OpenStrip(map,radius,radius,accept:(x,y)=>
            {
                if(!RidgeConvoy.Fits(map,Hull.Scout,x,y)) return false;
                for(int dx=-radius;dx<=radius;dx+=gap)
                for(int dy=-radius;dy<=radius;dy+=gap)
                    if(!RidgeConvoy.Fits(map,Hull.Worker,x+dx,y+dy) ||
                        !map.Visible(x,y,x+dx,y+dy)) return false;
                return true;
            });
            var source=OpenStrip(map,gap,gap,anchor:map.Pad(d.View(0).HomePad),accept:(x,y)=>
                Math.Abs(x-target.X)>d.Config.Sight(Hull.Scout)+radius && RidgeConvoy.Fits(map,Hull.Scout,x,y));
            var scout=d.StageScaleActor(0,Hull.Scout,source);
            var hidden=new HashSet<int>();
            using(new Scenario.Edit(d))
            {
                for(int x=-3;x<=3;x++)
                for(int y=-3;y<=3;y++)
                    if(x!=0 || y!=0)
                        hidden.Add(d.StageScaleActor(1,Hull.Worker,(target.X+gap*x,target.Y+gap*y)));
            }
            Require(d.View(0).Units.All(c=>!hidden.Contains(c.Id)),"Rivals already revealed");
            var seen=new Dictionary<int,Contact>();
            // Stage immediately after step, before the two reports, so complete
            // recorded ticks also show this exact reveal in Watch playback.
            p.BeforeReport=t=>
            {
                if(t<=4) using (p.Time(Part.Fixture))
                    d.SetObserverFixture(scout,t==Together || t==3 ? target : source);
            };
            p.After=(t,w,e)=>
            {
                var known=w.Units.Where(c=>hidden.Contains(c.Id)).ToArray();
                if(t==Together)
                {
                    foreach(var c in known) seen.Add(c.Id,c);
                    p.PeakCount=seen.Count;
                    Require(seen.Count>=32,$"Only {seen.Count} staged contacts appeared");
                }
                else if(t==3) Require(known.Length==seen.Count && known.All(c=>!c.SameSighting(seen[c.Id])),
                    "Reacquisition retained stale sighting");
                else Require(known.Length==0,$"Stale contacts at {w.Tick}");
                if(t==at || t==at+1 || t==at+2) Cut(p,true);
            };
        }
    }
}
