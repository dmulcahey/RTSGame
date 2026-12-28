#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using static Crossing.ScenarioFiles;

namespace Crossing
{
    public static partial class DuelChecks
    {
        internal static void ScenarioLimits()
        {
            // No tick advances, so every item needs its own ordinal. The
            // final digest still counts against the entry and payload limits.
            var game = new Duel(Arena.Ridge, Side.Custodians, Side.FarShore);
            using var recording = game.Record();
            for (int i = 0; i < RecordedMatch.MaximumEntries - 2; i++) game.Step();
            Require(game.Tick == 0 && recording.Error == null, "Unexpected early limit");
            var last = RecordedMatch.Read(recording.Capture().Encode());
            last.Verify();
            Require(last.InputCount + last.FingerprintCount == RecordedMatch.MaximumEntries, "Wrong boundary");
            game.Step();
            Require(recording.Error != null && game.Recording == null, "Unserializable terminal mark");
            recording.LastValid().Verify();
            Require(game.Apply(0, Ready) && game.Apply(1, Ready), "Recording failure stopped play");
            game.Step();
            Require(game.Tick == 1, "A full archive stopped the simulation");
            Console.WriteLine("PASS archive entry boundary, sealed prefix and gameplay continuation");
        }

        // Use the same deployment, clear ground and fixture operations as the
        // service tests. The archive retains the edit, even after a fork.
        internal static RecordedMatch StageUnits(string keys, int seed, int starts, int ticks)
        {
            var names = keys.Split(',');
            if (ticks < 1 || names.Length > 2 || names.Distinct().Count() != names.Length)
                throw new ArgumentException("Choose a positive duration and one or two distinct ground units.");
            var units = names.Select(RidgeScale.Get).ToArray();
            if (units[0].Faction is not Side side || units.Any(u =>
                u.Faction != side || u.Kind is not Hull kind || !RidgeStats.Mobile(kind) ||
                RidgeStats.Marine(kind) || kind == Hull.Lead))
                throw new ArgumentException("Use mobile ground units from the same faction. Leads already deploy.");
            var game = new Duel(Arena.Ridge,side,RidgeSeats.OtherFaction(side),RidgeConfig.Standard,
                survey:RidgeMap.Generate(seed,coverCount:RidgeConfig.Standard.CoverCount),deployments:starts);
            using var recording = game.Record(HostRecordings.SnapshotEvery,HostRecordings.FingerprintEvery,
                watch:true,seed:seed);
            CapacityStart(game);
            var field = game.View(0);
            var origin = CivicGround(field);
            int x = origin.X;
            foreach (var unit in units)
            {
                var kind = unit.Kind!.Value;
                game.CivicFixture(0,kind,x,origin.Y);
                x += game.Scale.Gap(kind,units[^1].Kind!.Value) + RidgeLayout.Clearance;
            }
            while (game.Tick < ticks && game.Winner < 0) game.Step();
            var result = recording.Capture();
            Require(result.Staged && result.EndTick == ticks,"Incomplete staged unit recording");
            return result;
        }

