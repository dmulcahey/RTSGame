#nullable enable
using System;
using System.IO;

namespace Crossing
{
    // A host deadline can move. The authoritative Tick, orders and phases cannot.
    // All durations are input clock units. Only replaceable presentation may wait.
    internal sealed class HostCadence
    {
        private const int Window = 4;
        private readonly long frequency, step;
        private readonly TextWriter? notices;
        private readonly long[] heartbeat = new long[RidgeCapacity.Participants];
        private readonly int[] lastReport = new int[RidgeCapacity.Participants];
        private int late, early;
        private long polls, previous, shortfallAt = -1;

        internal HostCadence(long frequency, TextWriter? notices = null)
        {
            if (frequency < Duel.Rate) throw new ArgumentOutOfRangeException(nameof(frequency));
            this.frequency = frequency;
            this.notices = notices;
            Next = step = frequency / Duel.Rate;
        }

        internal long Next { get; private set; }
        internal long LostClock { get; private set; }
        internal int Stride { get; private set; } = 1;

        // Call once per input poll after sleeping, even when paused. Preserve
        // the original two-step catch-up bound and account for discarded lag.
        internal void Advance(long now,long leftBeforeWait)
        {
            polls++;
            long lag = now - Next;
            long scheduled = Next + step;
            Next = Math.Max(scheduled, now - 2 * step);
            LostClock += Next - scheduled;

            // A single stall can keep several polls late even as the backlog
            // shrinks. Count only late polls that used at least one budget.
            if (lag < step) late = 0;
            else if (now - previous >= step) late = Math.Min(late + 1, 2 * Window);
            previous = now;
            // A late wakeup can follow a mostly idle poll. Count that headroom
            // toward recovery only when the wakeup missed less than a whole
            // tick. A busy poll still has to meet the original quarter-step cut.
            long margin = step / 4;
            bool rested = leftBeforeWait > margin && lag < step;
            early = lag <= margin || rested ? early + 1 : 0;
            if (late == 2 * Window && Stride != 4)
            {
                Stride = 4;
                if (shortfallAt < 0)
                {
                    shortfallAt = polls;
                    Notice("SHORTFALL");
                }
            }
            else if (late == Window && Stride == 1) Stride = 2;
            else if (early >= Window)
            {
                early = 0;
                Stride = Math.Max(1, Stride / 2);
                if (Stride == 1 && shortfallAt >= 0)
                {
                    Notice("RECOVERED");
                    shortfallAt = -1;
                }
            }
        }

        private void Notice(string state)
        {
            // Local diagnostics only. Never attach pressure or timing to a report.
            try
            {
                notices?.WriteLine($"HOST_{state} polls={polls} sinceShortfall={polls-shortfallAt} lostClock={LostClock} frequency={frequency}");
            }
            catch (IOException) { }
        }

        // The caller must additionally fence unsent events, decisions and
        // writer failures. Use simulation tick offsets, never wall-clock phase.
        internal bool CanWait(Duel duel, int seat, long now, bool changed)
        {
            if (!duel.IsParticipantSeat(seat)) throw new ArgumentOutOfRangeException(nameof(seat));
            // A private rival order must not pull this seat off its cadence.
            // Each issuing peer independently fences its own command results.
            if ((changed && duel.Solo) || duel.Winner != RidgeOutcome.Playing ||
                !duel.InPlay(seat) || now >= heartbeat[seat]) return false;
            if (duel.Paused) return true;
            if (duel.Tick == 0 || Stride == 1 || duel.Tick - lastReport[seat] >= Stride) return false;
            return duel.Tick % Stride != seat * Stride / duel.SeatCount;
        }

        internal void Reported(int seat, int tick, long now)
        {
            if ((uint)seat >= heartbeat.Length) throw new ArgumentOutOfRangeException(nameof(seat));
            heartbeat[seat] = now + frequency;
            lastReport[seat] = tick;
        }
    }
}
