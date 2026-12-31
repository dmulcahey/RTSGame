"""Adverse controls for the checkout result join without launching an Editor."""

from copy import deepcopy
import json
from pathlib import Path
from tempfile import TemporaryDirectory
import unittest

import checkout_checks as checkout
from checkout_checks import checks, workspace


class Dispatch(unittest.TestCase):
    def setUp(self):
        scratch = TemporaryDirectory()
        self.addCleanup(scratch.cleanup)
        self.root = Path(scratch.name).resolve()
        self.folder = self.root / "out"
        self.folder.mkdir()
        source = self.root / "Crossing/Tools/test_guard.py"
        source.parent.mkdir(parents=True)
        source.write_bytes(b"# fixed tracked fixture\n")
        (self.root / workspace.SEAL).write_bytes(b"fixed candidate seal")
        self.key = "Tools/test_guard.py"
        self.log = self.folder / "check.log"
        self.expected = dict(profile="targeted", purpose="local", build="build", assembly="assembly",
                             workspace=workspace.sha(self.root / workspace.SEAL), invocation=str(self.folder),
                             selected=[self.key], inventory={self.key: {"provider": "python"}},
                             pythonCases={self.key: ["test_guard.Guard.test_actual"]})
        self.digest = workspace.sha(source)
        self.cases = self.expected["pythonCases"][self.key]
        self.seal = {"files": {"Crossing/" + self.key: self.digest}}

    def outcomes(self, *, marker=True, status="passed", omitted=False, duplicate=False, digest=None):
        report = dict(provider=self.key, sha256=digest or self.digest, declared=self.cases,
                      executed=self.cases, results=[dict(id=self.cases[0], status=status)])
        self.log.write_text(checks.UNIT_RESULTS + json.dumps(report) + "\n"
                            + (checks.UNIT_COMPLETED + self.digest + "\n" if marker else ""))
        plan = self.folder / "plan.json"
        plan.write_text(json.dumps(self.expected))
        result = dict(status=0, log=workspace.sha(self.log), evidence=str(self.log), python=report)
        body = json.dumps({self.key: result}) if not omitted else "{}"
        if duplicate:
            body = "{" + body[1:-1] + "," + body[1:-1] + "}"
        rows = self.folder / "results.json"
        rows.write_text(body)
        (self.folder / "summary.json").write_text(json.dumps(dict(
            plan=workspace.sha(plan), results=workspace.sha(rows),
            complete=True, requested=1, passed=1, failed=0, missing=[], blocker=None)))

    def verify(self):
        return checkout.verify_dispatch(self.folder, self.expected, self.root, self.seal)

    def test_managed_case_contract_survives_provider_dispatch(self):
        catalogue = checkout.record(Path(checkout.__file__).with_name("checkout_inventory.json"))
        items = catalogue["inventory"]
        _, _, _, reviewed = checkout.inventory(catalogue, items)
        self.assertEqual((reviewed["reviewed"], reviewed["eligibleCandidates"], reviewed["shortDirect"]),
                         (79, 34, 45))
        self.assertEqual((reviewed["exactSelectorAndPredicates"], reviewed["wholeSelectorOnly"],
                          reviewed["unboundChildren"], reviewed["allDueResolved"]), (6, 7, 66, False))
        # Even if discovery and the worker both omit the same case the checkout must refuse.
        for provider, samples in {
            "RIDGE_SCENARIOS": ("NetworkChecks.DeadPosition", "DuelChecks.CrewChecks", "RetakeChecks.RETAKE_PRESSURE"),
            "RIDGE_MANAGED": ("DuelChecks.WatchParity", "DuelChecks.MagazineChecks", "RetakeChecks.RETAKE_PRESSURE"),
            "RIDGE_ROLES": ("DuelChecks.TacticalTargets", "DuelChecks.TacticalCrew", "DuelChecks.TacticalVolley",
                            "DuelChecks.DecisionOrder", "DuelChecks.RaidRecovery"),
            "SCENARIOS": ("Scenario.SituationChecks", "DuelChecks.PendingGestureChecks",
                          "DuelChecks.QueuedIntentBoundary", "DuelChecks.RecordingChecks"),
            "RETAKE": ("RetakeChecks.CONTEST_SECOND", "RetakeChecks.RETAKE_RACE", "RetakeChecks.RETAKE_PRESSURE",
                       "RetakeChecks.REFIT_FIRST_INTERRUPTED", "RetakeChecks.REFIT_SECOND_COMMITTED"),
        }.items():
            jobs = [dict(suite=suite, key=f"{suite}.{name}") for _, suite, owner, *_ in catalogue["managedRoutes"]
                    if suite == provider for name in
                    catalogue["managedProbeChildren"].get(owner, [owner])]
            counts = {"RIDGE_SCENARIOS": 65, "RIDGE_MANAGED": 70, "RIDGE_ROLES": 26}
            if provider in counts:
                self.assertEqual(len(jobs), counts[provider])
                parent = "DuelChecks.TacticalIntegration" if provider == "RIDGE_ROLES" else "DuelChecks.RidgeFocus"
                children = catalogue["managedProbeChildren"][parent]
                for bad in ([], children[:-1], children + [children[0]], children + [parent],
                            children + ["DuelChecks.WatchParity"], children + [None]):
                    damaged = deepcopy(catalogue)
                    damaged["managedProbeChildren"][parent] = bad
                    with self.assertRaisesRegex(ValueError, "Recorded scenario cases"):
                        checkout.scenario.verify_recorded_cases(jobs, damaged, provider)
            checkout.scenario.verify_recorded_cases(jobs[::-1], catalogue, provider)
            for missing in samples:
                others = [job for job in jobs if job["key"] != provider + "." + missing]
                self.assertEqual(len(others), len(jobs) - 1)
                for bad in (others, others + [others[0]], others + [dict(suite=provider, key=provider + ".Other")],
                            others + [dict(suite="OTHER", key=provider + "." + missing)]):
                    with self.assertRaisesRegex(ValueError, "Recorded scenario cases"):
                        checkout.scenario.verify_recorded_cases(bad, catalogue, provider)
        first = next(row for row in catalogue["managedRoutes"] if row[1] == "DUEL_MANAGED")
        for fault in ("omit", "duplicate", "reclassify"):
            with self.subTest(fault=fault):
                candidate = deepcopy(catalogue)
                routes = candidate["managedRoutes"]
                if fault == "omit":
                    routes.remove(first)
                elif fault == "duplicate":
                    routes.append(first)
                else:
                    next(row for row in routes if row[4] == "ordinary")[4] = "signed-installed-operation"
                with self.assertRaisesRegex(ValueError, "managed case"):
                    checkout.inventory(candidate, items)

        self.check_action_query_ticket_join(catalogue)
        self.check_reviewed_gameplay_bindings(catalogue, items)

    def check_reviewed_gameplay_bindings(self, catalogue, items):
        missing = deepcopy(catalogue)
        missing["reviewedGameplayDue"]["unbound"][0][1].pop()
        with self.assertRaisesRegex(ValueError, "Missing or reclassified reviewed gameplay case"):
            checkout.inventory(missing, items)

        duplicate = deepcopy(catalogue)
        eligible = duplicate["reviewedGameplayDue"]["unbound"][0][1]
        eligible[1] = eligible[0]
        with self.assertRaisesRegex(ValueError, "Duplicate or misbound original gameplay case"):
            checkout.inventory(duplicate, items)

        misbound = deepcopy(catalogue)
        seat_zero, seat_one = misbound["migratedManagedCases"][:2]
        seat_zero[4], seat_one[4] = seat_one[4], seat_zero[4]
        with self.assertRaisesRegex(ValueError, "Invalid assertion ownership"):
            checkout.inventory(misbound, items)

        predicates = deepcopy(catalogue)
        checks = predicates["migratedManagedCases"][0][5]
        checks.append(checks[0])
        with self.assertRaisesRegex(ValueError, "Invalid assertion ownership"):
            checkout.inventory(predicates, items)

    def check_action_query_ticket_join(self, catalogue):
        provider = "ACTION_QUERY"
        accepted = ("GatherWhileCarrying.Seat0", "GatherWhileCarrying.Seat1", "FreightFieldActions",
                    "ServiceFieldAction", "FellingQuery", "FormationQuery")
        args = ["suite", provider]
        names = {provider: {"host": False}}

        def verify(folder, selectors, *, duplicate=False):
            run = folder / "suites"
            row = dict(key=provider, args=args, inputs={})
            jobs, completed = [], {}
            for index, selector in enumerate(selectors):
                key = f"{provider}.{selector}"
                ticket = checkout.scenario.fingerprint([key, index])
                jobs.append(dict(key=key, suite=provider, ticket=ticket, command=["--suite-jobs", provider]))
                log = run / provider / "parts" / key / "output.log"
                log.parent.mkdir(parents=True)
                log.write_text(f"PASS {selector}\nFAMILY {key} passed elapsed_us=12\n"
                               f"STAGE verified {key} {ticket}\n")
                evidence, _, _ = checkout.scenario.case_log(log)
                completed[ticket] = dict(row, **evidence, native=False, status=0, output=str(log), ticket=ticket,
                                         started=0, ended=1, timing={},
                                         simulation=checkout.scenario.simulation(log.parent, False, []))
            item = (None, row, run, None, names, {}, args)
            outcome = checkout.scenario.joined_family(item, jobs, completed).row
            issued = jobs[:-1] + [jobs[0]] if duplicate else jobs
            receipt = run / "receipt.json"
            receipt.write_text(json.dumps(dict(complete=True, purpose="local", families={provider: issued},
                                               results=[outcome])))
            (folder / "summary.json").write_text(json.dumps(dict(suiteReceipt=workspace.sha(receipt))))
            results = {provider: dict(log=outcome["log"])}
            return checkout.verify_non_suite(folder, results, {}, {}, catalogue)

        self.assertEqual(verify(self.folder / "action-complete", accepted), {})
        self.assertEqual(verify(self.folder / "action-reordered", accepted[::-1]), {})
        for label, selectors, duplicate in (
            ("omitted", accepted[:-1], False),
            ("substituted", accepted[:-1] + ("Unrelated",), False),
            ("duplicate", accepted, True),
        ):
            with self.assertRaisesRegex(ValueError, "Compiled cases differ from the original managed case bindings"):
                verify(self.folder / ("action-" + label), selectors, duplicate=duplicate)

    def test_missing_seal_or_different_invocation(self):
        for field, value in (("workspace", None), ("invocation", str(self.root / "prior"))):
            expected = self.expected.copy()
            self.expected[field] = value
            self.outcomes()
            self.expected = expected
            with self.assertRaisesRegex(ValueError, "checkout execution"):
                self.verify()

    def test_exact_current_python_result(self):
        self.outcomes()
        self.assertEqual(list(self.verify()), [self.key])

    def test_refuses_missing_duplicate_stale_or_skipped_results(self):
        controls = (dict(omitted=True), dict(duplicate=True), dict(digest="0" * 64),
                    dict(status="skipped"), dict(marker=False))
        for values in controls:
            with self.subTest(values=values):
                self.outcomes(**values)
                with self.assertRaises(ValueError):
                    self.verify()
        self.outcomes()
        self.log.write_bytes(b"changed provider log")
        with self.assertRaisesRegex(ValueError, "Invalid current result"):
            self.verify()


