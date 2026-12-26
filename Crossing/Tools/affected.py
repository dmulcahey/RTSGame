"""Map declared repository changes to existing checks. Never infer a passing player run."""
import json
import os
from pathlib import Path
import platform
import shutil
import sys

import scenario
from scenario import PROJECT, digest, runner
import workspace

GUIDE_EXTENSIONS = {".md", ".markdown", ".mdx", ".mdown", ".mkd", ".mdwn", ".mkdn", ".mdtxt", ".rmd", ".qmd"}


def owner(path):
    # Narrow only exact owners. In particular, shared protocol, rules, build
    # files and unclassified include files always require the entire inventory.
    if path in ("Assets/Core/FormationSlots.cs", "Assets/Core/RidgeFormation.cs",
                "Assets/Client/FormationView.cs", "Assets/Client/RidgeOrders.cs",
                "Tests/FormationChecks.cs", "Tests/ArmyMoveChecks.cs"):
        return "formation"
    if path in ("Assets/Client/RidgeSight.cs", "Assets/Client/RidgeShroud.cs",
                "Assets/Link/ReportChanges.cs", "Assets/Valley/Resources/Valley/RidgeShroud.shader",
                "Tests/RidgeKnowledgeChecks.cs", "Tests/WatchParity.cs"):
        return "sight"
    if path in ("Assets/Walkers/Resources/CrossingWalker.shader", "Assets/Walkers/Resources/WalkerPose.hlsl",
                "Assets/Walkers/Resources/WalkerSurface.hlsl"):
        return "walker"
    if path in ("Assets/Valley/Resources/Valley/ValleyRiver.shader",
                "Assets/Valley/Resources/Valley/RidgeReflections.hlsl",
                "Assets/Client/RiverMirror.cs", "Assets/Client/RiverTrial.cs"):
        return "water"
    if path in ("Assets/Core/MatchState.cs", "Assets/Core/MatchDirective.cs", "Assets/Core/ActorState.cs",
                "Assets/Core/MatchPlayback.cs", "Assets/Core/MatchRecording.cs", "Assets/Core/MatchLibrary.cs",
                "Assets/Core/MatchStream.cs", "Assets/Core/MatchFile.cs", "Assets/Core/OpponentState.cs"):
        return "codec"
    if path in ("Assets/Core/RidgeAdmin.cs", "Assets/Client/RidgeAdmin.cs", "Assets/Client/Admin.cs",
                "Tests/LiveScopes.cs"):
        return "admin"
    if Path(path).suffix.lower() in GUIDE_EXTENSIONS and (path in workspace.ROOT_GUIDES or path == "Crossing/README.md"
            or path.startswith((".agents/skills/", "Tools/", "Tests/", "Assets/", "Server/", "Diagnostics/",
                                "SourceAssets/", "benchmark/"))):
        return "guides"


def selection(changed, capabilities, items):
    if not changed:
        raise ValueError("Missing changed paths")
    # Both README files are independently editable. Keep their identities distinct.
    paths = [name if name == "Crossing/README.md" else workspace.relative(name).removeprefix("Crossing/")
             for name in changed]
    if len(paths) != len(set(paths)):
        raise ValueError("Duplicate changed path")
    areas = {owner(path) for path in paths}
    area = next(iter(areas)) if len(areas) == 1 and None not in areas else "full"
    needs = []
    if area == "full":
        return dict(changed=paths, area=area, checks=list(items),
                    followup=["Review unclassified or cross-cutting inputs for separate player and asset checks."])
    # The compiled tags own membership. Explicit keys fill gaps in those tags,
    # e.g. replay and limits. Never silently skip a deleted owner or empty tag.
    required = set() if area == "guides" else {"spelling"}
    tags = []
    if area in ("formation", "sight", "codec", "admin"):
        required.update(("SCENARIOS", "Tools/test_scenario.py"))
        tags.append("network")
    if area == "formation":
        tags.append("movement")
        required.update(("SCALE", "DRILL_MANAGED"))
    elif area == "sight":
        tags.extend(("combat", "interface"))
        required.update(("SIGHT_SHOT", "WATCH_PRESSURE", "RIDGE_ROLES", "RIDGE_MANAGED"))
    elif area == "codec":
        tags.append("memory")
        required.update(("SCENARIO_LIMITS", "SAVE_HOST", "RECORDED_PAIR", "scenario-examples"))
    elif area == "admin":
        required.update(("SITING", "ESTUARY", "TRAIL", "REACH", "RIDGE_MANAGED", "LAYOUT"))
    elif area in ("walker", "water"):
        required.update(("Tools/test_lod.py", "Tools/test_compile.py", "SCALE"))
        if area == "walker":
            required.update(("Tools/KitTransfer/Blender/test_lod_stage.py", "Tools/Atlas/inspection/test_lod_views.py"))
        needs.append("Compile shaders in Unity and verify matched " +
                     ("deformation, motion and shadow passes." if area == "walker"
                      else "water, reflection formats and camera journeys."))
    elif area == "guides":
        required.update(("skill-shell", "Tools/test_workflow.py"))
        if "Tests/SCENARIOS.md" in paths:
            required.add("scenario-examples")
        needs.append("Review guidance and exercise affected examples. Spelling covers source.")
    if area in ("walker", "water", "sight", "admin", "formation"):
        required.update(("Tools/test_watch.py", "Tools/test_watch_stops.py"))
        needs.append("Run matched offscreen Watch checks separately. Dispatcher tests cover the harness only.")
    for tag in tags:
        if not capabilities.get(tag):
            raise ValueError(f"No compiled provider for cap:{tag}")
        required.update(capabilities[tag])
    missing = required - items.keys()
    if missing:
        raise ValueError(f"Missing affected providers: {sorted(missing)}")
    return dict(changed=paths, area=area, checks=[k for k in items if k in required], followup=needs)


