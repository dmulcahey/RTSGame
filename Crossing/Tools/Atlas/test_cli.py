"""Run with Crossing/Tools/python.sh --atlas Crossing/Tools/Atlas/test_cli.py. No real engine launches."""
import json
import os
from pathlib import Path
import runpy
import subprocess
import sys
import tempfile
import unittest
from unittest.mock import patch


cli = runpy.run_path(str(Path(__file__).with_name("atlas_cli.py")))
ledger = cli["ledger"]


class AtlasCommands(unittest.TestCase):
    def setUp(self):
        scratch = tempfile.TemporaryDirectory()
        self.addCleanup(scratch.cleanup)
        self.cases = Path(scratch.name)
        self.root = self.cases/"CU-N01"
        ledger.init(self.root, self.root.name, "initial")
        contract = self.root/"contract.json"
        c = json.loads(contract.read_text())
        for field in ledger.TEXT:
            c[field] = c[field] or field
        for feature in c["features"]:
            feature.update(name=feature["class"],inspection="near",gameplay="far")
        for name in ledger.INPUTS:
            (self.root/name).write_text(name)
            c["inputs"][name] = [name]
        c["references"] = ["plate"]
        for name in ("plate","config","stage","trace","basis"):
            (self.root/name).write_text(name)
        contract.write_text(json.dumps(c))
        self.checks = {
            "component":dict(type="preflight",config="config",stage="stage",cost=10),
            "motion":dict(type="frames",trace="trace",requires=["component"],cost=3),
            "surface":dict(type="frames",trace="basis",cost=1),
        }
        self.save()
        self.wrapper = self.cases/"run-comparison.sh"
        self.wrapper.write_text("Do not run")
        env = patch.dict(os.environ,ATLAS_WRAPPER=str(self.wrapper),ATLAS_SLOT="test")
        env.start()
        self.addCleanup(env.stop)
        resolver = patch.object(cli["background"], "tool", side_effect=lambda operation, key: key)
        resolver.start()
        self.addCleanup(resolver.stop)
        guard = patch.object(subprocess,"run",side_effect=self.execute)
        self.calls = guard.start()
        self.addCleanup(guard.stop)

    def save(self):
        (self.root/"commands.json").write_text(json.dumps({"checks":self.checks}))

    def options(self, *args):
        with patch.object(sys,"argv",["atlas",args[0],self.root.name,"--cases",str(self.cases),*args[1:]]):
            return cli["arguments"]()

    def invoke(self,*args):
        result,code = cli["main"](self.options(*args))
        self.assertEqual(code,0,result)
        return result

    def execute(self,cmd,**kwargs):
        self.assertTrue(kwargs["check"])
        kwargs["stdout"].write("captured proof\n")
        if "--mesh" in cmd:
            self.assertEqual(cmd[:4],[str(self.wrapper.resolve()),"--mesh","test","run"])
            self.assertIn("--background",cmd)
            self.assertIn("--factory-startup",cmd)
            self.assertIn("--offline-mode",cmd)
            self.assertIn("--disable-autoexec",cmd)
            self.assertEqual(cmd[cmd.index("--python-exit-code")+1],"17")
            (Path(cmd[-2])/"preflight.json").write_text('{"status":"Pass"}')
        else:
            self.assertIn("frames",cmd)
        return subprocess.CompletedProcess(cmd,0)

    def test_ordered_read_only_plan(self):
        view = self.invoke("verify","--dry-run")
        self.assertEqual([x["check"] for x in view["results"]],["surface","component","motion"])
        subset = self.invoke("verify","--dry-run","--check","motion","--check","component")
        self.assertEqual([x["check"] for x in subset["results"]],["component","motion"])
        self.assertEqual(self.invoke("inspect")["asset"],self.root.name)
        self.assertEqual(self.invoke("review")["history"],[])
        self.assertFalse((self.root/"history.jsonl").exists())
        self.assertFalse((self.root/"runs").exists())
        self.calls.assert_not_called()

    def test_cycle_and_unlisted_adapter(self):
        self.checks["component"]["requires"]=["motion"]
        self.save()
        with self.assertRaises(ValueError):
            cli["main"](self.options("verify","--dry-run"))
        with self.assertRaises(ValueError):
            list(cli["jobs"](self.root,{"type":"shell","command":"forbidden"},self.cases))
        self.calls.assert_not_called()

    def test_engine_requires_isolated_lane(self):
        with patch.dict(os.environ,ATLAS_SLOT="../live"):
            with self.assertRaises(ValueError):
                list(cli["jobs"](self.root,self.checks["component"],self.cases))
        self.calls.assert_not_called()

    def test_preflight_does_not_inherit_user_scripts(self):
        with patch.dict(os.environ, PYTHONPATH="host-site", BLENDER_USER_SCRIPTS="live"):
            job = cli["jobs"](self.root, self.checks["component"], self.cases)
            try:
                cmd = next(job)
                for key in ("PYTHONPATH", "BLENDER_USER_SCRIPTS"):
                    self.assertEqual(cmd[cmd.index(key)-1], "-u")
                home = Path(next(x.split("=", 1)[1] for x in cmd if x.startswith("HOME=")))
                self.assertTrue(home.is_dir())
                self.assertIn("BLENDER_USER_RESOURCES="+str(home), cmd)
                self.assertIn("PYTHONDONTWRITEBYTECODE=1", cmd)
                self.assertEqual(cmd[cmd.index("--python")+1], str(Path(__file__).with_name("preflight.py").resolve()))
            finally:
                job.close()
            self.assertFalse(home.exists())
        self.calls.assert_not_called()

    def test_reuse_stale_proof_and_input_change(self):
        first = self.invoke("verify","--changed")
        self.assertEqual(self.calls.call_count,3)
        self.assertEqual(first["status"],"hold")
        self.assertIn("complete_review",first["decisions"])
        repeat = self.invoke("verify","--changed")
        self.assertEqual(self.calls.call_count,3)
        self.assertEqual([x["folder"] for x in repeat["results"]],[x["folder"] for x in first["results"]])
        self.assertTrue(all(x["action"]=="reuse" for x in repeat["results"]))
        (self.root/"basis").write_text("changed")
        changed = self.invoke("verify","--changed")
        self.assertEqual([x["check"] for x in changed["results"] if x["action"]=="run"],["surface"])
        (Path(changed["results"][0]["folder"])/"0.log").write_text("stale")
        stale = self.invoke("verify","--dry-run")
        self.assertEqual(stale["results"][0]["action"],"planned")
        self.assertEqual(self.calls.call_count,4)

    def test_missing_prerequisite_proof(self):
        first = self.invoke("verify","--check","motion")
        receipt = Path(first["results"][0]["folder"])/"0.log"
        receipt.write_text("invalidated")
        plan = self.invoke("verify","--dry-run","--check","motion")
        self.assertEqual(plan["states"]["component"],"stale")
        self.assertEqual(plan["states"]["motion"],"blocked")
        self.assertEqual([x["action"] for x in plan["results"]],["planned","planned"])

    def test_failed_dependency_stops_execution(self):
        self.calls.side_effect = subprocess.CalledProcessError(17,["engine"])
        report,code = cli["main"](self.options("verify","--check","motion"))
        self.assertEqual(code,1)
        self.assertEqual(self.calls.call_count,1)
        self.assertEqual(report["states"]["component"],"hold")
        self.assertEqual(report["states"]["motion"],"missing")
        self.assertIn("unity",report["run"])


if __name__=="__main__":
    unittest.main()