class EditorOutcome(unittest.TestCase):
    def setUp(self):
        scratch = TemporaryDirectory()
        self.addCleanup(scratch.cleanup)
        self.project = Path(scratch.name).resolve() / "Crossing"
        config = self.project / "ProjectSettings/ProjectVersion.txt"
        config.parent.mkdir(parents=True)
        config.write_text("m_EditorVersion: 6000.7.1f1\nm_EditorVersionWithRevision: 6000.7.1f1 (d6f3d73be958)\n")
        self.folder = self.project / "Logs/pipeline-test-owned"
        self.folder.mkdir(mode=0o700, parents=True)
        (self.folder / "editor.log").write_text("owned log\n")
        self.role = "unity-editmode"
        self.method = "Crossing.Editor.ReceiptChecks.Run"
        self.key = "tool:public/test/nunit/ReceiptChecks.Run"
        self.xml = self.folder / "tests.xml"
        assembly = self.project / "Library/ScriptAssemblies/Assembly-CSharp-Editor.dll"
        self.xml.write_text(f"""<test-run testcasecount="1" result="Passed" total="1" passed="1"
          failed="0" inconclusive="0" skipped="0">
          <test-suite type="Assembly" fullname="{assembly}" testcasecount="3" result="Passed">
            <properties><property name="_PID" value="321"/><property name="platform" value="EditMode"/></properties>
            <test-case fullname="{self.method}" classname="Crossing.Editor.ReceiptChecks" methodname="Run" result="Passed"/>
          </test-suite></test-run>""")
        self.announced = dict(selection=self.role, directory=str(self.folder))
        self.outcome = dict(project=str(self.project), editor="6000.7.1f1", revision="d6f3d73be958",
                            pid=321, selection=self.role, testResults=str(self.xml), assemblyCases=3,
                            caseIds=[self.key], tests=dict(total=1, passed=1))

    def verify(self, rows, previous=()):
        output = "\n".join(map(json.dumps, rows)).encode()
        return checkout.verify_editor(output, self.project, self.role, {self.method: (self.key, ())},
                                      3, set(previous), 1)

    def test_exact_one_current_role_result(self):
        self.assertEqual(self.verify([self.announced, self.outcome]), self.outcome)

    def test_refuses_missing_duplicate_wrong_role_or_stale_result(self):
        wrong = deepcopy(self.outcome)
        wrong["selection"] = "unity-editmode-metal"
        controls = ([self.announced], [self.announced, self.outcome, self.outcome], [self.announced, wrong])
        for rows in controls:
            with self.subTest(rows=rows), self.assertRaises(ValueError):
                self.verify(rows)
        with self.assertRaisesRegex(ValueError, "Stale"):
            self.verify([self.announced, self.outcome], previous=[self.folder])
        self.xml.write_text(self.xml.read_text().replace('testcasecount="3"', 'testcasecount="4"'))
        with self.assertRaisesRegex(ValueError, "count"):
            self.verify([self.announced, self.outcome])
