"""Fabricated controls for the offscreen analyzer. These are not game measurements."""
from contextlib import redirect_stderr, redirect_stdout
import io
import json
import os
import struct
import tempfile
import unittest
from pathlib import Path
from unittest.mock import patch

import watch


class ReplayTests(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.folder = Path(temp.name)
        self.source = self.folder / "source.rcm"
        self.source.write_bytes(b"synthetic archive")
        self.base = ["--output", str(self.folder), "--replay", str(self.source)]
        self.command = self.base + ["--stop", "bridge", "23", "--inputs", "0", "--view", "east",
                                    "--pose", "1", "2", "3", "40", "45", "-24"]
        self.args = watch.parse_case(self.command)
        self.frame = self.folder / "bridge.png"
        self.frame.write_bytes(b"\x89PNG\r\n\x1a\n\0\0\0\rIHDR" + struct.pack(">II", 1440, 900) +
                               b"synthetic frame\0\0\0\0IEND\xaeB\x60\x82")
        self.stop = dict(name="bridge", tick=23, pov=1, camera="pose", sourceSha256=watch.digest(self.source),
                         first=6, applied=6, last=13, rate=30, rendered=3, seconds=23/30, distance=40,
                         centre=dict(x=1, y=2, z=3), pitch=45, yaw=336, frameSha256=watch.digest(self.frame))

    def test_private_match_permissions(self):
        self.source.chmod(0o600)
        watch.private_file(self.source)
        for mode in (0o640, 0o604):
            self.source.chmod(mode)
            with self.assertRaisesRegex(ValueError, "owner-only"):
                watch.private_file(self.source)
        self.source.chmod(0o600)
        other = self.folder / "alias"
        other.symlink_to(self.source)
        with self.assertRaisesRegex(ValueError, "owner-only"):
            watch.private_file(other)
        self.folder.chmod(0o750)
        with self.assertRaisesRegex(ValueError, "owner-only"):
            watch.private_file(self.source)

    def test_measurements_never_share_an_offscreen_slot(self):
        live = ["--output", str(self.folder / "measure")]
        self.assertEqual(watch.resource_for(watch.parse_case(live)), "measure")
        with redirect_stderr(io.StringIO()), self.assertRaises(SystemExit):
            watch.parse_case(live + ["--gpu"])
        stop = self.base + ["--stop", "held", "1"]
        for flags, expected in (([], "player"), (["--gpu"], "gpu"), (["--timing"], "measure")):
            self.assertEqual(watch.resource_for(watch.parse_case(stop + flags)), expected)
        with redirect_stderr(io.StringIO()), self.assertRaises(SystemExit):
            watch.parse_case(stop + ["--timing", "--gpu"])

    def test_batches_are_only_for_bound_functional_sequences(self):
        args = ["--batch", "set.json", "--output", "new"]
        for flags in (["--timing"], ["--cycles", "3"], ["--gpu"], ["--view", "east"],
                      ["--jobs", "0"], ["--timeout", "-1"], ["--sequence", "shot.json"]):
            with self.subTest(flags=flags), redirect_stderr(io.StringIO()), self.assertRaises(SystemExit):
                watch.parse_case([*args, *flags])
        self.assertEqual(watch.parse_case([*args, "--jobs", "1"]).jobs, 1)
        self.assertIsNone(watch.parse_case(args).jobs)
        for flags in (["--dry-run"], ["--jobs", "1"], ["--verify-batch", "run"], ["--compare", "base"]):
            with self.subTest(flags=flags), redirect_stderr(io.StringIO()), self.assertRaises(SystemExit):
                watch.parse_case([*args, "--retry", "run", *flags])

    def test_timed_replays_force_and_check_sync_without_an_experiment(self):
        for case, readback in (("pass", "sync"), ("wrong", "async"), ("absent", "")):
            folder = self.folder/case
            folder.mkdir()
            args = watch.parse_case(self.command + ["--timing"])
            def fake_player(command, *, env, **kwargs):
                self.assertEqual(env["CROSSING_READBACK"], "sync")
                (folder/"unity.log").write_text(f"Ridge readback {readback}\n" if readback else "")
            with self.subTest(case=case), patch.dict(os.environ), \
                 patch.object(watch.isolation, "slot"), patch.object(watch.isolation, "check"), \
                 patch.object(watch.isolation, "command", side_effect=fake_player):
                os.environ.pop("CROSSING_EXPERIMENT", None)
                os.environ.pop("CROSSING_READBACK", None)
                if case == "pass":
                    watch.capture(args, folder, {}, None, lambda: None)
                else:
                    with self.assertRaisesRegex(ValueError, "readback"):
                        watch.capture(args, folder, {}, None, lambda: None)

    def test_timed_experiment_proves_the_selected_walker_path_and_implicit_sync(self):
        settings = self.folder/"trial.json"
        settings.write_text('{"version":1,"walkers":"procedural"}')
        args = watch.parse_case([*self.base, "--timing", "--sequence", str(settings)])
        def fake_player(command, *, env, **kwargs):
            self.assertEqual(env["CROSSING_READBACK"], "sync")
            self.assertEqual(env["CROSSING_PROCEDURAL_WALKERS"], "1")
            (self.folder/"unity.log").write_text("Ridge readback sync\nRidge walker pose procedural class=1 instances=4\n")
        with patch.dict(os.environ, CROSSING_EXPERIMENT=str(settings)), \
             patch.object(watch.isolation, "slot"), patch.object(watch.isolation, "check"), \
             patch.object(watch.isolation, "command", side_effect=fake_player):
            for key in watch.watch_experiment.ENV.values():
                os.environ.pop(key, None)
            watch.capture(args, self.folder, {}, dict(shots=[{}]), lambda: None)
        receipt = json.loads((self.folder/"effective.json").read_bytes())
        self.assertEqual(receipt["experiment"], watch.digest(settings))
        self.assertEqual(receipt["observed"], {"walkers":"procedural", "readback":"sync"})

    def test_pinned_case_order_and_unique_outputs(self):
        name = self.folder / "batch.json"
        a = dict(key="opening", replay="a.rcm", sequence="a.json")
        b = dict(key="move", replay="a.rcm", sequence="b.json", gpu=True)
        spec = dict(version=1, expected=["opening", "move"], cases=[a, b])
        name.write_text(json.dumps(spec))
        self.assertEqual(watch.inventory(name), spec)
        for bad in (dict(cases=[]), dict(cases=[a]), dict(cases=[b, a]),
                    dict(cases=[a, a], expected=["opening", "opening"]),
                    dict(cases=[a, dict(b, key="other")]), dict(cases=[a, dict(b, timing=True)]),
                    dict(cases=[a, dict(b, gpu=1)]), dict(cases=[a, dict(b, key="../bad")],
                    expected=["opening", "../bad"])):
            name.write_text(json.dumps(dict(spec, **bad)))
            with self.subTest(bad=bad), self.assertRaises(ValueError):
                watch.inventory(name)

    def test_shared_player_replacement_is_detected(self):
        binary = self.folder / "game.app/Contents/MacOS/game"
        binary.parent.mkdir(parents=True)
        binary.write_text("fixture")
        binary.chmod(0o700)
        data = binary.parent.parent / "asset"
        data.write_bytes(b"before")
        with patch.object(watch, "PLAYER", binary):
            state, inputs = watch.player_stamp(), watch.player_stamp(contents=True)
            data.write_bytes(b"after")
            self.assertNotEqual(watch.player_stamp(), state)
            self.assertNotEqual(watch.player_stamp(contents=True), inputs)

    def check(self, **changes):
        (self.folder / "stop.json").write_text(json.dumps(dict(self.stop, **changes)))
        return watch.check_stop(self.folder, self.args)

    def test_before_first_input_and_default_after_all(self):
        self.assertEqual(self.stop, self.check())
        self.args = watch.parse_case(self.base + ["--stop", "bridge", "23"])
        self.assertEqual(13, self.check(applied=13, camera="overview", pov=-1)["applied"])
        with self.assertRaisesRegex(ValueError, "input position"):
            self.check(camera="overview", pov=-1)

    def test_mismatched_stop_and_frame(self):
        for key, value in dict(tick=24, name="other", pov=-1, applied=7, first=7, rendered=0,
                               sourceSha256="old", frameSha256="other", seconds=0, distance=41,
                               yaw=180, pitch=43, centre=dict(x=3, y=2, z=1)).items():
            with self.subTest(key=key), self.assertRaises(ValueError):
                self.check(**{key: value})
        self.frame.write_bytes(self.frame.read_bytes()[:24])
        with self.assertRaisesRegex(ValueError, "image"):
            self.check(frameSha256=watch.digest(self.frame))

    def test_private_player_environment_and_live_compatibility(self):
        with patch.dict(os.environ, CROSSING_WATCH_REPLAY="old"):
            child = watch.player_environment(self.folder, vars(self.args))
            self.assertEqual(child["HOME"], child["CFFIXED_USER_HOME"])
            for key in ("HOME", "TMPDIR"):
                self.assertEqual(self.folder, Path(child[key]).parent)
            self.assertEqual("0", child["CROSSING_WATCH_INPUTS"])
            self.assertEqual(str(self.source.resolve()), child["CROSSING_WATCH_REPLAY"])
            run = self.folder / "live"
            run.mkdir()
            args = watch.parse_case(["--output", str(run), "--view", "west", "--ticks", "60"])
            child = watch.player_environment(run, vars(args))
            self.assertNotIn("CROSSING_WATCH_REPLAY", child)
            self.assertEqual("1", child["CROSSING_WATCH_RECORD"])
            self.assertEqual("10", child["CROSSING_WATCH_SPEED"])
            self.assertEqual("60", child["CROSSING_WATCH_WARMUP_TICKS"])
            self.assertEqual("old", os.environ["CROSSING_WATCH_REPLAY"])

    def test_live_lobby_clock_and_issue_control(self):
        live = self.base[:2]
        args = watch.parse_case(live + ["--lobby", "--speed", "8", "--warmup-ticks", "60",
                                        "--verify-live-issues"])
        self.assertEqual((args.lobby, args.speed, args.warmup_ticks, args.verify_live_issues), (True, 80, 60, True))
        self.assertEqual(11, watch.parse_case(live + ["--speed", "1.1"]).speed)
        for extra in (["--lobby"], ["--speed", "1"], ["--warmup-ticks", "60"], ["--verify-live-issues"]):
            with self.subTest(extra=extra), redirect_stderr(io.StringIO()), self.assertRaises(SystemExit):
                watch.parse_case(self.command + extra)
        for extra in (["--speed", "8.1"], ["--speed", "1.01"], ["--speed", "0.9"], ["--speed", "nan"],
                      ["--verify-live-issues", "--no-record"], ["--ticks", "60", "--warmup-ticks", "61"]):
            with self.subTest(extra=extra), redirect_stderr(io.StringIO()), self.assertRaises(SystemExit):
                watch.parse_case(live + extra)

    def test_invalid_requests(self):
        for extra in ([], ["--stop", "../other", "1"], ["--stop", "a", "-1"],
                      ["--stop", "a", "1", "--inputs", "-1"],
                      ["--stop", "a", "1", "--pose", "0", "0", "0", "nan", "10", "1"]):
            with self.subTest(extra=extra), redirect_stderr(io.StringIO()), self.assertRaises(SystemExit):
                watch.parse_case(self.base + extra)


class RetryTests(unittest.TestCase):
    """Exercise packing, replay admission and completion with a fabricated diagnostics player."""
    def setUp(self):
        self.root = Path(self.enterContext(tempfile.TemporaryDirectory())).resolve()
        self.enterContext(redirect_stdout(io.StringIO()))
        self.enterContext(patch.dict(os.environ, CROSSING_EXPERIMENT=""))
        project = self.root / "project"
        self.player = project / "game.app/Contents/MacOS/game"
        self.player.parent.mkdir(parents=True)
        self.player.write_bytes(b"fixture")
        self.player.chmod(0o700)
        managed = self.player.parents[1] / "Resources/Data/Managed"
        managed.mkdir(parents=True)
        for name in ("Assembly-CSharp.dll", "Crossing.Core.dll", "Crossing.Link.dll"):
            (managed / name).write_bytes(b"ReplaySequence StopFingerprint")
        overlays = {}
        for name in ("Client/WatchSequence", "Client/AtlasInspection", "Client/AtlasDrawWitness",
                     "Core/WatchSequenceCore", "Client/WatchDiagnostics", "Client/WatchReplayDiagnostics",
                     "Client/WatchReadbacks", "Client/WatchReadbackOrder"):
            path = project / "Crossing" / f"Assets/{name}.cs"
            path.parent.mkdir(parents=True, exist_ok=True)
            path.write_text(name)
            overlays[f"Assets/{name}.cs"] = watch.digest(path)
        (project / "AtlasInspection").mkdir()
        (project / "AtlasInspection/staged.json").write_text(json.dumps(overlays))
        self.enterContext(patch.multiple(watch, ROOT=project, PLAYER=self.player,
                                         check_player=lambda _: None, capture=self.capture))
        self.enterContext(patch.multiple(watch.isolation, _inherited=lambda: False,
                                         preflight=lambda _: None, owned=lambda *_: "light"))
        self.enterContext(patch.object(watch.isolation, "slot")).return_value.__enter__.return_value = {}
        self.enterContext(patch.object(watch.submissions, "width", return_value=1))
        self.enterContext(patch.object(watch.stops, "verify", side_effect=self.summary))
        self.plan, self.run = self.root / "plan.json", self.root / "original"
        self.output = self.root / "planned"
        self.retry = self.output / "retry.json"
        self.calls = []
        self.observed = "mesh"
        keys = ["kept", "one", "signal"]
        cases = []
        for key in keys:
            replay, request = self.root / (key + ".rcm"), self.root / (key + ".json")
            replay.write_text(key)
            cursor = dict(tick=1, first=0, last=0, applied=0, inputs=0, pov=1, sourceSha256=watch.digest(replay))
            first = dict(name="before", action="seek", cursor=cursor, camera="home")
            step = dict(first, name="after", action="step", cursor=dict(cursor, tick=2))
            request.write_text(json.dumps(dict(version=1, shots=[first, step], expected=["before", "after"])))
            cases.append(dict(key=key, sequence=request.name, replay=replay.name, gpu=key == "signal"))
        self.plan.write_text(json.dumps(dict(version=1, cases=cases, expected=keys)))

    def capture(self, args, folder, config, plan, available, leases):
        self.calls.append((folder.name, [s["action"] for s in available()["shots"]], args.gpu))
        log = folder / "unity.log"
        log.write_text("captured\nRidge trace mesh True\n")
        if manifest := watch.experiment_input():
            (folder / "experiment.json").write_bytes(Path(os.environ["CROSSING_EXPERIMENT"]).read_bytes())
            (folder / "effective.json").write_text(json.dumps(dict(experiment=manifest, log=watch.digest(log),
                                                                    observed=dict(traces=self.observed))))
        if folder.parent == self.run and folder.name != "kept":
            if not watch.experiment_input():
                log.write_text("InvalidCastException: failed\n  at Retained.Lod (Actor a)\n")
            raise RuntimeError("failed " + folder.name)

    @staticmethod
    def summary(folder, source, plan):
        return dict(version=2, identity=watch.digest(folder / "identity.json"), source=source,
                    sequence=watch.digest(folder / "sequence.json"), frames=len(plan["shots"]), metadata="a"*64)

    def batch(self, plan, output, *extra):
        return watch.batch(watch.parse_case(["--batch", str(plan), "--output", str(output), *extra]))

    def prepare(self):
        self.assertEqual(self.batch(self.plan, self.run), 1)
        self.calls.clear()
        self.assertEqual(self.batch(self.plan, self.output, "--retry", str(self.run)), 0)
        self.assertFalse(self.calls)

    def test_only_whole_failed_sequences_replay_in_order_without_inheriting_passes(self):
        self.prepare()
        original = watch.digest(self.run / "receipt.json")
        data = watch.inventory(self.retry)
        self.assertEqual(data["expected"], ["one", "signal"])
        self.assertEqual(data["retry"]["groups"], [dict(cause="InvalidCastException: failed at Retained.Lod",
                                                       keys=["one", "signal"])])
        with self.assertRaises(FileExistsError):
            self.batch(self.plan, self.output, "--retry", str(self.run))
        with self.assertRaisesRegex(ValueError, "independent"):
            self.batch(self.plan, self.run / "new", "--retry", str(self.run))
        self.assertEqual(self.batch(self.retry, self.root / "again"), 0)
        self.assertEqual(self.calls, [("one", ["seek", "step"], False), ("signal", ["seek", "step"], True)])
        receipt = watch.stops.batch_receipt(self.root / "again")
        self.assertEqual((receipt["retryOf"], receipt["expected"], receipt["failures"]), (original, ["one", "signal"], 0))
        self.assertEqual(watch.digest(self.run / "receipt.json"), original)

    def test_changed_parent_inputs_or_keys_refused_before_submission(self):
        self.prepare()
        for path in ("original/receipt.json", "original/kept/summary.json", "original/one/failure.json",
                     "original/signal/identity.json", "one.json", "kept.rcm", "original/one/sequence.json"):
            file = self.root / path
            original = file.read_bytes()
            file.write_bytes(original + b" ")
            with self.subTest(path=path), self.assertRaises(ValueError):
                self.batch(self.retry, self.root / "bad")
            file.write_bytes(original)
        with patch.object(watch, "harness", return_value={}), self.assertRaisesRegex(ValueError, "harness"):
            self.batch(self.retry, self.root / "bad")
        with patch.dict(os.environ, CROSSING_EXPERIMENT=str(self.plan)), self.assertRaisesRegex(ValueError, "experiment"):
            self.batch(self.retry, self.root / "bad")
        self.player.write_text("changed")
        with self.assertRaisesRegex(ValueError, "diagnostic player"):
            self.batch(self.retry, self.root / "bad")
        data = watch.inventory(self.retry)
        data["expected"].pop()
        data["cases"].pop()
        self.retry.write_text(json.dumps(data))
        with self.assertRaisesRegex(ValueError, "differs"):
            self.batch(self.retry, self.root / "bad")
        self.assertFalse(self.calls)

    def test_unsealed_or_inconsistent_results_never_select_a_subset(self):
        self.prepare()
        path = self.run / "receipt.json"
        good = json.loads(path.read_bytes())
        rows = good["results"]
        for update in (dict(complete=False), dict(compare="a"*64), dict(mode="verify"), dict(failures=0),
                       dict(results=rows[::-1]), dict(results=rows[:2]), dict(results=[*rows[:2], rows[1]]),
                       dict(results=[rows[0], dict(rows[1], status=True), rows[2]]),
                       dict(results=[rows[0], dict(rows[1], labels=["after"]), rows[2]])):
            path.write_text(json.dumps(dict(good, **update)))
            (self.run / "receipt.sha256").write_text(watch.digest(path))
            with self.subTest(update=list(update)), self.assertRaises(ValueError):
                self.batch(self.plan, self.root / "bad", "--retry", str(self.run))
        self.assertFalse((self.root / "bad").exists())

    def test_call_sites_stay_separate_and_unbound_experiments_are_refused(self):
        self.prepare()
        log = self.run / "signal/unity.log"
        log.write_text(log.read_text().replace("Retained.Lod", "Retained.Elsewhere"))
        results = watch.stops.batch_receipt(self.run)["results"]
        self.assertEqual([g["keys"] for g in watch.failure_groups(self.run, results)], [["one"], ["signal"]])
        with self.assertRaisesRegex(ValueError, "failure groups"):
            self.batch(self.retry, self.root / "bad")
        (self.run / "kept/experiment.json").write_text("{}")
        with self.assertRaisesRegex(ValueError, "Unbound"):
            self.batch(self.retry, self.root / "bad")
        self.assertFalse(self.calls)

    def test_experiment_must_match_original_and_take_effect(self):
        manifest = self.root / "settings.json"
        manifest.write_text(json.dumps(dict(version=1, traces="mesh")))
        os.environ["CROSSING_EXPERIMENT"] = str(manifest)
        self.prepare()
        for setting in ("", str(self.plan)):
            with patch.dict(os.environ, CROSSING_EXPERIMENT=setting), self.assertRaisesRegex(ValueError, "experiment"):
                self.batch(self.retry, self.root / "bad")
        self.assertFalse(self.calls)
        self.assertEqual(self.batch(self.retry, self.root / "matched"), 0)
        self.observed = "other"
        with self.assertRaisesRegex(ValueError, "effective"):
            self.batch(self.retry, self.root / "changed")
        (self.run / "kept/unity.log").write_text("changed")
        with self.assertRaisesRegex(ValueError, "experiment"):
            self.batch(self.retry, self.root / "bad")


class WatchTests(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.folder = Path(temp.name)
        (self.folder / "memory.csv").write_text(
            "cycle,stage,tick,allocated,reserved,monoUsed,collections\n" +
            "".join(f"{c},{stage},{tick},{100+c},200,{50 if stage == 'active' else 10},0\n"
                    for c in range(4) for stage, tick in (("open", 1), ("active", 59), ("idle", 0))))
        self.frames = self.folder / "frames.csv"
        self.frames.write_text(
            "cycle,pollFrame,tick,wallSeconds,rendered,stamp,cpuMs,mainMs,renderMs,gpuMs,collections,"
            "stepMs,reportMs,updateMs,presentMs,submitMs,contacts,events,workerStepMs,workerReportMs,publishMs\n" +
            "".join(f"{c},{n},{n+1},{n/30},{n},{100*c+n},11,5,4,{7 if n == 12 else 0},0,1,2,4,2,3,90,2,.4,.6,3\n"
                    for c in range(4) for n in range(59)))

    def test_incomplete_gpu_coverage_and_transient_memory(self):
        result = watch.analyze(self.folder, 3, 59, rate=30, speed=10)
        self.assertTrue(result["memory"]["allocated"]["persistentRise"])
        self.assertFalse(result["memory"]["monoUsed"]["persistentRise"])
        self.assertEqual(3, len(result["cycles"]))
        for cycle in result["cycles"]:
            self.assertEqual(11, cycle["native"]["cpuMs"]["timing"]["median"])
            self.assertEqual(1, cycle["native"]["gpuMs"]["valid"])
            self.assertIsNone(cycle["native"]["gpuMs"]["timing"])
            self.assertAlmostEqual(30, cycle["simulationTicksPerSecond"])

    def test_slow_window_is_visible_despite_fast_opening(self):
        rows = watch.values(self.frames)[:15]
        for i, row in enumerate(rows):
            # One game minute per 60 ticks in this deliberately slow test clock.
            row["tick"] = str(1 + 10 * i)
            row["wallSeconds"] = str(i / 60 + max(0, i - 12) * .5)
        windows = watch.live_windows(rows, rate=1, speed=80)
        self.assertEqual([w["minute"] for w in windows], [2, 3])
        self.assertGreater(windows[0]["pollsPerSecond"], 59)
        slow = windows[1]
        self.assertLess(slow["pollsPerSecond"], 2)
        self.assertEqual((slow["fromTick"], slow["throughTick"]), (121, 141))
        self.assertEqual(slow["over100ms"], 2)
        self.assertEqual(slow["ticksPerPoll"]["max"], 10)
        self.assertAlmostEqual(slow["stepMs"]["mean"], 1)
        self.assertEqual(slow["publications"], 2)
        self.assertAlmostEqual(slow["workerStepMs"]["mean"], .4)
        repeat = dict(rows[-1], tick=rows[-2]["tick"])
        with self.assertRaisesRegex(ValueError, "Repeated Watch report"):
            watch.live_windows(rows[:-1] + [repeat], rate=1, speed=80)
        repeat.update(workerStepMs=0, workerReportMs=0, publishMs=0)
        held = watch.live_windows(rows[:-1] + [repeat], rate=1, speed=80)[-1]
        self.assertEqual(held["publications"], 1)
        self.assertAlmostEqual(held["workerReportMs"]["mean"], .6)
        self.assertAlmostEqual(held["publicationsPerSecond"], held["pollsPerSecond"] / 2)
        # Keep the preceding minute's final publication through a repeated report.
        pause = dict(repeat, tick=rows[-3]["tick"], wallSeconds=rows[-2]["wallSeconds"])
        gap = watch.live_windows(rows[:-2] + [pause, rows[-1]], rate=1, speed=80)[-1]
        self.assertEqual(gap["publications"], 1)
        self.assertAlmostEqual(gap["publicationIntervalMs"]["max"], 1000 * gap["seconds"], places=3)
        silent = watch.live_windows(rows[:-2] + [pause, dict(pause, wallSeconds=rows[-1]["wallSeconds"])],
                                    rate=1, speed=80)[-1]
        self.assertEqual(silent["publicationsPerSecond"], 0)
        self.assertIsNone(silent["publicationIntervalMs"])
        self.assertIsNone(silent["workerStepMs"])
        for field, value in (("tick", "0"), ("wallSeconds", "nan"), ("wallSeconds", "0"),
                             ("stepMs", "-1"), ("reportMs", "inf"), ("workerStepMs", "nan"),
                             ("workerReportMs", "-.2"), ("publishMs", ".9")):
            with self.subTest(field=field), self.assertRaises(ValueError):
                watch.live_windows(rows[:-1] + [dict(rows[-1], **{field: value})], rate=1, speed=80)

    def test_cpu_hitches_and_missing_samples(self):
        summary = watch.hitches([(1, 12), (2, 47), (3, 0), (4, 59), (5, 38)])
        self.assertEqual(summary, dict(over33ms=3, longestRun=2, peak=dict(stamp=4, cpuMs=59)))

    def test_transition_is_reported_separately(self):
        self.frames.write_text(self.frames.read_text().replace(",104,11,5,", ",104,233,5,"))
        cycle = watch.analyze(self.folder, 3, 59, rate=30, speed=10)["cycles"][0]
        self.assertEqual(cycle["transitionCpuHitches"]["peak"]["cpuMs"], 233)
        self.assertEqual(cycle["cpuHitches"]["over33ms"], 0)

    def samples(self, changes):
        data = self.frames.read_text()
        for original, (stamp, ms) in changes.items():
            data = data.replace(f",{original},11,5,", f",{stamp},{ms},5,")
        self.frames.write_text(data)
        return watch.analyze(self.folder, 3, 59, rate=30, speed=10)["cycles"]

    def test_transition_owns_delayed_sample(self):
        cycles = self.samples({107: (107, 85), 108: (107, 85), 200: (107, 85)})
        first = cycles[0]
        self.assertEqual(first["transitionCpuHitches"]["over33ms"], 1)
        self.assertEqual(first["cpuHitches"]["over33ms"], 0)
        for metric in ("cpuMs", "mainMs", "renderMs"):
            self.assertEqual(first["native"][metric]["valid"], 50)
        self.assertIsNone(cycles[1]["transitionCpuHitches"])

    def test_transition_gaps_are_not_consecutive(self):
        for invalid in ((0, 55), (102, 55), (103, 0), (103, "inf"), (58, 55)):
            with self.subTest(invalid=invalid):
                original = self.frames.read_text()
                cycle = self.samples({102: (102, 55), 103: invalid, 104: (104, 56)})[0]
                self.frames.write_text(original)
                self.assertIsNone(cycle["transitionCpuHitches"])
                self.assertEqual(cycle["transitionCpuCoverage"], dict(valid=7, eligiblePolls=8))

    def test_steady_duplicates_break_streaks(self):
        cycle = self.samples({110: (110, 35), 111: (110, 35), 112: (112, 46)})[0]
        self.assertEqual(cycle["cpuHitches"]["over33ms"], 2)
        self.assertEqual(cycle["cpuHitches"]["longestRun"], 1)
        self.assertEqual(cycle["cpuHitches"]["peak"]["stamp"], 112)

    def test_dropped_poll_cannot_bridge_hitches(self):
        rows = self.frames.read_text().splitlines()
        self.frames.write_text("\n".join(row for row in rows if not row.startswith("1,11,")))
        with self.assertRaisesRegex(ValueError, "Missing or reordered poll"):
            watch.analyze(self.folder, 3, 59, rate=30, speed=10)

    def test_no_camera(self):
        rows = self.frames.read_text().splitlines()
        self.frames.write_text(rows[0] + "\n" + "".join(
            ",".join(row.split(",")[:4] + ["0"] + row.split(",")[5:]) + "\n" for row in rows[1:]))
        with self.assertRaisesRegex(ValueError, "Offscreen camera missing"):
            watch.analyze(self.folder, 3, 59, rate=30, speed=10)

    def test_missing_cycle(self):
        with self.assertRaisesRegex(ValueError, "Incomplete match lifecycle"):
            watch.analyze(self.folder, 4, 59, rate=30, speed=10)


if __name__ == "__main__":
    unittest.main()
