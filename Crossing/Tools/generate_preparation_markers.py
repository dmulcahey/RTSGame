"""Generate exact preparation marker source and execution manifests from compiler facts.

Only an explicit observation can establish a recorded cut. A static source
relation is not proof of execution, fixture qualification or predicate coverage.
Existing assertions and ordinary catalogue bindings are never rewritten.
"""
from __future__ import annotations

import argparse
from collections import Counter, defaultdict
from dataclasses import dataclass
from difflib import unified_diff
from pathlib import Path
from typing import Any
import json
import re

from convert_preparation import strict_json
from preparation_source import digest

IDENT = re.compile(r"[A-Za-z_]\w*\Z")
SITE = re.compile(r"(?:early|phase)-[a-z0-9]+-[0-9a-f]{12}\Z")
CTYPE = re.compile(r"(?:int|bool|global::Crossing\.[A-Za-z_]\w*(?:\.[A-Za-z_]\w*)*)\Z")
EXPR = re.compile(r"[A-Za-z_]\w*(?:\.[A-Za-z_]\w*)*\Z")
REGISTRY_END = "                return recipes;\n"
CLASS_START = "    public static partial class DuelChecks\n    {\n"


@dataclass(frozen=True)
class Selection:
    roots: dict[str, str]
    unresolved: tuple[str, ...]


def active_routes(inventory: dict[str, Any], ordinary_providers: set[str],
                  partitioned: set[tuple[str, str]]) -> dict[str, tuple[str, str]]:
    """Use admitted checkout route authority, never invented selector labels."""
    routes: dict[str, tuple[str, str]] = {}
    for key, provider, owner, path, admission, *_ in inventory["managedRoutes"]:
        if provider not in ordinary_providers or admission != "ordinary":
            continue
        children = inventory["managedProbeChildren"].get(owner, [owner])
        for suffix in children if (provider, owner) in partitioned else [owner]:
            case = provider + "." + suffix
            if case in routes:
                raise ValueError("Repeated admitted case: " + case)
            routes[case] = owner, path
    return routes


def graph_nodes(facts: dict[str, Any]) -> dict[str, dict[str, Any]]:
    if facts.get("schema") != 1 or facts.get("compilerErrors") != 0:
        raise ValueError("Unsupported or failed compiler facts")
    nodes = {row["id"]: row for row in facts["graphNodes"]}
    if len(nodes) != len(facts["graphNodes"]):
        raise ValueError("Repeated compiler method identity")
    if any(edge["from"] not in nodes for edge in facts["graphEdges"]):
        raise ValueError("Missing compiler call owner")
    return nodes


def select_roots(facts: dict[str, Any], routes: dict[str, tuple[str, str]],
                 canonical: set[str]) -> Selection:
    """Bind parameterless exact symbols and actual enumerated method groups.

    Parameterized lambda selectors without explicit source binding remain
    unresolved; graph reachability alone cannot infer their argument domain.
    """
    nodes = graph_nodes(facts)
    by_name: dict[str, list[str]] = defaultdict(list)
    outgoing: dict[str, list[dict[str, Any]]] = defaultdict(list)
    for row in nodes.values():
        if "()@" in row["id"]:
            by_name[row["declaringType"] + "." + row["name"]].append(row["id"])
    for edge in facts["graphEdges"]:
        if not edge["dynamicDispatch"]:
            outgoing[edge["from"]].append(edge)

    def exact(name: str) -> list[str]:
        return by_name.get("Crossing." + name, []) + by_name.get(name, [])

    def method_group_children(parent: str) -> list[str]:
        # The exact parent symbol calls an enumerator; enumerate only actual
        # resolved zero-argument method group references from that method.
        return [edge["to"] for call in outgoing[parent]
                if call["kind"] == "invocation" and call["to"] in nodes
                for edge in outgoing[call["to"]]
                if edge["kind"] == "method-group-reference" and edge["to"] in nodes
                and "()@" in edge["to"]]

    found: dict[str, list[str]] = defaultdict(list)
    unresolved = []
    for case, (owner, path) in sorted(routes.items()):
        suffix = case.split(".", 1)[1]
        candidates = exact(suffix)
        if not candidates and suffix.startswith(owner + "."):
            # Only an explicitly registered exact delegate under this original
            # owner can resolve a grouped selector; arbitrary suffixes cannot.
            parent = exact(owner)
            if len(parent) == 1:
                candidates = [child for child in method_group_children(parent[0])
                              if suffix == owner + "." + nodes[child]["name"]]
        if suffix == owner:
            candidates = [n for n in candidates if nodes[n]["path"] == path]
        candidates = sorted(set(candidates))
        if len(candidates) != 1:
            unresolved.append(case)
            continue
        found[candidates[0]].append(case)
    roots = {min(cases, key=lambda case: (case not in canonical,
                                          case.startswith("RIDGE_MANAGED."), case)): symbol
             for symbol, cases in found.items()}
    return Selection(roots, tuple(unresolved))


