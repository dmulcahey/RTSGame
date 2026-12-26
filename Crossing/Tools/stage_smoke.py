"""Exercise one receipt-bound, ordinary signed Stage under a fresh offscreen profile."""
import argparse
import json
import os
from pathlib import Path
import re
import subprocess
import sys
import tempfile

import feature_evidence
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


def dependencies(helper, plugin):
    require(helper.is_file() and not helper.is_symlink() and os.access(helper, os.X_OK), "Missing executable helper")
    exports = set(toolchain.run("/usr/bin/nm", "-gjU", plugin).splitlines())
    missing = [name for name in release.BINDINGS if "_"+name not in exports]
    require(not missing, f"Broken packaged bindings {missing}")


def controls(data, scratch):
    # Reject an absent helper and an actual Mach-O without the plugin exports.
    # Do not mutate, re-sign or launch a damaged application.
    host, plugin = data / release.HOST, data / release.PLUGIN
    dependencies(host, plugin)
    for helper, bundle, cause in ((scratch / "missing", plugin, "Missing executable helper"),
                                  (host, data / release.PLAYER, "CrossingServerSpawn")):
        try:
            dependencies(helper, bundle)
        except ValueError as error:
            if cause not in str(error):
                raise
        else:
            raise ValueError("Missed negative control "+cause)


def results(text):
    check_shutdown(text)
    require(not any(s in text for s in ("Exception:", "Assertion failed", "Failed to initialize graphics",
            "Shader error", "Failed to load plugin", "Plugin loading is only allowed on main thread")),
            "Unity reported an error")
    _, device, mode = MODES["native"]
    created = re.findall(r"^GfxDevice: creating device client; kGfxThreadingMode(\w+)\s*$", text, re.M)
    require(created == [device], "Unexpected graphics initialization")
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


def exercise(out, expected, wait):
    app = release.private(ROOT) / "Crossing/Builds/Stage" / release.APP
    data = app / "Contents"
    tools = toolchain.resolve("sign")["paths"]
    def verify():
        actual = release.package_receipt(*release.inspect(app, tools))
        release.match(actual, expected, "Signed Stage")
    with isolation.slot("player", wait=wait, project=ROOT), \
            tempfile.TemporaryDirectory(prefix="crossing-stage-", dir="/private/tmp") as tmp:
        root = release.private(Path(tmp))
        verify()
        controls(data, root)
        # Refuse pre-smoke builds before running their unrelated batch entry point.
        metadata = data / "Resources/Data/il2cpp_data/Metadata/global-metadata.dat"
        require(b"\0StageMatch\0" in metadata.read_bytes(), "Rebuild Stage with the smoke entry point")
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
        with (out / "process.log").open("xb") as output:
            isolation.command(command, cwd=root, env=env, timeout=180, stdout=output, stderr=subprocess.STDOUT, check=True)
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
    args = parser.parse_args()
    require(args.wait >= 0 and args.out.is_absolute() and ROOT not in args.out.parents,
            "Use nonnegative wait and a fresh absolute private output outside the checkout")
    expected = built(args.build_log)
    release.private(args.out.parent)
    args.out.mkdir(mode=0o700)
    report = exercise(release.private(args.out), expected, args.wait)
    with (args.out / "receipt.json").open("x") as out:
        json.dump(report, out, sort_keys=True, indent=2)
    print("PASS ordinary signed Stage", args.out / "receipt.json")


if __name__ == "__main__":
    os.umask(0o077)
    try:
        main()
    except (OSError, ValueError, KeyError, subprocess.SubprocessError) as error:
        sys.exit(f"Stage smoke: {error}")
