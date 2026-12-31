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
        };

        internal static Checks.Family[]? CompilerPartition(Action parent) =>
            CompilerPartitions.SingleOrDefault(group => group.Parent == parent).Leaves;
    }
}
