"""Dispatch contracts with disposable external modules and the real test loader."""
import hashlib
import json
from io import StringIO
import os
from contextlib import contextmanager, nullcontext, redirect_stderr
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest
from unittest.mock import patch

import checks


def fixture_unit(project, path, *, synthetic_seal=False):
    # The fixture explicitly selects the owned project in its child. The CLI
    # always resolves production providers inside its own source workspace.
    code = """
from contextlib import nullcontext
from pathlib import Path
import sys
from unittest.mock import patch
tools, project, sealed, *args = sys.argv[1:]
sys.path.insert(0, tools)
import checks
checks.PROJECT = Path(project)
registry = patch.object(checks.workspace_lifecycle, "check_seal") if sealed == "1" else nullcontext()
with registry:
    sys.exit(checks.cli(args))
"""
    return [sys.executable, "-B", "-c", code, str(Path(checks.__file__).parent),
            project, str(int(synthetic_seal)), "_unit", path]


def track_fixture(project, *paths):
    subprocess.run(["git", "init", "-q", "--template=", project.parent], check=True)
    subprocess.run(["git", "add", "--", *paths], cwd=project, check=True)


def managed_fixture(project, binary="bin/Checks.dll"):
    # Empty test projects still declare the same two fixture dependencies.
    inventory = project / "Tools/checkout_inventory.json"
    inventory.parent.mkdir(parents=True, exist_ok=True)
    if not inventory.exists():
        inventory.write_text(json.dumps({"scenarioNestedRuns": {}, "scenarioInputs": {},
                                         "managedRoutes": [], "scope": {"portable": []}}))
    catalogue = project / Path(checks.workspace.SITUATION_CATALOGUE).relative_to("Crossing")
    catalogue.parent.mkdir(parents=True)
    catalogue.write_text(json.dumps({"version": 1, "cases": {}}))
    dll = project / binary
    dll.parent.mkdir(parents=True)
    return dll


def diagnostic_fixture(out, payload=b"assembly"):
    root = out.resolve() / "preflight/Release/diagnostics"
    worker = root / "artifacts/bin/Diagnostics/release/Diagnostics"
    worker.parent.mkdir(exist_ok=True, parents=True)
    paths = [worker.with_suffix(ext) for ext in ("", ".dll", ".runtimeconfig.json", ".deps.json")]
    for path in paths:
        path.write_bytes(payload if path.suffix == ".dll" else b"runtime")
    stamp = root / "managed.json"
    checks.atomic(stamp, dict(source=dict(profile=dict(TargetPath=str(worker.with_suffix(".dll")))),
                              outputs={str(path): checks.scenario.digest(path) for path in paths}))
    checks.atomic(root / "result.json", dict(result="pass", target="diagnostics", profile="Release",
                                             evidence=checks.scenario.digest(stamp)))
    return worker


def suite_completion(folder, key, timing, *, failed=False):
    log = folder / key / "output.log"
    log.parent.mkdir()
    # The guard-order fixture substitutes execution, including the actual
    # direct-case declarations expected from successful guarded delegates.
    owners = {"ROSTER_SCHEMA": "MatchSchema.Check", "SCRATCH": "DuelChecks.ScratchChecks",
              "ACTOR_COLUMNS": "DuelChecks.ActorColumnsChecks", "WATCH_READBACK": "WatchReadbackChecks.Run",
              "ACTIVE_SCALE": "DuelChecks.ActiveScaleChecks"}
    text = "PASS fixture\n"
    observations = []
    if key == "ACTOR_COLUMNS":
        observations.extend((
            ("actor-identity-packets", dict(Owner=9, Observer=0, Full=9, ObserverLoad=1)),
            ("packed-roster-origin", dict(ForeignHandle=False, ColdRestore=True, Rows=10)),
            ("dirty-groups-managed", dict(Bound=False, Live=0)),
            ("dirty-groups-bound", dict(Bound=True, Live=0)),
            ("pose-writes-managed", dict(Bound=False, Live=0, Actors=65)),
            ("pose-writes-bound", dict(Bound=True, Live=0, Actors=65)),
        ))
    metrics = []
    if key == "ACTIVE_SCALE":
        name = "full-ordered-movement-and-resume"
        observations.append((name, dict(PerSeat=3, Seats=2, Moving=6, AcceptedMarches=12,
                                        StartTick=1, Window=4, EndTick=9, RestoredTick=9,
                                        InputCount=12, Staged=True)))
        metric = dict(family_fixture_timing(key), Complete=True, Reason=None, SpanCount=3,
                      WallUs=13, LiveUs=12, LiveTicks=12, ActorRows=72)
        text += "SCENARIO_TIMING " + json.dumps(metric) + "\n"
        spans = []
        for part in ("first", "second", "restored"):
            span = dict(Name=f"{name}/{part}-window", LiveUs=4, LiveTicks=4, ActorRows=24,
                        HeldSteps=0, AcceptedOrders=0, RejectedOrders=0)
            spans.append(span)
            text += "SCENARIO_SPAN " + json.dumps(dict(span, Schema=1, CaseId=key)) + "\n"
        metrics.append(dict(metric, Spans=spans))
    if key in owners:
        observations.append(("case-complete", dict(Owner=owners[key], Passed=True)))
    for name, facts in observations:
        text += "SCENARIO_OBSERVATION " + json.dumps(dict(Schema=1, CaseId=key, Name=name, Facts=facts)) + "\n"
    log.write_text("FAIL deliberate fault\n" if failed else text)
    row = dict(key=key, args=["suite", key], inputs={}, status=int(failed), pass_lines=int(not failed),
               recorded=[], native=False, log=checks.scenario.digest(log), output=str(log), timing=timing)
    if failed:
        row["error"] = "deliberate fault"
    else:
        if metrics:
            row["caseMetrics"] = metrics
        row["simulation"] = checks.scenario.simulation(log.parent, False, [])
    return checks.scenario.CaseCompletion(row["status"], row["native"], row)


def layout_observation(case):
    from feature_evidence import LAYOUT_CASES

    facts = {
        LAYOUT_CASES[0]: ("render-pixel-mapping", dict(Points=[[361, 579], [1762, 1048],
            [1810.2325, 1037.2093], [46.046513, 290.23254], [960, 540], [960, -61.395348],
            [0, 540], [2240, 540]])),
        LAYOUT_CASES[1]: ("synthetic-caption-layout", dict(Bypassed=[True] * 10, InteractiveBypass=False,
            SampleCount=3, Dialogue="First line\nNext line", AboveBallot=[True, True, False],
            CaptionCount=40, Speakers=["Speaker 20", "Speaker 21", "Speaker 32", "Speaker 33",
                                       "Speaker 40", None, None, "Speaker 01"])),
    }
    name, observed = facts[case]
    return dict(Schema=1, CaseId=case, Name=name, Facts=observed), family_fixture_timing(case)


def family_fixture_timing(case):
    return dict(Schema=2, CaseId=case, Passed=True, Complete=False,
                Reason="no-gameplay-boundary", SpanCount=0, WallUs=1, SetupUs=1, LiveUs=0,
                VerifyUs=0, **dict.fromkeys(checks.scenario.TIMING_COUNTS, 0))


def drill_observations(case):
    from feature_evidence import DRILL_LINK_CASES
    from test_feature_evidence import drill_link_observations, drill_managed_observations

    if case == "DRILL.Managed":
        return drill_managed_observations()
    if case == "DRILL.CheckPipeBoundary":
        refused = dict(ExitCode=3, HasReply=False)
        opened = dict(ExitCode=3, Protocol=0x31475243, Reply="Checkpoint", Tick=0, InitialDigest=45,
                      Digest=45, FollowupReplies=["Advance", "Checkpoint"])
        return [("previous-hello", refused), ("missing-rules", refused),
                ("truncated-frame-length", opened), ("truncated-frame-body", opened),
                ("truncated-encoded-order", opened), ("fresh-clean-eof", dict(opened, ExitCode=0))]
    return drill_link_observations(DRILL_LINK_CASES[case])


def encode_drill_recording(recording, *, stdio, tick_offset=0):
    body = json.dumps(dict(
        Version=1, Revision=1, Protocol=0x31475243, Rate=60, FingerprintEvery=15,
        Case=recording["Case"], StdioReference=stdio,
        Initial=dict(north=recording["North"], speed=recording["Speed"], spacing=recording["Spacing"]),
        Marks=[dict(Generation=recording["Generation"], Tick=recording["Tick"] + tick_offset,
                    Digest=recording["Digest"], Order=None, Staged=None)],
    )).encode("utf-8")
    digest = hashlib.sha256(body)
    return body + digest.digest(), digest.hexdigest().upper()


def write_drill_histories(records_dir, observations, *, stdio, tick_offset=0, prefix="exercise"):
    from feature_evidence import DRILL_CHILD_PREFIX

    folder = records_dir / "drill/completed"
    folder.mkdir(parents=True, exist_ok=True)
    bound, recorded, paths = [], [], []
    for name, facts in observations:
        if not name.startswith(DRILL_CHILD_PREFIX):
            bound.append((name, facts))
            continue
        entries = []
        for entry in facts["Recordings"]:
            raw, fp = encode_drill_recording(entry, stdio=stdio, tick_offset=tick_offset)
            path = folder / f"{prefix}-{len(paths):02d}.drill"
            path.write_bytes(raw)
            paths.append(path)
            entries.append(dict(entry, Fingerprint=fp))
        staged = sum(1 for entry in entries if entry["Staged"] > 0)
        recorded.append(f"RECORDED {entries[0]['Case']} {len(entries)} verified, {staged} staged")
        bound.append((name, dict(facts, Recordings=entries)))
    return bound, recorded, paths


class ProviderInventory(unittest.TestCase):
    def setUp(self):
        scratch = self.enterContext(tempfile.TemporaryDirectory())
        self.root = Path(scratch).resolve()
        self.project = self.root / "Crossing"
        self.tools = self.project / "Tools"
        self.tools.mkdir(parents=True)
        self.enterContext(patch.object(checks, "PROJECT", self.project))
        self.test = self.tools / "test_declared.py"
        self.test.write_text("# edited tracked test\n")
        self.shell = self.tools / "declared.sh"
        self.shell.write_text("exit 42\n")
        (self.tools / "test_undeclared.py").write_text("raise AssertionError()\n")
        (self.tools / "undeclared.sh").write_text("exit 19\n")

    def test_checkout_uses_the_git_index_and_allows_source_edits(self):
        (self.root / ".git").mkdir()
        listing = b"Crossing/Tools/declared.sh\0Crossing/Tools/test_declared.py\0"
        with patch.object(checks.runner, "command",
                          return_value=subprocess.CompletedProcess([], 0, listing)) as git:
            items = checks.inventory({})
            git.assert_called_once_with(
                ["git", "--literal-pathspecs", "ls-files", "-z", "--", "Crossing/Tools",
                 "Crossing/Diagnostics", "Crossing/Tests", ".agents/skills/"],
                cwd=self.root, timeout=15, stdout=subprocess.PIPE)
            self.assertEqual({k: v["provider"] for k, v in items.items() if k.startswith("Tools/")},
                             {"Tools/declared.sh": "shell", "Tools/test_declared.py": "python"})
            self.test.write_text("# further tracked edit\n")
            self.assertIn("Tools/test_declared.py", checks.files())
            self.test.unlink()
            with self.assertRaisesRegex(ValueError, "Missing declared check Tools/test_declared.py"):
                checks.inventory({})
            target = self.root / "external.py"
            target.write_text("raise AssertionError()\n")
            self.test.symlink_to(target)
            with self.assertRaisesRegex(ValueError, "Link in .*test_declared.py"):
                checks.inventory({})

    def test_gitless_export_uses_the_registered_seal(self):
        with self.assertRaisesRegex(ValueError, "Git checkout or a registered source seal"):
            checks.inventory({})
        metadata = self.root.stat()
        files = {path.relative_to(self.root).as_posix(): checks.scenario.digest(path)
                 for path in (self.test, self.shell)}
        seal = dict(version=1, path=str(self.root), device=metadata.st_dev, inode=metadata.st_ino,
                    files=files)
        (self.root / checks.workspace.SEAL).write_text(json.dumps(seal))
        with patch.object(checks.workspace_lifecycle, "check_seal",
                          side_effect=ValueError("Unregistered source seal")):
            with self.assertRaisesRegex(ValueError, "Unregistered source seal"):
                checks.inventory({})
        with patch.object(checks.workspace_lifecycle, "check_seal") as registered, \
                patch.object(checks.runner, "command", side_effect=AssertionError("Unexpected Git command")):
            self.assertEqual(checks.files(), ["Tools/declared.sh", "Tools/test_declared.py"])
            registered.assert_called_once_with(self.root, seal)
            self.shell.write_text("exit 13\n")
            with self.assertRaisesRegex(ValueError, "Changed sealed check Tools/declared.sh"):
                checks.inventory({})
            self.shell.unlink()
            with self.assertRaisesRegex(ValueError, "Missing declared check Tools/declared.sh"):
                checks.inventory({})

    def test_sealed_provider_cannot_resolve_through_an_external_directory(self):
        metadata = self.root.stat()
        export = self.root / "external"
        self.tools.rename(export)
        self.tools.symlink_to(export, target_is_directory=True)
        files = {"Crossing/Tools/declared.sh": checks.scenario.digest(export / self.shell.name)}
        seal = dict(version=1, path=str(self.root), device=metadata.st_dev, inode=metadata.st_ino,
                    files=files)
        (self.root / checks.workspace.SEAL).write_text(json.dumps(seal))
        with patch.object(checks.workspace_lifecycle, "check_seal"):
            with self.assertRaisesRegex(ValueError, "Link in .*declared.sh"):
                checks.inventory({})

    def test_unit_rechecks_the_sealed_provider_before_import(self):
        self.test.write_text(
            "import fcntl, unittest\nfrom pathlib import Path\n"
            "class Case(unittest.TestCase):\n"
            "    def test_is_held(self):\n"
            "        with (Path(__file__).parents[2] / '.crossing-source.json').open() as lease:\n"
            "            with self.assertRaises(BlockingIOError):\n"
            "                fcntl.flock(lease, fcntl.LOCK_EX | fcntl.LOCK_NB)\n")
        metadata = self.root.stat()
        key = "Crossing/Tools/test_declared.py"
        seal = dict(version=1, path=str(self.root), device=metadata.st_dev, inode=metadata.st_ino,
                    files={key: checks.workspace.sha(self.test)})
        (self.root / checks.workspace.SEAL).write_text(json.dumps(seal))
        with patch.object(checks.workspace_lifecycle, "check_seal") as registered, \
                patch.object(sys, "path", sys.path.copy()), patch.dict(sys.modules):
            with redirect_stderr(StringIO()) as nested:
                self.assertEqual(checks.unit_checks(self.test), 0)
            log = self.root / "nested-unit.log"
            log.write_text(nested.getvalue())
            expected = seal["files"][key]
            case = "test_declared.Case.test_is_held"
            report = checks.unit_report(log, "Tools/test_declared.py", expected, [case])
            self.assertIsNotNone(report)
            self.assertEqual(report["executed"], [case])
            self.assertEqual(report["results"], [dict(id=case, status="passed")])
            self.assertTrue(checks.unit_completed(log, expected))
            registered.assert_called_once_with(self.root, seal)
            registered.reset_mock()
            self.test.write_text("print('ran changed sealed bytes')\n")
            with patch.object(checks.importlib.util, "spec_from_file_location") as load:
                with self.assertRaisesRegex(ValueError, "Changed or undeclared sealed check"):
                    checks.unit_checks(self.test)
                load.assert_not_called()
            registered.assert_called_once_with(self.root, seal)

    def test_portable_dispatch_requires_the_exact_tracked_case_inventory(self):
        local = "Tools/test_declared.py"
        edition = ".agents/skills/crossing-atlas-edition/scripts/test_edition.py"
        release = ".agents/skills/crossing-release/scripts/test_release.py"
        providers = {local: self.test, edition: self.root / edition, release: self.root / release}
        prefix = "import unittest\nclass Case(unittest.TestCase):\n"
        passing = ("    def test_control(self):\n"
                   "        print('provider test body ran')\n"
                   "        self.assertEqual(1, 1)\n")
        retained = "    def test_retained(self): self.assertEqual(2, 2)\n"
        for path in providers.values():
            path.parent.mkdir(parents=True, exist_ok=True)
            path.write_text(prefix + passing + retained)
        contract = self.root / checks.CHECKOUT_INVENTORY
        cases = {key: [f"{path.stem}.Case.test_control", f"{path.stem}.Case.test_retained"]
                 for key, path in providers.items()}
        policy = {key: {"provider": "python"} for key in providers}
        valid = dict(schema=1, inventory=policy, pythonCases=cases)
        contract.write_text(json.dumps(valid))
        track_fixture(self.project, contract, *providers.values(), self.shell)

        command = checks.runner.command

        def worker(argv, **kwargs):
            if "_unit" in argv:
                argv = fixture_unit(self.project, argv[-1])
            return command(argv, **kwargs)

        def run(label, *selection):
            output = self.root / label
            return checks.main(["targeted", *(selection or tuple(providers)), "--jobs", "1", "--out", str(output)])

        with patch.object(checks.scenario.projections, "check"), \
                patch.object(checks.isolation, "producer", return_value=nullcontext({})), \
                patch.object(checks.affected, "verified_source", return_value=None), \
                patch.object(checks, "admission", return_value=nullcontext()), \
                patch.object(checks.runner, "command", side_effect=worker):
            self.assertEqual(run("all"), 0)
            outcome = checks.runner.read(self.root / "all/results.json")
            for key, expected in cases.items():
                self.assertEqual(outcome[key]["python"]["executed"], expected)
                self.assertIn("provider test body ran", Path(outcome[key]["evidence"]).read_text())

            contract.unlink()
            with self.assertRaisesRegex(ValueError, "Missing checkout Python case inventory"):
                run("missing", edition)
            self.assertFalse((self.root / "missing").exists())
            invalid = (
                ("old-schema", dict(valid, schema=0), "Invalid checkout Python provider"),
                ("absent", dict(schema=1, inventory=policy), "Missing or invalid"),
                ("partial", dict(valid, pythonCases={local: cases[local]}), "case inventories differ"),
                ("deleted-provider", dict(valid, inventory={local: policy[local]}), "providers differ"),
                ("duplicate", dict(valid, pythonCases={**cases, release: cases[release] * 2}), "Invalid checkout Python case IDs"),
            )
            for label, snapshot, reason in invalid:
                with self.subTest(label=label):
                    contract.write_text(json.dumps(snapshot))
                    with self.assertRaisesRegex(ValueError, reason):
                        run(label, local)
                    self.assertFalse((self.root / label).exists())

            contract.write_text(json.dumps(valid))
            for label, source, reason in (
                    ("missing-live", prefix + passing, "Missing: ['test_declared.Case.test_retained']"),
                    ("extra-live", prefix + passing + retained.replace("test_retained", "test_added") + retained,
                     "Extra: ['test_declared.Case.test_added']"),
                    ("renamed-live", prefix + passing + retained.replace("test_retained", "test_added"),
                     "Missing: ['test_declared.Case.test_retained']. Extra: ['test_declared.Case.test_added']"),
                    ("skipped-live", prefix + passing + retained.replace("self.assertEqual(2, 2)", "self.skipTest('sentinel')"),
                     "Mandatory assertions missing, skipped")):
                with self.subTest(label=label):
                    self.test.write_text(source)
                    self.assertEqual(run(label, local), 1)
                    log = (self.root / label / "check-001.log").read_text()
                    self.assertIn(reason, log)
                    if label == "skipped-live":
                        self.assertIn("provider test body ran", log)
                    else:
                        self.assertNotIn("provider test body ran", log)
                        self.assertNotIn(checks.UNIT_RESULTS, log)
            self.test.write_text(prefix + passing + retained)
            self.assertEqual(run("restored"), 0)

    def test_skill_provider_uses_the_same_sealed_source_and_exact_case_results(self):
        key = ".agents/skills/crossing-atlas-edition/scripts/test_edition.py"
        provider = self.root / key
        provider.parent.mkdir(parents=True)
        dependency = provider.with_name("edition_fixture.py")
        dependency.write_text("SUBJECTS = 7\n")
        provider.write_text(
            "from edition_fixture import SUBJECTS\nimport unittest\n"
            "class Case(unittest.TestCase):\n"
            "    def test_subjects(self): self.assertEqual(SUBJECTS, 7)\n")
        files = {p.relative_to(self.root).as_posix(): checks.workspace.sha(p) for p in (provider, dependency)}
        metadata = self.root.stat()
        seal = dict(version=1, path=str(self.root), device=metadata.st_dev, inode=metadata.st_ino, files=files)
        (self.root / checks.workspace.SEAL).write_text(json.dumps(seal))
        child = fixture_unit(self.project, provider, synthetic_seal=True)

        def run():
            return subprocess.run(child, cwd=self.project, capture_output=True, text=True, timeout=15)

        with patch.object(checks.workspace_lifecycle, "check_seal"):
            items = checks.inventory({})
            opts = checks.options(["targeted", key])
            self.assertEqual(checks.select(opts, {}, items), [key])
            self.assertEqual(list(checks.independent(dict(selected=[key], inventory=items)))[0][1][-1], provider)
            opts.selectors = [str(provider)]
            with self.assertRaisesRegex(ValueError, "Missing requested provider"):
                checks.select(opts, {}, items)
            good = run()
            self.assertEqual(good.returncode, 0, good.stderr)
            log = self.root / "good.log"
            log.write_text(good.stderr)
            case = "test_edition.Case.test_subjects"
            row = checks.unit_report(log, key, files[key], [case])
            self.assertEqual(row["results"], [dict(id=case, status="passed")])
            for selector, digest, cases in (
                    ("Tools/test_edition.py", files[key], [case]), (key, files[key], [case, case]),
                    (key, "0"*64, [case])):
                self.assertIsNone(checks.unit_report(log, selector, digest, cases))
            log.write_text(good.stderr * 2)
            self.assertIsNone(checks.unit_report(log, key, files[key], [case]))

            dependency.write_text("print('undeclared dependency executed')\nSUBJECTS = 7\n")
            changed = run()
            self.assertEqual(changed.returncode, 1, changed.stderr)
            self.assertIn("Changed sealed Python dependency", changed.stderr)
            self.assertEqual(changed.stdout, "")
            external = Path(self.enterContext(tempfile.TemporaryDirectory()))
            outside = external / "external.py"
            outside.write_text(dependency.read_text())
            dependency.unlink()
            dependency.symlink_to(outside)
            linked = run()
            self.assertEqual(linked.returncode, 1, linked.stderr)
            self.assertIn("Link in ", linked.stderr)
            self.assertEqual(linked.stdout, "")

        # Equal-size, equal-mtime source exposes a timestamp-valid stale
        # bytecode file. The production worker must bypass it at startup.
        import py_compile
        bootstrap = self.root / "scope_bootstrap.py"
        bootstrap.write_text("VALUE = 'cached'\n")
        before = bootstrap.stat()
        py_compile.compile(str(bootstrap), doraise=True, invalidation_mode=py_compile.PycInvalidationMode.TIMESTAMP)
        bootstrap.write_text("VALUE = 'source'\n")
        os.utime(bootstrap, ns=(before.st_atime_ns, before.st_mtime_ns))
        argv = [sys.executable, "-E", "-s", "-B", "-c",
                "import sys; sys.path.insert(0, sys.argv[1]); from scope_bootstrap import VALUE; print(VALUE)",
                str(self.root)]
        for scoped, expected in ((False, "cached"), (True, "source")):
            log = self.root / f"bootstrap-{expected}.log"
            worker = checks.Check("bootstrap", argv, None, log, self.project, 10, 1, scoped_python=scoped)
            (_, status, _, _, _), = checks.execute(worker)
            self.assertEqual(status, 0, log.read_text())
            self.assertEqual(log.read_text().strip(), expected)


