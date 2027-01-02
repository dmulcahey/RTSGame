#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Crossing;

internal static partial class Checks
{
    // The pre-build gate in Tools/scenario.py reads these first two members.
    // Keep one ordinary literal per policy with unique, space-separated keys.
    internal const string OfficialSuites = "SCALE SCALE_OPENING DUEL_MANAGED NETWORK STANDARD";
    internal const string ShardedSuites = "SCALE SCALE_OPENING DUEL_MANAGED NETWORK";

    // Each fixture owns its duel. Complete independent probes even when
    // another area fails, then return a failing process status to the wrapper.
    private static void Estuary() => RunProbes(EstuaryProbes());
    private static Action[] EstuaryProbes() => new Action[]
    {
        DuelChecks.CoastChecks, DuelChecks.WoodlandSurveys, DuelChecks.WoodlandChecks,
        DuelChecks.WorkerClearing, DuelChecks.DockOrders, DuelChecks.PlacementSelection,
        DuelChecks.FleetChecks, DuelChecks.HullPriority,
        DuelChecks.EstuaryHarvest, DuelChecks.PortDenial, DuelChecks.BeachConvoy,
        DuelChecks.EstuaryAI
    };

    private static Action[] SitingProbes() =>
        new Action[] { DuelChecks.RidgeAdminV2, DuelChecks.SiteTrial, DuelChecks.WatchParity };

    private static IEnumerable<Action> LocalEstuaryProbes() => EstuaryProbes().Append(DuelChecks.RidgeAdminV2);

    // Each original probe owned a separate Scenario.Run scope. Keep all
    // dependent transitions inside that scope in both serial and ticket runs.
    private static IEnumerable<Family> ProbeFamilies(IEnumerable<Action> probes, bool originalTitle)
    {
        foreach (var probe in probes)
        {
            if (DuelChecks.CompilerPartition(probe) is Family[] generated)
            {
                foreach (var item in generated) yield return item;
            }
            else if (probe==DuelChecks.RetakeChecks)
            {
                foreach (var item in DuelChecks.RetakeFamilies()) yield return item;
            }
            else if (probe==DuelChecks.StandingChecks)
            {
                foreach (var item in StandingCases) yield return item;
            }
            else if (probe==DuelChecks.SiteTrial)
            {
                foreach (var item in SiteCases) yield return item;
            }
            else if (probe==DuelChecks.LiveOpening)
            {
                foreach (var item in LiveOpeningCases) yield return item;
            }
            else yield return new Family($"{probe.Method.DeclaringType!.Name}.{probe.Method.Name}", probe,
                Nested: true, ProbeTitle: originalTitle ? probe.Method.Name : null);
        }
    }

    private static Action[] ScenarioProbes() => new Action[]
    {
        MatchSchema.Check, DuelChecks.RosterChecks, DuelChecks.OpponentStateChecks,
        DuelChecks.MatchProfileChecks,
        Duel.CheckAbsentOrders, DuelChecks.CheckEnumEncoding, DuelChecks.ReplayRecovery,
        DuelChecks.RecordingProvenance, DuelChecks.ControllerHistory, DuelChecks.PausedRecording,
        DuelChecks.BranchChecks, DuelChecks.SyntheticInputs, DuelChecks.BlockedTurnWithoutWorks,
        DuelChecks.BlockedTurnStandard, DuelChecks.RecordingChecks, DuelChecks.DivergenceChecks,
        DuelChecks.MatchStorageChecks, DuelChecks.StorageInputs, DuelChecks.MatchCapacityChecks,
        DuelChecks.RecordingChainChecks,
        DuelChecks.CapacityDecisions, DuelChecks.CapacityTransportEnvelope,
        DuelChecks.CrossingFirst, DuelChecks.CrossingSecond,
        DuelChecks.ScenarioScriptChecks, DuelChecks.ScenarioCaseChecks, ScenarioHarnessChecks.Run, ScenarioHarnessChecks.ArchiveControls,
        ScenarioHarnessChecks.PreparationFramework,
        ScenarioRecentChecks.Progress, ScenarioRecentChecks.TimingBoundaries,
        DuelChecks.ReplayWatchChecks, DuelChecks.MatchLibraryChecks,
        Scenario.SituationChecks, DuelChecks.PendingGestureChecks, DuelChecks.QueuedIntentBoundary
    };

    // Keep these parameterized delegates stable for validation of both seat
    // branches. They capture only immutable seat numbers, never a live duel.
    private static readonly Family[] TargetCases = DuelChecks.TacticalTargetFamilies().ToArray();
    private static readonly Family[] ScoutCases = DuelChecks.ScoutOrderFamilies().ToArray();
    private static readonly Family[] ActiveCases =
        FromProbe(DuelChecks.ActiveRosterChecks, DuelChecks.ActiveRosterFamilies()).ToArray();
    private static readonly Family[] IndustrialCases =
        FromProbe(DuelChecks.IndustrialHarvest, DuelChecks.IndustrialHarvestFamilies()).ToArray();

