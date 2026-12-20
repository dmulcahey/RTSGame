"""Versioned, scoped checks over the Atlas evidence journal. See README.md."""
from datetime import datetime, timezone
from pathlib import Path
import hashlib
import json

if __package__:
    from . import atlas_evidence as e
else:
    import atlas_evidence as e

RESERVED = {"complete_review", "unity"}


ACTION_FILES = ("config","stage","camera","previous","effects","materials","regions",
                "assembly","controls","spec","trace","geometry","player","capture")
UNITY_RECIPES = ("playback", "inspection", "materials")
GROUP_CHECKER = Path(__file__).resolve().parents[4]/".agents/skills/crossing-playtest/scripts/check_groups.py"
ANALYZERS = {
    "effects": ("effects/verify.py",),
    "materials": ("inspection/verify.py", "inspection/check_workers.py", "regions/atlas_regions.py"),
    "assembly": ("inspection/assembly_check.py", "inspection/observations.py"),
}


def unity_groups(recipe):
    e.fields(recipe, ("groups",))
    labels = e.strings(recipe["groups"].split(","), "Unity groups")
    e.require(all(not any(c.isspace() for c in label) for label in labels),
              "unexpected whitespace in Unity groups")
    return labels


def check_capture(root, recipe, files):
    """Recheck an immutable Atlas run against its original journal, never a new pin."""
    run = Path(recipe["capture"])
    base = (root/run).resolve()
    e.require(base.parent.name == "runs" and base.parents[1].name == root.name,
              "expected a retained Atlas run for this asset")
    event = next((r for r in e.history(base.parents[1]) if r["hash"] == recipe["event"]), None)
    e.require(event and event["asset"] == root.name and event["event"].get("kind") == "check"
              and event["event"].get("status") == "pass",
              "missing successful capture event")
    actual = {str(Path("runs")/run.name/Path(k).relative_to(run)):v for k,v in files.items()
              if Path(k).is_relative_to(run)}
    e.require(actual and actual == event["proof"], "retained run differs from the original capture")


def _recipes(root,files,signatures):
    source = root/"commands.json"
    if not source.exists():
        return {}
    recipes = e.parse(source.read_text()).get("checks",{})
    e.require(isinstance(recipes,dict),"invalid action recipes")
    atlas = Path(__file__).resolve().parents[1]
    for name, recipe in recipes.items():
        e.require(name in signatures and name not in RESERVED, f"unknown or reserved action {name}")
        e.fields(recipe, ("type",))
        paths = [recipe[k] for k in ACTION_FILES if e.text(recipe.get(k))]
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
            paths.extend([str(GROUP_CHECKER), str(atlas/"atlas_cli.py")])
            for binding, scripts in ANALYZERS.items():
                if binding in recipe:
                    e.fields(recipe, (binding,))
                    paths.extend(str(atlas/script) for script in scripts)
            if "materials" in recipe:
                e.fields(recipe, ("regions",))
        if recipe['type'] in ('compare','preflight','inspection','materials','retained','frames','regions'):
            # A policy change also invalidates old receipts that predate this dependency.
            paths.extend(str(atlas / filename) for filename in ('mesh_policy.py', 'retired-figures.json'))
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
                e.require(item.is_file(),f"missing action input {path}")
                members.add(path)
        missing = sorted(members-files.keys())
        if missing:
            files.update(e.hashes(root,missing))
        if recipe["type"] == "retained":
            check_capture(root, recipe, files)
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
    return recipes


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
    recipes = _recipes(root,files,signatures)
    if recipes:
        manifest["recipes"] = recipes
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


def _run(folder,write,events=(),revision=None):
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
        pending.append(_row(c,rows+pending,inputs,event,proof,sig,current,plan["reuse"]))
        view, projected, plan, inputs = _view(root,rows+pending,manifest,signatures)
    if write and pending:
        marker = root/".recording"
        marker.touch(exist_ok=False)
        try:
            e.require(e.history(root)==rows,"concurrent write, retry")
            e.require(_scan(root)[1]==current,"input changed during snapshot")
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


def record_result(folder,check,status,evidence,note,revision=None,*,timing=None):
    """Technical execution only. Never accept an asset or close an artistic hold."""
    e.require(check not in RESERVED,"independent review required")
    events = [dict(kind="check",check=check,status=status,
        evidence=[str(p) for p in evidence],reviewer="atlas tool",note=note)]
    if timing is not None:
        # Keep the check and its accounting in one guarded journal append.
        e.require(timing.get("kind")=="time","expected timing event")
        events.append(timing)
    return _run(folder,True,events,revision)
