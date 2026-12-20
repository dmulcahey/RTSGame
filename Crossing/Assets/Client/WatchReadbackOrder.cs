#if CROSSING_DIAGNOSTICS || NET
#nullable enable
using System;
using System.IO;

namespace Crossing
{
    // Slots stay owned until the matching result is published. A callback may
    // finish early, but cannot advance the writer past another required image.
    internal sealed class WatchReadbackOrder
    {
        // The frozen row includes the source, plan, cursor, seat and lens.
        internal readonly struct Source
        {
            internal readonly int Frame, Generation, Width, Height;
            internal readonly string Label, Row, Format;

            internal Source(int frame, int generation, string label, string row, int width, int height, string format)
            {
                Frame = frame;
                Generation = generation;
                Label = label;
                Row = row;
                Width = width;
                Height = height;
                Format = format;
            }
        }

        internal const int Capacity = 3;
        private readonly Source[] requests = new Source[Capacity];
        private int lastFrame = -1, generation, count;
        internal int Head { get; private set; }
        internal bool Full => count == Capacity;
        internal bool Pending => count != 0;
        internal Source First => Pending ? requests[Head] : throw new InvalidDataException("Unexpected Watch result.");

        internal int Reserve(Source source)
        {
            if (Full || source.Frame <= lastFrame || source.Generation < generation ||
                source.Width <= 0 || source.Height <= 0 || string.IsNullOrEmpty(source.Row) ||
                string.IsNullOrEmpty(source.Label) || string.IsNullOrEmpty(source.Format))
                throw new InvalidDataException("Invalid or out-of-order Watch capture " + source.Label);
            int index = (Head + count++) % Capacity;
            requests[index] = source;
            lastFrame = source.Frame;
            generation = source.Generation;
            return index;
        }

        internal void Publish(Source actual, bool failed, Action write)
        {
            var expected = First;
            if (failed || !expected.Equals(actual))
                throw new InvalidDataException($"Failed or mismatched Watch readback {expected.Label} at frame {expected.Frame}.");
            write();
            requests[Head] = default;
            Head = (Head + 1) % Capacity;
            count--;
        }

        internal void RequireDrained()
        {
            if (Pending) throw new InvalidDataException("Missing Watch readback " + First.Label);
        }
    }
}
#endif
