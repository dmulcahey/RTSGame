"""Exercise one receipt-bound, ordinary signed Stage under a fresh offscreen profile."""
import argparse
from contextlib import nullcontext
import csv
import hashlib
import json
import math
import os
from pathlib import Path
import re
import shutil
import stat
import subprocess
import sys
import tempfile

import feature_evidence
from measure import summary
import player_native
import stage_guard
import toolchain
import workspace
from unity_log import check_shutdown
from watch_defaults import settings_map
from watch_graphics import MODES
from watch_stops import sha as pixel_digest, survey_code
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
MENU_TICKS = 541
# Independent expectation for StageMatch's fixed lifecycle exercise.
LIFECYCLE_SEED = 905595137
LIFECYCLE_SAVE = "lifecycle.crossing-match"
STAGE_CAPTURE_SIZE = (1920, 1080)
WATCH_SETTINGS = "compiled-settings.json"
WATCH_REPLAY = "recording-check.json"
SUPPLY_TICKS = 12600  # Functional journey only. Seven minutes plus setup and safe retirement.
SUPPLY_RATE = 30
SUPPLY_ACTIVE_SECONDS = SUPPLY_TICKS // SUPPLY_RATE + 90
SUPPLY_HISTORY_SECONDS = 240  # Only used after the completed route, save and lobby return.
SUPPLY_SIZE = "1920x1080"
SUPPLY_PHASES = ("dock", "load", "credit", "study", "recovery")
SUPPLY_INPUTS = ("Crossing/Assets/Client/RidgeOpening.cs",
                 "Crossing/Assets/Client/StageSupply.cs", "Crossing/Assets/Core/RidgeAdvance.cs", "Crossing/Assets/Core/RidgeRules.cs",
                 "Crossing/Assets/Core/RidgeCoastEconomy.cs", "Crossing/Assets/Core/RidgeCampus.cs",
                 "Crossing/Assets/Core/RidgeFleet.cs", "Crossing/Assets/Core/MatchPlayback.cs",
                 "Crossing/Assets/Core/MatchRecording.cs", "Crossing/Assets/Core/MatchFile.cs",
                 "Crossing/Assets/Core/MatchStream.cs")
REALTIME_SIZES = {"3472x2266": (3472, 2266), "4128x2586": (4128, 2586)}
REALTIME_FRAMES = 600  # Same short functional envelope as StageRealtime.
REALTIME_COLUMNS = ("frame unity phase pov tick applied sent decided submission time x y z qx qy qz qw "
                    "fov range scale width height actors fog complete hud pollMicros").split()
SURVEY_INPUTS = (BOARD, LAYOUT, FRONTIER, COAST, DUEL, MOUNT, SCALE_DATA, LOCAL, *DEFAULTS.values(),
                 "Crossing/Assets/Core/RidgeConfig.cs", "Crossing/Tests/ScenarioFiles.cs",
                 "Crossing/Tests/ScenarioCommand.cs", "Crossing/Tests/ScenarioLocalSettings.cs",
                 "Crossing/Tests/CheckSources.props", "Crossing/Tests/Checks.csproj",
                 SCENARIO, "Crossing/Tools/scenario.py", "Crossing/Tools/python.sh")
MENU_INPUTS = (*SURVEY_INPUTS, STAGE,
               "Crossing/Assets/Client/RidgeWeather.cs", "Crossing/Assets/Valley/RidgePlantShadow.cs",
               "Crossing/Assets/Core/RidgeShelf.cs",
               "Crossing/Assets/Core/RidgeBridgeAnchors.cs", "Crossing/Assets/Core/RidgeCauseways.cs",
               "Crossing/Assets/Core/RidgeTidalTravel.cs", "Crossing/Assets/Core/RidgeCrossings.cs",
               "Crossing/Assets/Core/RidgeRiver.cs", "Crossing/Assets/Core/RidgeRelief.cs",
               "Crossing/Assets/Core/RidgeWoodland.cs", "Crossing/Assets/Core/RidgeDeployment.cs",
               "Crossing/Assets/Valley/RidgePlantBatches.cs", "Crossing/Assets/Valley/ValleyScene.cs",
               "Crossing/Assets/Valley/RidgePlantSubmission.cs", "Crossing/Assets/Client/RidgeMetalTable.cs",
               "Crossing/Assets/Valley/RidgePlanting.cs", "Crossing/Assets/Core/RidgeWatch.cs",
               "Crossing/Assets/Client/RidgeField.cs", "Crossing/Assets/Client/RidgeOutput.cs",
               "Crossing/Assets/Client/RidgeShroud.cs", "Crossing/Assets/Client/RiverMirror.cs",
               "Crossing/Assets/Client/RidgeCamera.cs", "Crossing/Assets/Client/RidgeInputAcquisition.cs",
               "Crossing/Assets/Client/FieldHud.cs", "Crossing/Assets/Client/RidgeMotion.cs",
               "Crossing/Assets/Client/ViewRig.cs", "Crossing/Assets/Client/RidgeUpscaling.cs",
               "Crossing/Assets/Client/DuelDesk.cs", "Crossing/Assets/Client/RidgeDesk.cs",
               "Crossing/Assets/Client/RidgeIssue.cs", "Crossing/Assets/Client/RidgeSelection.cs",
               "Crossing/Assets/Client/RidgeOrders.cs", "Crossing/Assets/Client/RidgeLibrary.cs",
               "Crossing/Assets/Client/RidgeAdmin.cs", "Crossing/Assets/Client/RidgeReceipts.cs",
               "Crossing/Assets/Core/RidgeParticipants.cs", "Crossing/Assets/Core/RidgeTraining.cs",
               "Crossing/Assets/Link/DuelLink.cs", "Crossing/Assets/Link/DuelOrders.cs", "Crossing/Server/HostLibrary.cs",
               "Crossing/Assets/Link/DuelSession.cs", "Crossing/Server/DuelHost.cs", "Crossing/Server/HostRecordings.cs",
               "Crossing/Assets/Client/RidgeBoardMenu.cs", "Crossing/Assets/Client/RidgeSpectator.cs",
               "Crossing/Tools/watch_stops.py",
               "Crossing/Tools/stage_smoke.py", "Crossing/Tools/watch.py", "Crossing/Tools/measure.py",
               "benchmark/isolation.py")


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


def check_errors(text):
    check_shutdown(text)
    # An IL2CPP stack can be absent. The refusal itself is a failed frame,
    # even with a clean quit and an image from another submission.
    for kind in ("Plant pass refused", "Plant routing refused", "Plant viewer refused",
                 "Plant viewer awaiting GPU retirement.", "Plant retirement blocked.",
                 "Plant cleanup retained a failed disposer.", "Plant storage retained after disposal failed.",
                 "Plant viewer storage is quarantined.", "Missing or quarantined plant reservation.",
                 "Plant GPU proof failed.", "Plant GPU queue stopped advancing.", "Unconfirmed GPU page probe.",
                 "GPU completion failed twice.", "No final GPU completion proof.", "unretired plants.",
                 "Reflection completion unavailable.", "Cube quarantined.", "Partial cube lost its quarantine.",
                 "Combined public reflection envelope exceeded"):
        require(kind not in text, f"Unity reported {kind}")
    error = re.search(r"\b\w*Exception:|Assertion failed|Failed to initialize graphics|Shader error|"
                      r"Failed to load plugin|Plugin loading is only allowed on main thread|"
                      r"^(?:\[?(?:fatal|error|assert)\]?[: ]|Stage smoke failed at |Render Graph Execution error)",
                      text, re.M | re.I)
    if error:
        raise ValueError(f"Unity reported an error: {error[0]}")


def graphics(text):
    check_errors(text)
    # The lobby bakes fall tracks before the public scene finishes loading.
    # A clean shutdown alone can hide a refused unload and stranded proxies.
    require(text.splitlines().count("Fall physics scene released.") == 1 and
            not any(s in text for s in ("Unloading the last loaded scene", "Fall physics scene unload refused.",
                                         "Fall physics scene still loaded.")), "Fall physics scene was not retired")
    _, device, mode = MODES["native"]
    created = re.findall(r"^GfxDevice: creating device client; kGfxThreadingMode(\w+)\s*$", text, re.M)
    require(created == [device], "Unexpected graphics initialization")
    return mode


def results(text):
    mode = graphics(text)
    markers = [s for s in text.splitlines() if s.startswith("Stage smoke ")]
    require(len(markers) == 1, "Missing or duplicate Stage completion")
    require(not any(line.startswith(("Stage menu draws=", "Stage solo draw=", "Stage host draw="))
                    for line in text.splitlines()), "Mixed Stage routes")
    match = re.fullmatch(rf"Stage smoke IL2CPP Metal {mode} seed=(\d+) board=([A-F0-9]{{8}}) stamp=([A-F0-9]{{16}}) invalid=refused "
                         r"tick=([1-9]\d*) guard=([1-9]\d*) woodland=(\d+) health=([1-9]\d*)->(\d+) "
                         r"inputs=([1-9]\d*) replay=([A-F0-9]{64}) retired=2 "
                         r"save=confirmed refusal=reported reads=revoked closed=combined", markers[0])
    require(match and "Input System module state changed to: Shutdown." in text.split(markers[0], 1)[1],
            "Incomplete Stage run or shutdown")
    seed, board, stamp, tick, guard, woodland, before, after, inputs, digest = match.groups()
    require(seed == str(LIFECYCLE_SEED), "Wrong Stage lifecycle seed")
    require(int(before) > int(after), "Guard did not damage woodland")
    require(survey_code(stamp) == board, "Stage survey stamp disagrees with label")
    return dict(seed=int(seed), board=board, surveyStamp=stamp, tick=int(tick), inputs=int(inputs),
                guard=int(guard), woodland=int(woodland), woodlandDamage=int(before)-int(after),
                save="confirmed", refusal="reported", reads="revoked", closed="combined",
                replay=digest, requestedGraphics="native", graphics=mode,
                display=feature_evidence.display(text, scope="offscreen"))


