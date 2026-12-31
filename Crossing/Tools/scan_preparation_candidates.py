"""Discover preparation-conversion leads from the current reviewed gameplay inventory.

This lexical scan is not a C# compiler or a proof of fixture equivalence.
Only an exact, unchanged source anchor is suitable for an explicitly approved
conversion; all results require independent authority and assertion checks.
"""
from __future__ import annotations

import argparse
from collections import Counter, defaultdict
from hashlib import sha256
import json
from pathlib import Path
import re
import sys
from typing import Any

import checkout_checks
import workspace

HELPERS = (
    "DeployedMatch", "Match", "CrossingMatch", "CapacityGame", "AdminEconomy",
    "OpenCrossingSettlement", "RecoveryOpening", "LotGame", "ProjectRoad",
    "StandingServiceMatch", "ScaleBattle", "Scenario.Open",
)
# Keep source offsets while ignoring obvious C# comments and quoted literals.
# Unsupported language constructs are review leads, never rewrite authority.
MASK = re.compile(r'//[^\n]*|/\*.*?\*/|@"(?:""|[^"])*"|"(?:\\.|[^"\\])*"|\'(?:\\.|[^\'\\])*\'', re.S)
METHOD = re.compile(
    r'\b(?:private|internal|public)\s+static\s+(?:void|Duel)\s+(\w+)\s*\(([^()]*)\)\s*\{'
)
ASSIGNMENT = re.compile(
    r'\b(var|Duel)\s+(\w+|\([^=;{}]+\))\s*=\s*(' + "|".join(map(re.escape, HELPERS)) + r')\s*\('
)
DECLARING_TYPE = re.compile(r"\b(?:class|struct)\s+(\w+)\b[^;{}]*\{")
RETURN_TYPE = re.compile(
    r'\b(?:private|internal|public)\s+static\s+(Duel|\(Duel\s+\w+(?:,\s*int\s+\w+)+\))\s+(\w+)\s*\('
)
IDENTIFIER = re.compile(r"[A-Za-z_][A-Za-z0-9_]*")


def digest(text: str) -> str:
    return sha256(text.encode("utf-8")).hexdigest()


def mask_source(source: str) -> str:
    return MASK.sub(lambda match: " " * len(match.group()), source)


def close(text: str, start: int, opening: str, closing: str) -> int | None:
    depth = 1
    while start < len(text):
        depth += (text[start] == opening) - (text[start] == closing)
        start += 1
        if depth == 0:
            return start
    return None


def helper_shapes(sources: dict[str, str]) -> dict[str, dict[str, Any]]:
    """Read explicit return declarations; an overloaded or absent helper is unknown."""
    declarations: dict[str, list[dict[str, Any]]] = defaultdict(list)
    for path, source in sorted(sources.items()):
        for match in RETURN_TYPE.finditer(mask_source(source)):
            shape, name = match.groups()
            if name == "Open" and Path(path).name == "Scenario.cs":
                name = "Scenario.Open"
            if name not in HELPERS:
                continue
            types = ["Duel"] if shape == "Duel" else [part.strip().split()[0] for part in shape[1:-1].split(",")]
            declarations[name].append({
                "types": types, "path": path, "line": 1 + source.count("\n", 0, match.start()),
            })
    return {name: rows[0] for name, rows in declarations.items() if len(rows) == 1}


