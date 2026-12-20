"""A comparison must prove which branches ran, even when the player fell back cleanly."""
import json
from pathlib import Path
import tempfile
import unittest

import watch_experiment as experiment


class ExperimentTests(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.directory = Path(temp.name)
        self.input = self.directory/"trial.json"
        self.cmd = []
        self.env = {"CROSSING_EXPERIMENT": str(self.input)}

    def prepare(self, resource="player", **settings):
        self.input.write_text(json.dumps(dict(version=1) | settings))
        return experiment.prepare(self.cmd, self.env, self.directory, resource)

    def test_refuse_invalid_options_and_wrong_resources(self):
        for settings in ({"plants":"compute"}, {"plants":"reference", "upload":"mapped"},
                         {"local":{}}, {"local":{"qualityFloor":True}}, {"local":{"x\ny":1}},
                         {"local":{"qualityFloor":-1}}, {"local":{"workload":2},"workload":"memory"},
                         {"opaque":"full"}, {"arm":"temporal","mask":"on","opaque":"2x"},
                         {"arm":"interpolation","mask":"on","opaque":"full"},
                         {"arm":"native","mask":"off","opaque":"full"},
                         {"instrumentation":"metal"}, {"traces":"-logFile"}, {}, {"version":"1"}):
            with self.subTest(settings=settings), self.assertRaises(ValueError):
                self.env["CROSSING_EXPERIMENT"] = str(self.input)
                self.prepare(**settings)
        with self.assertRaises(ValueError):
            experiment.decode(b'{"version":1,"wear":"full","wear":"region"}')
        with self.assertRaises(ValueError):
            self.env.update(CROSSING_EXPERIMENT=str(self.input), CROSSING_FULL_WEAR="1")
            self.prepare(wear="region")
        self.assertEqual(self.cmd, [])

    def test_device_check_requires_the_whole_panel_outside_timing(self):
        with self.assertRaisesRegex(ValueError, "Admin checks"):
            self.prepare("measure",device="verify")
        self.env["CROSSING_EXPERIMENT"]=str(self.input)
        raw = self.prepare(device="verify")
        self.assertEqual(self.cmd, ["-ridge-verify-device"])
        (self.directory/"local-effective.txt").write_text("qualityFloor=75\nworkload=0\n")
        good = "Device panel verified 2 fields\n"
        self.assertEqual(experiment.proof(self.directory,raw,good)[0], {"device":"verify"})
        for missing in ("",good+good,good.replace("2","1")):
            with self.assertRaises(ValueError):
                experiment.proof(self.directory,raw,missing)
        (self.directory/"unity.log").write_text(good)
        experiment.confirm(self.directory, raw)
        manifest = experiment.sha(raw)
        row = dict(effective=experiment.binding(self.directory, manifest)["effective"])
        batch = dict(complete=True, experiment=manifest)
        self.assertTrue(experiment.retained(self.directory, batch, row)["pinned"])
        profile = self.directory/"local-effective.txt"
        profile.write_text("qualityFloor=80\nworkload=0\n")
        with self.assertRaisesRegex(ValueError, "changed Watch experiment"):
            experiment.retained(self.directory, batch, row)
        profile.write_text("qualityFloor=75\nqualityFloor=75\n")
        with self.assertRaisesRegex(ValueError, "Malformed local receipt"):
            experiment.retained(self.directory, batch, row)

    def test_local_overrides_use_the_actual_player_profile(self):
        raw = self.prepare(local={"qualityFloor":90, "defaultPitch":3200})
        request = self.directory/"local-request.txt"
        effective = self.directory/"local-effective.txt"
        self.assertEqual(self.cmd, ["-ridge-local-settings", str(request.resolve())])
        self.assertEqual(request.read_bytes(), b"defaultPitch=3200\nqualityFloor=90\n")
        for bad in ("qualityFloor=90\n", "qualityFloor=75\ndefaultPitch=3200\n",
                    "qualityFloor=90\ndefaultPitch=3200\nqualityFloor=90\n"):
            effective.write_text(bad)
            with self.assertRaises(ValueError):
                experiment.proof(self.directory, raw, "")
        (self.directory/"unity.log").write_text("captured\n")
        effective.write_text("qualityFloor=90\nworkload=0\ndefaultPitch=3200\n")
        experiment.confirm(self.directory, raw)
        digest = experiment.sha(raw)
        first = experiment.binding(self.directory, digest)
        effective.write_text("qualityFloor=90\nworkload=2\ndefaultPitch=3200\n")
        self.assertNotEqual(first["effective"], experiment.binding(self.directory, digest)["effective"])
        effective.write_text("qualityFloor=89\nworkload=0\ndefaultPitch=3200\n")
        with self.assertRaisesRegex(ValueError, "effective local"):
            experiment.binding(self.directory, digest)
        request.write_bytes(b"qualityFloor=89\n")
        with self.assertRaisesRegex(ValueError, "Changed local input"):
            experiment.binding(self.directory, digest)

    def test_workload_must_match_the_local_profile_when_both_are_observed(self):
        raw = self.prepare(workload="adaptive", device="verify")
        (self.directory/"unity.log").write_text(
            "Ridge workload adaptive=True memory=False\nDevice panel verified 2 fields\n")
        profile = self.directory/"local-effective.txt"
        profile.write_text("workload=1\nthermalHigh=2\n")
        experiment.confirm(self.directory, raw)
        claim = experiment.binding(self.directory, experiment.sha(raw))
        self.assertEqual(claim["fixed"], experiment.sha(experiment.canonical(dict(thermalHigh=2))))
        profile.write_text("workload=0\nthermalHigh=2\n")
        with self.assertRaisesRegex(ValueError, "Conflicting local workload"):
            experiment.binding(self.directory, experiment.sha(raw))

    def test_exact_launch_and_refuse_fallback(self):
        raw = self.prepare(plants="compute", upload="mapped", traces="graph", visibility="shared", wear="full")
        self.assertEqual(self.cmd, ["-ridgeTraceGraph"])
        self.assertEqual(self.env["CROSSING_PLANT_UPLOAD"], "mapped")
        log = ("Plant draws Compute mapped=True draws=12 poses=900 changed=18 fallback=0 busy=0\n"
               "Ridge trace mesh True\nRidge trace alternative RidgeTraceGraph\n"
               "Ridge ground wear full updates\nRidge visibility shared RG16\n")
        for bad in (log.replace("busy=0", "busy=1"), log.replace("mapped=True", "mapped=False"),
                    log.replace("draws=12", "draws=0"), log.replace("Graph","Particles"),
                    log+"Ridge visibility separate RGBA32 overlay\n"):
            with self.subTest(log=bad), self.assertRaises(ValueError):
                experiment.proof(self.directory, raw, bad)
        (self.directory/"unity.log").write_text(log)
        experiment.confirm(self.directory, raw)
        verified = json.loads((self.directory/"effective.json").read_bytes())
        self.assertEqual(verified["observed"], experiment.decode(raw))
        (self.directory/"experiment.json").write_bytes(raw+b"\n")
        with self.assertRaises(ValueError):
            experiment.proof(self.directory, raw, log)

    def test_ordinary_trace_batch_is_also_the_unforced_control(self):
        raw = self.prepare(traces="mesh", workload="both")
        self.assertEqual(self.cmd, ["-ridge-workload","both"])
        log = "Ridge trace mesh True\nRidge workload adaptive=True memory=True\n"
        self.assertEqual(experiment.proof(self.directory,raw,log)[0], experiment.decode(raw))
        with self.assertRaises(ValueError):
            experiment.proof(self.directory,raw,log.replace("memory=True","memory=False"))

    def test_line_reference_requires_a_diagnostic_override(self):
        raw = self.prepare(traces="line")
        self.assertEqual(self.cmd, ["-ridgeLineTracers"])
        with self.assertRaises(ValueError):
            experiment.proof(self.directory,raw,"Ridge trace mesh True\n")

    def test_temporal_agreement(self):
        raw = self.prepare("gpu", arm="combined", mask="on", opaque="full")
        (self.directory/"metal").mkdir()
        p = self.directory/"metal/evidence.jsonl"
        row = dict(arm="combined",opaque="full", reset=True, requested=True, produced=True, contextMask=True)
        p.write_text(json.dumps(row))
        self.assertEqual(experiment.proof(self.directory, raw, "")[0], experiment.decode(raw))
        p.write_text(json.dumps(row)+"\n"+json.dumps(dict(row,contextMask=False)))
        with self.assertRaises(ValueError):
            experiment.proof(self.directory, raw, "")

    def test_readback_bound_to_rendered_frames(self):
        raw = self.prepare(readback="async", ground="mip1")
        frame = dict(name="west", frame=61, frameSha256="ab"*32)
        (self.directory/"frames.jsonl").write_text(json.dumps(frame))
        audit = self.directory/"readback.jsonl"
        audit.write_text(json.dumps(dict(frame, mode="async")))
        text = "Ridge readback async\nPublic ground submitted 1024x810\nGround mip 1 RGBA8\n"
        self.assertEqual(experiment.proof(self.directory, raw, text)[0], experiment.decode(raw))
        audit.write_text(json.dumps(dict(frame, frame=60, mode="async")))
        with self.assertRaises(ValueError):
            experiment.proof(self.directory, raw, text)
