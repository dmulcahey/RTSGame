"""Propose source changes for compiler-described preparation frontiers.

After applying a retirement candidate in an owned checkout, qualify the edited
source with scenario.sh fixture qualify-retired before integrating it.
"""
import argparse
from collections import defaultdict
import difflib
import hashlib
from itertools import product
import json
from math import prod
from pathlib import Path
import re
from types import SimpleNamespace

IDENTIFIER = re.compile(r"[A-Za-z_][A-Za-z_0-9]*")
RECIPE = re.compile(r"[a-z0-9]+(?:-[a-z0-9]+)*")
MARKER = "                return recipes;\n"


def one(text, old, new):
    if text.count(old) != 1:
        raise ValueError("Expected exactly one unchanged source anchor")
    return text.replace(old, new, 1)


SCALAR_TYPE = re.compile(r"(?:global::)?(?:[A-Za-z_]\w*)(?:\.[A-Za-z_]\w*)*")
PROPERTY = re.compile(r"[A-Za-z_]\w*(?:\.[A-Za-z_]\w*)*")
LITERAL = re.compile(r"(?:true|false|null|-?\d+[uUlL]*|[A-Za-z_]\w*(?:\.[A-Za-z_]\w*)+)")


def split_fields(text):
    """Split immediate named value-tuple/anonymous fields, not nested fields."""
    depth, start, result = 0, 0, []
    for i, ch in enumerate(text):
        if ch in "({":
            depth += 1
        elif ch in ")}":
            depth -= 1
            if depth < 0:
                raise ValueError("Unbalanced compiler projection")
        elif ch == "," and depth == 0:
            result.append(text[start:i].strip())
            start = i + 1
    if depth:
        raise ValueError("Unbalanced compiler projection")
    result.append(text[start:].strip())
    return result


def typed_binding(expression, names, game):
    """Only direct captured fields, structural projection and immutable rules."""
    if expression == game + ".Config":
        return []
    match = re.fullmatch(r"values\.([A-Za-z_]\w*)", expression)
    if match:
        if match[1] not in names:
            raise ValueError("Projection references uncaptured field")
        return [match[1]]
    if expression.startswith("(") and expression.endswith(")"):
        body, separator = expression[1:-1], ":"
        min_fields = 2
    elif expression.startswith("new {") and expression.endswith("}"):
        body, separator = expression[5:-1], "="
        min_fields = 1
    else:
        raise ValueError("Unsupported compiler binding")
    fields = split_fields(body)
    if len(fields) < min_fields:
        raise ValueError("Incomplete compiler projection")
    used, labels = [], set()
    for field in fields:
        label, sep, value = field.partition(separator)
        label = label.strip()
        if not sep or not IDENTIFIER.fullmatch(label) or label in labels:
            raise ValueError("Invalid compiler projection field")
        labels.add(label)
        used += typed_binding(value.strip(), names, game)
    return used


def timeline_start_argument(plan):
    start = plan.get("startGameplay")
    if type(start) is not bool:
        raise ValueError("Missing or invalid compiler gameplay timing choice")
    return "" if start else ", startGameplay:false"


def compiler_timeline(source, registry, catalogue, plan, *, retire=False):
    """Install/retire compiler-described preparation cuts; the unchanged
    suffix compiles with exact typed projections. Unknown variants remain
    ordinary original code until a complete caller-domain proof is supplied."""
    method, game, declaring = (plan[k] for k in ("method", "gameLocal", "declaringType"))
    if not IDENTIFIER.fullmatch(method) or not IDENTIFIER.fullmatch(game) or not SCALAR_TYPE.fullmatch(declaring):
        raise ValueError("Invalid compiler method owner")
    original, header = (plan[k] for k in ("exactOriginal", "exactHeader"))
    if (not original.startswith(header) or not original.endswith(";\n") or
            sha256(original.encode()).lower() != plan["prefixSha256"].lower()):
        raise ValueError("Changed compiler prefix digest")
    parameters, variants, outputs, bindings = (plan[k] for k in ("parameters", "variants", "outputs", "bindings"))
    params = [row["name"] for row in parameters]
    types = [row["type"] for row in parameters]
    if (len(set(params)) != len(params) or game in params or "values" in params or
            not all(IDENTIFIER.fullmatch(n) for n in params) or not all(SCALAR_TYPE.fullmatch(t) for t in types)):
        raise ValueError("Unsupported compiler parameters")
    signature = ", ".join(f"{t} {n}" for t,n in zip(types,params,strict=True))
    if not re.fullmatch(r"\s*(?:private|internal|public)\s+static\s+void\s+" + re.escape(method) +
                        r"\s*\(\s*" + r"\s*,\s*".join(re.escape(t) + r"\s+" + re.escape(n)
                                                        for t,n in zip(types,params,strict=True)) +
                        r"\s*\)\s*\{\s*", header):
        raise ValueError("Header disagrees with compiler parameters")
    recipes = [row["recipe"] for row in variants]
    args = [tuple(row["args"]) for row in variants]
    if (not variants or catalogue["version"] != 1 or len(set(recipes)) != len(recipes) or
            not all(RECIPE.fullmatch(r) and len(r)<=64 for r in recipes) or len(set(args)) != len(args) or
            any(len(a) != len(params) or not all(LITERAL.fullmatch(v) for v in a) for a in args)):
        raise ValueError("Invalid compiler variant mapping")
    for row in variants:
        cases = row["cases"]
        if not cases or len(set(cases)) != len(cases) or not all("." in k for k in cases):
            raise ValueError("Invalid compiler case ownership")
        if not row.get("originalRoot") or not row.get("originalPredicate"):
            raise ValueError("Missing frozen original predicate")
    names = [o["name"] for o in outputs]
    if (len(set(names)) != len(names) or not all(IDENTIFIER.fullmatch(n) for n in names) or
            not all(SCALAR_TYPE.fullmatch(o["type"]) and PROPERTY.fullmatch(o["expression"]) for o in outputs)):
        raise ValueError("Unsupported typed compiler output")
    used, locals_, rebuilt = [], {game,"values","__preparedRecipe",*params}, []
    for binding in bindings:
        local, expression = binding["local"], binding["expression"]
        if local in locals_ or not IDENTIFIER.fullmatch(local):
            raise ValueError("Conflicting compiler reconstruction")
        locals_.add(local)
        used += typed_binding(expression, names, game)
        rebuilt.append(f"            var {local}={expression};\n")
    if set(used) != set(names) or len(used) != len(names):
        raise ValueError("Missing or repeated captured output binding")
    typ, author = method + "Outputs", "Author" + method
    owner = "global::" + declaring
    declaration = (f"        internal sealed record {typ}(" +
                   ", ".join(o["type"] + " " + o["name"] for o in outputs) + ");\n\n")
    setup = (f"        internal static (Duel Game,{typ} Outputs) {author}({signature})\n        {{\n" +
             original.removeprefix(header) + f"            return ({game},new {typ}(" +
             ",".join(o["expression"] for o in outputs) + "));\n        }\n\n")

    timing = timeline_start_argument(plan)

    def wrapper(selected, *, fallback):
        chosen = [row for row in variants if row["recipe"] in selected]
        if not chosen:
            return header + original.removeprefix(header)
        if not params:
            if len(chosen) != 1:
                raise ValueError("Parameterless method has ambiguous variants")
            marker = (f'            using var __assertions=Scenario.Situation.PreparationAssertions("{chosen[0]["recipe"]}");\n'
                      if plan.get("assertionTrace") else "")
            return (header + f'            var ({game},values)=Scenario.Situation.LoadTimeline<{typ}>("{chosen[0]["recipe"]}"{timing});\n' +
                    marker + "".join(rebuilt))
        key = params[0] if len(params) == 1 else "(" + ",".join(params) + ")"
        arms = []
        for row in chosen:
            pattern = row["args"][0] if len(params)==1 else "(" + ",".join(row["args"]) + ")"
            arms.append(f'                {pattern} => "{row["recipe"]}",\n')
        arms.append("                _ => " + ("null" if fallback else 'throw new ArgumentOutOfRangeException("prepared variant")') + "\n")
        mapping = f"            string{'?' if fallback else ''} __preparedRecipe={key} switch\n            {{\n" + "".join(arms) + "            };\n"
        if fallback:
            load = (f"            var ({game},values)=__preparedRecipe is string prepared\n" +
                    f"                ? Scenario.Situation.LoadTimeline<{typ}>(prepared{timing})\n" +
                    f"                : {author}({','.join(params)});\n")
        else:
            load = f"            var ({game},values)=Scenario.Situation.LoadTimeline<{typ}>(__preparedRecipe{timing});\n"
        marker = ("            using var __assertions=Scenario.Situation.PreparationAssertions(__preparedRecipe);\n"
                  if plan.get("assertionTrace") else "")
        return header + mapping + load + marker + "".join(rebuilt)

    def registration(row, original):
        recipe = row["recipe"]
        line = (f'                recipes.Add("{recipe}", DefineTimeline<{owner}.{typ}>("{recipe}",\n'
                f'                    {json.dumps(plan["boundary"])}')
        if original:
            line += f", original:() => {owner}.{author}({','.join(row['args'])})"
        if plan.get("assertionTrace"):
            line += ", assertionTrace:true"
        return line + "));\n"

    before = catalogue["cases"]
    updated = dict(before)
    if retire:
        qualified = plan.get("qualified", recipes)
        if len(set(qualified)) != len(qualified) or not set(qualified).issubset(recipes):
            raise ValueError("Unknown qualified compiler variant")
        for row in variants:
            recipe = row["recipe"]
            if {k for k,ids in before.items() if recipe in ids} != set(row["cases"]):
                raise ValueError("Changed compiler variant owner")
            registry = one(registry, registration(row, True), registration(row,False) if recipe in qualified else "")
            if recipe not in qualified:
                for key in row["cases"]:
                    updated[key] = [r for r in updated[key] if r != recipe]
                    if not updated[key]:
                        del updated[key]
        complete = plan.get("completeVariants") is True and set(qualified) == set(recipes)
        if complete:
            caller = plan.get("callerAnchors", [])
            # A call anchor must not match inside the generated Author<Method> fallback.
            if not caller or any(len(re.findall(r"(?<![A-Za-z0-9_])" + re.escape(anchor), source)) != 1
                                 for anchor in caller):
                raise ValueError("Missing exact caller-domain proof")
        if not qualified:
            # No actual cut occurred: exactly restore the original source.
            source = one(source,declaration+setup+wrapper(recipes,fallback=True),original)
        else:
            source = one(source,wrapper(recipes,fallback=True),wrapper(qualified,fallback=not complete))
            if complete:
                source = one(source,setup,"")
    else:
        if author in source or any(json.dumps(r) in registry for r in recipes):
            raise ValueError("Conflicting compiler recipe or author")
        # Explicitly exclude direct independent oracles from the retired prefix.
        if re.search(r"\b(?:Require|Assert|Check|Expect)\s*\(", original.removeprefix(header)):
            raise ValueError("Compiler prefix contains an independent test oracle")
        source = one(source,original,declaration+setup+wrapper(recipes,fallback=True))
        registry = one(registry,MARKER,"".join(registration(row,True) for row in variants)+MARKER)
        for row in variants:
            for key in row["cases"]:
                updated[key] = [*updated.get(key,[]), row["recipe"]]
    return source, registry, {**catalogue,"cases":dict(sorted(updated.items()))}


