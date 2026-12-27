#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using static Crossing.ScenarioFiles;

namespace Crossing
{
    internal static class ScenarioCommand
    {
        private const string Usage = @"Tools/scenario.sh verify MATCH [--movement-roster TOTAL | --fresh-ai 1]
                  replay MATCH [--at T] [--applied N | --inputs N] [--case CASE]
                  replay MATCH --work-from T --seat ID [--at T] [--applied N | --inputs N] [--sample-forks N]
                  replay MATCH --why ACTOR --seat ID --field NAME [--change first|last]
                         [--at T] [--applied N | --inputs N] [--from T] [--from-applied N]
                  fork MATCH --at T --output FILE [--applied N | --inputs N] [--ticks N] [--ai recorded|none|all|ID[,ID...]|west|east|both] [--end-applied N]
                  run CASE MATCH [--output ROOT]
                  migrate CASE MATCH [--baseline PRIOR] [--output ROOT]
                  upgrade RECORDING_OR_COPIED_SAVE --output PRIVATE_ROOT
                  regress BUNDLE [--output ROOT] [--allow-native 1]
                  list [--json]
                  suite NAME
                  rules [--key KEY] [--rules FILE] [--output NEW_FILE]
                  local-settings [--file PATH] [--batch 1]
                  record --output FILE [--seed N] [--ticks N] [--starts N] [--rules FILE] [--solo 1]
                  record MATCH --output FILE --relief 1 --case SCRIPT --at T --applied N
                  record MATCH --output FILE --capes 1 --case SCRIPT --at T --applied N
                  record MATCH --output FILE --headlands 1 --case SCRIPT --at T --applied N
                  record MATCH --output FILE --gullies 1 --case SCRIPT --at T --applied N
                    Replay a scaled v16 coastal Original on v17 after reproducing the v16 archive exactly.
                  record MATCH --output FILE --outcrops 1 --case SCRIPT --at T --applied N
                    Reproduce a scaled v17 coastal Original exactly before replaying its orders on v18.
                  record MATCH --output FILE --foreland 1 --case SCRIPT --at T --applied N
                    Reproduce a scaled v18 coastal Original exactly before replaying its orders on v19.
                  record MATCH --output FILE --terraces 1 --case SCRIPT --at T --applied N
                    Reproduce a scaled v19 coastal Original exactly before replaying its orders on v20.
                  record MATCH --output FILE --folds 1 --case SCRIPT --at T --applied N
                    Reproduce a scaled v20 coastal Original exactly before replaying its orders on v21.
                  record MATCH --output FILE --district 1
                    Same survey and player orders with District combat. Requires an exact Original rerun.
                  record MATCH --output FILE (--transit 1 | --braced 1 | --grounded 1) [--guard-projectile-speed N]
                    Same controls on a scaled relief Original. Set the Guard round speed in mm/s at launch.
                  rules --key guardProjectileSpeed
                    Show the Guard speed for Transit, Braced and Grounded. It is separate from the live preset.
                  record --output FILE [--seed N] [--ticks N] [--starts N] --stage-unit KEY[,NEIGHBOUR]
                  record --output FILE --active-roster TOTAL --participants N --ticks N [--crossfire 1 | --shuttle 1 | --maneuvers 1]
                  record --output FILE --movement-roster TOTAL --participants N
                  record --output FILE --renewal-roster TOTAL --participants N --ticks N
                  verify MATCH --renewal-roster TOTAL [--fresh-ai 1]
--renewal-roster is a private staged scenario with fresh planners for all human seats, followed by owner
orders for the final 80 steps on completed worker lanes. Verification replays the archive. --fresh-ai 1 also regenerates decisions.
--movement-roster stages two or eight human seats for two worker round trips. Keep FILE.json beside FILE.
Repeat --movement-roster TOTAL on verify to check every stride, queued turn, player command and reference.
--active-roster is a private staged workload. It requires an admitted population, two or eight AI seats and positive ticks.
Plain verify replays the recorded inputs. For a short --active-roster control use verify MATCH --fresh-ai 1
to check its version 3 reference and run current controllers over the entire interval without changing either file.
--crossfire 1 stages damaged Heavies among opposing patrols. It requires two or more ticks and verified automatic targeting.
--shuttle 1 queues marches on staged worker lanes before AI takes over. At least one worker must complete a return within the order queue limit.
--maneuvers 1 spreads ranks across the survey and orders founding workers to gather. It requires a queued worker return, harvest travel on every seat and AI-directed non-worker travel.
The AI recording includes FILE.json with the opening, actor activity, final state, AI inputs, Full observation and private packet hashes.
rules lists the selected preset's fields as JSON. --key filters by exact name. --output writes the full editable preset.
Scripts follow recorded inputs by default. An order or ai selection starts a branch. Use migrate for older scripts.
--rules reads a copy of Admin rules.txt. The default is Standard. AI vs AI recording requires fog enabled.
--solo 1 uses host-controlled East. Positive ticks record both commitments. Use --ticks 0 before deployment.
Branch as West for Admin orders.
--stage-unit records a labelled physical inspection fixture for one or two same-faction ground units.
--applied counts inputs since the archive began. Watch --inputs counts inputs within this tick.
Omit both for the end of the tick. --case resolves the script's opening seat and actors without running steps.
--end-applied is an absolute recorded fork endpoint. --work-from starts before that tick's inputs.
Seat IDs are zero-based in this recording. Fresh --ai uses all active seats or the named IDs in list order.
The west, east and both policies require a paired recording. The default recorded policy replays the original inputs.
Work digests and optional per-thread allocation samples are private checks, never player reports.
--why checks the current sighting only. Start at the observer cut with --from and --from-applied.
The default is the first change in the last second. Null means no reportable change.
Fields include X, Y, Health, Heading and owner-only State, Jamming, RallyX, RallyY,
TargetX, TargetY, Queued and QueueTicks. A preceding order alone does not establish a cause.
All artifacts are private. Exports require new files. Successful migrations and failures get separate folders.";

