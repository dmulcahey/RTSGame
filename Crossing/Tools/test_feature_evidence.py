"""Controlled inputs for the shared verifier. No display or player is used."""
import unittest

import feature_evidence as evidence


BATCH = ("Crossing HDR target=none capability=unknown environment=unavailable requested=Auto active=unknown "
         "reason=batch scope=offscreen capture=none switch=unknown gamut=unknown format=unknown "
         "paperWhite=unknown minNits=unknown maxNits=unknown potential=unknown headroom=unknown "
         "refreshHz=unknown refreshSource=unknown generation=1\n")
WINDOW = ("Crossing HDR target=CG-42 capability=supported environment=available requested=Auto active=HDR "
          "reason=ready scope=window capture=none switch=runtime gamut=DisplayP3 format=RGBAHalf "
          "paperWhite=200 minNits=0 maxNits=1000 potential=4 headroom=2 "
          "refreshHz=119.88 refreshSource=window generation=2\n")
INCOMPATIBLE = ("Crossing HDR target=CG-9 capability=unsupported environment=unavailable requested=Auto "
                "active=unknown reason=incompatible scope=window capture=none switch=unknown gamut=unknown "
                "format=unknown paperWhite=unknown minNits=unknown maxNits=unknown potential=1 headroom=1 "
                "refreshHz=60 refreshSource=window generation=3\n")


class ServiceOutcomeEvidence(unittest.TestCase):
    def test_profile_restore_reports_the_completed_step_and_paid_cursor(self):
        case = "SCENARIOS.DuelChecks.MatchProfileChecks"
        facts = dict(Heading=3599, Ticket=1, Held=7, Total=8, BeforePending=False,
                     AfterTick=2, Paused=True, Physical="physical", Profile="profile")
        observations = [
            ("ProfileGangway", dict(Ramp=14332, Walked=16, Speed=480, Live=187, Restored=187, Work=0)),
            ("profile-ai-branch", dict(StartTick=0, EndTick=90, InputCount=29,
                                       FinalFingerprint="branch", Physical="physical")),
            ("rotated-founding-paid-queue-pending-step", facts),
        ]
        timing = dict(CaseId=case, Passed=True, Complete=True, Spans=[
            dict(Name=name) for name in ("profile-gangway-board", "profile-gangway-live",
                                         "profile-gangway-restored", "profile-ai-branch")])
        evidence.verify_control_members(case, observations, timing)
        facts["AfterTick"] = 1
        with self.assertRaisesRegex(ValueError, "AfterTick"):
            evidence.verify_control_members(case, observations, timing)
        facts.update(AfterTick=2, Total=7)
        with self.assertRaisesRegex(ValueError, "pending step cursor"):
            evidence.verify_control_members(case, observations, timing)

    @staticmethod
    def civic():
        rows = []
        for seat in (0, 1):
            rows += [
                (f"CivicBuilders/seat-{seat}/household", dict(Independent=False, Hall=7, Clinic=6, Crews=3)),
                (f"CivicBuilders/seat-{seat}/independent", dict(Independent=True, Hall=9, Clinic=8, Crews=3)),
                (f"CivicPriority/seat-{seat}", dict(LostDebt=1, RebuiltDebt=1, FinalDebt=0, Online=True)),
                (f"CivicPower/seat-{seat}/1", dict(Doctrine=1, BeforeCharge=0, ClinicPower=2, ReplacementCharge=0)),
                (f"CivicPower/seat-{seat}/2", dict(Doctrine=2, BeforeCharge=16, ClinicPower=2, ReplacementCharge=0)),
                (f"CivicSharing/seat-{seat}", dict(Partner=0, Online=True, Mode="None")),
                (f"CivicReserve/seat-{seat}/Clinic", dict(InitialStock=100, HeldStock=100, Paid=20,
                                                        FinalStock=80, Held="Budget", Final="Ready")),
                (f"CivicReserve/seat-{seat}/Ward", dict(InitialStock=100, HeldStock=100, Paid=20,
                                                       FinalStock=60, Held="Budget", Final="Ready")),
                (f"CivicWard/seat-{seat}", dict(Left=4, Right=4, Deployed=False, Fitted=True)),
                (f"CivicCradle/seat-{seat}", dict(Evacuated=1, Residents=0, Guest=11, Lineage=11, Rescued=4)),
                (f"CivicBailiff/seat-{seat}", dict(Source=12, Captured=13, Seat=seat, Health=12, Members=1,
                                                  Before=100, After=70, Fee=30)),
                (f"CivicHallExit/seat-{seat}", dict(Id=14, State="Move", Blocks=False)),
            ]
        return rows

    @staticmethod
    def far_shore():
        rows = [
            (f"SweepAim/fog-{label}", dict(Fog=fog, Focus=11, Armed=12, First=13, Scout=14,
                                           Selections=[11, 0, 12, 13, 0, target, 13], Visits=4, Full=20))
            for label, fog, target in (("off", False, 14), ("on", True, 13))
        ]
        for seat in (0, 1):
            rows += [
                (f"FixedMapReserve/seat-{seat}", dict(Admitted=False, FixedEligible=False,
                                                     LiveEligible=True, FreePlacement=False)),
                (f"ColdWorks/seat-{seat}", dict(Online=True, Committed=True, Delivered=0, Cargo=0,
                                              VeteranTicks=6, NoviceTicks=12, PeerX=0, PeerY=0)),
                (f"HeatAndDuty/seat-{seat}", dict(LightDoctrine=1, LightDuty=30, HeavyDuty=36,
                                                BaseDuty=30, Cooling=1, Deployed=False)),
                (f"ComputeLimited/seat-{seat}", dict(ComputeDemand=4, TrainCompute=2, Running=0, Released=1)),
                (f"WorkshopAid/seat-{seat}", dict(Health=40, Maximum=40, Paid=6, Quoted=6, Repaired=5)),
            ]
            for kind, arms in (("Worker", (("exposed", 50, False), ("deployed", 40, True), ("moving", 50, False))),
                               ("Patrol", (("planted", 16, True), ("exposed", 20, False), ("stacked", 16, True))),
                               ("Heavy", (("planted", 8, True), ("exposed", 12, False), ("stacked", 8, True)))):
                rows.extend((f"Incoming/seat-{seat}/{kind}/{posture}",
                             dict(Source=19, Firer=19, Covered=covered, Damage=damage, CoverGuard=20))
                            for posture, damage, covered in arms)
            rows.append((f"SweepPass/seat-{seat}", dict(First=21, Second=22, ExpectedFirst=21, ExpectedSecond=22,
                                                      EnemyTarget=0, EnemyPartner=0, Heat=6, Mode="None")))
        return rows

    def test_service_tickets_bind_current_typed_outcomes_and_reject_substitution(self):
        import scenario

        for selector, rows, count in ((evidence.CIVIC_SERVICES, self.civic(), 24),
                                      (evidence.FAR_SHORE_SERVICES, self.far_shore(), 10)):
            with self.subTest(selector=selector):
                metric = {"CaseId": selector, "Passed": True}
                metrics = {selector.casefold(): metric}
                boundaries = [(selector, True, 1)]
                facts = {(selector, name): row for name, row in rows}
                claims = {}
                outcome = scenario.assertion_results(metrics, facts, ["original prose"], boundaries, claims)
                self.assertEqual(outcome, scenario.assertion_results(metrics, facts, ["rewritten prose"], boundaries))
                children = claims[selector].get("children", ())
                self.assertEqual(len(children), len(rows) - count)
                self.assertTrue(set(children).isdisjoint(name for _, name in evidence.SERVICE_SPANS[selector]))
                for altered in (rows[1:], rows + rows[:1], [(rows[1][0], rows[0][1]), *rows[1:]]):
                    with self.assertRaisesRegex(ValueError, "Missing, repeated or substituted"):
                        evidence.verify_observations(selector, altered, metric)
                with self.assertRaisesRegex(ValueError, "Missing or changed executable result"):
                    evidence.verify_observations(selector, rows, {"CaseId": selector + ".other", "Passed": True})
                failed = {selector.casefold(): {**metric, "Passed": False}}
                self.assertEqual(scenario.assertion_results(failed, facts, ["PASS"], [(selector, False, 1)]), [])

    def test_service_tickets_reject_wrong_credit_privacy_and_cover_relations(self):
        for selector, rows, name, key, value, cause in (
            (evidence.CIVIC_SERVICES, self.civic(), "CivicReserve/seat-1/Ward", "FinalStock", 80, "reserve payment"),
            (evidence.CIVIC_SERVICES, self.civic(), "CivicCradle/seat-1", "Lineage", 12, "evacuated guest"),
            (evidence.FAR_SHORE_SERVICES, self.far_shore(), "FixedMapReserve/seat-0", "Admitted", True, "Admitted observation"),
            (evidence.FAR_SHORE_SERVICES, self.far_shore(), "FixedMapReserve/seat-1", "FixedEligible", True, "FixedEligible observation"),
            (evidence.FAR_SHORE_SERVICES, self.far_shore(), "ColdWorks/seat-1", "PeerX", 1, "PeerX observation"),
            (evidence.FAR_SHORE_SERVICES, self.far_shore(), "Incoming/seat-0/Worker/moving", "Damage", 40, "worker cover"),
            (evidence.FAR_SHORE_SERVICES, self.far_shore(), "SweepAim/fog-on", "Selections",
             [11, 0, 12, 13, 0, 14, 13], "sweep aim"),
        ):
            with self.subTest(name=name), self.assertRaisesRegex(ValueError, cause):
                altered = [(predicate, {**row, key: value} if predicate == name else row) for predicate, row in rows]
                evidence.verify_observations(selector, altered, {"CaseId": selector, "Passed": True})


class SupplyOutcomeEvidence(unittest.TestCase):
    def test_contested_supply_requires_both_submission_orders_and_late_controls(self):
        selector = "RIDGE_SCENARIOS.DuelChecks.ContestedSupply"
        control = dict(Raw=1, OtherRaw=0, Remaining=0, FirstCredit=0, SecondCredit=0, Replay=True)
        rows = [(f"ContestedSupply/first-{first}-delay-{delay}", dict(control, Winner=first if delay else 2))
                for delay in (0, 1) for first in (1, 2)]
        metric = {"CaseId": selector, "Passed": True}
        self.assertEqual(evidence.verify_observations(selector, rows, metric), {"observations": 4})
        for index, key, value, cause in ((0, "Winner", 1, "simultaneous"),
                                          (2, "Winner", 2, "Late worker"),
                                          (3, "SecondCredit", 1, "SecondCredit"),
                                          (3, "Replay", False, "Replay")):
            changed = rows.copy()
            name, facts = changed[index]
            changed[index] = name, {**facts, key: value}
            with self.subTest(index=index, key=key), self.assertRaisesRegex(ValueError, cause):
                evidence.verify_observations(selector, changed, metric)
        with self.assertRaisesRegex(ValueError, "Missing, repeated or substituted"):
            evidence.verify_observations(selector, rows[::-1], metric)

    def test_resource_twins_keep_required_private_and_visible_controls_coupled(self):
        import scenario

        selector = "RIDGE_SCENARIOS.DuelChecks.ResourceKnowledgeChecks"
        first = "ResourceKnowledgeChecks/hidden-rival-twins"
        second = "ResourceKnowledgeChecks/hidden-depletion-twins"
        facts = {(selector, first): dict(First=10, Second=21, ProposalsSame=True, OpeningSame=True,
                                        RevealedDifference=True),
                 (selector, second): dict(HiddenSame=True, QueuedSame=True, Full=1, Empty=0, Before=7, After=19)}
        timing = {selector.casefold(): {"CaseId": selector, "Passed": True}}
        boundaries = [(selector, True, 1)]
        claims = {}
        original = scenario.assertion_results(timing, facts, ["first prose"], boundaries, claims)
        self.assertEqual(original, scenario.assertion_results(timing, facts, ["changed prose"], boundaries))
        self.assertEqual(claims[selector], {"children": [first, second]})
        for key, value, cause in (("HiddenSame", False, "HiddenSame"),
                                  ("Empty", 1, "Empty"), ("After", 7, "stale resurvey")):
            invalid = {**facts, (selector, second): dict(facts[(selector, second)], **{key: value})}
            with self.subTest(key=key), self.assertRaisesRegex(ValueError, cause):
                scenario.assertion_results(timing, invalid, ["PASS"], boundaries)


class ReachCommandEvidence(unittest.TestCase):
    def test_opening_requires_each_pair_and_the_detached_control(self):
        selector = "REACH.DuelChecks.CommandOpeningFirstCustodians"
        result = {"CaseId": selector, "Passed": True}
        outcomes = []
        for name, style, funds, phase, action, option, value in (
            ("detached-control", 2, 500, "None", [], "worksEnabled", 0),
            ("style0-220-local", 0, 220, "Seating", ["Found"], None, 0),
            ("style1-220-local", 1, 220, "Seating", ["Found"], None, 0),
            ("style2-220-local", 2, 220, "Seating", ["Found"], None, 0),
            ("style1-500-local", 1, 500, "Seating", ["Found"], None, 0),
            ("style2-500-paid-work", 2, 500, "Seating", ["SiteWorks"], None, 0),
            ("style2-500-disabled", 2, 500, "None", [], "worksEnabled", 0),
            ("style2-500-unaffordable-paid-work", 2, 500, "Seating", ["Found"], "worksBuildPrice", 600),
        ):
            paid = action == ["SiteWorks"]
            outcomes.append(("CommandOpening/seat-0/Custodians/"+name, dict(
                Seat=0, Faction="Custodians", Style=style, Funds=funds, Option=option, Value=value,
                Closed=False, Draws=[0, 3] if name == "detached-control" else [4, 5], Homes=[1, 1],
                Rivals=[2, 3], SameInput=True, SameOrders=True, Phases=[phase, phase],
                Builders=[17, 17] if paid else [0, 0], Quotes=[260, 260] if paid else [0, 0],
                BuildPrice=600 if option == "worksBuildPrice" else 260, WorksStock=10,
                FinalPhases=[phase, phase], Founding=[action, action])))
        self.assertEqual(evidence.verify_observations(selector, outcomes, result),
                         {"children": [name for name, _ in outcomes[1:]]})
        name, paid = outcomes[5]
        for changed in (outcomes[1:], outcomes[:-1], [outcomes[0], *outcomes],
                        [*outcomes[:4], outcomes[5], outcomes[4], *outcomes[6:]],
                        [*outcomes[:5], (name, dict(paid, Quotes=[260, 0])), *outcomes[6:]],
                        [*outcomes[:5], (name, dict(paid, Draws=[4, 7])), *outcomes[6:]]):
            with self.assertRaises(ValueError):
                evidence.verify_observations(selector, changed, result)
        with self.assertRaisesRegex(ValueError, "executable result"):
            evidence.verify_observations(selector, outcomes, {**result, "Passed": False})

    def test_service_requires_both_courier_trips_and_cannot_credit_early(self):
        selector = "REACH.DuelChecks.CommandService"
        result = {"CaseId": selector, "Passed": True}
        outcomes = []
        for seat in (0, 1):
            for faction in ("FarShore", "Custodians"):
                outcomes.append((f"CommandService/seat-{seat}/{faction}", dict(
                    Seat=seat, Faction=faction, DefaultPhase="Seating", DefaultIndependent=False, DefaultQuote=0,
                    HiddenPhase="None", DisabledPhase="Disabled", Shots=1, DangerStock=70, DangerBuilder=0,
                    DangerQuote=0, Jobs=2 if faction == "FarShore" else 1, PaidJobs=1, PaidHull="Worker",
                    PaidAlloy=30, PaidRare=0, ActiveStock=5, Builder=17, Worker=17, ReleaseStock=70,
                    ReleaseBuilder=0, RecoveryOnline=True, RecoveryStock=5, RecoveryHealth=50, RecoveryBuilder=0,
                    OriginalRack=10, RecoveryRack=10)))
            outcomes.append((f"CommandService/seat-{seat}/commissioned-courier-8-and-2", dict(
                Seat=seat, Worker=19, InitialRack=10, Stock=10, Delivered=10, Tick=429+seat, Rack=0, Builder=0,
                Trips=[dict(Cargo=8, Stock=0, Delivered=0, Builder=19, Rack=2, AfterStock=8, AfterDelivered=8),
                       dict(Cargo=2, Stock=8, Delivered=8, Builder=19, Rack=0, AfterStock=10, AfterDelivered=10)])))
        spans = [dict(Name=name, LiveTicks=ticks, LiveUs=120, HeldSteps=0, ActorRows=30*ticks,
                      AcceptedOrders=3, RejectedOrders=0)
                 for (name, _), ticks in zip(outcomes, (61, 61, 429, 61, 61, 430), strict=True)]
        result.update(Complete=True, SpanCount=6, LiveTicks=1103, Spans=spans)
        self.assertEqual(evidence.verify_observations(selector, outcomes, result),
                         {"children": [name for name, _ in outcomes]})
        for wrong in (spans[:-1], [*spans[:-1], spans[2]],
                      [dict(spans[0], AcceptedOrders=0), *spans[1:]],
                      [*spans[:2], dict(spans[2], LiveTicks=430), *spans[3:-1], dict(spans[-1], LiveTicks=429)]):
            with self.assertRaises(ValueError):
                evidence.verify_observations(selector, outcomes, dict(result, Spans=wrong))
        name, courier = outcomes[-1]
        first, last = courier["Trips"]
        for trips in ([first], [first, first], [last, first], [dict(first, Delivered=8), last]):
            with self.assertRaises(ValueError):
                evidence.verify_observations(selector, [*outcomes[:-1], (name, dict(courier, Trips=trips))], result)


