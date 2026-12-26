"""Negative controls for the package gate and offscreen completion. Never start a player."""
import json
import os
from pathlib import Path
import tempfile
import unittest
from unittest.mock import patch

import stage_smoke as smoke
from test_feature_evidence import BATCH


class StageSmoke(unittest.TestCase):
    def test_dependencies(self):
        with tempfile.TemporaryDirectory() as tmp:
            host = Path(tmp) / "CrossingServer"
            with self.assertRaisesRegex(ValueError, "Missing executable helper"):
                smoke.dependencies(host, host)
            host.write_bytes(b"fixture")
            with self.assertRaisesRegex(ValueError, "Missing executable helper"):
                smoke.dependencies(host, host)
            host.chmod(0o700)
            exports = "\n".join("_"+name for name in smoke.release.BINDINGS)
            with patch.object(smoke.toolchain, "run", return_value=exports) as nm:
                smoke.dependencies(host, host)
                nm.return_value = exports.replace("_CrossingServerSpawn", "_WrongCrossingServerSpawn")
                with self.assertRaisesRegex(ValueError, "CrossingServerSpawn"):
                    smoke.dependencies(host, host)

    def test_completion(self):
        text = ("GfxDevice: creating device client; kGfxThreadingModeClientWorkerNativeJobs\n"+BATCH+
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
                    patch.object(smoke.isolation, "slot"), patch.object(smoke, "controls"), \
                    patch.object(smoke.toolchain, "resolve", return_value={"paths": {}}), \
                    patch.object(smoke.release, "inspect", return_value=(rows, "b"*40)), \
                    patch.object(smoke.isolation, "command", side_effect=TimeoutError) as run, \
                    patch.dict(os.environ, MERIDIAN_JOB_WORKERS="2", CROSSING_WATCH_OUTPUT="/unused"):
                with self.assertRaisesRegex(ValueError, "Signed Stage mismatch"):
                    smoke.exercise(root, dict(stamp, helper="other"), 0)
                run.assert_not_called()
                with self.assertRaises(TimeoutError):
                    smoke.exercise(root, stamp, 0)
                args, env = run.call_args.args[0], run.call_args.kwargs["env"]
                self.assertEqual(args[0], data / smoke.release.PLAYER)
                self.assertTrue({"-batchmode", "-force-metal", "-crossing-stage-smoke"} <= set(args))
                self.assertEqual(args[args.index("-force-gfx-jobs")+1], "native")
                self.assertNotIn("-nographics", args)
                self.assertNotIn("CROSSING_WATCH_OUTPUT", env)
                self.assertEqual(env["HOME"], env["CFFIXED_USER_HOME"])
                self.assertEqual(env["HOME"], env["DOTNET_CLI_HOME"])
                self.assertFalse(Path(env["HOME"]).exists())
