"""Generate exact independent leaf delegates from compiler-resolved finite loops.

A whole parent is admitted only when all actual calls match the complete
frozen predicate set. Parent method is unchanged. Unknown aliases, shared
Duel parameters, and incomplete domains are rejected rather than guessed.
"""
from __future__ import annotations
import argparse,json,re
from collections import defaultdict
from difflib import unified_diff
from pathlib import Path
from typing import Any
from partition_discovery import literals
from scan_preparation_candidates import mask_source,close,digest

def once(s,a,b):
    if s.count(a)!=1:raise ValueError("Nonunique dispatch anchor")
    return s.replace(a,b,1)

def safe_parent(source,name,calls):
    masked=mask_source(source)
    matches=list(re.finditer(r"\b(?:private|internal|public)\s+static\s+void\s+"+re.escape(name)+r"\s*\(\s*\)\s*\{",masked))
    if len(matches)!=1:return False
    m=matches[0];end=close(masked,m.end(),"{","}")
    if end is None:return False
    body=source[m.end():end-1]
    # Only one two-seat loop, direct invocations, and optional Console
    # summary. No stateful prefix, branch-level setup, or shared Duel.
    pattern=r"\s*for\s*\(\s*int\s+(\w+)\s*=\s*0\s*;\s*\1\s*<\s*2\s*;\s*\1\+\+\s*\)\s*(?:\{(?P<loop>[^{}]*)\}|(?P<single>[^;{}]+;))\s*(?:Console\.WriteLine\([^;]*\);\s*)*"
    parsed=re.fullmatch(pattern,body,re.S)
    if not parsed:return False
    actual=[v.strip() for v in (parsed["loop"] or parsed["single"]).split(";") if v.strip()]
    return sorted(actual)==sorted(c["anchor"] for _,c in calls) and all(seat_domain(c)=={parsed[1]:("0","1")} for _,c in calls)

def seat_domain(call):
    ds=literals(call)
    if ds:return ds
    # Single-statement for loops carry the exact invocation in compiler
    # source. Admit only if both header and body match this call anchor.
    if len(call["forLoops"])==1:
        m=re.fullmatch(r"\s*for\s*\(\s*int\s+(\w+)\s*=\s*0\s*;\s*\1\s*<\s*2\s*;\s*\1\+\+\s*\)\s*"+re.escape(call["anchor"])+r";\s*",call["forLoops"][0])
        if m:return {m[1]:("0","1")}
    return {}

def kebab(name):
    return re.sub(r"(?<!^)(?=[A-Z])","-",name).lower()

def discover(root:Path,compiler:dict[str,Any],inventory:dict[str,Any]):
    methods=defaultdict(list)
    for row in compiler["methods"]:methods[row["name"]].append(row)
    all_calls=defaultdict(list)
    for row in compiler["methods"]:
        if row["declaringType"]!="Crossing.DuelChecks":continue
        for call in row["callers"]:all_calls[call["owner"]].append((row,call))
    result=[]
    for route,eligible,short in inventory["reviewedGameplayDue"]["unbound"]:
        owner=route.rsplit("/",1)[-1];children=inventory["managedProbeChildren"].get(owner,[])
        for aggregate in children:
            parent=aggregate.rsplit(".",1)[-1]
            if len(methods[parent])!=1 or methods[parent][0]["parameters"]:continue
            prefix=parent+"/";frozen=[p for p in eligible+short if p.startswith(prefix)]
            if not frozen:continue
            calls=all_calls[parent]
            if not calls:continue
            src=(root/methods[parent][0]["path"]).read_text()
            if not safe_parent(src,parent,calls):continue
            leaves=[];seen=set();valid=True
            # Actual call order from compiler source lines, then seat order.
            calls.sort(key=lambda pair:pair[1]["line"])
            for seat in (0,1):
                for method,call in calls:
                    params=method["parameters"];args=call["arguments"]
                    if not params or params[0]["type"]!="int" or params[0]["name"] not in ("seat","bank") or len(params)!=len(args) or any(p["type"] not in ("int","bool") and not p["type"].startswith("global::Crossing.") for p in params):
                        valid=False;break
                    domain=seat_domain(call);loopvar=next(iter(domain))
                    if args[0]["expression"]!=loopvar:valid=False;break
                    values=[str(seat)];labels=[]
                    for param,arg in zip(params[1:],args[1:],strict=True):
                        expr=arg["expression"]
                        if not re.fullmatch(r"true|false|-?\d+|[A-Za-z_]\w*\.[A-Za-z_]\w*",expr):valid=False;break
                        values.append(expr);labels.append(expr.rsplit(".",1)[-1])
                    if not valid:break
                    name=method["name"]
                    options={f"{parent}/{name}/seat-{seat}"+("/"+"/".join(labels) if labels else ""),
                             f"{parent}/{name}"+("-"+"-".join(kebab(s) for s in labels) if labels else "")+f"/seat-{seat}"}
                    # Exact normalized selector for a named RunX enum arm.
                    # It is only accepted if independently frozen membership
                    # admits exactly one match for that actual call.
                    if len(calls)==1 and not labels:options.add(f"{parent}/seat-{seat}")
                    if labels and name.startswith("Run"):
                        options.add(f"{parent}/{kebab(name[3:])}-"+"-".join(kebab(v) for v in labels)+f"/seat-{seat}")
                    found=options&set(frozen)
                    if len(found)!=1:valid=False;break
                    predicate=found.pop()
                    if predicate in seen:valid=False;break
                    seen.add(predicate)
                    selector=f"DuelChecks.{parent}.{name}.{seat}"+("."+".".join(labels) if labels else "")
                    if len(route.split("/")[1]+"."+selector)>80:valid=False;break
                    leaves.append(dict(predicate=predicate,selector=selector,method=name,args=values,source=method["path"],methodSha256=method["anchorSha256"],callSite=call))
                if not valid:break
            if valid and seen==set(frozen):
                result.append(dict(root=route,owner=owner,parent=parent,aggregate=aggregate,source=methods[parent][0]["path"],sourceSha256=digest(src),leaves=leaves))
    return result

