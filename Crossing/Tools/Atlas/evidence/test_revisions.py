import json
from pathlib import Path
import shutil
import sys
import unittest
from unittest.mock import patch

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

    def test_real_adapters_change_their_dependents_and_preserve_unrelated_checks(self):
        # Mutable copies of the actual tools, never the live checkout or private journal.
        repo = Path(r.__file__).resolve().parents[4]
        copy = self.root/"repo"
        recipes = dict(component=dict(type="compare",config="camera.json",stage="near"),
                       surface=dict(type="frames",trace="take.jsonl",requires=["component"]),
                       motion=dict(type="bounds",spec="far"))
        (self.root/"commands.json").write_text(json.dumps(dict(checks=recipes)))
        (self.root/"camera.json").write_text(json.dumps(dict(plate=str(self.root/"plate"))))
        (self.root/"take.jsonl").write_text("{}\n")
        inputs = r.sync(self.root,write=False)["manifest"]["files"]
        for file in map(Path, inputs):
            if file.is_relative_to(repo):
                dest = copy/file.relative_to(repo)
                dest.parent.mkdir(parents=True,exist_ok=True)
                shutil.copyfile(file,dest)
        with patch.object(r,"ROOT",copy,create=True):
            self.pass_checks()
            start = r.sync(self.root,write=False)
            self.assertEqual(start["status"],"pass")
            for name, invalid in (
                    ("Tools/KitTransfer/Blender/atlas_metrics.py",["component","surface"]),
                    ("Tools/KitTransfer/Blender/atlas_render.py",["component","surface"]),
                    ("Tools/KitTransfer/Blender/atlas_preflight.py",["component","surface"]),
                    ("Tools/KitTransfer/Blender/atlas_stage.py",["component","surface"]),
                    ("Assets/Resources/RidgeLod.json",["component","surface"]),
                    ("Tools/Atlas/inspection/observations.py",["surface"]),
                    ("Tools/Atlas/motion/envelope.py",["motion"]),
                    ("Tools/Atlas/atlas_cli.py",["component","motion","surface"]),
                    ("Assets/Core/FormationSlots.cs",[])):
                with self.subTest(changed=name):
                    target=copy/"Crossing"/name
                    target.parent.mkdir(parents=True,exist_ok=True)
                    if not target.exists():
                        shutil.copyfile(repo/"Crossing"/name,target)
                    content=target.read_bytes()
                    target.write_bytes(content+b"\n")
                    updated=r.sync(self.root,write=False)
                    self.assertEqual(updated["run"],invalid+(["complete_review","unity"] if invalid else []))
                    if invalid:
                        with self.assertRaisesRegex(ValueError,"revision changed"):
                            r.record_result(self.root,invalid[0],"pass",["capture"],"late",start["revision"])
                    target.write_bytes(content)
                    self.assertEqual(r.sync(self.root,write=False)["status"],"pass")
            # observations.audit consumes this adjacent plan only if present.
            (self.root/"atlas-plan.json").write_text('{"cases":[]}')
            self.assertEqual(r.sync(self.root,write=False)["run"],["surface","complete_review","unity"])

    def test_registered_region_images_and_bound_rig_are_inputs(self):
        recipes=dict(component=dict(type="regions",config="views.json"),
                     motion=dict(type="bounds",geometry="near",trace="far"))
        (self.root/"commands.json").write_text(json.dumps(dict(checks=recipes)))
        for key in ("image","silhouette","absent"):
            (self.root/(key+".bin")).write_bytes(b"registered")
        (self.root/"views.json").write_text(json.dumps(dict(frames={
            "near":dict(image="image.bin",silhouette="silhouette.bin",absent="absent.bin")})))
        self.pass_checks()
        files=r.sync(self.root,write=False)["manifest"]["files"]
        for name in ("heavy_rig_check.py","heavy_motion.py","vertex_channels.py","WalkerPose.hlsl",
                     "CrossingWalker.shader","RidgeCompany.cs","RidgeMotion.cs","RidgeLod.json"):
            self.assertIn(name,{Path(p).name for p in files})
        for key in ("image","silhouette","absent"):
            item=self.root/(key+".bin")
            item.write_bytes(b"replacement")
            self.assertEqual(r.sync(self.root,write=False)["run"],["component","complete_review","unity"])
            item.write_bytes(b"registered")

    def test_region_trace_uses_only_registered_shots_and_cannot_escape_its_inputs(self):
        shot=dict(asset="A",name="play-auto",image="visible",absent="control")
        trace=self.root/"atlas-frames.jsonl"
        (self.root/"views.json").write_text(json.dumps(dict(asset="A",coverage="gameplay")))
        (self.root/"commands.json").write_text(json.dumps(dict(checks={"component":dict(
            type="regions",config="views.json",trace=trace.name)})))
        for name in ("visible","control","other"):
            (self.root/name).write_bytes(b"registered")
        trace.write_text(json.dumps(shot)+"\n"+json.dumps(dict(shot,name="close-auto",image="other")))
        self.pass_checks()
        (self.root/"other").write_bytes(b"different view")
        self.assertEqual(r.sync(self.root,write=False)["status"],"pass")
        (self.root/"control").write_bytes(b"changed control")
        self.assertEqual(r.sync(self.root,write=False)["run"],["component","complete_review","unity"])
        trace.write_text(json.dumps(dict(shot,image=str(Path(__file__).resolve()))))
        with self.assertRaisesRegex(ValueError,"undeclared"):
            r.sync(self.root,write=False)

    def test_motion_requires_the_actual_submissions_for_its_trace(self):
        with patch.object(sys,"path",[str(Path(__file__).resolve().parents[1]/"inspection"),*sys.path]):
            from observations import trajectories
        trace = self.root/"atlas-motion.jsonl"
        schedule = self.root/"atlas-submissions.jsonl"
        pose = [1,0,0,0, 0,1,0,0, 0,0,1,0]
        child = dict(path="trunk",outside=False,bounds=[-1,-1,-1,1,1,1],matrix=pose)
        trace.write_text(json.dumps(dict(frame=2,instance=1,kit="CU",matrix=pose,children=[child]))+"\n")
        checks = dict(motion=dict(type="motion",trace=trace.name,geometry="geometry"),
                      surface=dict(type="frames",trace="near",requires=["motion"]))
        (self.root/"commands.json").write_text(json.dumps(dict(checks=checks)))
        with self.assertRaisesRegex(ValueError,"atlas-submissions"):
            r.sync(self.root,write=False)
        schedule.write_text(json.dumps(dict(frame=2,instances=[1],planes=[1,0,0,4]*6))+"\n")
        valid = schedule.read_bytes()
        result = trajectories(trace)
        self.assertEqual(result["problems"],[])
        (self.root/"capture").write_text(json.dumps(result))
        self.pass_checks()
        current = r.sync(self.root,write=False)
        self.assertEqual(current["status"],"pass")
        schedule.write_bytes(valid.replace(b"[1]",b"[2]"))
        self.assertIn([(2,1),"unscheduled instance"],trajectories(trace)["problems"])
        self.assertEqual(r.sync(self.root,write=False)["run"],["motion","surface","complete_review","unity"])
        schedule.unlink()
        with self.assertRaisesRegex(ValueError,"atlas-submissions"):
            r.sync(self.root,write=False)
        schedule.write_bytes(valid)
        restored = r.sync(self.root,write=False)
        self.assertEqual(restored["revision"],current["revision"])
        self.assertEqual(restored["status"],"pass")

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
        camera=previous/"camera.json"
        camera.write_text("{}")
        (previous/"config.json").write_text("{}")
        incidental=previous/"render.log"
        incidental.write_text("trace")
        config=self.root/"config.json"
        config.write_text(json.dumps({"plate":str(self.root/"plate")}))
        commands=self.root/"commands.json"
        recipes={"component":{"type":"compare","previous":"old","config":config.name,"tools":["measure"]},
                 "surface":{"type":"material","config":"near","files":["far"]}}
        commands.write_text(json.dumps({"checks":recipes}))
        with self.assertRaisesRegex(ValueError, "missing text for stage"):
            r.sync(self.root, write=False)
        recipes["component"]["stage"] = "near"
        (self.root/"helper.py").write_text("synthetic code")
        recipes["component"]["stage_code"] = ["helper.py"]
        commands.write_text(json.dumps({"checks":recipes}))
        self.pass_checks()
        initial = r.sync(self.root)
        self.assertEqual(initial["manifest"]["recipes"], recipes)
        policy = str(r.ROOT/"Crossing/Tools"/r.LOD_READER)
        self.assertEqual(initial["manifest"]["stage_inputs"]["component"], {
            str(self.root/"near"): initial["manifest"]["files"]["near"],
            str(self.root/"helper.py"): initial["manifest"]["files"]["helper.py"],
            policy: initial["manifest"]["files"][policy],
        })
        (self.root/"helper.py").write_text("changed synthetic code")
        self.assertEqual(r.sync(self.root)["run"], ["component","complete_review","unity"])
        (self.root/"helper.py").write_text("synthetic code")
        incidental.unlink()
        self.assertEqual(r.sync(self.root)["run"],[])
        camera.write_text('{"target":[0,0,0]}')
        self.assertEqual(r.sync(self.root)["run"],["component","complete_review","unity"])
        camera.write_text("{}")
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
