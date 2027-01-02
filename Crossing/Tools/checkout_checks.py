"""Run local checkout selections using the existing workspace and checks owners."""

import argparse
from collections import Counter
import hashlib
from itertools import permutations
import json
import math
import os
from pathlib import Path
import re
import stat
import subprocess
import sys
import time

import affected
import checks
from feature_evidence import (FOCUS_OPENING_ASSERTIONS, SELECTED_CROSSING, CROSSING_RESULTS, FRONTIER_PAIR, LAND_ADMISSION, DENIAL_OBSERVATIONS, TACTICAL_ROOT, TACTICAL_GROUP, TACTICAL_TARGETS, TACTICAL_SPANS,
                              TACTICAL_DETAIL_SPANS, TACTICAL_DETAIL_COUPLED, PLAY_ORDERS_SPANS,
                              RETAKE_OWNERS, ACTIVE_ROSTER_FRESH, DRILL_MANAGED_CHILDREN, drill_child_name, observed_target_case,
                              ARCHIVE_ASYNC, ARCHIVE_ASYNC_OWNER,
                              LEGAL_EXPLORE, LEGAL_EXPLORE_OWNER, LEGAL_EXPLORE_CHILDREN,
                              WATCH_PRESSURE, WATCH_PRESSURE_OWNER, WATCH_PRESSURE_CHILDREN,
                              FLIGHT_TIMED, FLIGHT_DIRECT, FLIGHT_CASES, TRAIL_OWNER, TRAIL_CASES, TRAIL_GROUPS,
                              SITING_ROOT, SITING_SPANS, SITING_COUPLED, SITING_BANK,
                              SERVICE_SPANS, FAR_SHORE_SERVICES, FAR_SHORE_SERVICE_COUPLED,
                              TRAIL_PROBE_PREDICATES, TRAIL_PROBE_SPANS, TRAIL_PROBE_DIRECT, TRAIL_PROBE_COUPLED,
                              ROLE_SURVEY_DRAWS, LANDING_OBSTACLES, SCOUT_CASES, ROSTER_CASES,
                              DUE_OUTCOME_CASES, ORDER_BATCH_OUTCOME_CASES, SIGHT_ROSTER_DIRECT,
                              NORTH_REPORT_OWNER, NORTH_REPORT_CASES, NORTH_REPORT_ORDERS, MIXED_PUBLICATIONS,
                              MIXED_ENGINE_CONTROLS, MIXED_SCENARIO_CONTROLS,
                              CONTROL_MEMBERS, CONTROL_COUPLED, CONTROL_ROOTS, CONTROL_SPANS, DIRECT_CONTROLS,
                              SPECIALIST_BRIDGES, specialist_spans,
                              STANDING_PREFIX, standing_contracts, ENDINGS_ROOT, ENDINGS_PREFIX,
                              ENDINGS_SPANS, ENDINGS_OWNERS, ENDINGS_BINDINGS,
                              RIDGE_FOCUS_COUPLED, REACH_COUPLED, ESTUARY_COUPLED, BEACH_CONVOY, FREIGHT_TICKET, CARRYING_ROOT,
                              DOCK_ORDERS, DOCK_AT_READY, GUARD_SCREEN_CASE, REACH_COMMAND_SERVICE, interval_orders,
                              FOCUS_SUPPLY_SPANS, FOCUS_SUPPLY_COUPLED, FOCUS_SUPPLY_SHORT,
                              FOCUS_ENGINEERING_SPANS, FOCUS_ENGINEERING_COUPLED, FOCUS_COLLAPSE,
                              FOCUS_GAMEPLAY_ROOT, FIELD_ANGLES, FIELD_ANGLE_SPANS, REACH_ROOT, WORKS_RECOVERY,
                              WORKS_RECOVERY_SPANS, DOCTRINE, DOCTRINE_SPANS, LIVE_OPENING_CUT_TICK,
                              LIVE_OPENING_DECISION_TICK, LIVE_OPENING_SPANS, doctrine_spans, observed_span_case,
                              verify_observations)
import editor_pipeline
import scenario
import workspace
import workspace_lifecycle


ROOT = scenario.PROJECT.parent
CATALOGUE = "Crossing/Tools/checkout_inventory.json"
GAMEPLAY_TICKS_PER_SECOND = 240


def record(path):
    return json.loads(workspace.input_path(path.parent, path.name).read_bytes(), object_pairs_hook=workspace.unique)


def private_directory(path):
    info = path.lstat()
    workspace.require(path.is_absolute() and path.resolve() == path and stat.S_ISDIR(info.st_mode)
                      and info.st_uid == os.getuid() and not info.st_mode & 0o077,
                      "Expected a direct, owner-private run parent")


def command(root, *args, env=None, capture=False):
    return subprocess.run([root / "Crossing/Tools/check.sh", *args], cwd=root, env=env,
                          check=True, stdout=subprocess.PIPE if capture else None).stdout


def checkout(opts):
    env = dict(os.environ, DOTNET_CLI_HOME=str(opts.run_dir / "dotnet"))
    if (ROOT / workspace.SEAL).is_file():
        return ROOT, env
    git_dir = ROOT / ".git"
    workspace.require(git_dir.is_dir() and git_dir.resolve() == git_dir
                      and not any(os.path.lexists(git_dir / key)
                                  for key in ("objects/info/alternates", "commondir")),
                      "Expected a direct checkout with a self-contained Git object store")
    git_env = dict({key: value for key, value in env.items() if not key.startswith("GIT_")},
                   GIT_CONFIG_GLOBAL=os.devnull, GIT_CONFIG_NOSYSTEM="1",
                   GIT_ALLOW_PROTOCOL="", GIT_NO_REPLACE_OBJECTS="1", GIT_OPTIONAL_LOCKS="0")
    git = ["/usr/bin/git", "-C", ROOT, "--no-lazy-fetch", "-c", "core.fsmonitor=false"]
    identity = subprocess.check_output([*git, "rev-parse", "--verify", "HEAD"],
                                       env=git_env, timeout=15, text=True).strip()
    remotes = subprocess.check_output([*git, "remote"], env=git_env, timeout=15)
    changes = subprocess.check_output(
        [*git, "status", "--porcelain=v1", "--untracked-files=all", "--ignored"], env=git_env, timeout=30)
    index = subprocess.check_output([*git, "ls-files", "-v", "-z"], env=git_env, timeout=30)
    workspace.require(identity == opts.revision and not changes and not remotes and index
                      and all(entry.startswith(b"H ") for entry in index.split(b"\0")[:-1]),
                      "Expected the clean exact tracked checkout")
    os.environ["CROSSING_WORKSPACE_HOME"] = env["CROSSING_WORKSPACE_HOME"] = str(opts.run_dir / "registry")
    git_env["CROSSING_WORKSPACE_HOME"] = env["CROSSING_WORKSPACE_HOME"]
    project = opts.run_dir / "project"
    subprocess.run([ROOT / "Crossing/Tools/python.sh", "-B", "Crossing/Tools/workspace.py",
                    "create", project, "--rev", opts.revision, "--retention", "disposable"],
                   cwd=ROOT, env=git_env, check=True, stdout=subprocess.DEVNULL)
    return project, env


def plan(root, args, env):
    return json.loads(command(root, *args, "--plan", env=env, capture=True),
                      object_pairs_hook=workspace.unique)


def non_suite_inventory(catalogue, providers, selected, files, *, allow_native):
    portable = set(catalogue["scope"]["portable"])
    official = scenario.suite_policy("OfficialSuites")
    routes, blocked = {}, {}
    workspace.require(catalogue["nonSuiteRouteColumns"] == ["originalId", "sourceFile", "owner", "admission", "binding"],
                      "Unknown non-suite checkout inventory format")
    for route, source, owner, scope, binding in catalogue["nonSuiteRoutes"]:
        workspace.require(route.startswith("tool:public/") and route not in routes and
                          source.startswith("Crossing/") and source in files
                          and isinstance(owner, str) and bool(owner),
                          f"Invalid or duplicate non-suite route {route}")
        routes[route] = dict(source=source, owner=owner, scope=scope, **binding)
        if scope not in portable:
            workspace.require(set(binding) == {"held"} and bool(binding["held"]),
                              f"Missing explicit hold for {route}")
            continue
        if "blocked" in binding:
            workspace.require(set(binding) <= {"blocked", "heldEffect"} and bool(binding["blocked"]),
                              f"Invalid unresolved binding for {route}")
            blocked[route] = binding["blocked"]
            continue
        provider = binding.get("provider")
        workspace.require(set(binding) <= {"provider", "witness", "runner", "heldEffect", "sharedRun"} and
                          bool(binding.get("witness")) and provider in providers and provider not in official,
                          f"Invalid executable binding for {route}")
        execution = providers[provider]["provider"]
        workspace.require(binding.get("runner") == ("native" if execution == "native" else None),
                          f"Wrong runner class for {route}")
        if execution == "native" and not allow_native:
            blocked[route] = "native-checks runner not selected"
        elif provider not in selected:
            blocked[route] = f"required local provider {provider} is not selectable"
    originals = {key for key in catalogue["originalR4ModeIds"]
                 if key.startswith(("tool:public/scenarios/", "tool:public/dispatch/X/CheckFamilies/"))}
    workspace.require(originals == routes.keys(), "Missing or extra non-suite scenario routes")
    return routes, blocked


def inventory(catalogue, providers):
    expected = catalogue["inventory"]
    workspace.require(catalogue["schema"] == 1 and expected.keys() == providers.keys()
                      and all(all(providers[key].get(field) == value for field, value in row.items())
                              for key, row in expected.items()),
                      "Tracked checkout catalogue differs from actual check discovery")
    portable = set(catalogue["scope"]["portable"])
    official = scenario.suite_policy("OfficialSuites")
    held = sorted(official & providers.keys())
    known_classes = portable | set(catalogue["scope"]["held"])
    workspace.require(all(row[4] in known_classes for row in catalogue["managedRoutes"])
                      and all(row[5] in known_classes for row in catalogue["editorTests"])
                      and all(row[3] in known_classes for row in catalogue["nonSuiteRoutes"]),
                      "Unknown portable or held checkout classification")
    # Frozen pre-conversion cases are independent of today's provider list.
    # Losing a subcase must fail even when another case still uses its parent.
    rows = catalogue["managedRoutes"]
    admissions = {row[0]: row[4] for row in rows}
    workspace.require(len(admissions) == len(rows) and all(
        key.startswith("case:public/" + provider + "/") and owner and source.startswith("Crossing/")
        and (mode == "official-aggregate-held") == (provider in official)
        for key, provider, owner, source, mode, _ in rows), "Invalid or duplicate managed case")
    frozen = catalogue["originalManagedAdmissions"]
    ids = [key for keys in frozen.values() for key in keys]
    workspace.require(ids and len(ids) == len(set(ids)) and all(
        admissions.get(key) == mode for mode, keys in frozen.items() for key in keys),
        "Missing or reclassified original managed case")
    suite_keys = {key for key, row in providers.items() if row["provider"] in {"managed", "native"}}
    workspace.require({row[1] for row in catalogue["managedRoutes"]} == suite_keys,
                      "Missing or substituted compiled suite classifications")
    managed = {row[1] for row in catalogue["managedRoutes"] if row[4] in portable}
    selected = sorted(key for key, row in providers.items() if key not in official and
                      (key in managed or row["provider"] in {"python", "atlas", "shell", "control", "blender", "examples"}))
    # The dispatcher does not yet establish these cases through local suite selectors.
    # Record their exact stable IDs instead of treating a selected parent as proof.
    blocked = {row[0]: "requires a local case route" for row in catalogue["managedRoutes"]
               if row[4] in portable and row[1] not in selected}
    gameplay = reviewed_gameplay(catalogue, admissions)
    supplemental = gameplay["supplemental"]
    gameplay["dispatchCoverage"] = managed_dispatch_coverage(
        catalogue, providers, gameplay["reviewedRoots"] + supplemental["reviewedRoots"])
    gameplay["openingCoverage"] = opening_inventory(catalogue, official)
    gameplay["nonSuiteCases"] = non_suite_gameplay_cases()
    bind_original_roots(gameplay["dispatchCoverage"], catalogue)
    # Freeze the requested ordinary scope before dispatch. Official openings
    # and long services remain inventoried under their own commission.
    ordinary = sum(c["gameplayDue"] and c["admission"] == "ordinary" for c in gameplay["nonSuiteCases"])
    services = sum(len(row.get("knownGameplayCases", ())) for row in
                   gameplay["dispatchCoverage"]["originalRootDispositions"].values())
    gameplay["ordinaryDue"] = len(gameplay["caseBindings"]) + ordinary + services
    account_gameplay_timing(gameplay, {})
    return selected, held, blocked, gameplay


def verify_dispatch(folder, expected, root, seal):
    dispatch = record(folder / "plan.json")
    results = record(folder / "results.json")
    summary = record(folder / "summary.json")
    selected = expected["selected"]
    seal_id = workspace.sha(root / workspace.SEAL)
    workspace.require(all(dispatch[k] == expected[k] for k in ("profile", "purpose", "inventory",
                                                             "selected", "build", "assembly", "pythonCases"))
                      and dispatch.get("workspace") == seal_id == expected.get("workspace")
                      and expected.get("invocation") == dispatch.get("invocation") == str(folder)
                      and dispatch.get("affected") == expected.get("affected")
                      and dispatch.get("capabilities") == expected.get("capabilities")
                      and summary["plan"] == workspace.sha(folder / "plan.json")
                      and summary["results"] == workspace.sha(folder / "results.json")
                      and list(results) == selected and summary["complete"] is True
                      and all(type(summary[key]) is int for key in ("requested", "passed", "failed"))
                      and summary["requested"] == len(results) == summary["passed"]
                      and summary["failed"] == 0 and not summary["missing"] and not summary["blocker"],
                      "Incomplete, stale or inconsistent checkout execution")
    python_providers = {key for key in selected if expected["inventory"][key]["provider"] in {"python", "atlas"}}
    workspace.require(expected["pythonCases"].keys() == python_providers, "Missing tracked Python assertions")
    for key, row in results.items():
        log = Path(row["evidence"])
        workspace.require(type(row["status"]) is int and row["status"] == 0 and "origin" not in row
                          and log.is_relative_to(folder)
                          and workspace.sha(workspace.input_path(folder, str(log.relative_to(folder)))) == row["log"],
                          f"Invalid current result for {key}")
        if key in python_providers:
            path = checks.provider_key(key)
            digest = seal["files"][path]
            cases = expected["pythonCases"][key]
            observed = checks.unit_report(log, key, digest, cases)
            workspace.require(bool(observed) and observed == row.get("python") and bool(cases)
                              and sorted(observed["executed"]) == cases
                              and [test["id"] for test in observed["results"]] == cases
                              and all(test["status"] == "passed" for test in observed["results"])
                              and checks.unit_completed(log, digest)
                              and workspace.sha(workspace.input_path(root, path)) == digest,
                              f"Incomplete, stale or skipped Python assertions for {key}")
    return results


def migrated_case_bindings(catalogue, provider):
    columns = ["originalRoot", "case", "body", "argument", "compiledSelector", "assertions"]
    workspace.require(catalogue["migratedManagedCaseColumns"] == columns,
                      "Unknown migrated managed case format")
    prefix = "case:public/" + provider + "/"
    frozen = {key for key in catalogue["originalManagedAdmissions"]["ordinary"] if key.startswith(prefix)}
    bindings = [row for row in catalogue["migratedManagedCases"] if row[0].startswith(prefix)]
    cases = {(root, name): selector for root, name, _, _, selector, _ in bindings}
    workspace.require(frozen and {root for root, _ in cases} == frozen
                      and len(cases) == len(set(cases.values())) == len(bindings),
                      f"Invalid original managed case bindings for {provider}")
    for root, name, body, argument, selector, assertions in bindings:
        owner, _, method = body.rpartition(".")
        child = method if argument is None else f"{method}/seat-{argument}"
        suffix = method if argument is None else f"{method}.Seat{argument}"
        original_owner = root.removeprefix(prefix).rpartition(".")[0]
        workspace.require(owner == original_owner and re.fullmatch(r"[A-Za-z][A-Za-z0-9_]*", method)
                          and (argument is None or type(argument) is int and argument >= 0)
                          and name == child and selector == f"{provider}.{suffix}"
                          and isinstance(assertions, list) and assertions
                          and all(re.fullmatch(r"[a-z0-9][a-z0-9-]*", item) for item in assertions)
                          and len(set(assertions)) == len(assertions),
                          f"Invalid assertion ownership for {root}/{name}")
    return cases


ACTOR_STATE_ROOT = "case:public/SCENARIOS/DuelChecks.ActorStateChecks"
LAND_EVACUATION = (ACTOR_STATE_ROOT, "SavedActorAdmissionChecks/shelter-evacuate")
LAND_PAID_TICKET = (ACTOR_STATE_ROOT, "SavedActorAdmissionChecks/paid-ticket-private")
POWER_CUT = re.compile(r"SCENARIOS\.DuelChecks\.PowerCut\.(Clinic|Kiln)\.([01])")


STANDING_CONTRACTS = {STANDING_PREFIX + suffix: ((FOCUS_GAMEPLAY_ROOT, f"StandingChecks/{predicate}"), spans)
                      for predicate, suffix, spans in standing_contracts()}
STANDING_SELECTORS = {key: selector for selector, (key, _) in STANDING_CONTRACTS.items()}
STANDING_DIRECT = {key: selector for selector, (key, spans) in STANDING_CONTRACTS.items() if not spans}


def shared_span_owners(selector):
    if selector == DRILL_MANAGED:
        return DRILL_SPANS
    if selector in WORLD_INTERVALS:
        return WORLD_INTERVALS[selector]
    if selector in CONTROL_SPANS:
        return CONTROL_SPANS[selector]
    if selector in PLAY_ORDERS_SPANS:
        return PLAY_ORDERS_SPANS[selector]
    if selector in FOCUS_ENGINEERING_SPANS:
        return FOCUS_ENGINEERING_SPANS[selector]
    if selector in TACTICAL_DETAIL_SPANS:
        return TACTICAL_DETAIL_SPANS[selector]
    if selector in FOCUS_SUPPLY_SPANS:
        return FOCUS_SUPPLY_SPANS[selector]
    if selector in SITING_SPANS:
        return SITING_SPANS[selector]
    if selector in SERVICE_SPANS:
        return SERVICE_SPANS[selector]
    if selector in ENDINGS_OWNERS:
        return ENDINGS_OWNERS[selector]
    if selector in STANDING_CONTRACTS:
        key, spans = STANDING_CONTRACTS[selector]
        return {key: spans} if spans else {}
    if selector == FIELD_ANGLES:
        return FIELD_ANGLE_SPANS
    if selector == WORKS_RECOVERY:
        return WORKS_RECOVERY_SPANS
    if selector in DOCTRINE_SPANS:
        return DOCTRINE_SPANS[selector]
    if selector in LIVE_OPENING_SPANS:
        return LIVE_OPENING_SPANS[selector]
    if selector == TACTICAL_GROUP:
        return TACTICAL_SPANS
    if selector == LAND_ADMISSION:
        return {LAND_EVACUATION: ("evacuation-and-paid-ticket",)}
    power = POWER_CUT.fullmatch(selector)
    if power:
        site, seat = power[1].lower(), power[2]
        root = "case:public/SCENARIOS/DuelChecks.PowerCut"
        return {(root, f"{site}/seat-{seat}/doctrine-{branch}"):
                tuple(f"power-cut-{site}-{seat}/doctrine-{branch}{arm}" for arm in ("", "/no-raid"))
                for branch in (1, 2)}
    return flight_trail_span_owners(selector)


def reviewed_probe_suffix(owner, predicate, children):
    """Resolve only original probes and explicit argument dimensions."""
    if owner == "DuelChecks.TacticalIntegration" and predicate.startswith("TacticalTargets/"):
        workspace.require(predicate in TACTICAL_TARGETS, f"Unknown tactical target {predicate}")
        return TACTICAL_TARGETS[predicate][0].split(".", 1)[1]
    if owner == "DuelChecks.MatchStateChecks":
        mode = {"watch": "Watch", "solo": "Solo", "compact": "Compact", "held-out": "HeldOut"}.get(predicate)
        workspace.require(mode is not None, f"Unknown continuation mode {predicate}")
        return f"{owner}.{mode}"
    if owner == "DuelChecks.ActorStateChecks":
        # Evacuation and the second paid-ticket assertion share one running
        # game. Only the first owns the measured execution.
        match predicate:
            case "SavedActorCapacityChecks/board-home": branch = "Bunks"
            case "SavedActorCapacityChecks/ferry-ramp-and-loss": branch = "Ferry"
            case "SavedActorAdmissionChecks/shelter-evacuate": branch = "LandAdmission"
            case "SavedActorAdmissionChecks/paid-ticket-private": return None
            case "SavedActorAdmissionChecks/retuned-refund": branch = "RetunedRefund"
            case "SavedActorAdmissionChecks/refit-return": branch = "Refit"
            case "packed-workshop": branch = "Freight"
            case "SnapshotFields": branch = "SnapshotFields"
            case _: raise ValueError(f"Unknown reviewed actor-state predicate {predicate}")
        return f"{owner}.{branch}"
    if owner == "DuelChecks.ScoutOrders":
        if predicate == "PrivateLanding":
            return owner + ".PrivateLanding"
        match = re.fullmatch(r"(Approaches|Landing|BlockedLanding|Defended|Priority|Remembered|LegacyRemembered)/seat-([01])",
                             predicate)
        workspace.require(match is not None, f"Unknown reviewed gameplay predicate for {owner}/{predicate}")
        return f"{owner}.{match[1]}.{match[2]}"
    axes = {
        "DuelChecks.PowerCut": r"(clinic|kiln)/seat-([01])/doctrine-[12]",
        "DuelChecks.BayTraffic": r"(procession|mover)/seat-([01])",
        "DuelChecks.FactionDenial": r"(normal|fast)/seat-([01])",
    }
    if owner in axes:
        match = re.fullmatch(axes[owner], predicate)
        workspace.require(match is not None, f"Unknown reviewed gameplay predicate for {owner}/{predicate}")
        suffix = f"{owner}.{match[1].capitalize()}.{match[2]}"
        # A reported parent pass is not an independently issued arm.
        return suffix if children else None
    if children:
        suffix = f"{owner}.{predicate.replace('/', '.')}"
        candidates = {name for name in (predicate, suffix) if name in children}
        workspace.require(len(candidates) <= 1, f"Ambiguous reviewed gameplay predicate for {owner}/{predicate}")
        # The untimed aggregate replays the same denial arms as SCENARIOS.
        # Keep it visible without assigning a second measured admission.
        if candidates == {"DuelChecks.FactionOpponent.Denial"}:
            return None
        return next(iter(candidates), None)
    return owner if predicate in (owner, owner.rsplit(".", 1)[-1]) else None


FLIGHT_OWNER = "DuelChecks.FlightContacts"
FLIGHT_ROOT = f"case:public/FLIGHT_CONTACTS/{FLIGHT_OWNER}"
TRAIL_ROOT = f"case:public/TRAIL/{TRAIL_OWNER}"
FLIGHT_TRAIL_BINDINGS = {(FLIGHT_ROOT, name): selector for selector, name in FLIGHT_CASES.items()} | {
    (TRAIL_ROOT, name): selector for selector, (name, _) in TRAIL_CASES.items()} | {
    (TRAIL_ROOT, name): selector for selector, cases in TRAIL_PROBE_SPANS.items() for name in cases}


def flight_trail_span_owners(selector):
    if selector in TRAIL_PROBE_SPANS:
        return {(TRAIL_ROOT, name): spans for name, spans in TRAIL_PROBE_SPANS[selector].items()}
    if selector in FLIGHT_CASES:
        name = FLIGHT_CASES[selector]
        return {(FLIGHT_ROOT, name): (name,)} if name in FLIGHT_TIMED else {}
    if selector in TRAIL_CASES:
        name, span = TRAIL_CASES[selector]
        return {(TRAIL_ROOT, name): (span,)}
    return {}


ACTIVE_ROSTER_OWNER = "DuelChecks.ActiveRosterChecks"
DRILL_MANAGED_ROOT = "case:public/DRILL/Managed"
DRILL_MANAGED = "DRILL.Managed"
# These two controls issue orders without advancing the simulation. Both
# remain due and neither gets a speed observation from its neighbours.
DRILL_SPANS = {(DRILL_MANAGED_ROOT, predicate): (drill_child_name(title),)
               for predicate, (title, _, _) in DRILL_MANAGED_CHILDREN.items()
               if predicate not in ("Warning", "Reversal")}
WATCH_PRESSURE_ROOT = f"case:public/{WATCH_PRESSURE}/{WATCH_PRESSURE_OWNER}"
# One invocation and clock, with independent checks for every original predicate.
COUPLED_CHILDREN = {
    **{f"case:public/{provider}/{owner}": (f"{provider}.{owner}", names)
       for provider, (owner, names) in (MIXED_PUBLICATIONS | MIXED_ENGINE_CONTROLS).items()},
    DRILL_MANAGED_ROOT: (DRILL_MANAGED, tuple(DRILL_MANAGED_CHILDREN)),
    f"case:public/{ARCHIVE_ASYNC}/{ARCHIVE_ASYNC_OWNER}": (
        f"{ARCHIVE_ASYNC}.{ARCHIVE_ASYNC_OWNER}", ("held-writer-terminal",)),
    WATCH_PRESSURE_ROOT: (f"{WATCH_PRESSURE}.{WATCH_PRESSURE_OWNER}", WATCH_PRESSURE_CHILDREN),
    f"case:public/{LEGAL_EXPLORE}/{LEGAL_EXPLORE_OWNER}": (
        f"{LEGAL_EXPLORE}.{LEGAL_EXPLORE_OWNER}", LEGAL_EXPLORE_CHILDREN),
}
# Only these leaves of each larger owner share an invocation. Each leaf
# must prove its own ordered predicates without claiming a clock per arm.
COUPLED_PROBES = {
    TACTICAL_ROOT: TACTICAL_DETAIL_COUPLED,
    FOCUS_GAMEPLAY_ROOT: {**RIDGE_FOCUS_COUPLED, **FOCUS_ENGINEERING_COUPLED},
    REACH_ROOT: REACH_COUPLED,
    **{f"case:public/SCENARIOS/{selector.split('.', 1)[1]}": {selector: names}
       for selector, names in MIXED_SCENARIO_CONTROLS.items()},
    "case:public/ESTUARY/Checks.Estuary": ESTUARY_COUPLED,
    TRAIL_ROOT: {key: children for key, children in TRAIL_PROBE_COUPLED.items() if children},
    SITING_ROOT: {SITING_BANK: SITING_COUPLED},
    "case:public/" + FAR_SHORE_SERVICES.replace(".", "/", 1): {FAR_SHORE_SERVICES: FAR_SHORE_SERVICE_COUPLED},
}
for _selector, _names in CONTROL_COUPLED.items():
    if _names:
        _probes = COUPLED_PROBES.setdefault(CONTROL_ROOTS[_selector], {})
        workspace.require(_selector not in _probes, f"Duplicate observed owner for {_selector}")
        _probes[_selector] = _names

