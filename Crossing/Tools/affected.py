"""Map declared repository changes to existing checks. Never infer a passing player run."""
import json
import os
from pathlib import Path
import platform
import shutil
import subprocess
import sys

import scenario
from scenario import PROJECT, digest, runner
import workspace
from Atlas.evidence import revisions

GUIDE_EXTENSIONS = {".md", ".markdown", ".mdx", ".mdown", ".mkd", ".mdwn", ".mkdn", ".mdtxt", ".rmd", ".qmd"}
EXAMPLES = "Tools/scenario_examples.sh"
ROUTING = "Tools/affected.py"
VERIFIER = "Crossing/" + ROUTING

# The Atlas recorder and the dispatcher must agree about adapter ownership.
# Keep shared engine, policy and export paths on the conservative route.
ATLAS = "Tools/Atlas/"
BLENDER = "Tools/KitTransfer/Blender/"
VISUAL = {
    **{"Tools/"+name: (BLENDER+"test_atlas_compare.py", BLENDER+"test_atlas_components.py",
                       BLENDER+"test_atlas_metrics.py") for name in revisions.COMPARE},
    "Tools/"+revisions.PREFLIGHT: (BLENDER+"test_atlas_preflight.py", BLENDER+"test_atlas_compare.py"),
    ATLAS+"preflight.py": (BLENDER+"test_atlas_preflight.py",),
    "Tools/"+revisions.STAGE: (BLENDER+"test_atlas_compare.py",),
    ATLAS+"atlas_cli.py": (),
    BLENDER+"heavy_stage.py": (BLENDER+"test_atlas_compare.py",),
    BLENDER+"test_atlas_compare.py": (BLENDER+"test_atlas_compare.py",),
    "Tools/"+revisions.OBSERVATIONS: (ATLAS+"inspection/test_observations.py",),
    "Tools/"+revisions.REGIONS: (ATLAS+"regions/test_regions.py", ATLAS+"regions/test_appearance.py",
                                 ATLAS+"inspection/test_inspection.py", ATLAS+"inspection/test_lod_views.py",
                                 "Tools/test_watch_stops.py", "Tools/test_watch.py"),
    ATLAS+"motion/heavy_bounds.py": (BLENDER+"test_heavy_motion.py",),
    ATLAS+"evidence/revisions.py": (ATLAS+"evidence/test_evidence.py","Tools/test_affected.py"),
    ATLAS+"evidence/test_revisions.py": (ATLAS+"evidence/test_evidence.py",),
    ATLAS+"test_cli.py": (),
}


def owner(path):
    # Narrow only exact owners. In particular, shared protocol, rules, build
    # files and unclassified include files always require the entire inventory.
    if path == EXAMPLES:
        return "examples"
    if path in (ROUTING, "Tools/test_affected.py"):
        return "routing"
    if path in VISUAL:
        return "visual"
    if path == "Diagnostics/registry.json":
        return "registry"
    if path == workspace.source_rights.PRODUCT_KEY.removeprefix("Crossing/"):
        return "products"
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
                                "SourceAssets/", "benchmark/", "Rules/", "Native/", "Packages/", "ProjectSettings/"))):
        return "guides"


