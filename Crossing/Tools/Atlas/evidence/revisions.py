"""Versioned, scoped checks over the Atlas evidence journal. See README.md."""
from datetime import datetime, timezone
from pathlib import Path
import ast
import hashlib
import json
import os

if __package__:
    from . import atlas_evidence as e
else:
    import atlas_evidence as e

RESERVED = {"complete_review", "unity"}


ACTION_FILES = ("config","stage","camera","effects","materials","regions",
                "assembly","controls","spec","trace","geometry","player")
UNITY_RECIPES = ("playback", "inspection", "materials")
ROOT = Path(__file__).resolve().parents[4]
GROUP_CHECKER = ROOT/".agents/skills/crossing-playtest/scripts/check_groups.py"
ANALYZERS = {
    "effects": ("effects/verify.py",),
    "materials": ("inspection/verify.py", "inspection/check_workers.py", "regions/atlas_regions.py"),
    "assembly": ("inspection/assembly_check.py", "inspection/observations.py"),
}

# Operational dependencies of atlas_cli.jobs, in addition to the author's
# stage, tools and files. Paths are relative to Crossing/Tools for dispatch.
COMPARE = tuple("KitTransfer/Blender/atlas_"+name+".py" for name in (
    "compare","render","metrics","view","components","component_report"))
PREFLIGHT = "KitTransfer/Blender/atlas_preflight.py"
STAGE = "KitTransfer/Blender/atlas_stage.py"
LOD_READER = "lod.py"
OBSERVATIONS = "Atlas/inspection/observations.py"
REGIONS = "Atlas/regions/atlas_regions.py"
MESH_POLICY = ("Atlas/mesh_policy.py","Atlas/retired-figures.json")


def adapter_inputs(recipe):
    kind = recipe["type"]
    tools = ROOT/"Crossing/Tools"
    yield from (tools/name for name in ("Atlas/atlas_cli.py","Atlas/evidence/revisions.py",
        "Atlas/evidence/atlas_evidence.py","KitTransfer/Blender/background.py","toolchain.py",
        "dependencies/requirements.txt"))
    if kind in ("compare","preflight",*UNITY_RECIPES):
        yield Path(os.environ.get("ATLAS_WRAPPER", ROOT/"benchmark/run-comparison.sh")).resolve(strict=True)
    if kind in ("compare","preflight","inspection","materials","retained","frames","motion","regions") or any(
            binding in recipe for binding in ("assembly","materials")):
        yield from (tools/name for name in MESH_POLICY)
    if kind in ("compare","preflight") or kind == "bounds" and "geometry" in recipe:
        yield tools/LOD_READER
        yield ROOT/"Crossing/Assets/Resources/RidgeLod.json"
    if kind in ("compare","preflight"):
        yield tools/PREFLIGHT
        yield tools/STAGE
        yield from (tools/name for name in (COMPARE if kind == "compare" else ("Atlas/preflight.py",)))
    elif kind in ("frames","motion"):
        yield tools/OBSERVATIONS
    elif kind == "regions":
        yield tools/REGIONS
    elif kind == "bounds" and "geometry" in recipe:
        yield tools/"Atlas/motion/heavy_bounds.py"
        yield tools/"KitTransfer/Blender/vertex_channels.py"
        # Importing the rig probe executes its checks. Read its declared inputs
        # without running the probe or maintaining a second list of rig sources.
        probe = tools/"KitTransfer/Blender/heavy_motion.py"
        declarations = [node.value for node in ast.parse(probe.read_bytes()).body
                        if isinstance(node,ast.Assign) and any(isinstance(t,ast.Name) and t.id=="INPUTS"
                                                               for t in node.targets)]
        e.require(len(declarations)==1,"missing or ambiguous rig inputs")
        inputs = e.strings(list(ast.literal_eval(declarations[0])),"rig inputs")
        e.require(str(probe.relative_to(ROOT)) in inputs and all(name.startswith("Crossing/")
                  and ".." not in Path(name).parts for name in inputs),"unbound rig probe")
        yield from (ROOT/name for name in inputs)
    elif kind == "bounds":
        yield tools/"Atlas/motion/envelope.py"