    private static readonly Family[] ProjectCases = DuelChecks.BayTrafficFamilies()
        .Concat(DuelChecks.PowerCutFamilies()).ToArray();
    private static readonly Family[] StandingCases = DuelChecks.StandingFamilies().ToArray();
    private static readonly Family[] LiveOpeningCases = DuelChecks.LiveOpeningFamilies().ToArray();
    private static readonly Family[] DoctrineCases = DuelChecks.CheckAllDoctrineFamilies().ToArray();
    private static readonly Family[] MatchStateCases = DuelChecks.MatchStateFamilies().ToArray();
    private static readonly Family[] ActorCases = DuelChecks.ActorStateFamilies().ToArray();
    private static readonly Family[] DenialCases = DuelChecks.FactionDenialFamilies().ToArray();
    private static readonly Family[] EndingCases = DuelChecks.EndingFamilies().ToArray();
    private static readonly Family[] SiteCases = FromProbe(DuelChecks.SiteTrial,
        DuelChecks.SiteTrialBlocks().Select(block =>
            Family.Probe(block.Run, $"{nameof(DuelChecks)}.{nameof(DuelChecks.SiteTrial)}.{block.Name}"))).ToArray();
    private static readonly Family[] OpponentCases = DuelChecks.FactionOpponentFamilies().ToArray();

    private static IEnumerable<Family> ParameterizedCases(string suite) => suite switch
    {
        "SCENARIOS" => ProjectCases.Concat(DenialCases).Concat(ActorCases).Concat(MatchStateCases),
        "RIDGE_ROLES" => ProjectCases.Concat(ScoutCases).Concat(IndustrialCases).Concat(TargetCases).Concat(EndingCases),
        "RIDGE_SCENARIOS" or "RIDGE_MANAGED" => DoctrineCases,
        "RIDGE_OPENINGS" => ExpeditionCases.Concat(OpponentCases),
        _ => Array.Empty<Family>()
    };

    private static Action[] RoleProbes() => new Action[]
    {
        DuelChecks.FieldReports, DuelChecks.SpecialistSettings,
        DuelChecks.TacticalTargets, DuelChecks.TacticalCrew, DuelChecks.TacticalSignals,
        DuelChecks.TacticalScoutReports, DuelChecks.TacticalFiringAngles, DuelChecks.TacticalBearings,
        DuelChecks.TacticalCrests,
        DuelChecks.TacticalDetourFirstFog, DuelChecks.TacticalDetourFirstOpen,
        DuelChecks.TacticalDetourSecondFog, DuelChecks.TacticalDetourSecondOpen,
        DuelChecks.TacticalBlockedSecondFog, DuelChecks.TacticalBlockedSecondOpen,
        DuelChecks.CrossingFirst, DuelChecks.CrossingSecond,
        DuelChecks.EscortBoundaryConvoy, DuelChecks.EscortBoundaryFirstFog, DuelChecks.EscortBoundaryFirstOpen,
        DuelChecks.EscortBoundaryUnsafe, DuelChecks.EscortBoundaryRejoin, DuelChecks.EscortBoundaryEntrance,
        DuelChecks.FerryBoardingEarly, DuelChecks.FerryBoardingLate,
        DuelChecks.TacticalVolley,
        DuelChecks.ConvoyChecks, DuelChecks.CustodianServices, DuelChecks.FarShoreServices,
        DuelChecks.SpecialistBridges, DuelChecks.LandmarkChecks,
        DuelChecks.FabricationChecks,
        DuelChecks.BridgeNavigationPaid0, DuelChecks.BridgeNavigationPaid1,
        DuelChecks.BridgeNavigationIncomplete, DuelChecks.BridgeNavigationDetachedDetour,
        DuelChecks.DecisionOrder, DuelChecks.ReactionCadence,
        DuelChecks.RaidRecovery
    };

    private static IEnumerable<Action> RidgeScenarioProbes()
    {
        yield return NetworkChecks.DeadPosition;
        foreach (var probe in DuelChecks.FocusProbes()) yield return probe;
    }

    private static IEnumerable<Action> RidgeManagedProbes()
    {
        foreach (var probe in DuelChecks.FocusProbes()) yield return probe;
        yield return DuelChecks.SiteTrial;
        yield return DuelChecks.ReachChecks;
        yield return DuelChecks.FrontierArea;
        yield return DuelChecks.FrontierRoutes;
        yield return DuelChecks.WatchPressure;
        yield return DuelChecks.WatchParity;
    }

