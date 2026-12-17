#nullable enable
using System;

namespace Crossing
{
    public sealed partial class Drill
    {
        // Reserve approach slots by earliest arrival. A counting sort over fixed
        // simulation ticks breaks ties by stable member id. Rebuild only on orders
        // or observation, never once per moving member per frame.
        private readonly int[] laneReady = new int[8];
        private readonly int[] flow = new int[8];
        private readonly int[] tail = new int[8];
        private int[] next = Array.Empty<int>();
        private int[] first = Array.Empty<int>();
        private bool reservationsDirty;

        private static int Lane(int corridor, int index) => (corridor == 0 ? 0 : 4) + index % 4;

        private void Schedule(int step)
        {
            reservationsDirty = false;
            if (next.Length < Units.Length) next = new int[Units.Length];
            int maxTime = (3 * Limit) / step + 2;
            if (first.Length < maxTime) first = new int[maxTime];
            Array.Clear(first, 0, maxTime);
            Array.Clear(flow, 0, flow.Length);
            Array.Copy(laneReady, tail, tail.Length);
            int crossing = (2 * (Bank + 1100) + step - 1) / step;
            int gap = (Rules.spacing + step - 1) / step;
            int latest = 0;
            for (int i = Units.Length - 1; i >= 0; i--)
            {
                ref Walker member = ref Units[i];
                if (member.State == Phase.Traverse)
                {
                    int track = Lane(member.CorridorZ, i);
                    flow[track] = Math.Sign(member.TargetX);
                    int remaining = Math.Abs(member.TargetX - member.X) / step;
                    tail[track] = Math.Max(tail[track], Tick + remaining - crossing + gap + 1);
                }
                if (member.State != Phase.Approach) continue;
                int dx = member.TargetX - member.X, dz = member.TargetZ - member.Z;
                int eta = (int)Math.Ceiling(Math.Sqrt((double)dx * dx + (double)dz * dz) / step);
                latest = Math.Max(latest, eta);
                next[i] = first[eta];
                first[eta] = i + 1;
            }

            for (int t = 0; t <= latest; t++)
            {
                for (int i = first[t] - 1; i >= 0; i = next[i] - 1)
                {
                    ref Walker member = ref Units[i];
                    int track = Lane(member.CorridorZ, i);
                    int direction = Math.Sign(member.GoalX);
                    if (flow[track] != 0 && flow[track] != direction)
                        tail[track] += crossing;
                    flow[track] = direction;
                    member.Admit = Math.Max(Tick - 1 + t, tail[track]);
                    tail[track] = member.Admit + gap;
                }
            }
        }

        private bool Queue(ref Walker member, int step, double distance)
        {
            if (member.Admit <= Tick) return false;
            // Outside the staging area advance normally. Inside it, preserve a
            // physical headway for the members ahead. This is corridor control,
            // not general obstacle avoidance on open ground.
            int required = Math.Min(28000, (member.Admit - Tick) * step);
            if (distance > required) return false;
            LongestWait = Math.Max(++member.WaitTicks, LongestWait);
            return true;
        }
    }
}