        private sealed class Arguments
        {
            private readonly Queue<string> words;
            private readonly Dictionary<string,string> flags = new();
            internal Arguments(string[] args)
            {
                words = new Queue<string>();
                for (int i = 0; i < args.Length; i++)
                {
                    string term = args[i];
                    if (!term.StartsWith("--", StringComparison.Ordinal)) { words.Enqueue(term); continue; }
                    if (++i >= args.Length || !flags.TryAdd(term, args[i])) throw new ArgumentException("Missing or repeated " + term);
                }
            }
            internal string Word() => words.Count != 0 ? words.Dequeue() : throw new ArgumentException(Usage);
            internal string? Flag(string key) => flags.Remove("--" + key, out var result) ? result : null;
            internal int Number(string key, int fallback, int max = int.MaxValue)
            {
                string? input = Flag(key);
                if (input == null) return fallback;
                if (!int.TryParse(input, NumberStyles.None, CultureInfo.InvariantCulture, out int n) || n > max)
                    throw new ArgumentException("Invalid --" + key);
                return n;
            }
            internal bool Requested(string key)
            {
                string? value=Flag(key);
                if(value!=null && value!="1") throw new ArgumentException($"Use --{key} 1.");
                return value!=null;
            }
            internal void End()
            {
                if (flags.Count != 0 || words.Count != 0)
                    throw new ArgumentException("Unexpected option " + (flags.Keys.FirstOrDefault() ?? words.Peek()) + ".\n" + Usage);
            }
        }

        internal static (int First, int Applied, int Last) Position(RecordedMatch source, int tick, int applied, int inputs)
        {
            int first = source.Position(tick, true), last = source.Position(tick);
            if (inputs < -1 || inputs > last - first || applied < -1 || (inputs != -1 && applied != -1))
                throw new ArgumentException("Select either --inputs within the tick or --applied from the archive.");
            if (applied == -1) applied = inputs == -1 ? last : first + inputs;
            if (applied < first || applied > last)
                throw new ArgumentException($"--applied at tick {tick} must be in [{first}, {last}].");
            return (first, applied, last);
        }