class ControlMembershipEvidence(unittest.TestCase):
    def test_original_delivery_calls_require_each_role_and_both_timed_seats(self):
        selector = "RIDGE_SCENARIOS.NetworkChecks.DeadPosition"
        facts = [("NoAction/remaining", dict(Exhausted=False, Winner=255, Tick=1)),
                 ("NoAction/exhausted", dict(Exhausted=True, Winner=255, Tick=1))]
        for seat in (0, 1):
            facts.append((f"PaidWorkerDelivery/seat-{seat}", dict(Seat=seat, Winner=1-seat, Tick=120,
                          Worker=seat+20, Node=0, Stock=8, Delivered=8, Cargo=0)))
            for role in ("Worker", "Lead", "Heavy", "Patrol"):
                facts.append((f"Survivor/seat-{seat}/{role}", dict(Seat=seat, Role=role, Winner=-1, Tick=1)))
        facts.append(("CooldownGun", dict(Winner=-1, Tick=6, Events=1)))
        first, second = "PaidWorkerDelivery/seat-0", "PaidWorkerDelivery/seat-1"
        spans = [dict(Name=first), dict(Name=second)]
        timing = dict(CaseId=selector, Passed=True, Complete=True, Spans=spans)

        def read(rows, **changes):
            return evidence.verify_observations(selector, rows, {**timing, **changes})

        self.assertEqual(read(facts), {"children": [name for name, _ in facts if name not in (first, second)]})
        altered = [*facts]
        altered[2] = (first, dict(facts[2][1], Seat=1))
        for bad in (facts[:-1], facts * 2, list(reversed(facts)), altered):
            with self.assertRaises(ValueError):
                read(bad)
        for change in (dict(CaseId="NETWORK.Transport"), dict(Passed=False), dict(Spans=spans[:1]),
                       dict(Spans=spans[::-1]), dict(Spans=spans*2)):
            with self.assertRaises(ValueError):
                read(facts, **change)


class FeatureEvidence(unittest.TestCase):
    def test_estuary_children_require_the_original_predicate_and_its_live_facts(self):
        selector = "ESTUARY.DuelChecks.PortDenial"
        result = dict(CaseId=selector, Passed=True)
        west = dict(Seat=0, SurveyStamp=154, MapSpan=0, Delayed=False, LostDock=12, Receiver=13,
                    HitTick=600, PaidTick=624, Delivered=40, Credits=1)
        east = dict(west, Seat=1, SurveyStamp=229, MapSpan=40000, Delayed=True, PaidTick=800)
        rows = [("port-denial/seat-0-early", west), ("port-denial/seat-1-delayed", east)]
        self.assertTrue(evidence.observed_case(selector))
        self.assertEqual(evidence.verify_observations(selector, rows, result),
                         {"children": ["port-denial/seat-0-early", "port-denial/seat-1-delayed"]})
        for altered in (rows[:-1], rows[::-1], [rows[0], rows[0]],
                        [rows[0], (rows[1][0], west)],
                        [rows[0], (rows[1][0], dict(east, Credits=2))]):
            with self.subTest(altered=altered), self.assertRaises(ValueError):
                evidence.verify_observations(selector, altered, result)
        with self.assertRaisesRegex(ValueError, "executable result"):
            evidence.verify_observations(selector, rows, dict(result, CaseId="ESTUARY.DuelChecks.BeachConvoy"))

    def test_docks_require_eight_observations_and_six_advancing_worlds(self):
        selector = "ESTUARY.DuelChecks.DockOrders"
        rows, spans = [], []
        for side in ("Custodians", "FarShore"):
            name = "dock/occupied-" + ("custodians" if side == "Custodians" else "far-shore")
            rows.append((name, dict(SurveyStamp=91, MapSpan=0, Seat=0, Faction=side, Tick=181,
                                    Dock=20, Ship=7, ClearedMouth=True)))
            spans.append(dict(Name=name, LiveTicks=180, LiveUs=500, HeldSteps=0, ActorRows=710,
                              AcceptedOrders=8, RejectedOrders=1))
        for width, size in (("wide", 0), ("compact", 40000)):
            for seat in (0, 1):
                survey = dict(SurveyStamp=92, MapSpan=size, Seat=seat)
                if (width == "compact") == (seat == 0):
                    rows.append((f"dock/parallel-production/{width[0].upper()}-seat-{seat}",
                                 dict(survey, Tick=1, FirstDock=2, SecondDock=8, Paid=190, Orders=2)))
                name = f"dock/{width}-seat-{seat}"
                rows.append((name, dict(survey, Tick=201, Dock=5, Winner=1-seat, Stock=870,
                                        Ferries=1, DockHealth=40)))
                spans.append(dict(Name=name, LiveTicks=200, LiveUs=500, HeldSteps=0, ActorRows=620,
                                  AcceptedOrders=15, RejectedOrders=8))
        result = dict(CaseId=selector, Passed=True, Complete=True, SpanCount=6, LiveTicks=1160, Spans=spans)
        self.assertEqual(evidence.verify_observations(selector, rows, result)["children"],
                         [name for name, _ in rows])
        for wrong in (rows[:3] + rows[4:], rows[:3] + [(rows[3][0], dict(rows[3][1], Tick=2))] + rows[4:]):
            with self.assertRaises(ValueError):
                evidence.verify_observations(selector, wrong, result)
        for bad in ([dict(spans[0], Name=rows[3][0]), *spans[1:]], spans[:-1], spans[::-1],
                    [dict(spans[0], LiveTicks=179), dict(spans[1], LiveTicks=181), *spans[2:]]):
            with self.assertRaises(ValueError):
                evidence.verify_observations(selector, rows, dict(result, Spans=bad))

    def test_independent_worlds_require_their_own_ticks_and_orders(self):
        for convoy in (False, True):
            rows, spans = [], []
            selector = evidence.BEACH_CONVOY if convoy else evidence.FREIGHT_TICKET
            for i in range(4):
                ticks = 101 + i
                if convoy:
                    name = f"beach-convoy/{'WC'[i // 2]}-seat-{i % 2}"
                    facts = dict(Seat=i % 2, SurveyStamp=734 + i, MapSpan=40000 if i >= 2 else 0,
                                 Ferry=1, Worker=2, Guard=3, LoadedTick=10, ReleaseTick=12,
                                 LandedTick=17, PaidTick=71 + i, Delivered=7, Evacuated=2)
                else:
                    payload = "Radiator" if i >= 2 else "Workshop"
                    name = f"FreightProfiles/{payload}/{'return' if i % 2 else 'advance'}"
                    facts = dict(Payload=payload, Returning=bool(i % 2), Lot=3, Maximum=750, Health=375,
                                 Started=90, Tick=90 + ticks)
                rows.append((name, facts))
                spans.append(dict(Name=name, LiveTicks=ticks, HeldSteps=0, ActorRows=2000, LiveUs=117,
                                  AcceptedOrders=16 if convoy else (8 if i % 2 else 5), RejectedOrders=3))

            def verify(parts):
                return evidence.verify_observations(selector, rows, dict(
                    CaseId=selector, Passed=True, Complete=True, SpanCount=len(parts),
                    Spans=parts, LiveTicks=sum(part["LiveTicks"] for part in parts)))
            self.assertEqual(verify(spans)["children"], [name for name, _ in rows])
            transferred = [dict(spans[0], LiveTicks=102), dict(spans[1], LiveTicks=101), *spans[2:]]
            for bad in (transferred, spans[:-1], spans[::-1], [dict(spans[0], RejectedOrders=2), *spans[1:]]):
                with self.assertRaises(ValueError):
                    verify(bad)

    def test_projectile_archive_accounts_only_for_four_fresh_openings(self):
        selector = "COMBAT_ARCHIVE.ProjectileArchive"
        names = ("projectile-wide-initial", "projectile-wide-maximum", "projectile-wide-fence",
                 "projectile-compact-maximum")
        rows = [(name, dict(Compact=i == 3, Speed=speed, Started=0, Ended=1))
                for i, (name, speed) in enumerate(zip(names, (10, 20, 10, 20), strict=True))]
        spans = [dict(Name=name, LiveTicks=1, HeldSteps=0, ActorRows=20, LiveUs=17,
                      AcceptedOrders=2, RejectedOrders=0) for name in names]
        def verify(facts, measured):
            result = dict(CaseId=selector, Passed=True, Complete=True, LiveTicks=4, SpanCount=4, Spans=measured)
            return evidence.verify_observations(selector, facts, result)

        self.assertTrue(evidence.observed_case(selector))
        self.assertEqual(verify(rows, spans), {"observations": 4})
        for malformed in (rows[:-1], rows[::-1], [*rows[:-1], rows[0]],
                          [*rows[:-1], (names[-1], dict(rows[-1][1], Speed=10))],
                          [*rows[:-1], (names[-1], dict(rows[-1][1], Compact=False))]):
            with self.assertRaises(ValueError):
                verify(malformed, spans)
        for invalid in (spans[:-1], spans[::-1], [*spans[:-1], spans[0]],
                        [dict(spans[0], LiveTicks=2), *spans[1:]], [dict(spans[0], AcceptedOrders=1), *spans[1:]]):
            with self.assertRaises(ValueError):
                verify(rows, invalid)

    def test_classify_observations_without_confusing_configuration_and_verification(self):
        for log, expected in ((BATCH, "environment unavailable"), (WINDOW, "inconclusive"),
                              (INCOMPATIBLE, "confirmed unsupported")):
            row = evidence.display_event(log.strip())
            verdict = evidence.classify(row)
            self.assertEqual(verdict["classification"], expected)
            self.assertFalse(verdict["promotable"])
        with self.assertRaises(ValueError):
            evidence.classify(dict(evidence.display_event(BATCH.strip()), capability="unsupported"))
        active = evidence.display_event(WINDOW.strip())
        self.assertIn("No execution", evidence.classify(active, executions=0)["reason"])
        self.assertEqual(evidence.classify(active, executions=100)["classification"], "inconclusive")
        with self.assertRaises(ValueError):
            evidence.classify(active, executions=True)


    def test_batch_display_incident_and_offscreen_readback_never_establish_hardware_or_delivery(self):
        # Minimal tools17/dev batch regression. Neither probe describes a physical panel.
        legacy = ("DISPLAY Windowed 640x480 outputAvailable=false\n"
                  "CAPTURE SDR outputAvailable=false\nValley HDR 1024 RGBAHalf 11 mips, Linear\n")
        with self.assertRaisesRegex(evidence.InvalidExperiment, "Missing HDR probe") as failure:
            evidence.display(legacy, scope="offscreen")
        self.assertEqual(failure.exception.classification, "environment unavailable")
        missing = evidence.record(dict(target="Core/network", capability="unknown",
            environment="unavailable", requested="unknown", active="unknown", reason="no Core signal"))
        self.assertEqual(evidence.classify(dict(missing, status="uninstrumented"))["classification"], "uninstrumented")
        observed = evidence.display(legacy + BATCH, scope="offscreen")
        self.assertEqual((observed["capability"], observed["environment"], observed["result"]),
                         ("unknown", "unavailable", "untested"))
        for invalid in (BATCH.replace("capability=unknown", "capability=unsupported"),
                        BATCH.replace("active=unknown", "active=HDR"),
                        BATCH.replace("batch", "batch verified=true"),
                        WINDOW.replace("ready", "ready result=verified"),
                        BATCH.replace("batch", "batch capability=unknown"),
                        BATCH.replace("potential=unknown", "potential=1")):
            with self.subTest(invalid=invalid), self.assertRaises(ValueError):
                evidence.display_event(invalid)

    def test_hardware_requires_potential_for_this_target(self):
        disabled = WINDOW.replace("Auto", "Off").replace("=HDR", "=SDR").replace("ready", "disabled")
        disabled = disabled.replace("headroom=2", "headroom=1")
        event = evidence.display(disabled, scope="window")
        self.assertEqual((event["requested"], event["active"], event["capability"]), ("Off", "SDR", "supported"))
        observed = evidence.display(WINDOW, scope="window")
        self.assertEqual(observed.pop("result"), "untested")
        for method in ("enabled-flag", "offscreen-texture"):
            with self.assertRaisesRegex(ValueError, "cannot verify presentation"):
                evidence.record(observed, compatible=True, witness=(method, "HDR"))
        for invalid in (disabled.replace("supported", "unsupported"),
                        INCOMPATIBLE.replace("CG-9", "none"),
                        INCOMPATIBLE.replace("scope=window", "scope=offscreen"),
                        INCOMPATIBLE.replace("potential=1", "potential=unknown").replace("none", "SDR"),
                        INCOMPATIBLE.replace("potential=1", "potential=NaN"),
                        INCOMPATIBLE.replace("potential=1", "potential=1.5")):
            with self.subTest(invalid=invalid), self.assertRaises(ValueError):
                evidence.display_event(invalid)

    def test_switch_failure_and_recovery_keep_intent_but_cannot_form_one_comparison(self):
        failure = WINDOW.replace("ready", "switch-failed").replace("=HDR", "=SDR")
        sequence = (WINDOW, INCOMPATIBLE, failure, WINDOW)
        records = [evidence.display_event(entry) for entry in sequence]
        self.assertEqual([row["target"] for row in records], ["CG-42", "CG-9", "CG-42", "CG-42"])
        self.assertEqual([row["capability"] for row in records], ["supported", "unsupported", "supported", "supported"])
        self.assertEqual({row["requested"] for row in records}, {"Auto"})
        self.assertEqual(records[2]["reason"], "switch-failed")
        self.assertEqual(records[0], records[-1])
        with self.assertRaisesRegex(ValueError, "Changed"):
            evidence.display("".join(sequence), scope="window")

    def test_measurement_boundary_excludes_startup_but_keeps_all_subsequent_generations(self):
        probing = BATCH.replace("batch", "probing").replace("offscreen", "window")
        start = probing + WINDOW + "Crossing HDR locked\n"
        observed = evidence.display(start, scope="window", measured=True)
        self.assertEqual(observed["refreshHz"], "119.88")
        original = dict(hdrPresentation=observed)
        other = dict(hdrPresentation=dict(observed, generation="5"))
        self.assertEqual(evidence.fixed(original), evidence.fixed(other))
        other["hdrPresentation"]["refreshHz"] = "60"
        self.assertNotEqual(evidence.fixed(original), evidence.fixed(other))
        for reason in ("pending", "probe-failed", "missing-probe", "switch-failed", "switch-timeout"):
            with self.subTest(reason=reason), self.assertRaisesRegex(ValueError, "unsettled"):
                evidence.display(start.replace("ready", reason), scope="window", measured=True)
        for invalid in (WINDOW, probing + "Crossing HDR locked\n", start + INCOMPATIBLE + WINDOW,
                        start + "Crossing HDR locked\n", start.replace("capture=none", "capture=SDR"),
                        start + WINDOW.replace("generation=2", "generation=3"),
                        start + WINDOW.replace("119.88", "60")):
            with self.subTest(invalid=invalid), self.assertRaises(ValueError):
                evidence.display(invalid, scope="window", measured=True)

    def test_non_display_diagnosis_needs_an_independent_probe(self):
        runtime = dict(target="Metal", capability="unknown", environment="available",
                       requested="native", active="SingleThreaded", reason="SystemInfo")
        self.assertEqual(evidence.record(runtime)["result"], "untested")
        with self.assertRaisesRegex(ValueError, "Unsubstantiated"):
            evidence.record(dict(runtime, capability="unsupported"))
        with self.assertRaisesRegex(ValueError, "Unverified"):
            evidence.record(runtime, witness=("GfxDevice", "NativeGraphicsJobs"))
        with self.assertRaisesRegex(ValueError, "Invalid feature"):
            evidence.record(dict(runtime, result="verified"))


RECOVERY = dict(Tick=1500, KnownDown=True, Caught=10, Rerouted=25, Complete=True,
                Holding=0, BeaconInside=12, Rescued=36, Digest=2**63 + 1,
                ReplayTick=1500, ReplayDigest=2**63 + 1)


