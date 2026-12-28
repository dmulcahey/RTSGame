"""Exercise one receipt-bound, ordinary signed Stage under a fresh offscreen profile."""
import argparse
import ast
import csv
import json
import math
import os
from pathlib import Path
import re
import shutil
import subprocess
import sys
import tempfile

import feature_evidence
from multiplayer import TRIVIA
import player_native
import toolchain
import workspace
from unity_log import check_shutdown
from watch_defaults import settings_map
from watch_graphics import MODES
from workspace import require, sha, unique

ROOT = Path(__file__).resolve().parents[2]
sys.path[:0] = [str(ROOT / ".agents/skills/crossing-release/scripts"), str(ROOT / "benchmark")]
import isolation
import release

BOARD = "Crossing/Assets/Core/RidgeBoard.cs"
LAYOUT = "Crossing/Assets/Core/RidgeLayout.cs"
FRONTIER = "Crossing/Assets/Core/RidgeFrontier.cs"
COAST = "Crossing/Assets/Core/RidgeCoast.cs"
DUEL = "Crossing/Assets/Core/Duel.cs"
MOUNT = "Crossing/Assets/Core/RidgeScale.cs"
SCALE_DATA = "Crossing/Assets/Core/RidgeScaleData.cs"
LOCAL = "Crossing/Assets/Client/RidgeLocalSettings.cs"
DEFAULTS = {"ReportPolicy": "Crossing/Assets/Link/ReportChanges.cs",
            "MatchIssue": "Crossing/Assets/Core/MatchIssue.cs",
            "RidgeFormation": "Crossing/Assets/Core/RidgeFormation.cs"}
STAGE = "Crossing/Assets/Client/StageSmoke.cs"
SCENARIO = "Crossing/Tools/scenario.sh"
MENU_INPUTS = (BOARD, LAYOUT, FRONTIER, COAST, DUEL, MOUNT, SCALE_DATA, STAGE,
               "Crossing/Assets/Core/RidgeShelf.cs", "Crossing/Assets/Core/RidgeConfig.cs",
               "Crossing/Assets/Valley/RidgePlantBatches.cs", "Crossing/Assets/Valley/ValleyScene.cs",
               LOCAL, *DEFAULTS.values(),
               "Crossing/Assets/Client/RidgeBoardMenu.cs", "Crossing/Assets/Client/RidgeSpectator.cs",
               "Crossing/Tests/ScenarioFiles.cs", "Crossing/Tests/ScenarioCommand.cs",
               SCENARIO, "Crossing/Tools/scenario.py", "Crossing/Tools/python.sh")


def built(log):
    rows = [json.loads(line, object_pairs_hook=unique) for line in log.read_text().splitlines()
            if line.startswith("{") and '"payloadSHA256"' in line]
    require(len(rows) == 1, "Need one signed comparison from CROSSING_VERIFY_PACKAGE=1")
    return rows[0]


def dependencies(helper, plugin, bindings):
    require(helper.is_file() and not helper.is_symlink() and os.access(helper, os.X_OK), "Missing executable helper")
    bindings.check_exports(plugin)


def controls(data, scratch, bindings):
    # Reject an absent helper and an actual Mach-O without the plugin exports.
    # Do not mutate, re-sign or launch a damaged application.
    host, plugin = data / release.HOST, data / release.PLUGIN
    dependencies(host, plugin, bindings)
    for helper, bundle, cause in ((scratch / "missing", plugin, "Missing executable helper"),
                                  (host, data / release.PLAYER, "CrossingServerSpawn")):
        try:
            dependencies(helper, bundle, bindings)
        except ValueError as error:
            if cause not in str(error):
                raise
        else:
            raise ValueError("Missed negative control "+cause)


def graphics(text):
    check_shutdown(text)
    # The lobby bakes fall tracks before the public scene finishes loading.
    # A clean shutdown alone can hide a refused unload and stranded proxies.
    require(text.splitlines().count("Fall physics scene released.") == 1 and
            not any(s in text for s in ("Unloading the last loaded scene", "Fall physics scene unload refused.",
                                         "Fall physics scene still loaded.")), "Fall physics scene was not retired")
    require(not any(s in text for s in ("Exception:", "Assertion failed", "Failed to initialize graphics",
            "Shader error", "Failed to load plugin", "Plugin loading is only allowed on main thread")),
            "Unity reported an error")
    _, device, mode = MODES["native"]
    created = re.findall(r"^GfxDevice: creating device client; kGfxThreadingMode(\w+)\s*$", text, re.M)
    require(created == [device], "Unexpected graphics initialization")
    return mode


