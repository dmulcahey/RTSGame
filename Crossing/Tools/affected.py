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
import multiplayer
import workspace
import workspace_lifecycle
from Atlas.evidence import revisions

GUIDE_EXTENSIONS = {".md", ".markdown", ".mdx", ".mdown", ".mkd", ".mdwn", ".mkdn", ".mdtxt", ".rmd", ".qmd"}
EXAMPLES = "Tools/scenario_examples.sh"
ROUTING = "Tools/affected.py"
FEATURE_EVIDENCE_TEST = "Tools/test_feature_evidence.py"
FEATURE_EVIDENCE_INPUTS = {"Tools/feature_evidence.py", FEATURE_EVIDENCE_TEST}
OPERATIONS = "Tools/preparation_operations.json"
DISCOVERY = {"Tools/PreparationDiscovery/Discovery.csproj", "Tools/PreparationDiscovery/Program.cs"}
PREPARATION_TOOLS = {
    "Tools/generate_preparation_markers.py": "Tools/test_generate_preparation_markers.py",
    "Tools/generate_preparation_partitions.py": "Tools/test_generate_preparation_partitions.py",
    "Tools/convert_preparation.py": "Tools/test_convert_preparation.py",
    "Tools/convert_inherited_preparation.py": "Tools/test_convert_preparation.py",
}
VERIFIER = "Crossing/" + ROUTING
SKILLS = ".agents/skills/"
SKILL_TESTS = {
    SKILLS + "crossing-atlas-edition/scripts/": "test_edition.py",
    SKILLS + "crossing-release/scripts/": "test_release.py",
}