# Every child must be observed. Only independent, advancing matches
# own a clock. Orders at the ready cursor remain coupled assertions.
WORLD_INTERVALS = {
    selector: {(root, name): (name,) for name in names if name not in DOCK_AT_READY}
    for root, probes in COUPLED_PROBES.items() for selector, names in probes.items()
    if selector in (BEACH_CONVOY, FREIGHT_TICKET, DOCK_ORDERS, GUARD_SCREEN_CASE, REACH_COMMAND_SERVICE)
}

ACTIVE_ROSTER_ROOT = f"case:public/ACTIVE_ROSTER/{ACTIVE_ROSTER_OWNER}"
ACTIVE_ROSTER_SEAT_CASES = {
    "unequal-combined-activity": "Combined",
    "movement-and-ordered-waypoints": "Movement",
    "renewal-half-column": "RenewalHalf",
    "renewal-recorded-journey": "HarvestJourney",
    "fresh-worker-and-private-history": "FreshWatch",
}
ACTIVE_ROSTER_SHORT = {"combined-shared-grants": "SharedGrants", "combined-capture-and-transit": "Capture"}
ACTIVE_ROSTER_BINDINGS = {
    **{f"{predicate}/{seats}": f"{family}.{seats}" for predicate, family in ACTIVE_ROSTER_SEAT_CASES.items()
       for seats in (2, 8)},
    "renewal-full-column/8": "RenewalFull.8",
    "paid-watch-damage-window": "FreshWatch.2",
    "packed-eight-seat-crossfire": "PackedCrossfire",
    **ACTIVE_ROSTER_SHORT,
}
ACTIVE_ROSTER_PAID = (ACTIVE_ROSTER_ROOT, "paid-watch-damage-window")
SHORT_RETAKE_CASES = {"RETAKE_CAP", "RETAKE_SIEGE", "RETAKE_HEAVY", "RETAKE_CASH"}


def focus_gameplay_aliases():
    # The frozen Focus probe invokes these same methods with the same inputs.
    # Keep its assertions and route visible; the standalone owner counts them.
    def identity(provider, owner, name):
        return f"case:public/{provider}/DuelChecks.{owner}", name

    for case in ("RidgePaidWork", "RidgeActiveTimers", "RidgeLastLoads", "RidgeSightAndFire",
                 "RidgeDeckSightAndFire", "RidgeHiddenShot"):
        yield (FOCUS_GAMEPLAY_ROOT, f"RidgeAdminV2/{case}", *identity("ESTUARY", "RidgeAdminV2", case))
    for seat in range(2):
        for source, provider, owner, target in (
                ("FieldProjectChecks", "DEPOT_STATE", "FieldProjectChecks", "FieldProject"),
                ("RecoveryEdges", "RIDGE_ROLES", "Endings", "RecoveryEdges"),
                ("BrokenSupply", "TACTICS", "BrokenSupply", "depot-loss"),
                ("DetectorService", "TACTICS", "DetectorService", "detector")):
            yield (FOCUS_GAMEPLAY_ROOT, f"{source}/seat-{seat}", *identity(provider, owner, f"{target}/seat-{seat}"))
        for source, target in (("work-0", "simultaneous"), ("work-build-minus-1", "one-short"),
                               ("work-build", "complete")):
            yield (FOCUS_GAMEPLAY_ROOT, f"TerminalVolley/{source}/seat-{seat}",
                   *identity("RIDGE_ROLES", "Endings", f"TerminalVolley/seat-{seat}/{target}"))
        for flank, approach in (("false", "frontal"), ("true", "flank")):
            yield (FOCUS_GAMEPLAY_ROOT, f"Woodland/flank-{flank}/seat-{seat}",
                   *identity("TACTICS", "Woodland", f"edge/bank-{seat}-{approach}"))
    for phase in ("dawn", "clear"):
        yield (FOCUS_GAMEPLAY_ROOT, "DuelChecks.LastWatch", *identity("RIDGE_ROLES", "Endings", f"LastWatch/{phase}"))


ORDER_BATCH_IDENTITY = ("case:public/ENGAGEMENT/EngagementChecks.Run", "OrderBatches")
# The original obligation has two three-world steps and three direct checks.
ORDER_BATCH_CASES = {selector: 3 if selector.endswith(("Travel", "PursuitStep")) else 0
                     for selector in ORDER_BATCH_OUTCOME_CASES}
ROSTER_AI_PROVIDER = "ROSTER_AI_ORDERS"
ROSTER_AI_OWNER = "DuelChecks.RosterAIOrders"
ROSTER_AI_ROOT = f"case:public/{ROSTER_AI_PROVIDER}/{ROSTER_AI_OWNER}"
ROSTER_AI_ARMS = {
    "OpeningIncome": ("OpeningIncome.IndependentAssigned", "OpeningIncome.IndependentReversed",
                      "OpeningIncome.SharedAssigned", "OpeningIncome.SharedReversed"),
    "RosterOpeningOrders": ("RosterOpeningOrders", "RosterOpeningOrders.Yard"),
}
ROSTER_AI_BUNDLES = {(ROSTER_AI_ROOT, predicate): tuple(f"{ROSTER_AI_PROVIDER}.{arm}" for arm in arms)
                     for predicate, arms in ROSTER_AI_ARMS.items()}


def compiler_partition_parent(root, predicate):
    """The frozen admission and predicate, never the proposed selector, own the leaf."""
    owner = root.rsplit("/", 1)[-1]
    family, separator, _ = predicate.partition("/")
    return "DuelChecks." + family if separator and owner == "DuelChecks.RidgeFocus" else owner


def compiler_partition_suffix(root, predicate):
    parent = compiler_partition_parent(root, predicate)
    digest = hashlib.sha256((root + "\0" + predicate).encode("utf-8")).hexdigest()[:20]
    return f"{parent}.Original.{digest}"


ROLE_SURVEY_ROOT = "case:public/ROLE_SURVEY/NetworkChecks.RoleSurvey"
OPPOSED_COAST_ROOT = "case:public/OPPOSED_COAST/DuelChecks.OpposedCoast"
COAST_OPENING_ROOT = "case:public/COAST_OPENING/DuelChecks.CoastOpening"
COAST_EXPEDITION_OWNER = "DuelChecks.CoastExpedition"
COAST_EXPEDITION_ROOT = f"case:public/COAST_EXPEDITION/{COAST_EXPEDITION_OWNER}"
COAST_EXPEDITION_COUNTERPART = f"case:public/RIDGE_OPENINGS/{COAST_EXPEDITION_OWNER}"
COAST_EXPEDITION_BINDINGS = {
    "ferry-recovery/seat-0": "FerryRecovery.0",
    "ferry-recovery/seat-1": "FerryRecovery.1",
    "detached-ramp": "DetachedRamp",
    "autonomous-expedition": "AutonomousExpedition",
}
COAST_OPENING_BINDINGS = {
    "alternate-ferry-pickup": "AlternateFerryPickup",
    "off-chart/detached-615C-seat-1": "OffChart.Detached615",
    "off-chart/mainland-68231C-seat-0": "OffChart.Mainland68231.0",
    "off-chart/mainland-68231C-seat-1": "OffChart.Mainland68231.1",
    "off-chart/mainland-0C-seat-1": "OffChart.Mainland0.1",
    "short-haul/real-paid-cycle": "ShortHaul",
    "investment/seat-0": "CoastInvestment.0",
    "investment/seat-1": "CoastInvestment.1",
}
COAST_OPENING_CONTROLS = {"WoodedShelf", "Apron", "CoveredShoal", "ClosedShortLane", "ShortHaulStaged",
                         "ShortHaulHiddenDeparture", "CoveredRegion", "OffChart.Detached615Wide"}
ROLE_SURVEY_FIXED = ("OccupiedWorkshopApproach", "RotatedRamp")
ROLE_SURVEY_DRAW_MODES = ("Open", "Fog")
COAST_JOURNEYS = {"exchange": "Exchange", "channel-choice": "ChannelChoice",
                  "port-recovery": "PortRecovery", "cover-cargo": "CoverCargo"}
ROLE_COAST_BINDINGS = {
    **{(ROLE_SURVEY_ROOT, name): name for name in ROLE_SURVEY_FIXED},
    **{(COAST_OPENING_ROOT, name): suffix for name, suffix in COAST_OPENING_BINDINGS.items()},
    **{(OPPOSED_COAST_ROOT, f"{name}/seat-{seat}"): f"{method}.{seat}"
       for name, method in COAST_JOURNEYS.items() for seat in (0, 1)},
    **{(OPPOSED_COAST_ROOT, f"landing/seat-{seat}/{hull.lower()}"): f"Landing.{seat}.{hull}"
       for seat in (0, 1) for hull in LANDING_OBSTACLES},
}
ROLE_COAST_TICKETS = {
    ROLE_SURVEY_ROOT: {*ROLE_SURVEY_FIXED, *(f"{mode}.{draw}" for mode in ROLE_SURVEY_DRAW_MODES
                                            for draw in range(ROLE_SURVEY_DRAWS))},
    COAST_OPENING_ROOT: set(COAST_OPENING_BINDINGS.values()) | COAST_OPENING_CONTROLS,
    OPPOSED_COAST_ROOT: {"SharedBerth", *(suffix for (root, _), suffix in ROLE_COAST_BINDINGS.items()
                                         if root == OPPOSED_COAST_ROOT)},
}


# These original predicates each run one existing, independent ticket.
# Use the delegates' actual seat, survey and width arguments. Other predicates
# in the same groups can still require shared or separately qualified evidence.
BOARD_LIBRARY_ROOT = "case:public/BOARD_LIBRARY/DuelChecks.BoardLibraryChecks"
BOARD_LIBRARY_LIVE = "deposit-activation"
BOARD_LIBRARY_SHORT = (
    "private-deposit-geometry", "occupied-deposit", "private-travel", "survey-records", "fresh-coast.inlet-1C",
    *(f"fresh-coast.seed-{seed}{width}" for seed in (-2147483648, -76039, 2147483647) for width in ("W", "C")),
    "saved-boards",
)
# These ordinary controls joined Board Library after the original freeze.
BOARD_LIBRARY_SUPPLEMENTAL = ("deposit-access", "occupied-crew")

NORTH_REPORT_ROOT = f"case:public/NORTH_REPORT/{NORTH_REPORT_OWNER}"
NORTH_REPORT_DIRECT = {f"NORTH_REPORT.{name}" for name in NORTH_REPORT_CASES} - {NORTH_REPORT_ORDERS}
OPENING_SITING = ("case:public/SITING/DuelChecks.SiteTrial", "CompactCrossing")
STANDARD_LIVE_ECONOMY = ("case:public/STANDARD/DuelChecks.StandardChecks", "LiveEconomy")
DIRECT_GAMEPLAY_BINDINGS = {
    **{(BOARD_LIBRARY_ROOT, name): name for name in (*BOARD_LIBRARY_SHORT, BOARD_LIBRARY_LIVE)},
    **{(NORTH_REPORT_ROOT, name): name for name in NORTH_REPORT_CASES},
    OPENING_SITING: "DuelChecks.SiteTrial.CompactCrossing",
    **{("case:public/SCENARIOS/DuelChecks.RecordedCrossings", f"Crossing{arm}"):
       f"DuelChecks.Crossing{arm}" for arm in ("First", "Second")},
    **{("case:public/FRONTIER/DuelChecks.FrontierArea", f"FrontierClaims/{seed}/{width.lower()}"):
       f"DuelChecks.FrontierArea{seed}{width}" for seed in (68231, 615) for width in ("Wide", "Compact")},
    **{(REACH_ROOT, f"ReachOrders/{seat}"): f"DuelChecks.ReachOrders{arm}"
       for seat, arm in enumerate(("First", "Second"))},
    **{("case:public/SITING/DuelChecks.SiteTrial", f"FreeSites/{probe}/{seat}"):
       f"DuelChecks.SiteTrial.{probe}.{seat}" for probe in ("FreeReservations", "FreeMemory")
       for seat in (0, 1)},
    (TACTICAL_ROOT, "TacticalCrew"): "DuelChecks.TacticalCrew",
}


def sight_roster_identity(selector, owner):
    provider, _, name = selector.partition(".")
    return f"case:public/{provider}/{owner}", name


SIGHT_ROSTER_BINDINGS = {sight_roster_identity(selector, owner): selector
                        for selector, owner in SIGHT_ROSTER_DIRECT.items()}


SITUATION_CONTROL_ROOT = "case:public/SCENARIOS/Scenario.SituationChecks"
SITUATION_CONTROL_CASES = ("paid-worker-fork-cancel-and-step", "authored-gather-commission-and-refund",
                           "three-seat-grant-and-step")


def registered_control(selector, root, routes):
    # Some original predicates have since been registered directly. The
    # invocation remains owned by its own method in the same source file.
    current = "case:public/" + selector.replace(".", "/", 1)
    if selector not in CONTROL_ROOTS or CONTROL_ROOTS[selector] != root or current == root:
        return False
    return (current in routes and routes[current][1] == routes[root][1]
            and routes[current][3:5] == routes[root][3:5] and routes[current][4] == "ordinary"
            and not routes[current][5])


