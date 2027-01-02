#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using static Crossing.ScenarioFiles;

namespace Crossing
{
    internal static class ScenarioCommand
    {
        private const string Usage = @"Tools/scenario.sh verify MATCH [--movement-roster TOTAL | --fresh-ai 1]
                  fixture prepare RECIPE [RECIPE ...] --output DIRECTORY
                  fixture capture SUITE.CASE --output DIRECTORY
                  fixture capture-markers SUITE.CASE ID [ID ...] [--occurrences ID[,ID...]] --output DIRECTORY
                  fixture compare SUITE.CASE [SUITE.CASE ...]
                  fixture compare-failure SUITE.CASE OLD_FAILURE RESTORED_FAILURE OLD_CUT RESTORED_FIXTURE
                  fixture compare-aggregate-failure SUITE.CASE RECIPE OLD_FAILURE RESTORED_FAILURE OLD_CUT RESTORED_FIXTURE
                  fixture compare-captured SUITE.CASE OLD_COMPLETED NEW_COMPLETED OLD_CUT_ROOT RECIPE [RECIPE ...]
                  fixture compare-retired SUITE.CASE OLD_COMPLETED NEW_COMPLETED OLD_CUT_ROOT RELOCATION_MAP RECIPE
                  fixture fork-marker RECIPE BUNDLE [--records RECORD_ROOT] [--occurrence N] [--at T --applied N] [--output FILE]
                  fixture promote-marker RECIPE INDEX_DIR --records RECORD_ROOT [--occurrence N] --output RECIPE_DIRECTORY
                  fixture promote-observations SUITE.CASE INDEX_DIR --records RECORD_ROOT --selection PLAN --output DIRECTORY
                  fixture verify BUNDLE
                  fixture checkout --output DIRECTORY
                  replay MATCH [--at T] [--applied N | --inputs N] [--case CASE]
                  replay MATCH --work-from T --seat ID [--at T] [--applied N | --inputs N] [--sample-forks N]
                  replay MATCH --why ACTOR --seat ID --field NAME [--change first|last]
                         [--at T] [--applied N | --inputs N] [--from T] [--from-applied N]
                  replay MATCH --explain-travel ACTOR [--at T] [--applied N | --inputs N]
                  fork MATCH --at T --output FILE [--applied N | --inputs N] [--ticks N] [--ai recorded|none|all|ID[,ID...]|west|east|both] [--end-applied N]
                  run CASE MATCH [--baseline PRIOR] [--output ROOT]
                  regress BUNDLE [--output ROOT] [--allow-native 1]
                  list [--json]
                  suite NAME
                  rules [--key KEY] [--rules FILE] [--output NEW_FILE]
                  local-settings [--file PATH] [--batch 1]
                  record --output FILE [--seed N] [--ticks N] [--starts N] [--rules FILE] [--solo 1]
                         [--guard-projectile-speed N]
                  rules --key guardProjectileSpeed
                    Show the Guard launch speed range in mm/s. Set it separately from the live preset.
                  record --output FILE [--seed N] [--ticks N] [--starts N] --stage-unit KEY[,NEIGHBOUR]
                  record --output FILE --active-roster TOTAL --participants N --ticks N [--crossfire 1 | --shuttle 1 | --maneuvers 1]
                  record --output FILE --combined-roster TOTAL --participants N --ticks N [--shares C1,C2,...] [--crossfire 1 | --shuttle 1 | --maneuvers 1]
                  verify MATCH --combined-roster TOTAL [--shares C1,C2,...] [--fresh-ai 1]
                  record --output FILE --movement-roster TOTAL --participants N
                  record --output FILE --renewal-roster TOTAL --participants N --ticks N [--opening MATCH]
                  verify MATCH --renewal-roster TOTAL [--fresh-ai 1]
--renewal-roster is a private staged scenario with fresh planners for all human seats, followed by owner
orders for the final 80 steps on completed worker lanes. Verification replays the archive. --fresh-ai 1 also regenerates decisions.
--opening uses the first tick of a verified staged renewal of the same roster and duration and records fresh work from that cut.
--movement-roster stages two or eight human seats for two worker round trips. Keep FILE.json beside FILE.
Repeat --movement-roster TOTAL on verify to check every stride, queued turn, player command and reference.
--active-roster counts opening mobiles and keeps the founding HQs on top. --combined-roster includes those HQs.
Both are private staged workloads with two or eight AI seats and positive ticks. They do not establish economic reachability.
--shares supplies combined counts including each seat's HQ in seat order. The default divides evenly with any remainder first.
Plain verify replays inputs. Repeat --combined-roster to check the reference and opening count, optionally each share.
For either AI control, verify MATCH --fresh-ai 1 checks the reference and runs current controllers over the entire interval.
--crossfire 1 stages damaged Heavies among opposing patrols. It requires at least three ticks for launch, swept impact and automatic reacquisition.
--shuttle 1 queues marches on staged worker lanes before AI takes over. At least one worker must complete a return within the order queue limit.
--maneuvers 1 spreads ranks across the survey and orders founding workers to gather. It requires a queued worker return, harvest travel on every seat and AI-directed non-worker travel.
The AI recording includes FILE.json with the opening, actor activity, final state, AI inputs, Full observation and private packet hashes.
rules lists the selected preset's fields as JSON. --key filters by exact name. --output writes the full editable preset.
Scripts follow recorded inputs by default. An order or ai selection starts a branch.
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
--explain-travel inspects ACTOR's route, service access and bounded witness at the replay cursor.
Keep run output private. Check required synthetic test inputs before staging. Exports require new files. Each regression gets a new folder.";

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
            internal bool HasWord => words.Count != 0;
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
            internal int[]? Shares()
            {
                string? input=Flag("shares");
                if(input==null) return null;
                var parts=input.Split(',',RidgeCapacity.Participants+1);
                var counts=new int[parts.Length];
                for(int i=0;i<parts.Length;i++)
                    if(!int.TryParse(parts[i],NumberStyles.None,CultureInfo.InvariantCulture,out counts[i]) || counts[i]==0)
                        throw new ArgumentException("Use --shares with positive combined counts in seat order.");
                return counts;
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

        // Only the in-process fixture owner can supply a prepared survey.
        // Every CLI call still reads and decodes the checked archive bytes.
        internal sealed class PreparedReplay
        {
            private readonly string path, digest;
            private readonly RidgeMap terrain;

            internal PreparedReplay(string path, byte[] bytes, RidgeMap verifiedTerrain)
            {
                this.path = Path.GetFullPath(path);
                digest = Hash(bytes);
                terrain = verifiedTerrain.DepositGround();
            }

            internal RidgeMap For(string file, byte[] bytes)
            {
                if (Path.GetFullPath(file) != path || Hash(bytes) != digest)
                    throw new InvalidDataException("Prepared replay belongs to a different archive.");
                return terrain;
            }
        }

        internal static int Run(string[] args, PreparedReplay? preparedReplay = null)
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
                    case "fixture":
                    {
                        string action = a.Word();
                        if (action == "prepare")
                        {
                            var subjects = new List<string> { a.Word() };
                            while (a.HasWord) subjects.Add(a.Word());
                            string output = a.Flag("output") ?? throw new ArgumentException("Specify a new fixture output root.");
                            a.End();
                            // Validate all names before the first write. Each author still owns
                            // its recorder, state and output directory and checks its own cut.
                            if (subjects.Count != subjects.Distinct(StringComparer.Ordinal).Count() ||
                                subjects.Count > 1 && !subjects.All(Scenario.Situation.Known))
                                throw new ArgumentException("Expected distinct registered saved-situation recipes.");
                            foreach (string subject in subjects)
                                Console.WriteLine(Scenario.Situation.Known(subject)
                                    ? Scenario.Situation.Prepare(subject, Path.GetFullPath(output))
                                    : ScenarioCase.PrepareSynthetic(subject, Path.GetFullPath(output)));
                        }
                        else if (action == "verify")
                        {
                            string subject = a.Word();
                            a.End();
                            if (Scenario.Situation.Known(Path.GetFileName(Path.TrimEndingDirectorySeparator(subject))))
                                Scenario.Situation.VerifySaved(Path.GetFullPath(subject));
                            else ScenarioCase.VerifySynthetic(subject);
                            Console.WriteLine("Verified synthetic recipe, recording, companions and assertions.");
                        }
                        else if (action == "capture")
                        {
                            string subject = a.Word();
                            string output = a.Flag("output") ?? throw new ArgumentException("Specify a fresh capture output directory.");
                            a.End();
                            if (!Path.IsPathFullyQualified(output))
                                throw new ArgumentException("Use an absolute capture output directory.");
                            Scenario.Situation.CaptureCase(subject, output);
                        }
                        else if (action == "capture-markers")
                        {
                            string subject=a.Word();
                            var ids=new List<string>();
                            while (a.HasWord) ids.Add(a.Word());
                            string output=a.Flag("output") ?? throw new ArgumentException("Specify a fresh marker output directory.");
                            string[] occurrences=a.Flag("occurrences")?.Split(',') ?? Array.Empty<string>();
                            a.End();
                            if (!Path.IsPathFullyQualified(output))
                                throw new ArgumentException("Use an absolute marker output directory.");
                            Scenario.Situation.CaptureMarkers(subject,output,ids.ToArray(),occurrences);
                        }
                        else if (action is "compare-failure" or "compare-aggregate-failure")
                        {
                            string key = a.Word();
                            string? member = action == "compare-aggregate-failure" ? a.Word() : null;
                            string original = a.Word(), restored = a.Word();
                            string oldCut = a.Word(), newCut = a.Word();
                            a.End();
                            CompareFailureEvidence(key, original, restored, oldCut, newCut, member);
                        }
                        else if (action == "fork-marker")
                        {
                            string id=a.Word(), bundle=a.Word();
                            int tick=a.Number("at",-1), applied=a.Number("applied",-1);
                            string? output=a.Flag("output"), records=a.Flag("records");
                            int occurrence=a.Number("occurrence",-1);
                            a.End();
                            if (records==null)
                            {
                                if (occurrence>=0) throw new ArgumentException("Occurrence requires an actual raw observation.");
                                Scenario.Situation.VerifyPreparationMarker(id,bundle,tick,applied,output);
                            }
                            else Scenario.Situation.VerifyRawMarker(id,bundle,records,tick,applied,output,
                                occurrence<0 ? null : occurrence);
                        }
                        else if (action == "promote-marker")
                        {
                            string id=a.Word(), bundle=a.Word();
                            string records=a.Flag("records") ?? throw new ArgumentException("Specify actual retained records.");
                            string output=a.Flag("output") ?? throw new ArgumentException("Specify a fresh preparation directory.");
                            int occurrence=a.Number("occurrence",-1);
                            a.End();
                            if (!Path.IsPathFullyQualified(output) || !Path.IsPathFullyQualified(records))
                                throw new ArgumentException("Use absolute marker paths.");
                            Scenario.Situation.PromoteRawMarker(id,bundle,records,output,occurrence<0 ? null : occurrence);
                        }
                        else if (action == "promote-observations")
                        {
                            string key=a.Word(), bundle=a.Word();
                            string records=a.Flag("records") ?? throw new ArgumentException("Specify actual retained records.");
                            string selection=a.Flag("selection") ?? throw new ArgumentException("Specify exact compiler selection.");
                            string output=a.Flag("output") ?? throw new ArgumentException("Specify fresh promotion output.");
                            a.End();
                            if (!Path.IsPathFullyQualified(output) || !Path.IsPathFullyQualified(records) ||
                                !Path.IsPathFullyQualified(selection))
                                throw new ArgumentException("Use absolute promotion paths.");
                            Scenario.Situation.PromoteRawGroup(key,bundle,records,selection,output);
                        }
                        else if (action is "compare-captured" or "compare-retired")
                        {
                            string key = a.Word(), original = a.Word(), restored = a.Word(), cuts = a.Word();
                            string? relocation=action=="compare-retired" ? a.Word() : null;
                            var ids = new List<string> { a.Word() };
                            while (a.HasWord) ids.Add(a.Word());
                            a.End();
                            var pieces = key.Split('.',2);
                            var group = Scenario.Situation.CatalogueMembers(key);
                            if (pieces.Length != 2 || !Checks.CanRecordCase(pieces[0],pieces[1]) ||
                                ids.Count != ids.Distinct(StringComparer.Ordinal).Count() ||
                                !ids.All(id => Scenario.Situation.Known(id) && group.Contains(id)) ||
                                Physical(new DirectoryInfo(Path.GetFullPath(original))) == Physical(new DirectoryInfo(Path.GetFullPath(restored))))
                                throw new InvalidDataException("Expected distinct captures and exact registered members.");
                            Scenario.Situation.CompareCapturedMembers(key,original,restored,cuts,ids.ToArray(),relocation);
                        }
                        else if (action == "compare")
                        {
                            string subject = a.Word();
                            a.End();
                            Scenario.Situation.CompareCase(subject);
                        }
                        else if (action == "checkout")
                        {
                            string output = a.Flag("output") ?? throw new ArgumentException("Specify the existing private scenario output.");
                            a.End();
                            ScenarioCase.CopyCheckoutFixtures(output);
                        }
                        else throw new ArgumentException(Usage);
                        break;
                    }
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
                        int movement=a.Number("movement-roster",-1);
                        int active=a.Number("active-roster",-1);
                        int renewal=a.Number("renewal-roster",-1);
                        int combined=a.Number("combined-roster",-1);
                        int controls=new[]{movement,active,renewal,combined}.Count(n=>n>=0);
                        if(controls>1) throw new ArgumentException("Choose one roster control.");
                        if(controls==1)
                        {
                            int participants=a.Number("participants",-1);
                            string reference=destination+".json";
                            if(File.Exists(reference) || Directory.Exists(reference))
                                throw new IOException("Supply a new workload reference path.");
                            RecordedMatch match;
                            byte[] bytes;
                            byte[]? renewalOpening=null;
                            object evidence;
                            if(renewal>=0)
                            {
                                int duration=a.Number("ticks",-1,1_000_000);
                                string? opening=a.Flag("opening");
                                a.End();
                                if(opening!=null) renewalOpening=Read(opening);
                                match=DuelChecks.RenewalRoster(renewal,participants,duration,out bytes,out evidence,
                                    openingBytes:renewalOpening);
                            }
                            else if(movement>=0)
                            {
                                a.End();
                                match=DuelChecks.MovementRoster(movement,participants,out bytes,out evidence);
                            }
                            else
                            {
                                int steps=a.Number("ticks",-1,1_000_000);
                                bool crossfire=a.Number("crossfire",0,1)==1;
                                bool shuttle=a.Number("shuttle",0,1)==1;
                                bool maneuvers=a.Number("maneuvers",0,1)==1;
                                int[]? shares=combined>=0 ? DuelChecks.CombinedShares(combined,participants,a.Shares()) : null;
                                a.End();
                                if(shares!=null) active=shares.Sum();
                                match=DuelChecks.ActiveRoster(active,participants,steps,crossfire,shuttle,maneuvers,shares:shares);
                                bytes=match.Encode();
                                var workload=new RidgeWatchWorkload(bytes,active,participants,steps,out var end,shares:shares);
                                if(shares!=null && workload.Population.Opening!=combined)
                                    throw new InvalidDataException("The recorded opening differs from the requested combined count.");
                                evidence=DuelChecks.WorkloadReference(workload,end);
                            }
                            Save(destination,bytes);
                            Save(reference,Encoding.UTF8.GetBytes(Json(evidence)));
                            object summary=Summary(match);
                            if(renewalOpening!=null)
                            {
                                var bound=JsonSerializer.SerializeToNode(summary)!.AsObject();
                                bound["openingSourceSha256"]=Hash(renewalOpening).ToLowerInvariant();
                                bound["openingFingerprint"]=RecordedMatch.Hex(match.Marks[0].Hash);
                                summary=bound;
                            }
                            Console.Write(Json(summary));
                            break;
                        }
                        int seed = a.Number("seed", ScenarioRules.DefaultSeed);
                        // Duel validates the draw against the actual generated survey in both recording paths.
                        int starts = a.Number("starts", 0);
                        int ticks = a.Number("ticks", 300, 1_000_000);
                        string? units = a.Flag("stage-unit"), input = a.Flag("rules");
                        bool solo = a.Number("solo", 0, 1) == 1;
                        if (units != null)
                        {
                            a.End();
                            if (input != null || solo) throw new ArgumentException("Use --stage-unit without --rules or --solo.");
                            Export(destination, DuelChecks.StageUnits(units, seed, starts, ticks));
                            break;
                        }
                        int speed = a.Number("guard-projectile-speed", Duel.GuardProjectileSpeed.Initial);
                        a.End();
                        Export(destination, ScenarioRules.Capture(ScenarioRules.Load(input), seed, starts, ticks, solo, speed));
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
                    {
                        string script = a.Word(), source = a.Word();
                        string? output = a.Flag("output");
                        string? baseline = a.Flag("baseline");
                        a.End();
                        ScenarioCase.Run(script, source, output, baseline);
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
                            if(row.GetProperty("version").GetInt32()!=DuelChecks.RenewalReferenceVersion ||
                                row.GetProperty("kind").GetString()!="renewal" ||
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
                        int combined=command=="verify" ? a.Number("combined-roster",-1) : -1;
                        string? fresh=command=="verify" ? a.Flag("fresh-ai") : null;
                        if(combined>=0 || fresh!=null)
                        {
                            int[]? shares=combined>=0 ? a.Shares() : null;
                            a.End();
                            if((fresh!=null && fresh!="1") || movement>=0)
                                throw new ArgumentException("Use --fresh-ai 1 only on a staged AI roster.");
                            Console.Write(VerifyRosterAI(bytes,Read(file+".json",Limit),fresh!=null,combined,shares));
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
                        var terrain = preparedReplay?.For(file, bytes);
                        var source = OpenArchive(bytes, command == "verify", openingTerrain:terrain);
                        if (command == "verify")
                        {
                            Console.Write(Json(Summary(source, terrain)));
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
                        if (command == "replay" && a.Flag("explain-travel") is string explainFlag)
                        {
                            Console.Write(Json(ExplainTravel(bytes, source, terrain, explainFlag, a)));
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
                            var cursor = RestoreArchive(bytes, source, () =>
                                source.Timeline.Open(source.Timeline.At(tick, applied), terrain));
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
                                fingerprint = Hash(cursor.Game.SaveState()), Ready = cursor.Game.AllActiveSeatsReady,
                                original = Summary(source, terrain),
                                observations = Recent(source, cursor.Game, cursor.Applied) }));
                            break;
                        }
                        string destination = Output(a);
                        string policy = a.Flag("ai") ?? "recorded";
                        int ticks = a.Number("ticks", 0, 1_000_000);
                        int end = policy == "recorded" ? a.Number("end-applied", -1) : -1;
                        a.End();
                        Export(destination, RestoreArchive(bytes, source, () =>
                            Branch(source, tick, applied, ticks, policy, end, terrain)), terrain);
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
                if ((args[0] is "run" or "regress") &&
                    e.Data[typeof(ScenarioScript.AssertionFailure)] is ScenarioScript.AssertionFailure failure)
                    Console.Error.WriteLine("SCENARIO_ASSERTION_FAILURE " + JsonSerializer.Serialize(new { Schema = 1, Failure = failure }));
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
        private static (string Seal,DuelChecks.OpeningDeliveryReplay? Replay) Evidence(
            string folder, int count, byte[] original, bool verify, string? opening = null, string? origin = null)
        {
            var files = new List<string>();
            DuelChecks.OpeningDeliveryReplay? replay = null;
            void Check(string directory, string name, bool required, RecordedMatch? terminal = null)
            {
                string path = Path.Combine(directory, name);
                if (!required && !File.Exists(path)) return;
                Private(path);
                byte[] data = Read(path, name.EndsWith(".rcm", StringComparison.Ordinal) ? RecordedMatch.FileLimit : Limit);
                string digest = Hash(data);
                files.Add(name + " " + digest);
                if (!verify || name is not ("history.rcm" or "checkpoint.rcm")) return;
                if (terminal != null)
                {
                    if (!data.AsSpan().SequenceEqual(terminal.Encode()))
                        throw new InvalidDataException("The native chain does not match its retained terminal diagnosis.");
                    return;
                }
                var history = RecordedMatch.Read(data);
                if (opening != null && name == "history.rcm" && directory == folder)
                {
                    // A real verifier advances the entire original stream;
                    // the branch can reuse the terrain this run verified.
                    var cursor = new MatchCursor(history);
                    cursor.Advance(history.EndTick, history.InputCount);
                    replay = DuelChecks.DeliveryReplay(opening, origin, digest, history, cursor.VerifiedGame.CheckpointTerrain);
                }
                else history.Verify();
            }
            files.Add("case.json " + Hash(original));
            if (count == 0) Check(folder, "failure.json", true);
            for (int i = 0; i < count; i++)
            {
                string dir = i == 0 ? folder : Path.Combine(folder, "related-" + i);
                Private(dir);
                RecordedMatch? terminal = null;
                string chain = Path.Combine(dir, "history.rcmc");
                if (new FileInfo(chain).LinkTarget != null)
                    throw new InvalidDataException("Use a private scenario bundle without linked entries.");
                if (File.Exists(chain))
                {
                    Private(chain);
                    using var input = MatchChain.OpenPrefix(chain);
                    long bytes = input.Length;
                    byte[] digest = MatchChain.Digest(input, bytes);
                    if (verify)
                    {
                        if (opening != null && dir == folder)
                            throw new InvalidDataException("An opening control requires its bounded original recording.");
                        bool interrupted = File.Exists(Path.Combine(dir, "history.txt"));
                        input.Position = 0;
                        terminal = Scenario.NativeCapture.VerifyPublishedChain(input, interrupted).LastSegment;
                        input.Position = 0;
                        if (!MatchChain.Digest(input, bytes).AsSpan().SequenceEqual(digest))
                            throw new InvalidDataException("The native chain changed during verification.");
                    }
                    if (input.Length != bytes) throw new InvalidDataException("The native chain changed during verification.");
                    files.Add("history.rcmc " + Convert.ToHexString(digest));
                }
                Check(dir, "history.rcm", true, terminal);
                foreach (string file in new[] { "checkpoint.rcm", "failure.json" }) Check(dir, file, true);
                foreach (string file in new[] { "divergence.json", "attempt.rcm", "history.txt", "recent.json", "observation-error.json" })
                    Check(dir, file, false);
            }
            return (Hash(Encoding.UTF8.GetBytes(string.Join("\n", files))), replay);
        }

        private static void Private(string path)
        {
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0 ||
                (!OperatingSystem.IsWindows() && (File.GetUnixFileMode(path) &
                    ~(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute)) != 0))
                throw new InvalidDataException("Use a private scenario bundle without linked entries.");
        }

        internal static void Pin(string folder, int count) =>
            Write(folder, PinFile, new { format = 1, evidence = Evidence(folder, count,
                Read(Path.Combine(folder, "case.json"), Limit), false).Seal });

        // Resolve every existing component, including aliases in ancestors
        // of a not-yet-created output directory.
        private static string Physical(DirectoryInfo dir)
        {
            if (dir.LinkTarget != null) return Physical(new DirectoryInfo(dir.ResolveLinkTarget(true)!.FullName));
            return dir.Parent == null ? dir.FullName : Path.Combine(Physical(dir.Parent), dir.Name);
        }

        private static void CompareFailureEvidence(string key, string original, string restored,
            string originalPreparation, string restoredPreparation, string? member = null)
        {
            bool aggregate = member != null;
            original = Path.GetFullPath(original);
            restored = Path.GetFullPath(restored);
            if (Physical(new DirectoryInfo(original)) == Physical(new DirectoryInfo(restored)))
                throw new InvalidDataException("Need separate actual failure executions.");
            var pieces = key.Split('.', 2);
            var group = Scenario.Situation.CatalogueMembers(key);
            if (pieces.Length != 2 || !Checks.CanRecordCase(pieces[0], pieces[1]) ||
                group.Count == 0 || !aggregate && group.Count != 1)
                throw new InvalidDataException("Expected a registered converted failure case.");
            string id = member ?? group.Single();
            if (!Scenario.Situation.Known(id) || !group.Contains(id))
                throw new InvalidDataException("Invalid converted member of failure case.");

            static bool Same(JsonElement a, JsonElement b, string field) =>
                a.GetProperty(field).GetRawText() == b.GetProperty(field).GetRawText();

            (JsonElement Case, JsonElement Failure) EvidenceRow(string folder)
            {
                Private(folder);
                string[] leaves = { "case.json", "checkpoint.rcm", "failure.json", "history.rcm", "managed.json", "recent.json" };
                if (!leaves.SequenceEqual(Directory.GetFiles(folder).Select(Path.GetFileName)
                    .OrderBy(name => name, StringComparer.Ordinal)))
                    throw new InvalidDataException("Unsupported, incomplete or divergent failed case bundle.");
                byte[] input = Read(Path.Combine(folder,"case.json"), Limit);
                using var document = ScenarioScript.Document(Text(input));
                using var pin = ScenarioScript.Document(Text(Read(Path.Combine(folder,PinFile), Limit)));
                using var failure = ScenarioScript.Document(Text(Read(Path.Combine(folder,"failure.json"), Limit)));
                var row = document.RootElement;
                var fault = failure.RootElement;
                int count = row.GetProperty("matches").GetInt32();
                if (row.GetProperty("format").GetInt32() != 2 || row.GetProperty("suite").GetString() != pieces[0] ||
                    row.GetProperty("family").GetString() != pieces[1] ||
                    (aggregate ? count < 1 : count != 1) ||
                    row.GetProperty("hosts").GetInt32() != 0 || !aggregate && fault.GetProperty("related").GetBoolean() ||
                    row.GetProperty("reproduce").GetString() != "Tools/scenario.sh suite " + pieces[0] ||
                    pin.RootElement.GetProperty("format").GetInt32() != 1 ||
                    pin.RootElement.GetProperty("evidence").GetString() != Evidence(folder,count,input,false).Seal)
                    throw new InvalidDataException("Changed pinned failed case ownership.");
                var related = Directory.GetDirectories(folder).Select(Path.GetFileName).ToHashSet(StringComparer.Ordinal);
                if (!related.SetEquals(Enumerable.Range(1,count-1).Select(i => "related-" + i)))
                    throw new InvalidDataException("Unexpected related failure histories.");
                foreach (string? child in related)
                {
                    var dir = Path.Combine(folder,child!);
                    if (Directory.GetDirectories(dir).Length != 0 ||
                        !new[] {"checkpoint.rcm","failure.json","history.rcm","recent.json"}.SequenceEqual(
                            Directory.GetFiles(dir).Select(Path.GetFileName).OrderBy(name => name,StringComparer.Ordinal)))
                        throw new InvalidDataException("Unexpected related failure content.");
                }
                foreach (string field in new[] { "expected", "actual", "message" })
                    if (!Same(row,fault,field)) throw new InvalidDataException("Inconsistent actual failure identity.");
                return (row.Clone(), fault.Clone());
            }
            var a = EvidenceRow(original);
            var b = EvidenceRow(restored);
            if (aggregate)
            {
                // Unrelated reference openings can disappear when an
                // inherited preparation is restored. Each full case bundle
                // remains independently pinned; only its actual selected
                // failing game must match, never a sibling or a test result.
                string? name = a.Case.GetProperty("name").GetString();
                bool Origin(JsonElement row, bool restoredSide) =>
                    row.GetProperty("matches").GetInt32() > 1
                        ? row.GetProperty("origin").ValueKind == JsonValueKind.Null
                        : (restoredSide ? row.GetProperty("origin").GetString() == id
                            : row.GetProperty("origin").GetString() is string origin && origin != id);
                if (!Origin(a.Case,false) || !Origin(b.Case,true) || name == null ||
                    a.Failure.GetProperty("name").GetString() == name + " · " + id ||
                    a.Failure.GetProperty("name").GetString()?.StartsWith(name + " · ",StringComparison.Ordinal) != true ||
                    b.Failure.GetProperty("name").GetString() != name + " · " + id)
                    throw new InvalidDataException("Need the selected original and restored failure member.");
            }
            else if (a.Case.GetProperty("origin").GetString() == id || b.Case.GetProperty("origin").GetString() != id)
                throw new InvalidDataException("Need original author and actual restored fixture failure.");
            if (!Same(a.Case,b.Case,"matches"))
            {
                if (!aggregate || !Scenario.Situation.UsesInheritedCapture(id))
                    throw new InvalidDataException("Changed failed case match count.");
                Console.WriteLine($"CAPTURE_REFERENCE_COUNTS {key} original={a.Case.GetProperty("matches").GetInt32()} restored={b.Case.GetProperty("matches").GetInt32()}");
            }
            foreach (string field in new[] { "name", "suite", "family", "controls", "expected", "actual", "message" })
                if (!Same(a.Case,b.Case,field)) throw new InvalidDataException($"Changed failed case {field}.");
            if (!aggregate && !Same(a.Failure,b.Failure,"failingTick"))
                throw new InvalidDataException("Changed actual failure tick.");
            foreach (string field in new[] { "reason", "expected", "actual", "message", "operation",
                "lastValidOperation", "checkpoint", "checkpointOperation" })
                if (!Same(a.Failure,b.Failure,field)) throw new InvalidDataException($"Changed actual failure {field}.");
            var aRecording = a.Failure.GetProperty("recording");
            var bRecording = b.Failure.GetProperty("recording");
            if (!aRecording.EnumerateObject().Select(p => p.Name).SequenceEqual(bRecording.EnumerateObject().Select(p => p.Name)))
                throw new InvalidDataException("Changed failure recording summary shape.");
            foreach (var property in aRecording.EnumerateObject())
                if (property.Name != "FingerprintCount" && !Same(aRecording,bRecording,property.Name))
                    throw new InvalidDataException($"Changed failure recording {property.Name}.");
            int tick = aRecording.GetProperty("EndTick").GetInt32();
            foreach (var failure in new[] { a.Failure,b.Failure })
            {
                var point = failure.GetProperty("failingTick");
                if (point.ValueKind != JsonValueKind.Null && point.GetInt32() != tick ||
                    !aggregate && point.ValueKind == JsonValueKind.Null)
                    throw new InvalidDataException("Changed verified actual failure tick.");
            }
            int applied = a.Failure.GetProperty("operation").GetInt32();
            if (a.Failure.GetProperty("lastValidOperation").GetInt32() != applied ||
                aRecording.GetProperty("EndTick").GetInt32() != tick ||
                aRecording.GetProperty("InputCount").GetInt32() != applied)
                throw new InvalidDataException("Failure is not at the verified terminal cursor.");
            var checkpoint = Read(Path.Combine(original,"checkpoint.rcm"),RecordedMatch.FileLimit);
            if (!checkpoint.SequenceEqual(Read(Path.Combine(restored,"checkpoint.rcm"),RecordedMatch.FileLimit)))
                throw new InvalidDataException("Changed actual failed case checkpoint.");
            int extra = Scenario.Situation.CompareRedHistories(id, Path.Combine(original,"history.rcm"),
                Path.Combine(restored,"history.rcm"), originalPreparation, restoredPreparation, tick, applied,
                a.Failure.GetProperty("checkpoint").GetInt32(), a.Failure.GetProperty("checkpointOperation").GetInt32(),
                aRecording.GetProperty("FingerprintCount").GetInt32(), bRecording.GetProperty("FingerprintCount").GetInt32(),
                aRecording.GetProperty("FinalFingerprint").GetString() ?? throw new InvalidDataException("Missing failure fingerprint."), checkpoint);
            // The generic capture already wrote final canonical inputs. Prove
            // that those independently regenerate the same saved prefix once;
            // do not rerun the original whole assertion-bearing aggregate.
            string Records(string path) => Path.GetDirectoryName(Path.GetDirectoryName(Path.GetFullPath(path))!)!;
            Scenario.Situation.VerifyPreparationAssertions(id,Records(original),Records(restored),allowEmpty:true);
            Scenario.Situation.VerifySaved(restoredPreparation);
            Console.WriteLine($"RED_EQUIVALENT {key}{(aggregate ? "/" + id : "")} tick={tick} operation={applied} extraCutFingerprints={extra}; both gameplay executions remain red.");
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
            if (row.GetProperty("format").GetInt32() != 2 || manifest.RootElement.GetProperty("format").GetInt32() != 1 ||
                count < 0 || string.IsNullOrEmpty(key) || string.IsNullOrEmpty(name) ||
                !Checks.Suites.Any(item => item.Key == key) ||
                row.GetProperty("reproduce").GetString() != "Tools/scenario.sh suite " + key)
                throw new InvalidDataException("Unrecognized automatic suite or evidence format.");
            string? family = row.GetProperty("family").GetString();
            if (family is not null && !Checks.CanRecordCase(key, family))
                throw new InvalidDataException("Unrecognized scenario case or missing authority.");
            if (Native(key) && !native)
                throw new InvalidDataException($"Suite {key} uses a native helper. Supply --allow-native 1 explicitly to rerun it.");
            Guid build = row.GetProperty("build").GetGuid();
            string? opening = count == 1 && key is ("SCALE" or "SCALE_OPENING") &&
                build == typeof(Checks).Module.ModuleVersionId ? family : null;
            string? origin = opening != null ? row.GetProperty("origin").GetString() : null;
            var (evidence, replay) = Evidence(folder, count, input, true, opening, origin);
            if (manifest.RootElement.GetProperty("evidence").GetString() != evidence)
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
            void Report(string status, string? error) => Write(result, "rerun.json",
                new { suite = key, name, family, histories = count, assertions = status, error, source = Hash(stamp),
                    replayedOpening = replay?.Sha256, originalBuild = build, currentBuild = typeof(Checks).Module.ModuleVersionId });
            try
            {
                foreach (var pair in settings) Environment.SetEnvironmentVariable(pair.Key, pair.Value);
                Console.WriteLine($"Verified {count} histories. Rerunning the {key} assertions for {name}.\n{result}");
                try { Scenario.Rerun(key, name, family, replay); }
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

        internal static string VerifyRosterAI(byte[] bytes,byte[] reference,bool fresh,int combined=-1,int[]? requested=null)
        {
            using var doc=System.Text.Json.JsonDocument.Parse(reference);
            var row=doc.RootElement;
            if(row.GetProperty("version").GetInt32()!=DuelChecks.AIReferenceVersion ||
                row.GetProperty("sourceSha256").GetString()!=Hash(bytes).ToLowerInvariant())
                throw new InvalidDataException($"Expected this staged AI recording's version {DuelChecks.AIReferenceVersion} reference.");
            int seats=row.GetProperty("seats").GetInt32();
            var population=row.GetProperty("population");
            int opening=population.GetProperty("opening").GetInt32();
            var counts=population.GetProperty("seats");
            if((combined>=0 && combined!=opening) || counts.GetArrayLength()!=seats || seats>RidgeCapacity.Participants)
                throw new InvalidDataException("Wrong combined opening count or seat count.");
            var expected=counts.EnumerateArray().Select(s=>s.GetProperty("opening").GetInt32()).ToArray();
            if(requested!=null && !requested.SequenceEqual(expected))
                throw new InvalidDataException("Wrong combined shares for this recording.");
            // The reference is untrusted. Require its seat counts to match
            // actual deployment, policy, grants and the entire replay below.
            var shares=DuelChecks.CombinedShares(opening,seats,expected);
            int ticks=row.GetProperty("activity").GetProperty("steps").GetInt32();
            var workload=new RidgeWatchWorkload(bytes,row.GetProperty("active").GetInt32(),
                seats,ticks,out var replay,shares:shares);
            string projection=Json(DuelChecks.WorkloadReference(workload,replay));
            if(!reference.AsSpan().SequenceEqual(Encoding.UTF8.GetBytes(projection)))
                throw new InvalidDataException("Recorded AI workload and reference differ.");
            if(fresh) DuelChecks.CheckFreshRoster(workload,replay);
            return Json(new { verification=fresh ? "fresh-ai" : "combined-roster",sourceSha256=workload.SourceSha256,
                opening=workload.Population.Opening,live=workload.Population.Live,
                referenceSha256=Hash(reference).ToLowerInvariant(), canonicalHash=workload.CanonicalHash,
                active=workload.Active, seats=workload.SeatCount, startTick=workload.StartTick, endTick=workload.EndTick,
                applied=workload.InputCount, winner=workload.Winner, finalFingerprint=workload.FinalFingerprint });
        }

        private static string Output(Arguments args) => args.Flag("output") ?? throw new ArgumentException("Supply a new --output file.");

        private static void Export(string path, RecordedMatch match, RidgeMap? openingTerrain = null)
        {
            byte[] bytes = match.Encode();
            var check = OpenArchive(bytes, verify:true, openingTerrain:openingTerrain);
            Save(path, bytes);
            Console.Write(Json(Summary(check, openingTerrain)));
        }

        internal static RecordedMatch Branch(RecordedMatch source, int tick, int applied, int ticks, string policy,
            int end = -1, RidgeMap? openingTerrain = null, string? timingBranch = null)
        {
            if (policy == "recorded")
                return source.Window(tick, checked(tick + ticks), applied, ticks == 0 && end == -1 ? applied : end);
            var game = source.Timeline.Open(source.Timeline.At(tick, applied), openingTerrain).VerifiedGame;
            int[] seats = Controllers(game, policy);
            using var recording = game.Record(source.SnapshotEvery, source.FingerprintEvery);
            using var gameplay = timingBranch == null ? default : Scenario.TimedGameplay(game, timingBranch);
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
                    !game.IsParticipantSeat(seat) || ids.Contains(seat))
                    throw new ArgumentException("Use --ai recorded, none, all or distinct seat IDs from this recording.");
                ids.Add(seat);
            }
            return ids.ToArray();
        }

        internal static Duel.TravelExplanation ExplainTravel(params string[] args) =>
            ExplainTravel(args, null);

        internal static Duel.TravelExplanation ExplainTravel(string[] args, PreparedReplay? preparedReplay)
        {
            var a = new Arguments(args);
            if (a.Word() != "replay") throw new ArgumentException("Expected replay --explain-travel.");
            string file = a.Word();
            string explainFlag = a.Flag("explain-travel") ?? throw new ArgumentException("Missing --explain-travel");
            byte[] bytes = Read(file);
            var terrain = preparedReplay?.For(file, bytes);
            return ExplainTravel(bytes, OpenArchive(bytes, verify: false, openingTerrain: terrain), terrain, explainFlag, a);
        }

        private static Duel.TravelExplanation ExplainTravel(
            byte[] bytes, RecordedMatch source, RidgeMap? terrain, string explainFlag, Arguments a)
        {
            if (!int.TryParse(explainFlag, NumberStyles.None, CultureInfo.InvariantCulture, out int explainActor) ||
                explainActor <= 0)
                throw new ArgumentException("Invalid --explain-travel");
            int tick = a.Number("at", source.EndTick);
            if (tick < 0) throw new ArgumentException("Select a replay tick with --at.");
            var (first, applied, last) = Position(source, tick, a.Number("applied", -1), a.Number("inputs", -1));
            a.End();
            return RestoreArchive(bytes, source, () =>
            {
                var cursor = source.Timeline.Open(source.Timeline.At(tick, applied), terrain);
                return cursor.VerifiedGame.ExplainTravel(tick, first, applied, last, cursor.RestoredTick, explainActor);
            });
        }
    }

