"""Check each live Watch configuration and compare one retained fixed/defaults pair."""
import argparse
import json
from math import isfinite
from pathlib import Path
import re
import sys

import feature_evidence
import watch_experiment
import watch_graphics
from watch_stops import canonical, read, require, roster_size, sha
from workspace import unique


def controls(config):
    result = {}
    for key, value in config.items():
        if value is None or key == "allocation_only":  # Verification scope only. Same guarded lobby player.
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
CUE_TRACE = "CROSSING_COMBAT_CUES"
EXTRA = {
    CUE_TRACE,
    watch_graphics.UPLOAD_KEY,
    "CROSSING_OCCLUSION_PROBE", "CROSSING_GPU_TAGS", "CROSSING_GPU_CONTROL", "CROSSING_STEP_PRESSURE",
    "CROSSING_PROJECTION_CHECK", "CROSSING_RESIDENT_PROBE", "CROSSING_CANDIDATE_SERIAL",
    "CROSSING_CANDIDATE_TRACE", "CROSSING_DRAW_AUDIT", "MTL_DEBUG_LAYER", "MTL_SHADER_VALIDATION"}
HOME = {"HOME", "CFFIXED_USER_HOME", "TMPDIR", "DOTNET_CLI_HOME"}


def preflight(environment, args):
    watch_experiment.check_plant_environment(environment)
    if CUE_TRACE in environment:
        from watch import is_measurement
        mode = environment[CUE_TRACE]
        require(mode in ("1", "cuts") and not args.replay and args.configuration == "defaults"
                and not is_measurement(args, environment),
                "Combat cue tracing requires a short functional defaults workload")
        if mode == "cuts":
            require(args.cycles == 1 and args.record and args.expected_damage > 0 and
                    re.fullmatch("[0-9]+", args.view) and int(args.view) < roster_size(args.seats, False),
                    "Listener cuts require a private seat and one recorded combat cycle plus warmup")
    if args.replay and not args.timing:
        return  # Untimed replay probes are independent of the live profiles.
    if watch_graphics.UPLOAD_KEY in environment:
        require(environment[watch_graphics.UPLOAD_KEY] in watch_graphics.UPLOAD_MODES, "Invalid walker upload mode")
    inherited = set(environment).intersection(watch_experiment.ENV.values())
    if args.replay:
        # A timed sequence binds its own manifest and effective controls.
        if "CROSSING_EXPERIMENT" not in environment and environment.get("CROSSING_READBACK") == "sync":
            inherited.discard("CROSSING_READBACK")
        inherited.update(EXTRA.intersection(environment))
    elif "CROSSING_EXPERIMENT" in environment:
        inherited.add("CROSSING_EXPERIMENT")
    require(not inherited, "Clear inherited Watch factors: " + ", ".join(sorted(inherited)))
    require(not any(k.startswith(("MTL_", "METAL_", "DYLD_")) and k not in EXTRA for k in environment),
            "Unexpected graphics or loader override on Watch")
    tags = environment.get("CROSSING_GPU_TAGS")
    require(tags in (None, "0", "1") and ("CROSSING_GPU_CONTROL" not in environment or
            tags == "1" and environment["CROSSING_GPU_CONTROL"] == "triplet"),
            "Unexpected Metal instrumentation control")


def invocation(folder, argv, environment, backend, architecture):
    include = HOME | EXTRA | {"MERIDIAN_JOB_WORKERS", "CROSSING_METAL_WALKERS"}
    overrides = {key: value for key, value in environment.items()
                 if key.startswith("CROSSING_WATCH_") or key in include}
    record = dict(command=list(map(str, argv)), environment=overrides, backend=backend, architecture=architecture)
    if overrides.get("CROSSING_GPU_TAGS") == "1" or overrides.get("CROSSING_WATCH_RIVER_QUEUE") == "queue-v1":
        import time
        clock = time.get_clock_info("monotonic")
        record["hostClock"] = dict(implementation=clock.implementation, resolution=clock.resolution)
    (folder / "invocation.json").write_bytes(canonical(record))


def load(path):
    return json.loads(read(path), object_pairs_hook=unique)