# The Atlas recorder and the dispatcher must agree about adapter ownership.
# Use the shared engine and export routes for inputs outside these adapters.
ATLAS = "Tools/Atlas/"
BLENDER = "Tools/KitTransfer/Blender/"
ATLAS_COMPONENT_CHECKS = (ATLAS+"library/test_components.py", ATLAS+"library/test_uses.py")
VISUAL = {
    **{"Tools/"+name: (BLENDER+"test_atlas_compare.py", BLENDER+"test_atlas_components.py",
                       BLENDER+"test_atlas_metrics.py") for name in revisions.COMPARE},
    "Tools/"+revisions.PREFLIGHT: (BLENDER+"test_atlas_preflight.py", BLENDER+"test_atlas_compare.py"),
    ATLAS+"preflight.py": (BLENDER+"test_atlas_preflight.py",),
    "Tools/"+revisions.STAGE: (BLENDER+"test_atlas_compare.py",),
    ATLAS+"atlas_cli.py": ATLAS_COMPONENT_CHECKS,
    ATLAS+"library/components.py": ATLAS_COMPONENT_CHECKS,
    ATLAS+"inspection/stage.py": (ATLAS+"inspection/test_harness.py", ATLAS+"inspection/test_inspection.py",
                                  ATLAS+"inspection/test_lod_views.py"),
    BLENDER+"heavy_stage.py": (BLENDER+"test_atlas_compare.py",),
    BLENDER+"test_atlas_compare.py": (BLENDER+"test_atlas_compare.py",),
    "Tools/"+revisions.OBSERVATIONS: (ATLAS+"inspection/test_observations.py",),
    "Tools/"+revisions.REGIONS: (ATLAS+"regions/test_regions.py", ATLAS+"regions/test_appearance.py",
                                 ATLAS+"inspection/test_inspection.py", ATLAS+"inspection/test_lod_views.py",
                                 "Tools/test_watch_stops.py", "Tools/test_watch.py"),
    ATLAS+"motion/heavy_bounds.py": (BLENDER+"test_heavy_motion.py",),
    ATLAS+"evidence/atlas_evidence.py": (ATLAS+"evidence/test_evidence.py", *ATLAS_COMPONENT_CHECKS),
    ATLAS+"evidence/revisions.py": (ATLAS+"evidence/test_evidence.py","Tools/test_affected.py"),
    ATLAS+"evidence/test_revisions.py": (ATLAS+"evidence/test_evidence.py",),
    ATLAS+"test_cli.py": (),
    "Tools/"+revisions.LOD_READER: ("Tools/test_lod.py", ATLAS+"inspection/test_lod_views.py"),
}
REPLAY_VIEWS = {
    "Assets/Core/RidgeWatch.cs", "Assets/Client/RidgeReplay.cs", "Assets/Client/RidgeSpectator.cs",
    "Assets/Client/RidgeLibrary.cs", "Assets/Client/RidgeIssue.cs", "Assets/Client/WatchReplayDiagnostics.cs",
    ATLAS+"inspection/WatchSequence.cs",
}
CHAIN_HOSTS = {"Server/HostRecordings.cs", "Server/HostLibrary.cs", "Assets/Link/DuelSession.cs"}
CODEC_FORMATS = {
    "Assets/Core/MatchState.cs", "Assets/Core/MatchDirective.cs", "Assets/Core/ActorState.cs",
    "Assets/Core/MatchPlayback.cs", "Assets/Core/MatchRecording.cs", "Assets/Core/MatchLibrary.cs",
    "Assets/Core/MatchStream.cs", "Assets/Core/MatchFile.cs", "Assets/Core/OpponentState.cs",
    "Assets/Core/MatchChain.cs", "Server/HostRecordings.cs", "Native/PrivateMatch.c",
}
# These helpers are called from another registered case source. Resolve each
# source through the checkout inventory for the cases it defines.
CASE_CONSUMERS = {
    "Tests/CoastExpedition.cs": ("Tests/CoastOpening.cs", "Tests/ResourceAIChecks.cs"),  # PlanHarbour
    "Tests/NetworkChecks.cs": (
        "Tests/ArmyMoveChecks.cs", "Tests/CoastHost.cs", "Tests/CombatWireChecks.cs",
        "Tests/Endings.cs", "Tests/FieldReports.cs", "Tests/FirstAdmission.cs",
        "Tests/HostCadenceChecks.cs", "Tests/LastWatch.cs", "Tests/MatchStateChecks.cs",
        "Tests/PacketChangeChecks.cs", "Tests/RecordedPair.cs", "Tests/ReportDemandChecks.cs",
        "Tests/RidgeScaleResolutionChecks.cs", "Tests/RoleHost.cs", "Tests/RosterWireChecks.cs",
        "Tests/SaveHostChecks.cs", "Tests/ScaleWire.cs", "Tests/SightingGapChecks.cs",
        "Tests/TransportChecks.cs", "Tests/WatchPressure.cs",
    ),
    "Tests/ScenarioCase.cs": (
        "Tests/LegalExplorationChecks.cs", "Tests/MatchLibraryChecks.cs", "Tests/RosterAIOrderChecks.cs",
        "Tests/ScenarioCaseChecks.cs", "Tests/TacticalIntegration.cs",
    ),
}
# Some readers are helper partials, CLI commands, or single cases in a shared
# source. Route the actual owner instead of every suite declared beside it.
CASE_READER_PROVIDERS = {
    # ClosedPatrolPocket is called by both guard routes through NetworkChecks.Ridge.
    "Tests/CoastExpedition.cs": {"RIDGE_FOCUS", "SITING_HOST"},
    "Tests/NetworkChecks.cs": {
        "CHAIN_HOST",                    # ScenarioHarnessChecks -> SaveHostChecks
        "CONTENTION_5", "CONTENTION_7",  # ContentionRecovery and timed pair five
        "READINESS_CODEC",               # WireLabel in AudienceChecks
    },
    "Tests/ScenarioCase.cs": {
        "RIDGE_FOCUS", "SITING_HOST",    # NetworkChecks.GuardOpening
        "RIDGE_ROLES",                   # FerryBoardingChecks through Checks.RoleProbes
        "SCENARIOS",                     # ScenarioHarnessChecks.PreparationFramework
        "scenario-examples",             # ScenarioCommand run, regress and fixture commands
        "Tools/test_scenario.py",        # capture and comparison admission
    },
}


def repository_key(provider):
    return provider if provider.startswith(SKILLS) else "Crossing/" + provider


def situation_editor_followups(recipes, changed, catalogue_changed):
    import editor_pipeline

    inventory = json.loads(scenario.scenario_source_index(), object_pairs_hook=workspace.unique)
    consumers = inventory.get("editorSituationConsumers", {})
    if not isinstance(consumers, dict) or not consumers.keys() <= recipes:
        raise ValueError("Unbound Editor saved situation inputs")
    selected = consumers.keys() if catalogue_changed else consumers.keys() & changed
    if not selected:
        return []
    cases, _ = editor_pipeline.editor_cases(PROJECT / "Tools/checkout_inventory.json")
    roles = {}
    for recipe in sorted(selected):
        selectors = consumers[recipe]
        if (not isinstance(selectors, list) or not selectors
                or any(not isinstance(case, str) or case not in cases or not cases[case][3]
                       for case in selectors)
                or len(selectors) != len(set(selectors))):
            raise ValueError(f"Missing or invalid ordinary Editor consumer for saved situation {recipe}")
        for case in selectors:
            roles.setdefault(cases[case][2], set()).add(case)
    return ["Run the affected Editor cases from Crossing: Tools/editor.sh pipeline test-role "
            + " ".join((role, *sorted(selectors))) for role, selectors in sorted(roles.items())]