    public sealed partial class Duel
    {
        internal sealed record TravelCursor(
            int Tick, int First, int Applied, int Last, int Inputs, int RestoredTick, string Rules);

        internal sealed record ServiceGoalStatus(
            string Kind, bool Legal, string Reason, int NodeId, bool KnownSeam, int ReportedOre,
            int ReceiverId, int OpenPickups, int OpenDeliveries);

        internal sealed record ParticipantTravel(
            int Seat, int ActorId, string Kind, int[] Position, int[] Target,
            string State, string Standby, bool RouteHeld,
            ServiceGoalStatus Service,
            string DirectPassage, string PreviewResolution, bool GeometricRoutable,
            string Blocker, int BlockerId, int MinClearanceMm);

        internal sealed record PhysicalTravel(
            int[] MapPosition, bool SubMmOffset, string State, string Standby,
            bool Returning, bool RouteHeld, int Stalled, int AvoidId, int ReceiverId, int Slot,
            int NodeId, bool DepositActive, int AuthoritativeOre,
            bool ServicePhysicallyLegal, string ServiceReason,
            string DirectPassage, bool SupportsTravel, bool CommittedPathClear,
            string Blocker, int BlockerId, bool? BlockerDisclosedToSeat,
            int RequiredGapMm, int MinClearanceMm, int[][] CommittedPath);

