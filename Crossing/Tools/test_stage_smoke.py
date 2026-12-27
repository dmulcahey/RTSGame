"""Negative controls for the package gate and offscreen completion. Never start a player."""
import json
import os
from pathlib import Path
import tempfile
import unittest
from unittest.mock import patch

import stage_smoke as smoke
from test_feature_evidence import BATCH

LOBBY = ("GfxDevice: creating device client; kGfxThreadingModeClientWorkerNativeJobs\n"+BATCH+
         "Fall physics scene released.\n")


class StageSmoke(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.bindings = smoke.player_native.Bindings()

    def test_dependencies(self):
        with tempfile.TemporaryDirectory() as tmp:
            host = Path(tmp) / "CrossingServer"
            with self.assertRaisesRegex(ValueError, "Missing executable helper"):
                smoke.dependencies(host, host, self.bindings)
            host.write_bytes(b"fixture")
            with self.assertRaisesRegex(ValueError, "Missing executable helper"):
                smoke.dependencies(host, host, self.bindings)
            host.chmod(0o700)
            exports = "\n".join("_"+name for name in self.bindings.imports)
            with patch.object(smoke.player_native.subprocess, "check_output", return_value=exports) as nm:
                smoke.dependencies(host, host, self.bindings)
                nm.assert_called_once_with(["/usr/bin/nm", "-gjU", str(host)], text=True)
                for name in self.bindings.imports:
                    nm.return_value = exports.replace("_"+name, "_Wrong"+name)
                    with self.subTest(name=name), self.assertRaisesRegex(ValueError, name):
                        smoke.dependencies(host, host, self.bindings)

    def test_completion(self):
        text = (LOBBY+
                "Stage smoke IL2CPP Metal NativeGraphicsJobs seed=1 board=A0001111 invalid=refused "
                "tick=32 damage=5 inputs=8 replay="+"A"*64+" retired=2 save=confirmed refusal=reported reads=revoked closed=combined\n"
                "Input System module state changed to: Shutdown.\n")
        result = smoke.results(text)
        self.assertEqual(result["damage"], 5)
        self.assertEqual(result["closed"], "combined")
        self.assertEqual((result["save"], result["refusal"], result["reads"]), ("confirmed", "reported", "revoked"))
        for original, changed in (("IL2CPP","other"), ("Metal","Null"), ("ClientWorkerNativeJobs","NonThreaded"),
                                  ("refused","accepted"), ("damage=5","damage=0"), ("retired=2","retired=1"),
                                  ("save=confirmed", "save=unknown"), ("refusal=reported", "refusal=lost"),
                                  ("closed=combined", "closed=lost"), ("reads=revoked", "reads=held"),
                                  ("Shutdown.","ShutdownInProgress."), ("tick=32","tick=0")):
            with self.subTest(field=original), self.assertRaises(ValueError):
                smoke.results(text.replace(original, changed))
        for tail in (text, "Leak Detected: native array\n", "InvalidOperationException: failure\n"):
            with self.assertRaises(ValueError):
                smoke.results(text+tail)

    def test_ordinary_lobby_releases_physics(self):
        # Match the actual failure during startup, including a later clean quit.
        log = LOBBY + "Input System module state changed to: Shutdown.\n"
        self.assertEqual(smoke.graphics(log), "NativeGraphicsJobs")
        for late in ("", "Unloading the last loaded scene (build index: -1), is not supported.",
                     "Fall physics scene unload refused.", "Fall physics scene still loaded.",
                     "Fall physics scene released."):
            invalid = log.replace("Fall physics scene released.", "") if not late else log+late+"\n"
            with self.subTest(late=late), self.assertRaisesRegex(ValueError, "was not retired"):
                smoke.graphics(invalid)

    def test_ordinary_menu_needs_real_bank_materials(self):
        # A valid signed build can ship the assets but skip the floor or
        # either scan on a default roll. Keep this independent of Watch.
        text = (LOBBY+
                "Stage menu draws=-7,1 repeated=False board=A0001111 v=22 width=790 "
                "relief=True pov=-1 rules=initial sky=Day quality=PC\n"
                "Stage landform acrossMm=700 alongMm=1020 shoreRiseMm=3250 dry=True approach=-200000,-389000\n"
                "Stage ground floor=True litter=True ballast=True shader=Crossing/ValleySurface\n"
                "Stage inspection patrol=13 seat=0 at=-201000,-32000\n"
                "Stage menu complete frames=541 tick=541 applied=2 replay="+"A"*64+"\n"
                "Input System module state changed to: Shutdown.\n")
        result = smoke.menu_result(text)
        self.assertEqual(result["draws"], [-7, 1])
        self.assertEqual(result["landform"]["alongMm"], 1020)
        self.assertEqual(result["inspection"]["patrol"], 13)
        for old in (13, 21):
            with self.subTest(version=old), self.assertRaisesRegex(ValueError, "menu map"):
                smoke.menu_result(text.replace("v=22", f"v={old}"))
        repeat = text.replace("repeated=False", "repeated=True")
        self.assertTrue(smoke.menu_result(repeat, [-7, 1])["repeated"])
        with self.assertRaisesRegex(ValueError, "entropy"):
            smoke.menu_result(repeat, [-7, 2])
        for key in ("floor", "litter", "ballast"):
            with self.subTest(key=key), self.assertRaisesRegex(ValueError, "presentation fallback"):
                smoke.menu_result(text.replace(key+"=True", key+"=False"))
        for original, changed in (("pov=-1", "pov=0"), ("relief=True", "relief=False"),
                                  ("acrossMm=700", "acrossMm=0"), ("alongMm=1020", "alongMm=0"),
                                  ("shoreRiseMm=3250", "shoreRiseMm=0"), ("dry=True", "dry=False"),
                                  ("patrol=13", "patrol=0"), ("seat=0", "seat=-1"),
                                  ("quality=PC", "quality=Mobile"), ("Crossing/ValleySurface", "Fallback"),
                                  ("tick=541", "tick=1"), ("applied=2", "applied=0"), ("Shutdown.", "Stopping.")):
            with self.subTest(key=original), self.assertRaises(ValueError):
                smoke.menu_result(text.replace(original, changed))
        with self.assertRaises(ValueError):
            smoke.menu_result(text+text)

    def test_menu_opens_at_live_yard(self):
        poses = [dict(frame=i, tick=i+1, applied=2, x=i-200 if i>89 else -200,
                      y=49, z=40, fov=39, range=65, scale=1, width=1920, height=1080,
                      qx=.35, qy=0, qz=0, qw=.94) for i in range(541)]
        for i in (330, 540):
            poses[i].update(range=1116, x=0)
        poses[390]["range"] = 35
        poses[462]["range"] = 5.9
        report = dict(frames=541, applied=2, width=790)
        smoke.menu_poses(poses, report)
        for i, key, value in ((0,"range",1116), (0,"x",0), (89,"x",0), (269,"x",-200), (-1,"range",65),
                              (144,"x",-200), (204,"range",41), (330,"range",65), (390,"range",65),
                              (462,"range",35), (462,"fov",20), (-1,"qx",0),
                              (1,"width",0), (2,"tick",5)):
            changed = poses.copy()
            changed[i] = {**poses[i], key: value}
            with self.subTest(index=i, key=key), self.assertRaises(ValueError):
                smoke.menu_poses(changed, report)

    def test_bound_launch(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp).resolve()
            data = root / "Crossing/Builds/Stage" / smoke.release.APP / "Contents"
            metadata = data / "Resources/Data/il2cpp_data/Metadata/global-metadata.dat"
            metadata.parent.mkdir(parents=True)
            metadata.write_bytes(b"\0StageMatch\0")
            log = root / "build.log"
            rows = {"Contents/"+smoke.release.HOST: ["file", 1, "a"*64, 0o700]}
            stamp = smoke.release.package_receipt(rows, "b"*40)
            log.write_text(json.dumps(stamp)+"\n")
            self.assertEqual(smoke.built(log), stamp)
            log.write_text(log.read_text()*2)
            with self.assertRaisesRegex(ValueError, "one signed comparison"):
                smoke.built(log)
            with patch.object(smoke, "ROOT", root), patch.object(smoke.release, "private", side_effect=lambda p:p), \
                    patch.object(smoke.isolation, "slot"), patch.object(smoke, "controls") as controls, \
                    patch.object(smoke.player_native, "Bindings", return_value=self.bindings) as discover, \
                    patch.object(smoke.toolchain, "resolve", return_value={"paths": {}}), \
                    patch.object(smoke.release, "inspect", return_value=(rows, "b"*40)), \
                    patch.object(smoke.isolation, "command", side_effect=TimeoutError) as run, \
                    patch.dict(os.environ, MERIDIAN_JOB_WORKERS="2", CROSSING_WATCH_OUTPUT="/unused"):
                with self.assertRaisesRegex(ValueError, "Signed Stage mismatch"):
                    smoke.exercise(root, dict(stamp, helper="other"), 0)
                run.assert_not_called()
                discover.assert_called_once_with(root / "Crossing")
                discover.reset_mock()
                with self.assertRaises(TimeoutError):
                    smoke.exercise(root, stamp, 0)
                discover.assert_called_once_with(root / "Crossing")
                self.assertIs(controls.call_args.args[2], self.bindings)
                self.assertIs(smoke.release.inspect.call_args.kwargs["bindings"], self.bindings)
                args, env = run.call_args.args[0], run.call_args.kwargs["env"]
                self.assertEqual(args[0], data / smoke.release.PLAYER)
                self.assertTrue({"-batchmode", "-force-metal", "-crossing-stage-smoke"} <= set(args))
                self.assertEqual(args[args.index("-force-gfx-jobs")+1], "native")
                self.assertNotIn("-nographics", args)
                self.assertNotIn("CROSSING_WATCH_OUTPUT", env)
                self.assertEqual(env["HOME"], env["CFFIXED_USER_HOME"])
                self.assertEqual(env["HOME"], env["DOTNET_CLI_HOME"])
                self.assertFalse(Path(env["HOME"]).exists())
