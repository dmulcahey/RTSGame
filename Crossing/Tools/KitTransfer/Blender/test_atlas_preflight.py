"""Run with background Blender. No file input, no scene save."""
import json
from pathlib import Path
import sys


def exercise(out):
    import bpy
    sys.path.insert(0,str(Path(__file__).resolve().parent))
    from atlas_preflight import run
    assert bpy.app.background and not bpy.data.filepath
    bpy.ops.wm.read_factory_settings(use_empty=True)
    out.mkdir()
    def cube(name,x):
        bpy.ops.mesh.primitive_cube_add(size=2,location=(x,0,0))
        obj=bpy.context.object
        obj.name=name
        obj['link']=[0,0,0]
        obj.data.materials.append(material)
        return obj
    material=bpy.data.materials.new('Steel')
    a,b=cube('Support',0),cube('Journal',2)
    cfg=dict(preflight=dict(stage='G2',inventory=True,
        rules=[dict(prefix='Support',count=1,materials=['Steel'],link=[0,0,0],
                    bounds=[[-1,-1,-1],[1,1,1]]),dict(prefix='Journal',count=1)],
        sockets=[dict(name='seat',a='Support',b='Journal',point=[1,0,0],tolerance=.001)]))

    def check(label,fault=None,parts=(a,b),contract=cfg):
        path=out/label
        path.mkdir()
        try:
            result=run(list(parts),contract,path)
        except ValueError:
            result=json.loads((path/'preflight.json').read_text())
            assert fault and fault in {f['check'] for f in result['findings']},result
        else:
            assert not fault and result['status']=='Pass',result
        print('PREFLIGHT CONTROL', label,result['status'],flush=True)
        return result
    check('original')
    b.location.x=2.1
    check('broken-socket','socket')
    b.location.x=0
    check('duplicate','duplicate')
    b.scale=(.5,.5,.5)
    check('nested','internal')
    b.location.x=2
    b.scale=(1,1,1)
    check('missing','missing',parts=(a,))
    a['link']=[0,1,-1]
    check('bad-link','link')
    a['link']=[0,0,0]
    a.data.materials[0]=bpy.data.materials.new('Wrong')
    check('wrong-material','assignment')
    a.data.materials[0]=material
    a.scale.x=-1
    check('reflection','transform')
    a.scale.x=1
    mod=a.modifiers.new('Scale test','DISPLACE')
    mod.strength=.2
    check('evaluated-size','bounds')
    a.modifiers.remove(mod)
    check('restored')
    bpy.ops.mesh.primitive_plane_add()
    plane=bpy.context.object
    plane.data.materials.append(material)
    plan=dict(preflight=dict(stage='G1',rules=[dict(prefix=plane.name,count=1)]))
    check('blockout',parts=(plane,),contract=plan)
    plan['preflight']['stage']='G4'
    opened=check('open','boundary',(plane,),plan)
    plan['preflight']['exceptions']=[dict(object=plane.name,check='boundary',count=4,
                                         geometry_sha256=opened['actual'][plane.name]['geometry_sha256'],
                                         reason='Single-sided construction sheet')]
    check('explained',parts=(plane,),contract=plan)
    plane.location.x=.1
    check('stale-geometry','contract',(plane,),plan)
    plane.location.x=0
    plan['preflight']['exceptions'][0]['count']=3
    check('stale-count','contract',(plane,),plan)
    print('PREFLIGHT CONTROLS PASS')


if __name__=='__main__':
    exercise(Path(sys.argv[sys.argv.index('--')+1]))