def reviewed_gameplay(catalogue, admissions):
    """Report the independently reviewed subset without treating routes as a complete denominator."""
    review = catalogue["reviewedGameplayDue"]
    bindings = migrated_case_bindings(catalogue, "ACTION_QUERY")
    eligible, short = "eligible-candidate", "short-direct"
    classes = {eligible: review["migratedEligible"], short: review["migratedShortDirect"]}
    case_roots = {name: root for root, name in bindings}
    mapped = [(case_roots.get(name), name, kind) for kind, names in classes.items() for name in names]
    workspace.require(len(mapped) == len(bindings) and {(root, name) for root, name, _ in mapped} == bindings.keys(),
                      "Missing, duplicate or misbound reviewed gameplay selector")
    fixed = [(root, name, kind) for root, name, _, kind, outcome in catalogue["fixedManagedCases"] if outcome]
    # The original review lists these predicates independently of the later dispatcher bindings.
    additional = [(root, name, kind) for root, candidates, direct in review["unbound"]
                  for kind, names in ((eligible, candidates), (short, direct)) for name in names]
    whole = [(root, root.rsplit("/", 1)[-1], short) for root in review["wholeShortDirect"]]
    # Each original deployment ticket owns both seats on one authoritative
    # clock. Its production-discovered name already identifies its mode and draw.
    draw_modes = review.get("roleSurveyDrawModes")
    workspace.require(draw_modes == list(ROLE_SURVEY_DRAW_MODES), "Missing or changed Role Survey draw modes")
    for root, tickets in ROLE_COAST_TICKETS.items():
        registered = catalogue["managedProbeChildren"].get(root.rsplit("/", 1)[-1], ())
        workspace.require(len(registered) == len(tickets) and set(registered) == tickets,
                          f"Missing, duplicate or substituted ticket for {root}")
    role_members = catalogue["managedProbeChildren"][ROLE_SURVEY_ROOT.rsplit("/", 1)[-1]]
    role_draws = [(ROLE_SURVEY_ROOT, member, f"ROLE_SURVEY.{member}")
                  for member in role_members if member.partition(".")[0] in draw_modes]
    cases = mapped + fixed + additional + whole + [(root, name, eligible) for root, name, _ in role_draws]
    frozen = set(catalogue["originalManagedAdmissions"]["ordinary"])
    retake_owners = RETAKE_OWNERS
    retake_roots = {f"case:public/RETAKE/{owner}" for owner in retake_owners}
    routes = {row[0]: row for row in catalogue["managedRoutes"]}
    situation = [case for case in additional if case[0] == SITUATION_CONTROL_ROOT]
    # The three preparation controls first entered dispatch at 14d9240f,
    # after the independent 2665cc05 gameplay freeze. They remain due in C5.
    workspace.require(routes.get(SITUATION_CONTROL_ROOT) ==
                      [SITUATION_CONTROL_ROOT, "SCENARIOS", "Scenario.SituationChecks",
                       "Crossing/Tests/ScenarioSituations.cs", "ordinary", None]
                      and set(situation) == {(SITUATION_CONTROL_ROOT, name, short) for name in SITUATION_CONTROL_CASES}
                      and sum(root == SITUATION_CONTROL_ROOT for root, _, _ in cases) == len(SITUATION_CONTROL_CASES),
                      "Missing, substituted or reclassified situation control")
    workspace.require(retake_roots.isdisjoint(frozen), "Supplemental Retake routes cannot replace frozen routes")
    workspace.require(all(root in frozen | retake_roots and admissions.get(root) == "ordinary" and isinstance(name, str)
                          and bool(name) and kind in classes
                              for root, name, kind in cases)
                      and not ({root for root, _, _ in whole} & {root for root, _, _ in mapped + fixed + additional}),
                      "Duplicate or misbound original gameplay case")
    identities = set()
    for root, name, _ in cases:
        _, _, owner, _, _, counterpart = routes[root]
        # A counterpart is an overlap warning. It never substitutes for a
        # separately verified job or transfers either job's timing.
        same_owner = isinstance(counterpart, str) and counterpart in routes and routes[counterpart][2] == owner
        identity = (counterpart if same_owner else root, name.casefold())
        workspace.require(identity not in identities, "Duplicate or misbound original gameplay case")
        identities.add(identity)
    aliases = review.get("aliases")
    expected_aliases = set(focus_gameplay_aliases())
    workspace.require(isinstance(aliases, list) and len(aliases) == len(expected_aliases)
                      and all(isinstance(row, list) and len(row) == 4
                              and all(isinstance(item, str) for item in row) for row in aliases)
                      and {tuple(row) for row in aliases} == expected_aliases,
                      "Missing, duplicate or misbound reviewed gameplay alias")
    alias_sources = {row[:2] for row in expected_aliases}
    alias_targets = {row[2:] for row in expected_aliases}
    case_ids = {(root, name) for root, name, _ in cases if root in frozen}
    workspace.require((alias_sources | alias_targets) <= case_ids, "Missing original or canonical gameplay alias predicate")
    originals = [case for case in cases if case[0] in frozen and case[:2] not in alias_sources]
    supplemental = [case for case in cases if case[0] in retake_roots]
    relocated = {}
    for root, name, kind in supplemental:
        predicate = f"{'LastRefit' if name.startswith('REFIT_') else 'RetakeChecks'}/{name}"
        relocated[FOCUS_GAMEPLAY_ROOT, predicate] = (root, name)
        originals.append((FOCUS_GAMEPLAY_ROOT, predicate, kind))
    workspace.require(FOCUS_GAMEPLAY_ROOT in frozen and admissions.get(FOCUS_GAMEPLAY_ROOT) == "ordinary"
                      and relocated.keys().isdisjoint(case_ids)
                      and len(relocated) == len(supplemental), "Duplicate or missing frozen Retake predicate")
    counts = {"eligibleCandidates": sum(kind == eligible for _, _, kind in originals),
              "shortDirect": sum(kind == short for _, _, kind in originals)}
    route = "case:public/SHARED_ROUTE/SharedRouteChecks.Run"
    children = review["childSelectors"]
    partitions = review.get("compilerPartitions", [])
    workspace.require(isinstance(partitions, list) and all(isinstance(row, list) and len(row) == 4 and
                      all(isinstance(value, str) for value in row) for row in partitions),
                      "Malformed compiler partitions")
    compiler_rows = {(root, predicate): suffix for root, predicate, suffix, parent in partitions}
    known_originals = {(root, name) for root, name, _ in additional}
    workspace.require(DIRECT_GAMEPLAY_BINDINGS.keys() <= known_originals
                      and DIRECT_GAMEPLAY_BINDINGS.keys().isdisjoint(compiler_rows),
                      "Missing or multiply owned original direct gameplay predicate")
    workspace.require(len(compiler_rows) == len(partitions) and compiler_rows.keys() <= known_originals and
                      all(parent == compiler_partition_parent(root, predicate)
                          and suffix == compiler_partition_suffix(root, predicate)
                          for root, predicate, suffix, parent in partitions),
                      "Missing, duplicated or misbound compiler partition original")
    live_rows = review.get("compilerPartitionLive", [])
    workspace.require(isinstance(live_rows, list) and all(isinstance(row, list) and len(row) == 4 and
                      all(isinstance(value, str) for value in row) for row in live_rows),
                      "Malformed live compiler partitions")
    partition_groups = {}
    for root, predicate, suffix, parent in partitions:
        partition_groups.setdefault((root, parent), []).append(dict(predicate=predicate, selector=suffix))
    workspace.require(all((root, parent) in partition_groups for root, _, _, parent in live_rows),
                      "Live compiler partition has no independent group")
    live_originals = set()
    if partition_groups:
        # The generator imports this module's canonical identities.
        from generate_preparation_partitions import (IDENT, dispatch_entries, live_selector, original_prefix,
                                                     owned_predicates)
    for (root, parent), leaves in partition_groups.items():
        group = [predicate for original_root, predicate, _ in additional
                 if original_root == root and compiler_partition_parent(root, predicate) == parent]
        live = [dict(method=method, selector=suffix,
                     predicates=owned_predicates(group, original_prefix(root, parent) + method))
                for live_root, method, suffix, live_parent in live_rows if (live_root, live_parent) == (root, parent)]
        workspace.require(all(IDENT.fullmatch(row["method"]) and row["predicates"]
                              and row["selector"] == live_selector(parent, row["method"]) for row in live),
                          "Unknown or misbound live compiler partition original")
        retained = [predicate for row in live for predicate in row["predicates"]]
        accounted = [leaf["predicate"] for leaf in leaves] + retained
        workspace.require(len(accounted) == len(group) and set(accounted) == set(group),
                          "Incomplete compiler partition original group")
        # Each invocation is dispatched once, in frozen order. A whole owner has no other children.
        owner = root.rsplit("/", 1)[-1]
        dispatched = [child for child in catalogue["managedProbeChildren"].get(owner, ())
                      if owner == parent or child == parent or child.startswith(parent + ".")]
        workspace.require(dispatched == [row["selector"] for row, _ in
                                         dispatch_entries(dict(leaves=leaves, live=live, frozen=group))],
                          "Missing, duplicated or reordered compiler partition dispatch")
        live_originals.update((root, predicate) for predicate in retained)
    shared = [(root, name, "SHARED_ROUTE." + name) for root, name, _ in fixed if root == route]
    supplied_shared = [tuple(row) for row in children if row[0] == route]
    workspace.require(len(supplied_shared) == len(shared) and set(supplied_shared) == set(shared),
                      "Missing, duplicate or misbound reviewed Shared Route case")
    # FixedSalvage's numbered selectors follow the order of the original five occupied samples.
    salvage = ("0-F-F-F", "0-T-F-F", "1-T-F-F", "1-T-F-T", "1-F-T-F")
    expected = list(shared)
    roster = {"FieldRelations/Dislodge": "FieldRelations.Dislodge", "FieldRelations/Sweep": "FieldRelations.Sweep",
              "RosterRelations/matched-scan-indexed": "RosterRelations", "RosterTruce/withdrawal": "RosterTruce.Withdrawal",
              "RosterTruce/hq-loss": "RosterTruce.HqLoss", "RosterTruce/pending-shot": "RosterTruce.PendingShot"}
    roster_providers = {selector.split(".", 1)[0] for selector in ROSTER_CASES}
    roster_fixed = [case for case in fixed if case[0].split("/")[1] in roster_providers]
    roster_ai = {(root, name): kind for root, name, kind in additional if root == ROSTER_AI_ROOT}
    workspace.require(all(roster_ai.get(key) == eligible for key in ROSTER_AI_BUNDLES)
                      and all((ROSTER_AI_ROOT, arm) not in roster_ai for name, arms in ROSTER_AI_ARMS.items()
                              for arm in arms if arm != name),
                      "Missing, split or reclassified original roster AI predicate")
    short_tactical = {key: members for key, members in TACTICAL_DETAIL_SPANS.items()
                      if key.endswith((".TacticalFiringAngles", ".TacticalBearings"))}
    short_partitions = {FIELD_ANGLES: FIELD_ANGLE_SPANS, **LIVE_OPENING_SPANS, **short_tactical}
    eligible_partitions = {WORKS_RECOVERY: WORKS_RECOVERY_SPANS, **DOCTRINE_SPANS,
                           **SITING_SPANS, **SERVICE_SPANS, **PLAY_ORDERS_SPANS, **FOCUS_SUPPLY_SPANS, **FOCUS_ENGINEERING_SPANS,
                           **{k: v for k, v in TACTICAL_DETAIL_SPANS.items() if k not in short_tactical}}
    service_roots = {root for owners in SERVICE_SPANS.values() for root, _ in owners}
    reviewed_partitions = {key: selector for selector, owners in
                           (short_partitions | eligible_partitions).items() for key in owners}
    expected_classes = {key: (short if selector in short_partitions else eligible)
                        for key, selector in reviewed_partitions.items() if selector not in FOCUS_SUPPLY_SPANS and selector not in FOCUS_ENGINEERING_SPANS}
    expected_service_children = {(root, name) for root in service_roots
                                 for names in COUPLED_PROBES.get(root, {}).values() for name in names}
    workspace.require({(root, name) for root, name, kind in additional
                       if (root, name) in expected_service_children and kind == short} == expected_service_children
                      and not any((root, name) in expected_service_children and kind != short
                                  for root, name, kind in additional),
                      "Missing or reclassified original coupled service assertion")
    observed_classes = {(root, name): kind for root, name, kind in additional
                        if (root == FOCUS_GAMEPLAY_ROOT and name.startswith(("FieldAngles/", "CheckAllDoctrines/", "PlayOrders/"))
                            or root == REACH_ROOT and name.startswith(("LiveOpening/", "WorksRecoveryEdges/"))
                            or root == SITING_ROOT and name.startswith(("FreeSites/PaidDeploymentLots/",
                                "FreeSites/AutonomousSites/", "FreeSupply/", "FreeCampus/", "FreeBankChecks/FieldAndExtras/"))
                            or root == TACTICAL_ROOT and name.startswith(("TacticalScoutReports/", "TacticalCrests/",
                                "TacticalVolley/", "TacticalBearings/", "TacticalFiringAngles/"))
                            or root in service_roots and (root, name) not in expected_service_children)}
    workspace.require(observed_classes == expected_classes, "Missing or reclassified original timed gameplay case")
    engineering_coupled = {(FOCUS_GAMEPLAY_ROOT, name): short if name.startswith("OpponentDecisions/") else eligible
                            for names in FOCUS_ENGINEERING_COUPLED.values() for name in names}
    engineering_methods = {key.split(".")[2]
                           for key in FOCUS_ENGINEERING_SPANS.keys() | FOCUS_ENGINEERING_COUPLED.keys()}
    engineering = {(root, name): kind for root, name, kind in additional
                   if root == FOCUS_GAMEPLAY_ROOT and name.partition("/")[0] in engineering_methods}
    workspace.require(engineering == (engineering_coupled |
                      {key: eligible for owners in FOCUS_ENGINEERING_SPANS.values() for key in owners}),
                      "Missing or reclassified original RidgeFocus engineering predicate")
    supply_coupled = {(FOCUS_GAMEPLAY_ROOT, name): short if name in FOCUS_SUPPLY_SHORT else eligible
                      for predicates in FOCUS_SUPPLY_COUPLED.values() for name in predicates}
    supply_methods = {selector.rsplit(".", 1)[1]
                      for selector in FOCUS_SUPPLY_SPANS.keys() | FOCUS_SUPPLY_COUPLED.keys()}
    supply_originals = {(root, name): kind for root, name, kind in additional
                        if root == FOCUS_GAMEPLAY_ROOT and name.partition("/")[0] in supply_methods}
    workspace.require(supply_originals == (supply_coupled |
                      {key: eligible for owners in FOCUS_SUPPLY_SPANS.values() for key in owners}),
                      "Missing or reclassified original RidgeFocus supply predicate")
    standing = {(root, name): kind for root, name, kind in additional
                if root == FOCUS_GAMEPLAY_ROOT and name.startswith("StandingChecks/")}
    workspace.require(standing == dict.fromkeys(STANDING_SELECTORS, eligible),
                      "Missing or reclassified original StandingChecks case")
    endings = {(root, name): kind for root, name, kind in additional if root == ENDINGS_ROOT}
    workspace.require(endings == {key: short if direct else eligible
                                  for key, (_, direct) in ENDINGS_BINDINGS.items()},
                      "Missing or reclassified original Endings case")
    retake_cases = set()
    flight = {(root, name): kind for root, name, kind in additional if root == FLIGHT_ROOT}
    workspace.require(flight == {(FLIGHT_ROOT, name): short if name in FLIGHT_DIRECT else eligible
                                 for name in FLIGHT_CASES.values()},
                      "Missing or reclassified original FlightContacts case")
    trail = {name: kind for root, name, kind in additional if root == TRAIL_ROOT}
    workspace.require(trail == ({name: eligible for name, _ in TRAIL_CASES.values()} |
                                {name: short if name in TRAIL_PROBE_DIRECT else eligible
                                 for names in TRAIL_PROBE_PREDICATES.values() for name in names}),
                      "Missing or reclassified original Trail predicate")
    # The frozen deployments ran reciprocal traffic only for these land hulls.
    # The loaded return restores cargo and queries a route without advancing play.
    traffic = {"Bailiff", "Eccentric", "Heavy", "Parasol", "Patrol", "Scout", "Shuttle", "Sifter",
               "Sluice", "Thimble", "Ward", "Worker"}
    carrying = {name: kind for root, name, kind in additional if root == CARRYING_ROOT}
    carrying_selectors = catalogue["managedProbeChildren"].get(CARRYING_ROOT.rsplit("/", 1)[1], ())
    live = {f"carrying.{size}.{leaf}" for size in ("W", "C")
            for leaf in ("throughput", "leads", "evacuation", "exits", *(f"hull.{hull}" for hull in traffic))}
    direct = {"carrying.ward-unsupported", "carrying.ward-supported", "carrying.loaded-thimble",
              *(f"carrying.{size}.{leaf}" for size in ("W", "C")
                for leaf in ("survey", "field-relief", "detours", "hull.Lead", "hull.Skimmer", "hull.Cutter",
                             "hull.Ferry", "hull.Cradle", "hull.Procession", "hull.Mover"))}
    workspace.require(carrying == dict.fromkeys(live, eligible) | dict.fromkeys(direct, short),
                      "Missing or reclassified Carrying case")
    workspace.require(len(carrying_selectors) == len(carrying) and set(carrying_selectors) == carrying.keys(),
                      "Missing, duplicate or substituted Carrying catalogued selector")
    board = {name: kind for root, name, kind in additional if root == BOARD_LIBRARY_ROOT}
    board_selectors = catalogue["managedProbeChildren"].get(BOARD_LIBRARY_ROOT.rsplit("/", 1)[1], ())
    board_cases = {*BOARD_LIBRARY_SHORT, BOARD_LIBRARY_LIVE, *BOARD_LIBRARY_SUPPLEMENTAL}
    workspace.require(board == dict.fromkeys(BOARD_LIBRARY_SHORT, short) | {BOARD_LIBRARY_LIVE: eligible}
                      and len(board_selectors) == len(board_cases) and set(board_selectors) == board_cases,
                      "Missing, substituted or reclassified Board Library case")
    active_roster = {name: kind for root, name, kind in additional if root == ACTIVE_ROSTER_ROOT}
    workspace.require(active_roster == {name: short if name in ACTIVE_ROSTER_SHORT else eligible
                                       for name in ACTIVE_ROSTER_BINDINGS},
                      "Missing or reclassified original Active Roster case")
    roster_expansion = catalogue["managedProbeChildren"].get(ACTIVE_ROSTER_OWNER, ())
    roster_tickets = set(ACTIVE_ROSTER_BINDINGS.values()) | {"QueueBounds", "Maneuvers.2", "Maneuvers.8"}
    workspace.require(len(roster_expansion) == len(roster_tickets) and set(roster_expansion) == roster_tickets,
                      "Missing, duplicate or substituted Active Roster ticket")
    role_coast = {(root, name): kind for root, name, kind in additional if root in ROLE_COAST_TICKETS}
    workspace.require(role_coast == {key: short if key[1].startswith("channel-choice/") else eligible
                                     for key in ROLE_COAST_BINDINGS},
                      "Missing or reclassified original Role Survey, Coast Opening or Opposed Coast case")
    expedition = {name: kind for root, name, kind in additional if root == COAST_EXPEDITION_ROOT}
    registered = catalogue["managedProbeChildren"].get(COAST_EXPEDITION_OWNER, ())
    workspace.require(expedition == {name: short if name == "detached-ramp" else eligible
                                     for name in COAST_EXPEDITION_BINDINGS}
                      and len(registered) == len(COAST_EXPEDITION_BINDINGS)
                      and set(registered) == set(COAST_EXPEDITION_BINDINGS.values()),
                      "Missing, duplicate or reclassified Coast Expedition case")
    workspace.require({COAST_EXPEDITION_ROOT, COAST_EXPEDITION_COUNTERPART} <= frozen
                      and routes[COAST_EXPEDITION_ROOT][1:3] == ["COAST_EXPEDITION", COAST_EXPEDITION_OWNER]
                      and routes[COAST_EXPEDITION_COUNTERPART][1:3] == ["RIDGE_OPENINGS", COAST_EXPEDITION_OWNER]
                      and routes[COAST_EXPEDITION_COUNTERPART][5] == COAST_EXPEDITION_ROOT,
                      "Changed Coast Expedition counterpart")
    workspace.require({(root, name) for root, name, kind in additional
                       if (root, name) in SIGHT_ROSTER_BINDINGS and kind == short} == SIGHT_ROSTER_BINDINGS.keys(),
                      "Missing or reclassified direct Sighting Gap or Roster Wire case")
    north = {name: kind for root, name, kind in additional if root == NORTH_REPORT_ROOT}
    workspace.require(north == dict.fromkeys(NORTH_REPORT_CASES, short)
                      and tuple(catalogue["managedProbeChildren"].get(NORTH_REPORT_OWNER, ())) == NORTH_REPORT_CASES,
                      "Changed original North Report dispatch or classification")
    for provider, (owner, names) in (MIXED_PUBLICATIONS | MIXED_ENGINE_CONTROLS).items():
        original = {name: kind for root, name, kind in additional if root == f"case:public/{provider}/{owner}"}
        workspace.require(original == dict.fromkeys(names, short),
                          f"Changed original coupled service predicates for {provider}")
    for selector, names in MIXED_SCENARIO_CONTROLS.items():
        _, _, owner = selector.partition(".")
        root = f"case:public/SCENARIOS/{owner}"
        workspace.require({name: kind for original, name, kind in additional if original == root}
                          == dict.fromkeys(names, short), f"Changed original coupled scenario predicates for {selector}")
    # Validate the precise original leaf, including split and still-live
    # siblings. A successfully observed shared prefix is never a timing arm.
    control_classes = {}
    for selector, members in CONTROL_MEMBERS.items():
        root = CONTROL_ROOTS[selector]
        for name in members:
            identity = root, name
            workspace.require(identity not in control_classes, f"Duplicate original control for {selector}")
            live = (identity in CONTROL_SPANS[selector] or
                    name.startswith(("RepairDecision/", "defeat/seat-", "bank/seat-", "HomePatrol/",
                                     "ShelterChecks/", "EscortChecks/", "GridChecks/", "SpacingChecks/")) or
                    name in ("ConcurrentLiftRestoreCheck", "PatrolWatch", "two-seat-controller-restore",
                             "ReplayWatchCues", "recorded-fresh-held-ai-341") or name.startswith(("FreightProfiles/", "observer-parity/")))
            control_classes[identity] = eligible if live or selector == DIRECT_CONTROLS.get("SITING_HOST") else short
        expected.extend((root, name, selector) for _, name in CONTROL_SPANS[selector])
    original = {(root, name): kind for root, name, kind in additional if (root, name) in control_classes}
    workspace.require(original == control_classes, "Missing or reclassified original control predicate")
    for root, name, kind in additional + roster_fixed:
        if (root, name) in control_classes:
            continue
        if f"SCENARIOS.{root.rsplit('/', 1)[-1]}" in MIXED_SCENARIO_CONTROLS and root.startswith("case:public/SCENARIOS/"):
            # These predicates belong to the existing unsplit authored ticket.
            continue
        _, provider, owner, _, _, _ = routes[root]
        if (root, name) in ROLE_COAST_BINDINGS:
            expected.append((root, name, f"{provider}.{ROLE_COAST_BINDINGS[root, name]}"))
            continue
        if root == COAST_EXPEDITION_ROOT:
            expected.append((root, name, f"{provider}.{COAST_EXPEDITION_BINDINGS[name]}"))
            continue
        if (root, name) in compiler_rows:
            suffix = compiler_rows[root, name]
            workspace.require(suffix in catalogue["managedProbeChildren"].get(owner, ()),
                              "Compiler partition is not registered")
            expected.append((root, name, f"{provider}.{suffix}"))
            continue
        if (root, name) in live_originals:
            # The original call still runs. It qualifies none of its predicates.
            continue
        if (root, name) in SIGHT_ROSTER_BINDINGS:
            selector = SIGHT_ROSTER_BINDINGS[root, name]
            workspace.require(catalogue["managedProbeChildren"].get(owner, ()).count(name) == 1,
                              f"Missing or duplicate direct Sighting Gap or Roster Wire selector for {root}/{name}")
            expected.append((root, name, selector))
            continue
        if (root, name) in DIRECT_GAMEPLAY_BINDINGS:
            suffix = DIRECT_GAMEPLAY_BINDINGS[root, name]
            workspace.require(catalogue["managedProbeChildren"].get(owner, ()).count(suffix) == 1,
                              f"Missing or duplicate direct gameplay selector for {root}/{name}")
            expected.append((root, name, f"{provider}.{suffix}"))
            continue
        if (root, name) in FLIGHT_TRAIL_BINDINGS:
            selector = FLIGHT_TRAIL_BINDINGS[root, name]
            workspace.require(selector.split(".", 1)[1] in catalogue["managedProbeChildren"].get(owner, ()),
                              f"Unregistered reviewed gameplay selector for {root}/{name}")
            expected.append((root, name, selector))
            continue
        if provider == "TRAIL":
            # Other Trail probes still execute their original grouped cases.
            continue
        if (root, name) in STANDING_SELECTORS:
            selector = STANDING_SELECTORS[root, name]
            workspace.require(selector.split(".", 1)[1] in catalogue["managedProbeChildren"].get(owner, ()),
                              f"Unregistered reviewed StandingChecks selector for {name}")
            expected.append((root, name, selector))
            continue
        if (root, name) in endings:
            selector, _ = ENDINGS_BINDINGS[root, name]
            workspace.require(selector.split(".", 1)[1] in catalogue["managedProbeChildren"].get(owner, ()),
                              f"Unregistered reviewed Endings selector for {name}")
            expected.append((root, name, selector))
            continue
        if (root, name) in reviewed_partitions:
            selector = reviewed_partitions[root, name]
            suffix = selector.split(".", 1)[1]
            expansion = catalogue["managedProbeChildren"].get(owner, (owner,) if selector in SERVICE_SPANS else ())
            workspace.require(expansion.count(suffix) == 1,
                              f"Unregistered reviewed gameplay selector for {root}/{name}")
            expected.append((root, name, selector))
            continue
        if root == REACH_ROOT:
            # Only explicit Reach partitions have original predicate timing.
            continue
        if root == ACTIVE_ROSTER_ROOT:
            expected.append((root, name, f"ACTIVE_ROSTER.{ACTIVE_ROSTER_BINDINGS[name]}"))
            continue
        if provider not in scenario.RECORDED_CASE_SUITES:
            continue
        if provider == "RETAKE":
            workspace.require(root == f"case:public/RETAKE/{owner}" and owner == f"RetakeChecks.{name}"
                              and owner in retake_owners,
                              f"Unknown reviewed Retake case for {root}/{name}")
            workspace.require(kind == (short if name in SHORT_RETAKE_CASES else eligible),
                              f"Reclassified reviewed Retake case for {root}/{name}")
            retake_cases.add(owner)
            expected.append((root, name, f"RETAKE.{owner}"))
            continue
        if (root, name) == ORDER_BATCH_IDENTITY:
            expansion = catalogue["managedProbeChildren"].get(owner, ())
            registered = [f"{provider}.{suffix}" for suffix in expansion]
            workspace.require(name not in expansion and all(registered.count(selector) == 1 for selector in ORDER_BATCH_CASES),
                              "Missing, duplicated or retired order batch probe expansion")
            expected.extend((root, name, selector) for selector in ORDER_BATCH_CASES)
            continue
        if (root, name) in ROSTER_AI_BUNDLES:
            expansion = catalogue["managedProbeChildren"].get(owner, ())
            arms = ROSTER_AI_ARMS[name]
            observed = tuple(arm for arm in arms if arm in expansion)
            if name in expansion and not any(arm != name for arm in observed):
                observed = (name,)
            else:
                workspace.require(observed == arms and (name in arms or name not in expansion),
                                  f"Incomplete or overlapping roster AI expansion for {name}")
            workspace.require(all(expansion.count(arm) == 1 for arm in observed),
                              f"Duplicate roster AI probe for {name}")
            expected.extend((root, name, f"{provider}.{arm}") for arm in observed)
            continue
        if provider not in scenario.OWNER_BOUND_CASE_SUITES:
            expansion = catalogue["managedProbeChildren"].get(owner, ()) if owner in scenario.grouped_probes(provider) else ()
            suffix = reviewed_probe_suffix(owner, name, expansion)
            if suffix is not None:
                if owner in {"DuelChecks.PowerCut", "DuelChecks.BayTraffic", "DuelChecks.FactionDenial"}:
                    workspace.require(provider == "SCENARIOS", f"Duplicate routed gameplay admission for {root}")
                workspace.require(root == f"case:public/{provider}/{owner}" and suffix in (expansion or (owner,)),
                                  f"Unregistered reviewed gameplay selector for {root}/{name}")
                expected.append((root, name, f"{provider}.{suffix}"))
            continue
        method, _, variant = name.partition("/")
        if provider in roster_providers:
            separator = "-" if provider == "ROSTER_FINAL" else "."
            suffix = roster.get(name, name.replace("/", separator))
        elif method == "FixedSalvage":
            workspace.require(variant in salvage, f"Unknown original salvage sample {name}")
            suffix = f"{method}.{salvage.index(variant)}"
        else:
            suffix = method + "Checks" if provider == "TIMELINE" or method == "FieldProject" else method
            if variant:
                seat = re.fullmatch(r"seat-([01])", variant)
                workspace.require(seat is not None, f"Unknown reviewed seat variant {name}")
                suffix += f".Seat{seat[1]}"
        workspace.require(suffix in catalogue["managedProbeChildren"].get(owner, ()),
                          f"Unregistered reviewed gameplay selector for {root}/{name}")
        expected.append((root, name, f"{provider}.{suffix}"))
    workspace.require(retake_cases == retake_owners,
                      "Missing reviewed Retake case")
    workspace.require(all(type(review[key]) is int and review[key] == total for key, total in counts.items()),
                      "Missing or reclassified reviewed gameplay case")
    workspace.require(len(children) == len(expected) and {tuple(row) for row in children} == set(expected),
                      "Missing, duplicate or misbound reviewed gameplay case selector")
    predicates_by_selector, selectors_by_predicate = {}, {}
    for root, predicate, selector in expected + role_draws:
        predicates_by_selector.setdefault(selector, []).append((root, predicate))
        selectors_by_predicate.setdefault((root, predicate), []).append(selector)
    tactical = {name: kind for root, name, kind in additional
                if root == TACTICAL_ROOT and name.startswith("TacticalTargets/")}
    workspace.require(tactical == {name: short if span else eligible
                                   for name, (_, span) in TACTICAL_TARGETS.items()},
                      "Missing or reclassified original tactical target")
    for selector, predicates in predicates_by_selector.items():
        arm = re.fullmatch(r"[A-Z_]+\.DuelChecks\.PowerCut\.(Clinic|Kiln)\.([01])", selector)
        if selector == TACTICAL_GROUP:
            workspace.require(len(predicates) == len(TACTICAL_SPANS) and set(predicates) == TACTICAL_SPANS.keys(),
                              "Incomplete reviewed tactical target group")
        elif (selector in short_partitions or selector in eligible_partitions or selector in TRAIL_PROBE_SPANS
              or selector in CONTROL_SPANS):
            owners = shared_span_owners(selector)
            workspace.require(len(predicates) == len(owners) and set(predicates) == owners.keys(),
                              f"Incomplete reviewed gameplay group for {selector}")
        elif selector in ENDINGS_OWNERS:
            owners = ENDINGS_OWNERS[selector]
            workspace.require(len(predicates) == len(owners) and set(predicates) == owners.keys(),
                              f"Incomplete reviewed Endings group for {selector}")
        elif selector == ACTIVE_ROSTER_FRESH:
            workspace.require(len(predicates) == 2 and set(predicates) ==
                              {ACTIVE_ROSTER_PAID, (ACTIVE_ROSTER_ROOT, "fresh-worker-and-private-history/2")},
                              "Missing same-history Active Roster damage assertion")
        elif arm:
            names = {name for _, name in predicates}
            workspace.require(len(predicates) == 2 and len({root for root, _ in predicates}) == 1
                              and names == {f"{arm[1].lower()}/seat-{arm[2]}/doctrine-{branch}" for branch in (1, 2)},
                              f"Incomplete reviewed doctrine pair for {selector}")
        else:
            workspace.require(len(predicates) == 1, f"Duplicate reviewed gameplay selector {selector}")
    bindings.update({key: selectors[0] for key, selectors in selectors_by_predicate.items() if len(selectors) == 1})
    multiple = {key: selectors for key, selectors in selectors_by_predicate.items() if len(selectors) > 1}
    workspace.require({bindings[(root, name)] for root, name, _ in roster_fixed} == ROSTER_CASES,
                      "A reviewed roster predicate lacks an exact outcome reader")
    contention = review["contentionReadback"]
    pairs = [re.fullmatch(r"case:public/CONTENTION_([1-9][0-9]*)/DuelChecks\.Contention_\1", root)
             for root, _, _ in whole]
    pair_ids = {match[1] for match in pairs if match}
    workspace.require(all(pairs) and type(contention["stepsPerArm"]) is type(contention["offsetTicks"]) is int
                      and 0 < contention["offsetTicks"] < contention["stepsPerArm"]
                      and len(set(contention["shiftedPairs"])) == len(contention["shiftedPairs"])
                      and all(type(pair) is int and str(pair) in pair_ids
                              for pair in contention["shiftedPairs"]),
                      "Invalid reviewed Contention evidence binding")
    bindings.update({(root, name): root.split("/")[1] for (root, name, _), match in zip(whole, pairs, strict=True) if match})
    bindings.update({key: bindings[runner] for key, runner in relocated.items() if runner in bindings})
    coupled = {LAND_PAID_TICKET: LAND_ADMISSION} if bindings.get(LAND_EVACUATION) == LAND_ADMISSION else {}
    coupled[ACTIVE_ROSTER_PAID] = bindings.pop(ACTIVE_ROSTER_PAID)
    for owner, (ticket, expected) in COUPLED_CHILDREN.items():
        children = {(root, name) for root, name, _ in cases if root == owner}
        workspace.require(children == {(owner, name) for name in expected}
                          and children.isdisjoint(bindings) and children.isdisjoint(multiple),
                          f"Changed child coverage for {ticket}")
        if owner == DRILL_MANAGED_ROOT:
            workspace.require(DRILL_SPANS.keys() < children, "Missing original Drill ownership")
            bindings.update(dict.fromkeys(DRILL_SPANS, ticket))
            children -= DRILL_SPANS.keys()
        coupled.update(dict.fromkeys(children, ticket))
    identities = {(root, name) for root, name, _ in cases}
    for owner, probes in COUPLED_PROBES.items():
        _, provider, parent = owner.split("/")
        expansion = catalogue["managedProbeChildren"].get(parent, (parent,) if owner in service_roots else ())
        for ticket, expected in probes.items():
            children = {(owner, name) for name in expected}
            suite, _, suffix = ticket.partition(".")
            # The pre-partition catalogue has only the original whole method.
            # It has no per-invocation observation sink and earns no child proof.
            if not expansion and suffix.startswith(parent + ".Live.") and ticket in CONTROL_MEMBERS:
                workspace.require(not any(row[0] == owner for row in partitions),
                                  f"Missing compiled ticket for {ticket}")
                continue
            unsplit = (ticket in MIXED_SCENARIO_CONTROLS or ticket in CONTROL_MEMBERS) and suffix == parent and (
                not expansion or provider not in scenario.OWNER_BOUND_CASE_SUITES and parent not in scenario.grouped_probes(provider))
            direct = registered_control(ticket, owner, routes)
            lifecycle = catalogue["privateHostFamilies"].get(owner, {}).get("lifecycle") == suffix
            workspace.require(suite == provider and (unsplit or direct or lifecycle or expansion.count(suffix) == 1)
                              and expected
                              and len(children) == len(expected) and children <= identities
                              and children.isdisjoint(coupled) and children.isdisjoint(bindings)
                              and children.isdisjoint(multiple),
                              f"Changed observed probe bindings for {ticket}")
            if ticket in WORLD_INTERVALS:
                timed = WORLD_INTERVALS[ticket].keys()
                direct = {(owner, name) for name in DOCK_AT_READY} if ticket == DOCK_ORDERS else set()
                workspace.require(timed == children - direct and direct <= children,
                                  f"Changed original world intervals for {ticket}")
                bindings.update(dict.fromkeys(timed, ticket))
                coupled.update(dict.fromkeys(direct, ticket))
            else:
                coupled.update(dict.fromkeys(children, ticket))
    bound = bindings.keys() | multiple.keys()

    def report(group):
        case_bindings = [dict(root=root, predicate=name, classification=kind, selector=bindings.get((root, name)),
                              execution="not-selected" if (root, name) in bound or (root, name) in coupled else "unbound",
                              **({"assertedWith": coupled[(root, name)]} if (root, name) in coupled else {}),
                              **({"executionRoot": relocated[(root, name)][0]} if (root, name) in relocated else {}),
                              **({"selectors": multiple[(root, name)]} if (root, name) in multiple else {}))
                         for root, name, kind in group]
        exact = sum((root, name) in bound for root, name, _ in group)
        assertions = sum((root, name) in coupled for root, name, _ in group)
        return dict(reviewed=len(group), exactSelectorAndPredicates=exact, coupledAssertionBindings=assertions,
                    unboundChildren=len(group) - exact - assertions,
                    caseBindings=case_bindings, reviewedRoots=sorted({root for root, _, _ in group}),
                    allDueResolved=False)

    # The tracked review totals include the later scenario-tool controls.
    # Validate those exact rows above, then exclude them from gameplay accounting.
    counts["shortDirect"] -= len(situation)
    original_gameplay = [case for case in originals if case[0] != SITUATION_CONTROL_ROOT]
    return dict(**report(original_gameplay), **counts, wholeSelectorOnly=len(whole) - len(pairs),
                aliases=sorted(aliases), supplemental=dict(**report(supplemental + situation), executionOnly=True),
                heldAggregateRoutes=sum(mode == "official-aggregate-held" for mode in admissions.values()),
                dynamicManagedRoutes=sum(row[0].startswith("case:") for row in catalogue["dynamicSources"]),
                crossRouteOverlapCandidates=sum(bool(ref and ref != key)
                                               for key, _, _, _, _, ref in catalogue["managedRoutes"]))


