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
        internal static void RidgeAdminV2()
        {
            RoleBindings();
            RidgeFiles();
            RidgeOuterEdits();
            BuildingLimits();
            EstuarySettings();
            RidgePaidWork();
            RidgeActiveTimers();
            RidgeLastLoads();
            RidgeSightAndFire();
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
            string key = RidgeConfig.Setting(10).Key;
            string missing = string.Join("\n", text.Split('\n').Where(s => s.Split('=')[0].Trim() != key));
            foreach (string invalid in new[] { missing, text + "\nunknown=1", text + $"\n{key}=1",
                missing + $"\n{key}=2", missing + $"\n{key}=2147483648", lines,
                named + "\n" + version, text.Replace(version, "version=99"),
                text.Replace("outerLimit=1", ""), text.Replace("outerLimit=1", "outerLimit=0"),
                text.Replace("outerLimit=1", $"outerLimit={RidgeCapacity.Outer + 1}"),
                named.Replace("reactionTicks=0", ""), text + "\nattackStrength=6" })
                Require(!RidgeConfig.TryImportText(invalid, out _, out error) && error.Length > 0,
                    "Malformed Ridge settings were accepted or lacked an explanation");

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
                    var game=Scenario.Open(Arena.Ridge,Side.FarShore,Side.Custodians,null,false,checkedBoard,pairs.Count-1);
                    for(int seat=0;seat<RidgeCapacity.PairedSeats;seat++)
                    {
                        var start=game.View(seat);
                        Require(start.Units.Count(u=>u.Kind==Hull.Base && u.Seat==seat)==1 &&
                            checkedBoard.AcceptsHome(start.HomePad) && start.HomeFor(seat)==start.HomePad &&
                            start.Units.All(u=>u.Seat==seat) && start.HomeFor(1-start.Seat)<0,"vacant starts or hidden deployment");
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
                var running = Match(selected);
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
            Require(index == 183 && field.Group == "Crossings" && field.Live && field.Min == 1 &&
                field.Max == RidgeCapacity.Outer && field.Step == 1 && RidgeConfig.Standard.OuterLimit == field.Max,
                "Field construction limit must span the supported order range");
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
            Adjust(solo, index, field.Max);
            Require(solo.ConfigRevision == 2 && solo.View(0).Config.Equals(RidgeConfig.Standard) &&
                pvp.ConfigRevision == 0 && pvp.View(1).Config.OuterLimit == field.Max, "Bridge limit reset or isolation");
            Console.WriteLine("PASS outer limit reduced live and restored while paused, shared revisions, invalid, stale and PvP edits denied");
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
            var d = Match(setup, solo: true);
            var hq = Own(d, 0, Hull.Base);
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
            Console.WriteLine("PASS Ridge deposit budgets, paused AI, paid queue, new rates and custom capacity");
        }

        private static Duel AdminEconomy(RidgeConfig config, RidgeMap? survey=null)
        {
            var d=Scenario.Open(Arena.Ridge,Side.FarShore,Side.Custodians,config,solo:true,survey:survey);
            Require(d.Apply(0,Ready) && d.Apply(1,Ready) && d.AllActiveSeatsReady,"Timer fixture readiness");
            Order(d,0,Maneuver.Found,0,(int)WorksAction.Commission);
            return d;
        }

        private static void RidgeActiveTimers()
        {
            var d = AdminEconomy(CapacityRules(("startAlloy",160)));
            var opening=d.View(0);
            int node=RidgeLayout.HomeNode(opening.HomePad);
            int supply=opening.Remaining[node];
            int worker = Own(d, 0, Hull.Worker).Id;
            Order(d, 0, Maneuver.Gather, worker, node);
            Until(d, 240, () => Actor(d, 0, worker).WorkTicks == 1, "No final tick of first extraction");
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
            Order(d, 0, Maneuver.Pause, 0);
            Until(d, 360, () => Actor(d, 0, worker).WorkTicks > 0, "Next loading cycle never started");
            Require(Actor(d, 0, worker).WorkTicks == 59 && d.View(0).Stock == 168,
                "Second gather ignored new duration or first delivery paid incorrectly");
            Advance(d, 59);
            d.Step();
            Order(d, 0, Maneuver.Pause, 1);
            Adjust(d, GridField("yieldPercent"), 50);
            Require(Actor(d, 0, worker).Cargo == 12 && d.View(0).Remaining[node] == supply - 20 &&
                d.View(0).Stock == 168, "Next extraction ignored revised yield or cargo changed in transit");
            Order(d, 0, Maneuver.Pause, 0);
            Until(d, 180, () => d.View(0).Stock == 180, "Second load was not credited in full");

            d = AdminEconomy(CapacityRules(("startAlloy",160),("buildPercent",50),("Depot.alloy",110),("Depot.ticks",480)));
            int builder=Own(d,0,Hull.Worker).Id;
            var hq=Own(d,0,Hull.Base);
            Require(!d.Apply(0,new Directive(Maneuver.PlaceDepot,builder,hq.X,hq.Y)) && d.View(0).Stock==160,
                "Overlap admitted or charged before construction");
            var lot=LotPoint(d,0,builder,Hull.Depot,-1);
            Order(d,0,Maneuver.PlaceDepot,builder,lot.X,lot.Y);
            d.Step();
            Order(d, 0, Maneuver.Pause, 1);
            Adjust(d, GridField("buildPercent"), 200);
            Order(d, 0, Maneuver.Pause, 0);
            Until(d, 7500, () => d.View(0).Units.Any(u => u.Kind == Hull.Depot), "No depot foundation");
            var site = Own(d, 0, Hull.Depot);
            Order(d, 0, Maneuver.Pause, 1);
            Adjust(d, GridField("buildPercent"), 100);
            Order(d, 0, Maneuver.Pause, 0);
            Advance(d, site.BuildTicks - 1);
            Require(At(site,lot) && site.BuildTotal == 240 && site.BuildTicks == 239 && site.PaidAlloy == 110 &&
                Actor(d, 0, site.Id).BuildTicks == 1, "Foundation lost its quote during travel or building");
            d.Step();
            Require(Actor(d, 0, site.Id).Health == site.Maximum && d.View(0).Stock == 50,
                "Construction HP or payment changed with build time");
            Console.WriteLine("PASS Ridge extraction, carried yield and active construction across live edits");
        }

        private static void RidgeLastLoads()
        {
            // Both crews arrive together. Their two 60-alloy loads exceed
            // the remaining 100. Only extraction consumes the stock in the seam.
            // One home per grant class prevents private yield exchange with
            // another opening. Either actual assignment starts at exactly 100.
            var d = AdminEconomy(CapacityRules(("startAlloy",0),("west.home",100),("east.home",100),
                ("gatherTicks",15),("alloyLoad",60),("startingWorkers",2)),
                RidgeMap.Reference.WithCapacity(RidgeCapacity.PairedSeats));
            int node=RidgeLayout.HomeNode(d.View(0).HomePad);
            foreach (var u in d.View(0).Units.Where(c => c.Kind == Hull.Worker))
                Order(d, 0, Maneuver.Gather, u.Id, node);
            Until(d, 180, () => d.View(0).Units.Count(c => c.WorkTicks == 1) == 2,
                "Workers failed to reach a simultaneous extraction");
            Order(d, 0, Maneuver.Pause, 1);
            Adjust(d, GridField("alloyLoad"), 1);
            Require(d.View(0).Remaining[node] == 100, "Worker reservations depleted the seam prematurely");
            Order(d, 0, Maneuver.Step, 0);
            d.Step();
            var loaded = d.View(0);
            Require(loaded.Stock == 0 && loaded.Remaining[node] == 0 && loaded.Units
                .Where(c => c.State == Work.Return).Select(c => c.Cargo).OrderBy(n => n)
                .SequenceEqual(new[] { 40, 60 }), "Competing loads lost their quotes or overdrew the seam");
            Order(d, 0, Maneuver.Pause, 0);
            Until(d, 180, () => d.View(0).Stock > 0, "Concurrent loads never reached home");
            Require(d.View(0).Stock == 100, "Simultaneous delivery missed the partial load");
            Advance(d, 180);
            var final = d.View(0);
            Require(final.Stock == 100 && final.Remaining[node] == 0 && final.Units.All(c => c.Cargo == 0),
                "Exhausted seam or repeated unload generated new alloy");
            Console.WriteLine("PASS Ridge concurrent pickups retained quoted yield and delivered 60 + 40 once");
        }

        private static void RidgeSightAndFire()
        {
            // March both opening Guards from real settlements onto the surveyed
            // deck. Hold the sky fixed so only the Admin edits change sight.
            var d = OpenCrossingSettlement(Preset((11, 50), (GridField("weatherTicks"), 0)), solo: true);
            int west = Own(d, 0, Hull.Patrol).Id, east = Own(d, 1, Hull.Patrol).Id;
            var layout = d.View(0).Layout;
            // Space the Guards along the actual deck axis, including on a
            // sloping diagonal. Keep the same 12 m engagement envelope.
            int span = Enumerable.Range(0, layout.PublicCount).Where(layout.Open)
                .OrderByDescending(i => layout.Spans[i].Length).First();
            (int X, int Y) Station(int offset)
            {
                var deck = layout.Spans[span];
                int x = layout.SpanX(span) + (int)Math.Round(offset * deck.Cos);
                int y = (int)Math.Round(layout.SpanYAt(span, x));
                Require(layout.Open(span) && layout.TidalSupport(x, y, out int height) &&
                    height == layout.SpanDeckHeight(span, x) && height > RidgeCoast.Water &&
                    RidgeConvoy.Fits(layout, Hull.Patrol, x, y), $"No Guard deck on {layout.Code} at {(x, y)}");
                return (x, y);
            }
            var a = Station(-6000);
            var b = Station(6000);
            Require(layout.FireLine(a.X, a.Y, b.X, b.Y) && layout.FireLine(b.X, b.Y, a.X, a.Y),
                $"Obstructed Guard exchange on {layout.Code} at {a} and {b}");
            March(d, 0, west, a);
            March(d, 1, east, b);
            int approach = Math.Max(OrderedTravelTicks(d, 0, west, a), OrderedTravelTicks(d, 1, east, b));
            Until(d, approach + 3300, () => At(Actor(d, 0, west), a) && At(Actor(d, 1, east), b), "Guard approach");
            Order(d, 0, Maneuver.Pause, 1);
            var attack = new Directive(Maneuver.Attack, west, east);
            Require(!d.Apply(0, attack) && d.View(0).Units.All(c => c.Seat == 0),
                "Guard discovered a target beyond short sight");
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
            var shot = d.View(0).Events.Single(e => e.Source == east && e.Phase == RidgeEventPhase.Launch);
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
            Console.WriteLine("PASS Ridge sight, fog, retained events, targeted range, HP and live cooldowns");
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
            // Use a paid free foundation and send its crew home. Hold fire on
            // approach so a passing shot or a second target cannot satisfy the check.
            var cfg = CapacityRules(("startAlloy", 300), ("startRare", 40), ("sightPercent", 50),
                ("heavyYard", 0), ("progression", 0), ("weatherTicks", 0));
            var d = OpenCrossingSettlement(cfg, solo: true);
            var builder = Own(d, 1, Hull.Worker);
            var (lot, approach, gun) = CrossingDepot(d, builder.Id);
            Order(d, 1, Maneuver.PlaceDepot, builder.Id, lot.X, lot.Y);
            var claim = Actor(d, 1, builder.Id);
            Until(d, OrderedTravelTicks(d, 1, builder.Id, (claim.TargetX, claim.TargetY)) + 1000,
                () => Actor(d, 1, builder.Id).FoundationId > 0, "No exposed foundation");
            int target = Actor(d, 1, builder.Id).FoundationId;
            var site = Actor(d, 1, target);
            int paid = cfg.StartAlloy - cfg.Price(Hull.Depot);
            Require(site.Kind == Hull.Depot && site.BuildTicks > 0 && At(site, lot) && d.View(1).Stock == paid,
                "Missing paid depot foundation");
            Order(d, 1, Maneuver.Stop, builder.Id);
            March(d, 1, builder.Id, (builder.X, builder.Y));

            int hq = Own(d, 0, Hull.Base).Id;
            Scenario.Order(d, 0, new Directive(Maneuver.Rally, hq, approach.X, approach.Y, flags: OrderFlags.Exact));
            Order(d, 0, Maneuver.Train, hq, (int)Hull.Heavy);
            Advance(d, cfg.Duration(Hull.Heavy));
            int heavy = Own(d, 0, Hull.Heavy).Id;
            Order(d, 0, Maneuver.Stance, heavy, (int)FirePolicy.Hold);
            Until(d, OrderedTravelTicks(d, 0, heavy, approach) + 1000, () => At(Actor(d, 0, heavy), approach),
                "No heavy on the selected approach");
            March(d, 0, heavy, gun);
            Until(d, OrderedTravelTicks(d, 0, heavy, gun) + 1000, () => At(Actor(d, 0, heavy), gun),
                "Heavy failed to reach the exposed depot");
            var defender = d.View(1);
            Require(cfg.Fog && defender.Units.All(c => c.Id != heavy) && defender.Stock == paid &&
                Actor(d, 1, target).BuildTicks == site.BuildTicks && Actor(d, 1, target).Health == site.Health &&
                Actor(d, 0, target).Kind == Hull.Depot && defender.Events.All(e => e.Target != target),
                "Expected an unspotted heavy and an undamaged, stopped foundation");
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
            Console.WriteLine("PASS Ridge hidden shot stays redacted after fog is disabled");
        }
    }
}