def results(text):
    mode = graphics(text)
    markers = [s for s in text.splitlines() if s.startswith("Stage smoke ")]
    require(len(markers) == 1, "Missing or duplicate Stage completion")
    match = re.fullmatch(rf"Stage smoke IL2CPP Metal {mode} seed=(\d+) board=([A-F0-9]{{8}}) invalid=refused "
                         r"tick=([1-9]\d*) damage=([1-9]\d*) inputs=([1-9]\d*) replay=([A-F0-9]{64}) retired=2 "
                         r"save=confirmed refusal=reported reads=revoked closed=combined", markers[0])
    require(match and "Input System module state changed to: Shutdown." in text.split(markers[0], 1)[1],
            "Incomplete Stage run or shutdown")
    seed, board, tick, damage, inputs, digest = match.groups()
    return dict(seed=int(seed), board=board, tick=int(tick), damage=int(damage), inputs=int(inputs),
                save="confirmed", refusal="reported", reads="revoked", closed="combined",
                replay=digest, requestedGraphics="native", graphics=mode,
                display=feature_evidence.display(text, scope="offscreen"))


def survey_bounds(*sources):
    # Public wire limits are independent of Width, Height and the player's
    # SurveyDimensions helper. Resolve only the integer arithmetic they use.
    terms = {}
    for declaration in re.findall(r"constint([^;]+);", "".join(sources)):
        for field in declaration.split(","):
            key, _, expression = field.partition("=")
            terms.setdefault(key, []).append(expression)

    def value(key, path=()):
        require(key not in path and len(terms.get(key, ())) == 1, f"Unresolved survey limit {key}")
        expression = re.sub(r"\b(?:RidgeMap|RidgeCoast|RidgeLayout)\.", "", terms[key][0])
        def integer(node):
            if isinstance(node, ast.Name):
                return value(node.id, path + (key,))
            if isinstance(node, ast.Constant) and type(node.value) is int:
                return node.value
            if isinstance(node, ast.BinOp):
                a, b = integer(node.left), integer(node.right)
                if isinstance(node.op, ast.Add):
                    return a + b
                if isinstance(node.op, ast.Sub):
                    return a - b
                if isinstance(node.op, ast.Mult):
                    return a * b
                # Physical dimensions are nonnegative. C# integer division
                # rounds a partial survey step down before adding clearance.
                if isinstance(node.op, ast.Div) and a >= 0 and b > 0:
                    return a // b
            raise ValueError(f"Unsupported survey limit {key}")
        try:
            return integer(ast.parse(expression, mode="eval").body)
        except SyntaxError as error:
            raise ValueError(f"Invalid survey limit {key}") from error

    left, right, top, bottom = map(value, ("MinX", "MaxX", "LowestY", "MaxY"))
    width, height = right - left, bottom - top
    require(left + right == 2 * value("OriginX") and min(width, height) > 1000 and
            width % 1000 == height % 1000 == 0 and value("BasinEnd") > value("MaxStation") >= 0 and
            value("StationStep") > 0, "Invalid standard survey bounds")
    # A falsely labelled survey with the unextended limits strands
    # skimmers when a headland fills its shelf. Check the chart itself.
    step, offing = value("StationStep"), value("Offing")
    clearance = value("SoundingMargin") + offing
    require(offing >= 0 and offing % step == 0 and
            value("Reach") == value("ShelfReach") + offing and
            value("ReturnWidth") == value("FlankReach") + offing and
            2 * value("StandOff") < clearance <= 2 * value("StandOff") + step,
            "Invalid coastal turning clearance")
    return dict(width=width // 1000, height=height // 1000, marginMm=width // 2, topMm=top, bottomMm=bottom,
                basinEndMm=value("BasinEnd"), stationStepMm=value("StationStep"), maxStationMm=value("MaxStation"))