def launched(folder, args):
    config = load(folder / "case.json")
    run = load(folder / "invocation.json")
    fields = {"backend", "architecture", "command", "environment"}
    if "hostClock" in run:
        fields.add("hostClock")
        require(isinstance(run.get("environment"), dict) and
                (run["environment"].get("CROSSING_GPU_TAGS") == "1" or
                 run["environment"].get("CROSSING_WATCH_RIVER_QUEUE") == "queue-v1" and
                 config.get("river_queue") == "queue-v1" and config.get("landscape")),
                "Unrequested Metal host clock")
    require(run.keys() == fields and
            (run["backend"], run["architecture"]) in (("IL2CPP", "arm64"), ("Mono", "unknown")),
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
    preflight(env, args)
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


def settings_map(raw):
    values = unique(token.split(":") for token in raw.split(","))
    numbers(values, values)
    return values


def opening(text, fields, requested):
    # Only the generated geography determines the set of legal starting
    # pairs. Bind the request separately from the actual occupied assignment.
    row, = probes(text, "Watch openings ", "pairedDraws requested assigned stamp")
    count, asked, selected = row["pairedDraws"], row["requested"], row["assigned"]
    require(re.fullmatch(r"[1-9][0-9]{0,9}", count) and int(count) < 2**31 and
            re.fullmatch(r"0|[1-9][0-9]{0,9}", asked) and int(asked) < int(count) and
            re.fullmatch(r"0|[1-9][0-9]{0,9}", selected) and int(selected) < int(count) and
            row["stamp"] == fields.get("stamp") and count == fields.get("pairedDraws") and
            asked == fields.get("requested") and selected == fields.get("starts") and
            (requested is None or requested == int(asked)),
            "Paired deployment count, request or assignment disagrees with the live survey")
    return int(count), int(asked), int(selected)


def profile(text, defaults):
    row, = probes(text, "Watch profile ", "defaults initial hdr target")
    numbers(row, ["target"])
    baseline = settings_map(row["defaults"])
    selected = settings_map(row["initial"])
    require(selected.keys() == baseline.keys() and
            {"hdr", "pacing", "quality", "dynamicResolution", "workload", "cpuSteps", "gpuSteps", "thermalSteps"}
            <= selected.keys(), "Incomplete Watch settings catalogue")
    # The game owns each value. Only the pacing and workload policies
    # intentionally change in the fixed reference.
    differences = {key: dict(default=baseline[key], selected=value)
                   for key, value in selected.items() if value != baseline[key]}
    require(differences.keys() == (set() if defaults else {"pacing", "workload"}) and
            row["hdr"] == "Auto" and row["target"] > 0 and baseline["pacing"] == 0 and
            baseline["workload"] == 3 and (defaults or selected["pacing"] == row["target"] and
                                           selected["workload"] == 0), "Unexpected Watch profile policy")
    return selected, differences, row


COMBAT_CLASSES = ("discharge", "armour", "fracture")


def combat_pool(text, audio):
    """Cross-check private source gates and the quiet render following each occupied generation."""
    header, cut = "Watch combatPool ", "Watch combatRetired "
    if not audio["trace"] or not audio["started"]:
        require(not any(line.startswith((header, cut)) for line in text.splitlines()), "Unexpected combat owners")
        return {}
    pool, = probes(text, header,
                   "generations combatGates siteGates retiredGates unboundGates mutedGates mutedPulls violations")
    numbers(pool, pool)
    require(not any(pool[k] for k in ("retiredGates", "unboundGates", "mutedGates", "violations"))
            and audio["reason"] != "source-lifetime", "Invalid or stale combat source")
    rows = probes(text, cut, "generation seat index") if any(line.startswith(cut) for line in text.splitlines()) else []
    previous, index = -1, 0
    for row in rows:
        numbers(row, ("generation", "index"))
        numbers(row, ("seat",), signed=True)
        require(previous < row["generation"] and index < row["index"] <= audio["pulls"] and row["seat"] >= -1,
                "Invalid combat retirement order")
        previous, index = row["generation"], row["index"]
    bound, plays = pool["generations"], audio["plays"] + audio["sitePlays"]
    require(len(rows) == bound <= plays and bool(bound) == bool(plays) and audio["reason"] != "missing-retirement",
            "Missing quiet combat retirement")
    width, spare = divmod(audio["voices"], len(COMBAT_CLASSES))
    require(not plays or width and not spare, "Invalid combat pool layout")
    # A source can contribute only before the last cut. Muted renders
    # can coincide with retirements. Never subtract the same pull twice.
    limit = min(index - bound, audio["pulls"] - pool["mutedPulls"])
    quiet = max(bound, pool["mutedPulls"])
    require(audio["sourcePulls"] <= limit
            and (quiet + audio["signalPulls"]) * audio["channels"] <= audio["samples"]
            and max(audio["maxMixed"], audio["sourcePulls"] + audio["overlapPulls"]) <= pool["combatGates"]
            <= audio["maxMixed"] * limit and pool["siteGates"] <= min(audio["sitePlays"], width) * limit
            and pool["siteGates"] + pool["combatGates"] <= audio["voices"] * limit,
            "Inconsistent combat pool evidence")
    return dict(pool, retirements=rows, classWidth=width, gatePullLimit=limit)


def site_gate_limit(audio, pulls, armour):
    # Sites share the armour bank. Reserve the observed impact slots on
    # each pull before counting opportunities to hear a site.
    width = audio["pool"]["classWidth"]
    sites = min(width, audio["sitePlays"])
    return sites * pulls - sum(max(0, sites + count - width) for count in armour)


def combat_pulls(text, audio):
    """Recount the private trace from each non-silent listener pull, without retaining samples."""
    prefix = "Watch combatPull "
    if not audio["trace"] or not audio["signalPulls"]:
        require(not any(line.startswith(prefix) for line in text.splitlines()), "Unexpected combat pull")
        return []
    bindings, occupants = {}, {}
    previous, generation, viewer, overlap = 0, -1, None, 0
    pool = audio["pool"]
    width = pool["classWidth"]
    armour = []
    cuts, last = {}, 0
    for row in audio["pool"]["retirements"]:
        cuts[row["generation"]] = last, row["index"], row["seat"]
        last = row["index"]
    gates = 0
    rows = probes(text, prefix, "index peak listener cues")
    for pull in rows:
        numbers(pull, ("index",))
        peak = float(pull["peak"])
        require(previous < pull["index"] <= audio["pulls"] and pull["listener"] == "True"
                and 0 < peak < 1 and peak <= audio["peak"], "Invalid combat listener witness")
        previous = pull["index"]
        slots, impacts = set(), 0
        for cue in pull["cues"].split("|"):
            require(re.fullmatch(r"[0-9]+,-?[0-9]+,[0-9]+,[1-9][0-9]*,[0-9]+,[0-9]+", cue),
                    "Malformed combat cue")
            cut, seat, tick, serial, kind, slot = map(int, cue.split(","))
            require(cut in cuts and cuts[cut][0] < previous < cuts[cut][1], "Cue outside its listener lifetime")
            require(cuts[cut][2] == seat, "Combat retirement belongs to a different listener")
            key = (cut, seat, tick, serial, kind)
            if cut > generation and not slots:
                generation, viewer = cut, seat
                occupants.clear()
            require(cut == generation and seat == viewer and seat >= -1 and slot < audio["voices"]
                    and slot not in slots and kind == slot // width and bindings.setdefault(key, slot) == slot,
                    "Repeated, retired or mismatched combat slot or viewer")
            # A missing gate is not a release. Only a new cut or a later
            # event in this slot can supersede the current source binding.
            if slot in occupants:
                prior_tick, prior_serial = occupants[slot]
                require((tick, serial) == (prior_tick, prior_serial)
                        or tick >= prior_tick and serial > prior_serial, "Displaced combat cue returned")
            occupants[slot] = tick, serial
            slots.add(slot)
            impacts += kind == COMBAT_CLASSES.index("armour")
        armour.append(impacts)
        require(len(slots) <= min(audio["maxPlaying"], audio["maxMixed"]), "Excess combat gates")
        gates += len(slots)
        overlap += len(slots) > 1
    require(pool["siteGates"] <= site_gate_limit(audio, pool["gatePullLimit"], armour), "Overbooked armour gates")
    unseen = pool["generations"] - len({key[0] for key in bindings})
    require(unseen <= audio["plays"] - audio["cues"] + audio["sitePlays"], "Retirement without a play")
    require(gates + audio["sourcePulls"] - audio["signalPulls"] <= pool["combatGates"],
            "Insufficient live combat gates")
    require(len(rows) == audio["signalPulls"] and overlap == audio["overlapPulls"]
            and len(bindings) == audio["cues"], "Missing or inconsistent combat cues")
    return [list(key) for key in sorted(bindings)]


def require_combat_cues(audio, expected):
    """Compare a controlled run with independent (cut, viewer, tick, serial, kind) expectations."""
    require(audio["status"] == "signal" and audio["trace"] and audio["cueKeys"]
            and {tuple(key) for key in audio["cueKeys"]} == {tuple(key) for key in expected}, "Missing or unexpected combat cue")


def listener_cuts(text, combat, seat, reference):
    """Only post-journal controls. An actual backend interruption still fails the ordinary audio proof."""
    require(combat["trace"] and combat["status"] == "signal" and combat["unwitnessedPlays"] == 0,
            "Listener controls require witnessed live combat")
    cuts = probes(text, "Watch listenerCut ",
                  "cycle generation seat destination restored grantsChanged tick applied running before quiet restoredPull muted")
    pool = combat["pool"]
    require(len(cuts) == len(pool["retirements"]) == 2 and pool["mutedPulls"] == 1, "Incomplete listener controls")
    live, armour = {}, []
    # combat_pulls already checked the owner, class, listener and slot on each row.
    for pull in probes(text, "Watch combatPull ", "index peak listener cues"):
        impacts = 0
        for cue in pull["cues"].split("|"):
            generation, viewer, _, _, kind, slot = map(int, cue.split(","))
            impacts += kind == COMBAT_CLASSES.index("armour")
            require(viewer == seat, "Unexpected cut listener")
            live.setdefault(generation, []).append((int(pull["index"]), slot))
        armour.append(impacts)
    last, available, reuse = 0, 0, None
    for cycle, (row, retired) in enumerate(zip(cuts, pool["retirements"])):
        numbers(row, set(row) - {"running", "grantsChanged"})
        require(row["cycle"] == cycle and row["generation"] == retired["generation"] and
                row["seat"] == row["restored"] == retired["seat"] == seat and
                row["destination"] == (seat if cycle else (seat + 1) % reference["seats"]) and
                row["grantsChanged"] == str(not cycle) and row["muted"] == cycle and
                row["tick"] == reference["endTick"] and row["applied"] == reference["applied"],
                "Listener seat, grants, mute or endpoint changed")
        witnesses = live.get(row["generation"], [])
        require(witnesses and last < witnesses[0][0] <= witnesses[-1][0] <= row["before"] <
                row["quiet"] == retired["index"] < row["restoredPull"] <= combat["pulls"],
                "Unwitnessed listener retirement or restoration")
        available += row["before"] - last
        last = row["restoredPull"]
        require(re.fullmatch(r"[0-9]+(?:,[0-9]+)*", row["running"]), "Malformed running slots")
        running = row["running"] = list(map(int, row["running"].split(",")))
        require(running == sorted(set(running)) and set(running) <= {slot for _, slot in witnesses},
                "Running slot has no listener witness")
        reuse = set(running) if reuse is None else reuse.intersection(running)
    # Both changes and both restorations required a nonempty quiet render,
    # disjoint from every gated combat pull in the two verified windows.
    quiet = 2 * len(cuts)
    require((combat["signalPulls"] + quiet) * combat["channels"] <= combat["samples"]
            and combat["sourcePulls"] <= available and pool["combatGates"] <= available * combat["maxMixed"]
            and pool["siteGates"] <= site_gate_limit(combat, available, armour)
            and pool["combatGates"] + pool["siteGates"] <= combat["voices"] * available,
            "Insufficient listener renders")
    closed, = probes(text, "Watch listenerShutdown ", "desk reserved regular stopped simulated")
    numbers(closed, ("desk", "reserved", "regular"))
    require(reuse and closed["desk"] < closed["reserved"] < closed["regular"] and
            closed["stopped"] == "True" and closed["simulated"] == "configuration-changed",
            "Missing slot reuse, priority or listener shutdown")
    return dict(requested="cuts", active=True, cuts=cuts, reusedSlots=sorted(reuse), shutdown=closed,
                simulated="callback-state-only", hardwareReset="untested", speakerOutput="untested")


def audio(text, defaults, *, trace=False):
    counts = "voices plays nearby full maxPlaying maxMixed signalPulls overlapPulls cues sitePlays"
    row, = probes(text, "Watch combatAudio ",
                  "requested started status reason rate channels pulls samples peak " + counts +
                  " trace isolated sourcePulls listenerPulls")
    counts += " sourcePulls listenerPulls"
    numbers(row, ("rate", "channels"), signed=True)
    numbers(row, ("pulls samples " + counts).split())
    peak = row["peak"] = float(row["peak"])
    status, reason = row["status"], row["reason"]
    require(isfinite(peak) and peak >= 0 and row["started"] in ("True", "False")
            and row["requested"] == ("offline" if defaults else "disabled")
            and defaults == (status != "disabled"), "Mismatched Watch audio request")
    require(trace or reason not in ("source-lifetime", "missing-retirement"), "Unexpected lifetime verdict")
    require(row["trace"] == str(trace) and (defaults or not trace), "Mismatched combat trace request")
    row["trace"] = trace
    started = row["started"] = row["started"] == "True"
    valid_format = min(row["rate"], row["channels"]) > 0
    require(row["cues"] <= row["plays"], "More witnessed cues than combat plays")
    layout_failure = status == "failed" and reason == "invalid-gate-layout"
    require(row["isolated"] == str(defaults and not layout_failure)
            and "OnAudioFilterRead callback of script WatchAudioGate was first attached" not in text,
            "Conflicting source and listener gates")
    row["isolated"] = row["isolated"] == "True"
    require(row["signalPulls"] <= min(row["sourcePulls"], row["listenerPulls"])
            and max(row["sourcePulls"], row["listenerPulls"]) <= row["pulls"],
            "Missing same-pull source or listener gate")
    # Evidence.Observe counts the intersection once per pull. The union
    # of source and listener pulls cannot exceed the total rendered.
    require(row["sourcePulls"] + row["listenerPulls"] - row["signalPulls"] <= row["pulls"],
            "Source and listener gates require more same-pull signals")
    if layout_failure:
        require(not started and not any(row[key] for key in ("rate channels pulls samples peak " + counts).split()),
                "Mixer started despite a conflicting gate")
    elif status in ("disabled", "unavailable"):
        quiet = ("pulls samples peak " + counts).split()
        if status == "disabled":
            require(reason == "fixed-control" and row["rate"] == row["channels"] == 0, "Invalid fixed audio")
        else:
            quiet.remove("voices")
            require(reason == ("renderer-declined" if valid_format else "no-output-format"),
                    "Missing offline renderer cause")
        require(not started and not any(row[key] for key in quiet), "Audio activity without an offline renderer")
    elif status == "failed":
        require(started and valid_format and reason in {
            "invalid-sample", "clipping", "no-voices", "no-samples", "silent-combat", "unbound-source",
            "configuration-changed", "render-failed", "stop-failed", "missing-listener-gate",
            "missing-source-gate", "missing-listener-signal", "source-lifetime", "missing-retirement"}, "Missing audio failure cause")
        if reason == "missing-listener-signal":
            require(row["sourcePulls"] > 0 and peak > 0 and not row["listenerPulls"],
                    "Inconsistent missing listener signal")
    else:
        slots = min(row["maxPlaying"], row["maxMixed"])
        single = row["signalPulls"] - row["overlapPulls"]
        require(started and valid_format and min(row["pulls"], row["samples"], row["voices"]) > 0
                and row["samples"] % row["channels"] == 0
                and row["overlapPulls"] <= row["signalPulls"] and row["listenerPulls"] <= row["samples"] // row["channels"]
                and (not row["sourcePulls"] or slots > 0) and (not row["listenerPulls"] or peak > 0)
                and max(row["maxPlaying"], row["maxMixed"]) <= min(row["voices"], row["plays"])
                and row["cues"] <= single + row["overlapPulls"] * slots
                and (not row["overlapPulls"] or min(slots, row["cues"]) >= 2),
                "Invalid offline audio counters")
        require(status == "signal" and reason == "none" and 0 < peak < 1
                and min(row["signalPulls"], row["cues"], slots) > 0 or
                status == "untested" and reason == "no-combat" and row["plays"] == row["signalPulls"] == 0 and peak < 1,
                "Unsubstantiated combat signal")
    pool = combat_pool(text, row)
    if pool:
        row["pool"] = pool
    row["cueKeys"] = combat_pulls(text, row)
    row["unwitnessedPlays"] = row["plays"] - row["cues"]
    row["overlap"] = status == "signal" and row["overlapPulls"] > 0
    row["overlapScope"] = "concurrent gated combat sources during a non-silent listener pull"
    row["individualMixContribution"] = "untested"
    row["evidence"] = feature_evidence.record(dict(
        target="offline-gated-combat-pull", capability="unknown", requested=row["requested"],
        environment="available" if started else "unavailable" if status == "unavailable" else "unknown",
        active="signal" if status == "signal" else "unknown", reason=reason),
        witness=("concurrent-source-and-listener-gates", "signal") if status == "signal" else None)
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


def scene_targets(text, size, *, temporal=False):
    """Read the tactical URP descriptor at startup and every resolution transition."""
    width, height = size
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
                and (abs(requested - scale) < 1e-6 or scale == 1 or temporal and scale == .5)
                and scene["format"] == "R16G16B16A16_SFloat"
                and all(0 < scene[key] <= extent and abs(scene[key] - extent * scale) <= (0 if temporal or scale == 1 else 1)
                        for key, extent in (("width", width), ("height", height))),
                "Invalid internal scene resolution or format")
        smaller = scene["width"] < width or scene["height"] < height
        scene["outcome"] = "reduced" if smaller else "retained-native" if requested < 1 else "native"
    return camera[0], scenes