def family_bindings(catalogue, provider, contract):
    selectors, owner_pattern, _ = contract
    prefix = f"case:public/{provider}/"
    rows = [(root, owner) for root, suite, owner, *_ in catalogue["managedRoutes"] if provider == suite]
    bindings = {}
    for root, owner in rows:
        family = root.removeprefix(prefix)
        selector = f"{provider}.{family}"
        workspace.require(root.startswith(prefix) and selector in selectors and root not in bindings
                          and owner == owner_pattern.format(family=family, method=family.partition(".")[0]),
                          f"Invalid or substituted {provider} route owner")
        bindings[root] = selector
    workspace.require(set(bindings.values()) == set(selectors), f"Missing {provider} route owner")
    return bindings


def managed_dispatch_coverage(catalogue, providers, reviewed_roots):
    """Join tracked selector declarations to their original routes, without counting jobs as gameplay instances."""
    frozen = {root for roots in catalogue["originalManagedAdmissions"].values() for root in roots}
    dynamic = {root: reason for root, _, reason in catalogue["dynamicSources"] if root.startswith("case:")}
    expansions = catalogue["managedProbeChildren"]
    reviewed = set(reviewed_roots)
    bindings = {}
    for provider, contract in scenario.family_result_contracts().items():
        if provider in providers:
            _, _, local_tickets = contract
            workspace.require(providers[provider].get("localFamilies", local_tickets) is local_tickets,
                              f"Changed local family admission for {provider}")
            families = family_bindings(catalogue, provider, contract)
            bindings.update((root, [selector]) for root, selector in families.items())
    for provider in {row[1] for row in catalogue["managedRoutes"]}:
        migrated = [root for root, *_ in catalogue["migratedManagedCases"]
                    if root.startswith(f"case:public/{provider}/")]
        if migrated:
            for (root, _), selector in migrated_case_bindings(catalogue, provider).items():
                bindings.setdefault(root, []).append(selector)
    review = catalogue["reviewedGameplayDue"]
    routes = {row[0]: row for row in catalogue["managedRoutes"]}
    for root, _, selector in review["childSelectors"]:
        if registered_control(selector, root, routes):
            root = "case:public/" + selector.replace(".", "/", 1)
        bindings.setdefault(root, []).append(selector)
    partition_roots = {row[0] for row in review.get("compilerPartitions", [])}

    rows, selector_owners, unreviewed = {}, {}, {}
    expanded_owners = set()
    for root, provider, owner, source, admission, counterpart in catalogue["managedRoutes"]:
        selectors = bindings.get(root, [])
        if f"{provider}.{owner}" == DIRECT_CONTROLS.get(provider):
            direct = DIRECT_CONTROLS[provider]
            workspace.require(selectors == [direct] * len(CONTROL_SPANS[direct]),
                              f"Changed direct timing membership for {provider}")
            selectors = []
        if provider in scenario.RECORDED_CASE_SUITES:
            partitioned_owner = (provider in scenario.OWNER_BOUND_CASE_SUITES or owner in scenario.grouped_probes(provider)
                                 or root in partition_roots)
            children = expansions.get(owner, [owner]) if partitioned_owner else [owner]
            workspace.require(isinstance(children, list) and bool(children)
                              and all(isinstance(child, str) and bool(child) for child in children),
                              f"Invalid catalogued case expansion for {root}")
            compiled = [f"{provider}.{child}" for child in children]
            workspace.require(set(selectors) <= set(compiled), f"Unregistered reviewed gameplay selector for {root}")
            selectors = compiled
            if partitioned_owner and owner in expansions:
                workspace.require(owner not in children, f"Self-referential case expansion for {root}")
                expanded_owners.add(owner)
        for selector in selectors:
            folded = selector.casefold()
            workspace.require(len(selector) <= 80 and re.fullmatch(r"[A-Za-z0-9][A-Za-z0-9_.-]*", selector)
                              and folded not in selector_owners,
                              f"Invalid or duplicate catalogued selector for {root}")
            selector_owners[folded] = root
        rows[root] = dict(owner=owner, provider=provider, admission=admission,
                          runner=providers[provider]["provider"], original=root in frozen,
                          dynamicInput=dynamic.get(root), reviewedPredicates=root in reviewed,
                          cataloguedSelectors=sorted(selectors))
        if not selectors and not providers[provider].get("localFamilies", provider in scenario.RECORDED_CASE_SUITES):
            # Held MatchFamilies uses Family.Probe's short names. These
            # bindings describe fixture ownership without admitting a run.
            prefix = f"case:public/{provider}/"
            if provider == "DUEL_MANAGED" and admission == "official-aggregate-held":
                family = root.removeprefix(prefix)
                method = {
                    "RidgeCapacity": "CheckRidgeCapacity",
                    "RidgeSiege.finished": "RidgeSiege",
                    "RidgeSiege.unfinished": "RidgeSiege",
                }.get(family, family)
                workspace.require(root.startswith(prefix) and owner == f"DuelChecks.{method}"
                                  and scenario.COMPILER_OWNER.fullmatch(owner),
                                  f"Invalid or substituted {provider} route owner for {root}")
                if family in ("RetakeChecks", "LastRefit"):
                    # MatchFamilies and RETAKE invoke the same RetakeFamilies
                    # factory. Its refit controls retain their original owner.
                    children = [child for key, suite, child, path, *_ in catalogue["managedRoutes"]
                                if suite == "RETAKE" and path == source and child.startswith("RetakeChecks.")
                                and key == f"case:public/RETAKE/{child}"]
                    workspace.require(children, f"Missing held family members for {root}")
                    rows[root]["cataloguedAggregateFamilies"] = sorted(f"{provider}.{child}" for child in children)
                else:
                    rows[root]["cataloguedAggregateOwner"] = f"{provider}.{family}"
            elif root == prefix + owner:
                rows[root]["cataloguedAggregateOwner"] = f"{provider}.{owner}"
        if counterpart and counterpart != root:
            rows[root]["counterpart"] = counterpart
        if root in frozen and root not in reviewed:
            unreviewed.setdefault(owner, []).append(root)
    workspace.require(expanded_owners == expansions.keys() and dynamic.keys() <= rows.keys()
                      and bindings.keys() <= rows.keys(),
                      "Unbound managed case expansion or dynamic input")
    return dict(originalRoutes=len(frozen), supplementalRoutes=len(rows) - len(frozen),
                cataloguedSelectors=len(selector_owners), routes=rows,
                directReaders=sorted(f"{provider}.{name}" for provider, names in scenario.direct_owners(catalogue).items()
                                     for name in names),
                originalRoutesWithoutReviewedPredicates=unreviewed,
                originalRoutesWithoutCataloguedSelectors=sorted(root for root in frozen
                                                                if not rows[root]["cataloguedSelectors"]),
                execution={},
                serialParallelEquivalence="unmeasured")


# These roots retain ordinary execution even when their gameplay identity is
# shared with a second entrance. Match owner, mode and executed case evidence
# before joining a counterpart. A provider pass is never a case result.
ROOT_COUNTERPARTS = (
    ("DRILL/Managed", "DRILL_MANAGED"),
    ("SITING/DuelChecks.WatchParity", "FRONTIER RIDGE_MANAGED"),
    ("WATCH_PRESSURE/DuelChecks.WatchPressure", "FRONTIER RIDGE_MANAGED"),
    ("ESTUARY/Checks.Estuary", "RIDGE_FOCUS"),
    ("REACH/DuelChecks.ReachChecks", "RIDGE_FOCUS RIDGE_MANAGED"),
    ("RIDGE_SCENARIOS/DuelChecks.RidgeFocus", "RIDGE_FOCUS RIDGE_MANAGED"),
    ("SITING/DuelChecks.SiteTrial", "RIDGE_FOCUS RIDGE_MANAGED"),
    ("FRONTIER/DuelChecks.FrontierArea", "RIDGE_MANAGED"),
    ("FRONTIER/DuelChecks.FrontierRoutes", "RIDGE_MANAGED"),
    ("COAST_EXPEDITION/DuelChecks.CoastExpedition", "RIDGE_OPENINGS"),
    ("SCENARIOS/DuelChecks.BayTraffic", "RIDGE_ROLES"),
    ("SCALE_HARVEST/DuelChecks.IndustrialHarvest", "RIDGE_ROLES"),
    ("SCENARIOS/DuelChecks.PowerCut", "RIDGE_ROLES"),
    ("ROSTER_SCHEMA/MatchSchema.Check", "SCENARIOS"),
    ("ESTUARY/DuelChecks.RidgeAdminV2", "SITING TRAIL"),
)
ROOT_VERIFIERS = (
    "FLIGHT_PATH/DuelChecks.FlightPath", "FLIGHT_SWEEP/DuelChecks.FlightSweep",
    "LAYOUT/LayoutChecks", "READINESS_CODEC/DuelChecks.ReadinessCodec",
    "ROSTER_SCHEMA/MatchSchema.Check", "SCRATCH/DuelChecks.ScratchChecks",
    "TERRAIN_REJECTION/TerrainRejectionChecks.Run", "WATCH_READBACK/WatchReadbackChecks.Run",
)
ROOT_SERVICES = (
    "DRILL/CheckLink.Closed", "DRILL/CheckLink.Safe", "DRILL/CheckLink.Unknown",
    "ESTUARY_HOST/NetworkChecks.CoastHost", "HISTORY_HOST/DuelChecks.HistoryHost",
    "RIDGE_FOCUS/NetworkChecks.Run", "ROLE_HOST/NetworkChecks.RoleHost", "SAVE_HOST/SaveHostChecks.Run",
)

# Native service roots may contain direct wire or storage controls as well as
# genuinely advancing matches. Keep the identified live inputs separate.
HISTORY_HOST_ROOT = "case:public/HISTORY_HOST/DuelChecks.HistoryHost"
HISTORY_HOST_SELECTOR = "HISTORY_HOST.DuelChecks.HistoryHost"
HISTORY_GAMEPLAY_SELECTOR = "ACTIVE_ROSTER.PackedCrossfire"
FOCUS_NETWORK_ROOT = "case:public/RIDGE_FOCUS/NetworkChecks.Run"
FOCUS_NETWORK_LEAVES = ("Transport", "Volley", "RidgeAdmission", "PresetLimits", "Frontier", "LiveCrossings",
                        "CoastHost", "RoleHost", "Ridge", "RidgeRematch", "FirstAdmission", "StalledReader")
FOCUS_HOST_COUNTERPARTS = {
    "Frontier": "case:public/FRONTIER/NetworkChecks.Frontier",
    "LiveCrossings": "case:public/TRAIL_HOST/NetworkChecks.LiveCrossings",
    "CoastHost": "case:public/ESTUARY_HOST/NetworkChecks.CoastHost",
    "RoleHost": "case:public/ROLE_HOST/NetworkChecks.RoleHost",
}
ROOT_CLOCK_CASES = {
    "DRILL/CheckLink.Closed": ("closed",),
    "DRILL/CheckLink.Safe": ("safe",),
    "DRILL/CheckLink.Unknown": ("unknown",),
    "ESTUARY_HOST/NetworkChecks.CoastHost": ("TransitSolo", "DockOrders/wide", "DockOrders/compact"),
    "ROLE_HOST/NetworkChecks.RoleHost": ("RoleOrders/open", "RoleOrders/fog"),
    "SAVE_HOST/SaveHostChecks.Run": ("SavedSolo", "SavedPractice", "SavedVolley"),
}


def service_games(catalogue, coverage):
    # Count original independent worlds, even when two entrypoints now read
    # the same recipe. A recipe cannot prove equal private opening bytes.
    evidence = catalogue["originalServiceGames"]
    groups = {FOCUS_NETWORK_ROOT: {}, HISTORY_HOST_ROOT: {}}
    workspace.require(re.fullmatch(r"[0-9a-f]{40}", evidence["source"]), "Missing service source revision")
    for root, selector, source, names in evidence["groups"]:
        workspace.require(root in groups and selector in root_selectors(coverage, root)
                          and re.fullmatch(r"Crossing/Tests/\w+\.cs:\d+(?:,\d+)*", source)
                          and isinstance(names, list) and names and all(type(n) is str and n for n in names),
                          "Missing or substituted original service case")
        groups[root].setdefault(selector, []).extend(names)
    focus = groups[FOCUS_NETWORK_ROOT]
    expected = {s.rsplit(".", 1)[-1]: n for s, n in scenario.focused_sessions(catalogue).items()}
    expected.update(Transport=29, Volley=6)
    expected.pop("RidgeAdmission")
    workspace.require({s.rsplit(".", 1)[-1]: len(m) for s, m in focus.items()} == expected
                      and groups[HISTORY_HOST_ROOT] == {"HISTORY_HOST.DuelChecks.HistoryHost": ["fresh-crossfire-source"]},
                      "Changed original service gameplay membership")
    for families in groups.values():
        names = [n for members in families.values() for n in members]
        workspace.require(len(names) == len(set(names)), "Duplicate original service gameplay case")
    return groups


def bind_original_roots(coverage, catalogue):
    routes = coverage["routes"]
    frozen = set(catalogue["originalManagedAdmissions"]["ordinary"])
    sources = {root: source for root, _, _, source, _, _ in catalogue["managedRoutes"]}
    prefix = "case:public/"
    roots = {}
    for kind, names in (("direct-verifier", ROOT_VERIFIERS), ("real-service", ROOT_SERVICES),
                        ("pipe-control", ("DRILL/CheckPipeBoundary",))):
        for name in names:
            root = prefix + name
            provider, owner = name.split("/", 1)
            if provider == "DRILL":
                owner = "DrillScenarios." + owner.partition(".")[0]
            elif provider == "LAYOUT":
                owner = "LayoutChecks.Run"
            workspace.require(routes.get(root, {}).get("owner") == owner
                              and (kind == "direct-verifier" or routes[root]["runner"] == "native"),
                              f"Missing or substituted original root {root}")
            row = roots[root] = dict(classification=kind)
            if name in ROOT_CLOCK_CASES:
                row.update(gameplayScope="native-clock", knownGameplayCases=list(ROOT_CLOCK_CASES[name]))
            if root == FOCUS_NETWORK_ROOT:
                row["gameplayScope"] = "mixed-leaf-reconciliation"
                sessions = scenario.focused_sessions(catalogue)
                expected = {f"RIDGE_FOCUS.NetworkChecks.Run.{leaf}" for leaf in FOCUS_NETWORK_LEAVES}
                workspace.require(expected == set(routes[root]["cataloguedSelectors"]),
                                  "Missing or substituted original focused network family")
                leaves = {}
                for leaf in FOCUS_NETWORK_LEAVES:
                    suffix = leaf + "-inline" if leaf in ("Transport", "Volley") else leaf
                    official = "case:public/NETWORK/" + suffix
                    counterpart = FOCUS_HOST_COUNTERPARTS.get(leaf)
                    workspace.require(routes.get(official, {}).get("admission") == "official-aggregate-held"
                                      and routes[official].get("counterpart") == counterpart
                                      and (counterpart is None or counterpart in frozen
                                           and routes[counterpart]["owner"] == routes[official]["owner"]
                                           and sources[counterpart] == sources[official]),
                                      f"Missing or substituted held network counterpart for {leaf}")
                    leaves[leaf] = dict(selector=f"RIDGE_FOCUS.NetworkChecks.Run.{leaf}",
                                        hostSessions=sessions[f"NetworkChecks.Run.{leaf}"],
                                        heldRoot=official, counterpart=counterpart,
                                        identity="unproved-input-or-outcome")
                # The focused case adds the Guard path. The held Ridge can
                # also select siege, so sharing the method cannot establish parity.
                leaves["Ridge"]["identity"] = "distinct-mode"
                # The original Focus invocation included both tick-zero checks.
                # Keep their ordinary observations separate from official NETWORK.
                for name in ("Transport", "RidgeAdmission"):
                    leaf = leaves[name]
                    leaf["openingAssertion"] = FOCUS_OPENING_ASSERTIONS[leaf["selector"]]
                admission = f"{prefix}NETWORK/OpeningAvailability"
                held_route = routes.get(admission, {})
                workspace.require(admission in catalogue["originalManagedAdmissions"]["official-aggregate-held"]
                                  and held_route.get("admission") == "official-aggregate-held"
                                  and held_route.get("owner") == "NetworkChecks.OpeningAvailability"
                                  and sources.get(admission) == sources[root],
                                  "Missing or substituted held focused opening admission")
                workspace.require(leaves["RidgeAdmission"]["hostSessions"] == 0,
                                  "Changed focused Ridge admission control")
                leaves["RidgeAdmission"]["identity"] = "admission-only"
                row["officialAdmission"] = admission
                # Both original LiveCrossings branches retain the raised
                # funding, including the fog-off branch without permit work.
                leaves["LiveCrossings"]["counterpartCases"] = list(
                    CONTROL_MEMBERS[DIRECT_CONTROLS["TRAIL_HOST"]])
                row["compiledLeaves"] = leaves
            elif root == HISTORY_HOST_ROOT:
                # The native reader checks valid and corrupted histories.
                # This invocation still generates its own occupied crossfire
                # source, so the recipe alone cannot establish shared identity.
                row.update(gameplayScope="replay-and-source-reconciliation",
                           sourceCounterpart=[ACTIVE_ROSTER_ROOT, "packed-eight-seat-crossfire"],
                           originalSourceIdentity="independently-generated-unproved",
                           originalDrawPolicy="fresh-private-deposits",
                           currentSourceIdentity="unproved")
            elif name not in ROOT_CLOCK_CASES:
                row["gameplayScope"] = "technical-control"
    for target, providers in ROOT_COUNTERPARTS:
        canonical = prefix + target
        workspace.require(canonical in frozen, f"Missing canonical original root {canonical}")
        owner = routes[canonical]["owner"]
        for provider in providers.split():
            root = f"{prefix}{provider}/{owner}"
            route = routes.get(root, {})
            workspace.require(root not in roots and route.get("counterpart") == canonical
                              and route["owner"] == owner and sources[root] == sources[canonical],
                              f"Missing or substituted original counterpart root {root}")
            roots[root] = dict(classification="counterpart", canonical=canonical)

    workspace.require(roots.keys() <= frozen and all(routes[root]["admission"] == "ordinary" for root in roots),
                      "Missing or reclassified frozen ordinary roots")
    coverage["originalRootDispositions"] = roots
    workspace.require(SITUATION_CONTROL_ROOT in frozen, "Missing portable situation control admission")
    routes[SITUATION_CONTROL_ROOT]["gameplayScope"] = "supplemental-preparation-control"
    groups = service_games(catalogue, coverage)
    for root, families in groups.items():
        roots[root]["knownGameplayCases"] = [n for members in families.values() for n in members]
    coverage["originalServiceGames"] = groups
    coverage["unresolvedGameplayProvenance"] = []
    settle_original_roots(coverage, catalogue)


def root_selectors(coverage, root):
    route = coverage["routes"][root]
    direct = route.get("cataloguedAggregateOwner")
    return route["cataloguedSelectors"] or ([direct] if direct in coverage["directReaders"] else [])


def settle_original_roots(coverage, catalogue):
    roots = coverage.get("originalRootDispositions", {})
    execution = coverage["execution"]
    for root, row in roots.items():
        route = coverage["routes"][root]
        provider = route["provider"]
        keys = root_selectors(coverage, root)
        cases = execution.get(provider, {}).get("cases", {})
        missing = [key for key in keys if cases.get(key, {}).get("status") != "passed"]
        if root in (FOCUS_NETWORK_ROOT, HISTORY_HOST_ROOT):
            families = coverage["originalServiceGames"][root]
            for selector in keys:
                if selector in missing:
                    continue
                children = cases[selector].get("verifiedChildren", ())
                opening = FOCUS_OPENING_ASSERTIONS.get(selector)
                if opening:
                    workspace.require(opening in children, f"Missing ordinary opening assertion for {selector}")
                # The typed reader checks the current execution order. The old
                # source inventory groups by owner and can have a different order.
                expected = families.get(selector, []) + ([opening] if opening else [])
                workspace.require(expected and Counter(children) == Counter(expected),
                                  f"Missing or substituted original service member for {selector}")
        row["execution"] = "unsupported" if not keys else "incomplete" if missing else "passed"
        row["selectors"] = keys
        row["unresolvedSelectors"] = missing
        if "canonical" not in row:
            continue
        canonical = row["canonical"]
        target = coverage["routes"][canonical]["provider"]
        target_cases = execution.get(target, {}).get("cases", {})
        target_keys = root_selectors(coverage, canonical)
        modes = [(catalogue["inventory"][key]["provider"], catalogue["inventory"][key]["recording"])
                 for key in (provider, target)]
        if modes[0] != modes[1]:
            row["identity"] = "distinct-mode"
        elif row["execution"] != "passed" or not target_keys or not all(
                target_cases.get(key, {}).get("status") == "passed" for key in target_keys):
            row["identity"] = "incomplete"
        else:
            def identities(results, selectors):
                return {key.partition(".")[2]: results[key].get("counterpartEvidence") for key in selectors}
            original = identities(cases, keys)
            comparison = identities(target_cases, target_keys)
            exact = original == comparison and all(
                proof and proof["owner"] == route["owner"] for proof in original.values())
            row["identity"] = "same-input-and-outcome" if exact else "unproved-input-or-outcome"


def counterpart_evidence(job, ticket, outcomes, path, batch):
    """Compare exact input histories and typed outcomes after verification of the family."""
    from feature_evidence import observed_case

    selector = job["key"]
    simulation = outcomes.get("simulation", {}).get("families", {}).get(selector)
    if (not simulation or not simulation["count"] or not observed_case(selector) or not job.get("owner")
            or job.get("privateHost") or job.get("hostEvidence")):
        return None
    raw = workspace.input_path(path, "output.log").read_bytes()
    if hashlib.sha256(raw).hexdigest() != ticket["log"]:
        return None
    observations = {}
    for line in raw.splitlines():
        if line.startswith(b"SCENARIO_OBSERVATION "):
            scenario.observe_line(line.decode("utf-8"), observations)
    if not observations or any(owner != selector for owner, _ in observations):
        return None
    records, drills = scenario.case_histories(path)
    hashes = sorted(workspace.sha(record) for record in records)
    if drills or simulation != dict(count=len(records), sha256=scenario.fingerprint(hashes)):
        return None
    return dict(owner=job["owner"], resource=job["resource"], openings=job.get("openings"),
                survey=job.get("survey"), observations={name: value for (_, name), value in observations.items()},
                histories=simulation, source=batch["source"], build=batch["build"], purpose=batch["purpose"])


def attach_saved_situations(coverage, catalogue, scenario_inputs, sealed_files):
    bindings, names = {}, set()
    for route in coverage["routes"].values():
        keys = [*route["cataloguedSelectors"], *route.get("cataloguedAggregateFamilies", ())]
        if aggregate := route.get("cataloguedAggregateOwner"):
            keys = [*keys, aggregate]
        for key in keys:
            folded = key.casefold()
            workspace.require(folded not in names, f"Ambiguous saved situation binding for {key}")
            bindings[key] = route
            names.add(folded)
    unbound = []
    for selector, inputs in catalogue.items():
        route = bindings.get(selector)
        if route is None:
            unbound.append(selector)
        else:
            route.setdefault("savedSituations", {})[selector] = inputs
    coverage["savedSituationSelectorsWithoutCataloguedBinding"] = sorted(unbound)

    history = coverage.get("originalRootDispositions", {}).get(HISTORY_HOST_ROOT)
    if history is not None:
        native_inputs = catalogue.get(HISTORY_HOST_SELECTOR, ())
        gameplay_inputs = catalogue.get(HISTORY_GAMEPLAY_SELECTOR, ())
        history.pop("currentInputFiles", None)
        history["currentSourceIdentity"] = "unproved"
        if (len(native_inputs) == 1 and native_inputs == gameplay_inputs
                and HISTORY_HOST_SELECTOR in bindings and HISTORY_GAMEPLAY_SELECTOR in bindings):
            prefix = f"{workspace.SITUATIONS}{native_inputs[0]}/"
            inputs = {leaf: sealed_files.get(prefix + leaf) for leaf in workspace.SITUATION_FILES}
            if all(workspace.is_digest(digest) for digest in inputs.values()):
                # This proves the current consumers share sealed input bytes.
                # It does not identify either of the frozen generated histories.
                history.update(currentSourceIdentity="same-sealed-situation", currentInputFiles=inputs)

    bound_sources = set()
    for selector, route in bindings.items():
        direct = scenario_inputs.get(selector)
        authors = {name: scenario_inputs[name] for name in catalogue.get(selector, ()) if name in scenario_inputs}
        if direct is None and not authors:
            continue
        sources = {selector: direct, **authors} if direct is not None else authors
        for name, groups in sources.items():
            for group, leaves in groups.items():
                for leaf in leaves:
                    path = workspace.relative(f"Crossing/Tests/Fixtures/Scenarios/{group}/{leaf}")
                    workspace.require(workspace.is_digest(sealed_files.get(path)),
                                      f"Missing sealed scenario input for {name}: {path}")
        evidence = route.setdefault("scenarioInputs", {})
        evidence[selector] = dict(direct=direct or {}, savedSituationAuthors=authors)
        bound_sources.update(sources)
    coverage["scenarioInputBindingsWithoutCataloguedConsumer"] = sorted(scenario_inputs.keys() - bound_sources)


