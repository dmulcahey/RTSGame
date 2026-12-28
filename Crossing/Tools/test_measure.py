"""Offline checks of the trial parser using fabricated evidence, never a measurement."""
import csv
import io
import json
import os
import runpy
import shutil
import subprocess
import sys
import tempfile
import unittest
from pathlib import Path
from unittest import mock

import measure
from test_feature_evidence import INCOMPATIBLE, WINDOW


class LauncherTests(unittest.TestCase):
    def test_direct_timing_requires_a_measurement_lease(self):
        diagnostics = measure.ROOT / "Crossing/Diagnostics"
        for entry in ("measure", "batch", "runner", "scorecard", "verify"):
            path = Path(measure.__file__) if entry == "measure" else diagnostics / (entry + ".py")
            args = ["--counts", "144"] if entry == "measure" else ["--worker", "unused", "--out", "unused"]
            with (self.subTest(entry=entry), mock.patch.dict(os.environ, MERIDIAN_OWNER="fixture"),
                  mock.patch.object(sys, "path", [str(diagnostics), *sys.path]),
                  mock.patch.object(sys, "argv", [str(path), *args]),
                  mock.patch.object(measure.isolation, "owned", side_effect=SystemExit("denied")) as owned,
                  mock.patch.object(measure.isolation, "check", side_effect=AssertionError("ran before admission")),
                  mock.patch.object(measure, "batch_check", side_effect=AssertionError("ran before admission"))):
                with self.assertRaisesRegex(SystemExit, "denied"):
                    if entry == "measure":
                        measure.main()
                    else:
                        runpy.run_path(str(path), run_name="__main__")
                owned.assert_called_once_with("measure")

    def test_diagnostics_cannot_start_without_a_launcher(self):
        runner = measure.ROOT / "Crossing/Diagnostics/runner.py"
        with (mock.patch.dict(os.environ, MERIDIAN_OWNER=""),
              mock.patch.object(sys, "path", sys.path[:]),
              mock.patch.object(sys, "argv", [str(runner), "--worker", "unused", "--out", "unused"]),
              self.assertRaisesRegex(SystemExit, "--diagnostics")):
            runpy.run_path(str(runner), run_name="__main__")

    def test_engine_worker_arguments(self):
        # Only copies of the launchers are executable here. Every engine, npm,
        # node and Python entry point in the temporary project is a stand-in.
        with tempfile.TemporaryDirectory(prefix="worker arguments ") as folder:
            root = Path(folder).resolve()
            tools = root / "Crossing/Tools"
            bench = root / "benchmark"
            for path in ("Crossing/Tools/playtest.sh", "Crossing/Tools/preview.sh", "benchmark/run-comparison.sh"):
                (root / path).parent.mkdir(parents=True, exist_ok=True)
                shutil.copy2(measure.ROOT / path, root / path)
            for path in (root / "node", root / "npm", tools / "python.sh", bench / "run-unreal.sh"):
                path.write_text("#!/bin/bash\nexit 0\n")
                path.chmod(0o700)
            # A reservation protects a shell, but only owned-player samples the
            # game. Make a refused monitor fatal before the stand-in can run.
            (tools / "python.sh").write_text(
                '#!/bin/bash\n[[ "$1" == ../benchmark/isolation.py && "$2" == owned-player ]] || exit 0\n'
                '[[ "$PWD" == "$HOME/Crossing" && "$3" == "Builds/Stage/The Crossing.app/Contents/MacOS/The Crossing" ]] || exit 69\n'
                '[[ ! -e "$HOME/deny" ]] || exit 73\nshift 2\nexec "$@"\n')
            for path in ("package.json", "finish.hlsl", "Unity/Assets/Resources/Finish.hlsl", "matched.bin", "art/Atlas.png"):
                (bench / path).parent.mkdir(parents=True, exist_ok=True)
                (bench / path).touch()
            (root / "lane/Crossing").mkdir(parents=True)
            (root / "Crossing/Logs").mkdir()
            player = root / "Crossing/Builds/Stage/The Crossing.app/Contents/MacOS/The Crossing"
            for probe in (player, bench / "build/Meridian.app/Contents/MacOS/Meridian", root / "blender"):
                probe.parent.mkdir(parents=True, exist_ok=True)
                probe.write_text('#!/bin/bash\nprintf "%s\\n" "$@" > "$HOME/arguments"\n'
                                 'while (( $# > 1 )); do if [[ "$1" == -logFile ]]; then '
                                 'echo "AUDIO VERIFIED" > "$2"; fi; shift; done\n')
                probe.chmod(0o700)

            def launch(*command, expected=0):
                env = dict(HOME=str(root), PATH=str(root) + ":/usr/bin:/bin", MERIDIAN_OWNER="fixture",
                           MERIDIAN_JOB_WORKERS="3")
                (root / "arguments").unlink(missing_ok=True)
                result = subprocess.run(command, cwd=root, env=env, capture_output=True, text=True, timeout=5)
                self.assertEqual(result.returncode, expected, (command, result.stdout, result.stderr))
                if expected:
                    self.assertFalse((root / "arguments").exists())
                    return
                return (root / "arguments").read_text().splitlines()

            wrapper = bench / "run-comparison.sh"
            # Sandboxed shells cannot open /dev/fd for tee. Keep the fixture log local.
            wrapper.write_text(wrapper.read_text().replace(">(tee logs/matched-run)", "logs/matched-run"))
            players = ((tools / "playtest.sh", "stage"), (tools / "preview.sh", "review argument"))
            for command in (*players, (wrapper, "--preview")):
                with self.subTest(command=command):
                    args = launch(*command)
                    self.assertEqual(args.count("-job-worker-count"), 1)
                    self.assertEqual(args[args.index("-job-worker-count") + 1], "3")
            (root / "deny").touch()
            for command in players:
                with self.subTest(denied=command):
                    launch(*command, expected=73)
            tail = ["--python", "preflight.py", "--", "two words", "-t", "unchanged"]
            for prior in ([], ["-t", "8"]):
                args = launch(wrapper, "--mesh", "lane", "run", root / "blender", "--background", *prior, *tail)
                self.assertEqual(args, ["--background", "-t", "3", *tail])