    private static void RunProbes(params Action[] cases)
    {
        var failures = new System.Collections.Generic.List<Exception>();
        foreach (var probe in cases)
        {
            try { Scenario.InvokeOwner(probe, probe:true); }
            catch (Exception ex)
            {
                Console.Error.WriteLine("FAILED " + probe.Method.Name + " " + ex);
                failures.Add(ex);
            }
        }
        if (failures.Count != 0) throw new AggregateException(failures);
    }

    private static bool official;

    public static void Main(string[] args)
    {
        try { Launch(args); }
        catch (Exception error) when (error is ArgumentException or InvalidDataException)
        {
            Console.Error.WriteLine(error);
            Environment.ExitCode = 2;
        }
    }

    // Listing, admission and direct dispatch all depend on this same catalogue.
    private static void CheckSuitePolicy()
    {
        string[] restricted = OfficialSuites.Split(' '), sharded = ShardedSuites.Split(' ');
        foreach (string key in restricted) Resolve(key);
        if (restricted.Distinct().Count() != restricted.Length || sharded.Distinct().Count() != sharded.Length ||
            sharded.Except(restricted).Any() || sharded.Any(key => Resolve(key).Families == null))
            throw new InvalidDataException("Invalid official or sharded suite policy.");
    }

    private static void Launch(string[] args)
    {
        CheckSuitePolicy();
        if (args.Length >= 2 && args[0] == "--purpose" && args[1] == "official")
        {
            official = true;
            args = args[2..];
        }
        if (args.Length == 0 || args[0] == "--purpose")
            throw new ArgumentException("Select a scenario or an explicit official check.");
        // RidgeFocus also runs inside unrelated suites. Never export a guide from those jobs.
        if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("CROSSING_RULE_REFERENCE")) &&
            (!official || args.Length != 3 || args[0] != "scenario" || args[1] != "suite" || args[2] != "RIDGE_FOCUS"))
            throw new ArgumentException("A rule reference requires --purpose official scenario suite RIDGE_FOCUS.");
        // Private launcher entries only. A paired batch seals both results together.
        if (args[0] == "--stage-defaults" ||
            args[0] == "--suite-jobs" && (args.Length < 2 || !Resolve(args[1]).LocalFamilies))
            RequireOfficial(args[0]);
        // The dispatcher needs this guard before scheduling any managed
        // fixture. Return the frozen catalogue in this same process.
        if (args.Length == 1 && args[0] == "--admit-schema")
        {
            try
            {
                CheckFamilyDiscovery();
                Console.Write(ScenarioFiles.Json(new
                {
                    entries = MatchSchema.Verify(), suites = Suites.Select(s => s.Description)
                }));
            }
            catch (Exception error)
            {
                Console.Error.WriteLine(error.Message);
                Environment.ExitCode = 1;
            }
            return;
        }
        if (args.Length == 6 && args[0] == "--storage-pressure")
        {
            Environment.ExitCode = SaveHostChecks.HeldHost(args[1..]);
            return;
        }
        if (args[0] == "--write-synthetic-position-issue")
        {
            if (official || args.Length != 2)
                throw new ArgumentException("Choose a writable root for the local synthetic position fixture.");
            Console.WriteLine(PositionIssueFixture.Write(args[1]));
            return;
        }
        if (args[0] == "scenario")
        {
            Environment.ExitCode = ScenarioCommand.Run(args[1..]);
            return;
        }
        if (args[0] is not ("--stage-defaults" or "--suite-jobs"))
            throw new ArgumentException("Expected scenario command.");
        // Never turn an obsolete request for one suite into a run of all defaults.
        foreach (var group in Suites)
            if (Environment.GetEnvironmentVariable("CROSSING_" + group.Key) == "1")
            {
                Console.Error.WriteLine($"Use Tools/scenario.sh suite {group.Key}.");
                Environment.ExitCode = 2;
                return;
            }
        Dispatch(args);
    }

    private static void RecordedRounds() => RecordedPair.Run(Host);
    private static string Host => Path.GetFullPath("Builds/Host/CrossingServer");
    // Every entry declares how it records and which process it needs.
    internal enum Policy { Managed, ExplicitRecorder, Host, PrivateHost, ManagedDrill, NativeDrill }
    internal sealed record Entry(string Key, Policy Recording, string Tags, Action Test,
        Func<IEnumerable<Family>>? Families = null)
    {
        internal bool NeedsHost => Recording switch
        {
            Policy.Managed or Policy.ExplicitRecorder or Policy.ManagedDrill => false,
            Policy.Host or Policy.PrivateHost or Policy.NativeDrill => true,
            _ => throw new InvalidOperationException("Unknown capture policy")
        };
        internal string Execution => NeedsHost ? "native" : "managed";
        // A private host can declare separate jobs only when each owns
        // its process and evidence. Native trust still applies to all of them.
        internal bool LocalFamilies => Families != null &&
            (Recording is (Policy.Managed or Policy.ExplicitRecorder or Policy.PrivateHost) ||
             Recording == Policy.Host && Key is ("FRONTIER" or "RIDGE_FOCUS"))
            && !OfficialSuites.Split(' ').Contains(Key);
        internal object Description => new
        {
            key = Key, execution = Execution, host = NeedsHost, localFamilies = LocalFamilies,
            recording = Recording.ToString(), capabilities = Tags.Split(' ')
        };
    }

    internal static readonly Entry[] Suites =
    {
        new("ROSTER_COMBAT", Policy.Managed, "combat death interface", DuelChecks.RosterCombat,
            () => FromProbe(DuelChecks.RosterCombat, DuelChecks.RosterCombatFamilies())),
        new("ROSTER_TOOLS", Policy.ExplicitRecorder, "network interface", DuelChecks.RosterReplayTools,
            () => FromProbe(DuelChecks.RosterReplayTools, DuelChecks.RosterReplayToolsFamilies())),
        new("RETAKE", Policy.Managed, "combat production salvage bridges shelter", DuelChecks.RetakeSuite, DuelChecks.RetakeFamilies),
        new("ROSTER_WIRE", Policy.Managed, "network", DuelChecks.RosterWire,
            () => FromProbe(DuelChecks.RosterWire, DuelChecks.RosterWireFamilies())),
        new("ROSTER_TEAMS", Policy.Managed, "combat interface network", DuelChecks.RosterTeams,
            () => FromProbe(DuelChecks.RosterTeams, DuelChecks.RosterTeamFamilies())),
        new("ROSTER_AI", Policy.ExplicitRecorder, "combat network interface", DuelChecks.RosterControllers,
            () => FromProbe(DuelChecks.RosterControllers, DuelChecks.RosterControllerFamilies())),
        new("ROSTER_AI_ORDERS", Policy.ExplicitRecorder, "combat network interface", DuelChecks.RosterAIOrders,
            () => FromProbe(DuelChecks.RosterAIOrders, DuelChecks.RosterAIOrderFamilies())),
        new("ROSTER_FFA", Policy.ExplicitRecorder, "combat network", () => RunFamilies("ROSTER_FFA"),
            () => FromProbe(DuelChecks.ThreePlayer, new[] { new Family("seat-2-victory", DuelChecks.ThreePlayer) })),
        new("ROSTER_FINAL", Policy.Managed, "network combat", DuelChecks.PairedFinal,
            () => FromProbe(DuelChecks.PairedFinal, DuelChecks.PairedFinalFamilies())),
        new("ROSTER_COAST", Policy.Managed, "movement network interface", () => RunFamilies("ROSTER_COAST"),
            () => FromProbe(DuelChecks.ExtendedRoster, new[] { new Family("eight-seat-coastal", DuelChecks.ExtendedRoster) })),
        new("SHARED_ROUTE", Policy.Managed, "movement bridges", SharedRouteChecks.Run, SharedRouteChecks.Families),
        new("ARCHIVE_ASYNC", Policy.Managed, "movement interface", DuelChecks.ArchiveAsyncChecks),
        new("TIMELINE", Policy.Managed, "movement interface", DuelChecks.TimelineChecks,
            () => FromProbe(DuelChecks.TimelineChecks, DuelChecks.TimelineFamilies())),
        new("EVENT_BATCH", Policy.Managed, "combat death interface", EventBatchChecks.Run),
        new("WORLD_PUBLICATION", Policy.Managed, "network interface", DuelChecks.WorldPublication),
        new("RULE_SITING", Policy.Managed, "construction movement bridges", DuelChecks.RuleSitingChecks),
        new("RULE_PREREQUISITES", Policy.Managed, "production research grid", DuelChecks.PrerequisiteChecks,
            () => FromProbe(DuelChecks.PrerequisiteChecks, DuelChecks.PrerequisiteFamilies())),
        new("REPORT_DEMAND", Policy.Managed, "network", NetworkChecks.ReportDemandChecks),
        new("ACTION_QUERY", Policy.Managed, "movement harvest grid production", DuelChecks.ActionQueryChecks, DuelChecks.ActionQueryFamilies),
        new("PUBLICATION", Policy.Managed, "network interface", Crossing.PublicationChecks.Run),
        new("TERRAIN_REJECTION", Policy.Managed, "movement coast", TerrainRejectionChecks.Run),
        new("AUDIENCE_PROJECTION", Policy.ExplicitRecorder, "network interface", DuelChecks.AudienceProjection),
        new("ACTIVE_SEAT_READY", Policy.ExplicitRecorder, "network interface", DuelChecks.ActiveSeatReadiness,
            () => FromProbe(DuelChecks.ActiveSeatReadiness, DuelChecks.ActiveSeatReadinessFamilies())),
        new("READINESS_CODEC", Policy.ExplicitRecorder, "network interface", DuelChecks.ReadinessCodec),
        new("AUDIENCE_HANDOFFS", Policy.ExplicitRecorder, "network interface", DuelChecks.AudienceHandoffs),
        new("SURVEY_STORAGE", Policy.ExplicitRecorder, "movement harvest bridges network", DuelChecks.SurveyStorageChecks),
        new("CARGO_PROJECTION", Policy.ExplicitRecorder, "harvest network interface", DuelChecks.CargoProjection,
            () => FromProbe(DuelChecks.CargoProjection, DuelChecks.CargoProjectionFamilies())),
        new("HARVEST_LANES", Policy.Managed, "movement harvest", DuelChecks.HarvestLaneChecks,
            () => FromProbe(DuelChecks.HarvestLaneChecks, DuelChecks.HarvestLaneFamilies())),
        new("HARVEST_SIGHT", Policy.Managed, "movement combat interface", DuelChecks.HarvestSightChecks,
            () => FromProbe(DuelChecks.HarvestSightChecks, DuelChecks.HarvestSightFamilies())),
        new("SHELTER_REPORTS", Policy.Managed, "combat interface shelter", () => RunFamilies("SHELTER_REPORTS"),
            () => FromProbe(DuelChecks.ShelterReports, new[] { new Family(nameof(DuelChecks.ShelterReports), DuelChecks.ShelterReports) })),
        new("SIGHTING_GAP", Policy.Managed, "movement combat network", () => RunFamilies("SIGHTING_GAP"),
            () => FromProbe(DuelChecks.SightingGapChecks, DuelChecks.SightingGapFamilies())),
        new("NORTH_REPORT", Policy.Managed, "movement combat", DuelChecks.NorthReportChecks,
            () => FromProbe(DuelChecks.NorthReportChecks, DuelChecks.NorthReportFamilies())),
        new("CANDIDATE_KERNEL", Policy.Managed, "combat movement interface", CandidateKernelChecks.Run),
        new("PUBLICATION_DELTA", Policy.Managed, "network interface", DuelChecks.IncrementalPublication),
        new("DUE_WORK", Policy.Managed, "movement production combat", DuelChecks.DueWorkChecks,
            () => FromProbe(DuelChecks.DueWorkChecks, DuelChecks.DueWorkFamilies())),
        new("SPATIAL_RANGES", Policy.Managed, "movement combat harvest", SpatialRangeChecks.Run),
        new("SCRATCH", Policy.Managed, "movement interface", DuelChecks.ScratchChecks),
        new("CONTROLLER_INPUTS", Policy.ExplicitRecorder, "combat network interface", DuelChecks.ControllerInputs),
        new("ACTOR_COLUMNS", Policy.Managed, "movement production combat network", DuelChecks.ActorColumnsChecks),
        new("ROSTER_SCHEMA", Policy.Managed, "network", () => { CheckFamilyDiscovery(); Scenario.InvokeOwner(MatchSchema.Check); }),
        new("ROSTER_LIFETIME", Policy.Managed, "network combat", DuelChecks.EventLifetime,
            () => FromProbe(DuelChecks.EventLifetime, DuelChecks.EventLifetimeFamilies())),
        new("COMBAT_ARCHIVE", Policy.ExplicitRecorder, "combat network", DuelChecks.CombatArchive,
            () => FromProbe(DuelChecks.CombatArchive, DuelChecks.CombatArchiveFamilies())),
        new("COMBAT_WIRE", Policy.Managed, "combat network interface", DuelChecks.CombatWire,
            () => FromProbe(DuelChecks.CombatWire, DuelChecks.CombatWireFamilies())),
        new("IMPACT_PILOT", Policy.ExplicitRecorder, "combat network interface", DuelChecks.ImpactPilot),
        new("FLIGHT_SWEEP", Policy.Managed, "combat movement", DuelChecks.FlightSweep),
        new("FLIGHT_CONTACTS", Policy.Managed, "combat movement", DuelChecks.FlightContacts,
            () => FlightContactCases),
        new("FLIGHT_PATH", Policy.Managed, "combat movement", DuelChecks.FlightPath),
        new("CHECK_PARTITION", Policy.Managed, "movement", CheckOpeningPartition),
        new("ENGAGEMENT", Policy.Managed, "combat movement death interface", EngagementChecks.Run,
            () => FromProbe(EngagementChecks.Run, EngagementChecks.Families())),
        new("PACKET_CHANGES", Policy.Managed, "network", PacketChangeChecks.Run,
            () => FromProbe(PacketChangeChecks.Run, PacketChangeChecks.Families())),
        new("ROSTER_AVAILABILITY", Policy.Managed, "movement network interface", DuelChecks.DeploymentAvailability),
        new("ROSTER_SITES", Policy.Managed, "movement network interface", DuelChecks.DeploymentLimits),
        new("SIGHT_SHOT", Policy.Managed, "combat interface", () => RunFamilies("SIGHT_SHOT"),
            () => FromProbe(DuelChecks.SightShot, new[] { new Family(nameof(DuelChecks.SightShot), DuelChecks.SightShot) })),
        new("LEGAL_EXPLORE", Policy.Managed, "movement harvest combat bridges landing", DuelChecks.LegalExploration),
        new("WATCH_READBACK", Policy.Managed, "interface", WatchReadbackChecks.Run),
        new("CONTENTION_1", Policy.Managed, "movement bridges interface", () => Scenario.InvokeOwner(DuelChecks.Contention, 1)),
        new("CONTENTION_2", Policy.Managed, "coast combat memory", () => Scenario.InvokeOwner(DuelChecks.Contention, 2)),
        new("CONTENTION_3", Policy.Managed, "production combat", () => Scenario.InvokeOwner(DuelChecks.Contention, 3)),
        new("CONTENTION_4", Policy.Managed, "movement combat death", () => Scenario.InvokeOwner(DuelChecks.Contention, 4)),
        new("CONTENTION_5", Policy.Managed, "network combat", () => Scenario.InvokeOwner(DuelChecks.Contention, 5)),
        new("CONTENTION_6", Policy.Managed, "movement interface", () => Scenario.InvokeOwner(DuelChecks.Contention, 6)),
        new("CONTENTION_7", Policy.Managed, "harvest combat", () => Scenario.InvokeOwner(DuelChecks.Contention, 7)),
        new("WATCH_PRESSURE", Policy.Managed, "movement combat", DuelChecks.WatchPressure),
        new("ACTIVE_ROSTER", Policy.ExplicitRecorder, "movement combat network interface", DuelChecks.ActiveRosterChecks,
            () => ActiveCases),
        new("ACTIVE_SCALE", Policy.Managed, "movement network", DuelChecks.ActiveScaleChecks),
        new("SCALE_OPENING", Policy.Managed, "movement harvest", ScaleOpening, () => DuelChecks.OpeningDeliveryFamilies()),
        new("SCALE_HARVEST", Policy.Managed, "harvest alloy rare", () => RunFamilies("SCALE_HARVEST"),
            () => IndustrialCases),
        new("SCALE", Policy.Managed, "movement harvest combat production bridges landing network interface", Scale, ScaleFamilies),
        new("TRACE_REQUIRED", Policy.ExplicitRecorder, "movement", ScenarioHarnessChecks.RequiredControlRetention),
        new("SYNTHETIC_INPUT", Policy.Managed, "production", DuelChecks.CheckoutFixtures),
        new("SCENARIOS", Policy.ExplicitRecorder, "movement production bridges grid research combat", () => RunFamilies("SCENARIOS"), () =>
            ProbeFamilies(ScenarioProbes(), originalTitle:false).Concat(ParameterizedCases("SCENARIOS"))),
        new("SCENARIO_LIMITS", Policy.ExplicitRecorder, "memory",
            () => RunProbes(DuelChecks.ScenarioLimits, DuelChecks.MatchStorageLimits)),
        new("HISTORY_HOST", Policy.PrivateHost, "network combat", () => Scenario.InvokeOwner(DuelChecks.HistoryHost, Host)),
        new("CHAIN_HOST", Policy.PrivateHost, "network", () => Scenario.InvokeOwner(DuelChecks.PublishedHostChain, Host)),
        new("RECORDED_PAIR", Policy.PrivateHost, "network", () => RunFamilies("RECORDED_PAIR"),
            () => RecordedPair.Families(RecordedRounds)),
        new("SAVE_HOST", Policy.PrivateHost, "network", () => Scenario.InvokeOwner(SaveHostChecks.Run, Host)),
        new("DRILL", Policy.NativeDrill, "movement network", DrillScenarios.Run, DrillScenarios.Families),
        new("DRILL_MANAGED", Policy.ManagedDrill, "movement", DrillScenarios.Managed),
        new("ROLE_HOST", Policy.Host, "network", () => Scenario.InvokeOwner(NetworkChecks.RoleHost, Host)),
        new("DEPOT_STATE", Policy.Managed, "research grid network interface",
            DuelChecks.DepotStateChecks, DuelChecks.DepotStateFamilies),
        new("RIDGE_ROLES", Policy.Managed, "harvest production construction bridges research grid",
            () => RunFamilies("RIDGE_ROLES"), () => ProbeFamilies(RoleProbes(), originalTitle:true).Concat(ParameterizedCases("RIDGE_ROLES"))),
        new("RIDGE_OPENINGS", Policy.Managed, "movement coast", () => RunFamilies("RIDGE_OPENINGS"),
            () => ParameterizedCases("RIDGE_OPENINGS")),
        new("OUTPOST", Policy.Managed, "construction", DuelChecks.OutpostChecks),
        new("BOARD_LIBRARY", Policy.Managed, "coast movement harvest production bridges", BoardLibrary, DuelChecks.BoardLibraryFamilies),
        new("OPPOSED_COAST", Policy.Managed, "coast combat", DuelChecks.OpposedCoast, () => OpposedCases),
        new("COAST_EXPEDITION", Policy.Managed, "coast", DuelChecks.CoastExpedition, () => ExpeditionCases),
        new("COAST_OPENING", Policy.Managed, "coast", DuelChecks.CoastOpening, () => CoastCases),
        new("ESTUARY", Policy.Managed, "coast harvest landing movement", () => RunFamilies("ESTUARY"),
            () => ProbeFamilies(LocalEstuaryProbes(), originalTitle:true)),
        new("ESTUARY_HOST", Policy.Host, "coast network", () => Scenario.InvokeOwner(NetworkChecks.CoastHost, Host)),
        new("SITING_HOST", Policy.Host, "construction network", NetworkChecks.FreeHost),
        new("SITING", Policy.Managed, "construction", () => RunFamilies("SITING"),
            () => ProbeFamilies(SitingProbes(), originalTitle:true)),
        new("TRAIL", Policy.Managed, "movement", () => RunFamilies("TRAIL"), () => TrailCases),
        new("TRAIL_HOST", Policy.Host, "movement network", () => Scenario.InvokeOwner(NetworkChecks.LiveCrossings, Host)),
        new("FRONTIER", Policy.Host, "movement network combat", () => RunFamilies("FRONTIER"), FrontierFamilies),
        new("REACH", Policy.Managed, "movement", () => RunFamilies("REACH"), ReachFamilies),
        new("TACTICS", Policy.Managed, "supply jamming", () => RunFamilies("TACTICS"),
            () => ProbeFamilies(new Action[] { DuelChecks.DetectorService, DuelChecks.Woodland, DuelChecks.BrokenSupply },
                originalTitle:true)),
        new("STANDARD", Policy.Managed, "movement", DuelChecks.StandardChecks),
        new("RIDGE_SCENARIOS", Policy.Managed, "combat research supply", () => RunFamilies("RIDGE_SCENARIOS"),
            () => ProbeFamilies(RidgeScenarioProbes(), originalTitle:true).Concat(ParameterizedCases("RIDGE_SCENARIOS"))),
        new("RIDGE_FOCUS", Policy.Host, "movement coast landing supply network", RidgeFocusSuite, () => FocusCases),
        new("ROLE_SURVEY", Policy.Managed, "construction", NetworkChecks.RoleSurvey, () => RoleCases.Value),
        new("RIDGE_MANAGED", Policy.Managed, "construction production combat death repair capture jamming supply salvage engineering bridges shelter grid research movement", () => RunFamilies("RIDGE_MANAGED"),
            () => ProbeFamilies(RidgeManagedProbes(), originalTitle:true).Concat(ParameterizedCases("RIDGE_MANAGED"))),
        new("DUEL_MANAGED", Policy.Managed, "movement harvest alloy rare construction production research combat death repair capture jamming supply salvage engineering bridges shelter grid", DuelChecks.Run, DuelChecks.MatchFamilies),
        new("LAYOUT", Policy.Managed, "interface", () => RunFamilies("LAYOUT"), LayoutFamilies),
        new("NETWORK", Policy.Host, "network", () => RunFamilies("NETWORK"), NetworkChecks.Families),
        new("HOST_CADENCE", Policy.Managed, "network movement combat bridges", DuelChecks.HostCadenceChecks),
    };

    private static readonly System.Collections.Generic.Dictionary<string, Entry> Selectors =
        Suites.ToDictionary(item => item.Key, StringComparer.Ordinal);

    internal static Entry Resolve(string name) => Selectors.TryGetValue(name, out var item)
        ? item : throw new ArgumentException("Unknown scenario suite " + name);

    private static bool pairedScale;
    private static string OpeningControls() => ScenarioFiles.Hash(System.Text.Encoding.UTF8.GetBytes(
        ScenarioFiles.Json(new { controls = ScenarioCommand.Controls(), runtime = Environment.Version.ToString(),
            candidates = Environment.GetEnvironmentVariables().Keys.Cast<string>()
                .Where(k => k.StartsWith("CROSSING_CANDIDATE_", StringComparison.Ordinal))
                .OrderBy(k => k, StringComparer.Ordinal).Select(k => new { key = k, value = Environment.GetEnvironmentVariable(k) }),
            workers = Environment.ProcessorCount,
            rules = RidgeConfig.Standard.Digest, architecture = System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture })));

    // Explicit whole-suite runs also own the privileged rule reference.
    // Only a local ticket can select one independent recording lifetime.
    private static void RidgeFocusSuite()
    {
        if (selected != null) RunFamilies("RIDGE_FOCUS");
        else RunProbes(Estuary, DuelChecks.SiteTrial, DuelChecks.ReachChecks, DuelChecks.RidgeFocus, NetworkChecks.Run);
    }

    private static void BoardLibrary()
    {
        if (selected != null) RunFamilies("BOARD_LIBRARY");
        else RunProbes(DuelChecks.BoardLibraryChecks, DuelChecks.ShoreAgreement, DuelChecks.CarryingChecks);
    }

    private static void ScaleOpening()
    {
        if (selected == null) DuelChecks.OpeningDeliveries();
        else RunFamilies("SCALE_OPENING");
    }

    private static void Scale() => RunFamilies("SCALE");

    private static IEnumerable<Family> ScaleFamilies()
    {
        yield return Family.Probe(DuelChecks.ScaleOpenings);
        foreach (var row in DuelChecks.OpeningProfiles()) yield return row;
        Action[] probes = { DuelChecks.OpeningDeliveries,
            DuelChecks.IndustrialHarvest, DuelChecks.ScaleGeometryChecks, DuelChecks.ScaleCollisionChecks,
            DuelChecks.ScaleCombat, DuelChecks.IntentChecks, DuelChecks.OrderChecks, DuelChecks.ScaleIndustrialChecks,
            DuelChecks.RidgeScaledBridgeChecks, DuelChecks.ScaledCapacityChecks, DuelChecks.ScaleWire,
            DuelChecks.ScaleScenery, DuelChecks.ScaleSea, DuelChecks.ScaleLens, DuelChecks.RidgeScaleResolutionChecks, DuelChecks.ArmyMoveChecks, DuelChecks.RidgeAuthority,
            DuelChecks.ReceiverChecks, DuelChecks.RidgeKnowledgeChecks, DuelChecks.PowerSettlementChecks, DuelChecks.CandidateChecks, DuelChecks.RidgeNavigationChecks, DuelChecks.RidgeDecisionChecks };
        foreach (var probe in probes) yield return Family.Probe(probe);
    }

    private static void RequireOfficial(string scope)
    {
        if (!official)
            throw new ArgumentException(scope + " requires explicit --purpose official.");
    }

    private static void RequireSuitePurpose(string key)
    {
        if (OfficialSuites.Split(' ').Contains(key)) RequireOfficial(key);
    }

    internal static void Suite(string name, bool recordedControls = false)
    {
        var group = Resolve(name);
        string key = group.Key;
        RequireSuitePurpose(key);
        string? previous = Environment.GetEnvironmentVariable("CROSSING_RECORD_DIR");
        // A stale shell selector must never shorten NETWORK. Only an explicit
        // regression has already restored the flags that belong to its case.
        const string focus = "CROSSING_RIDGE_FOCUS";
        string? priorFocus = Environment.GetEnvironmentVariable(focus);
        try
        {
            if (string.IsNullOrEmpty(previous)) Environment.SetEnvironmentVariable("CROSSING_RECORD_DIR", ScenarioFiles.Home);
            if (!recordedControls) Environment.SetEnvironmentVariable(focus, key == "RIDGE_FOCUS" ? "1" : null);
            string? openings = key == "SCALE_OPENING" || key == "SCALE" && selected?.IsDelivery == true
                ? OpeningControls() : null;
            Scenario.Run(key, group.Test, "Tools/scenario.sh suite " + key);
            if (openings != null)
            {
                if (openings != OpeningControls()) throw new InvalidDataException("Opening controls changed during the run.");
                Console.WriteLine("OPENINGS verified " + openings);
            }
        }
        finally
        {
            Environment.SetEnvironmentVariable("CROSSING_RECORD_DIR", previous);
            if (!recordedControls) Environment.SetEnvironmentVariable(focus, priorFocus);
        }
    }
}
