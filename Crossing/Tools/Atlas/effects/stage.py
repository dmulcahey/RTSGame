"""Extend the existing disposable SpectatorProof before compiling. Never edits the real project."""
from pathlib import Path
import sys
root=Path(sys.argv[1]).resolve()
if root.name!='Crossing' or not str(root).startswith('/private/tmp/'):
    raise ValueError("Only a disposable QA checkout is supported")
client=root/'Assets/Client'
def replace(s,k,t):
    if s.count(k)!=1: raise ValueError((k,s.count(k)))
    return s.replace(k,t)
def source(name): return (client/name).read_text()
wake=replace(source('RidgeWake.cs'),'private uint random;', 'private uint random;\n            internal void AtlasSeed(uint seed) => random=seed;')
vessel=replace(source('RidgeVessels.cs'),'private readonly Wake? wake;', 'internal readonly Wake? wake;')
s=source('SpectatorProof.cs')
anchor='                Debug.Log($"PASS transit {tag} hull #{gun} retained; open water, exact stop and moving wake");'
s=replace(s,anchor,anchor+'''
                if(seat==0&&range==16){
                    var center=Vector3.Lerp(hull.position,departure,.5f);
                    var study=RidgeFleetView.AtlasPlay(field,center,true,Render,Save);
                    try{while(study.MoveNext())yield return study.Current;}finally{(study as IDisposable)?.Dispose();}
                }''')
s=replace(s,'                int flyPeak=0;','                var departure=hull.position;\n                int flyPeak=0;')
# Keep the actual attack order, damage, event, private report and draw path.
a=s.index('            IEnumerator Battle(){')
b=s.index('                if(lethal){',a)
study=s[a:b].replace('IEnumerator Battle()', 'IEnumerator PatrolFX()').replace('foreach(int seat in new[]{0,1})','foreach(int seat in new[]{1})').replace('new[]{false,true}','new[]{false}')
study=replace(study,'d.ShotTestHeavy(seat,ox+side*3450,y,false,false)','d.StageSurvey(seat,Hull.Patrol,ox+side*2200,y)')
study=replace(study,'d.ShotTestHeavy(1-seat,ox-side*3450,y,false,lethal)','d.StageSurvey(1-seat,Hull.Patrol,ox-side*2200,y)')
study=replace(study,'string scene=(lethal?"loss":"hit")+seat;', '''string scene="patrol"+seat;
                desk.ClearReadout(true);
                var center=field.Ground(ox-side*2200,y)+Vector3.up*.56f;
                var study=RidgeFleetView.AtlasPlay(field,center,false,ResubmitBodies,Save);
                try{while(study.MoveNext())yield return study.Current;}finally{(study as IDisposable)?.Dispose();}
                Centre(ox,y,7,7);
                foreach(var t in Hold())yield return t;''')
study=replace(study,'                var v=desk.Report!;','''                var v=desk.Report!;
                Require(v.Events.Any(e=>e.Source==gun&&e.Target==plate&&!e.Lethal),"missing paid patrol receipt");''')
study+='''                desk.ExitProof();
            }
            }
'''
s=s[:a]+study+s[a:]
s=replace(s,'("Battle",Battle())','("PatrolFX",PatrolFX()),("Battle",Battle())')
# Use the existing proof filter to select PatrolFX only for inspector runs.
for name,txt in [('RidgeWake.cs',wake),('RidgeVessels.cs',vessel),('SpectatorProof.cs',s),('AtlasEffects.cs',Path(__file__).with_name('AtlasEffects.cs').read_text())]:
    (client/name).write_text(txt)
