"""Generate exact typed return-ID adapters for reviewed fixture helpers; dry-run only."""
from __future__ import annotations
from dataclasses import dataclass
from difflib import unified_diff
from pathlib import Path
import argparse, json, re, sys

NAMES=("StageCrossingActor","StageScaleActor","CivicFixture","FleetActor")
IDENT=r"[A-Za-z_]\w*"
PARAM=re.compile(r"\s*(?:(int|bool|Hull)\s+("+IDENT+r")|\(\s*int\s+X\s*,\s*int\s+Y\s*\)\s+("+IDENT+r"))\s*(?:=\s*(?:false|true|-?\d+))?\s*(,|$)")
def once(src,old,new):
    if src.count(old)!=1:raise ValueError("Nonunique source anchor")
    return src.replace(old,new,1)
@dataclass(frozen=True)
class Op:
    name:str
    record:str
    tag:str
    signature:str
    args:tuple[str,...]
    fields:tuple[tuple[str,str,str],...]
    replay:tuple[str,...]

def parse(signature, allowed=NAMES):
    m=re.fullmatch(r"internal\s+int\s+("+IDENT+r")\s*\((.*)\)",signature,re.S)
    if not m or m[1] not in allowed:raise ValueError("Unsupported signature")
    name=m[1];ps=m[2];p=0;args=[];fields=[];replay=[]
    while p<len(ps):
        r=PARAM.match(ps,p)
        if not r or r.end()==p:raise ValueError("Unsupported parameter")
        kind,scalar,pair,delimiter=r.groups(); arg=scalar or pair
        if arg in args or delimiter=="," and r.end()==len(ps):raise ValueError("Duplicate or trailing parameter")
        args.append(arg)
        if scalar:
            prop=scalar[0].upper()+scalar[1:];fields.append((kind,prop,scalar));replay.append("op."+prop)
        else:
            fields.extend([("int","X",pair+".X"),("int","Y",pair+".Y")]);replay.append("(op.X, op.Y)")
        p=r.end()
    if len(set(x[1] for x in fields))!=len(fields) or ("int","Seat","seat") not in fields or ("Hull","Kind","kind") not in fields:raise ValueError("Unreviewed helper shape")
    return Op(name,name+"Preparation",re.sub(r"(?<!^)(?=[A-Z])","-",name).lower(),signature,tuple(args),tuple(fields),tuple(replay))

def instrument(src,row,mask,close,digest,allowed=NAMES):
    if digest(src)!=row["sourceSha256"]:raise ValueError("Changed source")
    op=parse(row["signature"],allowed)
    if src.count(op.signature)!=1 or op.name!=row["helper"]:raise ValueError("Ambiguous signature")
    at=src.index(op.signature);m=mask(src);tail=re.match(r"\s*\{",m[at+len(op.signature):])
    if not tail:raise ValueError("No block")
    begin=at+len(op.signature)+tail.end()
    end=close(m,begin,"{","}")
    if end is None or digest(src[at:end])!=row["methodAnchorSha256"]:raise ValueError("Changed method body")
    body=m[begin:end-1]
    if len(re.findall(r"\bnew\s+Scenario\.Edit\s*\(this\)",body))!=1 or not re.search(r"\busing\s+var\s+\w+\s*=\s*new\s+Scenario\.Edit\s*\(this\)\s*;",body):raise ValueError("No unique scoped edit")
    if re.search(r"\b(?:Step|Advance|Until|Staged|"+ "|".join(allowed)+r")\s*\(",body):raise ValueError("Nested or clock helper")
    if len(re.findall(r"\breturn\b",body))!=1 or not re.search(r"return\s+\w+\.Id\s*;\s*$",body):raise ValueError("Not a stable ID return")
    core=op.name+"SemanticCore"
    if re.search(r"\b"+core+r"\b",m):raise ValueError("Core collision")
    indent=src[src.rfind("\n",0,at)+1:at];inside=indent+"    "
    wrapper=(op.signature+"\n"+indent+"{\n"+inside+"var point = Scenario.SemanticSetup.Before(this);\n"+
             inside+"int id = "+core+"("+", ".join(op.args)+");\n"+inside+"if (point != null)\n"+inside+
             "    Scenario.SemanticSetup.RecordGenerated(point, this, (tick, cursor, sha) =>\n"+inside+
             f"        new Scenario.{op.record}(tick, cursor, sha, "+", ".join(x[2] for x in op.fields)+", id));\n"+
             inside+"return id;\n"+indent+"}\n\n"+indent)
    core_signature=once(op.signature,"internal int "+op.name,"private int "+core)
    return once(src,src[at:end],wrapper+core_signature+src[at+len(op.signature):end]),op

