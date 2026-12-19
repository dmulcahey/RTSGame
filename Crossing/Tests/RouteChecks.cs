#nullable enable
using System;
using Crossing;
using static DrillScenarios;

public static class RouteChecks
{
    public static void Run()
    {
        Check(nameof(HiddenUntilContact), HiddenUntilContact);
        Check("Split banks with known detour", run => SplitBanks(run, Passage.Safe));
        Check("Split banks with uncharted detour", run => SplitBanks(run, Passage.Unknown));
        Check(nameof(ScoutRestoresRoute), ScoutRestoresRoute);
        Check(nameof(StandingOrderAndRedirection), StandingOrderAndRedirection);
        Check(nameof(InterruptedDetour), InterruptedDetour);
        Check(nameof(StopClearsQueue), StopClearsQueue);
        Check(nameof(GarrisonAndEvacuation), GarrisonAndEvacuation);
        Check(nameof(LossStands), LossStands);
        Check(nameof(PausedOrders), PausedOrders);
        // A partial last squad at both limits of live speed and spacing.
        foreach (int speed in new[] { 1000, 4600, 12000 })
        foreach (int spacing in new[] { 1600, 2600 })
            Check($"AutomaticCollapse {speed}/{spacing}", run => AutomaticCollapse(run, speed, spacing));
    }

    private static void Check(string name, Action<DrillCase> test)
    {
        DrillCase.Check(name, test);
        Console.WriteLine($"PASS {name}");
    }

    private static Drill Create(DrillCase run, int army = 12, Passage north = Passage.Safe, int sight = 15500)
        => run.Open(new Rules
        {
            army = army, north = (int)north, sight = sight, impact = 38,
            integrity = 100, spacing = 2100, speed = 4600
        });

    private static void HiddenUntilContact(DrillCase run)
    {
        Drill open = Create(run, north: Passage.Unknown, sight: 1000);
        Drill broken = Create(run, north: Passage.Unknown, sight: 1000);
        run.Issue(broken, Command.Collapse);
        run.Issue(broken, Command.Collapse);
        run.Issue(open, Command.Garrison, 0, 0, 0);
        run.Issue(broken, Command.Garrison, 0, 0, 0);
        // Digest includes the physical gate. Compare observable orders, movement and alerts instead.
        for (int tick = 0; tick < 300 && !broken.KnownDown; tick++)
        {
            Require(broken.WarningCount == 0 && broken.Holding == 0 && broken.Rerouted == 0 &&
                broken.Caught == 0 && broken.Squads[0].Equals(open.Squads[0]), "Unseen collapse leaked");
            for (int i = 0; i < open.Units.Length; i++)
                Require(broken.Units[i].Equals(open.Units[i]), $"Hidden gate changed member {i} before contact");
            run.Step(open);
            run.Step(broken);
        }
        Require(broken.SeenAt > 30 && broken.Holding == 12 && broken.WarningCount == 1 &&
            broken.Caught == 0 && broken.North == Passage.Unknown, "Contact failed to stop the squad safely");
        foreach (Walker member in broken.Units)
            Require(member.X <= -Drill.Bank && member.GoalX > Drill.Bank, "Lost the goal or entered the gap");
        run.Until(open, () => open.Inside == 12, "control group to reach the relay");
    }