def owner(path):
    # Exact routes precede shared-boundary checks.
    if path.startswith(("Tests/Fixtures/Scenarios/", workspace.SITUATIONS.removeprefix("Crossing/"))):
        return "synthetic"
    if path.startswith("Tests/Fixtures/PositionIssue/") or path == "Tests/PositionIssueFixture.cs":
        return "position issue"
    if path in DISCOVERY or path in PREPARATION_TOOLS:
        return "preparation"
    if path in (OPERATIONS, "Tools/generate_semantic_adapters.py", "Tools/preparation_source.py",
                "Tests/ScenarioPreparationOperationCatalogue.g.cs", "Tests/ScenarioSemanticSetup.cs"):
        return "preparation"
    if path == EXAMPLES:
        return "examples"
    if path in (ROUTING, "Tools/checks.py", "Tools/check.sh", "Tools/test_affected.py", "Tools/test_checks.py"):
        return "routing"
    if path in ("Tools/multiplayer.py", "Tools/test_multiplayer.py"):
        return "participant lint"
    if path in ("Tools/watch-landscape.json", "Tools/watch.py", "Tools/watch_graphics.py", "Tools/watch_stops.py"):
        return "watch"
    if path in VISUAL:
        return "visual"
    if path == "Diagnostics/registry.json":
        return "registry"
    if path == workspace.STAGE_IMPORTS.removeprefix("Crossing/"):
        return "stage imports"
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
    if path in REPLAY_VIEWS or path in CHAIN_HOSTS or path in CODEC_FORMATS or path == "Assets/Core/MatchIssue.cs":
        return "codec"
    if path in ("Assets/Core/RidgeAdmin.cs", "Assets/Client/RidgeAdmin.cs", "Assets/Client/Admin.cs",
                "Tests/LiveScopes.cs"):
        return "admin"
    if Path(path).suffix.lower() in GUIDE_EXTENSIONS and (path in workspace.ROOT_GUIDES or path in
            tuple("Crossing/" + name for name in workspace.ROOT_GUIDES)
            or path.startswith((SKILLS, "Tools/", "Tests/", "Assets/", "Server/", "Diagnostics/",
                                "SourceAssets/", "benchmark/", "Rules/", "Native/", "Packages/", "ProjectSettings/"))):
        return "guides"
    if any(path.startswith(root) for root in SKILL_TESTS):
        return "skill tools"
    if path == "Tools/compile.py":
        return "compiler"
    if path in ("Tools/editor.sh", "Tools/editor_pipeline.py", "Tools/checkout_inventory.json"):
        return "editor cases"
    if (path in (".gitignore", "Crossing/.gitignore", "Tools/checkout_checks.py", "Tools/test_checkout_checks.py")
            or path in FEATURE_EVIDENCE_INPUTS or path.startswith(".github/workflows/")):
        return "checkout"


