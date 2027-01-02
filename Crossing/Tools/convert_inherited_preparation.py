"""Install exact compiler-described preparation cuts on a caller-provided Duel.

Original callbacks are lazy and only run in capture/author mode. The caller
still owns any shared geometry used by unconverted siblings. A normal
restored test must never evaluate a discarded original opening.
"""
from __future__ import annotations
import json
import re
from math import prod
from hashlib import sha256


def verify_source_authority(facts, root):
    """Require the same compiler input set and bytes before inherited rewrites."""
    from pathlib import Path
    authority = facts.get("sourceAuthority")
    configuration = {"Crossing/Tests/CheckSources.props", "Crossing/Tools/preparation_operations.json"}
    if (not isinstance(authority, dict) or set(authority) != {"patterns", "sources", "configuration"}
            or set(authority["configuration"]) != configuration
            or "Crossing/Tests/*.cs" not in authority["patterns"]):
        raise ValueError("Missing inherited compiler source authority")
    actual = set()
    for entry in authority["patterns"]:
        path = Path(entry)
        if (path.is_absolute() or ".." in path.parts or "*" in str(path.parent)
                or "**" in entry or not entry.endswith(".cs")):
            raise ValueError("Invalid inherited compiler source scope")
        actual.update(p.relative_to(root).as_posix() for p in root.glob(entry))
    if actual != set(authority["sources"]):
        raise ValueError("Changed inherited compiler input set")
    for entry, expected in {**authority["sources"], **authority["configuration"]}.items():
        path = root / entry
        if (path.resolve() != path or not path.is_file() or
                sha256(path.read_text().encode()).hexdigest() != expected):
            raise ValueError(f"Changed inherited compiler input: {entry}")