        internal sealed record TravelWitness(
            string Status, bool Unknown, string Reason, int ReceiverId, string Face, int Slot,
            int[]? Goal, int Turns, int MinClearanceMm, int[][] Waypoints);

        internal sealed record TravelExplanation(
            TravelCursor Cursor, string BeforeStateHash, string AfterStateHash,
            ParticipantTravel Participant, PhysicalTravel Physical, TravelWitness Witness);

        private readonly struct ObstacleBody
        {
            internal readonly int Id, MapX, MapY, Heading;
            internal readonly Hull Kind;
            internal readonly double X, Y;
            internal readonly bool Disclosed;
            internal readonly RidgeSite Footprint;
            internal ObstacleBody(int id, Hull kind, double x, double y, int mapX, int mapY, int heading, bool disclosed, RidgeSite footprint)
            {
                Id = id; Kind = kind; X = x; Y = y; MapX = mapX; MapY = mapY;
                Heading = heading; Disclosed = disclosed; Footprint = footprint;
            }
        }

        private readonly struct SweepCheck
        {
            internal readonly bool Ok, Supports;
            internal readonly string Blocker;
            internal readonly int BlockerId, RequiredGap, MinClearance;
            internal readonly bool? Disclosed;
            internal SweepCheck(bool ok, bool supports, string blocker, int blockerId, bool? disclosed, int requiredGap, int minClearance)
            {
                Ok = ok; Supports = supports; Blocker = blocker; BlockerId = blockerId;
                Disclosed = disclosed; RequiredGap = requiredGap; MinClearance = minClearance;
            }
        }

