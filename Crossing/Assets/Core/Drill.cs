#nullable enable
using System;

namespace Crossing
{
    [Flags]
    public enum Record
    {
        None = 0, Deployed = 1, Crossed = 2, Caught = 4, Rerouted = 8, Halted = 16,
        Sheltered = 32, Evacuated = 64, Lost = 128, Dispatched = 256
    }

    public struct Walker
    {
        public int X, Z, PreviousX, PreviousZ, FacingX, FacingZ, Distance;
        public int GoalX, GoalZ, TargetX, TargetZ, CorridorZ;
        public int Health, Experience, LastEventTick, IncidentX, WaitTicks, Origin, Admit, ExitAt;
        public Record History, LastEvent;
        public ulong Timeline;
        public Phase State;
        public bool Alive => State != Phase.Lost;
        public bool InTransit => State >= Phase.Approach && State <= Phase.Arrive;
        public bool OnDeck => Math.Abs(X) < Drill.Bank;

        internal void Remember(Record entry, int tick)
        {
            if (LastEvent != entry)
            {
                int code = 1;
                for (int bit = (int)entry; bit > 1; bit >>= 1) code++;
                Timeline = (Timeline << 4) | (uint)code;
            }
            History |= entry;
            LastEvent = entry;
            LastEventTick = tick;
        }
    }

    public struct Squad
    {
        public int X, Z, Sequence;
        public Intent Intent;
        public Policy Policy;
    }

    // One command side in this standalone rescue encounter. Observation and the physical
    // gate are separate. The renderer, notices and route guides consume observations only.
    public sealed partial class Drill
    {
        public const int SquadSize = 12, Hz = 30, Bank = 10000, NorthZ = 26000;
        public const int RelayX = 32000, RelayZ = -7000;
        // Allocation guard for the local test instrument, not a population rule.
        public const int MaxExercise = 300000, Limit = 850000;
        public Rules Rules { get; }
        public Walker[] Units { get; private set; } = Array.Empty<Walker>();
        public Squad[] Squads { get; private set; } = Array.Empty<Squad>();
        public int Tick { get; private set; }
        public int Generation { get; private set; }
        public int Sequence { get; private set; }
        public bool Paused { get; private set; }
        public bool Dispatched { get; private set; }
        public bool KnownDown => SeenAt >= 0;
        public int SeenAt { get; private set; }
        public Passage North { get; private set; }
        public int Rerouted { get; private set; }
        public int Caught { get; private set; }
        public int Holding { get; private set; }
        public int Inside { get; private set; }
        public int BeaconInside { get; private set; }
        public int Rescued { get; private set; }
        public int Lost { get; private set; }
        public int Waiting { get; private set; }
        public int Moving { get; private set; }
        public int Displaced { get; private set; }
        public int Clamped { get; private set; }
        public int Eligible { get; private set; }
        public int LongestWait { get; private set; }
        public int IndependentOrders { get; private set; }
        public int AffectedOrders { get; private set; }
        public int FirstDetourTick { get; private set; }
        public int FirstDeckTick { get; private set; }
        public int WarningCount => warningSequence.Count;
        public int SecuredAt { get; private set; }
        public bool Complete => SecuredAt >= 0;
        public bool SafeNow => BeaconInside == SquadSize && Lost == 0 &&
            (Units.Length == SquadSize || (Dispatched && KnownDown && Rescued == Units.Length - SquadSize));

        private bool broken, armed;
        private int nextExit;

        public Drill(Rules rules)
        {
            if (!rules.Valid) throw new ArgumentException("Field rules outside permitted range.", nameof(rules));
            Rules = rules.Copy();
            Reset(false);
        }

        private void Reset(bool march)
        {
            Tick = Sequence = FirstDeckTick = IndependentOrders = 0;
            SeenAt = FirstDetourTick = SecuredAt = -1;
            nextExit = 0;
            Paused = Dispatched = broken = armed = false;
            Rerouted = Caught = LongestWait = AffectedOrders = 0;
            Displaced = Clamped = Eligible = 0;
            North = (Passage)Rules.north;
            Generation++;
            Units = new Walker[Rules.army];
            Squads = new Squad[(Units.Length + SquadSize - 1) / SquadSize];
            Array.Clear(laneReady, 0, laneReady.Length);
            warnedOrders.Clear();
            warningSequence.Clear();
            reservationsDirty = true;
            int rows = FormationRows();
            for (int i = 0; i < Units.Length; i++)
            {
                int group = i / SquadSize;
                int row = Math.Max(0, group - 1) % rows;
                int column = Math.Max(0, group - 1) / rows;
                int x = group == 0 ? -25000 : -39500 - column * Rules.spacing * 4;
                int z = group == 0 ? -4000 : Spread(row) * (Rules.spacing * 5);
                ref Walker member = ref Units[i];
                member.X = member.PreviousX = x + OffsetX(i);
                member.Z = member.PreviousZ = z + OffsetZ(i);
                if (Math.Abs(member.X) > Limit || Math.Abs(member.Z) > Limit) Clamped++;
                member.FacingX = 1;
                member.Health = Rules.integrity;
                member.Experience = i == 0 ? 340 : (i * 17 + 13) % 97;
                member.Remember(Record.Deployed, Tick);
            }
            if (march)
            {
                CommandSquad(0, Intent.Garrison, RelayX, RelayZ);
                Launch();
            }
            Recount();
        }

