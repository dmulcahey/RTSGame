#nullable enable
using System;
using Crossing;
using static DrillScenarios;

internal static class CorridorChecks
{
    public static void Run(Rules defaults)
    {
        DrillCase.Check(nameof(Mixed), run => Mixed(run, defaults));
        DrillCase.Check(nameof(Solo), run => Solo(run, defaults));
        DrillCase.Check(nameof(Warning), run => Warning(run, defaults));
        DrillCase.Check(nameof(Reversal), run => Reversal(run, defaults));
        DrillCase.Check(nameof(Turnaround), run => Turnaround(run, defaults));
        DrillCase.Check(nameof(Lanes), run => Lanes(run, defaults));
        DrillCase.Check(nameof(Incident), run => Incident(run, defaults));
    }

    private static void Mixed(DrillCase run, Rules defaults)
    {
        var varied = run.Open(defaults);
        run.Issue(varied, Command.Restart, 4000);
        run.Issue(varied, Command.March, varied.Squads.Length, 1);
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
        run.Step(varied);
        int changes = 0;
        foreach (Walker member in varied.Units)
            if (member.X != member.PreviousX || member.Z != member.PreviousZ) changes++;
        Require(changes > 0 && varied.Displaced == changes, "Reported motion is not actual displacement");
        run.Issue(varied, Command.Collapse);
        Require(varied.Eligible == expected && varied.Rerouted == expected, "Local travel changed after incident");
        run.Issue(varied, Command.Restart, 100000);
        run.Issue(varied, Command.March, 1);
        Require(varied.Displaced == 0 && varied.Eligible == 0 && varied.Clamped == 0,
            "Stale incident data or formation overflow above 50,000");
        Console.WriteLine("PASS mixed routes, actual movement, incident coverage and 100,000-member deployment");
    }

    private static void Solo(DrillCase run, Rules defaults)
    {
        var solo = run.Open(defaults);
        run.Issue(solo, Command.Replay, 12);
        run.Until(solo, () => solo.Complete, "solo replay", 1700);
        Require(solo.Complete && solo.Caught > 0 && solo.KnownDown, "Solo replay must reach the incident");
        Console.WriteLine("PASS one-squad replay");

        int firstWin = solo.SecuredAt;
        run.Issue(solo, Command.Move, -43000, 0, 0);
        run.Step(solo);
        Require(solo.Inside == 11 && solo.Complete && !solo.SafeNow, "Garrison must empty in order");
        run.Until(solo, () => solo.Moving == 0, "solo evacuation");
        Require(solo.Inside == 0 && solo.SecuredAt == firstWin && solo.Moving == 0, "Rescue record changed on evacuation");
        Console.WriteLine("PASS garrison exit order and persistent rescue record");
    }

    private static void Warning(DrillCase run, Rules defaults)
    {
        var blocked = run.Open(defaults);
        run.Issue(blocked, Command.North, (int)Passage.Closed);
        run.Issue(blocked, Command.March, 1);
        run.Issue(blocked, Command.Collapse);
        Require(blocked.WarningCount == 1 && blocked.Holding == blocked.Units.Length && blocked.AffectedOrders == 1,
            "A shared order must warn once");
        run.Issue(blocked, Command.North, (int)Passage.Safe);
        run.Issue(blocked, Command.North, (int)Passage.Closed);
        Require(blocked.WarningCount == 1, "Repeating the same incident spammed the commander");
        run.Issue(blocked, Command.Garrison, 0, 0, 0);
        Require(blocked.WarningCount == 2, "A distinct order must retain its own warning");
        run.Issue(blocked, Command.Restart);
        Require(blocked.WarningCount == 0, "Warnings survived a restart");
        run.Issue(blocked, Command.March, 1);
        run.Issue(blocked, Command.Collapse);
        Require(blocked.WarningCount == 1, "New generation inherited a duplicate order");
        Console.WriteLine("PASS one incident warning per cohort");
    }

    private static void Reversal(DrillCase run, Rules defaults)
    {
        var reversed = run.Open(defaults);
        run.Issue(reversed, Command.Garrison, 0, 0, 0);
        Walker before = reversed.Units[0];
        run.Stage(reversed, new DrillCase.Placement(0, 0, before.Z, before.PreviousX, before.PreviousZ));
        run.Issue(reversed, Command.Move, -30000, 0, 0);
        run.Issue(reversed, Command.Collapse);
        Require(reversed.Units[0].X < -Drill.Bank, "Midpoint ties must return to the actual origin");
        Console.WriteLine("PASS midspan reversal");
    }

    private static void Turnaround(DrillCase run, Rules defaults)
    {
        var turnaround = run.Open(defaults);
        run.Issue(turnaround, Command.Garrison, 0, 0, 0);
        run.Until(turnaround, () => turnaround.Units[0].OnDeck, "turnaround opportunity", 260);
        Require(turnaround.Units[0].OnDeck, "No turnaround opportunity");
        int experience = turnaround.Units[0].Experience;
        run.Issue(turnaround, Command.Move, -42000, 1000, 0);
        run.Until(turnaround, () => turnaround.Moving == 0, "return to origin", 540);
        Require(turnaround.Units[0].Experience == experience &&
            (turnaround.Units[0].History & Record.Crossed) == 0, "A turn on the bridge counted as crossing");
        Console.WriteLine("PASS no experience from returning to origin");
    }

    private static void Lanes(DrillCase run, Rules defaults)
    {
        var grid = run.Open(defaults);
        run.Issue(grid, Command.Restart, 144);
        run.Issue(grid, Command.March, grid.Squads.Length);
        int queues = 0;
        for (int tick = 0; tick < 2200 && grid.Moving > 0; tick++)
        {
            run.Step(grid);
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
    }

    private static void Incident(DrillCase run, Rules defaults)
    {
        var incident = run.Open(defaults);
        run.Issue(incident, Command.Replay);
        run.Until(incident, () => incident.KnownDown, "recovery incident", 1000);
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