def replay_scenes(text, size, *, folder=None, config=None):
    """Keep the output request separate from the observed URP scene transitions."""
    config = config or {}
    watch_experiment.check_experiment_size(config, size)
    temporal = config.get("arm") in ("temporal", "combined")
    adaptive = False
    if watch_experiment.requested_workload(config) is not None:
        _, settings = watch_experiment.local_profile(folder)
        watch_experiment.check_workload(config, settings, text)
        require(settings.get("dynamicResolution") in (0, 1) and
                all(settings.get(k) == v for k, v in config.get("local", {}).items()),
                "Conflicting replay device settings")
        adaptive = bool(settings["workload"] & 1 and settings["dynamicResolution"])
    _, scenes = scene_targets(text, size, temporal=temporal)
    if adaptive and any(scene["requested"] < 1 for scene in scenes):
        require({"cpuSteps", "gpuSteps", "thermalSteps", "qualityFloor"} <= settings.keys(),
                "Incomplete adaptive Watch settings")
        samples = adaptation(text, settings)["samples"]
        require(samples["maxGpu"] > 0 and all(scene["requested"] + 1e-6 >= settings["qualityFloor"]/100
                                              for scene in scenes), "Unverified GPU resolution reduction")
    else:
        # Only WatchMetal overrides pipeline scale inside the camera submission.
        # Its controller request remains 1 and it verifies every input and output.
        require(all(scene["requested"] == 1 and scene["scale"] == (.5 if temporal else 1)
                    for scene in scenes), "Unexpected fixed Watch replay scale")
    internal = list(dict.fromkeys((s["width"], s["height"]) for s in scenes))
    outcome = next(key for key in ("reduced", "retained-native", "native") if any(s["outcome"] == key for s in scenes))
    return dict(scenes=scenes, sceneResolution=dict(mode="temporal" if temporal else "adaptive" if adaptive else "fixed",
                                                   outcome=outcome, internal=[list(v) for v in internal]))