def indirect_inputs(root, recipe, declared):
    """Follow secondary data reads in the compare, frame and region adapters."""
    def media(path, base):
        # An image label in a generated trace cannot authorize a read outside
        # that capture. External files must already be declared by the author.
        item = path.resolve()
        e.require(not path.is_symlink() and (item.is_relative_to(base) or item in declared),
                  f"undeclared or linked adapter input {path}")
        return item

    kind = recipe["type"]
    if kind in ("frames","motion") and "trace" in recipe:
        trace = (root/recipe["trace"]).resolve(strict=True)
        # observations.trajectories requires the submitted instance inventory.
        # Its log/geometry mode has no sibling. Frame plans are optional.
        if kind == "motion" and trace.suffix == ".jsonl":
            yield trace.with_name("atlas-submissions.jsonl")
        elif kind == "frames" and ".jsonl" in trace.suffixes:
            plan = trace.with_name("atlas-plan.json")
            if plan.exists():
                yield plan
    if kind not in ("compare","regions") or "config" not in recipe:
        return
    path = (root/recipe["config"]).resolve(strict=True)
    config = e.parse(path.read_text())
    if kind == "compare":
        yield media(ROOT/config["plate"],root.resolve())
        if "previous" in recipe:
            previous = root/recipe["previous"]
            names = ["config.json", "camera.json"]
            if config.get("components"):
                finish = previous/"finish.png"
                names.append("finish.png" if finish.exists() or finish.is_symlink() else "clay.png")
            yield from e.run_files(previous, names)
        return
    if "trace" in recipe:
        path = (root/recipe["trace"]).resolve(strict=True)
        prefix = {"fixed":"close-","gameplay":"play-"}[config["coverage"]]
        with path.open() as stream:
            for line in stream:
                frame = e.parse(line)
                if frame["asset"]==config["asset"] and frame["name"].startswith(prefix):
                    yield media(path.parent/frame["image"],path.parent)
                    yield media(path.parent/frame["absent"],path.parent)
    else:
        for frame in config["frames"].values():
            for name in ("image","silhouette","absent"):
                if name in frame:
                    yield media(path.parent/frame[name],path.parent)


def unity_groups(recipe):
    e.fields(recipe, ("groups",))
    labels = e.strings(recipe["groups"].split(","), "Unity groups")
    e.require(all(not any(c.isspace() for c in label) for label in labels),
              "unexpected whitespace in Unity groups")
    return labels


def capture_evidence(root, recipe):
    """The driver and each analyzer's actual capture-side inputs."""
    names = {"metal.log"}
    if "assembly" in recipe:
        names.update(("atlas-plan.json", "atlas-frames.jsonl", "atlas-motion.jsonl",
                      "atlas-submissions.jsonl"))
        for case in e.parse((root/recipe["assembly"]).read_text())["cases"]:
            label = case["asset"]+"-"+case["name"]
            names.update((label+".png", label+"-absent.png"))
        if "controls" in recipe:
            for control in json.loads((root/recipe["controls"]).read_text()):
                names.add(control["baseline"])
                for label in control["labels"]:
                    names.update((label+".png", label+"-absent.png"))
    if "materials" in recipe:
        for case in e.parse((root/recipe["materials"]).read_text())["cases"]:
            prefix = case["view"]+"-inspect-"
            names.update((prefix+"baseline.jpg", prefix+case["name"]+".jpg"))
    if "effects" in recipe:
        names.add("native.csv")
        for index, case in enumerate(e.parse((root/recipe["effects"]).read_text())["samples"]):
            for replay in range(2):
                names.update(f"fx-{case['surface']}-{index}-{replay}-{tick}.jpg" for tick in case["capture"])
            if case["surface"] != "water":
                names.update("patrol1"+suffix+".jpg" for suffix in
                             ("before", "0", "-noChips", "-restored", "-quiet", "-recovered"))
    return sorted(names)


def check_capture(root, recipe):
    """Verify the capture bytes this claim consumes against the original journal."""
    run = root/recipe["capture"]
    base = run.resolve(strict=True)
    e.require(base == Path(os.path.abspath(run)) and base.parent.name == "runs"
              and base.parents[1].name == root.name, "expected an owned retained Atlas run for this asset")
    archive = base.parents[1]
    event = next((r for r in e.history(archive) if r["hash"] == recipe["event"]), None)
    e.require(event and event["asset"] == root.name and event["event"].get("kind") == "check"
              and event["event"].get("status") == "pass",
              "missing successful capture event")
    inputs = e.run_files(base/"output", capture_evidence(root, recipe))
    relative = [str(path.relative_to(archive)) for path in inputs]
    proof = event["proof"]
    e.require(all(name in proof for name in relative), "retained capture has unbound analyzer inputs")
    actual = e.hashes(archive, relative)
    e.require(all(proof[name] == sha for name, sha in actual.items()),
              "retained run differs from the original capture")
    return {str(Path(recipe["capture"])/path.relative_to(base)): actual[name]
            for path,name in zip(inputs,relative)}


