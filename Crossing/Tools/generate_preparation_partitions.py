"""Generate independent executable leaves from exact compiler call domains.

The original aggregate is retained. Only a complete frozen original predicate
group with a bijection to independent, finite source calls is admitted. Existing
fixture memberships are never transferred by this tool.
"""
from __future__ import annotations

import argparse
from difflib import unified_diff
from pathlib import Path
from typing import Any
import json
import re

from preparation_source import close, digest, mask_source
from checkout_checks import compiler_partition_parent, compiler_partition_suffix
from convert_preparation import strict_json

IDENT = re.compile(r"[A-Za-z_]\w*\Z")
LITERAL = re.compile(r"(?:true|false|-?\d+|[A-Za-z_]\w*\.[A-Za-z_]\w*)\Z")
SELECTOR = re.compile(r"[A-Za-z0-9_.-]+\Z")


def one(source: str, before: str, after: str) -> str:
    if source.count(before) != 1:
        raise ValueError("Changed or repeated partition source anchor")
    return source.replace(before, after, 1)


def source_body(source: str, method: dict[str, Any]) -> str:
    """Locate only a compiler-hashed zero-argument static void aggregate."""
    masked = mask_source(source)
    starts = list(re.finditer(r"\b(?:private|internal|public)\s+static\s+void\s+"
                              + re.escape(method["name"]) + r"\s*\(\s*\)\s*\{", masked))
    if len(starts) != 1 or method["parameters"]:
        raise ValueError("Unsupported aggregate declaration")
    start = starts[0]
    end = close(masked, start.end(), "{", "}")
    if end is None or digest(source[start.start():end]) != method["anchorSha256"]:
        raise ValueError("Changed exact compiler aggregate")
    return source[start.end():end-1]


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


def finite_loop(body: str, count: int) -> tuple[str, tuple[str, ...], list[str]]:
    """Prove a pure finite loop of direct calls, optionally literal summaries.

    The required frozen member count bounds expansion before any enumeration.
    No stateful predecessor, inter-arm mutation or unbounded loop is admitted.
    """
    masked = mask_source(body)
    header = re.match(r"\s*(?:for\s*\(\s*int\s+(?P<iv>\w+)\s*=\s*(?P<lo>-?\d+)\s*;\s*(?P=iv)\s*<\s*(?P<hi>-?\d+)\s*;\s*(?P=iv)\+\+\s*\)|"
                      r"foreach\s*\(\s*(?:int|bool|[A-Za-z_]\w*)\s+(?P<fv>\w+)\s+in\s+new\s*\[\s*\]\s*\{(?P<values>[^{}]+)\}\s*\))", masked)
    if not header:
        raise ValueError("Aggregate does not have one independent finite loop")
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
        loop = body[offset+1:end-1]
    else:
        semicolon = masked.find(";", offset)
        if semicolon < 0:
            raise ValueError("Unclosed independent call")
        end = semicolon + 1
        loop = body[offset:end]
    tail = body[end:]
    if not re.fullmatch(r'\s*(?:Console\.WriteLine\("(?:\\.|[^"\\])*"\);\s*)*', tail):
        raise ValueError("Aggregate has additional nonliteral behavior")
    # Actual compiler invocation anchors must cover every statement exactly.
    calls = [part.strip() for part in loop.split(";") if part.strip()]
    if not calls or len(calls) * len(domain) != count:
        raise ValueError("Frozen membership differs from independent loop")
    return variable, domain, calls


