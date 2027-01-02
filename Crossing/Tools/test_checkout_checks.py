"""Adverse controls for the checkout result join without launching an Editor."""

from contextlib import nullcontext, redirect_stdout
from copy import deepcopy
import hashlib
from io import StringIO
import json
import os
from pathlib import Path
import subprocess
from tempfile import TemporaryDirectory
from types import SimpleNamespace
import unittest
from unittest.mock import patch

import checkout_checks as checkout
from checkout_checks import checks, workspace
from generate_preparation_partitions import dispatcher_source, verify_partition_source


FOCUS_ROOT = "case:public/RIDGE_SCENARIOS/DuelChecks.RidgeFocus"
LANDMARK_ROOT = "case:public/RIDGE_ROLES/DuelChecks.LandmarkChecks"
LANDMARKS = "DuelChecks.LandmarkChecks"
# The 30 reviewed originals with an independent call, in frozen order. Never derive these from the inventory.
PARTITIONS = (
    (FOCUS_ROOT, "DuelChecks.FieldDecisions", (
        "FieldDecisions/ScoutApproach/seat-0", "FieldDecisions/MobileService/seat-0",
        "FieldDecisions/ScoutApproach/seat-1", "FieldDecisions/MobileService/seat-1")),
    (FOCUS_ROOT, "DuelChecks.StandingInteractions", (
        "StandingInteractions/BlockReplacement/seat-0", "StandingInteractions/GuardSight/seat-0",
        "StandingInteractions/ServiceAgain/seat-0", "StandingInteractions/BlockReplacement/seat-1",
        "StandingInteractions/GuardSight/seat-1", "StandingInteractions/ServiceAgain/seat-1")),
    (LANDMARK_ROOT, LANDMARKS, (
        "UnsafeFreightCheck", "DestroyedLiftRestoreCheck", "ConcourseCheck/seat-0", "ConcourseCheck/seat-1",
        "PartialLiftCheck/seat-0", "PartialLiftCheck/seat-1", "HouseTripCheck/seat-0", "HouseTripCheck/seat-1",
        "ReturnTripCheck/seat-0", "ReturnTripCheck/seat-1", "FreightLossCheck/seat-0", "FreightLossCheck/seat-1",
        "LocalRecoveryCheck/seat-0", "LocalRecoveryCheck/seat-1", "BlockedLandingCheck/seat-0",
        "BlockedLandingCheck/seat-1", "FreightBridgeCheck/seat-0", "FreightBridgeCheck/seat-1",
        "RelocatedSurveyCheck/seat-0", "RelocatedSurveyCheck/seat-1")),
)
# These landmark calls still run, but none of their originals is qualified.
LIVE_CALLS = {
    "FreightProfiles": ("FreightProfiles/Workshop/advance", "FreightProfiles/Workshop/return",
                        "FreightProfiles/Radiator/advance", "FreightProfiles/Radiator/return"),
    "ConcurrentLiftRestoreCheck": ("ConcurrentLiftRestoreCheck",),
}


def partition_states(catalogue):
    """Return the unpartitioned and emitted inventories, whichever one is tracked."""
    rows = [[root, name, f"{parent}.Original." + hashlib.sha256(f"{root}\0{name}".encode()).hexdigest()[:20], parent]
            for root, parent, names in PARTITIONS for name in names]
    bindings = [[root, name, f"{root.split('/')[1]}.{suffix}"] for root, name, suffix, _ in rows]
    live = [[LANDMARK_ROOT, method, f"{LANDMARKS}.Live.{method}", LANDMARKS] for method in LIVE_CALLS]
    calls = {parent: [row[2] for row in rows if row[3] == parent] for _, parent, _ in PARTITIONS}
    # Frozen order: the freight profiles, one leaf, the concurrent lift, then the other leaves.
    landmark_calls = calls.pop(LANDMARKS)
    landmark_calls[:1] = [live[0][2], landmark_calls[0], live[1][2]]

    original = deepcopy(catalogue)
    due, expansions = original["reviewedGameplayDue"], original["managedProbeChildren"]
    if "compilerPartitions" in due:
        del due["compilerPartitions"], due["compilerPartitionLive"], due["childSelectors"][:len(bindings)]
        del expansions[LANDMARKS]
        focus = expansions["DuelChecks.RidgeFocus"]
        for parent, suffixes in calls.items():
            start = focus.index(suffixes[0])
            focus[start:start + len(suffixes)] = [parent]

    # Rebuild the emission from the reviewed identities, so any tracked deviation shows.
    emitted = deepcopy(original)
    due, expansions = emitted["reviewedGameplayDue"], emitted["managedProbeChildren"]
    due.update(compilerPartitions=rows, compilerPartitionLive=live)
    due["childSelectors"][:0] = bindings
    expansions[LANDMARKS] = landmark_calls
    focus = expansions["DuelChecks.RidgeFocus"]
    for parent, suffixes in calls.items():
        start = focus.index(parent)
        focus[start:start + 1] = suffixes
    return original, emitted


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

    def write_probe(self, log, selector, rows, prose="", *, source=None, live_ticks=0, passed=True, metrics=True,
                    span_name=None, actor_rows=0, accepted=0, rejected=0):
        markers = [
            "SCENARIO_OBSERVATION " + json.dumps(dict(
                Schema=1, CaseId=source or selector, Name=name, Facts=facts))
            for name, facts in rows
        ]
        if metrics:
            span = dict(LiveTicks=live_ticks, LiveUs=live_ticks * 100, HeldSteps=0,
                        ActorRows=actor_rows, AcceptedOrders=accepted, RejectedOrders=rejected)
            timing = dict(Schema=2, CaseId=selector, Passed=passed, Complete=bool(live_ticks),
                          Reason=None if live_ticks else ("no-gameplay-boundary" if passed else "case-failed"),
                          SpanCount=int(bool(live_ticks)), SetupTicks=0, SetupUs=0,
                          VerifyUs=0, WallUs=span["LiveUs"], **span)
            markers.append("SCENARIO_TIMING " + json.dumps(timing))
            if live_ticks:
                markers.append("SCENARIO_SPAN " + json.dumps(dict(
                    Schema=1, CaseId=selector, Name=span_name or rows[0][0], **span)))
            markers.append(f"FAMILY {selector} {'passed' if passed else 'failed'} elapsed_us={timing['WallUs']}")
        log.write_text(prose + "\n".join(markers) + "\n")

    def test_direct_control_timing_binds_returned_owner_to_its_exact_selector(self):
        catalogue = checkout.record(checkout.ROOT / checkout.CATALOGUE)
        _, _, _, reviewed = checkout.inventory(catalogue, catalogue["inventory"])
        provider = "ACTIVE_SCALE"
        owner = "DuelChecks.ActiveScaleChecks"
        selector = f"{provider}.{owner}"
        predicate = "full-ordered-movement-and-resume"
        original, = [case for case in reviewed["caseBindings"] if case["selector"] == selector]
        review = dict(caseBindings=[original], allDueResolved=False)
        log = self.folder / "active-scale.log"
        facts = dict(PerSeat=12, Seats=2, Moving=24, AcceptedMarches=48, StartTick=0,
                     Window=4, EndTick=8, RestoredTick=8, InputCount=48, Staged=True)

        def join(case_id, returned_owner=owner):
            spans = [dict(Name=f"{predicate}/{phase}-window", LiveTicks=4, LiveUs=16_000,
                          HeldSteps=0, ActorRows=96, AcceptedOrders=24 if phase != "restored" else 0,
                          RejectedOrders=0) for phase in ("first", "second", "restored")]
            timing = dict(Schema=2, CaseId=case_id, Passed=True, Complete=True, Reason=None, SpanCount=3,
                          WallUs=48_000, SetupTicks=0, SetupUs=0, VerifyUs=0,
                          **{key: sum(span[key] for span in spans) for key in checkout.scenario.SPAN_TOTALS})
            observations = [(predicate, facts), ("case-complete", dict(Owner=returned_owner, Passed=True))]
            rows = [("SCENARIO_OBSERVATION", dict(Schema=1, CaseId=provider, Name=name, Facts=fields))
                    for name, fields in observations]
            rows.append(("SCENARIO_TIMING", timing))
            rows.extend(("SCENARIO_SPAN", dict(Schema=1, CaseId=case_id, **span)) for span in spans)
            log.write_text("".join(f"{marker} {json.dumps(row)}\n" for marker, row in rows))
            results = {provider: dict(status=0, evidence=str(log), log=workspace.sha(log))}
            execution = {}
            checkout.verify_non_suite(self.folder, results, {}, {}, catalogue,
                                      managed_execution=execution, reviewed=review)
            return execution

        execution = join(provider)
        metric = execution[provider]["cases"][selector]["timing"]
        self.assertEqual(metric["CaseId"], selector)
        self.assertEqual(checkout.scenario.case_log(log)[0]["caseMetrics"][0]["CaseId"], provider)
        self.assertEqual(review["timingCoverage"]["atOrAboveThreshold"], 1)
        metric["CaseId"] = f"{provider}.Substituted"
        checkout.account_gameplay_timing(review, execution)
        self.assertEqual(original["timing"]["disposition"], "unmatched-timing")
        self.assertEqual(review["timingCoverage"]["atOrAboveThreshold"], 0)
        for forged in ("WORLD_PUBLICATION", selector):
            with self.subTest(case_id=forged), self.assertRaisesRegex(ValueError, "substituted control timing"):
                join(forged)
        with self.assertRaisesRegex(ValueError, "Invalid Owner observation"):
            join(provider, "DuelChecks.Unrelated")

    def test_sighting_and_roster_direct_tickets_require_exact_typed_evidence(self):
        catalogue = checkout.record(Path(checkout.__file__).with_name("checkout_inventory.json"))
        admissions = {route[0]: route[4] for route in catalogue["managedRoutes"]}
        report = checkout.reviewed_gameplay(catalogue, admissions)
        identities = checkout.SIGHT_ROSTER_BINDINGS
        cases = [case for case in report["caseBindings"]
                 if (case["root"], case["predicate"]) in identities]
        self.assertEqual(len(cases), 26)
        self.assertEqual({case["selector"] for case in cases}, set(identities.values()))
        self.assertTrue(all(case["classification"] == "short-direct" for case in cases))
        for probe in ("sight.stationary", "paired-live-128"):
            case = next(case for case in cases if case["predicate"] == probe)
            selector = case["selector"]
            provider = selector.partition(".")[0]
            log = self.folder / "direct.log"

            def read():
                assertions = []
                evidence, _, _ = checkout.scenario.case_log(log, assertions=assertions)
                self.assertEqual(len(assertions), 1)
                return evidence["caseMetrics"][0], assertions

            self.write_probe(log, selector, [], prose="PASS incidental wording\n")
            timing, claims = read()
            original = log.read_text()
            self.write_probe(log, selector, [], prose="Diagnostic wording only\n")
            self.assertEqual(read(), (timing, claims))

            review = dict(caseBindings=[case], allDueResolved=False)
            checkout.account_gameplay_timing(review, {provider: {"cases": {selector: {
                "status": "passed", "timing": timing}}}})
            self.assertEqual(case["timing"]["disposition"], "direct-assertion")
            self.assertEqual(review["timingCoverage"]["shortDirectCovered"], 1)
            self.assertEqual(review["timingCoverage"]["allAtOrAboveThreshold"], 0)

            marker, result = original.splitlines()[1:]
            for lines in ([result], [marker.replace(selector, provider + ".wrong"), result],
                          [marker, marker, result], [marker.replace('"LiveTicks": 0', '"LiveTicks": 1'), result]):
                with self.subTest(selector=selector, lines=lines):
                    log.write_text("\n".join(lines) + "\n")
                    with self.assertRaises(ValueError):
                        read()

        bad = deepcopy(catalogue)
        children = bad["reviewedGameplayDue"]["childSelectors"]
        children.remove(next(binding for binding in children if binding[1] == "sight.stationary"))
        with self.assertRaisesRegex(ValueError, "reviewed gameplay case selector"):
            checkout.reviewed_gameplay(bad, admissions)

    def test_mixed_north_and_publication_use_each_independent_assertion_once(self):
        catalogue = checkout.record(Path(checkout.__file__).with_name("checkout_inventory.json"))
        admissions = {route[0]: route[4] for route in catalogue["managedRoutes"]}
        review = checkout.reviewed_gameplay(catalogue, admissions)
        cases = [row for row in review["caseBindings"] if row["root"].split("/")[1] in {
            "NORTH_REPORT", "AUDIENCE_HANDOFFS", "PUBLICATION"}]
        self.assertEqual(len(cases), 9)
        self.assertTrue(all(row["classification"] == "short-direct" for row in cases))
        self.assertEqual(len({row["selector"] for row in cases if row["selector"]}), 5)
        self.assertEqual(len({row["assertedWith"] for row in cases if "assertedWith" in row}), 2)

        log = self.folder / "mixed.log"
        selector = "NORTH_REPORT.north-orders"
        facts = dict(StartTick=4, EndTick=5, Before=3, After=3, SameWeapons=True)
        self.write_probe(log, selector, [("north-orders", facts)], live_ticks=1)
        original = log.read_text()

        def read():
            evidence, _, _ = checkout.scenario.case_log(log)
            return evidence["caseMetrics"][0]

        log.write_text(original.replace('"AcceptedOrders": 0', '"AcceptedOrders": 5')
                       .replace('"RejectedOrders": 0', '"RejectedOrders": 1'))
        self.assertEqual(read()["LiveTicks"], 1)
        for changed in (log.read_text().replace('"EndTick": 5', '"EndTick": 6'),
                        log.read_text().replace('"AcceptedOrders": 5', '"AcceptedOrders": 4'),
                        log.read_text().split("\n", 1)[1], original):
            with self.subTest(changed=changed):
                log.write_text(changed)
                with self.assertRaises(ValueError):
                    read()

        checkout.account_gameplay_timing(review, {})
        self.assertEqual(review["timingCoverage"]["allAtOrAboveThreshold"], 0)
        children = catalogue["managedProbeChildren"]["DuelChecks.NorthReportChecks"]
        children[0], children[1] = children[1], children[0]
        with self.assertRaisesRegex(ValueError, "North Report"):
            checkout.reviewed_gameplay(catalogue, admissions)

    def test_coupled_audience_and_publication_reject_missing_and_changed_service_results(self):
        from feature_evidence import verify_direct_outcomes
        for provider, owner, outcomes in (
            ("AUDIENCE_HANDOFFS", "DuelChecks.AudienceHandoffs", [
                ("private-audience-admission", dict(Seat=0, OwnerAccepted=True, ForeignSeatAccepted=False,
                                                    FullAccepted=False, Published=True)),
                ("same-tick-revocation-and-origin", dict(OldTick=0, CurrentTick=0, RestoredTick=0, GrantBefore=True,
                                                        GrantAfter=False, DraftDisplayed=False, DraftQueued=False,
                                                        StaleQueued=False, RestoredQueued=False, StrippedQueued=False))]),
            ("PUBLICATION", "PublicationChecks.Run", [
                ("private-opening-and-parallel-readers", dict(Audiences=9, Full=True, PrivateOpening=True)),
                ("failed-reader-retry-and-held-transfer", dict(HeldSeat=3, CurrentSeat=5, HeldTick=1, CurrentTick=1,
                                                               HeldSighting=21, CurrentSighting=22, HeldPacket=True,
                                                               HeldOwnerPacket=True, CurrentPrivate=True, FormerPrivate=False))]),
        ):
            completion = [("case-complete", dict(Owner=owner, Passed=True))]
            self.assertEqual(verify_direct_outcomes(provider, (owner,), outcomes + completion), (owner,))
            altered = deepcopy(outcomes)
            altered[0][1][next(iter(altered[0][1]))] = -1
            for bad in (outcomes[:-1], outcomes[::-1], altered):
                with self.subTest(provider=provider, bad=bad), self.assertRaises(ValueError):
                    verify_direct_outcomes(provider, (owner,), bad + completion)

    def test_mixed_engine_and_scenario_controls_have_exact_coupled_results(self):
        from feature_evidence import verify_direct_outcomes
        catalogue = checkout.record(Path(checkout.__file__).with_name("checkout_inventory.json"))
        admissions = {route[0]: route[4] for route in catalogue["managedRoutes"]}
        reviewed = checkout.reviewed_gameplay(catalogue, admissions)
        rows = [row for row in reviewed["caseBindings"] if row["root"] in checkout.COUPLED_CHILDREN
                and row["root"].split("/")[1] in {"ACTOR_COLUMNS", "CANDIDATE_KERNEL", "HOST_CADENCE",
                                                 "PUBLICATION_DELTA"} or
                row.get("assertedWith") in checkout.MIXED_SCENARIO_CONTROLS]
        self.assertEqual(len(rows), 26)
        self.assertTrue(all(row["selector"] is None and row["classification"] == "short-direct" for row in rows))

        provider, owner = "CANDIDATE_KERNEL", "CandidateKernelChecks.Run"
        comparison = dict(StartTick=1, SerialTick=3, HostTick=3, PackedTick=3, SeatCount=4,
                          CombatWords=1, SightWords=1, Failed=False, Live=0)
        outcomes = [("live-kernel-parity", comparison), ("ordered-kernel-column-release", dict(Live=0, HostBurst=0)),
                    ("case-complete", dict(Owner=owner, Passed=True))]
        self.assertEqual(verify_direct_outcomes(provider, (owner,), outcomes), (owner,))
        for key, value in (("HostTick", 2), ("SightWords", 0), ("Live", 1)):
            changed = deepcopy(outcomes)
            changed[0][1][key] = value
            with self.assertRaises(ValueError):
                verify_direct_outcomes(provider, (owner,), changed)

        selector = "SCENARIOS.DuelChecks.DivergenceChecks"
        log = self.folder / "divergence.log"
        observations = [("divergence-command", dict(Tick=5, Phase="Command", Applied=1, Inputs=1, Related=True)),
                        ("divergence-travel-and-reduced-replay",
                         dict(Tick=7, Phase="Travel", Applied=2, Inputs=2, ReducedRelated=0, SameField=True))]
        self.write_probe(log, selector, observations)
        claims = {}
        checkout.scenario.case_log(log, claims=claims)
        self.assertEqual(claims[selector]["children"], [key for key, _ in observations])
        changed = deepcopy(observations)
        changed[1][1]["Phase"] = "Command"
        for invalid in (changed, observations[1:], observations[::-1]):
            self.write_probe(log, selector, invalid)
            with self.assertRaises(ValueError):
                checkout.scenario.case_log(log)

    def test_live_gameplay_timing_counts_complete_current_cases_once(self):
        cases = [dict(root="case:public/ROUTE/Traffic", predicate=name, selector=f"ROUTE.{name}",
                      classification="short-direct" if name == "Turn" else "eligible-candidate")
                 for name in ("Pickup", "Haul", "Return", "Turn")]
        review = dict(caseBindings=cases, allDueResolved=False)

        def verified(name, us=100_000, **overrides):
            row = dict(CaseId=f"ROUTE.{name}", Passed=True, Complete=True, SetupTicks=3, LiveTicks=24, LiveUs=us)
            row.update(overrides)
            return dict(status="passed", timing=row)

        outcomes = {"ROUTE.Pickup": verified("Pickup"), "ROUTE.Haul": verified("Haul", 100_001),
                    "ROUTE.Return": dict(verified("Return"), status="reused"), "ROUTE.Turn": verified("Turn")}
        def report():
            checkout.account_gameplay_timing(review, {"ROUTE": dict(cases=outcomes)})
            return review["timingCoverage"]

        totals = report()
        self.assertEqual([totals[k] for k in ("eligibleCases", "covered", "reused", "atOrAboveThreshold",
                                             "shortDirectCases", "shortDirectCovered",
                                             "shortDirectAtOrAboveThreshold", "allAtOrAboveThreshold")],
                         [3, 2, 1, 1, 1, 1, 1, 1])
        self.assertEqual([totals[k] for k in ("setupTicks", "liveTicks", "liveUs")], [6, 48, 200_001])
        self.assertIsNone(totals["strictMajorityVerified"])
        review.update(allDueResolved=True, allDue=4)
        self.assertIs(report()["strictMajorityVerified"], False)
        outcomes["ROUTE.Return"] = verified("Return")
        self.assertIs(report()["strictMajorityVerified"], False)
        outcomes["ROUTE.Haul"] = verified("Haul")
        self.assertIs(report()["strictMajorityVerified"], True)
        for changes in (dict(Complete=False, Reason="unfinished"), dict(CaseId="ROUTE.Other"), dict(Passed=False),
                        dict(LiveUs=0), dict(LiveTicks=True), dict(SetupTicks=-1), dict(LiveTicks=0)):
            with self.subTest(changes=changes):
                outcomes["ROUTE.Turn"] = verified("Turn", **changes)
                self.assertEqual(report()["shortDirectAtOrAboveThreshold"], 0)
                self.assertIs(report()["strictMajorityVerified"], True)
                outcomes["ROUTE.Haul"] = verified("Haul", **changes)
                self.assertIs(report()["strictMajorityVerified"], False)
                outcomes["ROUTE.Haul"] = verified("Haul")
        outcomes["ROUTE.Turn"] = verified("Turn")
        outcomes["ROUTE.Haul"] = verified("Haul")
        cases[2]["selector"] = "ROUTE.Pickup"
        self.assertEqual(report()["allAtOrAboveThreshold"], 1)
        outcomes.clear()
        self.assertEqual(report()["allAtOrAboveThreshold"], 0)
        review["allDue"] = 3
        with self.assertRaisesRegex(ValueError, "denominator"):
            report()
        cases[2]["predicate"] = "Pickup"
        with self.assertRaisesRegex(ValueError, "Duplicate"):
            report()

    def test_frozen_managed_gameplay_can_earn_each_independent_clock_once(self):
        catalogue = checkout.record(checkout.ROOT / checkout.CATALOGUE)
        _, _, _, reviewed = checkout.inventory(catalogue, catalogue["inventory"])
        cases = reviewed["caseBindings"]
        eligible = [case for case in cases if case["classification"] == "eligible-candidate"]
        self.assertEqual((len(cases), len(eligible)), (1724, 1142))

        # Synthetic clock values exercise attribution only. The targeted
        # owner tests independently exercise gameplay transition constraints.
        dispatch, clocks, groups = {}, set(), {}

        def add(selector, spans=()):
            row = dict(CaseId=selector, Complete=True, Passed=True,
                       SetupTicks=0, LiveTicks=24, LiveUs=100_000)
            if spans:
                rows = [dict(Name=name, LiveTicks=24, LiveUs=100_000, HeldSteps=0,
                             ActorRows=48, AcceptedOrders=1, RejectedOrders=0) for name in spans]
                row.update(SpanCount=len(rows), Spans=rows,
                           **{key: sum(span[key] for span in rows) for key in checkout.scenario.SPAN_TOTALS})
            cases_by_selector = dispatch.setdefault(selector.split(".", 1)[0], dict(cases={}))["cases"]
            self.assertNotIn(selector, cases_by_selector)
            result = dict(status="passed", timing=row)
            cases_by_selector[selector] = result
            return result

        for case in eligible:
            key = case["root"], case["predicate"]
            if "assertedWith" in case or key in checkout.STANDING_DIRECT:
                continue
            clocks.add(key)
            if "selectors" in case:
                for selector in case["selectors"]:
                    add(selector)
            elif (selector := case["selector"]) is None:
                self.fail(f"Missing independent clock for {key}")
            elif owners := checkout.shared_span_owners(selector):
                groups[selector] = owners
            else:
                add(selector)
        for selector, owners in groups.items():
            if selector == checkout.SPECIALIST_BRIDGES:
                owners = checkout.specialist_spans(owners, set())
            ordered = checkout.ENDINGS_SPANS.get(selector, [name for spans in owners.values() for name in spans])
            outcome = add(selector, ordered)
            if selector == checkout.DRILL_MANAGED:
                outcome["verifiedChildren"] = list(checkout.DRILL_MANAGED_CHILDREN)
            elif selector in checkout.WORLD_INTERVALS:
                outcome["verifiedChildren"] = ordered.copy()
        for case in cases:
            ticket = case.get("assertedWith")
            children = checkout.COUPLED_PROBES.get(case["root"], {}).get(ticket)
            if children:
                outcome = dispatch.get(ticket.split(".", 1)[0], {}).get("cases", {}).get(ticket)
                if outcome:
                    outcome["verifiedChildren"] = list(children)

        short = "BOARD_LIBRARY.carrying.ward-unsupported"
        self.assertTrue(any(case["selector"] == short and case["classification"] == "short-direct"
                            for case in cases))
        add(short)

        def earned():
            checkout.account_gameplay_timing(reviewed, dispatch)
            return {(case["root"], case["predicate"]) for case in eligible
                    if case["timing"]["disposition"] == "at-or-above-threshold"}

        # Keep the real partition reader, exact ordered names, totals, ownership,
        # eligibility and timing checks. Abstract only the gameplay-specific values.
        with patch.object(checkout, "verify_partition_transitions"):
            # Simulate complete high-speed rows even from archive playback,
            # asynchronous workers and a different private opening. None
            # can contribute a live interval for the frozen original.
            withheld_owners = {"COMBAT_ARCHIVE.CombatIssues", "SITING.DuelChecks.SiteTrial.CompactCrossing",
                               "SITING.DuelChecks.WatchParity", "ACTIVE_ROSTER.PackedCrossfire",
                               "ACTIVE_ROSTER.Movement.2", "ACTIVE_ROSTER.Movement.8",
                               "ACTIVE_ROSTER.Combined.2", "ACTIVE_ROSTER.Combined.8",
                               "ACTIVE_ROSTER.FreshWatch.2", "ACTIVE_ROSTER.FreshWatch.8"}
            omitted = {(c["root"], c["predicate"]) for c in eligible if c["selector"] in withheld_owners}
            self.assertEqual(len(omitted), 11)
            self.assertTrue(omitted <= clocks)
            clocks -= omitted
            self.assertEqual(len(clocks), 1010)
            totals = reviewed["timingCoverage"]
            self.assertEqual(totals["executionScope"], "ordinary")
            self.assertEqual(totals["opening"]["standardEconomy"], "official-held")
            self.assertEqual(totals["nonSuite"]["held"], 10)
            self.assertEqual(totals["timingRoutes"], dict(individual=696, ownedSpans=312, bundles=2))
            self.assertEqual((totals["allDue"], totals["strictMajorityRequired"],
                              totals["independentlyAttributable"]), (1788, 895, len(clocks)))
            self.assertEqual(earned(), clocks)
            self.assertEqual(reviewed["timingCoverage"]["atOrAboveThreshold"], len(clocks))
            self.assertEqual(reviewed["timingCoverage"]["shortDirectAtOrAboveThreshold"], 1)

            role = dispatch["ROLE_SURVEY"]["cases"]
            withheld = sorted(selector for selector in role if selector.startswith("ROLE_SURVEY.Open."))[:len(clocks) - 894]
            self.assertEqual(len(withheld), len(clocks) - 894)
            for selector in withheld:
                role[selector]["status"] = "reused"
            self.assertEqual(len(earned()), 894)
            self.assertEqual(reviewed["timingCoverage"]["atOrAboveThreshold"], 894)
            self.assertIs(reviewed["timingCoverage"]["strictMajorityVerified"], False)
            self.assertEqual(reviewed["timingCoverage"]["reused"], len(withheld))
            role[withheld[0]]["status"] = "passed"
            self.assertEqual(len(earned()), 895)
            self.assertEqual(reviewed["timingCoverage"]["atOrAboveThreshold"], 895)
            self.assertIs(reviewed["timingCoverage"]["strictMajorityVerified"], True)

            for selector in (checkout.BEACH_CONVOY, checkout.FREIGHT_TICKET, checkout.GUARD_SCREEN_CASE,
                             checkout.REACH_COMMAND_SERVICE):
                live = dispatch[selector.split(".", 1)[0]]["cases"][selector]
                names = live["verifiedChildren"]
                live["verifiedChildren"] = names[:-1]
                with self.assertRaisesRegex(ValueError, "Missing verified world"):
                    earned()
                live["verifiedChildren"] = names

            broken = dispatch["TACTICS"]["cases"]["TACTICS.DuelChecks.BrokenSupply"]["timing"]
            broken["Spans"].pop()
            with self.assertRaisesRegex(ValueError, "gameplay spans"):
                earned()

    def test_registered_control_spans_earn_only_their_own_verified_time(self):
        selector = "TACTICS.DuelChecks.BrokenSupply"
        owners = checkout.CONTROL_SPANS[selector]
        self.assertEqual(tuple(owners.values()), (("depot-loss/seat-0",), ("depot-loss/seat-1",)))

        def span(name, ticks, seconds_us, *, held=0):
            return dict(Name=name, LiveTicks=ticks, LiveUs=seconds_us, HeldSteps=held,
                        ActorRows=ticks * 20, AcceptedOrders=1, RejectedOrders=0)

        def metric(case, spans):
            return dict(CaseId=case, Passed=True, Complete=True, SetupTicks=13, SpanCount=len(spans), Spans=spans,
                        **{field: sum(s[field] for s in spans) for field in checkout.scenario.SPAN_TOTALS})

        live = [span("depot-loss/seat-0", 24, 100_000), span("depot-loss/seat-1", 24, 100_001)]
        cases = [dict(root=root, predicate=name, selector=selector, classification="eligible-candidate")
                 for root, name in owners]
        review = dict(caseBindings=cases, allDueResolved=False)
        outcomes = {"TACTICS": dict(cases={selector: dict(status="passed", timing=metric(selector, live))})}
        checkout.account_gameplay_timing(review, outcomes)
        self.assertEqual([row["timing"]["disposition"] for row in cases],
                         ["at-or-above-threshold", "below-threshold"])
        self.assertEqual([row["timing"]["setupTicks"] for row in cases], [13, 0])
        self.assertEqual(review["timingCoverage"]["allAtOrAboveThreshold"], 1)
        outcomes["TACTICS"]["cases"][selector]["timing"]["Complete"] = False
        checkout.account_gameplay_timing(review, outcomes)
        self.assertEqual(review["timingCoverage"]["allAtOrAboveThreshold"], 0)
        self.assertEqual({row["timing"]["disposition"] for row in cases}, {"incomplete-timing"})

        for invalid in (live[:1], live[::-1], live[:1] * 2):
            with self.assertRaisesRegex(ValueError, "gameplay spans"):
                checkout.partition_gameplay_timing(selector, owners, metric(selector, invalid))
        swapped = dict(zip(owners, reversed(tuple(owners.values())), strict=True))
        with self.assertRaisesRegex(ValueError, "gameplay span owners"):
            checkout.partition_gameplay_timing(selector, swapped, metric(selector, live[::-1]))
        doubled = dict.fromkeys(owners, ("depot-loss/seat-0",))
        with self.assertRaisesRegex(ValueError, "gameplay spans"):
            checkout.partition_gameplay_timing(selector, doubled, metric(selector, live[:1] * 2))

        active = "ACTIVE_SCALE.DuelChecks.ActiveScaleChecks"
        predicate = "full-ordered-movement-and-resume"
        names = tuple(f"{predicate}/{phase}-window" for phase in ("first", "second", "restored"))
        active_owners = {("case:public/ACTIVE_SCALE/DuelChecks.ActiveScaleChecks", predicate): names}
        active_live = [span(name, 4, 4000) for name in names]
        self.assertEqual(checkout.CONTROL_SPANS[active], active_owners)
        self.assertEqual(checkout.partition_gameplay_timing(active, active_owners, metric(active, active_live)),
                         {next(iter(active_owners)): dict(SetupTicks=13, LiveTicks=12, LiveUs=12_000)})
        for invalid in (span(names[0], 3, 4000), span(names[0], 4, 4000, held=1),
                        dict(active_live[0], ActorRows=0)):
            with self.assertRaisesRegex(ValueError, "Unexpected gameplay transition"):
                checkout.partition_gameplay_timing(active, active_owners, metric(active, [invalid, *active_live[1:]]))

        from feature_evidence import verify_control_members
        bridge = "RIDGE_ROLES.DuelChecks.SpecialistBridges"
        owners = checkout.CONTROL_SPANS[bridge]
        observations, spans = [], []
        for seat in range(2):
            for mode in ("field", "cable"):
                name = f"SpecialistBridge/seat-{seat}/{mode}"
                withdraw = seat == 1 and mode == "cable"
                observations.append((name, dict(Seat=seat, Cable=mode == "cable", Slot=3, Rig=4, Stock=760,
                                                StartTick=1, WarningTick=11, BreachTick=41, Tick=51,
                                                WithdrewGun=withdraw, CasualtyTicks=30 if withdraw else 0)))
                spans.append(span(name, 10, 1000))
                if withdraw:
                    spans.append(span(name + "/unwithdrawn-casualty", 30, 3000))
                spans.append(span(name + "/withdraw-and-repair", 40, 4000))
        full = metric(bridge, spans)
        verify_control_members(bridge, observations, full)
        parts = checkout.partition_gameplay_timing(bridge, owners, full)
        self.assertEqual([r["LiveTicks"] for r in parts.values()], [50, 50, 50, 80])
        self.assertEqual([r["LiveUs"] for r in parts.values()], [5000, 5000, 5000, 8000])
        self.assertEqual(sum(r["SetupTicks"] for r in parts.values()), 13)
        for invalid in (spans[:-2] + spans[-1:], spans[:-1] + spans[-2:],
                        spans[:-2] + [dict(spans[-2], LiveTicks=31), spans[-1]]):
            with self.assertRaises(ValueError):
                verify_control_members(bridge, observations, metric(bridge, invalid))
        observations[-1][1]["WithdrewGun"] = False
        with self.assertRaises(ValueError):
            verify_control_members(bridge, observations, full)

    def test_carrying_preserves_hulls_and_direct_boundaries(self):
        catalogue = checkout.record(Path(checkout.__file__).with_name("checkout_inventory.json"))
        root = "case:public/BOARD_LIBRARY/DuelChecks.CarryingChecks"
        review = checkout.inventory(catalogue, catalogue["inventory"])[3]
        carrying = {r["predicate"]: r for r in review["caseBindings"] if r["root"] == root}
        self.assertEqual(len(carrying), 55)
        self.assertEqual(sum(c["classification"] == "eligible-candidate" for c in carrying.values()), 32)
        for name, row in carrying.items():
            self.assertEqual(row["selector"], "BOARD_LIBRARY." + name)
            self.assertEqual(row["execution"], "not-selected")
        for name in ("carrying.loaded-thimble", "carrying.C.hull.Ferry", "carrying.W.field-relief"):
            self.assertEqual(carrying[name]["classification"], "short-direct")
        for name in ("carrying.C.hull.Worker", "carrying.W.hull.Patrol", "carrying.C.throughput"):
            self.assertEqual(carrying[name]["classification"], "eligible-candidate")
        bad = deepcopy(catalogue)
        admitted = next(r for r in bad["reviewedGameplayDue"]["unbound"] if r[0] == root)
        admitted[1][0], admitted[2][0] = admitted[2][0], admitted[1][0]
        with self.assertRaisesRegex(ValueError, "Carrying case"):
            checkout.inventory(bad, bad["inventory"])

    def test_board_library_preserves_original_and_supplemental_cases(self):
        catalogue = checkout.record(Path(checkout.__file__).with_name("checkout_inventory.json"))
        root = "case:public/BOARD_LIBRARY/DuelChecks.BoardLibraryChecks"
        _, _, _, review = checkout.inventory(catalogue, catalogue["inventory"])
        rows = {row["predicate"]: row for row in review["caseBindings"] if row["root"] == root}
        self.assertEqual(set(rows), {
            "private-deposit-geometry", "occupied-deposit", "private-travel", "deposit-activation", "survey-records",
            "fresh-coast.inlet-1C", "fresh-coast.seed--2147483648W", "fresh-coast.seed--2147483648C",
            "fresh-coast.seed--76039W", "fresh-coast.seed--76039C", "fresh-coast.seed-2147483647W",
            "fresh-coast.seed-2147483647C", "saved-boards",
        })
        self.assertEqual({name for name, row in rows.items() if row["classification"] == "eligible-candidate"},
                         {"deposit-activation"})
        self.assertEqual({name: row["selector"] for name, row in rows.items()},
                         {name: "BOARD_LIBRARY." + name for name in rows})
        self.assertTrue(all(row["execution"] == "not-selected" for row in rows.values()))
        bad = deepcopy(catalogue)
        bad["managedProbeChildren"]["DuelChecks.BoardLibraryChecks"].remove("occupied-crew")
        with self.assertRaisesRegex(ValueError, "Board Library case"):
            checkout.inventory(bad, bad["inventory"])
        bad = deepcopy(catalogue)
        due = bad["reviewedGameplayDue"]
        board = next(row for row in due["unbound"] if row[0] == root)
        board[1].append(board[2].pop())
        due["eligibleCandidates"] += 1
        due["shortDirect"] -= 1
        with self.assertRaisesRegex(ValueError, "Board Library case"):
            checkout.inventory(bad, bad["inventory"])

    def test_existing_direct_selectors_preserve_frozen_predicates(self):
        catalogue = checkout.record(Path(checkout.__file__).with_name("checkout_inventory.json"))
        _, _, _, review = checkout.inventory(catalogue, catalogue["inventory"])
        cases = {(row["root"].removeprefix("case:public/"), row["predicate"]): row
                 for row in review["caseBindings"]}
        for root, predicate, selector in (
                ("SCENARIOS/DuelChecks.RecordedCrossings", "CrossingFirst", "SCENARIOS.DuelChecks.CrossingFirst"),
                ("SCENARIOS/DuelChecks.RecordedCrossings", "CrossingSecond", "SCENARIOS.DuelChecks.CrossingSecond"),
                ("FRONTIER/DuelChecks.FrontierArea", "FrontierClaims/68231/wide", "FRONTIER.DuelChecks.FrontierArea68231Wide"),
                ("FRONTIER/DuelChecks.FrontierArea", "FrontierClaims/68231/compact", "FRONTIER.DuelChecks.FrontierArea68231Compact"),
                ("FRONTIER/DuelChecks.FrontierArea", "FrontierClaims/615/wide", "FRONTIER.DuelChecks.FrontierArea615Wide"),
                ("FRONTIER/DuelChecks.FrontierArea", "FrontierClaims/615/compact", "FRONTIER.DuelChecks.FrontierArea615Compact"),
                ("REACH/DuelChecks.ReachChecks", "ReachOrders/0", "REACH.DuelChecks.ReachOrdersFirst"),
                ("REACH/DuelChecks.ReachChecks", "ReachOrders/1", "REACH.DuelChecks.ReachOrdersSecond"),
                ("SITING/DuelChecks.SiteTrial", "FreeSites/FreeReservations/0", "SITING.DuelChecks.SiteTrial.FreeReservations.0"),
                ("SITING/DuelChecks.SiteTrial", "FreeSites/FreeReservations/1", "SITING.DuelChecks.SiteTrial.FreeReservations.1"),
                ("SITING/DuelChecks.SiteTrial", "FreeSites/FreeMemory/0", "SITING.DuelChecks.SiteTrial.FreeMemory.0"),
                ("SITING/DuelChecks.SiteTrial", "FreeSites/FreeMemory/1", "SITING.DuelChecks.SiteTrial.FreeMemory.1"),
                ("RIDGE_ROLES/DuelChecks.TacticalIntegration", "TacticalCrew", "RIDGE_ROLES.DuelChecks.TacticalCrew"),
        ):
            with self.subTest(selector=selector):
                row = cases[root, predicate]
                self.assertEqual((row["selector"], row["execution"]), (selector, "not-selected"))
                self.assertNotIn("assertedWith", row)
        self.assertEqual(cases["SITING/DuelChecks.SiteTrial", "FreeSupply/0"]["selector"],
                         "SITING.DuelChecks.SiteTrial.FreeSupply")
        self.assertEqual(cases["SITING/DuelChecks.SiteTrial", "FreeBankChecks/CompetingLandings/0"]["assertedWith"],
                         "SITING.DuelChecks.SiteTrial.FreeBankChecks")
        tactical = "RIDGE_ROLES/DuelChecks.TacticalIntegration"
        for outcome in ("lethal", "survives"):
            volley = cases[tactical, "TacticalVolley/" + outcome]
            self.assertEqual((volley["selector"], volley["execution"]),
                             ("RIDGE_ROLES.DuelChecks.TacticalVolley", "not-selected"))
            self.assertNotIn("assertedWith", volley)
        substituted = deepcopy(catalogue)
        lethal = next(row for row in substituted["reviewedGameplayDue"]["childSelectors"]
                      if row[:2] == ["case:public/" + tactical, "TacticalVolley/lethal"])
        lethal[2] = "RIDGE_ROLES.DuelChecks.TacticalCrests"
        with self.assertRaisesRegex(ValueError, "misbound reviewed gameplay case selector"):
            checkout.inventory(substituted, catalogue["inventory"])

        bindings = catalogue["reviewedGameplayDue"]["childSelectors"]
        first, second = [index for index, (root, _, _) in enumerate(bindings)
                         if root == "case:public/SCENARIOS/DuelChecks.RecordedCrossings"]
        for operation in ("omit binding", "duplicate binding", "swap two real selectors",
                          "omit selector from dispatch", "duplicate selector in dispatch"):
            with self.subTest(operation=operation):
                bad = deepcopy(catalogue)
                rows = bad["reviewedGameplayDue"]["childSelectors"]
                dispatch = bad["managedProbeChildren"]["DuelChecks.RecordedCrossings"]
                match operation:
                    case "omit binding": del rows[first]
                    case "duplicate binding": rows.append(rows[first].copy())
                    case "swap two real selectors": rows[first][2], rows[second][2] = rows[second][2], rows[first][2]
                    case "omit selector from dispatch": dispatch.remove("DuelChecks.CrossingFirst")
                    case "duplicate selector in dispatch": dispatch.append("DuelChecks.CrossingFirst")
                with self.assertRaisesRegex(ValueError, "reviewed gameplay case selector|direct gameplay selector"):
                    checkout.inventory(bad, catalogue["inventory"])

    def test_grouped_probe_cannot_claim_another_owners_result_or_time(self):
        catalogue = checkout.record(Path(checkout.__file__).with_name("checkout_inventory.json"))
        ticket = "RIDGE_SCENARIOS.DuelChecks.GuardScreen"
        cases = checkout.inventory(catalogue, catalogue["inventory"])[3]
        grouped = [c for c in cases["caseBindings"] if c["selector"] == ticket]
        self.assertEqual(len(grouped), 8)
        children = [f"GuardScreen/{name}/seat-{seat}" for seat in (0, 1)
                    for name in ("screen-hold", "screen-armed-only", "CounterVolley", "DepotRaid")]
        self.assertCountEqual([c["predicate"] for c in grouped], children)
        result = dict(status="passed", verifiedChildren=children,
                      timing=dict(CaseId=ticket, Passed=True, LiveTicks=300, LiveUs=1000))
        execution = {"RIDGE_SCENARIOS": {"cases": {ticket: result}}}
        checkout.bind_case_execution(grouped, set(), execution)
        checkout.account_gameplay_timing(cases, execution)
        self.assertEqual(cases["timingCoverage"]["allAtOrAboveThreshold"], 0)
        self.assertTrue(all(c["execution"] == "passed" for c in grouped))
        coupled = [c for c in cases["caseBindings"] if c.get("assertedWith") == checkout.DOCK_ORDERS]
        self.assertCountEqual([c["predicate"] for c in coupled],
                              ["dock/parallel-production/W-seat-1", "dock/parallel-production/C-seat-0"])
        self.assertEqual(sum(c["selector"] == checkout.DOCK_ORDERS for c in cases["caseBindings"]), 6)
        grouped[0]["selector"] = None
        grouped[0]["assertedWith"] = "RIDGE_SCENARIOS.DuelChecks.TrainingChecks"
        with self.assertRaisesRegex(ValueError, "owner of the coupled assertion"):
            checkout.account_gameplay_timing(cases, execution)
        catalogue["managedProbeChildren"]["DuelChecks.RidgeFocus"].remove("DuelChecks.GuardScreen")
        with self.assertRaises(ValueError):
            checkout.inventory(catalogue, catalogue["inventory"])

    def test_managed_case_contract_survives_provider_dispatch(self):
        catalogue = checkout.record(Path(checkout.__file__).with_name("checkout_inventory.json"))
        seeds = (2084856628, 1408601680, 2134721695, 1801307233)
        owner = "RECORDED_PAIR"
        def ticket(name, evidence=False):
            return dict(suite=owner, key=owner+"."+name, resource="native",
                        privateHost=True, hostEvidence=evidence)
        rounds = ticket("RecordedRounds", True)
        pair = [ticket(f"Admission.{seed}") for seed in seeds] + [rounds]
        self.assertEqual(checkout.verify_pair_tickets(catalogue, pair[::-1]),
                         (rounds["key"], {"completed": 3, "failed": 1}))
        for bad in (pair[1:], pair[:-1], [pair[1], *pair[1:]], [ticket("Admission.19"), *pair[1:]],
                    [*pair[:-1], dict(rounds, hostEvidence=False)], [dict(pair[0], privateHost=False), *pair[1:]]):
            with self.assertRaisesRegex(ValueError, "paired host ticket"):
                checkout.verify_pair_tickets(catalogue, bad)
        self.check_frontier_host_tickets(catalogue)
        self.check_role_coast_tickets(catalogue)
        items = catalogue["inventory"]
        # Check both inventories whichever one is tracked. The tracked one must match exactly.
        original, emitted = partition_states(catalogue)
        partitioned = catalogue == emitted
        self.assertTrue(partitioned or catalogue == original, "Unreviewed compiler partition inventory")
        verify_partition_source(checkout.ROOT, catalogue)
        reports = []
        for state, exact, unbound in ((original, 1342, 35), (emitted, 1376, 0)):
            _, _, _, report = checkout.inventory(state, items)
            self.assertEqual((report["reviewed"], report["eligibleCandidates"], report["shortDirect"]),
                             (1724, 1142, 582))
            self.assertEqual((report["exactSelectorAndPredicates"], report["wholeSelectorOnly"],
                              report["unboundChildren"], report["allDueResolved"]), (exact, 0, unbound, False))
            self.assertEqual(report["coupledAssertionBindings"], 348 if state is emitted else 347)
            reports.append(report)
        reviewed = reports[partitioned]
        self.check_partitioned_originals(emitted, items, *reports)
        self.check_coast_expedition_bindings(catalogue, items, reviewed)
        self.check_role_survey_review_counts_each_paired_deployment_once(catalogue, reviewed)
        # The canonical name is independently derived from the frozen predicate.
        # Neither paired inventory edits nor two same-owner delegates can swap it.
        root = "case:public/RIDGE_SCENARIOS/DuelChecks.RidgeFocus"
        predicates = ["FieldDecisions/ScoutApproach/seat-0", "FieldDecisions/MobileService/seat-0",
                      "FieldDecisions/ScoutApproach/seat-1", "FieldDecisions/MobileService/seat-1"]
        parent = "DuelChecks.FieldDecisions"
        rows = [[root, name, checkout.compiler_partition_suffix(root, name), parent] for name in predicates]
        generated = deepcopy(original)
        generated["reviewedGameplayDue"]["compilerPartitions"] = rows
        children = generated["managedProbeChildren"]["DuelChecks.RidgeFocus"]
        children.remove(parent)
        children.extend(row[2] for row in rows)
        generated["reviewedGameplayDue"]["childSelectors"].extend(
            [row[0], row[1], "RIDGE_SCENARIOS." + row[2]] for row in rows)
        _, _, _, same = checkout.inventory(generated, items)
        self.assertEqual(same["exactSelectorAndPredicates"], 1342 + 4)
        swapped = deepcopy(rows)
        swapped[0][2], swapped[1][2] = swapped[1][2], swapped[0][2]
        # Swap the public reviewed child table too; it must still fail.
        for row in generated["reviewedGameplayDue"]["childSelectors"]:
            if row[0] == root and row[1] in predicates[:2]:
                row[2] = "RIDGE_SCENARIOS." + swapped[predicates.index(row[1])][2]
        for bad in (rows[:1], rows + [rows[0]], swapped, [rows[0][:3]+["DuelChecks.WrongOwner"], *rows[1:]]):
            generated["reviewedGameplayDue"]["compilerPartitions"] = bad
            with self.assertRaisesRegex(ValueError, "compiler partition"):
                checkout.inventory(generated, items)
        # A whole-suite pass has no per-predicate timing. Both restored and
        # procedural cases remain due until their own invocation is bound.
        leaves = {(case["root"], case["predicate"]):case for case in reviewed["caseBindings"]}
        for root, name, ticket in (
            ("RIDGE_SCENARIOS/DuelChecks.RidgeFocus", "DuelChecks.CrewChecks", "RIDGE_SCENARIOS.DuelChecks.CrewChecks"),
            ("SCENARIOS/DuelChecks.RecordingChecks", "RecordingChecks", "SCENARIOS.DuelChecks.RecordingChecks"),
            ("RIDGE_OPENINGS/DuelChecks.FactionOpponent", "Guided/FarShore", "RIDGE_OPENINGS.DuelChecks.FactionOpponent.Guided.FarShore"),
            ("SCENARIOS/DuelChecks.RecordingChecks", "ControllerHistory/normal", "SCENARIOS.DuelChecks.ControllerHistory"),
        ):
            self.assertEqual(leaves["case:public/" + root, name]["selector"], ticket)
        continuation = "case:public/SCENARIOS/DuelChecks.MatchStateChecks"
        for name, branch in (("watch", "Watch"), ("solo", "Solo"), ("compact", "Compact"), ("held-out", "HeldOut")):
            self.assertEqual(leaves[continuation, name]["selector"], f"SCENARIOS.DuelChecks.MatchStateChecks.{branch}")
        actor = "case:public/SCENARIOS/DuelChecks.ActorStateChecks"
        for name, branch in (("packed-workshop", "Freight"), ("SavedActorCapacityChecks/ferry-ramp-and-loss", "Ferry"),
                             ("SavedActorAdmissionChecks/shelter-evacuate", "LandAdmission")):
            self.assertEqual(leaves[actor, name]["selector"], f"SCENARIOS.DuelChecks.ActorStateChecks.{branch}")
        paid_ticket = leaves[checkout.LAND_PAID_TICKET]
        self.assertIsNone(paid_ticket["selector"])
        self.assertEqual((paid_ticket["assertedWith"], paid_ticket["execution"]), (checkout.LAND_ADMISSION, "not-selected"))
        drill = [row for (root, _), row in leaves.items() if root == "case:public/DRILL/Managed"]
        self.assertEqual(len(drill), 25)
        self.assertIn("InterruptedDetour", {row["predicate"] for row in drill})
        self.assertTrue(all(row["execution"] == "not-selected" for row in drill))
        self.assertEqual({row["predicate"] for row in drill if row.get("assertedWith") == "DRILL.Managed"},
                         {"Warning", "Reversal"})
        self.assertEqual(sum(row["selector"] == "DRILL.Managed" for row in drill), 23)
        for provider, ticket, children in (
                ("RIDGE_SCENARIOS", "RIDGE_SCENARIOS.DuelChecks.TrainingChecks",
                 ["TrainingChecks/seat-0", "TrainingChecks/seat-1"]),
                ("REACH", "REACH.DuelChecks.CommandService", list(checkout.REACH_COUPLED["REACH.DuelChecks.CommandService"])),
                ("DRILL", "DRILL.Managed", list(checkout.DRILL_MANAGED_CHILDREN)),
                ("ARCHIVE_ASYNC", "ARCHIVE_ASYNC.DuelChecks.ArchiveAsyncChecks", ["held-writer-terminal"]),
                ("WATCH_PRESSURE", "WATCH_PRESSURE.DuelChecks.WatchPressure",
                 ["first-contact/FarShore", "first-contact/Custodians", "SharedWatchRows",
                  "HeldVolleys/stock", "HeldVolleys/installed-reserve"])):
            run = dict(status="passed", verifiedChildren=children)
            sample = deepcopy(reviewed)
            execution = {provider: dict(cases={ticket: run})}
            selected = [c for c in sample["caseBindings"] if c["selector"] == ticket]
            checkout.bind_case_execution(selected, set(), execution)
            checkout.account_gameplay_timing(sample, execution)
            passed = [r for r in sample["caseBindings"] if r["execution"] == "passed"]
            self.assertEqual({r["predicate"] for r in passed}, set(children))
            for row in passed:
                if row["selector"] == ticket:
                    self.assertEqual(row["timing"]["disposition"], "missing-timing")
                else:
                    self.assertEqual(row["timing"], dict(disposition="coupled-assertion", selector=ticket))
            for invalid in (None, children[:-1], children + children[:1], children[:-1] + ["Unknown"]):
                run["verifiedChildren"] = invalid
                with self.assertRaisesRegex(ValueError, "verified (child|world) observations"):
                    checkout.account_gameplay_timing(deepcopy(reviewed), execution)
        case = leaves["case:public/RIDGE_ROLES/DuelChecks.RaidRecovery", "RaidBank/FarShore/seat-0"]
        self.assertEqual(case["selector"], "RIDGE_ROLES.DuelChecks.RaidRecovery")
        self.assertEqual(case["execution"], "not-selected")
        self.assertEqual(case["timing"], {"disposition": "no-current-evidence"})
        # Even if discovery and the worker both omit the same case the checkout must refuse.
        # A generated ticket reports the aggregate that owns its assertion.
        due = catalogue["reviewedGameplayDue"]
        ticket_owners = {suffix: parent for rows in ("compilerPartitions", "compilerPartitionLive")
                         for _, _, suffix, parent in due.get(rows, ())}
        passage = "DuelChecks.PassageChecks"
        ticket_owners.update((child, passage) for child in catalogue["managedProbeChildren"]["DuelChecks.RidgeFocus"]
                             if child.startswith(passage + "."))
        for provider, samples in {
            "RIDGE_SCENARIOS": ("NetworkChecks.DeadPosition", "DuelChecks.CrewChecks", "RetakeChecks.RETAKE_PRESSURE"),
            "RIDGE_MANAGED": ("DuelChecks.WatchParity", "DuelChecks.MagazineChecks", "RetakeChecks.RETAKE_PRESSURE"),
            "RIDGE_ROLES": ("DuelChecks.Endings.LastGuardRound.Miss", "DuelChecks.Endings.LastDelivery.0",
                            "DuelChecks.Endings.IsolatedVessels.1", "DuelChecks.Endings.TerminalVolley",
                            "DuelChecks.TacticalTargets", "DuelChecks.TacticalCrew", "DuelChecks.TacticalVolley",
                            "DuelChecks.TacticalDetourFirstFog", "DuelChecks.TacticalDetourFirstOpen",
                            "DuelChecks.TacticalDetourSecondFog", "DuelChecks.TacticalDetourSecondOpen",
                            "DuelChecks.TacticalBlockedSecondFog", "DuelChecks.TacticalBlockedSecondOpen",
                            "DuelChecks.CrossingFirst", "DuelChecks.CrossingSecond",
                            "DuelChecks.EscortBoundaryConvoy",
                            "DuelChecks.EscortBoundaryFirstFog", "DuelChecks.EscortBoundaryFirstOpen",
                            "DuelChecks.EscortBoundaryUnsafe", "DuelChecks.EscortBoundaryRejoin",
                            "DuelChecks.EscortBoundaryEntrance",
                            "DuelChecks.FerryBoardingEarly", "DuelChecks.FerryBoardingLate",
                            "DuelChecks.DecisionOrder", "DuelChecks.RaidRecovery",
                            "DuelChecks.BridgeNavigationPaid0", "DuelChecks.BridgeNavigationPaid1",
                            "DuelChecks.BridgeNavigationIncomplete", "DuelChecks.BridgeNavigationDetachedDetour",
                            "DuelChecks.ScoutOrders.PrivateLanding", "DuelChecks.ScoutOrders.BlockedLanding.0",
                            "DuelChecks.ScoutOrders.Remembered.1", "DuelChecks.ScoutOrders.LegacyRemembered.0",
                            "mine-worker", "industrial-west-blocked-sifter",
                            "industrial-east-sifter", "industrial-standing-thimble", "industrial-lethal-arrival",
                            "industrial-east-standing-thimble", "industrial-east-lethal-arrival"),
            "SCENARIOS": ("Scenario.SituationChecks", "DuelChecks.PendingGestureChecks",
                          "DuelChecks.MatchStateChecks.Watch", "DuelChecks.MatchStateChecks.Integrity",
                          "DuelChecks.ActorStateChecks.Freight", "DuelChecks.ActorStateChecks.LandAdmission",
                          "DuelChecks.CrossingFirst", "DuelChecks.CrossingSecond",
                          "DuelChecks.QueuedIntentBoundary", "DuelChecks.RecordingChecks",
                          "DuelChecks.PowerCut.Kiln.1", "DuelChecks.FactionDenial.Fast.0",
                          "DuelChecks.BayTraffic.Procession.0"),
            "ESTUARY": ("DuelChecks.CoastChecks", "DuelChecks.WoodlandSurveys", "DuelChecks.WoodlandChecks",
                        "DuelChecks.WorkerClearing",
                        "DuelChecks.DockOrders", "DuelChecks.PlacementSelection", "DuelChecks.FleetChecks",
                        "DuelChecks.HullPriority", "DuelChecks.EstuaryHarvest", "DuelChecks.PortDenial",
                        "DuelChecks.BeachConvoy", "DuelChecks.EstuaryAI", "DuelChecks.RidgeAdminV2"),
            "RIDGE_OPENINGS": ("DuelChecks.FactionOpponent.Denial", "DuelChecks.FactionOpponent.Guided.FarShore",
                               "FerryRecovery.0", "FerryRecovery.1", "DetachedRamp", "AutonomousExpedition"),
            "COAST_EXPEDITION": ("FerryRecovery.0", "FerryRecovery.1", "DetachedRamp", "AutonomousExpedition"),
            "RETAKE": ("RetakeChecks.CONTEST_SECOND", "RetakeChecks.RETAKE_RACE", "RetakeChecks.RETAKE_PRESSURE",
                       "RetakeChecks.REFIT_FIRST_INTERRUPTED", "RetakeChecks.REFIT_SECOND_COMMITTED"),
        }.items():
            jobs = [dict(suite=suite, key=f"{suite}.{name}", owner=ticket_owners.get(name, owner))
                    for _, suite, owner, *_ in catalogue["managedRoutes"]
                    if suite == provider for name in
                    ([owner] if (provider, owner) in {("RIDGE_MANAGED", "DuelChecks.ReachChecks"),
                                                     ("RIDGE_MANAGED", "DuelChecks.FrontierArea"),
                                                     ("ESTUARY", "DuelChecks.RidgeAdminV2")}
                     else catalogue["managedProbeChildren"].get(owner, [owner]))]
            # Sixteen Passage tickets replace one shared probe. Compiler partitions
            # add eight more Focus calls and twenty-one Landmark calls.
            counts = {"RIDGE_SCENARIOS": (99, 107), "RIDGE_MANAGED": (131, 139), "RIDGE_ROLES": (107, 128)}
            if provider in counts:
                self.assertEqual(len(jobs), counts[provider][partitioned])
                parent = "DuelChecks.TacticalIntegration" if provider == "RIDGE_ROLES" else "DuelChecks.RidgeFocus"
                children = catalogue["managedProbeChildren"][parent]
                if provider == "RIDGE_ROLES":
                    for suffix in ("Broadside.2", "Sweep.0.Worker", "Sweep.0.Hall.extra"):
                        bad = "DuelChecks.TacticalTargets." + suffix
                        damaged = deepcopy(catalogue)
                        damaged["managedProbeChildren"][parent].append(bad)
                        also_bad = [*jobs, dict(suite=provider, key=f"{provider}.{bad}")]
                        with self.assertRaisesRegex(ValueError, "invalid probe expansion"):
                            checkout.scenario.verify_recorded_cases(also_bad, damaged, provider)
                for bad in ([], children[:-1], children + [children[0]], children + [parent],
                            children + ["DuelChecks.WatchParity"], children + [None]):
                    damaged = deepcopy(catalogue)
                    damaged["managedProbeChildren"][parent] = bad
                    with self.assertRaisesRegex(ValueError, "Recorded scenario cases|Missing exact compiler-owned child"):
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
        self.check_reviewed_nested_aliases(catalogue, items, reviewed)
        self.check_reviewed_probe_variants(catalogue, items)
        self.check_reviewed_active_roster(catalogue, items, reviewed)
        self.check_reviewed_roster_outcomes(catalogue, items)
        self.check_contention_evidence(catalogue)

    def check_partitioned_originals(self, emitted, items, before, after):
        """Verify the original split plus four independently timed freight worlds."""
        was, now = ({(row["root"], row["predicate"]): row for row in report["caseBindings"]} for report in (before, after))
        bound = {(root, name): selector for root, name, selector in emitted["reviewedGameplayDue"]["childSelectors"][:30]}
        self.assertEqual(bound.keys(), {(root, name) for root, _, names in PARTITIONS for name in names})
        self.assertEqual(list(now), list(was))
        self.assertEqual({key: row["classification"] for key, row in now.items()},
                         {key: row["classification"] for key, row in was.items()})
        freight = {(LANDMARK_ROOT, name): f"RIDGE_ROLES.{LANDMARKS}.Live.FreightProfiles"
                   for name in LIVE_CALLS["FreightProfiles"]}
        self.assertEqual({key: row["selector"] for key, row in now.items() if row["selector"] != was[key]["selector"]},
                         bound | freight)
        retained = {(LANDMARK_ROOT, name): f"RIDGE_ROLES.{LANDMARKS}.Live.{method}"
                    for method, predicates in LIVE_CALLS.items() for name in predicates}
        unchanged = was.keys() - bound.keys() - retained.keys()
        self.assertEqual({key: now[key] for key in unchanged}, {key: was[key] for key in unchanged})
        for key, ticket in retained.items():
            self.assertEqual((was[key]["selector"], was[key]["execution"]), (None, "unbound"))
            if key in freight:
                self.assertEqual((now[key]["selector"], now[key]["execution"]), (ticket, "not-selected"))
                self.assertNotIn("assertedWith", now[key])
                self.assertEqual(was[key]["timing"], {"disposition": "unbound"})
                self.assertEqual(now[key]["timing"], {"disposition": "no-current-evidence"})
                continue
            self.assertEqual((now[key]["selector"], now[key]["execution"], now[key]["assertedWith"]),
                             (None, "not-selected", ticket))
            self.assertEqual(was[key]["timing"], {"disposition": "unbound"})
            self.assertEqual(now[key]["timing"], {"disposition": "coupled-assertion", "selector": ticket})
        for key in ("aliases", "reviewedRoots", "supplemental"):
            self.assertEqual(after[key], before[key])
        self.assertCountEqual(after["dispatchCoverage"]["routes"][LANDMARK_ROOT]["cataloguedSelectors"],
                              ["RIDGE_ROLES." + name for name in emitted["managedProbeChildren"][LANDMARKS]])
        route_owners = {root: owner for root, _, owner, *_ in emitted["managedRoutes"]}
        review = emitted["reviewedGameplayDue"]
        self.assertEqual(checkout.reviewed_probe_owners(review, route_owners), {
            **{selector: route_owners[root] for root, _, selector in review["childSelectors"][30:]},
            **{bound[root, name]: parent for root, parent, names in PARTITIONS for name in names},
            "SCENARIOS.DuelChecks.ControllerHistory": "DuelChecks.ControllerHistory",
            "SCENARIOS.DuelChecks.CapacityDecisions": "DuelChecks.CapacityDecisions"})
        # A frozen predicate may run as its own registered method, but the
        # method must still be in the same reviewed source and admission.
        for owner in ("DuelChecks.ControllerHistory", "DuelChecks.CapacityDecisions"):
            other = deepcopy(emitted)
            row, = (r for r in other["managedRoutes"] if r[1:3] == ["SCENARIOS", owner])
            row[3] = "Crossing/Tests/FactionOpponent.cs"
            with self.assertRaisesRegex(ValueError, "Unregistered reviewed gameplay selector"):
                checkout.reviewed_gameplay(other, {r[0]: r[4] for r in other["managedRoutes"]})
                checkout.managed_dispatch_coverage(other, other["inventory"], after["reviewedRoots"])

        # The checkout reads the generated calls before it accepts this inventory.
        plans = []
        for root, parent, names in PARTITIONS:
            calls = LIVE_CALLS if parent == LANDMARKS else {}
            family = parent.removeprefix("DuelChecks.")
            members = {*names, *(name for held in calls.values() for name in held)}
            leaves = []
            for name in names:
                method, *seat = name.removeprefix(family + "/").split("/")
                leaves.append(dict(predicate=name, selector=bound[root, name].split(".", 1)[1], method=method,
                                   args=[value.removeprefix("seat-") for value in seat]))
            plans.append(dict(parent=family, leaves=leaves, frozen=[name for key, name in was if key == root and name in members],
                              live=[dict(method=method, args=[], selector=f"{parent}.Live.{method}", predicates=held)
                                    for method, held in calls.items()]))
        freight, lift = (row[2] for row in emitted["reviewedGameplayDue"]["compilerPartitionLive"])
        path = self.root / "Crossing/Tests/GeneratedPreparationPartitions.cs"
        path.parent.mkdir(exist_ok=True)
        source = dispatcher_source(plans)
        path.write_text(source)
        verify_partition_source(self.root, emitted)
        for damaged in ("".join(line for line in source.splitlines(True) if freight not in line),
                        source.replace("ConcurrentLiftRestoreCheck()", "DestroyedLiftRestoreCheck()", 1),
                        source.replace("UnsafeFreightCheck()", "FreightProfiles()", 1)):
            self.assertNotEqual(damaged, source)
            path.write_text(damaged)
            with self.assertRaisesRegex(ValueError, "Generated dispatcher differs"):
                verify_partition_source(self.root, emitted)

        def live_row(method):
            return [LANDMARK_ROOT, method, f"{LANDMARKS}.Live.{method}", LANDMARKS]

        def swap(rows, first, second, column):
            rows[first][column], rows[second][column] = rows[second][column], rows[first][column]

        incomplete, unknown = "Incomplete compiler partition", "live compiler partition original"
        misbound, orphan = "misbound compiler partition", "no independent group"
        dispatch, binding = "compiler partition dispatch", "reviewed gameplay case selector"
        # Leaves and bindings start with the 10 Focus rows, then the 20 landmark rows.
        for label, pattern, change in (
                ("no live rows", incomplete, lambda d: d.live.clear()),
                ("missing live row", incomplete, lambda d: d.live.pop()),
                ("repeated live row", incomplete, lambda d: d.live.append(d.live[0])),
                ("live and independent", incomplete, lambda d: d.live.append(live_row("UnsafeFreightCheck"))),
                ("renamed original", incomplete, lambda d: d.frozen.__setitem__(3, "FreightProfile/Radiator/return")),
                ("missing original", "Missing or reclassified original control predicate", lambda d: d.frozen.pop(3)),
                ("unknown live row", unknown, lambda d: d.live.append(live_row("ShelterLift"))),
                ("partial live family", unknown, lambda d: d.live.__setitem__(0, live_row("FreightProfiles/Workshop"))),
                ("swapped live selectors", unknown, lambda d: swap(d.live, 0, 1, 2)),
                ("swapped live methods", unknown, lambda d: swap(d.live, 0, 1, 1)),
                ("foreign live root", orphan, lambda d: d.live[0].__setitem__(0, FOCUS_ROOT)),
                ("only live rows", orphan, lambda d: d.leaves.__delitem__(slice(10, None))),
                ("malformed live row", "Malformed live compiler partitions", lambda d: d.live[0].pop()),
                ("promoted live row", misbound, lambda d: d.leaves.append(d.live.pop())),
                ("missing leaf", incomplete, lambda d: d.leaves.pop()),
                ("repeated leaf", misbound, lambda d: d.leaves.append(d.leaves[-1])),
                ("swapped leaves", misbound, lambda d: swap(d.leaves, 10, 11, 2)),
                ("malformed leaf", "Malformed compiler partitions", lambda d: d.leaves[-1].pop()),
                ("undispatched live call", dispatch, lambda d: d.calls.remove(freight)),
                ("undispatched leaf", dispatch, lambda d: d.calls.pop()),
                ("repeated live call", dispatch, lambda d: d.calls.append(lift)),
                ("unknown live call", dispatch, lambda d: d.calls.append(LANDMARKS + ".Live.ShelterLift")),
                ("foreign child", dispatch, lambda d: d.calls.append("DuelChecks.ScoutReports")),
                ("reordered calls", dispatch, lambda d: d.calls.reverse()),
                ("missing leaf binding", binding, lambda d: d.bound.pop(10)),
                ("swapped leaf bindings", binding, lambda d: swap(d.bound, 10, 11, 2)),
                ("credited live predicate", binding, lambda d: d.bound.append(
                    [LANDMARK_ROOT, "ConcurrentLiftRestoreCheck", "RIDGE_ROLES." + lift])),
                ("credited live selector", binding, lambda d: d.bound[10].__setitem__(2, "RIDGE_ROLES." + lift))):
            damaged = deepcopy(emitted)
            due = damaged["reviewedGameplayDue"]
            change(SimpleNamespace(leaves=due["compilerPartitions"], live=due["compilerPartitionLive"],
                                   bound=due["childSelectors"], calls=damaged["managedProbeChildren"][LANDMARKS],
                                   frozen=next(names for root, names, _ in due["unbound"] if root == LANDMARK_ROOT)))
            with self.assertRaisesRegex(ValueError, pattern, msg=label):
                checkout.inventory(damaged, items)

    def check_frontier_host_tickets(self, catalogue):
        provider = "FRONTIER"
        host = "NetworkChecks.Frontier"
        area = "DuelChecks.FrontierArea"
        owners = {f"{area}{seed}{width}": area for seed in (68231, 615, 972, 25619)
                  for width in ("Wide", "Compact")}
        owners.update({name: name for name in (host, "DuelChecks.FrontierRoutes",
                                              "DuelChecks.WatchPressure", "DuelChecks.WatchParity")})
        jobs = [dict(suite=provider, key=f"{provider}.{name}", owner=owner, resource="native",
                     privateHost=True, hostEvidence=name == host) for name, owner in owners.items()]
        checkout.scenario.verify_recorded_cases(jobs[::-1], catalogue, provider)
        lifecycle, retained = checkout.verify_frontier_tickets(catalogue, jobs[::-1])
        self.assertEqual((lifecycle, retained), ("FRONTIER.NetworkChecks.Frontier", {"completed": 2}))
        for changed in (jobs[1:], [jobs[1], *jobs[1:]], [dict(jobs[0], owner=host), *jobs[1:]],
                        [dict(jobs[0], hostEvidence=True), *jobs[1:]],
                        [*jobs[:-4], dict(jobs[-4], hostEvidence=False), *jobs[-3:]]):
            with self.assertRaisesRegex(ValueError, "Frontier host ticket"):
                checkout.verify_frontier_tickets(catalogue, changed)
        missing_profile = deepcopy(catalogue)
        missing_profile["managedProbeChildren"][area].pop()
        with self.assertRaisesRegex(ValueError, "Frontier area profile"):
            checkout.verify_frontier_tickets(missing_profile, jobs)

        records = [f"HOST_EVIDENCE hosts-{'a' * 32}/host-{digit * 32}/completed/host-{digit * 32}.rcm {'A' * 64} 1"
                   for digit in ("1", "2")]
        log = self.folder / "frontier-outcome.log"

        def phase(fog):
            state = dict(Wire="DL46", Board="1324CDA8", Survey=817, Fog=fog, SiteTotal=99, FoundingSites=6,
                         DrySites=88, Seats=[
                             dict(Seat=i, Worker=4+i, ControlNode=8 if fog else 98, ControlObserved=not fog,
                                  ControlRemaining=-1 if fog else 80, ControlSurveyTick=-1 if fog else 31,
                                  Refused="Refused", UnassignedNode=-1, HomeNode=i, AssignedNode=i if fog else 7,
                                  Accepted="Accepted", Work="Gather", PickupBerth=True) for i in range(2)])
            return "frontier/pair-unfunded-" + ("fog" if fog else "clear"), state

        def check(rows, histories=records, prose=""):
            self.write_probe(log, checkout.FRONTIER_PAIR, rows, prose + "\n".join(histories) + "\n")
            checkout.verify_frontier_histories(log, retained, workspace.sha(log))

        outcomes = [phase(True), phase(False)]
        check(outcomes)
        check(outcomes, prose="PASS unrelated diagnostic changed\n")
        with self.assertRaises(ValueError):
            checkout.verify_frontier_histories(log, retained, "0" * 64)
        for histories in (records[:1], [records[0], records[0]], [records[0], records[1].replace("completed", "failed")]):
            with self.assertRaisesRegex(ValueError, "Frontier native histories"):
                check(outcomes, histories)
        for changed in (outcomes[:1], outcomes[::-1], outcomes * 2):
            with self.assertRaises(ValueError):
                check(changed)
        for phase_index, seat_index, field, value in (
                (1, None, "Survey", 919), (1, None, "Board", "0EFFAB12"), (0, None, "Wire", "XX77"),
                (0, 1, "Seat", 0), (0, 1, "ControlRemaining", 123), (0, 0, "ControlSurveyTick", 0),
                (0, 1, "Refused", "Accepted"), (1, 1, "ControlNode", 10), (1, 0, "AssignedNode", 0),
                (0, 0, "UnassignedNode", 1), (1, 1, "PickupBerth", False), (1, 0, "Accepted", "Refused")):
            changed = deepcopy(outcomes)
            state = changed[phase_index][1]
            target = state if seat_index is None else state["Seats"][seat_index]
            target[field] = value
            with self.assertRaises(ValueError):
                check(changed)

    def test_coast_opening_uses_exact_typed_observations(self):
        log = self.folder / "coast-opening.log"

        def row(name, survey=0xAC473D896657C6B3, **facts):
            return name, dict(Board=f"{(survey ^ (survey >> 32)) & 0xffffffff:08X}",
                              Survey=survey, **facts)

        def verify(case, rows, prose="", *, source=None, footer=""):
            selector = "COAST_OPENING." + case
            self.write_probe(log, selector, rows, prose, source="COAST_OPENING." + (source or case))
            if footer:
                with log.open("a") as output:
                    output.write(footer)
            return checkout.require_case_result(log, selector)

        def assertion_identity():
            assertions = []
            evidence, _, _ = checkout.scenario.case_log(log, assertions=assertions)
            return evidence["pass_lines"], assertions

        def altered(observation, **changes):
            name, facts = observation
            return name, dict(facts, **changes)

        placement = row("ordinary-side-face", Seat=0, District=38, Worker=3, Shoal=67,
                        RearPlacable=False, RearX=30, RearY=-125, X=45, Y=-125, FaceX=45, FaceY=-125)
        staged_placement = row("staged-side-face", Seat=0, Worker=3, Shoal=67, Found=False,
                               BeforeX=21, BeforeY=-125, AfterFoundX=21, AfterFoundY=-125,
                               X=45, Y=-125, FaceX=45, FaceY=-125)
        delivery = row("short-haul-delivery", Seat=0, Worker=3, Shoal=67, Ticket=3, Held=2821,
                       Collector=25, Delivered=6301, CreditBefore=40, CreditAfter=80, SurveyTick=5700,
                       Diversions=1, Staged=False)
        voyage = row("investment-delivery", Seat=0, Faction="FarShore", Dock=21, Skimmer=25, Node=67,
                     Paid=81, Launch=100, Pickup=112, Tick=130, Loaded=40, CargoAfter=0,
                     Delivered=40, AlloyDelta=40)
        boarding = row("investment-boarding", Seat=0, Faction="FarShore", Dock=21, Passenger=17,
                       Ferry=87, Ticket=7, Paid=103, Tick=121)
        hidden_loss = row("hidden-loss-matching-orders", Seat=0, Ferry=87, Passenger=17,
                          IntactPassenger=17, SameWalk=True, SameReport=True, CutClosed=True, IntactClosed=False)
        held = row("hidden-loss-held", Seat=0, Ferry=87, Passenger=17, Tick=121, RouteHeld=True)
        local = row("restored-local-boarding", Seat=0, Ferry=87, Passenger=17,
                    Tick=116, RestoreTick=105, CutClosed=True)
        uninterrupted = row("uninterrupted-boarding", Seat=0, Ferry=87, Passenger=17, Tick=114)
        shelf = row("wooded-work-faces", Seed=68231, Rich=False, Node=42,
                    Resolutions=["Unreachable"] * 5, BudgetProvedClosure=False, LocalClear=True)
        wet_route = row("covered-water-route", Seat=0, Seed=-1241888511 & 0x7fffffff, X=30, Y=-10,
                        OpenTrip=True, WetLaunch=True, CoveredNavigable=False, CoveredRoute=False, CoveredTrip=False)
        retained_ore = row("covered-resource-retained", Seat=0, Node=66, BeforeX=31, BeforeY=-10,
                           AfterX=31, AfterY=-10, SeatRefused=True, HostRefused=True)
        closed = row("paid-launch-covered-claim", Seat=0, Dock=21, Collector=25, Node=67, Remaining=500,
                     RemainingAfter=500, Claimed=-1, GatherAccepted=False, Delivered=40)
        hidden_stop = row("hidden-paid-departure", Seat=0, Node=67, Dock=21, Ferry=87, StockDebit=90,
                          KnownBefore=False, KnownAfter=False, BlocksSource=True, UsesNormalStop=True,
                          StopX=50, StopY=40)
        disclosed_stop = row("disclosed-paid-departure", Seat=0, Node=67, Dock=21, Ferry=87, StockDebit=90,
                             KnownBefore=True, KnownAfter=True, BlocksSource=False, UsesNormalStop=False,
                             StopX=50, StopY=60)
        regions = [dict(Region=0, Covered=4, Usable=False), dict(Region=1, Covered=1, Usable=True),
                   dict(Region=7, Covered=2, Usable=False)]
        retained = dict(Board="CA10FB3A", Survey=0xAC473D896657C6B3, Seed=116658273,
                        DepositRows="A" * 64, Factions=["FarShore", "Custodians"])
        compact = dict(Board="EB0A54D5", Survey=0x10000000FB0A54D5, Seed=249806689,
                       DepositRows="B" * 64, ApronLimit=-3250,
                       InLane=dict(Region=0, Node=57, ShoalX=-643000, ShoalY=-1347000,
                                   DockX=-640796, DockY=-1329500, Heading=2970),
                       Outside=dict(Region=1, DockX=906500, DockY=-1305758, Heading=331))
        expected_regions = patch("feature_evidence.covered_region_expectations",
                                 return_value=dict(schema=1, retained=retained, compact=compact))
        expected_regions.start()
        self.addCleanup(expected_regions.stop)
        refused = dict(Seed=compact["Seed"], DepositRows=compact["DepositRows"], Apron=-2600,
                       ApronLimit=compact["ApronLimit"], InLane=True, Open=True, Covered=True,
                       Service=True, Work=True, Fits=False, Launch=True, **compact["InLane"])
        lawful = dict(Seed=compact["Seed"], DepositRows=compact["DepositRows"], Apron=-3250,
                      ApronLimit=compact["ApronLimit"], InLane=False, Service=True, Work=True,
                      Fits=True, Launch=True, **compact["Outside"])
        covered_regions = (
            row("covered-region-seat-0", Seat=0, Seed=116658273, DepositRows="A" * 64,
                Faction="FarShore", Regions=regions),
            row("covered-region-seat-1", Seat=1, Seed=116658273, DepositRows="A" * 64,
                Faction="Custodians", Regions=regions),
            row("covered-region-illegal-seat-1", compact["Survey"], Seat=1, **refused),
            row("covered-region-illegal-seat-0", compact["Survey"], Seat=0, **refused),
            row("covered-region-valid-outside", compact["Survey"], Seat=1, **lawful),
        )
        cases = {
            "WoodedShelf": (shelf, row("woodland-removal-contrast", Node=42, ClearedClosed=False, OccupiedClosed=True),
                            row("rich-wooded-work-faces", 0x01023456789ABCDE, Seed=68231, Rich=True, Node=33,
                                Resolutions=["Unreachable"] * 5, BudgetProvedClosure=False, LocalClear=True)),
            "Apron": (row("apron-open-decks", Seed=615, Compact=True, OpenDecks=1),
                      row("apron-detached-approach", 0x01023456789ABCDE, Seat=1, Seed=615, Compact=False,
                          Worker=3, LocalClosed=False, BudgetProvedClosure=False, InlandRoute=False)),
            "CoveredShoal": (wet_route, retained_ore),
            "ClosedShortLane": (closed,),
            "CoveredRegion": covered_regions,
            "ShortHaulHiddenDeparture": (hidden_stop, disclosed_stop),
            "ShortHaul": (placement, delivery),
            "ShortHaulStaged": (staged_placement, altered(delivery, Staged=True)),
            "AlternateFerryPickup": (hidden_loss, held, local),
            "CoastInvestment.0": (boarding, voyage),
            "CoastInvestment.1": (altered(voyage, Seat=1, Faction="Custodians"),),
        }
        for case, seed, compact, seat, detached, pads in (
            ("OffChart.Detached615", 615, True, 1, True, (3, 14)),
            ("OffChart.Detached615Wide", 615, False, 1, True, (14, 34)),
            ("OffChart.Mainland68231.0", 68231, True, 0, False, (34, 0)),
            ("OffChart.Mainland68231.1", 68231, True, 1, False, (14, 34)),
            ("OffChart.Mainland0.1", 0, True, 1, False, (3, 36)),
        ):
            cases[case] = (row("off-chart-paid-dock", Seed=seed, Compact=compact, Seat=seat, Detached=detached,
                              Dock=21, RemainingBuild=0, Tick=743, WestPad=pads[0], EastPad=pads[1]),)

        for case, rows in cases.items():
            with self.subTest(case=case):
                verify(case, rows)
                expected_identity = assertion_identity()
                verify(case, rows, "PASS entirely rewritten prose\n", footer="PASS rewritten footer\n")
                self.assertEqual(assertion_identity(), expected_identity)
                for bad in (rows[1:], (*rows, rows[-1]), (("wrong-name", rows[0][1]), *rows[1:])):
                    with self.assertRaises(ValueError):
                        verify(case, bad, "PASS family execution\n", footer="PASS all requested checks\n")
                with self.assertRaises(ValueError):
                    verify(case, rows, source="OtherCase")
        legacy = "PASS legacy witness\nFAMILY LEGACY.Unmigrated passed elapsed_us=0\n"
        verify("CoveredRegion", covered_regions)
        typed = log.read_text()
        count, expected_typed = assertion_identity()
        self.assertEqual(count, 1)
        log.write_text(legacy + typed + "PASS summary after typed result\n")
        self.assertEqual(assertion_identity(), (2, ["PASS legacy witness", *expected_typed]))
        log.write_text(typed + legacy)
        self.assertEqual(assertion_identity(), (2, [*expected_typed, "PASS legacy witness"]))
        verify("AlternateFerryPickup", (hidden_loss, uninterrupted))
        equivalent_regions = [dict(regions[0], Covered=6), *regions[1:]]
        verify("CoveredRegion", (altered(covered_regions[0], Regions=equivalent_regions), *covered_regions[1:]))

        for bad_regions in ([dict(regions[0], Usable=True), *regions[1:]],
                            [regions[0], regions[2]], [*regions, regions[2]],
                            [dict(regions[0], Region=False), *regions[1:]],
                            [dict(regions[0], Covered=-1), *regions[1:]],
                            [regions[0], regions[2], regions[1]],
                            [{"Region": 0, "Covered": 4}, *regions[1:]]):
            with self.subTest(regions=bad_regions), self.assertRaises(ValueError):
                verify("CoveredRegion", (altered(covered_regions[0], Regions=bad_regions), *covered_regions[1:]))

        for index, fields in (
            (0, dict(Faction="Custodians")), (0, dict(Regions=regions[:2])),
            (1, dict(Seed=249806689)), (1, dict(DepositRows="C" * 64)),
            (2, dict(Fits=True)), (2, dict(Covered=False)), (2, dict(Launch=False)),
            (2, dict(ShoalX=0)), (2, dict(Apron=-3250)), (2, dict(Apron=-2599)),
            (3, dict(Heading=331)), (3, dict(Seat=1)),
            (4, dict(InLane=True)), (4, dict(Fits=False)), (4, dict(Apron=-3249)),
        ):
            with self.subTest(index=index, fields=fields), self.assertRaises(ValueError):
                changed = list(covered_regions)
                changed[index] = altered(changed[index], **fields)
                verify("CoveredRegion", changed)

        for changed in (
            (*covered_regions[:2], *covered_regions[3:]), covered_regions[:-1],
            (*covered_regions[:3], covered_regions[2], covered_regions[-1]),
            (*(altered(item, DepositRows="C" * 64) for item in covered_regions[:2]), *covered_regions[2:]),
            (*covered_regions[:2], *(altered(item, Survey=0x10000000FB0A54D6, Board="EB0A54D6")
                                     for item in covered_regions[2:])),
        ):
            with self.subTest(changed=changed), self.assertRaises(ValueError):
                verify("CoveredRegion", changed, "PASS all requested regional checks\n")

        for case, bad in (
            ("OffChart.Detached615", cases["OffChart.Detached615Wide"]),
            ("OffChart.Detached615", (altered(cases["OffChart.Detached615"][0], Seat=True),)),
            ("OffChart.Mainland68231.0", (altered(cases["OffChart.Mainland68231.0"][0], WestPad=14),)),
            ("WoodedShelf", (altered(shelf, Resolutions=["Incomplete"] * 5), *cases["WoodedShelf"][1:])),
            ("CoveredShoal", (wet_route, altered(retained_ore, AfterX=3))),
            ("ClosedShortLane", (altered(closed, Claimed=67),)),
            ("ShortHaulHiddenDeparture", (hidden_stop, altered(disclosed_stop, BlocksSource=True))),
            ("ShortHaul", (placement, altered(delivery, Staged=True))),
            ("ShortHaulStaged", (placement, altered(delivery, Staged=True))),
            ("ShortHaulStaged", (altered(staged_placement, AfterFoundX=23), altered(delivery, Staged=True))),
            ("ShortHaul", (placement, altered(delivery, Delivered=2820))),
            ("ShortHaul", (row(placement[0], 0x01023456789ABCDE,
                               **{k: v for k, v in placement[1].items() if k not in {"Survey", "Board"}}), delivery)),
            ("ShortHaul", (delivery, placement)),
            ("AlternateFerryPickup", (hidden_loss, local)),
            ("AlternateFerryPickup", (hidden_loss, held, altered(local, Ferry=88))),
            ("AlternateFerryPickup", (hidden_loss, held, altered(local, RestoreTick=116))),
            ("CoastInvestment.0", (altered(boarding, Tick=130), voyage)),
            ("CoastInvestment.0", (altered(boarding, Tick=131), voyage)),
            ("CoastInvestment.0", (boarding, altered(voyage, Loaded="40"))),
            ("CoastInvestment.1", (altered(voyage, Seat=1),)),
        ):
            with self.subTest(case=case, bad=bad), self.assertRaises(ValueError):
                verify(case, bad)

    def test_detached_ramp_uses_route_proof(self):
        log = self.folder / "detached-ramp.log"
        selector = "COAST_EXPEDITION.DetachedRamp"
        facts = {"Board": "FB8F4EE4", "Survey": 12084889038674815081, "Seed": 0, "Draw": 22, "Seat": 0,
                 "Worker": 5, "WorkerX": 1448816, "WorkerY": -841755, "Patrol": 15, "PatrolX": 1431100,
                 "PatrolY": -848700, "FaceX": 1495816, "FaceY": -779149, "LipX": 1500352, "LipY": -770685,
                 "DetachedX": -867366, "DetachedY": -1281007, "Positive": "Found", "Negative": "Unreachable"}

        def verify(rows, prose="", *, source=None, footer=""):
            self.write_probe(log, selector, rows, prose, source=source)
            if footer:
                with log.open("a") as output:
                    output.write(footer)
            return checkout.require_case_result(log, selector)

        def assertion_identity():
            assertions = []
            evidence, _, _ = checkout.scenario.case_log(log, assertions=assertions)
            return evidence["pass_lines"], assertions

        ramp = ("detached-ramp", facts)
        verify((ramp,))
        expected = assertion_identity()
        verify((ramp,), "PASS entirely rewritten prose\n", footer="PASS rewritten footer\n")
        self.assertEqual(assertion_identity(), expected)
        # Another legal view: different seat, actors and coordinates on a consistent stamp.
        survey = 0x0123456789ABCDEF
        verify((("detached-ramp", dict(facts, Board=f"{(survey ^ (survey >> 32)) & 0xffffffff:08X}",
                                       Survey=survey, Seat=1, Worker=7, Patrol=9, LipX=1,
                                       LipY=2)),))

        without = {key: value for key, value in facts.items() if key != "Draw"}
        bad_rows = {
            "missing": (),
            "substituted": (("detached-ramps", facts),),
            "duplicate": (ramp, ramp),
            "other observation first": (("apron-open-decks", facts), ramp),
            "missing field": (("detached-ramp", without),),
            "extra field": (("detached-ramp", dict(facts, Tick=1)),),
        }
        for changes in (
            dict(Negative="Incomplete"), dict(Positive="Incomplete"), dict(Negative="Found"),
            dict(Positive="Unreachable"), dict(Board="FB8F4EE5"), dict(Survey=12084889038674815080),
            dict(Survey=str(facts["Survey"])), dict(Survey=0, Board="00000000"), dict(Survey=1 << 64),
            dict(Seat=True), dict(Seed=False), dict(Draw=True), dict(Worker=True), dict(WorkerX=True),
            dict(Patrol=1.0), dict(FaceY=-779149.0), dict(Seat=-1), dict(Draw=-1), dict(Worker=0),
            dict(Patrol=-15), dict(Patrol=5), dict(LipX=1495816, LipY=-779149),
            dict(DetachedX=1500352, DetachedY=-770685), dict(PatrolX=1448816, PatrolY=-841755),
            dict(FaceX=1431100, FaceY=-848700),
            # The tracked public start is seed 0, paired draw 22, on a paired seat.
            dict(Seed=1), dict(Draw=0), dict(Draw=21), dict(Seat=2),
        ):
            bad_rows[repr(changes)] = (("detached-ramp", dict(facts, **changes)),)
        for name, rows in bad_rows.items():
            with self.subTest(name), self.assertRaises(ValueError):
                verify(rows, "PASS family execution\n", footer="PASS all requested checks\n")
        with self.subTest("other source"), self.assertRaises(ValueError):
            verify((ramp,), source="COAST_EXPEDITION.AutonomousExpedition")
        # The expectation is the tracked fixture, and its own schema is checked.
        import feature_evidence
        self.assertEqual(feature_evidence.detached_ramp_inputs(), dict(Seed=0, Draw=22))
        for inputs in (dict(Seed=0, Draw=22, Seat=0), dict(Seed=0), [0, 22], dict(Seed=0, Draw=22.0)):
            with self.subTest(inputs=inputs), self.assertRaises(ValueError), \
                    patch("feature_evidence.detached_ramp_inputs", return_value=inputs):
                verify((ramp,))
        self.assertFalse(feature_evidence.observed_case("COAST_EXPEDITION.AutonomousExpedition"))
        with self.subTest("other selector"), self.assertRaises(ValueError):
            feature_evidence.verify_observations(
                "COAST_EXPEDITION.AutonomousExpedition", [ramp], dict(CaseId=selector, Passed=True))

    def check_role_coast_tickets(self, catalogue):
        for provider, owner, count in (("ROLE_SURVEY", "NetworkChecks.RoleSurvey", 482),
                                       ("COAST_OPENING", "DuelChecks.CoastOpening", 16),
                                       ("OPPOSED_COAST", "DuelChecks.OpposedCoast", 15)):
            jobs = [dict(suite=provider, key=f"{provider}.{name}", owner=owner)
                    for name in catalogue["managedProbeChildren"][owner]]
            self.assertEqual(len(jobs), count)
            checkout.scenario.verify_recorded_cases(jobs[::-1], catalogue, provider)
            for bad in (jobs[1:], [jobs[1], *jobs[1:]], [dict(jobs[0], owner="Other"), *jobs[1:]],
                        [dict(jobs[0], key=f"{provider}.Other"), *jobs[1:]]):
                with self.assertRaisesRegex(ValueError, "Recorded scenario cases"):
                    checkout.scenario.verify_recorded_cases(bad, catalogue, provider)

    def check_coast_expedition_bindings(self, catalogue, items, reviewed):
        owner = "DuelChecks.CoastExpedition"
        canonical = f"case:public/COAST_EXPEDITION/{owner}"
        counterpart = f"case:public/RIDGE_OPENINGS/{owner}"
        predicates = {
            "ferry-recovery/seat-0": ("FerryRecovery.0", "eligible-candidate"),
            "ferry-recovery/seat-1": ("FerryRecovery.1", "eligible-candidate"),
            "detached-ramp": ("DetachedRamp", "short-direct"),
            "autonomous-expedition": ("AutonomousExpedition", "eligible-candidate"),
        }
        routes = reviewed["dispatchCoverage"]["routes"]
        self.assertEqual(routes[counterpart]["counterpart"], canonical)
        self.assertEqual({row["predicate"]: (row["selector"], row["classification"])
                          for row in reviewed["caseBindings"] if row["root"] in {canonical, counterpart}},
                         {name: (f"COAST_EXPEDITION.{suffix}", kind) for name, (suffix, kind) in predicates.items()})

        for provider, root in (("COAST_EXPEDITION", canonical), ("RIDGE_OPENINGS", counterpart)):
            children = [dict(suite=provider, key=f"{provider}.{suffix}", owner=owner)
                        for suffix, _ in predicates.values()]
            other = ([dict(suite=provider, key=f"{provider}.DuelChecks.FactionOpponent.Denial",
                           owner="DuelChecks.FactionOpponent")] if provider == "RIDGE_OPENINGS" else [])
            self.assertCountEqual(routes[root]["cataloguedSelectors"], [child["key"] for child in children])
            checkout.verify_coast_expedition_tickets(provider, children[::-1] + other)
            for damaged in (children[:-1], [children[1], *children[1:]],
                            [dict(children[0], owner="DuelChecks.FactionOpponent"), *children[1:]],
                            [dict(children[0], key=f"{provider}.FerryRecovery.2"), *children[1:]]):
                with self.assertRaisesRegex(ValueError, "Coast Expedition ticket"):
                    checkout.verify_coast_expedition_tickets(provider, damaged + other)

        for fault in ("missing", "duplicate", "swapped"):
            damaged = deepcopy(catalogue)
            bindings = damaged["reviewedGameplayDue"]["childSelectors"]
            first, second = (next(row for row in bindings if row[:2] == [canonical, f"ferry-recovery/seat-{seat}"])
                             for seat in (0, 1))
            if fault == "missing":
                bindings.remove(first)
            elif fault == "duplicate":
                bindings.append(first.copy())
            else:
                first[2], second[2] = second[2], first[2]
            with self.subTest(fault=fault), self.assertRaisesRegex(ValueError, "reviewed gameplay case selector"):
                checkout.inventory(damaged, items)

        damaged = deepcopy(catalogue)
        alias = next(row for row in damaged["managedRoutes"] if row[0] == counterpart)
        alias[5] = counterpart
        with self.assertRaisesRegex(ValueError, "Coast Expedition counterpart"):
            checkout.inventory(damaged, items)

    def test_role_survey_and_opposed_coast_require_typed_outcomes(self):
        log = self.folder / "role-coast.log"
        board, survey = "A1234567", 0x12345678B317131F

        def verify(selector, rows, **kwargs):
            if selector.startswith(("ROLE_SURVEY.Fog.", "ROLE_SURVEY.Open.")):
                kwargs.setdefault("live_ticks", 300)
                kwargs.setdefault("span_name", "paired-role-survey")
            elif selector in ("ROLE_SURVEY.OccupiedWorkshopApproach", "ROLE_SURVEY.RotatedRamp"):
                workshop_case = selector == "ROLE_SURVEY.OccupiedWorkshopApproach"
                kwargs.setdefault("live_ticks", 301 if workshop_case else 31)
                kwargs.setdefault("span_name", "occupied-workshop-approach" if workshop_case else "rotated-ramp")
                kwargs.setdefault("actor_rows", 1600)
                kwargs.setdefault("accepted", 2 if workshop_case else 1)
                kwargs.setdefault("rejected", 0 if workshop_case else 2)
            self.write_probe(log, selector, rows, **kwargs)
            return checkout.require_case_result(log, selector)

        def changed(row, **updates):
            name, facts = row
            return name, dict(facts, **updates)

        draw = "paired-role-survey", dict(Board=board, Survey=survey, Draw=239, DrawCount=240,
                                         West="FarShore", Fog=True, Tick=300)
        open_draw = changed(draw, West="Custodians", Fog=False)
        workshop = "occupied-workshop-approach", dict(Patrol=7, Paid=200, Started=290, Tick=591)
        ramp = "rotated-ramp", dict(Reach=4200, NearDistance=4000.5, FarDistance=4201,
                                   Fitted=True, FarFitted=False, Started=0, Tick=31)
        channel = tuple(
            (f"channel-choice-{'visible' if sight else 'hidden'}-{'spare' if spare else 'single'}",
             dict(Seat=1, Sight=sight, Spare=spare, First=40, Second=41 if spare else 0,
                  ReplacementPlans=replacements, TrainingDock=training))
            for sight, spare, replacements, training in (
                (False, False, 0, 40), (False, True, 0, 40), (True, False, 1, 0), (True, True, 0, 41)))
        berth = "shared-berth", dict(Board=board, Region=2, Spacing=1, Denials=2, Reopenings=2)
        landing = "contested-landing", dict(Seat=0, Obstacle="Heavy", Redirected=12, Crew=14, Tick=175)
        recovery = "port-recovery", dict(Seat=1, Loss=12, Paid=20, Online=30, Boat=5, Delivered=99)
        exchange = "naval-exchange", dict(Seat=1, First=40, Second=42, Volley=120, ShoreHit=400)
        waited = "cover-cargo", dict(Seat=0, Boat=23, Defended=122, Delivered=1968, Launch=31, Held=863, Resumed=1223)
        direct = changed(waited, Seat=1, Boat=24, Delivered=2042, Launch=0, Held=0, Resumed=0)
        cases = {
            "ROLE_SURVEY.Fog.239": (draw,),
            "ROLE_SURVEY.Open.239": (open_draw,),
            "ROLE_SURVEY.OccupiedWorkshopApproach": (workshop,),
            "ROLE_SURVEY.RotatedRamp": (ramp,),
            "OPPOSED_COAST.ChannelChoice.1": channel,
            "OPPOSED_COAST.SharedBerth": (berth,),
            "OPPOSED_COAST.Landing.0.Heavy": (landing,),
            "OPPOSED_COAST.PortRecovery.1": (recovery,),
            "OPPOSED_COAST.Exchange.1": (exchange,),
            "OPPOSED_COAST.CoverCargo.0": (waited,),
            "OPPOSED_COAST.CoverCargo.1": (direct,),
        }
        for selector, rows in cases.items():
            with self.subTest(selector=selector):
                expected = (board, survey) if rows[0][0] == "paired-role-survey" else None
                self.assertEqual(verify(selector, rows), expected)
                self.assertEqual(verify(selector, rows, prose="PASS unrelated wording\n"), expected)
                for malformed in (rows[1:], (*rows, rows[-1])):
                    with self.assertRaises(ValueError):
                        verify(selector, malformed)
                with self.assertRaises(ValueError):
                    verify(selector, rows, source="SubstitutedCase")
                with self.assertRaises(ValueError):
                    verify(selector, rows, metrics=False)
                with self.assertRaises(ValueError):
                    verify(selector, rows, passed=False)

        with self.assertRaises(ValueError):
            verify("ROLE_SURVEY.RotatedRamp", (ramp,), rejected=1)
        with self.assertRaises(ValueError):
            verify("ROLE_SURVEY.OccupiedWorkshopApproach", (workshop,), span_name="rotated-ramp")
        for selector, bad in (
            ("ROLE_SURVEY.Fog.239", (open_draw,)),
            ("ROLE_SURVEY.Fog.239", (changed(draw, Draw=238),)),
            ("ROLE_SURVEY.Fog.239", (changed(draw, DrawCount=241),)),
            ("ROLE_SURVEY.Fog.239", (changed(draw, West="Custodians"),)),
            ("ROLE_SURVEY.Fog.239", (changed(draw, Survey=survey+1),)),
            ("ROLE_SURVEY.Fog.239", (changed(draw, Tick=301),)),
            ("ROLE_SURVEY.OccupiedWorkshopApproach", (changed(workshop, Paid=0),)),
            ("ROLE_SURVEY.RotatedRamp", (changed(ramp, FarDistance=4200),)),
            ("ROLE_SURVEY.RotatedRamp", (changed(ramp, FarFitted=True),)),
            ("ROLE_SURVEY.OccupiedWorkshopApproach", (changed(workshop, Started=289),)),
            ("ROLE_SURVEY.RotatedRamp", (changed(ramp, Tick=30),)),
            ("OPPOSED_COAST.ChannelChoice.1", channel[::-1]),
            ("OPPOSED_COAST.ChannelChoice.1", (changed(channel[0], Seat=0), *channel[1:])),
            ("OPPOSED_COAST.ChannelChoice.1", (*channel[:3], changed(channel[-1], TrainingDock=40))),
            ("OPPOSED_COAST.SharedBerth", (changed(berth, Reopenings=1),)),
            ("OPPOSED_COAST.Landing.0.Worker", (landing,)),
            ("OPPOSED_COAST.PortRecovery.1", (changed(recovery, Online=20),)),
            ("OPPOSED_COAST.Exchange.1", (changed(exchange, Second=40),)),
            ("OPPOSED_COAST.CoverCargo.0", ((waited[0], {k: v for k, v in waited[1].items() if k != "Launch"}),)),
            *(("OPPOSED_COAST.CoverCargo.0", (changed(waited, **updates),)) for updates in
              (dict(Launch=0), dict(Launch=23), dict(Held=121), dict(Resumed=863), dict(Resumed=1968))),
            ("OPPOSED_COAST.CoverCargo.1", (changed(direct, Resumed=100),)),
            ("OPPOSED_COAST.CoverCargo.1", (changed(direct, Defended=2042),)),
        ):
            with self.subTest(selector=selector, bad=bad), self.assertRaises(ValueError):
                verify(selector, bad)

        for live_ticks in (0, 299, 301):
            with self.subTest(live_ticks=live_ticks), self.assertRaisesRegex(ValueError, "live Role Survey timing"):
                verify("ROLE_SURVEY.Fog.239", (draw,), live_ticks=live_ticks)
        with self.assertRaisesRegex(ValueError, "live Role Survey timing"):
            verify("ROLE_SURVEY.Fog.239", (draw,), span_name="other-gameplay")

    def check_role_survey_review_counts_each_paired_deployment_once(self, catalogue, report):
        root = "case:public/ROLE_SURVEY/NetworkChecks.RoleSurvey"
        cases = {(row["predicate"], row["selector"], row["classification"]) for row in report["caseBindings"]
                 if row["root"] == root}
        names = {"OccupiedWorkshopApproach", "RotatedRamp"} | {
            f"{mode}.{draw}" for mode in ("Open", "Fog") for draw in range(240)}
        self.assertCountEqual(cases, {(name, f"ROLE_SURVEY.{name}", "eligible-candidate") for name in names})
        self.assertFalse(report["allDueResolved"])

        for modes in (["Open"], ["Fog", "Fog"], ["Open", "Fog", "Other"], None):
            damaged = deepcopy(catalogue)
            damaged["reviewedGameplayDue"]["roleSurveyDrawModes"] = modes
            with self.subTest(modes=modes), self.assertRaisesRegex(ValueError, "Role Survey draw modes"):
                checkout.inventory(damaged, catalogue["inventory"])

        for replacement in (None, "Open.239", "Fog.240"):
            damaged = deepcopy(catalogue)
            children = damaged["managedProbeChildren"]["NetworkChecks.RoleSurvey"]
            children.remove("Fog.239")
            if replacement:
                children.append(replacement)
            with self.subTest(replacement=replacement), self.assertRaisesRegex(ValueError, "substituted ticket"):
                checkout.inventory(damaged, catalogue["inventory"])

    def check_reviewed_active_roster(self, catalogue, items, reviewed):
        provider = "ACTIVE_ROSTER"
        owner = "DuelChecks.ActiveRosterChecks"
        root = f"case:public/{provider}/{owner}"
        names = ["QueueBounds", "SharedGrants", "Capture", "PackedCrossfire", "RenewalFull.8",
                 *(f"{family}.{seats}" for seats in (2, 8) for family in
                   ("Combined", "Movement", "Maneuvers", "RenewalHalf", "HarvestJourney", "FreshWatch"))]
        jobs = [dict(suite=provider, key=f"{provider}.{name}", owner=owner) for name in names]
        checkout.scenario.verify_recorded_cases(jobs[::-1], catalogue, provider)
        for altered in (jobs[1:], [*jobs[:-1], jobs[0]], [*jobs[:-1], dict(jobs[-1], owner="DuelChecks.Other")]):
            with self.assertRaisesRegex(ValueError, "Recorded scenario cases"):
                checkout.scenario.verify_recorded_cases(altered, catalogue, provider)

        cases = {case["predicate"]: case for case in reviewed["caseBindings"] if case["root"] == root}
        self.assertEqual(sum(row["classification"] == "eligible-candidate" for row in cases.values()), 13)
        self.assertEqual(sum(row["classification"] == "short-direct" for row in cases.values()), 2)
        fresh = cases["fresh-worker-and-private-history/2"]["selector"]
        self.assertEqual(fresh, "ACTIVE_ROSTER.FreshWatch.2")
        paid = cases["paid-watch-damage-window"]
        self.assertEqual((paid["selector"], paid["assertedWith"]), (None, fresh))
        damage = ("paid-watch-damage-window", dict(Ticks=62, Damage=84, WorkerDamage=84, CombatActors=17,
                                                  RemainingCueDamage=0, RepairOnlyDamage=0, RepairOnlyRejected=True))
        worker = ("fresh-worker-and-private-history/2", dict(Mobiles=100, Seats=2, Start=1, End=4, Moved=12,
                                                           Damage=5, EventDelta=3, PrivateReports=2,
                                                           SourceFingerprint="A" * 64, ReplayFingerprint="A" * 64))
        eight = "ACTIVE_ROSTER.FreshWatch.8"
        worker_eight = ("fresh-worker-and-private-history/8", dict(worker[1], Seats=8, PrivateReports=8))
        log = self.folder / "active-roster-outcome.log"
        for selector, rows in ((fresh, (damage, worker)), (eight, (worker_eight,))):
            for prose in ("", "Worker diagnostics were reworded.\n"):
                self.write_probe(log, selector, rows, prose)
                checkout.verify_reviewed_probe_outcomes(log, selector)
            self.write_probe(log, selector, rows, source=selector + ".Other")
            with self.assertRaises(ValueError):
                checkout.verify_reviewed_probe_outcomes(log, selector)
        for selector, rows in (
                (fresh, (worker,)),
                (fresh, (damage, damage, worker)),
                (fresh, (worker, damage)),
                (fresh, ((damage[0], dict(damage[1], RepairOnlyRejected=False)), worker)),
                (fresh, ((damage[0], dict(damage[1], WorkerDamage=83)), worker)),
                (fresh, (damage, (worker[0], dict(worker[1], ReplayFingerprint="B" * 64)))),
                (eight, (worker,)),
                (eight, ((worker_eight[0], dict(worker_eight[1], PrivateReports=2)),))):
            with self.subTest(selector=selector, rows=rows), self.assertRaises(ValueError):
                self.write_probe(log, selector, rows)
                checkout.verify_reviewed_probe_outcomes(log, selector)
        swapped = deepcopy(catalogue)
        binding = next(row for row in swapped["reviewedGameplayDue"]["childSelectors"]
                       if row[:2] == [root, "paid-watch-damage-window"])
        binding[2] = "ACTIVE_ROSTER.FreshWatch.8"
        with self.assertRaisesRegex(ValueError, "misbound reviewed gameplay case selector"):
            checkout.inventory(swapped, items)

    def check_reviewed_gameplay_bindings(self, catalogue, items):
        missing = deepcopy(catalogue)
        due = missing["reviewedGameplayDue"]
        next(eligible for root, eligible, _ in due["unbound"]
             if root == "case:public/RIDGE_ROLES/DuelChecks.RaidRecovery").remove("RaidBank/FarShore/seat-0")
        with self.assertRaisesRegex(ValueError, "Missing or reclassified original control predicate"):
            checkout.inventory(missing, items)

        duplicate = deepcopy(catalogue)
        eligible = next(group for root, group, _ in duplicate["reviewedGameplayDue"]["unbound"]
                        if root == "case:public/DEPOT_STATE/DuelChecks.FieldProjectChecks")
        self.assertEqual(eligible, ["FieldProject/seat-0", "FieldProject/seat-1"])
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

        shared = deepcopy(catalogue)
        children = shared["reviewedGameplayDue"]["childSelectors"]
        children.reverse()
        checkout.inventory(shared, items)
        bridge, = (row for row in children if row[2] == "SHARED_ROUTE.BridgeMarch")
        bridge[2] = "SHARED_ROUTE.BerthOrders"
        with self.assertRaisesRegex(ValueError, "misbound reviewed Shared Route case"):
            checkout.inventory(shared, items)

        # The two occupied coasts use the same seed. Substitution across widths
        # must fail even when both selectors are valid and the counts match.
        widths = deepcopy(catalogue)
        wide, compact = (row for row in widths["reviewedGameplayDue"]["childSelectors"]
                         if row[1].startswith("fresh-coast.seed--2147483648"))
        wide[2], compact[2] = compact[2], wide[2]
        with self.assertRaisesRegex(ValueError, "reviewed gameplay case selector"):
            checkout.inventory(widths, items)

        def cargo(rows):
            return [i for i, (root, predicate, _) in enumerate(rows)
                    if root == "case:public/CARGO_PROJECTION/DuelChecks.CargoProjection"
                    and predicate in {"FixedSalvage/0-F-F-F", "FixedSalvage/0-T-F-F"}]

        for fault in ("missing", "duplicate", "swapped"):
            bad = deepcopy(catalogue)
            children = bad["reviewedGameplayDue"]["childSelectors"]
            first, second = cargo(children)
            if fault == "missing":
                children.pop(first)
            elif fault == "duplicate":
                children[second] = children[first]
            else:
                children[first][2], children[second][2] = children[second][2], children[first][2]
            with self.assertRaisesRegex(ValueError, "reviewed gameplay case selector"):
                checkout.inventory(bad, items)

        lost = deepcopy(catalogue)
        lost["managedProbeChildren"]["DuelChecks.FieldProjectChecks"].remove("FieldProjectChecks.Seat1")
        with self.assertRaisesRegex(ValueError, "Unregistered reviewed gameplay selector"):
            checkout.inventory(lost, items)

    def check_reviewed_probe_variants(self, catalogue, items):
        scout = "case:public/RIDGE_ROLES/DuelChecks.ScoutOrders"
        clinic = "case:public/SCENARIOS/DuelChecks.PowerCut"
        _, _, _, reviewed = checkout.inventory(catalogue, items)
        selectors = {(row["root"], row["predicate"]): row["selector"] for row in reviewed["caseBindings"]}
        variants = ("Remembered", "LegacyRemembered")
        for variant in variants:
            self.assertEqual(selectors[scout, f"{variant}/seat-1"], f"RIDGE_ROLES.DuelChecks.ScoutOrders.{variant}.1")
        for branch in (1, 2):
            self.assertEqual(selectors[clinic, f"clinic/seat-0/doctrine-{branch}"], "SCENARIOS.DuelChecks.PowerCut.Clinic.0")

        swapped = deepcopy(catalogue)
        ordinary, legacy = [next(row for row in swapped["reviewedGameplayDue"]["childSelectors"]
                                 if row[:2] == [scout, f"{variant}/seat-1"]) for variant in variants]
        ordinary[2], legacy[2] = legacy[2], ordinary[2]
        with self.assertRaisesRegex(ValueError, "misbound reviewed gameplay case selector"):
            checkout.inventory(swapped, items)

        missing = deepcopy(catalogue)
        due = missing["reviewedGameplayDue"]
        absent = "clinic/seat-0/doctrine-2"
        next(candidates for root, candidates, _ in due["unbound"] if root == clinic).remove(absent)
        due["childSelectors"] = [row for row in due["childSelectors"] if row[:2] != [clinic, absent]]
        due["eligibleCandidates"] -= 1
        with self.assertRaisesRegex(ValueError, "Incomplete reviewed doctrine pair"):
            checkout.inventory(missing, items)

        log = self.folder / "probe-variants.log"

        for mode, plan, due in (("Fast", 15, 4), ("Normal", 60, 1)):
            selector = f"SCENARIOS.DuelChecks.FactionDenial.{mode}.1"
            rows = []
            for friend in (False, True):
                transition = dict(Start=61, Plans=due, Shots=0 if friend else 3, Warning=0 if friend else 86,
                                  Open=friend, End=116)
                for rate in (10, 37, 80):
                    key = "friendly" if friend else "hostile"
                    rows.append((f"denial/{key}-{rate}", dict(Seat=1, Plan=plan, Friend=friend, Rate=rate,
                                 Archive=("A" if friend else "B") * 64, Transition=transition if rate == 10 else None)))
            for text in ("", "PASS changed denial diagnostic\n"):
                self.write_probe(log, selector, rows, text)
                checkout.verify_reviewed_probe_outcomes(log, selector, workspace.sha(log))

            def change(index, **fields):
                return [*rows[:index], (rows[index][0], dict(rows[index][1], **fields)), *rows[index + 1:]]

            for altered in (rows[1:], rows + rows[:1], [rows[0], rows[2], rows[1], *rows[3:]],
                            change(0, Seat=0), change(1, Plan=45), change(2, Archive="C" * 64),
                            change(3, Transition=dict(rows[3][1]["Transition"], Shots=1)),
                            change(0, Transition=dict(rows[0][1]["Transition"], Plans=due + 1)),
                            change(0, Transition=dict(rows[0][1]["Transition"], Warning=0))):
                self.write_probe(log, selector, altered)
                with self.assertRaises(ValueError):
                    checkout.verify_reviewed_probe_outcomes(log, selector)
            self.write_probe(log, selector, rows, source=selector.replace(mode, "Other"))
            with self.assertRaises(ValueError):
                checkout.verify_reviewed_probe_outcomes(log, selector)

        retake = "case:public/RETAKE/RetakeChecks."
        focus = "case:public/RIDGE_SCENARIOS/DuelChecks.RidgeFocus"
        supplemental = reviewed["supplemental"]
        self.assertEqual((supplemental["reviewed"], supplemental["exactSelectorAndPredicates"],
                          supplemental["unboundChildren"]), (17, 14, 0))
        self.assertTrue(supplemental["executionOnly"])
        self.assertNotIn("timingCoverage", supplemental)
        canonical = {row["predicate"]: row for row in reviewed["caseBindings"]
                     if row["root"] == focus and row.get("executionRoot", "").startswith(retake)}
        self.assertEqual((sum(row["classification"] == "eligible-candidate" for row in canonical.values()),
                          sum(row["classification"] == "short-direct" for row in canonical.values())), (10, 4))
        self.assertFalse(set(reviewed["reviewedRoots"]) & set(supplemental["reviewedRoots"]))
        selectors = {(row["root"], row["predicate"]): row["selector"] for row in supplemental["caseBindings"]}
        outcomes = {
            "RETAKE_RACE": ("retake-strip-race", dict(AssemblyPrevented=True, DeliveredScrap=8, AlloyCredit=8,
                                                    RivalCredit=0, WreckAmount=27)),
            "RETAKE_CAP": ("retake-capacity", dict(Blocked="NoLane", Held="Capacity", RetakeAccepted=False,
                                                 WreckPreserved=True, AlloyDebit=30)),
            "RETAKE_SIEGE": ("retake-siege", dict(Status="Research", Accepted=False)),
            "RETAKE_HEAVY": ("retake-paid-heavy", dict(Health=63, Rounds=0, AlloyDebit=63, RareDebit=15)),
            "RETAKE_CASH": ("retake-unfunded", dict(Status="Budget", Accepted=False, Stock=0, WreckReusable=True)),
            "RETAKE_PRESSURE": ("retake-retention", dict(ReplayWrecks=260, FirstReportWrecks=260, SecondReportWrecks=260,
                                                       AfterDeckLoss=0, AfterDepletion=0, DeliveredScrap=2)),
        }
        for seat, bank in enumerate(("FIRST", "SECOND")):
            outcomes[f"CONTEST_{bank}"] = ("retake-contest", dict(
                Seat=seat, AlloyDebit=35, RivalAlloyDebit=0, ClaimPrivate=True, InterruptedWithoutDebit=True,
                WreckAmount=17, CrewMembers=2))
            outcomes[f"RECOVERY_{bank}"] = ("retake-recovery", dict(
                Seat=seat, PermitAlloy=150, Housed=1, Queued=1, RefundStock=180, FinalStock=145, Wrecks=0, Occupied=12))
            for phase, interrupted in (("INTERRUPTED", True), ("COMMITTED", False)):
                outcomes[f"REFIT_{bank}_{phase}"] = ("retake-refit", dict(
                    Seat=seat, Interrupted=interrupted, InterruptionStatus="Research" if interrupted else None,
                    AlloyDebit=63, RareDebit=15, Rounds=0, ImmediateDamage=0, HitDamage=11))
        self.assertEqual(len(outcomes), 14)
        retake_faults = {
            "retake-strip-race": dict(AlloyCredit=16),
            "retake-capacity": dict(WreckPreserved=False),
            "retake-siege": dict(Accepted=True),
            "retake-paid-heavy": dict(Rounds=1),
            "retake-unfunded": dict(WreckReusable=False),
            "retake-retention": dict(ReplayWrecks=50),
            "retake-contest": dict(ClaimPrivate=False),
            "retake-recovery": dict(RefundStock=150),
            "retake-refit": dict(ImmediateDamage=11),
        }
        for suffix, outcome in outcomes.items():
            selector = selectors[retake + suffix, suffix]
            self.assertEqual(selector, f"RETAKE.RetakeChecks.{suffix}")
            original = canonical[("LastRefit/" if suffix.startswith("REFIT_") else "RetakeChecks/") + suffix]
            self.assertEqual((original["executionRoot"], original["selector"]), (retake + suffix, selector))
            name, facts = outcome
            for prose in ("", "Recovered hull diagnostics were reworded.\n"):
                self.write_probe(log, selector, [outcome], prose)
                checkout.verify_reviewed_probe_outcomes(log, selector)
            invalid = [(name, dict(facts, **retake_faults[name]))]
            if "Seat" in facts:
                invalid.append((name, dict(facts, Seat=1 - facts["Seat"])))
            for changed in ([], [outcome, outcome], [("retake-unrelated", facts)], *([row] for row in invalid)):
                with self.subTest(selector=selector, changed=changed), self.assertRaises(ValueError):
                    self.write_probe(log, selector, changed, "PASS conclusive recovery\n")
                    checkout.verify_reviewed_probe_outcomes(log, selector)
            self.write_probe(log, selector, [outcome], source=selector + ".Other")
            with self.assertRaises(ValueError):
                checkout.verify_reviewed_probe_outcomes(log, selector)

        pressure_suffix = "RETAKE_PRESSURE"
        pressure_selector = "RETAKE.RetakeChecks." + pressure_suffix
        pressure_case, = [row for row in supplemental["caseBindings"] if row["root"] == retake + pressure_suffix]
        self.assertEqual(pressure_case["classification"], "eligible-candidate")
        self.assertEqual(pressure_case["selector"], pressure_selector)
        self.assertEqual(canonical["RetakeChecks/RETAKE_PRESSURE"]["selector"], pressure_selector)
        obsolete = "PASS visible wreck pool retained unique sites and cleared the severed deck"
        self.write_probe(log, pressure_selector, [outcomes[pressure_suffix]], obsolete + "\n")
        checkout.verify_reviewed_probe_outcomes(log, pressure_selector)
        self.write_probe(log, pressure_selector, [], obsolete + "\n")
        with self.assertRaises(ValueError):
            checkout.verify_reviewed_probe_outcomes(log, pressure_selector)
        wrong_binding = deepcopy(catalogue)
        wrong_binding["reviewedGameplayDue"]["childSelectors"].remove(
            [retake + pressure_suffix, pressure_suffix, pressure_selector])
        with self.assertRaisesRegex(ValueError, "misbound reviewed gameplay case selector"):
            checkout.inventory(wrong_binding, items)
        lost_pressure = deepcopy(catalogue)
        due = lost_pressure["reviewedGameplayDue"]
        due["unbound"] = [row for row in due["unbound"] if row[0] != retake + pressure_suffix]
        with self.assertRaisesRegex(ValueError, "Missing reviewed Retake case"):
            checkout.inventory(lost_pressure, items)
        promoted = deepcopy(catalogue)
        promoted["originalManagedAdmissions"]["ordinary"].append(retake + pressure_suffix)
        with self.assertRaisesRegex(ValueError, "Supplemental Retake routes cannot replace frozen routes"):
            checkout.inventory(promoted, items)
        double = deepcopy(catalogue)
        due = double["reviewedGameplayDue"]
        next(eligible for root, eligible, _ in due["unbound"] if root == focus).append("RetakeChecks/CONTEST_FIRST")
        due["eligibleCandidates"] += 1
        with self.assertRaisesRegex(ValueError, "Duplicate or missing frozen Retake predicate"):
            checkout.inventory(double, items)
        swapped = deepcopy(catalogue)
        first, second = [next(row for row in swapped["reviewedGameplayDue"]["childSelectors"]
                              if row[0] == retake + branch) for branch in ("RECOVERY_FIRST", "RECOVERY_SECOND")]
        first[2], second[2] = second[2], first[2]
        with self.assertRaisesRegex(ValueError, "misbound reviewed gameplay case selector"):
            checkout.inventory(swapped, items)

        selector = selectors[retake + "CONTEST_FIRST", "CONTEST_FIRST"]
        timing = dict(CaseId=selector, Passed=True, Complete=True, SetupTicks=5, LiveTicks=3, LiveUs=12_500)
        # Both views contain the case identity, but only one consumes timing,
        # and the claimed Focus verdict cannot stand in for the Retake result.
        for provider, expected in (("RIDGE_SCENARIOS", 0), ("RETAKE", 1)):
            checkout.account_gameplay_timing(reviewed, {provider: {"cases": {
                selector: dict(status="passed", timing=timing)}}})
            self.assertEqual(reviewed["timingCoverage"]["atOrAboveThreshold"], expected)
            self.assertNotIn("timingCoverage", supplemental)

    def check_reviewed_nested_aliases(self, catalogue, items, reviewed):
        focus = "case:public/RIDGE_SCENARIOS/DuelChecks.RidgeFocus"
        endings = "case:public/RIDGE_ROLES/DuelChecks.Endings"
        alias = [focus, "TerminalVolley/work-build-minus-1/seat-0", endings, "TerminalVolley/seat-0/one-short"]
        self.assertIn(alias, reviewed["aliases"])
        self.assertEqual(len({tuple(row[:2]) for row in reviewed["aliases"]}), 25)
        self.assertEqual({tuple(row[2:]) for row in reviewed["aliases"] if row[:2] == [focus, "DuelChecks.LastWatch"]},
                         {(endings, "LastWatch/dawn"), (endings, "LastWatch/clear")})
        bindings = {(row["root"], row["predicate"]) for row in reviewed["caseBindings"]}
        self.assertNotIn(tuple(alias[:2]), bindings)
        self.assertIn(tuple(alias[2:]), bindings)
        for fault in ("missing", "wrong branch", "duplicate", "missing destination"):
            with self.subTest(fault=fault):
                damaged = deepcopy(catalogue)
                due = damaged["reviewedGameplayDue"]
                row = next(row for row in due["aliases"] if row == alias)
                if fault == "missing":
                    due["aliases"].remove(row)
                elif fault == "wrong branch":
                    row[3] = "TerminalVolley/seat-0/complete"
                elif fault == "duplicate":
                    due["aliases"].append(row.copy())
                else:
                    next(short for root, _, short in due["unbound"] if root == endings).remove(alias[3])
                    due["shortDirect"] -= 1
                with self.assertRaisesRegex(ValueError, "gameplay alias"):
                    checkout.inventory(damaged, items)

    def check_reviewed_roster_outcomes(self, catalogue, items):
        from feature_evidence import ROSTER_CASES

        providers = {"ROSTER_COMBAT", "ROSTER_LIFETIME", "ROSTER_FINAL", "ROSTER_COAST",
                     "ROSTER_FFA", "ROSTER_AI", "ACTIVE_SEAT_READY", "ROSTER_TEAMS"}
        _, _, _, reviewed = checkout.inventory(catalogue, items)
        self.assertEqual({row["selector"] for row in reviewed["caseBindings"]
                          if row["root"].split("/")[1] in providers}, ROSTER_CASES)
        self.assertEqual(len(ROSTER_CASES), 28)
        log = self.folder / "roster-outcomes.log"

        def verify(selector, rows, prose="", **options):
            self.write_probe(log, selector, rows, prose, **options)
            return checkout.verify_reviewed_roster_outcomes(log, selector, workspace.sha(log))

        combat = "ROSTER_COMBAT."
        scan = dict(Indexed=False, GridRoster=False, Shooter=0, Ally=1, Neutral=2, Victim=3, Damage=4,
                    VictimLoss=4, AllyLoss=0, NeutralLoss=0, LaunchSerial=12, ImpactSerial=0, ImpactSource=-1, Gun=60)
        indexed = dict(scan, Indexed=True, GridRoster=True, ImpactSerial=12, ImpactSource=60)
        relations = [("roster-combat-relations-scan", scan), ("roster-combat-relations-indexed", indexed)]
        selector = combat + "RosterRelations"
        self.assertEqual(verify(selector, relations), verify(selector, relations, "PASS restyled diagnostic\n"))
        for damaged in (relations[:-1], relations[::-1], relations + relations[-1:],
                        [relations[0], (relations[1][0], scan)],
                        [relations[0], (relations[1][0], dict(indexed, VictimLoss=7))],
                        [relations[0], (relations[1][0], dict(indexed, ImpactSerial=0))]):
            with self.assertRaises(ValueError):
                verify(selector, damaged)
        with self.assertRaisesRegex(ValueError, "substituted observations for ROSTER_COMBAT.RosterRelations"):
            verify(selector, relations, source=combat + "RosterFocus")
        verify(selector, relations)
        with self.assertRaisesRegex(ValueError, "executable result"):
            checkout.verify_reviewed_roster_outcomes(log, selector, "0" * 64)

        selector = combat + "RosterTruce.HqLoss"
        end = dict(ActiveMask=3, Finish="Draw", DeadPosition=True, PendingShots=0)
        for shots in (0, 2):
            verify(selector, [("last-hostile-hq", dict(end, DefendingShots=shots))])
        for bad in (dict(DefendingShots=-1), dict(DefendingShots=True), dict(DefendingShots=2, PendingShots=1)):
            with self.assertRaises(ValueError):
                verify(selector, [("last-hostile-hq", dict(end, **bad))])

        def terminal(loser):
            return [(f"terminal-seat-{seat}", dict(Seat=seat, Loser=loser, Winner=1-loser, Finish="Victory",
                    RestoredWinner=1-loser, OpeningSight=1 << seat, TerminalSight=1 << seat,
                    OpeningActors=10, TerminalActors=10)) for seat in (0, 1)]

        for loser in (0, 1):
            selector = f"ROSTER_FINAL.loser-{loser}"
            verify(selector, terminal(loser))
            with self.assertRaises(ValueError):
                verify(selector, terminal(1-loser))

        for size in (4, 8):
            for sight in (False, True):
                for control in (False, True):
                    selector = f"ROSTER_TEAMS.{size}-seats.sight-{str(sight).lower()}.control-{str(control).lower()}"
                    team = dict(SeatCount=size, Viewer=0, Ally=1, Enemy=size//2, Sight=sight, Control=control,
                                Retired=False, RestoredSight=False, WinningSeat=0, WinningTeam=0, Finish="Victory")
                    verify(selector, [("team-grants-and-survival", team)])
                    with self.assertRaises(ValueError):
                        verify(selector, [("team-grants-and-survival", dict(team, Control=not control))])

    def test_scout_power_cut_and_bay_traffic_require_current_typed_observations(self):
        log = self.folder / "scout-power-bay.log"
        terrain = dict(Board="00000001", Survey=1)
        scout = "RIDGE_ROLES.DuelChecks.ScoutOrders."

        def verify(selector, rows, index, field, value):
            for prose in ("", "PASS changed wording\nDifferent explanatory text.\n"):
                self.write_probe(log, selector, rows, prose)
                checkout.verify_reviewed_probe_outcomes(log, selector)
            wrong = deepcopy(rows)
            wrong[index][1][field] = value
            for bad in (rows[:-1], [*rows, rows[0]], wrong, [("substitution", rows[0][1]), *rows[1:]]):
                self.write_probe(log, selector, bad)
                with self.assertRaises(ValueError):
                    checkout.verify_reviewed_probe_outcomes(log, selector)
            self.write_probe(log, selector, rows, source=selector + ".wrong")
            with self.assertRaises(ValueError):
                checkout.verify_reviewed_probe_outcomes(log, selector)

        memory = dict(**terrain, Seat=1, Legacy=False, Span=4, BeforeTick=4, ArriveTick=90,
                      DeployTick=100, ReleaseTick=110, Holding=False, Depots=[21, 22])
        verify(scout + "Remembered.1", [("remembered", memory)], 0, "Seat", 0)
        verify(scout + "LegacyRemembered.1", [("legacy-remembered", dict(memory, Legacy=True))], 0, "Legacy", False)
        approaches = dict(**terrain, Seat=1, PublicOnly=False, Tick=10, Scouts=[3, 4],
                          Targets=[[10, 0], [11, -1]], BuildingGoals=1, DatedBefore=[3, 4], DatedAfter=[3, 4])
        verify(scout + "Approaches.1", [("remembered-approaches", approaches),
               ("public-approaches", dict(approaches, PublicOnly=True, BuildingGoals=0))], 1, "DatedAfter", [3, 5])
        blocked = dict(**terrain, Seat=0, GuardVisible=True, Bookings=0, Paid=0, AlloyChange=0, RareChange=0,
                       EngineeringOrders=0)
        verify(scout + "BlockedLanding.0", [("blocked-landing", blocked)], 0, "Paid", 1)
        empty = dict(**terrain, Seat=0, GuardVisible=False, Span=4, OriginalSpan=4, Alternate=False,
                     Paid=12, DispatchTick=8, PauseTick=0, OpenTick=0)
        hidden = dict(empty, PauseTick=42, OpenTick=74)
        defended = dict(empty, GuardVisible=True, Span=5, Alternate=True, OpenTick=68)
        matching = dict(Seat=0, ComparedBytes=120, Matches=True)
        manual = dict(**terrain, Seat=0, Span=5, Rig=6, Builder=6, Paid=12, Debited=12, RouteHeld=False)
        verify(scout + "Landing.0", [("empty-landing", empty), ("hidden-landing", hidden),
               ("matching-dispatch", matching)], 1, "PauseTick", 0)
        verify(scout + "Defended.0", [("empty-landing", empty), ("manual-paid-landing", manual),
               ("defended-landing", defended)], 1, "Debited", 11)
        priority = dict(**terrain, Seat=0, UnmappedGoals=1, Near=12, Far=13, AbsentReports=0, AbsentOrders=0)
        verify(scout + "Priority.0", [("public-priority", priority)], 0, "AbsentOrders", 1)
        fresh = [(f"fresh-{seat}-{name}", dict(values, Seat=seat)) for seat in (0, 1) for name, values in (
            ("empty", empty), ("hidden", hidden), ("matching-dispatch", matching),
            ("remembered", dict(memory, Legacy=True)), ("defended", defended))]
        verify(scout + "PrivateLanding", fresh, 8, "Holding", True)

        for facility in ("Clinic", "Kiln"):
            rows = []
            for branch in (1, 2):
                common = dict(**terrain, Seat=0, Branch=branch, HitTick=40, Lethal=True)
                if facility == "Clinic":
                    facts = dict(common, Charge=0 if branch == 1 else 12, AfterCut=branch-1,
                                 RestoredOne=1, RestoredTwo=2, IntactTreatments=3-branch, Cost=4, Rate=2)
                else:
                    facts = dict(common, InitialSlots=2, CutSlots=1, RestoredSlots=2, IntactSlots=2,
                                 RunningJob=3-branch, HotTick=14, FirstTicket=11, SecondTicket=12)
                rows.append((f"power-cut-{facility.lower()}-0/doctrine-{branch}", facts))
            verify(f"SCENARIOS.DuelChecks.PowerCut.{facility}.0", rows, 0,
                   "AfterCut" if facility == "Clinic" else "RunningJob", 1)

        rows = []
        for blocker in ("Shuttle", "Worker"):
            rows.extend([
                (blocker + "-assembly", dict(**terrain, Seat=1, Kind="Mover", Blocker=blocker, Host=2,
                 AssemblyTick=4, BlockedTick=10, ClearedTick=22, Fabricated=1, Complete=100, Ticket=3,
                 ClearedBay=0, Product=9)),
                (blocker + "-hold", dict(Ticket=3, Tick=30, StockChange=0, RareChange=0, Products=0)),
                (blocker + "-release", dict(Product=9, Birth=9, ArrivalTick=22, Queue=0, Bay=0,
                                           StockChange=0, RareChange=0)),
                (blocker + "-refund", dict(Ticket=3, Queue=0, Bay=0, Products=0, PaidAlloy=15,
                                          PaidRare=1, Alloy=15, Rare=1)),
            ])
        for name, visible, hit, reach, distance in (
                ("hidden-support", False, 3, True, 500), ("visible-support", True, 4, True, 500),
                ("nearer-idle", True, 3, True, 600), ("restored-tie", True, 4, True, 500),
                ("out-of-reach", True, 3, False, 500), ("restored-reach", True, 4, True, 500),
                ("lost-contact", False, 3, True, 500)):
            rows.append((name, dict(**terrain, Seat=1, Kind="Mover", Shooter=0, Active=4, Idle=3, Attacked=hit,
                         Visible=visible, ActiveRange=distance, IdleRange=500, ActiveInReach=reach, IdleInReach=reach,
                         JobsDisclosed=0)))
        verify("SCENARIOS.DuelChecks.BayTraffic.Mover.1", rows, 3, "Alloy", 14)
        verify("SCENARIOS.DuelChecks.BayTraffic.Mover.1", rows, 9, "Attacked", 3)

    def test_reviewed_shared_cases_use_each_original_span_once(self):
        catalogue = checkout.record(Path(checkout.__file__).with_name("checkout_inventory.json"))
        _, _, _, reviewed = checkout.inventory(catalogue, catalogue["inventory"])
        log = self.folder / "shared.log"

        def measured(selector, spans, status="passed", omit=False):
            bound = [case.copy() for case in reviewed["caseBindings"]
                     if (case["selector"] or case.get("assertedWith")) == selector]
            sample = dict(allDueResolved=False, caseBindings=bound[1:] if omit else bound)
            row = dict(CaseId=selector, Complete=True, Passed=True, SpanCount=len(spans),
                       Spans=spans, SetupTicks=30, **{key: sum(span[key] for span in spans)
                                                     for key in checkout.scenario.SPAN_TOTALS})
            checkout.account_gameplay_timing(sample, {selector.split(".")[0]: {
                "cases": {selector: dict(status=status, timing=row)}}})
            return sample["timingCoverage"]

        def span(name, live_us, ticks, accepted, rejected):
            return dict(Name=name, LiveTicks=ticks, LiveUs=live_us, HeldSteps=0, ActorRows=21 * ticks,
                        AcceptedOrders=accepted, RejectedOrders=rejected)

        group = "RIDGE_ROLES.DuelChecks.TacticalTargets"
        entries = [(predicate, binding[1]) for predicate, binding in checkout.TACTICAL_TARGETS.items()
                   if binding[0] == group]
        self.assertEqual(len(entries), 42)
        self.assertEqual(entries[-1], ("TacticalTargets/CancelSweep/seat-1", "cancel-1"))
        rows, separate = [], []
        targets = ("Procession", "Mover", "Cradle", "Hall", "Clinic", "Substation", "Crane", "Radiator", "Workshop")
        for seat in (0, 1):
            place = f"seat-{seat}"
            separate.append((f"{group}.Broadside.{seat}", (f"TacticalTargets/Broadside/{place}", dict(
                Damage=22, DamageObservedTick=341, GoalOutsideTurningSpace=True, EnteredTurningSpace=False))))
            for target in targets:
                rows.append((f"TacticalTargets/NearFace/{place}/{target}", dict(
                    CanAttack=True, SelfAttackAccepted=False, DeployedAfterRejection=True, DeployedAfterOrder=False,
                    Damage=32, AimMatchesFace=True, ImpactMatchesFace=True, ImpactVisible=True,
                    HiddenImpactSanitized=True if target == "Procession" else None)))
            for target in ("Procession", "Hall"):
                for margin in (0, 1):
                    permitted = margin == 0
                    boundary = f"{place}/{target}/margin-{margin}"
                    distance = dict(Distance=10000 + margin, Range=10000, AimMatchesFace=True)
                    rows.append((f"TacticalTargets/StationaryGun/{boundary}", dict(
                        **distance, CanAttack=permitted, Accepted=permitted, Fired=permitted)))
                    rows.append((f"TacticalTargets/SweepFace/{boundary}/player", dict(
                        **distance, PreviewAllowed=permitted, Accepted=permitted, ApproachStopped=None,
                        Sweeping=permitted, PivotMatchesTarget=True if permitted else None, Fired=permitted)))
                    ai = (f"TacticalTargets/SweepFace/{boundary}/AI", dict(
                        **distance, PreviewAllowed=None, Accepted=None, ApproachStopped=permitted,
                        Sweeping=permitted, PivotMatchesTarget=True if permitted else None, Fired=permitted))
                    if permitted:
                        separate.append((f"{group}.Sweep.{seat}.{target}", ai))
                    else:
                        rows.append(ai)
            rows.append((f"TacticalTargets/TurnCarrier/{place}", dict(
                InitiallyQuiet=True, FaceX=0, TracksCarrier=True, AimMatchesFace=True, ImpactMatchesFace=True)))
            rows.append((f"TacticalTargets/CancelSweep/{place}", dict(
                SelfAttackAccepted=False, SweepAfterRejection=True, SweepEnded=True, Charge=7,
                FocusedNewTarget=True, RestartAccepted=False)))
        self.assertEqual([predicate for predicate, _ in entries], [name for name, _ in rows])
        self.assertEqual(len(separate), 6)
        compiled = [(group, rows), *((selector, [row]) for selector, row in separate)]
        for selector, observations in compiled:
            for label, facts in observations:
                _, arm, side, *extra = label.split("/")
                seat = int(side[-1])
                gun = seat if arm == "CancelSweep" else 1 - seat
                weapon = {"StationaryGun": "Tower", "SweepFace": "Eccentric", "CancelSweep": "Eccentric"}
                facts.update(GunId=21+gun, GunSeat=gun, GunKind=weapon.get(arm, "Patrol"),
                             TargetId=22-gun, TargetSeat=1-gun,
                             TargetKind=extra[0] if extra else {"TurnCarrier": "Cradle", "Broadside": "Procession",
                                                              "CancelSweep": "Worker"}[arm])
                if arm == "CancelSweep":
                    facts.update(NextTargetId=24-seat, NextTargetSeat=1-seat, NextTargetKind="Worker")
                if arm in ("StationaryGun", "SweepFace"):
                    facts.update(Margin=facts["Distance"] - facts["Range"])
            for prose in ("", "Tactical diagnostic wording changed.\n"):
                self.write_probe(log, selector, observations, prose)
                checkout.verify_reviewed_probe_outcomes(log, selector)
            self.write_probe(log, selector, observations, source=selector + ".Other")
            with self.assertRaises(ValueError):
                checkout.verify_reviewed_probe_outcomes(log, selector)
        bad_cancel = (rows[-1][0], dict(rows[-1][1], RestartAccepted=True))
        stationary = next(index for index, row in enumerate(rows) if row[0].endswith("Procession/margin-1"))
        bad_tower = (rows[stationary][0], dict(rows[stationary][1], Fired=True))
        mover_as_hall = [*rows[:3], (rows[3][0], rows[1][1]), *rows[4:]]
        wrong_seat = [*rows[:-1], (rows[-1][0], rows[len(rows)//2 - 1][1])]
        for changed in (mover_as_hall, wrong_seat, rows[:-1], rows + rows[:1], [*rows[1:], rows[0]], rows[:-1] + [bad_cancel],
                        [*rows[:stationary], bad_tower, *rows[stationary + 1:]]):
            self.write_probe(log, group, changed, "PASS completed all targets\n")
            with self.assertRaises(ValueError):
                checkout.verify_reviewed_probe_outcomes(log, group)
        for selector, (name, facts) in separate:
            incorrect = dict(facts, Damage=0) if ".Broadside." in selector else dict(facts, Sweeping=False)
            self.write_probe(log, selector, [(name, incorrect)])
            with self.assertRaises(ValueError):
                checkout.verify_reviewed_probe_outcomes(log, selector)
        parts = []
        for index, (_, name) in enumerate(entries):
            if name.startswith("near-"):
                transition = (4, 2, 1)
            elif name.startswith("turn-"):
                transition = (5, 1, 0)
            elif name.startswith("cancel-"):
                transition = (1, 2, 2)
            elif name.startswith("tower-"):
                transition = (1, 1, 1) if name.endswith("-1") else (1, 2, 0)
            elif name.endswith("-ai"):
                transition = (1, 4, 0)
            else:
                transition = (1, 0, 1) if name.endswith("-1-player") else (1, 1, 0)
            parts.append(span(name, 1000 if index else 500_000, *transition))
        totals = measured(group, parts)
        self.assertEqual((totals["shortDirectCovered"], totals["shortDirectAtOrAboveThreshold"], totals["allAtOrAboveThreshold"]), (42, 41, 0))
        self.assertEqual(measured(group, parts, "reused")["shortDirectCovered"], 0)
        self.assertEqual(measured(group, parts, omit=True)["shortDirectCovered"], 0)
        self.assertEqual(measured(group, [])["shortDirectCovered"], 0)
        for changed in (parts[:-1], parts[:-1] + parts[:1], parts[::-1]):
            with self.assertRaisesRegex(ValueError, "gameplay spans"):
                measured(group, changed)
        shifted = deepcopy(parts)
        shifted[0]["LiveTicks"] -= 1
        shifted[1]["LiveTicks"] += 1
        with self.assertRaisesRegex(ValueError, "gameplay transition"):
            measured(group, shifted)

        kiln = "SCENARIOS.DuelChecks.PowerCut.Kiln.1"
        rounds = []
        for branch in (1, 2):
            primary = f"power-cut-kiln-1/doctrine-{branch}"
            rounds.extend((span(primary, 1000, 58, 5, 0),
                           span(primary + "/no-raid", 400_000 if branch == 2 else 1000, 23, 1, 0)))
        totals = measured(kiln, rounds)
        self.assertEqual((totals["covered"], totals["atOrAboveThreshold"], totals["setupTicks"],
                          totals["liveTicks"], totals["liveUs"]), (2, 1, 30, 162, 403_000))
        with self.assertRaisesRegex(ValueError, "gameplay spans"):
            measured(kiln, rounds[::2])
        shifted = deepcopy(rounds)
        shifted[1]["LiveTicks"] -= 1
        shifted[1]["ActorRows"] -= 21
        shifted[3]["LiveTicks"] += 1
        shifted[3]["ActorRows"] += 21
        with self.assertRaisesRegex(ValueError, "doctrine transition lengths"):
            measured(kiln, shifted)

        clinic = "SCENARIOS.DuelChecks.PowerCut.Clinic.0"
        care = []
        for branch in (1, 2):
            primary = f"power-cut-clinic-0/doctrine-{branch}"
            care.extend((span(primary, 1000, 58, 4, 1), span(primary + "/no-raid", 1000, 8, 1, 0)))
        self.assertEqual(measured(clinic, care)["covered"], 2)
        wrong_scope = deepcopy(care)
        wrong_scope[0]["RejectedOrders"] = 0
        wrong_scope[1]["RejectedOrders"] = 1
        with self.assertRaisesRegex(ValueError, "gameplay transition"):
            measured(clinic, wrong_scope)
        with self.assertRaisesRegex(ValueError, "gameplay transition"):
            measured(clinic, [care[0], dict(care[1], LiveUs=0), *care[2:]])

        land = checkout.LAND_ADMISSION
        coupled = [span("evacuation-and-paid-ticket", 1000, 1, 2, 0)]
        totals = measured(land, coupled)
        self.assertEqual((totals["covered"], totals["coupledAssertionsCovered"], totals["liveTicks"],
                          totals["shortDirectCovered"], totals["allAtOrAboveThreshold"]), (1, 1, 1, 0, 1))
        self.assertEqual(measured(land, coupled, "reused")["coupledAssertionsCovered"], 0)
        self.assertEqual(measured(land, coupled, omit=True)["coupledAssertionsCovered"], 0)
        with self.assertRaisesRegex(ValueError, "gameplay spans"):
            measured(land, [dict(coupled[0], Name="unrelated")])
        history = "RECORDED DuelChecks.ActorStateChecks.LandAdmission 1 verified, 1 staged\n"
        fact = dict(Cargo=3, Evacuated=1, TicketRestored=True, Private=True, Debit=60, Price=60)
        def land_evidence(text, **facts):
            self.write_probe(log, land, [("evacuation-and-paid-ticket", dict(fact, **facts))], text)
            checkout.verify_reviewed_probe_outcomes(log, land, workspace.sha(log))

        land_evidence(history)
        land_evidence("PASS diagnostic changed\n" + history)
        # The family reader binds the actual staged recording independently.
        land_evidence("")
        for wrong in (dict(Private=False), dict(Evacuated=2), dict(Debit=59), dict(TicketRestored=False)):
            with self.assertRaises(ValueError):
                land_evidence(history, **wrong)

    @staticmethod
    def due_rows():
        def replay(tick):
            return ("replay-equivalence", dict(ScanTick=tick, IndexedTick=tick, ScanReplayTick=tick,
                                               IndexedReplayTick=tick, SameArchive=True))

        field = dict(Actors=20, Fee=12, Booked=12, Walking=True, Approaching=True,
                     FirstSpan=20, FirstBoarding=20, FinalSpan=40, FinalBoarding=40,
                     Refunded=True, RemainingPayment=0, StillApproaching=False)
        paid = dict(Duration=3, Fee=7, StockSpent=7, FirstCharge=1, FirstQueue=2, SecondCharge=0,
                    NewActors=1, RemainingJobs=0, Ticket=9, ReservationTicket=9, CompletionTicket=9,
                    ReservedAt=1, CompletedAt=4, ReservedPending=1, CompletedPending=0, Spawned=10,
                    WorkAfterStop=0, FarAfterStop=2)
        return {
            "IdleDueWork": [
                ("scan-idle", dict(Actors=130, Terrain=260, Spans=130, Boarding=130, Work=130, Standing=130, Far=65)),
                ("indexed-idle", dict(Actors=130, Terrain=0, Spans=0, Boarding=0, Work=0, Standing=2, Far=0)),
                replay(2),
            ],
            "RecordedFieldOrders": [
                ("scan-field", field), ("indexed-field", dict(field, FirstSpan=1, FirstBoarding=1,
                                                             FinalSpan=1, FinalBoarding=1)), replay(3),
            ],
            "PaidDueWork": [
                ("scan-paid", dict(paid, WorkAfterStop=21, FarAfterStop=12)), ("indexed-paid", paid), replay(5),
                ("paid-clock", dict(Initial=3, AfterStep=2, BadDuration=4, BadTick=6,
                                    RemainingJobs=0, RemainingTicks=0)),
            ],
            "LinkedProducerDeaths": [
                ("linked-producer-deaths", dict(Producers=2, Destroyed=2, Remaining=0, ExtraRebuilds=0)),
            ],
            "StaleMembership": [("membership-wake", dict(StaleWoke=False, CurrentWoke=True))],
            **{f"StandingProducers.Seat{seat}": [
                ("standing-producers", dict(Seat=seat, Rebuilds=1, Goal=4, Strength=4, Fee=52,
                                            StockSpent=52, HomeQueued=1, YardQueued=0)),
            ] for seat in (0, 1)},
        }

    def test_due_work_requires_actual_postconditions_and_both_visit_modes(self):
        log = self.folder / "due.log"
        mutations = {
            "IdleDueWork": (1, "Spans", 1),
            "RecordedFieldOrders": (0, "Refunded", False),
            "PaidDueWork": (1, "CompletionTicket", 99),
            "LinkedProducerDeaths": (0, "Destroyed", 1),
            "StaleMembership": (0, "StaleWoke", True),
            "StandingProducers.Seat0": (0, "Seat", 1),
            "StandingProducers.Seat1": (0, "Seat", 0),
        }
        for name, rows in self.due_rows().items():
            selector = "DUE_WORK." + name
            with self.subTest(selector=selector):
                self.write_probe(log, selector, rows, "PASS changed diagnostic\n")
                checkout.verify_reviewed_probe_outcomes(log, selector)
                self.write_probe(log, selector, rows, "A completely different diagnostic.\n")
                checkout.verify_reviewed_probe_outcomes(log, selector)
                index, field, value = mutations[name]
                bad_fact = deepcopy(rows)
                bad_fact[index][1][field] = value
                for bad in (rows[:-1], rows + rows[:1], bad_fact):
                    self.write_probe(log, selector, bad, "PASS original due work\n")
                    with self.assertRaises(ValueError):
                        checkout.verify_reviewed_probe_outcomes(log, selector)
                self.write_probe(log, selector, rows, source=selector + ".Other")
                with self.assertRaises(ValueError):
                    checkout.verify_reviewed_probe_outcomes(log, selector)

    def test_order_batches_requires_all_five_tickets_for_one_reviewed_case(self):
        catalogue = checkout.record(Path(checkout.__file__).with_name("checkout_inventory.json"))
        admissions = {row[0]: row[4] for row in catalogue["managedRoutes"]}
        owner = "EngagementChecks.Run"
        root = "case:public/ENGAGEMENT/" + owner
        selectors = [f"ENGAGEMENT.OrderBatches{suffix}" for suffix in (
            "Travel", "Growth", "PursuitInspection", "PursuitRetry", "PursuitStep")]
        reviewed = checkout.reviewed_gameplay(catalogue, admissions)
        obligation, = (case for case in reviewed["caseBindings"]
                       if case["root"] == root and case["predicate"] == "OrderBatches")
        self.assertIsNone(obligation["selector"])
        self.assertEqual(set(obligation["selectors"]), set(selectors))
        self.assertEqual(obligation["classification"], "short-direct")
        self.assertFalse(reviewed["allDueResolved"])

        log = self.folder / "order-batch-outcome.log"
        inspection = dict(Candidates=160, Phase="Idle")
        retry = dict(UnchangedFaults=2, Writes=2, MatchesScan=True)
        step = dict(OpeningTick=1, SingleTick=2, ParallelTick=2, ReferenceTick=2, Reports=8, LiveStorage=0)
        witnesses = (
            [("order-inspection", dict(inspection, Pursuit=False)),
             ("order-retry", dict(retry, Pursuit=False)), ("order-step", dict(step, Pursuit=False))],
            [("pursuit-growth", dict(InitialRows=488, FinalRows=520, Allocations=2, LiveStorage=0))],
            [("order-inspection", dict(inspection, Pursuit=True))],
            [("order-retry", dict(retry, Pursuit=True))],
            [("order-step", dict(step, Pursuit=True))],
        )
        for index, (selector, rows) in enumerate(zip(selectors, witnesses, strict=True)):
            self.write_probe(log, selector, rows, "PASS arbitrary family diagnostic\n")
            checkout.verify_reviewed_probe_outcomes(log, selector)
            self.write_probe(log, selector, rows)
            checkout.verify_reviewed_probe_outcomes(log, selector)
            bad_fact = deepcopy(rows)
            field, value = (("Pursuit", True), ("Allocations", 3), ("Candidates", 0),
                            ("UnchangedFaults", 1), ("Reports", 7))[index]
            bad_fact[0][1][field] = value
            for invalid in (rows[:-1], rows + rows[:1], witnesses[(index + 1) % len(witnesses)], bad_fact):
                self.write_probe(log, selector, invalid)
                with self.assertRaises(ValueError):
                    checkout.verify_reviewed_probe_outcomes(log, selector)
            self.write_probe(log, selector, rows, source=selectors[(index + 1) % len(selectors)])
            with self.assertRaises(ValueError):
                checkout.verify_reviewed_probe_outcomes(log, selector)

        for fault in ("missing", "duplicate", "swapped", "missing-probe", "retired-probe"):
            damaged = deepcopy(catalogue)
            bindings = damaged["reviewedGameplayDue"]["childSelectors"]
            first, second = [bindings.index([root, "OrderBatches", selector]) for selector in selectors[:2]]
            if fault == "missing":
                bindings.pop(first)
            elif fault == "duplicate":
                bindings[second] = bindings[first]
            elif fault == "swapped":
                bindings[second][2] = "ENGAGEMENT.PointCapacity"
            elif fault == "missing-probe":
                damaged["managedProbeChildren"][owner].remove("OrderBatchesTravel")
            else:
                damaged["managedProbeChildren"][owner].append("OrderBatches")
            with self.assertRaisesRegex(ValueError, "reviewed gameplay case selector|order batch probe expansion"):
                checkout.reviewed_gameplay(damaged, admissions)

        outcomes = {}
        for index, selector in enumerate(selectors):
            live = index in (0, 4)
            outcomes[selector] = dict(status="passed", timing=dict(
                CaseId=selector, Passed=True, Complete=live, Reason=None if live else "no-gameplay-boundary",
                SetupTicks=2, LiveTicks=3 if live else 0, LiveUs=12_500 if live else 0))

        def report(results):
            ready = dict(caseBindings=[deepcopy(obligation)], allDueResolved=False)
            checkout.account_gameplay_timing(ready, {"ENGAGEMENT": dict(cases=results)})
            totals = ready["timingCoverage"]
            self.assertEqual(totals["shortDirectCases"], 1)
            self.assertIsNone(totals["strictMajorityVerified"])
            return ready["caseBindings"][0]["timing"], totals

        timing, totals = report(dict(reversed(tuple(outcomes.items()))))
        self.assertEqual(timing, dict(disposition="at-or-above-threshold", setupTicks=10, liveTicks=6, liveUs=25_000))
        self.assertEqual((totals["shortDirectCovered"], totals["shortDirectAtOrAboveThreshold"], totals["allAtOrAboveThreshold"]), (1, 1, 0))
        for fault, disposition in (("missing", "no-current-evidence"), ("reused", "reused"),
                                   ("swapped", "unmatched-timing"), ("fake-ticks", "invalid-timing"),
                                   ("slow", "below-threshold")):
            damaged = deepcopy(outcomes)
            if fault == "missing":
                damaged.pop(selectors[2])
            elif fault == "reused":
                damaged[selectors[3]]["status"] = "reused"
            elif fault == "swapped":
                damaged[selectors[0]]["timing"], damaged[selectors[4]]["timing"] = (
                    damaged[selectors[4]]["timing"], damaged[selectors[0]]["timing"])
            elif fault == "fake-ticks":
                damaged[selectors[1]]["timing"]["LiveTicks"] = 3
            else:
                damaged[selectors[0]]["timing"]["LiveUs"] = 1
                damaged[selectors[4]]["timing"]["LiveUs"] = 12_501
            timing, totals = report(damaged)
            self.assertEqual(timing["disposition"], disposition)
            self.assertEqual(totals["allAtOrAboveThreshold"], 0)

    def test_dispatch_coverage_keeps_original_routes_and_saved_cases_distinct(self):
        catalogue = checkout.record(Path(checkout.__file__).with_name("checkout_inventory.json"))
        items = catalogue["inventory"]
        _, _, _, review = checkout.inventory(catalogue, items)
        coverage = review["dispatchCoverage"]
        routes = coverage["routes"]
        portable = set(catalogue["scope"]["portable"])
        admission = checkout.portable_gameplay_outcomes(review, portable)
        self.check_portable_gameplay_outcomes(portable)
        original = {root for roots in catalogue["originalManagedAdmissions"].values() for root in roots}
        self.assertEqual({root for root, row in routes.items() if row["original"]}, original)
        self.assertEqual(coverage["originalRoutes"], len(original))
        situation = checkout.SITUATION_CONTROL_ROOT
        self.assertTrue(routes[situation]["original"])
        self.assertEqual(routes[situation]["gameplayScope"], "supplemental-preparation-control")
        self.assertFalse(any(row["root"] == situation for row in review["caseBindings"]))
        self.assertEqual({row["predicate"] for row in review["supplemental"]["caseBindings"] if row["root"] == situation},
                         set(checkout.SITUATION_CONTROL_CASES))
        self.assertEqual({name: admission[situation, name] for name in checkout.SITUATION_CONTROL_CASES},
                         dict.fromkeys(checkout.SITUATION_CONTROL_CASES, "not-selected"))
        selector = "SCENARIOS.Scenario.SituationChecks"
        names = checkout.SITUATION_CONTROL_CASES
        observations = list(zip(names, (
            dict(CutTick=1, CutCursor=3, ContinuedTick=2, ContinuedCursor=5,
                 CancelledQueue=0, AdvancedQueue=149, RecipeBuilds=2),
            dict(Tick=2, RefundTick=1, NaturalStaged=False, AuthoredStaged=True, PaidTicket=101, RebookedTicket=102),
            dict(Seats=3, Tick=2, ForkTick=1, Builds=1, AllyControl=3, ThirdControl=4),
        ), strict=True))
        log = self.folder / "situations.log"
        claims = {}
        self.write_probe(log, selector, observations)
        checkout.scenario.case_log(log, claims=claims)
        self.assertEqual(claims, {selector: dict(children=list(names))})
        self.write_probe(log, selector, observations, prose="Changed diagnostic wording\n")
        checkout.scenario.case_log(log, claims=claims)
        self.assertEqual(claims, {selector: dict(children=list(names))})
        swapped = [(names[0], observations[1][1]), (names[1], observations[0][1]), observations[2]]
        for bad in (observations[1:], observations[::-1], swapped):
            self.write_probe(log, selector, bad, prose="PASS generic prose\n")
            with self.assertRaises(ValueError):
                checkout.scenario.case_log(log, claims={})
        substitute = deepcopy(catalogue)
        _, _, controls = next(row for row in substitute["reviewedGameplayDue"]["unbound"] if row[0] == situation)
        controls[0] = "substituted-original"
        with self.assertRaisesRegex(ValueError, "substituted or reclassified situation control"):
            checkout.inventory(substitute, items)
        self.assertEqual(coverage["supplementalRoutes"], len(routes) - len(original))
        carrier = routes["case:public/BOARD_LIBRARY/DuelChecks.CarryingChecks"]
        self.assertIn("BOARD_LIBRARY.carrying.loaded-thimble", carrier["cataloguedSelectors"])
        self.assertTrue(carrier["dynamicInput"])
        self.assertTrue(carrier["reviewedPredicates"])
        # Selector availability alone cannot imply predicate review.
        without_review = checkout.managed_dispatch_coverage(catalogue, items, [])
        unreviewed = without_review["routes"]["case:public/BOARD_LIBRARY/DuelChecks.CarryingChecks"]
        self.assertEqual(carrier["cataloguedSelectors"], unreviewed["cataloguedSelectors"])
        self.assertFalse(unreviewed["reviewedPredicates"])
        # TRAIL expands this same method to a short name. ESTUARY owns the intact probe.
        self.assertEqual(routes["case:public/ESTUARY/DuelChecks.RidgeAdminV2"]["cataloguedSelectors"],
                         ["ESTUARY.DuelChecks.RidgeAdminV2"])
        self.assertEqual(routes["case:public/TRAIL/DuelChecks.RidgeAdminV2"]["cataloguedSelectors"],
                         ["TRAIL.RidgeAdminV2"])
        opening = routes["case:public/SCALE_OPENING/DuelChecks.OpeningDeliveries"]
        self.assertEqual(opening["admission"], "official-aggregate-held")
        self.assertTrue(opening["dynamicInput"])
        self.assertEqual(opening["cataloguedSelectors"], [])
        self.assertEqual(coverage["execution"], {})
        self.assertEqual(coverage["serialParallelEquivalence"], "unmeasured")
        self.assertFalse(review["allDueResolved"])
        situations = {
            "BOARD_LIBRARY.carrying.loaded-thimble": ("source-faithful",),
            "BOARD_LIBRARY.unknown": ("unmapped",),
        }
        archive = routes["case:public/COMBAT_ARCHIVE/DuelChecks.CombatArchive"]
        issue = "COMBAT_ARCHIVE.CombatIssues"
        flight = "COMBAT_ARCHIVE.LiveFlightArchive"
        companion = "COMBAT_ARCHIVE.VerifyCombatArchiveApproach"
        sources = {selector: catalogue["scenarioInputs"][selector] for selector in (issue, flight, companion)}
        sources.update({"source-faithful": {"authoring-source": ["deposits.json"]},
                        "unmapped": {"unclaimed-source": ["original.rcm"]}})
        prefix = "Crossing/Tests/Fixtures/Scenarios/"
        sealed = {prefix + name: "a" * 64 for name in (
            "combat-archive-issues/deposits.json", "combat-archive-issues/original.rcm", "combat-archive-issues/source.json",
            "combat-archive-live-flight-approach/deposits.json",
            "combat-archive-live-flight-approach/contact.rcm", "combat-archive-live-flight-approach/original.rcm",
            "combat-archive-live-flight-approach/source.json", "authoring-source/deposits.json")}
        checkout.attach_saved_situations(coverage, situations, sources, sealed)
        self.assertEqual(carrier["savedSituations"], {
            "BOARD_LIBRARY.carrying.loaded-thimble": ("source-faithful",),
        })
        self.assertEqual(carrier["scenarioInputs"], {"BOARD_LIBRARY.carrying.loaded-thimble": {
            "direct": {}, "savedSituationAuthors": {"source-faithful": {"authoring-source": ["deposits.json"]}}}})
        approach = {"combat-archive-live-flight-approach": ["deposits.json", "contact.rcm", "original.rcm", "source.json"]}
        self.assertEqual(archive["scenarioInputs"], {
            issue: dict(direct={"combat-archive-issues": ["deposits.json", "original.rcm", "source.json"]}, savedSituationAuthors={}),
            flight: dict(direct=approach, savedSituationAuthors={}),
            companion: dict(direct=approach, savedSituationAuthors={}),
        })
        self.assertNotIn(companion, {case["selector"] for case in review["caseBindings"]})
        self.assertEqual(coverage["savedSituationSelectorsWithoutCataloguedBinding"], ["BOARD_LIBRARY.unknown"])
        self.assertEqual(coverage["scenarioInputBindingsWithoutCataloguedConsumer"], ["unmapped"])
        self.assertEqual(coverage["execution"], {})
        for leaf in ("combat-archive-issues/deposits.json", "combat-archive-live-flight-approach/contact.rcm",
                     "combat-archive-live-flight-approach/deposits.json"):
            missing = dict(sealed)
            del missing[prefix + leaf]
            with self.assertRaisesRegex(ValueError, "Missing sealed scenario input.*" + leaf):
                checkout.attach_saved_situations(deepcopy(coverage), situations, sources, missing)

        for fault in ("duplicate", "orphan"):
            damaged = deepcopy(catalogue)
            expansions = damaged["managedProbeChildren"]
            children = expansions["DuelChecks.CarryingChecks"]
            if fault == "duplicate":
                children.append(children[0].upper())
            else:
                expansions["DuelChecks.MissingOwner"] = [children[0]]
            with self.subTest(fault=fault), self.assertRaisesRegex(ValueError, "catalogued selector|Unbound managed"):
                checkout.inventory(damaged, items)

    def check_portable_gameplay_outcomes(self, portable):
        reviewed_root = "case:public/DEMO/Reviewed"
        exact_root = "case:public/ROSTER_SCHEMA/MatchSchema.Check"
        held_root = "case:public/OFFICIAL/Full"
        held_opening = "case:r55/official-opening"
        ordinary_opening = "case:r55/ordinary-opening"
        opening_assertion = "assert:r55/opening/delivery"
        original = dict(original=True, admission="ordinary", provider="DEMO")
        case = dict(root=reviewed_root, predicate="delivery", selector="DEMO.Deliver", execution="passed")
        draws = ("DEMO.Open.0", "DEMO.Fog.0")
        exact = "ROSTER_SCHEMA.MatchSchema.Check"
        gameplay = dict(
            caseBindings=[case, dict(case, predicate="recovery", selector="DEMO.Recover")],
            supplemental=dict(caseBindings=[]),
            dispatchCoverage=dict(routes={
                reviewed_root: dict(original, cataloguedSelectors=["DEMO.Deliver", "DEMO.Recover", *draws]),
                exact_root: dict(original, provider="ROSTER_SCHEMA", cataloguedSelectors=[],
                                 cataloguedAggregateOwner=exact),
                held_root: dict(original, admission="official-aggregate-held", cataloguedSelectors=[]),
            }, execution={"DEMO": dict(cases={selector: dict(status="passed") for selector in draws}),
                          "ROSTER_SCHEMA": dict(cases={exact: dict(status="passed")})}, directReaders=[exact]),
            openingCoverage=dict(templates={
                held_opening: dict(state="official-held"),
                ordinary_opening: dict(state="partition-executed", assertions=[opening_assertion]),
            }),
        )
        required = frozenset({(reviewed_root, "delivery"), (reviewed_root, "recovery"), (exact_root, ""),
                              (ordinary_opening, opening_assertion), *((reviewed_root, draw) for draw in draws)})
        self.assertEqual(checkout.portable_gameplay_outcomes(gameplay, portable, required=required),
                         dict.fromkeys(required, "passed"))

        crossing = deepcopy(gameplay)
        root, predicate = checkout.OPENING_SITING
        identity = "case:r55/siting/615C/selected-crossing"
        crossing["openingCoverage"]["templates"][identity] = dict(state="instance-coverage-unknown",
                                                                  assertions=["assert:r55/escrow/witness"])
        crossing["openingCoverage"]["membership"] = dict(instances={identity: dict(managedCase=[root, predicate])})
        crossing["dispatchCoverage"]["routes"][root] = dict(original=False, admission=next(iter(portable)))
        binding = dict(root=root, predicate=predicate, execution="not-selected", selector=checkout.SELECTED_CROSSING)
        crossing["caseBindings"].append(binding)
        key = (identity, "assert:r55/escrow/witness")
        self.assertEqual(checkout.portable_gameplay_outcomes(crossing, portable)[key], "not-selected")
        binding["execution"] = "passed"
        ticket = dict(status="passed", verifiedChildren=list(checkout.CROSSING_RESULTS))
        crossing["dispatchCoverage"]["execution"]["SITING"] = dict(cases={checkout.SELECTED_CROSSING: ticket})
        self.assertEqual(checkout.portable_gameplay_outcomes(crossing, portable)[key], "passed")
        ticket["verifiedChildren"].pop(0)
        with self.assertRaisesRegex(ValueError, "first-fit"):
            checkout.portable_gameplay_outcomes(crossing, portable)

        no_reader = deepcopy(gameplay)
        del no_reader["dispatchCoverage"]["directReaders"]
        self.assertEqual(checkout.portable_gameplay_outcomes(no_reader, portable)[exact_root, ""], "unsupported")
        with self.assertRaisesRegex(ValueError, r"Incomplete portable gameplay.*ROSTER_SCHEMA/MatchSchema\.Check"):
            checkout.portable_gameplay_outcomes(no_reader, portable, required=required)
        missing_direct = deepcopy(gameplay)
        missing_direct["dispatchCoverage"]["execution"]["ROSTER_SCHEMA"]["cases"].clear()
        self.assertEqual(checkout.portable_gameplay_outcomes(missing_direct, portable)[exact_root, ""], "incomplete")

        missing_draw = deepcopy(gameplay)
        del missing_draw["dispatchCoverage"]["execution"]["DEMO"]["cases"][draws[1]]
        with self.assertRaisesRegex(ValueError, r"Incomplete portable gameplay.*DEMO\.Fog\.0"):
            checkout.portable_gameplay_outcomes(missing_draw, portable, required=required)

        for problem in ("missing assertion", "duplicate assertion", "unbound assertion", "missing result",
                        "unsupported opening", "missing exact case", "aggregate only"):
            damaged = deepcopy(gameplay)
            first = damaged["caseBindings"][0]
            dispatch = damaged["dispatchCoverage"]
            if problem == "missing assertion":
                damaged["caseBindings"].pop()
            elif problem == "duplicate assertion":
                damaged["caseBindings"].append(first)
            elif problem == "unbound assertion":
                first["selector"] = None
            elif problem == "missing result":
                first["execution"] = "not-selected"
            elif problem == "unsupported opening":
                damaged["openingCoverage"]["templates"][ordinary_opening]["state"] = "instance-coverage-unknown"
            elif problem == "missing exact case":
                dispatch["execution"]["ROSTER_SCHEMA"]["cases"].clear()
            else:
                dispatch["execution"]["ROSTER_SCHEMA"]["cases"] = {"ROSTER_SCHEMA": dict(status="passed")}
            with self.subTest(problem=problem), self.assertRaisesRegex(
                    ValueError, "Incomplete portable gameplay case or assertion|Duplicate portable gameplay assertion"):
                checkout.portable_gameplay_outcomes(damaged, portable, required=required)

    def test_saved_situation_aggregate_owners_keep_exact_route_and_input_bindings(self):
        catalogue = checkout.record(Path(checkout.__file__).with_name("checkout_inventory.json"))
        items = deepcopy(catalogue["inventory"])
        for provider in ("SITING", "RIDGE_FOCUS", "RIDGE_MANAGED", "BOARD_LIBRARY"):
            items[provider]["localFamilies"] = provider in ("RIDGE_MANAGED", "SITING", "BOARD_LIBRARY", "RIDGE_FOCUS")
        coverage = checkout.managed_dispatch_coverage(catalogue, items, [])
        routes = coverage["routes"]
        direct = "RIDGE_MANAGED.DuelChecks.SiteTrial"
        leaf = direct + ".CompactCrossing"
        site = "SITING.DuelChecks.SiteTrial"
        site_leaf = site + ".FreeReservations.Held"
        focus = "RIDGE_FOCUS.DuelChecks.SiteTrial"
        focused_leaf = focus + ".DisplacedPickup"
        reach = "RIDGE_FOCUS.DuelChecks.ReachChecks"
        aggregates = ("ARCHIVE_ASYNC.DuelChecks.ArchiveAsyncChecks", "EVENT_BATCH.EventBatchChecks.Run")

        def owner(key):
            return routes["case:public/" + key.replace(".", "/", 1)]

        saved = {key: ("named-situation",) for key in (leaf, site_leaf, focused_leaf, reach, *aggregates)}
        wrong = ("SITING.DuelChecks.ReachChecks", "BOARD_LIBRARY.DuelChecks.CarryingChecks",
                 "ridge_focus.DuelChecks.SiteTrial", focus)
        saved.update({key: ("unclaimed",) for key in wrong})
        sources = {"named-situation": {"owned-source": ["deposits.json"]},
                   "unclaimed": {"wrong-source": ["original.rcm"]}}
        path = "Crossing/Tests/Fixtures/Scenarios/owned-source/deposits.json"
        before = deepcopy(coverage)
        checkout.attach_saved_situations(coverage, saved, sources, {path: "c" * 64})

        self.assertIn(leaf, owner(direct)["cataloguedSelectors"])
        self.assertNotIn(direct, owner(direct)["cataloguedSelectors"])
        deployments = [f"FreeDeployment.{board}.{economy}.{stock}{partition}"
                       for board in ("Wide", "Compact")
                       for economy in ("Standard", "Expanded")
                       for stock in ("Normal", "Rich")
                       for partition in ((".0", ".1", ".2", ".3")
                                         if (board, economy) == ("Compact", "Expanded") else ("",))]
        expected = ["CompactCrossing", "HaulFrontage", "DisplacedPickup", *deployments,
                    "PaidDeploymentLots", "AutonomousSites", "FreeReservations.0", "FreeMemory.0",
                    "FreeReservations.1", "FreeMemory.1", "FreeReservations.Held",
                    "FreeSupply", "FreeBankChecks", "FreeCampus", "TerrainOccupancy"]
        self.assertCountEqual(owner(direct)["cataloguedSelectors"], [direct + "." + name for name in expected])
        self.assertCountEqual(owner(site)["cataloguedSelectors"], [site + "." + name for name in expected])
        self.assertNotIn("cataloguedAggregateOwner", owner(site))
        self.assertNotIn("cataloguedAggregateOwner", owner(direct))
        self.assertCountEqual(owner(focus)["cataloguedSelectors"], [focus + "." + name for name in expected])
        self.assertNotIn("cataloguedAggregateOwner", owner(focus))
        self.assertEqual(owner(reach)["cataloguedSelectors"], [reach])
        self.assertNotIn("cataloguedAggregateOwner", owner(reach))
        for key in aggregates:
            self.assertEqual(owner(key)["cataloguedAggregateOwner"], key)
            self.assertEqual(owner(key)["cataloguedSelectors"], [])
        for key in (leaf, site_leaf, focused_leaf, reach, *aggregates):
            route = owner({leaf: direct, site_leaf: site, focused_leaf: focus}.get(key, key))
            self.assertEqual(route["savedSituations"], {key: ("named-situation",)})
            self.assertEqual(route["scenarioInputs"], {key: {
                "direct": {}, "savedSituationAuthors": {"named-situation": sources["named-situation"]}}})
        self.assertNotIn("savedSituations", owner(wrong[1]))
        self.assertEqual(coverage["savedSituationSelectorsWithoutCataloguedBinding"], sorted(wrong))
        self.assertEqual(coverage["scenarioInputBindingsWithoutCataloguedConsumer"], ["unclaimed"])
        for key in ("originalRoutes", "supplementalRoutes", "cataloguedSelectors", "execution"):
            self.assertEqual(coverage[key], before[key])

        with self.assertRaisesRegex(ValueError, "Missing sealed scenario input"):
            checkout.attach_saved_situations(deepcopy(before), saved, sources, {})
        duplicate = deepcopy(before)
        row = duplicate["routes"]["case:public/" + direct.replace(".", "/", 1)]
        row["cataloguedSelectors"].append(aggregates[0])
        with self.assertRaisesRegex(ValueError, "Ambiguous saved situation binding"):
            checkout.attach_saved_situations(duplicate, saved, sources, {path: "c" * 64})

    def test_held_duel_match_families_bind_actual_saved_cases_without_local_dispatch(self):
        catalogue = checkout.record(Path(checkout.__file__).with_name("checkout_inventory.json"))
        saved = workspace.situation_catalogue((workspace.ROOT / workspace.SITUATION_CATALOGUE).read_bytes())
        coverage = checkout.managed_dispatch_coverage(catalogue, catalogue["inventory"], [])
        routes = coverage["routes"]
        held = "case:public/DUEL_MANAGED/"
        crew = ("DUEL_MANAGED.CrewChecks", "RIDGE_MANAGED.DuelChecks.CrewChecks",
                "RIDGE_SCENARIOS.DuelChecks.CrewChecks")
        retake = ("DUEL_MANAGED.RetakeChecks.RECOVERY_FIRST", "DUEL_MANAGED.RetakeChecks.RECOVERY_SECOND")
        substituted = "DUEL_MANAGED.DuelChecks.CrewChecks"
        selected = {key: saved[key] for key in (*crew, *retake)}
        selected[substituted] = saved[crew[0]]
        checkout.attach_saved_situations(coverage, selected, {}, {})

        crew_route = routes[held + "CrewChecks"]
        self.assertEqual(crew_route["owner"], "DuelChecks.CrewChecks")
        self.assertEqual(crew_route["cataloguedAggregateOwner"], crew[0])
        self.assertEqual(crew_route["savedSituations"], {crew[0]: ("crew-veteran-opening",)})
        for key in crew[1:]:
            local = [row for row in routes.values() if key in row["cataloguedSelectors"]]
            self.assertEqual(len(local), 1)
            self.assertEqual(local[0]["savedSituations"], {key: selected[key]})
            self.assertNotEqual(local[0]["admission"], "official-aggregate-held")
        retake_route = routes[held + "RetakeChecks"]
        refit_route = routes[held + "LastRefit"]
        self.assertEqual(retake_route["savedSituations"], {key: saved[key] for key in retake})
        self.assertTrue(set(retake).issubset(retake_route["cataloguedAggregateFamilies"]))
        self.assertIn("DUEL_MANAGED.RetakeChecks.REFIT_FIRST_INTERRUPTED", refit_route["cataloguedAggregateFamilies"])
        self.assertNotIn("savedSituations", refit_route)
        for row in (crew_route, retake_route, refit_route):
            self.assertEqual(row["cataloguedSelectors"], [])
            self.assertEqual(row["admission"], "official-aggregate-held")
        for family in ("RidgeCapacity", "RidgeSiege.finished", "RidgeSiege.unfinished"):
            self.assertEqual(routes[held + family]["cataloguedAggregateOwner"], "DUEL_MANAGED." + family)
        self.assertEqual(coverage["savedSituationSelectorsWithoutCataloguedBinding"], [substituted])
        self.assertNotIn("DUEL_MANAGED", checkout.scenario.direct_owners(catalogue))
        self.assertEqual(coverage["execution"], {})

        damaged = deepcopy(catalogue)
        row = next(row for row in damaged["managedRoutes"] if row[0] == held + "CrewChecks")
        row[2] = "DuelChecks.TrainingChecks"
        with self.assertRaisesRegex(ValueError, "substituted DUEL_MANAGED route owner"):
            checkout.managed_dispatch_coverage(damaged, damaged["inventory"], [])

        refit_route["cataloguedAggregateFamilies"].append(retake[0])
        with self.assertRaisesRegex(ValueError, "Ambiguous saved situation binding"):
            checkout.attach_saved_situations(coverage, selected, {}, {})

    def test_opening_partition_reconciles_realized_draws_with_frozen_templates(self):
        catalogue = checkout.record(Path(checkout.__file__).with_name("checkout_inventory.json"))
        static = checkout.opening_inventory(catalogue, checkout.scenario.OPENING_SUITES | {"STANDARD"})
        self.assertEqual((static["templateCount"], static["assertionGroupCount"]), (37, 110))
        self.assertIsNone(static["executedPartition"])
        fixed = static["membership"]
        siting = "case:r55/siting/615C/selected-crossing"
        self.assertEqual(set(fixed["instances"]), {
            "case:r55/memory/68231W/remembered", "case:r55/manual/68231W/seat-0",
            "case:r55/manual/68231W/seat-1", siting})
        self.assertEqual(fixed["instances"][siting]["managedCase"],
                         ["case:public/SITING/DuelChecks.SiteTrial", "CompactCrossing"])
        self.assertEqual(len(fixed["pendingTemplates"]), 28)
        self.assertEqual(len(fixed["surveyQueries"]), 5)
        self.assertIn("assert:r55/slip/after-loss", static["templates"][
            "case:r55/opportunity/615C/request-{d}/walk"]["assertions"])
        parts = self.folder / "parts"
        authority = f'survey={"A" * 16} scale={"B" * 64} capacity=capacity/1/128/64/128/64 rules=1A87CBB6'
        controls = f'OPENINGS verified {"C" * 64}'
        jobs = []

        def case(name, board, marker, *, occupied):
            family = "OpeningDeliveries." + name
            key = "SCALE_OPENING." + family
            jobs.append(dict(key=key, suite="SCALE_OPENING", survey=board))
            folder = parts / key
            folder.mkdir(parents=True)
            lines = [marker, f"FAMILY {key} passed elapsed_us=12", controls]
            if occupied:
                history = folder / "records/simulator/completed/history.rcm"
                history.parent.mkdir(parents=True)
                history.write_bytes(key.encode())
                lines.append(f"RECORDED {family} 1 verified, 0 staged")
            (folder / "output.log").write_text("\n".join(lines) + "\n")

        def played(board, kind, draw, suffix, *, saved=False):
            name = f"{kind}.{board}.request-{draw}.{suffix}"
            identity = "case:r55/" + name.replace(".", "/")
            # Both unmodified requests and legal substituted draws are preserved.
            assignment = f'0 substitution="blocked approach"' if draw else '0 substitution=null'
            if saved:
                marker = f'OPENING CASE {identity} requested={draw} assigned=0 homes=0,30 {authority} source={"E" * 64} cursor=0/2'
            else:
                marker = f'OPENING CASE {identity} requested={draw} assigned={assignment} homes=0,30 {authority} opening={"D" * 64}'
            case(name, board, marker, occupied=True)

        for board in ("68231W", "68231C", "615W", "615C"):
            case(f"opportunity.{board}.header", board, f"OPENING SURVEY board={board} draws=2 {authority}",
                 occupied=False)
            for draw in range(2):
                played(board, "opportunity", draw, "walk")
                played(board, "opportunity", draw, "journey")
                if board == "68231W":
                    for slot in range(1, 6):
                        played(board, "delivery", draw, f"slot-{slot}", saved=draw == 1 and slot == 5)

        # Public discovery supplies membership only. Two ordered requests
        # per survey, the two widths' scouts and the configured privacy arms.
        from feature_evidence import verify_direct_outcomes
        owner = "Checks.CheckOpeningPartition"
        standard = ("opening-census/standard", dict(Seeds=8))
        rows = [("opening-census/ticket/" + job["key"].split(".", 1)[1],
                 dict(Selector=job["key"], Board=job["survey"])) for job in jobs]
        for seed in (68231, 615, 890, 0, 1, 7721, 613):
            for width, compact in (("C", True), ("W", False)):
                board = str(seed) + width
                profile = f"SCALE.OpeningProfile.{seed}.{'compact' if compact else 'wide'}"
                rows.append(("opening-census/survey/" + board, dict(
                    Board=board, Seed=seed, Compact=compact, Draws=2, Homes=[0, 30],
                    Survey="A" * 16, Scale="B" * 64, Capacity="capacity/1/128/64/128/64",
                    Rules="1A87CBB6", Profile=None if seed == 613 else profile)))

        frozen = dict(Survey="A" * 16, Scale="B" * 64, Rules="1A87CBB6", DepositRowsSha256="e" * 64)
        returns = ("opening-census/standard-first-returns",
                   dict(**frozen, Capacity="capacity/1/128/64/128/64", Homes=[0, 30], Games=[[0, 0, 0, 30]]))

        def census(records, origin=returns):
            end = ("case-complete", dict(Owner=owner, Passed=True))
            with patch.object(checkout, "standard_first_return_authority", return_value=frozen):
                result = verify_direct_outcomes("CHECK_PARTITION", [owner], [*records, standard, origin, end])
            self.assertEqual(result["owners"], (owner,))
            return result["openingCoverage"]

        queried = census(reversed(rows))
        self.assertEqual(len(queried["membership"]["instances"]), 4 + 26 + 24 + 16 + 4 + 1)
        self.assertEqual(queried["membership"]["pendingTemplates"], [])
        self.assertIsNone(queried["executedPartition"])
        self.assertTrue(queried["allDueResolved"])
        self.assertEqual(queried["standardEconomy"]["state"], "official-held")
        self.assertEqual(queried["standardFirstReturns"], returns[1])
        self.assertNotIn("freshTimings", queried)
        for field, value, reason in (("DepositRowsSha256", "f" * 64, "sealed Standard first-return origin"),
                                     ("Homes", [30, 0], "first-return opening census"),
                                     ("Games", [[0, 1, 0, 30]], "changed the assigned homes"),
                                     ("Games", [[0, 0, 0, 30], [0, 0, 0, 30]], "duplicated Standard paired"),
                                     ("Games", [], "Missing or changed Standard paired")):
            with self.subTest(field=field, value=value), self.assertRaisesRegex(ValueError, reason):
                census(rows, (returns[0], dict(returns[1], **{field: value})))
        with self.assertRaisesRegex(ValueError, "first-return opening census"):
            census(rows, ("irrelevant", returns[1]))
        for invalid in (rows[1:], rows + [rows[-1]], rows[:-1],
                        [(rows[0][0], dict(rows[0][1], Board="615W")), *rows[1:]],
                        [*rows[:-1], (rows[-1][0], dict(rows[-1][1], Draws=6))]):
            with self.assertRaisesRegex(ValueError, "opening census"):
                census(invalid)

        def verify(selection=jobs):
            return checkout.verify_opening_partition(catalogue, selection, parts)

        proof = verify(jobs[::-1])
        instances = proof["executedPartition"]["instances"]
        self.assertEqual(len(instances), 30)
        membership = proof["membership"]
        self.assertEqual(len(membership["instances"]), 38)  # 26 journeys, 8 profile draws, 4 fixed.
        self.assertEqual(len(membership["pendingTemplates"]), 11)  # 8 profiles and 3 gameplay templates in Standard.
        self.assertFalse(set(membership["surveyQueries"]) & membership["instances"].keys())
        profiles = {name for name, row in membership["instances"].items() if name.startswith("case:r55/profile/")}
        self.assertEqual(profiles, {f"case:r55/profile/{board}/request-{draw}"
                                    for board in ("68231W", "68231C", "615W", "615C") for draw in (0, 1)})
        self.assertTrue(all(membership["instances"][name]["classification"] == "short-direct" for name in profiles))
        self.assertEqual(instances["case:r55/delivery/68231W/request-1/slot-5"]["assigned"], 0)
        self.assertEqual(instances["case:r55/delivery/68231W/request-1/slot-5"]["source"], "E" * 64)
        self.assertEqual(proof["templates"]["case:r55/profile/68231W/request-{d}"]["state"], "official-held")
        self.assertEqual(proof["templates"]["case:r55/siting/615C/selected-crossing"]["state"],
                         "instance-coverage-unknown")
        self.assertFalse(proof["allDueResolved"])
        root, predicate = checkout.OPENING_SITING
        report = dict(caseBindings=[dict(root=root, predicate=predicate, selector=None,
                                         classification="eligible-candidate")],
                      allDueResolved=False, openingCoverage=static)
        checkout.account_gameplay_timing(report, {})
        self.assertEqual(report["timingCoverage"]["opening"], dict(
            knownDue=4, managedAlias=1, pendingTemplates=28, standardEconomy="official-held",
            atOrAboveThreshold=0, eligibleCases=3, shortDirectCases=1))
        report["openingCoverage"] = proof
        checkout.account_gameplay_timing(report, {})
        self.assertEqual(report["timingCoverage"]["opening"], dict(
            knownDue=38, managedAlias=1, pendingTemplates=11, standardEconomy="official-held",
            atOrAboveThreshold=0, eligibleCases=29, shortDirectCases=9))
        self.assertIsNone(report["timingCoverage"]["allDue"])
        # Even if the remaining root provenance is later resolved, the old
        # denominator of just the aliased managed case cannot pass.
        for opening in (static, proof):
            with self.assertRaisesRegex(ValueError, "Original opening gameplay membership is unresolved"):
                checkout.account_gameplay_timing(dict(report, allDueResolved=True, allDue=1,
                                                     openingCoverage=opening), {})
        without_siting = dict(report, caseBindings=[])
        with self.assertRaisesRegex(ValueError, "Missing canonical managed opening gameplay member"):
            checkout.account_gameplay_timing(without_siting, {})
        with self.assertRaisesRegex(ValueError, "realized opening cases"):
            verify(jobs[:-1])
        with self.assertRaisesRegex(ValueError, "Duplicate realized opening"):
            verify(jobs + jobs[:1])
        with self.assertRaisesRegex(ValueError, "one authoritative opening partition"):
            verify([*jobs[:-1], dict(jobs[-1], suite="SCALE")])
        with self.assertRaisesRegex(ValueError, "substituted survey"):
            verify([*jobs[:-1], dict(jobs[-1], survey="68231W")])
        history = parts / jobs[-1]["key"] / "records/simulator/completed/history.rcm"
        history.rename(saved := self.folder / "unaligned.rcm")
        try:
            with self.assertRaisesRegex(ValueError, "Missing or changed opening replay"):
                verify()
        finally:
            saved.rename(history)

        header = parts / jobs[0]["key"] / "output.log"
        occupied = parts / jobs[1]["key"] / "output.log"
        raw = occupied.read_text()
        self.assertIn("opening=" + "D" * 64, raw)
        occupied.write_text(raw.replace("opening=" + "D" * 64, "opening=" + "F" * 64, 1))
        try:
            with self.assertRaisesRegex(ValueError, "Changed or duplicate authoritative opening partition"):
                checkout.verify_opening_partition(catalogue, jobs, parts, coverage=deepcopy(proof))
        finally:
            occupied.write_text(raw)
        for path, old, new, reason in (
            (header, "draws=2", "draws=6", "realized opening cases"),
            (header, "draws=2", "draws=3", "Invalid opening draw count"),
            (header, "board=68231W", "board=615W", "Invalid opening draw count"),
            (occupied, "rules=1A87CBB6", "rules=1A87CBB7", "Changed survey, rules"),
            (occupied, "substitution=null", 'substitution="wrong"', "Changed occupied opening"),
        ):
            with self.subTest(field=old):
                raw = path.read_text()
                self.assertIn(old, raw)
                path.write_text(raw.replace(old, new, 1))
                try:
                    with self.assertRaisesRegex(ValueError, reason):
                        verify()
                finally:
                    path.write_text(raw)
        current = {job["key"] for job in jobs}
        def timed(job, branch, elapsed=None, *, actors=20, held=0, accepted=1):
            path = parts / job["key"] / "output.log"
            original = path.read_text()
            payload = f"FAMILY {job['key']} passed"
            start = original.index(payload)
            complete = elapsed is not None
            fields = dict(LiveUs=elapsed or 0, LiveTicks=24 if complete else 0,
                          HeldSteps=held, ActorRows=actors if complete else 0,
                          AcceptedOrders=accepted if complete else 0, RejectedOrders=0)
            metric = dict(Schema=2, CaseId=job["key"], Passed=True, Complete=complete,
                          Reason=None if complete else "unattributed-live-step", SpanCount=int(complete),
                          SetupTicks=3, SetupUs=1, VerifyUs=0, WallUs=1 + fields["LiveUs"], **fields)
            evidence = "SCENARIO_TIMING " + json.dumps(metric) + "\n"
            if complete:
                evidence += "SCENARIO_SPAN " + json.dumps(dict(Schema=1, CaseId=job["key"], Name=branch, **fields)) + "\n"
            path.write_text(original[:start] + evidence + original[start:])
            return path, original

        for job, branch, elapsed, extra in (
                (jobs[0], "walk", 100_000, {}), (jobs[1], "delivery", 100_000, {}),
                (jobs[1], "walk", 100_000, dict(actors=0)), (jobs[1], "walk", 100_000, dict(held=1)),
                (jobs[1], "walk", 100_000, dict(accepted=0))):
            with self.subTest(branch=branch, evidence=extra):
                path, prior_log = timed(job, branch, elapsed, **extra)
                try:
                    with self.assertRaisesRegex(ValueError, "occupied opening span"):
                        checkout.verify_opening_partition(catalogue, jobs, parts, fresh_keys=current)
                finally:
                    path.write_text(prior_log)
        walk, journey = jobs[1:3]
        delivery = next(job for job in jobs if job["key"].endswith("request-1.slot-5"))
        timed(walk, "walk", 100_000)
        timed(journey, "journey")
        timed(delivery, "delivery", 100_001)
        fresh = checkout.verify_opening_partition(catalogue, jobs, parts, fresh_keys=current)
        self.assertEqual(fresh["membership"], proof["membership"])
        self.assertEqual(fresh["freshTimings"], {
            "case:r55/opportunity/68231W/request-0/walk": dict(setupTicks=3, liveTicks=24, liveUs=100_000),
            "case:r55/delivery/68231W/request-1/slot-5": dict(setupTicks=3, liveTicks=24, liveUs=100_001),
        })
        self.assertEqual(checkout.verify_opening_partition(catalogue, jobs[::-1], parts,
                                                           coverage=fresh, fresh_keys=current), fresh)
        report["openingCoverage"] = fresh
        checkout.account_gameplay_timing(report, {})
        timing = report["timingCoverage"]
        self.assertEqual((timing["allAtOrAboveThreshold"], timing["covered"], timing["setupTicks"]), (1, 2, 6))
        self.assertEqual((timing["opening"]["measured"], timing["opening"]["knownDue"]), (2, 38))
        report["openingCoverage"] = checkout.verify_opening_partition(catalogue, jobs, parts)
        self.assertNotIn("freshTimings", report["openingCoverage"])
        checkout.account_gameplay_timing(report, {})
        self.assertEqual(report["timingCoverage"]["allAtOrAboveThreshold"], 0)
        self.check_opening_profile_and_standard_membership(proof, authority)
        damaged = deepcopy(catalogue)
        damaged["openingAssertions"].pop()
        with self.assertRaisesRegex(ValueError, "Unbound opening assertion group"):
            checkout.opening_inventory(damaged, checkout.scenario.OPENING_SUITES)
        damaged = deepcopy(catalogue)
        damaged["openingManagedCases"][siting][1] = "HaulFrontage"
        with self.assertRaisesRegex(ValueError, "canonical managed opening case"):
            checkout.opening_inventory(damaged, checkout.scenario.OPENING_SUITES)

    def check_opening_profile_and_standard_membership(self, partition, authority):
        profile = self.folder / "profile.log"
        selector = "SCALE.OpeningProfile.0.compact"
        valid = f"OPENING SURVEY board=0C draws=2 {authority}\nOPENING PROFILE 0,1\n"
        profile.write_text(valid)
        board, row = checkout.opening_profile_authority(profile, selector)
        self.assertEqual((board, row["draws"]), ("0C", 2))
        for change in (valid.replace("0,1", "0,0"), valid.replace("0C", "0W"),
                       valid.replace("draws=2", "draws=6"), valid.splitlines()[0], valid + valid):
            profile.write_text(change)
            with self.assertRaisesRegex(ValueError, "changed opening profile"):
                checkout.opening_profile_authority(profile, selector)
        staged = deepcopy(partition)
        checkout.attach_opening_profiles(staged, {board: row})
        checkout.attach_opening_profiles(staged, {board: row})
        self.assertEqual(len(staged["membership"]["instances"]), 40)
        with self.assertRaisesRegex(ValueError, "changed original opening profile"):
            checkout.attach_opening_profiles(staged, {board: dict(row, rules="FFFFFFFF")})

        survey = "A" * 16
        homes = [3, 11, 24]
        frozen = dict(Survey=survey, Scale="B" * 64, Rules="1A87CBB6", DepositRowsSha256="a" * 64)
        report = [
            ("seeds", dict(Count=2)),
            ("returns", dict(**frozen, Capacity="capacity/1/128/64/128/64",
                             Homes=homes, Games=[[0, 1, 3, 24], [2, 2, 11, 3]])),
            ("privacy", dict(Seed=0, Survey=survey, Draws=6, Seats=2, Compared=12)),
            ("privacy", dict(Seed=1, Survey=survey, Draws=6, Seats=2, Compared=12)),
            *(("travel", dict(Board=width, Survey=survey, Homes=homes,
                             Travelled=[[0, 0], [0, 1], [1, 0], [1, 1]])) for width in ("613C", "613W")),
        ]
        standard = self.folder / "standard.log"

        economy = "RECORDED LiveEconomy 3 verified, 2 staged\n"

        def attach(rows, economy_line=economy, *, starting=staged):
            standard.write_text(economy_line + "".join(f"OPENING STANDARD {name} {json.dumps(facts)}\n"
                                                       for name, facts in rows))
            with patch.object(checkout, "standard_first_return_authority", return_value=frozen):
                return checkout.attach_standard_openings(deepcopy(starting), standard)

        good = attach(report)
        self.assertEqual(good["standardEconomy"], dict(root=checkout.STANDARD_LIVE_ECONOMY[0],
                                                      predicate="LiveEconomy", state="recorded"))
        for wrong_record in ("", economy + economy, economy.replace("2 staged", "4 staged")):
            with self.subTest(wrong_record=wrong_record):
                with self.assertRaisesRegex(ValueError, "invalid Standard live economy history"):
                    attach(report, wrong_record)
        names = good["membership"]["instances"].keys() - staged["membership"]["instances"].keys()
        self.assertEqual(names, {
            "case:r55/standard/0/first-return/request-0", "case:r55/standard/0/first-return/request-2",
            *(f"case:r55/standard/seed-{seed}/privacy-seat-{seat}" for seed in (0, 1) for seat in (0, 1)),
            *(f"case:r55/standard/{board}/request-{draw}/seat-{seat}"
              for board in ("613C", "613W") for draw in (0, 1) for seat in (0, 1)),
        })
        self.assertEqual(good["templates"], staged["templates"])
        self.assertFalse(good["allDueResolved"])

        prospective = deepcopy(good)
        prospective["standardEconomy"]["state"] = "official-held"
        prospective["standardFirstReturns"] = report[1][1]
        for key, member in prospective["membership"]["instances"].items():
            if key.startswith("case:r55/standard/seed-"):
                member.pop("survey")
        confirmed = attach([report[1], report[0], *report[2:]], starting=prospective)
        self.assertEqual(confirmed["membership"], good["membership"])
        self.assertEqual(confirmed["standardEconomy"]["state"], "recorded")
        for field, value, reason in (
                ("DepositRowsSha256", "b" * 64, "sealed Standard first-return origin"),
                ("Games", [[0, 0, 3, 11], [1, 1, 3, 24]], "differ from the prospective census"),
                ("Capacity", "capacity/2/128/64/128/64", "differ from the prospective census")):
            altered = deepcopy(report)
            altered[1][1][field] = value
            with self.subTest(field=field), self.assertRaisesRegex(ValueError, reason):
                attach(altered, starting=prospective)
        altered = deepcopy(report)
        altered[-1][1]["Survey"] = "B" * 16
        with self.assertRaisesRegex(ValueError, "membership differs from the prospective census"):
            attach(altered, starting=prospective)
        with self.assertRaisesRegex(ValueError, "Repeated or unowned"):
            attach(report, starting=confirmed)
        remaining_profiles = {name.split("/")[2]: dict(row) for name in good["membership"]["pendingTemplates"]
                              if name.startswith("case:r55/profile/")}
        closed = checkout.attach_opening_profiles(deepcopy(good), remaining_profiles)
        self.assertTrue(closed["allDueResolved"])
        root, predicate = checkout.OPENING_SITING
        denominator = dict(caseBindings=[dict(root=root, predicate=predicate, selector=None,
                                         classification="eligible-candidate")],
                      openingCoverage=closed, allDueResolved=True)
        exact = len(closed["membership"]["instances"]) + 1
        for wrong in (1, exact - 1, exact + 1):
            with self.assertRaisesRegex(ValueError, "independently resolved gameplay denominator"):
                checkout.account_gameplay_timing(dict(denominator, allDue=wrong), {})
        checkout.account_gameplay_timing(dict(denominator, allDue=exact), {})
        for index, key, value in ((1, "Games", [[0, 1, 3, 24], [1, 1, 3, 24]]),
                                  (1, "Games", [[0, 1, 3, 11], [2, 2, 11, 3]]),
                                  (2, "Compared", 6), (5, "Board", "613C"),
                                  (4, "Travelled", [[0, 0], [1, 0], [1, 1]])):
            damaged = deepcopy(report)
            damaged[index][1][key] = value
            with self.subTest(group=damaged[index][0], field=key, value=value), self.assertRaises(ValueError):
                attach(damaged)
        with self.assertRaisesRegex(ValueError, "Incomplete Standard privacy seeds"):
            attach(report[:2] + report[3:])

    def check_contention_evidence(self, catalogue):
        review = catalogue["reviewedGameplayDue"]["contentionReadback"]
        work = ((3, 1), (2, 1), (2, 8), (1, 32), (21, 10), (32, 3), (2, 70))
        for pair, (peak, other) in enumerate(work, 1):
            shifted = pair in (3, 4, 7)
            provider = f"CONTENTION_{pair}"
            log = self.folder / f"{provider}.log"
            same = dict(Map="AB123456", Seed=68231 if pair in (2, 7) else None, PeakTick=2, OtherTick=2,
                        ThroughTick=20, PeakCount=peak, OtherCount=other, EventCount=4, Backlog=other if pair == 5 else 0,
                        PendingEnd=0, DrainTick=2 if pair == 5 else -1, QuietTicks=10, OpeningFingerprint="A" * 64,
                        PlayerInputsFingerprint="B" * 64, StateFingerprint="C" * 64, ArchiveFingerprint="D" * 64,
                        ReplayFramesVerified=19)
            later = dict(same, OtherTick=8, DrainTick=8 if pair == 5 else -1,
                         ArchiveFingerprint=("E" if shifted else "D") * 64)
            facts = dict(Pair=pair, FrameCount=19, FirstDifferentTick=2 if shifted else -1,
                         IntentionalShift=shifted, Same=same, Offset=later)

            def observation(name, values, case=provider):
                return "SCENARIO_OBSERVATION " + json.dumps(dict(Schema=1, CaseId=case, Name=name, Facts=values)) + "\n"

            complete = observation("case-complete", dict(Owner="DuelChecks.Contention", Passed=True))
            evidence = observation("ContentionMatch", facts)

            def verify(raw, expected=None):
                log.write_text(raw)
                checkout.verify_contention_readback(log, provider, review, expected=expected or workspace.sha(log))

            with self.subTest(pair=pair):
                verify(evidence + complete)
                verify("CONTROL unrelated words\nPASS renamed diagnostic\n" + evidence + complete)
                for raw in (complete, evidence, complete + evidence, evidence * 2 + complete, evidence + complete * 2,
                            evidence + observation("case-complete", dict(Owner="Other.Contention", Passed=True)),
                            evidence + observation("case-complete", dict(Owner="DuelChecks.Contention", Passed=False)),
                            observation("ContentionMatch", facts, "CONTENTION_9") + complete):
                    with self.assertRaises(ValueError):
                        verify(raw)
                for field, value in (("OtherTick", 7), ("ThroughTick", 19), ("ReplayFramesVerified", 18),
                                     ("OpeningFingerprint", "F" * 64), ("PlayerInputsFingerprint", "F" * 64),
                                     ("StateFingerprint", "not-a-fingerprint"), ("PendingEnd", True),
                                     ("ArchiveFingerprint", ("D" if shifted else "E") * 64)):
                    with self.subTest(field=field), self.assertRaises(ValueError):
                        changed = dict(facts, Offset=dict(later, **{field: value}))
                        verify(observation("ContentionMatch", changed) + complete)
                with self.assertRaises(ValueError):
                    verify(observation("ContentionMatch", dict(facts, IntentionalShift=not shifted)) + complete)
                with self.assertRaises(ValueError):
                    verify(evidence + complete, expected="0" * 64)

    def check_action_query_ticket_join(self, catalogue):
        provider = "ACTION_QUERY"
        accepted = ("GatherWhileCarrying.Seat0", "GatherWhileCarrying.Seat1", "FreightFieldActions",
                    "ServiceFieldAction", "FellingQuery", "FormationQuery")
        args = ["suite", provider]
        names = {provider: {"host": False}}

        def verify(folder, selectors, *, duplicate=False, worker_width=1, reused=None, owner=None,
                   outcome_lines=None, measured=None, typed=None):
            run = folder / "suites"
            row = dict(key=provider, args=args, inputs={})
            jobs, completed, metrics = [], {}, {}
            for index, selector in enumerate(selectors):
                key = f"{provider}.{selector}"
                ticket = checkout.scenario.fingerprint([key, index])
                jobs.append(dict(key=key, suite=provider, ticket=ticket, command=["--suite-jobs", provider],
                                 resource="native"))
                if owner is not None:
                    jobs[-1]["owner"] = owner
                log = run / provider / "parts" / key / "output.log"
                log.parent.mkdir(parents=True)
                outcome = selector if outcome_lines is None else outcome_lines[selector]
                timing = ""
                if selector == measured:
                    jobs[-1]["timing"] = True
                    metrics[key] = dict(Schema=2, SpanCount=0, CaseId=key, Passed=True, Complete=True, Reason=None,
                                        WallUs=1_000_002, SetupUs=1, LiveUs=1_000_000, VerifyUs=1,
                                        SetupTicks=3, LiveTicks=240, HeldSteps=0, ActorRows=1200,
                                        AcceptedOrders=1, RejectedOrders=0)
                    timing = checkout.scenario.TIMING_MARKER + " " + json.dumps(metrics[key]) + "\n"
                stage = f"STAGE verified {key} {ticket}\n"
                has_typed = typed is not None and selector in typed
                if not has_typed:
                    log.write_text(f"PASS {outcome}\n{timing}FAMILY {key} passed elapsed_us=12\n{stage}")
                else:
                    self.write_probe(log, key, typed[selector], f"PASS {outcome}\n", metrics=not timing)
                    with log.open("a") as stream:
                        if timing:
                            stream.write(f"{timing}FAMILY {key} passed elapsed_us=12\n")
                        stream.write(stage)
                evidence, _, _ = checkout.scenario.case_log(log)
                if has_typed:
                    metric, = evidence["caseMetrics"]
                    self.assertEqual((metric["CaseId"], metric["Passed"], metric["Complete"]), (key, True, bool(timing)))
                    metrics[key] = metric
                completed[ticket] = dict(row, **evidence, native=False, status=0, output=str(log), ticket=ticket,
                                         started=0, ended=1, timing={},
                                         simulation=checkout.scenario.simulation(log.parent, False, []))
                if selector == reused:
                    completed[ticket]["reused"] = str(self.folder / "previous" / "receipt.json")
            item = (None, row, run, None, names, {}, args)
            outcome = checkout.scenario.joined_family(item, jobs, completed).row
            issued = jobs[:-1] + [jobs[0]] if duplicate else jobs
            receipt = run / "receipt.json"
            receipt.write_text(json.dumps(dict(complete=True, purpose="local", jobs=worker_width,
                                               families={provider: issued}, results=[outcome])))
            (folder / "summary.json").write_text(json.dumps(dict(suiteReceipt=workspace.sha(receipt))))
            results = {provider: dict(log=outcome["log"])}
            execution = {}
            admissions = {row[0]: row[4] for row in catalogue["managedRoutes"]}
            reviewed = checkout.reviewed_gameplay(catalogue, admissions)
            non_suite = checkout.verify_non_suite(folder, results, {}, {}, catalogue, managed_execution=execution,
                                                 reviewed=reviewed)
            self.assertEqual(execution[provider]["workerWidthLimit"], worker_width)
            self.assertEqual(set(execution[provider]["cases"]), {f"{provider}.{selector}" for selector in selectors})
            self.assertEqual(execution[provider]["cases"], {
                f"{provider}.{selector}": dict(status="reused" if selector == reused else "passed",
                                               resourceClass="native", timing=metrics.get(f"{provider}.{selector}"))
                for selector in selectors})
            if reused:
                case, = (row for row in reviewed["caseBindings"] if row["selector"] == f"{provider}.{reused}")
                self.assertEqual(case["execution"], "reused")
                self.assertFalse(reviewed["allDueResolved"])
            if measured:
                case, = (row for row in reviewed["caseBindings"] if row["selector"] == f"{provider}.{measured}")
                totals = reviewed["timingCoverage"]
                if measured == reused:
                    self.assertEqual(case["timing"], {"disposition": "reused"})
                    self.assertEqual((totals["reused"], totals["atOrAboveThreshold"], totals["liveTicks"]), (1, 0, 0))
                else:
                    self.assertEqual(case["timing"]["disposition"], "at-or-above-threshold")
                    self.assertEqual((totals["reused"], totals["atOrAboveThreshold"], totals["liveTicks"]), (0, 1, 240))
            return non_suite

        self.assertEqual(verify(self.folder / "action-complete", accepted), {})
        self.assertEqual(verify(self.folder / "action-reordered", accepted[::-1], worker_width=2), {})
        for label, selectors, duplicate in (
            ("omitted", accepted[:-1], False),
            ("substituted", accepted[:-1] + ("Unrelated",), False),
            ("duplicate", accepted, True),
        ):
            with self.assertRaisesRegex(ValueError, "Compiled cases differ from the original managed case bindings"):
                verify(self.folder / ("action-" + label), selectors, duplicate=duplicate)
        provider = "SHARED_ROUTE"
        args = ["suite", provider]
        names = {provider: {"host": False}}
        shared = ("BridgeMarch", "MovementProfiles", "ShoreRain", "RecordedScoutMarch",
                  "PreparedMarchOrders", "BerthOrders", "ScoutApproaches", "BoundedTrail")
        self.assertEqual(verify(self.folder / "shared-complete", shared[::-1]), {})
        with self.assertRaisesRegex(ValueError, "Shared Route cases omit or substitute"):
            verify(self.folder / "shared-omitted", shared[1:])
        provider = "DUE_WORK"
        args = ["suite", provider]
        names = {provider: {"host": False}}
        due = ("RecordedFieldOrders", "PreparationGraph", "PreparationCancellation", "StandingProducers.Seat0",
               "StandingProducers.Seat1", "IdleDueWork", "PaidDueWork", "FieldSelection", "PartialCasualtyTail",
               "PackedCasualtyTail", "LinkedProducerDeaths", "StaleMembership")
        outcomes = self.due_rows()
        self.assertEqual(verify(self.folder / "due-measured", due, measured="PaidDueWork",
                                owner="DuelChecks.DueWorkChecks", typed=outcomes), {})
        self.assertEqual(verify(self.folder / "due-reused", due, reused="PaidDueWork", measured="PaidDueWork",
                                owner="DuelChecks.DueWorkChecks", typed=outcomes), {})
        with self.assertRaisesRegex(ValueError, "Recorded scenario cases"):
            verify(self.folder / "due-omitted", tuple(key for key in due if key != "PaidDueWork"),
                   owner="DuelChecks.DueWorkChecks", typed=outcomes)
        provider = "ACTIVE_SEAT_READY"
        args = ["suite", provider]
        names = {provider: {"host": False}}
        ready_owner = "DuelChecks.ActiveSeatReadiness"
        ready = {
            "mixed-third-unready": [("mixed-third-ready", dict(
                HeldTick=0, Tick=1, ActiveMask=0b0111, AllActiveSeatsReady=True, ControllerSeat=1,
                Origin="Controller", ObserverTick=1, Full=False, SeatCount=3))],
            "retired-middle-slot": [("retired-middle-ready", dict(
                HeldTick=0, Tick=1, ActiveMask=0b1101, AllActiveSeatsReady=True, SeatCount=4,
                Participant=True, RetiredActive=False, RestoredTick=1))],
        }
        self.assertEqual(verify(self.folder / "ready-complete", tuple(ready), owner=ready_owner, typed=ready), {})
        with self.assertRaisesRegex(ValueError, "Recorded scenario cases"):
            verify(self.folder / "ready-omitted", ("mixed-third-unready",), owner=ready_owner, typed=ready)
        with self.assertRaisesRegex(ValueError, "substituted observations"):
            verify(self.folder / "ready-swapped", tuple(ready), owner=ready_owner,
                   typed=dict(zip(ready, reversed(tuple(ready.values())), strict=True)))
        wrong_mask = deepcopy(ready)
        wrong_mask["retired-middle-slot"][0][1]["ActiveMask"] = 0b1111
        with self.assertRaisesRegex(ValueError, "Invalid ActiveMask observation"):
            verify(self.folder / "ready-wrong-mask", tuple(ready), owner=ready_owner, typed=wrong_mask)

    def test_checkout_recordings_match_current_seal_and_require_each_companion(self):
        catalogue = checkout.record(checkout.ROOT / checkout.CATALOGUE)
        roles = catalogue["checkoutRecordingInputs"]
        files = {path: workspace.sha(checkout.ROOT / path)
                 for example in roles.values() for path in example["requiredFiles"]}
        checkout.check_recording_inputs(catalogue, files)
        for path in files:
            with self.subTest(path=path):
                changed = dict(files)
                changed[path] = "0" * 64
                with self.assertRaisesRegex(ValueError, "stale checkout recording"):
                    checkout.check_recording_inputs(catalogue, changed)
                del changed[path]
                with self.assertRaisesRegex(ValueError, "stale checkout recording"):
                    checkout.check_recording_inputs(catalogue, changed)
        incomplete = deepcopy(catalogue)
        example = incomplete["checkoutRecordingInputs"].pop("scenario-examples/paired")
        with self.assertRaisesRegex(ValueError, "recording roles"):
            checkout.check_recording_inputs(incomplete, files)
        incomplete["checkoutRecordingInputs"]["scenario-examples/paired"] = example
        example["requiredFiles"].pop("Crossing/Tests/Fixtures/Scenarios/watch-clock/wrong.json")
        with self.assertRaisesRegex(ValueError, "stale checkout recording"):
            checkout.check_recording_inputs(incomplete, files)

    def test_missing_seal_or_different_invocation(self):
        for field, value in (("workspace", None), ("invocation", str(self.root / "prior"))):
            expected = self.expected.copy()
            self.expected[field] = value
            self.outcomes()
            self.expected = expected
            with self.assertRaisesRegex(ValueError, "checkout execution"):
                self.verify()

    def test_layout_checkout_requires_both_typed_family_results(self):
        scenario = checkout.scenario
        catalogue = checkout.record(checkout.ROOT / checkout.CATALOGUE)
        scope = set(catalogue["scope"]["portable"])
        coverage = checkout.managed_dispatch_coverage(catalogue, catalogue["inventory"], [])
        expected = {
            ("case:public/LAYOUT/LayoutChecks", "LAYOUT.LayoutChecks"),
            ("case:public/LAYOUT/FilmChecks", "LAYOUT.FilmChecks"),
        }
        coverage["routes"] = {root: coverage["routes"][root] for root, _ in expected}
        gameplay = dict(caseBindings=[], supplemental=dict(caseBindings=[]), dispatchCoverage=coverage,
                        openingCoverage=dict(templates={}))
        self.assertEqual(checkout.portable_gameplay_outcomes(gameplay, scope), dict.fromkeys(expected, "incomplete"))

        self.assertEqual(coverage["execution"], {})
        cases = ("LAYOUT.LayoutChecks", "LAYOUT.FilmChecks")
        observations = (
            ("render-pixel-mapping", dict(Points=[
                [361, 579], [1762, 1048], [1810.233, 1037.209], [46.047, 290.233],
                [960, 540], [960, -61.395], [0, 540], [2240, 540]])),
            ("synthetic-caption-layout", dict(Bypassed=[True] * 10, InteractiveBypass=False, SampleCount=3,
                Dialogue="First line\nNext line", AboveBallot=[True, True, False], CaptionCount=40,
                Speakers=["Speaker 20", "Speaker 21", "Speaker 32", "Speaker 33",
                          "Speaker 40", None, None, "Speaker 01"])),
        )
        jobs = [
            dict(key=case, suite="LAYOUT", ticket=hexchar * 64, command=["--suite-jobs", "LAYOUT"],
                 timing=True, hostEvidence=False, resource="native", owner=None)
            for case, hexchar in zip(cases, "AB", strict=True)
        ]
        metrics, logs, assertions = [], [], {}
        for case, job, (name, facts) in zip(cases, jobs, observations, strict=True):
            timing = dict(Schema=2, SpanCount=0, CaseId=case, Passed=True, Complete=False,
                          Reason="no-gameplay-boundary", WallUs=7, SetupUs=0, LiveUs=0, VerifyUs=7, SetupTicks=0,
                          LiveTicks=0, HeldSteps=0, ActorRows=0, AcceptedOrders=0, RejectedOrders=0)
            row = dict(Schema=1, CaseId=case, Name=name, Facts=facts)
            logs.append(f"SCENARIO_OBSERVATION {json.dumps(row)}\nSCENARIO_TIMING {json.dumps(timing)}\n"
                        f"FAMILY {case} passed elapsed_us=7\nSTAGE verified {case} {job['ticket']}\n")
            metrics.append(timing)
            assertions[case] = scenario.fingerprint([scenario.fingerprint((case, [(name, facts)]))])

        def deliver(logs, *, current=catalogue, tickets=jobs, native=False):
            with TemporaryDirectory(dir=self.folder) as scratch:
                root = Path(scratch)
                suite = root / "suites/LAYOUT"
                selected = dict(zip(cases, logs, strict=True))
                results = []
                for job in tickets:
                    part = suite / "parts" / job["key"] / "output.log"
                    part.parent.mkdir(parents=True, exist_ok=True)
                    part.write_text(selected[job["key"]])
                    results.append(dict(ticket=job["ticket"], log=workspace.sha(part), status=0))
                combined = suite / "output.log"
                combined.write_text("".join(selected[job["key"]] for job in tickets))
                outcome = dict(key="LAYOUT", args=["suite", "LAYOUT"], status=0, native=native,
                               tickets=results, assertions={job["key"]: assertions[job["key"]] for job in tickets},
                               caseMetrics=metrics, log=workspace.sha(combined))
                receipt = suite.parent / "receipt.json"
                receipt.write_text(json.dumps(dict(complete=True, purpose="local", families={"LAYOUT": tickets},
                                                   jobs=2, results=[outcome])))
                (root / "summary.json").write_text(json.dumps(dict(suiteReceipt=workspace.sha(receipt))))
                offered = dict(status=0, evidence=str(combined), log=outcome["log"])
                checkout.verify_non_suite(root, {"LAYOUT": offered}, {}, {}, current,
                                          managed_execution=coverage["execution"])
                self.assertEqual(checks.example_assertions(outcome), tuple(assertions[case] for case in cases))
                return checkout.portable_gameplay_outcomes(gameplay, scope, required=expected)

        layout, caption = logs
        self.assertEqual(deliver(logs), dict.fromkeys(expected, "passed"))
        self.assertEqual(deliver(("PASS changed pixels log\n" + layout, "Different caption prose\n" + caption)),
                         dict.fromkeys(expected, "passed"))

        caption_without_observation = caption.split("\n", 1)[1]
        for invalid in (caption_without_observation, caption * 2, caption.replace("Speaker 33", "Speaker 32", 1),
                        caption.replace("LAYOUT.FilmChecks", "LAYOUT.FilmChecks.Run"),
                        caption.replace("passed elapsed_us", "failed elapsed_us"),
                        caption + "FAMILY LAYOUT.Unrelated passed elapsed_us=6\n"):
            with self.assertRaises(ValueError):
                deliver((layout, "PASS captions\n" + invalid))
        with self.assertRaisesRegex(ValueError, "render pixel mapping"):
            deliver((layout.replace("1762", "1760"), caption))
        for tickets in (jobs[:1], [jobs[0], jobs[0]], [jobs[0], dict(jobs[1], owner="LayoutChecks.Run")]):
            with self.assertRaisesRegex(ValueError, "substituted LAYOUT ticket"):
                deliver(logs, tickets=tickets)
        with self.assertRaisesRegex(ValueError, "substituted LAYOUT invocation"):
            deliver(logs, native=True)

        wrong_owner = deepcopy(catalogue)
        next(row for row in wrong_owner["managedRoutes"] if row[0] == "case:public/LAYOUT/FilmChecks")[2] = "Other.Run"
        with self.assertRaisesRegex(ValueError, "substituted LAYOUT route owner"):
            deliver(logs, current=wrong_owner)

    def test_walkthrough_forks_require_exact_policy_and_independent_histories(self):
        examples = self.folder / "examples"
        examples.mkdir()
        source = examples / "game.rcm"
        source.write_bytes(b"parent")
        branches, children = {}, {}
        for name, policy in (("control", "recorded"), ("fresh", "both")):
            branch = examples / "branches" / name
            child = examples / "children" / name
            branch.mkdir(parents=True)
            child.mkdir(parents=True)
            history = branch / "history.rcm"
            history.write_bytes(policy.encode())
            raw = json.dumps(dict(StartTick=89, EndTick=179, Solo=False, Staged=False,
                                  FinalFingerprint="A"*64)).encode()
            (child / "output.log").write_bytes(raw)
            sha = hashlib.sha256(raw).hexdigest()
            branches[name] = dict(args=["fork", str(source), "--at", "89", "--ticks", "90", "--ai", policy],
                                  log=sha)
            children[name] = dict(args=["verify", str(history)], log=sha)

        verified = checks.verify_example_forks(examples, branches, children)
        self.assertEqual(set(verified), {"fork-recorded", "fork-both"})
        self.assertEqual(verified["fork-recorded"]["final"], verified["fork-both"]["final"])
        changes = deepcopy(branches)
        changes["fresh"]["args"][-1] = "recorded"
        with self.assertRaisesRegex(ValueError, "changed its policy"):
            checks.verify_example_forks(examples, changes, children)
        replaced = deepcopy(children)
        replaced["fresh"]["args"][-1] = replaced["control"]["args"][-1]
        with self.assertRaisesRegex(ValueError, "changed its policy"):
            checks.verify_example_forks(examples, branches, replaced)
        fresh_history = examples / "branches/fresh/history.rcm"
        fresh_history.write_bytes(b"recorded")
        with self.assertRaisesRegex(ValueError, "reused the same recorded history"):
            checks.verify_example_forks(examples, branches, children)
        fresh_history.unlink()
        with self.assertRaises((ValueError, OSError)):
            checks.verify_example_forks(examples, branches, children)

    def test_non_suite_gameplay_c5_and_u45_use_only_current_verified_results(self):
        review = dict(caseBindings=[], allDueResolved=False, nonSuiteCases=checkout.non_suite_gameplay_cases(),
                      dispatchCoverage=dict(routes={}, execution={}),
                      openingCoverage=dict(templates={}), supplemental=dict(caseBindings=[]))
        scope = {"ordinary"}
        before = checkout.portable_gameplay_outcomes(review, scope)
        self.assertEqual(list(before.values()), ["incomplete"]*5)
        catalogue = checkout.record(checkout.ROOT / checkout.CATALOGUE)
        self.log.write_text("current examples invocation\n")
        provider = {"scenario-examples": dict(status=0, evidence=str(self.log))}
        proof = {name: dict(first=first, last=last, final="A"*64, history="b"*64)
                 for name, first, last in (("fork-recorded", 89, 179), ("fork-both", 89, 179),
                                           ("clock", 89, 91), ("admin", 0, 2), ("rally", 1, 1))}
        with patch.object(checks, "verify_examples", return_value=proof) as verify:
            checkout.verify_non_suite(self.folder, provider, {}, {}, catalogue, reviewed=review)
        verify.assert_called_once_with(self.log.with_suffix("") / "examples", complete=True)

        self.assertEqual(set(checkout.portable_gameplay_outcomes(review, scope, required=set(before)).values()),
                         {"passed"})
        totals = review["timingCoverage"]
        self.assertEqual(totals["nonSuite"], dict(due=13, ordinaryDue=3, replayControls=1, eligibleCases=10,
                                                 shortDirectCases=2, shortDirectCovered=2, supplementary=1,
                                                 held=10, realClockExempt=1, atOrAboveThreshold=0))
        self.assertEqual({case["predicate"] for case in review["nonSuiteCases"] if not case["gameplayDue"]},
                         {"fork-recorded", "rally"})
        self.assertEqual(totals["unresolved"], 10)
        self.assertEqual(totals["allAtOrAboveThreshold"], 0)
        self.assertIsNone(totals["allDue"])
        # A genuinely closed sample includes held gameplay and excludes the
        # replay-only and supplemental rows from its denominator.
        closed = dict(review, allDueResolved=True, allDue=13)
        checkout.account_gameplay_timing(closed, {})
        self.assertEqual(closed["timingCoverage"]["strictMajorityRequired"], 7)
        self.assertFalse(closed["timingCoverage"]["strictMajorityVerified"])
        for wrong_count in (3, 4, 14, 15):
            with self.subTest(wrong_count=wrong_count):
                with self.assertRaisesRegex(ValueError, "independently resolved gameplay denominator"):
                    checkout.account_gameplay_timing(dict(closed, allDue=wrong_count), {})
        duplicate = [*review["nonSuiteCases"], review["nonSuiteCases"][0]]
        with self.assertRaisesRegex(ValueError, "Duplicate non-suite gameplay membership"):
            checkout.account_gameplay_timing(dict(review, nonSuiteCases=duplicate), {})
        self.assertTrue(all(row["timing"]["disposition"] != "at-or-above-threshold"
                            for row in review["nonSuiteCases"]))
        with self.assertRaisesRegex(ValueError, "Missing or substituted non-suite"):
            checkout.non_suite_gameplay_cases({key: row for key, row in proof.items() if key != "admin"})
        claimed_timing = deepcopy(proof)
        claimed_timing["fork-both"].update(LiveTicks=90, LiveUs=1)
        with self.assertRaisesRegex(ValueError, "Missing or substituted non-suite"):
            checkout.non_suite_gameplay_cases(claimed_timing)
        checkout.verify_non_suite(self.folder, {}, {}, {}, catalogue, reviewed=review)
        with self.assertRaisesRegex(ValueError, "Incomplete portable gameplay"):
            checkout.portable_gameplay_outcomes(review, scope, required=set(before))

    def check_history_source(self, catalogue, reviewed):
        provider = "HISTORY_HOST"
        digest = "4a" * 32
        log = self.folder / "native-source.log"
        observations = [
            ("fresh-crossfire-source", dict(Archive=digest.upper(), EndTick=80, InputCount=38,
                                             Fingerprint="B"*64, SeatCount=8, Damage=12)),
            ("case-complete", dict(Owner="DuelChecks.HistoryHost", Passed=True))]
        log.write_text("".join("SCENARIO_OBSERVATION " + json.dumps(
            dict(Schema=1, CaseId=provider, Name=name, Facts=facts)) + "\n" for name, facts in observations))
        results = {provider: dict(evidence=str(log), status=0, log=checkout.scenario.digest(log))}
        for source in (digest, "f"*64, None):
            review = deepcopy(reviewed)
            entry = review["dispatchCoverage"]["originalRootDispositions"][checkout.HISTORY_HOST_ROOT]
            entry["currentInputFiles"] = {"original.rcm": source} if source else {}
            execution = {}
            if source == digest:
                checkout.verify_non_suite(self.folder, results, {}, {}, catalogue, reviewed=review,
                                          managed_execution=execution)
                case = execution[provider]["cases"][checkout.HISTORY_HOST_SELECTOR]
                self.assertEqual(case["verifiedChildren"], ["fresh-crossfire-source"])
            else:
                with self.subTest(source=source), self.assertRaisesRegex(ValueError, "crossfire source"):
                    checkout.verify_non_suite(self.folder, results, {}, {}, catalogue, reviewed=review,
                                              managed_execution=execution)

    def test_original_root_gate_requires_each_route_and_exact_counterpart_evidence(self):
        catalogue = checkout.record(Path(checkout.__file__).with_name("checkout_inventory.json"))
        _, _, _, review = checkout.inventory(catalogue, catalogue["inventory"])
        coverage = review["dispatchCoverage"]
        roots = coverage["originalRootDispositions"]
        self.assertEqual(len(roots), 38)
        self.assertEqual(sum(row["classification"] == "counterpart" for row in roots.values()), 21)
        self.assertEqual(sum(row["classification"] == "direct-verifier" for row in roots.values()), 8)
        self.assertEqual(sum(row["classification"] == "real-service" for row in roots.values()), 8)
        self.assertEqual(sum(len(row.get("knownGameplayCases", ())) for row in roots.values()), 61)
        history = roots[checkout.HISTORY_HOST_ROOT]
        self.assertEqual(history["gameplayScope"], "replay-and-source-reconciliation")
        self.assertEqual(history["sourceCounterpart"], [checkout.ACTIVE_ROSTER_ROOT, "packed-eight-seat-crossfire"])
        mixed = roots[checkout.FOCUS_NETWORK_ROOT]
        self.assertEqual(mixed["gameplayScope"], "mixed-leaf-reconciliation")
        self.assertIn("Ridge/no-siege", mixed["knownGameplayCases"])
        leaves = mixed["compiledLeaves"]
        self.assertEqual(set(leaves), {"Transport", "Volley", "RidgeAdmission", "PresetLimits", "Frontier",
                                      "LiveCrossings", "CoastHost", "RoleHost", "Ridge", "RidgeRematch",
                                      "FirstAdmission", "StalledReader"})
        self.assertEqual(leaves["Ridge"]["identity"], "distinct-mode")
        self.assertEqual(leaves["Transport"]["openingAssertion"], "OpeningDeadline")
        self.assertEqual(leaves["RidgeAdmission"]["openingAssertion"], "OpeningAvailability")
        self.assertEqual(leaves["Transport"]["hostSessions"], 0)
        self.assertEqual(leaves["RidgeAdmission"]["identity"], "admission-only")
        held_admission = "case:public/NETWORK/OpeningAvailability"
        self.assertEqual(mixed["officialAdmission"], held_admission)
        focus = deepcopy(coverage)
        results = {leaf["selector"]: dict(status="passed") for leaf in leaves.values()}
        focus["execution"]["RIDGE_FOCUS"] = dict(cases=results)
        members = focus["originalServiceGames"][checkout.FOCUS_NETWORK_ROOT]
        for token, names in members.items():
            results[token]["verifiedChildren"] = names.copy()
        for leaf in ("Transport", "RidgeAdmission"):
            token = leaves[leaf]["selector"]
            with self.assertRaisesRegex(ValueError, "ordinary opening assertion"):
                checkout.settle_original_roots(focus, catalogue)
            results[token].setdefault("verifiedChildren", []).append(leaves[leaf]["openingAssertion"])
        for token in members:
            with self.subTest(token=token):
                exact = results[token]["verifiedChildren"]
                for changed in (exact[1:], [*exact, exact[0]], ["wrong", *exact[1:]]):
                    results[token]["verifiedChildren"] = changed
                    with self.assertRaisesRegex(ValueError, "original service member"):
                        checkout.settle_original_roots(focus, catalogue)
                results[token]["verifiedChildren"] = exact
        checkout.settle_original_roots(focus, catalogue)
        self.assertEqual(focus["originalRootDispositions"][checkout.FOCUS_NETWORK_ROOT]["execution"], "passed")
        for field, wrong in (("owner", "NetworkChecks.RidgeAdmission"), ("admission", "ordinary")):
            with self.subTest(field=field), self.assertRaisesRegex(ValueError, "held focused opening admission"):
                damaged = deepcopy(coverage)
                damaged["routes"][held_admission][field] = wrong
                checkout.bind_original_roots(damaged, catalogue)
        crossing = leaves["LiveCrossings"]
        self.assertEqual(crossing["identity"], "unproved-input-or-outcome")
        self.assertEqual(crossing["counterpart"], "case:public/TRAIL_HOST/NetworkChecks.LiveCrossings")
        self.assertEqual(crossing["counterpartCases"], ["frontier/pair-funded-fog", "frontier/pair-funded-clear"])
        self.assertEqual(crossing["identity"], "unproved-input-or-outcome")
        self.assertEqual(crossing["hostSessions"], 2)
        for mode in ("missing-compiled-case", "wrong-counterpart"):
            with self.subTest(mode=mode), self.assertRaisesRegex(ValueError, "original focused network family|held network counterpart"):
                damaged = deepcopy(coverage)
                if mode == "missing-compiled-case":
                    damaged["routes"][checkout.FOCUS_NETWORK_ROOT]["cataloguedSelectors"].remove(crossing["selector"])
                else:
                    damaged["routes"][crossing["heldRoot"]]["counterpart"] = crossing["heldRoot"]
                checkout.bind_original_roots(damaged, catalogue)
        variants = workspace.situation_catalogue((workspace.ROOT / workspace.SITUATION_CATALOGUE).read_bytes())
        owners = (checkout.HISTORY_HOST_SELECTOR, checkout.HISTORY_GAMEPLAY_SELECTOR)
        matching = {name: variants[name] for name in owners}
        recipe, = matching[owners[0]]
        paths = [f"{workspace.SITUATIONS}{recipe}/{leaf}" for leaf in workspace.SITUATION_FILES]
        fingerprints = {name: workspace.sha(workspace.ROOT / name) for name in paths}
        for mode, expected in (("exact-seal", "same-sealed-situation"), ("missing-companion", "unproved"),
                               ("other-recipe", "unproved")):
            with self.subTest(history_input=mode):
                current = dict(matching)
                sealed = dict(fingerprints)
                if mode == "missing-companion":
                    sealed.pop(paths[0])
                elif mode == "other-recipe":
                    current[owners[1]] = ("different-source",)
                checkout.attach_saved_situations(coverage, current, {}, sealed)
                self.assertEqual(history["currentSourceIdentity"], expected)
                self.assertEqual(history["originalSourceIdentity"], "independently-generated-unproved")
                self.assertEqual("currentInputFiles" in history, mode == "exact-seal")
        self.check_history_source(catalogue, review)
        self.assertEqual(review["timingCoverage"]["serviceCases"], dict(due=61, atOrAboveThreshold=0))
        self.assertEqual(review["timingCoverage"]["allDue"], 1788)
        for state in ("held", "reused", "passed"):
            with self.subTest(native_execution=state):
                mixed["execution"] = state
                # Even an apparent fast aggregate result cannot certify the
                # clock of an individual native scenario.
                result = dict(status=state, timing=dict(CaseId="RIDGE_FOCUS.NetworkChecks.Run",
                                                        Passed=True, Complete=True, SetupTicks=0, LiveTicks=30, LiveUs=1))
                checkout.account_gameplay_timing(review, {"RIDGE_FOCUS": {"cases": {
                    "RIDGE_FOCUS.NetworkChecks.Run": result}}})
                self.assertEqual(review["timingCoverage"]["serviceCases"], dict(due=61, atOrAboveThreshold=0))
                self.assertEqual(review["timingCoverage"]["allAtOrAboveThreshold"], 0)
        for mutation in ("drop", "alias", "duplicate"):
            damaged = deepcopy(review)
            root = damaged["dispatchCoverage"]["originalRootDispositions"][checkout.FOCUS_NETWORK_ROOT]
            names = root["knownGameplayCases"]
            if mutation == "drop":
                names.pop()
            elif mutation == "alias":
                names[1] = "Ridge/siege"
            else:
                names.append(names[0])
            with self.subTest(mutation=mutation), self.assertRaisesRegex(ValueError, "original real-clock gameplay case"):
                checkout.account_gameplay_timing(damaged, {})
        self.assertEqual(roots["case:public/WATCH_READBACK/WatchReadbackChecks.Run"]["gameplayScope"],
                         "technical-control")
        self.assertEqual(coverage["unresolvedGameplayProvenance"], [])
        damaged = deepcopy(review)
        damaged["dispatchCoverage"]["unresolvedGameplayProvenance"].append(checkout.HISTORY_HOST_ROOT)
        with self.assertRaisesRegex(ValueError, "Unresolved original gameplay provenance"):
            checkout.account_gameplay_timing(damaged, {})
        with self.assertRaisesRegex(ValueError, "denominator"):
            checkout.account_gameplay_timing(dict(review, ordinaryDue=1787), {})
        with self.assertRaisesRegex(ValueError, "mixed ordinary"):
            checkout.account_gameplay_timing(dict(review, allDueResolved=True, allDue=1788), {})
        for fault in ("drop", "duplicate", "substitute"):
            changed = deepcopy(catalogue)
            rows = changed["originalServiceGames"]["groups"]
            if fault == "drop":
                rows.pop()
            elif fault == "duplicate":
                rows[1][-1][0] = rows[0][-1][0]
            else:
                rows[-1][1] = rows[0][1]
            with self.subTest(fault=fault), self.assertRaisesRegex(ValueError, "service"):
                checkout.inventory(changed, changed["inventory"])
        pipe = "case:public/DRILL/CheckPipeBoundary"
        self.assertEqual(roots[pipe]["classification"], "pipe-control")
        self.assertEqual(roots[pipe]["selectors"], ["DRILL.CheckPipeBoundary"])
        self.assertEqual(roots[pipe]["unresolvedSelectors"], ["DRILL.CheckPipeBoundary"])
        self.assertEqual(roots["case:public/DRILL_MANAGED/DrillScenarios.Managed"]["identity"], "distinct-mode")
        bad = deepcopy(coverage)
        del bad["routes"][pipe]
        with self.assertRaisesRegex(ValueError, "substituted original root"):
            checkout.bind_original_roots(bad, catalogue)
        missing = checkout.portable_gameplay_outcomes(review, set(catalogue["scope"]["portable"]))
        self.assertEqual(missing[pipe, "original-execution"], "incomplete")

        source = "case:public/RIDGE_OPENINGS/DuelChecks.CoastExpedition"
        target = "case:public/COAST_EXPEDITION/DuelChecks.CoastExpedition"
        source_keys = checkout.root_selectors(coverage, source)
        target_keys = checkout.root_selectors(coverage, target)
        self.assertTrue(source_keys and target_keys)
        self.assertEqual(sorted(key.partition(".")[2] for key in source_keys),
                         sorted(key.partition(".")[2] for key in target_keys))
        exact = dict(owner="DuelChecks.CoastExpedition", resource="native", source="build-source",
                     histories=dict(count=1, sha256="a"*64), observations={"delivered": 4})
        current = coverage["execution"]
        for provider, keys in (("RIDGE_OPENINGS", source_keys), ("COAST_EXPEDITION", target_keys)):
            current[provider] = dict(cases={key: dict(status="passed", counterpartEvidence=deepcopy(exact))
                                            for key in keys})
        checkout.settle_original_roots(coverage, catalogue)
        self.assertEqual(roots[source]["identity"], "same-input-and-outcome")
        self.assertEqual(roots[source]["execution"], "passed")
        for field, value in (("resource", "managed"), ("source", "changed-source"),
                             ("histories", dict(count=1, sha256="f"*64)), ("observations", {"delivered": 3})):
            with self.subTest(field=field):
                case = current["RIDGE_OPENINGS"]["cases"][source_keys[0]]
                original = case["counterpartEvidence"][field]
                case["counterpartEvidence"][field] = value
                checkout.settle_original_roots(coverage, catalogue)
                self.assertEqual(roots[source]["identity"], "unproved-input-or-outcome")
                case["counterpartEvidence"][field] = original
        for provider in ("RIDGE_OPENINGS", "COAST_EXPEDITION"):
            for case in current[provider]["cases"].values():
                case["counterpartEvidence"]["owner"] = "Different.Consumer"
        checkout.settle_original_roots(coverage, catalogue)
        self.assertEqual(roots[source]["identity"], "unproved-input-or-outcome")
        current["RIDGE_OPENINGS"]["cases"][source_keys[0]]["status"] = "reused"
        checkout.settle_original_roots(coverage, catalogue)
        self.assertEqual(roots[source]["identity"], "incomplete")
        self.assertEqual(roots[source]["unresolvedSelectors"], source_keys[:1])

    def test_counterpart_proof_requires_actual_history_and_typed_owned_observation(self):
        import feature_evidence

        case = self.folder
        history = case / "history.rcm"
        history.write_bytes(b"exact history")
        log = case / "output.log"
        selector = "COAST_EXPEDITION.Case"
        row = dict(Schema=1, CaseId=selector, Name="Delivery", Facts=dict(Delivered=4))
        raw = ("SCENARIO_OBSERVATION " + json.dumps(row) + "\n").encode()
        log.write_bytes(raw)
        outcomes = dict(simulation=dict(families={selector: dict(
            count=1, sha256=checkout.scenario.fingerprint([workspace.sha(history)]))}))
        job = dict(key=selector, owner="DuelChecks.CoastExpedition", resource="native")
        ticket = dict(log=workspace.sha(log))
        batch = dict(source="source", build="build", purpose="local")
        def evidence():
            with patch.object(checkout.scenario, "case_histories", return_value=([history], [])):
                return checkout.counterpart_evidence(job, ticket, outcomes, case, batch)
        with patch.object(feature_evidence, "observed_case", return_value=True):
            self.assertEqual(evidence()["observations"], {"Delivery": {"Delivered": 4}})
            history.write_bytes(b"changed history")
            self.assertIsNone(evidence())
            history.write_bytes(b"exact history")
            log.write_bytes(raw.replace(b'"Delivered": 4', b'"Delivered": 3'))
            self.assertIsNone(evidence())
            log.write_bytes(raw.replace(selector.encode(), b"OTHER.Case"))
            ticket["log"] = workspace.sha(log)
            self.assertIsNone(evidence())
            job["privateHost"] = True
            self.assertIsNone(evidence())

    def test_route_verdict_needs_this_invocations_witnesses(self):
        catalogue = checkout.record(checkout.ROOT / checkout.CATALOGUE)
        providers = {"scenario-examples", "SAVE_HOST"}
        routes = {key: binding for key, _, _, _, binding in catalogue["nonSuiteRoutes"]
                  if binding.get("provider") in providers}
        offered = {"status": 0, "evidence": str(self.log)}
        self.log.write_text("successful process\n")
        def joined(provider):
            return checkout.verify_non_suite(self.folder, {provider: offered}, routes, {}, catalogue)

        # Exercise the real reader against this invocation, including
        # denial when the outer result and its log still look successful.
        with self.assertRaises((ValueError, OSError)):
            joined("scenario-examples")
        with self.assertRaisesRegex(ValueError, "direct result"):
            joined("SAVE_HOST")
        def observation(name, facts, case="SAVE_HOST"):
            return "SCENARIO_OBSERVATION " + json.dumps(dict(Schema=1, CaseId=case, Name=name, Facts=facts)) + "\n"

        witness = ("PASS held private save, terminal replay and developer capture, exact readbacks, "
                   "shared deadline, late refusal, full disk and EOF\n")
        rows = []
        for mode, exit_state, request, replay, capture, warning, entries in (
                ("recover", "Exited", "Confirmed", "Confirmed", "None", False, 2),
                ("timeout", "Escalated", "Unconfirmed", "Unconfirmed", "None", True, 0),
                ("replay", "Escalated", "None", "Unconfirmed", "None", True, 0),
                ("full", "Exited", "Failed", "Failed", "None", True, 0),
                ("exit", "Exited", "Unconfirmed", "None", "None", True, 0),
                ("refuse", "Exited", "Failed", "None", "None", True, 0),
                ("developer", "Exited", "None", "None", "Confirmed", False, 1)):
            rows.append(observation("Storage/" + mode, dict(Exit=exit_state, Request=request, Replay=replay,
                                      Capture=capture, Warning=warning, Entries=entries)))
        completion = observation("case-complete", dict(Owner="SaveHostChecks.Run", Passed=True))
        valid = "".join(rows) + completion

        def deliver(text, provider="SAVE_HOST"):
            self.log.write_text(text)
            offered["log"] = workspace.sha(self.log)
            return joined(provider)

        for body in (valid, "PASS harmless wording change\n" + valid):
            self.assertEqual(deliver(body), {
                key: "passed" if binding["provider"] == "SAVE_HOST" else "not-selected"
                for key, binding in routes.items()})
        self.log.write_text(valid)
        with self.assertRaisesRegex(ValueError, "direct result"):
            joined("SAVE_HOST")
        for bad in ("", completion, valid[:-len(completion)], "".join(rows[:-1]) + completion,
                    rows[0] + valid, valid.replace("Escalated", "Exited", 1), valid.replace("SaveHostChecks.Run", "Other.Run"),
                    valid.replace("SAVE_HOST", "HISTORY_HOST", 1), valid.replace("true", "1")):
            with self.assertRaises(ValueError):
                deliver(witness + bad)
        self.assertTrue(checkout.scenario.suite_policy("OfficialSuites").isdisjoint(
            checkout.scenario.direct_owners(catalogue)))
        self.assertTrue({"SCENARIO_LIMITS", "TACTICS"}.isdisjoint(checkout.scenario.direct_owners(catalogue)))
        # A legacy aggregate completion cannot replace independently admitted family tickets.
        path = self.folder / "suites" / "receipt.json"
        path.parent.mkdir()
        path.write_text(json.dumps(dict(complete=True, purpose="local", families={})))
        (self.folder / "summary.json").write_text(json.dumps(dict(suiteReceipt=workspace.sha(path))))
        for provider, owners in (
                ("SCENARIO_LIMITS", ["DuelChecks.ScenarioLimits", "DuelChecks.MatchStorageLimits"]),
                ("TACTICS", ["DuelChecks.DetectorService", "DuelChecks.Woodland", "DuelChecks.BrokenSupply"])):
            with self.subTest(provider=provider), self.assertRaisesRegex(ValueError, "suite dispatch"):
                deliver(observation("case-complete", dict(Owners=owners, Passed=True), provider), provider)
        offered["evidence"] = str(self.root / "old" / self.log.name)
        with self.assertRaisesRegex(ValueError, "Foreign scenario"):
            joined("scenario-examples")

    def test_scenario_limits_admits_exact_recording_owners_as_independent_tickets(self):
        scenario = checkout.scenario
        suite = "SCENARIO_LIMITS"
        owners = ("DuelChecks.ScenarioLimits", "DuelChecks.MatchStorageLimits")
        command = ["--suite-jobs", suite]
        jobs = [dict(key=f"{suite}.{owner}", suite=suite, owner=owner, resource="native",
                     ticket=f"{index:064X}", openings=False, timing=True, hostEvidence=False)
                for index, owner in enumerate(owners, 1)]
        row = dict(key=suite, args=["suite", suite])
        names = {suite: dict(execution="managed", host=False, recording="ExplicitRecorder", localFamilies=True)}
        opts = SimpleNamespace(purpose="local", opening_pair=False, wait=0)
        dll = self.root / "Checks.dll"

        def plan(listing):
            response = SimpleNamespace(stdout=json.dumps(listing).encode())
            with patch.object(scenario.isolation, "command", return_value=response) as compile_list, \
                    patch.object(scenario.isolation, "slot", return_value=nullcontext()):
                planned = scenario.suite_jobs([row], dll, names, opts)
                self.assertEqual(compile_list.call_args.args[0], ["dotnet", dll, *command])
                return planned[suite]

        self.assertEqual(plan(jobs), [dict(job, command=command) for job in jobs])
        self.assertEqual(plan(jobs[::-1]), [dict(job, command=command) for job in jobs[::-1]])
        reversed_owners = [dict(job, owner=owner) for job, owner in zip(jobs, owners[::-1], strict=True)]
        for invalid in (jobs[:1], [*jobs, jobs[0]], reversed_owners,
                        [dict(jobs[0], owner=None), jobs[1]], [dict(jobs[0], hostEvidence=True), jobs[1]]):
            with self.subTest(invalid=invalid), self.assertRaises(ValueError):
                plan(invalid)
        with self.assertRaisesRegex(ValueError, "Missing compiled local family registration"):
            scenario.suite_jobs([row], dll, {suite: dict(names[suite], localFamilies=False)}, opts)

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


    def test_roster_ai_bundle_preserves_frozen_obligations_and_requires_each_ticket(self):
        catalogue = checkout.record(Path(checkout.__file__).with_name("checkout_inventory.json"))
        admissions = {row[0]: row[4] for row in catalogue["managedRoutes"]}
        root = "case:public/ROSTER_AI_ORDERS/DuelChecks.RosterAIOrders"
        provider = "ROSTER_AI_ORDERS"
        income = tuple(f"{provider}.OpeningIncome.{variant}" for variant in (
            "IndependentAssigned", "IndependentReversed", "SharedAssigned", "SharedReversed"))
        aggregate_income = f"{provider}.OpeningIncome"
        orders = (f"{provider}.RosterOpeningOrders", f"{provider}.RosterOpeningOrders.Yard")
        complete = {"OpeningIncome": income, "RosterOpeningOrders": orders}
        owner = "DuelChecks.RosterAIOrders"
        common_probes = {"ControllerReadiness", "BotFocus"}

        def obligations(data):
            report = checkout.reviewed_gameplay(data, admissions)
            rows = {case["predicate"]: case for case in report["caseBindings"] if case["root"] == root}
            self.assertEqual(set(rows), {"ControllerReadiness", "BotFocus", *complete})
            self.assertTrue(all(rows[key]["classification"] == "eligible-candidate" for key in complete))
            return {key: rows[key] for key in complete}

        production_income = ((aggregate_income,) if "OpeningIncome" in catalogue["managedProbeChildren"][owner]
                             else income)
        production_rows = obligations(catalogue)
        self.assertEqual(tuple(production_rows["RosterOpeningOrders"]["selectors"]), orders)
        if production_income == income:
            self.assertEqual(tuple(production_rows["OpeningIncome"]["selectors"]), income)
        else:
            self.assertEqual(production_rows["OpeningIncome"]["selector"], aggregate_income)

        # Keep unrelated probes, and exchange only the dispatch arms and
        # bindings for the original income obligation.
        alternate = deepcopy(catalogue)
        alternate_income = (aggregate_income,) if production_income == income else income
        probes = alternate["managedProbeChildren"][owner]
        for selector in production_income:
            probes.remove(selector.split(".", 1)[1])
        probes.extend(selector.split(".", 1)[1] for selector in alternate_income)
        bindings = alternate["reviewedGameplayDue"]["childSelectors"]
        bindings[:] = [line for line in bindings if line[:2] != [root, "OpeningIncome"]]
        bindings.extend([root, "OpeningIncome", selector] for selector in alternate_income)

        for data, expected_income in ((catalogue, production_income), (alternate, alternate_income)):
            probe_names = set(data["managedProbeChildren"][owner])
            self.assertLessEqual(common_probes, probe_names)
            roster_probes = {name for name in probe_names
                             if name.split(".", 1)[0] in ("OpeningIncome", "RosterOpeningOrders")}
            expected = (*expected_income, *orders)
            self.assertEqual(roster_probes, {selector.split(".", 1)[1] for selector in expected})
            keys = (*expected, *(f"{provider}.{name}" for name in sorted(probe_names - roster_probes)))
            cases = [dict(suite=provider, owner=owner, key=key) for key in keys]
            checkout.scenario.verify_recorded_cases(cases, data, provider)
            for selector in expected:
                with self.subTest(missing=selector, income=expected_income):
                    with self.assertRaisesRegex(ValueError, "differ from the checkout inventory"):
                        checkout.scenario.verify_recorded_cases(
                            [case for case in cases if case["key"] != selector], data, provider)

        full, staged = (catalogue, alternate) if production_income == income else (alternate, catalogue)
        bound = obligations(full)
        self.assertEqual({key: tuple(row["selectors"]) for key, row in bound.items()}, complete)
        staged_rows = obligations(staged)
        self.assertEqual(staged_rows["OpeningIncome"]["selector"], aggregate_income)
        self.assertEqual(tuple(staged_rows["RosterOpeningOrders"]["selectors"]), orders)

        for fault in ("missing-binding", "duplicate-binding", "missing-probe", "overlapping-income"):
            damaged = deepcopy(full)
            children = damaged["reviewedGameplayDue"]["childSelectors"]
            income_probe = [root, "OpeningIncome", income[-1]]
            probes = damaged["managedProbeChildren"][owner]
            if fault == "missing-binding":
                children.remove(income_probe)
            elif fault == "duplicate-binding":
                children.append(income_probe)
            elif fault == "missing-probe":
                probes.remove(income[-1].split(".", 1)[1])
            else:
                probes.append("OpeningIncome")
            with self.assertRaisesRegex(ValueError, "case selector|roster AI expansion"):
                checkout.reviewed_gameplay(damaged, admissions)

        results = {selector: dict(status="passed", timing=dict(CaseId=selector, Passed=True, Complete=True,
                                                               SetupTicks=2, LiveTicks=4, LiveUs=10_000))
                   for members in (*complete.values(), (aggregate_income,)) for selector in members}

        def measure(rows, evidence):
            sample = dict(caseBindings=deepcopy(list(rows.values())), allDueResolved=False)
            checkout.account_gameplay_timing(sample, {provider: dict(cases=evidence)})
            obligations = {row["predicate"]: row["timing"] for row in sample["caseBindings"]}
            return obligations, sample["timingCoverage"]

        timing, totals = measure(bound, results)
        self.assertEqual((totals["eligibleCases"], totals["covered"], totals["atOrAboveThreshold"],
                          totals["setupTicks"], totals["liveTicks"], totals["liveUs"]), (2, 2, 2, 12, 24, 60_000))
        self.assertEqual(timing["OpeningIncome"]["liveTicks"], 16)
        self.assertEqual(timing["RosterOpeningOrders"]["liveTicks"], 8)
        _, totals = measure(staged_rows, results)
        self.assertEqual((totals["eligibleCases"], totals["covered"], totals["liveTicks"]), (2, 2, 12))
        for change, disposition in (
                (None, "no-current-evidence"), ({"status": "reused"}, "reused"),
                ({"status": "failed"}, "unsuccessful"), ({"status": "skipped"}, "unsuccessful"),
                ({"status": "passed"}, "missing-timing")):
            evidence = results.copy()
            if change is None:
                evidence.pop(orders[0])
            else:
                evidence[orders[0]] = change
            timing, totals = measure(bound, evidence)
            self.assertEqual(timing["RosterOpeningOrders"]["disposition"], disposition)
            self.assertEqual((totals["covered"], totals["atOrAboveThreshold"], totals["liveTicks"]), (1, 1, 16))

        # Check retained recording bytes through the same reader as the
        # ordinary checkout join. A missing capture cannot hide behind a
        # matching ticket, including if its receipt declaration disappears.
        folder = self.folder / provider
        fixture = Path(checkout.__file__).parent.parent / "Tests/Fixtures/Situations"
        for selector, source in zip(orders, ("roster-ai-opening-guard", "roster-ai-opening-yard"), strict=True):
            completed = folder / "parts" / selector / "records/simulator/completed"
            completed.mkdir(parents=True)
            (completed / "capture.rcm").write_bytes((fixture / source / "original.rcm").read_bytes())
        declarations = [f"RECORDED {selector.removeprefix(provider + '.')} 1 verified, 1 staged" for selector in orders]
        outcome = dict(native=False, recorded=declarations,
                       simulation=checkout.scenario.simulation(folder, False, declarations))
        checkout.verify_roster_ai_captures(folder, outcome, orders)
        (completed / "capture.rcm").unlink()
        with self.assertRaisesRegex(ValueError, "verified histories"):
            checkout.verify_roster_ai_captures(folder, outcome, orders)
        skipped = dict(native=False, recorded=declarations[:1],
                       simulation=checkout.scenario.simulation(folder, False, declarations[:1]))
        with self.assertRaisesRegex(ValueError, "roster AI captures"):
            checkout.verify_roster_ai_captures(folder, skipped, orders)


    def test_reach_aggregates_admit_their_nested_situations(self):
        scenario = checkout.scenario
        trail = {
            *(f"trail-north-convoy-{width}-{seat}" for width in ("wide", "compact") for seat in (0, 1)),
            *(f"trail-crew-through-{seat}-{side}" for seat in (0, 1) for side in ("west", "east")),
        }
        reach = trail | {
            *(f"live-opening-{seat}-{faction}" for seat in (0, 1) for faction in ("far", "custodians")),
            *(f"works-recovery-{axis}-seat-{seat}" for axis in ("normal", "reversed") for seat in (0, 1)),
        }
        catalogue = scenario.situation_catalogue(runtime=True)
        root = scenario.PROJECT / "Tests/Fixtures/Situations"
        for suite, case, recipes in (
                ("REACH", "DuelChecks.TrailChecks", trail),
                ("RIDGE_MANAGED", "DuelChecks.ReachChecks", reach),
                ("RIDGE_FOCUS", "DuelChecks.ReachChecks", reach)):
            with self.subTest(suite=suite):
                host = suite == "RIDGE_FOCUS"
                names = {suite: {"host": host, "recording": "Host" if host else "Managed"}}
                key = f"{suite}.{case}"
                job = dict(key=key, suite=suite, resource="native")

                def inputs(bindings):
                    return set(scenario.runtime_files(
                        ["suite", suite], names, host, job, catalogue=bindings))

                expected = {root / recipe / leaf for recipe in recipes for leaf in workspace.SITUATION_FILES}
                if host:
                    expected.add(scenario.HOST)
                self.assertEqual(inputs(catalogue), expected)

                # A lost child must be visible at the isolated input boundary.
                omitted = "trail-north-convoy-wide-0"
                changed = dict(catalogue, **{key: [recipe for recipe in catalogue[key] if recipe != omitted]})
                self.assertEqual(expected - inputs(changed), {
                    root / omitted / leaf for leaf in workspace.SITUATION_FILES})

    def test_flight_contacts_and_trail_require_original_outcomes_and_current_timing(self):
        catalogue = checkout.record(Path(checkout.__file__).with_name("checkout_inventory.json"))
        review = checkout.reviewed_gameplay(catalogue, {row[0]: row[4] for row in catalogue["managedRoutes"]})
        flight, trail = checkout.FLIGHT_ROOT, checkout.TRAIL_ROOT
        cases = [row for row in review["caseBindings"] if row["root"] in (flight, trail)]
        self.assertEqual(sum(row["root"] == flight and row["selector"] is not None for row in cases), 31)
        timed = [row["predicate"] for row in cases if row["root"] == trail and row["selector"] is not None]
        self.assertEqual(sum(name.startswith(("NorthConvoy/", "CrewThrough/")) for name in timed), 8)
        self.assertCountEqual([name for name in timed if not name.startswith(("NorthConvoy/", "CrewThrough/"))],
                              ["RecruitmentChecks/RecruitmentFloor/0", "RecruitmentChecks/RecruitmentFloor/1",
                               "RecruitmentChecks/RecruitmentEscrow/0", "RecruitmentChecks/RecruitmentEscrow/1",
                               "ConvoyDecision/ConvoyDeliveryLane",
                               *(f"BridgePermits/ReducedLimitRaces/{site}/{action}"
                                 for site in ("far", "near") for action in ("retain", "cancel")),
                               *(f"PlayerSpan/{size}/seat-{seat}"
                                 for size in ("wide", "compact") for seat in (0, 1)),
                               "FreeTerrain/span/0", "FreeTerrain/span/1"])
        self.assertEqual(sum("assertedWith" in row for row in cases if row["root"] == trail), 14)
        convoy = "TRAIL.DuelChecks.TrailChecks.NorthConvoy.Compact.0"
        crew = "TRAIL.DuelChecks.TrailChecks.CrewThrough.1.West"
        dock = "FLIGHT_CONTACTS.dock-approach.seat-1.canted"
        paid = "FLIGHT_CONTACTS.real-paid-guard-transit"
        direct = "FLIGHT_CONTACTS.GuardLane.friendly"
        for provider, count, required in (
                ("FLIGHT_CONTACTS", 33, (paid, direct, "FLIGHT_CONTACTS.closed-expiry")),
                ("TRAIL", 15, (convoy, crew, "TRAIL.RidgeAdminV2", "TRAIL.DuelChecks.TrailChecks.BridgePermits"))):
            jobs = [dict(key=f"{provider}.{child}", suite=provider, owner=owner)
                    for _, suite, owner, *_ in catalogue["managedRoutes"] if suite == provider
                    for child in catalogue["managedProbeChildren"][owner]]
            self.assertEqual(len(jobs), count)
            checkout.scenario.verify_recorded_cases(jobs, catalogue, provider)
            for selector in required:
                others = [job for job in jobs if job["key"] != selector]
                self.assertEqual(len(others), count - 1)
                with self.assertRaisesRegex(ValueError, "differ from the checkout inventory"):
                    checkout.scenario.verify_recorded_cases(others, catalogue, provider)

        log = self.folder / "routes.log"
        board = dict(Board="A1234567", Survey=0x12345678B317131F)
        crew_case = "CrewThrough/seat-1/side--1"
        receiver = crew_case + "/to-receiver", dict(
            **board, Seat=1, Side=-1, DepartTick=130, CarrierTick=200, GuardTick=210, ArrivedTick=221,
            MaxGapMm=5010, FinalGapMm=4560, Paid=7)
        ore = crew_case + "/to-ore", dict(
            **board, Seat=1, Side=-1, DepartTick=221, CarrierTick=400, GuardTick=450, ArrivedTick=460,
            MaxGapMm=5020, FinalGapMm=4480, Paid=7)
        finished = crew_case + "/complete", dict(
            **board, Seat=1, Side=-1, Held=True, HeldCargo=7, FinalCargo=0, FinalStock=7, StoppedEscort=0)
        convoy_row = "NorthConvoy/compact/seat-0", dict(
            **board, Compact=True, Seat=0, Slot=64, SpanCount=70, OpenMask=[0, 1], DepartTick=160,
            CarrierTick=205, GuardTick=213, PhysicalCarrierTick=206, PhysicalGuardTick=214, Cargo=7,
            MaxGapMm=5050, Paid=240, CentreExitTick=250, PartialExitTick=251, ParkedExitTick=297)
        dock_row = "dock-approach/seat-1/canted", dict(
            Owner=1, Attacker=0, Heading=257, NaturalHeading=330, DockX=6000, DockY=-2500, StartX=120, StartY=4500,
            ApproachX=-20, ApproachY=4000, FiringX=-21, FiringY=4020, LaunchTick=20, ImpactTick=25, HullLoss=6)
        paid_row = "real-paid-guard-transit", dict(LaunchTick=20, LastTick=31, ImpactTicks=[24, 25], HullLosses=[5, 6])
        witnesses = {convoy: (convoy_row,), crew: (receiver, ore, finished), dock: (dock_row,), paid: (paid_row,)}

        def verify(selector, rows, **kwargs):
            self.write_probe(log, selector, rows, **kwargs)
            checkout.verify_reviewed_probe_outcomes(log, selector)

        def changed(row, **updates):
            name, facts = row
            return name, dict(facts, **updates)

        # Reach records each live convoy and both legs of each escort under
        # its own enclosing selector, in the original TrailFamilies order.
        nested = [(f"NorthConvoy/{width}/seat-{seat}",
                   dict(convoy_row[1], Compact=width == "compact", Seat=seat))
                  for width in ("wide", "compact") for seat in (0, 1)]
        for seat in (1, 0):
            for sign in (-1, 1):
                for name, facts in (receiver, ore, finished):
                    nested.append((f"CrewThrough/seat-{seat}/side-{sign}/" + name.rsplit("/", 1)[1],
                                   dict(facts, Seat=seat, Side=sign)))
        for owner in ("REACH.DuelChecks.TrailChecks", "RIDGE_MANAGED.DuelChecks.ReachChecks",
                      "RIDGE_FOCUS.DuelChecks.ReachChecks"):
            verify(owner, nested, prose="Changed progress wording\n")
            for wrong in (nested[1:], nested + [dock_row], nested[::-1], nested[:-1] + [nested[0]],
                          nested[:-1] + [changed(nested[-1], FinalStock=0)]):
                with self.subTest(owner=owner, rows=len(wrong)), self.assertRaises(ValueError):
                    verify(owner, wrong)
            with self.assertRaises(ValueError):
                verify(owner, nested, source=convoy)

        for selector, rows in witnesses.items():
            with self.subTest(selector=selector):
                verify(selector, rows)
                verify(selector, rows, prose="PASS unrelated wording\n", live_ticks=12 if selector == paid else 0)
                for malformed in (rows[1:], (*rows, rows[0])):
                    with self.assertRaises(ValueError):
                        verify(selector, malformed)
                with self.assertRaises(ValueError):
                    verify(selector, rows, source="SubstitutedCase")
        verify(direct, ())
        verify(direct, (), prose="PASS another summary\n")
        with self.assertRaises(ValueError):
            verify(direct, (), passed=False)
        with self.assertRaises(ValueError):
            verify(direct, (), metrics=False)

        for selector, malformed in (
            (convoy, (changed(convoy_row, ParkedExitTick=251),)),
            (convoy, (changed(convoy_row, PartialExitTick=211),)),
            (convoy, (changed(convoy_row, Slot=65),)),
            (convoy, (changed(convoy_row, OpenMask=[0, 0]),)),
            (crew, (receiver, changed(ore, ArrivedTick=445), finished)),
            (crew, (receiver, changed(ore, DepartTick=220), finished)),
            (crew, (receiver, changed(ore, Board="A1234566", Survey=board["Survey"]^1), finished)),
            (crew, (receiver, ore, changed(finished, Held=False))),
            (dock, (changed(dock_row, Heading=330),)),
            (paid, (changed(paid_row, ImpactTicks=[20, 25]),)),
            (paid, (changed(paid_row, HullLosses=[0, 6]),)),
        ):
            with self.subTest(selector=selector, malformed=malformed), self.assertRaises(ValueError):
                verify(selector, malformed)
        with self.assertRaises(ValueError):
            verify(paid, (paid_row,), live_ticks=11)

        def measure(selector, name=None, *, accepted=0, rejected=0, status="passed"):
            if name is None:
                row = dict(CaseId=selector, Passed=True, Complete=False, LiveTicks=0)
            else:
                counts = dict(LiveTicks=100, LiveUs=1_000, HeldSteps=0, ActorRows=400,
                              AcceptedOrders=accepted, RejectedOrders=rejected)
                row = dict(CaseId=selector, Passed=True, Complete=True, SetupTicks=5, SpanCount=1,
                           Spans=[dict(Name=name, **counts)], **counts)
            sample = dict(allDueResolved=False, caseBindings=deepcopy(cases))
            provider = selector.split(".", 1)[0]
            checkout.account_gameplay_timing(sample, {provider: dict(cases={selector: dict(status=status, timing=row)})})
            return sample["timingCoverage"]

        self.assertEqual(measure(paid, "real-paid-guard-transit", accepted=2)["covered"], 1)
        self.assertEqual(measure(convoy, "north-convoy", accepted=6, rejected=1)["covered"], 1)
        self.assertEqual(measure(crew, "crew-through", accepted=4)["covered"], 1)
        self.assertEqual(measure(crew, "crew-through", accepted=4, status="reused")["covered"], 0)
        coverage = measure(direct)
        self.assertEqual((coverage["shortDirectCovered"], coverage["shortDirectAtOrAboveThreshold"],
                          coverage["liveTicks"]), (1, 0, 0))
        with self.assertRaisesRegex(ValueError, "gameplay spans"):
            measure(crew, "north-convoy", accepted=4)
        with self.assertRaisesRegex(ValueError, "Unexpected gameplay transition"):
            measure(convoy, "north-convoy", accepted=6, rejected=0)
        with self.assertRaisesRegex(ValueError, "reported live timing"):
            measure(direct, "GuardLane/friendly")

    def verify_typed_probe_controls(self, log, selector, rows, altered):
        diagnostics = "PASS original wording for a reviewed probe\n"
        original_assertions = []
        self.write_probe(log, selector, rows, diagnostics)
        checkout.verify_reviewed_probe_outcomes(log, selector)
        checkout.scenario.case_log(log, assertions=original_assertions)
        self.assertEqual(len(original_assertions), 1)
        for prose in ("PASS changed cosmetic diagnostic\n", ""):
            with self.subTest(prose=prose):
                self.write_probe(log, selector, rows, prose)
                checkout.verify_reviewed_probe_outcomes(log, selector)
                assertions = []
                checkout.scenario.case_log(log, assertions=assertions)
                self.assertEqual(assertions, original_assertions)

        name, facts = rows[0]
        invalid = {
            "missing": rows[1:],
            "duplicate": rows + rows[:1],
            "wrong name": [(name + "-unexpected", facts), *rows[1:]],
            "wrong facts": altered,
            "reordered": [rows[1], rows[0], *rows[2:]],
        }
        for issue, changed in invalid.items():
            with self.subTest(issue=issue):
                self.write_probe(log, selector, changed, diagnostics)
                with self.assertRaises(ValueError):
                    checkout.verify_reviewed_probe_outcomes(log, selector)

        self.write_probe(log, selector, rows, diagnostics, source=selector + ".Previous")
        with self.assertRaises(ValueError):
            checkout.verify_reviewed_probe_outcomes(log, selector)
        self.write_probe(log, selector, rows, diagnostics, metrics=False)
        with self.assertRaises(ValueError):
            checkout.verify_reviewed_probe_outcomes(log, selector)

    def test_field_angles_and_live_opening_require_current_exact_spans_and_outcomes(self):
        log = self.folder / "probe.log"
        angles = "RIDGE_SCENARIOS.DuelChecks.FieldAngles"
        reach = "REACH.DuelChecks.ReachChecks.LiveOpening.1.Custodians"

        def span(name, ticks, accepted, rejected=0):
            return dict(Name=name, LiveTicks=ticks, LiveUs=1_000, HeldSteps=0,
                        ActorRows=23 * ticks, AcceptedOrders=accepted, RejectedOrders=rejected)

        def measure(selector, spans, status="passed", case_id=None):
            observed_id = selector if case_id is None else case_id
            timing = dict(Schema=2, CaseId=observed_id, Passed=True, Complete=True, Reason=None,
                          SpanCount=len(spans), SetupTicks=0, SetupUs=0, VerifyUs=0,
                          **{key: sum(row[key] for row in spans) for key in checkout.scenario.SPAN_TOTALS})
            timing["WallUs"] = timing["LiveUs"]
            metrics, outcomes = {}, {}
            markers = [f"SCENARIO_TIMING {json.dumps(timing)}"]
            markers.extend(f"SCENARIO_SPAN {json.dumps(dict(Schema=1, CaseId=observed_id, **row))}" for row in spans)
            markers.append(f"FAMILY {observed_id} passed elapsed_us={timing['LiveUs']}")
            for line in markers:
                checkout.scenario.timing_evidence(line, metrics, outcomes)
            row, = checkout.scenario.verified_timing(metrics, outcomes)["caseMetrics"]
            sample = dict(allDueResolved=False, caseBindings=[
                dict(root=root, predicate=predicate, classification="short-direct", selector=selector)
                for root, predicate in checkout.shared_span_owners(selector)])
            provider = selector.split(".", 1)[0]
            checkout.account_gameplay_timing(sample, {provider: dict(cases={selector: dict(status=status, timing=row)})})
            return sample["timingCoverage"]

        angle_variants = [f"signed-{side}-{edge}" for side in ("negative", "positive")
                          for edge in ("front-edge", "front-near", "rear-near", "rear-edge")]
        angle_variants += ["zero-heading", "front", "rear", "coincident-zero-heading", "moving", "crest"]
        angle_spans, angle_observations = [], []
        for seat in (0, 1):
            for variant in angle_variants:
                name = f"FieldAngles/{variant}/seat-{seat}"
                if variant == "crest":
                    angle_spans.append(span(name, 2, 3, 1))
                    facts = dict(Seat=seat, Forward=[True, False, False], Reverse=[True, False, False],
                                 HigherSeesLower=True, LowerSeesHigher=False, LowerAcceptedShot=False,
                                 Approach=50, Events=0)
                elif variant == "moving":
                    angle_spans.append(span(name, 5, 4, 4))
                    facts = dict(Seat=seat, Travel=50, DamageBeforeHit=0, ExpectedDamage=80,
                                 Damage=80, HeavyHealthLost=80)
                else:
                    angle_spans.append(span(name, 3, 2 if variant.endswith("zero-heading") else 3))
                    # Independent witnesses for the inclusive signed front and rear axes.
                    offsets = {"front-edge": (2000, 80), "front-near": (1999, 100),
                               "rear-near": (-1999, 100), "rear-edge": (-2000, 115)}
                    if variant.startswith("signed-"):
                        _, side, edge = variant.split("-", 2)
                        dx, damage = offsets[edge]
                        dy = -2000 if side == "negative" else 2000
                    else:
                        dx, damage = {"front": (2000, 80), "rear": (-2000, 115), "zero-heading": (0, 80),
                                      "coincident-zero-heading": (0, 0)}[variant]
                        dy = 0
                    facts = dict(Seat=seat, DX=dx, DY=dy, RawDamage=100 if damage else 1,
                                 ExpectedDamage=damage, InstantDamage=24, GuardHealthLost=24, LaunchTick=1,
                                 HitTick=3, Damage=damage, HeavyHealthLost=damage,
                                 Outcome="Hull" if damage else "ZeroHull", Lethal=False)
                angle_observations.append((name, facts))

        opening_spans, opening_observations = [], []
        for mode, adjusts, observed, builder, price in (
                ("unchanged", 1, False, 0, 0), ("hidden", 2, False, 29, 260),
                ("scouted", 2, True, 0, 0), ("fog off", 3, True, 0, 0)):
            opening_spans.append(span(f"investment-exposure-1-Custodians-{mode}", 14, adjusts))
            opening_spans.append(span(f"investment-decision-1-Custodians-{mode}", 0, 2))
            name = f"LiveOpening/seat-1/Custodians/{mode.replace(' ', '-')}"
            facts = dict(Seat=1, Faction="Custodians", Tick=16, Observed=observed,
                         Phase="Seating", Builder=builder, Quote=price)
            opening_observations.append((name, facts))
        angle_name, angle_facts = angle_observations[0]
        wrong_angles = [(angle_name, dict(angle_facts, Damage=angle_facts["Damage"] + 1)), *angle_observations[1:]]
        opening_name, opening_facts = opening_observations[2]
        wrong_opening = [*opening_observations[:2], (opening_name, dict(opening_facts, Observed=False)),
                         opening_observations[3]]
        for selector, spans, observations, wrong, count in (
                (angles, angle_spans, angle_observations, wrong_angles, 28),
                (reach, opening_spans, opening_observations, wrong_opening, 4)):
            with self.subTest(selector=selector):
                self.verify_typed_probe_controls(log, selector, observations, wrong)
                self.assertEqual(measure(selector, spans)["shortDirectCovered"], count)
                self.assertEqual(measure(selector, spans, "reused")["shortDirectCovered"], 0)
                self.assertEqual(measure(selector, spans, case_id=selector + ".Previous")["shortDirectCovered"], 0)
                with self.assertRaisesRegex(ValueError, "gameplay spans"):
                    measure(selector, spans[:-1])
                with self.assertRaisesRegex(ValueError, "timing span"):
                    measure(selector, spans + spans[:1])

        with self.assertRaisesRegex(ValueError, "gameplay transition"):
            measure(angles, [dict(angle_spans[0], RejectedOrders=1), *angle_spans[1:]])
        with self.assertRaisesRegex(ValueError, "controller decision"):
            measure(reach, [opening_spans[0], dict(opening_spans[1], AcceptedOrders=0), *opening_spans[2:]])

    def test_works_recovery_and_doctrine_keep_original_outcomes_and_time_each_arm_once(self):
        log = self.folder / "recovery.log"
        works = "REACH.DuelChecks.WorksRecoveryEdges"
        doctrine = "RIDGE_SCENARIOS.DuelChecks.CheckAllDoctrines.Seat0.Doctrine1"
        predicates = [f"WorksRecoveryEdges/{axis}/seat-{seat}/{phase}"
                      for axis in ("normal", "reversed") for seat in (0, 1) for phase in ("before", "after")]

        def span(name, ticks, accepted, rejected, held=0):
            return dict(Name=name, LiveTicks=ticks, LiveUs=1_000, HeldSteps=held, ActorRows=23 * ticks,
                        AcceptedOrders=accepted, RejectedOrders=rejected)

        def measure(selector, spans, status="passed"):
            timing = dict(CaseId=selector, Passed=True, Complete=True, SpanCount=len(spans), Spans=spans,
                          SetupTicks=20, **{key: sum(row[key] for row in spans) for key in checkout.scenario.SPAN_TOTALS})
            sample = dict(allDueResolved=False, caseBindings=[
                dict(root=root, predicate=predicate, classification="eligible-candidate", selector=selector)
                for root, predicate in checkout.shared_span_owners(selector)])
            provider = selector.split(".", 1)[0]
            checkout.account_gameplay_timing(sample, {provider: dict(cases={selector: dict(status=status, timing=timing)})})
            return sample["timingCoverage"]

        works_spans = [span(name, 100, 6, 6) if name.endswith("/before") else span(name, 68, 4, 5)
                       for name in predicates]
        works_observations = []
        for name in predicates:
            _, axis, arm, phase = name.split("/")
            seat = int(arm.removeprefix("seat-"))
            reversed_map, before = axis == "reversed", phase == "before"
            faction = "Custodians" if reversed_map == (seat == 0) else "FarShore"
            works_observations.append((name, dict(
                Seat=seat, Reversed=reversed_map, Before=before, Faction=faction,
                UnseenPhase="None", UnseenAttackAccepted=False, HitPhase="Disabled", HitHealth=0,
                RoundsSpent=1, ProgressLeft=1, StockBefore=500, RecoveryPrice=65, DebitedStock=435,
                RefundedStock=500 if before else None, RetryStock=435 if before else None,
                LostSponsor=True, BackupPresent=True, RecoveredOnline=True, RecoveredHealth=50,
                OriginalHealth=50, RecoveredRack=10, OriginalRack=10, RecoveredRadial=15,
                OriginalRadial=15, RecoveredStock=435, Winner=1 - seat)))
        doctrine_spans = [span("casualty-purchase-refund-and-funded-study", 60, 12, 4, 1),
                          span("casualty-completion-and-next-paid-work", 460, 4, 4),
                          span("intact-purchase-refund-and-funded-study", 60, 12, 4, 1),
                          span("intact-completion-and-next-paid-work", 500, 2, 2),
                          span("intact-guard-credit", 3, 0, 0),
                          span("intact-completed-upgrade-survives-loss", 1, 0, 0)]
        doctrine_observations = [
            ("CheckAllDoctrines/doctrine-1-casualty/seat-0",
             dict(Seat=0, Branch=1, OldLab=15, NewLab=18, StaleStudyAccepted=False, StaleCancelAccepted=False,
                  Doctrine=1, Stock=100, ExpectedStock=100, Rare=10, ExpectedRare=10, Workers=6, WorkersBefore=5)),
            ("CheckAllDoctrines/doctrine-1-intact/seat-0",
             dict(Seat=0, Branch=1, Doctrine=1, Siege=True, GuardVeteran=1, FreshDoctrine=0, FreshSiege=False)),
        ]
        works_name, works_facts = works_observations[0]
        wrong_works = [(works_name, dict(works_facts, RefundedStock=499)), *works_observations[1:]]
        doctrine_name, doctrine_facts = doctrine_observations[0]
        wrong_doctrine = [(doctrine_name, dict(doctrine_facts, NewLab=15)), doctrine_observations[1]]
        for selector, spans, observations, wrong, count in (
                (works, works_spans, works_observations, wrong_works, 8),
                (doctrine, doctrine_spans, doctrine_observations, wrong_doctrine, 2)):
            with self.subTest(selector=selector):
                self.verify_typed_probe_controls(log, selector, observations, wrong)
                coverage = measure(selector, spans)
                self.assertEqual((coverage["covered"], coverage["setupTicks"], coverage["liveTicks"]),
                                 (count, 20, sum(row["LiveTicks"] for row in spans)))
                self.assertEqual(measure(selector, spans, "reused")["covered"], 0)
                for altered in (spans[1:], [spans[0], *spans[:-1]]):
                    with self.assertRaisesRegex(ValueError, "gameplay spans"):
                        measure(selector, altered)

        with self.assertRaisesRegex(ValueError, "did not redo funded work"):
            measure(works, [span(predicates[0], 67, 6, 6), *works_spans[1:]])
        with self.assertRaisesRegex(ValueError, "Unexpected gameplay transition"):
            measure(doctrine, [dict(doctrine_spans[0], HeldSteps=0), *doctrine_spans[1:]])

    def test_standing_cases_keep_direct_assertions_and_require_current_order_transitions(self):
        catalogue = checkout.record(Path(checkout.__file__).with_name("checkout_inventory.json"))
        admissions = {row[0]: row[4] for row in catalogue["managedRoutes"]}
        reviewed = checkout.reviewed_gameplay(catalogue, admissions)
        cases = [row for row in reviewed["caseBindings"] if row["root"] == checkout.FOCUS_GAMEPLAY_ROOT
                 and row["predicate"].startswith("StandingChecks/")]
        self.assertEqual(len(cases), 17)
        self.assertEqual(len({row["selector"] for row in cases}), 17)

        prefix = "RIDGE_SCENARIOS.DuelChecks.StandingChecks."
        direct = prefix + "ServiceSight.0"
        live = prefix + "PaidRecruitmentReplacement"
        log = self.folder / "standing.log"
        outcomes = {
            direct: ("StandingChecks/ServiceSight/seat-0", dict(Seat=0, Warnings=2, Scout=12, State="Returning")),
            live: ("StandingChecks/paid-recruitment-replacement",
                   dict(RecruitDebit=90, TotalDebit=180, Price=90, Queued=1, Maintain=0)),
        }
        for selector, (name, facts) in outcomes.items():
            witness = (name, facts)
            for prose in ("PASS Standing useful diagnostic\n", "Updated diagnostics\n", ""):
                self.write_probe(log, selector, [witness], prose)
                checkout.verify_reviewed_probe_outcomes(log, selector)
            for other in ([], [witness, witness], [(name + "-unexpected", facts)]):
                self.write_probe(log, selector, other, "PASS Standing useful diagnostic\n")
                with self.assertRaisesRegex(ValueError, "observations|Invalid scenario observation"):
                    checkout.verify_reviewed_probe_outcomes(log, selector)
            changed = dict(facts, Warnings=1) if selector == direct else dict(facts, TotalDebit=90)
            self.write_probe(log, selector, [(name, changed)])
            with self.assertRaisesRegex(ValueError, "Invalid Warnings observation|changed standing outcomes"):
                checkout.verify_reviewed_probe_outcomes(log, selector)

        def span(name, ticks, accepted, rejected):
            return dict(Name=name, LiveTicks=ticks, LiveUs=1_000, HeldSteps=0,
                        ActorRows=20 * ticks, AcceptedOrders=accepted, RejectedOrders=rejected)

        def measure(spans, *, direct_status="passed", direct_ticks=0, live_status="passed", extras=()):
            timing = dict(CaseId=live, Passed=True, Complete=True, SpanCount=len(spans), Spans=spans,
                          SetupTicks=3, **{key: sum(row[key] for row in spans) for key in checkout.scenario.SPAN_TOTALS})
            results = {live: dict(status=live_status, timing=timing)}
            if direct_status is not None:
                results[direct] = dict(status=direct_status, timing=dict(
                    CaseId=direct, Passed=True, Complete=False, LiveTicks=direct_ticks))
            sample = dict(allDueResolved=False, caseBindings=deepcopy(cases) + list(extras))
            checkout.account_gameplay_timing(sample, {"RIDGE_SCENARIOS": dict(cases=results)})
            return sample["timingCoverage"]

        spans = [span("standing-paid-recruitment", 200, 9, 6), span("standing-paid-replacement", 7, 1, 0)]
        coverage = measure(spans)
        self.assertEqual((coverage["eligibleCases"], coverage["covered"], coverage["setupTicks"],
                          coverage["standingDirectAssertions"], coverage["standingDirectAssertionsCovered"]),
                         (17, 1, 3, 11, 1))
        coverage = measure(spans, direct_status="reused", live_status="reused")
        self.assertEqual((coverage["covered"], coverage["standingDirectAssertionsCovered"]), (0, 0))
        self.assertEqual(measure(spans, direct_status=None)["standingDirectAssertionsCovered"], 0)
        with self.assertRaisesRegex(ValueError, "reported live timing"):
            measure(spans, direct_ticks=1)
        for bad in (spans[:1], [spans[0], spans[0]]):
            with self.assertRaisesRegex(ValueError, "gameplay spans"):
                measure(bad)
        with self.assertRaisesRegex(ValueError, "Unexpected gameplay transition"):
            measure([spans[0], dict(spans[1], AcceptedOrders=0)])
        duplicated = dict(next(row for row in cases if row["selector"] == direct), predicate="wrong direct owner")
        coverage = measure(spans, extras=[duplicated])
        self.assertEqual(coverage["standingDirectAssertionsCovered"], 0)

    def test_endings_require_each_terminal_outcome_and_keep_direct_ticks_out_of_speed_credit(self):
        log = self.folder / "endings.log"
        prefix = "RIDGE_ROLES.DuelChecks.Endings."
        vessels = prefix + "IsolatedVessels.0"
        delivery = prefix + "LastDelivery.1"
        pier = prefix + "LastPier.0"
        volley = prefix + "TerminalVolley"

        def span(name, ticks, accepted=0, rejected=0, held=0):
            return dict(Name=name, LiveTicks=ticks, LiveUs=1_000, HeldSteps=held, ActorRows=3 * ticks,
                        AcceptedOrders=accepted, RejectedOrders=rejected)

        catalogue = checkout.record(Path(checkout.__file__).with_name("checkout_inventory.json"))
        review = checkout.reviewed_gameplay(catalogue, {row[0]: row[4] for row in catalogue["managedRoutes"]})
        cases = [row for row in review["caseBindings"] if row["root"] == "case:public/RIDGE_ROLES/DuelChecks.Endings"]
        self.assertEqual(len(cases), 57)
        self.assertEqual(sum(row["classification"] == "short-direct" for row in cases), 27)
        self.assertTrue(all(row["selector"].startswith(prefix) for row in cases))
        self.assertEqual({row["predicate"] for row in cases if row["predicate"].startswith("LastPier/")},
                         {f"LastPier/seat-{seat}/{distance}" for seat in (0, 1) for distance in (20000, 24000)})

        def measure(selector, spans, status="passed"):
            timing = dict(CaseId=selector, Passed=True, Complete=True, SpanCount=len(spans), Spans=spans,
                          SetupTicks=7, **{key: sum(row[key] for row in spans) for key in checkout.scenario.SPAN_TOTALS})
            sample = dict(allDueResolved=False, caseBindings=deepcopy(cases))
            checkout.account_gameplay_timing(sample, {"RIDGE_ROLES": dict(cases={selector: dict(status=status, timing=timing)})})
            actual = {row["predicate"]: row["timing"] for row in sample["caseBindings"] if row["selector"] == selector}
            return sample["timingCoverage"], actual

        direct_spans = [
            span("IsolatedVessel/seat-0/Ferry", 1, rejected=2, held=1),
            span("IsolatedVessel/seat-0/Skimmer", 1, rejected=2, held=1),
            span("SpentSea/seat-0", 1, rejected=2, held=1),
            span("CutterWithReachableHQ/seat-0", 1),
            span("IsolatedVessel/seat-0/Cutter", 1, rejected=2, held=1),
        ]
        live_spans = [
            span("LastDelivery/seat-1/loading", 14, accepted=3),
            span("LastDelivery/seat-1/lost-dock", 1, rejected=2, held=1),
            span("LastDelivery/seat-1/retained-dock", 32),
        ]
        pier_spans = [
            span("LastPier/seat-0/20000", 1, rejected=2, held=1),
            span("LastPier/seat-0/20000-stock", 1),
            span("LastPier/seat-0/24000-hidden", 3, accepted=3),
            span("LastPier/seat-0/24000", 8, accepted=2),
        ]
        volley_spans = [
            span(f"TerminalVolley/seat-{seat}/{mode}", 3, accepted=accepted, rejected=rejected)
            for seat in (0, 1) for mode, accepted, rejected in (
                ("simultaneous", 2, 1), ("one-short", 1, 1), ("complete", 2, 0))
        ]
        for selector, spans in ((vessels, direct_spans), (delivery, live_spans), (pier, pier_spans),
                                (volley, volley_spans)):
            with self.subTest(selector=selector):
                def endpoint(name):
                    if name.startswith(("IsolatedVessel/", "SpentSea/")) or name.endswith(("/lost-dock", "/retained-dock", "/20000")):
                        return dict(Finish="Draw", Winner=None, DeadPosition=True, Tick=10)
                    if name.endswith("/simultaneous"):
                        return dict(Finish="Draw", Winner=None, DeadPosition=False, Tick=10)
                    if name.endswith("/one-short"):
                        return dict(Finish="Victory", Winner=1 - int(name.split("/")[1][-1]), DeadPosition=False, Tick=10)
                    return dict(Finish="Ongoing", Winner=None, DeadPosition=False, Tick=10)

                witnesses = [(row["Name"], endpoint(row["Name"])) for row in spans]
                for prose in ("PASS Ending useful diagnostic\n", "Updated diagnostics\n", ""):
                    self.write_probe(log, selector, witnesses, prose)
                    checkout.verify_reviewed_probe_outcomes(log, selector)
                for altered in (witnesses[1:], [*witnesses, witnesses[0]], witnesses[::-1]):
                    self.write_probe(log, selector, altered, "PASS Ending useful diagnostic\n")
                    with self.assertRaisesRegex(ValueError, "observations|Invalid scenario observation"):
                        checkout.verify_reviewed_probe_outcomes(log, selector)
                name, facts = witnesses[0]
                wrong = dict(facts, Winner=0)
                self.write_probe(log, selector, [(name, wrong), *witnesses[1:]])
                with self.assertRaisesRegex(ValueError, "Invalid Winner observation"):
                    checkout.verify_reviewed_probe_outcomes(log, selector)
                for altered in (spans[1:], [*spans[:-1], spans[0]], spans[::-1]):
                    with self.assertRaisesRegex(ValueError, "gameplay spans"):
                        measure(selector, altered)

        coverage, cases_by_name = measure(vessels, direct_spans)
        self.assertEqual((coverage["shortDirectCovered"], coverage["shortDirectAtOrAboveThreshold"],
                          coverage["atOrAboveThreshold"], coverage["liveTicks"]), (4, 0, 0, 0))
        self.assertEqual(cases_by_name["IsolatedVessel/seat-0/Cutter"], dict(disposition="direct-assertion"))
        coverage, cases_by_name = measure(delivery, live_spans)
        self.assertEqual((coverage["covered"], coverage["setupTicks"], coverage["liveTicks"]), (2, 7, 47))
        self.assertEqual(cases_by_name["LastDelivery/seat-1/retained-dock"]["liveTicks"], 46)
        self.assertEqual(cases_by_name["LastDelivery/seat-1/lost-dock"]["liveTicks"], 1)
        self.assertEqual(measure(delivery, live_spans, "reused")[0]["covered"], 0)
        with self.assertRaisesRegex(ValueError, "Unexpected gameplay transition"):
            measure(vessels, [dict(direct_spans[0], HeldSteps=0), *direct_spans[1:]])
        with self.assertRaisesRegex(ValueError, "Unexpected gameplay transition"):
            measure(delivery, [live_spans[0], dict(live_spans[1], RejectedOrders=1), live_spans[2]])
        coverage, cases_by_name = measure(pier, pier_spans)
        self.assertEqual((coverage["covered"], coverage["liveTicks"]), (2, 13))
        self.assertEqual(cases_by_name["LastPier/seat-0/20000"]["liveTicks"], 2)
        self.assertEqual(cases_by_name["LastPier/seat-0/24000"]["liveTicks"], 11)
        with self.assertRaisesRegex(ValueError, "Unexpected gameplay transition"):
            measure(pier, [pier_spans[0], dict(pier_spans[1], HeldSteps=1), *pier_spans[2:]])
        with self.assertRaisesRegex(ValueError, "Unexpected gameplay transition"):
            measure(pier, [*pier_spans[:2], dict(pier_spans[2], AcceptedOrders=1), pier_spans[3]])
        self.assertEqual(measure(volley, volley_spans)[0]["shortDirectCovered"], 6)
        with self.assertRaisesRegex(ValueError, "Unexpected gameplay transition"):
            measure(volley, [*volley_spans[:2], dict(volley_spans[2], RejectedOrders=1), *volley_spans[3:]])


class EditorOutcome(unittest.TestCase):
    def test_real_static_obligations_require_every_bound_role(self):
        project = Path(__file__).resolve().parents[1]
        catalogue = json.loads((project / "Tools/checkout_inventory.json").read_bytes())
        roles = checkout.editor_plan(catalogue, project)
        rows = {key: dict(selection=key, caseIds=row["cases"]) for key, row in roles.items()}
        resolve = checkout.editor_pipeline.editor_static_outcomes
        prefix = "tool:public/test/editor-static/"
        self.assertEqual(set(resolve(catalogue, rows).values()), {"passed"})
        no_gpu = dict(rows)
        del no_gpu["unity-editmode-metal"]
        actual = resolve(catalogue, no_gpu)
        self.assertEqual(actual[prefix + "RidgeTraceGraphTests.CheckCapacity"], "passed")
        for name in ("RidgeTraceGraphTests.Run", "RiverMirrorFormatTests.VerifyTargetLifetimes",
                     "ValleyCompositeTests.VerifyGraphics", "RidgeProjectionTests.VerifyBurst"):
            self.assertEqual(actual[prefix + name], "blocked")
        no_cpu = dict(rows)
        del no_cpu["unity-editmode"]
        self.assertEqual(resolve(catalogue, no_cpu)[prefix + "RidgeTraceGraphTests.Run"], "blocked")
        catalogue["editorStaticRoutes"].pop()
        with self.assertRaisesRegex(ValueError, "Missing original static"):
            checkout.editor_plan(catalogue, project)

    def setUp(self):
        scratch = TemporaryDirectory()
        self.addCleanup(scratch.cleanup)
        self.project = Path(scratch.name).resolve() / "Crossing"
        config = self.project / "ProjectSettings/ProjectVersion.txt"
        config.parent.mkdir(parents=True)
        config.write_text("m_EditorVersion: 6000.7.1f1\nm_EditorVersionWithRevision: 6000.7.1f1 (d6f3d73be958)\n")
        self.folder = self.project / "Logs/pipeline-test-owned"
        self.folder.mkdir(mode=0o700, parents=True)
        self.editor_log = self.folder / "editor.log"
        self.editor_log.write_text(
            f"Batch mode: YES\n-logFile\n{self.editor_log}\n"
            f"Successfully changed project path to: {self.project}\n"
            "Initialize engine version: 6000.7.1f1 (d6f3d73be958)\n"
            f"Forcing GfxDevice: Null\nSaving results to: {self.folder / 'tests.xml'}\n")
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
        root, seal, before, after, engine = self.editor_import_fixture()
        with patch.object(workspace.source_rights, "registered_source", return_value=seal), \
                patch.object(workspace.source_rights, "inventory_id", return_value=seal["privateSources"]), \
                patch.object(workspace, "idle") as idle:
            for _ in range(2):
                for key, body in after.items():
                    self.assertEqual((root / key).read_bytes(), before[key])
                    (root / key).write_bytes(body)
                self.assertEqual(workspace.restore_editor_import(root, seal, engine),
                                 {key: hashlib.sha256(body).hexdigest() for key, body in after.items()})
            self.assertEqual(idle.call_count, 2)
        for key in after:
            self.assertEqual((root / key).read_bytes(), before[key])
        self.assertEqual(self.verify([self.announced, self.outcome]), self.outcome)

    def editor_import_fixture(self):
        root = self.project.parent
        source = TemporaryDirectory()
        self.addCleanup(source.cleanup)
        origin = Path(source.name).resolve()
        git = ["/usr/bin/git", "-C", str(origin), "--no-lazy-fetch", "--no-replace-objects"]
        env = dict(PATH=os.defpath, GIT_CONFIG_NOSYSTEM="1", GIT_CONFIG_GLOBAL=os.devnull,
                   GIT_ALLOW_PROTOCOL="")
        subprocess.run([*git, "init", "--quiet"], env=env, check=True)
        engine = "6000.7.1f1 (d6f3d73be958)"
        before = {key: b"sealed Unity input\n" for key in workspace.EDITOR_IMPORT_WRITES}
        after = {key: b"reviewed Unity import\n" for key in before}
        before[workspace.PROJECT_VERSION] = (root / workspace.PROJECT_VERSION).read_bytes()
        digest = lambda body: hashlib.sha256(body).hexdigest()
        pairs = {key: [digest(before[key]), digest(body)] for key, body in after.items()}
        case = dict(engine=engine, projectVersion=digest(before[workspace.PROJECT_VERSION]), changes=pairs)
        before[workspace.STAGE_IMPORTS] = json.dumps(
            dict(schema=1, cases={"stage": {}}, editorTests={"editmode": case})).encode()
        for key, body in before.items():
            for directory in (root, origin):
                path = directory / key
                path.parent.mkdir(parents=True, exist_ok=True)
                path.write_bytes(body)
        subprocess.run([*git, "add", "--", "Crossing"], env=env, check=True)
        subprocess.run([*git, "-c", "user.name=Fixture", "-c", "user.email=fixture@example.test",
                        "-c", "commit.gpgsign=false", "commit", "--quiet", "-m", "Import contract"],
                       env=env, check=True)
        revision = subprocess.check_output([*git, "rev-parse", "HEAD"], env=env, text=True).strip()
        seal = dict(sourceCheckout=dict(path=str(origin)), revision=revision, executables=[],
                    owner="fixture-owner", path=str(root),
                    privateSources=digest(b"reviewed rights"),
                    files={key: digest(body) for key, body in before.items()})
        return root, seal, before, after, engine

    def test_refuses_missing_duplicate_wrong_role_or_stale_result(self):
        wrong = deepcopy(self.outcome)
        wrong["selection"] = "unity-editmode-metal"
        controls = ([self.announced], [self.announced, self.outcome, self.outcome], [self.announced, wrong])
        for rows in controls:
            with self.subTest(rows=rows), self.assertRaises(ValueError):
                self.verify(rows)
        with self.assertRaisesRegex(ValueError, "Stale"):
            self.verify([self.announced, self.outcome], previous=[self.folder])
        original = self.editor_log.read_bytes()
        for damaged in (b"owned log\n", original.replace(b"Null", b"Metal"), original + b"Leak Detected: buffer\n"):
            self.editor_log.write_bytes(damaged)
            with self.assertRaises(ValueError):
                self.verify([self.announced, self.outcome])
        self.editor_log.write_bytes(original)
        self.xml.write_text(self.xml.read_text().replace('testcasecount="3"', 'testcasecount="4"'))
        with self.assertRaisesRegex(ValueError, "count"):
            self.verify([self.announced, self.outcome])
        root, seal, before, after, engine = self.editor_import_fixture()
        key = sorted(after)[0]
        with patch.object(workspace.source_rights, "registered_source", return_value=seal), \
                patch.object(workspace.source_rights, "inventory_id", return_value=seal["privateSources"]), \
                patch.object(workspace, "idle"):
            for fault in ("unreviewed bytes", "partial import", "wrong engine"):
                invalid = dict(after)
                if fault == "unreviewed bytes":
                    invalid[key] += b"unreviewed"
                elif fault == "partial import":
                    invalid[key] = before[key]
                for path, body in invalid.items():
                    (root / path).write_bytes(body)
                with self.subTest(fault=fault), self.assertRaisesRegex(ValueError, "Unreviewed Editor import"):
                    workspace.restore_editor_import(root, seal, "foreign engine" if fault == "wrong engine" else engine)
                self.assertEqual({path: (root / path).read_bytes() for path in invalid}, invalid)
            read_blob = workspace._committed_import_blob
            other = sorted(after)[-1]
            registered = dict(seal, owner="wrong-owner")
            with patch.object(workspace.source_rights, "registered_source", return_value=registered), \
                    self.assertRaisesRegex(ValueError, "source registration"):
                workspace.restore_editor_import(root, seal, engine)
            self.assertEqual({path: (root / path).read_bytes() for path in after}, after)
            with patch.object(workspace, "_committed_import_blob", side_effect=lambda source, path, **kwargs:
                              b"wrong preimage" if path == other else read_blob(source, path, **kwargs)), \
                    self.assertRaisesRegex(ValueError, "preimage does not match"):
                workspace.restore_editor_import(root, seal, engine)
            self.assertEqual({path: (root / path).read_bytes() for path in after}, after)
            def missing_preimage(source, path, **kwargs):
                if path == other:
                    raise ValueError("Missing committed import input")
                return read_blob(source, path, **kwargs)

            with patch.object(workspace, "_committed_import_blob", side_effect=missing_preimage), \
                    self.assertRaisesRegex(ValueError, "Missing committed import input"):
                workspace.restore_editor_import(root, seal, engine)
            self.assertEqual({path: (root / path).read_bytes() for path in after}, after)
            replace = workspace.os.replace

            def interrupt_second(source, target):
                if target == root / other:
                    raise KeyboardInterrupt
                replace(source, target)

            with patch.object(workspace.os, "replace", side_effect=interrupt_second), \
                    self.assertRaises(KeyboardInterrupt):
                workspace.restore_editor_import(root, seal, engine)
            self.assertEqual({path: (root / path).read_bytes() for path in after}, after)
            self.assertFalse(list(root.rglob(".crossing-editor-*")))
            workspace.restore_editor_import(root, seal, engine)
            self.assertEqual({path: (root / path).read_bytes() for path in after},
                             {path: before[path] for path in after})


class ExplainAndAdmission(unittest.TestCase):
    def setUp(self):
        scratch = TemporaryDirectory()
        self.addCleanup(scratch.cleanup)
        self.root = Path(scratch.name).resolve()

    def _wjson(self, path, data):
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_text(json.dumps(data))
        return workspace.sha(path)

    def _py_run(self, name, *, status=0, case_status="passed", with_unit=True, with_done=True,
                extra="", origin=None, decision=None, declared=None, planned=None,
                slot_exp=None, missing_summary=False, dup_key=False, tamper_log=False):
        folder, key, sha = self.root / name, "Tools/test_guard.py", "a" * 64
        folder.mkdir(parents=True, exist_ok=True)
        decl = list(declared or ["test_guard.Guard.test_actual"])
        rep = dict(provider=key, sha256=sha, declared=decl, executed=decl,
                   results=[dict(id=c, status=case_status) for c in decl])
        lines = ([extra.rstrip("\n")] if extra else []) + (
            [checks.UNIT_RESULTS + json.dumps(rep, separators=(",", ":"))] if with_unit else []) + (
            [checks.UNIT_COMPLETED + sha] if with_done else [])
        log = folder / "check-001.log"
        log.write_text(("\n".join(lines) + "\n") if lines else "")
        log_sha = workspace.sha(log)
        if tamper_log:
            log.write_text(log.read_text() + "tampered\n")
        p_sha = self._wjson(folder / "plan.json", dict(
            profile="targeted", purpose="local", workspace="b" * 64, selected=[key],
            inventory={key: dict(provider="python")}, pythonCases={key: list(planned or decl)}))
        row = dict(status=status, evidence=str(log), log=log_sha,
                   **({"python": rep} if with_unit else {}),
                   **({"origin": origin} if origin is not None else {}),
                   **({"decision": decision} if decision is not None else {}),
                   **({"slotWaitExpired": slot_exp} if slot_exp is not None else {}))
        res_path = folder / "results.json"
        if dup_key:
            item = json.dumps(row)
            res_path.write_text(f'{{"{key}":{item},"{key}":{item}}}')
            r_sha = workspace.sha(res_path)
        else:
            r_sha = self._wjson(res_path, {key: row})
        if not missing_summary:
            self._wjson(folder / "summary.json", dict(
                complete=True, blocker=None, missing=[], passed=int(status == 0), requested=1,
                failed=int(status != 0), causes={}, plan=p_sha, results=r_sha,
                firstFailure=key if status else None))
        return folder, key, decl[0]

    def _fam_run(self, name, *, msg="Depot loss mismatch", expected=40, actual=25, tick=120,
                 assertion="DepotDeliveryCount", reason="AssertionFailed", bundle=True,
                 suite_pass=False, extra_a="", sibling_reused=None, tamper_seal=False,
                 wall_timeout=False, changed_dep=None, wrapper=False, stale_wrapper=False,
                 ambig_binding=False):
        run_root = self.root / name
        folder = (run_root / "checks") if wrapper else run_root
        sdir, suite = folder / "suites", "TEST_SUITE"
        ca, cb, ta, tb = f"{suite}.CaseA", f"{suite}.CaseB", "A" * 64, "B" * 64
        pa, pb = sdir / suite / "parts" / ca, sdir / suite / "parts" / cb
        pa.mkdir(parents=True, exist_ok=True)
        pb.mkdir(parents=True, exist_ok=True)
        log_b = f"PASS CaseB\nFAMILY {cb} passed elapsed_us=12\nSTAGE verified {cb} {tb}\n"
        (pb / "output.log").write_text(log_b)
        sha_b = workspace.sha(pb / "output.log")
        if suite_pass:
            log_a, st_a = f"PASS CaseA\n{extra_a}FAMILY {ca} passed elapsed_us=10\nSTAGE verified {ca} {ta}\n", 0
        else:
            lines = [extra_a.rstrip("\n")] if extra_a else []
            if not wall_timeout and changed_dep is None:
                pf = dict(schema=2, suite=suite, family="CaseA", reason=reason,
                          assertion=assertion, failingTick=tick, message=msg)
                lines += [checkout.scenario.PRIMARY_FAILURE + json.dumps(pf, separators=(",", ":")),
                          f"FAMILY {ca} failed elapsed_us=15", f"FAILED local case {ca} {ta}"]
            log_a, st_a = "\n".join(lines) + "\n", (124 if wall_timeout else 1)
        (pa / "output.log").write_text(log_a)
        sha_a = workspace.sha(pa / "output.log")
        if bundle and not suite_pass:
            bdir = pa / "records/failed/bundle-1"
            self._wjson(bdir / "case.json", dict(format=2, suite=suite, family="CaseA", matches=1, hosts=0, message=msg, expected=expected, actual=actual))
            self._wjson(bdir / "failure.json", dict(name="CaseA", failingTick=tick, message=msg, assertion=assertion, expected=expected, actual=actual))
            self._wjson(bdir / "managed.json", dict(format=1, evidence="C" * 64))
            (bdir / "history.rcm").write_bytes(b"match")
        comb = sdir / suite / "output.log"
        comb.write_text(log_a + log_b)
        slog_sha = workspace.sha(comb)
        asm = "d" * 64
        build = dict(source=dict(profile=dict(TargetPath="/tmp/Checks.dll")), outputs={"Checks.dll": asm}, situations={ca: ["recipe-a"]})
        b_sha = self._wjson(sdir / "build.json", build)
        jobs = [dict(key=k, suite=suite, ticket=t, resource="native", owner="DuelChecks.TestSuite", command=["--suite-jobs", suite])
                for k, t in ((ca, ta), (cb, tb))]
        t_b = dict(ticket=tb, log=sha_b, status=0,
                   **({} if suite_pass else dict(simulation=checkout.scenario.simulation(pb, False, []))),
                   **({"reused": sibling_reused} if sibling_reused else {}))
        srow = dict(key=suite, args=["suite", suite], inputs={}, status=0 if suite_pass else st_a,
                    pass_lines=2 if suite_pass else 1, recorded=[], native=False, log=slog_sha,
                    assertions={ca: checkout.scenario.fingerprint(["PASS CaseA"] if suite_pass else []),
                                cb: checkout.scenario.fingerprint(["PASS CaseB"])},
                    tickets=[dict(ticket=ta, log=sha_a, status=st_a), t_b])
        if suite_pass:
            srow["simulation"] = checkout.scenario.simulation(sdir / suite, False, [])
        else:
            srow.update(error=msg, diagnosticCase=ca, lastKnown=dict(state=dict(Tick=tick), events=[]))
            if wall_timeout:
                srow["wallTimeout"] = True
            if changed_dep is not None:
                srow["changedDependency"] = changed_dep
        r_sha = self._wjson(sdir / "receipt.json", dict(
            schema=checkout.scenario.BATCH_SCHEMA, purpose="local", families={suite: jobs}, source="e" * 64,
            assembly=asm, target="Checks.dll", build=b_sha, requested=1, results=[srow], complete=True,
            failures=int(not suite_pass), firstFailure=None if suite_pass else suite))
        (sdir / "receipt.sha256").write_text(("0" * 64 if tamper_seal else r_sha) + "\n")
        p_sha = self._wjson(folder / "plan.json", dict(
            profile="targeted", purpose="local", workspace="2" * 64, build=checks.build_id(build),
            assembly=asm, selected=[suite], inventory={suite: dict(provider="managed")}))
        res_sha = self._wjson(folder / "results.json", {suite: dict(status=srow["status"], evidence=str(comb), log=slog_sha)})
        self._wjson(folder / "summary.json", dict(
            complete=True, blocker=None, missing=[], passed=int(suite_pass), requested=1, failed=int(not suite_pass),
            causes={}, plan=p_sha, results=res_sha, suiteReceipt=r_sha, firstFailure=None if suite_pass else suite))
        if wrapper:
            rid = f"case:public/{suite}/DuelChecks.TestSuite"
            bindings = [dict(root=rid, predicate="case-a/delivery", selector=ca), dict(root=rid, predicate="case-b/control", selector=cb)]
            if ambig_binding:
                bindings.append(dict(root=rid + "2", predicate="dup", selector=ca))
            self._wjson(run_root / "plan.json", dict(invocation=str(folder), workspace=("stale" if stale_wrapper else "2" * 64)))
            self._wjson(run_root / "inventory.json", dict(reviewedGameplay=dict(caseBindings=bindings, supplemental=dict(caseBindings=[]))))
        return (run_root if wrapper else folder), ca, cb

    def test_explain_typed_success_failure_and_expected_negative(self):
        # Real checkout wrapper has inventory.json + plan.json + checks/ child.
        run_dir, ca, cb = self._fam_run("cold-red", wrapper=True)
        rep = checks.explain(run_dir, ca)
        self.assertTrue(rep["invocation"]["evidenceValid"])
        self.assertEqual(rep["provider"], dict(key="TEST_SUITE", kind="managed", status=1))
        self.assertEqual((rep["case"]["originalId"], rep["case"]["originalPredicate"], rep["case"]["owner"], rep["case"]["assertion"]),
                         ("case:public/TEST_SUITE/DuelChecks.TestSuite", "case-a/delivery", "DuelChecks.TestSuite", "DepotDeliveryCount"))
        self.assertEqual((rep["classification"], rep["phase"], rep["expected"], rep["actual"], rep["failingTick"]),
                         ("assertion-failure", "assertion", 40, 25, 120))
        self.assertEqual((rep["replay"]["situations"], rep["replay"]["lastKnown"]["state"]["Tick"]), (["recipe-a"], 120))
        self.assertIn("Tools/scenario.sh regress", rep["nextStep"])
        self.assertEqual((checks.explain(run_dir)["case"]["key"], checks.explain(run_dir, cb)["classification"]), (ca, "pass"))
        # Stale wrapper plan and ambiguous caseBinding are rejected / left unbound.
        self.assertEqual(checks.explain(self._fam_run("stale-wrap", wrapper=True, stale_wrapper=True)[0], ca)["classification"], "unknown")
        amb = checks.explain(self._fam_run("ambig-wrap", wrapper=True, ambig_binding=True)[0], ca)
        self.assertIsNone(amb["case"]["originalId"])
        self.assertTrue(any("Ambiguous" in u for u in amb["unavailable"]))
        out = StringIO()
        with redirect_stdout(out):
            self.assertEqual(checks.cli(["explain", str(run_dir), "--case", ca]), 0)
        self.assertEqual(json.loads(out.getvalue()), rep)
        # Null assertion & expected stay None (never fabricate assertion ID from reason like InvalidDataException).
        null_rep = checks.explain(self._fam_run("null-assert", bundle=False, assertion=None, reason="InvalidDataException")[0], ca)
        self.assertEqual((null_rep["classification"], null_rep["case"]["assertion"], null_rep["expected"], null_rep["actual"]),
                         ("assertion-failure", None, None, None))
        self.assertTrue(any("assertion ID" in u for u in null_rep["unavailable"]) and any("expected/actual" in u for u in null_rep["unavailable"]))
        # Green Python & suite controls (both family and whole-suite verified via scenario owner readers).
        gp, pk, pc = self._py_run("green-py", status=0)
        self.assertEqual((checks.explain(gp, pk)["classification"], checks.explain(gp, pc)["classification"]), ("pass", "pass"))
        gf = self._fam_run("green-fam", suite_pass=True)[0]
        self.assertEqual((checks.explain(gf, ca)["classification"], checks.explain(gf, "TEST_SUITE")["classification"]), ("pass", "pass"))
        # Declared expected-negative controls under <checks>/check-001/examples via verify_example_refusal.
        inv = self.root / "examples-run"
        ex_log = inv / "check-001.log"
        ex_dir = inv / "check-001/examples"
        ex_dir.mkdir(parents=True)
        ex_log.write_text("ok\n")
        p_sha = self._wjson(inv / "plan.json", dict(profile="targeted", purpose="local", selected=["scenario-examples"],
                                                    inventory={"scenario-examples": dict(provider="examples")}))
        r_sha = self._wjson(inv / "results.json", {"scenario-examples": dict(status=0, evidence=str(ex_log), log=workspace.sha(ex_log))})
        self._wjson(inv / "summary.json", dict(complete=True, blocker=None, missing=[], passed=1, requested=1, failed=0, causes={}, plan=p_sha, results=r_sha, firstFailure=None))
        # Unverified arbitrary status=0 provider is never reported as pass.
        self.assertEqual(checks.explain(inv, "scenario-examples")["classification"], "unknown")
        # Missing declared control -> missing.
        self.assertEqual((checks.explain(inv, "invalid-suite")["classification"], checks.explain(ex_dir, "invalid-suite")["classification"]), ("missing", "missing"))
        # Valid declared control -> expected-negative from both invocation and examples dir.
        self._wjson(ex_dir / "invalid-suite-status.json", dict(status=1))
        (ex_dir / "invalid-suite.log").write_text('SCENARIO_REFUSAL {"schema":1,"code":"unknown-suite"}\n')
        for target_dir in (inv, ex_dir):
            neg = checks.explain(target_dir, "invalid-suite")
            self.assertEqual((neg["classification"], neg["phase"], neg["expected"], neg["actual"]),
                             ("expected-negative", "refusal", dict(refusalCode="unknown-suite", status=1), dict(refusalCode="unknown-suite", status=1)))
        # Wrong refusal code -> assertion-failure; unregistered refusal -> NEVER expected-negative (unknown).
        (ex_dir / "invalid-suite.log").write_text('SCENARIO_REFUSAL {"schema":1,"code":"menu-recording-mismatch"}\n')
        self.assertEqual(checks.explain(ex_dir, "invalid-suite")["classification"], "assertion-failure")
        self._wjson(ex_dir / "unregistered-status.json", dict(status=1))
        (ex_dir / "unregistered.log").write_text('SCENARIO_REFUSAL {"schema":1,"code":"unknown-suite"}\n')
        self.assertEqual(checks.explain(ex_dir, "unregistered")["classification"], "unknown")
        self.assertEqual(checks.explain(inv, "unregistered")["classification"], "unknown")

    def test_explain_preflight_compiler_blocked_and_earliest_admission(self):
        # Diagnostic compiler failure, withheld scorecard, held gates, input/inventory mismatches -> preflight/blocked.
        f = self.root / "pf-red"
        f.mkdir()
        err = "Diagnostics/Program.cs(14,9): error CS0103: The name 'missing' does not exist"
        (f / "check-001.log").write_text(f"Build started\n{err}\n")
        self.assertEqual(checks.first_error(f / "check-001.log"), err)
        p_sha = self._wjson(f / "plan.json", dict(profile="targeted", purpose="official", selected=["scorecard"], inventory={"scorecard": dict(provider="diagnostic")}))
        r_sha = self._wjson(f / "results.json", {"diagnostic-build": dict(status=1, evidence=str(f / "check-001.log"), log=workspace.sha(f / "check-001.log"))})
        self._wjson(f / "summary.json", dict(complete=False, blocker="Admission failed: diagnostic-build", missing=["scorecard"],
                                             passed=0, requested=2, failed=1, causes={}, plan=p_sha, results=r_sha,
                                             firstFailure="diagnostic-build", heldOfficial=["SCALE"], heldNative=["ROLE_HOST"]))
        pf = checks.explain(f, "diagnostic-build")
        self.assertEqual((pf["classification"], pf["phase"], pf["actual"]["compilerErrors"]), ("preflight-compiler-infra", "compile", [err]))
        self.assertEqual((checks.explain(f, "scorecard")["classification"], checks.explain(f, "SCALE")["phase"], checks.explain(f, "ROLE_HOST")["phase"]),
                         ("blocked", "held-official", "held-native"))
        # Changed dependency & Python inventory mismatch are preflight/admission failures; heuristic failures stay assertion-failure.
        self.assertEqual(checks.explain(self._fam_run("cdep", bundle=False, changed_dep=dict(kind="case-input"))[0], "TEST_SUITE.CaseA")["classification"], "preflight-compiler-infra")
        mm_dir, pk, _ = self._py_run("py-mm", status=1, with_done=False, declared=["a.T.t1"], planned=["a.T.t1", "a.T.t2"])
        self.assertEqual(checks.explain(mm_dir, pk)["classification"], "preflight-compiler-infra")
        self.assertEqual(checks.explain(self._fam_run("heur", bundle=False, msg="Heuristic route unreachable (physical impossibility)")[0], "TEST_SUITE.CaseA")["classification"], "assertion-failure")
        self.assertEqual(checks.explain(self._fam_run("wt", wall_timeout=True, bundle=False)[0], "TEST_SUITE.CaseA")["phase"], "timeout")
        sl, pk, _ = self._py_run("slot", status=1, with_unit=False, with_done=False,
                                 slot_exp=dict(resource="light", reason="exclusive request ahead", elapsed_s=600.003, wait_s=600.0))
        self.assertEqual((checks.explain(sl, pk)["classification"], checks.explain(sl, pk)["phase"]), ("blocked", "scheduler"))
        # O(1) earliest admission rejects stale selectors and missing compile.py before scenario.prepare().
        with patch.object(checks, "TOOLS", self.root / "no-tools"), patch.object(checks, "inventory", return_value={}), \
                patch.object(checks.scenario, "prepare") as prepare:
            for bad in ("Tools/test_missing.py", "SCENARIOS.CaseChild", "cap:"):
                with self.assertRaisesRegex(ValueError, "Missing requested provider"):
                    checks._dispatch(checks.options(["targeted", bad]))
            with self.assertRaisesRegex(ValueError, "diagnostic preflight provider"):
                checks._dispatch(checks.options(["targeted", "scorecard", "--purpose", "official"]))
            prepare.assert_not_called()

    def test_explain_adverse_truncated_corrupt_pass_strings_and_reuse(self):
        # Never trust bare PASS strings or unverified completion.
        for name, kw in (("ps-fail", dict(status=1, with_unit=False, with_done=False, extra="PASS ok\n")),
                         ("ps-0-nounit", dict(status=0, with_unit=False, with_done=False, extra="PASS ok\n")),
                         ("ps-0-nodone", dict(status=0, with_done=False))):
            d, pk, _ = self._py_run(name, **kw)
            self.assertEqual(checks.explain(d, pk)["classification"], "unknown")
        self.assertEqual(checks.explain(self._fam_run("fatal-pass", suite_pass=True, extra_a="FAILED hidden\n")[0], "TEST_SUITE.CaseA")["classification"], "unknown")
        # Duplicate FAMILY passed or manually forged pass_lines / missing typed evidence -> unknown/unverified.
        dup_fam = checks.explain(self._fam_run("dup-fam", suite_pass=True, extra_a="FAMILY TEST_SUITE.CaseA passed elapsed_us=10\n")[0], "TEST_SUITE.CaseA")
        self.assertEqual((dup_fam["classification"], dup_fam["phase"]), ("unknown", "unverified"))
        forged = self.root / "forged-pass-lines"
        flog = forged / "FORGED/output.log"
        flog.parent.mkdir(parents=True)
        flog.write_text("ok without assertion\n")
        frow = dict(key="FORGED", args=["suite", "FORGED"], inputs={}, status=0, pass_lines=1, recorded=[], native=False,
                    log=workspace.sha(flog), simulation=checkout.scenario.simulation(forged / "FORGED", False, []))
        f_sha = self._wjson(forged / "receipt.json", dict(
            schema=checkout.scenario.BATCH_SCHEMA, purpose="local", families={}, source="e" * 64,
            assembly="d" * 64, target="Checks.dll", requested=1, results=[frow], complete=True, failures=0, firstFailure=None))
        (forged / "receipt.sha256").write_text(f_sha + "\n")
        forged_rep = checks.explain(forged, "FORGED")
        self.assertEqual((forged_rep["classification"], forged_rep["phase"], forged_rep["invocation"]["evidenceValid"]), ("unknown", "unverified", False))
        # Missing typed assertion digest on a passing family case -> unknown/unverified.
        no_assert = self._fam_run("no-assert", suite_pass=True)[0]
        rec = json.loads((no_assert / "suites/receipt.json").read_bytes())
        rec["results"][0].pop("assertions")
        na_sha = self._wjson(no_assert / "suites/receipt.json", rec)
        (no_assert / "suites/receipt.sha256").write_text(na_sha + "\n")
        summary_doc = json.loads((no_assert / "summary.json").read_bytes())
        summary_doc["suiteReceipt"] = na_sha
        self._wjson(no_assert / "summary.json", summary_doc)
        na_rep = checks.explain(no_assert, "TEST_SUITE.CaseA")
        self.assertEqual((na_rep["classification"], na_rep["phase"]), ("unknown", "unverified"))
        # Historical reuse is incomplete, never pass; recorded origin is labeled unverified.
        reused, pk, _ = self._py_run("reused-py", status=0, origin=dict(path="/prior", sha256="f" * 64), decision="reused")
        rrep = checks.explain(reused, pk)
        self.assertEqual((rrep["classification"], rrep["phase"], rrep["prior"]["verified"]), ("incomplete", "reuse", False))
        self.assertEqual(checks.explain(self._fam_run("reused-fam", sibling_reused="9" * 64)[0], "TEST_SUITE.CaseB")["phase"], "reuse")
        # Truncated/corrupt/symlink/missing evidence fails closed.
        for d, ck in ((self._py_run("dup-k", dup_key=True)[0], pk), (self._py_run("tamp-log", tamper_log=True)[0], pk),
                      (self._py_run("no-sum", missing_summary=True)[0], pk),
                      (self._fam_run("bad-seal", suite_pass=True, tamper_seal=True)[0], "TEST_SUITE.CaseA")):
            self.assertEqual(checks.explain(d, ck)["classification"], "unknown")
        trunc = self.root / "trunc"
        trunc.mkdir()
        (trunc / "summary.json").write_text('{"complete": true')
        self.assertEqual(checks.explain(trunc, pk)["classification"], "unknown")
        self.assertEqual(checks.explain(self.root / "missing-dir", "X")["classification"], "missing")
        sel, pk, _ = self._py_run("sel-miss", status=0)
        self.assertEqual(checks.explain(sel, "UNSELECTED")["classification"], "missing")
        (sel / "check-001.log").unlink()
        self.assertEqual(checks.explain(sel, pk)["classification"], "missing")
