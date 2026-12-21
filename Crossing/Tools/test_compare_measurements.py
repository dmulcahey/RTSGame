"""Offline controls for receipt comparison. All samples here are synthetic."""
from contextlib import redirect_stdout
import csv
import io
import json
from pathlib import Path
import tempfile
import unittest
from unittest.mock import patch
from types import SimpleNamespace

import compare_measurements as pairs


class Comparisons(unittest.TestCase):
    def setUp(self):
        scratch = tempfile.TemporaryDirectory()
        self.addCleanup(scratch.cleanup)
        self.root = Path(scratch.name)
        self.left = [self.run_row("old", i) for i in (0, 1)]
        self.right = [self.run_row("new", i) for i in (0, 1)]

    @staticmethod
    def run_row(arm, i):
        fixed = dict(recording="tape", tick=4, applied=2, camera="pose", pov=0, quality="pc",
                     machine="test", viewport=[1440, 900], mode="timing")
        metrics = {k: 100 + i for k in ("frameMs.p99", "stepMs.p95", "queue.maxWaitTicks",
                                      "texBytes.p99", "recovery.divertMs")}
        return pairs.Evidence(arm+str(i), fixed, dict(assembly=arm), {"case.simulation": "same"}, metrics)

    def test_each_regression_survives_other_gains_and_missing_channels(self):
        for key in self.left[0].metrics:
            with self.subTest(key=key):
                for row in self.right:
                    row.metrics = {k: 70 for k in row.metrics}
                    row.metrics[key] = 117
                self.right[0].metrics["gpu"] = None
                result = pairs.compare(self.left, self.right, "assembly")
                self.assertEqual(result["status"], "regression")
                self.assertEqual(result["metrics"][key]["delta"], 16.5)
                self.assertEqual(result["metrics"]["gpu"]["status"], "missing")
                self.assertTrue(result["joinedRecheckRequired"])

    def test_measured_noise_and_shift(self):
        self.assertEqual(pairs.compare(self.left, self.right, "assembly")["status"], "noise")
        for values, expected in (([71, 72], "improvement"), ([69, 99], "noise"), ([103, 104], "noise"),
                                 ([106, 110], "regression"), ([99, 115], "noise"), ([None, 880], "missing")):
            self.assertEqual(pairs.screen([100, 101], values)["status"], expected)
        self.assertEqual(pairs.screen([10], [100])["reason"], "repeats")
        for value in (False, -5, float("inf"), float("nan")):
            with self.assertRaises(ValueError):
                pairs.screen([10, value], [11, 12])

    def test_drift_and_wrong_or_multiple_factors(self):
        row = self.right[0]
        for key in tuple(row.identity):
            saved = row.identity[key]
            row.identity[key] = "substitute"
            with self.subTest(key=key), self.assertRaisesRegex(ValueError, key):
                pairs.compare(self.left, self.right, "assembly")
            row.identity[key] = saved
        for factor in ("repeat", "player"):
            with self.assertRaisesRegex(ValueError, "factor"):
                pairs.compare(self.left, self.right, factor)
        row.factors["another"] = True
        with self.assertRaisesRegex(ValueError, "drift"):
            pairs.compare(self.left, self.right, "assembly")

    def test_aliases_and_incomplete_repeats(self):
        for before, after in ((self.left, self.left), (self.left, self.right[:1]),
                             (self.left, [self.right[0]]*2), ([], [])):
            with self.assertRaises(ValueError):
                pairs.compare(before, after, "assembly")

    def test_approval_pins_both_results_and_cannot_hide_failed_checks(self):
        self.right[0].outcomes["case.simulation"] = "changed"
        self.assertEqual(pairs.compare(self.left, self.right, "assembly")["status"], "failure")
        self.right[1].outcomes["case.simulation"] = "changed"
        rejected = pairs.compare(self.left, self.right, "assembly")
        self.assertEqual(rejected["status"], "failure")
        approval = dict(change=rejected["change"], reviewer="control", reason="synthetic intended outcome")
        self.assertEqual(pairs.compare(self.left, self.right, "assembly", approval)["status"], "intended")
        self.left[0].source += "stale"
        with self.assertRaisesRegex(ValueError, "Approval"):
            pairs.compare(self.left, self.right, "assembly", approval)
        self.right[0].failures.append("case")
        self.assertEqual(pairs.compare(self.left, self.right, "assembly", approval)["status"], "failure")

    def test_registered_experiment_factors_and_unchanged_control(self):
        for i, row in enumerate(self.left + self.right):
            row.factors = dict(player="same", readback="sync" if i < 2 else "async", wear="full")
        self.assertEqual(pairs.compare(self.left, self.right, "readback")["values"], ["sync", "async"])
        for row in self.right:
            row.factors["wear"] = "region"
        with self.assertRaisesRegex(ValueError, "factor"):
            pairs.compare(self.left, self.right, "readback")
        for row in self.right:
            row.factors = self.left[0].factors.copy()
            row.metrics["frameMs.p99"] = 50
        self.assertEqual(pairs.compare(self.left, self.right, "repeat")["status"], "unstable")

    def test_held_mirror_requires_actual_switch(self):
        for i, row in enumerate(self.left + self.right):
            row.identity.update(kind="probe", treatment="planar")
            row.source = str(i % 2)
            row.factors = dict(player="same", mirror=i < 2)
        self.assertEqual(pairs.compare(self.left, self.right, "mirror")["status"], "noise")
        self.right[0].factors["mirror"] = True
        with self.assertRaisesRegex(ValueError, "opposite"):
            pairs.compare(self.left, self.right, "mirror")

    def test_frame_window_rechecks_stamps_coverage_and_source_statistics(self):
        def data(n, value):
            return dict(n=n, median=value, p95=value, p99=value)
        native = dict(main=10, cpu=10, gpu=9, thread=8)
        samples = dict(warmup=8, startFrame=10, endFrame=19, window=10, wall=data(9, 1000),
                       coverage={k: dict(valid=v, eligiblePolls=10) for k, v in native.items()},
                       timings={k: data(n, 1) if n >= 9 else None for k, n in native.items()},
                       readings=dict(texBytes=data(10, 900)), counterCoverage=dict(texBytes=dict(valid=10, eligiblePolls=10)))
        obs = dict(frame=1, mirrorEnabled=True)
        samples.update(cpuHz=1000, gpuEvidence=dict(Consistent=9, Missing=1, Stale=0,
                                                     Contradictory=0, Invalid=0, Unbounded=0))
        def rows(changes=None, prior=None, header=None):
            with (self.root / "samples.csv").open("w", newline="") as f:
                writer = csv.DictWriter(f, header or [*"name i time frame primaryCount mirrorCount texBytes cpuHz".split(),
                                                       *pairs.SHOT_TIMING], extrasaction="ignore")
                writer.writeheader()
                if prior:
                    writer.writerow(dict(name="prior", stamp=prior, cpuHz=1000))
                for i in range(18):
                    stamp = 10*(i+1)
                    row = dict(name="shot", i=i-8, time=i, frame=i+2, primaryCount=1, mirrorCount=1,
                               texBytes=900, cpuHz=1000, stamp=stamp, cpuMs=1, mainMs=1, gpuMs=int(i < 17),
                               renderMs=int(i < 16), presentWaitMs=0, presentCalledStamp=stamp+1,
                               completeStamp=stamp+2, firstSubmitStamp=stamp,
                               gpuEvidence="Consistent" if i < 17 else "Missing")
                    row.update((changes or {}).get(i, {}))
                    writer.writerow(row)
            return pairs.window(self.root, "shot", samples, obs)
        metrics, coverage, _ = rows()
        self.assertEqual(coverage["gpu"], [9, 10])
        self.assertEqual(metrics["gpu.p99"], 1)
        self.assertIsNone(metrics["thread.median"])
        samples["timings"]["cpu"]["p99"] = 9
        with self.assertRaisesRegex(ValueError, "readings"):
            rows()
        samples["timings"]["cpu"]["p99"] = 1
        for change in (dict(firstSubmitStamp=89, completeStamp=0), dict(completeStamp=0),
                       dict(completeStamp=89), dict(gpuMs=4), dict(gpuMs="nan")):
            with self.subTest(change=change), self.assertRaisesRegex(ValueError, "source clocks"):
                rows({8: change})
        with self.assertRaisesRegex(ValueError, "shot CPU clock"):
            rows({9: dict(cpuHz=999)})
        with self.assertRaisesRegex(ValueError, "timing fields"):
            rows(header=["name", "i", "timestamp", "gpu"])
        for stamp in (80, 79, 0):
            with self.assertRaisesRegex(ValueError, "GPU evidence"):
                rows({8: dict(stamp=stamp)})
        with self.assertRaisesRegex(ValueError, "GPU evidence"):
            rows(prior=90)
        samples["gpuEvidence"].update(Consistent=8, Contradictory=1)
        bad = {8: dict(firstSubmitStamp=89, completeStamp=0, gpuEvidence="Contradictory")}
        with self.assertRaisesRegex(ValueError, "coverage"):
            rows(bad)
        samples["coverage"]["gpu"]["valid"] = 8
        with self.assertRaisesRegex(ValueError, "Insufficient coverage"):
            rows(bad)
        samples["timings"]["gpu"] = None
        metrics, coverage, _ = rows(bad)
        self.assertIsNone(metrics["gpu.p99"])
        self.assertEqual(coverage["gpu"], [8, 10])
        self.assertEqual(metrics["cpu.median"], 1)

    def test_actual_scenario_reader_and_cli_reject_changed_evidence(self):
        def receipt(name):
            root = self.root / name
            log = root / "case/output.log"
            log.parent.mkdir(parents=True)
            log.write_text("PASS\n")
            target = "Tests/bin/Release/net11.0/Checks.dll"
            source = dict(profile=dict(TargetPath=str(root / target)))
            assembly = pairs.sha(name.encode())
            build = root / "build.json"
            build.write_text(json.dumps(dict(source=source, outputs={target: assembly})))
            row = dict(key="case", status=0, pass_lines=1, args=["suite", "case"], inputs={},
                       recorded=[], simulation=pairs.scenario.simulation(log.parent, False, []),
                       log=pairs.sha(log.read_bytes()), native=False, timing=dict(queue_s=100, run_s=100))
            path = root / "receipt.json"
            path.write_text(json.dumps(dict(schema=2, complete=True, requested=1, results=[row],
                failures=0, target=target, jobs=1, harness="a"*64, source=pairs.fingerprint(source),
                build=pairs.sha(build.read_bytes()), assembly=assembly)))
            (root / "receipt.sha256").write_text(pairs.sha(path.read_bytes()))
            return path
        a, b = receipt("a"), receipt("b")
        def invoke():
            out = io.StringIO()
            with redirect_stdout(out):
                status = pairs.main(["--factor", "assembly", "--baseline", str(a), "--candidate", str(b)])
            return status, json.loads(out.getvalue())
        status, report = invoke()
        self.assertEqual((status, report["functional"], report["performance"], report["metrics"]),
                         (0, "matched", "missing", {}))
        for path in (a.parent/"case/output.log", a, b.parent/"build.json"):
            before = path.read_bytes()
            path.write_bytes(before + b" ")
            status, report = invoke()
            self.assertEqual((status, report["status"]), (2, "invalid"))
            path.write_bytes(before)


