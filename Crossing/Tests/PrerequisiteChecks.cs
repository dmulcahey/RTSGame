#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Crossing
{
    public static partial class DuelChecks
    {
        internal static void PrerequisiteChecks() => Checks.RunFamilies("RULE_PREREQUISITES");

        internal static IEnumerable<Checks.Family> PrerequisiteFamilies() => new[]
        {
            Checks.Family.Probe(StudyAdmission,"StudyQuote"),
            Checks.Family.Probe(AssemblyPower,"AssemblyBay"),
        };

        private const int AssemblySeed=68231;
        internal sealed record PrerequisiteStudyInputs(int Depot);
        internal sealed record PrerequisiteAssemblyInputs(int Host,int Home);

        private static RidgeConfig StudyPrerequisiteRules() =>
            Preset((GridField("startAlloy"),1200),(GridField("startRare"),200),
                (GridField("doctrine.requiredAlloy"),0),(GridField("doctrine.requiredRare"),0));

        private static RidgeConfig AssemblyPrerequisiteRules() =>
            Preset((GridField("startAlloy"),1800),(GridField("startRare"),200),
                (GridField("basePower"),2),(GridField("baseCompute"),8),(GridField("worksPower"),1),
                (GridField("clinicPower"),2),(GridField("trainPower"),2),(GridField("weatherTicks"),0));

        private static bool AtPrerequisiteOpening(Duel game,Side first,RidgeConfig rules,int seed,int tick) =>
            game.Map==Arena.Ridge && game.Tick==tick && game.SourceSeed==seed && !game.Solo && !game.Paused &&
            game.StagedSource && game.AllActiveSeatsReady && game.Winner==RidgeOutcome.Playing &&
            game.ActiveMask==game.Participants.All && game.Config.Equals(rules) &&
            game.Participants.SameAs(RidgeRoster.Pair(first,RidgeSeats.OtherFaction(first),false));

        private static void VerifyPrerequisiteReadiness(RecordedMatch cut,int seed,int count,int tick)
        {
            if(cut.StartTick!=0 || cut.EndTick!=tick || !cut.Staged || cut.Seed!=seed || cut.InputCount!=count ||
                cut.SnapshotEvery!=MatchRecording.DefaultSnapshotEvery ||
                cut.FingerprintEvery!=MatchRecording.DefaultFingerprintEvery)
                throw new InvalidDataException("Changed prerequisite history boundary.");
            for(int seat=0;seat<RidgeCapacity.PairedSeats;seat++)
            {
                var ready=cut.Input(seat);
                if(ready.Tick!=0 || ready.Seat!=seat || ready.Origin!=InputOrigin.Player ||
                    !ready.Accepted || !ready.Order.Same(Ready))
                    throw new InvalidDataException("Missing original prerequisite readiness.");
            }
        }

        private static void VerifyPrerequisiteStaging(RecordedMatch cut,int index,int tick)
        {
            var fixture=cut.Input(index);
            if(fixture.Tick!=tick || fixture.Seat!=-1 || fixture.Origin!=InputOrigin.Fixture || !fixture.Accepted)
                throw new InvalidDataException("Missing original prerequisite fixture edit.");
        }

        private static bool SubmitPrerequisite(Duel game,int seat,Directive order)
        {
            int count=game.ReportConstructions;
            bool accepted=game.Apply(seat,order);
            Require(count==game.ReportConstructions,$"{order.Action} constructed a seat report");
            return accepted;
        }

        internal static (Duel Game,PrerequisiteStudyInputs Inputs) AuthorPrerequisiteStudy()
        {
            const int seat=0;
            var rules=StudyPrerequisiteRules();
            // Quotes depend on the occupied lots. Bind private deposit
            // positions as well as the public survey for each comparison.
            var survey=Scenario.Situation.Proposals(RidgeMap.Reference);
            var study=new Duel(Arena.Ridge,Side.FarShore,Side.Custodians,rules,survey:survey);
            Scenario.Record(study,MatchRecording.DefaultSnapshotEvery,MatchRecording.DefaultFingerprintEvery);
            Require(study.Apply(0,Ready) && study.Apply(1,Ready) && study.AllActiveSeatsReady,"Deployment readiness");
            int depot=RecruitmentDepot(study,seat,Own(study,seat,Hull.Worker).Id);
            return (study,new PrerequisiteStudyInputs(depot));
        }

        internal static bool AtPrerequisiteStudyCut(Duel game,PrerequisiteStudyInputs inputs)
        {
            var rules=StudyPrerequisiteRules();
            if(!AtPrerequisiteOpening(game,Side.FarShore,rules,seed:0,tick:0)) return false;
            var view=game.View(0);
            return view.Stock==rules.StartAlloy && view.Rare==rules.StartRare && view.Doctrine==0 &&
                view.Research==0 && view.ResearchSite==-1 &&
                view.ReportedContact(inputs.Depot) is {Seat:0,Kind:Hull.Depot,BuildTicks:0,Lab:{Id:0}};
        }

        internal static void VerifyPrerequisiteStudyHistory(Duel game,RecordedMatch cut)
        {
            VerifyPrerequisiteReadiness(cut,seed:0,count:RidgeCapacity.PairedSeats+1,tick:game.Tick);
            VerifyPrerequisiteStaging(cut,RidgeCapacity.PairedSeats,game.Tick);
        }

        private static void StudyAdmission()
        {
            const int seat=0;
            var (study,inputs)=Scenario.Situation.Load<PrerequisiteStudyInputs>("prerequisite-study-quote");
            int depot=inputs.Depot;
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
            Require(opening.Own==Side.FarShore && opening.Doctrine==0 &&
                RidgeAdvance.Need(opening,opening.Units.Single(c=>c.Id==depot),3)=="Choose a doctrine",
                "An unfitted Far Shore depot omitted the doctrine requirement");
            CheckStudy(3,false);
            CheckStudy(1,true);
            CheckStudy(2,false);
            Order(study,seat,Maneuver.CancelResearch,depot);
            var refunded=study.View(seat);
            Require(refunded.Tick==opening.Tick && refunded.Stock==opening.Stock && refunded.Rare==opening.Rare &&
                refunded.Research==0 && refunded.ResearchSite==-1 && refunded.Units.Single(c=>c.Id==depot).Lab.Id==0,
                "Cancel did not refund and release the original study");
            CheckStudy(2,true);
            Console.WriteLine("PASS study quote, refusal, payment, refund and report construction controls");
        }

        internal static (Duel Game,PrerequisiteAssemblyInputs Inputs) AuthorPrerequisiteAssembly()
        {
            const int seat=0;
            var cfg=AssemblyPrerequisiteRules();
            var survey=Scenario.Situation.Proposals(ConvoyBoard(AssemblySeed));
            var d=new Duel(Arena.Ridge,Side.Custodians,Side.FarShore,cfg,false,survey,freePlacement:true);
            Scenario.Record(d,MatchRecording.DefaultSnapshotEvery,MatchRecording.DefaultFingerprintEvery);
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
            return (d,new PrerequisiteAssemblyInputs(host,home));
        }

        internal static bool AtPrerequisiteAssemblyCut(Duel game,PrerequisiteAssemblyInputs inputs)
        {
            var rules=AssemblyPrerequisiteRules();
            if(!AtPrerequisiteOpening(game,Side.Custodians,rules,AssemblySeed,rules.WorksSeat+3)) return false;
            var view=game.View(0);
            return view.HomeWorks.Online && view.Doctrine==1 &&
                view.ReportedContact(inputs.Home) is {Seat:0,Kind:Hull.Base,BuildTicks:0,Jobs:{Length:0}} &&
                view.ReportedContact(inputs.Host) is {Seat:0,Kind:Hull.Substation,BuildTicks:0,Jobs:{Length:0}} &&
                view.Units.Count(c=>c.Seat==0 && c.Kind==Hull.Clinic && c.BuildTicks==0 && c.GridHeld==0)==1;
        }

        internal static void VerifyPrerequisiteAssemblyHistory(Duel game,RecordedMatch cut)
        {
            int ready=RidgeCapacity.PairedSeats;
            VerifyPrerequisiteReadiness(cut,AssemblySeed,ready+2,game.Tick);
            var commission=cut.Input(ready);
            if(commission.Tick!=0 || commission.Seat!=0 || commission.Origin!=InputOrigin.Player ||
                !commission.Accepted || !commission.Order.Same(new Directive(Maneuver.Found,0,(int)WorksAction.Commission)))
                throw new InvalidDataException("Missing original civic commission.");
            VerifyPrerequisiteStaging(cut,ready+1,game.Tick-1);
        }

        private static void AssemblyPower()
        {
            const int seat=0;
            const Hull kind=Hull.Procession;
            // The HQ and the clinic share the same emergency circuit.
            // Issue and cancel a paid job without advancing the clock.
            var (d,inputs)=Scenario.Situation.Load<PrerequisiteAssemblyInputs>("prerequisite-assembly-bay");
            int host=inputs.Host,home=inputs.Home;
            var cfg=d.Config;
            void CheckSetup(RidgeConfig rules,bool procession,bool mover)
            {
                string exclusions=RidgeAdvance.SetupExclusions(rules,paired:true);
                Require(exclusions.Contains("Procession",StringComparison.Ordinal)==!procession &&
                    exclusions.Contains("House mover",StringComparison.Ordinal)==!mover,
                    $"Wrong setup forecast for {rules.SiteLimit} sites: {exclusions}");
            }
            CheckSetup(CapacityRules(("siteLimit",2)),false,false);
            CheckSetup(CapacityRules(("siteLimit",3)),false,false);
            var cap=CapacityRules(("siteLimit",4),("Substation.limit",2),("Crane.limit",1));
            CheckSetup(cap,true,false);
            CheckSetup(CapacityRules(("siteLimit",4),("Substation.limit",1),("Crane.limit",2)),false,true);
            Require(cap.TrySet(GridField("Crane.limit"),0,out var shared) && shared.BuildingLimit(Hull.Crane)==4,
                "Removing the crane cap did not restore its use of the shared site pool");
            CheckSetup(shared,true,true);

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
                    reason==(allowed ? "" : "Power a clinic first.") && (bay!=0)==allowed &&
                    (RidgeDesigns.Eligible(report,builder,kind)=="")==allowed,
                    $"Assembly quote mismatch at tick {tick}, power {powered}, reason {reason}");
            }
            CheckBay(true,true);
            var opening=d.View(seat);
            Require(opening.Own==Side.Custodians && opening.Doctrine==1 &&
                opening.Units.Count(c=>c.Seat==seat && c.Kind==Hull.Substation && c.BuildTicks==0)==2 &&
                RidgeDesigns.Need(opening,Hull.Mover)=="Choose a design from your faction." &&
                RidgeDesigns.Need(d.View(1),kind)=="Choose a design from your faction.",
                "The completed Procession sites or opposite-faction refusals changed");
            Require(RidgeFabrication.Product(Hull.Substation)==Hull.Procession &&
                RidgeFabrication.Product(Hull.Crane)==Hull.Mover && RidgeFabrication.Product(Hull.Base)==default &&
                RidgeDesigns.Landmark(Hull.Procession) && RidgeDesigns.Landmark(Hull.Mover) &&
                !RidgeDesigns.Landmark(Hull.Substation) && !RidgeDesigns.Landmark(Hull.Crane) &&
                cfg.CanTrain(Hull.Substation,Hull.Procession) && cfg.CanTrain(Hull.Crane,Hull.Mover) &&
                !cfg.CanTrain(Hull.Substation,Hull.Mover) && !cfg.CanTrain(Hull.Crane,Hull.Procession),
                "Landmark membership or producer compatibility changed");
            Require(RidgeDesigns.Prerequisite(opening,opening.Units.Single(c=>c.Id==home),kind)=="Choose a compatible producer." &&
                !SubmitPrerequisite(d,seat,new Directive(Maneuver.Train,home,(int)kind)) && d.View(seat).Stock==opening.Stock,
                "An incompatible producer allowed or charged for an assembly");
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
            Console.WriteLine("PASS assembly quote, same-tick power, refusal, refund and unique ticket");
        }
    }
}
