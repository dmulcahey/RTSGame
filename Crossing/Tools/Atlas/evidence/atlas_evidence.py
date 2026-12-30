"""Private Atlas records. Run with --help. No engine or asset modification."""
from __future__ import annotations
import argparse
from collections import Counter
from datetime import datetime, timezone
import hashlib
import json
import math
from pathlib import Path
import os
import sys

INPUTS = "geometry transforms rig materials textures shaders lighting camera environment simulation rendering tool".split()
TEXT = "asset revision author faction purpose construction dimensions appearance movement dependencies integration acceptance uncertainty method".split()
CLASSES = "primary secondary tertiary contextual".split()
KINDS = "perspective proportion silhouette construction mechanical surface lighting rendering transfer lifecycle performance".split()
TIMES = "author render import compile wait review build".split()
STAGES = [f"G{i}" for i in range(7)]
DEFECT = ("id asset revision component stage observed_discrepancy expected_relationship suspected_cause "
          "proposed_correction cheapest_discriminating_test acceptance_criteria classification hypothesis falsifier").split()
STATUSES = ("pass","hold","unverified")


def require(ok, reason):
    if not ok:
        raise ValueError(reason)


def obj(pairs):
    result = {}
    for key, value in pairs:
        require(key not in result, f"duplicate key {key}")
        result[key] = value
    return result


def parse(raw):
    value = json.loads(raw, object_pairs_hook=obj)
    require(isinstance(value, dict), "expected a JSON object")
    return value


def digest(data):
    return hashlib.sha256(json.dumps(data, sort_keys=True, allow_nan=False).encode()).hexdigest()


def text(value):
    return isinstance(value, str) and bool(value.strip())


def fields(row, keys):
    require(isinstance(row, dict), "expected object")
    for key in keys:
        require(text(row.get(key)), f"missing text for {key}")


def strings(items, name, empty=False):
    require(isinstance(items, list) and (items or empty) and all(map(text, items))
            and len(set(items)) == len(items), f"invalid {name} list")
    return items


def init(folder, asset, revision):
    folder.mkdir(parents=True, exist_ok=True)
    contract = dict.fromkeys(TEXT, "")
    contract.update(asset=asset, revision=revision, references=[], protected_properties=[],
                    features=[dict(name="", **{"class":k}, inspection="", gameplay="") for k in CLASSES],
                    inputs={k:[] for k in INPUTS},
                    checks={"component":["geometry","transforms","camera"], "motion":["geometry","transforms","rig"],
                            "surface":["geometry","materials","textures","shaders","camera","lighting","rendering"],
                            "cost":INPUTS})
    defect = dict.fromkeys(DEFECT, "")
    defect.update(asset=asset, revision=revision, kind="defect", status="hold", reference="",
                  evidence=[], measurement="", protected_properties=[], affected_dependencies=[],
                  required_regression_checks=[])
    for name, data in [("contract",contract), ("defect-template",defect)]:
        with (folder / (name+".json")).open("x") as f:
            json.dump(data, f, indent=2)
            f.write("\n")


def hashes(root, paths):
    result = {}
    for name in strings(paths, "files"):
        h = hashlib.sha256()
        with (root/name).open("rb") as f:
            for block in iter(lambda: f.read(1024*1024), b""):
                h.update(block)
        require(h.digest() != hashlib.sha256().digest(), f"empty file {name}")
        result[name] = h.hexdigest()
    return result


def snapshot(root, c):
    fields(c, TEXT)
    strings(c["protected_properties"], "protected_properties", empty=True)
    require(isinstance(c["features"], list), "features must be a list")
    for feature in c["features"]:
        fields(feature, ("name","class","inspection","gameplay"))
    require({x["class"] for x in c["features"]} == set(CLASSES), "cover all feature classes")
    require(isinstance(c["checks"],dict) and c["checks"] and not {"complete_review","unity"}.intersection(c["checks"]), "reserve complete_review and unity")
    for key, deps in c["checks"].items():
        require(text(key) and set(strings(deps,key)) <= set(INPUTS), f"invalid dependencies for {key}")
    require(isinstance(c["inputs"],dict) and set(c["inputs"]) == set(INPUTS), "incomplete input categories")
    result = {"references": digest(hashes(root,c["references"])),
              "contract": digest({k:v for k,v in c.items() if k not in ("revision","inputs","checks")})}
    for key, paths in c["inputs"].items():
        if isinstance(paths,str):
            require(paths.startswith("N/A: ") and paths[5:].strip(), f"explain absent {key}")
            require(key not in ("geometry","camera","tool","rendering"), f"{key} is required")
            result[key] = digest(paths)
        else:
            result[key] = digest(hashes(root,paths))
    result["tool"] = digest([result["tool"],hashlib.sha256(Path(__file__).read_bytes()).hexdigest()])
    return result


