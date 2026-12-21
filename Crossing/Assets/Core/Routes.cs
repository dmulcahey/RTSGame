#nullable enable
using System;
using System.Collections.Generic;

namespace Crossing
{
    public sealed partial class Drill
    {
        private readonly HashSet<int> warnedOrders = new HashSet<int>();
        // Replay hashes use first warning order regardless of hash table layout.
        private readonly List<int> warningSequence = new List<int>();
        private readonly HashSet<int> orderSet = new HashSet<int>();

        private void Plan(ref Walker w, Squad order, int index)
        {
            reservationsDirty = true;
            int bank = Math.Sign(w.GoalX);
            if (w.OnDeck)
            {
                Target(ref w, Phase.Traverse, bank * (Bank + 1100), w.Z);
                return;
            }
            if (bank == Math.Sign(w.X))
            {
                Target(ref w, Phase.Arrive, w.GoalX, w.GoalZ);
                return;
            }

            // Both apertures connect the same two banks. No search per follower:
            // eligibility is shared; only the lateral formation offset is individual.
            if (KnownDown && (North != Passage.Safe || order.Policy == Policy.Hold))
            {
                Target(ref w, Phase.Holding, w.X, w.Z);
                w.Remember(Record.Halted, Tick);
                if (warnedOrders.Add(order.Sequence)) warningSequence.Add(order.Sequence);
                return;
            }
            int corridor = KnownDown ? NorthZ : 0;
            if (corridor == NorthZ && w.CorridorZ == 0)
            {
                Rerouted++;
                w.Remember(Record.Rerouted, Tick);
            }
            w.CorridorZ = corridor;
            w.Origin = Math.Sign(w.X);
            Target(ref w, Phase.Approach, -bank * (Bank + 1100), corridor + OffsetZ(index));
        }

        private static void Target(ref Walker w, Phase state, int x, int z)
        {
            w.WaitTicks = 0;
            w.TargetX = x;
            w.TargetZ = z;
            w.State = state;
        }

        private void Replan(int id, bool applySpacing = false)
        {
            Squad squad = Squads[id];
            if (squad.Intent == Intent.Idle) return;
            for (int i = id * SquadSize; i < Math.Min((id + 1) * SquadSize, Units.Length); i++)
            {
                ref Walker w = ref Units[i];
                if (!w.InTransit && w.State != Phase.Holding) continue;
                if (applySpacing) SetGoal(ref w, squad, i);
                Plan(ref w, squad, i);
            }
        }

        private void ReplanAll()
        {
            for (int id = 0; id < Squads.Length; id++) Replan(id);
        }

        private bool InSight(int z)
        {
            int radius = Rules.sight;
            for (int i = 0; i < Units.Length; i++)
            {
                ref Walker w = ref Units[i];
                if (!w.Alive || Math.Abs(w.X) > Bank + radius) continue;
                int dx = Math.Max(0, Math.Abs(w.X) - Bank);
                int dz = Math.Max(0, Math.Abs(w.Z - z) - 5000);
                if ((long)dx * dx + (long)dz * dz <= (long)radius * radius) return true;
            }
            return false;
        }

        private void Collapse()
        {
            if (broken) return;
            broken = true;
            armed = false;
            if (InSight(0)) Discover();
        }

        private void Discover()
        {
            SeenAt = Tick;
            ClearDeck(0, true);
            orderSet.Clear();
            for (int group = 0; group < Squads.Length; group++)
            {
                Squad squad = Squads[group];
                if (squad.Intent == Intent.Idle) continue;
                for (int i = group * SquadSize; i < Math.Min((group + 1) * SquadSize, Units.Length); i++)
                {
                    ref Walker w = ref Units[i];
                    if (!w.InTransit || w.CorridorZ != 0) continue;
                    if (Math.Sign(w.X) == Math.Sign(w.GoalX))
                    {
                        if (w.State != Phase.Arrive) Target(ref w, Phase.Arrive, w.GoalX, w.GoalZ);
                        continue;
                    }
                    orderSet.Add(squad.Sequence);
                    if (North == Passage.Safe && squad.Policy != Policy.Hold) Eligible++;
                    Plan(ref w, squad, i);
                }
            }
            AffectedOrders = orderSet.Count;
        }

