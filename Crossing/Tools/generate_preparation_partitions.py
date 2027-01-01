"""Generate independent executable leaves from exact compiler call domains.

The original aggregate is retained. Only a complete frozen original predicate
group with a bijection to independent, finite source calls is admitted. Existing
fixture memberships are never transferred by this tool. With --retain-live, a
parameterless sibling without that proof keeps one live, unqualified invocation.
Its frozen predicates stay unbound.
"""
from __future__ import annotations

import argparse
from difflib import unified_diff
from pathlib import Path
from typing import Any
import json
import re

from preparation_source import close, digest, mask_source, require_compiler_facts
from checkout_checks import compiler_partition_parent, compiler_partition_suffix
from convert_preparation import strict_json

IDENT = re.compile(r"[A-Za-z_]\w*\Z")
LITERAL = re.compile(r"(?:true|false|-?\d+|[A-Za-z_]\w*\.[A-Za-z_]\w*)\Z")
SELECTOR = re.compile(r"[A-Za-z0-9_.-]+\Z")
LOOP = re.compile(r"\b(?:for\s*\(\s*int\s+(?P<iv>\w+)\s*=\s*(?P<lo>-?\d+)\s*;\s*(?P=iv)\s*<\s*(?P<hi>-?\d+)\s*;\s*(?P=iv)\+\+\s*\)|"
                  r"foreach\s*\(\s*(?:int|bool|[A-Za-z_]\w*)\s+(?P<fv>\w+)\s+in\s+new\s*\[\s*\]\s*\{(?P<values>[^{}]+)\}\s*\))")
CALL = re.compile(r"[A-Za-z_]\w*\s*\(")
OUTPUT = re.compile(r"Console\.WriteLine\s*\(")
TEXT = r'\s*\$?"(?:\\.|[^"\\])*"\s*'


def one(source: str, before: str, after: str) -> str:
    if source.count(before) != 1:
        raise ValueError("Changed or repeated partition source anchor")
    return source.replace(before, after, 1)


def source_body(source: str, method: dict[str, Any]) -> tuple[str, int]:
    """Locate only a compiler-hashed zero-argument static void aggregate body and its offset."""
    masked = mask_source(source)
    starts = list(re.finditer(r"\b(?:private|internal|public)\s+static\s+void\s+"
                              + re.escape(method["name"]) + r"\s*\(\s*\)\s*\{", masked))
    if len(starts) != 1 or method["parameters"]:
        raise ValueError("Unsupported aggregate declaration")
    start = starts[0]
    end = close(masked, start.end(), "{", "}")
    if end is None or digest(source[start.start():end]) != method["anchorSha256"]:
        raise ValueError("Changed exact compiler aggregate")
    return source[start.end():end-1], start.end()


def verify_leaf_source(root: Path, method: dict[str, Any]) -> None:
    path = root / method["path"]
    if path.is_symlink() or not path.resolve().is_relative_to(root.resolve()):
        raise ValueError("Linked compiler leaf source")
    source = path.read_text()
    masked = mask_source(source)
    start_of_line = sum(map(len, source.splitlines(keepends=True)[:method["line"]-1]))
    declaration = re.match(r"\s*(?P<start>(?:private|internal|public)\s+static\s+void\s+"
                           + re.escape(method["name"]) + r"\s*\()", masked[start_of_line:])
    if not declaration:
        raise ValueError("Changed compiler leaf declaration")
    start = start_of_line + declaration.start("start")
    parameters_end = close(masked, start_of_line + declaration.end("start"), "(", ")")
    body = re.match(r"\s*\{", masked[parameters_end:]) if parameters_end is not None else None
    end = close(masked, parameters_end + body.end(), "{", "}") if body else None
    if end is None or digest(source[start:end]) != method["anchorSha256"]:
        raise ValueError("Changed exact compiler leaf source")


