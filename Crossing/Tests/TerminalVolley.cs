#nullable enable
using System;
using System.Linq;
using static Crossing.RidgeLayout;

namespace Crossing
{
    public static partial class DuelChecks
    {
        // RidgeSiege/RidgeTrade assumed the shorter relay-era approaches.
        // Set positions only. Public orders produce the sites and lethal events.
        internal static void TerminalVolley()
        {
            var cfg=Preset((GridField("startAlloy"),500),(GridField("Depot.ticks"),30),
                (GridField("Base.hp"),20),(GridField("Patrol.damage"),48),
                (GridField("guardVsBuilding"),100),(GridField("startingGuards"),1));
            int build=cfg.Duration(Hull.Depot);
            for(int seat=0;seat<RidgeCapacity.PairedSeats;seat++)
            foreach(int work in new[]{0,build-1,build})
            {
                var d=Match(cfg);
                int other=1-seat, builder=Own(d,seat,Hull.Worker).Id;
                var map=d.View(seat).Layout;
                if(work!=0)
                {
                    d.SetObserverFixture(builder,map.BuildAt(Yard(seat)));
                    Order(d,seat,Maneuver.Build,builder,Yard(seat),(int)Hull.Depot);
                    Advance(d,work);
                    Require(Own(d,seat,Hull.Depot).BuildTicks==build-work,"Yard work not quoted");
                }
                var home=new[]{Own(d,0,Hull.Base),Own(d,1,Hull.Base)};
                void Strike(int who)
                {
                    var h=home[1-who];
                    int a=Own(d,who,Hull.Patrol).Id;
                    d.SetObserverFixture(a,map.ExitAt(h.Pad,0));
                    Order(d,who,Maneuver.Attack,a,h.Id);
                }
                Strike(other);
                if(work==0) Strike(seat);
                int fire=d.Tick+1;
                d.Step();
                int expected=work==0 ? RidgeOutcome.Draw : work==build ? RidgeOutcome.Playing : other;
                Require(d.Winner==expected,$"Wrong last-site decision, seat {seat}, completed ticks {work}, winner {d.Winner}");
                for(int observer=0;observer<RidgeCapacity.PairedSeats;observer++)
                {
                    var v=ShelterPacket(d,observer);
                    Require(v.Tick==fire && v.Winner==expected && !v.DeadPosition &&
                        v.Events.Count(e=>e.Tick==fire && e.Target==home[seat].Id && e.Lethal)==1 &&
                        !v.Units.Any(c=>c.Id==home[seat].Id),"Missing terminal impact, stale victim or spurious draw");
                    if(work==0)
                        Require(v.Events.Count(e=>e.Tick==fire && e.Target==home[other].Id && e.Lethal)==1,
                            "A simultaneous final blow was lost");
                }
                if(work==0) CheckResult(d);
                if(work==build)
                {
                    int depot=Own(d,seat,Hull.Depot).Id;
                    Order(d,seat,Maneuver.Train,depot,(int)Hull.Worker);
                    Require(Actor(d,seat,depot).Queued==1,"Surviving producer lost its controls");
                }
                else
                {
                    if(work>0) Require(Own(d,seat,Hull.Depot).BuildTicks==1,"Foundation finished after elimination");
                    Require(!d.Apply(seat,new Directive(Maneuver.Concede)) && d.Winner==expected,
                        "A late command changed a terminal result");
                }
            }
            Console.WriteLine("PASS last volley on both banks: simultaneous draw, one tick short, completed replacement, terminal hits and command lock");
        }
    }
}