        internal static int Run(string[] args)
        {
            try
            {
                if (args.Length == 0 || args[0] is "help" or "--help")
                {
                    Console.WriteLine(Usage);
                    foreach (var item in Checks.Suites)
                        Console.WriteLine($"  {item.Key} {item.Execution} {item.Recording} [{item.Tags}]");
                    return 0;
                }
                if (args.SequenceEqual(new[] { "list", "--json" }))
                {
                    Console.Write(Json(Checks.Suites.Select(suite => suite.Description)));
                    return 0;
                }
                var a = new Arguments(args);
                string command = a.Word();
                switch (command)
                {
                    case "list":
                        a.End();
                        foreach (var item in Checks.Suites) Console.WriteLine(item.Key);
                        break;
                    case "suite":
                    {
                        string key = a.Word();
                        a.End();
                        Checks.Suite(key);
                        break;
                    }
                    case "rules":
                    {
                        string? input = a.Flag("rules"), key = a.Flag("key"), output = a.Flag("output");
                        a.End();
                        if(key==Duel.GuardProjectileSpeed.Key && input!=null)
                            throw new ArgumentException("Inspect Guard projectile speed without --rules.");
                        Console.Write(ScenarioRules.Describe(ScenarioRules.Load(input), key, output));
                        break;
                    }
                    case "local-settings":
                    {
                        string? file = a.Flag("file"), batch = a.Flag("batch");
                        a.End();
                        if (batch != null && batch != "1") throw new ArgumentException("Use --batch 1 for a batch capture.");
                        ScenarioLocalSettings.Print(file, batch != null);
                        break;
                    }
                    case "record":
                    {
                        string destination = Output(a);
                        // Consume exactly one opt-in mode. End rejects mixed
                        // switches before reading the source or creating output.
                        var profile=a.Requested("grounded") ? RidgeCombatRules.Grounded :
                            a.Requested("braced") ? RidgeCombatRules.Braced :
                            a.Number("transit",0,1)==1 ? RidgeCombatRules.Transit :
                            a.Number("district",0,1)==1 ? RidgeCombatRules.District : RidgeCombatRules.Original;
                        if(profile!=RidgeCombatRules.Original)
                        {
                            string path=a.Word();
                            int? speed=profile.Travels() ? a.Number("guard-projectile-speed",Duel.GuardProjectileSpeed.Initial) : null;
                            a.End();
                            Export(destination,RecordCombat(Read(path),profile,speed));
                            break;
                        }
                        int version=a.Requested("folds") ? RidgeMap.FoldVersion :
                            a.Requested("terraces") ? RidgeMap.TerraceVersion :
                            a.Requested("foreland") ? RidgeMap.ForelandVersion :
                            a.Requested("outcrops") ? RidgeMap.OutcropVersion :
                            a.Requested("gullies") ? RidgeMap.GullyVersion :
                            a.Number("headlands",0,1)==1 ? RidgeMap.HeadlandVersion :
                            a.Number("capes",0,1)==1 ? RidgeMap.CapeVersion :
                            a.Number("relief",0,1)==1 ? RidgeMap.ReliefVersion : 0;
                        if(version!=0)
                        {
                            string inputHistory=a.Word(), script=a.Flag("case") ?? throw new ArgumentException("Supply --case.");
                            int tick=a.Number("at",-1), applied=a.Number("applied",-1);
                            a.End();
                            Export(destination,RecordRelief(Read(inputHistory),Text(Read(script,Limit)),tick,applied,version));
                            break;
                        }
                        int movement=a.Number("movement-roster",-1);
                        int active=a.Number("active-roster",-1);
                        int renewal=a.Number("renewal-roster",-1);
                        if(movement>=0 || active>=0 || renewal>=0)
                        {
                            int participants=a.Number("participants",-1);
                            string reference=destination+".json";
                            if(File.Exists(reference) || Directory.Exists(reference))
                                throw new IOException("Supply a new workload reference path.");
                            RecordedMatch match;
                            byte[] bytes;
                            object evidence;
                            if(renewal>=0)
                            {
                                if(movement>=0 || active>=0) throw new ArgumentException("Choose one roster control.");
                                int duration=a.Number("ticks",-1,1_000_000);
                                a.End();
                                match=DuelChecks.RenewalRoster(renewal,participants,duration,out bytes,out evidence);
                            }
                            else if(movement>=0)
                            {
                                if(active>=0) throw new ArgumentException("Choose one roster control.");
                                a.End();
                                match=DuelChecks.MovementRoster(movement,participants,out bytes,out evidence);
                            }
                            else
                            {
                                int steps=a.Number("ticks",-1,1_000_000);
                                bool crossfire=a.Number("crossfire",0,1)==1;
                                bool shuttle=a.Number("shuttle",0,1)==1;
                                bool maneuvers=a.Number("maneuvers",0,1)==1;
                                a.End();
                                match=DuelChecks.ActiveRoster(active,participants,steps,crossfire,shuttle,maneuvers);
                                bytes=match.Encode();
                                var workload=new RidgeWatchWorkload(bytes,active,participants,steps,out var end);
                                evidence=DuelChecks.WorkloadReference(workload,end);
                            }
                            Save(destination,bytes);
                            Save(reference,Encoding.UTF8.GetBytes(Json(evidence)));
                            Console.Write(Json(Summary(match)));
                            break;
                        }
                        int seed = a.Number("seed", ScenarioRules.DefaultSeed);
                        int starts = a.Number("starts", 0, RidgeMap.PairedDrawCount - 1);
                        int ticks = a.Number("ticks", 300, 1_000_000);
                        string? units = a.Flag("stage-unit"), input = a.Flag("rules");
                        bool solo = a.Number("solo", 0, 1) == 1;
                        a.End();
                        if (units != null)
                        {
                            if (input != null || solo) throw new ArgumentException("Use --stage-unit without --rules or --solo.");
                            Export(destination, DuelChecks.StageUnits(units, seed, starts, ticks));
                            break;
                        }
                        Export(destination, ScenarioRules.Capture(ScenarioRules.Load(input), seed, starts, ticks, solo));
                        break;
                    }
                    case "upgrade":
                    {
                        string source = a.Word(), output = Output(a);
                        a.End();
                        ScenarioArchive.Upgrade(source, output);
                        break;
                    }
                    case "regress":
                    {
                        string folder = a.Word();
                        string? root = a.Flag("output");
                        bool native = a.Number("allow-native", 0, 1) == 1;
                        a.End();
                        Regress(folder, root, native);
                        break;
                    }
                    case "run":
                    case "migrate":
                    {
                        string script = a.Word(), source = a.Word();
                        string? output = a.Flag("output");
                        string? baseline = command == "migrate" ? a.Flag("baseline") : null;
                        a.End();
                        ScenarioCase.Run(script, source, output, baseline, migrate: command == "migrate");
                        break;
                    }
                    case "verify":
                    case "replay":
                    case "fork":
                    {
                        string file = a.Word();
                        if (command == "verify" && file.EndsWith(".drill", StringComparison.OrdinalIgnoreCase))
                        {
                            a.End();
                            DrillScenarios.Verify(file);
                            break;
                        }
                        var bytes = Read(file);
                        int movement=command=="verify" ? a.Number("movement-roster",-1) : -1;
                        int renewal=command=="verify" ? a.Number("renewal-roster",-1) : -1;
                        if(renewal>=0)
                        {
                            string? mode=a.Flag("fresh-ai");
                            a.End();
                            if(movement>=0 || mode!=null && mode!="1") throw new ArgumentException("Choose one control. Use --fresh-ai 1 to regenerate.");
                            byte[] reference=Read(file+".json",Limit);
                            using var document=System.Text.Json.JsonDocument.Parse(reference);
                            var row=document.RootElement;
                            if(row.GetProperty("version").GetInt32()!=1 || row.GetProperty("kind").GetString()!="renewal" ||
                                row.GetProperty("active").GetInt32()!=renewal ||
                                row.GetProperty("sourceSha256").GetString()!=Hash(bytes).ToLowerInvariant())
                                throw new InvalidDataException("Expected this mixed renewal reference.");
                            string actual=Json(DuelChecks.RenewalReference(bytes,renewal));
                            if(!reference.AsSpan().SequenceEqual(Encoding.UTF8.GetBytes(actual)))
                                throw new InvalidDataException("Renewal recording and reference differ.");
                            if(mode!=null) DuelChecks.FreshRenewal(bytes,renewal);
                            Console.Write(Json(new {verification=mode==null ? "renewal" : "renewal-fresh-ai",
                                sourceSha256=Hash(bytes).ToLowerInvariant(),referenceSha256=Hash(reference).ToLowerInvariant()}));
                            break;
                        }
                        if(command=="verify" && a.Flag("fresh-ai") is string fresh)
                        {
                            a.End();
                            if(fresh!="1" || movement>=0)
                                throw new ArgumentException("Use --fresh-ai 1 only on a staged AI roster.");
                            Console.Write(VerifyFreshAI(bytes,Read(file+".json",Limit)));
                            break;
                        }
                        if(movement>=0)
                        {
                            a.End();
                            byte[] reference=Read(file+".json",Limit);
                            using var doc=System.Text.Json.JsonDocument.Parse(reference);
                            int seats=doc.RootElement.GetProperty("seats").GetInt32();
                            string actual=Json(DuelChecks.MovementReference(bytes,movement,seats));
                            if(!reference.AsSpan().SequenceEqual(Encoding.UTF8.GetBytes(actual)))
                                throw new InvalidDataException("Movement recording and reference differ.");
                            Console.Write(actual);
                            break;
                        }
                        if (command == "verify") a.End();
                        var source = OpenArchive(bytes, command == "verify");
                        if (command == "verify")
                        {
                            Console.Write(Json(Summary(source)));
                            break;
                        }
                        int actor = command == "replay" ? a.Number("why", -1) : -1;
                        if (actor != -1)
                        {
                            int seat = a.Number("seat", -1), at = a.Number("at", source.EndTick);
                            string field = a.Flag("field") ?? throw new ArgumentException("Select --field NAME.");
                            string change = a.Flag("change") ?? "first";
                            int stop = a.Number("applied", -1), within = a.Number("inputs", -1);
                            int from = a.Number("from", Math.Max(source.StartTick, at - Duel.Rate));
                            int start = a.Number("from-applied", -1);
                            a.End();
                            // Do not append the ordinary replay's private history or counts.
                            var result = RestoreArchive(bytes, source, () =>
                                ReplayCause.Query(source, seat, actor, field, change, from, start, at, stop, within));
                            Console.Write(Json(new { seat, actor, field, change, at, result }));
                            break;
                        }
                        string? script = command == "replay" ? a.Flag("case") : null;
                        var scene = script == null ? default : ScenarioScript.Opening(Text(Read(script, Limit)));
                        int tick = a.Number("at", script != null ? scene.Tick : command == "fork" ? -1 : source.EndTick);
                        if (tick < 0) throw new ArgumentException("Select a fork tick with --at.");
                        int inputs = a.Number("inputs", -1);
                        var (first, applied, last) = Position(source, tick,
                            a.Number("applied", script != null && inputs == -1 ? scene.Applied : -1), inputs);
                        if (command == "replay")
                        {
                            int from = a.Number("work-from", -1);
                            if (from != -1 && script == null)
                            {
                                int seat = a.Number("seat", -1), samples = a.Number("sample-forks", 0, 32);
                                a.End();
                                Console.Write(Json(RestoreArchive(bytes, source, () =>
                                    ReplayWork.Query(source, seat, from, tick, applied, samples))));
                                break;
                            }
                            if (from != -1) throw new ArgumentException("Use --seat, not --case, with --work-from.");
                            a.End();
                            if (script != null && (scene.Tick != tick || applied != (scene.Applied == -1 ? last : scene.Applied)))
                                throw new ArgumentException("Replay position conflicts with the case opening.");
                            var cursor = RestoreArchive(bytes, source, () => source.Open(tick, applied));
                            var (pov, ids) = script == null ? (-1, new Dictionary<string, int>()) : scene.Select!(cursor.Game);
                            var actors = new Dictionary<string, object>();
                            if (ids.Count > 0)
                            {
                                var view = cursor.Game.View(pov);
                                foreach (var (alias, id) in ids)
                                {
                                    var unit = view.Units.Single(u => u.Id == id);
                                    actors.Add(alias, new { id, kind = unit.Kind.ToString(), seat = unit.Seat,
                                        x = unit.X, y = unit.Y, heading = unit.Heading });
                                }
                            }
                            Console.Write(Json(new { cursor.Tick, cursor.Applied, cursor.RestoredTick,
                                cursor = new { tick, first, applied, last, inputs = applied - first,
                                    rules = cursor.Game.Config.Digest,
                                    sourceSha256 = Hash(bytes).ToLowerInvariant(), pov, actors },
                                fingerprint = Hash(cursor.Game.SaveState()), original = Summary(source),
                                observations = Recent(source, cursor.Game, cursor.Applied) }));
                            break;
                        }
                        string destination = Output(a);
                        string policy = a.Flag("ai") ?? "recorded";
                        int ticks = a.Number("ticks", 0, 1_000_000);
                        int end = policy == "recorded" ? a.Number("end-applied", -1) : -1;
                        a.End();
                        Export(destination, RestoreArchive(bytes, source, () => Branch(source, tick, applied, ticks, policy, end)));
                        break;
                    }
                    default: throw new ArgumentException(Usage);
                }
                return 0;
            }
            catch (Exception e)
            {
                // A failed scoped replay can contain a private directive in its
                // exception. Keep full diagnostics in the original private bundle.
                if (e is InvalidDataException && args[0] == "replay" && args.Contains("--why"))
                {
                    Console.Error.WriteLine("Scenario failed. The recording did not pass replay validation.");
                    return 2;
                }
                Console.Error.WriteLine("Scenario failed. " + e.Message);
                if (e.Data["ScenarioFolder"] is string folder)
                    Console.Error.WriteLine("First failure bundle " + Quote(folder));
                return 2;
            }
        }

