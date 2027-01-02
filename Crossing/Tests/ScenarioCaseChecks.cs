#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using static Crossing.ScenarioFiles;

namespace Crossing
{
    public sealed partial class MatchRecording
    {
        // Probe the production admission arithmetic without constructing
        // millions of additional operations just to represent the tail.
        internal bool CheckEntryRoom(int entries) => Reserve(0,entries:entries);
    }

    public static partial class DuelChecks
    {
        internal static void ScenarioLimits()
        {
            // Archive growth must not authorize unbounded scenario work.
            string Script(int timeout) => JsonSerializer.Serialize(new
            {
                version=ScenarioScript.Version,tick=0,
                steps=new object[] { new { advance=999_999 },
                    new { waitUntil=new { expect=new System.Collections.Generic.Dictionary<string,int>
                        { ["view.Tick"]=1_000_000 },timeout } } }
            });
            Require(ScenarioScript.Assertions(Script(1))==1,"Rejected last script tick");
            RejectRecording(()=>ScenarioScript.Assertions(Script(2)),"script exceeds the operation budget");
            Scenario.Isolated(WideCheckpointArchive);
            // Hold the clock. These deliberately rejected commands exercise
            // the 21 x 49,878 operation regression, not a populated battle.
            var game = new Duel(Arena.Ridge, Side.Custodians, Side.FarShore);
            using var recording = game.Record();
            const int redeployments=21, orders=49_878;
            for(int batch=0;batch<redeployments;batch++)
                for(int actor=1;actor<=orders;actor++)
                    if(game.Apply(-1,new Directive(Maneuver.Stop,actor)))
                        throw new InvalidOperationException("An invalid seat directed a unit.");
            game.Step();
            Require(game.Tick == 0 && recording.Error == null, "Unexpected early limit");
            var last = RecordedMatch.Read(recording.Capture().Encode());
            last.Verify();
            Require(last.InputCount==checked(redeployments*orders+1) && last.Inputs[^1].Origin==InputOrigin.IdleStep &&
                last.Input(orders-1).Order.Unit==orders && last.Input(orders).Order.Unit==1 &&
                last.Position(0,true)==0 && last.Position(0)==last.InputCount,
                "Long command history lost a held-clock operation");
            var cursor=last.Open(0,orders);
            int boundary=last.InputCount-1;
            cursor.Seek(0,boundary);
            Require(cursor.Applied==boundary,"Long recording seek lost the applied count.");
            var clip=last.Window(0,0,boundary-MatchInputJournal.PageSize,boundary);
            Require(clip.InputCount==MatchInputJournal.PageSize && clip.Input(clip.InputCount-1).Order.Unit==orders,
                "Long command window lost an endpoint.");
            RecordedMatch.Read(clip.Encode()).Verify();
            int remaining=RecordedMatch.MaximumEntries-last.InputCount-last.FingerprintCount;
            Require(remaining==recording.RemainingEntries && recording.CheckEntryRoom(remaining) &&
                !recording.CheckEntryRoom(checked(remaining+1)), "Wrong entry reserve boundary");
            Require(recording.Error?.Contains("entry limit")==true && game.Recording == null, "Unserializable terminal mark");
            var prefix=recording.LastValid();
            prefix.Verify();
            Require(prefix.EndTick==0 && prefix.InputCount==0,"Recovery included unsealed commands");
            Require(game.Apply(0, Ready) && game.Apply(1, Ready), "Recording failure stopped play");
            game.Step();
            Require(game.Tick == 1, "A full archive stopped the simulation");
            Scenario.ObserveOutcome("play-continues-after-detach",new {
                Limit="entry",HeldInputs=last.InputCount,SealedInput=prefix.InputCount,
                SealedTick=prefix.EndTick,EndTick=game.Tick,Detached=game.Recording==null },
                "SCENARIO_LIMITS.DuelChecks.ScenarioLimits");
            Console.WriteLine($"PASS {last.InputCount} held operations, entry boundary {RecordedMatch.MaximumEntries}, sealed prefix and continuation");
        }

        // Use the production deployment and check the actual mobile
        // footprints before staging. The archive retains the edit after a fork.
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
            var first=units[0].Kind!.Value;
            var stands=units.Length==1 ? new[]{(Kind:first,DX:0)} :
                new[]{(Kind:first,DX:0),
                    (Kind:units[1].Kind!.Value,DX:game.Scale.Gap(first,units[1].Kind!.Value)+RidgeLayout.Clearance)};
            var origin=CivicUnitGround(game,0,stands);
            foreach(var (kind,dx) in stands) game.CivicFixture(0,kind,origin.X+dx,origin.Y);
            while (game.Tick < ticks && game.Winner < 0) game.Step();
            var result = recording.Capture();
            Require(result.Staged && result.EndTick == ticks,"Incomplete staged unit recording");
            return result;
        }

