#nullable enable
using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading.Tasks;

namespace Crossing
{
    public static partial class DuelChecks
    {
        // Same seed, distinct public surveys. Reopen all after storing the
        // newer game to catch a reader rerolling terrain or sharing its cache.
        // Keep this small resume check with the save owner on survey changes.
        private static void SurveySaves(string folder,int seed,RidgeCombatRules combat)
        {
            var prior=RidgeMap.Generate(seed).WithFrontier(true,true).WithCoast().WithBights();
            var library=new MatchLibrary(folder);
            var games=new[]{prior,prior.WithRelief(),prior.WithCapes()}.Select(map=>
            {
                var game=new Duel(Arena.Ridge,Side.Custodians,Side.FarShore,solo:true,survey:map,combatRules:combat);
                using var record=game.Record(Duel.Rate,Duel.Rate,watch:true);
                Require(game.Apply(0,Ready) && game.Apply(1,Ready),"Survey save deployment");
                Advance(game,Duel.Rate);
                Order(game,0,Maneuver.Pause,1);
                Order(game,0,Maneuver.Step,0);
                var match=record.Capture();
                var entry=library.Store("Survey "+map.BoardVersion,match);
                return (game,map,match,entry);
            }).ToArray();
            Require(games.Select(row=>row.entry.Board).Distinct().Count()==games.Length,
                "Two surveys share one save identity");
            var reopened=new MatchLibrary(folder);
            foreach(var (game,map,match,entry) in games)
            {
                var loaded=reopened.Read(entry.Id);
                loaded.Verify();
                var cut=loaded.Open(loaded.EndTick,loaded.InputCount);
                var resumed=cut.Game;
                var bytes=loaded.Encode();
                Require(loaded.CombatRules==combat && cut.Game.CombatRules==combat &&
                    loaded.Fork(loaded.StartTick,0).CombatRules==combat &&
                    resumed.View(0).CombatRules==combat && resumed.View(1).CombatRules==combat &&
                    match.BufferedArchive(out _).SequenceEqual(bytes),
                    "Survey, compression or seek changed combat rules");
                // The simulation rule occupies the third Int32 in both
                // envelopes. Reject even a correctly digested mixed version.
                const int rulesOffset=2*sizeof(int);
                Require(BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(rulesOffset))==(int)combat,
                    "Envelope lost combat identity");
                foreach(int bad in new[]{0,257,combat==RidgeCombatRules.Original ? 2 : 1})
                {
                    byte[] mismatched=(byte[])bytes.Clone();
                    BinaryPrimitives.WriteInt32LittleEndian(mismatched.AsSpan(rulesOffset),bad);
                    int length=mismatched.Length-SHA256.HashSizeInBytes;
                    SHA256.HashData(mismatched.AsSpan(0,length)).CopyTo(mismatched,length);
                    RejectRecording(()=>RecordedMatch.Decode(mismatched),"mixed archive combat rules");
                }
                var state=game.SaveState();
                Require(Duel.RestoreState(state).CombatRules==combat,"Save lost immutable rules");
                BinaryPrimitives.WriteInt32LittleEndian(state.AsSpan(rulesOffset),257);
                RejectRecording(()=>Duel.RestoreState(state),"narrowed combat version");
                Require(entry.CanResume && entry.Board==map.Code && loaded.Seed==seed &&
                    loaded.Encode().SequenceEqual(match.Encode()) && cut.RestoredTick==game.Tick &&
                    resumed.View(0).Layout.SameSurvey(map.AtScale()) && resumed.StepPending,
                    "Saved survey, checkpoint or pending step changed");
                game.Step();
                resumed.Step();
                // Only the human seat connects over the solo lobby wire.
                Require(game.Tick==loaded.EndTick+1 && game.SaveState().SequenceEqual(resumed.SaveState()) &&
                    SeatPacket(resumed.View(0)).SequenceEqual(SeatPacket(game.View(0))) &&
                    ObservationBytes(resumed.View(1)).SequenceEqual(ObservationBytes(game.View(1))),
                    "Restored survey changed the next tick, player packet or bot observation");
            }
            Console.WriteLine($"PASS {combat} shared seed {seed}, isolated solo saves {string.Join(", ",games.Select(row=>row.map.Code))}");
        }

