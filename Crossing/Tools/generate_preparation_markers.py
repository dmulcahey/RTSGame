"""Generate observation-only typed marker insertions from a compiler manifest.
No source rewrites or predicate qualification; exact selected anchors only.
"""
from __future__ import annotations
import argparse,json,re
from pathlib import Path
from hashlib import sha256
from difflib import unified_diff
from collections import defaultdict

def digest(s):return sha256(s.encode()).hexdigest()
def generate(root,manifest,sites):
    selected=[m for m in manifest["markers"] if m["site"] in sites]
    if len(sites)!=len(set(sites)) or len(selected)!=len(sites) or set(sites)!={r["site"] for r in selected}:
        raise ValueError("Missing/repeated marker source identity")
    groups=defaultdict(list)
    for m in selected:
        if m["qualification"]!="observation-only; prior assertions remain live" or m["omitted"]:
            raise ValueError("Marker lacks complete typed live-outs")
        groups[m["path"]].append(m)
    diff=[]
    for path,rows in groups.items():
        if not path.startswith("Crossing/Tests/") or ".." in Path(path).parts:raise ValueError("Invalid source path")
        source=(root/path).read_text();changed=source;records=[]
        for m in rows:
            if digest(source)!=m["sourceSha256"] or digest(m["anchor"])!=m["anchorSha256"] or source.count(m["anchor"])!=1:
                raise ValueError("Changed or ambiguous exact marker source")
            if not re.fullmatch(r"marker-[a-z0-9]+-[0-9a-f]{12}",m["site"]) or len(m["site"])>64:
                raise ValueError("Invalid marker ID")
            outputs=m["outputs"]
            if not all(re.fullmatch(r"(?:int|bool|global::Crossing\.[A-Za-z_]\w*)",o["type"]) and re.fullmatch(r"[A-Za-z_]\w*",o["name"]) and re.fullmatch(r"[A-Za-z_]\w*(?:\.[A-Za-z_]\w*)*",o["expression"]) for o in outputs) or len({o["name"] for o in outputs})!=len(outputs):
                raise ValueError("Invalid typed marker outputs")
            typ="PreparationMarker"+m["site"].rsplit("-",1)[-1]
            if typ in source:raise ValueError("Existing marker")
            records.append(f"        internal sealed record {typ}("+", ".join(o["type"]+" "+o["name"] for o in outputs)+");\n")
            indent=re.match(r"[ \t]*",m["anchor"])[0]
            if not m["anchor"].endswith("\n"):raise ValueError("Boundary does not end at a line")
            marker=(indent+f'if (Scenario.Situation.WantsPreparationMarker("{m["site"]}"))\n'+indent+
                    f'    Scenario.Situation.MarkPreparation("{m["site"]}", {m["game"]}, new {typ}('+", ".join(o["expression"] for o in outputs)+"));\n")
            if changed.count(m["anchor"])!=1:raise ValueError("Marker insertion overlap")
            changed=changed.replace(m["anchor"],m["anchor"]+marker,1)
        # Insert DTOs once into exact owning partial class; no layout or
        # assertions changed and all calls no-op outside explicit capture.
        anchor="    public static partial class DuelChecks\n    {\n"
        if changed.count(anchor)!=1:raise ValueError("Unexpected marker owner")
        changed=changed.replace(anchor,anchor+"".join(records)+"\n",1)
        diff.append(f"diff --git a/{path} b/{path}\n"+"".join(unified_diff(source.splitlines(True),changed.splitlines(True),fromfile="a/"+path,tofile="b/"+path)))
    return "".join(diff)
if __name__=="__main__":
    p=argparse.ArgumentParser(description=__doc__);p.add_argument("root",type=Path);p.add_argument("manifest",type=Path);p.add_argument("output",type=Path);p.add_argument("--site",action="append",required=True)
    a=p.parse_args();patch=generate(a.root,json.loads(a.manifest.read_text()),a.site);a.output.open("x").write(patch)