class Dispatch(unittest.TestCase):
    def setUp(self):
        scratch = tempfile.TemporaryDirectory()
        self.addCleanup(scratch.cleanup)
        self.root = Path(scratch.name).resolve()
        self.items = {"A": {"provider": "managed"}, "B": {"provider": "native"},
                      "Tools/test_fixture.py": {"provider": "python"}}

    def choose(self, *argv):
        return checks.select(checks.options(argv), {"network": ["A", "B"]}, self.items)

    # A child can pass its checks and fail while releasing its lease.
    # Keep this cheap control while dispatch shortens worker exceptions.
    def test_blocked_dispatch_preserves_private_worker_trace(self):
        selected = ["Tools/test_fixture.py"]
        for collision in (False, True):
            out = self.root / ("collision" if collision else "blocked")
            opts = checks.options(["targeted", *selected, "--out", str(out)])
            log = out / "dispatch.log"

            def interrupted(*args):
                if collision:
                    log.write_text("existing")
                cause = PermissionError("lease cleanup")
                cause.add_note("Traceback from private worker")
                raise cause

            with patch.object(checks, "execute_plan", interrupted), self.assertRaisesRegex(PermissionError, "lease cleanup"):
                checks.dispatch(opts, dict(inventory=self.items, selected=selected))
            summary = checks.runner.read(out / "summary.json")
            self.assertFalse(summary["complete"])
            self.assertEqual(summary["missing"], selected)
            self.assertEqual(summary["blocker"], "PermissionError lease cleanup")
            if collision:
                self.assertEqual(log.read_text(), "existing")
            else:
                self.assertIn("in interrupted", log.read_text())
                self.assertIn("Traceback from private worker", log.read_text())
                self.assertNotIn("private worker", json.dumps(summary))

    def test_cli_keeps_unexpected_worker_stacks_private(self):
        problem = RuntimeError("lease cleanup\nprivate tool output")
        problem.add_note("private worker stack")
        with patch.object(checks, "main", side_effect=problem):
            self.assertEqual(checks.cli([]), "Checks failed. RuntimeError lease cleanup")
        self.assertEqual(len(checks.blocker(RuntimeError("x" * 512))), 320)
        for signal in (KeyboardInterrupt(), SystemExit(2)):
            with patch.object(checks, "main", side_effect=signal), self.assertRaises(type(signal)):
                checks.cli([])

    def test_lease_work_and_coverage_are_different(self):
        # The selector clock missed a long frozen-runtime admission. Keep
        # a tiny overlap, reuse and absent-clock control in the dispatcher.
        def lease(start, wait, run):
            return dict(started_s=start, ended_s=start+run, queue_s=wait, run_s=run)
        phases = dict(started_s=0, inventory=[lease(1, 1, 2)], admission=[lease(10, 7, 1)])
        rows = {"one": lease(12, 1, 4), "two": lease(13, 2, 4),
                "prior": dict(lease(1, 1, 100), origin={"path": "saved"})}
        work = checks.observed_work(phases, rows, 3, 4, 20)
        self.assertEqual(work["leases"], dict(jobs=4, unplaced=0, queue_s=11, run_s=11,
                         queue_wall_s=10, run_wall_s=8, overlap_s=1, occupied_s=17))
        self.assertEqual((work["elapsed_s"], work["handoff_s"], work["outside_leases_s"]), (20, 1, 3))
        self.assertEqual(work["unobserved"], [])
        # Withholding the admission receipt must surface a gap, not a
        # complete selector-only total. The overall elapsed time remains.
        lost = checks.observed_work(dict(phases, admission=[]), rows, 3, 4, 20)
        self.assertEqual(lost["unobserved"], ["admission"])
        self.assertEqual((lost["elapsed_s"], lost["leases"]["queue_s"]), (20, 4))
        refused = checks.lease_totals([dict(queue_s=8, run_s=0, started_s=None, ended_s=None)])
        self.assertEqual((refused["unplaced"], refused["queue_s"], refused["occupied_s"]), (1, 8, 0))

    def test_outer_checks_count_nested_work_without_a_selector_lease(self):
        log = self.root / "check.log"
        lease = dict(started_s=3, ended_s=5, queue_s=2, run_s=2)
        log.write_text("noise\nMERIDIAN_JOB " + json.dumps(lease) + "\nMERIDIAN_JOB truncated\n")
        nested = list(checks.nested_leases(log))
        work = checks.observed_work(dict(started_s=0, inventory=None, admission=None),
                                    {"diagnostic-build": dict(nested=nested), "missing": {}}, 0, 0, 8)
        self.assertEqual(work["unobserved"], ["missing"])
        totals = work["leases"]
        self.assertEqual((totals["jobs"], totals["queue_s"], totals["unplaced"]), (2, 2, 1))

    def test_read_the_live_selectors(self):
        self.assertEqual(self.choose("targeted", "A"), ["A"])
        self.assertEqual(self.choose("targeted", "cap:network"), ["A", "B"])
        # Admission orders selected guards. It never adds an unselected one.
        guarded = {**self.items, "Tools/test_generate_semantic_adapters.py": {"provider": "python"}}
        self.assertEqual(checks.select(checks.options(["targeted", "A"]), {}, guarded), ["A"])
        for args in (("targeted",), ("targeted", "CROSSING_A"), ("targeted", "A", "A"), ("targeted", "cap:absent"),
                     ("targeted", "MISSING"), ("targeted", "A", "cap:network")):
            with self.assertRaises(ValueError):
                self.choose(*args)

    def test_changed_selection_uses_live_capabilities_and_explicit_owners(self):
        keys = ("SCENARIOS SCALE DRILL_MANAGED SIGHT_SHOT RIDGE_ROLES WATCH_PRESSURE RIDGE_MANAGED "
                "SCENARIO_LIMITS SAVE_HOST RECORDED_PAIR CHAIN_HOST SITING ESTUARY TRAIL REACH LAYOUT "
                "NETWORK FUTURE_MOVE FUTURE_NET UNKNOWN").split()
        caps = dict(movement=["FUTURE_MOVE"], network=["FUTURE_NET"], combat=["WATCH_PRESSURE"],
                    interface=["LAYOUT"], memory=["SCENARIO_LIMITS"])
        items = checks.inventory({k: dict(execution="managed") for k in keys})
        for path, area, expected in (
                ("Crossing/Assets/Core/FormationSlots.cs", "formation", "FUTURE_MOVE FUTURE_NET SCALE DRILL_MANAGED SCENARIOS"),
                ("Assets/Client/RidgeSight.cs", "sight", "SIGHT_SHOT RIDGE_ROLES WATCH_PRESSURE FUTURE_NET LAYOUT"),
                ("Assets/Walkers/Resources/WalkerPose.hlsl", "walker", "Tools/test_lod.py Tools/test_watch_stops.py "
                 "Tools/KitTransfer/Blender/test_lod_stage.py Tools/Atlas/inspection/test_lod_views.py"),
                ("Assets/Valley/Resources/Valley/ValleyRiver.shader", "water", "Tools/test_watch.py SCALE"),
                ("Assets/Core/MatchState.cs", "codec", "SCENARIOS SCENARIO_LIMITS SAVE_HOST RECORDED_PAIR CHAIN_HOST NETWORK SCALE"),
                ("Assets/Client/RidgeAdmin.cs", "admin", "RIDGE_MANAGED REACH SCENARIOS FUTURE_NET"),
                (".agents/skills/crossing-simulation/SKILL.md", "guides", "skill-shell Tools/test_workflow.py"),
                ("Tests/SCENARIOS.md", "guides", "skill-shell Tools/test_workflow.py"),
                ("Tools/scenario_examples.sh", "examples", "scenario-examples Tools/test_checks.py Tools/scenario_examples.sh")):
            with self.subTest(path=path):
                plan = checks.affected.selection([path], caps, items)
                self.assertEqual(plan["area"], area)
                self.assertTrue(set(expected.split()) <= set(plan["checks"]))
                self.assertEqual(plan["checks"], [k for k in items if k in plan["checks"]])
                self.assertNotIn("UNKNOWN", plan["checks"])
                if area == "guides":
                    self.assertNotIn("spelling", plan["checks"])  # The launcher scans game sources.
                    self.assertNotIn("scenario-examples", plan["checks"])
                if area in ("walker", "water"):
                    self.assertIn("offscreen Watch", " ".join(plan["followup"]))
        with self.assertRaisesRegex(ValueError, "cap:network"):
            checks.affected.selection(["Assets/Core/FormationSlots.cs"], {}, items)
        del items["DRILL_MANAGED"]
        with self.assertRaisesRegex(ValueError, "DRILL_MANAGED"):
            checks.affected.selection(["Assets/Core/FormationSlots.cs"], caps, items)

    def test_mixed_changes_select_the_owner_union_and_keep_shared_checks_once(self):
        paths = ["Assets/Core/RidgeFormation.cs", "Assets/Valley/Resources/Valley/ValleyRiver.shader",
                 ".agents/skills/crossing-simulation/SKILL.md", "Tools/compile.py"]
        items = checks.inventory({k: dict(execution="managed") for k in
                                  ("SCENARIOS", "SCALE", "DRILL_MANAGED", "ROSTER_WIRE", "NETWORK", "UNRELATED")})
        caps = dict(movement=["SCALE", "DRILL_MANAGED"], network=["ROSTER_WIRE", "NETWORK"])
        leaves = [checks.affected.selection([path], caps, items) for path in paths]
        expected = {key for leaf in leaves for key in leaf["checks"]}
        for changed in (paths, paths[::-1]):
            plan = checks.affected.selection(changed, caps, items)
            self.assertEqual(plan["area"], "mixed")
            self.assertEqual(plan["checks"], [k for k in items if k in expected])
            self.assertEqual(plan["official"], ["SCALE", "NETWORK"])
            self.assertNotIn("UNRELATED", plan["checks"])
            self.assertEqual(plan["unclassified"], [])

    def test_changed_paths_refuse_invalid_inputs_and_modes(self):
        import checkout_checks

        opts = checks.options(["targeted", "B"])
        with self.assertRaisesRegex(ValueError, "trusted helper"):
            checks.dispatch(opts, dict(inventory=self.items, selected=self.choose("targeted", "B")))
        for changes in ([], ["/tmp/source"], ["../Assets/Core/MatchState.cs"], ["file", "Crossing/file"]):
            with self.assertRaises(ValueError):
                checks.affected.selection(changes, {}, self.items)
        with patch("sys.stderr"):
            for args in (["integration", "--changed", "x"], ["targeted", "A", "--changed", "x"],
                         ["targeted", "--audit-selection", "run"], ["full", "--changed", "x", "--audit-selection", "run"]):
                with self.assertRaises(SystemExit):
                    checks.options(args)
        self.addCleanup(os.umask, os.umask(0o077))
        run = Path(self.enterContext(tempfile.TemporaryDirectory())).resolve() / "run"
        checkout_args = ["checkout_checks", "affected", "--revision", "a" * 40, "--run-dir", str(run)]
        for paths, reason in (
                (("Crossing/Tests/NetworkChecks.cs", "Tests/NetworkChecks.cs"), "Duplicate changed path"),
                (("../Tests/NetworkChecks.cs",), "Unsafe path"),
                (("design/private.md",), "private review owner")):
            flags = [arg for path in paths for arg in ("--changed", path)]
            with self.subTest(paths=paths), patch.object(checks.isolation, "producer") as producer, \
                    patch.object(sys, "argv", checkout_args + flags), \
                    patch.object(checkout_checks, "checkout") as prepare:
                with self.assertRaisesRegex(ValueError, reason):
                    checks.main(["targeted", *flags])
                with self.assertRaisesRegex(ValueError, reason):
                    checkout_checks.main()
                producer.assert_not_called()
                prepare.assert_not_called()
                self.assertFalse(run.exists())

        # Root and Crossing copies are distinct; both entry points must
        # reach dispatch without rewriting the caller's path spellings.
        valid = ["README.md", "Crossing/README.md", "Crossing/Tools/affected.py"]
        flags = [arg for path in valid for arg in ("--changed", path)]
        with patch.object(checks.isolation, "producer", return_value=nullcontext({})), \
                patch.object(checks, "_dispatch", return_value=0) as dispatch:
            self.assertEqual(checks.main(["targeted", *flags]), 0)
            self.assertEqual(dispatch.call_args.args[0].changed, valid)
        with patch.object(sys, "argv", checkout_args + flags), \
                patch.object(checkout_checks, "checkout", side_effect=RuntimeError("checkout reached")) as prepare:
            with self.assertRaisesRegex(RuntimeError, "checkout reached"):
                checkout_checks.main()
            self.assertEqual(prepare.call_args.args[0].changed, valid)
        self.assertEqual(checks.affected.changed_paths(valid), [*valid[:2], "Tools/affected.py"])

    def test_match_against_full_and_detect_omitted_failures(self):
        inventory = {k: dict(provider="shell") for k in ("one.sh", "two.sh", "three.sh")}
        partial = self.root / "partial"
        plan = dict(inventory=inventory, capabilities={}, profile="targeted", build="inputs", timeout=12,
                    workspace="source", assembly="dll", selected=["one.sh"],
                    affected=dict(changed=["file"], area="fixture", checks=["one.sh"], followup=[]))
        def run(opts, spec, failures):
            def worker(job):
                code = int(job.name in failures)
                job.log.write_text("ValueError: same cause\n" if code else "ok")
                return [(job.name, code, job.log, dict(queue_s=1, run_s=2), None)]
            with patch.object(checks, "execute", worker), patch.object(checks.affected, "workspace_id", return_value="source"):
                return checks.dispatch(opts, spec)
        opts = checks.options(["targeted", "--jobs", "1", "--out", str(partial)])
        self.assertEqual(run(opts, plan, []), 0)
        self.assertFalse((partial / "dispatch.log").exists())
        prior = checks.affected.reference(partial, plan)
        full = dict(plan, profile="full", selected=list(inventory), baseline=prior)
        out = self.root / "full"
        opts = checks.options(["full", "--jobs", "1", "--audit-selection", str(partial), "--out", str(out)])
        self.assertEqual(run(opts, full, ["two.sh", "three.sh"]), 1)
        summary = checks.runner.read(out / "summary.json")
        self.assertEqual(summary["missedFailures"], ["two.sh", "three.sh"])
        self.assertEqual(summary["differentStatuses"], [])
        self.assertEqual(summary["firstFailure"], "two.sh")
        self.assertEqual(summary["causes"], {"ValueError: same cause": ["two.sh", "three.sh"]})
        self.assertEqual((summary["passed"], summary["failed"], summary["timed"]), (1, 2, 3))
        self.assertEqual((summary["queue_s"], summary["run_s"]), (3, 6))
        for key in ("build", "assembly", "timeout", "workspace", "inventory", "affected"):
            with self.subTest(key=key), self.assertRaises(ValueError):
                checks.affected.reference(partial, dict(plan, **{key: "changed"}))
        opts.out = self.root / "all-pass"
        self.assertEqual(run(opts, full, []), 0)
        opts.out = self.root / "changed"
        self.assertEqual(run(opts, full, ["one.sh"]), 1)
        self.assertEqual(checks.runner.read(opts.out / "summary.json")["differentStatuses"], ["one.sh"])
        (partial / "check-001.log").write_text("edited")
        with self.assertRaisesRegex(ValueError, "evidence"):
            checks.affected.reference(partial, plan)
        (partial / "results.json").write_text("{}")
        with self.assertRaisesRegex(ValueError, "mismatched"):
            checks.affected.reference(partial, plan)

    def test_disappeared_module_is_not_success(self):
        plan = self.root / "plan.json"
        plan.write_text(json.dumps(dict(inventory=self.items)))
        del self.items["Tools/test_fixture.py"]
        with self.assertRaisesRegex(ValueError, "disappeared"):
            self.choose("integration", "--expect", str(plan))

    def test_skill_shell_examples_are_never_executed(self):
        name = ".agents/skills/crossing-test/SKILL.md"
        doc = self.root/name
        doc.parent.mkdir(parents=True)
        doc.write_text("No examples\n")
        with self.assertRaisesRegex(ValueError, "No shell examples"):
            checks.guide_checks(self.root, {name})
        doc.write_text("```sh\nexit 42\n```\n")
        self.assertEqual(checks.guide_checks(self.root, {name}), 0)
        extra = "Crossing/Diagnostics/README.md"
        (self.root/extra).parent.mkdir(parents=True)
        (self.root/extra).write_text("```bash\nif :\n```\n")
        with self.assertRaisesRegex(ValueError, "Invalid shell"):
            checks.guide_checks(self.root, {name, extra})

    def test_guide_links_use_the_committed_inventory_and_case(self):
        name = ".agents/skills/crossing-test/SKILL.md"
        (self.root/name).parent.mkdir(parents=True)
        (self.root/name).write_text("# Check `one`\n```sh\nexit 13\n```\n")
        (self.root/"AGENTS.md").write_text("[Operators](.agents/skills/crossing-test/)\n")
        # An ignored file may exist locally and still be missing in a clean checkout.
        (self.root/"private.md").write_text("Private note\n")
        files = {name, "AGENTS.md", "README.md"}
        doc = self.root/"README.md"
        doc.write_text(f"[Run]({name}#check-one) [Policy](AGENTS.md)\n")
        self.assertEqual(checks.guide_checks(self.root, files), 0)
        for link, problem in ((name+"#obsolete","heading"), ("private.md","link"),
                              ("agents.md","link"), ("../file","link")):
            with self.subTest(link=link), self.assertRaisesRegex(ValueError, problem):
                doc.write_text(f"[Broken]({link})")
                checks.guide_checks(self.root, files)

    def test_root_and_player_guides_are_separate_selected_inputs(self):
        changed = ["README.md", "Crossing/README.md", "AGENTS.md", "Crossing/Server/README.md",
                   "Crossing/Assets/Valley/SOURCES.md", "Crossing/Diagnostics/README.md"]
        plan = checks.affected.selection(changed, {}, checks.inventory({}))
        self.assertEqual(plan["area"], "guides")
        self.assertEqual(len(set(plan["changed"])), len(changed))
        self.assertEqual(set(plan["checks"]), {"skill-shell", "Tools/test_workflow.py"})

    def test_same_module_name_in_isolated_directories(self):
        test = """import unittest
from helper import observed
class Cases(unittest.TestCase):
    def test_observation(self):
        self.assertEqual(observed, {})
"""
        project = self.root / "checkout/Crossing"
        paths = []
        for n in (1, 2):
            folder = project / "Tools" / str(n)
            folder.mkdir(parents=True)
            (folder / "helper.py").write_text(f"observed = {n}")
            module = folder / "test_observed.py"
            module.write_text(test.format(n))
            paths.append(module)
        track_fixture(project, *paths, *(p.with_name("helper.py") for p in paths))
        selected = [str(p.relative_to(project)) for p in paths]
        plan = dict(selected=selected, inventory={name: dict(provider="python") for name in selected})
        command = checks.runner.command
        with patch.object(checks, "PROJECT", project), patch.object(checks, "admission", return_value=nullcontext()), \
                patch.object(checks.runner, "command",
                             side_effect=lambda argv, **options: command(fixture_unit(project, argv[-1]), **options)):
            opts = checks.options(["integration", "--jobs", "1", "--out", str(self.root / "run")])
            self.assertEqual(checks.dispatch(opts, plan), 0)
        self.assertEqual(len(list((self.root / "run").glob("check-*.log"))), 2)

    def test_scenario_examples_guard_before_preparation_or_output(self):
        project = self.root / "source/Crossing"
        fixture = project / checks.affected.EXAMPLES
        fixture.parent.mkdir(parents=True)
        launcher = fixture.with_name("scenario.sh")
        launcher.write_text("exit 70\n")
        launcher.chmod(0o700)
        guide = project / "Tests/SCENARIOS.md"
        guide.parent.mkdir()
        guide.write_text("```sh\nexit 71\n```\n")
        out = self.root / "unused"
        opts = checks.options(["targeted", "scenario-examples", "--out", str(out)])
        with patch.object(checks, "PROJECT", project), patch.object(checks.scenario, "prepare") as prepare:
            for kind in ("missing", "linked"):
                if kind == "linked":
                    fixture.symlink_to(guide)
                with self.subTest(kind=kind), self.assertRaisesRegex(ValueError, "scenario input"):
                    checks._dispatch(opts)
            with self.assertRaisesRegex(ValueError, "outside the checkout"):
                checks.scenario_workflow(project / "output")
            prepare.assert_not_called()
            self.assertFalse(out.exists())

    def test_scenario_example_refusal_requires_typed_reason_and_failure_status(self):
        log = self.root / "missing-position.log"
        status = self.root / "missing-position-status.json"
        event = 'SCENARIO_REFUSAL {"schema":1,"code":"position-selection-mismatch"}\n'
        status.write_text('{"status":1}\n')
        for prose in ("Alternate diagnostic\n", "Localized output\n"):
            log.write_text(prose + event)
            checks.verify_example_refusal(self.root, "missing-position")
        for changed in ("Unknown, repeated or unmatched position\n", event + event,
                        event.replace("position-selection-mismatch", "issue-opening-mismatch"),
                        event.replace('"schema":1', '"schema":true'),
                        event.replace('"schema":1', '"schema":1,"schema":1')):
            with self.subTest(log=changed):
                log.write_text(changed)
                with self.assertRaisesRegex(ValueError, "scenario example refusal"):
                    checks.verify_example_refusal(self.root, "missing-position")
        log.write_text(event)
        for changed in (0, 2, True):
            with self.subTest(status=changed):
                status.write_text(json.dumps({"status": changed}))
                with self.assertRaisesRegex(ValueError, "scenario example refusal"):
                    checks.verify_example_refusal(self.root, "missing-position")

    # A command spy exercises the real ordered shell in a disposable project
    # without recursively dispatching another simulator from a Python check.
    # Actual outcomes belong to the scenario-examples selector.
    def test_scenario_examples_share_one_private_session_and_respect_job_limits(self):
        project = self.root / "source with spaces/Crossing"
        fixture = project / checks.affected.EXAMPLES
        fixture.parent.mkdir(parents=True)
        fixture.write_bytes((checks.PROJECT / checks.affected.EXAMPLES).read_bytes())
        guide = project / "Tests/SCENARIOS.md"
        guide.parent.mkdir()
        guide.write_text("```sh\nexit 72\n```\n```bash\nexit 73\n```\n")
        # This dispatch test substitutes both launchers. The normal examples
        # selector runs the real reader, command comparison and replay checks.
        position = fixture.with_name("python.sh")
        position.write_text(r'''#!/bin/bash
set -eu
[[ "$1" == -B ]]
if [[ "$2" == - ]]; then
  if [[ $# == 4 && -f "$3/$4-status.json" ]]; then
    PYTHONPATH="$CHECKS_TOOLS" exec "$TEST_PYTHON" "$@"
  fi
  cat >/dev/null
  if [[ "$3" == "$TMPDIR/examples" ]]; then
    printf '%064d' 1 > "$TMPDIR/examples/game.sha256"
    printf '%064d' 2 > "$TMPDIR/examples/produced-watch.sha256"
    printf '%064d' 3 > "$TMPDIR/examples/produced-solo.sha256"
  elif [[ "$3" == "$TMPDIR/examples/rally-opening.json" ]]; then
    printf '3\n'
  fi
  exit 0
fi
[[ "$2" == "$PWD/Tools/positions.py" ]]
if [[ "$4" != --import-issue ]]; then
  [[ "$3" == "$TMPDIR/examples/position.json" ]]
  if [[ "$4" == --find && "$5" == 'not in this index' ]]; then
    echo 'SCENARIO_REFUSAL {"schema":1,"code":"position-selection-mismatch"}'
    exit 1
  fi
  echo "$4" >> "$TMPDIR/routes"
  exit 0
fi
printf '%s\n' "${3##*/}" >> "$TMPDIR/position-trace"
case "${3##*/}" in
  PositionIssue) exit 0;;
  wrong-issue-steps) echo 'SCENARIO_REFUSAL {"schema":1,"code":"issue-opening-mismatch"}'; exit 1;;
  wrong-issue-command) echo 'SCENARIO_REFUSAL {"schema":1,"code":"issue-command-history-mismatch"}'; exit 1;;
  *) exit 2;;
esac
''')
        position.chmod(0o700)
        launcher = fixture.with_name("scenario.sh")
        launcher.write_text(r'''#!/bin/bash
set -eu
cases="$TMPDIR/examples"
[[ "$CROSSING_MAX_JOBS" == 1 && "$CROSSING_RECORD_DIR" == "$cases/evidence" ]]
[[ "$CROSSING_RECORD_SNAPSHOT" == 60 && "$CROSSING_RECORD_FINGERPRINT" == 15 ]]
printf '%s\n' "$*" >> "$TMPDIR/trace"
case "$1" in
  suite)
    if [[ "$2" == UNKNOWN_WALKTHROUGH_CASE ]]; then
      if [[ "$fault" == invalid-unrelated ]]; then echo 'Unknown scenario suite'; exit 1; fi
      echo 'SCENARIO_REFUSAL {"schema":1,"code":"unknown-suite"}'
      if [[ "$fault" == accepted-invalid ]]; then exit 0; fi
      exit 1
    fi
    [[ "$2" == WATCH_READBACK ]]
    if [[ "$fault" != missing-readback ]]; then
      echo 'Cosmetic Watch readback diagnostic'
      echo 'SCENARIO_OBSERVATION {"Schema":1,"CaseId":"WATCH_READBACK","Name":"case-complete","Facts":{"Owner":"WatchReadbackChecks.Run","Passed":true}}'
    fi;;
  fixture)
    [[ "$*" == "fixture checkout --output $cases" ]]
    cp "$BUNDLES/watch-clock/original.rcm" "$cases/game.rcm"
    cp "$BUNDLES/solo-admin/original.rcm" "$cases/solo.rcm"
    cp "$BUNDLES/watch-clock/original.json" "$cases/clock.json"
    cp "$BUNDLES/solo-admin/original.json" "$cases/admin.json"
    cp "$BUNDLES/watch-clock/wrong.json" "$cases/wrong.json";;
  --help) echo 'batch --out NEW_FOLDER';;
  verify)
    if [[ "$2" == "$cases/game.rcm" ]]; then
      if [[ "$CROSSING_MENU_REPLAY_SHA256" == "$(printf '%064d' 0)" ]]; then
        echo 'SCENARIO_REFUSAL {"schema":1,"code":"menu-recording-mismatch"}'
        exit 1
      fi
      [[ "$CROSSING_MENU_REPLAY_SHA256" == "$(printf '%064d' 1)" ]]
      cat "$cases/branches/history/output.log"
    elif [[ "$2" == "$cases/produced-watch.rcm" || "$2" == "$cases/produced-solo.rcm" ]]; then
      expected=2
      if [[ "$2" == "$cases/produced-solo.rcm" ]]; then expected=3; fi
      printf '%s %s\n' "${2##*/}" "$CROSSING_MENU_REPLAY_SHA256" >> "$TMPDIR/archive-trace"
      if [[ "$CROSSING_MENU_REPLAY_SHA256" != "$(printf '%064d' "$expected")" ]]; then
        echo 'SCENARIO_REFUSAL {"schema":1,"code":"menu-recording-mismatch"}'
        exit 1
      fi
    fi;;
  record) printf 'history' > "${!#}";;
  replay)
    if [[ "$*" == *"--field InvalidField" ]]; then
      echo 'Unsupported field'
      exit 2
    fi;;
  run)
    if [[ "${!#}" == "$cases/first" ]]; then
      mkdir -p "$cases/first/regressions/run-1"
      echo '{}' > "$cases/first/regressions/run-1/baseline.json"
      if [[ "$fault" == duplicate ]]; then mkdir "$cases/first/regressions/run-2"; fi
    elif [[ "${!#}" == "$cases/rally" ]]; then
      mkdir -p "$cases/rally/regressions/run-1"
      printf 'history' > "$cases/rally/regressions/run-1/history.rcm"
    fi;;
  batch)
    if [[ "${!#}" == branches ]]; then
      [[ "$PWD" == "$cases" && -s game.rcm && -s branches.json ]]
      mkdir -p branches/at-89 branches/history
      echo '{}' > branches/history/output.log
      echo '{}' > branches/at-89/output.log
    elif [[ "${!#}" == children ]]; then
      [[ "$PWD" == "$cases" && -s children.json && -s branches/at-89/output.log ]]
    elif [[ "$*" == *comparison.json* ]]; then
      [[ "$PWD" == "$cases" && -s comparison.json && -s game.rcm ]]
      if [[ "${!#}" == again ]]; then
        [[ -s batch/receipt.sha256 ]]
        if [[ "$fault" == compare-interrupt ]]; then exit 130; fi
      fi
      mkdir "${!#}"
      echo seal > "${!#}/receipt.sha256"
    elif [[ "${!#}" == roster-replays ]]; then
      [[ "$PWD" == "$cases" && -s roster-replays.json ]]
      if [[ "$fault" == roster-batch-failed ]]; then exit 1; fi
      for kind in active combined movement renewal; do
        [[ -s "$kind.rcm" ]]
        mkdir -p "roster-replays/$kind"
        if [[ "$fault" != roster-output-missing || "$kind" != combined ]]; then
          printf '{"kind":"%s"}\n' "$kind" > "roster-replays/$kind/output.log"
        fi
      done
    elif [[ "$*" == *"plan.json"* || "$2" == "--retry" ]]; then
      attempt=failed
      if [[ "$2" == "--retry" ]]; then
        if [[ "$4" == --first ]]; then attempt=retry; else attempt=retry-all; fi
      fi
      trap 'printf "%s %s\n" "$attempt" "$?" >> "$TMPDIR/batches"' EXIT
      if [[ "$fault" == "$attempt-success" ]]; then exit 0; fi
      if [[ "$fault" == interrupt ]]; then exit 130; fi
      mkdir -p "$cases/$attempt/wrong-tick"
      if [[ "$fault" != "$attempt-unsealed" ]]; then echo seal > "$cases/$attempt/receipt.sha256"; fi
      if [[ "$fault" != "$attempt-missing" ]]; then echo failure > "$cases/$attempt/wrong-tick/output.log"; fi
      exit 1
    fi;;
esac
''')
        launcher.chmod(0o700)
        with patch.object(checks, "PROJECT", project), patch.dict(os.environ, CROSSING_MAX_JOBS="1"):
            opts = checks.options(["targeted", "scenario-examples", "--jobs", "2"])
            _, command, resource = next(checks.deferred(opts, self.root, opts.selectors, {}))
        self.assertIsNone(resource)
        self.assertEqual(command, ["env", "CROSSING_MAX_JOBS=1", "/bin/bash", "-p", fixture])

        def run(fault):
            work = self.root / fault
            work.mkdir(mode=0o700, exist_ok=True)
            return checks.runner.command(command, timeout=10, cwd=project,
                                         stdout=subprocess.PIPE, stderr=subprocess.STDOUT,
                                         env=dict(os.environ, TMPDIR=str(work), fault=fault,
                                                  BUNDLES=str(checks.PROJECT / "Tests/Fixtures/Scenarios"),
                                                  CHECKS_TOOLS=str(Path(checks.__file__).parent),
                                                  TEST_PYTHON=sys.executable))

        for fault in ("good", "different-guide"):
            result = run(fault)
            self.assertEqual(result.returncode, 0, result.stdout)
            work = self.root / fault
            cases = work / "examples"
            calls = (work / "trace").read_text().splitlines()
            if fault == "good":
                completed_trace = calls
            self.assertEqual((work / "position-trace").read_text().splitlines(),
                             ["PositionIssue", "wrong-issue-steps", "wrong-issue-command"])
            self.assertEqual([line.split()[0] for line in calls], (
                "fixture list list suite suite rules rules local-settings local-settings record batch batch replay "
                "batch batch run record run replay run replay replay replay replay run regress batch batch batch "
                "--help record record record record "
                "batch record verify run replay verify verify verify verify verify verify").split())
            self.assertEqual((work / "archive-trace").read_text().splitlines(), [
                f"produced-{mode}.rcm {digest:064d}"
                for mode, digest in (("watch", 2), ("watch", 3), ("solo", 3), ("solo", 2))])
            self.assertIn(f"record --seed 68231 --starts 7 --ticks 300 --rules {cases}/control.txt "
                          f"--output {cases}/produced-watch.rcm", calls)
            self.assertIn(f"record --participants 2 --active-roster 256 --ticks 3 --crossfire 1 --output {cases}/active.rcm", calls)
            self.assertIn(f"record --participants 2 --combined-roster 258 --shares 129,129 --ticks 3 --crossfire 1 --output {cases}/combined.rcm", calls)
            self.assertIn("batch --no-build --plan roster-replays.json --out roster-replays", calls)
            self.assertEqual(json.loads((cases / "roster-replays.json").read_text()), [
                {"key": "active", "args": ["verify", "active.rcm", "--fresh-ai", "1"]},
                {"key": "combined", "args": ["verify", "combined.rcm", "--combined-roster", "258", "--shares", "129,129"]},
                {"key": "movement", "args": ["verify", "movement.rcm", "--movement-roster", "100"]},
                {"key": "renewal", "args": ["verify", "renewal.rcm", "--renewal-roster", "256", "--fresh-ai", "1"]},
            ])
            for kind in ("active", "combined", "movement", "renewal"):
                self.assertEqual(checks.runner.read(cases / f"roster-replays/{kind}/output.log"), {"kind": kind})
                self.assertFalse((cases / f"verify-{kind}.json").exists())
            self.assertNotIn(f"verify {cases}/renewal.rcm --renewal-roster 256 --fresh-ai 1", calls)
            self.assertEqual((work/"routes").read_text().splitlines(), ["--watch-plan", "--find", "checkout-stop"])
            self.assertEqual(cases.stat().st_mode & 0o777, 0o700)
            self.assertIn("--jobs 1", calls[14])
            self.assertEqual(calls[13], "batch --no-build --plan comparison.json --out batch")
            self.assertEqual(calls[14],
                             "batch --jobs 1 --no-build --plan comparison.json --compare batch/receipt.json --out again")
            self.assertEqual([line for line in calls if line.startswith("suite ")],
                             ["suite WATCH_READBACK", "suite UNKNOWN_WALKTHROUGH_CASE"])
            self.assertEqual(json.loads((cases / "comparison.json").read_text()), [
                {"key": "layout", "args": ["suite", "LAYOUT"]},
                {"key": "at-89", "args": ["replay", "game.rcm", "--at", "89"]},
            ])
            cause = f"replay {cases}/rally/regressions/run-1/history.rcm --why 3 --from 1 --at 1 --change first"
            self.assertEqual(calls[18:24], [
                f"replay {cases}/solo.rcm --case {cases}/rally.json",
                f"run {cases}/rally.json {cases}/solo.rcm --output {cases}/rally",
                f"{cause} --seat 0 --field RallyX",
                f"{cause} --seat 1 --field RallyX",
                f"{cause} --seat 0 --field RallyX --inputs 0",
                f"{cause} --seat 0 --field InvalidField",
            ])
            self.assertEqual(checks.runner.read(cases / "why-invalid-status.json"), {"status": 2})
            self.assertIn(f"--baseline {cases}/first/regressions/run-1/baseline.json", calls[24])
            self.assertEqual(calls[27], f"batch --retry {cases}/failed/receipt.json --first --out {cases}/retry")
            self.assertEqual(calls[28], f"batch --retry {cases}/failed/receipt.json --out {cases}/retry-all")
            self.assertEqual((work / "batches").read_text().splitlines(), ["failed 1", "retry 1", "retry-all 1"])
            rows = json.loads((cases / "branches.json").read_text())
            self.assertEqual([r["key"] for r in rows], ["history", "at-89", "west-window", "control", "fresh"])
            self.assertEqual([r["args"][-1] for r in rows[-2:]], ["recorded", "both"])
            self.assertEqual([r["args"][1] for r in json.loads((cases / "children.json").read_text())],
                             ["branches/control/history.rcm", "branches/fresh/history.rcm"])
            self.assertEqual(checks.runner.read(cases / "clock.json")["steps"][-1],
                             {"expect":{"view.Tick":{"delta":"$start","eq":2}}})
            self.assertEqual(checks.runner.read(cases / "admin.json")["steps"][-1]["expect"],
                             {"view.Tick":2, "view.Paused":True, "view.ConfigRevision":1, "view.Rule.fog":0})
            guide.write_text("Ordinary prose. No executable examples.\n")
        for fault in ("missing-readback", "accepted-invalid", "invalid-unrelated"):
            result = run(fault)
            self.assertNotEqual(result.returncode, 0, result.stdout)
            self.assertFalse((self.root / fault / "examples/produced-watch.rcm").exists())
        for fault in ("roster-batch-failed", "roster-output-missing"):
            result = run(fault)
            self.assertNotEqual(result.returncode, 0, result.stdout)
            cases = self.root / fault / "examples"
            self.assertFalse((cases / "verify-renewal.json").exists())
            self.assertFalse((cases / "staged.rcm").exists())
        interrupted = run("compare-interrupt")
        self.assertEqual(interrupted.returncode, 130, interrupted.stdout)
        stop = self.root / "compare-interrupt"
        self.assertTrue((stop / "examples/batch/receipt.sha256").is_file())
        self.assertFalse((stop / "examples/again").exists())
        self.assertFalse((stop / "examples/first").exists())
        halted_calls = (stop / "trace").read_bytes()
        self.assertEqual(run("compare-interrupt").returncode, 1)
        self.assertEqual((stop / "trace").read_bytes(), halted_calls)
        self.assertEqual(run("recreated").returncode, 0)
        self.assertTrue((self.root / "recreated/examples/again/receipt.sha256").is_file())
        for fault in ("good", "interrupt", "duplicate", "failed-success", "failed-unsealed", "failed-missing",
                      "retry-success", "retry-unsealed", "retry-missing",
                      "retry-all-success", "retry-all-unsealed", "retry-all-missing"):
            with self.subTest(fault=fault):
                work = self.root / fault
                cases = work / "examples"
                result = run(fault)
                self.assertEqual(result.returncode, 1, result.stdout)
                if fault == "good":
                    # The second use must stop at creation, before any new calls.
                    self.assertIn(b"mkdir:", result.stdout)
                    self.assertIn(os.fsencode(cases), result.stdout)
                    continue
                if fault == "duplicate":
                    self.assertTrue((cases / "first/regressions/run-2").is_dir())
                    self.assertNotIn("--baseline", (work / "trace").read_text())
                    self.assertFalse((work / "batches").exists())
                    continue
                expected = {"interrupt": ["failed 130"], "failed-success": ["failed 0"],
                            "retry-success": ["failed 1", "retry 0"],
                            "retry-all-success": ["failed 1", "retry 1", "retry-all 0"]}
                self.assertTrue((work / "batches").is_file(), result.stdout)
                self.assertEqual((work / "batches").read_text().splitlines(),
                                 expected.get(fault, ["failed 1", "retry 1", "retry-all 1"]))
                if fault not in expected:
                    for attempt in ("failed", "retry", "retry-all"):
                        batch = cases / attempt
                        self.assertEqual((batch / "receipt.sha256").is_file(), fault != attempt + "-unsealed")
                        self.assertEqual((batch / "wrong-tick/output.log").is_file(), fault != attempt + "-missing")
        self.assertEqual((self.root / "good/trace").read_text().splitlines(), completed_trace)

    def example_comparison(self, history, point, name, prior=None, *, variant=None,
                           layout_log="PASS optional Layout diagnostics\n",
                           recorded=()):
        from feature_evidence import LAYOUT_CASES

        path = self.root / name
        target = "Tests/bin/Checks.dll"
        source = dict(profile=dict(TargetPath=str(self.root / target)))
        assembly = "changed" if variant == "assembly" else "dll"
        data = dict(schema=checks.scenario.BATCH_SCHEMA, target=target, assembly=assembly,
                    source=checks.scenario.fingerprint(source), complete=True,
                    failures=0, jobs=2 if name == "batch" or variant == "jobs" else 1,
                    harness="harness", purpose="official" if variant == "purpose" else "local",
                    builds=int(variant == "built"))
        if prior is not None and variant != "prior":
            data["prior"] = prior
        rows = []
        for key, command in (("layout", ["suite", "LAYOUT"]), ("at-89", ["replay", str(history), "--at", "89"])):
            log = path / key / "output.log"
            log.parent.mkdir(parents=True, exist_ok=True)
            if key == "layout":
                if variant == "suite":
                    command[1] = "BOARD_LIBRARY"
            else:
                checks.runner.save(log, dict(point, Tick=90) if variant == "point" else point)
            row = dict(key=key, args=command, status=0, pass_lines=0, recorded=[], native=variant == "native",
                       inputs=checks.scenario.case_inputs(command))
            if key == "layout":
                families = list(enumerate(LAYOUT_CASES))
                if variant == "family-order":
                    families.reverse()
                jobs, tickets, metrics, assertions, logs = [], [], [], {}, []
                for i, case in families:
                    ticket = str(i + 1) * 64
                    jobs.append(dict(key=case, ticket=ticket, suite=command[1], timing=True))
                    observed, metric = layout_observation(case)
                    observation, fields = observed["Name"], observed["Facts"]
                    assertions[case] = checks.scenario.fingerprint([checks.scenario.fingerprint(
                        (case, [(observation, fields)]))])
                    if i == 0 and variant == "wrong-observation":
                        observed["CaseId"] = "LAYOUT.Substituted"
                    if i == 0 and variant == "invalid-fact":
                        observed["Facts"] = dict(Points=[[0, 0], *fields["Points"][1:]])
                    if i == 1 and variant == "invalid-caption":
                        observed["Facts"] = dict(fields, CaptionCount=39)
                    if i == 0 and variant == "typed-failure":
                        metric.update(Passed=False, Reason="case-failed")
                    result = "passed" if metric["Passed"] else "failed"
                    observation_line = "SCENARIO_OBSERVATION " + json.dumps(observed) + "\n"
                    if i == 0 and variant == "missing-observation":
                        observation_line = ""
                    text = (layout_log if i == 0 else "") + observation_line
                    text += ("SCENARIO_TIMING " + json.dumps(metric) + "\n"
                             f"FAMILY {case} {result} elapsed_us=1\nSTAGE verified {case} {ticket}\n")
                    part = log.parent / "parts" / case / "output.log"
                    part.parent.mkdir(parents=True, exist_ok=True)
                    part.write_text(text)
                    logs.append(text)
                    metrics.append(metric)
                    tickets.append(dict(ticket=ticket, status=0, log=checks.scenario.digest(part)))
                data["families"] = {"layout": jobs}
                log.write_text("".join(logs))
                row.update(pass_lines=2, tickets=tickets, caseMetrics=metrics, assertions=assertions)
                if variant == "count":
                    row["pass_lines"] += 1
                row["recorded"] = list(recorded)
                row["simulation"] = checks.scenario.simulation(log.parent, False, row["recorded"])
            elif variant == "omit":
                continue
            else:
                if variant == "replay-pass":
                    row["pass_lines"] = 1
                if variant == "replay-recorded":
                    row["recorded"] = ["RECORDED replay 0 verified, 0 staged"]
                row["outcome"] = checks.scenario.digest(log)
            row["log"] = checks.scenario.digest(log)
            rows.append(row)
        build = path / "build.json"
        checks.runner.save(build, dict(source=source, outputs={target:assembly}))
        receipt = path / "receipt.json"
        checks.runner.save(receipt, dict(data, build=checks.scenario.digest(build),
                           requested=len(rows), workload=checks.scenario.workload(rows), results=rows))
        stamp = checks.scenario.digest(receipt)
        (path / "receipt.sha256").write_text(stamp + "\n")
        return dict(path=str(receipt), sha256=stamp, mode="compare")

    def test_scenario_examples_require_same_ordered_comparison(self):
        history = self.root / "game.rcm"
        history.write_bytes(b"owned archive")
        point = dict(Tick=89, Applied=11, fingerprint="expected")
        prior = self.example_comparison(history, point, "batch")
        self.example_comparison(history, point, "again", prior)
        checks.verify_example_comparison(self.root, history, point)
        for variant in ("omit", "suite", "point", "assembly", "prior", "jobs", "purpose", "built", "native", "count",
                        "family-order",
                        "replay-pass", "replay-recorded"):
            self.example_comparison(history, point, "again", prior, variant=variant)
            reason = ("Changed case log or assertion evidence" if variant in ("count", "replay-pass", "replay-recorded")
                      else "example comparison")
            with self.subTest(variant=variant), self.assertRaisesRegex(ValueError, reason):
                checks.verify_example_comparison(self.root, history, point)
        self.example_comparison(history, point, "again", prior)
        history.write_bytes(b"changed archive")
        with self.assertRaisesRegex(ValueError, "example comparison"):
            checks.verify_example_comparison(self.root, history, point)
        history.write_bytes(b"owned archive")
        checks.verify_example_comparison(self.root, history, point)

    def test_scenario_examples_require_sealed_roster_replays(self):
        root = self.root
        path = root / "roster-replays"
        opening = root / "Tests/Fixtures/Scenarios/watch-renewal/original.rcm"
        opening.parent.mkdir(parents=True)
        opening.write_bytes(b"recorded renewal")
        self.enterContext(patch.object(checks, "PROJECT", root))
        target = "Tests/bin/Checks.dll"
        source = dict(profile=dict(TargetPath=str(root / target)))
        producer = dict(target=target, source=checks.scenario.fingerprint(source), assembly="dll", harness="runner")
        commands = {
            "active": ["--fresh-ai", "1"],
            "combined": ["--combined-roster", "258", "--shares", "129,129"],
            "movement": ["--movement-roster", "100"],
            "renewal": ["--renewal-roster", "256", "--fresh-ai", "1"],
        }

        def seal(fault=None):
            rows = []
            for name, mode, population in (("active", "fresh-ai", 256), ("combined", "combined-roster", 256),
                                            ("movement", None, 100), ("renewal", "renewal-fresh-ai", 256)):
                archive = root / f"{name}.rcm"
                archive.write_text(f"recorded {name}")
                reference_path = archive.with_suffix(".rcm.json")
                archive_digest = checks.scenario.digest(archive)
                reference = dict(sourceSha256=archive_digest, kind=name, active=population, seats=2,
                                 startTick=1, endTick=161 if name == "renewal" else 4)
                recorded = dict(Staged=True)
                if name == "renewal":
                    reference["openingFingerprint"] = "A" * 64
                    recorded["openingFingerprint"] = reference["openingFingerprint"]
                    recorded["openingSourceSha256"] = archive_digest
                checks.runner.save(reference_path, reference)
                checks.runner.save(root / f"{name}.json", recorded)
                result = dict(verification=mode, sourceSha256=archive_digest,
                              referenceSha256=checks.scenario.digest(reference_path)) if mode else reference
                if name == "renewal" and fault == "renewal":
                    checks.runner.save(root / "verify-renewal.json", result)
                    result = dict(result, verification="renewal")
                if name in {"active", "combined"}:
                    result.update(opening=258, active=population, seats=2, startTick=1, endTick=4)
                log = path / name / "output.log"
                log.parent.mkdir(parents=True, exist_ok=True)
                args = ["verify", str(archive), *commands[name]]
                if name == "active" and fault == "detached":
                    checks.runner.save(root / "verify-active.json", result)
                    result = dict(result, verification="combined-roster")
                if name == "combined" and fault == "args":
                    args[-1] = "130,128"
                checks.runner.save(log, result)
                if name == "renewal" and fault == "renewal-banner":
                    log.write_bytes(b"Unstructured diagnostic before JSON\n" + log.read_bytes())
                digest = checks.scenario.digest(log)
                rows.append(dict(key=name, args=args, inputs=checks.scenario.case_inputs(args), native=False,
                                 status=int(name == "active" and fault == "status"),
                                 pass_lines=0, recorded=[], log=digest, outcome=digest))
            if fault == "missing":
                rows.pop()
            if fault == "duplicate":
                rows[-1] = rows[0]
            if fault == "reordered":
                rows.reverse()
            if fault == "swapped-inputs":
                rows[0]["inputs"], rows[1]["inputs"] = rows[1]["inputs"], rows[0]["inputs"]
            if fault == "swapped-logs":
                left, right = (path / row["key"] / "output.log" for row in rows[:2])
                active, combined = left.read_bytes(), right.read_bytes()
                left.write_bytes(combined)
                right.write_bytes(active)
                for row, log in zip(rows[:2], (left, right)):
                    row["log"] = row["outcome"] = checks.scenario.digest(log)
            build = path / "build.json"
            receipt = path / "receipt.json"
            batch = dict(producer)
            build_source = source if fault != "source" else dict(source, changed=True)
            batch["source"] = checks.scenario.fingerprint(build_source)
            if fault == "target":
                batch["target"] = "Tests/bin/different/Checks.dll"
                build_source = dict(profile=dict(TargetPath=str(root / batch["target"])))
                batch["source"] = checks.scenario.fingerprint(build_source)
            if fault in ("assembly", "harness"):
                batch[fault] = "different"
            checks.runner.save(build, dict(source=build_source, outputs={batch["target"]: batch["assembly"]}))
            checks.runner.save(receipt, dict(batch, schema=checks.scenario.BATCH_SCHEMA, complete=True,
                purpose="official" if fault == "purpose" else "local", builds=int(fault == "built"),
                failures=int(fault == "status"), firstFailure="active" if fault == "status" else None,
                requested=len(rows), results=rows, workload=checks.scenario.workload(rows),
                build=checks.scenario.digest(build)))
            (path / "receipt.sha256").write_text(checks.scenario.digest(receipt))
            if fault == "unsealed":
                receipt.write_text(receipt.read_text() + "\n")
            if fault == "tampered-log":
                (path / "active/output.log").write_text("{}\n")
            if fault == "missing-log":
                (path / "movement/output.log").unlink()
            if fault == "changed-companion":
                (root / "active.rcm.json").write_text("{}\n")

        seal()
        checks.verify_example_roster_replays(root, producer)
        opening.write_bytes(b"another staged opening")
        with self.assertRaisesRegex(ValueError, "renewal opening"):
            checks.verify_example_roster_replays(root, producer)
        opening.write_bytes(b"recorded renewal")
        summary = root / "renewal.json"
        original = json.loads(summary.read_bytes())
        checks.runner.save(summary, dict(original, openingFingerprint="B" * 64))
        with self.assertRaisesRegex(ValueError, "renewal opening"):
            checks.verify_example_roster_replays(root, producer)
        del original["openingSourceSha256"]
        checks.runner.save(summary, original)
        with self.assertRaisesRegex(ValueError, "renewal opening"):
            checks.verify_example_roster_replays(root, producer)
        # The batch combines streams. Even a freshly sealed diagnostic prefix
        # must not turn a malformed response into a verified result.
        seal("renewal-banner")
        with self.assertRaises(json.JSONDecodeError):
            checks.verify_example_roster_replays(root, producer)
        for fault, reason in (
            ("missing", "example batch"), ("duplicate", "duplicate reference case"), ("reordered", "example batch"),
            ("args", "example batch"), ("status", "example batch"), ("purpose", "example batch"), ("built", "example batch"),
            ("source", "example batch"), ("assembly", "example batch"), ("harness", "example batch"),
            ("target", "incompatible batch receipt"), ("unsealed", "incompatible batch receipt"),
            ("swapped-inputs", "example inputs"), ("changed-companion", "example inputs"),
            ("missing-log", "Missing case evidence file"), ("tampered-log", "Changed case log"),
            ("swapped-logs", "roster replay"), ("detached", "roster replay"), ("renewal", "roster replay"),
        ):
            with self.subTest(fault=fault), self.assertRaisesRegex(ValueError, reason):
                seal(fault)
                checks.verify_example_roster_replays(root, producer)

    def test_scenario_examples_check_actual_layout_log(self):
        history = self.root / "game.rcm"
        history.write_bytes(b"owned archive")
        point = dict(Tick=89, Applied=11, fingerprint="expected")
        prior = self.example_comparison(history, point, "batch")
        for diagnostics in ("", "Completed Layout checks\n", "PASS rewritten diagnostics\n",
                            "Expected coordinates in render pixels\n"):
            self.example_comparison(history, point, "again", prior, layout_log=diagnostics)
            checks.verify_example_comparison(self.root, history, point)

        recorded = "RECORDED LAYOUT 0 verified, 0 staged"
        for parameters, reason in (
            (dict(variant="missing-observation"), "Missing, repeated or substituted observations"),
            (dict(variant="wrong-observation"), "Missing, repeated or substituted observations"),
            (dict(variant="invalid-fact"), "Invalid render pixel mapping observation"),
            (dict(variant="invalid-caption"), "Invalid CaptionCount observation"),
            (dict(variant="typed-failure"), "Changed case log or assertion evidence"),
            (dict(layout_log="FAIL actual layout checks\n"), "Failure marker"),
            (dict(layout_log=recorded + "\n"), "Changed case log or assertion evidence"),
            (dict(recorded=(recorded,)), "Changed case log or assertion evidence"),
        ):
            with self.subTest(parameters=parameters), self.assertRaisesRegex(ValueError, reason):
                # Freshly sealed output and unchanged PASS prose cannot replace a typed outcome.
                self.example_comparison(history, point, "again", prior, **parameters)
                checks.verify_example_comparison(self.root, history, point)

    def test_scenario_examples_require_the_sampled_view_and_sealed_failed_case(self):
        # Use both indexes returned by real schema admission. A matching
        # set of names alone cannot establish the same recording policy.
        rows = [dict(key="BOARD_LIBRARY", host=False, execution="managed", localFamilies=False,
                     recording="Managed", capabilities=["movement"])]
        checks.runner.save(self.root / "selectors.json", rows)
        (self.root / "selectors.txt").write_text("BOARD_LIBRARY\n")
        help_text = b"Tools/scenario.sh verify MATCH\nBOARD_LIBRARY\n"
        proof = json.dumps(dict(entries=1, suites=rows)).encode()
        with patch.object(checks.runner, "command", side_effect=[
                subprocess.CompletedProcess([], 0, proof), subprocess.CompletedProcess([], 0, help_text)]):
            checks.admit_examples(self.root, self.root / "Checks.dll")
        checks.runner.save(self.root / "selectors.json", [dict(rows[0], recording="ExplicitRecorder")])
        with self.assertRaisesRegex(ValueError, "admitted schema disagree"):
            checks.verify_example_catalogue(self.root)
        checks.runner.save(self.root / "selectors.json", rows)
        # Feed the same receipt reader the runner uses when authorizing a retry.
        # Even a freshly resealed wrong attempt must fail the workflow.
        root = self.root
        history = root / "game.rcm"
        history.write_text("game.rcm")
        checks.runner.save(root / "wrong.json", {"version":3, "tick":89, "steps":[{"expect":{"view.Tick":90}}]})
        outputs = {"seat": 0, "from": 87, "tick": 89, "inputs": 2, "views": "west", "final": "state"}
        window = dict(start=9, applied=11, outputs=outputs)
        point = dict(Tick=89, Applied=11, fingerprint="state", Ready=True,
                     observations=dict(Tick=89, Paused=False, Winner=-1,
                                       seats=[dict(seat=0, Stock=10, Rare=40), dict(seat=1, Stock=70, Rare=80)]),
                     cursor=dict(tick=89, applied=11, sourceSha256=checks.scenario.digest(history)))
        for name, result in (("west-window", window), ("at-89", point)):
            path = root / "branches" / name
            path.mkdir(parents=True)
            checks.runner.save(path / "output.log", result)
        sample = dict(window, allocations=dict(seeks=[{}]))
        checks.runner.save(root / "sampled.json", sample)
        args = ["run", str(root / "wrong.json"), str(history)]
        target = "Tests/bin/Checks.dll"
        source = dict(profile=dict(TargetPath=str(root / target)))
        error = ("Scenario failed. Scenario step 1, tick 89, seat 0: view.Tick expected eq 90, actual 89. "
                 "Stock=10 Rare=40 Paused=False Ready=True Winner=-1")
        mismatch = dict(Path="view.Tick", Operator="eq", Delta=None, Expected=90, Actual=89)
        facts = dict(Step=1, Tick=89, Seat=0, Stock=10, Rare=40, Paused=False, Ready=True, Winner=-1,
                     Mismatches=[mismatch])
        event = dict(Schema=1, Failure=facts)
        marker = "SCENARIO_ASSERTION_FAILURE "

        def seal(name, prior=None, status=2, *, reason=error, text=None, source=source, assembly="dll",
                 target=target, harness="harness", result=event):
            path = root / name
            log = path / "wrong-tick/output.log"
            log.parent.mkdir(parents=True, exist_ok=True)
            typed = "" if result is None else marker + json.dumps(result) + "\n"
            log.write_text((reason if text is None else text) + " \n" + typed + 'First failure bundle "owned scratch"\n')
            checks.runner.save(path / "build.json", dict(source=source, outputs={target:assembly}))
            rows = [dict(key="wrong-tick", args=args, status=status, error=reason, log=checks.scenario.digest(log),
                         inputs=checks.scenario.case_inputs(args), pass_lines=0, recorded=[])]
            receipt = path / "receipt.json"
            checks.runner.save(receipt, dict(schema=checks.scenario.BATCH_SCHEMA, target=target, assembly=assembly, harness=harness,
                prior=prior, build=checks.scenario.digest(path / "build.json"), source=checks.scenario.fingerprint(source),
                results=rows, complete=True, requested=1, failures=1, firstFailure="wrong-tick", purpose="local", builds=0,
                workload=checks.scenario.workload(rows)))
            digest = checks.scenario.digest(receipt)
            (path / "receipt.sha256").write_text(digest)
            return dict(path=str(receipt), mode="retry-first", sha256=digest)

        comparison = self.example_comparison(history, point, "batch")
        self.example_comparison(history, point, "again", comparison)
        producer = checks.verify_example_comparison(root, history, point)
        prior = seal("failed")
        seal("retry", prior, reason="Scenario failed. The assertion evaluated false.")
        seal("retry-all", dict(prior, mode="retry-all"), text="Assertion rejected as intended.")
        checks.verify_examples(root)
        checks.verify_example_wrong_tick(root, history, point, producer, retry_all=True)
        for altered in (dict(sample, outputs=dict(outputs, views="east")), dict(sample, applied=12), dict(sample, start=8)):
            checks.runner.save(root / "sampled.json", altered)
            with self.assertRaisesRegex(ValueError, "sampled view"):
                checks.verify_examples(root)
        checks.runner.save(root / "sampled.json", sample)
        replay = root / "branches/at-89/output.log"
        for delta in (dict(sourceSha256="1"*64), dict(tick=88), dict(applied=12)):
            checks.runner.save(replay, dict(point, cursor=dict(point["cursor"], **delta)))
            with self.assertRaisesRegex(ValueError, "recording cursor"):
                checks.verify_examples(root)
        checks.runner.save(replay, point)
        bad_facts = [dict(facts, **delta) for delta in
                     (dict(Tick=88), dict(Seat=1), dict(Seat=False), dict(Step=2), dict(Stock=11),
                      dict(Rare=41), dict(Paused=True), dict(Ready=False), dict(Winner=1))]
        bad_facts += [dict(facts, Mismatches=[dict(mismatch, **delta)]) for delta in
                      (dict(Path="view.Stock"), dict(Operator="lt"), dict(Delta="start"),
                       dict(Expected=91), dict(Actual=899), dict(Actual=88))]
        for fault in (dict(result=None), dict(reason="Scenario failed. Broken setup", result=None),
                      dict(result=dict(event, Schema=2)), dict(text=marker + json.dumps(event)),
                      dict(text="PASS unexpected success\n" + error),
                      dict(text="RECORDED wrong-tick 0 verified, 0 staged\n" + error),
                      *[dict(result=dict(event, Failure=bad)) for bad in bad_facts]):
            for name in ("failed", "retry", "retry-all"):
                with self.subTest(name=name, fault=fault), self.assertRaisesRegex(ValueError, "wrong-tick"):
                    prior = seal("failed", **(fault if name == "failed" else {}))
                    seal("retry", prior, **(fault if name == "retry" else {}))
                    seal("retry-all", dict(prior, mode="retry-all"), **(fault if name == "retry-all" else {}))
                    checks.verify_example_wrong_tick(root, history, point, producer, retry_all=True)
        other_target = "Tests/bin/other/Checks.dll"
        for fault, error_message in (
            (dict(source=dict(source, modified=True)), "wrong-tick"),
            (dict(assembly="changed"), "wrong-tick"),
            (dict(harness="changed"), "wrong-tick"),
            (dict(target=other_target, source=dict(profile=dict(TargetPath=str(root / other_target)))),
             "incompatible batch receipt"),
        ):
            for replace_all in (False, True):
                prior = seal("failed", **(fault if replace_all else {}))
                seal("retry", prior, **fault)
                seal("retry-all", dict(prior, mode="retry-all"), **(fault if replace_all else {}))
                with self.subTest(fault=fault, replace_all=replace_all), self.assertRaisesRegex(ValueError, error_message):
                    checks.verify_example_wrong_tick(root, history, point, producer, retry_all=True)
        prior = seal("failed")
        for parent, code in ((None, 2), (dict(prior, sha256="unknown"), 2), (prior, 124)):
            seal("retry", parent, code)
            with self.assertRaisesRegex(ValueError, "wrong-tick"):
                checks.verify_examples(root)
        seal("retry", prior)
        (root / "retry/receipt.sha256").write_text("broken")
        with self.assertRaisesRegex(ValueError, "batch receipt"):
            checks.verify_examples(root)
        seal("retry", prior)
        history.write_text("changed")
        with self.assertRaisesRegex(ValueError, "recording cursor"):
            checks.verify_examples(root)
        point["cursor"]["sourceSha256"] = checks.scenario.digest(history)
        checks.runner.save(replay, point)
        comparison = self.example_comparison(history, point, "batch")
        self.example_comparison(history, point, "again", comparison)
        with self.assertRaisesRegex(ValueError, "wrong-tick"):
            checks.verify_examples(root)

        # Rally causality and privacy are decided by the current typed output.
        solo = root / "solo.rcm"
        solo.write_bytes(b"Synthetic Solo test input")
        actors = dict(base=dict(id=3, kind="Base", seat=0),
                      worker=dict(id=5, kind="Worker", seat=0, x=1700))
        rally = dict(Tick=1, Applied=5, original=dict(Solo=True, Staged=False),
                     cursor=dict(tick=1, applied=5, last=5, pov=0, actors=actors,
                                 sourceSha256=checks.scenario.digest(solo)))
        expected = dict(actor=3, field="RallyX", at=1, change="first")
        effect = dict(Tick=1, Before=0, After=1700, Phase="Command",
                      PrecedingOrder=dict(Tick=1, Action="Rally"), ConfirmedCause="Rally")
        outputs = {
            "rally-opening": rally,
            "why-owner": dict(expected, seat=0, result=effect),
            "why-other-seat": dict(expected, seat=1, result=None),
            "why-before-rally": dict(expected, seat=0, result=None),
            "why-invalid-status": {"status": 2},
        }
        for name, data in outputs.items():
            checks.runner.save(root / (name + ".json"), data)
        invalid = root / "why-invalid.json"
        invalid.touch()
        for diagnostic in ("Choose a supported field.\n", "Unrecognized replay field.\n"):
            (root / "why-invalid.log").write_text(diagnostic)
            checks.verify_example_why(root)
        for name, altered, message in (
            ("rally-opening", dict(rally, cursor=dict(rally["cursor"], sourceSha256="0" * 64)),
             "Rally opening"),
            ("why-owner", dict(outputs["why-owner"], actor=4), "why-owner"),
            ("why-owner", dict(outputs["why-owner"], result=dict(effect, After=1701)), "why-owner"),
            ("why-owner", dict(outputs["why-owner"], result=dict(effect, Before=False)), "why-owner"),
            ("why-owner", dict(outputs["why-owner"], result=dict(effect, ConfirmedCause=None)), "why-owner"),
            ("why-other-seat", dict(outputs["why-other-seat"], result=effect), "why-other-seat"),
            ("why-before-rally", dict(outputs["why-before-rally"], result=effect), "why-before-rally"),
            ("why-invalid-status", {"status": 0}, "Invalid replay field"),
        ):
            with self.subTest(name=name, message=message):
                path = root / (name + ".json")
                checks.runner.save(path, altered)
                with self.assertRaisesRegex(ValueError, message):
                    checks.verify_example_why(root)
                checks.runner.save(path, outputs[name])
        (root / "why-owner.json").unlink()
        with self.assertRaises(FileNotFoundError):
            checks.verify_example_why(root)
        checks.runner.save(root / "why-owner.json", outputs["why-owner"])
        invalid.write_text("Unexpected result")
        with self.assertRaisesRegex(ValueError, "Invalid replay field"):
            checks.verify_example_why(root)

    def test_wait_reaches_preparation_and_only_owned_slots(self):
        # Keep deliberate dispatch failures out of the enclosing project's
        # lifecycle counters. Its real light lease still covers this module.
        project = self.root / "checkout/Crossing"
        tools = project / "Tools"
        tools.mkdir(parents=True)
        (tools / "test_route.py").write_text("# inert provider\n")
        (project / checks.affected.EXAMPLES).write_text("# inert workflow\n")
        launcher = tools / "scenario.sh"
        launcher.write_text("exit 70\n")
        launcher.chmod(0o700)
        for profile, args, normal, measure in (("full", [], 600, 1800),
                                               ("targeted", ["--wait", "0"], 0, 0),
                                               ("full", ["--wait", "2700.5"], 2700.5, 2700.5)):
            with self.subTest(profile=profile, args=args), \
                    patch.object(checks.isolation, "producer", return_value=nullcontext({})) as producer, \
                    patch.object(checks.isolation, "require_counter_access"), \
                    patch.object(checks.scenario, "release_source", side_effect=lambda purpose: nullcontext()), \
                    patch.object(checks.scenario, "prepare", side_effect=InterruptedError) as prepare:
                # The in-process mock is intentionally not a child process.
                argv = [profile, "--jobs", "1", "--timeout", "11", *args]
                if profile == "full":
                    argv.extend(["--purpose", "official"])
                with self.assertRaises(InterruptedError):
                    checks.main(argv)
                producer.assert_called_once_with("checks", checks.PROJECT)
                # A normal targeted checkout also supplies the verified source
                # projection. Never infer readiness from the working directory.
                seal = checks.PROJECT.parent / checks.workspace.SEAL
                if profile == "targeted" and seal.is_file():
                    prepare.assert_called_once_with(wait=normal, projection_inputs={
                        "source_seal": json.loads(seal.read_bytes())})
                else:
                    prepare.assert_called_once_with(wait=normal)
                opts = checks.options(argv)
                plan = dict(selected=["a.sh", "Tools/test_route.py", "scenario-examples", "scorecard"],
                            inventory={"a.sh": dict(provider="shell"), "Tools/test_route.py": dict(provider="python"),
                                       "scenario-examples": dict(provider="examples"), "scorecard": dict(provider="diagnostic")})
                def run(job):
                    self.assertEqual(job.timeout, 11)
                    with patch.object(checks.isolation, "slot") as slot:
                        checks.admission(job, self.root)
                        if job.name in ("a.sh", "Tools/test_route.py"):
                            slot.assert_called_once_with("light", normal, project=self.root)
                        elif job.name == "scorecard":
                            slot.assert_called_once_with("measure", measure)
                        else:
                            slot.assert_not_called()
                    if job.name == "diagnostic-build":
                        self.assertEqual(float(job.argv[job.argv.index("--wait") + 1]), normal)
                        diagnostic_fixture(job.log.parent)
                    job.log.touch()
                    return [(job.name, 0, job.log, {}, None)]
                opts.out = self.root / str(normal)
                with patch.object(checks, "PROJECT", project), patch.object(checks, "execute", run):
                    self.assertEqual(checks.dispatch(opts, plan), 0)

    def test_wait_refused_before_build(self):
        with patch("sys.stderr"), patch.object(checks.scenario, "prepare") as prepare:
            for value in ("-1", "86400.01", "inf", "nan", "x"):
                with self.subTest(value=value), self.assertRaises(SystemExit):
                    checks.main(["targeted", "A", "--wait", value])
            prepare.assert_not_called()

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

    def test_compiler_reserves_managed_work_without_exclusive_project_access(self):
        key = "Tools/test_compile.py"
        path = self.root / "private"
        plan = dict(selected=[key], inventory={key: dict(provider="python")})
        (job,) = checks.independent(plan)
        check = checks.Check(*job, self.root / "log", checks.PROJECT, 60, 30)
        with patch.object(checks.isolation, "slot") as slot:
            checks.admission(check, path)
            slot.assert_called_once_with("managed", 30, project=path)

    def test_functional_identity_ignores_private_paths_but_distinguishes_providers(self):
        # Queue comparisons need the workload, never the per-run output path.
        def run(index, name, resource):
            log = self.root / f"case-{index}.log"
            job = checks.Check(name, [sys.executable, "-B", "-c", "pass"], resource, log, self.root, 10, 0)
            receipt = {"resource": resource}
            with patch.object(checks.isolation, "measurement_sessions", return_value=[]), \
                    patch.object(checks, "admission", return_value=nullcontext(receipt)):
                self.assertEqual(checks.execute(job)[0][1], 0)
            return receipt.get("scenario")
        expected = checks.scenario.fingerprint(["check", "first"])
        self.assertEqual(run(1, "first", "light"), expected)
        self.assertEqual(run(2, "first", "light"), expected)
        self.assertNotEqual(run(3, "second", "managed"), expected)
        self.assertIsNone(run(4, "scorecard", "measure"))

    def test_shared_budget_and_reverse_completion(self):
        # Keep the native ceiling as well as the combined submission limit,
        # including serial reproduction and a provider tail after the batch.
        providers = [checks.Check(name, [], "light", self.root, self.root, 60, 0)
                     for name in ("first", "second", "last")]
        cases = list(enumerate("ABCD"))
        for limit in (1, 2, 3, 5):
            peaks = []
            def reverse(fn, pull, width):
                self.assertEqual(width, limit)
                self.assertIs(fn, checks.submit_job)
                count = 0
                running = []
                while True:
                    while len(running) < width and (job := pull()) is not None:
                        running.append((count, job))
                        count += 1
                    if not running:
                        return
                    native = sum(isinstance(job, str) for _, job in running)
                    self.assertLessEqual(native, 2)
                    peaks.append((native, len(running)-native))
                    index, job = running.pop()
                    if isinstance(job, checks.Check):
                        yield index, checks.ProviderCompletion(0, [(job.name, 0, job.log, {}, None)])
                    else:
                        yield index, checks.scenario.CaseCompletion(0, True, dict(status=0, native=True, key=job))
            with self.subTest(limit=limit), patch.object(checks.submissions, "width", return_value=limit), \
                    patch.object(checks.submissions, "completed", reverse):
                results = list(checks.mixed(limit, providers, cases, 2))
                self.assertCountEqual((key for key, _ in results), [key for key, _ in cases] + providers)
                self.assertEqual(peaks[0], (min(2, max(1, limit-1)), limit-min(2, max(1, limit-1))))

    def test_preflight_does_not_queue_behind_its_own_project_writer(self):
        # The compiler has its own managed lease beneath the source project.
        jobs = [checks.Check(name, [], resource, self.root, self.root, 60, 0) for name, resource in
                (("Tools/test_scale.py", "managed"), ("catalogue", "light"), ("diagnostic-build", None))]
        def overlap(fn, pull, width):
            self.assertEqual(width, 3)
            self.assertIs(pull(), jobs[0])
            self.assertIs(pull(), jobs[1])
            self.assertIsNone(pull())
            yield 1, checks.ProviderCompletion(0, [(jobs[1].name, 0, jobs[1].log, {}, None)])
            self.assertIsNone(pull())
            yield 0, checks.ProviderCompletion(0, [(jobs[0].name, 0, jobs[0].log, {}, None)])
            self.assertIs(pull(), jobs[2])
            yield 2, checks.ProviderCompletion(0, [(jobs[2].name, 0, jobs[2].log, {}, None)])
        with patch.object(checks.submissions, "width", return_value=3), \
                patch.object(checks.submissions, "completed", overlap):
            self.assertEqual([job for job, _ in checks.mixed(3, jobs, [], 0)], [jobs[1], jobs[0], jobs[2]])

    def test_official_mixed_failure_drains_started_work_only(self):
        # Include an unpartitioned check. A failure there or in a provider
        # must not feed additional gameplay to the dispatcher.
        provider = checks.Check("guard", [], "light", self.root, self.root, 60, 0)
        fragment = (*range(7), {"resource": "managed"})
        cases = [(0, "native"), (1, fragment)]
        def complete(fn, take, width):
            self.assertEqual((take(), take()), ("native", provider))
            status = int(source == 0)
            case = checks.scenario.CaseCompletion(status, True, dict(status=status, native=True, error="fault"))
            status = int(source == 1)
            first = [(0, case), (1, checks.ProviderCompletion(status, [(provider.name, status, None, {}, None)]))]
            yield first[source]
            self.assertIsNone(take())
            yield first[1-source]
        for source in (0, 1):
            with patch.object(checks.submissions, "width", return_value=2) as width, \
                    patch.object(checks.submissions, "completed", complete):
                results = list(checks.mixed(2, [provider], cases, 2, official=True))
                self.assertCountEqual([key for key, row in results], [0, provider])
                self.assertEqual(set(width.call_args.args[1:]), {"native", "managed", "light"})

    def test_missing_guard_result_blocks_admission(self):
        out = self.root / "missing"
        plan = dict(selected=["a.sh", "catalogue"],
                    inventory={"a.sh": dict(provider="shell"), "catalogue": dict(provider="control")})
        with patch.object(checks.submissions, "completed", return_value=[]) as run, \
                self.assertRaisesRegex(ValueError, "Admission failed: catalogue"):
            checks.dispatch(checks.options(["integration", "--out", str(out)]), plan)
        run.assert_called_once()
        self.assertEqual(checks.runner.read(out / "summary.json")["missing"], plan["selected"])

    def test_implicit_schema_admission_uses_one_frozen_catalogue_before_any_jobs(self):
        # Scoped suites can add state through partial Duel. Exercise the real
        # dispatch boundary with a tiny DLL stand-in and no SDK or native host.
        dll = self.root / "bin/Checks.dll"
        dll.parent.mkdir()
        for ext in (".dll", ".deps.json", ".runtimeconfig.json"):
            dll.with_suffix(ext).write_bytes(b"fixture")
        build = dict(outputs={str(p.relative_to(self.root)): checks.scenario.digest(p) for p in dll.parent.iterdir()},
                     source=dict(profile=dict(TargetPath=str(dll))))
        (self.root / "obj").mkdir()
        checks.atomic(self.root / "obj/scenario-build.json", build)
        active = []
        @contextmanager
        def slot(resource, wait):
            active.append((resource, wait))
            lease = dict(resource=resource, queue_s=72.4302, started_s=100)
            try:
                yield lease
            finally:
                lease.update(ended_s=100.3857, run_s=.3857)
                active.pop()
        policy = dict(key="A", host=False, execution="managed", recording="Managed", capabilities=["network"])
        payload = dict(entries=1, suites=[policy])
        for mode in ("drift", "no-proof", "valid", "native", "reused"):
            selected = ["B"] if mode == "native" else ["A", "B"]
            order = ["ROSTER_SCHEMA", *selected] if mode == "reused" else selected
            out = self.root / mode
            plan = dict(inventory={**self.items, "ROSTER_SCHEMA": dict(provider="managed")},
                        selected=order, assembly=checks.scenario.digest(dll), build=checks.build_id(build))
            if mode == "reused":
                plan["reuse"] = dict(matches={"ROSTER_SCHEMA": dict(status=0, decision="reused",
                                                                   evidence="prior", origin={"path": "prior"})})
            opts = checks.options(["targeted", *order, "--allow-native", "1", "--out", str(out)])
            def command(argv, **kwargs):
                self.assertEqual(active, [("managed", opts.wait)])
                self.assertNotEqual(argv[1], dll)
                self.assertEqual(argv[1].read_bytes(), dll.read_bytes())
                if mode in ("native", "reused"):
                    self.assertEqual(argv[2:], ["scenario", "list", "--json"])
                    data = [policy]
                else:
                    self.assertEqual(argv[2:], ["--admit-schema"])
                    data = [policy] if mode == "no-proof" else payload
                return subprocess.CompletedProcess(argv, int(mode == "drift"), json.dumps(data).encode(),
                                                   b"Match schema drift")
            def ready(*_):
                self.assertEqual(active, [])
                raise ValueError("ready")
            with self.subTest(mode=mode), patch("builtins.print"), \
                    patch.object(checks.scenario, "PROJECT", self.root), \
                    patch.object(checks.scenario, "TESTS", self.root), patch.object(checks.scenario.managed, "sdk"), \
                    patch.object(checks.scenario, "inputs", return_value=build["source"]) as inputs, \
                    patch.object(checks.isolation, "slot", side_effect=slot) as reservation, \
                    patch.object(checks.scenario, "harness"), patch.object(checks.scenario.projections, "check"), \
                    patch.object(checks.isolation, "require_counter_access"), \
                    patch.object(checks.isolation, "output_producer", return_value=nullcontext({})), \
                    patch.object(checks.runner, "command", side_effect=command) as launch, \
                    patch.object(checks.scenario, "cohort", side_effect=ready) as cohort:
                reason = {"drift": "prerequisite failed. Match schema drift", "no-proof": "Missing match schema"}
                with self.assertRaisesRegex(ValueError, reason.get(mode, "ready")):
                    checks.dispatch(opts, plan)
                reservation.assert_called_once_with("managed", opts.wait)
                inputs.assert_called_once()
                self.assertEqual(active, [])
                launch.assert_called_once()
                self.assertEqual(cohort.call_count, int(mode not in reason))
                summary = checks.runner.read(out / "summary.json")
                self.assertEqual(summary["missing"], selected)
                self.assertEqual((summary["requested"], summary["executed"]), (len(order), 0))
                self.assertEqual(summary["queue_s"], 0)
                leases = summary["timing"]["leases"]
                self.assertEqual((leases["jobs"], leases["queue_s"], leases["run_s"]), (1, 72.4302, .3857))
                self.assertIn(reason.get(mode, "ready"), summary["blocker"])
                self.assertFalse((out / "suites/receipt.json").exists())

    def test_guard_failure_withholds_regressions_and_success_preserves_order(self):
        # Full regression used to finish before even scanning stackalloc.
        # Keep the launcher coupled to the existing owners, not copies of
        # the rules. A fixture costs one local batch and no actual SDK or host.
        scale = "Tools/test_scale.py"
        # A stale generated-helper fingerprint once failed only after gameplay launched.
        adapters = "Tools/test_generate_semantic_adapters.py"
        guards = ["ROSTER_SCHEMA", "SCRATCH", "ACTOR_COLUMNS", "ROSTER_LIFETIME", "WATCH_READBACK",
                  "ACTIVE_SCALE", "SCENARIO_LIMITS"]
        suites = ["SCENARIOS", *guards, "B"]
        selected = ["SCENARIOS", "Tools/test_fixture.py", *guards, scale, adapters, "catalogue", "B"]
        build = dict(source={"fixture": "input"}, outputs={"Checks.dll": "dll"})
        inventory = {**self.items, **{k: dict(provider="managed") for k in ["SCENARIOS", *guards]},
                     scale: dict(provider="python"), adapters: dict(provider="python"),
                     "catalogue": dict(provider="control")}
        plan = dict(selected=selected, assembly="fixture", build=checks.build_id(build), inventory=inventory)
        real_execute = checks.execute
        project = self.root / "checkout/Crossing"
        provider_path = project / "Tools/test_fixture.py"
        provider_path.parent.mkdir(parents=True)
        provider_path.write_text("# inert provider\n")
        (project / scale).write_text("# inert scale fixture\n")
        (project / adapters).write_text("# inert adapter fixture\n")
        catalogue = project / "Rules/RidgeScale.json"
        catalogue.parent.mkdir()
        catalogue.write_text("{}")
        for bad in (*guards, scale, adapters, "catalogue", None):
            out = self.root / str(bad)
            folder = out / "suites"
            attempted = []
            opts = checks.options(["integration", "--jobs", "1", "--allow-native", "1", "--out", str(out),
                                   "--wait", "2700", "--timeout", "13"])
            def batch(argv, *, schedule, registry, accepted):
                self.assertIs(registry, checks.discovery.suites)
                self.assertIn("--no-build", argv)
                for option, value in (("--wait", 2700), ("--timeout", 13), ("--jobs", 1)):
                    self.assertEqual(float(argv[argv.index(option) + 1]), value)
                self.assertEqual(argv[-len(suites):], suites)
                folder.mkdir()
                checks.atomic(folder / "build.json", build)
                rows = [dict(key=k, args=["suite", k], inputs={}) for k in suites]
                status = dict(jobs=1, results=[], complete=False, assembly="fixture", builds=0,
                              workload=checks.scenario.workload(rows), build=checks.scenario.digest(folder / "build.json"))
                receipt = folder / "receipt.json"
                checks.scenario.execute(list(reversed(suites)), rows, status, receipt, None, checks.time.monotonic(),
                                        list(reversed(range(len(rows)))), native_cases=set(),
                                        schedule=schedule, accepted=accepted)
                checks.atomic(receipt, dict(status, complete=True, failures=0))
                (folder / "receipt.sha256").write_text(checks.scenario.digest(receipt) + "\n")
                return 0
            def submit(key):
                attempted.append(key)
                return suite_completion(folder, key, dict(queue_s=1, run_s=2), failed=key == bad)
            def provider(job, **options):
                if isinstance(job, checks.Suites):
                    return real_execute(job, **options)
                if job.name == scale:
                    with patch.object(checks.isolation, "slot") as slot:
                        checks.admission(job, job.log.parent)
                        slot.assert_called_once_with("managed", 2700, project=checks.PROJECT.parent)
                if job.name == adapters:
                    self.assertEqual(job.resource, "light")
                attempted.append(job.name)
                job.log.touch()
                return [(job.name, int(job.name == bad), job.log, dict(queue_s=1, run_s=2), None)]
            with self.subTest(bad=bad), patch.object(checks, "PROJECT", project), \
                    patch.object(checks, "execute", provider), patch("builtins.print"), \
                    patch.object(checks.scenario, "batch", side_effect=batch) as launched, \
                    patch.object(checks.scenario, "submit", submit):
                if bad:
                    with self.assertRaisesRegex(ValueError, "Admission failed"):
                        checks.dispatch(opts, plan)
                else:
                    self.assertEqual(checks.dispatch(opts, plan), 0)
                launched.assert_called_once()
                result = checks.runner.read(out / "results.json")
                summary = checks.runner.read(out / "summary.json")
                receipt = checks.runner.read(folder / "receipt.json")
                phase = {*guards, scale, adapters, "catalogue"}
                self.assertCountEqual(attempted[:len(phase)], phase)
                self.assertCountEqual(attempted, phase if bad else selected)
                self.assertEqual(list(result), [k for k in selected if k in attempted])
                self.assertEqual(summary["missing"], [k for k in selected if k not in attempted])
                self.assertEqual(summary["complete"], bad is None)
                self.assertEqual(receipt["complete"], bad is None)
                self.assertEqual(summary["firstFailure"], bad)
                self.assertEqual(summary["requested"], len(selected))
                self.assertEqual((summary["queue_s"], summary["run_s"]), (len(attempted), 2*len(attempted)))

    def test_partial_batch_accounts_for_accepted_cases_on_provider_and_setup_errors(self):
        # The scenario iterator persists each accepted row before pulling again.
        # Preserve the same rows in dispatch accounting without a reuse seal.
        for missing_worker in (False, True):
            out = self.root / str(missing_worker)
            folder = out / "suites"
            suites = ["MANAGED_CONTROL", "ROSTER_SCHEMA"]
            provider = "scorecard" if missing_worker else "late.sh"
            plan = dict(selected=[*suites, provider], assembly="fixture", build="source",
                        profile="targeted", workspace="verified", dependencies={"guard": {}},
                        inventory={**{k: dict(provider="managed") for k in suites},
                                   provider: dict(provider="diagnostic" if missing_worker else "shell")})
            opts = checks.options(["targeted", "--jobs", "1", "--out", str(out)])
            def batch(argv, *, schedule, registry, accepted):
                self.assertIs(registry, checks.discovery.suites)
                folder.mkdir()
                rows = [dict(key=k, args=["suite", k], inputs={}) for k in suites]
                state = dict(jobs=1, results=[], complete=False, workload=checks.scenario.workload(rows))
                checks.scenario.execute(suites, rows, state, folder / "receipt.json", None,
                                        checks.time.monotonic(), native_cases=set(), schedule=schedule, accepted=accepted)
                self.fail("A partial batch cannot finish")
            def submit(key):
                return suite_completion(folder, key, dict(queue_s=3, run_s=2))
            def command(*args, **kwargs):
                if missing_worker:
                    return subprocess.CompletedProcess([], 0)
                raise InterruptedError("interrupted fixture")
            error, reason = ((ValueError, "No unique diagnostic worker") if missing_worker else
                             (InterruptedError, "interrupted fixture"))
            with self.subTest(worker=missing_worker), patch.object(checks.scenario, "batch", batch), \
                    patch.object(checks.scenario, "submit", submit), patch("builtins.print"), \
                    patch.object(checks, "admission", return_value=nullcontext()), \
                    patch.object(checks.runner, "command", side_effect=command), self.assertRaisesRegex(error, reason):
                checks.dispatch(opts, plan)
            summary = checks.runner.read(out / "summary.json")
            expected = ["ROSTER_SCHEMA", "diagnostic-build"] if missing_worker else suites
            self.assertEqual(list(checks.runner.read(out / "results.json")), expected)
            self.assertEqual(summary["missing"], [k for k in plan["selected"] if k not in expected])
            self.assertEqual(summary["executed"], len(expected))
            self.assertEqual((summary["queue_s"], summary["run_s"]), (3, 2) if missing_worker else (6, 4))
            self.assertIn(reason, summary["blocker"])
            self.assertFalse(summary["complete"])
            self.assertFalse(checks.runner.read(folder / "receipt.json")["complete"])
            self.assertFalse((folder / "receipt.sha256").exists())
            with self.assertRaisesRegex(ValueError, "Incomplete"):
                checks.affected.prior_run(out)

    def test_partial_batch_withholds_a_case_whose_opening_evidence_changed(self):
        keys = ["SCALE", "SCALE_OPENING", "MANAGED_CONTROL"]
        plan = dict(selected=keys, assembly="fixture", build="fixture",
                    inventory={key: dict(provider="managed") for key in keys})
        for changed in (False, True):
            out = self.root / f"opening-{changed}"
            folder = out / "suites"

            def batch(argv, *, schedule, registry, accepted):
                folder.mkdir()
                rows = [suite_completion(folder, key, {}).row for key in keys]
                for row in rows:
                    row.pop("output")
                opener = rows[1]
                case = folder / opener["key"]
                history = case / "records/simulator/completed/opening.rcm"
                history.parent.mkdir(parents=True)
                history.write_text("committed history")
                log = case / "output.log"
                recorded = ["RECORDED SCALE_OPENING 1 verified, 0 staged"]
                log.write_text(log.read_text() + recorded[0] + "\n")
                opener.update(recorded=recorded, log=checks.scenario.digest(log),
                              simulation=checks.scenario.simulation(case, False, recorded))
                rows[0]["openings"] = dict(owner=opener["key"], log=opener["log"], controls="A" * 64)
                accepted(rows, {})
                if changed:
                    history.write_text("replaced history")
                raise InterruptedError("lost after joining the opening")

            opts = checks.options(["targeted", "--jobs", "1", "--out", str(out)])
            with self.subTest(changed=changed), patch.object(checks.scenario, "batch", side_effect=batch), \
                    patch("builtins.print"), self.assertRaises(InterruptedError) as failure:
                checks.dispatch(opts, plan)
            expected = ["MANAGED_CONTROL"] if changed else keys
            self.assertEqual(list(checks.runner.read(out / "results.json")), expected)
            if changed:
                self.assertIn("Changed opening prerequisite for SCALE: SCALE_OPENING", failure.exception.__notes__)

    def test_scorecard_requires_official_scope_before_dispatch(self):
        with patch.object(checks.isolation, "producer") as producer:
            with self.assertRaisesRegex(ValueError, "purpose official"):
                checks.main(["targeted", "scorecard"])
            producer.assert_not_called()

    def test_scorecard_refuses_active_sessions_before_measurement_admission(self):
        # A failed scorecard used to drain the queue for a session we preserve.
        # Mock only the process list, lease and child. Never benchmark in this test.
        worker = self.root / "worker"
        worker.touch()
        keys = ["scorecard", "compare"]
        plan = dict(selected=keys, inventory={k: dict(provider="diagnostic") for k in keys})
        with patch.object(checks.isolation.subprocess, "check_output") as survey, \
                patch.object(checks.isolation, "slot", return_value=nullcontext({})) as slot, \
                patch.object(checks.runner, "command", return_value=subprocess.CompletedProcess([], 0)) as run, \
                patch("builtins.print"):
            for app in ("EpicGamesLauncher", "EpicWebHelper"):
                out = self.root / app
                survey.return_value = f"/apps/{app}\n/apps/Unity\n/apps/{app}\n"
                opts = checks.options(["targeted", "--worker", str(worker), "--out", str(out)])
                with self.assertRaisesRegex(ValueError, "comparison was not run"):
                    checks.dispatch(opts, plan)
                row = checks.runner.read(out / "results.json")["scorecard"]
                self.assertEqual(row["status"], 1)
                self.assertTrue(row["cause"].endswith("blocked before admission by " + app))
                self.assertNotIn("queue_s", row)
                self.assertNotIn("run_s", row)
                self.assertEqual(checks.runner.read(out / "summary.json")["missing"], ["compare"])
                slot.assert_not_called()
                run.assert_not_called()

            survey.side_effect = subprocess.TimeoutExpired("/bin/ps", 5)
            unknown = checks.Check("scorecard", [], "measure", self.root / "no-survey.log", self.root, 10, 0)
            row = checks.execute(unknown)[0]
            self.assertEqual(row[1], 1)
            self.assertIn("session check unavailable", row[-1])
            slot.assert_not_called()
            run.assert_not_called()
            survey.reset_mock(side_effect=True)
            light = checks.Check("fixture", [], "light", self.root / "light.log", self.root, 10, 0)
            self.assertEqual(checks.execute(light)[0][1], 0)
            survey.assert_not_called()
            slot.assert_called_once_with("light", 0, project=self.root / "light")
            slot.reset_mock()
            survey.return_value = "/apps/Unity\n/apps/EpicWebHelperBackup\n"
            job = checks.Check("scorecard", [checks.BENCH], "measure", self.root / "ok.log", self.root, 10, 37)
            self.assertEqual(checks.execute(job)[0][1], 0)
            slot.assert_called_once_with("measure", 37)
            self.assertEqual(run.call_count, 2)

    def test_diagnostic_preflight_pins_all_runtime_outputs_through_measurement_admission(self):
        # Use private receipts, no compiler or measurement. A replacement can
        # leave the apphost unchanged or even regenerate the whole stamp.
        for fault in ("dll", "runtime", "restamped", "queued", "valid", "supplied"):
            out = (self.root / fault).resolve()
            worker = out / "preflight/Release/diagnostics/artifacts/bin/Diagnostics/release/Diagnostics"
            supplied = self.root / "supplied-worker"
            supplied.touch()
            args = ["--worker", str(supplied)] if fault == "supplied" else []
            opts = checks.options(["targeted", "--jobs", "1", "--out", str(out), *args])
            plan = dict(selected=["late.sh", "scorecard"],
                        inventory={"late.sh": dict(provider="shell"), "scorecard": dict(provider="diagnostic")})
            attempts = []
            def admission(job, _):
                if job.name == "scorecard" and fault == "queued":
                    worker.with_suffix(".deps.json").write_bytes(b"changed while queued")
                return nullcontext()
            def command(argv, **kwargs):
                if "preflight" in argv:
                    attempts.append("build")
                    diagnostic_fixture(out)
                elif argv[0] == checks.BENCH:
                    attempts.append("measure")
                    self.assertEqual(argv[argv.index("--worker")+1], supplied.resolve() if args else worker)
                else:
                    attempts.append("late")
                    if fault in ("dll", "runtime"):
                        ext = ".dll" if fault == "dll" else ".runtimeconfig.json"
                        worker.with_suffix(ext).write_bytes(b"changed")
                    if fault == "restamped":
                        diagnostic_fixture(out, b"changed")
                return subprocess.CompletedProcess(argv, 0)
            with self.subTest(fault=fault), patch.object(checks, "admission", admission), \
                    patch.object(checks.isolation, "measurement_sessions", return_value=[]), \
                    patch.object(checks.runner, "command", side_effect=command), patch("builtins.print"):
                if fault in ("valid", "supplied"):
                    self.assertEqual(checks.dispatch(opts, plan), 0)
                    self.assertEqual(attempts, ([] if args else ["build"]) + ["late", "measure"])
                else:
                    with self.assertRaisesRegex(ValueError, "Changed diagnostic"):
                        checks.dispatch(opts, plan)
                    self.assertEqual(attempts, ["build", "late"])

    def test_exact_suite_receipt(self):
        frozen = self.root / "build.json"
        build = dict(source=dict(profile="Release", files={"source.cs": "current"}), outputs={"Checks.dll": "fixture"})
        checks.atomic(frozen, build)
        batch = checks.Suites(["A", "B"], self.root, [], "fixture", checks.build_id(build), True)
        a, b = [dict(key=k, args=["suite", k], status=0) for k in batch.keys]
        receipt = dict(complete=True, assembly=batch.assembly, results=[a, b], failures=0,
                       builds=0, build=checks.scenario.digest(frozen))
        path = self.root / "receipt.json"
        settled = [a, b]

        def run_batch(argv, *, schedule, registry, accepted):
            accepted(settled, {})
            return int(any(row["status"] for row in settled))

        def seal(data):
            checks.atomic(path, data)
            (self.root / "receipt.sha256").write_text(checks.scenario.digest(path) + "\n")

        with patch.object(checks.scenario, "batch", side_effect=run_batch):
            seal(receipt)
            self.assertEqual([r[0] for r in checks.execute(batch)], batch.keys)
            for edit in (dict(complete=False), dict(assembly="changed"), dict(failures=1),
                         dict(results=[]), dict(results=[a]), dict(results=[a, a]),
                         dict(results=[b, a]), dict(results=[a, dict(b, args=["suite", "A"])])):
                seal({**receipt, **edit})
                with self.assertRaisesRegex(ValueError, "suite receipt"):
                    checks.execute(batch)
            seal(receipt)
            checks.atomic(path, dict(receipt, complete=False))
            with self.assertRaisesRegex(ValueError, "Changed diagnostic receipt"):
                checks.execute(batch)
            seal(dict(receipt, builds=1))
            with self.assertRaisesRegex(ValueError, "shared build"):
                checks.execute(batch)
            for source in (dict(build["source"], profile="Debug"), dict(build["source"], files={"source.cs": "changed"})):
                checks.atomic(frozen, dict(build, source=source))
                seal(dict(receipt, build=checks.scenario.digest(frozen)))
                with self.assertRaisesRegex(ValueError, "shared build"):
                    checks.execute(batch)
            checks.atomic(frozen, build)
            settled = [dict(a, status=1, error="known failure", log="first"), dict(b, log="second")]
            seal(dict(receipt, results=settled, failures=1))
            self.assertEqual([(row[0], row[1]) for row in checks.execute(batch)], [("A", 1), ("B", 0)])
            swapped = [dict(a, log="first"), dict(b, status=1, error="known failure", log="second")]
            for changed in (swapped, [dict(settled[0], error="another failure"), settled[1]]):
                seal(dict(receipt, results=changed, failures=1))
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
                    diagnostic_fixture(out)
                return [(job.name, int(job.name == failed), job.log, {}, None)]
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
                result = checks.ProviderCompletion(0, [(jobs[1].name, 0, jobs[1].log, {}, None)])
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
            self.assertFalse(checks.runner.read(out / "summary.json")["complete"])
            if fault != "swapped":
                self.assertEqual(list(checks.runner.read(out / "results.json")), ["b.sh"])

    def test_mixed_local_family_retry_keeps_verified_parts_without_sealing_the_parent(self):
        scenario = checks.scenario
        project = self.root / "project"
        dll = managed_fixture(project)
        for suffix in (".dll", ".deps.json", ".runtimeconfig.json"):
            path = dll.with_suffix(suffix)
            path.write_text(path.name)
        outputs = {str(path.relative_to(project)): scenario.digest(path) for path in dll.parent.iterdir()}
        source = dict(profile=dict(TargetPath=str(dll)))
        build = dict(source=source, outputs=outputs, builds=0)
        direct, family, provider = "MANAGED_CONTROL", "ACTION_QUERY", "sibling.sh"
        suites = [dict(key=key, host=False, execution="managed", recording="Managed", capabilities=["interface"],
                       localFamilies=key == family) for key in (direct, family)]
        jobs = [dict(key=f"{family}.{letter}", suite=family, resource="native", ticket=letter * 64,
                     openings=False) for letter in "ABC"]
        names = {row["key"]: row for row in suites}
        selected = [direct, family, provider]
        plan = dict(profile="targeted", selected=selected, assembly=outputs["bin/Checks.dll"],
                    build=checks.build_id(build), workspace="sealed", dependencies={"fixture": True},
                    inventory={key: dict(provider="shell" if key == provider else "managed") for key in selected})
        invoked = []
        fault = None

        def launch(dll, args, native, *rest, stdout, env, fragment, **kwargs):
            self.assertFalse(native)
            key = fragment["key"] if fragment else args[1]
            invoked.append(key)
            stdout.write(f"PASS actual {key} fixture\n".encode())
            if fault == "failed" and key == jobs[1]["key"]:
                stdout.write(b"FAILED actual branch\n")
                return 3
            if fragment:
                records = Path(env["CROSSING_RECORD_DIR"]) / "simulator/completed"
                records.mkdir(parents=True)
                (records / "history.rcm").write_bytes(key.encode())
                stdout.write((f"RECORDED {key} 1 verified, 0 staged\nFAMILY {key} passed elapsed_us=12\n"
                              f"STAGE verified {key} {fragment['ticket']}\n").encode())
            return 0

        def command(argv, **kwargs):
            if argv[-1] == "--admit-schema":
                return subprocess.CompletedProcess(argv, 0, json.dumps(dict(entries=1, suites=suites)).encode())
            kwargs["stdout"].write(b"PASS independent shell\n")
            return subprocess.CompletedProcess(argv, 0)

        def workers(run, take, width):
            self.assertEqual(width, 3)
            queued = [job for _ in range(width) if (job := take()) is not None]
            if run is scenario.submit:
                for index, item in enumerate(queued):
                    yield index, run(item)
                return
            self.assertIs(run, checks.submit_job)
            ordinary, first, independent = queued
            self.assertEqual((ordinary[1]["key"], first[-1]["key"], independent.name),
                             (direct, jobs[0]["key"], provider))
            yield 2, run(independent)
            if fault != "lost-ordinary":
                yield 0, run(ordinary)
            if fault == "before-family":
                raise RuntimeError("lost before any family result")
            result = run(first)
            yield 1, result
            if fault == "duplicate":
                yield 1, result
                return
            next_case = take()
            if fault.startswith("lost"):
                raise RuntimeError("lost mixed family worker")
            last_case = take()
            yield 3, run(next_case)
            self.assertIsNone(take())
            yield 4, run(last_case)

        with patch("builtins.print"), patch.object(checks, "PROJECT", project), patch.object(scenario, "PROJECT", project), \
                patch.object(scenario, "prepare", side_effect=lambda *_a, **_k: nullcontext((dll, dict(build)))), \
                patch.object(scenario, "inputs", return_value=source), patch.object(scenario, "harness", return_value={}), \
                patch.object(scenario.projections, "check", return_value=("rules",)), \
                patch.object(scenario, "discover_jobs", return_value=jobs), \
                patch.object(checks.affected, "workspace_id", return_value="sealed"), \
                patch.object(checks.isolation, "require_counter_access"), \
                patch.object(checks.isolation, "output_producer", return_value=nullcontext({})), \
                patch.object(checks.isolation, "producer", return_value=nullcontext({})), \
                patch.object(checks.isolation, "slot", return_value=nullcontext({})), \
                patch.object(checks, "admission", return_value=nullcontext()), \
                patch.object(checks.runner, "command", side_effect=command), patch.object(scenario, "invoke", launch), \
                patch.object(checks.submissions, "width", return_value=3), patch.object(checks.submissions, "completed", workers):
            for initial, expected in (("failed", ["B"]), ("lost", ["B", "C"]), ("lost-stale", ["A", "B", "C"]),
                                      ("lost-ordinary", ["B", "C"]), ("duplicate", None), ("before-family", None)):
                with self.subTest(initial=initial):
                    fault = initial
                    out = self.root / initial
                    opts = checks.options(["targeted", "--jobs", "3", "--out", str(out)])
                    if initial == "failed":
                        self.assertEqual(checks.dispatch(opts, plan), 1)
                    else:
                        with self.assertRaises(ValueError if initial == "duplicate" else RuntimeError):
                            checks.dispatch(opts, plan)
                    receipt = out / "suites/receipt.json"
                    if initial != "failed":
                        self.assertFalse(checks.runner.read(out / "summary.json")["complete"])
                        self.assertEqual(list(checks.runner.read(out / "results.json")),
                                         [provider] if initial == "lost-ordinary" else [direct, provider])
                        with self.assertRaisesRegex(ValueError, "Incomplete"):
                            checks.affected.prior_run(out)
                        self.assertFalse((receipt.parent / "receipt.sha256").exists())
                        self.assertEqual((receipt.parent / "retry.sha256").is_file(), expected is not None)
                    if initial == "lost-stale":
                        (receipt.parent / family / "parts" / jobs[0]["key"] /
                         "records/simulator/completed/history.rcm").write_bytes(b"different history")
                    fault = "retry"
                    invoked.clear()
                    retry = self.root / (initial + "-retry")
                    args = ["--out", str(retry), "--retry", str(receipt), "--no-build", "--jobs", "3"]
                    if initial == "lost-ordinary":
                        args.append("--first")
                    if expected is None:
                        with self.assertRaisesRegex(ValueError, "Incomplete"):
                            scenario.batch(args, registry=lambda _: (names, {}))
                        self.assertEqual(invoked, [])
                        continue
                    self.assertEqual(scenario.batch(args, registry=lambda _: (names, {})), 0)
                    self.assertEqual(invoked, [family + "." + let for let in expected])
                    _, rows = scenario.reference(retry / "receipt.json", "bin/Checks.dll")
                    self.assertEqual([row["key"] for row in rows], [family])
                    self.assertEqual(["reused" in row for row in rows[0]["tickets"]],
                                     [letter not in expected for letter in "ABC"])
                    if initial != "failed":
                        self.assertFalse(checks.runner.read(out / "summary.json")["complete"])

    def test_local_provider_slot_wait_expiry_continues_siblings_and_keeps_gates(self):
        isolation = checks.isolation
        queued = isolation.SlotWaitExpired("light", 600.003, "exclusive request ahead", wait=600.0, queued=True)
        expected = dict(resource="light", reason="exclusive request ahead", elapsed_s=600.003, wait_s=600.0)

        def slot_for(resource, wait, project=None):
            if project is not None and project.name in ("blocked", "check-001"):
                raise queued
            return nullcontext(dict(queue_s=0.1, run_s=0.2))

        def run_cmd(argv, *, stdout, **_):
            stdout.write(b"PASS sibling\n")
            return subprocess.CompletedProcess(argv, 0)

        # 1. Local non-admission provider expiry continues sibling providers and suite cases in mixed().
        blocked_job = checks.Check("blocked.sh", ["true"], "light", self.root / "blocked.log", self.root, 10, 600.0)
        sibling_job = checks.Check("sibling.sh", ["true"], "light", self.root / "sibling.log", self.root, 10, 600.0)
        suite_done = checks.scenario.CaseCompletion(0, False, dict(status=0, native=False))
        def run_mixed(fn, take, width):
            q, idx = [x for _ in range(width) if (x := take()) is not None], 0
            while q:
                yield idx, fn(q.pop(0))
                idx += 1
                while len(q) < width and (nxt := take()) is not None:
                    q.append(nxt)
        with patch.object(checks.isolation, "slot", side_effect=slot_for), \
                patch.object(checks.runner, "command", side_effect=run_cmd), \
                patch.object(checks.scenario, "submit", return_value=suite_done), \
                patch.object(checks.submissions, "width", return_value=2), \
                patch.object(checks.submissions, "completed", run_mixed):
            yielded = list(checks.mixed(2, [blocked_job, sibling_job], [(0, "suite")], 1))
        self.assertEqual([k for k, _ in yielded if isinstance(k, checks.Check)], [blocked_job, sibling_job])
        outcomes = {k.name if isinstance(k, checks.Check) else k: v for k, v in yielded}
        self.assertEqual(set(outcomes), {"blocked.sh", "sibling.sh", 0})
        self.assertEqual((outcomes["blocked.sh"][0][1], outcomes["sibling.sh"][0][1], outcomes[0].status), (1, 0, 0))
        self.assertEqual(outcomes["blocked.sh"][0][3], dict(queue_s=600.003, run_s=0, slotWaitExpired=expected))

        # 2. Admission provider expiry (including the new adapter guard) records typed failure and blocks late checks.
        project = self.root / "checkout/Crossing"
        adapters = "Tools/test_generate_semantic_adapters.py"
        (project / adapters).parent.mkdir(parents=True)
        (project / adapters).write_text("# adapter guard\n")
        (project / "Rules").mkdir()
        (project / "Rules/RidgeScale.json").write_text("{}")
        adm_out = self.root / "admission-blocked"
        adm_plan = dict(selected=[adapters, "catalogue", "late.sh"],
                        inventory={adapters: dict(provider="python"), "catalogue": dict(provider="control"),
                                   "late.sh": dict(provider="shell")})
        with patch.object(checks, "PROJECT", project), patch.object(checks.isolation, "slot", side_effect=slot_for), \
                patch.object(checks.runner, "command", side_effect=run_cmd), \
                patch.object(checks.submissions, "width", return_value=2), \
                patch.object(checks.submissions, "completed",
                             side_effect=lambda fn, jobs, w: [(i, fn(job)) for i, job in enumerate(jobs)]), \
                patch("builtins.print"):
            with self.assertRaisesRegex(ValueError, f"Admission failed: {adapters}"):
                checks.dispatch(checks.options(["targeted", "--jobs", "2", "--out", str(adm_out), "--wait", "600"]), adm_plan)
        adm_results = checks.runner.read(adm_out / "results.json")
        self.assertEqual(list(adm_results), [adapters, "catalogue"])
        self.assertEqual((adm_results[adapters]["status"], adm_results[adapters]["queue_s"],
                          adm_results[adapters]["run_s"], adm_results[adapters]["slotWaitExpired"]),
                         (1, 600.003, 0, expected))
        self.assertEqual(checks.runner.read(adm_out / "summary.json")["missing"], ["late.sh"])

        # 3. Official, measure, resource=None, mismatched/short/non-queued/started-slot, cancellation, unsafe,
        #    and malformed/unbound/resource-less ProviderCompletion controls all fail closed.
        for label, resource, purpose, error, after_admit in (
                ("official", "light", "official", queued, False),
                ("measure", "measure", "local",
                 isolation.SlotWaitExpired("measure", 600.003, "exclusive request ahead", wait=600.0, queued=True), False),
                ("self-scheduled", None, "local", queued, True),
                ("mismatched-res", "managed", "local", queued, False),
                ("elapsed-short", "light", "local",
                 isolation.SlotWaitExpired("light", 0.1, "exclusive request ahead", wait=600.0, queued=True), False),
                ("memory-pressure", "light", "local",
                 isolation.SlotWaitExpired("light", 600.003, "memory pressure", wait=600.0, queued=False), False),
                ("started-slot", "light", "local", queued, True),
                ("sigterm", "light", "local", SystemExit(143), False),
                ("sigint", "light", "local", KeyboardInterrupt(), False),
                ("unsafe", "light", "local", SystemExit("Unsafe isolation file"), False)):
            job = checks.Check(label, ["true"], resource, self.root / f"adverse-{label}.log", self.root, 10, 600.0, purpose=purpose)
            slot_kwargs = dict(return_value=nullcontext({})) if after_admit else dict(side_effect=error)
            cmd_kwargs = dict(side_effect=error) if after_admit else dict(return_value=subprocess.CompletedProcess(["true"], 0))
            with self.subTest(label=label), patch.object(checks.isolation, "measurement_sessions", return_value=[]), \
                    patch.object(checks.isolation, "slot", **slot_kwargs), \
                    patch.object(checks.runner, "command", **cmd_kwargs) as cmd:
                with self.assertRaises(type(error)):
                    checks.execute(job)
                if not after_admit:
                    cmd.assert_not_called()

        valid_timing = dict(queue_s=600.003, run_s=0, slotWaitExpired=expected)
        self.assertEqual(len(checks.provider_rows(
            checks.ProviderCompletion(1, [("a.sh", 1, blocked_job.log, valid_timing, "ERROR")]), "light")), 1)
        for resource, status, timing in (
                (None, 1, valid_timing),
                ("light", 0, valid_timing), ("light", 124, valid_timing),
                ("light", 1, dict(valid_timing, run_s=0.1)), ("light", 1, dict(valid_timing, run_s=False)),
                ("light", 1, dict(valid_timing, queue_s=0.0)), ("light", 1, dict(valid_timing, queue_s=True)),
                ("light", 1, {k: v for k, v in valid_timing.items() if k != "queue_s"}),
                ("light", 1, dict(valid_timing, python={"provider": "a"})),
                ("light", 1, dict(valid_timing, slotWaitExpired=dict(expected, elapsed_s=0.1))),
                ("light", 1, dict(valid_timing, slotWaitExpired=dict(expected, resource="native"))),
                ("light", 1, dict(valid_timing, slotWaitExpired=dict(expected, elapsed_s=True))),
                ("light", 1, dict(valid_timing, slotWaitExpired=dict(expected, wait_s=False)))):
            with self.subTest(resource=resource, status=status, timing=timing):
                with self.assertRaisesRegex(ValueError, "slot wait expiry"):
                    checks.provider_rows(
                        checks.ProviderCompletion(status, [("a.sh", status, blocked_job.log, timing, "ERROR")]),
                        resource)

    def test_mixed_dispatch_uses_owned_worker_completions(self):
        # Exercise generic worker publication with a synthetic managed suite.
        # The dispatch, scenario worker and ordered receipt are real.
        suite_key = "MANAGED_CONTROL"
        passed = b"PASS managed fixture completed\n"
        caught = b"ERROR deliberate refusal caught and verified by the suite\n"
        fatal = b"FAILED actual probe\n"
        project = self.root / "fixture"
        dll = managed_fixture(project)
        binaries = [dll.with_suffix(suffix) for suffix in (".dll", ".deps.json", ".runtimeconfig.json")]
        for path in binaries:
            path.write_text(path.name)
        source = dict(profile=dict(TargetPath=str(dll)))
        build = dict(source=source, builds=0,
                     outputs={str(p.relative_to(project)): checks.scenario.digest(p) for p in binaries})
        assembly = build["outputs"]["bin/Checks.dll"]
        suite_entry = dict(key=suite_key, host=False, execution="managed", recording="Managed", capabilities=["interface"])
        selected = ["first.sh", suite_key, "sibling.sh", "queued.sh"]
        plan = dict(selected=selected, assembly=assembly, build=checks.build_id(build),
                    inventory={key: dict(provider="managed" if key == suite_key else "shell") for key in selected})
        for fault, kept, error in (
                (None, selected, None),
                ("caught-refusal", selected, None),
                ("fatal-output", ["first.sh", "sibling.sh", "queued.sh"], checks.scenario.UnfinishedFamily),
                ("exit-after-pass", selected, None),
                ("forged-exit", [suite_key, "sibling.sh"], ValueError),
                ("forged-suite-exit", ["sibling.sh"], ValueError),
                ("forged-suite-native", ["sibling.sh"], ValueError),
                ("wrong-case", ["sibling.sh"], ValueError),
                ("no-assertion", ["sibling.sh"], ValueError),
                ("duplicate", [suite_key, "sibling.sh"], ValueError),
                ("missing", ["sibling.sh"], ValueError),
                ("lost", ["sibling.sh"], RuntimeError),
                ("foreign-log", [suite_key, "sibling.sh"], ValueError),
                ("changed-log", ["sibling.sh"], InterruptedError),
                ("changed-history", ["sibling.sh"], InterruptedError),
                ("changed-history-before-seal", ["first.sh", "sibling.sh", "queued.sh"], ValueError),
                ("drain", ["first.sh", suite_key, "sibling.sh"], ValueError)):
            out = self.root / str(fault)
            folder = out / "suites"
            case = folder / suite_key
            history = case / "records/simulator/completed/control.rcm"
            opts = checks.options(["targeted", "--jobs", "3", "--out", str(out),
                                   "--purpose", "official" if fault == "drain" else "local"])

            def command(argv, **kwargs):
                if argv[-1] == "--admit-schema":
                    self.assertNotEqual(argv[1], dll)
                    self.assertEqual(argv[1].read_bytes(), dll.read_bytes())
                    return subprocess.CompletedProcess(argv, 0, json.dumps(dict(entries=1, suites=[suite_entry])).encode())
                name = argv[-1].name
                rejected = fault in ("drain", "exit-after-pass", "forged-exit") and name == "first.sh"
                kwargs["stdout"].write(f"{'FAIL:' if rejected and fault == 'drain' else 'PASS'} {name}\n".encode())
                return subprocess.CompletedProcess(argv, int(rejected))

            def launch(assembly_path, args, native, *_args, stdout, **_kwargs):
                self.assertEqual(args, ["suite", suite_key])
                self.assertFalse(native)
                self.assertEqual(checks.scenario.digest(assembly_path), assembly)
                stdout.write(passed)
                if fault in ("caught-refusal", "fatal-output"):
                    stdout.write(caught)
                if fault == "fatal-output":
                    stdout.write(fatal)
                if fault in ("changed-history", "changed-history-before-seal"):
                    history.parent.mkdir(parents=True)
                    history.write_bytes(b"original history")
                    stdout.write(f"RECORDED {suite_key} 1 verified, 0 staged\n".encode())
                return 3 if fault == "forged-suite-exit" else 0

            def completions(run, take, width):
                self.assertIs(run, checks.submit_job)
                self.assertEqual(width, 3)
                suite, first, sibling = (take() for _ in range(3))
                self.assertEqual((suite[1]["key"], first.name, sibling.name), (suite_key, "first.sh", "sibling.sh"))
                if fault == "drain":
                    yield 1, run(first)
                    self.assertIsNone(take())
                yield 2, run(sibling)
                if fault == "missing":
                    return
                if fault == "lost":
                    raise RuntimeError("Submission 0 exited without a result")
                result = run(suite)
                if fault == "wrong-case":
                    result.row["key"] = "substituted"
                if fault == "no-assertion":
                    result.row["pass_lines"] += 1
                if fault == "forged-suite-exit":
                    result.row.update(status=0, simulation=checks.scenario.simulation(case, False, []))
                    result.row.pop("error")
                if fault == "forged-suite-native":
                    result = result._replace(native=True, row=dict(result.row, native=True))
                yield 0, result
                if fault == "duplicate":
                    yield 0, result
                if fault == "changed-log":
                    (folder / suite_key / "output.log").write_text("PASS substituted later\n")
                    raise InterruptedError(f"worker lost after {suite_key}")
                if fault == "changed-history":
                    history.write_bytes(b"changed history")
                    raise InterruptedError(f"worker lost after {suite_key}")
                if fault != "drain":
                    result = run(first)
                    row = result.rows[0]
                    if fault == "foreign-log":
                        row = (*row[:2], sibling.log, *row[3:])
                    if fault == "forged-exit":
                        row = (row[0], 0, *row[2:])
                    yield 1, checks.ProviderCompletion(result.status, [row])
                    queued = take()
                    self.assertEqual(queued.name, "queued.sh")
                    yield 3, run(queued)
                if fault == "changed-history-before-seal":
                    history.write_bytes(b"changed history")
                self.assertIsNone(take())

            with self.subTest(fault=fault), patch("builtins.print"), \
                    patch.object(checks, "PROJECT", project), patch.object(checks.scenario, "PROJECT", project), \
                    patch.object(checks.scenario, "prepare", side_effect=lambda *_a, **_kw: nullcontext((dll, dict(build)))), \
                    patch.object(checks.scenario, "inputs", return_value=source), \
                    patch.object(checks.scenario, "harness", return_value={}), \
                    patch.object(checks.scenario, "suite_policy", return_value=set()), \
                    patch.object(checks.scenario, "release_source", return_value=nullcontext("fixture")), \
                    patch.object(checks.scenario.projections, "check", return_value=("rules",)), \
                    patch.object(checks.isolation, "require_counter_access"), \
                    patch.object(checks.isolation, "output_producer", return_value=nullcontext({})), \
                    patch.object(checks, "admission", return_value=nullcontext()), \
                    patch.object(checks.runner, "command", side_effect=command), \
                    patch.object(checks.scenario, "invoke", side_effect=launch), \
                    patch.object(checks.submissions, "width", return_value=3), \
                    patch.object(checks.submissions, "completed", completions):
                if error:
                    with self.assertRaises(error) as failure:
                        checks.dispatch(opts, plan)
                    if fault == "foreign-log":
                        self.assertIn("Unexpected evidence path for first.sh", str(failure.exception))
                    if fault == "forged-exit":
                        self.assertIn("substituted provider exit status", str(failure.exception))
                    if fault == "forged-suite-exit":
                        self.assertIn("worker exit status", str(failure.exception))
                    if fault == "forged-suite-native":
                        self.assertIn("native", str(failure.exception))
                    if fault == "fatal-output":
                        self.assertEqual(failure.exception.rejected_direct, (suite_key,))
                        self.assertIn(f"{suite_key}: Failure marker in passing case output", str(failure.exception))
                    if fault == "changed-history-before-seal":
                        self.assertIn(f"Changed simulated histories for {suite_key}", str(failure.exception))
                        self.assertFalse(checks.runner.read(folder / "receipt.json")["complete"])
                    if fault in ("changed-log", "changed-history", "changed-history-before-seal"):
                        self.assertIn(f"Changed suite evidence for {suite_key}", failure.exception.__notes__[0])
                else:
                    self.assertEqual(checks.dispatch(opts, plan), int(fault == "exit-after-pass"))
                    _, rows = checks.scenario.reference(folder / "receipt.json", "bin/Checks.dll")
                    self.assertEqual((rows[0]["key"], rows[0]["pass_lines"]), (suite_key, 1))
                    self.assertEqual((folder / suite_key / "output.log").read_bytes(),
                                     passed + caught if fault == "caught-refusal" else passed)
            summary = checks.runner.read(out / "summary.json")
            self.assertEqual(summary["complete"], error is None)
            self.assertEqual(summary["missing"], [key for key in selected if key not in kept])
            results = checks.runner.read(out / "results.json")
            self.assertEqual(list(results), kept)
            if fault == "exit-after-pass":
                self.assertEqual(results["first.sh"]["status"], 1)
                self.assertEqual((out / "check-001.log").read_bytes(), b"PASS first.sh\n")
            self.assertEqual((folder / "receipt.sha256").exists(),
                             fault in (None, "caught-refusal", "exit-after-pass", "drain"))
            if fault == "caught-refusal":
                checks.affected.validate_suites(out, plan, summary, results)
                for edit in (dict(status=1), dict(evidence=results["sibling.sh"]["evidence"])):
                    changed = {**results, suite_key: dict(results[suite_key], **edit)}
                    with self.assertRaisesRegex(ValueError, "raw suite evidence"):
                        checks.affected.validate_suites(out, plan, summary, changed)
                inventory = {**plan["inventory"], suite_key: dict(provider="native")}
                with self.assertRaisesRegex(ValueError, "raw suite evidence"):
                    checks.affected.validate_suites(out, dict(plan, inventory=inventory), summary, results)

                # Keep all hashes and selector bindings consistent after adding
                # the fatal marker. Receipt consistency alone can't qualify it.
                receipt = folder / "receipt.json"
                sealed = checks.runner.read(receipt)
                log = folder / suite_key / "output.log"
                log.write_bytes(passed + caught + fatal)
                digest = checks.scenario.digest(log)
                sealed["results"][0]["log"] = results[suite_key]["log"] = digest
                checks.atomic(receipt, sealed)
                stamp = checks.scenario.digest(receipt)
                (folder / "receipt.sha256").write_text(stamp + "\n")
                with self.assertRaisesRegex(ValueError, f"Failure marker in passing case output for {suite_key}"):
                    checks.affected.validate_suites(out, plan, dict(summary, suiteReceipt=stamp), results)

    def test_unit_loads_the_named_file_beside_a_package_with_the_same_name(self):
        project = self.root / "checkout/Crossing"
        nested = project / "Tools/nested"
        nested.mkdir(parents=True)
        provider = nested / "test_leaf.py"
        (nested / "leaf_fixture.py").write_text("VALUE = 5\n")
        package = nested / provider.stem
        package.mkdir()
        (package / "__init__.py").write_text("print('wrong provider')\n")
        provider.write_text(
            "import unittest\nfrom leaf_fixture import VALUE\n"
            "class Case(unittest.TestCase):\n"
            "    def test_selected(self): self.assertEqual(VALUE, 5)\n"
            "print(__file__)\n")
        track_fixture(project, provider, nested / "leaf_fixture.py")
        command = fixture_unit(project, str(provider.relative_to(project)))
        good = subprocess.run(command, cwd=project, capture_output=True, text=True, timeout=15)
        self.assertEqual(good.returncode, 0, good.stderr)
        self.assertEqual(good.stdout, f"{provider}\n")
        # A custom path entry can point to a real Python dependency outside the
        # checkout. The check must reject it before executing that dependency.
        external = self.root / "external"
        external.mkdir()
        (external / "outside_fixture.py").write_text("print('outside code entered')\n")
        provider.write_text("import sys\n" + f"sys.path.insert(0, {str(external)!r})\n"
                            "import outside_fixture\n" + provider.read_text())
        refused = subprocess.run(command, cwd=project, capture_output=True, text=True, timeout=15)
        self.assertEqual(refused.returncode, 1, refused.stderr)
        self.assertIn("Import outside verified source and toolchain: outside_fixture", refused.stderr)
        self.assertEqual(refused.stdout, "")
        provider.unlink()
        missing = subprocess.run(command, cwd=project, capture_output=True, text=True, timeout=15)
        self.assertEqual(missing.returncode, 1, missing.stderr)
        self.assertIn("No module named 'test_leaf'", missing.stderr)
        self.assertEqual(missing.stdout, "")

    def test_dispatch_refuses_provider_changed_while_waiting_for_admission(self):
        project = self.root / "checkout/Crossing"
        key = "Tools/test_bound.py"
        provider = project / key
        provider.parent.mkdir(parents=True)
        provider.write_text("import unittest\nclass Case(unittest.TestCase):\n    def test_ready(self): pass\n")
        track_fixture(project, provider)
        expected = checks.workspace.sha(provider)
        plan = dict(selected=[key], inventory={key: dict(provider="python")})

        def admission(job, _):
            self.assertEqual(checks.workspace.sha(provider), expected)
            provider.write_text("print('ran while changed')\n" + provider.read_text())
            return nullcontext()

        out = self.root / "run"
        command = checks.runner.command
        with patch.object(checks, "PROJECT", project), patch.object(checks, "admission", admission), \
                patch.object(checks.runner, "command",
                             side_effect=lambda argv, **options: command(fixture_unit(project, argv[-1]), **options)):
            opts = checks.options(["integration", "--jobs", "1", "--out", str(out)])
            self.assertEqual(checks.dispatch(opts, plan), 1)
        log = (out / "check-001.log").read_text()
        self.assertIn("Changed selected check", log)
        self.assertNotIn("ran while changed", log)

    def test_unit_rejects_changed_selected_bytes_before_module_code(self):
        project = self.root / "checkout/Crossing"
        provider = project / "Tools/test_bound.py"
        provider.parent.mkdir(parents=True)
        good_source = (
            "import unittest\nclass Case(unittest.TestCase):\n"
            "    def test_selected(self): self.assertEqual(2 + 3, 5)\n")
        provider.write_text(good_source)
        expected = checks.workspace.sha(provider)
        track_fixture(project, provider)
        command = fixture_unit(project, provider)

        def run():
            return subprocess.run(command, cwd=project, env=dict(os.environ, **{checks.PROVIDER_SHA256: expected}),
                                  capture_output=True, text=True, timeout=15)

        self.assertEqual(run().returncode, 0)
        provider.write_text("print('ran changed bytes')\n" + good_source)
        refused = run()
        self.assertEqual(refused.returncode, 1, refused.stderr)
        self.assertIn("Changed selected check", refused.stderr)
        self.assertEqual(refused.stdout, "")
        provider.unlink()
        provider.write_text(good_source)
        self.assertEqual(run().returncode, 0)

    def test_unit_refuses_unowned_and_undeclared_provider_paths(self):
        project = self.root / "checkout/Crossing"
        local = project / "Tools/test_local.py"
        local.parent.mkdir(parents=True)
        other = self.root / "outside.py"
        source = "print('unexpected provider entered')\n"
        other.write_text(source)
        local.write_text(source)
        isolated = subprocess.run(fixture_unit(project, local), cwd=project, capture_output=True,
                                  text=True, timeout=15)
        self.assertEqual(isolated.returncode, 1, isolated)
        self.assertIn("requires a Git checkout or registered source seal", isolated.stderr)
        self.assertEqual(isolated.stdout, "")
        tracked = local.with_name("test_declared.py")
        tracked.touch()
        track_fixture(project, tracked)
        expected = checks.workspace.sha(other)
        for path in (other, local):
            with self.subTest(path=path):
                result = subprocess.run(fixture_unit(project, path), cwd=project, capture_output=True,
                                        text=True, timeout=15,
                                        env=dict(os.environ, **{checks.PROVIDER_SHA256: expected}))
                self.assertEqual(result.returncode, 1, result)
                self.assertEqual(result.stdout, "")

    def test_unit_refuses_early_exit_from_import_and_test_discovery(self):
        project = self.root / "checkout/Crossing"
        file = project / "Tools/test_exiting.py"
        file.parent.mkdir(parents=True)
        file.touch()
        track_fixture(project, file)
        for source in ("raise SystemExit(0)\n",
                       "def load_tests(*args): raise SystemExit(0)\n"):
            file.write_text(source)
            result = subprocess.run(fixture_unit(project, file), cwd=project, capture_output=True,
                                    text=True, timeout=15)
            self.assertEqual(result.returncode, 1, result)
            self.assertIn("Provider exited before completing tests", result.stderr)
            self.assertNotIn(checks.UNIT_COMPLETED, result.stderr)

    def test_dispatch_requires_completion_even_if_provider_exits_zero(self):
        project = self.root / "checkout/Crossing"
        key = "Tools/test_early_exit.py"
        file = project / key
        file.parent.mkdir(parents=True)
        file.write_text("import os\nos._exit(0)\n")
        track_fixture(project, file)
        plan = dict(selected=[key], inventory={key: dict(provider="python")})
        command = checks.runner.command
        out = self.root / "run"
        with patch.object(checks, "PROJECT", project), patch.object(checks, "admission", return_value=nullcontext()), \
                patch.object(checks.runner, "command",
                             side_effect=lambda argv, **options: command(fixture_unit(project, argv[-1]), **options)):
            opts = checks.options(["integration", "--jobs", "1", "--out", str(out)])
            self.assertEqual(checks.dispatch(opts, plan), 1)
        self.assertIn("did not report completed assertions", (out / "check-001.log").read_text())
        self.assertEqual(json.loads((out / "summary.json").read_text())["passed"], 0)

    def test_empty_skipped_failed_and_missing_providers(self):
        # The launcher can exit 1 before importing a provider. Prove which
        # fixture ran and why it failed, with the same working path on both sides.
        project = self.root / "checkout/Crossing"
        file = project / "Tools/test_external.py"
        file.parent.mkdir(parents=True)
        file.touch()
        track_fixture(project, file)
        test = ("import unittest\nclass T(unittest.TestCase):\n"
                "    def test_x(self):\n        print(__file__)\n        {}\n")

        def invoke(status, *, ran=False):
            result = subprocess.run(fixture_unit(project, file), cwd=project,
                                    capture_output=True, text=True, timeout=15)
            self.assertEqual(result.returncode, status, result.stderr)
            self.assertEqual(result.stdout, f"{file}\n" if ran else "", result.stderr)
            lines = result.stderr.splitlines()
            if status:
                self.assertNotIn(checks.UNIT_COMPLETED, result.stderr)
            if ran:
                self.assertIn("Ran 1 test in ", result.stderr)
            else:
                # Platform tools can emit diagnostics before the launcher verdict.
                # Require exactly one failure from this runner, at process exit.
                self.assertEqual([line for line in lines if line.startswith("Checks failed.")],
                                 lines[-1:], result.stderr)
                self.assertTrue(lines and lines[-1].startswith("Checks failed."), result.stderr)
                return lines[-1]
            return result.stderr.strip()

        def passing():
            file.write_text(test.format("self.assertEqual(2 + 3, 5)"))
            result = invoke(0, ran=True)
            self.assertIn("OK", result.splitlines())
            self.assertIn(checks.UNIT_COMPLETED + checks.workspace.sha(file), result)

        passing()
        file.unlink()
        self.assertEqual(invoke(1), f"Checks failed. ModuleNotFoundError No module named '{file.stem}'")
        file.write_text('import sys\nprint("fixture diagnostic", file=sys.stderr)\n')
        self.assertEqual(invoke(1), f"Checks failed. ValueError No tests in {file}")
        file.write_text("import not_a_real_test_requirement\n")
        self.assertEqual(invoke(1), "Checks failed. ModuleNotFoundError No module named 'not_a_real_test_requirement'")
        file.write_text(test.format("self.skipTest('provider skip sentinel')"))
        skipped = invoke(1, ran=True)
        self.assertIn("OK (skipped=1)", skipped.splitlines())
        self.assertIn("Checks failed. ValueError Mandatory assertions missing, skipped or expected to fail:", skipped)
        self.assertIn("provider skip sentinel", skipped)
        file.write_text(test.format("self.fail('provider sentinel')"))
        failed = invoke(1, ran=True).splitlines()
        self.assertIn("AssertionError: provider sentinel", failed)
        self.assertIn("FAILED (failures=1)", failed)
        passing()

    def test_real_loader_rejects_missing_duplicate_and_unexpected_case_outcomes(self):
        project = self.root / "checkout/Crossing"
        provider = project / "Tools/test_contract.py"
        provider.parent.mkdir(parents=True)
        source = (
            "import unittest\nclass Case(unittest.TestCase):\n"
            "    def test_one(self): self.assertTrue(True)\n"
            "    def test_two(self): self.assertTrue(True)\n")
        provider.write_text(source)
        track_fixture(project, provider)

        def run(more):
            provider.write_text(source + more)
            return subprocess.run(fixture_unit(project, provider), cwd=project, capture_output=True,
                                  text=True, timeout=15)

        good = run("")
        self.assertEqual(good.returncode, 0, good.stderr)
        for hook in ("[Case('test_one')]", "[Case('test_one'), Case('test_one')]"):
            with self.subTest(hook=hook):
                refused = run(f"def load_tests(*args): return unittest.TestSuite({hook})\n")
                self.assertEqual(refused.returncode, 1, refused.stderr)
                self.assertIn("Missing, duplicate or substituted tests", refused.stderr)
                self.assertNotIn(checks.UNIT_COMPLETED, refused.stderr)
        for verdict, action in (("unexpected-success", "self.assertEqual(1, 1)"),
                                ("expected-failure", "self.assertEqual(1, 2)")):
            with self.subTest(verdict=verdict):
                refused = run("    @unittest.expectedFailure\n"
                              f"    def test_three(self): {action}\n")
                self.assertEqual(refused.returncode, 1, refused.stderr)
                key = "Tools/test_contract.py"
                log = self.root / "outcome.log"
                log.write_text(refused.stderr)
                outcome = checks.unit_report(log, key, checks.workspace.sha(provider), None)
                self.assertIn(dict(id="test_contract.Case.test_three", status=verdict), outcome["results"])
                self.assertNotIn(checks.UNIT_COMPLETED, refused.stderr)