def opening_inventory(catalogue, official):
    """Keep the existing case templates and assertion groups independent of discovery."""
    workspace.require(catalogue["openingCaseColumns"] ==
                      ["originalCaseId", "owners", "baselineReferences", "assertionIds", "parameters"]
                      and catalogue["openingAssertionColumns"] == ["identity", "role", "source", "requiredOutcome"],
                      "Unknown opening inventory columns")
    assertions = set()
    for identity, role, source, outcome in catalogue["openingAssertions"]:
        workspace.require(re.fullmatch(r"assert:r55/[a-z0-9-]+/[a-z0-9-]+", identity)
                          and identity not in assertions and role in {"+", "-", "±", "!", "i", "p"}
                          and source and outcome, "Invalid or duplicated opening assertion")
        assertions.add(identity)
    templates, referenced = {}, set()
    managed = catalogue["openingManagedCases"]
    siting = "case:r55/siting/615C/selected-crossing"
    workspace.require(managed == {siting: list(OPENING_SITING)}, "Changed canonical managed opening case")
    for identity, owners, source, groups, parameters in catalogue["openingCases"]:
        workspace.require(identity.startswith("case:r55/") and identity not in templates
                          and owners and len(owners) == len(set(owners)) and source
                          and groups and len(groups) == len(set(groups)) and parameters,
                          "Invalid or duplicated original opening case")
        bound = set()
        for group in groups:
            prefix = "assert:r55/" + group
            leaves = {key for key in assertions if key == prefix or key.startswith(prefix + "/")}
            workspace.require(bool(leaves), f"Unbound opening assertion group {group}")
            bound.update(leaves)
        referenced.update(bound)
        held = all(owner.partition(".")[0] in official for owner in owners)
        templates[identity] = dict(owners=owners, assertions=sorted(bound),
                                   state="official-held" if held else "instance-coverage-unknown")
    workspace.require(bool(templates) and referenced == assertions,
                      "Original opening assertions missing from case templates")
    workspace.require(siting in templates, "Missing canonical managed opening case")
    # Fixed original gameplay has one identity per case, irrespective of
    # its assertions, histories and entry points. Remaining dimensions come
    # from the compiled or observed production survey, never from templates.
    fixed = {"case:r55/memory/68231W/remembered": "short-direct",
             **{f"case:r55/manual/68231W/seat-{seat}": "eligible-candidate" for seat in (0, 1)},
             siting: "eligible-candidate"}
    headers = {name for name in templates if name.startswith("case:r55/opportunity/") and name.endswith("/header")}
    survey_query = "case:r55/standard/seed-{s}/survey"
    workspace.require(survey_query in templates, "Missing Standard survey query template")
    workspace.require(fixed.keys() <= templates.keys() and headers, "Missing original opening membership")
    instances = {name: dict(template=name, classification=kind) for name, kind in fixed.items()}
    instances[siting]["managedCase"] = managed[siting]
    # First-fit selection and the retained journey have different assignments.
    templates[siting]["proof"] = dict(firstFit=CROSSING_RESULTS[0], retainedJourney=list(CROSSING_RESULTS[1:]),
                                      sameDraw=False)
    # Standard opens one separate live economy world before its survey.
    # The deposit/rate loops and repeated returns are assertions on that case.
    economy_root, predicate = STANDARD_LIVE_ECONOMY
    workspace.require("STANDARD" in official and economy_root in catalogue["originalManagedAdmissions"]["official-aggregate-held"],
                      "Missing held Standard live economy")
    economy = dict(root=economy_root, predicate=predicate, state="official-held")
    return dict(templateCount=len(templates), assertionGroupCount=len(assertions), templates=templates,
                membership=dict(instances=instances, surveyQueries=sorted(headers | {survey_query}),
                                pendingTemplates=sorted(templates.keys() - fixed.keys() - headers - {survey_query})),
                executedPartition=None, standardEconomy=economy, allDueResolved=False)


OPENING_AUTHORITY = (r"survey=(?P<survey>[A-F0-9]{16}) scale=(?P<scale>[A-F0-9]{64}) "
                     r"capacity=(?P<capacity>capacity/[A-Za-z0-9/]+) rules=(?P<rules>[A-F0-9]{8})")
OPENING_HEADER = re.compile(r"OPENING SURVEY board=(?P<board>(?:0|[1-9][0-9]*)[CW]) draws=(?P<draws>[1-9][0-9]*) "
                            + OPENING_AUTHORITY)
OPENING_INSTANCE = re.compile(
    r'OPENING CASE (?P<case>\S+) requested=(?P<draw>0|[1-9][0-9]*) assigned=(?P<assigned>0|[1-9][0-9]*) '
    r'(?:substitution=(?P<why>null|"(?:[^"\\]|\\.)*") )?homes=(?P<home>[0-9]+),(?P<opponent>[0-9]+) '
    + OPENING_AUTHORITY + r" (?:opening=(?P<opening>[A-F0-9]{64})|source=(?P<source>[A-F0-9]{64}) "
    r"cursor=0/(?P<cursor>0|[1-9][0-9]*))")


def verify_opening_partition(catalogue, jobs, parts, *, coverage=None, combined=None, fresh_keys=frozenset()):
    """Reconcile the current compiled ticket set and its independent per-survey authority."""
    if coverage is None:
        coverage = opening_inventory(catalogue, scenario.OPENING_SUITES | {"STANDARD"})
    partition = {key for key in coverage["templates"] if key.startswith(("case:r55/delivery/", "case:r55/opportunity/"))}
    suites = {job["suite"] for job in jobs}
    workspace.require(len(suites) == 1 and suites <= scenario.OPENING_SUITES,
                      "Expected one authoritative opening partition, not its aliases")
    boards, instances, controls, measured = {}, {}, set(), {}
    authority_keys = ("survey", "scale", "capacity", "rules")
    for job in jobs:
        key, board = job["key"], job["survey"]
        log = parts / key / "output.log"
        evidence, _, _ = scenario.case_log(log)
        selector = key.removeprefix(job["suite"] + ".OpeningDeliveries.")
        identity = "case:r55/" + selector.replace(".", "/")
        workspace.require(identity not in instances, f"Duplicate realized opening {identity}")
        numeric = re.search(r"/request-([0-9]+)", identity)
        template = identity if numeric is None else identity.replace(numeric[0], "/request-{d}", 1)
        workspace.require(template in partition and template.split("/")[2] == board,
                          f"Unknown original opening template or substituted survey for {identity}")
        controls.add(scenario.opening_case_proof(log, job, evidence["recorded"]))
        metrics = evidence.get("caseMetrics", ())
        if metrics:
            workspace.require(len(metrics) == 1 and metrics[0]["CaseId"] == key,
                              f"Missing or foreign opening timing for {identity}")
            metric, = metrics
            if metric["Complete"]:
                branch = "delivery" if selector.startswith("delivery.") else selector.rsplit(".", 1)[-1]
                workspace.require(numeric is not None and metric["Passed"] is True
                                  and [s["Name"] for s in metric.get("Spans", ())] == [branch]
                                  and metric["ActorRows"] > 0 and metric["AcceptedOrders"] > 0
                                  and metric["HeldSteps"] == 0,
                                  f"Missing or substituted occupied opening span for {identity}")
                if key in fresh_keys:
                    measured[identity] = dict(setupTicks=metric["SetupTicks"], liveTicks=metric["LiveTicks"],
                                              liveUs=metric["LiveUs"])
        records = [line for line in log.read_text().splitlines() if line.startswith(("OPENING SURVEY ", "OPENING CASE "))]
        is_header = numeric is None
        parser = OPENING_HEADER if is_header else OPENING_INSTANCE
        match = parser.fullmatch(records[0]) if len(records) == 1 else None
        workspace.require(match is not None, f"Missing or invalid opening authority for {identity}")
        authority = {field: match[field] for field in authority_keys}
        if is_header:
            draws = int(match["draws"])
            workspace.require(match["board"] == board and draws <= len(jobs) and paired_draw_count(draws),
                              f"Invalid opening draw count for {board}")
            boards[board] = dict(draws=draws, **authority)
        else:
            workspace.require(match["case"] == identity and match["draw"] == numeric[1]
                              and match["home"] != match["opponent"]
                              and (match["why"] is not None) == bool(match["opening"])
                              and (not match["opening"] or
                                   bool(json.loads(match["why"])) == (match["assigned"] != match["draw"])),
                              f"Changed occupied opening case {identity}")
        instances[identity] = dict(template=template, board=board, **authority,
                                   requested=None if is_header else int(match["draw"]),
                                   assigned=None if is_header else int(match["assigned"]),
                                   source=None if is_header else match["source"],
                                   opening=None if is_header else match["opening"],
                                   homes=None if is_header else [int(match["home"]), int(match["opponent"])],
                                   applied=None if is_header or match["cursor"] is None else int(match["cursor"]))
    required = opening_members(partition, boards)
    workspace.require(len(controls) == 1 and required.keys() == instances.keys(),
                      "Missing, extra or inconsistent realized opening cases")
    for identity, row in instances.items():
        expected = boards[row["board"]]
        workspace.require(all(row[key] == expected[key] for key in authority_keys)
                          and (row["assigned"] is None or row["assigned"] < expected["draws"]),
                          f"Changed survey, rules or assigned draw for {identity}")
    control = controls.pop()
    workspace.require(combined is None or combined == [f"OPENINGS verified {control}"] * len(jobs),
                      "Opening case controls or recordings differ")
    proof = dict(boards=boards, instances=instances, controlIdentity=control)
    prior = coverage["executedPartition"]
    workspace.require(prior is None or prior == proof, "Changed or duplicate authoritative opening partition")
    coverage.pop("freshTimings", None)
    if measured:
        coverage["freshTimings"] = measured
    if prior is not None:
        return coverage
    for row in instances.values():
        coverage["templates"][row["template"]]["state"] = "partition-executed"
    coverage["executedPartition"] = proof
    membership = coverage["membership"]
    for identity, template in required.items():
        if template != identity:
            membership["instances"][identity] = dict(template=template, classification="eligible-candidate")
    membership["pendingTemplates"] = sorted(set(membership["pendingTemplates"]) - partition)
    return attach_opening_profiles(coverage, boards)


def paired_draw_count(draws):
    if type(draws) is not int or draws < 2:
        return False
    span = math.isqrt(4 * draws + 1)
    return span % 2 == 1 and span * span == 4 * draws + 1


def opening_profile_authority(log, selector):
    ticket = re.fullmatch(r"SCALE\.OpeningProfile\.(0|[1-9][0-9]*)\.(compact|wide)", selector)
    lines = log.read_text().splitlines()
    records = [line for line in lines if line.startswith("OPENING SURVEY ")]
    checked = [line.removeprefix("OPENING PROFILE ").split(",") for line in lines if line.startswith("OPENING PROFILE ")]
    header = OPENING_HEADER.fullmatch(records[0]) if len(records) == 1 else None
    draws = int(header["draws"]) if header is not None else 0
    workspace.require(ticket is not None and header is not None
                      and header["board"] == ticket[1] + ("C" if ticket[2] == "compact" else "W")
                      and paired_draw_count(draws) and len(checked) == 1 and len(checked[0]) == draws
                      and all(name == str(index) for index, name in enumerate(checked[0])),
                      f"Missing or changed opening profile for {selector}")
    return header["board"], dict(draws=draws, survey=header["survey"], scale=header["scale"],
                                 capacity=header["capacity"], rules=header["rules"])


def attach_opening_profiles(coverage, boards):
    # Profile checks share RidgeMap.Generate(seed, compact) with the
    # partition headers. Neither producer opens a second profile cohort here.
    membership = coverage["membership"]
    surveys = membership.setdefault("profileSurveys", {})
    for board, authority in boards.items():
        template = f"case:r55/profile/{board}/request-{{d}}"
        workspace.require(template in coverage["templates"] and paired_draw_count(authority["draws"])
                          and (board not in surveys or surveys[board] == authority),
                          f"Missing or changed original opening profile for {board}")
        if board not in surveys:
            surveys[board] = authority
            membership["pendingTemplates"].remove(template)
            for draw in range(authority["draws"]):
                identity = template.replace("{d}", str(draw))
                membership["instances"][identity] = dict(template=template, classification="short-direct")
    coverage["allDueResolved"] = not membership["pendingTemplates"]
    return coverage


def standard_pairs(homes):
    workspace.require(type(homes) is list and len(homes) >= 2
                      and all(type(home) is int and home >= 0 for home in homes) and len(homes) == len(set(homes)),
                      "Invalid Standard surveyed homes")
    return permutations(homes, 2)


def standard_scout_requests(homes):
    seen = set()
    for draw, pair in enumerate(standard_pairs(homes)):
        if not seen.issuperset(pair):
            yield [draw, 0]
            yield [draw, 1]
            seen.update(pair)
        if len(seen) == len(homes):
            break


def opening_members(partition, boards):
    required = {}
    for template in partition:
        board = template.split("/")[2]
        workspace.require(board in boards, f"Missing checked draw count for {board}")
        if "{d}" in template:
            for draw in range(boards[board]["draws"]):
                required[template.replace("{d}", str(draw))] = template
        else:
            required[template] = template
    return required


STANDARD_FIRST_RETURN = "case:r55/standard/0/first-return"


def standard_first_return_authority():
    path = workspace.input_path(ROOT, "Crossing/Tests/Fixtures/Scenarios/standard-first-return-origin/deposits.json")
    source = record(path)
    authority_fields = {"SurveyStamp": "[0-9A-F]{16}", "PhysicalRevision": "[0-9A-F]{64}",
                        "RulesDigest": "[0-9A-F]{8}"}
    workspace.require(type(source) is dict and type(source.get("Version")) is int and source["Version"] == 1
                      and source.get("Origin") == "simulator-generated"
                      and source.get("Case") == "STANDARD.DuelChecks.StandardChecks/first-return"
                      and type(source.get("Seed")) is int and source["Seed"] == 0
                      and all(type(source.get(field)) is str and re.fullmatch(pattern, source[field])
                              for field, pattern in authority_fields.items())
                      and workspace.is_digest(source.get("DepositRowsSha256")),
                      "Invalid sealed Standard first-return origin")
    return dict(Survey=source["SurveyStamp"], Scale=source["PhysicalRevision"], Rules=source["RulesDigest"],
                DepositRowsSha256=source["DepositRowsSha256"])


def standard_first_return_members(returns):
    fields = {"Survey", "Scale", "Capacity", "Rules", "DepositRowsSha256", "Homes", "Games"}
    workspace.require(type(returns) is dict and returns.keys() == fields
                      and type(returns["Capacity"]) is str and re.fullmatch("capacity/[A-Za-z0-9/]+", returns["Capacity"])
                      and type(returns["Games"]) is list and all(isinstance(game, list) and len(game) == 4
                          and all(type(value) is int and value >= 0 for value in game) for game in returns["Games"]),
                      "Invalid Standard first-return membership")
    workspace.require(all(returns[key] == value for key, value in standard_first_return_authority().items()),
                      "Changed sealed Standard first-return origin")
    homes = returns["Homes"]
    seen, instances = set(), {}
    games = iter(returns["Games"])
    for draw, requested in enumerate(standard_pairs(homes)):
        if seen.issuperset(requested):
            continue
        game = next(games, None)
        workspace.require(game is not None and game[0] == draw and game[1] < len(homes) * (len(homes) - 1),
                          "Missing or changed Standard paired first return")
        first, second = divmod(game[1], len(homes) - 1)
        workspace.require(game[2:] == [homes[first], homes[second + (second >= first)]],
                          "Standard first return changed the assigned homes")
        seen.update(game[2:])
        instances[f"{STANDARD_FIRST_RETURN}/request-{draw}"] = dict(
            template=STANDARD_FIRST_RETURN, classification="eligible-candidate",
            survey=returns["Survey"], assigned=game[1])
        if len(seen) == len(homes):
            break
    workspace.require(next(games, None) is None, "Extra or duplicated Standard paired first return")
    return instances


def opening_census(observations):
    """Bind compiled public cases to the original independent templates, without running held tests."""
    coverage = opening_inventory(record(ROOT / CATALOGUE), scenario.OPENING_SUITES | {"STANDARD"})
    original = coverage["templates"]
    profiles = {name.split("/")[2] for name in original if name.startswith("case:r55/profile/")}
    partition = {name for name in original if name.startswith(("case:r55/delivery/", "case:r55/opportunity/"))}
    rows = dict(observations)
    reason = "Missing, duplicated or substituted opening census"
    workspace.require(len(rows) == len(observations), reason)
    seeds = rows.pop("opening-census/standard", {})
    workspace.require(seeds.keys() == {"Seeds"} and type(seeds["Seeds"]) is int and seeds["Seeds"] > 0, reason)
    boards, scouts = {}, {}
    reference = None
    for board in sorted(profiles | {"613C", "613W"}):
        row = rows.pop("opening-census/survey/" + board, {})
        workspace.require(row.keys() == {"Board", "Seed", "Compact", "Draws", "Homes", "Survey", "Scale",
                                         "Capacity", "Rules", "Profile"}, reason)
        compact = board.endswith("C")
        profile = f"SCALE.OpeningProfile.{board[:-1]}.{'compact' if compact else 'wide'}"
        homes = row["Homes"]
        standard_pairs(homes)
        workspace.require(row["Board"] == board and type(row["Seed"]) is int and row["Seed"] == int(board[:-1])
                          and row["Compact"] is compact and row["Profile"] == (profile if board in profiles else None)
                          and paired_draw_count(row["Draws"]) and row["Draws"] == len(homes) * (len(homes) - 1)
                          and all(type(row[key]) is str for key in ("Survey", "Scale", "Capacity", "Rules"))
                          and re.fullmatch("[0-9A-F]{16}", row["Survey"]) and int(row["Survey"], 16)
                          and re.fullmatch("[0-9A-F]{64}", row["Scale"])
                          and re.fullmatch("capacity/[A-Za-z0-9/]+", row["Capacity"])
                          and re.fullmatch("[0-9A-F]{8}", row["Rules"]), reason)
        if board == "0W":
            reference = row
        if board in profiles:
            boards[board] = {key.lower(): row[key] for key in ("Draws", "Survey", "Scale", "Capacity", "Rules")}
        else:
            scouts[board] = row
    required = opening_members(partition, boards)
    for identity in required:
        name = "OpeningDeliveries." + identity.removeprefix("case:r55/").replace("/", ".")
        workspace.require(rows.pop("opening-census/ticket/" + name, None) ==
                          {"Selector": "SCALE_OPENING." + name, "Board": identity.split("/")[2]}, reason)
    returns = rows.pop("opening-census/standard-first-returns", {})
    workspace.require(type(returns) is dict and reference is not None and returns
                      and all(returns.get(key) == reference[key] for key in ("Survey", "Scale", "Capacity", "Rules", "Homes")),
                      "Missing or substituted Standard first-return opening census")
    first_returns = standard_first_return_members(returns)
    workspace.require(not rows, reason)
    attach_opening_profiles(coverage, boards)
    membership = coverage["membership"]
    instances = membership["instances"]
    for identity, template in required.items():
        if template != identity:
            instances[identity] = dict(template=template, classification="eligible-candidate")
    privacy = "case:r55/standard/seed-{s}/privacy-seat-{n}"
    travel = "case:r55/standard/613{W,C}/request-{d}/seat-{n}"
    for seed in range(min(8, seeds["Seeds"])):
        for seat in range(2):
            key = privacy.replace("{s}", str(seed)).replace("{n}", str(seat))
            instances[key] = dict(template=privacy, classification="eligible-candidate")
    for board, row in scouts.items():
        for draw, seat in standard_scout_requests(row["Homes"]):
            key = f"case:r55/standard/{board}/request-{draw}/seat-{seat}"
            instances[key] = dict(template=travel, classification="eligible-candidate", survey=row["Survey"])
    instances.update(first_returns)
    coverage["standardFirstReturns"] = returns
    membership["pendingTemplates"] = sorted(set(membership["pendingTemplates"]) - partition
                                           - {privacy, travel, STANDARD_FIRST_RETURN})
    coverage["allDueResolved"] = not membership["pendingTemplates"]
    return coverage


def attach_standard_openings(coverage, log):
    """Expand one verified Standard run at the original independent case boundaries."""
    records = {"seeds": [], "returns": [], "privacy": [], "travel": []}
    lines = log.read_text().splitlines()
    economy_records = [re.fullmatch(r"RECORDED LiveEconomy ([1-9][0-9]*) verified, ([0-9]+) staged", line)
                       for line in lines if line.startswith("RECORDED LiveEconomy ")]
    workspace.require(len(economy_records) == 1 and economy_records[0] is not None
                      and int(economy_records[0][2]) <= int(economy_records[0][1]),
                      "Missing or invalid Standard live economy history")
    for line in lines:
        if line.startswith("OPENING STANDARD "):
            name, _, body = line.removeprefix("OPENING STANDARD ").partition(" ")
            workspace.require(name in records, "Unknown Standard opening membership")
            row = json.loads(body, object_pairs_hook=workspace.unique)
            workspace.require(type(row) is dict, "Invalid Standard opening membership")
            records[name].append(row)
    workspace.require(len(records["seeds"]) == len(records["returns"]) == 1 and len(records["travel"]) == 2,
                      "Missing or duplicate Standard opening membership")
    expected = coverage["membership"]
    templates = (STANDARD_FIRST_RETURN, "case:r55/standard/seed-{s}/privacy-seat-{n}",
                 "case:r55/standard/613{W,C}/request-{d}/seat-{n}")
    prospective = coverage.get("standardFirstReturns")
    workspace.require(coverage["standardEconomy"]["state"] == "official-held"
                      and (prospective is not None or set(templates) <= set(expected["pendingTemplates"])),
                      "Repeated or unowned Standard opening membership")

    def stamp(value):
        return type(value) is str and re.fullmatch(r"[A-F0-9]{16}", value) and int(value, 16) > 0

    def whole_numbers(values, width):
        return type(values) is list and all(type(row) is list and len(row) == width
                                           and all(type(value) is int and value >= 0 for value in row) for row in values)

    seeds, = records["seeds"]
    workspace.require(set(seeds) == {"Count"} and type(seeds["Count"]) is int and seeds["Count"] > 0,
                      "Invalid Standard seed count")
    returns, = records["returns"]
    instances = standard_first_return_members(returns)
    workspace.require(prospective is None or prospective == returns,
                      "Standard first returns differ from the prospective census")

    privacy = records["privacy"]
    workspace.require(len(privacy) == min(seeds["Count"], 8), "Incomplete Standard privacy seeds")
    for seed, row in enumerate(privacy):
        workspace.require(set(row) == {"Seed", "Survey", "Draws", "Seats", "Compared"}
                          and type(row["Seed"]) is int and row["Seed"] == seed and stamp(row["Survey"])
                          and paired_draw_count(row["Draws"]) and type(row["Seats"]) is int and row["Seats"] == 2
                          and type(row["Compared"]) is int and row["Compared"] == row["Draws"] * row["Seats"],
                          "Missing or changed Standard privacy comparison")
        # A seat's rival histories are operands of the privacy comparison,
        # not independent results to which a common verdict can be copied.
        for seat in range(row["Seats"]):
            identity = templates[1].replace("{s}", str(seed)).replace("{n}", str(seat))
            instances[identity] = dict(template=templates[1], classification="eligible-candidate", survey=row["Survey"])

    widths = set()
    for row in records["travel"]:
        workspace.require(set(row) == {"Board", "Survey", "Homes", "Travelled"} and row["Board"] in ("613C", "613W")
                          and row["Board"] not in widths and stamp(row["Survey"]) and whole_numbers(row["Travelled"], 2),
                          "Invalid or duplicate Standard scout survey")
        widths.add(row["Board"])
        required = list(standard_scout_requests(row["Homes"]))
        workspace.require(row["Travelled"] == required, "Missing or changed Standard scout request or seat")
        for draw, seat in required:
            identity = f"case:r55/standard/{row['Board']}/request-{draw}/seat-{seat}"
            instances[identity] = dict(template=templates[2], classification="eligible-candidate", survey=row["Survey"])
    if prospective is None:
        workspace.require(instances.keys().isdisjoint(expected["instances"]), "Duplicate Standard opening case")
    else:
        census = {key: value for key, value in expected["instances"].items() if value["template"] in templates}
        workspace.require(instances.keys() == census.keys()
                          and all(all(instances[key].get(field) == value for field, value in row.items())
                                  for key, row in census.items()),
                          "Standard original membership differs from the prospective census")
    expected["instances"].update(instances)
    expected["pendingTemplates"] = sorted(set(expected["pendingTemplates"]) - set(templates))
    coverage["standardEconomy"]["state"] = "recorded"
    coverage["allDueResolved"] = not expected["pendingTemplates"]
    return coverage


def verify_migrated_cases(jobs, catalogue, provider):
    """Reconcile compiled tickets with independent original child bindings."""
    selectors = set(migrated_case_bindings(catalogue, provider).values())
    workspace.require(len(jobs) == len(selectors) and {job["key"] for job in jobs} == selectors
                      and all(job["suite"] == provider for job in jobs),
                      f"Compiled cases differ from the original managed case bindings for {provider}")


def verify_contention_readback(path, provider, review, expected=None):
    pair = int(provider.removeprefix("CONTENTION_"))
    claims = {}
    evidence, _, _ = scenario.case_log(path, claims=claims)
    reviewed = dict(stepsPerArm=review["stepsPerArm"], offsetTicks=review["offsetTicks"],
                    shifted=pair in review["shiftedPairs"])
    workspace.require(claims == {provider: reviewed} and (expected is None or evidence["log"] == expected),
                      f"Missing or changed original Contention outcomes for {provider}")


def verify_reviewed_roster_outcomes(path, selector, expected=None):
    return require_case_result(path, selector, expected)


def require_case_result(path, selector, expected=None):
    claims = {}
    evidence, errors, _ = scenario.case_log(path, claims=claims)
    workspace.require((expected is None or evidence["log"] == expected) and set(claims) == {selector}
                      and len(evidence.get("caseMetrics", ())) == 1
                      and not any(line.startswith(scenario.FATAL_MARKERS) for line in errors),
                      f"Missing or changed executable result for {selector}")
    return claims[selector]


