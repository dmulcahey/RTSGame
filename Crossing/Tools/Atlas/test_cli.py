"""Run with Crossing/Tools/python.sh --atlas Crossing/Tools/Atlas/test_cli.py. No real engine launches."""
from contextlib import ExitStack, nullcontext
import hashlib
import json
import os
from pathlib import Path
import runpy
import shutil
import shlex
import subprocess
import sys
import tempfile
from types import ModuleType, SimpleNamespace
import unittest
from unittest.mock import Mock, patch


cli = runpy.run_path(str(Path(__file__).with_name("atlas_cli.py")))
ledger = cli["ledger"]


class AtlasCommands(unittest.TestCase):
    def setUp(self):
        scratch = tempfile.TemporaryDirectory()
        self.addCleanup(scratch.cleanup)
        self.cases = Path(scratch.name).resolve()
        self.enterContext(patch.dict(cli['player_path'].__globals__, PLAYER_ROOT=self.cases))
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
        for name in ("plate","stage","trace","basis"):
            (self.root/name).write_text(name)
        self.config = dict(asset=self.root.name, plate=str(self.root/"plate"))
        (self.root/"config").write_text(json.dumps(self.config))
        contract.write_text(json.dumps(c))
        self.checks = {
            "component":dict(type="preflight",config="config",stage="stage",cost=10),
            "motion":dict(type="frames",trace="trace",requires=["component"],cost=3),
            "surface":dict(type="frames",trace="basis",cost=1),
        }
        self.save()
        self.wrapper = self.cases/"benchmark/run-comparison.sh"
        self.wrapper.parent.mkdir()
        self.wrapper.write_text("Do not run")
        self.wrapper.chmod(0o700)
        for lane in ("test", "other"):
            (self.cases/lane/"Crossing").mkdir(parents=True)
        env = patch.dict(os.environ,ATLAS_WRAPPER=str(self.wrapper),ATLAS_SLOT="test",ATLAS_PLAYER="")
        env.start()
        self.addCleanup(env.stop)
        resolver = patch.object(cli["background"], "tool", side_effect=lambda operation, key: key)
        resolver.start()
        self.addCleanup(resolver.stop)
        self.calls = self.enterContext(patch.object(cli['isolation'], "command", side_effect=self.execute))
        self.admit = self.enterContext(patch.object(cli['isolation'], "slot", side_effect=lambda *a, **kw: nullcontext()))
        self.enterContext(patch.object(cli['submissions'], "width", side_effect=lambda requested,*_: requested or 4))
        # Run mocked engine commands in-process unless exercising an explicit completion order.
        completed = cli['submissions'].completed
        self.submit = self.enterContext(patch.object(cli['submissions'], "completed",
            side_effect=lambda fn, ready, width: completed(fn, ready, 1)))

    def another_case(self):
        second = self.cases/'FS-N12'
        shutil.copytree(self.root,second)
        c = json.loads((second/'contract.json').read_text())
        c['asset'] = second.name
        (second/'contract.json').write_text(json.dumps(c))
        return second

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
        (kwargs["cwd"]/"incidental.log").write_text("diagnostic only")
        if "--mesh" in cmd:
            self.assertEqual(cmd[:4],[str(self.wrapper.resolve()),"--mesh",kwargs["env"]["ATLAS_SLOT"],"run"])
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

    def test_undeclared_level_rejected_before_engine_launch(self):
        for kind in ("compare", "preflight"):
            for value in (True, -1, "0", cli["levels"].read().maximum):
                with self.subTest(kind=kind, lod=value), self.assertRaisesRegex(ValueError, "LOD comparison"):
                    list(cli["jobs"](self.root, dict(type=kind, lod=value), self.cases))
        self.calls.assert_not_called()

    def test_documented_dock_commands_are_read_only(self):
        doc = Path(__file__).with_name("README.md").read_text().splitlines()
        self.checks["component"]["type"] = "compare"
        self.save()
        # Parse the documented invocation itself. Never let a missing --cases
        # option select the writer's real review branch. No shell is executed.
        for action in ("state", "plan", "compare"):
            prefix = f'"$A" {action} {self.root.name}'
            lines = [line for line in doc if line.startswith(prefix)]
            self.assertEqual(len(lines), 1, prefix)
            command, guard, failure = lines[0].partition(" || ")
            self.assertEqual((guard, failure), (" || ", "exit 1"))
            program, *args = shlex.split(command)
            self.assertEqual(program, "$A")
            branch = "${branch:?set an owned root}"
            self.assertEqual(args[2:4], ["--cases", branch])
            args[3] = str(self.cases)
            with patch.object(sys, "argv", ["atlas", *args]):
                opts = cli["arguments"]()
            self.assertEqual(opts.cases, self.cases)
            self.assertEqual(opts.ids, [self.root.name])
            self.assertEqual(opts.dry_run, action != "state")
            result, code = cli["main"](opts)
            self.assertEqual(code, 0, result)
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
            with self.assertRaisesRegex(ValueError, "isolated run-comparison"):
                self.invoke("preflight")
        self.calls.assert_not_called()

    def test_invalid_slot_fails_before_other_submissions(self):
        second = self.another_case()
        (self.cases/'link').symlink_to(self.cases/'test')
        (self.cases/'linked').mkdir()
        (self.cases/'linked/Crossing').symlink_to(self.cases/'test/Crossing')
        (self.cases/'other/Crossing/Library').symlink_to(self.cases/'test/Crossing')
        for pair in ('FS-N12', 'FS-N12=../test', 'FS-N12=missing', 'FS-N12=link',
                     'FS-N12=linked', 'FS-N12=other', 'ZZ-N01=test', 'CU-N01=test'):
            with self.subTest(slot=pair), self.assertRaisesRegex(ValueError, 'slot'):
                self.invoke('verify', second.name, '--slot', 'CU-N01=test', '--slot', pair)
        self.submit.assert_not_called()
        self.assertFalse((self.root/'runs').exists())
        self.assertFalse((second/'runs').exists())

    def test_parallel_slots_are_bound_per_case(self):
        second = self.another_case()
        serial = self.submit.side_effect
        def concurrent(fn, ready, width):
            a, b = ready(), ready()
            self.assertIsNone(ready())
            self.assertEqual(width, 2)
            yield 1, fn(b)
            yield 0, fn(a)
        self.submit.side_effect = concurrent
        report = self.invoke('preflight', second.name, '--slot', 'FS-N12=other', '--jobs', '2', '--full')
        self.assertEqual([r['results'][0]['commands'][0][2] for r in report['assets']], ['test','other'])
        self.assertEqual(os.environ['ATLAS_SLOT'], 'test')
        self.assertEqual(self.calls.call_count, 2)
        self.submit.side_effect = serial
        with patch.dict(os.environ, ATLAS_SLOT=''):
            # An intact proof needs no new slot or engine.
            saved = self.invoke('preflight', second.name, '--changed')
        self.assertEqual([r['results'][0]['action'] for r in saved['assets']], ['reuse','reuse'])
        self.assertEqual(self.calls.call_count, 2)

    def test_shared_player_serializes_across_slots_and_gets_private_homes(self):
        self.checks['surface'] = dict(type='inspection', groups='Market', player='basis')
        (self.root/'basis').chmod(0o700)
        self.save()
        second = self.another_case()
        (second/'basis').unlink()
        (second/'basis').hardlink_to(self.root/'basis')
        def shared(fn, ready, width):
            first = ready()
            self.assertIsNone(ready())
            yield 0, fn(first)
            yield 1, fn(ready())
        homes = []
        def capture(cmd, **kwargs):
            self.assertEqual(cmd[:6], [str(self.wrapper.resolve()), '--mesh',
                kwargs['env']['ATLAS_SLOT'], 'run', '--resource', 'player'])
            home = Path(next(x for x in cmd if x.startswith('HOME=')).split('=', 1)[1])
            self.assertTrue(home.is_dir() and home.parent == kwargs['cwd'])
            self.assertIn('CFFIXED_USER_HOME='+str(home), cmd)
            self.assertIn('TMPDIR='+str(home)+'/', cmd)
            guard = cmd.index('owned-player')
            self.assertEqual(cmd[guard-3:guard],
                             [sys.executable, '-B', str(cli['ROOT']/'benchmark/isolation.py')])
            self.assertLess(cmd.index('HOME='+str(home)), guard)
            self.assertEqual(cmd[guard+2], '-batchmode')
            self.assertEqual(cmd[cmd.index('ATLAS_INSPECTION')-1], '-u')
            homes.append(home)
            Path(cmd[-1]).write_text("ENTER Market\nCHECK-PASS Market\nPASS siting driver 5 frames\n")
        self.submit.side_effect = shared
        self.calls.side_effect = capture
        with patch.dict(os.environ, ATLAS_INSPECTION='unrelated'):
            self.invoke('preview', second.name, '--slot', 'FS-N12=other')
        self.assertEqual(len(set(homes)), 2)
        self.assertFalse(any(h.exists() for h in homes))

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
        (self.root/'basis').chmod(0o700)
        def capture(root, spec, output, slot):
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
        cases = [{"asset": "CU-N01", "name": "close-auto"}]
        (self.root/"basis").write_text(json.dumps({"cases": cases}))
        inputs = ["metal.log", "atlas-plan.json", "atlas-frames.jsonl", "atlas-motion.jsonl",
                  "atlas-submissions.jsonl", "CU-N01-close-auto.png", "CU-N01-close-auto-absent.png"]
        for filename in inputs[1:]:
            (run/"output"/filename).write_text(filename)
        extra = run/"0.log"
        extra.write_text("diagnostic only")
        proof = [str((run/"output"/filename).relative_to(archive)) for filename in inputs]
        cli["revisions"].record_result(archive,"surface","pass",[*proof,"runs/fixture/0.log"],"capture")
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
        extra.unlink()
        self.assertEqual(self.invoke("validate","--check","surface")["results"][0]["action"], "reuse")
        added = {"asset": "CU-N01", "name": "other"}
        for name in ("CU-N01-other.png", "CU-N01-other-absent.png"):
            (run/"output"/name).write_text("unbound")
        (self.root/"basis").write_text(json.dumps({"cases": [*cases, added]}))
        with self.assertRaisesRegex(ValueError, "unbound analyzer inputs"):
            self.invoke("validate","--check","surface")
        (self.root/"basis").write_text(json.dumps({"cases": cases}))
        target = run/"output/CU-N01-close-auto.png"
        target.write_text("changed consumed frame")
        with self.assertRaisesRegex(ValueError, "differs from the original capture"):
            self.invoke("validate","--check","surface")
        target.write_text(target.name)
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
            manifest = cli["revisions"].sync(self.root, write=False)["manifest"]
            spec = dict(self.checks["component"], stage_inputs=manifest["stage_inputs"]["component"])
            job = cli["jobs"](self.root, spec, self.cases)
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

    def test_blender_launch_suppresses_bytecode_when_python_ignores_environment(self):
        stage = self.cases / 'test_stage.py'
        stage.write_text('VALUE = 7\n')
        probe = (
            'import sys; sys.path.insert(0, sys.argv[1]); '
            'import test_stage; assert test_stage.VALUE == 7'
        )
        env = dict(os.environ, PYTHONDONTWRITEBYTECODE='1')
        for driver in (cli['HERE'] / 'preflight.py', cli['BLENDER'] / 'atlas_render.py'):
            with self.subTest(driver=driver.name), cli['background'].command(driver) as cmd:
                self.assertIn('--python-expr', cmd)
                option = cmd.index('--python-expr')
                self.assertLess(cmd.index('--python-exit-code'), option)
                self.assertLess(option, cmd.index('--python'))
                self.assertNotIn('--python-use-system-env', cmd)
                subprocess.run([sys.executable, '-I', '-c', cmd[option + 1] + '; ' + probe,
                                str(self.cases)], env=env, check=True)
                self.assertFalse((self.cases / '__pycache__').exists())
        subprocess.run([sys.executable, '-I', '-c', probe, str(self.cases)], env=env, check=True)
        self.assertTrue(any((self.cases / '__pycache__').glob('test_stage.*.pyc')))

    def test_stage_readers_execute_only_the_planned_bytes(self):
        stage = self.root/'stage'
        witness = self.root/'callback.txt'
        entered = self.root/'stage-entered.txt'
        sibling = self.root/'fixture_atlas_sibling.py'
        nested_source = b"TOKEN = 'fixture sibling'\n"
        sibling.write_bytes(nested_source)
        source = (
            "from pathlib import Path\nfrom atlas_stage import load_stage_code\n"
            "def stage(root, asset, lod):\n"
            f"    assert (str(root), asset, lod) == ({str(cli['ROOT'])!r}, {self.root.name!r}, 0)\n"
            f"    Path({str(entered)!r}).write_text('entered')\n"
            f"    token = load_stage_code(Path(__file__).with_name({sibling.name!r}))['TOKEN']\n"
            f"    Path({str(witness)!r}).write_text(token + ' at ' + __file__)\n"
        ).encode()
        replacement = source.replace(b"at '", b"substituted '")
        self.assertNotEqual(replacement, source)
        stage.write_bytes(source)
        surface = self.checks["component"]
        ordinary = self.root/'ordinary.py'
        ordinary.write_text("raise AssertionError('ordinary data is not stage code')\n")
        surface["files"] = [ordinary.name]
        unused = self.root/'unused_stage.py'
        unused.write_text("raise AssertionError('unused dependency executed')\n")
        surface["stage_code"] = [sibling.name, str(unused)]
        collected = []
        reset = Mock()
        bpy = ModuleType("bpy")
        bpy.ops = SimpleNamespace(wm=SimpleNamespace(read_factory_settings=reset))
        bpy.context = SimpleNamespace(scene=SimpleNamespace(objects=[]))
        modules = {name:ModuleType(name) for name in ("bpy_extras", "bpy_extras.object_utils", "mathutils")}
        modules["bpy_extras.object_utils"].world_to_camera_view = object()
        modules["mathutils"].Vector = object()
        preflight = ModuleType("atlas_preflight")
        class FixtureGeometryBoundary(Exception):
            pass
        def observe(objects, config, out):
            collected.append((config["asset"], config["lod"], out))
            raise FixtureGeometryBoundary
        preflight.run = observe
        modules.update(bpy=bpy, atlas_preflight=preflight)

        for action in ("preflight","compare"):
            with self.subTest(action=action):
                surface["type"] = action
                self.save()
                state = cli["revisions"].sync(self.root, write=False)
                inputs = state["manifest"]["stage_inputs"]["component"]
                (self.root/(action+'-unrelated.py')).write_text("raise AssertionError('unrelated acquisition executed')\n")
                self.assertEqual(cli["revisions"].sync(self.root, write=False)["revision"], state["revision"])
                expected = inputs[str(stage)]
                self.assertEqual(inputs[str(sibling)], hashlib.sha256(nested_source).hexdigest())
                self.assertNotIn(str(ordinary), inputs)
                encoded = json.dumps(inputs)
                self.assertEqual(expected, hashlib.sha256(source).hexdigest())
                out = self.root/action
                out.mkdir()
                if action == "preflight":
                    script = Path(__file__).with_name("preflight.py")
                    args = ["--",encoded,str(self.root/"config"),str(stage),str(out),"0"]
                else:
                    script = cli["BLENDER"]/"atlas_render.py"
                    (out/"config.json").write_text(json.dumps(
                        dict(self.config, lod=0, stage_sha256=expected)))
                    (out/"camera.json").write_text("{}")
                    args = ["--",str(cli["ROOT"]),str(stage),str(out),encoded]
                with patch.dict(sys.modules, modules), patch.object(sys, "path", sys.path.copy()), \
                        patch.object(sys, "argv", [str(script), *args]):
                    stage.write_bytes(replacement)
                    with self.assertRaisesRegex(ValueError, "changed Atlas stage"):
                        runpy.run_path(str(script))
                    self.assertFalse(witness.exists())
                    self.assertFalse((out/"source-stage.py").exists())
                    stage.rename(out/"unavailable-stage")
                    with self.assertRaises(FileNotFoundError):
                        runpy.run_path(str(script))
                    self.assertFalse(witness.exists())
                    stage.write_bytes(source)
                    sibling.write_bytes(nested_source.replace(b'fixture sibling', b'changed sibling'))
                    with self.assertRaisesRegex(ValueError, "changed Atlas stage"):
                        runpy.run_path(str(script))
                    self.assertFalse(witness.exists())
                    sibling.rename(out/"unavailable-sibling")
                    with self.assertRaises(FileNotFoundError):
                        runpy.run_path(str(script))
                    self.assertFalse(witness.exists())
                    sibling.write_bytes(nested_source)
                    unused_source = unused.read_text()
                    unused.write_text("raise AssertionError('changed unused dependency executed')\n")
                    with self.assertRaisesRegex(ValueError, "changed Atlas stage"):
                        runpy.run_path(str(script))
                    unused.write_text(unused_source)
                    reset.assert_not_called()
                    self.assertFalse(entered.exists())
                    self.assertFalse((out/"source-stage.py").exists())

                    reset.side_effect = lambda *, use_empty: sibling.write_bytes(b"TOKEN = 'late drift'\n")
                    with self.assertRaisesRegex(ValueError, "changed Atlas stage"):
                        runpy.run_path(str(script))
                    reset.assert_called_once_with(use_empty=True)
                    self.assertTrue(entered.exists())
                    self.assertFalse(witness.exists())
                    entered.rename(out/"late-stage-entered.txt")
                    sibling.write_bytes(nested_source)
                    reset.reset_mock(side_effect=True)

                    with patch.object(sys, "argv", [json.dumps({str(stage): expected})
                            if arg == encoded else arg for arg in sys.argv]):
                        # Extraneous files are absent from the declared stage code map.
                        # The nested reader cannot use a file absent from this scope.
                        with self.assertRaisesRegex(ValueError, "Undeclared Atlas stage code"):
                            runpy.run_path(str(script))
                    reset.assert_called_once_with(use_empty=True)
                    self.assertTrue(entered.exists())
                    self.assertFalse(witness.exists())
                    entered.rename(out/"undeclared-stage-entered.txt")
                    reset.reset_mock()
                    with self.assertRaises(FixtureGeometryBoundary):
                        runpy.run_path(str(script))
                    reset.assert_called_once_with(use_empty=True)
                    reset.reset_mock()
                    self.assertEqual(witness.read_text(), f"fixture sibling at {stage}")
                    witness.rename(out/"callback.txt")
                    entered.rename(out/"valid-stage-entered.txt")
                    self.assertEqual(collected[-1], (self.root.name, 0, out))
                    if action == "compare":
                        self.assertEqual((out/"source-stage.py").read_bytes(), source)
        self.assertEqual(len(collected), 2)

    def test_geometry_hold_survives_inspection_but_not_stale_or_replaced_proof(self):
        self.checks["component"]["type"] = "compare"
        self.save()
        verdict = "Hold"
        def compare(cmd, **kwargs):
            out = Path(cmd[cmd.index("--lod")-1])
            out.mkdir()
            (out/"preflight.json").write_text(json.dumps({"status": verdict, "component_selectors": {"beam": {}}}))
            (out/"config.json").write_text(json.dumps({"components": {"beam": {}}}))
            for name in ("projected.json", "parts.json", "score.json", "camera.json", "clay.png", "mask.png",
                         "original.png", "index.html", "reverse.png", "front.png", "side.png", "plan.png",
                         "reference-mask.png", "exclusion-mask.png", "silhouette-diff.png", "landmark-offsets.png"):
                (out/name).write_text("proof")
            beam = out/"components/beam"
            beam.mkdir(parents=True)
            (beam/"measurements.json").write_text('{"candidate_source":"clay.png"}')
            for name in ("evaluated.json", "owners.raw", "reference.png", "candidate.png", "clay.png",
                         "mask.png", "neighbors.png", "overlay.png", "offsets.png", "section.png"):
                (beam/name).write_text("proof")
            (out/"components/index.html").write_text("review page")
            return subprocess.CompletedProcess(cmd, 0)
        self.calls.side_effect = compare
        result = self.invoke("compare")
        self.assertEqual(result["states"]["component"], "pass")
        for action in ("inspect", "review", "state", "plan"):
            snapshot = self.invoke(action)
            self.assertEqual(snapshot["geometry_holds"], ["component"])
            self.assertEqual(snapshot["geometry"], {"component":"Hold"})
            self.assertEqual(snapshot["status"], "hold")
        self.calls.assert_called_once()
        [original] = result["results"]
        self.assertEqual(original["missing_review_outputs"], [])
        folder = Path(original["folder"])
        removed = {"output/index.html", "output/components/index.html", "output/reverse.png"}
        archived = ledger.history(self.root)
        [comparison] = [row for row in archived if row["event"]["kind"] == "check"]
        self.assertTrue(removed.isdisjoint(original["evidence"]))
        self.assertTrue(removed.issubset(original["review_outputs"]))
        for filename in removed:
            (folder/filename).unlink()
        [reused] = self.invoke("compare", "--changed")["results"]
        self.assertEqual(reused["action"], "reuse")
        self.assertEqual(set(reused["missing_review_outputs"]), removed)
        self.calls.assert_called_once()
        self.assertEqual(ledger.history(self.root), archived)
        (self.root/"config").write_text(json.dumps(self.config | dict(lod=1)))
        self.assertNotIn("component", self.invoke("state")["geometry"])
        (self.root/"config").write_text(json.dumps(self.config))
        self.assertEqual(self.invoke("inspect")["geometry_holds"], ["component"])
        verdict = "Pass"
        self.invoke("compare", "--force")
        self.assertEqual(self.invoke("state")["geometry_holds"], [])
        self.assertEqual(self.invoke("inspect")["geometry"], {"component":"Pass"})

        verdict = 1
        malformed, code = cli["main"](self.options("compare", "--force"))
        self.assertEqual(code, 1)
        self.assertEqual(malformed["states"]["component"], "hold")
        self.assertIn("Invalid Atlas geometry verdict", malformed["results"][0]["error"])
        self.assertNotIn("component", malformed["reuse"])

        verdict = "Pass"
        run_evidence = cli["run_evidence"]

        replaced = False

        def replace_before_sealing(root, spec, folder):
            nonlocal replaced
            if not replaced:
                path = folder/"output/preflight.json"
                screen = json.loads(path.read_bytes())
                self.assertEqual(screen["status"], "Pass")
                screen["status"] = "Hold"
                path.write_text(json.dumps(screen))
                replaced = True
            return run_evidence(root, spec, folder)

        with patch.dict(cli["run"].__globals__, run_evidence=replace_before_sealing):
            swapped, code = cli["main"](self.options("compare", "--force"))
        self.assertTrue(replaced)
        self.assertEqual(code, 1)
        self.assertEqual(swapped["states"]["component"], "hold")
        self.assertIn("Atlas geometry verdict changed before sealing", swapped["results"][0]["error"])
        self.assertNotIn("component", swapped["geometry"])
        self.assertNotIn("component", swapped["reuse"])
        self.assertNotIn("component", self.invoke("state")["geometry"])

    def test_focus_cannot_promote_an_unreviewed_or_stale_revision(self):
        revision = self.invoke("state")["revision"]
        brief = self.root/"focus.json"
        note = dict(reviewed_revision=revision, visual_verdict="pass", review="absent.txt",
                    scope="command view only", confirmed=["upper frame"])
        brief.write_text(json.dumps(note))
        self.assertEqual(self.invoke("state")["visual_verdict"], "unverified")
        (self.root/"review.txt").write_text("Upper frame clearly visible at command distance")
        cli["revisions"].record_event(self.root, dict(kind="check", check="complete_review", status="pass",
            evidence=["review.txt"], reviewer="independent reader", note="command view only"), revision)
        self.assertEqual(self.invoke("state")["visual_verdict"], "unverified")
        brief.write_text(json.dumps(dict(note, review="review.txt")))
        reviewed = self.invoke("state")
        self.assertEqual(reviewed["visual_verdict"], "pass")
        self.assertEqual(reviewed["confirmed"], ["upper frame"])
        self.assertEqual(reviewed["status"], "hold")
        (self.root/"geometry").write_text("modified input")
        stale = self.invoke("state")
        self.assertEqual(stale["visual_verdict"], "unverified")
        self.assertEqual(stale["confirmed"], [])
        self.assertEqual(stale["recorded_visual_verdict"], "pass")
        self.assertEqual(stale["review_scope"], "command view only")
        self.assertEqual(stale["reviewed_revision"], revision)
        (self.root/"geometry").write_text("geometry")
        (self.root/"review.txt").write_text("substituted evidence")
        self.assertEqual(self.invoke("state")["visual_verdict"], "unverified")

    def test_reuse_stale_proof_and_input_change(self):
        first = self.invoke("verify","--changed")
        self.assertEqual(self.calls.call_count,3)
        self.assertEqual(first["status"],"hold")
        self.assertIn("complete_review",first["decisions"])
        for result in first["results"]:
            (Path(result["folder"])/"incidental.log").unlink()
        # The Blender console is diagnostics; the observations stdout is the actual verdict.
        (Path(first["results"][1]["folder"])/"0.log").unlink()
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
        proof = Path(first["results"][0]["folder"])/"output/preflight.json"
        proof.unlink()
        plan = self.invoke("verify","--dry-run","--check","motion")
        self.assertEqual(plan["states"]["component"],"stale")
        self.assertEqual(plan["states"]["motion"],"blocked")
        self.assertEqual([x["action"] for x in plan["results"]],["planned","planned"])

    def test_run_rejects_linked_proof_before_recording_a_pass(self):
        def substitute(cmd, **kwargs):
            verdict = kwargs["cwd"]/"output/preflight.json"
            outside = self.cases/"other.json"
            outside.write_text('{"status":"Pass"}')
            verdict.symlink_to(outside)

        self.calls.side_effect = substitute
        result, code = cli["main"](self.options("preflight"))
        self.assertEqual(code, 1)
        self.assertEqual(result["states"]["component"], "hold")
        self.assertIn("linked run evidence", result["results"][0]["error"])
        self.assertNotIn("component", result["reuse"])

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
        def reverse(fn, ready, width):
            self.assertEqual(width, 3)
            slow, parent = ready(), ready()
            self.assertEqual((slow[1],parent[1]), ('surface','component'))
            self.assertIsNone(ready())
            yield 1, fn(parent)
            child = ready()
            self.assertEqual(child[1], 'motion')
            self.assertIsNone(ready())
            yield 2, fn(child)
            yield 0, fn(slow)
        serial = self.submit.side_effect
        self.submit.side_effect = reverse
        for flag in ('--changed','--force'):
            report = self.invoke('verify',flag)
            self.assertEqual([r['check'] for r in report['results']],['surface','component','motion'])
            self.assertEqual(len({r['folder'] for r in report['results']}),3)
        self.assertEqual([c.args[0] for c in self.admit.call_args_list],['light']*4)
        self.assertEqual(len({c.kwargs['project'] for c in self.admit.call_args_list}),4)
        self.submit.side_effect = serial
        self.invoke('verify','--force','--jobs','1')
        self.assertEqual(self.submit.call_args.args[2], 1)

    def test_analyzer_inherits_the_active_lease(self):
        self.admit.side_effect = lambda *a, **kw: patch.dict(os.environ, MERIDIAN_OWNER='lease-owner')
        self.invoke('verify', '--check', 'surface')
        self.assertEqual(self.calls.call_args.kwargs['env']['MERIDIAN_OWNER'], 'lease-owner')
        self.assertEqual(self.submit.call_args.args[2], 1)

    def test_one_engine_slot_and_multiple_case_journals(self):
        second = self.another_case()
        def shared(fn, ready, width):
            surface, first, peer = ready(), ready(), ready()
            self.assertEqual([t[1] for t in (surface, first, peer)], ['surface', 'component', 'surface'])
            self.assertEqual(peer[0], second)
            self.assertIsNone(ready())  # The second engine cannot share the mutable project.
            yield 1, fn(first)
            child, other = ready(), ready()
            self.assertEqual([child[1], other[1]], ['motion', 'component'])
            yield 4, fn(other)
            yield 5, fn(ready())
            yield 3, fn(child)
            yield 0, fn(surface)
            yield 2, fn(peer)
        serial = self.submit.side_effect
        self.submit.side_effect = shared
        report = self.invoke('verify',second.name)
        self.submit.side_effect = serial
        self.assertEqual([r['asset'] for r in report['assets']],[self.root.name, second.name])
        for case in (self.root,second):
            history = ledger.history(case)
            self.assertTrue(all(row['asset']==case.name for row in history))
            self.assertCountEqual([r['event']['check'] for r in history if r['event']['kind']=='check'],self.checks)
        with self.assertRaisesRegex(ValueError,'Duplicate asset'):
            self.invoke('verify',self.root.name)
        with ExitStack() as stack:
            cli['prepare'](self.options('verify'),self.root.name,stack)
            with self.assertRaisesRegex(ValueError,'in use'):
                self.invoke('verify')

    def test_private_accounting_is_outside_the_asset_cli(self):
        # Reject obsolete inputs before opening user files or running a check.
        for args in (('usage',), ('verify', '--usage-map', 'private.json')):
            with self.subTest(args=args), patch.object(sys, 'stderr'), self.assertRaises(SystemExit) as caught:
                self.options(*args)
            self.assertEqual(caught.exception.code, 2)
        self.assertFalse((self.root/'history.jsonl').exists())
        self.calls.assert_not_called()

    def test_abort_reuses_only_completed_proof(self):
        def interrupt(fn,ready,width):
            yield 0,fn(ready())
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

    def test_hold_drains_only_inflight_and_retry_preserves_peer(self):
        self.checks['cost'] = dict(type='frames', trace='basis', cost=20)
        self.save()
        def fail_first(fn, ready, width):
            slow, engine = ready(), ready()
            with patch.object(cli['isolation'], 'command', side_effect=subprocess.CalledProcessError(17, ['engine'])):
                yield 1, fn(engine)
            self.assertIsNone(ready())
            yield 0, fn(slow)
            self.assertIsNone(ready())
        serial = self.submit.side_effect
        self.submit.side_effect = fail_first
        report, code = cli['main'](self.options('verify', '--jobs', '2'))
        self.assertEqual(code, 1)
        self.assertEqual(report['unstarted'], ['motion','cost'])
        self.assertEqual([r['status'] for r in report['results']], ['pass','hold'])
        self.submit.side_effect = serial
        retry = self.invoke('verify', '--changed')
        self.assertEqual([r['action'] for r in retry['results']], ['reuse','run','run','run'])
        self.assertEqual(retry['results'][0]['folder'], report['results'][0]['folder'])

    def test_reject_missing_duplicate_and_substituted_completion(self):
        def break_inventory(fn,ready,width):
            first, other = ready(), ready()
            if mode=='missing':
                return
            result=fn(first)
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
        def change(fn,ready,width):
            result=fn(ready())
            (self.root/'trace').write_text('changed')
            yield 0,result
        self.submit.side_effect = change
        with self.assertRaisesRegex(ValueError,'input revision changed'):
            self.invoke('verify')
        self.assertEqual(self.invoke('inspect')['reuse'],[])

    def test_worker_evidence_is_sealed_before_journal_recording(self):
        normal = self.submit.side_effect

        def replace_verdict(fn, ready, width):
            task = ready()
            result = fn(task)
            verdict = task[-1]/"output/preflight.json"
            self.assertEqual(result["evidence"]["output/preflight.json"],
                             hashlib.sha256(verdict.read_bytes()).hexdigest())
            self.assertEqual(result["status"], "pass")
            verdict.write_text('{"status":"Hold"}')
            yield 0, result

        self.submit.side_effect = replace_verdict
        with self.assertRaisesRegex(ValueError, "worker evidence changed before recording"):
            self.invoke("preflight")
        self.assertFalse(any(row["event"]["kind"] == "check" for row in ledger.history(self.root)))
        self.submit.side_effect = normal
        [valid] = self.invoke("preflight")["results"]
        [entry] = [row for row in ledger.history(self.root) if row["event"]["kind"] == "check"]
        self.assertEqual(entry["proof"][entry["event"]["run"]+"/output/preflight.json"],
                         valid["evidence"]["output/preflight.json"])
        self.assertEqual(self.invoke("preflight", "--changed")["results"][0]["action"], "reuse")

    def test_required_report_stays_bound(self):
        first = self.invoke("verify","--check","surface")
        folder = Path(first["results"][0]["folder"])
        (folder/"report.json").unlink()
        state = self.invoke("inspect")
        self.assertEqual(state["states"]["surface"], "stale")
        self.assertNotIn("surface", state["reuse"])

    def test_lost_proof_before_final_report(self):
        def lose(fn,ready,width):
            task = ready()
            yield 0,fn(task)
            (task[-1]/'0.log').unlink()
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
