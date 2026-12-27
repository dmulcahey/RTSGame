#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using Crossing;
using Source = Crossing.WatchReadbackOrder.Source;

internal static class WatchReadbackChecks
{
    // Diagnostics owns the target across all shots. This cheap managed check
    // uses the real owner with stand-ins for Unity callbacks. Revisit the order
    // if pending readbacks stop borrowing the capture's resources.
    private enum Exit { Complete, CreateFailure, InvalidView, ReadbackFailure, Cancel }

    // No graphics device needed. The callback owns the copy and destination
    // until its ticket finishes. Recheck if the transfer or slot model changes.
    private sealed class Slot : WatchReadbackSlot
    {
        internal int Forgotten, Displays, Buffers;
        internal Exception? Failure;
        internal Slot(Action<Exception> report) : base(report) { }
        protected override void ForgetPublication() => Forgotten++;
        protected override void DisposePixels() => Buffers++;
        protected override void ReleaseDisplay()
        {
            Displays++;
            if (Failure != null) throw Failure;
        }
    }

    private static void CheckRetirement()
    {
        var errors = new List<Exception>();
        var first = new Slot(errors.Add) { Failure = new IOException("Failed first display release") };
        var pending = new Slot(errors.Add);
        var last = new Slot(errors.Add);
        using var audit = new MemoryStream();
        pending.Begin(3);
        if (!pending.Finish(3)) throw new InvalidOperationException("Missing completed Watch slot.");
        pending.Published();
        pending.Begin(4);
        if (pending.Finish(3)) throw new InvalidOperationException("Accepted stale Watch completion.");
        WatchReadbackSlot.Close(new[] { first, pending, last }, audit, errors.Add);
        if (errors.Count != 1 || errors[0] != first.Failure || first.Buffers != 1 ||
            last.Displays != 1 || last.Buffers != 1 || audit.CanWrite)
            throw new InvalidOperationException("Watch slot failure skipped another resource.");
        if (pending.Forgotten != 2 || pending.Displays != 1 || pending.Buffers != 0 ||
            pending.Finish(3) || pending.Displays != 1 || pending.Buffers != 0)
            throw new InvalidOperationException("Cancelled Watch slot retained publication or freed an active buffer.");
        if (pending.Finish(4) || pending.Finish(4))
            throw new InvalidOperationException("Published a cancelled Watch readback.");
        pending.Dispose();
        if (pending.Displays != 2 || pending.Buffers != 1 || pending.Forgotten != 2 || errors.Count != 1)
            throw new InvalidOperationException("Late Watch completion did not retire its resources exactly once.");
    }

    private static void CheckCapture(Exit exit)
    {
        var trace = new List<string>();
        var errors = new List<Exception>();
        var fault = new InvalidDataException("Watch capture failed");
        var secondary = new IOException("Target release failed");
        IEnumerator<object?> Record(WatchReadbackOwner target)
        {
            target.DestroyTarget = () => trace.Add("destroy");
            target.ReleaseTarget = () =>
            {
                trace.Add("release");
                if (exit == Exit.ReadbackFailure) throw secondary;
            };
            if (exit == Exit.CreateFailure) throw fault;
            target.RestoreCamera = () => trace.Add("restore");
            target.RemoveObserver = () => trace.Add("unsubscribe");
            if (exit == Exit.InvalidView) throw fault;
            try
            {
                yield return "pending";
                if (exit == Exit.ReadbackFailure) throw fault;
            }
            finally { trace.Add("readback"); }
        }

        var owner = new WatchReadbackOwner(Record, errors.Add);
        owner.RemoveLog = () => trace.Add("log");
        bool failed = false;
        try
        {
            if (!owner.MoveNext() || !Equals(owner.Current, "pending") || trace.Count != 0)
                throw new InvalidOperationException("Watch released a pending capture.");
            if (exit == Exit.Cancel) owner.Dispose();
            else if (owner.MoveNext()) throw new InvalidOperationException("Unexpected Watch frame.");
        }
        catch (InvalidDataException error) when (ReferenceEquals(error, fault)) { failed = true; }

        string expected = exit switch
        {
            Exit.CreateFailure => "release destroy log",
            Exit.InvalidView => "unsubscribe restore release destroy log",
            _ => "readback unsubscribe restore release destroy log"
        };
        if (failed != (exit is Exit.CreateFailure or Exit.InvalidView or Exit.ReadbackFailure) ||
            string.Join(" ", trace) != expected || errors.Count != (exit == Exit.ReadbackFailure ? 1 : 0) ||
            errors.Count > 0 && errors[0] != secondary)
            throw new InvalidOperationException($"Watch teardown {exit} expected {expected}, got {string.Join(" ", trace)}.");
        // A late desk teardown can follow normal completion or cancellation.
        owner.Dispose();
        if (owner.MoveNext() || string.Join(" ", trace) != expected)
            throw new InvalidOperationException("Watch capture retired twice.");
    }