def marker_rows(facts: dict[str, Any], selection: Selection, mode: str,
                excluded: set[str]) -> tuple[list[dict[str, Any]], Counter[str]]:
    if mode not in ("early", "observation") or facts.get("schema") != 1 or facts.get("compilerErrors") != 0:
        raise ValueError("Unsupported compiler facts or mode")
    nodes = graph_nodes(facts)
    edges: dict[str, set[str]] = defaultdict(set)
    for row in facts["graphEdges"]:
        target = nodes.get(row["to"])
        if not target or row["dynamicDispatch"]:
            continue
        typ = target["declaringType"]
        if typ in ("Checks", "Crossing.Scenario", "Crossing.Duel") or typ.startswith("Crossing.Scenario."):
            continue
        edges[row["from"]].add(row["to"])

    def closure(root: str) -> set[str]:
        seen: set[str] = set()
        pending = [root]
        while pending:
            node = pending.pop()
            if node not in seen:
                seen.add(node)
                pending.extend(edges[node] - seen)
        return seen

    reachable = {key: closure(symbol) for key, symbol in selection.roots.items()
                 if key not in excluded}
    reasons: Counter[str] = Counter()
    rows = []
    for marker in facts["earlyFrontiers" if mode == "early" else "phaseMarkers"]:
        if marker["declaringType"] != "Crossing.DuelChecks" or marker.get("ownerSymbol") not in nodes:
            reasons["unsupported-owner"] += 1
            continue
        if not marker["liveAfterCompleteWithinBlock"] or marker["omitted"]:
            reasons["unsupported-liveouts"] += 1
            continue
        owner = marker["ownerSymbol"]
        cases = {case for case, seen in reachable.items() if owner in seen}
        if not cases:
            reasons["unbound-owner"] += 1
            continue
        # A directly bound leaf already visits this exact source site. Do
        # not also execute a transitive aggregate merely for observation.
        # No official aggregate/predicate coverage is inferred or retired.
        direct = {case for case in cases if selection.roots[case] == owner}
        if direct:
            cases = direct
        else:
            cases = {case for case in cases if not any(
                other != case and selection.roots[other] in reachable[case]
                and selection.roots[case] not in reachable[other]
                for other in cases)}
        rows.append({**marker, "cases": sorted(cases)})
        reasons["selected"] += 1
    return rows, reasons


