#nullable enable
using System;
using System.IO;
using System.Linq;

namespace Crossing
{
    public static partial class DuelChecks
    {
        internal static void RecordingChecks()
        {
            PausedRecording();
            BranchChecks();
            SyntheticInputs();
            BlockedTurn();
            int seed = 68231;
            var map = RidgeMap.Generate(seed).WithFrontier(true, true).WithWilds();
            var game = new Duel(Arena.Ridge, Side.FarShore, Side.Custodians, survey:map, deployments:7);
            using var recorder = game.Record(701, 107, watch:true);
            for (int i = 0; i < 4561; i++)
            {
                game.WatchTick((i & 2) != 0);
                if (i % 11 == 0) _ = game.WatchReport(i % 3 - 1);
            }
            var original = recorder.Capture();
            var bytes = original.Encode();
            var match = RecordedMatch.Decode(bytes);
            Require(match.Seed == seed && match.StartTick == 0 && match.EndTick == game.Tick &&
                match.CheckpointCount == 7 && match.FingerprintEvery == 107 &&
                match.SnapshotEvery == 701 && original.FinalFingerprint == match.FinalFingerprint, "Lost match metadata");
            match.Verify();
            int orders = match.Inputs.Count(i => i.Origin == InputOrigin.Controller);
            int plans = match.Inputs.Count(i => i.Origin == InputOrigin.Decision);
            Require(orders > 5 && plans > 5 && match.Inputs.Any(i => i.Order.Action == Maneuver.Commit &&
                i.Origin == InputOrigin.Controller && i.Tick == 0), "Controller decisions or attempts lost");
            var cursor = match.Open(2214);
            Require(cursor.RestoredTick == 2103 && cursor.Tick == 2214 && cursor.Game.StartDraw == 7, "Nearest preceding checkpoint");
            cursor.Seek(73);
            Require(cursor.RestoredTick == 0 && cursor.Tick == 73, "Rewind before first checkpoint");
            cursor.Seek(match.EndTick);
            Require(cursor.Game.SaveState().SequenceEqual(game.SaveState()), "Last checkpoint suffix disagrees");
            var alternative = match.Fork(2231);
            alternative.WatchTick();
            var expected = match.Fork(2231);
            expected.WatchTick();
            Require(alternative.SaveState().SequenceEqual(expected.SaveState()), "Restored controller memory");
            Require(alternative.Apply(1, new Directive(Maneuver.Concede)) && alternative.Winner == 0 &&
                match.Fork(2232).Winner == -1 && game.Winner == -1, "Fork wrote through");
            int count = match.InputCount;
            game.WatchTick();
            Require(match.InputCount == count && match.EndTick == 4561, "Live continuation changed sealed history");

            static void Reject(byte[] bad, string reason)
            {
                try { RecordedMatch.Decode(bad); throw new Exception("Accepted " + reason); }
                catch (InvalidDataException) { }
            }
            Reject(bytes[..^1], "short file");
            Reject(bytes.Append((byte)1).ToArray(), "appended data");
            foreach (int n in new[]{0,4,8,12,16,20,24,28,bytes.Length / 2,bytes.Length-1})
            {
                var changed = bytes.ToArray();
                changed[n] ^= 1;
                Reject(changed, "changed archive");
            }
            var first = match.Inputs[0];
            match.Inputs[0] = new MatchInput(first.Tick, first.Seat, first.Order, first.Origin, !first.Accepted);
            try { match.Verify(); throw new Exception("Missed divergent acceptance"); }
            catch (InvalidDataException e) { Require(e.Message.Contains("tick 0, operation 0"), "Incorrect first divergence"); }
            Console.WriteLine($"PASS Watch {game.BoardCode}, seed {seed}, {orders} controller inputs, {plans} decisions, " +
                $"{match.CheckpointCount} checkpoints, {match.FingerprintCount} fingerprints, {bytes.Length} bytes");
        }

