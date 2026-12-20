#nullable enable
using System;
using System.IO;
using Crossing;
using Source = Crossing.WatchReadbackOrder.Source;

internal static class WatchReadbackChecks
{
    internal static void Run()
    {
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
        if (order.Reserve(Shot(9, 2)) != 0) throw new InvalidOperationException("Lost Watch slot.");
        Reject(() => order.Publish(Shot(3), false, Write));
        for (int i = 1; i < WatchReadbackOrder.Capacity; ++i) order.Publish(Shot(3 + i), false, Write);
        Reject(order.RequireDrained);
        order.Publish(Shot(9, 2), false, Write);
        order.RequireDrained();
        Reject(() => order.Publish(Shot(9, 2), false, Write));
        if (writes != WatchReadbackOrder.Capacity + 1) throw new InvalidOperationException("Lost Watch result.");
        Console.WriteLine("PASS Watch readback identity, ordered publication, failure, backpressure and drain");
    }
}