def pure_output(arguments: str, variable: str | None) -> bool:
    """Accept joined text that reads nothing except the enclosing loop variable."""
    if not re.fullmatch(TEXT + r"(?:\+" + TEXT + ")*", arguments):
        return False
    for interpolated, text in re.findall(r'(\$?)"((?:\\.|[^"\\])*)"', arguments):
        if interpolated:
            text = text.replace("{{", "").replace("}}", "")
            if any(hole != variable for hole in re.findall(r"\{([^{}]*)\}", text)):
                return False
            if re.search(r"[{}]", re.sub(r"\{[^{}]*\}", "", text)):
                return False
    return True


def direct_calls(body: str, masked: str, start: int, end: int,
                 variable: str | None = None) -> list[tuple[int, str]]:
    """Return every statement as an offset and call; only pure output is omitted."""
    calls = []
    while True:
        rest = masked[start:end]
        start += len(rest) - len(rest.lstrip())
        if start >= end:
            return calls
        output = OUTPUT.match(masked, start, end)
        call = output or CALL.match(masked, start, end)
        stop = close(masked, call.end(), "(", ")") if call else None
        finish = re.compile(r"\s*;").match(masked, stop, end) if stop is not None and stop <= end else None
        if not finish:
            raise ValueError("Aggregate has additional nonindependent behavior")
        if output:
            if not pure_output(body[call.end():stop-1], variable):
                raise ValueError("Aggregate output has nonliteral behavior")
        else:
            calls.append((start, body[start:finish.end()-1].strip()))
        start = finish.end()


def aggregate_calls(body: str, count: int) -> tuple[list[tuple[int, str]], str, tuple[str, ...], list[tuple[int, str]]]:
    """Prove direct calls followed by one pure finite loop of direct calls.

    The required frozen member count bounds expansion before any enumeration.
    No stateful predecessor, inter-arm mutation or unbounded loop is admitted.
    """
    masked = mask_source(body)
    headers = list(LOOP.finditer(masked))
    if len(headers) != 1:
        raise ValueError("Aggregate does not have one independent finite loop")
    header = headers[0]
    straight = direct_calls(body, masked, 0, header.start())
    if header["iv"]:
        size = int(header["hi"]) - int(header["lo"])
        if size <= 0 or size > count:
            raise ValueError("Loop cardinality exceeds complete frozen group")
        variable, domain = header["iv"], tuple(map(str, range(int(header["lo"]), int(header["hi"]))))
    else:
        variable = header["fv"]
        domain = tuple(value.strip() for value in header["values"].split(","))
        if not domain or len(domain) > count or len(set(domain)) != len(domain) or not all(LITERAL.fullmatch(x) for x in domain):
            raise ValueError("Unknown finite loop values")
    rest = masked[header.end():]
    offset = header.end() + len(rest) - len(rest.lstrip())
    if offset >= len(masked):
        raise ValueError("Empty aggregate loop")
    if masked[offset] == "{":
        end = close(masked, offset+1, "{", "}")
        if end is None:
            raise ValueError("Unclosed independent loop")
        calls = direct_calls(body, masked, offset+1, end-1, variable)
    else:
        semicolon = masked.find(";", offset)
        if semicolon < 0:
            raise ValueError("Unclosed independent call")
        end = semicolon + 1
        calls = direct_calls(body, masked, offset, end, variable)
    if direct_calls(body, masked, end, len(masked)):
        raise ValueError("Aggregate has another call after its independent loop")
    # A retained live call owns at least one frozen member, so this remains an
    # upper bound. Discovery requires the exact complete membership.
    if not calls or len(straight) + len(calls) * len(domain) > count:
        raise ValueError("Frozen membership differs from independent calls")
    return straight, variable, domain, calls