        // A quiet opening shares the preset, survey, seat and cursor.
        // Only simulation identity can distinguish the two issue sources.
        private static void CombatIssues(string folder)
        {
            var original=CaptureImpact(0,false);
            var district=ScenarioCommand.RecordDistrict(original.Encode());
            bool refused=false;
            try { ScenarioCommand.RecordDistrict(district.Encode()); }
            catch(InvalidDataException) { refused=true; }
            Require(refused,"District replay recycled as its own Original baseline");
            var old=original.Window(0,0,0,0);
            var next=district.Window(0,0,0,0);
            var library=new MatchLibrary(Path.Combine(folder,"issues"));
            static string Serialize(MatchIssue issue) => JsonSerializer.Serialize(issue,
                new JsonSerializerOptions { IncludeFields=true, IgnoreReadOnlyProperties=true });
            static MatchIssue Note(RecordedMatch source) => new MatchIssue(
                source.Open(source.EndTick,source.InputCount).Observe(0),0,Array.Empty<int>(),0,IssueTest.None,source.InputCount);
            foreach(var (source,other) in new[]{(old,next),(next,old)})
            {
                string id=library.StageIssue(source);
                var wrong=Note(other);
                Require(wrong.eventSerial==0 && Note(source).eventSerial==0,"Expected quiet issue controls");
                RejectRecording(()=>library.FinishIssue(id,wrong,Serialize),"quiet issue from another simulation");
                Require(wrong.sourceSha256=="" && wrong.finalFingerprint=="","Assigned a mismatched archive");
                library.FinishIssue(id,Note(source),Serialize);
            }
            static string Full(RecordedMatch source) =>
                RidgeWatchWorkload.ObservationHash(source.Fork(source.EndTick).AudienceView());
            Require(Full(old)!=Full(next),"Full Watch lost quiet simulation identity");

            // Reuse the paid, unstaged pilot to check the actual private export.
            var note=Note(district);
            string key=library.StageIssue(district);
            library.FinishIssue(key,note,Serialize);
            using var json=JsonDocument.Parse(File.ReadAllText(Path.Combine(folder,MatchLibrary.IssueFolder,key,"issue.json")));
            var fields=json.RootElement;
            Require(fields.GetProperty("simulation").GetInt32()==(int)RidgeCombatRules.District &&
                fields.GetProperty("events").EnumerateArray().Any(e=>e.GetProperty("outcome").GetString()=="ZeroHull" &&
                    e.GetProperty("damage").GetInt32()==0 && e.GetProperty("repaired").GetInt32()==0),
                "Issue lost the zero-hull contact or rules");
            var replay=district.Fork(district.EndTick);
            using var recent=JsonDocument.Parse(ScenarioFiles.Json(ScenarioFiles.Recent(district,replay)));
            Require(recent.RootElement.GetProperty("simulation").GetInt32()==fields.GetProperty("simulation").GetInt32() &&
                recent.RootElement.GetProperty("seats")[0].GetProperty("events").EnumerateArray()
                    .Any(e=>e.GetProperty("Outcome").GetString()=="ZeroHull"),"Failure diagnostics lost combat identity");
            var full=replay.AudienceView();
            var rows=full.Events.ToArray();
            int index=Array.FindIndex(rows,e=>e.Outcome==RidgeImpactOutcome.ZeroHull);
            Require(index>=0,"Missing zero-hull control");
            rows[index].Outcome=RidgeImpactOutcome.None;
            Require(RidgeWatchWorkload.ObservationHash(full)!=RidgeWatchWorkload.ObservationHash(full.WithEvents(rows)),
                "Full Watch ignored an outcome-only corruption");
            Console.WriteLine("PASS quiet cross-rules issue refusal, paid impact export and Full Watch identity");
        }

