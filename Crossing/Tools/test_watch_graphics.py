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
        self.player.append("cpuTimerFrequency=1000")
        self.environment = {"CROSSING_GPU_TAGS": "1"}
        self.frames = [(0, 30), (1, 61), (1, 62)]
        self.unity = {}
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
        request = dict(command=["player", "-batchmode", "-force-metal"], environment=self.environment)
        (self.folder / "invocation.json").write_text(json.dumps(request))
        with (self.folder / "frames.csv").open("w", newline="") as f:
            writer = csv.writer(f)
            writer.writerow(("cycle", "pollFrame", "stamp", "firstSubmitStamp", "completeStamp", "gpuMs", "gpuEvidence"))
            for cycle, frame in self.frames:
                writer.writerow((cycle, frame, *self.unity.get(frame, (0, 0, 0, 0, "Missing"))))
        (self.folder / "gpu-info.json").write_text(json.dumps(self.info))
        with (self.folder / "metal.csv").open("w", newline="") as f:
            extra = graphics.CONTROL_COLUMNS if self.info.get("triplet") else []
            writer = csv.DictWriter(f, fieldnames=graphics.CLOCK_COLUMNS + extra)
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

    def test_unity_and_completed_buffers_have_distinct_coverage(self):
        self.unity = {30: (100, 99, 0, 3, "Contradictory"), 61: (100, 99, 0, 3, "Contradictory"),
                      62: (110, 111, 113, 2, "Consistent")}
        result = self.verify()
        self.assertEqual(result["unityGpuEvidence"], dict(Contradictory=1, Stale=1, Consistent=1))
        self.assertEqual(result["multipleBufferPolls"], 1)
        self.assertEqual(result["callbacksPastNextPoll"], 2)
        self.assertEqual(result["maxCallbackLagMs"], 750.)
        self.assertEqual(result["measured"]["taggedMsPerPoll"], 250.)
        self.assertIsNone(result["sensitivity"])
        self.unity[30] = (100, 99, 0, 3, "Consistent")
        with self.assertRaisesRegex(ValueError, "source clocks"):
            self.verify()

    def controls(self, polls=graphics._PROOF_POLLS):
        self.environment["CROSSING_GPU_CONTROL"] = "triplet"
        self.frames = [(0, 1)] + [(1, i+2) for i in range(polls)]
        self.info.update(triplet=True, events=2*len(self.frames), polls=len(self.frames), mirrors=0)
        prototype, self.rows = self.rows[0], []
        for cycle, frame in self.frames:
            i = max(0, frame-2)
            for edge in ("before", "after"):
                serial = len(self.rows)+1
                load = graphics._ROTATION[i % len(graphics._ROTATION)] if edge == "after" else 0
                base = 1+frame*.02
                start = base + (.010 if load else .005)
                row = dict(prototype, name=f"cycle{cycle}", frame=frame, i=i, serial=serial, edge=edge,
                           stage="sample" if cycle else "settle", buffer=serial, issued=base, event=base+.0001,
                           gpuStart=start, gpuEnd=start+(.004 if load==2 else .001), complete=base+.040)
                row.update(dict.fromkeys(graphics.CONTROL_COLUMNS, 0))
                if load:
                    threads = 1 << 18
                    gpu, cpu = (4096 if load==2 else 8), (1 << 20 if load==3 else 8)
                    row.update(load=load, threads=threads, gpuRounds=gpu, cpuRounds=cpu,
                               cpuNs=2000000 if load==3 else 1000, first=graphics._pulse(serial, gpu),
                               last=graphics._pulse(serial+threads-1, gpu), cpuHash=graphics._cpu_hash(cpu))
                self.rows.append(row)

    def test_matched_load_separation_and_delayed_completion(self):
        self.controls()
        result = self.verify()
        self.assertEqual(result["sensitivity"]["status"], "verified")
        self.assertIsNone(result["measured"]["taggedMsPerPoll"])
        self.assertEqual(result["callbacksPastNextPoll"], len(self.frames)-1)
        self.assertAlmostEqual(result["sensitivity"]["gpu"]["gpuLoadMs"], 4.)
        self.assertEqual(result["sensitivity"]["cpu"]["cpuLoadMs"], 2.)
        self.assertIsNone(result["fullFrameGpuMs"])
        self.assertEqual(result["presentation"], "untested")
        self.assertEqual(result["unityGpuEvidence"], dict(Missing=len(self.frames)))
        for row in self.rows:
            if row["load"] == 2:
                row.update(gpuEnd=row["gpuStart"]+.001, complete=row["complete"]+5)
        sensitivity = self.verify()["sensitivity"]
        self.assertEqual(sensitivity["status"], "inconclusive")
        self.assertFalse(sensitivity["gpu"]["detected"])
        self.assertTrue(sensitivity["cpu"]["detected"])
        self.controls()
        for row in self.rows:
            if row["load"] == 3:
                row["cpuNs"] = 1000
        self.assertFalse(self.verify()["sensitivity"]["cpu"]["detected"])
        self.controls(graphics._PROOF_POLLS-1)
        self.assertEqual(self.verify()["sensitivity"]["reason"], "incomplete rotations")

    def test_reject_unbound_failed_or_reused_load(self):
        self.controls()
        for key in graphics.CONTROL_COLUMNS:
            row = self.rows[3]
            old = row[key]
            row[key] = -1
            with self.subTest(key=key), self.assertRaises(ValueError):
                self.verify()
            row[key] = old
        self.environment.pop("CROSSING_GPU_CONTROL")
        with self.assertRaisesRegex(ValueError, "Unbound"):
            self.verify()
        self.controls()
        before, after = self.rows[2:4]
        before.update(gpuStart=after["gpuStart"], gpuEnd=after["gpuEnd"])
        report = self.verify()
        self.assertEqual(report["repeatedIntervals"], 1)
        self.assertEqual(report["sensitivity"]["status"], "inconclusive")
        self.assertIsNone(report["measured"]["taggedMsPerPoll"])
        # Two independent treatments in one command buffer cannot be timed separately.
        first = self.rows[1]
        first.update(buffer=after["buffer"], gpuStart=after["gpuStart"], gpuEnd=after["gpuEnd"])
        with self.assertRaisesRegex(ValueError, "Repeated control"):
            self.verify()

    def test_invalid_evidence(self):
        for obj, changes in ((self.info, dict(requested=False, sealedTrace=False, failed=1, pending=1, mirrors=0,
                                              polls=True, events=6, mode="Direct", build="old", presentation="verified")),
                             (self.rows[-1], dict(phase=3, serial=1, i=0, result=-6, registry=10, status=1, unityQueue=0,
                                                  buffer=0, gpuStart=0,
                                                  edge="before", camera="mirror", frame=61, width=2, gpuEnd=1e20,
                                                  event="nan", complete="inf"))):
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