def observe(folder, args, fields):
    run, extras = launched(folder, args)
    text = read(folder / "unity.log").decode(errors="replace")
    # Require the player's independent check of the recorded interval even
    # when a retained case and invocation agree with one another.
    admission = [s for s in text.splitlines() if s.startswith(("Watch movement", "Watch validated"))]
    movement = {k: v for k, v in run["environment"].items()
                if k in ("CROSSING_WATCH_MOVEMENT", "CROSSING_WATCH_EXPECTED_MOVEMENT")}
    if args.workload and getattr(args, "movement", False):
        require(movement == {"CROSSING_WATCH_MOVEMENT": "1", "CROSSING_WATCH_EXPECTED_MOVEMENT": args.expected_movement}
                and len(admission) == 2 and admission[0] == f"Watch movement proof={args.expected_movement}"
                and admission[1].startswith("Watch validated "), "Missing, repeated or inconsistent Watch movement proof")
    else:
        require(not movement and not any(s.startswith("Watch movement") for s in admission),
                "Unexpected Watch movement controls or proof")
    defaults = args.configuration == "defaults"
    selected, differences, policy = profile(text, defaults)
    if args.workload:
        require("pairedDraws" not in fields and "requested" not in fields and "starts" not in fields and
                not any(line.startswith("Watch openings ") for line in text.splitlines()),
                "Staged workload claimed a paired opening")
    else:
        opening(text, fields, args.starts)
    phases = probes(text, "Watch device ", "phase configuration width height scale fps vsync high aa dynamic "
                    "profile input presentation capture settings locked")
    require([row["phase"] for row in phases] == ["start", "end"], "Missing or reordered device lifecycle")
    expected = dict(configuration=args.configuration, width=args.width, height=args.height,
                    profile="isolated", input="synthetic" if args.verify_live_issues else "none",
                    presentation="offscreen", capture="linearFP16")
    for row in phases:
        numbers(row, ("width", "height", "fps", "vsync"))
        row["scale"] = float(row["scale"])
        settings = settings_map(row["settings"])
        # Live commands accept no per-setting overrides. Replay experiments
        # bind those separately. Never credit an unrequested lock as a default.
        require(row["locked"] == "none" and settings == selected,
                "Unrequested local setting or lock in live Watch")
        require(0 < row["scale"] <= 1 and row["vsync"] == 0 and all(row[k] == v for k, v in expected.items())
                and row["fps"] == policy["target"]
                and row["high"] == str(settings["quality"] == 1)
                and row["aa"] == ("SubpixelMorphologicalAntiAliasing" if settings["quality"] else
                                  "FastApproximateAntialiasing")
                and row["dynamic"] == str(settings["dynamicResolution"] == 1),
                "Device configuration disagrees with the live request")
        row.update(settings=settings, locked=[])
    start, end = phases
    require(start["scale"] == 1 and fields.get("size") == f"{args.width}x{args.height}"
            and fields.get("target") == str(start["fps"])
            and fields.get("vSync") == str(start["vsync"]), "Player metadata changed or disagrees with device controls")
    camera, scenes = scene_targets(text, (args.width, args.height))
    require(end["scale"] == scenes[-1]["scale"], "Last device scale disagrees with the observed scene")
    samples = adaptation(text, settings)
    if not samples["adaptive"] or not settings["dynamicResolution"]:
        require(all(scene["requested"] == 1 for scene in scenes), "Unexpected resolution scaling")
    workers = run["environment"].get("MERIDIAN_JOB_WORKERS")
    runtime = watch_graphics.confirm(folder, args, text, run["backend"], workers)
    features = runtime["features"]
    require(features["hdrPresentation"]["requested"] == policy["hdr"], "HDR request changed")
    device = dict(start=start, end=end, scenes=scenes, camera=camera, workload=samples,
                  requestedWorkers=workers, combatAudio=audio(text, defaults, trace=CUE_TRACE in extras),
                  backend=run["backend"], overrides=extras)
    if CUE_TRACE in extras:
        # live_result has already matched the player's POV against the request.
        combat = device["combatAudio"]
        require(all(key[1] == int(fields["pov"]) for key in combat["cueKeys"])
                and all(row["seat"] == int(fields["pov"]) for row in combat.get("pool", {}).get("retirements", ())),
                "Combat cue belongs to a different listener")
    if extras.get(CUE_TRACE) == "cuts":
        device["listenerControl"] = listener_cuts(text, device["combatAudio"], int(fields["pov"]),
                                                   load(folder / "workload.json"))
    else:
        require(not any(line.startswith(("Watch listenerCut ", "Watch listenerShutdown ")) for line in text.splitlines()),
                "Unexpected listener controls")
    comparison = configuration(folder, args, run, text, runtime, device, differences)
    return device, comparison, features


