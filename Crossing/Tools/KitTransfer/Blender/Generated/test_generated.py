"""Offline Blender regression on the actual generated masters and shared drain assembly."""
import json
from pathlib import Path
import sys
import tempfile

import bpy

HERE=Path(__file__).resolve().parent
sys.path.insert(0,str(HERE))
from contract import ACTIVE, BINDINGS, BOOKS, KEYS, need
from geometry import export, export_open


def check():
    need(bpy.app.background and not bpy.app.online_access and
         not bpy.context.preferences.filepaths.use_scripts_auto_execute,'Use the project background launcher')
    with tempfile.TemporaryDirectory() as td:
        folder=Path(td)
        need({p.stem for p in HERE.glob('*.blend')}==set(BOOKS),'Unexpected or missing master')
        # Each export opens a fresh scene. Report independent contract failures
        # together, before claiming any success or exercising the final Verge.
        failures=[]
        for book in (*[b for b in BOOKS if b!='Verge'],'Verge'):
            changed=[]
            try:
                export(HERE,folder,book,changed)
                need(not changed,'Unexpected changed outputs '+str(changed))
            except (ValueError, KeyError, IndexError, TypeError) as error:
                failures.append(f'{book} — {type(error).__name__}: {error}')
        need(not failures,'Generated master failures: '+' | '.join(failures))
        keys={name+'-'+part for name,parts in KEYS.items() for part in parts}
        need({p.stem for p in folder.glob('*.mesh')}==keys,'Unexpected or missing output')
        need(sum(len(KEYS[g]) for g in ACTIVE)==65 and len(keys)==119,'Review generated workload')
        print('GENERATED PASS',len(keys),'reopened Unity outputs')

    def inspect():
        changed=[]
        with tempfile.TemporaryDirectory() as td:
            export_open(Path(td),'Verge',changed)
        return sorted(changed)

    def reject(phrase):
        try:
            inspect()
        except ValueError as e:
            need(phrase in str(e),str(e))
        else:
            raise AssertionError('Expected refusal for '+phrase)

    grates=[ob for ob in bpy.context.scene.objects if ob.get('region')=='Grate']
    need(len(grates)==4 and len({ob.data for ob in grates})==1,'Grate instancing')
    ob=grates[0]
    shared=ob.data
    pos=ob.location.copy()
    ob.location.x+=1
    reject('pivot')
    ob.location=pos
    ob.data=shared.copy()
    extra=ob.data
    reject('split shared master')
    ob.data=shared
    bpy.data.meshes.remove(extra)
    layer=shared.uv_layers.new(name='Unexpected')
    reject('unsupported texture layer')
    shared.uv_layers.remove(layer)
    shared.attributes['edges W'].name='absent'
    reject('edges W')
    shared.attributes['absent'].name='edges W'
    binds=bpy.data.texts[BINDINGS]
    original=binds.as_string()
    doc=json.loads(original)
    doc[0]['shapes'][1]=doc[0]['shapes'][0]
    binds.from_string(json.dumps(doc))
    reject('output inventory')
    binds.from_string(original)
    # One mm lift of the recessed catch basket. The four instances occupy
    # two different editor export batches. No production source is saved.
    points=[shared.vertices[i] for i in range(24)]
    before=[v.co.copy() for v in points]
    for v in points:
        v.co.z+=.001
    need(inspect()==['Verge-00','Verge-03'],'Shared edit propagation')
    for v,p in zip(points,before):
        v.co=p
    need(not inspect(),'Exact restoration')
    print('GENERATED PASS pivot, split link, UV layer, missing shader field, duplicate output, shared edit and exact restore')


if __name__=='__main__':
    check()
