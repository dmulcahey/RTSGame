"""Strict, per-launch comparisons for disposable Watch players."""
import csv
import json
import feature_evidence
import re
from pathlib import Path

from workspace import unique
from watch_stops import (SIZE, canonical, check_experiment_size, integers, participant_limits, read,
                         readback_evidence, require, roster_size, sha, valid_hash)

# Provide only the factors under test. No arbitrary launch switches or paths.
VALUES = {
    "plants": ("reference", "resident", "brg", "silent", "drop", "indirect", "jobs", "compute"),
    "upload": ("setdata", "mapped"),
    "ground": ("reference", "detail", "mip1"),
    "reflection": ("reference", "packed"),
    "visibility": ("shared", "split"),
    "wear": ("region", "full"),
    "walkers": ("shared", "procedural"),
    "traces": ("line", "mesh", "particles", "graph"),
    "workload": ("fixed", "adaptive", "memory", "both"),
    "device": ("verify",),
    "issue": ("verify",),
    "readback": ("sync", "verify", "async"),
    "instrumentation": ("cpu", "metal"),
    "arm": ("native", "temporal", "interpolation", "combined"),
    "opaque": ("2x", "full"),
    "mask": ("off", "on"),
}
ENV = {"plants": "CROSSING_PLANT_DRAWS", "upload": "CROSSING_PLANT_UPLOAD",
       "visibility": "CROSSING_SPLIT_VISIBILITY", "wear": "CROSSING_FULL_WEAR",
       "walkers": "CROSSING_PROCEDURAL_WALKERS",
       "readback": "CROSSING_READBACK", "instrumentation": "F17_GPU",
       "arm": "CROSSING_METAL_ARM", "opaque": "CROSSING_METAL_OPAQUE", "mask": "CROSSING_METAL_MASK"}
METAL = {"arm", "opaque", "mask"}


def local_rows(local):
    # Only serialize canonical rows. The player's own catalogue owns bounds
    # and reports unknown keys. A manifest cannot inject flags or paths.
    require(isinstance(local, dict) and local and
            all(re.fullmatch(r"[A-Za-z][A-Za-z0-9]*", k) and type(v) is int and 0 <= v <= 2**31-1
                for k, v in local.items()), "Invalid local setting")
    return "".join(f"{k}={local[k]}\n" for k in sorted(local)).encode("ascii")


def local_profile(folder):
    profile = read(folder/"local-effective.txt")
    observed = {}
    for row in profile.decode("ascii").splitlines():
        key, sep, value = row.partition("=")
        require(sep and re.fullmatch(r"[A-Za-z][A-Za-z0-9]*", key) and key not in observed
                and value.isdecimal(), "Malformed local receipt")
        observed[key] = int(value)
    return profile, observed


def requested_workload(values):
    return (VALUES["workload"].index(values["workload"]) if "workload" in values
            else values.get("local", {}).get("workload"))


def check_workload(values, observed, text):
    mode = requested_workload(values)
    require(mode in range(len(VALUES["workload"])) and observed.get("workload") == mode,
            "Conflicting local workload")
    require(re.findall(r"^Ridge workload (.*)$", text, re.M) ==
            [f"adaptive={bool(mode & 1)} memory={bool(mode & 2)}"], "Missing or conflicting effective workload")