def strict_json(data):
    def unique(pairs):
        result = {}
        for key, value in pairs:
            if key in result:
                raise ValueError("Duplicate preparation JSON field")
            result[key] = value
        return result
    return json.loads(data, object_pairs_hook=unique)


REQUEST = {"method", "boundary", "variants"}
ARGUMENT = {"int": re.compile(r"0|[1-9][0-9]*"), "bool": re.compile(r"true|false")}


def valid_request(request):
    """Reject wrong fields and JSON types before reading any authority."""
    text = lambda value: isinstance(value, str) and bool(value.strip()) and value.isprintable()
    if not isinstance(request, dict):
        return False
    restored = "restoreArchive" in request
    fields = {"method", "variants", "restoreArchive"}
    if restored:
        if set(request) != fields or not isinstance(request["restoreArchive"], str) or not re.fullmatch(r"[0-9A-F]{64}", request["restoreArchive"]):
            return False
    elif (not REQUEST <= set(request) <= REQUEST | {"assertionTrace", "retire", "inheritedCut"}
          or not text(request["boundary"])
          or any(type(request.get(key, False)) is not bool for key in ("assertionTrace", "retire"))):
        return False
    if "inheritedCut" in request and (
            not isinstance(request["inheritedCut"], str) or
            not re.fullmatch(r"[0-9a-f]{64}", request["inheritedCut"]) or request.get("retire")):
        return False
    return (text(request["method"])
            and isinstance(request["variants"], list) and bool(request["variants"])
            and all(isinstance(v, dict) and set(v) == {"selector", "recipe", "args"}
                    and text(v["selector"]) and text(v["recipe"])
                    and isinstance(v["args"], list) and all(isinstance(arg, str) for arg in v["args"])
                    for v in request["variants"])
            # One selector per variant, or one aggregate case that runs them all.
            and len({v["selector"] for v in request["variants"]}) in (1, len(request["variants"]))
            and (not restored or len(request["variants"]) == 1 and request["variants"][0]["args"] == []))


def captured_recipes(original, selectors):
    """Bind a candidate to the exact recipes produced by original case execution."""
    import scenario
    if not original.is_absolute():
        raise ValueError("Use an absolute original capture root")
    scenario.require_case_directory(original)
    result = {}
    for key, _, recipes, _, _, red in scenario.qualification_rows(
            original, selectors, scenario.situation_catalogue()):
        if red:
            raise ValueError(f"Retirement candidate requires a complete original capture: {key}")
        result[key] = tuple(recipes)
    return result


def compiler_partition(inventory, selector):
    """The registered compiler partition [root, name, suffix, parent] whose
    stable selector is this one, or None. Registration alone proves no call."""
    rows = inventory["reviewedGameplayDue"].get("compilerPartitions", [])
    if not isinstance(rows, list) or not all(
            isinstance(row, list) and len(row) == 4 and all(isinstance(v, str) for v in row)
            and row[0].startswith("case:public/") for row in rows):
        raise ValueError("Invalid compiler partition")
    found = [row for row in rows
             if row[0].removeprefix("case:public/").partition("/")[0] + "." + row[2] == selector]
    if len(found) > 1:
        raise ValueError(f"Repeated compiler partition: {selector}")
    if not found:
        return None
    # The frozen root and predicate, never a listed child, own the identity.
    from checkout_checks import compiler_partition_parent, compiler_partition_suffix
    root, name, suffix, parent = found[0]
    if parent != compiler_partition_parent(root, name) or suffix != compiler_partition_suffix(root, name):
        raise ValueError(f"Misbound compiler partition: {selector}")
    return found[0]