    internal static void Run()
    {
        foreach (Exit exit in Enum.GetValues<Exit>()) CheckCapture(exit);
        CheckRetirement();
        var order = new WatchReadbackOrder();
        int writes = 0;
        void Write() => writes++;
        static Source Shot(int frame, int generation = 1, string label = "bank",
            string row = "match/100/7/west/pose", int width = 1440, int height = 900, string format = "sRGB")
            => new(frame, generation, label, row, width, height, format);

        static void Reject(Action attempt)
        {
            try { attempt(); }
            catch (InvalidDataException) { return; }
            throw new InvalidOperationException("Invalid Watch readback accepted.");
        }

        Reject(() => order.Publish(Shot(3), false, Write));
        order.Reserve(Shot(3));
        Reject(() => order.Reserve(Shot(3)));
        Reject(() => order.Reserve(Shot(2)));
        Reject(() => order.Reserve(Shot(4, 0)));
        for (int i = 1; i < WatchReadbackOrder.Capacity; ++i) order.Reserve(Shot(3 + i));
        try
        {
            order.RequireRoom(9, "dock");
            throw new InvalidOperationException("Full Watch queue allowed a new capture.");
        }
        catch (TimeoutException error) when (error.Message.Contains("bank") && error.Message.Contains("dock")) { }
        Reject(() => order.Reserve(Shot(9)));
        Reject(order.RequireDrained);
        Reject(() => order.Publish(Shot(3), true, Write));
        foreach (var wrong in new[] { Shot(4), Shot(3, 2), Shot(3, label:"other"), Shot(3, width:1439),
            Shot(3, height:899), Shot(3, format:"linear"), Shot(3, row:"other/100/7/west/pose"),
            Shot(3, row:"match/101/7/west/pose"), Shot(3, row:"match/100/8/west/pose"),
            Shot(3, row:"match/100/7/east/pose"), Shot(3, row:"match/100/7/west/home") })
            Reject(() => order.Publish(wrong, false, Write));
        Reject(() => order.Publish(Shot(3), false, () => throw new InvalidDataException("Failed write")));
        if (!order.Full || writes != 0) throw new InvalidOperationException("Failed readback advanced the queue.");
        order.Publish(Shot(3), false, Write);
        order.RequireRoom(9, "dock");
        if (order.Reserve(Shot(9, 2)) != 0) throw new InvalidOperationException("Lost Watch slot.");
        Reject(() => order.Publish(Shot(3), false, Write));
        for (int i = 1; i < WatchReadbackOrder.Capacity; ++i) order.Publish(Shot(3 + i), false, Write);
        Reject(order.RequireDrained);
        order.Publish(Shot(9, 2), false, Write);
        order.RequireDrained();
        Reject(() => order.Publish(Shot(9, 2), false, Write));
        if (writes != WatchReadbackOrder.Capacity + 1) throw new InvalidOperationException("Lost Watch result.");
        Console.WriteLine("PASS Watch readback identity, ordered publication, failure, backpressure, drain and target teardown");
    }
}
