"""Run with Crossing/Tools/python.sh --atlas Crossing/Tools/Atlas/test_cli.py. No real engine launches."""
from contextlib import ExitStack, nullcontext
import json
import os
from pathlib import Path
import runpy
import shutil
import shlex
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
        self.calls = self.enterContext(patch.object(cli['isolation'], "command", side_effect=self.execute))
        self.admit = self.enterContext(patch.object(cli['isolation'], "slot", side_effect=lambda *a, **kw: nullcontext()))
        self.enterContext(patch.object(cli['submissions'], "width", side_effect=lambda requested,*_: requested or 4))
        self.submit = self.enterContext(patch.object(cli['submissions'], "completed",
            side_effect=lambda fn, items, width: enumerate(map(fn,items))))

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

    def test_documented_dock_commands_are_read_only(self):
        doc = Path(__file__).with_name("README.md").read_text().splitlines()
        self.checks["component"]["type"] = "compare"
        self.save()
        for line in ('"$A" state CU-N01', '"$A" plan CU-N01 --dry-run', '"$A" compare CU-N01 --dry-run'):
            self.assertIn(line, doc)
            _, action, name, *args = shlex.split(line)
            self.assertEqual(name, self.root.name)
            result = self.invoke(action,*args)
            self.assertEqual(result["status"], "hold")
            if action == "compare":
                self.assertEqual(result["results"], [{"action":"planned","check":"component"}])
        for name in ("state.json", "history.jsonl", "runs"):
            self.assertFalse((self.root/name).exists())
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

    def test_exact_unity_groups(self):
        check = cli["check_unity_groups"]
        # Supplemental controls are explicitly selected. The driver's order
        # differs from the filter order for the four-group assembly fixture.
        spec = dict(groups="Wharf1,FerryTrip1,Harvest0,PatrolFX")
        labels = ("Wharf1", "Harvest0", "FerryTrip1", "PatrolFX")
        lines = [prefix+label for label in labels for prefix in ("ENTER ", "CHECK-PASS ")]
        done = ["PASS siting driver 469 frames Apple", "done spectator"]
        self.assertEqual(check(spec, lines+done), 469)
        for invalid in ([], lines, lines[2:]+done, lines[:2]+lines+done,
                        lines+["ENTER Other", "CHECK-PASS Other"]+done,
                        ["ENTER Other", "CHECK-PASS Other"]+lines[2:]+done,
                        lines[:2]+lines[1:]+done, lines[:-1]+done,
                        lines[:1]+["CHECK-PASS Harvest0"]+lines[2:]+done,
                        lines+["CHECK-FAILED PatrolFX"]+done,
                        lines+done+["CHECK-PASS PatrolFX"], lines+done+done,
                        lines+["PASS siting driver 0 frames"], lines+done+["Shader error"]):
            with self.subTest(invalid=invalid), self.assertRaises(ValueError):
                check(spec, invalid)

    def test_group_contract_before_launch(self):
        for labels in (None, "", "Market,", "Market, Market", "Market,Market"):
            self.checks["surface"] = dict(type="materials", player="basis", groups=labels)
            self.save()
            with self.subTest(labels=labels), self.assertRaisesRegex(ValueError, "groups"):
                cli["main"](self.options("verify","--check","surface"))
        self.calls.assert_not_called()

    def test_group_hold_stops_analysis_and_invalidates_reuse(self):
        def capture(root, spec, output):
            (output/"metal.log").write_text("ENTER Market\nCHECK-PASS Market\n"
                                           "CHECK-PASS Market\nPASS siting driver 5 frames\n")
            yield ["frames"]
            self.fail("Unexpected analysis of duplicate result")

        with patch.dict(cli["run"].__globals__, jobs=capture):
            for kind in cli["revisions"].UNITY_RECIPES:
                self.checks["surface"] = dict(type=kind, player="basis", groups="Market")
                self.save()
                report, code = cli["main"](self.options("verify","--check","surface"))
                self.assertEqual(code, 1)
                self.assertIn("unexpected result", report["results"][0]["error"])
                self.assertEqual(report["states"]["surface"], "hold")
                self.assertNotIn("surface",report["reuse"])

    def test_retained_capture_uses_original_journal_and_no_player(self):
        archive = self.cases/"prior"/self.root.name
        shutil.copytree(self.root, archive)
        run = archive/"runs/fixture"
        (run/"output").mkdir(parents=True)
        log = run/"output/metal.log"
        log.write_text("ENTER Market\nCHECK-PASS Market\nPASS siting driver 4 frames\n")
        cli["revisions"].record_result(archive,"surface","pass",["runs/fixture/output/metal.log"],"capture")
        event = ledger.history(archive)[-1]["hash"]
        self.checks["surface"] = spec = dict(type="retained", capture=str(run),
                groups="Market", event=event, assembly="basis")
        self.save()
        def offline(cmd,**kwargs):
            self.assertEqual(Path(cmd[2]).name, "assembly_check.py")
            self.assertEqual(Path(cmd[3]), run.resolve()/"output")
            kwargs["stdout"].write("analyzed\n")
        self.calls.side_effect = offline
        first = self.invoke("validate","--check","surface")
        self.assertEqual(first["results"][0]["scope"], "retained capture only")
        self.assertEqual(first["results"][0]["driver_frames"], 4)
        self.assertEqual(self.invoke("validate","--check","surface")["results"][0]["action"], "reuse")
        spec["event"] = "wrong"
        self.save()
        with self.assertRaisesRegex(ValueError, "capture event"):
            self.invoke("validate","--check","surface")
        spec["event"] = event
        self.save()
        log.write_text(log.read_text().replace("4 frames","5 frames"))
        with self.assertRaisesRegex(ValueError, "differs from the original capture"):
            self.invoke("validate","--check","surface")
        self.calls.assert_called_once()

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

    def test_execution_timeout_holds_prerequisite_and_recovers(self):
        def stall(cmd, **kwargs):
            self.assertEqual(kwargs['timeout'], 2.5)
            kwargs['stdout'].write('partial output\n')
            raise subprocess.TimeoutExpired(cmd, kwargs['timeout'])

        for spec in (self.checks['component'], dict(type='frames', trace='basis')):
            with self.subTest(kind=spec['type']):
                self.checks['component'] = spec
                self.save()
                self.calls.side_effect = stall
                report, code = cli['main'](self.options('verify','--check','motion','--timeout','2.5'))
                self.assertEqual(code, 1)
                self.assertEqual(report['states']['component'], 'hold')
                self.assertEqual(report['unstarted'], ['motion'])
                self.assertNotIn('component', report['reuse'])
                row, = report['results']
                self.assertIn('timed out after 2.5s', row['error'])
                self.assertIn('--changed', row['error'])
                self.assertIn(row['error'], Path(row['logs'][0]).read_text())
                self.calls.side_effect = self.execute
                retry = self.invoke('verify','--check','motion','--changed','--timeout','7200')
                self.assertEqual([r['action'] for r in retry['results']], ['run','run'])
                self.assertEqual(self.calls.call_args.kwargs['timeout'], 7200)
                saved = self.invoke('verify','--check','motion','--changed')
                self.assertEqual([r['action'] for r in saved['results']], ['reuse','reuse'])

    def test_invalid_command_timeout(self):
        for value in ('0','-1','nan','inf','86401'):
            with self.subTest(timeout=value), patch.object(sys,'stderr'), self.assertRaises(SystemExit):
                self.options('verify','--timeout',value)
        self.calls.assert_not_called()

    def test_ready_checks_reverse_completion_and_forced_prerequisite(self):
        batches = []
        def reverse(fn, tasks, width):
            batches.append([task[1] for task in tasks])
            self.assertEqual(width,len(tasks))
            for i in reversed(range(width)):
                yield i,fn(tasks[i])
        self.submit.side_effect = reverse
        for flag in ('--changed','--force'):
            batches.clear()
            report = self.invoke('verify',flag)
            self.assertEqual(batches,[['surface','component'],['motion']])
            self.assertEqual([r['check'] for r in report['results']],['surface','component','motion'])
            self.assertEqual(len({r['folder'] for r in report['results']}),3)
        self.assertEqual([c.args[0] for c in self.admit.call_args_list],['light']*4)
        self.assertEqual(len({c.kwargs['project'] for c in self.admit.call_args_list}),4)
        batches.clear()
        self.invoke('verify','--force','--jobs','1')
        self.assertEqual(batches,[['surface'],['component'],['motion']])

    def test_one_engine_slot_and_multiple_case_journals(self):
        second = self.cases/'FS-N12'
        shutil.copytree(self.root,second)
        c = json.loads((second/'contract.json').read_text())
        c['asset'] = second.name
        (second/'contract.json').write_text(json.dumps(c))
        report = self.invoke('verify',second.name)
        self.assertEqual([r['asset'] for r in report['assets']],[self.root.name, second.name])
        for case in (self.root,second):
            history = ledger.history(case)
            self.assertTrue(all(row['asset']==case.name for row in history))
            self.assertCountEqual([r['event']['check'] for r in history if r['event']['kind']=='check'],self.checks)
        groups = [call.args[1] for call in self.submit.call_args_list]
        self.assertEqual(len({task[0] for task in groups[0]}),2)
        self.assertTrue(all(sum(cli['resource'](task[2])!='light' for task in group)<=1 for group in groups))
        with patch("evidence.usage.report",return_value={"count":1}) as usage:
            report = self.invoke('verify',second.name,'--usage-map','private.json')
            usage.assert_called_once_with(Path('private.json'))
            self.assertEqual(report['usage'],{"count":1})
            self.assertFalse(any('usage' in row for row in report['assets']))
        with self.assertRaisesRegex(ValueError,'Duplicate asset'):
            self.invoke('verify',self.root.name)
        with ExitStack() as stack:
            cli['prepare'](self.options('verify'),self.root.name,stack)
            with self.assertRaisesRegex(ValueError,'in use'):
                self.invoke('verify')

    def test_abort_reuses_only_completed_proof(self):
        def interrupt(fn,tasks,width):
            yield 0,fn(tasks[0])
            raise KeyboardInterrupt
        normal = self.submit.side_effect
        self.submit.side_effect = interrupt
        with self.assertRaises(KeyboardInterrupt):
            self.invoke('verify')
        self.submit.side_effect = normal
        report = self.invoke('verify')
        self.assertEqual([r['action'] for r in report['results']],['reuse','run','run'])
        self.assertEqual(self.calls.call_count,3)

    def test_hold_stops_expansion_even_after_previous_pass(self):
        self.invoke('verify')
        def fail_engine(cmd,**kwargs):
            if '--mesh' in cmd:
                raise subprocess.CalledProcessError(17,cmd)
            return self.execute(cmd,**kwargs)
        self.calls.side_effect = fail_engine
        report,code = cli['main'](self.options('verify','--force'))
        self.assertEqual(code,1)
        self.assertEqual([r['check'] for r in report['results']],['surface','component'])
        self.assertEqual(report['unstarted'],['motion'])
        self.assertEqual(report['states']['motion'],'blocked')
        self.assertEqual(report['states']['component'],'hold')
        self.assertEqual(report['states']['surface'],'pass')

    def test_reject_missing_duplicate_and_substituted_completion(self):
        def break_inventory(fn,tasks,width):
            if mode=='missing':
                return
            result=fn(tasks[0])
            if mode=='substituted':
                yield 1,result
            else:
                yield 0,result
                yield 0,result
        self.submit.side_effect = break_inventory
        for mode in ('missing','substituted','duplicate'):
            with self.subTest(mode=mode), self.assertRaisesRegex(ValueError,'Incomplete|Unexpected'):
                self.invoke('verify','--force')
            self.assertNotIn('motion',self.invoke('inspect')['reuse'])

    def test_changed_input_during_submission_refuses_journal_entry(self):
        def change(fn,tasks,width):
            result=fn(tasks[0])
            (self.root/'trace').write_text('changed')
            yield 0,result
        self.submit.side_effect = change
        with self.assertRaisesRegex(ValueError,'input revision changed'):
            self.invoke('verify')
        self.assertEqual(self.invoke('inspect')['reuse'],[])

    def test_lost_proof_before_final_report(self):
        def lose(fn,tasks,width):
            yield 0,fn(tasks[0])
            (tasks[0][-1]/'0.log').unlink()
        self.submit.side_effect = lose
        with self.assertRaisesRegex(ValueError,'no longer valid'):
            self.invoke('verify','--check','surface')

    def test_reject_shared_destination(self):
        (self.root/'runs').symlink_to(self.cases)
        with self.assertRaisesRegex(ValueError,'isolated writable case'):
            self.invoke('verify')
        self.calls.assert_not_called()


if __name__=="__main__":
    unittest.main()