# Use producer labels, never the numeric layout of Duel.ColumnUse.
ACTIVE_COLUMNS = frozenset("Due Spatial Movement Routing Knowledge Planning Reservations Impacts Publication".split())
ACTIVE_LISTS = frozenset(("Knowledge", "Reservations"))


def uses(value, mask, allowed):
    names = [] if value == "None" else value.split("|")
    require(len(set(names)) == len(names) == mask.bit_count() and set(names) <= allowed,
            "Unknown or inconsistent native use labels")
    return names


def native_actors(text, cycles):
    fields = ("worlds rows positionWrites vitalWrites allocations releases peakBytes liveBytes "
              "bitSets nativeLists appends columns writtenLists phaseCopyBytes")
    require(" attachedUses=" in text and " appendedUses=" in text,
            "Missing native actor use labels. Raw masks alone cannot prove activation.")
    actors = probes(text, "Watch native actors ", "playback " + fields + " attachedUses appendedUses")
    require(len(actors) == cycles+1, "Missing or repeated native actor lifetime")
    for cycle, row in enumerate(actors):
        numbers(row, fields.split())
        require(row["playback"] == "False" and row["worlds"] == 1 and row["liveBytes"] == 0
                and row["allocations"] == row["releases"] > 0 and row["peakBytes"] > 0,
                "Invalid or unretired live native storage")
        row.update(cycle=cycle, playback=False)
        row["attachedUses"] = uses(row["attachedUses"], row["columns"], ACTIVE_COLUMNS | {"Combat", "Threats"})
        lists = row["appendedUses"] = uses(row["appendedUses"], row["writtenLists"],
                                             ACTIVE_LISTS | {"Combat", "Planning", "Movement"})
        require(set(lists) <= set(row["attachedUses"]), "Native list write without attached storage")
        require(len(lists) <= min(row["nativeLists"], row["appends"]) and bool(lists) == bool(row["appends"]),
                "Unattributed native list writes")
    return actors


CANDIDATE_WORDS = "scalarWords vectorWords burstWords combatWords sightWords burstCombatWords burstSightWords"
CANDIDATE_BATCHES = "combatPairs sightPairs readCombat readSight burstPairs vectorPairs burstCalls burstLanes"
CANDIDATE_WIDTH = 32  # RidgeCandidateKernel.Width, one uint of candidate bits.


def _candidate_counts(row, fields):
    require(isinstance(row, dict) and all(type(row.get(key)) is int and row[key] >= 0 for key in fields.split()),
            "Missing or invalid candidate counters")


def _candidate_words(row, serial):
    _candidate_counts(row, CANDIDATE_WORDS)
    require(row.get("failed") is False and row.get("serial") is serial and row.get("ready") is (not serial)
            and row["vectorWords"] == 0 and (not serial or row["burstWords"] == 0)
            and row["burstSightWords"] <= row["sightWords"] and row["burstCombatWords"] <= row["combatWords"]
            and row["burstWords"] == row["burstSightWords"] + row["burstCombatWords"]
            and row["sightWords"] + row["combatWords"] == row["burstWords"] + row["scalarWords"],
            "Failed or inconsistent candidate dispatch")


