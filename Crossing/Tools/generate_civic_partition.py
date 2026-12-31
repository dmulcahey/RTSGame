"""Exact Civic source partition preview from original frozen identities."""
import json,pathlib,re,sys
from difflib import unified_diff
root=pathlib.Path(sys.argv[1]);out=pathlib.Path(sys.argv[2])
OWNER="DuelChecks.CustodianServices";ROOT="case:public/RIDGE_ROLES/"+OWNER
def once(s,a,b):
 if s.count(a)!=1:raise ValueError("nonunique original anchor "+a[:100])
 return s.replace(a,b,1)
changes={}
def change(path,fn):
 old=(root/path).read_text();changes[path]=(old,fn(old))
inventory=json.loads((root/"Crossing/Tools/checkout_inventory.json").read_text())
eligible=next(e for k,e,s in inventory["reviewedGameplayDue"]["unbound"] if k==ROOT)
if len(eligible)!=24 or OWNER in inventory["managedProbeChildren"]:raise ValueError("Civic inventory changed")
# Compiler-resolved caller list provides invocation order and exact
# source expressions. Only one named semantic alias is needed for the
# original historic household/independent bool partition.
compiler=json.loads(pathlib.Path(sys.argv[3]).read_text())
members=[]
calls=[]
for m in compiler["methods"]:
    for c in m["callers"]:
        if c["owner"]=="CustodianServices" and m["name"].startswith("Civic"):
            calls.append((m,c))
for m,c in sorted(calls,key=lambda pair:pair[1]["line"]):
    name=m["name"];params=m["parameters"];args=c["arguments"]
    if c["loops"]!=[{"variable":"seat","domain":"new[] { 0, 1 }"}] or len(params)!=len(args) or args[1]["expression"]!="seat":
        raise ValueError("Unsupported civic caller domain")
    variant=""
    if len(args)==5:
        raw=args[4]["expression"]
        if params[4]["name"]=="independent":
            variant={"false":"household","true":"independent"}[raw]
        elif params[4]["type"]=="int":
            if not re.fullmatch(r"[12]",raw):raise ValueError("Unknown branch")
            variant=raw
        elif params[4]["type"]=="global::Crossing.Hull":
            variant=raw.removeprefix("Hull.")
        else:raise ValueError("Unsupported literal dimension")
    member=name+(variant[:1].upper()+variant[1:] if variant else "")
    predicate=f"{name}/opening"+("/"+variant if variant else "")
    members.append((member,predicate,c["anchor"]))
if len(members)!=12 or len({m[0] for m in members})!=12:raise ValueError("Changed original civic calls")
mapping={p.replace("opening",f"seat-{seat}"):f"{OWNER}.{member}.{seat}"
 for seat in (0,1) for member,p,_ in members}
assert set(mapping)==set(eligible)
def source(s):
 header="        public static void CustodianServices()\n        {"
 enum="        private enum CivicMember { "+", ".join(m[0] for m in members)+" }\n\n"
 family='''        internal static System.Collections.Generic.IEnumerable<Checks.Family> CivicFamilies()
        {
            foreach(int seat in new[] { 0, 1 })
            foreach(CivicMember member in Enum.GetValues(typeof(CivicMember)))
                yield return Checks.Family.Probe(() => CustodianServices(seat, member),
                    $"DuelChecks.CustodianServices.{member}.{seat}");
        }

        public static void CustodianServices() => CustodianServices(null, null);

        private static void CustodianServices(int? onlySeat, CivicMember? onlyMember)
        {
            bool Run(CivicMember member, Action test)
            {
                if(onlyMember.HasValue && onlyMember.Value != member) return false;
                test();
                return onlyMember.HasValue;
            }'''
 s=once(s,header,enum+family)
 start="            foreach (int seat in new[] { 0, 1 })\n            {\n                var board"
 s=once(s,start,"            foreach (int seat in new[] { 0, 1 })\n            {\n                if(onlySeat.HasValue && onlySeat.Value != seat) continue;\n                var board")
 # Preserve original invocation exactly, but lazy argument evaluation on selected arm.
 for member,_,call in members:s=once(s,"                "+call+";","                if (Run(CivicMember."+member+", () => "+call+")) return;")
 return s