        internal TravelExplanation ExplainTravel(
            int tick, int first, int applied, int last, int restoredTick, int actorId)
        {
            string beforeStateHash = Hash(SaveState());

            Unit? actor = actorId > 0 ? Find(actorId) : null;
            if (actor == null || actor.Health <= 0 || !RidgeConvoy.LandMobile(actor.Kind) || !IsParticipantSeat(actor.Seat))
                throw new ArgumentException("Select a live land-mobile participant actor at this replay cursor.", nameof(actorId));

            int seat = actor.Seat;
            DuelView view = View(seat);
            Contact me = new RuleQuery(view).Contact(actor.Id)
                ?? throw new InvalidOperationException("Owner view omitted its live mobile actor.");

            var participant = BuildParticipantTravel(view, me, out var disclosedObstacles, out var serviceCandidates);
            var physicalObstacles = BuildPhysicalObstacles(actor, seat, view);

            var rawOrdered = OrderedNorth(actor.Id);
            if (rawOrdered.Length == 0 && actor.Path != null && actor.Path.Count > 0)
                rawOrdered = actor.Path.ToArray();
            var committed = NormalizeTravelSteps(actor.X, actor.Y, rawOrdered);
            (int X, int Y) physGoal = committed.Length > 0 ? committed[^1]
                : (actor.Returning && layout.FreePlacement && actor.Receiver > 0 && (actor.DeliveryX != 0 || actor.DeliveryY != 0))
                    ? (actor.DeliveryX, actor.DeliveryY)
                    : (actor.TargetX, actor.TargetY);

            int physNode = actor.NodeId >= 0 ? actor.NodeId : actor.LoadNode;
            bool hasPhysNode = (uint)physNode < (uint)layout.DrySites;
            bool depositActive = hasPhysNode && layout.Active(Config, physNode);
            int authOre = hasPhysNode ? remaining[physNode] : -1;

            bool activeReady = AllActiveSeatsReady && Winner < 0 && InPlay(seat) &&
                actor.BuildTicks == 0 && actor.Speed > 0 && actor.Detail.Mode == FieldOp.None;
            int baseGap = Scale.Gap(actor.Kind, Hull.Worker);
            SweepCheck physSweep;
            if (!activeReady)
            {
                physSweep = new SweepCheck(false, false, "actor-or-seat-inactive", -1, true, baseGap, 0);
            }
            else if ((actor.MapX, actor.MapY) != physGoal && committed.Length == 0)
            {
                physSweep = new SweepCheck(false, CurrentPassages.SupportsTravel(actor.Kind, actor.X, actor.Y, actor.X, actor.Y, TravelHeading(actor)),
                    actor.RouteHeld ? "route-held" : "no-committed-path", -1, true, baseGap, 0);
            }
            else
            {
                physSweep = SweepPath(CurrentPassages, actor.Kind, actor.X, actor.Y, actor.MapX, actor.MapY,
                    TravelHeading(actor), committed, physicalObstacles, hideUndisclosedIds: false);
                if (physSweep.Ok && NeedsSafeTrip(actor, committed))
                {
                    physSweep = new SweepCheck(false, physSweep.Supports, "route-unsafe-or-unseen",
                        -1, true, physSweep.RequiredGap, physSweep.MinClearance);
                }
            }

            var (servicePhysLegal, servicePhysReason) = EvaluatePhysicalService(
                actor, physGoal, physNode, hasPhysNode, depositActive, authOre);

            string physPassage = CurrentPassages.CheckLandPassage(actor.Kind, actor.MapX, actor.MapY, physGoal.X, physGoal.Y).ToString();
            var physical = new PhysicalTravel(
                new[] { actor.MapX, actor.MapY }, actor.X != actor.MapX || actor.Y != actor.MapY,
                actor.State.ToString(), actor.Standby.ToString(), actor.Returning, actor.RouteHeld,
                actor.Stalled, actor.AvoidId, actor.Receiver, actor.Slot,
                physNode, depositActive, authOre, servicePhysLegal, servicePhysReason,
                physPassage, physSweep.Supports, physSweep.Ok,
                physSweep.Blocker, physSweep.BlockerId, physSweep.Disclosed,
                physSweep.RequiredGap, physSweep.MinClearance, ToWaypoints(committed));

            var witness = BuildTravelWitness(actor, activeReady, view, me, participant, physSweep,
                servicePhysLegal, physNode, hasPhysNode, depositActive, authOre,
                committed, physGoal, disclosedObstacles, physicalObstacles, serviceCandidates);

            string afterStateHash = Hash(SaveState());
            if (beforeStateHash != afterStateHash)
                throw new InvalidOperationException("Private travel inspection changed authoritative match state.");

            return new TravelExplanation(
                new TravelCursor(tick, first, applied, last, applied - first, restoredTick, Config.Digest),
                beforeStateHash, afterStateHash, participant, physical, witness);
        }