class ParserTests(unittest.TestCase):
    def setUp(self):
        scratch = tempfile.TemporaryDirectory()
        self.addCleanup(scratch.cleanup)
        self.base = Path(scratch.name)
        self.incident = dict(individuals=4000, squads=334, cohorts=1, distinct=False,
                             initialOrders=1, incidentOrders=2, localSquads=0, clamped=0,
                             initialMoving=4000, atIncident=4000, waiting=500, displacedAtIncident=3500,
                             caught=16, eligible=3976, diverted=3976, ordersAffected=1,
                             startTick=4, incidentTick=204, observedTick=204, detourTick=205, tickHz=30, cpuHz=1000,
                             launchMs=2, resolveMs=1, scheduleMs=4, divertMs=4)
        self.frames = [dict(frame=i, tick=4+i//2, startSec=i / 60, insets=i // 2, submitted=4000,
                            inTransit=4000, queued=500, displaced=3500, stamp=1000+i*16,
                            stepMs=.01, drawMs=2, cpuMs=16.66, gpuMs=5, mainMs=4,
                            firstSubmitStamp=1001+i*16, presentCalledStamp=1005+i*16,
                            completeStamp=1007+i*16, gpuEvidence="Consistent")
                       for i in range(661)]
        self.orders = [dict(tick=tick+4, actionTick=tick+5, members=12, sequence=i+2,
                            pingSequence=i+2, actionSequence=i+2, dispatchMs=.5, hudMs=1, readyMs=3,
                            nextUpdateMs=16, actionMs=33, motionReadyMs=35)
                       for i, tick in enumerate((15, 43, 78, 107, 136, 166, 184, 199, 202, 220, 252, 292))]

    def assess(self):
        for name, data in (("frames", self.frames), ("orders", self.orders), ("incident", [self.incident])):
            with (self.base / (name + ".csv")).open("w") as file:
                out = csv.DictWriter(file, data[0].keys())
                out.writeheader()
                out.writerows(data)
        return measure.evaluate(self.base)

    def test_simulation_clock_is_exported_by_the_drill(self):
        for frame in self.frames:
            frame["startSec"] /= 2
        self.incident["tickHz"] = 60
        self.assertEqual(self.assess()["tickHz"], "60")
        self.incident["tickHz"] = 59
        with self.assertRaisesRegex(ValueError, "ahead of the wall clock"):
            self.assess()
        for rate in (0, -1, "1.5", "01", 2**31, None):
            if rate is None:
                del self.incident["tickHz"]
            else:
                self.incident["tickHz"] = rate
            with self.subTest(rate=rate), self.assertRaisesRegex(ValueError, "drill tick rate"):
                self.assess()

    def test_pool(self):
        data = self.assess()
        self.assertEqual((data["fps"], data["insetHz"]), (60, 30))
        self.assertAlmostEqual(data["frameMs"]["p95"], 1000/60, places=4)
        self.assertEqual(data["status"], "measured")
        self.assertEqual(data["presentClock"]["median"], 16)
        self.assertEqual(data["displacedAtIncidentFraction"], .875)

    def test_independent_orders_with_and_without_own_bank_goals(self):
        self.incident.update(cohorts=334, initialOrders=334, incidentOrders=334, ordersAffected=332)
        for sequence, row in enumerate(self.orders, 335):
            row.update(sequence=sequence, pingSequence=sequence, actionSequence=sequence)
        self.assertEqual(self.assess()["localSquads"], "0")
        self.incident.update(distinct=True, localSquads=83, eligible=2980, diverted=2980, ordersAffected=249)
        self.assertEqual(self.assess()["localSquads"], "83")
        self.incident["ordersAffected"] = 1
        with self.assertRaisesRegex(ValueError, "affected order"):
            self.assess()

    def test_motion_is_sampled_once_per_observed_tick(self):
        self.incident.update(displacedAtIncident=1, waiting=3999)
        self.frames[-1].update(displaced=0, queued=4000)
        report = self.assess()
        self.assertEqual(report["sampledTicks"], 330)
        self.assertEqual(report["displacedFraction"]["min"], 0)
        self.assertAlmostEqual(report["displacedFraction"]["mean"], .875 * 329 / 330)
        self.assertAlmostEqual(report["queuedFraction"]["mean"], (.125 * 329 + 1) / 330)
        self.assertEqual(report["displacedAtIncidentFraction"], 1 / 4000)

    def test_repeated_and_missing_engine_samples(self):
        self.frames[0].update(stamp=0, cpuMs=999)
        self.frames[2].update(stamp=self.frames[1]["stamp"], cpuMs=888, mainMs=0)
        self.frames[3].update(cpuMs=0)
        for row in self.frames:
            row.update(gpuMs=0, gpuEvidence="Missing")
        report = self.assess()
        self.assertEqual(report["engineSamples"]["freshStamps"], 659)
        self.assertEqual(report["engineSamples"]["engineCpuMs"], 658)
        self.assertEqual(report["engineSamples"]["engineMainMs"], 659)
        self.assertEqual(report["engineCpuMs"]["max"], 16.66)
        self.assertIsNone(report["engineGpuMs"])
        self.assertEqual(report["engineSamples"]["engineGpuMs"], 0)

    def test_clock_proof_is_required_even_for_positive_gpu_values(self):
        # The Metal incident retained an older submit with no completion.
        for row in self.frames:
            row.update(firstSubmitStamp=row["stamp"]-1, completeStamp=0, gpuEvidence="Contradictory")
        report = self.assess()
        self.assertEqual(report["gpuEvidence"]["Contradictory"], len(self.frames))
        self.assertIsNone(report["engineGpuMs"])
        self.assertEqual(report["engineCpuMs"]["median"], self.frames[0]["cpuMs"])
        for label in ("Consistent", "Unbounded"):
            self.frames[0]["gpuEvidence"] = label
            with self.subTest(label=label), self.assertRaisesRegex(ValueError, "GPU evidence"):
                self.assess()

    def test_valid_long_frames_and_stale_or_malformed_clocks(self):
        long_ms = 900
        rows = self.frames[:10]
        rows[0].update(gpuMs=long_ms, completeStamp=rows[0]["stamp"]+long_ms)
        rows[2].update(stamp=rows[1]["stamp"]-1, cpuMs=999, gpuMs=999, completeStamp=3000)
        report = measure.engine_timings(rows, self.incident["cpuHz"])
        self.assertEqual(report["gpuEvidence"]["Stale"], 1)
        self.assertEqual(report["engineGpuMs"]["max"], long_ms)
        self.assertEqual(report["engineCpuMs"]["max"], rows[0]["cpuMs"])
        rows[3].update(gpuMs=float("nan"), gpuEvidence="Invalid")
        report = measure.engine_timings(rows, self.incident["cpuHz"])
        self.assertEqual(report["engineSamples"]["engineGpuMs"], 8)
        self.assertIsNone(report["engineGpuMs"])
        self.assertEqual(report["gpuEvidence"]["Invalid"], 1)
        for key, value in (("stamp", -1), ("completeStamp", 2**64), ("firstSubmitStamp", -1)):
            with self.subTest(key=key), self.assertRaisesRegex(ValueError, "frame clock"):
                measure.engine_timings([dict(rows[0], **{key: value})], self.incident["cpuHz"])

    def test_slow_complete_run_preserves_stall_and_activity_coverage(self):
        self.frames = self.frames[::10]
        for index, row in enumerate(self.frames):
            row["frame"] = index
            if index >= 45:
                row["startSec"] += 1.5
        report = self.assess()
        self.assertEqual(report["status"], "slow")
        self.assertEqual(len(report["pacingWarnings"]), 2)
        self.assertEqual(report["sampledTicks"], 66)
        self.assertEqual(report["elapsedTicks"], 330)
        self.assertGreater(report["frameMs"]["max"], 1600)

    def test_invalid_incident_evidence(self):
        original = self.incident.copy()
        for change in (dict(initialOrders=2), dict(incidentOrders=1), dict(ordersAffected=3),
                       dict(localSquads=1), dict(distinct=True), dict(clamped=1), dict(eligible=3977),
                       dict(displacedAtIncident=0, waiting=4000), dict(detourTick=-1),
                       dict(divertMs=-1), dict(scheduleMs=float("nan"))):
            with self.subTest(change=change), self.assertRaises(ValueError):
                self.incident = dict(original, **change)
                self.assess()

    def test_full_squad_probe_requires_matching_sequence_and_times(self):
        original = self.orders[1].copy()
        for change in (dict(members=4), dict(pingSequence=2), dict(actionSequence=2),
                       dict(sequence=2, pingSequence=2, actionSequence=2), dict(actionTick=47),
                       dict(readyMs=.2), dict(motionReadyMs=float("inf"))):
            with self.subTest(change=change), self.assertRaises(ValueError):
                self.orders[1] = dict(original, **change)
                self.assess()

    def test_duplicate_frame(self):
        self.frames[4]["frame"] = 3
        with self.assertRaises(ValueError):
            self.assess()

    def test_invalid_frame_data(self):
        original = self.frames[10].copy()
        for change in (dict(startSec=float("nan")), dict(startSec=0), dict(tick=5),
                       dict(queued=4001), dict(displaced=-1), dict(submitted=200)):
            with self.subTest(change=change), self.assertRaises(ValueError):
                self.frames[10] = dict(original, **change)
                self.assess()

    def test_missing_response(self):
        self.orders[-1]["actionMs"] = -1
        with self.assertRaises(ValueError):
            self.assess()

    def test_missed_incident(self):
        self.incident["caught"] = 0
        with self.assertRaises(ValueError):
            self.assess()

    def test_nonmoving_army(self):
        self.incident["atIncident"] = 123
        with self.assertRaises(ValueError):
            self.assess()