def _recipes(root,files,signatures):
    source = root/"commands.json"
    if not source.exists():
        return {}, {}
    recipes = e.parse(source.read_text()).get("checks",{})
    e.require(isinstance(recipes,dict),"invalid action recipes")
    atlas = ROOT/"Crossing/Tools/Atlas"
    known = {(root/name).resolve():name for name in files}
    stage_inputs = {}
    for name, recipe in recipes.items():
        e.require(name in signatures and name not in RESERVED, f"unknown or reserved action {name}")
        e.fields(recipe, ("type",))
        code = {}
        if recipe["type"] in ("compare", "preflight"):
            e.fields(recipe, ("stage",))
            dependencies = e.strings(recipe.get("stage_code", []), "stage_code", empty=True)
            e.require(all(Path(path).suffix == ".py" for path in dependencies),
                      "expected Python stage code dependencies")
            for path in [recipe["stage"], *dependencies]:
                item = root/path
                e.require(item.is_file() and not item.is_symlink(),
                          f"missing or linked action input {path}")
                physical = os.path.abspath(item)
                e.require(str(item.resolve(strict=True)) == physical, f"linked Atlas stage code {path}")
                e.require(physical not in code, f"duplicate Atlas stage code {path}")
                code[physical] = path
        paths = [recipe[k] for k in ACTION_FILES if e.text(recipe.get(k))]
        paths.extend(code.values())
        if recipe["type"] in (*UNITY_RECIPES, "retained"):
            unity_groups(recipe)
            if recipe["type"] == "retained":
                e.fields(recipe, ("capture", "event"))
                e.require("player" not in recipe and any(e.text(recipe.get(k)) for k in ANALYZERS),
                          "expected only retained capture and analyzer")
            else:
                e.require("capture" not in recipe, "use retained for offline capture checks")
                e.fields(recipe, ("player",))
                e.require((root/recipe["player"]).is_file(), "missing player executable")
            # A receipt from the old subset check cannot satisfy the exact inventory.
            paths.append(str(GROUP_CHECKER))
            for binding, scripts in ANALYZERS.items():
                if binding in recipe:
                    e.fields(recipe, (binding,))
                    paths.extend(str(atlas/script) for script in scripts)
            if "materials" in recipe:
                e.fields(recipe, ("regions",))
        for key in ("files","tools"):
            paths.extend(e.strings(recipe.get(key,[]),key,empty=True))
        members = set()
        for path in paths:
            item = root/path
            if item.is_dir():
                e.require(not item.is_symlink(),f"linked input folder {path}")
                children = set()
                for child in item.rglob("*"):
                    e.require(not child.is_symlink(),f"linked input {child}")
                    if child.is_dir():
                        continue
                    e.require(child.is_file(),f"invalid input {child}")
                    key = str(Path(path)/child.relative_to(item))
                    if not child.stat().st_size:
                        files[key] = hashlib.sha256().hexdigest()
                    children.add(key)
                e.require(children,f"empty input folder {path}")
                members.update(children)
            else:
                e.require(item.is_file() and not item.is_symlink(),f"missing or linked action input {path}")
                members.add(path)
        if recipe["type"] == "retained":
            capture = check_capture(root, recipe)
            files.update(capture)
            members.update(capture)
        declared = known | {(root/name).resolve():name for name in members}
        for item in (*adapter_inputs(recipe), *indirect_inputs(root,recipe,declared)):
            e.require(item.is_file() and not item.is_symlink(),f"missing or linked adapter input {item}")
            members.add(declared.get(item,str(item)))
        missing = sorted(members-files.keys())
        if missing:
            files.update(e.hashes(root,missing))
        if code:
            policy = ROOT/"Crossing/Tools"/LOD_READER
            code.setdefault(str(policy), declared.get(policy, str(policy)))
            stage_inputs[name] = {path: files[key] for path, key in code.items()}
        signatures[name] = e.digest([signatures[name],recipe,{k:files[k] for k in members}])

    # Fold the exact transitive prerequisites into each dependent signature.
    # Do not perturb existing recipes without edges.
    finished = set()
    def visit(name, trail):
        e.require(name in recipes, f"unknown prerequisite {name}")
        e.require(name not in trail, f"cyclic prerequisite {name}")
        if name in finished:
            return
        deps = e.strings(recipes[name].get("requires",[]),"requires",empty=True)
        if deps:
            for dep in deps:
                visit(dep,trail+[name])
            signatures[name] = e.digest([signatures[name],{d:signatures[d] for d in deps}])
        finished.add(name)

    for key in recipes:
        visit(key,[])
    return recipes, stage_inputs