def compiler_plan(facts, inventory, request, graph):
    """Resolve an exact inherited cut and its finite caller argument domain."""
    from itertools import product
    from pathlib import Path
    from convert_preparation import ARGUMENT, compiler_source, direct_registration, enum_constant, verify_aggregate_source
    from preparation_source import digest

    if request.get("assertionTrace", True) is not True:
        raise ValueError("Inherited conversion requires the original assertion trace")
    method = request["method"]
    matches = [row for row in facts["candidates"]
               if row["declaringType"] + "." + row["method"] == "Crossing." + method and
               row["prefixSha256"] == request["inheritedCut"]]
    if len(matches) != 1 or matches[0]["inherited"] is not True or matches[0]["invalid"]:
        raise ValueError(f"Unproved inherited compiler cut: {method}")
    row, = matches
    path = row["path"]
    if Path(path).parent != Path("Crossing/Tests") or digest(compiler_source(path)) != row["sourceSha256"]:
        raise ValueError(f"Changed inherited compiler source: {method}")

    variants = request["variants"]
    selector = variants[0]["selector"]
    provider, _, owner = selector.partition(".")
    root = f"case:public/{provider}/{owner}"
    routes = [r for r in inventory["managedRoutes"] if r[0] == root or r[2] == owner or r[5] == root]
    identities = graph.named["Crossing." + owner]
    if (routes != [[root, provider, owner, path, "ordinary", None]] or len(identities) != 1 or
            any(v["selector"] != selector for v in variants) or
            owner in inventory["managedProbeChildren"] or
            any(owner in children for children in inventory["managedProbeChildren"].values())):
        raise ValueError(f"Expected one ordinary inherited caller: {selector}")
    caller, = identities
    registration = direct_registration(facts, graph, provider, owner, caller["id"])
    sources = registration.get("sources")
    if (not sources or any(Path(name).parent != Path("Crossing/Tests") or digest(compiler_source(name)) != sha
                           for name, sha in sources.items())):
        raise ValueError(f"Changed inherited registry source: {selector}")

    declaration = [m for m in facts["methods"] if (m["path"], m["line"], m["name"]) == (path, row["line"], row["method"])]
    parent = [m for m in facts["methods"] if (m["path"], m["line"], m["name"]) == (path, caller["line"], caller["name"])]
    targets = [n for n in graph.named["Crossing." + method] if (n["path"], n["line"]) == (path, row["line"])]
    if len(declaration) != 1 or len(parent) != 1 or len(targets) != 1:
        raise ValueError(f"Missing or ambiguous inherited caller facts: {method}")
    leaf, = declaration
    target, = targets
    parent, = parent
    predicate_proof = leaf["inheritedPredicate"]
    if (leaf["callers"] != row["callers"] or not row["callers"] or not predicate_proof or
            predicate_proof["casePrefix"] not in (None, selector)):
        raise ValueError(f"Missing exact typed inherited predicate or case owner: {method}")
    links = [(e["from"], e["kind"], e["line"], e["dynamicDispatch"]) for e in graph.incoming[target["id"]]]
    mentions = [{"path": path, "line": site["line"], "use": "invocation"} for site in row["callers"]]
    if (links != [(caller["id"], "invocation", site["line"], False) for site in row["callers"]] or
            [ref for ref in row["references"] if ref["use"] != "name-only"] != mentions):
        raise ValueError(f"Unexpected inherited dispatch edge: {method}")
    factories = {frontier.get("returningLocalFactory") for frontier in facts["earlyFrontiers"]
                 if frontier["sourceSha256"] == row["sourceSha256"] and frontier["ownerSymbol"] == caller["id"] and
                 frontier.get("returningLocalFactory") and not frontier["omitted"]}
    by_arguments, values_seen = {}, set()
    params = row["parameters"][1:]
    for call in row["callers"]:
        if (call.get("inheritedDispatch") is not True or call["openingProducer"] not in factories or
                call["ownerSha256"] != parent["anchorSha256"] or call["path"] != path or call["forLoops"] or
                len(call["arguments"]) != len(params) + 1):
            raise ValueError(f"Unproved inherited caller control or fresh opening: {method}")
        verify_aggregate_source({path: row["sourceSha256"]}, path, call["anchor"], selector, compiler_source)
        loops = {loop["variable"]: loop["domain"] for loop in call["loops"]}
        cols, numeric_cols, used = [], [], set()
        for i, (arg, param) in enumerate(zip(call["arguments"][1:], params, strict=True), 1):
            expression, syntax_type = arg["expression"], param["type"]
            if expression in loops:
                found = re.fullmatch(r"new\s*\[\]\s*\{([^{}]*)\}", loops[expression])
                if not found or syntax_type not in ARGUMENT or arg.get("type") != syntax_type or arg["constant"]:
                    raise ValueError(f"Unproved inherited loop argument: {method}")
                values = [s.strip() for s in found[1].split(",")]
                if len(set(values)) != len(values) or not all(ARGUMENT[syntax_type].fullmatch(s) for s in values):
                    raise ValueError(f"Invalid inherited loop domain: {method}")
                cols.append(values)
                numeric_cols.append(values)
                used.add(expression)
            elif syntax_type in ARGUMENT:
                expected = int if syntax_type == "int" else bool
                if (arg["constant"] is not True or type(arg["constantValue"]) is not expected or
                        arg.get("type") != syntax_type or not ARGUMENT[syntax_type].fullmatch(expression)):
                    raise ValueError(f"Unproved inherited positional argument: {method}")
                cols.append([expression])
                numeric_cols.append([expression])
            else:
                value = enum_constant(arg, leaf["parameters"][i], leaf["parameterKinds"][i], syntax_type)
                if arg.get("enumMember") != expression.rpartition(".")[2]:
                    raise ValueError(f"Unproved canonical inherited enum name: {method}")
                cols.append([expression])
                numeric_cols.append([value])
        if used != set(loops) or len(loops) != len(call["loops"]) or not cols or prod(map(len, cols)) > len(variants):
            raise ValueError(f"Incomplete inherited loop binding: {method}")
        for args, numbers in zip(product(*cols), product(*numeric_cols), strict=True):
            if args in by_arguments or numbers in values_seen:
                raise ValueError(f"Repeated inherited argument binding: {method}")
            by_arguments[args] = call
            values_seen.add(numbers)
    requested = [tuple(variant["args"]) for variant in variants]
    if len(set(requested)) != len(requested) or set(requested) != set(by_arguments):
        raise ValueError(f"Incomplete inherited argument domain: {method}")

    due = inventory["reviewedGameplayDue"]
    frozen = [p for key, eligible, short in due["unbound"] if key == root for p in eligible + short
              if p.startswith(row["method"] + "/")]
    bound = [(p, selected) for key, p, selected in due["childSelectors"] if key == root and p in frozen]
    result = []
    for variant, args in zip(variants, requested, strict=True):
        values = {p["name"]: v.capitalize() if p["type"] == "bool" else v.rpartition(".")[2]
                  for p, v in zip(params, args, strict=True)}
        predicate = "".join(part["literal"] if part["parameter"] is None else values[part["parameter"]]
                            for part in predicate_proof["parts"])
        site = by_arguments[args]
        result.append({**variant, "callSite": site, "openingArgument": site["arguments"][0]["expression"],
                       "originalRoot": root, "originalPredicate": predicate, "cases": [selector]})
    witness = sorted(v["originalPredicate"] for v in result)
    if witness != sorted(frozen) or [(p, selector) for p in witness] != sorted(bound) or len(set(witness)) != len(witness):
        raise ValueError(f"Incomplete frozen inherited predicates: {method}")
    if type(row["startGameplay"]) is not bool:
        raise ValueError("Missing compiler gameplay timing choice")
    return {"source": Path(path).name, "sourceSha256": row["sourceSha256"], "method": row["method"],
            "gameLocal": row["game"], "declaringType": row["declaringType"], "exactHeader": row["header"],
            "exactOriginal": row["prefix"], "prefixSha256": row["prefixSha256"], "parameters": row["parameters"],
            "outputs": row["outputs"], "bindings": row["bindings"], "variants": result,
            "boundary": request["boundary"], "startGameplay": row["startGameplay"],
            "assertionTrace": request.get("assertionTrace", True), "completeVariants": True, "inheritedDuel": True}


