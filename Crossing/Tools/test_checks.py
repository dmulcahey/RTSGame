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

    def choose(self, *argv):
        return checks.select(checks.options(argv), {"network": ["A", "B"]}, self.items)

    def test_read_the_live_selectors(self):
        self.assertEqual(self.choose("targeted", "A"), ["A"])
        self.assertEqual(self.choose("targeted", "cap:network"), ["A", "B"])
        for args in (("targeted",), ("targeted", "CROSSING_A"), ("targeted", "A", "A"), ("targeted", "cap:absent"),
                     ("targeted", "MISSING"), ("targeted", "A", "cap:network")):
            with self.assertRaises(ValueError):
                self.choose(*args)

    def test_changed_selection_uses_live_capabilities_and_explicit_owners(self):
        keys = ("SCENARIOS SCALE DRILL_MANAGED SIGHT_SHOT RIDGE_ROLES WATCH_PRESSURE RIDGE_MANAGED "
                "SCENARIO_LIMITS SAVE_HOST RECORDED_PAIR SITING ESTUARY TRAIL REACH LAYOUT "
                "FUTURE_MOVE FUTURE_NET UNKNOWN").split()
        caps = dict(movement=["FUTURE_MOVE"], network=["FUTURE_NET"], combat=["WATCH_PRESSURE"],
                    interface=["LAYOUT"], memory=["SCENARIO_LIMITS"])
        items = checks.inventory({k: dict(execution="managed") for k in keys})
        for path, area, expected in (
                ("Crossing/Assets/Core/FormationSlots.cs", "formation", "FUTURE_MOVE FUTURE_NET SCALE DRILL_MANAGED SCENARIOS"),
                ("Assets/Client/RidgeSight.cs", "sight", "SIGHT_SHOT RIDGE_ROLES WATCH_PRESSURE FUTURE_NET LAYOUT"),
                ("Assets/Walkers/Resources/WalkerPose.hlsl", "walker", "Tools/test_lod.py Tools/test_watch_stops.py "
                 "Tools/KitTransfer/Blender/test_lod_stage.py Tools/Atlas/inspection/test_lod_views.py"),
                ("Assets/Valley/Resources/Valley/ValleyRiver.shader", "water", "Tools/test_watch.py SCALE"),
                ("Assets/Core/MatchState.cs", "codec", "SCENARIOS SCENARIO_LIMITS SAVE_HOST RECORDED_PAIR"),
                ("Assets/Client/RidgeAdmin.cs", "admin", "RIDGE_MANAGED REACH SCENARIOS FUTURE_NET"),
                (".agents/skills/crossing-simulation/SKILL.md", "guides", "skill-shell Tools/test_workflow.py"),
                ("Tests/SCENARIOS.md", "guides", "scenario-examples skill-shell")):
            with self.subTest(path=path):
                plan = checks.affected.selection([path], caps, items)
                self.assertEqual(plan["area"], area)
                self.assertTrue(set(expected.split()) <= set(plan["checks"]))
                self.assertEqual(plan["checks"], [k for k in items if k in plan["checks"]])
                self.assertNotIn("UNKNOWN", plan["checks"])
                if area == "guides":
                    self.assertNotIn("spelling", plan["checks"])  # The launcher scans game sources.
                if area in ("walker", "water"):
                    self.assertIn("offscreen Watch", " ".join(plan["followup"]))
        with self.assertRaisesRegex(ValueError, "cap:network"):
            checks.affected.selection(["Assets/Core/FormationSlots.cs"], {}, items)
        del items["DRILL_MANAGED"]
        with self.assertRaisesRegex(ValueError, "DRILL_MANAGED"):
            checks.affected.selection(["Assets/Core/FormationSlots.cs"], caps, items)

    def test_unknown_changes_require_full_coverage_and_native_trust(self):
        paths = ["Assets/Client/RidgeSight.cs", "Assets/Core/MatchState.cs"]
        for changes in ([paths[0], "new.cs"], paths, ["Tools/compile.py"], ["other/RidgeSight.cs"]):
            plan = checks.affected.selection(changes, {}, self.items)
            self.assertEqual(plan["checks"], self.choose("full"))
            opts = checks.options(["targeted", "--changed", changes[0]])
            with self.assertRaisesRegex(ValueError, "trusted helper"):
                checks.dispatch(opts, dict(inventory=self.items, selected=plan["checks"]))
        for changes in ([], ["/tmp/source"], ["../Assets/Core/MatchState.cs"], ["file", "Crossing/file"]):
            with self.assertRaises(ValueError):
                checks.affected.selection(changes, {}, self.items)
        with patch("sys.stderr"):
            for args in (["integration", "--changed", "x"], ["targeted", "A", "--changed", "x"],
                         ["targeted", "--audit-selection", "run"], ["full", "--changed", "x", "--audit-selection", "run"]):
                with self.assertRaises(SystemExit):
                    checks.options(args)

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

    def test_wait_reaches_preparation_and_only_owned_slots(self):
        # Keep deliberate dispatch failures out of the enclosing project's
        # lifecycle counters. Its real light lease still covers this module.
        for profile, args, normal, measure in (("full", [], 600, 1800),
                                               ("targeted", ["--wait", "0"], 0, 0),
                                               ("full", ["--wait", "2700.5"], 2700.5, 2700.5)):
            with self.subTest(profile=profile, args=args), \
                    patch.object(checks.isolation, "producer", return_value=nullcontext({})) as producer, \
                    patch.object(checks.isolation, "require_counter_access"), \
                    patch.object(checks.scenario, "prepare", side_effect=InterruptedError) as prepare:
                argv = [profile, "--timeout", "11", *args]
                with self.assertRaises(InterruptedError):
                    checks.main(argv)
                producer.assert_called_once_with("checks", checks.PROJECT)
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
                        worker = job.log.parent / "preflight/Release/diagnostics/artifacts/bin/a/b/Diagnostics"
                        worker.parent.mkdir(parents=True)
                        worker.touch()
                    job.log.touch()
                    return [(job.name, 0, job.log, {}, None)]
                opts.out = self.root / str(normal)
                with patch.object(checks, "execute", run):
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

    def test_nested_suite_budget_and_reverse_completion(self):
        plan = dict(selected=["Tools/test_scale.py", "Tools/test_fixture.py", "A", "B", "skill-shell"],
                    assembly="fixture", build="inputs", inventory={**self.items, "Tools/test_scale.py": dict(provider="python"),
                                                   "skill-shell": dict(provider="control")})
        def reverse(execute, jobs, width):
            batch = jobs[0]
            self.assertEqual([j.name for j in jobs[1:]], ["Tools/test_fixture.py", "skill-shell"])
            cases = int(batch.argv[batch.argv.index("--jobs") + 1])
            self.assertEqual(float(batch.argv[batch.argv.index("--wait") + 1]), wait)
            self.assertEqual(float(batch.argv[batch.argv.index("--timeout") + 1]), 13)
            self.assertEqual((width, cases), (min(2, limit), min(2, limit)))
            self.assertLessEqual(cases + width - 1, limit)
            for index in reversed(range(len(jobs))):
                job = jobs[index]
                if index == 0:
                    self.assertEqual(job.keys, ["A", "B"])
                    yield index, [(key, 0, Path(__file__), {}, None) for key in job.keys]
                else:
                    job.log.touch()
                    yield index, [(job.name, 0, job.log, {}, None)]
        def writer(job):
            self.assertTrue(job.writes_project)
            self.assertIn("A", checks.runner.read(job.log.parent / "results.json"))
            with patch.object(checks.isolation, "slot") as slot:
                checks.admission(job, job.log.parent)
                slot.assert_called_once_with("managed", wait, project=checks.PROJECT.parent)
            job.log.touch()
            return [(job.name, 0, job.log, {}, None)]
        for limit, wait in ((1, 0), (3, 2700)):
            out = self.root / str(limit)
            opts = checks.options(["integration", "--jobs", str(limit), "--allow-native", "1", "--out", str(out),
                                   "--wait", str(wait), "--timeout", "13"])
            with patch.object(checks.submissions, "width", return_value=limit), \
                    patch.object(checks.submissions, "completed", reverse), patch.object(checks, "execute", writer):
                self.assertEqual(checks.dispatch(opts, plan), 0)
            self.assertEqual(list(checks.runner.read(out / "results.json")), plan["selected"])

    def test_exact_suite_receipt(self):
        frozen = self.root / "build.json"
        build = dict(source=dict(profile="Release", files={"source.cs": "current"}), outputs={"Checks.dll": "fixture"})
        checks.atomic(frozen, build)
        batch = checks.Suites(["A", "B"], self.root, [], "fixture", checks.build_id(build))
        a, b = [dict(key=k, args=["suite", k], status=0) for k in batch.keys]
        receipt = dict(complete=True, assembly=batch.assembly, results=[a, b], failures=0,
                       builds=0, build=checks.scenario.digest(frozen))
        with patch.object(checks.scenario, "batch", return_value=0):
            checks.atomic(self.root / "receipt.json", receipt)
            self.assertEqual([r[0] for r in checks.execute(batch)], batch.keys)
            for edit in (dict(complete=False), dict(assembly="changed"), dict(failures=1),
                         dict(results=[]), dict(results=[a]), dict(results=[a, a]),
                         dict(results=[b, a]), dict(results=[a, dict(b, args=["suite", "A"])])):
                checks.atomic(self.root / "receipt.json", {**receipt, **edit})
                with self.assertRaisesRegex(ValueError, "suite receipt"):
                    checks.execute(batch)
            checks.atomic(self.root / "receipt.json", dict(receipt, builds=1))
            with self.assertRaisesRegex(ValueError, "shared build"):
                checks.execute(batch)
            for source in (dict(build["source"], profile="Debug"), dict(build["source"], files={"source.cs": "changed"})):
                checks.atomic(frozen, dict(build, source=source))
                checks.atomic(self.root / "receipt.json", dict(receipt, build=checks.scenario.digest(frozen)))
                with self.assertRaisesRegex(ValueError, "shared build"):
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
                result = [(jobs[1].name, 0, jobs[1].log, {}, None)]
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

    def test_same_seal_can_validate_build_without_reserving_a_compiler(self):
        project = self.root/"Crossing"
        binary = project/"Tests/bin/Checks.dll"
        stamp = project/"Tests/obj/scenario-build.json"
        binary.parent.mkdir(parents=True)
        stamp.parent.mkdir(parents=True)
        binary.write_bytes(b"checked")
        compiler = self.root/"sdk"
        compiler.write_bytes(b"sdk")
        checksum = checks.scenario.digest
        build = dict(source=dict(profile=dict(TargetPath=str(binary)),
                                 files={"../sdk": checksum(compiler), "Tests/Test.cs": "source"}),
                     outputs={"Tests/bin/Checks.dll": checksum(binary)})
        checks.atomic(stamp, build)
        opts = checks.options(["targeted", "BOARD_LIBRARY"])
        deps = {"BOARD_LIBRARY": dict(kind="suite", inputs="validated")}
        plan = dict(workspace="seal", assembly=checksum(binary), build=checks.build_id(build),
                    dependencies=deps, timeout=opts.timeout)
        seal = dict(files={"Crossing/Tests/Test.cs": "source"})
        rows = dict(BOARD_LIBRARY=dict(status=0))
        def validated(identity="seal"):
            return checks.retained_build(opts, (identity, seal), (plan, {}, rows, {}), {})
        with patch.object(checks, "PROJECT", project), \
                patch.object(checks.scenario, "siblings", return_value=build["outputs"]), \
                patch.object(checks.scenario.managed, "sdk", return_value={"paths": dict(dotnet=compiler, csc=compiler)}), \
                patch.object(checks.affected, "dependencies", return_value=deps), \
                patch.object(checks.scenario.projections, "check") as gate, patch.object(checks.isolation, "slot") as slot:
            self.assertEqual(validated(), build)
            gate.assert_called_once()
            self.assertIsNone(validated("other"))
            rows["BOARD_LIBRARY"]["status"] = 1
            self.assertIsNone(validated())
            rows["BOARD_LIBRARY"]["status"] = 0
            compiler.write_bytes(b"updated")
            self.assertIsNone(validated())
            compiler.write_bytes(b"sdk")
            binary.write_bytes(b"unexpected")
            self.assertIsNone(validated())
            slot.assert_not_called()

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
        def keys(change=None, flag="initial", compiler="sdk"):
            files = dict.fromkeys((shader, config, "Crossing/" + render, "Crossing/" + source, "README.md", verifier,
                                   "Crossing/Tools/scenario.py", "Crossing/Native/Plugin.c"), "source")
            if change:
                files[change] = "changed"
            profile = dict(TargetPath=str(checks.PROJECT / "Tests/bin/Checks.dll"), NETCoreSdkVersion=compiler)
            build = dict(source=dict(profile=profile, files={source: files["Crossing/" + source]}))
            with patch.object(checks.scenario, "harness", return_value={}), \
                    patch.object(checks.affected, "environment", return_value=flag), \
                    patch.object(checks.scenario.managed.toolchain, "resolve", return_value={"versions": {}}):
                return checks.affected.dependencies(plan, dict(files=files, executables=[]), build)
        previous = keys()
        self.assertEqual(set(previous), {managed, render, "skill-shell"})
        self.assertEqual(previous, keys())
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

    def test_failure_retry_preserves_only_independent_passes_and_original_provenance(self):
        order = ["one.sh", "two.sh"]
        plan = dict(profile="targeted", selected=order, inventory={k: dict(provider="shell") for k in order},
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
                job.log.write_text("result")
                code = int(name == "first" and job.name == "two.sh")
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
            self.assertEqual([summary[k] for k in ("executed", "reused", "queue_s", "run_s")],
                             [count, 2-count, count, 2*count])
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
        build = dict(source=dict(profile={"TargetPath": str(checks.PROJECT / target)}), outputs={target: "dll"})
        checks.atomic(case.parent/"build.json", build)
        row = dict(key=key, args=["suite", key], status=0, log=digest(output), inputs={}, pass_lines=1,
                   native=False, recorded=lines, simulation=checks.scenario.simulation(case, False, lines))
        receipt = case.parent/"receipt.json"
        checks.atomic(receipt, dict(schema=2, complete=True, requested=1, results=[row], failures=0,
                      source=checks.scenario.fingerprint(build["source"]), assembly="dll", target=target,
                      build=digest(case.parent/"build.json")))
        (case.parent/"receipt.sha256").write_text(digest(receipt))
        def plan(version):
            return dict(profile="targeted", selected=[key], inventory={key: dict(provider="managed")},
                        dependencies={key: dict(inputs="same", kind="suite", verifier=version)},
                        build=checks.build_id(build), workspace="source", assembly="dll")
        results = {key: dict(status=0, evidence=str(output), log=digest(output))}
        checks.atomic(self.root/"plan.json", plan("before"))
        checks.atomic(self.root/"results.json", results)
        with patch("builtins.print"):
            checks.summarize(self.root, plan("before"), [key], results, checks.time.monotonic())
        for version, expected in (("before", "reused"), ("after", "reprocessed")):
            matched = checks.affected.reuse(self.root, plan(version))["matches"][key]
            self.assertEqual(matched["decision"], expected)
        batch = checks.runner.read(receipt)
        row["native"] = True
        checks.atomic(receipt, dict(batch, results=[row]))
        (case.parent/"receipt.sha256").write_text(digest(receipt))
        with patch("builtins.print"):
            checks.summarize(self.root, plan("before"), [key], results, checks.time.monotonic())
        with self.assertRaisesRegex(ValueError, "raw suite evidence"):
            checks.affected.reuse(self.root, plan("after"))
        checks.atomic(receipt, batch)
        (case.parent/"receipt.sha256").write_text(digest(receipt))
        with patch("builtins.print"):
            checks.summarize(self.root, plan("before"), [key], results, checks.time.monotonic())
        (records/"game.rcm").write_bytes(b"wrong")
        with self.assertRaisesRegex(ValueError, "histories"):
            checks.affected.reuse(self.root, plan("after"))


if __name__ == "__main__":
    unittest.main()