def partition_segments(row, selector, inventory):
    """(scope, trailing name segments) when a registered partition binds this
    selector to row's method at its reviewed root and caller scope, else None.
    A nested aggregate names its parent first; a whole owner names none."""
    partition = compiler_partition(inventory, selector)
    if partition is None:
        return None
    root, name, _, parent = partition
    reviewed = [(r, n) for r, n, key in inventory["reviewedGameplayDue"]["childSelectors"] if key == selector]
    prefix, _, short = parent.partition(".")
    scope = [] if parent == root.rpartition("/")[2] else [short]
    segments = name.split("/")
    if (reviewed != [(root, name)] or prefix != row["declaringType"].rpartition(".")[2] or
            not IDENTIFIER.fullmatch(short) or segments[:len(scope) + 1] != [*scope, row["method"]]):
        raise ValueError(f"Compiler partition does not bind {row['method']}: {selector}")
    return (root, parent), segments[len(scope) + 1:]


def aggregate_root(inventory, selector, grouped):
    """The canonical root of one undivided case in a grouped probe.

    Distinct observations can share a single execution. Once bound, the
    whole frozen group must still belong to that selector and no other."""
    provider, _, leaf = selector.partition(".")
    parents = [owner for owner, children in inventory["managedProbeChildren"].items() if leaf in children]
    roots = [reference or key for key, route, owner, _, _, reference in inventory["managedRoutes"]
             if route == provider and [owner] == parents and owner in grouped(provider)]
    due = inventory["reviewedGameplayDue"]
    children = due["childSelectors"]
    if len(roots) != 1 or any(key.startswith(selector + ".") for _, _, key in children):
        raise ValueError(f"Expected one undivided aggregate case: {selector}")
    root, = roots
    prefix = leaf.rpartition(".")[2] + "/"
    observed = [(owner, name, key) for owner, name, key in children
                if key == selector or (owner == root and name.startswith(prefix))]
    if observed:
        frozen = [(root, name, selector) for owner, eligible, short in due["unbound"] if owner == root
                  for name in eligible + short if name.startswith(prefix)]
        if len(set(frozen)) != len(frozen) or sorted(observed) != sorted(frozen):
            raise ValueError(f"Expected one undivided aggregate case: {selector}")
    return root


def owning_cases(inventory, selector, grouped, aggregate=False, family=False, direct=False):
    """Bind the original predicate and every admitted case that runs its body.

    A proved family case is its reviewed row, run only by its own root. A
    proved direct case is its own whole root, like an undivided aggregate."""
    provider, _, leaf = selector.partition(".")
    reviewed = ([(aggregate_root(inventory, selector, grouped), leaf)] if aggregate else
                [(f"case:public/{provider}/{leaf}", leaf)] if direct else
                [(root, name) for root, name, key in inventory["reviewedGameplayDue"]["childSelectors"]
                 if key == selector])
    if len(reviewed) != 1:
        raise ValueError(f"Expected one reviewed predicate: {selector}")
    root, predicate = reviewed[0]
    partition = compiler_partition(inventory, selector)
    partitioned = partition is not None and partition[0] == root
    cases = []
    for key, provider, owner, _, _, reference in inventory["managedRoutes"]:
        # A registered partition child runs as its own job under its
        # canonical root, which then has no separate aggregate case. An
        # aggregate's root can omit its reference, since it names itself.
        canonical = (partitioned or aggregate or family) and key == root
        if owner != leaf and reference != root and not canonical:
            continue
        if owner in grouped(provider) or canonical:
            if leaf not in inventory["managedProbeChildren"].get(owner, ()):
                raise ValueError(f"Unregistered case: {provider}.{leaf}")
            cases.append(provider + "." + leaf)
        else:
            cases.append(key.removeprefix("case:public/").replace("/", ".", 1))
    if selector not in cases or len(set(cases)) != len(cases):
        raise ValueError(f"Missing or repeated owning case: {selector}")
    return root, predicate, cases


def compiler_graph(facts):
    """Check and index the compiler's whole method graph once for every request.

    Its edges omit references made outside any method, as in a field initializer."""
    from generate_preparation_markers import graph_nodes
    graph = SimpleNamespace(nodes=graph_nodes(facts) if "graphNodes" in facts else {}, named=defaultdict(list),
                            incoming=defaultdict(list), outgoing=defaultdict(list))
    for node in graph.nodes.values():
        graph.named[f"{node['declaringType']}.{node['name']}"].append(node)
    for edge in facts.get("graphEdges", ()):
        graph.incoming[edge["to"]].append(edge)
        graph.outgoing[edge["from"]].append(edge)
    return graph


def called_from(graph, start):
    """Every method that the start reaches by calls, each expanded once."""
    reached, pending = set(), [start]
    while pending:
        current = pending.pop()
        if current not in reached:
            reached.add(current)
            pending += [edge["to"] for edge in graph.outgoing.get(current, ()) if edge["kind"] == "invocation"]
    return reached


def registered_case(row, selector, inventory, graph):
    """Whether this parameterless method is itself the selected grouped case.

    Such a case has no reviewed selector row and no call site: its parent runs
    it as a method group. Registration alone proves no run, so the compiler's
    graph must hold one reference to the method in code that the registered
    parent calls. That yield must also be the whole compilation's only mention
    of it, field initializers included. Returns False when the selector names
    anything else."""
    leaf = row["declaringType"].rpartition(".")[2] + "." + row["method"]
    if (row["parameters"] or selector.partition(".")[2] != leaf or
            any(key == selector for _, _, key in inventory["reviewedGameplayDue"]["childSelectors"])):
        return False
    parents = [owner for owner, children in inventory["managedProbeChildren"].items()
               for child in children if child == leaf]
    declared = lambda name: graph.named.get("Crossing." + name, [])
    leaves, owners = declared(leaf), [node for parent in parents for node in declared(parent)]
    if (len(parents) != 1 or len(owners) != 1 or len(leaves) != 1 or row.get("callers") != [] or
            (leaves[0]["path"], leaves[0]["line"]) != (row["path"], row.get("line")) or
            any(route[3] != owners[0]["path"] for route in inventory["managedRoutes"] if route[2] == parents[0])):
        raise ValueError(f"Expected one registered compiler case: {selector}")
    references = graph.incoming.get(leaves[0]["id"], [])
    if (len(references) != 1 or references[0]["kind"] != "method-group-reference" or
            references[0]["from"] not in called_from(graph, owners[0]["id"])):
        raise ValueError(f"Registered parent does not run {selector}")
    yielded = {"path": graph.nodes[references[0]["from"]]["path"], "line": references[0]["line"], "use": "yield"}
    if row.get("references") != [yielded]:
        raise ValueError(f"Registered case has another possible dispatch: {selector}")
    return True


def direct_case(row, selector, inventory, facts, graph):
    """Whether this parameterless method is itself one directly routed test.

    Its route names no parent and it has no reviewed selector. The compiler's
    typed registration must bind the suite, the case name and the exact
    delegate, whose place in that suite's probe list is its only mention
    anywhere. Returns False when the selector has no such route."""
    provider, _, leaf = selector.partition(".")
    reviewed, root = inventory["reviewedGameplayDue"]["childSelectors"], f"case:public/{provider}/{leaf}"
    if (row["parameters"] or leaf != row["declaringType"].rpartition(".")[2] + "." + row["method"] or
            any(key == selector for _, _, key in reviewed) or
            not any(r[1:3] == [provider, leaf] for r in inventory["managedRoutes"])):
        return False
    routes = [r for r in inventory["managedRoutes"] if r[0] == root or r[2] == leaf or r[5] == root]
    grouped = inventory["managedProbeChildren"]
    leaves = graph.named.get("Crossing." + leaf, [])
    if (routes not in ([[root, provider, leaf, row["path"], "ordinary", reference]] for reference in (None, root)) or
            leaf in grouped or any(leaf in children for children in grouped.values()) or
            any(r == root or key.startswith(selector + ".") for r, _, key in reviewed) or
            len(leaves) != 1 or (leaves[0]["path"], leaves[0]["line"]) != (row["path"], row.get("line")) or
            row.get("callers") != []):
        raise ValueError(f"Expected one undivided direct case: {selector}")
    registration = direct_registration(facts, graph, provider, leaf, leaves[0]["id"])
    if row.get("references") != registration["references"]:
        raise ValueError(f"Direct case has another possible dispatch: {selector}")
    return True


