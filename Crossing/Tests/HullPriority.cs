#nullable enable
using System;
using System.Linq;

namespace Crossing
{
    public static partial class DuelChecks
    {
        // Same 47-unit shoal as EstuaryHarvest. Staging ends at an empty
        // collector and a completed dock. All claims, launches, ferry motion,
        // stops and receipts below run through the ordinary order path.
        internal static void HullPriority()
        {
            foreach(int seat in new[]{0,1})
            {
                Race(seat,Hull.Ferry,false);
                Race(seat,Hull.Cutter,false);
            }
            Race(0,Hull.Cutter,true);
            Race(0,Hull.Ferry,false,withdraw:true);

            void Race(int seat,Hull kind,bool offshore,bool withdraw=false)
            {
                var chart=RidgeMap.Generate(615,seat==1);
                var cfg=Preset((GridField("startAlloy"),1200),(GridField("worksEnabled"),0),
                    (GridField("weatherTicks"),0),(GridField("shoalAlloy"),500),(GridField("skimmerTicks"),15));
                var d=Scenario.Open(Arena.Ridge,Side.FarShore,Side.Custodians,cfg,false,chart);
                Require(d.Apply(0,Ready) && d.Apply(1,Ready),"Mooring readiness");
                var (node,s)=HarvestLane(d,d.View(seat));
                var source=d.ResourceFixtureMap.Site(node);
                Require(chart.WetNode(node) && chart.Active(cfg,node) && chart.Coast.Navigable(source.X,source.Y) &&
                    !d.View(seat).KnownSeam(node) && !d.View(1-seat).KnownSeam(node),
                    "Berth jobs require an active navigable shoal unknown to both crews");
                int boat=d.HarvestBoat(seat,node,s);
                int dock=Own(d,seat,Hull.Dock).Id;
                int other=Own(d,seat,Hull.Worker).Id;
                int cost=kind==Hull.Ferry?90:130;
                Contact Boat()=>Actor(d,seat,boat);
                Contact Dock()=>Actor(d,seat,dock);
                double Range(int x,int y)=>Math.Sqrt((double)(x-s.Exit.X)*(x-s.Exit.X)+
                    (double)(y-s.Exit.Y)*(y-s.Exit.Y));
                string predicate=offshore ? "hull-priority/offshore-cutter" : withdraw ? "hull-priority/withdraw-ferry" :
                    $"hull-priority/seat-{seat}-{(kind==Hull.Ferry ? "ferry" : "cutter")}";
                // Ferry becomes ready with 27 m to the mouth. Cutter either
                // launches while ore is being lifted, or after a far pickup.
                int travel=kind==Hull.Ferry ? (int)((Range(source.X,source.Y)-FerryRangeMm)*Duel.Rate/Boat().Speed) :
                    offshore ? OffshoreTicks : -11;
                int ready=cfg.Duration(kind)+cfg.DeployTicks;
                int work=cfg.SkimmerTicks+travel;
                using var gameplay=Scenario.TimedGameplay(d,predicate);
                if(ready>=work) Order(d,seat,Maneuver.Train,dock,(int)kind);
                else Order(d,seat,Maneuver.Gather,boat,node);
                Advance(d,Math.Abs(ready-work));
                if(ready>=work) Order(d,seat,Maneuver.Gather,boat,node);
                else Order(d,seat,Maneuver.Train,dock,(int)kind);
                Advance(d,Math.Min(ready,work));
                var current=Boat();
                Require(d.View(seat).Stock==1200-cost && d.View(seat).Delivered==0,"Premature receipt or extra fee");
                if(kind==Hull.Ferry)
                {
                    var q=Dock();
                    Require(Range(current.X,current.Y) is >26500 and <27500 && current.Cargo==40 &&
                        (current.TargetX,current.TargetY)==s.Berth && q.State==Work.Blocked && q.QueueTicks==0 &&
                        q.Jobs.Single().Kind==kind && d.View(seat).Units.All(c=>c.Kind!=kind),
                        "An outbound ferry cut across a near two-leg return, or lost its reservation");
                    if(withdraw)
                    {
                        // Same loaded hull and position, now without a claim.
                        // A player stop must release the paid launch immediately.
                        Order(d,seat,Maneuver.Stop,boat);
                        d.Step();
                        Require(At(Boat(),(current.X,current.Y)) && Boat().Cargo==40 &&
                            At(Own(d,seat,kind),s.Berth) && Dock().Queued==0 && d.View(seat).Delivered==0,
                            "Released skimmer claim still blocked launch or lost the stopped load");
                        // Reacquire sight before asking for repeat trips. Out of
                        // sight a stopped load can only request its own delivery.
                        March(d,seat,boat,(source.X,source.Y));
                        Until(d,HarvestTripSeconds*Duel.Rate,()=>
                        {
                            var p=d.CrewStepSample(boat,other);
                            Require(p.Free,"Ship overlap after stop");
                            return (p.X,p.Y)==(source.X,source.Y);
                        },"Stopped skimmer could not return to its shoal");
                        Require(Boat().Cargo==40 && d.View(seat).Delivered==0,"Stopped load paid away from the berth");
                        Order(d,seat,Maneuver.Gather,boat,node);
                    }
                }
                else
                {
                    var child=Own(d,seat,kind);
                    var target=(child.TargetX,child.TargetY);
                    Require(At(child,s.Berth) && Dock().Queued==0 && Math.Abs(s.Across(child.TargetX,child.TargetY))>1 &&
                        (offshore ? current.Cargo==40 && Range(current.X,current.Y)>OffshoreRangeMm :
                            current.Cargo==0 && current.WorkTicks==11),"Clear launch or lateral turn missing");
                    if(!offshore)
                    {
                        Advance(d,11);
                        var cutter=Actor(d,seat,child.Id);
                        Require(!At(cutter,s.Berth) && cutter.State==Work.Move &&
                            At(Boat(),(source.X,source.Y)) && Boat().Cargo==40 && Boat().Standby==Standby.Stalled,
                            "Workboat ignored another vessel still moving down the slip");
                        Order(d,seat,Maneuver.Stop,child.Id);
                        Advance(d,2*Duel.Rate);
                        Require(At(Actor(d,seat,child.Id),(cutter.X,cutter.Y)) && At(Boat(),(source.X,source.Y)) &&
                            Boat().Cargo==40 && d.View(seat).Delivered==0,"Stopped cutter or held cargo moved");
                        Order(d,seat,Maneuver.Stop,boat);
                        March(d,seat,child.Id,target);
                        Advance(d,18*Duel.Rate);
                        Require(At(Actor(d,seat,child.Id),target) && At(Boat(),(source.X,source.Y)) &&
                            Boat().Cargo==40 && d.View(seat).Delivered==0,"Stop lost priority after berth release");
                        Order(d,seat,Maneuver.Gather,boat,node);
                    }
                }
                // Read completed displacements independently of the planner.
                void Receipt(int load,int sum)
                {
                    Until(d,HarvestTripSeconds*Duel.Rate,()=>
                    {
                        var sample=d.CrewStepSample(boat,other);
                        Require(sample.Free,"Ship overlap at the dock");
                        if(sample.Cargo==0 && sample.Stock==1200-cost+sum) return true;
                        Require((sample.Cargo==0 || sample.Cargo==load) && sample.Stock==1200-cost+sum-load,
                            "Partial delivery, extra charge or discarded cargo");
                        return false;
                    },"No workboat handoff after launch");
                    Require(At(Boat(),s.Berth) && d.View(seat).Delivered==sum,"Settlement outside berth");
                }
                Receipt(40,40);
                Receipt(7,47);
                Advance(d,30*Duel.Rate);
                var end=d.View(seat);
                Require(end.Units.Count(c=>c.Seat==seat && c.Kind==kind)==1 && Dock().Queued==0 &&
                    end.Stock==1200-cost+47 && end.Delivered==47 && Boat().Cargo==0,"Launch or payment repeated");
                Scenario.ObserveOutcome(predicate,
                    new { Seat=seat, chart.SurveyStamp, MapSpan=chart.Span, d.Tick, Kind=kind.ToString(), Offshore=offshore,
                         Withdraw=withdraw, end.Stock, end.Delivered, Cargo=Boat().Cargo }, casePrefix: "ESTUARY.");
                Console.WriteLine($"PASS berth traffic seat {seat}, {kind} with pickup offset {travel}, withdrawn={withdraw}, one paid launch and 40+7");
            }
        }
    }
}
