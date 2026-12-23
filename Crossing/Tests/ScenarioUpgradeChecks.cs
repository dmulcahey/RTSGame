#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace Crossing
{
    public static partial class DuelChecks
    {
        internal static void ScenarioUpgradeChecks()
        {
            const string expected = @"{ ""hall.State"":""Bl\u006fcked"", ""view.Stock"":""$action"" }";
            const string waited = @"{""count.0.Cradle"":1,""view.Tick"":{ ""delta"":""$timeoutSeconds"", ""ge"": 1 }}";
            const string legacy = @"{
                ""version"":0, ""restoreTick"":413, ""applied"":9,
                ""actors"":{""hall"":{""id"":21,""kind"":""Hall""}},
                ""steps"":[
                    {""remember"":{""action"":""view.Stock"",""timeoutSeconds"":""view.Tick""}},
                    {""advance"":1},
                    {""expect"":" + expected + @"},
                    {""actors"":{""left"":{""id"":7}}},
                    {""order"":{""action"":2,""unit"":""left"",""x"":-100,""y"":""$action""}},
                    {""waitUntil"":{""expect"":" + waited + @",""timeoutSeconds"":1.2}},
                    {""perspective"":1},{""ai"":[0]}
                ]}";
            string current = ScenarioUpgrade.Convert(legacy);
            Require(current == ScenarioUpgrade.Convert(legacy) && ReferenceEquals(current, ScenarioUpgrade.Convert(current)),
                "Conversion must be deterministic, idempotent and pass current scripts through unchanged");
            using var converted = JsonDocument.Parse(current);
            var root = converted.RootElement;
            var steps = root.GetProperty("steps");
            var order = steps[4].GetProperty("order");
            var wait = steps[5].GetProperty("waitUntil");
            Require(root.GetProperty("version").GetInt32() == ScenarioScript.Version && root.GetProperty("tick").GetInt32() == 413 &&
                !root.TryGetProperty("restoreTick", out _) && root.GetProperty("applied").GetInt32() == 9 &&
                root.GetProperty("perspective").GetInt32() == 0 && root.GetProperty("ai").GetArrayLength() == 0 &&
                root.GetProperty("actors").GetProperty("hall").GetProperty("id").GetInt32() == 21,
                "Wrong v0 restore point, defaults, applied offset or actor ID");
            Require(order.GetProperty("action").GetString() == "March" && order.GetProperty("unit").GetString() == "left" &&
                order.GetProperty("x").GetInt32() == -100 && order.GetProperty("y").GetString() == "$action" &&
                wait.GetProperty("timeout").GetInt32() == 36 && !wait.TryGetProperty("timeoutSeconds", out _),
                "Wrong v0 maneuver, arguments or tick conversion");
            Require(steps[2].GetProperty("expect").GetRawText() == expected && wait.GetProperty("expect").GetRawText() == waited &&
                ScenarioScript.Assertions(current) == 4 && steps[6].GetProperty("perspective").GetInt32() == 1 &&
                steps[7].GetProperty("ai")[0].GetInt32() == 0, "Changed assertion, memory reference or step order");

            using var exponential = JsonDocument.Parse(ScenarioUpgrade.Convert(legacy.Replace("1.2", "10e-1")));
            Require(exponential.RootElement.GetProperty("steps")[5].GetProperty("waitUntil").GetProperty("timeout").GetInt32()
                == Duel.Rate, "Exact exponent timeout conversion");
            string Variant(string key) => legacy.Replace(@"""version"":0", @"""version"":0," + key);
            using var explicitSeats = JsonDocument.Parse(ScenarioUpgrade.Convert(Variant(@"""simulation"":1,""perspective"":1,""ai"":[1,0]")));
            Require(explicitSeats.RootElement.GetProperty("perspective").GetInt32() == 1 &&
                explicitSeats.RootElement.GetProperty("ai").GetRawText() == "[1,0]" &&
                !explicitSeats.RootElement.TryGetProperty("simulation", out _), "Overwrote explicit v0 settings");

            static void Review(Action check, string detail)
            {
                try { check(); }
                catch (InvalidDataException ex) when (ex.Message.Contains(detail, StringComparison.OrdinalIgnoreCase)) { return; }
                throw new InvalidOperationException("Expected scenario upgrade review for " + detail);
            }
            static void Reject(string json, string detail) => Review(() => ScenarioUpgrade.Convert(json), detail);
            // Only offline conversion may preserve the old clock-only default.
            const string v1 = @"{""version"":1,""tick"":413,""applied"":9,""steps"":[
                {""advance"":1}, {""expect"":{ ""view.Tick"":414 }}, {""ai"":[1]}]}";
            Review(() => ScenarioScript.Assertions(v1), "version");
            string migrated = ScenarioUpgrade.Convert(v1);
            using var prior = JsonDocument.Parse(v1);
            using var updated = JsonDocument.Parse(migrated);
            Require(updated.RootElement.GetProperty("version").GetInt32() == ScenarioScript.Version &&
                updated.RootElement.GetProperty("ai").GetArrayLength() == 0 &&
                prior.RootElement.EnumerateObject().Where(f => f.Name != "version").All(f =>
                    updated.RootElement.GetProperty(f.Name).GetRawText() == f.Value.GetRawText()),
                "Changed v1 branch, cursor, steps or assertions");
            using var fresh = JsonDocument.Parse(ScenarioUpgrade.Convert(v1.Replace(@"""tick"":", @"""ai"":[1,0],""tick"":")));
            Require(fresh.RootElement.GetProperty("ai").GetRawText() == "[1,0]", "Overwrote v1 controllers");
            Reject(v1.Replace(@"""tick"":", @"""ai"":null,""tick"":"), "array");
            Reject(v1.Replace(@"""version"":1", @"""version"":3"), "version");
            Reject("[]", "version");
            Reject("{", "JSON");
            Reject(Variant(@"""simulation"":2"), "simulation");
            Reject(legacy.Replace("hall.State", @"\ud800.State"), "JSON");
            Reject(Variant(@"""tick"":413"), "tick");
            Reject(Variant(@"""oldBalance"":1"), "oldBalance");
            Reject(legacy.Replace("restoreTick", "other"), "restoreTick");
            Reject(legacy.Replace(@"""action"":2", @"""action"":""2"""), "action");
            Reject(legacy.Replace(@"""action"":2", @"""action"":256"), "Maneuver");
            Reject(legacy.Replace(@"""action"":2", @"""action"":2,""removed"":0"), "removed");
            Reject(legacy.Replace("1.2", @"""1.2"""), "timeoutSeconds");
            foreach (var seconds in new[] { "0", "-1", "0.01", "1e30", "1e10000", "71582788.3", "0.3333333333333333333333333333",
                "3.3333333333333333333333333333", "0.099999999999999999999999999999999999", "1.200000000000000000000000000000001" })
                Reject(legacy.Replace("1.2", seconds), "timeoutSeconds");
            Reject(legacy.Replace(@"""timeoutSeconds"":1.2", @"""timeout"":1"), "timeoutSeconds");
            Reject(legacy.Replace(@"""timeoutSeconds"":1.2", @"""timeoutSeconds"":1.2,""timeout"":1"), "timeout");
            Reject(Variant(@"""ver\u0073ion"":0"), "version");
            Reject(current.Replace(@"""view.Stock"":", @"""view.Stock"":8,""view.Stock"":"), "view.Stock");
            Reject(legacy.Replace(@"""count.0.Cradle"":", @"""count.0.Cradle"":0,""count.0.Cradle"":"), "count.0.Cradle");
            Reject(legacy.Replace("view.Stock", "view.Removed"), "view.Removed");

            var actions = Enum.GetNames<Maneuver>().Select(n => (Id: (int)Enum.Parse<Maneuver>(n), Name: n)).ToArray();
            ScenarioUpgrade.CheckActions(actions.Append((actions.Max(a => a.Id) + 1, "Future")));
            Review(() => ScenarioUpgrade.CheckActions(actions.Append((2, "Alias"))), "reused");
            Review(() => ScenarioUpgrade.CheckActions(actions.Where(a => a.Id != 2)), "removed");
            Review(() => ScenarioUpgrade.CheckActions(actions.Where(a => a.Id != 2).Append((2, "Different"))), "changed");
            Console.WriteLine("PASS v0 and v1 scenario upgrades, branch and assertion preservation and review gates");
        }
    }
}
