#nullable enable
using System;
using Crossing;

internal static class CorridorChecks
{
    public static void Run(Rules defaults)
    {
        void Require(bool pass, string detail)
        {
            if (!pass) throw new InvalidOperationException(detail);
        }
        var varied = new Drill(defaults);
        Require(varied.Accept(new Order(Command.Restart, 4000)), "Unable to create mixed deployment");
        Require(varied.Accept(new Order(Command.March, varied.Squads.Length, 1)), "Unable to start mixed goals");
        int expected = 0;
        for (int i = 0; i < varied.Units.Length; i++)
        {
            ref Walker member = ref varied.Units[i];
            bool local = i / Drill.SquadSize % 5 == 4;
            if (local)
            {
                Require(member.GoalX < 0 && member.State == Phase.Arrive &&
                    Math.Abs(member.GoalZ - member.Z) >= 90000, "Missing independent local movement");
            }
            else
            {
                Require(member.GoalX > 0 && member.State == Phase.Approach, "Missing eastward intent");
                expected++;
            }
        }
        varied.Step();
        int changes = 0;
        foreach (Walker member in varied.Units)
            if (member.X != member.PreviousX || member.Z != member.PreviousZ) changes++;
        Require(changes > 0 && varied.Displaced == changes, "Reported motion is not actual displacement");
        varied.Accept(new Order(Command.Collapse));
        Require(varied.Eligible == expected && varied.Rerouted == expected, "Local travel changed after incident");
        varied.Accept(new Order(Command.Restart, 100000));
        varied.Accept(new Order(Command.March, 1));
        Require(varied.Displaced == 0 && varied.Eligible == 0 && varied.Clamped == 0,
            "Stale incident data or formation overflow above 50,000");
        Console.WriteLine("PASS mixed routes, actual movement, incident coverage and 100,000-member deployment");
        var solo = new Drill(defaults);
        solo.Accept(new Order(Command.Replay, 12));
        for (int i = 0; i < 1700 && !solo.Complete; i++) solo.Step();
        Require(solo.Complete && solo.Caught > 0 && solo.KnownDown, "Solo replay must reach the incident");
        Console.WriteLine("PASS one-squad replay");

        var blocked = new Drill(defaults);
        blocked.Accept(new Order(Command.North, (int)Passage.Closed));
        blocked.Accept(new Order(Command.March, 1));
        blocked.Accept(new Order(Command.Collapse));
        Require(blocked.WarningCount == 1 && blocked.Holding == blocked.Units.Length && blocked.AffectedOrders == 1,
            "A shared order must warn once");
        blocked.Accept(new Order(Command.North, (int)Passage.Safe));
        blocked.Accept(new Order(Command.North, (int)Passage.Closed));
        Require(blocked.WarningCount == 1, "Repeating the same incident spammed the commander");
        Console.WriteLine("PASS one incident warning per cohort");

        var reversed = new Drill(defaults);
        reversed.Accept(new Order(Command.Garrison, 0, 0, 0));
        reversed.Units[0].X = 0;
        reversed.Accept(new Order(Command.Move, -30000, 0, 0));
        reversed.Accept(new Order(Command.Collapse));
        Require(reversed.Units[0].X < -Drill.Bank, "Midpoint ties must return to the actual origin");
        Console.WriteLine("PASS midspan reversal");
        var turnaround = new Drill(defaults);
        turnaround.Accept(new Order(Command.Garrison, 0, 0, 0));
        while (!turnaround.Units[0].OnDeck && turnaround.Tick < 260) turnaround.Step();
        Require(turnaround.Units[0].OnDeck, "No turnaround opportunity");
        int experience = turnaround.Units[0].Experience;
        turnaround.Accept(new Order(Command.Move, -42000, 1000, 0));
        for (int i = 0; i < 540 && turnaround.Moving > 0; i++) turnaround.Step();
        Require(turnaround.Units[0].Experience == experience &&
            (turnaround.Units[0].History & Record.Crossed) == 0, "A turn on the bridge counted as crossing");
        Console.WriteLine("PASS no experience from returning to origin");

        int firstWin = solo.SecuredAt;
        solo.Accept(new Order(Command.Move, -43000, 0, 0));
        solo.Step();
        Require(solo.Inside == 11 && solo.Complete && !solo.SafeNow, "Garrison must empty in order");
        for (int i = 0; i < 1800 && solo.Moving > 0; i++) solo.Step();
        Require(solo.Inside == 0 && solo.SecuredAt == firstWin && solo.Moving == 0, "Rescue record changed on evacuation");
        Console.WriteLine("PASS garrison exit order and persistent rescue record");

        var grid = new Drill(defaults);
        grid.Accept(new Order(Command.Restart, 144));
        grid.Accept(new Order(Command.March, grid.Squads.Length));
        int queues = 0;
        for (int tick = 0; tick < 2200 && grid.Moving > 0; tick++)
        {
            grid.Step();
            if (grid.Waiting > 0) queues++;
            for (int i = 0; i < grid.Units.Length; i++)
            {
                ref Walker a = ref grid.Units[i];
                if (!a.OnDeck) continue;
                for (int j = i + 4; j < grid.Units.Length; j += 4)
                {
                    ref Walker b = ref grid.Units[j];
                    if (b.OnDeck) Require(Math.Abs(a.X - b.X) > 1500, "Lane headway lost");
                }
            }
        }
        Require(queues > 0 && grid.Moving == 0 && grid.Waiting == 0 && grid.Rescued == 132,
            "A queued order starved");
        Console.WriteLine("PASS 144 walkers on four lanes with no permanent waits");

        var incident = new Drill(defaults);
        incident.Accept(new Order(Command.Replay));
        for (int t = 0; t < 1000 && !incident.KnownDown; t++) incident.Step();
        for (int i = 0; i < incident.Units.Length; i++)
        for (int j = i + 1; j < incident.Units.Length; j++)
        {
            ref Walker a = ref incident.Units[i];
            ref Walker b = ref incident.Units[j];
            if ((a.History & b.History & Record.Caught) != 0)
                Require(a.X != b.X || a.Z != b.Z, "Two survivors stacked after recovery");
        }
        Console.WriteLine("PASS separate tether landing positions");
    }
}
