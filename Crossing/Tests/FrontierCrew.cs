#nullable enable
using System;
using System.Linq;
using static Crossing.RidgeLayout;

namespace Crossing
{
    public sealed partial class Duel
    {
        // Read each actual step without serializing two complete match views.
        internal (int X,int Y,int GX,int GY,int Cargo,int Stock,Standby Status,int Escort,bool InSight,bool Free)
            CrewStepSample(int workerId,int patrolId)
        {
            var w=Find(workerId)!;
            var g=Find(patrolId)!;
            int x=Round(w.X),y=Round(w.Y);
            return (x,y,Round(g.X),Round(g.Y),w.Cargo,stock[w.Seat],g.Standby,g.EscortId,
                RidgeSees(g,x,y,FieldSight(g)),Conflict(g,g.X,g.Y)==null && Conflict(w,w.X,w.Y)==null);
        }
    }

    public static partial class DuelChecks
    {
        // Reuse the FrontierRoutes obstruction fixture. Extend it past route
        // acceptance to measure one live worker and an assigned escort.
        public static void CrewThrough()
        {
            foreach (int seat in new[]{1,0})
            foreach (int side in new[]{-1,1})
            {
                var m=RidgeMap.Generate(ProjectSeed,seat==1);
                var cfg=Preset((GridField("worksSeat"),30),(GridField("startAlloy"),0));
                var d=Scenario.Open(Arena.Ridge,seat==0?Side.FarShore:Side.Custodians,Side.FarShore,cfg,false,m);
                Require(d.Apply(0,Ready)&&d.Apply(1,Ready),"Ready");
                Order(d,seat,Maneuver.Found,0,(int)WorksAction.Commission);
                Advance(d,cfg.WorksSeat);
                var v=d.View(seat);
                var ore=v.HomeWorks.Ore(m,seat);
                var home=RidgeHomestead.FoundingHQ(v,seat)!;
                int guard=Own(d,seat,Hull.Patrol).Id;
                int carrier=d.FleetActor(seat,Hull.Worker,ore,loaded:true);
                int clearance=m.Scale.Gap(Hull.Worker,Hull.Patrol);
                int spacing=clearance+Battlefield.CornerPad;
                var escort=new[]{(X:ore.X+side*spacing,Y:ore.Y),(X:ore.X,Y:ore.Y+side*spacing),
                    (X:ore.X-side*spacing,Y:ore.Y),(X:ore.X,Y:ore.Y-side*spacing)}
                    .First(p=>d.OpenForStage(guard,p.X,p.Y) && v.Layout.FireLine(ore.X,ore.Y,p.X,p.Y));
                d.StageReach(guard,escort);
                var gun=CoverWorker(d,seat,carrier,-side);
                Order(d,seat,Maneuver.Escort,guard,carrier);
                Order(d,seat,Maneuver.Gather,carrier,HomeNode(d.View(seat).HomePad));
                Advance(d,Duel.Rate/2);
                var held=Actor(d,seat,carrier);
                Require(held.RouteHeld && held.Cargo==7 && At(held,ore) && Actor(d,seat,guard).EscortId==carrier,"Escort during hold");
                // Remove exactly one threat. No repositioning of either traveller.
                d.StageReach(gun.Id,(gun.X,gun.Y));
                string label=$"{m.Code} seat={seat} side={side}";
                int workerSpeed=cfg.Speed(Hull.Worker,Side.FarShore), guardSpeed=cfg.Speed(Hull.Patrol,Side.FarShore);
                int budget=Duel.Rate*2*(m.NorthEnd+m.Margin)/workerSpeed;
                int allowance=cfg.EscortGap + workerSpeed/5 + 2;
                int workerStep=workerSpeed/Duel.Rate+2, guardStep=guardSpeed/Duel.Rate+2;
                static long Span(int x,int y,int a,int b)
                {
                    long dx=x-a,dy=y-b;
                    return dx*dx+dy*dy;
                }
                void Trip(bool outbound)
                {
                    int crossed=-1,escorted=-1,maxGap=0,t0=d.Tick;
                    bool departed=false;
                    string leg=outbound ? "to ore" : "to receiver";
                    int Crossing(int x,int y)
                    {
                        // The actual route can cross any contour. Independently
                        // require both actors to pass the perpendicular bisector
                        // of the two destinations on each leg.
                        long near=Span(x,y,ore.X,ore.Y),far=Span(x,y,home.X,home.Y);
                        if(outbound ? near>far : far>near) return -1;
                        return d.Tick;
                    }
                    var prev=d.CrewStepSample(carrier,guard);
                    while(d.Tick-t0<budget && d.Winner<0)
                    {
                        d.Step();
                        var s=d.CrewStepSample(carrier,guard);
                        if(d.Tick-t0==Duel.Rate && (s.X,s.Y)==(prev.X,prev.Y))
                            Require(!Actor(d,seat,carrier).RouteHeld,
                                $"{label} still held a second after the only threat left, {leg} at {s}");
                        // A bare centreline can pass next to a tree while a
                        // physical worker cannot. Check the issued trip once
                        // at departure, before movement retries can hide it.
                        if(!departed && (s.X,s.Y)!=(prev.X,prev.Y))
                        {
                            departed=true;
                            var origin=(s.X,s.Y);
                            foreach(var turn in d.OrderedNorth(carrier))
                            {
                                Require(v.Layout.TurnClear(Hull.Worker,origin.X,origin.Y,turn.X,turn.Y),
                                    $"{label} {leg} worker cannot clear issued leg {origin} to {turn}");
                                origin=turn;
                            }
                        }
                        long gap=Span(s.X,s.Y,s.GX,s.GY);
                        maxGap=Math.Max(maxGap,(int)Math.Ceiling(Math.Sqrt(gap)));
                        if(!s.InSight || s.Escort!=carrier || s.Status!=Standby.Ready || !s.Free ||
                           !v.Layout.Clear(prev.X,prev.Y,s.X,s.Y) ||
                           !v.Layout.Clear(prev.GX,prev.GY,s.GX,s.GY) ||
                           // Check the sweep between successive reports as the
                           // lead guard turns aside, including the return to ore.
                           RidgeFleet.Obstructs(0,0,prev.X-prev.GX,prev.Y-prev.GY,
                               s.X-s.GX,s.Y-s.GY,clearance) || gap>(long)allowance*allowance ||
                           Span(prev.X,prev.Y,s.X,s.Y)>workerStep*workerStep ||
                           Span(prev.GX,prev.GY,s.GX,s.GY)>guardStep*guardStep)
                            throw new InvalidOperationException($"CREW {label} {leg} tick={d.Tick} prev={prev} current={s} gap={Math.Sqrt(gap):F1} path={string.Join(" ",d.OrderedNorth(carrier))} guardPath={string.Join(" ",d.OrderedNorth(guard))}");
                        if(crossed<0) crossed=Crossing(s.X,s.Y);
                        if(escorted<0) escorted=Crossing(s.GX,s.GY);
                        if(outbound ? (s.X,s.Y)==ore : s.Stock>0)
                        {
                            var w=Actor(d,seat,carrier);
                            var g=Actor(d,seat,guard);
                            Require(w.Cargo==0 && d.View(seat).Stock==7 && g.EscortId==carrier &&
                                g.Standby==Standby.Ready && crossed>0 && escorted>0,label+" missing reunion or payment");
                            Console.WriteLine($"CREW {label} {leg} carrier={crossed} guard={escorted} arrived={d.Tick} maxGapMm={maxGap} finalGapMm={Math.Ceiling(Math.Sqrt(gap))} paid={s.Stock}");
                            return;
                        }
                        if(outbound ? s.Stock!=7 || s.Cargo!=0 : s.Stock!=0 || s.Cargo!=7)
                            throw new InvalidOperationException(label+" incorrect transfer in transit");
                        prev=s;
                    }
                    throw new InvalidOperationException($"CREW {label} {leg} timeout {prev} path={string.Join(" ",d.OrderedNorth(carrier))} guardPath={string.Join(" ",d.OrderedNorth(guard))}");
                }
                Trip(false);
                // Reuse the same pair at the receiving lane for a real northern
                // dispatch with no restaging.
                Order(d,seat,Maneuver.Found,carrier,(int)WorksAction.Harvest);
                Trip(true);
                Order(d,seat,Maneuver.Stop,guard);
                Require(Actor(d,seat,guard).EscortId==0,"Failed manual override");
            }
            Console.WriteLine("PASS Frontier escorts: both banks, both defended alternatives, seven paid once, real outbound dispatch, sight and clearance every tick.");
        }
    }
}