        // An empty support array used to republish unchanged terrain on the
        // first restored tick, resetting the stalled worker's avoidance path.
        private static void BlockedTurn()
        {
            // This fixed route and tick 618 describe the original survey.
            // Keep its recorded footprint and collision rules intact.
            var game = new Duel(Arena.Ridge, Side.Custodians, Side.FarShore, deployments:7, worldScale:false);
            using var record = game.Record(618, 100);
            Require(game.Apply(0, Ready) && game.Apply(1, Ready), "Traffic deployment");
            game.Step();
            Order(game, 0, Maneuver.March, 7, -207950, -48210);
            Advance(game, 301);
            Order(game, 0, Maneuver.March, 5, -209400, -47255);
            Advance(game, 315);
            Order(game, 0, Maneuver.March, 5, -196600, -47255);
            game.Step();
            Require(game.Tick == 618, "Worker did not enter the recorded turn");
            var path = record.Capture().Fork(618);
            for (int i = 0; i < 12; ++i)
            {
                game.Step(); path.Step();
                Require(game.SaveState().SequenceEqual(path.SaveState()), $"Worker avoidance changed at {game.Tick}");
            }
            Console.WriteLine("PASS empty supports and blocked worker continuation, ticks 618–630");
        }

        private static void SyntheticInputs()
        {
            var game = new Duel(Arena.Ridge, Side.Custodians, Side.FarShore);
            using var recorder = game.Record(watch:true);
            game.Step();
            for (int i = 0; i < 121; i++) game.WatchTick();
            recorder.Staged();
            foreach (var kind in new[]{ InputOrigin.IdleStep, InputOrigin.Decision, InputOrigin.Fixture })
            {
                var bad = recorder.Capture();
                int index = Array.FindIndex(bad.Inputs, i => i.Origin == kind);
                Require(index >= 0, "Missing " + kind);
                var old = bad.Input(index);
                bad.Inputs[index] = new MatchInput(old.Tick, old.Seat, old.Order, old.Origin, !old.Accepted, old.Data);
                foreach (Action check in new Action[]{ bad.Verify, () => RecordedMatch.Read(bad.Encode()) })
                {
                    try { check(); throw new Exception("Accepted changed " + kind); }
                    catch (InvalidDataException e)
                    { Require(e.Message.Contains($"tick {old.Tick}, operation {index}"), "No divergence location"); }
                }
            }
            Console.WriteLine("PASS rejected changed held step, decision and fixture results");
        }

        private static void BranchChecks()
        {
            var game = new Duel(Arena.Ridge, Side.Custodians, Side.FarShore, solo:true, survey:RidgeMap.Generate(5139));
            using var capture = game.Record(60, 20, true);
            Require(game.Apply(0, Ready) && game.Apply(1, Ready), "Solo start");
            Advance(game, 119);
            Order(game, 0, Maneuver.Pause, 1);
            int held = capture.InputCount;
            Order(game, 0, Maneuver.Step, 0);
            var saved = RecordedMatch.Decode(capture.Capture().Encode());
            var resumed = saved.Fork(119);
            using var again = resumed.Continue(saved);
            Require(resumed.SourceSeed == 5139, "Lost seed after load");
            game.Step(); resumed.Step();
            Order(game, 0, Maneuver.Pause, 0);
            Order(resumed, 0, Maneuver.Pause, 0);
            Advance(game, 10); Advance(resumed, 10);
            var continued = again.Capture();
            continued.Verify();
            Require(continued.FinalFingerprint == capture.Capture().FinalFingerprint &&
                continued.InputCount == capture.InputCount && saved.EndTick == 119, "Lost solo history or pending step");
            try { resumed.Continue(saved); throw new Exception("Expected active recorder refusal"); }
            catch (InvalidOperationException) { }
            var mid = continued.Window(119, 127, held);
            mid.Verify();
            Require(mid.Input(0).Order.Action == Maneuver.Step &&
                mid.FinalFingerprint == continued.Window(127, 127).FinalFingerprint, "Held step cut out of clip");
            var a = continued.Fork(122);
            try { a.Continue(saved); throw new Exception("Accepted an unrelated recording"); }
            catch (InvalidDataException) { }
            var sealedPart = again.LastValid();
            sealedPart.Verify();
            Require(sealedPart.EndTick == 120 && sealedPart.InputCount == held + 1, "Wrong last good operation");

            var watched = new Duel(Arena.Ridge, Side.Custodians, Side.FarShore);
            using var watch = watched.Record(watch:true);
            for (int n=0; n<71; n++) watched.WatchTick();
            var position = watch.Capture();
            var practice = position.Practice(70);
            Require(practice.Solo && !position.Fork(70).Solo && practice.Apply(0, new Directive(Maneuver.Pause, 1)),
                "Practice leaked through the source");
            watch.Staged();
            var staged = RecordedMatch.Read(watch.Capture().Encode());
            staged.Verify();
            var fork = staged.Fork(71);
            using var replay = fork.Record();
            var copy = replay.Capture();
            Require(copy.Staged && copy.InputCount == 0, "Lost fixture provenance");
            try { RecordedMatch.Decode(copy.Encode()); throw new Exception("Re-recorded fixture reached player"); }
            catch (InvalidDataException) { }
            try { staged.Practice(70); throw new Exception("Accepted fixture as practice"); }
            catch (InvalidDataException) { }
            Console.WriteLine("PASS save continuation, pending step, recorded window, sealed prefix, practice and fixture isolation");
        }

