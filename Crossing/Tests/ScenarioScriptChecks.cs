#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace Crossing
{
    public static partial class DuelChecks
    {
        private static void ScenarioPolling()
        {
            var game = DeployedMatch(solo:true);
            game.Step();
            var initial = game.View(0);
            var site = initial.Units.First(c => c.Seat == 0 && c.Kind == Hull.Base);
            var rival = game.View(1).Units.First(c => c.Seat == 1 && c.Kind == Hull.Base);
            // Use the independent field oracle for both queues and every
            // exposed fact, regardless of the cache's reuse decisions.
            void Check(bool exposed = false)
            {
                var poll = new Duel.ScenarioPoll(game,0);
                var expected = game.View(0);
                int before = game.ReportConstructions;
                foreach (var c in expected.Units.Where(c => c.Seat == 0))
                {
                    SameFullRow(poll.Actor(c.Id) ?? throw new InvalidOperationException($"Owner poll lost actor {c.Id}"), c);
                }
                Require(poll.First(Hull.Base).Id == site.Id &&
                    poll.OwnCount(Hull.Worker) == expected.Units.Count(c => c.Seat == 0 && c.Kind == Hull.Worker) &&
                    !poll.Projected && game.ReportConstructions == before,
                    "Owner poll built a report or changed membership");
                var contact = poll.Actor(rival.Id);
                var visible = expected.ReportedContact(rival.Id);
                Require(poll.Projected && game.ReportConstructions == before + 1 &&
                    (visible != null) == exposed && (contact != null) == exposed, "Foreign poll bypassed disclosure");
                if (visible != null) SameFullRow(contact!,visible);
            }
            Check();
            Order(game,0,Maneuver.Train,site.Id,(int)Hull.Worker);
            Check();
            var paid = new Duel.ScenarioPoll(game,0).Actor(site.Id)!;
            Require(site.Jobs.Length == 0 && paid.Jobs.Length == 1,
                "Same-tick polling reused a stale row or mutated the old one");
            var changed = paid.Fork();
            var jobs = paid.Jobs.ToArray();
            jobs[0].Id++;
            changed.Jobs = jobs;
            bool rejected = false;
            try { SameFullRow(changed,paid); }
            catch (InvalidOperationException e) when (e.Message.EndsWith(nameof(Contact.Jobs),StringComparison.Ordinal))
            {
                rejected = true;
            }
            Require(rejected, "Actor comparison missed an altered ticket");
            game.Step();
            Check();
            Order(game,0,Maneuver.Pause,1);
            Order(game,0,Maneuver.Tune,RidgeConfig.FogIndex,0,game.ConfigRevision);
            Check(exposed:true);
            Order(game,0,Maneuver.Tune,RidgeConfig.FogIndex,1,game.ConfigRevision);
            Check();
        }

        private static void RecordedAdmin()
        {
            var setup = ScenarioRules.Capture(RidgeConfig.Standard, ScenarioRules.DefaultSeed, 0, 0, solo:true);
            setup.Verify();
            Require(setup.InputCount == 0 && !setup.Fork(0).AllActiveSeatsReady, "Solo zero-tick predeployment changed");
            var source = ScenarioRules.Capture(RidgeConfig.Standard, ScenarioRules.DefaultSeed, 0, 3, solo:true);
            source.Verify();
            Require(!source.Staged && source.Input(0).Origin == InputOrigin.Player &&
                source.Input(1).Origin == InputOrigin.Controller && source.Fork(1).AllActiveSeatsReady,
                "Solo setup did not record human and host deployment");
            const string edit = @"{""version"":3,""tick"":0,""applied"":0,""steps"":[
                {""advance"":1},{""expect"":{""view.ConfigRevision"":0,""view.Rule.fog"":1}},
                {""order"":{""action"":""Pause"",""unit"":1}},
                {""order"":{""action"":""Tune"",""unit"":""Rule.fog"",""x"":0,""y"":0}},
                {""order"":{""action"":""Step""}},{""advance"":1},
                {""expect"":{""view.Tick"":2,""view.Paused"":true,""view.ConfigRevision"":1,""view.Rule.fog"":0}}]}";
            try { ScenarioScript.Run(edit.Replace("view.Rule.fog", "view.Rule.missing"), source); throw new Exception("Unknown rule"); }
            catch (InvalidDataException error) when (error.Message.Contains("unknown Admin rule")) { }
            var played = RecordedMatch.Read(ScenarioScript.Run(edit, source).Encode());
            played.Verify();
            var result = played.Fork(2);
            Require(result.Solo && !played.Staged && !result.Config.Fog && source.Fork(2).Config.Fog &&
                played.Inputs.Single(i => i.Order.Action == Maneuver.Tune).Order.Unit == RidgeConfig.FogIndex,
                "Live Admin edit bypassed its key, changed the source or failed to replay");
            try { ScenarioScript.Run(edit.Replace(@"""y"":0", @"""y"":1"), source); throw new Exception("Stale edit accepted"); }
            catch (InvalidOperationException error) when (error.Message.Contains("actual rejected"))
            {
                var denied = (RecordedMatch)error.Data["ScenarioRun"]!;
                denied.Verify();
                Require(!denied.Input(denied.InputCount-1).Accepted && denied.Fork(1).Config.Fog,
                    "Refusal failed to replay or altered the rules");
                Scenario.ObserveOutcome("RecordedAdmin", new
                {
                    Seat = played.Inputs.Single(i => i.Order.Action == Maneuver.Tune).Seat,
                    Tick = result.Tick,
                    SourceFog = source.Fork(2).Config.Fog,
                    EditedFog = result.Config.Fog,
                    Rejected = !denied.Input(denied.InputCount - 1).Accepted
                }, casePrefix:"SCENARIOS.DuelChecks.ScenarioScriptChecks");
            }
        }

        // Replay a player-only prefix through production dispatch. Exercise
        // both an in-tick handoff and a later cut between periodic marks.
        // The short production run belongs here because a final fingerprint
        // alone cannot detect a missing intermediate verification point.
        private static void NestedSurveyCuts()
        {
            const int seed=ScenarioRules.DefaultSeed;
            var rules=RidgeConfig.Standard;
            // A terrain seed does not pin private deposits or the resulting
            // starts. Give each fresh Duel the same authority draw.
            var board=RidgeMap.Generate(seed,coverCount:rules.CoverCount).WithPrivateDeposits();
            var game=new Duel(Arena.Ridge,Side.Custodians,Side.FarShore,rules,survey:board);
            RecordedMatch west,both;
            using(var first=Scenario.Record(game,watch:true,seed:seed))
            {
                Require(game.Apply(0,Ready),"First commitment");
                west=first.Capture();
            }
            var resumed=west.Fork(0,1);
            using(var second=resumed.Continue(west))
            {
                Require(resumed.Apply(1,Ready),"Second commitment");
                resumed.Step();
                both=second.Capture();
            }
            const string script=@"{""version"":3,""tick"":0,""applied"":0,""steps"":[
                {""advance"":1},{""ai"":[]},{""advance"":1},{""expect"":{""view.Tick"":2}}]}";
            var source=ScenarioScript.Run(script,both);
            var bytes=source.Encode();
            var expected=new[]{(0,0),(0,1),(1,2),(2,2)};
            Require(source.Marks.Select(m=>(m.Tick,m.Applied)).SequenceEqual(expected),
                "Opening or branch cut missing from control");
            var control=RecordedMatch.Read(bytes);
            control.Verify();
            RecordedMatch Repeat(int speed)
            {
                var fresh=new Duel(Arena.Ridge,Side.Custodians,Side.FarShore,rules,
                    survey:board,guardProjectileSpeed:speed);
                using var recorder=Scenario.Record(fresh,watch:true,seed:seed);
                var result=recorder.ReplayPlayerPrefix(control,source.EndTick,source.InputCount);
                result.Verify();
                Require(result.Marks.Select(m=>(m.Tick,m.Applied)).SequenceEqual(expected) &&
                    result.InputCount==source.InputCount && result.Inputs.Zip(source.Inputs,(a,b)=>SameReceipt(a,b)).All(same=>same),
                    "Player replay lost an in-tick handoff or changed its receipts");
                var end=RecordedMatch.Read(result.Encode()).Fork(source.EndTick);
                Require(end.BoardCode==board.Code && end.GuardSpeedMmPerSecond==speed && !result.Staged,
                    "Player replay changed survey, launch speed or provenance");
                foreach(int seat in new[]{0,1})
                {
                    SeatPacket(end.View(seat),out var packet);
                    Require(packet.Seat==seat && packet.Layout.SameSurvey(board) &&
                        packet.GuardSpeedMmPerSecond==speed,"Private report changed survey or launch speed");
                }
                return result;
            }
            var standard=Repeat(source.GuardSpeedMmPerSecond);
            Require(standard.Encode().SequenceEqual(bytes),"Identical player replay changed a verification point");
            var setting=Duel.GuardProjectileSpeed;
            var varied=Repeat(setting.Initial==setting.Max ? setting.Min : setting.Max);
            Require(!varied.Marks[1].Hash.SequenceEqual(source.Marks[1].Hash) && source.Encode().SequenceEqual(bytes),
                "Changed launch reused a fingerprint or changed its source");

            // A straight playthrough reaches the same state and command count
            // without either extra mark. Its archive cannot replace the branch.
            var straight=new Duel(Arena.Ridge,Side.Custodians,Side.FarShore,rules,survey:board);
            using(var recorder=Scenario.Record(straight,watch:true,seed:seed))
            {
                RejectRecording(()=>recorder.ReplayPlayerPrefix(control,1,1),"unreachable commitment count");
                Require(straight.Apply(0,Ready) && straight.Apply(1,Ready),"Straight control deployment");
                straight.Step();
                straight.Step();
                var uninterrupted=recorder.Capture();
                Require(uninterrupted.FinalFingerprint==source.FinalFingerprint &&
                    uninterrupted.InputCount==source.InputCount && uninterrupted.Marks.Length<source.Marks.Length &&
                    !uninterrupted.Encode().SequenceEqual(bytes),"Straight control failed to isolate the extra cut");
            }
            var bad=RecordedMatch.Read(bytes);
            bad.Marks[1].Hash[0]^=1;
            RejectRecording(bad.Verify,"changed in-tick branch fingerprint with a valid final state");
            Scenario.ObserveOutcome("NestedSurveyCuts", new
            {
                Board = board.Code,
                Cuts = source.Marks.Select(mark => new { mark.Tick, mark.Applied }).ToArray(),
                StandardSpeed = standard.GuardSpeedMmPerSecond,
                VariedSpeed = varied.GuardSpeedMmPerSecond,
                source.InputCount
            }, casePrefix:"SCENARIOS.DuelChecks.ScenarioScriptChecks");
        }

        internal static void ScenarioScriptChecks()
        {
            NestedSurveyCuts();
            RecordedAdmin();
            ScenarioPolling();
            var game = DeployedMatch(solo:true);
            using var recorder = game.Record(41, 13, watch:true);
            game.Step();
            Order(game, 0, Maneuver.Pause, 1);
            Order(game, 0, Maneuver.Pause, 0);
            Advance(game, 4);
            var source = recorder.Capture();
            byte[] archive = source.Encode();

            RecordedMatch RunLive(string script, RecordedMatch history, string branch, Action<Duel>? observe = null)
            {
                Scenario.TimingSegment timing = default;
                bool started = false;
                try
                {
                    return ScenarioScript.Run(script, history, live =>
                    {
                        observe?.Invoke(live);
                        if (!started)
                        {
                            timing = Scenario.TimedGameplay(live, branch);
                            started = true;
                        }
                    });
                }
                finally { timing.Dispose(); }
            }

            // Playback must drain the remaining pause input and its receipt.
            const string resume = @"{""version"":3,""tick"":1,""applied"":1,""steps"":[
                {""waitUntil"":{""timeout"":1,""expect"":{""view.Paused"":true}}},
                {""expect"":{""view.Paused"":true,""view.Solo"":true,""view.IsAllSeatsObserver"":false}}, {""advance"":1},
                {""expect"":{""view.Paused"":false,""view.Tick"":2}},
                {""waitUntil"":{""timeout"":3,""expect"":{""view.Tick"":5}}}]}";
            var resumed = ScenarioScript.Run(resume, RecordedMatch.Read(archive));
            resumed.Verify();
            Require(resumed.InputCount == 1 && resumed.Input(0).Tick == 1 &&
                resumed.Input(0).Order.Action == Maneuver.Pause && resumed.Input(0).Accepted &&
                resumed.FinalFingerprint == source.FinalFingerprint, "Recorded resume changed the original clock");
            // The script resolves public properties at parse time. A seat in a
            // watchable archive stays scoped, and retired paths must fail before forking.
            try
            {
                ScenarioScript.Run(resume.Replace("view.IsAllSeatsObserver", "view.PublicAudience"), source,
                    _ => throw new InvalidOperationException("Retired audience selector opened a branch"));
                throw new InvalidOperationException("Accepted retired audience selector");
            }
            catch (InvalidDataException error) when (error.Message.Contains("unknown field 'view.PublicAudience'")) { }
            var alternate = ScenarioScript.Run(resume.Replace(@"{""waitUntil"":{""timeout"":3,""expect"":{""view.Tick"":5}}}",
                @"{""order"":{""action"":""Pause"",""unit"":1}},{""expect"":{""view.Paused"":true}}"), source);
            alternate.Verify();
            Require(alternate.InputCount == 2 && alternate.Input(0).Tick == 1 && alternate.Input(1).Tick == 2 &&
                alternate.EndTick == 2 && alternate.Fork(2).Paused, "Intervention discarded its verified prefix");
            Scenario.ObserveOutcome("paused-resume-and-intervention", new
            {
                ResumedTick = resumed.EndTick,
                InterruptedTick = alternate.EndTick,
                PauseTick = alternate.Input(1).Tick,
                ResumeInputs = resumed.InputCount,
                InterventionInputs = alternate.InputCount
            }, casePrefix:"SCENARIOS.DuelChecks.ScenarioScriptChecks");

            // Restore between two inputs in the same tick, pay once, and
            // track both the original ticket and the resulting head count.
            const string production = @"{
                ""version"":3,""tick"":1,""applied"":1,
                ""actors"":{""base"":{""kind"":""Base"",""seat"":0},""first"":{""kind"":""Worker"",""seat"":0,""index"":0}},
                ""steps"":[
                    {""expect"":{""view.Paused"":true,""first.visible"":true,""base.detail.Offline"":false}},
                    {""remember"":{""before"":""view.Stock"",""workers"":""count.0.Worker"",""kind"":""first.Kind""}},
                    {""order"":{""action"":""Step""}},{""advance"":1},
                    {""expect"":{""view.Paused"":true,""view.Tick"":2}},
                    {""order"":{""action"":""Pause""}},
                    {""order"":{""action"":""Train"",""unit"":""base"",""x"":""Hull.Worker""}},
                    {""remember"":{""stock"":""view.Stock"",""paid"":""base.PaidAlloy"",""ticket"":""base.job.Id""}},
                    {""expect"":{""base.jobs"":1,""base.job.Alloy"":""$paid"",""base.job.Kind"":""$kind"",
                        ""view.Stock"":{""lt"":""$before""},""base.QueueTicks"":{""gt"":0}}},
                    {""perspective"":1},{""expect"":{""view.Seat"":1,""base.visible"":false,""count.0.Worker"":0}},
                    {""perspective"":0},{""advance"":1},
                    {""expect"":{""base.job.Id"":""$ticket"",""base.State"":""Train""}},
                    {""waitUntil"":{""expect"":{""base.jobs"":0,""count.0.Worker"":{""delta"":""$workers"",""eq"":1}},""timeout"":600}},
                    {""advance"":15},{""expect"":{""base.Queued"":0,""view.Stock"":""$stock"",""count.0.Worker"":{""delta"":""$workers"",""eq"":1}}}
                ]}";
            int forks = 0;
            var paid = RunLive(production, source, "script-paid-release", branch =>
            {
                ++forks;
                Require(branch.Tick == 1 && branch.Paused && branch.CanWatch && branch.Recording == null, "Script observer timing");
            });
            Require(forks == 1 && ScenarioScript.Assertions(production) == 20 && paid.InputCount == 3 &&
                paid.Input(2).Order.Action == Maneuver.Train && !paid.Staged, "Script conditions, order count or provenance");
            RecordedMatch.Decode(paid.Encode()).Verify();
            var repeated = RunLive(production, source, "script-paid-repeat");
            Require(repeated.FinalFingerprint == paid.FinalFingerprint, "Repeated fork diverged");

            // An alternative from the just-paid frame uses the saved ticket as
            // a real order argument. It must leave the successful run untouched.
            int home = Own(game, 0, Hull.Base).Id;
            string cancel = @"{""version"":3,""tick"":2,""steps"":[
                {""actors"":{""home"":{""id"":" + home.ToString(CultureInfo.InvariantCulture) + @",""kind"":""Base""}}},
                {""remember"":{""stock"":""view.Stock"",""price"":""home.job.Alloy"",""ticket"":""home.job.Id""}},
                {""order"":{""action"":""CancelJob"",""unit"":""home"",""x"":""$ticket""}},
                {""waitUntil"":{""timeout"":1,""expect"":{""home.jobs"":0,""view.Stock"":{""delta"":""$stock"",""eq"":""$price""}}}}
            ]}";
            var refund = ScenarioScript.Run(cancel, paid);
            refund.Verify();
            Require(refund.EndTick == 2 && refund.InputCount == 1 && paid.Fork(2).View(0).Units.Single(u => u.Id == home).Jobs.Length == 1,
                "Immediate refund changed paid history or consumed an extra tick");
            Scenario.ObserveOutcome("production-paid-release", new
            {
                ReleaseTick = paid.EndTick,
                RepeatTick = repeated.EndTick,
                TrainTick = paid.Input(2).Tick,
                TrainAccepted = paid.Input(2).Accepted,
                RefundTick = refund.EndTick,
                RefundAccepted = refund.Input(0).Accepted
            }, casePrefix:"SCENARIOS.DuelChecks.ScenarioScriptChecks");

            const string ai = @"{""version"":3,""tick"":1,""ai"":[1],""steps"":[
                {""expect"":{""view.Paused"":false}},{""advance"":90},{""ai"":[]},{""advance"":90},
                {""expect"":{""view.Tick"":181}}]}";
            var fresh = RunLive(ai, source, "script-fresh-selected-ai");
            fresh.Verify();
            Require(fresh.Inputs.Any(i => i.Origin == InputOrigin.Decision) &&
                fresh.Inputs.All(i => i.Seat == 1 && i.Tick < 91), "Fresh AI selection or stop");
            // Controller memory and commands are consumed from the recording,
            // even when fresh planning would have selected another seat.
            const string replay = @"{""version"":3,""tick"":1,""applied"":0,""steps"":[
                {""advance"":180},{""expect"":{""view.Tick"":181}}]}";
            var copy = ScenarioScript.Run(replay, RecordedMatch.Read(fresh.Encode()));
            copy.Verify();
            Require(copy.FinalFingerprint == fresh.FinalFingerprint && copy.InputCount == fresh.InputCount &&
                copy.Inputs.Zip(fresh.Inputs,(a,b)=>SameReceipt(a,b)).All(equal=>equal), "Recorded decisions or timing changed");
            var inactive = RunLive(replay.Replace(@"""steps""", @"""ai"":[],""steps"""), fresh, "script-explicitly-disabled-ai");
            inactive.Verify();
            Require(inactive.InputCount == 0 && inactive.FinalFingerprint != fresh.FinalFingerprint,
                "Explicitly disabling controllers reused recorded decisions");
            Scenario.ObserveOutcome("selected-ai-fresh-replay-disabled", new
            {
                FreshTick = fresh.EndTick,
                RecordedTick = copy.EndTick,
                DisabledTick = inactive.EndTick,
                FreshInputs = fresh.InputCount,
                RecordedInputs = copy.InputCount,
                DisabledInputs = inactive.InputCount,
                LastFreshDecisionTick = fresh.Inputs.Where(i => i.Origin == InputOrigin.Decision).Max(i => i.Tick)
            }, casePrefix:"SCENARIOS.DuelChecks.ScenarioScriptChecks");
            ScriptFailures(source);
            ExplainTravelChecks(source, archive, home);
            CheckTravelClaim();
            Require(archive.SequenceEqual(source.Encode()) && game.Tick == 5, "Branch rewrote the original");
            recorder.Staged();
            const string staged = @"{""version"":3,""tick"":5,""steps"":[{""expect"":{""view.Tick"":5}}]}";
            var marked = RecordedMatch.Read(ScenarioScript.Run(staged, recorder.Capture()).Encode());
            marked.Verify();
            Require(marked.Staged && marked.InputCount == 0 && !source.Staged, "Staged fork lost provenance or relabelled original");
            Console.WriteLine($"PASS scenario script v{ScenarioScript.Version}, paid release by {paid.EndTick}, refund, staging, private views, clock, " +
                $"AI, {fresh.InputCount} fresh records, failure archives, schema rejection");
        }

        private static void ScriptFailures(RecordedMatch source)
        {
            static string Script(string steps) => "{\"version\":3,\"tick\":1,\"steps\":[" + steps + "]}";
            const string tick = "{\"expect\":{\"view.Tick\":1}}";
            foreach (string invalid in new[]
            {
                Script(""), Script("{\"advance\":1}"),
                Script(tick).Replace("\"version\":3", "\"version\":2"),
                Script(tick).Replace("\"version\":3", "\"version\":4"),
                Script(tick).Replace("\"tick\":1", "\"tick\":1,\"extra\":false"),
                Script("{\"expect\":{\"view.Tick\":1,\"view.Tick\":2}}"),
                Script("{\"expect\":{\"\\ud800.State\":0}}"), Script("{\"expect\":{\"view.Map\":\"\\ud800\"}}"),
                Script("{\"expect\":{\"view.Map\":\"\ud800\"}}"),
                Script("{\"expect\":{\"view.Tick\":true}}"), Script("{\"expect\":{\"view.Stock\":\"$missing\"}}"),
                Script("{\"expect\":{\"view.Map\":\"2\"}}"), Script("{\"expect\":{\"view.Config\":0}}"),
                Script("{\"expect\":{\"view.Paused\":{\"lt\":true}}}"),
                Script("{\"waitUntil\":{\"timeout\":0,\"expect\":{\"view.Tick\":1}}}"),
                Script("{\"ai\":[1,1]}," + tick), Script("{\"advance\":1,\"ai\":[]}," + tick),
                Script("{\"spawn\":{}}," + tick), Script("{\"order\":{\"action\":\"0\"}}," + tick),
                Script("{\"order\":{\"action\":\"Stop\",\"unit\":\"absent\"}}," + tick),
                Script("{\"order\":{\"action\":\"Tune\",\"unit\":\"Rule.missing\"}}," + tick),
                Script("{\"actors\":{\"a\":{\"id\":5,\"index\":0}}}," + tick),
                Script("{\"advance\":1000001}," + tick),
                Script("{\"remember\":{\"flag\":\"view.Paused\"}},{\"expect\":{\"view.Tick\":\"$flag\"}}")
            })
            {
                try { ScenarioScript.Assertions(invalid); throw new Exception("Accepted invalid scenario " + invalid); }
                catch (InvalidDataException) { }
            }

            ScenarioScript.AssertionFailure? Failure(string json, int at, params string[] fragments)
            {
                try { ScenarioScript.Run(json, source); throw new Exception("Missed scenario failure"); }
                catch (InvalidOperationException ex)
                {
                    Require(fragments.All(ex.Message.Contains), "Missing live diagnostics: " + ex.Message);
                    Require(ex.Data["ScenarioRun"] is RecordedMatch, "Missing failure archive");
                    var failed = (RecordedMatch)ex.Data["ScenarioRun"]!;
                    Require(failed.EndTick == at, "Stale failure tick");
                    failed.Verify();
                    return ex.Data[typeof(ScenarioScript.AssertionFailure)] as ScenarioScript.AssertionFailure;
                }
            }
            Failure(Script(@"{""expect"":{""view.IsAllSeatsObserver"":true}}"), 1,
                "view.IsAllSeatsObserver expected eq True, actual False");
            Failure(Script("{\"waitUntil\":{\"timeout\":3,\"expect\":{\"view.Tick\":8}}}"), 4,
                "step 1, tick 4", "timeout", "expected eq 8, actual 4", "Stock=");
            var denied = Failure(Script("{\"order\":{\"seat\":1,\"action\":\"Pause\",\"unit\":1}}," + tick), 1,
                "step 1, tick 1", "actual rejected");
            Require(denied is { Step: 1, Tick: 1, Seat: 0 } && denied.Mismatches.Length == 1 &&
                denied.Mismatches[0] == new ScenarioScript.Mismatch("order.1.Pause.1.reason", "eq", null,
                    "None", "Unavailable"), "Refused order lost the issuing seat or the authority reason");
            Failure(Script("{\"actors\":{\"a\":{\"kind\":\"Worker\"}}}," + tick), 1, "one match");
            Failure(Script("{\"advance\":5}," + tick), 5, "recording ends at tick 5");
            Failure(Script("{\"ai\":[]},{\"advance\":1}," + tick).Replace("\"tick\":1", "\"tick\":1,\"applied\":1"), 1,
                "clock held", "Paused=True");
        }

        private static void ExplainTravelChecks(RecordedMatch source, byte[] archive, int home)
        {
            static string Inv(int value) => value.ToString(CultureInfo.InvariantCulture);
            static long Span(int ax, int ay, int bx, int by) =>
                (long)(ax - bx) * (ax - bx) + (long)(ay - by) * (ay - by);

            var temp = Directory.CreateTempSubdirectory("crossing-explain-travel-");
            try
            {
                string sourceFile = Path.Combine(temp.FullName, "source.rcm");
                ScenarioFiles.Save(sourceFile, archive);

                // 1. Reuse existing recording + verified terrain directly: idle stand vs non-service status, --applied/--inputs parity.
                int first1 = source.Position(1, true), mid1 = first1 + 1;
                var opened1 = source.Timeline.Open(source.Timeline.At(1, mid1)).VerifiedGame;
                RidgeMap terrain = opened1.CheckpointTerrain.DepositGround();
                var sourcePrepared = new ScenarioCommand.PreparedReplay(sourceFile, archive, terrain);
                var v0 = opened1.View(0);
                int homeNode = RidgeLayout.HomeNode(v0.HomePad);
                var seam = v0.Layout.Site(homeNode);
                var ownWorkers = v0.Units
                    .Where(c => c.Seat == 0 && c.Kind == Hull.Worker && c.BuildTicks == 0)
                    .OrderBy(c => Span(c.X, c.Y, seam.X, seam.Y))
                    .ThenBy(c => c.Id)
                    .ToArray();
                Require(ownWorkers.Length >= 2, "Expected founding seat-0 workers");
                int workerA = ownWorkers[0].Id, workerB = ownWorkers[1].Id;
                var ownMobiles = v0.Units.Where(c => c.Seat == 0 && RidgeConvoy.LandMobile(c.Kind)).ToArray();

                string expectedState = ScenarioFiles.Hash(opened1.SaveState());
                var idleApplied = ScenarioCommand.ExplainTravel(
                    new[] { "replay", sourceFile, "--explain-travel", Inv(workerA), "--at", "1", "--applied", Inv(mid1) },
                    sourcePrepared);
                var idleInputs = ScenarioCommand.ExplainTravel(
                    new[] { "replay", sourceFile, "--explain-travel", Inv(workerA), "--at", "1", "--inputs", "1" },
                    sourcePrepared);
                Require(ScenarioFiles.Json(idleApplied) == ScenarioFiles.Json(idleInputs) &&
                    idleApplied.BeforeStateHash == expectedState &&
                    idleApplied.AfterStateHash == expectedState &&
                    idleApplied.Participant.GeometricRoutable &&
                    idleApplied.Participant.Service.Kind == "none" &&
                    !idleApplied.Participant.Service.Legal &&
                    idleApplied.Physical.CommittedPathClear,
                    "Idle cursor failed determinism, state invariance or service/geometry distinction");

                // 2. Direct 1-order harvest fork of existing recording: legal pickup service order + active slot reservation.
                var gatherFork = source.Timeline.Open(source.Timeline.At(1, source.Position(1)), terrain).VerifiedGame;
                RecordedMatch gatherMatch;
                using (var rec = gatherFork.Record(watch: true))
                {
                    Order(gatherFork, 0, Maneuver.Gather, workerA, homeNode);
                    Advance(gatherFork, 6);
                    gatherMatch = rec.Capture();
                }
                var gatherLive = Scenario.VerifyHistory(gatherMatch, null, terrain).VerifiedGame;
                string gatherFile = Path.Combine(temp.FullName, "gather.rcm");
                byte[] gatherBytes = gatherMatch.Encode();
                ScenarioFiles.Save(gatherFile, gatherBytes);

                var gatherExp = ScenarioCommand.ExplainTravel(
                    new[] { "replay", gatherFile, "--explain-travel", Inv(workerA) },
                    new ScenarioCommand.PreparedReplay(gatherFile, gatherBytes, terrain));
                Require(gatherExp.BeforeStateHash == gatherExp.AfterStateHash &&
                    gatherExp.Participant.GeometricRoutable &&
                    gatherExp.Participant.Service.Kind == "pickup" &&
                    gatherExp.Participant.Service.Legal &&
                    gatherExp.Physical.CommittedPathClear &&
                    gatherExp.Physical.ServicePhysicallyLegal &&
                    !gatherExp.Witness.Unknown &&
                    gatherLive.BlocksPickupClaim(workerB, workerA, homeNode, gatherExp.Physical.Slot) &&
                    gatherLive.EvaluatePickupStand(workerB, homeNode, gatherExp.Physical.Slot) == (false, "pickup-reserved"),
                    "Active gather fork failed legal service, path or active pickup reservation verification");

                // 3. Direct collinear friendly obstacle fork (0 steps): blocked committed path + established detour witness.
                int moverId = -1, blockerId = -1, marchX = 0, marchY = 0;
                for (int i = 0; i < ownMobiles.Length && moverId < 0; i++)
                for (int j = 0; j < ownMobiles.Length && moverId < 0; j++)
                {
                    if (i == j) continue;
                    var a = ownMobiles[i];
                    var b = ownMobiles[j];
                    double len = Math.Sqrt(Span(a.X, a.Y, b.X, b.Y));
                    int gap = v0.Layout.Scale.Gap(a.Kind, b.Kind);
                    if (len <= gap) continue;
                    int reach = (gap * 3) / 2 + 400;
                    int tx = (int)Math.Round(b.X + (b.X - a.X) / len * reach);
                    int ty = (int)Math.Round(b.Y + (b.Y - a.Y) / len * reach);
                    if (!RidgeConvoy.Fits(v0.Layout, a.Kind, tx, ty) ||
                        !RidgeConvoy.Clear(v0.Layout, a.Kind, a.X, a.Y, tx, ty)) continue;
                    bool thirdNear = ownMobiles.Any(c => c.Id != a.Id && c.Id != b.Id &&
                        RidgeFleet.Obstructs(c.X, c.Y, a.X, a.Y, tx, ty, v0.Layout.Scale.Gap(a.Kind, c.Kind)));
                    if (thirdNear) continue;
                    var boxes = new List<(int L, int T, int R, int B)>();
                    Duel.AppendTrafficBox(v0.Layout.Scale, a.Kind, b.Kind, b.X, b.Y, a.X, a.Y, tx, ty, boxes);
                    if (RidgeConvoy.PlanLeg(null, v0.Layout, a.Kind, a.X, a.Y, tx, ty, boxes).Resolution != Battlefield.RouteResolution.Found)
                        continue;
                    moverId = a.Id; blockerId = b.Id; marchX = tx; marchY = ty;
                }
                Require(moverId > 0 && blockerId > 0, "Expected collinear friendly obstacle pair on opening cut");

                var blockedFork = source.Timeline.Open(source.Timeline.At(1, source.Position(1)), terrain).VerifiedGame;
                RecordedMatch blockedMatch;
                using (var rec = blockedFork.Record(watch: true))
                {
                    Require(blockedFork.Apply(0, new Directive(Maneuver.March, moverId, marchX, marchY, flags: OrderFlags.Direct)),
                        "Direct collinear march");
                    blockedMatch = rec.Capture();
                }
                Scenario.VerifyHistory(blockedMatch, null, terrain);
                string blockedFile = Path.Combine(temp.FullName, "blocked.rcm");
                byte[] blockedBytes = blockedMatch.Encode();
                ScenarioFiles.Save(blockedFile, blockedBytes);

                var blockedExp = ScenarioCommand.ExplainTravel(
                    new[] { "replay", blockedFile, "--explain-travel", Inv(moverId) },
                    new ScenarioCommand.PreparedReplay(blockedFile, blockedBytes, terrain));
                Require(!blockedExp.Physical.CommittedPathClear &&
                    blockedExp.Physical.BlockerId == blockerId &&
                    blockedExp.Physical.BlockerDisclosedToSeat == true &&
                    blockedExp.Physical.MinClearanceMm < blockedExp.Physical.RequiredGapMm &&
                    blockedExp.Participant.GeometricRoutable &&
                    !blockedExp.Participant.Service.Legal &&
                    blockedExp.Witness.Status == "established" &&
                    !blockedExp.Witness.Unknown &&
                    blockedExp.Witness.Turns >= 1 &&
                    blockedExp.Witness.MinClearanceMm >= blockedExp.Physical.RequiredGapMm,
                    "Disclosed obstacle cut missed blocker or verified detour witness");

                // 4. Staged hidden-depot control on one fork only: two genuine Duel.ExplainTravel calls, equal participant, divergent physical, no mutation.
                int end1 = source.Position(1);
                var clearWorld = source.Timeline.Open(source.Timeline.At(1, end1), terrain).VerifiedGame;
                var hiddenWorld = source.Timeline.Open(source.Timeline.At(1, end1), terrain).VerifiedGame;
                (int X, int Y) patchStart = default, patchEnd = default, depotCenter = default;
                int clearMover, hiddenMover, hiddenDepot;
                using (new Scenario.Edit(clearWorld))
                using (new Scenario.Edit(hiddenWorld))
                {
                    clearWorld.StageScaleDuel();
                    hiddenWorld.StageScaleDuel();
                    var patchMap = clearWorld.View(0).Layout;
                    int wall = patchMap.Scale.Wall(Hull.Worker);
                    int sightReach = clearWorld.Config.Sight(Hull.Worker) + RidgeMap.ReliefPitch * 2;
                    for (int y = RidgeLayout.MinY + 12000; patchStart == default && y <= RidgeLayout.MaxY - 12000; y += RidgeMap.ReliefPitch)
                    for (int x = RidgeLayout.OriginX + 30000; x <= RidgeLayout.OriginX + patchMap.LandMargin; x += RidgeMap.ReliefPitch)
                    {
                        var candidate = new RidgeSite(0, 1, Hull.Depot, x, y, 0, patchMap.Scale);
                        int left = x - candidate.HalfX - sightReach, right = x + candidate.HalfX + 3 * wall;
                        if (!patchMap.Fits(candidate) ||
                            !RidgeConvoy.Clear(patchMap, Hull.Worker, left, y, right, y) ||
                            !clearWorld.AuthoritativePatchClear(candidate, left, y, right))
                            continue;
                        depotCenter = (x, y); patchStart = (left, y); patchEnd = (right, y);
                        break;
                    }
                    Require(patchStart != default, "Expected local legal hidden-depot patch");
                    clearMover = clearWorld.StageScaleActor(0, Hull.Worker, patchStart);
                    hiddenMover = hiddenWorld.StageScaleActor(0, Hull.Worker, patchStart);
                    hiddenDepot = hiddenWorld.StageScaleActor(1, Hull.Depot, depotCenter);
                }
                Require(clearMover == hiddenMover &&
                    hiddenWorld.View(0).ReportedContact(hiddenDepot) == null &&
                    hiddenWorld.View(1).ReportedContact(hiddenDepot) != null &&
                    SeatPacket(clearWorld.View(0)).AsSpan().SequenceEqual(SeatPacket(hiddenWorld.View(0))),
                    "Unseen depot changed owner-visible view before order");

                var localMarch = new Directive(Maneuver.March, clearMover, patchEnd.X, patchEnd.Y, flags: OrderFlags.Direct);
                Require(clearWorld.Apply(0, localMarch) && hiddenWorld.Apply(0, localMarch) &&
                    clearWorld.OrderedNorth(clearMover).SequenceEqual(hiddenWorld.OrderedNorth(hiddenMover)),
                    "Hidden depot altered guided local march acceptance or path");

                var botBefore = hiddenWorld.View(1);
                Require(RidgeRoster.PairedReport(botBefore) && !RidgeRoster.PairedLobby(botBefore, botBefore.Own, true),
                    "Solo bot report admission conflated a recording with a human connection");
                byte[] clearStateBefore = clearWorld.SaveState();
                byte[] hiddenStateBefore = hiddenWorld.SaveState();
                byte[] clearView0Before = SeatPacket(clearWorld.View(0));
                byte[] hiddenView0Before = SeatPacket(hiddenWorld.View(0));
                byte[] hiddenView1Before = ObservationBytes(botBefore);
                Require(clearView0Before.AsSpan().SequenceEqual(hiddenView0Before),
                    "Hidden depot altered owner-visible report after identical march");

                var clearExp = clearWorld.ExplainTravel(1, first1, end1 + 1, end1 + 1, 1, clearMover);
                var hiddenExp = hiddenWorld.ExplainTravel(1, first1, end1 + 1, end1 + 1, 1, hiddenMover);
                var botAfter = hiddenWorld.View(1);
                Require(ScenarioFiles.Json(clearExp.Participant) == ScenarioFiles.Json(hiddenExp.Participant) &&
                    clearWorld.SaveState().AsSpan().SequenceEqual(clearStateBefore) &&
                    hiddenWorld.SaveState().AsSpan().SequenceEqual(hiddenStateBefore) &&
                    SeatPacket(clearWorld.View(0)).AsSpan().SequenceEqual(clearView0Before) &&
                    SeatPacket(hiddenWorld.View(0)).AsSpan().SequenceEqual(hiddenView0Before) &&
                    RidgeRoster.PairedReport(botAfter) && !RidgeRoster.PairedLobby(botAfter, botAfter.Own, true) &&
                    ObservationBytes(botAfter).AsSpan().SequenceEqual(hiddenView1Before) &&
                    hiddenWorld.View(0).ReportedContact(hiddenDepot) == null &&
                    botAfter.ReportedContact(hiddenDepot) != null,
                    "ExplainTravel mutated state/views or broke participant equivalence across hidden-depot fork");
                Require(hiddenExp.Participant.GeometricRoutable &&
                    hiddenExp.Participant.Blocker == "none" &&
                    hiddenExp.Participant.BlockerId == -1 &&
                    clearExp.Physical.CommittedPathClear &&
                    clearExp.Witness.Status == "current-route" &&
                    !clearExp.Witness.Unknown &&
                    !hiddenExp.Physical.CommittedPathClear &&
                    hiddenExp.Physical.Blocker == "structure-footprint" &&
                    hiddenExp.Physical.BlockerId == hiddenDepot &&
                    hiddenExp.Physical.BlockerDisclosedToSeat == false &&
                    hiddenExp.Witness.Status == "unknown" &&
                    hiddenExp.Witness.Unknown &&
                    hiddenExp.Witness.Reason == "undisclosed-physical-blocker" &&
                    hiddenExp.Witness.Goal == null,
                    "Hidden-depot fork leaked undisclosed blocker or missed physical divergence/unknown");

                // 5. CLI invalid flags, -1 sentinel rejection, structure rejection and file immutability.
                foreach (var bad in new[]
                {
                    new[] { "replay", sourceFile },
                    new[] { "replay", sourceFile, "--explain-travel" },
                    new[] { "replay", sourceFile, "--explain-travel", "-1" },
                    new[] { "replay", sourceFile, "--explain-travel", "0" },
                    new[] { "replay", sourceFile, "--explain-travel", "-5" },
                    new[] { "replay", sourceFile, "--explain-travel", "abc" },
                    new[] { "replay", sourceFile, "--explain-travel", "999999", "--at", "1" },
                    new[] { "replay", sourceFile, "--explain-travel", Inv(home), "--at", "1" },
                    new[] { "replay", sourceFile, "--explain-travel", Inv(workerA), "--at", "99" },
                    new[] { "replay", sourceFile, "--explain-travel", Inv(workerA), "--at", "1", "--applied", "99" },
                    new[] { "replay", sourceFile, "--explain-travel", Inv(workerA), "--at", "1", "--applied", Inv(mid1), "--inputs", "1" },
                    new[] { "replay", sourceFile, "--explain-travel", Inv(workerA), "--case", sourceFile },
                    new[] { "replay", sourceFile, "--explain-travel", Inv(workerA), "--why", Inv(workerA) },
                    new[] { "replay", sourceFile, "--explain-travel", Inv(workerA), "--seat", "0" },
                    new[] { "replay", sourceFile, "--explain-travel", Inv(workerA), "--with", Inv(home) },
                    new[] { "replay", sourceFile, "--explain-travel", Inv(workerA), "--node", Inv(homeNode) },
                    new[] { "replay", sourceFile, "--explain-travel", Inv(workerA), "--work-from", "0", "--seat", "0" },
                    new[] { "verify", sourceFile, "--explain-travel", Inv(workerA) }
                })
                {
                    bool rejected = false;
                    bool isReplay = bad[0] == "replay";
                    try
                    {
                        _ = isReplay
                            ? ScenarioCommand.ExplainTravel(bad, sourcePrepared)
                            : ScenarioCommand.ExplainTravel(bad);
                    }
                    catch (ArgumentException) { rejected = true; }
                    Require(rejected, "Accepted invalid invocation: " + string.Join(' ', bad));
                }

                var convoySize = v0.Layout.Scale.Site(Hull.Mover);
                var convoyContact = new Contact(v0.Layout.Scale) { Kind = Hull.Mover, FaceX = 1000, FaceY = 0 };
                int sideLane = RidgeConvoy.Half(convoySize.Width) + v0.Layout.Scale.Wall(Hull.Worker) + 50;
                Require(RidgeConvoy.TravelHeading(convoyContact) == RidgeHeading.QuarterTurn &&
                    RidgeConvoy.TravelHeading(ownWorkers[0]) == -1 &&
                    sideLane < v0.Layout.Scale.Gap(Hull.Worker, Hull.Mover) &&
                    RidgeConvoy.AlignedTrafficClear(v0.Layout.Scale, Hull.Worker, sideLane, -200, sideLane, 200, -1,
                        Hull.Mover, 0, 0, 0, 0, 0) &&
                    !RidgeConvoy.AlignedTrafficClear(v0.Layout.Scale, Hull.Worker, sideLane, -200, sideLane, 200, -1,
                        Hull.Mover, 0, 0, 0, 0, RidgeConvoy.TravelHeading(convoyContact)),
                    "Shared straight convoy strip or vehicle travel heading regression");

                Require(ScenarioFiles.Read(sourceFile).AsSpan().SequenceEqual(archive) &&
                    ScenarioFiles.Read(gatherFile).AsSpan().SequenceEqual(gatherBytes) &&
                    ScenarioFiles.Read(blockedFile).AsSpan().SequenceEqual(blockedBytes),
                    "Archive bytes on disk changed during --explain-travel");
            }
            finally
            {
                if (temp.Exists) temp.Delete(true);
            }
        }

        internal const string TravelClaimRecipe = "travel-return-claim";
        internal sealed record TravelClaimInputs(int Tick, int Seeker, int Carrier, int Node, int Cargo, int Slot);
        internal static readonly TravelClaimInputs TravelClaim = new(158, 9, 13, 3, 8, 4);

        internal static bool AtTravelClaim(Duel game, TravelClaimInputs expected)
        {
            if (expected != TravelClaim || !game.Solo || game.StagedSource || game.Tick != expected.Tick)
                return false;
            var view = game.View(0);
            return view.ReportedContact(expected.Seeker) is { Seat: 0, Kind: Hull.Worker } &&
                view.ReportedContact(expected.Carrier) is { Seat: 0, Kind: Hull.Worker, State: Work.Return } carrier &&
                carrier.Cargo == expected.Cargo && game.HarvestSample(expected.Carrier).Face == expected.Slot;
        }

        private static void CheckTravelClaim()
        {
            var (game, expected) = Scenario.Situation.Load<TravelClaimInputs>(TravelClaimRecipe, startGameplay: false);
            var match = game.Recording!.Capture();
            var command = match.Input(0);
            Require(match.StartTick == expected.Tick && match.InputCount == 1 && command.Seat == 0 &&
                command.Order.Same(new Directive(Maneuver.Gather, expected.Seeker, expected.Node)),
                "Wrong recorded pickup claim");
            string archive = Path.Combine("Tests", "Fixtures", "Situations", TravelClaimRecipe, "original.rcm");
            Require(match.Encode().AsSpan().SequenceEqual(ScenarioFiles.Read(archive)),
                "Pickup claim recording differs from its tracked source");
            VerifyRetainedPickupClaim(match, archive, expected.Tick, match.InputCount, game.CheckpointTerrain.DepositGround());
        }

        private static void VerifyRetainedPickupClaim(
            RecordedMatch match, string archiveFile, int tick, int applied, RidgeMap terrain)
        {
            static string Inv(int value) => value.ToString(CultureInfo.InvariantCulture);

            byte[] diskBefore = ScenarioFiles.Read(archiveFile);
            var (first, cursorApplied, _) = ScenarioCommand.Position(match, tick, applied, -1);
            Require(cursorApplied == applied && cursorApplied > first, "Expected applied player Gather cursor");
            var gatherInput = match.Input(cursorApplied - 1);
            Require(gatherInput.Tick == tick && gatherInput.Accepted &&
                gatherInput.Origin == InputOrigin.Player && gatherInput.Order.Action == Maneuver.Gather,
                "Expected accepted player Gather order at retained pickup cut");

            int seat = gatherInput.Seat, seekerId = gatherInput.Order.Unit, node = gatherInput.Order.X;
            var live = match.Timeline.Open(match.Timeline.At(tick, cursorApplied), terrain).VerifiedGame;
            byte[] stateBefore = live.SaveState();

            var priorLive = match.Timeline.Open(match.Timeline.At(tick, cursorApplied - 1), terrain).VerifiedGame;
            Require(priorLive.Apply(seat, gatherInput.Order) &&
                priorLive.SaveState().AsSpan().SequenceEqual(stateBefore),
                "Independent replay of prior tick state plus recorded Gather order diverged");

            var view = live.View(seat);
            var carrierContact = view.Units.Single(c =>
                c.Seat == seat && c.Kind == Hull.Worker && c.State == Work.Return && c.Cargo > 0);
            int carrierId = carrierContact.Id;

            var prepared = new ScenarioCommand.PreparedReplay(archiveFile, diskBefore, terrain);
            string expectedHash = ScenarioFiles.Hash(stateBefore);
            var carrierExp = ScenarioCommand.ExplainTravel(
                new[] { "replay", archiveFile, "--explain-travel", Inv(carrierId),
                    "--at", Inv(tick), "--applied", Inv(cursorApplied) }, prepared);
            var availExp = ScenarioCommand.ExplainTravel(
                new[] { "replay", archiveFile, "--explain-travel", Inv(seekerId),
                    "--at", Inv(tick), "--applied", Inv(cursorApplied) }, prepared);

            int claimedSlot = carrierExp.Physical.Slot;
            var claimedPt = view.Layout.PickupAt(node, claimedSlot);
            Require(RidgeActions.KilnClosed(view.HomeWorks) &&
                live.IsColdHome(seat) &&
                view.HomeWorks.Phase == SitePhase.Cold &&
                !view.HomeWorks.Online,
                "Expected Cold offline home works on retained pickup cut");
            Require(carrierExp.BeforeStateHash == expectedHash &&
                carrierExp.AfterStateHash == expectedHash &&
                carrierExp.Physical.Returning &&
                carrierExp.Physical.State == nameof(Work.Return) &&
                carrierExp.Physical.NodeId == node &&
                claimedSlot >= 0 &&
                (carrierExp.Participant.Target[0], carrierExp.Participant.Target[1]) != claimedPt &&
                carrierExp.Participant.Service.Kind == "delivery" &&
                !carrierExp.Participant.Service.Legal &&
                carrierExp.Participant.Service.Reason == "cold-shop" &&
                !carrierExp.Physical.ServicePhysicallyLegal &&
                carrierExp.Physical.ServiceReason == "cold-shop" &&
                carrierExp.Witness.Status == "unknown" &&
                carrierExp.Witness.Unknown &&
                carrierExp.Witness.Reason == "bounded-search-unestablished",
                "Returning carrier retained-slot or Cold home delivery refusal mismatch");

            int availSlot = availExp.Physical.Slot;
            var availPt = view.Layout.PickupAt(node, availSlot);
            var seekerPos = (availExp.Physical.MapPosition[0], availExp.Physical.MapPosition[1]);
            Require(availExp.BeforeStateHash == expectedHash &&
                availExp.AfterStateHash == expectedHash &&
                availSlot >= 0 && availSlot != claimedSlot &&
                seekerPos == claimedPt &&
                seekerPos != availPt &&
                live.BlocksPickupClaim(seekerId, carrierId, node, claimedSlot) &&
                live.EvaluatePickupStand(seekerId, node, claimedSlot) == (false, "pickup-reserved") &&
                !live.BlocksPickupClaim(seekerId, carrierId, node, availSlot) &&
                live.EvaluatePickupStand(seekerId, node, availSlot) == (true, "legal-pickup-order") &&
                availExp.Participant.Service.Kind == "pickup" &&
                availExp.Participant.Service.Legal &&
                availExp.Participant.Service.Reason == "legal-pickup-order" &&
                availExp.Physical.CommittedPathClear &&
                availExp.Physical.ServicePhysicallyLegal &&
                availExp.Physical.ServiceReason == "legal-pickup-order" &&
                availExp.Witness.Status == "current-route" &&
                !availExp.Witness.Unknown &&
                availExp.Witness.Waypoints.Length > 0,
                "Competing worker failed to reject returning carrier's retained slot or certify open slot");

            var witnessAlt = live.QueryControlledPickupWitness(seekerId);
            var witnessHeldOnly = live.QueryControlledPickupWitness(seekerId, new[] { claimedSlot });
            var witnessInactive = live.QueryControlledPickupWitness(seekerId, activeReady: false);
            Require(availExp.Participant.Service.OpenPickups >= 2 &&
                witnessAlt.Status == "established" &&
                !witnessAlt.Unknown &&
                witnessAlt.Reason == "verified-alternative" &&
                witnessAlt.Face == "pickup" &&
                witnessAlt.Slot != claimedSlot &&
                witnessAlt.Waypoints.Length > 0 &&
                !live.BlocksPickupClaim(seekerId, carrierId, node, witnessAlt.Slot) &&
                witnessHeldOnly.Status == "unknown" &&
                witnessHeldOnly.Unknown &&
                witnessHeldOnly.Reason == "bounded-search-unestablished" &&
                witnessHeldOnly.Goal == null &&
                witnessHeldOnly.Slot == -1 &&
                witnessInactive.Status == "unknown" &&
                witnessInactive.Unknown &&
                witnessInactive.Reason == "actor-or-seat-inactive" &&
                live.SaveState().AsSpan().SequenceEqual(stateBefore) &&
                ScenarioFiles.Read(archiveFile).AsSpan().SequenceEqual(diskBefore),
                "Controlled witness proposed held pickup claim, misreported blocked/incomplete state, or mutated state");

            match.Timeline.Open(match.Timeline.At(tick, cursorApplied), terrain)
                .VerifiedGame.VerifyRetainedPickupMutations(seekerId, carrierId, node, claimedSlot);
            Require(ScenarioFiles.Read(archiveFile).AsSpan().SequenceEqual(diskBefore),
                "Archive bytes on disk changed during retained pickup verification");
        }
    }

    public sealed partial class Duel
    {
        internal bool IsColdHome(int seat) => ColdShop(seat);

        internal bool AuthoritativePatchClear(RidgeSite site, int left, int y, int right) =>
            CurrentPassages.Fits(site) && RidgeConvoy.Clear(CurrentPassages, Hull.Worker, left, y, right, y);

        internal bool BlocksPickupClaim(int seekerId, int otherId, int node, int slot) =>
            Find(seekerId) is Unit seeker && Find(otherId) is Unit other &&
            (uint)slot < RidgeLayout.SlotCount &&
            BlocksPickupSlot(seeker, other, node, slot, layout.PickupAt(node, slot));

        internal (bool Legal, string Reason) EvaluatePickupStand(int actorId, int node, int slot)
        {
            Unit actor = Find(actorId) ?? throw new ArgumentException("Unknown actor.", nameof(actorId));
            bool hasNode = (uint)node < (uint)layout.DrySites;
            bool active = hasNode && layout.Active(Config, node);
            int ore = hasNode ? remaining[node] : -1;
            var pt = hasNode && (uint)slot < RidgeLayout.SlotCount ? CurrentPassages.PickupAt(node, slot) : default;
            bool ok = PhysicalPickupStandLegal(actor, node, hasNode, active, ore, slot, pt, out string reason);
            return (ok, reason);
        }

        internal TravelWitness QueryControlledPickupWitness(
            int actorId, int[]? candidateSlots = null, bool activeReady = true,
            bool includeHeldSlotCandidate = false, int heldSlot = -1)
        {
            Unit actor = Find(actorId) ?? throw new ArgumentException("Unknown actor.", nameof(actorId));
            int seat = actor.Seat;
            DuelView view = View(seat);
            Contact me = new RuleQuery(view).Contact(actor.Id)
                ?? throw new InvalidOperationException("Owner view omitted its live mobile actor.");
            var participant = BuildParticipantTravel(view, me, out var disclosedObstacles, out var serviceCandidates);

            int physNode = actor.NodeId >= 0 ? actor.NodeId : actor.LoadNode;
            bool hasPhysNode = (uint)physNode < (uint)layout.DrySites;
            if (includeHeldSlotCandidate && hasPhysNode && (uint)heldSlot < RidgeLayout.SlotCount &&
                !serviceCandidates.Any(c => c.Face == "pickup" && c.Slot == heldSlot))
            {
                serviceCandidates.Add((view.Layout.PickupAt(physNode, heldSlot), -1, "pickup", heldSlot));
            }
            if (candidateSlots != null)
                serviceCandidates.RemoveAll(c => c.Face != "pickup" || Array.IndexOf(candidateSlots, c.Slot) < 0);

            var physicalObstacles = BuildPhysicalObstacles(actor, seat, view);
            bool depositActive = hasPhysNode && layout.Active(Config, physNode);
            int authOre = hasPhysNode ? remaining[physNode] : -1;
            var blockedSweep = new SweepCheck(false, true, "occupied-hull-gap", -1, true, Scale.Gap(actor.Kind, Hull.Worker), 0);

            return BuildTravelWitness(actor, activeReady, view, me, participant, blockedSweep,
                servicePhysLegal: false, physNode, hasPhysNode, depositActive, authOre,
                Array.Empty<(int X, int Y)>(), (actor.TargetX, actor.TargetY),
                disclosedObstacles, physicalObstacles, serviceCandidates);
        }

        internal void VerifyRetainedPickupMutations(int seekerId, int carrierId, int node, int claimedSlot)
        {
            Unit seeker = Find(seekerId) ?? throw new ArgumentException("Unknown seeker.", nameof(seekerId));
            Unit carrier = Find(carrierId) ?? throw new ArgumentException("Unknown carrier.", nameof(carrierId));
            var pt = layout.PickupAt(node, claimedSlot);

            var heldWitness = QueryControlledPickupWitness(seekerId, new[] { claimedSlot });
            if (!BlocksPickupSlot(seeker, carrier, node, claimedSlot, pt) ||
                RidgeLane(seeker, node) == claimedSlot ||
                EvaluatePickupStand(seekerId, node, claimedSlot) != (false, "pickup-reserved") ||
                heldWitness.Status != "unknown" || !heldWitness.Unknown ||
                heldWitness.Reason != "bounded-search-unestablished")
                throw new InvalidOperationException("Baseline returning carrier pickup claim failed.");

            using (new Scenario.Edit(this))
            {
                bool oldDrop = carrier.DropOnly;
                try
                {
                    carrier.DropOnly = true;
                    var dropWitness = QueryControlledPickupWitness(seekerId, new[] { claimedSlot });
                    if (!BlocksPickupSlot(seeker, carrier, node, claimedSlot, pt) ||
                        RidgeLane(seeker, node) == claimedSlot ||
                        EvaluatePickupStand(seekerId, node, claimedSlot) != (false, "pickup-reserved") ||
                        dropWitness.Status != "unknown" || !dropWitness.Unknown ||
                        dropWitness.Reason != "bounded-search-unestablished")
                        throw new InvalidOperationException("DropOnly retained pickup claim diverged from production owner.");
                }
                finally
                {
                    carrier.DropOnly = oldDrop;
                }
            }

            if (!Apply(carrier.Seat, new Directive(Maneuver.Stop, carrierId)) ||
                (seeker.MapX, seeker.MapY) != pt)
                throw new InvalidOperationException("Expected Stop release with seeker positioned at claimed stand.");
            var releasedWitness = QueryControlledPickupWitness(seekerId, new[] { claimedSlot });
            if (BlocksPickupSlot(seeker, carrier, node, claimedSlot, pt) ||
                PickupSlotClaimed(seeker, node, claimedSlot, pt) ||
                RidgeLane(seeker, node) != claimedSlot ||
                EvaluatePickupStand(seekerId, node, claimedSlot) != (true, "legal-pickup-order") ||
                releasedWitness.Status != "at-stand" || releasedWitness.Unknown ||
                releasedWitness.Reason != "serviceable-at-position" ||
                releasedWitness.Slot != claimedSlot || releasedWitness.Turns != 0 ||
                releasedWitness.Waypoints.Length != 0)
                throw new InvalidOperationException("Releasing carrier task did not free the current pickup stand.");

            if (!Apply(carrier.Seat, new Directive(Maneuver.March, carrierId, pt.X, pt.Y, flags: OrderFlags.Direct)) ||
                carrier.NodeId >= 0 || carrier.Slot >= 0)
                throw new InvalidOperationException("Expected direct march onto released pickup stand.");
            var reclaimWitness = QueryControlledPickupWitness(seekerId, new[] { claimedSlot });
            var forcedReclaimWitness = QueryControlledPickupWitness(
                seekerId, new[] { claimedSlot }, includeHeldSlotCandidate: true, heldSlot: claimedSlot);
            if (!BlocksPickupSlot(seeker, carrier, node, claimedSlot, pt) ||
                RidgeLane(seeker, node) == claimedSlot ||
                EvaluatePickupStand(seekerId, node, claimedSlot) != (false, "pickup-reserved") ||
                reclaimWitness.Status != "unknown" || !reclaimWitness.Unknown ||
                reclaimWitness.Reason != "bounded-search-unestablished" ||
                forcedReclaimWitness.Status != "unknown" || !forcedReclaimWitness.Unknown ||
                forcedReclaimWitness.Reason != "bounded-search-unestablished")
                throw new InvalidOperationException("AssignedTarget pickup re-claim diverged from production owner.");
        }
    }
}