def direct_registration(facts, graph, provider, leaf, target):
    selector = f"{provider}.{leaf}"
    # Matched by name or by delegate, so neither a second name nor a second suite is missed.
    registered = [r for r in facts.get("probeRegistrations", ())
                  if (r["suite"], r["name"]) == (provider, leaf) or r["method"] == target]
    if (len(registered) != 1 or registered[0]["list"] not in graph.nodes or
            (registered[0]["suite"], registered[0]["name"], registered[0]["method"]) != (provider, leaf, target)):
        raise ValueError(f"Expected one typed direct registration: {selector}")
    case, = registered
    # Alone, this mention is an escape. Only its place in the proved list resolves it.
    listed = [{"path": graph.nodes[case["list"]]["path"], "line": case["line"], "use": "escape"}]
    edges = [(edge["from"], edge["kind"]) for edge in graph.incoming.get(target, ())]
    if (case["references"] != listed or
            edges != [(case["list"], "method-group-reference")] or case["dispatches"] != 1 or
            sorted(case["listUses"]) not in (["registration"], ["registration", "validation"])):
        raise ValueError(f"Direct case has another possible dispatch: {selector}")
    return case


def family_case(row, selector, inventory, facts, graph):
    """Whether this parameterless method is one reviewed case of a whole family suite.

    The compiler's typed registration binds the suite, its owner, the case name
    and the exact delegate. Every other mention of the method must only compare
    it, and no other route, list, owner or dispatch may reach it. Anything else
    stays unresolved. Returns False when the selector is not such a reviewed row."""
    method, provider = row["method"], selector.partition(".")[0]
    reviewed = [(root, name) for root, name, key in inventory["reviewedGameplayDue"]["childSelectors"] if key == selector]
    if row["parameters"] or len(reviewed) != 1 or compiler_partition(inventory, selector) is not None:
        return False
    root, name = reviewed[0]
    declared = row["declaringType"] + "." + method
    if selector != provider + "." + name or declared == "Crossing." + name:
        return False
    owner = root.rpartition("/")[2]
    routes = [r for r in inventory["managedRoutes"] if r[0] == root or r[2] == owner or r[5] == root]
    owners, leaves = graph.named.get("Crossing." + owner, []), graph.named.get(declared, [])
    if (len(routes) != 1 or routes[0][:3] != [root, provider, owner] or routes[0][4] != "ordinary" or
            root != f"case:public/{provider}/{owner}" or
            inventory["managedProbeChildren"].get(owner, []).count(name) != 1 or
            len(owners) != 1 or owners[0]["path"] != routes[0][3] or
            len(leaves) != 1 or (leaves[0]["path"], leaves[0]["line"]) != (row["path"], row.get("line")) or
            row.get("callers") != []):
        raise ValueError(f"Expected one reviewed family owner: {selector}")
    # Matched by name or by delegate, so neither a second name nor a second suite is missed.
    registered = [r for r in facts.get("familyRegistrations", ())
                  if (r["suite"], r["name"]) == (provider, name) or r["method"] == leaves[0]["id"]]
    if (len(registered) != 1 or (registered[0]["suite"], registered[0]["name"]) != (provider, name) or
            registered[0]["owner"] != owners[0]["id"] or
            registered[0]["method"] != leaves[0]["id"] or registered[0]["list"] not in graph.nodes):
        raise ValueError(f"Expected one typed family registration: {selector}")
    case, = registered
    uses = sorted(reference["use"] for reference in case["references"])
    # The suite's entry and its FromProbe wrapper are the owner's only mentions.
    if (uses.count("family") != 1 or uses.count("comparison") != len(uses) - 1 or
            (case["ownerReferences"], case["listReferences"], case["dispatches"]) != (2, 1, 1)):
        raise ValueError(f"Family case has another possible dispatch: {selector}")
    return True


def variant_domain(row, variants, inventory):
    """Refuse obvious omissions early. Passing this is not a domain proof.

    Loops and selector numbers cannot bind a selector to this method or its
    arguments, so parameterized plans never claim complete variants.
    """
    reviewed = inventory["reviewedGameplayDue"]["childSelectors"]
    args = [tuple(v["args"]) for v in variants]
    types = [p["type"] for p in row["parameters"]]
    if any(len(a) != len(types) or any(t not in ARGUMENT or not isinstance(v, str) or not ARGUMENT[t].fullmatch(v)
                                     for t, v in zip(types, a)) for a in args):
        raise ValueError(f"Unsupported literal arguments for {row['method']}")
    columns = [set(column) for column in zip(*args)]
    if len(set(args)) != len(args) or set(args) != set(product(*columns)):
        raise ValueError(f"Incomplete argument domain for {row['method']}")
    bound = [partition_segments(row, v["selector"], inventory) for v in variants]
    if any(b is None for b in bound) and any(b is not None for b in bound):
        raise ValueError(f"Mixed compiler partitions for {row['method']}")
    if not types:
        # The unique parameterless declaration is the whole argument domain.
        if any(b is not None and b[1] for b in bound):
            raise ValueError(f"Compiler partition names arguments of {row['method']}")
        return [row["header"]], True
    if len(row["callers"]) != 1 or row["callers"][0]["path"] != row["path"]:
        raise ValueError(f"Expected one local call site for {row['method']}")
    call = row["callers"][0]
    loops = {loop["variable"]: loop["domain"] for loop in call["loops"]}
    for index, (kind, argument, column) in enumerate(zip(types, call["arguments"], columns, strict=True)):
        if argument["expression"] in loops:
            if bound[0] is not None:
                raise ValueError(f"Unsupported partitioned loop domain for {row['method']}")
            values = re.fullmatch(r"new\s*\[\]\s*\{([^{}]*)\}", loops[argument["expression"]])
            if not values or {v.strip() for v in values[1].split(",")} != column:
                raise ValueError(f"Changed loop domain for {row['method']}")
        elif argument["constant"] or len(call["forLoops"]) != 1 or kind != "int":
            raise ValueError(f"Unsupported argument domain for {row['method']}")
        elif bound[0] is not None:
            # Stable partition selectors: the one real for-loop bounds the
            # argument, and every registered partition of this call is requested.
            # Roslyn keeps the statement's trailing trivia. The bound is read
            # as a short literal and compared without materialising a range.
            loop = re.fullmatch(r"\s*for\s*\(\s*int\s+(\w+)\s*=\s*0\s*;\s*\1\s*<\s*([1-9][0-9]{0,8})\s*;\s*\1\s*\+\+\s*\)\s*",
                                call["forLoops"][0])
            scope = {b[0] for b in bound}
            registered = set()
            for p in inventory["reviewedGameplayDue"]["compilerPartitions"]:
                skip = 0 if p[3] == p[0].rpartition("/")[2] else 1
                if (p[0], p[3]) in scope and p[1].split("/")[skip:skip + 1] == [row["method"]]:
                    registered.add(p[0].removeprefix("case:public/").partition("/")[0] + "." + p[2])
            requested = {v["selector"] for v in variants}
            if (not loop or len(types) != 1 or loop[1] != argument["expression"] or len(scope) != 1 or
                    registered != requested or
                    len(column) != int(loop[2]) or any(int(v) >= int(loop[2]) for v in column) or
                    any(b[1] != [f"{loop[1]}-{v['args'][index]}"] for b, v in zip(bound, variants))):
                raise ValueError(f"Changed partitioned cases for {row['method']}")
        else:
            requested = {v["selector"] for v in variants}
            families = {selector.rpartition(".")[0] for selector in requested}
            numbered = {key for _, _, key in reviewed
                        if key.rpartition(".")[0] in families and key.rpartition(".")[2].isdecimal()}
            if requested != numbered or any(v["selector"].rpartition(".")[2] != v["args"][index] for v in variants):
                raise ValueError(f"Changed numbered cases for {row['method']}")
    # Only a finite compiler partition proves the whole domain: one local
    # caller and for-loop, one argument, and every in-range value requested.
    return [call["anchor"]], bound[0] is not None


