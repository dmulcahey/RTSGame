#nullable enable
using System;
using System.Linq;

namespace Crossing
{
    public static partial class DuelChecks
    {
        // Set positions only. Public orders produce the sites and lethal
        // events. Measure travel in the draw control, then launch early
        // enough to retain the one-tick construction boundary on impact.
        internal static void TerminalVolley()
        {
            var cfg=Preset((GridField("startAlloy"),500),(GridField("Depot.ticks"),30),
                (GridField("Base.hp"),20),(GridField("Patrol.damage"),48),
                (GridField("guardVsBuilding"),100),(GridField("startingGuards"),1));
            int build=cfg.Duration(Hull.Depot);
            var travel=new int[RidgeCapacity.PairedSeats];
            for(int seat=0;seat<RidgeCapacity.PairedSeats;seat++)
            foreach(int work in new[]{0,build-1,build})
            {
                var d=Scenario.Open(Arena.Ridge,Side.FarShore,Side.Custodians,cfg);
                Require(d.Apply(0,Ready) && d.Apply(1,Ready) && d.BothReady,"Terminal volley readiness");
                int other=1-seat;
                if(work!=0)
                {
                    int builder=Own(d,seat,Hull.Worker).Id;
                    var lot=LotPoint(d,seat,builder,Hull.Depot,seat==0?1:-1);
                    var view=d.View(seat);
                    var depot=RidgeSiting.Site(view.Layout,0,seat,Hull.Depot,lot.X,lot.Y,bank:view.BankOf(seat));
                    d.StageReach(builder,depot.WorkFrontage(view.Layout).First(p=>d.OpenForStage(builder,p.X,p.Y)));
                    Order(d,seat,Maneuver.PlaceDepot,builder,lot.X,lot.Y);
                    int lead=work-travel[seat];
                    Require(lead>=0 && travel[seat]>0,"No lead time for the terminal round");
                    Advance(d,lead);
                    Require(Own(d,seat,Hull.Depot).BuildTicks==build-lead,"Yard work not quoted");
                }
                var home=new[]{Own(d,0,Hull.Base),Own(d,1,Hull.Base)};
                void Strike(int who)
                {
                    var h=home[1-who];
                    int a=Own(d,who,Hull.Patrol).Id;
                    // Find a clear face on each bank at the same projectile stride.
                    var site=new RidgeSite(h);
                    var map=d.View(who).Layout;
                    var stand=Enumerable.Range(0,RidgeSite.ExitCount)
                        .Select(i=>site.ExitAt(i,d.GuardSpeedMmPerSecond/Duel.Rate))
                        .First(p=>
                        {
                            var face=site.Nearest(p.X,p.Y);
                            return d.OpenForStage(a,p.X,p.Y) && map.FireLine(p.X,p.Y,face.X,face.Y);
                        });
                    Require(!site.Contains(stand.X,stand.Y) && !map.Blocked(stand.X,stand.Y),
                        "Last-site firing stand obstructed");
                    d.StageReach(a,stand);
                    Order(d,who,Maneuver.Attack,a,h.Id);
                }
                Strike(other);
                if(work==0) Strike(seat);
                int launch=d.Tick+1;
                d.Step();
                Require(d.Winner==RidgeOutcome.Playing && d.View(other).Events.Any(e=>
                    e.Tick==launch && e.Phase==RidgeEventPhase.Launch && e.Source==Own(d,other,Hull.Patrol).Id),
                    "Last-site decision preceded the in-flight strike");
                Until(d,RidgeFlightPath.LongestLife,()=>d.View(seat).Events.Any(e=>
                    e.Phase==RidgeEventPhase.Impact && e.Lethal && e.Target==home[seat].Id),
                    "Last-site strike did not arrive");
                int fire=d.Tick;
                if(work==0) travel[seat]=fire-launch;
                Require(fire>launch && fire-launch==travel[seat] && (work==0 || fire==work+1),
                    "Terminal volley missed the construction boundary");
                int expected=work==0 ? RidgeOutcome.Draw : work==build ? RidgeOutcome.Playing : other;
                Require(d.Winner==expected,$"Wrong last-site decision, seat {seat}, completed ticks {work}, winner {d.Winner}");
                for(int observer=0;observer<RidgeCapacity.PairedSeats;observer++)
                {
                    var v=ShelterPacket(d,observer);
                    Require(v.Tick==fire && v.Winner==expected && !v.DeadPosition &&
                        v.Events.Count(e=>e.Tick==fire && e.Phase==RidgeEventPhase.Impact && e.Target==home[seat].Id && e.Lethal)==1 &&
                        !v.Units.Any(c=>c.Id==home[seat].Id),"Missing terminal impact, stale victim or spurious draw");
                    if(work==0)
                        Require(v.Events.Count(e=>e.Tick==fire && e.Phase==RidgeEventPhase.Impact && e.Target==home[other].Id && e.Lethal)==1,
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