def call_domain(facts: dict[str, Any], root: Path, parent: dict[str, Any],
                frozen_count: int) -> list[dict[str, Any]]:
    """Expand exact compiler calls in original source execution order."""
    source = (root / parent["path"]).read_text()
    body, body_start = source_body(source, parent)
    straight, variable, domain, looped = aggregate_calls(body, frozen_count)
    candidates = [(method, call) for method in facts["methods"]
                  if method["declaringType"] == "Crossing.DuelChecks"
                  for call in method["callers"]
                  if call["owner"] == parent["name"] and call["path"] == parent["path"]
                  and call["ownerSha256"] == parent["anchorSha256"]]
    ordered = []
    for index, (position, statement) in enumerate(straight + looped):
        in_loop = index >= len(straight)
        matches = [(method, call) for method, call in candidates if call["anchor"] == statement]
        if len(matches) != 1:
            raise ValueError("Missing or ambiguous exact compiler call")
        method, call = matches[0]
        parameters, args = method["parameters"], call["arguments"]
        # Only a straight-line parameterless call can remain live without a
        # proven fresh world. It is never returned as an independent leaf.
        if (method["declaringType"] != parent["declaringType"]
                or len(parameters) != len(args)
                or not method["openingCalls"] and (in_loop or parameters)
                or any(p["type"] not in ("int", "bool") and (len(method.get("parameterKinds", [])) != len(parameters)
                       or method["parameterKinds"][i] != "Enum") for i,p in enumerate(parameters))):
            raise ValueError("Leaf does not own an independent fresh world")
        verify_leaf_source(root, method)
        if bool(call["forLoops"] or call["loops"]) != in_loop:
            raise ValueError("Compiler call differs from the original finite loop")
        if digest(call["anchor"]) != call["anchorSha256"]:
            raise ValueError("Changed compiler invocation hash")
        if call["line"] != source.count("\n", 0, body_start + position) + 1:
            raise ValueError("Compiler call differs from original source order")
        expressions = [value["expression"] for value in args]
        if in_loop and variable not in expressions or any(
                not (in_loop and e == variable) and (not LITERAL.fullmatch(e) or not arg.get("constant", False))
                for e,arg in zip(expressions,args,strict=True)):
            raise ValueError("Shared or unknown caller-dependent argument")
        if any(p["type"] == "global::Crossing.Duel" for p in parameters):
            raise ValueError("Shared Duel parameter")
        ordered.append((method, call, expressions))
    if len(candidates) != len(ordered):
        raise ValueError("Aggregate contains another compiler call")
    result = []
    arms = [(None, ordered[:len(straight)])] + [(value, ordered[len(straight):]) for value in domain]
    for value, group in arms:
        for method, call, expressions in group:
            result.append({"method": method["name"], "methodSha256": method["anchorSha256"],
                           "callAnchorSha256": call["anchorSha256"], "args": [
                               value if value is not None and expr == variable else expr for expr in expressions],
                           "parameters": method["parameters"], "fresh": bool(method["openingCalls"])})
    if len({(r["method"], tuple(r["args"])) for r in result}) != len(result):
        raise ValueError("Repeated independent leaf invocation")
    return result


def complete_group(inventory: dict[str, Any], root_id: str,
                   parent_selector: str) -> tuple[str, list[str]]:
    routes = [row for row in inventory["managedRoutes"] if row[0] == root_id and row[4] == "ordinary"]
    if len(routes) != 1:
        raise ValueError("Not an ordinary frozen original owner")
    owner = routes[0][2]
    children = inventory["managedProbeChildren"].get(owner)
    # A whole owner has no child expansion yet; a grouped one names its parent.
    if children is not None if parent_selector == owner else parent_selector not in (children or []):
        raise ValueError("Original grouped selector is not registered")
    frozen = [eligible + short for key, eligible, short in inventory["reviewedGameplayDue"]["unbound"] if key == root_id]
    if len(frozen) != 1:
        raise ValueError("Missing exact frozen original membership")
    predicates = [value for value in frozen[0]
                  if compiler_partition_parent(root_id, value) == parent_selector]
    if not predicates or len(predicates) != len(set(predicates)):
        raise ValueError("Missing or repeated frozen group member")
    return owner, predicates


def live_selector(parent_selector: str, method: str) -> str:
    return f"{parent_selector}.Live.{method}"