def verified_source():
    root = PROJECT.parent
    if not (root / workspace.SEAL).exists():
        return None
    with workspace.lease(root, None, read_only=True) as seal:
        workspace.verify(root, seal)
        return digest(root / workspace.SEAL), seal


def workspace_id():
    source = verified_source()
    return source[0] if source else None


def reference(folder, plan):
    """Only compare completed dispatches against the same verified inputs."""
    previous = runner.read(folder / "plan.json")
    summary = runner.read(folder / "summary.json")
    results = runner.read(folder / "results.json")
    if (previous["profile"] != "targeted" or not plan["workspace"] or
            any(previous[k] != plan[k] for k in ("workspace", "build", "assembly", "inventory",
                                                  "capabilities", "affected", "timeout")) or
            previous["selected"] != plan["affected"]["checks"] or summary["complete"] is not True or
            summary["plan"] != digest(folder / "plan.json") or summary["results"] != digest(folder / "results.json")):
        raise ValueError("Incomplete or mismatched affected run. Use the same sealed copy, configuration and sources.")
    expected = list(previous["selected"])
    if "scorecard" in expected:
        expected.insert(expected.index("scorecard"), "diagnostic-build")
    if list(results) != expected:
        raise ValueError("Different affected result order or coverage")
    for key, row in results.items():
        log = Path(row["evidence"])
        if (type(row["status"]) is not int or not log.resolve().is_relative_to(folder.resolve())
                or log.is_symlink() or row["log"] != digest(log)):
            raise ValueError(f"Invalid affected evidence for {key}")
    suites = [k for k in expected if previous["inventory"].get(k, {}).get("provider") in ("managed", "native")]
    if suites:
        receipt = folder / "suites/receipt.json"
        batch = runner.read(receipt)
        verified, rows = scenario.reference(receipt, batch["target"], retry=True)
        if summary["suiteReceipt"] != verified or batch["assembly"] != plan["assembly"]:
            raise ValueError("Affected suite receipt or assembly changed")
        if ([r["key"] for r in rows] != suites or any(
                r["args"] != ["suite", r["key"]] or r["status"] != results[r["key"]]["status"]
                or r["log"] != results[r["key"]]["log"] for r in rows)):
            raise ValueError("Affected suite results disagree with the batch")
        build = runner.read(folder / "suites/build.json")
        if build["runtime"] != scenario.hashes([PROJECT / p for p in build["runtime"]]):
            raise ValueError("Affected runtime inputs changed")
    return dict(path=str(folder.resolve()), results=summary["results"],
                statuses={key: row["status"] for key, row in results.items()})


# Explicit, independent checks only. New Python providers may read arbitrary
# external state. Time-sensitive suites, hosts, Unity and measurements run fresh.
RENDER = {"Tools/test_lod.py", "Tools/test_valley_variants.py", "Tools/test_figures.py", "figures"}
STATIC = RENDER | {"Tools/test_multiplayer.py", "skill-shell", "catalogue"}
VERIFIER = "Crossing/Tools/affected.py"


def scope(key, policy):
    if policy["provider"] == "shell":
        return "syntax"
    if key in STATIC:
        return "render" if key in RENDER else "source"
    if (policy["provider"] == "managed" and not policy.get("host", True)
            and policy.get("recording") in ("Managed", "ExplicitRecorder", "ManagedDrill")
            and not key.startswith(("CONTENTION_", "ACTIVE_", "WATCH_PRESSURE"))
            and key not in ("HOST_CADENCE", "PUBLICATION") and not os.getenv("MERIDIAN_CONTENTION")):
        return "suite"


