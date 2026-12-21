"""Compare two retained live Watch runs, fixed first, then clean defaults. No player launch."""
import argparse
import json
from math import isfinite
from pathlib import Path
import re
import sys

import feature_evidence
import watch_experiment
import watch_graphics
from watch_stops import canonical, read, require, sha
from workspace import unique


def controls(config):
    result = {}
    for key, value in config.items():
        if value is None:
            continue
        if isinstance(value, list):
            value = ",".join(map(str, value))
        result["CROSSING_WATCH_" + key.upper()] = str(int(value) if isinstance(value, bool) else value)
    result["CROSSING_WATCH_DEFAULTS"] = "1" if config.get("configuration") == "defaults" else "0"
    return result


def command(player, args, log):
    audio = [] if args.configuration == "defaults" else ["-noaudio"]
    return [player, "-batchmode", "-force-metal", *watch_graphics.MODES[args.graphics][0], *audio, "-logFile", log]


# Only copy known simulation/graphics controls into private receipts. Never
# serialize arbitrary shell variables, credentials or a user's actual home.
EXTRA = set(watch_experiment.ENV.values()) | {
    "CROSSING_OCCLUSION_PROBE", "CROSSING_GPU_TAGS",
    "CROSSING_PROJECTION_CHECK", "CROSSING_RESIDENT_PROBE", "CROSSING_CANDIDATE_SERIAL",
    "CROSSING_CANDIDATE_TRACE", "CROSSING_DRAW_AUDIT", "MTL_DEBUG_LAYER", "MTL_SHADER_VALIDATION"}
HOME = {"HOME", "CFFIXED_USER_HOME", "TMPDIR", "DOTNET_CLI_HOME"}


def invocation(folder, argv, environment, backend):
    include = HOME | EXTRA | {"MERIDIAN_JOB_WORKERS", "CROSSING_METAL_WALKERS"}
    overrides = {key: value for key, value in environment.items()
                 if key.startswith("CROSSING_WATCH_") or key in include}
    (folder / "invocation.json").write_bytes(canonical(dict(
        command=list(map(str, argv)), environment=overrides, backend=backend)))


def load(path):
    return json.loads(read(path), object_pairs_hook=unique)


def launched(folder, args):
    config = load(folder / "case.json")
    run = load(folder / "invocation.json")
    require(run.keys() == {"backend", "command", "environment"} and run["backend"] in ("Mono", "IL2CPP"),
            "Missing live Watch invocation")
    env, argv = run["environment"], run["command"]
    require(isinstance(env, dict) and isinstance(argv, list) and argv and all(isinstance(v, str) for v in argv)
            and Path(argv[0]).is_absolute(), "Missing live Watch executable")
    expected = controls(config)
    original = Path(args.output)
    home = str(original / "home")
    expected.update(HOME=home, CFFIXED_USER_HOME=home, DOTNET_CLI_HOME=home,
                    TMPDIR=str(original / "tmp") + "/", CROSSING_METAL_WALKERS=args.metal_walkers)
    workers = env.get("MERIDIAN_JOB_WORKERS")
    flags = command(argv[0], args, original / "unity.log")
    if workers is not None:
        require(re.fullmatch("[1-9][0-9]*", workers), "Invalid worker count")
        expected["MERIDIAN_JOB_WORKERS"] = workers
        flags.extend(["-job-worker-count", workers])
    extras = {key: env[key] for key in EXTRA if key in env}
    require(env == expected | extras and argv == list(map(str, flags)) and
            config == {k: v for k, v in vars(args).items() if k not in ("gpu", "timing")},
            "Watch invocation disagrees with its requested configuration")
    return run, extras


def probes(text, prefix, columns):
    rows = []
    for line in text.splitlines():
        if line.startswith(prefix):
            fields = unique(part.split("=") for part in line[len(prefix):].split())
            require(list(fields) == columns.split() and all(fields.values()), f"Malformed {prefix}observation")
            rows.append(fields)
    require(rows, f"Missing {prefix}observation")
    return rows


def numbers(row, names, *, signed=False):
    for key in names:
        require(re.fullmatch(r"-?[0-9]+" if signed else r"[0-9]+", row[key]), f"Invalid {key} counter")
        row[key] = int(row[key])


