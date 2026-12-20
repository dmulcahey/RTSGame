"""Dispatch contracts with disposable external modules and the real test loader."""
import json
from contextlib import nullcontext
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest
from unittest.mock import patch

import checks


class Dispatch(unittest.TestCase):
    def setUp(self):
        scratch = tempfile.TemporaryDirectory()
        self.addCleanup(scratch.cleanup)
        self.root = Path(scratch.name)
        self.items = {"A": {"provider": "managed"}, "B": {"provider": "native"},
                      "Tools/test_fixture.py": {"provider": "python"}}
        self.names = {"A": {"key": "A"}, "CROSSING_A": {"key": "A"}, "B": {"key": "B"}}

    def choose(self, *argv):
        return checks.select(checks.options(argv), self.names, {"network": ["A", "B"]}, self.items)

    def test_read_the_live_selectors(self):
        self.assertEqual(self.choose("targeted", "CROSSING_A"), ["A"])
        self.assertEqual(self.choose("targeted", "cap:network"), ["A", "B"])
        for args in (("targeted",), ("targeted", "A", "CROSSING_A"), ("targeted", "cap:absent"),
                     ("targeted", "MISSING"), ("targeted", "A", "cap:network")):
            with self.assertRaises(ValueError):
                self.choose(*args)

    def test_disappeared_module_is_not_success(self):
        plan = self.root / "plan.json"
        plan.write_text(json.dumps(dict(inventory=self.items)))
        del self.items["Tools/test_fixture.py"]
        with self.assertRaisesRegex(ValueError, "disappeared"):
            self.choose("integration", "--expect", str(plan))

    def test_skill_shell_examples_are_never_executed(self):
        doc = self.root / "crossing-test/SKILL.md"
        doc.parent.mkdir()
        with patch.object(checks, "SKILLS", self.root):
            with self.assertRaisesRegex(ValueError, "No shell examples"):
                checks.skill_shell()
            doc.write_text("```sh\nexit 42\n```\n")
            self.assertEqual(checks.skill_shell(), 0)
            doc.write_text("```bash\nif :\n```\n")
            with self.assertRaisesRegex(ValueError, "Invalid shell"):
                checks.skill_shell()

    def test_same_module_name_in_isolated_directories(self):
        test = """import unittest
from helper import observed
class Cases(unittest.TestCase):
    def test_observation(self):
        self.assertEqual(observed, {})
"""
        paths = []
        for n in (1, 2):
            folder = self.root / str(n)
            folder.mkdir()
            (folder / "helper.py").write_text(f"observed = {n}")
            module = folder / "test_observed.py"
            module.write_text(test.format(n))
            paths.append(module)
        selected = [str(p.relative_to(self.root)) for p in paths]
        plan = dict(selected=selected, inventory={name: dict(provider="python") for name in selected})
        with patch.object(checks, "PROJECT", self.root), patch.object(checks, "admission", return_value=nullcontext()):
            opts = checks.options(["integration", "--jobs", "1", "--out", str(self.root / "run")])
            self.assertEqual(checks.dispatch(opts, plan), 0)
        self.assertEqual(len(list((self.root / "run").glob("check-*.log"))), 2)

    def test_documented_batches_respect_serial_profile(self):
        opts = checks.options(["full", "--jobs", "1"])
        _, command, _ = next(checks.deferred(opts, self.root, ["scenario-examples"], {}))
        self.assertEqual(command[:3], ["env", "CROSSING_MAX_JOBS=1", "bash"])
        self.assertIn("Tools/scenario.sh batch", command[-1])

    def test_overlapping_commands_have_private_temp_and_ordered_results(self):
        # These fixture programs synchronize with one another inside the test's
        # own lease. Neither can pass if dispatch serializes the pair.
        probe = """import sys, tempfile, time
from pathlib import Path
root, name, other = sys.argv[1:]
work = Path(tempfile.gettempdir())
(work / 'exclusive').touch(exist_ok=False)
(Path(root) / name).write_text(str(work))
deadline = time.monotonic() + 10
while not (Path(root) / other).is_file():
    if time.monotonic() >= deadline:
        raise RuntimeError('no overlap')
    time.sleep(.02)
"""
        output = self.root / "parallel"
        opts = checks.options(["integration", "--out", str(output)])
        keys = ["first", "second"]
        plan = dict(selected=keys, inventory={k: dict(provider="control") for k in keys})
        fixtures = [(k, [sys.executable, "-B", "-c", probe, self.root, k, other], None)
                    for k, other in zip(keys, reversed(keys))]
        with patch.object(checks, "independent", return_value=fixtures), \
                patch.object(checks.submissions, "width", return_value=2):
            self.assertEqual(checks.dispatch(opts, plan), 0)
        self.assertEqual(list(checks.runner.read(output / "results.json")), keys)
        for index, key in enumerate(keys, 1):
            self.assertEqual(Path((self.root / key).read_text()), output.resolve() / f"check-{index:03d}")

    def test_nested_suite_budget_and_reverse_completion(self):
        plan = dict(selected=["Tools/test_scale.py", "Tools/test_fixture.py", "A", "B", "skill-shell"],
                    assembly="fixture", inventory={**self.items, "Tools/test_scale.py": dict(provider="python"),
                                                   "skill-shell": dict(provider="control")})
        def reverse(execute, jobs, width):
            batch = jobs[0]
            self.assertEqual([j.name for j in jobs[1:]], ["Tools/test_fixture.py", "skill-shell"])
            cases = int(batch.argv[batch.argv.index("--jobs") + 1])
            self.assertEqual((width, cases), (min(2, limit), min(2, limit)))
            self.assertLessEqual(cases + width - 1, limit)
            for index in reversed(range(len(jobs))):
                job = jobs[index]
                if index == 0:
                    self.assertEqual(job.keys, ["A", "B"])
                    yield index, [(key, 0, Path(__file__)) for key in job.keys]
                else:
                    job.log.touch()
                    yield index, [(job.name, 0, job.log)]
        def writer(job):
            self.assertTrue(job.writes_project)
            self.assertIn("A", checks.runner.read(job.log.parent / "results.json"))
            with patch.object(checks.isolation, "slot") as slot:
                checks.admission(job, job.log.parent)
                slot.assert_called_once_with("managed", 600, project=checks.PROJECT.parent)
            job.log.touch()
            return [(job.name, 0, job.log)]
        for limit in (1, 3):
            out = self.root / str(limit)
            opts = checks.options(["integration", "--jobs", str(limit), "--allow-native", "1", "--out", str(out)])
            with patch.object(checks.submissions, "width", return_value=limit), \
                    patch.object(checks.submissions, "completed", reverse), patch.object(checks, "execute", writer):
                self.assertEqual(checks.dispatch(opts, plan), 0)
            self.assertEqual(list(checks.runner.read(out / "results.json")), plan["selected"])

    def test_exact_suite_receipt(self):
        batch = checks.Suites(["A", "B"], self.root, [], "fixture")
        a, b = [dict(key=k, args=["suite", k], status=0) for k in batch.keys]
        receipt = dict(complete=True, assembly=batch.assembly, results=[a, b], failures=0)
        with patch.object(checks.scenario, "batch", return_value=0), patch.object(checks.runner, "read") as read:
            read.return_value = receipt
            self.assertEqual([r[0] for r in checks.execute(batch)], batch.keys)
            for edit in (dict(complete=False), dict(assembly="changed"), dict(failures=1),
                         dict(results=[]), dict(results=[a]), dict(results=[a, a]),
                         dict(results=[b, a]), dict(results=[a, dict(b, args=["suite", "A"])])):
                read.return_value = {**receipt, **edit}
                with self.assertRaisesRegex(ValueError, "suite receipt"):
                    checks.execute(batch)

    def test_setup_failure_stops_dependents_even_with_leftover_outputs(self):
        plan = dict(selected=["compare", "scorecard"], inventory={k: dict(provider="diagnostic")
                                                                 for k in ("compare", "scorecard")})
        for failed in ("diagnostic-build", "scorecard"):
            out = self.root / failed
            def fixture(job):
                job.log.touch()
                if job.name == "diagnostic-build":
                    worker = out / "preflight/Release/diagnostics/artifacts/bin/a/b/Diagnostics"
                    worker.parent.mkdir(parents=True)
                    worker.touch()
                return [(job.name, int(job.name == failed), job.log)]
            opts = checks.options(["integration", "--out", str(out)])
            with patch.object(checks, "execute", side_effect=fixture), self.assertRaisesRegex(ValueError, "failed"):
                checks.dispatch(opts, plan)
            results = checks.runner.read(out / "results.json")
            self.assertEqual(list(results), ["diagnostic-build"] + (["scorecard"] if failed == "scorecard" else []))
            self.assertEqual(results[failed]["status"], 1)

    def test_interrupted_and_invalid_completions_cannot_pass(self):
        plan = dict(selected=["a.sh", "b.sh"], inventory={k: dict(provider="shell") for k in ("a.sh", "b.sh")})
        for fault in ("interrupted", "missing", "duplicate", "swapped"):
            def partial(execute, jobs, width):
                jobs[1].log.touch()
                result = [(jobs[1].name, 0, jobs[1].log)]
                yield int(fault != "swapped"), result
                if fault == "interrupted":
                    raise KeyboardInterrupt
                if fault == "duplicate":
                    yield 1, result
            out = self.root / fault
            opts = checks.options(["integration", "--out", str(out)])
            with patch.object(checks.submissions, "completed", partial), \
                    self.assertRaises(KeyboardInterrupt if fault == "interrupted" else ValueError):
                checks.dispatch(opts, plan)
            if fault != "swapped":
                self.assertEqual(list(checks.runner.read(out / "results.json")), ["b.sh"])

    def test_empty_skipped_failed_and_missing_providers(self):
        file = self.root / "test_external.py"
        for body in (None, "pass", "import not_a_real_test_requirement",
                     "import unittest\nclass T(unittest.TestCase):\n def test_x(self): self.skipTest('missing')",
                     "import unittest\nclass T(unittest.TestCase):\n def test_x(self): self.fail('failure')"):
            if body is not None:
                file.write_text(body)
            result = subprocess.run([sys.executable, "-B", checks.__file__, "_unit", file],
                                    capture_output=True, timeout=15)
            self.assertNotEqual(result.returncode, 0, result.stdout)


if __name__ == "__main__":
    unittest.main()
