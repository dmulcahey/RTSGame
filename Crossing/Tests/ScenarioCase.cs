#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using static Crossing.ScenarioFiles;

namespace Crossing
{
    // A regression is self contained. All filenames are fixed here, never
    // supplied by the script. A replay creates a sibling, even after failure.
    internal static class ScenarioCase
    {
        private const int ScriptLimit = 1 << 20;
        private const string Original = "original.json", Archive = "original.rcm", Baseline = "baseline.json";
        private const string Source = "source.json", Wrong = "wrong.json";
        private const int StarterFixtureByteLimit = 1 << 20;
        internal const string ClockFixture = "watch-clock", AdminFixture = "solo-admin", RenewalFixture = "watch-renewal";

        private const int Format = 2;

        // The input bundle never chooses code or establishes its origin.
        // Every supported recipe is owned by the check assembly.
        private sealed record SyntheticRecipe(string Id, int Draw, int End, bool Solo, string Script, string? Refusal = null)
        {
            private const int Seed = ScenarioRules.DefaultSeed, SnapshotEvery = 60, FingerprintEvery = 15;
            internal byte[] SourceBytes(string digest) => Encoding.UTF8.GetBytes(Json(new
            {
                format = 1, origin = "simulator-generated", recipe = Id,
                seed = Seed, draw = Draw, solo = Solo, through = End,
                snapshotEvery = SnapshotEvery, fingerprintEvery = FingerprintEvery, archiveSha256 = digest
            }));

            internal static SyntheticRecipe Find(string id) => id switch
            {
                ClockFixture => new(id, 7, 300, false,
                    @"{""version"":3,""tick"":89,""steps"":[
  {""expect"":{""view.Tick"":89}},
  {""remember"":{""start"":""view.Tick""}},
  {""advance"":1},
  {""waitUntil"":{""expect"":{""view.Tick"":91},""timeout"":30}},
  {""expect"":{""view.Tick"":{""delta"":""$start"",""eq"":2}}}
]}", @"{""version"":3,""tick"":89,""steps"":[{""expect"":{""view.Tick"":90}}]}"),
                AdminFixture => new(id, 0, 3, true,
                    @"{""version"":3,""tick"":0,""applied"":0,""steps"":[
  {""advance"":1},{""expect"":{""view.ConfigRevision"":0,""view.Rule.fog"":1}},
  {""order"":{""action"":""Pause"",""unit"":1}},
  {""order"":{""action"":""Tune"",""unit"":""Rule.fog"",""x"":0,""y"":0}},
  {""order"":{""action"":""Step""}},{""advance"":1},
  {""expect"":{""view.Tick"":2,""view.Paused"":true,""view.ConfigRevision"":1,""view.Rule.fog"":0}}
]}"),
                _ => throw new InvalidDataException("Unknown synthetic scenario recipe.")
            };

            internal RecordedMatch Record()
            {
                var rules = RidgeConfig.Standard;
                var ground = RidgeMap.Generate(Seed, coverCount: rules.CoverCount);
                // Stock matches draw hidden geology once at setup. Use public
                // proposals and synthetic yields through the authority's
                // validating constructor so this test recipe is reproducible.
                var authority = Scenario.Situation.Proposals(ground);
                var game = Solo
                    ? new Duel(Arena.Ridge, Side.Custodians, Side.FarShore, rules, true, authority, Draw)
                    : new RidgeWatch(Side.Custodians, rules, authority, Draw).WatchFixture;
                using var recorder = game.Record(SnapshotEvery, FingerprintEvery);
                if (Solo)
                {
                    using var host = new DuelHost.MatchPeers(game);
                    Scenario.Order(game, 0, new Directive(Maneuver.Commit, 1));
                    for (int t = 0; t < End; ++t) host.Advance(t == 0);
                }
                else for (int t = 0; t < End; ++t) game.WatchTick();
                if (game.Tick != End || game.Winner >= 0)
                    throw new InvalidDataException("The synthetic producer did not reach its expected cut.");
                return recorder.Capture();
            }