def call_domain(facts: dict[str, Any], root: Path, parent: dict[str, Any],
                frozen_count: int) -> list[dict[str, Any]]:
    body = source_body((root / parent["path"]).read_text(), parent)
    variable, domain, statements = finite_loop(body, frozen_count)
    candidates = [(method, call) for method in facts["methods"]
                  if method["declaringType"] == "Crossing.DuelChecks"
                  for call in method["callers"]
                  if call["owner"] == parent["name"] and call["path"] == parent["path"]
                  and call["ownerSha256"] == parent["anchorSha256"]]
    ordered = []
    for statement in statements:
        matches = [(method, call) for method, call in candidates if call["anchor"] == statement]
        if len(matches) != 1:
            raise ValueError("Missing or ambiguous exact compiler call")
        method, call = matches[0]
        parameters, args = method["parameters"], call["arguments"]
        if (method["declaringType"] != parent["declaringType"] or not parameters
                or len(parameters) != len(args) or not method["openingCalls"]
                or any(p["type"] not in ("int", "bool") and (len(method.get("parameterKinds", [])) != len(parameters)
                       or method["parameterKinds"][i] != "Enum") for i,p in enumerate(parameters))):
            raise ValueError("Leaf does not own an independent fresh world")
        verify_leaf_source(root, method)
        if not (call["forLoops"] or call["loops"]):
            raise ValueError("Compiler call lacks the original finite loop")
        if digest(call["anchor"]) != call["anchorSha256"]:
            raise ValueError("Changed compiler invocation hash")
        expressions = [value["expression"] for value in args]
        if variable not in expressions or any(e != variable and (not LITERAL.fullmatch(e) or not arg.get("constant", False))
                                              for e,arg in zip(expressions,args,strict=True)):
            raise ValueError("Shared or unknown caller-dependent argument")
        if any(p["type"] == "global::Crossing.Duel" for p in parameters):
            raise ValueError("Shared Duel parameter")
        ordered.append((method, call, expressions))
    if len(candidates) != len(ordered):
        raise ValueError("Aggregate contains another compiler call")
    result = []
    for value in domain:
        for method, call, expressions in ordered:
            result.append({"method": method["name"], "methodSha256": method["anchorSha256"],
                           "callAnchorSha256": call["anchorSha256"], "args": [
                               value if expr == variable else expr for expr in expressions],
                           "parameters": method["parameters"]})
    if len({(r["method"], tuple(r["args"])) for r in result}) != len(result):
        raise ValueError("Repeated independent leaf invocation")
    return result


def complete_group(inventory: dict[str, Any], root_id: str,
                   parent_selector: str) -> tuple[str, list[str]]:
    routes = [row for row in inventory["managedRoutes"] if row[0] == root_id and row[4] == "ordinary"]
    if len(routes) != 1:
        raise ValueError("Not an ordinary frozen original owner")
    owner = routes[0][2]
    children = inventory["managedProbeChildren"].get(owner, [])
    if parent_selector not in children:
        raise ValueError("Original grouped selector is not registered")
    frozen = [eligible + short for key, eligible, short in inventory["reviewedGameplayDue"]["unbound"] if key == root_id]
    if len(frozen) != 1:
        raise ValueError("Missing exact frozen original membership")
    predicates = [value for value in frozen[0]
                  if compiler_partition_parent(root_id, value) == parent_selector]
    if not predicates or len(predicates) != len(set(predicates)):
        raise ValueError("Missing or repeated frozen group member")
    return owner, predicates