def generate(root,groups,guard_plan=None,qualified_plans=()):
    if not groups:raise ValueError("No complete compiler partitions")
    paths={}
    def change(path,fn):
        old=(root/path).read_text();paths[path]=(old,fn(old))
    # Exact membership independent from emitted delegates.
    rows=[(g["root"],leaf["predicate"],leaf["selector"],g["aggregate"]) for g in groups for leaf in g["leaves"]]
    if len(set(rows))!=len(rows):raise ValueError("Repeated compiler partition row")
    code='''#nullable enable
using System;
using System.Linq;

namespace Crossing
{
    // Generated from complete frozen call-domain partitions; original
    // aggregate methods remain unchanged and continue to own their logic.
    public static partial class DuelChecks
    {
        private static readonly (Action Parent, Checks.Family[] Leaves)[] CompilerPartitions = {
'''
    for g in groups:
        parent=g["parent"]
        code+=f"            ((Action){parent}, Checks.FromProbe({parent}, new[] {{\n"
        for leaf in g["leaves"]:
            code+=f'                Checks.Family.Probe(() => {leaf["method"]}({", ".join(leaf["args"])}), "{leaf["selector"]}"),\n'
        code+="            }).ToArray()),\n"
    code+='''        };

        internal static Checks.Family[]? CompilerPartition(Action parent) =>
            CompilerPartitions.SingleOrDefault(group => group.Parent == parent).Leaves;
    }
}
'''
    path="Crossing/Tests/GeneratedPreparationPartitions.cs"
    if (root/path).exists():raise ValueError("Existing generated dispatcher; regenerate whole map explicitly")
    paths[path]=("",code)
    def checks(s):
        a="            if (probe==DuelChecks.RetakeChecks)"
        return once(s,a,"            if (DuelChecks.CompilerPartition(probe) is Checks.Family[] generated)\n            {\n                foreach (var item in generated) yield return item;\n            }\n            else if (probe==DuelChecks.RetakeChecks)")
    change("Crossing/Tests/Checks.cs",checks)
    def family(s):
        a="var regular=probes.Where(p=>";s=once(s,a,a+"DuelChecks.CompilerPartition(p)==null && ")
        # Apply before final ToArray across either current Civic partition state.
        match=re.search(r"(\.Concat\(probes\.Contains\(\(Action\)DuelChecks\.(?:StandingChecks|LandmarkChecks|CustodianServices)\) \? (?:StandingCases|LandmarkCases|CivicCases) : Array\.Empty<Family>\(\)\))\.ToArray\(\);",s)
        if not match:raise ValueError("Changed branch concat")
        return once(s,match[0],match[1]+"\n                .Concat(probes.SelectMany(p=>DuelChecks.CompilerPartition(p) ?? Array.Empty<Family>())).ToArray();")
    change("Crossing/Tests/CheckFamilies.cs",family)
    def inventory(s):
        obj=json.loads(s)
        for g in groups:
            old=obj["managedProbeChildren"][g["owner"]]
            if g["aggregate"] not in old:raise ValueError("Lost parent selector")
            obj["managedProbeChildren"][g["owner"]]=[leaf["selector"] for item in old for leaf in (g["leaves"] if item==g["aggregate"] else [{"selector":item}])]
            a="      "+json.dumps(g["aggregate"])
            s=once(s,a,",\n".join("      "+json.dumps(leaf["selector"]) for leaf in g["leaves"]))
        marker='    "childSelectors": ['
        s=once(s,marker,'    "compilerPartitions": [\n'+",\n".join("      "+json.dumps(list(row)) for row in rows)+'\n    ],\n'+marker)
        return once(s,marker,marker+"\n"+"".join("      "+json.dumps([r,p,r.split("/")[1]+"."+k])+",\n" for r,p,k,_ in rows).rstrip("\n"))
    change("Crossing/Tools/checkout_inventory.json",inventory)
    def review(s):
        a='    children = review["childSelectors"]'
        s=once(s,a,a+'''
    partitions = review.get("compilerPartitions", [])
    compiler_rows = {(root, predicate): suffix for root, predicate, suffix, parent in partitions}
    known_originals = {(root, name) for root, name, _ in additional}
    workspace.require(len(compiler_rows) == len(partitions) and compiler_rows.keys() <= known_originals and all(suffix.startswith(parent + ".") for _, _, suffix, parent in partitions),
                      "Missing or duplicated compiler partition original")
''')
        a='        if (root, name) in FLIGHT_TRAIL_BINDINGS:'
        return once(s,a,'''        if (root, name) in compiler_rows:
            suffix = compiler_rows[root, name]
            workspace.require(suffix in catalogue["managedProbeChildren"].get(owner, ()),
                              "Compiler partition is not registered")
            expected.append((root, name, f"{provider}.{suffix}"))
            continue
'''+a)
    change("Crossing/Tools/checkout_checks.py",review)
    # Add generated alternatives after RidgeFocus override, immediately
    # before TacticalIntegration condition, not before it.
    def scenario2(s):
        a='        if owner == "DuelChecks.IndustrialHarvest":'
        s=once(s,a,'''        generated = [suffix for root, _, suffix, actual_parent in catalogue["reviewedGameplayDue"].get("compilerPartitions", [])
                     if root.rsplit("/", 1)[-1] == owner]
        if generated:
            pattern = rf"(?:{pattern}|{'|'.join(re.escape(name) for name in generated)})"
'''+a)
        marker='    observed = [prefix + row["key"].removeprefix(provider + ".") for row in jobs]'
        s=once(s,marker,marker+'''
    generated_owners = {prefix + suffix: actual_parent for root, _, suffix, actual_parent in
                        catalogue["reviewedGameplayDue"].get("compilerPartitions", [])
                        if prefix + suffix in expected}
    if any(job.get("owner") != generated_owners[key] for key, job in zip(observed, jobs, strict=True)
           if key in generated_owners):
        raise ValueError("Compiler partition actual assertion owner differs")
''')
        return s
    change("Crossing/Tools/scenario.py",scenario2)
    # Existing aggregate fixtures move only through previously qualified
    # original identities, never recipe-name inference. Do not transfer an
    # unqualified or missing recipe into a newly registered leaf.
    if guard_plan or qualified_plans:
        def catalogue(s):
            obj=json.loads(s)
            plans=list(qualified_plans)
            if guard_plan:
                variants=[]
                group=next(g for g in groups if g["parent"]=="StandingInteractions")
                for seat,recipe in enumerate(guard_plan["recipes"]):
                    leaf=next(l for l in group["leaves"] if l["method"]==guard_plan["method"] and l["args"]==[str(seat)])
                    variants.append({"recipe":recipe,"cases":guard_plan["cases"],"originalRoot":group["root"],"originalPredicate":leaf["predicate"]})
                plans.append({"variants":variants})
            exact={(g["root"],leaf["predicate"]):leaf["selector"] for g in groups for leaf in g["leaves"]}
            transfers=defaultdict(dict)
            for plan in plans:
                for v in plan["variants"]:
                    selector=exact.get((v["originalRoot"],v["originalPredicate"]))
                    if not selector:continue
                    for case in v["cases"]:
                        transfers[case][v["recipe"]]=case.split(".")[0]+"."+selector
            for group in groups:
                aliases=[key for key in obj["cases"] if key.endswith("."+group["parent"])]
                for case in aliases:
                    ids=obj["cases"].pop(case)
                    if not ids or len(set(ids))!=len(ids) or not set(ids)<=transfers.get(case,{}).keys():
                        raise ValueError("Changed or unqualified original aggregate recipe set")
                    for recipe in ids:
                        leaf=transfers[case][recipe]
                        if leaf in obj["cases"]:raise ValueError("Duplicate leaf recipe selector")
                        obj["cases"][leaf]=[recipe]
            return json.dumps({**obj,"cases":dict(sorted(obj["cases"].items()))},indent=2)+"\n"
        change("Crossing/Tests/Fixtures/Situations/catalogue.json",catalogue)
    patch=[]
    for p,(a,b) in paths.items():
        patch.append(f"diff --git a/{p} b/{p}\n")
        if not a:patch.append("new file mode 100644\n")
        patch.append("".join(unified_diff(a.splitlines(True),b.splitlines(True),fromfile="a/"+p if a else "/dev/null",tofile="b/"+p)))
    return "".join(patch)

if __name__=="__main__":
    p=argparse.ArgumentParser(description=__doc__);p.add_argument("compiler",type=Path);p.add_argument("output",type=Path);p.add_argument("--guard-plan",type=Path)
    a=p.parse_args();root=Path(__file__).resolve().parents[2];compiler=json.loads(a.compiler.read_text());inv=json.loads((root/"Crossing/Tools/checkout_inventory.json").read_text())
    groups=discover(root,compiler,inv)
    patch=generate(root,groups,json.loads(a.guard_plan.read_text()) if a.guard_plan else None)
    a.output.open("x").write(patch)
    print(json.dumps({"groups":[{"parent":g["parent"],"leaves":len(g["leaves"])} for g in groups],"total":sum(len(g["leaves"]) for g in groups)},indent=2))