class Reuse(unittest.TestCase):
    def setUp(self):
        scratch = tempfile.TemporaryDirectory()
        self.addCleanup(scratch.cleanup)
        self.root = Path(scratch.name).resolve()

    def test_provider_only_preserves_gate_without_suite_admission(self):
        with patch.object(checks.scenario, "prepare") as prepare, \
                patch.object(checks.isolation, "producer", return_value=nullcontext({})) as producer, \
                patch.object(checks.scenario.projections, "check") as projected, \
                patch.object(checks.isolation, "require_counter_access") as counters, \
                patch.object(checks, "dispatch", return_value=0) as dispatch:
            self.assertEqual(0, checks.main(["targeted", "Tools/test_checks.py"]))
            producer.assert_called_once_with("checks", checks.PROJECT)
            projected.assert_called_once()
            self.assertEqual(dispatch.call_args.args[1]["builds"], 0)
            for args in (["Tools/test_unknown.py"], ["Tools/test_checks.py"] * 2, ["compare"],
                         ["BOARD_LIBRARY", "--out", str(self.root)]):
                with self.subTest(args=args), self.assertRaises(ValueError):
                    checks.main(["targeted", *args])
            counters.assert_not_called()
            counters.side_effect = SystemExit("full host counters")
            with self.assertRaisesRegex(SystemExit, "host counters"):
                checks.main(["targeted", "BOARD_LIBRARY"])
            prepare.assert_not_called()
        with patch("sys.stderr"):
            for profile in ("full", "integration", "quick"):
                with self.assertRaises(SystemExit):
                    checks.options([profile, "--reuse", str(self.root)])

    def test_same_seal_reuse_requires_evaluated_inputs_before_catalogue_or_receipts(self):
        # Environment properties can change MSBuild on the same seal. Keep
        # one evaluation and skip discovery only on an exact build hit.
        key = "BOARD_LIBRARY"
        dll = self.root / "Checks.dll"
        dll.write_bytes(b"fixture")
        identity = checks.scenario.digest(dll)
        build = dict(source=dict(profile={"DefineConstants": "initial"}), outputs={dll.name: identity}, builds=0)
        deps = {key: dict(kind="suite", inputs="verified")}
        opts = checks.options(["targeted", key, "--reuse", str(self.root), "--wait", "27"])
        previous = dict(workspace="seal", assembly=identity, build=checks.build_id(build),
                        inventory={key: dict(provider="managed")}, capabilities={}, dependencies=deps, timeout=opts.timeout)
        rows = {key: dict(status=0)}
        with patch.object(checks.affected, "prior_run", return_value=(previous, {}, rows, {})), \
                patch.object(checks.affected, "verified_source", return_value=("seal", {})), \
                patch.object(checks.affected, "dependencies", return_value=deps), \
                patch.object(checks.affected, "reuse") as reuse, \
                patch.object(checks.scenario.projections, "check") as gate, \
                patch.object(checks.scenario, "prepare", return_value=nullcontext((dll, build))) as prepare, \
                patch.object(checks.discovery, "suites", return_value=({key: dict(execution="managed")}, {})) as discover, \
                patch.object(checks, "dispatch", side_effect=lambda opts, plan: plan):
            self.assertEqual(checks._dispatch(opts)["inventoryScope"], "verified-build")
            prepare.assert_called_once_with(wait=27)
            gate.assert_called_once()
            discover.assert_not_called()
            reuse.assert_called_once()
            for change in (dict(source=dict(profile={"DefineConstants": "changed"})),
                           dict(outputs={dll.name: "different"}), dict(builds=1)):
                prepare.return_value = nullcontext((dll, dict(build, **change)))
                self.assertEqual(checks._dispatch(opts)["inventoryScope"], "all")
                discover.assert_called_once_with(dll)
                discover.reset_mock()
            reuse.reset_mock()
            prepare.side_effect = ValueError("Unexpected Release CheckForOverflowUnderflow")
            with self.assertRaisesRegex(ValueError, "CheckForOverflowUnderflow"):
                checks._dispatch(opts)
            discover.assert_not_called()
            reuse.assert_not_called()

        project = self.root / "Crossing"
        project.mkdir()
        (self.root / checks.workspace.SEAL).touch()
        managed = dict(provider="managed", recording="Managed", host=False)
        participant = "Tools/test_multiplayer.py"
        scoped_inventory = {key: managed, "ROSTER_SCHEMA": managed,
                            participant: dict(provider="python"), "HOSTED": dict(managed, host=True)}
        (project / "Tools").mkdir()
        (project / participant).write_text("participant provider")
        (self.root / checks.CHECKOUT_INVENTORY).write_text("participant registration")
        observed, admission = {"mesh": "input"}, {"reader": "input"}
        approval = "a"*64

        def prepare_scoped(*, wait, projection_inputs):
            projection_inputs.update(inputs=observed, admission=admission)
            return nullcontext((dll, build))

        with (
            patch.object(checks, "PROJECT", project),
            patch.object(checks.isolation, "require_counter_access"),
            patch.object(checks, "require_scope"),
            patch.object(checks.workspace, "lease", return_value=nullcontext({})),
            patch.object(checks.workspace_lifecycle, "check_seal"),
            patch.object(checks.scenario, "prepare", side_effect=prepare_scoped),
            patch.object(checks.discovery, "suites", return_value=({}, {})),
            patch.object(checks, "inventory", return_value=scoped_inventory),
            patch.object(checks, "checkout_python_contract",
                         return_value=({participant: ["test_multiplayer.Multiplayer.test_product"]}, {participant})),
            patch.object(checks.affected, "managed_inputs", return_value=observed) as observe,
            patch.object(checks.affected, "verified_managed_source", return_value=("scope", {}, approval)) as verify,
            patch.object(checks.affected, "verified_python_source", return_value="scope") as seal_python,
            patch.object(checks.affected, "verified_source", return_value=("full", {})) as full,
            patch.object(checks.affected, "dependencies", return_value=deps) as dependencies,
            patch.object(checks, "dispatch", side_effect=lambda opts, plan: plan),
        ):
            scoped = checks.options(["targeted", key])
            plan = checks._dispatch(scoped)
            self.assertEqual((plan["sourceScope"], plan["workspace"]), ("managed", "scope"))
            self.assertEqual(scoped.managed_source, (observed, admission, approval))
            observe.assert_called_once_with(plan, build, observed)
            verify.assert_called_once_with(observed, admission)
            dependencies.assert_called_once_with(plan, {}, build, managed=(approval, observed))
            full.assert_not_called()
            affected = checks.options(["targeted", "--changed", "Crossing/Tools/multiplayer.py"])
            plan = checks._dispatch(affected)
            self.assertEqual(plan["selected"], ["ROSTER_SCHEMA", participant])
            self.assertEqual(plan["scopedPython"], [participant])
            self.assertEqual(plan["workspace"], "scope")
            full.assert_not_called()
            seal_python.reset_mock()
            with patch.object(checks.scenario.projections, "check", side_effect=AssertionError("unused projection")):
                python_only = checks._dispatch(checks.options(["targeted", participant]))
            self.assertEqual((python_only["sourceScope"], python_only["scopedPython"]), ("python", [participant]))
            self.assertEqual(python_only["workspace"], "scope")
            seal_python.assert_called_once()
            full.assert_not_called()
            mixed = checks._dispatch(checks.options(["targeted", key, "HOSTED"]))
            self.assertEqual(mixed["workspace"], "full")
            self.assertNotIn("sourceScope", mixed)
            full.assert_called_once()

        seal = self.root / checks.workspace.SEAL
        seal.write_text("owned checkout")
        stamp = checks.workspace.sha(seal)
        expected, out = self.root / "plan.json", self.root / "checks"
        request = dict(invocation=str(out), workspace=stamp, inventory={key: managed})
        checks.atomic(expected, request)
        args = ["targeted", key, "--expect", str(expected), "--out", str(out)]

        def replace_seal(**_):
            seal.write_text("a different checkout")
            return nullcontext((dll, build))

        with (
            patch.object(checks, "PROJECT", project),
            patch.object(checks.isolation, "require_counter_access"),
            patch.object(checks, "require_scope"),
            patch.object(checks.scenario, "prepare", return_value=nullcontext((dll, build))) as prepare_checkout,
            patch.object(checks.discovery, "suites", return_value=({}, {})),
            patch.object(checks, "inventory", return_value={key: managed}),
            patch.object(checks.affected, "workspace_id", return_value=stamp) as check_full,
            patch.object(checks, "dispatch", side_effect=lambda opts, plan: plan) as run_checkout,
        ):
            accepted = checks._dispatch(checks.options(args))
            self.assertEqual((accepted["workspace"], accepted["invocation"]), (stamp, str(out)))
            self.assertNotIn("sourceScope", accepted)
            check_full.assert_called_once()
            run_checkout.reset_mock()
            prepare_checkout.side_effect = replace_seal
            with self.assertRaisesRegex(ValueError, "Changed checkout invocation or source"):
                checks._dispatch(checks.options(args))
            run_checkout.assert_not_called()
            prepare_checkout.reset_mock()
            with self.assertRaisesRegex(ValueError, "Changed checkout invocation or source"):
                checks._dispatch(checks.options(args))
            prepare_checkout.assert_not_called()

    def test_changed_dependencies_are_scoped_by_consumer(self):
        managed = "SCENARIOS"
        render = "Tools/test_valley_variants.py"
        verifier = checks.affected.VERIFIER
        shader = "Crossing/Assets/Valley/Resources/Valley/ValleySurface.shader"
        config = "Crossing/ProjectSettings/ProjectVersion.txt"
        source = "Assets/Core/Duel.cs"
        inventory = {managed: dict(provider="managed", recording="ExplicitRecorder", host=False),
                     render: dict(provider="python"), "skill-shell": dict(provider="control"),
                     "scorecard": dict(provider="diagnostic"), "NETWORK": dict(provider="native"),
                     "CONTENTION_1": dict(provider="managed", recording="Managed", host=False)}
        plan = dict(inventory=inventory, selected=list(inventory), timeout=30)
        def keys(change=None, flag="initial", compiler="sdk", runtime="original", admission=None):
            files = dict.fromkeys((shader, config, "Crossing/" + render, "Crossing/" + source, "README.md", verifier,
                                   "Crossing/Tools/scenario.py", "Crossing/Native/Plugin.c"), "source")
            if change:
                files[change] = "changed"
            profile = dict(TargetPath=str(checks.PROJECT / "Tests/bin/Checks.dll"), NETCoreSdkVersion=compiler)
            build = dict(source=dict(profile=profile, files={source: files["Crossing/" + source]}),
                         outputs={"Tests/bin/Checks.dll": "same", "Tests/bin/Checks.runtimeconfig.json": runtime})
            with patch.object(checks.scenario, "harness", return_value={}), \
                    patch.object(checks.affected, "environment", return_value=flag), \
                    patch.object(checks.scenario.managed.toolchain, "resolve", return_value={"versions": {}}):
                selected = plan if admission is None else dict(plan, selected=[managed])
                return checks.affected.dependencies(
                    selected, dict(files=files, executables=[], privateSources="a"*64), build, managed=admission)
        previous = keys()
        self.assertEqual(set(previous), {managed, render, "skill-shell"})
        self.assertEqual(previous, keys())
        changed_runtime = keys(runtime="changed")
        self.assertNotEqual(previous[managed]["inputs"], changed_runtime[managed]["inputs"])
        self.assertEqual(previous[render], changed_runtime[render])
        docs = keys("README.md")
        self.assertNotEqual(previous["skill-shell"], docs["skill-shell"])
        self.assertEqual(previous[managed], docs[managed])
        self.assertEqual(previous[render], docs[render])
        self.assertNotEqual(previous[render], keys(shader)[render])
        self.assertEqual(previous[managed], keys(shader)[managed])
        for updated in (keys("Crossing/" + source), keys(config), keys("Crossing/Native/Plugin.c"),
                        keys("Crossing/Tools/scenario.py"), keys(flag="runtime"), keys(compiler="new")):
            self.assertNotEqual(previous[managed]["inputs"], updated[managed]["inputs"])
        self.assertEqual(previous[managed]["inputs"], keys(verifier)[managed]["inputs"])
        self.assertNotEqual(previous[managed]["verifier"], keys(verifier)[managed]["verifier"])
        physical = {"Crossing/Assets/Valley/Patrol.asset": "mesh"}
        scoped = ("b"*64, physical)
        self.assertEqual(keys(admission=scoped), keys(shader, admission=scoped))
        self.assertNotEqual(keys(admission=scoped), keys(admission=("c"*64, physical)))
        self.assertNotEqual(keys(admission=scoped), keys(admission=("b"*64, dict.fromkeys(physical, "new mesh"))))

    def test_failure_retry_preserves_only_independent_passes_and_original_provenance(self):
        order = ["one.sh", "two.sh"]
        self.enterContext(patch.object(checks.affected, "PROJECT", self.root))
        self.enterContext(patch.object(checks, "PROJECT", self.root))
        for script in order:
            (self.root / script).write_text("exit 99\n")  # Valid syntax. Must never execute.
        plan = dict(profile="targeted", selected=order, timeout=10, inventory={k: dict(provider="shell") for k in order},
                    workspace="source", dependencies={k: dict(inputs=k, verifier="test", kind="syntax") for k in order})
        attempted = []
        def run(name, prior=None):
            folder = self.root/name
            args = ["targeted", *order, "--out", str(folder), "--jobs", "1"]
            details = plan.copy()
            if prior:
                args.extend(["--reuse", str(prior)])
                details["reuse"] = checks.affected.reuse(prior, plan)
            def execute(job):
                attempted.append(job.name)
                code = int(name == "first" and job.name == "two.sh")
                job.log.write_text("interrupted" if code else "")
                return [(job.name, code, job.log, dict(queue_s=1, run_s=2), None)]
            with patch.object(checks, "execute", execute), patch.object(checks.affected, "workspace_id", return_value="source"):
                self.assertEqual(checks.dispatch(checks.options(args), details), int(name == "first"))
            return folder
        first = run("first")
        second = run("retry", first)
        retry = checks.runner.read(second/"plan.json")["reuse"]
        self.assertEqual(retry["run"], {"two.sh": "previous failure"})
        different = dict(plan, dependencies={**plan["dependencies"], "one.sh": dict(inputs="new", kind="syntax")})
        self.assertEqual(checks.affected.reuse(first, different)["run"],
                         {"one.sh": "inputs changed", "two.sh": "previous failure"})
        third = run("repeat", second)
        self.assertEqual(attempted, ["one.sh", "two.sh", "two.sh"])
        self.assertEqual(list(checks.runner.read(second/"results.json")), order)
        for path, count in ((second, 1), (third, 0)):
            summary = checks.runner.read(path/"summary.json")
            self.assertEqual([summary[k] for k in ("executed", "reprocessed", "reused", "queue_s", "run_s")],
                             [count, 2-count, 0, count, 2*count])
        (first/"check-001.log").write_text("different")
        with self.assertRaisesRegex(ValueError, "retained evidence"):
            checks.affected.reuse(third, plan)
        (first/"check-001.log").unlink()
        with self.assertRaises(OSError):
            checks.affected.reuse(first, plan)
        (second/"results.json").write_text("{}")
        with self.assertRaisesRegex(ValueError, "changed"):
            checks.affected.reuse(second, plan)

    def test_verifier_change_reprocesses_raw_assertions_and_verified_histories(self):
        key, target = "BOARD_LIBRARY", "Tests/bin/Release/net11.0/Checks.dll"
        case = self.root / "suites" / key
        records = case / "records/simulator/completed"
        records.mkdir(parents=True)
        (records/"game.rcm").write_bytes(b"fixture")
        output = case/"output.log"
        lines = ["RECORDED match 1 verified, 0 staged"]
        output.write_text("PASS board\n" + lines[0] + "\n")
        digest = checks.scenario.digest
        build = dict(source=dict(profile={"TargetPath": str(checks.PROJECT / target)}), outputs={target: "dll"},
                     runtime=checks.scenario.hashes([checks.PROJECT / "Tools/scenario.py"]))
        checks.atomic(case.parent/"build.json", build)
        row = dict(key=key, args=["suite", key], status=0, log=digest(output), inputs={}, pass_lines=1,
                   native=False, recorded=lines, simulation=checks.scenario.simulation(case, False, lines))
        receipt = case.parent/"receipt.json"
        batch = dict(schema=checks.scenario.BATCH_SCHEMA, complete=True, requested=1, results=[row], failures=0,
                     workload=checks.scenario.workload([row]), firstFailure=None,
                     source=checks.scenario.fingerprint(build["source"]), assembly="dll", target=target,
                     build=digest(case.parent/"build.json"))
        def plan(version):
            return dict(profile="targeted", selected=[key], inventory={key: dict(provider="managed")},
                        capabilities={}, timeout=60, affected=dict(checks=[key], followup=[]),
                        dependencies={key: dict(inputs="same", kind="suite", verifier=version)},
                        build=checks.build_id(build), workspace="source", assembly="dll")
        results = {key: dict(status=0, evidence=str(output), log=digest(output))}
        checks.atomic(self.root/"plan.json", plan("before"))
        checks.atomic(self.root/"results.json", results)
        def seal(data):
            checks.atomic(receipt, data)
            (case.parent/"receipt.sha256").write_text(digest(receipt))
            with patch("builtins.print"):
                checks.summarize(self.root, plan("before"), [key], results, checks.time.monotonic())
        # Both affected-run comparison and reuse must verify the current batch,
        # even if a stale schema or wrong workload has been sealed again.
        for field, bad in (("schema", checks.scenario.BATCH_SCHEMA-1), ("workload", "")):
            with self.subTest(field=field):
                seal(dict(batch, **{field: bad}))
                with self.assertRaisesRegex(ValueError, field):
                    checks.affected.reference(self.root, plan("before"))
                with self.assertRaisesRegex(ValueError, field):
                    checks.affected.reuse(self.root, plan("after"))
        seal(batch)
        self.assertEqual(checks.affected.reference(self.root, plan("before"))["statuses"], {key: 0})
        for version, expected in (("before", "reused"), ("after", "reprocessed")):
            matched = checks.affected.reuse(self.root, plan(version))["matches"][key]
            self.assertEqual(matched["decision"], expected)
        changed = dict(plan("before"), workspace="other", assembly="different")
        self.assertEqual(checks.affected.reuse(self.root, changed)["run"], {key: "inputs changed"})
        seal(dict(batch, results=[dict(row, native=True)]))
        with self.assertRaisesRegex(ValueError, "raw suite evidence"):
            checks.affected.reuse(self.root, plan("after"))
        seal(batch)
        (records/"game.rcm").write_bytes(b"wrong")
        with self.assertRaisesRegex(ValueError, "histories"):
            checks.affected.reuse(self.root, plan("after"))



