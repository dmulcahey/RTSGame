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


class FeatureEvidence(unittest.TestCase):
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
