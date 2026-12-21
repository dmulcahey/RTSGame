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
