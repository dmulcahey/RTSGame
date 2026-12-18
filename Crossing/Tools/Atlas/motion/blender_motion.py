"""Extract evaluated root-local vertices at requested Blender frames, then check motion."""
import json
import sys
from pathlib import Path

import bpy
from mathutils import Matrix

sys.path.insert(0,str(Path(__file__).resolve().parent))
from envelope import assess


def sample(level, scene):
    frames = []
    names = level.pop('objects')
    # Convert Blender XYZ into explicitly selected measurement axes.
    basis = Matrix(level.pop('basis',Matrix.Identity(4)))
    root = level.pop('root',None)
    support = level.pop('receiver',None)
    for requested in level['frames']:
        scene.frame_set(requested['frame'])
        graph = bpy.context.evaluated_depsgraph_get()
        def evaluated(name):
            obj = scene.objects[name].evaluated_get(graph)
            if obj.original.name not in graph.objects:
                raise ValueError(f'{name} is unavailable in the evaluated view layer')
            return obj
        reference = evaluated(root).matrix_world if root else Matrix.Identity(4)
        local = basis @ reference.inverted()
        meshes = {}
        for key,name in names.items():
            obj = evaluated(name)
            transform = local @ obj.matrix_world
            mesh = obj.to_mesh()
            try:
                meshes[key] = [list(transform @ v.co) for v in mesh.vertices]
            finally:
                obj.to_mesh_clear()
        receiver = evaluated(support).matrix_world if support else Matrix.Identity(4)
        relative = receiver.inverted() @ reference @ basis.inverted()
        frames.append(dict(frame=requested['frame'],evaluated=meshes,
                           planted=requested.get('planted',{}),to_support=[list(row) for row in relative]))
    level.update(rest=frames[0]['evaluated'],moving=list(names),frames=frames)


if __name__=='__main__':
    if not bpy.app.background:
        raise ValueError("Use a disposable background scene")
    config,dest = map(Path,sys.argv[sys.argv.index('--')+1:])
    spec = json.loads(config.read_text())
    for level in spec['levels'].values():
        sample(level,bpy.context.scene)
    result = assess(spec)
    with dest.open('x') as f:
        json.dump(result,f,indent=2,allow_nan=False)
    if result['status']!='pass':
        raise ValueError(result['status'])