def _scan(root):
    contract = e.parse((root/"contract.json").read_text())
    path = root/"dependencies.json"
    scope = e.parse(path.read_text()) if path.exists() else {}
    e.require(set(scope) <= {"resources","checks"}, "unknown dependency field")
    resources, overrides = scope.get("resources", {}), scope.get("checks", {})
    e.require(isinstance(resources,dict) and isinstance(overrides,dict), "expected dependency objects")
    inputs = e.snapshot(root,contract)
    files = {}
    groups = {}
    for key, paths in {**contract["inputs"], "references":contract["references"]}.items():
        if isinstance(paths,list):
            groups[key] = e.hashes(root,paths)
            files.update(groups[key])
    e.require(not set(resources).intersection(inputs), "resource shadows built-in input")
    for name, paths in resources.items():
        e.require(e.text(name), "empty resource name")
        e.strings(paths,name)
        missing = [p for p in paths if p not in files]
        if missing:
            files.update(e.hashes(root,missing))
        groups[name] = {p:files[p] for p in paths}
    scoped = {k:e.digest(groups[k]) for k in resources}
    values = {**inputs, **scoped}
    signatures = {k:e.fingerprint(contract,k,inputs) for k in e.tests(contract)}
    for key, deps in overrides.items():
        e.require(e.text(key) and key not in RESERVED,"invalid override")
        keys = set(e.strings(deps,key)) | {"references","contract"}
        e.require(keys <= values.keys(),f"unknown inputs for {key}: {sorted(keys-values.keys())}")
        signatures[key] = e.digest({"scoped-v1":{k:values[k] for k in keys}})
    # Preserve exact input membership and old definitions, including retired paths.
    manifest = dict(contract=contract,dependencies=scope,files=files,inputs=values)
    recipes, stage_inputs = _recipes(root,files,signatures)
    if recipes:
        manifest["recipes"] = recipes
    if stage_inputs:
        manifest["stage_inputs"] = stage_inputs
    revision = e.digest(manifest)
    if scope or recipes:
        for key in RESERVED:
            signatures[key] = e.digest([revision, key])
    return manifest,revision,signatures


def _view(root,rows,manifest,signatures):
    """Use the existing planner for integrity, regressions and independent gates.

    Legacy signatures are never narrowed retroactively. Only exact signature
    matches are projected into the legacy planner's comparison space.
    """
    c = manifest["contract"]
    inputs = {k:v for k,v in manifest["inputs"].items() if k not in manifest["dependencies"].get("resources",{})}
    checks = {**c["checks"], **manifest["dependencies"].get("checks",{})}
    view = {**c, "checks":checks}
    projected = []
    expected = {}
    for row in rows:
        event = row["event"]
        if event["kind"] == "check" and event["check"] in signatures:
            key = event["check"]
            if key not in expected:
                # e.fingerprint requires every named input to be present.
                expected[key] = e.fingerprint(view,key,manifest["inputs"])
            signature = expected[key] if row["signature"]==signatures[key] else None
            row = {**row, "signature":signature}
        projected.append(row)
    plan = e.plan(root,view,projected,manifest["inputs"])
    # A missing or tampered prerequisite cannot justify reusing its consumers.
    # Keep the prior receipts so exact restoration can restore their validity.
    states = plan["states"]
    recipes = manifest.get("recipes",{})
    blocked = False
    while True:
        invalid = {k for k,job in recipes.items() if states[k]=="pass"
                   and any(states[d]!="pass" for d in job.get("requires",[]))}
        if not invalid:
            break
        blocked = True
        for key in invalid:
            states[key] = "blocked"
    if blocked:
        plan["run"] = [k for k in states if states[k]!="pass"]
        plan["reuse"] = [k for k in states if states[k]=="pass"]
    return view, projected, plan, inputs


def _row(c, rows, inputs, event, proof, signature, revision, reuse):
    row = dict(asset=c["asset"],revision=c["revision"],content_revision=revision,
               utc=datetime.now(timezone.utc).isoformat(),inputs=inputs,
               signature=signature,event=event,proof=proof,
               previous=rows[-1]["hash"] if rows else None,reused=reuse)
    row["hash"] = e.digest(row)
    return row