def verify_reviewed_probe_outcomes(path, selector, expected=None):
    if (selector in TRAIL_GROUPS or selector in FLIGHT_CASES or selector in TRAIL_CASES
            or selector in TRAIL_PROBE_PREDICATES or selector in SCOUT_CASES
            or selector in DUE_OUTCOME_CASES or selector in ORDER_BATCH_OUTCOME_CASES
            or selector in STANDING_CONTRACTS or selector in ENDINGS_SPANS
            or selector == LAND_ADMISSION or selector in DENIAL_OBSERVATIONS
            or observed_span_case(selector) or observed_target_case(selector)):
        require_case_result(path, selector, expected)


def order_batch_timing(outcomes):
    setup_ticks = live_ticks = live_us = 0
    meets = True
    for selector, required_ticks in ORDER_BATCH_CASES.items():
        result = outcomes.get(selector)
        failure = dict(selector=selector)
        if result is None:
            return dict(disposition="no-current-evidence", **failure)
        if result["status"] != "passed":
            return dict(disposition="reused" if result["status"] == "reused" else "unsuccessful", **failure)
        row = result.get("timing")
        if row is None:
            return dict(disposition="missing-timing", **failure)
        if row.get("CaseId") != selector or row.get("Passed") is not True:
            return dict(disposition="unmatched-timing", **failure)
        wanted_reason = None if required_ticks else "no-gameplay-boundary"
        if row.get("Complete") is not bool(required_ticks) or row.get("Reason") != wanted_reason:
            return dict(disposition="incomplete-timing", reason=row.get("Reason"), **failure)
        if (any(type(row.get(key)) is not int for key in ("SetupTicks", "LiveTicks", "LiveUs"))
                or row["SetupTicks"] < 0 or row["LiveTicks"] != required_ticks
                or (row["LiveUs"] <= 0 if required_ticks else row["LiveUs"] != 0)):
            return dict(disposition="invalid-timing", **failure)
        setup_ticks += row["SetupTicks"]
        live_ticks += required_ticks
        live_us += row["LiveUs"]
        meets &= required_ticks * 1_000_000 >= GAMEPLAY_TICKS_PER_SECOND * row["LiveUs"]
    return dict(disposition="at-or-above-threshold" if meets else "below-threshold",
                setupTicks=setup_ticks, liveTicks=live_ticks, liveUs=live_us)


def verify_roster_ai_captures(folder, outcome, members):
    histories = scenario.simulation(folder, outcome["native"], outcome["recorded"])
    workspace.require(histories == outcome.get("simulation")
                      and all(histories.get("families", {}).get(member, {}).get("count", 0) > 0
                              for member in members),
                      "Missing or changed roster AI captures")


def roster_ai_timing(outcomes, members):
    setup_ticks = live_ticks = live_us = 0
    for selector in members:
        result = outcomes.get(selector)
        if result is None:
            return dict(disposition="no-current-evidence", selector=selector)
        if result["status"] != "passed":
            disposition = "reused" if result["status"] == "reused" else "unsuccessful"
            return dict(disposition=disposition, selector=selector)
        row = result.get("timing")
        if row is None:
            return dict(disposition="missing-timing", selector=selector)
        if row.get("CaseId") != selector or row.get("Passed") is not True:
            return dict(disposition="unmatched-timing", selector=selector)
        if row.get("Complete") is not True:
            return dict(disposition="incomplete-timing", selector=selector, reason=row.get("Reason"))
        if (any(type(row.get(key)) is not int for key in ("SetupTicks", "LiveTicks", "LiveUs"))
                or row["SetupTicks"] < 0 or row["LiveTicks"] <= 0 or row["LiveUs"] <= 0):
            return dict(disposition="invalid-timing", selector=selector)
        setup_ticks += row["SetupTicks"]
        live_ticks += row["LiveTicks"]
        live_us += row["LiveUs"]
    meets = live_ticks * 1_000_000 >= GAMEPLAY_TICKS_PER_SECOND * live_us
    return dict(disposition="at-or-above-threshold" if meets else "below-threshold",
                setupTicks=setup_ticks, liveTicks=live_ticks, liveUs=live_us)


def verify_ending_transitions(selector, by_name, require_span):
    for name in ENDINGS_SPANS[selector]:
        family, *axes = name.split("/")
        branch = axes[-1]
        span = by_name[name]
        workspace.require(span["ActorRows"] > 0, f"Missing occupied endings world for {name}")
        # These controls advance once to a draw, then reject both late
        # concessions and keep the exact terminal tick on a second Step.
        if (family in ("IsolatedVessel", "SpentSea") or family == "LastDelivery" and branch == "lost-dock"
                or family == "LastGuns" and branch == "short-gun-separated" or family == "LastPier" and branch == "20000"
                or family == "LastFacade" and branch == "1-mm" or family == "LastStudy" and branch == "unpaid"):
            require_span(span, ticks=1, accepted=0, rejected=2, held=1)
            continue
        match family:
            case "LastGuardRound":
                if branch == "concede":
                    require_span(span, ticks=1, accepted=2, rejected=0, held=1)
                else:
                    require_span(span, minimum=2, accepted=2 if branch == "miss" else 1, rejected=0, held=1)
            case "PaidLastSurveyor":
                require_span(span, minimum=2, accepted=1, rejected=0)
            case "ReserveLastSurveyor":
                require_span(span, minimum=4, accepted=1, rejected=4, held=1)
            case "CutterWithReachableHQ":
                require_span(span, ticks=1, accepted=0, rejected=0)
            case "LastPassengers":
                require_span(span, minimum=3, accepted=2, rejected=0)
            case "LastDelivery":
                require_span(span, minimum=2 if branch == "loading" else 1,
                             accepted=3 if branch == "loading" else 0, rejected=0)
            case "LastGuns":
                if branch == "broadside-immediate":
                    require_span(span, ticks=1, accepted=0, rejected=0)
                else:
                    require_span(span, accepted=1, rejected=0)
            case "LastFacade":
                require_span(span, accepted=1, rejected=0)
            case "LastPier":
                if branch == "20000-stock":
                    require_span(span, ticks=1, accepted=0, rejected=0)
                elif branch == "24000-hidden":
                    require_span(span, minimum=3, accepted=3, rejected=0)
                else:
                    require_span(span, minimum=2, accepted=2, rejected=0)
            case "LastLaunch":
                require_span(span, minimum=5, accepted=4, rejected=1)
                workspace.require(span["LiveTicks"] % 2 == 1, f"Launch retry changed its funded duration for {name}")
            case "LastStudy":
                require_span(span, minimum=4, accepted=3, rejected=0)
            case "LastSalvage":
                if branch == "crew":
                    require_span(span, minimum=2, accepted=2, rejected=0)
                else:
                    require_span(span, ticks=1, accepted=1, rejected=0)
            case "LastObserver":
                require_span(span, ticks=3 if branch == "fresh" else 1)
            case "RecoveryEdges":
                # The Far Shore seat also commissions the kiln before the haul.
                require_span(span, minimum=5, accepted=12 if branch == "seat-0" else 11, rejected=3)
            case "LastWatch":
                require_span(span, ticks=6 if branch == "dawn" else 3, accepted=0, rejected=0)
            case "TerminalVolley":
                require_span(span, minimum=2, accepted=1 if branch == "one-short" else 2,
                             rejected=0 if branch == "complete" else 1)
            case _:
                raise ValueError(f"Unknown ending transition for {name}")


def verify_partition_transitions(selector, owners, by_name):
    def require_span(span, *, ticks=None, minimum=1, accepted=None, rejected=None, stable_rows=False, held=0):
        moved = span["LiveTicks"]
        workspace.require(moved >= minimum and (ticks is None or moved == ticks)
                          and span["HeldSteps"] == held and span["LiveUs"] > 0
                          and (accepted is None or span["AcceptedOrders"] == accepted)
                          and (rejected is None or span["RejectedOrders"] == rejected)
                          and (not stable_rows or span["ActorRows"] > 0 and span["ActorRows"] % moved == 0),
                          f"Unexpected gameplay transition for {selector}/{span['Name']}")

    if selector == DRILL_MANAGED:
        workspace.require(owners == DRILL_SPANS, "Changed Drill interval ownership")
        for name, span in by_name.items():
            require_span(span)
            workspace.require(span["ActorRows"] > 0, f"Missing active Drill actors for {name}")
        return
    if selector in WORLD_INTERVALS:
        workspace.require(owners == WORLD_INTERVALS[selector], f"Changed world interval ownership for {selector}")
        for name, span in by_name.items():
            if selector == REACH_COMMAND_SERVICE:
                courier = name.endswith("/commissioned-courier-8-and-2")
                require_span(span, minimum=31, ticks=None if courier else 61)
                workspace.require(span["ActorRows"] > 0 and span["AcceptedOrders"] > 0,
                                  f"Missing live service work for {name}")
                continue
            accepted, rejected = interval_orders(selector, name)
            minimum = {BEACH_CONVOY: 31, FREIGHT_TICKET: 60}.get(selector, 1)
            require_span(span, minimum=minimum, accepted=accepted, rejected=rejected)
        return
    if selector in SITING_SPANS:
        for name, span in by_name.items():
            workspace.require(span["ActorRows"] > 0, f"Missing occupied siting work for {name}")
            if name.startswith("FreeSites/PaidDeploymentLots/"):
                require_span(span, accepted=2, rejected=0)
            elif selector == SITING_BANK and name.endswith("/single"):
                require_span(span, ticks=91 if "/seat-0/" in name else 61, accepted=1, rejected=2)
            else:
                require_span(span)
        return
    if selector in SERVICE_SPANS:
        for name, span in by_name.items():
            workspace.require(span["ActorRows"] > 0 and span["AcceptedOrders"] > 0,
                              f"Missing occupied service transition for {name}")
            require_span(span)
        return
    if selector in FOCUS_SUPPLY_SPANS:
        for name, span in by_name.items():
            workspace.require(span["ActorRows"] > 0, f"Missing live supply actors for {name}")
            if name.startswith("ContestedSupply/"):
                require_span(span, accepted=2, rejected=2)
            else:
                workspace.require(span["AcceptedOrders"] > 0, f"Missing live supply orders for {name}")
                require_span(span)
        return
    if selector == LAND_ADMISSION:
        require_span(by_name["evacuation-and-paid-ticket"], ticks=1, accepted=2, rejected=0)
        return
    if selector in ENDINGS_SPANS:
        verify_ending_transitions(selector, by_name, require_span)
        return
    if selector == FIELD_ANGLES:
        for (_, predicate), (name,) in owners.items():
            variant = predicate.split("/")[1]
            span = by_name[name]
            if variant == "crest":
                require_span(span, ticks=2, accepted=3, rejected=1, stable_rows=True)
            elif variant == "moving":
                require_span(span, minimum=3, accepted=4, rejected=4, stable_rows=True)
            else:
                # Instant return plus a projectile that must settle later.
                facing = variant not in ("zero-heading", "coincident-zero-heading")
                require_span(span, minimum=2, accepted=2 + facing, rejected=0, stable_rows=True)
        return
    if selector in STANDING_CONTRACTS:
        _, names = STANDING_CONTRACTS[selector]
        spans = [by_name[name] for name in names]
        outcome = selector.removeprefix(STANDING_PREFIX)
        if outcome == "PaidRecruitmentReplacement":
            recruit, replace = spans
            require_span(recruit, minimum=3, accepted=9, rejected=6)
            require_span(replace, accepted=1, rejected=0)
        else:
            live, = spans
            if outcome.startswith("SurveyedThreat"):
                require_span(live, ticks=1, accepted=1, rejected=0)
            elif outcome == "UnsafeTrip":
                # One normal 30 Hz work interval plus two movement steps.
                require_span(live, ticks=30 + 2, accepted=2, rejected=0)
            elif outcome == "UnknownAndLoadedCarrier":
                require_span(live, minimum=3, accepted=5, rejected=0)
            else:
                require_span(live, minimum=2, accepted=3, rejected=0)
        workspace.require(all(span["ActorRows"] > 0 for span in spans),
                          f"Missing living standing-order actors for {selector}")
        return
    if selector == WORKS_RECOVERY:
        for (_, predicate), (name,) in owners.items():
            span = by_name[name]
            before = predicate.endswith("/before")
            # Cancel and fund a second repair only in the before-loss arm.
            require_span(span, minimum=3, accepted=6 if before else 4, rejected=6 if before else 5)
            workspace.require(span["ActorRows"] > 0, f"Missing live worksite recovery for {name}")
            if before:
                after = by_name[name.removesuffix("before") + "after"]
                workspace.require(span["LiveTicks"] > after["LiveTicks"],
                                  f"Cancelled recovery did not redo funded work for {name}")
        return
    doctrine = DOCTRINE.fullmatch(selector)
    if doctrine:
        seat, branch = map(int, doctrine.groups())
        editor = seat == 0
        for names in owners.values():
            funding, completion, *intact = (by_name[name] for name in names)
            # Both buy, cancel and fund again, then advance 59 ticks. Seat 0
            # also deliberately attempts one held step and takes one manual step.
            require_span(funding, ticks=59 + editor, accepted=12 if editor else 3, rejected=4,
                         stable_rows=True, held=int(editor))
            if intact:
                # Custodian branch 2 also queues a guard and changes grid priority.
                require_span(completion, minimum=3, accepted=4 if seat == 1 and branch == 2 else 2, rejected=2)
                credit, lab_loss = intact
                require_span(credit, minimum=2, accepted=0, rejected=0)
                require_span(lab_loss, ticks=1, accepted=0, rejected=0)
                workspace.require(credit["ActorRows"] > 0 and lab_loss["ActorRows"] > 0,
                                  f"Missing Guard credit or surviving upgrade for {selector}")
            else:
                require_span(completion, minimum=3, accepted=4, rejected=4)
            workspace.require(completion["ActorRows"] > 0, f"Missing live paid work for {selector}")
        return
    if selector in LIVE_OPENING_SPANS:
        for (_, predicate), (exposure_name, decision_name) in owners.items():
            exposure, decision = by_name[exposure_name], by_name[decision_name]
            require_span(exposure, ticks=LIVE_OPENING_DECISION_TICK - LIVE_OPENING_CUT_TICK)
            mode = predicate.rsplit("/", 1)[-1]
            minimum_edits = 1 + (mode != "unchanged") + (mode == "fog-off")
            workspace.require(exposure["AcceptedOrders"] >= minimum_edits and exposure["ActorRows"] > 0
                              and decision["LiveTicks"] == decision["ActorRows"] == decision["HeldSteps"] == 0
                              and decision["LiveUs"] > 0 and decision["AcceptedOrders"] >= 1,
                              f"Missing legal exposure or controller decision for {selector}/{predicate}")
        return
    if selector in TRAIL_PROBE_SPANS:
        for name, span in by_name.items():
            if name.startswith("BridgePermits/"):
                if name.endswith("/settlement"):
                    require_span(span, accepted=0, rejected=0)
                    workspace.require(span["ActorRows"] > 0, f"Missing settlement for {name}")
                else:
                    orders = 2 if name.endswith("/control") else 3 + ("/cancel/" in name)
                    require_span(span, minimum=0, ticks=0, accepted=orders, rejected=0)
                    workspace.require(span["ActorRows"] == 0, f"Unexpected steps during orders for {name}")
            elif name.startswith("PlayerSpan/"):
                placing = name.endswith("/construction")
                accepted = int(placing or name.endswith("/sight-and-crossing"))
                require_span(span, accepted=accepted, rejected=None if placing else 0)
                workspace.require(span["ActorRows"] > 0 and (not placing or span["RejectedOrders"] >= 4),
                                  f"Missing construction control for {name}")
            elif name.startswith("FreeTerrain/"):
                orders = {"construction": (1, 0), "control": (0, 0), "crossing-and-repair": (6, 3)}
                accepted, refused = orders[name.rsplit("/", 1)[1]]
                require_span(span, accepted=accepted, rejected=refused)
                workspace.require(span["ActorRows"] > 0, f"Missing free crossing for {name}")
            elif name.endswith("/reservation"):
                require_span(span, ticks=0, minimum=0, accepted=3, rejected=2)
                workspace.require(span["ActorRows"] == 0, f"Added gameplay steps to {name}")
            elif name.endswith("/ammunition"):
                require_span(span, ticks=6)
                workspace.require(span["ActorRows"] > 0 and span["AcceptedOrders"] >= 4,
                                  f"Missing paid pack or cancellation for {name}")
            else:
                require_span(span, minimum=122 if "/RecruitmentFloor/" in name else 31)
                workspace.require(span["ActorRows"] > 0 and span["AcceptedOrders"] >= 4,
                                  f"Missing occupied Trail work for {name}")
        return
    if selector in FLIGHT_CASES or selector in TRAIL_CASES:
        span, = by_name.values()
        if selector in FLIGHT_CASES:
            # Two paid attack commands for the reciprocal flight, one
            # explicit approach command for a fitted Dock.
            paid = FLIGHT_CASES[selector] == "real-paid-guard-transit"
            require_span(span, minimum=3, accepted=2 if paid else 1, rejected=0)
        elif TRAIL_CASES[selector][1] == "north-convoy":
            # Three field permits, the engineer's exit and both travellers'
            # orders. The shifted repeat permit must be refused.
            require_span(span, minimum=2, accepted=6, rejected=1)
        else:
            # Fifteen held-route ticks, then separate laden and outbound legs.
            require_span(span, minimum=17, accepted=4, rejected=0)
        workspace.require(span["ActorRows"] > 0, f"Missing occupied flight or Trail transition for {selector}")
        return

    if selector in PLAY_ORDERS_SPANS:
        # Staff, rally and commission. The haul changes duties twice before
        # manual Gather. Three guards receive hold, march and a new policy.
        require_span(by_name["PlayOrders/PlayStaffing"], accepted=8, rejected=0)
        require_span(by_name["PlayOrders/PlayHaul"], accepted=3, rejected=0)
        require_span(by_name["PlayOrders/PlayMarchPolicies"], ticks=31, accepted=9, rejected=0)
        return
    if selector in FOCUS_ENGINEERING_SPANS:
        for name, span in by_name.items():
            require_span(span, held=int(name == FOCUS_COLLAPSE + "/warning"))
        return
    if selector in TACTICAL_DETAIL_SPANS:
        for name, span in by_name.items():
            require_span(span, ticks=3 if name.startswith("TacticalVolley/") else None)
        return
    if selector == TACTICAL_GROUP:
        for (_, predicate), (name,) in owners.items():
            span = by_name[name]
            _, action, *_ = predicate.split("/")
            outside = "/margin-1/" in predicate or predicate.endswith("/margin-1")
            if action == "NearFace":
                # One launch step and at least one subsequent flight step.
                # The actor census is taken before each step, through the
                # settling impact, so it is constant along the flight.
                require_span(span, minimum=2, accepted=2, rejected=1, stable_rows=True)
            elif action == "TurnCarrier":
                # The initial hold, turned launch, then the actual flight.
                require_span(span, minimum=3, accepted=1, rejected=0, stable_rows=True)
            elif action == "StationaryGun":
                require_span(span, ticks=1, accepted=1 if outside else 2, rejected=int(outside))
            elif action == "CancelSweep":
                require_span(span, ticks=1, accepted=2, rejected=2)
            elif predicate.endswith("/player"):
                require_span(span, ticks=1, accepted=int(not outside), rejected=int(outside))
            else:
                # The out-of-range AI arm steps once. Its controller can
                # issue other commands beyond the explicit attack.
                require_span(span, ticks=1)
                workspace.require(span["AcceptedOrders"] >= 1, f"Missing attack for {selector}/{name}")
        return

    if selector in CONTROL_SPANS:
        # The typed control reader already checks the original outcome and
        # the ordered intervals. Reuse that exact assignment when apportioning time.
        workspace.require(owners == CONTROL_SPANS[selector], f"Changed gameplay span owners for {selector}")
        if selector == "ACTIVE_SCALE.DuelChecks.ActiveScaleChecks":
            for span in by_name.values():
                require_span(span, ticks=4, stable_rows=True)
        return

    power = POWER_CUT.fullmatch(selector)
    workspace.require(power is not None, f"Unknown gameplay span owner for {selector}")
    clinic = power[1] == "Clinic"
    durations = set()
    for primary, control in owners.values():
        raid, held = by_name[primary], by_name[control]
        require_span(raid, accepted=4 if clinic else 5, rejected=int(clinic))
        require_span(held, accepted=1, rejected=0, stable_rows=True)
        # Both branches use the same effective study, repair and duty
        # settings. A clinic control advances two repair intervals; the
        # raid advances seven plus research. The kiln control takes duty
        # minus one, and the raid adds repair, research and three steps.
        repair, odd = divmod(held["LiveTicks"], 2)
        minimum = 7 * repair if clinic else held["LiveTicks"] + 3
        workspace.require((not clinic or not odd) and raid["LiveTicks"] > minimum,
                          f"Unexpected power-cut interval for {selector}/{primary}")
        durations.add((raid["LiveTicks"], held["LiveTicks"]))
    workspace.require(len(durations) == 1, f"Mismatched doctrine transition lengths for {selector}")


def partition_gameplay_timing(selector, owners, row):
    """Split a verified ticket exactly once. Control runs stay with their observed case."""
    spans = row.get("Spans", ())
    # The delivery loading span belongs to the retained-dock leaf, with
    # the lost-dock control executed between those two stages.
    original = owners
    if selector == SPECIALIST_BRIDGES:
        owners = specialist_spans(owners, {s["Name"].removesuffix("/unwithdrawn-casualty")
                                            for s in spans if s["Name"].endswith("/unwithdrawn-casualty")})
    assigned = [name for names in owners.values() for name in names]
    expected = ENDINGS_SPANS.get(selector, assigned)
    workspace.require(len(assigned) == len(expected) == len(set(assigned)) and set(assigned) == set(expected)
                      and row.get("SpanCount") == len(expected) and [s["Name"] for s in spans] == expected
                      and all(sum(s[k] for s in spans) == row[k] for k in scenario.SPAN_TOTALS),
                      f"Missing, reordered or inconsistent gameplay spans for {selector}")
    by_name = {span["Name"]: span for span in spans}
    verify_partition_transitions(selector, original, by_name)
    parts = {}
    for i, (key, names) in enumerate(owners.items()):
        # Count commissioning only once across both doctrine branches.
        parts[key] = dict(SetupTicks=0 if i else row["SetupTicks"],
                          LiveUs=sum(by_name[name]["LiveUs"] for name in names),
                          LiveTicks=sum(by_name[name]["LiveTicks"] for name in names))
    return parts


def non_suite_gameplay_cases(evidence=None):
    """Original walkthrough cases and the separately commissioned diagnostic matrix."""
    fork = "tool:public/scenarios/ScenarioCommand/fork"
    run = "tool:public/scenarios/ScenarioCommand/run"
    examples = (
        (fork, "fork-recorded", "replay-control", True),
        (fork, "fork-both", "eligible-candidate", True),
        (run, "clock", "short-direct", True),
        (run, "admin", "short-direct", True),
        (run, "rally", "short-direct", False),
    )
    if evidence is not None:
        workspace.require(evidence.keys() == {name for _, name, _, _ in examples}
                          and all(row.keys() == {"first", "last", "history", "final"}
                                  and all(type(row[key]) is int for key in ("first", "last"))
                                  and 0 <= row["first"] <= row["last"]
                                  and all(isinstance(row[key], str) and workspace.is_digest(row[key].lower())
                                          for key in ("history", "final"))
                                  for row in evidence.values()),
                          "Missing or substituted non-suite gameplay evidence")
    rows = [dict(root=root, predicate=name, classification=kind, original=original,
                 gameplayDue=original and kind != "replay-control",
                 admission="ordinary", execution="passed" if evidence is not None else "incomplete",
                 evidence=evidence[name] if evidence is not None else None)
            for root, name, kind, original in examples]
    diagnostics = "tool:public/diagnostics/verify/verify-diagnostics"
    for name in ("blocked-seat0", "blocked-seat1", "detour-seat0", "detour-seat1",
                 "wide", "compact", "strike", "draw", "lobby-wait", "paced-1/10"):
        rows.append(dict(root=diagnostics, predicate=name, original=True, gameplayDue=True,
                         admission="official-aggregate-held", execution="held",
                         classification="real-clock-exempt" if name == "paced-1/10" else "eligible-candidate",
                         evidence=None))
    return rows


# Current producer contracts. Neither a successful controller result nor
# a complete timer on a different world establishes independent live time.
# Revisit these bindings when a producer supplies the missing live interval.
NON_LIVE_TIMING = {
    SELECTED_CROSSING: "different-opening",  # Draw 0 refuses. The paid journeys use draw 32.
    "COMBAT_ARCHIVE.CombatIssues": "archive-replay",
    "SITING.DuelChecks.WatchParity": "worker-clock",
    HISTORY_GAMEPLAY_SELECTOR: "worker-clock",
    **{f"ACTIVE_ROSTER.{family}.{seats}": "worker-clock"
       for family in ("Combined", "Movement", "FreshWatch") for seats in (2, 8)},
}


