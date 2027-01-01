#nullable enable
using System;
using System.Linq;

namespace Crossing
{
    public static partial class DuelChecks
    {
        // Call at the casualty branch of RidgeStandardChecks.Progression,
        // after the real workers have met both delivery thresholds.
        private static object RebuildStudy(Duel d,int seat,(int X,int Y) lot,int builder,int old,int branch)
        {
            var c=d.Config;
            var first=d.View(seat);
            int hq=Own(d,seat,Hull.Base).Id;
            Order(d,seat,Maneuver.PlaceDepot,builder,lot.X,lot.Y);
            Until(d,4*c.Duration(Hull.Depot),()=>d.View(seat).Units.Any(u=>u.Kind==Hull.Depot &&
                u.Seat==seat && At(u,lot) && u.BuildTicks==0),"lost site could not be rebuilt");
            var lab=Own(d,seat,Hull.Depot);
            Require(lab.Id!=old && d.View(seat).Stock==first.Stock-c.Price(Hull.Depot),
                "old laboratory reused or charged twice");
            bool staleStudyAccepted=d.Apply(seat,new Directive(Maneuver.Research,old,branch));
            Require(!staleStudyAccepted,"old laboratory reused or charged twice");
            Order(d,seat,Maneuver.Research,lab.Id,branch);
            Order(d,seat,Maneuver.Train,hq,(int)Hull.Worker);
            bool staleCancelAccepted=d.Apply(seat,new Directive(Maneuver.CancelResearch,old));
            Require(!staleCancelAccepted &&
                d.View(seat).ResearchTicks==c.ProjectTicks(branch),"destroyed site retained control or progress");
            int alloy=first.Stock-c.Price(Hull.Depot)-c.Price(Hull.Worker)-c.ProjectAlloy(branch);
            int rare=first.Rare-c.RareCost(Hull.Depot)-c.RareCost(Hull.Worker)-c.ProjectRare(branch);
            // At default compute capacity, restoring the depot gives enough
            // power for both jobs but compute for just one. Let production go first.
            d.Step();
            Require(Actor(d,seat,hq).QueueTicks==c.Duration(Hull.Worker)-1 &&
                d.View(seat).ResearchTicks==c.ProjectTicks(branch),"lost exclusive project or changed paid order");
            Order(d,seat,Maneuver.Grid,0,RidgeGrid.Research);
            Advance(d,c.ProjectTicks(branch));
            var v=d.View(seat);
            Require(v.Research==0 && v.Doctrine==branch && v.Stock==alloy && v.Rare==rare &&
                Actor(d,seat,hq).QueueTicks==c.Duration(Hull.Worker)-1 &&
                d.View(1-seat).Doctrine==0 && !d.Apply(seat,new Directive(Maneuver.Research,lab.Id,3-branch)),
                "priority, payment, branch or privacy changed on reconstruction");
            Advance(d,c.Duration(Hull.Worker));
            var final=d.View(seat);
            int workers=final.Units.Count(u=>u.Seat==seat && u.Kind==Hull.Worker);
            int workersBefore=first.Units.Count(u=>u.Seat==seat && u.Kind==Hull.Worker);
            Require(Actor(d,seat,hq).Queued==0 && final.Stock==alloy && workers==workersBefore+1,
                "training did not resume once");
            Console.WriteLine($"PASS seat {seat}: rebuilt lab {old} to {lab.Id}, rejected stale commands, resumed parallel work at quoted price");
            return new
            {
                Seat=seat, Branch=branch, OldLab=old, NewLab=lab.Id,
                StaleStudyAccepted=staleStudyAccepted, StaleCancelAccepted=staleCancelAccepted,
                v.Doctrine, final.Stock, ExpectedStock=alloy, v.Rare, ExpectedRare=rare,
                Workers=workers, WorkersBefore=workersBefore
            };
        }
    }
}