class IsolationTests(unittest.TestCase):
    """Replace all player and OS checks with fabricated process evidence."""

    def setUp(self):
        scratch = tempfile.TemporaryDirectory()
        self.addCleanup(scratch.cleanup)
        base = Path(scratch.name)
        self.folder, self.output = base / "evidence", base / "raw"
        self.output.mkdir()
        app = base / "Fixture.app"
        binary = app / "Contents/Frameworks/GameAssembly.dylib"
        metadata = app / "Contents/Resources/Data/il2cpp_data/Metadata/global-metadata.dat"
        metadata.parent.mkdir(parents=True)
        metadata.write_bytes(b"metadata")
        verify = mock.patch.object(measure.player_native, "verify_player", return_value=(binary, metadata))
        self.verify = verify.start()
        self.addCleanup(verify.stop)
        binary.parent.mkdir(parents=True)
        binary.write_bytes(b"fixture")
        self.sample = dict(overlap=[], peakProcess=80, otherCpu=100)
        self.check = mock.Mock()
        self.player = mock.Mock(side_effect=self.fake_player)
        self.stderr = io.StringIO()
        for target, attribute, value in ((measure, "APP", app), (measure, "OUTPUT", self.output),
                                         (measure.isolation, "check", self.check),
                                         (measure, "run_player", self.player),
                                         (measure.sys, "stderr", self.stderr),
                                         (measure.sys, "stdout", io.StringIO()),
                                         (measure.os, "cpu_count", lambda: 12)):
            patch = mock.patch.object(target, attribute, value)
            patch.start()
            self.addCleanup(patch.stop)

    def fake_player(self, folder, cmd, evidence):
        evidence.update(start=100, exit=0, samples=[self.sample])
        (folder / "player.log").write_text(WINDOW + "Crossing HDR locked\nCROSSING FINISHED")
        for name in measure.RAW_FILES:
            (self.output / name).write_text("fabricated")

    def launch(self):
        return measure.launch(self.folder, None, 4000, 1, "shared", "quality")

    def retired(self, status):
        data = json.loads((self.folder / "isolation.json").read_text())
        self.assertEqual(data["status"], status)
        self.assertEqual((self.folder / "retired.txt").read_text().strip(), data["reason"])
        self.assertIn(data["reason"], self.stderr.getvalue())
        self.assertFalse((self.folder / "result.json").exists())
        return data

    def test_exit_blocker_preserves_raw_samples_and_reason(self):
        self.check.side_effect = [None, SystemExit("crossing-exit blocked by Unity")]
        with self.assertRaises(SystemExit):
            self.launch()
        data = self.retired("contaminated")
        self.assertFalse(data["exitChecked"])
        self.assertEqual(data["samples"], [self.sample])
        self.assertEqual(data["rawFiles"], list(measure.RAW_FILES))
        self.assertEqual((self.folder / "frames.csv").read_text(), "fabricated")

    def test_begin_blocker_is_logged_without_launch(self):
        self.check.side_effect = SystemExit("crossing-begin blocked by Unity")
        with self.assertRaises(SystemExit):
            self.launch()
        self.player.assert_not_called()
        self.assertEqual(self.retired("contaminated")["rawFiles"], [])

    def test_preflight_blocker_creates_direct_log(self):
        self.check.side_effect = SystemExit("crossing-preflight blocked by Unity")
        with mock.patch.object(measure, "RESULTS", self.folder), self.assertRaises(SystemExit):
            measure.batch_check("crossing-preflight")
        log, = self.folder.glob("*-crossing-preflight.log")
        self.assertIn("blocked by Unity", log.read_text())

    def test_wrong_backend_is_rejected_before_launch(self):
        self.verify.side_effect = ValueError("Not the native player")
        with self.assertRaisesRegex(ValueError, "native player"):
            self.launch()
        self.player.assert_not_called()
        self.retired("failed")

    def test_isolated_slow_run_is_kept(self):
        report = dict(status="slow", mode="quality", individuals="4000", cohorts="1",
                      distinct="False", width="2560", height="1440")
        with mock.patch.object(measure, "evaluate", return_value=report):
            self.launch()
        self.assertEqual(json.loads((self.folder / "result.json").read_text()), report)
        evidence = json.loads((self.folder / "isolation.json").read_text())
        self.assertEqual(report["features"]["hdrPresentation"]["result"], "untested")
        self.assertEqual(evidence["status"], "slow")
        self.assertEqual(evidence["backend"], "IL2CPP")
        self.assertEqual(evidence["sha256"], measure.hashlib.sha256(b"fixture").hexdigest())
        self.assertEqual(evidence["metadataSha256"], measure.hashlib.sha256(b"metadata").hexdigest())
        self.assertFalse((self.folder / "retired.txt").exists())

    def test_river_rejects_resource_failures_but_allows_an_unavailable_output(self):
        self.folder.mkdir()
        log = self.folder / "player.log"
        evidence = dict(exit=0, samples=[self.sample], cpus=12, rawFiles=["river.csv", "river-replay.csv"])
        text = INCOMPATIBLE + "Crossing HDR locked\nRIVER CONTROL lit=False SSR=False planar=True\n" + "".join(
            f"RIVER PROFILE low=False size=2560x1440 frames=696 incident=211 caught=24 diverted=36 pass={i} prime=True\n"
            for i in (0, 1))
        log.write_text(text)
        with (mock.patch.object(measure, "values", return_value=[dict(stamp=1)]),
              mock.patch.object(measure, "river_cycle", return_value=dict(cpuHz=1000))):
            report = measure.read_river(self.folder, evidence, "command", "planar")
        self.assertEqual(report["features"]["hdrPresentation"]["capability"], "unsupported")
        log.write_text(text + "Ground survey textures unavailable.")
        with self.assertRaisesRegex(RuntimeError, "River player failed"):
            measure.read_river(self.folder, evidence, "command", "planar")

    def test_timeout_saves_partial_output_and_excludes_stale_data(self):
        def timeout(folder, cmd, evidence):
            self.fake_player(folder, cmd, evidence)
            os.utime(self.output / "orders.csv", (10, 10))
            raise TimeoutError("Player did not finish")

        self.player.side_effect = timeout
        with self.assertRaises(TimeoutError):
            self.launch()
        data = self.retired("failed")
        self.assertTrue(data["exitChecked"])
        self.assertEqual(data["rawFiles"], ["frames.csv", "incident.csv"])
        self.assertFalse((self.folder / "orders.csv").exists())

    def test_load_is_checked_before_interpreting_measurements(self):
        self.sample["peakProcess"] = 90.1
        with self.assertRaisesRegex(RuntimeError, "background load"):
            self.launch()
        self.assertEqual(self.retired("contaminated")["samples"], [self.sample])

    def test_existing_load_boundaries(self):
        evidence = dict(samples=[self.sample], cpus=12)
        self.sample.update(peakProcess=90, otherCpu=180)
        self.assertFalse(measure.overloaded(evidence))
        self.sample.update(otherCpu=180.1)
        self.assertTrue(measure.overloaded(evidence))
        self.sample.update(otherCpu=0, overlap=["Unity"])
        self.assertTrue(measure.overloaded(evidence))