        // Provisional encounter rule. Emergency tethers retrieve occupants to the
        // nearer abutment (centre ties go to origin). Damage peaks at midspan.
        private void ClearDeck(int corridor, bool impact)
        {
            for (int i = 0; i < Units.Length; i++)
            {
                ref Walker w = ref Units[i];
                if (!w.Alive || !w.OnDeck || w.CorridorZ != corridor) continue;
                int side = w.X == 0 ? (w.Origin == 0 ? -Math.Sign(w.GoalX) : w.Origin) : Math.Sign(w.X);
                if (impact)
                {
                    Caught++;
                    w.IncidentX = w.X;
                    int percent = Rules.impact * (2 * Bank - Math.Abs(w.X)) / (2 * Bank);
                    w.Health = Math.Max(0, w.Health - (Rules.integrity * percent + 50) / 100);
                    w.Remember(w.Health > 0 ? Record.Caught : Record.Lost, Tick);
                    if (w.Health == 0)
                    {
                        w.State = Phase.Lost;
                        continue;
                    }
                    w.Experience += 15;
                }
                // Maintain longitudinal separation instead of piling a whole lane
                // onto the same abutment coordinate.
                int retreat = Bank - Math.Abs(w.X);
                w.PreviousX = w.X = side * (Bank + 1100 + retreat);
                w.PreviousZ = w.Z;
            }
        }

        public void Step()
        {
            Tick++;
            Displaced = 0;
            if (North == Passage.Unknown && InSight(NorthZ))
            {
                North = Passage.Safe;
                ReplanAll();
            }
            if (armed && !broken)
            {
                for (int i = Units.Length == SquadSize ? 0 : SquadSize; i < Units.Length; i++)
                {
                    ref Walker w = ref Units[i];
                    if (!w.OnDeck || w.CorridorZ != 0 || !w.Alive) continue;
                    if (FirstDeckTick == 0) FirstDeckTick = Tick;
                    if (Tick - FirstDeckTick >= Hz || w.X >= -3000) Collapse();
                    break;
                }
            }
            if (broken && !KnownDown && InSight(0)) Discover();

            if (Inside > 0 && nextExit > 0)
            {
                bool pending = false;
                for (int i = 0; i < Units.Length; i++)
                {
                    ref Walker w = ref Units[i];
                    if (w.ExitAt == 0) continue;
                    if (w.ExitAt > Tick) { pending = true; continue; }
                    w.ExitAt = 0;
                    w.X = RelayX - 4950;
                    w.Z = RelayZ;
                    w.Remember(Record.Evacuated, Tick);
                    Squad squad = Squads[i / SquadSize];
                    Plan(ref w, squad, i);
                }
                if (!pending) nextExit = 0;
            }
            int step = Rules.speed / Hz;
            if (reservationsDirty) Schedule(step);
            for (int i = 0; i < Units.Length; i++)
            {
                ref Walker w = ref Units[i];
                w.PreviousX = w.X;
                w.PreviousZ = w.Z;
                if (!w.InTransit) continue;
                int dx = w.TargetX - w.X, dz = w.TargetZ - w.Z;
                double length = Math.Sqrt((double)dx * dx + (double)dz * dz);
                if (w.State == Phase.Approach && Queue(ref w, step, length)) continue;
                w.WaitTicks = 0;
                if (length > step)
                {
                    w.X += (int)Math.Round(step * dx / length);
                    w.Z += (int)Math.Round(step * dz / length);
                    w.Distance += step;
                }
                else
                {
                    w.X = w.TargetX;
                    w.Z = w.TargetZ;
                    w.Distance += (int)length;
                    Progress(ref w, i, step);
                }
                if (w.X == w.PreviousX && w.Z == w.PreviousZ) continue;
                Displaced++;
                w.FacingX = w.X - w.PreviousX;
                w.FacingZ = w.Z - w.PreviousZ;
                if (KnownDown && FirstDetourTick < 0 && w.CorridorZ == NorthZ)
                    FirstDetourTick = Tick;
            }
            Recount();
        }

