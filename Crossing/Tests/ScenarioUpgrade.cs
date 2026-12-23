#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text;
using System.Text.Json;

namespace Crossing
{
    // Offline data conversion only. No simulation, source writes or updates to expected results.
    internal static class ScenarioUpgrade
    {
        // Historical IDs are part of the v0 file format. Never regenerate from today's enum.
        private const int V0Simulation = 1;
        private static readonly Dictionary<int, string> V0Actions = new()
        {
            [0] = "Commit", [1] = "Train", [2] = "March", [3] = "Concede",
            [4] = "Gather", [5] = "Build", [6] = "Attack", [7] = "Rally",
            [8] = "Stop", [9] = "Tune", [10] = "Pause", [11] = "Step",
            [12] = "Repair", [13] = "Research", [14] = "CancelResearch", [15] = "Stance",
            [16] = "Duty", [17] = "Maintain", [18] = "Reserve", [19] = "RallyNode",
            [20] = "Shelter", [21] = "Evacuate", [22] = "HoldPost", [23] = "Grid",
            [24] = "Recover", [25] = "CancelJob", [26] = "Breach", [27] = "Engineer",
            [28] = "Escort", [29] = "TuneActor", [30] = "TuneFuture", [31] = "Face",
            [32] = "Signal", [33] = "Resupply", [34] = "ClearSite", [35] = "Found",
            [36] = "SiteBridge", [37] = "PlaceBase", [38] = "PlaceDepot", [39] = "PlaceTower",
            [40] = "ResumeSite", [41] = "SiteWorks", [42] = "FoundHome", [43] = "PlaceDock",
            [44] = "Land", [45] = "PlaceHall", [46] = "PlaceClinic", [47] = "PlaceSubstation",
            [48] = "PlaceRadiator", [49] = "PlaceWorkshop", [50] = "PlaceCrane", [51] = "Operate",
        };

        private static InvalidDataException Review(string reason) =>
            new InvalidDataException($"Scenario upgrade requires review: {reason}.");

        internal static void CheckActions(IEnumerable<(int Id, string Name)> actions)
        {
            var seen = new HashSet<int>();
            foreach (var (id, name) in actions)
            {
                if (!seen.Add(id)) throw Review($"reused Maneuver ID {id}");
                if (V0Actions.TryGetValue(id, out var prior) && name != prior)
                    throw Review($"Maneuver ID {id} changed from {prior} to {name}");
            }
            foreach (var (id, name) in V0Actions)
                if (!seen.Contains(id)) throw Review($"removed Maneuver {name} ({id})");
        }

        private static int Integer(JsonElement obj, string key) =>
            obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(key, out var value) &&
                value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out int n)
                    ? n : throw Review($"missing or invalid integer '{key}'");

        internal static string Convert(string json)
        {
            if (json == null) throw Review("missing script");
            try
            {
                using var doc = ScenarioScript.Document(json);
                var root = doc.RootElement;
                int version = Integer(root, "version");
                string result = version == ScenarioScript.Version ? json :
                    version is 0 or 1 ? Upgrade(root, version) : throw Review($"unsupported script version {version}");
                // Validate all unchanged fields with the same parser that will run the scenario.
                _ = ScenarioScript.Assertions(result);
                return result;
            }
            // Unpaired UTF-16 surrogates can fail when decoding JSON keys or values.
            catch (Exception e) when (e is InvalidOperationException or ArgumentException)
            {
                throw new InvalidDataException("Scenario JSON: " + e.Message, e);
            }
        }

