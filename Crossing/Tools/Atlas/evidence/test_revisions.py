import json
import unittest

import atlas_evidence as e
import revisions as r
import test_evidence


class Revisions(unittest.TestCase):
    def setUp(self):
        test_evidence.Ledger.setUp(self)
        self.scope = self.root/"dependencies.json"
        self.data = dict(resources={"body.0":["near"],"body.2":["far"],"mesh.tool":["measure"]},
                         checks={"component":["body.0","mesh.tool"],"component.far":["body.2","mesh.tool"]})
        for key in ["near","far","measure","capture"]:
            (self.root/key).write_text(key)

    save = test_evidence.Ledger.save
    cmd = test_evidence.Ledger.cmd
    check = test_evidence.Ledger.check
    record = test_evidence.Ledger.record

    def scope_checks(self):
        self.scope.write_text(json.dumps(self.data))

    def pass_checks(self):
        for k in r.sync(self.root)["run"]:
            if k not in r.RESERVED:
                r.record_result(self.root,k,"pass",["capture"],"technical")
        for k in ["complete_review","unity"]:
            self.review(k)

    def review(self,k):
        return r.record_event(self.root,dict(kind="check",check=k,status="pass",reviewer="other",
                                             evidence=["capture"],note="separate verdict"))

    def test_auto_revision(self):
        self.scope_checks()
        before = r.sync(self.root,write=False)
        self.assertFalse((self.root/"history.jsonl").exists())
        self.pass_checks()
        same = r.sync(self.root)
        self.assertEqual(same["status"],"pass")
        self.assertEqual(same["recorded"],[])
        (self.root/"far").write_text("reduced")
        after = r.sync(self.root)
        self.assertEqual(after["run"],["component.far","complete_review","unity"])
        self.assertEqual(after["changed_files"],["far"])
        self.assertEqual(after["changed"],["body.2"])
        self.assertNotEqual(after["revision"],before["revision"])
        self.assertEqual(e.history(self.root)[0]["event"]["manifest"],before["manifest"])
        with self.assertRaises(ValueError):
            r.record_result(self.root,"component.far","pass",["capture"],"late",before["revision"])
        with self.assertRaises(ValueError):
            self.review("unity")
        self.assertEqual(self.cmd("plan")["status"],"hold")

    def test_legacy_carryover(self):
        test_evidence.Ledger.passes(self)
        self.assertEqual(r.sync(self.root)["status"],"pass")
        self.scope_checks()
        self.assertEqual(r.sync(self.root)["run"],["component","component.far","complete_review","unity"])
        self.pass_checks()
        (self.root/"tool").write_text("changed")
        self.assertEqual(r.sync(self.root)["reuse"],["component","component.far"])
        (self.root/"measure").write_text("changed")
        self.assertFalse(r.sync(self.root)["reuse"])

    def test_scoped_reader_does_not_lose_valid_checks_or_accept_plain_writes(self):
        self.scope_checks()
        self.pass_checks()
        journal = self.root/"history.jsonl"
        before = journal.read_bytes()
        current = r.sync(self.root, write=False)
        self.assertEqual(current["status"], "pass")
        self.assertEqual(self.cmd("snapshot"), current["manifest"]["inputs"])
        for cmd in ("plan", "summary"):
            result = self.cmd(cmd)
            self.assertEqual(result["states"], current["states"])
            self.assertEqual(result["reuse"], current["reuse"])
            self.assertEqual(result["status"], "pass")
        for cmd in ("record", "start", "propose", "stop"):
            with self.assertRaisesRegex(ValueError,"Scoped history"):
                self.cmd(cmd)
        self.assertEqual(journal.read_bytes(), before)
        (self.root/"far").write_text("changed")
        self.assertEqual(self.cmd("plan")["run"], ["component.far","complete_review","unity"])
        self.assertEqual(journal.read_bytes(), before)

    def test_timing_and_result_are_recorded_together(self):
        self.scope_checks()
        result = (self.root, "component", "pass", ["capture"], "technical")
        timing = dict(kind="time",category="review",seconds=-1,note="component")
        with self.assertRaisesRegex(ValueError,"invalid seconds"):
            r.record_result(*result,timing=timing)
        self.assertEqual(e.history(self.root),[])
        timing["seconds"] = 1
        state = r.record_result(*result,timing=timing)
        history = e.history(self.root)
        self.assertEqual([row["event"]["kind"] for row in history],["revision","check","time"])
        self.assertEqual([row["hash"] for row in history],state["recorded"])
        self.assertEqual(state["reuse"],["component"])

    def test_references_and_stale_evidence(self):
        self.scope_checks()
        self.pass_checks()
        (self.root/"capture").write_text("tampered")
        self.assertFalse(r.sync(self.root)["reuse"])
        (self.root/"capture").write_text("capture")
        (self.root/"plate").write_text("different")
        self.assertFalse(r.sync(self.root)["reuse"])

    def test_hold_survives_revision(self):
        self.scope_checks()
        self.pass_checks()
        defect={k:k for k in e.DEFECT}
        defect.update(kind="defect",status="hold",asset="A",revision="v1",classification="construction",
                      stage="G2",evidence=["capture"],required_regression_checks=["component.far"],
                      protected_properties=[],affected_dependencies=["geometry"])
        for key in ("asset", "revision", "protected_properties", "status"):
            del defect[key]
        with self.assertRaisesRegex(ValueError,"incorrect identity"):
            r.record_event(self.root,dict(defect,asset="different"))
        r.record_event(self.root,defect)
        self.assertNotIn("asset",defect)
        saved = e.history(self.root)[-1]["event"]
        self.assertEqual((saved["asset"],saved["revision"],saved["status"]), ("A","v1","hold"))
        self.assertEqual(saved["protected_properties"],self.c["protected_properties"])
        self.c["revision"]="v2"
        self.save()
        self.assertEqual(r.sync(self.root)["open_defects"],["id"])
        r.record_result(self.root,"component.far","pass",["capture"],"technical")
        resolution = dict(kind="resolution",id="id",status="pass",reviewer="author",
                          evidence=["capture"],note="resolved")
        with self.assertRaises(ValueError):
            r.record_event(self.root,resolution)
        with self.assertRaises(ValueError):
            r.record_result(self.root,"complete_review","pass",["capture"],"automated")
        self.review("complete_review")
        with self.assertRaises(ValueError):
            self.review("unity")
        r.record_event(self.root,dict(resolution,reviewer="independent"))
        self.assertEqual(self.review("unity")["status"],"pass")

    def test_missing_or_bad_definition(self):
        self.scope_checks()
        self.pass_checks()
        self.data["checks"]["component"].append("unknown")
        self.scope_checks()
        with self.assertRaises(ValueError):
            r.sync(self.root)
        self.data["checks"]["component"].pop()
        self.scope_checks()
        (self.root/"near").unlink()
        with self.assertRaises(FileNotFoundError):
            r.sync(self.root)

    def test_per_action_inputs_and_recipe(self):
        self.scope_checks()
        previous=self.root/"old"
        previous.mkdir()
        (previous/"parts").mkdir()
        nested=previous/"parts/trace"
        nested.write_text("trace")
        commands=self.root/"commands.json"
        recipes={"component":{"type":"compare","previous":"old","tools":["measure"]},
                 "surface":{"type":"material","config":"near","files":["far"]}}
        commands.write_text(json.dumps({"checks":recipes}))
        self.pass_checks()
        self.assertEqual(r.sync(self.root)["manifest"]["recipes"],recipes)
        nested.write_text("other")
        self.assertEqual(r.sync(self.root)["run"],["component","complete_review","unity"])
        nested.write_text("trace")
        recipes["surface"]["type"]="isolate"
        commands.write_text(json.dumps({"checks":recipes}))
        self.assertEqual(r.sync(self.root)["run"],["surface","complete_review","unity"])
        recipes["surface"]["type"]="material"
        recipes["surface"]["tools"]=["private.py"]
        commands.write_text(json.dumps({"checks":recipes}))
        with self.assertRaises(ValueError):
            r.sync(self.root)
        (self.root/"private.py").write_text("pass")
        self.pass_checks()
        (self.root/"private.py").write_text("other")
        self.assertEqual(r.sync(self.root)["run"],["surface","complete_review","unity"])

    def test_prerequisites_and_player(self):
        commands=self.root/"commands.json"
        recipes={"component":{"type":"preflight","stage":"near"},
                 "motion":{"type":"motion","requires":["component"]},
                 "surface":{"type":"inspection","groups":"Market","requires":["motion"]}}
        commands.write_text(json.dumps({"checks":recipes}))
        with self.assertRaises(ValueError):
            r.sync(self.root)
        recipes["surface"]["player"]="executable"
        (self.root/"executable").write_text("binary")
        commands.write_text(json.dumps({"checks":recipes}))
        with self.assertRaises(ValueError):
            r.record_result(self.root,"motion","pass",["capture"],"premature")
        self.pass_checks()
        (self.root/"executable").write_text("updated")
        self.assertEqual(r.sync(self.root)["run"],["surface","complete_review","unity"])
        (self.root/"executable").write_text("binary")
        (self.root/"near").write_text("new stage")
        self.assertEqual(r.sync(self.root)["run"],["component","motion","surface","complete_review","unity"])
        recipes["component"]["requires"]=["missing"]
        commands.write_text(json.dumps({"checks":recipes}))
        with self.assertRaises(ValueError):
            r.sync(self.root)