    private static void SplitBanks(DrillCase run, Passage north)
    {
        Drill drill = Create(run, 24, north, 1000);
        // Exact edge positions, two occupants and a complete squad already on the east bank.
        for (int i = 0; i < drill.Units.Length; i++)
        {
            int x = i switch
            {
                0 => -2500, 1 => 2500, 2 => -Drill.Bank, 3 => Drill.Bank,
                _ => i < 12 ? -18000 : 18000
            };
            int z = (i % 4 - 2) * 1800;
            run.Stage(drill, new DrillCase.Placement(i, x, z, x, z));
        }
        run.Issue(drill, Command.Garrison, 0, 0, 0, 1);
        var before = (Walker[])drill.Units.Clone();
        run.Issue(drill, Command.Collapse);
        Require(drill.Caught == 2 && drill.Lost == 0 && drill.AffectedOrders == 1, "Wrong incident accounting");
        for (int i = 0; i < before.Length; i++)
        {
            Walker after = drill.Units[i];
            bool occupant = i < 2;
            Require(!after.OnDeck && Math.Sign(before[i].X) == Math.Sign(after.X), "Wrong retrieval bank");
            Require((after.Health < before[i].Health) == occupant &&
                after.History.HasFlag(Record.Caught) == occupant, $"Incorrect impact for member {i}");
            if (before[i].X >= Drill.Bank)
                Require(before[i].Equals(after), $"Member {i} on the far bank was diverted");
            if (before[i].X > 0) continue;
            Require(north == Passage.Safe
                ? after.State == Phase.Approach && after.CorridorZ == Drill.NorthZ
                : after.State == Phase.Holding, $"Wrong western route for member {i}");
        }
        ulong outcome = drill.Digest();
        run.Issue(drill, Command.Collapse);
        Require(outcome == drill.Digest(), "A repeated collapse changed an already resolved incident");
        run.Until(drill, () => drill.Moving == 0, "all routes to resolve");
        int held = north == Passage.Safe ? 0 : 10;
        Require(drill.Inside == 24 - held && drill.Holding == held &&
            drill.WarningCount == (held == 0 ? 0 : 1), "Mixed-bank survivors or warnings counted incorrectly");
    }

    private static void ScoutRestoresRoute(DrillCase run)
    {
        Drill drill = Create(run, 24, Passage.Unknown);
        run.Issue(drill, Command.Collapse);
        run.Issue(drill, Command.Garrison, 0, 0, 0);
        Require(drill.Holding == 12 && drill.WarningCount == 1, "Order issued after failure needs a warning");
        int sequence = drill.Squads[0].Sequence;
        run.Issue(drill, Command.Move, -15000, Drill.NorthZ, 1);
        run.Until(drill, () => drill.North == Passage.Safe, "scouts to discover the northern crossing");
        Require(drill.Squads[0].Sequence == sequence && drill.Rerouted == 12 && drill.Holding == 0,
            "Failed to resume the original order when the scout reported");
        run.Until(drill, () => drill.BeaconInside == 12, "shelter after scouting");
    }

    private static void StandingOrderAndRedirection(DrillCase run)
    {
        Drill drill = Create(run);
        run.Issue(drill, Command.Policy, (int)Policy.Hold, 0, 0);
        run.Issue(drill, Command.Garrison, 0, 0, 0);
        run.Issue(drill, Command.Collapse);
        Require(drill.Holding == 12 && drill.WarningCount == 1, "Hold policy ignored a broken route");
        run.Issue(drill, Command.North, (int)Passage.Closed);
        run.Issue(drill, Command.North, (int)Passage.Safe);
        Require(drill.Holding == 12 && drill.WarningCount == 1, "Repeated warning or unintended departure");
        run.Issue(drill, Command.Policy, (int)Policy.Detour, 0, 0);
        Require(drill.Rerouted == 12 && drill.Holding == 0, "Policy change failed to release the squad");
        run.Step(drill);
        run.Issue(drill, Command.Move, -34000, 14000, 0);
        run.Issue(drill, Command.North, (int)Passage.Closed);
        run.Issue(drill, Command.North, (int)Passage.Safe);
        run.Until(drill, () => drill.Moving == 0, "superseding west-bank move");
        foreach (Walker w in drill.Units)
            Require(w.X < -Drill.Bank && w.Z > 10000 && w.State == Phase.Idle &&
                w.X == w.GoalX && w.Z == w.GoalZ, "An obsolete route displaced a newer order");
    }

    private static void InterruptedDetour(DrillCase run)
    {
        Drill drill = Create(run);
        run.Issue(drill, Command.Garrison, 0, 0, 0);
        run.Issue(drill, Command.Collapse);
        run.Until(drill, () => Array.Exists(drill.Units, w => w.OnDeck), "detour entry");
        run.Issue(drill, Command.North, (int)Passage.Closed);
        Require(drill.Holding > 0 && drill.WarningCount == 1 &&
            Array.TrueForAll(drill.Units, w => !w.OnDeck), "Detour closed without safe retrieval and warning");
        run.Issue(drill, Command.North, (int)Passage.Safe);
        run.Until(drill, () => drill.Inside == 12, "garrison after reopening");
    }

