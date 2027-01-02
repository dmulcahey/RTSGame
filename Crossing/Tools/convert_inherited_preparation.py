"""Install exact compiler-described preparation cuts on a caller-provided Duel.

Original callbacks are lazy and only run in capture/author mode. The caller
still owns any shared geometry used by unconverted siblings. A normal
restored test must never evaluate a discarded original opening.
"""
from __future__ import annotations
import json
import re
from hashlib import sha256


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
        lazy=method+"(() => "+opening+","+anchor[len(prefix):]
        if anchor in call_changes and call_changes[anchor]!=lazy:raise ValueError("Conflicting lazy caller")
        call_changes[anchor]=lazy
        selected_args=[arg["expression"] for param,arg in zip(params,args[1:],strict=True) if param in keys]
        retired_calls[lazy]=method+"("+", ".join(selected_args)+")"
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
        rebuilt.append(f"            {'' if local in params else 'var '}{local}={expr};\n")
        retired_rebuilt.append(f"            {'' if local in keys else 'var '}{local}={expr};\n")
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
