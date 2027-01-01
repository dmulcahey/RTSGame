#nullable enable
using System;
using System.Linq;

namespace Crossing
{
    // Generated from exact frozen compiler call domains. Parent bodies remain unchanged.
    public static partial class DuelChecks
    {
        private static readonly (Action Parent, Checks.Family[] Leaves)[] CompilerPartitions = {
            ((Action)FieldDecisions, Checks.FromProbe(FieldDecisions, new[] {
                Checks.Family.Probe(() => ScoutApproach(0), "DuelChecks.FieldDecisions.Original.357f86feafe2ca5ba776"),
                Checks.Family.Probe(() => MobileService(0), "DuelChecks.FieldDecisions.Original.314bc801255067f0aa80"),
                Checks.Family.Probe(() => ScoutApproach(1), "DuelChecks.FieldDecisions.Original.a0c2dc5780c1abf81285"),
                Checks.Family.Probe(() => MobileService(1), "DuelChecks.FieldDecisions.Original.e0ad1c79a0c86fcc088d"),
            }).ToArray()),
            ((Action)StandingInteractions, Checks.FromProbe(StandingInteractions, new[] {
                Checks.Family.Probe(() => BlockReplacement(0), "DuelChecks.StandingInteractions.Original.028be215ae2c5d2cc1e8"),
                Checks.Family.Probe(() => GuardSight(0), "DuelChecks.StandingInteractions.Original.557d260c59d6b5b2d6a1"),
                Checks.Family.Probe(() => ServiceAgain(0), "DuelChecks.StandingInteractions.Original.9bbdf0758ddeed379c09"),
                Checks.Family.Probe(() => BlockReplacement(1), "DuelChecks.StandingInteractions.Original.33008085ac2cb6b35bb4"),
                Checks.Family.Probe(() => GuardSight(1), "DuelChecks.StandingInteractions.Original.976eefde14987b5c1ab5"),
                Checks.Family.Probe(() => ServiceAgain(1), "DuelChecks.StandingInteractions.Original.f258310d89ababa6c757"),
            }).ToArray()),
            ((Action)LandmarkChecks, Checks.FromProbe(LandmarkChecks, new[] {
                Checks.Family.Probe(() => FreightProfiles(), "DuelChecks.LandmarkChecks.Live.FreightProfiles"), // Live original call; its predicates remain unqualified.
                Checks.Family.Probe(() => UnsafeFreightCheck(), "DuelChecks.LandmarkChecks.Original.4fd8b1e62fae6153e52e"),
                Checks.Family.Probe(() => ConcurrentLiftRestoreCheck(), "DuelChecks.LandmarkChecks.Live.ConcurrentLiftRestoreCheck"), // Live original call; its predicates remain unqualified.
                Checks.Family.Probe(() => DestroyedLiftRestoreCheck(), "DuelChecks.LandmarkChecks.Original.6effe062e28cd360e9c0"),
                Checks.Family.Probe(() => ConcourseCheck(0), "DuelChecks.LandmarkChecks.Original.12b43ff46ba8fce6fc15"),
                Checks.Family.Probe(() => ConcourseCheck(1), "DuelChecks.LandmarkChecks.Original.4183d69da7cde4110d09"),
                Checks.Family.Probe(() => PartialLiftCheck(0), "DuelChecks.LandmarkChecks.Original.727029904a89c536cc58"),
                Checks.Family.Probe(() => PartialLiftCheck(1), "DuelChecks.LandmarkChecks.Original.7549b388fe2723a5f7be"),
                Checks.Family.Probe(() => HouseTripCheck(0), "DuelChecks.LandmarkChecks.Original.7756b77ff0e564d1a9c2"),
                Checks.Family.Probe(() => HouseTripCheck(1), "DuelChecks.LandmarkChecks.Original.f3e4109665f68f0f128e"),
                Checks.Family.Probe(() => ReturnTripCheck(0), "DuelChecks.LandmarkChecks.Original.1b7a2c7dde65c702ce35"),
                Checks.Family.Probe(() => ReturnTripCheck(1), "DuelChecks.LandmarkChecks.Original.115bdecb5bc118a984b0"),
                Checks.Family.Probe(() => FreightLossCheck(0), "DuelChecks.LandmarkChecks.Original.ff784385cc0fdd5786c0"),
                Checks.Family.Probe(() => FreightLossCheck(1), "DuelChecks.LandmarkChecks.Original.d4a4ffa62917b39e45ac"),
                Checks.Family.Probe(() => LocalRecoveryCheck(0), "DuelChecks.LandmarkChecks.Original.5b7b97ca71c8a27bddb2"),
                Checks.Family.Probe(() => LocalRecoveryCheck(1), "DuelChecks.LandmarkChecks.Original.46c1ab5eb7c3495b2ee7"),
                Checks.Family.Probe(() => BlockedLandingCheck(0), "DuelChecks.LandmarkChecks.Original.1e5813895aafb4742b7f"),
                Checks.Family.Probe(() => BlockedLandingCheck(1), "DuelChecks.LandmarkChecks.Original.7db360aaf67720560b04"),
                Checks.Family.Probe(() => FreightBridgeCheck(0), "DuelChecks.LandmarkChecks.Original.8281854c3afb93be138a"),
                Checks.Family.Probe(() => FreightBridgeCheck(1), "DuelChecks.LandmarkChecks.Original.fa02b5030515ef94fd12"),
                Checks.Family.Probe(() => RelocatedSurveyCheck(0), "DuelChecks.LandmarkChecks.Original.a1c599f52eb6792dee88"),
                Checks.Family.Probe(() => RelocatedSurveyCheck(1), "DuelChecks.LandmarkChecks.Original.5abe635754b6c9023277"),
            }).ToArray()),
        };

        internal static Checks.Family[]? CompilerPartition(Action parent) =>
            CompilerPartitions.SingleOrDefault(group => group.Parent == parent).Leaves;
    }
}