def audio(text, defaults):
    counts = "voices plays nearby full maxPlaying maxMixed signalPulls"
    row, = probes(text, "Watch combatAudio ", "requested started status reason rate channels pulls samples peak " + counts)
    numbers(row, ("rate", "channels"), signed=True)
    numbers(row, ("pulls samples " + counts).split())
    peak = row["peak"] = float(row["peak"])
    status, reason = row["status"], row["reason"]
    require(isfinite(peak) and peak >= 0 and row["started"] in ("True", "False")
            and row["requested"] == ("offline" if defaults else "disabled")
            and defaults == (status != "disabled"), "Mismatched Watch audio request")
    started = row["started"] = row["started"] == "True"
    valid_format = min(row["rate"], row["channels"]) > 0
    if status in ("disabled", "unavailable"):
        quiet = ("pulls samples peak " + counts).split()
        if status == "disabled":
            require(reason == "fixed-control" and row["rate"] == row["channels"] == 0, "Invalid fixed audio")
        else:
            quiet.remove("voices")
            require(reason == ("renderer-declined" if valid_format else "no-output-format"),
                    "Missing offline renderer cause")
        require(not started and not any(row[key] for key in quiet), "Audio activity without an offline renderer")
    elif status == "failed":
        require(reason not in ("none", "fixed-control"), "Missing audio failure cause")
    else:
        require(started and valid_format and min(row["pulls"], row["samples"], row["voices"]) > 0
                and row["samples"] % row["channels"] == 0 and row["signalPulls"] <= row["pulls"]
                and max(row["maxPlaying"], row["maxMixed"]) <= min(row["voices"], row["plays"]),
                "Invalid offline audio counters")
        require(status == "signal" and reason == "none" and 0 < peak < 1
                and min(row["maxPlaying"], row["maxMixed"], row["signalPulls"]) > 0 or
                status == "untested" and reason == "no-combat" and row["plays"] == row["signalPulls"] == 0 and peak < 1,
                "Unsubstantiated combat signal")
    row["overlap"] = status == "signal" and min(row["maxMixed"], row["maxPlaying"]) >= 2
    row["evidence"] = feature_evidence.record(dict(
        target="offline-combat-mix", capability="unknown", requested=row["requested"],
        environment="available" if started else "unavailable" if status == "unavailable" else "unknown",
        active="signal" if status == "signal" else "unknown", reason=reason),
        witness=("offline-interleaved-samples", "signal") if status == "signal" else None)
    return row


def adaptation(text, settings):
    flags, = probes(text, "Ridge workload ", "adaptive memory")
    active = settings["workload"]
    require(active in range(4) and flags == dict(adaptive=str(bool(active & 1)), memory=str(bool(active & 2))),
            "Adaptive or memory control did not match the settings")
    counters, = probes(text, "Ridge workloadSamples ",
                       "frames polls cpu gpu thermal memory warning power lowPower trims maxCpu maxGpu maxThermal maxReclaim")
    numbers(counters, counters)
    require((not active and not any(counters.values())) or
            active and counters["frames"] > 0 and
            max(counters[k] for k in ("polls", "cpu", "gpu", "trims")) <= counters["frames"] and
            max(counters[k] for k in ("thermal", "memory", "warning", "power")) <= counters["polls"] and
            counters["lowPower"] <= counters["power"] and counters["maxReclaim"] <= 5 and
            (active & 2 or not counters["maxReclaim"] and not counters["trims"]) and
            (active & 1 or not counters["cpu"] and not counters["gpu"]) and
            all(counters["max" + name.title()] <= (settings[name + "Steps"] if active & 1 and counters[name] else 0)
                for name in ("cpu", "gpu", "thermal")),
            "Inconsistent controller sample counts")
    timing, = probes(text, "Ridge timing ",
                     "fresh missing repeated older main render wait waitExceedsMain gpu gpuLongerThanReduction "
                     "gpuUnbounded gpuConsistent gpuContradictory gpuInvalid")
    numbers(timing, timing)
    usable = timing["gpuUnbounded"] + timing["gpuConsistent"]
    require(sum(timing[k] for k in ("fresh", "missing", "repeated", "older")) ==
            (counters["frames"] if active & 1 else 0) and
            max(timing[k] for k in ("main", "render", "wait", "waitExceedsMain")) <= timing["fresh"] and
            timing["gpuLongerThanReduction"] <= timing["gpu"] and
            timing["gpu"] == usable + timing["gpuContradictory"] and
            timing["gpu"] + timing["gpuInvalid"] <= timing["fresh"] and
            counters["gpu"] <= usable and
            counters["cpu"] <= min(timing["fresh"], timing["main"] + timing["render"]),
            "Inconsistent workload timing evidence")
    return dict(adaptive=bool(active & 1), memory=bool(active & 2), samples=counters, timing=timing)