def compiler_source(path):
    """Checkout text, used only where a compiler hash authenticates it."""
    return (Path(__file__).resolve().parents[2] / path).read_text()


def enum_constant(argument, parameter, kind, text):
    """The literal member a call site passes, proved by its compiler types."""
    expression, symbol, value = (argument.get(key) for key in ("expression", "symbol", "constantValue"))
    qualified = parameter["type"]
    member = str(expression).rpartition(".")[2]
    if (argument.get("constant") is not True or type(value) is not int or kind != "Enum" or
            not SCALAR_TYPE.fullmatch(text) or not IDENTIFIER.fullmatch(member) or
            not qualified.startswith("global::") or not qualified.endswith("." + text) or
            argument.get("type") != qualified or expression != f"{text}.{member}" or
            symbol != f"{qualified.removeprefix('global::')}.{member}"):
        raise ValueError("Unproved constant aggregate argument")
    return value


def aggregate_call_sites(row, variants, owner, facts):
    """The finite union of several direct calls in an aggregate's one loop.

    Call facts do not say whether a call is conditional. The compiler's hash
    of the whole parent authenticates its text, and the partition generator's
    existing check proves that the text only makes direct calls in one finite
    loop. Sibling methods stay live and are not covered by this domain."""
    from generate_preparation_partitions import aggregate_calls, source_body
    from preparation_source import digest
    method, calls, limit = row["method"], row["callers"], len(variants)
    leaves = [m for m in facts["methods"] if (m["declaringType"], m["name"]) == (row["declaringType"], method)]
    if (len(leaves) != 1 or leaves[0]["path"] != row["path"] or leaves[0].get("line") != row.get("line") or
            leaves[0].get("callers") != calls or
            [p["name"] for p in leaves[0]["parameters"]] != [p["name"] for p in row["parameters"]] or
            len(leaves[0].get("parameterKinds", ())) != len(row["parameters"]) or
            Path(row["path"]).parent != Path("Crossing/Tests")):
        raise ValueError(f"Missing exact compiler method facts for {method}")
    leaf = leaves[0]
    try:
        source = compiler_source(row["path"])
    except OSError as error:
        raise ValueError(f"Missing compiler source for {method}") from error
    body, offset = source_body(source, owner)
    # Bounded by the request and the parent's own text before any expansion.
    straight, variable, domain, looped = aggregate_calls(body, limit * body.count(";"))
    runs = lambda statement: re.match(re.escape(method) + r"\s*\(", statement) is not None
    sites = {(statement, source.count("\n", 0, offset + position) + 1)
             for position, statement in looped if runs(statement)}
    if (any(runs(statement) for _, statement in straight) or
            len({statement for statement, _ in sites}) != len(calls) or len(sites) != len(calls) or
            sum(runs(statement) for _, statement in looped) != len(calls) or
            {(call["anchor"], call.get("line")) for call in calls} != sites):
        raise ValueError(f"Missing or repeated aggregate call site for {method}")
    args, values = [], set()
    for call in calls:
        arguments = call["arguments"]
        names = [argument["expression"] for argument in arguments]
        if (digest(call["anchor"]) != call.get("anchorSha256") or len(names) != len(row["parameters"]) or
                len(call["loops"]) + len(call["forLoops"]) != 1 or
                any(loop["variable"] != variable for loop in call["loops"]) or
                re.sub(r"\s+", "", call["anchor"]) != f"{method}({','.join(names)})"):
            raise ValueError(f"Changed aggregate call site for {method}")
        for value in domain:
            literals, numbers = [], []
            for argument, parameter, kind, declared in zip(
                    arguments, leaf["parameters"], leaf["parameterKinds"], row["parameters"], strict=True):
                if argument["expression"] == variable:
                    text = declared["type"]
                    if (argument["constant"] is not False or text not in ARGUMENT or parameter["type"] != text or
                            argument.get("type") != text or not ARGUMENT[text].fullmatch(value)):
                        raise ValueError(f"Unsupported aggregate loops for {method}")
                    literals.append(value)
                    numbers.append(value)
                else:
                    numbers.append(enum_constant(argument, parameter, kind, declared["type"]))
                    literals.append(argument["expression"])
            args.append(tuple(literals))
            values.add(tuple(numbers))
    # Distinct enum values too: two names of one value are not two variants.
    requested = {tuple(v["args"]) for v in variants}
    if len(args) != limit or len(values) != limit or len(requested) != limit or set(args) != requested:
        raise ValueError(f"Incomplete argument domain for {method}")
    return [call["anchor"] for call in calls], True