def _candidate_batches(row):
    batch = row.get("batches")
    _candidate_counts(batch, CANDIDATE_BATCHES)
    serial = row["serial"]
    combat = row["combatWords" if serial else "burstCombatWords"]
    sight = row["sightWords" if serial else "burstSightWords"]
    pairs = batch["combatPairs"] + batch["sightPairs"]
    # A first-word hit can end the scan before the second result is read.
    require(batch["readCombat"] <= batch["combatPairs"] <= combat // 2
            and batch["readSight"] <= batch["sightPairs"] <= sight // 2
            and batch["vectorPairs"] == 0 and batch["burstPairs"] == (0 if serial else pairs)
            and batch["burstPairs"] <= batch["burstCalls"]
            and batch["burstCalls"] + batch["burstPairs"] == row["burstWords"]
            and 2 * row["burstWords"] <= batch["burstLanes"] <= CANDIDATE_WIDTH * row["burstWords"],
            "Inconsistent candidate batches")
    return batch


WINDOW_COUNTS = "calls rows burstCalls burstRows vectorRows scalarRows checkedRows"
WINDOW_VECTOR_WIDTH = 128 // 32  # Vector128<int>.Count


def _candidate_windows(window, serial, host):
    _candidate_counts(window, WINDOW_COUNTS)
    require(type(serial) is bool and type(host) is bool and window.get("serial") is serial
            and window.get("ready") is (not serial and not host) and window.get("failed") is False,
            "Wrong sight window execution mode")
    calls, rows = window["calls"], window["rows"]
    burst, vector, scalar = window["burstRows"], window["vectorRows"], window["scalarRows"]
    require(bool(calls) == bool(rows) and calls <= rows == burst + vector + scalar
            and burst % CANDIDATE_WIDTH == 0 and window["checkedRows"] == burst + vector
            and (not burst or window["ready"]) and (not vector or host and not serial)
            and vector % WINDOW_VECTOR_WIDTH == 0, "Inconsistent sight window counts")
    # A successful Burst call returns one or two whole words. Each
    # contiguous range can have at most one unpaired word.
    dispatches = window["burstCalls"]
    pairs = burst // CANDIDATE_WIDTH - dispatches
    require(0 <= pairs <= dispatches and dispatches - pairs <= calls,
            "Impossible sight window dispatches")
    # Each nonempty range has at most one short tail. Calls without
    # a full block consume at least one of those scalar rows.
    if window["ready"] or vector:
        width = WINDOW_VECTOR_WIDTH if host else CANDIDATE_WIDTH
        require(scalar <= (width - 1) * calls and calls <= scalar + dispatches + vector // width,
                "Impossible sight window tails")
    return window


def native_candidate_windows(text, serial, *, host=False):
    """Read one process total. A valid idle or scalar run proves no acceleration."""
    window, = probes(text, "Candidate windows ", "serial ready failed " + WINDOW_COUNTS)
    numbers(window, WINDOW_COUNTS.split())
    for key in ("serial", "ready", "failed"):
        require(window[key] in ("True", "False"), "Invalid sight window flag")
        window[key] = window[key] == "True"
    return _candidate_windows(window, serial, host)


def require_candidate_windows(native, *, expected_rows=None, paired=False):
    """Require live, verified Burst output independently of sight-mask consumption."""
    row = native.get("candidates")
    _candidate_words(row, False)
    _candidate_batches(row)
    window = _candidate_windows(row.get("windows"), False, False)
    require(window["burstRows"] > 0, "No compiled sight windows")
    if paired:
        require(window["burstRows"] > CANDIDATE_WIDTH * window["burstCalls"],
                "No paired sight window dispatch")
    if expected_rows is not None:
        require(type(expected_rows) is int and window["rows"] == expected_rows,
                "Sight window rows disagree with the requested ranges")


def native_candidates(text, serial):
    ready, = probes(text, "Candidate processor Burst ", "ready")
    row, = probes(text, "candidate ", "serial failed " + CANDIDATE_WORDS)
    numbers(row, CANDIDATE_WORDS.split())
    require(row["failed"] == "False" and row["serial"] == str(serial) and ready["ready"] == str(not serial),
            "Failed or inconsistent candidate dispatch")
    row.update(serial=serial, failed=False, ready=not serial)
    _candidate_words(row, serial)
    # Archived word-only traces still describe their original execution.
    if re.search(r"^Candidate batches\b", text, re.M):
        batch, = probes(text, "Candidate batches ", CANDIDATE_BATCHES)
        numbers(batch, CANDIDATE_BATCHES.split())
        row["batches"] = batch
        _candidate_batches(row)
    if re.search(r"^Candidate windows\b", text, re.M):
        require("batches" in row, "Missing candidate batches alongside sight windows")
        row["windows"] = native_candidate_windows(text, serial)
    return row


def require_candidate_batches(native, *, crossfire=False):
    """Require compiled pairs reaching the live ordered reader for each requested workload."""
    row = native.get("candidates")
    _candidate_words(row, False)
    batch = _candidate_batches(row)
    require(batch["readSight"] > 0, "No second compiled sight word consumed")
    if crossfire:
        require(batch["readCombat"] > 0, "No second compiled combat word consumed")


def native_projection(text, mode):
    work, = probes(text, "Watch projection streams ", "partitions merged pending primary reflection")
    numbers(work, ("partitions", "merged", "primary", "reflection"))
    require(work["pending"] == "False" and work["primary"] + work["reflection"] == work["partitions"]
            and work["reflection"] <= work["primary"] and (work["partitions"] or not work["merged"]),
            "Incomplete projection stream join")
    views = []
    if re.search(r"^PROJECTION ", text, re.M):
        views = probes(text, "PROJECTION ", "control checked primaryBurst mirror mirrorBurst")
    burst = mode == "1"
    for row in views:
        numbers(row, ("checked",))
        require(row["control"] == mode and row["checked"] > 0 and row["mirror"] in ("True", "False")
                and row["primaryBurst"] == str(burst) and row["mirrorBurst"] == str(burst and row["mirror"] == "True"),
                "Incorrect projection execution")
    require(bool(work["primary"]) == (burst and bool(views)) and
            bool(work["reflection"]) == (burst and any(v["mirror"] == "True" for v in views)),
            "Projection streams disagree with observed lenses")
    for row in views:
        for key in ("primaryBurst", "mirror", "mirrorBurst"):
            row[key] = row[key] == "True"
    return dict(streams=dict(work, pending=False), checks=views)


PREPARATION = ("batches blocks completed requested lanes threads peak smallest largest nested "
               "retries failures contended busyTicks elapsedTicks frequency")


def native_preparation(text, cycles):
    rows = probes(text, "preparation ", PREPARATION)
    require(len(rows) == cycles+1, "Missing or repeated preparation lifetime")
    for row in rows:
        numbers(row, row)
    return rows


