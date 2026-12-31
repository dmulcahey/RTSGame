#nullable enable
using System;
using System.Linq;

namespace Crossing
{
    // Generated from complete frozen call-domain partitions; original
    // aggregate methods remain unchanged and continue to own their logic.
    public static partial class DuelChecks
    {
        private static readonly (Action Parent, Checks.Family[] Leaves)[] CompilerPartitions = {
            ((Action)GuardScreen, Checks.FromProbe(GuardScreen, new[] {
                Checks.Family.Probe(() => RunScreen(0, FirePolicy.Hold), "DuelChecks.GuardScreen.RunScreen.0.Hold"),
                Checks.Family.Probe(() => RunScreen(0, FirePolicy.ArmedOnly), "DuelChecks.GuardScreen.RunScreen.0.ArmedOnly"),
                Checks.Family.Probe(() => CounterVolley(0), "DuelChecks.GuardScreen.CounterVolley.0"),
                Checks.Family.Probe(() => DepotRaid(0), "DuelChecks.GuardScreen.DepotRaid.0"),
                Checks.Family.Probe(() => RunScreen(1, FirePolicy.Hold), "DuelChecks.GuardScreen.RunScreen.1.Hold"),
                Checks.Family.Probe(() => RunScreen(1, FirePolicy.ArmedOnly), "DuelChecks.GuardScreen.RunScreen.1.ArmedOnly"),
                Checks.Family.Probe(() => CounterVolley(1), "DuelChecks.GuardScreen.CounterVolley.1"),
                Checks.Family.Probe(() => DepotRaid(1), "DuelChecks.GuardScreen.DepotRaid.1"),
            }).ToArray()),
            ((Action)FieldDecisions, Checks.FromProbe(FieldDecisions, new[] {
                Checks.Family.Probe(() => ScoutApproach(0), "DuelChecks.FieldDecisions.ScoutApproach.0"),
                Checks.Family.Probe(() => MobileService(0), "DuelChecks.FieldDecisions.MobileService.0"),
                Checks.Family.Probe(() => ScoutApproach(1), "DuelChecks.FieldDecisions.ScoutApproach.1"),
                Checks.Family.Probe(() => MobileService(1), "DuelChecks.FieldDecisions.MobileService.1"),
            }).ToArray()),
            ((Action)StandingInteractions, Checks.FromProbe(StandingInteractions, new[] {
                Checks.Family.Probe(() => BlockReplacement(0), "DuelChecks.StandingInteractions.BlockReplacement.0"),
                Checks.Family.Probe(() => GuardSight(0), "DuelChecks.StandingInteractions.GuardSight.0"),
                Checks.Family.Probe(() => ServiceAgain(0), "DuelChecks.StandingInteractions.ServiceAgain.0"),
                Checks.Family.Probe(() => BlockReplacement(1), "DuelChecks.StandingInteractions.BlockReplacement.1"),
                Checks.Family.Probe(() => GuardSight(1), "DuelChecks.StandingInteractions.GuardSight.1"),
                Checks.Family.Probe(() => ServiceAgain(1), "DuelChecks.StandingInteractions.ServiceAgain.1"),
            }).ToArray()),
            ((Action)TacticalScoutReports, Checks.FromProbe(TacticalScoutReports, new[] {
                Checks.Family.Probe(() => ScoutReport(0), "DuelChecks.TacticalScoutReports.ScoutReport.0"),
                Checks.Family.Probe(() => ScoutReport(1), "DuelChecks.TacticalScoutReports.ScoutReport.1"),
            }).ToArray()),
            ((Action)TacticalBearings, Checks.FromProbe(TacticalBearings, new[] {
                Checks.Family.Probe(() => HiddenBearing(0), "DuelChecks.TacticalBearings.HiddenBearing.0"),
                Checks.Family.Probe(() => HiddenBearing(1), "DuelChecks.TacticalBearings.HiddenBearing.1"),
            }).ToArray()),
            ((Action)TacticalCrests, Checks.FromProbe(TacticalCrests, new[] {
                Checks.Family.Probe(() => WalkingCrest(0), "DuelChecks.TacticalCrests.WalkingCrest.0"),
                Checks.Family.Probe(() => WalkingCrest(1), "DuelChecks.TacticalCrests.WalkingCrest.1"),
            }).ToArray()),
            ((Action)LandmarkChecks, Checks.FromProbe(LandmarkChecks, new[] {
                Checks.Family.Probe(() => FreightProfile(Hull.Workshop, false), "DuelChecks.LandmarkChecks.FreightProfiles.Workshop.advance"),
                Checks.Family.Probe(() => FreightProfile(Hull.Workshop, true), "DuelChecks.LandmarkChecks.FreightProfiles.Workshop.return"),
                Checks.Family.Probe(() => FreightProfile(Hull.Radiator, false), "DuelChecks.LandmarkChecks.FreightProfiles.Radiator.advance"),
                Checks.Family.Probe(() => FreightProfile(Hull.Radiator, true), "DuelChecks.LandmarkChecks.FreightProfiles.Radiator.return"),
                Checks.Family.Probe(() => UnsafeFreightCheck(), "DuelChecks.LandmarkChecks.UnsafeFreightCheck"),
                Checks.Family.Probe(() => ConcurrentLiftRestoreCheck(), "DuelChecks.LandmarkChecks.ConcurrentLiftRestoreCheck"),
                Checks.Family.Probe(() => DestroyedLiftRestoreCheck(), "DuelChecks.LandmarkChecks.DestroyedLiftRestoreCheck"),
                Checks.Family.Probe(() => ConcourseCheck(0), "DuelChecks.LandmarkChecks.ConcourseCheck.0"),
                Checks.Family.Probe(() => PartialLiftCheck(0), "DuelChecks.LandmarkChecks.PartialLiftCheck.0"),
                Checks.Family.Probe(() => HouseTripCheck(0), "DuelChecks.LandmarkChecks.HouseTripCheck.0"),
                Checks.Family.Probe(() => ReturnTripCheck(0), "DuelChecks.LandmarkChecks.ReturnTripCheck.0"),
                Checks.Family.Probe(() => FreightLossCheck(0), "DuelChecks.LandmarkChecks.FreightLossCheck.0"),
                Checks.Family.Probe(() => LocalRecoveryCheck(0), "DuelChecks.LandmarkChecks.LocalRecoveryCheck.0"),
                Checks.Family.Probe(() => BlockedLandingCheck(0), "DuelChecks.LandmarkChecks.BlockedLandingCheck.0"),
                Checks.Family.Probe(() => FreightBridgeCheck(0), "DuelChecks.LandmarkChecks.FreightBridgeCheck.0"),
                Checks.Family.Probe(() => RelocatedSurveyCheck(0), "DuelChecks.LandmarkChecks.RelocatedSurveyCheck.0"),
                Checks.Family.Probe(() => ConcourseCheck(1), "DuelChecks.LandmarkChecks.ConcourseCheck.1"),
                Checks.Family.Probe(() => PartialLiftCheck(1), "DuelChecks.LandmarkChecks.PartialLiftCheck.1"),
                Checks.Family.Probe(() => HouseTripCheck(1), "DuelChecks.LandmarkChecks.HouseTripCheck.1"),
                Checks.Family.Probe(() => ReturnTripCheck(1), "DuelChecks.LandmarkChecks.ReturnTripCheck.1"),
                Checks.Family.Probe(() => FreightLossCheck(1), "DuelChecks.LandmarkChecks.FreightLossCheck.1"),
                Checks.Family.Probe(() => LocalRecoveryCheck(1), "DuelChecks.LandmarkChecks.LocalRecoveryCheck.1"),
                Checks.Family.Probe(() => BlockedLandingCheck(1), "DuelChecks.LandmarkChecks.BlockedLandingCheck.1"),
                Checks.Family.Probe(() => FreightBridgeCheck(1), "DuelChecks.LandmarkChecks.FreightBridgeCheck.1"),
                Checks.Family.Probe(() => RelocatedSurveyCheck(1), "DuelChecks.LandmarkChecks.RelocatedSurveyCheck.1"),
            }).ToArray()),
            ((Action)MixedPassage, Checks.FromProbe(MixedPassage, new[] {
                Checks.Family.Probe(() => MixedPassageArm(0, false), "DuelChecks.MixedPassage.MixedPassageArm.0.false"),
                Checks.Family.Probe(() => MixedPassageArm(0, true), "DuelChecks.MixedPassage.MixedPassageArm.0.true"),
                Checks.Family.Probe(() => MixedPassageArm(1, false), "DuelChecks.MixedPassage.MixedPassageArm.1.false"),
                Checks.Family.Probe(() => MixedPassageArm(1, true), "DuelChecks.MixedPassage.MixedPassageArm.1.true"),
            }).ToArray()),
            ((Action)TrainingChecks, Checks.FromProbe(TrainingChecks, new[] {
                Checks.Family.Probe(() => TrainingChecksArm(0), "DuelChecks.TrainingChecks.TrainingChecksArm.0"),
                Checks.Family.Probe(() => TrainingChecksArm(1), "DuelChecks.TrainingChecks.TrainingChecksArm.1"),
                Checks.Family.Probe(() => TrainingRemaining(), "DuelChecks.TrainingRemaining"),
            }).ToArray()),
            ((Action)DetectorService, Checks.FromProbe(DetectorService, new[] {
                Checks.Family.Probe(() => ForestContact(), "DuelChecks.ForestContact"),
                Checks.Family.Probe(() => DetectorServiceArm(0), "DuelChecks.DetectorService.DetectorServiceArm.0"),
                Checks.Family.Probe(() => DetectorServiceArm(1), "DuelChecks.DetectorService.DetectorServiceArm.1"),
            }).ToArray()),
            ((Action)Woodland, Checks.FromProbe(Woodland, new[] {
                Checks.Family.Probe(() => WoodlandEdgeArm(0, false), "DuelChecks.Woodland.WoodlandEdgeArm.0.false"),
                Checks.Family.Probe(() => WoodlandEdgeArm(0, true), "DuelChecks.Woodland.WoodlandEdgeArm.0.true"),
                Checks.Family.Probe(() => WoodlandBankRemaining(WoodlandSettings(), 0, 1-0), "DuelChecks.WoodlandBankRemaining0"),
                Checks.Family.Probe(() => WoodlandEdgeArm(1, false), "DuelChecks.Woodland.WoodlandEdgeArm.1.false"),
                Checks.Family.Probe(() => WoodlandEdgeArm(1, true), "DuelChecks.Woodland.WoodlandEdgeArm.1.true"),
                Checks.Family.Probe(() => WoodlandBankRemaining(WoodlandSettings(), 1, 1-1), "DuelChecks.WoodlandBankRemaining1"),
                Checks.Family.Probe(() => WoodlandCourierRemaining(), "DuelChecks.WoodlandCourierRemaining"),
            }).ToArray()),
        };

        internal static Checks.Family[]? CompilerPartition(Action parent) =>
            CompilerPartitions.SingleOrDefault(group => group.Parent == parent).Leaves;
    }
}