        internal static bool Native(string key) => Checks.Resolve(key).NeedsHost;

        private static readonly string[] Switches = { "CROSSING_FULL_RIDGE",
            "CROSSING_RIDGE_FOCUS", "CROSSING_COAST_SWEEP", "CROSSING_WILD_SWEEP" };

        internal static object Controls() => new {
            flags = Switches.Where(key => Environment.GetEnvironmentVariable(key) == "1"),
            snapshot = HostRecordings.SnapshotEvery, fingerprint = HostRecordings.FingerprintEvery,
            seeds = int.TryParse(Environment.GetEnvironmentVariable("RIDGE_SEEDS"), out int seeds) ? seeds : 512
        };

        private const string PinFile = "managed.json";
        private const int Limit = 1 << 20;

        // Never follow a bundle-supplied filename. Hash related evidence as
        // well as the primary history, including any unverified attempt.
        private static string Evidence(string folder, int count, byte[] original, bool verify)
        {
            var files = new List<string>();
            void Check(string directory, string name, bool required)
            {
                string path = Path.Combine(directory, name);
                if (!required && !File.Exists(path)) return;
                Private(path);
                byte[] data = Read(path, name.EndsWith(".rcm", StringComparison.Ordinal) ? RecordedMatch.FileLimit : Limit);
                files.Add(name + " " + Hash(data));
                if (verify && name is "history.rcm" or "checkpoint.rcm") RecordedMatch.ReadScenario(data).Verify();
            }
            files.Add("case.json " + Hash(original));
            if (count == 0) Check(folder, "failure.json", true);
            for (int i = 0; i < count; i++)
            {
                string dir = i == 0 ? folder : Path.Combine(folder, "related-" + i);
                Private(dir);
                foreach (string file in new[] { "history.rcm", "checkpoint.rcm", "failure.json" }) Check(dir, file, true);
                foreach (string file in new[] { "divergence.json", "attempt.rcm", "history.txt", "recent.json", "observation-error.json" })
                    Check(dir, file, false);
            }
            return Hash(Encoding.UTF8.GetBytes(string.Join("\n", files)));
        }