def environment():
    # Hash switches instead of retaining values. Private scratch locations and
    # the scheduler's transient lease do not change any eligible assertion.
    flags = {k: v for k, v in os.environ.items()
             if k.upper().startswith(("CROSSING_", "RIDGE_", "DOTNET_", "COMPLUS_", "LC_", "DYLD_", "MSBUILD", "NUGET_"))
             and k not in ("DOTNET_CLI_HOME", "CROSSING_MAX_JOBS")}
    for key in ("LANG", "TZ", "SDKROOT", "DEVELOPER_DIR", "MACOSX_DEPLOYMENT_TARGET", "MSBuildSDKsPath"):
        flags[key] = os.getenv(key)
    return scenario.fingerprint([platform.system(), platform.release(), platform.machine(),
                                 sys.version, digest(Path(sys.executable).resolve()), flags])


def compiler_inputs(source):
    # Directory and owner vary between two seals of the same revision. Keep
    # absolute paths for SDK inputs and every evaluated compiler setting.
    profile = dict(source["profile"])
    target = Path(profile.pop("TargetPath"))
    files = {}
    for key, value in source["files"].items():
        path = (PROJECT / key).resolve()
        files[str(path.relative_to(PROJECT.parent) if path.is_relative_to(PROJECT.parent) else path)] = value
    return scenario.fingerprint([target.relative_to(PROJECT).as_posix(), profile, files])


def dependencies(plan, seal, build):
    """Derive actual per-provider keys from the verified seal, never --changed."""
    policies = plan["inventory"]
    kinds = {k: scope(k, policies[k]) for k in plan["selected"]}
    files = seal["files"]
    executable = set(seal["executables"])
    def group(predicate):
        return scenario.fingerprint({k: [v, k in executable] for k, v in files.items() if predicate(k)})
    tools = group(lambda k: k != VERIFIER and k.startswith(("Crossing/Tools/", "Crossing/Diagnostics/", "benchmark/"))
                  and not Path(k).name.startswith("test_") and Path(k).suffix.lower() not in GUIDE_EXTENSIONS)
    config = group(lambda k: k.startswith(("Crossing/Packages/", "Crossing/ProjectSettings/",
                                          "Crossing/Native/", "Crossing/Rules/")))
    base = [tools, environment(), plan["timeout"]]
    cache, keys = {}, {}
    for key, kind in kinds.items():
        if not kind:
            continue
        if kind == "suite":
            if kind not in cache:
                sdk = scenario.managed.toolchain.resolve("scenario", PROJECT)
                # The frozen runtime includes the app host and JSON runtime
                # settings even when the managed assembly is unchanged.
                cache[kind] = [compiler_inputs(build["source"]), build["outputs"], sdk["versions"], scenario.harness()]
            # These selectors take no external seed or fixture arguments:
            # scenario.run_case resets switches, and seeds live in Checks sources.
            args = ["suite", key]
            required = scenario.runtime_files(args, policies, 0)
            inputs = [cache[kind], args, scenario.hashes(required)]
        elif kind == "syntax":
            if kind not in cache:
                shell = shutil.which("bash")
                if not shell:
                    raise ValueError("Missing Bash for syntax check")
                cache[kind] = digest(Path(shell).resolve(strict=True))
            inputs = [cache[kind], files["Crossing/" + key]]
        else:
            if kind not in cache:
                subset = ("Crossing/Assets/", "Crossing/SourceAssets/") if kind == "render" else ("Crossing/",)
                cache[kind] = group(lambda k: k.startswith(subset) and Path(k).suffix.lower() not in GUIDE_EXTENSIONS)
                plugin = PROJECT.parent / workspace.PLUGIN
                if plugin.exists() or plugin.is_symlink():
                    cache[kind] += scenario.projections.digest(plugin)
            inputs = [cache[kind], group(lambda _: True) if key == "skill-shell" else None]
            if policies[key]["provider"] == "python":
                inputs.append(files["Crossing/" + key])
        if kind != "syntax":
            inputs.append(config)
        keys[key] = dict(kind=kind, inputs=scenario.fingerprint([base, key, policies[key], inputs]),
                         verifier=files[VERIFIER])
    return keys


