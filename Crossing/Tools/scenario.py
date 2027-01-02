"""Prepare one Checks build and run bounded, independent scenario commands."""
import argparse
from collections import Counter
from contextlib import ExitStack, contextmanager
from contextvars import ContextVar
from copy import deepcopy
import fcntl
from functools import lru_cache
import hashlib
from itertools import groupby
import json
import math
import os
from pathlib import Path
import re
import shlex
import shutil
import signal
import stat
import subprocess
import sys
import tempfile
import time
from typing import NamedTuple

PROJECT = Path(__file__).resolve().parents[1]
TESTS = PROJECT / "Tests"
CHECKS = TESTS / "Checks.csproj"
SUITE_PROGRAM = TESTS / "Checks.cs"
BATCH_SCHEMA = 2
OPENING_SUITES = frozenset(("SCALE", "SCALE_OPENING"))
OPENING_PACKET_LIMIT = 8
HOST = PROJECT / "Builds/Host/CrossingServer"
FIELD_RULES = Path("Assets/StreamingAssets/field-rules.json")
SCENARIO_SOURCE_INDEX = "Tools/checkout_inventory.json"
SCENARIO_SOURCES = Path("Tests/Fixtures/Scenarios")
ORIGINAL_OPENING_CONTROL = "SCENARIOS.ScenarioHarnessChecks.PreparationFramework"
STAGE_DEFAULTS = ["--stage-defaults"]
STAGE_REUSE = [*STAGE_DEFAULTS, "--reuse-openings"]
sys.path.insert(0, str(PROJECT / "Diagnostics"))
sys.path.insert(0, str(PROJECT.parent / "benchmark"))
import discovery
import isolation
import submissions
import runner
import projections
import managed
import toolchain
from batch import atomic, digest


REFUSAL_MARKER = "SCENARIO_REFUSAL"


class ScenarioRefusal(ValueError):
    """An expected command refusal with a stable reason for diagnostic readers."""

    def __init__(self, code, message):
        super().__init__(message)
        self.code = code

    def report(self):
        print(REFUSAL_MARKER + " " + json.dumps(dict(schema=1, code=self.code)), file=sys.stderr)


def suite_policy(name):
    """Read the two literal members of Checks before reserving a compiler."""
    # Only accept a plain class header and the two declarations, in order.
    # Searching the whole file for a literal can select an inactive branch,
    # block comment or string when a live declaration changes format.
    text = re.sub(r"(?m)^[ \t]*//[^\n\x85\u2028\u2029]*$", "", SUITE_PROGRAM.read_text())
    header = re.match(r"\s*#nullable\s+enable\s+(?:using\s+[\w.]+\s*;\s*)*"
                      r"internal\s+static\s+partial\s+class\s+Checks\s*\{", text)
    if not header:
        raise ValueError("Expected the plain Checks class header before suite policy")
    offset = header.end()
    policies = {}
    for field in ("OfficialSuites", "ShardedSuites"):
        declaration = rf"\binternal\s+const\s+string\s+{field}\b"
        row = re.match(r"\s*" + declaration + r'\s*=\s*"([A-Z][A-Z0-9_]*(?: [A-Z][A-Z0-9_]*)*)"\s*;', text[offset:])
        if not row or len(re.findall(declaration, text)) != 1:
            raise ValueError(f"Expected one literal for Checks.{field} at the start of Checks.cs")
        offset += row.end()
        keys = row[1].split(" ")
        if len(set(keys)) != len(keys):
            raise ValueError(f"Duplicate key in Checks.{field}")
        policies[field] = set(keys)
    if name not in policies or not policies["ShardedSuites"] <= policies["OfficialSuites"]:
        raise ValueError("Unknown or inconsistent Checks suite policy")
    return policies[name]


def purpose_options(parser):
    parser.add_argument("--purpose", choices=("local", "official"), action="append",
                        help="Long suites require explicit official release scope and sealed source")


def parse_purpose(opts):
    if len(opts.purpose or []) > 1:
        raise ValueError("Choose one check purpose")
    opts.purpose = (opts.purpose or ["local"])[0]
    opts.release_source = None


def require_scope(purpose, keys, profile=None):
    if purpose not in ("local", "official"):
        raise ValueError("Unknown check purpose")
    if purpose == "official":
        return
    if profile in ("integration", "full") or keys and suite_policy("OfficialSuites").intersection(keys):
        raise ValueError("Long checks require --purpose official. Select bounded targeted checks for local work.")


@contextmanager
def release_source(purpose, *, after_import=False):
    if purpose == "local":
        yield
        return
    import workspace
    root = PROJECT.parent
    if purpose != "official" or not (root/workspace.SEAL).is_file():
        raise ValueError("Official checks require a sealed release workspace")
    with workspace.lease(root, None, read_only=True) as seal:
        workspace.require(not seal["changes"], "Expected unmodified release inputs")
        identity = digest(root/workspace.SEAL)
        if after_import:
            workspace.verify_stage_import(root, seal, identity)
        else:
            workspace.verify(root, seal)
        workspace.require_stage_library(PROJECT)
        yield identity
        if digest(root/workspace.SEAL) != identity:
            raise ValueError("Changed official source seal")


# The existing legal project-wait probe is the longest focused control.
# Count the entire requested diagnostic, including warmups and reruns.
FOCUSED_TICKS = 12_600


def require_duration(purpose, ticks):
    if type(ticks) is not int or purpose not in ("local", "official"):
        raise ValueError("Invalid diagnostic duration or purpose")
    if ticks > FOCUSED_TICKS and purpose != "official":
        raise ValueError("Long diagnostics require --purpose official on sealed release inputs")


def requested_suites(commands):
    """Even a regression bundle can rerun a complete built-in suite."""
    keys = set()
    for args in commands:
        if args[:1] == ["suite"]:
            if len(args) != 2:
                raise ValueError("Expected a single scenario suite")
            keys.add(args[1])
        elif args[:1] == ["regress"]:
            # ScenarioCommand permits option/value pairs before the bundle.
            position = 1
            while position < len(args) and args[position].startswith("--"):
                position += 2
            if position < len(args):
                folder = Path(args[position])
                if (folder / "managed.json").is_file():
                    keys.add(runner.read(folder / "case.json")["suite"])
    return keys


FOCUS_PROBE_SUITES = frozenset(("RIDGE_SCENARIOS", "RIDGE_MANAGED"))
OWNER_BOUND_CASE_SUITES = frozenset(("BOARD_LIBRARY", "SIGHTING_GAP", "NORTH_REPORT", "ROSTER_WIRE", "SIGHT_SHOT", "SHELTER_REPORTS",
                                     "TIMELINE", "COMBAT_ARCHIVE", "PACKET_CHANGES", "DEPOT_STATE",
                                     "ROLE_SURVEY", "OPPOSED_COAST", "COAST_OPENING", "COAST_EXPEDITION",
                                     "ACTIVE_ROSTER", "ROSTER_COMBAT", "ROSTER_LIFETIME", "CARGO_PROJECTION", "DUE_WORK", "RULE_PREREQUISITES",
                                     "ROSTER_AI_ORDERS", "HARVEST_SIGHT", "HARVEST_LANES", "ROSTER_TOOLS",
                                     "COMBAT_WIRE", "SCALE_HARVEST", "ENGAGEMENT", "REACH", "FLIGHT_CONTACTS", "TRAIL",
                                     "ROSTER_FINAL", "ROSTER_AI", "ROSTER_TEAMS", "ACTIVE_SEAT_READY", "ROSTER_FFA", "ROSTER_COAST"))
PROJECT_PROBES = ("DuelChecks.BayTraffic", "DuelChecks.PowerCut")
GROUPED_PROBES = {
    "SCENARIO_LIMITS": (),
    "TACTICS": (),
    "FRONTIER": ("DuelChecks.FrontierArea",),
    "RIDGE_FOCUS": ("NetworkChecks.Run", "DuelChecks.SiteTrial"),
    "ESTUARY": ("Checks.Estuary",),
    "SITING": ("DuelChecks.SiteTrial",),
    "SCENARIOS": (*PROJECT_PROBES, "DuelChecks.FactionDenial", "DuelChecks.RecordedCrossings",
                  "DuelChecks.ActorStateChecks", "DuelChecks.MatchStateChecks"),
    "RIDGE_ROLES": (*PROJECT_PROBES, "DuelChecks.TacticalIntegration", "DuelChecks.ScoutOrders",
                    "DuelChecks.IndustrialHarvest", "DuelChecks.Endings"),
    "RIDGE_OPENINGS": ("DuelChecks.FactionOpponent", "DuelChecks.CoastExpedition"),
}
RECORDED_CASE_SUITES = FOCUS_PROBE_SUITES | OWNER_BOUND_CASE_SUITES | GROUPED_PROBES.keys() | {"RETAKE"}


def grouped_probes(provider):
    """A probe is partitioned by its suite, never by another caller of the same method."""
    if provider == "RIDGE_MANAGED":
        return ("DuelChecks.RidgeFocus", "DuelChecks.SiteTrial")
    return ("DuelChecks.RidgeFocus",) if provider in FOCUS_PROBE_SUITES else GROUPED_PROBES.get(provider, ())


def focused_sessions(catalogue):
    # One history per completed helper. A cancelled opening, an abandoned
    # lobby and a refused launch do not produce a completed match.
    root = "NetworkChecks.Run"
    counts = catalogue["privateHostFamilies"]["case:public/RIDGE_FOCUS/" + root]["sessions"]
    if not isinstance(counts, dict) or not counts or any(type(n) is not int or n < 0 for n in counts.values()):
        raise ValueError("Invalid focused native session counts")
    children = {root + "." + child: count for child, count in counts.items()}
    if set(children) != set(catalogue["managedProbeChildren"][root]):
        raise ValueError("Incomplete focused native session counts")
    return children


COMPILER_OWNER = re.compile(r"[A-Za-z_][A-Za-z0-9_]*\.[A-Za-z_][A-Za-z0-9_]*")
COMPILER_SIBLING = re.compile(r"[A-Za-z_][A-Za-z0-9_]*")


def compiler_partition_rows(catalogue):
    review = catalogue.get("reviewedGameplayDue", {})
    if not isinstance(review, dict):
        raise ValueError("Invalid reviewed gameplay catalogue")
    partitions = review.get("compilerPartitions", [])
    live = review.get("compilerPartitionLive", [])
    if not isinstance(partitions, list) or not isinstance(live, list):
        raise ValueError("Invalid compiler partition registration")
    return partitions, live


def compiler_partitions_by_root(catalogue, all_routes):
    """Validate and index exact registered compiler partition and live-sibling leaves."""
    partitions, live = compiler_partition_rows(catalogue)
    if not partitions and not live:
        return {}
    from checkout_checks import compiler_partition_parent, compiler_partition_suffix

    review = catalogue["reviewedGameplayDue"]
    known_originals = None
    if "unbound" in review:
        unbound = review["unbound"]
        if not isinstance(unbound, list) or any(
                not isinstance(entry, list) or len(entry) != 3 or not isinstance(entry[0], str)
                or not isinstance(entry[1], list) or not isinstance(entry[2], list)
                or any(not isinstance(pred, str) for pred in (*entry[1], *entry[2]))
                for entry in unbound):
            raise ValueError("Invalid reviewed gameplay catalogue")
        known_originals = {(entry_root, pred) for entry_root, eligible, short in unbound
                           for pred in (*eligible, *short)}
    by_root = {}
    groups = set()
    seen_predicates = set()
    seen_names = set()
    for kind, rows in (("original", partitions), ("live", live)):
        for row in rows:
            if not isinstance(row, list) or len(row) != 4 or any(not isinstance(value, str) or not value for value in row):
                raise ValueError("Invalid compiler partition registration")
            root, member, name, actual_owner = row
            if root not in all_routes or not COMPILER_OWNER.fullmatch(actual_owner):
                raise ValueError("Invalid compiler partition registration")
            route_suite, route_owner, counterpart = all_routes[root]
            if root != f"case:public/{route_suite}/{route_owner}":
                raise ValueError("Invalid compiler partition registration")
            if (isinstance(counterpart, str) and counterpart != root
                    and counterpart in all_routes and all_routes[counterpart][1] == route_owner):
                raise ValueError("Compiler partition must target the canonical route")
            if kind == "original":
                if known_originals is not None and (root, member) not in known_originals:
                    raise ValueError("Unreviewed compiler partition predicate")
                if actual_owner != compiler_partition_parent(root, member):
                    raise ValueError("Compiler partition actual assertion owner differs")
                if name != compiler_partition_suffix(root, member):
                    raise ValueError("Invalid compiler partition registration")
                if (root, member) in seen_predicates:
                    raise ValueError("Duplicate compiler partition registration")
                seen_predicates.add((root, member))
                groups.add((root, actual_owner))
            else:
                if (root, actual_owner) not in groups:
                    raise ValueError("Unpaired compiler partition live sibling")
                if not COMPILER_SIBLING.fullmatch(member) or name != f"{actual_owner}.Live.{member}":
                    raise ValueError("Invalid compiler partition registration")
            if (root, name) in seen_names:
                raise ValueError("Duplicate compiler partition registration")
            seen_names.add((root, name))
            by_root.setdefault(root, []).append((name, actual_owner))
    return by_root


def verify_recorded_cases(jobs, catalogue, provider):
    """The compiled list and its delegate validation share a producer. Use tracked case IDs as the independent set."""
    prefix = f"case:public/{provider}/"
    owners_required = provider in OWNER_BOUND_CASE_SUITES
    exact_owners = owners_required or provider == "SCENARIO_LIMITS"
    all_routes = {}
    for key, suite, owner, *rest in catalogue["managedRoutes"]:
        counterpart = rest[2] if len(rest) >= 3 else None
        if key in all_routes:
            raise ValueError("Recorded scenario cases have an invalid original owner")
        all_routes[key] = (suite, owner, counterpart)
    routes = [(key, owner) for key, (suite, owner, _) in all_routes.items() if suite == provider]
    expected = dict(routes)
    if exact_owners:
        # Every frozen owner must contribute its own fully enumerated family.
        frozen = {key for key in catalogue["originalManagedAdmissions"]["ordinary"] if key.startswith(prefix)}
        if (not frozen or len(routes) != len(expected) or not frozen <= expected.keys()
                or any(key != prefix + owner for key, owner in routes)):
            raise ValueError("Recorded scenario cases have an invalid original owner")
    parents = list(routes) if owners_required else [(prefix + owner, owner) for owner in grouped_probes(provider)]

    base_parents = {parent for parent, _ in parents}
    compiler_by_root = compiler_partitions_by_root(catalogue, all_routes)
    source_roots = {}
    for root in compiler_by_root:
        if root.startswith(prefix):
            _, owner, _ = all_routes[root]
            parent = (root, owner)
            if parent not in parents:
                parents.append(parent)
            source_roots[root] = root
    for parent, owner in parents:
        if parent not in all_routes:
            continue
        _, route_owner, counterpart = all_routes[parent]
        if isinstance(counterpart, str) and counterpart != parent and counterpart in compiler_by_root:
            if (parent in source_roots or counterpart not in all_routes
                    or all_routes[counterpart][1] != route_owner or route_owner != owner):
                raise ValueError("Conflicting or misbound compiler partition alias")
            source_roots[parent] = counterpart

    expansions = catalogue.get("managedProbeChildren")
    child_pattern = r"[A-Za-z0-9][A-Za-z0-9_.-]*" if owners_required else r"(?:DuelChecks|RetakeChecks)\.[A-Za-z0-9_]+"
    generated_owners = {}
    for parent, owner in parents:
        children = expansions.get(owner) if isinstance(expansions, dict) else None
        scoped = owner in (*PROJECT_PROBES, "NetworkChecks.Run", "DuelChecks.ScoutOrders", "DuelChecks.FactionDenial",
                           "DuelChecks.FactionOpponent", "DuelChecks.SiteTrial", "DuelChecks.ActorStateChecks",
                           "DuelChecks.MatchStateChecks",
                           "DuelChecks.Endings")
        pattern = re.escape(owner) + r"(?:\.[A-Za-z0-9_]+)+" if scoped else child_pattern
        if owner == "DuelChecks.RidgeFocus":
            pattern = rf"(?:{child_pattern}|DuelChecks\.CheckAllDoctrines\.Seat[01]\.Doctrine[12]|DuelChecks\.StandingChecks\.[A-Za-z]+(?:\.[A-Za-z]+)?(?:\.[01])?|DuelChecks\.PassageChecks\.(?:Threat|Hidden|Coverage|Recovery\.[01]|Geometry\.(?:3|11)\.(?:Wide|Compact)\.(?:0|8|16)))"
        if owner == "DuelChecks.TacticalIntegration":
            pattern = rf"(?:{child_pattern}|DuelChecks\.TacticalTargets\.(?:Broadside\.[01]|Sweep\.[01]\.(?:Procession|Hall)))"
        if owner == "DuelChecks.CoastExpedition":
            pattern = r"FerryRecovery\.[01]|DetachedRamp|AutonomousExpedition"
        if owner == "DuelChecks.IndustrialHarvest":
            pattern = r"[a-z][a-z-]*"
        source_rows = compiler_by_root.get(source_roots.get(parent), ())
        generated = {name: actual_owner for name, actual_owner in source_rows}
        whole_partition = parent not in base_parents
        if generated:
            if not isinstance(children, list) or any(not isinstance(name, str) for name in children):
                raise ValueError("Recorded scenario cases have an invalid probe expansion")
            if not generated.keys() <= set(children):
                raise ValueError("Missing exact compiler-owned child")
            if whole_partition and set(children) != generated.keys():
                raise ValueError("Recorded scenario cases have an invalid probe expansion")
            if any(actual in children for actual in generated.values()):
                raise ValueError("Recorded scenario cases have an invalid probe expansion")
        if (parent not in expected or not isinstance(children, list) or not children
                or any(not isinstance(name, str)
                       or (name not in generated and (whole_partition or not re.fullmatch(pattern, name)))
                       or len(provider) + 1 + len(name) > 80
                       or prefix + name in expected for name in children)
                or len(set(children)) != len(children)):
            raise ValueError("Recorded scenario cases have an invalid probe expansion")
        del expected[parent]
        for name in children:
            child_key = prefix + name
            if name in generated:
                if child_key in generated_owners:
                    raise ValueError("Duplicate compiler partition registration")
                generated_owners[child_key] = generated[name]
                expected[child_key] = generated[name]
            else:
                expected[child_key] = owner
    observed = [prefix + row["key"].removeprefix(provider + ".") for row in jobs]
    generated_actual_owners = set(generated_owners.values())
    if any(job.get("owner") != generated_owners[key]
           for key, job in zip(observed, jobs, strict=True) if key in generated_owners):
        raise ValueError("Compiler partition actual assertion owner differs")
    if any(job.get("owner") in generated_actual_owners and job.get("owner") != expected.get(key)
           for key, job in zip(observed, jobs, strict=True) if key not in generated_owners):
        raise ValueError("Compiler partition actual assertion owner differs")
    if provider == "RIDGE_FOCUS":
        hosts = {prefix + name for name, count in focused_sessions(catalogue).items() if count}
        if (not hosts or not hosts <= expected.keys() or any(
                job.get("hostEvidence") is not (key in hosts) or job.get("resource") != "native"
                for job, key in zip(jobs, observed, strict=True))):
            raise ValueError("Missing or substituted focused native recording owner")
    if (not expected or len(observed) != len(expected) or set(observed) != expected.keys()
            or len({key.casefold() for key in expected}) != len(expected)
            or any(row["suite"] != provider or not row["key"].startswith(provider + ".") for row in jobs)
            or (exact_owners or provider in ("FRONTIER", "RIDGE_FOCUS")) and any(
                job.get("owner") != expected[key] for job, key in zip(jobs, observed, strict=True))):
        raise ValueError("Recorded scenario cases differ from the checkout inventory")


def discover_jobs(dll, command, *, env=None):
    """Only dispatch a unique, bounded set of tickets from this exact assembly."""
    jobs = json.loads(isolation.command(["dotnet", dll, *command], cwd=PROJECT, env=env,
                       stdout=subprocess.PIPE, check=True, timeout=30).stdout)
    if not isinstance(jobs, list) or not jobs:
        raise ValueError("Missing compiled checks")
    stage = "--stage-defaults" in command
    keys, tickets = set(), set()
    for row in jobs:
        key, ticket = row["key"], row["ticket"]
        if (not re.fullmatch("[A-Za-z0-9][A-Za-z0-9_.-]{0,79}", key) or key.casefold() in keys
                or not stage and row["suite"] in OPENING_SUITES
                and (not key.startswith(row["suite"] + ".") or key == row["suite"] + ".")
                or "members" in row or "privateHost" in row
                or not re.fullmatch("[A-F0-9]{64}", ticket) or ticket in tickets
                or row["resource"] not in ("managed", "native")
                or "hostEvidence" in row and type(row["hostEvidence"]) is not bool
                or type(row["openings"]) is not bool
                or row["openings"] and row["suite"] not in OPENING_SUITES
                or stage and row["suite"] == "SCALE_OPENING"
                or (not stage and row["openings"] and not opening_survey(row))
                or ((stage or not row["openings"]) and row.get("survey") is not None)):
            raise ValueError("Invalid or duplicate compiled check")
        keys.add(key.casefold())
        tickets.add(ticket)
    if stage:
        if [row["suite"] for row in jobs if row["openings"]] != (["SCALE"] if "--reuse-openings" in command else []):
            raise ValueError("Missing or duplicate Stage opening owner")
    elif any(row["suite"] != command[command.index("--suite-jobs")+1] for row in jobs):
        raise ValueError("Substituted compiled suite")
    else:
        provider = jobs[0]["suite"]
        catalogue = runner.read(PROJECT / "Tools/checkout_inventory.json")
        partitions, live = compiler_partition_rows(catalogue)
        if provider in RECORDED_CASE_SUITES or any(
                not isinstance(row, list) or not row or not isinstance(row[0], str)
                or row[0].startswith(f"case:public/{provider}/")
                for row in (*partitions, *live)):
            verify_recorded_cases(jobs, catalogue, provider)
    return jobs


def opening_survey(job):
    survey = job.get("survey")
    return isinstance(survey, str) and bool(re.fullmatch(r"[1-9][0-9]*[CW]", survey))


def opening_members(fragment, args, native, purpose):
    if not fragment or "members" not in fragment:
        return ()
    members = fragment["members"]
    if (purpose != "official" or native or len(args) != 2 or args[0] != "suite" or args[1] not in OPENING_SUITES
            or not isinstance(members, list) or not 2 <= len(members) <= OPENING_PACKET_LIMIT
            or len({job["key"].casefold() for job in members}) != len(members)
            or len({job["ticket"] for job in members}) != len(members) or not opening_survey(fragment)
            or any(fragment[key] != members[0][key] for key in ("ticket", "key", "resource", "command"))
            or any(job["suite"] != args[1] or job["command"] != ["--suite-jobs", args[1]]
                   or not job["key"].startswith(args[1] + ".") or job["openings"] is not True
                   or not re.fullmatch(r"[A-Za-z0-9][A-Za-z0-9_.-]{0,79}", job["key"])
                   or not re.fullmatch(r"[A-F0-9]{64}", job["ticket"])
                   or job["resource"] != "managed" or job["survey"] != fragment["survey"] for job in members)):
        raise ValueError("Invalid opening case packet")
    return members


def interleave(jobs, descriptor):
    """Offer one independent family from each suite before refilling its queue."""
    queues = {}
    for item in jobs:
        row = descriptor(item)
        bucket = queues.setdefault(row["suite"], [])
        if row.get("openings"):
            bucket.insert(0, item)
        else:
            bucket.append(item)
    return [bucket[index] for index in range(max(map(len, queues.values()), default=0))
            for bucket in queues.values() if index < len(bucket)]


def fingerprint(value):
    return hashlib.sha256(json.dumps(value, sort_keys=True).encode()).hexdigest()


def hashes(files):
    result = {}
    for path in sorted(files):
        if path.is_symlink() or not path.is_file():
            raise ValueError(f"Missing or linked build dependency {path}")
        result[os.path.relpath(path, PROJECT)] = digest(path)
    return result


def harness():
    return hashes([Path(__file__), PROJECT / "Tools/scenario.sh", PROJECT / "Tools/python.sh",
                   PROJECT / "Tools/dependencies/requirements.txt", PROJECT / "Tools/toolchain.py",
                   Path(managed.__file__), Path(projections.__file__), *isolation.SOURCES, Path(submissions.__file__),
                   PROJECT / "Tools/feature_evidence.py",
                   *(PROJECT / "Diagnostics" / name for name in
                     ("runner.py", "batch.py", "discovery.py", "coverage_registry.py", "registry.json"))])


def inputs(*, restore=False, projection_inputs=None):
    options = {} if projection_inputs is None else dict(projection_inputs=projection_inputs)
    return managed.inputs(PROJECT, CHECKS, "Release", managed.sdk(PROJECT), restore=restore, **options)


def siblings(assembly):
    paths = {p for p in assembly.parent.rglob("*") if p.is_file() or p.is_symlink()}
    required = {assembly.with_suffix(ext) for ext in (".dll", ".deps.json", ".runtimeconfig.json")}
    if not required <= paths:
        raise ValueError("Missing Checks assembly or runtime dependencies")
    return hashes(paths)


_preparation_receipts = ContextVar("preparation_receipts", default=None)


@contextmanager
def preparation_receipts():
    """Observe only this caller's managed reservations, including failed admission."""
    rows = []
    token = _preparation_receipts.set(rows)
    try:
        yield rows
    finally:
        _preparation_receipts.reset(token)


@contextmanager
def prepare(no_build=False, *, wait=submissions.DEFAULT_WAIT, projection_inputs=None):
    """Keep compilation and catalogue admission inside one managed reservation."""
    start = time.monotonic()
    obj = TESTS / "obj"
    obj.mkdir(exist_ok=True)
    stamp = obj / "scenario-build.json"
    managed.toolchain.scratch(obj)
    with isolation.slot("managed", wait) as lease, (obj / "scenario-build.lock").open("a+") as lock:
        if (rows := _preparation_receipts.get()) is not None:
            # The scheduler fills the final clocks on context exit.
            rows.append(lease)
        fcntl.flock(lock, fcntl.LOCK_EX | fcntl.LOCK_NB)
        if stamp.resolve() != stamp:
            raise ValueError("Expected a local Checks build stamp")
        options = {} if projection_inputs is None else dict(projection_inputs=projection_inputs)
        source = inputs(**options)
        dll = Path(source["profile"]["TargetPath"])
        if not dll.is_relative_to(TESTS / "bin") or dll.name != "Checks.dll":
            raise ValueError(f"Unexpected Checks target {dll}")
        reusable = False
        if stamp.exists():
            try:
                old = runner.read(stamp)
                reusable = old["source"] == source and old["outputs"] == siblings(dll)
            except (KeyError, OSError, ValueError):
                pass
        if not reusable:
            if no_build:
                raise ValueError("Missing or stale dependency, profile or Checks output. Remove --no-build to rebuild.")
            source = inputs(restore=True, **options)
            if Path(source["profile"]["TargetPath"]) != dll:
                raise ValueError("Checks target changed during restore")
            runner.command(["dotnet", "build", CHECKS, "-c", "Release", "--no-restore", "--disable-build-servers",
                            "-p:NuGetAudit=false", "-t:Rebuild", "-v:q"],
                           cwd=PROJECT, timeout=300, stdout=sys.stderr).check_returncode()
            if source != inputs(**options):
                raise ValueError("Checks sources changed during build")
            old = dict(source=source, outputs=siblings(dll))
            atomic(stamp, old)
        yield dll, dict(**old, builds=int(not reusable), setupSeconds=time.monotonic()-start)


def host_for(args, names):
    if not args:
        return False
    if args[0] == "suite":
        if len(args) != 2 or args[1] not in names:
            raise ScenarioRefusal("unknown-suite", f"Unknown scenario suite {args[1:]}")
        return names[args[1]]["host"]
    if args[0].startswith("--") and args[0] != "--help":
        raise ValueError("Put the scenario command before its options")
    return args[0] == "regress" and "--allow-native" in args


def case_uses_host(args, names, fragment=None):
    return host_for(args, names) and (fragment is None or fragment["resource"] == "native")


def _check_menu_pressure():
    # A repeated CPU tick is still warming. Keep _observe's sensor history,
    # sampling delay and five-second deadline across retries on this lease.
    state = {}
    while True:
        latest = isolation._observe(state, full=True)
        sample = state["sensor"] if latest is None else latest
        if sample["degraded"]:
            raise SystemExit("Menu replay requires full host counters after preparation")
        if latest is not None:
            if reason := isolation._pressure(latest, "managed", ()):
                raise SystemExit(f"Menu replay refused: {reason}")
            return
        # Memory pressure is already meaningful without a CPU interval.
        if sample["pressure_level"] != 1 or not isolation.MIN_AVAILABLE_PCT < sample["memory_free_pct"] <= 100:
            raise SystemExit("Menu replay refused: memory pressure")


class CaseWallTimeout(subprocess.TimeoutExpired):
    """The owned Checks command exhausted its own wall-clock limit."""