def owned_predicates(frozen: list[str], identity: str) -> list[str]:
    return [value for value in frozen if value == identity or value.startswith(identity + "/")]


def original_prefix(root_id: str, parent_selector: str) -> str:
    """Grouped predicates name their parent; predicates of a whole owner do not."""
    if not parent_selector.startswith("DuelChecks."):
        raise ValueError("Unsupported partition parent")
    return "" if root_id.rsplit("/", 1)[-1] == parent_selector else parent_selector.removeprefix("DuelChecks.") + "/"


def dispatch_entries(group: dict[str, Any]) -> list[tuple[dict[str, Any], bool]]:
    """Place each invocation once, in frozen order, and mark the live ones."""
    owners = {leaf["predicate"]: (leaf, False) for leaf in group["leaves"]}
    owners.update((predicate, (row, True)) for row in group["live"] for predicate in row["predicates"])
    return list({owners[predicate][0]["selector"]: owners[predicate] for predicate in group["frozen"]}.values())


def discover(root: Path, facts: dict[str, Any], inventory: dict[str, Any],
             root_id: str, parent_selector: str, retain_live: bool = False) -> dict[str, Any]:
    require_compiler_facts(facts)
    owner, frozen = complete_group(inventory, root_id, parent_selector)
    parents = [row for row in facts["methods"] if row["declaringType"] + "." + row["name"] == "Crossing." + parent_selector
               and not row["parameters"]]
    if len(parents) != 1:
        raise ValueError("Ambiguous actual compiler aggregate")
    parent = parents[0]
    variants = call_domain(facts, root, parent, len(frozen))
    # Automatic binding admits only an exact original naming convention.
    # Ambiguous aliases must remain unresolved, not asserted by an editable plan.
    prefix = original_prefix(root_id, parent_selector)
    leaves, live, source_order = [], [], []
    used = set()
    for variant in variants:
        fresh = variant.pop("fresh")
        identity = prefix + variant["method"]
        members = owned_predicates(frozen, identity)
        if not variant["parameters"] and members and (not fresh or members != [identity]):
            reason = ("frozen variants have no separate compiler invocation" if members != [identity]
                      else "no compiler-proven fresh world")
            if not retain_live:
                raise ValueError(f"Unsupported sibling {variant['method']}: {reason}")
            selector = live_selector(parent_selector, variant["method"])
            if not used.isdisjoint(members) or len(root_id.split("/")[1] + "." + selector) > 80:
                raise ValueError("Repeated or invalid live original invocation")
            used.update(members)
            live.append({**variant, "predicates": members, "selector": selector, "reason": reason})
            source_order.append(selector)
            continue
        dims = ["seat-" + arg if p["name"] in ("seat", "bank") and arg in ("0", "1")
                else arg for p, arg in zip(variant["parameters"], variant["args"], strict=True)]
        predicate = "/".join([identity, *dims])
        if predicate not in frozen or predicate in used:
            raise ValueError("Unknown or repeated frozen original predicate")
        used.add(predicate)
        selector = compiler_partition_suffix(root_id, predicate)
        if not SELECTOR.fullmatch(selector) or len(root_id.split("/")[1] + "." + selector) > 80:
            raise ValueError("Invalid generated selector")
        leaves.append({**variant, "predicate": predicate, "selector": selector})
        source_order.append(selector)
    if not leaves or used != set(frozen):
        raise ValueError("Incomplete exact original membership")
    if len(set(source_order)) != len(source_order):
        raise ValueError("Duplicate child selector")
    # Call discovery already proved source order against compiler lines. The
    # catalogue follows the separate immutable frozen order.
    leaves.sort(key=lambda leaf: frozen.index(leaf["predicate"]))
    return {"root": root_id, "owner": owner, "parent": parent["name"],
            "parentSelector": parent_selector, "source": parent["path"],
            "sourceSha256": digest((root / parent["path"]).read_text()), "leaves": leaves,
            "live": live, "frozen": frozen, "sourceOrder": source_order}


