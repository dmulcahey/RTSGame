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
        public static void CrewThrough() => CrewThrough(false);

        public static void CrewThrough(bool wilds)
        {
            foreach (int seat in new[]{0,1})
            foreach (int gate in new[]{0,1})
            {
                var m=RidgeMap.Generate(68231,seat==1).WithFrontier(true,true);
                if(wilds) m=m.WithWilds();
                var cfg=Preset((GridField("worksSeat"),30),(GridField("startAlloy"),0));
                var d=Scenario.Open(Arena.Ridge,seat==0?Side.FarShore:Side.Custodians,Side.FarShore,cfg,false,m, freePlacement:false);
                Require(d.Apply(0,Ready)&&d.Apply(1,Ready),"Ready");
                Order(d,seat,Maneuver.Found,0,1);
                Advance(d,30);
                var ore=d.View(seat).HomeWorks.Ore(m,seat);
                var eyes=d.View(seat).Units.Where(c=>c.Seat==seat&&c.Kind==Hull.Patrol).ToArray();
                var guns=d.View(1-seat).Units.Where(c=>c.Seat!=seat&&c.Kind==Hull.Patrol).ToArray();
                int middle=(RidgeMap.ShelfEntry+RidgeMap.OldNorth)/2, guard=eyes[2].Id;
                int carrier=d.SpanFixture(seat,Hull.Worker,0,0,0,true);
                d.StageReach(carrier,ore);
                d.StageReach(guard,(ore.X,ore.Y-2500));
                for(int i=0;i<2;i++)
                {
                    d.StageReach(guns[i].Id,m.SurveyPoint(seat,m.GateRadius(i),middle));
                    d.StageReach(eyes[i].Id,m.SurveyPoint(seat,m.GateRadius(i),middle+12000));
                }
                Order(d,seat,Maneuver.Escort,guard,carrier);
                Order(d,seat,Maneuver.Gather,carrier,HomeNode(d.View(seat).HomePad));
                Advance(d,Duel.Rate/2);
                var held=Actor(d,seat,carrier);
                Require(held.RouteHeld && held.Cargo==7 && At(held,ore) && Actor(d,seat,guard).EscortId==carrier,"Escort during hold");
                // Remove exactly one threat. No repositioning of either traveller.
                d.StageReach(guns[gate].Id,(guns[gate].X,guns[gate].Y));
                string label=$"{m.Code} seat={seat} gate={gate}";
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
                    string leg=outbound ? "to ore" : "to receiver";
                    int Crossing(int x,int y)
                    {
                        if(outbound ? y>SouthY-middle : y<SouthY-middle) return -1;
                        Require(Math.Abs(Math.Abs(x-OriginX)-m.GateRadius(gate))<=RidgeMap.GateHalf,label+" wrong crossing");
                        return d.Tick;
                    }
                    var prev=d.CrewStepSample(carrier,guard);
                    while(d.Tick-t0<budget && d.Winner<0)
                    {
                        d.Step();
                        var s=d.CrewStepSample(carrier,guard);
                        long gap=Span(s.X,s.Y,s.GX,s.GY);
                        maxGap=Math.Max(maxGap,(int)Math.Ceiling(Math.Sqrt(gap)));
                        if(!s.InSight || s.Escort!=carrier || s.Status!=Standby.Ready || !s.Free ||
                           gap<1700L*1700 || gap>(long)allowance*allowance ||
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
                // dispatch, with the other gate still covered and no restaging.
                Order(d,seat,Maneuver.Found,carrier,6);
                Trip(true);
                Order(d,seat,Maneuver.Stop,guard);
                Require(Actor(d,seat,guard).EscortId==0,"Failed manual override");
            }
            Console.WriteLine($"PASS {(wilds?"Wilds":"Frontier")} escorts: both banks, both defended alternatives, seven paid once, real outbound dispatch, sight and clearance every tick.");
        }
    }
}