def drill_recording(case, serial, *, generation=1, tick=300, digest=None, orders=2, refused=0, staged=0,
                    North="Safe", Speed=4600, Spacing=2100):
    """One synthetic verified history, shaped like DrillCase.Observe."""
    digest = 0x1000 + serial if digest is None else digest
    marks = orders + refused + staged + 4
    return dict(Case=case, Fingerprint=f"{serial:064X}", Operations=marks, North=North, Speed=Speed,
                Spacing=Spacing, Marks=marks, Orders=orders, Refused=refused, Staged=staged,
                Generation=generation, Tick=tick, Digest=digest,
                ReplayGeneration=generation, ReplayTick=tick, ReplayDigest=digest)


def drill_managed_observations(recovery=RECOVERY):
    """Synthetic DRILL.Managed stream: each child's histories in order, then the recovery.
    Histories and distinguishing settings come from the reader's one identity mapping."""
    rows = []
    for serial, (title, histories, settings) in enumerate(evidence.DRILL_MANAGED_CHILDREN.values(), 1):
        if title == "Warning":
            # Never steps, restarts once and keeps natural tick zero.
            shape = dict(generation=2, tick=0, orders=11)
        elif title == "PausedOrders":
            shape = dict(refused=1, orders=6)
        elif title.startswith("Split banks"):
            shape = dict(staged=24)
        elif title == "Rescue":
            shape = dict(tick=recovery["Tick"], digest=recovery["Digest"], orders=1)
        else:
            shape = {}
        # HiddenUntilContact keeps two separately replayed games.
        recordings = [drill_recording(title, serial + 100 * game, **dict(shape, **settings))
                      for game in range(histories)]
        rows.append((evidence.drill_child_name(title), dict(Recordings=recordings)))
    return rows + [("drill-recovery", recovery)]


def drill_link_observations(passage, serial=None, *, pause_tick=2):
    """Synthetic DRILL.CheckLink.<passage> stream including its replayed stored history."""
    serial = {"Unknown": 501, "Safe": 502, "Closed": 503}[passage] if serial is None else serial
    title = f"CheckLink {passage}"
    return [
        ("drill-link-pause", dict(Ready=True, Paused=True, Tick=pause_tick, LastVerifiedTick=pause_tick,
                                  Accepted=1, Acknowledgments=1, OfflineDigest=45, ReplicaDigest=45)),
        ("drill-link-refusals", dict(Rejected=4, Accepted=1, Acknowledgments=1)),
        ("drill-link-hidden", dict(KnownDown=False, WarningCount=0)),
        ("drill-link-contact", dict(Passage=passage, KnownDown=True, Holding=0 if passage == "Safe" else 12)),
        ("drill-link-supersession", dict(BeaconInside=12, UnitX=-39000)),
        ("drill-link-replay", dict(Generation=2, Accepted=490, Verified=491, Rejected=4, Outstanding=0,
                                   Acknowledgments=490, ReplayTick=0, OfflineTick=0,
                                   ReplayDigest=46, OfflineDigest=46)),
        ("drill-link-exit", dict(Exited=True, Ready=False)),
        (evidence.drill_child_name(title), dict(Recordings=[
            drill_recording(title, serial, generation=2, tick=0, digest=46, orders=490, refused=4,
                            staged=0, North=passage)])),
    ]


class SitingEvidence(unittest.TestCase):
    @staticmethod
    def controls():
        yield "PaidDeploymentLots", [
            (f"FreeSites/PaidDeploymentLots/{width}/{seed}",
             dict(Seed=seed, Compact=width == "compact", Ids=[21, 22], Pads=[-1, -1],
                  WorkLeft=[0, 0], Paid=[125, 125], Quote=125))
            for width, seed in (("wide", 0), ("wide", 68231), ("wide", 905595137),
                                ("compact", 0), ("compact", 615), ("compact", 119))
        ], "Paid", [125, 0]
        yield "AutonomousSites", [
            (f"FreeSites/AutonomousSites/{width}",
             dict(Seed=seed, Compact=width == "compact", Dispatch=[10, 12],
                  Completion=[80, 83], Delivery=[90, 95], Tick=96))
            for width, seed in (("compact", 615), ("wide", 68231))
        ], "Delivery", [90, 2701]
        yield "FreeSupply", [
            (f"FreeSupply/{seat}", dict(Seat=seat, Primary=21, Backup=22, LocalLoaded=4.5, LocalEmpty=5,
                                       ControlLoaded=10, ControlEmpty=11, RedirectedLoaded=14,
                                       Delivered=20, ForeignDelivered=0))
            for seat in (0, 1)
        ], "ForeignDelivered", 1
        yield "FreeCampus", [
            (f"FreeCampus/{seat}", dict(Seat=seat, Disabled="Disabled", Recovered=True, Rack=30,
                                       RecoveredRack=30, Held="Moving", Arrived=True, Plant="Isolated",
                                       PlantHeld=True, PlantDebit=260, PlantQuote=260))
            for seat in (0, 1)
        ], "PlantDebit", 0
        rows = []
        for seat, quote, rival_quote in ((0, 120, 150), (1, 150, 120)):
            for mode, multiple in (("single", False), ("multiple", True)):
                rows.append((f"FreeBankChecks/FieldAndExtras/seat-{seat}/{mode}", dict(
                    Seat=seat, Quote=quote, Debit=quote * (1 + multiple), FirstOpen=True, ExtraOpen=multiple,
                    Crossed=multiple, Collapsed=multiple, RepairDebit=quote if multiple else None)))
            rows.append((f"FreeBankChecks/CompetingLandings/{seat}", dict(
                Seat=seat, Refusal="NoLane", HeldBuilder=0, HeldDebit=0, RetryDebit=rival_quote,
                Quote=rival_quote, Opened=True)))
            rows.append((f"FreeBankChecks/FacilityLanding/{seat}", dict(
                Seat=seat, HeldTower="NoLane", HeldBridge="Unsafe", Foundation=25, FoundationDebit=120,
                TowerQuote=120, RefundedBridge=True, Scouted=True, Allowed=False)))
        yield "FreeBankChecks", rows, "ExtraOpen", True

    def test_siting_binds_distinct_gameplay_and_keeps_paired_controls_coupled(self):
        from itertools import chain

        timed, coupled = set(), set()
        for owner, rows, _, _ in self.controls():
            selector = evidence.SITING_PREFIX + owner
            with self.subTest(selector=selector):
                self.assertTrue(evidence.observed_case(selector))
                result = evidence.verify_observations(selector, rows, dict(CaseId=selector, Passed=True))
                self.assertEqual(result["observations"], len(rows))
                self.assertEqual(result["children"], [name for name, _ in rows if name.startswith(
                    ("FreeBankChecks/CompetingLandings/", "FreeBankChecks/FacilityLanding/"))])
                spans = evidence.SITING_SPANS[selector]
                self.assertEqual(tuple(name for _, name in spans), tuple(name for name, _ in rows
                                                                        if name not in result["children"]))
                self.assertEqual(len(set(chain.from_iterable(spans.values()))), 6 if owner == "FreeCampus" else len(spans))
                timed.update(spans)
                coupled.update(result["children"])
        self.assertEqual((len(timed), len(coupled)), (16, 4))

    def test_compact_crossing_preserves_first_fit_refusal_and_separate_paid_journeys(self):
        case = evidence.SELECTED_CROSSING
        metric = dict(CaseId=case, Passed=True, Complete=True, LiveTicks=62890)
        first = dict(Requested=0, Assigned=0, Retained=32, Accepted=True,
                     PriorLanes=[2, 2], Prospects=[-1, -1], Valid=False)
        held = dict(Draw=32, Patrol=22, Held=624, Resumed=1367, Tick=62890, TowerX=-450, TowerY=311)
        west = dict(Seat=0, Loaded=165, Paid=377, Credit=10, Delivered=1230, Seated=708, Built=1067,
                    Alloy=50, Downhill=36713, Bonus=2850, Arrivals=[4100, 6323, 62890])
        east = dict(Seat=1, Loaded=285, Paid=588, Credit=8, Delivered=620, Seated=1367, Built=1726,
                    Alloy=36, Downhill=23581, Bonus=2850, Arrivals=[11256, 16160, 43557])

        def verify(*items):
            rows = list(zip(evidence.CROSSING_RESULTS, items))
            return evidence.verify_observations(case, rows, metric)["children"]

        self.assertEqual(verify(first, held, west, east), list(evidence.CROSSING_RESULTS))
        for rows in [(first, held, west), (first, held, east, west),
                     (dict(first, Valid=True), held, west, east), (first, dict(held, Draw=0), west, east),
                     (first, dict(held, Held=1367), west, east), (first, held, dict(west, Credit=1230), east),
                     (first, held, west, dict(east, Arrivals=[1, 2, 0]))]:
            with self.subTest(facts=rows), self.assertRaises(ValueError):
                verify(*rows)

    def test_siting_refuses_missing_repeated_or_wrong_typed_results(self):
        for owner, rows, field, invalid in self.controls():
            selector = evidence.SITING_PREFIX + owner
            result = dict(CaseId=selector, Passed=True)
            name, values = rows[0]
            adverse = (rows[1:], rows[:1] + rows, rows[::-1],
                       [(name, dict(values, **{field: invalid})), *rows[1:]])
            for index, observations in enumerate(adverse):
                with self.subTest(selector=selector, adverse=index), self.assertRaises(ValueError):
                    evidence.verify_observations(selector, observations, result)
            with self.subTest(selector=selector, adverse="identity"), self.assertRaises(ValueError):
                evidence.verify_observations(selector, rows, dict(result, CaseId=selector+".other"))
        selector = evidence.SITING_BANK
        rows = list(self.controls())[-1][1]
        for index, field, invalid in ((2, "HeldDebit", 1), (3, "HeldBridge", "None"), (7, "Scouted", False)):
            name, values = rows[index]
            altered = [*rows[:index], (name, dict(values, **{field: invalid})), *rows[index + 1:]]
            with self.subTest(name=name), self.assertRaises(ValueError):
                evidence.verify_observations(selector, altered, dict(CaseId=selector, Passed=True))


class CarryingEvidence(unittest.TestCase):
    @staticmethod
    def metric(selector, spans=()):
        return dict(CaseId=selector, Passed=True, Complete=bool(spans), SpanCount=len(spans),
                    LiveTicks=sum(span["LiveTicks"] for span in spans), Spans=list(spans))

    @staticmethod
    def span(name, ticks, accepted=0):
        return dict(Name=name, LiveTicks=ticks, LiveUs=12, HeldSteps=0, ActorRows=10,
                    AcceptedOrders=accepted, RejectedOrders=0)

    def test_carrying_all_frozen_families_require_typed_outcome(self):
        import json
        from pathlib import Path

        catalogue = json.loads(Path(__file__).with_name("checkout_inventory.json").read_text())
        names = catalogue["managedProbeChildren"]["DuelChecks.CarryingChecks"]
        self.assertEqual(len(names), 55)
        self.assertEqual(len(names), len(set(names)))
        for name in names:
            selector = "BOARD_LIBRARY." + name
            with self.subTest(selector=selector):
                self.assertTrue(evidence.observed_case(selector))
                with self.assertRaisesRegex(ValueError, "Missing, repeated or substituted"):
                    evidence.verify_observations(selector, [], self.metric(selector))
        self.assertFalse(evidence.observed_case("SITING.carrying.W.exits"))

    def test_carrying_query_timeline_and_traffic_require_actual_distinct_work(self):
        name = "carrying.loaded-thimble"
        selector = "BOARD_LIBRARY." + name
        rows = [(name, dict(Cargo=8, Span=3, Closed=True, Outward=8950, Inward=9121.4))]
        self.assertEqual(evidence.verify_observations(selector, rows, self.metric(selector)), {"recordings": 1})
        with self.assertRaisesRegex(ValueError, "substituted Carrying span"):
            evidence.verify_observations(selector, rows, self.metric(selector, [self.span(name, 12)]))
        with self.assertRaisesRegex(ValueError, "Invalid Cargo"):
            evidence.verify_observations(selector, [(name, dict(rows[0][1], Cargo=False))], self.metric(selector))

        name = "carrying.C.exits"
        selector = "BOARD_LIBRARY." + name
        row = dict(Before=2, After=4, Paid=2, Left=0, StartTick=1, ReleaseTick=220, ArrivalTick=401)
        metric = self.metric(selector, [self.span(name, 400, 2)])
        self.assertEqual(evidence.verify_observations(selector, [(name, row)], metric), {"recordings": 1})
        for bad in (dict(row, After=5), dict(row, Left=1), dict(row, ReleaseTick=402)):
            with self.subTest(bad=bad), self.assertRaises(ValueError):
                evidence.verify_observations(selector, [(name, bad)], metric)
        with self.assertRaisesRegex(ValueError, "Invalid LiveTicks"):
            evidence.verify_observations(selector, [(name, row)], self.metric(selector, [self.span(name, 399, 2)]))

        name = "carrying.W.hull.Patrol"
        selector = "BOARD_LIBRARY." + name
        def flow(mixed):
            rows, cargo = (5, 10) if mixed else (1, 0)
            return dict(Lanes=1, Rows=rows, Staged=cargo, Mixed=mixed, Legs=[
                dict(Direction=direction, Arrival=100, First=[20, 20], Last=[20 + mixed, 20 + mixed],
                     Cargo=[cargo, cargo], Local=int(mixed)) for direction in (-1, 1, -1)])
        row = dict(Kind="Patrol", Sea=False, Free=150, Cells=200, Lanes=1, Shots=[1, 2],
                   Traffic=[flow(False), flow(True)])
        spans = [self.span(name + "/formed-1", 300, 6), self.span(name + "/mixed-1", 300, 30)]
        self.assertEqual(evidence.verify_observations(selector, [(name, row)], self.metric(selector, spans)),
                         {"recordings": 2})
        for bad in (dict(row, Traffic=row["Traffic"][:1]), dict(row, Traffic=row["Traffic"][::-1]),
                    dict(row, Lanes=2), dict(row, Kind="Heavy"), dict(row, Shots=[0, 2])):
            with self.subTest(bad=bad), self.assertRaises(ValueError):
                evidence.verify_observations(selector, [(name, bad)], self.metric(selector, spans))
        with self.assertRaisesRegex(ValueError, "Invalid AcceptedOrders"):
            bad_spans = [spans[0], dict(spans[1], AcceptedOrders=29)]
            evidence.verify_observations(selector, [(name, row)], self.metric(selector, bad_spans))

    def test_carrying_throughput_preserves_both_forks_and_excludes_paid_prefix(self):
        name = "carrying.W.throughput"
        selector = "BOARD_LIBRARY." + name
        draws = [dict(Requested=draw, Assigned=draw, Supported=doors, Doors=doors, Paid=14, Prefix=210,
                      Open=dict(Ticks=2730, Elapsed=2940, Delay=0, HeldAt=0, Released=14),
                      Park=dict(Ticks=2782, Elapsed=2992, Delay=52, HeldAt=doors, Released=14))
                 for draw, doors in ((0, 10), (30, 12))]
        spans = [self.span(f"{name}/{draw}/{arm}", ticks) for draw in (0, 30)
                 for arm, ticks in (("open", 2730), ("park", 2782))]
        row = dict(Capacity=12, Draws=draws)
        claim = evidence.verify_observations(selector, [(name, row)], self.metric(selector, spans))
        self.assertEqual(evidence.survey_recording_count(selector, claim), 4)
        with self.assertRaisesRegex(ValueError, "Missing Carrying recording count"):
            evidence.survey_recording_count(selector, None)
        for bad in (draws[:1], draws[::-1], [draws[1], draws[1]], [None, *draws],
                    [dict(draws[0], Open=dict(draws[0]["Open"], Ticks=2940)), draws[1]]):
            with self.subTest(bad=bad), self.assertRaises(ValueError):
                evidence.verify_observations(selector, [(name, dict(row, Draws=bad))], self.metric(selector, spans))
        for invalid in (spans[::-1], spans[:-1], [spans[0], spans[0], *spans[2:]]):
            with self.subTest(invalid=invalid), self.assertRaises(ValueError):
                evidence.verify_observations(selector, [(name, row)], self.metric(selector, invalid))


