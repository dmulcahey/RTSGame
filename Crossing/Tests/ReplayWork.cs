#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;

namespace Crossing
{
    // Private developer evidence. The authority digest and restore counts must
    // never be sent with the player's filtered report.
    internal static class ReplayWork
    {
        internal static object Query(RecordedMatch source, int seat, int from, int tick, int applied, int samples)
        {
            if (seat < 0 || from < source.StartTick || from > tick ||
                tick - from > 180 || samples < 0 || samples > 32)
                throw new ArgumentException("Choose a player seat, up to 180 ticks and at most 32 fork samples.");
            int start = source.Position(from, true);
            var mark = source.Marks.Last(m => m.State != null && m.Tick <= from && m.Applied <= start);
            if (applied - start > 4096 || tick - mark.Tick > 3600 || applied - mark.Applied > 16384)
                throw new ArgumentException("Choose a shorter workload near a checkpoint.");

            // Seek once, then advance continuously, even if a newer checkpoint exists.
            var cursor = source.Open(from, start);
            if (!cursor.Game.Player(seat)) throw new ArgumentException("Select a seat in this recording.");
            using var states = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            using var views = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            using var packet = new MemoryStream();
            using var writer = new BinaryWriter(packet);
            int observations = 0;
            byte[] state;
            while (true)
            {
                state = SHA256.HashData(cursor.Game.SaveState());
                states.AppendData(state);
                packet.SetLength(0);
                DuelWire.WriteView(writer, cursor.Game.View(seat));
                writer.Flush();
                views.AppendData(SHA256.HashData(packet.GetBuffer().AsSpan(0, checked((int)packet.Length))));
                observations++;
                if (cursor.Tick == tick && cursor.Applied == applied) break;
                var next = ReplayDivergence.Next(source, cursor);
                cursor.Advance(next.End, next.Count);
            }
            int restores = 1;
            long restoredBytes = mark.State!.Length;
            for (int i = mark.Applied; i < applied; i++)
                if (source.Input(i).Origin == InputOrigin.Fixture)
                {
                    restores++;
                    restoredBytes += source.Input(i).Data!.Length;
                }
            return new
            {
                outputs = new { seat, from, tick, inputs = applied - start, observations,
                    states = Convert.ToHexString(states.GetHashAndReset()),
                    views = Convert.ToHexString(views.GetHashAndReset()), final = Convert.ToHexString(state) },
                start, applied, restores, restoredBytes, catchupTicks = from - mark.Tick,
                catchupInputs = start - mark.Applied,
                allocations = samples == 0 ? null : Allocate(source, from, start, tick, applied, samples, state)
            };
        }

        // One warm-up. Exclude inspection, hashing, IO and the runtime's other
        // threads. Include ordinary replay validation performed by Open and Advance.
        private static object Allocate(RecordedMatch source, int from, int start, int tick, int applied,
            int samples, byte[] expected)
        {
            var opening = new long[samples];
            var advance = new long[samples];
            for (int i = -1; i < samples; i++)
            {
                long before = GC.GetAllocatedBytesForCurrentThread();
                var cursor = source.Open(from, start);
                long middle = GC.GetAllocatedBytesForCurrentThread();
                cursor.Advance(tick, applied);
                long after = GC.GetAllocatedBytesForCurrentThread();
                if (!SHA256.HashData(cursor.Game.SaveState()).AsSpan().SequenceEqual(expected))
                    throw new InvalidDataException("Repeated fork changed the workload result.");
                if (i < 0) continue;
                opening[i] = middle - before;
                advance[i] = after - middle;
            }
            return new { opening, advance };
        }
    }
}