def survey_bounds(limits, compact=False):
    # Raw limits come from the compiled wire and coastal chart. Do not ask
    # the player's SurveyDimensions helper for the expected result.
    keys = ("Version LandFields Extension Fields MinX MaxX OriginX LowestY MaxY BasinEnd "
            "StationStep MaxStation CompactInset CatchmentBelts WidestLand ShelfReach "
            "FlankReach Offing Reach ReturnWidth StandOff SoundingMargin").split()
    require(isinstance(limits, dict) and set(limits) == set(keys) and
            all(type(v) is int and -(2**31) <= v < 2**31 for v in limits.values()) and
            min(limits["Version"], limits["LandFields"], limits["StandOff"], limits["SoundingMargin"]) > 0,
            "Invalid compiled survey limits")
    value = limits.__getitem__

    # The only fields following the land draw are capacity and resources.
    # A labelled fallback can otherwise retain a separate crossing control.
    require(value("Extension") == value("LandFields") + 1 and value("Fields") == value("Extension") + 1,
            "Unexpected public survey fields")
    left, right, top, bottom = map(value, ("MinX", "MaxX", "LowestY", "MaxY"))
    width, height = right - left, bottom - top
    require(left + right == 2 * value("OriginX") and min(width, height) > 1000 and
            width % 1000 == height % 1000 == 0 and value("BasinEnd") > value("MaxStation") >= 0 and
            value("StationStep") > 0, "Invalid standard survey bounds")
    if compact:
        inset = value("CompactInset") * value("CatchmentBelts")
        require(min(value("CompactInset"), value("CatchmentBelts")) > 0 and
                inset < value("WidestLand") and inset % 500 == 0 and 2 * inset < width - 1000, "Invalid Compact inset")
        width -= inset * 2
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


def compiled_settings(project):
    # The existing scenario launcher validates the Checks assembly and its
    # inputs. Acquire once before reserving a player, never inside that slot.
    launcher = workspace.input_path(project, SCENARIO)
    env = os.environ.copy()
    env.pop("CROSSING_MENU_REPLAY_SHA256", None)
    return subprocess.check_output([launcher, "local-settings"], cwd=project, env=env)


def survey_owner(project):
    info = project.stat()
    return project, info.st_dev, info.st_ino, tuple(sha(workspace.input_path(project, k)) for k in SURVEY_INPUTS)


def survey_contract(project):
    # Owned by one launch or comparison. Keep raw immutable bytes local to
    # that call and recheck the workspace on each consumption.
    return survey_owner(project), compiled_settings(project)


def fresh_survey(project, *, compact=False, contract=None):
    """Validate the selected workspace's compiled declarations independently of player observations."""
    owner, raw = survey_contract(project) if contract is None else contract
    require(survey_owner(project) == owner, "Changed compiled survey inputs or workspace")
    data = json.loads(raw, object_pairs_hook=unique)
    require(isinstance(data, dict) and data.get("batch") is False and data.get("ordinaryDefaults") is False
            and isinstance(data.get("stage"), dict) and isinstance(data.get("fields"), list),
            "Expected unmodified non-batch settings from Checks")
    stage = data["stage"]
    bounds = survey_bounds(stage.get("limits"), compact)
    speed, aim, geometry = (stage.get(k) for k in ("guardSpeedMmPerSecond", "aimRevision", "patrolGeometry"))
    rules = stage.get("standardRules")
    require(all(type(v) is int and 0 < v < 2**31 for v in (speed, aim)) and
            isinstance(geometry, str) and re.fullmatch(r"[a-f0-9]{64}", geometry)
            and geometry == stage.get("groundedGeometry") and
            isinstance(rules, str) and re.fullmatch(r"[A-F0-9]{8}", rules), "Invalid compiled Stage profile")
    fields = data["fields"]
    require(fields and all(isinstance(f, dict) and isinstance(f.get("key"), str) and f["key"].isidentifier()
                           and type(f.get("initial")) is int and type(f.get("value")) is int
                           and f["value"] == f["initial"] and f.get("locked") is False for f in fields),
            "Invalid or overridden local defaults")
    defaults = unique((f["key"], f["initial"]) for f in fields)
    require({"quality", "dynamicResolution", "workload", "qualityFloor"} <= defaults.keys() and
            data.get("effective") == "".join(f"{k}={v}\n" for k,v in defaults.items()),
            "Inconsistent effective local settings")
    return dict(version=stage["limits"]["Version"], guardSpeedMmPerSecond=speed, aimRevision=aim,
                patrolGeometry=geometry, standardRules=rules, localDefaults=defaults, **bounds)


def route_size(size):
    return (1920, 1080) if size == SUPPLY_SIZE else REALTIME_SIZES[size]


def supply_result(one, moved, tick, applied, live):
    retired, active = map(int, one(r"Stage supply retired tick=(\d+) activeMs=(\d+)"))
    closed, archive = map(int, one(r"Stage supply history tick=(\d+) archiveMs=(\d+)"))
    require(retired == closed == tick and 0 < active <= SUPPLY_ACTIVE_SECONDS * 1000 and
            0 < archive <= SUPPLY_HISTORY_SECONDS * 1000, "Missing or late supply retirement or history check")
    ship, node, load, credit, before, after = map(int, one(
        r"Stage voyage ship=([1-9]\d*) node=(\d+) loaded=(\d+) credit=(\d+) before=(\d+) after=(\d+)"))
    fields = ("scout dock built node carrier loaded traffic receiver delivered before after rareBefore rareAfter "
              "paid applied project cost rareCost used interrupted district produced known recovered").split()
    values = one("Stage supply route " + " ".join(key + r"=(\d+)" for key in fields))
    journey = dict(zip(fields, map(int, values)))
    frames, first, last, complete = map(int, one(
        r"Stage supply proof frames=(\d+) first=(\d+) last=(\d+) complete=(\d+) feedback=True replay=True"))
    stills = dict(zip(SUPPLY_PHASES, map(int, one(
        "Stage supply stills " + " ".join(key + r"=(\d+)" for key in SUPPLY_PHASES)))))
    require(frames == complete and frames >= len(stills) and
            list(stills.values()) == sorted(set(stills.values())) and
            live["frames"] - frames - 1 == live["projection"]["frame"] < stills["dock"] and
            stills["recovery"] < live["frames"] and
            moved <= first <= journey["scout"] <= journey["built"] < journey["loaded"] <
            journey["delivered"] <= journey["paid"] < journey["used"] <= journey["interrupted"] <
            journey["produced"] <= journey["known"] < journey["recovered"] <= last <= tick <= SUPPLY_TICKS,
            "Incomplete or out-of-order supply journey")
    actors = (ship, journey["carrier"], journey["dock"], journey["receiver"], journey["district"])
    require(min(actors) > 0 and len(set(actors)) == len(actors) and journey["traffic"] > 0,
            "Missing ship, traffic, cargo receiver or independent district")
    # These are separate routes. Either can credit first, including the same
    # authority tick, but both credits must precede the accepted purchase.
    require(node != journey["node"] and journey["built"] < load < credit <= journey["paid"] and before < after,
            "Missing, late or inconsistent ship credit")
    voyage = dict(ship=ship, node=node, loaded=load, credit=credit, before=before, after=after)
    require(journey["rareBefore"] < journey["rareCost"] <= journey["rareAfter"] and
            0 < journey["applied"] <= applied and journey["project"] == 2 and journey["cost"] > 0,
            "Missing inland rare credit or paid doctrine")
    return dict(**journey, voyage=voyage, activeMs=active, archiveMs=archive, first=first, last=last, frames=frames, complete=complete,
                feedback=True, replay=True, stills=stills, scope="offscreen functional")


