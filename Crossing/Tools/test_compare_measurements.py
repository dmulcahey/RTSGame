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

    def test_mixed_watch_viewports_fail_before_timing(self):
        from test_watch import NATIVE
        for row in self.left + self.right:
            row.identity.update(kind="probe", viewport=list(NATIVE))
        self.assertEqual(pairs.compare(self.left, self.right, "assembly")["status"], "noise")
        self.right[-1].identity["viewport"] = list(pairs.stops.SIZE)
        with patch.object(pairs, "screen") as timing, self.assertRaisesRegex(
                pairs.feature_evidence.InvalidExperiment, "viewport") as failure:
            pairs.compare(self.left, self.right, "assembly")
        self.assertEqual(failure.exception.classification, "invalid comparison")
        timing.assert_not_called()

    def test_aliases_and_incomplete_repeats(self):
        for before, after in ((self.left, self.left), (self.left, self.right[:1]),
                             (self.left, [self.right[0]]*2), ([], [])):
            with self.assertRaises(ValueError):
                pairs.compare(before, after, "assembly")

    def test_approval_pins_both_results_and_cannot_hide_failed_checks(self):
        for row in self.left + self.right:
            row.outcomes = {"case.pixels": "unchanged"}
        self.right[0].outcomes["case.pixels"] = "changed"
        self.assertEqual(pairs.compare(self.left, self.right, "assembly")["status"], "failure")
        self.right[1].outcomes["case.pixels"] = "changed"
        rejected = pairs.compare(self.left, self.right, "assembly")
        self.assertEqual(rejected["status"], "failure")
        approval = dict(change=rejected["change"], reviewer="control", reason="synthetic intended outcome")
        self.assertEqual(pairs.compare(self.left, self.right, "assembly", approval)["status"], "intended")
        self.left[0].source += "stale"
        with self.assertRaisesRegex(ValueError, "Approval"):
            pairs.compare(self.left, self.right, "assembly", approval)
        self.right[0].failures.append("case")
        self.assertEqual(pairs.compare(self.left, self.right, "assembly", approval)["status"], "failure")

    def test_gameplay_authority_and_private_outcomes_cannot_be_approved_away(self):
        for key in ("case.simulation", "case.gameplay", "case.outcome", "case.recorded"):
            for row in self.left + self.right:
                row.outcomes = {key: {"packet": "00", "events": 1}}
            for row in self.right:
                row.outcomes[key]["events"] = True  # JSON bool and integer must remain distinct.
            rejected = pairs.compare(self.left, self.right, "assembly")
            approval = dict(change=rejected["change"], reviewer="control", reason="unrelated approval")
            failed = pairs.compare(self.left, self.right, "assembly", approval)
            self.assertEqual(failed["classification"], "correctness failure")
            self.assertFalse(failed["promotable"])

    def _pin(self, name, content):
        raw = content if isinstance(content, bytes) else json.dumps(content).encode()
        (self.root / name).write_bytes(raw)
        return dict(path=name, sha256=pairs.sha(raw))

    def claim(self, expected, *, purpose="verify", metric="stepMs.p95", factor="assembly", **extra):
        # A synthetic check receipt has the actual dispatcher's layout and digests.
        result = pairs.compare(self.left, self.right, factor)
        provider = "Tools/test_compare_measurements.py"
        log = self._pin("check.log", f"comparison controls {result['verifier']}\nOK\n".encode())
        plan = self._pin("plan.json", dict(selected=[provider]))
        statuses = self._pin("results.json", {provider:dict(status=0, evidence="check.log", log=log["sha256"])})
        controls = self._pin("summary.json", dict(complete=True, failed=0, missing=[], plan=plan["sha256"],
                                                 results=statuses["sha256"]))
        dependencies = {k:self._pin(k, k.encode())["sha256"] for k in ("research", "finding", "retest")}
        request = dict(purpose=purpose, comparison=result["comparison"], metric=metric,
                       author="implementer", controls=controls, dependencies=dependencies, **extra)
        request["review"] = self._pin("review.json", dict(reviewer="independent", request=pairs.fingerprint(request),
            scope=result["scope"], findings="synthetic evidence", classification=expected))
        self._pin("claim.json", request)
        return self.root / "claim.json", result

    def trial(self, after):
        for i, row in enumerate(self.left + self.right):
            row.identity["kind"] = "scale"
            row.executed = dict(assembly=100)
            row.metrics = {"stepMs.p95":100 + i if i < 2 else after + i-2, "engineGpuMs.median":None}
            row.coverage = dict(stepMs=[100,100], engineGpuMs=[0,100])
            row.timing = dict(Stale=1, Missing=99)

    def test_controlled_scoped_decision_rejects_changed_evidence_and_zero_execution(self):
        self.trial(50)
        path, screen = self.claim("verified improvement")
        self.assertFalse(screen["promotable"])
        self.assertTrue(pairs.decide(path, screen)["promotable"])
        for child in ("check.log", "results.json", "review.json", "retest"):
            target = self.root / child
            saved = target.read_bytes()
            target.write_bytes(saved+b" ")
            with self.subTest(child=child), self.assertRaises(ValueError):
                pairs.decide(path, screen)
            target.write_bytes(saved)
        self.right[0].executed["assembly"] = 0
        with self.assertRaisesRegex(ValueError, "stale decision"):
            pairs.decide(path, pairs.compare(self.left, self.right, "assembly"))
        result = pairs.decide(*self.claim("verified improvement"))
        self.assertEqual(result["classification"], "inconclusive")
        self.assertFalse(result["promotable"])
        print("comparison controls " + screen["verifier"])

    def test_clocks_and_uncertainty_stay_scoped(self):
        self.trial(101)
        with self.assertRaisesRegex(ValueError, "scope"):
            pairs.decide(*self.claim("verified improvement", metric="presentation.p95"))
        gpu = pairs.decide(*self.claim("verified improvement", metric="engineGpuMs.median"))
        self.assertEqual(gpu["classification"], "invalid measurement")
        self.assertFalse(gpu["promotable"])
        self.assertEqual(pairs.gpu_status(dict(Missing=12))["classification"], "inconclusive")
        self.assertIsNone(pairs.gpu_status(dict(Consistent=21)))
        match = pairs.decide(*self.claim("equivalent within measured uncertainty"))
        self.assertFalse(match["promotable"])
        self.right[0].metrics["stepMs.p95"] = 85
        self.assertEqual(pairs.decide(*self.claim("verified improvement"))["classification"], "inconclusive")
        self.right[0].coverage["stepMs"] = [89,100]
        self.assertIn("coverage", pairs.decide(*self.claim("verified improvement"))["reason"])

    def test_rejection_needs_diagnosis_retest_and_research(self):
        self.trial(150)
        reasons = {k:"synthetic finding" for k in ("technique", "benefit", "requirements", "implementation",
            "setup", "activation", "failure", "rootCause", "alternatives", "correction", "retest",
            "remainingDisadvantage", "scope", "reopen")}
        reasons.update(research="research", causeEvidence="finding", retestEvidence="retest")
        expected = "verified regression"
        result = pairs.decide(*self.claim(expected, purpose="reject", diagnosis=reasons))
        self.assertTrue(result["rejectable"])
        self.assertFalse(result["promotable"])
        for change in (dict(rootCause="unknown"), dict(research="missing"), dict(retest="")):
            with self.subTest(change=change), self.assertRaisesRegex(ValueError, "Rejection"):
                pairs.decide(*self.claim(expected, purpose="reject", diagnosis=dict(reasons, **change)))
        self.trial(50)
        with self.assertRaisesRegex(ValueError, "Rejection"):
            pairs.decide(*self.claim(expected, purpose="reject", diagnosis=reasons))

    def test_fixture_and_exploration_status(self):
        self.assertEqual(pairs.scenario_failure("Scenario failed. Start 3 at (24, 7). Invalid HQ"), "invalid fixture")
        self.assertEqual(pairs.scenario_failure("Scenario failed. HQ disappeared"), "invalid experiment")
        result = pairs.compare(self.left, self.right, "assembly")
        request = dict(purpose="explore", comparison=result["comparison"])
        path = self.root / "query.json"
        self._pin(path.name, request)
        with self.assertRaisesRegex(ValueError, "objective"):
            pairs.decide(path, result)
        self._pin(path.name, dict(request, question="Does the arm run?", objective="Find first executed frame"))
        self.assertFalse(pairs.decide(path, result)["promotable"])

    def live_case(self, index, *, lobby=False, profile="fixed", opening=None, walkers=None, overrides=None,
                  movement=False):
        # Reuse Watch's synthetic process boundary, all raw checks and the actual
        # invocation/analysis writers. Each entry is a separate measured launch.
        import test_watch
        import watch
        fixture = test_watch.WorkloadTests()
        fixture.setUp()
        self.addCleanup(fixture.doCleanups)
        if movement:
            fixture.movement_reference(fixture.maximum)
        else:
            fixture.reference(fixture.maximum, ticks=60)
        args = fixture.stage("all", "--configuration", profile)
        root = fixture.folder
        if lobby:
            root = fixture.folder.parent/"lobby"
            root.mkdir()
            for name in ("frames.csv", "memory.csv", "cycle-0.rcm", "cycle-1.rcm"):
                (root/name).write_bytes((fixture.folder/name).read_bytes())
            args = watch.parse_case(["--output", str(root), "--lobby", "--configuration", profile,
                                     "--cycles", "1", "--ticks", "61", "--seed", "17", "--starts", "0"])
            count, limit = watch.stops.participant_limits()
            test_watch.live_capture(root, args, f"board=1234ABCD stamp=000000001234ABCD pov=-1 rules=5678CDEF seats={count} "
                f"paired=True draw={limit+1} lobby=True speedTenths=10 rate=30 warmupTicks=61 "
                "survey=13 west=FarShore starts=0 seed=17 compact=0")
            packets = [f"{i:064X}" for i in range(count)]
            (root/"seats.csv").write_text("cycle,tick,winner,seat,hash\n" +
                "".join(f"{c},61,-1,{i},{p}\n" for c in (0,1) for i,p in enumerate(packets)))
            (root/"ordinary.csv").write_text(
                "cycle,startTick,endTick,applied,winner,pov,speedTenths,staged,controller,decisions,controllers,seed,"
                "rolledSeed,requested,starts,west,board,surveyStamp,survey,rules,finalFingerprint,fullHash,seatHashes,recordingSha256,population\n" +
                "".join(f"{c},0,61,12,-1,-1,10,False,Watch,4,8,17,18,0,0,FarShore,1234ABCD,000000001234ABCD,13,5678CDEF,"
                        f"{'A'*64},{'B'*64},{'|'.join(packets)},{watch.digest(root/f'cycle-{c}.rcm')},"
                        f"{watch.population_row(test_watch.population_fixture(count, 61))}\n"
                        for c in (0,1)))
        build = "a" if index < 2 else "b"
        card = root/"player.txt"
        card.write_text(card.read_text().replace("Build", build*32))
        frames = root/"frames.csv"
        ms = (10, 11, 5, 6)[index]
        rows = list(csv.DictReader(frames.read_text().splitlines()))
        for row in rows:
            row["cpuMs"] = ms
            i = int(row["tick"])-1
            if i == 0 or opening and i <= 10:
                # Publish the same costly ten-tick batch before or after poll eight.
                row["tick"] = 11 if opening and i >= opening else 1
                if i == opening:
                    row.update(workerStepMs=100, publishMs=102.6)
                else:
                    row.update(workerStepMs=0, workerReportMs=0, publishMs=0, workerQueueMs=0, readyToPollMs=0)
                    row.update(dict.fromkeys(watch.ALLOCATION_FIELDS, -1))
        with frames.open("w") as stream:
            writer = csv.DictWriter(stream, rows[0])
            writer.writeheader()
            writer.writerows(rows)
        if walkers is not None:
            for cycle, snapshot in enumerate(walkers):
                (root/f"walkers-{cycle}.json").write_text(json.dumps(snapshot))
        if overrides:
            invocation = root/"invocation.json"
            info = json.loads(invocation.read_bytes())
            info["environment"].update(overrides)
            invocation.write_text(json.dumps(info))
        path = watch.save_summary(root, watch.live_result(root, args, build*64))
        job = dict(resource="measure", result=0, limit=1, workers=None, started_s=10*index, ended_s=10*index+6,
                   run_s=6, reason="admitted")
        (root.parent/"run.log").write_text("watch-start no blockers\nwatch-exit no blockers\nMERIDIAN_JOB " +
                                          json.dumps(job) + "\n" + str(path) + "\n")
        return path

    def test_worker_and_publication_costs_include_the_first_batch_on_either_side_of_load(self):
        early, late = [pairs.load(self.live_case(i, opening=cut)) for i,cut in ((0,7), (2,10))]
        for row in (early, late):
            self.assertAlmostEqual(row.metrics["workerMsPerTick.mean"], (100+50*.4)/60)
            self.assertAlmostEqual(row.metrics["msPerView.mean"], 2000/51)
            self.assertEqual(row.coverage["cpuMs"], [53,53])
            self.assertEqual(row.coverage["workerMsPerTick"], [60,60])
            sample, = row.observations["pacing"]
            self.assertAlmostEqual(sample["observed"]["achievedX"], 1)
            self.assertEqual(sample["firstPublication"]["ticks"], 10)
        self.assertNotEqual(early.observations["pacing"][0]["postLoad"]["achievedX"],
                            late.observations["pacing"][0]["postLoad"]["achievedX"])

    def test_startup_clock_tick_and_publication_integrity(self):
        path = self.live_case(0, opening=7)
        rows = list(csv.DictReader((path.parent/"frames.csv").read_text().splitlines()))
        cycle = [r for r in rows if r["cycle"]=="1"]
        for i, key, value in ((0,"tick",0),(0,"workerStepMs",1),(2,"workerStepMs",1),(2,"tick",0),
                              (7,"workerStepMs",-1),(7,"publishMs",0),(3,"wallSeconds","nan"),
                              (3,"wallSeconds",cycle[2]["wallSeconds"]),(5,"rendered",0),(1,"contacts",-1)):
            with self.subTest(i=i,key=key), patch.dict(cycle[i], {key:value}), self.assertRaises(ValueError):
                pairs.live_metrics(rows, json.loads(path.read_bytes())["cycles"], 30)

    def test_live_workload_decision_rereads_actual_profiles_and_intervals(self):
        paths = [self.live_case(i, profile="defaults") for i in range(4)]
        arguments = ["--baseline", *map(str, paths[:2]), "--candidate", *map(str, paths[2:]), "--factor", "player"]
        screen = pairs.run(arguments)
        self.assertEqual((screen["status"], screen["scope"]), ("improvement","live"))
        self.assertEqual(screen["workloadKind"], "active-roster")
        self.assertAlmostEqual(screen["metrics"]["msPerView.mean"]["candidate"], 1000/30)
        self.assertAlmostEqual(screen["metrics"]["workerMsPerTick.mean"]["candidate"], .4)
        rows = list(map(pairs.load, paths))
        self.left, self.right = rows[:2], rows[2:]
        request, _ = self.claim("verified improvement", factor="player", metric="cpuMs.mean", profile="defaults")
        self.assertTrue(pairs.run(arguments+["--decision", str(request)])["promotable"])
        new_profile = json.loads(request.read_bytes())
        self._pin(request.name, dict(new_profile, profile="fixed"))
        with self.assertRaisesRegex(ValueError, "profile"):
            pairs.run(arguments+["--decision", str(request)])
        for key in ("machine", "configuration", "render", "walkers", "profile"):
            with self.subTest(key=key), patch.dict(self.right[0].identity, {key:"drift"}), \
                    self.assertRaisesRegex(ValueError, "Changed fixed input"):
                pairs.compare(self.left, self.right, "player")
        self.right[0].observations["interval"] = self.left[1].observations["interval"]
        with self.assertRaisesRegex(ValueError, "Overlapping"):
            pairs.compare(self.left, self.right, "player")

    def test_compare_movement_only_with_the_same_proven_workload(self):
        import watch_defaults
        paths = [self.live_case(i, movement=True) for i in range(4)]
        rows = list(map(pairs.load, paths))
        left, right = rows[:2], rows[2:]
        screen = pairs.compare(left, right, "player")
        self.assertEqual((screen["workloadKind"], screen["functional"]), ("movement", "matched"))
        self.assertEqual(left[0].outcomes["movement"]["distanceMm"], 400000)
        with patch.dict(right[0].outcomes["movement"], distanceMm=399999):
            self.assertEqual(pairs.compare(left, right, "player")["status"], "failure")
        ai = self.live_case(3)
        with self.assertRaisesRegex(ValueError, "Changed fixed input"):
            pairs.compare(left, [right[0], pairs.load(ai)], "player")
        defaults = self.live_case(1, profile="defaults", movement=True)
        pair = watch_defaults.compare(paths[0].parent, defaults.parent)
        self.assertEqual(pair["defaults"]["workloadKind"], "movement")
        self.assertEqual(pair["fixed"]["movement"], left[0].outcomes["movement"])
        with self.assertRaisesRegex(ValueError, "Different Watch input"):
            watch_defaults.compare(self.live_case(0).parent, defaults.parent)
        # A matching saved summary and digest cannot replace the player proof.
        log = paths[0].parent / "unity.log"
        log.write_text(log.read_text().replace("400,20,50", "400,20,49"))
        with self.assertRaisesRegex(ValueError, "movement proof"):
            pairs.load(paths[0])

    def test_live_walker_upload_factor_requires_measured_execution_and_no_other_override(self):
        from test_watch import walker_snapshot
        import watch_defaults
        import watch_graphics
        def arm(index, mode, observed=None, patched=False, **other):
            rows = [dict(walker_snapshot(n, i), UploadStrategy=observed or mode.title())
                    for i, n in enumerate((2, 62), 1)]
            if mode == "merge":
                rows[1].update(MergedRanges=1, MergeExtraBytes=64, NativeDirtyRows=247,
                               NativeSelections=256, NativeRows=512, DensePublishes=61, SparsePublishes=1)
            if patched:
                rows[1].update(NativeSelections=756, NativeRows=1512, DensePublishes=61, SparsePublishes=1,
                               DirtyRanges=63, SweepCalls=63, BytesUploaded=15888, SweepBytes=15888,
                               PatchDispatches=1, PatchObserved=1, PatchCompletedPages=1, PatchObservedTicks=8,
                               PatchRows=4, PatchCopyBytes=272, PatchIndexBytes=16, PatchTicks=2)
            return self.live_case(index, walkers=rows, overrides={watch_graphics.UPLOAD_KEY:mode, **other})
        direct = arm(0, "direct")
        a, b = pairs.load(direct), pairs.load(arm(1, "merge"))
        proof = pairs.compare([a], [b], "walkerUpload")
        self.assertEqual(proof["executions"], [60, 1])
        self.assertEqual(proof["values"], ["direct", "merge"])
        scatter = pairs.load(arm(1, "scatter", patched=True))
        self.assertEqual(pairs.compare([a], [scatter], "walkerUpload")["executions"], [60, 1])
        pairs.compare([a], [pairs.load(arm(1, "direct"))], "repeat")
        with self.assertRaisesRegex(ValueError, "factor"):
            pairs.compare([a], [b], "repeat")
        with self.assertRaisesRegex(ValueError, "execution"):
            pairs.compare([a], [pairs.load(arm(1, "scatter"))], "walkerUpload")
        with self.assertRaisesRegex(ValueError, "diagnostic"):
            watch_defaults.retained(direct.parent)
        with self.assertRaisesRegex(ValueError, "diagnostic"):
            pairs.load(arm(1, "direct", CROSSING_GPU_TAGS="0"))
        with self.assertRaisesRegex(ValueError, "mode mismatch"):
            arm(0, "direct", observed="Scatter")
        with self.assertRaisesRegex(ValueError, "upload mode"):
            arm(0, "unknown")

    def test_live_walkers_compare_measured_path_and_retain_busy_costs(self):
        from test_watch import walker_snapshot as walker
        left = pairs.load(self.live_case(0, walkers=[walker(0, 0), walker(60, 1)]))
        right = pairs.load(self.live_case(2, walkers=[walker(50, 2, 10), walker(109, 35, 11)]))
        screen = pairs.compare([left], [right], "player")
        self.assertEqual(left.identity["walkers"], ["active"])
        seen = screen["observations"][1]
        self.assertEqual(seen["walkerWarmup"]["Busy"], 10)
        self.assertEqual(seen["executions"]["walkerSnapshots"][-1]["Fallbacks"], 11)
        cycle, = seen["walkerCycles"]
        self.assertEqual((cycle["Frames"], cycle["Busy"], cycle["Fallbacks"]), (59, 1, 1))
        self.assertEqual((cycle["Enrolled"], cycle["Dispatches"], cycle["Commands"]), (236, 177, 354))
        self.assertEqual(cycle["lastSubmission"], dict(Session=35, Sequence=109))
        self.assertAlmostEqual(cycle["busyFraction"], 1/60)
        warm = walker(50, 2)
        with self.assertRaisesRegex(ValueError, "Missing measured walker activation"):
            pairs.load(self.live_case(0, walkers=[warm, warm]))
        with self.assertRaisesRegex(ValueError, "Unexplained walker fallback"):
            pairs.load(self.live_case(0, walkers=[warm, dict(walker(109, 35), Fallbacks=1)]))

    def test_production_completion_receipts_survive_live_and_saved_checks(self):
        import watch
        from test_watch import walker_snapshot
        before = walker_snapshot(50, 2, busy=10)
        after = walker_snapshot(109, 35, busy=11)
        # One tail invalidated and resealed. Other markers can be issued
        # after the end-of-frame callback. Only 40 of 60 came from tails.
        delayed = dict(after, TailMarkers=90, LateInvalidations=1, PageMarkers=110, Readbacks=110, BytesRead=440)
        path = self.live_case(0, walkers=[before, delayed])
        folder = path.parent
        summary = json.loads(path.read_bytes())
        args = SimpleNamespace(**json.loads((folder/"case.json").read_bytes()))
        keys = ("PageMarkers", "TailMarkers", "LateInvalidations", "Readbacks", "Fences", "BytesRead")
        delta = summary["cycles"][0]["walkers"]["delta"]
        self.assertEqual(tuple(delta[k] for k in keys), (60, 40, 1, 60, 0, 240))
        self.assertEqual(pairs.load(path).identity["walkers"], ["active"])
        fence = [dict(row, Fences=row["PageMarkers"], Readbacks=0, BytesRead=0) for row in (before, after)]
        self.assertEqual(pairs.load(self.live_case(1, walkers=fence)).identity["walkers"], ["active"])

        # A false cumulative offset can vanish on subtraction, and a
        # plausible cumulative count can still overstate this interval.
        bad = [(dict(before, PageMarkers=51), dict(after, PageMarkers=110)),
               (dict(before, BytesRead=204), dict(after, BytesRead=440)),
               (dict(before, TailMarkers=30), after),
               (before, dict(after, LateInvalidations=1)),
               (before, dict(delayed, TailMarkers=50)),
               (before, dict(after, Witnesses=1)),
               (before, dict(after, PageMarkers=49)),
               (before, dict(after, BytesRead=200)),
               (before, dict(after, TailMarkers=110)),
               (before, dict(after, LateInvalidations=110))]
        for key in keys:
            bad.append(tuple({k:v for k,v in row.items() if k!=key} for row in (before, after)))
        for index, pair in enumerate(bad):
            for i, row in enumerate(pair):
                (folder/f"walkers-{i}.json").write_text(json.dumps(row))
            with self.subTest(live=index), self.assertRaisesRegex(ValueError, "walker (completion|marker)|residency"):
                watch.live_result(folder, args, summary["playerSha256"])
            with self.subTest(saved=index), self.assertRaisesRegex(ValueError, "walker (completion|marker)|residency"):
                pairs.load(path)

    def test_walkers_reject_unbound_inconsistent_and_stale_receipts_even_after_a_valid_cycle(self):
        from test_watch import walker_snapshot as walker
        first, second, last = walker(2, 1), walker(4, 2), walker(6, 3)
        samples = [dict(cycle=i, actorPolls=3, contactRows=12) for i in (1, 2)]
        def check(final, *, bad_pin=False, bad_summary=False):
            files, saved = {}, []
            for i, row in enumerate((first, second, final)):
                name = f"walkers-{i}.json"
                raw = json.dumps(row).encode()
                (self.root/name).write_bytes(raw)
                files[name] = pairs.sha(raw)
                saved.append(pairs.pick(row, ("Dispatches", "Commands", "Fallbacks")))
            if bad_pin:
                (self.root/name).write_bytes(raw + b" ")
            if bad_summary:
                saved[-1]["Commands"] += 1
            return pairs.live_walkers(self.root, dict(files=files), saved, samples)[1]
        self.assertEqual([c["Frames"] for c in check(last)], [2, 2])
        with self.assertRaisesRegex(ValueError, "Changed walker receipt"):
            check(last, bad_pin=True)
        with self.assertRaisesRegex(ValueError, "inconsistent"):
            check(last, bad_summary=True)
        for row, error in (
            (second, "Missing measured"), (first, "backwards"), (dict(last, Enrolled=15), "backwards"),
            (dict(last, Busy=True), "inconsistent"), (dict(last, Frames=6.0), "inconsistent"),
            (dict(last, Sequence=2**64), "inconsistent"), (dict(last, Commands=2**63), "inconsistent"),
            ({k:v for k,v in last.items() if k != "Busy"}, "inconsistent"),
            (dict(last, Session=2), "Stale"), (dict(last, Sequence=5), "Stale"),
            (dict(last, Busy=1), "Unexplained"), (dict(last, Mode="reference"), "submission path"),
            (dict(last, Frames=4), "without a frame"), (dict(last, Enrolled=16), "Contradictory"),
            (dict(last, Dispatches=17), "Contradictory"), (dict(last, Commands=25), "Contradictory"),
            (dict(last, Dispatches=39), "Contradictory"), (dict(last, Commands=90), "Contradictory"),
            (walker(6, 3, 2), "exceeds recorded"), (dict(last, Enrolled=29), "exceeds recorded"),
        ):
            with self.subTest(row=row), self.assertRaisesRegex(ValueError, error):
                check(row)
        # Three active families, one with a fourth tier. Prove both lenses
        # and reject a missing bin pair even inside the old broad range.
        expanded = walker(6, 3)
        for family in expanded["Families"]:
            if family["Id"] == "WorkerCU":
                family.update(Mirror=2, Rows=20)
            elif family["Id"] in ("HeavyFS", "WalkerCU"):
                family.update(Primary=2, Mirror=2, Rows=2, Levels=4 if family["Id"] == "WalkerCU" else 3)
        expanded.update(Dispatches=12+3*12, Commands=24+2*4*(3+3+4))
        result = check(expanded)[-1]
        self.assertEqual(result["families"]["WalkerCU"], dict(Primary=2, Mirror=2, Rows=2,
                         RedrawPrimary=0, RedrawMirror=0, RedrawRows=0))
        for bad in (dict(expanded, Commands=expanded["Commands"]-2),
                    dict(expanded, Dispatches=expanded["Dispatches"]-3),
                    dict(expanded, Families=expanded["Families"][:-1]),
                    dict(expanded, Families=[expanded["Families"][0], *expanded["Families"][:-1]]),
                    dict(expanded, Families=[dict(expanded["Families"][0], Mirror=3), *expanded["Families"][1:]])):
            with self.assertRaisesRegex(ValueError, "walker family"):
                check(bad)

        # One generation, both lenses and one held read of those exact bins.
        # Preserve two submissions without claiming another compute pass.
        held = dict(walker(6, 3), RedrawFrames=1, RedrawRows=4, RetainedInputFrames=1,
                    RetainedInputRows=4, RetainedSelections=4, RetainedPoses=4,
                    RepeatedFrames=1, RepeatedSelections=4, RepeatedEnrolled=4,
                    RepeatedStablePublishes=2, RepeatedInversesReused=4, StablePublishes=7,
                    SharedPublishes=2, SharedInputBytes=4*(288+64), NativeDirtyRows=20,
                    DensePublishes=5, DirtyRanges=5, BytesCopied=1280, BytesUploaded=1280,
                    SweepCalls=5, SweepBytes=1280)
        family = held["Families"][0]
        family.update(Mirror=2, RedrawPrimary=1, RedrawMirror=1, RedrawRows=4)
        cycle = check(held)[-1]
        self.assertEqual((cycle["Frames"], cycle["RedrawFrames"], cycle["RedrawRows"],
                          cycle["Dispatches"], cycle["Commands"], cycle["Busy"]), (2, 1, 4, 6, 12, 0))
        self.assertEqual(cycle["families"]["WorkerCU"], dict(Primary=2, Mirror=2, Rows=8,
                         RedrawPrimary=1, RedrawMirror=1, RedrawRows=4))
        # A prior drained cycle cannot provide missing partners. Keep the
        # generated command totals valid while changing the second read.
        lost_lens = dict(held, Families=[dict(family, Mirror=1, RedrawMirror=0), *held["Families"][1:]])
        lost_row = dict(held, RedrawRows=3, RetainedInputRows=3, RetainedSelections=3, RetainedPoses=3,
                        RepeatedEnrolled=3, RepeatedSelections=3, RepeatedInversesReused=3,
                        SharedInputBytes=3*(288+64),
                        Families=[dict(family, RedrawRows=3), *held["Families"][1:]])
        split_lens = dict(held, Dispatches=21, Commands=42, Families=[
            dict(family, Rows=20, RedrawRows=2),
            dict(held["Families"][1], Levels=3, Primary=2, Rows=4, RedrawPrimary=1, RedrawRows=2),
            *held["Families"][2:]])
        for bad in (lost_lens, lost_row, split_lens):
            with self.assertRaisesRegex(ValueError, "walker family"):
                check(bad)
        for bad in (dict(held, RedrawFrames=0), dict(held, RedrawRows=3), dict(held, Commands=48),
                    dict(held, Dispatches=24), dict(held, Fences=1), dict(held, SharedPublishes=1),
                    dict(held, SharedInputBytes=4*288), dict(held, RetainedInputFrames=0, RetainedInputRows=0),
                    *[dict(held, Families=[bad_family,*held["Families"][1:]]) for bad_family in (
                        dict(family, RedrawMirror=0), dict(family, RedrawPrimary=0), dict(family, RedrawRows=3),
                        {k:v for k,v in family.items() if k != "RedrawMirror"})]):
            with self.assertRaises(ValueError):
                check(bad)

        # No contacts means no walker opportunity. A previous active cycle
        # must neither prove fresh work nor force activity on this empty one.
        samples[-1].update(actorPolls=0, contactRows=0)
        empty = check(second)[-1]
        self.assertEqual(empty["path"], "no-contacts")
        self.assertIsNone(empty["lastSubmission"])
        self.assertIsNone(empty["busyFraction"])
        with self.assertRaisesRegex(ValueError, "exceeds recorded"):
            check(last)

    def test_live_rejects_a_diagnostic_even_with_a_consistent_summary(self):
        import argparse
        import watch
        path = self.live_case(0)
        invocation = path.parent/"invocation.json"
        config = json.loads(invocation.read_bytes())
        config["environment"]["CROSSING_GPU_TAGS"] = "0"
        invocation.write_text(json.dumps(config))
        args = argparse.Namespace(**json.loads((path.parent/"case.json").read_bytes()))
        watch.save_summary(path.parent, watch.live_result(path.parent, args, "a"*64))
        with self.assertRaisesRegex(ValueError, "diagnostic"):
            pairs.load(path)

    def test_live_lobby_requires_matched_seats_measurement_log_and_frames(self):
        left, right = self.live_case(0, lobby=True), self.live_case(2, lobby=True)
        a,b = pairs.load(left), pairs.load(right)
        self.assertEqual(pairs.compare([a],[b],"player")["status"], "missing")
        with self.assertRaisesRegex(ValueError, "Aliased"):
            pairs.compare([a], [pairs.load(left)], "player")
        for file in ("frames.csv", "ordinary.csv", "cycle-1.rcm", "seats.csv", "walkers-0.json", "walkers-1.json",
                     "invocation.json", "summary.json",
                     "../run.log"):
            target = right.parent/file
            saved = target.read_bytes()
            target.write_bytes(saved.replace(b"measure", b"shared") if file=="../run.log" else saved+b" ")
            with self.subTest(file=file), self.assertRaises((ValueError, KeyError)):
                pairs.load(right)
            target.write_bytes(saved)
        b.outcomes["seats"][-1]["hash"] = "A"*64
        self.assertEqual(pairs.compare([a],[b],"player")["classification"],"correctness failure")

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

    def test_capture_uses_verified_frames_and_identity_without_mutating_them(self):
        from test_watch_stops import StopTests
        fixture = StopTests()
        fixture.setUp()
        self.addCleanup(fixture.doCleanups)
        fixture.stored_experiment()
        folder, source = fixture.out, fixture.source
        baseline = pairs.capture(folder, source, "west")
        metadata, identity = folder/"frames.jsonl", folder/"identity.json"
        original_metadata, original_identity = metadata.read_bytes(), identity.read_bytes()
        substituted_rows = [json.loads(line) for line in original_metadata.splitlines()]
        substituted_rows[0]["pixelsSha256"] = "b"*64
        substituted_identity = json.loads(original_identity)
        substituted_identity["inputs"]["Assembly-CSharp.dll"] = "c"*64
        verified = []
        recheck_capture = pairs.stops.recheck_capture

        def recheck_capture_then_change(*args):
            result = recheck_capture(*args)
            verified.append(result[3])
            metadata.write_text("".join(json.dumps(row)+"\n" for row in substituted_rows))
            identity.write_bytes(pairs.stops.canonical(substituted_identity))
            return result

        def recheck_then_change(*args):
            return recheck_capture_then_change(*args)[0]

        with patch.object(pairs.stops, "recheck_capture", side_effect=recheck_capture_then_change), \
                patch.object(pairs.stops, "recheck", side_effect=recheck_then_change):
            self.assertEqual(pairs.capture(folder, source, "west"), baseline)
        self.assertEqual(verified, [json.loads(original_identity)])
        with self.assertRaisesRegex(ValueError, "Changed Watch summary or capture identity"):
            pairs.capture(folder, source, "west")
        identity.write_bytes(original_identity)
        with self.assertRaisesRegex(ValueError, "stale or blank readback"):
            pairs.capture(folder, source, "west")
        metadata.write_bytes(original_metadata)
        self.assertEqual(pairs.capture(folder, source, "west"), baseline)

    def test_timed_shot_rejects_callbacks_anywhere_in_the_sequence(self):
        import watch_stops as stops
        # The selected shot itself has no subject and no profiler.
        armed = dict(name="earlier", actor=3, drawTargets=1, drawCallbacks=1, parts=[])
        shot = dict(name="shot", actor=0, drawTargets=0, drawCallbacks=1, parts=[])
        for report in (stops.draw_witnesses([armed,shot], True),
                       stops.draw_witnesses([dict(shot,drawCallbacks=0)], True), None):
            with self.subTest(witnesses=report), self.assertRaisesRegex(ValueError, 'without draw witnesses'):
                pairs.window(self.root, "shot", dict(instrumented=False), shot, witnesses=report)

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
            return pairs.window(self.root, "shot", samples, obs,
                                witnesses=dict(requested=False, installations=0, status="unrequested"))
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
            path.write_text(json.dumps(dict(schema=pairs.scenario.BATCH_SCHEMA, complete=True, requested=1,
                results=[row], workload=pairs.scenario.workload([row]), firstFailure=None,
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