DISPATCH_SITES = ("Other", "Windows", "Targets", "Survey", "Routes")


def native_dispatches(text, totals):
    """Reconcile joined counters before crediting any phase with concurrency."""
    profiles = {}
    for name in DISPATCH_SITES:
        rows = profiles[name] = probes(text, "dispatch " + name + " ", PREPARATION)
        require(len(rows) == len(totals), "Mismatched dispatch lifetimes")
        for row, total in zip(rows, totals):
            numbers(row, row)
            require(row["frequency"] == total["frequency"] > 0, "Dispatch clock mismatch")
            require(row["peak"] <= row["threads"] <= row["lanes"] <= row["requested"] <= row["blocks"]
                    and row["completed"] <= row["blocks"] and row["contended"] <= row["batches"]
                    and (row["batches"] > 0 or not any(v for k, v in row.items() if k != "frequency")),
                    "Impossible dispatch counters")
    for index, total in enumerate(totals):
        for key, value in total.items():
            if key != "frequency":
                require(sum(rows[index][key] for rows in profiles.values()) == value,
                        "Dispatch scopes disagree with the joined " + key)
    return profiles


def require_parallel_dispatch(native, name):
    """Only for a focused workload known to have eligible independent batches."""
    rows = native.get("dispatch", {}).get(name)
    require(rows and len(rows) == len(native.get("preparation", ())), "Missing dispatch evidence")
    for row in rows:
        require(row["peak"] > row["batches"] > 0 and row["blocks"] == row["completed"]
                and row["retries"] == row["failures"] == row["nested"] == 0
                and row["busyTicks"] > 0 and row["elapsedTicks"] > 0,
                "No successful overlapping first attempt for " + name)


def require_preparation(native):
    """Require first-attempt completion and overlap within each focused lifetime.

    Threads and peak are sums across independent joins. They cannot establish
    core count, hardware utilization, throughput or the speedup of a phase.
    """
    rows = native.get("preparation")
    require(rows and len(rows) == len(native.get("actors", ())) >= 2, "Missing preparation lifetimes")
    for row, actor in zip(rows, native["actors"]):
        require(set(row) == set(PREPARATION.split()) and all(type(n) is int and n >= 0 for n in row.values()),
                "Invalid preparation counters")
        require(row["failures"] == row["retries"] == row["nested"] == 0
                and row["blocks"] == row["completed"]
                and 0 < row["batches"] <= row["peak"] <= row["threads"] <= row["lanes"]
                <= row["requested"] <= row["blocks"]
                and row["batches"] <= row["smallest"] <= row["largest"] <= row["blocks"]
                and row["contended"] <= min(row["batches"], row["requested"] - row["lanes"])
                and bool(row["contended"]) == (row["requested"] != row["lanes"])
                and min(row["busyTicks"], row["elapsedTicks"], row["frequency"]) > 0,
                "Incomplete or inconsistent preparation")
        require(row["peak"] > row["batches"], "No overlapping preparation lanes")
        require({"Movement", "Planning"} <= set(actor["appendedUses"]), "Missing movement or planning work")


def native_traces(text, overrides, cycles):
    candidates = overrides.get("CROSSING_CANDIDATE_TRACE")
    projection = overrides.get("CROSSING_PROJECTION_CHECK")
    serial = overrides.get("CROSSING_CANDIDATE_SERIAL")
    require(candidates in (None, "0", "1") and serial in (None, "0", "1")
            and projection in (None, "0", "1", "managed"), "Unexpected native trace mode")
    result = {}
    if candidates == "1":
        result["candidates"] = native_candidates(text, serial == "1")
    else:
        require(not re.search(r"^(?:candidate |Candidate processor Burst |Candidate (?:batches|windows)\b)", text, re.M),
                "Unrequested candidate trace")
    if projection in ("1", "managed"):
        result["projection"] = native_projection(text, projection)
    else:
        require(not re.search(r"^PROJECTION ", text, re.M), "Unrequested projection trace")
    if result:
        result["actors"] = native_actors(text, cycles)
        if re.search(r"^preparation ", text, re.M):
            result["preparation"] = native_preparation(text, cycles)
            result["dispatch"] = native_dispatches(text, result["preparation"])
    return result


def require_activation(native, *, crossfire=False):
    """Qualify focused live coverage. Empty cohorts can be valid captures without proving execution."""
    require({"actors", "projection", "candidates"} <= native.keys() and len(native["actors"]) >= 2,
            "Missing native activation traces")
    for row in native["actors"]:  # warmup and every measured lifetime
        require(min(row[key] for key in ("rows", "positionWrites", "vitalWrites", "bitSets")) > 0
                and ACTIVE_COLUMNS <= set(row["attachedUses"]) and ACTIVE_LISTS <= set(row["appendedUses"]),
                "Insufficient native column or list activity")
        if crossfire:
            require("Combat" in row["attachedUses"] and "Combat" in row["appendedUses"],
                    "Missing crossfire list activity")
    work = native["projection"]["streams"]
    require(min(work["primary"], work["reflection"], work["merged"]) > 0, "Missing paired projection coverage")
    # Candidate counters are process totals. Directed damage is not auto-target evidence.
    require(native["candidates"]["burstSightWords"] > 0, "No compiled sight words")
    if crossfire:
        require(native["candidates"]["burstCombatWords"] > 0, "No compiled auto-combat words")


def diagnostic_run(args, backend, overrides):
    return bool(getattr(args,"live_desk",False) or getattr(args,"allocation_only",False) or
                overrides or args.verify_live_issues or not args.record or
                args.metal_walkers != "production" or backend != "IL2CPP" or
                args.graphics not in ("native", "build"))


