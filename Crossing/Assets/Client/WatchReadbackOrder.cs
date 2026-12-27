#if CROSSING_DIAGNOSTICS || NET
#nullable enable
using System;
using System.Collections.Generic;
using System.IO;

namespace Crossing
{
    // The capture iterator owns the camera target outside its nested readback
    // iterators. Always unwind those first, even when the desk is destroyed.
    internal sealed class WatchReadbackOwner : IDisposable
    {
        private readonly Action<Exception> report;
        private IEnumerator<object?>? recording;
        internal Action? RemoveObserver, RestoreCamera, ReleaseTarget, DestroyTarget, RemoveLog;

        internal WatchReadbackOwner(Func<WatchReadbackOwner,IEnumerator<object?>> capture, Action<Exception> report)
        {
            this.report = report;
            recording = capture(this);
        }

        internal object? Current => recording?.Current;

        internal bool MoveNext()
        {
            if (recording == null) return false;
            try { if (recording.MoveNext()) return true; }
            catch { Dispose(); throw; }
            Dispose();
            return false;
        }

        internal static void Attempt(Action? action, Action<Exception> report)
        {
            try { action?.Invoke(); }
            catch (Exception error) { report(error); }
        }

        public void Dispose()
        {
            var run = recording;
            if (run == null) return;
            recording = null;
            // A failed release must neither hide the recording fault nor
            // prevent the remaining resources from being retired.
            Attempt(run.Dispose, report);
            Attempt(RemoveObserver, report);
            Attempt(RestoreCamera, report);
            Attempt(ReleaseTarget, report);
            Attempt(DestroyTarget, report);
            Attempt(RemoveLog, report);
            RemoveObserver = RestoreCamera = ReleaseTarget = DestroyTarget = RemoveLog = null;
        }
    }

    // Only a matching completion can end GPU ownership. Cancellation drops
    // publication state immediately and leaves an in-flight slot to its callback.
    internal abstract class WatchReadbackSlot : IDisposable
    {
        private readonly Action<Exception> report;
        private int? pending;
        private bool closed;

        protected WatchReadbackSlot(Action<Exception> report) => this.report = report;
        protected abstract void ForgetPublication();
        protected abstract void ReleaseDisplay();
        protected abstract void DisposePixels();

        internal void Begin(int frame)
        {
            if (closed || pending.HasValue) throw new InvalidOperationException("Watch slot unavailable.");
            pending = frame;
        }

        internal bool Finish(int frame)
        {
            if (pending != frame) return false;
            pending = null;
            if (!closed) return true;
            Retire();
            return false;
        }

        internal void Published()
        {
            if (closed || pending.HasValue) throw new InvalidOperationException("Unfinished Watch slot.");
            ForgetPublication();
            ReleaseDisplay();
        }

        private void Retire()
        {
            WatchReadbackOwner.Attempt(ReleaseDisplay, report);
            WatchReadbackOwner.Attempt(DisposePixels, report);
        }

        public void Dispose()
        {
            if (closed) return;
            closed = true;
            WatchReadbackOwner.Attempt(ForgetPublication, report);
            if (!pending.HasValue) Retire();
        }

        internal static void Close(WatchReadbackSlot[] slots, IDisposable audit, Action<Exception> report)
        {
            foreach (var slot in slots) WatchReadbackOwner.Attempt(slot.Dispose, report);
            WatchReadbackOwner.Attempt(audit.Dispose, report);
        }
    }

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

        internal void RequireRoom(int frame, string label)
        {
            // Waiting another player frame would change the next motion sample.
            if (Full) throw new TimeoutException($"Late Watch readback {First.Label} at frame {First.Frame}. " +
                $"All {Capacity} slots still occupied at {label} frame {frame}.");
        }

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