def aggregate_domain(row, variants, facts):
    """Every argument of the one call an aggregate case makes to this method.

    The compiler must place that call in the selected parameterless method,
    with one finite literal loop for each argument and no other loop. A
    parameterless method is one direct call outside any loop."""
    method, selector = row["method"], variants[0]["selector"]
    if not row["parameters"] and len(variants) != 1:
        raise ValueError(f"Repeated selector for parameterless {method}")
    owners = [m for m in facts.get("methods", ())
              if f"{m['declaringType']}.{m['name']}" == "Crossing." + selector.partition(".")[2]]
    if not row["callers"] or len(owners) != 1:
        raise ValueError(f"Expected one aggregate call site for {method}")
    call, owner = row["callers"][0], owners[0]
    if (owner["parameters"] or owner["declaringType"] != row["declaringType"] or
            any(not owner["path"] == site["path"] == row["path"] or site["owner"] != owner["name"] or
                site["ownerSha256"] != owner["anchorSha256"] for site in row["callers"])):
        raise ValueError(f"Selector does not run {method}")
    if len(row["callers"]) != 1 or any(argument["constant"] for argument in call["arguments"]):
        return aggregate_call_sites(row, variants, owner, facts)
    limit, loops = len(variants), []
    for loop in call["loops"]:
        values = re.fullmatch(r"new\s*\[\]\s*\{([^{}]*)\}", loop["domain"])
        loops.append((loop["variable"], [v.strip() for v in values[1].split(",")] if values else []))
    for text in call["forLoops"]:
        # Roslyn's text stops at the first brace. That may be the literal array
        # of a directly nested foreach, which must be one reported above. An
        # unbraced loop has no brace, so its whole body must be this exact call.
        loop = re.fullmatch(r"\s*for\s*\(\s*int\s+(\w+)\s*=\s*0\s*;\s*\1\s*<\s*([1-9][0-9]*)\s*;\s*\1\s*\+\+\s*\)"
                            r"\s*(?:foreach\s*\(\s*\w+\s+(\w+)\s+in\s+new\s*\[\]\s*|" +
                            re.escape(call["anchor"]) + r"\s*;)?", text)
        # No dimension can exceed the variants. Compare digits before converting.
        if (not loop or loop[3] and loop[3] not in {l["variable"] for l in call["loops"]} or
                len(loop[2]) > len(str(limit)) or int(loop[2]) > limit):
            raise ValueError(f"Unsupported aggregate loops for {method}")
        loops.append((loop[1], [str(n) for n in range(int(loop[2]))]))
    domains = dict(loops)
    names = [argument["expression"] for argument in call["arguments"]]
    types = [p["type"] for p in row["parameters"]]
    # The facts list arguments in call order without their names, so only an
    # exact positional call proves which parameter, and so which recipe, each sets.
    if (len(names) != len(types) or len(loops) != len(names) or
            len(domains) != len(loops) or set(names) != set(domains) or
            re.sub(r"\s+", "", call["anchor"]) != f"{method}({','.join(names)})"):
        raise ValueError(f"Unsupported aggregate loops for {method}")
    columns = [domains[name] for name in names]
    if any(t not in ARGUMENT or len(set(column)) != len(column) or not all(ARGUMENT[t].fullmatch(v) for v in column)
           for t, column in zip(types, columns)):
        raise ValueError(f"Unsupported aggregate loops for {method}")
    # Distinct members filling the exact cardinality are the whole domain,
    # so the product itself is never expanded.
    args = [tuple(v["args"]) for v in variants]
    if (len(set(args)) != limit or prod(len(column) for column in columns) != limit or
            any(len(a) != len(columns) or any(v not in column for v, column in zip(a, columns)) for a in args)):
        raise ValueError(f"Incomplete argument domain for {method}")
    # A parameterless call's text also matches its own declaration, so its
    # unique header is the anchor, as it is for a single case.
    return [call["anchor"] if types else row["header"]], True


def verify_aggregate_source(sources, path, anchor, selector, read):
    from preparation_source import digest
    if any(digest(read(name)) != expected for name, expected in sources.items()):
        raise ValueError(f"Changed compiler aggregate source: {selector}")
    if read(path).count(anchor) != 1:
        raise ValueError(f"Missing, repeated or changed compiler aggregate call: {selector}")


def verify_retirement_sources(plans, proofs):
    """Undo only exact installed wrappers in memory to check the discovery input."""
    from preparation_source import digest
    paths = {path for sources, _, _, _ in proofs for path in sources}
    sources = {path: compiler_source(path) for path in paths}
    ordered = []
    for plan in plans:
        path = f"Crossing/Tests/{plan['source']}"
        if (plan["retireGenericTimeline"] and path in sources
                and digest(sources[path]) != plan["sourceSha256"]):
            ordered.append((path, plan))
    if ordered:
        registry_path = "Crossing/Tests/ScenarioSaved.cs"
        registry = compiler_source(registry_path)
        catalogue = strict_json(compiler_source("Crossing/Tests/Fixtures/Situations/catalogue.json"))
        for path, plan in reversed(ordered):
            sources[path], registry, catalogue = compiler_timeline(
                sources[path], registry, catalogue, {**plan, "qualified": []}, retire=True)
        if registry_path in sources:
            sources[registry_path] = registry
    for proof in proofs:
        verify_aggregate_source(*proof, sources.__getitem__)


def verify_restored_callback(proof, request, cases):
    variant, = request["variants"]
    recipe = variant["recipe"]
    if not RECIPE.fullmatch(recipe) or len(recipe) > 64 or not proof or proof["recipe"] != recipe:
        raise ValueError(f"Changed restored compiler callback for {request['method']}")
    if not proof["sources"] or type(proof["startGameplay"]) is not bool:
        raise ValueError(f"Missing exact restored compiler facts for {request['method']}")
    catalogue = strict_json(compiler_source("Crossing/Tests/Fixtures/Situations/catalogue.json"))
    if catalogue["version"] != 1 or any(catalogue["cases"].get(case, []).count(recipe) != 1 for case in cases):
        raise ValueError(f"Unbound restored callback fixture for {request['method']}")
    folder = Path(__file__).resolve().parent.parent / "Tests/Fixtures/Situations" / recipe
    if folder.is_symlink() or validate_final_timeline(folder, recipe) != request["restoreArchive"]:
        raise ValueError(f"Changed restored callback archive for {request['method']}")