def selection(changed, capabilities, items):
    if not changed:
        raise ValueError("Missing changed paths")
    # Both README files are independently editable. Keep their identities distinct.
    paths = [name if name == "Crossing/README.md" else workspace.relative(name).removeprefix("Crossing/")
             for name in changed]
    if len(paths) != len(set(paths)):
        raise ValueError("Duplicate changed path")
    if any(path.startswith("design/review/") for path in paths):
        raise ValueError("Use the private review owner. These inputs have no verified public workspace identity.")
    areas = {owner(path) for path in paths}
    owners = areas - {"guides"} or areas
    area = next(iter(owners)) if len(owners) == 1 and None not in owners else "full"
    needs = []
    if area == "full":
        return dict(changed=paths, area=area, checks=list(items),
                    followup=["Review unclassified or cross-cutting inputs for separate player and asset checks."])
    # The compiled tags own membership. Explicit keys fill gaps in those tags,
    # e.g. replay and limits. Never silently skip a deleted owner or empty tag.
    required = set() if area in ("guides", "examples", "routing", "registry", "products", "visual") else {"spelling"}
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
        required.add("Tools/test_valley_variants.py")
    elif area == "codec":
        tags.append("memory")
        required.update(("SCENARIO_LIMITS", "SAVE_HOST", "RECORDED_PAIR", "scenario-examples"))
    elif area == "admin":
        required.update(("SITING", "ESTUARY", "TRAIL", "REACH", "RIDGE_MANAGED", "LAYOUT"))
    elif area in ("walker", "water"):
        required.update(("Tools/test_lod.py", "Tools/test_compile.py", "Tools/test_valley_variants.py",
                         ATLAS+"library/test_uses.py", "SCALE"))
        if area == "walker":
            required.update((BLENDER+"test_lod_stage.py", ATLAS+"inspection/test_lod_views.py",
                             BLENDER+"test_heavy_motion.py", "Tools/test_walker_indirect.py",
                             ATLAS+"evidence/test_revisions.py"))
        needs.append("Compile shaders in Unity and verify matched " +
                     ("deformation, motion and shadow passes." if area == "walker"
                      else "water, reflection formats and camera journeys."))
    elif area == "visual":
        required.update((ATLAS+"test_cli.py", ATLAS+"evidence/test_revisions.py"))
        for path in paths:
            required.update(VISUAL.get(path, ()))
        needs.append("Recheck affected private Atlas recipes and dependent views against their declared inputs. "
                     "Dispatcher checks cannot approve artwork or authorize a player run.")
    elif area == "examples":
        required.update((EXAMPLES, "scenario-examples", "Tools/test_checks.py"))
    elif area in ("routing", "registry"):
        required.update(("Tools/test_checks.py", "Tools/test_affected.py", "Tools/test_scenario.py"))
        if area == "registry":
            required.update(("Diagnostics/test_registry.py", "Diagnostics/test_discovery.py",
                             "Tools/test_feature_evidence.py"))
    elif area == "products":
        required.update(("Tools/KitTransfer/test_source_rights.py", "Tools/test_affected.py",
                         "Tools/test_workspace.py", "Tools/test_stage_build.py", ATLAS+"library/test_uses.py"))
        needs.append("Verify the complete product set and release package separately against current approvals.")
    if "guides" in areas:
        required.update(("skill-shell", "Tools/test_workflow.py"))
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
        # Checking each present file cannot detect an omitted approved product.
        if workspace.source_rights.require_products(seal["files"], prepared=True) != seal["privateSources"]:
            raise ValueError("Changed project approval during verification")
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
        verified, rows = scenario.reference(receipt, batch["target"])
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
    if not workspace.is_digest(seal.get("privateSources")):
        raise ValueError("Missing verified project approval identity")
    policies = plan["inventory"]
    kinds = {k: scope(k, policies[k]) for k in plan["selected"]}
    files = seal["files"]
    executable = set(seal["executables"])
    def group(predicate):
        return scenario.fingerprint({k: [v, k in executable] for k, v in files.items() if predicate(k)})
    # Test fixtures may themselves start with test_. Only Python test modules
    # are independent providers. Tools also import the release skill scripts.
    tools = group(lambda k: k != VERIFIER and k.startswith(("Crossing/Tools/", "Crossing/Diagnostics/",
                                                           "Crossing/Tests/", "benchmark/", ".agents/skills/"))
                  and not Path(k).match("test_*.py") and Path(k).suffix.lower() not in GUIDE_EXTENSIONS)
    config = group(lambda k: k.startswith(("Crossing/Packages/", "Crossing/ProjectSettings/",
                                          "Crossing/Native/", "Crossing/Rules/"))
                   and Path(k).suffix.lower() not in GUIDE_EXTENSIONS)
    # The opaque approval digest binds the protected reviews and the product
    # manifest. Never put a private grant, receipt or path in a check plan.
    # A reseal may change only prose. A byte-identical copy owned by another
    # workspace may not inherit that workspace's retained results.
    binding = [seal.get(k) for k in ("version", "path", "device", "inode", "owner", "lifecycle")]
    base = [binding, tools, seal["privateSources"], environment(), plan["timeout"], plan.get("purpose"),
            plan.get("releaseSource")]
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
            inputs = [cache[kind], args, scenario.hashes(required), plan.get("capabilities", {})]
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
    verified, rows = scenario.reference(receipt, batch["target"])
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


def recheck_syntax(key, output, timeout):
    """A silent log alone cannot prove that the parser ran or succeeded."""
    if output.stat().st_size:
        return False
    script = workspace.input_path(PROJECT, key)
    try:
        result = runner.command(["bash", "-n", script], cwd=PROJECT, timeout=timeout,
                                stdout=subprocess.PIPE, stderr=subprocess.STDOUT)
    except subprocess.TimeoutExpired:
        return False
    return result.returncode == 0 and not result.stdout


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
        if previous["inventory"][key] != plan["inventory"][key]:
            raise ValueError(f"Changed retained provider for {key}")
        source = rows[key].get("origin", identity)
        root = Path(source["path"])
        if root not in originals:
            originals[root] = prior_run(root)
        original, summary, results, sealed = originals[root]
        raw = results[key]
        if (sealed != source or "origin" in raw or raw["status"] or raw["log"] != rows[key]["log"]
                or original["inventory"][key] != plan["inventory"][key]
                or original["dependencies"][key]["kind"] != current["kind"]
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
        if current["kind"] == "syntax":
            if not recheck_syntax(key, path, plan["timeout"]):
                run[key] = "unconfirmed syntax result"
                continue
        elif current["kind"] != "suite":
            # These providers have no independently replayable assertions.
            # Neither self-hashed mutable output nor scraping 'OK' proves exit.
            run[key] = "requires fresh execution"
            continue
        matches[key] = dict(status=0, log=raw["log"], evidence=str(path), origin=source,
                            decision="reprocessed" if changed or current["kind"] == "syntax" else "reused")
    return dict(source=identity, matches=matches, run=run)