            internal RecordedMatch Decode(byte[] archive)
            {
                var recording = RecordedMatch.Decode(archive, RidgeScale.Default, RidgeConfig.Standard);
                if (recording.Seed != Seed || recording.StartTick != 0 || recording.EndTick != End ||
                    recording.SnapshotEvery != SnapshotEvery || recording.FingerprintEvery != FingerprintEvery ||
                    recording.Fork(0, 0).Solo != Solo)
                    throw new InvalidDataException("Synthetic scenario recording identity changed.");
                return recording;
            }
        }


        // These occupied cuts were recorded before subsequent gameplay changes.
        // Their recipes own the exact survey, work in progress and per-seat facts.
        // Re-running today's controller up to the same tick is not equivalent.
        private sealed record OccupiedSource(int format,string origin,string recipe,int seed,int tick,
            int? draw,string? parent,int? applied,string archiveSha256,Duel.OccupiedRows rows);

        private static bool Occupied(string id) => id is
            "ridge-guard-draw-1" or
            "ridge-guard-draw-11" or
            "ferry-boarding-15006" or
            "ferry-boarding-9606" or
            "shared-approach-assigned" or
            "shared-approach-reversed" or
            "shared-opening-haul" or
            "shared-return-bend" or
            "tactical-escort-boundary-convoy" or
            "tactical-escort-boundary-first-fog" or
            "tactical-escort-boundary-first-open" or
            "tactical-escort-boundary-unsafe" or
            "tactical-escort-boundary-rejoin" or
            "tactical-escort-turn";

        private static OccupiedSource ReadSource(DirectoryInfo folder)
        {
            RequireUnlinked(folder);
            var input=new FileInfo(Path.Combine(folder.FullName,Source));
            if(!input.Exists || (input.Attributes&(FileAttributes.Directory|FileAttributes.ReparsePoint))!=0)
                throw new InvalidDataException("Missing or linked occupied source.");
            var bytes=Read(input.FullName,ScriptLimit);
            var item=JsonSerializer.Deserialize<OccupiedSource>(bytes);
            if(item==null || item.rows==null || item.format!=2 || item.origin!="simulator-generated" ||
                !Occupied(folder.Name) || item.recipe!=folder.Name || item.rows.Recipe!=item.recipe ||
                item.seed!=item.rows.Seed || item.tick!=item.rows.Tick ||
                (item.draw.HasValue ? item.draw<0 || item.parent!=null || item.applied!=null :
                    string.IsNullOrEmpty(item.parent) || !(item.applied>0)) ||
                item.archiveSha256 is not {Length:64} || Text(bytes)!=Json(item))
                throw new InvalidDataException("Unrecognized occupied situation source.");
            return item;
        }

        private static byte[] Recreate(OccupiedSource item)
        {
            var r=item.rows;
            var game=Duel.OccupiedStart(r,item.recipe,item.seed,item.tick,r.Staged);
            if(item.draw.HasValue && game.StartDraw!=item.draw.Value)
                throw new InvalidDataException("Wrong occupied situation draw.");
            using var recorder=game.Record(r.SnapshotEvery,r.FingerprintEvery,seed:item.seed);
            return recorder.Capture().Encode();
        }

        private static string PrepareOccupied(string id,string? output)
        {
            var item=ReadSource(new DirectoryInfo(Path.Combine("Tests","Fixtures","Scenarios",id)));
            byte[] bytes=Recreate(item);
            item=item with {archiveSha256=Hash(bytes).ToLowerInvariant()};
            string folder=DirectoryFor(Path.Combine(NewFolder("fixture-candidates",output),id));
            Save(Path.Combine(folder,Archive),bytes);
            Save(Path.Combine(folder,Source),Encoding.UTF8.GetBytes(Json(item)));
            VerifySynthetic(folder);
            return folder;
        }

        internal static RecordedMatch OpenOccupied(string id,int seed,int tick,bool staged,
            int? draw=null,string? parent=null,int? applied=null)
        {
            var folder=new DirectoryInfo(Path.Combine("Tests","Fixtures","Scenarios",id));
            var item=ReadSource(folder);
            if(item.seed!=seed || item.tick!=tick || item.draw!=draw || item.parent!=parent ||
                item.applied!=applied || item.rows.Staged!=staged)
                throw new InvalidDataException("Changed occupied situation, perspective or parent cursor.");
            return DecodeOccupied(folder,item);
        }

        private static RecordedMatch DecodeOccupied(DirectoryInfo folder,OccupiedSource item,bool recreate=false)
        {
            var leaves=folder.GetFileSystemInfos();
            if(leaves.Any(f=>(f.Attributes&(FileAttributes.Directory|FileAttributes.ReparsePoint))!=0) ||
                !leaves.Select(f=>f.Name).OrderBy(name=>name,StringComparer.Ordinal).SequenceEqual(new[]{Archive,Source}))
                throw new InvalidDataException("Incomplete or unlisted occupied situation source.");
            var bytes=Read(Path.Combine(folder.FullName,Archive),ScriptLimit);
            if(Hash(bytes).ToLowerInvariant()!=item.archiveSha256 ||
                (recreate && !bytes.AsSpan().SequenceEqual(Recreate(item))))
                throw new InvalidDataException("Occupied situation does not reproduce its recording.");
            var cut=RecordedMatch.Read(bytes);
            if(cut.SnapshotEvery!=item.rows.SnapshotEvery || cut.FingerprintEvery!=item.rows.FingerprintEvery ||
                cut.Staged!=item.rows.Staged || cut.Seed!=item.seed || cut.StartTick!=item.tick ||
                cut.EndTick!=item.tick || cut.InputCount!=0)
                throw new InvalidDataException("Expected the exact recorded zero-command boundary.");
            return cut;
        }

        private const string RenewalDeposits = "deposits.json", RenewalExpectedFile = "expected.json";
        private sealed record RenewalSource(int format,string origin,string recipe,string archiveSha256,
            string depositsSha256,string expectedSha256);
        private sealed record RenewalExpected(int format,int active,int seats,int startTick,int endTick,
            int snapshotEvery,int fingerprintEvery);
        private static readonly RenewalExpected Renewal = new(1,256,2,1,161,60,15);
        private static readonly JsonSerializerOptions RenewalJson = new()
            { UnmappedMemberHandling=System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow };

        private static DirectoryInfo RenewalBundle() => new(Path.Combine("Tests","Fixtures","Scenarios",RenewalFixture));

        private static byte[] FixtureLeaf(DirectoryInfo bundle,string name)
        {
            var file=new FileInfo(Path.Combine(bundle.FullName,name));
            if(!file.Exists || (file.Attributes&(FileAttributes.ReparsePoint|FileAttributes.Directory))!=0)
                throw new InvalidDataException("Missing or linked scenario companion.");
            return Read(file.FullName,StarterFixtureByteLimit);
        }

        private static (RenewalSource Source,byte[] Deposits,byte[] Expected) ReadRenewalInputs(DirectoryInfo bundle)
        {
            RequireUnlinked(bundle);
            byte[] deposits=FixtureLeaf(bundle,RenewalDeposits),expected=FixtureLeaf(bundle,RenewalExpectedFile);
            using var sourceDocument=ScenarioScript.Document(Text(FixtureLeaf(bundle,Source)));
            using var expectedDocument=ScenarioScript.Document(Text(expected));
            RenewalSource? source;
            RenewalExpected? shape;
            try
            {
                source=sourceDocument.RootElement.Deserialize<RenewalSource>(RenewalJson);
                shape=expectedDocument.RootElement.Deserialize<RenewalExpected>(RenewalJson);
            }
            catch(JsonException error)
            { throw new InvalidDataException("Malformed staged renewal provenance or expectations.",error); }
            if(source is not { format:1,origin:"simulator-generated",recipe:RenewalFixture,archiveSha256:{Length:64} } ||
                source.archiveSha256.Any(c=>c is not (>= '0' and <= '9' or >= 'a' and <= 'f')) ||
                source.depositsSha256!=Hash(deposits).ToLowerInvariant() || source.expectedSha256!=Hash(expected).ToLowerInvariant())
                throw new InvalidDataException("Changed staged renewal provenance or companion identity.");
            if(shape!=Renewal) throw new InvalidDataException("Changed staged renewal expectations.");
            return (source,deposits,expected);
        }

        private static byte[] ReadRenewalArchive(DirectoryInfo bundle,RenewalSource source)
        {
            var names=new[]{RenewalDeposits,RenewalExpectedFile,Archive,Source};
            if(!bundle.EnumerateFileSystemInfos().Select(item=>item.Name).OrderBy(name=>name,StringComparer.Ordinal)
                .SequenceEqual(names)) throw new InvalidDataException("Unexpected entries in the staged renewal bundle.");
            byte[] archive=FixtureLeaf(bundle,Archive);
            if(Hash(archive).ToLowerInvariant()!=source.archiveSha256)
                throw new InvalidDataException("Staged renewal recording does not match its tracked checksum.");
            return archive;
        }

        private static byte[] RecreateRenewal() => DuelChecks.PrepareRenewalRoster(Renewal.active,Renewal.seats,
            Renewal.endTick-Renewal.startTick,Renewal.snapshotEvery,Renewal.fingerprintEvery,RenewalFixture);

        private static string PrepareRenewal(string? output)
        {
            var (source,deposits,expected)=ReadRenewalInputs(RenewalBundle());
            byte[] bytes=RecreateRenewal();
            var folder=DirectoryFor(Path.Combine(NewFolder("fixture-candidates",output),RenewalFixture));
            Save(Path.Combine(folder,Archive),bytes);
            Save(Path.Combine(folder,RenewalDeposits),deposits);
            Save(Path.Combine(folder,RenewalExpectedFile),expected);
            Write(folder,Source,source with {archiveSha256=Hash(bytes).ToLowerInvariant()});
            return folder;
        }

        private static void VerifyRenewal(DirectoryInfo bundle)
        {
            var (source,deposits,expected)=ReadRenewalInputs(bundle);
            var reviewed=RenewalBundle();
            if(bundle.FullName!=reviewed.FullName)
            {
                var (_,reviewedDeposits,reviewedExpected)=ReadRenewalInputs(reviewed);
                if(!deposits.AsSpan().SequenceEqual(reviewedDeposits) || !expected.AsSpan().SequenceEqual(reviewedExpected))
                    throw new InvalidDataException("Substituted staged renewal companions.");
            }
            if(!ReadRenewalArchive(bundle,source).AsSpan().SequenceEqual(RecreateRenewal()))
                throw new InvalidDataException("Recording bytes do not come from the staged renewal recipe.");
        }

        // The simulator owns the recipe. The paired openings must come from the
        // same private deposits, never a second draw of the public survey.
        private const string PressureFixture = "field-pressure";
        private const string PressureOwner = "SCENARIOS.DuelChecks.BranchChecks";
        private static DirectoryInfo PressureBundle() =>
            new(Path.Combine("Tests", "Fixtures", "Scenarios", PressureFixture));

        private static readonly (int X, int Y) DepotPosition = (-1281000, -666000);

        private static (byte[] Original, byte[] Contact) RecordPressure()
        {
            var rules = RidgeConfig.Standard;
            var survey = RidgeMap.Generate(ScenarioRules.DefaultSeed, coverCount:rules.CoverCount);
            var fixedSurvey = Scenario.Situation.DepositSurvey(survey, PressureFixture, PressureOwner);
            var game = new Duel(Arena.Ridge, Side.Custodians, Side.FarShore, rules, true, fixedSurvey, 0);
            var original = ScenarioRules.Capture(game, 2);
            var contact = DuelChecks.PrepareFieldPressure(original, DepotPosition.X, DepotPosition.Y);
            return (original.Encode(), contact.Encode());
        }

        private static (string Name, byte[] Data)[] PressureFiles(byte[] original, byte[] contact)
        {
            var bundle = PressureBundle();
            RequireUnlinked(bundle);
            var deposits = FixtureLeaf(bundle, "deposits.json");
            var inputs = Encoding.UTF8.GetBytes(Json(new {
                format=1, seed=ScenarioRules.DefaultSeed, deployment=0, controlTick=1, applied=2,
                stage="place-east-depot", actor=22, xMm=DepotPosition.X, yMm=DepotPosition.Y
            }));
            var expected = Encoding.UTF8.GetBytes(Json(new {
                format=1, staged=true, endTick=2, seat=0, visibleDepot=22, worker=5,
                workerXmm=-1298900, workerYmm=-651000, crewUnchanged=true, openingIdentical=true
            }));
            var source = Encoding.UTF8.GetBytes(Json(new {
                format=1, origin="simulator-generated", recipe=PressureFixture, selector=PressureOwner,
                archiveSha256=Hash(original), contactSha256=Hash(contact), depositsSha256=Hash(deposits),
                inputsSha256=Hash(inputs), expectedSha256=Hash(expected)
            }));
            return new (string, byte[])[] { (Archive, original), ("contact.rcm", contact),
                ("deposits.json", deposits), ("inputs.json", inputs), ("expected.json", expected), (Source, source) };
        }

        private static string PreparePressure(string? output)
        {
            var (original, contact) = RecordPressure();
            var folder = DirectoryFor(Path.Combine(NewFolder("fixture-candidates", output), PressureFixture));
            foreach (var (name, data) in PressureFiles(original, contact)) Save(Path.Combine(folder, name), data);
            return folder;
        }

        internal static (byte[] Original, byte[] Contact) PressureInputs(DirectoryInfo? candidate = null)
        {
            var bundle = candidate ?? PressureBundle();
            RequireUnlinked(bundle);
            // Rebuild from the reviewed input on fixture admission. Ordinary
            // branch checks consume the two recorded cuts directly.
            var (original, contact) = candidate == null ?
                (FixtureLeaf(bundle, Archive), FixtureLeaf(bundle, "contact.rcm")) : RecordPressure();
            var files = PressureFiles(original, contact);
            if (bundle.EnumerateFileSystemInfos().Count() != files.Length)
                throw new InvalidDataException("Incomplete or extended field pressure bundle.");
            foreach (var (name, data) in files)
                if ((candidate != null || name != Archive && name != "contact.rcm") &&
                    !data.AsSpan().SequenceEqual(FixtureLeaf(bundle, name)))
                    throw new InvalidDataException($"Changed field pressure fixture {name}.");
            return (original, contact);
        }

        internal static string PrepareSynthetic(string id, string? output = null)
        {
            if(id==PressureFixture) return PreparePressure(output);
            if(id==RenewalFixture) return PrepareRenewal(output);
            if(Occupied(id)) return PrepareOccupied(id,output);
            if (id is "combat-archive-issues" or "combat-archive-live-flight-approach")
                return DuelChecks.PrepareCombatArchive(id, output ?? throw new ArgumentException("Specify a new combat output root."));
            var recipe = SyntheticRecipe.Find(id);
            var recording = recipe.Record();
            recording.Verify();
            var archive = recording.Encode();
            string folder = DirectoryFor(Path.Combine(NewFolder("fixture-candidates", output), id));
            Save(Path.Combine(folder, Source), recipe.SourceBytes(Hash(archive).ToLowerInvariant()));
            Save(Path.Combine(folder, Original), Encoding.UTF8.GetBytes(recipe.Script));
            if (recipe.Refusal != null) Save(Path.Combine(folder, Wrong), Encoding.UTF8.GetBytes(recipe.Refusal));
            Save(Path.Combine(folder, Archive), archive);
            return folder;
        }

        internal static void RequireUnlinked(DirectoryInfo folder)
        {
            for (DirectoryInfo? part = folder; part != null; part = part.Parent)
                if (!part.Exists || (part.Attributes & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidDataException("Missing or linked synthetic scenario directory.");
        }

        private static (SyntheticRecipe Recipe, byte[] Archive, byte[] Script, byte[]? Refusal) ReadSynthetic(string folder)
        {
            var bundle = new DirectoryInfo(Path.GetFullPath(folder));
            var recipe = SyntheticRecipe.Find(bundle.Name);
            RequireUnlinked(bundle);
            var allowed = recipe.Refusal == null ? new[] { Archive, Original, Source } : new[] { Archive, Original, Source, Wrong };
            var entries = bundle.EnumerateFileSystemInfos().ToArray();
            if (entries.Length != allowed.Length || entries.Any(entry =>
                !allowed.Contains(entry.Name, StringComparer.Ordinal) ||
                (entry.Attributes & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0))
                throw new InvalidDataException("Unexpected entries in the synthetic scenario bundle.");

            // Compare against the closed companion schemas with independently
            // authored expectations before decoding any recording bytes.
            byte[] source = Read(Path.Combine(bundle.FullName, Source), ScriptLimit);
            string? digest = null;
            try
            {
                using var doc = ScenarioScript.Document(Text(source));
                if (doc.RootElement.ValueKind == JsonValueKind.Object &&
                    doc.RootElement.TryGetProperty("archiveSha256", out var pin) && pin.ValueKind == JsonValueKind.String)
                    digest = pin.GetString();
            }
            catch (Exception error) when (error is InvalidDataException or DecoderFallbackException or InvalidOperationException)
            {
                throw new InvalidDataException("Synthetic scenario provenance is malformed.");
            }
            if (digest == null || digest.Length != 64 || digest.Any(c => c is not (>= '0' and <= '9' or >= 'a' and <= 'f')) ||
                !source.AsSpan().SequenceEqual(recipe.SourceBytes(digest)))
                throw new InvalidDataException("Synthetic scenario provenance is missing or unrecognized.");
            byte[] ReadScript(string file, string expected)
            {
                byte[] script = Read(Path.Combine(bundle.FullName, file), ScriptLimit);
                if (!script.AsSpan().SequenceEqual(Encoding.UTF8.GetBytes(expected)))
                    throw new InvalidDataException("Synthetic scenario commands or expectations changed.");
                return script;
            }
            byte[] good = ReadScript(Original, recipe.Script);
            byte[]? refusal = recipe.Refusal == null ? null : ReadScript(Wrong, recipe.Refusal);
            var archive = Read(Path.Combine(bundle.FullName, Archive), StarterFixtureByteLimit);
            if (!string.Equals(digest, Hash(archive), StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Synthetic scenario recording does not match its tracked checksum.");
            return (recipe, archive, good, refusal);
        }

        // Admission verifies the candidate against its producer before review
        // and staging. A checksum declared by the candidate is insufficient.
        internal static void VerifySynthetic(string folder)
        {
            var input=new DirectoryInfo(Path.GetFullPath(folder));
            if(input.Name==PressureFixture) { PressureInputs(input); return; }
            if(input.Name==RenewalFixture) { VerifyRenewal(input); return; }
            if(Occupied(input.Name))
            {
                // A submitted recording and its submitted recipe agreeing with
                // one another cannot establish the origin of either. Check the
                // reviewed checkout input before constructing any world.
                var declared=ReadSource(input);
                var verified=ReadSource(new DirectoryInfo(Path.Combine("Tests","Fixtures","Scenarios",input.Name)));
                if(Json(declared)!=Json(verified with {archiveSha256=declared.archiveSha256}))
                    throw new InvalidDataException("Substituted occupied situation recipe.");
                DecodeOccupied(input,declared,true).Verify();
                return;
            }
            var (recipe, archive, _, _) = ReadSynthetic(folder);
            // Refuse unexpected compressed bytes before decoding arbitrary
            // state. Exact reproduction also catches opaque payload changes.
            if (!archive.AsSpan().SequenceEqual(recipe.Record().Encode()))
                throw new InvalidDataException("Recording bytes do not come from the synthetic scenario recipe.");
            var recording = recipe.Decode(archive);
            recording.Verify();
            ScenarioScript.Run(recipe.Script, recording).Verify();
            if (recipe.Refusal != null)
            {
                try { ScenarioScript.Run(recipe.Refusal, recording); }
                catch (InvalidOperationException error) when (error.Data[typeof(ScenarioScript.AssertionFailure)] is
                    ScenarioScript.AssertionFailure { Step: 1, Tick: 89, Seat: 0, Mismatches: { Length: 1 } } failure &&
                    failure.Mismatches[0] == new ScenarioScript.Mismatch("view.Tick", "eq", null, 90, 89))
                {
                    var cut = recording.Fork(89);
                    var west = cut.View(0);
                    if (failure.Stock == west.Stock && failure.Rare == west.Rare && failure.Paused == west.Paused &&
                        failure.Ready == cut.AllActiveSeatsReady && failure.Winner == west.Winner)
                        return;
                    throw;
                }
                throw new InvalidDataException("Synthetic wrong-tick control failed to reproduce.");
            }
        }

        // The dispatcher supplies its sealed application checkout and an
        // existing private scratch directory. Keep the copied bytes scoped to
        // that invocation so batch freeze/retry retains the same inputs.
        internal static void CopyCheckoutFixtures(string output)
        {
            string project = Directory.GetCurrentDirectory();
            string root = Path.Combine(project, "Tests", "Fixtures", "Scenarios");
            var folder = new DirectoryInfo(Path.GetFullPath(output));
            RequireUnlinked(folder);
            string relative = Path.GetRelativePath(Path.GetDirectoryName(project)!, folder.FullName);
            if (!Path.IsPathRooted(relative) && relative != ".." &&
                !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal))
                throw new InvalidDataException("Synthetic scenario output must be outside the checkout.");

            var watch = ReadSynthetic(Path.Combine(root, ClockFixture));
            var solo = ReadSynthetic(Path.Combine(root, AdminFixture));
            var renewal=RenewalBundle();
            ReadRenewalArchive(renewal,ReadRenewalInputs(renewal).Source);
            watch.Recipe.Decode(watch.Archive);
            solo.Recipe.Decode(solo.Archive);
            string target = DirectoryFor(folder.FullName);
            Save(Path.Combine(target, "game.rcm"), watch.Archive);
            Save(Path.Combine(target, "clock.json"), watch.Script);
            Save(Path.Combine(target, Wrong), watch.Refusal!);
            Save(Path.Combine(target, "solo.rcm"), solo.Archive);
            Save(Path.Combine(target, "admin.json"), solo.Script);
        }

        private static void CheckFormat(JsonElement row)
        {
            if (!row.TryGetProperty("format", out var format) || format.ValueKind != JsonValueKind.Number ||
                !format.TryGetInt32(out int version) || version != Format)
                throw new InvalidDataException($"Expected regression format {Format}.");
        }

        internal static string Recheck(string folder, string? output = null)
        {
            string path = Path.GetFullPath(folder);
            string baseline = Path.Combine(path, Baseline);
            // A previously failed comparison can only be retried against the
            // baseline it failed. Deleting the file must not silently accept it.
            string report = Path.Combine(path, "review.json");
            if (File.Exists(report) && File.Exists(baseline))
                throw new InvalidDataException("The regression contains both a baseline and a failed review.");
            if (!File.Exists(baseline))
            {
                if (!File.Exists(report)) throw new InvalidDataException("The regression is missing its original baseline.");
                using var review = ScenarioScript.Document(Text(Read(report, ScriptLimit)));
                var row = review.RootElement;
                CheckFormat(row);
                baseline = Path.Combine(path, "prior.json");
                bool pinned = row.GetProperty("prior").GetBoolean();
                if (!row.TryGetProperty("priorHash", out var prior) || pinned != File.Exists(baseline) ||
                    prior.GetString() != (pinned ? Hash(Read(baseline, ScriptLimit)) : null) ||
                    row.GetProperty("script").GetString() != Hash(Read(Path.Combine(path, Original), ScriptLimit)) ||
                    row.GetProperty("recording").GetString() != Hash(Read(Path.Combine(path, Archive))))
                    throw new InvalidDataException("The retained expectations, original inputs or baseline changed.");
            }
            return Run(Path.Combine(path, Original), Path.Combine(path, Archive), output,
                File.Exists(baseline) ? baseline : null);
        }

        internal static string Run(string scriptPath, string archivePath, string? output = null, string? prior = null)
        {
            byte[] raw = Read(scriptPath, ScriptLimit);
            byte[] bytes = Read(archivePath);
            byte[]? accepted = prior == null ? null : Read(prior, ScriptLimit);
            string folder = NewFolder("regressions", output);
            Save(Path.Combine(folder, Original), raw);
            Save(Path.Combine(folder, Archive), bytes);
            if (accepted != null) Save(Path.Combine(folder, "prior.json"), accepted);
            string replay = "Tools/scenario.sh regress " + Quote(folder);
            RecordedMatch? history = null;
            Duel? current = null;
            string phase = "data";
            string? expected = null, expectedHistory = null;
            int assertions = 0;
            try
            {
                string script = Text(raw);
                assertions = ScenarioScript.Assertions(script);
                phase = "source";
                var source = OpenArchive(bytes, true, folder);
                if (accepted != null)
                {
                    phase = "pinned inputs";
                    using var doc = ScenarioScript.Document(Text(accepted));
                    var root = doc.RootElement;
                    CheckFormat(root);
                    expected = root.GetProperty("final").GetString();
                    expectedHistory = root.GetProperty("history").GetString();
                    if (string.IsNullOrEmpty(expectedHistory) ||
                        root.GetProperty("script").GetString() != Hash(raw) ||
                        root.GetProperty("recording").GetString() != Hash(bytes) ||
                        root.GetProperty("assertions").GetInt32() != assertions ||
                        string.IsNullOrEmpty(expected))
                        throw new InvalidDataException("The original recording, assertions or baseline changed.");
                }
                phase = "assertions";
                history = ScenarioScript.Run(script, source, game => current = game);
                phase = "branch replay";
                byte[] data = history.Encode();
                Save(Path.Combine(folder, "history.rcm"), data);
                var read = RecordedMatch.Read(data);
                read.Verify();
                // Compare the existing end condition in addition to scripted
                // expectations. A passing subset must not hide drift elsewhere.
                if (expected != null && expected != read.FinalFingerprint)
                    throw new InvalidDataException($"Tick {read.EndTick}. Expected {expected}, actual {read.FinalFingerprint}.");
                // Equal final state can still hide a removed in-tick checkpoint
                // or a duplicated command. Pin the complete verified branch.
                string historyHash = Hash(data);
                if (expectedHistory != null && expectedHistory != historyHash)
                    throw new InvalidDataException($"Branch history changed. Expected {expectedHistory}, actual {historyHash}.");
                phase = "baseline";
                Write(folder, Baseline, new {
                    format = Format, script = Hash(raw), recording = Hash(bytes), assertions, history = historyHash,
                    final = read.FinalFingerprint, first = read.StartTick, last = read.EndTick,
                    evidence = Summary(read), replay
                });
                Console.WriteLine($"PASS {assertions} assertions, ticks {read.StartTick}–{read.EndTick}, {read.FinalFingerprint}\n{folder}");
                return folder;
            }
            catch (Exception error)
            {
                error.Data["ScenarioFolder"] = folder;
                history ??= error.Data["ScenarioRun"] as RecordedMatch;
                Write(folder, "review.json", new { format = Format, phase, assertions, expected, actual = error.Message, replay, prior = accepted != null, priorHash = accepted == null ? null : Hash(accepted),
                    script = Hash(raw), recording = Hash(bytes) });
                if (history != null)
                {
                    string path = Path.Combine(folder, "history.rcm");
                    if (!File.Exists(path)) Save(path, history.Encode());
                    Diagnose(folder, history, current, phase, error, replay, expected);
                }
                else Console.Error.WriteLine($"Review {phase} in {folder}\n{replay}");
                throw;
            }
        }
    }
}
