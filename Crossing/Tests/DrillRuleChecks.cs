#nullable enable
using System;
using System.Buffers.Binary;
using System.IO;
using Crossing;

// Independent Rescue limits and protocol ordinals. Keep these controls separate
// from Ridge settings and the engine's formation allocation guard.
internal static class DrillRuleChecks
{
    internal static void Run(Rules defaults)
    {
        Check(DrillSetting.Spacing, "spacing", "mm", 1600, 2600, 100, 1, 10);
        Check(DrillSetting.Speed, "speed", "mm/s", 1000, 12000, 500, 2, 9);
        Check(DrillSetting.Integrity, "integrity", "HP", 20, 1000, 10, 3, 11);
        Check(DrillSetting.Impact, "impact", "%", 0, 100, 10, 4, 12);

        void Check(DrillSetting field, string key, string unit, int min, int max, int step, int slot, byte command)
        {
            void Expect(bool ok, string reason)
            {
                if (!ok) throw new InvalidOperationException($"Drill {key} {reason}");
            }
            Expect(field.Key == key && field.Unit == unit && field.Min == min && field.Max == max &&
                field.Step == step && (byte)field.Kind == command, "descriptor");
            Expect(field.Adjust(min, true).X == min + step && field.Adjust(max, false).X == max - step &&
                field.Adjust(min + 1, false).X == min && field.Adjust(max - 1, true).X == max,
                "Admin increments");
            var drill = new Drill(defaults);
            Expect(drill.Accept(new Order(Command.Pause)), "pause");
            foreach (int value in new[] { min, min - 1, max, max + 1, min + 1 })
            {
                bool legal = min <= value && value <= max;
                // Independent seven-word frame. The sender must never have to
                // emit a bad message just to test the receiver.
                int[] words = { defaults.army, defaults.spacing, defaults.speed, defaults.integrity,
                    defaults.impact, defaults.sight, defaults.north };
                words[slot] = value;
                using var raw = new MemoryStream();
                using var writer = new BinaryWriter(raw);
                foreach (int word in words) writer.Write(word);
                raw.Position = 0;
                using var reader = new BinaryReader(raw);
                Rules? settings = null;
                try { settings = Rules.Read(reader); }
                catch (InvalidDataException) when (!legal) { }
                Expect((settings != null) == legal, $"rule admission {value}");
                if (settings != null)
                {
                    using var back = new MemoryStream();
                    using var output = new BinaryWriter(back);
                    settings.Write(output);
                    Expect(field.Value(settings) == value && raw.ToArray().AsSpan().SequenceEqual(back.ToArray()),
                        $"rule wire layout {value}");
                }

                // The host rejects an out-of-range order without dropping an
                // otherwise well-formed connection. Replay the actual packet.
                using var message = new MemoryStream();
                using var transport = new BinaryWriter(message);
                byte[] payload = LinkProtocol.Encode(new Order(field.Kind, value));
                Expect(payload.Length == 13 && payload[0] == command &&
                    BinaryPrimitives.ReadInt32LittleEndian(payload.AsSpan(1)) == value &&
                    BinaryPrimitives.ReadInt64LittleEndian(payload.AsSpan(5)) == 0, "order layout");
                LinkProtocol.WriteOrder(transport, payload);
                message.Position = 0;
                using var input = new BinaryReader(message);
                Order order = LinkProtocol.ReadOrder(input);
                ulong before = drill.Digest();
                Expect(order.X == value && order.Kind == field.Kind && order.Z == 0 && order.Squads.Length == 0 &&
                    drill.Accept(order) == legal, $"command admission {value}");
                Expect(drill.Paused && drill.Tick == 0, "edit advanced clock");
                Expect(legal ? field.Value(drill.Rules) == value : drill.Digest() == before, $"application {value}");
                if (legal && field.Kind == Command.Integrity)
                    Expect(Array.TrueForAll(drill.Units, w => w.Health == value), "living health scaling");
            }
        }
    }
}
