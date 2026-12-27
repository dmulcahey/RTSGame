#nullable enable
using System;
using System.IO;
using System.Linq;

namespace Crossing
{
    public static partial class DuelChecks
    {
        private static void ScenarioPolling()
        {
            var game = Match(solo:true);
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
            Require(setup.InputCount == 0 && !setup.Fork(0).BothReady, "Solo zero-tick predeployment changed");
            var source = ScenarioRules.Capture(RidgeConfig.Standard, ScenarioRules.DefaultSeed, 0, 3, solo:true);
            source.Verify();
            Require(source.WorldScale && !source.Staged && source.Input(0).Origin == InputOrigin.Player &&
                source.Input(1).Origin == InputOrigin.Controller && source.Fork(1).BothReady,
                "Solo setup did not record human and host deployment");
            const string edit = @"{""version"":2,""tick"":0,""applied"":0,""steps"":[
                {""advance"":1},{""expect"":{""view.WorldScale"":true,""view.ConfigRevision"":0,""view.Rule.fog"":1}},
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

        // Survey and combat comparisons share a player-only prefix. Exercise
        // both an in-tick handoff and a later cut between periodic marks.
        // The short production run belongs here because a final fingerprint
        // alone cannot detect a missing intermediate verification point.
        private static void NestedSurveyCuts()
        {
            const int seed=ScenarioRules.DefaultSeed;
            var rules=RidgeConfig.Standard;
            Require(RidgeMap.TryRollBoard(seed,false,rules.CoverCount,null,out var board,relief:true),
                "Nested survey opening");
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
            const string script=@"{""version"":2,""tick"":0,""applied"":0,""steps"":[
                {""advance"":1},{""ai"":[]},{""advance"":1},{""expect"":{""view.Tick"":2}}]}";
            var source=ScenarioScript.Run(script,both);
            var bytes=source.Encode();
            var expected=new[]{(0,0),(0,1),(1,2),(2,2)};
            Require(source.Marks.Select(m=>(m.Tick,m.Applied)).SequenceEqual(expected),
                "Opening or branch cut missing from control");
            var coast=ScenarioCommand.RecordRelief(bytes,script,1,2,RidgeMap.CapeVersion);
            var raised=ScenarioCommand.RecordRelief(coast.Encode(),script,1,2,RidgeMap.HeadlandVersion);
            var control=raised.Encode();
            var bank=raised.Fork(2);
            var gullies=ScenarioCommand.RecordRelief(control,script,1,2,RidgeMap.GullyVersion);
            var v17=gullies.Encode();
            var transit=ScenarioCommand.RecordCombat(v17,RidgeCombatRules.Transit);
            var outcrops=ScenarioCommand.RecordRelief(v17,script,1,2,RidgeMap.OutcropVersion);
            var v18=outcrops.Encode();
            var outcropTransit=ScenarioCommand.RecordCombat(v18,RidgeCombatRules.Transit);
            var foreland=ScenarioCommand.RecordRelief(v18,script,1,2,RidgeMap.ForelandVersion);
            var v19=foreland.Encode();
            var forelandTransit=ScenarioCommand.RecordCombat(v19,RidgeCombatRules.Transit);
            var terraces=ScenarioCommand.RecordRelief(v19,script,1,2,RidgeMap.TerraceVersion);
            var v20=terraces.Encode();
            var terraceTransit=ScenarioCommand.RecordCombat(v20,RidgeCombatRules.Transit);
            var folds=ScenarioCommand.RecordRelief(v20,script,1,2,RidgeMap.FoldVersion);
            var foldedGuard=ScenarioCommand.RecordCombat(folds.Encode(),RidgeCombatRules.Grounded);
            var district=ScenarioCommand.RecordCombat(bytes,RidgeCombatRules.District);
            foreach(var replay in new[]{coast,raised,gullies,transit,outcrops,outcropTransit,foreland,forelandTransit,terraces,terraceTransit,folds,foldedGuard,district})
            {
                replay.Verify();
                Require(replay.Marks.Select(m=>(m.Tick,m.Applied)).SequenceEqual(expected) &&
                    !replay.Marks[1].Hash.SequenceEqual(source.Marks[1].Hash),
                    "Lost branch cut or reused the source fingerprint");
            }
            Require(coast.Fork(2).View(0).Layout.BoardVersion==RidgeMap.CapeVersion &&
                bank.BoardVersion==RidgeMap.HeadlandVersion && bank.View(0).Layout.Headlands && !bank.View(0).Layout.Gullies &&
                gullies.CombatRules==RidgeCombatRules.Original && transit.CombatRules==RidgeCombatRules.Transit &&
                outcrops.CombatRules==RidgeCombatRules.Original && outcropTransit.CombatRules==RidgeCombatRules.Transit &&
                district.CombatRules==RidgeCombatRules.District && control.SequenceEqual(raised.Encode()) &&
                foreland.CombatRules==RidgeCombatRules.Original && forelandTransit.CombatRules==RidgeCombatRules.Transit &&
                v17.SequenceEqual(gullies.Encode()) && v18.SequenceEqual(outcrops.Encode()) && v19.SequenceEqual(foreland.Encode()) &&
                terraces.CombatRules==RidgeCombatRules.Original && terraceTransit.CombatRules==RidgeCombatRules.Transit &&
                v20.SequenceEqual(terraces.Encode()) && folds.CombatRules==RidgeCombatRules.Original &&
                foldedGuard.CombatRules==RidgeCombatRules.Grounded,
                "Comparison changed its source or failed to activate");
            foreach(var (replay,previous,version) in new[]{
                (gullies,raised,RidgeMap.GullyVersion),(transit,raised,RidgeMap.GullyVersion),
                (outcrops,gullies,RidgeMap.OutcropVersion),(outcropTransit,gullies,RidgeMap.OutcropVersion),
                (foreland,outcrops,RidgeMap.ForelandVersion),(forelandTransit,outcrops,RidgeMap.ForelandVersion),
                (terraces,foreland,RidgeMap.TerraceVersion),(terraceTransit,foreland,RidgeMap.TerraceVersion),
                (folds,terraces,RidgeMap.FoldVersion),(foldedGuard,terraces,RidgeMap.FoldVersion) })
            {
                bool folded=version==RidgeMap.FoldVersion;
                bool stepped=version==RidgeMap.TerraceVersion || folded;
                bool slopes=version==RidgeMap.ForelandVersion || stepped;
                bool beds=version==RidgeMap.OutcropVersion || slopes;
                var expectedMap=(folded ? board.WithFolds() : stepped ? board.WithTerraces() : slopes ? board.WithForeland() :
                    beds ? board.WithOutcrops() : board.WithGullies()).AtScale();
                var end=RecordedMatch.Read(replay.Encode()).Fork(2);
                Require(end.BoardVersion==version && end.BoardCode==expectedMap.Code &&
                    end.CombatRules==replay.CombatRules && !replay.Staged &&
                    !replay.Marks[1].Hash.SequenceEqual(previous.Marks[1].Hash),"Survey or combat identity reused");
                foreach(int seat in new[]{0,1})
                {
                    SeatPacket(end.View(seat),out var packet);
                    Require(packet.Seat==seat && packet.Layout.Headlands && packet.Layout.Gullies &&
                        packet.Layout.Outcrops==beds && packet.Layout.Foreland==slopes &&
                        packet.Layout.Terraces==stepped && packet.Layout.Folded==folded &&
                        packet.Layout.SameSurvey(expectedMap) &&
                        packet.CombatRules==replay.CombatRules,
                        $"Lost v{version} in a private seat packet");
                }
            }
            // A straight playthrough reaches the same command count and
            // final state without either extra mark. The script inserts a
            // new cut at tick one. It must fail the byte preimage check.
            var straight=new Duel(Arena.Ridge,Side.Custodians,Side.FarShore,rules,survey:board.WithHeadlands());
            using(var recorder=Scenario.Record(straight,watch:true,seed:seed))
            {
                Require(straight.Apply(0,Ready) && straight.Apply(1,Ready),"Straight control deployment");
                straight.Step();
                straight.Step();
                var uninterrupted=recorder.Capture();
                Require(uninterrupted.FinalFingerprint==raised.FinalFingerprint &&
                    uninterrupted.InputCount==raised.InputCount && uninterrupted.Marks.Length<raised.Marks.Length,
                    "Straight control failed to isolate the extra cut");
                try
                {
                    ScenarioCommand.RecordRelief(uninterrupted.Encode(),script,1,2,RidgeMap.GullyVersion);
                    throw new Exception("Accepted a changed source archive");
                }
                catch(InvalidDataException e) when(e.Message.StartsWith($"Fresh v{RidgeMap.HeadlandVersion} control changed archive",StringComparison.Ordinal)) { }
            }
            RejectRecording(()=>ScenarioCommand.RecordRelief(coast.Encode(),script,1,2,RidgeMap.GullyVersion),
                "v15 skipped the v16 control");
            RejectRecording(()=>ScenarioCommand.RecordRelief(gullies.Encode(),script,1,2,RidgeMap.GullyVersion),
                "v17 as its own control");
            RejectRecording(()=>ScenarioCommand.RecordRelief(control,script,1,2,RidgeMap.OutcropVersion),
                "v16 skipped the v17 control");
            RejectRecording(()=>ScenarioCommand.RecordRelief(outcrops.Encode(),script,1,2,RidgeMap.OutcropVersion),
                "v18 as its own control");
            RejectRecording(()=>ScenarioCommand.RecordRelief(v17,script,1,2,RidgeMap.ForelandVersion),
                "v17 skipped the v18 control");
            RejectRecording(()=>ScenarioCommand.RecordRelief(foreland.Encode(),script,1,2,RidgeMap.ForelandVersion),
                "v19 as its own control");
            RejectRecording(()=>ScenarioCommand.RecordRelief(v18,script,1,2,RidgeMap.TerraceVersion),
                "v18 skipped the v19 control");
            RejectRecording(()=>ScenarioCommand.RecordRelief(terraces.Encode(),script,1,2,RidgeMap.TerraceVersion),
                "v20 as its own control");
            RejectRecording(()=>ScenarioCommand.RecordRelief(forelandTransit.Encode(),script,1,2,RidgeMap.TerraceVersion),
                "Transit as the v19 Original control");
            RejectRecording(()=>ScenarioCommand.RecordRelief(v19,script,1,2,RidgeMap.FoldVersion),
                "v19 skipped the terrace control");
            RejectRecording(()=>ScenarioCommand.RecordRelief(folds.Encode(),script,1,2,RidgeMap.FoldVersion),
                "folds as their own control");
            RejectRecording(()=>ScenarioCommand.RecordRelief(terraceTransit.Encode(),script,1,2,RidgeMap.FoldVersion),
                "Transit as the v20 Original control");
            foreach(var ruleset in new[]{RidgeCombatRules.District,RidgeCombatRules.Transit})
            {
                var other=ScenarioCommand.RecordCombat(control,ruleset);
                RejectRecording(()=>ScenarioCommand.RecordRelief(other.Encode(),script,1,2,RidgeMap.GullyVersion),
                    $"{ruleset} as an Original survey control");
                var alternative=ruleset==RidgeCombatRules.Transit ? transit : ScenarioCommand.RecordCombat(v17,ruleset);
                RejectRecording(()=>ScenarioCommand.RecordRelief(alternative.Encode(),script,1,2,RidgeMap.OutcropVersion),
                    $"{ruleset} as the v17 Original control");
                var apron=ruleset==RidgeCombatRules.Transit ? outcropTransit : ScenarioCommand.RecordCombat(v18,ruleset);
                RejectRecording(()=>ScenarioCommand.RecordRelief(apron.Encode(),script,1,2,RidgeMap.ForelandVersion),
                    $"{ruleset} as the v18 Original control");
            }
            RejectRecording(()=>ScenarioCommand.RecordRelief(bytes,script,1,2,RidgeMap.HeadlandVersion),
                "v14 cannot stand in for the v15 headland control");
            RejectRecording(()=>ScenarioCommand.RecordRelief(bytes,script,1,1,RidgeMap.CapeVersion),
                "unreachable command count after the commitment tick");
            var bad=RecordedMatch.Read(bytes);
            bad.Marks[1].Hash[0]^=1;
            RejectRecording(bad.Verify,"changed in-tick branch fingerprint with a valid final state");
        }