def invoke(dll, args, native, timeout=3600, wait=submissions.DEFAULT_WAIT, *, project=None, timing=None,
           menu_digest=None, purpose="local", fragment=None, host_digest=None, **options):
    args = list(args)
    require_scope(purpose, requested_suites([args]))
    stage_default = isinstance(fragment, dict) and fragment.get("command") in (STAGE_DEFAULTS, STAGE_REUSE)
    if stage_default and (purpose != "official" or project is None or isolation._inherited()):
        raise ValueError("Stage checks require sealed official inputs and independent worker reservations")
    members = opening_members(fragment, args, native, purpose)
    if fragment is not None and purpose != "official":
        # The compiled reader checks local eligibility and binds the ticket to
        # its assembly and controls. Never take a worker command from a plan.
        if (len(args) != 2 or args[0] != "suite" or menu_digest is not None
                or not isinstance(fragment, dict) or fragment.get("suite") != args[1]
                or fragment.get("command") != ["--suite-jobs", args[1]]
                or fragment.get("resource") != "native" or fragment.get("openings") is not False
                or native is not (fragment.get("privateHost") is True)
                or not re.fullmatch("[A-F0-9]{64}", fragment.get("ticket", ""))):
            raise ValueError("Invalid local suite ticket")
        if native:
            if project is None or not isinstance(host_digest, str) or type(fragment.get("hostEvidence")) is not bool:
                raise ValueError("Local private-host ticket requires an opted-in frozen host")
            host = project / HOST.relative_to(PROJECT)
            require_case_directory(host.parent)
            require_case_file(host)
            if not os.access(host, os.X_OK) or digest(host) != host_digest:
                raise ValueError("Changed private-host executable before launch")
    cwd = Path.cwd()
    if project is not None:
        # Batch cases have an already qualified, private runtime and absolute inputs.
        cwd = project
    elif args and args[0] == "suite":
        cwd = PROJECT
    elif args and args[0] == "regress":
        # The built-in rerun needs the project's helper and field rules.
        # The bundle and optional destination still belong to the caller.
        cwd = PROJECT
        i = 1
        while i < len(args):
            if args[i].startswith("--"):
                if args[i] == "--output" and i+1 < len(args):
                    args[i+1] = str(Path(args[i+1]).absolute())
                i += 2
            else:
                args[i] = str(Path(args[i]).absolute())
                i += 1
    # The managed calibration already exercises Checks + plain verify. Limit
    # this route to a single fresh opening pinned by the menu verifier. Keep
    # batches, host work and inherited measurement and trial owners unchanged.
    opening = menu_digest is not None and not isolation._inherited()
    if opening:
        if (dll is not None or native or fragment or project is not None or len(args) != 2 or args[0] != "verify"
                or Path(args[1]).suffix != ".rcm"):
            raise ValueError("Expected standalone menu replay")
        isolation.require_counter_access("native")
    lease = {}
    try:
        with ExitStack() as stack:
            if opening:
                # Keep the project's managed slot and Checks build lock until
                # verify exits. Capture its actual receipt, never a caller's lease.
                rows = stack.enter_context(preparation_receipts())
                dll, build = stack.enter_context(prepare(wait=wait))
                lease, = rows
                if isolation.owned("managed") != "managed" or (lease.get("pressure") or {}).get("degraded") is not False:
                    raise SystemExit("Menu replay requires full host counters")
                # Preparation may have rebuilt Checks. Recheck live pressure
                # without taking another place in the queue while holding one.
                _check_menu_pressure()
                recording = Path(args[1])
                if not recording.is_file() or recording.resolve() != recording or digest(recording) != menu_digest:
                    raise ScenarioRefusal("menu-recording-mismatch", "Changed menu recording before replay")
                lease.update(builds=build["builds"], setup_s=time.monotonic() - lease["started_s"])
            else:
                resource = fragment["resource"] if fragment else "native"
                lease = stack.enter_context(isolation.slot(resource, wait, project=project))
                if fragment and (lease or stage_default) and (lease.get("pressure") or {}).get("degraded") is not False:
                    raise RuntimeError("Family checks require full host counters")
            if lease:
                # Group comparable completions without logging private paths.
                # The batch receipt separately checks all input bytes.
                lease["scenario"] = (fingerprint([job["ticket"] for job in members]) if members else
                                     fragment["ticket"].lower() if fragment else fingerprint(args))
            # An exclusive comparison owns the queue receipt for the entire
            # batch. Keep the nested execution window without charging it again.
            if timing is not None and not lease:
                timing.update(inherited=True, started_s=time.monotonic())
            if native and project is None:
                managed.require_host(PROJECT)
            entry = [*fragment["command"], fragment["ticket"]] if fragment else ["scenario", *args]
            if purpose == "official":
                # The opening owner validates the named member directly.
                # Cold workers never rebuild the complete discovery catalogue.
                if members:
                    entry = [*fragment["command"], *(value for job in members for value in (job["ticket"], job["key"]))]
                elif stage_default:
                    if controls := fragment.get("opening_controls"):
                        if not fragment["openings"] or not re.fullmatch("[A-F0-9]{64}", controls):
                            raise ValueError("Unexpected Stage opening reuse")
                        entry.append(controls)
                elif fragment and args[1] in OPENING_SUITES:
                    entry.append(fragment["key"])
                entry = ["--purpose", "official", *entry]
            # Stage retains its existing full-run wall-clock policy.
            command = isolation.command if timeout is None else runner.command
            argv = ["dotnet", dll, *entry]
            try:
                lease["result"] = command(argv, cwd=cwd, timeout=timeout, **options).returncode
            except subprocess.TimeoutExpired as error:
                # A reception or host-sensor timeout is not an ordinary failed
                # assertion. Only the command's confirmed wall timeout can settle.
                if timeout is None or error.cmd != argv or error.timeout != timeout:
                    raise
                raise CaseWallTimeout(error.cmd, error.timeout, error.output, error.stderr) from error
            return lease["result"]
    except isolation.SlotWaitExpired as exc:
        if (not lease and timing is not None
                and type(exc.elapsed) in (int, float) and math.isfinite(exc.elapsed) and exc.elapsed >= 0):
            elapsed_s = round(exc.elapsed, 4)
            if type(exc.wait) in (int, float) and math.isfinite(exc.wait) and elapsed_s < exc.wait <= exc.elapsed:
                elapsed_s = exc.elapsed
            timing.update(queue_s=elapsed_s, run_s=0)
        raise
    finally:
        if timing is not None:
            timing.update({k: lease[k] for k in ("queue_s", "started_s", "ended_s", "run_s") if k in lease})
            if timing.get("inherited"):
                timing["ended_s"] = time.monotonic()
                timing["run_s"] = timing["ended_s"] - timing["started_s"]


def paths(args, prepare_file=None):
    """Pin caller-relative files so a retry works from a different directory."""
    args = args.copy()
    files = []
    pos = 1
    while pos < len(args):
        if args[pos].startswith("--"):
            if args[pos] not in ("--case", "--baseline", "--rules", "--opening"):
                pos += 2
                continue
            pos += 1
            if pos == len(args):
                raise ValueError(f"Missing value for {args[pos-1]}")
        file = Path(args[pos]).absolute()
        args[pos] = str(prepare_file(file) if prepare_file else file)
        if args[0] == "regress":
            files.extend(file / name for name in ("managed.json", "case.json", "review.json", "failure.json",
                         "original.json", "original.rcm", "baseline.json", "prior.json") if (file / name).exists())
            if (file / "managed.json").is_file():
                for directory in (file, *file.glob("related-*")):
                    files.extend(directory / name for name in ("history.rcm", "history.rcmc", "checkpoint.rcm", "failure.json",
                                 "divergence.json", "attempt.rcm", "history.txt", "recent.json", "observation-error.json")
                                 if (directory / name).exists())
        else:
            files.append(file)
            if args[0] == "verify" and {"--movement-roster", "--renewal-roster", "--combined-roster",
                                        "--fresh-ai"}.intersection(args):
                reference = Path(str(file) + ".json")
                files.append(reference)
                if prepare_file:
                    prepare_file(reference)
        pos += 1
    return args, sorted(set(files))


def reference_stamp(path, target, *, interrupted=False):
    """Read the durable batch identity without trusting its worker evidence."""
    parent = digest(path)
    data = runner.read(path)
    if data.get("schema") != BATCH_SCHEMA:
        raise ValueError("Unsupported scenario batch receipt schema")
    build_file = path.parent / "build.json"
    build = runner.read(build_file)
    seal = path.parent / ("retry.sha256" if interrupted else "receipt.sha256")
    if (data.get("complete") is not (not interrupted) or not seal.is_file() or seal.is_symlink()
            or seal.read_text().strip() != parent
            or digest(build_file) != data["build"] or fingerprint(build["source"]) != data["source"]
            or data["target"] != target or build["outputs"].get(target) != data["assembly"]
            or not Path(build["source"]["profile"]["TargetPath"]).is_absolute()
            or not Path(build["source"]["profile"]["TargetPath"]).match(target)):
        raise ValueError("Incomplete, changed or incompatible batch receipt")
    if any(job.get("privateHost") is True for jobs in data.get("families", {}).values() for job in jobs):
        pinned = data.get("host")
        if (not isinstance(pinned, str) or not re.fullmatch("[0-9a-f]{64}", pinned)
                or build.get("runtime", {}).get(HOST.relative_to(PROJECT).as_posix()) != pinned):
            raise ValueError("Missing or changed batch private-host identity")
    return parent, data, build


def reference(path, target, *, opening_coverage=None):
    """Only a completed, unmodified batch can authorize a comparison or replay verdict."""
    parent, data, _ = reference_stamp(path, target)
    if opening_coverage is not None and data.get("purpose") != "official":
        raise ValueError("Expected official opening membership evidence")
    openings = deepcopy(opening_coverage)
    rows = data["results"]
    if (not isinstance(rows, list) or not rows or data["requested"] != len(rows)
            or data["failures"] != sum(bool(row["status"]) for row in rows)):
        raise ValueError("Incomplete or invalid reference results")
    first = next((r["key"] for r in rows if r["status"]), None)
    if (not data.get("workload") or workload(rows) != data["workload"]
            or first != data.get("firstFailure")):
        raise ValueError("Changed batch workload or failure order")
    pair = checked_opening_pair(rows, data)
    families = data.get("families", {})
    if not families.keys() <= {r["key"] for r in rows}:
        raise ValueError("Unexpected check families")
    keys = set()
    for row in rows:
        key = row["key"]
        if not re.fullmatch(r"[A-Za-z0-9][A-Za-z0-9_.-]{0,79}", key) or key.casefold() in keys:
            raise ValueError("Invalid or duplicate reference case")
        keys.add(key.casefold())
        verify_settled_case(path.parent / key, families.get(key), row)
        if "openings" in row and (not pair or key != pair[1] or row["status"]):
            raise ValueError("Unexpected opening dependency")
        if not pair:
            independent_openings(row, path.parent, families.get(key), coverage=openings)
    if pair:
        by_key = {row["key"]: dict(row) for row in rows}
        original = by_key[pair[1]].copy()
        joined_openings(by_key, path.parent, pair, families, coverage=openings)
        if original != by_key[pair[1]]:
            raise ValueError("Changed opening dependency")
    if parent != digest(path):
        raise ValueError("Reference changed during validation")
    if openings is not None:
        opening_coverage.update(openings)
    return parent, rows


def local_family_plan(data):
    families = data.get("families", {})
    if (data.get("purpose") != "local" or data.get("openingPair")
            or not (families or data.get("rejectedDirect"))):
        return None
    rows = data["results"] if data.get("complete") is True else data.get("familyPlan")
    if rows and families.keys() <= {r["key"] for r in rows if r["args"][:1] == ["suite"]}:
        return rows


def retry_rows(data):
    rows = local_family_plan(data)
    if rows is None:
        return data["results"]
    observed = {r["key"]: r["status"] for r in data["results"]}
    # An interrupted dispatcher can resume its family cases. Whole-command
    # retries also include an explicitly rejected direct case.
    return [dict(row, status=observed.get(row["key"], 1)) for row in rows
            if data["complete"] or row["key"] in data["families"] or row["key"] in data.get("rejectedDirect", ())]


def local_family_reference(path, target, *, interrupted):
    parent, data, build = reference_stamp(path, target, interrupted=interrupted)
    plan = local_family_plan(data)
    results = {r["key"]: r for r in data["results"]}
    keys = [r["key"] for r in plan] if plan else []
    rejected = data.get("rejectedDirect", [])
    if (not isinstance(rejected, list) or any(not isinstance(k, str) for k in rejected)
            or len(rejected) != len(set(rejected)) or set(rejected) - (set(keys) - results.keys() - data["families"].keys())
            or rejected and not interrupted):
        raise ValueError("Changed rejected direct case membership")
    if (not keys or len({k.casefold() for k in keys}) != len(keys) or not data["families"].keys() <= set(keys)
            or len(keys) != data["requested"] or data["workload"] != workload(plan)
            or len(results) != len(data["results"]) or list(results) != [k for k in keys if k in results]
            or any(type(results[r["key"]]["status"]) is not int
                   or any(results[r["key"]].get(k) != r[k] for k in ("key", "args", "inputs"))
                   for r in plan if r["key"] in results)
            or not interrupted and (len(results) != len(keys)
                                    or data["failures"] != sum(bool(r["status"]) for r in results.values()))
            or data.get("releaseSource") is not None or parent != digest(path)):
        raise ValueError("Changed local family retry manifest")
    if not interrupted or rejected:
        # Whole-command retries keep their existing evidence checks. A stale
        # owned family part is handled at its own boundary below.
        for key, row in results.items():
            if key not in data["families"]:
                if not re.fullmatch(r"[A-Za-z0-9][A-Za-z0-9_.-]{0,79}", key):
                    raise ValueError("Invalid reference case")
                verify_settled_case(path.parent / key, None, row)
                independent_openings(row, path.parent)
    return parent, retry_rows(data), data, build


def cohort(opts, names, prior=None):
    if opts.retry:
        if opts.keys or opts.plan or opts.compare:
            raise ValueError("--retry takes a prior receipt only")
        rows = [dict(key=r["key"], args=r["args"].copy()) for r in prior if r["status"]]
        if opts.first:
            rows = rows[:1]
    elif opts.plan:
        if opts.keys:
            raise ValueError("Choose suite selectors or --plan")
        rows = toolchain.read(opts.plan)
    else:
        rows = [dict(key=key, args=["suite", key]) for key in opts.keys]
    if not isinstance(rows, list) or not 1 <= len(rows) <= 10000:
        raise ValueError("Expected 1–10000 cases")
    keys, commands = set(), set()
    for row in rows:
        key, args = row["key"], row["args"]
        if set(row) != {"key", "args"} or not re.fullmatch(r"[A-Za-z0-9][A-Za-z0-9_.-]{0,79}", key):
            raise ValueError("Expected one safe key and one command array per case")
        if (not isinstance(args, list) or not args or not all(isinstance(a, str) and a for a in args)
                or args[0] not in ("suite", "verify", "run", "regress", "replay", "fork", "record")
                or "--allow-native" in args or "--output" in args):
            raise ValueError(f"Unsupported command or output override for {key}")
        if args[0] != "suite":
            args, _ = paths(args)
            row["args"] = args
        if key.casefold() in keys or tuple(args) in commands:
            raise ValueError(f"Duplicate case or command {key}")
        keys.add(key.casefold())
        commands.add(tuple(args))
        if host_for(args, names) and not opts.allow_native:
            raise ValueError(f"{key} requires a trusted helper. Supply --allow-native 1.")
    if opts.compare:
        if [r["key"] for r in prior] != [r["key"] for r in rows]:
            raise ValueError("Missing, extra, duplicated or reordered cases compared with reference")
        for row, old in zip(rows, prior):
            if old["args"] != row["args"]:
                raise ValueError(f"Different workload for {row['key']}")
    return rows


def workload(rows):
    return fingerprint([{k: r[k] for k in ("key", "args", "inputs")} for r in rows])


class CaseEvidenceOwnershipError(ValueError):
    pass


class CaseRecordingMismatch(ValueError):
    pass


def require_case_directory(path, *, optional=False):
    """A case must own its entire path to evidence, including its ancestors."""
    try:
        linked = path.resolve() != Path(os.path.abspath(path))
    except (OSError, RuntimeError) as error:
        raise CaseEvidenceOwnershipError(f"Missing or linked case directory: {path.name}") from error
    if linked or (not optional or path.exists()) and not path.is_dir():
        raise CaseEvidenceOwnershipError(f"Missing or linked case directory: {path.name}")


def require_case_file(path, *, nonempty=True):
    """Check a file beneath an already-verified case directory."""
    try:
        info = path.stat(follow_symlinks=False)
    except FileNotFoundError as error:
        raise ValueError(f"Missing case evidence file: {path.name}") from error
    if not stat.S_ISREG(info.st_mode) or info.st_nlink != 1:
        raise CaseEvidenceOwnershipError(f"Empty, linked or substituted case evidence file: {path.name}")
    if nonempty and not info.st_size:
        raise ValueError(f"Empty, linked or substituted case evidence file: {path.name}")


def require_case_log(path):
    require_case_directory(path.parent)
    require_case_file(path, nonempty=False)


def case_histories(folder):
    root = folder / "records"
    require_case_directory(root, optional=True)
    records, drills = [], []
    for kind, pattern, files in (("simulator", "*.rcm", records), ("drill", "*.drill", drills)):
        directory = root / kind / "completed"
        require_case_directory(directory.parent, optional=True)
        require_case_directory(directory, optional=True)
        for path in directory.glob(pattern):
            try:
                require_case_file(path)
            except CaseEvidenceOwnershipError:
                raise
            except ValueError as error:
                raise CaseRecordingMismatch(str(error)) from error
            files.append(path)
    return records, drills


def verify_survey_histories(folder, key, recorded, claim):
    from feature_evidence import TACTICAL_DETAIL_OUTCOMES, survey_recording_count

    try:
        count = survey_recording_count(key, claim)
    except ValueError as error:
        raise CaseRecordingMismatch(str(error)) from error
    if count is None:
        return
    records, drills = case_histories(folder)
    # RoleProbes retain the original method as ProbeTitle. Parameterized
    # children in the survey suites use the full registered family name.
    tactical = key in TACTICAL_DETAIL_OUTCOMES
    owner = key.rsplit(".", 1)[1] if tactical else key.partition(".")[2]
    declared = (re.fullmatch(rf"RECORDED {re.escape(owner)} {count} verified, ([0-9]+) staged", recorded[0])
                if len(recorded) == 1 else None)
    declaration_matches = declared is not None and int(declared[1]) <= count if count else not recorded
    if len(records) != count or drills or not declaration_matches:
        family = "SiteTrial" if owner.startswith("DuelChecks.SiteTrial.") else (
            "Reach" if key.startswith("REACH.") else owner)
        raise CaseRecordingMismatch(f"Missing or substituted {family} histories for {key}")


DRILL_MAX_BYTES = 4 * 1024 * 1024


def read_drill_recording(path):
    """Verify one .drill file's length, trailing 32-byte body SHA-256 and JSON header."""
    from workspace import unique

    with path.open("rb") as stream:
        raw = stream.read(DRILL_MAX_BYTES + 1)
    if len(raw) <= 32 or len(raw) > DRILL_MAX_BYTES:
        raise ValueError(f"Invalid drill recording length: {path.name}")
    body, trailer = raw[:-32], raw[-32:]
    body_digest = hashlib.sha256(body)
    if body_digest.digest() != trailer:
        raise ValueError(f"Corrupt drill recording body or trailer: {path.name}")
    try:
        parsed = json.loads(body.decode("utf-8"), object_pairs_hook=unique)
    except (UnicodeDecodeError, ValueError, RecursionError) as error:
        raise ValueError(f"Malformed drill recording body: {path.name}") from error
    if (not isinstance(parsed, dict)
            or not isinstance(parsed.get("Case"), str) or not parsed["Case"]
            or type(parsed.get("StdioReference")) is not bool):
        raise ValueError(f"Invalid drill recording metadata: {path.name}")
    return parsed, body_digest.hexdigest().upper()


def verify_drill_recordings(folder, observations, owners, metrics):
    """Bind the original observations and any claimed timing to retained .drill bodies."""
    from feature_evidence import DRILL_CHILD_PREFIX, drill_primary_counts, verify_drill_child_timing

    managed_case = "DRILL.Managed"
    timing = None
    if any(owner == managed_case for owner, _ in owners):
        timing = metrics.get(managed_case.casefold())
        if timing is None:
            raise ValueError(f"Missing original case timing for {managed_case}")
    timed_observations = {}
    expected = Counter()
    allow_stdio = False
    label = ", ".join(owner for owner, _ in owners)
    for owner, stdio in owners:
        allow_stdio = allow_stdio or stdio
        owner_count = 0
        for (case_id, name), facts in observations.items():
            if case_id != owner or not name.startswith(DRILL_CHILD_PREFIX):
                continue
            recordings = facts.get("Recordings") if isinstance(facts, dict) else None
            if not isinstance(recordings, list) or not recordings:
                raise ValueError(f"Missing drill recordings in observation {owner}/{name}")
            for entry in recordings:
                case = entry.get("Case") if isinstance(entry, dict) else None
                fp = entry.get("Fingerprint") if isinstance(entry, dict) else None
                if (not isinstance(case, str) or not case
                        or not isinstance(fp, str) or not re.fullmatch(r"[A-F0-9]{64}", fp)):
                    raise ValueError(f"Invalid drill recording entry in observation {owner}/{name}")
                expected[(case, fp, stdio)] += 1
                if owner == managed_case and timing["Complete"]:
                    timed_observations[fp] = entry
                owner_count += 1
        if not owner_count:
            raise ValueError(f"Missing drill recording observations for {owner}")
    records, drills = case_histories(folder)
    if records:
        raise ValueError(f"Unexpected simulator recording alongside {label} drill histories")
    actual = Counter()
    counts = {}
    for path in drills:
        history, body_fp = read_drill_recording(path)
        stdio = history["StdioReference"]
        if stdio and not allow_stdio:
            raise ValueError(f"Unexpected stdio drill recording for {label}: {path.name}")
        actual[(history["Case"], body_fp, stdio)] += 1
        if not stdio and body_fp in timed_observations:
            counts[body_fp] = drill_primary_counts(history, timed_observations[body_fp])
    if actual != expected:
        raise ValueError(f"Missing, extra or substituted drill recordings for {label}")
    if timing is not None:
        children = [(name, facts) for (owner, name), facts in observations.items() if owner == managed_case]
        verify_drill_child_timing(children, timing, counts)


def simulation(folder, native, recorded):
    # .rcm includes the verified authoritative marks. Ignore random filenames
    # and preserve multiplicity. Live hosts draw fresh boards and start slots,
    # while native drills record nondeterministic stdio ticks; keep those out
    # of cross-run comparison while still binding every retained recording in-run.
    require_case_directory(folder)
    parts_dir = folder / "parts"
    require_case_directory(parts_dir, optional=True)
    parts = {p.name: p for p in parts_dir.glob("*")}
    files, retained_files, groups, retained = [], [], {}, 0
    for key, directory in (parts.items() if parts else [(None, folder)]):
        require_case_directory(directory)
        records, drills = case_histories(directory)
        retained += len(records) + len(drills)
        record_hashes = [digest(f) for f in records]
        drill_hashes = [digest(f) for f in drills]
        hashes = sorted(record_hashes if native else record_hashes + drill_hashes)
        part_retained = sorted(record_hashes + drill_hashes)
        files.extend(hashes)
        retained_files.extend(part_retained)
        if key is not None:
            group = dict(count=len(hashes), sha256=fingerprint(hashes))
            if native and drill_hashes:
                group["retained"] = dict(count=len(part_retained), sha256=fingerprint(part_retained))
            groups[key] = group
    if parts:
        records = folder / "records"
        require_case_directory(records, optional=True)
        if records.exists():
            raise ValueError("Unowned histories alongside check families")
    # A comparison of the last few files is not a comparison of the suite.
    # Count every occurrence, even when multiple runs wrote identical bytes.
    declared = 0
    for line in recorded:
        match = re.fullmatch(r"RECORDED .+ (\d+) verified, (\d+) staged", line)
        if not match or int(match[2]) > int(match[1]):
            raise CaseRecordingMismatch(f"Invalid recording declaration {line}")
        declared += int(match[1])
    if declared != retained:
        raise CaseRecordingMismatch(f"Expected {declared} verified histories, retained {retained}")
    result = dict(count=len(files), sha256=fingerprint(sorted(files)))
    if native and len(retained_files) != len(files):
        result["retained"] = dict(count=len(retained_files), sha256=fingerprint(sorted(retained_files)))
    if groups:
        result["families"] = groups
    return result


def same_simulation(record, actual):
    return isinstance(record, dict) and record == actual and fingerprint(record) == fingerprint(actual)


def comparable_simulation(value, native):
    if not native or not isinstance(value, dict):
        return value
    result = {}
    for key, item in value.items():
        if (key == "retained" and isinstance(item, dict) and set(item) == {"count", "sha256"}
                and type(item["count"]) is int and isinstance(item["sha256"], str)):
            result[key] = dict(count=item["count"])
        elif key == "families" and isinstance(item, dict):
            result[key] = {part: comparable_simulation(group, True) for part, group in item.items()}
        else:
            result[key] = item
    return result


def opening_pair(rows):
    """Only exact suite commands in the same frozen batch share the managed probe."""
    keys = {}
    for row in rows:
        args = row["args"]
        if not isinstance(args, list) or not args or not all(isinstance(arg, str) and arg for arg in args):
            raise ValueError("Invalid scenario command")
        if args[0] == "suite":
            if len(args) != 2 or args[1] in keys:
                raise ValueError("Invalid or duplicate suite command")
            keys[args[1]] = row["key"]
    if "SCALE_OPENING" in keys and "SCALE" in keys:
        return keys["SCALE_OPENING"], keys["SCALE"]


def checked_opening_pair(rows, data):
    pair = opening_pair(rows)
    if (pair and data.get("openingPair") != list(pair)) or (not pair and "openingPair" in data):
        raise ValueError("Missing or changed opening pair")
    return pair


def opening_witness(row, root, role, jobs=None, *, coverage=None, fresh=False):
    folder = root / row["key"]
    log = folder / "output.log"
    require_case_log(log)
    lines = log.read_text().splitlines()
    marks = [line for line in lines if line.startswith("OPENINGS ")]
    probes = [m[1] if int(m[2]) else None for line in lines
              if (m := re.match(r"RECORDED (SCALE_OPENING|ScaleOpenings|OpeningDeliveries) (\d+) verified, ", line))]
    evidence, _, _ = case_log(log)
    if (row["native"] or row["inputs"] or row["status"] or evidence["log"] != row["log"]
            or not row["pass_lines"] or row["pass_lines"] != evidence["pass_lines"]
            or row["recorded"] != evidence["recorded"]
            or not row.get("simulation", {}).get("count")
            or any(line.startswith(("FAILED", "FAIL ", "ERROR", "Unhandled", "Scenario failed.")) for line in lines)):
        raise ValueError(f"Missing or invalid {role} opening evidence")
    if row["args"] == ["suite", "SCALE"]:
        from checkout_checks import attach_opening_profiles, opening_inventory, opening_profile_authority, record
        profile_jobs = [job for job in jobs or () if job["key"].startswith("SCALE.OpeningProfile.")]
        if profile_jobs:
            profiles_coverage = coverage if coverage is not None else opening_inventory(
                record(PROJECT / "Tools/checkout_inventory.json"), OPENING_SUITES | {"STANDARD"})
            profiles = dict(opening_profile_authority(folder / "parts" / job["key"] / "output.log", job["key"])
                            for job in profile_jobs)
            if len(profiles) != len(profile_jobs):
                raise ValueError("Duplicate compiled opening profile")
            attach_opening_profiles(profiles_coverage, profiles)
    opening_jobs = [job for job in jobs or () if job["openings"]]
    if jobs is not None and role != "shared":
        if (not opening_jobs or role == "verified" and len(opening_jobs) != len(jobs)
                or role == "standalone" and (probes.count("ScaleOpenings") != 1 or "OpeningDeliveries" in probes)):
            raise ValueError(f"Missing or invalid {role} opening cases")
        if coverage is not None:
            from checkout_checks import verify_opening_partition
            if any(job["suite"] != row["args"][1] for job in opening_jobs):
                raise ValueError("Wrong opening case owner")
            # A resumed batch can mix fresh measurements and previously verified tickets.
            fresh_keys = {job["key"] for job, ticket in zip(jobs, row["tickets"], strict=True)
                          if job["openings"] and ticket["ticket"] == job["ticket"] and "reused" not in ticket} if fresh else set()
            proof = verify_opening_partition(None, opening_jobs, folder / "parts", coverage=coverage,
                                             combined=marks, fresh_keys=fresh_keys)
            return proof["executedPartition"]["controlIdentity"]
        return partitioned_opening_controls(folder, opening_jobs, marks, row["args"][1])
    match = re.fullmatch(rf"OPENINGS {role} ([0-9A-F]{{64}})", marks[0]) if len(marks) == 1 else None
    required = {"verified": ["SCALE_OPENING"], "shared": ["ScaleOpenings"],
                "standalone": ["ScaleOpenings", "OpeningDeliveries"]}[role]
    valid_marker = not marks if role == "standalone" else match is not None
    if opening_jobs or not valid_marker or probes != required:
        raise ValueError(f"Missing or invalid {role} opening evidence")
    return match[1] if match else None


def partitioned_opening_controls(folder, jobs, combined, suite):
    """Account for one control witness per actual opening case."""
    controls = []
    for job in jobs:
        if job["suite"] != suite:
            raise ValueError("Wrong opening case owner")
        log = folder / "parts" / job["key"] / "output.log"
        controls.append("OPENINGS verified " + opening_case_proof(log, job))
    if len(set(controls)) != 1 or controls != combined:
        raise ValueError("Opening case controls or recordings differ")
    return controls[0].split()[-1]


def independent_openings(row, root, jobs=None, *, coverage=None, fresh=False):
    if row["status"]:
        return
    if row["args"] == ["suite", "SCALE"]:
        opening_witness(row, root, "standalone", jobs, coverage=coverage, fresh=fresh)
    elif row["args"] == ["suite", "SCALE_OPENING"]:
        opening_witness(row, root, "verified", jobs, coverage=coverage, fresh=fresh)
    elif row["args"] == ["suite", "STANDARD"]:
        from checkout_checks import attach_standard_openings, opening_inventory, record
        if coverage is None:
            coverage = opening_inventory(record(PROJECT / "Tools/checkout_inventory.json"), OPENING_SUITES | {"STANDARD"})
        attach_standard_openings(coverage, root / row["key"] / "output.log")


def joined_openings(results, root, pair, families=None, *, coverage=None, fresh=False):
    """A passing remainder alone never qualifies SCALE, even if it finished first."""
    owner, scale = (results[k] for k in pair)
    families = families or {}
    identity = None if owner["status"] else opening_witness(
        owner, root, "verified", families.get(pair[0]), coverage=coverage, fresh=fresh)
    if scale["status"]:
        return
    if owner["status"]:
        scale.update(status=1, error=f"Opening prerequisite failed: {owner['key']}")
        return
    if identity != opening_witness(scale, root, "shared", families.get(pair[1]), coverage=coverage):
        raise ValueError("SCALE opening controls differ")
    scale["openings"] = dict(owner=owner["key"], log=owner["log"], controls=identity)


def stage_outputs(dll, original):
    # Standard builds embed CallerFilePath for the contention ownership
    # check. Remap only this Stage compile and only to the previous sealed
    # source root. Do not execute binaries supplied with a receipt.
    relative = dll.relative_to(PROJECT)
    root = original.parents[len(relative.parts)-1]
    if original != root / relative or any(c in str(root) + str(PROJECT) for c in ",;=%$\n\r"):
        raise ValueError("Invalid opening source path")
    mapping = [] if root == PROJECT else [f"-p:PathMap={PROJECT}={root}"]
    runner.command(["dotnet", "build", CHECKS, "-c", "Release", "--no-restore", "--disable-build-servers",
                    "-p:NuGetAudit=false", "-t:Rebuild", "-v:q", *mapping],
                   cwd=PROJECT, timeout=300, stdout=sys.stderr).check_returncode()
    return siblings(dll)


def stage_opening_jobs(assembly, env):
    command = ["--suite-jobs", "SCALE_OPENING"]
    jobs = discover_jobs(assembly, ["--purpose", "official", *command], env=env)
    if any(job["resource"] != "managed" or job["openings"] is not True for job in jobs):
        raise ValueError("Stage opening partition contains other work")
    return [dict(job, command=command) for job in jobs]