class TacticalDetailEvidence(unittest.TestCase):
    @staticmethod
    def metric(selector, *slices):
        spans = [dict(Name=name, LiveTicks=ticks, LiveUs=100, HeldSteps=0, ActorRows=90,
                      AcceptedOrders=accepted, RejectedOrders=rejected)
                 for name, ticks, accepted, rejected in slices]
        return dict(CaseId=selector, Passed=True, Complete=bool(spans), SpanCount=len(spans),
                    LiveTicks=sum(span["LiveTicks"] for span in spans), Spans=spans)

    def test_tactical_binds_the_40_frozen_uncovered_predicates(self):
        import json
        from pathlib import Path

        catalogue = json.loads(Path(__file__).with_name("checkout_inventory.json").read_text())
        root = "case:public/RIDGE_ROLES/DuelChecks.TacticalIntegration"
        _, eligible, direct = next(row for row in catalogue["reviewedGameplayDue"]["unbound"] if row[0] == root)
        expected = {name for name in eligible + direct
                    if name.startswith(("TacticalSignals/", "TacticalScoutReports/", "TacticalCrests/",
                                        "TacticalBearings/", "TacticalFiringAngles/", "TacticalVolley/"))}
        seen = set()
        for selector, names in evidence.TACTICAL_DETAIL_OUTCOMES.items():
            with self.subTest(selector=selector):
                self.assertTrue(evidence.observed_case(selector))
                self.assertTrue(seen.isdisjoint(names))
                seen.update(names)
                with self.assertRaisesRegex(ValueError, "Missing, repeated or substituted observations"):
                    evidence.verify_observations(selector, [], self.metric(selector))
        self.assertEqual(seen, expected)
        self.assertEqual(len(seen), 40)
        self.assertEqual(sum(map(len, evidence.TACTICAL_DETAIL_SPANS.values())), 32)
        self.assertEqual(sum(map(len, evidence.TACTICAL_DETAIL_COUPLED.values())), 8)

    def test_tactical_signals_reject_receipt_and_timing_substitutions(self):
        selector = "RIDGE_ROLES.DuelChecks.TacticalSignals"
        rows = []
        for seat, direction in ((0, "E"), (1, "W")):
            base = f"TacticalSignals/seat-{seat}"
            rows.extend(((base + "/disrupt-off", dict(Seat=seat, Emitter=51, Decoy=52, Jammer=0,
                         Disclosed=True, Picked=52, Recovered=None, InvalidEmitters=None)),
                         (base + "/disrupt-on", dict(Seat=seat, Emitter=51, Decoy=52, Jammer=51,
                          Disclosed=False, Picked=51, Recovered=True, InvalidEmitters=4)),
                         (base + "/heard-off", dict(Seat=seat, Cues=0, AddedBytes=0, Bearing=None, Revealed=False)),
                         (base + "/heard-on", dict(Seat=seat, Cues=1, AddedBytes=5, Bearing=direction, Revealed=False))))
        valid = self.metric(selector)
        self.assertEqual(evidence.verify_observations(selector, rows, valid)["children"],
                         [name for name, _ in rows])
        for bad in (rows[:-1], rows[::-1], [rows[0], *rows[:-1]]):
            with self.assertRaises(ValueError):
                evidence.verify_observations(selector, bad, valid)
        for index, field, value in ((1, "Jammer", 52), (3, "Bearing", "W"), (7, "AddedBytes", 9)):
            name, facts = rows[index]
            bad = [*rows[:index], (name, dict(facts, **{field: value})), *rows[index + 1:]]
            with self.assertRaises(ValueError):
                evidence.verify_observations(selector, bad, valid)
        with self.assertRaisesRegex(ValueError, "Tactical span"):
            evidence.verify_observations(selector, rows, self.metric(selector, (rows[0][0], 1, 1, 0)))

    def test_tactical_volley_matches_rates_without_counting_prepared_ticks(self):
        selector = "RIDGE_ROLES.DuelChecks.TacticalVolley"
        rows, spans = [], []
        for survive in (False, True):
            name = "TacticalVolley/" + ("survives" if survive else "lethal")
            samples = [dict(Speed=speed, Started=297, Ended=300, HitCount=2, Lethal=0 if survive else 2,
                            Repaired=int(survive) * 2, OwnedRepairs=[int(survive)] * 2, Opening="a" * 64,
                            Reports=("1" if survive else "2") * 64, HiddenInRain=True)
                       for speed in (10, 37, 80)]
            rows.append((name, {"Samples": samples}))
            spans.extend((f"{name}/speed-{speed}", 3, 0, 0) for speed in (10, 37, 80))
        valid = self.metric(selector, *spans)
        self.assertEqual(evidence.verify_observations(selector, rows, valid), {"observations": 2})
        self.assertEqual(evidence.survey_recording_count(selector, {}), 12)
        name, facts = rows[1]
        first, second, third = facts["Samples"]
        for bad in ([first, third], [first, first, third], [first, dict(second, Opening="b" * 64), third],
                    [first, second, dict(third, Reports="3" * 64)], [first, second, dict(third, OwnedRepairs=[2, 0])]):
            with self.assertRaises(ValueError):
                evidence.verify_observations(selector, [rows[0], (name, {"Samples": bad})], valid)
        name, _, accepted, rejected = spans[0]
        with self.assertRaisesRegex(ValueError, "Tactical span"):
            evidence.verify_observations(selector, rows, self.metric(selector, (name, 300, accepted, rejected), *spans[1:]))

    def test_tactical_scout_and_angles_keep_observation_and_impact_distinct(self):
        selector = "RIDGE_ROLES.DuelChecks.TacticalScoutReports"
        checks = [dict(Tick=tick, Active=active, Radius=radius, TargetRadius=radius, Visible=seen, Reported=seen)
                  for tick, active, radius, seen in ((1, False, 10000, False), (1, True, 13000, False),
                      (1, True, 13000, True), (1, False, 10000, False), (1, False, 10000, False),
                      (301, True, 6500, False), (1201, True, 13000, True))]
        rows = [(f"TacticalScoutReports/seat-{seat}", dict(Seat=seat, Started=1, Ended=1201, WeatherTicks=300,
                 EnemyRadius=0, Optics=16000, Checks=checks)) for seat in (0, 1)]
        timing = self.metric(selector, *((name, 1200, 6, 1) for name, _ in rows))
        self.assertEqual(evidence.verify_observations(selector, rows, timing), {"observations": 2})
        name, facts = rows[0]
        altered = [*checks[:5], dict(checks[5], Reported=True), checks[6]]
        with self.assertRaisesRegex(ValueError, "Invalid Reported"):
            evidence.verify_observations(selector, [(name, dict(facts, Checks=altered)), rows[1]], timing)

        cases = (("ordinary", "edge", "front", 1, True, 60, 15),
                 ("stacked", "edge", "front", 1, True, 0, 0),
                 ("ordinary", "open", "side", 0, False, 100, 25),
                 ("stacked", "edge", "rear", -1, True, 55, 14))
        for preset, terrain, side, sector, covered, percent, damage in cases:
            name = f"TacticalFiringAngles/seat-0/{preset}/{terrain}/{side}"
            row = dict(Seat=0, Sector=sector, Covered=covered, Percent=percent, Raw=25, Damage=damage, Lost=damage,
                       Outcome="ZeroHull" if not damage else "Hull", Started=1, Launch=2, Hit=8, Ended=8)
            with self.subTest(name=name):
                evidence.verify_tactical_angle(row, name, 0, preset, terrain, side)
                for altered in (dict(row, Hit=2), dict(row, Sector=2), dict(row, Lost=damage + 1)):
                    with self.assertRaises(ValueError):
                        evidence.verify_tactical_angle(altered, name, 0, preset, terrain, side)

    def test_tactical_crest_and_bearing_keep_real_arrival_binding(self):
        for family, facts, counts in (("TacticalCrests", dict(
                Started=1, Acquired=5, Launched=10, Lost=15, Settled=8, Before=8, GuardTarget=-1,
                GuardFiring=0, Hidden=True, Ended=22), (5, 2)),
                ("TacticalBearings", dict(Started=1, Ended=10, Hit=10, Gun=21, Source=-1, Damage=5,
                Hidden=True, LaunchSerial=0, CollapsedOrigin=True, CueSource=7, CueSector=0, VisibleSources=[7]),
                (1, 0))):
            with self.subTest(family=family):
                selector = "RIDGE_ROLES.DuelChecks." + family
                rows = [(f"{family}/seat-{seat}", dict(facts, Seat=seat)) for seat in (0, 1)]
                spans = [(name, facts["Ended"] - facts["Started"], *counts) for name, _ in rows]
                valid = self.metric(selector, *spans)
                self.assertEqual(evidence.verify_observations(selector, rows, valid), {"observations": 2})
                name, row = rows[1]
                for changed in (dict(row, Seat=0), dict(row, Hidden=False), dict(row, Ended=23)):
                    with self.assertRaises(ValueError):
                        evidence.verify_observations(selector, [rows[0], (name, changed)], valid)


class DrillEvidence(unittest.TestCase):
    def verify(self, selector, rows, **changes):
        self.assertIn(selector, evidence.DRILL_CASES)
        result = {"CaseId": selector, "Passed": True, **changes}
        return evidence.verify_observations(selector, rows, result)

    def test_managed_recovery_in_family_and_standalone(self):
        selector = "DRILL.Managed"
        recovery = RECOVERY
        rows = drill_managed_observations()
        self.assertEqual(self.verify(selector, rows), recovery)
        owners = ("DrillScenarios.Managed",)
        end = ("case-complete", dict(Owner=owners[0], Passed=True))
        self.assertEqual(evidence.verify_direct_outcomes("DRILL_MANAGED", owners, rows + [end]), owners)
        for missing_or_mixed in ([end], rows + [("drill-link-exit", dict(Exited=True, Ready=False)), end],
                                 rows + [("case-complete", dict(Owner=owners[0], Passed=1))],
                                 rows[-1:] + [end]):
            with self.assertRaises(ValueError):
                evidence.verify_direct_outcomes("DRILL_MANAGED", owners, missing_or_mixed)
        for changes in (dict(Caught=0), dict(Complete=1), dict(ReplayTick=1499), dict(ReplayDigest=0)):
            with self.subTest(changes=changes), self.assertRaises(ValueError):
                self.verify(selector, drill_managed_observations(dict(recovery, **changes)))
        for changes in (dict(Passed=False), dict(CaseId="DRILL_MANAGED")):
            with self.subTest(changes=changes), self.assertRaises(ValueError):
                self.verify(selector, rows, **changes)

    def test_managed_requires_each_named_child_history(self):
        selector = "DRILL.Managed"
        children = evidence.DRILL_MANAGED_CHILDREN
        titles = [title for title, _, _ in children.values()]
        self.assertEqual((len(children), len(set(titles))), (25, 25))
        collapse_settings = {tuple(settings.items()) for key, (_, _, settings) in children.items()
                             if key.startswith("AutomaticCollapse/")}
        self.assertEqual(len(collapse_settings), 6)
        rows = drill_managed_observations()
        self.assertEqual(self.verify(selector, rows), RECOVERY)
        # Names are machine keys; the decoded recording keeps the actual title.
        names = [name for name, _ in rows]
        self.assertEqual(len(set(names)), len(names))
        self.assertFalse([name for name in names if any(char.isspace() for char in name)])
        self.assertEqual((names[1], names[2]), ("drill-case/Split-banks-with-known-detour",
                                                "drill-case/Split-banks-with-uncharted-detour"))
        index = {facts["Recordings"][0]["Case"]: i for i, (_, facts) in enumerate(rows[:-1])}
        self.assertEqual(set(index), set(titles))
        warning, rescue = index["Warning"], index["Rescue"]
        solo = index["Solo"]
        collapse = index["AutomaticCollapse 4600/2600"]
        hidden, known = index["HiddenUntilContact"], index["Split banks with known detour"]
        uncharted = index["Split banks with uncharted detour"]

        def rename(position, name):
            changed = rows.copy()
            changed[position] = name, rows[position][1]
            return changed

        structural = {
            "recovery-only": rows[-1:],
            "absent Warning": rows[:warning] + rows[warning + 1:],
            "duplicated Warning": rows[:solo] + [rows[warning]] + rows[solo + 1:],
            "repeated child": rows[:warning] + [rows[warning]] + rows[warning:],
            "reordered children": rows[1:2] + rows[:1] + rows[2:],
            "substituted variant": rename(collapse, evidence.drill_child_name("AutomaticCollapse 4600/2100")),
            "raw known title": rename(known, evidence.DRILL_CHILD_PREFIX + "Split banks with known detour"),
            "raw collapse title": rename(collapse, evidence.DRILL_CHILD_PREFIX + "AutomaticCollapse 4600/2600"),
            "swapped split keys": rename(uncharted, rows[known][0]),
            "unprefixed name": rename(warning, "Warning"),
            "recovery before Rescue": rows[:rescue] + rows[-1:] + [rows[rescue]],
            "stdio row in managed": rows[:-1] + [("drill-link-exit", dict(Exited=True, Ready=False))] + rows[-1:],
        }
        for label, invalid in structural.items():
            with self.subTest(label=label), self.assertRaises(ValueError):
                self.verify(selector, invalid)

        def replace(position, facts):
            changed = rows.copy()
            changed[position] = rows[position][0], facts
            return changed

        def recording(position, **changes):
            name, facts = rows[position]
            first, *rest = facts["Recordings"]
            return replace(position, dict(Recordings=[dict(first, **changes), *rest]))

        other = rows[solo][1]["Recordings"][0]
        bogus = {
            "no histories": replace(warning, dict(Recordings=[])),
            "pass prose": replace(warning, dict(rows[warning][1], Passed=True)),
            "name count": replace(warning, dict(Recordings=1)),
            "history from another case": replace(warning, dict(Recordings=[other])),
            "borrowed fingerprint": recording(warning, Fingerprint=other["Fingerprint"]),
            "lowercase fingerprint": recording(warning, Fingerprint="a" * 64),
            "unreplayed operations": recording(warning, Operations=9),
            "boolean tick": recording(warning, Tick=False, ReplayTick=False),
            "zero generation": recording(warning, Generation=0, ReplayGeneration=0),
            "replay digest": recording(solo, ReplayDigest=1),
            "replay tick": recording(solo, ReplayTick=299),
            "replay generation": recording(solo, ReplayGeneration=2),
            "oversized digest": recording(solo, Digest=1 << 64, ReplayDigest=1 << 64),
            "inputs exceed marks": recording(solo, Orders=10),
            "missing field": replace(solo, dict(Recordings=[{k: v for k, v in other.items() if k != "Staged"}])),
            "extra field": recording(solo, Passed=True),
            "Rescue detached from recovery": recording(rescue, Digest=7, ReplayDigest=7),
            "Rescue ended early": recording(rescue, Tick=1499, ReplayTick=1499),
            # Actual multiplicities: two HiddenUntilContact games, one elsewhere.
            **{f"dropped HiddenUntilContact game {game}": replace(hidden, dict(Recordings=[
                row for i, row in enumerate(rows[hidden][1]["Recordings"]) if i != game])) for game in (0, 1)},
            "extra history in next case": replace(known, dict(Recordings=[
                *rows[known][1]["Recordings"],
                dict(rows[known][1]["Recordings"][0], Fingerprint="F" * 64)])),
            # Wrong variant by stored setting.
            "known detour from uncharted start": recording(known, North="Unknown"),
            "uncharted detour from known start": recording(uncharted, North="Safe"),
            "hidden contact on a charted passage": recording(hidden, North="Safe"),
            "unknown passage name": recording(solo, North="Open"),
            "wrong collapse speed": recording(collapse, Speed=1000),
            "wrong collapse spacing": recording(collapse, Spacing=1600),
            "boolean spacing": recording(solo, Spacing=True),
        }
        for label, invalid in bogus.items():
            with self.subTest(label=label), self.assertRaises(ValueError):
                self.verify(selector, invalid)
        owners = ("DrillScenarios.Managed",)
        end = ("case-complete", dict(Owner=owners[0], Passed=True))
        for label, invalid in (*structural.items(), *bogus.items()):
            with self.subTest(direct=label), self.assertRaises(ValueError):
                evidence.verify_direct_outcomes("DRILL_MANAGED", owners, invalid + [end])

    def test_managed_children_stay_out_of_stdio_families(self):
        child = drill_managed_observations()[0]
        selector = "DRILL.CheckLink.Safe"
        rows = drill_link_observations("Safe")
        self.assertEqual(self.verify(selector, rows), {"passage": "Safe"})
        for invalid in ([child] + rows, rows[:-1] + [child],
                        rows[:-1] + [drill_link_observations("Unknown")[-1]]):
            with self.assertRaises(ValueError):
                self.verify(selector, invalid)

    def test_pipe_distinguishes_each_refusal_and_clean_exit(self):
        selector = "DRILL.CheckPipeBoundary"
        refusal = dict(ExitCode=3, HasReply=False)
        opening = dict(ExitCode=3, Protocol=0x31475243, Reply="Checkpoint", Tick=0,
                       InitialDigest=45, Digest=45, FollowupReplies=["Advance", "Checkpoint"])
        rows = [("previous-hello", refusal), ("missing-rules", refusal),
                ("truncated-frame-length", opening), ("truncated-frame-body", opening),
                ("truncated-encoded-order", opening), ("fresh-clean-eof", dict(opening, ExitCode=0))]
        self.assertEqual(self.verify(selector, rows), {"pipeVariants": 6})
        for invalid in (rows[:-1], rows[:1] + rows, list(reversed(rows))):
            with self.assertRaises(ValueError):
                self.verify(selector, invalid)
        for index, changes in ((0, dict(HasReply=True)), (2, dict(ExitCode=0)), (3, dict(Digest=46)),
                               (4, dict(FollowupReplies=["Accepted"])), (5, dict(ExitCode=False))):
            invalid = rows.copy()
            name, facts = rows[index]
            invalid[index] = name, dict(facts, **changes)
            with self.subTest(index=index, changes=changes), self.assertRaises(ValueError):
                self.verify(selector, invalid)

    def test_each_passage_requires_its_own_observations(self):
        for passage in ("Unknown", "Safe", "Closed"):
            selector = f"DRILL.CheckLink.{passage}"
            rows = drill_link_observations(passage)
            other = "Safe" if passage != "Safe" else "Unknown"
            recording = rows[-1][1]["Recordings"][0]
            with self.subTest(passage=passage):
                self.assertEqual(self.verify(selector, rows), {"passage": passage})
                with self.assertRaises(ValueError):
                    self.verify(selector, rows[:-1])
                substitutions = (
                    (0, dict(LastVerifiedTick=1)), (1, dict(Acknowledgments=2)),
                    (2, dict(WarningCount=1)), (3, dict(Passage="Other")),
                    (3, dict(Holding=1 if passage == "Safe" else 0)),
                    (4, dict(UnitX=-10000)), (5, dict(Verified=490)),
                    (5, dict(OfflineDigest=47)), (6, dict(Exited=1)),
                    (7, dict(Recordings=[])),
                    (7, dict(Recordings=[recording, dict(recording, Fingerprint="F" * 64)])),
                    (7, dict(Recordings=[dict(recording, Case=f"CheckLink {other}")])),
                    (7, dict(Recordings=[dict(recording, North=other)])),
                    (7, dict(Recordings=[dict(recording, Digest=47, ReplayDigest=47)])),
                    (7, dict(Recordings=[dict(recording, Orders=489)])),
                    (7, dict(Recordings=[dict(recording, Refused=3)])),
                    (7, dict(Recordings=[dict(recording, Staged=1)])),
                    (7, dict(Recordings=[dict(recording, Generation=1, ReplayGeneration=1)])),
                    (7, dict(Recordings=[dict(recording, Tick=1, ReplayTick=1)])),
                    (7, dict(Recordings=[dict(recording, Fingerprint="a" * 64)])),
                    (7, dict(Recordings=[dict(recording, Operations=recording["Marks"] - 1)])),
                )
                for index, changes in substitutions:
                    invalid = rows.copy()
                    name, facts = rows[index]
                    invalid[index] = name, dict(facts, **changes)
                    with self.subTest(index=index, changes=changes), self.assertRaises(ValueError):
                        self.verify(selector, invalid)


