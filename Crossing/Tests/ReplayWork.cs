#nullable enable
using System;
using System.IO;
using System.Security.Cryptography;

namespace Crossing
{
    // Both private queries bound the requested window and its checkpoint
    // suffix before simulating. Reconstructing missing observation history
    // through that checkpoint is separate, verified prefix work.
    internal static class ReplayWindow
    {
        internal static MatchCursor Open(RecordedMatch source, int seat, int from, int start,
            int tick, int stop, out int checkpoint)
        {
            if (from < source.StartTick || tick > source.EndTick || tick < from || tick - from > 180 ||
                start < 0 || stop < start || stop - start > 4096)
                throw new ArgumentException("Use an ordered window of at most 180 ticks and 4,096 inputs.");
            var timeline = source.Timeline;
            // These are absolute cursors even for direct callers. A small
            // count difference cannot make an order at another tick reachable.
            var opening = timeline.At(from, start);
            _ = timeline.At(tick, stop);
            checkpoint = timeline.Checkpoints.Span[timeline.Checkpoint(from, start)];
            var mark = source.Marks[checkpoint];
            if (tick - mark.Tick > 3600 || stop - mark.Applied > 16384)
                throw new ArgumentException("Choose a shorter interval near a retained checkpoint.");

            var cursor = timeline.Open(opening);
            if (!cursor.Game.IsParticipantSeat(seat)) throw new ArgumentException("Select a seat in this recording.");
            if (cursor.Tick != from || cursor.Applied != start || cursor.RestoredTick != mark.Tick ||
                cursor.LoadedMark > checkpoint || cursor.VerifiedMarks <= checkpoint - cursor.LoadedMark)
                throw new InvalidDataException("The requested checkpoint was not verified through the opening cursor.");
            return cursor;
        }
    }

    // Private developer evidence. The authority digest and restore counts must
    // never be sent with the player's filtered report.
    internal static class ReplayWork
    {
        internal static object Query(RecordedMatch source, int seat, int from, int tick, int applied, int samples)
        {
            if (seat < 0 || samples < 0 || samples > 32)
                throw new ArgumentException("Choose a player seat and at most 32 fork samples.");
            int start = source.Position(from, true);

            // Seek once, then advance continuously, even if a newer checkpoint exists.
            var cursor = ReplayWindow.Open(source, seat, from, start, tick, applied, out int checkpoint);
            var loaded = source.Marks[cursor.LoadedMark];
            int openingChecks = cursor.VerifiedMarks;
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
            return new
            {
                outputs = new { seat, from, tick, inputs = applied - start, observations,
                    states = Convert.ToHexString(states.GetHashAndReset()),
                    views = Convert.ToHexString(views.GetHashAndReset()), final = Convert.ToHexString(state) },
                start, applied, restores = cursor.RestoredWorlds, restoredBytes = cursor.RestoredBytes,
                catchupTicks = from - loaded.Tick, catchupInputs = start - loaded.Applied,
                seek = SeekWork(source, cursor, checkpoint, from, start, openingChecks),
                windowMarks = cursor.VerifiedMarks - openingChecks,
                allocations = samples == 0 ? null : Allocate(source, from, start, tick, applied, samples, state, checkpoint)
            };
        }

        // CheckMarks verifies every mark in order, including the loaded one.
        // A warm sample may load a different state from the initial query.
        private static object SeekWork(RecordedMatch source, MatchCursor cursor, int checkpoint,
            int from, int start, int openingChecks)
        {
            var basis = source.Marks[cursor.LoadedMark];
            var target = source.Marks[checkpoint];
            int verified = checkpoint - cursor.LoadedMark + 1;
            return new
            {
                loadedTick = basis.Tick, loadedApplied = basis.Applied,
                checkpointTick = target.Tick, checkpointApplied = target.Applied,
                validation = new { ticks = target.Tick - basis.Tick, inputs = target.Applied - basis.Applied, marks = verified },
                suffix = new { ticks = from - target.Tick, inputs = start - target.Applied, marks = openingChecks - verified }
            };
        }

        // One warm-up. Exclude inspection, hashing, IO and the runtime's other
        // threads. Include ordinary replay validation performed by Open and Advance.
        private static object Allocate(RecordedMatch source, int from, int start, int tick, int applied,
            int samples, byte[] expected, int checkpoint)
        {
            var opening = new long[samples];
            var advance = new long[samples];
            var seeks = new object[samples];
            for (int i = -1; i < samples; i++)
            {
                long before = GC.GetAllocatedBytesForCurrentThread();
                var cursor = source.Open(from, start);
                long middle = GC.GetAllocatedBytesForCurrentThread();
                int openingChecks = cursor.VerifiedMarks;
                cursor.Advance(tick, applied);
                long after = GC.GetAllocatedBytesForCurrentThread();
                if (!SHA256.HashData(cursor.Game.SaveState()).AsSpan().SequenceEqual(expected))
                    throw new InvalidDataException("Repeated fork changed the workload result.");
                if (i < 0) continue;
                opening[i] = middle - before;
                advance[i] = after - middle;
                seeks[i] = SeekWork(source, cursor, checkpoint, from, start, openingChecks);
            }
            return new { opening, advance, seeks };
        }
    }
}
