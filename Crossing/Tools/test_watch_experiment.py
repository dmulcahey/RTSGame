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
        self.assertEqual(experiment.proof(self.directory,raw,log), experiment.decode(raw))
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
        self.assertEqual(experiment.proof(self.directory, raw, ""), experiment.decode(raw))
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
        self.assertEqual(experiment.proof(self.directory, raw, text), experiment.decode(raw))
        audit.write_text(json.dumps(dict(frame, frame=60, mode="async")))
        with self.assertRaises(ValueError):
            experiment.proof(self.directory, raw, text)