def history(root):
    rows = []
    file = root/"history.jsonl"
    if file.exists():
        for i, line in enumerate(file.read_text().splitlines(),1):
            row = parse(line)
            require(row["previous"] == (rows[-1]["hash"] if rows else None)
                    and row["hash"] == digest({k:v for k,v in row.items() if k!="hash"}),
                    f"history mismatch at line {i}")
            rows.append(row)
    return rows


def tests(c):
    return {**c["checks"],"complete_review":INPUTS,"unity":INPUTS}


def fingerprint(c, name, inputs):
    keys = set(tests(c)[name]) | {"references","contract","tool"}
    if name in ("complete_review","unity"):
        return digest([c["checks"],c["revision"],inputs])
    return digest({k:inputs[k] for k in keys})


def run_files(folder, names):
    """Resolve exact evidence roles within a generated run or output folder."""
    files = []
    for name in names:
        relative = Path(name)
        require(relative.parts and not relative.is_absolute() and ".." not in relative.parts,
                f"invalid run evidence path {name}")
        path = folder/relative
        require(path.is_file() and path.resolve() == Path(os.path.abspath(path)) and path.stat().st_size > 0,
                f"missing, empty or linked run evidence {path}")
        files.append(path)
    return files


def event_proof(root, event):
    names = event["evidence"]
    if "run" in event:
        run = Path(event["run"])
        require(len(run.parts) == 2 and run.parts[0] == "runs" and run.name != "..",
                "invalid Atlas run directory")
        relative = [Path(name) for name in names]
        require(run/"report.json" in relative and all(p.is_relative_to(run) for p in relative),
                "unbound Atlas run evidence")
        run_files(root/run, [p.relative_to(run) for p in relative])
    return hashes(root, names)


def intact(root, row):
    try:
        return event_proof(root,row["event"]) == row["proof"]
    except (OSError,ValueError,KeyError,TypeError):
        return False


def plan(root,c,rows,inputs):
    states = dict.fromkeys(tests(c),"missing")
    last = {}
    defects = {}
    for row in rows:
        event = row["event"]
        kind = event["kind"]
        if kind == "defect":
            defects[event["id"]] = event
            for check in event["required_regression_checks"]:
                states[check] = "recheck"
            states["complete_review"] = states["unity"] = "recheck"
        if kind == "attempt":
            for check in defects[event["id"]]["required_regression_checks"]:
                states[check] = "recheck"
            states["complete_review"] = states["unity"] = "recheck"
        if kind == "resolution" and event["status"]=="pass" and intact(root,row):
            defects.pop(event["id"],None)
        if kind == "check" and event["check"] in states:
            key = event["check"]
            last[key] = row
            states[key] = event["status"]
            if key != "unity":
                states["unity"] = "recheck"
    for key,row in last.items():
        if states[key]=="pass" and (row["signature"] != fingerprint(c,key,inputs) or not intact(root,row)):
            states[key] = "stale"
    if defects or any(v!="pass" for k,v in states.items() if k!="unity"):
        states["unity"] = "blocked"
    changed = [k for k,v in inputs.items() if not rows or rows[-1]["inputs"].get(k)!=v]
    return dict(changed=changed, states=states, open_defects=list(defects),
                run=[k for k,v in states.items() if v!="pass"], reuse=[k for k,v in states.items() if v=="pass"],
                status="pass" if all(v=="pass" for v in states.values()) else "hold")


def complete_event(contract, event):
    """Reuse contract facts for a new rejection. Explicit claims still need validation."""
    if event["kind"] != "defect":
        return event
    return {"asset": contract["asset"], "revision": contract["revision"], "status": "hold",
            "protected_properties": list(contract["protected_properties"]), **event}