def decode(raw, *, timing=False):
    config = json.loads(raw, object_pairs_hook=unique)
    require(isinstance(config, dict) and type(config.get("version")) is int and config["version"] == 1,
            "Expected experiment version 1")
    values = {k: v for k, v in config.items() if k != "version"}
    require(values and all(k == "local" or k in VALUES and v in VALUES[k] for k, v in values.items()),
            "Unsupported or empty Watch experiment")
    if "local" in values:
        local_rows(values["local"])
        require("workload" not in values or "workload" not in values["local"],
                "Choose the workload in only one place")
    if "issue" in values:
        require(not timing and set(values) == {"issue"}, "Use a separate functional issue check")
    if METAL.intersection(values):
        require(set(values) == METAL, "Use the dedicated MetalFX player with arm, opaque and mask")
        require(values["mask"] == "off" or
                values["arm"] in ("temporal", "combined") and values["opaque"] == "full",
                "Reactive input requires a temporal arm and full-size opaque texture")
    require(("upload" in values) == (values.get("plants") in ("indirect", "jobs", "compute")),
            "Choose an upload method for indirect, jobs or compute only")
    if timing:
        require(values.get("plants") not in ("silent", "drop"), "Use a functional BRG control")
        require(values.setdefault("readback", "sync") == "sync", "Separate capture trials from timing")
        require("device" not in values, "Separate Admin checks from timing")
        require("arm" not in values, "Use a functional graphics reservation for MetalFX")
    return values


def launch_settings(raw, resource, size):
    values = decode(raw, timing=resource == "measure")
    check_experiment_size(values, size)
    if "arm" in values:
        require(resource == "gpu", "Use a functional graphics reservation for MetalFX")
    if "instrumentation" in values:
        require(resource == "measure", "Instrumentation requires the isolated timing launcher")
    return values


def prepare(command, environment, folder, resource, size=SIZE):
    raw = read(Path(environment.pop("CROSSING_EXPERIMENT")))
    values = launch_settings(raw, resource, size)
    require(not set(environment).intersection(ENV.values()), "Experiment conflicts with inherited factors")
    for k, v in values.items():
        if k in ENV:
            indexed = k in ("visibility", "wear", "instrumentation", "walkers")
            environment[ENV[k]] = str(VALUES[k].index(v)) if indexed else v
    if values.get("reflection") == "packed":
        command.append("-river-packed-hdr")
    if values.get("ground") in ("detail", "mip1"):
        command.append("-valley-parcel-" + values["ground"])
    traces = values.get("traces")
    if traces == "line":
        command.append("-ridgeLineTracers")
    elif traces in ("graph", "particles"):
        command.append("-ridgeTrace" + traces.capitalize())
    if "workload" in values:
        command.extend(["-ridge-workload", values["workload"]])
    if "issue" in values:
        issue_stop(folder)
        command.append("-ridge-verify-issue")
    if "device" in values:
        command.append("-ridge-verify-device")
    if "local" in values:
        source = folder/"local-request.txt"
        with source.open("xb") as f:
            f.write(local_rows(values["local"]))
        command.extend(["-ridge-local-settings", str(source.resolve())])
    with (folder/"experiment.json").open("xb") as f:
        f.write(raw)
    return raw


def readback_matches(folder, text, mode):
    try:
        return readback_evidence(folder, text)["mode"] == mode
    except (KeyError, TypeError, ValueError):
        return False


def issue_stop(folder):
    plan = json.loads(read(folder/"sequence.json"), object_pairs_hook=unique)
    shots = plan["shots"]
    _, maximum = participant_limits()
    count = roster_size(plan["seats"], plan.get("paired")) if "seats" in plan else maximum
    require(plan.get("staged", False) is False and shots
            and all(type(s.get("generation", 0)) is int and not s.get("generation") for s in shots)
            and type(shots[-1]["pov"]) is int and 0 <= shots[-1]["pov"] < count,
            "Issue verification requires a played seat replay without rematches")
    return shots[-1]