        private static string Upgrade(JsonElement root, int version)
        {
            using var buffer = new MemoryStream();
            using (var writer = new Utf8JsonWriter(buffer))
            {
                writer.WriteStartObject();
                writer.WriteNumber("version", ScenarioScript.Version);
                // Both legacy formats detached from the recording at the opening.
                if (!root.TryGetProperty("ai", out _)) { writer.WriteStartArray("ai"); writer.WriteEndArray(); }
                if (version == 0)
                {
                    int simulation = root.TryGetProperty("simulation", out _) ? Integer(root, "simulation") : V0Simulation;
                    if (simulation != V0Simulation || simulation != Duel.SimulationVersion)
                        throw Review($"v0 simulation {simulation} incompatible with simulation {Duel.SimulationVersion}");
                    CheckActions(Enum.GetNames<Maneuver>().Select(name => ((int)Enum.Parse<Maneuver>(name), name)));
                    writer.WriteNumber("tick", Integer(root, "restoreTick"));
                    if (!root.TryGetProperty("perspective", out _)) writer.WriteNumber("perspective", 0);
                }
                foreach (var field in root.EnumerateObject())
                {
                    if (field.Name == "version") continue;
                    if (version == 1) { Copy(writer, field); continue; }
                    switch (field.Name)
                    {
                        case "simulation": case "restoreTick": break;
                        case "applied": case "actors": case "perspective": case "ai": Copy(writer, field); break;
                        case "steps": Steps(writer, field.Value); break;
                        default: throw Review($"unknown v0 field '{field.Name}'");
                    }
                }
                writer.WriteEndObject();
            }
            return Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length);
        }

        // Keep every untouched value verbatim, including escaped strings and assertion subtrees.
        private static void Copy(Utf8JsonWriter writer, JsonProperty field)
        {
            writer.WritePropertyName(field.Name);
            writer.WriteRawValue(field.Value.GetRawText(), skipInputValidation: true);
        }

        private static void Steps(Utf8JsonWriter writer, JsonElement steps)
        {
            if (steps.ValueKind != JsonValueKind.Array) throw Review("expected v0 steps array");
            writer.WriteStartArray("steps");
            foreach (var step in steps.EnumerateArray())
            {
                if (step.ValueKind != JsonValueKind.Object) throw Review("expected v0 step object");
                writer.WriteStartObject();
                foreach (var op in step.EnumerateObject())
                {
                    if (op.Name == "order")
                    {
                        int action = Integer(op.Value, "action");
                        if (!V0Actions.TryGetValue(action, out var name)) throw Review($"unknown v0 Maneuver ID {action}");
                        writer.WriteStartObject("order");
                        writer.WriteString("action", name);
                        foreach (var arg in op.Value.EnumerateObject())
                            if (arg.Name != "action") Copy(writer, arg);
                        writer.WriteEndObject();
                    }
                    else if (op.Name == "waitUntil")
                    {
                        writer.WriteStartObject("waitUntil");
                        writer.WriteNumber("timeout", Timeout(op.Value));
                        foreach (var arg in op.Value.EnumerateObject())
                            if (arg.Name != "timeoutSeconds") Copy(writer, arg);
                        writer.WriteEndObject();
                    }
                    else Copy(writer, op);
                }
                writer.WriteEndObject();
            }
            writer.WriteEndArray();
        }

        private static int Timeout(JsonElement wait)
        {
            const string problem = "waitUntil.timeoutSeconds must convert exactly to positive whole ticks";
            if (wait.ValueKind != JsonValueKind.Object || !wait.TryGetProperty("timeoutSeconds", out var value) ||
                value.ValueKind != JsonValueKind.Number || !value.TryGetDecimal(out var seconds) || seconds <= 0 ||
                !JsonElement.DeepEquals(value, JsonSerializer.SerializeToElement(seconds))) throw Review(problem);

            // Decimal multiplication alone can round a near-integer to an exact tick. Scale
            // back to the original integer coefficient before multiplying by the tick rate.
            var scale = BigInteger.Pow(10, seconds.Scale);
            var coefficient = new BigInteger(seconds * (decimal)scale);
            var ticks = BigInteger.DivRem(coefficient * Duel.Rate, scale, out var remainder);
            if (!remainder.IsZero || ticks > int.MaxValue) throw Review(problem);
            return (int)ticks;
        }
    }
}