def dispatcher_source(groups: list[dict[str, Any]]) -> str:
    code = '''#nullable enable
using System;
using System.Linq;

namespace Crossing
{
    // Generated from exact frozen compiler call domains. Parent bodies remain unchanged.
    public static partial class DuelChecks
    {
        private static readonly (Action Parent, Checks.Family[] Leaves)[] CompilerPartitions = {
'''
    for group in groups:
        parent = group["parent"]
        code += f"            ((Action){parent}, Checks.FromProbe({parent}, new[] {{\n"
        for leaf, live in dispatch_entries(group):
            code += (f'                Checks.Family.Probe(() => {leaf["method"]}({", ".join(leaf["args"])}), "{leaf["selector"]}"),'
                     + (" // Live original call; its predicates remain unqualified." if live else "") + "\n")
        code += "            }).ToArray()),\n"
    code += '''        };

        internal static Checks.Family[]? CompilerPartition(Action parent) =>
            CompilerPartitions.SingleOrDefault(group => group.Parent == parent).Leaves;
    }
}
'''
    return code


def verify_partition_code(inventory: dict[str, Any], source: str) -> None:
    """Reject edited generated calls, not just editable case-owner metadata.

    The immutable original predicate grammar directly identifies the admitted
    method and typed constant arguments. This is intentionally narrower than
    the set of possible C# programs.
    """
    review = inventory["reviewedGameplayDue"]
    rows = review.get("compilerPartitions", [])
    live_rows = review.get("compilerPartitionLive", [])
    if not rows:
        if source or live_rows:
            raise ValueError("Generated dispatcher without frozen partition rows")
        return
    groups: dict[tuple[str, str], list[dict[str, Any]]] = {}
    seen = set()
    for root_id, predicate, selector, parent in rows:
        if (parent != compiler_partition_parent(root_id, predicate)
                or selector != compiler_partition_suffix(root_id, predicate)
                or (root_id, predicate) in seen):
            raise ValueError("Changed canonical frozen dispatcher member")
        seen.add((root_id, predicate))
        prefix = original_prefix(root_id, parent)
        method, *dims = predicate.removeprefix(prefix).split("/")
        if not predicate.startswith(prefix) or not IDENT.fullmatch(method):
            raise ValueError("Unresolved original invocation identity")
        args = [value.removeprefix("seat-") if value in ("seat-0", "seat-1") else value for value in dims]
        if not all(LITERAL.fullmatch(value) for value in args):
            raise ValueError("Unresolved original invocation arguments")
        groups.setdefault((root_id, parent), []).append({"predicate": predicate, "selector": selector,
                                                        "method": method, "args": args})
    live_groups: dict[tuple[str, str], list[dict[str, Any]]] = {}
    for root_id, method, selector, parent in live_rows:
        if (root_id, parent) not in groups or not IDENT.fullmatch(method) or selector != live_selector(parent, method):
            raise ValueError("Changed live original invocation")
        live_groups.setdefault((root_id, parent), []).append({"method": method, "args": [], "selector": selector})
    expected = []
    for (root_id, parent), leaves in groups.items():
        members = [eligible + short for key, eligible, short in review["unbound"] if key == root_id]
        if len(members) != 1:
            raise ValueError("Missing exact frozen original membership")
        frozen = [predicate for predicate in members[0] if compiler_partition_parent(root_id, predicate) == parent]
        retained = []
        live = live_groups.get((root_id, parent), [])
        for row in live:
            row["predicates"] = owned_predicates(frozen, original_prefix(root_id, parent) + row["method"])
            if not row["predicates"]:
                raise ValueError("Live invocation has no frozen original")
            retained += row["predicates"]
        if (len(set(retained)) != len(retained)
                or [row["predicate"] for row in leaves] != [value for value in frozen if value not in retained]):
            raise ValueError("Incomplete or reordered immutable dispatcher group")
        # Running a live sibling must never grant credit for its predicates.
        provider = root_id.split("/")[1]
        credited = {provider + "." + row["selector"] for row in live}
        if any(key == root_id and (predicate in retained or selector in credited)
               for key, predicate, selector in review["childSelectors"]):
            raise ValueError("Live invocation claims qualified original coverage")
        expected.append({"parent": parent.removeprefix("DuelChecks."), "leaves": leaves,
                         "live": live, "frozen": frozen})
    if source != dispatcher_source(expected):
        raise ValueError("Generated dispatcher differs from immutable original invocation domain")