def preflight_issue(folder, replay, source, known):
    # MatchLibrary.Describe saves the archive at EndTick *after* all inputs.
    # A camera stop before a same-tick concession has no winner yet.
    issue_stop(folder)

    def ending(receipt):
        original = receipt.get("original", {})
        if "cursor" not in receipt or not integers(original, ("EndTick", "InputCount")):
            return None
        cursor = receipt["cursor"]
        tick, count = original["EndTick"], original["InputCount"]
        if (cursor["tick"], cursor["applied"]) != (tick, count):
            return None
        seen = receipt.get("observations", {})
        require(cursor["sourceSha256"] == source and cursor["last"] == count
                and original.get("Staged") is False and original.get("arena") == "Ridge"
                and type(original.get("Solo")) is bool and integers(seen, ("Tick", "Winner"))
                and seen["Tick"] == tick and seen["Winner"] >= -1
                and valid_hash(receipt.get("fingerprint")) and valid_hash(original.get("FinalFingerprint"))
                and receipt["fingerprint"].lower() == original["FinalFingerprint"].lower(),
                "Inconsistent issue replay ending")
        return original["Solo"], seen["Winner"], tick, count, receipt["fingerprint"].lower()

    request = json.loads(read(folder/"request.json"), object_pairs_hook=unique)
    endings = {end for shot in request["shots"] if (end := ending(shot["cursor"])) is not None}
    if known is not None and source in known:
        endings.add(known[source])
    if not endings:
        # A raw cursor or earlier stop cannot answer this. Use the ordinary
        # scheduled replay before reserving a player, retaining its receipt.
        import positions
        out = folder/"issue-source"
        positions.run_batch([], out, [dict(key="end", args=["replay", replay])])
        endings.add(ending(positions.output(out, "end")))
    require(len(endings) == 1 and None not in endings, "Missing or conflicting issue replay ending")
    end = endings.pop()
    solo, winner, *_ = end
    require(solo or winner >= 0, "Issue verification needs a solo or finished multiplayer recording")
    if known is not None:
        known[source] = end


def issue_reader():
    import positions
    return sha(read(Path(positions.__file__)))


def issue_pin(folder, text):
    # Bind both real exports, including the copy re-encoded by the player.
    # The recording container can differ from the input at a partial cursor.
    from positions import issue_flight, issue_opening
    lines = re.findall(r"^Issue panel verified (.*)$", text, re.M)
    match = len(lines) == 1 and re.fullmatch(
        r"tick=(\d+) applied=(\d+) viewer=(0|[1-9]\d*) capture=([a-f0-9]{32}) test=([a-f0-9]{32}) refused=unavailable",
        lines[0])
    require(match and match[4] != match[5], "Missing or conflicting issue panel evidence")
    last = issue_stop(folder)
    frame = json.loads(read(folder/"frames.jsonl").splitlines()[-1], object_pairs_hook=unique)
    cursor = tuple(map(int, match.groups()[:3]))
    count = roster_size(frame.get("seats"), frame.get("paired"))
    require(frame["name"] == last["name"] and frame["audience"] is False and cursor[2] < count and all(
        integers(row, ("tick", "applied", "pov")) and
        (row["tick"], row["applied"], row["pov"]) == cursor for row in (last, frame)),
        "Issue panel changed the displayed cursor")
    base = folder/"home"/"RidgeIssues"
    require(not base.parent.is_symlink() and not base.is_symlink() and
            {p.name for p in base.iterdir()} == {match[4], match[5]}, "Unexpected issue exports")
    result = {}
    for id_, test, description in ((match[4], "None", "Watch issue capture"),
                                   (match[5], "Actor", "Watch actor test")):
        bundle = base/id_
        expected = {"issue.json", "match.rcm"} | ({"steps.json"} if test == "Actor" else set())
        require(not bundle.is_symlink() and {p.name for p in bundle.iterdir()} == expected,
                "Unexpected issue files")
        files = {k: read(bundle/k) for k in expected}
        pins = {k: sha(data) for k, data in files.items()}
        note = json.loads(files["issue.json"], object_pairs_hook=unique)
        steps = json.loads(files["steps.json"], object_pairs_hook=unique) if test == "Actor" else None
        issue_opening(note, steps)
        issue_flight(note)
        require([c["id"] for c in note["contacts"]] == frame["contacts"] and
                [c["seat"] for c in note["contacts"]] == frame["owners"] and
                all(c["seat"] < count for c in note["contacts"]),
                "Issue contacts differ from the displayed report")
        events = [e["serial"] for e in note["events"]]
        displayed = set(frame["events"])
        require(note["eventSerial"] == frame["serial"] and events == sorted(set(events)) and
                all(type(e) is int and e in displayed for e in events),
                "Issue exposed events outside the displayed report")
        if steps is not None:
            require(len(steps["steps"]) == 1 and not note.get("flight"), "Unexpected actor test contents")
        require(note["replay"] is True and note["description"] == description and note["expectation"] == test
                and (note["tick"], note["applied"], note["viewer"]) == cursor
                and (test != "Actor" or not last["actor"] or last["actor"] == note["inspected"])
                and note["finalFingerprint"].lower() == frame["authority"].lower()
                and note["sourceSha256"] == pins["match.rcm"], "Unverified issue export")
        result[id_] = pins
    return result


