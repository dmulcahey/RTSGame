#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace Crossing
{
    public static partial class DuelChecks
    {
        // Fresh policies can take over human seats in an explicit order.
        // A retired seat must not observe, issue commands or consume a turn.
        private static void CheckScenarioControllers(RecordedMatch source)
        {
            var fresh = source.Fork(0, 0);
            foreach (var invalid in new[] { new[] { 1, 1 }, new[] { 1, fresh.SeatCount } })
            {
                long before = fresh.Operation;
                try { fresh.ThinkSelectedControllers(invalid); throw new Exception("Invalid controller list"); }
                catch (ArgumentException e) when (e.ParamName == "seats") { }
                Require(fresh.Operation == before, "A bad list partially committed a participant");
            }
            var game = source.Fork(1);
            Require(game.Apply(0, new Directive(Maneuver.Concede)) && !game.InPlay(0),
                "Expected a retired seat in the scenario controller cut");
            using var journal = game.Record();
            var opening = journal.Capture();
            int[] selected = { 3, 0, 1 };
            int[] expected = { 3, 1 };
            var views = game.CheckControllerCut(() => ScenarioScript.Advance(game, selected));
            Require(views.Select(v => v.Seat).SequenceEqual(expected), "Wrong scenario planner inputs");
            var result = journal.Capture();
            var branch = ScenarioCommand.Branch(opening, 1, 0, 1, "3,0,1");
            const string script = @"{""version"":3,""tick"":1,""ai"":[3,0,1],
                ""steps"":[{""advance"":1},{""expect"":{""view.SeatCount"":4}}]}";
            var scripted = ScenarioScript.Run(script, opening);
            foreach (var history in new[] { result, branch, scripted })
            {
                history.Verify();
                Require(history.FinalFingerprint == result.FinalFingerprint &&
                    history.Inputs.Where(i => i.Origin == InputOrigin.Decision).Select(i => i.Seat).SequenceEqual(expected) &&
                    history.Inputs.Where(i => i.Origin == InputOrigin.Controller && i.Accepted)
                        .Select(i => i.Seat).Distinct().SequenceEqual(expected),
                    "Scenario controllers lost the requested order or drove an ineligible seat");
            }
            Require(ScenarioCommand.Branch(opening, 1, 0, 1, "none").InputCount == 0,
                "An empty controller selection issued commands");
        }

        internal static void RosterReplayTools()
        {
            var game = MatchFixtures.Create(4);
            using var recorder = game.Record(2, 1, watch:true);
            CommitRoster(game);
            int last = game.SeatCount - 1;
            var lead = game.View(last).Units.Single(c => c.Seat == last && c.Kind == Hull.Lead);
            game.Step();
            var source = recorder.Capture();
            Require(game.SameFixture(source.Fork(game.Tick)), "Roster fixture did not survive reconstruction");

            var area = Directory.CreateTempSubdirectory("crossing-roster-");
            string path = Path.Combine(area.FullName, "roster.rcm");
            ScenarioFiles.Save(path, source.Encode());
            static JsonElement Query(string? refusal, params string[] args)
            {
                var stdout = Console.Out;
                var stderr = Console.Error;
                using var text = new StringWriter();
                using var error = new StringWriter();
                int code;
                try
                {
                    Console.SetOut(text);
                    Console.SetError(error);
                    code = ScenarioCommand.Run(args);
                }
                finally { Console.SetOut(stdout); Console.SetError(stderr); }
                Require(code == (refusal == null ? 0 : 2), $"Unexpected replay result for {args[0]}: {error}");
                if (refusal != null)
                {
                    Require(text.ToString().Length == 0 && error.ToString().Contains(refusal, StringComparison.OrdinalIgnoreCase),
                        $"{args[0]} produced output or failed for a different reason. Expected {refusal}, got {error}");
                    return default;
                }
                return JsonSerializer.Deserialize<JsonElement>(text.ToString());
            }

            // The recorder must reject old survey and combat selectors before
            // creating output. Launch speed still applies in both live modes.
            string launch = Path.Combine(area.FullName, "launch.rcm");
            foreach (string option in new[]{"--folds", "--grounded"})
                Query("Unexpected option " + option, "record", "--output", launch, option, "1");
            var speed = Duel.GuardProjectileSpeed;
            Query("guardProjectileSpeed", "record", "--output", launch, "--guard-projectile-speed",
                (speed.Max+1).ToString(), "--ticks", "0");
            Require(!File.Exists(launch), "Rejected launch created a recording");
            foreach (bool solo in new[] {false, true})
            {
                string file = solo ? launch : Path.Combine(area.FullName, "watch.rcm");
                var result = Query(null, "record", "--output", file, "--solo", solo ? "1" : "0",
                    "--guard-projectile-speed", speed.Max.ToString(), "--ticks", "0");
                var restored = RecordedMatch.Read(ScenarioFiles.Read(file)).Fork(0);
                Require(result.GetProperty("guardSpeedMmPerSecond").GetInt32() == speed.Max &&
                    restored.GuardSpeedMmPerSecond == speed.Max && restored.Solo == solo && restored.CanWatch == !solo,
                    "Guard launch speed or audience lost in recording");
            }

            // Perspective-only inspection omits selectors. Empty actor maps fail.
            const string lens = @"{""version"":3,""tick"":1,""perspective"":3,""steps"":[{""expect"":{""view.Tick"":1}}]}";
            RejectRecording(() => ScenarioScript.Opening(lens.Replace(@"""steps""", @"""actors"":{},""steps""")),
                "an empty actor selector object");
            string casePath = Path.Combine(area.FullName, "lens.json");
            File.WriteAllText(casePath, lens);
            var cursor = Query(null, "replay", path, "--case", casePath).GetProperty("cursor");
            Require(cursor.GetProperty("pov").GetInt32() == last && !cursor.GetProperty("actors").EnumerateObject().Any(),
                "Perspective-only replay selected actors or changed seat");

            var summary = Query(null, "verify", path);
            var participants = summary.GetProperty("participants");
            Require(!summary.GetProperty("paired").GetBoolean() && participants.GetArrayLength() == game.SeatCount &&
                summary.GetProperty("StartDraw").ValueKind == JsonValueKind.Null &&
                game.Deployment != null, "Missing roster or unexpected paired draw in summary");
            for (int seat = 0; seat < game.SeatCount; seat++)
            {
                var member = game.Participants[seat];
                var assigned = game.Deployment![seat];
                var item = participants[seat];
                Require(item.GetProperty("Id").GetInt32() == member.Id &&
                    item.GetProperty("Team").GetInt32() == member.Team &&
                    item.GetProperty("faction").GetString() == member.Faction.ToString() &&
                    item.GetProperty("controller").GetString() == member.Controller.ToString() &&
                    item.GetProperty("Neutral").GetInt32() == member.Neutral &&
                    item.GetProperty("Sight").GetInt32() == member.Sight &&
                    item.GetProperty("Control").GetInt32() == member.Control &&
                    item.GetProperty("Pad").GetInt32() == assigned.Pad &&
                    item.GetProperty("X").GetInt32() == assigned.X &&
                    item.GetProperty("Y").GetInt32() == assigned.Y &&
                    item.GetProperty("Heading").GetInt32() == assigned.Heading,
                    $"Missing roster identity or deployment for seat {seat}");
            }
            var recent = Query(null, "replay", path).GetProperty("observations");
            Require(recent.GetProperty("seats")[last].GetProperty("seat").GetInt32() == last &&
                recent.GetProperty("ActiveMask").GetInt32() == game.ActiveMask, "Recent report lost a participant");
            var work = Query(null, "replay", path, "--work-from", "1", "--seat", "3");
            Require(work.GetProperty("outputs").GetProperty("final").GetString() == source.FinalFingerprint &&
                work.GetProperty("seek").GetProperty("suffix").GetProperty("ticks").GetInt32() == 1 &&
                work.GetProperty("windowMarks").GetInt32() == 1,
                "Last-seat workload failed to reach the recording endpoint");
            // One bounded CLI query distinguishes a decoded opening from
            // its warm fork without treating a public checkpoint as a load.
            var endpoint = Query(null, "replay", path, "--work-from", "2", "--seat", "3", "--sample-forks", "1");
            var cold = endpoint.GetProperty("seek");
            var warm = endpoint.GetProperty("allocations").GetProperty("seeks")[0];
            var expectedView = ScenarioFiles.Hash(System.Security.Cryptography.SHA256.HashData(SeatPacket(game.View(last))));
            Require(endpoint.GetProperty("outputs").GetProperty("views").GetString() == expectedView &&
                endpoint.GetProperty("catchupTicks").GetInt32() == game.Tick &&
                endpoint.GetProperty("catchupInputs").GetInt32() == source.InputCount &&
                cold.GetProperty("loadedTick").GetInt32() == source.StartTick &&
                cold.GetProperty("loadedApplied").GetInt32() == 0 &&
                cold.GetProperty("checkpointTick").GetInt32() == game.Tick &&
                cold.GetProperty("checkpointApplied").GetInt32() == source.InputCount &&
                cold.GetProperty("validation").GetProperty("marks").GetInt32() == source.FingerprintCount &&
                warm.GetProperty("loadedTick").GetInt32() == game.Tick &&
                warm.GetProperty("loadedApplied").GetInt32() == source.InputCount &&
                warm.GetProperty("validation").GetProperty("marks").GetInt32() == 1 &&
                warm.GetProperty("validation").GetProperty("ticks").GetInt32() == 0,
                "Cold replay or sampled fork lost a private report, checkpoint validation or actual load");
            var why = Query(null, "replay", path, "--why", lead.Id.ToString(), "--field", "Health", "--seat", "3");
            Require(why.GetProperty("seat").GetInt32() == last && !why.TryGetProperty("observations", out _) &&
                !why.TryGetProperty("seek", out _) && !why.TryGetProperty("restoredBytes", out _),
                "Scoped replay included private reports");
            Query("seat", "replay", path, "--work-from", "1", "--seat", "4");
            Query("seat", "replay", path, "--why", lead.Id.ToString(), "--field", "Health", "--seat", "4");

            string fork = Path.Combine(area.FullName, "fork.rcm");
            foreach (string policy in new[] { "both", "east", "west", "3,3", "4" })
                Query("seat", "fork", path, "--at", "1", "--ai", policy, "--output", fork);
            Query(null, "fork", path, "--at", "1", "--ticks", "1", "--ai", "3", "--output", fork);
            var branch = RecordedMatch.Read(ScenarioFiles.Read(fork));
            Require(branch.EndTick == game.Tick && branch.InputCount > 0 && branch.Inputs.All(i => i.Seat == last),
                "Fresh branch drove a different participant");
            var all = ScenarioCommand.Branch(source, 1, -1, 1, "all");
            all.Verify();
            Require(all.EndTick == game.Tick, "All-seat branch did not advance");
            CheckScenarioControllers(source);

            const string script = @"{""version"":3,""tick"":1,""perspective"":3,""ai"":[0,1,2,3],
                 ""actors"":{""lead"":{""kind"":""Lead"",""seat"":3}},
                 ""steps"":[{""expect"":{""lead.Seat"":3,""count.3.Lead"":1,""view.SeatCount"":4}},
                          {""order"":{""seat"":3,""unit"":""lead"",""action"":""Stop""}},
                          {""perspective"":2},{""expect"":{""view.Seat"":2}}]}";
            ScenarioScript.Run(script, source).Verify();
            var pair = new Duel(Arena.Ridge, Side.Custodians, Side.FarShore);
            using var paired = pair.Record();
            Require(!pair.SameFixture(game) && !game.SameFixture(pair), "Paired and roster fixtures were interchangeable");
            string pairPath = Path.Combine(area.FullName, "pair.rcm");
            ScenarioFiles.Save(pairPath, paired.Capture().Encode());
            Query("seat", "replay", pairPath, "--work-from", "0", "--seat", "2");
            const string bad = @"{""version"":3,""tick"":0,""steps"":[{""expect"":{""count.2.*"":0}}]}";
            try { ScenarioScript.Run(bad, paired.Capture()); throw new Exception("A nonexistent seat counted as empty"); }
            catch (InvalidDataException e) when (e.Message.Contains("seat 2")) { }
            area.Delete(true);
            Console.WriteLine("PASS roster summaries, replay perspectives, fresh forks, scripts and paired boundaries");
        }
    }
}