WATCH_OWNERS = (evidence.WATCH_PRESSURE_OWNER,)
WATCH_END = ("case-complete", dict(Owner=evidence.WATCH_PRESSURE_OWNER, Passed=True))


def watch_contact(west, serial):
    """Synthetic first contact shaped like WatchPressure's emission."""
    guards, launches, launch = [10 * serial + 1, 10 * serial + 2], [100 * serial + 1, 100 * serial + 2], 40
    decisions = 6
    tick = launch + decisions - 1
    impacts = [dict(Tick=tick - 1 + seat, LaunchSerial=launches[seat], Target=guards[1 - seat], Damage=9)
               for seat in (0, 1)]
    return dict(West=west, Draw=serial, Tick=tick, Decisions=decisions, LaunchTick=launch,
                Guards=guards, Launches=launches, Impacts=impacts)


def watch_shared():
    enemy, post = 22, 25
    return dict(Tick=20, Patrol=21, Enemy=enemy, Home=23, Worker=24, Post=post,
                First=dict(WestEnemySighting=3, FullEnemySighting=0, EastHomeGrid=1, FullHomeGrid=0,
                           WestPatrolAttack=enemy),
                Next=dict(Tick=20, WestEnemyReported=False, WestPatrolAttack=-1, FullPatrolAttack=enemy,
                          EastHomeGrid=0, ReattackAccepted=False),
                Shelter=dict(WestWorkerBoarding=post, EastWorkerBoarding=0, WestPostHold=True,
                             EastPostHold=False, NextWestPostHold=False, NextWestWorkerBoarding=0))


def current_watch_limits():
    """(installed BattleEvent.Limit, stock ObserverWindow) from the current owners."""
    return evidence.watch_limits(*evidence.watch_limit_inputs())


def watch_reading(threshold, *, frames=20):
    """Full, seat 0, seat 1. The weakest view sits exactly one past the threshold
    and at the minimum damaging windows, so each boundary is live."""
    window = evidence.WATCH_OBSERVATION_WINDOW
    return dict(Threshold=threshold, Window=window, Frames=frames, Tick=frames * window,
                Seen=[threshold + 5, threshold + 2, threshold + 1], Deaths=[3, 2, 1],
                HitWindows=[frames, evidence.WATCH_DAMAGING_WINDOWS + 1, evidence.WATCH_DAMAGING_WINDOWS],
                Repairs=list(evidence.WATCH_PAID_REPAIRS))


def watch_observations():
    contacts, stock = current_watch_limits()
    return [(f"first-contact/{west}", watch_contact(west, serial))
            for serial, west in enumerate(evidence.WATCH_FIRST_CONTACT, 1)] + [
        ("SharedWatchRows", watch_shared()),
        ("HeldVolleys/stock", watch_reading(stock)),
        ("HeldVolleys/installed-reserve", watch_reading(contacts)),
    ]


class RidgeFocusEvidence(unittest.TestCase):
    def test_guard_screen_requires_all_eight_observed_arms(self):
        selector = "RIDGE_SCENARIOS.DuelChecks.GuardScreen"
        result = dict(CaseId=selector, Passed=True)
        observations = []
        for seat in (0, 1):
            facts = dict(Seat=seat, Tick=340)
            observations.extend((
                (f"GuardScreen/screen-hold/seat-{seat}", dict(facts, Stance="Hold", WorkerHealth=0,
                                                              WorkerCargo=0, HeavyHealth=180, EscortCount=0)),
                (f"GuardScreen/screen-armed-only/seat-{seat}", dict(facts, Stance="ArmedOnly", WorkerHealth=11,
                                                                    WorkerCargo=7, HeavyHealth=0, EscortCount=1)),
                (f"GuardScreen/CounterVolley/seat-{seat}", dict(facts, InitialImpact=9, RetunedImpact=15, HeavyHealth=141)),
                (f"GuardScreen/DepotRaid/seat-{seat}", dict(facts, PaidAlloy=200, Price=200, BuildTicks=0,
                                                            InitialHealth=300, RemainingHealth=291)),
            ))
        self.assertTrue(evidence.observed_case(selector))
        self.assertEqual(evidence.verify_observations(selector, observations, result),
                         dict(children=[name for name, _ in observations]))
        for bad in (observations[:-1], [*observations[:-1], observations[0]],
                    [observations[1], observations[0], *observations[2:]]):
            with self.assertRaisesRegex(ValueError, "Missing, repeated or substituted observations"):
                evidence.verify_observations(selector, bad, result)
        spans = [dict(Name=name, LiveTicks=340, LiveUs=100_000, HeldSteps=0, ActorRows=3400,
                      AcceptedOrders=orders, RejectedOrders=0)
                 for (name, _), orders in zip(observations, (5, 6, 9, 3) * 2, strict=True)]
        metric = dict(result, Complete=True, SpanCount=8, LiveTicks=2720, Spans=spans)
        self.assertEqual(evidence.verify_observations(selector, observations, metric)["children"],
                         [name for name, _ in observations])
        for bad in ([dict(spans[0], LiveTicks=341), dict(spans[1], LiveTicks=339), *spans[2:]],
                    spans[::-1], spans[:-1], [dict(spans[0], AcceptedOrders=6), *spans[1:]]):
            with self.assertRaises(ValueError):
                evidence.verify_observations(selector, observations, dict(metric, Spans=bad))
        for index, field, changed in ((0, "Seat", 1), (1, "WorkerCargo", 0), (2, "RetunedImpact", 9),
                                      (3, "PaidAlloy", 201), (7, "RemainingHealth", 299)):
            with self.subTest(field=field):
                bad = observations.copy()
                name, facts = bad[index]
                bad[index] = name, dict(facts, **{field: changed})
                with self.assertRaises(ValueError):
                    evidence.verify_observations(selector, bad, result)
        with self.assertRaisesRegex(ValueError, "Missing or changed executable result"):
            evidence.verify_observations(selector, observations, dict(result, Passed=False))

    def test_training_checks_requires_both_refit_donors_and_no_double_payment(self):
        selector = "RIDGE_SCENARIOS.DuelChecks.TrainingChecks"
        result = dict(CaseId=selector, Passed=True)
        first = ("TrainingChecks/seat-0", dict(Seat=0, Tick=7, DonorId=8, ReturnedId=8, TicketId=4,
                                               Queued=0, ReturnedStock=0, DonorPreserved=True, ReturningWhileBlocked=True))
        second = ("TrainingChecks/seat-1", dict(first[1], Seat=1, DonorId=15, ReturnedId=15, TicketId=7))
        self.assertTrue(evidence.observed_case(selector))
        self.assertEqual(evidence.verify_observations(selector, [first, second], result),
                         dict(children=["TrainingChecks/seat-0", "TrainingChecks/seat-1"]))
        for bad in ([first], [first, first], [second, first],
                    [first, (second[0], dict(second[1], ReturnedId=8))],
                    [first, (second[0], dict(second[1], ReturnedStock=1))],
                    [first, (second[0], dict(second[1], ReturningWhileBlocked=False))]):
            with self.assertRaises(ValueError):
                evidence.verify_observations(selector, bad, result)
        with self.assertRaisesRegex(ValueError, "Missing or changed executable result"):
            evidence.verify_observations(selector, [first, second], dict(result, CaseId="RIDGE_MANAGED.DuelChecks.TrainingChecks"))


class LegalExploreEvidence(unittest.TestCase):
    def test_exact_coupled_witnesses_reject_omissions_and_substitution(self):
        from copy import deepcopy

        owner = ("DuelChecks.LegalExploration",)
        provider = "LEGAL_EXPLORE"

        def digest(value):
            return f"{value:064X}"

        def branches(group, seeds, world, starting, staged, actions, outcome):
            return [(f"{group}/{seed}", dict(
                Seed=seed, Opening=digest(world), Survey=world, Archive=digest(seed), Final=digest(seed + 1000),
                StartTick=starting, EndTick=starting+3, InputCount=5,
                Staged=staged, Actions=[*actions, "Pause", "Step"], Observed=dict(outcome))) for seed in seeds]

        ferry = ("FerrySearch/visible-authorized-live-ramp", dict(
            Opening=digest(3), Survey=3, Archive=digest(4), StartTick=1000, EndTick=1040, Staged=False,
            Worker=7, VisibleWorker=7, VisiblePassengers=0, WorkerDisclosed=False, Evacuated=1, Cargo=16,
            ReturnedCargo=16))
        selected = ("selected-opening-reissue-and-script", dict(
            Seed=109, Source=digest(109), InputCount=5, DroppedPauseRefused=True,
            Original=digest(1109), Reissued=digest(1109), Scripted=digest(1109), ScriptInputs=5))
        reduction = ("ReductionControls", dict(
            Source=digest(109), Branches=3, Groups=2, OriginalCommands=2, ReducedCommands=1,
            ReducedAction="Rally", ReducedArchive=digest(5), NeighborArchive=digest(6),
            Refusals=5, ColdTick=36, WarmTick=36, ColdApplied=1, WarmApplied=1, WrongSurveyRefused=True))
        observations = [
            ferry, selected,
            *branches("OpeningSearch", (109, 113, 127), 1, 30, False, ("Gather", "Reserve"),
                      dict(Ordered=42, Restored=42)),
            *branches("BridgeSearch", (73, 83, 89, 97), 2, 2, True, ("Stance", "Breach"),
                      dict(Seen=True, OwnBridgeOpen=False, RivalBridgeOpen=True)),
            *branches("FerrySearch", (101, 103, 107), 3, 1000, False, ("Shelter", "Evacuate"),
                      dict(PrivateCrew=True, Evacuated=1, Cargo=16, RetainedCargo=16)),
            reduction, ("case-complete", dict(Owner=owner[0], Passed=True)),
        ]

        def verify(rows):
            return evidence.verify_direct_outcomes(provider, owner, rows)

        self.assertEqual(verify(observations), owner)
        for changed in (observations[1:], [observations[0], *observations], observations[:-1]):
            with self.assertRaises(ValueError):
                verify(changed)
        for name, field, value in (
                ("OpeningSearch/109", "Actions", ["Gather", "Reserve", "Pause"]),
                ("OpeningSearch/113", "Opening", digest(5)),
                ("BridgeSearch/73", "Staged", False),
                ("BridgeSearch/83", "Observed", dict(Seen=True, OwnBridgeOpen=False, RivalBridgeOpen=False)),
                (ferry[0], "ReturnedCargo", 0), (ferry[0], "VisiblePassengers", 1),
                (selected[0], "Source", digest(113)), (selected[0], "Scripted", digest(4)),
                (reduction[0], "WrongSurveyRefused", False), (reduction[0], "Refusals", 4)):
            changed = deepcopy(observations)
            dict(changed)[name][field] = value
            with self.assertRaises(ValueError):
                verify(changed)