def scan_sources(sources: dict[str, str]) -> dict[str, list[dict[str, Any]]]:
    """Index only simple complete helper assignments inside named static methods."""
    shapes = helper_shapes(sources)
    index: dict[str, list[dict[str, Any]]] = defaultdict(list)
    for path, source in sorted(sources.items()):
        masked = mask_source(source)
        source_digest = digest(source)
        declaring_types = []
        for declaration in DECLARING_TYPE.finditer(masked):
            type_end = close(masked, declaration.end(), "{", "}")
            if type_end is not None:
                declaring_types.append((declaration.start(), type_end, declaration[1]))

        def line(offset: int) -> int:
            return 1 + source.count("\n", 0, offset)

        for method in METHOD.finditer(masked):
            end = close(masked, method.end(), "{", "}")
            if end is None:
                continue
            body = masked[method.end():end-1]
            hits = list(ASSIGNMENT.finditer(body))
            sites = []
            for hit in hits:
                absolute = method.end() + hit.start()
                call_end = close(masked, method.end() + hit.end(), "(", ")")
                if call_end is None:
                    continue
                tail = re.match(r"\s*;", masked[call_end:end])
                if tail is None:
                    continue
                finish = call_end + tail.end()
                anchor = source[absolute:finish]
                preceding = body[:hit.start()]
                declared, locals_text, helper = hit.groups()
                names = locals_text[1:-1].split(",") if locals_text.startswith("(") else [locals_text]
                names = [name.strip() for name in names]
                if not all(IDENTIFIER.fullmatch(name) for name in names):
                    continue
                shape = shapes.get(helper)
                types = shape["types"] if shape and len(shape["types"]) == len(names) else [None] * len(names)
                if declared == "Duel" and len(names) == 1:
                    types = ["Duel"]
                prefix_start = source.rfind("\n", 0, method.start()) + 1
                prefix_end = finish
                if source[finish:finish+1] == "\n":
                    prefix_end += 1
                first = not preceding.strip()
                prefix_anchor = source[prefix_start:prefix_end] if first else None
                sites.append({
                    "helper": helper,
                    "anchor": anchor,
                    "anchorSha256": digest(anchor),
                    "anchorUniqueInSource": source.count(anchor) == 1,
                    "assignmentLines": [line(absolute), line(finish-1)],
                    "assignmentOffsets": [absolute, finish],
                    "firstStatement": first,
                    "prefixAnchor": prefix_anchor,
                    "prefixAnchorSha256": digest(prefix_anchor) if prefix_anchor else None,
                    "prefixAnchorUniqueInSource": bool(prefix_anchor and source.count(prefix_anchor) == 1),
                    "captureShape": "tuple" if len(names) > 1 else "single",
                    "captureLocals": [{"name": name, "declaredOrHelperReturnType": kind}
                                      for name, kind in zip(names, types, strict=True)],
                    "helperReturnDeclaration": shape,
                    "semanticLiveOutsProven": False,
                    "prefixAssertionToken": bool(re.search(r"\b(?:Require|Assert|throw)\b", preceding)),
                    "prefixAssertionsProven": False,
                    "authority": {
                        "explicitGenerationOrPrivateDepositToken": bool(re.search(
                            r"\b(?:Random|WithPrivateDeposits|RidgeMap.Generate|TryRollBoard)\b",
                            anchor + source[method.end():absolute])),
                        "explicitSurveyArgument": "survey:" in anchor or "map:" in anchor,
                        "status": "capture-and-verify-realized-authority",
                    },
                })
            # Index *all* declarations, including those without candidates.
            # Duplicate method names must never become a unique source anchor
            # merely because only one overload happens to have a helper.
            enclosing = [item for item in declaring_types if item[0] < method.start() < end <= item[1]]
            declaring_type = max(enclosing, default=(0, 0, None), key=lambda item: item[0])[2]
            index[method[1]].append({
                "path": path, "sourceSha256": source_digest, "method": method[1],
                "declaringType": declaring_type,
                "methodLines": [line(method.start()), line(end-1)],
                "parameterless": not method[2].strip(),
                "candidateAssignmentCount": len(hits),
                "multipleOpens": len(hits) > 1,
                "indirectOpensProven": False,
                "existingSavedLoadInBody": "Scenario.Situation.Load" in body,
                "sites": sites,
            })
    return dict(index)