        internal static void CombatArchive()
        {
            var temporary=Directory.CreateTempSubdirectory("Crossing-CombatSave-");
            try
            {
                SurveySaves(Path.Combine(temporary.FullName,"district"),ScenarioRules.DefaultSeed,RidgeCombatRules.District);
                CombatIssues(temporary.FullName);
            }
            finally { temporary.Delete(true); }
            foreach(var mode in new[]{(RidgeCombatRules)0,(RidgeCombatRules)3,RidgeCombatRules.District})
            {
                try
                {
                    _=new Duel(Arena.Ridge,Side.Custodians,Side.FarShore,worldScale:false,combatRules:mode);
                    throw new Exception("Invalid rules reached an unscaled host");
                }
                catch(ArgumentException ex) when(ex.ParamName is "rules" or "combatRules") {}
            }
        }

        internal static void MatchLibraryChecks()
        {
            static void Reject<T>(Action action, string label) where T : Exception
            {
                try { action(); }
                catch (T) { return; }
                throw new InvalidOperationException("Library accepted " + label);
            }

            // macOS exposes its system temporary directory through /var.
            static string Physical(DirectoryInfo dir)
            {
                if (dir.LinkTarget != null) return dir.ResolveLinkTarget(true)!.FullName;
                return dir.Parent == null ? dir.FullName : Path.Combine(Physical(dir.Parent), dir.Name);
            }

            var temporary = Directory.CreateTempSubdirectory("Crossing-MatchLibrary-");
            try
            {
                string root = Physical(temporary);
                string folder = Path.Combine(root, "private", "matches");
                var library = new MatchLibrary(folder);
                Require(library.Folder == folder && library.List().Length == 0 && !Directory.Exists(folder),
                    "Opening an empty library created files");
                Reject<ArgumentException>(() => new MatchLibrary("local"), "relative folder");
                const int seed = 68231;
                SurveySaves(Path.Combine(root,"survey"),seed,RidgeCombatRules.Original);
                var live = new Duel(Arena.Ridge, Side.FarShore, Side.Custodians, solo:true,
                    survey:RidgeMap.Generate(seed).WithFrontier(true, true), deployments:7);
                using var recording = live.Record(30, 12, watch:true);
                Require(live.Apply(0, Ready), "Solo deployment");
                var waiting = recording.Capture();
                Require(live.Apply(1, Ready), "Opponent deployment");
                Advance(live, 71);
                Order(live, 0, Maneuver.Pause, 1);
                Order(live, 0, Maneuver.Step, 0);
                var saved = recording.Capture();
                foreach (string invalid in new[]{"", " ", " a", "a\r", "<b>Hidden", "a\u2028b", new string('a', MatchLibrary.TitleLimit+1)})
                    Reject<ArgumentException>(() => library.Store(invalid, saved), "invalid title");
                Reject<InvalidDataException>(() => library.Store("Waiting", waiting), "an unready save");
                Require(!Directory.Exists(folder), "Failed admission created library files");

                const string title = "Côte / ../solo";
                var writer = Task.Run(() => new MatchLibrary(folder).Store(title, saved));
                var first = library.Store(title, saved);
                var again = writer.GetAwaiter().GetResult();
                string FileFor(MatchEntry entry) => Directory.GetFiles(folder, entry.Id + ".*").Single();
                if (!OperatingSystem.IsWindows())
                {
                    const UnixFileMode owner = UnixFileMode.UserRead | UnixFileMode.UserWrite;
                    Require((File.GetUnixFileMode(folder) & ~(owner | UnixFileMode.UserExecute)) == 0 &&
                        (File.GetUnixFileMode(FileFor(first)) & ~owner) == 0, "Non-private match storage");
                }
                string original = FileFor(first);
                byte[] initial = File.ReadAllBytes(original);
                Require(first.Id != again.Id && first.Title == title && first.CreatedUtc.Kind == DateTimeKind.Utc &&
                    first.West == Side.FarShore && first.Board == live.BoardCode && first.StartTick == 0 &&
                    first.EndTick == live.Tick && first.CanWatch && first.CanWatchAll && first.CanResume && first.Error == "" &&
                    first.Solo && first.Winner == -1 && !Path.GetFileName(original).Contains("solo"),
                    "Lost solo summary, exposed the title in a path or reused an identifier");
                var reopened = new MatchLibrary(folder);
                var loaded = reopened.Read(first.Id);
                loaded.Verify();
                Require(loaded.Seed == seed && loaded.FinalFingerprint == saved.FinalFingerprint &&
                    loaded.Open(71).RestoredTick == 60, "Wrong checkpoint, seed or state after reopening");
                var resumed = loaded.Fork(loaded.EndTick);
                using var next = resumed.Continue(loaded);
                live.Step(); resumed.Step();
                Require(resumed.Tick == 72 && resumed.SaveState().SequenceEqual(live.SaveState()), "Pending step lost");
                Order(resumed, 0, Maneuver.Concede, 0);
                var soloEnd = reopened.Store("Complete", next.Capture());
                Require(!soloEnd.CanResume && soloEnd.CanWatch && soloEnd.Solo && soloEnd.Winner == 1,
                    "Finished solo allowed resume");
                var clip = reopened.Store("Clip", saved.Window(38, 70));
                Require(clip.StartTick == 38 && clip.EndTick == 70 && clip.CanResume, "Clip boundaries lost");

                var pair = new Duel(Arena.Ridge, Side.Custodians, Side.FarShore);
                using var both = pair.Record(10, 4, watch:true);
                Require(pair.Apply(0, Ready) && pair.Apply(1, Ready), "Pair deployment");
                Advance(pair, 12);
                var unfinished = both.Capture();
                Order(pair, 1, Maneuver.Concede, 0);
                var completed = reopened.Store("Paired", both.Capture());
                Require(!completed.CanResume && !completed.Solo && completed.Winner == 0 && completed.CanWatch,
                    "Incorrect completed multiplayer permissions");
                var solo = new Duel(Arena.Ridge, Side.Custodians, Side.FarShore, solo:true);
                using var blind = solo.Record();
                Require(solo.Apply(0, Ready) && solo.Apply(1, Ready), "Solo only");
                Advance(solo, 3);
                var plain = library.Store("Solo only", blind.Capture());
                Require(plain.CanResume && plain.CanWatch && !plain.CanWatchAll, "Seat-only report availability");
                Order(solo, 1, Maneuver.Concede, 0);
                var seats = library.Store("Finished seat reports", blind.Capture());
                Require(seats.CanWatch && !seats.CanWatchAll && !seats.CanResume, "Finished seat reports inaccessible");
                blind.Staged();
                var fixture = blind.Capture();
                using var inherited = fixture.Fork(3).Record();
                var early = new Duel(Arena.Ridge, Side.Custodians, Side.FarShore);
                using var dropped = early.Record();
                Require(early.Apply(0, Ready) && early.Apply(1, new Directive(Maneuver.Concede)), "Early departure");
                // Keep the envelope and checkpoint fingerprint valid so it
                // is the retired arena that disqualifies this recording.
                var foreign = RecordedMatch.Decode(saved.Encode());
                var opening = foreign.Marks[0];
                Duel.ReplaceArena(opening.State!, 1);
                foreign.Marks[0] = new MatchMark(opening.Tick, opening.Applied,
                    MatchRecording.Fingerprint(opening.State!), opening.State);

                string unrelated = Path.Combine(folder, "prior.sav");
                File.WriteAllBytes(unrelated, initial);
                File.WriteAllBytes(original + ".partial", initial[..9]);
                File.WriteAllBytes(Path.Combine(folder, "host-" + first.Id + ".rcm"), saved.Encode());
                File.WriteAllText(Path.Combine(folder, "nickname" + Path.GetExtension(original)), "unrelated");
                foreach (string id in new[]{"", ".", "..", first.Id + ".sav", "../" + first.Id,
                    Path.GetFileName(original), original, first.Id + "\0", new string('A',32)})
                    Reject<ArgumentException>(() => library.Read(id), "noncanonical id");
                var valid = reopened.List();
                Require(valid.Length == 7 && valid.All(row => row.Error == "") &&
                    valid.Select(row => row.CreatedUtc).SequenceEqual(valid.Select(row => row.CreatedUtc).OrderByDescending(d => d)),
                    "Incorrect menu ordering or unrelated save opened");
                foreach (var entry in valid)
                {
                    var match = new MatchLibrary(folder).Read(entry.Id);
                    match.Verify();
                    Require(entry.StartTick == match.StartTick && entry.EndTick == match.EndTick,
                        "Incorrect summary after reopening");
                }

                // Re-sign the outer header deliberately. A valid checksum is
                // insufficient to admit an ineligible or mislabelled match.
                string probe = FileFor(again);
                byte[] bytes = File.ReadAllBytes(probe);
                int size = BinaryPrimitives.ReadInt32LittleEndian(bytes);
                int start = 4 + size + SHA256.HashSizeInBytes;
                byte[] hash = SHA256.HashData(bytes.AsSpan(start));
                int digest = bytes.AsSpan(0, 4 + size).IndexOf(hash);
                Require(digest > 4, "Missing payload binding");
                void Sign(byte[] data) => SHA256.HashData(data.AsSpan(4, size), data.AsSpan(4 + size));
                void Replace(RecordedMatch record)
                {
                    byte[] body = record.Encode();
                    byte[] changed = bytes.Take(start).Concat(body).ToArray();
                    BinaryPrimitives.WriteInt32LittleEndian(changed.AsSpan(digest - 4), body.Length);
                    SHA256.HashData(body, changed.AsSpan(digest, SHA256.HashSizeInBytes));
                    Sign(changed);
                    File.WriteAllBytes(probe, changed);
                }
                var divergent = RecordedMatch.Decode(saved.Encode());
                divergent.Marks[^1].Hash[0] ^= 1;
                foreach (var denied in new[]{waiting, unfinished, dropped.Capture(), fixture, inherited.Capture(),
                    foreign, divergent})
                {
                    Reject<InvalidDataException>(() => library.Store("Invalid", denied), "ineligible match");
                    Replace(denied);
                    Reject<InvalidDataException>(() => library.Read(again.Id), "repackaged ineligible match");
                }
                Replace(both.Capture());
                Reject<InvalidDataException>(() => library.Read(again.Id), "valid body with inconsistent summary");
                byte[] altered = bytes.ToArray();
                altered[^1] ^= 1;
                File.WriteAllBytes(probe, altered);
                Require(reopened.List().Single(e => e.Id == again.Id).Error == "", "Menu loaded a match body");
                Reject<InvalidDataException>(() => library.Read(again.Id), "damaged body");
                void Damaged(byte[] bad, string cause)
                {
                    File.WriteAllBytes(probe, bad);
                    var rows = reopened.List();
                    var row = rows.Single(e => e.Id == again.Id);
                    Require(rows.Length == valid.Length && rows.Count(e => e.Error != "") == 1 &&
                        row.Error.Length > 0 && !row.CanWatch && !row.CanResume, "Bad menu for " + cause);
                    try { library.Read(again.Id); throw new Exception("Loaded " + cause); }
                    catch (Exception e) when (e is InvalidDataException or IOException) { }
                }
                Damaged(initial, "renamed entry");
                Damaged(bytes[..2], "truncated file");
                Damaged(bytes[..^1], "short payload");
                Damaged(bytes.Append((byte)0).ToArray(), "trailing bytes");
                altered = bytes.ToArray();
                BinaryPrimitives.WriteInt32LittleEndian(altered, int.MaxValue);
                Damaged(altered, "unbounded header");
                altered = bytes.ToArray();
                altered[4 + size] ^= 1;
                Damaged(altered, "broken summary checksum");
                altered = bytes.ToArray();
                altered[4 + size - 1] = 255;
                Sign(altered);
                Damaged(altered, "invalid title encoding");
                altered = bytes.ToArray();
                altered[8] ^= 1;
                Sign(altered);
                Damaged(altered, "unsupported library format");
                Require(library.List().Single(e => e.Id == again.Id).Error.Contains("Incompatible"),
                    "Compatibility error was obscured");
                File.WriteAllBytes(probe, bytes);
                if (!OperatingSystem.IsWindows())
                {
                    string target = Path.Combine(root, "elsewhere");
                    File.Move(probe, target);
                    File.CreateSymbolicLink(probe, target);
                    Reject<IOException>(() => library.Read(again.Id), "linked match file");
                    Require(reopened.List().Single(e => e.Id == again.Id).Error.Length != 0, "Listed linked file as playable");
                    File.Delete(probe);
                    File.Move(target, probe);
                    string alias = Path.Combine(root, "alias");
                    Directory.CreateSymbolicLink(alias, Path.GetDirectoryName(folder)!);
                    var indirect = new MatchLibrary(Path.Combine(alias, "matches"));
                    Reject<IOException>(() => indirect.List(), "linked ancestor while listing");
                    Reject<IOException>(() => indirect.Read(first.Id), "linked ancestor while reading");
                    Reject<IOException>(() => indirect.Store("Linked", saved), "linked ancestor while saving");
                    Reject<IOException>(() => new MatchLibrary(alias).List(), "linked folder");
                }
                Require(library.List().Length == valid.Length && File.ReadAllBytes(unrelated).SequenceEqual(initial) &&
                    File.ReadAllBytes(original).SequenceEqual(initial) && File.ReadAllBytes(original + ".partial").SequenceEqual(initial[..9]) &&
                    File.ReadAllBytes(probe).SequenceEqual(bytes), "Library removed or rewrote an existing file");
                // A private plan is metadata. It never becomes a simulated
                // action merely because a player saves, watches or reopens it.
                var draft = new PlanRow { Revision = live.ConfigRevision, Foundation = 4 };
                draft.Orders.Add(new Directive(Maneuver.March, 5, -81000, 2300));
                draft.Orders.Add(new Directive(Maneuver.March, 8, -84000, 2100));
                var copy = library.Store("In review", saved, new[] { draft });
                draft.Orders.Clear();
                var reopenedPlan = new MatchLibrary(folder).List().Single(e => e.Id == copy.Id).Draft.Single();
                Require(reopenedPlan.Foundation == 4 && reopenedPlan.Revision == live.ConfigRevision &&
                    reopenedPlan.Orders.Count == 2 && reopenedPlan.Orders[1].X == -84000 &&
                    reopenedPlan.Orders[0].Unit == 5 && reopened.Read(copy.Id).FinalFingerprint == saved.FinalFingerprint,
                    "Local plan changed recorded state or lost formation details");
                var rows = new[] { reopenedPlan };
                Reject<InvalidDataException>(() => library.Store("Not paused",saved.Window(31,35),rows),"unpaused draft");
                Reject<InvalidDataException>(() => library.Store("Finished",next.Capture(),rows),"finished draft");
                Reject<InvalidDataException>(() => PlanRow.Encode(Enumerable.Repeat(reopenedPlan,PlanRow.Limit+1).ToArray()),
                    "too many gestures");
                reopenedPlan.Revision++;
                Reject<InvalidDataException>(() => library.Store("Old rules",saved,rows),"stale revision");
                reopenedPlan.Revision--;
                reopenedPlan.Orders.Add(new Directive(Maneuver.Stop,8));
                Reject<InvalidDataException>(() => PlanRow.Encode(rows),"mixed actions");
                reopenedPlan.Orders.Clear();
                reopenedPlan.Orders.Add(new Directive(Maneuver.Concede));
                Reject<InvalidDataException>(() => PlanRow.Encode(rows),"hidden surrender");
                reopenedPlan.Orders.Clear();
                for(int i=0;i<RidgeCapacity.Command.Orders;i++) reopenedPlan.Orders.Add(new Directive(Maneuver.Stop,5+i));
                var encoded = PlanRow.Encode(rows);
                Require(PlanRow.Read(new BinaryReader(new MemoryStream(encoded))).Single().Orders.Count==RidgeCapacity.Command.Orders,
                    "maximum plan size");
                // Mutate the first action byte after the two counts,
                // revision and foundation, leaving the rest of the row intact.
                const int actionOffset = sizeof(byte) + 2 * sizeof(int) +
                    (RidgeCapacity.Command.Orders>PlanRow.CompactOrders ? sizeof(ushort) : sizeof(byte));
                Require(encoded[actionOffset]==(byte)Maneuver.Stop,"plan action offset");
                encoded[actionOffset]=(byte)Maneuver.Tune;
                Reject<InvalidDataException>(() => PlanRow.Read(new BinaryReader(new MemoryStream(encoded))),"invalid plan operation");
                reopenedPlan.Orders.Add(new Directive(Maneuver.Stop,4));
                Reject<InvalidDataException>(() => PlanRow.Encode(rows),"command budget");

                // Recreate the v1 envelope around the same body. Only the
                // absent draft count and library version differ.
                int slot = 4 + size - System.Text.Encoding.UTF8.GetByteCount(title) - 1;
                Require(bytes[slot]==0, "unexpected old save layout");
                byte[] legacy = bytes.Take(slot).Concat(bytes.Skip(slot+1)).ToArray();
                BinaryPrimitives.WriteInt32LittleEndian(legacy, size-1);
                BinaryPrimitives.WriteInt32LittleEndian(legacy.AsSpan(8),1);
                SHA256.HashData(legacy.AsSpan(4,size-1),legacy.AsSpan(3+size,SHA256.HashSizeInBytes));
                File.WriteAllBytes(probe, legacy);
                var retired = reopened.List().Single(e => e.Id == again.Id);
                Require(!retired.CanResume && !retired.CanWatch && retired.Error.Contains("Incompatible"),
                    "Offered a retired library format");
                Reject<InvalidDataException>(() => reopened.Read(again.Id), "retired library format");
                var imported = reopened.UpgradeCopy(again.Id, legacy, out byte[] converted);
                Require(converted.SequenceEqual(bytes) && imported.FinalFingerprint == saved.FinalFingerprint &&
                    File.ReadAllBytes(probe).SequenceEqual(legacy), "v1 save recovery");
                var current = File.ReadAllBytes(FileFor(copy));
                reopened.UpgradeCopy(copy.Id, current, out byte[] unchanged);
                Require(unchanged.SequenceEqual(current), "Current save upgrade changed a draft");
                Reject<InvalidDataException>(() => reopened.UpgradeCopy(first.Id, legacy, out _), "renamed old save");
                legacy[4+size-1] ^= 1;
                Reject<InvalidDataException>(() => reopened.UpgradeCopy(again.Id, legacy, out _), "bad old summary");
                legacy[4+size-1] ^= 1;
                legacy[^1] ^= 1;
                Reject<InvalidDataException>(() => reopened.UpgradeCopy(again.Id, legacy, out _), "bad old payload");
                Console.WriteLine("PASS offline v1 solo save, pending gestures, confirmation boundary and invalid draft rejection");
                Console.WriteLine($"PASS library {valid.Length} full replays, seed {seed}, board {first.Board}, " +
                    "resume, finished play, eligibility, integrity, version, path and retention checks");
            }
            finally { temporary.Delete(true); }
        }
    }
}