class PresentationChecks(unittest.TestCase):
    def setUp(self):
        # Poll returns engine data for two frames earlier.
        self.frames = [dict(frame=i, updateUptimeSec=1+i*.016+.002,
                            stamp=968+i*16, cpuMs=16, presentCalledStamp=978+i*16)
                       for i in range(11)]
        self.order = dict(frame=2, clickUptimeSec=1.018, dispatchMs=16.1, readyMs=20,
                          motionReadyMs=38, ackFrame=2, motionFrame=3, sequence=11)

    def measure(self):
        return measure.submitted_orders(self.frames, [self.order], 1000)

    def test_delayed_engine_samples_match_the_correct_command(self):
        evidence = self.measure()
        self.assertEqual(evidence["samples"], [dict(sequence=11, ping=24, motion=40)])
        self.assertEqual(evidence["updateMatches"], 8)

    def test_missing_stamp_never_rolls_forward_to_next_frame(self):
        self.frames[5].update(stamp=self.frames[4]["stamp"], presentCalledStamp=1042)
        self.assertFalse(self.measure()["samples"])

    def test_missing_or_different_epoch_yields_no_presentation_claim(self):
        self.frames[4]["presentCalledStamp"] = 0
        self.assertIsNone(self.measure()["ping"])
        for frame in self.frames:
            frame["updateUptimeSec"] += 300
        self.assertEqual(self.measure()["updateMatches"], 0)

    def test_acknowledgment_can_arrive_after_dispatch(self):
        self.order.update(ackFrame=3, readyMs=38, motionFrame=4, motionReadyMs=52)
        self.assertEqual(self.measure()["samples"], [dict(sequence=11, ping=40, motion=56)])