def transform(source, registry, catalogue, plan, *, retire=False):
    # Reuse the generic compiler projection validator rather than maintain
    # a second type grammar or saved-situation contract.
    from convert_preparation import (one, typed_binding, timeline_start_argument,
                                     IDENTIFIER, SCALAR_TYPE, PROPERTY, LITERAL, RECIPE, MARKER)
    method, game, declaring = (plan[k] for k in ("method", "gameLocal", "declaringType"))
    original, header = (plan[k] for k in ("exactOriginal", "exactHeader"))
    if not IDENTIFIER.fullmatch(method) or not IDENTIFIER.fullmatch(game) or not SCALAR_TYPE.fullmatch(declaring):
        raise ValueError("Invalid inherited method identity")
    if not original.startswith(header) or not original.endswith(";\n") or sha256(original.encode()).hexdigest().lower()!=plan["prefixSha256"].lower():
        raise ValueError("Changed inherited compiler prefix")
    if re.search(r"\b(?:Require|Assert|Check|Expect)\s*\(", original.removeprefix(header)):
        raise ValueError("Independent assertion before inherited preparation cut")
    parameters, variants, outputs, bindings = (plan[k] for k in ("parameters","variants","outputs","bindings"))
    if not parameters or parameters[0]!={"name":game,"type":"Duel"}:
        raise ValueError("Expected exact Duel inherited parameter")
    params=[p["name"] for p in parameters[1:]]
    types=[p["type"] for p in parameters[1:]]
    if len(set(params))!=len(params) or not all(IDENTIFIER.fullmatch(n) for n in params) or not all(SCALAR_TYPE.fullmatch(t) for t in types):
        raise ValueError("Unsupported inherited parameter")
    signature=", ".join(t+" "+n for t,n in zip(types,params,strict=True))
    owner="global::"+declaring
    typ=method+"Outputs";author="Author"+method
    replacement=header.replace("Duel "+game, "global::System.Func<Duel> originalGame",1)
    if replacement==header:raise ValueError("Cannot bind original inherited opening lazily")
    recipes=[v["recipe"] for v in variants]
    # Each compiler-resolved call is a distinct static invocation. Only
    # literal dimensions and the explicitly enumerated loop variable select
    # a saved recipe; dynamic geometry is restored from typed outputs.
    selectors=[]
    call_changes={}
    retired_calls={}
    keys=None
    for row in variants:
        call=row["callSite"];args=call["arguments"];patterns=iter(row["args"]);selected=[]
        if sha256(call["anchor"].encode()).hexdigest()!=call["anchorSha256"]:
            raise ValueError("Changed compiler caller anchor")
        if len(args)!=len(parameters) or row["openingArgument"]!=args[0]["expression"]:
            raise ValueError("Unsupported or mismatched inherited call site")
        for param,arg in zip(params,args[1:],strict=True):
            expr=arg["expression"]
            if any(loop["variable"]==expr for loop in call["loops"]) or LITERAL.fullmatch(expr) and not expr.startswith(("p.","reserve.")):
                # Member accesses on caller geometry are not variant keys.
                if arg["symbol"] in ("(int X, int Y).X","(int X, int Y).Y"):continue
                selected.append(param)
        if keys is None:keys=selected
        if keys!=selected or len(row["args"])!=len(keys) or not all(LITERAL.fullmatch(x) for x in row["args"]):
            raise ValueError("Changed inherited variant dimensions")
        opening=args[0]["expression"]
        anchor=call["anchor"]
        prefix=method+"("+opening+","
        if not anchor.startswith(prefix):raise ValueError("Unexpected original invocation")
        selected_args=[arg["expression"] for param,arg in zip(params,args[1:],strict=True) if param in keys]
        retired=method+"("+", ".join(selected_args)+")"
        eager=call.get("eagerOpening")
        if eager is not None:
            factory, separator, argument=opening.partition("(")
            if not IDENTIFIER.fullmatch(factory) or separator!="(" or argument!=eager+")":
                raise ValueError("Changed eager inherited opening argument")
            anchor+=";"
            lazy=f"{{ var __preparedOpening = {eager}; "+method+"(() => "+factory+"(__preparedOpening),"+anchor[len(prefix):]+" }"
            retired=f"{{ _ = {eager}; {retired}; }}"
        else:
            lazy=method+"(() => "+opening+","+anchor[len(prefix):]
        if anchor in call_changes and call_changes[anchor]!=lazy:raise ValueError("Conflicting lazy caller")
        call_changes[anchor]=lazy
        retired_calls[lazy]=retired
        selectors.append(tuple(row["args"]))
    if not keys or len(set(selectors))!=len(selectors) or len(set(recipes))!=len(recipes) or not all(RECIPE.fullmatch(x) for x in recipes):
        raise ValueError("Ambiguous inherited variants")
    names=[o["name"] for o in outputs]
    if len(set(names))!=len(names) or not all(IDENTIFIER.fullmatch(n) for n in names) or not all(SCALAR_TYPE.fullmatch(o["type"].removeprefix("global::")) and PROPERTY.fullmatch(o["expression"]) for o in outputs):
        raise ValueError("Unsupported inherited compiler output")
    used=[];seen=set();rebuilt=[];retired_rebuilt=[]
    for binding in bindings:
        local,expr=(binding[k] for k in ("local","expression"))
        if local in seen or not IDENTIFIER.fullmatch(local) or local in {game,"values","originalGame","__preparedRecipe"}:
            raise ValueError("Conflicting inherited binding")
        seen.add(local);used+=typed_binding(expr,names,game)
        if local in keys:
            if not re.fullmatch(r"values\.[A-Za-z_]\w*", expr):
                raise ValueError("Inherited dispatch identity requires a direct captured field")
            identity = (f"            if ({local}!={expr}) "
                        'throw new System.IO.InvalidDataException("Changed saved preparation arguments.");\n')
            # A wrong captured leaf must not overwrite the caller's selector.
            rebuilt.append(identity)
            retired_rebuilt.append(identity)
        else:
            rebuilt.append(f"            {'' if local in params else 'var '}{local}={expr};\n")
            retired_rebuilt.append(f"            var {local}={expr};\n")
    if len(used)!=len(names) or set(used)!=set(names):raise ValueError("Missing inherited live-out")
    declaration=f"        internal sealed record {typ}("+", ".join(o["type"]+" "+o["name"] for o in outputs)+");\n\n"
    setup=(f"        private static (Duel Game,{typ} Outputs) {author}(Duel {game}, {signature})\n        {{\n"+original.removeprefix(header)+
           f"            return ({game},new {typ}("+",".join(o["expression"] for o in outputs)+"));\n        }\n\n")
    timing = timeline_start_argument(plan)

    def wrapper(selected, *, fallback, original_callback):
        select=[r for r in variants if r["recipe"] in selected]
        key=keys[0] if len(keys)==1 else "("+",".join(keys)+")"
        arms=[]
        for row in select:
            pattern=row["args"][0] if len(keys)==1 else "("+",".join(row["args"])+")"
            arms.append(f'                {pattern} => "{row["recipe"]}",\n')
        arms.append("                _ => "+("null" if fallback else 'throw new ArgumentOutOfRangeException("prepared variant")')+"\n")
        mapping=f"            string{'?' if fallback else ''} __preparedRecipe={key} switch\n            {{\n"+"".join(arms)+"            };\n"
        callback=f", original:() => {author}(originalGame(),{','.join(params)})" if original_callback else ""
        if fallback:
            # Retired variants use data; other original variants retain a
            # single exact shared author, never a fake fixture or result.
            load=(f"            var ({game},values)=__preparedRecipe is string prepared\n"+
                  f"                ? Scenario.Situation.LoadTimeline<{typ}>(prepared{callback}{timing})\n"+
                  f"                : {author}(originalGame(),{','.join(params)});\n")
        else:
            load=f"            var ({game},values)=Scenario.Situation.LoadTimeline<{typ}>(__preparedRecipe{callback}{timing});\n"
        assertions="            using var __assertions=Scenario.Situation.PreparationAssertions(__preparedRecipe);\n" if plan.get("assertionTrace") else ""
        if not fallback and not original_callback:
            # Fully retired methods no longer accept a supplier or caller
            # geometry. Reconstitute the latter exclusively from saved data.
            retired_signature=", ".join(t+" "+n for t,n in zip(types,params,strict=True) if n in keys)
            retired_header=re.sub(r"\([^()]*\)", "(" + retired_signature + ")",header,count=1)
            return retired_header+mapping+load+"".join(retired_rebuilt)+assertions
        return replacement+mapping+load+"".join(rebuilt)+assertions
    def reg(row,provisional):
        r=row["recipe"]
        return (f'                recipes.Add("{r}", DefineTimeline<{owner}.{typ}>("{r}",\n'+f'                    {json.dumps(plan["boundary"])}'+(", captureFromCaller:true" if provisional else ", inheritedCapture:true")+(", assertionTrace:true" if plan.get("assertionTrace") else "")+"));\n")
    before=catalogue["cases"];updated=dict(before)
    if not retire:
        if author in source or any(json.dumps(r) in registry for r in recipes):
            raise ValueError("Conflicting inherited recipe")
        source=one(source,original,declaration+setup+wrapper(recipes,fallback=True,original_callback=True))
        for anchor,lazy in call_changes.items():source=one(source,anchor,lazy)
        registry=one(registry,MARKER,"".join(reg(row,True) for row in variants)+MARKER)
        for row in variants:
            for case in row["cases"]:updated[case]=[*updated.get(case,[]),row["recipe"]]
    else:
        qualified=plan.get("qualified",recipes)
        if not set(qualified)<=set(recipes) or len(set(qualified))!=len(qualified):
            raise ValueError("Invalid qualified inherited variants")
        complete=plan.get("completeVariants") is True and set(qualified)==set(recipes)
        for row in variants:
            recipe=row["recipe"]
            if {k for k,ids in before.items() if recipe in ids}!=set(row["cases"]):raise ValueError("Changed inherited recipe membership")
            registry=one(registry,reg(row,True),reg(row,False) if recipe in qualified else "")
            if recipe not in qualified:
                for case in row["cases"]:
                    updated[case]=[x for x in updated[case] if x!=recipe]
                    if not updated[case]:del updated[case]
        if not qualified:
            source=one(source,declaration+setup+wrapper(recipes,fallback=True,original_callback=True),original)
            for anchor,lazy in call_changes.items():source=one(source,lazy,anchor)
            return source,registry,{**catalogue,"cases":dict(sorted(updated.items()))}
        source=one(source,wrapper(recipes,fallback=True,original_callback=True),
                   wrapper(qualified,fallback=not complete,original_callback=False))
        if complete:
            if any(source.count(lazy)!=1 for lazy in call_changes.values()):raise ValueError("Changed inherited caller proof")
            source=one(source,setup,"")
            for lazy, call in retired_calls.items():source=one(source,lazy,call)
    return source,registry,{**catalogue,"cases":dict(sorted(updated.items()))}