def observe(folder, args, fields):
    run, extras = launched(folder, args)
    text = read(folder / "unity.log").decode(errors="replace")
    defaults = args.configuration == "defaults"
    phases = probes(text, "Watch device ", "phase configuration width height scale fps vsync high aa dynamic "
                    "profile input presentation capture settings locked")
    require([row["phase"] for row in phases] == ["start", "end"], "Missing or reordered device lifecycle")
    expected = dict(configuration=args.configuration, width=args.width, height=args.height,
                    profile="isolated", input="synthetic" if args.verify_live_issues else "none",
                    presentation="offscreen", capture="linearFP16")
    preset = dict(hdr=0, pacing=0 if defaults else 60, quality=1, dynamicResolution=1, workload=3 if defaults else 0)
    for row in phases:
        numbers(row, ("width", "height", "fps", "vsync"))
        row["scale"] = float(row["scale"])
        settings = unique(token.split(":") for token in row["settings"].split(","))
        numbers(settings, settings)
        locks = [] if row["locked"] == "none" else row["locked"].split(",")
        # Offscreen only. Without a presenting display, Auto falls back to
        # the reference budget. This does not establish a panel refresh rate.
        require(0 < row["scale"] <= 1 and row["vsync"] == 0 and all(row[k] == v for k, v in expected.items())
                and {"cpuSteps", "gpuSteps", "thermalSteps"} <= settings.keys()
                and set(locks) <= settings.keys() and len(set(locks)) == len(locks)
                and all(key in settings and (key in locks or settings[key] == value) for key, value in preset.items())
                and row["fps"] == (settings["pacing"] or 60)
                and row["high"] == str(settings["quality"] == 1)
                and row["aa"] == ("SubpixelMorphologicalAntiAliasing" if settings["quality"] else
                                  "FastApproximateAntialiasing")
                and row["dynamic"] == str(settings["dynamicResolution"] == 1),
                "Device configuration disagrees with the live request")
        row.update(settings=settings, locked=locks)
    start, end = phases
    require(start["settings"] == end["settings"] and start["locked"] == end["locked"]
            and fields.get("size") == f"{args.width}x{args.height}" and fields.get("target") == str(start["fps"])
            and fields.get("vSync") == str(start["vsync"]), "Player metadata changed or disagrees with device controls")
    camera = re.findall(r"^Watch camera target (.+)$", text, re.M)
    require(camera == ["R16G16B16A16_SFloat, Linear space"], "Missing linear FP16 capture target")
    scenes = probes(text, "Watch scene ", "requested scale width height format generation")
    for index, scene in enumerate(scenes, 1):
        numbers(scene, ("width", "height", "generation"))
        requested = scene["requested"] = float(scene["requested"])
        scale = scene["scale"] = float(scene["scale"])
        # Preserve a request that stayed native. A requested scale alone
        # cannot demonstrate that the render descriptor was smaller.
        require(scene["generation"] == index and 0 < requested <= 1 and 0 < scale <= 1
                and (abs(requested - scale) < 1e-6 or scale == 1)
                and scene["format"] == "R16G16B16A16_SFloat"
                and all(0 < scene[key] <= extent and abs(scene[key] - extent * scale) <= (0 if scale == 1 else 1)
                        for key, extent in (("width", args.width), ("height", args.height))),
                "Invalid internal scene resolution or format")
        smaller = scene["width"] < args.width or scene["height"] < args.height
        scene["outcome"] = "reduced" if smaller else "retained-native" if requested < 1 else "native"
    require(end["scale"] == scenes[-1]["scale"], "Last device scale disagrees with the observed scene")
    samples = adaptation(text, settings)
    if not samples["adaptive"] or not settings["dynamicResolution"]:
        require(all(scene["requested"] == 1 for scene in scenes), "Unexpected resolution scaling")
    return dict(start=start, end=end, scenes=scenes, camera=camera[0], workload=samples,
                requestedWorkers=run["environment"].get("MERIDIAN_JOB_WORKERS"),
                combatAudio=audio(text, defaults), backend=run["backend"], overrides=extras)