def account_gameplay_timing(reviewed, managed_execution):
    """Measure reviewed gameplay against the current validated dispatch only."""
    ordinary = "ordinaryDue" in reviewed
    cases = reviewed["caseBindings"]
    workspace.require(len({(case["root"], case["predicate"]) for case in cases}) == len(cases),
                      "Duplicate original gameplay case in timing report")
    selectors = Counter(selector.casefold() for case in cases
                        for selector in case.get("selectors", (case["selector"],)) if selector)
    partitions = {}
    for selector in {c["selector"] for c in cases if c["selector"]}:
        owners = shared_span_owners(selector)
        if owners:
            actual = {(c["root"], c["predicate"]) for c in cases if c["selector"] == selector}
            if actual == owners.keys() and selectors[selector.casefold()] == len(owners):
                partitions[selector] = owners
    measured = {}
    totals = dict(ticksPerSecond=GAMEPLAY_TICKS_PER_SECOND, eligibleCases=0, covered=0, unresolved=0,
                  fresh=0, reused=0, setupTicks=0, liveTicks=0, liveUs=0, atOrAboveThreshold=0,
                  shortDirectCases=0, shortDirectCovered=0, shortDirectAtOrAboveThreshold=0,
                  coupledAssertions=0, coupledAssertionsCovered=0)
    routes = Counter()
    standing_direct_count = standing_direct_covered = 0
    for case in cases:
        selector = case["selector"]
        eligible = case["classification"] == "eligible-candidate"
        short_direct = case["classification"] == "short-direct"
        if not (eligible or short_direct):
            case["timing"] = dict(disposition=case["classification"])
            continue
        totals["eligibleCases" if eligible else "shortDirectCases"] += 1
        provider = case.get("executionRoot", case["root"]).split("/")[1]
        outcomes = managed_execution.get(provider, {}).get("cases", {})
        if "assertedWith" in case:
            identity = (case["root"], case["predicate"])
            ticket = case["assertedWith"]
            land = identity == LAND_PAID_TICKET and short_direct and ticket == LAND_ADMISSION
            roster = identity == ACTIVE_ROSTER_PAID and eligible and ticket == ACTIVE_ROSTER_FRESH
            family = COUPLED_CHILDREN.get(identity[0])
            children = (family[1] if family and ticket == family[0] else
                        COUPLED_PROBES.get(identity[0], {}).get(ticket, ()))
            child = identity[1] in children and provider == identity[0].split("/")[1]
            workspace.require(selector is None and (land or roster or child),
                              "Changed owner of the coupled assertion")
            totals["coupledAssertions"] += 1
            result = outcomes.get(ticket) if roster or child or ticket in partitions else None
            if child and result and result["status"] == "passed":
                workspace.require(result.get("verifiedChildren") == list(children),
                                  f"Missing verified child observations for {ticket}")
            execution = result["status"] if result else "not-selected"
            case["execution"] = execution
            totals["coupledAssertionsCovered"] += execution == "passed"
            case["timing"] = dict(disposition="coupled-assertion", selector=ticket)
            continue
        if "selectors" in case:
            members = case["selectors"]
            identity = (case["root"], case["predicate"])
            if identity in ROSTER_AI_BUNDLES:
                required = ROSTER_AI_BUNDLES[identity]
                workspace.require(eligible and selector is None and len(members) == len(required)
                                  and set(members) == set(required),
                                  "Invalid roster AI timing selectors")
                independent = all(selectors[member.casefold()] == 1 for member in required)
                if independent:
                    routes["bundles"] += 1
                timing = (roster_ai_timing(outcomes, required) if independent
                          else dict(disposition="shared-selector"))
                case["timing"] = timing
                disposition = timing["disposition"]
                statuses = {outcomes.get(member, {}).get("status") for member in required}
                totals["fresh"] += independent and statuses == {"passed"}
                totals["reused"] += independent and statuses <= {"passed", "reused"} and "reused" in statuses
                if disposition in {"at-or-above-threshold", "below-threshold"}:
                    totals["covered"] += 1
                    totals["atOrAboveThreshold"] += disposition == "at-or-above-threshold"
                    for key in ("setupTicks", "liveTicks", "liveUs"):
                        totals[key] += timing[key]
                continue
            workspace.require((case["root"], case["predicate"]) == ORDER_BATCH_IDENTITY and short_direct
                              and selector is None and len(members) == len(ORDER_BATCH_CASES)
                              and set(members) == ORDER_BATCH_CASES.keys(),
                              "Invalid order batch timing selectors")
            timing = (order_batch_timing(outcomes) if all(selectors[member.casefold()] == 1 for member in members)
                      else dict(disposition="shared-selector"))
            case["timing"] = timing
            disposition = timing["disposition"]
            totals["shortDirectCovered"] += disposition in {"at-or-above-threshold", "below-threshold"}
            totals["shortDirectAtOrAboveThreshold"] += disposition == "at-or-above-threshold"
            continue
        result = outcomes.get(selector)
        identity = case["root"], case["predicate"]
        standing_direct = identity in STANDING_DIRECT
        if standing_direct:
            standing_direct_count += 1
            workspace.require(eligible and selector == STANDING_DIRECT[identity],
                              "Misbound direct StandingChecks assertion")
        bound = selector and (selector.startswith(provider + ".") or short_direct and selector == provider)
        shared = bound and selector not in partitions and (
            selectors[selector.casefold()] != 1 or shared_span_owners(selector))
        unavailable = NON_LIVE_TIMING.get(selector) if eligible else None
        if eligible and bound and not shared and not standing_direct and not unavailable:
            routes["ownedSpans" if selector in partitions else "individual"] += 1
        if selector in WORLD_INTERVALS and result and result["status"] == "passed":
            workspace.require(result.get("verifiedChildren") == list(COUPLED_PROBES[case["root"]][selector]),
                              f"Missing verified world observations for {selector}")
        if not bound:
            disposition = "unbound"
        elif shared:
            disposition = "shared-selector"
        elif result is None:
            disposition = "no-current-evidence"
        elif result["status"] == "reused":
            totals["reused"] += eligible
            disposition = "reused"
        elif result["status"] != "passed":
            disposition = "unsuccessful"
        else:
            totals["fresh"] += eligible
            row = result.get("timing")
            if unavailable:
                disposition = unavailable
            elif standing_direct:
                workspace.require(row is None or row.get("CaseId") == selector and row.get("Passed") is True
                                  and row.get("Complete") is False and row.get("LiveTicks") == 0,
                                  f"Direct StandingChecks assertion reported live timing for {selector}")
                standing_direct_covered += 1
                disposition = "direct-assertion"
            elif FLIGHT_CASES.get(selector) in FLIGHT_DIRECT:
                workspace.require(short_direct and identity == (FLIGHT_ROOT, FLIGHT_CASES[selector]),
                                  "Misbound direct FlightContacts assertion")
                workspace.require(row is None or row.get("CaseId") == selector and row.get("Passed") is True
                                  and row.get("Complete") is False and row.get("LiveTicks") == 0,
                                  f"Direct FlightContacts assertion reported live timing for {selector}")
                totals["shortDirectCovered"] += 1
                disposition = "direct-assertion"
            elif selector in SIGHT_ROSTER_DIRECT:
                workspace.require(short_direct and SIGHT_ROSTER_BINDINGS.get(identity) == selector,
                                  "Misbound direct Sighting Gap or Roster Wire assertion")
                if row is None:
                    disposition = "missing-timing"
                else:
                    verify_observations(selector, (), row)
                    totals["shortDirectCovered"] += 1
                    disposition = "direct-assertion"
            elif selector in NORTH_REPORT_DIRECT:
                workspace.require(short_direct and identity == (NORTH_REPORT_ROOT, selector.split(".", 1)[1]),
                                  "Misbound direct North Report assertion")
                if row is None:
                    disposition = "missing-timing"
                else:
                    workspace.require(row.get("CaseId") == selector and row.get("Passed") is True and
                                      row.get("Complete") is False and row.get("LiveTicks") == 0,
                                      "Changed direct North Report result")
                    totals["shortDirectCovered"] += 1
                    disposition = "direct-assertion"
            elif row is None:
                disposition = "missing-timing"
            elif row.get("CaseId") != selector or row.get("Passed") is not True:
                disposition = "unmatched-timing"
            elif row.get("Complete") is not True:
                case["timing"] = dict(disposition="incomplete-timing", reason=row.get("Reason"))
                continue
            elif (any(type(row.get(key)) is not int for key in ("SetupTicks", "LiveTicks", "LiveUs"))
                  or row["SetupTicks"] < 0 or row["LiveTicks"] <= 0 or row["LiveUs"] <= 0):
                disposition = "invalid-timing"
            else:
                if selector in partitions:
                    if selector not in measured:
                        measured[selector] = partition_gameplay_timing(selector, partitions[selector], row)
                    row = measured[selector][case["root"], case["predicate"]]
                    if row["LiveTicks"] <= 0 or row["LiveUs"] <= 0:
                        case["timing"] = dict(disposition="no-measured-transition")
                        continue
                if short_direct and selector in ENDINGS_OWNERS:
                    totals["shortDirectCovered"] += 1
                    case["timing"] = dict(disposition="direct-assertion")
                    continue
                meets = row["LiveTicks"] * 1_000_000 >= GAMEPLAY_TICKS_PER_SECOND * row["LiveUs"]
                disposition = "at-or-above-threshold" if meets else "below-threshold"
                evidence = dict(setupTicks=row["SetupTicks"], liveTicks=row["LiveTicks"], liveUs=row["LiveUs"])
                if eligible:
                    totals["covered"] += 1
                    totals["atOrAboveThreshold"] += meets
                    for key, value in evidence.items():
                        totals[key] += value
                else:
                    totals["shortDirectCovered"] += 1
                    totals["shortDirectAtOrAboveThreshold"] += meets
                case["timing"] = dict(disposition=disposition, **evidence)
                continue
        case["timing"] = dict(disposition=disposition)
    totals.update(standingDirectAssertions=standing_direct_count, standingDirectAssertionsCovered=standing_direct_covered)
    non_suite = reviewed.get("nonSuiteCases", ())
    non_suite_due = [case for case in non_suite if case["gameplayDue"]]
    workspace.require(len({(case["root"], case["predicate"]) for case in non_suite}) == len(non_suite),
                      "Duplicate non-suite gameplay membership")
    for case in non_suite:
        if case["execution"] != "passed":
            disposition = case["execution"]
        elif case["classification"] == "eligible-candidate":
            # The example records only the scheduled command's wall time, not a measured live span.
            disposition = "missing-live-timing"
        else:
            disposition = case["classification"]
        case["timing"] = dict(disposition=disposition)
    if non_suite:
        totals["nonSuite"] = dict(due=len(non_suite_due),
                                   ordinaryDue=sum(case["admission"] == "ordinary" for case in non_suite_due),
                                   replayControls=sum(case["classification"] == "replay-control"
                                                      for case in non_suite),
                                   eligibleCases=sum(case["classification"] == "eligible-candidate"
                                                     for case in non_suite_due),
                                   shortDirectCases=sum(case["classification"] == "short-direct"
                                                         for case in non_suite_due),
                                   shortDirectCovered=sum(case["classification"] == "short-direct"
                                                          and case["execution"] == "passed"
                                                          for case in non_suite_due),
                                   supplementary=sum(not case["original"] for case in non_suite),
                                   held=sum(case["execution"] == "held" for case in non_suite_due),
                                   realClockExempt=sum(case["classification"] == "real-clock-exempt"
                                                       for case in non_suite_due),
                                   atOrAboveThreshold=0)
        if ordinary:
            non_suite_due = [case for case in non_suite_due if case["admission"] == "ordinary"]
        for case in non_suite_due:
            if case["classification"] == "eligible-candidate":
                totals["eligibleCases"] += 1
            elif case["classification"] == "short-direct":
                totals["shortDirectCases"] += 1
                totals["shortDirectCovered"] += case["execution"] == "passed"
    root_dispositions = reviewed.get("dispatchCoverage", {}).get("originalRootDispositions")
    native_clock = []
    if root_dispositions is not None:
        native_clock = [(root, name) for root, row in root_dispositions.items()
                        for name in row.get("knownGameplayCases", ())]
        expected_native = {(f"case:public/{root}", name) for root, names in ROOT_CLOCK_CASES.items() for name in names}
        services = reviewed["dispatchCoverage"]["originalServiceGames"]
        expected_native.update((root, name) for root, groups in services.items()
                               for names in groups.values() for name in names)
        other_cases = {(case["root"], case["predicate"]) for case in (*cases, *non_suite_due)}
        workspace.require(len(native_clock) == len(expected_native) and set(native_clock) == expected_native
                          and expected_native.isdisjoint(other_cases),
                          "Missing, duplicate or substituted original real-clock gameplay case")
        # These sources have real clocks or no independent eligible spans.
        totals["serviceCases"] = dict(due=len(native_clock), atOrAboveThreshold=0)
    opening_due = 0
    opening = reviewed.get("openingCoverage")
    if opening and opening["templates"]:
        membership = opening["membership"]
        opening_cases = membership["instances"]
        queries = set(membership["surveyQueries"])
        pending = set(membership["pendingTemplates"])
        workspace.require(queries.isdisjoint(opening_cases) and all(
            row["template"] in opening["templates"].keys() - queries - pending for row in opening_cases.values()),
            "Changed or substituted opening gameplay membership")
        overlap = [(identity, tuple(row["managedCase"])) for identity, row in opening_cases.items() if "managedCase" in row]
        managed = {(case["root"], case["predicate"]) for case in cases}
        workspace.require(overlap == [("case:r55/siting/615C/selected-crossing", OPENING_SITING)]
                          and OPENING_SITING in managed, "Missing canonical managed opening gameplay member")
        economy = opening["standardEconomy"]
        workspace.require((economy["root"], economy["predicate"]) == STANDARD_LIVE_ECONOMY
                          and STANDARD_LIVE_ECONOMY not in managed
                          and economy["state"] in ("official-held", "recorded"),
                          "Missing or duplicated Standard live economy member")
        opening_due = len(opening_cases) - len(overlap) + 1
        opening_classes = Counter(row["classification"] for row in opening_cases.values() if "managedCase" not in row)
        opening_classes["eligible-candidate"] += 1
        workspace.require(opening_classes.keys() <= {"eligible-candidate", "short-direct"},
                          "Unknown opening gameplay timing class")
        counts = dict(eligibleCases=opening_classes["eligible-candidate"], shortDirectCases=opening_classes["short-direct"])
        totals["opening"] = dict(knownDue=opening_due, managedAlias=len(overlap), pendingTemplates=len(pending),
                                 standardEconomy=economy["state"], atOrAboveThreshold=0, **counts)
        if not ordinary:
            for field, count in counts.items():
                totals[field] += count
        measured = opening.get("freshTimings", {})
        partition = opening["executedPartition"]
        for identity, timing in measured.items():
            workspace.require(partition is not None and identity in partition["instances"]
                              and identity in opening_cases and "managedCase" not in opening_cases[identity]
                              and opening_cases[identity]["classification"] == "eligible-candidate",
                              f"Missing or substituted opening timing owner for {identity}")
            workspace.require(timing.keys() == {"setupTicks", "liveTicks", "liveUs"}
                              and all(type(v) is int for v in timing.values())
                              and timing["setupTicks"] >= 0 and timing["liveTicks"] > 0 and timing["liveUs"] > 0,
                              f"Invalid opening timing for {identity}")
            meets = timing["liveTicks"] * 1_000_000 >= GAMEPLAY_TICKS_PER_SECOND * timing["liveUs"]
            if not ordinary:
                for key, value in timing.items():
                    totals[key] += value
                totals["covered"] += 1
                totals["fresh"] += 1
                totals["atOrAboveThreshold"] += meets
                totals["opening"]["atOrAboveThreshold"] += meets
        if measured:
            totals["opening"]["measured"] = len(measured)
    else:
        opening = None
    totals["unresolved"] = totals["eligibleCases"] - totals["covered"]
    earned = totals["atOrAboveThreshold"]
    # Live speed belongs to eligible original cases only. Short checks,
    # repeated results and wall-clock controls cannot earn majority credit.
    if ordinary:
        workspace.require(root_dispositions is not None and opening is not None and non_suite
                          and not reviewed["allDueResolved"], "Missing or mixed ordinary gameplay scope")
        all_due = reviewed["ordinaryDue"]
        totals.update(executionScope="ordinary", timingRoutes=dict(routes),
                      independentlyAttributable=sum(routes.values()))
    else:
        all_due = reviewed.get("allDue") if reviewed["allDueResolved"] else None
    if ordinary or reviewed["allDueResolved"]:
        workspace.require(not reviewed.get("dispatchCoverage", {}).get("unresolvedGameplayProvenance"),
                          "Unresolved original gameplay provenance")
        workspace.require(ordinary or opening is None
                          or opening["allDueResolved"] and not pending and opening["executedPartition"] is not None
                          and economy["state"] == "recorded",
                          "Original opening gameplay membership is unresolved")
        workspace.require(type(all_due) is int
                          and all_due == len(cases) + len(non_suite_due) + len(native_clock) + (0 if ordinary else opening_due)
                          and all_due > 0,
                          "Missing independently resolved gameplay denominator")
    totals.update(allAtOrAboveThreshold=earned, allDue=all_due,
                  strictMajorityRequired=None if all_due is None else all_due // 2 + 1,
                  strictMajorityVerified=None if all_due is None else 2 * earned > all_due)
    reviewed["timingCoverage"] = totals


def verify_pair_tickets(catalogue, jobs):
    """The four independent survey rolls and one continuous lifecycle retain one original owner."""
    root = "case:public/RECORDED_PAIR/RecordedPair.Run"
    scope = catalogue["privateHostFamilies"][root]
    seeds = scope["admissions"]
    lifecycle = "RECORDED_PAIR." + scope["lifecycle"]
    legal = {f"RECORDED_PAIR.Admission.{seed}": False for seed in seeds}
    workspace.require(root in catalogue["originalManagedAdmissions"]["ordinary"]
                      and seeds and all(type(seed) is int for seed in seeds)
                      and len(legal) == len(seeds) and lifecycle not in legal,
                      "Invalid original paired host coverage")
    legal[lifecycle] = True
    workspace.require(len(jobs) == len(legal) and {job["key"] for job in jobs} == legal.keys()
                      and all(job["suite"] == "RECORDED_PAIR" and job["resource"] == "native"
                              and job.get("privateHost") is True
                              and job.get("hostEvidence") is legal[job["key"]] for job in jobs),
                      "Missing or substituted paired host ticket")
    return lifecycle, scope["retained"]


def verify_frontier_tickets(catalogue, jobs):
    provider = "FRONTIER"
    host_owner = "NetworkChecks.Frontier"
    area_owner = "DuelChecks.FrontierArea"
    root = f"case:public/{provider}/{host_owner}"
    scope = catalogue["privateHostFamilies"][root]
    workspace.require(root in catalogue["originalManagedAdmissions"]["ordinary"]
                      and scope["lifecycle"] == host_owner and scope["retained"] == {"completed": 2},
                      "Invalid original Frontier host coverage")
    areas = {f"{area_owner}{seed}{width}" for seed in (68231, 615, 972, 25619)
             for width in ("Wide", "Compact")}
    registered = catalogue["managedProbeChildren"].get(area_owner, ())
    workspace.require(len(registered) == len(areas) and set(registered) == areas,
                      "Missing or substituted Frontier area profile")
    owners = {name: area_owner for name in areas}
    owners.update({name: name for name in (host_owner, "DuelChecks.FrontierRoutes",
                                           "DuelChecks.WatchPressure", "DuelChecks.WatchParity")})
    expected = {f"{provider}.{name}": owner for name, owner in owners.items()}
    lifecycle = f"{provider}.{host_owner}"
    workspace.require(len(jobs) == len(expected) and {job["key"] for job in jobs} == expected.keys()
                      and all(job["suite"] == provider and job["resource"] == "native"
                              and job.get("owner") == expected[job["key"]]
                              and job.get("privateHost") is True
                              and job.get("hostEvidence") is (job["key"] == lifecycle) for job in jobs),
                      "Missing or substituted Frontier host ticket")
    return lifecycle, scope["retained"]


def verify_frontier_histories(log, required, expected):
    lines = log.read_text().splitlines()
    # The normal family verifier already matched these declarations to actual
    # replay-verified native files. Count each completed host separately.
    declarations = [scenario.HOST_DECLARATION.fullmatch(line) for line in lines
                    if line.startswith(scenario.HOST_EVIDENCE)]
    workspace.require(all(declarations), "Malformed Frontier native histories")
    files = [Path(row[1]) for row in declarations]
    phases = Counter(file.parent.name for file in files if file.suffix in (".rcm", ".rcmc"))
    workspace.require(len(files) == len(set(files)) == sum(required.values()) and phases == required,
                      "Missing, duplicate or unexpected Frontier native histories")
    require_case_result(log, FRONTIER_PAIR, expected)


def verify_coast_expedition_tickets(provider, jobs):
    expected = {f"{provider}.{suffix}" for suffix in COAST_EXPEDITION_BINDINGS.values()}
    expedition = (jobs if provider == "COAST_EXPEDITION" else
                  [job for job in jobs if job.get("owner") == COAST_EXPEDITION_OWNER or job["key"] in expected])
    workspace.require(len(expedition) == len(expected) and {job["key"] for job in expedition} == expected
                      and all(job["suite"] == provider and job.get("owner") == COAST_EXPEDITION_OWNER
                              for job in expedition),
                      f"Missing, duplicate or substituted Coast Expedition ticket for {provider}")


def reviewed_probe_owners(review, owner_by_root):
    """A generated leaf reports the aggregate that owns its assertion, not the group that lists it."""
    owners = {}
    for root, _, selector in review["childSelectors"]:
        current = "case:public/" + selector.replace(".", "/", 1)
        if selector in CONTROL_ROOTS and CONTROL_ROOTS[selector] == root and current in owner_by_root:
            root = current
        owners[selector] = owner_by_root[root]
    owners.update((f"{root.split('/')[1]}.{suffix}", parent)
                  for root, _, suffix, parent in review.get("compilerPartitions", []))
    return owners


def bind_case_execution(cases, verified_whole, managed_execution):
    """Assign the provider verdict before considering timing eligibility."""
    for case in cases:
        selector = case["selector"]
        members = case.get("selectors", ())
        case["execution"] = "not-selected" if selector or members else "unbound"
        if selector in verified_whole:
            case["execution"] = "passed"
        elif (selector or members) and managed_execution is not None:
            provider = case.get("executionRoot", case["root"]).split("/")[1]
            if provider in managed_execution:
                outcomes = managed_execution[provider]["cases"]
                if members:
                    states = {outcomes.get(member, {}).get("status") for member in members}
                    case["execution"] = ("passed" if states == {"passed"} else
                                         "reused" if states <= {"passed", "reused"} and "reused" in states else "incomplete")
                else:
                    case["execution"] = outcomes[selector]["status"]