change("Crossing/Tests/CustodianServices.cs",source)
def checks(s):
 a="            else if (probe==DuelChecks.LiveOpening)";s=once(s,a,"            else if (probe==DuelChecks.CustodianServices)\n            {\n                foreach (var item in CivicCases) yield return item;\n            }\n"+a)
 a="    private static readonly Family[] LiveOpeningCases =";return once(s,a,"    private static readonly Family[] CivicCases =\n        FromProbe(DuelChecks.CustodianServices, DuelChecks.CivicFamilies()).ToArray();\n"+a)
change("Crossing/Tests/Checks.cs",checks)
def families(s):
 s=once(s,"var regular=probes.Where(p=>","var regular=probes.Where(p=>p!=DuelChecks.CustodianServices && ")
 return once(s,".Concat(probes.Contains((Action)DuelChecks.StandingChecks) ? StandingCases : Array.Empty<Family>()).ToArray();",".Concat(probes.Contains((Action)DuelChecks.StandingChecks) ? StandingCases : Array.Empty<Family>())\n                .Concat(probes.Contains((Action)DuelChecks.CustodianServices) ? CivicCases : Array.Empty<Family>()).ToArray();")
change("Crossing/Tests/CheckFamilies.cs",families)
def scenario(s):
 a="GROUPED_PROBES =";s=once(s,a,"CIVIC_OWNER = "+json.dumps(OWNER)+"\nCIVIC_CASES = {\n"+"".join(f"    {json.dumps(k)}: {json.dumps(v)},\n" for k,v in mapping.items())+"}\n"+a)
 s=once(s,'"DuelChecks.IndustrialHarvest", "DuelChecks.Endings"),','"DuelChecks.IndustrialHarvest", "DuelChecks.Endings", CIVIC_OWNER),')
 s=once(s,'"DuelChecks.Endings")','"DuelChecks.Endings", CIVIC_OWNER)')
 old='        if owner == "DuelChecks.RidgeFocus":'
 s=once(s,old,'        if owner == CIVIC_OWNER and (not isinstance(children, list) or\n                                     len(children) != len(CIVIC_CASES) or not all(isinstance(name, str) for name in children) or\n                                     set(children) != set(CIVIC_CASES.values())):\n            raise ValueError("Recorded scenario cases have an invalid civic expansion")\n'+old)
 return once(s,"or owners_required and any(job.get(\"owner\") != expected[key] for job, key in zip(jobs, observed, strict=True))", "or any((owners_required or expected[key] == CIVIC_OWNER) and job.get(\"owner\") != expected[key] for job, key in zip(jobs, observed, strict=True))")
change("Crossing/Tools/scenario.py",scenario)
def checkout(s):
 a='    if owner == "DuelChecks.TacticalIntegration" and predicate.startswith("TacticalTargets/"):'
 s=once(s,a,"    if owner == scenario.CIVIC_OWNER:\n        suffix = scenario.CIVIC_CASES.get(predicate)\n        workspace.require(suffix is not None and suffix in children,\n                          f\"Unregistered reviewed gameplay selector for {owner}/{predicate}\")\n        return suffix\n"+a)
 a='    retake_cases = set()'
 return once(s,a,'    civic_root = "case:public/RIDGE_ROLES/" + scenario.CIVIC_OWNER\n    civic = {(root, name): kind for root, name, kind in additional if root == civic_root}\n    workspace.require(civic == {(civic_root, predicate): eligible for predicate in scenario.CIVIC_CASES},\n                      "Missing or reclassified original civic predicate")\n'+a)
change("Crossing/Tools/checkout_checks.py",checkout)
def inv(s):
 a='  "managedProbeChildren": {'
 s=once(s,a,a+'\n    '+json.dumps(OWNER)+': [\n'+',\n'.join("      "+json.dumps(v) for v in mapping.values())+'\n    ],')
 a='    "childSelectors": ['
 return once(s,a,a+"\n"+''.join("      "+json.dumps([ROOT,k,"RIDGE_ROLES."+v])+",\n" for k,v in mapping.items()).rstrip("\n"))
change("Crossing/Tools/checkout_inventory.json",inv)
patch="".join(f"diff --git a/{p} b/{p}\n"+"".join(unified_diff(a.splitlines(True),b.splitlines(True),fromfile="a/"+p,tofile="b/"+p)) for p,(a,b) in changes.items())
out.open("x").write(patch)
# The same map updates the previously compiler-derived 18 prospective leaf IDs.
print(json.dumps(mapping,indent=2))