def retained(folder):
    import watch
    folder = folder.resolve(strict=True)
    raw = read(folder / "summary.json")
    require(read(folder / "summary.sha256") == (sha(raw) + "\n").encode(), "Changed Watch summary")
    saved = json.loads(raw, object_pairs_hook=unique)
    case = load(folder / "case.json")
    require(not case["replay"] and not case["dry_run"] and not case["verify_live_issues"]
            and case["metal_walkers"] == "production", "Expected ordinary or staged live Watch controls")
    args = argparse.Namespace(**case)
    run, _ = launched(folder, args)
    text = read(folder / "unity.log").decode(errors="replace")
    runtime = watch_graphics.confirm(folder, args, text, run["backend"], run["environment"].get("MERIDIAN_JOB_WORKERS"))
    fresh = watch.live_result(folder, args, saved["playerSha256"])
    fresh["features"] = runtime["features"]
    require(canonical(fresh) == canonical(saved), "Retained Watch result disagrees with raw inputs")
    return case, fresh, runtime


def compare(fixed, defaults):
    left, a, runtime_a = retained(fixed)
    right, b, runtime_b = retained(defaults)
    require(left["configuration"] == "fixed" and right["configuration"] == "defaults",
            "Supply the fixed result first, then defaults")
    def common(request):
        return {k: v for k, v in request.items() if k not in ("configuration", "output", "timeout", "workload")}
    require(common(left) == common(right) and bool(left["workload"]) == bool(right["workload"]) and
            a["playerSha256"] == b["playerSha256"] and a["harness"] == b["harness"]
            and a["player"] == b["player"] and a["device"]["requestedWorkers"] == b["device"]["requestedWorkers"]
            and runtime_a["workers"] == runtime_b["workers"] and runtime_a["backend"] == runtime_b["backend"]
            and feature_evidence.fixed(a["features"]) == feature_evidence.fixed(b["features"]),
            "Different Watch input, executable, host, workers or output mode")
    require(a["seats"] == b["seats"] and a.get("workload") == b.get("workload")
            and a.get("ordinary") == b.get("ordinary")
            and a.get("recordings") == b.get("recordings"), "Different simulation outcome")
    for result in (a, b):
        require(not result["device"]["start"]["locked"] and not result["device"]["overrides"],
                "Unexpected overrides on a clean comparison")
    def shared(result):
        return {k: v for k, v in result["device"]["start"]["settings"].items() if k not in ("pacing", "workload")}
    require(shared(a) == shared(b), "Uncontrolled local settings difference")
    def report(result, folder):
        keys = ("device", "features", "cycles", "functional", "memory", "notes")
        return dict({k: result[k] for k in keys if k in result}, summarySha256=sha(read(folder / "summary.json")))
    device = b["device"]
    counts = device["workload"]["samples"]
    sensors = {key: "sampled" if counts[key] else "unobserved"
               for key in ("cpu", "gpu", "thermal", "memory", "warning", "power")}
    coverage = dict(controllerFrames=counts["frames"], sensors=sensors,
                    reducedGenerations=[s["generation"] for s in device["scenes"] if s["outcome"] == "reduced"],
                    retainedNative=[s["generation"] for s in device["scenes"] if s["outcome"] == "retained-native"],
                    offlineCombat=device["combatAudio"]["status"], overlap=device["combatAudio"]["overlap"],
                    physicalInput="untested", timing="functional-only" if b.get("functional") else "offscreen")
    return dict(scope="offscreen", presentation="untested", speakerOutput="untested", inputs=common(left),
                defaultsCoverage=coverage,
                playerSha256=a["playerSha256"], matchedPackets=len(a["seats"]),
                fixed=report(a, fixed), defaults=report(b, defaults))


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("fixed", type=Path)
    parser.add_argument("defaults", type=Path)
    args = parser.parse_args()
    try:
        print(json.dumps(compare(args.fixed, args.defaults), indent=2, allow_nan=False))
    except (OSError, ValueError, TypeError, KeyError) as exc:
        sys.exit(f"Watch comparison failed. {exc}")