        private static void PausedRecording()
        {
            var game = new Duel(Arena.Ridge, Side.Custodians, Side.FarShore, solo:true, deployments:7);
            using var recorder = game.Record(10, 2);
            game.Step();
            Require(game.Apply(0, Ready) && game.Apply(1, Ready), "Recording deployment");
            game.Step();
            Order(game, 0, Maneuver.Pause, 1);
            int held = recorder.InputCount;
            game.Step();
            Require(!game.Apply(1, new Directive(Maneuver.Pause)), "Unauthorized unpause");
            bool fog = game.Config.Fog;
            Order(game, 0, Maneuver.Tune, RidgeConfig.FogIndex, fog ? 0 : 1, 0);
            Require(!game.Apply(0, new Directive(Maneuver.Tune, RidgeConfig.FogIndex, fog ? 1 : 0, 0)), "Stale edit accepted");
            Order(game, 0, Maneuver.Step, 0);
            int pending = recorder.InputCount;
            byte[] before = game.SaveState();
            game.Think(1);
            game.Step();
            Require(game.Tick == 2 && game.Paused, "Single step while paused");
            Order(game, 0, Maneuver.Pause, 0);
            Advance(game, 27);
            Require(game.Apply(0, new Directive(Maneuver.Concede)), "Terminal recording");
            var archive = RecordedMatch.Decode(recorder.Capture().Encode());
            archive.Verify();
            int left = archive.Position(1, true), right = archive.Position(1);
            for (int n = left; n <= right; n++)
                Require(ScenarioCommand.Position(archive, 1, n, -1) == (left, n, right) &&
                    ScenarioCommand.Position(archive, 1, -1, n - left) == (left, n, right),
                    "Watch and replay disagree on a paused operation");
            foreach (var (absolute, relative) in new[] { (left, 0), (right+1, -1), (left-1, -1), (-1, right-left+1) })
            {
                try { ScenarioCommand.Position(archive, 1, absolute, relative); }
                catch (ArgumentException) { continue; }
                throw new InvalidOperationException("Invalid cursor conversion accepted.");
            }
            var first = archive.Fork(1, held);
            Require(first.Paused && first.ConfigRevision == 0 && first.Config.Fog == fog, "Same-tick rewind");
            first.Step();
            Require(first.Tick == 1, "Unrequested step");
            var last = archive.Fork(1, pending);
            Require(last.Paused && last.ConfigRevision == 1 && before.SequenceEqual(last.SaveState()), "Pending-step restore");
            last.Think(1);
            last.Step();
            Require(last.Tick == 2 && last.Paused && last.SaveState().SequenceEqual(
                archive.Fork(2, archive.Position(2, true)).SaveState()), "Step not consumed exactly once");
            Require(archive.Fork(game.Tick).Winner == 1 && archive.Fork(game.Tick, archive.Position(game.Tick,true)).Winner == -1,
                "Terminal branch ordering");
            Console.WriteLine($"PASS pause, tune, refused edit, pending step, concession, {archive.InputCount} ordered operations");
        }
    }
}