class FocusEngineeringEvidence(unittest.TestCase):
    @staticmethod
    def metric(selector, parts=()):
        spans = [dict(Name=name, LiveTicks=ticks, LiveUs=247, HeldSteps=held, ActorRows=30,
                      AcceptedOrders=accepted, RejectedOrders=rejected)
                 for name, ticks, held, accepted, rejected in parts]
        return dict(CaseId=selector, Passed=True, Complete=bool(spans), SpanCount=len(spans),
                    LiveTicks=sum(span["LiveTicks"] for span in spans), Spans=spans)

    def test_focus_engineering_routes_each_frozen_claim_once(self):
        import json
        from pathlib import Path

        catalogue = json.loads(Path(__file__).with_name("checkout_inventory.json").read_text())
        root = "case:public/RIDGE_SCENARIOS/DuelChecks.RidgeFocus"
        _, eligible, direct = next(row for row in catalogue["reviewedGameplayDue"]["unbound"] if row[0] == root)
        names = {name for name in eligible + direct if name.startswith((
            "EngineeringChecks/", "AIEngineeringChecks/", "PassageChecks/", "MixedPassage/", "OpponentDecisions/"))}
        self.assertEqual(set().union(*map(set, evidence.FOCUS_ENGINEERING_OUTCOMES.values())), names)
        self.assertEqual(len(names), 38)
        for selector in evidence.FOCUS_ENGINEERING_OUTCOMES:
            with self.subTest(selector=selector), self.assertRaisesRegex(ValueError, "Missing, repeated or substituted"):
                self.assertTrue(evidence.observed_case(selector))
                evidence.verify_observations(selector, [], self.metric(selector))
        self.assertEqual(sum(map(len, evidence.FOCUS_ENGINEERING_SPANS.values())), 12)
        self.assertEqual(sum(map(len, evidence.FOCUS_ENGINEERING_COUPLED.values())), 26)

    def test_opponent_memory_controls_have_no_simulated_work(self):
        selector = "RIDGE_SCENARIOS.DuelChecks.OpponentDecisions"
        rows = []
        for seat in (0, 1):
            for force, plans in ((9, (3, 1, 8)), (12, (4, 2, 6))):
                rows.extend((f"OpponentDecisions/force-{force}-style-{style}/seat-{seat}",
                             dict(Seat=seat, Force=force, Style=style, Home=home, Yard=0, Attacks=0))
                            for style, home in enumerate(plans))
            pair = f"/seat-{seat}"
            rows.extend((("OpponentDecisions/hidden-start-twin" + pair,
                          dict(Seat=seat, Home=4, Yard=0, SameReports=True, SameOrders=True)),
                         ("OpponentDecisions/same-vs-distinct-observers" + pair, dict(Seat=seat, SameReports=True,
                          RepeatHome=4, RepeatYard=0, DistinctHome=6, DistinctYard=6)),
                         ("OpponentDecisions/expiry" + pair, dict(Seat=seat, Home=4, Yard=0)),
                         ("OpponentDecisions/memory-reset" + pair, dict(Seat=seat, Home=4, Yard=0))))
        metric = self.metric(selector)
        self.assertEqual(evidence.verify_observations(selector, rows, metric)["children"],
                         [name for name, _ in rows])
        for index, field, value in ((6, "SameReports", False), (7, "DistinctYard", 0), (9, "Home", 6)):
            name, facts = rows[index]
            bad = [*rows[:index], (name, dict(facts, **{field: value})), *rows[index+1:]]
            with self.assertRaises(ValueError):
                evidence.verify_observations(selector, bad, metric)
        with self.assertRaisesRegex(ValueError, "RidgeFocus span"):
            evidence.verify_observations(selector, rows, self.metric(selector, [(rows[0][0], 900, 0, 2, 0)]))

    def test_focus_passage_requires_the_loaded_return_without_credit_for_closed_controls(self):
        for arm, facts in (
                ("Threat", dict(Entry=28, Backup=27, Hazard=10, Held=True, Resumed=True)),
                ("Hidden", dict(Span=1, Physical=False, Advertised=True, SamePath=True,
                                Scout=23, OwnerOpen=False, PeerOpen=True))):
            selector = evidence.FOCUS_PASSAGE + "." + arm
            names = evidence.PASSAGE_GAMEPLAY[selector]
            rows = [(name, dict(facts, Seat=seat)) for seat, name in enumerate(names)]
            metric = self.metric(selector)
            self.assertEqual(evidence.verify_observations(selector, rows, metric)["children"], list(names))
            for malformed in (rows[1:], [rows[0], rows[0]], [(rows[0][0], dict(rows[0][1], Seat=1)), rows[1]]):
                with self.assertRaises(ValueError):
                    evidence.verify_observations(selector, malformed, metric)
            mutated = dict(rows[0][1], **({"Backup": 28} if arm == "Threat" else {"OwnerOpen": True}))
            with self.assertRaises(ValueError):
                evidence.verify_observations(selector, [(rows[0][0], mutated), rows[1]], metric)
        for seat, draw in ((0, 0), (1, 4)):
            selector = f"{evidence.FOCUS_PASSAGE}.Recovery.{seat}"
            hold, paid = evidence.PASSAGE_GAMEPLAY[selector]
            rows = [(hold, dict(Seat=seat, Span=5, Cargo=7, Held=True, Reason="Unsafe", Unpaid=True)),
                    (paid, dict(Seat=seat, Span=5, Receiver=322, Cargo=0, Load=7, Draw=draw, Released=draw,
                                Credited=7+draw, Delivered=7+draw, Crossed=True, Started=100, Ended=680))]
            parts = [(paid, 580, 0, 0, 0)]
            metric = self.metric(selector, parts)
            self.assertEqual(evidence.verify_observations(selector, rows, metric)["children"], [hold])
            for index, field, value in ((0, "Unpaid", False), (1, "Delivered", 8), (1, "Crossed", False)):
                name, facts = rows[index]
                bad = [*rows[:index], (name, dict(facts, **{field: value})), *rows[index+1:]]
                with self.assertRaises(ValueError):
                    evidence.verify_observations(selector, bad, metric)
            with self.assertRaisesRegex(ValueError, "RidgeFocus span"):
                evidence.verify_observations(selector, rows, self.metric(selector, parts * 2))

    def test_passage_geometry_preserves_physical_denial_without_certifying_incomplete_search(self):
        selector = evidence.FOCUS_PASSAGE + ".Geometry.3.Wide.0"
        metric = dict(self.metric(selector), Reason="no-gameplay-boundary", LiveUs=0)
        row = dict(Seed=3, Compact=False, Survey="067E32AD4FCDE774", First=0, End=8,
                   Spans=list(range(8)), Tested=8, SkewArms=2, Footing=False, Incomplete=[0, 1, 5])
        self.assertEqual(evidence.verify_observations(selector, [("PassageGeometry", row)], metric),
                         {"passageGeometry": row})
        for changed in (dict(row, Incomplete=[8]), dict(row, Incomplete=[0, 0]),
                        dict(row, Survey="067E32AD4FCDE775"), dict(row, Tested=7)):
            with self.assertRaises(ValueError):
                evidence.verify_observations(selector, [("PassageGeometry", changed)], metric)
        with self.assertRaises(ValueError):
            evidence.verify_observations(selector, [("PassageGeometry", row)] * 2, metric)

    def test_passage_join_rejects_missing_duplicate_or_substituted_original_coverage(self):
        jobs = [dict(key=key, owner="DuelChecks.PassageChecks") for key in sorted(evidence.PASSAGE_TICKETS)]
        rows = {}
        for index, (seed, compact, stamp, total, _, tested, skew) in enumerate(evidence.PASSAGE_SURVEYS):
            remaining_skew = skew
            for key, (_, _, chart, first, end) in evidence.PASSAGE_GEOMETRY.items():
                if chart != stamp:
                    continue
                # Synthetic packet controls exercise the reader, not game
                # fit or reachability. Only the frozen checked count matters.
                spans = list(range(first, min(end, tested)))
                arms = min(remaining_skew, 2 * len(spans))
                remaining_skew -= arms
                rows[key] = dict(Seed=seed, Compact=compact, Survey=stamp, First=first, End=end,
                                 Spans=spans, Tested=len(spans), SkewArms=arms,
                                 Footing=index == 0 and first <= 19 < end, Incomplete=[])
        evidence.verify_passage_corpus(jobs, rows)
        for changed in ([], jobs[1:], jobs[1:] + [jobs[1]],
                        [dict(jobs[0], owner="DuelChecks.RidgeFocus"), *jobs[1:]]):
            with self.assertRaisesRegex(ValueError, "original passage case"):
                evidence.verify_passage_corpus(changed, rows)
        key = next(iter(rows))
        with self.assertRaisesRegex(ValueError, "original passage case"):
            evidence.verify_passage_corpus(jobs, {name: row for name, row in rows.items() if name != key})
        with self.assertRaisesRegex(ValueError, "physical passage assertions"):
            evidence.verify_passage_corpus(jobs, dict(rows, **{key: dict(rows[key], Spans=rows[key]["Spans"][1:])}))

    def test_focus_bridge_keeps_the_intact_fork_and_paused_clock(self):
        selector = "RIDGE_SCENARIOS.DuelChecks.EngineeringChecks"
        rows, parts = [], []
        for skew, far in ((True, 13), (False, 15)):
            name = "EngineeringChecks/CommissionReach-" + str(skew).lower()
            rows.append((name, dict(Span=2, Skew=skew, Near=15, Far=far, PeerFar=far, Paid=120,
                                    Quote=120, ExtraDebit=0, Concealed=True, Discovered=True, Started=1, Ended=31)))
            parts.append((name, 30, 0, 2, 5))
        name = "EngineeringChecks/SurveyedDeckWork"
        rows.append((name, dict(Span=1, Started=0, Ended=81, OldReportClosed=True, Reopened=True, Casualty=True,
                                Held=30, Total=30, ExtraDebit=0, Support=800, ExpectedSupport=800)))
        parts.append((name, 81, 0, 2, 1))
        name = "EngineeringChecks/live-collapse-and-repair"
        row = dict(Warning=30, WarningTicks=55, Retired=1, SafeCargo=7, PrivateCut=False, Intact=True,
                   SamePrivate=True, Scouted=True, BothOpen=True, WestPaid=60, EastPaid=80, RepairTicks=81,
                   FieldTicks=311, FieldOpen=True, FieldDebit=240)
        rows.append((name, row))
        parts.extend((f"{name}/{arm}", *values) for arm, values in (
            ("warning", (55, 1, 3, 7)), ("private-cut", (55, 0, 1, 0)), ("intact-fork", (55, 0, 0, 0)),
            ("independent-repairs", (81, 0, 5, 1)), ("field-relay", (311, 0, 4, 1))))
        valid = self.metric(selector, parts)
        self.assertEqual(evidence.verify_observations(selector, rows, valid), {"observations": 4})
        for invalid in (dict(row, SamePrivate=False), dict(row, FieldDebit=0), dict(row, Intact=False)):
            with self.assertRaises(ValueError):
                evidence.verify_observations(selector, [*rows[:-1], (name, invalid)], valid)
        missing_branch = [part for part in parts if not part[0].endswith("/intact-fork")]
        with self.assertRaisesRegex(ValueError, "RidgeFocus span"):
            evidence.verify_observations(selector, rows, self.metric(selector, missing_branch))
        phases = valid["Spans"]
        phases[3]["HeldSteps"] = 0
        with self.assertRaisesRegex(ValueError, "Invalid HeldSteps"):
            evidence.verify_observations(selector, rows, valid)