def execution(text, factors):
    """Completed draws for a previously checked launch. Never attribute a total to one shot."""
    counts = {}
    for key, pattern in {
        "plants": r"^Ridge plant submissions indexed=(\d+) direct=(\d+) probes=\d+$",
        "walkers": r"^Ridge walker pose \w+ class=1 instances=(\d+)$",
    }.items():
        if key not in factors:
            continue
        if key == "plants" and factors[key] == "brg":
            pattern = r"^Plant BRG groups=.* commands=(\d+) emitted=\d+ original=0 fallback=0$"
        elif key == "plants" and factors[key] in ("indirect", "jobs", "compute"):
            pattern = r"^Plant draws .* draws=(\d+) poses=\d+ .*fallback=0 busy=0$"
        elif factors[key] in ("silent", "drop"):
            counts[key] = 0
            continue
        matches = list(re.finditer(pattern, text, re.M))
        if len(matches) == 1:
            counts[key] = sum(map(int, matches[0].groups()))
    return counts


def proof(folder, raw, text, *, timing=False, exports=None):
    """Validate actual production branches. Never label a fallback as the requested path."""
    values = decode(raw, timing=timing)
    require(read(folder/"experiment.json") == raw, "Experiment changed during capture")
    return check_paths(folder, values, text, exports=exports)