class StageDefaults(unittest.TestCase):
    """The Stage path used to serialize hours of checks in one native lease.
    Keep these cheap in-process controls beside dispatcher tests. Revisit with
    the compiled default set, recording paths or the scheduler contract.
    """
    def test_release_scope_precedes_admission(self):
        # A full suite used to start from a bare invocation or an expanded tag.
        # Keep these scope controls at the entry point when adding launchers.
        with patch.object(checks.isolation, "producer", side_effect=AssertionError("queued")):
            for argv in (["full"], ["integration"], ["targeted", "SCALE"],
                         ["targeted", "NETWORK", "--purpose", "local"],
                         ["--purpose", "local", "targeted", "SCALE_OPENING", "--purpose", "official"]):
                with self.subTest(argv=argv), self.assertRaisesRegex(ValueError, "purpose"):
                    checks.main(argv)
        with patch.object(checks.isolation, "producer", return_value=nullcontext({})), \
                patch.object(checks, "_dispatch", return_value=0):
            for profile in ("integration", "full"):
                self.assertEqual(checks.main([profile, "--plan"]), 0)

    def test_expanded_local_selection_cannot_start_a_release(self):
        directory = self.enterContext(tempfile.TemporaryDirectory())
        dll = Path(directory) / "Checks.dll"
        dll.write_bytes(b"fixture")
        build = dict(source={}, outputs={}, builds=0)
        inventory = {"NETWORK": dict(provider="native"), "ROLE_HOST": dict(provider="native"),
                     "ROSTER_SCHEMA": dict(provider="managed"), "SCENARIOS": dict(provider="managed"),
                     "SCALE_OPENING": dict(provider="managed"), "UNRELATED": dict(provider="managed"),
                     "Tools/test_scenario.py": dict(provider="python"), "Tools/test_multiplayer.py": dict(provider="python")}
        capabilities = {"network": ["NETWORK", "ROSTER_SCHEMA", "ROLE_HOST"],
                        "movement": ["SCALE_OPENING", "SCENARIOS"]}
        with patch.object(checks, "inventory", return_value=inventory), \
                patch.object(checks.isolation, "producer", return_value=nullcontext({})), \
                patch.object(checks.isolation, "require_counter_access"), \
                patch.object(checks.affected, "workspace_id", return_value=None), \
                patch.object(checks.scenario, "prepare", side_effect=lambda **kw: nullcontext((dll, build))), \
                patch.object(checks.discovery, "suites", return_value=({}, capabilities)), \
                patch.object(checks, "checkout_python_contract",
                             return_value=({"Tools/test_scenario.py": ["test_scenario.Fixture.test_control"],
                                            "Tools/test_multiplayer.py": ["test_multiplayer.Multiplayer.test_product"]}, set())), \
                patch.object(checks, "dispatch", return_value=0) as dispatch:
            with self.assertRaisesRegex(ValueError, "purpose"):
                checks.main(["targeted", "cap:network", "--allow-native", "1"])
            dispatch.assert_not_called()
            changed = "Assets/Core/Unclassified.cs"
            for allow_native in ("0", "1"):
                with self.subTest(allow_native=allow_native):
                    self.assertEqual(checks.main(["targeted", "--changed", f"Crossing/{changed}",
                                                  "--allow-native", allow_native]), 0)
                    plan = dispatch.call_args.args[1]
                    expected = ["ROSTER_SCHEMA", "SCENARIOS", "Tools/test_scenario.py", "Tools/test_multiplayer.py"]
                    if allow_native == "1":
                        expected.insert(0, "ROLE_HOST")
                    self.assertEqual(plan["selected"], expected)
                    self.assertEqual(plan["affected"]["official"], ["NETWORK", "SCALE_OPENING"])
                    self.assertEqual(plan["affected"]["unclassified"], [changed])
                    self.assertNotIn("UNRELATED", plan["affected"]["checks"])
                    out = Path(directory) / f"report-{allow_native}"
                    out.mkdir()
                    checks.atomic(out / "plan.json", plan)
                    rows = {key: dict(status=0) for key in expected}
                    self.assertEqual(checks.summarize(out, plan, expected, rows, checks.time.monotonic()), 0)
                    summary = checks.runner.read(out / "summary.json")
                    self.assertEqual(summary["heldOfficial"], ["NETWORK", "SCALE_OPENING"])
                    self.assertEqual(summary["heldNative"], ["ROLE_HOST"] if allow_native == "0" else [])
                    self.assertEqual(summary["passed"], len(expected))
                    self.assertEqual(summary["unclassified"], [changed])

    def test_default_dispatch(self):
        import os
        import signal
        from types import SimpleNamespace
        from feature_evidence import DRILL_CASES, DRILL_LINK_CASES, LAYOUT_CASES

        scenario = checks.scenario
        self.addCleanup(os.umask, os.umask(0o077))
        project = Path(self.enterContext(tempfile.TemporaryDirectory())).resolve()
        tools = project / "Tools"
        tools.mkdir()
        launcher = tools / "check.sh"
        launcher.write_bytes(Path(__file__).with_name("check.sh").read_bytes())
        stub = tools / "python.sh"
        stub.write_text('#!/bin/bash\nprintf "%s\\0" "$@"\n')
        stub.chmod(0o700)
        for args in ([], ["SCALE"], ["--stage-defaults"], ["--stage-openings", "old"],
                     ["--openings", "/absolute"], ["--purpose", "local"], ["--purpose", "typo"],
                     ["--purpose", "official", "--openings", "relative"],
                     ["--purpose", "local", "--purpose", "official"]):
            refused = subprocess.run(["/bin/bash", launcher, *args], capture_output=True)
            self.assertEqual(refused.returncode, 2)
            self.assertFalse(refused.stdout)
        for extra in ([], ["--openings", "/path with space/receipt.json"]):
            argv = subprocess.check_output(["/bin/bash", launcher, "--purpose", "official", *extra]).decode().split("\0")
            self.assertEqual(argv[:2], ["-B", "-c"])
            self.assertIn("scenario.stage(", argv[2])
            self.assertEqual(argv[3:-1], extra)

        host = project / "Builds/Host/CrossingServer"
        rules = project / scenario.FIELD_RULES
        caption = project / "Assets/StreamingAssets/Film/dialogue.vtt"
        dll = managed_fixture(project, "Tests/bin/Checks.dll")
        for path in (host, rules, caption, dll, dll.with_suffix(".deps.json"), dll.with_suffix(".runtimeconfig.json")):
            path.parent.mkdir(exist_ok=True, parents=True)
            path.write_text(path.name)
        for key, value in (("PROJECT", project), ("TESTS", project / "Tests"), ("HOST", host)):
            self.enterContext(patch.object(scenario, key, value))
        def job(key, resource, ticket, *, openings=False, survey=None):
            return dict(key=key, suite=key.split(".")[0], openings=openings, resource=resource,
                        ticket=str(ticket)*64, survey=survey)
        defaults = [job("SCALE.ScaleOpenings", "managed", 1), job("NETWORK.Transport", "native", 2),
                    job("LAYOUT.LayoutChecks", "managed", 3), job("LAYOUT.FilmChecks", "managed", 4)]
        defaults.extend(job(case, "managed" if case == "DRILL.Managed" else "native", f"{index:X}")
                        for index, case in enumerate(DRILL_CASES, 5))
        opening_members = [job(f"SCALE_OPENING.OpeningDeliveries.delivery.68231W.request-{i}.slot-1", "managed",
                               ticket, openings=True, survey="68231W") for i, ticket in enumerate("AB")]
        opening_members.append(job("SCALE_OPENING.OpeningDeliveries.opportunity.68231W.header", "managed",
                                   "C", openings=True, survey="68231W"))
        reuse = job("SCALE.OpeningDeliveries", "managed", "D", openings=True)
        by_ticket = {j["ticket"]: j for j in [*defaults, *opening_members, reuse]}
        names = {key: dict(host=mode in ("NativeDrill", "Host"), recording=mode,
                           execution="native" if mode in ("NativeDrill", "Host") else "managed")
                 for key, mode in [("SCALE", "Managed"), ("SCALE_OPENING", "Managed"), ("NETWORK", "Host"),
                                   ("DRILL", "NativeDrill"), ("LAYOUT", "Managed")]}
        source = dict(profile=dict(TargetPath=str(dll)))
        build = dict(source=source, outputs=scenario.siblings(dll))
        self.enterContext(patch.dict(os.environ, CROSSING_RECORD_DIR=str(project / "records"),
                                     RIDGE_SEEDS="53", CROSSING_FULL_RIDGE="1", CROSSING_RECORD_KEEP="1"))
        self.enterContext(patch.object(scenario.managed, "require_host"))
        self.enterContext(patch.object(scenario.managed, "sdk"))
        self.enterContext(patch.object(scenario.toolchain, "resolve"))
        self.enterContext(patch.object(scenario, "suite_policy", return_value={"SCALE_OPENING"}))
        self.enterContext(patch.object(scenario, "release_source", side_effect=lambda purpose: nullcontext()))
        self.enterContext(patch.object(scenario, "inputs", return_value=source))
        self.enterContext(patch.object(scenario, "stage_openings", return_value=("A"*64, build["outputs"])))
        self.enterContext(patch.object(scenario.isolation, "producer", return_value=nullcontext({})))
        self.enterContext(patch.object(scenario.isolation, "_inherited", return_value=False))
        self.enterContext(patch.object(scenario.isolation, "require_counter_access"))
        self.enterContext(patch.object(scenario.isolation, "preflight"))
        self.enterContext(patch.object(scenario.submissions, "width", return_value=3))

        def verify_env(env):
            self.assertFalse({"RIDGE_SEEDS", "CROSSING_FULL_RIDGE"}.intersection(env))
            self.assertEqual(env["CROSSING_RECORD_KEEP"], "1000")

        def catalogue(assembly, *, env):
            verify_env(env)
            self.assertNotIn("CROSSING_RECORD_DIR", env)
            return names, {}

        def slot(resource, wait, project=None):
            self.assertGreater(wait, scenario.submissions.DEFAULT_WAIT)
            self.assertLessEqual(wait, scenario.submissions.MAX_WAIT)
            return nullcontext(dict(pressure={"degraded": bool(project and fault == "sensor")}))

        def command(argv, **options):
            if argv[0] != "dotnet":
                self.assertTrue(options["check"])
                if fault == "stack" and argv[-1] == "Tools/test_scale.py":
                    raise subprocess.CalledProcessError(1, argv)
                return
            verify_env(options["env"])
            self.assertEqual(argv[2:4], ["--purpose", "official"])
            self.assertEqual(Path(argv[1]).read_bytes(), dll.read_bytes())
            self.assertNotEqual(Path(argv[1]), dll)
            mode = argv[4:]
            if options.get("stdout") == subprocess.PIPE:
                self.assertNotIn("CROSSING_RECORD_DIR", options["env"])
                if mode == [*scenario.STAGE_REUSE, reuse["ticket"], "A"*64]:
                    proof = ("OPENINGS shared " + ("B" if fault == "owner" else "A")*64 +
                             f"\nSTAGE verified {reuse['key']} {reuse['ticket']}\n")
                    return SimpleNamespace(stdout=proof.encode())
                result = (opening_members if mode == ["--suite-jobs", "SCALE_OPENING"] else
                          [*defaults, reuse] if mode == scenario.STAGE_REUSE else defaults)
                return SimpleNamespace(stdout=json.dumps(result))
            log, case, env = options["stdout"], options["cwd"], options["env"]
            self.assertEqual(env["HOME"], str(case))
            self.assertEqual(env["TMPDIR"], str(case))
            self.assertFalse((case / caption.relative_to(project)).exists())
            packet = mode[:2] == ["--suite-jobs", "SCALE_OPENING"]
            if packet:
                pairs = list(zip(mode[2::2], mode[3::2], strict=True))
                self.assertEqual(len(pairs), 3)
                packet_count.append(len(pairs))
            else:
                prefix = scenario.STAGE_REUSE if reuse_openings else scenario.STAGE_DEFAULTS
                self.assertEqual(mode[:len(prefix)], prefix)
                ticket = mode[len(prefix)]
                pairs = [(ticket, by_ticket[ticket]["key"])]
                self.assertEqual(mode[len(prefix)+1:], ["A"*64] if ticket == reuse["ticket"] else [])
            for index, (ticket, key) in enumerate(pairs):
                member = by_ticket[ticket]
                self.assertEqual(key, member["key"])
                self.assertEqual((case / rules.relative_to(project)).exists(), member["suite"] == "DRILL")
                self.assertEqual((case / host.relative_to(project)).exists(), member["resource"] == "native")
                seen.append(key)
                if packet:
                    records = Path(env["CROSSING_RECORD_DIR"]) / str(index)
                    records.mkdir(mode=0o700)
                    if fault == "packet" and index == 2:
                        continue
                    log.write(f"STAGE started {key} {ticket}\n".encode())
                    if index < 2:
                        log.write((f"OPENING CASE case:r55/delivery/68231W/request-{index}/slot-1 "
                                   f"requested={index} assigned={index}\n").encode())
                    if index < 2 and not (fault == "missing-replay" and index == 1):
                        history = records / "simulator/completed"
                        history.mkdir(parents=True)
                        (history / "history.rcm").write_bytes(f"verified history {index}".encode())
                        log.write(f"RECORDED {key.removeprefix('SCALE_OPENING.')} 1 verified, 0 staged\n".encode())
                    if not (fault == "missing-marker" and index == 1):
                        log.write(("OPENINGS verified " + "A"*64 + "\n").encode())
                if member is reuse:
                    log.write(("OPENINGS shared " + "A"*64 + "\n").encode())
                else:
                    if key in LAYOUT_CASES:
                        observation, metric = layout_observation(key)
                        log.write(("SCENARIO_OBSERVATION " + json.dumps(observation) + "\n"
                                   "SCENARIO_TIMING " + json.dumps(metric) + "\n").encode())
                    elif key in DRILL_CASES:
                        observations = drill_observations(key)
                        recorded_lines = []
                        if key == "DRILL.Managed" or key in DRILL_LINK_CASES:
                            observations, recorded_lines, drill_paths = write_drill_histories(
                                Path(env["CROSSING_RECORD_DIR"]), observations, stdio=key in DRILL_LINK_CASES)
                            if fault == "substituted-drill-managed" and key == "DRILL.Managed":
                                drill_paths[1].write_bytes(drill_paths[0].read_bytes())
                            if fault == "substituted-drill-link" and key == "DRILL.CheckLink.Safe":
                                forged, _ = encode_drill_recording(
                                    observations[-1][1]["Recordings"][0], stdio=True, tick_offset=9)
                                drill_paths[0].write_bytes(forged)
                        for name, facts in observations:
                            if fault == "missing-drill-recovery" and name == "drill-recovery":
                                continue
                            if fault == "invalid-drill-pipe" and name == "previous-hello":
                                facts = dict(facts, HasReply=True)
                            if fault == "wrong-drill-passage" and key == "DRILL.CheckLink.Closed" and name == "drill-link-contact":
                                facts = dict(facts, Passage="Unknown")
                            observed = dict(Schema=1, CaseId=key, Name=name, Facts=facts)
                            log.write(("SCENARIO_OBSERVATION " + json.dumps(observed) + "\n").encode())
                        for line in recorded_lines:
                            log.write((line + "\n").encode())
                        log.write(("SCENARIO_TIMING " + json.dumps(family_fixture_timing(key)) + "\n").encode())
                    name = key.removeprefix("SCALE_OPENING.") if packet else key
                    log.write(f"PASS {name}\nFAMILY {key} passed elapsed_us=12\n".encode())
                if key == "NETWORK.Transport":
                    if fault == "changed":
                        changed = case / host.relative_to(project)
                        changed.unlink()
                        changed.write_text("changed")
                    if fault == "killed":
                        return SimpleNamespace(returncode=-signal.SIGKILL)
                    if fault == "assertion":
                        return SimpleNamespace(returncode=1)
                    if fault == "wrong":
                        ticket = defaults[0]["ticket"]
                log.write(f"STAGE verified {key} {ticket}\n".encode())
            return SimpleNamespace(returncode=0)

        def completed(fn, take, width):
            self.assertIs(fn, scenario.submit)
            self.assertEqual(width, 3)
            pending = [take() for _ in range(width)]
            for index in (1, 0, *range(2, len(defaults) + 1)):
                if index >= len(pending):
                    return
                if fault == "missing" and index == len(defaults):
                    continue
                item = pending[index]
                if fault == "bytes" and item[-1]["key"] == "NETWORK.Transport":
                    changed = item[3].frozen_root / host.relative_to(project)
                    changed.unlink()
                    changed.write_text("changed")
                completion = fn(item)
                if fault == "corrupt" and isinstance(completion, scenario.OpeningCompletion):
                    log = Path(completion.cases[0].row["output"])
                    (log.parent / "records/simulator/completed/history.rcm").write_bytes(b"changed after replay")
                if (fault == "corrupt-drill-link" and isinstance(completion, scenario.CaseCompletion)
                        and item[-1]["key"] == "DRILL.CheckLink.Safe"):
                    folder = Path(completion.row["output"]).parent
                    target = next((folder / "records/drill/completed").glob("*.drill"))
                    raw = target.read_bytes()
                    target.write_bytes(bytes([raw[0] ^ 1]) + raw[1:])
                    completion.row["simulation"] = scenario.simulation(
                        folder, completion.row["native"], completion.row["recorded"])
                yield index, completion
                if fault == "duplicate":
                    yield index, completion
                if (next_item := take()) is not None:
                    pending.append(next_item)
                elif fault == "after-workers" and index == len(pending) - 1:
                    changed = item[3].frozen_root / host.relative_to(project)
                    changed.unlink()
                    changed.write_text("changed after all workers returned")

        self.enterContext(patch.object(scenario.discovery, "suites", side_effect=catalogue))
        self.enterContext(patch.object(scenario.isolation, "slot", side_effect=slot))
        self.enterContext(patch.object(scenario.isolation, "command", side_effect=command))
        self.enterContext(patch.object(scenario.submissions, "completed", side_effect=completed))
        faults = {"missing": "Missing Stage checks", "duplicate": "Invalid Stage completion",
                  "assertion": "Stage checks failed: NETWORK.Transport", "wrong": "Stage checks failed: NETWORK.Transport",
                  "changed": "Changed frozen inputs during execution",
                  "bytes": "Runtime changed during preparation",
                  "after-workers": "Stage inputs or runtime changed during checks",
                  "killed": "Check worker stopped", "sensor": "full host counters",
                  "packet": "Incomplete or contradictory opening packet outcome",
                  "missing-marker": "Missing or invalid opening evidence",
                  "missing-replay": "Missing or changed opening replay",
                  "corrupt": "Changed Stage case assertions or histories",
                  "missing-drill-recovery": r"Missing, repeated or substituted observations for DRILL\.Managed",
                  "invalid-drill-pipe": r"Invalid HasReply observation for DRILL\.CheckPipeBoundary",
                  "wrong-drill-passage": r"Invalid Passage observation for DRILL\.CheckLink\.Closed",
                  "substituted-drill-managed": r"Missing, extra or substituted drill recordings for DRILL\.Managed",
                  "substituted-drill-link": r"Missing, extra or substituted drill recordings for DRILL\.CheckLink\.Safe",
                  "corrupt-drill-link": "Corrupt drill recording body or trailer",
                  "owner": "differ from the compiled owner"}
        for reuse_openings, fault in [(False, f) for f in (None, *faults, "stack")] + [(True, None)]:
            seen, packet_count = [], []
            with self.subTest(reuse_openings=reuse_openings, fault=fault), \
                    patch.object(scenario, "prepare", return_value=nullcontext((dll, build))) as prepare, \
                    patch("sys.stdout") as output:
                args = ["/valid"] if reuse_openings else []
                if fault == "stack":
                    with self.assertRaises(subprocess.CalledProcessError):
                        scenario.stage(*args)
                    prepare.assert_not_called()
                    self.assertEqual(seen, [])
                    continue
                if fault:
                    with self.assertRaisesRegex((ValueError, RuntimeError), faults[fault]):
                        scenario.stage(*args)
                    if fault in ("assertion", "wrong"):
                        self.assertEqual(seen, ["NETWORK.Transport", "SCALE.ScaleOpenings", "LAYOUT.LayoutChecks"])
                else:
                    self.assertEqual(scenario.stage(*args), 0)
                    self.assertCountEqual(seen, [j["key"] for j in defaults + ([reuse] if reuse_openings else opening_members)])
                    self.assertEqual(packet_count, [] if reuse_openings else [3])
                self.assertEqual(sum(c.args == ("Stage inputs frozen",) for c in output.write.call_args_list), 1)
                self.assertEqual(prepare.call_count, int(not reuse_openings))


if __name__ == "__main__":
    unittest.main()