def owner_checks(area, paths):
    needs = []
    required = set()
    tags = []
    gameplay = ("formation", "sight", "codec", "admin")
    views = ("watch", "walker", "water", "sight", "admin", "formation")
    if area in gameplay + views:
        required.add("spelling")
    if area in gameplay:
        required.update(("SCENARIOS", "Tools/test_scenario.py"))
        if area != "codec" or CODEC_FORMATS.intersection(paths):
            tags.append("network")
    if area == "formation":
        tags.append("movement")
        required.update(("SCALE", "DRILL_MANAGED"))
    elif area == "sight":
        tags.extend(("combat", "interface"))
        required.update(("SIGHT_SHOT", "WATCH_PRESSURE", "RIDGE_ROLES", "RIDGE_MANAGED"))
        required.add("Tools/test_valley_variants.py")
    elif area == "codec":
        if CODEC_FORMATS.intersection(paths):
            tags.append("memory")
        required.update(("SCENARIO_LIMITS", "SAVE_HOST", "RECORDED_PAIR", "CHAIN_HOST", "scenario-examples",
                         "NETWORK", "SCALE"))
        if CHAIN_HOSTS.intersection(paths):
            required.update(("HISTORY_HOST", "ROSTER_SCHEMA", "Tools/test_multiplayer.py"))
        if REPLAY_VIEWS.intersection(paths):
            required.update(("TIMELINE", "Tools/test_compile.py", "Tools/test_watch.py",
                             "Tools/test_watch_stops.py", "Tools/test_stage_smoke.py"))
            needs.append("Exercise offscreen Watch and library playback through the affected audience and cursor paths.")
        if {"Assets/Client/WatchReplayDiagnostics.cs", ATLAS+"inspection/WatchSequence.cs"}.intersection(paths):
            required.add("WATCH_READBACK")
        if ATLAS+"inspection/WatchSequence.cs" in paths:
            required.update((ATLAS+"test_cli.py", ATLAS+"evidence/test_revisions.py",
                             ATLAS+"inspection/test_harness.py", ATLAS+"inspection/test_lod_views.py"))
        if {"Assets/Core/MatchIssue.cs", "Assets/Client/RidgeIssue.cs", "Assets/Client/RidgeReplay.cs",
                "Assets/Core/RidgeWatch.cs", ATLAS+"inspection/WatchSequence.cs"}.intersection(paths):
            needs.append("Exercise affected RidgeIssueTests on their assigned Editor runner and verify exact-view export.")
        if {"Assets/Core/MatchIssue.cs", "Assets/Core/RidgeWatch.cs"}.intersection(paths):
            required.update(("DUEL_MANAGED", "SCALE_OPENING", "STANDARD"))
        if {"Assets/Core/MatchIssue.cs", "Assets/Core/RidgeWatch.cs", "Server/HostLibrary.cs",
                "Assets/Link/DuelSession.cs"}.intersection(paths):
            required.add("ARCHIVE_ASYNC")
        if "Assets/Core/MatchIssue.cs" in paths:
            required.add("PACKET_CHANGES")
        if "Assets/Core/RidgeWatch.cs" in paths:
            required.update(("WATCH_PRESSURE", "ACTOR_COLUMNS", "LEGAL_EXPLORE", "ROSTER_LIFETIME", "RIDGE_ROLES",
                             "AUDIENCE_PROJECTION", "AUDIENCE_HANDOFFS", "CONTENTION_1", "CONTENTION_6"))
        if "Native/PrivateMatch.c" in paths:
            required.update(("Tools/test_compile.py", "Tools/test_watch.py", "Tools/test_stage_smoke.py", "SCALE"))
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
    elif area == "preparation":
        required.update(("SCENARIOS", "Tools/test_scenario.py", "Tools/test_generate_semantic_adapters.py"))
        if DISCOVERY.intersection(paths):
            required.add("Tools/test_compile.py")
        # The compiler emits the facts for both generators and the converter.
        # A single generator edit keeps its own provider and the shared checks.
        if (DISCOVERY.intersection(paths) or OPERATIONS in paths or "Tools/preparation_source.py" in paths
                or "Tools/convert_preparation.py" in paths):
            required.update(PREPARATION_TOOLS.values())
        else:
            required.update(PREPARATION_TOOLS[path] for path in paths if path in PREPARATION_TOOLS)
    elif area == "synthetic":
        required.update(("SYNTHETIC_INPUT", "scenario-examples", "Tools/test_checks.py"))
        # A saved situation can have multiple owners, including an enclosing
        # suite that exercises a child without naming its recipe directly.
        prefix = workspace.SITUATIONS.removeprefix("Crossing/")
        saved = {path.removeprefix(prefix) for path in paths if path.startswith(prefix)}
        if saved:
            readers = scenario.situation_catalogue(runtime=True)
            catalogue = Path(workspace.SITUATION_CATALOGUE).name
            ids = {path.partition("/")[0] for path in saved if path != catalogue}
            recipes = {recipe for group in readers.values() for recipe in group}
            unknown = ids - recipes
            if unknown:
                raise ValueError(f"Unbound saved situation inputs: {sorted(unknown)}")
            required.update(case.partition(".")[0] for case, group in readers.items()
                            if catalogue in saved or ids.intersection(group))
            needs.extend(situation_editor_followups(recipes, ids, catalogue in saved))
        if any(p.startswith("Tests/Fixtures/Scenarios/position-issue-authority/") for p in paths):
            required.update((EXAMPLES, "Tools/test_positions.py"))
    elif area == "position issue":
        required.update((EXAMPLES, "scenario-examples", "Tools/test_positions.py", "Tools/test_checks.py"))
    elif area == "examples":
        required.update((EXAMPLES, "scenario-examples", "Tools/test_checks.py"))
    elif area == "participant lint":
        required.update(("ROSTER_SCHEMA", "Tools/test_multiplayer.py"))
    elif area in ("routing", "registry"):
        required.update(("Tools/test_checks.py", "Tools/test_affected.py", "Tools/test_scenario.py"))
        if area == "registry":
            required.update(("Diagnostics/test_registry.py", "Diagnostics/test_discovery.py", FEATURE_EVIDENCE_TEST))
    elif area == "products":
        required.update(("Tools/KitTransfer/test_source_rights.py", "Tools/test_affected.py",
                         "Tools/test_workspace.py", "Tools/test_stage_build.py", ATLAS+"library/test_uses.py"))
        needs.append("Verify the complete product set and release package separately against current approvals.")
    elif area == "stage imports":
        required.update(("Tools/test_workspace.py", "Tools/test_stage_build.py"))
    elif area == "guides":
        required.update(("skill-shell", "Tools/test_workflow.py"))
        needs.append("Review guidance and exercise affected examples. Spelling covers source.")
    elif area == "skill tools":
        required.update(root + name for root, name in SKILL_TESTS.items()
                        if any(path.startswith(root) for path in paths))
    elif area == "compiler":
        required.update(("Tools/test_compile.py", "Tools/test_checks.py", "Tools/test_stage_build.py"))
    elif area == "editor cases":
        required.update(("Tools/test_toolchain.py", "Tools/test_checks.py"))
        needs.append("Exercise affected NUnit cases on their assigned Editor runners.")
    elif area == "checkout":
        required.update(("Tools/test_checks.py", "Tools/test_checkout_checks.py",
                         "Tools/test_workspace.py", "Tools/test_workflow.py"))
        if FEATURE_EVIDENCE_INPUTS.intersection(paths):
            required.add(FEATURE_EVIDENCE_TEST)
    if area in views:
        required.update(("Tools/test_watch.py", "Tools/test_watch_stops.py"))
        needs.append("Run matched offscreen Watch checks separately. Dispatcher tests cover the harness only.")
    if area == "watch" and {"Tools/watch_graphics.py", "Tools/watch_stops.py"}.intersection(paths):
        required.add("Tools/test_watch_graphics.py")
    return required, tags, needs


