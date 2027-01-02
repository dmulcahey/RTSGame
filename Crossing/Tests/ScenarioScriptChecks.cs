#nullable enable
using System;
using System.Globalization;
using System.IO;
using System.Linq;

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
            var paid = ScenarioScript.Run(production, source, branch =>
            {
                ++forks;
                Require(branch.Tick == 1 && branch.Paused && branch.CanWatch && branch.Recording == null, "Script observer timing");
            });
            Require(forks == 1 && ScenarioScript.Assertions(production) == 20 && paid.InputCount == 3 &&
                paid.Input(2).Order.Action == Maneuver.Train && !paid.Staged, "Script conditions, order count or provenance");
            RecordedMatch.Decode(paid.Encode()).Verify();
            Require(ScenarioScript.Run(production, source).FinalFingerprint == paid.FinalFingerprint, "Repeated fork diverged");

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

            const string ai = @"{""version"":3,""tick"":1,""ai"":[1],""steps"":[
                {""expect"":{""view.Paused"":false}},{""advance"":90},{""ai"":[]},{""advance"":90},
                {""expect"":{""view.Tick"":181}}]}";
            var fresh = ScenarioScript.Run(ai, source);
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
            var inactive = ScenarioScript.Run(replay.Replace(@"""steps""", @"""ai"":[],""steps"""),fresh);
            inactive.Verify();
            Require(inactive.InputCount == 0 && inactive.FinalFingerprint != fresh.FinalFingerprint,
                "Explicitly disabling controllers reused recorded decisions");
            ScriptFailures(source);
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
    }
}