def fresh_survey(project):
    """Bind an ordinary fresh roll and its physical replay profile to the sealed build."""
    def source(name):
        path = project / name
        require(path.is_file() and path.resolve() == path, f"Missing or linked survey source: {name}")
        # The same C# token filter as preflight. Ignore examples in strings
        # and comments. Keep only the identity and catalogue key literals.
        def literal(m):
            if m[0].startswith("/"):
                return " "
            if name == LOCAL and re.fullmatch(r'"\w+"', m[0]):
                return m[0]
            return m[0] if name == SCALE_DATA and re.fullmatch(r'"[a-f0-9]{64}"', m[0]) else '""'
        return "".join(TRIVIA.sub(literal, path.read_text(encoding="utf-8-sig")).split())

    def one(code, pattern, field):
        found = re.findall(pattern, code)
        require(len(found) == 1, f"Need one current {field} declaration")
        return found[0]

    # Only a playable result of this exact draw may become the new map.
    # Failed validation must leave the caller's prior map untouched.
    body = r"\([^{};]*\)\{((?:[^{}]|\{[^{}]*\})*)\}"
    roll = one(source(BOARD), "publicstaticboolTryRollBoard" + body, "RidgeMap.TryRollBoard")
    direct = ("revised=template!;if(!RidgeConfig.Setting(RidgeConfig.CoverIndex).Accepts(cover))returnfalse;"
              "try{varboard=GenerateSurvey(seed&int.MaxValue,compact,cover,template?.Expanded??true,"
              "template?.Rich??true,template?.Capacity??MaxStarts);"
              "if(!board.Playable())returnfalse;revised=board;returntrue;}"
              "catch(UnsupportedOpening){returnfalse;}")
    require(roll == direct,
            "Fresh board must use the direct GenerateSurvey result")
    layout = source(LAYOUT)
    # The draw is also the production replay contract. Check direct
    # forwarding independently of the draw body. A block search starting
    # at an expression-bodied wrapper can accidentally read the next method.
    construct = ("privatestaticRidgeMapGenerateSurvey(intseed,boolcompact,intcoverCount,"
                 "boolexpanded,boolrich,intcapacity)=>newRidgeMap(DrawSurvey("
                 "seed,compact,coverCount,expanded,rich,capacity)){sourceSeed=seed};")
    require(layout.count(construct) == 1 and layout.count("privatestaticRidgeMapGenerateSurvey(") == 1,
            "Missing direct current survey construction")
    draw = one(layout, r"internalstaticint\[\]DrawSurvey" + body, "RidgeMap.DrawSurvey")
    require(draw.count("return") == 1 and draw.endswith(
        "parameters[Extension]=CurrentExtension(seed,expanded,rich);returnparameters;"),
        "Missing current survey draw")
    version = one(layout.partition("publicsealedpartialclassRidgeMap{")[2],
                  r"publicconstintVersion=([1-9]\d*)[,;]", "RidgeMap.Version")
    speed = one(source(DUEL), r'GuardProjectileSpeed=newRidgeSetting\("","","",([1-9][\d_]*),',
                "Duel.GuardProjectileSpeed")
    mount = source(MOUNT)
    aim = one(mount, r"internalconstintAimRevision=([1-9]\d*);", "RidgeMountGeometry.AimRevision")
    require("Identity()=>RidgeScaleData.GroundedGeometry;" in mount, "Missing Grounded mount identity")
    geometry = one(source(SCALE_DATA), r'internalconststringGroundedGeometry="([a-f0-9]{64})";',
                   "RidgeScaleData.GroundedGeometry")
    # Compare the printed catalogue and effective profile to the sealed
    # defaults. Reading only those two observations permits coordinated drift.
    local = source(LOCAL)
    owners = {owner: source(path) for owner, path in DEFAULTS.items()}
    def initial(value):
        if value == "(int)HdrPreference.Auto":
            return int(one(local, r"enumHdrPreference\{Auto=(\d+),", value))
        if value.isdecimal():
            return int(value)
        owner, _, key = value.partition(".")
        require(owner in owners and key.isidentifier(), f"Unknown local default {value}")
        return int(one(owners[owner], r"(?:constint|,)" + key + r"=(\d+)[,;]", value))
    fields = re.findall(r'=Define\("(\w+)","[^"]*",([^,]+),', local)
    require(fields and len(fields) == local.count("=Define("), "Incomplete local defaults")
    defaults = unique((key, initial(value)) for key, value in fields)
    return dict(version=int(version), guardSpeedMmPerSecond=int(speed), aimRevision=int(aim),
                patrolGeometry=geometry, localDefaults=defaults, **survey_bounds(layout, source(FRONTIER), source(COAST)))


