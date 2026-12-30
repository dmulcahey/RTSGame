#nullable enable
using System.IO;

#if UNITY_EDITOR
// The EditMode woodland checks round-trip the actual seat packet.
[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("Assembly-CSharp-Editor")]
#endif
namespace Crossing
{
    // Pipe order is authoritative. An Advance means exactly one autonomous Step.
    // Accepted applies one order, including any step or reset *inside* Accept.
    internal enum Reply : byte
    {
        Advance = 1,
        Accepted,
        Rejected,
        Checkpoint
    }

    internal static class LinkProtocol
    {
        public const uint Version = 0x31475243; // CRG1, little endian
        public const int QueueSize = 256;
        // One command byte, X/Z/count, then one int per selected squad.
        private const int MaxOrderBytes = 1 + sizeof(int) * (3 + Drill.MaxExercise / Drill.SquadSize);

        public static void CheckVersion(BinaryReader reader)
        {
            // Mono may write the console encoding's UTF-8 preamble when wrapping stdin.
            uint version = reader.ReadUInt32();
            if ((version & 0xFFFFFF) == 0xBFBBEF)
            {
                version = version >> 24 | (uint)reader.ReadByte() << 8 | (uint)reader.ReadUInt16() << 16;
            }
            if (version != Version)
                throw new InvalidDataException("Incompatible Crossing server.");
        }

        public static byte[] Encode(Order order)
        {
            using var buffer = new MemoryStream();
            using var writer = new BinaryWriter(buffer);
            order.Write(writer);
            writer.Flush();
            if (buffer.Length < 1 || buffer.Length > MaxOrderBytes)
                throw new InvalidDataException("Invalid order length.");
            return buffer.ToArray();
        }

        public static void WriteOrder(BinaryWriter writer, byte[] payload)
        {
            writer.Write(payload.Length);
            writer.Write(payload);
        }

        public static Order ReadOrder(BinaryReader reader) =>
            TryReadOrder(reader, out var order) ? order : throw new EndOfStreamException();

        public static bool TryReadOrder(BinaryReader reader, out Order order)
        {
            // EOF is a normal shutdown only before the first byte of a frame.
            int first = reader.BaseStream.ReadByte();
            if (first < 0)
            {
                order = default;
                return false;
            }
            int length = first | reader.ReadByte() << 8 | reader.ReadByte() << 16 | reader.ReadByte() << 24;
            if (length < 1 || length > MaxOrderBytes)
                throw new InvalidDataException("Invalid order length.");
            byte[] payload = reader.ReadBytes(length);
            if (payload.Length != length)
                throw new InvalidDataException("Incomplete order.");
            using var buffer = new MemoryStream(payload, false);
            using var source = new BinaryReader(buffer);
            order = Order.Read(source);
            if (buffer.Position != length)
                throw new InvalidDataException("Unexpected bytes following order.");
            return true;
        }
    }
}