        private static ParticipantTravel BuildParticipantTravel(
            DuelView view, Contact me,
            out List<ObstacleBody> disclosedObstacles,
            out List<((int X, int Y) Point, int ReceiverId, string Face, int Slot)> serviceCandidates)
        {
            var query = new RuleQuery(view);
            RidgeMap map = query.Layout;
            disclosedObstacles = new List<ObstacleBody>();
            foreach (var c in query.Visible)
            {
                if (c.Id == me.Id || c.Health <= 0 || RidgeStats.Marine(c.Kind) || view.ReportedContact(c.Id) == null)
                    continue;
                int cHeading = RidgeConvoy.Large(c.Kind) ? RidgeConvoy.TravelHeading(c) : c.Heading;
                RidgeSite footprint = RidgeStats.Mobile(c.Kind) ? default : new RidgeSite(c);
                disclosedObstacles.Add(new ObstacleBody(c.Id, c.Kind, c.X, c.Y, c.X, c.Y, cHeading, true, footprint));
            }

            serviceCandidates = new List<((int X, int Y) Point, int ReceiverId, string Face, int Slot)>();
            int node = me.NodeId;
            var harvest = new RidgeHarvestFacts(view, node);
            bool hasDryNode = (uint)node < (uint)map.DrySites;
            bool knownSeam = hasDryNode && view.KnownSeam(node) && map.TrySite(node, out _);
            bool emptyWorker = CampusReport.EmptyWorker(me.Kind, me.Cargo, me.Scrap, me.AmmoPack);
            bool loadedWorker = me.Kind == Hull.Worker && (me.Cargo > 0 || me.Scrap > 0) && me.AmmoPack == 0;
            int openPickups = 0, openDeliveries = 0, matchedReceiver = -1;
            bool targetIsOpenPickup = false;

            if (me.Kind == Hull.Worker)
            {
                if (knownSeam)
                {
                    var frontage = SharedPickupFrontage(view, node);
                    for (int pass = 0; pass < 2; pass++)
                    for (int slot = 0; slot < RidgeLayout.SlotCount; slot++)
                    {
                        if ((pass == 0) != ((frontage.Preferred & (1u << slot)) != 0)) continue;
                        var pt = map.PickupAt(node, slot);
                        bool slotLegal = RidgeConvoy.Fits(map, Hull.Worker, pt.X, pt.Y) && !harvest.Taken(me, null, pt.X, pt.Y);
                        if (slotLegal && pt == (me.TargetX, me.TargetY)) targetIsOpenPickup = true;
                        if (!slotLegal || PointBlocked(map.Scale, Hull.Worker, pt.X, pt.Y, disclosedObstacles)) continue;
                        openPickups++;
                        if (emptyWorker) serviceCandidates.Add((pt, -1, "pickup", slot));
                    }
                }
                for (int i = 0; i < harvest.Count; i++)
                {
                    if (!harvest.Receiver(i, out RidgeSite rSite)) continue;
                    Contact? dep = query.Contact(rSite.Id);
                    if (!map.FreePlacement && (!knownSeam || dep == null)) continue;
                    int prior = openDeliveries;
                    var candidates = serviceCandidates;
                    var obstacles = disclosedObstacles;
                    void Offer((int X,int Y) door,string face,int lane)
                    {
                        bool doorLegal = RidgeConvoy.Fits(map, Hull.Worker, door.X, door.Y) &&
                            (!map.FreePlacement || map.Visible(door.X, door.Y, rSite.X, rSite.Y)) &&
                            !harvest.Taken(me, null, door.X, door.Y);
                        if (doorLegal && door == (me.TargetX, me.TargetY)) matchedReceiver = rSite.Id;
                        if (!doorLegal || PointBlocked(map.Scale, Hull.Worker, door.X, door.Y, obstacles)) return;
                        openDeliveries++;
                        if (loadedWorker) candidates.Add((door, rSite.Id, face, lane));
                    }
                    bool[] faces = map.FreePlacement ? new[] { true, false } : new[] { map.NorthFace(dep!.Pad, node) };
                    foreach (bool north in faces)
                    for (int lane = 0; lane < RidgeLayout.SlotCount; lane++)
                    {
                        var door = map.FreePlacement ? rSite.Delivery(lane, north) : map.DeliveryAt(dep!.Pad, lane, north);
                        Offer(door,north ? "N" : "S",lane);
                    }
                    // The planner can fall back to the side stands. A lane may
                    // since have reopened while the carrier kept its order.
                    if (map.FreePlacement)
                    {
                        bool fallback = prior == openDeliveries;
                        for (int side = 0; side < RidgeSite.Faces; side++)
                        {
                            var door = rSite.Approach(side);
                            if ((fallback || door == (me.TargetX,me.TargetY)) && rSite.ReceivingIndex(door)==side)
                                Offer(door,"side",side);
                        }
                    }
                }
            }

            ServiceGoalStatus service;
            if (emptyWorker && (me.State == Work.Gather || (me.RouteHeld && hasDryNode)))
            {
                string elig = hasDryNode ? RidgeStanding.WorkerGatherEligibility(view, me, node) : "No dry deposit selected.";
                bool legal = elig.Length == 0 && knownSeam && targetIsOpenPickup;
                string reason = elig.Length != 0 ? elig : !knownSeam ? "seam-undisclosed"
                    : !targetIsOpenPickup ? "pickup-stand-unavailable" : "legal-pickup-order";
                service = new ServiceGoalStatus("pickup", legal, reason, node, knownSeam,
                    hasDryNode ? harvest.Reading.Amount : -1, -1, openPickups, openDeliveries);
            }
            else if (loadedWorker && (me.State == Work.Return || me.RouteHeld))
            {
                bool closed = me.Scrap == 0 && harvest.Closed;
                bool legal = !closed && matchedReceiver > 0;
                string reason = closed ? "cold-shop" : legal ? "legal-delivery-order" : "delivery-stand-unavailable";
                service = new ServiceGoalStatus("delivery", legal, reason, node, knownSeam,
                    hasDryNode ? harvest.Reading.Amount : -1, matchedReceiver, openPickups, openDeliveries);
            }
            else
            {
                string kind = me.State == Work.Move ? "march" : "none";
                string reason = me.State == Work.Move ? "geometric-march-only" : "no-active-service-order";
                service = new ServiceGoalStatus(kind, false, reason, node, knownSeam,
                    hasDryNode ? harvest.Reading.Amount : -1, -1, openPickups, openDeliveries);
            }

            bool participantActive = view.InPlay(view.Seat) && view.Winner < 0 &&
                me.BuildTicks == 0 && me.Speed > 0 && me.Detail.Mode == FieldOp.None;
            var sweep = PlanDisclosedRoute(map, me, in harvest, participantActive, (me.TargetX, me.TargetY),
                disclosedObstacles, out string previewResolution, out _);

            int blockerId = sweep.BlockerId > 0 && view.ReportedContact(sweep.BlockerId) != null ? sweep.BlockerId : -1;
            string directPassage = map.CheckLandPassage(me.Kind, me.X, me.Y, me.TargetX, me.TargetY).ToString();
            return new ParticipantTravel(
                me.Seat, me.Id, me.Kind.ToString(), new[] { me.X, me.Y }, new[] { me.TargetX, me.TargetY },
                me.State.ToString(), me.Standby.ToString(), me.RouteHeld, service,
                directPassage, previewResolution, sweep.Ok,
                sweep.Blocker, blockerId, sweep.MinClearance);
        }

