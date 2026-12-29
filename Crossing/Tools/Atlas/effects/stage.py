"""Pure effects transform for a pinned private proof. All writes belong to inspection/stage.py."""

if __name__ == '__main__':
    raise SystemExit('Use inspection/stage.py --effects with --prepare or --attach and --owner')


def extend(s, replace):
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
    study=replace(s[a:b],'IEnumerator Battle()', 'IEnumerator PatrolFX()')
    study=replace(study,'foreach(int seat in new[]{0,1})','foreach(int seat in new[]{1})')
    study=replace(study,'new[]{false,true}','new[]{false}')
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
    return s
