"""Blender adapter for the same evaluated preflight used by atlas_render.py."""
import json
import sys
from pathlib import Path
import bpy

encoded,config,stage,out,lod=sys.argv[sys.argv.index('--')+1:]
root=Path(__file__).resolve().parents[3]
cfg=json.loads(Path(config).read_text())
cfg['lod']=int(lod)
sys.path.insert(0,str(root/'Crossing/Tools/KitTransfer/Blender'))
import atlas_preflight
from atlas_stage import checked_inputs, parse_inputs, run_stage

stage=Path(stage)
inputs=parse_inputs(encoded)
source=checked_inputs(stage,inputs)
bpy.ops.wm.read_factory_settings(use_empty=True)
run_stage(stage,source,root,cfg['asset'],cfg['lod'],inputs)
atlas_preflight.run([o for o in bpy.context.scene.objects if not o.hide_render],cfg,Path(out))
