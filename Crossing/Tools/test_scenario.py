"""Batch controls. The integration check exercises the real compiled selectors."""
from argparse import Namespace
from contextlib import nullcontext, redirect_stderr
import fcntl
import io
import json
import os
from pathlib import Path
import pickle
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


def completion(row):
    return scenario.CaseCompletion(row["status"], row["native"], row)


def status_events(printed):
    return [json.loads(call.args[0].removeprefix("SCENARIO_STATUS ")) for call in printed.call_args_list
            if call.args and isinstance(call.args[0], str) and call.args[0].startswith("SCENARIO_STATUS ")]


class Batches(unittest.TestCase):
    def setUp(self):
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.root = Path(tmp.name).resolve() / "Crossing"
        self.root.mkdir()
        self.names, self.index = coverage_registry.selectors([entry("M"), entry("N", True)])

    def situation_catalogue(self, project, cases):
        root = project / "Tests/Fixtures/Situations"
        root.mkdir(parents=True, exist_ok=True)
        catalogue = root / "catalogue.json"
        catalogue.write_text(json.dumps(dict(version=1, cases=cases)))
        index = project / "Tools/checkout_inventory.json"
        index.parent.mkdir(exist_ok=True)
        if not index.exists():
            index.write_text('{"scenarioInputs": {}}')
        return catalogue

    def scenario_sources(self, sources):
        index = self.root / "Tools/checkout_inventory.json"
        index.parent.mkdir(exist_ok=True)
        index.write_text(json.dumps({"scenarioInputs": sources}))

    def test_nested_regression_fixtures_are_available_in_the_cold_worker(self):
        # Assert the reviewed controls from the actual catalogue and inventory,
        # then exercise the ordinary isolated worker setup with their digests.
        key = "SCENARIOS.ScenarioHarnessChecks.Run"
        args = ["suite", "SCENARIOS"]
        job = {"key": key, "suite": args[1]}
        recipes = {"prerequisite-study-quote", "prerequisite-assembly-bay"}
        catalogue = scenario.situation_catalogue(runtime=True)
        self.assertEqual(set(catalogue[key]), recipes)
        self.assertNotIn(key, scenario.situation_catalogue())
        names, _ = coverage_registry.selectors([entry("SCENARIOS")])
        runtime = {p: scenario.digest(p) for p in scenario.runtime_files(args, names, False, job, catalogue=catalogue)}
        root = "Tests/Fixtures/Situations"
        from workspace import SITUATION_FILES

        expected = {Path(root) / recipe / leaf for recipe in recipes for leaf in SITUATION_FILES}
        self.assertEqual({p.relative_to(scenario.PROJECT) for p in runtime}, expected)
        self.assertEqual(len(runtime), 8)
        self.assertLessEqual(set(runtime), set(scenario.runtime_files(args, names, False, catalogue=catalogue)))
        sibling = {"key": "SCENARIOS.ScenarioRecentChecks.Progress", "suite": args[1]}
        self.assertFalse(set(runtime) & set(scenario.runtime_files(args, names, False, sibling, catalogue=catalogue)))
        with scenario.case_process(self.root / "records", runtime) as (checkout, _):
            self.assertEqual({p.relative_to(checkout) for p in (checkout / root).glob("*/*")}, expected)
            self.assertEqual({scenario.digest(checkout / p) for p in expected}, set(runtime.values()))

        # Both network delegates execute SightShot before the final report
        # checks. Its exact four inputs must also reach the nested invocation.
        recipe = "sight-shot-approach"
        expected = {Path(root) / recipe / leaf for leaf in SITUATION_FILES}
        for suite, prefix in (("NETWORK", ""), ("RIDGE_FOCUS", "NetworkChecks.Run.")):
            with self.subTest(suite=suite):
                names, _ = coverage_registry.selectors([entry(suite, host=True)])
                args = ["suite", suite]
                def inputs(case):
                    key = suite + "." + prefix + case
                    fragment = dict(key=key, suite=suite, privateHost=suite == "RIDGE_FOCUS",
                                    hostEvidence=False, resource="native")
                    return {p.relative_to(scenario.PROJECT) for p in scenario.runtime_files(
                        args, names, True, fragment, catalogue=catalogue) if p != scenario.HOST}
                self.assertEqual(inputs("Transport"), expected)
                self.assertFalse(inputs("Volley") & expected)

        # SiteTrial keeps the Host policy, but each local ticket receives
        # only the saved situation and author source its simulator case uses.
        names, _ = coverage_registry.selectors([entry("RIDGE_FOCUS", host=True), entry("SITING")])
        bindings = {
            "CompactCrossing": "site-trial-compact-crossing",
            "HaulFrontage": "site-haul-frontage",
            "DisplacedPickup": "site-displaced-pickup",
            "FreeReservations.Held": "site-held-reservation",
        }
        owner = "DuelChecks.SiteTrial"
        visited = set()
        for child, recipe in bindings.items():
            inputs = {}
            for suite in ("SITING", "RIDGE_FOCUS"):
                key = f"{suite}.{owner}.{child}"
                fragment = dict(key=key, suite=suite, resource=names[suite]["execution"],
                                privateHost=names[suite]["host"], hostEvidence=False)
                inputs[suite] = set(scenario.runtime_files(["suite", suite], names, True, fragment,
                                                          catalogue=catalogue))
            expected = {scenario.PROJECT / root / recipe / leaf for leaf in SITUATION_FILES}
            expected.update(scenario.PROJECT / scenario.SCENARIO_SOURCES / recipe / leaf
                            for leaf in ("original.rcm", "source.json"))
            self.assertEqual(inputs["SITING"], expected)
            self.assertEqual(inputs["RIDGE_FOCUS"], expected | {scenario.HOST})
            visited.update(expected)
        fragment = dict(key=f"RIDGE_FOCUS.{owner}.FreeSupply", suite="RIDGE_FOCUS",
                        resource="native", privateHost=True, hostEvidence=False)
        self.assertEqual(set(scenario.runtime_files(["suite", "RIDGE_FOCUS"], names, True, fragment,
                                                   catalogue=catalogue)), {scenario.HOST})
        self.assertLessEqual(visited, set(scenario.runtime_files(["suite", "RIDGE_FOCUS"], names, True,
                                                                catalogue=catalogue)))

    def test_nested_fixture_preflight_rejects_missing_and_substituted_companions(self):
        cases = {"N.A": ["alpha"], "N.B": ["beta"], "P.C": ["unrelated"]}
        catalogue = self.situation_catalogue(self.root, cases)
        alpha = self.situation_bundle(catalogue, "alpha")
        beta = self.situation_bundle(catalogue, "beta")
        self.situation_bundle(catalogue, "unrelated")
        consumer = {"M.Harness": {"suites": ["N"], "cases": []}}
        source = self.root / "Tests/Fixtures/Scenarios/source"
        source.mkdir(parents=True)
        raw = source / "original.rcm"
        raw.write_bytes(b"synthetic input")
        inventory = self.root / "Tools/checkout_inventory.json"
        inventory.write_text(json.dumps({"scenarioNestedRuns": consumer, "scenarioInputs": {
            "N.A": {"source": [raw.name]}, "P.C": {"not-selected": ["original.rcm"]}}}))
        args, job = ["suite", "M"], {"key": "M.Harness"}
        with patch.object(scenario, "PROJECT", self.root):
            files = set(scenario.runtime_files(args, self.names, False, job))
            self.assertEqual(files, set(alpha.iterdir()) | set(beta.iterdir()) | {raw})
            inventory.write_text(json.dumps({"scenarioNestedRuns": consumer}))
            with self.assertRaisesRegex(ValueError, "Missing scenario input inventory"):
                list(scenario.runtime_files(args, self.names, False, job))
            inventory.write_text(json.dumps({"scenarioNestedRuns": consumer, "scenarioInputs": {
                "N.A": {"source": [raw.name]}}}))
            self.assertNotIn(job["key"], scenario.situation_catalogue())
            frozen = {p: scenario.digest(p) for p in files}
            original = (alpha / "original.rcm").read_bytes()
            (alpha / "original.rcm").write_bytes((beta / "original.rcm").read_bytes())
            with self.assertRaisesRegex(ValueError, "Runtime changed during preparation"):
                with scenario.case_process(self.root / "records", frozen):
                    self.fail("Substituted recorded child reached execution")
            (alpha / "original.rcm").write_bytes(original)
            (beta / "expected.json").unlink()
            with self.assertRaisesRegex(ValueError, "Missing case evidence file: expected.json"):
                list(scenario.runtime_files(args, self.names, False, job))

        with self.assertRaisesRegex(ValueError, "Circular nested"):
            scenario.nested_situation_bindings(cases, {"M.Harness": {"suites": ["M"], "cases": []}})

    def situation_bundle(self, catalogue, name):
        from workspace import SITUATION_FILES

        root = catalogue.parent / name
        root.mkdir()
        for leaf in SITUATION_FILES:
            (root / leaf).write_bytes((name + "/" + leaf).encode())
        return root

    @staticmethod
    def timing_marker(key, **fields):
        row = dict(Schema=2, SpanCount=0, CaseId=key, Passed=True, Complete=True, Reason=None, WallUs=12,
                   SetupUs=4, LiveUs=6, VerifyUs=2, SetupTicks=1, LiveTicks=2, HeldSteps=1,
                   ActorRows=6, AcceptedOrders=2, RejectedOrders=1)
        return "SCENARIO_TIMING " + json.dumps(dict(row, **fields)) + "\n"

    def test_navigation_outcomes_distinguish_detour_from_founding_access(self):
        from feature_evidence import observed_case, verify_observations

        def check(suffix, name, facts, *changes):
            selector = "RIDGE_ROLES.DuelChecks.BridgeNavigation" + suffix
            self.assertTrue(observed_case(selector))
            self.assertEqual(verify_observations(selector, [(name, facts)], {}), facts)
            for invalid in ([], [(name, facts)] * 2, [("other", facts)],
                            *([(name, dict(facts, **change))] for change in changes)):
                with self.assertRaises(ValueError):
                    verify_observations(selector, invalid, {})

        for seat in (0, 1):
            check("Paid" + str(seat), "bridge-navigation-paid",
                  dict(Seat=seat, Span=6, Opening="Found", Collapsed="Unreachable", Restored="Found",
                       AuthorizedOpening="Found", AuthorizedCollapsed="Unreachable", AuthorizedRestored="Found"),
                  dict(Seat=1-seat), dict(Seat=bool(seat)), dict(Collapsed="Incomplete"),
                  dict(AuthorizedCollapsed="Found"), dict(Restored="Unreachable"))
        check("Incomplete", "bridge-navigation-incomplete", dict(Seat=0, Span=5, Approach="Found", Egress="Incomplete"),
              dict(Egress="Unreachable"), dict(Approach="Incomplete"))
        spans = [dict(Span=span, Approach="Found", FoundingPatrol="Unreachable") for span in (1, 3, 4)]
        check("DetachedDetour", "bridge-navigation-detached-detour", dict(Seat=1, Spans=spans),
              dict(Spans=spans[:2]), dict(Spans=[spans[0]] * 3),
              dict(Spans=[*spans[:2], dict(spans[2], FoundingPatrol="Incomplete")]))

    def test_layout_aggregate_requires_both_exact_family_results(self):
        contracts = {
            "LAYOUT": ("LAYOUT.LayoutChecks", "LAYOUT.FilmChecks"),
            "DRILL": ("DRILL.Managed", "DRILL.CheckPipeBoundary", "DRILL.CheckLink.Unknown",
                      "DRILL.CheckLink.Safe", "DRILL.CheckLink.Closed"),
        }
        for suite, expected in contracts.items():
            self.assertEqual(set(scenario.family_result_contracts()[suite][0]), set(expected))
            first = expected[0]
            claims = dict.fromkeys(expected)
            outcomes = {case: [True] for case in expected}
            metrics = [dict(CaseId=case, Passed=True) for case in expected]
            scenario.require_family_results(suite, expected, claims, outcomes, dict(caseMetrics=metrics))
            for invalid in ({}, {first: None}, {**claims, "OTHER.Case": None}):
                with self.assertRaisesRegex(ValueError, "family result"):
                    scenario.require_family_results(suite, expected, invalid, outcomes, dict(caseMetrics=metrics))
            for invalid in ({}, {first: [True]}, {**outcomes, first: [True, True]},
                            {**outcomes, first: [False]}, {**outcomes, "OTHER.Case": [True]}):
                with self.assertRaisesRegex(ValueError, "family result"):
                    scenario.require_family_results(suite, expected, claims, invalid, dict(caseMetrics=metrics))
            for invalid in (metrics[1:], [*metrics, metrics[0]], [dict(metrics[0], Passed=False), *metrics[1:]]):
                with self.assertRaisesRegex(ValueError, "family result"):
                    scenario.require_family_results(suite, expected, claims, outcomes, dict(caseMetrics=invalid))
        self.assertNotIn("DRILL_MANAGED", scenario.family_result_contracts())

    def test_timed_case_results_ignore_prose_and_bind_the_exact_observed_case(self):
        key = "ROLE_SURVEY.OccupiedWorkshopApproach"
        job = dict(key=key, ticket="A" * 64, timing=True)
        timing = self.timing_marker(key, HeldSteps=0, RejectedOrders=0, SpanCount=1)
        span = dict(Schema=1, CaseId=key, Name="occupied-workshop-approach", LiveTicks=2, LiveUs=6,
                    HeldSteps=0, ActorRows=6, AcceptedOrders=2, RejectedOrders=0)
        marker = timing + "SCENARIO_SPAN " + json.dumps(span) + f"\nFAMILY {key} passed elapsed_us=7\n"
        end = marker + f"STAGE verified {key} {job['ticket']}\n"
        path = self.root / "output.log"
        fact = dict(Schema=1, CaseId=key, Name="occupied-workshop-approach", Facts=dict(Patrol=5, Paid=93, Started=39, Tick=41))
        def observation(**fields):
            return "SCENARIO_OBSERVATION " + json.dumps(dict(fact, **fields)) + "\n"

        def outcome(text):
            path.write_text(text)
            assertions = []
            evidence, errors, _ = scenario.case_log(path, assertions=assertions)
            self.assertFalse(errors)
            result, digest = scenario.family_log(path, job, 0, scenario.digest(path))
            self.assertEqual(result, evidence)
            self.assertEqual(digest, scenario.fingerprint(assertions))
            return digest, evidence

        original, seal = outcome("PASS previous wording\n" + observation() + end)
        for prose in ("", "A worker returned\n", "PASS new words\nPASS another line\n"):
            actual, fresh = outcome(prose + observation() + end + "PASS rewritten footer\n")
            self.assertEqual(actual, original)
            self.assertEqual(fresh["pass_lines"], 1)
            self.assertNotEqual(seal["log"], fresh["log"])
            with self.assertRaisesRegex(ValueError, "Changed case log"):
                scenario.check_case_log(path, dict(seal, status=0))
            with self.assertRaisesRegex(ValueError, "Changed check family log"):
                scenario.family_log(path, job, 0, seal["log"])
        foreign = "PASS foreign witness\nFAMILY LEGACY.Unmigrated passed elapsed_us=3\n"
        valid = observation() + end
        for text in (foreign + valid, valid + foreign, valid.replace(f"FAMILY {key} ", "FAMILY LEGACY.Unmigrated ")):
            path.write_text(text)
            for status in (0, 1):
                with self.subTest(text=text, status=status), self.assertRaisesRegex(ValueError, "Foreign executable case"):
                    scenario.family_log(path, job, status, scenario.digest(path))
        path.write_text(valid + f"FAMILY {key} passed elapsed_us=3\n")
        with self.assertRaisesRegex(ValueError, "Missing or duplicate executable case result"):
            scenario.family_log(path, job, 0, scenario.digest(path))
        failure = "RECORDED failed witness 0 verified, 0 staged"
        path.write_text("FAIL before family completion\n" + failure + "\n")
        failed, _ = scenario.family_log(path, job, 1, scenario.digest(path))
        self.assertEqual(failed["recorded"], [failure])
        with self.assertRaisesRegex(ValueError, "Missing"):
            outcome(end)
        self.assertNotEqual(outcome(observation(Facts=dict(Patrol=5, Paid=93, Started=38, Tick=40)) + end)[0], original)
        with self.assertRaisesRegex(ValueError, "Invalid Paid"):
            outcome("PASS correct\n" + observation(Facts=dict(Patrol=5, Paid=0, Started=39, Tick=41)) + end)
        with self.assertRaisesRegex(ValueError, "Invalid Paid"):
            scenario.family_log(path, job, 0, scenario.digest(path))
        other = "SIEGE.First"
        path.write_text("PASS unchanged sibling\n" + self.timing_marker(other) +
                        f"FAMILY {other} passed elapsed_us=3\n" + observation() + end)
        results = []
        self.assertEqual(scenario.case_log(path, assertions=results)[0]["pass_lines"], 2)
        self.assertEqual(results[0], "PASS unchanged sibling")
        for bad in (observation(CaseId=key+".Other"), observation()+observation(),
                    observation(Schema=True), observation(Facts={}), observation(Extra=1),
                    observation(Facts=dict(Tick=float("nan"))),
                    observation().replace('"Tick": 41', '"Tick": 40, "Tick": 41'),
                    observation().replace('"occupied-workshop-approach"', '"invalid name"'),
                    "SCENARIO_OBSERVATION {}\n"):
            with self.subTest(bad=bad), self.assertRaises(ValueError):
                outcome("PASS previous wording\n" + bad + end)
        with self.assertRaisesRegex(ValueError, "Missing check family timing"):
            outcome("PASS previous wording\n" + end[end.index("FAMILY "):])

    def test_recovery_family_requires_its_own_one_staged_history_even_if_declaration_is_missing(self):
        for suite in ("RETAKE", "DUEL_MANAGED", "RIDGE_MANAGED", "RIDGE_SCENARIOS"):
            key = suite + ".RetakeChecks.CONTEST_FIRST"
            folder = self.root / key
            completed = folder / "records/simulator/completed"
            completed.mkdir(parents=True)
            part = folder / "output.log"
            job = dict(key=key, ticket="A" * 64)
            markers = f"FAMILY {key} passed elapsed_us=7\nSTAGE verified {key} {job['ticket']}\n"
            line = "RECORDED RetakeChecks.CONTEST_FIRST 1 verified, 1 staged\n"
            facts = dict(Seat=0, AlloyDebit=35, RivalAlloyDebit=0, ClaimPrivate=True,
                         InterruptedWithoutDebit=True, WreckAmount=17, CrewMembers=2)
            observation = dict(Schema=1, CaseId=key, Name="retake-contest", Facts=facts)
            timing = self.timing_marker(key) if suite == "RETAKE" else ""

            def read(declaration, evidence=observation):
                typed = ("SCENARIO_OBSERVATION " + json.dumps(evidence) + "\n"
                         if suite == "RETAKE" and evidence is not None else "")
                part.write_text(declaration + typed + timing + markers)
                return scenario.family_log(part, job, 0, scenario.digest(part))

            for missing in ("", line):
                with self.assertRaisesRegex(ValueError, "recovery history"):
                    read(missing)
            (completed / "a.rcm").write_bytes(b"control")
            result, _ = read(line)
            self.assertEqual(result["pass_lines"], int(suite == "RETAKE"))
            if suite == "RETAKE":
                with self.assertRaisesRegex(ValueError, "Missing, repeated or substituted observations"):
                    read(line, None)
                with self.assertRaisesRegex(ValueError, "Invalid ClaimPrivate observation"):
                    read(line, dict(observation, Facts=dict(facts, ClaimPrivate=False)))
            for invalid in ("", line * 2, line.replace("FIRST", "SECOND"), line.replace("1 staged", "0 staged")):
                with self.assertRaisesRegex(ValueError, "recovery history"):
                    read(invalid)
            (completed / "b.rcm").write_bytes(b"substitution")
            with self.assertRaisesRegex(ValueError, "recovery history"):
                read(line)

    def test_land_admission_family_requires_one_retained_staged_history(self):
        key = "SCENARIOS.DuelChecks.ActorStateChecks.LandAdmission"
        part = self.root / "output.log"
        completed = self.root / "records/simulator/completed"
        completed.mkdir(parents=True)
        record = completed / "land.rcm"
        declaration = "RECORDED DuelChecks.ActorStateChecks.LandAdmission 1 verified, 1 staged\n"
        facts = dict(Cargo=3, Evacuated=1, TicketRestored=True, Private=True, Debit=30, Price=30)
        observation = dict(Schema=1, CaseId=key, Name="evacuation-and-paid-ticket", Facts=facts)
        ticket = "A" * 64
        markers = self.timing_marker(key) + f"FAMILY {key} passed elapsed_us=7\nSTAGE verified {key} {ticket}\n"

        def read(recorded, prose=""):
            part.write_text(prose + "SCENARIO_OBSERVATION " + json.dumps(observation) + "\n" + recorded + markers)
            return scenario.family_log(part, dict(key=key, ticket=ticket), 0, scenario.digest(part))

        with self.assertRaisesRegex(ValueError, "staged land history"):
            read(declaration, "PASS old wording\n")
        record.write_bytes(b"land")
        original, assertions = read(declaration)
        self.assertEqual(original["pass_lines"], 1)
        self.assertEqual(read(declaration, "PASS new wording\n")[1], assertions)
        for missing in ("", declaration.replace("1 staged", "0 staged")):
            with self.assertRaisesRegex(ValueError, "staged land history"):
                read(missing, "PASS old wording\n")
        (completed / "extra.rcm").write_bytes(b"extra")
        with self.assertRaisesRegex(ValueError, "staged land history"):
            read(declaration)

    def test_faction_denial_family_binds_each_rate_to_retained_continuations(self):
        key = "SCENARIOS.DuelChecks.FactionDenial.Normal.0"
        ticket = "A" * 64
        part = self.root / "output.log"
        completed = self.root / "records/simulator/completed"
        completed.mkdir(parents=True)
        hostile = [completed / f"hostile-{index}.rcm" for index in range(3)]
        friendly = [completed / f"friendly-{index}.rcm" for index in range(3)]
        setup = [completed / f"setup-{index}.rcm" for index in range(3)]
        for path in hostile:
            path.write_bytes(b"hostile")
        for path in friendly:
            path.write_bytes(b"friendly")
        for path in setup:
            path.write_bytes(path.name.encode())
        hostile_digest = scenario.digest(hostile[0]).upper()
        friendly_digest = scenario.digest(friendly[0]).upper()
        setup_digest = scenario.digest(setup[0]).upper()
        declaration = "RECORDED DuelChecks.FactionDenial.Normal.0 9 verified, 9 staged\n"
        markers = self.timing_marker(key) + f"FAMILY {key} passed elapsed_us=7\nSTAGE verified {key} {ticket}\n"

        def read(archive=hostile_digest, prose="", recorded=declaration):
            rows = []
            for mode, digest in (("hostile", archive), ("friendly", friendly_digest)):
                friend = mode == "friendly"
                for rate in (10, 37, 80):
                    transition = dict(Start=121, Plans=1, Shots=0 if friend else 3,
                                      Warning=0 if friend else 146, Open=friend, End=176)
                    facts = dict(Seat=0, Plan=60, Friend=friend, Rate=rate,
                                 Archive=digest, Transition=transition if rate == 10 else None)
                    row = dict(Schema=1, CaseId=key, Name=f"denial/{mode}-{rate}", Facts=facts)
                    rows.append("SCENARIO_OBSERVATION " + json.dumps(row) + "\n")
            part.write_text(prose + "".join(rows) + recorded + markers)
            return scenario.family_log(part, dict(key=key, ticket=ticket), 0, scenario.digest(part))

        original, assertions = read()
        self.assertEqual(original["pass_lines"], 1)
        self.assertEqual(read(prose="Different explanatory text\n")[1], assertions)
        for substitute in ("B" * 64, setup_digest):
            with self.assertRaisesRegex(ValueError, "Unbound denial continuation"):
                read(substitute)
        with self.assertRaisesRegex(ValueError, "denial histories"):
            read(recorded="")
        hostile[2].write_bytes(b"substituted")
        with self.assertRaisesRegex(ValueError, "Unbound denial continuation"):
            read()

    def test_fixture_worker_freezes_each_input_and_refuses_links(self):
        names = {**self.names, "SYNTHETIC_INPUT": entry("SYNTHETIC_INPUT")}
        args = ["suite", "SYNTHETIC_INPUT"]
        fixtures = self.root / "Tests/Fixtures/Scenarios"
        base = ["original.json", "original.rcm", "source.json"]
        self.scenario_sources({"SYNTHETIC_INPUT": {"watch-clock": [*base, "wrong.json"], "solo-admin": base}})
        self.situation_catalogue(self.root, {})
        with patch.object(scenario, "PROJECT", self.root):
            with self.assertRaisesRegex(ValueError, "case directory"):
                list(scenario.runtime_files(args, names, False))
            expected = []
            for name in ("solo-admin", "watch-clock"):
                bundle = fixtures / name
                bundle.mkdir(parents=True)
                for leaf in ("original.rcm", "source.json", "original.json"):
                    expected.append(bundle / leaf)
            expected.append(fixtures / "watch-clock/wrong.json")
            for path in expected:
                path.write_bytes(b"routing input")
            self.assertEqual(list(scenario.runtime_files(args, names, False)), sorted(expected))
            self.assertEqual(list(scenario.runtime_files(["suite", "M"], names, False)), [])
            expected[-1].unlink()
            expected[-1].symlink_to(expected[0])
            with self.assertRaisesRegex(ValueError, "linked"):
                list(scenario.runtime_files(args, names, False))

    def test_combat_history_follows_actual_case_membership(self):
        suite = "COMBAT_ARCHIVE"
        args = ["suite", suite]
        families = {suite + "." + name: {folder: ["original.rcm", "source.json"]}
                    for name, folder in (("CombatIssues", "issues"), ("LiveFlightArchive", "approach"))}
        flight = families[suite + ".LiveFlightArchive"]
        flight["approach"].append("contact.rcm")
        families[suite + ".VerifyCombatArchiveApproach"] = flight
        flight_suite = "FLIGHT_CONTACTS"
        paid_transit = flight_suite + ".real-paid-guard-transit"
        dock_approach = flight_suite + ".dock-approach.seat-0.normal"
        families[paid_transit] = flight
        self.scenario_sources(families)
        catalogue = self.situation_catalogue(self.root, {dock_approach: ["flight-dock-approach-0-normal"]})
        dock = self.situation_bundle(catalogue, "flight-dock-approach-0-normal")
        names = {**self.names, suite: entry(suite), flight_suite: entry(flight_suite)}
        projects = self.root / "Tests/Fixtures/Scenarios"

        def files(*keys):
            fragment = {"members": [{"key": suite + "." + key} for key in keys]} if keys else None
            return list(scenario.runtime_files(args, names, False, fragment))

        def flight_files(key):
            return list(scenario.runtime_files(["suite", flight_suite], names, False, {"key": key}))

        with patch.object(scenario, "PROJECT", self.root):
            for directory in ("issues", "approach"):
                (projects / directory).mkdir(parents=True)
                for leaf in ("original.rcm", "source.json"):
                    (projects / directory / leaf).write_text(directory)
            (projects / "approach/contact.rcm").write_text("contact")
            issues = sorted((projects / "issues").iterdir())
            self.assertEqual(files("CombatIssues"), issues)
            self.assertEqual(files("ProjectileArchive"), [])
            self.assertEqual(files(), files("CombatIssues", "LiveFlightArchive"))
            self.assertEqual(len(files()), 5)
            self.assertEqual(files("VerifyCombatArchiveApproach"), files("LiveFlightArchive"))
            self.assertEqual(flight_files(paid_transit), files("LiveFlightArchive"))
            self.assertEqual(flight_files(dock_approach), sorted(dock.iterdir()))
            (projects / "approach/contact.rcm").unlink()
            self.assertEqual(files("CombatIssues"), issues)
            with self.assertRaisesRegex(ValueError, "Incomplete or unlisted"):
                files("LiveFlightArchive")
            with self.assertRaisesRegex(ValueError, "Incomplete or unlisted"):
                flight_files(paid_transit)
            self.assertEqual(flight_files(dock_approach), sorted(dock.iterdir()))
            # A regression added after the original suite split still needs
            # its journal when the ordinary worker receives just this case.
            roster = "ROSTER_AI_ORDERS"
            haul = {"key": roster + ".SharedHaulBoundary"}
            families[haul["key"]] = {"issues": ["original.rcm", "source.json"]}
            self.scenario_sources(families)
            rows = {**names, roster: entry(roster)}
            def selected(job):
                return list(scenario.runtime_files(["suite", roster], rows, False, job))
            self.assertEqual(selected(haul), issues)
            self.assertEqual(selected({"key": roster + ".ControllerReadiness"}), [])
            # A newly registered suite has no name in the executable. Only
            # its recorded member is entitled to this exact source pair.
            other = "NEW_OPENING"
            peer = {"key": other + ".Paid"}
            borrowed = {"key": other + ".Unrelated"}
            rows[other] = entry(other)
            def routed(job):
                return list(scenario.runtime_files(["suite", other], rows, False, job))
            self.assertEqual(routed(peer), [])
            families[peer["key"]] = families[haul["key"]]
            self.scenario_sources(families)
            self.assertEqual(routed(peer), issues)
            self.assertEqual(routed(borrowed), [])
            self.assertEqual(routed({"members": [peer, borrowed]}), issues)
            (projects / "issues/original.rcm").unlink()
            with self.assertRaisesRegex(ValueError, "Incomplete or unlisted"):
                selected(haul)
            with self.assertRaisesRegex(ValueError, "Incomplete or unlisted"):
                routed(peer)

    def test_saved_situation_scope_and_frozen_companions(self):
        catalogue = self.situation_catalogue(self.root, {"M.A": ["alpha"], "M.B": ["beta"], "N.C": ["unused"]})
        first = self.situation_bundle(catalogue, "alpha")
        other = self.situation_bundle(catalogue, "beta")
        args = ["suite", "M"]
        job = dict(key="M.A", suite="M", resource="native")
        with patch.object(scenario, "PROJECT", self.root):
            selected = list(scenario.runtime_files(args, self.names, False, job))
            self.assertEqual(set(selected), set(first.iterdir()))
            self.assertEqual(set(scenario.runtime_files(args, self.names, False)),
                             set(first.iterdir()) | set(other.iterdir()))
            self.scenario_sources({})
            comparison = ["fixture", "compare", "M.A"]
            runtime = scenario.comparison_inputs(comparison)
            self.assertEqual(set(runtime), {*selected, catalogue})
            self.scenario_sources(dict.fromkeys(["alpha", "alias"], {
                "alpha": ["original.rcm", "original.json", "source.json"]}))
            source = self.root / "Tests/Fixtures/Scenarios/alpha"
            source.mkdir(parents=True)
            (source.parent / "unrelated").mkdir()
            (source / "original.rcm").write_bytes(b"journal")
            with self.assertRaisesRegex(ValueError, "author source"):
                scenario.comparison_inputs(comparison)
            (source / "original.json").write_bytes(b"opening")
            (source / "source.json").write_bytes(b"binding")
            runtime = scenario.comparison_inputs(comparison)
            self.assertEqual(set(runtime), {*selected, catalogue, *source.iterdir()})
            self.assertEqual(list(scenario.scenario_sources(["alpha", "alias"])), sorted(source.iterdir()))
            self.scenario_sources({"alpha": {"../escape": ["file.json"]}})
            with self.assertRaisesRegex(ValueError, "Invalid scenario inputs"):
                scenario.comparison_inputs(comparison)
            self.scenario_sources({"alpha": {"alpha": ["original.rcm", "original.json", "source.json"]}})
            self.assertEqual(set(scenario.runtime_files(args, self.names, False, job)), set(selected))
            # A RecordedCut has an exact replay pair. A second consumer
            # without its own author association still requires both files.
            (source / "original.json").unlink()
            self.scenario_sources({"alpha": {"alpha": ["original.rcm", "source.json"]}})
            self.assertEqual(set(scenario.runtime_files(args, self.names, False, job)),
                             {*selected, *source.iterdir()})
            (source / "source.json").unlink()
            with self.assertRaisesRegex(ValueError, "author source"):
                list(scenario.runtime_files(args, self.names, False, job))
            (source / "source.json").write_bytes(b"binding")
            (source / "original.json").write_bytes(b"opening")
            self.scenario_sources({"alpha": {"alpha": ["original.rcm", "original.json", "source.json"]}})
            (source / "extra").write_bytes(b"discard")
            with self.assertRaisesRegex(ValueError, "author source"):
                scenario.comparison_inputs(comparison)
            (source / "extra").unlink()
            with self.assertRaisesRegex(ValueError, "Unknown saved situation case"):
                scenario.comparison_inputs(["fixture", "compare", "M.C"])
            with self.assertRaisesRegex(ValueError, "one registered"):
                scenario.comparison_inputs(comparison + ["other"])
            ambient = self.root / "personal-recordings"
            ambient.mkdir()
            sentinel = ambient / "untouched"
            sentinel.write_bytes(b"player")
            def compare(dll, request, host, *, project, env):
                self.assertEqual(request, comparison)
                self.assertNotEqual(project, self.root)
                self.assertEqual(env["CROSSING_CASE_RECORD_DIR"], env["CROSSING_RECORD_DIR"])
                self.assertNotEqual(Path(env["CROSSING_RECORD_DIR"]), ambient)
                self.assertEqual((project / catalogue.relative_to(self.root)).read_bytes(), catalogue.read_bytes())
                self.assertTrue((project / first.relative_to(self.root)).is_dir())
                self.assertEqual((project / source.relative_to(self.root) / "original.rcm").read_bytes(), b"journal")
                self.assertFalse((project / other.relative_to(self.root)).exists())
                return 0
            with patch.dict(os.environ, {"CROSSING_RECORD_DIR": str(ambient)}), patch.object(scenario, "invoke", compare):
                self.assertEqual(scenario.compare_situation(None, comparison, runtime), 0)
            self.assertEqual(sentinel.read_bytes(), b"player")
            pinned = {path: scenario.digest(path) for path in selected}
            with scenario.case_process(self.root / "records", pinned) as (worker, _):
                owned = worker / first.relative_to(self.root)
                self.assertEqual(sorted(p.name for p in owned.iterdir()), sorted(p.name for p in first.iterdir()))
                self.assertFalse((worker / other.relative_to(self.root)).exists())
                self.assertFalse((worker / catalogue.relative_to(self.root)).exists())
                for path in selected:
                    copy = owned / path.name
                    self.assertEqual(scenario.digest(copy), pinned[path])
                    self.assertFalse(copy.stat().st_mode & 0o222)
            expected = first / "expected.json"
            expected.write_bytes(b"changed expectation")
            with self.assertRaisesRegex(ValueError, "Runtime changed during preparation"):
                with scenario.case_process(self.root / "records", pinned):
                    self.fail("stale fixture reached the worker")
            with self.assertRaisesRegex(ValueError, "Changed frozen inputs"):
                with scenario.case_process(self.root / "records", {expected: scenario.digest(expected)}) as (worker, _):
                    private = worker / expected.relative_to(self.root)
                    private.chmod(0o600)
                    private.write_bytes(b"changed inside worker")

        project = scenario.PROJECT
        recipe = "scout-approach-1"
        selector = "RIDGE_ROLES.DuelChecks.ScoutOrders.Approaches.1"
        self.situation_catalogue(self.root, {selector: [recipe]})
        self.scenario_sources({selector: {recipe: ["deposits.json"]}})
        saved = f"Tests/Fixtures/Situations/{recipe}"
        geology = f"Tests/Fixtures/Scenarios/{recipe}/deposits.json"
        original_paths = (*sorted((project / saved).iterdir()), project / geology)
        for original in original_paths:
            target = self.root / original.relative_to(project)
            target.parent.mkdir(parents=True, exist_ok=True)
            target.write_bytes(original.read_bytes())
        with patch.object(scenario, "PROJECT", self.root):
            def scout_inputs():
                names = {"RIDGE_ROLES": entry("RIDGE_ROLES")}
                return set(scenario.runtime_files(["suite", "RIDGE_ROLES"], names, False,
                                                  dict(key=selector, suite="RIDGE_ROLES", resource="native")))

            self.assertEqual(scout_inputs(), {self.root / file.relative_to(project) for file in original_paths})
            companion = self.root / geology
            facts = json.loads(companion.read_bytes())
            for field, replacement in (("HistorySha256", "0" * 64), ("CheckpointSha256", "0" * 64),
                                       ("Source", f"Tests/Fixtures/Situations/scout-approach-0/original.rcm")):
                with self.subTest(field=field):
                    companion.write_text(json.dumps(dict(facts, **{field: replacement})))
                    with self.assertRaisesRegex(ValueError, "Stale recorded scout geology"):
                        scout_inputs()
            companion.write_text(json.dumps(facts))
            (self.root / saved / "original.rcm").write_bytes(b"substituted recording")
            with self.assertRaisesRegex(ValueError, "Stale recorded scout geology"):
                scout_inputs()
            self.assertEqual(list(scenario.scenario_sources([selector])), [companion])
            self.scenario_sources({})
            with self.assertRaisesRegex(ValueError, "Missing recorded scout geology"):
                scout_inputs()

    def test_saved_capture_requires_missing_provisional_and_fresh_external_output(self):
        catalogue = self.situation_catalogue(self.root, {"M.A": ["alpha"], "M.B": ["beta", "gamma"]})
        self.scenario_sources({})
        with tempfile.TemporaryDirectory() as external, patch.object(scenario, "PROJECT", self.root):
            target = Path(external) / "captured"
            args = ["fixture", "capture", "M.A", "--output", str(target)]
            self.assertEqual(scenario.capture_inputs(args), {catalogue: scenario.digest(catalogue)})
            self.assertEqual(scenario.capture_case_inputs("M.B"),
                             (("beta", "gamma"), {catalogue: scenario.digest(catalogue)}))
            for bad in (args[:-1] + ["relative"], args[:-1] + [str(self.root / "output")],
                        ["fixture", "capture", "M.Unknown", "--output", str(target)]):
                with self.assertRaises(ValueError):
                    scenario.capture_inputs(bad)
            sibling=self.root.parent/"benchmark"
            sibling.mkdir()
            for path in (sibling/"new",sibling):
                with self.assertRaisesRegex(ValueError,"outside"):
                    scenario.capture_inputs(args[:-1]+[str(path)])
                with self.assertRaisesRegex(ValueError,"outside"):
                    scenario.capture_destination(path,resume=True)
            with self.assertRaisesRegex(ValueError,"outside"):
                scenario.main(["fixture","fork-marker","alpha",str(target),"--output",str(sibling/"cut.rcm")])
            target.mkdir()
            scenario.capture_destination(target.resolve(),resume=True)
            with self.assertRaisesRegex(ValueError, "fresh"):
                scenario.capture_inputs(args)
            target.rmdir()
            self.situation_bundle(catalogue, "alpha")
            with self.assertRaisesRegex(ValueError, "replace or redraw"):
                scenario.capture_inputs(args)
            gamma=self.situation_bundle(catalogue, "gamma")
            missing, frozen = scenario.capture_case_inputs("M.B")
            self.assertEqual(missing, ("beta",))
            self.assertEqual(set(frozen), {catalogue, *gamma.iterdir()})
            self.situation_bundle(catalogue, "beta")
            with self.assertRaisesRegex(ValueError, "replace or redraw"):
                scenario.capture_case_inputs("M.B")

    def test_capture_and_compare_include_exact_case_owned_inputs(self):
        catalogue = self.situation_catalogue(self.root, {"M.A": ["alpha"], "M.B": ["beta"]})
        self.scenario_sources({"M.A": {"owned": ["deposits.json"]}, "M.B": {"other": ["deposits.json"]}})
        owned = self.root / "Tests/Fixtures/Scenarios/owned"
        owned.mkdir(parents=True)
        deposit_file = owned / "deposits.json"
        with patch.object(scenario, "PROJECT", self.root):
            with self.assertRaisesRegex(ValueError, "author source"):
                scenario.capture_case_inputs("M.A")
            deposit_file.write_bytes(b"occupied deposit rows")
            ids, runtime = scenario.capture_case_inputs("M.A")
            self.assertEqual(ids, ("alpha",))
            self.assertEqual(set(runtime), {deposit_file, catalogue})
            recipe = self.situation_bundle(catalogue, "alpha")
            compare = scenario.comparison_inputs(["fixture", "compare", "M.A"])
            self.assertEqual(set(compare), {deposit_file, catalogue, *recipe.iterdir()})
            deposit_file.unlink()
            with self.assertRaisesRegex(ValueError, "author source"):
                scenario.comparison_inputs(["fixture", "compare", "M.A"])

    def test_saved_capture_group_exact_membership_and_refusals(self):
        catalogue = self.situation_catalogue(self.root, {"M.A": ["alpha"], "M.B": ["beta"], "M.Alias": ["alpha"]})
        self.scenario_sources({})
        with tempfile.TemporaryDirectory() as external, patch.object(scenario, "PROJECT", self.root):
            target = Path(external).resolve() / "captured"
            args = ["fixture", "capture", "M.A", "M.B", "--output", str(target)]
            selected, output = scenario.capture_group_inputs(args)
            self.assertEqual(output, target)
            self.assertEqual(selected[2], {"M.A": ("alpha",), "M.B": ("beta",)})
            self.assertEqual(selected[1], {catalogue: scenario.digest(catalogue)})
            for key, reason in (("M.A", "distinct"), ("M.Alias", "same provisional"),
                                ("M.Unknown", "registered provisional"), ("DUEL_MANAGED.X", "Long checks require")):
                with self.subTest(key=key), self.assertRaisesRegex(ValueError, reason):
                    scenario.capture_group_inputs(args[:3] + [key] + args[-2:])
            target.mkdir()
            with self.assertRaisesRegex(ValueError, "fresh"):
                scenario.capture_group_inputs(args)
            target.rmdir()
            self.situation_bundle(catalogue, "beta")
            with self.assertRaisesRegex(ValueError, "replace or redraw"):
                scenario.capture_group_inputs(args)

    def test_saved_capture_group_continues_independent_red_cases(self):
        catalogue = self.situation_catalogue(self.root, {"M.A": ["alpha"], "M.B": ["beta"]})
        self.scenario_sources({})
        dll = self.root / "Tests/bin/Checks.dll"
        dll.parent.mkdir(parents=True)
        for suffix in (".dll", ".deps.json", ".runtimeconfig.json"):
            dll.with_suffix(suffix).write_bytes(suffix.encode())
        compile_input = self.root / "compile-source.cs"
        compile_input.write_text("source")
        with tempfile.TemporaryDirectory() as external, patch.object(scenario, "PROJECT", self.root), patch.object(tempfile, "tempdir", str(self.root)):
            build = dict(outputs=scenario.siblings(dll), source={"files": {compile_input.name: scenario.digest(compile_input)}})
            for mode in ("pass", "red", "false-success", "wrong-marker", "corrupt", "missing-history", "changed-input"):
                with self.subTest(mode=mode):
                    target = Path(external).resolve() / mode
                    selected, capture = scenario.capture_group_inputs(["fixture", "capture", "M.A", "M.B", "--output", str(target)])
                    calls, runtimes, recordings = [], [], []
                    def invoke(assembly, command, host, *, project, env, stdout, stderr):
                        self.assertEqual(command[:2], ["fixture", "capture"])
                        key = command[2]
                        calls.append(key)
                        runtimes.append(project)
                        recordings.append(Path(env["CROSSING_CASE_RECORD_DIR"]))
                        destination = Path(command[-1])
                        self.assertEqual(destination, target / key)
                        self.assertFalse(destination.exists())
                        if key == "M.A" and mode == "red":
                            return 1
                        if key == "M.A" and mode == "changed-input":
                            compile_input.write_text("different")
                            return 1
                        stdout.write(f"RECORDED {key} 1 verified, 0 staged\nFAMILY {key} passed elapsed_us=10\n".encode())
                        if mode != "missing-history" or key != "M.A":
                            completed = recordings[-1] / "simulator/completed"
                            completed.mkdir(parents=True)
                            (completed / "original.rcm").write_bytes(key.encode())
                        stdout.write(f"CAPTURED {'M.B' if mode == 'wrong-marker' and key == 'M.A' else key} branches=1 commands=1\n".encode())
                        if key != "M.A" or mode != "false-success":
                            destination.mkdir()
                            fixture = self.situation_bundle(destination / "catalogue.json", selected[2][key][0])
                            (fixture / "source.json").write_text(json.dumps(dict(recipe=fixture.name, origin="simulator-generated",
                                archiveSha256=scenario.digest(fixture / "original.rcm").upper(),
                                inputsSha256=scenario.digest(fixture / "inputs.json").upper(),
                                expectedSha256=scenario.digest(fixture / "expected.json").upper())))
                            if mode == "corrupt" and key == "M.A":
                                (fixture / "original.rcm").write_bytes(b"corrupted")
                        return 0
                    with (patch.object(scenario, "inputs", return_value=build["source"]),
                          patch.object(scenario.isolation, "slot", return_value=nullcontext({"result": 0,"pressure":{"degraded":False}})),
                          patch.object(scenario.isolation, "owned", return_value="native"),
                          patch.object(scenario, "invoke", invoke),
                          patch.object(scenario.submissions, "width", return_value=2),
                          patch.object(scenario.submissions, "completed", side_effect=lambda fn,items,width: ((i,fn(item)) for i,item in enumerate(items))),
                          patch("sys.stdout", new_callable=io.StringIO) as printed, redirect_stderr(io.StringIO())):
                        if mode == "changed-input":
                            with self.assertRaisesRegex(ValueError, "inputs or executable changed"):
                                scenario.compare_situation_group(dll, build, selected, capture=capture)
                        else:
                            self.assertEqual(scenario.compare_situation_group(dll, build, selected, capture=capture),
                                             0 if mode == "pass" else 1)
                            verdicts = [json.loads(line.removeprefix("CAPTURE_STATUS ")) for line in printed.getvalue().splitlines()
                                        if line.startswith("CAPTURE_STATUS ")]
                            self.assertEqual([row["status"] for row in verdicts], [0 if mode == "pass" else 1, 0])
                    self.assertEqual(calls, ["M.A", "M.B"])
                    self.assertEqual(len(set(runtimes)), len(runtimes))
                    self.assertEqual(len(set(recordings)), len(recordings))
                    if mode != "changed-input":
                        self.assertTrue((target / "M.B" / "beta").is_dir())
                        proof = target / "M.B/evidence"
                        self.assertEqual((proof / "records/simulator/completed/original.rcm").read_bytes(), b"M.B")
                        self.assertTrue((proof / "output.log").is_file())
                        self.assertFalse(recordings[-1].exists())
                    compile_input.write_text("source")

    def test_marker_group_exact_manifest_and_refuses_redraw(self):
        with tempfile.TemporaryDirectory() as outside, patch.object(scenario,"PROJECT",self.root):
            parent=Path(outside).resolve();manifest=parent/"markers.json";output=parent/"run"
            args=["fixture","capture-marker-group",str(manifest),"--output",str(output)]
            manifest.write_text('{"M.A":["alpha"],"M.B":["beta"]}')
            self.assertEqual(scenario.capture_marker_group_inputs(args),(manifest,{"M.A":{"fixed":["alpha"],"occurrences":[]},"M.B":{"fixed":["beta"],"occurrences":[]}},output))
            for bad in ('{"M.A":["alpha"],"M.B":["alpha"]}','{"M.A":["../alpha"]}','{"M.A":["alpha"],"M.A":["beta"]}'):
                manifest.write_text(bad)
                with self.assertRaises(ValueError):scenario.capture_marker_group_inputs(args)
            groups={"M.A":{"fixed":[],"occurrences":["alpha"]},"M.B":{"fixed":[],"occurrences":["alpha"]}}
            manifest.write_text(json.dumps(groups))
            self.assertEqual(scenario.capture_marker_group_inputs(args),(manifest,groups,output))
            manifest.write_text('{"M.A":["alpha"]}')
            marker=self.root/"Tests/Fixtures/Scenarios/alpha";marker.mkdir(parents=True)
            with self.assertRaisesRegex(ValueError,"cannot redraw"):
                scenario.capture_marker_group_inputs(args)

    def test_marker_status_preserves_red_green_and_unreached(self):
        folder=self.root/"markers";folder.mkdir()
        evidence=self.root/"actual";complete=evidence/"records/simulator/completed";complete.mkdir(parents=True)
        history=complete/"full.rcm";history.write_bytes(b"actual original")
        index=folder/"markers.json";archive=scenario.digest(history).upper()
        raw=[dict(Archive="simulator/completed/full.rcm",ArchiveSha256=archive,Simulation=11,StateVersion=10,ScaleRevision="physical-revision",
                  RequestedDraw=0,Operations=[],Markers=[dict(Id="alpha",Occurrence=None,Tick=0,Applied=2,State="1"*64,Knowledge="2"*64,
                  Reports="3"*64,Outputs={"Seat":0},AssertionCursor=1)])]
        index.write_text(json.dumps(raw))
        sequence=evidence/"records/preparation-assertions/marker-observation-sequence.json"
        sequence.parent.mkdir();sequence.write_text(json.dumps([dict(File="A.cs",Member="A",Line=1,Predicate="x",Passed=True,Failure=None)]))
        log=evidence/"output.log"
        text=("RECORDED A 1 verified, 0 staged\nFAMILY M.A passed elapsed_us=10\n"
              "MARKER_STATUS alpha accepted\nMARKER_STATUS beta unreached\nMARKER_ASSERTION_CURSOR alpha 1\n"
              "CAPTURE_MARKERS M.A observed=1 rejected=0 unreached=1")
        def capture():
            return text+f" index={scenario.digest(index).upper()} assertions={scenario.digest(sequence).upper()}\n"
        recorded=capture()
        log.write_text(recorded)
        row=scenario.marker_observations("M.A",{"fixed":["alpha","beta"],"occurrences":[]},folder,evidence,0)
        self.assertTrue(row["complete"]);self.assertFalse(row["originalRed"])
        self.assertEqual(row["markers"],{"alpha":"accepted","beta":"unreached"})
        self.assertEqual(row["assertionCursors"],{"alpha":1})
        self.assertEqual(row["assertionCount"],1)
        for path,before,after in ((index,b'"Seat": 0',b'"Seat": 1'),(sequence,b'"x"',b'"y"')):
            original=path.read_bytes()
            self.assertIn(before,original)
            path.write_bytes(original.replace(before,after))
            with self.assertRaisesRegex(ValueError,"changed observation"):
                scenario.marker_observations("M.A",{"fixed":["alpha","beta"],"occurrences":[]},folder,evidence,0)
            path.write_bytes(original)
        log.write_text(recorded.replace("CURSOR alpha 1","CURSOR alpha 2"))
        with self.assertRaisesRegex(ValueError,"sequence or cursor"):
            scenario.marker_observations("M.A",{"fixed":["alpha","beta"],"occurrences":[]},folder,evidence,0)
        log.write_text(recorded.replace("passed","failed"))
        self.assertTrue(scenario.marker_observations("M.A",{"fixed":["alpha","beta"],"occurrences":[]},folder,evidence,2)["originalRed"])
        with self.assertRaisesRegex(ValueError,"failure was hidden"):
            scenario.marker_observations("M.A",{"fixed":["alpha","beta"],"occurrences":[]},folder,evidence,0)
        log.write_text(recorded.replace("MARKER_STATUS beta unreached","MARKER_STATUS alpha accepted"))
        with self.assertRaisesRegex(ValueError,"duplicate"):
            scenario.marker_observations("M.A",{"fixed":["alpha","beta"],"occurrences":[]},folder,evidence,0)
        raw[0]["Markers"][0]["Occurrence"]=0;index.write_text(json.dumps(raw))
        log.write_text(capture().replace("alpha accepted","alpha@0 accepted").replace("CURSOR alpha 1","CURSOR alpha@0 1"))
        groups={"fixed":["beta"],"occurrences":["alpha"]}
        occurrence=scenario.marker_observations("M.A",groups,folder,evidence,0)
        self.assertEqual(occurrence["assertionCursors"],{"alpha@0":1})
        log.write_text(log.read_text().replace("alpha@0","alpha@1"))
        with self.assertRaisesRegex(ValueError,"occurrence marker sequence"):
            scenario.marker_observations("M.A",groups,folder,evidence,0)
        raw[0]["Markers"][0]["Occurrence"]=None;index.write_text(json.dumps(raw))
        log.write_text(recorded);history.write_bytes(b"changed")
        with self.assertRaisesRegex(ValueError,"provenance"):
            scenario.marker_observations("M.A",{"fixed":["alpha","beta"],"occurrences":[]},folder,evidence,0)

    def test_observed_qualification_preserves_raw_truth_and_exact_slice(self):
        catalogue=self.situation_catalogue(self.root,{"M.A":["alpha"]})
        self.scenario_sources({})
        with tempfile.TemporaryDirectory() as outside, patch.object(scenario,"PROJECT",self.root):
            root=Path(outside).resolve();raw=root/"raw";raw.mkdir()
            original=root/"actual";cuts=root/"cuts";cuts.mkdir()
            for folder in (original,):
                history=folder/"records/simulator/completed/full.rcm";history.parent.mkdir(parents=True);history.write_bytes(b"actual original")
                (folder/"records/preparation-assertions").mkdir()
            assertion=lambda n:dict(File="A.cs",Member="A",Line=n,Predicate="x",Passed=True,Failure=None)
            trace=[assertion(1),assertion(2),assertion(3)]
            (original/"records/preparation-assertions/marker-observation-sequence.json").write_text(json.dumps(trace))
            log=original/"output.log";text=("RECORDED A 1 verified, 0 staged\nFAMILY M.A passed elapsed_us=10\n"
                "MARKER_STATUS site@0 accepted\nMARKER_ASSERTION_CURSOR site@0 1\nCAPTURE_MARKERS M.A observed=1 rejected=0 unreached=0\n")
            log.write_text(text)
            point=dict(Id="site",Occurrence=0,Tick=0,Applied=2,State="1"*64,Knowledge="2"*64,Reports="3"*64,Outputs={},AssertionCursor=1)
            index=raw/"markers.json";index.write_text(json.dumps([dict(Archive="simulator/completed/full.rcm",
                ArchiveSha256=scenario.digest(original/"records/simulator/completed/full.rcm").upper(),Simulation=11,StateVersion=10,
                ScaleRevision="revision",RequestedDraw=0,Operations=[],Markers=[point])]))
            sequence=original/"records/preparation-assertions/marker-observation-sequence.json"
            text=text.rstrip()+f" index={scenario.digest(index).upper()} assertions={scenario.digest(sequence).upper()}\n"
            openings=original/"records/simulator/openings.json"
            openings_data=json.dumps(dict(Case="M.A",Worlds=[dict(Archive=history.name,
                ArchiveSha256=scenario.digest(history).upper(),Caller="A.cs/Open")]))
            openings.write_text(openings_data)
            text+=f"SCENARIO_OPENINGS M.A {scenario.digest(openings).upper()}\n"
            log.write_text(text)
            cut=self.situation_bundle(cuts/"catalogue.json","alpha")
            archive=scenario.digest(cut/"original.rcm").upper()
            meta=dict(recipe="alpha",archiveSha256=archive,EndTick=0,FinalFingerprint=point["State"])
            data=dict(Opening=dict(RequestedDraw=0,CapturedArchiveSha256=archive),
                      Timeline=dict(EndTick=0,Applied=2),Outputs={})
            (cut/"inputs.json").write_text(json.dumps(data))
            (cut/"expected.json").write_text(json.dumps(dict(applied=2)))
            (cut/"source.json").write_text(json.dumps(meta))
            installed=catalogue.parent/"alpha";installed.mkdir()
            for leaf in cut.iterdir(): (installed/leaf.name).write_bytes(leaf.read_bytes())
            manifest=root/"manifest.json";manifest.write_text(json.dumps([dict(case="M.A",original=str(original),
                cuts=str(cuts),markerIndex=str(index),group=dict(fixed=[],occurrences=["site"]),
                markers=[dict(recipe="alpha",token="site@0",start=1,end=3,earlier=False)])]))
            args=["fixture","qualify-observed",str(manifest),"--output",str(root/"result")]
            rows,output,witnesses,bounds=scenario.observed_qualification_inputs(args)
            self.assertEqual([row[0] for row in rows],["M.A"]);self.assertIn(index,witnesses)
            self.assertEqual(witnesses[openings],scenario.digest(openings))
            self.assertEqual(rows[0][4],original)
            openings.write_text(openings_data.replace("A.cs/Open","A.cs/Another"))
            with self.assertRaisesRegex(ValueError,"original opening index"):
                scenario.observed_qualification_inputs(args)
            openings.write_text(openings_data)
            self.assertNotIn("CAPTURED",text)
            # Operation 3 can be in the very same tick and have the very
            # same assertion cursor as 2. It is still a different cut.
            for later in (dict(Applied=3),dict(State="4"*64),dict(Outputs={"Crew":6})):
                with self.assertRaisesRegex(ValueError,"endpoint"):
                    scenario.check_observed_cut(dict(point,**later),dict(RequestedDraw=0),meta,data,dict(applied=2),False)
            scenario.check_observed_cut(dict(point,Applied=3),dict(RequestedDraw=0),meta,data,dict(applied=2),True)
            for cursor in (2,1):
                with self.assertRaisesRegex(ValueError,"strictly earlier"):
                    scenario.check_observed_cut(dict(point,Applied=cursor),dict(RequestedDraw=0),meta,data,dict(applied=2),True)
            with self.assertRaisesRegex(ValueError,"authority"):
                scenario.check_observed_cut(point,dict(RequestedDraw=1),meta,data,dict(applied=2),False)
            complete=manifest.read_bytes()
            missing=json.loads(complete);missing[0]["markerIndex"]=None
            manifest.write_text(json.dumps(missing))
            with self.assertRaisesRegex(ValueError,"observation index"):
                scenario.observed_qualification_inputs(args)
            manifest.write_bytes(complete)
            raw_trace=(original/"records/preparation-assertions/marker-observation-sequence.json").read_bytes()
            self.assertEqual(json.loads(scenario.observed_assertion_projections(raw_trace,bounds["M.A"])["alpha"]),trace[1:])
            with self.assertRaisesRegex(ValueError,"projection bounds"):
                scenario.observed_assertion_projections(raw_trace,{"alpha":(0,4)})
            changed=json.loads(manifest.read_text());changed[0]["markers"][0]["start"]=0
            manifest.write_text(json.dumps(changed))
            with self.assertRaisesRegex(ValueError,"assertion slice"):
                scenario.observed_qualification_inputs(args)
            changed[0]["markers"][0]["start"]=1;manifest.write_text(json.dumps(changed))
            (installed/"original.rcm").write_bytes(b"substituted")
            with self.assertRaisesRegex(ValueError,"installed preparation differ"):
                scenario.observed_qualification_inputs(args)
            (installed/"original.rcm").write_bytes((cut/"original.rcm").read_bytes())
            log.write_text(text.replace("passed","failed"))
            with self.assertRaisesRegex(ValueError,"passing capture"):
                scenario.observed_qualification_inputs(args)

    def test_finish_capture_skips_case_local_transport_and_reuses_exact_install(self):
        catalogue=self.situation_catalogue(self.root,{"M.A":["alpha"],"M.B":["beta"]})
        self.scenario_sources({})
        with tempfile.TemporaryDirectory() as outside, patch.object(scenario,"PROJECT",self.root):
            root=Path(outside).resolve();original=root/"original";case=original/"M.B";case.mkdir(parents=True)
            fixture=self.situation_bundle(case/"catalogue.json","beta")
            archive=scenario.digest(fixture/"original.rcm").upper()
            (fixture/"inputs.json").write_text(json.dumps({"Opening":{"CapturedArchiveSha256":archive}}))
            (fixture/"source.json").write_text(json.dumps(dict(recipe="beta",origin="simulator-generated",archiveSha256=archive,
                inputsSha256=scenario.digest(fixture/"inputs.json").upper(),expectedSha256=scenario.digest(fixture/"expected.json").upper())))
            evidence=case/"evidence";completed=evidence/"records/simulator/completed";completed.mkdir(parents=True)
            (completed/"full.rcm").write_bytes(b"actual")
            (evidence/"output.log").write_text("RECORDED B 1 verified, 0 staged\nFAMILY M.B passed elapsed_us=10\nCAPTURED M.B branches=1 commands=1\n")
            incomplete=original/"worker-evidence/M.A";incomplete.mkdir(parents=True);(incomplete/"output.log").write_text("Transport stopped before family outcome\n")
            args=["fixture","finish-captured",str(original),"M.A","M.B","--output",str(root/"restored")]
            selected=scenario.finish_captured_inputs(args)
            calls=[]
            def qualify(dll,build,rows,output,*,resume=False):
                calls.append(([row[0] for row in rows],resume));return 0
            with patch.object(scenario,"qualify_captured_group",side_effect=qualify),patch("sys.stdout",new_callable=io.StringIO):
                self.assertEqual(scenario.finish_captured(self.root/"Checks.dll",{},*selected),1)
                installed=catalogue.parent/"beta"
                self.assertEqual((installed/"original.rcm").read_bytes(),(fixture/"original.rcm").read_bytes())
                self.assertFalse((catalogue.parent/"alpha").exists())
                self.assertEqual(scenario.finish_captured(self.root/"Checks.dll",{},*selected),1)
                (installed/"original.rcm").write_bytes(b"substituted")
                with self.assertRaisesRegex(ValueError,"Changed previously installed"):
                    scenario.finish_captured(self.root/"Checks.dll",{},*selected)
            self.assertEqual(calls,[(["M.B"],True),(["M.B"],True)])

    def test_qualification_resume_proof_only_and_tamper(self):
        from contextlib import nullcontext
        folder=self.root/"restored";old=self.root/"old";cuts=self.root/"cuts";index=self.root/"qualification-state.json"
        identity="exact-compiled-inputs";scenario.atomic(index,dict(format=1,identity=identity,cases={"M.A":{}}))
        complete=old/"records/simulator/completed";complete.mkdir(parents=True)
        (complete/"full.rcm").write_bytes(b"original")
        (old/"output.log").write_text("RECORDED A 1 verified, 0 staged\nFAMILY M.A passed elapsed_us=10\nCAPTURED M.A branches=1 commands=1\n")
        job=dict(key="M.A",suite="M",ticket="F"*64)
        item=(self.root/"Checks.dll",self.root,"M.A",job,{}, {},("alpha",),cuts,old,False,folder,None,index,identity)
        calls=[];interrupt=True
        def invoke(assembly,args,native,**kwargs):
            nonlocal interrupt
            calls.append(args[0])
            if args[0]=="suite":
                complete=folder/"records/simulator/completed";complete.mkdir(parents=True)
                (complete/"full.rcm").write_bytes(b"restored")
                kwargs["stdout"].write(("RECORDED A 1 verified, 0 staged\nFAMILY M.A passed elapsed_us=10\nSTAGE verified M.A "+job["ticket"]+"\n").encode())
                return 0
            if interrupt:
                interrupt=False
                raise subprocess.TimeoutExpired("canonical",1)
            kwargs["stdout"].write(b"CAPTURE_EQUIVALENT M.A/alpha tick=1 operation=1 extraCutFingerprints=0\n")
            return 0
        with (patch.object(scenario,"case_process",side_effect=lambda *a,**kw:nullcontext((self.root,{}))),
              patch.object(scenario.isolation,"slot",return_value=nullcontext({"result":0})),
              patch.object(scenario.isolation,"owned",return_value="native"),patch.object(scenario,"invoke",invoke)):
            first=scenario.qualification_worker(item)
            self.assertEqual((first["ordinary"],first["proof"]),(0,None))
            state=json.loads(index.read_text());self.assertEqual(state["cases"]["M.A"]["ordinary"],0)
            second=scenario.qualification_worker(item)
            self.assertEqual((second["ordinary"],second["proof"]),(0,0))
            self.assertEqual(calls,["suite","fixture","fixture"])
            third=scenario.qualification_worker(item)
            self.assertTrue(third["resumed"]);self.assertEqual(calls,["suite","fixture","fixture"])
            (folder/"records/simulator/completed/full.rcm").write_bytes(b"changed")
            with self.assertRaisesRegex(ValueError,"Changed retained ordinary"):
                scenario.qualification_worker(item)

    def test_original_opening_index_requires_one_exact_sealed_declaration(self):
        key = "M.A"
        log = self.root / "output.log"
        log.write_text("")
        self.assertIsNone(scenario.original_opening_index(self.root, key))
        index = self.root / "records/simulator/openings.json"
        index.parent.mkdir(parents=True)
        # Invocation order is deliberately different from basename order.
        original = b'{"Case":"M.A","Worlds":[{"Archive":"z.rcm"},{"Archive":"a.rcm"}]}'
        index.write_bytes(original)
        declaration = f"SCENARIO_OPENINGS {key} {scenario.digest(index).upper()}\n"
        log.write_text(declaration)
        self.assertEqual(scenario.original_opening_index(self.root, key), index)
        self.assertEqual(index.read_bytes(), original)
        for name, evidence in (
                ("missing declaration", ""), ("duplicate declaration", declaration * 2),
                ("wrong case", declaration.replace(" M.A ", " M.B "))):
            with self.subTest(name=name):
                log.write_text(evidence)
                with self.assertRaisesRegex(ValueError, "original opening index"):
                    scenario.original_opening_index(self.root, key)
        log.write_text(declaration)
        index.write_bytes(original.replace(b'z.rcm', b'b.rcm'))
        with self.assertRaisesRegex(ValueError, "original opening index"):
            scenario.original_opening_index(self.root, key)
        index.unlink()
        with self.assertRaisesRegex(ValueError, "Missing case evidence file"):
            scenario.original_opening_index(self.root, key)

    def test_partial_qualification_binds_original_openings_before_execution(self):
        setting = "CROSSING_ORIGINAL_OPENINGS"
        relocation = self.root / "relocation-map.json"
        relocation.write_text("{}")
        for name, recipes, count, mapping, indexed, expected in (
                ("legacy-retired-singleton", ("alpha",), 2, relocation, False, "bound"),
                ("complete-singleton", ("alpha",), 1, relocation, False, "ordinary"),
                ("complete-aggregate", ("alpha", "beta"), 2, relocation, False, "ordinary"),
                ("indexed-initial", ("alpha",), 2, None, True, "bound"),
                ("indexed-retired-aggregate", ("alpha", "beta"), 4, relocation, True, "bound"),
                ("unindexed-initial", ("alpha",), 2, None, False, "blocked"),
                ("unindexed-retired-aggregate", ("alpha", "beta"), 4, relocation, False, "blocked")):
            with self.subTest(name=name):
                root = self.root / name
                root.mkdir()
                folder, old, index = (root / path for path in ("restored", "old", "qualification-state.json"))
                scenario.atomic(index, dict(format=1, identity="exact", cases={"M.A": {}}))

                def histories(target):
                    complete = target / "records/simulator/completed"
                    complete.mkdir(parents=True)
                    for number in range(count):
                        (complete / f"{number}.rcm").write_bytes(b"history %d" % number)

                histories(old)
                result = f"RECORDED A {count} verified, 0 staged\nFAMILY M.A passed elapsed_us=10\n"
                original = result + "CAPTURED M.A branches=1 commands=1\n"
                if indexed:
                    path = old / "records/simulator/openings.json"
                    path.write_text('{"Case":"M.A","Worlds":[]}')
                    original += f"SCENARIO_OPENINGS M.A {scenario.digest(path).upper()}\n"
                (old / "output.log").write_text(original)
                job = dict(key="M.A", suite="M", ticket="F" * 64)
                seen = []

                def invoke(assembly, args, native, **kwargs):
                    seen.append((args[:2], kwargs["env"].get(setting)))
                    if args[0] == "suite":
                        histories(folder)
                        kwargs["stdout"].write((result + "STAGE verified M.A " + job["ticket"] + "\n").encode())
                    return 0

                item = (self.root / "Checks.dll", self.root, "M.A", job, {}, {}, recipes, root / "cuts",
                        old, False, folder, mapping, index, "exact")
                with (patch.object(scenario, "case_process", return_value=nullcontext((self.root, {}))),
                      patch.object(scenario.isolation, "slot", return_value=nullcontext({"result": 0})),
                      patch.object(scenario.isolation, "owned", return_value="native"),
                      patch.object(scenario, "invoke", invoke)):
                    row = scenario.qualification_worker(item)
                if expected == "blocked":
                    self.assertEqual(row["outcome"], "unsupported-transport")
                    self.assertIn("Missing ordered original openings", row["reason"])
                    self.assertEqual(seen, [])
                else:
                    self.assertEqual((row["ordinary"], row["proof"]), (0, 0), row["reason"])
                    openings = str(old / "records/simulator/completed") if expected == "bound" else None
                    self.assertEqual(seen, [(["suite", "M"], openings),
                        (["fixture", "compare-retired" if mapping else "compare-captured"], None)])
        with patch.dict(os.environ, {setting: "/user/supplied", "CROSSING_INDEX_PREPARATION_OPENINGS": "1"}):
            env = scenario.case_environment()
            self.assertNotIn(setting, env)
            self.assertNotIn("CROSSING_INDEX_PREPARATION_OPENINGS", env)

        # The ordinary C# control loads original openings itself. Its worker
        # needs the catalogue and its own member, never a neighbour's.
        from workspace import SITUATION_FILES
        situations=scenario.PROJECT/"Tests/Fixtures/Situations"
        catalogue=situations/"catalogue.json"
        names,_=coverage_registry.selectors([entry("SCENARIOS"),entry("SHARED_ROUTE")])
        def inputs(key,whole=False):
            suite=key.partition(".")[0]
            return set(scenario.runtime_files(["suite",suite],names,False,None if whole else dict(key=key,suite=suite)))
        control="SCENARIOS.ScenarioHarnessChecks.PreparationFramework"
        expected={catalogue,*(situations/"framework-preparation-control"/leaf for leaf in SITUATION_FILES)}
        selected=inputs(control)
        self.assertEqual(selected,expected)
        self.assertLessEqual(expected,inputs(control,whole=True))
        for other in ("SCENARIOS.ScenarioRecentChecks.Progress","SHARED_ROUTE.BerthOrders"):
            self.assertTrue(expected.isdisjoint(inputs(other)),other)
        self.assertNotIn(catalogue,inputs("SHARED_ROUTE.BerthOrders",whole=True))
        with scenario.case_process(self.root/"records",{p:scenario.digest(p) for p in selected}) as (checkout,_):
            self.assertEqual({p.relative_to(checkout) for p in checkout.rglob("*") if p.is_file()},
                {p.relative_to(scenario.PROJECT) for p in expected})
            self.assertEqual(json.loads((checkout/catalogue.relative_to(scenario.PROJECT)).read_bytes())["cases"][control],
                ["framework-preparation-control"])

    def test_captured_result_reuses_exact_original_recordings_once(self):
        first, restored = self.root / "original", self.root / "restored"
        for folder in (first, restored):
            completed = folder / "records/simulator/completed"
            completed.mkdir(parents=True)
            (completed / "full.rcm").write_bytes(b"authoritative-history")
            log = "PASS exact oracle\nRECORDED A 1 verified, 1 staged\nFAMILY M.A passed elapsed_us=17\n"
            if folder == first:
                log += "CAPTURED M.A branches=1 commands=10\n"
            (folder / "output.log").write_text(log)
        scenario.compare_captured_result(first, restored, "M.A")
        original_log = first / "output.log"
        first_log = original_log.read_text()
        original_log.write_text(first_log.replace("branches=1 commands=10", "branches=0 commands=0 markers=2"))
        scenario.compare_captured_result(first, restored, "M.A")
        original_log.write_text(first_log.replace("branches=1 commands=10", "branches=0 commands=0 markers=0"))
        with self.assertRaisesRegex(ValueError, "passing capture case"):
            scenario.compare_captured_result(first, restored, "M.A")
        original_log.write_text(first_log)
        history = restored / "records/simulator/completed/full.rcm"
        history.write_bytes(b"changed-input")
        with self.assertRaisesRegex(ValueError, "recordings differ"):
            scenario.compare_captured_result(first, restored, "M.A")
        history.write_bytes(b"authoritative-history")
        output = restored / "output.log"
        original = output.read_text()
        output.write_text(original.replace("exact oracle", "different oracle"))
        with self.assertRaisesRegex(ValueError, "recordings differ"):
            scenario.compare_captured_result(first, restored, "M.A")
        output.write_text(original.replace("FAMILY M.A", "FAMILY M.B"))
        with self.assertRaisesRegex(ValueError, "passing capture case"):
            scenario.compare_captured_result(first, restored, "M.A")
        output.write_text(original)
        history.unlink()
        with self.assertRaisesRegex(ValueError, "histories"):
            scenario.compare_captured_result(first, restored, "M.A")

    def test_single_capture_preserves_actual_verified_history(self):
        catalogue = self.situation_catalogue(self.root, {"M.A": ["alpha", "beta"]})
        self.scenario_sources({})
        with tempfile.TemporaryDirectory() as external, patch.object(scenario, "PROJECT", self.root):
            destination = Path(external).resolve() / "captured"
            args = ["fixture", "capture", "M.A", "--output", str(destination)]
            runtime = scenario.capture_inputs(args)
            def invoke(dll, command, native, *, project, env, stdout, stderr):
                self.assertEqual(command,args)
                self.assertEqual(env["CROSSING_PREPARATION_ASSERTIONS"],"1")
                self.assertEqual(env["CROSSING_INDEX_PREPARATION_OPENINGS"],"1")
                self.assertFalse(destination.exists())
                destination.mkdir()
                for recipe in ("alpha", "beta"):
                    bundle = self.situation_bundle(destination / "catalogue.json", recipe)
                    (bundle / "source.json").write_text(json.dumps(dict(recipe=recipe, origin="simulator-generated",
                        archiveSha256=scenario.digest(bundle / "original.rcm").upper(),
                        inputsSha256=scenario.digest(bundle / "inputs.json").upper(),
                        expectedSha256=scenario.digest(bundle / "expected.json").upper())))
                completed = Path(env["CROSSING_CASE_RECORD_DIR"]) / "simulator/completed"
                completed.mkdir(parents=True)
                history = completed / "full.rcm"
                history.write_bytes(b"actual original recording")
                openings = completed.parent / "openings.json"
                openings.write_text(json.dumps(dict(Case="M.A",Worlds=[dict(Archive=history.name,
                    ArchiveSha256=scenario.digest(history).upper(),Caller="A.cs/Open")])))
                traces=Path(env["CROSSING_CASE_RECORD_DIR"])/"preparation-assertions"
                traces.mkdir()
                (traces/"alpha.json").write_bytes(b'actual assertion observations')
                stdout.write(b"RECORDED A 1 verified, 0 staged\nFAMILY M.A passed elapsed_us=10\nCAPTURED M.A branches=1 commands=1\n")
                stdout.write(f"SCENARIO_OPENINGS M.A {scenario.digest(openings).upper()}\n".encode())
                return 0
            with patch.object(scenario, "invoke", invoke), patch("sys.stdout", new_callable=io.StringIO):
                self.assertEqual(scenario.compare_situation(self.root / "Checks.dll",args,runtime),0)
            self.assertEqual({p.name for p in destination.iterdir()},{"alpha","beta","evidence"})
            self.assertEqual((destination/"evidence/records/simulator/completed/full.rcm").read_bytes(), b"actual original recording")
            self.assertEqual(scenario.capture_result(destination/"evidence","M.A",original=True)[0]["count"],1)
            self.assertEqual((destination/"evidence/records/preparation-assertions/alpha.json").read_bytes(),b"actual assertion observations")
            opening_index = scenario.original_opening_index(destination / "evidence", "M.A")
            self.assertEqual(opening_index, destination / "evidence/records/simulator/openings.json")
            self.assertEqual(json.loads(opening_index.read_bytes())["Worlds"][0]["Archive"],"full.rcm")

    def test_saved_comparison_group_exact_union_and_refusals(self):
        catalogue = self.situation_catalogue(self.root, {"M.A": ["alpha"], "M.B": ["alpha", "beta"], "N.C": ["unused"]})
        alpha = self.situation_bundle(catalogue, "alpha")
        beta = self.situation_bundle(catalogue, "beta")
        self.situation_bundle(catalogue, "unused")
        self.scenario_sources({})
        args = ["fixture", "compare", "M.A", "M.B"]
        with patch.object(scenario, "PROJECT", self.root):
            members, union = scenario.comparison_group_inputs(args)
            self.assertEqual([key for key, _ in members], ["M.A", "M.B"])
            self.assertEqual(set(union), {catalogue, *alpha.iterdir(), *beta.iterdir()})
            self.assertEqual(set(members[0][1]), {catalogue, *alpha.iterdir()})
            for bad, reason in ((args + ["M.A"], "distinct"),
                                (args[:-1] + ["M.Missing"], "Unknown saved situation"),
                                (args[:-1] + ["DUEL_MANAGED.X"], "Long checks require")):
                with self.subTest(bad=bad), self.assertRaisesRegex(ValueError, reason):
                    scenario.comparison_group_inputs(bad)
        with patch.object(scenario, "comparison_inputs", side_effect=[{catalogue: "first"}, {catalogue: "changed"}]):
            with self.assertRaisesRegex(ValueError, "Changed shared"):
                scenario.comparison_group_inputs(args)

    def test_saved_comparison_group_fresh_owned_workers_and_fail_closed(self):
        catalogue = self.situation_catalogue(self.root, {"M.A": ["alpha"], "M.B": ["beta"]})
        alpha = self.situation_bundle(catalogue, "alpha")
        beta = self.situation_bundle(catalogue, "beta")
        self.scenario_sources({})
        dll = self.root / "Tests/bin/Checks.dll"
        dll.parent.mkdir(parents=True)
        for suffix in (".dll", ".deps.json", ".runtimeconfig.json"):
            dll.with_suffix(suffix).write_bytes(suffix.encode())
        compile_input = self.root / "compile-source.cs"
        compile_input.write_text("source")
        args = ["fixture", "compare", "M.A", "M.B"]
        with patch.object(scenario, "PROJECT", self.root), patch.object(tempfile, "tempdir", str(self.root)):
            build = dict(outputs=scenario.siblings(dll), source={"files": {compile_input.name: scenario.digest(compile_input)}})
            selected = scenario.comparison_group_inputs(args)
            for mode in ("pass", "child-failure", "false-success", "changed-input", "pressure", "unowned"):
                with self.subTest(mode=mode), patch.object(scenario, "inputs", return_value=build["source"]):
                    calls, leases, runtimes, recordings = [], [], [], []
                    def slot(resource, wait, project=None):
                        record = {"result": 0} if mode != "unowned" else {}
                        leases.append((resource, project, record))
                        return nullcontext(record)
                    def invoke(assembly, command, host, *, project, env, stdout, stderr):
                        key = command[-1]
                        calls.append(key)
                        runtimes.append(project)
                        recordings.append(Path(env["CROSSING_CASE_RECORD_DIR"]))
                        self.assertEqual(env["CROSSING_CASE_RECORD_DIR"], env["CROSSING_RECORD_DIR"])
                        self.assertTrue(project.is_relative_to(leases[0][1]))
                        self.assertTrue(assembly.is_relative_to(leases[0][1] / "sealed"))
                        self.assertFalse(host)
                        first = key == "M.A"
                        self.assertEqual((project / alpha.relative_to(self.root)).exists(), first)
                        self.assertEqual((project / beta.relative_to(self.root)).exists(), not first)
                        self.assertEqual((project / catalogue.relative_to(self.root)).read_bytes(), catalogue.read_bytes())
                        if mode == "changed-input":
                            compile_input.write_text("different")
                            return 2
                        if mode != "false-success":
                            stdout.write(f"EQUIVALENT {key} branches=1 commands=1\n".encode())
                        return 2 if mode == "child-failure" else 0
                    pressure = [None, SystemExit("memory pressure")] if mode == "pressure" else [None, None]
                    with (patch.object(scenario.isolation, "slot", slot), patch.object(scenario.isolation, "owned", return_value="native"),
                          patch.object(scenario, "_check_menu_pressure", side_effect=pressure), patch.object(scenario, "invoke", invoke),
                          patch("sys.stdout", new_callable=io.StringIO), redirect_stderr(io.StringIO())):
                        if mode in ("changed-input", "unowned", "pressure"):
                            fault = SystemExit if mode == "pressure" else ValueError
                            message = {"changed-input": "inputs or executable changed", "unowned": "fresh native reservation",
                                       "pressure": "memory pressure"}[mode]
                            with self.assertRaisesRegex(fault, message):
                                scenario.compare_situation_group(dll, build, selected)
                        else:
                            self.assertEqual(scenario.compare_situation_group(dll, build, selected),
                                             {"pass": 0, "child-failure": 2, "false-success": 1}[mode])
                    self.assertEqual(calls, ["M.A", "M.B"] if mode == "pass" else [] if mode == "unowned" else ["M.A"])
                    self.assertEqual([x[0] for x in leases], ["native", "managed"] if mode == "pass" else ["native"])
                    self.assertEqual(len(set(runtimes)), len(runtimes))
                    self.assertEqual(len(set(recordings)), len(recordings))
                    if mode == "pass":
                        self.assertEqual(leases[0][2]["result"], 0)
                        self.assertTrue(all(not record.exists() for record in recordings))
                    elif mode not in ("unowned", "pressure"):
                        self.assertTrue(recordings[-1].is_dir())
                    compile_input.write_text("source")

    def test_qualification_preflight_exact_original_candidate_members(self):
        import shutil
        catalogue = self.situation_catalogue(self.root, {"M.A": ["alpha", "beta"]})
        alpha = self.situation_bundle(catalogue, "alpha")
        beta = self.situation_bundle(catalogue, "beta")
        self.scenario_sources({})
        with tempfile.TemporaryDirectory() as outside, patch.object(scenario,"PROJECT",self.root):
            parent=Path(outside).resolve(); original=parent/"old"; original.mkdir()
            case=original/"M.A"; case.mkdir()
            shutil.copytree(alpha,case/"alpha");shutil.copytree(beta,case/"beta")
            evidence=case/"evidence"; completed=evidence/"records/simulator/completed";completed.mkdir(parents=True)
            (completed/"match.rcm").write_bytes(b"actual full history")
            (evidence/"output.log").write_text("RECORDED A 1 verified, 0 staged\nFAMILY M.A passed elapsed_us=10\nCAPTURED M.A branches=2 commands=2\n")
            args=["fixture","qualify-captured",str(original),"M.A","--output",str(parent/"new")]
            rows,output=scenario.qualification_inputs(args)
            self.assertEqual(output,parent/"new")
            self.assertEqual(rows[0][2:],(("alpha","beta"),case,evidence,False))
            relocation=parent/"relocation.json";relocation.write_text("{}")
            retired=[args[0],"qualify-retired",args[2],"--relocation",str(relocation),*args[3:]]
            self.assertEqual(scenario.qualification_inputs(retired),(rows,output,relocation))
            with self.assertRaisesRegex(ValueError,"relocation map"):
                scenario.qualification_inputs([args[0],"qualify-retired",*args[2:]])
            (case/"alpha/inputs.json").write_text("changed")
            with self.assertRaisesRegex(ValueError,"preparation bytes differ"):
                scenario.qualification_inputs(args)

    def test_qualification_preflight_preserves_reached_red_only(self):
        import shutil
        catalogue=self.situation_catalogue(self.root,{"M.A":["alpha"]})
        alpha=self.situation_bundle(catalogue,"alpha");self.scenario_sources({})
        with tempfile.TemporaryDirectory() as outside, patch.object(scenario,"PROJECT",self.root):
            parent=Path(outside).resolve();original=parent/"old";cut=original/"fixture-captures/run-a"
            cut.mkdir(parents=True);shutil.copytree(alpha,cut/"alpha")
            evidence=original/"worker-evidence/M.A"; failed=evidence/"records/failed/run-red";failed.mkdir(parents=True)
            for leaf in ("managed.json","failure.json","history.rcm","checkpoint.rcm"):(failed/leaf).write_bytes(b"actual")
            (failed/"case.json").write_text(json.dumps(dict(suite="M",family="A")))
            output=evidence/"output.log";output.write_text(f"FAMILY M.A failed elapsed_us=10\nPreserved unqualified capture in {cut}\n")
            args=["fixture","qualify-captured",str(original),"M.A","--output",str(parent/"new")]
            rows,_=scenario.qualification_inputs(args)
            self.assertEqual(rows[0][2:],(("alpha",),cut,evidence,True))
            relocation=parent/"relocation.json";relocation.write_text("{}")
            retired=[args[0],"qualify-retired",args[2],"--relocation",str(relocation),*args[3:]]
            with self.assertRaisesRegex(ValueError,"completed original green"):
                scenario.qualification_inputs(retired)
            (failed/"history.rcm").unlink()
            with self.assertRaisesRegex(ValueError,"history.rcm"):
                scenario.qualification_inputs(args)
            # A genuine factory failure predates every world; there is no
            # history to invent, and its exact C# managed pin is sufficient
            # only to classify an empty cut as unreached.
            import hashlib
            shutil.rmtree(cut/"alpha");(failed/"checkpoint.rcm").unlink()
            (failed/"case.json").write_text(json.dumps(dict(suite="M",family="A",format=2,matches=0,hosts=0,expected=None,actual="setup failed",message="setup failed")))
            (failed/"failure.json").write_text(json.dumps(dict(name="A",failingTick=None,expected=None,actual="setup failed",message="setup failed")))
            witness="\n".join(leaf+" "+scenario.digest(failed/leaf).upper() for leaf in ("case.json","failure.json"))
            pin=hashlib.sha256(witness.encode()).hexdigest().upper()
            (failed/"managed.json").write_text(json.dumps(dict(format=1,evidence=pin)))
            self.assertEqual(scenario.original_capture_case(original,"M.A",{"M.A":["alpha"]}),((),cut,evidence,True))
            with self.assertRaisesRegex(ValueError,"No reached"):
                scenario.qualification_inputs(args)
            (failed/"failure.json").write_text("{}")
            with self.assertRaisesRegex(ValueError,"Invalid pinned"):
                scenario.original_capture_case(original,"M.A",{"M.A":["alpha"]})

    def test_saved_situation_refuses_invalid_catalogue_and_required_files(self):
        catalogue = self.situation_catalogue(self.root, {"M.A": ["alpha"]})
        good = catalogue.read_bytes()
        with patch.object(scenario, "PROJECT", self.root):
            def files():
                return list(scenario.runtime_files(["suite", "M"], self.names, False))

            for bad in (b'{"version":true,"cases":{}}',
                        b'{"version":1,"cases":{"M.A":["../alpha"]}}',
                        b'{"version":1,"cases":{"M.A":["alpha","alpha"]}}',
                        b'{"version":1,"cases":{"M.A":["alpha"],"M.A":["beta"]}}',
                        b'{"version":1,"cases":{"M.A":["alpha"],"M.a":["alpha"]}}'):
                with self.subTest(bad=bad), self.assertRaises(ValueError):
                    catalogue.write_bytes(bad)
                    files()
            catalogue.unlink()
            with self.assertRaisesRegex(ValueError, "Missing case evidence file: catalogue.json"):
                files()
            catalogue.write_bytes(good)
            with self.assertRaisesRegex(ValueError, "case directory"):
                files()
            bundle = self.situation_bundle(catalogue, "alpha")
            companion = bundle / "inputs.json"
            companion.unlink()
            with self.assertRaisesRegex(ValueError, "Missing case evidence file: inputs.json"):
                files()
            companion.symlink_to(bundle / "expected.json")
            with self.assertRaisesRegex(ValueError, "linked"):
                files()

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
                self.assertIn("run CASE MATCH [--baseline PRIOR]", text)
                self.assertIn("[--guard-projectile-speed N]", text)
                self.assertNotIn("record MATCH ", text)
            for command in ("missing", "upgrade", "migrate"):
                for args in ([command, "--help"], [command, "sample.rcm"]):
                    with self.assertRaisesRegex(ValueError, "Unknown scenario command"):
                        scenario.main(args)

    def test_retired_commands_cannot_enter_a_batch(self):
        plan = self.root / "plan.json"
        for command in ("migrate", "upgrade"):
            plan.write_text(json.dumps([dict(key="X", args=[command, "a", "b"])]))
            with self.assertRaisesRegex(ValueError, "Unsupported command"):
                self.plan(plan=plan)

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

        opening = self.root / "opening.rcm"
        opening.write_bytes(b"initial")
        renewal = dict(args=["record", "--renewal-roster", "256", "--opening", str(opening)])
        frozen = scenario.freeze_inputs(renewal, self.root / "inputs", copies)
        self.assertEqual(renewal["inputs"], scenario.case_inputs(renewal["args"]))
        self.assertEqual(len(renewal["inputs"]), 1)
        opening.write_bytes(b"changed")
        self.assertNotEqual(renewal["inputs"], scenario.case_inputs(renewal["args"]))
        self.assertEqual(Path(frozen[-1]).read_bytes(), b"initial")
        with self.assertRaisesRegex(ValueError, "Missing value for --opening"):
            scenario.paths(["record", "--opening"])

    def test_staged_verification_pins_adjacent_references_without_changing_plain_replay(self):
        copies = {}
        frozen = self.root / "inputs"
        checks = (("ai", ["--fresh-ai", "1"]), ("workers", ["--movement-roster", "100"]),
                  ("combined", ["--combined-roster", "4000", "--shares", "2100,1900"]),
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

    def test_compare_admits_only_the_same_frozen_inputs(self):
        # The same command and path can name a different recording. Compare
        # after freezing inputs, before admitting any runtime or case work.
        archive = self.root / "match.rcm"
        archive.write_bytes(b"original")
        plan = self.root / "plan.json"
        request = dict(key="verify", args=["verify", str(archive)])
        runner.save(plan, [request])
        prior = [dict(request, inputs=scenario.case_inputs(request["args"]))]
        opts = Namespace(retry=None, compare=self.root / "receipt.json", keys=[], plan=plan, allow_native=0)
        dll = scenario.PROJECT / "Tests/bin/Release/Checks.dll"
        with patch.object(scenario, "reference", return_value=("sealed", prior)), \
                patch.object(scenario, "runtime_files", side_effect=RuntimeError("admitted")) as start:
            for name, expected in (("before", RuntimeError), ("after", ValueError)):
                frozen = self.root / name / "checks/Checks.dll"
                with self.assertRaisesRegex(expected, "admitted" if name == "before" else "workload"):
                    scenario.run_batch(opts, time.monotonic(), self.root, dll, {}, frozen, self.names, schedule=None)
                archive.write_bytes(b"changed")
            start.assert_called_once()

    def test_completion_order_cannot_change_coverage_or_retry(self):
        rows = [dict(row, inputs={}) for row in self.plan("M", "N", allow_native=1)]
        receipt = self.root / "receipt.json"
        def evidence(row, passed):
            folder = self.root / row["key"]
            folder.mkdir(exist_ok=True)
            log = folder / "output.log"
            log.write_text("PASS expected\n" if passed else "FAILED expected\n")
            return dict(row, status=0 if passed else 2, error="expected", pass_lines=int(passed),
                        native=row["key"] == "N", log=scenario.digest(log), recorded=[])
        def collect(*responses, prior=None):
            status = dict(jobs=2, results=[], complete=False, workload=scenario.workload(rows))
            returns = [(i, completion(dict(r, output=str(self.root / r["key"] / "output.log")))) for i, r in responses]
            with patch.object(scenario.submissions, "completed", return_value=returns), patch("builtins.print"):
                return scenario.execute([], rows, status, receipt, prior, time.monotonic(), native_cases={"N"})
        failed = [evidence(row, False) for row in rows]
        self.assertEqual(collect((1, failed[1]), (0, failed[0])), failed)
        self.assertEqual(runner.read(receipt)["firstFailure"], "M")
        self.assertEqual(self.plan(retry=receipt, first=True), self.plan("M"))
        for calls in ((), ((0, failed[0]),), ((0, failed[0]), (0, failed[0])),
                      ((0, failed[1]), (1, failed[0])), ((-1, failed[1]),),
                      ((0, dict(failed[0], inputs={"game": "changed"})), (1, failed[1]))):
            with self.assertRaises(ValueError):
                collect(*calls)
        current = [dict(evidence(row, True), simulation=scenario.simulation(self.root / row["key"], False, []))
                   for row in rows]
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
        answers = []
        for i, row in enumerate(rows):
            folder = self.root / row["key"]
            folder.mkdir()
            log = folder / "output.log"
            log.write_text("FAILED fixture\n")
            answers.append(dict(row, status=1, error="failed", pass_lines=0, native=i == 1,
                                log=scenario.digest(log), recorded=[]))
        status = dict(jobs=2, results=[], complete=False, workload=scenario.workload(rows))
        completed = [(i, completion(dict(answers[j], output=str(self.root / rows[j]["key"] / "output.log"))))
                     for i, j in enumerate(order)]
        with patch.object(scenario.submissions, "completed", return_value=completed), patch("builtins.print"):
            posted = scenario.execute([], rows, status, self.root / "receipt.json", None, time.monotonic(), order,
                                      native_cases={"N"})
        self.assertEqual(posted, answers)
        self.assertEqual(status["firstFailure"], "M")

    def test_live_case_returns_require_owned_evidence_before_partial_receipt(self):
        rows = [dict(row, inputs={}) for row in self.plan("M", "N", allow_native=1)]
        opts = Namespace(allow_native=1, purpose="local", timeout=1, wait=0)

        def run(dll, args, native, *rest, env, stdout, **kwargs):
            records = Path(env["CROSSING_RECORD_DIR"]) / "simulator/completed"
            records.mkdir(parents=True)
            (records / "case.rcm").write_bytes(b"same history")
            stdout.write(b"PASS real assertion\r\nRECORDED case 1 verified, 0 staged\r\n")
            if native and mode in ("actual failure", "forged status"):
                stdout.write(b"FAILED after an earlier passing assertion\n")
                return 3
            if mode == "caught refusal":
                stdout.write(b"ERROR deliberate refusal caught and verified by the suite\n")
            return 0

        def cases(out):
            return [(None, row, out, opts, self.names, {}, row["args"]) for row in rows]

        previous = self.root / "previous"
        previous.mkdir()
        with patch.object(scenario, "invoke", side_effect=run), patch("builtins.print"):
            mode = "previous"
            stale = scenario.submit(cases(previous)[1])
            for mode in ("ordered", "reordered", "missing", "lost", "duplicate", "swapped", "relabeled",
                         "stale", "changed log", "invented assertion", "invented declaration", "changed history",
                         "caught refusal", "actual failure", "forged status", "forged native", "forged envelope"):
                with self.subTest(mode=mode):
                    out = self.root / mode
                    out.mkdir()
                    receipt = out / "receipt.json"
                    state = dict(jobs=2, results=[], complete=False, workload=scenario.workload(rows))

                    def schedule(items, width):
                        first, second = [scenario.submit(item) for _, item in items]
                        if mode == "reordered":
                            yield 1, second
                            yield 0, first
                            return
                        yield 0, first
                        if mode == "missing":
                            return
                        if mode == "lost":
                            raise ChildProcessError("worker vanished")
                        if mode == "duplicate":
                            second.row.update(key="M", args=["suite", "M"])
                            yield 0, second
                            return
                        if mode == "swapped":
                            second = first
                        if mode == "relabeled":
                            second = first._replace(row=dict(first.row, key="N", args=["suite", "N"]))
                        if mode == "stale":
                            second = stale
                        if mode == "changed log":
                            (out / "N/output.log").write_text("PASS changed assertion\n")
                        if mode == "invented assertion":
                            (out / "N/output.log").write_text("RECORDED case 1 verified, 0 staged\n")
                            second.row["log"] = scenario.digest(out / "N/output.log")
                        if mode == "invented declaration":
                            second.row["recorded"] = ["RECORDED other 1 verified, 0 staged"]
                        if mode == "changed history":
                            (out / "N/records/simulator/completed/case.rcm").write_bytes(b"changed history")
                        if mode == "forged status":
                            evidence = second.row
                            evidence.update(status=0, simulation=scenario.simulation(out / "N", True, evidence["recorded"]))
                        if mode == "forged envelope":
                            second = second._replace(native=False, row=dict(second.row,native=False))
                        if mode == "forged native":
                            second.row["native"] = False
                        yield 1, second

                    def collect():
                        return scenario.execute(cases(out), rows, state, receipt, None, time.monotonic(),
                                                native_cases={"N"}, schedule=schedule)

                    if mode in ("ordered", "reordered", "caught refusal", "actual failure"):
                        code = 3 if mode == "actual failure" else 0
                        self.assertEqual([(r["key"], r["status"], r["pass_lines"]) for r in collect()],
                                         [("M", 0, 1), ("N", code, 1)])
                        expected = ["M", "N"]
                    else:
                        error = ChildProcessError if mode == "lost" else ValueError
                        with self.assertRaises(error):
                            collect()
                        expected = ["M"]
                    saved = runner.read(receipt)
                    self.assertEqual([r["key"] for r in saved["results"]], expected)
                    self.assertTrue(all("output" not in r for r in saved["results"]))
                    self.assertFalse(saved["complete"])
                    self.assertFalse((out / "receipt.sha256").exists())

    def test_assertion_markers_and_positive_log_agree(self):
        path = self.root / "output.log"
        path.write_bytes(b"PASSIVE\nPASSING fake\nPASS valid\r\nPASS\tvalid\nPASS\n")
        evidence, _, _ = scenario.case_log(path)
        self.assertEqual(evidence["pass_lines"], 3)
        scenario.check_case_log(path, dict(evidence, status=0))
        path.write_text("PASS valid\nFAILED last probe\n")
        evidence, _, _ = scenario.case_log(path)
        with self.assertRaisesRegex(ValueError, "Failure marker"):
            scenario.check_case_log(path, dict(evidence, status=0))
        scenario.check_case_log(path, dict(evidence, status=1))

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
            self.assertEqual(Path(env["CROSSING_RECORD_DIR"]), self.root / key / "records")
            self.assertEqual(env["CROSSING_CASE_RECORD_DIR"], env["CROSSING_RECORD_DIR"])
            self.assertEqual(env["CROSSING_RECORD_KEEP"], "1000")
            self.assertNotIn("CROSSING_RIDGE_FOCUS", env)
            self.assertNotIn("RIDGE_SEEDS", env)
            projects.append(project)
            stdout.write(b"PASS isolated\n")
            return 0
        with patch.object(scenario, "invoke", side_effect=check), \
             patch.dict(os.environ, CROSSING_RIDGE_FOCUS="1", RIDGE_SEEDS="5", CROSSING_RECORD_KEEP="1",
                        CROSSING_CASE_RECORD_DIR="/unrelated-session"):
            for key in ("one", "two"):
                item = (frozen, dict(key=key, args=["suite", "M"]), self.root,
                        Namespace(timeout=3, wait=5), self.names, {}, ["suite", "M"])
                self.assertEqual(scenario.submit(item).status, 0)
        self.assertNotEqual(projects[0], projects[1])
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

    def test_native_drill_histories_bind_in_run_membership_and_multiplicity(self):
        def make_case(name, payloads, *, native, rcm=None):
            folder = self.root / name
            drills = folder / "records/drill/completed"
            drills.mkdir(parents=True)
            files = []
            for index, body in enumerate(payloads):
                path = drills / f"exercise-{index}.drill"
                path.write_bytes(body)
                files.append(path)
            if rcm is not None:
                sim = folder / "records/simulator/completed"
                sim.mkdir(parents=True)
                (sim / "sim.rcm").write_bytes(rcm)
            total = len(payloads) + int(rcm is not None)
            recorded = [f"RECORDED probe {total} verified, 0 staged"]
            log = folder / "output.log"
            log.write_text("PASS drill fixture\n" + recorded[0] + "\n")
            evidence, _, _ = scenario.case_log(log)
            row = dict(evidence, key=name, args=["suite", "N" if native else "M"], inputs={},
                       status=0, native=native, simulation=scenario.simulation(folder, native, recorded))
            return folder, files, row

        # Positive native drill case: cross-run comparable count stays 0 while
        # all retained .drill bytes are bound independently of filename.
        folder, files, row = make_case("native-drill", [b"one", b"two", b"three"], native=True)
        self.assertEqual(row["simulation"]["count"], 0)
        self.assertEqual(row["simulation"]["sha256"], scenario.fingerprint([]))
        self.assertEqual(row["simulation"]["retained"],
                         dict(count=3, sha256=scenario.fingerprint(sorted(scenario.digest(p) for p in files))))
        scenario.verify_settled_case(folder, None, row)

        renamed = files[2].rename(files[2].with_name("exercise-renamed.drill"))
        scenario.verify_settled_case(folder, None, row)
        files[2] = renamed.rename(files[2])

        # Same-count duplicate substitution must fail closed.
        saved = files[2].read_bytes()
        files[2].write_bytes(files[0].read_bytes())
        with self.assertRaisesRegex(ValueError, "Changed simulated histories"):
            scenario.verify_settled_case(folder, None, row)
        files[2].write_bytes(saved)
        scenario.verify_settled_case(folder, None, row)

        # Missing or extra .drill files fail retention count reconciliation.
        files[2].unlink()
        with self.assertRaisesRegex(ValueError, "Expected 3 verified histories, retained 2"):
            scenario.verify_settled_case(folder, None, row)
        files[2].write_bytes(saved)
        extra = files[0].with_name("exercise-extra.drill")
        extra.write_bytes(b"extra")
        with self.assertRaisesRegex(ValueError, "Expected 3 verified histories, retained 4"):
            scenario.verify_settled_case(folder, None, row)
        extra.unlink()

        # Cross-kind substitution with the same total count is refused.
        files[2].unlink()
        sim = folder / "records/simulator/completed"
        sim.mkdir(parents=True)
        decoy = sim / "decoy.rcm"
        decoy.write_bytes(saved)
        with self.assertRaisesRegex(ValueError, "Changed simulated histories"):
            scenario.verify_settled_case(folder, None, row)
        decoy.unlink()
        files[2].write_bytes(saved)

        # Unpinned legacy receipt and boolean-as-integer count are both refused.
        with self.assertRaisesRegex(ValueError, "Changed simulated histories"):
            scenario.verify_settled_case(folder, None, dict(row, simulation=dict(count=0, sha256=scenario.fingerprint([]))))
        single, single_files, single_row = make_case("native-single", [b"solo"], native=True)
        forged = dict(single_row["simulation"], retained=dict(single_row["simulation"]["retained"], count=True))
        with self.assertRaisesRegex(ValueError, "Changed simulated histories"):
            scenario.verify_settled_case(single, None, dict(single_row, simulation=forged))
        self.assertEqual(len(single_files), 1)

        # Multiplicity is preserved: {A, A, B} cannot be replaced by {A, B, B}.
        multi, multi_files, multi_row = make_case("native-multi", [b"same", b"same", b"other"], native=True)
        scenario.verify_settled_case(multi, None, multi_row)
        multi_files[1].write_bytes(b"other")
        with self.assertRaisesRegex(ValueError, "Changed simulated histories"):
            scenario.verify_settled_case(multi, None, multi_row)

        # Managed control keeps the exact existing schema and rejects substitution.
        managed, managed_files, managed_row = make_case("managed-drill", [b"one", b"two", b"three"], native=False)
        self.assertEqual(managed_row["simulation"]["count"], 3)
        self.assertNotIn("retained", managed_row["simulation"])
        scenario.verify_settled_case(managed, None, managed_row)
        managed_renamed = managed_files[0].rename(managed_files[0].with_name("exercise-alt.drill"))
        scenario.verify_settled_case(managed, None, managed_row)
        managed_files[0] = managed_renamed.rename(managed_files[0])
        managed_files[2].write_bytes(managed_files[0].read_bytes())
        with self.assertRaisesRegex(ValueError, "Changed simulated histories"):
            scenario.verify_settled_case(managed, None, managed_row)
        managed_files[2].unlink()
        with self.assertRaisesRegex(ValueError, "Expected 3 verified histories, retained 2"):
            scenario.verify_settled_case(managed, None, managed_row)

        # Native family join, per-part ownership, and part reuse bind .drill bytes.
        suite_row = dict(key="NF", args=["suite", "N"], inputs={})
        names = {"N": dict(entry("N", True), localFamilies=True, recording="PrivateHost")}
        jobs = [dict(key=f"N.{part}", suite="N", ticket=token * 64, privateHost=True,
                     hostEvidence=False, command=["--suite-jobs", "N"], resource="native")
                for part, token in (("alpha", "A"), ("beta", "B"))]
        suite_dir = self.root / "NF"
        parts_dir = suite_dir / "parts"
        parts_dir.mkdir(parents=True)
        completions = {}
        for job, bodies in zip(jobs, ([b"p0-a", b"p0-b"], [b"p1-a", b"p1-b"]), strict=True):
            part = parts_dir / job["key"]
            drills = part / "records/drill/completed"
            drills.mkdir(parents=True)
            for idx, body in enumerate(bodies):
                (drills / f"ex-{idx}.drill").write_bytes(body)
            log = part / "output.log"
            log.write_text(f"PASS {job['key']}\nRECORDED {job['key']} {len(bodies)} verified, 0 staged\n"
                           f"FAMILY {job['key']} passed elapsed_us=1\nSTAGE verified {job['key']} {job['ticket']}\n")
            with patch("builtins.print"):
                done = scenario.finish_case(suite_row, part, suite_row["args"], True, job, 0, time.monotonic(), {})
            self.assertEqual(done.status, 0)
            completions[job["ticket"]] = dict(done.row, output=str(log))
        joined = scenario.joined_family((None, suite_row, self.root, None, names, {}, suite_row["args"]),
                                        jobs, completions).row
        self.assertEqual(joined["simulation"]["count"], 0)
        self.assertEqual(joined["simulation"]["retained"]["count"], 4)
        scenario.verify_settled_case(suite_dir, jobs, joined)
        left = parts_dir / jobs[0]["key"] / "records/drill/completed/ex-0.drill"
        right = parts_dir / jobs[1]["key"] / "records/drill/completed/ex-0.drill"
        left_bytes, right_bytes = left.read_bytes(), right.read_bytes()
        left.write_bytes(right_bytes)
        right.write_bytes(left_bytes)
        with self.assertRaisesRegex(ValueError, "Changed simulated histories"):
            scenario.verify_settled_case(suite_dir, jobs, joined)
        left.write_bytes(left_bytes)
        right.write_bytes(right_bytes)
        scenario.verify_settled_case(suite_dir, jobs, joined)
        proofs = scenario.archive_parts(dict(results=[joined]), suite_row, jobs)
        renamed_part_drill = left.rename(left.with_name("ex-renamed.drill"))
        restored = scenario.restore_part(self.root / "restored-native-drill", parts_dir / jobs[0]["key"],
                                         jobs[0], suite_row, proofs[jobs[0]["ticket"]], "prior")
        self.assertIsNotNone(restored)
        renamed_part_drill.write_bytes(b"p0-b")
        refused = self.root / "refused-native-drill"
        self.assertIsNone(scenario.restore_part(refused, parts_dir / jobs[0]["key"],
                                                jobs[0], suite_row, proofs[jobs[0]["ticket"]], "prior"))
        self.assertFalse(refused.exists())

    def test_native_drill_comparison_separates_stdio_nondeterminism_from_controls(self):
        def build_run(tag, key, *, native, drills, rcm=None):
            out = self.root / tag
            folder = out / key
            if drills:
                drill_dir = folder / "records/drill/completed"
                drill_dir.mkdir(parents=True)
                for index, body in enumerate(drills):
                    (drill_dir / f"exercise-{index}.drill").write_bytes(body)
            if rcm is not None:
                sim_dir = folder / "records/simulator/completed"
                sim_dir.mkdir(parents=True)
                (sim_dir / "sim.rcm").write_bytes(rcm)
            folder.mkdir(parents=True, exist_ok=True)
            total = len(drills) + int(rcm is not None)
            recorded = [f"RECORDED probe {total} verified, 0 staged"] if total else []
            log = folder / "output.log"
            log.write_text("PASS compare fixture\n" + "".join(line + "\n" for line in recorded))
            evidence, _, _ = scenario.case_log(log)
            row = dict(evidence, key=key, args=["suite", key], inputs={}, status=0, native=native,
                       simulation=scenario.simulation(folder, native, recorded))
            return out, row

        def compare(run_tag, key, *, native, prior_row, current_row):
            out = self.root / run_tag
            rows = [dict(key=key, args=["suite", key], inputs={})]
            status = dict(jobs=1, results=[], complete=False, workload=scenario.workload(rows))
            receipt = out / "receipt.json"
            delivered = completion(dict(current_row, output=str(out / key / "output.log")))
            native_cases = {key} if native else set()
            with patch.object(scenario.submissions, "completed", return_value=[(0, delivered)]), patch("builtins.print"):
                return scenario.execute([], rows, status, receipt, [prior_row], time.monotonic(),
                                        native_cases=native_cases)[0]

        # Native drills with fresh stdio bytes pass cross-run comparison while
        # still binding each run's own retained files against substitution.
        _, prior_native = build_run("native-run1", "N", native=True, drills=[b"r1-a", b"r1-b", b"r1-c"])
        out_native, current_native = build_run("native-run2", "N", native=True, drills=[b"r2-a", b"r2-b", b"r2-c"])
        self.assertNotEqual(prior_native["simulation"]["retained"]["sha256"],
                            current_native["simulation"]["retained"]["sha256"])
        settled = compare("native-run2", "N", native=True, prior_row=prior_native, current_row=current_native)
        self.assertEqual(settled["status"], 0)
        self.assertEqual(settled["simulation"], current_native["simulation"])
        scenario.verify_settled_case(out_native / "N", None, settled)
        (out_native / "N/records/drill/completed/exercise-2.drill").write_bytes(b"r2-a")
        with self.assertRaisesRegex(ValueError, "Changed simulated histories"):
            scenario.verify_settled_case(out_native / "N", None, settled)

        # Managed drills stay deterministic across cross-run comparisons.
        _, prior_managed = build_run("managed-run1", "M", native=False, drills=[b"r1-a", b"r1-b", b"r1-c"])
        _, current_managed = build_run("managed-run2", "M", native=False, drills=[b"r2-a", b"r2-b", b"r2-c"])
        mismatch = compare("managed-run2", "M", native=False, prior_row=prior_managed, current_row=current_managed)
        self.assertEqual(mismatch["status"], 1)
        self.assertEqual(mismatch["error"], "simulation differs from reference")

        # Mixed native suites still compare deterministic .rcm histories across runs
        # while allowing nondeterministic native .drill bytes to vary.
        _, prior_mixed = build_run("mixed-run1", "N", native=True, drills=[b"stdio-1"], rcm=b"deterministic-rcm")
        _, same_rcm = build_run("mixed-run2", "N", native=True, drills=[b"stdio-2"], rcm=b"deterministic-rcm")
        passed_mixed = compare("mixed-run2", "N", native=True, prior_row=prior_mixed, current_row=same_rcm)
        self.assertEqual(passed_mixed["status"], 0)
        _, changed_rcm = build_run("mixed-run3", "N", native=True, drills=[b"stdio-1"], rcm=b"regressed-rcm")
        failed_mixed = compare("mixed-run3", "N", native=True, prior_row=prior_mixed, current_row=changed_rcm)
        self.assertEqual(failed_mixed["status"], 1)
        self.assertEqual(failed_mixed["error"], "simulation differs from reference")

    def test_drill_observations_bind_verified_bodies_across_reseal_and_reuse(self):
        import hashlib
        from feature_evidence import DRILL_CASES, DRILL_LINK_CASES
        import test_checks
        import test_feature_evidence

        def obs(case_id, name, facts):
            return "SCENARIO_OBSERVATION " + json.dumps(dict(Schema=1, CaseId=case_id, Name=name, Facts=facts)) + "\n"

        def write_drill_suite(tag, *, pause_tick=2, stdio_offset=0, drop_observation=None):
            out = self.root / tag
            folder = out / "DRILL"
            records = folder / "records"
            lines, managed_paths, stdio_paths = [], [], {}
            for family in DRILL_CASES:
                if family in DRILL_LINK_CASES:
                    passage = DRILL_LINK_CASES[family]
                    raw_obs = test_feature_evidence.drill_link_observations(passage, pause_tick=pause_tick)
                    bound, recorded, paths = test_checks.write_drill_histories(
                        records, raw_obs, stdio=True, tick_offset=stdio_offset, prefix=f"stdio-{passage.lower()}")
                    stdio_paths[passage] = paths[0]
                elif family == "DRILL.Managed":
                    bound, recorded, managed_paths = test_checks.write_drill_histories(
                        records, test_checks.drill_observations(family), stdio=False, prefix="managed")
                else:
                    bound, recorded = test_checks.drill_observations(family), []
                for name, facts in bound:
                    if drop_observation == (family, name):
                        continue
                    lines.append(obs(family, name, facts))
                lines.extend(line + "\n" for line in recorded)
                lines.append("SCENARIO_TIMING " + json.dumps(test_checks.family_fixture_timing(family)) + "\n")
                lines.append(f"FAMILY {family} passed elapsed_us=5\n")
            (folder / "output.log").write_text("".join(lines))
            row = dict(key="DRILL", args=["suite", "DRILL"], inputs={})
            with patch("builtins.print"):
                done = scenario.finish_case(row, folder, row["args"], True, None, 0, time.monotonic(), {})
            return out, folder, managed_paths, stdio_paths, done

        def write_drill_managed_suite(tag, *, drop_observation=None):
            out = self.root / tag
            folder = out / "DRILL_MANAGED"
            bound, recorded, managed_paths = test_checks.write_drill_histories(
                folder / "records", test_feature_evidence.drill_managed_observations(), stdio=False, prefix="managed")
            lines = [obs("DRILL_MANAGED", name, facts) for name, facts in bound if name != drop_observation]
            lines.append(obs("DRILL_MANAGED", "case-complete", dict(Owner="DrillScenarios.Managed", Passed=True)))
            lines.extend(line + "\n" for line in recorded)
            (folder / "output.log").write_text("".join(lines))
            row = dict(key="DRILL_MANAGED", args=["suite", "DRILL_MANAGED"], inputs={})
            with patch("builtins.print"):
                done = scenario.finish_case(row, folder, row["args"], False, None, 0, time.monotonic(), {})
            return out, folder, managed_paths, done

        def reseal(folder, row):
            return dict(row, simulation=scenario.simulation(folder, row["native"], row["recorded"]))

        # Full DRILL suite (26 managed + 3 stdio = 29 real typed observations and .drill histories).
        _, drill_dir, m_files, s_files, done = write_drill_suite("drill-ok")
        self.assertEqual(done.status, 0, done.row)
        self.assertEqual((len(m_files), len(s_files)), (26, 3))
        drill_row = done.row
        self.assertEqual(drill_row["simulation"]["count"], 0)
        self.assertEqual(drill_row["simulation"]["retained"]["count"], 29)
        scenario.verify_settled_case(drill_dir, None, drill_row)
        scenario.case_log(drill_dir / "output.log")

        # Filename independence for both managed and native stdio files.
        alt_m = m_files[-1].rename(m_files[-1].with_name("exercise-alt-m.drill"))
        alt_s = s_files["Safe"].rename(s_files["Safe"].with_name("exercise-alt-s.drill"))
        scenario.verify_settled_case(drill_dir, None, drill_row)
        m_files[-1], s_files["Safe"] = alt_m.rename(m_files[-1]), alt_s.rename(s_files["Safe"])

        # Resealed substitutions (managed/managed, same-Case HiddenUntilContact multiplicity,
        # stdio/stdio, cross-kind managed<->stdio), forged bodies, corrupt bodies, malformed bytes, decoy .rcm.
        orig_m0, orig_m1, orig_rescue = m_files[0].read_bytes(), m_files[1].read_bytes(), m_files[-1].read_bytes()
        orig_s_unknown, orig_s_safe = s_files["Unknown"].read_bytes(), s_files["Safe"].read_bytes()
        forged_managed, _ = test_checks.encode_drill_recording(
            test_feature_evidence.drill_managed_observations()[-2][1]["Recordings"][0], stdio=False, tick_offset=99)
        forged_stdio, _ = test_checks.encode_drill_recording(
            test_feature_evidence.drill_link_observations("Safe")[-1][1]["Recordings"][0], stdio=True, tick_offset=99)
        non_json = b"not-json"
        for target, payload, message in (
            (m_files[1], orig_m0, "drill recordings"),
            (m_files[-1], orig_m1, "drill recordings"),
            (s_files["Safe"], orig_s_unknown, "drill recordings"),
            (m_files[-1], orig_s_safe, "drill recordings"),
            (s_files["Safe"], orig_m0, "drill recordings"),
            (m_files[-1], bytes([orig_rescue[0] ^ 1]) + orig_rescue[1:], "Corrupt drill recording"),
            (s_files["Safe"], bytes([orig_s_safe[0] ^ 1]) + orig_s_safe[1:], "Corrupt drill recording"),
            (m_files[-1], forged_managed, "drill recordings"),
            (s_files["Safe"], forged_stdio, "drill recordings"),
            (m_files[-1], b"short", "Invalid drill recording length"),
            (s_files["Safe"], non_json + hashlib.sha256(non_json).digest(), "Malformed drill recording"),
        ):
            saved = target.read_bytes()
            target.write_bytes(payload)
            with self.assertRaisesRegex(ValueError, message):
                scenario.verify_settled_case(drill_dir, None, reseal(drill_dir, drill_row))
            target.write_bytes(saved)

        m_files[-1].unlink()
        decoy = drill_dir / "records/simulator/completed/decoy.rcm"
        decoy.parent.mkdir(parents=True)
        decoy.write_bytes(orig_rescue)
        with self.assertRaisesRegex(ValueError, "Unexpected simulator recording"):
            scenario.verify_settled_case(drill_dir, None, reseal(drill_dir, drill_row))
        decoy.unlink()
        m_files[-1].write_bytes(orig_rescue)

        # Native cross-run --compare allows fresh stdio pause ticks and stdio fingerprints
        # while binding each invocation's own 29 retained recordings on disk.
        out2, drill_dir2, _, _, done2 = write_drill_suite("drill-run2", pause_tick=17, stdio_offset=15)
        self.assertEqual(done2.status, 0, done2.row)
        self.assertNotEqual(drill_row["simulation"]["retained"]["sha256"],
                            done2.row["simulation"]["retained"]["sha256"])
        rows = [dict(key="DRILL", args=["suite", "DRILL"], inputs={})]
        status = dict(jobs=1, results=[], complete=False, workload=scenario.workload(rows))
        delivered = completion(dict(done2.row, output=str(drill_dir2 / "output.log")))
        with patch.object(scenario.submissions, "completed", return_value=[(0, delivered)]), patch("builtins.print"):
            settled = scenario.execute([], rows, status, out2 / "receipt.json", [drill_row],
                                       time.monotonic(), native_cases={"DRILL"})[0]
        self.assertEqual(settled["status"], 0)
        scenario.verify_settled_case(drill_dir2, None, settled)

        # Direct DRILL_MANAGED (26 real typed observations and .drill histories, real direct owner).
        _, dm_dir, dm_files, dm_done = write_drill_managed_suite("dm-ok")
        self.assertEqual(dm_done.status, 0, dm_done.row)
        self.assertEqual(len(dm_files), 26)
        dm_row = dm_done.row
        scenario.verify_settled_case(dm_dir, None, dm_row)
        scenario.case_log(dm_dir / "output.log")
        dm_orig = dm_files[-1].read_bytes()
        for payload, message in (
            (dm_files[0].read_bytes(), "drill recordings"),
            (bytes([dm_orig[0] ^ 1]) + dm_orig[1:], "Corrupt drill recording"),
            (orig_s_safe, "Unexpected stdio drill recording"),
        ):
            dm_files[-1].write_bytes(payload)
            with self.assertRaisesRegex(ValueError, message):
                scenario.verify_settled_case(dm_dir, None, reseal(dm_dir, dm_row))
        dm_files[-1].write_bytes(dm_orig)

        # Missing drill-case/ observations fail closed through the real typed verifier.
        with self.assertRaisesRegex(ValueError, "Missing, repeated or substituted observations"):
            write_drill_suite("drill-missing-managed", drop_observation=("DRILL.Managed", "drill-case/Rescue"))
        with self.assertRaisesRegex(ValueError, "Missing, repeated or substituted observations"):
            write_drill_suite("drill-missing-stdio", drop_observation=("DRILL.CheckLink.Safe", "drill-case/CheckLink-Safe"))
        with self.assertRaisesRegex(ValueError, "Missing, repeated or substituted observations"):
            write_drill_managed_suite("dm-missing-rescue", drop_observation="drill-case/Rescue")

        # Real family_log / restore_part boundary for both DRILL.Managed and DRILL.CheckLink.Safe.
        suite_row = dict(key="DRILL", args=["suite", "DRILL"], inputs={})
        for key, token, native_part, raw_obs, swap_payload in (
            ("DRILL.Managed", "A", False, test_checks.drill_observations("DRILL.Managed"), None),
            ("DRILL.CheckLink.Safe", "B", True, test_checks.drill_observations("DRILL.CheckLink.Safe"), orig_s_unknown),
        ):
            job = dict(key=key, suite="DRILL", ticket=token * 64, privateHost=native_part,
                       hostEvidence=False, command=["--suite-jobs", "DRILL"],
                       resource="native" if native_part else "managed", timing=True)
            part_dir = self.root / f"part-{token}"
            bound, recorded, part_files = test_checks.write_drill_histories(
                part_dir / "records", raw_obs, stdio=native_part, prefix=f"part-{token}")
            part_log = part_dir / "output.log"
            part_log.write_text(
                "".join(obs(key, name, facts) for name, facts in bound)
                + "".join(line + "\n" for line in recorded)
                + "SCENARIO_TIMING " + json.dumps(test_checks.family_fixture_timing(key)) + "\n"
                + f"FAMILY {key} passed elapsed_us=5\n"
                + f"STAGE verified {key} {job['ticket']}\n")
            report, digest = scenario.family_log(part_log, job, 0, scenario.digest(part_log))
            proof = dict(log=report["log"], assertions=digest,
                         simulation=scenario.simulation(part_dir, native_part, report["recorded"]))
            self.assertIsNotNone(scenario.restore_part(self.root / f"restored-{token}", part_dir, job,
                                                       suite_row, proof, "prior"))
            target = part_files[-1]
            orig_bytes = target.read_bytes()
            substitute = part_files[0].read_bytes() if swap_payload is None else swap_payload
            for payload, message in (
                (substitute, "drill recordings"),
                (bytes([orig_bytes[0] ^ 1]) + orig_bytes[1:], "Corrupt drill recording"),
            ):
                target.write_bytes(payload)
                with self.assertRaisesRegex(ValueError, message):
                    scenario.family_log(part_log, job, 0, report["log"])
                resealed = dict(proof, simulation=scenario.simulation(part_dir, native_part, report["recorded"]))
                self.assertIsNone(scenario.restore_part(self.root / f"refused-{token}", part_dir, job,
                                                        suite_row, resealed, "prior"))
            target.write_bytes(orig_bytes)

    def test_drill_timing_binds_to_primary_history_including_reset(self):
        import hashlib
        from feature_evidence import drill_child_name
        from test_feature_evidence import drill_managed_observations

        key = "DRILL.Managed"
        job = dict(key=key, ticket="A" * 64, timing=True)
        folder = self.root / "records/drill/completed"
        folder.mkdir(parents=True)
        log = self.root / "output.log"
        observations = drill_managed_observations()
        spans = []
        mixed = drill_child_name("Mixed")
        paused = drill_child_name("PausedOrders")

        def encoded_line(marker, value):
            return marker + " " + json.dumps(value) + "\n"

        for name, facts in observations:
            if name == "drill-recovery":
                continue
            ticks = 0
            for index, row in enumerate(facts["Recordings"]):
                title = row["Case"]
                finish = 0 if title in {"Mixed", "Reversal", "Warning"} else row["Tick"]
                marks = [dict(Generation=1, Tick=0)]
                if title == "Mixed":
                    marks.append(dict(Generation=1, Tick=3))
                if title == "PausedOrders":
                    marks.extend((dict(Generation=1, Tick=0, Order=dict(Accepted=False)),
                                  dict(Generation=1, Tick=1, Order=dict(Accepted=True))))
                if title in {"Mixed", "Warning"}:
                    marks.append(dict(Generation=2, Tick=0, Order=dict(Accepted=True)))
                else:
                    marks.append(dict(Generation=1, Tick=finish))
                marks[-1]["Digest"] = row["Digest"]
                row.update(Generation=marks[-1]["Generation"], ReplayGeneration=marks[-1]["Generation"],
                           Tick=finish, ReplayTick=finish, Operations=len(marks), Marks=len(marks), Staged=0,
                           Orders=int(title in {"Mixed", "Warning", "PausedOrders"}), Refused=int(title == "PausedOrders"))
                data = dict(Case=title, Rate=30, StdioReference=False, Marks=marks)
                blob = json.dumps(data).encode()
                checksum = hashlib.sha256(blob).digest()
                row["Fingerprint"] = checksum.hex().upper()
                (folder / f"{name.replace('/', '-')}-{index}.drill").write_bytes(blob + checksum)
                ticks += 3 if title == "Mixed" else finish
            if ticks:
                spans.append(dict(Schema=1, CaseId=key, Name=name, LiveUs=ticks, LiveTicks=ticks,
                                  HeldSteps=0, ActorRows=ticks * 12,
                                  AcceptedOrders=sum(row["Orders"] for row in facts["Recordings"]),
                                  RejectedOrders=sum(row["Refused"] for row in facts["Recordings"])))

        def read(spans, *, clock=None):
            totals = {field: sum(row[field] for row in spans) for field in scenario.SPAN_TOTALS}
            if clock is None:
                clock = self.timing_marker(key, SpanCount=len(spans), WallUs=totals["LiveUs"]+6, **totals)
            log.write_text("".join(encoded_line("SCENARIO_OBSERVATION",
                                                dict(Schema=1, CaseId=key, Name=name, Facts=facts))
                                   for name, facts in observations)
                           + clock + "".join(encoded_line("SCENARIO_SPAN", span) for span in spans)
                           + f"FAMILY {key} passed elapsed_us=5\n"
                           + f"STAGE verified {key} {job['ticket']}\n")
            scenario.case_log(log)
            return scenario.family_log(log, job, 0, scenario.digest(log))

        report, _ = read(spans)
        primary = {row["Name"]: row for row in report["caseMetrics"][0]["Spans"]}
        self.assertEqual(primary[mixed]["LiveTicks"], 3)
        self.assertEqual(primary[paused]["RejectedOrders"], 1)
        self.assertNotIn(drill_child_name("Reversal"), primary)
        self.assertNotIn(drill_child_name("Warning"), primary)
        for bad in (spans[1:], [spans[1], spans[0], *spans[2:]], [*spans, spans[-1]],
                    [dict(spans[0], LiveTicks=spans[0]["LiveTicks"]+1), *spans[1:]],
                    [dict(row, AcceptedOrders=row["AcceptedOrders"]+1) if row["Name"] == mixed else row
                     for row in spans]):
            with self.assertRaises(ValueError):
                read(bad)
        with self.assertRaises(ValueError):
            read(spans, clock="")

    def test_prebuild_suite_policy_and_local_scope(self):
        # Independent release expectations. Review these when moving any
        # suite into or out of the official run or changing family ownership.
        official = {"SCALE", "SCALE_OPENING", "DUEL_MANAGED", "NETWORK", "STANDARD"}
        sharded = {"SCALE", "SCALE_OPENING", "DUEL_MANAGED", "NETWORK"}
        self.assertEqual(scenario.suite_policy("OfficialSuites"), official)
        self.assertEqual(scenario.suite_policy("ShardedSuites"), sharded)
        for key in official:
            with self.subTest(key=key), self.assertRaisesRegex(ValueError, "purpose official"):
                scenario.require_scope("local", scenario.requested_suites([["suite", key]]))
        scenario.require_scope("local", {"BOARD_LIBRARY", "LAYOUT", "DRILL"})
        with self.assertRaises(ValueError):
            scenario.suite_policy("Unregistered")

    def test_prebuild_requires_the_live_literal_pair(self):
        # No compiler, host or jobs. A valid concatenation is deliberately
        # outside this pre-build format, even beside a plausible decoy.
        actual = scenario.SUITE_PROGRAM.read_text()
        path = self.root / "Checks.cs"
        with patch.object(scenario, "SUITE_PROGRAM", path):
            for field in ("OfficialSuites", "ShardedSuites"):
                start = actual.rindex("internal", 0, actual.index(field))
                end = actual.index(";", actual.index(field)) + 1
                original = actual[start:end]
                keys = original.split('"')[1]
                first, rest = keys.split(" ", 1)
                split = original.replace(keys, first + ' " + "' + rest)
                decoy = original.replace(keys, "LAYOUT")
                formatted = original.replace("internal", "internal\n   ").replace("=", "\t=\n ")
                path.write_text(actual[:start] + formatted + actual[end:])
                self.assertEqual(scenario.suite_policy(field), set(keys.split()))
                for bad in ("", original + "\n" + original, original.replace(keys, ""),
                            original.replace(keys, keys + " " + first), original.replace(keys, keys.lower()),
                            original.replace(keys, first + "  " + rest), original.replace("NETWORK", "NEWORK"),
                            split, "// " + decoy + "\n" + split, "/*\n" + decoy + "\n*/\n" + split,
                            "#if false\n" + decoy + "\n#endif\n" + split,
                            'const string Decoy = """\n' + decoy + '\n""";\n' + split):
                    path.write_text(actual[:start] + bad + actual[end:])
                    with self.subTest(field=field, source=bad):
                        with self.assertRaises(ValueError):
                            scenario.suite_policy(field)
                        with self.assertRaises(ValueError):
                            scenario.require_scope("local", {"LAYOUT"})
            # The owner can add a legitimate restriction without changing
            # the Python reader or maintaining another list of restricted keys.
            path.write_text(actual.replace('STANDARD";', 'STANDARD LAYOUT";', 1))
            with self.assertRaisesRegex(ValueError, "purpose official"):
                scenario.require_scope("local", {"LAYOUT"})

    def test_official_scope_and_seal_before_preparation(self):
        # A retry and a recorded regression can each reach an entire suite.
        # Keep malformed controls and exact sealed-input verification here,
        # without a compiler, a native helper or a gameplay reservation.
        import workspace
        root = self.root / "work"
        project = root / "Crossing"
        root.mkdir(mode=0o700)
        project.mkdir()
        bundle = self.root / "bundle"
        bundle.mkdir()
        (bundle / "managed.json").write_text("{}")
        (bundle / "case.json").write_text('{"suite":"NETWORK"}')
        plan = self.root / "commands.json"
        retry = self.root / "prior.json"
        out = self.root / "never"
        calls = [dict(key="innocent", args=["suite", "DUEL_MANAGED"])]
        runner.save(plan, calls)
        runner.save(retry, dict(results=[dict(calls[0], status=1)]))
        with patch.object(scenario, "PROJECT", project), patch.object(scenario, "prepare", side_effect=InterruptedError), \
                patch.object(scenario.isolation, "producer", return_value=nullcontext({})), \
                patch.object(scenario.isolation, "require_counter_access"):
            for args in (["suite", "STANDARD"], ["regress", str(bundle)],
                         ["regress", "--allow-native", "1", str(bundle)],
                         ["batch", "--out", str(out), "SCALE_OPENING"],
                         ["batch", "--out", str(out), "--plan", str(plan)],
                         ["batch", "--out", str(out), "--retry", str(retry), "--first"],
                         ["--purpose", "official", "--purpose", "local", "suite", "SCALE"]):
                with self.subTest(args=args), self.assertRaisesRegex(ValueError, "purpose"):
                    scenario.main(args)
                self.assertFalse(out.exists())
            official = ["--purpose", "official", "suite", "NETWORK"]
            with self.assertRaisesRegex(ValueError, "sealed"):
                scenario.main(official)
            payload = project / "fixture"
            payload.write_bytes(b"valid")
            runner.save(root/workspace.SEAL, dict(path=str(root), device=root.stat().st_dev,
                        inode=root.stat().st_ino, version=1, executables=[], revision="fixture", changes=[],
                        files=workspace.files(root)))
            with self.assertRaisesRegex(ValueError, "private source inventory"):
                scenario.main(official)
            seal = runner.read(root/workspace.SEAL)
            runner.save(root/workspace.SEAL, dict(seal, privateSources=workspace.source_rights.inventory_id()))
            with self.assertRaises(InterruptedError):
                scenario.main(official)
            seal = runner.read(root/workspace.SEAL)
            runner.save(root/workspace.SEAL, dict(seal, changes=[["Crossing/fixture", "old", "new"]]))
            with self.assertRaisesRegex(ValueError, "unmodified release"):
                scenario.main(official)
            runner.save(root/workspace.SEAL, seal)
            payload.write_bytes(b"changed")
            with self.assertRaisesRegex(ValueError, "Staged input changed"):
                scenario.main(official)
            with self.assertRaises(InterruptedError):
                scenario.main(["suite", "SITING"])

    def test_only_compiled_managed_families_run_as_local_tickets(self):
        names = {"M": dict(entry("M"), recording="Managed", localFamilies=True), "N": entry("N", True)}
        opts = Namespace(purpose="local", wait=12, opening_pair=None)
        rows = [{"args": ["suite", key], "key": key} for key in names]
        job = dict(key="M.gather", suite="M", resource="native", ticket="C"*64, openings=False)
        with patch.object(scenario.isolation, "slot", return_value=nullcontext()), \
             patch.object(scenario, "discover_jobs", return_value=[job]) as discover:
            plans = scenario.suite_jobs(rows, "sealed", names, opts)
            self.assertEqual(set(plans), {"M"})
            self.assertEqual(discover.call_args.args, ("sealed", ["--suite-jobs", "M"]))
            exact, = plans["M"]
            self.assertEqual(exact["command"], ["--suite-jobs", "M"])
            official = Namespace(purpose="official", wait=12, opening_pair=None)
            self.assertEqual(scenario.suite_jobs(rows, "sealed", names, official), {})
            scale = dict(key="SCALE", args=["suite","SCALE"])
            opening = dict(job, suite="SCALE", key="SCALE.OpeningDeliveries.delivery.68231W.request-0.slot-1",
                           resource="managed", openings=True)
            ordinary = dict(job, suite="SCALE", key="SCALE.ScaleOpenings", ticket="D"*64,
                            resource="managed", openings=False)
            for partial in ([opening], [ordinary]):
                discover.return_value = partial
                with self.assertRaisesRegex(ValueError, "opening ownership"):
                    scenario.suite_jobs([*rows, scale], "sealed", dict(names, SCALE=entry("SCALE")), official)
            discover.return_value = [ordinary, opening]
            scopes = scenario.suite_jobs([*rows, scale], "sealed", dict(names, SCALE=entry("SCALE")), official)
            self.assertEqual(set(scopes), {"SCALE"})
            self.assertEqual(discover.call_args.args, ("sealed", ["--purpose", "official", "--suite-jobs", "SCALE"]))
            for change in (dict(resource="managed"), dict(openings=True)):
                discover.return_value = [dict(job, **change)]
                with self.assertRaises(ValueError):
                    scenario.suite_jobs(rows, "sealed", names, opts)
            for key in ("N", "SCALE"):
                bad = {key: dict(names["N"] if key == "N" else names["M"], key=key, localFamilies=True)}
                with self.assertRaises(ValueError):
                    scenario.suite_jobs(rows, "sealed", bad, opts)
        with patch.object(scenario.isolation, "slot", return_value=nullcontext({"pressure":{"degraded":False}})), \
             patch.object(scenario.runner, "command", return_value=Namespace(returncode=0)) as execute:
            self.assertEqual(scenario.invoke("sealed", ["suite", "M"], False, fragment=exact), 0)
            self.assertEqual(scenario.isolation.slot.call_args.args[0], "native")
            self.assertEqual(execute.call_args.args[0], ["dotnet", "sealed", "--suite-jobs", "M", "C"*64])
            for change in (dict(command=["--stage-defaults"]), dict(command=["--suite-jobs","M","--paired"]),
                           dict(command=["--purpose","official"]), dict(ticket="invalid"), dict(suite="N"),
                           dict(resource="managed"), dict(openings=True)):
                with self.assertRaises(ValueError):
                    scenario.invoke("sealed", ["suite", "M"], False, fragment=dict(exact, **change))
            for args in (["suite","M","extra"], ["suite","SCALE"], ["regress","dummy"]):
                with self.assertRaises(ValueError):
                    scenario.invoke("sealed", args, False, fragment=exact)
            execute.assert_called_once()

    def test_local_private_host_ticket_requires_profile_opt_in_and_exact_host(self):
        row = dict(key="P", args=["suite", "P"])
        names = {"P": dict(entry("P", True), localFamilies=True, recording="PrivateHost")}
        compiled = dict(key="P.lifecycle", suite="P", resource="native", ticket="A"*64,
                        openings=False, hostEvidence=True)
        opts = Namespace(purpose="local", allow_native=False, wait=0, timeout=1, opening_pair=None)
        with patch.object(scenario.isolation, "slot", return_value=nullcontext()), \
             patch.object(scenario, "discover_jobs", return_value=[compiled]) as discover:
            with self.assertRaisesRegex(ValueError, "explicit native opt-in"):
                scenario.suite_jobs([row], "sealed", names, opts)
            discover.assert_not_called()
            opts.allow_native = True
            job, = scenario.suite_jobs([row], "sealed", names, opts)["P"]
            self.assertTrue(job["privateHost"])
            for broken in (dict(compiled, hostEvidence="true"), dict(compiled, resource="managed")):
                discover.return_value = [broken]
                with self.assertRaises(ValueError):
                    scenario.suite_jobs([row], "sealed", names, opts)
            official = Namespace(purpose="official", allow_native=True, wait=0, opening_pair=None)
            self.assertEqual(scenario.suite_jobs([row], "sealed", names, official), {})

        host = self.root / "Builds/Host/CrossingServer"
        host.parent.mkdir(parents=True)
        host.write_bytes(b"sealed host")
        host.chmod(0o500)
        pinned = scenario.digest(host)
        with patch.object(scenario.isolation, "slot", return_value=nullcontext({"pressure":{"degraded":False}})), \
             patch.object(scenario.runner, "command", return_value=Namespace(returncode=0)) as command:
            args = dict(project=self.root, fragment=job, host_digest=pinned)
            self.assertEqual(scenario.invoke("sealed", row["args"], True, **args), 0)
            self.assertEqual(command.call_args.args[0], ["dotnet", "sealed", "--suite-jobs", "P", "A"*64])
            with self.assertRaisesRegex(ValueError, "Invalid local suite ticket"):
                scenario.invoke("sealed", row["args"], False, **args)
            with self.assertRaisesRegex(ValueError, "Changed private-host executable"):
                scenario.invoke("sealed", row["args"], True, **dict(args, host_digest="0"*64))
            command.assert_called_once()
        with self.assertRaisesRegex(ValueError, "explicit native opt-in and a sealed helper"):
            scenario.run_case("sealed", row, self.root, opts, names, runtime={}, fragment=job)

    def test_named_span_totals_require_each_measured_transition_once(self):
        # Two assertions can share a restored world. Reusing the whole case
        # rate for each one would hide the slow transition.
        key = "TEST.SharedSituation"
        report = self.timing_marker(key, SpanCount=2)
        verdict = f"FAMILY {key} passed elapsed_us=12\n"
        left = dict(Schema=1, CaseId=key, Name="pickup", LiveUs=2, LiveTicks=1, HeldSteps=0,
                    ActorRows=2, AcceptedOrders=1, RejectedOrders=0)
        right = dict(left, Name="return", LiveUs=4, HeldSteps=1, ActorRows=4, RejectedOrders=1)

        def read(rows, header=report, close=verdict):
            path = self.root / "output.log"
            path.write_text(header + "".join("SCENARIO_SPAN " + json.dumps(r) + "\n" for r in rows) + close)
            return scenario.case_log(path)[0]["caseMetrics"][0]

        valid = read([left, right])
        self.assertEqual([(s["Name"], s["LiveUs"]) for s in valid["Spans"]], [("pickup", 2), ("return", 4)])
        for invalid in ([], [left], [left, right, right], [left, dict(right, Name=left["Name"])],
                        [left, dict(right, CaseId=key.lower())], [left, dict(right, LiveTicks=True)],
                        [left, dict(right, LiveUs=6)], [left, dict(right, ActorRows=3)],
                        [left, dict(right, Name=" ")], [left, dict(right, Name="x" * 129)]):
            with self.subTest(invalid=invalid), self.assertRaises(ValueError):
                read(invalid)
        for header in ("", report + verdict, self.timing_marker(key), self.timing_marker(key, Schema=1)):
            with self.assertRaises(ValueError):
                read([left, right], header)
        self.assertFalse(scenario.same_timing({"caseMetrics": [valid]}, {"caseMetrics": [read([right, left])]}))

    def test_tactical_recordings_use_the_registered_original_probe_title(self):
        records = self.root / "records" / "simulator" / "completed"
        records.mkdir(parents=True)
        for i in range(2):
            (records / f"{i}.rcm").write_bytes(bytes([i]))
        key = "RIDGE_ROLES.DuelChecks.TacticalCrests"
        expected = ["RECORDED TacticalCrests 2 verified, 2 staged"]
        scenario.verify_survey_histories(self.root, key, expected, None)
        for wrong in ("DuelChecks.TacticalCrests", "TacticalBearings"):
            with self.assertRaisesRegex(ValueError, "TacticalCrests histories"):
                scenario.verify_survey_histories(self.root, key, [expected[0].replace("TacticalCrests", wrong)], None)
        (records / "1.rcm").unlink()
        with self.assertRaisesRegex(ValueError, "TacticalCrests histories"):
            scenario.verify_survey_histories(self.root, key, expected, None)

    def test_reach_partitions_preserve_original_corpus_assertions(self):
        from feature_evidence import verify_reach_corpus
        samples = {}
        path = self.root / "output.log"

        def submit(leaf, name, facts, *, declare=True):
            key = "REACH.DuelChecks." + leaf
            job = dict(key=key, ticket="B" * 64, timing=True)
            obs = dict(Schema=1, CaseId=key, Name=name, Facts=facts)
            histories = f"RECORDED DuelChecks.{leaf} 6 verified, 0 staged\n" if declare and name == "reach-map" else ""
            path.write_text(histories + "SCENARIO_OBSERVATION " + json.dumps(obs) + "\n" + self.timing_marker(key)
                            + f"FAMILY {key} passed elapsed_us=7\nSTAGE verified {key} {job['ticket']}\n")
            scenario.family_log(path, job, 0, scenario.digest(path), reach_samples=samples)
            return key

        def access(seed):
            return dict(Seed=seed, Board=f"{seed:08X}", Survey=seed, Expansion=seed == 671,
                        Reached=int(seed == 672), Unavailable=int(seed != 672), Incomplete=1, PublicCount=1)

        with self.assertRaises(ValueError):
            submit("SurveyAccess.671", "survey-access", access(672))
        for seed in reversed(range(671, 687)):
            submit(f"SurveyAccess.{seed}", "survey-access", access(seed))
        with self.assertRaises(ValueError):
            submit("SurveyAccess.671", "survey-access", access(671))
        records = self.root / "records" / "simulator" / "completed"
        records.mkdir(parents=True)
        for i in range(6):
            (records / f"{i}.rcm").write_bytes(bytes([i]))
        for mode in ("Wide", "Compact"):
            for seed in range(615, 620):
                facts = dict(Seed=seed, Compact=mode == "Compact", Board=f"{seed:08X}", Survey=seed,
                             DrawCount=6, Capacity=3, Packets=12, Comparisons=int(seed == 615),
                             Works=[[seed, 0]])
                leaf = f"ReachClearance.{mode}.{seed}"
                with self.assertRaises(ValueError):
                    submit(leaf, "reach-map", dict(facts, Packets=11))
                submit(leaf, "reach-map", facts)
        verify_reach_corpus(samples)
        last = samples.pop("REACH.DuelChecks." + leaf)
        for recording in records.iterdir():
            recording.unlink()
        with self.assertRaisesRegex(ValueError, "Reach histories"):
            submit(leaf, "reach-map", last, declare=False)
        samples["REACH.DuelChecks." + leaf] = last
        approach = "REACH.DuelChecks.ReachClearance.Approaches"
        with self.assertRaisesRegex(ValueError, "Reach histories"):
            scenario.verify_survey_histories(self.root, approach, [], None)
        for i in range(4):
            (records / f"{i}.rcm").write_bytes(bytes([i]))
        declaration = ["RECORDED DuelChecks.ReachClearance.Approaches 4 verified, 1 staged"]
        scenario.verify_survey_histories(self.root, approach, declaration, None)
        with self.assertRaises(ValueError):
            verify_reach_corpus(dict(list(samples.items())[1:]))
        for field, empty in (("Expansion", False), ("Reached", 0), ("Works", [[0, 0]]), ("Comparisons", 0)):
            no_witness = {key: dict(row, **{field: empty}) if field in row else row
                          for key, row in samples.items()}
            with self.assertRaises(ValueError):
                verify_reach_corpus(no_witness)

    def test_silent_family_and_omitted_ticket(self):
        # One Siege branch has no PASS line of its own. The batch runner must
        # reconcile both tickets and preserve serial history order. No SDK,
        # jobs or server are required to exercise either loss or reverse return.
        suite = "DUEL_MANAGED"
        names = {suite: entry(suite)}
        opts = Namespace(timeout=1, wait=0, purpose="official")
        row = dict(key="all", args=["suite", suite], inputs={})
        jobs = [dict(key=suite + ".RidgeSiege." + outcome, suite=suite, resource="managed",
                     ticket=letter*64, command=["--suite-jobs", suite], openings=False, timing=True)
                for outcome, letter in (("unfinished", "A"), ("finished", "B"))]
        def run(dll, args, native, timeout, wait, *, env, stdout, fragment, **kwargs):
            self.assertEqual(kwargs["purpose"], "official")
            name = fragment["key"]
            if fragment == jobs[1]:
                stdout.write(b"PASS siege\n")
            records = Path(env["CROSSING_RECORD_DIR"]) / "simulator/completed"
            records.mkdir(parents=True)
            (records / "round.rcm").write_bytes(name.encode())
            stdout.write(f"RECORDED {name} 1 verified, 0 staged\n".encode())
            if mode != "no case":
                stdout.write(f"FAMILY {name} passed elapsed_us=12\n".encode())
            if mode == "twice":
                stdout.write(f"FAMILY {name} passed elapsed_us=13\n".encode())
            if mode not in ("no case", "twice", "missing timing"):
                fields = {"bad timing": dict(LiveTicks=True), "foreign timing": dict(CaseId="Other.owner"),
                          "incomplete timing": dict(Complete=False, Reason="no-gameplay-boundary", LiveTicks=0,
                                                    ActorRows=0, SetupUs=10, LiveUs=0)}.get(mode, {})
                marker = self.timing_marker(name, **fields)
                stdout.write((marker * (2 if mode == "duplicate timing" else 1)).encode())
            if mode != "marker" or fragment != jobs[0]:
                stdout.write(f"STAGE verified {name} {fragment['ticket']}\n".encode())
            if mode in ("actual failure", "forged status") and fragment == jobs[1]:
                return 3
            return 0
        def schedule(cases):
            first = None
            for i, case in reversed(cases):
                result = scenario.submit(case)
                if mode == "lost" and i == 0:
                    continue
                if mode == "swapped":
                    result.row["ticket"] = jobs[1-i]["ticket"]
                if mode == "relabeled" and first:
                    result = first._replace(row=dict(first.row, ticket=jobs[i]["ticket"]))
                if mode == "invented" and not i:
                    result.row["pass_lines"] = 1
                if mode == "forged status" and i:
                    result.row["status"] = 0
                if mode == "forged native":
                    result.row["native"] = True
                if mode == "forged timing":
                    result.row["caseMetrics"][0]["SetupTicks"] = True
                yield i, result
                if mode == "duplicate":
                    yield i, result._replace(row=dict(result.row, ticket=jobs[1-i]["ticket"]))
                first = result
        with patch.object(scenario, "invoke", side_effect=run):
            for mode in ("lost", "swapped", "relabeled", "invented", "duplicate", "marker", "no case", "twice", "complete",
                         "actual failure", "forged status", "forged native", "missing timing", "bad timing",
                         "foreign timing", "duplicate timing", "forged timing", "incomplete timing"):
                out = self.root / mode
                out.mkdir()
                item = (None, row, out, opts, names, {}, row["args"], jobs)
                completed = scenario.run_families([(11, item)], schedule)
                if mode in ("lost", "swapped", "relabeled", "invented", "duplicate", "forged status", "forged native", "no case", "twice"):
                    with self.assertRaisesRegex(ValueError, "Missing|substituted|assertion evidence|Unexpected|worker exit"):
                        list(completed)
                    continue
                if mode in ("missing timing", "bad timing", "foreign timing", "duplicate timing", "forged timing"):
                    with self.assertRaisesRegex(ValueError, "timing|assertion evidence"):
                        list(completed)
                    continue
                (index, outcome), = completed
                result = outcome.row
                self.assertEqual(index, 11)
                self.assertEqual(result["status"], {"marker": 1, "actual failure": 3}.get(mode, 0))
                if mode == "incomplete timing":
                    self.assertTrue(all(not metric["Complete"] and metric["LiveTicks"] == 0
                                        for metric in result["caseMetrics"]))
                if mode == "actual failure":
                    folder = out / "all"
                    scenario.verify_settled_case(folder, jobs, result)
                    history = folder / "parts" / jobs[0]["key"] / "records/simulator/completed/round.rcm"
                    original = history.read_bytes()
                    history.write_bytes(b"wrong sibling")
                    with self.assertRaisesRegex(ValueError, "successful sibling histories"):
                        scenario.verify_settled_case(folder, jobs, result)
                    history.write_bytes(original)
                    scenario.verify_settled_case(folder, jobs, result)
                if mode == "complete":
                    self.assertEqual(result["pass_lines"], 1)
                    self.assertEqual(result["simulation"]["count"], 2)
                    self.assertEqual([x["ticket"] for x in result["tickets"]], [j["ticket"] for j in jobs])
                    self.assertEqual([(metric["CaseId"], metric["LiveTicks"]) for metric in result["caseMetrics"]],
                                     [(job["key"], 2) for job in jobs])
                    for change in (jobs[1:], jobs[::-1]):
                        with self.assertRaisesRegex(ValueError, "Missing|Substituted"):
                            scenario.verify_families(out / "all", change, result)
                    folder = out / "all"
                    scenario.verify_settled_case(folder, jobs, result)
                    # One Freight and one Service history can trade places with
                    # no change in status, pass counts, or the combined hash.
                    a, b = [folder / "parts" / j["key"] / "records/simulator/completed/round.rcm" for j in jobs]
                    first, second = a.read_bytes(), b.read_bytes()
                    a.write_bytes(second)
                    b.write_bytes(first)
                    swapped = scenario.simulation(folder, False, result["recorded"])
                    self.assertEqual(swapped["sha256"], result["simulation"]["sha256"])
                    self.assertNotEqual(swapped["families"], result["simulation"]["families"])
                    with self.assertRaisesRegex(ValueError, "Changed simulated histories"):
                        scenario.verify_settled_case(folder, jobs, result)
                    a.write_bytes(first)
                    b.write_bytes(second)
                    scenario.verify_settled_case(folder, jobs, result)
                    altered = dict(result["assertions"])
                    altered[jobs[1]["key"]] = scenario.fingerprint(["PASS changed"])
                    with self.assertRaisesRegex(ValueError, "Changed check family assertions"):
                        scenario.verify_settled_case(folder, jobs, dict(result, assertions=altered))
                    altered["other"] = altered.pop(jobs[0]["key"])
                    with self.assertRaisesRegex(ValueError, "substituted check family assertions"):
                        scenario.verify_settled_case(folder, jobs, dict(result, assertions=altered))

    def test_native_recording_evidence_is_checked_at_worker_and_stage_acceptance(self):
        row = dict(key="N.NativeCase", args=["suite", "N"], inputs={})
        opts = Namespace(allow_native=1, purpose="official", timeout=1, wait=0)
        names = {"N": dict(entry("N", True), recording="Host")}
        job = dict(key=row["key"], suite="N", resource="native", ticket="A"*64,
                   command=scenario.STAGE_DEFAULTS, openings=False, timing=True)
        scope = Path("hosts-" + "1"*32)
        complete = scope / ("host-" + "2"*32) / "completed" / ("host-" + "3"*32 + ".rcm")
        failed = scope / ("host-" + "4"*32) / "failed" / ("host-" + "5"*32 + ".rcm")
        companion = failed.with_suffix(".txt")

        def publish(dll, args, native, *rest, env, stdout, fragment, **kwargs):
            self.assertTrue(native)
            records = Path(env["CROSSING_CASE_RECORD_DIR"])
            if failed.suffix == ".rcmc":
                scratch = records / failed.parent.parent / "chains" / (".live-" + "7"*32 + ".rcmc")
                scratch.parent.mkdir(parents=True)
                scratch.write_bytes(b"interrupted producer")
            stdout.write(b"PASS native assertion\n")
            for name in (complete, failed, companion):
                file = records / name
                file.parent.mkdir(parents=True, exist_ok=True)
                file.write_bytes(b"test digest evidence")
                checksum = scenario.digest(file).upper()
                if mode == "no declaration" and name == complete:
                    continue
                if mode == "wrong checksum" and name == complete:
                    checksum = "0"*64
                length = file.stat().st_size
                if mode == "wrong length" and name == complete:
                    length += 1
                if mode == "no companion" and name == companion:
                    file.unlink()
                    continue
                line = f"HOST_EVIDENCE {name.as_posix()} {checksum} {length}\n".encode()
                stdout.write(line)
                if mode == "duplicate declaration" and name == complete:
                    stdout.write(line)
            if fragment:
                stdout.write(self.timing_marker(job["key"]).encode())
                stdout.write(f"FAMILY {job['key']} passed elapsed_us=1\n".encode())
                stdout.write(f"STAGE verified {job['key']} {job['ticket']}\n".encode())
            return 0

        def submit(case):
            with patch.object(scenario, "invoke", side_effect=publish):
                return scenario.submit(case)

        for mode in ("valid", "no declaration", "wrong checksum", "wrong length",
                     "no companion", "duplicate declaration"):
            with self.subTest(mode=mode):
                out = self.root / mode
                out.mkdir()
                case = (None, row, out, opts, names, {}, row["args"])
                result = submit(case)
                self.assertEqual(result.status, int(mode != "valid"))
                if mode != "valid":
                    self.assertRegex(result.row["error"], "native recording")
                    continue
                folder = out / row["key"]
                scenario.verify_settled_case(folder, None, result.row)
                self.assertEqual(result.row["simulation"], dict(count=0, sha256=scenario.fingerprint([])))
                file = folder / "records" / complete
                original = file.read_bytes()
                file.write_bytes(b"x"*len(original))
                with self.assertRaisesRegex(ValueError, "Changed native recording evidence"):
                    scenario.verify_settled_case(folder, None, result.row)
                file.write_bytes(original)
                extra = file.with_name("host-" + "6"*32 + ".rcm")
                extra.write_bytes(original)
                with self.assertRaisesRegex(ValueError, "Undeclared native recording evidence"):
                    scenario.verify_settled_case(folder, None, result.row)
                extra.unlink()
                scenario.verify_settled_case(folder, None, result.row)

        # Keep both the short capture and failed-chain paths under the same worker.
        complete = complete.with_suffix(".rcmc")
        failed = failed.with_suffix(".rcmc")
        mode = "valid"
        out = self.root / "chained"
        out.mkdir()
        result = submit((None, row, out, opts, names, {}, row["args"]))
        self.assertEqual(result.status, 0, result.row)
        folder = out / row["key"]
        scenario.verify_settled_case(folder, None, result.row)
        scratch = folder / "records" / failed.parent.parent / "chains"
        other = scratch / "unclaimed.rcmc"
        other.write_bytes(b"unexpected file")
        with self.assertRaisesRegex(ValueError, "Undeclared native recording evidence"):
            scenario.verify_settled_case(folder, None, result.row)
        other.unlink()
        os.link(folder / "records" / complete, scratch / (".live-" + "8"*32 + ".rcmc"))
        with self.assertRaisesRegex(ValueError, "linked or substituted case evidence file: " + r"\.live-8{32}\.rcmc"):
            scenario.verify_settled_case(folder, None, result.row)
        (scratch / (".live-" + "8"*32 + ".rcmc")).unlink()
        (folder / "records" / companion).unlink()
        with self.assertRaisesRegex(ValueError, "Missing native recording evidence"):
            scenario.verify_settled_case(folder, None, result.row)
        for mode in ("no companion", "wrong checksum", "wrong length"):
            out = self.root / ("chain-" + mode)
            out.mkdir()
            refusal = submit((None, row, out, opts, names, {}, row["args"]))
            self.assertNotEqual(refusal.status, 0)
            self.assertRegex(refusal.row["error"], "native recording")

        mode = "valid"
        out = self.root / "stage"
        out.mkdir()
        case = (None, row, out, opts, names, {}, row["args"], job)
        result = submit(case)
        self.assertEqual(result.status, 0)
        folder = out / row["key"]
        with patch.object(scenario, "direct_cases", side_effect=lambda *_args, **_kwargs: iter([(0, result)])), \
                patch("sys.stdout", io.TextIOWrapper(io.BytesIO())):
            self.assertIsNone(scenario.run_stage_cases([case], 1, [job]))
            metric, = result.row["caseMetrics"]
            self.assertIs(type(metric["SetupTicks"]), int)
            self.assertEqual(metric["SetupTicks"], 1)
            metric["SetupTicks"] = True  # Ordinary Python equality equates this with 1.
            with self.assertRaisesRegex(ValueError, "Changed Stage case assertions or histories"):
                scenario.run_stage_cases([case], 1, [job])
            metric["SetupTicks"] = 1
            (folder / "records" / companion).unlink()
            with self.assertRaisesRegex(ValueError, "Missing native recording evidence"):
                scenario.run_stage_cases([case], 1, [job])

    def test_saved_family_native_recording_cannot_be_reused_after_mutation(self):
        row = dict(key="family", args=["suite", "N"], inputs={})
        job = dict(key="N.NativeCase", suite="N", ticket="A"*64)
        archive = self.root / "prior"
        history = Path("hosts-" + "1"*32) / ("host-" + "2"*32) / "completed" / ("host-" + "3"*32 + ".rcm")
        file = archive / "records" / history
        file.parent.mkdir(parents=True)
        file.write_bytes(b"saved native control")
        log = archive / "output.log"
        log.write_text(f"PASS captured\nHOST_EVIDENCE {history.as_posix()} {scenario.digest(file).upper()} "
                       f"{file.stat().st_size}\nFAMILY {job['key']} passed elapsed_us=1\n"
                       f"STAGE verified {job['key']} {job['ticket']}\n")
        proof = dict(log=scenario.digest(log), assertions=scenario.fingerprint(["PASS captured"]),
                     simulation=scenario.simulation(archive, False, []))
        next_case = self.root / "valid"
        self.assertIsNotNone(scenario.restore_part(next_case, archive, job, row, proof, "prior"))
        self.assertEqual((next_case / "records" / history).read_bytes(), file.read_bytes())
        file.write_bytes(b"stale native control")
        refused = self.root / "refused"
        self.assertIsNone(scenario.restore_part(refused, archive, job, row, proof, "prior"))
        self.assertFalse(refused.exists())

    def test_ridge_focus_uses_the_local_network_children_and_real_recording_owners(self):
        suite = "RIDGE_FOCUS"
        self.assertEqual(scenario.family_host_policy(suite), "Host")
        leaf = ["Checks.Estuary", "DuelChecks.ReachChecks", "DuelChecks.RidgeFocus"]
        native = ["PresetLimits", "Frontier", "LiveCrossings", "CoastHost", "RoleHost", "Ridge",
                  "RidgeRematch", "FirstAdmission", "StalledReader"]
        site_owner = "DuelChecks.SiteTrial"
        site = [
            "CompactCrossing", "HaulFrontage", "DisplacedPickup",
            "FreeDeployment.Wide.Standard.Normal", "FreeDeployment.Wide.Standard.Rich",
            "FreeDeployment.Wide.Expanded.Normal", "FreeDeployment.Wide.Expanded.Rich",
            "FreeDeployment.Compact.Standard.Normal", "FreeDeployment.Compact.Standard.Rich",
            *(f"FreeDeployment.Compact.Expanded.{grade}.{block}"
              for grade in ("Normal", "Rich") for block in range(4)),
            "PaidDeploymentLots", "AutonomousSites", "FreeReservations.0", "FreeMemory.0",
            "FreeReservations.1", "FreeMemory.1", "FreeReservations.Held", "FreeSupply",
            "FreeBankChecks", "FreeCampus", "TerrainOccupancy",
        ]
        self.assertEqual(len(site), 28)
        cases = [dict(suite=suite, resource="native", key=suite + "." + name, owner=name, hostEvidence=False)
                 for name in leaf]
        cases += [dict(suite=suite, resource="native", key=suite + ".NetworkChecks.Run." + name,
                       owner="NetworkChecks.Run", hostEvidence=name in native)
                  for name in ["Transport", "Volley", "RidgeAdmission", *native]]
        network = cases[-1]
        sites = [dict(suite=suite, resource="native", key=f"{suite}.{site_owner}.{name}",
                      owner=site_owner, hostEvidence=False) for name in site]
        cases.extend(sites)
        cases = [dict(case, ticket=f"{index:064X}", openings=False) for index, case in enumerate(cases, 1)]

        def discover(rows):
            with patch.object(scenario.isolation, "command",
                              return_value=Namespace(stdout=json.dumps(rows).encode())):
                return scenario.discover_jobs("Checks.dll", ["--suite-jobs", suite])

        self.assertEqual(discover(cases[::-1]), cases[::-1])
        partition = cases[-1]
        network = next(case for case in cases if case["key"] == network["key"])
        others = [case for case in cases if case != network]
        for bad in (cases[1:], cases + [cases[1]], [*others, dict(network, hostEvidence=False)],
                    [*others, dict(network, owner="NetworkChecks.Frontier")],
                    [*others, dict(network, key=suite + ".NetworkChecks.Run.OpeningAvailability")],
                    [*others, dict(network, resource="managed")],
                    cases[:-1], [*cases[:-1], dict(partition, key=f"{suite}.{site_owner}")],
                    [*cases[:-1], dict(partition, owner="DuelChecks.ReachChecks")],
                    [*cases[:-1], dict(partition, hostEvidence=True)],
                    cases + [dict(partition, ticket="F" * 64)]):
            with self.assertRaises(ValueError):
                discover(bad)

        part = self.root / "output.log"
        key, ticket = partition["key"], partition["ticket"]
        passed = f"FAMILY {key} passed elapsed_us=7\n"
        marked = f"STAGE verified {key} {ticket}\n"
        timing = self.timing_marker(key)

        def outcome(verdict, marker=marked):
            part.write_text(timing + verdict + marker)
            return scenario.family_log(part, dict(partition, timing=True), 0, scenario.digest(part))

        self.assertEqual(outcome(passed)[0]["caseMetrics"][0]["CaseId"], key)
        for wrong in ("", passed * 2, passed.replace(key, sites[0]["key"])):
            with self.assertRaisesRegex(ValueError, "executable case result"):
                outcome(wrong)
        with self.assertRaisesRegex(ValueError, "check family ticket"):
            outcome(passed, marked.replace(ticket, cases[0]["ticket"]))
        self.assertFalse(scenario.family_host_evidence(self.root, dict(partition, privateHost=True), []))

        def verify_histories(job, count, facts=None):
            key, ticket = job["key"], job["ticket"]
            folder = self.root / key
            retained = folder / "records/simulator/completed"
            retained.mkdir(parents=True)
            log = folder / "output.log"
            case = key.partition(".")[2]
            markers = self.timing_marker(key) + f"FAMILY {key} passed elapsed_us=7\nSTAGE verified {key} {ticket}\n"
            record = f"RECORDED {case} {count} verified, 0 staged\n"
            inputs = dict(key=suite, args=["suite", suite], inputs={})

            def publish(declaration=record, values=facts):
                typed = ("SCENARIO_OBSERVATION " + json.dumps(dict(Schema=1, CaseId=key,
                         Name="site-deployment-draws", Facts=values)) + "\n" if values is not None else "")
                log.write_text(typed + declaration + markers)

            def fresh():
                fragment = dict(job, command=["--suite-jobs", suite])
                return scenario.finish_case(inputs, folder, inputs["args"], True, fragment, 0, time.monotonic(), {})

            def read():
                return scenario.family_log(log, job, 0, scenario.digest(log))[0]

            for i in range(count):
                (retained / f"{i}.rcm").write_bytes(f"control {i}".encode())
            publish()
            self.assertEqual(fresh().status, 0)
            self.assertEqual(read()["recorded"], [record.strip()])
            if facts is not None:
                for invalid in (None, dict(facts, RequestedDraws=[4, 4]), dict(facts, RecordedDraws=[4]),
                                dict(facts, SubstitutedDraws=[]), dict(facts, SeatCommitments=3)):
                    publish(values=invalid)
                    with self.assertRaises(ValueError):
                        read()
            (retained / "extra.rcm").write_bytes(b"spurious recording")
            publish()
            with self.assertRaisesRegex(ValueError, "SiteTrial histories"):
                read()
            (retained / "extra.rcm").unlink()
            for declaration in ("", record.replace(f" {count} verified", f" {count - 1} verified")):
                publish(declaration)
                with self.assertRaisesRegex(ValueError, "SiteTrial histories"):
                    read()
            (retained / "0.rcm").unlink()
            publish("")
            self.assertEqual(fresh().status, 1)
            with self.assertRaisesRegex(ValueError, "SiteTrial histories"):
                read()

        chart = next(job for job in cases if job["key"].endswith("FreeDeployment.Compact.Expanded.Normal.2"))
        facts = dict(Board="12345678", Survey=0x1234567800000000, Seed=615, Compact=True, Expanded=True, Rich=False,
                     Partition=2, Partitions=4, DrawCount=9, SeatCommitments=4, RequestedDraws=[4, 5],
                     AssignedDraws=[4, 3], RecordedDraws=[4, 5], SubstitutedDraws=[5])
        verify_histories(chart, 2, facts)
        verify_histories(next(job for job in cases if job["key"].endswith(".CompactCrossing")), 1)

    def test_frontier_keeps_the_fog_and_open_histories_together(self):
        job = dict(key="FRONTIER.NetworkChecks.Frontier", suite="FRONTIER", hostEvidence=True, privateHost=True)
        declarations = []
        for n in ("a", "b"):
            host = "host-" + n * 32
            name = Path("hosts-" + "9" * 32) / host / "completed" / (host + ".rcm")
            history = self.root / "records" / name
            history.parent.mkdir(parents=True)
            history.write_bytes(n.encode())
            declarations.append(f"HOST_EVIDENCE {name.as_posix()} {scenario.digest(history).upper()} 1")
            if n == "a":
                with self.assertRaisesRegex(ValueError, "Frontier host pair"):
                    scenario.family_host_evidence(self.root, job, declarations)
                focus = dict(job, suite="RIDGE_FOCUS", key="RIDGE_FOCUS.NetworkChecks.Run.LiveCrossings")
                with self.assertRaisesRegex(ValueError, "focused host session"):
                    scenario.family_host_evidence(self.root, focus, declarations)
        self.assertEqual(len(scenario.family_host_evidence(self.root, focus, declarations)), 2)
        history.write_bytes(b"a")
        duplicate = declarations[1].split()
        duplicate[2] = scenario.digest(history).upper()
        with self.assertRaisesRegex(ValueError, "focused host session"):
            scenario.family_host_evidence(self.root, focus, [declarations[0], " ".join(duplicate)])
        history.write_bytes(b"b")
        for name in ("CoastHost", "RidgeRematch"):
            with self.assertRaisesRegex(ValueError, "focused host session"):
                scenario.family_host_evidence(self.root, dict(focus, key="RIDGE_FOCUS.NetworkChecks.Run." + name),
                                              declarations)
        self.assertEqual(len(scenario.family_host_evidence(self.root, job, declarations)), 2)
        same_host = history.parent.parent.parent / ("host-" + "a" * 32) / "completed" / history.name
        history.rename(same_host)
        substituted = declarations[1].replace(f"/{host}/", "/host-" + "a" * 32 + "/")
        try:
            with self.assertRaisesRegex(ValueError, "Duplicate native recording for one host"):
                scenario.family_host_evidence(self.root, job, [declarations[0], substituted])
        finally:
            same_host.rename(history)
        with self.assertRaisesRegex(ValueError, "Frontier host pair"):
            scenario.family_host_evidence(self.root, dict(job, key="FRONTIER.DuelChecks.WatchParity"), declarations)
        with self.assertRaisesRegex(ValueError, "private-host family evidence"):
            scenario.family_host_evidence(self.root, dict(job, hostEvidence=False), declarations)
        site = dict(focus, key="RIDGE_FOCUS.DuelChecks.SiteTrial.CompactCrossing", hostEvidence=False)
        with self.assertRaisesRegex(ValueError, "private-host family evidence"):
            scenario.family_host_evidence(self.root, site, declarations)

    def test_local_private_host_family_keeps_native_evidence_on_join_and_resume(self):
        row = dict(key="N", args=["suite", "N"])
        names = {"N": dict(entry("N", True), localFamilies=True, recording="PrivateHost")}
        jobs = [dict(key=f"N.{name}", suite="N", ticket=token*64, privateHost=True,
                     hostEvidence=required, command=["--suite-jobs", "N"], resource="native")
                for name, token, required in (("lifecycle", "A", True), ("admission", "B", False))]
        lifecycle, admission = jobs
        suite = self.root / "N"
        parts = suite / "parts"
        parts.mkdir(parents=True)
        history = Path("hosts-" + "1"*32) / ("host-" + "2"*32) / "completed" / ("host-" + "2"*32 + ".rcm")
        completions = {}
        for job in jobs:
            folder = parts / job["key"]
            folder.mkdir()
            paths = ""
            if job["hostEvidence"]:
                file = folder / "records" / history
                file.parent.mkdir(parents=True)
                file.write_bytes(b"sealed host recording")
                paths = f"HOST_EVIDENCE {history.as_posix()} {scenario.digest(file).upper()} {file.stat().st_size}\n"
            expected = f"FAMILY {job['key']} passed elapsed_us=1\nSTAGE verified {job['key']} {job['ticket']}\n"
            log = folder / "output.log"
            log.write_text("PASS captured\n" + paths + expected)
            with patch("builtins.print"):
                proof = scenario.finish_case(row, folder, row["args"], True, job, 0, time.monotonic(), {})
            self.assertEqual(proof.status, 0)
            completions[job["ticket"]] = dict(proof.row, output=str(log))

        item = (None, row, self.root, None, names, {}, row["args"])
        accepted = scenario.joined_family(item, jobs, completions).row
        self.assertTrue(accepted["native"])
        scenario.verify_families(suite, jobs, accepted)
        with self.assertRaisesRegex(ValueError, "Missing private-host"):
            scenario.verify_families(suite, jobs, dict(accepted, native=False))
        sealed = scenario.archive_parts(dict(results=[accepted]), row, jobs)
        checkpoint = dict(results=[], familyProgress={"N": sealed})
        recovered = scenario.archive_parts(checkpoint, row, jobs)
        target = "Tests/bin/Checks.dll"
        prior = self.root / "receipt.json"
        build = self.root / "build.json"
        pinned = "a"*64
        source = dict(profile=dict(TargetPath=str(self.root / target)))
        runner.save(build, dict(source=source, outputs={target: "assembly"},
                                runtime={scenario.HOST.relative_to(scenario.PROJECT).as_posix(): pinned}))
        manifest = dict(checkpoint, schema=scenario.BATCH_SCHEMA, complete=False, families={"N": jobs},
                        build=scenario.digest(build), source=scenario.fingerprint(source), target=target,
                        assembly="assembly", host=pinned)
        for host in (pinned, "b"*64, None):
            runner.save(prior, dict(manifest, host=host))
            (self.root / "retry.sha256").write_text(scenario.digest(prior))
            if host == pinned:
                scenario.reference_stamp(prior, target, interrupted=True)
            else:
                with self.assertRaisesRegex(ValueError, "Missing or changed batch private-host identity"):
                    scenario.reference_stamp(prior, target, interrupted=True)
        with self.assertRaisesRegex(ValueError, "Substituted"):
            scenario.archive_parts(dict(results=[dict(accepted, native=False)]), row, jobs)
        restored = scenario.restore_part(self.root / "restored", parts / lifecycle["key"], lifecycle, row,
                                         recovered[lifecycle["ticket"]], "prior")
        self.assertTrue(restored["native"])
        file = parts / lifecycle["key"] / "records" / history
        file.write_bytes(b"changed")
        self.assertIsNone(scenario.restore_part(self.root / "refused", parts / lifecycle["key"], lifecycle, row,
                                                recovered[lifecycle["ticket"]], "prior"))
        self.assertIsNotNone(scenario.restore_part(self.root / "admission", parts / admission["key"], admission, row,
                                                   recovered[admission["ticket"]], "prior"))
        with self.assertRaisesRegex(ValueError, "Changed native recording"):
            scenario.verify_families(suite, jobs, accepted)

        folder = self.root / "omitted"
        folder.mkdir()
        (folder / "output.log").write_text("PASS captured\n" + expected)
        with patch("builtins.print"):
            failure = scenario.finish_case(row, folder, row["args"], True, lifecycle, 0, time.monotonic(), {})
        self.assertEqual(failure.status, 1)
        self.assertTrue(failure.row["hostEvidenceInvalid"])
        self.assertEqual(failure.row["error"], "Missing or unexpected private-host family evidence")
        (folder / "output.log").write_text(
            f"FAMILY {lifecycle['key']} passed elapsed_us=1\n"
            f"STAGE verified {lifecycle['key']} {lifecycle['ticket']}\n")
        with patch("builtins.print"):
            rejection = scenario.finish_case(row, folder, row["args"], True, lifecycle, 0,
                                             time.monotonic(), {}, local=True)
        self.assertIsInstance(rejection, scenario.CaseEvidenceRejection)
        self.assertEqual(rejection.reason, "Missing or unexpected private-host family evidence")
        self.assertFalse(scenario.stop_submissions(rejection))

    def test_local_failure_must_match_current_ticket_to_continue(self):
        # Keep a bad case red without starving the rest of its independent
        # family. Unknown exits still stop submission and official uses drain.
        fragment = dict(key="M.move", ticket="a"*64, command=["--suite-jobs", "M"])
        row = dict(key="M", args=["suite", "M"])
        log = self.root / "output.log"
        def result(marker, code=1):
            log.write_text("FAMILY M.move failed elapsed_us=30\n" + marker + "\n")
            return scenario.finish_case(row, self.root, row["args"], False, fragment, code, time.monotonic(), {})
        marker = "FAILED local case M.move " + fragment["ticket"]
        for invalid in (marker[:-1], marker.replace("move", "other"), marker + "\nERROR cleanup", ""):
            self.assertTrue(scenario.stop_submissions(result(invalid)))
        self.assertTrue(scenario.stop_submissions(result(marker), official=True))
        with self.assertRaisesRegex(RuntimeError, "worker stopped"):
            scenario.stop_submissions(result(marker, -9))
        failed = result(marker)
        def scheduler(fn, take, width):
            self.assertEqual(take(), "first")
            yield 0, failed
            self.assertEqual(take(), "later")
            yield 1, completion(dict(ticket="b", status=0, native=False))
        with patch.object(scenario.submissions, "completed", scheduler):
            outcomes = list(scenario.direct_cases(list(enumerate(("first", "later"))), 1))
        self.assertEqual([(i, case.status) for i, case in outcomes], [(0, 1), (1, 0)])

    def test_family_failure_drains_and_monitor_loss_stops(self):
        # Exercise the actual pull callback. The second job is already running
        # when the first fails. An ordinary error cannot discard its evidence.
        def scheduler(fn, take, width):
            self.assertEqual((take(), take()), ("one", "two"))
            yield 0, completion(dict(ticket="a", status=status, native=False))
            self.assertIsNone(take())
            yield 1, completion(dict(ticket="b", status=0, native=False))
        for status in (1, 134, 124, -9):
            with self.subTest(status=status), patch.object(scenario.submissions, "completed", scheduler):
                running = scenario.direct_cases(list(enumerate(("one", "two", "three"))), 2)
                if status in (1, 134):
                    self.assertEqual([i for i, _ in running], [0, 1])
                else:
                    with self.assertRaisesRegex(RuntimeError, "worker stopped"):
                        list(running)

    def test_direct_typed_failure_drains_other_cases_without_crediting_its_prefix(self):
        def observation(case, name, **facts):
            return scenario.OBSERVATION_MARKER + " " + json.dumps(
                dict(Schema=1, CaseId=case, Name=name, Facts=facts)) + "\n"

        red = "OUTPOST"
        green = "SPATIAL_RANGES"
        issue = dict(schema=2, suite=red, family=None, reason="InvalidOperationException",
                     assertion="Missing yard", failingTick=746, message=None)
        partial = "PASS earlier diagnostic\n" + observation(
            red, "defeat/seat-0", Seat=0, Board="51B2E7A5", ReportBytes=5369)
        failure = scenario.PRIMARY_FAILURE + json.dumps(issue) + "\n"
        spatial = "".join(observation(green, "spatial-ranges/" + kind + "-ammunition",
                                      Ammunition=active, SeatCount=2, Tick=1)
                          for kind, active in (("empty", False), ("live", True)))
        spatial += "".join(observation(green, name + "/" + mode, Shared=shared, SeatCount=4, Tick=tick)
                           for mode, shared in (("private", False), ("shared", True))
                           for name, tick in (("threat-authorization", 1), ("engineering-eyes", 14)))
        complete = observation(green, "case-complete", Owner="SpatialRangeChecks.Run", Passed=True)
        output = {red: (2, partial + failure), green: (0, spatial + complete), "M": (0, "PASS remaining\n")}
        opts = Namespace(purpose="local", timeout=1, wait=0, jobs=2)
        names = {key: entry(key) for key in output}
        rows = [dict(key=key, args=["suite", key], inputs={}) for key in output]
        cases = list(enumerate((None, row, self.root, opts, names, {}, row["args"]) for row in rows))

        def invoke(_dll, args, _native, *_limits, stdout, **_options):
            code, log = output[args[1]]
            stdout.write(log.encode())
            return code

        def workers(worker, take, width):
            self.assertEqual(width, 2)
            first, running = take(), take()
            yield 0, worker(first)
            pending = take()
            self.assertEqual(pending[1]["key"], "M")
            yield 1, worker(running)
            yield 2, worker(pending)
            self.assertIsNone(take())

        with patch.object(scenario, "invoke", invoke), \
                patch.object(scenario.submissions, "completed", workers), patch("builtins.print"):
            settled = list(scenario.run_families(cases, lambda due: scenario.direct_cases(due, 2)))
        self.assertEqual([(index, result.status) for index, result in settled], [(0, 2), (1, 0), (2, 0)])
        failed = settled[0][1].row
        self.assertEqual(failed["primaryFailure"], {k: issue[k] for k in
                         ("reason", "assertion", "failingTick", "message")})
        self.assertEqual(failed["pass_lines"], 0)
        self.assertNotIn("simulation", failed)
        for _, result in settled:
            scenario.verify_settled_case(self.root / result.row["key"], None, result.row)

        folder = self.root / "adverse"
        folder.mkdir()
        path = folder / "output.log"
        for key, log, reason in ((red, partial + failure, "Missing or substituted direct verdict"),
                                 (green, spatial, "Missing or substituted direct verdict"),
                                 (green, spatial + observation(green, "case-complete",
                                                               Owner="DuelChecks.OutpostChecks", Passed=True),
                                  "Invalid Owner observation")):
            with self.subTest(key=key, reason=reason), patch("builtins.print"):
                path.write_text(log)
                args = ["suite", key]
                result = scenario.finish_case(dict(key=key, args=args), folder, args, False, None,
                                              0, time.monotonic(), {}, local=True)
                self.assertIsInstance(result, scenario.CaseEvidenceRejection)
                self.assertIn(reason, result.reason)
        malformed = scenario.OBSERVATION_MARKER + " {invalid\n"
        for status, evidence, owned in (
                (2, malformed + failure, True),
                (2, malformed + scenario.PRIMARY_FAILURE + json.dumps(dict(issue, suite=green)) + "\n", False),
                (2, malformed + failure + failure, False),
                (17, malformed + failure, False)):
            with self.subTest(status=status, owned=owned), patch("builtins.print"):
                path.write_text(evidence)
                parsed = lambda: scenario.finish_case(rows[0], folder, rows[0]["args"], False, None,
                                                      status, time.monotonic(), {}, local=True)
                if not owned:
                    with self.assertRaises(ValueError):
                        parsed()
                else:
                    result = parsed()
                    self.assertIsInstance(result, scenario.CaseEvidenceRejection)
                    self.assertFalse(scenario.stop_submissions(result))

    def test_local_incomplete_case_verdicts_remain_unsealed(self):
        path = self.root / "output.log"
        fragment = dict(key="M.move", ticket="a"*64, command=["--suite-jobs", "M"])
        done = "FAMILY M.move passed elapsed_us=1\n"
        ticket = f"STAGE verified M.move {fragment['ticket']}\n"
        for args, job, log, reason in (
                (["suite", "M"], fragment, ticket,
                 "Missing or duplicate executable case result"),
                (["suite", "M"], fragment, done, "Missing check family ticket"),
                (["suite", "M"], fragment, done + ticket + ticket, "Missing check family ticket"),
                (["suite", "M"], fragment, done + ticket + ticket.replace("verified", "started"),
                 "Missing check family ticket"),
                (["suite", "M"], fragment, done + ticket + "RECORDED M.move 0 verified, 0 staged\n",
                 "Missing check family ticket"),
                (["suite", "M"], fragment, done + ticket + "FAILED after verification\n",
                 "Failure marker in passing family output"),
                (["suite", "M"], fragment, self.timing_marker("M.foreign") + done + ticket,
                 "Scenario timing does not match its executable case result"),
                (["suite", "M"], dict(fragment, timing=True), done + ticket, "Missing check family timing evidence"),
                (["record"], None, "recording summary\n", "Missing case evidence file: history.rcm"),
                (["fork"], None, "fork summary\n", "Missing case evidence file: history.rcm"),
                (["verify"], None, "", "Empty, linked or substituted case evidence file: output.log")):
            with self.subTest(args=args), patch("builtins.print"):
                path.write_text(log)
                row = dict(key="M", args=args)
                result = scenario.finish_case(row, self.root, args, False, job, 0, time.monotonic(), {}, local=True)
                self.assertIsInstance(result, scenario.CaseEvidenceRejection)
                self.assertEqual(result.key, job["key"] if job else "M")
                self.assertEqual(result.reason, reason)
                self.assertFalse(scenario.stop_submissions(result))
        malformed = scenario.OBSERVATION_MARKER + " {invalid\n"
        failed = f"FAILED local case {fragment['key']} {fragment['ticket']}\n"
        args = ["suite", "M"]
        row = dict(key="M", args=args)
        for code, wall_timeout, terminal, owned in (
                (1, False, failed, True),
                (1, False, failed.replace("M.move", "M.other"), False),
                (1, False, failed + "Controls changed during checks.\n", False),
                (2, False, "Controls changed during checks.\n", False),
                (17, False, failed, False),
                (124, True, "", True),
                (124, False, "", False),
                (-9, False, "", False)):
            with self.subTest(code=code, wall_timeout=wall_timeout, terminal=terminal), patch("builtins.print"):
                path.write_text(malformed + terminal)
                parsed = lambda: scenario.finish_case(row, self.root, args, False, fragment, code,
                                                      time.monotonic(), {}, local=True, wall_timeout=wall_timeout)
                if not owned:
                    with self.assertRaises(ValueError):
                        parsed()
                else:
                    result = parsed()
                    self.assertIsInstance(result, scenario.CaseEvidenceRejection)
                    self.assertFalse(scenario.stop_submissions(result))
        for kind, name in (("simulator", "empty.rcm"), ("drill", "empty.drill")):
            with self.subTest(kind=kind), patch("builtins.print"):
                records = self.root / "records" / kind / "completed"
                records.mkdir(parents=True)
                archive = records / name
                archive.touch()
                path.write_text("RECORDED M.move 1 verified, 1 staged\n" + done + ticket)
                result = scenario.finish_case(row, self.root, args, False, fragment,
                                              0, time.monotonic(), {}, local=True)
                self.assertIsInstance(result, scenario.CaseEvidenceRejection)
                self.assertIn(name, result.reason)
                self.assertFalse(scenario.stop_submissions(result))
                archive.unlink()
        for kind in ("simulator", "drill"):
            (self.root / "records" / kind / "completed").rmdir()
            (self.root / "records" / kind).rmdir()
        (self.root / "records").rmdir()
        other = self.root / "outside-records"
        other.mkdir()
        (self.root / "records").symlink_to(other, target_is_directory=True)
        path.write_text("PASS stage\n" + done + ticket)
        args = ["suite", "M"]
        with self.assertRaisesRegex(scenario.CaseEvidenceOwnershipError, "linked native recording root"):
            scenario.finish_case(dict(key="M", args=args), self.root, args, False, fragment,
                                 0, time.monotonic(), {}, local=True)

    def test_local_owned_timeout_preserves_independent_family_results(self):
        row = dict(key="M", args=["suite", "M"], inputs={})
        opts = Namespace(purpose="local", timeout=1, wait=0, jobs=2)
        jobs = [dict(key=f"M.{name}", suite="M", ticket=f"{i:064X}", command=["--suite-jobs", "M"],
                     resource="native", openings=False)
                for i, name in enumerate(("slow", "running", "pending"), 1)]
        item = (None, row, self.root, opts, self.names, {}, row["args"], jobs)
        completed = []

        def command(argv, *, env, stdout, timeout, **_):
            ticket = argv[-1]
            job = next(job for job in jobs if job["ticket"] == ticket)
            key = job["key"]
            if job == jobs[0]:
                records = Path(env["CROSSING_RECORD_DIR"])
                records.mkdir()
                (records / "recent.json").write_text(json.dumps(dict(
                    schema=1, Tick=1773, Paused=False, Winner=-1, ActiveMask=3, ConfigRevision=0, seats=[])))
                observation = dict(Schema=1, CaseId=key, Name="earlier-seat", Facts=dict(IndependentlyObserved=True))
                issue = dict(schema=2, suite="M", family="slow", failingTick=1773,
                             reason="InvalidOperationException", assertion="Required rival delivery", message=None)
                stdout.write(("PASS earlier diagnostic\n" + scenario.OBSERVATION_MARKER + " "
                              + json.dumps(observation) + "\n" + scenario.PRIMARY_FAILURE + json.dumps(issue) + "\n").encode())
                raise subprocess.TimeoutExpired(argv, timeout)
            stdout.write(f"PASS {key}\nFAMILY {key} passed elapsed_us=1\nSTAGE verified {key} {ticket}\n".encode())
            return Namespace(returncode=0)

        def scheduler(fn, take, width):
            self.assertEqual(width, 2)
            first, running = take(), take()
            failed = fn(first)
            self.assertTrue(failed.row["wallTimeout"])
            self.assertEqual(failed.row["lastKnown"]["state"]["Tick"], 1773)
            self.assertEqual(failed.row["primaryFailure"]["assertion"], "Required rival delivery")
            self.assertEqual(failed.row["pass_lines"], 0)
            self.assertNotIn("caseMetrics", failed.row)
            self.assertNotIn("simulation", failed.row)
            with self.assertRaisesRegex(RuntimeError, "status 124"):
                scenario.stop_submissions(failed, official=True)
            yield 0, failed
            pending = take()
            self.assertIsNotNone(pending)
            yield 1, fn(running)
            yield 2, fn(pending)
            self.assertIsNone(take())

        with patch.object(scenario.submissions, "completed", scheduler), \
                patch.object(scenario.isolation, "slot", side_effect=lambda *a, **k: nullcontext({"pressure": {"degraded": False}})), \
                patch.object(scenario.runner, "command", command), patch("builtins.print"):
            (_, result), = scenario.run_families([(0, item)], lambda cases: scenario.direct_cases(cases, 2),
                                                 checkpoint=lambda _, job, result: completed.append(job["key"]))
        scenario.verify_settled_case(self.root / "M", jobs, result.row)
        self.assertEqual(result.status, 124)
        self.assertEqual([ticket["status"] for ticket in result.row["tickets"]], [124, 0, 0])
        self.assertEqual(completed, ["M.running", "M.pending"])
        self.assertEqual(result.row["pass_lines"], 2)
        self.assertIn("exceeded 1s wall bound", (self.root / "M/parts/M.slow/output.log").read_text())
        with self.assertRaisesRegex(ValueError, "assertion or recording totals"):
            scenario.verify_settled_case(self.root / "M", jobs, dict(result.row, pass_lines=3))

    def test_local_failed_family_rejects_malformed_and_substituted_partial_evidence(self):
        row = dict(key="M", args=["suite", "M"])
        key, ticket = "M.Expected", "A" * 64
        job = dict(key=key, ticket=ticket, command=["--suite-jobs", "M"])
        path = self.root / "output.log"
        observation = dict(Schema=1, CaseId=key, Name="earlier-seat", Facts=dict(Observed=True))
        for text, reason in (("{}", "Invalid scenario observation"),
                             (json.dumps(dict(observation, CaseId="M.Substituted")), "Substituted scenario observation")):
            with self.subTest(text=text):
                path.write_text(f"{scenario.OBSERVATION_MARKER} {text}\n")
                with patch("builtins.print") as printed:
                    outcome = scenario.finish_case(row, self.root, row["args"], False, job, 124, 0, {},
                                                   wall_timeout=True, local=True)
                self.assertIsInstance(outcome, scenario.CaseEvidenceRejection)
                self.assertEqual(outcome.key, key)
                self.assertIn(reason, outcome.reason)
                self.assertFalse(scenario.stop_submissions(outcome))
                event, = status_events(printed)
                self.assertEqual((event["state"], event["status"]), ("evidence-rejected", 1))
                self.assertNotIn("assertionsObserved", event)
                with self.assertRaisesRegex(ValueError, reason):
                    scenario.family_log(path, job, 124, scenario.digest(path))
        path.write_text(f"{scenario.OBSERVATION_MARKER} {json.dumps(observation)}\n"
                        f"STAGE verified {key} {ticket}\n")
        with patch("builtins.print"):
            outcome = scenario.finish_case(row, self.root, row["args"], False, job, 0, 0, {}, local=True)
        self.assertIsInstance(outcome, scenario.CaseEvidenceRejection)

    def test_local_rejected_evidence_drains_and_keeps_only_verified_siblings(self):
        suite = "RIDGE_ROLES"
        invalid = suite + ".DuelChecks.BridgeNavigationPaid0"
        row = dict(key=suite, args=["suite", suite], inputs={})
        names = {suite: entry(suite)}
        opts = Namespace(purpose="local", wait=0, timeout=1, jobs=2)
        jobs = [dict(key=key, ticket=f"{i:064X}", suite=suite,
                     command=["--suite-jobs", suite], resource="native", openings=False)
                for i, key in enumerate((invalid, suite + ".Running", suite + ".Pending"), 1)]
        item = (None, row, self.root, opts, names, {}, row["args"], jobs)
        accepted = []

        def command(_dll, _args, _native, *_limits, stdout, fragment, **_kwargs):
            key, ticket = fragment["key"], fragment["ticket"]
            if key == invalid:
                observation = dict(Schema=1, CaseId=key, Name="bridge-navigation-paid",
                                   Facts=dict(Seat=0, Span=6, Opening="Found", Collapsed="Incomplete",
                                              Restored="Found", AuthorizedOpening="Found",
                                              AuthorizedCollapsed="Unreachable", AuthorizedRestored="Found"))
                stdout.write(("SCENARIO_OBSERVATION " + json.dumps(observation) + "\n").encode())
                stdout.write(self.timing_marker(key).encode())
            stdout.write(f"PASS {key}\nFAMILY {key} passed elapsed_us=1\nSTAGE verified {key} {ticket}\n".encode())
            return 0

        def workers(worker, take, width):
            self.assertEqual(width, 2)
            rejected, running = take(), take()
            yield 0, worker(rejected)
            self.assertEqual(running[-1], jobs[1])
            pending = take()
            self.assertEqual(pending[-1], jobs[2])
            yield 1, worker(running)
            yield 2, worker(pending)
            self.assertIsNone(take())

        def checkpoint(_base, job, result):
            scenario.family_log(Path(result["output"]), job, 0, result["log"])
            accepted.append(job["key"])

        with patch.object(scenario, "invoke", command), \
                patch.object(scenario.submissions, "completed", workers), patch("builtins.print") as printed:
            with self.assertRaisesRegex(scenario.UnfinishedFamily, f"Unsealed case evidence: {invalid}"):
                list(scenario.run_families([(0, item)], lambda due: scenario.direct_cases(due, 2),
                                           checkpoint=checkpoint))
        event, = [e for e in status_events(printed) if e["state"] == "evidence-rejected"]
        self.assertEqual((event["case"], event["status"], event["caseEvidenceRejection"]["source"]),
                         (invalid, 1, "case-log"))
        self.assertIn("Invalid Collapsed observation", event["caseEvidenceRejection"]["reason"])
        self.assertNotIn("assertionsObserved", event)
        self.assertEqual(accepted, [j["key"] for j in jobs[1:]])
        self.assertFalse((self.root / suite / "output.log").exists())
        path = self.root / suite / "parts" / invalid / "output.log"
        self.assertIn(f"STAGE verified {invalid}", path.read_text())
        with self.assertRaisesRegex(ValueError, "Invalid Collapsed observation"):
            scenario.family_log(path, jobs[0], 0, scenario.digest(path))
        for status, local in ((0, False), (-9, True)):
            with self.assertRaisesRegex(ValueError, "Invalid Collapsed observation"):
                scenario.finish_case(row, path.parent, row["args"], False, jobs[0], status, 0, {}, local=local)

    def test_local_sensor_timeout_cannot_settle_an_owned_case(self):
        row = dict(key="M", args=["suite", "M"])
        job = dict(key="M.move", suite="M", ticket="A" * 64, command=["--suite-jobs", "M"],
                   resource="native", openings=False)
        opts = Namespace(purpose="local", timeout=5, wait=0)
        error = subprocess.TimeoutExpired(["/bin/ps"], 5)
        with patch.object(scenario.isolation, "slot", return_value=nullcontext({})), \
                patch.object(scenario.runner, "command", side_effect=error):
            with self.assertRaises(subprocess.TimeoutExpired) as raised:
                scenario.run_case(None, row, self.root, opts, self.names, fragment=job)
        self.assertIs(raised.exception, error)

        checkout = self.root / "checkout"
        catalogue = self.situation_catalogue(checkout, {"M.move": ["opening"]})
        original = self.situation_bundle(catalogue, "opening") / "original.rcm"
        runtime = {original: scenario.digest(original)}
        relative = original.relative_to(checkout)
        bundle = self.root / "original-bundle"
        bundle.mkdir()
        evidence = bundle / "original.rcm"
        evidence.write_bytes(b"original replay")
        regress = dict(key="regress", args=["regress", str(bundle)])
        with patch.object(scenario, "PROJECT", checkout):
            regress["inputs"] = scenario.case_inputs(regress["args"])

        def timed_out(argv, *, cwd, timeout, **_):
            frozen = cwd / relative
            if mode == "changed":
                frozen.chmod(0o600)
                frozen.write_bytes(b"changed opening")
            elif mode == "missing":
                frozen.unlink()
            else:
                evidence.write_bytes(b"changed replay")
            raise subprocess.TimeoutExpired(argv, timeout)

        cases = [
            ("changed", row, job, ValueError, "Changed frozen inputs"),
            ("missing", row, None, FileNotFoundError, "original.rcm"),
            ("regress", regress, None, ValueError, "Inputs changed during the case"),
        ]
        for mode, selected, fragment, failure, message in cases:
            with self.subTest(mode=mode), patch.object(scenario, "PROJECT", checkout), \
                    patch.object(scenario.isolation, "slot", return_value=nullcontext({})), \
                    patch.object(scenario.runner, "command", side_effect=timed_out) as launch, patch("builtins.print"):
                out = self.root / mode
                out.mkdir()
                if fragment:
                    (out / selected["key"] / "parts").mkdir(parents=True)
                item = (None, selected, out, opts, self.names, runtime, selected["args"])
                first = (*item, fragment) if fragment else item
                later = (None, dict(row, key="must-stay-queued"), out, opts, self.names, {}, row["args"])
                with self.assertRaisesRegex(failure, message):
                    list(scenario.direct_cases([(0, first), (1, later)], 1))
                launch.assert_called_once()
                self.assertFalse((out / later[1]["key"]).exists())

        def tamper_on_wait_expiry(resource, wait, project=None, **_):
            frozen = project / relative
            frozen.chmod(0o600)
            frozen.write_bytes(b"changed while waiting")
            raise scenario.isolation.SlotWaitExpired("native", 600.003, "exclusive request ahead", wait=600, queued=True)

        tamper_out = self.root / "wait-tamper"
        tamper_out.mkdir()
        with patch.object(scenario, "PROJECT", checkout), \
                patch.object(scenario.isolation, "slot", side_effect=tamper_on_wait_expiry):
            with self.assertRaisesRegex(ValueError, "Changed frozen inputs"):
                scenario.run_case(None, row, tamper_out, opts, self.names, runtime=runtime, fragment=job)

    def test_local_slot_wait_expiry_preserves_siblings_and_fails_closed(self):
        isolation = scenario.isolation
        exc = isolation.SlotWaitExpired("native", 600.003, "exclusive request ahead", wait=600, queued=True)
        exc.add_note("worker traceback")
        self.assertIsInstance(exc, SystemExit)
        self.assertEqual(exc.code, "native wait expired after 600.003s (exclusive request ahead).")
        restored = pickle.loads(pickle.dumps(exc))
        self.assertEqual((type(restored), restored.resource, restored.elapsed, restored.reason, restored.wait,
                          restored.queued, restored.code, restored.__notes__),
                         (isolation.SlotWaitExpired, "native", 600.003, "exclusive request ahead", 600,
                          True, exc.code, ["worker traceback"]))
        with self.assertRaises(TypeError):
            isolation.SlotWaitExpired("native", 1.0, "exclusive request ahead", wait=0, queued=1)
        with self.assertRaises(isolation.SlotWaitExpired) as default_wait:
            isolation._remaining(dict(resource="native", reason="exclusive request ahead"), time.monotonic() - 1, 0)
        self.assertFalse(default_wait.exception.queued)
        # Rounding down cannot push a real expiry below its deadline; elapsed < wait is rejected.
        sub_ms = isolation.SlotWaitExpired("native", 600.00004, "exclusive request ahead", wait=600.00004, queued=True)
        self.assertEqual(isolation.queued_wait_expired(sub_ms, resource="native")["elapsed_s"], 600.00004)
        self.assertIsNone(isolation.queued_wait_expired(
            isolation.SlotWaitExpired("native", 0.1, "exclusive request ahead", wait=600, queued=True), resource="native"))

        project = self.root / "slot-project"
        project.mkdir()
        host = dict(cpu_count=8, memory_mib=65536)
        quiet = dict(ready=True, degraded=False, pressure_level=1, cpu_busy_pct=10, memory_free_pct=80, used_mib=8192,
                     compressed_growth_mib_s=0, swap_growth_mib_s=0, disk_busy_pct=0, gpu_busy_pct=0)
        for mode, resource, sensor, blocker_res, expected_queued, expected_reason in (
                ("exclusive-ahead", "native", quiet, "measure", True, "exclusive request ahead"),
                ("memory-pressure", "native", dict(quiet, pressure_level=2), None, False, "memory pressure"),
                ("cpu-headroom", "native", dict(quiet, cpu_busy_pct=85), "native", False, "waiting for CPU headroom"),
                ("budget", "native", quiet, "budget", False, "aggregate CPU, memory or GPU budget"),
                ("measure", "measure", quiet, "native", False, "draining earlier work")):
            with self.subTest(mode=mode), patch.object(isolation, "ROOT", project), \
                    patch.object(isolation, "LOCK", self.root / f"lock-{mode}"), \
                    patch.object(isolation, "hardware", return_value=host), \
                    patch.object(isolation, "sample", return_value=sensor), \
                    patch.object(isolation, "preflight"), \
                    patch.object(isolation, "_workspace", return_value=nullcontext()), \
                    redirect_stderr(io.StringIO()):
                with tempfile.NamedTemporaryFile(dir=isolation._directory(), prefix="lease-", delete=False) as pin:
                    fcntl.flock(pin, fcntl.LOCK_EX)
                    if blocker_res is not None:
                        cost = [0, host["memory_mib"], 0] if blocker_res == "budget" else [0, 0, 0]
                        with isolation._registry() as state:
                            state["jobs"].append(dict(resource="native" if blocker_res == "budget" else blocker_res,
                                                      active=True, pid=os.getpid(), ticket="0" * 48,
                                                      lease=Path(pin.name).name, project=[None], cost=cost))
                    with self.assertRaises(isolation.SlotWaitExpired) as raised:
                        with isolation._slot(resource, 0, None if resource == "measure" else project):
                            self.fail("Expected wait expiry")
                    self.assertEqual((raised.exception.resource, raised.exception.reason, raised.exception.wait,
                                      raised.exception.queued), (resource, expected_reason, 0, expected_queued))

        # Local mixed siblings (fragmented M + independent unfragmented N) continue on queued expiry.
        opts = Namespace(purpose="local", timeout=5, wait=600, jobs=2, allow_native=0)
        names = {**self.names, "N": dict(entry("N"), recording="ExplicitRecorder")}
        m_row, n_row = dict(key="M", args=["suite", "M"], inputs={}), dict(key="N", args=["suite", "N"], inputs={})
        jobs = [dict(key=f"M.{n}", suite="M", ticket=f"{i:064X}", command=["--suite-jobs", "M"],
                     resource="native", openings=False) for i, n in enumerate(("blocked", "running", "pending"), 1)]
        expected_info = dict(resource="native", reason="exclusive request ahead", elapsed_s=600.003, wait_s=600)
        real_invoke = scenario.invoke
        for expire_target in ("M.blocked", "N"):
            out = self.root / f"mixed-{expire_target}"
            out.mkdir()
            calls = []
            def tracked(dll, args, native, timeout, wait, *, fragment=None, **kwargs):
                calls.append(fragment["key"] if fragment else args[1])
                return real_invoke(dll, args, native, timeout, wait, fragment=fragment, **kwargs)
            def slot_for(resource, wait, project=None, **_):
                if calls[-1] == expire_target:
                    raise isolation.SlotWaitExpired(resource, 600.003, "exclusive request ahead", wait=wait, queued=True)
                return nullcontext(dict(resource=resource, queue_s=0.1, run_s=0.2, started_s=1.0, ended_s=1.2,
                                        pressure={"degraded": False}))
            def command(argv, *, stdout, **_):
                key = calls[-1]
                tail = f"FAMILY {key} passed elapsed_us=1\nSTAGE verified {key} {argv[-1]}\n" if key.startswith("M.") else ""
                stdout.write(f"PASS {key}\n{tail}".encode())
                return Namespace(returncode=0)
            def scheduler(fn, take, width):
                q, idx = [x for _ in range(width) if (x := take()) is not None], 0
                while q:
                    yield idx, fn(q.pop(0))
                    idx += 1
                    while len(q) < width and (nxt := take()) is not None:
                        q.append(nxt)
            cases = [(0, (None, m_row, out, opts, names, {}, m_row["args"], jobs)),
                     (1, (None, n_row, out, opts, names, {}, n_row["args"]))]
            with self.subTest(expire_target=expire_target), patch.object(scenario.submissions, "completed", scheduler), \
                    patch.object(scenario, "invoke", side_effect=tracked), \
                    patch.object(scenario.isolation, "slot", side_effect=slot_for), \
                    patch.object(scenario.runner, "command", side_effect=command), patch("builtins.print") as printed:
                settled = dict(scenario.run_families(cases, lambda ready: scenario.direct_cases(ready, 2)))
            m_res, n_res = settled[0], settled[1]
            scenario.verify_settled_case(out / "M", jobs, m_res.row)
            scenario.verify_settled_case(out / "N", None, n_res.row)
            blocked_row = m_res.row if expire_target == "M.blocked" else n_res.row
            self.assertEqual((m_res.status, n_res.status), (1, 0) if expire_target == "M.blocked" else (0, 1))
            self.assertEqual(blocked_row["slotWaitExpired"], expected_info)
            self.assertNotIn("wallTimeout", blocked_row)
            self.assertEqual([(e["status"], e["slotWaitExpired"]) for e in status_events(printed)
                              if e["case"] == expire_target and e["state"] == "blocked"], [(1, expected_info)])

        # Adverse controls: official, non-queued, cancellations, unsafe/monitor, prose-only, malformed/boolean/elapsed<wait.
        job = jobs[0]
        for label, purpose, error in (
                ("official", "official", exc),
                ("memory-pressure", "local", isolation.SlotWaitExpired("native", 600.003, "memory pressure", wait=600, queued=False)),
                ("cpu-headroom", "local", isolation.SlotWaitExpired("native", 600.003, "waiting for CPU headroom", wait=600, queued=False)),
                ("elapsed-short", "local", isolation.SlotWaitExpired("native", 0.1, "exclusive request ahead", wait=600, queued=True)),
                ("measure", "local", isolation.SlotWaitExpired("measure", 600.003, "exclusive request ahead", wait=600, queued=True)),
                ("mismatched-res", "local", isolation.SlotWaitExpired("light", 600.003, "exclusive request ahead", wait=600, queued=True)),
                ("sigterm", "local", SystemExit(143)), ("sigint", "local", KeyboardInterrupt()),
                ("unsafe", "local", SystemExit("Unsafe isolation file")),
                ("counters", "local", SystemExit("native requires full host counters (CPU unavailable).")),
                ("replaced", "local", SystemExit("Isolation project replaced while queued")),
                ("monitor", "local", RuntimeError("Player memory stop: player exceeded its memory reservation"))):
            for fragment in (job, None):
                out = self.root / f"adverse-{label}-{int(fragment is not None)}"
                out.mkdir()
                with self.subTest(label=label, fragment=bool(fragment)), patch.object(scenario.isolation, "slot", side_effect=error):
                    with self.assertRaises(type(error)):
                        scenario.run_case(None, m_row, out, Namespace(purpose=purpose, timeout=5, wait=600),
                                          self.names, fragment=fragment)

        prose_dir = self.root / "prose"
        prose_dir.mkdir()
        (prose_dir / "output.log").write_text("ERROR native wait expired after 600.003s (exclusive request ahead).\n")
        with patch("builtins.print"):
            prose = scenario.finish_case(m_row, prose_dir, m_row["args"], False, job, 1, time.monotonic(), {})
            typed = scenario.finish_case(m_row, prose_dir, m_row["args"], False, job, 1, time.monotonic(), {},
                                         wait_expired=expected_info)
        self.assertTrue(scenario.stop_submissions(prose))
        self.assertFalse(scenario.stop_submissions(typed))
        self.assertTrue(scenario.stop_submissions(typed, official=True))
        for bad_row in (dict(typed.row, wallTimeout=True), dict(typed.row, pass_lines=False)):
            self.assertTrue(scenario.stop_submissions(completion(bad_row)))
        with self.assertRaisesRegex(RuntimeError, "status 124"):
            scenario.stop_submissions(completion(dict(typed.row, status=124)))
        for bad_info in (True, {}, dict(expected_info, resource="measure"), dict(expected_info, resource="light"),
                         dict(expected_info, reason=""), dict(expected_info, elapsed_s=0.1),
                         dict(expected_info, elapsed_s=True), dict(expected_info, wait_s=False),
                         dict(expected_info, elapsed_s=float("inf"))):
            self.assertFalse(isolation.valid_wait_expired(bad_info, resource="native"))
            with self.assertRaisesRegex(ValueError, "slot wait expiry"):
                scenario.verify_case_evidence(prose_dir, dict(typed.row, slotWaitExpired=bad_info))
        for bad_status, bad_wall in ((0, False), (124, False), (1, True)):
            with self.assertRaisesRegex(ValueError, "slot wait expiry"):
                scenario.finish_case(m_row, prose_dir, m_row["args"], False, job, bad_status, time.monotonic(), {},
                                     wall_timeout=bad_wall, wait_expired=expected_info)
        forged_dir = self.root / "forged-family"
        part = forged_dir / "parts" / job["key"]
        part.mkdir(parents=True)
        part_log = part / "output.log"
        part_log.write_text(f"PASS {job['key']}\nFAMILY {job['key']} passed elapsed_us=1\nSTAGE verified {job['key']} {job['ticket']}\n")
        forged_row = dict(m_row, status=0, pass_lines=1, native=False, recorded=[], log=scenario.digest(part_log),
                          assertions={job["key"]: scenario.fingerprint([f"PASS {job['key']}"])},
                          tickets=[dict(ticket=job["ticket"], log=scenario.digest(part_log), status=0, slotWaitExpired=expected_info)])
        with self.assertRaisesRegex(ValueError, "slot wait expiry"):
            scenario.verify_families(forged_dir, [job], forged_row)
        with self.assertRaisesRegex(ValueError, "slot wait expiry"):
            scenario.verify_case_evidence(part, dict(m_row, status=0, pass_lines=1, native=False, recorded=[],
                                                     log=scenario.digest(part_log), slotWaitExpired=expected_info))

    def test_local_family_retry_restores_verified_siblings_and_reconciles_loss(self):
        project = self.root / "Crossing"
        dll = project / "Tests/bin/Checks.dll"
        dll.parent.mkdir(parents=True)
        dll.write_bytes(b"same assembly")
        target = str(dll.relative_to(project))
        source = dict(profile=dict(TargetPath=str(dll)))
        names = {"M": dict(entry("M"), localFamilies=True, recording="Managed")}
        jobs = [dict(key=f"M.{letter}", suite="M", resource="native", ticket=letter * 64,
                     command=["--suite-jobs", "M"], openings=False, timing=True) for letter in "ABC"]
        catalogue = self.situation_catalogue(project, {"M.A": ["alpha"], "M.B": ["beta"]})
        alpha = self.situation_bundle(catalogue, "alpha")
        self.situation_bundle(catalogue, "beta")
        author = project / "Tests/Fixtures/Scenarios/shared-author/original.rcm"
        author.parent.mkdir(parents=True)
        author.write_bytes(b"recorded author input")
        unrelated_directory = author.parent.with_name("unrelated")
        unrelated_directory.mkdir()
        author_backup = self.root / "original-author.rcm"
        directory_backup = self.root / "original-author-directory"
        bundle = self.root / "managed-regression"
        inventory = project / "Tools/checkout_inventory.json"
        author_a = True

        def write_author_routes(*, include_a=True, unrelated=False):
            sources = {"M.C": {author.parent.name: [author.name]}}
            if include_a:
                sources["M.A"] = sources["M.C"]
            if unrelated:
                sources["N.Other"] = {"unavailable": ["original.rcm"]}
            inventory.write_text(json.dumps({"scenarioInputs": sources}))

        write_author_routes()
        cleaned, invoked = [], []
        mode = ""
        private = False
        host = project / "Builds/Host/CrossingServer"

        def run(dll, args, native, *rest, env, stdout, fragment, purpose, project, **kwargs):
            self.assertEqual((purpose, native), ("local", private))
            if args[0] == "regress":
                self.assertTrue((project / author.relative_to(self.root / "Crossing")).is_file())
                self.assertTrue((project / "Tests/Fixtures/Situations/alpha/expected.json").is_file())
                invoked.append("regress")
                stdout.write(b"PASS managed regression\n")
                return 0
            if fragment is None:
                invoked.append(args[1])
                if args[1] == "N" and not mode.startswith("direct-"):
                    stdout.write(b'SCENARIO_OBSERVATION {"Schema":1,"CaseId":"N","Name":"case-complete",'
                                 b'"Facts":{"Owner":"Direct.Run","Passed":true}}\n')
                else:
                    stdout.write(b"PASS direct diagnostic without verdict\n")
                return 0
            key = fragment["key"]
            invoked.append(key)
            fixtures = project / "Tests/Fixtures/Situations"
            expected = {"M.A": ["alpha"], "M.B": ["beta"], "M.C": []}[key]
            self.assertEqual(sorted(p.name for p in fixtures.iterdir()) if fixtures.exists() else [], expected)
            raw = project / author.relative_to(self.root / "Crossing")
            self.assertEqual(raw.exists(), key == "M.C" or key == "M.A" and author_a)
            if key == "M.A" and mode in ("live-author-removed", "live-author-unrelated"):
                write_author_routes(include_a=mode != "live-author-removed",
                                    unrelated=mode == "live-author-unrelated")
            if mode == "evidence-rejected" and key == "M.B":
                stdout.write(b"SCENARIO_OBSERVATION {}\n")
            if mode.startswith("failed") and key == "M.B":
                stdout.write(b"PASS earlier assertion\nFAIL retained known failure\n")
                return 3
            if mode == "wait-expired" and key == "M.B":
                exc = scenario.isolation.SlotWaitExpired(
                    "native", 600.003, "exclusive request ahead", wait=rest[1], queued=True)
                if kwargs.get("timing") is not None:
                    kwargs["timing"].update(queue_s=round(exc.elapsed, 4), run_s=0)
                raise exc
            if private and fragment["hostEvidence"]:
                failed = mode in ("bad-host-bytes", "missing-host-companion")
                name = "host-" + "2"*32
                relative = Path("hosts-" + "1"*32) / name / ("failed" if failed else "completed") / f"{name}.rcm"
                recording = Path(env["CROSSING_RECORD_DIR"]) / relative
                recording.parent.mkdir(parents=True)
                recording.write_bytes(b"host evidence")
                stdout.write(f"HOST_EVIDENCE {relative} {scenario.digest(recording).upper()} "
                             f"{recording.stat().st_size}\n".encode())
                if mode == "bad-host-bytes":
                    note = recording.with_suffix(".txt")
                    note.write_bytes(b"failure note")
                    stdout.write(f"HOST_EVIDENCE {relative.with_suffix('.txt')} {scenario.digest(note).upper()} "
                                 f"{note.stat().st_size}\n".encode())
                    recording.write_bytes(b"changed bytes")
                if failed:
                    stdout.write(f"FAILED local case {key} {fragment['ticket']}\n".encode())
                    return 1
            folder = Path(env["CROSSING_RECORD_DIR"]) / "simulator/completed"
            folder.mkdir(parents=True)
            (folder / "history.rcm").write_bytes(key.encode())
            declared = 2 if mode == "recording-rejected" and key == "M.B" else 1
            if mode == "extra-ticket" and key == "M.B":
                stdout.write(f"STAGE verified {key} {fragment['ticket']}\n".encode())
            stdout.write((f"PASS {key} outcome\nRECORDED {key} {declared} verified, 0 staged\n"
                          + self.timing_marker(key) + f"FAMILY {key} passed elapsed_us=12\n"
                          f"STAGE verified {key} {fragment['ticket']}\n").encode())
            return 0

        def workers(fn, take, width):
            jobs = [task for _ in range(width) if (task := take()) is not None]
            try:
                for i, task in enumerate(jobs):
                    if i == 1 and mode == "lost":
                        raise RuntimeError("Submission 1 exited without a result")
                    result = fn(task)
                    yield i, result
                    if mode == "duplicate":
                        yield i, result
                    if (pending := take()) is not None:
                        jobs.append(pending)
                # Alter source files after the workers used their frozen
                # copies. The catalogue and their results stay identical.
                if mode == "live-author-extra":
                    (author.parent / "unlisted.json").write_text("{}")
                if mode == "live-author-link":
                    author.rename(author_backup)
                    author.symlink_to(author_backup)
                if mode == "live-author-directory-link":
                    author.parent.rename(directory_backup)
                    author.parent.symlink_to(directory_backup, target_is_directory=True)
                if mode == "live-unrelated-extra":
                    (unrelated_directory / "unlisted.json").write_text("{}")
                if mode == "live-regress-bundle":
                    (bundle / "original.rcm").write_bytes(b"different bundle after the worker")
            finally:
                cleaned.append(mode)

        def batch(name, retry=None, *, changed=False, compare=None, plan=None):
            nonlocal mode
            mode = name
            invoked.clear()
            out = self.root / name
            outputs = {target: scenario.digest(dll)}
            args = ["--out", str(out), "--no-build", "--jobs", "3", "--timeout", "1", "--wait", "0",
                    *(["--allow-native", "1"] if private else []),
                    *(["--retry", str(retry)] if retry else
                      (["--compare", str(compare)] if compare else []) +
                      (["--plan", str(plan)] if plan else ["M"]))]
            harness = {"verifier": "changed" if changed else "baseline"}
            build = dict(source=source, outputs=outputs, builds=0)
            with patch.object(scenario, "PROJECT", project), patch.object(scenario, "invoke", run), \
                    patch.object(scenario, "HOST", host), patch.object(scenario.managed, "require_host"), \
                    patch.object(scenario, "suite_jobs", side_effect=lambda rows, *_:
                                 {"M": jobs} if any(row["key"] == "M" for row in rows) else {}), \
                    patch.object(scenario, "prepare", return_value=nullcontext((dll, build))), \
                    patch.object(scenario, "inputs", return_value=source), \
                    patch.object(scenario, "siblings", return_value=outputs), \
                    patch.object(scenario, "harness", return_value=harness), \
                    patch.object(scenario.projections, "check", return_value=("rules",)), \
                    patch.object(scenario.isolation, "output_producer", return_value=nullcontext({})), \
                    patch.object(scenario.isolation, "producer", return_value=nullcontext({})) as pin_prior, \
                    patch.object(scenario.isolation, "require_counter_access"), \
                    patch.object(scenario.submissions, "width", return_value=3), \
                    patch.object(scenario.submissions, "completed", workers), \
                    patch.object(scenario, "current_direct_owners", return_value={"N": ("Direct.Run",)}), \
                    patch("builtins.print"):
                status = scenario.batch(args, registry=lambda _: (names, None))
                if retry:
                    pin_prior.assert_called_once_with("scenario-family-retry", retry.parent)
            return status, out / "receipt.json"

        _, control = batch("fresh")
        baseline = scenario.reference(control, target)[1][0]
        for initial, retry, expected in (("failed", "resume-failed", ["M.B"]),
                                         ("wait-expired", "resume-wait-expired", ["M.B"]),
                                         ("failed-stale", "resume-stale", ["M.A", "M.B"]),
                                         ("failed-log", "resume-log", ["M.B", "M.C"]),
                                         ("failed-build", "resume-build", ["M.A", "M.B", "M.C"]),
                                         ("failed-input", "resume-input", ["M.A", "M.B"]),
                                         ("failed-author-removed", "resume-author-removed", ["M.A", "M.B"]),
                                         ("failed-author-unrelated", "resume-author-unrelated", ["M.B"]),
                                         ("lost", "resume-lost", ["M.B", "M.C"]),
                                         ("evidence-rejected", "resume-evidence-rejected", ["M.B"]),
                                         ("recording-rejected", "resume-recording-rejected", ["M.B"]),
                                         ("extra-ticket", "resume-extra-ticket", ["M.B"])):
            with self.subTest(initial=initial):
                receipt = self.root / initial / "receipt.json"
                if initial == "lost":
                    with self.assertRaisesRegex(RuntimeError, "exited without"):
                        batch(initial)
                    self.assertEqual(cleaned[-1], "lost")
                    self.assertEqual(runner.read(receipt)["results"], [])
                    self.assertTrue((receipt.parent / "retry.sha256").is_file())
                    self.assertFalse((receipt.parent / "receipt.sha256").exists())
                    with self.assertRaisesRegex(ValueError, "Incomplete"):
                        scenario.reference(receipt, target)
                elif initial in ("evidence-rejected", "recording-rejected", "extra-ticket"):
                    reasons = {"evidence-rejected": "Invalid scenario observation",
                               "recording-rejected": "Expected 2 verified histories, retained 1",
                               "extra-ticket": "Missing check family ticket"}
                    with self.assertRaisesRegex(scenario.UnfinishedFamily, f"M.B: {reasons[initial]}"):
                        batch(initial)
                    self.assertEqual(invoked, ["M.A", "M.B", "M.C"])
                    pending = runner.read(receipt)
                    self.assertFalse(pending["complete"])
                    self.assertEqual(pending["results"], [])
                    self.assertEqual(set(pending["familyProgress"]["M"]), {jobs[0]["ticket"], jobs[2]["ticket"]})
                    self.assertTrue((receipt.parent / "retry.sha256").is_file())
                    self.assertFalse((receipt.parent / "receipt.sha256").exists())
                    with self.assertRaisesRegex(ValueError, "Incomplete"):
                        scenario.reference(receipt, target)
                else:
                    self.assertEqual(batch(initial)[0], 1)
                    settled = scenario.reference(receipt, target)[1][0]
                    self.assertEqual(settled["status"], 1 if initial == "wait-expired" else 3)
                    if initial == "wait-expired":
                        self.assertEqual(settled["slotWaitExpired"]["reason"], "exclusive request ahead")
                        self.assertEqual(settled["tickets"][1]["slotWaitExpired"], settled["slotWaitExpired"])
                        self.assertEqual([t["status"] for t in settled["tickets"]], [0, 1, 0])
                if initial == "failed-stale":
                    (receipt.parent / "M/parts/M.A/records/simulator/completed/history.rcm").write_bytes(b"changed")
                if initial == "failed-log":
                    (receipt.parent / "M/parts/M.C/output.log").write_bytes(b"changed")
                if initial == "failed-input":
                    (alpha / "expected.json").write_bytes(b"new expectation")
                if initial in ("failed-author-removed", "failed-author-unrelated"):
                    author_a = initial != "failed-author-removed"
                    # M.C still consumes the exact file, so the aggregate
                    # file set and bytes cannot detect M.A's removed binding.
                    write_author_routes(include_a=author_a, unrelated=author_a)
                status, result = batch(retry, receipt, changed=initial == "failed-build")
                self.assertEqual(status, 0)
                self.assertEqual(invoked, expected)
                if initial == "failed-author-removed":
                    prior_runtime = runner.read(receipt.parent / "build.json")["runtime"]
                    self.assertEqual(runner.read(result.parent / "build.json")["runtime"], prior_runtime)
                row = scenario.reference(result, target)[1][0]
                self.assertEqual((row["assertions"], row["simulation"]), (baseline["assertions"], baseline["simulation"]))
                self.assertEqual(row["caseMetrics"], baseline["caseMetrics"])
                self.assertEqual(["reused" in t for t in row["tickets"]], [job["key"] not in expected for job in jobs])
                self.assertTrue(all(t.get("reused", scenario.digest(receipt)) == scenario.digest(receipt)
                                    for t in row["tickets"]))
                if initial == "failed-input":
                    (alpha / "expected.json").write_bytes(b"alpha/expected.json")
                author_a = True
                write_author_routes()

        with self.assertRaisesRegex(ValueError, "Results remain unsealed"):
            batch("live-author-removed")
        self.assertFalse((self.root / "live-author-removed/receipt.sha256").exists())
        write_author_routes()
        self.assertEqual(batch("live-author-unrelated")[0], 0)
        write_author_routes()
        with self.assertRaisesRegex(ValueError, "Incomplete or unlisted author source"):
            batch("live-author-extra")
        self.assertFalse((self.root / "live-author-extra/receipt.sha256").exists())
        (author.parent / "unlisted.json").rename(self.root / "unlisted.json")
        with self.assertRaisesRegex(ValueError, "linked or substituted case evidence file"):
            batch("live-author-link")
        self.assertFalse((self.root / "live-author-link/receipt.sha256").exists())
        author.rename(self.root / "unexpected-author-link")
        author_backup.rename(author)
        with self.assertRaisesRegex(ValueError, "linked case directory"):
            batch("live-author-directory-link")
        self.assertFalse((self.root / "live-author-directory-link/receipt.sha256").exists())
        author.parent.rename(self.root / "unexpected-author-directory-link")
        directory_backup.rename(author.parent)
        self.assertEqual(batch("live-unrelated-extra")[0], 0)

        write_author_routes(include_a=False)
        with self.assertRaisesRegex(ValueError, "Changed batch workload or fixture inputs"):
            batch("compare-author-removed", compare=control)
        self.assertEqual(invoked, [])
        write_author_routes()
        author.write_bytes(b"different recorded author input")
        with self.assertRaisesRegex(ValueError, "Changed batch workload or fixture inputs"):
            batch("compare-author-bytes", compare=control)
        self.assertEqual(invoked, [])
        author.write_bytes(b"recorded author input")
        write_author_routes(unrelated=True)
        dll.write_bytes(b"different assembly, same behavior")
        self.assertEqual(batch("compare-author-unrelated", compare=control, changed=True)[0], 0)
        self.assertEqual(invoked, ["M.A", "M.B", "M.C"])
        dll.write_bytes(b"same assembly")
        write_author_routes()

        bundle.mkdir()
        (bundle / "managed.json").write_text("{}")
        (bundle / "case.json").write_text('{"suite":"M","family":"A"}')
        original = bundle / "original.rcm"
        original.write_bytes(b"managed replay")
        plan = self.root / "managed-regression-plan.json"
        plan.write_text(json.dumps([dict(key="regress", args=["regress", str(bundle)])]))
        status, regress_control = batch("regress-control", plan=plan)
        self.assertEqual(status, 0)
        self.assertEqual(invoked, ["regress"])
        for mutation in ("removed", "bytes"):
            with self.subTest(mutation=mutation):
                if mutation == "removed":
                    write_author_routes(include_a=False)
                else:
                    author.write_bytes(b"changed authored input")
                with self.assertRaisesRegex(ValueError, "Changed batch workload or fixture inputs"):
                    batch(f"compare-regress-author-{mutation}", compare=regress_control, plan=plan)
                self.assertEqual(invoked, [])
                write_author_routes()
                author.write_bytes(b"recorded author input")
        write_author_routes(unrelated=True)
        self.assertEqual(batch("compare-regress-unrelated", compare=regress_control, plan=plan)[0], 0)
        write_author_routes()
        with self.assertRaisesRegex(ValueError, "Case input changed during batch"):
            batch("live-regress-bundle", plan=plan)
        self.assertFalse((self.root / "live-regress-bundle/receipt.sha256").exists())

        self.situation_catalogue(project, {"M.RemovedCase": ["alpha"], "M.B": ["beta"]})
        with self.assertRaisesRegex(ValueError, "catalogue differs from compiled cases"):
            batch("removed-case")
        self.assertEqual(invoked, [])
        self.situation_catalogue(project, {"M.C": ["alpha"], "M.B": ["beta"]})
        with self.assertRaisesRegex(ValueError, "Changed batch workload or fixture inputs"):
            batch("compare-changed-membership", compare=control)
        self.assertEqual(invoked, [])
        self.situation_catalogue(project, {"M.A": ["alpha"], "M.B": ["beta"]})

        with self.assertRaisesRegex(ValueError, "Unexpected check family completion"):
            batch("duplicate")
        duplicate = self.root / "duplicate" / "receipt.json"
        self.assertFalse((duplicate.parent / "retry.sha256").exists())
        with self.assertRaisesRegex(ValueError, "Incomplete"):
            batch("resume-duplicate", duplicate)
        lost = self.root / "lost" / "receipt.json"
        lost.write_bytes(lost.read_bytes() + b" ")
        with self.assertRaisesRegex(ValueError, "Incomplete"):
            batch("resume-changed-receipt", lost)

        private = True
        names["M"].update(host=True, execution="native", recording="PrivateHost")
        for job in jobs:
            job.update(privateHost=True, hostEvidence=job["key"] == "M.B")
        host.parent.mkdir(parents=True)
        host.write_bytes(b"sealed executable")
        for initial, expected, retry_due in (
                ("bad-host-bytes", "Changed native recording evidence", ["M.B"]),
                ("missing-host-companion", "Missing failed native recording companion", ["M.B", "M.C"])):
            with self.subTest(initial=initial):
                with self.assertRaisesRegex(scenario.UnfinishedFamily, expected):
                    batch(initial)
                receipt = self.root / initial / "receipt.json"
                self.assertFalse((receipt.parent / "receipt.sha256").exists())
                self.assertEqual((receipt.parent / "retry.sha256").read_text().strip(), scenario.digest(receipt))
                incomplete = runner.read(receipt)
                self.assertFalse(incomplete["complete"])
                self.assertEqual(set(incomplete["familyProgress"]["M"]), {"A"*64, "C"*64})
                self.assertEqual(incomplete["results"], [])
                if initial == "missing-host-companion":
                    damaged = receipt.parent / "M/parts/M.C/records/simulator/completed/history.rcm"
                    damaged.write_bytes(b"changed previously valid history")
                status, resumed = batch(f"resume-{initial}", receipt)
                self.assertEqual(status, 0)
                self.assertEqual(invoked, retry_due)
                result, = scenario.reference(resumed, target)[1]
                self.assertTrue(result["native"])
                self.assertEqual([ticket["ticket"] for ticket in result["tickets"] if "reused" in ticket],
                                 [job["ticket"] for job in jobs if job["key"] not in retry_due])

        private = False
        names.update(M=dict(entry("M"), localFamilies=True, recording="Managed"), N=entry("N"), P=entry("P"))
        for job in jobs:
            job.pop("privateHost", None)
            job.pop("hostEvidence", None)
        for label, providers in (("only", ["N", "P"]), ("mixed", ["N", "M", "P"])):
            with self.subTest(rejected_direct=label):
                plan = self.root / f"direct-{label}-plan.json"
                plan.write_text(json.dumps([dict(key=key, args=["suite", key]) for key in providers]))
                with self.assertRaisesRegex(scenario.UnfinishedFamily, "N: Missing returned suite assertion"):
                    batch(f"direct-{label}", plan=plan)
                receipt = self.root / f"direct-{label}" / "receipt.json"
                saved = runner.read(receipt)
                self.assertEqual(saved["rejectedDirect"], ["N"])
                self.assertTrue((receipt.parent / "retry.sha256").is_file())
                self.assertEqual([row["key"] for row in saved["results"]], providers[1:])
                self.assertEqual(providers[1:], [row["key"] for row in saved["results"] if row["status"] == 0])
                self.assertEqual(batch(f"resume-direct-{label}", receipt)[0], 0)
                self.assertEqual(invoked, ["N"])

    def test_only_the_paired_scale_process_uses_the_shared_entry(self):
        # Exercise the launcher's ticket and opening-owner choices without
        # admitting a compiler or starting Checks. A retry may lose its owner.
        names = {k: entry(k) for k in ("SCALE_OPENING", "SCALE", "SITING")}
        dll = self.root / "Checks.dll"
        def managed(command, *, stdout, **kwargs):
            stdout.write(b"PASS dispatch\n")
            if "--suite-jobs" in command:
                stdout.write(f"FAMILY {part['key']} passed elapsed_us=21\n".encode())
                stdout.write(f"STAGE verified {part['key']} {part['ticket']}\n".encode())
            return Namespace(returncode=0)
        pair = ("owner", "all")
        with patch.object(scenario.isolation, "slot", side_effect=lambda *a, **kw: nullcontext({})), \
                patch.object(scenario.runner, "command", side_effect=managed) as run:
            for key, selector, linked in (("owner", "SCALE_OPENING", pair), ("all", "SCALE", pair),
                                           ("retry", "SCALE", None), ("site", "SITING", pair)):
                args = ["suite", selector]
                opts = Namespace(opening_pair=linked, timeout=3, wait=5, purpose="official")
                item = (dll, dict(key=key, args=args), self.root, opts, names, {}, args)
                route = ["scenario", *args]
                if selector in ("SCALE", "SCALE_OPENING"):
                    discovery = []
                    if selector == "SCALE":
                        discovery.append(dict(key="SCALE.ScaleOpenings", suite=selector, resource="managed",
                                              openings=False, ticket="A"*64))
                    if selector == "SCALE_OPENING" or not linked:
                        for letter in ("B", "C"):
                            discovery.append(dict(key=f"{selector}.OpeningDeliveries.{letter}", suite=selector,
                                                  resource="managed", openings=True, ticket=letter*64))
                    with patch.object(scenario, "discover_jobs", return_value=discovery) as listing:
                        parts = scenario.suite_jobs([item[1]], dll, names, opts)[key]
                    self.assertEqual(len(parts), len(discovery))
                    purpose = ["--purpose", "official", "--suite-jobs", selector]
                    if linked and selector == "SCALE":
                        purpose.append("--paired")
                    listing.assert_called_once_with(dll, purpose, env=scenario.case_environment())
                    part = parts[-1]
                    item = (*item, part)
                    (self.root / key / "parts").mkdir(parents=True)
                    route = [*purpose[2:], part["ticket"], part["key"]]
                self.assertEqual(scenario.submit(item).status, 0)
                self.assertEqual(run.call_args.args[0], ["dotnet", dll, "--purpose", "official", *route])

    def test_opening_discovery_keeps_stage_owner_and_rejects_foreign_cases(self):
        dll = self.root / "Checks.dll"
        owner = dict(key="SCALE_OPENING.OpeningDeliveries.A", suite="SCALE_OPENING", resource="managed",
                     openings=True, ticket="A" * 64, survey="68231W")
        alias = dict(owner, key="SCALE.OpeningDeliveries.A", suite="SCALE", ticket="B" * 64)
        other = dict(owner, key="NETWORK.Unrelated", suite="NETWORK", ticket="C" * 64)
        stage = dict(alias, survey=None)
        default = dict(stage, key="SCALE.ScaleOpenings", openings=False, ticket="D" * 64)

        def discover(command, *jobs):
            output = Namespace(stdout=json.dumps(jobs).encode())
            with patch.object(scenario.isolation, "command", return_value=output) as launched:
                result = scenario.discover_jobs(dll, ["--purpose", "official", *command])
                self.assertEqual(launched.call_args.kwargs["timeout"], 30)
                return result

        self.assertEqual(discover(["--suite-jobs", "SCALE_OPENING"], owner), [owner])
        self.assertEqual(discover(["--suite-jobs", "SCALE"], alias), [alias])
        self.assertEqual(discover(scenario.STAGE_DEFAULTS, default), [default])
        self.assertEqual(discover(scenario.STAGE_REUSE, default, stage), [default, stage])
        for command, jobs in ((scenario.STAGE_DEFAULTS, (stage,)),
                              (scenario.STAGE_DEFAULTS, (owner,)),
                              (scenario.STAGE_DEFAULTS, (stage, owner)),
                              (["--suite-jobs", "SCALE_OPENING"], (alias,)),
                              (["--suite-jobs", "SCALE_OPENING"], (dict(owner, key=alias["key"]),)),
                              (["--suite-jobs", "SCALE_OPENING"], (dict(owner, survey=None),)),
                              (["--suite-jobs", "NETWORK"], (other,))):
            with self.subTest(command=command, jobs=jobs), self.assertRaises(ValueError):
                discover(command, *jobs)

    def test_bound_case_discovery_preserves_original_owners(self):
        bindings = {
            "BOARD_LIBRARY": {"DuelChecks.BoardLibraryChecks": ["deposit-access", "fresh-coast.inlet-1C"],
                              "DuelChecks.ShoreAgreement": ["shore.dispatch"],
                              "DuelChecks.CarryingChecks": ["carrying.W.throughput"]},
            "SIGHT_SHOT": {"DuelChecks.SightShot": ["SightShot"]},
            "SHELTER_REPORTS": {"DuelChecks.ShelterReports": ["ShelterReports"]},
            "SIGHTING_GAP": {"DuelChecks.SightingGapChecks": ["sight.dense-all", "sight.dense-mixed"]},
            "ROSTER_WIRE": {"DuelChecks.RosterWire": ["paid-field-production", "paired-live-128"]},
            "TIMELINE": {"DuelChecks.TimelineChecks": ["TimelineCursorChecks", "RetainedKnowledgeChecks"]},
            "COMBAT_ARCHIVE": {"DuelChecks.CombatArchive": ["LiveFlightArchive", "CombatIssues", "VerifyCombatArchiveApproach"]},
            "PACKET_CHANGES": {"PacketChangeChecks.Run": ["DelayedBudget.Dense", "Combat"]},
            "ROSTER_COMBAT": {"DuelChecks.RosterCombat": ["FieldRelations.Dislodge", "RosterTruce.PendingShot"]},
            "ROSTER_LIFETIME": {"DuelChecks.EventLifetime": ["service-event-age", "interrupted-watch"]},
            "ROSTER_AI_ORDERS": {"DuelChecks.RosterAIOrders": ["ControllerReadiness", "BotFocus"]},
            "HARVEST_LANES": {"DuelChecks.HarvestLaneChecks": ["FrontierReceivingTraffic", "ReservationOrders"]},
            "COMBAT_WIRE": {"DuelChecks.CombatWire": ["repair-wire", "impact-wire", "transit-wire"]},
            "ENGAGEMENT": {"EngagementChecks.Run": ["PointCapacity", "PendingVolley", "PreparedEngagement"]},
            "SCALE_HARVEST": {"DuelChecks.IndustrialHarvest": ["mine-worker", "industrial-west-sluice", "industrial-east-sifter",
                                                             "industrial-standing-thimble", "industrial-lethal-arrival",
                                                             "industrial-east-standing-thimble", "industrial-east-lethal-arrival"]},
            "ROSTER_TOOLS": {"DuelChecks.RosterReplayTools": ["controller-replay"]},
            "HARVEST_SIGHT": {"DuelChecks.HarvestSightChecks": ["SurveySeatChecks", "GatherFog"]},
            "ROSTER_FINAL": {"DuelChecks.PairedFinal": ["loser-0", "loser-1"]},
            "ROSTER_AI": {"DuelChecks.RosterControllers": ["eight-ai", "mixed-eight"]},
            "ROSTER_TEAMS": {"DuelChecks.RosterTeams": ["SharedFormationLimits", "8-seats.sight-true.control-true"]},
            "ACTIVE_SEAT_READY": {"DuelChecks.ActiveSeatReadiness": ["mixed-third-unready", "retired-middle-slot"]},
            "ROSTER_FFA": {"DuelChecks.ThreePlayer": ["seat-2-victory"]},
            "ROSTER_COAST": {"DuelChecks.ExtendedRoster": ["eight-seat-coastal"]},
            "RULE_PREREQUISITES": {"DuelChecks.PrerequisiteChecks": ["StudyQuote", "AssemblyBay"]},
            "DUE_WORK": {"DuelChecks.DueWorkChecks": ["RecordedFieldOrders", "StaleMembership"]},
            "CARGO_PROJECTION": {"DuelChecks.CargoProjection": ["FixedSalvage.0", "SoloStandingSalvage"]},
            "DEPOT_STATE": {"DuelChecks.FieldProjectChecks": ["FieldProjectChecks.Seat0", "FieldProjectChecks.Seat1"],
                            "DuelChecks.CapacityLabs": ["CapacityLabs"]},
        }
        routes = [[f"case:public/{suite}/{owner}", suite, owner] for suite, groups in bindings.items() for owner in groups]
        catalogue = dict(managedRoutes=routes, originalManagedAdmissions={"ordinary": [row[0] for row in routes]},
                         managedProbeChildren={owner: leaves for groups in bindings.values() for owner, leaves in groups.items()},
                         reviewedGameplayDue={"compilerPartitions":[]})
        inventory = self.root / "Tools/checkout_inventory.json"
        inventory.parent.mkdir()
        inventory.write_text(json.dumps(catalogue))
        dll = self.root / "Checks.dll"

        def discover(suite, jobs):
            output = Namespace(stdout=json.dumps(jobs).encode())
            with patch.object(scenario, "PROJECT", self.root), patch.object(scenario.isolation, "command", return_value=output):
                return scenario.discover_jobs(dll, ["--suite-jobs", suite])

        def listing(suite):
            groups = bindings[suite]
            leaves = [(owner, name) for owner, group in groups.items() for name in group]
            return [dict(key=f"{suite}.{name}", suite=suite, owner=owner, resource="native",
                         ticket=f"{index:064X}", openings=False) for index, (owner, name) in enumerate(leaves)]

        for suite, groups in bindings.items():
            jobs = listing(suite)
            self.assertEqual(discover(suite, jobs[::-1]), jobs[::-1])
            owner = jobs[-1]["owner"] if len(groups) > 1 else "DuelChecks.Other"
            for damaged in (jobs[1:], jobs + jobs[:1], [dict(jobs[0], key=f"{suite}.other"), *jobs[1:]],
                            [dict(jobs[0], owner=owner), *jobs[1:]], [dict(jobs[0], owner=None), *jobs[1:]]):
                with self.assertRaises(ValueError):
                    discover(suite, damaged)
            row = dict(key=suite, args=["suite", suite])
            opts = Namespace(purpose="local")
            for registration in ({}, {suite: dict(entry(suite), localFamilies=False)}):
                with self.assertRaisesRegex(ValueError, "Missing compiled local family registration"):
                    scenario.suite_jobs([row], dll, registration, opts)

        _, suite, owner = routes.pop(0)
        inventory.write_text(json.dumps(catalogue))
        jobs = [job for job in listing(suite) if job["owner"] != owner]
        with self.assertRaisesRegex(ValueError, "invalid original owner"):
            discover(suite, jobs)

    def test_compiler_partitions_bind_direct_alias_and_whole_owner_executions(self):
        from checkout_checks import compiler_partition_suffix

        focus_root = "case:public/RIDGE_SCENARIOS/DuelChecks.RidgeFocus"
        landmark_root = "case:public/RIDGE_ROLES/DuelChecks.LandmarkChecks"
        site_root = "case:public/SITING/DuelChecks.SiteTrial"
        outpost_root = "case:public/OUTPOST/DuelChecks.OutpostChecks"
        field_a = compiler_partition_suffix(focus_root, "FieldDecisions/ScoutApproach/seat-0")
        field_b = compiler_partition_suffix(focus_root, "FieldDecisions/MobileService/seat-0")
        landmark_a = compiler_partition_suffix(landmark_root, "UnsafeFreightCheck")
        landmark_b = compiler_partition_suffix(landmark_root, "DestroyedLiftRestoreCheck")
        landmark_live_a = "DuelChecks.LandmarkChecks.Live.FreightProfiles"
        landmark_live_b = "DuelChecks.LandmarkChecks.Live.ConcurrentLiftRestoreCheck"
        outpost_a = compiler_partition_suffix(outpost_root, "defeat/seat-0")
        outpost_live = "DuelChecks.OutpostChecks.Live.BerthFallback"

        def make_catalogue():
            return {
                "managedRoutes": [
                    ["case:public/RIDGE_SCENARIOS/NetworkChecks.DeadPosition", "RIDGE_SCENARIOS", "NetworkChecks.DeadPosition", "Crossing/Tests/NetworkChecks.cs", "ordinary", None],
                    [focus_root, "RIDGE_SCENARIOS", "DuelChecks.RidgeFocus", "Crossing/Tests/RidgeChecks.cs", "ordinary", focus_root],
                    ["case:public/RIDGE_MANAGED/DuelChecks.RidgeFocus", "RIDGE_MANAGED", "DuelChecks.RidgeFocus", "Crossing/Tests/RidgeChecks.cs", "ordinary", focus_root],
                    ["case:public/RIDGE_MANAGED/DuelChecks.SiteTrial", "RIDGE_MANAGED", "DuelChecks.SiteTrial", "Crossing/Tests/RidgeSitingChecks.cs", "ordinary", site_root],
                    ["case:public/RIDGE_MANAGED/DuelChecks.ReachChecks", "RIDGE_MANAGED", "DuelChecks.ReachChecks", "Crossing/Tests/RidgeReachChecks.cs", "ordinary", None],
                    ["case:public/RIDGE_FOCUS/DuelChecks.RidgeFocus", "RIDGE_FOCUS", "DuelChecks.RidgeFocus", "Crossing/Tests/RidgeChecks.cs", "ordinary", focus_root],
                    ["case:public/RIDGE_FOCUS/DuelChecks.SiteTrial", "RIDGE_FOCUS", "DuelChecks.SiteTrial", "Crossing/Tests/RidgeSitingChecks.cs", "ordinary", site_root],
                    ["case:public/RIDGE_FOCUS/NetworkChecks.Run", "RIDGE_FOCUS", "NetworkChecks.Run", "Crossing/Tests/NetworkChecks.cs", "ordinary", None],
                    [site_root, "SITING", "DuelChecks.SiteTrial", "Crossing/Tests/RidgeSitingChecks.cs", "ordinary", site_root],
                    [landmark_root, "RIDGE_ROLES", "DuelChecks.LandmarkChecks", "Crossing/Tests/LandmarkChecks.cs", "ordinary", None],
                    ["case:public/RIDGE_ROLES/DuelChecks.FieldReports", "RIDGE_ROLES", "DuelChecks.FieldReports", "Crossing/Tests/FieldReports.cs", "ordinary", None],
                    ["case:public/RIDGE_ROLES/DuelChecks.BayTraffic", "RIDGE_ROLES", "DuelChecks.BayTraffic", "Crossing/Tests/BayTraffic.cs", "ordinary", None],
                    ["case:public/RIDGE_ROLES/DuelChecks.PowerCut", "RIDGE_ROLES", "DuelChecks.PowerCut", "Crossing/Tests/PowerCut.cs", "ordinary", None],
                    ["case:public/RIDGE_ROLES/DuelChecks.TacticalIntegration", "RIDGE_ROLES", "DuelChecks.TacticalIntegration", "Crossing/Tests/TacticalIntegration.cs", "ordinary", None],
                    ["case:public/RIDGE_ROLES/DuelChecks.ScoutOrders", "RIDGE_ROLES", "DuelChecks.ScoutOrders", "Crossing/Tests/ScoutOrders.cs", "ordinary", None],
                    ["case:public/RIDGE_ROLES/DuelChecks.IndustrialHarvest", "RIDGE_ROLES", "DuelChecks.IndustrialHarvest", "Crossing/Tests/IndustrialHarvest.cs", "ordinary", None],
                    ["case:public/RIDGE_ROLES/DuelChecks.Endings", "RIDGE_ROLES", "DuelChecks.Endings", "Crossing/Tests/Endings.cs", "ordinary", None],
                    ["case:public/ESTUARY/Checks.Estuary", "ESTUARY", "Checks.Estuary", "Crossing/Tests/Checks.cs", "ordinary", None],
                    [outpost_root, "OUTPOST", "DuelChecks.OutpostChecks", "Crossing/Tests/OutpostChecks.cs", "ordinary", None],
                ],
                "privateHostFamilies": {
                    "case:public/RIDGE_FOCUS/NetworkChecks.Run": {"sessions": {"PresetLimits": 1}},
                },
                "managedProbeChildren": {
                    "DuelChecks.RidgeFocus": ["DuelChecks.RuleCatalogue", field_a, field_b],
                    "DuelChecks.SiteTrial": ["DuelChecks.SiteTrial.CompactCrossing"],
                    "NetworkChecks.Run": ["NetworkChecks.Run.PresetLimits"],
                    "DuelChecks.LandmarkChecks": [landmark_a, landmark_b, landmark_live_a, landmark_live_b],
                    "DuelChecks.BayTraffic": ["DuelChecks.BayTraffic.Procession.0"],
                    "DuelChecks.PowerCut": ["DuelChecks.PowerCut.Clinic.0"],
                    "DuelChecks.TacticalIntegration": ["DuelChecks.TacticalCrew"],
                    "DuelChecks.ScoutOrders": ["DuelChecks.ScoutOrders.PrivateLanding"],
                    "DuelChecks.IndustrialHarvest": ["mine-worker"],
                    "DuelChecks.Endings": ["DuelChecks.Endings.LastWatch"],
                    "Checks.Estuary": ["DuelChecks.CoastChecks"],
                    "DuelChecks.OutpostChecks": [outpost_a, outpost_live],
                },
                "reviewedGameplayDue": {
                    "unbound": [
                        [focus_root, ["FieldDecisions/ScoutApproach/seat-0", "FieldDecisions/MobileService/seat-0"], []],
                        [landmark_root, ["UnsafeFreightCheck", "DestroyedLiftRestoreCheck"], []],
                        [outpost_root, ["defeat/seat-0"], []],
                    ],
                    "compilerPartitions": [
                        [focus_root, "FieldDecisions/ScoutApproach/seat-0", field_a, "DuelChecks.FieldDecisions"],
                        [focus_root, "FieldDecisions/MobileService/seat-0", field_b, "DuelChecks.FieldDecisions"],
                        [landmark_root, "UnsafeFreightCheck", landmark_a, "DuelChecks.LandmarkChecks"],
                        [landmark_root, "DestroyedLiftRestoreCheck", landmark_b, "DuelChecks.LandmarkChecks"],
                        [outpost_root, "defeat/seat-0", outpost_a, "DuelChecks.OutpostChecks"],
                    ],
                    "compilerPartitionLive": [
                        [landmark_root, "FreightProfiles", landmark_live_a, "DuelChecks.LandmarkChecks"],
                        [landmark_root, "ConcurrentLiftRestoreCheck", landmark_live_b, "DuelChecks.LandmarkChecks"],
                        [outpost_root, "BerthFallback", outpost_live, "DuelChecks.OutpostChecks"],
                    ],
                },
            }

        inventory = self.root / "Tools/checkout_inventory.json"
        inventory.parent.mkdir(exist_ok=True)
        dll = self.root / "Checks.dll"

        def write_catalogue(data):
            inventory.write_text(json.dumps(data))

        def discover(suite, jobs):
            output = Namespace(stdout=json.dumps(jobs).encode())
            with patch.object(scenario, "PROJECT", self.root), patch.object(scenario.isolation, "command", return_value=output):
                return scenario.discover_jobs(dll, ["--suite-jobs", suite])

        def make_jobs(suite, specs, *, resource="native"):
            rows = []
            for index, (name, owner, host_evidence) in enumerate(specs, 1):
                row = dict(key=f"{suite}.{name}", suite=suite, resource=resource,
                           ticket=f"{index:064X}", openings=False)
                if owner is not None:
                    row["owner"] = owner
                if host_evidence is not None:
                    row["hostEvidence"] = host_evidence
                rows.append(row)
            return rows

        write_catalogue(make_catalogue())
        scenarios_jobs = make_jobs("RIDGE_SCENARIOS", [
            ("NetworkChecks.DeadPosition", "NetworkChecks.DeadPosition", None),
            ("DuelChecks.RuleCatalogue", "DuelChecks.RidgeFocus", None),
            (field_a, "DuelChecks.FieldDecisions", None),
            (field_b, "DuelChecks.FieldDecisions", None),
        ])
        managed_jobs = make_jobs("RIDGE_MANAGED", [
            ("DuelChecks.RuleCatalogue", "DuelChecks.RidgeFocus", None),
            (field_a, "DuelChecks.FieldDecisions", None),
            (field_b, "DuelChecks.FieldDecisions", None),
            ("DuelChecks.SiteTrial.CompactCrossing", "DuelChecks.SiteTrial", None),
            ("DuelChecks.ReachChecks", "DuelChecks.ReachChecks", None),
        ])
        focus_jobs = make_jobs("RIDGE_FOCUS", [
            ("DuelChecks.RidgeFocus", "DuelChecks.RidgeFocus", False),
            ("DuelChecks.SiteTrial.CompactCrossing", "DuelChecks.SiteTrial", False),
            ("NetworkChecks.Run.PresetLimits", "NetworkChecks.Run", True),
        ])
        roles_jobs = make_jobs("RIDGE_ROLES", [
            (landmark_a, "DuelChecks.LandmarkChecks", None),
            (landmark_b, "DuelChecks.LandmarkChecks", None),
            (landmark_live_a, "DuelChecks.LandmarkChecks", None),
            (landmark_live_b, "DuelChecks.LandmarkChecks", None),
            ("DuelChecks.FieldReports", None, None),
            ("DuelChecks.BayTraffic.Procession.0", "DuelChecks.BayTraffic", None),
            ("DuelChecks.PowerCut.Clinic.0", "DuelChecks.PowerCut", None),
            ("DuelChecks.TacticalCrew", "DuelChecks.TacticalIntegration", None),
            ("DuelChecks.ScoutOrders.PrivateLanding", "DuelChecks.ScoutOrders", None),
            ("mine-worker", "DuelChecks.IndustrialHarvest", None),
            ("DuelChecks.Endings.LastWatch", "DuelChecks.Endings", None),
        ])
        estuary_jobs = make_jobs("ESTUARY", [("DuelChecks.CoastChecks", "Checks.Estuary", None)])
        outpost_jobs = make_jobs("OUTPOST", [
            (outpost_a, "DuelChecks.OutpostChecks", None),
            (outpost_live, "DuelChecks.OutpostChecks", None),
        ])

        for suite, jobs in (("RIDGE_SCENARIOS", scenarios_jobs), ("RIDGE_MANAGED", managed_jobs),
                            ("RIDGE_FOCUS", focus_jobs), ("RIDGE_ROLES", roles_jobs),
                            ("ESTUARY", estuary_jobs), ("OUTPOST", outpost_jobs)):
            with self.subTest(positive=suite):
                self.assertEqual(discover(suite, jobs[::-1]), jobs[::-1])

        # Direct, alias and whole-owner executions all reject missing, duplicate,
        # substituted leaves and wrong/missing/spoofed owners.
        for suite, jobs, target_idx, wrong_owner, sibling_idx, spoof_owner in (
            ("RIDGE_SCENARIOS", scenarios_jobs, 2, "DuelChecks.RidgeFocus", 1, "DuelChecks.FieldDecisions"),
            ("RIDGE_MANAGED", managed_jobs, 1, "DuelChecks.RidgeFocus", 0, "DuelChecks.FieldDecisions"),
            ("RIDGE_ROLES", roles_jobs, 0, "DuelChecks.Other", 4, "DuelChecks.LandmarkChecks"),
            ("RIDGE_ROLES", roles_jobs, 2, "DuelChecks.FreightProfiles", 4, "DuelChecks.LandmarkChecks"),
            ("OUTPOST", outpost_jobs, 1, "DuelChecks.BerthFallback", None, None),
        ):
            target = jobs[target_idx]
            rest = [row for idx, row in enumerate(jobs) if idx != target_idx]
            unregistered = target["key"].rsplit(".", 1)[0] + ".ffffffffffffffffffff"
            for bad in (
                rest,
                [*jobs, dict(target, ticket="F" * 64)],
                [*rest, dict(target, key=unregistered)],
                [*rest, dict(target, owner=wrong_owner)],
                [*rest, {k: v for k, v in target.items() if k != "owner"}],
            ):
                with self.subTest(suite=suite, target=target["key"], bad=bad[0]["key"]):
                    with self.assertRaises(ValueError):
                        discover(suite, bad)
            if sibling_idx is not None:
                spoofed = [dict(row, owner=spoof_owner) if idx == sibling_idx else row
                           for idx, row in enumerate(jobs)]
                with self.assertRaisesRegex(ValueError, "actual assertion owner differs"):
                    discover(suite, spoofed)

        # Unpartitioned RIDGE_FOCUS must not accept RidgeFocus compiler leaves.
        expanded_focus = make_jobs("RIDGE_FOCUS", [
            ("DuelChecks.RuleCatalogue", "DuelChecks.RidgeFocus", False),
            (field_a, "DuelChecks.FieldDecisions", False),
            (field_b, "DuelChecks.FieldDecisions", False),
            ("DuelChecks.SiteTrial.CompactCrossing", "DuelChecks.SiteTrial", False),
            ("NetworkChecks.Run.PresetLimits", "NetworkChecks.Run", True),
        ])
        with self.assertRaises(ValueError):
            discover("RIDGE_FOCUS", expanded_focus)

        # Inventory mutations: unregistered dotted IDs, lingering replaced parent,
        # missing registered leaf, extra child on whole-owner partition, unpaired live
        # sibling, alias-targeted partition, and unpartitioned provider protection.
        def check_bad_catalogue(suite, jobs, mutate, pattern):
            data = make_catalogue()
            mutate(data)
            write_catalogue(data)
            with self.assertRaisesRegex(ValueError, pattern):
                discover(suite, jobs)

        unreg_field = "DuelChecks.FieldDecisions.Original.ffffffffffffffffffff"
        unreg_live = "DuelChecks.LandmarkChecks.Live.OtherSibling"
        check_bad_catalogue("RIDGE_SCENARIOS", scenarios_jobs,
                            lambda d: d["managedProbeChildren"]["DuelChecks.RidgeFocus"].append(unreg_field),
                            "invalid probe expansion")
        check_bad_catalogue("RIDGE_MANAGED", managed_jobs,
                            lambda d: d["managedProbeChildren"]["DuelChecks.RidgeFocus"].append(unreg_field),
                            "invalid probe expansion")
        check_bad_catalogue("RIDGE_MANAGED", managed_jobs,
                            lambda d: d["managedProbeChildren"]["DuelChecks.RidgeFocus"].append("DuelChecks.FieldDecisions"),
                            "invalid probe expansion")
        check_bad_catalogue("RIDGE_MANAGED", managed_jobs,
                            lambda d: d["managedProbeChildren"]["DuelChecks.RidgeFocus"].remove(field_b),
                            "Missing exact compiler-owned child")
        check_bad_catalogue("RIDGE_ROLES", roles_jobs,
                            lambda d: d["managedProbeChildren"]["DuelChecks.LandmarkChecks"].append("DuelChecks.Extra"),
                            "invalid probe expansion")
        check_bad_catalogue("RIDGE_ROLES", roles_jobs,
                            lambda d: d["managedProbeChildren"]["DuelChecks.LandmarkChecks"].append(unreg_live),
                            "invalid probe expansion")
        check_bad_catalogue("RIDGE_ROLES", roles_jobs,
                            lambda d: d["managedProbeChildren"]["DuelChecks.LandmarkChecks"].remove(landmark_live_a),
                            "Missing exact compiler-owned child")
        check_bad_catalogue("ESTUARY", estuary_jobs,
                            lambda d: d["managedProbeChildren"]["Checks.Estuary"].append(field_a),
                            "invalid probe expansion")
        check_bad_catalogue("RIDGE_ROLES", roles_jobs,
                            lambda d: d["reviewedGameplayDue"]["compilerPartitionLive"].append(
                                ["case:public/RIDGE_ROLES/DuelChecks.FieldReports", "Extra",
                                 "DuelChecks.FieldReports.Live.Extra", "DuelChecks.FieldReports"]),
                            "Unpaired compiler partition live sibling")
        check_bad_catalogue("RIDGE_ROLES", roles_jobs,
                            lambda d: d["reviewedGameplayDue"]["compilerPartitions"][2].__setitem__(3, "DuelChecks.Other"),
                            "actual assertion owner differs")
        check_bad_catalogue("RIDGE_ROLES", roles_jobs,
                            lambda d: d["reviewedGameplayDue"]["compilerPartitions"][2].__setitem__(
                                2, "DuelChecks.LandmarkChecks.Original.short"),
                            "Invalid compiler partition registration")
        check_bad_catalogue("RIDGE_MANAGED", managed_jobs,
                            lambda d: d["reviewedGameplayDue"]["compilerPartitions"][0].__setitem__(
                                0, "case:public/RIDGE_MANAGED/DuelChecks.RidgeFocus"),
                            "canonical route")
        check_bad_catalogue("RIDGE_SCENARIOS", scenarios_jobs,
                            lambda d: d["reviewedGameplayDue"]["compilerPartitions"].append(
                                d["reviewedGameplayDue"]["compilerPartitions"][0]),
                            "Duplicate compiler partition registration")

        # Simultaneous job + catalogue forgery must fail against unchanged root+predicate:
        # substituted 20-hex suffix hash, wrong family, and unreviewed predicate.
        def swap_leaf(jobs, suite, old_name, new_name, new_owner=None):
            return [dict(row, key=f"{suite}.{new_name}",
                         **({} if new_owner is None else {"owner": new_owner}))
                    if row["key"] == f"{suite}.{old_name}" else row for row in jobs]

        forged_landmark = "DuelChecks.LandmarkChecks.Original." + "d" * 20
        def forge_landmark(d):
            d["reviewedGameplayDue"]["compilerPartitions"][2][2] = forged_landmark
            d["managedProbeChildren"]["DuelChecks.LandmarkChecks"][0] = forged_landmark
        check_bad_catalogue("RIDGE_ROLES", swap_leaf(roles_jobs, "RIDGE_ROLES", landmark_a, forged_landmark),
                            forge_landmark, "Invalid compiler partition registration")

        forged_field = "DuelChecks.FieldDecisions.Original." + "d" * 20
        def forge_field_hash(d):
            d["reviewedGameplayDue"]["compilerPartitions"][0][2] = forged_field
            d["managedProbeChildren"]["DuelChecks.RidgeFocus"][1] = forged_field
        for suite, jobs in (("RIDGE_SCENARIOS", scenarios_jobs), ("RIDGE_MANAGED", managed_jobs)):
            check_bad_catalogue(suite, swap_leaf(jobs, suite, field_a, forged_field),
                                forge_field_hash, "Invalid compiler partition registration")

        wrong_family_leaf = "DuelChecks.StandingInteractions.Original." + field_a.rsplit(".", 1)[1]
        def forge_wrong_family(d):
            d["reviewedGameplayDue"]["compilerPartitions"][0][2] = wrong_family_leaf
            d["reviewedGameplayDue"]["compilerPartitions"][0][3] = "DuelChecks.StandingInteractions"
            d["managedProbeChildren"]["DuelChecks.RidgeFocus"][1] = wrong_family_leaf
        for suite, jobs in (("RIDGE_SCENARIOS", scenarios_jobs), ("RIDGE_MANAGED", managed_jobs)):
            check_bad_catalogue(suite, swap_leaf(jobs, suite, field_a, wrong_family_leaf, "DuelChecks.StandingInteractions"),
                                forge_wrong_family, "actual assertion owner differs")

        unreviewed_pred = "FieldDecisions/ForgedArm/seat-0"
        unreviewed_leaf = compiler_partition_suffix(focus_root, unreviewed_pred)
        def forge_unreviewed_predicate(d):
            d["reviewedGameplayDue"]["compilerPartitions"][0][1] = unreviewed_pred
            d["reviewedGameplayDue"]["compilerPartitions"][0][2] = unreviewed_leaf
            d["managedProbeChildren"]["DuelChecks.RidgeFocus"][1] = unreviewed_leaf
        for suite, jobs in (("RIDGE_SCENARIOS", scenarios_jobs), ("RIDGE_MANAGED", managed_jobs)):
            check_bad_catalogue(suite, swap_leaf(jobs, suite, field_a, unreviewed_leaf),
                                forge_unreviewed_predicate, "Unreviewed compiler partition predicate")

    def test_opening_packet_preserves_case_evidence_and_exact_unfinished_prefix(self):
        suite = "SCALE_OPENING"
        row = dict(key=suite, args=["suite", suite], inputs={})
        names = {suite: entry(suite)}
        jobs = [dict(key=f"{suite}.OpeningDeliveries.{i}", suite=suite, resource="managed", openings=True,
                     ticket=f"{i:064X}", survey="68231W" if i < 11 else "615C", command=["--suite-jobs", suite])
                for i in range(1, 13)]
        launches = []
        mode = ""

        def command(argv, *, env, stdout, timeout, **kwargs):
            self.assertEqual(argv[2:6], ["--purpose", "official", "--suite-jobs", suite])
            self.assertEqual(timeout, 17)
            assigned = list(zip(argv[6::2], argv[7::2], strict=True))
            launches.append(assigned)
            root = Path(env["CROSSING_RECORD_DIR"])
            packet = len(assigned) > 1
            for i, (ticket, key) in enumerate(assigned):
                identity = f"{key} {ticket}".encode()
                if i == 1 and mode == "missing":
                    return Namespace(returncode=0)
                if packet:
                    stdout.write(b"STAGE started " + identity + b"\n")
                if i == 1 and mode == "duplicate":
                    stdout.write(b"STAGE started " + identity + b"\n")
                if i == 1 and mode == "interrupted":
                    latest = root / str(i) / "recent.json"
                    latest.parent.mkdir()
                    latest.write_text(json.dumps(dict(schema=1, Tick=81, Paused=False, Winner=-1, ActiveMask=3,
                                                       ConfigRevision=1, seats=[])))
                    stdout.write(b"STAGE verif")
                    raise subprocess.TimeoutExpired(argv, timeout)
                assert key.startswith(suite + ".")
                records = (root / str(i) if packet else root) / "simulator/completed"
                records.mkdir(parents=True)
                (records / "actual.rcm").write_bytes(key.encode())
                stdout.write(f"PASS {key}\nRECORDED {key} 1 verified, 0 staged\n".encode())
                if i == 1 and mode == "failure":
                    stdout.write(b"FAILED actual denied control\nSTAGE failed " + identity + b"\n")
                    return Namespace(returncode=1)
                stdout.write((f"OPENINGS verified {'A'*64}\nFAMILY {key} passed elapsed_us=12\n").encode())
                if i == 1 and mode == "substituted":
                    identity = identity.replace(suite.encode(), b"SCALE", 1)
                stdout.write(b"STAGE verified " + identity + b"\n")
            if mode == "extra":
                stdout.write(b"STAGE started " + identity + b"\n")
            return Namespace(returncode=0)

        observations = {}
        with patch.object(scenario.isolation, "slot", side_effect=lambda *a, **k: nullcontext({})), \
                patch.object(scenario.runner, "command", side_effect=command), patch("builtins.print") as printed:
            for mode in ("serial", "packet", "failure", "interrupted", "missing", "duplicate", "substituted", "extra"):
                with self.subTest(mode=mode):
                    printed.reset_mock()
                    launches.clear()
                    out = self.root / mode
                    out.mkdir()
                    opts = Namespace(purpose="official", timeout=17, wait=0, jobs=1 if mode == "serial" else 3)
                    item = (None, row, out, opts, names, {}, row["args"], jobs)
                    parts = out / suite / "parts"
                    run = scenario.run_families([(0, item)], lambda cases: scenario.direct_cases(cases, 1, official=True))
                    if mode in ("serial", "packet"):
                        (_, outcome), = run
                        scenario.verify_settled_case(out / suite, jobs, outcome.row)
                        observations[mode] = (outcome.row["assertions"], outcome.row["simulation"], outcome.row["log"])
                        self.assertEqual([len(call) for call in launches], [1] * 12 if mode == "serial" else [2, 2, 8])
                        self.assertEqual(len({key for call in launches for _, key in call}), len(jobs))
                    elif mode in ("failure", "interrupted"):
                        with self.assertRaisesRegex(RuntimeError if mode == "interrupted" else ValueError,
                                                    "stopped with status 124" if mode == "interrupted" else "unfinished"):
                            list(run)
                        self.assertEqual(len(launches), 1)
                        admitted = [key for _, key in launches[0]]
                        self.assertEqual({path.name for path in parts.iterdir()},
                                         set(admitted[:1 if mode == "interrupted" else 2]))
                        self.assertTrue((parts / admitted[0] / "output.log").is_file())
                        self.assertFalse((out / suite / "output.log").exists())
                        events = status_events(printed)
                        returned = [e for e in events if e["state"] == "returned"]
                        self.assertEqual([e["case"] for e in returned], admitted[:len(returned)])
                        if mode == "interrupted":
                            timeout, = [e for e in events if e["state"] == "timed-out"]
                            self.assertEqual((timeout["case"], timeout["status"], timeout["lastKnown"]["state"]["Tick"]),
                                             (admitted[1], 124, 81))
                            self.assertEqual(timeout["coverage"], dict(required=len(jobs), returned=1, reused=0))
                        else:
                            self.assertEqual(returned[-1]["firstFailure"], admitted[1])
                    else:
                        with self.assertRaisesRegex(ValueError, "[Oo]pening packet"):
                            list(run)
                        self.assertEqual(list(parts.iterdir()), [])
        self.assertEqual(observations["serial"], observations["packet"])

    @staticmethod
    def opening_spec():
        boards = ("68231W", "68231C", "615W", "615C")
        # Two distinct homelands give two directed assignments. Keep the
        # original one-draw fixture below as an impossible survey control.
        spec = [("68231W", f"delivery.68231W.request-{draw}.slot-{slot}")
                for draw in range(2) for slot in range(1, 6)]
        for board in boards:
            spec.append((board, f"opportunity.{board}.header"))
            spec.extend((board, f"opportunity.{board}.request-{draw}.{kind}")
                        for draw in range(2) for kind in ("walk", "journey"))
        return boards, spec

    def test_sharded_opening_witness_matches_each_case_and_the_paired_alias(self):
        names = {key: entry(key) for key in ("SCALE_OPENING", "SCALE")}
        control = "A" * 64
        modes = ("standalone", "paired", "paired-reverse", "failed-owner", "changed-control",
                 "missing-marker", "borrowed-marker", "no-opening-history",
                 "lost-one-paired", "lost-one-standalone", "lost-one-independent", "independent")

        def run(dll, args, native, *other, env, stdout, fragment, **kwargs):
            key = fragment["key"]
            name = key.split(".", 1)[1]
            second = name.endswith(".request-0.slot-2")
            header = name.endswith(".header")
            if not fragment["openings"]:
                stdout.write(f"PASS {name}\n".encode())
            elif mode == "paired-reverse":
                stdout.write(b"PASS localized diagnostic\nPASS unrelated detail\n")
            if mode == "failed-owner" and second:
                stdout.write(b"FAILED original opening case\n")
                return 3
            if fragment["openings"]:
                board = fragment["survey"]
                authority = f'survey={"A" * 16} scale={"B" * 64} capacity=capacity/1/128/64/128/64 rules=1A87CBB6'
                if header:
                    stdout.write(f"OPENING SURVEY board={board} draws=2 {authority}\n".encode())
                else:
                    predicate = name.removeprefix("OpeningDeliveries.")
                    draw = predicate.split(".")[2].removeprefix("request-")
                    identity = "case:r55/" + predicate.replace(".", "/")
                    stdout.write((f"OPENING CASE {identity} requested={draw} assigned=0 homes=0,30 "
                                  f'{authority} source={"E" * 64} cursor=0/0\n').encode())
            if not header and (not fragment["openings"] or mode != "no-opening-history"
                               and not (mode.startswith("lost-one") and second)):
                path = Path(env["CROSSING_RECORD_DIR"]) / "simulator/completed"
                path.mkdir(parents=True)
                (path / "actual.rcm").write_bytes(key.encode())
                stdout.write(f"RECORDED {name} 1 verified, 0 staged\n".encode())
            if fragment["openings"]:
                if mode != "missing-marker" or not second:
                    identity = "B" * 64 if mode == "changed-control" and second else control
                    stdout.write(f"OPENINGS verified {identity}\n".encode())
                if not header:
                    branch = "delivery" if ".delivery." in name else name.rsplit(".", 1)[1]
                    span = dict(LiveUs=6, LiveTicks=2, HeldSteps=0, ActorRows=6, AcceptedOrders=2, RejectedOrders=1)
                    marker = dict(Schema=1, CaseId=key, Name=branch, **span)
                    stdout.write(self.timing_marker(key, SpanCount=1, **span).encode())
                    stdout.write(("SCENARIO_SPAN " + json.dumps(marker) + "\n").encode())
            elif mode == "borrowed-marker":
                stdout.write(f"OPENINGS verified {control}\n".encode())
            elif not mode.endswith("standalone"):
                stdout.write(f"OPENINGS shared {control}\n".encode())
            stdout.write(f"FAMILY {key} passed elapsed_us=12\nSTAGE verified {key} {fragment['ticket']}\n".encode())
            return 0

        def schedule(items, width):
            def workers(queue):
                for index, case in reversed(queue) if mode == "paired-reverse" else queue:
                    yield index, scenario.submit(case)
            return scenario.run_families(list(enumerate(item for _, item in items)), workers)

        with patch.object(scenario, "invoke", run), patch("builtins.print"):
            for mode in modes:
                with self.subTest(mode=mode):
                    out = self.root / mode
                    out.mkdir()
                    paired = not mode.endswith(("standalone", "independent", "borrowed-marker"))
                    selectors = ("SCALE", "SCALE_OPENING") if paired else (
                        ("SCALE_OPENING",) if mode.endswith("independent") else ("SCALE",))
                    opts = Namespace(purpose="official", timeout=1, wait=0, jobs=1)
                    rows, families, items = [], {}, []
                    for suite in selectors:
                        row = dict(key=suite, args=["suite", suite], inputs={})
                        cases = [(None, "ScaleOpenings")] if suite == "SCALE" else []
                        if suite == "SCALE_OPENING" or not paired:
                            cases.extend((board, "OpeningDeliveries." + name) for board, name in self.opening_spec()[1])
                        jobs = [dict(key=f"{suite}.{key}", suite=suite, openings=board is not None,
                                     resource="managed", survey=board, ticket=f"{index:064X}",
                                     command=["--suite-jobs", suite], timing=board is not None and not key.endswith(".header"))
                                for index, (board, key) in enumerate(cases, 1)]
                        families[suite] = jobs
                        rows.append(row)
                        items.append((None, row, out, opts, names, {}, row["args"], jobs))
                    receipt = out / "receipt.json"
                    state = dict(jobs=1, purpose="official", complete=False, workload=scenario.workload(rows), families=families)
                    if paired:
                        state["openingPair"] = ["SCALE_OPENING", "SCALE"]

                    def execute():
                        return scenario.execute(items, rows, state, receipt, None, time.monotonic(),
                                                native_cases=set(), schedule=schedule)

                    if mode.startswith("lost-one") or mode in (
                            "changed-control", "missing-marker", "borrowed-marker", "no-opening-history"):
                        with self.assertRaisesRegex(ValueError, "[Oo]pening"):
                            execute()
                        continue
                    results = execute()
                    for row in results:
                        scenario.verify_settled_case(out / row["key"], families[row["key"]], row)
                    if mode == "failed-owner":
                        self.assertEqual([row["status"] for row in results], [1, 3])
                        self.assertNotIn("openings", results[0])
                    else:
                        self.assertEqual([row["status"] for row in results], [0] * len(rows))
                        self.assertEqual(len(state["openingCoverage"]["freshTimings"]), 26)
                        if paired:
                            self.assertEqual(results[0]["openings"]["controls"], control)

    def test_opening_ownership_and_controls(self):
        # Checks and the batch launcher own this contract. Keep these cheap
        # controls beside the receipt verifier if either probe is renamed or
        # split. A selector, matching seed or successful process is insufficient.
        def outcome(key, suite, role, identity, *, probe=None):
            folder = self.root / key
            records = folder / "records/simulator/completed"
            records.mkdir(parents=True, exist_ok=True)
            (records / "test.rcm").write_bytes(b"history")
            log = folder / "output.log"
            name = probe or ("ScaleOpenings" if suite == "SCALE" else suite)
            trace = f"RECORDED {name} 1 verified, 0 staged"
            log.write_text(f"PASS test\n{trace}\nOPENINGS {role} {identity}\n")
            return dict(key=key, native=False, args=["suite", suite], inputs={}, status=0,
                        recorded=[trace], pass_lines=1, log=scenario.digest(log),
                        simulation=scenario.simulation(folder, False, [trace]))

        control = "A"*64
        opening = outcome("deliveries", "SCALE_OPENING", "verified", control)
        remainder = outcome("all", "SCALE", "shared", control)
        rows = [{k: row[k] for k in ("key", "args", "inputs")} for row in (remainder, opening)]
        pair = scenario.opening_pair(rows)
        self.assertEqual(pair, ("deliveries", "all"))
        self.assertIsNone(scenario.opening_pair(rows[:1]))
        self.assertIsNone(scenario.opening_pair([rows[0], dict(rows[1], args=["suite", "RIDGE_MANAGED"])]))
        for extra in (dict(rows[0], key="repeat"), dict(rows[0], args=["suite", "SCALE", "extra"])):
            with self.assertRaisesRegex(ValueError, "suite command"):
                scenario.opening_pair([*rows, extra])

        receipt = self.root / "receipt.json"
        def collect(*responses):
            state = dict(jobs=2, complete=False, openingPair=list(pair), workload=scenario.workload(rows))
            returns = [(i, completion(dict(r, output=str(self.root / r["key"] / "output.log")))) for i, r in responses]
            with patch.object(scenario.submissions, "completed", return_value=returns), patch("builtins.print"):
                return scenario.execute([], rows, state, receipt, None, time.monotonic(), native_cases=set())
        for reverse in (True, False):
            cases = [(0, dict(remainder)), (1, dict(opening))]
            result = collect(*(cases[::-1] if reverse else cases))
            self.assertEqual(result[0]["openings"], dict(owner=opening["key"], log=opening["log"], controls=control))
            self.assertEqual([r["status"] for r in result], [0, 0])
        failed = collect((0, dict(remainder)), (1, dict(opening, status=1, error="patrol failed")))
        self.assertEqual([r["status"] for r in failed], [1, 1])
        self.assertEqual(runner.read(receipt)["firstFailure"], "all")
        with self.assertRaisesRegex(ValueError, "Incomplete"):
            collect((0, dict(remainder)))
        self.assertEqual(runner.read(receipt)["results"], [])
        self.assertTrue((self.root / "all/output.log").is_file())

        witness_folder = self.root / "witness"
        witness_folder.mkdir()
        witness_log = witness_folder / "output.log"
        witness_log.write_text("PASS independent witness\n")
        witness = dict(key="witness", args=["suite", "M"], inputs={}, status=0, native=False,
                       pass_lines=1, recorded=[], log=scenario.digest(witness_log),
                       simulation=scenario.simulation(witness_folder, False, []))
        joined_rows = [*rows, {k: witness[k] for k in ("key", "args", "inputs")}]
        for index, first, expected in ((0, remainder, ["witness"]),
                                       (1, opening, ["deliveries", "witness"])):
            state = dict(jobs=2, complete=False, openingPair=list(pair), workload=scenario.workload(joined_rows))
            accepted = []

            def schedule(items, width):
                for position, row in ((index, first), (2, witness)):
                    yield position, completion(dict(row, output=str(self.root / row["key"] / "output.log")))
                raise ChildProcessError("missing paired worker")

            def capture(rows, families):
                accepted.append([row["key"] for row in rows])

            with patch("builtins.print"), self.assertRaisesRegex(ChildProcessError, "missing paired worker"):
                scenario.execute([None] * len(joined_rows), joined_rows, state, receipt, None, time.monotonic(),
                                 native_cases=set(), schedule=schedule, accepted=capture)
            self.assertEqual(accepted[-1], expected)
            self.assertEqual([row["key"] for row in runner.read(receipt)["results"]], expected)

        with self.assertRaisesRegex(ValueError, "substituted"):
            collect((0, dict(remainder, openings={"owner": "unverified"})), (1, dict(opening)))
        with self.assertRaisesRegex(ValueError, "Changed simulated histories for deliveries"):
            collect((0, dict(remainder)), (1, dict(opening, simulation={})))
        wrong = outcome("deliveries", "SCALE_OPENING", "verified", "B"*64)
        with self.assertRaisesRegex(ValueError, "controls differ"):
            collect((0, dict(remainder)), (1, wrong))
        duplicate = outcome("all", "SCALE", "shared", control, probe="OpeningDeliveries")
        with self.assertRaisesRegex(ValueError, "invalid shared"):
            collect((0, duplicate), (1, wrong))

        # Stage consumes a sealed batch across workspace paths. Exact binary,
        # harness, settings, raw success and retained histories travel together.
        owner = outcome("deliveries", "SCALE_OPENING", "verified", control)
        dll = scenario.PROJECT / "Tests/bin/Release/Checks.dll"
        target = str(dll.relative_to(scenario.PROJECT))
        source = dict(profile=dict(TargetPath=f"/other/{target}", Configuration="Release"), files={"Tests/a.cs":"hash"})
        outputs = {target: "dll"}
        previous = dict(source=source, outputs=outputs, harness="tools", catalogue="catalogue")
        current = dict(source, profile=dict(source["profile"], TargetPath=str(dll)))
        build = self.root / "build.json"
        runner.save(build, previous)
        def seal(*cases, **changes):
            failures = [r["key"] for r in cases if r["status"]]
            data = dict(schema=scenario.BATCH_SCHEMA, source=scenario.fingerprint(source), assembly="dll", target=target,
                        purpose="official", releaseSource="c"*64,
                        build=scenario.digest(build), requested=len(cases), failures=len(failures),
                        results=list(cases), workload=scenario.workload(cases), complete=True)
            if failures:
                data["firstFailure"] = failures[0]
            runner.save(receipt, {**data, **changes})
            (self.root / "receipt.sha256").write_text(scenario.digest(receipt))
        remainder = outcome("all", "SCALE", "shared", control)
        paired = collect((1, dict(owner)), (0, dict(remainder)))
        # Row order belongs to the request. Dependency order belongs to the
        # producer and must remain owner first, even if the owner finishes last.
        for cases in (paired, paired[::-1], failed):
            seal(*cases, openingPair=list(pair))
            self.assertEqual(scenario.reference(receipt, target)[1], cases)
        self.names.update({key: entry(key) for key in ("SCALE", "SCALE_OPENING")})
        self.assertEqual(scenario.opening_pair(self.plan(retry=receipt)), pair)
        single = self.plan(retry=receipt, first=True)
        self.assertEqual(single, [dict(key="all", args=["suite", "SCALE"])])
        self.assertIsNone(scenario.opening_pair(single))
        for change in ({}, dict(openingPair=None), dict(openingPair=[]), dict(openingPair=list(reversed(pair)))):
            seal(*paired, **change)
            with self.assertRaisesRegex(ValueError, "opening pair"):
                scenario.reference(receipt, target)
        seal(*paired, openingPair=list(pair), workload=scenario.workload(paired[::-1]))
        with self.assertRaisesRegex(ValueError, "workload"):
            scenario.reference(receipt, target)
        seal(*failed, openingPair=list(pair), firstFailure=owner["key"])
        with self.assertRaisesRegex(ValueError, "failure order"):
            scenario.reference(receipt, target)
        seal(remainder, owner, openingPair=list(pair))
        with self.assertRaisesRegex(ValueError, "opening dependency"):
            scenario.reference(receipt, target)
        seal(paired[0])
        with self.assertRaisesRegex(ValueError, "opening dependency"):
            scenario.reference(receipt, target)
        seal(remainder)
        with self.assertRaisesRegex(ValueError, "standalone"):
            scenario.reference(receipt, target)
        # A standalone SCALE must have actually run both probes without a
        # shared marker. Retain the real recording count check for each row.
        solo = outcome("solo", "SCALE", "shared", control)
        folder = self.root / "solo"
        (folder / "records/simulator/completed/delivery.rcm").write_bytes(b"delivery")
        solo["recorded"].append("RECORDED OpeningDeliveries 1 verified, 0 staged")
        log = folder / "output.log"
        log.write_text("PASS test\n" + "\n".join(solo["recorded"]) + "\n")
        solo.update(log=scenario.digest(log), simulation=scenario.simulation(folder, False, solo["recorded"]))
        seal(solo)
        self.assertEqual(scenario.reference(receipt, target)[1], [solo])
        seal(solo, openingPair=list(pair))
        with self.assertRaisesRegex(ValueError, "opening pair"):
            scenario.reference(receipt, target)
        suite = "SCALE_OPENING"
        boards, spec = self.opening_spec()
        def ticket(board, name, ordinal):
            return dict(key=f"{suite}.OpeningDeliveries.{name}", suite=suite, openings=True,
                        resource="managed", survey=board, ticket=f"{ordinal:064X}", command=["--suite-jobs", suite])

        due = [ticket(board, name, ordinal) for ordinal, (board, name) in enumerate(spec, 1)]
        self.assertEqual(len(due), 30)
        authority = f'survey={"A" * 16} scale={"B" * 64} capacity=capacity/1/128/64/128/64 rules=1A87CBB6'

        def assembled(jobs, missing=None, additional_draw_board=None, base_draws=2, *, with_timing=False):
            # Reseal internally consistent receipt evidence. Losing a case,
            # or both its declaration and history, must still refuse reuse.
            partition = Path(tempfile.mkdtemp(prefix="partitioned-", dir=self.root))
            parts = partition / "parts"
            parts.mkdir()
            row = dict(key=partition.name, args=["suite", suite], inputs={})
            completed = {}
            for job in jobs:
                folder = parts / job["key"]
                log = folder / "output.log"
                history = folder / "records/simulator/completed/history.rcm"
                history.parent.mkdir(parents=True)
                key, case_ticket, board = job["key"], job["ticket"], job["survey"]
                name = key.removeprefix(suite + ".")
                payload = f"OPENINGS verified {control}\n"
                if name.endswith(".header"):
                    draws = 6 if board == additional_draw_board else base_draws
                    payload += f"OPENING SURVEY board={board} draws={draws} {authority}\n"
                else:
                    case = name.removeprefix("OpeningDeliveries.")
                    identity = "case:r55/" + case.replace(".", "/")
                    draw = case.split(".")[2].removeprefix("request-")
                    payload += (f"OPENING CASE {identity} requested={draw} assigned=0 homes=0,30 "
                                f'{authority} source={"E" * 64} cursor=0/0\n')
                    if key != missing:
                        history.write_bytes(identity.encode())
                        payload += f"RECORDED {name} 1 verified, 0 staged\n"
                if with_timing and key.endswith(".68231W.request-0.walk"):
                    span = dict(LiveUs=100_000, LiveTicks=24, HeldSteps=0, ActorRows=480,
                                AcceptedOrders=2, RejectedOrders=0)
                    timing = dict(Schema=2, CaseId=key, Passed=True, Complete=True, Reason=None,
                                  SpanCount=1, SetupTicks=0, WallUs=100_000, SetupUs=0, VerifyUs=0, **span)
                    payload += "SCENARIO_TIMING " + json.dumps(timing) + "\n"
                    payload += "SCENARIO_SPAN " + json.dumps(dict(Schema=1, CaseId=key, Name="walk", **span)) + "\n"
                log.write_text(payload + f"FAMILY {key} passed elapsed_us=12\nSTAGE verified {key} {case_ticket}\n")
                evidence, _, _ = scenario.case_log(log)
                completed[case_ticket] = dict(row, **evidence, native=False, status=0,
                                              output=str(log), ticket=case_ticket, started=0, ended=1, timing={},
                                              simulation=scenario.simulation(folder, False, evidence["recorded"]))
            item = (None, row, self.root, None, {suite: entry(suite)}, {}, row["args"])
            return scenario.joined_family(item, jobs, completed).row

        with patch.object(scenario, "harness", return_value="tools"), \
                patch.object(scenario, "inputs", return_value=current), \
                patch.object(scenario, "stage_outputs", return_value=outputs) as compiler, \
                patch.object(scenario, "stage_opening_jobs", return_value=due) as compiler_jobs, \
                patch.object(scenario, "siblings", return_value=outputs), \
                patch.object(scenario.projections, "check", return_value=("catalogue", None)), patch("builtins.print"):
            for override in (dict(purpose="local"), dict(releaseSource=None)):
                seal(owner, **override)
                with self.assertRaisesRegex(ValueError, "official opening"):
                    scenario.stage_openings(receipt, dll, current)
            compiler.assert_not_called()
            seal(*paired, openingPair=list(pair))
            with self.assertRaisesRegex(ValueError, "missing the compiled Stage case partition"):
                scenario.stage_openings(receipt, dll, current)
            complete = assembled(due, with_timing=True)
            row = {field: complete[field] for field in ("key", "args", "inputs")}
            status = dict(purpose="official", jobs=1, families={row["key"]: due}, workload=scenario.workload([row]))

            def return_current(items, width):
                self.assertEqual(list(items), [(row["key"], None)])
                self.assertEqual(width, 1)
                yield 0, scenario.CaseCompletion(0, False, complete)

            scenario.execute([None], [row], status, self.root / "current-opening.json", None,
                             time.monotonic(), native_cases=set(), schedule=return_current)
            self.assertEqual(status["openingCoverage"]["freshTimings"], {
                "case:r55/opportunity/68231W/request-0/walk": dict(setupTicks=0, liveTicks=24, liveUs=100_000)})
            # Retaining the same completed ticket is legitimate; it earns no fresh speed credit.
            reused = next(ticket for job, ticket in zip(due, complete["tickets"], strict=True)
                          if job["key"].endswith(".68231W.request-0.walk"))
            reused["reused"] = "prior"
            try:
                scenario.execute([None], [row], status, self.root / "resumed-opening.json", None,
                                 time.monotonic(), native_cases=set(), schedule=return_current)
                self.assertNotIn("freshTimings", status["openingCoverage"])
            finally:
                del reused["reused"]
            with self.assertRaisesRegex(ValueError, "Missing or invalid verified opening evidence"):
                scenario.opening_witness(dict(complete, pass_lines=complete["pass_lines"] + 1),
                                         self.root, "verified", due)
            seal(complete, families={complete["key"]: due})
            self.assertEqual(scenario.stage_openings(receipt, dll, current), (control, outputs))
            import checkout_checks as checkout
            catalogue = checkout.record(scenario.PROJECT / "Tools/checkout_inventory.json")
            selected = checkout.opening_inventory(catalogue, scenario.OPENING_SUITES | {"STANDARD"})
            self.assertEqual(scenario.reference(receipt, target, opening_coverage=selected)[1], [complete])
            self.assertEqual(selected["executedPartition"]["controlIdentity"], control)
            self.assertNotIn("freshTimings", selected)
            self.assertEqual(len(selected["membership"]["instances"]), len(due) + 8)
            self.assertFalse(selected["allDueResolved"])
            bad = checkout.opening_inventory(catalogue, scenario.OPENING_SUITES | {"STANDARD"})
            seal(complete, families={complete["key"]: due}, purpose="local")
            with self.assertRaisesRegex(ValueError, "Expected official opening membership evidence"):
                scenario.reference(receipt, target, opening_coverage=bad)
            self.assertIsNone(bad["executedPartition"])
            seal(complete, families={complete["key"]: due})
            with self.assertRaisesRegex(ValueError, "does not match"):
                scenario.stage_openings(receipt, dll, dict(current, files={"Tests/a.cs":"edited"}))
            compiler.return_value = {target:"other"}
            with self.assertRaisesRegex(ValueError, "does not match"):
                scenario.stage_openings(receipt, dll, current)
            compiler.return_value = outputs
            for bad in (dict(owner, status=1), dict(owner, args=["suite", "RIDGE_MANAGED"])):
                seal(bad)
                with self.assertRaisesRegex(ValueError, "one successful"):
                    scenario.stage_openings(receipt, dll, current)
            for changed in (due[1:], [*due, due[-1]], [*due, dict(due[-1], key="foreign")],
                            [*due[:-1], dict(due[-1], ticket="F"*64)]):
                seal(complete, families={complete["key"]: changed})
                with self.assertRaisesRegex(ValueError, "current compiled Stage case partition"):
                    scenario.stage_openings(receipt, dll, current)
            extra = ticket("615C", "opportunity.615C.request-2.walk", len(due) + 1)
            for changed in (due[1:], [*due, extra]):
                compiler_jobs.return_value = changed
                incomplete = assembled(changed)
                seal(incomplete, families={incomplete["key"]: changed})
                with self.assertRaisesRegex(ValueError, "realized opening cases"):
                    scenario.stage_openings(receipt, dll, current)
            single = [job for job in due if ".request-1." not in job["key"]]
            self.assertEqual(len(single), 17)
            compiler_jobs.return_value = single
            invalid = assembled(single, base_draws=1)
            seal(invalid, families={invalid["key"]: single})
            with self.assertRaisesRegex(ValueError, "Invalid opening draw count"):
                scenario.stage_openings(receipt, dll, current)
            compiler_jobs.return_value = due
            incomplete = assembled(due, additional_draw_board="615C")
            seal(incomplete, families={incomplete["key"]: due})
            with self.assertRaisesRegex(ValueError, "realized opening cases"):
                scenario.stage_openings(receipt, dll, current)
            incomplete = assembled(due, missing=due[0]["key"])
            seal(incomplete, families={incomplete["key"]: due})
            with self.assertRaisesRegex(ValueError, "Missing or changed opening replay"):
                scenario.stage_openings(receipt, dll, current)

            complete = assembled(due)
            seal(complete, families={complete["key"]: due})
            history = self.root / complete["key"] / "parts" / due[0]["key"] / "records/simulator/completed/history.rcm"
            history.write_text("changed")
            with self.assertRaisesRegex(ValueError, "Changed simulated"):
                scenario.stage_openings(receipt, dll, current)

    def test_case_evidence_refuses_linked_histories_logs_and_ancestors(self):
        case = self.root / "case"
        managed = case / "records/simulator/completed/history.rcm"
        drill = case / "records/drill/completed/history.drill"
        log = case / "output.log"
        for file in (managed, drill):
            file.parent.mkdir(parents=True)
            file.write_bytes(b"same valid case bytes")
        recorded = ["RECORDED mixed case 2 verified, 0 staged"]
        log.write_text("PASS mixed case\n" + recorded[0] + "\n")
        evidence, _, _ = scenario.case_log(log)
        # In a native suite, drill evidence contributes to the retention count
        # even though it is omitted from the deterministic comparison digest.
        row = dict(evidence, args=["suite", "N"], status=0, native=True,
                   simulation=scenario.simulation(case, True, recorded))
        scenario.verify_case_evidence(case, row)

        foreign = self.root / "other-case"
        foreign.mkdir()
        for original in (case, managed.parent, managed.parent.parent, drill.parent, case / "records",
                         managed, drill, log):
            with self.subTest(path=original.relative_to(self.root)):
                saved = foreign / original.name
                original.rename(saved)
                is_directory = saved.is_dir()
                for hardlink in (False,) if is_directory else (False, True):
                    if hardlink:
                        os.link(saved, original)
                    else:
                        original.symlink_to(saved, target_is_directory=is_directory)
                    try:
                        with self.assertRaisesRegex(ValueError, "linked"):
                            scenario.verify_case_evidence(case, row)
                    finally:
                        original.unlink()
                saved.rename(original)
                scenario.verify_case_evidence(case, row)

        grouped = self.root / "grouped"
        parts = grouped / "parts"
        parts.mkdir(parents=True)
        (parts / "member").symlink_to(case, target_is_directory=True)
        with self.assertRaisesRegex(ValueError, "linked"):
            scenario.simulation(grouped, True, recorded)

    def test_stage_proof_requires_its_own_recording_inode(self):
        case = self.root / "stage"
        log = case / "output.log"
        history = case / "records/simulator/completed/history.rcm"
        history.parent.mkdir(parents=True)
        history.write_bytes(b"distinct owned history")
        name = "OpeningDeliveries.opportunity.615C.request-0.walk"
        job = dict(key="SCALE_OPENING." + name, suite="SCALE_OPENING", survey="615C")
        recorded = [f"RECORDED {name} 1 verified, 0 staged"]
        control = "A" * 64
        witness = "\n".join(["OPENING CASE case:r55/opportunity/615C/request-0/walk requested=0 assigned=0",
                             *recorded, f"OPENINGS verified {control}"]) + "\n"
        outcome = f"FAMILY {job['key']} passed elapsed_us=12\n"
        for prose in ("", f"PASS {name}\n", "PASS edited detail\nPASS additional text\n"):
            log.write_text(witness + prose + outcome)
            assertions = []
            self.assertEqual(scenario.case_log(log, assertions=assertions)[0]["pass_lines"], 1)
            self.assertEqual(assertions, [scenario.fingerprint((job["key"], True))])
            self.assertEqual(scenario.opening_case_proof(log, job, recorded), control)
        for invalid in ("", outcome + outcome, outcome + "FAMILY\n", outcome.replace("passed", "failed"),
                        outcome.replace("elapsed_us=12", "elapsed_us=invalid"),
                        outcome.replace("request-0", "request-1")):
            with self.subTest(outcome=invalid):
                log.write_text(witness + f"PASS {name}\n" + invalid)
                with self.assertRaisesRegex(ValueError, "Missing or invalid opening evidence"):
                    scenario.opening_case_proof(log, job, recorded)
        log.write_text(witness + outcome)
        sibling = self.root / "other-case.rcm"
        history.rename(sibling)
        for hardlink in (True, False):
            with self.subTest(hardlink=hardlink):
                if hardlink:
                    os.link(sibling, history)
                else:
                    history.symlink_to(sibling)
                try:
                    with self.assertRaisesRegex(ValueError, "Missing or changed opening replay"):
                        scenario.opening_case_proof(log, job, recorded)
                finally:
                    history.unlink()
        sibling.rename(history)
        self.assertEqual(scenario.opening_case_proof(log, job, recorded), control)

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

    def test_case_lease_independent_of_receipt_ancestry(self):
        # A root checkout build must not monopolize unrelated frozen cases.
        # The record directory and logs still belong to this invocation.
        held = []
        def observe(dll, args, native, timeout, wait, *, project, env, stdout, **kwargs):
            self.assertTrue(project.is_dir())
            self.assertEqual(project.stat().st_mode & 0o077, 0)
            self.assertEqual(Path(env["HOME"]), project)
            self.assertEqual(Path(env["CROSSING_RECORD_DIR"]), self.root / "records")
            identity = scenario.isolation._project(project)
            output = scenario.isolation._project(self.root)
            self.assertFalse(scenario.isolation._overlap(identity, output))
            self.assertTrue(scenario.isolation._overlap(output, scenario.isolation._project(self.root / "nested")))
            held.append(project)
            stdout.write(b"PASS isolated work\n")
            return 0
        (self.root / "nested").mkdir()
        with patch.object(scenario, "invoke", side_effect=observe):
            result = scenario.run_case(None, self.plan("M")[0], self.root,
                                       Namespace(timeout=1, wait=0), self.names)
        self.assertEqual(result.status, 0, result)
        self.assertFalse(held[0].exists())
        self.assertTrue((self.root / "output.log").is_file())

    def test_timeout_and_empty_check(self):
        with self.assertRaises(subprocess.TimeoutExpired):
            runner.command([sys.executable, "-c", "import time;time.sleep(10)"], timeout=.1)
        with patch.object(scenario, "invoke", return_value=0):
            result = scenario.run_case(None, self.plan("M")[0], self.root,
                                       Namespace(timeout=1, wait=0), self.names)
        self.assertIn("no passing assertions", result.row["error"])
        self.assertNotEqual(result.status, 0)

    def test_first_real_assertion_survives_a_timeout_while_saving_failure_evidence(self):
        row = self.plan("M")[0]
        key = "M.DuelChecks.TacticalCrew"
        ticket = "A" * 64
        job = dict(key=key, ticket=ticket, command=["--suite-jobs", "M"])
        issue = dict(schema=2, suite="M", family="DuelChecks.TacticalCrew", failingTick=51150,
                     reason="InvalidOperationException", assertion="Rival return across reopened deck", message=None)
        path = self.root / "output.log"
        for change in ({}, {"suite": "N"}, {"family": "Other"}, {"schema": True}, {"schema": 1},
                       {"message": "/private/data"}, {"assertion": "private\\payload"}, {"assertion": " "},
                       {"failingTick": True}, {"failingTick": -1}, {"failingTick": 1 << 31},
                       {"message": "a" * 241}, {"message": "bad\npayload"}, {"extra": "unknown"}):
            with self.subTest(change=change):
                path.write_text(scenario.PRIMARY_FAILURE + json.dumps(dict(issue, **change)) + "\n"
                                + "FAILED later trace\n")
                with patch("builtins.print") as printed:
                    result = scenario.finish_case(row, self.root, row["args"], False, job, 124, 0, {}, wall_timeout=True)
                event = json.loads(printed.call_args.args[0].removeprefix("SCENARIO_STATUS "))
                self.assertEqual((result.status, event["status"], event["case"]), (124, 124, key))
                if change:
                    self.assertNotIn("primaryFailure", event)
                    self.assertEqual(result.row["error"], "Invalid primary failure diagnostic")
                else:
                    self.assertEqual(event["primaryFailure"], dict(reason="InvalidOperationException",
                                     assertion="Rival return across reopened deck", failingTick=51150, message=None))
                    self.assertEqual(result.row["error"], issue["assertion"])
        path.write_text(scenario.PRIMARY_FAILURE + json.dumps(issue) + "\n"
                        + f"FAMILY {key} passed elapsed_us=1\nSTAGE verified {key} {ticket}\n")
        rejected = scenario.finish_case(row, self.root, row["args"], False, job, 0, 0, {})
        self.assertNotEqual(rejected.status, 0)
        with self.assertRaisesRegex(ValueError, "Failure marker"):
            scenario.family_log(path, job, 0, scenario.digest(path))

    def test_failed_stage_case_reports_the_owned_assertion_and_progress(self):
        key = "M.DuelChecks.TacticalCrew"
        row = dict(self.plan("M")[0], key=key)
        job = dict(key=key, ticket="A" * 64, command=scenario.STAGE_DEFAULTS)
        issue = dict(schema=2, suite="M", family="DuelChecks.TacticalCrew", failingTick=51150,
                     reason="InvalidOperationException", assertion="Rival return across reopened deck", message=None)
        records = self.root / "records"
        records.mkdir()
        snapshot = dict(schema=1, Tick=51098, Paused=False, Winner=-1, ActiveMask=3, ConfigRevision=0, seats=[])
        (records / "recent.json").write_text(json.dumps(snapshot))
        (self.root / "output.log").write_text(scenario.PRIMARY_FAILURE + json.dumps(issue) + "\n")
        with patch("builtins.print") as printed:
            result = scenario.finish_case(row, self.root, row["args"], False, job, 1, 0, {})
        event, = status_events(printed)
        self.assertEqual((result.status, event["state"], event["case"], event["owner"]), (1, "failed", key, "M"))
        self.assertEqual((event["evidence"], event["recentEvidence"]), (f"{key}/output.log", f"{key}/records/recent.json"))
        self.assertEqual(event["primaryFailure"]["failingTick"], 51150)
        self.assertEqual(event["lastKnown"]["state"]["Tick"], 51098)

    def test_wall_timeout_reports_only_the_owned_last_known_state(self):
        fixture = dict(schema=1, Tick=31, Paused=False, Winner=-1, ActiveMask=3, ConfigRevision=2,
                       seats=[dict(seat=0, events=[dict(Serial=5, Tick=30, Phase="Launch", Outcome="Direct",
                                                        privatePosition=190)])], privateSource="/Users/synthetic/hidden")
        row = self.plan("M")[0]
        for mode in ("current", "absent", "malformed", "duplicate-key", "linked", "shared-inode",
                     "oversize", "nested", "wrong-version"):
            with self.subTest(mode=mode):
                folder = self.root / mode
                folder.mkdir()

                def launch(*args, env, **kwargs):
                    self.assertEqual(env["CROSSING_TEST_RECENT"], "1")
                    records = Path(env["CROSSING_RECORD_DIR"])
                    records.mkdir()
                    recent = records / "recent.json"
                    if mode == "current":
                        recent.write_text(json.dumps(fixture))
                    elif mode == "malformed":
                        recent.write_text('{"schema":1,"Tick":')
                    elif mode == "duplicate-key":
                        recent.write_text(json.dumps(fixture).replace('"Tick": 31', '"Tick": 9, "Tick": 31'))
                    elif mode == "linked":
                        recent.symlink_to(self.root / "current/records/recent.json")
                    elif mode == "shared-inode":
                        recent.hardlink_to(self.root / "current/records/recent.json")
                    elif mode == "oversize":
                        recent.write_text(json.dumps(fixture) + (" " * 65536))
                    elif mode == "nested":
                        old = records / "simulator/failed/recent.json"
                        old.parent.mkdir(parents=True)
                        old.write_text(json.dumps(fixture))
                    elif mode == "wrong-version":
                        recent.write_text(json.dumps(dict(fixture, schema=2)))
                    raise scenario.CaseWallTimeout("test", 1)

                with patch.object(scenario, "invoke", launch), patch("builtins.print") as printed:
                    result = scenario.run_case(None, row, folder, Namespace(purpose="local", timeout=1, wait=0),
                                               self.names)
                self.assertEqual(result.status, 124)
                event, = status_events(printed)
                self.assertEqual((event["case"], event["owner"], event["state"], event["status"], event["evidence"]),
                                 ("M", "M", "timed-out", 124, "M/output.log"))
                self.assertGreaterEqual(event["elapsedSeconds"], 0)
                known = event["lastKnown"]
                self.assertEqual(result.row["lastKnown"], known)
                if mode == "current":
                    self.assertEqual(known["state"]["Tick"], 31)
                    self.assertEqual(known["events"], [dict(seat=0, Serial=5, Tick=30, Phase="Launch", Outcome="Direct")])
                    self.assertNotIn("synthetic", json.dumps(event))
                else:
                    self.assertIsNone(known)

    def test_submitted_stage_links_use_the_actual_case_folder(self):
        def collect(_, take, width):
            self.assertEqual(width, 1)
            while take() is not None:
                pass
            return iter(())

        cases = []
        for command, parent in ((scenario.STAGE_DEFAULTS, "LAYOUT.FilmChecks"),
                                (scenario.STAGE_REUSE, "LAYOUT.FilmChecks"),
                                (["--suite-jobs", "LAYOUT"], "LAYOUT")):
            job = dict(key="LAYOUT.FilmChecks", command=command)
            row = dict(key=parent, args=["suite", "LAYOUT"])
            cases.append((None, row, self.root, None, {}, {}, row["args"], job))
        with patch.object(scenario.submissions, "completed", side_effect=collect), patch("builtins.print") as printed:
            self.assertEqual(list(scenario.direct_cases(list(enumerate(cases)), 1)), [])
        self.assertEqual([event["evidence"] for event in status_events(printed)],
                         ["LAYOUT.FilmChecks/output.log", "LAYOUT.FilmChecks/output.log",
                          "LAYOUT/parts/LAYOUT.FilmChecks/output.log"])

    def test_status_marks_reuse_and_the_first_real_failure_with_known_input(self):
        rows = [dict(key=key, args=["suite", key], inputs={"Tests/rules.json": "new"}) for key in ("M", "N")]
        receipt = self.root / "receipt.json"
        status = dict(jobs=2, results=[], complete=False, workload=scenario.workload(rows))
        responses = []
        for row in rows:
            folder = self.root / row["key"]
            folder.mkdir()
            log = folder / "output.log"
            log.write_text("PASS control fixture\n")
            native = row["key"] == "N"
            responses.append(dict(row, status=0, seconds=1, native=native, output=str(log), pass_lines=1,
                                  log=scenario.digest(log), recorded=[], simulation=scenario.simulation(folder, native, [])))
        prior = [dict(responses[0], inputs={"Tests/rules.json": "old"}), responses[1]]
        with patch.object(scenario.submissions, "completed", return_value=list(enumerate(map(completion, responses)))), \
                patch("builtins.print") as printed:
            actual = scenario.execute([], rows, status, receipt, prior, time.monotonic(), native_cases={"N"})
            scenario.case_update(actual[1], "reused", Path("N/output.log"), coverage=dict(required=1, returned=0, reused=1))
        changed, unaffected, reused = status_events(printed)
        self.assertEqual((changed["firstFailure"], changed["case"], changed["status"], changed["evidence"]),
                         ("M", "M", 1, "M/output.log"))
        self.assertEqual(changed["changedDependency"], dict(kind="case-input", path="Tests/rules.json"))
        self.assertEqual(unaffected["coverage"], dict(required=2, settled=2))
        self.assertNotIn("status", reused)
        self.assertEqual([row["status"] for row in runner.read(receipt)["results"]], [1, 0])
        self.assertFalse(runner.read(receipt)["complete"])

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

    def menu_fixture(self):
        # Private scheduler, actual build stamp, no compiler or game. Exercise
        # the CLI reservation and file lock together if either owner changes.
        import test_workspace
        import workspace
        self.enterContext(patch.dict(os.environ, CROSSING_WORKSPACE_HOME=str(self.root/"registry")))
        for name in ("MERIDIAN_OWNER", "MERIDIAN_TICKET", "MERIDIAN_JOB_WORKERS"):
            os.environ.pop(name, None)
        self.enterContext(patch.object(workspace, "ROOT", self.root))
        isolation = scenario.isolation
        self.enterContext(patch.object(isolation, "ROOT", self.root))
        self.enterContext(patch.object(isolation, "LOCK", self.root/"lock"))
        self.enterContext(patch.object(isolation, "hardware", return_value=test_workspace.Isolation.host))
        self.quiet = test_workspace.Isolation.quiet
        self.sensor = self.enterContext(patch.object(isolation, "sample", return_value=self.quiet))
        tests = self.root/"Tests"
        self.dll = tests/"bin/Checks.dll"
        self.dll.parent.mkdir(parents=True)
        (tests/"obj").mkdir()
        (tests/"ScenarioCommand.cs").write_bytes((scenario.TESTS/"ScenarioCommand.cs").read_bytes())
        for ext in (".dll", ".deps.json", ".runtimeconfig.json"):
            self.dll.with_suffix(ext).write_bytes(b"fixture")
        self.enterContext(patch.object(scenario, "TESTS", tests))
        self.enterContext(patch.object(scenario, "PROJECT", self.root))
        source = dict(profile=dict(TargetPath=str(self.dll)))
        self.enterContext(patch.object(scenario, "inputs", return_value=source))
        runner.save(tests/"obj/scenario-build.json", dict(source=source, outputs=scenario.siblings(self.dll)))
        self.recording = self.root/"private.rcm"
        self.recording.write_bytes(b"recording")
        self.args = ["verify", str(self.recording)]
        self.digest = scenario.digest(self.recording)
        self.log = self.enterContext(redirect_stderr(io.StringIO()))
        self.run = self.enterContext(patch.object(scenario.runner, "command"))

    def test_menu_replay_holds_one_project_and_build_lock_through_verify(self):
        # A stamped opening spent minutes in the same managed queue twice.
        self.menu_fixture()
        lock = self.root/"Tests/obj/scenario-build.lock"
        def verify(command, *, cwd, timeout):
            self.assertEqual(command, ["dotnet", self.dll, "scenario", *self.args])
            self.assertEqual((cwd, timeout), (Path.cwd(), 3600))
            self.assertEqual(scenario.isolation.owned("managed", self.root), "managed")
            with self.assertRaisesRegex(SystemExit, "Incompatible inherited isolation project"):
                scenario.isolation.owned("managed", self.root.parent)
            with lock.open("a+") as other, self.assertRaises(BlockingIOError):
                fcntl.flock(other, fcntl.LOCK_EX | fcntl.LOCK_NB)
            self.assertNotIn("CROSSING_MENU_REPLAY_SHA256", os.environ)
            return subprocess.CompletedProcess(command, 0)
        self.run.side_effect = verify
        with patch.dict(os.environ, CROSSING_MENU_REPLAY_SHA256=self.digest):
            self.assertEqual(scenario.main(self.args), 0)
        self.run.assert_called_once()
        with lock.open("a+") as other:
            fcntl.flock(other, fcntl.LOCK_EX | fcntl.LOCK_NB)
        jobs = [json.loads(s.split(" ", 1)[1]) for s in self.log.getvalue().splitlines() if s.startswith("MERIDIAN_JOB ")]
        job, = jobs
        self.assertEqual((job["resource"], job["builds"], job["result"]), ("managed", 0, 0))
        self.assertEqual(job["scenario"], scenario.fingerprint(self.args))
        self.assertNotIn("private", json.dumps(job))
        self.assertGreaterEqual(job["queue_s"], 0)
        self.assertLessEqual(job["setup_s"], job["run_s"] + .0001)
        self.assertAlmostEqual(job["ended_s"] - job["started_s"], job["run_s"], places=4)
        self.assertFalse(scenario.isolation._inherited())

    def test_menu_replay_waits_only_for_cold_cpu_within_the_same_lease(self):
        # A long queue and a valid build were lost on a repeated CPU tick.
        # Exercise real admission and _observe with only the sensors simulated.
        self.menu_fixture()
        self.run.return_value = subprocess.CompletedProcess([], 0)
        cold = dict(self.quiet, ready=False, cpu_busy_pct=None, disk_busy_pct=None,
                    compressed_growth_mib_s=None, swap_growth_mib_s=None)
        repeat = dict(cold)
        self.sensor.side_effect = [self.quiet, self.quiet, cold, repeat, self.quiet]
        with patch.object(scenario.isolation, "slot", wraps=scenario.isolation.slot) as slot:
            self.assertEqual(scenario.invoke(None, self.args, False, wait=9, menu_digest=self.digest), 0)
            slot.assert_called_once_with("managed", 9)
        self.assertIs(self.sensor.call_args.args[0], repeat)
        self.run.assert_called_once()

    def test_menu_replay_cold_interval_cannot_reset_timeout_or_hide_pressure(self):
        self.menu_fixture()
        cold = dict(self.quiet, ready=False, cpu_busy_pct=None, disk_busy_pct=None,
                    compressed_growth_mib_s=None, swap_growth_mib_s=None)
        with patch.object(scenario.isolation, "time") as clock:
            for bad, reason in ((dict(cold, degraded=True), "full host counters"),
                                (dict(cold, pressure_level=2), "memory pressure"),
                                (dict(cold, memory_free_pct=scenario.isolation.MIN_AVAILABLE_PCT), "memory pressure")):
                clock.monotonic.side_effect = [10]
                self.sensor.side_effect = [cold, bad]
                with self.subTest(reason=reason), self.assertRaisesRegex(SystemExit, reason):
                    scenario._check_menu_pressure()
            clock.monotonic.side_effect = [10, 15]
            self.sensor.side_effect = [cold] * 4
            with self.assertRaisesRegex(OSError, "No fresh CPU counter interval"):
                scenario._check_menu_pressure()
        self.run.assert_not_called()

    def test_menu_replay_refuses_changed_inputs_and_incomplete_or_unsafe_sensors(self):
        self.menu_fixture()
        def verify():
            return scenario.invoke(None, self.args, False, wait=9, menu_digest=self.digest)
        for changed, host, extra in ((self.args, True, {}), (self.args, False, dict(project=self.root)),
                                     (self.args, False, dict(fragment={"ticket": "fake"}, purpose="official")), (["suite", "M"], False, {}),
                                     (self.args + ["--fresh-ai", "1"], False, {}),
                                     (self.args + ["--combined-roster", "50000"], False, {})):
            with self.assertRaisesRegex(ValueError, "standalone menu replay"):
                scenario.invoke(None, changed, host, menu_digest=self.digest, **extra)
        with self.assertRaisesRegex(ValueError, "standalone menu replay"):
            scenario.invoke("other.dll", self.args, False, menu_digest=self.digest)
        self.sensor.assert_not_called()
        partial = dict(self.quiet, degraded=True)
        for samples, message in (([partial], "full host counters"),
                                 ([self.quiet, partial], "full host counters"),
                                 ([self.quiet, self.quiet, partial], "full host counters"),
                                 ([self.quiet, self.quiet, dict(self.quiet, pressure_level=2)], "memory pressure")):
            # Reset only the private fixture's sample between trials.
            with scenario.isolation._registry() as state:
                state.pop("sampled", None)
            self.sensor.side_effect = samples
            with self.subTest(message=message), self.assertRaisesRegex(SystemExit, message):
                verify()
        self.sensor.side_effect = None
        self.recording.write_bytes(b"changed while queued")
        with self.assertRaisesRegex(ValueError, "Changed menu recording"):
            verify()
        self.run.assert_not_called()
        self.assertFalse(scenario.isolation._inherited())

    def test_menu_replay_keeps_timing_result_and_other_admissions(self):
        self.menu_fixture()
        self.run.return_value = subprocess.CompletedProcess([], 7)
        timing = {}
        with patch.object(scenario.isolation, "slot", wraps=scenario.isolation.slot) as slot:
            self.assertEqual(scenario.invoke(None, self.args, False, wait=9, menu_digest=self.digest, timing=timing), 7)
            slot.assert_called_once_with("managed", 9)
        job = json.loads(self.log.getvalue().rsplit("MERIDIAN_JOB ", 1)[1])
        self.assertEqual(job["result"], 7)
        self.assertEqual(timing, {key: job[key] for key in ("queue_s", "started_s", "ended_s", "run_s")})
        with patch.object(scenario.isolation, "slot", return_value=nullcontext({})) as slot:
            for plain in (self.args, self.args + ["--fresh-ai", "1"], ["suite", "SITING"]):
                scenario.invoke(self.dll, plain, False)
                slot.assert_called_with("native", scenario.submissions.DEFAULT_WAIT, project=None)
            with patch.object(scenario.isolation, "_inherited", return_value=True):
                scenario.invoke(self.dll, self.args, False, wait=3, menu_digest=self.digest)
                slot.assert_called_with("native", 3, project=None)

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
                patch.object(scenario.isolation, "require_counter_access"), \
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

    def test_native_host_refuses_linked_outputs_and_accepts_restored_paths(self):
        project = self.root / "Crossing"
        host = project / "Builds/Host/CrossingServer"
        receipt = project / "Builds/Tools/native-host.json"
        host.parent.mkdir(parents=True)
        receipt.parent.mkdir()
        host.write_bytes(b"native fixture")
        host.chmod(0o700)
        source = {"files": {"Core.cs": "original"}}
        receipt.write_text(json.dumps(dict(source=source, binary=scenario.digest(host))))

        with patch.object(scenario.managed, "host_inputs", return_value=(source, {})):
            scenario.managed.require_host(project)
            for path in (host.parent, receipt.parent, receipt):
                with self.subTest(path=path):
                    directory = path.is_dir()
                    outside = self.root / (path.name + ".outside")
                    path.rename(outside)
                    path.symlink_to(outside, target_is_directory=directory)
                    try:
                        with self.assertRaisesRegex(ValueError, "Missing or stale native host"):
                            scenario.managed.require_host(project)
                    finally:
                        path.unlink()
                        outside.rename(path)
                    scenario.managed.require_host(project)

    def test_only_sealed_reference_is_reusable(self):
        key = "case"
        path = self.root / "receipt.json"
        build = self.root / "build.json"
        dll = "Tests/bin/Release/net11.0/Checks.dll"
        log = self.root / key / "output.log"
        log.parent.mkdir()
        log.write_text("PASS")
        row = dict(key=key, status=0, pass_lines=1, log=scenario.digest(log), args=["suite", "M"],
                   inputs={}, native=False, recorded=[], simulation=scenario.simulation(log.parent, False, []))
        source = dict(profile=dict(TargetPath=str(self.root / dll)))
        runner.save(build, dict(source=source, outputs={dll: "assembly"}))
        data = dict(schema=scenario.BATCH_SCHEMA, complete=True, requested=1, results=[row], failures=0, target=dll,
                    workload=scenario.workload([row]),
                    source=scenario.fingerprint(source), build=scenario.digest(build), assembly="assembly")
        def save(**edits):
            runner.save(path, {**data, **edits})
            (self.root / "receipt.sha256").write_text(scenario.digest(path))
        no_history = {key: value for key, value in row.items() if key != "simulation"}
        for bad in (dict(schema=1, stage="test", revision="a"), dict(schema=scenario.BATCH_SCHEMA+1),
                    dict(workload=None), dict(workload="wrong"), dict(results=[no_history]),
                    dict(complete=False), dict(requested=2), dict(target="other"),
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

    def test_record_and_fork_references_bind_produced_archive_and_roster_companion(self):
        target = "Tests/bin/Checks.dll"
        source = dict(profile=dict(TargetPath=str(self.root / target)))
        build = self.root / "build.json"
        receipt = self.root / "receipt.json"
        runner.save(build, dict(source=source, outputs={target: "assembly"}))
        for key, args, leaves in (
                ("record", ["record"], ("history.rcm",)),
                ("fork", ["fork", "original.rcm"], ("history.rcm",)),
                ("roster", ["record", "--active-roster", "100"], ("history.rcm", "history.rcm.json"))):
            with self.subTest(key=key):
                folder = self.root / key
                folder.mkdir()
                (folder / "output.log").write_text('{"EndTick":1}\n')
                for leaf in leaves:
                    (folder / leaf).write_text("current " + leaf)
                row = dict(key=key, args=args, inputs={})
                done = scenario.finish_case(row, folder, args, False, None, 0, time.monotonic(), {}, local=True)
                self.assertEqual(set(done.row["recordingOutputs"]), set(leaves))
                manifest = dict(schema=scenario.BATCH_SCHEMA, complete=True, requested=1, results=[done.row],
                                failures=0, target=target, workload=scenario.workload([done.row]),
                                source=scenario.fingerprint(source), build=scenario.digest(build), assembly="assembly")
                runner.save(receipt, manifest)
                (receipt.parent / "receipt.sha256").write_text(scenario.digest(receipt))
                scenario.reference(receipt, target)
                for leaf in leaves:
                    file = folder / leaf
                    original = file.read_bytes()
                    file.write_bytes(b"substituted nonempty bytes")
                    with self.assertRaisesRegex(ValueError, "Missing or changed recording output"):
                        scenario.reference(receipt, target)
                    file.write_bytes(original)


if __name__ == "__main__":
    unittest.main()