def proved_aggregate(row, variants, facts, inventory, grouped, graph, requested, deferred=None, restored=()):
    """Bind the compiler's exact callback or finite-loop proof to frozen members."""

    selector = variants[0]["selector"]
    provider, _, case = selector.partition(".")
    name = row["method"]
    targets = [node for node in graph.named.get(row["declaringType"] + "." + name, ())
               if (node["path"], node["line"]) == (row["path"], row["line"])]
    registrations = [proof for proof in facts.get("nestedProbeBindings", ())
                     if (proof["suite"], proof["name"]) == (provider, case)]
    owners = {node["id"] for node in graph.named.get("Crossing." + case, ())}
    callbacks = [proof for proof in facts.get("localCallbackBindings", ()) if proof["owner"] in owners]
    if not registrations and not callbacks:
        return None
    if len(targets) != 1 or registrations and callbacks:
        raise ValueError(f"Ambiguous compiler aggregate delegate: {selector}")

    sources = {}

    def frozen_members(root):
        groups = [eligible for key, eligible, _ in inventory["reviewedGameplayDue"]["unbound"] if key == root]
        if len(groups) != 1 or len(set(groups[0])) != len(groups[0]):
            raise ValueError(f"Missing frozen aggregate predicates: {selector}")
        return groups[0]

    target = targets[0]["id"]
    if registrations:
        if restored:
            raise ValueError(f"Restored callback has a different dispatch owner: {selector}")
        if len(registrations) != 1:
            raise ValueError(f"Repeated compiler nested case: {selector}")
        registration = registrations[0]
        group = graph.nodes[registration["owner"]]
        owner = group["declaringType"].removeprefix("Crossing.") + "." + group["name"]
        root = f"case:public/{provider}/{owner}"
        entries = [entry for entry in inventory["managedRoutes"]
                   if entry[0] == root or entry[2] == owner or entry[5] == root]
        loops = [proof for proof in facts.get("literalLoopBindings", ())
                 if proof["owner"] == registration["method"] and proof["method"] == target]
        if (len(loops) != 1 or len(entries) != 1 or entries[0][:5] != [root, provider, owner, group["path"], "ordinary"]
                or inventory["managedProbeChildren"].get(owner, []).count(case) != 1
                or len(row["parameters"]) != 1 or row["parameters"][0]["type"] != "int"):
            raise ValueError(f"Unproved compiler nested seat loop: {selector}")
        proof, = loops
        if [p for p in facts["nestedProbeBindings"] if p["method"] == registration["method"]] != registrations:
            raise ValueError(f"Ambiguous compiler nested case delegate: {selector}")
        if not registration["sources"]:
            raise ValueError(f"Missing compiler aggregate sources: {selector}")
        sources.update(registration["sources"])
        values = proof["values"]
        expected = [[str(value)] for value in values]
        if (not values or any(type(value) is not int or value < 0 for value in values)
                or len(set(values)) != len(values) or [v["args"] for v in variants] != expected):
            raise ValueError(f"Changed compiler nested loop bounds: {selector}")
        prefix = graph.nodes[proof["owner"]]["name"] + "/" + name + "/"
        predicates = [prefix + args[0] for args in expected]
        if {p for p in frozen_members(root) if p.startswith(prefix)} != set(predicates):
            raise ValueError(f"Incomplete frozen compiler nested domain: {selector}")
        origin, cases, kind = registration["method"], [selector], "invocation"
    else:
        selected = [proof for proof in callbacks if proof["method"] == target]
        if (len(selected) != 1 or len({proof["owner"] for proof in callbacks}) != 1
                or row["parameters"] or row["callers"] or len(variants) != 1 or variants[0]["args"]):
            raise ValueError(f"Unproved compiler callback: {selector}")
        proof, = selected
        root, _, cases = owning_cases(inventory, selector, grouped, aggregate=True)
        origin, kind = proof["owner"], "method-group-reference"
        prefix = graph.nodes[origin]["name"] + "/"
        predicates = [prefix + name]
        callback_nodes = [graph.nodes[value["method"]] for value in callbacks]
        members = [prefix + node["name"] for node in callback_nodes]
        methods = [node["declaringType"].removeprefix("Crossing.") + "." + node["name"] for node in callback_nodes]
        if sorted(requested) != sorted(methods):
            raise ValueError(f"Missing, repeated or substituted compiler callback request: {selector}")
        if len(set(members)) != len(members) or set(members) != {p for p in frozen_members(root) if p.startswith(prefix)}:
            raise ValueError(f"Incomplete frozen compiler callback membership: {selector}")
        retained = {request["method"]: request for request in restored}
        saved = {method: callback["restored"] for method, callback in zip(methods, callbacks, strict=True)
                 if callback.get("restored")}
        if set(retained) != set(saved):
            raise ValueError(f"Missing, repeated or substituted restored callback for {selector}")
        for method, request in retained.items():
            restore_proof = saved[method]
            verify_restored_callback(restore_proof, request, cases)
            for path, expected in restore_proof["sources"].items():
                if sources.setdefault(path, expected) != expected:
                    raise ValueError(f"Conflicting restored callback source for {selector}")

    path, expected = proof["path"], proof["sourceSha256"]
    if sources.setdefault(path, expected) != expected:
        raise ValueError(f"Conflicting compiler aggregate source: {selector}")
    if any(Path(name).parent != Path("Crossing/Tests") for name in sources):
        raise ValueError(f"Invalid compiler aggregate source: {selector}")
    edges = graph.incoming.get(target, [])
    if ([(edge["from"], edge["kind"], edge["line"], edge["dynamicDispatch"]) for edge in edges]
            != [(origin, kind, proof["line"], False)]):
        raise ValueError(f"Missing, repeated or changed compiler aggregate call: {selector}")
    source_proof = (sources, path, proof["anchor"], selector)
    if deferred is None:
        verify_aggregate_source(*source_proof, compiler_source)
    else:
        deferred.append(source_proof)
    return [proof["anchor"]], root, predicates, cases


def compiler_candidate(facts, method):
    """The one declaration's cut: its only frontier, or its opening factory.

    Discovery reports every admissible frontier of a contiguous prefix, so a
    later fixture call adds rows after the factory return. Only the compiler's
    factoryCut mark selects between them, never source text or row order.
    """
    found = [row for row in facts["candidates"] if f"{row['declaringType']}.{row['method']}" == "Crossing." + method]
    if len(found) > 1:
        # Overloads and repeated declarations are not frontiers of one method.
        if any(row.get(key) != found[0].get(key) for row in found for key in ("path", "line", "header", "sourceSha256")):
            raise ValueError(f"Expected one compiler declaration for {method}")
        found = [row for row in found if row.get("factoryCut") is True]
    if len(found) != 1:
        raise ValueError(f"Expected one compiler candidate for {method}, found {len(found)}")
    return found[0]


def compiler_plans(facts, inventory, requests, grouped, captured=None):
    """Derive plans from full compiler facts and reviewed case bindings.

    A request holds only reviewed choices: the method, its boundary and the
    recipe name and literal arguments for each selector. Source text, digests,
    typed locals, predicates and owning cases come from their authorities.
    A retirement candidate needs the recipes each selector actually captured.
    A parameterized method keeps its author for any unlisted arguments.
    Requests that share a selector are the methods of one aggregate case.
    """
    from preparation_source import require_compiler_facts
    require_compiler_facts(facts)
    if not isinstance(requests, list) or not requests:
        raise ValueError("Expected nonempty conversion requests")
    if not all(valid_request(request) for request in requests):
        raise ValueError("Invalid conversion request field")
    if any("inheritedCut" in request for request in requests):
        if any("inheritedCut" not in request for request in requests):
            raise ValueError("Mixed inherited and independent preparation requests")
        from convert_inherited_preparation import compiler_plan, verify_source_authority
        verify_source_authority(facts, Path(__file__).resolve().parents[2])
        graph = compiler_graph(facts)
        return [compiler_plan(facts, inventory, request, graph) for request in requests]
    conversions = [request for request in requests if "restoreArchive" not in request]
    candidates = [compiler_candidate(facts, request["method"]) for request in conversions]
    restored = {}
    for request in requests:
        if "restoreArchive" in request:
            selector = request["variants"][0]["selector"]
            restored.setdefault(selector, []).append(request)
    runs, requested, explicitly_timed = {}, {}, set()
    for request, row in zip(conversions, candidates, strict=True):
        if type(row.get("startGameplay")) is not bool:
            raise ValueError("Missing or invalid compiler gameplay timing choice")
        for variant in request["variants"]:
            selector = variant["selector"]
            runs.setdefault(selector, []).append(variant["recipe"])
            requested.setdefault(selector, []).append(request["method"])
            if not row["startGameplay"]:
                explicitly_timed.add(selector)
    for selector, members in restored.items():
        if selector not in requested:
            raise ValueError(f"Restored callback has no procedural members: {selector}")
        requested[selector].extend(request["method"] for request in members)
    graph = compiler_graph(facts)
    plans, deferred = [], []
    for request, row in zip(conversions, candidates, strict=True):
        method = request["method"]
        if row["invalid"] or row["inherited"] or row["qualification"] != "typed-liveout-candidate":
            raise ValueError(f"Unsupported compiler candidate for {method}")
        selectors = list(dict.fromkeys(v["selector"] for v in request["variants"]))
        aggregate = any(len(runs[key]) > 1 for key in selectors)
        if aggregate and len(selectors) != 1:
            raise ValueError(f"Mixed aggregate selectors for {method}")
        retained = restored.get(selectors[0], ())
        if any(selector in restored for selector in selectors) and len(selectors) != 1:
            raise ValueError(f"Mixed restored callback selectors for {method}")
        binding = (proved_aggregate(row, request["variants"], facts, inventory, grouped, graph,
                                     requested[selectors[0]], deferred if request.get("retire") else None, retained)
                   if len(selectors) == 1 else None)
        if retained and not binding:
            raise ValueError(f"Unproved restored callback owner for {method}")
        aggregate = aggregate or binding is not None
        anchors, complete = ((binding[0], True) if binding else
                             aggregate_domain(row, request["variants"], facts) if aggregate else
                             variant_domain(row, request["variants"], inventory))
        # A method that is itself the whole undivided case binds as that case.
        single = not aggregate and len(selectors) == 1
        direct = single and direct_case(row, selectors[0], inventory, facts, graph)
        undivided = aggregate or single and not direct and registered_case(row, selectors[0], inventory, graph)
        family = single and not direct and not undivided and family_case(row, selectors[0], inventory, facts, graph)
        variants = []
        for index, variant in enumerate(request["variants"]):
            root, predicate, cases = ((binding[1], binding[2][index], binding[3]) if binding else
                                      owning_cases(inventory, variant["selector"], grouped, undivided, family, direct))
            # An aggregate, a proved family case or a partitioned leaf is already bound to this method.
            if not aggregate and not family and not row["parameters"] and predicate != method and partition_segments(
                    row, variant["selector"], inventory) is None:
                raise ValueError(f"Selector does not run {method}")
            variants.append({"args": variant["args"], "recipe": variant["recipe"], "cases": cases,
                             "originalRoot": root, "originalPredicate": predicate})
        if request.get("retire", False):
            recipes = captured(selectors) if captured else {}
            if any(sorted(recipes.get(key, ())) != sorted(runs[key]) for key in selectors):
                raise ValueError(f"Retirement candidate needs each selector's captured recipe: {method}")
        path = Path(row["path"])
        if path.parent != Path("Crossing/Tests"):
            raise ValueError("Expected a Tests source")
        plans.append({
            "source": path.name, "sourceSha256": row["sourceSha256"],
            "method": row["method"], "gameLocal": row["game"], "declaringType": row["declaringType"],
            "exactHeader": row["header"], "exactOriginal": row["prefix"], "prefixSha256": row["prefixSha256"],
            "parameters": row["parameters"], "outputs": row["outputs"], "bindings": row["bindings"],
            "variants": variants, "boundary": request["boundary"],
            "startGameplay": not explicitly_timed.intersection(selectors),
            "assertionTrace": request.get("assertionTrace", True),
            "completeVariants": complete, "callerAnchors": anchors,
            "retireGenericTimeline": request.get("retire", False)})
    if deferred:
        verify_retirement_sources(plans, deferred)
    return plans


