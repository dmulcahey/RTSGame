"""Batch controls. The integration check exercises the real compiled selectors."""
from argparse import Namespace
from contextlib import nullcontext
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile
import time
import unittest
from unittest.mock import patch

import scenario
import coverage_registry
import runner


def entry(key, host=False):
    return dict(key=key, host=host,
                execution="native" if host else "managed", recording="test",
                capabilities=["network"])


class Batches(unittest.TestCase):
    def setUp(self):
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.root = Path(tmp.name)
        self.names, self.index = coverage_registry.selectors([entry("M"), entry("N", True)])

    def plan(self, *keys, **opts):
        defaults = dict(keys=list(keys), plan=None, compare=None, retry=None, first=False, allow_native=0)
        source = opts.get("retry") or opts.get("compare")
        return scenario.cohort(Namespace(**{**defaults, **opts}), self.names,
                               runner.read(source)["results"] if source else None)

    def test_command_help_needs_no_build_or_reservation(self):
        # A mistaken help probe once admitted both a compiler and a worker.
        # Keep the real usage source, including flags for private recordings.
        with patch.object(scenario.isolation, "producer", side_effect=AssertionError("admission")), \
                patch.object(scenario, "prepare", side_effect=AssertionError("build")), patch("builtins.print") as show:
            for args in (["--help"], ["verify", "-h"], ["record", "--help"], ["suite", "--help"]):
                self.assertEqual(scenario.main(args), 0)
                self.assertIn("record --output FILE --active-roster", show.call_args_list[-2].args[0])
                text = show.call_args_list[-2].args[0]
                self.assertIn("--fresh-ai 1", text)
                # An adjacent option once inherited a different survey's
                # source version. Check the actual help before admission.
                for version, flag in enumerate(("outcrops", "foreland", "terraces", "folds"), 18):
                    usage = f"record MATCH --output FILE --{flag} 1 --case SCRIPT --at T --applied N"
                    self.assertEqual(text.count(usage), 1)
                    note = text.split(usage)[1].splitlines()[1].strip()
                    self.assertIn(f"v{version - 1} coastal Original", note)
                    self.assertTrue(note.endswith(f"on v{version}."), note)
            with self.assertRaisesRegex(ValueError, "Unknown scenario command"):
                scenario.main(["missing", "--help"])

    def test_record_pins_the_exact_rules_used_by_retry_and_comparison(self):
        source = self.root / "match rules.txt"
        source.write_text("capacity=128\n")
        row = dict(args=["record", "--seed", "68231", "--rules", str(source)])
        copies = {}
        first = scenario.freeze_inputs(row, self.root / "inputs", copies)
        self.assertEqual(first[:-1], row["args"][:-1])
        self.assertEqual(row["inputs"], scenario.case_inputs(row["args"]))
        self.assertEqual(len(row["inputs"]), 1)
        source.write_text("capacity=9\n")
        self.assertNotEqual(row["inputs"], scenario.case_inputs(row["args"]))
        self.assertEqual(Path(first[-1]).read_text(), "capacity=128\n")
        self.assertEqual(first, scenario.freeze_inputs(row, self.root / "inputs", copies))
        with self.assertRaisesRegex(ValueError, "Missing value for --rules"):
            scenario.paths(["record", "--rules"])

    def test_staged_verification_pins_adjacent_references_without_changing_plain_replay(self):
        copies = {}
        frozen = self.root / "inputs"
        checks = (("ai", ["--fresh-ai", "1"]), ("workers", ["--movement-roster", "100"]),
                  ("renew", ["--renewal-roster", "256"]), ("fresh", ["--renewal-roster", "256", "--fresh-ai", "1"]))
        for name, flags in checks:
            source = self.root / name / "eight.rcm"
            source.parent.mkdir()
            source.write_bytes(name.encode())
            plain = dict(args=["verify", str(source)])
            archive = Path(scenario.freeze_inputs(plain, frozen, copies)[1])
            self.assertEqual(len(plain["inputs"]), 1)
            self.assertEqual(archive.read_bytes(), name.encode())
            row = dict(args=["verify", str(source), *flags])
            reference = Path(str(source)+".json")
            with self.assertRaises((ValueError, FileNotFoundError)):
                scenario.freeze_inputs(row, frozen, copies)
            reference.write_bytes(name.encode())
            self.assertEqual(scenario.freeze_inputs(row, frozen, copies)[1], str(archive))
            self.assertEqual(row["inputs"], scenario.case_inputs(row["args"]))
            self.assertEqual(len(row["inputs"]), 2)
            reference.write_bytes(b"changed")
            self.assertNotEqual(row["inputs"], scenario.case_inputs(row["args"]))
            self.assertEqual(plain["inputs"], scenario.case_inputs(plain["args"]))
            self.assertEqual(Path(str(archive)+".json").read_bytes(), name.encode())
        self.assertEqual(len(copies), 2 * len(checks))

    def test_plan_cannot_replace_the_requested_command(self):
        plan = self.root / "plan.json"
        plan.write_text('[{"key":"sample","args":["suite","N"],"args":["suite","M"]}]')
        with self.assertRaisesRegex(ValueError, "Duplicate.*args"):
            self.plan(plan=plan)
        plan.write_text('[{"key":"sample","args":["suite","M"]}]')
        self.assertEqual(self.plan(plan=plan), [dict(key="sample", args=["suite", "M"])])

    def test_canonical_registry(self):
        self.assertEqual(self.index["network"], ["M", "N"])
        self.assertEqual(self.plan("M"), [dict(key="M", args=["suite", "M"])])
        for keys in ((), ("unknown",), ("CROSSING_M",), ("M", "CROSSING_M"), ("M", "M"), ("N",)):
            with self.assertRaises(ValueError):
                self.plan(*keys)
        self.assertEqual(self.plan("N", allow_native=1)[0]["key"], "N")
        with self.assertRaises(ValueError):
            scenario.host_for(["--allow-native", "1", "regress", "bundle"], self.names)
        for invalid in ([], [entry("M"), entry("M")], [entry("M"), entry("CROSSING_M")], [dict(entry("M"), host=True)],
                        [dict(entry("M"), capabilities=["nonexistent"])]):
            with self.assertRaises(ValueError):
                coverage_registry.selectors(invalid)

    def test_ordered_cohort(self):
        prior = self.root / "receipt.json"
        runner.save(prior, dict(results=[dict(key=k) for k in ("M", "N")]))
        for keys in (("N", "M"), ("M",)):
            with self.assertRaises(ValueError):
                self.plan(*keys, allow_native=1, compare=prior)
        runner.save(prior, dict(results=[dict(key="M")]))
        with self.assertRaises(ValueError):
            self.plan("M", "N", allow_native=1, compare=prior)

    def test_completion_order_cannot_change_coverage_or_retry(self):
        rows = [dict(row, inputs={}) for row in self.plan("M", "N", allow_native=1)]
        failed = [dict(row, status=2, error="expected", pass_lines=0, native=i == 1)
                  for i, row in enumerate(rows)]
        receipt = self.root / "receipt.json"
        def collect(*responses, prior=None):
            status = dict(jobs=2, results=[], complete=False, workload=scenario.workload(rows))
            with patch.object(scenario.submissions, "completed", return_value=responses), patch("builtins.print"):
                return scenario.execute([], rows, status, receipt, prior, time.monotonic())
        self.assertEqual(collect((1, failed[1]), (0, failed[0])), failed)
        self.assertEqual(runner.read(receipt)["firstFailure"], "M")
        self.assertEqual(self.plan(retry=receipt, first=True), self.plan("M"))
        for calls in ((), ((0, failed[0]),), ((0, failed[0]), (0, failed[0])),
                      ((0, failed[1]), (1, failed[0])), ((-1, failed[1]),),
                      ((0, dict(failed[0], inputs={"game": "changed"})), (1, failed[1]))):
            with self.assertRaises(ValueError):
                collect(*calls)
        current = [dict(row, status=0, pass_lines=1, simulation={"sha256": "same"}) for row in failed]
        prior = [current[0], dict(current[1], simulation={"sha256": "different"})]
        self.assertEqual([r["status"] for r in collect(*enumerate(current), prior=prior)], [0, 1])

    def test_dispatch_order_is_independent_of_receipt_and_first_failure(self):
        rows = self.plan("M", "N", allow_native=1) + [dict(key="end", args=["verify", "record.rcm"])]
        names = dict(self.names, N=dict(self.names["N"], recording="Host"))
        times = [dict(timing=dict(run_s=t, queue_s=q)) for t,q in ((1,10),(2,1),(4,0))]
        self.assertEqual(scenario.submission_order(rows, names, 1, times), [0,1,2])
        self.assertEqual(scenario.submission_order(rows, names, 2, times), [2,1,0])
        for bad in (None, {}, "unknown", dict(run_s=float("nan"))):
            times[0]["timing"] = bad
            self.assertEqual(scenario.submission_order(rows, names, 2, times), [1,0,2])
        order = scenario.submission_order(rows, names, 2)
        self.assertEqual(order, [1,0,2])
        for row in rows:
            row["inputs"] = {}
        answers = [dict(r, status=1, error="failed", pass_lines=0, native=i == 1) for i,r in enumerate(rows)]
        status = dict(jobs=2, results=[], complete=False, workload=scenario.workload(rows))
        completed = [(i, answers[j]) for i,j in enumerate(order)]
        with patch.object(scenario.submissions, "completed", return_value=completed), patch("builtins.print"):
            posted = scenario.execute([], rows, status, self.root / "receipt.json", None, time.monotonic(), order)
        self.assertEqual(posted, answers)
        self.assertEqual(status["firstFailure"], "M")

    def test_frozen_runtime_and_private_writes(self):
        original = self.root / "original"
        original.write_bytes(b"assembly")
        frozen = self.root / "frozen" / "checks"
        expected = scenario.digest(original)
        scenario.freeze(original, frozen, expected)
        original.write_bytes(b"new")
        self.assertEqual(frozen.read_bytes(), b"assembly")
        self.assertFalse(frozen.stat().st_mode & 0o222)
        with self.assertRaisesRegex(ValueError, "changed"):
            scenario.freeze(original, self.root / "stale", expected)
        projects = []
        def check(dll, args, native, timeout, wait, *, project, env, stdout, **kw):
            self.assertEqual((timeout, wait), (3, 5))
            self.assertTrue(project.is_dir())
            self.assertEqual(Path(env["HOME"]), project)
            self.assertEqual(Path(env["TMPDIR"]), project)
            self.assertEqual(Path(env["CROSSING_RECORD_DIR"]), project.parent / "records")
            self.assertEqual(env["CROSSING_RECORD_KEEP"], "1000")
            self.assertNotIn("CROSSING_RIDGE_FOCUS", env)
            self.assertNotIn("RIDGE_SEEDS", env)
            projects.append(project)
            stdout.write(b"PASS isolated\n")
            return 0
        with patch.object(scenario, "invoke", side_effect=check), \
             patch.dict(os.environ, CROSSING_RIDGE_FOCUS="1", RIDGE_SEEDS="5", CROSSING_RECORD_KEEP="1"):
            for key in ("one", "two"):
                item = (frozen, dict(key=key, args=["suite", "M"]), self.root,
                        Namespace(timeout=3, wait=5), self.names, {}, ["suite", "M"])
                self.assertEqual(scenario.submit(item)["status"], 0)
        self.assertNotEqual(projects[0].parent, projects[1].parent)
        self.assertFalse(any(p.exists() for p in projects))

    def test_shared_recording_frozen_once_and_original_arguments_retained(self):
        match = self.root / "record.rcm"
        script = self.root / "script.json"
        match.write_bytes(b"archive")
        script.write_bytes(b"script")
        first = dict(args=["verify", str(match)])
        second = dict(args=["replay", str(match), "--at", "89", "--case", str(script)])
        copies = {}
        verify = scenario.freeze_inputs(first, self.root / "inputs", copies)
        replay = scenario.freeze_inputs(second, self.root / "inputs", copies)
        self.assertEqual(len(copies), 2)
        self.assertEqual(verify[1], replay[1])
        self.assertEqual(replay[2:5], ["--at", "89", "--case"])
        self.assertEqual(first["args"][1], str(match))
        self.assertEqual(second["inputs"], scenario.case_inputs(second["args"]))
        match.write_bytes(b"changed")
        self.assertEqual(Path(replay[1]).read_bytes(), b"archive")
        self.assertEqual(Path(replay[5]).read_bytes(), b"script")
        self.assertNotEqual(first["inputs"], scenario.case_inputs(first["args"]))

    def test_simulation_comparison_counts_repeated_histories(self):
        folder = self.root / "records/simulator/completed"
        folder.mkdir(parents=True)
        first = folder / "a.rcm"
        first.write_bytes(b"same")
        one = ["RECORDED fixture 1 verified, 0 staged"]
        original = scenario.simulation(self.root, False, one)
        second = first.rename(folder / "b.rcm")
        self.assertEqual(original, scenario.simulation(self.root, False, one))
        first.write_bytes(second.read_bytes())
        self.assertNotEqual(original, scenario.simulation(self.root, False, one*2))
        second.unlink()
        first.write_bytes(b"different")
        self.assertNotEqual(original, scenario.simulation(self.root, False, one))

    def test_rotation_cannot_hide_a_regression(self):
        folder = self.root / "records/simulator/completed"
        folder.mkdir(parents=True)
        for i in range(16):
            (folder / f"{i}.rcm").write_bytes(b"same")
        rows = ["RECORDED first 1 verified, 0 staged", "RECORDED other 16 verified, 16 staged"]
        with self.assertRaisesRegex(ValueError, "Expected 17 verified histories, retained 16"):
            scenario.simulation(self.root, True, rows)
        with self.assertRaisesRegex(ValueError, "Invalid recording declaration"):
            scenario.simulation(self.root, True, ["RECORDED first 16 verified, 17 staged"])
        (folder / "first.rcm").write_bytes(b"early control")
        self.assertEqual(scenario.simulation(self.root, True, rows)["count"], 17)

    def test_retries_never_inherit_native_trust(self):
        prior = self.root / "receipt.json"
        rows = [dict(row, status=code) for row, code in zip(self.plan("M", "N", allow_native=1), (0, 2))]
        runner.save(prior, dict(results=rows))
        with self.assertRaises(ValueError):
            self.plan(retry=prior)
        self.assertEqual(self.plan(retry=prior, allow_native=1), self.plan("N", allow_native=1))
        plan = self.root / "plan.json"
        for args in (["--allow-native", "1"], ["regress", "a", "--allow-native", "1"],
                     ["record", "--output", "a"], ["suite", "unknown"]):
            plan.write_text(json.dumps([dict(key="X", args=args)]))
            with self.assertRaises(ValueError):
                self.plan(plan=plan)

    def test_timeout_and_empty_check(self):
        with self.assertRaises(subprocess.TimeoutExpired):
            runner.command([sys.executable, "-c", "import time;time.sleep(10)"], timeout=.1)
        with patch.object(scenario, "invoke", return_value=0):
            result = scenario.run_case(None, self.plan("M")[0], self.root,
                                       Namespace(timeout=1, wait=0), self.names)
        self.assertIn("no passing assertions", result["error"])
        self.assertNotEqual(result["status"], 0)

    def test_feedback_distinguishes_work_without_logging_private_arguments(self):
        def issue(args):
            lease = {"resource": "native"}
            with patch.object(scenario.isolation, "slot", return_value=nullcontext(lease)), \
                    patch.object(scenario.runner, "command", return_value=subprocess.CompletedProcess([], 0)):
                scenario.invoke("Checks.dll", args, False, project=self.root)
            self.assertNotIn("private", json.dumps(lease))
            return lease["scenario"]
        replay = ["replay", "private.rcm", "--at", "17"]
        self.assertEqual(issue(replay), issue(replay))
        self.assertNotEqual(issue(replay), issue(replay[:-1] + ["19"]))
        self.assertNotEqual(issue(["suite", "M"]), issue(["suite", "N"]))

    def test_inherited_measurement_has_one_queue_and_nested_execution_window(self):
        for args, wait in (({}, 600), (dict(wait=2700), 2700)):
            timing = {}
            with self.subTest(wait=wait), patch.object(scenario.isolation, "slot", return_value=nullcontext({})) as slot, \
                    patch.object(scenario.runner, "command", return_value=subprocess.CompletedProcess([], 0)) as run:
                scenario.invoke("Checks.dll", ["suite", "M"], False, timeout=9, project=self.root, timing=timing, **args)
                slot.assert_called_once_with("native", wait, project=self.root)
                self.assertEqual(run.call_args.kwargs["timeout"], 9)
                self.assertTrue(timing["inherited"])
                self.assertNotIn("queue_s", timing)
                self.assertEqual(timing["run_s"], timing["ended_s"] - timing["started_s"])

    def test_batch_admission_before_runtime_setup(self):
        with patch.object(scenario, "TESTS", self.root), patch.object(scenario.managed, "sdk"), \
                patch.object(scenario.isolation, "slot", side_effect=InterruptedError) as slot:
            out = self.root / "refused"
            with patch("sys.stderr"), self.assertRaises(SystemExit):
                scenario.batch(["--out", str(out), "--wait", "inf", "M"])
            slot.assert_not_called()
            self.assertFalse(out.exists())
            for args, wait in (([], 600), (["--wait", "0"], 0), (["--wait", "2700"], 2700)):
                with self.subTest(wait=wait), self.assertRaises(InterruptedError):
                    scenario.batch(["--out", str(self.root / str(wait)), "--no-build", *args, "M"])
                slot.assert_called_once_with("managed", wait)
                slot.reset_mock()

    def test_stale_sibling_and_profile(self):
        out = self.root / "bin"
        out.mkdir()
        for ext in (".dll", ".deps.json", ".runtimeconfig.json"):
            (out / ("Checks" + ext)).write_text("original")
        dll = out / "Checks.dll"
        source = dict(profile=dict(TargetPath=str(dll)))
        stamp = self.root / "obj/scenario-build.json"
        stamp.parent.mkdir()
        with patch.object(scenario, "TESTS", self.root), patch.object(scenario, "PROJECT", self.root), \
             patch.object(scenario, "inputs", return_value=source), patch.object(scenario.managed, "sdk"), \
             patch.object(scenario.isolation, "slot", return_value=nullcontext()):
            runner.save(stamp, dict(source=source, outputs=scenario.siblings(dll)))
            with scenario.prepare(True) as (_, build):
                self.assertEqual(build["builds"], 0)
            source["profile"]["DefineConstants"] = "ALTERNATE"
            with self.assertRaisesRegex(ValueError, "stale"), scenario.prepare(True):
                self.fail("Accepted a changed build profile")
            source["profile"].pop("DefineConstants")
            dll.with_suffix(".deps.json").write_text("tampered")
            with self.assertRaisesRegex(ValueError, "stale"), scenario.prepare(True):
                self.fail("Accepted a changed dependency")

    def test_checks_build_seals_restored_inputs_and_refuses_late_changes(self):
        dll = self.root / "bin/Checks.dll"
        dll.parent.mkdir()
        for ext in (".dll", ".deps.json", ".runtimeconfig.json"):
            dll.with_suffix(ext).write_bytes(b"fixture")
        def state(option):
            return dict(profile=dict(TargetPath=str(dll), RuntimeHostConfigurationOption=option))
        stamp = self.root / "obj/scenario-build.json"
        for final in ("changed", "restored"):
            with self.subTest(final=final), patch.object(scenario, "TESTS", self.root), \
                    patch.object(scenario, "PROJECT", self.root), \
                    patch.object(scenario.isolation, "slot", return_value=nullcontext()), \
                    patch.object(scenario.runner, "command") as build, \
                    patch.object(scenario, "inputs", side_effect=[state("cold"), state("restored"), state(final)]) as read:
                if final == "changed":
                    with self.assertRaisesRegex(ValueError, "changed during build"), scenario.prepare():
                        self.fail("Accepted a changed profile")
                    self.assertFalse(stamp.exists())
                else:
                    with scenario.prepare() as (_, receipt):
                        self.assertEqual(receipt["source"], state("restored"))
                    self.assertEqual(runner.read(stamp)["source"], state("restored"))
                self.assertEqual([c.kwargs for c in read.call_args_list], [{}, {"restore": True}, {}])
                build.assert_called_once()
                self.assertIn("--no-restore", build.call_args.args[0])

    def test_native_host_requires_source_and_executable(self):
        source = {"versions": {"sdk": "one"}, "files": {"Core.cs": "original"}}
        receipt = self.root / "Builds/Tools/native-host.json"
        host = self.root / "Builds/Host/CrossingServer"
        for path in (receipt, host):
            path.parent.mkdir(parents=True)
        host.write_bytes(b"native")
        host.chmod(0o700)
        with patch.object(scenario.managed, "host_inputs", return_value=(source, {})):
            def rejected():
                with self.assertRaisesRegex(ValueError, "Missing or stale"):
                    scenario.managed.require_host(self.root)
            rejected()
            receipt.write_text("partial")
            rejected()
            runner.save(receipt, dict(source=source, binary=scenario.digest(host)))
            scenario.managed.require_host(self.root)
            for key in ("versions", "files"):
                with patch.dict(source[key], added="changed"):
                    rejected()
            host.chmod(0o600)
            rejected()
            host.chmod(0o700)
            host.write_bytes(b"changed")
            rejected()
            host.unlink()
            rejected()

    def test_only_sealed_reference_is_reusable(self):
        key = "case"
        path = self.root / "receipt.json"
        build = self.root / "build.json"
        dll = "Tests/bin/Release/net11.0/Checks.dll"
        log = self.root / key / "output.log"
        log.parent.mkdir()
        log.write_text("PASS")
        row = dict(key=key, status=0, pass_lines=1, log=scenario.digest(log), args=["suite", "M"])
        source = dict(profile=dict(TargetPath=str(self.root / dll)))
        runner.save(build, dict(source=source, outputs={dll: "assembly"}))
        data = dict(schema=2, complete=True, requested=1, results=[row], failures=0, target=dll,
                    source=scenario.fingerprint(source), build=scenario.digest(build), assembly="assembly")
        def save(**edits):
            runner.save(path, {**data, **edits})
            (self.root / "receipt.sha256").write_text(scenario.digest(path))
        for bad in (dict(schema=3), dict(complete=False), dict(requested=2), dict(target="other"),
                    dict(results=[row, row], requested=2), dict(assembly="changed")):
            save(**bad)
            with self.assertRaises(ValueError):
                scenario.reference(path, dll)
        save()
        self.assertEqual(scenario.reference(path, dll), (scenario.digest(path), [row]))
        for file in (log, build, path):
            original = file.read_bytes()
            file.write_bytes(original + b" ")
            with self.assertRaises(ValueError):
                scenario.reference(path, dll)
            file.write_bytes(original)


if __name__ == "__main__":
    unittest.main()