def boundary_checks(path, items):
    # The tracked inventory supplies direct providers and sibling tests.
    # For unfamiliar inputs, keep a bounded set of checks at real boundaries
    # and report the paths that still need explicit consumer review.
    if items.get(path, {}).get("provider") in ("shell", "python", "atlas", "blender"):
        return {path}, (), False
    source = Path(path)
    test = str(source.with_name("test_" + source.name))
    direct = {test} if source.suffix == ".py" and test in items else set()
    if path.startswith(("Assets/Core/", "Rules/")):
        return {"ROSTER_SCHEMA", "SCENARIOS", "Tools/test_scenario.py"}, ("movement", "network"), True
    if path.startswith(("Assets/Link/", "Server/")):
        return {"ROSTER_SCHEMA", "Tools/test_multiplayer.py"}, ("network",), True
    if path.startswith(("Assets/", "ProjectSettings/", "Packages/", "Native/")):
        return {"Tools/test_compile.py", "Tools/test_watch.py", "Tools/test_stage_smoke.py", "SCALE"}, (), True
    if path.startswith("SourceAssets/"):
        return {"Tools/test_figures.py", "Tools/KitTransfer/test_source_rights.py",
                ATLAS+"library/test_uses.py"}, (), True
    if path.startswith(("Tests/", "Diagnostics/")):
        return direct | {"SCENARIOS", "Tools/test_scenario.py"}, (), True
    if path.startswith("Tools/Atlas/"):
        return direct | {ATLAS+"test_cli.py", ATLAS+"evidence/test_revisions.py"}, (), True
    if path.startswith("Tools/KitTransfer/"):
        return direct | {"Tools/KitTransfer/test_source_rights.py", "Tools/KitTransfer/test_transfer.py"}, (), True
    if path.startswith("benchmark/"):
        return {"Tools/test_isolation_lifecycle.py", "Tools/test_submissions.py"}, (), True
    return direct | {"Tools/test_checks.py", "Tools/test_workflow.py"}, (), True