def _run(folder,write,events=(),revision=None,*,expected_proof=None):
    root = Path(folder)
    rows = e.history(root)
    manifest, current, signatures = _scan(root)
    c = manifest["contract"]
    e.require(all(r["asset"]==c["asset"] for r in rows),"asset changed")
    e.require(revision is None or current==revision,"input revision changed during execution")
    prev = next((r for r in reversed(rows) if r["event"]["kind"]=="revision"),None)
    prior = prev["event"]["manifest"] if prev else {}
    previous = prior.get("files",{})
    files = manifest["files"]
    changed_files = sorted(k for k in files.keys()|previous.keys() if files.get(k)!=previous.get(k))
    prior_values = prior.get("inputs",{})
    values = manifest["inputs"]
    changed = sorted(k for k in values.keys()|prior_values.keys() if values.get(k)!=prior_values.get(k))
    view, projected, plan, inputs = _view(root,rows,manifest,signatures)
    pending = []
    worker_row = None
    if not prev or prev["content_revision"]!=current:
        update = dict(kind="revision",manifest=manifest,changed=changed,changed_files=changed_files,
                      run=plan["run"],reuse=plan["reuse"],open_defects=plan["open_defects"])
        pending.append(_row(c,rows,inputs,update,{},None,current,plan["reuse"]))
    for event in events:
        event = e.complete_event(view, event)
        e.require(event["kind"] in ("check","attempt","resolution","defect","time"),"unsupported event")
        if event["kind"]=="check" and event["status"]=="pass":
            recipe = manifest.get("recipes",{}).get(event["check"],{})
            for dep in recipe.get("requires",[]):
                e.require(dep in plan["reuse"], f"unverified prerequisite {dep}")
        if event["kind"]=="resolution" and event["status"]=="pass":
            issue = next((r["event"] for r in rows if r["event"]["kind"]=="defect"
                          and r["event"]["id"]==event["id"]),None)
            e.require(issue and set(issue["required_regression_checks"])<=set(plan["reuse"]),
                      "missing regressions")
        proof,_ = e.validate(root,view,event,projected,values)
        sig = signatures[event["check"]] if event["kind"]=="check" else None
        row = _row(c,rows+pending,inputs,event,proof,sig,current,plan["reuse"])
        if expected_proof is not None and event["kind"]=="check":
            e.require(proof==expected_proof,"Atlas worker evidence changed before recording")
            worker_row = row
        pending.append(row)
        view, projected, plan, inputs = _view(root,rows+pending,manifest,signatures)
    if write and pending:
        marker = root/".recording"
        marker.touch(exist_ok=False)
        try:
            e.require(e.history(root)==rows,"concurrent write, retry")
            e.require(_scan(root)[1]==current,"input changed during snapshot")
            if worker_row is not None:
                e.require(e.intact(root,worker_row),"Atlas worker evidence changed before recording")
            with (root/"history.jsonl").open("a") as f:
                f.write("".join(json.dumps(r,sort_keys=True,allow_nan=False)+"\n" for r in pending))
        finally:
            marker.unlink()
    return dict(plan,asset=c["asset"],label=c["revision"],revision=current,
                manifest=manifest,changed_files=changed_files,changed=changed,
                recorded=[r["hash"] for r in pending] if write else [])


def sync(folder,write=True):
    """Append a new immutable manifest only when the content revision changes."""
    return _run(folder,write)


def record_event(folder,event,revision=None):
    """Submit a documented human verdict, defect, attempt or timing measurement."""
    return _run(folder,True,(event,),revision)


def record_result(folder,check,status,evidence,note,revision=None,*,timing=None,run=None,expected_proof=None):
    """Record technical execution, including the worker's exact bytes for an Atlas run."""
    e.require(check not in RESERVED,"independent review required")
    e.require((run is None)==(expected_proof is None),"Atlas run requires worker evidence")
    events = [dict(kind="check",check=check,status=status,
        evidence=[str(p) for p in evidence],reviewer="atlas tool",note=note)]
    if run is not None:
        events[0]["run"] = str(run)
    if timing is not None:
        # Keep the check and its accounting in one guarded journal append.
        e.require(timing.get("kind")=="time","expected timing event")
        events.append(timing)
    return _run(folder,True,events,revision,expected_proof=expected_proof)
