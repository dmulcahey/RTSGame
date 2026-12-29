#nullable enable
using System;
using System.Globalization;
using System.IO;

namespace Crossing
{
    // Positions and speeds are in millimetres and millimetres/second.
    // The wire format is also used by the local dedicated host.
    [Serializable]
    public sealed class Rules
    {
        public int army, spacing, speed, integrity, impact, sight, north;

        public Rules Copy() => (Rules)MemberwiseClone();
        public bool Valid => army >= 12 && army <= Drill.MaxExercise &&
            DrillSetting.Spacing.Accepts(spacing) && DrillSetting.Speed.Accepts(speed) &&
            DrillSetting.Integrity.Accepts(integrity) && DrillSetting.Impact.Accepts(impact) &&
            sight >= 1000 && sight <= 50000 && north >= 0 && north <= 2;

        public void Write(BinaryWriter writer)
        {
            if (!Valid) throw new InvalidDataException("Invalid field rules.");
            writer.Write(army);
            writer.Write(spacing);
            writer.Write(speed);
            writer.Write(integrity);
            writer.Write(impact);
            writer.Write(sight);
            writer.Write(north);
        }

        public static Rules Read(BinaryReader reader)
        {
            var rules = new Rules
            {
                army = reader.ReadInt32(), spacing = reader.ReadInt32(), speed = reader.ReadInt32(),
                integrity = reader.ReadInt32(), impact = reader.ReadInt32(), sight = reader.ReadInt32(),
                north = reader.ReadInt32()
            };
            if (!rules.Valid) throw new InvalidDataException("Invalid field rules.");
            return rules;
        }
    }

    public enum Command : byte
    {
        Move, Garrison, Stop, Policy, Dispatch, Collapse, North, Pause, Advance, Speed,
        Spacing, Integrity, Impact, Restart, Replay, March
    }

    // Live settings for the Rescue drill only. The starting values come from
    // field-rules.json. One host order changes the exercise at acceptance,
    // including during pause. The adjustment step is an Admin convenience.
    public sealed class DrillSetting
    {
        public static readonly DrillSetting Spacing = new(Command.Spacing, nameof(Rules.spacing),
            "Formation spacing", "mm", 1600, 2600, 100, r => r.spacing, "Replan every squad");
        public static readonly DrillSetting Speed = new(Command.Speed, nameof(Rules.speed),
            "March speed", "mm/s", 1000, 12000, 500, r => r.speed, "Next movement step");
        public static readonly DrillSetting Integrity = new(Command.Integrity, nameof(Rules.integrity),
            "Max health", "HP", 20, 1000, 10, r => r.integrity, "Rescale surviving walkers");
        public static readonly DrillSetting Impact = new(Command.Impact, nameof(Rules.impact),
            "Peak impact", "%", 0, 100, 10, r => r.impact, "Next bridge collapse");

        public readonly Command Kind;
        public readonly string Key, Label, Unit, Effect;
        public readonly int Min, Max, Step;
        private readonly Func<Rules,int> read;

        private DrillSetting(Command kind, string key, string label, string unit, int min, int max,
            int step, Func<Rules,int> read, string effect)
        {
            Kind = kind;
            Key = key;
            Label = label;
            Unit = unit;
            Min = min;
            Max = max;
            Step = step;
            this.read = read;
            Effect = effect;
        }

        public int Value(Rules rules) => read(rules);
        public bool Accepts(int value) => value >= Min && value <= Max;
        public Order Adjust(int value, bool increase) =>
            new Order(Kind, Math.Clamp(value + (increase ? Step : -Step), Min, Max));

        public string Format(int value) => Unit switch
        {
            "mm" or "mm/s" => (value / 1000m).ToString("0.0##", CultureInfo.InvariantCulture) +
                (Unit == "mm" ? " m" : " m/s"),
            _ => value.ToString(CultureInfo.InvariantCulture) + (Unit == "%" ? "%" : " " + Unit)
        };
    }

    public enum Passage { Unknown, Safe, Closed }
    public enum Policy { Detour, Hold }
    public enum Phase { Idle, Approach, Traverse, Arrive, Holding, Garrisoned, Lost }
    public enum Intent { Idle, Move, Garrison }

    public readonly struct Order
    {
        public readonly Command Kind;
        public readonly int X, Z;
        public readonly int[] Squads;

        public Order(Command kind, int x = 0, int z = 0, params int[] squads)
        {
            Kind = kind;
            X = x;
            Z = z;
            Squads = squads;
        }

        public void Write(BinaryWriter writer)
        {
            writer.Write((byte)Kind);
            writer.Write(X);
            writer.Write(Z);
            writer.Write(Squads.Length);
            foreach (int squad in Squads) writer.Write(squad);
        }

        public static Order Read(BinaryReader reader)
        {
            var kind = (Command)reader.ReadByte();
            int x = reader.ReadInt32(), z = reader.ReadInt32(), count = reader.ReadInt32();
            if (count < 0 || count > Drill.MaxExercise / Drill.SquadSize)
                throw new InvalidDataException("Invalid formation size.");
            var squads = new int[count];
            for (int index = 0; index < count; index++) squads[index] = reader.ReadInt32();
            return new Order(kind, x, z, squads);
        }
    }
}
