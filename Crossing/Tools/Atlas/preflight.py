"""Blender adapter for the same evaluated preflight used by atlas_render.py."""
import json
import runpy
import sys
from pathlib import Path
import bpy

config,stage,out,lod=sys.argv[sys.argv.index('--')+1:]
root=Path(__file__).resolve().parents[3]
cfg=json.loads(Path(config).read_text())
cfg['lod']=int(lod)
bpy.ops.wm.read_factory_settings(use_empty=True)
sys.path.insert(0,str(Path(stage).resolve().parent))
runpy.run_path(stage)['stage'](root,cfg['asset'],cfg['lod'])
sys.path.insert(0,str(root/'Crossing/Tools/KitTransfer/Blender'))
import atlas_preflight
atlas_preflight.run([o for o in bpy.context.scene.objects if o.type=='MESH' and not o.hide_render],cfg,Path(out))