        internal static void ScenarioScriptChecks()
        {
            NestedSurveyCuts();
            RecordedAdmin();
            ScenarioPolling();
            var game = Match(solo:true);
            using var recorder = game.Record(41, 13, watch:true);
            game.Step();
            Order(game, 0, Maneuver.Pause, 1);
            Order(game, 0, Maneuver.Pause, 0);
            Advance(game, 4);
            var source = recorder.Capture();
            byte[] archive = source.Encode();

            // A legacy detached simulation would hold at the pause. Playback
            // must drain the exact remaining input, including its receipt.
            const string resume = @"{""version"":2,""tick"":1,""applied"":1,""steps"":[
                {""waitUntil"":{""timeout"":1,""expect"":{""view.Paused"":true}}},
                {""expect"":{""view.Paused"":true}}, {""advance"":1},
                {""expect"":{""view.Paused"":false,""view.Tick"":2}},
                {""waitUntil"":{""timeout"":3,""expect"":{""view.Tick"":5}}}]}";
            var resumed = ScenarioScript.Run(resume, RecordedMatch.Read(archive));
            resumed.Verify();
            Require(resumed.InputCount == 1 && resumed.Input(0).Tick == 1 &&
                resumed.Input(0).Order.Action == Maneuver.Pause && resumed.Input(0).Accepted &&
                resumed.FinalFingerprint == source.FinalFingerprint, "Recorded resume changed the original clock");
            var alternate = ScenarioScript.Run(resume.Replace(@"{""waitUntil"":{""timeout"":3,""expect"":{""view.Tick"":5}}}",
                @"{""order"":{""action"":""Pause"",""unit"":1}},{""expect"":{""view.Paused"":true}}"), source);
            alternate.Verify();
            Require(alternate.InputCount == 2 && alternate.Input(0).Tick == 1 && alternate.Input(1).Tick == 2 &&
                alternate.EndTick == 2 && alternate.Fork(2).Paused, "Intervention discarded its verified prefix");

            // Restore between two inputs in the same tick, pay once, and
            // track both the original ticket and the resulting head count.
            const string production = @"{
                ""version"":2,""tick"":1,""applied"":1,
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
            const string cancel = @"{""version"":2,""tick"":2,""steps"":[
                {""actors"":{""home"":{""id"":3,""kind"":""Base""}}},
                {""remember"":{""stock"":""view.Stock"",""price"":""home.job.Alloy"",""ticket"":""home.job.Id""}},
                {""order"":{""action"":""CancelJob"",""unit"":""home"",""x"":""$ticket""}},
                {""waitUntil"":{""timeout"":1,""expect"":{""home.jobs"":0,""view.Stock"":{""delta"":""$stock"",""eq"":""$price""}}}}
            ]}";
            var refund = ScenarioScript.Run(cancel, paid);
            refund.Verify();
            Require(refund.EndTick == 2 && refund.InputCount == 1 && paid.Fork(2).View(0).Units.Single(u => u.Id == 3).Jobs.Length == 1,
                "Immediate refund changed paid history or consumed an extra tick");

            const string ai = @"{""version"":2,""tick"":1,""ai"":[1],""steps"":[
                {""expect"":{""view.Paused"":false}},{""advance"":90},{""ai"":[]},{""advance"":90},
                {""expect"":{""view.Tick"":181}}]}";
            var fresh = ScenarioScript.Run(ai, source);
            fresh.Verify();
            Require(fresh.Inputs.Any(i => i.Origin == InputOrigin.Decision) &&
                fresh.Inputs.All(i => i.Seat == 1 && i.Tick < 91), "Fresh AI selection or stop");
            // Controller memory and commands are consumed from the recording,
            // even when fresh planning would have selected another seat.
            const string replay = @"{""version"":2,""tick"":1,""applied"":0,""steps"":[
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
            const string staged = @"{""version"":2,""tick"":5,""steps"":[{""expect"":{""view.Tick"":5}}]}";
            var marked = RecordedMatch.Read(ScenarioScript.Run(staged, recorder.Capture()).Encode());
            marked.Verify();
            Require(marked.Staged && marked.InputCount == 0 && !source.Staged, "Staged fork lost provenance or relabelled original");
            Console.WriteLine($"PASS scenario script v{ScenarioScript.Version}, paid release by {paid.EndTick}, refund, staging, private views, clock, " +
                $"AI, {fresh.InputCount} fresh records, failure archives, schema rejection");
        }

        private static void ScriptFailures(RecordedMatch source)
        {
            static string Script(string steps) => "{\"version\":2,\"tick\":1,\"steps\":[" + steps + "]}";
            const string tick = "{\"expect\":{\"view.Tick\":1}}";
            foreach (string invalid in new[]
            {
                Script(""), Script("{\"advance\":1}"), Script(tick).Replace("\"version\":2", "\"version\":3"),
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

            void Failure(string json, int at, params string[] fragments)
            {
                try { ScenarioScript.Run(json, source); throw new Exception("Missed scenario failure"); }
                catch (InvalidOperationException ex)
                {
                    Require(fragments.All(ex.Message.Contains), "Missing live diagnostics: " + ex.Message);
                    Require(ex.Data["ScenarioRun"] is RecordedMatch, "Missing failure archive");
                    var failed = (RecordedMatch)ex.Data["ScenarioRun"]!;
                    Require(failed.EndTick == at, "Stale failure tick");
                    failed.Verify();
                }
            }
            Failure(Script("{\"waitUntil\":{\"timeout\":3,\"expect\":{\"view.Tick\":8}}}"), 4,
                "step 1, tick 4", "timeout", "expected eq 8, actual 4", "Stock=");
            Failure(Script("{\"order\":{\"seat\":1,\"action\":\"Pause\",\"unit\":1}}," + tick), 1,
                "step 1, tick 1", "actual rejected");
            Failure(Script("{\"actors\":{\"a\":{\"kind\":\"Worker\"}}}," + tick), 1, "one match");
            Failure(Script("{\"advance\":5}," + tick), 5, "recording ends at tick 5");
            Failure(Script("{\"ai\":[]},{\"advance\":1}," + tick).Replace("\"tick\":1", "\"tick\":1,\"applied\":1"), 1,
                "clock held", "Paused=True");
        }
    }
}