def opening_case_proof(log, job, recorded=None):
    """Account for each case's declared replay and its retained native-format file."""
    key = job["key"]
    if job["suite"] not in OPENING_SUITES or not opening_survey(job):
        raise ValueError(f"Invalid opening owner or survey for {key}")
    name = key.removeprefix(job["suite"] + ".")
    board = re.escape(job["survey"])
    delivery = re.fullmatch(rf"OpeningDeliveries\.delivery\.{board}\.request-(\d+)\.slot-(\d+)", name)
    opportunity = re.fullmatch(rf"OpeningDeliveries\.opportunity\.{board}\.request-(\d+)\.(walk|journey)", name)
    header = name == f"OpeningDeliveries.opportunity.{job['survey']}.header"
    if key == name or not (delivery or opportunity or header):
        raise ValueError(f"Invalid opening case {key}")
    identity = None
    if delivery:
        draw, slot = delivery.groups()
        identity = f"case:r55/delivery/{job['survey']}/request-{draw}/slot-{slot}"
    elif opportunity:
        draw, kind = opportunity.groups()
        identity = f"case:r55/opportunity/{job['survey']}/request-{draw}/{kind}"

    require_case_log(log)
    lines = log.read_text().splitlines()
    markers = [line for line in lines if line.startswith("OPENINGS ")]
    match = re.fullmatch(r"OPENINGS verified ([A-F0-9]{64})", markers[0]) if len(markers) == 1 else None
    families = [line for line in lines if line == "FAMILY" or line.startswith(("FAMILY ", "FAMILY\t"))]
    outcome = FAMILY_OUTCOME.fullmatch(families[0]) if len(families) == 1 else None
    if not match or not outcome or outcome.groups() != (key, "passed"):
        raise ValueError(f"Missing or invalid opening evidence for {key}")
    occupied = [line for line in lines if line.startswith("OPENING CASE ")]
    declarations = [line for line in lines if line.startswith("RECORDED ")]
    try:
        records, drills = case_histories(log.parent)
    except ValueError as error:
        raise ValueError(f"Missing or changed opening replay for {key}") from error
    if (len(records) != int(not header)
            or drills
            or recorded is not None and declarations != recorded
            or declarations != ([] if header else [f"RECORDED {name} 1 verified, 0 staged"])
            or (bool(occupied) if header else len(occupied) != 1 or not occupied[0].startswith(
                f"OPENING CASE {identity} requested={draw} "))):
        raise ValueError(f"Missing or changed opening replay for {key}")
    return match[1]


def stage_openings(receipt, dll, source):
    """A Stage build may name a complete batch from an equivalent sealed copy."""
    target = str(dll.relative_to(PROJECT))
    before, scope, old = reference_stamp(receipt, target)
    if scope.get("purpose") != "official" or not re.fullmatch("[0-9a-f]{64}", scope.get("releaseSource") or ""):
        raise ValueError("Expected an official opening batch from sealed inputs")
    prior = old["source"]
    # The absolute output directory belongs to the old workspace. All relative
    # compiler inputs, switches, runtime outputs and harness bytes must agree.
    if (dict(prior, profile=dict(prior["profile"], TargetPath=str(dll))) != source
            or old["harness"] != harness()
            or old["catalogue"] != projections.check(PROJECT)[0]):
        raise ValueError("Opening batch does not match this Checks build")
    rows = scope["results"]
    owners = [r for r in rows if r["args"] == ["suite", "SCALE_OPENING"]]
    if len(owners) != 1 or any(r["status"] for r in rows):
        raise ValueError("Expected one successful SCALE_OPENING in a passing batch")
    owner = owners[0]
    supplied = scope.get("families", {}).get(owner["key"])
    if not supplied:
        raise ValueError("Opening batch is missing the compiled Stage case partition")
    outputs = stage_outputs(dll, Path(prior["profile"]["TargetPath"]))
    if old["outputs"] != outputs or inputs() != source:
        raise ValueError("Opening batch does not match this Checks build")
    due = stage_opening_jobs(dll, case_environment())
    if supplied != due:
        raise ValueError("Opening batch differs from the current compiled Stage case partition")
    from checkout_checks import opening_inventory, record
    catalogue = record(PROJECT / "Tools/checkout_inventory.json")
    coverage = opening_inventory(catalogue, OPENING_SUITES | {"STANDARD"})
    if reference(receipt, target, opening_coverage=coverage) != (before, rows):
        raise ValueError("Opening receipt changed during validation")
    proof = coverage["executedPartition"]
    if proof is None:
        raise ValueError("Missing verified Stage opening case membership")
    if (before != digest(receipt) or digest(receipt.parent / "build.json") != scope["build"]
            or siblings(dll) != outputs):
        raise ValueError("Opening receipt or Checks outputs changed during validation")
    print(f"Stage opening evidence {receipt} {before}", flush=True)
    return proof["controlIdentity"], outputs


def freeze(source, target, expected, executable=False):
    """A rebuild in the source tree must never swap code under a running case."""
    if source.is_symlink() or not source.is_file():
        raise ValueError(f"Missing or linked runtime file {source}")
    target.parent.mkdir(parents=True, exist_ok=True)
    shutil.copyfile(source, target)
    target.chmod(0o500 if executable else 0o400)
    if digest(target) != expected:
        raise ValueError(f"Runtime changed during preparation: {source}")


def case_inputs(args):
    return {} if args[0] == "suite" else hashes(paths(args)[1])


def regression_bundle_inputs(row):
    from workspace import SITUATION_CATALOGUE

    selected = {SCENARIO_SOURCE_INDEX, Path(SITUATION_CATALOGUE).relative_to("Crossing").as_posix()}
    return {key: value for key, value in row.get("inputs", {}).items() if key not in selected}


def freeze_inputs(row, folder, copies):
    """Share each read-only match or script once. Preserve original paths for retry."""
    args = row["args"]
    if args[0] in ("suite", "regress"):
        # A regression bundle must retain its actual ownership, permissions,
        # links and adjacent evidence for the CLI's provenance checks.
        row["inputs"] = case_inputs(args)
        return args
    row["inputs"] = {}
    def pin(file):
        if file not in copies:
            # The verifier opens the adjacent reference by name. Preserve
            # siblings and keep identically named files from other roots apart.
            target = folder / fingerprint(str(file.parent)) / file.name
            expected = projections.digest(file)
            freeze(file, target, expected)
            copies[file] = target, expected
        target, expected = copies[file]
        row["inputs"][os.path.relpath(file, PROJECT)] = expected
        return target
    return paths(args, pin)[0]


def automatic(args):
    return args[0] == "regress" and len(args) > 1 and (Path(args[1]) / "managed.json").is_file()


def situation_catalogue(*, runtime=False):
    from workspace import SITUATION_CATALOGUE, situation_catalogue as parse_catalogue, unique

    file = PROJECT / Path(SITUATION_CATALOGUE).relative_to("Crossing")
    require_case_directory(file.parent)
    require_case_file(file)
    catalogue = parse_catalogue(file.read_bytes())
    if not runtime:
        return catalogue
    index = PROJECT / "Tools/checkout_inventory.json"
    require_case_file(index)
    nested = json.loads(index.read_bytes(), object_pairs_hook=unique).get("scenarioNestedRuns", {})
    return nested_situation_bindings(catalogue, nested)


def nested_situation_bindings(catalogue, nested):
    """Project nested runtime dependencies under the real enclosing job ID."""
    def selector(value):
        return isinstance(value, str) and re.fullmatch(r"[A-Za-z0-9][A-Za-z0-9_.-]{0,79}", value)

    def group(values):
        return isinstance(values, list) and all(selector(v) for v in values) and len(values) == len(set(values))

    if not isinstance(nested, dict) or any(
            not selector(key) or "." not in key or not isinstance(row, dict) or row.keys() != {"suites", "cases"}
            or not group(row["suites"]) or any("." in suite for suite in row["suites"])
            or not group(row["cases"]) or any("." not in case for case in row["cases"])
            or not (row["suites"] or row["cases"]) for key, row in nested.items()):
        raise ValueError("Invalid nested scenario runs")

    def recipes(key, active):
        if key in active:
            raise ValueError("Circular nested scenario runs")
        ids = list(catalogue.get(key, ()))
        if key in nested:
            run = nested[key]
            selected = set(run["cases"])
            selected.update(case for case in catalogue.keys() | nested.keys() if case.partition(".")[0] in run["suites"])
            for child in sorted(selected):
                ids.extend(recipes(child, active | {key}))
        return tuple(dict.fromkeys(ids))

    result = dict(catalogue)
    for key in nested:
        if ids := recipes(key, set()):
            result[key] = ids
    return result


def situation_bindings(args, catalogue, fragment=None):
    suites = requested_suites([args])
    if fragment:
        keys = {job["key"] for job in fragment.get("members", [fragment])}
        if keys.isdisjoint(suites):
            return {key: list(ids) for key, ids in catalogue.items() if key in keys}
    if automatic(args):
        case = runner.read(Path(args[1]) / "case.json")
        family = case.get("family")
        if isinstance(family, str):
            key = family if family.startswith(case["suite"] + ".") else case["suite"] + "." + family
            return {key: list(catalogue[key])} if key in catalogue else {}
    return {key: list(ids) for key, ids in catalogue.items() if key.partition(".")[0] in suites}


def situation_files(bindings):
    from workspace import SITUATION_FILES, SITUATIONS

    root = PROJECT / Path(SITUATIONS).relative_to("Crossing")
    for name in sorted({name for ids in bindings.values() for name in ids}):
        directory = root / name
        require_case_directory(directory)
        for leaf in sorted(SITUATION_FILES):
            path = directory / leaf
            require_case_file(path)
            yield path


@lru_cache(maxsize=1)
def _source_bindings(data):
    # One batch can select hundreds of cases. Reuse only the parsed index
    # for identical bytes. Each consumer still checks its actual input files.
    from workspace import unique
    inventory = json.loads(data, object_pairs_hook=unique)
    sources = inventory.get("scenarioInputs")
    if not isinstance(sources, dict):
        raise ValueError("Missing scenario input inventory")
    owners = {key: (key,) for key in sources}
    return sources, nested_situation_bindings(owners, inventory.get("scenarioNestedRuns", {}))


def scenario_source_index():
    index = PROJECT / SCENARIO_SOURCE_INDEX
    require_case_file(index)
    return index.read_bytes()


def scenario_sources(ids=(), *, cases=None, fragment=None, source_index=None, situations=()):
    """Checkout inputs for recorded or survey-authored cases. Never collect neighbours."""
    from workspace import situation_id

    sources, owners = _source_bindings(scenario_source_index() if source_index is None else source_index)
    root = PROJECT / SCENARIO_SOURCES
    if cases is not None:
        # The same case selectors bind playback and its required author
        # material. Other recordings in the checkout remain out of scope.
        groups = situation_bindings(cases, owners, fragment)
        ids = {key for selected in groups.values() for key in selected}
        # RecordedCut reopens the same-named simulator journal and lineage
        # during Load, including when a second selector uses the saved cut.
        # Other author inputs remain scoped to explicit consumers.
        for recipes in situations:
            for recipe in recipes:
                group = sources.get(recipe)
                if (isinstance(group, dict) and group.keys() == {recipe} and
                        group[recipe] in (["original.rcm", "source.json"], ["source.json", "original.rcm"])):
                    ids.add(recipe)
    selected = set()
    for name in sorted(set(ids)):
        groups = sources.get(name, {})
        if not isinstance(groups, dict):
            raise ValueError(f"Invalid scenario inputs for {name}")
        for group, leaves in groups.items():
            if (not situation_id(group) or not isinstance(leaves, list) or not leaves or
                    any(not isinstance(leaf, str) or not re.fullmatch(r"[a-z][a-z0-9-]*\.(?:json|rcm)", leaf)
                        for leaf in leaves) or len(set(leaves)) != len(leaves)):
                raise ValueError(f"Invalid scenario inputs for {name}")
            directory = root / group
            require_case_directory(directory)
            if {path.name for path in directory.iterdir()} != set(leaves):
                raise ValueError(f"Incomplete or unlisted author source for {name}")
            for leaf in leaves:
                path = directory / leaf
                require_case_file(path)
                selected.add(path)
    yield from sorted(selected)


def comparison_inputs(args):
    from workspace import SITUATION_CATALOGUE

    if len(args) != 3 or args[:2] != ["fixture", "compare"]:
        raise ValueError("Expected one registered situation case")
    key = args[2]
    require_scope("local", {key.partition(".")[0]})
    source = PROJECT / Path(SITUATION_CATALOGUE).relative_to("Crossing")
    seal = digest(source)
    catalogue = situation_catalogue()
    if key not in catalogue:
        raise ValueError("Unknown saved situation case")
    selected = {key: catalogue[key]}
    return {source: seal, **{file: digest(file) for file in situation_files(selected)},
            **{file: digest(file) for file in scenario_sources((key, *catalogue[key]))}}


def capture_destination(output, *, resume=False):
    # Raw observations and partial proofs belong to the run, never a
    # sibling source directory. Only the verified installer writes recipes.
    if not output.is_absolute() or output.resolve().is_relative_to(PROJECT.parent):
        raise ValueError("Keep capture output outside the source checkout")
    if output.exists() and resume:
        require_case_directory(output)
    elif output.exists() or output.is_symlink():
        raise ValueError("Use a fresh capture destination")


def capture_case_inputs(key):
    """Bind all exact provisional cuts owned by one ordinary case."""
    from workspace import SITUATION_CATALOGUE

    require_scope("local", {key.partition(".")[0]})
    source = PROJECT / Path(SITUATION_CATALOGUE).relative_to("Crossing")
    seal = digest(source)
    catalogue = situation_catalogue()
    if key not in catalogue or not catalogue[key]:
        raise ValueError("Expected registered provisional situations")
    recipes = tuple(catalogue[key])
    missing, existing = [], []
    for recipe in recipes:
        fixture = source.parent / recipe
        if fixture.is_symlink():
            raise ValueError("A capture must not replace or redraw an existing fixture")
        (existing if fixture.exists() else missing).append(recipe)
    if not missing:
        raise ValueError("A capture must not replace or redraw an existing fixture")
    runtime = {source: seal, **{file: digest(file) for file in scenario_sources((key, *recipes))},
               **{file: digest(file) for file in situation_files({key: existing})}}
    return tuple(missing), runtime


def capture_inputs(args):
    if len(args) != 5 or args[:2] != ["fixture", "capture"] or args[3] != "--output":
        raise ValueError("Expected one registered case and a fresh absolute capture output")
    capture_destination(Path(args[4]))
    return capture_case_inputs(args[2])[1]


def group_union(members):
    union = {}
    for _, runtime in members:
        for path, expected in runtime.items():
            if union.setdefault(path, expected) != expected:
                raise ValueError("Changed shared saved situation input")
    return union


def capture_group_members(keys):
    if (not keys or len(set(key.casefold() for key in keys)) != len(keys)
            or any(not re.fullmatch(r"[A-Za-z0-9][A-Za-z0-9_.-]*", key) for key in keys)):
        raise ValueError("Expected distinct registered saved situation cases")
    recipes, members = {}, []
    for key in keys:
        ids, runtime = capture_case_inputs(key)
        if {name for group in recipes.values() for name in group}.intersection(ids):
            raise ValueError("A capture group must not draw the same provisional recipe twice")
        recipes[key] = ids
        members.append((key, runtime))
    return members, group_union(members), recipes


def capture_group_inputs(args):
    if len(args) < 6 or args[:2] != ["fixture", "capture"] or args[-2] != "--output":
        raise ValueError("Expected registered cases and a fresh absolute capture output")
    output = Path(args[-1])
    capture_destination(output)
    return capture_group_members(args[2:-2]), output


def comparison_group_inputs(args):
    if args[:2] != ["fixture", "compare"] or len(args) < 4 or len(set(args[2:])) != len(args[2:]):
        raise ValueError("Expected distinct registered saved situation cases")
    members = [(key, comparison_inputs(["fixture", "compare", key])) for key in args[2:]]
    return members, group_union(members)


def capture_result(folder, key, *, original):
    """Existing case-owned verified recordings plus actual executable result."""
    log = folder / "output.log"
    require_case_log(log)
    family, recorded, assertions, captures = [], [], [], []
    metrics, outcomes, observations, boundaries = {}, {}, {}, []
    with log.open(errors="replace") as stream:
        for line in stream:
            line = line.rstrip("\r\n")
            if line.startswith("FAMILY "): family.append(line)
            if line.startswith("RECORDED "): recorded.append(line)
            outcome = timing_evidence(line, metrics, outcomes)
            assertion_line(line, observations, assertions, boundaries, outcome)
            if line.startswith("CAPTURED "): captures.append(line)
    if (len(family) != 1 or not re.fullmatch(r"FAMILY " + re.escape(key) + r" passed elapsed_us=\d+", family[0])
            or (original and (len(captures) != 1 or not re.fullmatch(
                r"CAPTURED " + re.escape(key) + r"(?: branches=[1-9]\d* commands=\d+(?: markers=[1-9]\d*)?| branches=0 commands=0 markers=[1-9]\d*)", captures[0])))
            or not original and captures):
        raise ValueError("Missing or substituted passing capture case")
    verify_host_evidence(folder, [])
    histories, drills = case_histories(folder)
    if not histories or drills:
        raise ValueError("Expected verified simulator capture histories")
    result = simulation(folder, False, recorded)
    # Exact multiset, including repeated identical histories; no inference
    # from recorded labels or a final state that could hide missing inputs.
    verified_timing(metrics, outcomes)
    return result, assertion_results(metrics, observations, assertions, boundaries)


def original_opening_index(folder, key):
    """Return same-invocation opening order sealed by the original worker."""
    path = folder / "records/simulator/openings.json"
    declared = []
    log_path = folder / "output.log"
    require_case_log(log_path)
    with log_path.open(errors="replace") as log:
        for line in log:
            if line.startswith("SCENARIO_OPENINGS "):
                declared.append(line.rstrip("\r\n"))
    if not declared and not path.exists() and not path.is_symlink():
        return None
    require_case_directory(path.parent)
    require_case_file(path)
    if declared != [f"SCENARIO_OPENINGS {key} {digest(path).upper()}"]:
        raise ValueError("Changed, repeated or substituted original opening index")
    return path


def preserve_capture(key, recipes, destination, evidence):
    from workspace import SITUATION_FILES, unique

    require_case_directory(destination)
    if {path.name for path in destination.iterdir()} != set(recipes):
        raise ValueError("Invalid capture candidate membership")
    for recipe in recipes:
        fixture = destination / recipe
        require_case_directory(fixture)
        if {path.name for path in fixture.iterdir()} != set(SITUATION_FILES):
            raise ValueError("Invalid capture candidate membership")
        for leaf in SITUATION_FILES:
            require_case_file(fixture / leaf)
        source = json.loads((fixture / "source.json").read_bytes(), object_pairs_hook=unique)
        if (source.get("recipe") != fixture.name or source.get("origin") != "simulator-generated"
                or any(source.get(field) != digest(fixture / leaf).upper()
                       for field, leaf in (("archiveSha256", "original.rcm"),
                                           ("inputsSha256", "inputs.json"),
                                           ("expectedSha256", "expected.json")))):
            raise ValueError("Changed capture candidate provenance")
    result = capture_result(evidence, key, original=True)
    retained = destination / "evidence"
    retained.mkdir(mode=0o700)
    histories, _ = case_histories(evidence)
    traces = evidence / "records/preparation-assertions"
    require_case_directory(traces, optional=True)
    assertions = list(traces.iterdir()) if traces.is_dir() else []
    from workspace import situation_id
    for path in assertions:
        if path.suffix != ".json" or not situation_id(path.stem):
            raise ValueError("Invalid actual preparation assertion trace")
        require_case_file(path)
    openings = original_opening_index(evidence, key)
    if openings is not None:
        histories.append(openings)
    for path in [evidence / "output.log", *histories, *assertions]:
        freeze(path, retained / path.relative_to(evidence), digest(path))
    if capture_result(retained, key, original=True) != result:
        raise ValueError("Captured original full histories changed")


def compare_captured_result(original, restored, key):
    if capture_result(original, key, original=True) != capture_result(restored, key, original=False):
        raise ValueError("Original and restored assertion-bearing recordings differ")


def capture_worker(item):
    """One original case, independently admitted, with only its frozen read inputs."""
    assembly, frozen, key, runtime, recipes, destination, evidence = item
    capture_destination(destination)
    evidence.mkdir(mode=0o700)
    records = evidence / "records"
    records.mkdir(mode=0o700)
    log = evidence / "output.log"
    status = 1
    # The spawn dispatcher keeps each lease environment local to one process.
    # Each child owns its own private project, recorder and native reservation.
    with case_process(records, runtime, frozen_root=frozen) as (project, env):
        env["CROSSING_PREPARATION_ASSERTIONS"] = "1"
        env["CROSSING_INDEX_PREPARATION_OPENINGS"] = "1"
        with isolation.slot("native", submissions.DEFAULT_WAIT, project=project) as lease:
            if not lease or isolation.owned("native", project) != "native":
                raise ValueError("Saved capture worker requires a fresh native reservation")
            lease["scenario"] = fingerprint([key])
            if (lease.get("pressure") or {}).get("degraded") is not False:
                raise RuntimeError("Saved capture workers require full host counters")
            with log.open("xb") as output:
                try:
                    status = invoke(assembly, ["fixture", "capture", key, "--output", str(destination)], False,
                                    project=project, env=env, stdout=output, stderr=subprocess.STDOUT)
                except (OSError,subprocess.SubprocessError) as error:
                    # Keep the failed transport log and independently finish
                    # other workers; no actual FAMILY outcome is invented.
                    output.write(("Capture transport failed: "+str(error)+"\n").encode())
                    status=1
            lease["result"] = status
    if not status:
        try:
            preserve_capture(key, recipes, destination, evidence)
        except (OSError, ValueError, AttributeError) as error:
            print(f"Unqualified capture for {key}: {error}", file=sys.stderr)
            status = 1
    if not status:
        shutil.rmtree(evidence)
        evidence = destination / "evidence"
    return dict(case=key, status=status, candidate=str(destination) if not status else None,
                evidence=str(evidence))


def parallel_capture(members, selected, assembly, frozen, capture):
    capture_destination(capture)
    capture.mkdir(mode=0o700)
    work = capture / "worker-evidence"
    work.mkdir(mode=0o700)
    items = [(assembly, frozen, key, runtime, selected[2][key], capture / key, work / key)
             for key, runtime in members]
    width = min(len(items), submissions.width(None, "native"))
    print(f"CAPTURE_GROUP {len(items)} independent cases width={width}", flush=True)
    failures, seen = 0, set()
    with completion_stream(submissions.completed(capture_worker, items, width)) as completed:
        for index, result in completed:
            if type(index) is not int or not 0 <= index < len(items) or index in seen:
                raise ValueError("Missing or duplicate capture worker result")
            key = items[index][2]
            if result["case"] != key or type(result["status"]) is not int:
                raise ValueError("Substituted capture worker result")
            seen.add(index)
            expected = capture / key / "evidence" if not result["status"] else work / key
            if Path(result["evidence"]) != expected or result["candidate"] != (str(capture / key) if not result["status"] else None):
                raise ValueError("Substituted capture worker output")
            with (expected / "output.log").open(errors="replace") as recorded:
                for line in recorded:
                    print(line, end="", flush=True)
            print("CAPTURE_STATUS " + json.dumps(result, separators=(",", ":")), flush=True)
            failures += bool(result["status"])
    if len(seen) != len(items):
        raise ValueError("Missing independent capture worker result")
    if not any(work.iterdir()):
        work.rmdir()
    return int(failures != 0)



def capture_marker_group_inputs(args):
    from workspace import situation_id, unique
    if len(args)!=5 or args[:2]!=["fixture","capture-marker-group"] or args[3]!="--output":
        raise ValueError("Expected exact marker manifest and fresh absolute output")
    manifest,output=Path(args[2]),Path(args[4])
    if not manifest.is_absolute():raise ValueError("Use an absolute marker manifest")
    require_case_directory(manifest.parent)
    require_case_file(manifest)
    capture_destination(output)
    rows=json.loads(manifest.read_bytes(),object_pairs_hook=unique)
    if not isinstance(rows,dict) or not rows:
        raise ValueError("Expected marker cases and IDs")
    seen_fixed=set();seen_occurrences=set();selected={}
    for key,group in rows.items():
        if isinstance(group,list):group={"fixed":group,"occurrences":[]}
        if not isinstance(group,dict) or set(group)!={"fixed","occurrences"} or any(not isinstance(ids,list) for ids in group.values()):
            raise ValueError("Expected fixed and occurrence marker IDs")
        ids=group["fixed"]+group["occurrences"]
        if (not re.fullmatch(r"[A-Za-z0-9][A-Za-z0-9_.-]*",key) or not ids
                or any(not situation_id(id) for id in ids) or len(set(ids))!=len(ids)
                or seen_fixed.intersection(ids) or seen_occurrences.intersection(group["fixed"])):
            raise ValueError("Invalid or duplicate marker case membership")
        require_scope("local",{key.partition(".")[0]})
        # A source occurrence site may be observed under more than one
        # independently owned original case; concrete fixed IDs remain unique.
        seen_fixed.update(group["fixed"]);seen_occurrences.update(group["occurrences"]);selected[key]=group
        for id in ids:
            for directory in ("Tests/Fixtures/Situations","Tests/Fixtures/Scenarios"):
                path=PROJECT/directory/id
                if path.exists() or path.is_symlink():
                    raise ValueError("A marker capture cannot redraw an existing preparation")
    if len({key.casefold() for key in rows})!=len(rows):
        raise ValueError("Duplicate marker case")
    return manifest,selected,output


def marker_observations(key,group,destination,evidence,status):
    from workspace import unique
    require_case_directory(destination)
    log=evidence/"output.log";require_case_log(log)
    fixed=set(group["fixed"]);occurrences=set(group["occurrences"])
    observations={};cursors={};totals=[];family=[];recorded=[]
    def token(value):
        site,sep,ordinal=value.partition("@")
        return (site in occurrences and bool(re.fullmatch(r"0|[1-9]\d*",ordinal))) if sep else site in fixed|occurrences
    with log.open(errors="replace") as stream:
        for line in stream:
            line=line.rstrip("\r\n")
            if line.startswith("MARKER_STATUS "):
                words=line.split()
                if len(words)!=3 or not token(words[1]) or words[1] in observations or words[2] not in ("accepted","rejected","unreached"):
                    raise ValueError("Invalid or duplicate actual marker status")
                observations[words[1]]=words[2]
            if line.startswith("MARKER_ASSERTION_CURSOR "):
                words=line.split()
                if len(words)!=3 or not token(words[1]) or words[1] in cursors or not re.fullmatch(r"\d+",words[2]):
                    raise ValueError("Invalid or duplicate actual marker assertion cursor")
                cursors[words[1]]=int(words[2])
            if line.startswith("CAPTURE_MARKERS "):
                totals.append(line)
            if line.startswith("FAMILY "):family.append(line)
            if line.startswith("RECORDED "):recorded.append(line)
    counts={name:sum(value==name for value in observations.values()) for name in ("accepted","rejected","unreached")}
    summary=f"CAPTURE_MARKERS {key} observed={counts['accepted']} rejected={counts['rejected']} unreached={counts['unreached']}"
    trace=evidence/"records/preparation-assertions/marker-observation-sequence.json"
    index=destination/"markers.json"
    require_case_file(trace);require_case_file(index)
    trace_bytes,index_bytes=trace.read_bytes(),index.read_bytes()
    summary+=f" index={hashlib.sha256(index_bytes).hexdigest().upper()} assertions={hashlib.sha256(trace_bytes).hexdigest().upper()}"
    match=re.fullmatch(r"FAMILY "+re.escape(key)+r" (passed|failed) elapsed_us=\d+",family[0]) if len(family)==1 else None
    if not fixed<=observations.keys() or totals!=[summary] or match is None:
        raise ValueError("Missing exact original case or marker status, or changed observation evidence")
    for site in occurrences:
        ordinals=sorted(int(key.rsplit("@",1)[1]) for key in observations if key.startswith(site+"@"))
        if site in observations:
            if observations[site]!="unreached" or ordinals:
                raise ValueError("Invalid unreached occurrence marker")
        elif not ordinals or ordinals!=list(range(len(ordinals))):
            raise ValueError("Missing or ambiguous occurrence marker sequence")
    assertions=json.loads(trace_bytes,object_pairs_hook=unique)
    if (not isinstance(assertions,list) or any(not isinstance(row,dict)
            or not all(isinstance(row.get(field),str) and row[field] for field in ("File","Member"))
            or type(row.get("Line")) is not int or row["Line"]<=0 or type(row.get("Passed")) is not bool
            or row["Passed"]!=(row.get("Failure") is None) for row in assertions)
            or set(cursors)!={id for id,outcome in observations.items() if outcome=="accepted"}
            or any(cursor>len(assertions) for cursor in cursors.values())):
        raise ValueError("Invalid original marker assertion sequence or cursor")
    ordinary=match[1]=="failed"
    if ordinary and not status:
        raise ValueError("Original marker case failure was hidden")
    if {path.name for path in destination.iterdir()}!={"markers.json"}:
        raise ValueError("Unexpected marker capture output")
    worlds=json.loads(index_bytes,object_pairs_hook=unique)
    accepted={id for id,outcome in observations.items() if outcome=="accepted"}
    seen=set();archives=set()
    def sha(value):
        return isinstance(value,str) and re.fullmatch(r"[A-F0-9]{64}",value) is not None
    if not isinstance(worlds,list):raise ValueError("Invalid observed world index")
    for world in worlds:
        if (not isinstance(world,dict) or set(world)!={"Archive","ArchiveSha256","Simulation","StateVersion","ScaleRevision","RequestedDraw","Operations","Markers"}
                or not isinstance(world["Archive"],str) or world["Archive"] in archives
                or not re.fullmatch(r"(?:simulator/completed/[A-Za-z0-9_.-]+\.rcm|failed/[A-Za-z0-9_.-]+/(?:related-\d+/)?history\.rcm)",world["Archive"])
                or any(part in (".","..") for part in world["Archive"].split("/"))
                or not sha(world["ArchiveSha256"]) or any(type(world[k]) is not int or world[k]<0 for k in ("Simulation","StateVersion"))
                or not isinstance(world["ScaleRevision"],str) or not world["ScaleRevision"]
                or world["RequestedDraw"] is not None and (type(world["RequestedDraw"]) is not int or world["RequestedDraw"]<0)
                or not isinstance(world["Operations"],list) or not isinstance(world["Markers"],list) or not world["Markers"]):
            raise ValueError("Invalid observed world identity")
        archive=evidence/"records"/world["Archive"]
        require_case_directory(archive.parent);require_case_file(archive)
        if digest(archive).upper()!=world["ArchiveSha256"]:
            raise ValueError("Changed observed history provenance")
        archives.add(world["Archive"])
        for row in world["Markers"]:
            if not isinstance(row,dict) or set(row)!={"Id","Occurrence","Tick","Applied","State","Knowledge","Reports","Outputs","AssertionCursor"}:
                raise ValueError("Invalid raw marker row")
            ordinal=row["Occurrence"]
            if ordinal is None and row["Id"] in fixed:
                marker=row["Id"]
            elif type(ordinal) is int and ordinal>=0 and row["Id"] in occurrences:
                marker=f"{row['Id']}@{ordinal}"
            else:
                raise ValueError("Invalid raw marker occurrence identity")
            if (marker not in accepted or marker in seen
                    or any(type(row[k]) is not int or row[k]<0 for k in ("Tick","Applied","AssertionCursor"))
                    or row["AssertionCursor"]!=cursors[marker] or not sha(row["State"]) or not sha(row["Knowledge"])
                    or not isinstance(row["Reports"],str) or not all(sha(x) for x in row["Reports"].split(","))
                    or not isinstance(row["Outputs"],dict)):
                raise ValueError("Invalid or duplicate raw marker identity")
            seen.add(marker)
    if seen!=accepted:
        raise ValueError("Missing or substituted observed marker membership")
    if not ordinary:
        verify_host_evidence(evidence,[])
        result=simulation(evidence,False,recorded)
        if counts["accepted"] and not result["count"]:
            raise ValueError("Marker observation lacks actual original histories")
    return dict(case=key,status=status,originalRed=ordinary,complete=True,markers=observations,assertionCursors=cursors,assertionCount=len(assertions),
                evidence=str(evidence),candidate=str(destination))