def test_source_routes(paths):
    sources = {path for path in paths if path.startswith("Tests/") and path.endswith(".cs")}
    if not sources:
        return {}, []
    consumers = {path: CASE_CONSUMERS.get(path, ()) for path in sources}
    dependents = {dependent for group in consumers.values() for dependent in group}
    relevant = sources | dependents
    catalogue = json.loads(scenario.scenario_source_index(), object_pairs_hook=workspace.unique)
    if (catalogue.get("managedRouteColumns") !=
            ["originalId", "provider", "originalOwner", "sourceFile", "admission", "referenceIfSameInputs"]
            or catalogue.get("nonSuiteRouteColumns") != ["originalId", "sourceFile", "owner", "admission", "binding"]):
        raise ValueError("Unknown checkout test source route format")
    providers = {path: set() for path in relevant}
    followup = []
    for _, provider, _, source, _, _ in catalogue["managedRoutes"]:
        path = source.removeprefix("Crossing/")
        if path in relevant:
            providers[path].add(provider)
    for route, source, _, _, binding in catalogue["nonSuiteRoutes"]:
        path = source.removeprefix("Crossing/")
        if path in relevant:
            if "provider" in binding:
                providers[path].add(binding["provider"])
            else:
                followup.append(f"{route}: {binding.get('held') or binding['blocked']}")
    for fixture in catalogue["checkoutRecordingInputs"].values():
        path = fixture["producer"].removeprefix("Crossing/")
        if path in relevant:
            providers[path].update(fixture["readers"])
    for dependent in sorted(dependents):
        if not providers[dependent]:
            raise ValueError(f"Unbound test helper consumer: {dependent}")
    if "Tests/ScenarioCase.cs" in sources:
        followup.append("Exercise affected fixture capture, promotion and comparison commands with their sealed inputs.")
    return {path: providers[path].union(CASE_READER_PROVIDERS.get(path, ()),
                                       *(providers[consumer] for consumer in group))
            for path, group in consumers.items()}, followup


def changed_paths(changed):
    if not changed:
        raise ValueError("Missing changed paths")
    # Root and project guides and filters can change independently.
    paths = []
    for name in changed:
        path = workspace.relative(name).removeprefix("Crossing/")
        if name.startswith("Crossing/") and (path in workspace.ROOT_GUIDES + (".gitignore",) or
                                             path.startswith((".agents/", ".github/", "benchmark/"))):
            path = name
        paths.append(path)
    if len(paths) != len(set(paths)):
        raise ValueError("Duplicate changed path")
    if any(path == "design" or path.startswith("design/") for path in paths):
        raise ValueError("Use the private review owner. These inputs have no verified public workspace identity.")
    return paths


def selection(changed, capabilities, items):
    paths = changed_paths(changed)
    source_routes, needs = test_source_routes(paths)
    by_area = {}
    for path in paths:
        area = owner(path)
        if area:
            by_area.setdefault(area, []).append(path)
        if source_routes.get(path):
            by_area.setdefault("test sources", []).append(path)
        elif not area:
            by_area.setdefault("boundary", []).append(path)
    # A helper still owns its gameplay checks when the compiler also
    # consumes its exact signature. Read the same catalogue as the adapter.
    if any(p.startswith("Tests/") and p.endswith(".cs") for p in paths):
        from generate_semantic_adapters import load
        helpers = {op["signature"]["path"].removeprefix("Crossing/") for op in load(PROJECT / OPERATIONS)}
        for helper in sorted(helpers.intersection(paths)):
            by_area.setdefault("preparation", []).append(helper)
    required, tags, unclassified = set(), {}, []
    for area, owned_paths in sorted(by_area.items()):
        if area == "test sources":
            required.update(provider for path in owned_paths for provider in source_routes[path])
            continue
        if area == "boundary":
            for path in owned_paths:
                checks, roles, unresolved = boundary_checks(path, items)
                required.update(checks)
                tags.update(dict.fromkeys(roles))
                if unresolved:
                    unclassified.append(path)
            continue
        checks, roles, followup = owner_checks(area, owned_paths)
        required.update(checks)
        tags.update(dict.fromkeys(roles))
        needs.extend(line for line in followup if line not in needs)
    if unclassified:
        needs.append("Trace consumers of unclassified inputs and exercise any remaining checks directly.")
    if any(multiplayer.source_kind(Path(path)) for path in paths):
        required.add("Tools/test_multiplayer.py")

    # Compiled membership is authoritative. A missing provider is a coverage
    # error even when executing it would require a separate grant.
    for tag in tags:
        if not capabilities.get(tag):
            raise ValueError(f"No compiled provider for cap:{tag}")
        required.update(capabilities[tag])
    missing = required - items.keys()
    if missing:
        raise ValueError(f"Missing affected providers: {sorted(missing)}")
    checks = [key for key in items if key in required]
    official = scenario.suite_policy("OfficialSuites") if any(
        items[key]["provider"] in ("managed", "native") for key in checks) else set()
    areas = sorted(by_area)
    return dict(changed=paths, area=areas[0] if len(areas) == 1 else "mixed", areas=areas,
                checks=checks, official=[key for key in checks if key in official],
                unclassified=unclassified, followup=needs)