        internal static void ScenarioCaseChecks()
        {
            // A preset's cover count controls the physical survey, not just
            // the recorded rule digest. Check the actual restored terrain.
            var cover = RidgeConfig.Setting(RidgeConfig.CoverIndex);
            foreach (int count in new[] {cover.Min, cover.Max})
            {
                Require(RidgeConfig.Standard.TrySet(RidgeConfig.CoverIndex, count, out var rules),
                    "Invalid cover control");
                var control = ScenarioRules.Start(rules, ScenarioRules.DefaultSeed, 0);
                using var journal = control.Record();
                var replay = RecordedMatch.Read(journal.Capture().Encode()).Fork(0);
                Require(replay.Config.CoverCount == count && replay.View(0).Layout.CoverCount == count,
                    "Recorded preset and generated cover disagree");
            }
            foreach (string keys in new[]{"CU-Cradle,CU-Ward","FS-Thimble","CU-Heavy"})
            {
                var staged=StageUnits(keys,68231,0,15);
                var reloaded=RecordedMatch.Read(staged.Encode());
                reloaded.Verify();
                try { RecordedMatch.Decode(staged.Encode()); throw new Exception("Staged player import"); }
                catch (InvalidDataException) { }
                try { _ = new RidgeWatch(reloaded); throw new Exception("Staged player Watch"); }
                catch (InvalidDataException) { }
                var restored=reloaded.Fork(15);
                var view=restored.View(0);
                Require(reloaded.Staged && restored.CanWatch && view.Layout.SameSurvey(RidgeMap.Generate(68231,coverCount:RidgeConfig.Standard.CoverCount)) &&
                    keys.Split(',').All(key=>view.Units.Any(u=>u.Seat==0 &&
                        u.Kind==RidgeScale.Get(key).Kind && u.Health>0)),"Missing staged subject");
            }
            var game = new Duel(Arena.Ridge, Side.Custodians, Side.FarShore, survey:RidgeMap.Generate(890));
            using var recording = game.Record(75, 31, true);
            for (int t = 0; t < 341; t++) game.WatchTick();
            var match = recording.Capture();
            var recorded = ScenarioCommand.Branch(match, 89, -1, 189, "recorded");
            var fresh = ScenarioCommand.Branch(match, 89, -1, 189, "both");
            var held = ScenarioCommand.Branch(match, 89, -1, 189, "none");
            foreach (var branch in new[] {recorded, fresh, held}) branch.Verify();
            Require(recorded.EndTick == 278 && recorded.FinalFingerprint == fresh.FinalFingerprint &&
                recorded.FinalFingerprint != held.FinalFingerprint && match.Seed == fresh.Seed,
                "Recorded and fresh controllers or inactive alternative");
            var area = Directory.CreateTempSubdirectory("crossing-regression-");
            string root = area.FullName;
            string source = Path.Combine(root, "source.rcm");
            string original = Path.Combine(root, "original.json");
            const string script = @"{""version"":2,""tick"":89,""steps"":[
                {""expect"":{""view.Tick"":89}}, {""remember"":{""first"":""view.Tick""}},
                {""advance"":1}, {""waitUntil"":{""expect"":{""view.Tick"":91},""timeout"":1}},
                {""expect"":{""view.Tick"":{""delta"":""$first"",""eq"":2}}}]}";
            var bytes = match.Encode();
            try
            {
                Save(source, bytes);
                Save(original, Encoding.UTF8.GetBytes(script));
                try { Save(source, Array.Empty<byte>()); throw new Exception("Overwrote original"); }
                catch (IOException) { }
                string success = ScenarioCase.Run(original, source, root);
                string baseline = Path.Combine(success, "baseline.json");
                string repeat = ScenarioCase.Recheck(success, root);
                Require(Read(Path.Combine(success,"history.rcm")).SequenceEqual(Read(Path.Combine(repeat,"history.rcm"))) &&
                    Read(source).SequenceEqual(bytes) && File.ReadAllText(original) == script, "Recheck changed the recording or its script");

                string Failure(Action run, string expected)
                {
                    try { run(); throw new Exception("Unexpected regression success"); }
                    catch (Exception e) when (e.Data["ScenarioFolder"] is string)
                    {
                        string dir = (string)e.Data["ScenarioFolder"]!;
                        Require(e.Message.Contains(expected) && File.Exists(Path.Combine(dir,"review.json")) &&
                            !File.Exists(Path.Combine(dir,"baseline.json")) &&
                            Read(Path.Combine(dir,"original.rcm")).SequenceEqual(bytes), "Divergence passed or lost source " + e.Message);
                        return dir;
                    }
                }
                string unsupported = Path.Combine(root, "unsupported.json");
                Save(unsupported, Encoding.UTF8.GetBytes(script.Replace(@"""version"":2", @"""version"":1")));
                string denied = Failure(() => ScenarioCase.Run(unsupported, source, root), "unsupported script version");
                Failure(() => ScenarioCase.Recheck(denied, root), "unsupported script version");
                string bad = Path.Combine(root, "wrong.json");
                Save(bad, Encoding.UTF8.GetBytes(script.Replace(@"""eq"":2", @"""eq"":3")));
                string failed = Failure(() => ScenarioCase.Run(bad, source, root), "actual 2");
                string second = Failure(() => ScenarioCase.Recheck(failed, root), "actual 2");
                foreach (string d in new[] {failed,second})
                {
                    foreach (string name in new[]{"original.json","failure.json","review.json","recent.json"})
                        Require(File.Exists(Path.Combine(d,name)), "Missing " + name);
                    foreach (string name in new[]{"checkpoint.rcm","history.rcm","original.rcm"})
                        RecordedMatch.Read(Read(Path.Combine(d,name))).Verify();
                }
                using var doc = JsonDocument.Parse(Read(baseline));
                string expected = doc.RootElement.GetProperty("final").GetString()!;
                var changed = System.Text.Json.Nodes.JsonNode.Parse(Read(baseline))!.AsObject();
                changed["format"] = 0;
                string unsupportedBaseline = Path.Combine(root, "unsupported-baseline.json");
                Save(unsupportedBaseline, Encoding.UTF8.GetBytes(changed.ToJsonString()));
                Failure(() => ScenarioCase.Run(original, source, root, unsupportedBaseline), "regression format");
                string mark = Path.Combine(root, "changed-history.json");
                string digest = doc.RootElement.GetProperty("history").GetString()!;
                Require(digest == Hash(Read(Path.Combine(success,"history.rcm"))), "Unpinned branch history");
                Save(mark, Encoding.UTF8.GetBytes(File.ReadAllText(baseline).Replace(digest, new string('B',64))));
                Failure(() => ScenarioCase.Run(original, source, root, mark), "Branch history changed");
                string altered = Path.Combine(root, "prior.json");
                Save(altered, Encoding.UTF8.GetBytes(File.ReadAllText(baseline).Replace(expected, new string('A',64))));
                string stale = Failure(() => ScenarioCase.Run(original, source, root, altered), "Expected AAA");
                Failure(() => ScenarioCase.Recheck(stale, root), "Expected AAA");
                void RejectChangedBundle()
                {
                    try { ScenarioCase.Recheck(stale, root); throw new Exception("Replaced failed baseline"); }
                    catch (InvalidDataException) { }
                }
                string reportPath = Path.Combine(stale, "review.json");
                byte[] report = Read(reportPath);
                var missingHash = System.Text.Json.Nodes.JsonNode.Parse(report)!.AsObject();
                Require(missingHash.Remove("priorHash"), "Failure must identify the previous baseline");
                File.WriteAllText(reportPath, missingHash.ToJsonString());
                RejectChangedBundle();
                File.WriteAllBytes(reportPath, report);
                File.Copy(baseline, Path.Combine(stale, "prior.json"), true);
                RejectChangedBundle();
                File.Copy(baseline, Path.Combine(stale, "baseline.json"));
                RejectChangedBundle();
                Failure(() => ScenarioCase.Run(bad, source, root, baseline), "baseline changed");
                string blocked = Path.Combine(root, "removed.json");
                Save(blocked, Encoding.UTF8.GetBytes(script.Replace("advance","removed")));
                Failure(() => ScenarioCase.Run(blocked, source, root), "removed");
                Require(File.ReadAllText(baseline).Contains(expected) && File.ReadAllText(original) == script,
                    "Rewrote an accepted baseline or input");
            }
            catch
            {
                Console.Error.WriteLine("Kept regression test in " + root);
                throw;
            }
            area.Delete(true);
            Console.WriteLine("PASS unchanged assertions, failed recheck, pinned fingerprints, source preservation and controller branches");
        }
    }
}