        private void Progress(ref Walker w, int index, int step)
        {
            switch (w.State)
            {
                case Phase.Approach:
                    if (broken && w.CorridorZ == 0)
                    {
                        if (!KnownDown) Discover();
                        return;
                    }
                    int lane = (w.CorridorZ == 0 ? 0 : 4) + index % 4;
                    if (laneReady[lane] > Tick)
                    {
                        LongestWait = Math.Max(++w.WaitTicks, LongestWait);
                        return;
                    }
                    laneReady[lane] = Tick + (Rules.spacing + step - 1) / step;
                    Target(ref w, Phase.Traverse, Math.Sign(w.GoalX) * (Bank + 1100), w.Z);
                    break;
                case Phase.Traverse:
                    if (w.Origin != Math.Sign(w.X))
                    {
                        w.Experience += 5;
                        w.Remember(Record.Crossed, Tick);
                    }
                    Target(ref w, Phase.Arrive, w.GoalX, w.GoalZ);
                    break;
                case Phase.Arrive:
                    if (Squads[index / SquadSize].Intent == Intent.Garrison)
                    {
                        w.State = Phase.Garrisoned;
                        if ((w.History & Record.Sheltered) == 0) w.Experience += 25;
                        w.Remember(Record.Sheltered, Tick);
                    }
                    else w.State = Phase.Idle;
                    break;
            }
        }

        private void Recount()
        {
            Inside = BeaconInside = Rescued = Lost = Holding = Waiting = Moving = 0;
            for (int i = 0; i < Units.Length; i++)
            {
                ref Walker w = ref Units[i];
                if (w.State == Phase.Lost) { Lost++; continue; }
                if (w.State == Phase.Garrisoned)
                {
                    Inside++;
                    if (i < SquadSize) BeaconInside++;
                }
                if (i >= SquadSize && w.X >= Bank) Rescued++;
                if (w.State == Phase.Holding) Holding++;
                if (w.WaitTicks > 0) Waiting++;
                if (w.InTransit || w.ExitAt > 0) Moving++;
            }
            if (!Complete && SafeNow) SecuredAt = Tick;
        }

        public ulong Digest()
        {
            ulong hash = 14695981039346656037UL;
            void Add(int value) => hash = unchecked((hash ^ (uint)value) * 1099511628211UL);
            Add(Generation); Add(Tick); Add(SecuredAt); Add(nextExit); Add(Sequence); Add(Paused ? 1 : 0); Add(Dispatched ? 1 : 0);
            Add(armed ? 1 : 0); Add(broken ? 1 : 0); Add(SeenAt); Add((int)North);
            Add(Rules.army); Add(Rules.spacing); Add(Rules.speed); Add(Rules.integrity);
            Add(Rules.impact); Add(Rules.sight); Add(Rules.north);
            Add(Rerouted); Add(Caught); Add(FirstDeckTick); Add(FirstDetourTick);
            Add(Displaced); Add(Eligible); Add(Clamped);
            Add(WarningCount); Add(LongestWait); Add(IndependentOrders); Add(AffectedOrders);
            Add(reservationsDirty ? 1 : 0);
            foreach (int ready in laneReady) Add(ready);
            foreach (int sequence in warningSequence) Add(sequence);
            foreach (Squad s in Squads)
            {
                Add(s.X); Add(s.Z); Add(s.Sequence); Add((int)s.Intent); Add((int)s.Policy);
            }
            for (int i = 0; i < Units.Length; i++)
            {
                ref Walker w = ref Units[i];
                Add(w.X); Add(w.Z); Add(w.PreviousX); Add(w.PreviousZ); Add(w.FacingX); Add(w.FacingZ);
                Add((int)w.Timeline); Add((int)(w.Timeline >> 32));
                Add(w.Distance); Add(w.GoalX); Add(w.GoalZ); Add(w.TargetX); Add(w.TargetZ);
                Add(w.CorridorZ); Add(w.Health); Add(w.Experience); Add(w.LastEventTick);
                Add(w.ExitAt); Add(w.IncidentX); Add(w.Origin); Add(w.Admit); Add(w.WaitTicks); Add((int)w.History); Add((int)w.LastEvent); Add((int)w.State);
            }
            return hash;
        }
    }
}