def capture_marker_worker(item):
    assembly,frozen,key,group,runtime,destination,evidence=item
    capture_destination(destination)
    evidence.mkdir(mode=0o700)
    records=evidence/"records";records.mkdir(mode=0o700)
    log=evidence/"output.log"
    with case_process(records,runtime,frozen_root=frozen) as (project,env):
        env["CROSSING_INDEX_PREPARATION_OPENINGS"] = "1"
        with isolation.slot("native",submissions.DEFAULT_WAIT,project=project) as lease:
            if not lease or isolation.owned("native",project)!="native" or (lease.get("pressure") or {}).get("degraded") is not False:
                raise ValueError("Marker capture requires fresh full-counter native reservation")
            lease["scenario"]=fingerprint([key])
            command=["fixture","capture-markers",key,*group["fixed"],*group["occurrences"]]
            if group["occurrences"]:command.extend(["--occurrences",",".join(group["occurrences"])])
            command.extend(["--output",str(destination)])
            with log.open("xb") as output:
                try:
                    status=invoke(assembly,command,False,project=project,env=env,stdout=output,stderr=subprocess.STDOUT)
                except (OSError,subprocess.SubprocessError) as error:
                    output.write(("Marker capture transport failed: "+str(error)+"\n").encode());status=1
            lease["result"]=status
    try:
        return marker_observations(key,group,destination,evidence,status)
    except (OSError,ValueError,KeyError,TypeError) as error:
        # An incomplete observation is not a converted case or a changed
        # gameplay status. Preserve real partial artifacts and run siblings.
        return dict(case=key,status=status or 1,complete=False,reason=str(error),
                    markers={},evidence=str(evidence),candidate=str(destination))


def capture_marker_group(dll,build,manifest,selected,output):
    capture_destination(output)
    output.mkdir(mode=0o700)
    work=output/"worker-evidence";work.mkdir(mode=0o700)
    manifest_sha=digest(manifest)
    with tempfile.TemporaryDirectory(prefix="crossing-marker-group-") as temp:
        frozen=Path(temp).resolve()/"sealed"
        for name,sha in build["outputs"].items():freeze(PROJECT/name,frozen/name,sha)
        assembly=frozen/dll.relative_to(PROJECT)
        names,_=discovery.suites(dll);jobs={}
        for suite in sorted({key.partition(".")[0] for key in selected}):
            jobs.update({row["key"]:row for row in discover_jobs(dll,["--suite-jobs",suite],env=case_environment())})
        members=[]
        for key,ids in selected.items():
            job=jobs.get(key)
            if not job or job["resource"]!="native" or job["openings"]:
                raise ValueError("Expected exact independent local marker case")
            runtime={p:digest(p) for p in runtime_files(["suite",job["suite"]],names,False,job)}
            members.append((key,runtime))
        union=group_union(members)
        for p,sha in union.items():freeze(p,frozen/p.relative_to(PROJECT),sha)
        items=[(assembly,frozen,key,selected[key],runtime,output/key,work/key) for key,runtime in members]
        width=min(len(items),submissions.width(None,"native"));seen=set();failures=0
        print(f"MARKER_GROUP {len(items)} independent cases width={width}",flush=True)
        with completion_stream(submissions.completed(capture_marker_worker,items,width)) as completed:
            for index,row in completed:
                if (type(index) is not int or not 0<=index<len(items) or index in seen or row["case"]!=items[index][2]
                        or row["evidence"]!=str(work/row["case"]) or row["candidate"]!=str(output/row["case"])):
                    raise ValueError("Substituted marker capture worker result")
                seen.add(index)
                with (Path(row["evidence"])/"output.log").open(errors="replace") as stream:
                    for line in stream:print(line,end="",flush=True)
                print("MARKER_CASE_STATUS "+json.dumps(row,separators=(",",":")),flush=True)
                failures+=bool(row["status"] or not row["complete"] or any(x!="accepted" for x in row["markers"].values()))
        with isolation.slot("managed",submissions.DEFAULT_WAIT):
            if (len(seen)!=len(items) or digest(manifest)!=manifest_sha or inputs()!=build["source"] or siblings(dll)!=build["outputs"]
                    or any(digest(p)!=sha or digest(frozen/p.relative_to(PROJECT))!=sha for p,sha in union.items())):
                raise ValueError("Changed marker capture build, manifest or inputs")
        result=int(bool(failures))
        print(f"MARKER_GROUP_SETTLED {len(seen)} status={result}",flush=True)
        return result


def original_capture_case(original, key, catalogue):
    candidate = original / key
    if candidate.is_dir():
        require_case_directory(candidate)
        evidence = candidate / "evidence"
        capture_result(evidence,key,original=True)
        cuts = candidate
        red = False
    else:
        # A failed original must retain the executable failure, never a
        # fresh draw or a guessed successful prefix.
        evidence = original / "worker-evidence" / key
        require_case_directory(evidence)
        log = evidence / "output.log"
        require_case_log(log)
        cuts = None
        family = []
        with log.open(errors="replace") as stream:
            for line in stream:
                if line.startswith("FAMILY "): family.append(line.rstrip())
                if line.startswith("Preserved unqualified capture in "):
                    if cuts is not None: raise ValueError("Ambiguous original failed preparation")
                    cuts = Path(line.strip().removeprefix("Preserved unqualified capture in "))
        if (len(family) != 1 or not re.fullmatch(r"FAMILY " + re.escape(key) + r" failed elapsed_us=\d+",family[0])
                or cuts is None or not cuts.is_relative_to(original / "fixture-captures")):
            raise ValueError("Missing exact original failed preparation")
        require_case_directory(cuts)
        failed = evidence / "records/failed"
        require_case_directory(failed)
        bundles = list(failed.iterdir())
        if len(bundles) != 1:
            raise ValueError("Missing exact original failed case bundle")
        require_case_directory(bundles[0])
        from workspace import unique
        bundle=bundles[0]
        for leaf in ("case.json", "managed.json", "failure.json"):
            require_case_file(bundle/leaf)
        case = json.loads((bundle/"case.json").read_bytes(),object_pairs_hook=unique)
        if f'{case.get("suite")}.{case.get("family")}' != key:
            raise ValueError("Substituted original failed case owner")
        if case.get("matches")==0 and type(case.get("matches")) is int:
            # A failed factory can produce no match or history. Match the
            # production managed-pin hash for the exact zero-match bundle;
            # it can classify an unreached cut, never qualify a fixture.
            if any(cuts.iterdir()) or set(p.name for p in bundle.iterdir())!={"case.json","managed.json","failure.json"}:
                raise ValueError("Unexpected fixture or history in a zero-match failure")
            failure=json.loads((bundle/"failure.json").read_bytes(),object_pairs_hook=unique)
            pin=json.loads((bundle/"managed.json").read_bytes(),object_pairs_hook=unique)
            witness="\n".join(leaf+" "+digest(bundle/leaf).upper() for leaf in ("case.json","failure.json"))
            expected=hashlib.sha256(witness.encode()).hexdigest().upper()
            if (case.get("format")!=2 or case.get("hosts")!=0 or failure.get("name")!=case.get("family")
                    or failure.get("failingTick") is not None or any(case.get(k)!=failure.get(k) for k in ("expected","actual","message"))
                    or pin!={"format":1,"evidence":expected}):
                raise ValueError("Invalid pinned zero-match pre-cut failure")
        else:
            for leaf in ("history.rcm","checkpoint.rcm"):require_case_file(bundle/leaf)
        red = True
    recipes = tuple(sorted(p.name for p in cuts.iterdir() if p.name != "evidence"))
    if (not recipes and not red) or not set(recipes) <= set(catalogue[key]):
        raise ValueError("Missing or substituted original preparation members")
    return recipes, cuts, evidence, red


def observed_assertion_projections(raw,bounds):
    """Slice exact recorded JSON objects, preserving the original serialized bytes."""
    from workspace import unique
    text=raw.decode("utf-8")
    decoder=json.JSONDecoder(object_pairs_hook=unique)
    def whitespace(pos):
        while pos<len(text) and text[pos] in " \r\n\t": pos+=1
        return pos
    pos=whitespace(0)
    if pos==len(text) or text[pos]!="[":raise ValueError("Expected actual assertion array")
    pos=whitespace(pos+1); spans=[]
    while pos<len(text) and text[pos]!="]":
        start=pos
        value,end=decoder.raw_decode(text,pos)
        if not isinstance(value,dict):raise ValueError("Expected actual assertion object")
        spans.append((start,end))
        pos=whitespace(end)
        if pos==len(text) or text[pos] not in ",]":raise ValueError("Invalid actual assertion sequence")
        if text[pos]=="]": break
        pos=whitespace(pos+1)
        if pos==len(text) or text[pos]=="]":raise ValueError("Invalid actual assertion delimiter")
    if pos==len(text) or whitespace(pos+1)!=len(text):raise ValueError("Invalid actual assertion array")
    projected={}
    for recipe,(start,end) in bounds.items():
        if type(start) is not int or type(end) is not int or not 0<=start<end<=len(spans):
            raise ValueError("Invalid actual assertion projection bounds")
        left,right=spans[start][0],spans[end-1][1]
        projected[recipe]=(text[:spans[0][0]]+text[left:right]+text[spans[-1][1]:]).encode("utf-8")
    return projected


def check_observed_cut(marker, world, meta, data, declared, earlier):
    """Two orders in one tick can bracket the assertion being qualified."""
    timeline=data["Timeline"]
    endpoint=(timeline["EndTick"],timeline["Applied"])
    observed=(marker["Tick"],marker["Applied"])
    opening=data["Opening"]
    if (any(type(n) is not int or n<0 for n in endpoint) or
            type(declared["applied"]) is not int or declared["applied"]!=endpoint[1] or
            meta["EndTick"]!=endpoint[0] or opening["CapturedArchiveSha256"]!=meta["archiveSha256"] or
            type(world["RequestedDraw"]) is not int or opening["RequestedDraw"]!=world["RequestedDraw"]):
        raise ValueError("Promoted marker authority or timeline changed")
    if earlier:
        if endpoint==observed or any(a>b for a,b in zip(endpoint,observed)) or data["Outputs"]!={}:
            raise ValueError("Expected a strictly earlier cut without later locals")
    elif (endpoint!=observed or meta["FinalFingerprint"]!=marker["State"] or
          json.dumps(data["Outputs"],sort_keys=True)!=json.dumps(marker["Outputs"],sort_keys=True)):
        raise ValueError("Promoted marker endpoint or live-outs changed")


def observed_qualification_inputs(args):
    """Qualify exact retained marker observations, without inventing a capture result."""
    from workspace import unique,SITUATION_FILES,SITUATION_CATALOGUE
    if len(args)!=5 or args[:2]!=["fixture","qualify-observed"] or args[-2]!="--output":
        raise ValueError("Expected exact observed qualification manifest and output")
    manifest,output=Path(args[2]),Path(args[-1])
    if not manifest.is_absolute():raise ValueError("Use absolute observation manifest")
    require_case_directory(manifest.parent);require_case_file(manifest)
    capture_destination(output,resume=True)
    plan=json.loads(manifest.read_bytes(),object_pairs_hook=unique)
    if not isinstance(plan,list) or not plan:raise ValueError("Expected observation qualification cases")
    rows=[];keys=set();ids=set();projections_by_case={};witnesses={manifest:digest(manifest)}
    catalogue=situation_catalogue()
    source=PROJECT/Path(SITUATION_CATALOGUE).relative_to("Crossing")
    def directory(value):
        p=Path(value)
        if not p.is_absolute():raise ValueError("Use absolute original observation evidence")
        require_case_directory(p);return p
    def pin(p):
        require_case_directory(p.parent);require_case_file(p,nonempty=False)
        witnesses[p]=digest(p);return p
    for row in plan:
        if set(row)!={"case","original","cuts","markerIndex","group","markers"}:
            raise ValueError("Unknown observed qualification plan field")
        key=row["case"];require_scope("local",{key.partition(".")[0]})
        if key not in catalogue or key in keys:raise ValueError("Duplicate or unknown observed owner")
        keys.add(key);original=directory(row["original"]);cuts=directory(row["cuts"])
        capture_result(original,key,original=False)
        log=pin(original/"output.log")
        openings=original_opening_index(original,key)
        if openings is not None:pin(openings)
        trace=pin(original/"records/preparation-assertions/marker-observation-sequence.json")
        assertions=json.loads(trace.read_bytes(),object_pairs_hook=unique)
        actual,drills=case_histories(original)
        if drills or not actual:raise ValueError("Missing actual original histories")
        for p in actual:pin(p)
        # A summary without the original index cannot establish which
        # world, operation or typed locals an assertion slice came from.
        if not isinstance(row["markerIndex"],str):
            raise ValueError("Missing original observation index")
        index=Path(row["markerIndex"])
        if index.name!="markers.json" or not index.is_absolute():
            raise ValueError("Expected the original marker index file")
        pin(index)
        parsed=marker_observations(key,row["group"],index.parent,original,0)
        if parsed["originalRed"]:raise ValueError("Expected actual green original observation")
        worlds=json.loads(index.read_bytes(),object_pairs_hook=unique)
        point_rows={(m["Id"] if m["Occurrence"] is None else f'{m["Id"]}@{m["Occurrence"]}'):(m,w)
                    for w in worlds for m in w["Markers"]}
        marker_cursors=parsed["assertionCursors"]
        recipes=[]
        for item in row["markers"]:
            if set(item)!={"recipe","token","start","end","earlier"}:raise ValueError("Unknown observed marker binding field")
            recipe,token,start,end,earlier=(item[x] for x in ("recipe","token","start","end","earlier"))
            if (recipe in ids or recipe not in catalogue[key] or token not in marker_cursors
                    or type(start) is not int or type(end) is not int or not 0<=start<end<=len(assertions)
                    or type(earlier) is not bool or not earlier and start!=marker_cursors[token]
                    or earlier and start>=marker_cursors[token]):
                raise ValueError("Substituted marker, owner or assertion slice")
            ids.add(recipe);recipes.append(recipe)
            projections_by_case.setdefault(key,{})[recipe]=(start,end)
            original_cut=cuts/recipe
            require_case_directory(original_cut)
            if {p.name for p in original_cut.iterdir()}!=set(SITUATION_FILES):raise ValueError("Incomplete promoted preparation")
            for leaf in SITUATION_FILES:
                source_leaf=pin(original_cut/leaf)
                installed=source.parent/recipe/leaf;require_case_file(installed)
                if digest(source_leaf)!=digest(installed):raise ValueError("Promoted and installed preparation differ")
            meta=json.loads((original_cut/"source.json").read_bytes(),object_pairs_hook=unique)
            if meta["recipe"]!=recipe or meta["archiveSha256"]!=digest(original_cut/"original.rcm").upper():
                raise ValueError("Promoted marker fixture identity changed")
            marker,world=point_rows[token]
            data=json.loads((original_cut/"inputs.json").read_bytes(),object_pairs_hook=unique)
            declared=json.loads((original_cut/"expected.json").read_bytes(),object_pairs_hook=unique)
            check_observed_cut(marker,world,meta,data,declared,earlier)
        if not recipes or set(recipes)!=set(catalogue[key]):raise ValueError("Incomplete exact restored marker owner binding")
        runtime={source:digest(source),**{p:digest(p) for p in situation_files({key:recipes})},
                 **{p:digest(p) for p in scenario_sources((key, *catalogue[key]))}}
        rows.append((key,runtime,recipes,cuts,original,False))
    return rows,output,witnesses,projections_by_case


def qualification_inputs(args):
    if len(args)<6 or args[:2] not in (["fixture","qualify-captured"],["fixture","qualify-retired"]) or args[-2]!="--output":
        raise ValueError("Expected original capture root, registered cases and fresh output")
    original,output=Path(args[2]),Path(args[-1])
    require_case_directory(original)
    if not original.is_absolute(): raise ValueError("Use an absolute original capture root")
    capture_destination(output)
    relocation=None
    if args[1]=="qualify-retired":
        if len(args)<8 or args[3]!="--relocation":
            raise ValueError("Retired direct-restore qualification requires an exact relocation map")
        relocation=Path(args[4])
        if not relocation.is_absolute():
            raise ValueError("Use an absolute relocation map")
        require_case_file(relocation)
    keys=args[5:-2] if relocation else args[3:-2]
    if len({key.casefold() for key in keys})!=len(keys):
        raise ValueError("Expected distinct exact qualification cases")
    rows=qualification_rows(original,keys,situation_catalogue())
    if relocation:
        if any(row[-1] for row in rows):
            raise ValueError("Retired direct-restore qualification requires completed original green members")
        return rows,output,relocation
    return rows,output


def qualification_rows(original,keys,catalogue):
    from workspace import SITUATION_FILES,SITUATION_CATALOGUE
    rows=[]
    for key in keys:
        require_scope("local",{key.partition(".")[0]})
        if key not in catalogue: raise ValueError("Unknown saved situation case")
        recipes,cuts,evidence,red=original_capture_case(original,key,catalogue)
        if not recipes: raise ValueError("No reached original preparation to qualify")
        source=PROJECT/Path(SITUATION_CATALOGUE).relative_to("Crossing")
        available=tuple(id for id in catalogue[key] if (source.parent/id).is_dir())
        if not set(recipes)<=set(available) or not red and len(available)!=len(catalogue[key]):
            raise ValueError("Original and retired preparation membership differs")
        runtime={source:digest(source),**{p:digest(p) for p in situation_files({key:available})},
                 **{p:digest(p) for p in scenario_sources((key, *catalogue[key]))}}
        for id in recipes:
            source_cut=cuts/id
            require_case_directory(source_cut)
            if set(p.name for p in source_cut.iterdir())!=set(SITUATION_FILES):
                raise ValueError("Incomplete original preparation")
            for leaf in SITUATION_FILES:
                require_case_file(source_cut/leaf)
                if digest(source_cut/leaf)!=digest(source.parent/id/leaf):
                    raise ValueError("Original and retired preparation bytes differ")
        rows.append((key,runtime,recipes,cuts,evidence,red))
    return rows


def convert_batch_inputs(args):
    if len(args)<5 or args[:2]!=["fixture","convert-batch"] or args[-2]!="--output":
        raise ValueError("Expected registered cases and a fresh conversion output")
    output=Path(args[-1]);capture_destination(output)
    return capture_group_members(args[2:-2]),output


def convert_batch(dll,build,selected,output):
    """One build, actual original captures, exact installation and ordinary proof."""
    capture_destination(output);output.mkdir(mode=0o700)
    original=output/"original"
    capture_status=compare_situation_group(dll,build,selected,capture=original)
    return finish_captured(dll,build,selected,original,output/"restored",capture_status)


def finish_captured(dll,build,selected,original,restored,capture_status,resume=False):
    """Partition actual retained original outcomes; never repeat an author."""
    from workspace import SITUATION_FILES,SITUATIONS,unique
    capture_destination(restored,resume=resume)
    require_case_directory(original)
    catalogue=situation_catalogue()
    target_root=PROJECT/Path(SITUATIONS).relative_to("Crossing")
    keys=[]; pending=[];blocked=0
    for key,_ in selected[0]:
        try:
            recipes,cuts,evidence,red=original_capture_case(original,key,catalogue)
            missing=set(selected[2][key])
            if resume:
                missing=set(recipes)|{id for id in missing if not (target_root/id).exists()}
            if not set(recipes)<=missing or not red and set(recipes)!=missing:
                raise ValueError("Captured preparation membership differs from exact selection")
            candidates=[]
            for recipe in recipes:
                source=cuts/recipe
                require_case_directory(source)
                if {p.name for p in source.iterdir()}!=set(SITUATION_FILES):
                    raise ValueError("Incomplete captured preparation")
                for leaf in SITUATION_FILES:require_case_file(source/leaf)
                metadata=json.loads((source/"source.json").read_bytes(),object_pairs_hook=unique)
                data=json.loads((source/"inputs.json").read_bytes(),object_pairs_hook=unique)
                if (metadata["recipe"]!=recipe or metadata["origin"]!="simulator-generated"
                        or data["Opening"]["CapturedArchiveSha256"]!=metadata["archiveSha256"]
                        or any(metadata[field]!=digest(source/leaf).upper() for field,leaf in
                               (("archiveSha256","original.rcm"),("inputsSha256","inputs.json"),("expectedSha256","expected.json")))):
                    raise ValueError("Changed captured direct final preparation")
                candidates.append((source,target_root/recipe,{leaf:digest(source/leaf) for leaf in SITUATION_FILES}))
        except (OSError,ValueError,KeyError,TypeError) as error:
            # Case-local capture/transport/unsupported evidence is not a
            # gameplay verdict and must not cancel independently valid cases.
            blocked+=1
            print("CONVERSION_BLOCKED "+json.dumps(dict(case=key,outcome="unsupported-capture",reason=str(error)),separators=(",",":")),flush=True)
            continue
        # A conflicting installed fixture is shared source tamper, not an
        # independent capture error. Resume may reuse exact installed bytes.
        for source,destination,hashes in candidates:
            if destination.exists() or destination.is_symlink():
                if not resume:raise ValueError("A conversion cannot replace an existing preparation")
                require_case_directory(destination)
                for leaf in hashes:require_case_file(destination/leaf)
                if {p.name for p in destination.iterdir()}!=set(hashes) or any(digest(destination/leaf)!=sha for leaf,sha in hashes.items()):
                    raise ValueError("Changed previously installed preparation")
            else:pending.append((source,destination,hashes))
        capture_status |= int(red)
        outcome="reached-red" if red else "reached-green"
        if red and not recipes:
            bundle,=(evidence/"records/failed").iterdir()
            case=json.loads((bundle/"case.json").read_bytes())
            outcome="zero-world-pre-cut-red" if case.get("matches")==0 else "pre-cut-red"
        print("CONVERSION_CAPTURE "+json.dumps(dict(case=key,reached=recipes,unexecuted=sorted(missing-set(recipes)),originalRed=red,outcome=outcome),
              separators=(",",":")),flush=True)
        if recipes:keys.append(key)
    # Only immutable exact companion installation; all candidate checks first.
    for source,destination,hashes in pending:
        destination.mkdir(mode=0o700)
        for leaf,sha in hashes.items():
            shutil.copyfile(source/leaf,destination/leaf)
            if digest(destination/leaf)!=sha:raise ValueError("Captured preparation changed during installation")
    if not keys:
        print("CONVERSION_SETTLED 0 status=1",flush=True)
        return 1
    qualification=qualification_rows(original,keys,catalogue)
    status=qualify_captured_group(dll,build,qualification,restored,resume=resume)
    result=int(bool(capture_status or blocked or status))
    print(f"CONVERSION_SETTLED {len(keys)} status={result}",flush=True)
    return result


def finish_captured_inputs(args):
    if len(args)<6 or args[:2]!=["fixture","finish-captured"] or args[-2]!="--output":
        raise ValueError("Expected original capture root, exact cases and output")
    original,output=Path(args[2]),Path(args[-1])
    require_case_directory(original)
    if not original.is_absolute():raise ValueError("Use an absolute original capture root")
    capture_destination(output,resume=True)
    keys=args[3:-2];catalogue=situation_catalogue()
    if len({key.casefold() for key in keys})!=len(keys) or any(key not in catalogue for key in keys):
        raise ValueError("Expected distinct exact retained conversion cases")
    recipes={}
    for key in keys:
        require_scope("local",{key.partition(".")[0]})
        if {id for ids in recipes.values() for id in ids}.intersection(catalogue[key]):
            raise ValueError("Duplicate retained conversion recipe")
        recipes[key]=catalogue[key]
    selected=([(key,{}) for key in keys],{},recipes)
    return selected,original,output,0,True


def ordinary_evidence(folder):
    require_case_directory(folder)
    result={}
    for path in folder.rglob("*"):
        if path.is_dir():
            require_case_directory(path)
            continue
        if path.parent==folder and (path.name=="canonical.log" or path.name.startswith("canonical.incomplete-")):
            continue
        require_case_file(path,nonempty=False)
        result[str(path.relative_to(folder))]=digest(path)
    return result


@contextmanager
def qualification_index(path,identity):
    # One atomic operational state, shared by independently spawned workers.
    # The lock protects a read-modify-write, never a game execution.
    from workspace import unique
    require_case_directory(path.parent)
    lock_path=path.with_suffix(".lock")
    if lock_path.exists() or lock_path.is_symlink():require_case_file(lock_path,nonempty=False)
    with lock_path.open("a+") as lock:
        fcntl.flock(lock,fcntl.LOCK_EX)
        require_case_file(path)
        state=json.loads(path.read_bytes(),object_pairs_hook=unique)
        if state.get("identity")!=identity or state.get("format")!=1 or not isinstance(state.get("cases"),dict):
            raise ValueError("Changed qualification state authority")
        yield state
        atomic(path,state)


def qualification_worker(item):
    assembly,frozen,key,job,names,runtime,recipes,cuts,original,red,folder,relocation,index,identity,*extra = item
    observed=bool(extra and extra[0])
    log=folder/"output.log";proof=folder/"canonical.log";records=folder/"records"
    with qualification_index(index,identity) as state:
        prior=state["cases"][key]
    if prior.get("ordinaryFiles") is not None:
        if ordinary_evidence(folder)!=prior["ordinaryFiles"]:
            raise ValueError("Changed retained ordinary case evidence")
        status=prior["ordinary"]
        if prior.get("proof") is not None:
            require_case_file(proof,nonempty=False)
            if digest(proof)!=prior["proofSha256"]:
                raise ValueError("Changed retained canonical proof")
            outcome=("equivalent-red" if red else "equivalent-green") if prior["proof"]==0 else "proof-mismatch"
            return dict(case=key,originalRed=red,ordinary=status,proof=prior["proof"],recipes=recipes,evidence=str(folder),resumed=True,outcome=outcome)
    elif folder.exists():
        # An interrupted execution has no authenticated terminal outcome.
        # Preserve it, do not redraw merely to get a cleaner result.
        return dict(case=key,originalRed=red,ordinary=None,proof=None,recipes=recipes,evidence=str(folder),reason="incomplete retained ordinary execution",outcome="unsupported-transport")
    else:
        status=None
        folder.mkdir(mode=0o700);records.mkdir(mode=0o700)
    result=None;reason=None
    with case_process(records,runtime,frozen_root=frozen) as (project,env):
        env["CROSSING_PREPARATION_ASSERTIONS"] = "1"
        with isolation.slot("native",submissions.DEFAULT_WAIT,project=project) as lease:
            if not lease or isolation.owned("native",project)!="native":
                raise ValueError("Qualification worker requires fresh native reservation")
            lease["scenario"]=fingerprint([key])
            if status is None:
                args=["suite",job["suite"]]
                try:
                    execution=env
                    if not red and len(case_histories(original)[0]) > len(recipes):
                        opening_index = original_opening_index(original, key)
                        # The only older evidence with a supported fallback
                        # is a retired singleton with a unique public match.
                        if opening_index is None and not (relocation and len(recipes) == 1):
                            raise ValueError("Missing ordered original openings for partial qualification")
                        execution=dict(env,CROSSING_ORIGINAL_OPENINGS=str(original/"records/simulator/completed"))
                    with log.open("xb") as stream:
                        status=invoke(assembly,args,False,project=project,fragment=job,env=execution,stdout=stream,stderr=subprocess.STDOUT)
                    family_log(log,job,status,digest(log))
                    if status:
                        with log.open(errors="replace") as stream:
                            families=[line.rstrip() for line in stream if line.startswith("FAMILY ")]
                        if len(families)!=1 or not re.fullmatch(r"FAMILY "+re.escape(key)+r" failed elapsed_us=\d+",families[0]):
                            raise ValueError("Missing exact ordinary failure outcome")
                    # Publish actual terminal original/restored execution
                    # immediately, before expensive canonical decoding.
                    files=ordinary_evidence(folder)
                except (OSError,ValueError,subprocess.SubprocessError) as error:
                    reason=str(error);status=None
                if status is not None:
                    with qualification_index(index,identity) as state:
                        state["cases"][key].update(ordinary=status,ordinaryFiles=files)
            if status is not None:
                try:
                    if bool(status)==red:
                        if not red:
                            before,assertions_a=capture_result(original,key,original=not observed)
                            after,assertions_b=capture_result(folder,key,original=False)
                            if assertions_a!=assertions_b:
                                if not observed:
                                    raise ValueError("Original and restored executable assertion membership differs")
                                print(f"QUALIFICATION_CONTROL_LOGS {key} ordinary-green both; unrelated result labels differ; selected member comparator required",flush=True)
                            # The compiled comparator alone knows whether inherited
                            # reference histories may differ. Both actual counts have
                            # already independently matched their recorded declarations.
                            if before["count"]!=after["count"]:
                                print(f"QUALIFICATION_HISTORY_COUNTS {key} original={before['count']} restored={after['count']}",flush=True)
                            command=["fixture","compare-retired" if relocation else "compare-captured",key,str(original/"records/simulator/completed"),
                                     str(records/"simulator/completed"),str(cuts)]
                            if relocation:command.append(str(relocation))
                            command.extend(recipes)
                        elif len(recipes)==1:
                            old_failure,=(original/"records/failed").iterdir()
                            new_failure,=(records/"failed").iterdir()
                            old_case=json.loads((old_failure/"case.json").read_bytes())
                            new_case=json.loads((new_failure/"case.json").read_bytes())
                            aggregate=old_case["matches"]!=1 or new_case["matches"]!=1
                            command=["fixture","compare-aggregate-failure" if aggregate else "compare-failure",key]
                            if aggregate: command.append(recipes[0])
                            command.extend([str(old_failure),str(new_failure),str(cuts/recipes[0]),
                                            str(project/"Tests/Fixtures/Situations"/recipes[0])])
                        else:
                            # Keep actual red evidence for independent member mapping;
                            # never count a partial aggregate as fully equivalent.
                            command=None
                        if command is not None:
                            if proof.exists():
                                # Preserve a prior interrupted proof output; never
                                # overwrite evidence that lacks a completed verdict.
                                require_case_file(proof,nonempty=False)
                                prior=folder/("canonical.incomplete-"+digest(proof)+".log")
                                if prior.exists():
                                    if digest(prior)!=digest(proof):raise ValueError("Changed prior proof output")
                                    proof.unlink()
                                else:proof.rename(prior)
                            with proof.open("xb") as stream:
                                result=invoke(assembly,command,False,project=project,env=env,stdout=stream,stderr=subprocess.STDOUT)
                except (OSError,ValueError,KeyError,TypeError,subprocess.SubprocessError) as error:
                    reason=str(error);result=None
                if result is not None:
                    with qualification_index(index,identity) as state:
                        # No proof can qualify a changed ordinary artifact.
                        if ordinary_evidence(folder)!=state["cases"][key]["ordinaryFiles"]:
                            raise ValueError("Changed ordinary evidence during canonical verification")
                        state["cases"][key].update(proof=result,proofSha256=digest(proof))
            lease["result"]=(status or (result if result is not None else 1))
    outcome=("unsupported-transport" if status is None else "ordinary-outcome-mismatch" if bool(status)!=red else
             ("equivalent-red" if red else "equivalent-green") if result==0 else "proof-incomplete" if result is None else "proof-mismatch")
    return dict(case=key,originalRed=red,ordinary=status,proof=result,recipes=recipes,evidence=str(folder),reason=reason,outcome=outcome)


