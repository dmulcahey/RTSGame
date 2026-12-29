#nullable enable
using System;
using System.IO;
using System.Linq;
using Crossing;

internal static partial class Checks
{
    // Each fixture owns its duel. Complete independent probes even when
    // another area fails, then return a failing process status to the wrapper.
    private static void Estuary()
    {
        Action[] cases = { DuelChecks.CoastChecks, DuelChecks.WoodlandChecks,
            DuelChecks.WorkerClearing, DuelChecks.DockOrders, DuelChecks.PlacementSelection,
            DuelChecks.FleetChecks, DuelChecks.HullPriority,
            DuelChecks.EstuaryHarvest, DuelChecks.PortDenial, DuelChecks.BeachConvoy,
            DuelChecks.EstuaryAI };
        RunProbes(cases);
    }

    private static void RunProbes(params Action[] cases)
    {
        var failures = new System.Collections.Generic.List<Exception>();
        foreach (var probe in cases)
        {
            try { Scenario.Probe(probe); }
            catch (Exception ex)
            {
                Console.Error.WriteLine("FAILED " + probe.Method.Name + " " + ex);
                failures.Add(ex);
            }
        }
        if (failures.Count != 0) throw new AggregateException(failures);
    }

    public static void Main(string[] args)
    {
        // Private launcher entries only. Direct selectors and recorded reruns
        // always include every probe. A paired batch seals both results together.
        if (args.Length == 1 && args[0] == "--paired-scale")
        {
            pairedScale = true;
            Environment.ExitCode = ScenarioCommand.Run(new[] { "suite", "SCALE" });
            return;
        }
        if (args.Length == 2 && args[0] == "--stage-openings")
        {
            stageOpenings = args[1];
            args = Array.Empty<string>();
        }
        // The dispatcher needs this guard before scheduling any managed
        // fixture. Return the frozen catalogue in this same process.
        if (args.Length == 1 && args[0] == "--admit-schema")
        {
            try
            {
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
        if (args.Length > 0 && args[0] != "--stage-defaults")
        {
            if (args[0] != "scenario") throw new ArgumentException("Expected scenario command.");
            Environment.ExitCode = ScenarioCommand.Run(args[1..]);
            return;
        }
        // Never turn an obsolete request for one suite into a run of all defaults.
        foreach (var group in Suites)
            if (Environment.GetEnvironmentVariable("CROSSING_" + group.Key) == "1")
            {
                Console.Error.WriteLine($"Use Tools/scenario.sh suite {group.Key}.");
                Environment.ExitCode = 2;
                return;
            }
        DefaultChecks(args);
    }

    private static string Host => Path.GetFullPath("Builds/Host/CrossingServer");
    // Every entry declares how it records and which process it needs.
    internal enum Policy { Managed, ExplicitRecorder, Host, PrivateHost, ManagedDrill, NativeDrill }
    internal sealed record Entry(string Key, Policy Recording, string Tags, Action Test)
    {
        internal bool NeedsHost => Recording switch
        {
            Policy.Managed or Policy.ExplicitRecorder or Policy.ManagedDrill => false,
            Policy.Host or Policy.PrivateHost or Policy.NativeDrill => true,
            _ => throw new InvalidOperationException("Unknown capture policy")
        };
        internal string Execution => NeedsHost ? "native" : "managed";
        internal object Description => new
        {
            key = Key, execution = Execution, host = NeedsHost,
            recording = Recording.ToString(), capabilities = Tags.Split(' ')
        };
    }

    internal static readonly Entry[] Suites =
    {
        new("ROSTER_COMBAT", Policy.Managed, "combat death interface", DuelChecks.RosterCombat),
        new("ROSTER_TOOLS", Policy.ExplicitRecorder, "network interface", DuelChecks.RosterReplayTools),
        new("ROSTER_WIRE", Policy.Managed, "network", DuelChecks.RosterWire),
        new("ROSTER_TEAMS", Policy.Managed, "combat interface network", DuelChecks.RosterTeams),
        new("ROSTER_AI", Policy.ExplicitRecorder, "combat network interface", DuelChecks.RosterControllers),
        new("ROSTER_AI_ORDERS", Policy.ExplicitRecorder, "combat network interface", DuelChecks.RosterAIOrders),
        new("ROSTER_FFA", Policy.ExplicitRecorder, "combat network", DuelChecks.ThreePlayer),
        new("ROSTER_FINAL", Policy.Managed, "network combat", DuelChecks.PairedFinal),
        new("ROSTER_COAST", Policy.Managed, "movement network interface", DuelChecks.ExtendedRoster),
        new("SHARED_ROUTE", Policy.Managed, "movement bridges", SharedRouteChecks.Run),
        new("ARCHIVE_ASYNC", Policy.Managed, "movement interface", DuelChecks.ArchiveAsyncChecks),
        new("TIMELINE", Policy.Managed, "movement interface", DuelChecks.TimelineChecks),
        new("EVENT_BATCH", Policy.Managed, "combat death interface", EventBatchChecks.Run),
        new("WORLD_PUBLICATION", Policy.Managed, "network interface", DuelChecks.WorldPublication),
        new("RULE_SITING", Policy.Managed, "construction movement bridges", DuelChecks.RuleSitingChecks),
        new("RULE_PREREQUISITES", Policy.Managed, "production research grid", DuelChecks.PrerequisiteChecks),
        new("REPORT_DEMAND", Policy.Managed, "network", NetworkChecks.ReportDemandChecks),
        new("ACTION_QUERY", Policy.Managed, "movement harvest grid production", DuelChecks.ActionQueryChecks),
        new("PUBLICATION", Policy.Managed, "network interface", Crossing.PublicationChecks.Run),
        new("TERRAIN_REJECTION", Policy.Managed, "movement coast", TerrainRejectionChecks.Run),
        new("HARVEST_LANES", Policy.Managed, "movement harvest", DuelChecks.HarvestLaneChecks),
        new("HARVEST_SIGHT", Policy.Managed, "movement combat interface", DuelChecks.HarvestSightChecks),
        new("SHELTER_REPORTS", Policy.Managed, "combat interface shelter", DuelChecks.ShelterReports),
        new("SIGHTING_GAP", Policy.Managed, "movement combat network", DuelChecks.SightingGapChecks),
        new("NORTH_REPORT", Policy.Managed, "movement combat", DuelChecks.NorthReportChecks),
        new("CANDIDATE_KERNEL", Policy.Managed, "combat movement interface", CandidateKernelChecks.Run),
        new("PUBLICATION_DELTA", Policy.Managed, "network interface", DuelChecks.IncrementalPublication),
        new("DUE_WORK", Policy.Managed, "movement production combat", DuelChecks.DueWorkChecks),
        new("SPATIAL_RANGES", Policy.Managed, "movement combat harvest", SpatialRangeChecks.Run),
        new("SCRATCH", Policy.Managed, "movement interface", DuelChecks.ScratchChecks),
        new("CONTROLLER_INPUTS", Policy.ExplicitRecorder, "combat network interface", DuelChecks.ControllerInputs),
        new("ACTOR_COLUMNS", Policy.Managed, "movement production combat network", DuelChecks.ActorColumnsChecks),
        new("ROSTER_SCHEMA", Policy.Managed, "network", MatchSchema.Check),
        new("ROSTER_LIFETIME", Policy.Managed, "network combat", DuelChecks.EventLifetime),
        new("COMBAT_ARCHIVE", Policy.ExplicitRecorder, "combat network", DuelChecks.CombatArchive),
        new("COMBAT_WIRE", Policy.Managed, "combat network interface", DuelChecks.CombatWire),
        new("IMPACT_PILOT", Policy.ExplicitRecorder, "combat network interface", DuelChecks.ImpactPilot),
        new("FLIGHT_SWEEP", Policy.Managed, "combat movement", DuelChecks.FlightSweep),
        new("FLIGHT_CONTACTS", Policy.Managed, "combat movement", DuelChecks.FlightContacts),
        new("FLIGHT_PATH", Policy.Managed, "combat movement", DuelChecks.FlightPath),
        new("ENGAGEMENT", Policy.Managed, "combat movement death interface", EngagementChecks.Run),
        new("PACKET_CHANGES", Policy.Managed, "network", PacketChangeChecks.Run),
        new("ROSTER_AVAILABILITY", Policy.Managed, "movement network interface", DuelChecks.DeploymentAvailability),
        new("ROSTER_SITES", Policy.Managed, "movement network interface", DuelChecks.DeploymentLimits),
        new("SIGHT_SHOT", Policy.Managed, "combat interface", DuelChecks.SightShot),
        new("LEGAL_EXPLORE", Policy.Managed, "movement harvest combat bridges landing", DuelChecks.LegalExploration),
        new("WATCH_READBACK", Policy.Managed, "interface", WatchReadbackChecks.Run),
        new("CONTENTION_1", Policy.Managed, "movement bridges interface", () => DuelChecks.Contention(1)),
        new("CONTENTION_2", Policy.Managed, "coast combat memory", () => DuelChecks.Contention(2)),
        new("CONTENTION_3", Policy.Managed, "production combat", () => DuelChecks.Contention(3)),
        new("CONTENTION_4", Policy.Managed, "movement combat death", () => DuelChecks.Contention(4)),
        new("CONTENTION_5", Policy.Managed, "network combat", () => DuelChecks.Contention(5)),
        new("CONTENTION_6", Policy.Managed, "movement interface", () => DuelChecks.Contention(6)),
        new("CONTENTION_7", Policy.Managed, "harvest combat", () => DuelChecks.Contention(7)),
        new("WATCH_PRESSURE", Policy.Managed, "movement combat", DuelChecks.WatchPressure),
        new("ACTIVE_ROSTER", Policy.ExplicitRecorder, "movement combat network interface", DuelChecks.ActiveRosterChecks),
        new("ACTIVE_SCALE", Policy.Managed, "movement network", DuelChecks.ActiveScaleChecks),
        new("SCALE_OPENING", Policy.Managed, "movement harvest", DuelChecks.OpeningDeliveries),
        new("SCALE_HARVEST", Policy.Managed, "harvest alloy rare", DuelChecks.IndustrialHarvest),
        new("SCALE", Policy.Managed, "movement harvest combat production bridges landing network interface", Scale),
        new("SCENARIOS", Policy.ExplicitRecorder, "movement production bridges grid research combat", () => RunProbes(MatchSchema.Check, DuelChecks.ActorStateChecks, DuelChecks.RosterChecks, DuelChecks.OpponentStateChecks,
                DuelChecks.MatchStateChecks, DuelChecks.MatchProfileChecks, DuelChecks.RecordingChecks, DuelChecks.DivergenceChecks,
                DuelChecks.MatchStorageChecks, DuelChecks.MatchCapacityChecks,
                DuelChecks.RecordedCrossings, DuelChecks.FactionDenial, DuelChecks.BayTraffic, DuelChecks.PowerCut,
                DuelChecks.ScenarioScriptChecks, DuelChecks.ScenarioCaseChecks, ScenarioHarnessChecks.Run,
                DuelChecks.ReplayWatchChecks, DuelChecks.MatchLibraryChecks)),
        new("SCENARIO_LIMITS", Policy.ExplicitRecorder, "memory",
            () => RunProbes(DuelChecks.ScenarioLimits, DuelChecks.MatchStorageLimits)),
        new("HISTORY_HOST", Policy.PrivateHost, "network combat", () => DuelChecks.HistoryHost(Host)),
        new("RECORDED_PAIR", Policy.PrivateHost, "network", () => RecordedPair.Run(Host)),
        new("SAVE_HOST", Policy.PrivateHost, "network", () => SaveHostChecks.Run(Host)),
        new("DRILL", Policy.NativeDrill, "movement network", DrillScenarios.Run),
        new("DRILL_MANAGED", Policy.ManagedDrill, "movement", DrillScenarios.Managed),
        new("ROLE_HOST", Policy.Host, "network", () => NetworkChecks.RoleHost(Host)),
        new("RIDGE_ROLES", Policy.Managed, "harvest production construction bridges research grid", () => RunProbes(DuelChecks.FieldReports, DuelChecks.SpecialistSettings, DuelChecks.TacticalIntegration,
                DuelChecks.ConvoyChecks, DuelChecks.CustodianServices, DuelChecks.FarShoreServices,
                DuelChecks.IndustrialHarvest, DuelChecks.SpecialistBridges, DuelChecks.LandmarkChecks,
                DuelChecks.FabricationChecks, DuelChecks.BayTraffic,
                DuelChecks.Endings, DuelChecks.DecisionOrder, DuelChecks.ReactionCadence,
                DuelChecks.PowerCut, DuelChecks.ScoutOrders, DuelChecks.RaidRecovery)),
        new("RIDGE_OPENINGS", Policy.Managed, "movement coast", () => RunProbes(DuelChecks.FactionOpponent, DuelChecks.CoastExpedition)),
        new("OUTPOST", Policy.Managed, "construction", DuelChecks.OutpostChecks),
        new("BOARD_LIBRARY", Policy.Managed, "coast movement harvest production bridges", () => RunProbes(DuelChecks.BoardLibraryChecks, DuelChecks.ShoreAgreement, DuelChecks.CarryingChecks)),
        new("OPPOSED_COAST", Policy.Managed, "coast combat", DuelChecks.OpposedCoast),
        new("COAST_EXPEDITION", Policy.Managed, "coast", DuelChecks.CoastExpedition),
        new("COAST_OPENING", Policy.Managed, "coast", DuelChecks.CoastOpening),
        new("ESTUARY", Policy.Managed, "coast harvest landing movement", () => RunProbes(Estuary, DuelChecks.RidgeAdminV2)),
        new("ESTUARY_HOST", Policy.Host, "coast network", () => NetworkChecks.CoastHost(Host)),
        new("SITING_HOST", Policy.Host, "construction network", NetworkChecks.FreeHost),
        new("SITING", Policy.Managed, "construction", () => RunProbes(DuelChecks.RidgeAdminV2, DuelChecks.SiteTrial, DuelChecks.WatchParity)),
        new("TRAIL", Policy.Managed, "movement", () => RunProbes(DuelChecks.RidgeAdminV2, DuelChecks.TrailChecks)),
        new("TRAIL_HOST", Policy.Host, "movement network", () => NetworkChecks.LiveCrossings(Host)),
        new("FRONTIER", Policy.Host, "movement network combat", () => { NetworkChecks.Frontier(Host); DuelChecks.FrontierArea(); DuelChecks.FrontierRoutes(); DuelChecks.WatchPressure(); DuelChecks.WatchParity(); }),
        new("REACH", Policy.Managed, "movement", DuelChecks.ReachChecks),
        new("TACTICS", Policy.Managed, "supply jamming", () => RunProbes(DuelChecks.DetectorService, DuelChecks.Woodland, DuelChecks.BrokenSupply)),
        new("STANDARD", Policy.Managed, "movement", DuelChecks.StandardChecks),
        new("RIDGE_SCENARIOS", Policy.Managed, "combat research supply", () => RunProbes(NetworkChecks.DeadPosition, DuelChecks.RidgeFocus)),
        new("RIDGE_FOCUS", Policy.Host, "movement coast landing supply network", () => RunProbes(Estuary, DuelChecks.SiteTrial, DuelChecks.ReachChecks, DuelChecks.RidgeFocus, NetworkChecks.Run)),
        new("ROLE_SURVEY", Policy.Managed, "construction", NetworkChecks.RoleSurvey),
        new("RIDGE_MANAGED", Policy.Managed, "construction production combat death repair capture jamming supply salvage engineering bridges shelter grid research movement", () => RunProbes(DuelChecks.RidgeFocus, DuelChecks.SiteTrial, DuelChecks.ReachChecks, DuelChecks.FrontierArea, DuelChecks.FrontierRoutes, DuelChecks.WatchPressure, DuelChecks.WatchParity)),
        new("DUEL_MANAGED", Policy.Managed, "movement harvest alloy rare construction production research combat death repair capture jamming supply salvage engineering bridges shelter grid", DuelChecks.Run),
        new("LAYOUT", Policy.Managed, "interface", LayoutChecks.Run),
        new("NETWORK", Policy.Host, "network", NetworkChecks.Run),
        new("HOST_CADENCE", Policy.Managed, "network movement combat bridges", DuelChecks.HostCadenceChecks),
    };

    private static readonly System.Collections.Generic.Dictionary<string, Entry> Selectors =
        Suites.ToDictionary(item => item.Key, StringComparer.Ordinal);

    internal static Entry Resolve(string name) => Selectors.TryGetValue(name, out var item)
        ? item : throw new ArgumentException("Unknown scenario suite " + name);

    private static bool pairedScale;
    private static string? stageOpenings;
    private static string OpeningControls() => ScenarioFiles.Hash(System.Text.Encoding.UTF8.GetBytes(
        ScenarioFiles.Json(new { controls = ScenarioCommand.Controls(), runtime = Environment.Version.ToString(),
            candidates = Environment.GetEnvironmentVariables().Keys.Cast<string>()
                .Where(k => k.StartsWith("CROSSING_CANDIDATE_", StringComparison.Ordinal))
                .OrderBy(k => k, StringComparer.Ordinal).Select(k => new { key = k, value = Environment.GetEnvironmentVariable(k) }),
            workers = Environment.ProcessorCount,
            rules = RidgeConfig.Standard.Digest, architecture = System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture })));

    private static void Scale()
    {
        Action[] probes = { DuelChecks.ScaleOpenings, DuelChecks.OpeningDeliveries,
            DuelChecks.IndustrialHarvest, DuelChecks.ScaleGeometryChecks, DuelChecks.ScaleCollisionChecks,
            DuelChecks.ScaleCombat, DuelChecks.IntentChecks, DuelChecks.OrderChecks, DuelChecks.ScaleIndustrialChecks,
            DuelChecks.RidgeScaledBridgeChecks, DuelChecks.ScaledCapacityChecks, DuelChecks.ScaleWire,
            DuelChecks.ScaleScenery, DuelChecks.ScaleSea, DuelChecks.ScaleLens, DuelChecks.RidgeScaleResolutionChecks, DuelChecks.ArmyMoveChecks, DuelChecks.RidgeAuthority,
            DuelChecks.ReceiverChecks, DuelChecks.RidgeKnowledgeChecks, DuelChecks.PowerSettlementChecks, DuelChecks.CandidateChecks, DuelChecks.RidgeNavigationChecks, DuelChecks.RidgeDecisionChecks };
        if (pairedScale || stageOpenings != null)
        {
            string identity = OpeningControls();
            if (stageOpenings != null && stageOpenings != identity)
                throw new InvalidDataException("Stage opening controls differ from the verified batch.");
            Console.WriteLine("OPENINGS shared " + identity);
            Action deliveries = Resolve("SCALE_OPENING").Test;
            if (probes.Count(test => test == deliveries) != 1)
                throw new InvalidDataException("Expected one shared opening probe.");
            probes = probes.Where(test => test != deliveries).ToArray();
        }
        RunProbes(probes);
    }

    internal static void Suite(string name, bool recordedControls = false)
    {
        var group = Resolve(name);
        string key = group.Key;
        string? previous = Environment.GetEnvironmentVariable("CROSSING_RECORD_DIR");
        // A stale shell selector must never shorten NETWORK. Only an explicit
        // regression has already restored the flags that belong to its case.
        const string focus = "CROSSING_RIDGE_FOCUS";
        string? priorFocus = Environment.GetEnvironmentVariable(focus);
        try
        {
            if (string.IsNullOrEmpty(previous)) Environment.SetEnvironmentVariable("CROSSING_RECORD_DIR", ScenarioFiles.Home);
            if (!recordedControls) Environment.SetEnvironmentVariable(focus, key == "RIDGE_FOCUS" ? "1" : null);
            string? openings = key == "SCALE_OPENING" ? OpeningControls() : null;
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

    private static readonly string[] Defaults = { "SCALE", "DUEL_MANAGED", "NETWORK", "LAYOUT", "DRILL" };

    private static void RunDefault(string key)
    {
        Suite(key);
        if (key == "LAYOUT") FilmChecks.Run();
    }

    private static void DefaultChecks(string[] args)
    {
        if (args.Length == 0)
        {
            foreach (string key in Defaults) RunDefault(key);
            return;
        }

        // The private Stage launcher splits only these same defaults. A job
        // must come from this assembly and these effective recording, seed,
        // candidate and runtime controls. Never accept a suite name here.
        string Ticket(string key) => ScenarioFiles.Hash(System.Text.Encoding.UTF8.GetBytes(
            ScenarioFiles.Json(new { key, build = typeof(Checks).Module.ModuleVersionId,
                controls = OpeningControls(), keep = HostRecordings.Keep })));
        var jobs = Defaults.Select(key => new { key, resource = Resolve(key).Execution, ticket = Ticket(key) }).ToArray();
        if (args.Length == 1)
        {
            Console.Write(ScenarioFiles.Json(jobs));
            return;
        }
        var job = jobs.SingleOrDefault(row => row.ticket == args[1]);
        if (job == null || !(args.Length == 2 || args.Length == 3 && job.key == "SCALE"))
            throw new InvalidDataException("Unknown Stage check or changed controls.");
        if (args.Length == 3) stageOpenings = args[2];
        RunDefault(job.key);
        if (Ticket(job.key) != job.ticket) throw new InvalidDataException("Stage controls changed during checks.");
        Console.WriteLine("STAGE verified " + job.key + " " + job.ticket);
    }
}
