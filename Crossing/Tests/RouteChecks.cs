#nullable enable
using System;
using Crossing;

public static class RouteChecks
{
    public static void Run()
    {
        Check(nameof(HiddenUntilContact), HiddenUntilContact);
        Check("Split banks with known detour", () => SplitBanks(Passage.Safe));
        Check("Split banks with uncharted detour", () => SplitBanks(Passage.Unknown));
        Check(nameof(ScoutRestoresRoute), ScoutRestoresRoute);
        Check(nameof(StandingOrderAndRedirection), StandingOrderAndRedirection);
        Check(nameof(InterruptedDetour), InterruptedDetour);
        Check(nameof(StopClearsQueue), StopClearsQueue);
        Check(nameof(GarrisonAndEvacuation), GarrisonAndEvacuation);
        Check(nameof(LossStands), LossStands);
        Check(nameof(PausedOrders), PausedOrders);
        Check(nameof(AutomaticCollapse), AutomaticCollapse);
    }

    private static void Check(string name, Action test)
    {
        test();
        Console.WriteLine($"PASS {name}");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static Drill Create(int army = 12, Passage north = Passage.Safe, int sight = 15500)
        => new Drill(new Rules
        {
            army = army, north = (int)north, sight = sight, impact = 38,
            integrity = 100, spacing = 2100, speed = 4600
        });

    private static void Issue(Drill drill, Command kind, int x = 0, int z = 0, params int[] squads)
        => Require(drill.Accept(new Order(kind, x, z, squads)), $"Rejected {kind} at tick {drill.Tick}");

    private static void Until(Drill drill, Func<bool> done, string expected, int budget = 1800)
    {
        while (!done() && budget-- > 0) drill.Step();
        Require(done(), $"Tick {drill.Tick}: expected {expected}, moving {drill.Moving}, holding {drill.Holding}");
    }

    private static void HiddenUntilContact()
    {
        Drill open = Create(north: Passage.Unknown, sight: 1000);
        Drill broken = Create(north: Passage.Unknown, sight: 1000);
        Issue(broken, Command.Collapse);
        Issue(broken, Command.Collapse);
        Issue(open, Command.Garrison, 0, 0, 0);
        Issue(broken, Command.Garrison, 0, 0, 0);
        // Digest includes the physical gate. Compare observable orders, movement and alerts instead.
        for (int tick = 0; tick < 300 && !broken.KnownDown; tick++)
        {
            Require(broken.WarningCount == 0 && broken.Holding == 0 && broken.Rerouted == 0 &&
                broken.Caught == 0 && broken.Squads[0].Equals(open.Squads[0]), "Unseen collapse leaked");
            for (int i = 0; i < open.Units.Length; i++)
                Require(broken.Units[i].Equals(open.Units[i]), $"Hidden gate changed member {i} before contact");
            open.Step();
            broken.Step();
        }
        Require(broken.SeenAt > 30 && broken.Holding == 12 && broken.WarningCount == 1 &&
            broken.Caught == 0 && broken.North == Passage.Unknown, "Contact failed to stop the squad safely");
        foreach (Walker member in broken.Units)
            Require(member.X <= -Drill.Bank && member.GoalX > Drill.Bank, "Lost the goal or entered the gap");
        Until(open, () => open.Inside == 12, "control group to reach the relay");
    }

    private static void SplitBanks(Passage north)
    {
        Drill drill = Create(24, north, 1000);
        // Exact edge positions, two occupants and a complete squad already on the east bank.
        for (int i = 0; i < drill.Units.Length; i++)
        {
            ref Walker unit = ref drill.Units[i];
            unit.X = unit.PreviousX = i switch
            {
                0 => -2500, 1 => 2500, 2 => -Drill.Bank, 3 => Drill.Bank,
                _ => i < 12 ? -18000 : 18000
            };
            unit.Z = unit.PreviousZ = (i % 4 - 2) * 1800;
        }
        Issue(drill, Command.Garrison, 0, 0, 0, 1);
        var before = (Walker[])drill.Units.Clone();
        Issue(drill, Command.Collapse);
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
        Issue(drill, Command.Collapse);
        Require(outcome == drill.Digest(), "A repeated collapse changed an already resolved incident");
        Until(drill, () => drill.Moving == 0, "all routes to resolve");
        int held = north == Passage.Safe ? 0 : 10;
        Require(drill.Inside == 24 - held && drill.Holding == held &&
            drill.WarningCount == (held == 0 ? 0 : 1), "Mixed-bank survivors or warnings counted incorrectly");
    }

    private static void ScoutRestoresRoute()
    {
        Drill drill = Create(24, Passage.Unknown);
        Issue(drill, Command.Collapse);
        Issue(drill, Command.Garrison, 0, 0, 0);
        Require(drill.Holding == 12 && drill.WarningCount == 1, "Order issued after failure needs a warning");
        int sequence = drill.Squads[0].Sequence;
        Issue(drill, Command.Move, -15000, Drill.NorthZ, 1);
        Until(drill, () => drill.North == Passage.Safe, "scouts to discover the northern crossing");
        Require(drill.Squads[0].Sequence == sequence && drill.Rerouted == 12 && drill.Holding == 0,
            "Failed to resume the original order when the scout reported");
        Until(drill, () => drill.BeaconInside == 12, "shelter after scouting");
    }

    private static void StandingOrderAndRedirection()
    {
        Drill drill = Create();
        Issue(drill, Command.Policy, (int)Policy.Hold, 0, 0);
        Issue(drill, Command.Garrison, 0, 0, 0);
        Issue(drill, Command.Collapse);
        Require(drill.Holding == 12 && drill.WarningCount == 1, "Hold policy ignored a broken route");
        Issue(drill, Command.North, (int)Passage.Closed);
        Issue(drill, Command.North, (int)Passage.Safe);
        Require(drill.Holding == 12 && drill.WarningCount == 1, "Repeated warning or unintended departure");
        Issue(drill, Command.Policy, (int)Policy.Detour, 0, 0);
        Require(drill.Rerouted == 12 && drill.Holding == 0, "Policy change failed to release the squad");
        drill.Step();
        Issue(drill, Command.Move, -34000, 14000, 0);
        Issue(drill, Command.North, (int)Passage.Closed);
        Issue(drill, Command.North, (int)Passage.Safe);
        Until(drill, () => drill.Moving == 0, "superseding west-bank move");
        foreach (Walker w in drill.Units)
            Require(w.X < -Drill.Bank && w.Z > 10000 && w.State == Phase.Idle &&
                w.X == w.GoalX && w.Z == w.GoalZ, "An obsolete route displaced a newer order");
    }

    private static void InterruptedDetour()
    {
        Drill drill = Create();
        Issue(drill, Command.Garrison, 0, 0, 0);
        Issue(drill, Command.Collapse);
        Until(drill, () => Array.Exists(drill.Units, w => w.OnDeck), "detour entry");
        Issue(drill, Command.North, (int)Passage.Closed);
        Require(drill.Holding > 0 && drill.WarningCount == 1 &&
            Array.TrueForAll(drill.Units, w => !w.OnDeck), "Detour closed without safe retrieval and warning");
        Issue(drill, Command.North, (int)Passage.Safe);
        Until(drill, () => drill.Inside == 12, "garrison after reopening");
    }

    private static void StopClearsQueue()
    {
        Drill drill = Create(48);
        Issue(drill, Command.March, drill.Squads.Length);
        Until(drill, () => drill.Waiting > 0, "congestion at the entrance");
        Issue(drill, Command.Stop, 0, 0, 0, 1, 2, 3);
        drill.Step();
        Require(drill.Waiting == 0 && drill.Moving == 0, "Stopped squads still appear in the crossing queue");
    }

    private static void GarrisonAndEvacuation()
    {
        Drill drill = Create();
        Issue(drill, Command.Garrison, 0, 0, 0);
        Until(drill, () => drill.Units[0].OnDeck, "veteran on the bridge");
        Issue(drill, Command.Collapse);
        var rescued = (Walker[])drill.Units.Clone();
        Until(drill, () => drill.Inside == 12, "full garrison");
        var sheltered = (Walker[])drill.Units.Clone();
        Issue(drill, Command.Move, 46000, 12000, 0);
        Until(drill, () => drill.Moving == 0, "evacuation");
        Require(drill.Inside == 0, "Evacuated members retained in garrison count");
        for (int i = 0; i < 12; i++)
        {
            Walker w = drill.Units[i];
            Require(w.History.HasFlag(Record.Deployed | Record.Sheltered | Record.Evacuated | rescued[i].History)
                && w.Health == rescued[i].Health && w.Experience > rescued[i].Experience &&
                w.Experience == sheltered[i].Experience, $"Member {i} lost identity or progression");
        }
        Issue(drill, Command.Garrison, 0, 0, 0);
        Until(drill, () => drill.Inside == 12, "second garrison");
        for (int i = 0; i < 12; i++)
            Require(drill.Units[i].Experience == sheltered[i].Experience, "Repeated shelter granted extra experience");
    }

    private static void LossStands()
    {
        Drill drill = Create();
        drill.Units[0].X = drill.Units[0].PreviousX = 0;
        drill.Units[0].Z = drill.Units[0].PreviousZ = 0;
        Issue(drill, Command.Impact, 100);
        Issue(drill, Command.Garrison, 0, 0, 0);
        Issue(drill, Command.Collapse);
        Issue(drill, Command.Collapse);
        Issue(drill, Command.Integrity, 200);
        Issue(drill, Command.Garrison, 0, 0, 0);
        Until(drill, () => drill.Moving == 0, "survivors to reach the relay");
        Walker casualty = drill.Units[0];
        Require(drill.Caught == 1 && drill.Lost == 1 && drill.Inside == 11 && !casualty.Alive &&
            casualty.Health == 0 && casualty.History.HasFlag(Record.Lost), "Lost member revived or counted twice");
    }

    private static void PausedOrders()
    {
        Drill drill = Create();
        Require(!drill.Accept(new Order(Command.Advance)), "Single stepping must require pause");
        Issue(drill, Command.Pause);
        Walker start = drill.Units[0];
        Issue(drill, Command.Move, -60000, 0, 0);
        Issue(drill, Command.Garrison, 0, 0, 0);
        Require(drill.Units[0].X == start.X && drill.Tick == 0, "Ordering while paused moved the squad");
        Issue(drill, Command.Advance);
        Require(drill.Paused && drill.Tick == 1 && drill.Units[0].X > start.X, "Step ignored the latest order");
        Issue(drill, Command.Pause);
        Until(drill, () => drill.BeaconInside == 12, "garrison after unpausing");
    }

    private static void AutomaticCollapse()
    {
        // Include a partial last squad and both limits of live speed and spacing.
        foreach (int speed in new[] { 1000, 4600, 12000 })
        foreach (int spacing in new[] { 1600, 2600 })
        {
            Drill drill = Create(25);
            Issue(drill, Command.Speed, speed);
            Issue(drill, Command.Spacing, spacing);
            Issue(drill, Command.Replay);
            Until(drill, () => drill.KnownDown, "automatic collapse");
            Require(drill.Caught > 0 && drill.Lost == 0, "Collapse missed the reinforcement column");
            for (int step = 0; step < 4800 && !drill.Complete; step++)
            {
                foreach (Walker w in drill.Units)
                    Require(!w.OnDeck || Math.Abs(w.Z - Drill.NorthZ) <= 5000, "Survivor entered the gap");
                drill.Step();
            }
            Require(drill.Complete && drill.BeaconInside == 12 && drill.Rescued == 13,
                $"Incomplete rescue at speed {speed}, spacing {spacing}");
        }
    }
}
