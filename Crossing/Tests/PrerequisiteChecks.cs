#nullable enable
using System;
using System.Linq;

namespace Crossing
{
    public static partial class DuelChecks
    {
        internal static void PrerequisiteChecks()
        {
            const int seat=0;
            static bool Submit(Duel game,Directive order)
            {
                int count=game.ReportConstructions;
                bool accepted=game.Apply(seat,order);
                Require(count==game.ReportConstructions,$"{order.Action} constructed a seat report");
                return accepted;
            }
            var study=DeployedMatch(Preset((GridField("startAlloy"),1200),(GridField("startRare"),200),
                (GridField("doctrine.requiredAlloy"),0),(GridField("doctrine.requiredRare"),0)));
            int depot=RecruitmentDepot(study,seat,Own(study,seat,Hull.Worker).Id);
            void CheckStudy(int project,bool allowed)
            {
                int count=study.ReportConstructions;
                var before=ShelterPacket(study,seat);
                Require(study.ReportConstructions>count,"Missing positive report counter control");
                var site=before.Units.Single(c=>c.Id==depot);
                Require(RidgeAdvance.CanStudy(before,site,project)==allowed &&
                    Submit(study,new Directive(Maneuver.Research,depot,project))==allowed,
                    $"Study quote or acceptance changed for project {project}");
                var after=study.View(seat);
                Require(before.Stock-after.Stock==(allowed ? before.Config.ProjectAlloy(project) : 0) &&
                    before.Rare-after.Rare==(allowed ? before.Config.ProjectRare(project) : 0) &&
                    after.Research==(allowed ? project : before.Research),"Wrong study ticket or payment");
            }
            CheckStudy(RidgeAdvance.Network,false);
            CheckStudy(1,true);
            CheckStudy(2,false);
            Order(study,seat,Maneuver.CancelResearch,depot);
            CheckStudy(2,true);

            // The HQ and the clinic share the same emergency circuit.
            // Issue and cancel a paid job without advancing the clock.
            var cfg=Preset((GridField("startAlloy"),1800),(GridField("startRare"),200),
                (GridField("basePower"),2),(GridField("baseCompute"),8),(GridField("worksPower"),1),
                (GridField("clinicPower"),2),(GridField("trainPower"),2),(GridField("weatherTicks"),0));
            var d=Scenario.Open(Arena.Ridge,Side.Custodians,Side.FarShore,cfg,false,ConvoyBoard(68231),freePlacement:true);
            Require(d.Apply(0,Ready) && d.Apply(1,Ready),"Prerequisite opening");
            Order(d,seat,Maneuver.Found,0,(int)WorksAction.Commission);
            Advance(d,cfg.WorksSeat+2);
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
            Order(d,seat,Maneuver.Train,home,(int)Hull.Worker);
            CheckBay(false,false);
            int stock=d.View(seat).Stock;
            Require(!Submit(d,buy) && d.View(seat).Stock==stock,"Unpowered clinic permitted a purchase");
            Order(d,seat,Maneuver.CancelJob,home,Actor(d,seat,home).Jobs.Single().Id);
            CheckBay(true,true);
            Require(Submit(d,buy),"Refund did not restore the assembly opportunity");
            Require(!Submit(d,buy) && Actor(d,seat,host).Jobs.Length==1,
                "A second landmark passed production checks");
            Console.WriteLine("PASS study and assembly quotes, same-tick power, refusal, refund and unique ticket");
        }
    }
}