def menu_result(text, draws=None, *, project=None):
    mode = graphics(text)
    def one(pattern):
        prefix = pattern.partition("=")[0] + "="
        rows = [line for line in lines if line.startswith(prefix)]
        match = len(rows) == 1 and re.fullmatch(pattern, rows[0])
        require(match, "Missing, malformed or duplicate menu evidence: " + prefix)
        return match.groups()
    lines = [line for line in text.splitlines() if line.startswith("Stage ")]
    entropy, repeat, board, survey, width, height, relief, rules, sky, quality = one(
        r"Stage menu draws=(-?\d+,-?\d+) repeated=(True|False) board=([A-F0-9]{8}) v=(\d+) "
        r"width=(\d+) height=(\d+) relief=(True|False) pov=-1 rules=([A-F0-9]{8}) sky=(\w+) quality=(.+)")
    require((repeat == "True") == (draws is not None) and
            (draws is None or entropy == ",".join(map(str, draws))), "Wrong entropy source")
    expected = fresh_survey(project or ROOT)
    require(survey == str(expected["version"]) and (int(width), int(height)) == (expected["width"], expected["height"])
            and relief == "True" and sky == "Day",
            f"Unexpected menu map or opening light: expected v{expected['version']} {expected['width']}x{expected['height']} "
            f"with relief and Day, saw v{survey} {width}x{height} relief={relief} sky={sky}")
    margin, top, bottom, full_width, full_height, fresh, reaches, drift, cliffs = one(
        r"Stage geometry marginMm=(\d+) topMm=(-?\d+) bottomMm=(-?\d+) "
        r"expectedWidth=(\d+) expectedHeight=(\d+) expectedBoard=([A-F0-9]{8}) "
        r"sameSurvey=True sameLots=True sameRoots=True expanded=True rich=True freePlacement=True "
        r"mainReaches=([1-9]\d*) channelDriftMm=([1-9]\d*) cliffWalls=([1-9]\d*)")
    require((int(margin), int(top), int(bottom)) == (expected["marginMm"], expected["topMm"], expected["bottomMm"])
            and (full_width, full_height, fresh) == (width, height, board) and int(drift) < int(margin),
            "Menu geometry differs from the sealed bounds or independent roll")
    bank, bank_indices, bank_triangles, bank_width, channel, channel_indices, channel_triangles, end, span = map(int, one(
        r"Stage terrain bankVertices=(\d+) bankIndices=(\d+) bankTriangles=(\d+) bankWidthMm=(\d+) "
        r"channelVertices=(\d+) channelIndices=(\d+) channelTriangles=(\d+) "
        r"channelEndMm=(\d+) channelSpanMm=(\d+) habitat=True heights=True foliage=True"))
    # Matching bounds and live materials alone can describe an empty draw.
    for name, vertices, indices, triangles in (("bank", bank, bank_indices, bank_triangles),
                                                ("channel", channel, channel_indices, channel_triangles)):
        require(vertices >= 3 and triangles > 0 and indices == 3 * triangles,
                f"Invalid {name} terrain mesh: {vertices} vertices, {indices} indices, {triangles} triangles")
    station = expected["basinEndMm"] - end
    require(bank_width == 2 * int(margin) and int(drift) <= span <= bank_width
            and end > 0 and abs(station) <= expected["maxStationMm"] and station % expected["stationStepMm"] == 0,
            "Rendered terrain does not cover the active catchment")
    standard, speed, catalogue = one(
        r"Stage defaults ordinary=True defaults=True standardRules=([A-F0-9]{8}) guardSpeedMmPerSecond=(\d+) local=(\S+)")
    defaults = settings_map(catalogue)
    require(standard == rules and int(speed) == expected["guardSpeedMmPerSecond"] and defaults == expected["localDefaults"],
            "Wrong menu rules, speed or defaults")
    across, along, rise, dry, x, y = one(
        r"Stage landform acrossMm=(\d+) alongMm=(\d+) shoreRiseMm=(\d+) dry=(True|False) approach=(-?\d+),(-?\d+)")
    require(min(int(across), int(along), int(rise)) > 0 and dry == "True",
            "Missing playable relief or dry shore approach")
    patrol, seat, gx, gy = one(r"Stage inspection patrol=([1-9]\d*) seat=([01]) at=(-?\d+),(-?\d+)")
    floor, litter, ballast, loam, track, shader = one(
        r"Stage ground floor=(True|False) litter=(True|False) ballast=(True|False) "
        r"loam=(True|False) track=(True|False) shader=(.+)")
    require(shader == "Crossing/ValleySurface" and quality == "PC", "Unexpected ground shader or quality")
    # A visible woodlot can survive complete loss of the separate highland
    # pass. Local views may have no candidate. Require a main-lens crown on
    # at least one of the two existing full-survey views.
    sampled, crowns, overviews = map(int, one(
        r"Stage highland sampled=(\d+) mainCrownViews=(\d+) overviewCrownViews=(\d+) pixels=unknown"))
    require(sampled == 7 and 0 < overviews <= 2 and 0 <= crowns - overviews <= sampled - 2,
            "Missing or inconsistent highland submissions")
    frames, tick, applied, digest = one(
        r"Stage menu complete frames=(\d+) tick=(\d+) applied=(\d+) replay=([A-F0-9]{64})")
    require("Input System module state changed to: Shutdown." in text.split("Stage menu complete", 1)[1]
            and int(frames) == int(tick) == 541 and int(applied)>0, "Incomplete live menu sequence")
    require(floor == litter == ballast == loam == track == "True",
            f"Ordinary presentation fallback: floor={floor} litter={litter} ballast={ballast} loam={loam} track={track}")
    return dict(draws=list(map(int, entropy.split(","))), repeated=draws is not None, board=board,
                survey=int(survey), width=int(width), height=int(height), rules=rules, sky=sky, quality=quality,
                shader=shader, localDefaults=defaults,
                highland=dict(sampled=sampled, mainCrownViews=crowns, overviewCrownViews=overviews, pixels=None),
                terrain=dict(mainReaches=int(reaches), channelDriftMm=int(drift), cliffWalls=int(cliffs),
                             bankVertices=bank, bankIndices=bank_indices, bankTriangles=bank_triangles, bankWidthMm=bank_width,
                             channelVertices=channel, channelIndices=channel_indices, channelTriangles=channel_triangles,
                             channelEndMm=end, channelSpanMm=span),
                landform=dict(acrossMm=int(across), alongMm=int(along), shoreRiseMm=int(rise), approach=[int(x), int(y)]),
                inspection=dict(patrol=int(patrol), seat=int(seat), at=[int(gx), int(gy)]),
                frames=int(frames), tick=int(tick), applied=int(applied), replay=digest, graphics=mode,
                display=feature_evidence.display(text, scope="offscreen"))