        private static int Spread(int row) => row % 2 == 0 ? -row / 2 : (row + 1) / 2;
        // Retain the shape of the small deployments. For larger formations leave
        // room for the last follower on both banks, including the relay offset.
        private int FormationRows()
        {
            int preferred = Math.Max(3, (int)Math.Sqrt(Squads.Length * .8));
            int columns = 1 + (Limit - 44500 - Rules.spacing) / (4 * Rules.spacing);
            return Math.Max(preferred, (Squads.Length + columns - 1) / columns);
        }
        private int OffsetX(int id) => (1 - id % SquadSize / 4) * Rules.spacing;
        private int OffsetZ(int id) => (id % 4 * 2 - 3) * Rules.spacing / 2;

        private bool ValidSelection(int[] squads)
        {
            int last = -1;
            foreach (int id in squads)
            {
                if (id <= last || id >= Squads.Length) return false;
                last = id;
            }
            return squads.Length > 0;
        }

        public bool Accept(Order order)
        {
            int x = order.X, z = order.Z;
            if (order.Squads == null) return false;
            bool selection = order.Kind <= Command.Policy;
            if (selection ? !ValidSelection(order.Squads) : order.Squads.Length > 0) return false;
            switch (order.Kind)
            {
                case Command.Move:
                case Command.Stop:
                case Command.Policy:
                case Command.Garrison:
                    if (order.Kind == Command.Move &&
                        (x < -Limit || x > Limit || z < -Limit || z > Limit || Math.Abs(x) < Bank)) return false;
                    if (order.Kind == Command.Policy && (x < 0 || x > 1)) return false;
                    int width = (int)Math.Ceiling(Math.Sqrt(order.Squads.Length));
                    int sequence = order.Kind == Command.Policy ? 0 : ++Sequence;
                    for (int index = 0; index < order.Squads.Length; index++)
                    {
                        int id = order.Squads[index];
                        if (order.Kind == Command.Policy)
                        {
                            Squads[id].Policy = (Policy)x;
                            Replan(id);
                        }
                        else if (order.Kind == Command.Garrison)
                            CommandSquad(id, Intent.Garrison, RelayX, RelayZ, sequence);
                        else if (order.Kind == Command.Stop)
                            CommandSquad(id, Intent.Idle, 0, 0, sequence);
                        else
                        {
                            MoveInFormation(id, x, z, index, width, sequence);
                        }
                    }
                    if (order.Kind == Command.Move) ReserveDestinations(order.Squads, sequence);
                    break;
                case Command.Dispatch:
                    if (Dispatched || Units.Length <= SquadSize) return false;
                    Launch();
                    break;
                case Command.Collapse:
                    // This is a test stimulus. A repeat has the same acknowledgement
                    // regardless of the unseen gate. No gameplay notice until observation.
                    Collapse();
                    break;
                case Command.North:
                    if (x < 0 || x > 2) return false;
                    Rules.north = x;
                    North = (Passage)x;
                    if (North == Passage.Closed) ClearDeck(NorthZ, false);
                    ReplanAll();
                    break;
                case Command.Pause:
                    Paused = !Paused;
                    return true;
                case Command.Advance:
                    if (!Paused) return false;
                    Step();
                    return true;
                case Command.Speed:
                    if (!DrillSetting.Speed.Accepts(x)) return false;
                    Rules.speed = x;
                    reservationsDirty = true;
                    break;
                case Command.Spacing:
                    if (!DrillSetting.Spacing.Accepts(x)) return false;
                    Rules.spacing = x;
                    for (int id = 0; id < Squads.Length; id++) Replan(id, true);
                    break;
                case Command.Integrity:
                    if (!DrillSetting.Integrity.Accepts(x)) return false;
                    for (int i = 0; i < Units.Length; i++)
                        if (Units[i].Alive)
                            Units[i].Health = Math.Max(1, (Units[i].Health * x + Rules.integrity / 2) / Rules.integrity);
                    Rules.integrity = x;
                    break;
                case Command.Impact:
                    if (!DrillSetting.Impact.Accepts(x)) return false;
                    Rules.impact = x;
                    return true;
                case Command.Restart:
                case Command.Replay:
                    if (x != 0 && (x < SquadSize || x > MaxExercise)) return false;
                    if (x != 0) Rules.army = x;
                    Reset(order.Kind == Command.Replay);
                    return true;
                case Command.March:
                    if (x < 1 || x > Squads.Length || z < 0 || z > 1) return false;
                    March(x, z == 1);
                    break;
                default:
                    return false;
            }
            Recount();
            return true;
        }