        internal static void CheckoutFixtures()
        {
            string root = Path.Combine(Directory.GetCurrentDirectory(), "Tests", "Fixtures", "Scenarios");
            SyntheticScenarioFixtureChecks(Path.Combine(root, ScenarioCase.ClockFixture), Path.Combine(root, ScenarioCase.AdminFixture));
            RenewalSourceControls(Path.Combine(root,ScenarioCase.RenewalFixture));
            OccupiedSourceControls(root);
            SituationSelectionControls();
        }

        private static void RenewalSourceControls(string original)
        {
            ScenarioCase.VerifySynthetic(original);
            var area=Directory.CreateTempSubdirectory("crossing-renewal-admission-");
            try
            {
                var bundle=Directory.CreateDirectory(Path.Combine(PhysicalFolder(area),ScenarioCase.RenewalFixture)).FullName;
                foreach(string name in new[]{"original.rcm","deposits.json","expected.json","source.json"})
                    File.WriteAllBytes(Path.Combine(bundle,name),Read(Path.Combine(original,name)));
                string provenance=Path.Combine(bundle,"source.json");
                string source=File.ReadAllText(provenance);
                void Reject(string detail)
                {
                    try { ScenarioCase.VerifySynthetic(bundle); }
                    catch(InvalidDataException error) when(error.Message.Contains(detail,StringComparison.Ordinal)) { return; }
                    throw new InvalidOperationException("Missed staged renewal refusal: "+detail);
                }

                File.WriteAllText(provenance,source.Replace("simulator-generated","protected-history"));
                Reject("provenance");
                File.WriteAllText(provenance,source);

                string deposits=Path.Combine(bundle,"deposits.json");
                var reviewed=Read(deposits);
                File.Delete(deposits);
                Reject("Missing or linked staged renewal companion");
                byte[] substituted=Encoding.UTF8.GetBytes(Text(reviewed)+"\n");
                File.WriteAllBytes(deposits,substituted);
                File.WriteAllText(provenance,source.Replace(Hash(reviewed).ToLowerInvariant(),Hash(substituted).ToLowerInvariant()));
                Reject("Substituted staged renewal companions");
            }
            finally { area.Delete(true); }
        }

        // Use the managed readers directly. A direct comparison or promotion
        // must not reinterpret a conflicting owner after Python has checked it.
        private static void SituationSelectionControls()
        {
            const string key = "ACTION_QUERY.GatherWhileCarrying.Seat0";
            const string member = "action-query-courier-0";
            const string cases = "\"cases\":{\"" + key + "\":[\"" + member + "\"]}";
            foreach (string json in new[] { "{\"version\":1," + cases + "}", "{ " + cases + ", \"version\": 1 }" })
                Require(Scenario.Situation.ReadMembers(json,key).SetEquals(new[]{member}), "Changed saved case owner");
            foreach (string json in new[]
            {
                "{\"version\":2," + cases + "}", "{\"version\":1.0," + cases + "}",
                "{\"version\":true," + cases + "}", "{\"version\":2,\"version\":1," + cases + "}",
                "{\"version\":1,\"cases\":{}," + cases + "}", "{\"version\":1,\"other\":0," + cases + "}",
                "{\"version\":1,\"cases\":{\"" + key + "\":[\"other\"],\"" + key + "\":[\"" + member + "\"]}}",
                "{\"version\":1,\"cases\":{\"" + key + "\":[\"" + member + "\",\"" + member + "\"]}}",
                "{\"version\":1,\"cases\":{\"" + key + "\":[\"../other\"]}}"
            }) RejectRecording(()=>Scenario.Situation.ReadMembers(json,key),"ambiguous saved-case input " + json);

            Scenario.Situation.PromotionSelection Selection(string fields)
            {
                using var stream = new MemoryStream(Encoding.UTF8.GetBytes("[{" + fields + "}]"));
                return Scenario.Situation.ReadPromotionSelection(stream).Single();
            }
            const string site = "\"Site\":\"repeated-site\",\"Occurrence\":0";
            const string recipe = "\"Recipe\":\"prepared-case\",\"Tick\":null,\"Applied\":null";
            var expected = new Scenario.Situation.PromotionSelection("repeated-site",0,"prepared-case",null,null);
            Require(Selection(site + "," + recipe)==expected && Selection(recipe + "," + site)==expected,
                "Changed compiler marker selection");
            RejectRecording(()=>Selection("\"Site\":\"other\"," + site + "," + recipe),"duplicate compiler site");
            RejectRecording(()=>Selection("\"Recipe\":\"other\"," + site + "," + recipe),"duplicate compiler recipe");
            RejectRecording(()=>Selection("\"AppliedAt\":0," + site + "," + recipe),"unknown compiler cursor");
        }

