"""Negative controls for the package gate and offscreen completion. Never start a player."""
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

    @staticmethod
    def menu_log(survey):
        catalogue = ",".join(f"{key}:{value}" for key, value in survey["localDefaults"].items())
        return (LOBBY+
                f"Stage geometry marginMm={survey['marginMm']} topMm={survey['topMm']} bottomMm={survey['bottomMm']} "
                f"expectedWidth={survey['width']} expectedHeight={survey['height']} expectedBoard=A0001111 "
                "sameSurvey=True sameLots=True sameRoots=True expanded=True rich=True freePlacement=True mainReaches=9 channelDriftMm=52000 cliffWalls=31\n"
                f"Stage defaults ordinary=True defaults=True standardRules=DEF01234 guardSpeedMmPerSecond={survey['guardSpeedMmPerSecond']} "
                f"local={catalogue}\n"
                f"Stage menu draws=-7,1 repeated=False board=A0001111 v={survey['version']} "
                f"width={survey['width']} height={survey['height']} relief=True pov=-1 rules=DEF01234 sky=Day quality=PC\n"
                f"Stage terrain bankVertices=84000 bankIndices=120000 bankTriangles=40000 bankWidthMm={survey['marginMm']*2} "
                "channelVertices=32000 channelIndices=90000 channelTriangles=30000 "
                f"channelEndMm={survey['basinEndMm']} channelSpanMm=131000 habitat=True heights=True foliage=True\n"
                "Stage landform acrossMm=700 alongMm=1020 shoreRiseMm=3250 dry=True approach=-200000,-389000\n"
                "Stage ground floor=True litter=True ballast=True loam=True track=True shader=Crossing/ValleySurface\n"
                "Stage inspection patrol=13 seat=0 at=-201000,-32000\n"
                "Stage highland sampled=7 mainCrownViews=2 overviewCrownViews=2 pixels=unknown\n"
                "Stage menu complete frames=541 tick=541 applied=2 replay="+"A"*64+"\n"
                "Input System module state changed to: Shutdown.\n")

    @staticmethod
    def recorded_menu(survey):
        return dict(BoardVersion=survey["version"], layoutVersion=survey["version"],
                    BoardCode="A0001111", Seed=(-7 & 0x7fffffff),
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

    def test_ordinary_menu_needs_real_bank_materials(self):
        # A valid signed build can ship the assets but skip the floor or
        # a scan on a default roll. Keep this independent of Watch.
        survey = smoke.fresh_survey(smoke.ROOT)
        version = survey["version"]
        text = self.menu_log(survey)
        result = smoke.menu_result(text)
        self.assertEqual(result["draws"], [-7, 1])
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
        for key in ("sameSurvey", "sameLots", "sameRoots", "expanded", "rich", "freePlacement", "habitat", "heights", "foliage",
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
        # Exercise a changed width and height without retaining a predecessor
        # map, reconstructing generation, or pinning a particular profile.
        with tempfile.TemporaryDirectory() as tmp:
            project = Path(tmp).resolve()
            self.copy_menu_inputs(project)
            original = smoke.fresh_survey(project)
            for path, field in ((smoke.LAYOUT, "HomeDepth"), (smoke.FRONTIER, "BasinDepth")):
                target = project / path
                code, count = re.subn(rf"\b({field}\s*=\s*)([^,;]+)", r"\1(\2)+1000", target.read_text())
                self.assertEqual(count, 1)
                target.write_text(code)
            changed = smoke.fresh_survey(project)
            for key in ("width", "height"):
                self.assertGreater(changed[key], original[key])
            smoke.menu_result(self.menu_log(changed), project=project)
            with self.assertRaisesRegex(ValueError, "menu map"):
                smoke.menu_result(self.menu_log(original), project=project)

    def test_current_label_cannot_hide_a_pinched_seaway(self):
        with tempfile.TemporaryDirectory() as tmp:
            project = Path(tmp).resolve()
            self.copy_menu_inputs(project)
            expected = smoke.fresh_survey(project)
            coast = project / smoke.COAST
            original = coast.read_text()
            for field, value in (("Offing", "0"), ("ReturnWidth", "FlankReach"), ("Reach", "ShelfReach")):
                with self.subTest(field=field):
                    code, count = re.subn(rf"\b({field}\s*=\s*)([^,;]+)", rf"\g<1>{value}", original)
                    self.assertEqual(count, 1)
                    coast.write_text(code)
                    with self.assertRaisesRegex(ValueError, "turning clearance"):
                        smoke.fresh_survey(project)
            coast.write_text(original)
            self.assertEqual(smoke.fresh_survey(project), expected)

    def test_only_the_direct_production_roll_is_admitted(self):
        # Stage compares the live plan to a separate generation from the
        # random draw. Catch a source fallback before incurring a player run.
        with tempfile.TemporaryDirectory() as tmp:
            project = Path(tmp).resolve()
            self.copy_menu_inputs(project)
            expected = smoke.fresh_survey(project)
            board = project / smoke.BOARD
            layout = project / smoke.LAYOUT
            original = board.read_text()
            code = layout.read_text()
            promoted = expected["version"] + 1
            updated, count = re.subn(r"(public const int Version\s*=\s*)\d+",
                                     rf"\g<1>{promoted}", code)
            self.assertEqual(count, 1)
            layout.write_text("/* public const int Version = 1; */\n"+updated)
            self.assertEqual(smoke.fresh_survey(project), {**expected, "version": promoted})
            promoted_log = self.menu_log({**expected, "version": promoted})
            self.assertEqual(smoke.menu_result(promoted_log, project=project)["survey"], promoted)
            with self.assertRaisesRegex(ValueError, "menu map"):
                smoke.menu_result(self.menu_log(expected), project=project)
            for old, new in (("var board=GenerateSurvey(", "var board=Fallback("),
                             ("seed&int.MaxValue,compact,cover", "0,compact,cover"),
                             ("template?.Rich??true", "template?.Rich??false"),
                             ("var board=GenerateSurvey(", "if(compact) return true; var board=GenerateSurvey("),
                             ("revised=board;", "revised=template!;"),
                             ("if(!board.Playable()) return false;", "if(!board.Playable()) return true;"),
                             ("revised=board;", "revised=Fallback(board);"),
                             ("template?.Capacity??MaxStarts);", "template?.Capacity??MaxStarts).WithOther();")):
                self.assertIn(old, original)
                board.write_text(original.replace(old, new) + "\n/*"+original+"*/")
                with self.subTest(change=new), self.assertRaisesRegex(ValueError, "GenerateSurvey"):
                    smoke.menu_result(promoted_log, project=project)
            board.write_text(original)
            for bad in (updated + "\npublic const int Version = 1;", ""):
                layout.write_text(bad)
                with self.assertRaises(ValueError):
                    smoke.fresh_survey(project)
            # Change the live draw or its consumer. A matching historical
            # comment or neighbouring method cannot supply the contract.
            for old, new in (("new RidgeMap(DrawSurvey(", "Fallback(DrawSurvey("),
                             ("DrawSurvey(seed,compact,coverCount", "DrawSurvey(seed,false,coverCount"),
                             ("sourceSeed=seed", "sourceSeed=0"),
                             ("CurrentExtension(seed,expanded,rich)", "0"),
                             ("return parameters;", "return Fallback(parameters);")):
                self.assertIn(old, updated)
                layout.write_text(updated.replace(old, new, 1) + "\n/*" + updated + "*/")
                with self.subTest(change=new), self.assertRaisesRegex(ValueError, "survey"):
                    smoke.fresh_survey(project)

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
                    patch.object(smoke.subprocess, "check_output", return_value=json.dumps(self.recorded_menu(survey))) as verify:
                receipt = smoke.exercise(project, {}, 0, menu=True)
                self.assertEqual(receipt["freshSurvey"]["sourceSealSHA256"], smoke.sha(seal))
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
                def change_seal(*args):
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
                with self.assertRaisesRegex(ValueError, "Changed sealed menu input"):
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
                verify.assert_called_once_with([project / "Crossing/Tools/scenario.sh", "verify", path], cwd=project)
                geometry = survey["patrolGeometry"]
                stale = ("0" if geometry[0] != "0" else "1") + geometry[1:]
                for key, bad in dict(BoardVersion=version-1, layoutVersion=version-1, BoardCode="B0001111",
                                     Seed=-7, guardSpeedMmPerSecond=survey["guardSpeedMmPerSecond"]+1,
                                     aimRevision=survey["aimRevision"]+1, patrolGeometry=stale,
                                     paired=False, FreeSites=False, CanWatch=False, Solo=True, Staged=True,
                                     rules="other", StartTick=1, EndTick=540, InputCount=3, FinalFingerprint="B"*64).items():
                    verify.return_value = json.dumps({**summary, key: bad})
                    with self.subTest(field=key), self.assertRaisesRegex(ValueError, key):
                        smoke.verify_menu_recording(project, path, report)
                for key in ("Seed", "guardSpeedMmPerSecond", "aimRevision", "patrolGeometry", "FreeSites"):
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
