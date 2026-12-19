#nullable enable
using System;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Threading;
using Crossing;

internal static class Checks
{
    private static void Require(bool pass, string reason)
    {
        if (!pass) throw new InvalidOperationException(reason);
    }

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
            try { probe(); }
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
        if (Environment.GetEnvironmentVariable("CROSSING_SCENARIOS") == "1")
        {
            RunProbes(MatchSchema.Check, DuelChecks.ActorStateChecks, DuelChecks.OpponentStateChecks,
                DuelChecks.MatchStateChecks, DuelChecks.RecordingChecks,
                DuelChecks.RecordedCrossings, DuelChecks.FactionDenial, DuelChecks.BayTraffic, DuelChecks.PowerCut,
                DuelChecks.ScenarioScriptChecks, DuelChecks.ScenarioUpgradeChecks, DuelChecks.ScenarioCaseChecks);
            return;
        }
        if (Environment.GetEnvironmentVariable("CROSSING_SCENARIO_LIMITS") == "1")
        {
            DuelChecks.ScenarioLimits();
            return;
        }
        if (Environment.GetEnvironmentVariable("CROSSING_RECORDED_PAIR") == "1")
        {
            RecordedPair.Run(Path.GetFullPath("Builds/Host/CrossingServer"));
            return;
        }
        if (Environment.GetEnvironmentVariable("CROSSING_ROLE_HOST") == "1")
        {
            NetworkChecks.RoleHost(Path.GetFullPath("Builds/Host/CrossingServer"));
            return;
        }
        if (Environment.GetEnvironmentVariable("CROSSING_RIDGE_ROLES") == "1")
        {
            RunProbes(DuelChecks.FieldReports, DuelChecks.SpecialistSettings, DuelChecks.TacticalIntegration,
                DuelChecks.ConvoyChecks, DuelChecks.CustodianServices, DuelChecks.FarShoreServices,
                DuelChecks.IndustrialHarvest, DuelChecks.SpecialistBridges, DuelChecks.LandmarkChecks,
                DuelChecks.FabricationChecks, DuelChecks.BayTraffic,
                DuelChecks.Endings, DuelChecks.DecisionOrder, DuelChecks.ReactionCadence,
                DuelChecks.PowerCut, DuelChecks.ScoutOrders, DuelChecks.RaidRecovery);
            return;
        }
        if (Environment.GetEnvironmentVariable("CROSSING_RIDGE_OPENINGS") == "1")
        {
            RunProbes(DuelChecks.FactionOpponent, DuelChecks.CoastExpedition);
            return;
        }
        if (Environment.GetEnvironmentVariable("CROSSING_OUTPOST") == "1")
        {
            DuelChecks.OutpostChecks();
            return;
        }
        if (Environment.GetEnvironmentVariable("CROSSING_BOARD_LIBRARY") == "1")
        {
            DuelChecks.BoardLibraryChecks();
            DuelChecks.ShoreAgreement();
            return;
        }
        if (Environment.GetEnvironmentVariable("CROSSING_OPPOSED_COAST") == "1")
        {
            DuelChecks.OpposedCoast();
            return;
        }
        if (Environment.GetEnvironmentVariable("CROSSING_COAST_EXPEDITION") == "1")
        {
            DuelChecks.CoastExpedition();
            return;
        }
        if (Environment.GetEnvironmentVariable("CROSSING_COAST_OPENING") == "1")
        {
            DuelChecks.CoastOpening();
            return;
        }
        if (Environment.GetEnvironmentVariable("CROSSING_ESTUARY") == "1")
        {
            Estuary();
            DuelChecks.RidgeAdminV2();
            return;
        }
        if (Environment.GetEnvironmentVariable("CROSSING_ESTUARY_HOST") == "1")
        {
            NetworkChecks.CoastHost(Path.GetFullPath("Builds/Host/CrossingServer"));
            return;
        }
        if (Environment.GetEnvironmentVariable("CROSSING_SITING_HOST") == "1")
        {
            NetworkChecks.FreeHost();
            return;
        }
        if (Environment.GetEnvironmentVariable("CROSSING_SITING") == "1")
        {
            DuelChecks.RidgeAdminV2();
            DuelChecks.SiteTrial();
            DuelChecks.WatchParity();
            return;
        }
        if (Environment.GetEnvironmentVariable("CROSSING_TRAIL") == "1")
        {
            DuelChecks.RidgeAdminV2();
            DuelChecks.TrailChecks();
            return;
        }
        if (Environment.GetEnvironmentVariable("CROSSING_TRAIL_HOST") == "1") { NetworkChecks.LiveCrossings(System.IO.Path.GetFullPath("Builds/Host/CrossingServer")); return; }
        if (Environment.GetEnvironmentVariable("CROSSING_FRONTIER") == "1") { NetworkChecks.Frontier(System.IO.Path.GetFullPath("Builds/Host/CrossingServer")); DuelChecks.FrontierArea(); DuelChecks.FrontierRoutes(); DuelChecks.WatchPressure(); DuelChecks.WatchParity(); return; }
        if (Environment.GetEnvironmentVariable("CROSSING_REACH") == "1")
        {
            DuelChecks.ReachChecks();
            return;
        }
        if (Environment.GetEnvironmentVariable("CROSSING_TACTICS") == "1")
        {
            DuelChecks.DetectorService();
            DuelChecks.Woodland();
            DuelChecks.BrokenSupply();
            return;
        }
        if (Environment.GetEnvironmentVariable("CROSSING_STANDARD") == "1") { DuelChecks.StandardChecks(); return; }
        if (Environment.GetEnvironmentVariable("CROSSING_RIDGE_SCENARIOS") == "1")
        {
            NetworkChecks.DeadPosition();
            DuelChecks.RidgeFocus();
            return;
        }
        // The signed-player smoke path exercises the same authority and
        // network fixtures without running unattended matches to completion.
        if (Environment.GetEnvironmentVariable("CROSSING_RIDGE_FOCUS") == "1")
        {
            Estuary();
            DuelChecks.SiteTrial();
            DuelChecks.ReachChecks();
            DuelChecks.RidgeFocus();
            NetworkChecks.Run();
            return;
        }
        DuelChecks.Run();
        NetworkChecks.Run();
        RouteChecks.Run();
        LayoutChecks.Run();
        FilmChecks.Run();
        Rules rules = JsonSerializer.Deserialize<Rules>(File.ReadAllText("Assets/StreamingAssets/field-rules.json"),
            new JsonSerializerOptions { IncludeFields = true }) ?? throw new InvalidDataException();
        Require(rules.Valid, "Editable defaults must be valid.");
        CorridorChecks.Run(rules);
        FormationChecks.Run(rules);
        var drill = new Drill(rules);
        Require(drill.Accept(new Order(Command.Replay)), "Replay not accepted");
        for (int i = 0; i < 1500; i++) drill.Step();
        Require(drill.KnownDown && drill.Caught > 0 && drill.Rerouted > 0, "No witnessed recovery");
        Require(drill.Complete && drill.Holding == 0, "Beacon and convoy did not both reach safety");
        Console.WriteLine($"PASS rescue: {drill.BeaconInside} sheltered, {drill.Rescued} reserves across, {drill.Caught} caught, {drill.Rerouted} rerouted");
        var copy = new Drill(rules);
        copy.Accept(new Order(Command.Replay));
        for (int i = 0; i < 1500; i++) copy.Step();
        Require(copy.Digest() == drill.Digest(), "Replay changed the final state");
        Console.WriteLine("PASS replay determinism");
        foreach (Passage north in Enum.GetValues<Passage>()) CheckLink(rules, north);
    }

    private static void CheckLink(Rules template, Passage north)
    {
        var rules = template.Copy();
        rules.north = (int)north;
        rules.sight = 1000;
        var replica = new Drill(rules);
        var offline = new Drill(rules);
        using var link = new LocalLink(Path.GetFullPath("Builds/Host/CrossingServer"), replica);
        int acknowledgments = 0;
        link.OrderAccepted += order =>
        {
            acknowledgments++;
            Require(acknowledgments == link.Accepted, "An accepted order must be acknowledged exactly once");
            if (order.Kind == Command.Move)
                Require(replica.Squads[order.Squads[0]].X == order.X, "Move acknowledged before replica applied it");
        };

        void WaitUntil(Func<bool> done)
        {
            var timer = Stopwatch.StartNew();
            while (!done())
            {
                link.Pump(replica);
                if (link.Error != null) throw new IOException(link.Error);
                if (timer.ElapsedMilliseconds > 5000) throw new TimeoutException("Server response");
                Thread.Sleep(1);
            }
        }

        WaitUntil(() => link.Ready && replica.Tick > 0);
        Require(link.Submit(new Order(Command.Pause)), "Pause could not be sent");
        Require(acknowledgments == 0, "Local submission cannot acknowledge a server order");
        WaitUntil(() => replica.Paused && link.LastVerifiedTick == replica.Tick);
        while (offline.Tick < replica.Tick) offline.Step();
        offline.Accept(new Order(Command.Pause));
        Require(replica.Digest() == offline.Digest(), "Initial server clock mismatch");
        int responses = link.Accepted;
        int proofs = link.Verified;
        void Send(Order command)
        {
            Require(offline.Accept(command), "Offline rejected " + command.Kind);
            Require(link.Submit(command), "Failed to submit " + command.Kind);
            responses++;
            proofs++;
        }
        void Verify()
        {
            WaitUntil(() => link.Accepted == responses && link.Verified == proofs);
            Require(acknowledgments == responses, "Wrong server acknowledgment count");
            Require(replica.Digest() == offline.Digest(), $"Server disagrees with offline at {offline.Tick}");
        }
        link.Submit(new Order(Command.Move, 0, 0, 0));
        link.Submit(new Order(Command.Move, int.MinValue, 0, 0));
        link.Submit(new Order(Command.Stop, 0, 0, 42));
        WaitUntil(() => link.Rejected == 3);
        Require(acknowledgments == 1, "Rejected server order produced a successful acknowledgment");
        Send(new Order(Command.Collapse));
        Verify();
        Require(!replica.KnownDown && replica.WarningCount == 0, "Hidden state leaked to observer");
        Send(new Order(Command.Garrison, 0, 0, 0));
        Send(new Order(Command.Dispatch));
        for (int block = 0; block < 12; block++)
        {
            for (int i = 0; i < 40; i++) Send(new Order(Command.Advance));
            Verify();
            if (block == 3)
            {
                Require(replica.KnownDown, "Contact failed to reveal bridge");
                Require(north == Passage.Safe ? replica.Holding == 0 : replica.Holding > 0,
                    "Incorrect rerouting decision");
                Send(new Order(Command.Move, -39000, 4000, 1));
                Send(new Order(Command.North, (int)Passage.Safe));
                Send(new Order(Command.Speed, 9800));
            }
        }
        Require(replica.BeaconInside == 12 && replica.Units[12].X < -Drill.Bank, "Superseding order lost");
        Send(new Order(Command.Replay));
        WaitUntil(() => replica.Generation == 2 && link.Verified >= proofs);
        Console.WriteLine($"PASS server {north}: {link.Verified} verified checkpoints, {link.Rejected} invalid orders rejected");
        link.Dispose();
        link.Dispose();
        try
        {
            using Process server = Process.GetProcessById(link.ServerPid);
            Require(server.HasExited, "Server still running after disposal");
        }
        catch (ArgumentException) { }
    }
}