def qualify_captured_group(dll,build,selected,output,relocation=None,*,resume=False,observed_witnesses=None,observed_projections=None):
    capture_destination(output,resume=resume)
    if not output.exists():
        output.mkdir(mode=0o700)
    with tempfile.TemporaryDirectory(prefix="crossing-qualification-") as temp:
        frozen=Path(temp).resolve()/"sealed"
        for name,sha in build["outputs"].items(): freeze(PROJECT/name,frozen/name,sha)
        assembly=frozen/dll.relative_to(PROJECT)
        names,_=discovery.suites(dll)
        jobs={}
        for suite in sorted({row[0].partition(".")[0] for row in selected}):
            jobs.update({j["key"]:dict(j,command=["--suite-jobs",suite])
                         for j in discover_jobs(dll,["--suite-jobs",suite],env=case_environment())})
        union={}; items=[]; witnesses={}; projected_pins={}
        owned=[root for row in selected for root in (row[3],row[4])]
        for number,(path,sha) in enumerate((observed_witnesses or {}).items()):
            if any(path.is_relative_to(root) for root in owned):continue
            target=frozen/"observation-authority"/str(number)/path.name
            freeze(path,target,sha);witnesses[path]=(target,sha)
        frozen_relocation=None
        if relocation:
            from workspace import unique
            require_case_file(relocation)
            mapping=json.loads(relocation.read_bytes(),object_pairs_hook=unique)
            current=Path(mapping["CurrentSource"])
            previous=Path(mapping["OriginalSource"])
            if (not previous.is_absolute() or current!=PROJECT/"Tests"/mapping["File"]
                    or Path(mapping["File"]).name!=mapping["File"] or previous.name!=mapping["File"]):
                raise ValueError("Relocation must bind the exact compiled test source")
            for field,source in (("OriginalSha256",previous),("CurrentSha256",current)):
                require_case_file(source)
                sha=digest(source)
                if mapping[field]!=sha.upper():
                    raise ValueError("Relocated assertion source changed")
                if source==current and projections.digest(source)!=build["source"]["files"].get(str(source.relative_to(PROJECT))):
                    raise ValueError("Relocation current source differs from compiled source")
                target=frozen/field/source.name
                freeze(source,target,sha);witnesses[source]=(target,sha)
            sha=digest(relocation)
            frozen_relocation=frozen/"relocation-map.json"
            freeze(relocation,frozen_relocation,sha)
            witnesses[relocation]=(frozen_relocation,sha)
        for key,runtime,recipes,cuts,evidence,red in selected:
            if relocation and red:
                raise ValueError("Retired direct-restore qualification requires completed original green members")
            job=jobs[key]
            bindings=situation_catalogue(runtime=True)
            if red:
                bindings[key]=tuple(id for id in bindings[key] if (PROJECT/"Tests/Fixtures/Situations"/id).is_dir())
            required={p:digest(p) for p in runtime_files(["suite",job["suite"]],names,False,job,catalogue=bindings)}
            required.update(runtime)
            for p,sha in required.items():
                if union.setdefault(p,sha)!=sha: raise ValueError("Changed shared qualification input")
            # Freeze small actual evidence once, outside writable game runtime.
            private=frozen/"original-evidence"/key
            for category,source in (("cuts",cuts),("evidence",evidence)):
                for path in source.rglob("*"):
                    if path.is_dir():
                        if path.is_symlink(): raise ValueError("Linked original evidence")
                        continue
                    # A green cut root includes sibling evidence; copy it once.
                    if category=="cuts" and path.is_relative_to(evidence):continue
                    require_case_file(path)
                    target=private/category/path.relative_to(source); sha=digest(path)
                    if path in (observed_witnesses or {}) and observed_witnesses[path]!=sha:
                        raise ValueError("Changed original observation authority")
                    freeze(path,target,sha);witnesses[path]=(target,sha)
            if observed_projections is not None:
                trace=private/"evidence/records/preparation-assertions/marker-observation-sequence.json"
                for recipe,data in observed_assertion_projections(trace.read_bytes(),observed_projections[key]).items():
                    path=trace.with_name(recipe+".json")
                    with path.open("xb") as stream:stream.write(data)
                    path.chmod(0o400);projected_pins[path]=digest(path)
            items.append((assembly,frozen,key,job,names,required,recipes,private/"cuts",private/"evidence",red,output/key,frozen_relocation))
        for p,sha in union.items(): freeze(p,frozen/p.relative_to(PROJECT),sha)
        identity=fingerprint(dict(source=build["source"],outputs=build["outputs"],
            runtime={str(p):sha for p,sha in union.items()},original={str(p):sha for p,(_,sha) in witnesses.items()},
            cases=[dict(key=row[2],recipes=row[6],red=row[9]) for row in items]))
        index=output/"qualification-state.json"
        if index.exists():
            if not resume:raise ValueError("Use a fresh qualification state")
            with qualification_index(index,identity) as state:
                if set(state["cases"])!={row[2] for row in items}:
                    raise ValueError("Changed qualification case set")
        else:
            if any(output.iterdir()):raise ValueError("Missing exact prior qualification state")
            atomic(index,dict(format=1,identity=identity,cases={row[2]:{} for row in items}))
        items=[(*row,index,identity,True) if observed_witnesses else (*row,index,identity) for row in items]
        width=min(len(items),submissions.width(None,"native"))
        outcomes={}
        print(f"QUALIFY_GROUP {len(items)} independent cases width={width}",flush=True)
        with completion_stream(submissions.completed(qualification_worker,items,width)) as completed:
            for index,row in completed:
                if (type(index) is not int or not 0<=index<len(items) or index in outcomes
                        or row["case"]!=items[index][2] or row["evidence"]!=str(output/row["case"])):
                    raise ValueError("Substituted qualification result")
                outcomes[index]=row
                for name in ("output.log","canonical.log"):
                    path=Path(row["evidence"])/name
                    if path.is_file():
                        with path.open(errors="replace") as stream:
                            for line in stream: print(line,end="",flush=True)
                print("QUALIFY_STATUS "+json.dumps(row,separators=(",",":")),flush=True)
        with isolation.slot("managed",submissions.DEFAULT_WAIT):
            if (len(outcomes)!=len(items) or inputs()!=build["source"] or siblings(dll)!=build["outputs"]
                or any(digest(p)!=sha or digest(frozen/p.relative_to(PROJECT))!=sha for p,sha in union.items())
                or any(digest(p)!=sha or digest(target)!=sha for p,(target,sha) in witnesses.items())
                or any(digest(path)!=sha for path,sha in projected_pins.items())):
                raise ValueError("Changed qualification build, inputs or original evidence")
        status=int(any(row["ordinary"] is None or row["ordinary"] or row["proof"]!=0 for row in outcomes.values()))
        print(f"QUALIFY_GROUP_SETTLED {len(outcomes)} status={status}",flush=True)
        return status


def compare_situation_group(dll, build, selected, *, capture=None):
    members, union = selected[:2]
    keys = [key for key, _ in members]
    kind = "capture" if capture is not None else "comparison"
    marker = "CAPTURED" if capture is not None else "EQUIVALENT"
    # One functional reservation, serial fresh child processes. No exclusive
    # measurement and no reusable mutable project, home or recording directory.
    with tempfile.TemporaryDirectory(prefix=f"crossing-{kind}-group-") as temporary:
        root = Path(temporary).resolve()
        frozen = root / "sealed"
        for name, expected in build["outputs"].items():
            freeze(PROJECT / name, frozen / name, expected)
        assembly = frozen / dll.relative_to(PROJECT)
        for path, expected in union.items():
            freeze(path, frozen / path.relative_to(PROJECT), expected)

        def verify_frozen():
            current = (capture_group_members(keys) if capture is not None else
                       comparison_group_inputs(["fixture", "compare", *keys]))
            if (current != selected
                    or any(digest(frozen / path.relative_to(PROJECT)) != expected for path, expected in union.items())
                    or any(digest(frozen / name) != expected for name, expected in build["outputs"].items())
                    or siblings(dll) != build["outputs"]
                    or any(projections.digest(PROJECT / name) != expected for name, expected in build["source"]["files"].items())):
                raise ValueError(f"Saved {kind} group inputs or executable changed")

        if capture is not None:
            try:
                verify_frozen()
                result = parallel_capture(members, selected, assembly, frozen, capture)
            finally:
                verify_frozen()
            with isolation.slot("managed", submissions.DEFAULT_WAIT):
                if inputs() != build["source"] or siblings(dll) != build["outputs"]:
                    raise ValueError(f"Saved {kind} build changed")
            print(f"CAPTURE_GROUP_SETTLED {len(members)} status={result}", flush=True)
            return result

        with isolation.slot("native", submissions.DEFAULT_WAIT, project=root) as lease:
            if not lease or isolation.owned("native", root) != "native":
                raise ValueError(f"Saved {kind} group requires a fresh native reservation")
            lease["scenario"] = fingerprint(keys)
            try:
                for index, (key, runtime) in enumerate(members):
                    evidence = None
                    complete = False
                    try:
                        _check_menu_pressure()
                        evidence = Path(tempfile.mkdtemp(prefix=f"crossing-{kind}-")).resolve()
                        records = evidence / "records"
                        records.mkdir(mode=0o700)
                        log = evidence / "output.log"
                        command = ["fixture", "compare", key]
                        with log.open("xb") as output, case_process(records, runtime, frozen_root=frozen,
                                                                      runtime_parent=root) as (project, env):
                            status = invoke(assembly, command, False, project=project,
                                            env=env, stdout=output, stderr=subprocess.STDOUT)
                        exact = re.compile(marker + r" " + re.escape(key) + r" branches=([1-9]\d*) commands=(\d+)")
                        matches, unexpected = 0, False
                        with log.open(errors="replace") as recorded:
                            for line in recorded:
                                print(line, end="", flush=True)
                                if line.startswith(marker + " "):
                                    if exact.fullmatch(line.rstrip("\r\n")):
                                        matches += 1
                                    else:
                                        unexpected = True
                        complete = not status and matches == 1 and not unexpected
                        if not complete:
                            lease["result"] = status or 1
                            print(f"Comparison group stopped on {key}; {len(members)-index-1} unrun case(s)", file=sys.stderr)
                            return lease["result"]
                    except BaseException:
                        print(f"{kind.title()} group failed to settle {key}; {len(members)-index-1} later unrun case(s)", file=sys.stderr)
                        raise
                    finally:
                        if evidence is not None:
                            if complete:
                                shutil.rmtree(evidence)
                            else:
                                print(f"Preserved {kind} failure in {evidence}", file=sys.stderr)
            finally:
                # Check exact inputs even when a case fails, a pressure check
                # blocks the next child, or execution is interrupted.
                active = sys.exception()
                try:
                    verify_frozen()
                except (OSError, ValueError) as error:
                    if active is None:
                        raise
                    active.add_note(str(error))
            lease["result"] = 0
        with isolation.slot("managed", submissions.DEFAULT_WAIT):
            if inputs() != build["source"] or siblings(dll) != build["outputs"]:
                raise ValueError(f"Saved {kind} build changed")
        return 0


def compare_situation(dll, args, runtime):
    # Never inherit a rotating recorder or let caller cwd select the test.
    kind = "capture" if args[:2] == ["fixture", "capture"] else "comparison"
    evidence = Path(tempfile.mkdtemp(prefix=f"crossing-{kind}-")).resolve()
    complete = False
    try:
        if kind == "capture":
            records = evidence / "records"
            records.mkdir(mode=0o700)
            log = evidence / "output.log"
            with log.open("xb") as output, case_process(records, runtime) as (project, env):
                env["CROSSING_PREPARATION_ASSERTIONS"] = "1"
                env["CROSSING_INDEX_PREPARATION_OPENINGS"] = "1"
                status = invoke(dll, args, False, project=project, env=env, stdout=output, stderr=subprocess.STDOUT)
            with log.open(errors="replace") as stream:
                for line in stream:
                    print(line, end="", flush=True)
            if not status:
                recipe, current = capture_case_inputs(args[2])
                if runtime != current:
                    raise ValueError("Changed capture source inputs")
                preserve_capture(args[2], recipe, Path(args[4]), evidence)
        else:
            with case_process(evidence, runtime) as (project, env):
                status = invoke(dll, args, False, project=project, env=env)
        complete = status == 0
        return status
    finally:
        if complete:
            shutil.rmtree(evidence)
        else:
            print(f"Preserved {kind} failure in {evidence}", file=sys.stderr)


def verify_scout_geology(files, sources):
    # Normal execution must bind the same-history companion. Authoring can
    # consume the original deposit rows while generating new history bindings.
    from workspace import is_digest, unique

    for source in files:
        recipe = source.parent.name
        if source.name != "source.json" or recipe not in ("scout-approach-0", "scout-approach-1"):
            continue
        companion = PROJECT / SCENARIO_SOURCES / recipe / "deposits.json"
        if companion not in sources:
            raise ValueError(f"Missing recorded scout geology for {recipe}")
        metadata = json.loads(source.read_bytes(), object_pairs_hook=unique)
        geology = json.loads(companion.read_bytes(), object_pairs_hook=unique)

        def matches(field, expected):
            value = geology.get(field)
            return (isinstance(value, str) and isinstance(expected, str)
                    and is_digest(expected.lower()) and value.lower() == expected.lower())

        if (not isinstance(metadata, dict) or not isinstance(geology, dict)
                or geology.get("Source") != f"Tests/Fixtures/Situations/{recipe}/original.rcm"
                or not matches("HistorySha256", metadata.get("archiveSha256"))
                or not matches("CheckpointSha256", metadata.get("FinalFingerprint"))
                or not matches("HistorySha256", digest(source.with_name("original.rcm")))):
            raise ValueError(f"Stale recorded scout geology for {recipe}")


def runtime_files(args, names, allow_native, fragment=None, *, catalogue=None, source_index=None):
    """Freeze only the production helper, rule and fixture inputs consumed by this case."""
    suite = args[1] if args[0] == "suite" else None
    bundle = automatic(args)
    if case_uses_host(args, names, fragment) or bundle and allow_native:
        yield HOST
    if suite is not None or bundle:
        if catalogue is None:
            catalogue = situation_catalogue(runtime=True)
        bindings = situation_bindings(args, catalogue, fragment)
        if suite == "SYNTHETIC_INPUT":
            sources = tuple(scenario_sources([suite], source_index=source_index))
        else:
            sources = tuple(scenario_sources(cases=args, fragment=fragment, source_index=source_index,
                                             situations=bindings.values()))
        yield from sources
        files = tuple(situation_files(bindings))
        verify_scout_geology(files, sources)
        yield from files
        # This ordinary control resolves its own member as a qualifying run does.
        if situation_bindings(args, {ORIGINAL_OPENING_CONTROL: ()}, fragment):
            from workspace import SITUATION_CATALOGUE
            yield PROJECT / Path(SITUATION_CATALOGUE).relative_to("Crossing")
    # Leave the private bundle's suite resolution to the original verifier.
    if (suite in names and names[suite]["recording"] in ("ManagedDrill", "NativeDrill")
            or bundle and (PROJECT / FIELD_RULES).exists()):
        yield PROJECT / FIELD_RULES


def case_environment():
    env = {k: v for k, v in os.environ.items() if not k.startswith("CROSSING_") and k != "RIDGE_SEEDS"}
    # Discovery and execution must agree on recorder retention and control values.
    env["CROSSING_RECORD_KEEP"] = "1000"
    return env


def passing_line(line):
    return line.startswith(("PASS ", "PASS\t")) or line.rstrip("\r\n") == "PASS"


HOST_EVIDENCE = "HOST_EVIDENCE"
HOST_ID = r"host-[0-9a-f]{32}"
HOST_SCOPE = r"hosts-[0-9a-f]{32}"
HOST_PHASE = r"(?:completed|failed)"
HOST_DIRECTORY = re.compile(rf"{HOST_SCOPE}(?:/{HOST_ID}(?:/{HOST_PHASE})?)?")
HOST_FILE = re.compile(rf"{HOST_SCOPE}/{HOST_ID}/{HOST_PHASE}/{HOST_ID}\.(?:rcmc?|txt)")
HOST_CHAIN_SCRATCH = re.compile(rf"{HOST_SCOPE}/{HOST_ID}/chains(?:/\.live-[0-9a-f]{{32}}\.rcmc)?")
HOST_DECLARATION = re.compile(rf"{HOST_EVIDENCE} ({HOST_FILE.pattern}) ([A-F0-9]{{64}}) ([1-9][0-9]{{0,18}})\n?")


def verify_host_evidence(folder, declarations):
    """Reconcile the publishing host's evidence against its private worker files."""
    declared = {}
    for line in declarations:
        match = HOST_DECLARATION.fullmatch(line)
        if not match or match[1] in declared:
            raise ValueError("Malformed or duplicate native recording declaration")
        declared[match[1]] = match[2].lower(), int(match[3])

    histories = set()
    for name in declared:
        path = Path(name)
        if path.suffix in (".rcm", ".rcmc"):
            if path.parent.parent in histories:
                raise ValueError("Duplicate native recording for one host")
            histories.add(path.parent.parent)
            if path.parent.name == "failed" and path.with_suffix(".txt").as_posix() not in declared:
                raise ValueError("Missing failed native recording companion")
        elif (path.parent.name != "failed" or not any(
                path.with_suffix(ext).as_posix() in declared for ext in (".rcm", ".rcmc"))):
            raise ValueError("Unexpected native recording companion")

    root = Path(os.path.abspath(folder / "records"))
    actual = {}
    if root.is_symlink() or root.exists() and (root.resolve(strict=True) != root or not root.is_dir()):
        raise CaseEvidenceOwnershipError("Missing or linked native recording root")
    for scope in root.glob("hosts-*"):
        if scope.is_symlink() or not scope.is_dir() or not HOST_DIRECTORY.fullmatch(scope.name):
            raise CaseEvidenceOwnershipError("Invalid native recording scope")
        for entry in scope.rglob("*"):
            name = entry.relative_to(root).as_posix()
            if entry.is_symlink():
                raise CaseEvidenceOwnershipError("Unexpected or linked native recording evidence")
            if HOST_CHAIN_SCRATCH.fullmatch(name):
                # A failed rollover can retain a raw, possibly torn producer
                # file. Only the separately replay-verified publication counts.
                if entry.name == "chains":
                    require_case_directory(entry)
                else:
                    require_case_file(entry, nonempty=False)
                continue
            if entry.is_dir():
                if not HOST_DIRECTORY.fullmatch(name):
                    raise ValueError("Unexpected native recording directory")
                continue
            if name not in declared:
                raise ValueError("Undeclared native recording evidence")
            info = entry.stat(follow_symlinks=False)
            if not stat.S_ISREG(info.st_mode) or info.st_nlink != 1:
                raise CaseEvidenceOwnershipError("Substituted native recording evidence")
            actual[name] = (entry, info.st_size)
    if actual.keys() != declared.keys():
        raise ValueError("Missing native recording evidence")
    for name, (path, size) in actual.items():
        expected, expected_size = declared[name]
        if size != expected_size or digest(path) != expected:
            raise ValueError("Changed native recording evidence")
    return {path: declared[name][0] for name, (path, _) in actual.items()}


def family_host_evidence(folder, job, declarations, status=0):
    files = verify_host_evidence(folder, declarations)
    if job.get("privateHost") is True:
        required = job.get("hostEvidence")
        if type(required) is not bool:
            raise ValueError("Missing compiled private-host evidence requirement")
        if (not status and required and not any(
                path.parent.name == "completed" and path.suffix in (".rcm", ".rcmc") for path in files)
                or not required and files):
            raise ValueError("Missing or unexpected private-host family evidence")
        if not status and job.get("suite") == "RIDGE_FOCUS":
            counts = focused_sessions(runner.read(PROJECT / SCENARIO_SOURCE_INDEX))
            count = counts.get(job["key"].removeprefix("RIDGE_FOCUS."), 0)
            if (required != bool(count) or len(files) != count or len(set(files.values())) != count or
                    any(p.parent.name != "completed" or p.suffix not in (".rcm", ".rcmc") for p in files)):
                raise ValueError("Missing or unexpected focused host session")
        if not status and job.get("suite") == "FRONTIER":
            # Two distinct host roots are required, one fogged and one open.
            paired = job["key"] == "FRONTIER.NetworkChecks.Frontier"
            if (required != paired or len(files) != (2 if paired else 0)
                    or any(path.parent.name != "completed" for path in files)):
                raise ValueError("Missing or unexpected Frontier host pair")
    return files


PRIMARY_FAILURE = "SCENARIO_PRIMARY_FAILURE "
PRIMARY_FAILURE_LIMIT = 8192
FATAL_MARKERS = ("FAILED", "FAIL ", "Unhandled", "Scenario failed.", PRIMARY_FAILURE)


def primary_failure(line, owner, key):
    """Only surface the failing invocation's bounded diagnostic. The exit remains authoritative."""
    from workspace import unique
    if len(line) > PRIMARY_FAILURE_LIMIT:
        return None
    try:
        row = json.loads(line[len(PRIMARY_FAILURE):], object_pairs_hook=unique)
        if (not isinstance(row, dict) or row.keys() !=
                {"schema", "suite", "family", "reason", "assertion", "failingTick", "message"}
                or type(row["schema"]) is not int or row["schema"] != 2 or row["suite"] != owner
                or row["family"] != (key.removeprefix(owner + ".") if key != owner else None)
                or not isinstance(row["reason"], str) or not re.fullmatch(r"[A-Za-z0-9_]{1,96}", row["reason"])):
            return None
        for field in ("assertion", "message"):
            value = row[field]
            if value is not None and (not isinstance(value, str) or not value.strip()
                                      or len(value) > 240 or not value.isprintable()
                                      or "/" in value or "\\" in value):
                return None
        tick = row["failingTick"]
        if tick is not None and (type(tick) is not int or not 0 <= tick < 1 << 31):
            return None
        return {field: row[field] for field in ("reason", "assertion", "failingTick", "message")}
    except (ValueError, RecursionError):
        return None


TIMING_MARKER = "SCENARIO_TIMING"
TIMING_PHASES = ("SetupUs", "LiveUs", "VerifyUs")
TIMING_COUNTS = ("SetupTicks", "LiveTicks", "HeldSteps", "ActorRows", "AcceptedOrders", "RejectedOrders")
SPAN_MARKER = "SCENARIO_SPAN"
SPAN_TOTALS = ("LiveUs", *TIMING_COUNTS[1:])
SPAN_FIELDS = {"Schema", "CaseId", "Name", *SPAN_TOTALS}
TIMING_FIELDS = {"SpanCount", "Schema", "CaseId", "Passed", "Complete", "Reason", "WallUs", *TIMING_PHASES, *TIMING_COUNTS}
TIMING_GAPS = {
    "concurrent-or-async-work", "multiple-or-nested-gameplay-boundaries", "fixture-edit-during-gameplay",
    "unattributed-live-step", "unattributed-live-order", "no-gameplay-boundary", "unattributed-live-work",
    "no-measurable-live-ticks",
}
FAMILY_OUTCOME = re.compile(r"FAMILY ([A-Za-z0-9][A-Za-z0-9_.-]{0,79}) (passed|failed) elapsed_us=[0-9]+")


def timing_evidence(line, metrics, outcomes):
    if line.startswith("FAMILY "):
        match = FAMILY_OUTCOME.fullmatch(line.rstrip("\r\n"))
        if match:
            key, outcome = match.groups()
            outcomes.setdefault(key, []).append(outcome == "passed")
        return match
    if line.startswith(SPAN_MARKER):
        from workspace import unique
        try:
            if not line.startswith(SPAN_MARKER + " ") or len(line) > 2048:
                raise ValueError("Invalid span marker")
            span = json.loads(line[len(SPAN_MARKER) + 1:], object_pairs_hook=unique)
            if (not isinstance(span, dict) or span.keys() != SPAN_FIELDS
                    or type(span["Schema"]) is not int or span["Schema"] != 1
                    or not isinstance(span["CaseId"], str) or not isinstance(span["Name"], str)
                    or not re.fullmatch(r"[ -~]{1,128}", span["Name"]) or not span["Name"].strip()
                    or any(type(span[k]) is not int or not 0 <= span[k] < 1 << 63 for k in SPAN_TOTALS)):
                raise ValueError("Invalid span fields")
            parent = metrics.get(span["CaseId"].casefold())
            if (not parent or not parent["Complete"] or parent["CaseId"] != span["CaseId"]
                    or outcomes.get(span["CaseId"]) or len(parent.get("Spans", ())) >= parent["SpanCount"]):
                raise ValueError("Orphan or late gameplay span")
            # Append only observed records. Never preallocate from a reported count.
            parent.setdefault("Spans", []).append({k: span[k] for k in ("Name", *SPAN_TOTALS)})
        except (ValueError, RecursionError) as error:
            raise ValueError("Malformed scenario timing span") from error
        return
    if not line.startswith(TIMING_MARKER):
        return
    from workspace import unique

    try:
        if not line.startswith(TIMING_MARKER + " ") or len(line) > 2048:
            raise ValueError("Invalid marker")
        row = json.loads(line[len(TIMING_MARKER) + 1:], object_pairs_hook=unique)
        if (not isinstance(row, dict) or row.keys() != TIMING_FIELDS
                or type(row["Schema"]) is not int or row["Schema"] != 2
                or type(row["SpanCount"]) is not int or not 0 <= row["SpanCount"] < 1 << 31
                or row["SpanCount"] and not row["Complete"]
                or not isinstance(row["CaseId"], str)
                or not re.fullmatch(r"[A-Za-z0-9][A-Za-z0-9_.-]{0,79}", row["CaseId"])
                or type(row["Passed"]) is not bool or type(row["Complete"]) is not bool
                or any(type(row[k]) is not int or not 0 <= row[k] < 1 << 63
                       for k in ("WallUs", *TIMING_PHASES, *TIMING_COUNTS))
                or row["LiveTicks"] >= 1 << 31):
            raise ValueError("Invalid timing fields")
        phases = sum(row[k] for k in TIMING_PHASES)
        reason = row["Reason"]
        if (not phases <= row["WallUs"] <= phases + 2  # Each phase is independently rounded down.
                or row["Complete"] and (not row["Passed"] or reason is not None or not row["LiveTicks"] or not row["LiveUs"])
                or not row["Complete"] and (not isinstance(reason, str) or not
                    (reason in TIMING_GAPS if row["Passed"] else reason == "case-failed"))):
            raise ValueError("Invalid timing outcome")
    except (ValueError, RecursionError) as error:
        raise ValueError("Malformed scenario timing evidence") from error
    key = row["CaseId"]
    if key.casefold() in metrics:
        raise ValueError("Duplicate scenario timing evidence")
    metrics[key.casefold()] = row


def verified_timing(metrics, outcomes, direct=()):
    for row in metrics.values():
        spans = row.get("Spans", ())
        if (len(spans) != row["SpanCount"] or len({s["Name"] for s in spans}) != len(spans)
                or spans and any(sum(s[k] for s in spans) != row[k] for k in SPAN_TOTALS)):
            raise ValueError("Missing, repeated or inconsistent scenario timing span")
    if any((row["Passed"] is not True or row["CaseId"] in outcomes)
           if row["CaseId"] in direct else outcomes.get(row["CaseId"]) != [row["Passed"]]
           for row in metrics.values()):
        raise ValueError("Scenario timing does not match its executable case result")
    return {"caseMetrics": list(metrics.values())} if metrics else {}


def same_timing(record, evidence):
    return ("caseMetrics" in record) == ("caseMetrics" in evidence) and (
        "caseMetrics" not in evidence or fingerprint(record["caseMetrics"]) == fingerprint(evidence["caseMetrics"]))


OBSERVATION_MARKER = "SCENARIO_OBSERVATION"


def observe_line(line, observations):
    if not line.startswith(OBSERVATION_MARKER):
        return
    from workspace import unique
    try:
        if not line.startswith(OBSERVATION_MARKER + " ") or len(line) > 8192 or "\ufffd" in line:
            raise ValueError("Invalid observation marker")
        row = json.loads(line[len(OBSERVATION_MARKER) + 1:], object_pairs_hook=unique)
        if (not isinstance(row, dict) or row.keys() != {"Schema", "CaseId", "Name", "Facts"}
                or type(row["Schema"]) is not int or row["Schema"] != 1
                or not isinstance(row["CaseId"], str) or not re.fullmatch(r"[A-Za-z0-9][A-Za-z0-9_.-]{0,79}", row["CaseId"])
                or not isinstance(row["Name"], str) or not re.fullmatch(r"[A-Za-z0-9][A-Za-z0-9_./-]{0,127}", row["Name"])
                or not isinstance(row["Facts"], dict) or not row["Facts"]):
            raise ValueError("Invalid observation fields")
        # Reject NaN, infinities and invalid Unicode even in an array of measurements.
        json.dumps(row["Facts"], allow_nan=False, ensure_ascii=False).encode()
        key = row["CaseId"], row["Name"]
        if key in observations:
            raise ValueError("Duplicate case observation")
        observations[key] = row["Facts"]
    except (ValueError, RecursionError) as error:
        raise ValueError("Invalid scenario observation") from error


def direct_owners(catalogue):
    """Use the existing checkout declarations for nonpartitioned local cases."""
    owners = {}
    for root, provider, owner, _, admission, _ in catalogue["managedRoutes"]:
        if (provider in RECORDED_CASE_SUITES or provider in OPENING_SUITES
                or provider in ("ACTION_QUERY", "SHARED_ROUTE", "RECORDED_PAIR")
                or admission not in catalogue["scope"]["portable"]):
            continue
        if root == f"case:public/{provider}/{owner}" or provider.startswith("CONTENTION_"):
            names = owners.setdefault(provider, [])
            if owner in names:
                raise ValueError(f"Duplicate direct declaration for {provider}")
            names.append(owner)
    return owners


@lru_cache(maxsize=1)
def direct_catalogue(source):
    from workspace import unique
    return direct_owners(json.loads(source, object_pairs_hook=unique))


def current_direct_owners():
    path = PROJECT / SCENARIO_SOURCE_INDEX
    require_case_file(path)
    return direct_catalogue(path.read_bytes())


def family_result_contracts():
    """Return typed selectors, delegate naming and local ticket admission."""
    from feature_evidence import DRILL_CASES, LAYOUT_CASES

    return {
        "LAYOUT": (LAYOUT_CASES, "{family}.Run", True),
        "DRILL": (DRILL_CASES, "DrillScenarios.{method}", False),
    }


def require_direct_result(args, claims):
    if len(args) > 1 and args[0] == "suite" and args[1] in current_direct_owners() and args[1] not in claims:
        raise ValueError(f"Missing returned suite assertion for {args[1]}")


def require_family_results(suite, expected, claims, outcomes, timing):
    passed = {case: [True] for case in expected}
    metrics = timing.get("caseMetrics", ())
    if (set(claims) != passed.keys() or outcomes != passed or len(metrics) != len(passed)
            or {row["CaseId"] for row in metrics if row["Passed"] is True} != passed.keys()):
        raise ValueError(f"Missing, failed, duplicate or substituted {suite} family result")


def partitioned_opening_result(case):
    suite, _, name = case.partition(".")
    return suite in OPENING_SUITES and name.startswith(("OpeningDeliveries.delivery.",
                                                        "OpeningDeliveries.opportunity."))