def menu_poses(poses, result):
    require(len(poses) == result["frames"] and int(poses[-1]["applied"]) == result["applied"],
            "Missing menu frames or live commands")
    for i, frame in enumerate(poses):
        require(int(frame["frame"]) == i and int(frame["tick"]) == i+1 and
                all(math.isfinite(float(v)) for v in frame.values()) and float(frame["scale"])>0 and
                int(frame["width"])>0 and int(frame["height"])>0 and math.isclose(float(frame["fov"]), 39),
                f"Unexpected menu frame {i}")
    # Compare the first view to the established west-yard jump before
    # leaving it. A new whole-map opening or an inert jump must fail.
    yard = poses[89]
    require(all(math.isclose(float(poses[0][k]), float(yard[k]), abs_tol=0.001)
                for k in ("x","y","z","range","fov")) and
            math.isclose(float(yard["range"]), 65, abs_tol=.001) and
            float(yard["x"]) < 0 < float(poses[269]["x"]), "Unexpected live yard opening")
    for index in (84, 144, 204, 264):
        require(math.isclose(float(poses[index]["range"]), 65, abs_tol=.001), f"Unexpected command range at {index}")
    require(len({(round(float(poses[i]["x"])), round(float(poses[i]["z"]))) for i in (84, 144, 204, 264)}) == 4,
            "Missing distinct yard, woodland or shore view")
    require(math.isclose(float(poses[390]["range"]), 35, abs_tol=.2) and
            math.isclose(float(poses[462]["range"]), 5.9, abs_tol=.1), "Missing approach or inspection zoom")
    require(float(poses[330]["range"]) > result["width"]/2 and
            all(math.isclose(float(poses[330][k]), float(poses[-1][k]), abs_tol=.005)
                for k in ("x","y","z","range","qx","qy","qz","qw")), "Overview did not return")