def configuration(folder, args, run, text, runtime, device, differences):
    """Separate intentional controls from observed activation and unavailable evidence."""
    plants = watch_experiment.routed_plants(text)
    paths, _, _ = watch_experiment.check_paths(
        folder, dict(visibility="shared", wear="region", traces="mesh"), text)
    paths["plants"] = plants["path"]
    walkers = []
    previous = None
    upload = device["overrides"].get(watch_graphics.UPLOAD_KEY, watch_graphics.DEFAULT_UPLOAD)
    for cycle in range(args.cycles + 1):
        row = watch_graphics.witness(load(folder / f"walkers-{cycle}.json"), args.metal_walkers)
        if args.metal_walkers != "reference":
            storage = watch_graphics.residency(row, previous)
            require(not row["Frames"] or storage["UploadStrategy"] == upload.title(), "Walker upload mode mismatch")
            previous = row
        counts = {k: row[k] for k in ("Dispatches", "Commands", "Fallbacks")}
        require(all(type(n) is int and n >= 0 for n in counts.values()), "Invalid Metal walker counters")
        walkers.append(counts)
    active = device["start"]
    diagnostic = diagnostic_run(args, run["backend"], device["overrides"])
    flags = list(watch_graphics.MODES[args.graphics][0])
    declared = dict(local=differences, audio=device["combatAudio"]["requested"], input=active["input"],
                    resolution=[args.width, args.height], graphics=args.graphics, graphicsSwitches=flags,
                    workerLimit=device["requestedWorkers"], walkers=args.metal_walkers,
                    recording=args.record, overrides=device["overrides"])
    observed = dict(architecture=run["architecture"], backend=runtime["backend"], api="Metal",
                    graphics=runtime["graphics"], workers=runtime["workers"], paths=paths,
                    resolution=[active["width"], active["height"]], quality=active["settings"]["quality"],
                    high=active["high"] == "True", aa=active["aa"], profile=active["profile"],
                    hdrRequest=runtime["features"]["hdrPresentation"]["requested"],
                    targetFps=active["fps"], adaptive=device["workload"]["adaptive"],
                    memory=device["workload"]["memory"], audio=device["combatAudio"]["status"],
                    capture=active["capture"])
    unknown = ["presentation", "hdrPresentation", "panelRefresh", "speakerOutput", "physicalInput", "fullFrameGpuDuration"]
    if flags:
        unknown.append("unforcedGraphics")
    if not any(w["Dispatches"] for w in walkers):
        unknown.append("walkerDispatch")
    if device["combatAudio"]["status"] != "signal":
        unknown.append("offlineCombatSignal")
    if run["architecture"] == "unknown":
        unknown.append("architecture")
    executions = dict(**watch_experiment.execution(text, paths), walkerSnapshots=walkers,
                      plants=plants["viewerRows"], plantProbeRows=plants["probeRows"],
                      plantIndexedMain=plants["indexedMain"], plantIndexedMirror=plants["indexedMirror"],
                      plantPlans=plants["plans"])
    if not plants["viewerRows"]:
        unknown.append("plantSubmission")
    traces = native_traces(text, device["overrides"], args.cycles)
    if traces:
        executions["native"] = traces
    return dict(profile=args.configuration, scope="offscreen", diagnostic=diagnostic,
                declaredDifferences=declared, observed=observed, unknown=unknown,
                executions=executions)


def retained(folder, *, upload_comparison=False):
    import watch
    folder = folder.resolve(strict=True)
    raw = read(folder / "summary.json")
    require(read(folder / "summary.sha256") == (sha(raw) + "\n").encode(), "Changed Watch summary")
    saved = json.loads(raw, object_pairs_hook=unique)
    case = load(folder / "case.json")
    require(not case["replay"] and not case["dry_run"] and not case["verify_live_issues"]
            and case["record"] and case["metal_walkers"] == "production", "Expected recorded live Watch controls")
    args = argparse.Namespace(**case)
    fresh = watch.live_result(folder, args, saved["playerSha256"])
    require(canonical(fresh) == canonical(saved), "Retained Watch result disagrees with raw inputs")
    overrides = fresh["device"]["overrides"].keys()
    if upload_comparison:
        overrides = overrides - {watch_graphics.UPLOAD_KEY}
    require(not diagnostic_run(args, fresh["device"]["backend"], overrides), "Unexpected diagnostic in a clean comparison")
    return case, fresh


def compare(fixed, defaults):
    left, a = retained(fixed)
    right, b = retained(defaults)
    require(left["configuration"] == "fixed" and right["configuration"] == "defaults",
            "Supply the fixed result first, then defaults")
    def common(request):
        return {k: v for k, v in request.items() if k not in ("configuration", "output", "timeout", "workload")}
    require(common(left) == common(right) and bool(left["workload"]) == bool(right["workload"]) and
            a.get("workloadKind") == b.get("workloadKind") and
            a["playerSha256"] == b["playerSha256"] and a["harness"] == b["harness"]
            and a["player"] == b["player"] and a["device"]["requestedWorkers"] == b["device"]["requestedWorkers"]
            and feature_evidence.fixed(a["features"]) == feature_evidence.fixed(b["features"]),
            "Different Watch input, executable, host, workers or output mode")
    require(a["seats"] == b["seats"] and a.get("workload") == b.get("workload")
            and a.get("movement") == b.get("movement")
            and a.get("ordinary") == b.get("ordinary")
            and a.get("recordings") == b.get("recordings"), "Different simulation outcome")
    x, y = (result["configurationComparison"] for result in (a, b))
    def differences(left, right):
        require(left.keys() == right.keys(), "Changed Watch settings catalogue")
        return {key: dict(fixed=left[key], defaults=right[key]) for key in left if left[key] != right[key]}
    settings = differences(a["device"]["start"]["settings"], b["device"]["start"]["settings"])
    declared = x["declaredDifferences"]["local"]
    require(settings == {k: dict(fixed=v["selected"], defaults=v["default"]) for k, v in declared.items()},
            "Uncontrolled local settings difference")
    observed = differences(x["observed"], y["observed"])
    require(observed.keys() == {"audio", "adaptive", "memory"}, "Uncontrolled effective Watch configuration")
    comparison = dict(local=settings, observed=observed,
                      variableOutcomes=["sceneScale", "controllerSamples", "audioSignal", "executionCounts"])
    def report(result, folder):
        keys = ("device", "features", "cycles", "functional", "memory", "notes", "configurationComparison",
                "workloadKind", "movement", "activity")
        return dict({k: result[k] for k in keys if k in result}, summarySha256=sha(read(folder / "summary.json")))
    device = b["device"]
    counts = device["workload"]["samples"]
    sensors = {key: "sampled" if counts[key] else "unobserved"
               for key in ("cpu", "gpu", "thermal", "memory", "warning", "power")}
    coverage = dict(controllerFrames=counts["frames"], sensors=sensors,
                    reducedGenerations=[s["generation"] for s in device["scenes"] if s["outcome"] == "reduced"],
                    retainedNative=[s["generation"] for s in device["scenes"] if s["outcome"] == "retained-native"],
                    offlineCombat=device["combatAudio"]["status"], overlap=device["combatAudio"]["overlap"],
                    overlapScope=device["combatAudio"]["overlapScope"], physicalInput="untested",
                    timing="functional-only" if b.get("functional") else "offscreen")
    return dict(scope="offscreen", presentation="untested", speakerOutput="untested", inputs=common(left),
                defaultsCoverage=coverage, configurationComparison=comparison,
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