def assertion_results(metrics, observations, diagnostics, boundaries, claims=None, *,
                      failed_family=None):
    from feature_evidence import observed_case, verify_observations
    # Compare typed facts only for owners with reconciled assertion sets.
    # Preserve every unrelated witness in mixed, reordered or resumed suites.
    results, seen = [], set()
    if failed_family is not None:
        if (any(owner != failed_family for owner, _ in observations)
                or any(owner != failed_family for owner, _, _ in boundaries)):
            raise ValueError("Substituted scenario observation")
        if observations and not boundaries:
            # A failed worker can emit observations before its terminal result.
            # Preserve the log without counting any of its partial assertions.
            return []
    first = 0
    for case, passed, through in boundaries:
        if observed_case(case):
            metric = metrics.get(case.casefold())
            if not metric or metric["CaseId"] != case:
                raise ValueError("Missing check family timing and assertion identity")
            seen.add(case)
            if metric["Passed"]:
                facts = [(name, data) for (owner, name), data in observations.items() if owner == case]
                claim = verify_observations(case, facts, metric)
                if claims is not None:
                    claims[case] = claim
                results.append(fingerprint((case, facts)))
        elif partitioned_opening_result(case):
            # Opening authority, histories and the ticket are checked separately.
            # This result comes from the completed executable family.
            if passed:
                results.append(fingerprint((case, passed)))
        else:
            results.extend(diagnostics[first:through])
        first = through
    pending = {owner for owner, _ in observations if owner not in seen}
    if pending:
        from feature_evidence import verify_direct_outcomes
        if len(pending) != 1:
            raise ValueError("Substituted scenario observation")
        provider, = pending
        facts = [(name, data) for (owner, name), data in observations.items() if owner == provider]
        owners = current_direct_owners().get(provider)
        if not owners:
            raise ValueError("Substituted scenario observation")
        claim = verify_direct_outcomes(provider, owners, facts, metrics.get(provider.casefold()))
        if claims is not None:
            claims[provider] = claim
        results.append(fingerprint((provider, facts)))
    elif not boundaries or not (observed_case(boundaries[-1][0]) or partitioned_opening_result(boundaries[-1][0])):
        # Legacy paths still use prose witnesses. Once the final family
        # has a typed result, trailing prose has no assertion owner.
        results.extend(diagnostics[first:])
    return results


def assertion_line(line, observations, diagnostics, boundaries, outcome):
    observe_line(line, observations)
    if passing_line(line):
        diagnostics.append(line.rstrip("\r\n"))
    elif outcome:
        boundaries.append((outcome[1], outcome[2] == "passed", len(diagnostics)))


def case_log(path, *, copy_to=None, assertions=None, hosts=None, claims=None, suite=None,
             check_recordings=True, failed_family=None, failed_direct=None):
    """Read assertion evidence and its byte identity together."""
    require_case_log(path)
    family_contract = family_result_contracts().get(suite) if suite else None
    validated = {} if claims is None else claims
    checksum = hashlib.sha256()
    prose, observations, boundaries, recorded, errors, tail = [], {}, [], [], [], []
    metrics, outcomes = {}, {}
    with path.open("rb") as stream:
        for raw in stream:
            checksum.update(raw)
            if copy_to is not None:
                copy_to.write(raw)
            for line in raw.decode(errors="replace").replace("\r\n", "\n").split("\r"):
                outcome = timing_evidence(line, metrics, outcomes)
                assertion_line(line, observations, prose, boundaries, outcome)
                if line.startswith("RECORDED "):
                    recorded.append(line.strip())
                if hosts is not None and line.startswith(HOST_EVIDENCE):
                    hosts.append(line)
                if line.startswith(PRIMARY_FAILURE):
                    errors.append(line.rstrip("\r\n")[:PRIMARY_FAILURE_LIMIT + 1])
                elif line.startswith(FATAL_MARKERS + ("ERROR", "Expected")):
                    errors.append(line.strip()[:320])
                if line.strip():
                    tail = (tail + [line.strip()[:320]])[-3:]
    marker = next((line for line in errors if line.startswith(PRIMARY_FAILURE)), None)
    if (failed_direct and marker and not boundaries and (failed_direct, "case-complete") not in observations
            and failed_direct in current_direct_owners() and primary_failure(marker, failed_direct, failed_direct)):
        # An owning suite can fail after some observations and before its
        # terminal verdict. Retain the log without crediting that prefix.
        if (any(owner != failed_direct for owner, _ in observations)
                or any(row["CaseId"] != failed_direct for row in metrics.values())):
            raise ValueError("Substituted scenario observation")
        results, timing = [], {}
    else:
        results = assertion_results(metrics, observations, prose, boundaries, validated,
                                    failed_family=failed_family)
        from feature_evidence import CONTROL_SPANS, DIRECT_CONTROLS
        direct = {key for key, claim in validated.items()
                  if isinstance(claim, tuple) and key in DIRECT_CONTROLS and CONTROL_SPANS[DIRECT_CONTROLS[key]]}
        timing = verified_timing(metrics, outcomes, direct)
    if family_contract:
        require_family_results(suite, family_contract[0], validated, outcomes, timing)
    if (check_recordings and not any(line.startswith(FATAL_MARKERS) for line in errors)
            and all(all(v) for v in outcomes.values())):
        from feature_evidence import DRILL_LINK_CASES

        drill_owners = [
            *((owner, False) for owner in ("DRILL.Managed", "DRILL_MANAGED") if owner in validated),
            *((owner, True) for owner in DRILL_LINK_CASES if owner in validated),
        ]
        if drill_owners:
            verify_drill_recordings(path.parent, observations, drill_owners, metrics)
    if assertions is not None:
        assertions.extend(results)
    return dict(log=checksum.hexdigest(), pass_lines=len(results), recorded=recorded, **timing), errors, tail


def check_case_log(path, result, *, copy_to=None, assertions=None, hosts=None,
                   failed_family=None):
    args = result.get("args", ())
    claims = {}
    failed = bool(result.get("status"))
    direct = "ticket" not in result and "tickets" not in result
    suite = args[1] if direct and len(args) > 1 and args[0] == "suite" else None
    evidence, errors, _ = case_log(path, copy_to=copy_to, assertions=assertions, hosts=hosts, claims=claims,
                                   suite=None if failed else suite, check_recordings=not failed,
                                   failed_family=failed_family, failed_direct=suite if failed else None)
    if direct and not failed:
        require_direct_result(args, claims)
    if not result.get("status") and any(line.startswith(FATAL_MARKERS) for line in errors):
        raise ValueError(f"Failure marker in passing case output for {path.parent.name}")
    if not same_timing(result, evidence) or any(result.get(key) != value for key, value in evidence.items()):
        raise ValueError(f"Changed case log or assertion evidence for {path.parent.name}")


def verify_case_evidence(folder, row, jobs=None):
    if type(row.get("status")) is not int or type(row.get("pass_lines")) is not int:
        raise ValueError("Invalid case status or assertion count")
    if "slotWaitExpired" in row:
        family = "tickets" in row
        if (row["status"] != 1 or "wallTimeout" in row
                or not isolation.valid_wait_expired(row["slotWaitExpired"], resource=None if family else "native")
                or not family and (row["pass_lines"] or row.get("recorded") or "caseMetrics" in row)):
            raise ValueError("Invalid or passing slot wait expiry")
    hosts = []
    log = folder / "output.log"
    if row["status"] and jobs:
        # The individual workers own their log boundaries, including an
        # interrupted worker with no final marker. Verify those in verify_families.
        require_case_log(log)
        if digest(log) != row["log"]:
            raise ValueError("Changed check family log")
    else:
        check_case_log(log, row, hosts=hosts)
    if "tickets" not in row and (not row["status"] or "simulation" in row or "outcome" in row):
        verify_host_evidence(folder, hosts)
    command = row["args"][0]
    if command == "suite" and not row["status"] and (not row["pass_lines"] or "simulation" not in row):
        raise ValueError("Missing passing assertions or simulated histories")
    if "simulation" in row and (type(row.get("native")) is not bool
                                or not same_simulation(row["simulation"], simulation(folder, row["native"], row["recorded"]))):
        raise ValueError(f"Changed simulated histories for {folder.name}")
    if not row["status"] and command in ("replay", "verify", "record", "fork"):
        if row.get("outcome") != row["log"]:
            raise ValueError("Missing or changed recording outcome")
        if command in ("record", "fork") and row.get("recordingOutputs") != recording_outputs(folder, row["args"]):
            raise ValueError("Missing or changed recording output")


def recording_outputs(folder, args):
    require_case_directory(folder)
    names = ["history.rcm"]
    if args[0] == "record" and any(option in args for option in
                                   ("--movement-roster", "--active-roster", "--renewal-roster", "--combined-roster")):
        names.append("history.rcm.json")
    files = {}
    for name in names:
        path = folder / name
        require_case_file(path)
        files[name] = digest(path)
    return files


def verify_settled_case(folder, jobs, row):
    """Recheck the owned evidence for a previously accepted case."""
    verify_case_evidence(folder, row, jobs)
    verify_families(folder, jobs, row)


class CaseCompletion(NamedTuple):
    status: int
    native: bool
    row: dict


class CaseEvidenceRejection(NamedTuple):
    key: str
    reason: str


RAW_FAMILY_LOG = object()


class OpeningCompletion(NamedTuple):
    status: int
    cases: tuple
    interrupted: dict | None = None


def checked_completion(completion):
    """Bind the report to the outcome observed by the worker."""
    if (not isinstance(completion, CaseCompletion) or type(completion.status) is not int
            or type(completion.native) is not bool or not isinstance(completion.row, dict)
            or type(completion.row.get("status")) is not int or completion.row["status"] != completion.status
            or completion.row.get("native") is not completion.native):
        raise ValueError("Missing or changed worker exit status or native activation")
    return completion.row


def last_case_state(records):
    """Read the current invocation's last committed diagnostic, once."""
    from workspace import unique

    path = records / "recent.json"
    numbers = ("Tick", "Winner", "ActiveMask", "ConfigRevision")
    try:
        require_case_directory(records)
        require_case_file(path)
        with path.open("rb") as stream:
            raw = stream.read(65537)
        if len(raw) > 65536:
            return None
        row = json.loads(raw, object_pairs_hook=unique)
        if (type(row.get("schema")) is not int or row["schema"] != 1 or type(row["Paused"]) is not bool
                or any(type(row[key]) is not int for key in numbers) or row["Tick"] < 0
                or not isinstance(row["seats"], list)):
            return None
        events = []
        for seat in row["seats"]:
            if (type(seat["seat"]) is not int or seat["seat"] < 0
                    or not isinstance(seat["events"], list) or len(seat["events"]) > 16):
                return None
            for event in seat["events"]:
                if (any(type(event[key]) is not int or event[key] < 0 for key in ("Serial", "Tick"))
                        or event["Tick"] > row["Tick"] or any(not re.fullmatch(r"[A-Za-z][A-Za-z0-9]{0,63}", event[key])
                                                            for key in ("Phase", "Outcome"))):
                    return None
                events.append(dict(seat=seat["seat"], **{key: event[key] for key in ("Serial", "Tick", "Phase", "Outcome")}))
        return dict(state={key: row[key] for key in (*numbers, "Paused")}, events=events)
    except (AttributeError, KeyError, OSError, RecursionError, TypeError, ValueError):
        return None


def case_update(row, state, evidence, *, case=None, coverage=None, first_failure=None):
    """Publish progress from this invocation without publishing a verdict."""
    args = row["args"]
    data = dict(case=case or row["key"], owner=args[1] if args[0] == "suite" else args[0], state=state,
                evidence=str(evidence) if evidence is not None else None)
    if type(row.get("seconds")) in (int, float) and math.isfinite(row["seconds"]):
        data["elapsedSeconds"] = round(row["seconds"], 4)
    if "status" in row and state not in ("reused", "awaiting-opening"):
        data["status"] = row["status"]
    if "pass_lines" in row:
        data["assertionsObserved"] = row["pass_lines"]
    if coverage is not None:
        data["coverage"] = coverage
    if first_failure is not None:
        data["firstFailure"] = first_failure
    for key in ("changedDependency", "lastKnown", "primaryFailure", "diagnosticCase", "hostEvidenceInvalid",
                "slotWaitExpired", "caseEvidenceRejection"):
        if key in row:
            data[key] = row[key]
    if (data.get("lastKnown") is not None and evidence is not None and Path(evidence).name == "output.log"
            and data.get("diagnosticCase", data["case"]) == data["case"]):
        data["recentEvidence"] = str(Path(evidence).parent / "records" / "recent.json")
    print("SCENARIO_STATUS " + json.dumps(data, separators=(",", ":")), flush=True)


def changed_case_input(previous, current):
    names = sorted(key for key in previous.keys() | current.keys() if previous.get(key) != current.get(key))
    path = next((key for key in names if re.fullmatch(r"[A-Za-z0-9_.-]+(?:/[A-Za-z0-9_.-]+)+", key)
                 and not {".", ".."}.intersection(Path(key).parts)), None)
    return dict(kind="case-input", path=path) if path else dict(kind="case-input")


@contextmanager
def case_process(records, runtime, *, frozen_root=None, runtime_parent=None):
    # Working roots and any native helper remain private to their owner.
    env = case_environment()
    env["CROSSING_RECORD_DIR"] = str(records)
    env["CROSSING_CASE_RECORD_DIR"] = str(records)
    env["CROSSING_TEST_RECENT"] = "1"
    with tempfile.TemporaryDirectory(prefix="crossing-case-", dir=runtime_parent) as temporary:
        project = Path(temporary).resolve()
        env.update(dict.fromkeys(("HOME", "DOTNET_CLI_HOME", "TMPDIR", "TEMP", "TMP",
                                  "XDG_CACHE_HOME", "XDG_CONFIG_HOME", "XDG_DATA_HOME"), str(project)))
        local = {}
        from workspace import SITUATIONS
        situations = PROJECT / Path(SITUATIONS).relative_to("Crossing")
        for path, expected in (runtime or {}).items():
            relative = path.relative_to(PROJECT)
            target = project / relative
            source = path if frozen_root is None else frozen_root / relative
            saved = path.is_relative_to(situations) or path.is_relative_to(PROJECT / SCENARIO_SOURCES)
            if saved:
                require_case_directory(source.parent)
                require_case_file(source)
            freeze(source, target, expected, path == HOST)
            if saved or path == HOST or frozen_root is not None:
                local[target] = expected
        yield project, env
        if any(path.resolve() != path or digest(path) != expected for path, expected in local.items()):
            raise ValueError("Changed frozen inputs during execution")


def family_host_policy(suite):
    # Ordinary host capture follows each launched helper. RecordedPair
    # owns and publishes its separate private rotations.
    return "Host" if suite in ("FRONTIER", "RIDGE_FOCUS") else "PrivateHost"


def run_case(dll, row, folder, opts, names, runtime=None, command=None, fragment=None):
    args = (command or row["args"]).copy()
    if args[0] in ("record", "fork"):
        args.extend(["--output", str(folder / "history.rcm")])
    if automatic(args) and opts.allow_native:
        args.extend(["--allow-native", "1"])
    native = case_uses_host(args, names, fragment)
    purpose = getattr(opts, "purpose", "local")
    host_options = {}
    if fragment and purpose == "local" and native:
        owner = names[row["args"][1]]
        if (not getattr(opts, "allow_native", False) or owner["recording"] != family_host_policy(row["args"][1])
                or owner["execution"] != "native" or owner.get("localFamilies") is not True
                or fragment.get("privateHost") is not True or HOST not in (runtime or {})):
            raise ValueError("Local private-host case requires explicit native opt-in and a sealed helper")
        host_options["host_digest"] = runtime[HOST]
    log = folder / "output.log"
    started = time.monotonic()
    timing = {}
    wall_timeout = False
    wait_expired = None
    with log.open("xb") as stream:
        try:
            # The case operates only on frozen inputs. Holding an execution
            # lease below the receipt directory can block the entire checkout.
            # Keep the private working directory separate from durable output.
            with case_process(folder / "records", runtime, frozen_root=getattr(opts, "frozen_root", None)) as (project, env):
                if args[0] == "regress" and case_inputs(row["args"]) != regression_bundle_inputs(row):
                    raise ValueError("Inputs changed before the case")
                try:
                    code = invoke(dll, args, native, opts.timeout, opts.wait, project=project, timing=timing,
                                  purpose=purpose, fragment=fragment,
                                  env=env, stdout=stream, stderr=subprocess.STDOUT, **host_options)
                except CaseWallTimeout:
                    # The child is retired. Verify the same input boundary as
                    # a normal return before allowing independent work to continue.
                    code = 124
                    wall_timeout = True
                    stream.write(f"\nERROR check exceeded {opts.timeout:g}s wall bound.\n".encode())
                except isolation.SlotWaitExpired as exc:
                    expected_resource = fragment["resource"] if fragment else "native"
                    info = (None if purpose != "local" or timing.get("started_s") is not None
                            else isolation.queued_wait_expired(exc, resource=expected_resource))
                    if info is None:
                        raise
                    # Scheduler admission wait expired before starting the case.
                    # Still verify frozen inputs on exit before continuing other local work.
                    code = 1
                    wait_expired = info
                    stream.write(f"\nERROR {exc}\n".encode())
                if args[0] == "regress" and case_inputs(row["args"]) != regression_bundle_inputs(row):
                    raise ValueError("Inputs changed during the case")
        except (OSError, ValueError) as exc:
            if wall_timeout or wait_expired is not None or fragment or purpose == "official":
                raise
            code = 1
            stream.write(f"\nERROR {exc}\n".encode())
    return finish_case(row, folder, args, native, fragment, code, started, timing,
                       wall_timeout=wall_timeout, wait_expired=wait_expired, local=purpose == "local")


def reject_case_evidence(row, folder, fragment, started, source, error):
    require_case_directory(folder)
    key = fragment["key"] if fragment else row["key"]
    reason = str(error)[:320] or "Invalid case evidence"
    diagnostic = dict(row, status=1, seconds=time.monotonic()-started,
                      caseEvidenceRejection=dict(source=source, reason=reason),
                      lastKnown=last_case_state(folder / "records"))
    case_update(diagnostic, "evidence-rejected", case_folder(Path(), row, fragment) / "output.log", case=key)
    return CaseEvidenceRejection(key, reason)


def owns_unparsed_failure(log, fragment, suite, code):
    grouped = code == 1 and fragment is not None
    direct = code == 2 and fragment is None and suite in current_direct_owners()
    if not grouped and not direct:
        return False
    require_case_log(log)
    # The returning worker writes its own failure near the end, after the
    # case (and its controls) have been verified. Never credit the broken log.
    with log.open("rb") as stream:
        size = stream.seek(0, os.SEEK_END)
        start = max(0, size - 65536)
        stream.seek(start)
        if start:
            stream.readline()
        lines = [line for line in stream.read().decode(errors="replace").splitlines() if line.strip()]
    if grouped:
        return bool(lines and lines[-1] == f"FAILED local case {fragment['key']} {fragment['ticket']}")
    markers = [line for line in lines if line.startswith(PRIMARY_FAILURE)]
    return len(markers) == 1 and bool(primary_failure(markers[0], suite, suite))


def finish_case(row, folder, args, native, fragment, code, started, timing, *, wall_timeout=False,
                wait_expired=None, local=False):
    if wait_expired is not None:
        expected_resource = fragment.get("resource") if isinstance(fragment, dict) else "native" if fragment is None else None
        if (expected_resource is None
                or type(wall_timeout) is not bool or wall_timeout or type(code) is not int or code != 1
                or not isolation.valid_wait_expired(wait_expired, resource=expected_resource)):
            raise ValueError("Invalid slot wait expiry outcome")
    log = folder / "output.log"
    hosts = []
    claims = {}
    suite = args[1] if not fragment and args[0] == "suite" else None
    failed_family = fragment["key"] if code and fragment and wait_expired is None else None
    outputs = None
    try:
        if local and fragment and not code:
            evidence, _ = family_log(log, fragment, code, RAW_FAMILY_LOG, hosts=hosts)
            errors, tail = [], []
        else:
            evidence, errors, tail = case_log(log, hosts=hosts, claims=claims, suite=None if code else suite,
                                             check_recordings=not code, failed_family=failed_family,
                                             failed_direct=suite if code else None)
        if local and not code and not fragment:
            require_direct_result(args, claims)
            if any(line.startswith(FATAL_MARKERS) for line in errors):
                raise ValueError("Failure marker in passing case output")
        if not code and args[0] in ("replay", "verify", "record", "fork"):
            require_case_file(log)
            if args[0] in ("record", "fork"):
                outputs = recording_outputs(folder, args)
    except ValueError as error:
        if (isinstance(error, CaseEvidenceOwnershipError) or not local
                or type(code) is not int or wait_expired is not None
                or not ((code, wall_timeout) == (124, True)
                        or not wall_timeout and (code == 0 or owns_unparsed_failure(log, fragment, suite, code)))):
            raise
        return reject_case_evidence(row, folder, fragment, started, "case-log", error)
    if wait_expired is not None and (evidence["pass_lines"] or evidence["recorded"] or "caseMetrics" in evidence):
        raise ValueError("Unexpected execution evidence for slot wait expiry")
    if not code and not fragment and not local:
        try:
            require_direct_result(args, claims)
        except ValueError as error:
            errors.insert(0, str(error))
            code = 1
    key = fragment["key"] if fragment else row["key"]
    marker = next((line for line in errors if line.startswith(PRIMARY_FAILURE)), None)
    issue = None
    if marker is not None:
        if row["args"][0] == "suite":
            issue = primary_failure(marker, row["args"][1], key)
        errors.insert(0, ((issue["assertion"] or issue["message"] or issue["reason"])
                          if issue else "Invalid primary failure diagnostic"))
        code = code or 1
    host_evidence_invalid = False
    if not code or fragment and fragment.get("privateHost") is True:
        try:
            if fragment:
                family_host_evidence(folder, fragment, hosts, code)
            else:
                verify_host_evidence(folder, hosts)
        except (CaseEvidenceOwnershipError, OSError):
            raise
        except ValueError as error:
            if local and not code:
                return reject_case_evidence(row, folder, fragment, started, "host-recordings", error)
            host_evidence_invalid = True
            if not code:
                code = 1
                errors.insert(0, str(error))
    if fragment and not code and not local:
        marker = f"STAGE verified {fragment['key']} {fragment['ticket']}"
        if not tail or tail[-1] != marker:
            code = 1
            errors.append("Missing or changed check ticket")
    if not code and args[0] == "suite" and not evidence["pass_lines"] and not fragment:
        code = 1
        errors.append("The requested suite produced no passing assertions")
    ended = time.monotonic()
    result = dict(row, **evidence, inputs=row.get("inputs", {}), seconds=ended-started, timing=timing,
                  status=code, native=native)
    if fragment:
        result.update(ticket=fragment["ticket"], started=started, ended=ended)
        if code == 1 and tail and tail[-1] == f"FAILED local case {fragment['key']} {fragment['ticket']}":
            result["failedCase"] = fragment["key"]
    if code:
        if host_evidence_invalid:
            result["hostEvidenceInvalid"] = True
        if issue is not None:
            result["primaryFailure"] = issue
        result["error"] = (errors or tail or [f"Exited with status {code}"])[0]
        result["bundles"] = sorted({str(p.parent) for p in folder.rglob("*.json")
                                    if p.name in ("case.json", "review.json", "rerun.json", "failure.json")})
        if wall_timeout:
            result["wallTimeout"] = True
        if wait_expired is not None:
            result["slotWaitExpired"] = wait_expired
    elif args[0] in ("replay", "verify", "record", "fork"):
        result["outcome"] = result["log"]
        if outputs is not None:
            result["recordingOutputs"] = outputs
    elif args[0] == "suite":
        try:
            if fragment and not local:
                verify_survey_histories(folder, key, result["recorded"], claims.get(key))
            result["simulation"] = simulation(folder, native, result["recorded"])
        except CaseRecordingMismatch as error:
            if local:
                return reject_case_evidence(row, folder, fragment, started, "recordings", error)
            result.update(status=1, error=str(error))
    else:
        for baseline in folder.glob("records/regressions/*/baseline.json"):
            state = runner.read(baseline)
            result["outcome"] = {k: state[k] for k in ("first", "last", "final", "history", "assertions", "evidence")}
    if result["status"]:
        result["lastKnown"] = last_case_state(folder / "records")
        state = "timed-out" if wall_timeout else "blocked" if wait_expired is not None else "failed"
        case_update(result, state,
                    case_folder(Path(), row, fragment) / "output.log", case=key)
    return CaseCompletion(result["status"], native, result)


def split_opening_reports(log, root, members, code):
    """Extract the exact completed prefix before publishing any member."""
    status = []
    begun = 0
    stream = None
    try:
        with log.open("rb") as combined:
            for raw in combined:
                if code not in (0, 1) and not raw.endswith(b"\n"):
                    break  # An interrupted write cannot close a case.
                line = raw.rstrip(b"\r\n")
                if line.startswith(b"STAGE "):
                    index = len(status)
                    if index == len(members) or 1 in status:
                        raise ValueError("Extra opening packet marker")
                    job = members[index]
                    name = f"{job['key']} {job['ticket']}".encode()
                    if stream is None and line == b"STAGE started " + name:
                        path = root / str(index)
                        path.mkdir(mode=0o700)
                        stream = (path / "output.log").open("xb")
                        begun += 1
                        continue
                    if stream is None or line not in (b"STAGE verified " + name, b"STAGE failed " + name):
                        raise ValueError("Missing, duplicate or substituted opening packet marker")
                    stream.write(raw)
                    stream.close()
                    stream = None
                    status.append(int(line.startswith(b"STAGE failed ")))
                elif stream is not None:
                    stream.write(raw)
                elif line:
                    raise ValueError("Unowned opening packet output")
    finally:
        if stream is not None:
            stream.close()
    if (code == 0 and status != [0] * len(members)
            or code == 1 and (not status or status[-1] != 1 or begun != len(status))
            or code not in (0, 1) and 1 in status):
        raise ValueError("Incomplete or contradictory opening packet outcome")
    return status, begun


def run_opening_packet(dll, row, folder, opts, names, runtime, command, fragment):
    native = host_for(command, names)
    members = opening_members(fragment, command, native, opts.purpose)
    timing = {}
    started = time.monotonic()
    with tempfile.TemporaryDirectory(prefix=".opening-", dir=folder) as temporary:
        root = Path(temporary)
        records, log = root / "captured", root / "packet.log"
        records.mkdir(mode=0o700)
        interrupted = None
        try:
            with log.open("xb") as stream, case_process(
                    records, runtime, frozen_root=getattr(opts, "frozen_root", None)) as (project, env):
                try:
                    code = invoke(dll, command, native, opts.timeout, opts.wait, project=project, timing=timing,
                                  purpose=opts.purpose, fragment=fragment, env=env, stdout=stream,
                                  stderr=subprocess.STDOUT)
                except subprocess.TimeoutExpired:
                    code = 124
            status, begun = split_opening_reports(log, root, members, code)
            captured_dirs = {p.name for p in records.iterdir()}
            started_dirs = {str(i) for i in range(begun)}
            finished_dirs = {str(i) for i in range(len(status))}
            if (not finished_dirs <= captured_dirs <= started_dirs
                    or code in (0, 1) and captured_dirs != started_dirs):
                raise ValueError("Unexpected opening packet recording directories")
            if code not in (0, 1) and begun > len(status):
                interrupted = dict(key=members[len(status)]["key"], lastKnown=last_case_state(records / str(len(status))))
            completions = []
            for index, (job, observed) in enumerate(zip(members[:len(status)], status, strict=True)):
                captured = records / str(index)
                if captured.is_symlink() or not captured.is_dir():
                    raise ValueError("Missing or linked opening packet recording directory")
                part = root / str(index)
                captured.rename(part / "records")
                completion = finish_case(row, part, command, native, job, observed, started, timing if index == 0 else {})
                if completion.status != observed:
                    raise ValueError("Substituted opening packet case outcome")
                completions.append(completion)
            for index, (job, completion) in enumerate(zip(members[:len(status)], completions, strict=True)):
                part = folder / "parts" / job["key"]
                (root / str(index)).rename(part)
                completion.row["output"] = str(part / "output.log")
                if index:
                    completion.row["sharedOpeningLease"] = True
                if completion.status:
                    completion.row["bundles"] = [str(part / Path(path).relative_to(root / str(index)))
                                                  for path in completion.row["bundles"]]
        except (OSError, ValueError, RuntimeError):
            if log.is_file():
                log.rename(folder / ("packet-" + fragment["ticket"].lower() + ".log"))
            raise
        if code not in (0, 1):
            log.rename(folder / ("packet-" + fragment["ticket"].lower() + ".log"))
        if code not in (0, 1):
            interrupted = dict(interrupted or {}, seconds=time.monotonic()-started)
        return OpeningCompletion(code, tuple(completions), interrupted)


def case_folder(out, row, fragment=None):
    folder = out / row["key"]
    if fragment and fragment["command"] not in (STAGE_DEFAULTS, STAGE_REUSE):
        return folder / "parts" / fragment["key"]
    return folder


def submit(item):
    dll, row, out, opts, names, runtime, command, *parts = item
    if parts and "members" in parts[0]:
        return run_opening_packet(dll, row, out / row["key"], opts, names, runtime, command, parts[0])
    folder = case_folder(out, row, *parts)
    folder.mkdir(mode=0o700)
    completion = run_case(dll, row, folder, opts, names, runtime, command, *parts)
    if isinstance(completion, CaseCompletion):
        completion.row["output"] = str(folder / "output.log")
    return completion


def suite_jobs(rows, frozen, names, opts):
    """Freeze the selected case list before launching any of its workers."""
    official = opts.purpose == "official"
    sharded = suite_policy("ShardedSuites") if official else set()
    local = set() if official else {key for key, entry in names.items() if entry.get("localFamilies") is True}
    requested = {row["args"][1] for row in rows if row["args"][0] == "suite"}
    if not official and (missing := (requested & RECORDED_CASE_SUITES) - local):
        raise ValueError("Missing compiled local family registration: " + ", ".join(sorted(missing)))
    if local:
        require_scope("local", local)
        if any((names[k]["host"], names[k]["execution"], names[k]["recording"]) not in (
                (False, "managed", "Managed"), (False, "managed", "ExplicitRecorder"),
                (True, "native", family_host_policy(k))) for k in local):
            raise ValueError("Invalid local family owner")
    selected = [r for r in rows if r["args"][0] == "suite" and r["args"][1] in sharded | local]
    if not selected:
        return {}
    plans = {}
    seen_keys, seen_tickets = set(), set()
    with isolation.slot("managed", opts.wait):
        for row in selected:
            suite = row["args"][1]
            private = not official and names[suite]["host"]
            if private and not getattr(opts, "allow_native", False):
                raise ValueError("Local private-host suite requires explicit native opt-in")
            command = ["--suite-jobs", suite]
            if suite == "SCALE" and opts.opening_pair:
                command.append("--paired")
            prefix = ["--purpose", "official"] if official else []
            jobs = discover_jobs(frozen, [*prefix, *command], env=case_environment())
            resource = names[suite]["execution"] if official else "native"
            openings = sum(job["openings"] for job in jobs)
            if suite == "SCALE_OPENING":
                valid_openings = openings == len(jobs) and openings > 0
            elif suite == "SCALE" and not opts.opening_pair:
                valid_openings = 0 < openings < len(jobs)
            else:
                valid_openings = openings == 0
            if any(job["resource"] != resource for job in jobs) or not valid_openings:
                raise ValueError("Changed suite resource or opening ownership")
            if private and any(type(job.get("hostEvidence")) is not bool for job in jobs):
                raise ValueError("Missing compiled private-host evidence requirement")
            if not private and any(job.get("hostEvidence") for job in jobs):
                raise ValueError("Unexpected private-host evidence requirement")
            keys = {job["key"].casefold() for job in jobs}
            tickets = {job["ticket"] for job in jobs}
            if (len(keys) != len(jobs) or len(tickets) != len(jobs) or seen_keys.intersection(keys)
                    or seen_tickets.intersection(tickets)):
                raise ValueError("Duplicate work across admitted suite assignments")
            seen_keys.update(keys)
            seen_tickets.update(tickets)
            plans[row["key"]] = [dict(job, command=command, **({"privateHost": True} if private else {}))
                                 for job in jobs]
    return plans


