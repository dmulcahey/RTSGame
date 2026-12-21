import csv
import json
from pathlib import Path
import tempfile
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


class MetalClock(unittest.TestCase):
    def setUp(self):
        temporary = tempfile.TemporaryDirectory()
        self.addCleanup(temporary.cleanup)
        self.folder = Path(temporary.name)
        self.player = ["unity", "build", "model", "device", "driver", "quality", "size=40x20",
                       "board", "lobby", "graphics=NativeGraphicsJobs workers=3"]
        self.info = dict(unity="unity", build="build", device="device", driver="driver", mode="NativeGraphicsJobs",
                         api="Metal", plugin="IUnityGraphicsMetalV2", renderWidth=40, renderHeight=20, ring=8,
                         target="Watch RenderTexture", coverage="camera request boundaries only", presentation="unobserved",
                         requested=True, sealedTrace=True, events=8, polls=3, mirrors=1, pending=0, failed=0)
        (self.folder / "frames.csv").write_text("cycle,pollFrame\n0,30\n1,61\n1,62\n")
        self.rows = []
        for cycle, poll, frame, camera in ((0, 0, 30, "primary"), (1, 0, 61, "mirror"),
                                           (1, 0, 61, "primary"), (1, 1, 62, "primary")):
            for edge in ("before", "after"):
                sample = len(self.rows)
                # Both cameras and the next poll share a command buffer.
                # The last edge alone observes a new interval at the same address.
                start = 10 if sample < 2 else 20 if sample < 7 else 21
                self.rows.append(dict(serial=sample+1, name=f"cycle{cycle}", stage="sample" if cycle else "settle",
                                      i=poll, frame=frame, camera=camera, edge=edge, width=40, height=20, phase=4,
                                      result=1, issued=2, event=3, buffer=3, registry=4, thread=8, mainThread=0,
                                      unityQueue=1, encoder=1, status=4, error=0, gpuStart=start, gpuEnd=start+0.25,
                                      complete=start+1))

    def verify(self):
        (self.folder / "gpu-info.json").write_text(json.dumps(self.info))
        with (self.folder / "metal.csv").open("w", newline="") as f:
            writer = csv.DictWriter(f, fieldnames=graphics.CLOCK_COLUMNS)
            writer.writeheader()
            writer.writerows(self.rows)
        return graphics.clock(self.folder, self.player, 1)

    def test_reused_buffers_and_split_edges(self):
        result = self.verify()
        self.assertEqual((3, 1, 1), (result["sameBufferPairs"], result["splitBufferPairs"],
                                     result["adjacentPollsSharingBuffers"]))
        self.assertEqual((3, 750.), (result["uniqueTaggedBuffers"], result["observedUnionMs"]))
        self.assertIsNone(result["fullFrameGpuMs"])
        self.assertIsNone(result["passCoverage"])
        self.assertEqual("untested", result["presentation"])
        self.rows[-1].update(gpuStart=19, gpuEnd=19.25)
        result = self.verify()
        self.assertEqual((3, 750.), (result["uniqueTaggedBuffers"], result["observedUnionMs"]))

    def test_overlapping_buffers_across_polls(self):
        # A later poll starts first and overlaps the previous buffer. Another
        # camera tags the first buffer again after a distinct nested interval.
        self.rows[3].update(buffer=4, gpuStart=20.125, gpuEnd=20.25)
        self.rows[6].update(buffer=5, gpuStart=19.875, gpuEnd=20.125)
        self.rows[7].update(buffer=6, gpuStart=20, gpuEnd=20.25)
        result = self.verify()
        self.assertEqual((5, 625.), (result["uniqueTaggedBuffers"], result["observedUnionMs"]))
        self.rows[7]["buffer"] = 5
        result = self.verify()
        self.assertIsNone(result["uniqueTaggedBuffers"])
        self.assertEqual(625., result["observedUnionMs"])

    def test_release_finished_intervals_at_next_issue(self):
        self.info["ring"] = 2
        # Same address may be reused exactly when its previous interval ends.
        self.rows[-1].update(issued=20.25, event=20.25, gpuStart=20.25, gpuEnd=21.25)
        result = self.verify()
        self.assertEqual((3, 1500.), (result["uniqueTaggedBuffers"], result["observedUnionMs"]))
        self.rows[-1].update(issued=2)
        with self.assertRaisesRegex(ValueError, "capacity"):
            self.verify()
        self.rows[-1].update(issued=1)
        with self.assertRaisesRegex(ValueError, "Reordered Metal ticket"):
            self.verify()

    def test_invalid_evidence(self):
        for obj, changes in ((self.info, dict(requested=False, sealedTrace=False, failed=1, pending=1, mirrors=0,
                                              polls=True, events=6, mode="Direct", build="old", presentation="verified")),
                             (self.rows[-1], dict(phase=3, serial=1, i=0, result=-6, registry=10, status=1, unityQueue=0,
                                                  edge="before", camera="mirror", frame=61, width=2, gpuEnd=1e20,
                                                  gpuStart="nan", complete="inf"))):
            for key, value in changes.items():
                old, obj[key] = obj[key], value
                with self.subTest(key=key), self.assertRaises(ValueError):
                    self.verify()
                obj[key] = old
        self.rows.pop()
        with self.assertRaisesRegex(ValueError, "camera pair"):
            self.verify()
        self.rows.pop()
        with self.assertRaisesRegex(ValueError, "poll"):
            self.verify()
