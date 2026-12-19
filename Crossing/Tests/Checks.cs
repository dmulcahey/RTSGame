#nullable enable
using System;
using System.IO;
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
        if (args.Length > 0)
        {
            if (args[0] != "scenario") throw new ArgumentException("Expected scenario command.");
            Environment.ExitCode = ScenarioCommand.Run(args[1..]);
            return;
        }
        // Keep all pre-existing environment entry points and their priority.
        foreach (var group in Suites)
            if (Environment.GetEnvironmentVariable("CROSSING_" + group.Key) == "1")
            {
                Suite(group.Key);
                return;
            }
        DefaultChecks();
    }

    private static string Host => Path.GetFullPath("Builds/Host/CrossingServer");
    internal static readonly (string Key, Action Test)[] Suites =
    {
        ("WATCH_PRESSURE", DuelChecks.WatchPressure),
        ("SCALE_OPENING", DuelChecks.OpeningDeliveries),
        ("SCALE_HARVEST", DuelChecks.ScaleHarvest),
        ("SCALE", () => RunProbes(DuelChecks.ScaleOpenings, DuelChecks.OpeningDeliveries,
            DuelChecks.ScaleHarvest, DuelChecks.ScaleGeometryChecks, DuelChecks.ScaleCollisionChecks,
            DuelChecks.ScaleCombat, DuelChecks.IntentChecks, DuelChecks.ScaleIndustrialChecks,
            DuelChecks.RidgeScaledBridgeChecks, DuelChecks.ScaledCapacityChecks, DuelChecks.ScaleWire,
            DuelChecks.ScaleScenery, DuelChecks.ScaleSea, DuelChecks.ScaleLens)),
        ("SCENARIOS", () => RunProbes(MatchSchema.Check, DuelChecks.ActorStateChecks, DuelChecks.OpponentStateChecks,
                DuelChecks.MatchStateChecks, DuelChecks.RecordingChecks,
                DuelChecks.RecordedCrossings, DuelChecks.FactionDenial, DuelChecks.BayTraffic, DuelChecks.PowerCut,
                DuelChecks.ScenarioScriptChecks, DuelChecks.ScenarioUpgradeChecks, DuelChecks.ScenarioCaseChecks, ScenarioHarnessChecks.Run,
                DuelChecks.ReplayWatchChecks, DuelChecks.MatchLibraryChecks)),
        ("SCENARIO_LIMITS", DuelChecks.ScenarioLimits),
        ("RECORDED_PAIR", () => RecordedPair.Run(Host)),
        ("SAVE_HOST", () => SaveHostChecks.Run(Host)),
        ("DRILL", DrillScenarios.Run),
        ("DRILL_MANAGED", DrillScenarios.Managed),
        ("ROLE_HOST", () => NetworkChecks.RoleHost(Host)),
        ("RIDGE_ROLES", () => RunProbes(DuelChecks.FieldReports, DuelChecks.SpecialistSettings, DuelChecks.TacticalIntegration,
                DuelChecks.ConvoyChecks, DuelChecks.CustodianServices, DuelChecks.FarShoreServices,
                DuelChecks.IndustrialHarvest, DuelChecks.SpecialistBridges, DuelChecks.LandmarkChecks,
                DuelChecks.FabricationChecks, DuelChecks.BayTraffic,
                DuelChecks.Endings, DuelChecks.DecisionOrder, DuelChecks.ReactionCadence,
                DuelChecks.PowerCut, DuelChecks.ScoutOrders, DuelChecks.RaidRecovery)),
        ("RIDGE_OPENINGS", () => RunProbes(DuelChecks.FactionOpponent, DuelChecks.CoastExpedition)),
        ("OUTPOST", DuelChecks.OutpostChecks),
        ("BOARD_LIBRARY", () => RunProbes(DuelChecks.BoardLibraryChecks, DuelChecks.ShoreAgreement)),
        ("OPPOSED_COAST", DuelChecks.OpposedCoast),
        ("COAST_EXPEDITION", DuelChecks.CoastExpedition),
        ("COAST_OPENING", DuelChecks.CoastOpening),
        ("ESTUARY", () => RunProbes(Estuary, DuelChecks.RidgeAdminV2)),
        ("ESTUARY_HOST", () => NetworkChecks.CoastHost(Host)),
        ("SITING_HOST", NetworkChecks.FreeHost),
        ("SITING", () => RunProbes(DuelChecks.RidgeAdminV2, DuelChecks.SiteTrial, DuelChecks.WatchParity)),
        ("TRAIL", () => RunProbes(DuelChecks.RidgeAdminV2, DuelChecks.TrailChecks)),
        ("TRAIL_HOST", () => NetworkChecks.LiveCrossings(Host)),
        ("FRONTIER", () => { NetworkChecks.Frontier(Host); DuelChecks.FrontierArea(); DuelChecks.FrontierRoutes(); DuelChecks.WatchPressure(); DuelChecks.WatchParity(); }),
        ("REACH", DuelChecks.ReachChecks),
        ("TACTICS", () => RunProbes(DuelChecks.DetectorService, DuelChecks.Woodland, DuelChecks.BrokenSupply)),
        ("STANDARD", DuelChecks.StandardChecks),
        ("RIDGE_SCENARIOS", () => RunProbes(NetworkChecks.DeadPosition, DuelChecks.RidgeFocus)),
        ("RIDGE_FOCUS", () => RunProbes(Estuary, DuelChecks.SiteTrial, DuelChecks.ReachChecks, DuelChecks.RidgeFocus, NetworkChecks.Run)),
        ("ROLE_SURVEY", NetworkChecks.RoleSurvey),
        ("RIDGE_MANAGED", () => RunProbes(DuelChecks.RidgeFocus, DuelChecks.SiteTrial, DuelChecks.ReachChecks, DuelChecks.FrontierArea, DuelChecks.FrontierRoutes, DuelChecks.WatchPressure, DuelChecks.WatchParity)),
        ("DUEL_MANAGED", DuelChecks.Run),
        ("LAYOUT", LayoutChecks.Run),
        ("NETWORK", NetworkChecks.Run),
    };

    internal static void Suite(string key)
    {
        var group = Array.Find(Suites, g => g.Key == key);
        if (group.Test == null) throw new ArgumentException("Unknown scenario suite " + key);
        string? previous = Environment.GetEnvironmentVariable("CROSSING_RECORD_DIR");
        string flag = "CROSSING_" + key;
        string? priorFlag = Environment.GetEnvironmentVariable(flag);
        try
        {
            if (string.IsNullOrEmpty(previous)) Environment.SetEnvironmentVariable("CROSSING_RECORD_DIR", ScenarioFiles.Home);
            Environment.SetEnvironmentVariable(flag, "1");
            Scenario.Run(key, group.Test, "Tools/scenario.sh suite " + key);
        }
        finally
        {
            Environment.SetEnvironmentVariable("CROSSING_RECORD_DIR", previous);
            Environment.SetEnvironmentVariable(flag, priorFlag);
        }
    }

    private static void DefaultChecks()
    {
        Suite("SCALE");
        Suite("DUEL_MANAGED");
        Suite("NETWORK");
        LayoutChecks.Run();
        FilmChecks.Run();
        Suite("DRILL");
    }
}