def generate(root: Path, rows: list[dict[str, Any]]) -> dict[str, str]:
    """Produce only a private exact patch, registry and case observation schema."""
    groups: dict[str, list[tuple[int, dict[str, Any]]]] = defaultdict(list)
    origins: dict[str, str] = {}
    ids: set[str] = set()
    types: set[str] = set()
    cases: dict[str, list[str]] = defaultdict(list)
    registry: list[dict[str, Any]] = []
    for row in sorted(rows, key=lambda value: (value["path"], value["line"], value["site"])):
        path, site = row["path"], row["site"]
        if (not path.startswith("Crossing/Tests/") or Path(path).suffix != ".cs"
                or ".." in Path(path).parts or not SITE.fullmatch(site) or site in ids
                or not IDENT.fullmatch(row["game"]) or not row["cases"]):
            raise ValueError("Invalid or repeated marker origin")
        ids.add(site)
        file = root / path
        if file.is_symlink() or not file.resolve().is_relative_to(root.resolve()):
            raise ValueError("Linked marker source")
        if path not in origins:
            origins[path] = file.read_text()
        source = origins[path]
        anchor = row["anchor"]
        offset = sum(map(len, source.splitlines(keepends=True)[:row["line"]-1]))
        if (row["line"] <= 0 or digest(source) != row["sourceSha256"]
                or digest(anchor) != row["anchorSha256"]
                or source[offset:offset+len(anchor)] != anchor or not anchor.endswith("\n")):
            raise ValueError("Stale or ambiguous exact compiler anchor: " + site)
        if not all(CTYPE.fullmatch(value["type"]) and IDENT.fullmatch(value["name"])
                   and EXPR.fullmatch(value["expression"]) for value in row["outputs"]):
            raise ValueError("Unsupported typed compiler projection")
        if len({value["name"] for value in row["outputs"]}) != len(row["outputs"]):
            raise ValueError("Duplicate typed marker field")
        # Existing capture on this exact statement must not be inserted again.
        if "WantsPreparationMarker" in source[offset+len(anchor):offset+len(anchor)+180]:
            continue
        typ = "PreparationMarker" + site.rsplit("-", 1)[-1]
        if typ in source or typ in types:
            raise ValueError("Existing or repeated marker type")
        types.add(typ)
        registration = {"id": site, "shape": "global::Crossing.DuelChecks." + typ,
                        "boundary": row["qualification"], "ownerSymbol": row["ownerSymbol"],
                        "sourceSha256": row["sourceSha256"], "anchorSha256": row["anchorSha256"],
                        "outputs": row["outputs"], "cases": row["cases"]}
        registry.append(registration)
        groups[path].append((offset, row))
        for case in row["cases"]:
            cases[case].append(site)

    changes: dict[str, tuple[str, str]] = {}
    for path, markers in groups.items():
        source = origins[path]
        changed = source
        records = []
        for offset, row in reversed(markers):
            site = row["site"]
            typ = "PreparationMarker" + site.rsplit("-", 1)[-1]
            fields = ", ".join(value["type"] + " " + value["name"] for value in row["outputs"])
            args = ", ".join(value["expression"] for value in row["outputs"])
            records.append(f"        internal sealed record {typ}({fields});\n")
            indent = re.match(r"[ \t]*", row["anchor"])[0]
            end = offset + len(row["anchor"])
            if changed[offset:end] != row["anchor"]:
                raise ValueError("Overlapping marker anchors")
            code = (indent + f'if (Scenario.Situation.WantsPreparationMarker("{site}"))\n'
                    + indent + f'    Scenario.Situation.MarkPreparation("{site}",{row["game"]},new {typ}({args}));\n')
            changed = changed[:end] + code + changed[end:]
        if changed.count(CLASS_START) != 1:
            raise ValueError("Unexpected compiler marker DTO owner")
        changed = changed.replace(CLASS_START, CLASS_START + "".join(sorted(records)) + "\n", 1)
        changes[path] = source, changed

    if registry:
        path = "Crossing/Tests/ScenarioSaved.cs"
        source = (root / path).read_text()
        if source.count(REGISTRY_END) != 1 or any(f'"{row["id"]}"' in source for row in registry):
            raise ValueError("Changed or existing preparation registry")
        entries = "".join(
            f'                recipes.Add("{row["id"]}", DefineTimeline<{row["shape"]}>("{row["id"]}",\n'
            f'                    "Original compiler source boundary", markerCapture:true));\n'
            for row in sorted(registry, key=lambda value: value["id"]))
        changes[path] = source, source.replace(REGISTRY_END, entries + REGISTRY_END, 1)

    patch = "".join(f"diff --git a/{path} b/{path}\n" + "".join(unified_diff(
        before.splitlines(True), after.splitlines(True), fromfile="a/" + path, tofile="b/" + path))
        for path, (before, after) in sorted(changes.items()))
    dumps = lambda value: json.dumps(value, indent=2, sort_keys=True) + "\n"
    return {"source.patch": patch, "registry.json": dumps(registry),
            "cases.json": dumps({key: {"fixed": [], "occurrences": sorted(set(sites))}
                                  for key, sites in sorted(cases.items())})}


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("root", type=Path)
    parser.add_argument("facts", type=Path)
    parser.add_argument("output", type=Path)
    parser.add_argument("--mode", choices=("early", "observation"), default="early")
    parser.add_argument("--site", action="append", default=[])
    parser.add_argument("--exclude-case", action="append", default=[])
    parser.add_argument("--check", action="store_true")
    args = parser.parse_args()
    import checkout_checks
    import scenario

    facts = strict_json(args.facts.read_bytes())
    inventory = strict_json((args.root / "Crossing/Tools/checkout_inventory.json").read_bytes())
    partitioned = {(provider, owner) for _, provider, owner, *_ in inventory["managedRoutes"]
                   if provider in scenario.OWNER_BOUND_CASE_SUITES or owner in scenario.grouped_probes(provider)}
    routes = active_routes(inventory, set(scenario.RECORDED_CASE_SUITES), partitioned)
    review = checkout_checks.reviewed_gameplay(inventory, {row[0]: row[4] for row in inventory["managedRoutes"]})
    canonical = {row["selector"] for row in review["caseBindings"] if row.get("selector")}
    selection = select_roots(facts, routes, canonical)
    rows, reasons = marker_rows(facts, selection, args.mode, set(args.exclude_case))
    if args.site:
        requested = set(args.site)
        if len(requested) != len(args.site) or not requested <= {row["site"] for row in rows}:
            raise ValueError("Missing or repeated requested compiler site")
        rows = [row for row in rows if row["site"] in requested]
    outputs = generate(args.root, rows)
    outputs["summary.json"] = json.dumps({"mode": args.mode, "reasons": dict(reasons),
        "unresolvedSelectors": selection.unresolved, "status": "observation only; no qualification"},
        indent=2, sort_keys=True) + "\n"
    if args.check:
        if set(path.name for path in args.output.iterdir()) != set(outputs) or any(
                (args.output / name).read_text() != content for name, content in outputs.items()):
            raise SystemExit("Marker manifest differs; regenerate from current compiler facts.")
        return
    args.output.mkdir(parents=False, exist_ok=False)
    for name, content in outputs.items():
        (args.output / name).write_text(content)


if __name__ == "__main__":
    main()
