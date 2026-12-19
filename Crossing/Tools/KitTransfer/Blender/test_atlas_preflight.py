"""Run with background Blender. No file input, no scene save."""
import json
import math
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
    rider = cube('Display rider', 4)
    rider['ridge_static_human'] = True
    with_rider = dict(cfg, required_parts={'Support':1,'Journal':1,'Display rider':1,'HarborWest':1})
    filtered = check('omit-rider',parts=(a,b,rider),contract=with_rider)
    assert filtered['ignored_static_humans']==[rider.name] and rider.hide_render
    assert set(filtered['actual'])=={'Support','Journal'}
    check('rider-no-substitute','missing',parts=(a,rider),contract=with_rider)
    check('rider-only','empty',parts=(rider,),contract=with_rider)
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

    # Exercise real evaluated faces with the dimensions and offset of small
    # stock details. Reversing all faces preserves edge pairing and must
    # fail solely on the signed volume, even when the normals follow them.
    points=[(0,0,0),(.004,0,0),(0,.004,0),(0,0,.026)]
    faces=[(0,2,1),(0,1,3),(0,3,2),(1,2,3)]
    shell=dict(preflight=dict(stage='G4',rules=[dict(prefix='Sprig',count=1)]))
    for inverted in (False,True):
        mesh=bpy.data.meshes.new('Sprig')
        mesh.from_pydata(points,[],[tri[::-1] if inverted else tri for tri in faces])
        mesh.update()
        mesh.materials.append(material)
        obj=bpy.data.objects.new('Sprig',mesh)
        bpy.context.scene.collection.objects.link(obj)
        for scale in (.25,1,4):
            obj.scale=(scale,)*3
            for pose,location in [('origin',(0,0,0)),('offset',(6.82,-2.51,1.2))]:
                obj.location=location
                label=f'shell-{pose}-{scale}-{"in" if inverted else "out"}'
                result=check(label,'orientation' if inverted else None,(obj,),shell)
                actual=result['actual'][obj.name]
                assert actual['closed'] and actual['islands']==1
                if inverted:
                    fault,=result['findings']
                    sample,=fault['samples']
                    assert fault['count']==1 and sample.startswith('shell volume ')
                    lo,hi=actual['bounds']
                    expected=-math.prod(b-a for a,b in zip(lo,hi))/6
                    assert math.isclose(float(sample.split()[-1]),expected,rel_tol=1e-6)
    print('PREFLIGHT CONTROLS PASS')


if __name__=='__main__':
    exercise(Path(sys.argv[sys.argv.index('--')+1]))