def menu_settings(path, result):
    require(path.is_file() and not path.is_symlink(), "Missing or linked effective settings")
    digest = sha(path)
    rows = path.read_text(encoding="utf-8-sig").splitlines()
    require(rows and all(re.fullmatch(r"\w+=\d+", row) for row in rows), "Malformed effective settings")
    effective = unique((key, int(value)) for key, value in (line.split("=") for line in rows))
    require(effective == result["localDefaults"] and sha(path) == digest, "Changed ordinary menu settings")
    return digest


def menu_files(folder, result):
    from PIL import Image
    settings = menu_settings(folder / "settings.txt", result)
    with (folder / "frames.csv").open() as rows:
        poses = list(csv.DictReader(rows))
    menu_poses(poses, result)
    images = {}
    for i in range(0, len(poses), 2):
        path = folder / f"menu-{i:03}.png"
        with Image.open(path) as image:
            require(image.size == (1920, 1080) and image.mode == "RGB" and
                    any(b>a for a, b in image.getextrema()), f"Invalid frame {path.name}")
        images[path.name] = sha(path)
    require(len(set(images.values())) > 1, "Static menu sequence")
    return {**images, "settings.txt": settings, **{name: sha(folder/name) for name in ("frames.csv", "menu.rcm")}}


def verify_menu_recording(project, path, report):
    # Independent decoder and replay in the selected build workspace. A
    # relabelled menu log or inherited terrain flag cannot establish identity.
    require(path.is_file() and path.resolve() == path, "Missing or linked menu recording")
    digest = report["evidence"]["menu.rcm"]
    require(sha(path) == digest, "Changed menu recording")
    raw = subprocess.check_output([project / SCENARIO, "verify", path], cwd=project)
    replay = json.loads(raw, object_pairs_hook=unique)
    require(sha(path) == digest and isinstance(replay, dict), "Invalid or changed menu recording")
    result = report["result"]
    expected = fresh_survey(project)
    require(result["survey"] == expected["version"] and
            all(result.get(key) == expected[key] for key in ("width", "height", "localDefaults")),
            "Changed fresh survey contract")
    for key, value in dict(BoardVersion=expected["version"], layoutVersion=expected["version"],
                           BoardCode=result["board"], Seed=result["draws"][0] & 0x7fffffff,
                           guardSpeedMmPerSecond=expected["guardSpeedMmPerSecond"],
                           aimRevision=expected["aimRevision"], patrolGeometry=expected["patrolGeometry"],
                           paired=True, FreeSites=True, CanWatch=True, Solo=False, Staged=False,
                           rules=result["rules"], StartTick=0, EndTick=result["tick"],
                           InputCount=result["applied"], FinalFingerprint=result["replay"]).items():
        require(type(replay.get(key)) is type(value) and replay[key] == value,
                f"Menu recording {key}: expected {value}, saw {replay.get(key)}")
    return dict(**expected, verifiedRecordingSHA256=digest)


def exercise(out, expected, wait, *, menu=False, draws=None, project=None, installed=False):
    project = release.private(project or ROOT)
    if not menu:
        return run_player(out, expected, wait, menu, draws, project, installed)
    # Retain the workspace through both admissions. Release the player
    # before the scenario launcher reserves its own managed and native slots.
    with isolation.producer("stage-menu", project) as owner, workspace.lease(project, None, read_only=True) as seal:
        source = sha(project / workspace.SEAL)
        def verify_inputs():
            require(sha(workspace.input_path(project, workspace.SEAL)) == source, "Changed menu workspace seal")
            for key in MENU_INPUTS:
                path = workspace.input_path(project, key)
                require(path.is_file() and sha(path) == seal["files"].get(key) and
                        bool(path.stat().st_mode & 0o111) == (key in seal["executables"]),
                        f"Changed sealed menu input: {key}")
        verify_inputs()
        fresh_survey(project)  # Refuse an obsolete roll or profile before player admission.
        report = run_player(out, expected, wait, menu, draws, project, installed)
        verify_inputs()
        report["freshSurvey"] = verify_menu_recording(project, out/"menu/menu.rcm", report)
        verify_inputs()
        report["freshSurvey"]["sourceSealSHA256"] = source
        owner["result"] = 0
        return report