    private static void StopClearsQueue(DrillCase run)
    {
        Drill drill = Create(run, 48);
        run.Issue(drill, Command.March, drill.Squads.Length);
        run.Until(drill, () => drill.Waiting > 0, "congestion at the entrance");
        run.Issue(drill, Command.Stop, 0, 0, 0, 1, 2, 3);
        run.Step(drill);
        Require(drill.Waiting == 0 && drill.Moving == 0, "Stopped squads still appear in the crossing queue");
    }

    private static void GarrisonAndEvacuation(DrillCase run)
    {
        Drill drill = Create(run);
        run.Issue(drill, Command.Garrison, 0, 0, 0);
        run.Until(drill, () => drill.Units[0].OnDeck, "veteran on the bridge");
        run.Issue(drill, Command.Collapse);
        var rescued = (Walker[])drill.Units.Clone();
        run.Until(drill, () => drill.Inside == 12, "full garrison");
        var sheltered = (Walker[])drill.Units.Clone();
        run.Issue(drill, Command.Move, 46000, 12000, 0);
        run.Until(drill, () => drill.Moving == 0, "evacuation");
        Require(drill.Inside == 0, "Evacuated members retained in garrison count");
        for (int i = 0; i < 12; i++)
        {
            Walker w = drill.Units[i];
            Require(w.History.HasFlag(Record.Deployed | Record.Sheltered | Record.Evacuated | rescued[i].History)
                && w.Health == rescued[i].Health && w.Experience > rescued[i].Experience &&
                w.Experience == sheltered[i].Experience, $"Member {i} lost identity or progression");
        }
        run.Issue(drill, Command.Garrison, 0, 0, 0);
        run.Until(drill, () => drill.Inside == 12, "second garrison");
        for (int i = 0; i < 12; i++)
            Require(drill.Units[i].Experience == sheltered[i].Experience, "Repeated shelter granted extra experience");
    }

    private static void LossStands(DrillCase run)
    {
        Drill drill = Create(run);
        run.Stage(drill, new DrillCase.Placement(0, 0, 0, 0, 0));
        run.Issue(drill, Command.Impact, 100);
        run.Issue(drill, Command.Garrison, 0, 0, 0);
        run.Issue(drill, Command.Collapse);
        run.Issue(drill, Command.Collapse);
        run.Issue(drill, Command.Integrity, 200);
        run.Issue(drill, Command.Garrison, 0, 0, 0);
        run.Until(drill, () => drill.Moving == 0, "survivors to reach the relay");
        Walker casualty = drill.Units[0];
        Require(drill.Caught == 1 && drill.Lost == 1 && drill.Inside == 11 && !casualty.Alive &&
            casualty.Health == 0 && casualty.History.HasFlag(Record.Lost), "Lost member revived or counted twice");
    }

    private static void PausedOrders(DrillCase run)
    {
        Drill drill = Create(run);
        Require(!run.Accept(drill, new Order(Command.Advance)), "Single stepping must require pause");
        run.Issue(drill, Command.Pause);
        Walker start = drill.Units[0];
        run.Issue(drill, Command.Move, -60000, 0, 0);
        run.Issue(drill, Command.Garrison, 0, 0, 0);
        Require(drill.Units[0].X == start.X && drill.Tick == 0, "Ordering while paused moved the squad");
        run.Issue(drill, Command.Advance);
        Require(drill.Paused && drill.Tick == 1 && drill.Units[0].X > start.X, "Step ignored the latest order");
        run.Issue(drill, Command.Pause);
        run.Until(drill, () => drill.BeaconInside == 12, "garrison after unpausing");
    }

    private static void AutomaticCollapse(DrillCase run, int speed, int spacing)
    {
        Drill drill = Create(run, 25);
        run.Issue(drill, Command.Speed, speed);
        run.Issue(drill, Command.Spacing, spacing);
        run.Issue(drill, Command.Replay);
        run.Until(drill, () => drill.KnownDown, "automatic collapse");
        Require(drill.Caught > 0 && drill.Lost == 0, "Collapse missed the reinforcement column");
        for (int step = 0; step < 4800 && !drill.Complete; step++)
        {
            foreach (Walker w in drill.Units)
                Require(!w.OnDeck || Math.Abs(w.Z - Drill.NorthZ) <= 5000, "Survivor entered the gap");
            run.Step(drill);
        }
        Require(drill.Complete && drill.BeaconInside == 12 && drill.Rescued == 13,
            $"Incomplete rescue at speed {speed}, spacing {spacing}");
    }
}
