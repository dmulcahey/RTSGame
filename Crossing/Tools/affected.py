"""Map declared repository changes to existing checks. Never infer a passing player run."""
from pathlib import Path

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


def workspace_id():
    root = PROJECT.parent
    if not (root / workspace.SEAL).exists():
        return None
    with workspace.lease(root, None, read_only=True) as seal:
        workspace.verify(root, seal)
        return digest(root / workspace.SEAL)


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