        private static SweepCheck PlanDisclosedRoute(
            RidgeMap map, Contact me, in RidgeHarvestFacts harvest, bool active,
            (int X, int Y) target, List<ObstacleBody> disclosedObstacles,
            out string previewResolution, out (int X, int Y)[] steps)
        {
            int heading = RidgeConvoy.TravelHeading(me);
            previewResolution = "Stationary";
            steps = Array.Empty<(int X, int Y)>();
            if ((me.X, me.Y) != target)
            {
                var leg = RidgeConvoy.PlanLeg(null, map, me.Kind, me.X, me.Y, target.X, target.Y,
                    TrafficBoxes(map.Scale, me.Kind, disclosedObstacles, me.X, me.Y, target.X, target.Y), heading);
                previewResolution = leg.Resolution.ToString();
                var stack = leg.AsStack();
                if (stack != null && stack.Count > 0)
                    steps = NormalizeTravelSteps(me.X, me.Y, stack.ToArray());
            }

            int baseGap = map.Scale.Gap(me.Kind, Hull.Worker);
            if (!active)
                return new SweepCheck(false, false, "actor-or-seat-inactive", -1, true, baseGap, 0);
            if ((me.X, me.Y) != target && steps.Length == 0)
            {
                return new SweepCheck(false, map.SupportsTravel(me.Kind, me.X, me.Y, me.X, me.Y, heading),
                    previewResolution == nameof(Battlefield.RouteResolution.Incomplete) ? "planner-incomplete" : "geometric-route-unestablished",
                    -1, true, baseGap, 0);
            }
            var sweep = SweepPath(map, me.Kind, me.X, me.Y, me.X, me.Y, heading, steps, disclosedObstacles, hideUndisclosedIds: true);
            if (sweep.Ok && steps.Length > 0 && me.Kind == Hull.Worker &&
                (me.Flags & OrderFlags.Direct) == 0 && FrontierCampus.Applies(me.X, me.Y, target.X, target.Y) &&
                !harvest.Safe(me.Speed, me.X, me.Y, ToStack(steps)))
            {
                return new SweepCheck(false, sweep.Supports, "frontier-unsafe", -1, true, sweep.RequiredGap, sweep.MinClearance);
            }
            return sweep;
        }

