"""Blender background half of atlas_compare.py. Never save the source scene."""
import json
from pathlib import Path
import shutil
import sys

import bpy
from bpy_extras.object_utils import world_to_camera_view
from mathutils import Vector

sys.path.insert(0, str(Path(__file__).resolve().parent))
import atlas_preflight
from atlas_stage import checked_inputs, parse_inputs, run_stage

root, stage, out = map(Path, sys.argv[-4:-1])
cfg = json.loads((out/'config.json').read_text())
view = json.loads((out/'camera.json').read_text())
inputs = parse_inputs(sys.argv[-1])
if cfg['stage_sha256'] != inputs.get(str(stage)):
    raise ValueError('Atlas stage identity differs from the comparison command')
source = checked_inputs(stage, inputs)
(out/'source-stage.py').write_bytes(source)
bpy.ops.wm.read_factory_settings(use_empty=True)
run_stage(stage, source, root, cfg['asset'], cfg['lod'], inputs)
scene = bpy.context.scene
staged = [o for o in scene.objects if not o.hide_render]
record = atlas_preflight.run(staged, cfg, out)
cfg['components'] = {key: dict(cfg['components'][key], **selectors)
                     for key, selectors in record['component_selectors'].items()}
meshes = [o for o in staged if o.type == 'MESH' and not o.hide_render]
if not meshes:
    raise ValueError('Empty stage')
parts = {prefix: sum(name.startswith(prefix) and geometry['triangles']>0
                     for name,geometry in record['actual'].items())
         for prefix in record['required_parts']}
(out/'parts.json').write_text(json.dumps(parts,indent=2))
for prefix, count in parts.items():
    if count < record['required_parts'][prefix]:
        raise ValueError(f'Incomplete assembly: {prefix} has {count} visible mesh parts')
scene.render.engine = 'CYCLES'
scene.cycles.samples = 2
scene.cycles.max_bounces = 1
scene.cycles.use_denoising = True
scene.render.film_transparent = True
scene.render.image_settings.file_format = 'PNG'
scene.render.image_settings.color_mode = 'RGBA'
w,h = cfg['size']
scene.render.resolution_x, scene.render.resolution_y = w,h
scene.render.resolution_percentage = 100
scene.world = bpy.data.worlds.new('Studio')
scene.world.color = (.35,)*3
clay = bpy.data.materials.new('Neutral')
clay.diffuse_color = (.62,.62,.62,1)
bpy.context.view_layer.material_override = clay
target = Vector(view['target'])
eye = Vector(view['eye'])
delta = eye-target
distance = delta.length


def place(data, point):
    obj = bpy.data.objects.new(data.name, data)
    scene.collection.objects.link(obj)
    obj.location = point
    obj.rotation_euler = (target-point).to_track_quat('-Z','Y').to_euler()
    return obj


def render(name):
    scene.render.filepath = str(out/(name+'.png'))
    bpy.ops.render.render(write_still=True)


key = bpy.data.lights.new('Key','AREA')
key.energy = 18*distance**2
key.shape = 'DISK'
key.size = distance*.42
place(key, target+distance*Vector((.5,-.3,.8)))
cam = bpy.data.cameras.new('Atlas')
cam.lens = view['lens']
cam.sensor_fit = 'HORIZONTAL'
cam.sensor_width = 36
cam.shift_x, cam.shift_y = view.get('shift',[0,0])
cam.clip_start = .001*distance
cam.clip_end = distance*100
scene.camera = place(cam, eye)
bpy.context.view_layer.update()
projections = {}
for name, point in cfg['landmarks'].items():
    if point.get('world') is None:
        continue
    x,y,z = world_to_camera_view(scene,scene.camera,Vector(point['world']))
    if z <= 0:
        raise ValueError(name+' behind camera')
    projections[name] = [x*w,(1-y)*h]
(out/'projected.json').write_text(json.dumps(projections,indent=2))
(out/'pose.json').write_text(json.dumps({o.name:[list(r) for r in o.matrix_world] for o in meshes}))
if cfg.get('components'):
    import atlas_components
    atlas_components.measure(scene, meshes, cfg, out)
render('clay')
other = [o for o in meshes if not o.get('mask', True)]
if other or cfg.get("components"):
    bpy.context.view_layer.material_override = None
    render('finish')
    bpy.context.view_layer.material_override = clay
if other:
    for o in other:
        o.hide_render = True
    render('mask')
    for o in other:
        o.hide_render = False
else:
    shutil.copyfile(out/'clay.png',out/'mask.png')
if not cfg['quick']:
    low = [o.matrix_world @ Vector(v) for o in meshes for v in o.bound_box]
    center = sum((Vector(f(p[i] for p in low) for i in range(3)) for f in (min,max)),Vector())*.5
    span = max((p-center).length for p in low)
    scene.render.resolution_x = 768
    scene.render.resolution_y = 768
    cam.shift_x = cam.shift_y = 0
    target = center
    for name, v in [('reverse',(-delta.x,-delta.y,delta.z)),('front',(0,1,0)),
                    ('side',(1,0,0)),('plan',(0,0,1))]:
        direction = Vector(v).normalized()
        if name != 'reverse':
            cam.type = 'ORTHO'
            cam.ortho_scale = 2.12*span
        scene.camera.location = center + direction*max(distance,span*cam.lens/16)
        scene.camera.rotation_euler = (-direction).to_track_quat('-Z','Y').to_euler()
        render(name)
