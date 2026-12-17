#nullable enable
using System;
using System.Collections.Generic;

namespace Crossing
{
    public sealed partial class Drill
    {
        // Scratch for manual Move only. Never enumerate the hash table for tie-breaking.
        private readonly Dictionary<(int X, int Z), int> slotHeads = new Dictionary<(int, int), int>();
        private readonly List<(int X, int Z, int Next)> slots = new List<(int, int, int)>();
        private readonly List<int> displacedSlots = new List<int>();

        private void ReserveDestinations(int[] selection, int sequence)
        {
            slotHeads.Clear();
            slots.Clear();
            displacedSlots.Clear();
            Squad lead = Squads[selection[0]];
            int side = Math.Sign(lead.X);
            // OffsetZ rounds the two centre ranks toward zero at odd millimetre spacings.
            int gap = Rules.spacing & ~1;
            for (int i = 0; i < Units.Length; i++)
            {
                ref Walker w = ref Units[i];
                ref Squad squad = ref Squads[i / SquadSize];
                if (!w.Alive || squad.Sequence == sequence) continue;
                if (w.State == Phase.Idle || w.State == Phase.Holding)
                    Reserve(w.X, w.Z, false);
                if (squad.Intent == Intent.Move && (w.InTransit || w.State == Phase.Holding || w.ExitAt > 0))
                    Reserve(w.GoalX, w.GoalZ, false);
            }

            // Protect all clear requested slots before any displaced member takes a substitute.
            foreach (int id in selection)
            for (int i = id * SquadSize; i < Math.Min((id + 1) * SquadSize, Units.Length); i++)
            {
                ref Walker w = ref Units[i];
                if (w.Alive && !Reserve(w.GoalX, w.GoalZ, true)) displacedSlots.Add(i);
            }

            // A shared outward scan prevents restarting a bank-wide search for every
            // follower when a large selection is clamped against the map edge.
            int outer = 1, offset = 0;
            foreach (int i in displacedSlots)
            {
                ref Walker w = ref Units[i];
                int ring = 1, cursor = 0;
                while (true)
                {
                    bool nearby = ring <= 4;
                    if (!nearby && outer > 3 * Limit / gap + 2) { Clamped++; break; }
                    int r = nearby ? ring : outer;
                    int k = nearby ? cursor : offset;
                    // Diamond rings, one edge at a time. Mirror across the river.
                    int a = r - k % r, b = k % r;
                    (int dx, int dz) = (k / r) switch
                    {
                        0 => (a, b), 1 => (-b, a), 2 => (-a, -b), _ => (b, -a)
                    };
                    if (nearby) { if (++cursor == 4 * ring) { cursor = 0; ring++; } }
                    else if (++offset == 4 * outer) { offset = 0; outer++; }
                    int x = (nearby ? w.GoalX : lead.X) + side * dx * gap;
                    int z = (nearby ? w.GoalZ : lead.Z) + dz * gap;
                    if (side * x < Bank + 900 || Math.Abs(x) > Limit || Math.Abs(z) > Limit ||
                        !Reserve(x, z, true)) continue;
                    w.GoalX = x;
                    w.GoalZ = z;
                    if (w.State == Phase.Arrive) Target(ref w, Phase.Arrive, x, z);
                    break;
                }
            }

            bool Reserve(int x, int z, bool check)
            {
                if (side * x < 0) return false;
                int cx = (x + Limit) / gap, cz = (z + Limit) / gap;
                if (check)
                for (int u = cx - 1; u <= cx + 1; u++)
                for (int v = cz - 1; v <= cz + 1; v++)
                {
                    if (!slotHeads.TryGetValue((u, v), out int head)) continue;
                    for (int p = head; p != 0; p = slots[p - 1].Next)
                    {
                        var other = slots[p - 1];
                        int dx = x - other.X, dz = z - other.Z;
                        if (dx * dx + dz * dz < gap * gap) return false;
                    }
                }
                slotHeads.TryGetValue((cx, cz), out int previous);
                slots.Add((x, z, previous));
                slotHeads[(cx, cz)] = slots.Count;
                return true;
            }
        }
    }
}