def menu_result(text, draws=None, *, project=None, contract=None, solo=False, host=False, realtime=None, supply=False, compact=False,
                diagnostic_repeat=False):
    require(not host or (not solo and draws is None), "Host needs a fresh roll")
    check_routes(realtime, not (solo or host), solo, host, draws, False, supply, compact, diagnostic_repeat)
    if supply:
        realtime = SUPPLY_SIZE
    mode = graphics(text)
    def one(pattern):
        prefix = pattern.partition("=")[0] + "="
        rows = [line for line in lines if line.startswith(prefix)]
        match = len(rows) == 1 and re.fullmatch(pattern, rows[0])
        require(match, "Missing, malformed or duplicate menu evidence: " + prefix)
        return match.groups()
    lines = [line for line in text.splitlines() if line.startswith("Stage ")]
    route_prefix = "Stage host draw=" if host else "Stage solo draw=" if solo else "Stage menu draws="
    require(not any(line.startswith(("Stage smoke ", "Stage menu draws=", "Stage solo draw=", "Stage host draw="))
                    and not line.startswith(route_prefix) for line in lines), "Mixed Stage routes")
    extra = {}
    require(sum(line.startswith("Stage compact ") for line in lines) == int(compact) and
            sum(line.startswith("Stage Watch key ") for line in lines) == int(bool(realtime and not solo)),
            "Missing, unexpected or duplicate Watch choice or key")
    choices = [line for line in lines if line.startswith(("Stage supply selection ", "Stage supply faction "))]
    require(choices == (["Stage supply selection menu=Custodians",
                         "Stage supply faction report=Custodians tick=0"] if supply else []),
            "Missing, changed or unexpected menu selection or opening faction")
    require(sum(line.startswith(("Stage supply route ", "Stage supply proof ", "Stage supply stills ", "Stage voyage "))
                for line in lines) == 4 * supply,
            "Missing, unexpected or duplicate supply evidence")
    require(sum(line.startswith("Stage realtime ") for line in lines) == int(bool(realtime)),
            "Missing, unexpected or duplicate real-time Stage evidence")
    if realtime:
        route, size, workers, rate, dsp, count = one(
            r"Stage realtime route=(Watch|Solo) size=(\d+x\d+) workers=([1-9]\d*) audioRate=([1-9]\d*) "
            r"dsp=(\S+) frames=([1-9]\d*)")
        require(route == ("Solo" if solo else "Watch") and size == realtime and
                int(count) <= REALTIME_FRAMES + (4 * SUPPLY_TICKS if supply else 0) and
                math.isfinite(float(dsp)) and float(dsp) > 0 and
                "Input System module state changed to: Shutdown." in text.split("Stage realtime route=", 1)[1],
                "Wrong real-time route, size, frame envelope, audio clock or shutdown")
        frames, total, direct, mirror, saved, fitted = map(int, one(
            r"Stage routing frames=(\d+) indices=([1-9]\d*) main=([1-9]\d*) mirror=(\d+) saved=(\d+) fitted=(\d+) errors=0"))
        # A single colour draw can serve both cameras. Its indices are
        # charged once to the stream and separately to each camera.
        require(frames == int(count) and max(direct, mirror) <= total and
                all(n % 3 == 0 for n in (total, direct, mirror, saved)) and
                bool(saved) == bool(fitted) and saved >= 3 * fitted,
                "Inconsistent real-time plant routing")
        extra["realtime"] = dict(route=route, size=size, workers=int(workers), audioRateHz=int(rate),
                                 elapsedDspSeconds=float(dsp), frames=int(count), requestedGraphics="native",
                                 routing=dict(submittedIndices=total, mainIndices=direct, mirrorIndices=mirror,
                                              savedIndices=saved, fittedRows=fitted, pixels=None),
                                 audioOutput="unverified", presentation="offscreen", physicalLatency="unverified")
    expected = fresh_survey(project or ROOT, compact=compact, contract=contract)
    if solo or host:
        route = "host" if host else "solo"
        entropy, repeat, board, stamp, survey, width, height, rules = one(
            "Stage " + route + r" draw=(-?\d+) repeated=(True|False) board=([A-F0-9]{8}) stamp=([A-F0-9]{16}) v=(\d+) "
            r"width=(\d+) height=(\d+) seat=0 rules=([A-F0-9]{8})")
        require((repeat == "True") == (draws is not None) and
                (draws is None or list(draws) == [int(entropy)]) and -(2**31) <= int(entropy) < 2**31 and
                (int(survey), int(width), int(height)) == (expected["version"], expected["width"], expected["height"]),
                f"Unexpected {route} roll or dimensions")
    else:
        entropy, repeat, board, stamp, survey, width, height, relief, rules, sky, quality = one(
            r"Stage menu draws=(-?\d+,-?\d+) repeated=(True|False) board=([A-F0-9]{8}) stamp=([A-F0-9]{16}) v=(\d+) "
            r"width=(\d+) height=(\d+) relief=(True|False) pov=-1 rules=([A-F0-9]{8}) sky=(\w+) quality=(.+)")
        require((repeat == "True") == (draws is not None) and
                (draws is None or entropy == ",".join(map(str, draws))), "Wrong entropy source")
        if realtime:
            require(one(r"Stage roll entropy=(-?\d+,-?\d+) board=([A-F0-9]{8}) stamp=([A-F0-9]{16})") ==
                    (entropy, board, stamp) and all(-(2**31) <= int(n) < 2**31 for n in entropy.split(",")),
                    "Real-time Watch draw changed")
            if compact:
                require(one(r"Stage compact selected board=([A-F0-9]{8}) stamp=([A-F0-9]{16})") ==
                        (board, stamp), "Compact selection changed before Watch")
                extra["companion"] = "compact"
            if diagnostic_repeat:
                extra["companion"] = "diagnostic-repeat"
                # A clean traversal without queue pressure is not evidence
                # that the beyond-depth case was exercised.
                direct_busy, retiring, beyond, packets, charge = map(int, one(
                    r"Stage busy direct=(\d+) retiring=(\d+) beyondDepth=(\d+) packets=(\d+) quarterGrants=(\d+)"))
                events = direct_busy + retiring
                require(beyond <= events and packets <= events and charge >= packets and
                        bool(events) == bool(packets) == bool(charge) and (not beyond or packets > 1),
                        "Inconsistent Watch busy counters")
                extra["realtime"]["busy"] = dict(direct=direct_busy, retiring=retiring, beyondDepth=beyond,
                                                  packets=packets, quarterGrants=charge)
            choice, lit, elevation, bearing, shadow = one(
                r"Stage Watch key map=(Random|Compact|Repeat) frames=(\d+) elevationMd=(-?\d+) bearingMd=(-?\d+) "
                r"soft=True shadowOnlyFloor=(\d+) pixels=unknown")
            # The production sun is 26 degrees above the horizon at bearing
            # 34. A diagnostics-only low-angle override is a different test.
            require(choice == ("Repeat" if diagnostic_repeat else "Compact" if compact else "Random") and int(lit) == frames and
                    abs(int(elevation) - 26000) <= 1 and abs(int(bearing) - 34000) <= 1 and
                    max(0, total-direct-mirror) <= int(shadow) <= total-max(direct, mirror) and int(shadow) % 3 == 0,
                    "Wrong Watch choice, daylight direction, shadow accounting or coverage")
            extra["realtime"]["lighting"] = dict(map=choice, frames=int(lit), elevationMd=int(elevation),
                                                  bearingMd=int(bearing), soft=True, shadowOnlyIndexFloor=int(shadow),
                                                  pixels=None, gpuCompletion=None)
        require(survey == str(expected["version"]) and (int(width), int(height)) == (expected["width"], expected["height"])
                and relief == "True" and sky == "Day",
                f"Unexpected menu map or opening light: expected v{expected['version']} {expected['width']}x{expected['height']} "
                f"with relief and Day, saw v{survey} {width}x{height} relief={relief} sky={sky}")
    margin, top, bottom, full_width, full_height, fresh, fresh_stamp, reaches, drift, cliffs = one(
        r"Stage geometry marginMm=(\d+) topMm=(-?\d+) bottomMm=(-?\d+) "
        r"expectedWidth=(\d+) expectedHeight=(\d+) expectedBoard=([A-F0-9]{8}) expectedStamp=([A-F0-9]{16}) "
        r"directDraw=True rejectInvalid=True playable=True "
        r"sameSurvey=True sameLots=True sameRoots=True sameCrossing=True expanded=True rich=True freePlacement=True "
        r"mainReaches=([1-9]\d*) channelDriftMm=([1-9]\d*) cliffWalls=([1-9]\d*)")
    require((int(margin), int(top), int(bottom)) == (expected["marginMm"], expected["topMm"], expected["bottomMm"])
            and (full_width, full_height, fresh, fresh_stamp) == (width, height, board, stamp)
            and survey_code(stamp) == board and int(drift) < int(margin),
            "Menu geometry differs from the sealed bounds or independent roll")
    standard, speed, catalogue = one(
        r"Stage defaults ordinary=True defaults=True standardRules=([A-F0-9]{8}) guardSpeedMmPerSecond=(\d+) local=(\S+)")
    defaults = settings_map(catalogue)
    require(standard == rules == expected["standardRules"] and int(speed) == expected["guardSpeedMmPerSecond"] and defaults == expected["localDefaults"],
            "Wrong menu rules, speed or defaults")
    if host:
        guest_stamp, guest_rules, issued, paid, alloy, reserved, guest_tick, tick, applied, digest = one(
            r"Stage host guest=1 stamp=([A-F0-9]{16}) rules=([A-F0-9]{8}) "
            r"loopback=True private=True ready=True pause=refused issued=(\d+) paid=(\d+) alloy=([1-9]\d*) "
            r"reserved=([1-9]\d*) guestTick=(\d+) tick=(\d+) applied=(\d+) "
            r"replay=([A-F0-9]{64}) retired=1 lobby=True")
        require((guest_stamp, guest_rules) == (stamp, rules) and
                0 < int(issued) <= int(paid) < int(guest_tick) <= int(tick) and int(applied) == 5 and
                "Input System module state changed to: Shutdown." in text.split("Stage host guest=", 1)[1],
                "Missing paired agreement, orders, progress or shutdown")
        return dict(host=True, draws=[int(entropy)], repeated=False, board=board, surveyStamp=stamp,
                    survey=int(survey), width=int(width), height=int(height), rules=rules, localDefaults=defaults,
                    loopback=True, seats=[0, 1], private=True, ready=True, pause="refused",
                    issued=int(issued), paid=int(paid), alloy=int(alloy), reserved=int(reserved), guestTick=int(guest_tick),
                    tick=int(tick), applied=int(applied), replay=digest, lobby=True, graphics=mode,
                    display=feature_evidence.display(text, scope="offscreen"))
    if solo:
        worker, x, y, tx, ty, issued, accepted, moved, mx, my, tick, applied, digest = one(
            r"Stage solo worker=([1-9]\d*) at=(-?\d+),(-?\d+) target=(-?\d+),(-?\d+) "
            r"issued=(\d+) accepted=(\d+) moved=(\d+) to=(-?\d+),(-?\d+) "
            r"tick=(\d+) applied=(\d+) replay=([A-F0-9]{64}) blocked=True ai=True lobby=True")
        if realtime:
            pick, target_x, target_y = one(
                r"Stage Solo pick worker=([1-9]\d*) cardBlocked=(?:True|False) changed=(?:True|False) target=(-?\d+),(-?\d+)")
            require((pick, target_x, target_y) == (worker, tx, ty), "Solo ground pick changed before execution")
            actor, sx, sy, ex, ey, frame = map(int, one(
                r"Stage Solo projected worker=([1-9]\d*) start=(\d+),(\d+) moved=(\d+),(\d+) frame=(\d+)"))
            w, h = route_size(realtime)
            require(actor == int(worker) and (supply or frame == extra["realtime"]["frames"] - 1) and
                    max(sx, ex) < w and max(sy, ey) < h and (sx, sy) != (ex, ey),
                    "Missing submitted worker displacement")
            extra["realtime"]["projection"] = dict(start=[sx, sy], moved=[ex, ey], frame=frame)
        x, y, tx, ty, mx, my = map(int, (x, y, tx, ty, mx, my))
        require(0 < int(issued) <= int(accepted) < int(moved) <= int(tick) and int(applied) >= 4 and
                all(abs(a) <= int(margin) and int(top) <= b <= int(bottom) for a, b in ((x,y), (tx,ty), (mx,my))) and
                (mx-tx)**2+(my-ty)**2 < (x-tx)**2+(y-ty)**2 and
                "Input System module state changed to: Shutdown." in text.split("Stage solo worker=", 1)[1],
                "No confirmed Solo movement, retirement or shutdown")
        if supply:
            require(lines.index(choices[1]) < next(i for i, line in enumerate(lines) if line.startswith("Stage solo draw=")),
                    "Custodians must be confirmed before opening commands")
            extra["supply"] = supply_result(one, int(moved), int(tick), int(applied), extra["realtime"])
            extra["supply"]["faction"] = "Custodians"
        return dict(**extra, solo=True, draws=[int(entropy)], repeated=draws is not None, board=board, surveyStamp=stamp,
                    survey=int(survey), width=int(width), height=int(height), rules=rules, localDefaults=defaults,
                    worker=int(worker), at=[x,y], target=[tx,ty], issued=int(issued), accepted=int(accepted),
                    moved=int(moved), to=[mx,my], tick=int(tick), applied=int(applied), replay=digest,
                    hudBlocked=True, ai=True, lobby=True, graphics=mode, display=feature_evidence.display(text, scope="offscreen"))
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
    across, along, rise, dry, x, y = one(
        r"Stage landform acrossMm=(\d+) alongMm=(\d+) shoreRiseMm=(\d+) dry=(True|False) approach=(-?\d+),(-?\d+)")
    require(min(int(across), int(along), int(rise)) > 0 and dry == "True",
            "Missing playable relief or dry shore approach")
    # Recheck coverage against the submitted lens. Complete the movie
    # even on a missed landmark so the failed view remains reviewable.
    subjects = {}
    for subject, reference in (("woodland", 144), ("shore", 204)):
        frame, u, v, canopy, wet, land = map(int, one(
            rf"Stage {subject} frame=(\d+) at=(-?\d+),(-?\d+) crowns=(\d+) water=(\d+) dry=(\d+) pixels=unknown"))
        require((realtime or frame == reference) and int(top) <= v <= int(bottom) and
                0 <= canopy <= land <= 25 and land + wet <= 25 and
                (canopy > 0 if subject == "woodland" else wet > 0 and land > 0),
                f"Missing or obstructed {subject} in menu frame {frame}")
        subjects[subject] = dict(frame=frame, at=[u, v], crowns=canopy, water=wet, dry=land, pixels=None)
    require(subjects["woodland"]["at"] != subjects["shore"]["at"], "One site reported as both targets")
    floor, litter, ballast, loam, track, shader = one(
        r"Stage ground floor=(True|False) litter=(True|False) ballast=(True|False) "
        r"loam=(True|False) track=(True|False) shader=(.+)")
    require(shader == "Crossing/ValleySurface" and quality == "PC", "Unexpected ground shader or quality")
    # A visible woodlot can survive complete loss of the separate highland
    # pass. Local views may have no candidate. Require a main-lens crown on
    # at least one of the two existing full-survey views.
    if realtime:
        start, active, moved = map(int, one(r"Stage Watch activity start=(\d+) tick=(\d+) moved=([1-9]\d*)"))
        displayed, cursor = map(int, one(r"Stage Watch displayed tick=([1-9]\d*) applied=([1-9]\d*) pov=1"))
        polls, elapsed, clipped, gap = map(int, one(
            r"Stage Watch clock polls=(\d+) elapsedMicros=([1-9]\d*) clippedMicros=(\d+) maxGap=([1-9]\d*)"))
        require(start < active <= displayed, "No observed real-time Watch movement")
        require(polls == extra["realtime"]["frames"] and 0 < elapsed - clipped <= gap * polls,
                "Missing or inconsistent Watch poll clock")
        extra["realtime"].update(activityStartTick=start, activityTick=active, moved=moved,
                                 publishedTick=displayed, publishedApplied=cursor,
                                 pollElapsedMicros=elapsed, clippedMicros=clipped, maxGapMicros=gap)
    else:
        patrol, seat, gx, gy = one(r"Stage inspection patrol=([1-9]\d*) seat=([01]) at=(-?\d+),(-?\d+)")
        sampled, crowns, overviews = map(int, one(
            r"Stage highland sampled=(\d+) mainCrownViews=(\d+) overviewCrownViews=(\d+) pixels=unknown"))
        require(sampled == 7 and 0 < overviews <= 2 and 0 <= crowns - overviews <= sampled - 2,
                "Missing or inconsistent highland submissions")
        extra.update(inspection=dict(patrol=int(patrol), seat=int(seat), at=[int(gx), int(gy)]),
                     highland=dict(sampled=sampled, mainCrownViews=crowns, overviewCrownViews=overviews, pixels=None))
    frames, tick, applied, digest = one(
        r"Stage menu complete frames=(\d+) tick=(\d+) applied=(\d+) replay=([A-F0-9]{64}) lobby=True")
    complete = (int(frames) == extra["realtime"]["frames"] and int(tick) > 0 if realtime
                else int(frames) == int(tick) == MENU_TICKS)
    require("Input System module state changed to: Shutdown." in text.split("Stage menu complete", 1)[1]
            and complete and int(applied)>0, "Incomplete live menu sequence")
    require(floor == litter == ballast == loam == track == "True",
            f"Ordinary presentation fallback: floor={floor} litter={litter} ballast={ballast} loam={loam} track={track}")
    return dict(**extra, draws=list(map(int, entropy.split(","))), repeated=draws is not None, board=board, surveyStamp=stamp,
                survey=int(survey), width=int(width), height=int(height), rules=rules, sky=sky, quality=quality,
                shader=shader, localDefaults=defaults,
                terrain=dict(mainReaches=int(reaches), channelDriftMm=int(drift), cliffWalls=int(cliffs),
                             bankVertices=bank, bankIndices=bank_indices, bankTriangles=bank_triangles, bankWidthMm=bank_width,
                             channelVertices=channel, channelIndices=channel_indices, channelTriangles=channel_triangles,
                             channelEndMm=end, channelSpanMm=span),
                subjects=subjects, landform=dict(acrossMm=int(across), alongMm=int(along), shoreRiseMm=int(rise), approach=[int(x), int(y)]),
                lobby=True, frames=int(frames), tick=int(tick), applied=int(applied), replay=digest, graphics=mode,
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


def check_traversal(groups, subjects):
    # RidgeCamera.Place moves the eye when terrain changes pitch. Recover
    # the ground pivot from the recorded rotation, range and camera position.
    def pivot(p):
        x, y, z, w = (p[k] for k in ("qx","qy","qz","qw"))
        return (p["x"] + p["range"] * 2 * (x*z + w*y),
                p["z"] + p["range"] * (1 - 2 * (x*x + y*y)))

    woods = groups["woodland"][-1]
    start = pivot(woods)
    a, b = (subjects[k]["at"] for k in ("woodland","shore"))
    dx, dz = (b[0] - a[0]) / 1000, (a[1] - b[1]) / 1000
    extent = math.hypot(dx, dz)
    require(extent > 0 and 26 <= woods["range"] <= 70, "Invalid Watch traversal")
    # Unboosted Pan moves up to 1.6 ranges/s for at most 0.1 s.
    # StageTraverse settles within 0.5 m and checks its stop within 2 m.
    # Leave 2 cm for survey rounding, float projection and final easing.
    epsilon = .02
    limit = 1.6 * .1 * woods["range"] + epsilon
    previous, along = start, 0
    for phase, stop, sign in (("pan", "shore", 1), ("reverse", "return", -1)):
        middle = False
        for row in groups[phase] + groups[stop]:
            point = pivot(row)
            x, z = point[0] - start[0], point[1] - start[1]
            progress = (x*dx + z*dz) / extent
            drift = abs(x*dz - z*dx) / extent
            require(abs(row["range"] - woods["range"]) <= epsilon and
                    math.dist(previous, point) <= limit and drift <= epsilon and
                    -.5 <= progress <= extent + .5 and (progress - along) * sign >= -epsilon,
                    f"Discontinuous {phase} traversal at frame {row['frame']}")
            if row["phase"] == phase and epsilon < progress < extent - epsilon:
                middle = True
            previous, along = point, progress
        require(middle and abs(along - (extent if sign == 1 else 0)) < 2,
                f"Missing {phase} approach or {stop} stop")


def realtime_poses(path, result):
    """Verify the short submitted-view trace. Repeated ticks can have fresh input and camera work."""
    live = result["realtime"]
    solo = result.get("solo", False)
    size = route_size(live["size"])
    supply = result.get("supply")
    defaults = result["localDefaults"]
    adaptive = defaults["dynamicResolution"] and defaults["workload"] & 1
    floor = defaults["qualityFloor"] / 100 if adaptive else 1
    phases = ({"deploy": 1, "start": 2, "order": 1, "moved": 1} if solo else
              {"opening": 2, "woodland": 1, "pan": 2, "shore": 1, "reverse": 2, "return": 1,
               "zoom": 2, "west": 2, "east": 2})
    if supply:
        phases["supply"] = supply["frames"]
    require(path.is_file() and path.resolve() == path, "Missing or linked real-time trace")
    digest = sha(path)
    groups, poses = {}, []
    with path.open(encoding="utf-8-sig", newline="") as source:
        reader = csv.DictReader(source, strict=True)
        require(reader.fieldnames == REALTIME_COLUMNS, "Changed real-time trace columns")
        for index, record in enumerate(reader):
            require(index < live["frames"] and None not in record and all(record.values()),
                    f"Extra or incomplete real-time row {index}")
            phase = record.pop("phase")
            require(phase in phases and (phase not in groups or poses[-1]["phase"] == phase),
                    f"Unexpected real-time phase {phase} at frame {index}")
            values = {k: float(v) if k in ("time","x","y","z","qx","qy","qz","qw","fov","range","scale")
                      else int(v) for k, v in record.items()}
            require(all(math.isfinite(v) for v in values.values()), f"Nonfinite frame {index}")
            row = dict(phase=phase, **values)
            viewer = 0 if solo else {"west": 0, "east": 1}.get(phase, -1)
            require(row["frame"] == index and row["unity"] >= 0 and row["submission"] > 0 and
                    row["pov"] == viewer and row["actors"] > 0 and row["time"] > 0 and
                    (row["pollMicros"] == 0 if solo or not index else row["pollMicros"] > 0) and
                    row["fog"] == row["complete"] == row["hud"] == 1 and
                    0 <= row["tick"] <= result["tick"] and 0 <= row["decided"] <= row["sent"],
                    f"Missing or incomplete submitted view at frame {index}")
            if poses:
                last = poses[-1]
                require(row["unity"] == last["unity"] + 1 and row["submission"] == last["submission"] + 1 and
                        row["time"] > last["time"] and
                        all(row[key] >= last[key] for key in ("tick","applied","sent","decided")),
                        f"Skipped, stale or reversed real-time frame {index}")
            require(row["range"] > 0 and math.isclose(row["fov"], 39) and
                    math.isclose(sum(row[k] ** 2 for k in ("qx","qy","qz","qw")), 1, abs_tol=.001) and
                    floor - 1e-6 <= row["scale"] <= 1 and
                    all(0 < row[key] <= extent and abs(row[key] - extent * row["scale"]) <=
                        (0 if row["scale"] == 1 else 1) for key, extent in zip(("width","height"), size)),
                    f"Invalid real-time lens or internal scene dimensions at frame {index}")
            if solo:
                require(row["applied"] == -1 and
                        (row["tick"] == 0 and row["sent"] <= 1 if phase == "deploy" else
                         row["tick"] > 0 and row["decided"] >= 2 if phase == "supply" else
                         row["tick"] > 0 and row["sent"] == (1 if phase == "start" else 2)),
                        f"Unexpected Solo command at frame {index}")
            else:
                require(0 <= row["applied"] <= result["applied"] and row["sent"] == row["decided"] == 0,
                        f"Unexpected Watch command at frame {index}")
            poses.append(row)
            groups.setdefault(phase, []).append(row)
    require(sha(path) == digest and len(poses) == live["frames"] and list(groups) == list(phases) and
            all(len(groups[k]) >= count for k, count in phases.items()), "Missing or reordered real-time views")
    first, last = poses[0], poses[-1]
    require(first["tick"] < last["tick"], "No published tick progress")
    if solo:
        moved = groups["moved"][0]
        require(first["sent"] == 0 and groups["start"][-1]["tick"] == result["issued"] and
                len(groups["moved"]) == 1 and moved["tick"] == result["moved"] and moved["decided"] == 2 and
                moved["frame"] == live["projection"]["frame"],
                "Missing submitted Solo pick, receipt or worker movement")
        stills = {"solo-start": groups["start"][0]["frame"], "solo-moved": moved["frame"]}
        if supply:
            require(len(groups["supply"]) == supply["frames"] and groups["supply"][0]["tick"] == supply["first"] and
                    last["tick"] == supply["last"] and last["decided"] > 2, "Supply frame or decision gap")
            for phase, event in zip(SUPPLY_PHASES, ("built", "loaded", "delivered", "paid", "recovered")):
                frame = supply["stills"][phase]
                require(poses[frame]["phase"] == "supply" and poses[frame]["tick"] >= supply[event],
                        f"Missing supply {phase} submission")
                stills[f"solo-{phase}"] = frame
    else:
        require((last["tick"],last["applied"]) == (live["publishedTick"],live["publishedApplied"]),
                "Watch trace disagrees with the replay-checked publication")
        gaps = [row["pollMicros"] for row in poses[1:]]
        require(sum(gaps) == live["pollElapsedMicros"] and
                sum(max(0, delay-live["maxGapMicros"]) for delay in gaps) == live["clippedMicros"],
                "Watch trace disagrees with the poll or clipped clock")
        stills = {key: group[-1]["frame"] for key, group in groups.items() if key not in ("pan", "reverse")}
        require(all(result["subjects"][key]["frame"] == stills[key] for key in ("woodland","shore")),
                "Woodland or shore witness on a different frame")
        woods, shore, back, zoom = (groups[k][-1] for k in ("woodland","shore","return","zoom"))
        require(live["activityStartTick"] <= first["tick"] and live["activityTick"] == zoom["tick"] and
                live["moved"] <= zoom["actors"], "Wrong Watch movement interval or population")
        check_traversal(groups, result["subjects"])
        require(zoom["range"] < .70 * back["range"], "Missing woodland zoom")
    intervals = [(b["time"] - a["time"]) * 1000 for a, b in zip(poses, poses[1:])]
    return dict(stills=stills, internalSizes=[list(s) for s in dict.fromkeys((p["width"], p["height"]) for p in poses)],
                firstTick=first["tick"], lastTick=last["tick"], recordingTailTicks=result["tick"]-last["tick"],
                lastApplied=None if solo else last["applied"], firstSubmission=first["submission"],
                lastSubmission=last["submission"], elapsedSeconds=last["time"] - first["time"],
                submissionIntervalMs=summary(intervals), endpoint="offscreen camera CPU submission, includes capture",
                repeatedTicks=sum(a["tick"] == b["tick"] for a, b in zip(poses, poses[1:])))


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
    require(folder.is_dir() and folder.resolve() == folder, "Missing or linked menu evidence directory")
    settings = menu_settings(workspace.input_path(folder, "settings.txt"), result)
    expected_size = STAGE_CAPTURE_SIZE
    if "realtime" in result:
        live = result["realtime"]
        expected_size = route_size(live["size"])
        live["observed"] = realtime_poses(workspace.input_path(folder, "realtime.csv"), result)
        names = [f"{key}.png" for key in live["observed"]["stills"]]
        require(set(names) == {p.name for p in folder.glob("*.png")}, "Wrong set of real-time captures")
        files = ("realtime.csv", "solo.rcm" if result.get("solo") else "menu.rcm")
    elif result.get("host"):
        names, files = ("host-start.png",), ("host.rcm",)
    elif result.get("solo"):
        names, files = ("solo-start.png", "solo-moved.png"), ("solo.rcm",)
    else:
        with workspace.input_path(folder, "frames.csv").open() as rows:
            poses = list(csv.DictReader(rows))
        menu_poses(poses, result)
        names = [f"menu-{i:03}.png" for i in range(0, len(poses), 2)]
        require(set(names) == {p.name for p in folder.glob("*.png")}, "Wrong set of menu captures")
        files = ("frames.csv", "menu.rcm")
    # Only distinct required stops are compared. Holding a view and returning
    # to the overview may legitimately reproduce a frame.
    key_stills = ({f"menu-{i:03}.png" for i in (84, 144, 204, 264, 330, 390, 462)}
                  if "realtime" not in result and not result.get("host") and not result.get("solo") else set())
    images, pixels = {}, {}
    for name in names:
        path = workspace.input_path(folder, name)
        require(path.is_file(), f"Missing frame {name}")
        with Image.open(path) as image:
            require(image.format == "PNG" and image.size == expected_size and image.mode == "RGB" and
                    any(b>a for a, b in image.getextrema()), f"Invalid frame {path.name}")
            # Different PNG encodings of the same RGB pixels still count as one view.
            if "realtime" in result or name in key_stills or result.get("solo"):
                pixels[name] = pixel_digest(image.tobytes())
        images[path.name] = sha(path)
    require(result.get("host") or len(set(pixels.values())) > 1, "Static menu sequence")
    require(len({pixels[name] for name in key_stills}) == len(key_stills), "Repeated required menu view")
    if "realtime" in result and not result.get("solo"):
        require(len({pixels[name+".png"] for name in ("woodland", "shore", "zoom")}) == 3,
                "Repeated woodland, shore or zoom capture")
    inputs = {}
    for name in files:
        path = workspace.input_path(folder, name)
        require(path.is_file() and path.stat().st_size > 0, f"Missing or empty evidence {name}")
        inputs[name] = sha(path)
    return {**images, "settings.txt": settings, **inputs}


def check_supply_replay(result, digest, replay, positions):
    """Verify the two transactions and the original HUD order, independently of the Stage log."""
    route = result["supply"]
    require(replay["SeatCount"] == 2 and replay["west"] == "Custodians" and replay["rate"] == SUPPLY_RATE,
            "Wrong supply faction, roster or tick rate")

    def position(key, tick, cursor):
        point = positions[key]
        at, obs = point["cursor"], point["observations"]
        require(point["original"] == replay and at["sourceSha256"] == digest and at["pov"] == -1 and
                at["rules"] == result["rules"] and obs["BoardCode"] == result["board"] and
                obs["SurveyStamp"] == result["surveyStamp"] and point["Tick"] == at["tick"] == obs["Tick"] == tick and
                at["first"] <= at["applied"] <= at["last"] and point["Applied"] == at["applied"] ==
                (at[cursor] if isinstance(cursor, str) else cursor) and at["inputs"] == at["applied"] - at["first"],
                f"Wrong {key} recording or input cursor")
        seats = obs["seats"]
        require([row["seat"] for row in seats] == [0, 1], f"Missing {key} balances")
        return obs["inputs"], seats[0]

    orders, _ = position("march", result["accepted"], "last")
    selected = [row for row in orders if row["Seat"] == 0 and row["action"] == "March" and
                row["Tick"] == result["accepted"] and row["Unit"] == result["worker"] and
                [row["X"], row["Y"]] == result["target"]]
    require(len(selected) == 1 and selected[0]["origin"] == "Player" and selected[0]["Accepted"] is True,
            "No unique confirmed first worker order")
    # Stock is credited on the step. Compare the immediately preceding state
    # with the new tick before even its first player or controller command.
    def balance(tick, prior, received, claim):
        _, before = position(prior, tick - 1, "last")
        _, after = position(received, tick, "first")
        require(positions[prior]["Applied"] == positions[received]["Applied"] and
                (before["Stock"], after["Stock"]) == (claim["before"], claim["after"]),
                f"Recorded stock does not support {received}")
        return before["Rare"], after["Rare"]
    require(balance(route["delivered"], "before", "credit", route) ==
            (route["rareBefore"], route["rareAfter"]), "Recorded stock does not support inland rare delivery")
    voyage = route["voyage"]
    balance(voyage["credit"], "embarked", "landed", voyage)
    # Applied is an absolute command cursor, not an offset within the tick.
    _, quote = position("quote", route["paid"], route["applied"] - 1)
    orders, paid = position("paid", route["paid"], route["applied"])
    require(orders and orders[-1]["Tick"] == route["paid"] and orders[-1]["Seat"] == 0 and
            orders[-1]["origin"] == "Player" and orders[-1]["Accepted"] is True and
            orders[-1]["action"] == "Research" and orders[-1]["Unit"] > 0 and
            orders[-1]["X"] == route["project"] == 2 and orders[-1]["Y"] == 0 and
            quote["ResearchTicks"] == 0 < paid["ResearchTicks"] and
            (quote["Stock"] - paid["Stock"], quote["Rare"] - paid["Rare"]) == (route["cost"], route["rareCost"]),
            "Recorded order and debit do not support the paid Custodian doctrine")
    return dict(lab=orders[-1]["Unit"], studyTicks=paid["ResearchTicks"], stock=paid["Stock"], rare=paid["Rare"])


def supply_replay(project, path, result, digest, env):
    import scenario
    route = result["supply"]
    rows = [dict(key="verify", args=["verify", str(path)])]
    lookup = {}
    for key, tick, options in (("march", result["accepted"], ()), ("before", route["delivered"] - 1, ()),
                               ("credit", route["delivered"], ("--inputs", "0")),
                               ("embarked", route["voyage"]["credit"] - 1, ()),
                               ("landed", route["voyage"]["credit"], ("--inputs", "0")),
                               ("quote", route["paid"], ("--applied", str(route["applied"] - 1))),
                               ("paid", route["paid"], ("--applied", str(route["applied"])))):
        args = ["replay", str(path), "--at", str(tick), *options]
        # scenario.batch rejects duplicate commands. Simultaneous credits
        # share the same two snapshots and each claim must match them.
        lookup[key] = next((r["key"] for r in rows if r["args"] == args), key)
        if lookup[key] == key:
            rows.append(dict(key=key, args=args))
    plan, out = path.parent.parent / "supply.json", path.parent.parent / "replay"
    with plan.open("x") as stream:
        json.dump(rows, stream)
    subprocess.check_output([project / SCENARIO, "batch", "--plan", plan, "--out", out], cwd=project, env=env)
    receipt = out / "receipt.json"
    batch = json.loads(receipt.read_bytes(), object_pairs_hook=unique)
    fingerprint, cases = scenario.reference(receipt, batch["target"])
    require(batch["purpose"] == "local" and not batch["failures"] and len(cases) == len(rows) and
            batch["harness"] == sha(project / "Crossing/Tools/scenario.py"), "Wrong supply replay batch")
    outputs = {}
    for spec, case in zip(rows, cases):
        key = spec["key"]
        log = out / key / "output.log"
        require(case["key"] == key and case["args"] == spec["args"] and
                case["inputs"] == {os.path.relpath(path, project / "Crossing"): digest} and
                case["outcome"] == case["log"] == sha(log), f"Changed supply replay {key}")
        outputs[key] = json.loads(log.read_bytes(), object_pairs_hook=unique)
    points = {key: outputs[source] for key, source in lookup.items()}
    route["verified"] = dict(batchSHA256=fingerprint,
                             **check_supply_replay(result, digest, outputs["verify"], points))
    return outputs["verify"]


def verify_menu_recording(project, path, report, *, compact=False, diagnostic_repeat=False, contract=None,
                          observation=None):
    # Independent decoder and replay in the selected build workspace. A
    # relabelled menu log or inherited terrain flag cannot establish identity.
    require(path.is_file() and path.resolve() == path, "Missing or linked menu recording")
    result = report["result"]
    require(result.get("companion") == ("diagnostic-repeat" if diagnostic_repeat else "compact" if compact else None),
            "Wrong menu recording role")
    if "realtime" in result:
        require(result["repeated"] is diagnostic_repeat, "Wrong real-time recording source")
    if diagnostic_repeat:
        require(not compact and report.get("installed") is False and
                result.get("realtime", {}).get("route") == "Watch", "Wrong diagnostic recording")
    solo = result.get("solo", False)
    host = result.get("host", False)
    digest = report["evidence"]["host.rcm" if host else "solo.rcm" if solo else "menu.rcm"]
    require(sha(path) == digest, "Changed menu recording")
    # Only a bounded opening can share the managed verification class. The
    # decoder below must still prove its actual length and final fingerprint.
    env = os.environ.copy()
    env.pop("CROSSING_MENU_REPLAY_SHA256", None)
    if "supply" in report["result"]:
        replay = supply_replay(project, path, report["result"], digest, env)
    else:
        if 0 < report["result"]["tick"] <= MENU_TICKS:
            env["CROSSING_MENU_REPLAY_SHA256"] = digest
        raw = subprocess.check_output([project / SCENARIO, "verify", path], cwd=project, env=env)
        replay = json.loads(raw, object_pairs_hook=unique)
    require(sha(path) == digest, "Changed menu recording")
    expected = fresh_survey(project, compact=compact, contract=contract)
    checked = recording_result(result, replay, expected, digest)
    if observation is not None:
        require("supply" not in result, "Supply has separate replay evidence")
        with observation.open("xb") as output:
            output.write(raw)
    return checked


def recording_result(result, replay, expected, digest):
    require(isinstance(replay, dict), "Invalid menu recording observation")
    solo, host = result.get("solo", False), result.get("host", False)
    require(result["survey"] == expected["version"] and result["rules"] == expected["standardRules"] and
            all(result.get(key) == expected[key] for key in ("width", "height", "localDefaults")),
            "Changed fresh survey contract")
    # Solo and Host transport the validated blueprint to the helper. The
    # draw belongs to the client. Bind their replays by full survey identity.
    seed = None if solo or host else result["draws"][0] & 0x7fffffff
    if host:
        require(not solo and type(replay.get("SeatCount")) is int and replay["SeatCount"] == 2,
                "Wrong hosted roster")
    for key, value in dict(BoardVersion=expected["version"], layoutVersion=expected["version"],
                           BoardCode=result["board"], SurveyStamp=result["surveyStamp"], Seed=seed,
                           guardSpeedMmPerSecond=expected["guardSpeedMmPerSecond"],
                           aimRevision=expected["aimRevision"], patrolGeometry=expected["patrolGeometry"],
                           paired=True, FreeSites=True, CanWatch=True, Solo=solo, Staged=False,
                           rules=result["rules"], StartTick=0, EndTick=result["tick"],
                           InputCount=result["applied"], FinalFingerprint=result["replay"]).items():
        require(key in replay and type(replay[key]) is type(value) and replay[key] == value,
                f"Menu recording {key}: expected {value}, saw {replay.get(key)}")
    return dict(**expected, verifiedRecordingSHA256=digest)


def check_routes(realtime, menu, solo, host, draws, installed, supply, compact=False, diagnostic_repeat=False):
    if diagnostic_repeat:
        require(menu and realtime in REALTIME_SIZES and not (solo or host or supply or installed or compact)
                and draws is not None and len(draws) == 2 and
                all(type(n) is int and -(2**31) <= n < 2**31 for n in draws),
                "Diagnostic repeat requires signed --menu --realtime and two recorded draws")
        return
    require(not compact or (menu and realtime in REALTIME_SIZES and not (solo or host or supply or installed)
                            and draws is None), "Compact requires fresh --menu --realtime")
    require(not supply or (solo and not menu and not host and realtime is None and draws is None and not installed),
            "Supply requires a fresh signed --solo without --realtime or a draw override")
    require(realtime is None or (realtime in REALTIME_SIZES and menu != solo and not host and
                                 draws is None and not installed),
            "Real-time checks require a fresh signed --menu or --solo and an approved size")


def exercise(out, expected, wait, *, menu=False, draws=None, project=None, installed=False, solo=False, host=False,
             realtime=None, supply=False, compact=False, diagnostic_repeat=False):
    check_routes(realtime, menu, solo, host, draws, installed, supply, compact, diagnostic_repeat)
    project = release.private(project or ROOT)
    if not (menu or solo or host):
        return run_player(out, expected, wait, menu, draws, project, installed)
    # Retain the workspace through both admissions. Release the player
    # before the scenario launcher prepares and verifies the recording.
    with isolation.producer("stage-menu", project) as owner, workspace.lease(project, None, read_only=True) as seal:
        source = sha(project / workspace.SEAL)
        def verify_inputs():
            require(sha(workspace.input_path(project, workspace.SEAL)) == source, "Changed menu workspace seal")
            for key in MENU_INPUTS + (SUPPLY_INPUTS if supply else ()):
                path = workspace.input_path(project, key)
                require(path.is_file() and sha(path) == seal["files"].get(key) and
                        bool(path.stat().st_mode & 0o111) == (key in seal["executables"]),
                        f"Changed sealed menu input: {key}")
        verify_inputs()
        if realtime or supply:
            require(sha(Path(__file__)) == seal["files"]["Crossing/Tools/stage_smoke.py"],
                    "Run the requested harness from the sealed build")
        contract = survey_contract(project)
        fresh_survey(project, compact=compact, contract=contract)
        verify_inputs()
        report = run_player(out, expected, wait, menu, draws, project, installed, contract=contract, solo=solo, host=host,
                            realtime=realtime, supply=supply, compact=compact, diagnostic_repeat=diagnostic_repeat)
        verify_inputs()
        require(report["result"].get("solo", False) is solo and report["result"].get("host", False) is host and
                report["result"].get("realtime", {}).get("size") == (SUPPLY_SIZE if supply else realtime) and
                ("supply" in report["result"]) is supply and
                report["result"].get("companion") == ("diagnostic-repeat" if diagnostic_repeat else "compact" if compact else None) and
                report["result"]["repeated"] is (draws is not None) and
                (draws is None or report["result"]["draws"] == list(draws)),
                "Wrong Stage route")
        name = "host" if host else "solo" if solo else "menu"
        # A controlled repeat can prove parity, never a fresh roll.
        key = "diagnosticSurvey" if diagnostic_repeat else "repeatedSurvey" if draws is not None else "freshSurvey"
        build_watch = menu and draws is None and not installed and realtime is None
        observation = out / WATCH_REPLAY if build_watch else None
        report[key] = verify_menu_recording(project, out/name/(name+".rcm"), report, compact=compact, contract=contract,
                                            diagnostic_repeat=diagnostic_repeat, observation=observation)
        verify_inputs()
        report[key]["sourceSealSHA256"] = source
        if build_watch:
            settings = out / WATCH_SETTINGS
            with settings.open("xb") as output:
                output.write(contract[1])
            report[key].update(settingsSHA256=sha(settings), recordingCheckSHA256=sha(observation))
        owner["result"] = 0
        return report


def stage_logs(out):
    unity = workspace.input_path(out, "unity.log").read_bytes()
    process = workspace.input_path(out, "process.log").read_bytes()
    check_errors(process.decode(errors="replace"))
    return unity.decode(errors="replace"), dict(logSHA256=hashlib.sha256(unity).hexdigest(),
                                               processLogSHA256=hashlib.sha256(process).hexdigest())


def lifecycle_report(out, expected):
    text, logs = stage_logs(out)
    result = results(text)
    save = workspace.input_path(out, LIFECYCLE_SAVE)
    require(save.is_file() and save.stat().st_size > 0, "Missing or empty isolated save")
    return dict(version=1, signed=expected, result=result, saveSHA256=sha(save), **logs,
                harnessSHA256=sha(Path(__file__)))


def menu_report(out, expected, draws, project, installed, *, contract, solo=False, host=False, realtime=None,
                supply=False, compact=False, diagnostic_repeat=False):
    text, logs = stage_logs(out)
    result = menu_result(text, draws, project=project, contract=contract, solo=solo, host=host,
                         realtime=realtime, supply=supply, compact=compact, diagnostic_repeat=diagnostic_repeat)
    if realtime or supply:
        from watch import live_memory
        memory = workspace.input_path(out, "player-memory.jsonl").read_bytes()
        result["realtime"].update(memory=live_memory(memory), memorySHA256=hashlib.sha256(memory).hexdigest())
    folder = out / ("host" if host else "solo" if solo else "menu")
    return dict(version=1, signed=expected, result=result, installed=installed,
                evidence=menu_files(folder, result), **logs, harnessSHA256=sha(Path(__file__)))


def verify_stage_package(app, expected, tools, bindings):
    actual = release.package_receipt(*release.inspect(app, tools, bindings=bindings))
    release.match(actual, expected, "Signed Stage")


def run_player(out, expected, wait, menu, draws, project, installed, *, contract=None, solo=False, host=False, realtime=None,
               supply=False, compact=False, diagnostic_repeat=False):
    check_routes(realtime, menu, solo, host, draws, installed, supply, compact, diagnostic_repeat)
    require(not host or (not menu and not solo and draws is None and not installed), "Host needs a fresh Stage profile")
    require(not solo or (not menu and (draws is None or len(draws) == 1) and not installed), "Solo needs a fresh Stage profile")
    user_temp = isolation.LOCK.parent.resolve(strict=True)
    temp_parent = Path(os.environ.get("TMPDIR") or user_temp)
    require(temp_parent.is_absolute(), "Expected an absolute Stage temporary directory")
    temp_parent = temp_parent.resolve(strict=True)
    require(not any(os.path.lexists(path / name) for path in (temp_parent, *temp_parent.parents)
                    for name in (".git", workspace.SEAL)), "Keep the Stage temporary directory outside checkouts")
    if temp_parent == Path("/tmp").resolve(strict=True):
        info = temp_parent.stat()
        require(stat.S_ISDIR(info.st_mode) and info.st_uid == 0 and info.st_mode & stat.S_ISVTX,
                "Expected the protected system temporary directory")
    elif temp_parent == user_temp:
        info = temp_parent.stat()
        require(stat.S_ISDIR(info.st_mode) and info.st_uid == os.getuid() and not info.st_mode & 0o077,
                "Expected the owned user temporary directory")
    else:
        release.private(temp_parent)
    if contract is None and (menu or solo or host):
        contract = survey_contract(project)
        fresh_survey(project, compact=compact, contract=contract)
    app = (Path.home() / "Library/Application Support/The Crossing/Current" if installed else
           project / "Crossing/Builds/Stage") / release.APP
    data = app / "Contents"
    tools = toolchain.resolve("sign")["paths"]
    def verify():
        if stage is not None:
            stage.check()
        verify_stage_package(app, expected, tools, bindings)
    custody = nullcontext() if installed else stage_guard.hold(
        project / "Crossing", inherited=stage_guard.inherited_descriptor(), shared=True)
    with custody as stage, isolation.slot("player", wait=wait, project=project), \
            tempfile.TemporaryDirectory(prefix="crossing-stage-", dir=temp_parent) as tmp:
        root = release.private(Path(tmp))
        bindings = player_native.Bindings(project / "Crossing")
        verify()
        controls(data, root, bindings)
        # Refuse pre-smoke builds before running their unrelated batch entry point.
        metadata = data / "Resources/Data/il2cpp_data/Metadata/global-metadata.dat"
        entry = b"\0StageHost\0" if host else b"\0StageSolo\0" if solo else b"\0StageMenu\0" if menu else b"\0StageMatch\0"
        symbols = metadata.read_bytes()
        require(entry in symbols and (not (realtime or supply) or b"\0StageRealtime\0" in symbols) and
                (not diagnostic_repeat or b"\0StageDiagnosticRepeat\0" in symbols) and
                (not compact or b"\0StageCompact\0" in symbols) and
                (not supply or b"\0StageSupply\0" in symbols),
                "Rebuild Stage with the requested smoke entry point")
        del symbols
        home = root / "home"
        home.mkdir(mode=0o700)
        env = dict(PATH=os.defpath, HOME=str(home), CFFIXED_USER_HOME=str(home), DOTNET_CLI_HOME=str(home),
                   TMPDIR=tmp+"/", CROSSING_WATCH_DEFAULTS="1")
        log = out / "unity.log"
        # The unforced batch control can run single-threaded. Bind this
        # exercise to the same explicit mode as the offscreen Watch runs.
        command = [data / release.PLAYER, "-batchmode", "-force-metal", *MODES["native"][0],
                   "-crossing-stage-smoke", "-logFile", log]
        if not realtime and not supply:
            command.extend(("-noaudio", "-job-worker-count", os.environ["MERIDIAN_JOB_WORKERS"]))
        if host:
            command.append("-crossing-stage-host")
        elif solo:
            command.append("-crossing-stage-solo")
            if supply:
                command.append("-crossing-stage-supply")
        elif menu:
            command.append("-crossing-stage-menu")
        if realtime:
            command.append("-crossing-stage-realtime")
        if compact:
            command.append("-crossing-stage-compact")
        if diagnostic_repeat:
            command.append("-crossing-stage-repeat")
        if realtime or supply:
            width, height = route_size(SUPPLY_SIZE if supply else realtime)
            command.extend(("-screen-width", str(width), "-screen-height", str(height)))
        if draws is not None:
            env["CROSSING_STAGE_DRAWS"] = ",".join(map(str, draws))
        process_log = out / "process.log"
        memory = out / "player-memory.jsonl"
        timeout = SUPPLY_ACTIVE_SECONDS + SUPPLY_HISTORY_SECONDS + 30 if supply else 180 if menu or solo or host else 240
        try:
            with process_log.open("xb") as output:
                isolation.command(command, cwd=root, env=env, timeout=timeout,
                                  stdout=output, stderr=subprocess.STDOUT, check=True,
                                  memory_trace=memory if realtime or supply else None)
        finally:
            folder = out / ("host" if host else "solo" if solo else "menu")
            if (menu or solo or host) and (home / "Stage").is_dir():
                shutil.copytree(home / "Stage", folder, symlinks=True, ignore=shutil.ignore_patterns("RidgeMatches"))
        if menu or solo or host:
            verify()
            return menu_report(out, expected, draws, project, installed, contract=contract, solo=solo, host=host,
                               realtime=realtime, supply=supply, compact=compact, diagnostic_repeat=diagnostic_repeat)
        saves = list((home / "Stage/RidgeMatches").glob("*.crossing-match"))
        require(len(saves) == 1, "Missing isolated save")
        save = workspace.input_path(saves[0].parent, saves[0].name)
        require(save.stat().st_size > 0, "Empty isolated save")
        with save.open("rb") as source, (out / LIFECYCLE_SAVE).open("xb") as target:
            shutil.copyfileobj(source, target)
        report = lifecycle_report(out, expected)
        require(report["saveSHA256"] == sha(save), "Isolated save changed during capture")
        verify()
        return report


def build_anchors(log, proof):
    # The caller retains the original build output separately from the evidence it identifies.
    parent = release.private(log.parent)
    require(not log.is_relative_to(proof), "Keep the invocation log outside the Stage evidence directory")
    lines = workspace.input_path(parent, log.name).read_text(errors="replace").splitlines()

    def one(prefix, pattern):
        matches = [(i, re.fullmatch(pattern, line)) for i, line in enumerate(lines) if re.match(prefix, line)]
        require(len(matches) == 1 and matches[0][1], f"Missing, malformed or duplicate build anchor: {prefix}")
        index, match = matches[0]
        return index, match.groups()

    preflight, (purpose, source) = one(r"Stage (?:local|official) preflight",
        r"Stage (local|official) preflight passed in [0-9]+\.[0-9]s, seal ([a-f0-9]{64})")
    evidence, (directory,) = one(r"Stage evidence ", r"Stage evidence (.+)")
    smoke, (smoke_digest,) = one(r"Stage offline lifecycle", r"Stage offline lifecycle ([a-f0-9]{64})")
    menu, (menu_digest,) = one(r"Stage offline watch", r"Stage offline watch ([a-f0-9]{64})")
    completed, (completed_purpose,) = one(r"Stage (?:local|official) build verified",
        r"Stage (local|official) build verified in [0-9]+\.[0-9]s")
    require(directory == str(proof) and completed_purpose == purpose and preflight < evidence < smoke < menu < completed,
            "Wrong or incomplete Stage invocation")
    return source, smoke_digest, menu_digest


def stage_claim(out, digest, label):
    raw = workspace.input_path(out, "receipt.json").read_bytes()
    require(hashlib.sha256(raw).hexdigest() == digest, f"{label} receipt differs from its invocation")
    claimed = json.loads(raw, object_pairs_hook=unique)
    require(isinstance(claimed, dict), f"Invalid {label} receipt")
    return claimed


def check_stage_report(claimed, observed, label):
    # Distinguish differently typed fields, including bool and int.
    require(json.dumps(claimed, sort_keys=True) == json.dumps(observed, sort_keys=True),
            f"{label} receipt does not match its raw evidence")


def verify_build(proof, project, log):
    """Check the current signed Stage and the two ordinary runs. No player or replay execution."""
    proof = release.private(proof)
    project = release.private(project)
    source, smoke_digest, menu_digest = build_anchors(log, proof)
    crossing = project / "Crossing"
    require(not proof.is_relative_to(project) and not project.is_relative_to(proof),
            "Use a Stage evidence directory outside the sealed build")
    require(workspace.input_path(crossing, "Builds/Tools/stage.lock").is_file(), "Missing Stage custody")
    with stage_guard.hold(crossing, inherited=stage_guard.inherited_descriptor(), shared=True) as stage, \
            workspace.lease(project, None, read_only=True) as seal:
        require(sha(workspace.input_path(project, workspace.SEAL)) == source, "Wrong or stale Stage source seal")
        require(sha(Path(__file__)) == seal["files"]["Crossing/Tools/stage_smoke.py"],
                "Use the Stage verifier from the sealed build")
        imports = workspace.verify_stage_import(project, seal, source)
        writes = release.load(proof, "after-inputs.json")
        require(isinstance(writes, dict) and writes == imports, "Stage import writes differ from reviewed inputs")
        expected = release.read_stage_receipt(proof / "sign.log")
        smoke = proof / "smoke"
        lifecycle = stage_claim(smoke, smoke_digest, "Lifecycle")
        check_stage_report(lifecycle, lifecycle_report(smoke, expected), "Lifecycle")

        menu = proof / "menu"
        watch = stage_claim(menu, menu_digest, "Fresh Watch")
        settings = workspace.input_path(menu, WATCH_SETTINGS).read_bytes()
        replay = workspace.input_path(menu, WATCH_REPLAY).read_bytes()
        contract = survey_owner(project), settings
        report = menu_report(menu, expected, None, project, False, contract=contract)
        survey = fresh_survey(project, contract=contract)
        report["freshSurvey"] = recording_result(report["result"], json.loads(replay, object_pairs_hook=unique),
                                                 survey, report["evidence"]["menu.rcm"])
        report["freshSurvey"].update(sourceSealSHA256=source, settingsSHA256=hashlib.sha256(settings).hexdigest(),
                                     recordingCheckSHA256=hashlib.sha256(replay).hexdigest())
        check_stage_report(watch, report, "Fresh Watch")

        tools = toolchain.resolve("sign", crossing)["paths"]
        verify_stage_package(crossing / "Builds/Stage" / release.APP, expected, tools,
                             player_native.Bindings(crossing))
        stage.check()
    return dict(sourceSealSHA256=source, signed=expected, lifecycle="verified", route="fresh Watch AI vs AI",
                viewer="public", frames=report["result"]["frames"], board=report["result"]["board"])


def main():
    parser = argparse.ArgumentParser(description=__doc__, allow_abbrev=False)
    parser.add_argument("--build-log", type=Path, required=True,
                        help="Signing log for a new run, or original build output with --verify-build")
    output = parser.add_mutually_exclusive_group(required=True)
    output.add_argument("--out", type=Path, help="Fresh private output for a new run")
    output.add_argument("--verify-build", type=Path, help="Check the Stage build evidence directory offline")
    parser.add_argument("--wait", type=int)
    route = parser.add_mutually_exclusive_group()
    route.add_argument("--host", action="store_true", help="Host a fresh 1v1 on This Mac only with a private loopback guest")
    route.add_argument("--solo", action="store_true", help="Deploy in a fresh Skirmish and verify a worker command")
    route.add_argument("--menu", action="store_true", help="Exercise the ordinary Watch AI vs AI lobby action")
    parser.add_argument("--realtime", choices=REALTIME_SIZES,
                        help="Fresh Watch or Solo with normal workers and audio. Offscreen functional evidence only")
    parser.add_argument("--supply", action="store_true",
                        help="Extend fresh --solo through a paid supply journey at 1920x1080 offscreen")
    parser.add_argument("--compact", action="store_true",
                        help="Companion only. Choose Compact via the lobby before fresh --menu --realtime")
    parser.add_argument("--draws", nargs="+", type=int, help="Repeat a prior Solo map roll or both Watch draws")
    parser.add_argument("--diagnostic-repeat", action="store_true",
                        help="Repeat both Watch draws in real time. Diagnostic only, never fresh or delivery evidence")
    parser.add_argument("--installed", action="store_true", help="Check the receipt-matched installed player offscreen")
    parser.add_argument("--project", type=Path, help="Verified private workspace containing the signed build")
    args = parser.parse_args()
    if args.verify_build is not None:
        require(args.wait is None and args.realtime is None and args.draws is None
                and not (args.menu or args.solo or args.host or args.supply or args.compact or args.diagnostic_repeat
                         or args.installed), "--verify-build checks the ordinary build routes only")
        require(args.verify_build.is_absolute() and args.build_log.is_absolute(),
                "Use absolute Stage evidence and invocation log paths")
        print(json.dumps(verify_build(args.verify_build, args.project or ROOT, args.build_log), sort_keys=True))
        return
    args.wait = 600 if args.wait is None else args.wait
    check_routes(args.realtime, args.menu, args.solo, args.host, args.draws, args.installed, args.supply, args.compact,
                 args.diagnostic_repeat)
    require(not args.installed or args.menu, "Installed checks require --menu")
    require(args.draws is None or len(args.draws) == (2 if args.menu else 1 if args.solo else 0),
            "Repeat exactly one Solo or two Watch draws")
    require(all(-(2**31) <= n < 2**31 for n in args.draws or []), "Invalid random draw")
    require(args.wait >= 0 and args.out.is_absolute() and ROOT not in args.out.parents,
            "Use nonnegative wait and a fresh absolute private output outside the checkout")
    expected = release.read_stage_receipt(args.build_log)
    release.private(args.out.parent)
    args.out.mkdir(mode=0o700)
    target = release.private(args.out)
    try:
        report = exercise(target, expected, args.wait, menu=args.menu, draws=args.draws, project=args.project,
                          installed=args.installed, solo=args.solo, host=args.host, realtime=args.realtime,
                          supply=args.supply, compact=args.compact, diagnostic_repeat=args.diagnostic_repeat)
    except Exception as error:
        if args.supply:
            # Keep the incomplete route diagnosable, but never emit a passing receipt for it.
            paths = [target / name for name in ("unity.log", "process.log", "player-memory.jsonl",
                                                "solo/solo.rcm", "solo/settings.txt", "solo/realtime.csv",
                                                "replay/receipt.json")]
            paths.extend((target / "solo").glob("solo-*.png"))
            failed = dict(version=1, route="supply", complete=False, signed=expected,
                          error=f"{type(error).__name__}: {error}"[:512], harnessSHA256=sha(Path(__file__)),
                          evidence={str(p.relative_to(target)): sha(p) for p in paths if p.is_file() and p.resolve() == p})
            with (target / "failure.json").open("x") as failure:
                json.dump(failed, failure, sort_keys=True, indent=2)
        raise
    evidence = args.out / ("diagnostic.json" if args.diagnostic_repeat else "receipt.json")
    with evidence.open("x") as out:
        json.dump(report, out, sort_keys=True, indent=2)
    if args.diagnostic_repeat:
        print("Diagnostic Watch repeat only. beyondDepth =", report["result"]["realtime"]["busy"]["beyondDepth"], evidence)
    elif args.draws is not None:
        print("PASS signed Stage controlled repeat", evidence)
    else:
        print("PASS signed Compact companion" if args.compact else "PASS ordinary signed Stage", evidence)
        if not (args.menu or args.solo or args.host):
            print("Stage offline lifecycle", sha(evidence))
        elif args.menu and not (args.installed or args.realtime):
            print("Stage offline watch", sha(evidence))


if __name__ == "__main__":
    os.umask(0o077)
    try:
        main()
    except (OSError, ValueError, KeyError, csv.Error, subprocess.SubprocessError) as error:
        sys.exit(f"Stage smoke: {error}")
