#nullable enable
using System;
using System.Linq;

namespace Crossing
{
    public static partial class DuelChecks
    {
        internal static void PrerequisiteChecks()
        {
            StudyAdmission();
            AssemblyPower();
            Console.WriteLine("PASS study and assembly quotes, same-tick power, refusal, refund and unique ticket");
        }

        private static bool SubmitPrerequisite(Duel game,int seat,Directive order)
        {
            int count=game.ReportConstructions;
            bool accepted=game.Apply(seat,order);
            Require(count==game.ReportConstructions,$"{order.Action} constructed a seat report");
            return accepted;
        }

        private static void StudyAdmission()
        {
            const int seat=0;
            var study=DeployedMatch(Preset((GridField("startAlloy"),1200),(GridField("startRare"),200),
                (GridField("doctrine.requiredAlloy"),0),(GridField("doctrine.requiredRare"),0)));
            int depot=RecruitmentDepot(study,seat,Own(study,seat,Hull.Worker).Id);
            var opening=study.View(seat);
            void CheckStudy(int project,bool allowed)
            {
                int count=study.ReportConstructions;
                var before=ShelterPacket(study,seat);
                Require(study.ReportConstructions>count,"Missing positive report counter control");
                var site=before.Units.Single(c=>c.Id==depot);
                Require(RidgeAdvance.CanStudy(before,site,project)==allowed &&
                    SubmitPrerequisite(study,seat,new Directive(Maneuver.Research,depot,project))==allowed,
                    $"Study quote or acceptance changed for project {project}");
                var after=study.View(seat);
                Require(before.Stock-after.Stock==(allowed ? before.Config.ProjectAlloy(project) : 0) &&
                    before.Rare-after.Rare==(allowed ? before.Config.ProjectRare(project) : 0) &&
                    after.Research==(allowed ? project : before.Research),"Wrong study ticket or payment");
                var lab=after.Units.Single(c=>c.Id==depot).Lab;
                Require(after.Tick==opening.Tick && (allowed
                    ? after.ResearchSite==depot && lab.Id==project && lab.Total==before.Config.ProjectTicks(project) &&
                        lab.Left==lab.Total && lab.Paid==before.Config.ProjectAlloy(project) &&
                        lab.PaidRare==before.Config.ProjectRare(project)
                    : lab.Equals(site.Lab) && after.ResearchSite==before.ResearchSite),"Study reservation changed the wrong state");
            }
            CheckStudy(RidgeAdvance.Network,false);
            CheckStudy(1,true);
            CheckStudy(2,false);
            Order(study,seat,Maneuver.CancelResearch,depot);
            var refunded=study.View(seat);
            Require(refunded.Tick==opening.Tick && refunded.Stock==opening.Stock && refunded.Rare==opening.Rare &&
                refunded.Research==0 && refunded.ResearchSite==-1 && refunded.Units.Single(c=>c.Id==depot).Lab.Id==0,
                "Cancel did not refund and release the original study");
            CheckStudy(2,true);
        }

        private static void AssemblyPower()
        {
            const int seat=0;
            // The HQ and the clinic share the same emergency circuit.
            // Issue and cancel a paid job without advancing the clock.
            var cfg=Preset((GridField("startAlloy"),1800),(GridField("startRare"),200),
                (GridField("basePower"),2),(GridField("baseCompute"),8),(GridField("worksPower"),1),
                (GridField("clinicPower"),2),(GridField("trainPower"),2),(GridField("weatherTicks"),0));
            var d=Scenario.Open(Arena.Ridge,Side.Custodians,Side.FarShore,cfg,false,ConvoyBoard(68231),freePlacement:true);
            Require(d.Apply(0,Ready) && d.Apply(1,Ready) && d.AllActiveSeatsReady,"Prerequisite opening");
            Order(d,seat,Maneuver.Found,0,(int)WorksAction.Commission);
            Advance(d,cfg.WorksSeat+2);
            Require(d.View(seat).HomeWorks.Online,"The industrial circuit was not commissioned");
            const Hull kind=Hull.Procession;
            // Only the paid ticket is exercised. Use the assembly lot a
            // real Procession can occupy without reserving a separate rally lane.
            int host=d.StageConvoy(seat,kind,producer=>RidgeFabrication.Lot(producer,1));
            int home=Own(d,seat,Hull.Base).Id;
            d.Step();
            int tick=d.Tick;
            var buy=new Directive(Maneuver.Train,host,(int)kind);
            void CheckBay(bool powered,bool allowed)
            {
                var report=ShelterPacket(d,seat);
                var builder=report.Units.Single(c=>c.Id==host);
                var clinic=report.Units.Single(c=>c.Seat==seat && c.Kind==Hull.Clinic);
                int count=d.ReportConstructions;
                var query=new RuleQuery(d,seat);
                var reason=RidgeDesigns.Prerequisite(query,query.Contact(host)!,kind,out byte bay);
                Require(count==d.ReportConstructions && report.Tick==tick && (clinic.GridHeld==0)==powered &&
                    reason==RidgeDesigns.Prerequisite(report,builder,kind) &&
                    (reason=="")==allowed && (bay!=0)==allowed &&
                    (RidgeDesigns.Eligible(report,builder,kind)=="")==allowed,
                    $"Assembly quote mismatch at tick {tick}, power {powered}, reason {reason}");
            }
            CheckBay(true,true);
            var opening=d.View(seat);
            Order(d,seat,Maneuver.Train,home,(int)Hull.Worker);
            var worker=Actor(d,seat,home).Jobs.Single();
            var held=d.View(seat);
            Require(worker.Kind==Hull.Worker && worker.Alloy==cfg.Price(Hull.Worker) && worker.Rare==cfg.RareCost(Hull.Worker) &&
                held.Stock==opening.Stock-worker.Alloy && held.Rare==opening.Rare-worker.Rare,
                "The same-tick worker order did not reserve its quoted payment");
            CheckBay(false,false);
            Require(!SubmitPrerequisite(d,seat,buy),"Unpowered clinic permitted a purchase");
            var denied=d.View(seat);
            Require(denied.Stock==held.Stock && denied.Rare==held.Rare && Actor(d,seat,host).Jobs.Length==0,
                "A refused Procession order changed payment or jobs");
            Order(d,seat,Maneuver.CancelJob,home,worker.Id);
            CheckBay(true,true);
            var refunded=d.View(seat);
            Require(refunded.Stock==opening.Stock && refunded.Rare==opening.Rare && Actor(d,seat,home).Jobs.Length==0,
                "Cancelling the worker did not release its full reservation");
            Require(SubmitPrerequisite(d,seat,buy),"Refund did not restore the assembly opportunity");
            var accepted=Actor(d,seat,host).Jobs.Single();
            Require(accepted.Kind==kind && accepted.Alloy==cfg.Price(kind) && accepted.Rare==cfg.RareCost(kind),
                "The assembly did not retain its quoted ticket");
            Require(!SubmitPrerequisite(d,seat,buy) && Actor(d,seat,host).Jobs.Single().Equals(accepted),
                "A second landmark passed production checks or changed the original ticket");
            var final=d.View(seat);
            Require(final.Tick==tick && final.Stock==refunded.Stock-accepted.Alloy && final.Rare==refunded.Rare-accepted.Rare,
                "Same-tick assembly debited more than one ticket or advanced time");
        }
    }
}