def check_paths(folder, values, text, *, exports=None):
    """Check branches shared by live and replay launches after validating the request."""
    found = {}

    def check(key, ok):
        if not ok and execution(text, values).get(key) == 0:
            raise feature_evidence.InvalidExperiment("inconclusive",
                f"Missing effective {key} evidence for {values[key]}: zero executions")
        require(ok, f"Missing or conflicting effective {key} evidence for {values[key]}")
        found[key] = values[key]

    def only(key, pattern, expected):
        if key in values:
            check(key, set(re.findall(pattern, text, re.M)) == {expected})

    if "arm" in values:
        events = [json.loads(r, object_pairs_hook=unique)
                  for r in read(folder/"metal/evidence.jsonl").splitlines()]
        on = values["mask"] == "on"
        import watch_metal
        require(events and events[0]["reset"] is True, "Missing temporal reset")
        watch_metal.check_history(events)
        for key in ("arm", "opaque"):
            check(key, all(row[key] == values[key] for row in events))
        check("mask", all(row["requested"] is row["produced"] is row["contextMask"] is on for row in events))
    if "instrumentation" in values:
        info = json.loads(read(folder/"gpu-info.json"), object_pairs_hook=unique)
        if values["instrumentation"] == "cpu":
            check("instrumentation", info["api"] == "Metal" and info["plugin"] == "disabled")
        else:
            import watch_graphics
            check("instrumentation", info["api"] == "Metal" and info["plugin"] == "IUnityGraphicsMetalV2")
            markers = csv.DictReader(read(folder/"metal.csv").decode("utf-8-sig").splitlines())
            completed = sum(1 for _ in watch_graphics._markers(markers, controlled=False))
            if not completed:
                raise feature_evidence.InvalidExperiment("inconclusive", "No completed Metal events")
            check("instrumentation", type(info["events"]) is int and info["events"] == completed)
    if "plants" in values:
        path = values["plants"]
        if path in ("reference", "resident", "brg", "silent", "drop"):
            # Count completed contexts and camera callbacks, not just an enabled
            # setting. The drop control must also change a matched camera image.
            only("plants", r"^Ridge plant path (\w+)$", path)
            rows = re.findall(r"^Ridge plant submissions indexed=(\d+) direct=(\d+) probes=\d+$", text, re.M)
            check("plants", len(rows) == 1)
            indexed, direct = map(int, rows[0])
            if path in ("reference", "resident"):
                good, bad = (direct, indexed) if path == "reference" else (indexed, direct)
                check("plants", good > 0 and bad == 0 and "Plant BRG groups=" not in text)
            else:
                groups = re.findall(
                    r"^Plant BRG groups=(\d+) released=(\d+) uploadBytes=(\d+) rows=(\d+) "
                    r"contexts=(\d+) cameras=(\d+) candidates=(\d+) commands=(\d+) emitted=(\d+) original=(\d+) fallback=(\d+)$",
                    text, re.M)
                check("plants", len(groups) == 1)
                created, released, uploaded, selected, contexts, cameras, visible, commands, emitted, original, fallback = map(int, groups[0])
                check("plants", created >= released and min(created, uploaded, selected, contexts, visible) > 0
                      and cameras >= contexts and direct == fallback == 0 and indexed >= original
                      and original == (selected if path == "silent" else 0)
                      and (0 < commands <= emitted == visible if path == "brg" else commands == emitted == 0)
                      and re.findall(r"^Plant completion .* errors=(\d+) ", text, re.M) == ["0"])
        else:
            rows = re.findall(r"^Plant draws (\w+) mapped=(\w+) draws=(\d+) poses=(\d+) .*fallback=(\d+) busy=(\d+)$", text, re.M)
            check("plants", len(rows) == 1 and rows[0][0].lower() == values["plants"]
                  and int(rows[0][2]) > 0 and int(rows[0][3]) > 0 and rows[0][4:] == ("0","0"))
            check("upload", rows[0][1] == str(values["upload"] == "mapped"))
    only("wear", r"^Ridge ground wear (.+)$", "full updates" if values.get("wear") == "full" else "region copies")
    if "walkers" in values:
        draws = re.findall(r"^Ridge walker pose (.*)$", text, re.M)
        check("walkers", len(draws) == 1 and
              re.fullmatch(values["walkers"] + r" class=1 instances=[1-9][0-9]*", draws[0]))
    only("visibility", r"^Ridge visibility (.+)$", "shared RG16" if values.get("visibility") == "shared" else "separate RGBA32 overlay")
    only("reflection", r"^RIVER TARGET .* packed=(\w+) format=", str(values.get("reflection") == "packed"))
    if "ground" in values:
        mip = "Ground mip 1 " in text
        detail = "Public ground detail only" in text
        composed = "Public ground submitted " in text
        check("ground", {"detail": detail and not composed, "mip1": mip and composed and not detail,
                         "reference": composed and not mip and not detail}[values["ground"]])
    profile, observed = None, {}
    if "device" in values or "local" in values or "workload" in values:
        profile, observed = local_profile(folder)
        if requested_workload(values) is not None:
            check_workload(values, observed, text)
        if "workload" in values:
            found["workload"] = values["workload"]
    if "device" in values:
        check("device", observed and re.findall(r"^Device panel verified (\d+) fields$", text, re.M)
              == [str(len(observed))])
    if "local" in values:
        # Require one exact value for every requested key, even on a retry.
        require(read(folder/"local-request.txt") == local_rows(values["local"]), "Changed local input")
        check("local", all(observed.get(k) == v for k, v in values["local"].items()))
    else:
        request = folder/"local-request.txt"
        require(not request.exists() and not request.is_symlink(), "Unbound local input")
    if "traces" in values:
        v = values["traces"]
        only("traces", r"^Ridge trace mesh (\w+)$", str(v != "line"))
        alternative = set(re.findall(r"^Ridge trace alternative (\w+)$", text, re.M))
        check("traces", "Requested trace alternative unavailable" not in text and
              alternative == ({"RidgeTrace"+v.capitalize()} if v in ("particles","graph") else set()))
    if "issue" in values:
        files = issue_pin(folder, text)
        check("issue", files)
        if exports is not None:
            exports.update(files)
    if "readback" in values:
        check("readback", readback_matches(folder, text, values["readback"]))
    require(found == values, "Unobserved experiment factor")
    return found, profile, observed