        private static void Private(string path)
        {
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0 ||
                (!OperatingSystem.IsWindows() && (File.GetUnixFileMode(path) &
                    ~(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute)) != 0))
                throw new InvalidDataException("Use a private scenario bundle without linked entries.");
        }

        internal static void Pin(string folder, int count) =>
            Write(folder, PinFile, new { format = 1, evidence = Evidence(folder, count, Read(Path.Combine(folder, "case.json"), Limit), false) });

        // Resolve every existing component, including aliases in ancestors
        // of a not-yet-created output directory.
        private static string Physical(DirectoryInfo dir)
        {
            if (dir.LinkTarget != null) return Physical(new DirectoryInfo(dir.ResolveLinkTarget(true)!.FullName));
            return dir.Parent == null ? dir.FullName : Path.Combine(Physical(dir.Parent), dir.Name);
        }

        private static void Regress(string folder, string? output, bool native)
        {
            folder = Path.GetFullPath(folder);
            string target = Path.GetFullPath(output ?? Home);
            string relative = Path.GetRelativePath(Physical(new DirectoryInfo(folder)), Physical(new DirectoryInfo(target)));
            if (!Path.IsPathRooted(relative) && relative != ".." && !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal))
                throw new InvalidDataException("Write regression results outside the original bundle.");
            string pin = Path.Combine(folder, PinFile);
            if (!File.Exists(pin))
            {
                if (native) throw new InvalidDataException("Native opt-in requires a recorded built-in suite.");
                ScenarioCase.Recheck(folder, output);
                return;
            }
            Private(folder);
            Private(pin);
            string source = Path.Combine(folder, "case.json");
            Private(source);
            if (new[] { "original.json", "original.rcm", "review.json", "baseline.json" }.Any(f => File.Exists(Path.Combine(folder, f))))
                throw new InvalidDataException("Mixed declarative and automatic regression evidence.");
            byte[] stamp = Read(pin, Limit), input = Read(source, Limit);
            using var manifest = ScenarioScript.Document(Text(stamp));
            using var original = ScenarioScript.Document(Text(input));
            var row = original.RootElement;
            int count = row.GetProperty("matches").GetInt32();
            string? key = row.GetProperty("suite").GetString();
            string? name = row.GetProperty("name").GetString();
            if (row.GetProperty("format").GetInt32() != 1 || manifest.RootElement.GetProperty("format").GetInt32() != 1 ||
                count < 0 || string.IsNullOrEmpty(key) || string.IsNullOrEmpty(name) ||
                !Checks.Suites.Any(item => item.Key == key) ||
                row.GetProperty("reproduce").GetString() != "Tools/scenario.sh suite " + key)
                throw new InvalidDataException("Unrecognized automatic suite or evidence format.");
            if (Native(key) && !native)
                throw new InvalidDataException($"Suite {key} uses a native helper. Supply --allow-native 1 explicitly to rerun it.");
            if (manifest.RootElement.GetProperty("evidence").GetString() != Evidence(folder, count, input, true))
                throw new InvalidDataException("The recorded case or its failure evidence changed.");
            var controls = row.GetProperty("controls");
            var flags = controls.GetProperty("flags").EnumerateArray().Select(f => f.GetString()).ToArray();
            if (flags.Any(f => !Switches.Contains(f))) throw new InvalidDataException("Unknown regression switch.");
            var settings = Switches.ToDictionary(k => k, k => flags.Contains(k) ? "1" : (string?)null);
            string Positive(string field, int max = int.MaxValue)
            {
                int value = controls.GetProperty(field).GetInt32();
                if (value <= 0 || value > max) throw new InvalidDataException("Unsupported regression control.");
                return value.ToString(CultureInfo.InvariantCulture);
            }
            settings["CROSSING_RECORD_SNAPSHOT"] = Positive("snapshot");
            settings["CROSSING_RECORD_FINGERPRINT"] = Positive("fingerprint");
            if (key == "STANDARD") settings["RIDGE_SEEDS"] = Positive("seeds", 100_000);
            settings["CROSSING_RULE_REFERENCE"] = null;
            string result = NewFolder("regressions", target);
            settings["CROSSING_RECORD_DIR"] = result;
            var previous = settings.Keys.ToDictionary(k => k, Environment.GetEnvironmentVariable);
            Guid build = row.GetProperty("build").GetGuid();
            void Report(string status, string? error) => Write(result, "rerun.json",
                new { suite = key, name, histories = count, assertions = status, error, source = Hash(stamp),
                    originalBuild = build, currentBuild = typeof(Checks).Module.ModuleVersionId });
            try
            {
                foreach (var pair in settings) Environment.SetEnvironmentVariable(pair.Key, pair.Value);
                Console.WriteLine($"Verified {count} histories. Rerunning the {key} assertions for {name}.\n{result}");
                try { Scenario.Rerun(key, name); }
                catch (Exception error) { Report("failed", error.Message); throw; }
                if (build != typeof(Checks).Module.ModuleVersionId)
                {
                    const string review = "The current suite passed but the checks build changed. Review the original assertions.";
                    Report("review", review);
                    throw new InvalidDataException(review);
                }
                Report("passed", null);
                Console.WriteLine($"PASS {key} assertions including {name}. Original expectations retained.");
            }
            finally { foreach (var pair in previous) Environment.SetEnvironmentVariable(pair.Key, pair.Value); }
        }

        internal static string VerifyFreshAI(byte[] bytes,byte[] reference)
        {
            using var doc=System.Text.Json.JsonDocument.Parse(reference);
            var row=doc.RootElement;
            if(row.GetProperty("version").GetInt32()!=3 || row.GetProperty("sourceSha256").GetString()!=Hash(bytes).ToLowerInvariant())
                throw new InvalidDataException("Expected this staged AI recording's version 3 reference.");
            int ticks=row.GetProperty("activity").GetProperty("steps").GetInt32();
            var workload=new RidgeWatchWorkload(bytes,row.GetProperty("active").GetInt32(),
                row.GetProperty("seats").GetInt32(),ticks,out var replay);
            string projection=Json(DuelChecks.WorkloadReference(workload,replay));
            if(!reference.AsSpan().SequenceEqual(Encoding.UTF8.GetBytes(projection)))
                throw new InvalidDataException("Recorded AI workload and reference differ.");
            DuelChecks.CheckFreshRoster(workload,replay);
            return Json(new { verification="fresh-ai", sourceSha256=workload.SourceSha256,
                referenceSha256=Hash(reference).ToLowerInvariant(), canonicalHash=workload.CanonicalHash,
                active=workload.Active, seats=workload.SeatCount, startTick=workload.StartTick, endTick=workload.EndTick,
                applied=workload.InputCount, winner=workload.Winner, finalFingerprint=workload.FinalFingerprint });
        }

        private static string Output(Arguments args) => args.Flag("output") ?? throw new ArgumentException("Supply a new --output file.");

        // Private Stage 3 comparison. Rebuild the entire opening twice through
        // production construction. Never relabel a snapshot or apply AI state
        // computed on a different survey. The original run must be reproducible.
        internal static RecordedMatch RecordRelief(byte[] bytes,string script,int through,int cut,int version)
        {
            var source=OpenArchive(bytes,true);
            if(source.Staged || !source.WorldScale || source.StartTick!=0 || source.Seed is not int seed ||
                source.InputCount==0 || source.Inputs.Any(i=>i.Origin!=InputOrigin.Player) ||
                through<0 || through>source.EndTick || cut<source.Position(through,true) || cut>source.Position(through))
                throw new InvalidDataException("Use a complete unstaged player recording with its original seed.");
            var start=source.Fork(0,0);
            var survey=start.View(0).Layout.Survey;
            static (int Previous,Func<RidgeMap,RidgeMap> Apply) Upgrade(int version) => version switch
            {
                RidgeMap.FoldVersion=>(RidgeMap.TerraceVersion,static m=>m.WithFolds()),
                RidgeMap.TerraceVersion=>(RidgeMap.ForelandVersion,static m=>m.WithTerraces()),
                RidgeMap.ForelandVersion=>(RidgeMap.OutcropVersion,static m=>m.WithForeland()),
                RidgeMap.OutcropVersion=>(RidgeMap.GullyVersion,static m=>m.WithOutcrops()),
                RidgeMap.GullyVersion=>(RidgeMap.HeadlandVersion,static m=>m.WithGullies()),
                RidgeMap.HeadlandVersion=>(RidgeMap.CapeVersion,static m=>m.WithHeadlands()),
                RidgeMap.CapeVersion=>(RidgeMap.ReliefVersion,static m=>m.WithCapes()),
                RidgeMap.ReliefVersion=>(RidgeMap.BightVersion,static m=>m.WithRelief()),
                _=>throw new ArgumentOutOfRangeException(nameof(version))
            };
            var (previous,apply)=Upgrade(version);
            string error=version==RidgeMap.ReliefVersion ?
                "Expected a paired v13 game with the same playable survey under v14." :
                $"Expected a paired v{previous} coastal game with the same playable survey under v{version}.";
            if(!start.Participants.Paired || start.Solo || !start.FreeSites || !start.CanWatch || !survey.Coastal ||
                survey.BoardVersion!=previous ||
                source.CombatRules!=RidgeCombatRules.Original) throw new InvalidDataException(error);
            var target=apply(survey);
            if(!RidgeMap.TryRollBoard(seed,survey.Span!=0,start.Config.CoverCount,target.Capes ? target : survey,
                    out var current,relief:true) || !current.AtScale().WithScale(source.Scale).SameSurvey(target))
                throw new InvalidDataException(error);
            RecordedMatch Play(RidgeMap board)
            {
                var game=new Duel(start.Map,start.West,start.East,start.Config,start.Solo,
                    board.WithScale(source.Scale),start.StartDraw,start.FreeSites,source.WorldScale);
                using var recording=Scenario.Record(game,source.SnapshotEvery,source.FingerprintEvery,start.CanWatch,seed);
                // Restore the cut before the script's first intervention.
                // Reapplying its orders over the complete archive can leave
                // the state hash unchanged while duplicating both commands.
                var prefix=recording.ReplayPlayerPrefix(source,through,cut);
                var result=ScenarioScript.Run(script,prefix);
                if(result.Staged || result.EndTick!=source.EndTick || result.InputCount!=source.InputCount)
                    throw new InvalidDataException($"Expected {source.EndTick}/{source.InputCount}, got {result.EndTick}/{result.InputCount}.");
                for(int i=0;i<result.InputCount;i++)
                {
                    var expected=source.Input(i);
                    var actual=result.Input(i);
                    if((expected.Tick,expected.Seat,expected.Origin,expected.Accepted)!=
                        (actual.Tick,actual.Seat,actual.Origin,actual.Accepted) ||
                        !expected.Order.Equals(actual.Order) || !expected.Data.AsSpan().SequenceEqual(actual.Data))
                        throw new InvalidDataException($"Recorded command changed at {expected.Tick}/{i}.");
                }
                return result;
            }
            var baseline=Play(survey);
            if(!baseline.Encode().AsSpan().SequenceEqual(bytes))
                throw new InvalidDataException($"Fresh v{survey.BoardVersion} control changed archive {Hash(bytes)} to {Hash(baseline.Encode())}.");
            return Play(current);
        }

        internal static RecordedMatch RecordCombat(byte[] bytes,RidgeCombatRules combat,int? guardProjectileSpeed=null)
        {
            if(combat!=RidgeCombatRules.District && !combat.Travels() ||
                guardProjectileSpeed.HasValue && (!combat.Travels() ||
                !Duel.GuardProjectileSpeed.Accepts(guardProjectileSpeed.Value)))
                throw new ArgumentException("Choose District, Transit, Braced or Grounded. Inspect the Guard range with rules --key guardProjectileSpeed.");
            var source=OpenArchive(bytes,true);
            if(source.Staged || source.StartTick!=0 || source.InputCount==0 ||
                source.CombatRules!=RidgeCombatRules.Original || source.Seed==null ||
                !source.WorldScale || source.Inputs.Any(i=>i.Origin!=InputOrigin.Player))
                throw new InvalidDataException("Supply an unstaged Original opening with its seed and player orders.");
            var opening=source.Fork(0,0);
            if(!opening.Participants.Paired)
                throw new InvalidDataException("Combat comparisons require paired Original player orders.");
            if(combat.Travels() && !Duel.SupportsTransitSurvey(opening.View(0).Layout))
                throw new InvalidDataException("Guard travel needs an Original recording on a scaled relief survey.");
            var baseline=DuelChecks.RerecordImpact(source,RidgeCombatRules.Original);
            if(!baseline.Encode().AsSpan().SequenceEqual(bytes))
                throw new InvalidDataException("Fresh Original control changed. Keep the source and check its setup.");
            return DuelChecks.RerecordImpact(source,combat,guardProjectileSpeed);
        }

        private static void Export(string path, RecordedMatch match)
        {
            byte[] bytes = match.Encode();
            var check = RecordedMatch.Read(bytes);
            check.Verify();
            Save(path, bytes);
            Console.Write(Json(Summary(check)));
        }

        internal static RecordedMatch Branch(RecordedMatch source, int tick, int applied, int ticks, string policy, int end = -1)
        {
            if (policy == "recorded")
                return source.Window(tick, checked(tick + ticks), applied, ticks == 0 && end == -1 ? applied : end);
            var game = source.Fork(tick, applied);
            int[] seats = Controllers(game, policy);
            using var recording = game.Record(source.SnapshotEvery, source.FingerprintEvery);
            for (int i = 0; i < ticks; i++)
            {
                int before = game.Tick;
                if (policy == "both") game.WatchTick();
                else ScenarioScript.Advance(game, seats);
                if (game.Tick == before) throw new InvalidOperationException($"Clock held at {before}. Check pause, readiness or the result.");
            }
            return recording.Capture();
        }

        private static int[] Controllers(Duel game, string policy)
        {
            if (policy == "none") return Array.Empty<int>();
            if (policy == "all") return Enumerable.Range(0, game.SeatCount).ToArray();
            if (policy is "west" or "east" or "both")
            {
                if (!game.Participants.Paired)
                    throw new ArgumentException("Use --ai all or seat IDs for a roster recording.");
                // Both uses the paired Watch step, including its deployment order.
                return policy == "both" ? Array.Empty<int>() : new[] { policy == "west" ? 0 : 1 };
            }
            var ids = new List<int>();
            foreach (string name in policy.Split(','))
            {
                if (!int.TryParse(name, NumberStyles.None, CultureInfo.InvariantCulture, out int seat) ||
                    !game.Player(seat) || ids.Contains(seat))
                    throw new ArgumentException("Use --ai recorded, none, all or distinct seat IDs from this recording.");
                ids.Add(seat);
            }
            return ids.ToArray();
        }
    }
}