def run_player(out, expected, wait, menu, draws, project, installed):
    app = (Path.home() / "Library/Application Support/The Crossing/Current" if installed else
           project / "Crossing/Builds/Stage") / release.APP
    data = app / "Contents"
    tools = toolchain.resolve("sign")["paths"]
    def verify():
        actual = release.package_receipt(*release.inspect(app, tools, bindings=bindings))
        release.match(actual, expected, "Signed Stage")
    with isolation.slot("player", wait=wait, project=project), \
            tempfile.TemporaryDirectory(prefix="crossing-stage-", dir="/private/tmp") as tmp:
        root = release.private(Path(tmp))
        bindings = player_native.Bindings(project / "Crossing")
        verify()
        controls(data, root, bindings)
        # Refuse pre-smoke builds before running their unrelated batch entry point.
        metadata = data / "Resources/Data/il2cpp_data/Metadata/global-metadata.dat"
        entry = b"\0StageMenu\0" if menu else b"\0StageMatch\0"
        require(entry in metadata.read_bytes(), "Rebuild Stage with the requested smoke entry point")
        home = root / "home"
        home.mkdir(mode=0o700)
        env = dict(PATH=os.defpath, HOME=str(home), CFFIXED_USER_HOME=str(home), DOTNET_CLI_HOME=str(home),
                   TMPDIR=tmp+"/", CROSSING_WATCH_DEFAULTS="1")
        log = out / "unity.log"
        # The unforced batch control can run single-threaded. Bind this
        # exercise to the same explicit mode as the offscreen Watch runs.
        command = [data / release.PLAYER, "-batchmode", "-force-metal", *MODES["native"][0],
                   "-noaudio", "-crossing-stage-smoke",
                   "-logFile", log, "-job-worker-count", os.environ["MERIDIAN_JOB_WORKERS"]]
        if menu:
            command.append("-crossing-stage-menu")
            if draws is not None:
                env["CROSSING_STAGE_DRAWS"] = ",".join(map(str, draws))
        try:
            with (out / "process.log").open("xb") as output:
                isolation.command(command, cwd=root, env=env, timeout=180, stdout=output, stderr=subprocess.STDOUT, check=True)
        finally:
            if menu and (home / "Stage").is_dir():
                shutil.copytree(home / "Stage", out / "menu", symlinks=True)
        if menu:
            verify()
            result = menu_result(log.read_text(errors="replace"), draws, project=project)
            return dict(version=1, signed=expected, result=result, installed=installed,
                        evidence=menu_files(out/"menu", result), logSHA256=sha(log), harnessSHA256=sha(Path(__file__)))
        result = results(log.read_text(errors="replace"))
        saves = list((home / "Stage/RidgeMatches").glob("*.crossing-match"))
        require(len(saves) == 1 and saves[0].is_file() and not saves[0].is_symlink(), "Missing isolated save")
        verify()
        return dict(version=1, signed=expected, result=result, saveSHA256=sha(saves[0]),
                    logSHA256=sha(log), harnessSHA256=sha(Path(__file__)))


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--build-log", type=Path, required=True)
    parser.add_argument("--out", type=Path, required=True)
    parser.add_argument("--wait", type=int, default=600)
    parser.add_argument("--menu", action="store_true", help="Exercise the ordinary Watch AI vs AI lobby action")
    parser.add_argument("--draws", nargs=2, type=int, help="Repeat a prior menu roll and starting draw")
    parser.add_argument("--installed", action="store_true", help="Check the receipt-matched installed player offscreen")
    parser.add_argument("--project", type=Path, help="Verified private workspace containing the signed build")
    args = parser.parse_args()
    require(args.menu or not (args.draws or args.installed), "Draws and installed checks require --menu")
    require(all(-(2**31) <= n < 2**31 for n in args.draws or []), "Invalid random draw")
    require(args.wait >= 0 and args.out.is_absolute() and ROOT not in args.out.parents,
            "Use nonnegative wait and a fresh absolute private output outside the checkout")
    expected = built(args.build_log)
    release.private(args.out.parent)
    args.out.mkdir(mode=0o700)
    report = exercise(release.private(args.out), expected, args.wait, menu=args.menu, draws=args.draws,
                      project=args.project, installed=args.installed)
    with (args.out / "receipt.json").open("x") as out:
        json.dump(report, out, sort_keys=True, indent=2)
    print("PASS ordinary signed Stage", args.out / "receipt.json")


if __name__ == "__main__":
    os.umask(0o077)
    try:
        main()
    except (OSError, ValueError, KeyError, subprocess.SubprocessError) as error:
        sys.exit(f"Stage smoke: {error}")