        private void Launch()
        {
            Dispatched = armed = true;
            int rows = FormationRows();
            for (int id = 1; id < Squads.Length; id++)
            {
                int lane = Spread((id - 1) % rows);
                int depth = (id - 1) / rows;
                CommandSquad(id, Intent.Move, 44500 + depth * Rules.spacing * 4, lane * Rules.spacing * 5 + 5000);
                for (int i = id * SquadSize; i < Math.Min((id + 1) * SquadSize, Units.Length); i++)
                    Units[i].Remember(Record.Dispatched, Tick);
            }
            IndependentOrders = Squads.Length - 1;
        }

        // Scale exercise: K independently issued cohorts. A cohort keeps per-squad
        // footprint offsets even when every cohort is given the same rendezvous.
        private void March(int groups, bool distinct)
        {
            Dispatched = true;
            armed = false;
            IndependentOrders = groups;
            int rows = FormationRows();
            for (int g = 0; g < groups; g++)
            {
                int first = (int)((long)g * Squads.Length / groups);
                int end = (int)((long)(g + 1) * Squads.Length / groups);
                int seq = ++Sequence;
                for (int id = first; id < end; id++)
                {
                    if (distinct && g % 5 == 4)
                    {
                        // Give a fifth of the independently commanded groups a
                        // real same-bank journey. Keep every member in motion
                        // through the incident without entering a crossing lane.
                        ref Walker lead = ref Units[id * SquadSize];
                        int startZ = lead.Z - OffsetZ(id * SquadSize);
                        int direction = startZ > 0 || (startZ == 0 && (g & 1) == 0) ? -1 : 1;
                        CommandSquad(id, Intent.Move, lead.X - OffsetX(id * SquadSize),
                            startZ + direction * (92000 + g % 7 * 3300), seq);
                    }
                    else MoveInFormation(id, 44000, 0, id, rows, seq);
                }
            }
        }

        private void MoveInFormation(int id, int x, int z, int index, int width, int sequence)
        {
            int column = index / width, row = index % width;
            CommandSquad(id, Intent.Move, x + Math.Sign(x) * column * Rules.spacing * 4,
                z + Spread(row) * Rules.spacing * 5, sequence);
        }

        private void CommandSquad(int id, Intent intent, int x, int z, int sequence = 0)
        {
            reservationsDirty = true;
            ref Squad squad = ref Squads[id];
            squad.Intent = intent;
            squad.Sequence = sequence == 0 ? ++Sequence : sequence;
            squad.X = Math.Clamp(x, -Limit, Limit);
            squad.Z = Math.Clamp(z, -Limit, Limit);
            if (squad.X != x || squad.Z != z) Clamped++;
            for (int i = id * SquadSize; i < Math.Min((id + 1) * SquadSize, Units.Length); i++)
            {
                ref Walker w = ref Units[i];
                if (!w.Alive) continue;
                if (intent == Intent.Idle)
                {
                    w.ExitAt = w.WaitTicks = 0;
                    if (w.State != Phase.Garrisoned) w.State = Phase.Idle;
                    continue;
                }
                if (w.State == Phase.Garrisoned)
                {
                    if (intent == Intent.Garrison) { w.ExitAt = 0; continue; }
                    // The west door is narrower than the full squad. Keep waiting
                    // members sheltered until their place in the exit sequence.
                    if (w.ExitAt == 0)
                    {
                        w.ExitAt = Math.Max(Tick + 1, nextExit);
                        nextExit = w.ExitAt + (Rules.spacing + Rules.speed / Hz - 1) / (Rules.speed / Hz);
                    }
                    SetGoal(ref w, squad, i);
                    continue;
                }
                SetGoal(ref w, squad, i);
                Plan(ref w, squad, i);
            }
        }

        private void SetGoal(ref Walker w, Squad squad, int i)
        {
            if (squad.Intent == Intent.Move &&
                (Math.Abs(squad.X) + OffsetX(i) > Limit || Math.Abs(squad.Z + OffsetZ(i)) > Limit)) Clamped++;
            w.GoalX = squad.Intent == Intent.Garrison ? RelayX - 3650 :
                Math.Sign(squad.X) * Math.Clamp(Math.Abs(squad.X) + OffsetX(i), Bank + 900, Limit);
            w.GoalZ = squad.Intent == Intent.Garrison ? RelayZ + OffsetZ(i) / 4 :
                Math.Clamp(squad.Z + OffsetZ(i), -Limit, Limit);
        }
    }
}
