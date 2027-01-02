#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace Crossing
{
    public static partial class DuelChecks
    {
        private const string RidgeAdminTicket = "ESTUARY.DuelChecks.RidgeAdminV2";

        internal static void RidgeAdminV2()
        {
            RoleBindings();
            RidgeFiles();
            RidgeOuterEdits();
            BuildingLimits();
            EstuarySettings();
            RidgePaidWork();
            RidgeActiveTimers();
            RidgeDepotTimer();
            Console.WriteLine("PASS Ridge extraction, carried yield and active construction across live edits");
            RidgeLastLoads();
            RidgeSightAndFire();
            Scenario.Probe(RidgeDeckSightAndFire);
            RidgeHiddenShot();
        }

        private static void RidgeFiles()
        {
            var draft = RidgeConfig.Standard.ToArray();
            for (int i = 0; i < draft.Length; i++)
            {
                var field = RidgeConfig.Setting(i);
                draft[i] = field.Initial == field.Max ? field.Min : field.Max;
                if (field.Step > 1)
                    Require(!RidgeConfig.Standard.TrySet(i, field.Min + 1, out _),
                        $"Off-step value accepted for {field.Key}");
            }
            Require(RidgeConfig.TryCreate(draft, out var custom), "Alternate Ridge settings");
            string text = custom.ExportText();
            Require(RidgeConfig.TryImportText(text, out var parsed, out var error) &&
                parsed.ToArray().SequenceEqual(draft) && parsed.Hash == custom.Hash &&
                RidgeConfig.TryParse(parsed.Encode(), out var decoded) && decoded.Equals(custom),
                $"Named and canonical Ridge formats disagree ({error})");
            int[] maxima = Enumerable.Range(0, draft.Length).Select(i => RidgeConfig.Setting(i).Max).ToArray();
            Require(RidgeConfig.TryCreate(maxima, out var max) &&
                RidgeConfig.TryImportText(max.ExportText(), out var maxNamed, out error) &&
                RidgeConfig.TryParse(max.Encode(), out var maxCanonical) &&
                maxNamed.ToArray().SequenceEqual(maxima) && maxCanonical.Equals(maxNamed),
                $"Maximum Ridge settings failed to round-trip ({error})");
            string windows = max.ExportText().Replace("\r\n", "\n").Replace("\n", "\r\n");
            Require(System.Text.Encoding.UTF8.GetByteCount(windows) + 3 <= RidgeConfig.MaxTextLength &&
                RidgeConfig.TryImportText(windows, out var full, out _) && full.Equals(max),
                "Largest editable preset with CRLF and UTF-8 signature exceeds the file budget");
            // Values inside every narrower range must still serialize as current.
            // A complete prior-width file must fail by identity even if every field fits.
            string version = $"version={RidgeConfig.Version}";
            var fields = Enumerable.Range(0, RidgeConfig.Count).Select(RidgeConfig.Setting).ToArray();
            int[] minima = fields.Select(f => f.Min).ToArray();
            string values = string.Join(",", minima);
            string lines = string.Join("\n", fields.Reverse().Select(f => $"{f.Key}={f.Min}"));
            string compact = $"{RidgeConfig.Version},{values}";
            string named = lines + "\n" + version;
            Require(RidgeConfig.TryParse(compact, out var narrow) && narrow.Encode() == compact &&
                RidgeConfig.TryImportText(named, out var unordered, out error) && unordered.Equals(narrow) &&
                unordered.ToArray().SequenceEqual(minima) && unordered.Name == "Custom" &&
                unordered.ExportText().Split('\n').Any(line => line.Trim() == version),
                $"Narrow or reordered rules lost the current schema ({error})");
            string retired = named.Replace(version, $"version={RidgeConfig.Version-1}");
            foreach (int unsupported in Enumerable.Range(0, RidgeConfig.Version).Append(RidgeConfig.Version+1))
                Require(!RidgeConfig.TryParse($"{unsupported},{values}", out _) &&
                    !RidgeConfig.TryImportText(named.Replace(version, $"version={unsupported}"), out _, out error) &&
                    error.Length != 0, $"Unsupported rules version {unsupported} accepted");
            string shortValues = string.Join(",", minima.Take(GridField("shotRevealTicks")));
            foreach (var invalid in new[] { compact.Substring(0, compact.LastIndexOf(',')), compact + ",1",
                $"{RidgeConfig.Version-1},{shortValues}", $"{RidgeConfig.Version},{shortValues}",
                "0" + compact, "1,300,20,100,100,100,100,100,100,100,100",
                $"{RidgeConfig.Version-2}," + string.Join(",", minima.SkipLast(1)) })
                Require(!RidgeConfig.TryParse(invalid, out _), "Invalid compact preset accepted");
            static string WithoutRule(string file, string rule) =>
                string.Join("\n", file.Split('\n').Where(line => line.Split('=')[0].Trim() != rule));
            string key = RidgeConfig.Setting(10).Key;
            string missing = WithoutRule(text, key);
            string noOuterLimit = WithoutRule(text, "outerLimit");
            Require(noOuterLimit != text &&
                RidgeConfig.TryImportText(noOuterLimit + $"\nouterLimit={RidgeConfig.InitialFieldPermits}",
                    out var defaultPermits, out error) && defaultPermits.OuterLimit == RidgeConfig.InitialFieldPermits,
                $"A valid replacement for outerLimit failed to load ({error})");
            foreach (var (caseName, invalid) in new[]
            {
                ($"missing {key}", missing),
                ("unknown key", text + "\nunknown=1"),
                ($"repeated {key}", text + $"\n{key}=1"),
                ($"out-of-range {key}", missing + $"\n{key}=2"),
                ($"overflowing {key}", missing + $"\n{key}=2147483648"),
                ("missing version", lines),
                ("repeated version", named + "\n" + version),
                ("unsupported version", text.Replace(version, $"version={RidgeConfig.Version + 1}")),
                ("missing outerLimit", noOuterLimit),
                ("outerLimit below minimum", noOuterLimit + "\nouterLimit=0"),
                ("outerLimit above maximum", noOuterLimit + $"\nouterLimit={RidgeCapacity.Outer + 1}"),
                ("missing reactionTicks", WithoutRule(named, "reactionTicks")),
                ("repeated attackStrength", text + "\nattackStrength=6")
            })
            {
                Require(invalid != text && invalid != named, $"Fixture did not change the rules for {caseName}");
                Require(!RidgeConfig.TryImportText(invalid, out _, out error) && error.Length > 0,
                    $"Malformed Ridge settings ({caseName}) were accepted or lacked an explanation");
            }

            // A personal draft, the chosen default and named history have separate lifetimes.
            var root = Directory.CreateTempSubdirectory("RidgeAdminChecks-");
            try
            {
                string path = Path.Combine(root.FullName, "host");
                var local = new RidgePresets(path);
                var other = new RidgePresets(Path.Combine(root.FullName, "guest"));
                Require(local.TryBoot(out var boot, out error) && boot.Equals(RidgeConfig.Standard) &&
                    local.TryReadEditable(out var template, out error) && template.Equals(boot),
                    $"First use failed ({error})");
                // An unsupported schema must fail in each file reader, including
                // an otherwise valid numbered revision. Do not rewrite user data.
                string chosen = Path.Combine(path, "default.txt");
                string snapshot = Path.Combine(path, "00000001.txt");
                string body = "# Local revision 00000001\n# Name Prior\n" + retired;
                string checksum = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(body)));
                string original = $"# SHA256 {checksum}\n" + body;
                File.WriteAllText(local.EditablePath, retired);
                File.WriteAllText(chosen, retired);
                File.WriteAllText(snapshot, original);
                Require(!local.TryReadEditable(out _, out error) && error.Length > 0 &&
                    !local.TryBoot(out _, out error) && error.Length > 0 &&
                    !local.TryRead(1, out _, out _, out _, out error) && error.Contains("version") &&
                    File.ReadAllText(local.EditablePath) == retired && File.ReadAllText(chosen) == retired &&
                    File.ReadAllText(snapshot) == original, "Unsupported personal rules loaded or modified");
                File.WriteAllText(local.EditablePath, text);
                Require(local.TryReadEditable(out var read, out error) && read.Equals(custom),
                    $"Edited settings failed to load ({error})");
                Require(!local.TrySave("../invalid", read, out _, out _) &&
                    local.TrySave("Trial", read, out int first, out error) && first == 2 &&
                    local.TrySave("Trial", boot, out int second, out error) && second == 3 &&
                    local.TrySetDefault(read, out error), $"Named rules save failed ({error})");
                var reopened = new RidgePresets(path);
                static bool SameCrossings(RidgeMap a,RidgeMap b) =>
                    a.PublicCount==b.PublicCount && a.Spans.ToArray().SequenceEqual(b.Spans.ToArray()) &&
                    a.TidalSpans.ToArray().SequenceEqual(b.TidalSpans.ToArray());
                var large=RidgeMap.Generate(0,false,4);
                var small=RidgeMap.Generate(615,true,3).WithCapacity(4);
                Require((large.Width,large.Height)==RidgeMap.SurveyDimensions(false) &&
                    (small.Width,small.Height)==RidgeMap.SurveyDimensions(true) &&
                    large.Width>small.Width && !SameCrossings(large,small) && large.Code!=small.Code &&
                    local.TrySaveBoard("Large",large,custom,out int l,out _) && l==1 &&
                    local.TrySaveBoard("Small",small,null,out int s,out _) && s==2 &&
                    reopened.TryOpenBoard(1,boot,out int total,out var same,out _) && total==2 &&
                    reopened.TryOpenBoard(0,boot,out _,out var nextBoard,out _) &&
                    same.Title=="Large" && same.Slot==1 && same.HasDeposits &&
                    same.Setup.CoastAlloy==custom.CoastAlloy && same.Setup.CoverCount==large.CoverCount &&
                    nextBoard.Title=="Small" && nextBoard.Slot==2 && !nextBoard.HasDeposits &&
                    nextBoard.Setup.CoastAlloy==boot.CoastAlloy && nextBoard.Setup.CoverCount==small.CoverCount &&
                    same.Map.Blueprint()==large.Blueprint() && nextBoard.Map.Blueprint()==small.Blueprint() &&
                    SameCrossings(same.Map,large) && same.Map.Code==large.Code &&
                    SameCrossings(nextBoard.Map,small) && nextBoard.Map.Code==small.Code &&
                    !other.TryOpenBoard(1,boot,out _,out _,out _),"Named board identity, settings or profile isolation");
                var content=large.Blueprint().Split(',');
                string previousBoard = (RidgeMap.Version-1) + "," + string.Join(",", content.Skip(1));
                // An extra scalar and a missing stamp can leave the column count unchanged.
                string untagged = string.Join(",", content[..^1]);
                string extra = string.Join(",", content[..^2]) + ",0," + content[^2];
                // Mismatched full identity with the same short high/low fold.
                string changed = untagged + "," + (large.SurveyStamp ^ 0x0000000100000001UL).ToString("X16");
                Require(content.Length == RidgeMap.Fields + 2 && content[^1] == large.SurveyStamp.ToString("X16") &&
                    !RidgeMap.TryBlueprint(previousBoard,out _) && !RidgeMap.TryBlueprint(untagged,out _) &&
                    !RidgeMap.TryBlueprint(extra,out _) && !RidgeMap.TryBlueprint(changed,out _),
                    "Retired board version, shifted fields or changed survey identity accepted");
                var approvals=new System.Collections.Generic.HashSet<int>();
                for(int count=RidgeCapacity.PairedSeats;count<=RidgeMap.MaxHomelands;count++)
                {
                    RidgeMap rated;
                    try { rated=large.WithCapacity(count); }
                    catch(ArgumentException ex) when (count>large.Capacity && RidgeMap.IsUnavailable(ex))
                    {
                        // A request can exceed the viable land on this survey.
                        Console.WriteLine($"Unavailable on {large.Code}: {count} independent homelands");
                        continue;
                    }
                    Require(RidgeMap.TryBlueprint(rated.Blueprint(),out var checkedBoard) && checkedBoard.Capacity==count &&
                        checkedBoard.SurveyStamp==rated.SurveyStamp && !checkedBoard.AutomaticDistricts &&
                        checkedBoard.Homelands.SequenceEqual(rated.Homelands) &&
                        checkedBoard.Homelands.ToArray().Distinct().Count()==count &&
                        approvals.Add(checkedBoard.Agreement(RidgeConfig.Standard)), "capacity agreement");
                    var pairs=new System.Collections.Generic.HashSet<(int,int)>();
                    for(int draw=0;draw<checkedBoard.PairedDrawCount;draw++)
                    {
                        var pair=checkedBoard.PairedHomes(draw);
                        Require(pair.First!=pair.Second && checkedBoard.AcceptsHome(pair.First) &&
                            checkedBoard.AcceptsHome(pair.Second) && pairs.Add(pair),"invalid or duplicate private draw");
                    }
                    Require(pairs.Count==count*(count-1),"missing ordered homeland pair");
                    try { checkedBoard.PairedHomes(pairs.Count); throw new Exception("Unissued draw accepted"); }
                    catch(ArgumentOutOfRangeException ex) when (ex.ParamName=="draw") { }
                    Duel Open(RidgeMap board) => Scenario.Open(Arena.Ridge,Side.FarShore,Side.Custodians,
                        RidgeConfig.Standard,false,board,board.PairedDrawCount-1);
                    Duel game;
                    var occupiedSurvey=checkedBoard;
                    try { game=Open(occupiedSurvey); }
                    catch(RidgeDeployment.Unavailable rejection) when(rejection.Result==RidgeDeployment.SearchResult.Impossible)
                    {
                        // An authored district count describes public candidates. The
                        // standard rules still require a jointly viable occupied pair.
                        // Keep the public checks on the first map and require the
                        // occupied control at the same count on the saved compact map.
                        var compactDistricts=small.WithCapacity(count);
                        Require(RidgeMap.TryBlueprint(compactDistricts.Blueprint(),out occupiedSurvey) &&
                            occupiedSurvey.SameSurvey(compactDistricts) && !occupiedSurvey.AutomaticDistricts &&
                            occupiedSurvey.Capacity==count &&
                            occupiedSurvey.PairedDrawCount==pairs.Count,
                            $"No equivalent authored compact control for {count} districts");
                        Console.WriteLine($"{checkedBoard.Code} with {count} districts refused occupied admission. " +
                            $"Checking {occupiedSurvey.Code} at the same district count with standard rules.");
                        game=Open(occupiedSurvey);
                    }
                    var deployment=game.Deployment!;
                    var assigned=occupiedSurvey.PairedHomes(deployment.AssignedDraw);
                    Require(deployment.RequestedDraw==pairs.Count-1 &&
                        deployment.Map.SameSurvey(occupiedSurvey) && game.Config.Equals(RidgeConfig.Standard) &&
                        !game.AllActiveSeatsReady && assigned.First!=assigned.Second,
                        $"Wrong pre-commit deployment on {occupiedSurvey.Code} with {count} districts");
                    for(int seat=0;seat<RidgeCapacity.PairedSeats;seat++)
                    {
                        var start=game.View(seat);
                        Require(start.Units.Count(u=>u.Kind==Hull.Base && u.Seat==seat)==1 &&
                            occupiedSurvey.AcceptsHome(start.HomePad) &&
                            start.HomePad==(seat==0 ? assigned.First : assigned.Second) &&
                            start.HomeFor(seat)==start.HomePad && start.Units.All(u=>u.Seat==seat) &&
                            start.HomeFor(1-start.Seat)<0,
                            $"Vacant start or hidden deployment on {occupiedSurvey.Code}, {count} districts, seat {seat}");
                    }
                }
                Console.WriteLine("PASS paired participants at every supported starting capacity, distinct reservations, unused starts, private draws, agreement, prior version refused");
                foreach(int n in new[]{0,1,2,RidgeMap.LandFields,RidgeMap.LandFields+1,RidgeMap.Fields})
                {
                    string[] invalid=(string[])content.Clone();
                    invalid[n]=n==1?"1":"99999";
                    Require(!RidgeMap.TryBlueprint(string.Join(",",invalid),out _),"invalid board accepted");
                }
                Require(!RidgeMap.TryBlueprint($"{RidgeMap.Version},{RidgeMap.MaxHomelands+1},"+string.Join(",",content.Skip(2)),out _) && !RidgeMap.TryBlueprint(large.Blueprint()+",0",out _) &&
                    !RidgeMap.TryBlueprint($"{RidgeMap.Version},{RidgeCapacity.PairedSeats}",out _) &&
                    !large.Resite(RidgeMap.MaxStation+RidgeMap.StationStep,RidgeMap.Breaks,false,out _) &&
                    !large.Resite(0,RidgeMap.Breaks+1,false,out _),"unbounded station or invalid geometry");
                File.AppendAllText(Path.Combine(path,"Boards","00000002.txt"),"bad");
                Require(!reopened.TryOpenBoard(2,boot,out _,out _,out _) &&
                    reopened.TryOpenBoard(1,boot,out _,out var preserved,out _) && preserved.Map.SameSurvey(large),
                    "damaged board accepted or earlier copy lost");
                Console.WriteLine($"PASS saved boards {large.Code} {large.Width}m and {small.Code} {small.Width}m. Reopened geometry, duplicate slot isolation, invalid capacity and malformed board rejection.");
                Require(reopened.TryBoot(out var selected, out error) && selected.Equals(custom) &&
                    other.TryBoot(out var untouched, out error) && untouched.Equals(boot) &&
                    reopened.TryRead(2, out int last, out var title, out var firstCopy, out error) &&
                    last == 3 && title == "Trial" && firstCopy.Equals(custom) &&
                    reopened.TryRead(0, out _, out _, out var latest, out error) && latest.Equals(boot),
                    $"History lost or defaults crossed profiles ({error})");
                var running = DeployedMatch(selected);
                Require(reopened.TryResetDefault(out error) && reopened.TryBoot(out var reset, out error) &&
                    reset.Equals(boot) && File.ReadAllText(reopened.EditablePath) == text &&
                    File.ReadAllText(snapshot) == original &&
                    running.View(0).Config.Equals(custom), $"Reset changed draft or active rules ({error})");
                File.WriteAllText(reopened.EditablePath, "#" + new string('a', RidgeConfig.MaxTextLength) + "\n" + text);
                File.AppendAllText(Path.Combine(path, "00000002.txt"), "\n# checksum changed");
                File.WriteAllText(Path.Combine(path, "default.txt"), missing);
                Require(!reopened.TryReadEditable(out _, out _) &&
                    !reopened.TryBoot(out _, out _) &&
                    !reopened.TryRead(2, out _, out _, out _, out _) &&
                    reopened.TryRead(3, out _, out _, out var intact, out _) && intact.Equals(boot),
                    "Oversize draft or damaged revision was silently accepted or damaged a later revision");
            }
            finally { root.Delete(recursive: true); }
            Console.WriteLine($"PASS Ridge {draft.Length} fields, extrema, current-only schema validation, private defaults and history");
        }

        private static void RidgeOuterEdits()
        {
            int index = GridField("outerLimit");
            var field = RidgeConfig.Setting(index);
            int openingLimit = RidgeConfig.InitialFieldPermits;
            Require(index == 183 && field.Group == "Crossings" && field.Live && field.Min == 1 &&
                field.Max == RidgeCapacity.Outer && field.Step == 1 &&
                field.Initial == openingLimit && RidgeConfig.Standard.OuterLimit == openingLimit,
                "Field construction limit must span the supported order range and preserve the opening allowance");
            var lower = new Directive(Maneuver.Tune, index, 1, 0);
            var map = RidgeMap.Generate(68231);
            Duel Start(bool local)
            {
                var game = Scenario.Open(Arena.Ridge, Side.FarShore, Side.Custodians, RidgeConfig.Standard, local, map);
                Require(game.Apply(0, Ready) && game.Apply(1, Ready), "Outer bridge setup");
                game.Step();
                return game;
            }
            var solo = Start(true);
            var pvp = Start(false);
            Require(!pvp.Apply(0, lower) && !pvp.Apply(1, lower) && !solo.Apply(1, lower) &&
                !solo.Apply(0, new Directive(Maneuver.Tune, index, 0, 0)) &&
                !solo.Apply(0, new Directive(Maneuver.Tune, index, field.Max + 1, 0)) &&
                solo.ConfigRevision == 0, "Unauthorized or invalid bridge limit");
            Adjust(solo, index, 1);
            Require(solo.View(0).Config.OuterLimit == 1 &&
                !solo.Apply(0, new Directive(Maneuver.Tune, index, field.Max, 0)), "Stale bridge limit revision");
            Order(solo, 0, Maneuver.Pause, 1);
            int tick = solo.Tick;
            Adjust(solo, index, field.Max);
            Require(solo.View(0).Config.OuterLimit == RidgeCapacity.Outer, "Last legal bridge allowance denied");
            Adjust(solo, index, openingLimit);
            Require(solo.Tick == tick && solo.ConfigRevision == 3 && solo.View(0).Config.Equals(RidgeConfig.Standard) &&
                pvp.ConfigRevision == 0 && pvp.View(1).Config.OuterLimit == openingLimit, "Bridge limit reset or isolation");
            Scenario.ObserveOutcome("RidgeOuterEdits/paired-vs-local", new {
                SoloRevision=solo.ConfigRevision, PairedRevision=pvp.ConfigRevision, solo.Tick,
                SoloLimit=solo.Config.OuterLimit, PairedLimit=pvp.Config.OuterLimit
            }, RidgeAdminTicket);
            Console.WriteLine("PASS outer limit reduced live, raised to the supported maximum and reset while paused");
        }

        private static void Adjust(Duel d, int field, int value)
        {
            int revision = d.ConfigRevision;
            Order(d, 0, Maneuver.Tune, field, value, revision);
            var guest = d.View(1);
            Require(guest.ConfigRevision == revision + 1 && guest.Config[field] == value &&
                guest.Config.Equals(d.View(0).Config), $"Ridge edit {field} missing at the same tick");
        }

        private static void RidgePaidWork()
        {
            var setup = Preset((GridField("frontierReserve"), 0), (0, 800), (1, 80), (10, 0), (12, 700), (13, 600), (14, 80),
                (15, 500), (16, 400), (17, 60), (18, 12), (19, 2),
                (49, 60), (50, 300), (51, 90), (53, 19), (73, 1200), (74, 340), (75, 1400), (76, 480), (80, 0), (97, 0));
            var d = DeployedMatch(setup, solo: true);
            var hq = Own(d, 0, Hull.Base);
            string predicate=nameof(RidgePaidWork);
            int began=d.Tick;
            using var gameplay=Scenario.TimedGameplay(d,predicate,RidgeAdminTicket);
            Order(d, 0, Maneuver.Train, hq.Id, (int)Hull.Heavy);
            Order(d, 0, Maneuver.Train, hq.Id, (int)Hull.Patrol);
            var third = new Directive(Maneuver.Train, hq.Id, (int)Hull.Worker);
            var guest = d.View(1);
            // Inland extensions split the four expansion budgets. Check the
            // totals independently while the separate coastal sites are live.
            int[] expected = { 700, 600, 80, 500, 400, 60, 1200, 340, 1400, 480 };
            var assigned = new int[expected.Length];
            // Additional homelands have independent grants. Private yield can
            // move a partial load between equivalent deposits, so compare totals.
            var homes = guest.Layout.Homelands.ToArray().Select(RidgeLayout.HomeNode).ToHashSet();
            foreach (int home in homes)
            {
                int basis = RidgeLayout.HomeNode(RidgeLayout.HomelandPad(guest.Layout.DepositClass(home).Seat));
                if (home != basis) expected[basis] += setup.Deposit(basis);
            }
            Require(guest.Remaining.Length == guest.Layout.SiteTotal, "Incomplete deposit report");
            for (int i = 0; i < guest.Remaining.Length; i++)
            {
                int amount = guest.Remaining[i];
                Require(amount >= 0, $"Fog-off site {i} missing from deposit report");
                if (guest.Layout.CoastNode(i)) continue;
                int slot = homes.Contains(i)
                    ? RidgeLayout.HomeNode(RidgeLayout.HomelandPad(guest.Layout.DepositClass(i).Seat))
                    : i < expected.Length ? i : RidgeLayout.Mine(0) + (i - guest.Layout.FoundingSites) % 4;
                assigned[slot] += amount;
            }
            Require(assigned.SequenceEqual(expected) &&
                guest.Stock == 800 && Actor(d, 1, hq.Id).Queued == 0 && !d.Apply(0, third),
                "Deposit settings, queue privacy or two-job ceiling failed");
            int botTurn = 1 + setup.ThinkTicks;
            Advance(d, botTurn);
            Order(d, 0, Maneuver.Pause, 1);
            d.Think(1);
            Require(d.View(1).Units.Where(u => u.Seat == 1).All(u => u.State == Work.Idle),
                "Paused bot issued an opening order");
            foreach (int index in new[] { 0, 1, 69, 70, 97, 106 })
                Require(!d.Apply(0, new Directive(Maneuver.Tune, index, RidgeConfig.Setting(index).Min, 0)),
                    "Startup rule changed during a match");
            int left = setup.Duration(Hull.Heavy) - d.Tick;
            Adjust(d, 4, 50);
            Adjust(d, 6, 200);
            Adjust(d, 37, 40);
            Adjust(d, 38, 120);
            var head = Actor(d, 0, hq.Id);
            Require(head.QueueTicks == left && head.PaidAlloy == 90 && head.PaidRare == 19 &&
                d.View(0).Stock == 650 && d.View(0).Rare == 61,
                "Editing rates repriced or restarted a paid order");
            Order(d, 0, Maneuver.Step, 0);
            Require(!d.Apply(0, new Directive(Maneuver.Step)) &&
                !d.Apply(0, new Directive(Maneuver.Tune, 4, 100, d.ConfigRevision)),
                "Another step or edit landed inside a pending step");
            Advance(d, 3);
            Require(Actor(d, 0, hq.Id).QueueTicks == left - 1 && d.Tick == botTurn + 1, "Paid work ignored step");
            Order(d, 0, Maneuver.Pause, 0);
            Advance(d, left - 1);
            var job = Actor(d, 0, hq.Id);
            Require(job.Queued == 1 && job.Next == Hull.Patrol && job.QueueTicks == 300 &&
                job.QueueTotal == 300 && job.PaidAlloy == 60 &&
                d.View(0).Units.Count(c => c.Seat == 0 && c.Kind == Hull.Heavy) == 1 && d.Apply(0, third),
                "Waiting job lost its paid terms or heavy did not release the queue");
            Advance(d, job.QueueTicks);
            var worker = Actor(d, 0, hq.Id);
            Require(!d.Apply(0, third) && worker.Queued == 1 && worker.QueueTicks == 60 &&
                worker.PaidAlloy == 80 && d.View(0).Stock == 570 && d.View(0).Rare == 61,
                "Cap reservation or new price ignored");
            Scenario.ObserveOutcome(predicate,new {
                Started=began, Ended=d.Tick, Producer=hq.Id, worker.Queued, worker.QueueTicks, worker.PaidAlloy, Stock=d.View(0).Stock, Rare=d.View(0).Rare
            },RidgeAdminTicket);
            Console.WriteLine("PASS Ridge deposit budgets, paused AI, paid queue, new rates and custom capacity");
        }

        private static Duel AdminEconomy(RidgeConfig config, RidgeMap? survey=null)
        {
            var d=Scenario.Open(Arena.Ridge,Side.FarShore,Side.Custodians,config,solo:true,survey:survey);
            Require(d.Apply(0,Ready) && d.Apply(1,Ready) && d.AllActiveSeatsReady,"Timer fixture readiness");
            Order(d,0,Maneuver.Found,0,(int)WorksAction.Commission);
            return d;
        }

        // Each ordered corner can round up separately. The local arrival
        // allowance matches the ordinary surveyed travel regression.
        private static int AdminTravelTicks(Duel game,int seat,int id)
        {
            var actor=Actor(game,seat,id);
            return checked(WorkLegTicks(game,seat,actor)+game.OrderedNorth(id).Length+Duel.Rate);
        }

        private static void RidgeActiveTimers()
        {
            var d = AdminEconomy(CapacityRules(("startAlloy",160)));
            var opening=d.View(0);
            int node=RidgeLayout.HomeNode(opening.HomePad);
            int supply=opening.Remaining[node];
            var home = d.Deployment!.Home(0);
            Require(home.Allowed && home.Hauler > 0 && supply >= 20, "No viable starting hauler or ore");
            int worker = RidgeHomestead.OpeningId(0, home.Hauler);
            var pickups=Enumerable.Range(0,RidgeLayout.SlotCount)
                .Select(i=>opening.Layout.PickupAt(node,i)).ToArray();
            string WorkerState()
            {
                var hand=Actor(d,0,worker);
                return $"{opening.Layout.Code} tick {d.Tick}, worker {worker} {hand.State}/{hand.Standby} " +
                    $"at {(hand.X,hand.Y)} to {(hand.TargetX,hand.TargetY)}, " +
                    $"node {hand.NodeId}, cargo {hand.Cargo}, work {hand.WorkTicks}, " +
                    $"route held {hand.RouteHeld}, corners {d.OrderedNorth(worker).Length}";
            }
            int HomeTravel()
            {
                // Use the surveyed home search envelope for this local
                // witness, as in RecordedSupply. A parked unit can extend a
                // route after issue, and unloading can choose another lane.
                // Allow the home envelope once per leg. Time extraction
                // from the actual work counter independently.
                int speed=Actor(d,0,worker).Speed;
                Require(speed>0,$"Opening hauler cannot move: {WorkerState()}");
                int survey=checked((RidgeHomestead.SearchReach*Duel.Rate+speed-1)/speed);
                var hand=Actor(d,0,worker);
                var path=d.OrderedNorth(worker);
                int issued=path.Length==0 ? 0 : OrderedTravelTicks(d,0,worker,(hand.TargetX,hand.TargetY))+path.Length;
                return Math.Max(survey,issued);
            }
            void Await(int budget,Func<Contact,bool> reached,string expected)
            {
                int deadline=checked(d.Tick+budget);
                Until(d,budget,()=>
                {
                    var hand=Actor(d,0,worker);
                    if(reached(hand)) return true;
                    if(d.Tick>=deadline || hand.NodeId!=node || hand.State is not (Work.Gather or Work.Return))
                        throw Scenario.Assertion($"{expected}: {WorkerState()}",expected);
                    return false;
                },expected);
            }
            string predicate=nameof(RidgeActiveTimers);
            int began=d.Tick;
            using var gameplay=Scenario.TimedGameplay(d,predicate,RidgeAdminTicket);
            Order(d, 0, Maneuver.Gather, worker, node);
            Await(HomeTravel()+d.Config.GatherTicks, hand=>hand.WorkTicks==1, "No final tick of first extraction");
            var first = Actor(d, 0, worker);
            Require(first.NodeId == node && first.Cargo == 0 && pickups.Any(p=>At(first,p)),
                $"Expected a real first pickup at the opening deposit: {WorkerState()}");
            Order(d, 0, Maneuver.Pause, 1);
            Adjust(d, GridField("gatherPercent"), 50);
            Adjust(d, GridField("yieldPercent"), 150);
            d.Step();
            Require(Actor(d, 0, worker).WorkTicks == 1 && d.View(0).Remaining[node] == supply,
                "Paused edits advanced or reset the active extraction");
            Order(d, 0, Maneuver.Step, 0);
            d.Step();
            Require(Actor(d, 0, worker).Cargo == 8 && d.View(0).Remaining[node] == supply - 8 &&
                d.View(0).Stock == 160, "Last-tick edit altered the original load or paid before delivery");
            int returnTrip = HomeTravel();
            Order(d, 0, Maneuver.Pause, 0);
            Await(returnTrip, _=>d.View(0).Delivered==8, "First load did not reach the occupied HQ");
            var delivered = Actor(d, 0, worker);
            Require(delivered.Cargo == 0 && ReceivingPoints(home.Site).Any(p=>At(delivered,p)),
                $"First delivery paid away from an HQ receiving face: {WorkerState()}");
            // Delivery and the next claim happen in the same Work step.
            // An empty path at the old HQ goal cannot time a new extraction.
            var pickup=(X:delivered.TargetX,Y:delivered.TargetY);
            var returnToOre=d.OrderedNorth(worker);
            Require(delivered.State==Work.Gather && delivered.NodeId==node &&
                pickups.Contains(pickup) && returnToOre.Length>0 && returnToOre[^1]==pickup,
                $"First delivery did not schedule the next pickup without a new order: {WorkerState()}");
            Await(HomeTravel(), hand=>hand.WorkTicks>0, "Next loading cycle never started");
            var second = Actor(d,0,worker);
            Require(second.WorkTicks==59 && second.Cargo==0 && pickups.Any(p=>At(second,p)) &&
                d.View(0).Stock==168 && d.SeamStock(node)==supply-8,
                $"Second gather ignored new duration or first delivery paid incorrectly: {WorkerState()}");
            Advance(d, 59);
            d.Step();
            Order(d, 0, Maneuver.Pause, 1);
            Adjust(d, GridField("yieldPercent"), 50);
            Require(Actor(d, 0, worker).Cargo == 12 && d.View(0).Remaining[node] == supply - 20 &&
                d.View(0).Stock == 168, "Next extraction ignored revised yield or cargo changed in transit");
            int secondReturn = HomeTravel();
            Order(d, 0, Maneuver.Pause, 0);
            Await(secondReturn, _=>d.View(0).Delivered==20, "Second load was not credited in full");
            var final = Actor(d, 0, worker);
            Require(final.Cargo == 0 && d.View(0).Stock == 180 && ReceivingPoints(home.Site).Any(p=>At(final,p)),
                "Second delivery paid the wrong stock or settled away from its HQ");
            var settled=d.View(0);
            Scenario.ObserveOutcome(predicate,new {
                Started=began, Ended=d.Tick, Worker=worker, Node=node, settled.Delivered, settled.Stock, final.Cargo
            },RidgeAdminTicket);

        }

        private static void RidgeDepotTimer()
        {
            var d=AdminEconomy(CapacityRules(("startAlloy",160),("buildPercent",50),("Depot.alloy",110),("Depot.ticks",480)));
            Until(d,d.Config.WorksSeat,()=>d.View(0).HomeWorks.Online,"Timer fixture's commissioning did not settle");
            var worker=Own(d,0,Hull.Worker);
            int builder=worker.Id;
            var hq=Own(d,0,Hull.Base);
            Require(!d.Apply(0,new Directive(Maneuver.PlaceDepot,builder,hq.X,hq.Y)) && d.View(0).Stock==160,
                "Overlap admitted or charged before construction");

            var opening=d.View(0);
            var ground=d.TestPhysicalDeposits;
            bool Clear((int X,int Y) from,(int X,int Y) to) =>
                RidgeConvoy.Clear(ground,Hull.Worker,from.X,from.Y,to.X,to.Y) &&
                RidgeConvoy.Clear(opening.Layout,Hull.Worker,from.X,from.Y,to.X,to.Y) &&
                !opening.Units.Any(c=>c.Id!=builder && c.Health>0 && RidgeStats.Mobile(c.Kind) &&
                    !RidgeStats.Marine(c.Kind) && RidgeFleet.Obstructs(c.X,c.Y,from.X,from.Y,to.X,to.Y,
                        ground.Scale.Gap(Hull.Worker,c.Kind)));
            bool WorkingFace(RidgeSite site,(int X,int Y) face) =>
                ground.Visible(face.X,face.Y,site.X,site.Y) &&
                !Duel.BlocksFoundation(site,opening.Own,Hull.Worker,face.X,face.Y,0) &&
                d.OpenForStage(builder,face.X,face.Y);
            (int X,int Y) approach=default;
            bool Service(RidgeSite site)
            {
                if(!ground.Fits(site) || !d.IndustrialFootprintClear(site) ||
                    RidgeSiting.InUse(opening,site,builder)) return false;
                // Select a short approach out from a real service face.
                // Make the approach before purchasing so only the final
                // paid leg overlaps the live build-speed edit.
                foreach(var face in RidgeSiting.WorkFaces(opening.Layout,site))
                {
                    if(!WorkingFace(site,face)) continue;
                    var edge=site.Nearest(face.X,face.Y);
                    int dx=face.X-edge.X,dy=face.Y-edge.Y;
                    double length=Battlefield.Length(dx,dy);
                    if(length==0) continue;
                    var start=(X:face.X+(int)Math.Round(RidgeSite.StandPitch*dx/length),
                        Y:face.Y+(int)Math.Round(RidgeSite.StandPitch*dy/length));
                    if(!d.OpenForStage(builder,start.X,start.Y) || !Clear((worker.X,worker.Y),start) ||
                        !Clear(start,face)) continue;
                    approach=start;
                    return true;
                }
                return false;
            }
            var lot=LotPoint(d,0,builder,Hull.Depot,0,suitable:Service);
            const string predicate=nameof(RidgeActiveTimers)+"/"+nameof(RidgeDepotTimer);
            int began=d.Tick;
            using var gameplay=Scenario.TimedGameplay(d,predicate,RidgeAdminTicket);
            March(d,0,builder,approach);
            Until(d,AdminTravelTicks(d,0,builder),()=>At(Actor(d,0,builder),approach),
                $"Depot builder {builder} failed to reach {approach} on {ground.Code}");

            Order(d,0,Maneuver.PlaceDepot,builder,lot.X,lot.Y);
            var claim=Actor(d,0,builder);
            var orderedFace=(X:claim.TargetX,Y:claim.TargetY);
            var planned=RidgeSiting.Site(ground,0,0,Hull.Depot,lot.X,lot.Y);
            Require(claim.Placement && !claim.RouteHeld && claim.FoundationId==0 && claim.PaidAlloy==110 &&
                d.View(0).Stock==50 && orderedFace!=approach && WorkingFace(planned,orderedFace) &&
                Clear(approach,orderedFace),
                $"Depot at {lot} on {ground.Code} did not reserve a clear paid approach from {approach} to {orderedFace}");
            int arrival=checked(d.Tick+AdminTravelTicks(d,0,builder));
            d.Step();
            Require(Actor(d,0,builder).FoundationId==0,"Work began before the in-travel rate edit");
            Order(d, 0, Maneuver.Pause, 1);
            Adjust(d, GridField("buildPercent"), 200);
            Order(d, 0, Maneuver.Pause, 0);
            Until(d,arrival-d.Tick,()=>
            {
                var hand=Actor(d,0,builder);
                if(hand.FoundationId>0) return true;
                Require(d.Tick<arrival && hand.Placement && !hand.RouteHeld && hand.PaidAlloy==110,
                    $"No depot at {lot} on {ground.Code} at tick {d.Tick}: builder {builder} " +
                    $"{hand.State}/{hand.Standby} at {(hand.X,hand.Y)} to {(hand.TargetX,hand.TargetY)}, " +
                    $"planned stand {orderedFace}, held {hand.RouteHeld}, paid {hand.PaidAlloy}");
                return false;
            },"Depot failed to begin on the paid work face");
            var site=Actor(d,0,Actor(d,0,builder).FoundationId);
            Require(site.Kind==Hull.Depot && At(Actor(d,0,builder),orderedFace),
                $"Builder {builder} began construction away from the verified stand {orderedFace}");
            Order(d, 0, Maneuver.Pause, 1);
            Adjust(d, GridField("buildPercent"), 100);
            Order(d, 0, Maneuver.Pause, 0);
            Advance(d, site.BuildTicks - 1);
            Require(At(site,lot) && site.BuildTotal == 240 && site.BuildTicks == 239 && site.PaidAlloy == 110 &&
                Actor(d, 0, site.Id).BuildTicks == 1, "Foundation lost its quote during travel or building");
            d.Step();
            Require(Actor(d, 0, site.Id).Health == site.Maximum && Actor(d,0,site.Id).BuildTicks==0 &&
                d.View(0).Stock == 50,"Construction HP or payment changed with build time");
            var completed=Actor(d,0,site.Id);
            Scenario.ObserveOutcome(predicate,new {
                Started=began, Ended=d.Tick, Builder=builder, Depot=site.Id, site.PaidAlloy, site.BuildTotal,
                completed.BuildTicks, completed.Health, completed.Maximum
            },RidgeAdminTicket);
            Console.WriteLine($"PASS depot {site.Id} at {lot} on {ground.Code}: paid approach and original construction quote");
        }

        private static void RidgeLastLoads()
        {
            // Two occupied districts keep one starter seam per grant class,
            // so private yield exchange cannot change the 100 available alloy.
            const int cover = 3;
            var d = AdminEconomy(CapacityRules(("startAlloy",0),("west.home",100),("east.home",100),
                ("gatherTicks",15),("alloyLoad",60),("startingWorkers",2),("coverCount",cover)),
                RidgeMap.Generate(615,true,cover).WithCapacity(RidgeCapacity.PairedSeats));
            // A Far Shore receiver may hold a legal delivery while its works
            // is still cold. Settle commissioning before timing the haul.
            Until(d,d.Config.WorksSeat,()=>d.View(0).HomeWorks.Online,"Last-load receiver's commissioning did not settle");
            var opening=d.View(0);
            int node=RidgeLayout.HomeNode(opening.HomePad);
            var crews=opening.Units.Where(c=>c.Seat==0 && c.Kind==Hull.Worker).ToArray();
            Require(crews.Length==2 && opening.Remaining[node]==100,"Expected two workers and exactly 100 raw alloy");
            var map=opening.Layout;
            var physical=d.TestPhysicalDeposits;
            var home=d.Deployment!.Home(0).Site;
            var receivers=ReceivingPoints(home)
                .Where(p=>physical.Visible(p.X,p.Y,home.X,home.Y)).ToArray();
            var pickups=Enumerable.Range(0,RidgeLayout.SlotCount).Select(i=>map.PickupAt(node,i)).ToArray();
            var paths=pickups.Select(p=>receivers.Where(r=>
                RidgeConvoy.Fits(physical,Hull.Worker,r.X,r.Y) &&
                Duel.FieldRoute(p.X,p.Y,r.X,r.Y,physical,Hull.Worker)!=null).ToArray()).ToArray();
            bool Separated((int X,int Y) a,(int X,int Y) b) =>
                !Duel.TargetOverlap(Hull.Worker,a.X,a.Y,Hull.Worker,b.X,b.Y,map.Scale);
            var faces=(from i in Enumerable.Range(0,pickups.Length)
                       let first=pickups[i]
                       where d.OpenForStage(crews[0].Id,first.X,first.Y)
                       from j in Enumerable.Range(0,pickups.Length)
                       let second=pickups[j]
                       where Separated(first,second) && d.OpenForStage(crews[1].Id,second.X,second.Y) &&
                           paths[i].Any(a=>paths[j].Any(b=>Separated(a,b)))
                       orderby Battlefield.Length(first.X-second.X,first.Y-second.Y) descending
                       select (First:first,Second:second)).FirstOrDefault();
            Require(faces.First!=faces.Second,$"No separate pickups and HQ receiving faces on {map.Code}, node {node}");

            string WorkerStates() => string.Join("; ",crews.Select(c=>
            {
                var hand=Actor(d,0,c.Id);
                return $"#{hand.Id} {hand.State}/{hand.Standby} at {(hand.X,hand.Y)} to {(hand.TargetX,hand.TargetY)} " +
                    $"node {hand.NodeId}, work {hand.WorkTicks}, cargo {hand.Cargo}, held {hand.RouteHeld}";
            }));
            // Author only the two empty workers at legal, separate pickups.
            // The shared extraction clock and both loaded journeys use real orders.
            d.StageReach(crews[0].Id,faces.First);
            d.StageReach(crews[1].Id,faces.Second);
            string predicate=nameof(RidgeLastLoads);
            int began=d.Tick;
            using var gameplay=Scenario.TimedGameplay(d,predicate,RidgeAdminTicket);
            foreach(var crew in crews) Order(d,0,Maneuver.Gather,crew.Id,node);
            var firstClaim=Actor(d,0,crews[0].Id);
            var secondClaim=Actor(d,0,crews[1].Id);
            Require(At(firstClaim,faces.First) && At(secondClaim,faces.Second) &&
                (firstClaim.TargetX,firstClaim.TargetY)==faces.First &&
                (secondClaim.TargetX,secondClaim.TargetY)==faces.Second &&
                firstClaim.NodeId==node && secondClaim.NodeId==node,
                $"Claims on {map.Code} node {node}, planned {faces.First} and {faces.Second}: {WorkerStates()}");
            Advance(d,d.Config.GatherTicks-1);
            Require(crews.All(c=>Actor(d,0,c.Id).WorkTicks==1),
                $"No simultaneous final extraction tick on {map.Code}, node {node}, tick {d.Tick}: {WorkerStates()}");
            Order(d, 0, Maneuver.Pause, 1);
            Adjust(d, GridField("alloyLoad"), 1);
            Require(d.View(0).Remaining[node] == 100, "Worker reservations depleted the seam prematurely");
            Order(d, 0, Maneuver.Step, 0);
            d.Step();
            var loaded = d.View(0);
            var carriers=crews.Select(c=>Actor(d,0,c.Id)).ToArray();
            Require(loaded.Stock==0 && loaded.Remaining[node]==0 && d.SeamStock(node)==0 &&
                carriers.All(c=>c.State==Work.Return && !c.RouteHeld) &&
                carriers.Select(c=>c.Cargo).OrderBy(n=>n).SequenceEqual(new[]{40,60}),
                $"Wrong concurrent extraction on {map.Code}, remaining {d.SeamStock(node)}, tick {d.Tick}: {WorkerStates()}");
            var firstDoor=(X:carriers[0].TargetX,Y:carriers[0].TargetY);
            var secondDoor=(X:carriers[1].TargetX,Y:carriers[1].TargetY);
            Require(Separated(firstDoor,secondDoor) && receivers.Contains(firstDoor) && receivers.Contains(secondDoor) &&
                carriers.All(c=>d.OrderedNorth(c.Id).Length>0),
                $"No two distinct HQ return claims on {map.Code}, tick {d.Tick}: {WorkerStates()}");
            // Either carrier can yield to the other for a full leg. Charge
            // at most both issued lengths once, without extending a retry.
            int deadline=checked(d.Tick+carriers.Sum(c=>AdminTravelTicks(d,0,c.Id)));
            Order(d, 0, Maneuver.Pause, 0);
            Until(d,deadline-d.Tick,()=>
            {
                int expected=0;
                foreach(var original in carriers)
                {
                    var hand=Actor(d,0,original.Id);
                    Require(hand.Cargo==original.Cargo || hand.Cargo==0 && receivers.Any(p=>At(hand,p)),
                        $"Worker {hand.Id} lost cargo or unloaded away from its HQ on {map.Code}: {WorkerStates()}");
                    if(hand.Cargo==0) expected+=original.Cargo;
                }
                var view=d.View(0);
                Require(view.Stock==expected && view.Delivered==expected,
                    $"Incorrect receipt at tick {d.Tick}: expected {expected}, stock {view.Stock}, delivered {view.Delivered}. {WorkerStates()}");
                if(expected==100) return true;
                Require(d.Tick<deadline,
                    $"No full delivery by tick {deadline} on {map.Code}, received {expected}: {WorkerStates()}");
                return false;
            },"Concurrent loads never reached home");
            Advance(d, 180);
            var final = d.View(0);
            Require(final.Stock == 100 && final.Remaining[node] == 0 && final.Units.All(c => c.Cargo == 0),
                "Exhausted seam or repeated unload generated new alloy");
            Scenario.ObserveOutcome(predicate,new {
                Started=began, Ended=d.Tick, Node=node, Cargo=carriers.Select(c=>c.Cargo).ToArray(),
                final.Stock, final.Delivered, Remaining=final.Remaining[node]
            },RidgeAdminTicket);
            Console.WriteLine("PASS Ridge concurrent pickups retained quoted yield and delivered 60 + 40 once");
        }

        private static void RidgeSightAndFire() => GuardExchange(onDeck: false);

        internal static void RidgeDeckSightAndFire() => GuardExchange(onDeck: true);

        private static bool SupportedGuardStation(RidgeMap map, int span, (int X, int Y) p)
        {
            if (!map.Open(span)) return false;
            var deck = map.Deck(span);
            if (!deck.Contains(p.X, p.Y)) return false;
            // Interpolate from the surveyed footings independently of the support sampler.
            long dx = (long)deck.TX - deck.X, dy = (long)deck.TY - deck.Y;
            long lengthSquared = dx * dx + dy * dy;
            long projection = dx * (p.X - deck.X) + dy * (p.Y - deck.Y);
            decimal level = deck.StartHeight + (decimal)(deck.EndHeight - deck.StartHeight) * projection / lengthSquared;
            int expected = (int)Math.Round(level, MidpointRounding.AwayFromZero);
            return expected > RidgeCoast.Water && map.TidalSupport(p.X, p.Y, out int height) &&
                height == expected && map.SupportGrade(p.X, p.Y) == expected &&
                RidgeConvoy.Fits(map, Hull.Patrol, p.X, p.Y);
        }

        private static (int Span, (int X, int Y) A, (int X, int Y) B,
            (int X, int Y) StartA, (int X, int Y) StartB) GuardDeck(
            Duel game, DuelView left, DuelView right, int west, int east, int half, int walk,
            Func<DuelView, int, (int X, int Y), bool> isolated)
        {
            var map = left.Layout;
            foreach (int span in Enumerable.Range(0, map.PublicCount).Where(map.Open)
                .OrderByDescending(i => map.Spans[i].Length))
            {
                var deck = map.Deck(span);
                var mid = (X: (deck.X + (double)deck.TX) / 2, Y: (deck.Y + (double)deck.TY) / 2);
                (int X, int Y) Station(int offset) =>
                    ((int)Math.Round(mid.X + deck.Cos * offset), (int)Math.Round(mid.Y + deck.Sin * offset));
                var near = Station(-half);
                var far = Station(half);
                var nearStart = Station(-half - walk);
                var farStart = Station(half + walk);
                var centre = Station(0);
                if (!SupportedGuardStation(map, span, near) || !SupportedGuardStation(right.Layout, span, far) ||
                    !SupportedGuardStation(map, span, centre) ||
                    !RidgeConvoy.Clear(map, Hull.Patrol, near.X, near.Y, far.X, far.Y) ||
                    !game.OpenForStage(west, nearStart.X, nearStart.Y) || !game.OpenForStage(east, farStart.X, farStart.Y) ||
                    !game.OpenForStage(west, near.X, near.Y) || !game.OpenForStage(east, far.X, far.Y) ||
                    map.Overhead(near.X, near.Y) != RidgeMap.Canopy.Open ||
                    right.Layout.Overhead(far.X, far.Y) != RidgeMap.Canopy.Open ||
                    !RidgeConvoy.Clear(map, Hull.Patrol, nearStart.X, nearStart.Y, near.X, near.Y) ||
                    !RidgeConvoy.Clear(right.Layout, Hull.Patrol, farStart.X, farStart.Y, far.X, far.Y) ||
                    !map.FireLine(near.X, near.Y, far.X, far.Y) ||
                    !right.Layout.FireLine(far.X, far.Y, near.X, near.Y) ||
                    !isolated(left, west, far) || !isolated(right, east, near))
                    continue;

                // This is the same occupied survey with only this span closed.
                // The Patrol sweep must distinguish a removed deck from the intact one.
                var closed = map.WithPassages(map.OpenMask.Without(span));
                Require(!closed.Open(span) && !closed.TidalSupport(centre.X, centre.Y, out _) &&
                    !RidgeConvoy.Fits(closed, Hull.Patrol, centre.X, centre.Y) &&
                    !RidgeConvoy.Clear(closed, Hull.Patrol, near.X, near.Y, far.X, far.Y),
                    $"Patrol accepted a missing deck on {map.Code}, span {span} at {centre}");
                return (span, near, far, nearStart, farStart);
            }
            throw new InvalidOperationException($"No physically supported, isolated Guard deck on {map.Code}");
        }

        private static void GuardExchange(bool onDeck)
        {
            // Use occupied production terrain with both opening settlements and
            // their private surveys present. Both Guards make their final approach by order.
            var d = OpenCrossingSettlement(Preset((11, 50), (GridField("weatherTicks"), 0)), solo: true);
            var left = d.View(0);
            var right = d.View(1);
            var layout = left.Layout;
            var first = Own(d, 0, Hull.Patrol);
            var second = Own(d, 1, Hull.Patrol);
            int west=first.Id,east=second.Id;
            const int half=6000, walk=2000, relief=250;
            Require(d.Config.TrySet(GridField("sightPercent"),100,out var normal) &&
                RidgeTactics.MaximumSight(d.Config,d.Config.Sight(Hull.Patrol))<2*half &&
                normal.Sight(Hull.Patrol)>2*half && normal.Range(Hull.Patrol)<2*half,
                "Guard fixture must separate short sight, normal sight and normal weapon range");

            bool Isolated(DuelView view,int guard,(int X,int Y) opponent)
            {
                var deposit=view.Layout.Site(RidgeLayout.HomeNode(view.HomePad));
                return Battlefield.Length(opponent.X-deposit.X,opponent.Y-deposit.Y)>
                    RidgeTactics.MaximumSight(normal,normal.Sight(Hull.Patrol)) &&
                    view.Units.Where(c=>c.Seat==view.Seat && c.Id!=guard).All(c=>
                        Battlefield.Length(opponent.X-c.X,opponent.Y-c.Y)>
                            RidgeTactics.MaximumSight(normal,normal.Sight(c.Kind)));
            }
            bool StraightGround(int x,int y)
            {
                var near=(X:x-half,Y:y);
                var far=(X:x+half,Y:y);
                int datum=layout.SupportGrade(x,y);
                for(int step=-2;step<=2;step++)
                    if(Math.Abs(layout.SupportGrade(x+step*(half/2),y)-datum)>relief) return false;
                return layout.Overhead(near.X,y)==RidgeMap.Canopy.Open &&
                    layout.Overhead(far.X,y)==RidgeMap.Canopy.Open &&
                    d.OpenForStage(west,near.X,y) && d.OpenForStage(east,far.X,y) &&
                    d.OpenForStage(west,near.X-walk,y) && d.OpenForStage(east,far.X+walk,y) &&
                    RidgeConvoy.Clear(layout,Hull.Patrol,near.X-walk,y,near.X,y) &&
                    RidgeConvoy.Clear(right.Layout,Hull.Patrol,far.X+walk,y,far.X,y) &&
                    layout.FireLine(near.X,y,far.X,y) && layout.FireLine(far.X,y,near.X,y) &&
                    Isolated(left,west,far) && Isolated(right,east,near);
            }

            int span = -1;
            (int X, int Y) a, b, startA, startB;
            if (onDeck)
            {
                (span, a, b, startA, startB) = GuardDeck(d, left, right, west, east, half, walk, Isolated);
            }
            else
            {
                var anchor=((first.X+second.X)/2,(first.Y+second.Y)/2);
                var centre=OpenStrip(layout,half+walk,layout.Scale.Wall(Hull.Patrol),across:true,
                    anchor:anchor,accept:StraightGround);
                a=(centre.X-half,centre.Y);
                b=(centre.X+half,centre.Y);
                startA=(a.X-walk,a.Y);
                startB=(b.X+walk,b.Y);
            }
            d.StageReach(west,startA);
            d.StageReach(east,startB);
            string predicate=onDeck ? nameof(RidgeDeckSightAndFire) : nameof(RidgeSightAndFire);
            int began=d.Tick;
            using var gameplay=Scenario.TimedGameplay(d,predicate,RidgeAdminTicket);
            Order(d,0,Maneuver.Stance,west,(int)FirePolicy.Hold);
            Order(d,1,Maneuver.Stance,east,(int)FirePolicy.Hold);
            March(d, 0, west, a);
            March(d, 1, east, b);
            int approach = Math.Max(AdminTravelTicks(d,0,west),AdminTravelTicks(d,1,east));
            Until(d, approach, () => At(Actor(d, 0, west), a) && At(Actor(d, 1, east), b),
                $"Guard approach on {layout.Code}: {west} to {a}, {east} to {b}");
            void OccupyDeck()
            {
                var guardA = Actor(d, 0, west);
                var guardB = Actor(d, 1, east);
                Require(guardA.Kind == Hull.Patrol && guardB.Kind == Hull.Patrol &&
                    At(guardA, a) && At(guardB, b) &&
                    SupportedGuardStation(d.View(0).Layout, span, (guardA.X, guardA.Y)) &&
                    SupportedGuardStation(d.View(1).Layout, span, (guardB.X, guardB.Y)),
                    $"Both Guards must occupy their supported stations on {layout.Code}, span {span}");
            }
            if (onDeck) OccupyDeck();
            Order(d,0,Maneuver.Stance,west,(int)FirePolicy.Free);
            Order(d,1,Maneuver.Stance,east,(int)FirePolicy.Free);
            Order(d, 0, Maneuver.Pause, 1);
            var attack = new Directive(Maneuver.Attack, west, east);
            Require(!d.Apply(0, attack) && d.View(0).Units.All(c => c.Seat == 0),
                $"Short sight on {layout.Code} at {a} and {b} disclosed a hostile Guard or a settlement");
            // Test discovery before the override. Disabling fog surveys active
            // deposits, and turning fog back on preserves that dated reading.
            int rival = RidgeLayout.HomeNode(d.View(1).HomePad);
            Adjust(d, 11, 100);
            var seen = d.View(0);
            Require(At(Actor(d, 0, east), b) && At(Actor(d, 1, west), a) &&
                seen.Units.All(c => c.Seat == 0 || c.Id == east) &&
                !seen.KnownSeam(rival) && seen.Remaining[rival] == -1, "Sight failed to reveal the guard alone");
            Adjust(d, 10, 0);
            var survey = d.View(0);
            Require(survey.Units.Any(c => c.Seat == 1 && c.Kind == Hull.Base) &&
                d.View(1).Remaining.All(n => n >= 0) && survey.Observed(rival) &&
                survey.SurveyTick(rival) == d.Tick && survey.Remaining[rival] > 0,
                "Fog override failed to reveal both settlements");
            Adjust(d, 10, 1);
            Order(d, 0, Maneuver.Step, 0);
            d.Step();
            var covered = d.View(0);
            Require(!covered.Observed(rival) && covered.SurveyTick(rival) == d.Tick - 1 &&
                covered.Remaining[rival] == survey.Remaining[rival] &&
                covered.Units.All(c => c.Seat == 0 || c.Id == east),
                "Restoring fog lost the dated survey or exposed current rival information");
            Require(d.View(0).Events.Length == 0, "Guards fired beyond standard weapon range");
            Adjust(d, 21, 150);
            Require(d.Apply(0, attack), "Visible guard could not be targeted");
            Order(d, 0, Maneuver.Step, 0);
            d.Step();
            var shots=d.View(0).Events.Where(e=>e.Phase==RidgeEventPhase.Launch).ToArray();
            Require(shots.Length==2 && shots.Count(e=>e.Source==east)==1 && shots.Count(e=>e.Source==west)==1,
                $"Guard launch pair on {layout.Code} at {a} and {b}, tick {d.Tick}: " +
                string.Join(",",shots.Select(e=>$"{e.Source}/{e.Serial}")));
            var shot = shots.Single(e => e.Source == east);
            Require(shot.Tick == d.Tick && shot.Damage == 0 && d.GuardRoundsForCheck() == 2 &&
                Actor(d, 0, west).Health == 120 && Actor(d, 1, east).Health == 120,
                "Extended range caused damage before contact");
            for (int i = 0; i < RidgeFlightPath.LongestLife && d.GuardRoundsForCheck() != 0; i++)
            {
                Order(d, 0, Maneuver.Step, 0);
                d.Step();
            }
            var impact = GuardTrace(d.View(0), east, west);
            var reverse = GuardTrace(d.View(1), west, east);
            Require(impact.Tick > shot.Tick && impact.Tick == reverse.Tick && impact.Tick == d.Tick &&
                impact.Damage == 5 && reverse.Damage == 5 &&
                Actor(d, 0, west).Health == 115 && Actor(d, 1, east).Health == 115, "Extended-range volley");
            Adjust(d, 11, 50);
            var hidden = Actor(d, 0, west);
            var prior = d.View(0).Events.Single(e => e.Serial == shot.Serial);
            var concealed = d.View(0);
            Require(concealed.Paused && concealed.Tick == impact.Tick && concealed.EffectsThrough >= impact.Serial &&
                concealed.EffectsThrough == concealed.EventSerial, "Paused sight edit replayed old cues");
            Require(!d.Apply(0, attack) && hidden.AttackId < 0 && hidden.FiringAt < 0 &&
                hidden.State != Work.Attack && d.View(0).Units.All(c => c.Seat == 0) &&
                prior.Source == east && prior.X == shot.X && prior.Y == shot.Y && prior.Tick == shot.Tick,
                "Visibility edit retained a hidden lock or rewrote event history");
            Adjust(d, 11, 100);
            Adjust(d, 8, 150);
            Adjust(d, 40, 6);
            Adjust(d, 42, 24);
            Adjust(d, 7, 200);
            Adjust(d, 20, 200);
            var scaled = Actor(d, 0, west);
            Require(scaled.Maximum == 180 && scaled.Health == 173, "Wounded guard HP ratio");
            Order(d, 0, Maneuver.Pause, 0);
            // The stationary pair has equal travel time on each volley. Assert
            // the interval between impacts as well as the next launch tick.
            Advance(d, 29);
            Require(d.View(0).Events.Any(e => e.Source == east && e.Phase == RidgeEventPhase.Launch &&
                e.Tick == shot.Tick + 30), "Active launch cooldown changed after editing the period");
            Require(Actor(d, 0, west).Health == 173, "Active cooldown was shortened");
            d.Step();
            Require(Actor(d, 0, west).Health == 161, "Next shot ignored revised damage");
            Advance(d, 11);
            Require(Actor(d, 0, west).Health == 161, "Second cooldown was shortened twice");
            d.Step();
            Require(Actor(d, 0, west).Health == 149, "Next cooldown ignored fire rate");
            if (onDeck)
            {
                OccupyDeck();
                Console.WriteLine($"PASS occupied Guard deck {layout.Code}, span {span}, {a} and {b}; " +
                    "breach blocked the Patrol sweep, both Guards marched, paused Admin edits and reciprocal volleys verified");
            }
            else Console.WriteLine("PASS Ridge sight, fog, retained events, targeted range, HP and live cooldowns");
            Scenario.ObserveOutcome(predicate,new {
                Started=began, Ended=d.Tick, Span=span, LaunchTick=shot.Tick, ImpactTick=impact.Tick, impact.Damage,
                FinalHealth=Actor(d,0,west).Health
            },RidgeAdminTicket);
        }

        // Start from the ordinary first ordered pair on this compact survey.
        private static Duel OpenCrossingSettlement(RidgeConfig cfg, bool solo)
        {
            var map = RidgeMap.Generate(615, true, cfg.CoverCount);
            var d = Scenario.Open(Arena.Ridge, Side.FarShore, Side.Custodians, cfg, solo, map, deployments: 0);
            Require(d.Apply(0, Ready) && d.Apply(1, Ready) && d.AllActiveSeatsReady, "Crossing deployment");
            return d;
        }

        // A paid foundation must be reachable by the builder, and the
        // opposing Heavy must have a real approach and an unobstructed shot.
        private static ((int X,int Y) Lot,(int X,int Y) Approach,(int X,int Y) Gun) CrossingDepot(Duel d, int worker)
        {
            var view = d.View(1);
            var crew = Actor(d, 1, worker);
            var map = view.Layout;
            var attacking = d.View(0).Layout;
            foreach (int span in Enumerable.Range(0, map.PublicCount).Where(map.Open))
            foreach (int end in new[] { 1, 0 })
            {
                var entry = map.Approach(span, end);
                var approach = attacking.Approach(span, 1-end);
                if (!RidgeConvoy.Fits(attacking, Hull.Heavy, approach.X, approach.Y)) continue;
                int outward = end == 1 ? 1 : -1;
                foreach (int along in new[] { 34500, 42000, 27000, 51000 })
                foreach (int lateral in new[] { -12000, 12000, -20000, 20000, 0 })
                {
                    var lot = RidgeSiting.Site(map, 0, view.Seat, Hull.Depot, entry.X + outward * along, entry.Y + lateral);
                    int gun = lot.X - outward * view.Config.Sight(Hull.Heavy);
                    if (RidgeSiting.Probe(view, worker, Hull.Depot, lot.X, lot.Y).Length != 0 ||
                        RidgeSiting.InUse(view, lot, worker) || !RidgeConvoy.Fits(attacking, Hull.Heavy, gun, lot.Y) ||
                        !attacking.FireLine(gun, lot.Y, lot.X, lot.Y) ||
                        Duel.FieldRoute(approach.X, approach.Y, gun, lot.Y, attacking, Hull.Heavy) == null ||
                        !RidgeSiting.WorkFaces(map, lot).Any(p => Duel.FieldRoute(crew.X, crew.Y, p.X, p.Y, map, Hull.Worker) != null))
                        continue;
                    return ((lot.X, lot.Y), approach, (gun, lot.Y));
                }
            }
            throw new InvalidOperationException($"No accessible crossing depot on {map.Code}");
        }

        // Measure the issued path. A point survey can miss whole bends of
        // the travelling hull's route. Arrival still needs a separate check.
        private static int OrderedTravelTicks(Duel d, int seat, int id, (int X, int Y) destination)
        {
            var actor = Actor(d, seat, id);
            var turns = d.OrderedNorth(id);
            Require(actor.Speed > 0 && (turns.Length == 0 ? At(actor, destination) : turns[^1] == destination),
                $"Incomplete march for {id} to {destination} at {d.Tick}");
            var path = new System.Collections.Generic.Stack<(int X, int Y)>(turns.Reverse());
            double length = RidgeStanding.RouteLength(actor.X, actor.Y, path);
            return (int)Math.Ceiling(length * Duel.Rate / actor.Speed);
        }

        private static void RidgeHiddenShot()
        {
            // Use a paid free foundation and send its crew home. Choose a
            // shot from real dry ground without requiring a particular bridge.
            var cfg = CapacityRules(("startAlloy", 300), ("startRare", 40), ("sightPercent", 50),
                ("heavyYard", 0), ("progression", 0), ("weatherTicks", 0));
            var d = OpenCrossingSettlement(cfg, solo: true);
            var builder = Own(d, 1, Hull.Worker);
            var home=d.View(1);
            var attacking=d.View(0).Layout;
            int sight=cfg.Sight(Hull.Heavy);
            int advance=2*attacking.Scale.Gap(Hull.Heavy,Hull.Heavy);
            var bearings=new[]{(1,0),(0,1),(-1,0),(0,-1),(1,1),(-1,1),(-1,-1),(1,-1)};
            (int X,int Y) approach=default,gun=default;
            bool FiringSite(RidgeSite site)
            {
                if(!site.WorkFrontage(home.Layout).Any(p=>d.OpenForStage(builder.Id,p.X,p.Y) &&
                    Duel.FieldRoute(builder.X,builder.Y,p.X,p.Y,home.Layout,Hull.Worker)!=null)) return false;
                foreach(var (dx,dy) in bearings)
                {
                    double length=Math.Sqrt(dx*dx+dy*dy);
                    (int X,int Y) AtRange(int r) => (site.X+(int)Math.Round(dx*r/length),site.Y+(int)Math.Round(dy*r/length));
                    var firing=AtRange(sight-1);
                    var start=AtRange(sight-1+advance);
                    var edge=site.Nearest(firing.X,firing.Y);
                    if(!RidgeConvoy.Fits(attacking,Hull.Heavy,firing.X,firing.Y) ||
                        !RidgeConvoy.Fits(attacking,Hull.Heavy,start.X,start.Y) ||
                        !RidgeConvoy.Clear(attacking,Hull.Heavy,start.X,start.Y,firing.X,firing.Y) ||
                        d.SurveyedNorth(1,firing.X,firing.Y) ||
                        !attacking.FireLine(firing.X,firing.Y,site.X,site.Y) ||
                        !attacking.FireLine(firing.X,firing.Y,edge.X,edge.Y) ||
                        home.Units.Any(c=>c.Seat==1 &&
                            Battlefield.Length(firing.X-c.X,firing.Y-c.Y)<=
                                RidgeTactics.MaximumSight(cfg,sight) &&
                            attacking.FireLine(firing.X,firing.Y,c.X,c.Y))) continue;
                    (approach,gun)=(start,firing);
                    return true;
                }
                return false;
            }
            var lot=LotPoint(d,1,builder.Id,Hull.Depot,0,suitable:FiringSite);
            Require(approach!=gun,"No ground for the hidden shot and final approach");
            string predicate=nameof(RidgeHiddenShot);
            int began=d.Tick;
            using var gameplay=Scenario.TimedGameplay(d,predicate,RidgeAdminTicket);
            Order(d, 1, Maneuver.PlaceDepot, builder.Id, lot.X, lot.Y);
            Until(d, AdminTravelTicks(d,1,builder.Id),
                () => Actor(d, 1, builder.Id).FoundationId > 0, "No exposed foundation");
            int target = Actor(d, 1, builder.Id).FoundationId;
            var site = Actor(d, 1, target);
            int paid = cfg.StartAlloy - cfg.Price(Hull.Depot);
            Require(site.Kind == Hull.Depot && site.BuildTicks > 0 && At(site, lot) && d.View(1).Stock == paid,
                "Missing paid depot foundation");
            Order(d, 1, Maneuver.Stop, builder.Id);
            var returnPoint=(builder.X,builder.Y);
            March(d, 1, builder.Id, returnPoint);
            Until(d,AdminTravelTicks(d,1,builder.Id),()=>At(Actor(d,1,builder.Id),returnPoint),
                "Builder did not return to its original stand");

            int hq = Own(d, 0, Hull.Base).Id;
            Order(d, 0, Maneuver.Train, hq, (int)Hull.Heavy);
            Advance(d, cfg.Duration(Hull.Heavy));
            int heavy = Own(d, 0, Hull.Heavy).Id;
            Order(d, 0, Maneuver.Stance, heavy, (int)FirePolicy.Hold);
            // Stage only the trained gun at a legal local approach. The
            // march, acquisition, shot and later disclosure are real orders.
            d.StageReach(heavy,approach);
            March(d, 0, heavy, gun);
            Until(d, AdminTravelTicks(d,0,heavy), () => At(Actor(d, 0, heavy), gun),
                "Heavy failed to reach the exposed depot");
            var defender = d.View(1);
            Require(cfg.Fog && defender.Units.All(c => c.Id != heavy) && defender.Stock == paid &&
                Actor(d, 1, target).BuildTicks == site.BuildTicks && Actor(d, 1, target).Health == site.Health &&
                Actor(d, 0, target).Kind == Hull.Depot && defender.Events.All(e => e.Target != target) &&
                RidgeTargeting.Shot(d.View(0),Actor(d,0,heavy),Actor(d,0,target)).InReach,
                "Expected an unspotted heavy with a firing solution on the undamaged, stopped foundation");
            Order(d, 0, Maneuver.Stance, heavy, (int)FirePolicy.Free);
            d.Step();
            var hit = d.View(1).Events.Single(e => e.Target == target);
            var origin = d.View(0).Events.Single(e => e.Source == heavy && e.Target == target);
            Require(hit.Tick == d.Tick && hit.Damage > 0 && hit.Source == -1 && hit.X == hit.TX && hit.Y == hit.TY &&
                origin.Damage == hit.Damage && (origin.TX, origin.TY) != lot &&
                (origin.X, origin.Y) == gun && (hit.TX, hit.TY) == lot && origin.Tick == hit.Tick,
                "Hidden shooter disclosed or strike missing");
            Order(d, 0, Maneuver.Pause, 1);
            Adjust(d, GridField("fog"), 0);
            var retained = d.View(1).Events.Single(e => e.Serial == hit.Serial);
            Require(Actor(d, 1, heavy).Seat == 0 && retained.Source == -1 &&
                retained.Equals(hit), "Fog edit exposed a past hidden origin");
            Scenario.ObserveOutcome(predicate,new {
                Started=began, Ended=d.Tick, Shooter=heavy, Target=target, hit.Damage, DisclosedSource=retained.Source,
                retained.Serial, retained.Tick
            },RidgeAdminTicket);
            Console.WriteLine("PASS Ridge hidden shot stays redacted after fog is disabled");
        }
    }
}