def validate(root,c,event,rows,inputs):
    kind = event["kind"]
    proof = {}
    if kind in ("check","defect","resolution"):
        require(event["status"] in STATUSES,"invalid status")
        proof = event_proof(root,event)
    if kind in ("check","resolution"):
        fields(event,("reviewer","note"))
        if kind=="resolution" or event["check"] in ("complete_review","unity"):
            require(event["reviewer"].strip().casefold()!=c["author"].strip().casefold(),"independent reviewer required")
    state = plan(root,c,rows,inputs)
    if kind=="check":
        name = event["check"]
        require(name in tests(c), "unknown check")
        if name=="unity" and event["status"]=="pass":
            require(state["states"]["unity"]!="blocked","unresolved defects or checks")
        return proof, fingerprint(c,name,inputs)
    if kind=="defect":
        fields(event,DEFECT)
        require(event["id"] not in [r["event"].get("id") for r in rows], "duplicate id")
        require(event["asset"]==c["asset"] and event["revision"]==c["revision"], "incorrect identity")
        require(event["classification"] in KINDS and event["stage"] in STAGES and event["status"]=="hold","invalid defect")
        require(set(strings(event["affected_dependencies"],"affected_dependencies")) <= set(INPUTS),"unknown input")
        require(set(strings(event["required_regression_checks"],"required_regression_checks")) <= set(c["checks"]),"unknown regression")
        require(set(strings(event["protected_properties"],"protected_properties",True)) <= set(c["protected_properties"]), "unknown protection")
    elif kind in ("resolution","attempt"):
        key = event["id"]
        require(key in state["open_defects"], "unknown or closed defect")
        defect = next(r["event"] for r in rows if r["event"].get("id")==key and r["event"]["kind"]=="defect")
        if kind=="resolution":
            if event["status"]=="pass":
                require(all(state["states"].get(k)=="pass" for k in defect["required_regression_checks"]), "missing regressions")
        else:
            fields(event,("hypothesis","method","test","prediction","falsifier","actual","change"))
            require(type(event["improved"]) is bool, "improved must be boolean")
            attempts = [r["event"] for r in rows if r["event"]["kind"]=="attempt" and r["event"]["id"]==key]
            same = lambda e: tuple(e[k].casefold().strip() for k in ("hypothesis","method","test"))
            if len(attempts)>=2 and all(not a["improved"] and same(a)==same(event) for a in attempts[-2:]):
                raise ValueError("change hypothesis, construction method or test after two misses")
            proof = hashes(root,event["evidence"])
    elif kind in ("time","start","stop"):
        if kind=="time":
            fields(event,("note",))
        else:
            fields(event,("id",))
            matched = [r for r in rows if r["event"]["kind"] in ("start","stop") and r["event"]["id"]==event["id"]]
            if kind=="start":
                require(not matched,"duplicate timer")
            else:
                require(len(matched)==1,"missing or closed timer")
                event["category"]=matched[0]["event"]["category"]
                event["seconds"]=(datetime.now(timezone.utc)-datetime.fromisoformat(matched[0]["utc"])).total_seconds()
        require(event["category"] in TIMES,"unknown time category")
        if kind!="start":
            require(type(event["seconds"]) in (int,float) and math.isfinite(event["seconds"]) and event["seconds"]>=0,"invalid seconds")
    else:
        raise ValueError("invalid event kind")
    return proof,None


def summary(rows):
    times, corrections, defects = Counter(), Counter(), {}
    builds, timers, reopened, integrated, duplicate = set(), set(), set(), [], 0
    first_review, accepted, first = None,None,None
    for row in rows:
        e = row["event"]
        kind = e["kind"]
        if first is None:
            first = datetime.fromisoformat(row["utc"])
        if kind == "start":
            timers.add(e["id"])
        if kind in ("time","stop"):
            if kind=="stop":
                timers.remove(e["id"])
            times[e["category"]] += e["seconds"]
            if e["category"]=="build":
                builds.add(e.get("build_id",e.get("id",row["hash"])))
            if e["category"]=="render" and e.get("duplicate"):
                duplicate += e["seconds"]
        if kind=="defect":
            defects[e["id"]] = e["component"]
            if e["stage"] in ("G5","G6"):
                integrated.append(e["id"])
            if e.get("reopened"):
                reopened.add(e["id"])
        if kind=="attempt":
            corrections[defects[e["id"]]]+=1
        if kind=="check" and e["check"]=="complete_review" and first_review is None:
            first_review = e["status"]=="pass"
        if kind=="check" and e["check"]=="unity":
            if e["status"]=="pass" and accepted is None:
                accepted = (datetime.fromisoformat(row["utc"])-first).total_seconds()
    elapsed = (datetime.now(timezone.utc)-first).total_seconds() if first else None
    return {"elapsed_since_first_record":elapsed,"seconds":dict(times),"unfinished_timers":sorted(timers),"build_ids":sorted(builds),
            "duplicate_render_seconds":duplicate if "render" in times else None,
            "corrections":dict(corrections),"integration_defects":integrated,
            "reopened":sorted(reopened),"first_complete_review_pass":first_review,"seconds_to_first_acceptance":accepted}


