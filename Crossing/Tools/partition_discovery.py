"""Join frozen reviewed predicates to exact compiler-resolved caller arms.

Discovery only: unmatched aliases, shared state and incomplete aggregates
are reported rather than silently converted to executable leaf names.
"""
from __future__ import annotations
from collections import Counter, defaultdict
import argparse,json,re
from pathlib import Path
from typing import Any
import checkout_checks
import scan_preparation_candidates

def literals(call: dict[str,Any]) -> dict[str,tuple[str,...]]:
    domains={}
    for loop in call["loops"]:
        m=re.fullmatch(r"new\s*\[\s*\]\s*\{\s*([^{}]+)\s*\}",loop["domain"])
        if not m:continue
        values=tuple(v.strip() for v in m[1].split(","))
        if not values or not all(re.fullmatch(r"(?:true|false|-?\d+|[A-Za-z_]\w*\.[A-Za-z_]\w*)",v) for v in values):continue
        domains[loop["variable"]]=values
    for loop in call["forLoops"]:
        m=re.fullmatch(r"\s*for\s*\(\s*int\s+(\w+)\s*=\s*0\s*;\s*\1\s*<\s*2\s*;\s*\1\+\+\s*\)\s*",loop)
        if m:domains[m[1]]=("0","1")
    return domains

def candidate_arm(method,predicate,call):
    # Explicit parameter types and argument values, never positional guesses.
    import itertools
    parts=predicate.split("/")
    positions=[n for n,p in enumerate(parts) if p.split(".")[-1]==method["name"]]
    if len(positions)!=1:return None
    dimensions=parts[positions[0]+1:]
    params=method["parameters"]
    if len(params)!=len(dimensions) or any(p["type"]=="global::Crossing.Duel" for p in params):return None
    ds=literals(call)
    values=[]
    for arg in call["arguments"]:
        expr=arg["expression"]
        if expr in ds:values.append(ds[expr])
        elif re.fullmatch(r"(?:true|false|-?\d+|[A-Za-z_]\w*\.[A-Za-z_]\w*)",expr) and (expr[0].isupper() or "." not in expr):values.append((expr,))
        else:return None
    if len(values)!=len(params):return None
    choices=[]
    for variant in itertools.product(*values):
        mapped=[]
        for param,arg in zip(params,variant,strict=True):
            if param["name"] in ("seat","bank") and arg in ("0","1"):
                mapped.append({"seat-"+arg,arg})
            else:mapped.append({arg,arg.rsplit(".",1)[-1]})
        # Inventory order may differ from method parameter order. Match
        # unique textual dimensions exactly; repeated/ambiguous values reject.
        if all(sum(token in group for group in mapped)==1 for token in dimensions) and all(sum(token in group for token in dimensions)==1 for group in mapped):
            choices.append(variant)
    return choices[0] if len(choices)==1 else None

def build(root:Path,compiler:dict[str,Any], inherited: list[dict[str,Any]], direct: list[dict[str,Any]]):
    inv=json.loads((root/"Crossing/Tools/checkout_inventory.json").read_text())
    reviewed=checkout_checks.reviewed_gameplay(inv,{r[0]:r[4] for r in inv["managedRoutes"]})
    catalogue=json.loads((root/"Crossing/Tests/Fixtures/Situations/catalogue.json").read_text())["cases"]
    lexical=scan_preparation_candidates.current_manifest(root)
    by_identity={(r["originalRoot"],r["originalPredicate"]):r for r in lexical["candidates"]+lexical["excluded"]}
    methods=defaultdict(list)
    for m in compiler["methods"]:methods[m["name"]].append(m)
    known={}
    for name,plans in (("compiler-inherited",inherited),("compiler-direct",direct)):
        for plan in plans:
            for v in plan["variants"]:
                identity=v["originalRoot"],v["originalPredicate"]
                if identity in known:raise ValueError("Repeated compiler original predicate")
                known[identity]=(name, v["recipe"],v["cases"])
    categories=Counter();rows=[];partitions=defaultdict(list)
    for case in reviewed["caseBindings"]:
        if case["classification"]!="eligible-candidate":continue
        identity=case["root"],case["predicate"]
        ids=[case["selector"]] if case["selector"] else case.get("selectors",[])
        row={"root":identity[0],"predicate":identity[1],"selectors":ids}
        if ids and all(s in catalogue for s in ids):
            category="catalogue-bound"
        elif identity in known:
            category,recipe,targets=known[identity]
            row.update(recipe=recipe,candidateSelectors=targets,fixturePresent=any(recipe in catalogue.get(target,[]) for target in targets))
        else:
            lead=by_identity[identity]
            if lead.get("methodCandidate",{}).get("sites"):
                s=lead["methodCandidate"]["sites"][0]
                row["frontier"]={"helper":s["helper"],"path":lead["methodCandidate"]["path"],"method":lead["methodCandidate"]["method"],"anchorSha256":s["anchorSha256"],"category":lead["category"]}
            matches=[]
            for token in case["predicate"].split("/"):
                ms=methods.get(token.split(".")[-1],[])
                if len(ms)==1 and ms[0] not in matches:matches.append(ms[0])
            if not matches:category="unresolved-frozen-alias"
            else:
                method=matches[-1]
                row["method"]={k:method[k] for k in ("name","path","line","anchorSha256","parameters","callers","openingCalls","fixtureCalls")}
                candidates=[]
                for call in method["callers"]:
                    args=candidate_arm(method,case["predicate"],call)
                    if args is not None and method["openingCalls"]:candidates.append((call,args))
                if len(candidates)==1 and not ids:
                    call,args=candidates[0]
                    parent=call["owner"]
                    owner=identity[0].rsplit("/",1)[-1]
                    # Parent must be a frozen root or existing recorded
                    # aggregate under this exact owner. Other call chains
                    # require independent alias/route review.
                    if parent==owner.split(".")[-1] or "DuelChecks."+parent in inv["managedProbeChildren"].get(owner,[]):
                        category="exact-caller-partition"
                        row.update(parent=parent,arguments=args,callSite=call)
                        partitions[(identity[0],parent)].append(row)
                    else:category="caller-outside-current-owner"
                elif ids and row.get("frontier"):category="existing-selector-common-frontier"
                elif row.get("frontier"):category="common-frontier-owner-or-cut-review"
                elif not method["parameters"]:category="aggregate-or-parameterless-owner"
                elif not method["callers"]:category="parameterized-no-resolved-caller"
                else:category="unsupported-or-unmapped-arguments"
        categories[category]+=1
        rows.append({**row,"category":category,"qualified":False})
    if sum(categories.values())!=reviewed["eligibleCandidates"]:raise ValueError("Lost frozen eligible original")
    return {"schema":1,"eligible":reviewed["eligibleCandidates"],"categories":dict(sorted(categories.items())),"rows":rows,
            "partitionCandidates":[{"root":k[0],"parent":k[1],"leaves":[{"predicate":r["predicate"],"arguments":r["arguments"],"callSite":r["callSite"]} for r in v]} for k,v in sorted(partitions.items())]}
if __name__=="__main__":
    p=argparse.ArgumentParser(description=__doc__);p.add_argument("compiler",type=Path);p.add_argument("--inherited",type=Path);p.add_argument("--direct",type=Path);p.add_argument("--output",type=Path)
    a=p.parse_args(); read=lambda path:json.loads(path.read_text()) if path else []
    result=build(Path(__file__).resolve().parents[2],read(a.compiler),read(a.inherited),read(a.direct))
    text=json.dumps(result,indent=2,sort_keys=True)+"\n"
    if a.output:a.output.open("x").write(text)
    else:print(text,end="")