class QuietLaunch(unittest.TestCase):
    @mock.patch("measure.time.sleep")
    def test_needs_a_continuous_quiet_interval(self, sleep):
        quiet = dict(peakProcess=45, otherCpu=100, overlap=[])
        samples = [quiet, quiet, dict(quiet, peakProcess=61), quiet,
                   dict(quiet, otherCpu=109)] + [quiet] * 4
        evidence = dict(cpus=12, samples=[])
        with mock.patch("measure.observe", side_effect=samples):
            measure.wait_for_idle(evidence)
        self.assertEqual(evidence["before"], samples)
        self.assertFalse(evidence["samples"])
        self.assertEqual(sleep.call_count, 8)

    @mock.patch("measure.time.sleep")
    def test_persistent_load_and_engine_overlap_never_launch(self, sleep):
        for overlap in ([], ["Unity"]):
            busy = dict(peakProcess=40, otherCpu=200, overlap=overlap)
            with mock.patch("measure.observe", return_value=busy) as observe, self.assertRaises(SystemExit):
                measure.wait_for_idle(dict(cpus=12))
            self.assertEqual(observe.call_count, 1 if overlap else 46)


class RiverChecks(unittest.TestCase):
    def setUp(self):
        self.records = [dict(sample=i, tick=146+(i+1)//2, stamp=1000+4*i,
                             deltaMs=4, cpuMs=2, renderMs=1, gpuMs=3, cpuHz=1000,
                             firstSubmitStamp=1001+4*i, presentCalledStamp=1002+4*i,
                             completeStamp=1003+4*i, gpuEvidence="Consistent") for i in range(696)]

    def test_keep_hitches_even_when_p99_is_low(self):
        self.records[129]["deltaMs"] = 155
        self.records[164]["deltaMs"] = 162
        report = measure.river_cycle(self.records)
        self.assertEqual(report["above33"], [129, 164])
        self.assertEqual(report["wallMs"]["p99"], 4)
        self.assertEqual(report["breakMaxMs"], 155)
        self.assertEqual(report["contactMaxMs"], 162)

    def test_engine_timestamps_are_independent(self):
        self.records[2]["stamp"] = self.records[1]["stamp"]
        self.records[3].update(gpuMs=0, gpuEvidence="Missing")
        report = measure.river_cycle(self.records)
        self.assertEqual(report["gpuMsCount"], 694)
        self.assertEqual(report["cpuMsCount"], 695)
        for record in self.records:
            record["stamp"] = 0
        self.assertIsNone(measure.river_cycle(self.records)["gpuMs"])

    def test_unbounded_and_contradictory_readings_cannot_establish_gpu_time(self):
        for row in self.records:
            row.update(completeStamp=0, gpuEvidence="Unbounded")
        self.records[0].update(firstSubmitStamp=self.records[0]["stamp"]-1, gpuEvidence="Contradictory")
        self.records[1].update(completeStamp=self.records[1]["stamp"]+1, gpuEvidence="Contradictory")
        report = measure.river_cycle(self.records)
        self.assertEqual(report["gpuEvidence"]["Unbounded"], len(self.records)-2)
        self.assertEqual(report["gpuEvidence"]["Contradictory"], 2)
        self.assertIsNone(report["gpuMs"])
        self.assertEqual(report["gpuMsCount"], 0)
        self.assertEqual(report["renderMsCount"], len(self.records))
        self.records[1]["gpuEvidence"] = "Consistent"
        with self.assertRaisesRegex(ValueError, "GPU evidence"):
            measure.river_cycle(self.records)

    def test_river_replay_does_not_recount_previous_pass_or_invent_frequency(self):
        report = measure.river_cycle(self.records, after=self.records[-1]["stamp"])
        self.assertEqual(report["gpuEvidence"]["Stale"], len(self.records))
        self.assertIsNone(report["gpuMs"])
        self.records[0]["cpuHz"] = 0
        with self.assertRaisesRegex(ValueError, "frequency"):
            measure.river_cycle(self.records)
        for row in self.records:
            row.update(cpuHz=0, gpuEvidence="Unbounded")
        report = measure.river_cycle(self.records)
        self.assertEqual(report["gpuEvidence"]["Unbounded"], len(self.records))
        self.assertIsNone(report["gpuMs"])

    def test_reject_wrong_ticks_and_nonmonotonic_data(self):
        for change in [dict(tick=888), dict(sample=999), dict(deltaMs=-1), dict(deltaMs=float("nan"))]:
            with self.subTest(change=change), self.assertRaises((RuntimeError, ValueError)):
                measure.river_cycle([dict(self.records[0], **change), *self.records[1:]])


if __name__ == "__main__":
    unittest.main()