def discover(root: Path, facts: dict[str, Any], inventory: dict[str, Any],
             root_id: str, parent_selector: str) -> dict[str, Any]:
    if facts.get("schema") != 1 or facts.get("compilerErrors") != 0:
        raise ValueError("Unsupported or failed compiler facts")
    owner, frozen = complete_group(inventory, root_id, parent_selector)
    parents = [row for row in facts["methods"] if row["declaringType"] + "." + row["name"] == "Crossing." + parent_selector
               and not row["parameters"]]
    if len(parents) != 1:
        raise ValueError("Ambiguous actual compiler aggregate")
    parent = parents[0]
    variants = call_domain(facts, root, parent, len(frozen))
    # Automatic binding admits only an exact original naming convention.
    # Ambiguous aliases must remain unresolved, not asserted by an editable plan.
    leaves = []
    used = set()
    for variant in variants:
        dims = ["seat-" + arg if p["name"] in ("seat", "bank") and arg in ("0", "1")
                else arg for p, arg in zip(variant["parameters"], variant["args"], strict=True)]
        predicate = "/".join([parent["name"], variant["method"], *dims])
        if predicate not in frozen or predicate in used:
            raise ValueError("Unknown or repeated frozen original predicate")
        used.add(predicate)
        selector = compiler_partition_suffix(root_id, predicate)
        if not SELECTOR.fullmatch(selector) or len(root_id.split("/")[1] + "." + selector) > 80:
            raise ValueError("Invalid generated selector")
        leaves.append({**variant, "predicate": predicate, "selector": selector})
    if used != set(frozen) or [leaf["predicate"] for leaf in leaves] != frozen:
        raise ValueError("Incomplete or differently ordered exact original membership")
    if len({leaf["selector"] for leaf in leaves}) != len(leaves):
        raise ValueError("Duplicate child selector")
    return {"root": root_id, "owner": owner, "parent": parent["name"],
            "parentSelector": parent_selector, "source": parent["path"],
            "sourceSha256": digest((root / parent["path"]).read_text()), "leaves": leaves}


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
        for leaf in group["leaves"]:
            code += f'                Checks.Family.Probe(() => {leaf["method"]}({", ".join(leaf["args"])}), "{leaf["selector"]}"),\n'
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
    rows = inventory["reviewedGameplayDue"].get("compilerPartitions", [])
    if not rows:
        if source:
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
        parts = predicate.split("/")
        if len(parts) < 3 or parent != "DuelChecks." + parts[0] or not IDENT.fullmatch(parts[1]):
            raise ValueError("Unresolved original invocation identity")
        args = [value.removeprefix("seat-") if value in ("seat-0", "seat-1") else value for value in parts[2:]]
        if not all(LITERAL.fullmatch(value) for value in args):
            raise ValueError("Unresolved original invocation arguments")
        groups.setdefault((root_id, parent), []).append({"predicate": predicate, "selector": selector,
                                                        "method": parts[1], "args": args})
    expected = []
    for (root_id, parent), leaves in groups.items():
        frozen = [eligible + short for key, eligible, short in inventory["reviewedGameplayDue"]["unbound"] if key == root_id]
        if len(frozen) != 1 or [row["predicate"] for row in leaves] != [
                predicate for predicate in frozen[0] if compiler_partition_parent(root_id, predicate) == parent]:
            raise ValueError("Incomplete or reordered immutable dispatcher group")
        expected.append({"parent": parent.removeprefix("DuelChecks."), "leaves": leaves})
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
        verified = discover(root, facts, inventory, plan["root"], plan["parentSelector"])
        if verified != plan:
            raise ValueError("Changed compiler partition plan")
        groups.append(verified)
    rows = [(g["root"], leaf["predicate"], leaf["selector"], g["parentSelector"])
            for g in groups for leaf in g["leaves"]]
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
        replacement = ",\n".join("      " + json.dumps(leaf["selector"]) for leaf in group["leaves"])
        after = one(after, original + ",", replacement + ",") if after.count(original + ",") == 1 else one(after, original, replacement)
    anchor = '    "childSelectors": ['
    partition_rows = ",\n".join("      " + json.dumps(list(row)) for row in rows)
    entries = "".join("      " + json.dumps([r, p, r.split("/")[1] + "." + s]) + ",\n"
                      for r, p, s, _ in rows)
    appended = entries.rstrip("\n") if inventory["reviewedGameplayDue"]["childSelectors"] else entries.rstrip(",\n") + "\n    "
    after = one(after, anchor, '    "compilerPartitions": [\n' + partition_rows + '\n    ],\n' + anchor + "\n" + appended)
    # Verify exact semantic inventory change, not merely successful text edits.
    expected = strict_json(before)
    for group in groups:
        children = expected["managedProbeChildren"][group["owner"]]
        index = children.index(group["parentSelector"])
        children[index:index+1] = [leaf["selector"] for leaf in group["leaves"]]
    expected["reviewedGameplayDue"]["compilerPartitions"] = [list(row) for row in rows]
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
    parser.add_argument("--check", action="store_true")
    args = parser.parse_args()
    facts = strict_json(args.facts.read_bytes())
    inventory = strict_json((args.root / "Crossing/Tools/checkout_inventory.json").read_bytes())
    plans = [discover(args.root, facts, inventory, rid, parent)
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
