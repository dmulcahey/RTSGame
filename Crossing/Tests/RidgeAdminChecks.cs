#nullable enable
using System;
using System.IO;
using System.Linq;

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
            int outer = GridField("outerLimit");
            var legacyDefaults = Preset((outer, 1)).ToArray();
            var draft = RidgeConfig.Default.ToArray();
            for (int i = 0; i < draft.Length; i++)
            {
                var field = RidgeConfig.Setting(i);
                draft[i] = field.Initial == field.Max ? field.Min : field.Max;
                if (field.Step > 1)
                    Require(!RidgeConfig.Default.TrySet(i, field.Min + 1, out _),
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
            const string old = "1,300,20,100,100,100,100,100,100,100,100";
            Require(RidgeConfig.TryParse(old, out var prior) && prior.Equals(Preset((0, 300), (1, 20), (outer, 1))) &&
                !RidgeConfig.TryParse(old + ",0", out _) && !RidgeConfig.TryParse("2" + old.Substring(1), out _),
                "Legacy migration changed new defaults or accepted a partial version");
            // Version 2 ended at Depot.ticks. Only complete old records get
            // the historical starting crews and AI settings on upgrade.
            const int v2Fields = 69;
            string version = $"version={RidgeConfig.Version}";
            string v2Values = string.Join(",", custom.Encode().Split(',').Skip(1).Take(v2Fields));
            string v2Lines = string.Join("\n", text.Split('\n')
                .Where(s => s.Length > 0 && s[0] != '#').Skip(1).Take(v2Fields).Reverse());
            string v2Text = "version=2\n" + v2Lines;
            int[] upgraded = draft.Take(v2Fields).Concat(new[] { 5, 3, 60, 5 }).Concat(legacyDefaults.Skip(73)).ToArray();
            const int v3Fields = 73;
            string shortV3 = "3," + string.Join(",", draft.Take(v3Fields));
            string textV3 = "version=3\n" + string.Join("\n", text.Split('\n')
                .Where(line => line.Length > 0 && line[0] != '#').Skip(1).Take(v3Fields));
            Require(RidgeConfig.TryParse(shortV3, out var upgraded3) &&
                RidgeConfig.TryImportText(textV3, out var named3, out _) && named3.Equals(upgraded3) &&
                upgraded3.ToArray().SequenceEqual(draft.Take(v3Fields).Concat(legacyDefaults.Skip(v3Fields))),
                "Existing encounter settings should survive the inland expansion");
            foreach(var (number,count) in new[]{(4,82),(5,102),(6,109),(7,124),(8,125),(9,149),(10,171),(11,183),(12,184),(13,187),(14,218)})
            {
                string compact=number+","+string.Join(",",draft.Take(count));
                string named="version="+number+"\n"+string.Join("\n",text.Split('\n')
                    .Where(line=>line.Length>0 && line[0]!='#').Skip(1).Take(count));
                Require(RidgeConfig.TryParse(compact,out var migrated) &&
                    RidgeConfig.TryImportText(named,out var converted,out _) && converted.Equals(migrated) &&
                    migrated.ToArray().SequenceEqual(draft.Take(count).Concat(legacyDefaults.Skip(count))),
                    $"v{number} failed migration");
            }
            Require(RidgeConfig.TryParse("2," + v2Values, out var oldValues) &&
                RidgeConfig.TryImportText(v2Text, out var oldText, out error) &&
                oldValues.ToArray().SequenceEqual(upgraded) && oldText.Equals(oldValues) &&
                RidgeConfig.TryParse(oldText.Encode(), out var restored) && restored.Equals(oldValues) &&
                !RidgeConfig.TryParse("2," + v2Values + ",1", out _) &&
                !RidgeConfig.TryParse(RidgeConfig.Version + "," + v2Values, out _),
                $"Ridge version 2 migration lost settings or misread the field count ({error})");
            string key = RidgeConfig.Setting(10).Key;
            string missing = string.Join("\n", text.Split('\n').Where(s => s.Split('=')[0].Trim() != key));
            foreach (string invalid in new[] { missing, text + "\nunknown=1", text + $"\n{key}=1",
                missing + $"\n{key}=2", missing + $"\n{key}=2147483648", text.Replace(version, "version=99"),
                text.Replace(version, "version=11"), text.Replace(version, "version=12"), text.Replace(version, "version=13"),
                text.Replace(version, "version=14"),
                text.Replace("outerLimit=1", ""),
                text.Replace("outerLimit=1", "outerLimit=0"), text.Replace("outerLimit=1", "outerLimit=3"),
                version + "\n" + v2Lines, v2Text + "\nstartingGuards=0", text + "\nattackStrength=6" })
                Require(!RidgeConfig.TryImportText(invalid, out _, out error) && error.Length > 0,
                    "Malformed Ridge settings were accepted or lacked an explanation");

            // A personal draft, the chosen default and named history have separate lifetimes.
            var root = Directory.CreateTempSubdirectory("RidgeAdminChecks-");
            try
            {
                string path = Path.Combine(root.FullName, "host");
                var local = new RidgePresets(path);
                var other = new RidgePresets(Path.Combine(root.FullName, "guest"));
                Require(local.TryBoot(out var boot, out error) && boot.Equals(RidgeConfig.Default) &&
                    local.TryReadEditable(out var template, out error) && template.Equals(boot),
                    $"First use failed ({error})");
                File.WriteAllText(local.EditablePath, v2Text);
                Require(local.TryReadEditable(out var migrated, out error) &&
                    migrated.ToArray().SequenceEqual(upgraded) && File.ReadAllText(local.EditablePath) == v2Text,
                    $"Reading an older Ridge draft changed it ({error})");
                File.WriteAllText(local.EditablePath, text);
                Require(local.TryReadEditable(out var read, out error) && read.Equals(custom),
                    $"Edited settings failed to load ({error})");
                Require(!local.TrySave("../invalid", read, out _, out _) &&
                    local.TrySave("Trial", read, out int first, out error) && first == 1 &&
                    local.TrySave("Trial", boot, out int second, out error) && second == 2 &&
                    local.TrySetDefault(read, out error), $"Named rules save failed ({error})");
                var reopened = new RidgePresets(path);
                var large=RidgeMap.Generate(615,false,4,extended:false).WithGap(26);
                var small=RidgeMap.Generate(973,true,3,extended:false).WithCapacity(4).WithGap(28);
                Require(large.Width==478 && small.Width==398 && large.Code!=small.Code &&
                    local.TrySaveBoard(large,out int l,out _) && l==1 &&
                    local.TrySaveBoard(small,out int s,out _) && s==2 &&
                    reopened.TryBoard(1,out int total,out var same,out _) && total==2 &&
                    reopened.TryBoard(0,out _,out var nextBoard,out _) &&
                    same.Blueprint()==large.Blueprint() && nextBoard.Blueprint()==small.Blueprint() &&
                    same.GapMetres==26 && same.Code==large.Code && nextBoard.GapMetres==28 && nextBoard.Code==small.Code &&
                    !other.TryBoard(1,out _,out _,out _),"map identities persisted across sessions");
                var legacy=large.Blueprint(true);
                Require(RidgeMap.TryBlueprint(legacy,out var convertedBoard) && convertedBoard.Blueprint()==large.Blueprint() &&
                    convertedBoard.Capacity==6 && !RidgeMap.TryBlueprint(legacy.Replace("4,2,0,","4,3,0,"),out _),"v4 migration");
                var approvals=new System.Collections.Generic.HashSet<int>();
                for(int count=2;count<=6;count++)
                {
                    var rated=large.WithCapacity(count);
                    Require(RidgeMap.TryBlueprint(rated.Blueprint(),out var checkedBoard) && checkedBoard.Capacity==count &&
                        checkedBoard.Slots(0)+checkedBoard.Slots(1)==count && approvals.Add(checkedBoard.Agreement(RidgeConfig.Default)),
                        "capacity agreement");
                    for(int bank=0;bank<2;bank++)
                    {
                        var possible=new System.Collections.Generic.HashSet<int>();
                        for(int r=0;r<6;r++)
                        {
                            var slots=Enumerable.Range(0,checkedBoard.Slots(bank)).Select(slot => checkedBoard.StartBasin(bank,slot,r)).ToArray();
                            Require(slots.Distinct().Count()==slots.Length && slots.All(i=>i>=0&&i<3),"duplicate or missing basin");
                            possible.Add(slots[0]);
                        }
                        Require(possible.Count==3,"private start inference");
                    }
                    var game=Scenario.Open(Arena.Ridge,Side.FarShore,Side.Custodians,null,false,checkedBoard,5);
                    for(int seat=0;seat<2;seat++)
                    {
                        var start=game.View(seat);
                        Require(start.Units.Count(u=>u.Kind==Hull.Base && u.Seat==seat)==1 &&
                            start.Units.All(u=>u.Seat==seat) && start.HomeFor(1-start.Seat)<0,"vacant starts or hidden deployment");
                    }
                }
                Console.WriteLine("PASS two participants on 2–6 start maps, distinct reservations, unused starts, private draws, agreement, v4 migration");
                var content=large.Blueprint().Split(',');
                foreach(int n in new[]{0,1,2,64,65})
                {
                    string[] invalid=(string[])content.Clone();
                    invalid[n]=n==1?"1":"99999";
                    Require(!RidgeMap.TryBlueprint(string.Join(",",invalid),out _),"invalid board accepted");
                }
                Require(!RidgeMap.TryBlueprint("5,7,"+string.Join(",",content.Skip(2)),out _) && !RidgeMap.TryBlueprint(large.Blueprint()+",0",out _) &&
                    !RidgeMap.TryBlueprint("1,2",out _) && !large.Resite(14000,4,false,out _) &&
                    !large.Resite(0,5,false,out _),"unbounded station or invalid geometry");
                File.AppendAllText(Path.Combine(path,"Boards","00000002.txt"),"bad");
                Require(!reopened.TryBoard(2,out _,out _,out _) && reopened.TryBoard(1,out _,out _,out _),
                    "damaged board accepted or earlier copy lost");
                Console.WriteLine($"PASS saved boards {large.Code} {large.Width}m and {small.Code} {small.Width}m. Reopened geometry, duplicate slot isolation, invalid capacity and malformed board rejection.");
                Require(reopened.TryBoot(out var selected, out error) && selected.Equals(custom) &&
                    other.TryBoot(out var untouched, out error) && untouched.Equals(boot) &&
                    reopened.TryRead(1, out int last, out var title, out var original, out error) &&
                    last == 2 && title == "Trial" && original.Equals(custom) &&
                    reopened.TryRead(0, out _, out _, out var latest, out error) && latest.Equals(boot),
                    $"History lost or defaults crossed profiles ({error})");
                var running = Match(selected);
                Require(reopened.TryResetDefault(out error) && reopened.TryBoot(out var reset, out error) &&
                    reset.Equals(boot) && File.ReadAllText(reopened.EditablePath) == text &&
                    running.View(0).Config.Equals(custom), $"Reset changed draft or active rules ({error})");
                File.WriteAllText(reopened.EditablePath, "#" + new string('a', RidgeConfig.MaxTextLength) + "\n" + text);
                File.AppendAllText(Path.Combine(path, "00000001.txt"), "\n# checksum changed");
                File.WriteAllText(Path.Combine(path, "default.txt"), missing);
                Require(!reopened.TryReadEditable(out _, out _) &&
                    !reopened.TryBoot(out _, out _) &&
                    !reopened.TryRead(1, out _, out _, out _, out _) &&
                    reopened.TryRead(2, out _, out _, out var intact, out _) && intact.Equals(boot),
                    "Oversize draft or damaged revision was silently accepted or damaged a later revision");
            }
            finally { root.Delete(recursive: true); }
            Console.WriteLine($"PASS Ridge {draft.Length} fields, maxima, v1–v14 migration, validation, private defaults and history");
        }

        private static void RidgeOuterEdits()
        {
            int index = GridField("outerLimit");
            var field = RidgeConfig.Setting(index);
            Require(index == 183 && field.Group == "Crossings" && field.Live && field.Min == 1 &&
                field.Max == 2 && field.Step == 1 && RidgeConfig.Default.OuterLimit == 2,
                "Outer bridge limit must be a live global 1–2 control, initially both sites");
            var lower = new Directive(Maneuver.Tune, index, 1, 0);
            var map = RidgeMap.Generate(68231, false).WithFrontier(true, true).WithWilds();
            Duel Start(bool local)
            {
                var game = Scenario.Open(Arena.Ridge, Side.FarShore, Side.Custodians, RidgeConfig.Default, local, map, worldScale: false);
                Require(game.Apply(0, Ready) && game.Apply(1, Ready), "Outer bridge setup");
                game.Step();
                return game;
            }
            var solo = Start(true);
            var pvp = Start(false);
            Require(!pvp.Apply(0, lower) && !pvp.Apply(1, lower) && !solo.Apply(1, lower) &&
                !solo.Apply(0, new Directive(Maneuver.Tune, index, 0, 0)) &&
                !solo.Apply(0, new Directive(Maneuver.Tune, index, 3, 0)) &&
                solo.ConfigRevision == 0, "Unauthorized or invalid bridge limit");
            Adjust(solo, index, 1);
            Require(solo.View(0).Config.OuterLimit == 1 &&
                !solo.Apply(0, new Directive(Maneuver.Tune, index, 2, 0)), "Stale bridge limit revision");
            Order(solo, 0, Maneuver.Pause, 1);
            Adjust(solo, index, 2);
            Require(solo.ConfigRevision == 2 && solo.View(0).Config.Equals(RidgeConfig.Default) &&
                pvp.ConfigRevision == 0 && pvp.View(1).Config.OuterLimit == 2, "Bridge limit reset or isolation");
            Console.WriteLine("PASS outer limit 2 to 1 live and 1 to 2 paused, shared revisions, invalid, stale and PvP edits denied");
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
            var setup = Preset((0, 800), (1, 80), (10, 0), (12, 700), (13, 600), (14, 80),
                (15, 500), (16, 400), (17, 60), (18, 12), (19, 2),
                (49, 60), (50, 300), (51, 90), (53, 19), (73, 1200), (74, 340), (75, 1400), (76, 480), (80, 0), (97, 0));
            var d = Match(setup, solo: true);
            var hq = Own(d, 0, Hull.Base);
            Order(d, 0, Maneuver.Train, hq.Id, (int)Hull.Heavy);
            Order(d, 0, Maneuver.Train, hq.Id, (int)Hull.Patrol);
            var third = new Directive(Maneuver.Train, hq.Id, (int)Hull.Worker);
            var guest = d.View(1);
            Require(guest.Remaining.SequenceEqual(new[] { 700, 600, 80, 500, 400, 60, 1200, 340, 1400, 480, 0, 0, 0, 0 }) &&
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
            Console.WriteLine("PASS Ridge ten active deposits, paused AI, paid queue, new rates and custom capacity");
        }

        private static void RidgeActiveTimers()
        {
            var d = Match(Preset((0, 160)), solo: true);
            int worker = Own(d, 0, Hull.Worker).Id;
            Order(d, 0, Maneuver.Gather, worker, 0);
            Until(d, 240, () => Actor(d, 0, worker).WorkTicks == 1, "No final tick of first extraction");
            Order(d, 0, Maneuver.Pause, 1);
            Adjust(d, 2, 50);
            Adjust(d, 3, 150);
            d.Step();
            Require(Actor(d, 0, worker).WorkTicks == 1 && d.View(0).Remaining[0] == d.Config.Deposit(0),
                "Paused edits advanced or reset the active extraction");
            Order(d, 0, Maneuver.Step, 0);
            d.Step();
            Require(Actor(d, 0, worker).Cargo == 8 && d.View(0).Remaining[0] == d.Config.Deposit(0) - 8 &&
                d.View(0).Stock == 160, "Last-tick edit altered the original load or paid before delivery");
            Order(d, 0, Maneuver.Pause, 0);
            Until(d, 360, () => Actor(d, 0, worker).WorkTicks > 0, "Next loading cycle never started");
            Require(Actor(d, 0, worker).WorkTicks == 59 && d.View(0).Stock == 168,
                "Second gather ignored new duration or first delivery paid incorrectly");
            Advance(d, 59);
            d.Step();
            Order(d, 0, Maneuver.Pause, 1);
            Adjust(d, 3, 50);
            Require(Actor(d, 0, worker).Cargo == 12 && d.View(0).Remaining[0] == d.Config.Deposit(0) - 20 &&
                d.View(0).Stock == 168, "Next extraction ignored revised yield or cargo changed in transit");
            Order(d, 0, Maneuver.Pause, 0);
            Until(d, 180, () => d.View(0).Stock == 180, "Second load was not credited in full");

            d = Match(Preset((0, 160), (5, 50), (67, 110), (68, 480)), solo: true);
            Order(d, 0, Maneuver.Build, Own(d, 0, Hull.Worker).Id, 1, (int)Hull.Depot);
            d.Step();
            Order(d, 0, Maneuver.Pause, 1);
            Adjust(d, 5, 200);
            Order(d, 0, Maneuver.Pause, 0);
            Until(d, 7500, () => d.View(0).Units.Any(u => u.Kind == Hull.Depot), "No depot foundation");
            var site = Own(d, 0, Hull.Depot);
            Order(d, 0, Maneuver.Pause, 1);
            Adjust(d, 5, 100);
            Order(d, 0, Maneuver.Pause, 0);
            Advance(d, site.BuildTicks - 1);
            Require(site.BuildTotal == 240 && site.BuildTicks == 239 && site.PaidAlloy == 110 &&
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
            var d = Match(Preset((0, 0), (12, 100), (26, 15), (27, 60), (69, 2)), solo: true);
            foreach (var u in d.View(0).Units.Where(c => c.Kind == Hull.Worker))
                Order(d, 0, Maneuver.Gather, u.Id, 0);
            Until(d, 180, () => d.View(0).Units.Count(c => c.WorkTicks == 1) == 2,
                "Workers failed to reach a simultaneous extraction");
            Order(d, 0, Maneuver.Pause, 1);
            Adjust(d, 27, 1);
            Require(d.View(0).Remaining[0] == 100, "Worker reservations depleted the seam prematurely");
            Order(d, 0, Maneuver.Step, 0);
            d.Step();
            var loaded = d.View(0);
            Require(loaded.Stock == 0 && loaded.Remaining[0] == 0 && loaded.Units
                .Where(c => c.State == Work.Return).Select(c => c.Cargo).OrderBy(n => n)
                .SequenceEqual(new[] { 40, 60 }), "Competing loads lost their quotes or overdrew the seam");
            Order(d, 0, Maneuver.Pause, 0);
            Until(d, 180, () => d.View(0).Stock > 0, "Concurrent loads never reached home");
            Require(d.View(0).Stock == 100, "Simultaneous delivery missed the partial load");
            Advance(d, 180);
            var final = d.View(0);
            Require(final.Stock == 100 && final.Remaining[0] == 0 && final.Units.All(c => c.Cargo == 0),
                "Exhausted seam or repeated unload generated new alloy");
            Console.WriteLine("PASS Ridge concurrent pickups retained quoted yield and delivered 60 + 40 once");
        }

        private static void RidgeSightAndFire()
        {
            var d = Match(Preset((11, 50)), solo: true);
            int west = Own(d, 0, Hull.Patrol).Id, east = Own(d, 1, Hull.Patrol).Id;
            var a = (RidgeLayout.OriginX - 6000, RidgeLayout.SouthY);
            var b = (RidgeLayout.OriginX + 6000, RidgeLayout.SouthY);
            March(d, 0, west, a);
            March(d, 1, east, b);
            Until(d, 3300, () => At(Actor(d, 0, west), a) && At(Actor(d, 1, east), b), "Guard approach");
            Order(d, 0, Maneuver.Pause, 1);
            var attack = new Directive(Maneuver.Attack, west, east);
            Require(!d.Apply(0, attack) && d.View(0).Units.All(c => c.Seat == 0),
                "Guard discovered a target beyond short sight");
            Adjust(d, 10, 0);
            Require(d.View(0).Units.Any(c => c.Seat == 1 && c.Kind == Hull.Base) &&
                d.View(1).Remaining.All(n => n >= 0), "Fog override failed to reveal both banks");
            Adjust(d, 10, 1);
            Adjust(d, 11, 100);
            Require(Actor(d, 0, east).X == b.Item1 && d.View(0).Remaining[3] < 0,
                "Sight failed to reveal the guard alone");
            Order(d, 0, Maneuver.Step, 0);
            d.Step();
            Require(d.View(0).Events.Length == 0, "Guards fired beyond standard weapon range");
            Adjust(d, 21, 150);
            Require(d.Apply(0, attack), "Visible guard could not be targeted");
            Order(d, 0, Maneuver.Step, 0);
            d.Step();
            var shot = d.View(0).Events.Single(e => e.Source == east);
            var hit = Actor(d, 0, west);
            Require(shot.Target == west && shot.Tick == d.Tick && shot.Damage == 5 &&
                hit.Health == 115 && Actor(d, 1, east).Health == 115, "Extended-range volley");
            Adjust(d, 11, 50);
            var hidden = Actor(d, 0, west);
            var prior = d.View(0).Events.Single(e => e.Serial == shot.Serial);
            var concealed = d.View(0);
            Require(concealed.Paused && concealed.Tick == shot.Tick && concealed.EffectsThrough >= shot.Serial &&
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
            Advance(d, 29);
            Require(Actor(d, 0, west).Health == 173, "Active cooldown was shortened");
            d.Step();
            Require(Actor(d, 0, west).Health == 161, "Next shot ignored revised damage");
            Advance(d, 11);
            Require(Actor(d, 0, west).Health == 161, "Second cooldown was shortened twice");
            d.Step();
            Require(Actor(d, 0, west).Health == 149, "Next cooldown ignored fire rate");
            Console.WriteLine("PASS Ridge sight, fog, retained events, targeted range, HP and live cooldowns");
        }

        private static void RidgeHiddenShot()
        {
            // A stopped foundation cannot spot its attacker. This northern
            // approach puts the heavy within 9.5 m of it but outside guard sight.
            var d = Match(Preset((0, 300), (1, 40), (11, 50), (80, 0), (97, 0), (GridField("weatherTicks"), 0)), solo: true);
            int builder = Own(d, 1, Hull.Worker).Id;
            Order(d, 1, Maneuver.Build, builder, 4, (int)Hull.Depot);
            Until(d, 7500, () => d.View(1).Units.Any(u => u.Kind == Hull.Depot), "No exposed foundation");
            int target = Own(d, 1, Hull.Depot).Id;
            Order(d, 1, Maneuver.Stop, builder);
            int heavy = RecruitHeavy(d, 0);
            Until(d, 7500, () => At(Actor(d, 0, heavy), Shelf(0)), "No heavy on northern approach");
            March(d, 0, heavy, (23500, -19000));
            Until(d, 1700, () => d.View(1).Events.Any(e => e.Target == target), "No hit on exposed foundation");
            var hit = d.View(1).Events.Single(e => e.Target == target);
            Require(hit.Source == -1 && hit.X == hit.TX && hit.Y == hit.TY &&
                d.View(0).Events.Any(e => e.Source == heavy && e.Target == target), "Hidden shooter disclosed");
            Order(d, 0, Maneuver.Pause, 1);
            Adjust(d, 10, 0);
            var retained = d.View(1).Events.Single(e => e.Serial == hit.Serial);
            Require(Actor(d, 1, heavy).Seat == 0 && retained.Source == -1 &&
                retained.X == hit.X && retained.Y == hit.Y, "Fog edit exposed a past hidden origin");
            Console.WriteLine("PASS Ridge hidden shot stays redacted after fog is disabled");
        }
    }
}
