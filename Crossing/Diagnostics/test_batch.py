"""Batch planner, checkpoint and replay tests through the real runner manifest path."""
import gzip
import os
import shutil
import subprocess
from contextlib import nullcontext
from pathlib import Path
import tempfile
import unittest
from unittest.mock import patch

import batch
import runner
import scenario


class BatchTests(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.root = Path(temp.name).resolve() / "sample"
        self.worker = self.root.parent / "Worker"
        self.worker.write_bytes(b"test")
        self.args = ["--out", str(self.root), "--worker", str(self.worker)]
        self.runs = []
        self.interrupt = None
        self.status = "passed"
        self.tick = 90
        for mock in (patch.object(runner, "supervise", side_effect=self.simulate),
                     patch.object(batch.discovery, "finish", return_value=0)):
            mock.start()
            self.addCleanup(mock.stop)
        analyze = patch.object(batch.discovery, "analyze", return_value=[])
        self.analyze = analyze.start()
        self.addCleanup(analyze.stop)

    def simulate(self, worker, out, manifest, origin=None):
        self.runs.append(out)
        if len(self.runs) == self.interrupt:
            raise KeyboardInterrupt
        args = manifest["args"]
        case = {k[2:]: int(v) for k, v in zip(args[::2], args[1::2])}
        runner.save(out / "opening.json", dict(key=origin or f"{len(self.runs):064X}"))
        runner.save(out / "case.json", self.opening(case))
        (out / "checkpoints.jsonl").write_bytes(b"{}\n" * 1024)
        report = dict(status=self.status, kind="sample", tick=self.tick, phase="done", exitCode=0, leadCount=0)
        runner.save(out / "result.json", report)
        return report

    @staticmethod
    def opening(case):
        # Two different fixture surveys, with asymmetric seat assignments.
        draws = 6 if case["compact"] else 2
        request = case["ordinal"] % draws
        return dict(case, pairedDraws=draws, requested=request, starts=(request + 1) % draws,
                    board="fixture,0123456789ABCDEF", code="88888888", compact=bool(case["compact"]),
                    lobby=False, west="FarShore" if case["west"] else "Custodians")

    def test_paired_openings_use_the_same_private_rows_and_bind_seal(self):
        batch.main(self.args + ["--count", "4", "--ticks", "90"])
        keys = [runner.opening_key(p, required=True) for p in self.runs]
        self.assertEqual(keys[::2], keys[1::2])
        self.assertNotEqual(keys[0], keys[2])
        runner.save(self.runs[1] / "opening.json", dict(key=keys[2]))
        with self.assertRaisesRegex(ValueError, "Changed opening"):
            batch.main(self.args + ["--resume"])
        self.assertEqual(len(self.runs), 4)

    def test_survey_openings(self):
        for case in batch.inputs(dict(batch.DEFAULTS, count=32)):
            evidence = self.opening(case)
            batch.check_opening(case, evidence)
            last = evidence["pairedDraws"] - 1
            batch.check_opening(case, dict(evidence, starts=last))
            for bad in (dict(starts=-1), dict(starts=last+1), dict(starts=True),
                        dict(pairedDraws=0), dict(requested=last+1),
                        dict(requested=evidence["starts"]), dict(compact=not evidence["compact"]),
                        dict(ordinal=-1), dict(seed=-1), dict(west="unknown"), dict(lobby=True)):
                with self.subTest(bad=bad), self.assertRaises(ValueError):
                    batch.check_opening(case, dict(evidence, **bad))

    def test_route_receipt(self):
        import verify

        def route(seat, blocked):
            row = dict(stock=100, delivered=0, rack=20, cargo=7, tick=40, x=102, y=103, held=False,
                       standby="Ready", receiver=21, path=[dict(X=104, Y=105)])
            def mark(stage, words, **observed):
                return {**row, "stage": stage, "openMask": words, "knownMask": words.copy(), **observed}
            high = [0, 0, 0, 1 << 62]
            cut = [0] * len(high) if blocked else high
            trace = [mark("ready", [1, 0, 0, 0]), mark("cut", cut)]
            departure = row["tick"]
            if blocked:
                departure += 30
                trace += [mark("safe-hold", cut, tick=departure, held=True, standby="Unsafe", path=[]),
                          mark("manual-recovery", high, tick=departure)]
            paid = 7 + 2 * seat
            outcome = "blocked-return" if blocked else "detour"
            trace += [mark("crossed", high, tick=departure+8, x=110, y=111),
                      mark(outcome, high, tick=departure+20, x=120, y=121, path=[], stock=100+paid,
                           delivered=paid, rack=20-2*seat, cargo=0)]
            return dict(seat=seat, faction=("FarShore", "Custodians")[seat], worksRelease=2,
                        spanCount=255, span=254, blocked=blocked, trace=trace, outcome=outcome,
                        fixture="PassageHaul", starts=0, freePlacement=True, west="FarShore", board="fixture",
                        rules="fixture rules", stagedCargo=7, worker=12, depot=21, node=4, pickup=dict(X=100, Y=101),
                        leads=[dict(kind="loaded-hold", actor=12, reason="route")] if blocked else [])

        for seat in (0, 1):
            for blocked in (False, True):
                receipt = route(seat, blocked)
                trace = receipt["trace"]
                cut = trace[1]["knownMask"]
                verify.route_receipt(receipt, seat, blocked)
                for index, change in ((-1, dict(rack=10)), (-1, dict(stock=106)),
                                      (-1, dict(delivered=6)), (1, dict(cargo=0)),
                                      (1, dict(knownMask=cut[:-1])), (-1, dict(openMask=[0]*4)),
                                      (0, dict(knownMask=[1, 0, 0, 1 << 63]))):
                    bad = trace.copy()
                    bad[index] = dict(trace[index], **change)
                    with self.subTest(change=change), self.assertRaises(ValueError):
                        verify.route_receipt(dict(receipt, trace=bad), seat, blocked)

        for blocked in (False, True):
            receipt = route(0, blocked)
            trace = receipt["trace"]
            for index, position_source, tick_source in ((-2, 0, -3), (-1, -2, -2)):
                stationary = dict(x=trace[position_source]["x"], y=trace[position_source]["y"])
                for changes in (stationary, dict(tick=trace[tick_source]["tick"])):
                    bad = trace.copy()
                    bad[index] = dict(trace[index], **changes)
                    with self.subTest(blocked=blocked, index=index, changes=changes), self.assertRaisesRegex(
                            ValueError, "Missing carrier movement"):
                        verify.route_receipt(dict(receipt, trace=bad), 0, blocked)

        def controls(folder, calls, fault=None):
            def run(name, *args, expected=0, compare_from=None):
                calls.append(name)
                case = folder / name
                if name.endswith("-repeat"):
                    self.assertEqual(args, ("--replay", folder / name.removesuffix("-repeat")))
                    self.assertEqual(expected, 0)
                    self.assertIsNone(compare_from)
                    return case
                _, _, mode, _, seat = args
                self.assertEqual(args, ("--", "--route", mode, "--seat", seat))
                blocked = mode == "blocked"
                self.assertEqual(expected, 2 if blocked else 0)
                self.assertEqual(compare_from, folder / f"detour-seat{seat}" if blocked else None)
                case.mkdir(parents=True)
                key = runner.opening_key(compare_from, required=True) if blocked else str(seat + 1) * 64
                receipt = route(seat, blocked)
                if fault and name == fault[0]:
                    key = fault[1](receipt, key)
                runner.save(case / "opening.json", dict(key=key))
                runner.save(case / "route.json", receipt)
                return case

            verify.route_controls(run)

        calls = []
        controls(self.root / "valid", calls)
        self.assertEqual(calls, [f"{mode}-seat{seat}{suffix}" for seat in (0, 1)
                                 for mode in ("detour", "blocked") for suffix in ("", "-repeat")])
        for name, field, change, error in (
                ("detour-seat0", None, lambda receipt: receipt["trace"][-1].update(delivered=0), "Incorrect delivered"),
                ("blocked-seat0", None, None, "Different private opening"),
                ("blocked-seat0", "board", "another fixture", "Different paid-return"),
                ("blocked-seat0", "pickup", dict(X=100, Y=999), "Different paid-return"),
                ("blocked-seat0", None, lambda receipt: receipt["trace"][0].update(path=[dict(X=999, Y=105)]), "Different paid-return"),
                ("blocked-seat0", None, lambda receipt: receipt["trace"][0].update(receiver=999), "Invalid paid-return"),
                ("blocked-seat0", None, lambda receipt: receipt["trace"][2].update(held=False), "Invalid carrier safety hold"),
                ("blocked-seat0", None, lambda receipt: receipt["trace"][2].update(standby="Ready"), "Invalid carrier safety hold"),
                ("blocked-seat0", None, lambda receipt: receipt["trace"][2].update(path=[dict(X=104, Y=105)]), "Invalid carrier safety hold"),
                ("blocked-seat0", None, lambda receipt: receipt["trace"][2].update(x=999), "Invalid carrier safety hold")):
            with self.subTest(name=name, field=field, error=error):
                def mutate(receipt, key):
                    if change is None:
                        return "F" * 64
                    if field is None:
                        change(receipt)
                    else:
                        receipt[field] = change
                    return key

                calls = []
                with tempfile.TemporaryDirectory(dir=self.root.parent) as folder:
                    with self.assertRaisesRegex(ValueError, error):
                        controls(Path(folder), calls, (name, mutate))
                self.assertEqual(calls, ["detour-seat0"] if name == "detour-seat0"
                                 else ["detour-seat0", "detour-seat0-repeat", "blocked-seat0"])

    def test_plan(self):
        options = dict(batch.DEFAULTS, count=9999, seed=2**31-1)
        cases = batch.inputs(options)
        self.assertEqual(cases, batch.inputs(options))
        self.assertEqual(len(cases), 9999)
        self.assertEqual(len({case["seed"] for case in cases}), 5000)
        for width in (0, 1):
            self.assertEqual([c["ordinal"] for c in cases[::2] if c["compact"] == width],
                             list(range(2500)))
        for first, second in zip(cases[::2], cases[1::2]):
            self.assertEqual(first["west"], 1)
            self.assertEqual(second, dict(first, west=0))
        for option in (dict(count=0), dict(limit=float("nan")), dict(interval=0)):
            with self.assertRaises(ValueError):
                batch.inputs(dict(options, **option))

    def test_resume_rejects_replaced_opening_and_reordered_ordinal(self):
        batch.main(self.args + ["--count", "2", "--ticks", "90"])
        path = self.root / "plan.json"
        for mutation in (dict(starts=0), dict(ordinal=1)):
            plan = runner.read(path)
            plan["cases"][0].pop("ordinal", None)
            plan["cases"][0].pop("starts", None)
            plan["cases"][0].update(mutation)
            runner.save(path, plan)
            with self.assertRaisesRegex(ValueError, "Invalid batch plan"):
                batch.main(self.args + ["--resume"])
        self.assertEqual(len(self.runs), 2)

    def test_resume_refuses_incomplete_current_seal(self):
        batch.main(self.args + ["--count", "1", "--ticks", "90"])
        marker = self.root / "cases/000001/complete.json"
        complete = runner.read(marker)
        for name in ("manifest", "case", "result", "trace"):
            with self.subTest(name=name):
                runner.save(marker, {k: v for k, v in complete.items() if k != name})
                with self.assertRaisesRegex(ValueError, "Missing completion seals.*" + name):
                    batch.main(self.args + ["--resume"])
        runner.save(marker, complete)
        self.assertEqual(batch.main(self.args + ["--resume"]), 0)
        self.assertEqual(len(self.runs), 1)

    def test_resume_refuses_linked_publication_before_other_outputs_change(self):
        batch.main(self.args + ["--count", "1", "--ticks", "90"])
        sibling = self.root.parent / "untouched.json"
        sibling.write_text("{}\n")
        expected = sibling.read_bytes()
        progress = self.root / "progress.json"
        for phase in ("finished", "collect"):
            runner.save(progress, dict(phase=phase, completed=1, requested=1, failures=0))
            for name in batch.OUTPUT_FILES:
                with self.subTest(phase=phase, output=name):
                    dst = self.root / name
                    previous = dst.read_bytes() if dst.exists() else None
                    dst.unlink(missing_ok=True)
                    dst.symlink_to(sibling)
                    other = {path: path.read_bytes() for path in self.root.iterdir()
                             if path.is_file() and path != dst}
                    with self.assertRaisesRegex(ValueError, "Link in .*" + name):
                        batch.main(self.args + ["--resume"])
                    self.assertTrue(dst.is_symlink())
                    self.assertEqual(sibling.read_bytes(), expected)
                    self.assertEqual({p: p.read_bytes() for p in other}, other)
                    dst.unlink()
                    if previous is not None:
                        dst.write_bytes(previous)
        self.assertEqual(batch.main(self.args + ["--resume"]), 0)
        self.assertEqual(len(self.runs), 1)

    def test_resume_refuses_linked_root_and_attempt_directory(self):
        batch.main(self.args + ["--count", "1", "--ticks", "90"])
        progress = self.root / "progress.json"
        initial = progress.read_bytes()
        alias = self.root.parent / "batch-alias"
        alias.symlink_to(self.root, target_is_directory=True)
        with self.assertRaisesRegex(ValueError, "Unsafe batch directory"):
            batch.main(["--out", str(alias), "--worker", str(self.worker), "--resume"])
        attempt = self.runs[0]
        sibling = self.root.parent / "sibling-attempt"
        attempt.rename(sibling)
        attempt.symlink_to(sibling, target_is_directory=True)
        with self.assertRaisesRegex(ValueError, "Unsafe batch directory"):
            batch.main(self.args + ["--resume"])
        self.assertEqual(progress.read_bytes(), initial)
        self.assertEqual(len(self.runs), 1)

    def test_resume_detects_replacement_at_publication_handoff(self):
        batch.main(self.args + ["--count", "1", "--ticks", "90"])
        original_identity = self.root.stat()
        original_progress = (self.root / "progress.json").read_bytes()
        displaced = self.root.parent / "displaced"
        sibling = self.root.parent / "sibling"
        sibling.mkdir()
        sentinel = sibling / "collection.json"
        sentinel.write_bytes(b"untouched")
        real_open = os.open

        def switch(name, flags, mode=0o777, *, dir_fd=None):
            if (dir_fd is not None and str(name).startswith(".diagnostic-")
                    and os.path.samestat(os.fstat(dir_fd), original_identity)):
                self.root.rename(displaced)
                self.root.symlink_to(sibling, target_is_directory=True)
            return real_open(name, flags, mode, dir_fd=dir_fd)

        self.analyze.side_effect = lambda root, cases, reference, *, output: batch.discovery._analyze(
            root, cases, reference, output)
        with patch.object(os, "open", side_effect=switch):
            with self.assertRaisesRegex(ValueError, "Changed diagnostic output directory"):
                batch.main(self.args + ["--resume"])
        self.assertEqual(sentinel.read_bytes(), b"untouched")
        self.assertEqual({p.name for p in sibling.iterdir()}, {"collection.json"})
        self.assertEqual((displaced / "progress.json").read_bytes(), original_progress)
        self.assertFalse(list(displaced.glob(".diagnostic-*")))
        self.assertEqual(len(self.runs), 1)
        self.root.unlink()
        displaced.rename(self.root)
        self.assertEqual(batch.main(self.args + ["--resume"]), 0)

    def test_long_requests_need_fresh_explicit_scope_before_admission(self):
        # No worker, scheduler, or source verification is permitted to run
        # before all effective cases and their possible replays are counted.
        import scorecard
        import verify
        previous = self.root.parent / "original"
        previous.mkdir()
        runner.save(previous / "manifest.json", dict(args=["--ticks", "54000"], purpose="official",
                    timeout=10, limit=3600))
        with patch.dict(os.environ, CROSSING_PURPOSE="official", MERIDIAN_OWNER=""), \
                patch.object(scenario, "PROJECT", self.root.parent / "Crossing"), \
                patch.object(runner.isolation, "main", side_effect=AssertionError("queued")), \
                patch.object(runner, "supervise", side_effect=AssertionError("started worker")):
            for command, flags in (
                (batch.main, ["--count", "20", "--ticks", "126000"]),
                (batch.main, ["--count", "1"]),
                (batch.main, ["--count", "3", "--ticks", "3000", "--replay-top", "2"]),
                (runner.main, ["--", "--ticks", "27000"]),
                (runner.main, ["--replay", str(previous)]),
                (verify.main, []),
                (scorecard.main, []),
            ):
                with self.subTest(flags=flags), self.assertRaisesRegex(ValueError, "purpose official"):
                    command(self.args + flags, mode="batch")
            with self.assertRaisesRegex(ValueError, "sealed"):
                batch.main(self.args + ["--purpose", "official", "--count", "1"], mode="batch")
        self.assertFalse(self.root.exists())

    def test_wrapper_resolves_scope_before_queue_without_adding_purpose(self):
        # Intercept the first interpreter invocation. Dispatching isolation.py
        # here would already have asked for an exclusive measurement window.
        root = self.root.parent
        launcher = root / "benchmark/run-comparison.sh"
        launcher.parent.mkdir()
        shutil.copy2(Path(batch.__file__).resolve().parents[2] / "benchmark" / launcher.name, launcher)
        interpreter = root / "Crossing/Tools/python.sh"
        interpreter.parent.mkdir(parents=True)
        interpreter.write_text('#!/bin/bash\nprintf "%s\\n" "$@"\n')
        interpreter.chmod(0o700)
        for flag, file in (("--batch", "Diagnostics/batch"), ("--diagnostics", "Diagnostics/runner"),
                           ("--verify-diagnostics", "Diagnostics/verify"),
                           ("--scorecard", "Diagnostics/scorecard"), ("--watch", "Tools/watch")):
            for flags in ([], ["--purpose", "official"]):
                args = [*flags, "--ticks", "27000"]
                actual = subprocess.check_output([launcher, flag, *args], text=True, timeout=5,
                                                 env={"PATH": os.defpath}).splitlines()
                self.assertEqual(actual, ["../Crossing/" + file + ".py", *args])

    def test_long_resume_cannot_borrow_original_purpose(self):
        # A sealed-source double and two interrupted, inert cases exercise
        # re-admission, offline checks and loss of a completed case.
        flags = ["--purpose", "official"]
        resume = self.args + ["--resume"]
        self.interrupt = 2
        with patch.object(scenario, "release_source", return_value=nullcontext("a"*64)):
            with self.assertRaises(KeyboardInterrupt):
                batch.main(self.args + flags + ["--count", "2"])
        with self.assertRaisesRegex(ValueError, "purpose official"):
            batch.main(resume)
        with patch.object(scenario, "release_source", return_value=nullcontext("b"*64)), \
                self.assertRaisesRegex(ValueError, "original sealed"):
            batch.main(resume + flags)
        self.assertEqual(len(self.runs), 2)
        with patch.object(scenario, "release_source", return_value=nullcontext("a"*64)):
            self.assertEqual(batch.main(resume + flags), 0)
        self.assertEqual(batch.main(resume), 0)
        (self.root / "cases/000001/complete.json").unlink()
        with self.assertRaisesRegex(ValueError, "Missing completed"):
            batch.main(resume)
        self.assertEqual(len(self.runs), 3)

    def test_short_and_official_cases_reach_only_the_isolated_launcher(self):
        import verify
        with patch.dict(os.environ, MERIDIAN_OWNER=""), \
                patch.object(scenario, "release_source", side_effect=lambda purpose:
                             nullcontext("a"*64 if purpose == "official" else None)), \
                patch.object(runner.isolation, "main", side_effect=InterruptedError) as queued:
            for mode, command, flags in (
                ("diagnostics", runner.main, ["--", "--ticks", str(scenario.FOCUSED_TICKS)]),
                ("batch", batch.main, ["--count", "2", "--ticks", "90"]),
                ("batch", batch.main, ["--purpose", "official", "--count", "20", "--ticks", "126000"]),
                ("verify-diagnostics", verify.main, ["--purpose", "official"]),
            ):
                with self.subTest(mode=mode), self.assertRaises(InterruptedError):
                    command(self.args + flags, mode=mode)
                self.assertEqual(queued.call_args.args[0][:4], ["--resource", "measure", "--wait", "1800"])
        self.assertFalse(self.root.exists())

    def test_resume_preserves_partial_and_refuses_worker_drift(self):
        self.interrupt = 2
        with self.assertRaises(KeyboardInterrupt):
            batch.main(self.args + ["--count", "2", "--ticks", "90"])
        self.assertEqual(runner.read(self.root / "progress.json")["completed"], 1)
        resume = self.args + ["--resume"]
        self.assertEqual(batch.main(resume), 0)
        self.assertEqual([str(p.relative_to(self.root)) for p in self.runs],
                         ["cases/000001/001", "cases/000002/001", "cases/000002/002"])
        self.assertTrue((self.runs[1] / "manifest.json").exists())
        self.assertFalse((self.runs[1] / "report.json").exists())
        self.worker.with_suffix(".dll").write_bytes(b"changed")
        with self.assertRaisesRegex(ValueError, "Worker changed"):
            batch.main(resume)

    def test_replay_failure_deduplication_and_retention(self):
        key = "cases/000001/001"
        self.analyze.return_value = [dict(case=key, signature=s) for s in ("a", "b")]
        self.interrupt = 3
        with self.assertRaises(KeyboardInterrupt):
            batch.main(self.args + ["--count", "2", "--ticks", "90", "--keep", "compact"])
        self.tick += 1
        self.assertEqual(batch.main(self.args + ["--resume"]), 1)
        self.assertEqual(runner.read(self.root / "replays.json"), {key: "replays/000001/002"})
        self.assertFalse(runner.read(self.runs[-1] / "report.json")["reproduced"])
        self.assertTrue((self.runs[0] / "checkpoints.jsonl").exists())
        with gzip.open(self.runs[1] / "checkpoints.jsonl.gz") as archive:
            self.assertEqual(archive.read(), b"{}\n" * 1024)
        self.assertEqual(batch.main(self.args + ["--resume"]), 1)
        self.assertEqual(len(self.runs), 4)

    def test_spare_replays_check_distinct_population_examples(self):
        def analyze(root, completed, reference, *, output):
            first, second, third = [str(p.relative_to(root)) for p in completed]
            runner.save(root / "collection.json", dict(
                openingOutliers=[dict(case=second), dict(case=second)],
                paired=dict(alerts=[dict(case=first, cases=[first, third])])))
            return [dict(case=first)]

        self.analyze.side_effect = analyze
        self.assertEqual(batch.main(self.args + ["--count", "3", "--ticks", "90"]), 0)
        self.assertEqual(len(self.runs), 6)
        self.assertEqual(len(runner.read(self.root / "replays.json")), 3)
        self.assertEqual(batch.main(self.args + ["--resume"]), 0)
        self.assertEqual(len(self.runs), 6)

    def test_incident_is_not_compacted(self):
        self.status = "incident"
        batch.main(self.args + ["--count", "1", "--ticks", "90", "--keep", "compact"])
        self.assertTrue((self.runs[0] / "checkpoints.jsonl").exists())


if __name__ == "__main__":
    unittest.main()