def run(args):
    folder = args.folder
    if args.command=="init":
        init(folder,args.asset,args.revision)
        return {"created":str(folder)}
    rows = history(folder)
    # A recipe or scoped signature cannot be checked as a plain contract.
    # Give read-only callers the same answer as the asset command. Scoped
    # writes must retain the caller's pinned revision and prerequisite checks.
    scoped = (any((folder/name).exists() for name in ("commands.json", "dependencies.json"))
              or any("content_revision" in row for row in rows))
    if scoped:
        require(args.command in ("plan", "summary", "snapshot"),
                "Scoped history. Use atlas verify or revisions.record_event with the planned revision.")
        if __package__:
            from . import revisions
        else:
            import revisions
        result = revisions.sync(folder, write=False)
        manifest = result.pop("manifest")
        if args.command=="snapshot":
            return manifest["inputs"]
    else:
        c = parse((folder/"contract.json").read_text())
        inputs = snapshot(folder,c)
        if args.command=="snapshot":
            return inputs
        require(all(r["asset"]==c["asset"] for r in rows),"asset changed")
        result = plan(folder,c,rows,inputs)
    if args.command=="plan":
        return result
    if args.command=="summary":
        measures = summary(rows)
        measures["accepted_seconds"] = measures["seconds_to_first_acceptance"] if result["status"]=="pass" else None
        return {**result,**measures}
    if args.command in ("record","propose"):
        event = parse(args.event.read_text())
        require(event["kind"] not in ("start","stop"),"use start/stop commands for timers")
        if args.command=="propose":
            require(event["kind"]=="attempt", "propose expects an attempt")
            event.update(actual="forecast",improved=False,evidence=c["references"])
    else:
        event = dict(kind=args.command,id=args.id)
        if args.command=="start":
            event["category"]=args.category
    event = complete_event(c, event)
    proof, signature = validate(folder,c,event,rows,inputs)
    if args.command=="propose":
        return {"proposal":"eligible","id":event["id"],"note":"No evidence recorded. Keep the prediction and record the measured outcome."}
    for flag in ("duplicate","reopened"):
        require(flag not in event or type(event[flag]) is bool, f"{flag} must be boolean")
    if "build_id" in event:
        fields(event,("build_id",))
    row = dict(asset=c["asset"],revision=c["revision"],utc=datetime.now(timezone.utc).isoformat(),
               inputs=inputs,signature=signature,event=event,proof=proof,
               previous=rows[-1]["hash"] if rows else None, reused=result["reuse"])
    row["hash"]=digest(row)
    # Acquire a writer slot without ever replacing the existing record.
    marker=folder/".recording"
    marker.touch(exist_ok=False)
    try:
        require(history(folder)==rows,"concurrent write, retry")
        with (folder/"history.jsonl").open("a") as f:
            f.write(json.dumps(row,sort_keys=True)+"\n")
    finally:
        marker.unlink()
    return {"recorded":row["hash"]}


def main():
    cli=argparse.ArgumentParser(description=__doc__)
    commands=cli.add_subparsers(dest="command",required=True)
    report=commands.add_parser("report")
    report.add_argument("folders",nargs="+",type=Path)
    for name,keys in {"init":["asset","revision"],"record":["event"],"propose":["event"],"start":["category","id"],
                      "stop":["id"],"snapshot":[],"plan":[],"summary":[]}.items():
        p=commands.add_parser(name)
        p.add_argument("folder",type=Path)
        for key in keys:
            p.add_argument(key,type=Path if key=="event" else str)
    args=cli.parse_args()
    try:
        if args.command=="report":
            cases = [run(argparse.Namespace(command="summary",folder=d)) for d in args.folders]
            ids = [history(d)[0]["asset"] for d in args.folders if history(d)]
            require(len(ids)==len(set(ids))==len(cases),"one nonempty history per asset required")
            n = sum(c["status"]=="pass" for c in cases)
            reviewed = [c["first_complete_review_pass"] for c in cases if c["first_complete_review_pass"] is not None]
            builds = {b for c in cases for b in c["build_ids"]}
            result = {"cases":dict(zip(ids,cases)), "accepted":n,"reviewed":len(reviewed),
                      "first_complete_review_pass_rate":sum(reviewed)/len(reviewed) if reviewed else None,
                      "builds_per_accepted_asset":len(builds)/n if n and all("build" in c["seconds"] for c in cases) else None}
        else:
            result=run(args)
    except (KeyError,TypeError,OSError,ValueError) as exc:
        print(json.dumps({"status":"hold","reason":str(exc)}),file=sys.stderr)
        return 2
    print(json.dumps(result,indent=2,sort_keys=True))
    return int(args.command=="plan" and result["status"]!="pass")


if __name__=="__main__":
    sys.exit(main())
