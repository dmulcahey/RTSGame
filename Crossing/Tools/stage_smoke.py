"""Exercise one receipt-bound, ordinary signed Stage under a fresh offscreen profile."""
import argparse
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
import player_native
import toolchain
from unity_log import check_shutdown
from watch_graphics import MODES
from workspace import require, sha, unique

ROOT = Path(__file__).resolve().parents[2]
sys.path[:0] = [str(ROOT / ".agents/skills/crossing-release/scripts"), str(ROOT / "benchmark")]
import isolation
import release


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


def menu_result(text, draws=None):
    mode = graphics(text)
    def one(pattern):
        found = re.findall("^"+pattern+"$", text, re.M)
        require(len(found) == 1, "Missing or duplicate menu evidence: "+pattern.split("(")[0])
        return found[0]
    entropy, repeat, board, survey, width, relief, rules, sky, quality = one(
        r"Stage menu draws=(-?\d+,-?\d+) repeated=(True|False) board=([A-F0-9]{8}) v=(\d+) "
        r"width=(\d+) relief=(True|False) pov=-1 rules=(\S+) sky=(\w+) quality=(.+)")
    require((repeat == "True") == (draws is not None) and
            (draws is None or entropy == ",".join(map(str, draws))), "Wrong entropy source")
    # Check the live survey independently of the roll's advertised family.
    # A changed version alone must not admit the old flat shelf.
    require((survey, relief) == ("22", "True") and sky == "Day",
            "Unexpected menu map or opening light")
    across, along, rise, dry, x, y = one(
        r"Stage landform acrossMm=(\d+) alongMm=(\d+) shoreRiseMm=(\d+) dry=(True|False) approach=(-?\d+),(-?\d+)")
    require(min(int(across), int(along), int(rise)) > 0 and dry == "True",
            "Missing playable relief or dry shore approach")
    patrol, seat, gx, gy = one(r"Stage inspection patrol=([1-9]\d*) seat=([01]) at=(-?\d+),(-?\d+)")
    floor, litter, ballast, shader = one(
        r"Stage ground floor=(True|False) litter=(True|False) ballast=(True|False) shader=(.+)")
    require(shader == "Crossing/ValleySurface" and quality == "PC", "Unexpected ground shader or quality")
    frames, tick, applied, digest = one(
        r"Stage menu complete frames=(\d+) tick=(\d+) applied=(\d+) replay=([A-F0-9]{64})")
    require("Input System module state changed to: Shutdown." in text.split("Stage menu complete", 1)[1]
            and int(frames) == int(tick) == 541 and int(applied)>0, "Incomplete live menu sequence")
    require(floor == litter == ballast == "True",
            f"Ordinary presentation fallback: floor={floor} litter={litter} ballast={ballast}")
    return dict(draws=list(map(int, entropy.split(","))), repeated=draws is not None, board=board,
                survey=int(survey), width=int(width), rules=rules, sky=sky, quality=quality, shader=shader,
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


def menu_files(folder, result):
    from PIL import Image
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
    return {**images, **{name: sha(folder/name) for name in ("settings.txt", "frames.csv", "menu.rcm")}}


def exercise(out, expected, wait, *, menu=False, draws=None, project=None, installed=False):
    project = release.private(project or ROOT)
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
            result = menu_result(log.read_text(errors="replace"), draws)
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