def manifest(report: dict[str, Any], route_files: dict[str, str],
             catalogue: dict[str, Any], sources: dict[str, str]) -> dict[str, Any]:
    index = scan_sources(sources)
    seen: set[tuple[str, str]] = set()
    candidates, excluded = [], []
    counts: Counter[str] = Counter()
    eligible = 0
    for row in sorted(report["caseBindings"], key=lambda row: (row["root"], row["predicate"])):
        identity = row["root"], row["predicate"]
        if identity in seen:
            raise ValueError("Duplicate original gameplay identity")
        seen.add(identity)
        if row["classification"] != "eligible-candidate":
            continue
        eligible += 1
        selectors = [row["selector"]] if row["selector"] else row.get("selectors", [])
        common = {
            "originalRoot": identity[0], "originalPredicate": identity[1],
            "classification": row["classification"], "selectors": selectors,
            "frozenSourceOwnerPath": route_files.get(row.get("executionRoot", identity[0])),
            "qualification": "unqualified",
        }
        if selectors and all(selector in catalogue for selector in selectors):
            excluded.append({**common, "category": "already-catalogue-bound"})
            counts["already-catalogue-bound"] += 1
            continue
        if any(selector in catalogue for selector in selectors):
            excluded.append({**common, "category": "mixed-existing-bindings"})
            counts["mixed-existing-bindings"] += 1
            continue
        # A literal predicate name is only a source lead, not a caller graph.
        # No fallback to a parent aggregate or case-insensitive guess.
        literal = row["predicate"].split("/")[0].split(".")[-1]
        matches = index.get(literal, [])
        if len(matches) != 1 or not matches[0]["sites"]:
            excluded.append({**common, "category": "no-unique-method-anchor"})
            counts["no-unique-method-anchor"] += 1
            continue
        method = matches[0]
        if method["existingSavedLoadInBody"]:
            excluded.append({**common, "category": "existing-saved-load"})
            counts["existing-saved-load"] += 1
            continue
        owner_matches = method["path"] == common["frozenSourceOwnerPath"]
        # A frozen aggregate owner may live in another file of the same partial
        # class. An exact executable selector naming this uniquely indexed
        # type and method is a stronger source lead than a file name.
        direct_selector = bool(len(selectors) == 1 and method["declaringType"] and
                               selectors[0].partition(".")[2] ==
                               f'{method["declaringType"]}.{method["method"]}')
        site = method["sites"][0]
        if not owner_matches and not direct_selector:
            category = "source-owner-review"
        elif not selectors:
            category = "partition-required"
        elif len(selectors) != 1:
            category = "multi-selector-review"
        elif method["multipleOpens"] or len(method["sites"]) != 1:
            category = "multi-open-review"
        elif not site["prefixAnchorUniqueInSource"]:
            category = "nonunique-or-nonprefix-review"
        elif site["captureShape"] == "single" and method["parameterless"] and site["firstStatement"] and (
                site["captureLocals"][0]["declaredOrHelperReturnType"] == "Duel"):
            category = "bounded-duel-prefix-candidate"
        else:
            category = "typed-live-out-or-prefix-review"
        counts[category] += 1
        candidates.append({**common, "category": category,
                           "sourceOwnerPathMatches": owner_matches, "directTypeMethodSelectorMatches": direct_selector,
                           "methodCandidate": method})
    if eligible != report["eligibleCandidates"]:
        raise ValueError("Reviewed eligible denominator differs from original identities")
    return {
        "schema": 1, "qualification": "discovery-only",
        "eligibleDenominator": eligible, "categories": dict(sorted(counts.items())),
        "candidateCount": len(candidates), "candidates": candidates, "excluded": excluded,
    }


def current_manifest(root: Path) -> dict[str, Any]:
    inventory_path = root / "Crossing/Tools/checkout_inventory.json"
    inventory = checkout_checks.record(inventory_path)
    catalogue = workspace.situation_catalogue(
        (root / workspace.SITUATION_CATALOGUE).read_bytes())
    routes = inventory["managedRoutes"]
    admissions = {row[0]: row[4] for row in routes}
    if len(admissions) != len(routes):
        raise ValueError("Duplicate managed route identity")
    report = checkout_checks.reviewed_gameplay(inventory, admissions)
    sources = {str(path.relative_to(root)): path.read_bytes().decode("utf-8")
               for path in sorted((root / "Crossing/Tests").glob("*.cs"))}
    return manifest(report, {row[0]: row[3] for row in routes}, catalogue, sources)


def write_manifest(data: dict[str, Any], output: Path | None) -> None:
    payload = json.dumps(data, indent=2, sort_keys=True) + "\n"
    if output is None:
        sys.stdout.write(payload)
    else:
        with output.open("x", encoding="utf-8") as file:
            file.write(payload)


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--output", type=Path, help="Write JSON to a new file; never replace existing output.")
    args = parser.parse_args()
    root = Path(__file__).resolve().parents[2]
    write_manifest(current_manifest(root), args.output)


if __name__ == "__main__":
    main()