def canonical_json(value, *, newline=True):
    # The production companion schema has only ASCII field values.
    return (json.dumps(value, indent=2, ensure_ascii=True) + ("\n" if newline else "")).encode()


def sha256(data):
    return hashlib.sha256(data).hexdigest().upper()


def validate_final_timeline(folder, recipe):
    """No rewrite: final typed data was captured by the original case."""
    leaves = {"original.rcm", "inputs.json", "expected.json", "source.json"}
    if {p.name for p in folder.iterdir()} != leaves or any(not p.is_file() or p.is_symlink() for p in folder.iterdir()):
        raise ValueError("Incomplete or linked timeline")
    files = {name: (folder / name).read_bytes() for name in leaves}
    expected, source, inputs = (strict_json(files[n]) for n in ("expected.json", "source.json", "inputs.json"))
    if (source.get("recipe") != recipe or source.get("origin") != "simulator-generated" or
            not str(expected.get("inputType", "")).startswith("TimelineInputs`") or
            canonical_json(expected).replace(b"`", b"\\u0060") != files["expected.json"] or
            canonical_json(source) != files["source.json"] or
            any(source.get(key) != sha256(files[name]) for key, name in
                (("archiveSha256", "original.rcm"), ("inputsSha256", "inputs.json"), ("expectedSha256", "expected.json"))) or
            inputs.get("Opening", {}).get("CapturedArchiveSha256") != source["archiveSha256"] or
            inputs.get("Timeline", {}).get("Applied") != expected.get("applied") or
            inputs.get("Timeline", {}).get("EndTick") != source.get("EndTick")):
        raise ValueError("Changed final timeline closure")
    return source["archiveSha256"]


def batch(project, plans):
    if not isinstance(plans,list) or not plans:
        raise ValueError("Expected nonempty compiler plans")
    registry_path = project / "Tests/ScenarioSaved.cs"
    catalogue_path = project / "Tests/Fixtures/Situations/catalogue.json"
    original = {registry_path:registry_path.read_text(), catalogue_path:catalogue_path.read_text()}
    changed = dict(original)
    catalogue = strict_json(original[catalogue_path])
    for plan in plans:
        source_name = plan["source"]
        if (Path(source_name).name != source_name or not source_name.endswith(".cs") or
                source_name == registry_path.name or "exactOriginal" not in plan):
            raise ValueError("Expected a compiler-described Tests C# source")
        path = project / "Tests" / source_name
        if path not in original:
            original[path] = changed[path] = path.read_text()
        retire = plan.get("retireGenericTimeline",False)
        # Existing IDs may be declared by interpolation in the C# registry.
        # Check the authoritative catalogue and archived directories too,
        # before touching any source or constructing an unsafe path.
        ids = [row["recipe"] for row in plan["variants"]]
        if any(not RECIPE.fullmatch(recipe) or len(recipe) > 64 for recipe in ids):
            raise ValueError("Invalid compiler recipe name")
        if not retire:
            existing = {recipe for values in catalogue["cases"].values() for recipe in values}
            for recipe in ids:
                folder = catalogue_path.parent / recipe
                if recipe in existing or folder.exists() or folder.is_symlink():
                    raise ValueError(f"Existing preparation recipe: {recipe}")
        if retire:
            for row in plan["variants"]:
                recipe = row["recipe"]
                folder = catalogue_path.parent / recipe
                if recipe in plan.get("qualified",[v["recipe"] for v in plan["variants"]]):
                    validate_final_timeline(folder,recipe)
                elif folder.exists() or folder.is_symlink():
                    raise ValueError("Preserve unqualified captures outside checkout before rollback")
        elif sha256(original[path].encode()).lower() != plan["sourceSha256"].lower():
            raise ValueError("Changed compiler input source")
        transform = compiler_timeline
        if plan.get("inheritedDuel"):
            from convert_inherited_preparation import transform
        changed[path], changed[registry_path], catalogue = transform(
            changed[path],changed[registry_path],catalogue,plan,retire=retire)
    changed[catalogue_path]=json.dumps(catalogue,indent=2,sort_keys=True)+"\n"
    return original,changed


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("plan", type=Path, help="one reviewed plan or a JSON array of plans")
    parser.add_argument("--facts", type=Path, help="full compiler facts: read PLAN as conversion requests")
    parser.add_argument("--original-capture", type=Path, metavar="ORIGINAL",
                        help="retained original capture root for a compiler-facts retirement candidate")
    parser.add_argument("--apply", action="store_true", help="write candidate changes (default: show diff)")
    args = parser.parse_args()
    if args.original_capture and not args.facts:
        parser.error("--original-capture requires --facts")
    project = Path(__file__).resolve().parent.parent
    plan = strict_json(args.plan.read_bytes())
    if args.facts:
        from scenario import grouped_probes
        inventory = strict_json((project / "Tools/checkout_inventory.json").read_bytes())
        captured = (lambda selectors: captured_recipes(args.original_capture, selectors)) if args.original_capture else None
        plan = compiler_plans(strict_json(args.facts.read_bytes()), inventory, plan, grouped_probes, captured)
    before, after = batch(project, plan if isinstance(plan, list) else [plan])
    if args.apply:
        # All validation succeeds before a single change. Recheck the same
        # original source snapshot immediately before writing.
        for path, text in before.items():
            if path.read_text() != text:
                raise ValueError(f"Concurrent source change: {path}")
    for path, text in before.items():
        if args.apply:
            if text != after[path]:
                path.write_text(after[path])
        else:
            print("".join(difflib.unified_diff(text.splitlines(True), after[path].splitlines(True),
                                              fromfile=str(path), tofile=str(path))), end="")


if __name__ == "__main__":
    main()