def authorized_checks(affected, inventory, purpose, allow_native):
    if purpose == "official":
        return affected["checks"]
    official = set(affected["official"])
    return [key for key in affected["checks"] if key not in official and
            (allow_native or inventory[key]["provider"] != "native")]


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


def verified_python_source(observed, *, identity=None):
    root = PROJECT.parent
    with workspace.lease(root, None, read_only=True) as seal:
        workspace_lifecycle.check_seal(root, seal)
        current = digest(root / workspace.SEAL)
        if identity is not None and current != identity:
            raise ValueError("Changed scoped Python workspace")
        executables = set(seal["executables"])
        for key, stamp in observed.items():
            workspace.controlled(key)
            path = workspace.input_path(root, key)
            if (not workspace.is_digest(stamp) or seal["files"].get(key) != stamp or not path.is_file()
                    or bool(path.stat().st_mode & 0o111) != (key in executables) or digest(path) != stamp):
                raise ValueError(f"Changed scoped Python input {key}")
        if scanned := multiplayer.sealed_source_files(observed):
            expected = multiplayer.sealed_source_files(seal["files"])
            current_paths = multiplayer.source_files(PROJECT).keys()
            if scanned != expected or scanned != current_paths:
                raise ValueError("Changed scoped multiplayer source membership during checks")
        return current


def managed_scope(plan, sealed_python=frozenset()):
    selected = set(plan["selected"])
    suites = {key for key in selected if scope(key, plan["inventory"][key]) == "suite"}
    return (plan["profile"] == "targeted" and plan["purpose"] == "local" and bool(suites)
            and selected - suites <= sealed_python)


def managed_inputs(plan, build, projected):
    """Collect the current build, projection and runtime witnesses in repository coordinates."""
    root = PROJECT.parent
    if not projected:
        raise ValueError("Missing managed physical projection inputs")
    observed = dict(projected)

    def add(rows, *, compiler=False):
        for name, stamp in rows.items():
            path = Path(os.path.abspath(PROJECT / name))
            if not path.is_relative_to(root) and compiler:
                # The evaluated compiler key retains SDK inputs separately.
                continue
            key = path.relative_to(root).as_posix()
            if observed.setdefault(key, stamp) != stamp:
                raise ValueError(f"Changed managed input during preparation: {key}")

    add(build["source"]["files"], compiler=True)
    add(scenario.harness())
    suites = [key for key in plan["selected"] if scope(key, plan["inventory"][key]) == "suite"]
    runtime = {path for key in suites for path in scenario.runtime_files(["suite", key], plan["inventory"], 0)}
    runtime.update(PROJECT / key for key in (
        "Tools/check.sh", ROUTING, "Tools/checks.py", "Tools/workspace.py",
        "Tools/workspace_lifecycle.py", "Tools/KitTransfer/source_rights.py",
    ))
    runtime.add(root / workspace.SITUATION_CATALOGUE)
    add(scenario.hashes(runtime))
    return observed


def recheck_managed_inputs(observed, admission):
    root = PROJECT.parent
    expected = admission | observed
    current = {key: workspace.sha(workspace.input_path(root, key)) for key in expected}
    # Patrol inputs are discovered by filename and GUID catalogue. Verify the
    # same list boundary as well as the checks on the files already present.
    patrol = {path.relative_to(root).as_posix() for path in scenario.projections.patrol_inputs(PROJECT)}
    if current != expected or not patrol <= observed.keys():
        raise ValueError("Changed managed input during checks")


def verified_managed_source(observed, admission, *, recheck=False):
    root = PROJECT.parent
    with workspace.lease(root, None, read_only=True) as seal:
        if recheck:
            recheck_managed_inputs(observed, admission)
        scenario.projections.verify_sealed_inputs(root, seal, admission)
        authority = workspace.verify_managed_inputs(root, seal, observed)
        if not workspace.is_digest(authority):
            raise ValueError("Missing scoped managed approval identity")
        return digest(root / workspace.SEAL), seal, authority