        private bool NeedsSafeTrip(Unit actor, (int X, int Y)[] steps) =>
            steps.Length > 0 && (actor.Duty != Duty.Off || (actor.Flags & OrderFlags.Cautious) != 0) &&
            !SafeTrip(actor, ToStack(steps));

        private List<ObstacleBody> BuildPhysicalObstacles(Unit actor, int seat, DuelView view)
        {
            var list = new List<ObstacleBody>(units.Count);
            for (int i = 0; i < units.Count; i++)
            {
                var u = units[i];
                if (u == actor || u.Health <= 0 || RidgeStats.Marine(u.Kind)) continue;
                bool seen = u.Seat == seat || view.ReportedContact(u.Id) != null;
                int uHeading = RidgeConvoy.Large(u.Kind) ? TravelHeading(u) : u.Heading;
                RidgeSite footprint = RidgeStats.Mobile(u.Kind) ? default : SiteOf(u);
                list.Add(new ObstacleBody(u.Id, u.Kind, u.X, u.Y, u.MapX, u.MapY, uHeading, seen, footprint));
            }
            return list;
        }

        private bool PickupSlotClaimed(Unit actor, int node, int slot, (int X, int Y) point)
        {
            for (int i = 0; i < units.Count; i++)
                if (BlocksPickupSlot(actor, units[i], node, slot, point)) return true;
            return false;
        }

        private bool PhysicalPickupStandLegal(
            Unit actor, int physNode, bool hasPhysNode, bool depositActive, int authOre,
            int slot, (int X, int Y) point, out string reason)
        {
            if (!hasPhysNode || !depositActive) { reason = "source-inactive"; return false; }
            if (authOre <= 0) { reason = "source-exhausted"; return false; }
            if (!SupplyKnown(actor.Seat, physNode, actor)) { reason = "source-ineligible"; return false; }
            if ((uint)slot >= RidgeLayout.SlotCount || CurrentPassages.PickupAt(physNode, slot) != point)
            { reason = "not-at-assigned-pickup-slot"; return false; }
            if (PickupSlotClaimed(actor, physNode, slot, point)) { reason = "pickup-reserved"; return false; }
            if (!DestinationFits(CurrentPassages, actor, point.X, point.Y)) { reason = "pickup-blocked"; return false; }
            reason = "legal-pickup-order";
            return true;
        }

        private bool PhysicalDeliveryStandLegal(
            Unit actor, Unit rec, int physNode, bool hasPhysNode, (int X, int Y) door, int? requiredSlot, out string reason)
        {
            if (actor.Scrap == 0 && ColdShop(actor.Seat)) { reason = "cold-shop"; return false; }
            if (!CanReceiveSeam(actor, rec) || (!layout.FreePlacement && !hasPhysNode))
            { reason = "receiver-ineligible"; return false; }
            StandAccess access;
            if (layout.FreePlacement) access = ReceivingStand(SiteOf(rec),door);
            else
            {
                access = StandAccess.Missing;
                bool north = layout.NorthFace(rec.Pad, physNode);
                for (int lane = 0; lane < RidgeLayout.SlotCount; lane++)
                {
                    if (requiredSlot.HasValue && lane != requiredSlot.Value) continue;
                    if (layout.DeliveryAt(rec.Pad,lane,north) != door) continue;
                    access = DestinationFits(CurrentPassages,actor,door.X,door.Y) ? StandAccess.Open : StandAccess.Blocked;
                    break;
                }
            }
            if (access==StandAccess.Missing) { reason = "not-at-delivery-stand"; return false; }
            if (access!=StandAccess.Open) { reason = "receiver-stand-blocked"; return false; }
            if (AssignedScan(actor, door.X, door.Y, null, default)) { reason = "delivery-reserved"; return false; }
            reason = "legal-delivery-order";
            return true;
        }

        private (bool Legal, string Reason) EvaluatePhysicalService(
            Unit actor, (int X, int Y) goal, int physNode, bool hasPhysNode, bool depositActive, int authOre)
        {
            if (!actor.Returning && (actor.State == Work.Gather || (actor.RouteHeld && actor.NodeId >= 0)) &&
                CampusReport.EmptyWorker(actor.Kind, actor.Cargo, actor.Scrap, actor.AmmoPack))
            {
                bool ok = PhysicalPickupStandLegal(actor, physNode, hasPhysNode, depositActive, authOre,
                    actor.Slot, goal, out string reason);
                return (ok, reason);
            }
            if (actor.Kind == Hull.Worker && (actor.Returning || actor.State == Work.Return) &&
                (actor.Cargo > 0 || actor.Scrap > 0))
            {
                if (Find(actor.Receiver) is not Unit rec) return (false, "receiver-ineligible");
                bool ok = PhysicalDeliveryStandLegal(actor, rec, physNode, hasPhysNode, goal,
                    layout.FreePlacement ? (int?)null : actor.Slot, out string reason);
                return (ok, reason);
            }
            return (false, actor.State == Work.Move ? "geometric-march-only" : "no-active-service-order");
        }

        private static SweepCheck SweepPath(
            RidgeMap map, Hull moverKind, double sx, double sy, int startMapX, int startMapY,
            int heading, (int X, int Y)[] steps,
            List<ObstacleBody> obstacles, bool hideUndisclosedIds)
        {
            int wall = map.Scale.Wall(moverKind);
            int govGap = map.Scale.Gap(moverKind, Hull.Worker), minClear = int.MaxValue;
            bool supports = map.SupportsTravel(moverKind, sx, sy, sx, sy, heading);
            double ax = sx, ay = sy;
            int count = Math.Max(1, steps.Length);
            for (int s = 0; s < count; s++)
            {
                int bx = steps.Length == 0 ? startMapX : steps[s].X;
                int by = steps.Length == 0 ? startMapY : steps[s].Y;
                bool lastStep = s == count - 1;
                int segHeading = steps.Length <= 1 ? heading : -1;
                supports &= map.SupportsTravel(moverKind, ax, ay, bx, by, segHeading);

                if (!RidgeConvoy.Fits(map, moverKind, bx, by) ||
                    (steps.Length > 0 && !RidgeConvoy.Clear(map, moverKind, ax, ay, bx, by, steps.Length == 1 ? heading : -1)))
                {
                    for (int i = 0; i < obstacles.Count; i++)
                    {
                        var obs = obstacles[i];
                        if (RidgeStats.Mobile(obs.Kind)) continue;
                        if (obs.Footprint.Blocks((int)Math.Round(ax), (int)Math.Round(ay), wall) ||
                            obs.Footprint.Blocks(bx, by, wall) ||
                            obs.Footprint.IntersectsPath(ax, ay, bx, by, wall, wall, false))
                        {
                            int id = hideUndisclosedIds && !obs.Disclosed ? -1 : obs.Id;
                            return new SweepCheck(false, supports, "structure-footprint", id, obs.Disclosed, govGap, 0);
                        }
                    }
                    return new SweepCheck(false, supports, !supports ? "terrain-grade" : "terrain-or-wall", -1, null, govGap, 0);
                }

                for (int i = 0; i < obstacles.Count; i++)
                {
                    var obs = obstacles[i];
                    if (!RidgeStats.Mobile(obs.Kind)) continue;
                    int gap = map.Scale.Gap(moverKind, obs.Kind);
                    double dSq = RidgeFleet.SegmentDistanceSquared(obs.X, obs.Y, ax, ay, bx, by);
                    if (lastStep)
                        dSq = Math.Min(dSq, ((double)bx - obs.MapX) * (bx - obs.MapX) + ((double)by - obs.MapY) * (by - obs.MapY));
                    int dMm = (int)Math.Floor(Math.Sqrt(dSq));
                    if (dMm - gap < minClear - govGap) { minClear = dMm; govGap = gap; }
                    if (dSq < (double)gap * gap &&
                        !(s == 0 && RidgeConvoy.AlignedTrafficClear(
                            map.Scale, moverKind, sx, sy, bx, by, heading,
                            obs.Kind, obs.X, obs.Y, obs.X, obs.Y, obs.Heading)))
                    {
                        int id = hideUndisclosedIds && !obs.Disclosed ? -1 : obs.Id;
                        return new SweepCheck(false, supports, "occupied-hull-gap", id, obs.Disclosed, gap, dMm);
                    }
                }
                ax = bx; ay = by;
            }
            return new SweepCheck(true, supports, "none", -1, null, govGap, minClear == int.MaxValue ? govGap : minClear);
        }