def prior_run(folder):
    """Trust only completed targeted runs with intact result ordering and seals."""
    folder = folder.resolve(strict=True)
    def read(name):
        path = workspace.input_path(folder, name)
        return json.loads(path.read_bytes(), object_pairs_hook=workspace.unique)
    plan, summary, rows = (read(n + ".json") for n in ("plan", "summary", "results"))
    if (plan["profile"] != "targeted" or not plan.get("workspace") or not plan.get("dependencies")
            or summary["complete"] is not True or summary["plan"] != digest(folder / "plan.json")
            or summary["results"] != digest(folder / "results.json")
            or list(rows) != plan["selected"] or summary["requested"] != len(rows)
            or any(type(row["status"]) is not int for row in rows.values())
            or summary["failed"] != sum(bool(row["status"]) for row in rows.values())
            or summary["passed"] + summary["failed"] != len(rows) or summary["missing"] or summary["blocker"]
            or summary["firstFailure"] != next((k for k, r in rows.items() if r["status"]), None)):
        raise ValueError("Incomplete, changed or unsealed reuse request")
    return plan, summary, rows, dict(path=str(folder), sha256=digest(folder / "summary.json"))


def validate_suites(folder, plan, summary, results):
    """Re-evaluate the original raw assertions and histories with today's verifier."""
    receipt = folder / "suites/receipt.json"
    batch = runner.read(receipt)
    verified, rows = scenario.reference(receipt, batch["target"], retry=True)
    build = runner.read(folder / "suites/build.json")
    expected = [key for key in results if plan["inventory"][key]["provider"] in ("managed", "native")
                and "origin" not in results[key]]
    if (verified != summary["suiteReceipt"] or batch["assembly"] != plan["assembly"]
            or scenario.fingerprint([build["source"], build["outputs"]]) != plan["build"]
            or [r["key"] for r in rows] != expected):
        raise ValueError("Mismatched original suite batch")
    for row in rows:
        key = row["key"]
        log = folder / "suites" / key / "output.log"
        recorded = []
        passes = 0
        with log.open(errors="replace") as stream:
            for line in stream:
                if not row["status"] and line.startswith(("FAILED", "FAIL ", "ERROR", "Unhandled", "Scenario failed.")):
                    raise ValueError(f"Failure in retained passing log for {key}")
                passes += line.startswith("PASS")
                if line.startswith("RECORDED "):
                    recorded.append(line.strip())
        if (row["args"] != ["suite", key] or row["inputs"] or row["status"] != results[key]["status"]
                or row["log"] != results[key]["log"] or str(log) != results[key]["evidence"]
                or row["native"] is not (plan["inventory"][key]["provider"] == "native")
                or row["pass_lines"] != passes or recorded != row["recorded"]
                or not row["status"] and (not passes or "simulation" not in row)):
            raise ValueError(f"Inconsistent raw suite evidence for {key}")


def reuse(folder, plan):
    """Flatten prior reuse to the original verified run, including mixed retries."""
    snapshot = prior_run(folder)
    previous, _, rows, identity = snapshot
    originals, checked, matches = {Path(identity["path"]): snapshot}, set(), {}
    run = {k: "requires fresh execution" for k in plan["selected"] if k not in plan["dependencies"]}
    for key, current in plan["dependencies"].items():
        old = previous["dependencies"].get(key)
        if not old:
            run[key] = "no prior dependency record"
            continue
        if rows[key]["status"]:
            run[key] = "previous failure"
            continue
        if (old["inputs"] != current["inputs"] or old["kind"] != current["kind"] or
                (current["kind"] == "suite" and
                 (previous["assembly"] != plan["assembly"] or
                  previous["workspace"] == plan["workspace"] and previous["build"] != plan["build"]))):
            run[key] = "inputs changed"
            continue
        source = rows[key].get("origin", identity)
        root = Path(source["path"])
        if root not in originals:
            originals[root] = prior_run(root)
        original, summary, results, sealed = originals[root]
        raw = results[key]
        if (sealed != source or "origin" in raw or raw["status"] or raw["log"] != rows[key]["log"]
                or original["dependencies"][key]["inputs"] != current["inputs"]
                or current["kind"] == "suite" and original["assembly"] != plan["assembly"]):
            raise ValueError(f"Changed original evidence for {key}")
        path = Path(raw["evidence"])
        if (not path.is_relative_to(root) or path.resolve() != path or digest(path) != raw["log"]):
            raise ValueError(f"Invalid retained evidence for {key}")
        if current["kind"] == "suite" and root not in checked:
            validate_suites(root, original, summary, results)
            checked.add(root)
        changed = old["verifier"] != current["verifier"]
        if changed and current["kind"] != "suite":
            run[key] = "verifier changed without replayable raw data"
            continue
        matches[key] = dict(status=0, log=raw["log"], evidence=str(path), origin=source,
                            decision="reprocessed" if changed else "reused")
    return dict(source=identity, matches=matches, run=run)