def joined_family(item, jobs, completed):
    """Keep the logical receipt and its independent PASS/history checks in serial order."""
    _, row, out, _, names, _, _ = item
    folder = out / row["key"]
    results = [completed[job["ticket"]] for job in jobs]
    assertions = {}
    log = folder / "output.log"
    with log.open("xb") as stream:
        for job, result in zip(jobs, results, strict=True):
            part = folder / "parts" / job["key"] / "output.log"
            if (any(result.get(k) != v for k, v in row.items()) or
                    result.get("native") is not host_for(row["args"], names)):
                raise ValueError("Changed check family result")
            if result.get("output") != str(part):
                raise ValueError("Missing or substituted case output")
            passes = []
            failed_family = job["key"] if result["status"] and "slotWaitExpired" not in result else None
            check_case_log(part, result, copy_to=stream, assertions=passes, failed_family=failed_family)
            assertions[job["key"]] = fingerprint(passes)
    timings = [r["timing"] for r in results if not r.get("sharedOpeningLease")]
    timing = dict(nested=timings)
    if all("queue_s" in t and "run_s" in t for t in timings):
        timing.update({k: sum(t[k] for t in timings) for k in ("queue_s", "run_s")})
    merged = dict(row, timing=timing, native=results[0]["native"], log=digest(log), output=str(log),
                  seconds=max(r["ended"] for r in results)-min(r["started"] for r in results), status=0,
                  recorded=[line for r in results for line in r["recorded"]],
                  pass_lines=sum(r["pass_lines"] for r in results), assertions=assertions,
                  tickets=[{key: r[key] for key in ("ticket", "log", "status")} for r in results])
    if metrics := [metric for result in results for metric in result.get("caseMetrics", ())]:
        merged["caseMetrics"] = metrics
    if failure := next((r for r in results if r["status"]), None):
        merged.update(status=failure["status"], error=failure["error"],
                      bundles=[path for r in results for path in r.get("bundles", [])])
        for field in ("lastKnown", "primaryFailure", "slotWaitExpired"):
            if field in failure:
                merged[field] = failure[field]
        merged["diagnosticCase"] = next(job["key"] for job, result in zip(jobs, results, strict=True)
                                        if result is failure)
    elif not merged["pass_lines"]:
        merged.update(status=1, error="The requested suite produced no passing assertions")
    else:
        merged["simulation"] = simulation(folder, merged["native"], merged["recorded"])
        if not same_simulation(merged["simulation"]["families"],
                               {j["key"]: r["simulation"] for j, r in zip(jobs, results, strict=True)}):
            raise ValueError("Substituted family histories before publication")
    if merged["status"]:
        # A failed sibling owns its failure bundle. A completed sibling
        # still owes exactly the histories it returned to the coordinator.
        for ticket, result in zip(merged["tickets"], results, strict=True):
            if not ticket["status"]:
                ticket["simulation"] = result["simulation"]
            elif "slotWaitExpired" in result:
                ticket["slotWaitExpired"] = result["slotWaitExpired"]
    for ticket, result in zip(merged["tickets"], results, strict=True):
        if "reused" in result:
            ticket["reused"] = result["reused"]
    verify_families(folder, jobs, merged)
    return CaseCompletion(merged["status"], merged["native"], merged)


def family_log(part, job, status, expected, *, combined=None, hosts=None, reach_samples=None,
               passage_geometry=None, allow_partial=True):
    from feature_evidence import DENIAL_OBSERVATIONS, DRILL_LINK_CASES, LAND_ADMISSION

    key, ticket = job["key"], job["ticket"]
    require_case_log(part)
    checksum = hashlib.sha256()
    markers, assertions, cases, recorded, observations, boundaries = [], [], [], [], {}, []
    metrics, outcomes = {}, {}
    last_typed = None
    with part.open("rb") as log:
        for line in log:
            checksum.update(line)
            if combined is not None:
                combined.update(line)
            for text in line.decode(errors="replace").replace("\r\n", "\n").split("\r"):
                outcome = timing_evidence(text, metrics, outcomes)
                assertion_line(text, observations, assertions, boundaries, outcome)
                if not status and text.startswith(FATAL_MARKERS):
                    raise ValueError("Failure marker in passing family output")
                if text.startswith("RECORDED "):
                    recorded.append(text.strip())
                if hosts is not None and text.startswith(HOST_EVIDENCE):
                    hosts.append(text)
                if text.startswith(("STAGE ", "FAMILY ", "RECORDED ", "OPENINGS shared ", HOST_EVIDENCE,
                                    TIMING_MARKER, SPAN_MARKER, OBSERVATION_MARKER)):
                    last_typed = text.rstrip()
                if text.startswith("STAGE "):
                    markers.append(last_typed)
                if text.startswith(f"FAMILY {key} "):
                    cases.append(last_typed)
    observed = checksum.hexdigest()
    if expected is not RAW_FAMILY_LOG and observed != expected:
        raise ValueError("Changed check family log")
    if any(owner != key for owner, _, _ in boundaries):
        raise ValueError("Foreign executable case result in check family log")
    if not status and (len(cases) != 1 or
            not re.fullmatch(r"FAMILY " + re.escape(key) + r" passed elapsed_us=[0-9]+", cases[0])):
        raise ValueError("Missing or duplicate executable case result")
    if not status and (markers != [f"STAGE verified {key} {ticket}"] or last_typed != markers[0]):
        raise ValueError("Missing check family ticket")
    timing = verified_timing(metrics, outcomes)
    if "timing" in job and type(job["timing"]) is not bool:
        raise ValueError("Invalid check family timing requirement")
    if any(row["CaseId"] != key for row in metrics.values()):
        raise ValueError("Substituted check family timing evidence")
    if not status and job.get("timing") is True and not timing:
        raise ValueError("Missing check family timing evidence")
    # A missing declaration and a missing history otherwise agree at zero.
    # These single-duel probes stage one match each in both dispatch modes.
    provider, _, case = key.partition(".")
    if not status and provider in ("RETAKE", "DUEL_MANAGED", *FOCUS_PROBE_SUITES) and case.startswith("RetakeChecks."):
        records, drills = case_histories(part.parent)
        if recorded != [f"RECORDED {case} 1 verified, 1 staged"] or len(records) != 1 or drills:
            raise ValueError(f"Missing or substituted recovery history for {key}")
    if not status and provider == "REACH" and case.startswith("DuelChecks.ReachChecks.LiveOpening."):
        records, drills = case_histories(part.parent)
        if recorded != [f"RECORDED {case} 4 verified, 4 staged"] or len(records) != 4 or drills:
            raise ValueError(f"Missing or substituted investment history for {key}")
    claims = {}
    assertions = assertion_results(metrics, observations, assertions, boundaries, claims,
                                   failed_family=key if status and allow_partial else None)
    if not status:
        verify_survey_histories(part.parent, key, recorded, claims.get(key))
        if passage_geometry is not None and "passageGeometry" in (claims.get(key) or {}):
            if key in passage_geometry:
                raise ValueError(f"Duplicate physical passage result for {key}")
            passage_geometry[key] = claims[key]["passageGeometry"]
        if reach_samples is not None:
            from feature_evidence import ACCESS_CHECKS, CLEARANCE_CHECKS
            if key in ACCESS_CHECKS or key in CLEARANCE_CHECKS:
                if key in reach_samples or key not in claims:
                    raise ValueError(f"Missing or duplicate Reach assertion for {key}")
                reach_samples[key] = claims[key]
    if not status and key == LAND_ADMISSION:
        records, drills = case_histories(part.parent)
        if recorded != [f"RECORDED {case} 1 verified, 1 staged"] or len(records) != 1 or drills:
            raise ValueError(f"Missing or substituted staged land history for {key}")
    if not status and key in DENIAL_OBSERVATIONS:
        records, drills = case_histories(part.parent)
        # Each arm retains the full continuation at three frame rates.
        # Its other verified setup histories are not continuation witnesses.
        if recorded != [f"RECORDED {case} 9 verified, 9 staged"] or len(records) != 9 or drills:
            raise ValueError(f"Missing or substituted denial histories for {key}")
        claimed = Counter(facts["Archive"] for (owner, _), facts in observations.items() if owner == key)
        retained = Counter(digest(path).upper() for path in records)
        if len(claimed) != 2 or any(retained[archive] != count for archive, count in claimed.items()):
            raise ValueError(f"Unbound denial continuation histories for {key}")
    if not status and (key == "DRILL.Managed" or key in DRILL_LINK_CASES):
        verify_drill_recordings(part.parent, observations, ((key, key in DRILL_LINK_CASES),), metrics)
    report = dict(log=observed, pass_lines=len(assertions), recorded=recorded, **timing)
    claim = claims.get(key)
    if not status and isinstance(claim, dict) and "children" in claim:
        report["verifiedChildren"] = claim["children"]
    return report, fingerprint(assertions)


def verify_families(folder, jobs, result):
    """The logical log alone cannot prove a silent branch or its actual ticket."""
    if jobs is None:
        if "tickets" in result or "assertions" in result or (folder / "parts").exists():
            raise ValueError("Unowned check family result")
        return
    verify_host_evidence(folder, [])
    receipts = result["tickets"]
    parts = folder / "parts"
    if set(result.get("assertions", {})) != {job["key"] for job in jobs}:
        raise ValueError("Missing or substituted check family assertions")
    if (not jobs or len(jobs) != len(receipts) or len({j["ticket"] for j in jobs}) != len(jobs)
            or len({j["key"].casefold() for j in jobs}) != len(jobs)
            or folder.is_symlink() or parts.is_symlink() or not parts.is_dir()
            or {p.name for p in parts.iterdir()} != {j["key"] for j in jobs}):
        raise ValueError("Missing or duplicate check family result")
    # Pairing or comparison may reject a suite whose worker cases all
    # completed. Those cases still have their original joined proof.
    independently_failed = any(ticket["status"] for ticket in receipts) or "simulation" not in result
    reach = {} if result["args"] == ["suite", "REACH"] and not result["status"] else None
    passage = {} if result["args"] == ["suite", "RIDGE_SCENARIOS"] and not result["status"] else None
    combined = hashlib.sha256()
    metrics, recorded = [], []
    pass_lines = 0
    verified_children = {}
    for job, row in zip(jobs, receipts, strict=True):
        key, ticket = job["key"], job["ticket"]
        if (not re.fullmatch("[A-Za-z0-9][A-Za-z0-9_.-]{0,79}", key)
                or row["ticket"] != ticket or result["args"] != ["suite", job["suite"]]
                or type(row["status"]) is not int or row["status"] and not result["status"]):
            raise ValueError("Substituted check family")
        if "slotWaitExpired" in row and (
                row["status"] != 1
                or not isolation.valid_wait_expired(row["slotWaitExpired"], resource=job.get("resource"))):
            raise ValueError("Invalid or passing check family slot wait expiry")
        part = folder / "parts" / key / "output.log"
        hosts = []
        report, assertions = family_log(part, job, row["status"], row["log"], combined=combined, hosts=hosts,
                                        reach_samples=reach, passage_geometry=passage,
                                        allow_partial="slotWaitExpired" not in row)
        if "slotWaitExpired" in row and (report["pass_lines"] or report["recorded"] or "caseMetrics" in report):
            raise ValueError("Unexpected execution evidence for check family slot wait expiry")
        metrics.extend(report.get("caseMetrics", ()))
        recorded.extend(report["recorded"])
        pass_lines += report["pass_lines"]
        if "verifiedChildren" in report:
            verified_children[key] = report["verifiedChildren"]
        private = job.get("privateHost") is True
        if private and result.get("native") is not True:
            raise ValueError("Missing private-host family activation")
        if not row["status"] or private:
            try:
                family_host_evidence(part.parent, job, hosts, row["status"])
            except (OSError, ValueError) as error:
                if private and row["status"]:
                    # A failed native ticket cannot seal this family. The
                    # independently checkpointed sibling passes can be retried.
                    raise UnfinishedFamily(f"Invalid private-host evidence for failed case {key}: {error}") from error
                raise
        if result["status"] and independently_failed and not row["status"]:
            if not same_simulation(row.get("simulation"), simulation(part.parent, result["native"], report["recorded"])):
                raise ValueError("Changed successful sibling histories")
        elif "simulation" in row:
            raise ValueError("Unexpected partial evidence")
        if assertions != result["assertions"][key]:
            raise ValueError("Changed check family assertions")
    if "slotWaitExpired" in result and not any(
            ticket.get("slotWaitExpired") == result["slotWaitExpired"] for ticket in receipts):
        raise ValueError("Unowned check family slot wait expiry")
    if reach is not None:
        from feature_evidence import verify_reach_corpus
        verify_reach_corpus(reach)
    if passage is not None:
        from feature_evidence import verify_passage_corpus
        verify_passage_corpus(jobs, passage)
    if combined.hexdigest() != result["log"]:
        raise ValueError("Changed check family order or evidence")
    if not same_timing(result, {"caseMetrics": metrics} if metrics else {}):
        raise ValueError("Changed check family timing evidence")
    if result["status"] and (result.get("pass_lines") != pass_lines or result.get("recorded") != recorded):
        raise ValueError("Changed check family assertion or recording totals")
    return verified_children


def archive_parts(data, row, jobs):
    """Recover only admitted success evidence, never infer completion from files."""
    key = row["key"]
    result = next((r for r in data["results"] if r["key"] == key), None)
    tickets = [job["ticket"] for job in jobs]
    if result is None:
        saved = data.get("familyProgress", {}).get(key, {})
        if not saved.keys() <= set(tickets):
            raise ValueError("Unexpected interrupted family ticket")
        return saved
    native = jobs[0].get("privateHost") is True
    if (any((job.get("privateHost") is True) != native for job in jobs)
            or result.get("native") is not native
            or [r["ticket"] for r in result["tickets"]] != tickets
            or set(result["assertions"]) != {j["key"] for j in jobs}
            or any(type(r["status"]) is not int for r in result["tickets"])):
        raise ValueError("Substituted or duplicate archived family ticket")
    if result["status"] and not any(t["status"] for t in result["tickets"]):
        return {}  # The logical assertion failed without a single failing ticket.
    return {t["ticket"]: dict(log=t["log"], assertions=result["assertions"][job["key"]],
                               simulation=(t["simulation"] if result["status"] else
                                           result["simulation"]["families"][job["key"]]))
            for job, t in zip(jobs, result["tickets"], strict=True) if t["status"] == 0}


def restore_part(folder, archived, job, row, proof, parent):
    """Copy only the verified part log and completed histories into this attempt."""
    log = archived / "output.log"
    native = job.get("privateHost") is True
    try:
        if archived.resolve(strict=True) != archived:
            raise ValueError("Linked prior family folder")
        hosts = []
        evidence, assertions = family_log(log, job, 0, proof["log"], hosts=hosts)
        host_files = family_host_evidence(archived, job, hosts)
        if assertions != proof["assertions"] or set(proof) != {"log", "assertions", "simulation"}:
            raise ValueError("Changed prior family assertions")
        histories, drills = case_histories(archived)
        with tempfile.TemporaryDirectory(prefix=".retry-", dir=folder.parent) as temp:
            part = Path(temp) / "part"
            freeze(log, part / "output.log", proof["log"])
            for file in (*histories, *drills):
                freeze(file, part / file.relative_to(archived), digest(file))
            for file, expected in host_files.items():
                freeze(file, part / file.relative_to(archived), expected)
            family_host_evidence(part, job, hosts)
            if not same_simulation(proof["simulation"], simulation(part, native, evidence["recorded"])):
                raise ValueError("Changed prior family histories")
            part.rename(folder)
    except (OSError, ValueError):
        return None  # This ticket must run; its siblings may still qualify.
    now = time.monotonic()
    return dict(row, **evidence, native=native, status=0, simulation=proof["simulation"],
                output=str(folder / "output.log"), ticket=job["ticket"], reused=parent,
                started=now, ended=now, timing={})


class UnfinishedFamily(ValueError):
    def __init__(self, message, *, rejected_direct=()):
        super().__init__(message)
        self.rejected_direct = rejected_direct


@contextmanager
def completion_stream(results):
    try:
        yield results
    finally:
        if close := getattr(results, "close", None):
            close()


def opening_packets(jobs, opts):
    if opts.purpose != "official" or getattr(opts, "jobs", None) == 1:
        yield from jobs
        return
    for survey, group in groupby(jobs, lambda job: job.get("survey")):
        if survey is None:
            yield from group
            continue
        members = list(group)
        for start in range(0, len(members), OPENING_PACKET_LIMIT):
            packet = members[start:start + OPENING_PACKET_LIMIT]
            yield dict(packet[0], members=packet) if len(packet) > 1 else packet[0]


def drain_case_evidence(completed, cases):
    """Keep unverifiable logs out of receipts while their siblings finish."""
    expected, seen, rejected = dict(cases), set(), {}
    for index, completion in completed:
        if isinstance(completion, CaseEvidenceRejection):
            if type(index) is not int or index not in expected or index in seen:
                raise ValueError("Duplicate or substituted case evidence rejection")
            item = expected[index]
            key = item[-1]["key"] if len(item) == 8 else item[1]["key"]
            if completion.key != key:
                raise ValueError("Substituted case evidence rejection")
            rejected[index] = f"{key}: {completion.reason}"
        else:
            if type(index) is int and index in rejected:
                raise ValueError("Unexpected completion after case evidence rejection")
            yield index, completion
        if type(index) is int:
            seen.add(index)
    if rejected:
        direct = tuple(expected[i][1]["key"] for i in rejected if len(expected[i]) == 7)
        raise UnfinishedFamily("Unsealed case evidence: " + "; ".join(rejected.values()), rejected_direct=direct)


def run_families(cases, schedule, *, restore=None, checkpoint=None):
    """Use one submission budget across suites, without a nested process pool."""
    if not any(isinstance(item, tuple) and len(item) == 8 for _, item in cases):
        with completion_stream(schedule(cases)) as completed:
            yield from drain_case_evidence(completed, cases)
        return
    pending, owners, seen, restored = [], {}, set(), []
    serial = False
    for position, item in cases:
        if len(item) == 7:
            pending.append((position, item))
            continue
        *base, jobs = item
        serial = getattr(base[3], "jobs", None) == 1
        folder = base[2] / base[1]["key"]
        folder.mkdir(mode=0o700)
        (folder / "parts").mkdir(mode=0o700)
        done = restore(base, jobs) if restore else {}
        owners[position] = (base, jobs, done, len(done))
        for job in jobs:
            if job["ticket"] in done:
                key = job["key"]
                case_update(done[job["ticket"]], "reused", Path(base[1]["key"]) / "parts" / key / "output.log", case=key,
                            coverage=dict(required=len(jobs), returned=0, reused=len(done)))
        if len(done) == len(jobs):
            restored.append((position, base, jobs, done))
        due = [job for job in jobs if job["ticket"] not in done]
        runtime = getattr(base[3], "family_runtime", None)
        for job in opening_packets(due, base[3]):
            if runtime is None:
                pending.append((position, (*base, job)))
            else:
                files = {p: base[5][p] for member in job.get("members", [job]) for p in runtime[member["key"]]}
                pending.append((position, (*base[:5], files, base[6], job)))
    for position, base, jobs, done in restored:
        yield position, joined_family(base, jobs, done)
    if not serial:
        pending = interleave(pending, lambda p: p[1][-1] if p[0] in owners else {"suite": None})
    failed = []
    ready = [(i, item) for i, (_, item) in enumerate(pending)]
    with completion_stream(schedule(ready)) as completed:
        yield from settle_families(drain_case_evidence(completed, ready), pending, owners, seen, failed, checkpoint)
    unfinished = sum(len(jobs) - len(done) for _, jobs, done, _ in owners.values())
    unfinished += sum(i not in seen and position not in owners for i, (position, _) in enumerate(pending))
    if unfinished:
        if failed:
            raise UnfinishedFamily(f"Check family failure {failed}. {unfinished} unfinished checks remain unsealed.")
        raise UnfinishedFamily("Missing check family result")


def settle_families(completed, pending, owners, seen, failed, checkpoint):
    for index, completion in completed:
        if type(index) is not int:  # independent Python or shell provider
            yield index, completion
            continue
        if index in seen or not 0 <= index < len(pending):
            raise ValueError("Unexpected check family completion")
        seen.add(index)
        position, item = pending[index]
        if position not in owners:
            yield position, completion
            continue
        fragment = item[-1]
        base, jobs, done, reused = owners[position]
        cases = opening_case_returns(fragment, completion)
        for job, result in cases:
            ticket = job["ticket"]
            if (ticket in done or result.get("ticket") != ticket or type(result.get("pass_lines")) is not int
                    or result["pass_lines"] < 0 or result["status"] and not isinstance(result.get("error"), str)):
                raise ValueError("Duplicate or substituted check ticket")
            if checkpoint and not result["status"]:
                checkpoint(base, job, result)
            done[ticket] = result
            if result["status"]:
                failed.append(job["key"])
            evidence = Path(base[1]["key"]) / "parts" / job["key"] / "output.log"
            case_update(result, "returned", evidence, case=job["key"],
                        coverage=dict(required=len(jobs), returned=len(done)-reused, reused=reused),
                        first_failure=failed[0] if failed else None)
        if isinstance(completion, OpeningCompletion) and completion.status not in (0, 1):
            interruption = completion.interrupted or {}
            evidence = Path(base[1]["key"]) / ("packet-" + fragment["ticket"].lower() + ".log")
            case_update(dict(base[1], lastKnown=interruption.get("lastKnown"), seconds=interruption.get("seconds"),
                             status=completion.status), "timed-out" if completion.status == 124 else "interrupted",
                        evidence, case=interruption.get("key"),
                        coverage=dict(required=len(jobs), returned=len(done)-reused, reused=reused),
                        first_failure=failed[0] if failed else interruption.get("key"))
            raise RuntimeError(f"Opening packet stopped with status {completion.status}")
        if len(done) == len(jobs):
            yield position, joined_family(base, jobs, done)


def opening_case_returns(fragment, completion):
    if "members" not in fragment:
        return [(fragment, checked_completion(completion))]
    if not isinstance(completion, OpeningCompletion) or type(completion.status) is not int:
        raise ValueError("Missing opening packet completion")
    members = fragment["members"]
    results = [checked_completion(case) for case in completion.cases]
    status = [row["status"] for row in results]
    if (len(results) > len(members) or completion.status == 0 and len(results) != len(members)
            or status != [0] * (len(results) - int(completion.status == 1)) + ([1] if completion.status == 1 else [])
            or any(result["native"] or result.get("ticket") != job["ticket"]
                   for job, result in zip(members, results))):
        raise ValueError("Incomplete or substituted opening packet completion")
    return list(zip(members, results))


def stop_submissions(result, *, official=False):
    """Finish independent local cases. Retain official drain and stop on lost workers."""
    if isinstance(result, OpeningCompletion):
        if not official or type(result.status) is not int:
            raise ValueError("Unexpected opening packet completion")
        return result.status != 0  # Settle the proved prefix before reporting an interruption.
    if isinstance(result, CaseEvidenceRejection):
        if official:
            raise ValueError("Unexpected official case evidence rejection")
        return False
    if type(result) is int:  # Independent check provider exit.
        code = result if official else 0
    else:
        row = checked_completion(result)
        code = row["status"] if official or "ticket" in row else 0
        if not official and (
                code == 1 and row.get("failedCase")
                or code == 124 and row.get("wallTimeout") is True
                or code == 1 and not row.get("wallTimeout")
                and type(row.get("pass_lines")) is int and row["pass_lines"] == 0
                and not row.get("recorded")
                and isolation.valid_wait_expired(row.get("slotWaitExpired"))):
            return False
    if not code:
        return False
    if code not in (-signal.SIGABRT, 128+signal.SIGABRT) and not 0 < code < 124:
        raise RuntimeError(f"Check worker stopped with status {code}")
    return True


def direct_cases(cases, width, *, official=False):
    pending = iter(item for _, item in cases)
    stopped = False
    def take():
        item = None if stopped else next(pending, None)
        if isinstance(item, tuple) and len(item) in (7, 8):
            row = item[1]
            jobs = item[-1].get("members", [item[-1]]) if len(item) == 8 else []
            if jobs:
                for job in jobs:
                    case_update(row, "submitted", case_folder(Path(), row, job) / "output.log", case=job["key"])
            else:
                case_update(row, "submitted", Path(row["key"]) / "output.log")
        return item
    with completion_stream(submissions.completed(submit, take, width)) as completed:
        for index, result in completed:
            stopped = stop_submissions(result, official=official) or stopped
            yield index, result


def stage_cases(assembly, jobs, names, runtime, opts, catalogue=None):
    parent = os.environ.get("CROSSING_RECORD_DIR")
    if parent:
        target = Path(parent)
        if not target.is_absolute() or target.resolve() != target:
            raise ValueError("Expected an absolute private Stage recording directory")
        target.mkdir(mode=0o700, parents=True, exist_ok=True)
        if target.stat().st_mode & 0o077 or target.stat().st_uid != os.getuid():
            raise ValueError("Expected a private Stage recording directory")
    records = Path(tempfile.mkdtemp(prefix="Crossing-Stage-records-", dir=parent or None)).resolve()
    print("Stage recordings", records, flush=True)
    if any(job["suite"] == "SCALE_OPENING" for job in jobs):
        (records / "SCALE_OPENING" / "parts").mkdir(mode=0o700, parents=True)
    for job in jobs:
        for member in job.get("members", [job]):
            print("Stage due", member["key"], member["ticket"], flush=True)
        args = ["suite", job["suite"]]
        key = job["key"] if job["command"] in (STAGE_DEFAULTS, STAGE_REUSE) else job["suite"]
        row = dict(key=key, args=args, inputs={})
        required = {path: runtime[str(path.relative_to(PROJECT))]
                    for path in runtime_files(args, names, opts.allow_native, job, catalogue=catalogue)}
        yield assembly, row, records, opts, names, required, args, job


def run_stage_cases(cases, width, compiled):
    due = [job for case in cases for job in case[-1].get("members", [case[-1]])]
    expected = {job["ticket"]: job for job in compiled}
    if (len(due) != len(compiled) or len(due) != len(expected)
            or len(due) != len({job["key"].casefold() for job in due})
            or {job["ticket"]: job for job in due} != expected):
        raise ValueError("Missing, duplicate or substituted compiled Stage work")
    seen, accepted, failures, opening_controls = set(), set(), [], set()
    with completion_stream(direct_cases(list(enumerate(cases)), width, official=True)) as completed:
        for index, completion in completed:
            if type(index) is not int or not 0 <= index < len(cases) or index in seen:
                raise ValueError("Invalid Stage completion")
            seen.add(index)
            _, row, records, _, names, _, args, fragment = cases[index]
            for job, result in opening_case_returns(fragment, completion):
                key, ticket = job["key"], job["ticket"]
                folder = case_folder(records, row, job)
                log = folder / "output.log"
                if (ticket in accepted or any(result.get(k) != v for k, v in row.items())
                        or result["ticket"] != ticket or result["output"] != str(log)
                        or result["native"] is not case_uses_host(args, names, job)
                        or log.resolve(strict=True) != log or not log.is_file()):
                    raise ValueError("Substituted Stage result")
                print("Stage check", key, "exit", result["status"], flush=True)
                with log.open("rb") as output:
                    shutil.copyfileobj(output, sys.stdout.buffer)
                sys.stdout.flush()
                if result["status"]:
                    failures.append(key)
                elif controls := job.get("opening_controls"):
                    hosts = []
                    check_case_log(log, result, hosts=hosts)
                    verify_host_evidence(folder, hosts)
                    markers = [f"OPENINGS shared {controls}", f"STAGE verified {key} {ticket}"]
                    if (log.read_text().splitlines() != markers
                            or not same_simulation(result["simulation"], simulation(folder, False, []))):
                        raise ValueError("Missing or substituted Stage opening reuse")
                else:
                    hosts = []
                    evidence, _ = family_log(log, job, 0, result["log"], hosts=hosts)
                    verify_host_evidence(folder, hosts)
                    if (not same_timing(result, evidence) or any(result[k] != v for k, v in evidence.items())
                            or not same_simulation(result["simulation"], simulation(folder, result["native"], evidence["recorded"]))):
                        raise ValueError("Changed Stage case assertions or histories")
                    if job["suite"] == "SCALE_OPENING":
                        opening_controls.add(opening_case_proof(log, job, evidence["recorded"]))
                    elif key.startswith("SCALE.OpeningProfile."):
                        from checkout_checks import opening_profile_authority
                        opening_profile_authority(log, key)
                accepted.add(ticket)
            if isinstance(completion, OpeningCompletion) and completion.status not in (0, 1):
                raise RuntimeError(f"Opening packet stopped with status {completion.status}")
    if failures:
        for job in due:
            if job["ticket"] not in accepted:
                print("Stage cancelled", job["key"], job["ticket"], flush=True)
        raise ValueError("Stage checks failed: " + ", ".join(failures))
    if accepted != expected.keys():
        raise ValueError("Missing Stage checks")
    if any(job["suite"] == "SCALE_OPENING" for job in due):
        if len(opening_controls) != 1:
            raise ValueError("Stage opening controls differ")
        return opening_controls.pop()


def verify_stage_opening_controls(assembly, env, controls):
    # Use the compiled control owner. This dispatch only checks the identity,
    # it does not execute or credit a gameplay case.
    prefix = ["--purpose", "official", *STAGE_REUSE]
    owner, = [job for job in discover_jobs(assembly, prefix, env=env) if job["openings"]]
    ticket, key = owner["ticket"], owner["key"]
    proof = isolation.command(["dotnet", assembly, *prefix, ticket, controls], cwd=PROJECT,
                              env=env, stdout=subprocess.PIPE, check=True, timeout=30).stdout
    if proof.splitlines() != [f"OPENINGS shared {controls}".encode(), f"STAGE verified {key} {ticket}".encode()]:
        raise ValueError("Stage opening controls differ from the compiled owner")