        private TravelWitness BuildTravelWitness(
            Unit actor, bool activeReady, DuelView view, Contact me,
            ParticipantTravel participant, SweepCheck physSweep, bool servicePhysLegal,
            int physNode, bool hasPhysNode, bool depositActive, int authOre,
            (int X, int Y)[] committed, (int X, int Y) physGoal,
            List<ObstacleBody> disclosedObstacles, List<ObstacleBody> physicalObstacles,
            List<((int X, int Y) Point, int ReceiverId, string Face, int Slot)> serviceCandidates)
        {
            const int WitnessBudget = 6, MaxWitnessTurns = 8;
            bool isServiceOrder = participant.Service.Kind == "pickup" || participant.Service.Kind == "delivery";
            if (physSweep.Ok && (!isServiceOrder || servicePhysLegal))
            {
                bool stationaryService = isServiceOrder && committed.Length == 0 && (actor.MapX, actor.MapY) == physGoal;
                return new TravelWitness(
                    stationaryService ? "at-stand" : "current-route",
                    false,
                    stationaryService ? "serviceable-at-position" : "committed-route-clear",
                    actor.Receiver, "", actor.Slot, new[] { physGoal.X, physGoal.Y },
                    Math.Max(0, committed.Length - 1), physSweep.MinClearance, ToWaypoints(committed));
            }
            if (!activeReady)
            {
                return new TravelWitness("unknown", true, "actor-or-seat-inactive",
                    -1, "", -1, null, 0, 0, Array.Empty<int[]>());
            }

            var orderedCandidates = new List<((int X, int Y) Point, int ReceiverId, string Face, int Slot)>(serviceCandidates);
            if (!isServiceOrder && !orderedCandidates.Any(c => c.Point == (me.TargetX, me.TargetY)))
                orderedCandidates.Add(((me.TargetX, me.TargetY), -1, "march", -1));
            orderedCandidates.Sort((a, b) =>
                RidgeSpan(me.X, me.Y, a.Point.X, a.Point.Y).CompareTo(RidgeSpan(me.X, me.Y, b.Point.X, b.Point.Y)));

            RidgeMap viewMap = view.Layout;
            var harvest = new RidgeHarvestFacts(view, me.NodeId);
            bool undisclosedBlocked = !physSweep.Ok && physSweep.Disclosed == false;

            int checkedCount = 0;
            foreach (var cand in orderedCandidates)
            {
                bool atCurrentStand = cand.Point == (me.X, me.Y);
                if (atCurrentStand && (!isServiceOrder || (actor.MapX, actor.MapY) != cand.Point)) continue;
                if (checkedCount++ >= WitnessBudget) break;

                var viewCand = PlanDisclosedRoute(viewMap, me, in harvest, true, cand.Point,
                    disclosedObstacles, out _, out var candSteps);
                if (!viewCand.Ok || (!atCurrentStand && (candSteps.Length == 0 || candSteps.Length > MaxWitnessTurns + 1)))
                    continue;

                if (cand.Face == "pickup" &&
                    !PhysicalPickupStandLegal(actor, physNode, hasPhysNode, depositActive, authOre,
                        cand.Slot, cand.Point, out string pReason))
                {
                    if (pReason is "source-inactive" or "source-exhausted" or "pickup-blocked")
                        undisclosedBlocked = true;
                    continue;
                }
                if (cand.ReceiverId > 0)
                {
                    if (Find(cand.ReceiverId) is not Unit rec)
                    {
                        undisclosedBlocked = true;
                        continue;
                    }
                    if (!PhysicalDeliveryStandLegal(actor, rec, physNode, hasPhysNode, cand.Point, null, out string dReason))
                    {
                        if (dReason == "receiver-stand-blocked") undisclosedBlocked = true;
                        continue;
                    }
                }

                var physCand = SweepPath(CurrentPassages, actor.Kind, actor.X, actor.Y, actor.MapX, actor.MapY,
                    TravelHeading(actor), candSteps, physicalObstacles, hideUndisclosedIds: false);
                if (!physCand.Ok)
                {
                    if (physCand.Disclosed != true) undisclosedBlocked = true;
                    continue;
                }
                if (!atCurrentStand && NeedsSafeTrip(actor, candSteps)) continue;

                return new TravelWitness(
                    atCurrentStand ? "at-stand" : "established",
                    false,
                    atCurrentStand ? "serviceable-at-position" : "verified-alternative",
                    cand.ReceiverId, cand.Face, cand.Slot, new[] { cand.Point.X, cand.Point.Y },
                    atCurrentStand ? 0 : candSteps.Length - 1,
                    physCand.MinClearance,
                    atCurrentStand ? Array.Empty<int[]>() : ToWaypoints(candSteps));
            }

            return new TravelWitness("unknown", true,
                undisclosedBlocked ? "undisclosed-physical-blocker" : "bounded-search-unestablished",
                -1, "", -1, null, 0, 0, Array.Empty<int[]>());
        }

        internal static void AppendTrafficBox(
            RidgeScaleSnapshot scale, Hull moverKind, Hull obsKind, int obsX, int obsY,
            double sx, double sy, int gx, int gy, List<(int L, int T, int R, int B)> boxes)
        {
            static bool Inside((int L, int T, int R, int B) b, double x, double y) =>
                x >= b.L && x <= b.R && y >= b.T && y <= b.B;
            int r = scale.Gap(moverKind, obsKind) + 2;
            var full = (obsX - r, obsY - r, obsX + r, obsY + r);
            if (!Inside(full, sx, sy) && !Inside(full, gx, gy)) { boxes.Add(full); return; }
            int inner = Math.Max(1, (int)(r * 0.7));
            var h = (obsX - r, obsY - inner, obsX + r, obsY + inner);
            var v = (obsX - inner, obsY - r, obsX + inner, obsY + r);
            if (!Inside(h, sx, sy) && !Inside(h, gx, gy)) boxes.Add(h);
            if (!Inside(v, sx, sy) && !Inside(v, gx, gy)) boxes.Add(v);
        }

        private static List<(int L, int T, int R, int B)> TrafficBoxes(
            RidgeScaleSnapshot scale, Hull moverKind, List<ObstacleBody> obstacles,
            double sx, double sy, int gx, int gy)
        {
            var boxes = new List<(int L, int T, int R, int B)>();
            for (int i = 0; i < obstacles.Count; i++)
            {
                var obs = obstacles[i];
                if (RidgeStats.Mobile(obs.Kind))
                    AppendTrafficBox(scale, moverKind, obs.Kind, obs.MapX, obs.MapY, sx, sy, gx, gy, boxes);
            }
            return boxes;
        }

        private static bool PointBlocked(RidgeScaleSnapshot scale, Hull moverKind, int x, int y, List<ObstacleBody> obstacles)
        {
            for (int i = 0; i < obstacles.Count; i++)
            {
                var obs = obstacles[i];
                if (RidgeStats.Mobile(obs.Kind)
                    ? TargetOverlap(moverKind, x, y, obs.Kind, obs.MapX, obs.MapY, scale)
                    : RidgeConvoy.Blocks(obs.Footprint, moverKind, x, y))
                    return true;
            }
            return false;
        }

        private static Stack<(int X, int Y)> ToStack((int X, int Y)[] steps)
        {
            var stack = new Stack<(int X, int Y)>(steps.Length);
            for (int i = steps.Length - 1; i >= 0; i--) stack.Push(steps[i]);
            return stack;
        }

        private static (int X, int Y)[] NormalizeTravelSteps(double sx, double sy, (int X, int Y)[] raw)
        {
            if (raw.Length == 0) return Array.Empty<(int X, int Y)>();
            var list = new List<(int X, int Y)>(raw.Length);
            double cx = sx, cy = sy;
            for (int i = 0; i < raw.Length; i++)
            {
                var pt = raw[i];
                if (i < raw.Length - 1 && (pt.X - cx) * (pt.X - cx) + (pt.Y - cy) * (pt.Y - cy) <= 1.0) continue;
                if (list.Count == 0 || list[^1] != pt) { list.Add(pt); cx = pt.X; cy = pt.Y; }
            }
            return list.Count == 1 && (list[0].X - sx) * (list[0].X - sx) + (list[0].Y - sy) * (list[0].Y - sy) <= 1.0
                ? Array.Empty<(int X, int Y)>() : list.ToArray();
        }

        private static int[][] ToWaypoints((int X, int Y)[] steps) =>
            steps.Length == 0 ? Array.Empty<int[]>() : Array.ConvertAll(steps, p => new[] { p.X, p.Y });
    }
}
