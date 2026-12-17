#nullable enable
using System;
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
            spacing >= 1600 && spacing <= 2600 && speed >= 1000 && speed <= 12000 &&
            integrity >= 20 && integrity <= 1000 && impact >= 0 && impact <= 100 &&
            sight >= 1000 && sight <= 50000 && north >= 0 && north <= 2;

        public void Write(BinaryWriter writer)
        {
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