class Design(unittest.TestCase):
    def setUp(self):
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.root = Path(tmp.name)
        self.path = self.root / "request.json"
        self.items = {key: pairs.Evidence(key, dict(kind="watch", viewport=[1440, 900]),
                                         dict(wear=wear, visibility=visibility), dict(pixels="same"))
                      for key, wear, visibility in (("a", "region", "shared"), ("b", "full", "shared"),
                                                     ("c", "region", "split"))}
        self.first = dict(baseline="a", candidate="b", cost=3, factor="wear", split=["wear"])
        self.second = dict(baseline="a", candidate="c", cost=2, factor="visibility", split=["visibility"])
        self.request = dict(remaining=["visibility", "wear", "other"], budget=3, pairs=[self.first, self.second])

    def run_design(self, **changes):
        self.path.write_text(json.dumps(dict(self.request, **changes)))
        with patch.object(pairs, "load", side_effect=lambda p: self.items[p.name]) as load:
            result = pairs.design(self.path)
            self.assertLessEqual(load.call_count, 3)
            return result

    def test_cheapest_distinguishing_pair_or_stop(self):
        self.assertEqual(self.run_design()["next"]["candidate"], "c")
        self.second["split"] = self.request["remaining"]
        self.assertEqual(self.run_design()["next"]["candidate"], "b")
        self.assertEqual(self.run_design(budget=2)["stop"], "budget")
        self.first["split"] = []
        self.assertEqual(self.run_design()["stop"], "no distinguishing pair")
        self.assertEqual(self.run_design(remaining=["wear"])["stop"], "decisive")

    def test_invalid_cost_unknown_hypothesis_mismatch_and_failed_control(self):
        for change in (dict(cost=-1), dict(cost=True), dict(cost=float("nan")), dict(factor="unknown"),
                       dict(split=["unknown"]), dict(split=["wear", "wear"]), dict(extra=True)):
            with self.subTest(change=change), self.assertRaises(ValueError):
                self.run_design(pairs=[dict(self.first, **change)])
        with self.assertRaisesRegex(ValueError, "duplicate"):
            self.run_design(pairs=[self.first, self.first])
        self.items["b"].identity["viewport"] = [700, 900]
        with self.assertRaisesRegex(ValueError, "viewport"):
            self.run_design()
        self.items["b"].identity = self.items["a"].identity
        self.items["b"].outcomes["pixels"] = "changed"
        with self.assertRaisesRegex(ValueError, "matched"):
            self.run_design()

    def test_held_factor_is_ineligible_even_if_cheapest(self):
        with patch.object(pairs, "reconsider", return_value=dict(config={"visibility": "split"}, reconsider=False)):
            self.assertEqual(self.run_design(holds=[{}])["next"]["candidate"], "b")

    def test_exact_format_capability_ignores_scene_and_other_formats(self):
        original = (b"Initializing Metal device caps: Apple\n"
                    b"RIVER SUPPORT format=packed render=True sample=False linear=False blend=True "
                    b"combined=False missing=Sample, Linear\n")
        ready = original.replace(b"False", b"True").replace(b"Sample, Linear", b"None")
        unrelated = original + b"UI and scene changed\n" + ready.replace(b"packed", b"other")
        self.assertEqual(pairs.metal_support("packed", unrelated), dict(missing="Sample, Linear", combined="False"))
        self.assertEqual(pairs.metal_support("packed", ready), dict(missing="None", combined="True"))
        for invalid in (original + ready, original.replace(b"packed", b"other"),
                        original.replace(b"sample=False", b"sample=True")):
            with self.assertRaises(ValueError):
                pairs.metal_support("packed", invalid)

    def test_named_digest_only_reopens_its_specific_failure(self):
        case = self.root / "case"
        case.mkdir()
        manifest = b'{"version":1,"wear":"full"}'
        (case/"experiment.json").write_bytes(manifest)
        target = self.root / "module.dll"
        target.write_bytes(b"source")
        identity = json.dumps(dict(inputs={target.name:pairs.sha(b"source"), "ui.dll":pairs.sha(b"ui")})).encode()
        (case/"identity.json").write_bytes(identity)
        receipt = dict(complete=True, experiment=pairs.sha(manifest),
                       results=[dict(key="case", status=1, identity=pairs.sha(identity))],
                       failureGroups=[dict(keys=["case"], cause="Cannot load module.dll in player")])
        def check(file):
            hold = dict(case="case", dependency=file.name, current=file.name, sha256=pairs.sha(file.read_bytes()))
            with patch.object(pairs.stops, "batch_receipt", return_value=receipt), \
                    patch.dict("sys.modules", watch_experiment=SimpleNamespace(decode=json.loads)):
                return pairs.reconsider(self.root, hold)["reconsider"]
        self.assertFalse(check(target))
        ui = self.root / "ui.dll"
        ui.write_bytes(b"changed")
        with self.assertRaisesRegex(ValueError, "Unrelated"):
            check(ui)
        target.write_bytes(b"replacement")
        self.assertTrue(check(target))


if __name__ == "__main__":
    unittest.main()
