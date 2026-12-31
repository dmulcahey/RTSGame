import csv
import json
from pathlib import Path
import tempfile
import unittest

import watch_graphics as graphics
from unity_log import check_shutdown
from test_feature_evidence import BATCH


class GraphicsReceipt(unittest.TestCase):
    def test_regional_staging_during_pan(self):
        # Same sequence as the regional verifier. No graphics allocation.
        # Revisit the growth trace if direct storage changes ownership.
        import watch
        def receipt(rows, capacity, destination="command"):
            batches=(rows+510)//511
            return (f"LANDSCAPE STATIC {destination}\nPILOT PLANTS sites={rows}\n"
                    f"PILOT PLANT ROUTING submittedRows={rows}\n"
                    f"PILOT PLANTS PACKED rows={rows} batches={batches} allocatedPoseBytes={capacity*64} plan=direct\n")
        def check(middle, end):
            first=receipt(5709,5709)
            return watch.cut_work(first+first+middle+end, batch=True)
        pan=receipt(5710,8192,"heath")+receipt(256283,262144,"overview")
        restored=receipt(5709,262144)
        self.assertEqual(len(check(pan,restored)), len(watch.CUT_NAMES))
        self.assertEqual(len(watch.cut_work(receipt(5709,5709)*2,batch=False)),1)
        for changed in (receipt(5709,5709), receipt(5709,262145), receipt(5710,262144)):
            with self.assertRaises(ValueError):
                check(pan,changed)
        for change in (receipt(5710,5709), receipt(5710,5710), receipt(5710,8193),
                       receipt(0,5709), receipt(watch.PLANT_MAP_ROWS+1,watch.PLANT_MAP_ROWS+1)):
            with self.assertRaises(ValueError):
                check(change+receipt(256283,262144,"overview"),restored)
        limit=watch.PLANT_MAP_ROWS
        full=receipt(131073,131073+watch.PLANT_COMMAND_ROWS)+receipt(limit-1,limit)
        self.assertEqual(len(check(full,receipt(5709,limit))),len(watch.CUT_NAMES))

    def test_terrain_budget_and_apron_binding(self):
        # Watch cross-checks logical allocations without creating native
        # meshes. Update with MeshData layout or admission changes.
        import watch
        def receipt(bank=17143380, dry=7320609, inland=6612096, dv=4000000,
                    bv=9000000, apron=False, cube=False):
            # Stage vertex and page loads around the actual 8AA64E86 counts.
            dw, bw = (2 if dv <= 65535 else 4), (2 if bv <= 65535 else 4)
            stage = "APRON" if apron else "SOURCE"
            size = (dv+bv)*44 + dry*dw + bank*bw
            return (f"LANDSCAPE {stage} dry={dry} bank={bank} inland={inland} pages={(inland+65534)//65535} "
                    f"dryVertices={dv} bankVertices={bv} stride=44 dryWidth={dw} bankWidth={bw} "
                    f"uploadBytes={size} limit=2147483647\n"
                    f"LANDSCAPE STATIC cube={cube} views=1 bank={bank//3} inland={inland//3} color=1\n")
        good = receipt()
        last = 25165821-7320609
        for row in (good, receipt(last), receipt(inland=25165695-17143380),
                    receipt(6, 3, 3, 65535, 65536)):
            watch.terrain_uploads(row, live=False)
        cut = receipt(17143383, apron=True)
        restored = good.splitlines(True)[1].replace("cube=False","cube=True")
        watch.terrain_uploads(good+cut+restored+good, live=True)
        for row in ("", receipt(last+3), receipt(inland=25165698-17143380),
                    receipt(dry=8388609, bank=14000001), receipt(bv=26000000), receipt(bank=17143381),
                    good.replace("limit=2147483647","limit=395999999"), good.replace("stride=44","stride=40"),
                    good.replace("bankWidth=4","bankWidth=2"), good.replace("uploadBytes=","uploadBytes=1"),
                    good.replace("pages=101","pages=100"), good.replace("bank=5714460","bank=5714461"),
                    good+cut, good+good, good.splitlines()[0]):
            with self.subTest(row=row[:110]), self.assertRaises(ValueError):
                watch.terrain_uploads(row, live=False)
        for row in (cut, good+cut.replace("dry=7320609","dry=7320606"),
                    good+receipt(17143383, apron=True, dv=3999999),
                    good+cut+restored.replace("bank=5714460","bank=5714461")):
            with self.assertRaises(ValueError):
                watch.terrain_uploads(row, live=True)

    def test_landscape_queue_preserves_admission_and_running_timeout(self):
        # A previous view plus the memory recheck exhausted 90s before the
        # second player even started. Mock the queue, never a real GPU job.
        import os
        from types import SimpleNamespace
        from unittest.mock import patch, Mock
        import watch
        args = SimpleNamespace(landscape="paired", gpu=False, timing=False, replay=None,
                               sequence=None, metal_walkers="production", timeout=180)
        folder = Path(self.enterContext(tempfile.TemporaryDirectory()))
        self.enterContext(patch.dict(os.environ, {}, clear=True))
        self.enterContext(patch.object(watch, "player_environment", side_effect=lambda *_: {}))
        self.enterContext(patch.object(watch, "watch_defaults"))
        self.enterContext(patch.object(watch.isolation, "check"))
        slot = self.enterContext(patch.object(watch.isolation, "slot"))
        child = self.enterContext(patch.object(watch.isolation, "command", side_effect=TimeoutError))
        ready = Mock(return_value="arm64")
        def run():
            watch.capture(args, folder, {}, None, ready)
        with self.assertRaises(TimeoutError):
            run()
        self.assertEqual(slot.call_args.args, ("player", 5400))
        self.assertTrue(slot.call_args.kwargs["landscape"])
        ready.assert_called_once()
        self.assertEqual(child.call_args.kwargs["timeout"], 180)
        self.assertEqual(child.call_args.kwargs["memory_trace"], folder/"player-memory.jsonl")
        child.reset_mock()
        ready.side_effect = ValueError("changed during admission")
        with self.assertRaisesRegex(ValueError, "changed during admission"):
            run()
        slot.side_effect = SystemExit("landscape headroom")
        with self.assertRaisesRegex(SystemExit, "landscape headroom"):
            run()
        child.assert_not_called()

    def test_receiver_camera_uses_admitted_fresh_map(self):
        import watch
        # Keep all camera samples bound to the measured widths.
        # A swapped size would use the wrong plant and receiver budget.
        for seed, compact, code, stamp in ((905595137, False, "01D380F6", "ADE8A30DAC3B23FB"), (615, True, "6AB2C631", "5A981683302AD0B2"),
                                    (68231, False, "51B2E7A5", "C707320596B5D5A0"), (249806689, True, "EB0A54D5", "9C42D41D774880C8")):
            with self.subTest(seed=seed):
                self.assertEqual(watch.landscape_stamp(seed, compact), stamp)
                self.assertEqual(watch.landscape_board(seed, compact), (code, 3026 if compact else 3506, 1442))
                for bad in ((seed, not compact), (seed, int(compact)), (str(seed), compact)):
                    with self.assertRaisesRegex(ValueError, "Unexpected landscape seed or width"):
                        watch.landscape_board(*bad)

    # One wet view in a reveal might contain rocks and shadows alone.
    # Keep this independent of launch costs and individual camera positions.
    def test_reveal_transition_routing(self):
        import watch
        def route(direct=2, mirror=0, shared=0, colour=0, casts=3, camera=True, rows=5):
            data=(f" components=4 directOnly={direct} reflectedOnly={mirror} shared={shared} "
                  f"shadowOnly={4-direct-mirror-shared} crossShadows=1 rejectedAfterSelection=0 "
                  f"submittedRows={rows} draws=2 indices=15 casterIndices=9 directColorIndices=6 "
                  f"reflectedColorIndices={colour} directCasterIndices=6 reflectedCasterIndices={casts} ")
            return watch.arc_routing(data, camera)[4]
        self.assertFalse(route())
        self.assertFalse(route(camera=False, casts=0))
        self.assertTrue(route(mirror=1, colour=3))
        self.assertTrue(route(shared=1, colour=3))
        for change in (dict(camera=False), dict(mirror=1), dict(shared=1), dict(colour=3),
                       dict(rows=4), dict(direct=0), dict(camera=False, mirror=1, colour=3)):
            with self.subTest(**change), self.assertRaises(ValueError):
                route(**change)

    # Historical witnesses bind exact lens bytes to their survey. Revisit these
    # controls when the actual coast or the reveal route changes. The mask
    # pass separately establishes whether a sheltered surface contributed.
    def test_reveal_and_cliff_lenses(self):
        import watch

        def lens(data):
            return (json.dumps(data, separators=(",", ":")) + "\n").encode()

        def digest(data):
            return watch.stops.sha(lens(data))

        start = [-12, 9.301083, 300, 35, 48, -22]
        reveal = dict(name="overview", seed=905595137, pose=start, lift=0, arc="reveal-east-37")
        self.assertEqual(digest(reveal), watch.REVEAL)
        self.assertEqual(watch.landscape_camera(lens(reveal), 905595137, False), (reveal, watch.REVEAL))
        with self.assertRaisesRegex(ValueError, "camera or draw"):
            watch.landscape_camera(lens(reveal), 615, False)
        self.assertEqual(list(watch.arc_camera(0, watch.REVEAL)[0]), start)
        for i, expected in ((18, (23.5, 7.30081225, 322.25, 84, 47.5, -16)),
                            (36, (130, 1.3, 389, 133, 47, -10))):
            for actual, target in zip(watch.arc_camera(i, watch.REVEAL)[0], expected):
                self.assertAlmostEqual(actual, target, places=6)
        for i in (-1, 37):
            with self.assertRaises(ValueError):
                watch.arc_camera(i, watch.REVEAL)
        for z in (405.0, 413.0):
            shot = dict(name="command", seed=615, pose=[381.0, 0.0, z, 34.992081, 37.112202, -10.144422],
                        lift=1.092083)
            self.assertEqual(watch.LANDSCAPE_STILLS[digest(shot)], 615)
            self.assertEqual(watch.landscape_camera(lens(shot), 615, True), (shot, digest(shot)))
            with self.assertRaisesRegex(ValueError, "camera or draw"):
                watch.landscape_camera(lens(shot), 905595137, True)
            if z == 413.0:
                with self.assertRaisesRegex(ValueError, "expected water reflection"):
                    watch.landscape_receipt("", False, digest(shot))
            shot["pose"][2] += 1
            # A new legal pose cannot claim the original reflection witness.
            self.assertEqual(watch.landscape_camera(lens(shot), 615, True), (shot, digest(shot)))
            self.assertNotIn(digest(shot), watch.LANDSCAPE_STILLS)
            self.assertNotIn(digest(shot), watch.WATER_REFLECTION)

    def test_compact_cliff_return(self):
        import watch

        start = [381.0, 0.0, 405.0, 34.992081, 37.112202, -10.144422]
        entry = dict(name="command", seed=615, pose=start, lift=1.092083, arc="cliff-return-37")
        digest = watch.stops.sha((json.dumps(entry, separators=(",", ":")) + "\n").encode())
        self.assertEqual(digest, watch.CLIFF)
        raw = (json.dumps(entry, separators=(",", ":")) + "\n").encode()
        self.assertEqual(watch.landscape_camera(raw, 615, True), (entry, watch.CLIFF))
        with self.assertRaisesRegex(ValueError, "camera or draw"):
            watch.landscape_camera(raw, 905595137, True)
        with self.assertRaisesRegex(ValueError, "historical landscape motion"):
            watch.landscape_camera(raw, 615, False)
        self.assertTrue(watch.motion_source(entry, digest, 615, True))
        self.assertFalse(watch.motion_source(entry, digest, 615, False))
        self.assertFalse(watch.motion_source(dict(entry, lift=0), digest, 615, True))
        for i, y, z in ((0, 11.025083, 405), (9, 24.890083, 409),
                        (18, 38.755083, 413), (36, 11.025083, 405)):
            pose = watch.arc_camera(i, digest)[0]
            self.assertEqual(pose[0], start[0])
            self.assertAlmostEqual(pose[1], y)
            self.assertEqual(pose[2], z)
            self.assertEqual(list(pose[3:]), start[3:])
        for i in (-1, 37):
            with self.assertRaises(ValueError):
                watch.arc_camera(i, digest)
        rows = [dict(pixelsSha256=str(min(i, 36-i))) for i in range(37)]
        watch.motion_pixels(rows, digest)
        with self.assertRaises(ValueError):
            watch.motion_pixels(rows, watch.REVEAL)
        rows[35] = rows[0]
        with self.assertRaises(ValueError):
            watch.motion_pixels(rows, digest)

    # Deliberately staged receipts. A plausible camera list or a mirror flag
    # alone does not prove the submitted work on either side of the turn.
    def test_plant_grant_expires_on_leaving_play(self):
        import watch
        from test_watch_experiment import ROUTED_PLANTS
        _,_,selection,route,packed,*_ = ROUTED_PLANTS.splitlines()
        mixed=packed.replace("indexedMirror=0 plan=direct","indexedMirror=1 plan=indexed")
        lobby=packed.replace("plan=direct","plan=lobby")
        self.assertEqual(watch.live_plant_work(route,mixed,selection,True,False),(2,False,1))
        self.assertEqual(watch.live_plant_work(route,lobby,selection,True,True),(2,False,0))
        for evidence,idle in ((mixed,True),(lobby,False)):
            with self.assertRaises(ValueError):
                watch.live_plant_work(route,evidence,selection,True,idle)
        for bad in (127,129,(watch.PLANT_MAP_ROWS+1)*64):
            with self.assertRaises(ValueError):
                watch.live_plant_work(route,mixed.replace("allocatedPoseBytes=128",f"allocatedPoseBytes={bad}"),
                                      selection,True,False)

    def test_noncasting_plant_flight_requires_complete_colour_and_independent_evidence(self):
        import watch

        # Staged far-tier flight. One rejected row, one exclusive to
        # each lens, the rest shared. Never bind this work to a HUD view.
        selection="PILOT PLANTS sites=110000 rows=100003 batches=201 indices=300009 casters=0 faces=600012"
        route=("PILOT PLANT ROUTING mirror=True casterRejects=0 components=100002 directOnly=1 reflectedOnly=1 "
               "shared=100000 shadowOnly=0 crossShadows=0 rejectedAfterSelection=1 submittedRows=100002 "
               "draws=202 indices=300006 casterIndices=0 shadowRows=0 fullShadowOnlyIndices=0 reducedRows=0 "
               "savedIndices=0 shadowOnlyIndices=0 directColorIndices=300003 reflectedColorIndices=300003 "
               "directCasterIndices=0 reflectedCasterIndices=0 treeScope=selectedInstancedRoots "
               "directTreeShadowOnly=0 reflectedTreeShadowOnly=0 treesShadowOnly=0")
        packed=("PILOT PLANTS PACKED rows=100002 batches=202 indices=300006 casters=0 "
                "allocatedPoseBytes=6400128 catalogueRows=0 indexedMain=0 indexedMirror=0 plan=size")
        blades="BLADE VIEW cells=0 near=0 pages=0 triangles=0 dry=False outer=0 command=0 tiers=48/48/48"
        scene="LANDSCAPE STATIC cube=False views=2 meshes=5 caster=24 main=8 punctual=0"
        def verify(r=route,p=packed,s=selection,flight=(blades,scene)):
            return watch.live_plant_work(r,p,s,True,False,flight=flight)

        self.assertEqual(verify(),(100002,False,0))
        # ED7071F1 rejected up to 15 potential casters on the wide
        # flight despite zero selected shadow indices. They are not
        # submitted rows. Indexed colour still must fit exclusive work.
        rejected=route.replace("casterRejects=0","casterRejects=15")
        indexed=packed.replace("indexedMain=0 indexedMirror=0 plan=size",
                               "indexedMain=1 indexedMirror=1 plan=indexed")
        self.assertEqual(verify(r=rejected),(100002,False,0))
        self.assertEqual(verify(r=rejected,p=indexed),(100002,False,2))
        for change in (dict(r=route.replace("casterRejects=0 ","")),
                       dict(r=route.replace("casterRejects=0","casterRejects=-1")),
                       dict(r=route.replace("casterRejects=0","casterRejects=2147483648")),
                       dict(r=rejected,flight=None),
                       dict(p=indexed.replace("indexedMain=1","indexedMain=2")),
                       dict(p=indexed.replace("plan=indexed","plan=size"))):
            with self.subTest(change=change),self.assertRaises(ValueError):
                verify(**change)
        for change in (dict(flight=None),dict(flight=(blades.replace("near=0","near=1"),scene)),
                       dict(flight=(blades,scene.replace("caster=24","caster=0"))),
                       dict(p=packed.replace("size","direct")),
                       dict(s=selection.replace("casters=0","casters=3")),
                       dict(s=selection.replace("faces=600012","faces=300009")),
                       dict(p=packed.replace("casters=0","casters=3")),
                       dict(p=packed.replace("rows=100002","rows=100001")),
                       dict(r=route.replace("casterIndices=0","casterIndices=3").replace(
                           "directCasterIndices=0","directCasterIndices=3"),p=packed.replace("casters=0","casters=3")),
                       dict(r=route.replace("shadowOnlyIndices=0 ","")),
                       dict(r=route+" shadowRows=0")):
            with self.subTest(change=change),self.assertRaises(ValueError):
                verify(**change)
        for field in ("crossShadows","shadowRows","reducedRows","shadowOnlyIndices",
                      "directCasterIndices","reflectedCasterIndices","treesShadowOnly"):
            with self.subTest(field=field),self.assertRaises(ValueError):
                verify(route.replace(field+"=0",field+"=3"))

    def test_cliff_mirror_witnesses(self):
        import watch

        history = [10 <= i <= 26 for i in range(37)]
        lines = ["PILOT GROUND submitted frame=1 managed=1",
                 "PILOT GROUND proved=2 scratch=released frame=2"]
        for i, mirror in enumerate([history[0], *history]):
            slots = (3, 0) if mirror else (0,)
            frame = 3*i + 3
            colour = 3 if mirror else 0
            lines.extend([f"LANDSCAPE STATIC cube=False views={len(slots)} meshes=2",
                          "PILOT PLANTS sites=4",
                          f"PILOT PLANT ROUTING mirror={mirror} components=4 directOnly=2 "
                          f"reflectedOnly={int(mirror)} shared=0 shadowOnly={2-int(mirror)} crossShadows=1 "
                          "rejectedAfterSelection=0 submittedRows=5 draws=2 indices=15 casterIndices=9 "
                          f"directColorIndices=6 reflectedColorIndices={colour} directCasterIndices=6 "
                          f"reflectedCasterIndices={colour}",
                          "PILOT PLANTS PACKED rows=5 batches=2 indices=15 casters=9 "
                          "allocatedPoseBytes=320 catalogueRows=0 indexedMain=0 indexedMirror=0 plan=direct"])
            for slot in slots:
                lines.extend([f"PILOT CAMERA slot={slot} mirror={slot == 3} begin frame={frame}",
                              f"PILOT CAMERA slot={slot} marker=sent frame={frame}"])
            lines.extend(f"PILOT CAMERA slot={slot} proven=True frame={frame+1}" for slot in slots)
        log = "\n".join(lines)
        receipt = watch.landscape_receipt
        self.assertEqual(len(receipt(log, history, watch.CLIFF)), 38)
        for invalid in ([False]*37, [True]*37, history[:-1], history[:-1]+[True],
                        [True]+history[1:], history[:18]+[False]+history[19:],
                        history[:9]+[True]+history[10:], [int(v) for v in history], False):
            with self.subTest(history=invalid), self.assertRaises(ValueError):
                receipt(log, invalid, watch.CLIFF)
        for bad in (log.replace("slot=3 proven=True", "slot=3 proven=False", 1),
                    log.replace("ROUTING mirror=False", "ROUTING mirror=True", 1),
                    log.replace("slot=0 marker=sent frame=3", "slot=0 marker=sent frame=4", 1),
                    "\n".join(lines[:-1])):
            with self.assertRaises(ValueError):
                receipt(bad, history, watch.CLIFF)

    def test_surveyed_cameras_require_exact_player_entry(self):
        import watch
        manifest = json.loads(watch.LANDSCAPE_CASES.read_bytes())
        data = dict(name="command", seed=68231, pose=[0, 0, 0, 35, 20, 0], lift=2)
        raw = json.dumps(data).encode()
        digest = watch.stops.sha(raw)
        self.assertNotIn(digest, watch.LANDSCAPE_STILLS)
        row = dict(seed=68231, digest=digest)

        def read(*extra):
            return watch.landscape_cases(json.dumps(dict(manifest, stills=manifest["stills"] + list(extra))).encode())[-1]

        registered = read(row)
        self.assertEqual(registered[digest], 68231)
        self.assertNotIn(digest[:-1], registered)
        self.assertNotIn("a" * 64, registered)
        self.assertNotIn(watch.REVEAL, registered)
        from unittest.mock import patch
        with patch.object(watch, "LANDSCAPE_STILLS", registered):
            self.assertEqual(watch.landscape_camera(raw, 68231, False), (data, digest))
            with self.assertRaisesRegex(ValueError, "camera or draw"):
                watch.landscape_camera(raw, 615, False)
        with patch.object(watch, "LANDSCAPE_STILLS", read(dict(row, seed=615))):
            with self.assertRaisesRegex(ValueError, "historical landscape draw"):
                watch.landscape_camera(raw, 68231, False)
        for damaged in (({},), (row, row), (dict(row, digest=digest[:-1]),),
                        (dict(row, digest=watch.REVEAL),), (dict(row, seed="?"),)):
            with self.subTest(damaged=damaged), self.assertRaises(ValueError):
                read(*damaged)

    def test_pass_selection_requires_one_untimed_sequence_and_family(self):
        import contextlib
        import io
        import watch
        with tempfile.TemporaryDirectory() as root:
            source, plan = Path(root)/"source.rcm", Path(root)/"plan.json"
            source.touch()
            plan.touch()
            base = ["--replay", str(source), "--output", root]
            sequence = ["--sequence", str(plan)]
            mode, family = ["--metal-walkers","passes"], ["--walker-family","PatrolCU"]
            args = watch.parse_case(base + sequence + mode + family)
            self.assertEqual(args.walker_family, "PatrolCU")
            for flags in (sequence + mode, sequence + family, mode + family + ["--stop","probe","1"],
                          sequence + mode + family + ["--timing"]):
                with contextlib.redirect_stderr(io.StringIO()), self.assertRaises(SystemExit):
                    watch.parse_case(base + flags)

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

    def test_editor_resource_error_invalidates_a_passing_run(self):
        # The batch Editor reports this during fixture teardown without
        # failing the assertions or the process. Recheck on Unity upgrades.
        done = "JOIN PASS picker\nJOIN COMPLETE\nExiting batchmode successfully now!\n"
        check_shutdown("UnityEngine.Object:DestroyImmediate (UnityEngine.Object)\n" + done)
        error = "Destroy may not be called from edit mode! Use DestroyImmediate instead.\n"
        for text in (error + done, "LOD2 barrel: " + error + done, done + error):
            with self.subTest(text=text), self.assertRaisesRegex(ValueError, "Edit Mode"):
                check_shutdown(text)

    def test_gpu_proof_requires_completed_distinct_readers(self):
        from test_watch import walker_snapshot
        data = dict(walker_snapshot(2, 1), Mode="verify", Dispatches=12, Commands=20, Witnesses=4,
                    VerifiedPositions=8,
                    Verified=4, Mismatches=0, Omissions=0, Frames=2, Enrolled=8, Readbacks=8,
                    BytesRead=64, MainRendered=2, MirrorRendered=2,
                    MainCamera="main", MirrorCamera="river")
        graphics.witness(data, "verify")
        reference = dict(walker_snapshot(0, 0), Mode="reference", ClockFrequency=0, UploadStrategy="")
        graphics.witness(reference, "reference")
        with self.assertRaisesRegex(ValueError, "reference"):
            graphics.witness(dict(reference, PatchDispatches=1), "reference")
        for key, bad in (("Errors", 1), ("Pending", 1), ("Mode", "omit"), ("Witnesses", 3),
                         ("VerifiedPositions", 7), ("PositionMismatches", 1), ("ReleasedMirrors", 3),
                         ("BytesUploaded", 128), ("BytesRead", 0), ("Commands", 0), ("Dispatches", 1), ("Enrolled", True),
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


    def test_family_passes_require_real_returned_surfaces_and_retired_arms(self):
        # A replay shot and four controlled omissions. Retain exact slot and
        # readback controls when the URP attachment or walker table changes.
        from copy import deepcopy
        from test_watch import walker_snapshot
        with tempfile.TemporaryDirectory() as root:
            folder = Path(root)
            output = folder / "walker-passes"
            output.mkdir()
            def image(i, value):
                fmt, stride = ("R16G16B16A16_SFloat", 8) if i < 2 else ("R32_SFloat", 4)
                data = value if isinstance(value, bytes) else bytes([value]) * 2 * 2 * stride
                digest = graphics.sha(data)
                (output / (digest + ".raw")).write_bytes(data)
                return dict(status="captured", width=2, height=2, format=fmt, sha=digest)
            case = dict(metal_walkers="passes", width=2, height=2, walker_family="WorkerCU")
            (folder / "case.json").write_text(json.dumps(case))
            # One prior primary-only warmup with motion, then a held pair
            # of lenses including a second family with an empty draw.
            report = dict(walker_snapshot(10, 2), Mode="passes", Witnesses=37, Dispatches=111, Commands=222,
                          Verified=37, Mismatches=0, Omissions=0, VerifiedPositions=40,
                          MainCamera="main", MirrorCamera="river", MainRendered=9, MirrorRendered=9, PageMarkers=10,
                          Direct=31, Mirror=27, ShadowOnly=0, MirrorShadowOnly=0, Motion=4, Readbacks=94,
                          BytesRead=8352, RepeatedFallbacks=0)
            report["Families"][0].update(Mirror=9, Rows=31)
            report["Families"][1].update(Primary=9, Mirror=9, Rows=9, Levels=3)
            rows = []
            for seq, omit in enumerate((-1,0,-1,1,-1,2,-1,3,-1), 2):
                rows.append(dict(shot="test", plan="a"*64, family="WorkerCU", frame=100+2*seq, omit=omit, session=2,
                                 sequence=seq, cameras=["main", "river"], transforms=["b"*64,"c"*64],
                                 sweeps="d"*64, poses="e"*64, generated=[3]*4,
                                 submitted=[0 if i==omit else 3 for i in range(4)],
                                 witnesses=4, verified=4, markers=1, pending=0,
                                 images=[image(i, i+1+(8 if i==omit else 0)) for i in range(4)]))
            def callback(seq, camera, sibling=False):
                side, family, color = ("FarShore","WorkerFS",0) if sibling else ("Custodians","WorkerCU",4 if seq==1 else 3)
                size = 248 if not sibling and camera != "river" else 216
                return (f"WALKER_METAL session={min(seq,2)} sequence={seq} camera={camera} mirror={camera=='river'} "
                        f"side={side} motion={seq==1} color={color} shadowOnly=0 bytes={size} mismatch=False "
                        f"omit=False exact=False error=False family={family}\n")
            log = callback(1,"start") + "".join(callback(seq,c,s) for seq in range(2,11)
                                                 for c in ("main","river") for s in (False,True))
            def verify(entries, callbacks=log, saved=report):
                (folder / "walkers-sequence.json").write_text(json.dumps(saved))
                (output / "passes.jsonl").write_text("".join(json.dumps(r)+"\n" for r in entries))
                return graphics.walker_passes(folder,"a"*64,[dict(name="test",frame=100)],callbacks)["passes"]
            self.assertEqual([v["result"] for v in verify(rows).values()], ["verified"]*4)
            # Seven retained four-slot frames fit inside the eight adjacent
            # vector-free pairs. Aggregate counts alone also admit 27 or 29.
            held = dict(report, RepeatedFrames=8, RepeatedSelections=32, RepeatedEnrolled=32,
                        RepeatedInversesReused=32, RepeatedStablePublishes=16, RetainedSelections=32,
                        RetainedPoses=32, RetainedInputFrames=7, RetainedInputRows=28, NativeDirtyRows=8,
                        BytesCopied=512, BytesUploaded=512, SweepBytes=512, SweepCalls=2,
                        DensePublishes=2, DirtyRanges=2, StablePublishes=18)
            self.assertEqual(verify(rows,saved=held)["primary"]["result"], "verified")
            for slots in (27,29):
                with self.subTest(slots=slots), self.assertRaisesRegex(ValueError, "adjacent"):
                    verify(rows,saved=dict(held,RetainedInputRows=slots))
            vectors = log.replace("camera=main mirror=False side=Custodians motion=False",
                                  "camera=main mirror=False side=Custodians motion=True")
            vectors = vectors.replace("camera=main mirror=False side=FarShore motion=False",
                                      "camera=main mirror=False side=FarShore motion=True")
            with self.assertRaisesRegex(ValueError, "adjacent"):
                verify(rows,vectors,dict(held,Motion=31))
            # A partial reservation can still seal one extra page before the held arms.
            reserved = dict(report, Fallbacks=1, PageMarkers=11, TailMarkers=11, Readbacks=95, BytesRead=8356)
            self.assertEqual(verify(rows,saved=reserved)["primary"]["result"], "verified")
            with self.assertRaises(ValueError):
                verify(rows,saved=dict(reserved,Fallbacks=0))
            for old, new in ((callback(3,"river",True), callback(3,"main",True)), ("color=3","color=2"),
                             ("family=WorkerCU","family=WorkerFS"), ("camera=river","camera=main"),
                             ("side=FarShore","side=Custodians"), ("motion=False","motion=True"),
                             ("exact=False","exact=True"), ("shadowOnly=0","shadowOnly=1"), ("bytes=216","bytes=220")):
                with self.subTest(old=old), self.assertRaises(ValueError):
                    verify(rows, log.replace(old,new,1))
            # Changing a sibling draw cannot be hidden by adjusting the cumulative totals.
            with self.assertRaisesRegex(ValueError, "held walker"):
                verify(rows, log.replace("color=0","color=1",1), dict(report, Direct=32))
            for key in ("PageMarkers","BytesRead","Readbacks","Direct","Mirror","Motion","ShadowOnly",
                        "MirrorShadowOnly","Busy","TailMarkers","Commands"):
                with self.subTest(key=key), self.assertRaises(ValueError):
                    verify(rows, saved=dict(report, **{key:report[key]+(-1 if key=="PageMarkers" else 1)}))
            for key, value in (("submitted",[4]*4), ("frame",103), ("cameras",["main","main"]), ("verified",1), ("markers",0),
                               ("pending",1), ("omit",3), ("family","WalkerCU"), ("sequence",1), ("poses","f"*64)):
                bad = deepcopy(rows)
                bad[1][key] = value
                with self.subTest(key=key), self.assertRaises(ValueError):
                    verify(bad)
            # River removal can propagate into the main image. A primary
            # removal cannot alter the independently rendered river target.
            changed = deepcopy(rows)
            changed[3]["images"][0] = image(0,21)
            self.assertEqual(verify(changed)["river"]["result"], "verified")
            changed[1]["images"][1] = image(1,22)
            self.assertEqual(verify(changed)["primary"]["result"], "inconclusive")
            changed[3]["images"][1] = rows[0]["images"][1]
            self.assertEqual(verify(changed)["river"]["result"], "inconclusive")
            changed[6]["images"][2] = image(2,23)
            self.assertEqual(verify(changed)["primaryShadow"]["drift"], ["primaryShadow"])
            missing = deepcopy(rows)
            for row in missing:
                row["images"][3] = dict(status="copy-unavailable", sha="")
            result = verify(missing)
            self.assertEqual([result[k]["result"] for k in ("primary","river","riverShadow")],
                             ["verified","inconclusive","inconclusive"])
            # Color needs RGB evidence and an observed stable same-lens shadow.
            missing = deepcopy(rows)
            missing[1]["images"][2] = dict(status="copy-unavailable",sha="")
            self.assertEqual(verify(missing)["primary"]["result"], "inconclusive")
            missing[1]["images"][2] = rows[1]["images"][2]
            missing[1]["images"][3] = dict(status="copy-unavailable",sha="")
            self.assertEqual(verify(missing)["primary"]["result"], "verified")
            # A stable reflected color is the observable boundary. Even
            # with the primary shadow available, a lost river image leaves
            # the source of primary RGB changes unresolved.
            missing[1]["images"][1].update(status="readback-failed",sha="")
            self.assertEqual(verify(missing)["primary"]["result"], "inconclusive")
            bad = deepcopy(rows)
            bad[1]["images"][0] = image(0, b"\1"*6 + b"\2"*2 + b"\1"*24)
            self.assertEqual(verify(bad)["primary"]["result"], "inconclusive")
            for i, data in ((0, b"\0\x7c"*16), (2,b"\0\0\xc0\x7f"*4)):
                bad = deepcopy(rows)
                bad[2*i+1]["images"][i] = image(i,data)
                with self.assertRaises(ValueError):
                    verify(bad)
            (output / (rows[0]["images"][1]["sha"]+".raw")).write_bytes(b"changed")
            with self.assertRaisesRegex(ValueError, "hash mismatch"):
                verify(rows)

    def test_walker_omissions_require_finite_distinct_color_or_depth_values(self):
        # The held draw oracle needs actual values even when a new camera
        # format or GPU changes the byte representation of zero.
        import struct
        for fmt,word in (("R32_SFloat","<f"), ("R16G16B16A16_SFloat","<4e")):
            zero = bytes(struct.calcsize(word))
            sign = bytearray(zero)
            sign[len(sign)-1 if word=="<f" else 1] = 128
            self.assertEqual(graphics._walker_signal(zero,fmt),graphics._walker_signal(sign,fmt))
        packed = "B10G11R11_UFloatPack32"
        self.assertNotEqual(graphics._walker_signal(bytes(4),packed),graphics._walker_signal(b"\1\0\0\0",packed))
        for shift in (6,17,27):
            with self.assertRaisesRegex(ValueError, "Nonfinite"):
                graphics._walker_signal(struct.pack("<I",31 << shift),packed)


    def test_resident_interval_excludes_warmup_and_permits_retained_pages(self):
        from test_watch import walker_snapshot
        start, end = walker_snapshot(4, 1), walker_snapshot(6, 2)
        measured = graphics.residency(end, start)
        self.assertEqual((measured["Readbacks"], measured["NativeRows"], measured["NativeMirrors"]), (2, 16, 0))
        # An unchanged publication uses existing rows, with no extra transfers.
        quiet = dict(end, **{k:start[k] for k in ("NativeDirtyRows", "DirtyRanges", "BytesUploaded",
                                                 "BytesCopied", "DensePublishes", "SweepCalls", "SweepBytes")},
                     StablePublishes=8, SharedPublishes=2, SharedInputBytes=8*64)
        self.assertEqual(graphics.residency(quiet, start)["BytesUploaded"], 0)
        for key in ("Readbacks", "NativeRows", "BytesUploaded", "BytesCopied", "DirtyRanges", "StablePublishes"):
            with self.subTest(key=key), self.assertRaises(ValueError):
                graphics.residency(dict(end, **{key:start[key]}), start)
        with self.assertRaises(ValueError):
            graphics.residency(dict(end, NativeDirtyRows=None), start)
        with self.assertRaises(ValueError):
            graphics.residency(start, end)


    def test_compact_uploads_require_indices_column_strides_and_drained_patch_pages(self):
        from test_watch import walker_snapshot
        # One patch per column. Only the sweep clears a retired slot.
        one = dict(walker_snapshot(1, 1), NativeSelections=512, NativeRows=1024, NativeDirtyRows=8,
                   DensePublishes=0, SparsePublishes=2, StablePublishes=0, DirtyRanges=5,
                   PoseCalls=2, SweepCalls=3, PoseBytes=4*292, SweepBytes=4*68+64,
                   BytesCopied=4*352, BytesUploaded=4*360+64, PatchRows=8, PatchIndexBytes=32,
                   PatchCopyBytes=4*360, PatchDispatches=2, PatchObserved=2, PatchCompletedPages=1,
                   PatchObservedTicks=100, PatchTicks=4)
        self.assertEqual(graphics.residency(one)["ClockFrequency"], one["ClockFrequency"])
        for key, bad in (("ClockFrequency", 0), ("ClockFrequency", True), ("UploadStrategy", "Merge"),
                         ("PatchRows", 7), ("PatchCopyBytes", 1408), ("PatchIndexBytes", 28), ("PatchObserved", 1),
                         ("PatchCompletedPages", 2), ("PatchObservedTicks", -1), ("SweepBytes", 272),
                         ("NativeDirtyRows", 7), ("PoseCalls", 1), ("DirtyRanges", 4), ("SharedPublishes", 1),
                         ("InputSeeds", 3), ("RepeatedPoseBytes", 1169), ("RepeatedDirtyRows", 9),
                         ("Waits", 1), ("BytesUploaded", 1440), ("BytesCopied", 1440)):
            with self.subTest(key=key), self.assertRaises(ValueError):
                graphics.residency(dict(one, **{key:bad}))
        for key, bad in (("ClockFrequency", 1), ("UploadStrategy", "Merge")):
            with self.assertRaisesRegex(ValueError, "changed"):
                graphics.residency(one, dict(walker_snapshot(0, 0), **{key:bad}))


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
        self.info.update(frameScope=graphics.FRAME_SCOPE, frameEdges=6)
        self.boundaries = []
        # Deliberately distinct GPU (kHz) and CPU (MHz) timebases.
        for j, (cycle, frame) in enumerate(self.frames):
            for end in (False, True):
                tick = (9900, 10100, 19890, 20130, 20170, 21100)[2*j+end]
                cameras = (0, 2, 2, 6, 6, 8)[2*j+end]
                ticket = cameras + 2*j + end + 1
                anchor = 30 if end else 3
                self.boundaries.append(dict(ticket=ticket, cycle=cycle, i=int(j==2), frame=frame, edge=4+end,
                    tick=frame if end else -1, cameras=cameras, order=(21 if j==1 else 1) if end else 0,
                    result=1, status=4, error=0, unityQueue=1, buffer=77+ticket, registry=4, issued=2, event=3,
                    gpuStart=(tick-1)/1000, gpuEnd=(tick+2)/1000, complete=29, probe=-1,
                    firstTick=tick, lastTick=tick+1, anchorGpu=anchor*1000, anchorCpu=anchor*10**6,
                    anchorLowNs=anchor*10**9, anchorHighNs=anchor*10**9,
                    witness=(1+ticket%255)*0x01010101, signpost=0, setPass=24, allocated=-1, memory=5000))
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
        if hasattr(self, "clock"):
            request["hostClock"] = self.clock
        (self.folder / "invocation.json").write_text(json.dumps(request))
        with (self.folder / "frames.csv").open("w", newline="") as f:
            writer = csv.writer(f)
            writer.writerow(("cycle", "pollFrame", "tick", "stamp", "firstSubmitStamp", "completeStamp", "gpuMs", "gpuEvidence"))
            for cycle, frame in self.frames:
                writer.writerow((cycle, frame, frame, *self.unity.get(frame, (0, 0, 0, 0, "Missing"))))
        if not self.info.get("triplet"):
            with (self.folder / "frame-gpu.csv").open("w", newline="") as f:
                edges = csv.DictWriter(f, fieldnames=graphics.FRAME_COLUMNS)
                edges.writeheader()
                edges.writerows(self.boundaries)
        (self.folder / "gpu-info.json").write_text(json.dumps(self.info))
        with (self.folder / "metal.csv").open("w", newline="") as f:
            extra = graphics.CONTROL_COLUMNS if self.info.get("triplet") else []
            writer = csv.DictWriter(f, fieldnames=graphics.CLOCK_COLUMNS + extra)
            writer.writeheader()
            writer.writerows(self.rows)
        return graphics.clock(self.folder, self.player, 1)

    def test_probe_callbacks_are_paired_separately_from_gameplay_lenses(self):
        previous = self.verify()
        self.assertIsNone(previous["probePairs"])
        for count in (0, 6):
            self.info.update(probeBegins=count, probeEnds=count)
            self.assertEqual(self.verify(), dict(previous, probePairs=count))
        for invalid in (dict(probeBegins=6), dict(probeEnds=0), dict(probeBegins=6, probeEnds=5),
                        dict(probeBegins=-1, probeEnds=-1), dict(probeBegins=True, probeEnds=1)):
            self.info.pop("probeBegins", None)
            self.info.pop("probeEnds", None)
            self.info.update(invalid)
            with self.subTest(invalid=invalid), self.assertRaisesRegex(ValueError, "reflection probe"):
                self.verify()

    def test_frame_clock_requires_complete_independent_edges(self):
        unavailable = self.verify()["queueFrames"]
        self.assertEqual(unavailable["status"], "inconclusive")
        self.assertIsNone(unavailable["queueElapsedMs"])
        for row in self.boundaries:
            row["probe"] = 1
        result = self.verify()
        self.assertIsNone(result["fullFrameGpuMs"])
        clock = result["queueFrames"]
        self.assertEqual((clock["status"], clock["completeFrames"]), ("verified", 2))
        self.assertAlmostEqual(clock["queueElapsedMs"]["total"], 239+929)
        self.assertIsNone(clock["gpuBusyMs"])
        self.assertEqual(clock["profiler"]["samples"], dict(setPass=2, memory=2, allocated=0))
        self.assertEqual(clock["signposts"]["emittedEdges"], 0)
        tail = self.boundaries[-1]
        tail["probe"] = -7
        self.assertIsNone(self.verify()["queueFrames"]["queueElapsedMs"])
        tail["probe"] = 1
        for key, bad in dict(ticket=3, cycle=0, i=0, frame=61, edge=4, tick=0, cameras=7, order=21,
                             result=-1, status=0, error=2, unityQueue=0, registry=5, witness=0, event=1,
                             firstTick=20000, lastTick=0, anchorGpu=0, anchorCpu=0, anchorLowNs=0,
                             gpuEnd=21.099, memory=-2).items():
            before, tail[key] = tail[key], bad
            with self.subTest(key=key), self.assertRaises(ValueError):
                self.verify()
            tail[key] = before
        self.boundaries.pop()
        with self.assertRaisesRegex(ValueError, "Missing Watch frame edge"):
            self.verify()

    def test_mach_step_needs_both_clocks_and_does_not_hide_stale_buffers(self):
        # A command buffer ending one host sample before the last stage
        # stamp. The counters are nanoseconds on a 125/3 ns grid.
        hz = 24_000_000
        for row in self.boundaries:
            row["probe"] = 1
            for key in ("firstTick", "lastTick", "anchorGpu"):
                row[key] *= 10**6
            row["anchorCpu"] = row["anchorGpu"]
        tail = self.boundaries[-1]
        at = round(tail["lastTick"] * hz / 10**9)
        tail["gpuEnd"] = (at - 1) / hz
        with self.assertRaisesRegex(ValueError, "outside its completed buffer"):
            self.verify()
        self.clock = dict(implementation="mach_absolute_time()", resolution=1 / hz)
        self.assertEqual(self.verify()["queueFrames"]["commonClockFramesIncludingWarmup"], 3)
        for key, bad in (("gpuEnd", (at - 2) / hz), ("anchorCpu", tail["anchorCpu"] + 1),
                         ("firstTick", tail["firstTick"] + 1), ("gpuEnd", (at - .5) / hz)):
            before, tail[key] = tail[key], bad
            with self.subTest(key=key), self.assertRaisesRegex(ValueError, "outside its completed buffer"):
                self.verify()
            tail[key] = before
        self.clock["resolution"] = float("inf")
        with self.assertRaisesRegex(ValueError, "host clock"):
            self.verify()

    def test_camera_must_execute_inside_frame_even_if_tags_are_valid(self):
        for row in self.boundaries:
            row["probe"] = 1
        self.rows[-1].update(gpuStart=22, gpuEnd=23, complete=24)
        with self.assertRaisesRegex(ValueError, "Stale camera"):
            self.verify()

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
        self.boundaries[-1].update(issued=20.25, event=20.25)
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
        self.info.update(triplet=True, frameEdges=0, events=2*len(self.frames), polls=len(self.frames), mirrors=0)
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
