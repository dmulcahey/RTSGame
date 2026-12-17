#nullable enable
using System;
using Crossing;

internal static class FormationChecks
{
    public static void Run(Rules defaults)
    {
        static void Require(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }

        const int n = Drill.SquadSize;
        var rules = defaults.Copy();
        rules.spacing = 2100;
        var drill = new Drill(rules);
        Require(drill.Accept(new Order(Command.Replay, 4 * n)), "Replay rejected");
        Settle();
        Require(drill.Complete, "The convoy never reached the east bank");
        var before = (Walker[])drill.Units.Clone();

        // release-fresh-bab6c4fa, world destinations rounded to hundredths of a metre in the player log.
        Move(57620, 940, 1, 2);
        Settle();
        for (int i = n; i < 3 * n; i++)
        {
            int x = 57620 + (1 - i % n / 4) * 2100;
            int z = 940 + (i / n - 1) * 10500 + (2 * (i % 4) - 3) * 1050;
            Require(drill.Units[i].X == x && drill.Units[i].Z == z, $"Clear slot {i} changed");
        }
        Move(44350, 1270, 1, 2);
        Settle();
        Unchanged(before, 3);
        Move(37680, 1820, 1);
        Settle();
        var stationary = (Walker[])drill.Units.Clone();
        Move(44020, 12480, 1);
        Settle();
        Unchanged(stationary, 2);
        var settled = (Walker[])drill.Units.Clone();
        Move(44020, 12480, 1);
        Settle();
        Unchanged(settled, 1);
        Unchanged(stationary, 2);
        Unchanged(before, 3);

        // A second command must also respect an earlier squad's in-flight claims.
        Move(62000, -18000, 2);
        Move(62000, -18000, 1);
        Settle();
        Console.WriteLine("PASS east-bank formation spacing, repeated and pending destinations");

        void Move(int x, int z, params int[] ids)
        {
            Require(drill.Accept(new Order(Command.Move, x, z, ids)), "Move rejected");
            Squad requested = drill.Squads[ids[0]];
            Require(requested.X == x && requested.Z == z, "The clicked command point moved");
        }

        void Settle()
        {
            for (int t = 0; t < 1800 && drill.Moving != 0; t++) drill.Step();
            Require(drill.Moving == 0 && drill.Holding == 0, "Unsettled convoy");
            for (int i = n; i < 4 * n; i++)
            {
                Walker a = drill.Units[i];
                Require(a.State == Phase.Idle && a.X >= Drill.Bank && a.X == a.GoalX && a.Z == a.GoalZ,
                    $"Member {i} did not settle at its east-bank goal");
                for (int j = n; j < i; j++)
                {
                    long dx = a.X - drill.Units[j].X, dz = a.Z - drill.Units[j].Z;
                    Require(dx * dx + dz * dz >= 2100L * 2100, $"Overlap between {i} and {j}");
                }
            }
        }

        void Unchanged(Walker[] snapshot, int squad)
        {
            for (int i = squad * n; i < (squad + 1) * n; i++)
                Require(drill.Units[i].X == snapshot[i].X && drill.Units[i].Z == snapshot[i].Z,
                    $"Member {i} drifted");
        }
    }
}
