import unittest

import watch_graphics as graphics
from unity_log import check_shutdown
from test_feature_evidence import BATCH


class GraphicsReceipt(unittest.TestCase):
    def test_actual_threading_requires_the_native_device_and_runtime(self):
        self.assertEqual(7, len(graphics.MODES))
        for key, (flags, device, api) in graphics.MODES.items():
            text = ("JobSystem: Creating JobQueue using job-worker-count value 3\n"
                    f"GfxDevice: creating device client; kGfxThreadingMode{device}\n"
                    f"Watch runtime backend=IL2CPP device=Metal graphics={api} workers=3\n" + BATCH)
            self.assertEqual(bool(flags), key != "build")
            observed = graphics.runtime(text, key, "IL2CPP", "3")
            self.assertEqual(observed["graphics"], api)
            threading = observed["features"]["graphicsThreading"]
            self.assertEqual((threading["requested"], threading["active"], threading["result"]),
                             (key, api, "verified"))
            for altered in (text + text, text.replace(f"Mode{device}", "ModeOther"),
                            text.replace("graphics=", "graphics=Wrong"), text.replace("IL2CPP", "Mono"),
                            text.replace("workers=3", "workers=1"), text.replace("device=Metal", "device=Null")):
                with self.subTest(key=key, altered=altered), self.assertRaises(ValueError):
                    graphics.runtime(altered, key, "IL2CPP", "3")

    def test_shutdown_outweighs_test_completion(self):
        ok = "Leak detection is enabled.\nJOIN COMPLETE\nCleanup mono\n"
        check_shutdown(ok)
        for message in ("Leak Detected : Persistent allocates 1 individual allocations.",
                        "Found 1 leak(s) from callstack:", "A Native Collection has not been disposed",
                        "A GraphicsBuffer has been garbage collected without being disposed."):
            with self.assertRaisesRegex(ValueError, "shutdown"):
                check_shutdown(ok + message)

    def test_gpu_proof_requires_completed_distinct_readers(self):
        data = dict(Mode="verify", Pending=0, Errors=0, Dispatches=12, Commands=20, Witnesses=4,
                    Verified=4, Mismatches=0, Omissions=0, Frames=2, Enrolled=8, Readbacks=8,
                    BytesUploaded=128, BytesRead=64, MainRendered=2, MirrorRendered=2,
                    MainCamera="main", MirrorCamera="river")
        graphics.witness(data, "verify")
        for key, bad in (("Errors", 1), ("Pending", 1), ("Mode", "omit"), ("Witnesses", 3),
                         ("BytesRead", 0), ("Commands", 0), ("Dispatches", 1), ("Enrolled", True),
                         ("MainRendered", 0), ("MirrorCamera", "main"), ("Verified", 2)):
            with self.subTest(key=key), self.assertRaises(ValueError):
                graphics.witness(dict(data, **{key: bad}), "verify")
        omitted = dict(data, Mode="omit", Verified=3, Mismatches=1, Omissions=1)
        graphics.witness(omitted, "omit")
        for changed in (dict(omitted, Mismatches=2, Verified=2), dict(data, Mode="omit")):
            with self.assertRaises(ValueError):
                graphics.witness(changed, "omit")
        with self.assertRaises(ValueError):
            graphics.witness(dict(data, Mode="reference"), "reference")