        private static void OccupiedSourceControls(string root)
        {
            const string assigned="shared-approach-assigned", reversed="shared-approach-reversed";
            var area=Directory.CreateTempSubdirectory("crossing-cut-admission-");
            try
            {
                var bundle=Directory.CreateDirectory(Path.Combine(PhysicalFolder(area),assigned)).FullName;
                var input=Path.Combine(bundle,"source.json");
                var archive=Path.Combine(bundle,"original.rcm");
                void Reject(string reason)
                {
                    try { ScenarioCase.VerifySynthetic(bundle); }
                    catch(InvalidDataException error) when(error.Message.Contains(reason,StringComparison.Ordinal)) { return; }
                    throw new InvalidOperationException("Missed occupied fixture refusal: "+reason);
                }

                // Same tick, survey and command count. Substitute the entire
                // opposite arrangement, including a matching archive digest.
                File.WriteAllBytes(archive,Read(Path.Combine(root,reversed,"original.rcm")));
                string other=File.ReadAllText(Path.Combine(root,reversed,"source.json"));
                File.WriteAllText(input,other.Replace(reversed,assigned).Replace("SharedReversed","SharedAssigned"));
                Reject("Substituted occupied situation recipe");
                File.Delete(input);
                File.CreateSymbolicLink(input,Path.Combine(root,assigned,"source.json"));
                Reject("linked occupied source");
                File.Delete(input);
                File.WriteAllBytes(input,Read(Path.Combine(root,assigned,"source.json")));
                Reject("does not reproduce");
                File.WriteAllBytes(archive,Read(Path.Combine(root,assigned,"original.rcm")));
                ScenarioCase.VerifySynthetic(bundle);
            }
            finally { area.Delete(true); }
            Console.WriteLine("PASS occupied source regenerated, linked and mutually substituted inputs rejected");
        }