def verify_non_suite(folder, results, routes, blocked, catalogue, *, managed_execution=None, reviewed=None):
    """Only join routes to providers that completed in this invocation."""
    if managed_execution is not None:
        managed_execution.clear()
    if reviewed is not None and "nonSuiteCases" in reviewed:
        reviewed["nonSuiteCases"] = non_suite_gameplay_cases()
    # A passing process and a matching log do not establish that the
    # command outputs attached to this invocation are still complete.
    if "scenario-examples" in results:
        log = Path(results["scenario-examples"]["evidence"])
        workspace.require(log.parent == folder, "Foreign scenario examples invocation")
        example_evidence = checks.verify_examples(log.with_suffix("") / "examples", complete=True)
        if reviewed is not None and "nonSuiteCases" in reviewed:
            reviewed["nonSuiteCases"] = non_suite_gameplay_cases(example_evidence)
    for provider, owners in scenario.direct_owners(catalogue).items():
        if provider not in results or provider.startswith("CONTENTION_"):
            continue
        row = results[provider]
        log = Path(row["evidence"])
        workspace.require(log.is_relative_to(folder), f"Foreign direct invocation for {provider}")
        claims = {}
        native_count = {"TRAIL_HOST": 2, "SITING_HOST": 3}.get(provider)
        hosts = [] if native_count is not None else None
        evidence, errors, _ = scenario.case_log(log, claims=claims, hosts=hosts)
        if provider == "CHECK_PARTITION":
            claim = claims.get(provider)
            workspace.require(isinstance(claim, dict) and "openingCoverage" in claim,
                              "Missing compiled opening membership")
            if reviewed is not None:
                reviewed["openingCoverage"] = claim["openingCoverage"]
            claims[provider] = claim["owners"]
        elif provider == "HISTORY_HOST":
            claim = claims.get(provider)
            coverage = (reviewed or {}).get("dispatchCoverage", {})
            history = coverage.get("originalRootDispositions", {}).get(HISTORY_HOST_ROOT, {})
            source = history.get("currentInputFiles", {}).get("original.rcm")
            workspace.require(isinstance(claim, dict) and workspace.is_digest(source)
                              and claim.get("sourceArchive") == source.upper()
                              and claim.get("children") == ["fresh-crossfire-source"],
                              "Missing or substituted native crossfire source")
            claims[provider] = claim["owners"]
        workspace.require(claims == {provider: tuple(owners)} and row.get("status") == 0
                          and evidence["log"] == row.get("log")
                          and not any(line.startswith(scenario.FATAL_MARKERS) for line in errors),
                          f"Missing or changed direct result for {provider}")
        if hosts is not None:
            scenario.verify_host_evidence(log.parent, hosts)
            workspace.require(catalogue["inventory"][provider]["provider"] == "native"
                              and len(hosts) == native_count and all(
                                  Path(scenario.HOST_DECLARATION.fullmatch(line)[1]).parent.name == "completed"
                                  for line in hosts),
                              f"Missing or unexpected completed histories for {provider}")
        if managed_execution is not None:
            managed_execution[provider] = dict(workerWidthLimit=1, cases={
                f"{provider}.{name}": dict(status="passed", resourceClass=catalogue["inventory"][provider]["provider"],
                                           timing=None) for name in owners})
            for name in owners:
                selector = f"{provider}.{name}"
                if selector == HISTORY_HOST_SELECTOR:
                    managed_execution[provider]["cases"][selector]["verifiedChildren"] = claim["children"]
                if selector == DIRECT_CONTROLS.get(provider):
                    case = managed_execution[provider]["cases"][selector]
                    case["verifiedChildren"] = list(CONTROL_COUPLED[selector])
                    if CONTROL_SPANS[selector]:
                        metric, = evidence["caseMetrics"]
                        workspace.require(metric["CaseId"] == provider, "Substituted direct control timing")
                        # Direct suite evidence uses the suite ID on disk. The
                        # verified owner identifies its sole accounting selector.
                        case["timing"] = dict(metric, CaseId=selector)
                family = COUPLED_CHILDREN.get(f"case:public/{provider}/{name}")
                if family is not None:
                    ticket, children = family
                    managed_execution[provider]["cases"][ticket]["verifiedChildren"] = list(children)
    family_contracts = scenario.family_result_contracts()
    family_providers = results.keys() & family_contracts.keys()
    direct_families = {provider for provider in family_providers if not family_contracts[provider][2]}
    ticket_providers = {row["provider"] for row in routes.values()
                        if row.get("sharedRun") == "local-tickets" and row["provider"] in results}
    ticket_providers.update(family_providers - direct_families)
    ticket_providers.update(scenario.RECORDED_CASE_SUITES.intersection(results))
    if "ACTION_QUERY" in results:
        ticket_providers.add("ACTION_QUERY")
    if "SHARED_ROUTE" in results:
        ticket_providers.add("SHARED_ROUTE")
    if "RECORDED_PAIR" in results:
        ticket_providers.add("RECORDED_PAIR")
    role_coast = {root.split("/")[1]: tickets for root, tickets in ROLE_COAST_TICKETS.items()}
    ticket_providers.update(role_coast.keys() & results.keys())
    review = catalogue["reviewedGameplayDue"]
    owner_by_root = {root: owner for root, _, owner, *_ in catalogue["managedRoutes"]}
    reviewed_owners = reviewed_probe_owners(review, owner_by_root)
    # Read retained inputs only for the exact same-mode counterpart candidates.
    comparison_keys = set()
    if reviewed is not None and "dispatchCoverage" in reviewed:
        coverage = reviewed["dispatchCoverage"]
        for root, row in coverage.get("originalRootDispositions", {}).items():
            if row.get("identity") == "distinct-mode" or "canonical" not in row:
                continue
            comparison_keys.update(root_selectors(coverage, root))
            comparison_keys.update(root_selectors(coverage, row["canonical"]))
    if ticket_providers or direct_families:
        path = folder / "suites" / "receipt.json"
        batch = record(path)
        summary = record(folder / "summary.json")
        workspace.require(summary["suiteReceipt"] == workspace.sha(path) and batch["complete"] is True and
                          batch["purpose"] == "local" and ticket_providers <= batch["families"].keys()
                          and direct_families.isdisjoint(batch["families"]), "Missing or substituted local suite dispatch")
        for provider in direct_families:
            family_bindings(catalogue, provider, family_contracts[provider])
            run = path.parent / provider
            row = results[provider]
            runner = catalogue["inventory"][provider]["provider"]
            matches = [result for result in batch["results"] if result["key"] == provider]
            workspace.require(len(matches) == 1, f"Missing or duplicate {provider} result")
            outcome = matches[0]
            workspace.require(outcome["args"] == ["suite", provider] and outcome["status"] == row["status"] == 0
                              and outcome["native"] is (runner == "native") and outcome["log"] == row["log"]
                              and Path(row["evidence"]) == run / "output.log",
                              f"Missing or substituted {provider} invocation")
            scenario.verify_settled_case(run, None, outcome)
            if managed_execution is not None:
                managed_execution[provider] = dict(workerWidthLimit=1, cases={
                    metric["CaseId"]: dict(status="passed", resourceClass=runner, timing=metric)
                    for metric in outcome["caseMetrics"]})
                if provider == "DRILL":
                    # verify_settled_case has reopened and checked each child's histories.
                    # Only stepped histories have separately verified intervals.
                    ticket, children = COUPLED_CHILDREN[DRILL_MANAGED_ROOT]
                    managed_execution[provider]["cases"][ticket]["verifiedChildren"] = list(children)
        for provider in ticket_providers:
            jobs = batch["families"][provider]
            if provider in family_contracts:
                bindings = family_bindings(catalogue, provider, family_contracts[provider])
                expected = {selector: owner_by_root[root] for root, selector in bindings.items()}
                workspace.require(len(jobs) == len(expected) and {job["key"] for job in jobs} == expected.keys()
                                  and all(job["suite"] == provider
                                          and job.get("owner") in (None, expected[job["key"]]) for job in jobs),
                                  f"Missing, duplicate or substituted {provider} ticket")
            if provider in scenario.RECORDED_CASE_SUITES:
                scenario.verify_recorded_cases(jobs, catalogue, provider)
            elif provider == "ACTION_QUERY":
                verify_migrated_cases(jobs, catalogue, provider)
            elif provider == "SHARED_ROUTE":
                expected = {selector for _, _, selector in review["childSelectors"] if selector.startswith(provider + ".")}
                workspace.require(expected <= {job["key"] for job in jobs} and
                                  all(job["suite"] == provider for job in jobs),
                                  "Compiled Shared Route cases omit or substitute a reviewed case")
            if provider in role_coast:
                expected = {f"{provider}.{suffix}" for suffix in role_coast[provider]}
                workspace.require(len(jobs) == len(expected) and {job["key"] for job in jobs} == expected,
                                  f"Missing, duplicate or substituted {provider} ticket")
            if provider in {"COAST_EXPEDITION", "RIDGE_OPENINGS"}:
                verify_coast_expedition_tickets(provider, jobs)
            outcome, = (row for row in batch["results"] if row["key"] == provider)
            workspace.require(jobs and outcome["args"] == ["suite", provider] and outcome["status"] == 0
                              and set(outcome["assertions"]) == {job["key"] for job in jobs}
                              and outcome["log"] == results[provider]["log"]
                              and all(job["command"] == ["--suite-jobs", provider] for job in jobs),
                              f"Invalid local list or ticket execution for {provider}")
            if provider in family_contracts:
                workspace.require(outcome["native"] is (catalogue["inventory"][provider]["provider"] == "native")
                                  and Path(results[provider]["evidence"]) == path.parent / provider / "output.log"
                                  and all(job.get("timing") is True and job.get("hostEvidence") is False
                                          and not job.get("privateHost") for job in jobs),
                                  f"Missing or substituted {provider} invocation")
            verified = scenario.verify_families(path.parent / provider, jobs, outcome)
            for root, probes in COUPLED_PROBES.items():
                if root.split("/")[1] == provider:
                    for ticket, predicates in probes.items():
                        workspace.require(verified and verified.get(ticket) == list(predicates),
                                          f"Missing verified child observations for {ticket}")
            if provider == "RECORDED_PAIR":
                # verify_families has already checked every host declaration,
                # exact directory content, digest and interrupted companion.
                life, required = verify_pair_tickets(catalogue, jobs)
                records = path.parent / provider / "parts" / life / "records"
                actual = Counter(file.parent.name for file in records.glob("hosts-*/host-*/*/*.rcm*"))
                workspace.require(outcome["native"] is True and dict(actual) == required,
                                  "Incomplete private match, rematch, disconnect or interrupted history")
            if provider == "FRONTIER":
                life, required = verify_frontier_tickets(catalogue, jobs)
                ticket = next(t for job, t in zip(jobs, outcome["tickets"], strict=True) if job["key"] == life)
                verify_frontier_histories(path.parent / provider / "parts" / life / "output.log", required, ticket["log"])
            if provider == ROSTER_AI_PROVIDER:
                members = {selector for root, predicate, selector in review["childSelectors"]
                           if (root, predicate) in ROSTER_AI_BUNDLES}
                verify_roster_ai_captures(path.parent / provider, outcome, members)
            role_surveys = set()
            for job, ticket in zip(jobs, outcome["tickets"], strict=True):
                selector = job["key"]
                log = path.parent / provider / "parts" / selector / "output.log"
                if selector in ROSTER_CASES:
                    verify_reviewed_roster_outcomes(log, selector, ticket["log"])
                if provider in role_coast:
                    if survey := require_case_result(log, selector, ticket["log"]):
                        role_surveys.add(survey)
                if selector in reviewed_owners and provider in scenario.RECORDED_CASE_SUITES:
                    owner = reviewed_owners[selector]
                    suffix = selector.removeprefix(provider + ".")
                    reported = job.get("owner")
                    workspace.require(reported == owner or reported is None and
                                      (suffix == owner or suffix.startswith(owner + ".")),
                                      f"Changed reviewed probe owner for {selector}")
                    verify_reviewed_probe_outcomes(log, selector, ticket["log"])
            if provider == "ROLE_SURVEY":
                workspace.require(len(role_surveys) == 1, "Role Survey deployment draws changed the reopened survey")
            if managed_execution is not None:
                reused = {job["key"] for job, ticket in zip(jobs, outcome["tickets"], strict=True)
                          if "reused" in ticket}
                metrics = {row["CaseId"]: row for row in outcome.get("caseMetrics", ())}
                managed_execution[provider] = dict(workerWidthLimit=batch["jobs"], cases={
                    job["key"]: dict(status="reused" if job["key"] in reused else "passed",
                                     resourceClass=job["resource"], timing=metrics.get(job["key"]))
                    for job in jobs})
                for ticket, predicates in (verified or {}).items():
                    managed_execution[provider]["cases"][ticket]["verifiedChildren"] = predicates
                for job, ticket in zip(jobs, outcome["tickets"], strict=True):
                    selector = job["key"]
                    if selector in comparison_keys and selector not in reused:
                        part = path.parent / provider / "parts" / selector
                        managed_execution[provider]["cases"][selector]["counterpartEvidence"] = counterpart_evidence(
                            job, ticket, outcome, part, batch)
    verified_whole = set()
    for root in review["wholeShortDirect"]:
        provider = root.split("/")[1]
        if provider in results:
            row = results[provider]
            log = Path(row["evidence"])
            workspace.require(log.is_relative_to(folder) and row["status"] == 0 and row.get("log"),
                              f"Foreign or failed Contention invocation for {provider}")
            verify_contention_readback(log, provider, review["contentionReadback"], row["log"])
            verified_whole.add(provider)
    if reviewed is not None:
        reports = (reviewed, reviewed["supplemental"]) if "supplemental" in reviewed else (reviewed,)
        for report in reports:
            bind_case_execution(report["caseBindings"], verified_whole, managed_execution)
        if "dispatchCoverage" in reviewed:
            settle_original_roots(reviewed["dispatchCoverage"], catalogue)
        account_gameplay_timing(reviewed, managed_execution or {})
    return {route: ("held" if "held" in row else
                    "blocked" if route in blocked else
                    "passed" if row["provider"] in results else "not-selected")
            for route, row in routes.items()}


def verify_editor(output, project, role, selection, denominator, previous, started):
    """Bind a completed scheduler process to this invocation's exact NUnit leaves."""
    rows = [json.loads(line, object_pairs_hook=workspace.unique)
            for line in output.splitlines() if line.startswith(b"{")]
    workspace.require(len(rows) == 2 and set(rows[0]) == {"selection", "directory"}
                      and rows[0]["selection"] == role,
                      f"Missing or duplicate Editor results for {role}")
    result = rows[1]
    version_source = workspace.input_path(project, "ProjectSettings/ProjectVersion.txt").read_text()
    version = re.fullmatch(r"m_EditorVersion: ([0-9.]+f[0-9]+)\s+"
                           r"m_EditorVersionWithRevision: \1 \(([a-f0-9]{12})\)\s*", version_source)
    folder = Path(rows[0]["directory"])
    workspace.require(version and result["editor"] == version[1] and result["revision"] == version[2]
                      and result["project"] == str(project) and result["selection"] == role
                      and type(result["pid"]) is int and result["pid"] > 0
                      and type(result["assemblyCases"]) is int and result["assemblyCases"] == denominator
                      and result["caseIds"] == [key for key, _ in selection.values()]
                      and folder.parent == project / "Logs" and folder.name.startswith("pipeline-test-")
                      and folder not in previous and folder.resolve() == folder
                      and result["testResults"] == str(folder / "tests.xml"),
                      f"Stale, incomplete or foreign Editor result for {role}")
    private_directory(folder)
    verified = editor_pipeline.verify_test_results(
        folder, project, role, result["pid"], f"{version[1]} ({version[2]})", started,
        inventory=selection, denominator=denominator)
    workspace.require(result["tests"] == verified, f"Changed Editor result for {role}")
    return result


def run_editor_roles(root, roles, env, destination):
    project = root / "Crossing"
    results, seen = {}, set()
    for role in roles:
        selection, denominator = editor_pipeline.editor_selection(project, role)
        previous = set((project / "Logs").glob("pipeline-test-*"))
        started = time.time_ns()
        with (destination / (role + ".log")).open("xb+") as output:
            subprocess.run([project / "Tools/editor.sh", "pipeline", "test-role", role],
                           cwd=root, env=env, stdout=output, check=True)
            output.seek(0)
            result = verify_editor(output.read(), project, role, selection, denominator, previous, started)
        workspace.require(not seen.intersection(result["caseIds"]), "Duplicate Editor case across runner roles")
        seen.update(result["caseIds"])
        results[role] = result
    return results


def check_recording_inputs(catalogue, files):
    # Reuse the verified checkout seal. A stale example manifest once survived
    # regeneration because the simulator only checked the recipe beside it.
    roles = {role for role, owner, kind, *_ in catalogue["fixtures"]
             if owner == "Crossing/Tools/scenario_examples.sh" and kind == "rcm"}
    examples = catalogue["checkoutRecordingInputs"]
    workspace.require(roles and examples.keys() == roles, "Incomplete checkout recording roles")
    bundles = catalogue["scenarioInputs"]["SYNTHETIC_INPUT"]
    used = set()
    for role, example in examples.items():
        required = example["requiredFiles"]
        name = example["fixture"]
        workspace.require(name in bundles and name not in used and
                          required.keys() == {f"Crossing/Tests/Fixtures/Scenarios/{name}/{leaf}"
                                              for leaf in bundles[name]} and
                          all(workspace.is_digest(digest) and files.get(path) == digest
                              for path, digest in required.items()),
                          f"Incomplete or stale checkout recording inputs for {role}")
        used.add(name)


def check_sealed(root, revision):
    with workspace.lease(root, None, read_only=True) as seal:
        workspace_lifecycle.check_seal(root, seal)
        workspace.require(seal["revision"] == revision and not seal["changes"],
                          "Expected an unmodified seal for the exact candidate")
        workspace.verify(root, seal)
        return seal, workspace.sha(root / workspace.SEAL)


def editor_plan(catalogue, project):
    roles, exact_ids = {}, set()
    cases, _ = editor_pipeline.editor_cases(workspace.input_path(project, "Tools/checkout_inventory.json"))
    for role in editor_pipeline.EDITOR_ROLES:
        scoped = {name: (key, args) for name, (key, args, runner, portable) in cases.items()
                  if runner == role and portable}
        if scoped:
            plan, count = editor_pipeline.editor_selection(project, role)
            workspace.require(plan == scoped, f"Changed frozen Editor plan for {role}")
            ids = [key for key, _ in plan.values()]
            exact_ids.update(ids)
            roles[role] = dict(cases=ids, leaves=sum(max(1, len(args)) for _, args in plan.values()),
                               assemblyCases=count)
    portable = set(catalogue["scope"]["portable"])
    ordinary = [row[0] for row in catalogue["editorTests"] if row[5] in portable]
    workspace.require(len(ordinary) == len(exact_ids) and set(ordinary) == exact_ids,
                      "Incomplete or duplicate ordinary Editor role inventory")
    routes = editor_pipeline.editor_static_routes(catalogue)
    workspace.require(all(set(cases) <= exact_ids for cases in routes.values()),
                      "A static Editor check has no ordinary execution route")
    return roles


def portable_gameplay_outcomes(gameplay, portable_scope, *, required=None):
    """Account for original cases and their known assertions independently of provider exits."""
    coverage = gameplay["dispatchCoverage"]
    direct_readers = set(coverage.get("directReaders", ()))
    outcomes, reviewed_roots, represented = {}, set(), {}
    for review in (gameplay, gameplay["supplemental"]):
        for case in review["caseBindings"]:
            root, predicate = case["root"], case["predicate"]
            identity = (root, predicate)
            workspace.require(identity not in outcomes, f"Duplicate portable gameplay assertion {identity}")
            workspace.require(coverage["routes"][root]["admission"] in portable_scope,
                              f"Nonportable gameplay assertion {identity}")
            reviewed_roots.add(root)
            selector = case["selector"] or case.get("assertedWith")
            selectors = case.get("selectors", (selector,) if selector else ())
            if selectors:
                execution_root = case.get("executionRoot", root)
                represented.setdefault(execution_root, set()).update(selectors)
            outcomes[identity] = case["execution"] if selectors else "unsupported"

    for root, route in coverage["routes"].items():
        if not route["original"] or route["admission"] not in portable_scope:
            continue
        selectors = route["cataloguedSelectors"]
        cases = coverage["execution"].get(route["provider"], {}).get("cases", {})
        for selector in selectors:
            if selector not in represented.get(root, ()):
                identity = (root, selector)
                workspace.require(identity not in outcomes, f"Duplicate portable gameplay case {identity}")
                outcomes[identity] = cases.get(selector, {}).get("status", "incomplete")
        if not selectors and root not in reviewed_roots:
            # A declared whole owner needs its own case result, even if the provider runs it in an aggregate.
            direct = route.get("cataloguedAggregateOwner")
            outcomes[root, ""] = (cases.get(direct, {}).get("status", "incomplete")
                                  if direct and direct in direct_readers else "unsupported")

    for case in gameplay.get("nonSuiteCases", ()):
        if case["admission"] in portable_scope:
            identity = (case["root"], case["predicate"])
            workspace.require(identity not in outcomes, f"Duplicate non-suite outcome {identity}")
            outcomes[identity] = case["execution"]

    for root, row in coverage.get("originalRootDispositions", {}).items():
        outcomes[root, "original-execution"] = row["execution"]

    for identity, opening in gameplay["openingCoverage"]["templates"].items():
        if opening["state"] != "official-held":
            workspace.require(opening["assertions"], f"Missing portable opening assertions for {identity}")
            if identity == "case:r55/siting/615C/selected-crossing":
                member = gameplay["openingCoverage"]["membership"]["instances"][identity]
                workspace.require(member["managedCase"] == list(OPENING_SITING) and OPENING_SITING in outcomes,
                                  "Missing selected crossing binding")
                state = outcomes[OPENING_SITING]
                ticket = coverage["execution"].get("SITING", {}).get("cases", {}).get(SELECTED_CROSSING, {})
                if state == "passed":
                    workspace.require(ticket.get("status") == "passed" and
                                      ticket.get("verifiedChildren") == list(CROSSING_RESULTS),
                                      "Missing compact first-fit refusal or retained crossing journey")
            else:
                state = "passed" if opening["state"] == "partition-executed" else "unsupported"
            for assertion in opening["assertions"]:
                key = (identity, assertion)
                workspace.require(key not in outcomes, f"Duplicate portable opening assertion {key}")
                outcomes[key] = state
    workspace.require(outcomes, "Missing portable gameplay case and assertion inventory")
    if required is not None:
        unresolved = set(required).symmetric_difference(outcomes)
        unresolved.update(identity for identity, state in outcomes.items() if state != "passed")
        if unresolved:
            root, predicate = min(unresolved)
            raise ValueError(f"Incomplete portable gameplay case or assertion outcomes: {root} {predicate}".rstrip())
    return outcomes


def main():
    parser = argparse.ArgumentParser(description=__doc__, allow_abbrev=False)
    parser.add_argument("mode", choices=("discover", "quick", "affected", "editor", "portable"))
    parser.add_argument("--revision", required=True)
    parser.add_argument("--run-dir", type=Path, required=True)
    parser.add_argument("--changed", action="append", default=[])
    parser.add_argument("--allow-native", action="store_true")
    parser.add_argument("--editor-role", choices=editor_pipeline.EDITOR_ROLES, action="append", default=[])
    opts = parser.parse_args()
    workspace.require(bool(opts.changed) == (opts.mode == "affected"),
                      "Only affected requires one or more --changed paths")
    if opts.changed:
        affected.changed_paths(opts.changed)
    workspace.require(len(opts.editor_role) == len(set(opts.editor_role))
                      and (not opts.editor_role or opts.mode in {"discover", "editor", "portable"})
                      and (opts.mode != "editor" or len(opts.editor_role) == 1),
                      "Editor needs one exact role. Duplicate or inapplicable roles are invalid.")
    workspace.require("unity-editmode-host" not in opts.editor_role or opts.allow_native,
                      "The Editor host role requires --allow-native")
    workspace.require(re.fullmatch("[0-9a-f]{40}", opts.revision), "Supply the exact candidate commit")
    private_directory(opts.run_dir.parent)
    workspace.require(not opts.run_dir.is_relative_to(ROOT), "Keep checkout evidence outside the tested tree")
    os.umask(0o077)
    opts.run_dir.mkdir(mode=0o700)
    root, env = checkout(opts)

    seal, seal_id = check_sealed(root, opts.revision)
    catalogue = record(root / CATALOGUE)
    from generate_preparation_partitions import verify_partition_source
    verify_partition_source(root, catalogue)
    check_recording_inputs(catalogue, seal["files"])
    discovered = plan(root, ["full"], env)
    portable, held, blocked, gameplay = inventory(catalogue, discovered["inventory"])
    coverage = gameplay["dispatchCoverage"]
    attach_saved_situations(coverage, workspace.situation_catalogue(
        workspace.input_path(root, workspace.SITUATION_CATALOGUE).read_bytes()), catalogue["scenarioInputs"], seal["files"])
    native = {key for key in portable if discovered["inventory"][key]["provider"] == "native"}
    if not opts.allow_native:
        blocked.update({key: "native-checks runner not selected" for key in native})
    routes, route_blocks = non_suite_inventory(catalogue, discovered["inventory"], portable, seal["files"],
                                              allow_native=opts.allow_native)
    blocked.update(route_blocks)
    editor_roles = editor_plan(catalogue, root / "Crossing")
    workspace.require(set(opts.editor_role) <= editor_roles.keys(), "Selected Editor role has no ordinary cases")
    for role in editor_roles.keys() - set(opts.editor_role):
        blocked.update({case: role + " runner not selected" for case in editor_roles[role]["cases"]})
    for original, cases in editor_pipeline.editor_static_routes(catalogue).items():
        missing = [case for case in cases if case in blocked]
        if missing:
            blocked[original] = "Unselected Editor prerequisites: " + ", ".join(missing)
    if opts.mode == "portable":
        portable_scope = set(catalogue["scope"]["portable"])
        gameplay_admission = portable_gameplay_outcomes(gameplay, portable_scope)
        required_gameplay = frozenset(gameplay_admission)
        for (root, predicate), state in gameplay_admission.items():
            if state == "unsupported":
                identity = f"{root} ({predicate})" if predicate else root
                blocked[identity] = "Required ordinary gameplay has no verified case or assertion binding"
    report = dict(revision=opts.revision, portableSelectors=portable, heldSelectors=held,
                  blocked=blocked, nonSuiteRoutes=routes, editorRoles=editor_roles, catalogue=catalogue,
                  reviewedGameplay=gameplay)
    report_path = opts.run_dir / "inventory.json"
    scenario.atomic(report_path, report)

    if opts.mode == "discover":
        workspace.require(check_sealed(root, opts.revision)[1] == seal_id, "Checkout seal changed during discovery")
        return 0
    if opts.mode == "portable" and blocked:
        print(f"Blocked: {len(blocked)} portable bindings or cases remain unresolved. See inventory.json.", file=sys.stderr)
        return 2
    run_checks = opts.mode != "editor"
    native_arg = ["--allow-native", "1"] if opts.allow_native else []
    make_host = "unity-editmode-host" in opts.editor_role
    if run_checks:
        if opts.mode == "affected":
            args = ["targeted", *native_arg]
            for path in opts.changed:
                args += ["--changed", path]
        elif opts.mode == "quick":
            args = ["quick", *native_arg]
        else:
            args = ["targeted", *native_arg, *portable]
        # Make the runner reconcile against this invocation's complete discovery
        # even for tools-only focused dispatches.
        discovery = opts.run_dir / "plan.json"
        discovered.update(workspace=seal_id, invocation=str(opts.run_dir / "checks"))
        scenario.atomic(discovery, discovered)
        args += ["--expect", discovery]
        expected = plan(root, args, env)
        scenario.require_scope("local", expected["selected"])
        make_host |= any(expected["inventory"][key]["provider"] == "native" for key in expected["selected"])
    if make_host:
        subprocess.run([root / "Crossing/Tools/host.sh"], cwd=root, env=env, check=True)
    if run_checks:
        folder = opts.run_dir / "checks"
        command(root, *args, "--out", folder, env=env)
        results = verify_dispatch(folder, expected, root, seal)
        report["nonSuiteOutcomes"] = verify_non_suite(folder, results, routes, blocked, catalogue,
                                                    managed_execution=coverage["execution"], reviewed=gameplay)
    if opts.editor_role:
        report["editorOutcomes"] = run_editor_roles(root, opts.editor_role, env, opts.run_dir)
    report["editorStaticOutcomes"] = editor_pipeline.editor_static_outcomes(
        catalogue, report.get("editorOutcomes", {}))
    workspace.require(check_sealed(root, opts.revision)[1] == seal_id, "Checkout seal changed during execution")

    if opts.mode == "portable":
        editor_outcomes = report["editorOutcomes"]
        portable_gameplay_outcomes(gameplay, portable_scope, required=required_gameplay)
        workspace.require(editor_outcomes.keys() == editor_roles.keys()
                          and all(state == "passed" for state in report["editorStaticOutcomes"].values())
                          and all(editor_outcomes[role]["caseIds"] == editor_roles[role]["cases"]
                                  and editor_outcomes[role]["tests"] == dict(
                                      total=editor_roles[role]["leaves"], passed=editor_roles[role]["leaves"])
                                  for role in editor_roles)
                          and list(results) == portable
                          and all(value in {"passed", "held"} for value in report["nonSuiteOutcomes"].values())
                          and all(row["status"] == "passed" for provider in coverage["execution"].values()
                                  for row in provider["cases"].values()),
                          "Portable aggregate is incomplete")
    scenario.atomic(report_path, report)
    if opts.mode == "affected":
        summary = record(folder / "summary.json")
        if summary.get("heldNative") or summary.get("unclassified"):
            print("Blocked: affected coverage needs a native runner or owner route. See summary.json.",
                  file=sys.stderr)
            return 2
    return 0


if __name__ == "__main__":
    try:
        sys.exit(main())
    except subprocess.CalledProcessError as error:
        sys.exit(error.returncode if error.returncode > 0 else 128 - error.returncode)
    except (OSError, ValueError, TypeError, KeyError) as error:
        print(f"Blocked checkout checks: {error}", file=sys.stderr)
        sys.exit(2)