def augment(src,ops):
    if any(re.search(r"\b"+o.record+r"\b",src) for o in ops):raise ValueError("Already exists")
    src=once(src,"        internal abstract record PreparationOperation(","".join(f'        [JsonDerivedType(typeof({o.record}), "{o.tag}")]\n' for o in ops)+"        internal abstract record PreparationOperation(")
    records="".join("        [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]\n"+f"        internal sealed record {o.record}(int Tick, int InputIndex, string FixtureSha256,\n            "+", ".join(f"{k} {p}" for k,p,_ in o.fields)+", int ActorId) : PreparationOperation(Tick, InputIndex, FixtureSha256);\n\n" for o in ops)
    src=once(src,"        // Narrow, test-only adapter",records+"        // Narrow, test-only adapter")
    marker='                    default:\n                        throw new InvalidDataException("Unsupported semantic fixture operation.");\n                }\n'
    validation="".join(f"                    case {o.record} op when (uint)op.Seat < (uint)seats &&\n                        Enum.IsDefined(op.Kind) && op.ActorId > 0:\n                        return;\n" for o in ops)
    src=once(src,marker+"            }\n\n            internal static void ReplayFixture",validation+marker+"            }\n\n            internal static void ReplayFixture")
    replay="".join(f"                    case {o.record} op:\n                        if (game.{o.name}("+", ".join(o.replay)+') != op.ActorId)\n                            throw new InvalidDataException("Changed semantic placement actor identity.");\n                        break;\n' for o in ops)
    return once(src,marker+"                string actualDigest",replay+marker+"                string actualDigest")

def generate(root,manifest,names=NAMES):
    sys.dont_write_bytecode=True;sys.path.insert(0,str(root/"Crossing/Tools"))
    from scan_preparation_candidates import mask_source, close,digest
    selected=[r for r in manifest["helpers"] if r["helper"] in names]
    rows={r["helper"]:r for r in selected}
    if len(names)!=len(set(names)) or len(selected)!=len(rows) or set(rows)!=set(names):raise ValueError("Missing reviewed helper")
    changes={};ops=[]
    for name in names:
        row=rows[name];path=row["path"];old=(root/path).read_text()
        if path in changes or not path.startswith("Crossing/Tests/"):raise ValueError("Unexpected source")
        new,op=instrument(old,row,mask_source,close,digest,names);changes[path]=(old,new);ops.append(op)
    path="Crossing/Tests/ScenarioSemanticSetup.cs";old=(root/path).read_text();changes[path]=(old,augment(old,ops))
    return "".join(f"diff --git a/{p} b/{p}\n"+"".join(unified_diff(a.splitlines(True),b.splitlines(True),fromfile="a/"+p,tofile="b/"+p)) for p,(a,b) in changes.items())

if __name__=="__main__":
    p=argparse.ArgumentParser(description=__doc__);p.add_argument("root",type=Path);p.add_argument("manifest",type=Path);p.add_argument("output",type=Path);p.add_argument("--helper",action="append",help="Explicit compiler-reviewed internal helper name; repeat for each")
    args=p.parse_args();patch=generate(args.root,json.loads(args.manifest.read_text()),tuple(args.helper or NAMES));args.output.open("x").write(patch)