def reference(folder, plan):
    """Only compare completed dispatches against the same verified inputs."""
    previous = runner.read(folder / "plan.json")
    summary = runner.read(folder / "summary.json")
    results = runner.read(folder / "results.json")
    if (previous["profile"] != "targeted" or not plan["workspace"] or
            any(previous[k] != plan[k] for k in ("workspace", "build", "assembly", "inventory",
                                                  "capabilities", "affected", "timeout")) or
            previous["selected"] != (authorized_checks(
                plan["affected"], plan["inventory"], previous["purpose"], previous["allowNative"])
                if "official" in plan["affected"] else plan["affected"]["checks"]) or
            summary["complete"] is not True or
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


def dependencies(plan, seal, build, *, managed=None):
    """Derive actual per-provider keys from the verified seal, never --changed."""
    if not workspace.is_digest(seal.get("privateSources")) or (managed and not workspace.is_digest(managed[0])):
        raise ValueError("Missing verified project approval identity")
    policies = plan["inventory"]
    kinds = {k: scope(k, policies[k]) for k in plan["selected"]}
    if managed:
        # Scoped Python providers execute their own reader and assertions on
        # each invocation. A managed observation cannot stand in for them.
        kinds = {key: kind for key, kind in kinds.items() if kind == "suite"}
    files = seal["files"]
    executable = set(seal["executables"])
    def group(predicate):
        return scenario.fingerprint({k: [v, k in executable] for k, v in files.items() if predicate(k)})
    # The opaque approval digest binds the protected reviews and the product
    # manifest. Never put a private grant, receipt or path in a check plan.
    # A reseal may change only prose. A byte-identical copy owned by another
    # workspace may not inherit that workspace's retained results.
    binding = [seal.get(k) for k in ("version", "path", "device", "inode", "owner", "lifecycle")]
    common = [binding, environment(), plan["timeout"], plan.get("purpose"), plan.get("releaseSource")]
    if managed:
        approval, observed = managed
        base = [*common, approval, {k: [stamp, k in executable] for k, stamp in observed.items()}]
    else:
        # Test fixtures may themselves start with test_. Only Python modules
        # are independent providers. Tools also import the release skill scripts.
        tools = group(lambda k: k != VERIFIER and k.startswith(("Crossing/Tools/", "Crossing/Diagnostics/",
                                                               "Crossing/Tests/", "benchmark/", ".agents/skills/"))
                      and not Path(k).match("test_*.py") and Path(k).suffix.lower() not in GUIDE_EXTENSIONS)
        config = group(lambda k: k.startswith(("Crossing/Packages/", "Crossing/ProjectSettings/",
                                              "Crossing/Native/", "Crossing/Rules/"))
                       and Path(k).suffix.lower() not in GUIDE_EXTENSIONS)
        base = [binding, tools, seal["privateSources"], *common[1:]]
    cache, keys = {}, {}
    for key, kind in kinds.items():
        if not kind:
            continue
        if kind == "suite":
            if kind not in cache:
                sdk = scenario.managed.toolchain.resolve("scenario", PROJECT)
                # The frozen runtime includes the app host and JSON runtime
                # settings even when the managed assembly is unchanged.
                cache[kind] = [compiler_inputs(build["source"]), build["outputs"], sdk["versions"]]
                if managed is None:
                    cache[kind].append(scenario.harness())
            # These selectors take no external seed or fixture arguments:
            # scenario.run_case resets switches, and seeds live in Checks sources.
            args = ["suite", key]
            inputs = [cache[kind], args, plan.get("capabilities", {})]
            if managed is None:
                inputs.insert(2, scenario.hashes(scenario.runtime_files(args, policies, 0)))
        elif kind == "syntax":
            if kind not in cache:
                shell = shutil.which("bash")
                if not shell:
                    raise ValueError("Missing Bash for syntax check")
                cache[kind] = digest(Path(shell).resolve(strict=True))
            inputs = [cache[kind], files[repository_key(key)]]
        else:
            if kind not in cache:
                subset = ("Crossing/Assets/", "Crossing/SourceAssets/") if kind == "render" else ("Crossing/",)
                cache[kind] = group(lambda k: k.startswith(subset) and Path(k).suffix.lower() not in GUIDE_EXTENSIONS)
                plugin = PROJECT.parent / workspace.PLUGIN
                if plugin.exists() or plugin.is_symlink():
                    cache[kind] += scenario.projections.digest(plugin)
            inputs = [cache[kind], group(lambda _: True) if key == "skill-shell" else None]
            if policies[key]["provider"] == "python":
                inputs.append(files[repository_key(key)])
        if kind != "syntax" and managed is None:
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
        # reference() has checked the log, assertion markers, histories
        # and ticket set. Bind those results to the requested provider.
        if (row["args"] != ["suite", key] or row["inputs"] or row["status"] != results[key]["status"]
                or row["log"] != results[key]["log"] or str(log) != results[key]["evidence"]
                or row["native"] is not (plan["inventory"][key]["provider"] == "native")):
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
