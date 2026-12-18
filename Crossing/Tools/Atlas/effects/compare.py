"""Compare a single controlled change between two validated cases in one player run."""
import csv,json,sys
from pathlib import Path
from verify import check,require

def compare(root,preset,a,b):
    check(root,preset)
    baseline,test=(json.loads(preset.read_text())['samples'][i] for i in (a,b))
    changed=[k for k in baseline if baseline[k]!=test[k] and k!='capture']
    require(len(changed)==1,('need one changed control',changed))
    field=changed[0]
    print('vary',field,baseline[field],test[field])
    data={}
    native={r['view']:r for r in csv.DictReader((root/'native.csv').open())}
    for row in (root/'metal.log').read_text().splitlines():
        if row.startswith('ATLASFX '):
            _,name,*tokens=row.split()
            data[name]=dict(t.split('=',1) for t in tokens if '=' in t)
    def sample(case,index,t):
        key=f"fx-{case['surface']}-{index}-0-{t}"
        live=data[key]
        counts=native.get(key)
        return live,tuple(int(counts[k]) for k in ['drawCalls','setPass','triangles']) if counts else ()
    divergence=[]
    for t in range(baseline['end']+1):
        x,u=sample(baseline,a,t)
        y,v=sample(test,b,t)
        if x['hash']!=y['hash']:divergence.append(t)
        if u and v:
            print(t,x['total'],y['total'],'draw/setPass/triangles delta',*(right-left for left,right in zip(u,v)))
    if field=='transition':
        require(divergence and min(divergence)>=18,('wrong transition window',divergence))
    if field=='count' and test['surface']!='water':
        require(divergence and min(divergence)==1,'load case did not change onset')
    print('different particle states',len(divergence),'first',min(divergence,default=None),'last',max(divergence,default=None))

if __name__=='__main__':
    compare(Path(sys.argv[1]),Path(sys.argv[2]),int(sys.argv[3]),int(sys.argv[4]))