def stage(opening_receipt=None):
    """Prepare the official defaults, then use the ordinary scenario workers."""
    os.umask(0o077)
    # Keep the existing long Stage queue window and the same resource limits.
    wait = 5400
    with isolation.producer("stage-checks", PROJECT) as owner, release_source("official"), \
            tempfile.TemporaryDirectory(prefix="crossing-defaults-") as scratch:
        if isolation._inherited():
            raise ValueError("Stage checks require independent worker reservations")
        root = Path(scratch).resolve()
        opts = argparse.Namespace(purpose="official", allow_native=True, wait=wait, timeout=None,
                                  frozen_root=root, opening_pair=None)
        isolation.preflight("native", descendants=True)
        isolation.require_counter_access("native")
        toolchain.resolve("check", PROJECT)
        managed.sdk(PROJECT)
        with isolation.slot("managed", wait) as lease, ExitStack() as preparation:
            if (lease.get("pressure") or {}).get("degraded") is not False:
                raise ValueError("Stage checks require full host counters")
            isolation.command(["./Tools/check.sh", "spelling"], check=True)
            for test in ("test_scale", "test_measure", "check_figures", "test_figures"):
                isolation.command(["./Tools/python.sh", "-B", "Tools/" + test + ".py"], check=True)
            managed.require_host(PROJECT)
            controls = None
            if opening_receipt is not None:
                source = inputs(restore=True)
                dll = Path(source["profile"]["TargetPath"])
                if not dll.is_relative_to(TESTS / "bin") or dll.name != "Checks.dll" or dll.resolve() != dll:
                    raise ValueError("Unexpected Stage Checks target")
                controls, outputs = stage_openings(Path(opening_receipt), dll, source)
            else:
                dll, build = preparation.enter_context(prepare(wait=wait))
                source, outputs = build["source"], build["outputs"]
            for name, expected in outputs.items():
                freeze(PROJECT / name, root / name, expected)
            assembly = root / dll.relative_to(PROJECT)
            env = case_environment()
            names, _ = discovery.suites(assembly, env=env)
            command = STAGE_REUSE if controls is not None else STAGE_DEFAULTS
            jobs = [dict(job, command=command, opening_controls=controls if job["openings"] else None)
                    for job in discover_jobs(assembly, ["--purpose", "official", *command], env=env)]
            compiled = jobs.copy()
            if controls is None:
                opening = stage_opening_jobs(assembly, env)
                compiled.extend(opening)
                jobs.extend(opening_packets(opening, opts))
            catalogue = situation_catalogue(runtime=True)
            bindings = [situation_bindings(["suite", job["suite"]], catalogue, job) for job in jobs]
            required = {path for job in jobs for path in runtime_files(
                ["suite", job["suite"]], names, True, job, catalogue=catalogue)}
            runtime = hashes(required)
            for name, expected in runtime.items():
                freeze(PROJECT / name, root / name, expected, PROJECT / name == HOST)
            cases = list(stage_cases(assembly, interleave(jobs, lambda job: job), names, runtime, opts, catalogue))
        print("Stage inputs frozen", flush=True)
        fresh_controls = run_stage_cases(cases, submissions.width(None, *(job["resource"] for job in jobs)), compiled)
        with isolation.slot("native", wait) as lease:
            if (lease.get("pressure") or {}).get("degraded") is not False:
                raise ValueError("Stage checks require full host counters")
            managed.require_host(PROJECT)
            if fresh_controls is not None:
                verify_stage_opening_controls(assembly, env, fresh_controls)
            current = situation_catalogue(runtime=True)
            if (source != inputs() or outputs != siblings(dll) or runtime != hashes(required)
                    or bindings != [situation_bindings(["suite", job["suite"]], current, job) for job in jobs]
                    or any((root / name).resolve() != root / name or digest(root / name) != expected
                           for name, expected in {**outputs, **runtime}.items())):
                raise ValueError("Stage inputs or runtime changed during checks")
        owner["result"] = 0
        return owner["result"]


def submission_order(rows, names, width, prior=None):
    """Start long independent cases early. Positions in the plan never change."""
    order = list(range(len(rows)))
    if width == 1 or width >= len(rows):
        return order
    # A comparison has an ordered, verified cohort. Ignore queue time and
    # only use timings for dispatch, never for outcome or coverage checks.
    if prior:
        times = [row["timing"].get("run_s") if isinstance(row.get("timing"), dict) else None for row in prior]
        if len(times) == len(rows) and all(type(t) in (int, float) and 0 < t < math.inf for t in times):
            return sorted(order, key=times.__getitem__, reverse=True)
    # The full profile's longest cases operate live hosts. Use the registered
    # policy instead of copying the suite names or timings into this runner.
    def live(index):
        args = rows[index]["args"]
        return args[0] == "suite" and names[args[1]]["recording"] == "Host"
    return sorted(order, key=live, reverse=True)


def execute(items, rows, status, receipt, prior, start, order=None, *, native_cases, schedule=None, accepted=None,
            restore=None, checkpoint=None):
    """Persist completed cases in planned order even on an interrupted run."""
    if order is None:
        order = list(range(len(rows)))
    results = {}
    pair = checked_opening_pair(rows, status)
    families = status.get("families", {})
    opening_coverage = None
    if status.get("purpose") == "official" and any(
            job.get("openings") is True and ".OpeningDeliveries." in job["key"]
            for jobs in families.values() for job in jobs):
        from checkout_checks import opening_inventory, record
        opening_coverage = opening_inventory(record(PROJECT / "Tools/checkout_inventory.json"),
                                             OPENING_SUITES | {"STANDARD"})
    prefix = 0
    reported = set()

    def settled(row):
        return not pair or row["key"] != pair[1] or row["status"] or "openings" in row

    # The check dispatcher can schedule this same frozen batch in phases
    # alongside other providers. Only this loop accepts and publishes cases.
    if schedule:
        ordered = zip((rows[i]["key"] for i in order), items, strict=True)
        completed = (schedule(ordered, status["jobs"], checkpoint=checkpoint) if checkpoint else
                     schedule(ordered, status["jobs"]))
    else:
        official = status.get("purpose") == "official"
        completed = run_families(list(enumerate(items)),
                                 lambda jobs: direct_cases(jobs, status["jobs"], official=official),
                                 restore=restore, checkpoint=checkpoint)
    with completion_stream(completed) as results_stream:
        for position, completion in results_stream:
            if type(position) is not int or not 0 <= position < len(order):
                raise ValueError("Unexpected submission position")
            i = order[position]
            result = checked_completion(completion)
            if result["native"] is not (rows[i]["key"] in native_cases):
                raise ValueError("Substituted native activation for " + rows[i]["key"])
            if (i in results or "openings" in result or "ticket" in result
                    or type(result.get("pass_lines")) is not int or result["pass_lines"] < 0
                    or result["status"] and not isinstance(result.get("error"), str)
                    or any(result.get(k) != v for k, v in rows[i].items())
                    or ("tickets" in result) != (result["key"] in families)
                    or result["args"][0] == "suite" and not result["status"] and result["pass_lines"] < 1):
                raise ValueError("Duplicate, unexpected or substituted case result")
            folder = receipt.parent / result["key"]
            if result.get("output") != str(folder / "output.log"):
                raise ValueError("Missing or substituted case output")
            verify_settled_case(folder, families.get(result["key"]), result)
            result = {key: value for key, value in result.items() if key != "output"}
            if prior:
                for field in ("status", "pass_lines", "recorded", "inputs", "outcome", "simulation", "assertions"):
                    current_value = (comparable_simulation(result.get(field), result.get("native"))
                                     if field == "simulation" else result.get(field))
                    prior_value = (comparable_simulation(prior[i].get(field), prior[i].get("native"))
                                   if field == "simulation" else prior[i].get(field))
                    if (field in prior[i] or field == "assertions" and field in result) and current_value != prior_value:
                        result.setdefault("error", f"{field} differs from reference")
                        result["status"] = result["status"] or 1
                        if field == "inputs":
                            result["changedDependency"] = changed_case_input(prior[i][field], result[field])
            if not pair:
                independent_openings(result, receipt.parent, families.get(result["key"]),
                                     coverage=opening_coverage, fresh=True)
            if pair and result["key"] in pair:
                available = {row["key"]: row for row in (*results.values(), result) if row["key"] in pair}
                if len(available) == 2:
                    joined_openings(available, receipt.parent, pair, families, coverage=opening_coverage, fresh=True)
                elif result["key"] == pair[0] and not result["status"]:
                    opening_witness(result, receipt.parent, "verified", families.get(pair[0]))
            results[i] = result
            status["results"] = [results[k] for k in sorted(results) if settled(results[k])]
            # --first always means the first failed selector, not the fastest one.
            while prefix in results and settled(results[prefix]):
                row = results[prefix]
                if row["status"] and "firstFailure" not in status:
                    status.update(firstFailure=row["key"], firstFailureSeconds=time.monotonic()-start)
                    log = receipt.parent / row["key"] / "output.log"
                    diagnostic = row.get("primaryFailure", {})
                    wait_expired = row.get("slotWaitExpired")
                    summary = (diagnostic.get("assertion") or diagnostic.get("message") or diagnostic.get("reason")
                               or (f"Slot wait expired ({wait_expired['resource']}: {wait_expired['reason']})"
                                   if isolation.valid_wait_expired(wait_expired) else None)
                               or ("Wall timeout" if row["status"] == 124 else f"Status {row['status']}"))
                    print(f"First failure {row['key']}: {summary}\n{log}", file=sys.stderr)
                prefix += 1
            atomic(receipt, status)
            if accepted is not None:
                accepted(status["results"], status.get("families", {}))
            coverage = dict(required=len(rows), settled=len(status["results"]))
            for row in status["results"]:
                key = row["key"]
                if key not in reported:
                    reported.add(key)
                    case_update(row, "settled", Path(key) / "output.log", coverage=coverage,
                                first_failure=status.get("firstFailure"))
            if settled(result):
                print(result["key"], result["status"], result["pass_lines"], flush=True)
            else:
                case_update(result, "awaiting-opening", Path(result["key"]) / "output.log", coverage=coverage)
    if prefix != len(rows) or workload(status["results"]) != status["workload"]:
        raise ValueError("Incomplete batch workload")
    if opening_coverage is not None and opening_coverage["executedPartition"] is not None:
        status["openingCoverage"] = opening_coverage
    return status["results"]


def batch(argv, *, schedule=None, registry=discovery.suites, accepted=None):
    parser = argparse.ArgumentParser(prog="Tools/scenario.sh batch", description=__doc__, allow_abbrev=False)
    purpose_options(parser)
    parser.add_argument("--out", required=True, type=Path, help="New private results directory")
    parser.add_argument("--plan", type=Path, help="JSON array of {key, args} scenario commands")
    parser.add_argument("--retry", type=Path, help="Retry failed commands or unfinished local family cases")
    parser.add_argument("--first", action="store_true", help="Retry only the first failure")
    parser.add_argument("--compare", type=Path, help="Verify the same ordered cohort and outcomes")
    parser.add_argument("--allow-native", type=int, choices=(0, 1), default=0)
    parser.add_argument("--no-build", action="store_true", help="Reject a stale or absent build")
    parser.add_argument("--jobs", type=submissions.jobs, help="Maximum concurrent submissions. Use 1 for serial order.")
    parser.add_argument("--timeout", type=float, default=3600, help="Wall seconds per command")
    submissions.add_wait(parser)
    parser.add_argument("keys", nargs="*")
    opts = parser.parse_args(argv)
    parse_purpose(opts)
    if not 0 < opts.timeout <= 86400 or opts.first and not opts.retry:
        parser.error("Invalid timeout or --first without --retry")
    if opts.purpose == "local":
        if opts.plan:
            calls = [row["args"] for row in toolchain.read(opts.plan)]
        elif opts.retry:
            data = runner.read(opts.retry)
            rows = retry_rows(data) if schedule is None else data["results"]
            calls = [row["args"] for row in rows if row["status"]]
            if opts.first:
                calls = calls[:1]
        else:
            calls = [["suite", key] for key in opts.keys]
        require_scope(opts.purpose, requested_suites(calls))
    with ExitStack() as stack:
        owner = stack.enter_context(isolation.output_producer("scenario-batch", opts.out))
        source = stack.enter_context(release_source(opts.purpose))
        if opts.purpose == "local" and opts.retry and schedule is None and local_family_plan(data):
            stack.enter_context(isolation.producer("scenario-family-retry", opts.retry.resolve().parent))
        opts.release_source = source
        owner["result"] = _batch(opts, schedule=schedule, registry=registry, accepted=accepted)
        return owner["result"]


def _batch(opts, *, schedule, registry, accepted):
    isolation.require_counter_access("native")
    start = time.monotonic()
    out = opts.out.resolve()
    out.mkdir(mode=0o700, parents=True, exist_ok=False)
    with tempfile.TemporaryDirectory(prefix=".runtime-", dir=out) as temporary:
        runtime = Path(temporary) / "checks"
        with prepare(opts.no_build, wait=opts.wait) as (dll, build):
            build["harness"] = harness()
            build["catalogue"] = projections.check(PROJECT)[0]
            for name, expected in build["outputs"].items():
                file = PROJECT / name
                freeze(file, runtime / file.relative_to(dll.parent), expected)
            frozen = runtime / dll.name
            names, _ = registry(frozen)
        return run_batch(opts, start, out, dll, build, frozen, names, schedule=schedule, accepted=accepted)


def run_batch(opts, start, out, dll, build, frozen, names, *, schedule, accepted=None):
    from workspace import SITUATION_CATALOGUE, SITUATIONS

    target = str(dll.relative_to(PROJECT))
    purpose = getattr(opts, "purpose", "local")
    source = opts.retry or opts.compare
    archived = old_build = None
    if opts.retry and purpose == "local" and schedule is None and local_family_plan(data := runner.read(source)):
        parent, prior, archived, old_build = local_family_reference(source, target, interrupted=not data["complete"])
    else:
        parent, prior = reference(source, target) if source else (None, None)
    plan = digest(opts.plan) if opts.plan else None
    rows = cohort(opts, names, prior)
    require_scope(purpose, requested_suites(row["args"] for row in rows))
    copies = {}
    commands = [freeze_inputs(row, frozen.parent.parent / "inputs", copies) for row in rows]
    prefix = Path(SITUATIONS).relative_to("Crossing").as_posix() + "/"

    def command_inputs(row):
        match row["args"][0]:
            case "suite":
                return {key: value for key, value in row["inputs"].items()
                        if not key.startswith(prefix) and key != SCENARIO_SOURCE_INDEX}
            case "regress":
                return regression_bundle_inputs(row)
            case _:
                return row["inputs"]

    if opts.compare and workload(rows) != workload([dict(row, inputs=command_inputs(row)) for row in prior]):
        for previous, row in zip(prior, rows, strict=True):
            if previous["inputs"] != row["inputs"]:
                changed = changed_case_input(previous["inputs"], row["inputs"])
                case_update(dict(row, changedDependency=changed), "blocked", None,
                            coverage=dict(required=len(rows), settled=0))
                break
        raise ValueError("Changed batch workload or input hashes")
    opts.opening_pair = opening_pair(rows)
    families = suite_jobs(rows, frozen, names, opts) if any(r["args"][0] == "suite" for r in rows) else {}
    use_catalogue = any(requested_suites([row["args"]]) for row in rows)
    catalogue = situation_catalogue(runtime=True) if use_catalogue else {}
    bindings = {r["key"]: situation_bindings(r["args"], catalogue) for r in rows}
    def route_runtime(index, situations):
        required, family_runtime = {}, {}
        for row in rows:
            key, args = row["key"], row["args"]
            jobs = families.get(key)
            if jobs:
                if not bindings[key].keys() <= {job["key"] for job in jobs}:
                    raise ValueError(f"Saved situation catalogue differs from compiled cases for {key}")
                for job in jobs:
                    family_runtime[job["key"]] = tuple(runtime_files(
                        args, names, opts.allow_native, job, catalogue=situations, source_index=index))
                required[key] = {p for job in jobs for p in family_runtime[job["key"]]}
            else:
                required[key] = set(runtime_files(args, names, opts.allow_native,
                                                  catalogue=situations, source_index=index))
        return required, family_runtime

    source_index = scenario_source_index() if use_catalogue else None
    required, family_runtime = route_runtime(source_index, catalogue)
    opts.family_runtime = family_runtime
    runtime = {file for files in required.values() for file in files}
    if HOST in runtime:
        managed.require_host(PROJECT)
    build["runtime"] = hashes(runtime)
    pinned = {file: build["runtime"][str(file.relative_to(PROJECT))] for file in runtime}

    def runtime_hashes(files):
        return {str(file.relative_to(PROJECT)): pinned[file] for file in files}

    # A sibling may still consume a file removed from this case, leaving
    # the aggregate runtime hashes unchanged.
    build["familyRuntime"] = {case: fingerprint(runtime_hashes(files))
                              for case, files in family_runtime.items()}
    situation_rows = {case: ids for binding in bindings.values() for case, ids in binding.items()}
    if situation_rows:
        build["situations"] = situation_rows
    for row in rows:
        key = row["key"]
        suite = row["args"][0] == "suite"
        if binding := bindings[key]:
            saved = {path: digest for path, digest in runtime_hashes(required[key]).items() if path.startswith(prefix)}
            if suite:
                row["inputs"].update(saved)
            row["inputs"][Path(SITUATION_CATALOGUE).relative_to("Crossing").as_posix()] = (
                fingerprint(binding if suite else [binding, saved]))
        if suite or automatic(row["args"]):
            jobs = families.get(key)
            scopes = ({job["key"]: family_runtime[job["key"]] for job in jobs} if jobs else {key: required[key]})
            authored = {case: runtime_hashes(file for file in files if file.is_relative_to(PROJECT / SCENARIO_SOURCES))
                        for case, files in scopes.items()}
            if any(authored.values()):
                # Bind the selected source paths and bytes per case without
                # requiring identical builds when comparing behavior.
                row["inputs"][SCENARIO_SOURCE_INDEX] = fingerprint(authored)
    requested = workload(rows)
    if opts.compare and requested != workload(prior):
        for previous, row in zip(prior, rows, strict=True):
            if previous["inputs"] != row["inputs"]:
                case_update(dict(row, changedDependency=changed_case_input(previous["inputs"], row["inputs"])),
                            "blocked", None, coverage=dict(required=len(rows), settled=0))
                break
        raise ValueError("Changed batch workload or fixture inputs")
    atomic(out / "build.json", build)
    receipt = out / "receipt.json"
    if opts.compare:
        for row in prior:
            if set(row.get("assertions", {})) != {job["key"] for job in families.get(row["key"], [])}:
                raise ValueError("Changed executable cases for " + row["key"])
    units = sum(len(families.get(row["key"], (None,))) for row in rows)
    resources = {"native", *(j["resource"] for jobs in families.values() for j in jobs)}
    status = dict(schema=BATCH_SCHEMA, purpose=purpose, releaseSource=opts.release_source, families=families,
                  source=fingerprint(build["source"]), assembly=digest(frozen), target=target,
                  harness=digest(Path(__file__)), build=digest(out / "build.json"), builds=build["builds"],
                  setupSeconds=time.monotonic()-start, wait=opts.wait, requested=len(rows), results=[], complete=False,
                  workload=requested, jobs=min(units, submissions.width(opts.jobs, *resources)))
    if opts.opening_pair:
        status["openingPair"] = list(opts.opening_pair)
    if source:
        mode = "compare" if opts.compare else "retry-first" if opts.first else "retry-all"
        status["prior"] = dict(path=str(source.resolve()), sha256=parent, mode=mode)
    if HOST in runtime:
        status["host"] = pinned[HOST]
    recovery = purpose == "local" and not opts.opening_pair
    if recovery:
        status.update(familyPlan=rows, familyProgress={})
    atomic(receipt, status)
    batch_row = dict(key="batch", args=["batch"])
    case_update(dict(batch_row, seconds=status["setupSeconds"]), "admitted", Path(receipt.name),
                coverage=dict(required=len(rows), casesRequired=units, settled=0))
    comparison = prior if opts.compare else None
    order = submission_order(rows, names, status["jobs"], comparison)
    def item(i):
        key = rows[i]["key"]
        base = (frozen, rows[i], out, opts, names, {p: pinned[p] for p in required[key]}, commands[i])
        return (*base, families[key]) if key in families else base
    items = (item(i) for i in order)
    native_cases = frozenset(key for key, files in required.items() if HOST in files)

    def verify_scope():
        if HOST in runtime:
            managed.require_host(PROJECT)
        current = situation_catalogue(runtime=True) if use_catalogue else {}
        current_bindings = {row["key"]: situation_bindings(row["args"], current) for row in rows}
        current_index = scenario_source_index() if use_catalogue else None
        if route_runtime(current_index, current) != (required, family_runtime):
            raise ValueError("Scenario input selection changed during batch. Results remain unsealed.")
        if (inputs() != build["source"] or siblings(dll) != build["outputs"] or harness() != build["harness"]
                or projections.check(PROJECT)[0] != build["catalogue"]
                or source and parent != digest(source)
                or opts.plan and plan != digest(opts.plan)
                or digest(out / "build.json") != status["build"]
                or hashes(runtime) != build["runtime"]
                or current_bindings != bindings
                or any(projections.digest(file) != expected or projections.digest(copy) != expected
                       for file, (copy, expected) in copies.items())
                or any(digest(frozen.parent / (PROJECT / name).relative_to(dll.parent)) != expected
                       for name, expected in build["outputs"].items())):
            raise ValueError("Source, input, profile or binary changed during batch. Results remain unsealed.")

    def checkpoint(base, job, result):
        row = base[1]
        native = job.get("privateHost") is True
        path = out / row["key"] / "parts" / job["key"] / "output.log"
        if (result["native"] is not native or result.get("output") != str(path)
                or any(result.get(k) != v for k, v in row.items())):
            raise ValueError("Changed local family result")
        hosts = []
        evidence, assertions = family_log(path, job, 0, result["log"], hosts=hosts)
        family_host_evidence(path.parent, job, hosts)
        histories = simulation(path.parent, native, evidence["recorded"])
        if not same_simulation(result["simulation"], histories) or any(result.get(k) != v for k, v in evidence.items()):
            raise ValueError("Changed local family evidence")
        status["familyProgress"].setdefault(row["key"], {})[job["ticket"]] = dict(
            log=evidence["log"], assertions=assertions, simulation=histories)

    def restore(base, jobs):
        row = base[1]
        key = row["key"]
        if archived["families"].get(key) != jobs:
            return {}
        prior_root = source.resolve().parent / key / "parts"
        proofs = archive_parts(archived, row, jobs)
        result = {}
        for job in jobs:
            ticket = job["ticket"]
            case = job["key"]
            if (ticket not in proofs or old_build.get("situations", {}).get(case) != situation_rows.get(case)
                    or old_build.get("familyRuntime", {}).get(case) != build["familyRuntime"][case]):
                continue
            folder = out / key / "parts" / job["key"]
            reused = restore_part(folder, prior_root / job["key"], job, row, proofs[ticket], parent)
            if reused is not None:
                checkpoint(base, job, reused)
                result[ticket] = reused
        return result

    changed = next((key for key in ("source", "outputs", "harness", "catalogue")
                    if old_build is not None and old_build.get(key) != build[key]), None)
    compatible = recovery and old_build is not None and changed is None
    if changed is not None:
        case_update(dict(batch_row, changedDependency=dict(kind=changed)), "invalidated-inputs", Path(receipt.name),
                    coverage=dict(required=len(rows), casesRequired=units, settled=0))
    try:
        results = execute(items, rows, status, receipt, comparison, start, order, native_cases=native_cases,
                          schedule=schedule, accepted=accepted, restore=restore if compatible else None,
                          checkpoint=checkpoint if recovery else None)
    except (UnfinishedFamily, ChildProcessError, InterruptedError, RuntimeError, KeyboardInterrupt) as error:
        case_update(dict(batch_row, seconds=time.monotonic()-start), "interrupted", Path(receipt.name),
                    coverage=dict(required=len(rows), settled=len(status["results"])),
                    first_failure=status.get("firstFailure"))
        rejected_direct = error.rejected_direct if isinstance(error, UnfinishedFamily) else ()
        if recovery and (rejected_direct or families and (schedule is None or status["familyProgress"])):
            try:
                verify_scope()
                if rejected_direct:
                    status["rejectedDirect"] = list(rejected_direct)
                atomic(receipt, status)
                (out / "retry.sha256").write_text(digest(receipt) + "\n")
                print(f"Tools/scenario.sh batch --retry {shlex.quote(str(receipt))} --out NEW_FOLDER", file=sys.stderr)
            except Exception as checkpoint_error:
                error.add_note(f"No local retry checkpoint: {checkpoint_error}")
        raise
    except (OSError, ValueError):
        case_update(dict(batch_row, seconds=time.monotonic()-start), "blocked", Path(receipt.name),
                    coverage=dict(required=len(rows), settled=len(status["results"])),
                    first_failure=status.get("firstFailure"))
        raise
    verify_scope()
    if any(row["args"][0] == "regress" and case_inputs(row["args"]) != regression_bundle_inputs(row)
           for row in results):
        raise ValueError("Case input changed during batch. Results remain unsealed.")
    for row in results:
        verify_settled_case(out / row["key"], families.get(row["key"]), row)
    status.pop("familyProgress", None)
    if not families:
        status.pop("familyPlan", None)
    status.update(complete=True, seconds=time.monotonic()-start,
                  failures=sum(bool(r["status"]) for r in results))
    atomic(receipt, status)
    (out / "receipt.sha256").write_text(digest(receipt) + "\n")
    case_update(dict(batch_row, seconds=status["seconds"], status=int(bool(status["failures"]))),
                "complete", Path(receipt.name), coverage=dict(required=len(rows), casesRequired=units, settled=len(results)),
                first_failure=status.get("firstFailure"))
    # A sealed failure authorizes retry without a partial verdict.
    if "firstFailure" in status:
        scope = " --purpose official" if purpose == "official" else ""
        print(f"Tools/scenario.sh batch{scope} --retry {shlex.quote(str(receipt))} --first --out NEW_FOLDER",
              file=sys.stderr)
        if next(row for row in results if row["key"] == status["firstFailure"])["native"]:
            print("This retry needs --allow-native 1. Review the local host and bundle before granting trust.",
                  file=sys.stderr)
    print(f"{len(results)} cases, {status['failures']} failed, {build['builds']} builds. {receipt}")
    return int(status["failures"] != 0)


def main(argv):
    os.umask(0o077)
    menu_digest = os.environ.pop("CROSSING_MENU_REPLAY_SHA256", None)
    parser = argparse.ArgumentParser(add_help=False, allow_abbrev=False)
    purpose_options(parser)
    opts, argv = parser.parse_known_args(argv)
    parse_purpose(opts)
    if argv[:1] == ["batch"]:
        return batch(["--purpose", opts.purpose, *argv[1:]])
    # Derive commands from the executable's help before reserving a build.
    text = (TESTS / "ScenarioCommand.cs").read_text()
    usage = re.search(r'const string Usage = @"((?:""|[^"])*)";', text)
    if not usage:
        raise ValueError("ScenarioCommand.Usage is missing")
    help_only = not argv or argv[0] in ("help", "--help", "-h")
    if not help_only and argv[0] not in re.findall(r"^(?:Tools/scenario\.sh | +)([a-z][a-z-]*)\b", usage[1], re.M):
        raise ValueError(f"Unknown scenario command {argv[0]}")
    if help_only or len(argv) == 2 and argv[1] in ("--help", "-h"):
        print(usage[1].replace('""', '"'))
        print("Tools/scenario.sh fixture capture SUITE.CASE [SUITE.CASE ...] --output NEW_FOLDER (one fresh candidate subdirectory per case when grouped)\n"
              "Tools/scenario.sh fixture capture-marker-group MANIFEST --output NEW_FOLDER\n"
              "Tools/scenario.sh fixture qualify-observed MANIFEST --output NEW_FOLDER\n"
              "Tools/scenario.sh fixture qualify-captured ORIGINAL_ROOT SUITE.CASE [SUITE.CASE ...] --output NEW_FOLDER\n"
              "Tools/scenario.sh fixture qualify-retired ORIGINAL_ROOT --relocation MAP SUITE.CASE [SUITE.CASE ...] --output NEW_FOLDER\n"
              "Tools/scenario.sh fixture convert-batch SUITE.CASE [SUITE.CASE ...] --output NEW_FOLDER\n"
              "Tools/scenario.sh fixture finish-captured ORIGINAL_ROOT SUITE.CASE [SUITE.CASE ...] --output NEW_FOLDER\n"
              "Tools/scenario.sh batch --out NEW_FOLDER [--jobs N] [--compare RECEIPT] SUITE... (batch --help for options)\n"
              "Long suites and their automatic reruns require --purpose official on sealed release inputs.")
        return 0
    require_scope(opts.purpose, requested_suites([argv]))
    if (argv[:1]==["fixture"] and len(argv)>1 and argv[1] in
            {"prepare","capture-markers","fork-marker","promote-marker","promote-observations"}
            and "--output" in argv):
        pos=argv.index("--output")
        if pos+1>=len(argv) or argv.count("--output")!=1:
            raise ValueError("Use one explicit fixture output")
        capture_destination(Path(argv[pos+1]))
    compare = argv[:2] == ["fixture", "compare"]
    capture = argv[:2] == ["fixture", "capture"]
    qualify = argv[:2] in (["fixture", "qualify-captured"],["fixture", "qualify-retired"])
    convert = argv[:2] == ["fixture", "convert-batch"]
    marker = capture_marker_group_inputs(argv) if argv[:2] == ["fixture","capture-marker-group"] else None
    finish = finish_captured_inputs(argv) if argv[:2] == ["fixture","finish-captured"] else None
    observed = observed_qualification_inputs(argv) if argv[:2] == ["fixture","qualify-observed"] else None
    qualification = qualification_inputs(argv) if qualify else None
    conversion = convert_batch_inputs(argv) if convert else None
    group = comparison_group_inputs(argv) if compare and len(argv) > 3 else None
    capture_group = capture_group_inputs(argv) if capture and len(argv) > 5 else None
    comparison = (capture_inputs(argv) if capture and capture_group is None else
                  comparison_inputs(argv) if compare and group is None else None)
    if (compare or capture or qualify or convert or marker is not None or finish is not None or observed is not None) and (opts.purpose != "local" or menu_digest is not None):
        raise ValueError("Saved case comparisons and captures are local checks only")
    with isolation.producer("scenario", PROJECT) as owner, release_source(opts.purpose):
        if argv[0] == "suite" or compare or capture or qualify or convert or marker is not None or finish is not None or observed is not None:
            isolation.require_counter_access("native")
        if menu_digest is not None and not isolation._inherited():
            code = invoke(None, argv, host_for(argv, {}), menu_digest=menu_digest)
        else:
            with prepare() as (dll, build):
                names = discovery.suites(dll)[0] if argv[:1] == ["suite"] else {}
            code = (qualify_captured_group(dll,build,observed[0],observed[1],resume=True,observed_witnesses=observed[2],observed_projections=observed[3]) if observed is not None else
                    finish_captured(dll,build,*finish) if finish is not None else
                    capture_marker_group(dll,build,*marker) if marker is not None else
                    convert_batch(dll, build, *conversion) if conversion is not None else
                    qualify_captured_group(dll, build, *qualification) if qualification is not None else
                    compare_situation_group(dll, build, capture_group[0], capture=capture_group[1]) if capture_group is not None else
                    compare_situation_group(dll, build, group) if group is not None else
                    compare_situation(dll, argv, comparison) if comparison is not None else
                    invoke(dll, argv, host_for(argv, names), purpose=opts.purpose))
        owner["result"] = code if code >= 0 else 128-code
        return owner["result"]


if __name__ == "__main__":
    try:
        sys.exit(main(sys.argv[1:]))
    except (OSError, ValueError, KeyError, TypeError, subprocess.SubprocessError) as exc:
        if isinstance(exc, ScenarioRefusal):
            exc.report()
        sys.exit(f"Scenario failed. {exc}")