def verify_partition_source(root: Path, inventory: dict[str, Any]) -> None:
    path = root / "Crossing/Tests/GeneratedPreparationPartitions.cs"
    if path.is_symlink() or path.exists() and not path.is_file():
        raise ValueError("Linked generated dispatcher")
    verify_partition_code(inventory, path.read_text() if path.exists() else "")


def emit(root: Path, facts: dict[str, Any], inventory: dict[str, Any], plans: list[dict[str, Any]]) -> str:
    if not plans:
        raise ValueError("Empty independent partition plan")
    # Re-derive every plan from actual compiler facts and frozen membership.
    groups = []
    for plan in plans:
        verified = discover(root, facts, inventory, plan["root"], plan["parentSelector"], bool(plan["live"]))
        if verified != plan:
            raise ValueError("Changed compiler partition plan")
        groups.append(verified)
    rows = [(g["root"], leaf["predicate"], leaf["selector"], g["parentSelector"])
            for g in groups for leaf in g["leaves"]]
    live_rows = [[g["root"], row["method"], row["selector"], g["parentSelector"]]
                 for g in groups for row in g["live"]]
    if (len({(r[0], r[1]) for r in rows}) != len(rows)
            or len({(r[0].split("/")[1], r[2]) for r in rows}) != len(rows)
            or len({g["parentSelector"] for g in groups}) != len(groups)):
        raise ValueError("Duplicate partition ownership or executable selector")
    existing = strict_json((root / "Crossing/Tests/Fixtures/Situations/catalogue.json").read_bytes())["cases"]
    if any(key.endswith("." + g["parentSelector"]) for g in groups for key in existing):
        raise ValueError("Existing aggregate fixture membership requires separately qualified transfer")
    if inventory["reviewedGameplayDue"].get("compilerPartitions"):
        raise ValueError("Regenerate the complete existing compiler partition map explicitly")
    path = "Crossing/Tests/GeneratedPreparationPartitions.cs"
    if (root / path).exists():
        raise ValueError("Existing generated dispatcher")
    code = dispatcher_source(groups)
    changes = {path: ("", code)}
    def edit(path: str, before: str, after: str) -> None:
        old = changes.get(path, ((root / path).read_text(), ""))[0]
        current = changes.get(path, ("", old))[1]
        changes[path] = old, one(current, before, after)

    # Install only the first actual generated map. The ordinary aggregate
    # path remains executable and discovery validates exact independent leaves.
    before = "            if (probe==DuelChecks.RetakeChecks)"
    edit("Crossing/Tests/Checks.cs", before,
         "            if (DuelChecks.CompilerPartition(probe) is Family[] generated)\n"
         "            {\n                foreach (var item in generated) yield return item;\n"
         "            }\n            else if (probe==DuelChecks.RetakeChecks)")
    before = "var regular=probes.Where(p=>"
    edit("Crossing/Tests/CheckFamilies.cs", before, before + "DuelChecks.CompilerPartition(p)==null && ")
    before = ".Concat(probes.Contains((Action)DuelChecks.StandingChecks) ? StandingCases : Array.Empty<Family>()).ToArray();"
    edit("Crossing/Tests/CheckFamilies.cs", before,
         before.removesuffix(".ToArray();") +
         "\n                .Concat(probes.SelectMany(p=>DuelChecks.CompilerPartition(p) ?? Array.Empty<Family>())).ToArray();")
    inventory_path = "Crossing/Tools/checkout_inventory.json"
    before = (root / inventory_path).read_text()
    after = before
    for group in groups:
        original = "      " + json.dumps(group["parentSelector"])
        replacement = ",\n".join("      " + json.dumps(entry["selector"]) for entry, _ in dispatch_entries(group))
        if group["parentSelector"] == group["owner"]:
            children_anchor = '  "managedProbeChildren": {\n'
            after = one(after, children_anchor, children_anchor + "    " + json.dumps(group["owner"])
                        + ": [\n" + replacement + "\n    ],\n")
            continue
        after = one(after, original + ",", replacement + ",") if after.count(original + ",") == 1 else one(after, original, replacement)
    anchor = '    "childSelectors": ['
    partition_rows = ",\n".join("      " + json.dumps(list(row)) for row in rows)
    entries = "".join("      " + json.dumps([r, p, r.split("/")[1] + "." + s]) + ",\n"
                      for r, p, s, _ in rows)
    appended = entries.rstrip("\n") if inventory["reviewedGameplayDue"]["childSelectors"] else entries.rstrip(",\n") + "\n    "
    live_text = ('    "compilerPartitionLive": [\n' + ",\n".join("      " + json.dumps(row) for row in live_rows)
                 + '\n    ],\n') if live_rows else ""
    after = one(after, anchor, '    "compilerPartitions": [\n' + partition_rows + '\n    ],\n' + live_text
                + anchor + "\n" + appended)
    # Verify exact semantic inventory change, not merely successful text edits.
    expected = strict_json(before)
    for group in groups:
        selectors = [entry["selector"] for entry, _ in dispatch_entries(group)]
        if group["parentSelector"] == group["owner"]:
            expected["managedProbeChildren"][group["owner"]] = selectors
            continue
        children = expected["managedProbeChildren"][group["owner"]]
        index = children.index(group["parentSelector"])
        children[index:index+1] = selectors
    expected["reviewedGameplayDue"]["compilerPartitions"] = [list(row) for row in rows]
    if live_rows:
        expected["reviewedGameplayDue"]["compilerPartitionLive"] = live_rows
    expected["reviewedGameplayDue"]["childSelectors"][:0] = [
        [r, p, r.split("/")[1] + "." + s] for r, p, s, _ in rows]
    if strict_json(after) != expected:
        raise ValueError("Unexpected inventory metadata change")
    verify_partition_code(expected, code)
    changes[inventory_path] = before, after
    return "".join(f"diff --git a/{path} b/{path}\n" + ("new file mode 100644\n" if not before else "")
                   + "".join(unified_diff(before.splitlines(True), after.splitlines(True),
                       fromfile="a/" + path if before else "/dev/null", tofile="b/" + path))
                   for path, (before, after) in sorted(changes.items()))


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("root", type=Path)
    parser.add_argument("facts", type=Path)
    parser.add_argument("output", type=Path)
    parser.add_argument("--owner", action="append", nargs=2, metavar=("ROOT", "PARENT"), required=True)
    parser.add_argument("--retain-live", action="store_true",
                        help="keep unsupported parameterless siblings live without qualifying their predicates")
    parser.add_argument("--check", action="store_true")
    args = parser.parse_args()
    facts = strict_json(args.facts.read_bytes())
    inventory = strict_json((args.root / "Crossing/Tools/checkout_inventory.json").read_bytes())
    plans = [discover(args.root, facts, inventory, rid, parent, args.retain_live)
             for rid, parent in args.owner]
    outputs = {"source.patch": emit(args.root, facts, inventory, plans),
               "plan.json": json.dumps(plans, indent=2, sort_keys=True) + "\n"}
    if args.check:
        if set(p.name for p in args.output.iterdir()) != set(outputs) or any(
                (args.output / name).read_text() != content for name, content in outputs.items()):
            raise SystemExit("Compiler partition manifest differs")
        return
    args.output.mkdir(exist_ok=False)
    for name, contents in outputs.items():
        (args.output / name).write_text(contents)


if __name__ == "__main__":
    main()
