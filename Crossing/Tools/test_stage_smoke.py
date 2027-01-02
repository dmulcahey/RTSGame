"""Negative controls for the package gate and offscreen completion. Never start a player."""
from contextlib import redirect_stdout
import csv
import io
import json
import os
import re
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

    def setUp(self):
        # Independent, synthetic local-settings output. No managed build,
        # player or personal settings access in the light preflight.
        self.limits = dict(Version=52, LandFields=64, Extension=65, Fields=66,
                           MinX=-1747000, MaxX=1759000, OriginX=6000, LowestY=-1397000,
                           MaxY=45000, BasinEnd=1047000, StationStep=2000, MaxStation=12000,
                           CompactInset=40000, CatchmentBelts=6, WidestLand=1147000,
                           ShelfReach=348000, FlankReach=600000, Offing=6000, Reach=354000,
                           ReturnWidth=606000, StandOff=10200, SoundingMargin=16000)
        self.stage = dict(limits=self.limits, guardSpeedMmPerSecond=120000, aimRevision=3,
                          patrolGeometry="7"*64, groundedGeometry="7"*64, standardRules="DEF01234")
        defaults = dict(hdr=0, pacing=0, quality=1, dynamicResolution=1, workload=3, qualityFloor=75)
        self.authority = dict(stage=self.stage, batch=False, ordinaryDefaults=False,
                              fields=[dict(key=k, initial=v, value=v, locked=False) for k,v in defaults.items()],
                              effective="".join(f"{k}={v}\n" for k,v in defaults.items()))
        self.export = smoke.compiled_settings
        self.inspect = self.enterContext(patch.object(smoke, "compiled_settings",
                                                      side_effect=lambda project: json.dumps(self.authority).encode()))

    def test_stage_route_requires_explicit_options(self):
        import contextlib
        import io
        with tempfile.TemporaryDirectory() as temp:
            options = ["stage_smoke.py", "--build-log", "unused", "--out", str(Path(temp).resolve()/"new")]
            with patch.object(smoke.release, "read_stage_receipt", side_effect=RuntimeError("receipt boundary")) as built:
                for args in (["--menu", "--inst"], ["--men"], ["--sol"]):
                    errors = io.StringIO()
                    with patch.object(smoke.sys, "argv", options + args), \
                            contextlib.redirect_stderr(errors), self.assertRaises(SystemExit) as rejected:
                        smoke.main()
                    self.assertEqual(rejected.exception.code, 2)
                    self.assertIn("unrecognized arguments", errors.getvalue())
                built.assert_not_called()
                with patch.object(smoke.sys, "argv", options + ["--menu", "--installed"]), \
                        self.assertRaisesRegex(RuntimeError, "receipt boundary"):
                    smoke.main()
                built.assert_called_once_with(Path("unused"))

    def test_offline_build_verifies_raw_evidence_and_current_stage(self):
        from PIL import Image

        parent = Path(self.enterContext(tempfile.TemporaryDirectory())).resolve()
        project, proof = parent / "source", parent / "proof"
        project.mkdir(mode=0o700)
        proof.mkdir(mode=0o700)
        self.copy_menu_inputs(project)
        harness = "Crossing/Tools/stage_smoke.py"
        (project / harness).write_bytes(Path(smoke.__file__).read_bytes())
        actual_files = {key: smoke.sha(project / key) for key in smoke.MENU_INPUTS}
        executables = sorted(key for key in actual_files if os.access(project / key, os.X_OK))
        lock = project / "Crossing/Builds/Tools/stage.lock"
        lock.parent.mkdir(parents=True)
        lock.touch()
        seal = project / smoke.workspace.SEAL
        seal.write_text(json.dumps(dict(version=1, path=str(project), device=project.stat().st_dev,
                                        inode=project.stat().st_ino, files=actual_files, executables=executables,
                                        privateSources="c"*64)))
        source = smoke.sha(seal)
        files = {"Contents/" + smoke.release.HOST: ["file", 1, "a"*64, 0o700]}
        package = (files, "b"*40, "c"*64)
        self.enterContext(patch.object(smoke.release.source_rights, "inventory_id", return_value="c"*64))
        signed = smoke.release.package_receipt(*package)
        (proof / "sign.log").write_text("Ordinary sign output\n" + json.dumps(signed) + "\n")
        (proof / "after-inputs.json").write_text("{}")
        lifecycle, menu = proof / "smoke", proof / "menu"
        captures = menu / "menu"
        lifecycle.mkdir()
        captures.mkdir(parents=True)
        for route in (lifecycle, menu):
            (route / "process.log").write_text("Normal process output\n")
        lifecycle_log = lifecycle / "unity.log"
        lifecycle_log.write_text(LOBBY +
            "Stage smoke IL2CPP Metal NativeGraphicsJobs seed=905595137 board=A0001111 stamp=10000000B0001111 invalid=refused "
            "tick=32 guard=12 woodland=0 health=9->4 inputs=8 replay=" + "A"*64 +
            " retired=2 save=confirmed refusal=reported reads=revoked closed=combined\n"
            "Input System module state changed to: Shutdown.\n")
        life_receipt = lifecycle / "receipt.json"
        save = lifecycle / smoke.LIFECYCLE_SAVE
        save.write_bytes(b"isolated lifecycle bytes")
        life_receipt.write_text(json.dumps(smoke.lifecycle_report(lifecycle, signed)))

        contract = smoke.survey_contract(project)
        survey = smoke.fresh_survey(project, contract=contract)
        menu_log = menu / "unity.log"
        menu_log.write_text(self.menu_log(survey))
        (captures / "settings.txt").write_text(self.authority["effective"])
        (captures / "menu.rcm").write_bytes(b"synthetic decoder input")
        poses = [dict(frame=i, tick=i+1, applied=2, x=i-200 if i>89 else -200,
                      y=49, z=40, fov=39, range=65, scale=1, width=24, height=16,
                      qx=.35, qy=0, qz=0, qw=.94) for i in range(smoke.MENU_TICKS)]
        for i in (330, 540):
            poses[i].update(range=survey["width"]+100, x=0)
        poses[390]["range"] = 35
        poses[462]["range"] = 5.9
        frames = captures / "frames.csv"
        with frames.open("w") as output:
            writer = csv.DictWriter(output, fieldnames=list(poses[0]))
            writer.writeheader()
            writer.writerows(poses)
        self.enterContext(patch.object(smoke, "STAGE_CAPTURE_SIZE", (24, 16)))
        for i in range(0, smoke.MENU_TICKS, 2):
            with Image.new("RGB", (24, 16)) as image:
                image.putpixel((i % 24, 0), (127, i % 255, 0))
                image.save(captures / f"menu-{i:03}.png")

        checked_settings, checked_replay = menu / smoke.WATCH_SETTINGS, menu / smoke.WATCH_REPLAY
        checked_settings.write_bytes(contract[1])
        checked_replay.write_text(json.dumps(self.recorded_menu(survey)))
        report = smoke.menu_report(menu, signed, None, project, False, contract=contract)
        report["freshSurvey"] = dict(survey, verifiedRecordingSHA256=smoke.sha(captures / "menu.rcm"),
                                     sourceSealSHA256=source, settingsSHA256=smoke.sha(checked_settings),
                                     recordingCheckSHA256=smoke.sha(checked_replay))
        receipt = menu / "receipt.json"
        receipt.write_text(json.dumps(report))
        build_log = parent / "build.log"
        build_log.write_text(
            f"Stage local preflight passed in 1.0s, seal {source}\n"
            f"Stage evidence {proof}\n"
            "Ordinary build output and unrelated notes\n"
            f"Stage offline lifecycle {smoke.sha(life_receipt)}\n"
            f"Stage offline watch {smoke.sha(receipt)}\n"
            "Stage local build verified in 3.0s\n")
        invocation = build_log.read_bytes()

        def inputs(root, *, staged, private_sources):
            self.assertEqual(root, project)
            self.assertIsNone(staged)
            self.assertEqual(private_sources, "c"*64)
            return {key: smoke.sha(root / key) for key in actual_files}, executables

        self.enterContext(patch.dict(os.environ))
        os.environ.pop(smoke.stage_guard.INHERITED, None)
        self.enterContext(patch.object(smoke.workspace, "_checked_files", side_effect=inputs))
        self.enterContext(patch.object(smoke.toolchain, "resolve", return_value={"paths": {}}))
        self.enterContext(patch.object(smoke.player_native, "Bindings", return_value=self.bindings))
        inspect = self.enterContext(patch.object(smoke.release, "inspect", return_value=package))
        no_player = self.enterContext(patch.object(smoke.isolation, "command", side_effect=AssertionError("launch")))
        self.inspect.reset_mock()

        def offline(*options):
            args = ["stage_smoke.py", "--verify-build", str(proof), "--build-log", str(build_log),
                    "--project", str(project), *options]
            with patch.object(smoke.sys, "argv", args), redirect_stdout(io.StringIO()) as output:
                smoke.main()
            return json.loads(output.getvalue())

        self.assertEqual(offline(), dict(sourceSealSHA256=source, signed=signed, lifecycle="verified",
                                         route="fresh Watch AI vs AI", viewer="public", frames=541, board="A0001111"))
        inspect.assert_called_once_with(project / "Crossing/Builds/Stage" / smoke.release.APP, {}, bindings=self.bindings)
        inspect.reset_mock()
        with self.assertRaisesRegex(ValueError, "ordinary build routes only"):
            offline("--solo")
        for change, diagnostic in (
                (lambda raw: raw.replace(source.encode(), b"0"*64), "Wrong or stale Stage source seal"),
                (lambda raw: raw + b"Stage offline watch " + b"0"*64 + b"\n", "duplicate build anchor"),
                (lambda raw: raw.replace(str(proof).encode(), str(menu).encode()), "Wrong or incomplete Stage invocation"),
                (lambda raw: raw.replace(b"Stage local build verified", b"Stage local build started"), "Missing, malformed or duplicate")):
            try:
                build_log.write_bytes(change(invocation))
                with self.assertRaisesRegex(ValueError, diagnostic):
                    offline()
            finally:
                build_log.write_bytes(invocation)

        for file, change, diagnostic in (
                (receipt, lambda raw: raw.replace(b'"installed": false', b'"installed": 0'), "Fresh Watch receipt"),
                (receipt, lambda raw: raw.replace(b'"sourceSealSHA256": "' + source.encode(), b'"sourceSealSHA256": "' + b"0"*64),
                 "Fresh Watch receipt"),
                (proof / "after-inputs.json", lambda raw: b'{"invented":1}', "Stage import writes differ"),
                (proof / "sign.log", lambda raw: raw.replace(b"b"*40, b"d"*40), "Lifecycle receipt"),
                (project / smoke.BOARD, lambda raw: raw + b"\n", "Staged input changed"),
                (save, lambda raw: raw + b"changed", "Lifecycle receipt does not match"),
                (save, lambda raw: b"", "empty isolated save"),
                (lifecycle_log, lambda raw: raw.replace(b"seed=905595137", b"seed=1"), "Wrong Stage lifecycle seed"),
                (captures / "menu-462.png", lambda raw: (captures / "menu-084.png").read_bytes(),
                 "Repeated required menu view"),
                (lifecycle_log, lambda raw: raw.replace(b"reads=revoked", b"reads=held"), "Incomplete Stage run"),
                (menu_log, lambda raw: raw.replace(b"pov=-1", b"pov=0"), "Missing, malformed or duplicate menu evidence"),
                (menu_log, lambda raw: raw.replace(b"repeated=False", b"repeated=True"), "Wrong entropy source"),
                (menu_log, lambda raw: raw + b"Stage solo draw=-7\n", "Mixed Stage routes"),
                (checked_replay, lambda raw: raw.replace(b"10000000B0001111", b"11000000B1001111"), "Menu recording SurveyStamp"),
                (frames, lambda raw: b"\n".join(raw.splitlines()[:-1]), "Missing menu frames")):
            with self.subTest(file=file.name, diagnostic=diagnostic):
                before = file.read_bytes()
                after = change(before)
                self.assertNotEqual(before, after)
                try:
                    file.write_bytes(after)
                    with self.assertRaisesRegex(ValueError, diagnostic):
                        offline()
                finally:
                    file.write_bytes(before)

        frame = captures / "menu-054.png"
        before = frame.read_bytes()
        frame.unlink()
        try:
            with self.assertRaisesRegex(ValueError, "Wrong set of menu captures"):
                offline()
            frame.symlink_to(captures / "menu-056.png")
            with self.assertRaisesRegex(ValueError, "Link in"):
                offline()
        finally:
            if frame.is_symlink():
                frame.unlink()
            frame.write_bytes(before)
        inspect.assert_not_called()

        # Rehashing a real raw change into its receipt leaves the independent invocation digest unchanged.
        old_receipt = receipt.read_bytes()
        with Image.new("RGB", (24, 16), (1, 2, 3)) as image:
            image.putpixel((8, 4), (5, 6, 7))
            image.save(frame)
        try:
            altered = json.loads(old_receipt)
            altered["evidence"][frame.name] = smoke.sha(frame)
            receipt.write_text(json.dumps(altered))
            with self.assertRaisesRegex(ValueError, "Fresh Watch receipt differs from its invocation"):
                offline()
        finally:
            frame.write_bytes(before)
            receipt.write_bytes(old_receipt)

        # Agreeing reports and sign logs cannot substitute for inspecting the actual package.
        inspect.return_value = files, "d"*40, "c"*64
        with self.assertRaisesRegex(ValueError, "Signed Stage mismatch.*cdhash"):
            offline()
        inspect.return_value = package
        self.assertEqual(offline()["frames"], 541)
        no_player.assert_not_called()
        self.inspect.assert_not_called()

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
                "Stage smoke IL2CPP Metal NativeGraphicsJobs seed=905595137 board=A0001111 stamp=10000000B0001111 invalid=refused "
                "tick=32 guard=12 woodland=0 health=9->4 inputs=8 replay="+"A"*64+" retired=2 save=confirmed refusal=reported reads=revoked closed=combined\n"
                "Input System module state changed to: Shutdown.\n")
        result = smoke.results(text)
        self.assertEqual((result["guard"], result["woodland"], result["woodlandDamage"]), (12, 0, 5))
        self.assertEqual(result["closed"], "combined")
        self.assertEqual((result["save"], result["refusal"], result["reads"]), ("confirmed", "reported", "revoked"))
        for original, changed in (("IL2CPP","other"), ("Metal","Null"), ("ClientWorkerNativeJobs","NonThreaded"),
                                  (" stamp=10000000B0001111",""), ("B0001111","B0001110"), ("seed=905595137","seed=1"),
                                  ("refused","accepted"), ("health=9->4","health=9->9"), ("health=9->4","health=9->10"),
                                  ("guard=12","guard=0"), ("woodland=0","actor=0"), ("retired=2","retired=1"),
                                  ("save=confirmed", "save=unknown"), ("refusal=reported", "refusal=lost"),
                                  ("closed=combined", "closed=lost"), ("reads=revoked", "reads=held"),
                                  ("Shutdown.","ShutdownInProgress."), ("tick=32","tick=0")):
            with self.subTest(field=original), self.assertRaises(ValueError):
                smoke.results(text.replace(original, changed))
        for tail in (text, "Leak Detected: native array\n", "InvalidOperationException: failure\n",
                     "TimeoutException: Stage tick= orders=0/0 status= save= retired=2 sheet=Lobby "
                     "busy=False pending=True draining=False\n"):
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

    @staticmethod
    def menu_log(survey):
        catalogue = ",".join(f"{key}:{value}" for key, value in survey["localDefaults"].items())
        return (LOBBY+
                f"Stage geometry marginMm={survey['marginMm']} topMm={survey['topMm']} bottomMm={survey['bottomMm']} "
                f"expectedWidth={survey['width']} expectedHeight={survey['height']} expectedBoard=A0001111 expectedStamp=10000000B0001111 "
                "directDraw=True rejectInvalid=True playable=True "
                "sameSurvey=True sameLots=True sameRoots=True sameCrossing=True expanded=True rich=True "
                "freePlacement=True mainReaches=9 channelDriftMm=52000 cliffWalls=31\n"
                f"Stage defaults ordinary=True defaults=True standardRules=DEF01234 guardSpeedMmPerSecond={survey['guardSpeedMmPerSecond']} "
                f"local={catalogue}\n"
                f"Stage menu draws=-7,1 repeated=False board=A0001111 stamp=10000000B0001111 v={survey['version']} "
                f"width={survey['width']} height={survey['height']} relief=True pov=-1 rules=DEF01234 sky=Day quality=PC\n"
                f"Stage terrain bankVertices=84000 bankIndices=120000 bankTriangles=40000 bankWidthMm={survey['marginMm']*2} "
                "channelVertices=32000 channelIndices=90000 channelTriangles=30000 "
                f"channelEndMm={survey['basinEndMm']} channelSpanMm=131000 habitat=True heights=True foliage=True\n"
                "Stage landform acrossMm=700 alongMm=1020 shoreRiseMm=3250 dry=True approach=-200000,-389000\n"
                "Stage ground floor=True litter=True ballast=True loam=True track=True shader=Crossing/ValleySurface\n"
                "Stage woodland frame=144 at=-230000,-326000 crowns=12 water=0 dry=21 pixels=unknown\n"
                "Stage shore frame=204 at=-225000,-382000 crowns=1 water=11 dry=9 pixels=unknown\n"
                "Stage inspection patrol=13 seat=0 at=-201000,-32000\n"
                "Stage highland sampled=7 mainCrownViews=2 overviewCrownViews=2 pixels=unknown\n"
                "Stage menu complete frames=541 tick=541 applied=2 replay="+"A"*64+" lobby=True\n"
                "Input System module state changed to: Shutdown.\n")

    @staticmethod
    def recorded_menu(survey):
        return dict(BoardVersion=survey["version"], layoutVersion=survey["version"],
                    BoardCode="A0001111", SurveyStamp="10000000B0001111", Seed=(-7 & 0x7fffffff),
                    guardSpeedMmPerSecond=survey["guardSpeedMmPerSecond"],
                    aimRevision=survey["aimRevision"], patrolGeometry=survey["patrolGeometry"],
                    paired=True, FreeSites=True, CanWatch=True, Solo=False, Staged=False,
                    rules="DEF01234", StartTick=0, EndTick=541, InputCount=2, FinalFingerprint="A"*64)

    @staticmethod
    def copy_menu_inputs(project):
        for key in smoke.MENU_INPUTS:
            item = project / key
            item.parent.mkdir(parents=True, exist_ok=True)
            item.write_bytes((smoke.ROOT / key).read_bytes())
            item.chmod((smoke.ROOT / key).stat().st_mode & 0o700)

    def test_solo_requires_ground_command_and_return(self):
        # A successful menu hit, accepted request or Watch-only replay
        # cannot establish control of the worker in a fresh Skirmish.
        survey = smoke.fresh_survey(smoke.ROOT)
        log = self.menu_log(survey)
        text = (log.split("Stage menu draws=", 1)[0]+
                "Stage solo draw=-7 repeated=False board=A0001111 stamp=10000000B0001111 "
                f"v={survey['version']} width={survey['width']} height={survey['height']} seat=0 rules=DEF01234\n"
                "Stage solo worker=3 at=-120000,4000 target=-124000,4000 issued=2 accepted=3 moved=7 "
                "to=-120250,4000 tick=65 applied=8 replay="+"A"*64+" blocked=True ai=True lobby=True\n"
                "Input System module state changed to: Shutdown.\n")
        result = smoke.menu_result(text, solo=True)
        self.assertFalse(result["repeated"])
        reroll = text.replace("repeated=False", "repeated=True")
        self.assertTrue(smoke.menu_result(reroll, [-7], solo=True)["repeated"])
        for raw, draws in ((text, [-7]), (reroll, None), (reroll, [-6]), (reroll, [-7, 1])):
            with self.subTest(draws=draws), self.assertRaises(ValueError):
                smoke.menu_result(raw, draws, solo=True)
        self.assertEqual((result["worker"], result["target"], result["moved"]), (3, [-124000, 4000], 7))
        for before, after in (("draw=-7", "draw=3,4"), ("seat=0", "seat=1"), ("accepted=3", "accepted=1"),
                              ("moved=7", "moved=3"), ("moved=7", "moved=80"), ("-120250", "-120000"),
                              ("-120250", "-119990"), ("blocked=True", "blocked=False"),
                              ("ai=True", "ai=False"), ("lobby=True", "lobby=False"),
                              ("expectedStamp=10000000B0001111", "expectedStamp=2000000080001111")):
            with self.subTest(before=before), self.assertRaises(ValueError):
                smoke.menu_result(text.replace(before, after), solo=True)
        with self.assertRaises(ValueError):
            smoke.menu_result(log, solo=True)
        with self.assertRaises(ValueError):
            smoke.menu_result(log.replace(" lobby=True", ""))
        with self.assertRaises(ValueError):
            smoke.menu_result(text, [1,2], solo=True)
        with tempfile.TemporaryDirectory() as tmp, patch.object(smoke.subprocess, "check_output") as verify:
            path = Path(tmp).resolve() / "solo.rcm"
            path.write_bytes(b"controlled Solo recording")
            report = dict(result=result, evidence={path.name: smoke.sha(path)})
            replay = dict(self.recorded_menu(survey), Solo=True, Seed=None, EndTick=65, InputCount=8)
            verify.return_value = json.dumps(replay)
            smoke.verify_menu_recording(smoke.ROOT, path, report)
            for field, bad in (("Solo", False), ("Staged", True), ("Seed", 99),
                               ("SurveyStamp", "2000000080001111"), ("FinalFingerprint", "B"*64)):
                with self.subTest(field=field), self.assertRaises(ValueError):
                    verify.return_value = json.dumps({**replay, field: bad})
                    smoke.verify_menu_recording(smoke.ROOT, path, report)

    def test_host_needs_two_private_seats_and_completed_orders(self):
        # A Solo helper or the ordinary Watch game can report the same map
        # label. Exercise rejection here without launching either client.
        survey = smoke.fresh_survey(smoke.ROOT)
        log = self.menu_log(survey)
        text = (log.split("Stage menu draws=", 1)[0]+
                "Stage host draw=-7 repeated=False board=A0001111 stamp=10000000B0001111 "
                f"v={survey['version']} width={survey['width']} height={survey['height']} seat=0 rules=DEF01234\n"
                "Stage host guest=1 stamp=10000000B0001111 rules=DEF01234 "
                "loopback=True private=True ready=True pause=refused issued=2 paid=3 alloy=40 "
                "reserved=10 guestTick=5 tick=8 applied=5 replay="+"A"*64+" retired=1 lobby=True\n"
                "Input System module state changed to: Shutdown.\n")
        result = smoke.menu_result(text, host=True)
        self.assertEqual((result["seats"], result["guestTick"], result["tick"]), ([0, 1], 5, 8))
        for old, bad in (("seat=0", "seat=1"), ("guest=1", "guest=0"),
                         ("guest=1 stamp=10000000B0001111", "guest=1 stamp=2000000080001111"),
                         ("rules=DEF01234 loopback", "rules=DEF01235 loopback"),
                         ("repeated=False", "repeated=True"), ("loopback=True", "loopback=False"),
                         ("private=True", "private=False"), ("ready=True", "ready=False"),
                         ("pause=refused", "pause=accepted"), ("issued=2", "issued=0"), ("paid=3", "paid=1"),
                         ("alloy=40", "alloy=0"), ("reserved=10", "reserved=0"), ("applied=5", "applied=4"),
                         ("guestTick=5", "guestTick=3"), ("guestTick=5", "guestTick=9"),
                         ("retired=1", "retired=0"), ("lobby=True", "lobby=False"), ("Shutdown.", "")):
            with self.subTest(change=bad), self.assertRaises(ValueError):
                smoke.menu_result(text.replace(old, bad), host=True)
        for raw, flags in ((log, dict(host=True)), (text, {}), (text, dict(solo=True)),
                           (text, dict(host=True, solo=True)), (text, dict(host=True, draws=[-7]))):
            with self.subTest(flags=flags), self.assertRaises(ValueError):
                smoke.menu_result(raw, **flags)
        with tempfile.TemporaryDirectory() as tmp, patch.object(smoke.subprocess, "check_output") as verify:
            path = Path(tmp).resolve() / "host.rcm"
            path.write_bytes(b"controlled Host recording")
            report = dict(result=result, evidence={path.name: smoke.sha(path)})
            replay = dict(self.recorded_menu(survey), SeatCount=2, Seed=None, EndTick=8, InputCount=5)
            verify.return_value = json.dumps(replay)
            smoke.verify_menu_recording(smoke.ROOT, path, report)
            for field, bad in (("SeatCount", 3), ("SeatCount", 2.0), ("Solo", True), ("paired", False),
                               ("Staged", True), ("Seed", 99), ("rules", "DEF01235"), ("EndTick", 7),
                               ("SurveyStamp", "2000000080001111"), ("FinalFingerprint", "B"*64)):
                with self.subTest(field=field), self.assertRaises(ValueError):
                    verify.return_value = json.dumps({**replay, field: bad})
                    smoke.verify_menu_recording(smoke.ROOT, path, report)

    def test_ordinary_menu_needs_real_bank_materials(self):
        # A valid signed build can ship the assets but skip the floor or
        # a scan on a default roll. Keep this independent of Watch.
        survey = smoke.fresh_survey(smoke.ROOT)
        version = survey["version"]
        text = self.menu_log(survey)
        result = smoke.menu_result(text)
        self.assertEqual(result["draws"], [-7, 1])
        self.assertEqual(result["surveyStamp"], "10000000B0001111")
        # Different surveys can carry the same eight-character player label.
        self.assertEqual(smoke.survey_code("2000000080001111"), result["board"])
        for marker in ("stamp", "expectedStamp"):
            old = f" {marker}=10000000B0001111"
            for bad in ("", f" {marker}=2000000080001111", old.lower(), old[:-1]):
                with self.subTest(marker=marker, bad=bad), self.assertRaises(ValueError):
                    smoke.menu_result(text.replace(old, bad))
        with self.assertRaises(ValueError):
            smoke.menu_result(text.replace("10000000B0001111", "10000000B0001110"))
        self.assertEqual(result["landform"]["alongMm"], 1020)
        self.assertEqual(result["inspection"]["patrol"], 13)
        for old in (version - 1, version + 1):
            with self.subTest(version=old), self.assertRaisesRegex(ValueError, "menu map"):
                smoke.menu_result(self.menu_log({**survey, "version": old}))
        repeat = text.replace("repeated=False", "repeated=True")
        self.assertTrue(smoke.menu_result(repeat, [-7, 1])["repeated"])
        with self.assertRaisesRegex(ValueError, "entropy"):
            smoke.menu_result(repeat, [-7, 2])
        for key in ("floor", "litter", "ballast", "loam", "track"):
            with self.subTest(key=key), self.assertRaisesRegex(ValueError, "presentation fallback"):
                smoke.menu_result(text.replace(key+"=True", key+"=False"))
        for original, changed in ((" loam=True track=True", ""), ("pov=-1", "pov=0"), ("relief=True", "relief=False"),
                                  ("sky=Day", "sky=Night"),
                                  ("acrossMm=700", "acrossMm=0"), ("alongMm=1020", "alongMm=0"),
                                  ("shoreRiseMm=3250", "shoreRiseMm=0"), ("dry=True", "dry=False"),
                                  ("crowns=12", "crowns=0"), ("water=11", "water=0"),
                                  ("water=11", "water=22"), ("dry=9 pixels", "dry=0 pixels"),
                                  ("-225000,-382000", "-230000,-326000"),
                                  ("woodland frame=144", "woodland frame=204"),
                                  ("patrol=13", "patrol=0"), ("seat=0", "seat=-1"),
                                  ("quality=PC", "quality=Mobile"), ("Crossing/ValleySurface", "Fallback"),
                                  ("tick=541", "tick=1"), ("applied=2", "applied=0"), ("Shutdown.", "Stopping.")):
            with self.subTest(key=original), self.assertRaises(ValueError):
                smoke.menu_result(text.replace(original, changed))
        with self.assertRaises(ValueError):
            smoke.menu_result(text+text)

    def test_woodlot_and_reflected_trees_cannot_replace_highland_draws(self):
        text = self.menu_log(smoke.fresh_survey(smoke.ROOT))
        key = "Stage highland sampled=7 mainCrownViews=2 overviewCrownViews=2 pixels=unknown"
        self.assertEqual(smoke.menu_result(text)["highland"],
                         dict(sampled=7, mainCrownViews=2, overviewCrownViews=2, pixels=None))
        for bad in ("", key.replace("mainCrown", "reflectionCrown"), key.replace("sampled=7", "sampled=6"),
                    key.replace("overviewCrownViews=2", "overviewCrownViews=0"), key.replace("pixels=unknown", "pixels=1"),
                    key.replace("mainCrownViews=2", "mainCrownViews=1"), key.replace("mainCrownViews=2", "mainCrownViews=8")):
            with self.subTest(bad=bad), self.assertRaises(ValueError):
                smoke.menu_result(text.replace(key, bad))

    # StageRealtime exercises a live desk between submissions. These small
    # CPU fixtures protect the trace contract without idle timing targets or
    # a second player. Revise with the producer if publication semantics change.
    def realtime_case(self, size="3472x2266", *, solo=False, compact=False):
        survey = smoke.fresh_survey(smoke.ROOT, compact=compact)
        base = self.menu_log(survey)
        if solo:
            phases = "deploy deploy start start order moved".split()
            text = (base.split("Stage menu draws=", 1)[0] +
                    "Stage solo draw=-7 repeated=False board=A0001111 stamp=10000000B0001111 "
                    f"v={survey['version']} width={survey['width']} height={survey['height']} seat=0 rules=DEF01234\n"
                    "Stage Solo pick worker=3 cardBlocked=True changed=True target=-124000,4000\n"
                    "Stage Solo projected worker=3 start=220,540 moved=221,541 frame=5\n"
                    "Stage solo worker=3 at=-120000,4000 target=-124000,4000 issued=3 accepted=4 moved=6 "
                    "to=-120250,4000 tick=22 applied=8 replay=" + "A"*64 + " blocked=True ai=True lobby=True\n")
        else:
            phases = "opening opening woodland pan pan shore reverse reverse return zoom zoom west west east east".split()
            text = ("Stage roll entropy=-7,1 board=A0001111 stamp=10000000B0001111\n" +
                    base.split("Stage inspection", 1)[0].replace("frame=144", "frame=2").replace("frame=204", "frame=5")
                    .replace("at=-225000,-382000", "at=-206000,-326000") +
                    "Stage Watch activity start=1 tick=6 moved=2\n"
                    "Stage Watch clock polls=15 elapsedMicros=1210000 clippedMicros=50000 maxGap=250000\n"
                    "Stage Watch displayed tick=8 applied=2 pov=1\n"
                    "Stage menu complete frames=15 tick=10 applied=3 replay=" + "A"*64 + " lobby=True\n")
            if compact:
                text = "Stage compact selected board=A0001111 stamp=10000000B0001111\n" + text
            text += (f"Stage Watch key map={'Compact' if compact else 'Random'} frames=15 elevationMd=26000 "
                     "bearingMd=34000 soft=True shadowOnlyFloor=60 pixels=unknown\n")
        text += (f"Stage routing frames={len(phases)} indices=300 main=240 mirror=120 saved=60 fitted=20 errors=0\n"
                 f"Stage realtime route={'Solo' if solo else 'Watch'} size={size} workers=12 audioRate=48000 "
                 f"dsp=1.350000 frames={len(phases)}\nInput System module state changed to: Shutdown.\n")
        width, height = map(int, size.split("x"))
        rows = []
        for i, phase in enumerate(phases):
            rows.append(dict(frame=i, unity=31+i, phase=phase,
                             pov=0 if solo else {"west": 0, "east": 1}.get(phase, -1),
                             tick=[0,0,2,3,4,6][i] if solo else i//2+1,
                             applied=-1 if solo else 1+int(i>=6), sent=[0,1,1,1,2,2][i] if solo else 0,
                             decided=[0,0,1,1,1,2][i] if solo else 0, submission=i+9, time=4.0+i*.07,
                             x=-120 if solo else [0,0,10,18,26,34,26,18,10,10,10,10,0,0,30][i],
                             y=40, z=30, qx=0, qy=0, qz=0, qw=1, fov=39, range=35 if phase=="zoom" else 65,
                             scale=1, width=width, height=height, actors=18, fog=1, complete=1, hud=1,
                             pollMicros=0 if solo or not i else 300000 if i==4 else 70000))
        return text, rows

    @staticmethod
    def trace(path, rows):
        with path.open("w", newline="") as stream:
            writer = csv.DictWriter(stream, fieldnames=rows[0])
            writer.writeheader()
            writer.writerows(rows)
        return path

    def test_realtime_failures_survive_clean_quit(self):
        size = "3472x2266"
        text, rows = self.realtime_case(size)
        result = smoke.menu_result(text, realtime=size)
        self.assertEqual(result["realtime"]["workers"], 12)
        self.assertEqual(result["realtime"]["routing"]["fittedRows"], 20)
        self.assertIsNone(result["realtime"]["routing"]["pixels"])
        smoke.menu_result(text.replace("mirror=120 saved=60 fitted=20", "mirror=0 saved=0 fitted=0"), realtime=size)
        self.assertEqual(result["realtime"]["audioOutput"], "unverified")
        self.assertIsNone(result["subjects"]["woodland"]["pixels"])
        self.assertNotIn("highland", result)
        self.assertNotIn("inspection", result)
        for old, bad in (("route=Watch", "route=Solo"), ("size="+size,"size=4128x2586"),
                         ("routing frames=15","routing frames=14"), ("main=240","main=0"),
                         ("mirror=120","mirror=303"), ("saved=60","saved=0"), ("saved=60","saved=59"),
                         ("fitted=20","fitted=21"), ("errors=0","errors=1"),
                         ("workers=12","workers=0"), ("dsp=1.350000","dsp=nan"), ("dsp=1.350000","dsp=0"),
                         ("audioRate=48000","audioRate=0"), ("frames=15","frames=601"),
                         ("activity start=1","activity start=6"), ("moved=2","moved=0"),
                         ("polls=15", "polls=14"), ("clippedMicros=50000", "clippedMicros=1210000"),
                         ("pov=1","pov=-1"), ("entropy=-7,1","entropy=7,1"),
                         ("Stage menu complete frames=15", "Stage menu complete frames=14"),
                         ("Stage Watch displayed","Stage old"), ("Shutdown.", "Closing.")):
            with self.subTest(change=old), self.assertRaises(ValueError):
                smoke.menu_result(text.replace(old, bad), realtime=size)
        for bad in ("Plant pass refused before dispatch: sites=1023 indices=277584663",
                    "Plant routing refused before dispatch: selected=1010 indices=154000000/150994944",
                    "Plant viewer awaiting GPU retirement.",
                    "Plant retirement blocked. Keeping unconfirmed buffers through graphics shutdown.",
                    "Plant cleanup retained a failed disposer.", "GPU completion failed twice.",
                    "Plant viewer storage is quarantined.", "Plant storage retained after disposal failed.",
                    "Reflection completion unavailable. Cube quarantined.",
                    "Plant viewer refused: Plant GPU queue stopped advancing.",
                    "Plant viewer refused: Rejected stale plant viewer during GPU retirement.",
                    "Combined public reflection envelope exceeded.", "InvalidOperationException: broken",
                    "[Error] omitted frame", "Render Graph Execution error", "Stage smoke failed at overlay"):
            with self.subTest(error=bad), self.assertRaises(ValueError):
                smoke.menu_result(text+bad+"\n", realtime=size)
        # A completed 541-tick controlled movie isn't the real-time path.
        with self.assertRaises(ValueError):
            smoke.menu_result(self.menu_log(smoke.fresh_survey(smoke.ROOT)), realtime=size)
        with self.assertRaises(ValueError):
            smoke.menu_result(text)

    def test_compact_watch_is_separate_from_the_default(self):
        standard = smoke.fresh_survey(smoke.ROOT)
        small = smoke.fresh_survey(smoke.ROOT, compact=True)
        self.assertLess(small["width"], standard["width"])
        self.assertEqual((small["height"], small["marginMm"]), (standard["height"], small["width"]*500))
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp).resolve()
            for size in ("3472x2266", "4128x2586"):
                ordinary, _ = self.realtime_case(size)
                alt, rows = self.realtime_case(size, compact=True)
                self.assertNotIn("companion", smoke.menu_result(ordinary, realtime=size))
                result = smoke.menu_result(alt, realtime=size, compact=True)
                self.assertEqual(result["companion"], "compact")
                self.assertEqual(result["width"], small["width"])
                smoke.realtime_poses(self.trace(root/"trace.csv",rows), result)
                with self.assertRaises(ValueError):
                    smoke.menu_result(alt, realtime=size)
                for bad in (ordinary, alt.replace("selected board=A0001111","selected board=A0001112"),
                            alt.replace("map=Compact", "map=Random"), alt.replace("Stage compact", "missing"),
                            alt.replace(f"width={small['width']}", f"width={standard['width']}"),
                            alt.replace(f"bankWidthMm={small['marginMm']*2}",f"bankWidthMm={standard['marginMm']*2}"),
                            alt.replace("sameSurvey=True", "sameSurvey=False")):
                    with self.assertRaises(ValueError):
                        smoke.menu_result(bad, realtime=size, compact=True)
            path = root / "menu.rcm"
            path.write_bytes(b"synthetic companion")
            report = dict(result=result, evidence={path.name:smoke.sha(path)})
            replay = dict(self.recorded_menu(small), EndTick=10, InputCount=3)
            with patch.object(smoke.subprocess, "check_output", return_value=json.dumps(replay)) as verify:
                smoke.verify_menu_recording(smoke.ROOT, path, report, compact=True)
                with self.assertRaisesRegex(ValueError,"recording role"):
                    smoke.verify_menu_recording(smoke.ROOT, path, report)
                verify.return_value = json.dumps(dict(replay,SurveyStamp="50000000B0001111"))
                with self.assertRaisesRegex(ValueError, "SurveyStamp"):
                    smoke.verify_menu_recording(smoke.ROOT, path, report, compact=True)
        for kwargs in (dict(menu=True),dict(solo=True,realtime=size),dict(host=True,realtime=size),
                       dict(menu=True,realtime=size,draws=[1,2]),dict(menu=True,realtime=size,installed=True)):
            with self.assertRaisesRegex(ValueError, "Compact requires fresh"):
                smoke.exercise(None, {}, 0, compact=True, **kwargs)

    def test_realtime_repeat_is_diagnostic_only(self):
        # Same draws do not establish the same survey across generator
        # revisions. Preserve the current geometry, replay and queue evidence.
        size = "4128x2586"
        fresh, rows = self.realtime_case(size)
        counters = "Stage busy direct=5 retiring=1 beyondDepth=2 packets=5 quarterGrants=7\n"
        repeat = counters + fresh.replace("repeated=False","repeated=True").replace("map=Random","map=Repeat")
        options = dict(draws=[-7,1], realtime=size, diagnostic_repeat=True)
        result = smoke.menu_result(repeat, **options)
        self.assertTrue(result["repeated"])
        self.assertEqual(result["companion"], "diagnostic-repeat")
        self.assertEqual(result["realtime"]["busy"]["beyondDepth"], 2)
        idle = smoke.menu_result(repeat.replace(counters,re.sub(r"\d","0",counters)), **options)
        self.assertEqual(idle["realtime"]["busy"]["beyondDepth"], 0)
        for bad in (fresh, repeat.replace("repeated=True","repeated=False"), repeat.replace("map=Repeat","map=Random"),
                    repeat.replace("entropy=-7,1","entropy=-7,2"), repeat.replace("draws=-7,1","draws=8,1"),
                    repeat.replace(counters,""), counters+repeat, repeat.replace("beyondDepth=2","beyondDepth=7"),
                    repeat.replace("packets=5","packets=1"), repeat.replace("quarterGrants=7","quarterGrants=1")):
            with self.assertRaises(ValueError):
                smoke.menu_result(bad, **options)
        with self.assertRaises(ValueError):
            smoke.menu_result(repeat, realtime=size)
        with self.assertRaises(ValueError):
            smoke.menu_result(repeat, **dict(options, draws=[-7,2]))
        for bad in (dict(menu=False), dict(solo=True), dict(host=True), dict(supply=True), dict(compact=True),
                    dict(installed=True), dict(realtime=None), dict(draws=None), dict(draws=[-7]),
                    dict(draws=[-7,1,2]), dict(draws=[2**31,1]), dict(draws=[True,1])):
            with self.subTest(bad=bad), self.assertRaisesRegex(ValueError, "Diagnostic repeat"):
                smoke.exercise(None, {}, 0, **dict(dict(options, menu=True), **bad))
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp).resolve()
            smoke.realtime_poses(self.trace(root/"realtime.csv", rows), result)
            path = root/"menu.rcm"
            path.write_bytes(b"diagnostic repeat")
            report = dict(result=result, installed=False, evidence={path.name:smoke.sha(path)})
            replay = dict(self.recorded_menu(smoke.fresh_survey(smoke.ROOT)), EndTick=10, InputCount=3)
            with patch.object(smoke.subprocess, "check_output", return_value=json.dumps(replay)) as verify:
                with self.assertRaisesRegex(ValueError, "recording role"):
                    smoke.verify_menu_recording(smoke.ROOT, path, report)
                verify.assert_not_called()
                smoke.verify_menu_recording(smoke.ROOT, path, report, diagnostic_repeat=True)
                verify.return_value = json.dumps(dict(replay, BoardVersion=replay["BoardVersion"]-1))
                with self.assertRaisesRegex(ValueError, "BoardVersion"):
                    smoke.verify_menu_recording(smoke.ROOT, path, report, diagnostic_repeat=True)
            out = root/"repeat"
            args = ["stage_smoke.py","--build-log","unused","--out",str(out),"--menu","--realtime",size,
                    "--diagnostic-repeat","--draws","-7","1"]
            with patch.object(smoke.sys, "argv", args), patch.object(smoke.release, "read_stage_receipt", return_value={}), \
                    patch.object(smoke.release, "private", side_effect=lambda p:p), \
                    patch.object(smoke, "exercise", return_value=report) as run, patch("builtins.print"):
                smoke.main()
            self.assertTrue(run.call_args.kwargs["diagnostic_repeat"])
            self.assertFalse((out/"receipt.json").exists())
            self.assertEqual(json.loads((out/"diagnostic.json").read_text())["result"]["companion"],"diagnostic-repeat")

    def test_watch_key_and_shadows_require_every_submitted_view(self):
        for compact in (False, True):
            text, _ = self.realtime_case(compact=compact)
            result = smoke.menu_result(text, realtime="3472x2266", compact=compact)
            key = result["realtime"]["lighting"]
            self.assertEqual((key["elevationMd"], key["bearingMd"], key["frames"]), (26000,34000,15))
            self.assertIsNone(key["pixels"])
            self.assertIsNone(key["gpuCompletion"])
            for known, changed in (("Stage Watch key","absent"), ("26000 ", "16550 "), ("34000 ", "34090 "),
                                   ("frames=15 elevation", "frames=14 elevation"), ("soft=True","soft=False"),
                                   ("shadowOnlyFloor=60","shadowOnlyFloor=63"),
                                   ("shadowOnlyFloor=60","shadowOnlyFloor=56"),
                                   ("shadowOnlyFloor=60 pixels=unknown","shadowOnlyFloor=60 pixels=1")):
                with self.subTest(compact=compact, key=changed), self.assertRaises(ValueError):
                    smoke.menu_result(text.replace(known,changed), realtime="3472x2266", compact=compact)

    def test_realtime_watch_requires_each_submission_and_route(self):
        with tempfile.TemporaryDirectory() as tmp:
            path = Path(tmp).resolve() / "realtime.csv"
            for size in ("3472x2266","4128x2586"):
                text, rows = self.realtime_case(size)
                result = smoke.menu_result(text, realtime=size)
                self.assertEqual(smoke.REALTIME_SIZES[size], tuple(map(int,size.split("x"))))
                observed = smoke.realtime_poses(self.trace(path, rows), result)
                self.assertEqual((observed["lastTick"], observed["recordingTailTicks"]), (8, 2))
                self.assertEqual(observed["submissionIntervalMs"]["p95"], 70)
                self.assertEqual(observed["repeatedTicks"], 7)
                self.assertEqual(observed["stills"]["return"], 8)
                # Normal adaptive output can have a smaller internal scene.
                w, h = smoke.REALTIME_SIZES[size]
                poses = rows.copy()
                poses[5] = {**poses[5], "scale":.75, "width":int(.75*w), "height":int(.75*h)}
                self.assertEqual(len(smoke.realtime_poses(self.trace(path, poses), result)["internalSizes"]), 2)
                for i,key,bad in ((0,"frame",3), (2,"unity",32), (4,"time",0), (4,"time",float("inf")),
                                  (5,"phase","pan"), (5,"complete",0), (5,"actors",0), (5,"fog",0),
                                  (5,"hud",0), (5,"submission",13), (6,"tick",1), (6,"sent",1),
                                  (0,"pollMicros",1000), (4,"pollMicros",250000), (7,"pollMicros",0),
                                  (6,"width",1920), (6,"height",1080), (7,"scale",.5), (2,"qw",0),
                                  (8,"x",20), (10,"range",65), (10,"tick",5), (12,"pov",1),
                                  (14,"pov",-1), (14,"tick",9), (14,"applied",3)):
                    poses = rows.copy()
                    poses[i] = {**poses[i], key:bad}
                    with self.subTest(i=i, key=key, size=size), self.assertRaises(ValueError):
                        smoke.realtime_poses(self.trace(path, poses), result)
                for poses in (rows[:-1], rows[1:], rows+[rows[-1]],
                              [dict(p, x=20) if p["phase"]=="pan" else p for p in rows],
                              [dict(p, x=10) if p["phase"]=="reverse" else p for p in rows]):
                    with self.assertRaises(ValueError):
                        smoke.realtime_poses(self.trace(path, poses), result)
                path.write_text(path.read_text().replace("actors,fog", "actors,actors"))
                with self.assertRaisesRegex(ValueError, "columns"):
                    smoke.realtime_poses(path, result)

    def test_each_pan_step_follows_the_survey_even_as_the_camera_lifts(self):
        text, rows = self.realtime_case()
        result = smoke.menu_result(text, realtime="3472x2266")
        with tempfile.TemporaryDirectory() as tmp:
            path = Path(tmp).resolve() / "realtime.csv"
            # A 60-degree terrain pitch moves the eye by 32.5 m in Z while
            # leaving its target fixed. Near a stop, allow real easing.
            poses = rows.copy()
            poses[3] = dict(rows[3], qx=.5, qw=.75**.5, z=62.5)
            poses[5] = dict(rows[5], x=33.7)
            poses[8] = dict(rows[8], x=10.4)
            smoke.realtime_poses(self.trace(path, poses), result)
            for frame, key, value in ((3,"x",-1300), (7,"x",1300), (3,"z",35), (6,"z",10),
                                      (4,"x",15), (7,"x",27), (3,"x",21), (6,"x",23),
                                      (5,"x",31), (8,"x",13), (4,"range",39)):
                changed = rows.copy()
                changed[frame] = dict(rows[frame], **{key:value})
                with self.subTest(frame=frame,key=key,value=value), self.assertRaises(ValueError):
                    smoke.realtime_poses(self.trace(path, changed), result)

    def test_realtime_solo_requires_a_submitted_moving_worker(self):
        with tempfile.TemporaryDirectory() as tmp:
            path = Path(tmp).resolve() / "realtime.csv"
            for size in ("3472x2266", "4128x2586"):
                text, rows = self.realtime_case(size, solo=True)
                result = smoke.menu_result(text, solo=True, realtime=size)
                self.assertEqual(smoke.realtime_poses(self.trace(path, rows), result)["stills"],
                                 {"solo-start":2, "solo-moved":5})
                for i,key,bad in ((0,"pov",-1), (0,"sent",1), (1,"tick",1), (2,"sent",2),
                                  (3,"tick",2), (4,"sent",1), (4,"applied",1),
                                  (5,"tick",5), (5,"decided",1), (5,"hud",0)):
                    poses = rows.copy()
                    poses[i] = {**poses[i], key:bad}
                    with self.subTest(i=i,key=key), self.assertRaises(ValueError):
                        smoke.realtime_poses(self.trace(path, poses), result)
                for old, bad in (("pick worker=3","pick worker=4"), ("changed=True target=-124000","changed=True target=-124005"),
                                 ("projected worker=3","projected worker=4"), ("frame=5","frame=3"),
                                 ("moved=221,541","moved=220,540"), ("start=220,540","start=5000,540"),
                                 ("to=-120250","to=-120000"), ("moved=6","moved=4"), ("blocked=True","blocked=False")):
                    with self.subTest(change=old), self.assertRaises(ValueError):
                        smoke.menu_result(text.replace(old,bad), solo=True, realtime=size)

    def supply_case(self):
        text, rows = self.realtime_case("1920x1080", solo=True)
        for tick, commands in ((10,3), (30,4), (40,5), (50,5), (60,6), (80,7), (110,8)):
            last = rows[-1]
            rows.append(dict(last, phase="supply", tick=tick, sent=commands, decided=commands, frame=len(rows),
                             unity=last["unity"]+1, submission=last["submission"]+1, time=last["time"]+.2))
        supply = ("Stage supply retired tick=115 activeMs=510000\n"
                  "Stage supply history tick=115 archiveMs=240000\n"
                  "Stage voyage ship=16 node=12 loaded=36 credit=44 before=125 after=165\n"
                  "Stage supply route scout=20 dock=10 built=30 node=0 carrier=3 loaded=40 traffic=2 receiver=1 "
                  "delivered=50 before=165 after=165 rareBefore=15 rareAfter=20 paid=60 applied=14 "
                  "project=2 cost=160 rareCost=20 used=70 interrupted=80 district=11 produced=90 known=99 recovered=110\n"
                  "Stage supply proof frames=7 first=10 last=110 complete=7 feedback=True replay=True\n"
                  "Stage supply stills dock=7 load=8 credit=9 study=10 recovery=12\n")
        text = text.replace("Stage solo draw=", "Stage supply selection menu=Custodians\n"
                            "Stage supply faction report=Custodians tick=0\nStage solo draw=")
        return (text.replace("frames=6", "frames=13").replace("Stage solo worker=", supply+"Stage solo worker=")
                .replace("tick=22 applied=8", "tick=115 applied=21")), rows

    def test_supply_needs_continuous_submissions_and_completed_service(self):
        text, rows = self.supply_case()
        result = smoke.menu_result(text, solo=True, supply=True)
        with tempfile.TemporaryDirectory() as tmp:
            path = Path(tmp).resolve() / "realtime.csv"
            observed = smoke.realtime_poses(self.trace(path, rows), result)
            self.assertEqual(observed["stills"]["solo-credit"], 9)
            self.assertEqual(observed["stills"]["solo-moved"], 5)
            for i, field, bad in ((6,"tick",9), (8,"hud",0), (9,"tick",49), (10,"phase","moved"),
                                  (11,"submission",22), (12,"tick",111), (12,"complete",0)):
                poses = rows.copy()
                poses[i] = dict(rows[i], **{field:bad})
                with self.subTest(frame=i, field=field), self.assertRaises(ValueError):
                    smoke.realtime_poses(self.trace(path, poses), result)
        self.assertEqual(result["supply"]["faction"], "Custodians")
        for original, bad in (("selection menu=Custodians", "selection menu=FarShore"),
                              ("faction report=Custodians", "faction report=FarShore"),
                              ("Stage supply selection", "Missing"), ("Stage supply faction", "Missing"),
                              ("faction report=Custodians tick=0", "faction report=Custodians tick=1"),
                              ("Stage supply route", "Missing"), ("complete=7","complete=6"),
                              ("activeMs=510000", "activeMs=510001"), ("archiveMs=240000", "archiveMs=240001"),
                              ("retired tick=115", "retired tick=114"), ("history tick=115", "history tick=114"),
                              ("Stage supply history", "Absent"), ("Stage supply retired", "Absent"),
                              ("tick=115","tick=12601"), ("scout=20","scout=5"), ("built=30","built=42"),
                              ("loaded=40","loaded=50"), ("traffic=2","traffic=0"), ("rareBefore=15","rareBefore=20"),
                              ("paid=60","paid=49"), ("applied=14","applied=22"), ("used=70","used=85"),
                              ("district=11","district=1"), ("produced=90","produced=77"),
                              ("known=99","known=89"), ("known=99","known=110"), ("feedback=True","feedback=False"),
                              ("replay=True","replay=False"), ("credit=9","credit=8"), ("recovery=12","recovery=13"),
                              ("1920x1080","3472x2266"), ("frame=5","frame=8"), ("lobby=True","lobby=False")):
            with self.subTest(change=original), self.assertRaises(ValueError):
                smoke.menu_result(text.replace(original, bad), solo=True, supply=True)
        for kwargs in ({}, dict(solo=True, draws=[-7]), dict(solo=True, installed=True), dict(menu=True),
                       dict(host=True), dict(solo=True, realtime="3472x2266")):
            with self.subTest(kwargs=kwargs), self.assertRaisesRegex(ValueError, "fresh signed --solo"):
                smoke.exercise(None, {}, 0, supply=True, **kwargs)
        with self.assertRaises(ValueError):
            smoke.menu_result(text, solo=True)

    def test_supply_needs_a_distinct_loaded_voyage_before_purchase(self):
        text, _ = self.supply_case()
        line = "Stage voyage ship=16 node=12 loaded=36 credit=44 before=125 after=165\n"
        for invalid in ("", line*2, line.replace("ship=16","ship=3"), line.replace("node=12","node=0"),
                        line.replace("loaded=36","loaded=30"), line.replace("credit=44","credit=36"),
                        line.replace("credit=44","credit=61"), line.replace("after=165","after=125")):
            with self.subTest(line=invalid), self.assertRaises(ValueError):
                smoke.menu_result(text.replace(line, invalid), solo=True, supply=True)
        # Credit belongs to the simulation step before orders, including on
        # the purchase tick. A Stop command may follow use within one tick.
        for credit in (44, 50, 58, 60):
            raw = text.replace("credit=44", f"credit={credit}").replace("interrupted=80","interrupted=70")
            result = smoke.menu_result(raw, solo=True, supply=True)
            self.assertEqual(result["supply"]["voyage"]["credit"], credit)

    def test_supply_binds_recorded_worker_credit_and_payment(self):
        import scenario
        text, _ = self.supply_case()
        result = smoke.menu_result(text, solo=True, supply=True)
        source = dict(self.recorded_menu(smoke.fresh_survey(smoke.ROOT)), EndTick=115, InputCount=21, Seed=None,
                      Solo=True, SeatCount=2, west="Custodians", rate=30)
        worker = dict(Tick=4, Seat=0, Unit=3, origin="Player", action="March", X=-124000, Y=4000, Accepted=True)
        order = dict(worker, Tick=60, Unit=11, action="Research", X=2, Y=0)
        with tempfile.TemporaryDirectory() as tmp:
            path = Path(tmp).resolve() / "solo/solo.rcm"
            path.parent.mkdir()
            path.write_bytes(b"synthetic supply recording")
            digest = smoke.sha(path)
            def sample(tick, first, applied, last, alloy, rare=20, study=0, orders=()):
                return dict(original=source, Tick=tick, Applied=applied,
                            cursor=dict(sourceSha256=digest, rules="DEF01234", pov=-1, tick=tick, first=first,
                                        applied=applied, last=last, inputs=applied-first),
                            observations=dict(Tick=tick, BoardCode=source["BoardCode"], SurveyStamp=source["SurveyStamp"],
                                              inputs=orders, seats=[dict(seat=0, Stock=alloy, Rare=rare,
                                                                         ResearchTicks=study), dict(seat=1)]))
            cases = dict(verify=source, march=sample(4,2,5,5,120,orders=[worker,dict(worker,Unit=7),dict(worker,X=100)]),
                         embarked=sample(43,7,8,8,125,15), landed=sample(44,8,8,9,165,15),
                         before=sample(49,9,10,10,165,15), credit=sample(50,10,10,11,165),
                         quote=sample(60,12,13,15,165), paid=sample(60,12,14,15,5,0,90,[order]))

            def submit(argv, cwd, env):
                self.assertEqual(argv[:3], [smoke.ROOT / smoke.SCENARIO, "batch", "--plan"])
                self.assertNotIn("CROSSING_MENU_REPLAY_SHA256", env)
                rows = json.loads(argv[3].read_text())
                sea = [["--at","43"], ["--at","44","--inputs","0"]] if "landed" in cases else []
                self.assertEqual([row["args"][2:] for row in rows], [
                    [], ["--at","4"], ["--at","49"], ["--at","50","--inputs","0"], *sea,
                    ["--at","60","--applied","13"], ["--at","60","--applied","14"]])
                folder = argv[-1]
                for row in rows:
                    log = folder / row["key"] / "output.log"
                    log.parent.mkdir(parents=True)
                    log.write_text(json.dumps(cases[row["key"]]))
                    row.update(inputs={os.path.relpath(path, cwd / "Crossing"):digest}, pass_lines=0, recorded=[], status=0,
                               log=smoke.sha(log), outcome=smoke.sha(log))
                profile = dict(profile=dict(TargetPath=str(folder / "Checks.dll")))
                build = folder / "build.json"
                build.write_text(json.dumps(dict(source=profile, outputs={"Checks.dll":"example"})))
                receipt = folder / "receipt.json"
                receipt.write_text(json.dumps(dict(schema=scenario.BATCH_SCHEMA, target="Checks.dll", purpose="local",
                                                   assembly="example", complete=True, source=scenario.fingerprint(profile),
                                                   build=smoke.sha(build), harness=smoke.sha(cwd / "Crossing/Tools/scenario.py"),
                                                   results=rows, failures=0, requested=len(rows), workload=scenario.workload(rows))))
                (folder / "receipt.sha256").write_text(smoke.sha(receipt))
            with patch.object(smoke.subprocess, "check_output", side_effect=submit):
                smoke.verify_menu_recording(smoke.ROOT, path, dict(result=result, evidence={path.name:digest}))
            self.assertEqual(result["supply"]["verified"]["lab"], 11)
            for row, change in ((worker, dict(Tick=3)), (worker, dict(origin="Controller")),
                                (worker, dict(X=0)), (worker, dict(Accepted=False)), (order, dict(X=1)),
                                (order, dict(Tick=59)), (order, dict(Seat=1)), (order, dict(Accepted=False)),
                                (order, dict(action="March")), (cases["paid"]["cursor"],dict(applied=13)),
                                (cases["quote"]["cursor"],dict(sourceSha256="9"*64)),
                                (cases["landed"]["cursor"],dict(inputs=1)),
                                (cases["embarked"]["observations"]["seats"][0],dict(Stock=122)),
                                (cases["landed"]["observations"]["seats"][0],dict(Stock=164)),
                                (cases["credit"]["observations"]["seats"][0],dict(Stock=121)),
                                (cases["credit"]["observations"]["seats"][0],dict(Rare=19)),
                                (cases["paid"]["observations"]["seats"][0],dict(Rare=20)),
                                (cases["paid"]["observations"]["seats"][0],dict(ResearchTicks=0)),
                                (source, dict(west="FarShore"))):
                with self.subTest(change=change), patch.dict(row, change), self.assertRaises(ValueError):
                    smoke.check_supply_replay(result, digest, source, cases)
            # Both cargoes arrive together. One pair of exact snapshots must
            # support both claims, without duplicate commands in the batch.
            cases.pop("landed")
            cases.pop("embarked")
            cases["before"]["observations"]["seats"][0]["Stock"] = 125
            result = smoke.menu_result(text.replace("credit=44", "credit=50").replace("before=165", "before=125"),
                                       solo=True, supply=True)
            together = path.parents[1] / "together" / "solo/solo.rcm"
            together.parent.mkdir(parents=True)
            together.write_bytes(path.read_bytes())
            path = together
            with patch.object(smoke.subprocess, "check_output", side_effect=submit):
                smoke.verify_menu_recording(smoke.ROOT, path, dict(result=result, evidence={path.name:digest}))
            self.assertEqual(result["supply"]["verified"]["stock"], 5)

    def test_supply_timeout_retains_failure_only(self):
        with tempfile.TemporaryDirectory() as tmp:
            out = Path(tmp).resolve() / "expired"
            def expired(folder, *args, **kwargs):
                self.assertTrue(kwargs["supply"] and kwargs["solo"])
                (folder / "unity.log").write_text("Stage supply stalled at dock")
                (folder / "solo").mkdir()
                (folder / "solo/realtime.csv").write_text("incomplete")
                raise TimeoutError("synthetic expiry")
            with patch.object(smoke.sys, "argv", ["stage_smoke.py", "--build-log", "unused", "--solo",
                                                  "--supply", "--out", str(out)]), \
                    patch.object(smoke.release, "read_stage_receipt", return_value={"signature":"test"}), \
                    patch.object(smoke.release, "private", side_effect=lambda p:p), \
                    patch.object(smoke, "exercise", side_effect=expired), self.assertRaises(TimeoutError):
                smoke.main()
            failure = json.loads((out / "failure.json").read_text())
            self.assertFalse(failure["complete"])
            self.assertIn("synthetic expiry", failure["error"])
            self.assertEqual(failure["evidence"]["solo/realtime.csv"], smoke.sha(out / "solo/realtime.csv"))
            self.assertFalse((out / "receipt.json").exists())

    def test_realtime_stills_and_replay_are_bound_to_the_trace(self):
        from PIL import Image
        size = "3472x2266"
        survey = smoke.fresh_survey(smoke.ROOT)
        text, rows = self.realtime_case(size)
        result = smoke.menu_result(text, realtime=size)
        # Tiny synthetic RGB controls keep this in signing preflight.
        # The separate unpatched trace tests exercise both exact sizes.
        with tempfile.TemporaryDirectory() as tmp, patch.dict(smoke.REALTIME_SIZES, {size:(16, 9)}):
            root = Path(tmp).resolve()
            (root / "settings.txt").write_text("".join(f"{k}={v}\n" for k,v in result["localDefaults"].items()))
            trace = self.trace(root / "realtime.csv", [dict(row, width=16, height=9) for row in rows])
            recording = root / "menu.rcm"
            recording.write_bytes(b"temporary Watch control")
            for i, name in enumerate(("opening","woodland","shore","return","zoom","west","east")):
                image = Image.new("RGB", (16, 9))
                image.putpixel((i,0), (255,0,0))
                image.save(root / (name+".png"))
            evidence = smoke.menu_files(root, result)
            self.assertEqual(evidence["realtime.csv"], smoke.sha(trace))
            report = dict(result=result, evidence=evidence)
            with patch.object(smoke.subprocess, "check_output") as verify:
                # A worker can have a committed, unsubmitted tail. Verify
                # the complete recording in addition to the published row.
                replay = dict(self.recorded_menu(survey), EndTick=10, InputCount=3)
                verify.return_value = json.dumps(replay)
                smoke.verify_menu_recording(smoke.ROOT, recording, report)
                verify.return_value = json.dumps(dict(replay, EndTick=8, InputCount=2))
                with self.assertRaisesRegex(ValueError, "EndTick"):
                    smoke.verify_menu_recording(smoke.ROOT, recording, report)
            shore = root / "shore.png"
            # A container-only change must neither invalidate a distinct view
            # nor rescue an exact repeat. Keep the original file proof as well.
            from PIL.PngImagePlugin import PngInfo
            tag = PngInfo()
            tag.add_text("case", "repacked")
            original = smoke.sha(shore)
            with Image.open(shore) as image:
                image.copy().save(shore, pnginfo=tag)
            self.assertNotEqual(original, smoke.sha(shore))
            self.assertEqual(smoke.menu_files(root, result)["shore.png"], smoke.sha(shore))
            with Image.open(root / "woodland.png") as image:
                image.save(shore, pnginfo=tag)
            self.assertNotEqual(smoke.sha(root / "woodland.png"), smoke.sha(shore))
            with self.assertRaisesRegex(ValueError, "Repeated woodland"):
                smoke.menu_files(root, result)
            shore.write_bytes((root / "woodland.png").read_bytes())
            with self.assertRaisesRegex(ValueError, "Repeated woodland"):
                smoke.menu_files(root, result)
            Image.new("RGB", (15, 9)).save(shore)
            with self.assertRaisesRegex(ValueError, "Invalid frame"):
                smoke.menu_files(root, result)
            shore.rename(root / "different.png")
            with self.assertRaisesRegex(ValueError, "Wrong set"):
                smoke.menu_files(root, result)

    def test_current_label_needs_standard_extents_and_live_geometry(self):
        # No player launch. Even a consistent fake width in both runtime
        # helpers, the bank atlas and the menu must fail the public limits.
        survey = smoke.fresh_survey(smoke.ROOT)
        text = self.menu_log(survey)
        result = smoke.menu_result(text)
        self.assertEqual(result["terrain"]["bankWidthMm"], survey["width"] * 1000)
        self.assertEqual(result["height"], survey["height"])
        for width in (0, 1, survey["width"] - 2, survey["width"] + 2):
            with self.subTest(width=width), self.assertRaisesRegex(ValueError, "menu map"):
                smoke.menu_result(self.menu_log({**survey, "width": width, "marginMm": width*500}))
        for height in (0, 1, survey["height"] - 1, survey["height"] + 1):
            with self.subTest(height=height), self.assertRaisesRegex(ValueError, "menu map"):
                smoke.menu_result(self.menu_log({**survey, "height": height, "topMm": survey["bottomMm"] - height*1000}))
        for prefix in ("Stage geometry ", "Stage defaults ", "Stage terrain "):
            marker = next(row for row in text.splitlines(True) if row.startswith(prefix))
            for replacement in ("", marker + marker, marker.replace("True", "False") + marker):
                with self.subTest(prefix=prefix, duplicate=bool(replacement)), self.assertRaises(ValueError):
                    smoke.menu_result(text.replace(marker, replacement))
        bad = dict(marginMm=500, topMm=0, bottomMm=0, expectedWidth=1, expectedHeight=1, expectedBoard="F0001111",
                   mainReaches=0, channelDriftMm=0, cliffWalls=0, bankVertices=0, bankWidthMm=1000,
                   channelVertices=0, channelEndMm=0, channelSpanMm=51999, rules="AA000000",
                   standardRules="ABC01234", guardSpeedMmPerSecond=survey["guardSpeedMmPerSecond"]+1)
        for key in ("directDraw", "rejectInvalid", "playable", "sameSurvey", "sameLots", "sameRoots", "sameCrossing", "expanded", "rich", "freePlacement",
                    "habitat", "heights", "foliage",
                    "ordinary", "defaults"):
            bad[key] = False
        for key, value in bad.items():
            changed, count = re.subn(rf"\b{key}=\S+", f"{key}={value}", text)
            self.assertEqual(count, 1)
            self.assertNotEqual(changed, text)
            with self.subTest(key=key), self.assertRaises(ValueError):
                smoke.menu_result(changed)
        for end in (survey["basinEndMm"] - 1, survey["basinEndMm"] + survey["maxStationMm"] + survey["stationStepMm"]):
            with self.subTest(end=end), self.assertRaisesRegex(ValueError, "terrain"):
                smoke.menu_result(text.replace(f"channelEndMm={survey['basinEndMm']}", f"channelEndMm={end}"))

    def test_crossing_must_come_from_the_land_draw(self):
        # Independently rolling a matching seed and public version cannot
        # establish that the live world launched its surveyed crossing.
        with tempfile.TemporaryDirectory() as tmp:
            project = Path(tmp).resolve()
            self.copy_menu_inputs(project)
            log = self.menu_log(smoke.fresh_survey(project))
            smoke.menu_result(log, project=project)
            with self.assertRaisesRegex(ValueError, "Stage geometry"):
                smoke.menu_result(log.replace(" sameCrossing=True", ""), project=project)
            for key in ("Extension", "Fields"):
                with self.subTest(key=key), patch.dict(self.limits, {key:self.limits[key]+1}), \
                        self.assertRaisesRegex(ValueError, "public survey fields"):
                    smoke.menu_result(log, project=project)

    def test_current_label_needs_indexed_terrain(self):
        # StageTerrain checks the bound MeshFilter after submission. Keep this
        # CPU fixture while ValleyMesh and RiverBanks use triangle submeshes.
        text = self.menu_log(smoke.fresh_survey(smoke.ROOT))
        terrain = smoke.menu_result(text)["terrain"]
        for surface in ("bank", "channel"):
            self.assertEqual(terrain[surface+"Indices"], 3 * terrain[surface+"Triangles"])
            def mesh(vertices, indices, triangles):
                return re.sub(rf"{surface}Vertices=\d+ {surface}Indices=\d+ {surface}Triangles=\d+",
                              f"{surface}Vertices={vertices} {surface}Indices={indices} {surface}Triangles={triangles}", text)
            self.assertEqual(smoke.menu_result(mesh(3, 3, 1))["terrain"][surface+"Triangles"], 1)
            for counts in ((1, 3, 1), (2, 3, 1), (84000, 0, 0), (3, 0, 1), (3, 4, 1), (3, 6, 1)):
                with self.subTest(surface=surface, counts=counts), self.assertRaisesRegex(ValueError, surface+" terrain"):
                    smoke.menu_result(mesh(*counts))
            with self.assertRaisesRegex(ValueError, "Stage terrain"):
                smoke.menu_result(re.sub(rf" {surface}Indices=\d+ {surface}Triangles=\d+", "", text))

    def test_settings_must_be_effective_not_just_requested(self):
        survey = smoke.fresh_survey(smoke.ROOT)
        text = self.menu_log(survey)
        quality = survey["localDefaults"]["quality"]
        row = f"quality:{quality},"
        for replacement in ("", row + row, f"quality:{quality+1},"):
            with self.assertRaises(ValueError):
                smoke.menu_result(text.replace(row, replacement))
        result = smoke.menu_result(text)
        with tempfile.TemporaryDirectory() as tmp:
            settings = Path(tmp) / "settings.txt"
            effective = "".join(f"{k}={v}\n" for k, v in result["localDefaults"].items())
            settings.write_text(effective)
            self.assertEqual(smoke.menu_settings(settings, result), smoke.sha(settings))
            for invalid in (effective.replace(f"quality={quality}", f"quality={quality+1}"),
                            effective.replace(f"quality={quality}\n", ""),
                            effective + "hdr=0\n", effective + "extra=0\n", ""):
                settings.write_text(invalid)
                with self.assertRaises(ValueError):
                    smoke.menu_settings(settings, result)

    def test_standard_dimensions_follow_the_sealed_world_limits(self):
        original = smoke.fresh_survey(smoke.ROOT)
        self.assertEqual((original["width"], original["height"], smoke.fresh_survey(smoke.ROOT, compact=True)["width"]),
                         (3506, 1442, 3026))
        with patch.dict(self.limits, MinX=-1748000, MaxX=1760000, WidestLand=1148000, LowestY=-1398000,
                        BasinEnd=1048000):
            changed = smoke.fresh_survey(smoke.ROOT)
            self.assertEqual((changed["width"], changed["height"]), (3508, 1443))
            smoke.menu_result(self.menu_log(changed))
            with self.assertRaisesRegex(ValueError, "menu map"):
                smoke.menu_result(self.menu_log(original))

    def test_current_label_cannot_hide_a_pinched_seaway(self):
        expected = smoke.fresh_survey(smoke.ROOT)
        for key, value in (("Offing", 0), ("ReturnWidth", self.limits["FlankReach"]),
                           ("Reach", self.limits["ShelfReach"])):
            with self.subTest(key=key), patch.dict(self.limits, {key:value}), \
                    self.assertRaisesRegex(ValueError, "turning clearance"):
                smoke.fresh_survey(smoke.ROOT)
        self.assertEqual(smoke.fresh_survey(smoke.ROOT), expected)

    def test_fresh_draw_uses_sealed_version_and_live_outcomes(self):
        expected = smoke.fresh_survey(smoke.ROOT)
        promoted = expected["version"] + 1
        with patch.dict(self.limits, Version=promoted):
            self.assertEqual(smoke.fresh_survey(smoke.ROOT), {**expected, "version": promoted})
            promoted_log = self.menu_log({**expected, "version": promoted})
            self.assertEqual(smoke.menu_result(promoted_log)["survey"], promoted)
            with self.assertRaisesRegex(ValueError, "menu map"):
                smoke.menu_result(self.menu_log(expected))
            for flag in ("directDraw", "rejectInvalid", "playable", "sameSurvey", "sameLots", "sameRoots",
                         "sameCrossing"):
                for result in ("", f"{flag}=False "):
                    with self.subTest(flag=flag, result=result), self.assertRaises(ValueError):
                        smoke.menu_result(promoted_log.replace(f"{flag}=True ", result))
        with self.assertRaisesRegex(ValueError, "menu rules"):
            smoke.menu_result(self.menu_log(expected).replace("DEF01234", "DEAA1234"))

    def test_compiled_survey_does_not_depend_on_csharp_spelling(self):
        # Simulate equivalent compiled results. A changed or missing
        # declaration must fail at the compiled owner or its typed consumer.
        expected = smoke.fresh_survey(smoke.ROOT)
        with tempfile.TemporaryDirectory() as tmp:
            project = Path(tmp).resolve()
            self.copy_menu_inputs(project)
            mount = project / smoke.MOUNT
            mount.write_text("internal static string Identity() { return RidgeScaleData.GroundedGeometry; }")
            self.assertEqual(smoke.fresh_survey(project), expected)
        for value in (False, 0, 1.5, None, "38"):
            with self.subTest(value=value), patch.dict(self.limits, Version=value), self.assertRaises(ValueError):
                smoke.fresh_survey(smoke.ROOT)
        for key in self.limits:
            with self.subTest(key=key), patch.dict(self.stage, limits={k:v for k,v in self.limits.items() if k!=key}), \
                    self.assertRaisesRegex(ValueError, "survey limits"):
                smoke.fresh_survey(smoke.ROOT)
        for key, changed in (("groundedGeometry", "9"*64), ("patrolGeometry", None),
                             ("guardSpeedMmPerSecond", True), ("aimRevision", 0), ("standardRules", None)):
            with self.subTest(key=key), patch.dict(self.stage, {key:changed}), self.assertRaisesRegex(ValueError,"profile"):
                smoke.fresh_survey(smoke.ROOT)
        for change in (dict(batch=True), dict(effective=""), dict(fields=[]),
                       dict(fields=self.authority["fields"]*2), dict(fields=[dict(self.authority["fields"][0], locked=True)])):
            with self.subTest(change=change), patch.dict(self.authority, change), self.assertRaises(ValueError):
                smoke.fresh_survey(smoke.ROOT)
        duplicate = json.dumps(self.authority).replace('"Version":', '"Version": 9, "Version":')
        with patch.object(smoke,"compiled_settings",return_value=duplicate), self.assertRaises(ValueError):
            smoke.fresh_survey(smoke.ROOT)

    def test_compiled_settings_uses_selected_scenario_and_refuses_failure(self):
        self.inspect.side_effect = self.export
        with patch.object(smoke.subprocess, "check_output", return_value=json.dumps(self.authority)) as read, \
                patch.dict(os.environ, CROSSING_MENU_REPLAY_SHA256="e"*64):
            self.assertEqual(smoke.fresh_survey(smoke.ROOT)["version"], self.limits["Version"])
            read.assert_called_once_with([smoke.ROOT/smoke.SCENARIO, "local-settings"], cwd=smoke.ROOT,
                                         env={k:v for k,v in os.environ.items() if k != "CROSSING_MENU_REPLAY_SHA256"})
            read.side_effect = smoke.subprocess.CalledProcessError(1, "local-settings")
            with self.assertRaises(smoke.subprocess.CalledProcessError):
                smoke.fresh_survey(smoke.ROOT)

    def test_contract_binds_compiled_owners_and_the_requested_workspace(self):
        with tempfile.TemporaryDirectory() as tmp:
            project = Path(tmp).resolve()
            self.copy_menu_inputs(project)
            snapshot = smoke.survey_contract(project)
            with self.assertRaisesRegex(ValueError, "workspace"):
                smoke.fresh_survey(smoke.ROOT, contract=snapshot)
            active = smoke.fresh_survey(project, contract=snapshot)
            mount = project / smoke.MOUNT
            mount.write_bytes(mount.read_bytes()+b"\n")
            with self.assertRaisesRegex(ValueError, "Changed compiled"):
                smoke.fresh_survey(project, contract=snapshot)
            self.assertEqual(smoke.fresh_survey(project), active)
            self.assertEqual(self.inspect.call_count, 2)

    def test_watch_defers_contract_until_an_admissible_request(self):
        import watch
        with tempfile.TemporaryDirectory() as tmp:
            home = Path(tmp).resolve()
            camera = home/"camera.json"
            camera.write_text(json.dumps(dict(name="command", seed=905595137, pose=[0,0,0,35,20,0], lift=2)))
            camera.chmod(0o600)
            out = home/"run"
            out.mkdir()
            for name in ("case.json", "landscape.json", "unity.log"):
                (out/name).write_text("{}")
            args = ["--output",str(out),"--landscape",str(camera),"--lobby","--no-record",
                    "--configuration","defaults","--resolution","1920","1080","--cycles","1","--seed","905595137"]
            project = home/"project"
            self.copy_menu_inputs(project)
            self.enterContext(patch.object(watch, "ROOT", project))
            self.enterContext(patch.object(watch.isolation, "_player_budget_valid", return_value=True))
            with self.assertRaisesRegex(ValueError, "camera or draw"):
                watch.parse_case([*args[:-1], "615"])
            job = watch.parse_case(args)
            self.inspect.assert_not_called()
            self.enterContext(patch.object(watch, "PLAYER", camera))
            self.enterContext(patch.object(watch.os, "access", return_value=True))
            self.enterContext(patch.object(watch.toolchain, "scratch"))
            self.enterContext(patch.object(watch, "check_player", return_value="fixture"))
            self.enterContext(patch.object(watch, "player_stamp", return_value="sealed"))
            self.enterContext(patch.object(watch, "prepare_case", return_value=({}, None)))
            capture = self.enterContext(patch.object(watch, "capture", return_value={}))
            with patch.dict(self.limits, LowestY=-1397999), self.assertRaisesRegex(ValueError, "standard survey bounds"):
                watch._single(job)
            capture.assert_not_called()
            self.inspect.reset_mock()
            with patch.object(watch, "landscape_frames", side_effect=RuntimeError("at readback")) as frames, \
                    self.assertRaisesRegex(RuntimeError, "at readback"):
                watch._single(job)
            self.inspect.assert_called_once_with(project)
            capture.assert_called_once()
            self.assertEqual(frames.call_args.args[4]["version"], self.limits["Version"])
            def changed_while_queued(args, folder, config, plan, available):
                (project / smoke.MOUNT).write_bytes(b"other geometry")
                available()
            capture.side_effect = changed_while_queued
            with self.assertRaisesRegex(ValueError, "Survey changed"):
                watch._single(job)

    def test_fresh_watch_replay_keeps_the_same_compiled_survey(self):
        import watch
        import watch_desk
        from test_watch import population_fixture

        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp).resolve()
            project, out = root / "project", root / "watch"
            self.copy_menu_inputs(project)
            out.mkdir()
            self.enterContext(patch.object(watch, "ROOT", project))
            # These three readers cover visuals and observation windows in other
            # fixtures. Keep menu, seats, endpoint, memory and replay readers live.
            self.enterContext(patch.object(watch, "analyze", side_effect=lambda *a, **k: {"notes": []}))
            self.enterContext(patch.object(watch.watch_defaults, "observe",
                                          side_effect=lambda *a: ({"overrides": {}}, {}, {})))
            self.enterContext(patch.object(watch_desk, "verify_live_desk", return_value={"fixture": True}))
            with patch.object(watch, "live_desk_request"):
                args = watch.parse_case(["--output", str(out), "--lobby", "--configuration", "defaults",
                                         "--cycles", "1", "--ticks", "60", "--live-desk", str(root / "census.log"),
                                         "--fresh-menu"])

            settings = {"cpuSteps": 2, "gpuSteps": 2, "thermalSteps": 2}
            self.authority["fields"].extend(dict(key=k, initial=v, value=v, locked=False)
                                             for k, v in settings.items())
            self.authority["effective"] += "".join(f"{k}={v}\n" for k, v in settings.items())
            survey = smoke.fresh_survey(project)
            replay = dict(self.recorded_menu(survey), Seed=7, EndTick=60, InputCount=4)
            board, stamp = replay["BoardCode"], replay["SurveyStamp"]
            _, maximum = watch.stops.participant_limits()
            (out / "player.txt").write_text(
                f"pov=-1 lobby=True speedTenths=10 warmupTicks=60 west=FarShore compact=0 "
                f"cpuTimerFrequency=1000 rate=30 seed=7 requested=0 starts=0 pairedDraws=1 paired=True seats=2 draw={maximum+1} "
                f"board={board} stamp={stamp} survey={replay['BoardVersion']} rules={replay['rules']}\n")
            settings_row = ",".join(f"{k}:{v}" for k, v in survey["localDefaults"].items())
            (out / "unity.log").write_text(
                f"Watch openings pairedDraws=1 requested=0 assigned=0 stamp={stamp}\n"
                f"LIVE MENU draws=7,1 requested=0 starts=0 board={board} stamp={stamp} expected={board} expectedStamp={stamp} "
                f"width={survey['width']} height={survey['height']} version={replay['BoardVersion']} "
                f"rules={replay['rules']} guard={survey['guardSpeedMmPerSecond']} cliffs=31 reaches=9\n"
                f"Watch profile defaults={settings_row} initial={settings_row} hdr=Auto target=60\n")
            (out / "player-memory.jsonl").write_text("[0,1,2]\n")
            path = out / "cycle-0.rcm"
            archive = b"private synthetic Watch recording"
            path.write_bytes(archive)
            digest = smoke.sha(path)
            packets = ["B"*64, "C"*64]
            (out / "seats.csv").write_text("cycle,tick,winner,seat,hash\n" +
                                          "".join(f"0,60,-1,{seat},{packet}\n" for seat, packet in enumerate(packets)))
            with (out / "ordinary.csv").open("w", newline="") as stream:
                writer = csv.writer(stream)
                writer.writerow(("cycle startTick endTick applied winner pov speedTenths staged controller decisions "
                                 "controllers seed rolledSeed requested starts west board surveyStamp survey rules finalFingerprint "
                                 "fullHash seatHashes recordingSha256 population").split())
                writer.writerow((0, 0, 60, 4, -1, 1, 10, False, "Watch", 2, 2, 7, 7, 0, 0, "FarShore", board, stamp,
                                 replay["BoardVersion"], replay["rules"], replay["FinalFingerprint"], "D"*64,
                                 "|".join(packets), digest, watch.population_row(population_fixture(2, 60))))
            for name in ("case.json", "invocation.json", "memory.csv", "frames.csv", "walkers-0.json",
                         *(f"{prefix}-{i}.{extension}" for i in range(3)
                           for prefix, extension in (("desk", "png"), ("scene", "png"), ("desk", "json")))):
                (out / name).write_bytes(b"data for the unrelated fixture readers")

            with patch.object(smoke.subprocess, "check_output") as decode:
                def read():
                    self.inspect.reset_mock()
                    decode.reset_mock()
                    result = watch.live_result(out, args, "E"*64)
                    self.inspect.assert_called_once_with(project)
                    decode.assert_called_once()
                    self.assertEqual(decode.call_args.args[0], [project / smoke.SCENARIO, "verify", path])
                    self.assertEqual(decode.call_args.kwargs["env"]["CROSSING_MENU_REPLAY_SHA256"], digest)
                    self.assertEqual(result["recordings"], [digest])
                    self.assertEqual(result["configurationComparison"]["inputs"]["source"], "fresh-menu")
                    return result["freshMenu"]

                decode.return_value = json.dumps(replay)
                ordinary = read()
                self.assertEqual(ordinary["draws"], [7, 1])
                self.assertEqual(ordinary["surveyStamp"], stamp)
                self.assertEqual(ordinary["replayCheck"], dict(survey, verifiedRecordingSHA256=digest))

                self.inspect.side_effect = lambda _: json.dumps(self.authority, indent=2, sort_keys=True)
                decode.return_value = json.dumps(replay, indent=2, sort_keys=True)
                self.assertEqual(read(), ordinary)

                substitute = "11000000B1001111"
                self.assertEqual(watch.survey_code(substitute), board)
                decode.return_value = json.dumps(dict(replay, SurveyStamp=substitute))
                with self.assertRaisesRegex(ValueError, "Menu recording SurveyStamp"):
                    read()

                def changed_during_replay(*a, **k):
                    (project / smoke.MOUNT).write_bytes(b"changed survey owner")
                    return json.dumps(replay)

                decode.side_effect = changed_during_replay
                with self.assertRaisesRegex(ValueError, "Changed compiled survey inputs"):
                    read()
                self.inspect.assert_called_once_with(project)
                decode.assert_called_once()

    def test_menu_exercise_binds_workspace_through_replay(self):
        # The package signature cannot detect drift in the independent
        # oracle or its decoder. Check these small inputs at each handoff.
        with tempfile.TemporaryDirectory() as tmp:
            project = Path(tmp).resolve()
            self.copy_menu_inputs(project)
            survey = smoke.fresh_survey(project)
            version = survey["version"]
            seal = project / smoke.workspace.SEAL
            seal.write_text(json.dumps(dict(version=1, path=str(project), device=project.stat().st_dev,
                                            inode=project.stat().st_ino,
                                            files={k: smoke.sha(project/k) for k in smoke.MENU_INPUTS},
                                            executables=[k for k in smoke.MENU_INPUTS if os.access(project/k, os.X_OK)])))
            path = project / "menu/menu.rcm"
            path.parent.mkdir()
            path.write_bytes(b"controlled recording")
            report = dict(result=smoke.menu_result(self.menu_log(survey), project=project),
                          evidence={"menu.rcm": smoke.sha(path)})
            with patch.object(smoke, "ROOT", project), patch.object(smoke.release, "private", side_effect=lambda p:p), \
                    patch.object(smoke.isolation, "producer"), patch.object(smoke, "run_player", return_value=report) as run, \
                    patch.object(smoke.subprocess, "check_output", return_value=json.dumps(self.recorded_menu(survey)).encode()) as verify:
                self.inspect.reset_mock()
                receipt = smoke.exercise(project, {}, 0, menu=True)
                self.inspect.assert_called_once_with(project)
                self.assertEqual(smoke.fresh_survey(project, contract=run.call_args.kwargs["contract"]), survey)
                self.assertEqual(receipt["freshSurvey"]["sourceSealSHA256"], smoke.sha(seal))
                self.assertNotIn("repeatedSurvey", receipt)
                bound = receipt["freshSurvey"].copy()
                for field, file in (("settingsSHA256", smoke.WATCH_SETTINGS), ("recordingCheckSHA256", smoke.WATCH_REPLAY)):
                    self.assertEqual(bound.pop(field), smoke.sha(project / file))
                self.assertEqual(json.loads((project / smoke.WATCH_SETTINGS).read_bytes()), self.authority)
                self.assertEqual(json.loads((project / smoke.WATCH_REPLAY).read_bytes()), self.recorded_menu(survey))
                repeat = self.menu_log(survey).replace("repeated=False", "repeated=True")
                run.return_value = dict(result=smoke.menu_result(repeat, [-7, 1], project=project),
                                        evidence={"menu.rcm": smoke.sha(path)})
                for installed in (False, True):
                    replayed = smoke.exercise(project, {}, 0, menu=True, draws=[-7, 1], installed=installed)
                    self.assertNotIn("freshSurvey", replayed)
                    self.assertEqual(replayed["repeatedSurvey"], bound)
                with self.assertRaisesRegex(ValueError, "Wrong Stage route"):
                    smoke.exercise(project, {}, 0, menu=True)
                run.return_value = report
                verify.return_value = json.dumps({**self.recorded_menu(survey), "BoardVersion": version-1})
                with self.assertRaisesRegex(ValueError, f"BoardVersion: expected {version}, saw {version-1}"):
                    smoke.exercise(project, {}, 0, menu=True, project=project, installed=True)
                run.reset_mock()
                verify.reset_mock()
                for key in smoke.MENU_INPUTS:
                    item = project / key
                    original = item.read_bytes()
                    item.write_bytes(original+b"\n")
                    with self.subTest(key=key), self.assertRaisesRegex(ValueError, "Changed sealed menu input"):
                        smoke.exercise(project, {}, 0, menu=True)
                    item.write_bytes(original)
                run.assert_not_called()
                def change_seal(*args, **kwargs):
                    seal.write_bytes(seal.read_bytes()+b"\n")
                    return report
                run.side_effect = change_seal
                with self.assertRaisesRegex(ValueError, "Changed menu workspace seal"):
                    smoke.exercise(project, {}, 0, menu=True)
                verify.assert_not_called()
                def change_launcher(*args, **kwargs):
                    (project / smoke.SCENARIO).write_bytes(b"changed during replay")
                    return json.dumps(self.recorded_menu(survey))
                run.side_effect = None
                verify.side_effect = change_launcher
                with self.assertRaisesRegex(ValueError, "Changed compiled survey inputs"):
                    smoke.exercise(project, {}, 0, menu=True)

    def test_current_label_cannot_hide_older_recording(self):
        # A relabelled log or an injected recording can have real relief.
        # Bind the opening, physical profile, seed and entire replay together.
        with tempfile.TemporaryDirectory() as tmp:
            path = Path(tmp).resolve() / "menu.rcm"
            path.write_bytes(b"controlled recording")
            digest = smoke.sha(path)
            project = smoke.ROOT
            survey = smoke.fresh_survey(project)
            version = survey["version"]
            result = smoke.menu_result(self.menu_log(survey))
            report = dict(result=result, evidence={"menu.rcm": digest})
            summary = self.recorded_menu(survey)
            with patch.object(smoke.subprocess, "check_output", return_value=json.dumps(summary)) as verify:
                self.assertEqual(smoke.verify_menu_recording(project, path, report),
                                 dict(**survey, verifiedRecordingSHA256=digest))
                verify.assert_called_once_with([project / "Crossing/Tools/scenario.sh", "verify", path], cwd=project,
                                               env=dict(os.environ, CROSSING_MENU_REPLAY_SHA256=digest))
                # A longer live recording keeps the normal native class even
                # if the caller inherited a previous opening's digest.
                longer = smoke.MENU_TICKS + 1
                verify.return_value = json.dumps(dict(summary, EndTick=longer))
                with patch.dict(os.environ, CROSSING_MENU_REPLAY_SHA256=digest):
                    smoke.verify_menu_recording(project, path, dict(report, result=dict(result, tick=longer)))
                self.assertNotIn("CROSSING_MENU_REPLAY_SHA256", verify.call_args.kwargs["env"])
                geometry = survey["patrolGeometry"]
                stale = ("0" if geometry[0] != "0" else "1") + geometry[1:]
                for key, bad in dict(BoardVersion=version-1, layoutVersion=version-1, BoardCode="B0001111",
                                     SurveyStamp="2000000080001111",
                                     Seed=-7, guardSpeedMmPerSecond=survey["guardSpeedMmPerSecond"]+1,
                                     aimRevision=survey["aimRevision"]+1, patrolGeometry=stale,
                                     paired=False, FreeSites=False, CanWatch=False, Solo=True, Staged=True,
                                     rules="other", StartTick=1, EndTick=540, InputCount=3, FinalFingerprint="B"*64).items():
                    verify.return_value = json.dumps({**summary, key: bad})
                    with self.subTest(field=key), self.assertRaisesRegex(ValueError, key):
                        smoke.verify_menu_recording(project, path, report)
                for key in ("Seed", "SurveyStamp", "guardSpeedMmPerSecond", "aimRevision", "patrolGeometry", "FreeSites"):
                    verify.return_value = json.dumps({k: v for k, v in summary.items() if k != key})
                    with self.subTest(missing=key), self.assertRaisesRegex(ValueError, key):
                        smoke.verify_menu_recording(project, path, report)
                path.write_bytes(b"different recording")
                with self.assertRaisesRegex(ValueError, "Changed menu recording"):
                    smoke.verify_menu_recording(project, path, report)

    def test_menu_opens_at_live_yard(self):
        poses = [dict(frame=i, tick=i+1, applied=2, x=i-200 if i>89 else -200,
                      y=49, z=40, fov=39, range=65, scale=1, width=1920, height=1080,
                      qx=.35, qy=0, qz=0, qw=.94) for i in range(541)]
        width = smoke.fresh_survey(smoke.ROOT)["width"]
        for i in (330, 540):
            poses[i].update(range=width+100, x=0)
        poses[390]["range"] = 35
        poses[462]["range"] = 5.9
        report = dict(frames=541, applied=2, width=width)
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
            self.copy_menu_inputs(root)
            data = root / "Crossing/Builds/Stage" / smoke.release.APP / "Contents"
            metadata = data / "Resources/Data/il2cpp_data/Metadata/global-metadata.dat"
            metadata.parent.mkdir(parents=True)
            metadata.write_bytes(b"\0StageMatch\0")
            log = root / "build.log"
            rows = {"Contents/"+smoke.release.HOST: ["file", 1, "a"*64, 0o700]}
            review = "c"*64
            receipt = (rows, "b"*40, review)
            with patch.object(smoke.release.source_rights, "inventory_id", return_value=review):
                stamp = smoke.release.package_receipt(*receipt)
            log.write_text(json.dumps(stamp)+"\n")
            self.assertEqual(smoke.release.read_stage_receipt(log), stamp)
            log.write_text(log.read_text()*2)
            with self.assertRaisesRegex(ValueError, "one signed comparison"):
                smoke.release.read_stage_receipt(log)

            unrelated = root / "unrelated-checkout"
            unrelated.mkdir(mode=0o700)
            (unrelated / ".git").mkdir(mode=0o700)
            for path, refusal in ((unrelated, "outside checkouts"),
                                  (Path("/"), "isolated temporary directory")):
                with self.subTest(temp_parent=path), patch.dict(os.environ, TMPDIR=str(path)), \
                        patch.object(smoke.tempfile, "TemporaryDirectory", wraps=tempfile.TemporaryDirectory) as allocate, \
                        patch.object(smoke.isolation, "slot") as reserve, \
                        patch.object(smoke.isolation, "command") as launch, \
                        self.assertRaisesRegex(ValueError, refusal):
                    smoke.run_player(root, stamp, 0, False, None, root, False)
                allocate.assert_not_called()
                reserve.assert_not_called()
                launch.assert_not_called()
            self.assertEqual(list(unrelated.iterdir()), [unrelated / ".git"])

            def owned_launch(*args, **kwargs):
                with self.assertRaisesRegex(ValueError, "Another Stage operation"):
                    with smoke.stage_guard.hold(root / "Crossing"):
                        self.fail("Stage destination became writable during receipt-bound launch")
                raise TimeoutError

            with patch.object(smoke, "ROOT", root), patch.object(smoke.release, "private", side_effect=lambda p:p), \
                    patch.object(smoke.isolation, "slot"), patch.object(smoke, "controls") as controls, \
                    patch.object(smoke.player_native, "Bindings", return_value=self.bindings) as discover, \
                    patch.object(smoke.toolchain, "resolve", return_value={"paths": {}}), \
                    patch.object(smoke.release, "inspect", return_value=receipt), \
                    patch.object(smoke.release.source_rights, "inventory_id", return_value=review) as rights, \
                    patch.object(smoke.isolation, "command", side_effect=owned_launch) as run, \
                    patch.dict(os.environ, MERIDIAN_JOB_WORKERS="2", CROSSING_WATCH_OUTPUT="/unused"):
                with self.assertRaisesRegex(ValueError, "Signed Stage mismatch"):
                    smoke.exercise(root, dict(stamp, helper="other"), 0)
                run.assert_not_called()
                discover.assert_called_once_with(root / "Crossing")
                discover.reset_mock()
                rights.return_value = "d"*64
                with self.assertRaisesRegex(ValueError, "Product approval changed during package inspection"):
                    smoke.exercise(root, dict(stamp, productReview=rights.return_value), 0)
                run.assert_not_called()
                controls.assert_not_called()
                rights.return_value = review
                discover.reset_mock()
                with smoke.stage_guard.hold(root / "Crossing") as writer:
                    with self.assertRaisesRegex(ValueError, "Another Stage operation"):
                        smoke.exercise(root, stamp, 0)
                    run.assert_not_called()
                    borrowed = root / "borrowed-stage"
                    borrowed.mkdir()
                    with patch.dict(os.environ, {smoke.stage_guard.INHERITED: str(writer.descriptor)}), \
                            self.assertRaises(TimeoutError):
                        smoke.exercise(borrowed, stamp, 0)
                run.reset_mock()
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
                temp_parent = Path(os.environ.get("TMPDIR") or smoke.isolation.LOCK.parent).resolve()
                self.assertEqual(Path(env["TMPDIR"]).parent, temp_parent)
                self.assertEqual(Path(env["HOME"]).parent, Path(env["TMPDIR"]))
                self.assertFalse(Path(env["HOME"]).exists())

                with self.assertRaisesRegex(ValueError, "requested smoke entry"):
                    smoke.run_player(root, stamp, 0, False, None, root, False, solo=True)
                metadata.write_bytes(b"\0StageSolo\0")
                for other, draws, installed in ((True, None, False), (False, [1,2], False), (False, None, True)):
                    with self.assertRaisesRegex(ValueError, "fresh Stage profile"):
                        smoke.run_player(root, stamp, 0, other, draws, root, installed, solo=True)
                solo = root / "skirmish"
                solo.mkdir()
                with patch.dict(os.environ, CROSSING_STAGE_DRAWS="9,8", CROSSING_WATCH_REPLAY="/unused"), \
                        self.assertRaises(TimeoutError):
                    smoke.run_player(solo, stamp, 0, False, None, root, False, solo=True)
                command, launch = run.call_args.args[0], run.call_args.kwargs["env"]
                self.assertEqual([arg for arg in command if str(arg).startswith("-crossing-")],
                                 ["-crossing-stage-smoke", "-crossing-stage-solo"])
                self.assertEqual({k for k in launch if k.startswith("CROSSING_")}, {"CROSSING_WATCH_DEFAULTS"})

                repeat_solo = root / "repeat-skirmish"
                repeat_solo.mkdir()
                with self.assertRaises(TimeoutError):
                    smoke.run_player(repeat_solo, stamp, 0, False, [-7], root, False, solo=True)
                self.assertEqual(run.call_args.kwargs["env"]["CROSSING_STAGE_DRAWS"], "-7")

                with self.assertRaisesRegex(ValueError, "requested smoke entry"):
                    smoke.run_player(root, stamp, 0, False, None, root, False, host=True)
                metadata.write_bytes(b"\0StageHost\0")
                for menu, solo, draws, installed in ((True, False, None, False), (False, True, None, False),
                                                       (False, False, [4], False), (False, False, None, True)):
                    with self.assertRaisesRegex(ValueError, "fresh Stage profile"):
                        smoke.run_player(root, stamp, 0, menu, draws, root, installed, solo=solo, host=True)
                hosted = root / "hosted"
                hosted.mkdir()
                with patch.dict(os.environ, CROSSING_STAGE_DRAWS="9", CROSSING_WATCH_REPLAY="/unused"), \
                        self.assertRaises(TimeoutError):
                    smoke.run_player(hosted, stamp, 0, False, None, root, False, host=True)
                command, launch = run.call_args.args[0], run.call_args.kwargs["env"]
                self.assertEqual([arg for arg in command if str(arg).startswith("-crossing-")],
                                 ["-crossing-stage-smoke", "-crossing-stage-host"])
                self.assertEqual({k for k in launch if k.startswith("CROSSING_")}, {"CROSSING_WATCH_DEFAULTS"})

                # A repeat supplies only the map and start draws. The signed
                # live menu must never inherit a Watch scenario or saved profile.
                metadata.write_bytes(b"\0StageMenu\0")
                with patch.dict(os.environ, CROSSING_STAGE_DRAWS="9,8", CROSSING_WATCH_REPLAY="/unused"):
                    for draws in (None, [-7, 1]):
                        out = root / ("fresh" if draws is None else "repeat")
                        out.mkdir()
                        with self.assertRaises(TimeoutError):
                            smoke.run_player(out, stamp, 0, True, draws, root, False)
                        command, launch = run.call_args.args[0], run.call_args.kwargs["env"]
                        self.assertEqual([arg for arg in command if str(arg).startswith("-crossing-")],
                                         ["-crossing-stage-smoke", "-crossing-stage-menu"])
                        self.assertEqual(launch.get("CROSSING_STAGE_DRAWS"), None if draws is None else "-7,1")
                        allowed = {"CROSSING_WATCH_DEFAULTS"}
                        if draws is not None:
                            allowed.add("CROSSING_STAGE_DRAWS")
                        self.assertEqual({k for k in launch if k.startswith("CROSSING_")}, allowed)
                        self.assertNotIn("/unused", command)

                # Old signed products must be refused before they can
                # interpret an unknown switch as a deterministic menu run.
                run.reset_mock()
                with self.assertRaisesRegex(ValueError, "requested smoke entry"):
                    smoke.run_player(root, stamp, 0, True, None, root, False, realtime="3472x2266")
                metadata.write_bytes(b"\0StageMenu\0StageSolo\0StageRealtime\0")
                repeat = dict(realtime="4128x2586", diagnostic_repeat=True)
                with self.assertRaisesRegex(ValueError, "requested smoke entry"):
                    smoke.run_player(root, stamp, 0, True, [974787575,107299468], root, False, **repeat)
                with self.assertRaisesRegex(ValueError, "requested smoke entry"):
                    smoke.run_player(root, stamp, 0, True, None, root, False, realtime="3472x2266", compact=True)
                with self.assertRaisesRegex(ValueError, "requested smoke entry"):
                    smoke.run_player(root, stamp, 0, False, None, root, False, solo=True, supply=True)
                for menu,solo,host,draws,installed,size in (
                        (True,False,False,None,False,"1920x1080"), (False,False,False,None,False,"3472x2266"),
                        (True,False,False,[1,2],False,"3472x2266"), (True,False,False,None,True,"3472x2266"),
                        (False,True,False,[3],False,"3472x2266"), (True,False,True,None,False,"3472x2266")):
                    with self.assertRaisesRegex(ValueError, "Real-time checks"):
                        smoke.run_player(root, stamp, 0, menu, draws, root, installed,
                                         solo=solo, host=host, realtime=size)
                run.assert_not_called()
                metadata.write_bytes(b"\0StageMenu\0StageRealtime\0StageDiagnosticRepeat\0")
                out = root/"repeat-live"
                out.mkdir()
                with self.assertRaises(TimeoutError):
                    smoke.run_player(out, stamp, 0, True, [974787575,107299468], root, False, **repeat)
                command, launch = run.call_args.args[0], run.call_args.kwargs["env"]
                self.assertEqual([arg for arg in command if str(arg).startswith("-crossing-")],
                                 ["-crossing-stage-smoke","-crossing-stage-menu",
                                  "-crossing-stage-realtime","-crossing-stage-repeat"])
                self.assertEqual(launch["CROSSING_STAGE_DRAWS"], "974787575,107299468")
                self.assertEqual(run.call_args.kwargs["memory_trace"], out/"player-memory.jsonl")
                self.assertFalse({"-noaudio","-disable-audio","-job-worker-count","-nographics"} & set(command))
                metadata.write_bytes(b"\0StageMenu\0StageSolo\0StageRealtime\0StageCompact\0")
                for size in ("3472x2266", "4128x2586"):
                    out = root / ("compact-"+size)
                    out.mkdir()
                    with self.assertRaises(TimeoutError):
                        smoke.run_player(out, stamp, 0, True, None, root, False, realtime=size, compact=True)
                    command, launch = run.call_args.args[0], run.call_args.kwargs["env"]
                    self.assertEqual([arg for arg in command if str(arg).startswith("-crossing-")],
                                     ["-crossing-stage-smoke","-crossing-stage-menu",
                                      "-crossing-stage-realtime","-crossing-stage-compact"])
                    self.assertEqual({k for k in launch if k.startswith("CROSSING_")}, {"CROSSING_WATCH_DEFAULTS"})
                    self.assertEqual(run.call_args.kwargs["memory_trace"], out / "player-memory.jsonl")
                    for route in ("menu","solo"):
                        out = root / (route+"-"+size)
                        out.mkdir()
                        with self.assertRaises(TimeoutError):
                            smoke.run_player(out, stamp, 0, route=="menu", None, root, False,
                                             solo=route=="solo", realtime=size)
                        command, launch = run.call_args.args[0], run.call_args.kwargs["env"]
                        self.assertEqual(command[0], data / smoke.release.PLAYER)
                        self.assertEqual(run.call_args.kwargs["memory_trace"], out / "player-memory.jsonl")
                        self.assertEqual(run.call_args.kwargs["timeout"], 180)
                        self.assertTrue({"-batchmode","-crossing-stage-"+route,"-crossing-stage-realtime"} <= set(command))
                        self.assertNotIn("-crossing-stage-compact", command)
                        self.assertFalse({"-noaudio","-disable-audio","-job-worker-count","-nographics"} & set(command))
                        self.assertEqual([command[command.index("-screen-"+key)+1] for key in ("width","height")],
                                         size.split("x"))
                        self.assertEqual({k for k in launch if k.startswith("CROSSING_")}, {"CROSSING_WATCH_DEFAULTS"})
                        self.assertNotIn("MERIDIAN_JOB_WORKERS", launch)
                        self.assertFalse(Path(launch["HOME"]).exists())

                metadata.write_bytes(b"\0StageSolo\0StageRealtime\0StageSupply\0")
                out = root / "journey"
                out.mkdir()
                with patch.dict(os.environ, CROSSING_STAGE_DRAWS="123"), self.assertRaises(TimeoutError):
                    smoke.run_player(out, stamp, 0, False, None, root, False, solo=True, supply=True)
                command, launch = run.call_args.args[0], run.call_args.kwargs["env"]
                self.assertEqual([arg for arg in command if str(arg).startswith("-crossing-")],
                                 ["-crossing-stage-smoke", "-crossing-stage-solo", "-crossing-stage-supply"])
                self.assertTrue("-batchmode" in command and "-force-metal" in command)
                self.assertFalse({"-noaudio","-disable-audio","-job-worker-count","-nographics"} & set(command))
                self.assertNotIn("CROSSING_STAGE_DRAWS", launch)
                self.assertEqual([command[command.index("-screen-"+k)+1] for k in ("width","height")], ["1920","1080"])
                self.assertEqual(run.call_args.kwargs["timeout"], 780)
                self.assertEqual(run.call_args.kwargs["memory_trace"], out / "player-memory.jsonl")