        private static void SyntheticScenarioFixtureChecks(string clock, string admin)
        {
            ScenarioCase.VerifySynthetic(clock);
            ScenarioCase.VerifySynthetic(admin);
            var area = Directory.CreateTempSubdirectory("crossing-synthetic-admission-");
            try
            {
                string root = PhysicalFolder(area);
                string bundle = Path.Combine(root, ScenarioCase.ClockFixture);
                Directory.CreateDirectory(bundle);
                foreach (string name in new[] { "source.json", "original.json", "original.rcm", "wrong.json" })
                    File.WriteAllBytes(Path.Combine(bundle, name), Read(Path.Combine(clock, name)));

                void Reject(string detail)
                {
                    try { ScenarioCase.VerifySynthetic(bundle); }
                    catch (InvalidDataException error) when (error.Message.Contains(detail, StringComparison.Ordinal))
                    { return; }
                    throw new InvalidOperationException("Synthetic fixture control passed the intended refusal edge.");
                }

                string provenance = Path.Combine(bundle, "source.json");
                string source = File.ReadAllText(provenance);
                foreach (string label in new[] { "unknown-provenance", "protected-synthetic-control" })
                {
                    File.WriteAllText(provenance, source.Replace("simulator-generated", label));
                    Reject("provenance");
                }
                File.WriteAllText(provenance, source);

                string script = Path.Combine(bundle, "original.json");
                byte[] control = Read(script);
                File.WriteAllText(script, "{\"input\":\"/synthetic-fixture-control\"}");
                Reject("commands or expectations");
                File.Delete(script);
                Reject("Unexpected entries");
                File.CreateSymbolicLink(script, Path.Combine(Path.GetFullPath(clock), "original.json"));
                Reject("Unexpected entries");
                File.Delete(script);
                File.WriteAllBytes(script, control);
                string extra = Path.Combine(bundle, "unexpected.json");
                File.WriteAllText(extra, "{}");
                Reject("Unexpected entries");
                File.Delete(extra);

                string archive = Path.Combine(bundle, "original.rcm");
                byte[] bytes = Read(archive);
                byte[] malformed = { 0, 1, 2, 3 };
                RejectRecording(() => RecordedMatch.Read(malformed), "malformed synthetic fixture");
                File.WriteAllBytes(archive, malformed);
                Reject("does not match its tracked checksum");
                File.WriteAllBytes(archive, Read(Path.Combine(admin, "original.rcm")));
                Reject("does not match its tracked checksum");
                File.WriteAllText(provenance, source.Replace(Hash(bytes).ToLowerInvariant(), Hash(Read(archive)).ToLowerInvariant()));
                Reject("do not come from the synthetic scenario recipe");
                File.WriteAllText(provenance, source);
                File.WriteAllBytes(archive, bytes);
                ScenarioCase.VerifySynthetic(bundle);
            }
            finally { area.Delete(true); }
            Console.WriteLine("PASS exact synthetic producers, commands and independent assertions, including protected, linked, malformed and substituted controls");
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
            const int branchSeed = 890;
            var game = new Duel(Arena.Ridge, Side.Custodians, Side.FarShore, survey:RidgeMap.Generate(branchSeed));
            using var recording = game.Record(75, 31, true, seed: branchSeed);
            using (Scenario.TimedGameplay(game, "recorded-ai-source-341"))
                for (int t = 0; t < 341; t++) game.WatchTick();
            var match = recording.Capture();
            var recorded = ScenarioCommand.Branch(match, 89, -1, 189, "recorded");
            var fresh = ScenarioCommand.Branch(match, 89, -1, 189, "both");
            var held = ScenarioCommand.Branch(match, 89, -1, 189, "none");
            foreach (var branch in new[] {recorded, fresh, held}) branch.Verify();
            Require(recorded.EndTick == 278 && recorded.FinalFingerprint == fresh.FinalFingerprint &&
                recorded.FinalFingerprint != held.FinalFingerprint && match.Seed == branchSeed && fresh.Seed == branchSeed,
                "Recorded and fresh controllers or inactive alternative");
            Scenario.ObserveOutcome("recorded-fresh-held-ai-341", new
            {
                SourceTick = match.EndTick,
                SourceSeed = match.Seed,
                RecordedTick = recorded.EndTick,
                FreshTick = fresh.EndTick,
                HeldTick = held.EndTick,
                Recorded = recorded.FinalFingerprint,
                Fresh = fresh.FinalFingerprint,
                Held = held.FinalFingerprint
            }, casePrefix:"SCENARIOS.DuelChecks.ScenarioCaseChecks");
            var area = Directory.CreateTempSubdirectory("crossing-regression-");
            string root = area.FullName;
            string source = Path.Combine(root, "source.rcm");
            string original = Path.Combine(root, "original.json");
            const string script = @"{""version"":3,""tick"":89,""steps"":[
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
                Save(unsupported, Encoding.UTF8.GetBytes(script.Replace(@"""version"":3", @"""version"":2")));
                string denied = Failure(() => ScenarioCase.Run(unsupported, source, root), "unsupported script version");
                Failure(() => ScenarioCase.Recheck(denied, root), "unsupported script version");
                string bad = Path.Combine(root, "wrong.json");
                Save(bad, Encoding.UTF8.GetBytes(script.Replace(@"""eq"":2", @"""eq"":3")));
                string failed = Failure(() => ScenarioCase.Run(bad, source, root), "actual 2");
                string second = Failure(() => ScenarioCase.Recheck(failed, root), "actual 2");
                string stamp = game.CheckpointSurvey.SurveyStamp.ToString("X16");
                foreach (string d in new[] {failed,second})
                {
                    foreach (string name in new[]{"original.json","failure.json","review.json","recent.json"})
                        Require(File.Exists(Path.Combine(d,name)), "Missing " + name);
                    using var recent = JsonDocument.Parse(Read(Path.Combine(d, "recent.json")));
                    Require(recent.RootElement.GetProperty("SurveyStamp").GetString() == stamp,
                        "Diagnostic receipt changed the generated survey");
                    foreach (string name in new[]{"checkpoint.rcm","history.rcm","original.rcm"})
                        RecordedMatch.Read(Read(Path.Combine(d,name))).Verify();
                }
                using var doc = JsonDocument.Parse(Read(baseline));
                Require(doc.RootElement.GetProperty("evidence").GetProperty("SurveyStamp").GetString() == stamp,
                    "Scenario baseline did not retain the generated survey");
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
