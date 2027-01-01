import argparse
import json
import tempfile
import unittest
from pathlib import Path

import atlas_evidence as e


class Ledger(unittest.TestCase):
    def setUp(self):
        temp=tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.root=Path(temp.name).resolve(strict=True)
        e.init(self.root,"A","v1")
        self.contract=self.root/"contract.json"
        self.c=json.loads(self.contract.read_text())
        for k in e.TEXT:
            self.c[k]=self.c[k] or k
        for f in self.c["features"]:
            f.update(name=f["class"],inspection="close",gameplay="far")
        for name in e.INPUTS:
            (self.root/name).write_text(name)
            self.c["inputs"][name]=[name]
        self.c["references"]=["plate"]
        (self.root/"plate").write_text("plate")
        self.save()

    def save(self):
        self.contract.write_text(json.dumps(self.c))

    def cmd(self,cmd,**opts):
        return e.run(argparse.Namespace(command=cmd,folder=self.root,**opts))

    def record(self,**data):
        file=self.root/"event.json"
        file.write_text(json.dumps(data))
        self.cmd("record",event=file)

    def check(self,name,reviewer="independent",status="pass"):
        (self.root/(name+".log")).write_text(name)
        self.record(kind="check",check=name,status=status,note="compared",reviewer=reviewer,evidence=[name+".log"])

    def passes(self):
        for check in e.tests(self.c):
            self.check(check)

    def test_first_review_survives_repair(self):
        self.assertIsNone(self.cmd("summary")["first_complete_review_pass"])
        with self.assertRaises(ValueError):
            self.check("complete_review","AUTHOR")
        self.check("complete_review",status="hold")
        self.passes()
        result=self.cmd("summary")
        self.assertEqual(result["status"],"pass")
        self.assertIs(result["first_complete_review_pass"],False)

    def test_select_and_restore(self):
        self.passes()
        self.assertEqual(self.cmd("plan")["status"],"pass")
        (self.root/"shaders").write_text("new")
        self.assertEqual(self.cmd("plan")["run"],["surface","cost","complete_review","unity"])
        (self.root/"shaders").write_text("shaders")
        self.assertEqual(self.cmd("plan")["run"],[])
        (self.root/"component.log").write_text("tampered")
        self.assertEqual(self.cmd("plan")["run"],["component","unity"])
        (self.root/"motion.log").unlink()
        self.assertEqual(self.cmd("plan")["run"],["component","motion","unity"])

    def test_contract_and_missing_inputs(self):
        self.passes()
        self.c["revision"]="v2"
        self.save()
        self.assertEqual(self.cmd("plan")["run"],["complete_review","unity"])
        self.c["inputs"]["tool"]="N/A: skipped"
        self.save()
        with self.assertRaises(ValueError):
            self.cmd("plan")
        self.c["inputs"]["tool"]=["gone"]
        self.save()
        with self.assertRaises(FileNotFoundError):
            self.cmd("plan")
        self.contract.write_text('{"asset":"A","asset":"B"}')
        with self.assertRaises(ValueError):
            self.cmd("plan")

    def test_independent_gate_and_chain(self):
        with self.assertRaises(ValueError):
            self.check("unity")
        self.passes()
        with self.assertRaises(ValueError):
            self.check("unity"," AUTHOR ")
        self.check("component",status="hold")
        self.assertEqual(self.cmd("plan")["states"]["unity"],"blocked")
        path=self.root/"history.jsonl"
        path.write_text(path.read_text().replace("compared","different"))
        with self.assertRaises(ValueError):
            self.cmd("plan")

    def test_defect_loop_and_resolution(self):
        self.passes()
        d={k:k for k in e.DEFECT}
        d.update(kind="defect",status="hold",asset="A",revision="v1",classification="construction",
                 stage="G2",evidence=["component.log"],required_regression_checks=["component"],
                 protected_properties=[],affected_dependencies=["geometry"])
        for key in ("asset", "revision", "protected_properties", "status"):
            del d[key]
        with self.assertRaisesRegex(ValueError, "incorrect identity"):
            self.record(**dict(d, revision="stale"))
        self.record(**d)
        saved = e.history(self.root)[-1]["event"]
        self.assertEqual((saved["asset"],saved["revision"],saved["status"]), ("A","v1","hold"))
        self.assertEqual(saved["protected_properties"], self.c["protected_properties"])
        attempt=dict(kind="attempt",id="id",hypothesis="tilt",method="move",test="section",prediction="close",
                     falsifier="gap",actual="gap",change="shift",improved=False,evidence=["component.log"])
        self.record(**attempt)
        self.record(**attempt)
        with self.assertRaises(ValueError):
            self.record(**attempt)
        proposal=self.root/"proposal.json"
        proposal.write_text(json.dumps(attempt))
        with self.assertRaises(ValueError):
            self.cmd("propose",event=proposal)
        proposal.write_text(json.dumps(dict(attempt,method="loft")))
        self.assertEqual(self.cmd("propose",event=proposal)["proposal"],"eligible")
        self.record(**dict(attempt,method="loft",improved=True))
        resolution=dict(kind="resolution",id="id",status="pass",reviewer="reader",
                        evidence=["component.log"],note="section")
        with self.assertRaises(ValueError):
            self.record(**resolution)
        self.check("component")
        self.record(**resolution)
        self.assertEqual(self.cmd("plan")["run"],["complete_review","unity"])
        self.check("complete_review")
        self.check("unity")
        self.assertEqual(self.cmd("summary")["corrections"]["component"],3)

    def test_unknown_check_or_input_fails(self):
        with self.assertRaises(ValueError):
            self.check("unknown")
        self.c["checks"]["component"]=["missing"]
        self.save()
        with self.assertRaises(ValueError):
            self.cmd("snapshot")

    def test_current_hold_vs_prior_pass(self):
        self.passes()
        self.assertIsNotNone(self.cmd("summary")["accepted_seconds"])
        (self.root/"camera").write_text("camera2")
        self.assertIsNone(self.cmd("summary")["accepted_seconds"])
        self.assertEqual(self.cmd("plan")["reuse"],["motion"])
        (self.root/"plate").write_text("plate2")
        self.assertEqual(self.cmd("plan")["reuse"],[])

    def test_timing(self):
        self.cmd("start",id="one",category="review")
        self.assertEqual(self.cmd("summary")["unfinished_timers"],["one"])
        self.cmd("stop",id="one")
        with self.assertRaises(ValueError):
            self.cmd("stop",id="one")
        self.record(kind="time",category="render",seconds=6,duplicate=True,note="measured")
        self.assertEqual(self.cmd("summary")["duplicate_render_seconds"],6)
        with self.assertRaises(ValueError):
            self.record(kind="time",category="render",seconds=-1,note="bad")
        self.assertIsNone(self.cmd("summary")["seconds_to_first_acceptance"])


if __name__=="__main__":
    unittest.main()