class WatchPressureEvidence(unittest.TestCase):
    def direct(self, rows, owners=WATCH_OWNERS, end=WATCH_END):
        return evidence.verify_direct_outcomes(evidence.WATCH_PRESSURE, owners, rows + [end])

    def test_limits_come_from_the_current_owners(self):
        contacts, stock = current_watch_limits()
        self.assertTrue(evidence.positive_int(contacts) and evidence.positive_int(stock))
        self.assertEqual(evidence.verify_watch_pressure(evidence.WATCH_PRESSURE, watch_observations()),
                         {"readings": 2, "installedLimit": contacts, "stockWindow": stock})
        self.assertEqual(self.direct(watch_observations()), WATCH_OWNERS)

    def test_changed_owner_inputs_cannot_keep_acceptance(self):
        import re
        import scale
        catalogue, capacity, config = original = evidence.watch_limit_inputs()
        contacts, stock = evidence.watch_limits(*original)
        rows = watch_observations()

        def verify(inputs):
            return evidence.verify_watch_pressure(evidence.WATCH_PRESSURE, rows, inputs=inputs)

        self.assertEqual(verify(original)["stockWindow"], stock)

        def catalogue_with(**changes):
            doc = scale.decode(catalogue)
            doc["capacity"].update(changes)
            return scale.encode(doc)

        def edited(source, pattern, value):
            changed, count = re.subn(pattern, lambda m: m[1] + str(value).encode(), source, count=1)
            self.assertEqual(count, 1, pattern)
            return changed

        sites = scale.decode(catalogue)["capacity"]["sites"]
        self.assertLess(stock, 65535)
        # Each edit forces a different derived limit, whichever term binds today.
        changed = {
            "raised observer floor": ((catalogue_with(observerFloor=stock + 1), capacity, config), 1),
            "one fewer installed site": ((catalogue_with(sites=sites - 1), capacity, config), 0),
            "raised paired mobile floor": ((catalogue, edited(capacity, rb"(PairedMobileFloor\s*=\s*)[0-9]+", stock),
                                            config), 1),
            "raised standard site limit": ((catalogue, capacity, edited(
                config, rb"((?:const\s+int\s+|,\s*)InitialSites\s*=\s*)[0-9]+", stock)), 1),
        }
        for label, (inputs, moved) in changed.items():
            with self.subTest(label=label):
                self.assertNotEqual(evidence.watch_limits(*inputs)[moved], (contacts, stock)[moved])
                with self.assertRaises(ValueError):
                    verify(inputs)
        # The original owners still accept after the edited keys were derived.
        self.assertEqual(verify(original)["installedLimit"], contacts)
        self.assertIn(b'"siteLimit"', config)
        for label, inputs in (
                ("standard site limit without its default", (catalogue, capacity,
                                                             config.replace(b'"siteLimit"', b'"siteLimitX"'))),
                ("missing paired site floor", (catalogue, re.sub(rb"\bPairedSiteFloor\b", b"PairedSiteFloorX",
                                                                 capacity), config))):
            with self.subTest(label=label), self.assertRaises(ValueError):
                evidence.watch_limits(*inputs)

    def test_missing_swapped_and_foreign_routes_are_rejected(self):
        rows = watch_observations()
        contacts, window = current_watch_limits()
        far, custodians, shared, stock, installed = rows

        def rename(position, name):
            changed = rows.copy()
            changed[position] = name, rows[position][1]
            return changed

        invalid = {
            "case-complete only": [],
            **{f"missing {name}": rows[:i] + rows[i + 1:] for i, (name, _) in enumerate(rows)},
            "repeated child": rows + rows[-1:],
            "swapped first-contact order": [custodians, far, shared, stock, installed],
            "swapped side facts": [(far[0], custodians[1]), (custodians[0], far[1]), shared, stock, installed],
            "swapped reading order": [far, custodians, shared, installed, stock],
            "shared rows last": [far, custodians, stock, installed, shared],
            "unprefixed reading": rename(3, "stock"),
        }
        # Readings differ only by their thresholds. Swapped facts are
        # distinguishable exactly when the installed limit differs from the stock window.
        if contacts != window:
            invalid["swapped reading facts"] = [far, custodians, shared, (stock[0], installed[1]),
                                                (installed[0], stock[1])]
            invalid["stock as installed"] = [far, custodians, shared, stock, (installed[0], stock[1])]
        for label, changed in invalid.items():
            with self.subTest(label=label), self.assertRaises(ValueError):
                self.direct(changed)
        for label, owners, end in (
                ("other owner", ("DuelChecks.Frontier",), ("case-complete", dict(Owner="DuelChecks.Frontier",
                                                                                   Passed=True))),
                ("two owners", (*WATCH_OWNERS, "DuelChecks.Frontier"),
                 ("case-complete", dict(Owners=[*WATCH_OWNERS, "DuelChecks.Frontier"], Passed=True))),
                ("unpassed", WATCH_OWNERS, ("case-complete", dict(Owner=WATCH_OWNERS[0], Passed=1)))):
            with self.subTest(label=label), self.assertRaises(ValueError):
                self.direct(rows, owners, end)
        # The same rows are never credited to another direct provider's route.
        for provider in ("RIDGE_MANAGED", "FRONTIER"):
            with self.subTest(provider=provider), self.assertRaises(ValueError):
                evidence.verify_direct_outcomes(provider, WATCH_OWNERS, rows + [WATCH_END])

    def test_reading_boundaries_use_installed_limits(self):
        contacts, window = current_watch_limits()
        rows = watch_observations()

        def reading(position, **changes):
            changed = rows.copy()
            changed[position] = rows[position][0], dict(rows[position][1], **changes)
            return changed

        stock, installed = rows[3][1], rows[4][1]
        # Valid boundary controls: exactly one past each threshold, exactly 16 windows, windows == frames.
        self.assertEqual(min(installed["Seen"]), contacts + 1)
        self.assertEqual(min(stock["Seen"]), window + 1)
        self.assertEqual(min(installed["HitWindows"]), evidence.WATCH_DAMAGING_WINDOWS)
        self.assertEqual(max(installed["HitWindows"]), installed["Frames"])
        self.assertEqual(self.direct(rows), WATCH_OWNERS)
        cadence = evidence.WATCH_OBSERVATION_WINDOW
        invalid = {
            "installed seen at limit": reading(4, Seen=[contacts + 5, contacts + 2, contacts]),
            "stock seen at threshold": reading(3, Seen=[window + 5, window, window + 1]),
            # A stock threshold must be exactly the standard audience window, even
            # with counts that cross the claimed value (formerly accepted at +1).
            "stock threshold above window": reading(3, **watch_reading(window + 1)),
            "stock threshold below window": reading(3, **watch_reading(window - 1)),
            "stock threshold only changed": reading(3, Threshold=window // 4),
            "installed threshold below limit": reading(4, **watch_reading(contacts - 1)),
            "installed threshold above limit": reading(4, **watch_reading(contacts + 1)),
            "installed threshold only changed": reading(4, Threshold=contacts - 1),
            "fifteen damaging windows": reading(4, HitWindows=[20, 17, evidence.WATCH_DAMAGING_WINDOWS - 1]),
            "windows beyond frames": reading(3, HitWindows=[21, 17, 16]),
            "no death in one view": reading(4, Deaths=[3, 0, 1]),
            "tick not frames by window": reading(4, Tick=installed["Tick"] - 1),
            "unequal windows": reading(4, Window=31, Tick=installed["Frames"] * 31),
            "cadence window off by one": reading(3, Window=cadence + 1, Tick=stock["Frames"] * (cadence + 1)),
            "both cadence windows changed": rows[:3] + [
                (name, dict(facts, Window=cadence - 1, Tick=facts["Frames"] * (cadence - 1)))
                for name, facts in rows[3:]],
            "repairs on seat 1": reading(4, Repairs=[7, 7, 1]),
            "unequal repairs": reading(3, Repairs=[7, 6, 0]),
            "no repairs": reading(3, Repairs=[0, 0, 0]),
            "smaller paid amount": reading(3, Repairs=[1, 1, 0]),
            "larger paid amount": reading(4, Repairs=[8, 8, 0]),
            "fractional repair": reading(4, Repairs=[7.0, 7, 0]),
            "boolean repair": reading(3, Repairs=[7, 7, False]),
            **{f"{name} view {view} at threshold": reading(position, Seen=[
                threshold if i == view else count for i, count in enumerate(rows[position][1]["Seen"])])
               for name, position, threshold in (("stock", 3, window), ("installed", 4, contacts))
               for view in range(3)},
            "missing view": reading(4, Seen=installed["Seen"][:2]),
            "boolean view": reading(4, Deaths=[3, True, 1]),
            "boolean threshold": reading(3, Threshold=True),
            "pass prose": reading(4, Passed=True),
            "missing field": [*rows[:4], (rows[4][0], {k: v for k, v in installed.items() if k != "Repairs"})],
        }
        for label, changed in invalid.items():
            with self.subTest(label=label), self.assertRaises(ValueError):
                self.direct(changed)

    def test_first_contact_and_shared_rows_require_their_independent_facts(self):
        rows = watch_observations()

        def child(position, **changes):
            changed = rows.copy()
            changed[position] = rows[position][0], dict(rows[position][1], **changes)
            return changed

        def hit(seat, **changes):
            facts = rows[0][1]
            impacts = [dict(item) for item in facts["Impacts"]]
            impacts[seat].update(changes)
            return child(0, Impacts=impacts)

        def shared(part, **changes):
            facts = rows[2][1]
            return child(2, **{part: dict(facts[part], **changes)})

        contact = rows[0][1]
        invalid = {
            "wrong side": child(0, West="Custodians"),
            "own launch credited": hit(0, LaunchSerial=contact["Launches"][1]),
            "self target": hit(1, Target=contact["Guards"][1]),
            "no damage": hit(0, Damage=0),
            "hit at launch": hit(0, Tick=contact["LaunchTick"]),
            "hit after result": hit(1, Tick=contact["Tick"] + 1),
            "one impact": child(0, Impacts=contact["Impacts"][:1]),
            "skipped decision": child(0, Tick=contact["Tick"] + 1),
            "shared guard": child(0, Guards=[contact["Guards"][0]] * 2),
            "boolean decisions": child(0, Decisions=True),
            "pass prose": child(1, Passed=True),
            "repeated identity": child(2, Post=rows[2][1]["Home"]),
            "seat view leaked to full": shared("First", FullEnemySighting=1),
            "home grid leaked to full": shared("First", FullHomeGrid=1),
            "hidden west sighting": shared("First", WestEnemySighting=0),
            "wrong attack target": shared("First", WestPatrolAttack=rows[2][1]["Patrol"]),
            "stale contact kept": shared("Next", WestEnemyReported=True),
            "west attack kept": shared("Next", WestPatrolAttack=rows[2][1]["Enemy"]),
            "reattack accepted": shared("Next", ReattackAccepted=True),
            "next tick differs": shared("Next", Tick=21),
            "east boarding": shared("Shelter", EastWorkerBoarding=rows[2][1]["Post"]),
            "east hold": shared("Shelter", EastPostHold=True),
            "hold kept": shared("Shelter", NextWestPostHold=True),
            "boolean grid": shared("First", EastHomeGrid=True),
            "extra shared field": shared("Shelter", Verified=True),
        }
        for label, changed in invalid.items():
            with self.subTest(label=label), self.assertRaises(ValueError):
                self.direct(changed)


ARCHIVE_OWNERS = (evidence.ARCHIVE_ASYNC_OWNER,)
ARCHIVE_END = ("case-complete", dict(Owner=evidence.ARCHIVE_ASYNC_OWNER, Passed=True))


def archive_replay(tick, state="AB" * 32):
    """Synthetic CheckTerminal facts: two opening commits and the concession."""
    payload = dict(Unit=0, X=0, Y=0, Heading=0, Flags=0, X2=0, Y2=0)
    ready, concede = dict(payload, Action="Commit", Unit=1), dict(payload, Action="Concede")
    inputs = [dict(Origin="Player", Seat=seat, Order=dict(order), Accepted=True)
              for seat, order in ((0, ready), (1, ready), (0, concede))]
    return dict(EndTick=tick, InputCount=3, ExpectedTick=tick, Ready=dict(ready), Inputs=inputs, Winner=1,
                State=state, Expected=state)


def archive_observations(version=5):
    """Synthetic ARCHIVE_ASYNC stream, shaped like MatchStorageChecks' emission."""
    refusal = "System.IO.InvalidDataException"
    frame = evidence.ARCHIVE_STATUS_FRAME
    status = dict(Frames=[
        dict(Version=version, Mode=0, Consumed=evidence.ARCHIVE_STATUS_HEADER, Length=frame, Error=None),
        dict(Version=version - 1, Mode=0, Consumed=4, Length=frame, Error=refusal),
        dict(Version=version, Mode=2, Consumed=evidence.ARCHIVE_STATUS_HEADER, Length=frame, Error=refusal)])
    archive = "C1" * 32
    held = dict(FenceWaiting=0, QueuedWaiting=1, PinnedTick=2, PinnedArchive=archive, QueuedArchive=archive,
                HeldCalls=1, HeldReplies=0, HeldWaiting=1, HeldTick=3, Replies=["SPACE", "SAVED", "SAVED"],
                Writes=3, LiveTick=3, Titles=["Second", "Third"],
                Queued=dict(EndTick=2, InputCount=2, Archive=archive), Later=dict(EndTick=3, InputCount=2))
    terminal = dict(Writes=4, Detached=True, Winner=1, SealStatuses=[0], Statuses=[0, 1], Published=1, Spool=0,
                    Replay=archive_replay(2))
    loss = dict(Writes=1, Published=0, Statuses=[0, 2], Spools=1,
                Recovered=dict(Complete=True, Segments=1, EndTick=2, EndApplied=3, Applied=3),
                Replay=archive_replay(2))
    return [("status-pipe", status), ("held-writes", held), ("terminal-seal", terminal), ("publication-loss", loss)]


class PlayOrdersEvidence(unittest.TestCase):
    def test_retains_all_three_transitions_and_exact_named_timing(self):
        selector = evidence.PLAY_ORDERS_CASE
        names = evidence.PLAY_ORDERS_PROBES[selector]
        staff = dict(StartTick=0, EndTick=631, PaidQueue=1, PaidRole="Worker", SwitchedRole="Worker",
                     PaidTicks=60, SwitchedTicks=60, Node=0, RallyNode=0, RecruitNode=0, RecruitDuty="Alloy",
                     GuardCount=3, FinalGuardCount=4, Floor=700, HeldStock=700, HeldPhase="Cold", HeldDelivery=0,
                     FinalOnline=True, FinalCargo=0, Delivered=8, FinalStock=708, Research=0, Doctrine=0)
        haul = dict(StartTick=0, EndTick=318, Load=8, SwitchedLoad=8, OriginalKind=0, SwitchedKind=0,
                    SwitchedDuty="Rare", InitialStock=1000, SwitchingStock=1000, PaidStock=1008,
                    Delivered=8, DepositDecrement=8, InitialRare=0, PaidRare=0,
                    HiddenStandby="NoWork", HiddenNode=-1, WasKnown=False, Surveyed=True, SurveyStock=100,
                    SurveyStandby="Unsafe", SurveyDuty="Rare", SurveyNode=-1, HomeNode=3, ManualNode=3,
                    ManualDuty="Off", ManualWork="Gather")
        guards = [dict(Id=i, StartX=-2000, MovingX=-2200, EndX=-2400, MovingWork="Move", Policy=policy,
                       MovingTargetX=-5000, MovingTargetY=i, EndTargetX=-5000, EndTargetY=i)
                  for i, policy in enumerate(("Hold", "Free", "ArmedOnly"), 1)]
        march = dict(StartTick=0, EndTick=31, Guards=guards)
        rows = list(zip(names, (staff, haul, march), strict=True))
        spans = [dict(Name=name, LiveTicks=row["EndTick"] - row["StartTick"]) for name, row in rows]
        result = dict(CaseId=selector, Passed=True, Complete=True, Spans=spans, LiveTicks=980)
        self.assertTrue(evidence.observed_case(selector))
        self.assertEqual(evidence.verify_observations(selector, rows, result), {"observations": 3})
        for wrong in (rows[:-1], [rows[0], rows[0], rows[2]], rows[::-1]):
            with self.subTest(wrong=wrong), self.assertRaises(ValueError):
                evidence.verify_observations(selector, wrong, result)
        for index, change in ((0, dict(HeldDelivery=8)), (0, dict(SwitchedTicks=59)),
                              (1, dict(WasKnown=True)), (1, dict(PaidStock=1016)),
                              (1, dict(SurveyStandby="NoWork")), (1, dict(ManualDuty="Rare")),
                              (2, dict(Guards=[dict(guards[0], EndX=-2100), *guards[1:]])),
                              (2, dict(Guards=[dict(guards[0], Policy="Free"), *guards[1:]]))):
            bad = list(rows)
            bad[index] = bad[index][0], dict(bad[index][1], **change)
            with self.subTest(change=change), self.assertRaises(ValueError):
                evidence.verify_observations(selector, bad, result)
        for wrong in (dict(result, CaseId="RIDGE_MANAGED.DuelChecks.PlayOrders"),
                      dict(result, Passed=False), dict(result, Spans=spans[:-1]),
                      dict(result, Spans=spans[::-1]), dict(result, LiveTicks=981)):
            with self.subTest(wrong=wrong), self.assertRaises(ValueError):
                evidence.verify_observations(selector, rows, wrong)


class TrailEvidence(unittest.TestCase):
    def test_trail_convoy_coupling_and_measured_delivery_use_exact_outcomes(self):
        selector = evidence.TRAIL_PREFIX + "ConvoyDecision"
        names = evidence.TRAIL_PROBE_PREDICATES[selector]
        rows = [
            dict(Seat=0, Bridge=23, Approach=4, ScoutTick=1161, InterruptedTick=1630, CounterTick=1741,
                 CarrierTick=3743, EscortTick=3810, ReceiptTick=5449, Load=7, Rack=0,
                 Delivered=7, RivalDelivered=0, EndTick=5479),
            dict(Seat=1, Bridge=23, Approach=4, ScoutTick=853, InterruptedTick=1251, CounterTick=1331,
                 CarrierTick=3280, EscortTick=3346, ReceiptTick=5327, Load=7, Rack=2,
                 Delivered=9, RivalDelivered=0, EndTick=5357),
            dict(Seat=1, Depot=22, Lane=0, Cargo=7, Rack=2, Delivered=9, FinalDelivered=9,
                 RivalDelivered=0, StartTick=0, ReceiptTick=100, EndTick=130),
        ]
        result = dict(CaseId=selector, Passed=True, Complete=True, LiveTicks=130,
                      Spans=[dict(Name=names[-1], LiveTicks=130)])
        observations = list(zip(names, rows, strict=True))
        self.assertEqual(evidence.verify_observations(selector, observations, result), {"children": list(names[:2])})
        for invalid in (observations[::-1], observations[:-1], [observations[0], observations[0], observations[2]],
                        [*observations[:2], (names[2], dict(rows[2], FinalDelivered=18))],
                        [(names[0], dict(rows[0], CounterTick=4000)), *observations[1:]]):
            with self.subTest(invalid=invalid), self.assertRaises(ValueError):
                evidence.verify_observations(selector, invalid, result)
        for invalid in (dict(result, CaseId=evidence.TRAIL_PREFIX+"RecruitmentChecks"),
                        dict(result, Passed=False), dict(result, LiveTicks=131),
                        dict(result, Spans=[dict(Name=names[0], LiveTicks=130)])):
            with self.subTest(invalid=invalid), self.assertRaises(ValueError):
                evidence.verify_observations(selector, observations, invalid)
        # A complete assertion case may have incomplete timing. It gives
        # the coupled historical predicates no individual time credit.
        self.assertEqual(evidence.verify_observations(selector, observations,
            dict(result, Complete=False, Spans=[])), {"children": list(names[:2])})

    def test_trail_bridge_controls_owe_both_worlds_and_each_original_variant(self):
        selector = evidence.TRAIL_PREFIX + "BridgePermits"
        names = evidence.TRAIL_PROBE_PREDICATES[selector]
        rows = [
            *(dict(Seat=seat, PrimaryTick=56, ControlTick=56, FirstDifference=-1,
                    Breached=True, Intact=True, Rounds=0) for seat in (0, 1)),
            *(dict(Near=near, Cancel=cancel, Limit=1, OldOpen=not cancel, NewOpen=cancel,
                    OldStock=1000 if cancel else 1000-(150 if near else 120),
                    NewStock=1000-(120 if near else 150) if cancel else 1000,
                    PrimaryTick=290, ControlTick=1) for near in (False, True) for cancel in (False, True)),
            *(dict(Seat=seat, Outer=10, Lower=11, Price=(120, 150)[seat],
                    BuildTicks=(90, 60)[seat], OccupiedBankStock=1000,
                    AvailableBankStock=(850, 880)[seat], Restarted=True, Hidden=True) for seat in (0, 1)),
        ]
        observations = list(zip(names, rows, strict=True))
        result = dict(CaseId=selector, Passed=True, Complete=False)
        shared = [*names[:2], *names[6:]]
        self.assertEqual(evidence.verify_observations(selector, observations, result), {"children": shared})
        spans = [dict(Name=name + suffix, LiveTicks=ticks) for name in names[2:6]
                 for suffix, ticks in (("/dispatch", 0), ("/control", 0), ("/settlement", 289))]
        result.update(Complete=True, Spans=spans, LiveTicks=4*289)
        self.assertEqual(evidence.verify_observations(selector, observations, result), {"children": shared})
        for wrong in (spans[1:], [spans[1], *spans[1:]],
                      [dict(spans[0], LiveTicks=1), spans[1], dict(spans[2], LiveTicks=288), *spans[3:]]):
            with self.assertRaisesRegex(ValueError, "Trail gameplay ticks"):
                evidence.verify_observations(selector, observations, dict(result, Spans=wrong))
        for index, mutation in ((1, dict(FirstDifference=1)), (2, dict(NewOpen=True)),
                                (4, dict(OldStock=880)), (7, dict(Hidden=False))):
            changed = list(observations)
            changed[index] = names[index], dict(rows[index], **mutation)
            with self.subTest(index=index, mutation=mutation), self.assertRaises(ValueError):
                evidence.verify_observations(selector, changed, result)


class ArchiveAsyncEvidence(unittest.TestCase):
    def direct(self, rows, owners=ARCHIVE_OWNERS, end=ARCHIVE_END, provider=evidence.ARCHIVE_ASYNC):
        return evidence.verify_direct_outcomes(provider, owners, rows + [end])

    def test_original_group_requires_its_observations(self):
        rows = archive_observations()
        self.assertEqual(self.direct(rows), ARCHIVE_OWNERS)
        self.assertEqual(evidence.verify_archive_async(evidence.ARCHIVE_ASYNC, rows), {"frames": 3, "writes": 4})
        # The previous dispatch accepted the end marker alone.
        with self.assertRaises(ValueError):
            self.direct([])

    def test_omitted_swapped_and_foreign_rows_are_rejected(self):
        rows = archive_observations()
        status, held, terminal, loss = rows
        swapped_statuses = [status, held, (terminal[0], dict(terminal[1], Statuses=loss[1]["Statuses"])),
                            (loss[0], dict(loss[1], Statuses=terminal[1]["Statuses"]))]
        frames = status[1]["Frames"]
        invalid = {
            **{f"missing {name}": rows[:i] + rows[i + 1:] for i, (name, _) in enumerate(rows)},
            "repeated row": rows + rows[-1:],
            "seal after loss": [status, held, loss, terminal],
            "status last": [held, terminal, loss, status],
            "swapped capture statuses": swapped_statuses,
            "stale frame first": [("status-pipe", dict(Frames=[frames[1], frames[0], frames[2]])), held, terminal, loss],
            "swapped refusals": [("status-pipe", dict(Frames=[frames[0], frames[2], frames[1]])), held, terminal, loss],
            "renamed row": [("archive-status", status[1]), held, terminal, loss],
        }
        for label, changed in invalid.items():
            with self.subTest(label=label), self.assertRaises(ValueError):
                self.direct(changed)
        foreign_owner = ("DuelChecks.WatchPressure",)
        for label, owners, end in (
                ("foreign owner", foreign_owner, ("case-complete", dict(Owner=foreign_owner[0], Passed=True))),
                ("extra owner", (*ARCHIVE_OWNERS, "DuelChecks.MatchStorageChecks"),
                 ("case-complete", dict(Owners=[*ARCHIVE_OWNERS, "DuelChecks.MatchStorageChecks"], Passed=True))),
                ("unpassed", ARCHIVE_OWNERS, ("case-complete", dict(Owner=ARCHIVE_OWNERS[0], Passed=1)))):
            with self.subTest(label=label), self.assertRaises(ValueError):
                self.direct(rows, owners, end)
        # The rows cannot certify another direct path, and another path's rows cannot certify this one.
        for provider in ("SCENARIOS", "DRILL_MANAGED", evidence.WATCH_PRESSURE):
            with self.subTest(provider=provider), self.assertRaises(ValueError):
                self.direct(rows, provider=provider)
        with self.assertRaises(ValueError):
            self.direct(drill_managed_observations())

    def test_each_original_fact_is_checked(self):
        rows = archive_observations()
        positions = {name: i for i, (name, _) in enumerate(rows)}

        def changed_all(name, *edits):
            import copy
            edited = copy.deepcopy(rows)
            for *path, value in edits:
                node = edited[positions[name]][1]
                for key in path[:-1]:
                    node = node[key]
                node[path[-1]] = value
            return edited

        def changed(name, *path_then_value):
            return changed_all(name, path_then_value)

        def opening(name, key, value, *also):
            return changed_all(name, *(("Replay", "Inputs", i, "Order", key, value) for i in (0, 1)), *also)

        def removed(name, *path):
            import copy
            edited = copy.deepcopy(rows)
            node = edited[positions[name]][1]
            for key in path[:-1]:
                node = node[key]
            del node[path[-1]]
            return edited

        status, held, terminal, loss = "status-pipe", "held-writes", "terminal-seal", "publication-loss"
        header = evidence.ARCHIVE_STATUS_HEADER
        invalid = {
            # Stale, invalid and private status-only frames.
            "status frame consumed the path": changed(status, "Frames", 0, "Consumed", header + 1),
            "status frame refused": changed(status, "Frames", 0, "Error", "System.IO.InvalidDataException"),
            "stale frame consumed the path": changed(status, "Frames", 1, "Consumed", evidence.ARCHIVE_STATUS_FRAME),
            "stale frame accepted": changed(status, "Frames", 1, "Error", None),
            "invalid mode accepted": changed(status, "Frames", 2, "Error", None),
            "refusal as prose": changed(status, "Frames", 2, "Error", "rejected stale mode"),
            "stale version not older": changed(status, "Frames", 1, "Version", 5),
            "invalid mode changed": changed(status, "Frames", 2, "Mode", 1),
            "other frame length": changed(status, "Frames", 0, "Length", evidence.ARCHIVE_STATUS_FRAME + 1),
            "unread stream position": changed(status, "Frames", 1, "Consumed", -1),
            "two frames": changed(status, "Frames", archive_observations()[0][1]["Frames"][:2]),
            "stale frame read the mode": changed(status, "Frames", 1, "Consumed", header),
            "invalid mode unread": changed(status, "Frames", 2, "Consumed", evidence.ARCHIVE_STATUS_VERSION),
            "refused before the version": changed(status, "Frames", 1, "Consumed", 0),
            "stale frame foreign refusal": changed(status, "Frames", 1, "Error", "System.InvalidOperationException"),
            "invalid mode foreign refusal": changed(status, "Frames", 2, "Error", "System.ArgumentOutOfRangeException"),
            "unqualified refusal": changed(status, "Frames", 2, "Error", "InvalidDataException"),
            # Held queue, pressure and exact cuts.
            "save crossed the fence": changed(held, "FenceWaiting", 1),
            "no queued archive": changed(held, "QueuedWaiting", 0),
            "pressure overcommitted": changed(held, "HeldCalls", 2),
            "reply while held": changed(held, "HeldReplies", 1),
            "two queued": changed(held, "HeldWaiting", 2),
            "pressure blocked the clock": changed(held, "HeldTick", 2),
            "live tick moved": changed(held, "LiveTick", 4),
            "lost a reply": changed(held, "Replies", ["SPACE", "SAVED"]),
            "reordered replies": changed(held, "Replies", ["SAVED", "SPACE", "SAVED"]),
            "extra write": changed(held, "Writes", 4),
            "low save stored": changed(held, "Titles", ["Low", "Second", "Third"]),
            "queued cut moved": changed(held, "Queued", "EndTick", 3),
            "later cut stale": changed(held, "Later", "EndTick", 2),
            "queued archive changed": changed(held, "Queued", "Archive", "D2" * 32),
            "oracle disagreed": changed(held, "QueuedArchive", "D2" * 32),
            "short digest": changed(held, "PinnedArchive", "C1" * 31),
            "later lost inputs": changed(held, "Later", "InputCount", 1),
            "boolean waiting": changed(held, "QueuedWaiting", True),
            "all cuts shifted": changed_all(held, ("PinnedTick", 3), ("HeldTick", 4), ("LiveTick", 4),
                                            ("Queued", "EndTick", 3), ("Later", "EndTick", 4)),
            "pinned at the held tick": changed_all(held, ("PinnedTick", 3), ("Queued", "EndTick", 3)),
            # Terminal seal and publication.
            "double seal committed": changed(terminal, "Writes", 5),
            "terminal waited on disk": changed(terminal, "Detached", False),
            "terminal winner": changed(terminal, "Winner", 0),
            "status before seal": changed(terminal, "SealStatuses", [0, 1]),
            "boolean status code": changed(terminal, "SealStatuses", [False]),
            "unknown status": changed(terminal, "Statuses", [0, -1]),
            "saved as unavailable": changed(terminal, "Statuses", [0, 2]),
            "spool retained": changed(terminal, "Spool", 1),
            "nothing published": changed(terminal, "Published", 0),
            # Publication loss and recovery.
            "refused file exposed": changed(loss, "Published", 1),
            "retried publication": changed(loss, "Writes", 2),
            "loss reported saved": changed(loss, "Statuses", [0, 1]),
            "lost spool": changed(loss, "Spools", 0),
            "incomplete recovery": changed(loss, "Recovered", "Complete", False),
            "split recovery": changed(loss, "Recovered", "Segments", 2),
            "recovered earlier cut": changed(loss, "Recovered", "EndTick", 1),
            "recovered fewer inputs": changed(loss, "Recovered", "EndApplied", 2),
            "recovered applied drift": changed(loss, "Recovered", "Applied", 4),
            # Real replay results.
            "replay diverged": changed(loss, "Replay", "State", "EE" * 32),
            "replay from another host": changed(terminal, "Replay", "Expected", "EE" * 32),
            "replay winner": changed(terminal, "Replay", "Winner", 0),
            "replay short": changed(loss, "Replay", "EndTick", 1),
            "replay position": changed(terminal, "Replay", "InputCount", 2),
            "replay refused input": changed(loss, "Replay", "Inputs", 2, "Accepted", False),
            "replay wrong seat": changed(terminal, "Replay", "Inputs", 1, "Seat", 0),
            "replay controller input": changed(loss, "Replay", "Inputs", 0, "Origin", "Controller"),
            "replay concession first": changed(terminal, "Replay", "Inputs", 0, "Order", "Action", "Concede"),
            "replay differing commits": changed(terminal, "Replay", "Inputs", 1, "Order", "Action", "Pause"),
            "replay no concession": changed(loss, "Replay", "Inputs", 2, "Order", "Action", "Commit"),
            "terminal two March orders": opening(terminal, "Action", "March"),
            "loss two March orders": opening(loss, "Action", "March"),
            "owner ready substituted": opening(terminal, "Action", "March", ("Replay", "Ready", "Action", "March")),
            "owner ready unit": changed(loss, "Replay", "Ready", "Unit", 0),
            "ready without unit": opening(terminal, "Unit", 0),
            "ready with flags": opening(loss, "Flags", 1),
            "ready boolean flags": opening(terminal, "Flags", False),
            "ready with a target": changed(loss, "Replay", "Inputs", 1, "Order", "X", 9),
            "concession payload": changed(terminal, "Replay", "Inputs", 2, "Order", "Unit", 1),
            "order as name only": changed(loss, "Replay", "Inputs", 0, "Order", "Commit"),
            "ready missing": removed(terminal, "Replay", "Ready"),
            "replay missing": removed(terminal, "Replay"),
            "pass prose": changed(loss, "Passed", True),
            "verified flag": changed(held, "Verified", True),
        }
        for label, edited in invalid.items():
            with self.subTest(label=label), self.assertRaises(ValueError):
                self.direct(edited)


class NativeFrontierEvidence(unittest.TestCase):
    @staticmethod
    def pair(funded):
        rows = []
        for fog in (True, False):
            seats = [dict(Seat=seat, Worker=seat + 10, ControlNode=5 if fog else 9,
                          ControlObserved=not fog, ControlRemaining=-1 if fog else 40,
                          ControlSurveyTick=-1 if fog else 12, Refused="Refused", UnassignedNode=-1,
                          HomeNode=seat, AssignedNode=seat if fog else seat + 3, Accepted="Accepted",
                          Work="Gather", PickupBerth=True)
                     for seat in (0, 1)]
            facts = dict(Wire="DL46", Board="51B2E7A5", Survey=25, Fog=fog, SiteTotal=10,
                         FoundingSites=2, DrySites=8, Seats=seats)
            if funded:
                permits = [dict(Seat=seat, Spans=[1, 2], Builders=[20 + 2 * seat, 21 + 2 * seat],
                                Price=20, Escrow=40, PeerBuilders=[0, 0], PeerRemaining=[0, 0],
                                PeerTotals=[0, 0], Refund=40, FinalBuilders=[0, 0], FinalPaid=[0, 0],
                                Open=[False, False])
                           for seat in (0, 1)] if fog else []
                facts.update(StartAlloy=500, OuterLimit=2, Permits=permits)
            mode = "funded" if funded else "unfunded"
            rows.append((f"frontier/pair-{mode}-{'fog' if fog else 'clear'}", facts))
        return rows

    def test_unfunded_pair_requires_both_seats_arms_and_no_timing(self):
        owner = "FRONTIER.NetworkChecks.Frontier"
        metric = dict(CaseId=owner, Passed=True, Complete=False, Reason="no-gameplay-boundary",
                      SpanCount=0, LiveTicks=0, LiveUs=0)
        rows = self.pair(funded=False)
        result = evidence.verify_observations(owner, rows, metric)
        self.assertEqual(result, dict(hostPairs=2, gatherClaims=4,
                                      children=["frontier/pair-unfunded-fog", "frontier/pair-unfunded-clear"]))
        focus = evidence.FOCUS_HOST_PREFIX + "Frontier"
        self.assertEqual(evidence.verify_observations(focus, rows, dict(metric, CaseId=focus)), result)
        with self.assertRaisesRegex(ValueError, "Missing, repeated or substituted"):
            evidence.verify_observations(owner, rows[:1], metric)
        with self.assertRaisesRegex(ValueError, "unexpected native timing"):
            evidence.verify_observations(owner, rows, dict(metric, LiveTicks=1))
        rows[0][1]["Seats"][1]["AssignedNode"] = 4
        with self.assertRaisesRegex(ValueError, "hidden prospect or home assignment"):
            evidence.verify_observations(owner, rows, metric)

    def test_funded_pair_requires_ordered_arms_escrow_privacy_and_refund(self):
        owner = "NetworkChecks.LiveCrossings"
        completion = ("case-complete", dict(Owner=owner, Passed=True))

        def verify(rows, metric=None):
            return evidence.verify_direct_outcomes("TRAIL_HOST", (owner,), [*rows, completion], metric)

        rows = self.pair(funded=True)
        self.assertEqual(verify(rows), (owner,))
        for altered in ([], rows[:1], rows[::-1], rows + rows[:1], self.pair(funded=False)):
            with self.assertRaisesRegex(ValueError, "Missing, repeated or substituted"):
                verify(altered)
        with self.assertRaisesRegex(ValueError, "Unexpected timing"):
            verify(rows, {"LiveTicks": 1})
        for key, value, reason in (("Refund", 39, "deposits or refunds"), ("PeerBuilders", [0, False], "PeerBuilders"),
                                   ("Spans", [1, 1], "Spans"), ("Open", [False, 0], "Open")):
            with self.subTest(field=key):
                altered = self.pair(funded=True)
                altered[0][1]["Permits"][0][key] = value
                with self.assertRaisesRegex(ValueError, reason):
                    verify(altered)
        focus = evidence.FOCUS_HOST_PREFIX + "LiveCrossings"
        self.assertEqual(self.verify_focus(focus, rows),
                         dict(hostPairs=2, gatherClaims=4, children=[name for name, _ in rows]))
        rows[1][1]["Permits"] = rows[0][1]["Permits"]
        with self.assertRaisesRegex(ValueError, "unexpected funded Frontier permits"):
            verify(rows)
        self.check_other_focus_hosts()
        self.check_history_host()

    @staticmethod
    def verify_focus(selector, rows):
        metric = dict(CaseId=selector, Passed=True, Complete=False, Reason="no-gameplay-boundary",
                      SpanCount=0, LiveTicks=0, LiveUs=0)
        return evidence.verify_observations(selector, rows, metric)

    def check_other_focus_hosts(self):
        first = dict(Tick=103, PeerTick=103, Winner=1, PeerWinner=1, Health=110, Reserves=[10,20])
        role = dict(Tick=99, Winner=1, PeerWinner=1, Board="51B2E7A5", Survey=90, Fog=False, West="Custodians")
        dock = dict(Tick=200, Winner=1, PeerWinner=1, Board="51B2E7A5", Survey=90)
        groups = {
            "FirstAdmission": [("FirstAdmission", first)],
            "CoastHost": [("TransitSolo", dict(Tick=3, Solo=True, GuardSpeedMmPerSecond=60_000,
                                               Board="51B2E7A5", Survey=90)),
                          ("DockOrders/wide", dock),
                          ("DockOrders/compact", dict(dock, Board="A8D8C49D", Survey=91))],
            "RoleHost": [("RoleOrders/open", role),
                         ("RoleOrders/fog", dict(role, Winner=0, PeerWinner=0, Fog=True, West="FarShore"))],
            "PresetLimits": [("PresetLimits", dict(Tick=40, PeerTick=40, Winner=0, PeerWinner=0,
                                                   Settings=302, Expected="AABBCCDD", Actual="AABBCCDD",
                                                   Peer="AABBCCDD"))],
            "RidgeRematch": [("RidgeRematch", dict(Solo=True, FrozenTick=14, StepTick=15,
                                                   ConfigRevision=5, Tick=20, Winner=1))],
            "StalledReader": [("StalledReader", dict(Issued=4, Tick=22, PeerTick=22,
                                                     Winner=1, PeerWinner=1, Guard=5, Accepted=True))],
        }
        for family, rows in groups.items():
            selector = evidence.FOCUS_HOST_PREFIX + family
            self.assertEqual(self.verify_focus(selector, rows), dict(children=[name for name, _ in rows]))
            for bad in (rows[1:], [*rows, rows[0]], [(rows[0][0], {"Tick": 1}), *rows[1:]]):
                with self.assertRaises(ValueError):
                    self.verify_focus(selector, bad)
        coast = groups["CoastHost"]
        with self.assertRaisesRegex(ValueError, "reused a survey"):
            self.verify_focus(evidence.FOCUS_HOST_PREFIX + "CoastHost", [*coast[:2], (coast[2][0], dock)])
        with self.assertRaisesRegex(ValueError, "Missing, repeated or substituted"):
            self.verify_focus(evidence.FOCUS_HOST_PREFIX + "CoastHost", [coast[0], coast[2], coast[1]])

    def check_history_host(self):
        owner = "DuelChecks.HistoryHost"
        completion = ("case-complete", dict(Owner=owner, Passed=True))
        facts = dict(Archive="A"*64, EndTick=80, InputCount=38, Fingerprint="B"*64, SeatCount=8, Damage=12)
        source = "fresh-crossfire-source", facts

        def verify(rows):
            return evidence.verify_direct_outcomes("HISTORY_HOST", (owner,), [*rows, completion])

        self.assertEqual(verify([source]), dict(owners=(owner,), children=[source[0]], sourceArchive=facts["Archive"]))
        for bad in ([], [source,source], [(source[0], dict(facts, Archive="bad"))],
                    [(source[0], dict(facts, Damage=0))]):
            with self.assertRaises(ValueError):
                verify(bad)


class FocusNetworkMembers(unittest.TestCase):
    def test_volley_requires_all_six_distinct_completed_worlds(self):
        selector = evidence.FOCUS_VOLLEY
        rows = [
            ("PlannedVolley", dict(BeforeTick=1, Tick=2, Paused=False, KeepAlloy=20, KeepRare=10,
                                   Held="Hold", Launches=1, Shooter=15, Target=-1)),
            ("BoundedWriter", dict(OpeningTick=0, Tick=2701, Winner=1, OpeningStock=100, Stock=100)),
            ("SingleVolley", dict(Tick=1, Events=70, IsPublished=True, Closed=True, CopyDelta=0)),
            ("ReliableVolley", dict(Tick=92, Winner=0, EventSerial=127, EffectsThrough=70, Delivered=57, Repairs=1)),
            *[(f"EventOverflow/{mode}", dict(Server=server, AuthorityTick=1, Launches=70, Tick=4, Winner=0,
                                              EventSerial=101, EffectsThrough=1, Retained=100))
              for mode, server in (("server", True), ("client", False))],
        ]
        result = {"CaseId": selector, "Passed": True}
        self.assertEqual(evidence.verify_observations(selector, rows, result),
                         {"children": [name for name, _ in rows]})
        for wrong in (rows[:-1], [*rows[:-1], rows[-2]]):
            with self.assertRaisesRegex(ValueError, "Missing, repeated or substituted"):
                evidence.verify_observations(selector, wrong, result)
        rows[-1][1]["Server"] = True
        with self.assertRaisesRegex(ValueError, "Invalid Server"):
            evidence.verify_observations(selector, rows, result)

    def test_transport_requires_scout_world_as_well_as_recovered_packet(self):
        selector = evidence.FOCUS_TRANSPORT
        members = [*evidence.CONTROL_MEMBERS[evidence.DEAD_POSITION], "OpeningDeadline",
                   *evidence.focus_transport_facts()]
        self.assertEqual(len(members), 30)
        self.assertTrue({"StateRecovery/newer-private-report", "StateRecovery/ScoutSightings"} <= set(members))
        with self.assertRaisesRegex(ValueError, "Missing, repeated or substituted"):
            evidence.verify_observations(selector,
                [(name, {}) for name in members if name != "StateRecovery/ScoutSightings"],
                {"CaseId": selector, "Passed": True})