def confirm(folder, raw, *, timing=False):
    log = read(folder/"unity.log")
    exports = {}
    factors, _, _ = proof(folder, raw, log.decode(errors="replace"), timing=timing, exports=exports)
    receipt = dict(experiment=sha(raw), log=sha(log), observed=factors)
    if exports:
        receipt["issueFiles"] = exports
        receipt["issueReader"] = issue_reader()
    if timing:
        receipt["timing"] = True
    with (folder/"effective.json").open("xb") as f:
        f.write(canonical(receipt))


def binding(folder, manifest):
    """Reconstruct the capture pin and comparison inputs from the same observations."""
    request, receipt = folder/"experiment.json", folder/"effective.json"
    if manifest is None:
        # Ordinary Watch sequences also write local-effective.txt.
        require(not any(p.exists() or p.is_symlink() for p in (request, receipt, folder/"local-request.txt")),
                "Unbound Watch experiment")
        return None
    config, raw, log = read(request), read(receipt), read(folder/"unity.log")
    effective = json.loads(raw, object_pairs_hook=unique)
    timing = isinstance(effective, dict) and effective.get("timing") is True
    fields = {"experiment", "log", "observed"} | ({"timing"} if timing else set())
    if "issue" in decode(config, timing=timing):
        fields.update(("issueFiles", "issueReader"))
    require(isinstance(effective, dict) and set(effective) == fields
            and effective["experiment"] == manifest == sha(config) and effective["log"] == sha(log),
            "Unverified Watch experiment")
    exports = {}
    factors, profile, settings = proof(folder, config, log.decode(errors="replace"), timing=timing, exports=exports)
    require(effective.get("issueFiles", {}) == exports, "Changed issue export")
    if exports:
        require(effective["issueReader"] == issue_reader(), "Changed issue reader")
    require(canonical(effective["observed"]) == canonical(factors), "Changed effective experiment")
    actual = factors.copy()
    if profile is not None:
        actual["profile"] = sha(profile)
    pin = dict(proof=sha(raw), observed=sha(canonical(actual)))
    # A declared local override may vary between arms. Other settings must agree.
    fixed = {k: v for k, v in settings.items() if k not in factors.get("local", {})
             and not (k == "workload" and k in factors)}
    return dict(effective=pin, factors=factors, fixed=sha(canonical(fixed)) if profile is not None else None)


def retained(folder, batch, result):
    """Validate a sealed row, or distinguish self-consistency from an original pin."""
    if batch is None:
        request = folder/"experiment.json"
        manifest = sha(read(request)) if request.exists() or request.is_symlink() else None
    else:
        manifest = batch.get("experiment")
    claim = binding(folder, manifest)
    pinned = batch is not None and batch["complete"]
    if pinned or (result is not None and "effective" in result):
        require(result.get("effective") == (claim and claim["effective"]),
                f"{folder.name} changed Watch experiment")
    if claim:
        return dict(pinned=pinned, observed=claim["effective"]["observed"],
                    factors=claim["factors"], fixed=claim["fixed"])
