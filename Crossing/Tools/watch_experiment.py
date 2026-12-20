"""Strict, per-launch comparisons for disposable Watch players."""
import hashlib
import json
import re
from pathlib import Path

from workspace import unique
from watch_stops import canonical, read, require

# Provide only the factors under test. No arbitrary launch switches or paths.
VALUES = {
    "plants": ("reference", "indirect", "jobs", "compute"),
    "upload": ("setdata", "mapped"),
    "ground": ("reference", "detail", "mip1"),
    "reflection": ("reference", "packed"),
    "visibility": ("shared", "split"),
    "wear": ("region", "full"),
    "traces": ("line", "mesh", "particles", "graph"),
    "workload": ("fixed", "adaptive", "memory", "both"),
    "device": ("verify",),
    "readback": ("sync", "verify", "async"),
    "instrumentation": ("cpu", "metal"),
    "arm": ("native", "temporal", "interpolation", "combined"),
    "opaque": ("2x", "full"),
    "mask": ("off", "on"),
}
ENV = {"plants": "CROSSING_PLANT_DRAWS", "upload": "CROSSING_PLANT_UPLOAD",
       "visibility": "CROSSING_SPLIT_VISIBILITY", "wear": "CROSSING_FULL_WEAR",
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


def decode(raw):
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
    if METAL.intersection(values):
        require(set(values) == METAL, "Use the dedicated MetalFX player with arm, opaque and mask")
        require(values["mask"] == "off" or
                values["arm"] in ("temporal", "combined") and values["opaque"] == "full",
                "Reactive input requires a temporal arm and full-size opaque texture")
    require(("upload" in values) == (values.get("plants", "reference") != "reference"),
            "Choose an upload method for indirect, jobs or compute only")
    return values


def prepare(command, environment, folder, resource):
    raw = read(Path(environment.pop("CROSSING_EXPERIMENT")))
    values = decode(raw)
    require(not set(environment).intersection(ENV.values()), "Experiment conflicts with inherited factors")
    if "arm" in values:
        require(resource == "gpu", "Use a functional graphics reservation for MetalFX")
    if "instrumentation" in values:
        require(resource == "measure", "Instrumentation requires the isolated timing launcher")
    if resource == "measure":
        require(values.get("readback", "sync") == "sync", "Separate capture trials from timing")
        require("device" not in values, "Separate Admin checks from timing")
    for k, v in values.items():
        if k in ENV:
            environment[ENV[k]] = str(VALUES[k].index(v)) if k in ("visibility", "wear", "instrumentation") else v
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


def proof(folder, raw, text):
    """Validate actual production branches. Never label a fallback as the requested path."""
    values = decode(raw)
    require(read(folder/"experiment.json") == raw, "Experiment changed during capture")
    found = {}

    def check(key, ok):
        require(ok, f"Missing or conflicting effective {key} evidence for {values[key]}")
        found[key] = values[key]

    def only(key, pattern, expected):
        if key in values:
            check(key, set(re.findall(pattern, text, re.M)) == {expected})

    if "arm" in values:
        events = [json.loads(r, object_pairs_hook=unique)
                  for r in read(folder/"metal/evidence.jsonl").splitlines()]
        on = values["mask"] == "on"
        require(events and events[0]["reset"] is True, "Missing temporal reset")
        for key in ("arm", "opaque"):
            check(key, all(row[key] == values[key] for row in events))
        check("mask", all(row["requested"] is row["produced"] is row["contextMask"] is on for row in events))
    if "instrumentation" in values:
        info = json.loads(read(folder/"gpu-info.json"), object_pairs_hook=unique)
        check("instrumentation", info["api"] == "Metal" and
              (info["plugin"] == "disabled" if values["instrumentation"] == "cpu"
               else info["plugin"] != "disabled" and bool(read(folder/"metal.csv").strip())))
    if "plants" in values:
        if values["plants"] == "reference":
            only("plants", r"^Ridge plant path (\w+)$", "reference")
        else:
            rows = re.findall(r"^Plant draws (\w+) mapped=(\w+) draws=(\d+) poses=(\d+) .*fallback=(\d+) busy=(\d+)$", text, re.M)
            check("plants", len(rows) == 1 and rows[0][0].lower() == values["plants"]
                  and int(rows[0][2]) > 0 and int(rows[0][3]) > 0 and rows[0][4:] == ("0","0"))
            check("upload", rows[0][1] == str(values["upload"] == "mapped"))
    only("wear", r"^Ridge ground wear (.+)$", "full updates" if values.get("wear") == "full" else "region copies")
    only("visibility", r"^Ridge visibility (.+)$", "shared RG16" if values.get("visibility") == "shared" else "separate RGBA32 overlay")
    only("reflection", r"^RIVER TARGET .* packed=(\w+) format=", str(values.get("reflection") == "packed"))
    if "ground" in values:
        mip = "Ground mip 1 " in text
        detail = "Public ground detail only" in text
        composed = "Public ground submitted " in text
        check("ground", {"detail": detail and not composed, "mip1": mip and composed and not detail,
                         "reference": composed and not mip and not detail}[values["ground"]])
    if "workload" in values:
        v = values["workload"]
        only("workload", r"^Ridge workload (.+)$",
             f"adaptive={v in ('adaptive','both')} memory={v in ('memory','both')}")
    if "device" in values:
        rows = read(folder/"local-effective.txt").splitlines()
        check("device", bool(rows) and re.findall(r"^Device panel verified (\d+) fields$", text, re.M)
              == [str(len(rows))])
    if "local" in values:
        # Require one exact value for every requested key, even on a retry.
        require(read(folder/"local-request.txt") == local_rows(values["local"]), "Changed local input")
        observed = {}
        for row in read(folder/"local-effective.txt").decode("ascii").splitlines():
            key, sep, value = row.partition("=")
            require(sep and key not in observed and value.isdecimal(), "Malformed local receipt")
            observed[key] = int(value)
        check("local", all(observed.get(k) == v for k, v in values["local"].items()))
    if "traces" in values:
        v = values["traces"]
        only("traces", r"^Ridge trace mesh (\w+)$", str(v != "line"))
        alternative = set(re.findall(r"^Ridge trace alternative (\w+)$", text, re.M))
        check("traces", "Requested trace alternative unavailable" not in text and
              alternative == ({"RidgeTrace"+v.capitalize()} if v in ("particles","graph") else set()))
    if "readback" in values:
        v = values["readback"]
        only("readback", r"^Ridge readback (\w+)$", v)
        audit = folder/"readback.jsonl"
        if v == "sync":
            check("readback", not audit.exists())
        else:
            rows = [json.loads(line) for line in read(audit).splitlines()]
            frames = [json.loads(line) for line in read(folder/"frames.jsonl").splitlines()]
            check("readback", rows and [r["name"] for r in rows] == [f["name"] for f in frames]
                  and all(r["mode"] == v and r["frame"] == f["frame"] and r["frameSha256"] == f["frameSha256"]
                          for r, f in zip(rows, frames)))
    require(found == values, "Unobserved experiment factor")
    return found


def confirm(folder, raw):
    log = read(folder/"unity.log")
    observed = proof(folder, raw, log.decode(errors="replace"))
    receipt = dict(experiment=hashlib.sha256(raw).hexdigest(), log=hashlib.sha256(log).hexdigest(),
                   observed=observed)
    with (folder/"effective.json").open("xb") as f:
        f.write(canonical(receipt))
