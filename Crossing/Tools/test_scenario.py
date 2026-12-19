"""Batch controls. The integration check exercises the real compiled selectors."""
from argparse import Namespace
from contextlib import nullcontext
import json
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest
from unittest.mock import patch

import scenario
import coverage_registry
import runner


def entry(key, host=False):
    return dict(key=key, aliases=["CROSSING_" + key], host=host,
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

    def test_registry_and_aliases(self):
        self.assertEqual(self.index["network"], ["M", "N"])
        self.assertEqual(self.plan("M"), self.plan("CROSSING_M"))
        for keys in ((), ("unknown",), ("M", "CROSSING_M"), ("M", "M"), ("N",)):
            with self.assertRaises(ValueError):
                self.plan(*keys)
        self.assertEqual(self.plan("N", allow_native=1)[0]["key"], "N")
        with self.assertRaises(ValueError):
            scenario.host_for(["--allow-native", "1", "regress", "bundle"], self.names)
        for invalid in ([], [entry("M"), entry("CROSSING_M")], [dict(entry("M"), host=True)],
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
            self.assertEqual(scenario.prepare(True)[1]["builds"], 0)
            source["profile"]["DefineConstants"] = "ALTERNATE"
            with self.assertRaises(ValueError):
                scenario.prepare(True)
            source["profile"].pop("DefineConstants")
            dll.with_suffix(".deps.json").write_text("tampered")
            with self.assertRaises(ValueError):
                scenario.prepare(True)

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
