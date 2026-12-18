"""Verify a complete Inspector run. No image or performance verdict."""
import csv,json,math,sys
from pathlib import Path

def require(ok,detail):
    if not ok: raise ValueError(detail)

def data_equal(a,b,key):
    require(a==b,('state drift',key,a,b))

def check(root,preset):
    log=(root/'metal.log').read_text()
    native=list(csv.DictReader((root/'native.csv').open()))
    shots={r['view']:r for r in native}
    rows,particles,passes,presets={},{},{},{}
    for line in log.splitlines():
        if line.startswith("ATLASPRESET "):
            _,name,settings=line.split(' ',2)
            require(name not in presets,('duplicate preset',name))
            presets[name]=json.loads(settings)
    for line in log.splitlines():
        if not line.startswith(('ATLASFX ','ATLASPART ','ATLASREPLAY ')):continue
        tag,key,*tokens=line.split()
        values=dict(t.split('=',1) for t in tokens if '=' in t)
        if tag=='ATLASPART':
            field=particles.setdefault(key,{})
            layer=int(values['layer'])
            require(layer not in field,('duplicate layer',key,layer))
            field[layer]=values
        elif tag=='ATLASFX':
            require(key not in rows,('duplicate sample',key))
            rows[key]=values
        else:
            index=(key,int(values['replay']))
            require(index not in passes,('duplicate trial',index))
            passes[index]=values
    def capture(name):
        require(name in shots and (root/(name+'.jpg')).stat().st_size>0,('missing image or counters',name))
        sample=shots[name]
        return tuple(int(sample[key]) for key in ('drawCalls','setPass','triangles'))

    samples=json.loads(preset.read_text())['samples']
    expected=set()
    for k,c in enumerate(samples):
        water=c['surface']=='water'
        label=f"fx-{c['surface']}-{k}"
        actual=presets[label]
        require(c.keys()==actual.keys(),('preset fields',label))
        for field,value in c.items():
            if isinstance(value,(int,float)):
                require(math.isclose(value,actual[field],rel_tol=1e-6),('preset value',label,field))
            else:
                data_equal(value,actual[field],field)
        layers=2*c['count'] if water else 1
        projected={}
        for replay in range(2):
            peak=0
            totals=[]
            for t in range(c['end']+1):
                key=f'{label}-{replay}-{t}'
                expected.add(key)
                record=rows[key]
                parts=particles[key]
                require(int(record['t'])==t and set(parts)==set(range(layers)),('missing step/layer',key))
                require(int(record['quality'])==(c['transition'] if 18<=t<90 else c['quality']),('detail mismatch',key))
                total=0
                for layer,p in parts.items():
                    count,cap=int(p['count']),int(p['cap'])
                    remaining=float(p['remaining'])
                    require(0<=count<cap and math.isfinite(remaining) and (remaining>0 if count else remaining==0),('age or occupancy',key,p))
                    total+=count
                    if replay==0:
                        projected[layer]=max(projected.get(layer,0),count)
                totals.append(total)
                peak=max(peak,total)
                require(total==int(record['total']) and peak==int(record['peak']),('inconsistent counters',key))
                if replay:
                    prior=f'{label}-0-{t}'
                    data_equal((record,parts),(rows[prior],particles[prior]),key)
                if t in c['capture']:capture(key)
            require(peak>0 and all(totals[t]==0 for t in [0,84,92]),('inactive, recovery or hide',label))
            require(all(max(totals[a:b])>0 for a,b in [(1,13),(13,30),(90,92),(93,c['end']+1)]),('activation, sustain or reuse',label))
            require(int(passes[label,replay]['samples'])==len(totals) and int(passes[label,replay]['peak'])==peak,('completion',label))
        require(all(n>0 for n in projected.values()),('empty layer',label))
        print(label,'peak',peak,'layer peaks',projected,'native draw/setPass/triangles',[(t,capture(f'{label}-0-{t}')) for t in c['capture'] if t in (0,1,12,19,84)])
    require(set(rows)==set(particles)==expected,'unexpected trials')
    if any(c['surface']=='water' for c in samples):
        require('PASS transit transit0-16' in log and 'CHECK-PASS Transit0a' in log,'missing live cutter')
    if any(c['surface']!='water' for c in samples):
        for token in ('CHECK-PASS PatrolFX','VOLLEY patrol1 ','DRY patrol1 live','DRY patrol1 simulated-redaction','DRY patrol1 recovered'):
            require(token in log,token)
        for suffix in ['before','0','-noChips','-restored','-quiet','-recovered']:
            capture('patrol1'+suffix)
    print('PASS',len(expected),'samples, two deterministic passes, native snapshots and live controls. Inspect the images separately.')

if __name__=='__main__':
    check(Path(sys.argv[1]),Path(sys.argv[2]))
