"""Blender background export for RidgeHeavyTransfer. Origin at floor, +Y forward."""
import bpy,sys,struct,math
from pathlib import Path
from mathutils import Vector
sys.path.insert(0,str(Path(__file__).resolve().parents[2]/'Atlas'))
import mesh_policy
sys.path.insert(0,str(Path(__file__).resolve().parent))
from vertex_channels import CornerUVs, check_collections, collection_keys, heavy_joint, read_lod

CATALOGUE=read_lod()


def pack(c,graph):
 motion=heavy_joint(CATALOGUE,c.name)
 vertices={}
 indices=[]
 for ob in sorted(mesh_policy.parts(c.all_objects),key=lambda o:o.name):
  obj=ob.evaluated_get(graph)
  mesh=obj.to_mesh(preserve_all_data_layers=True,depsgraph=graph)
  try:
   uv=CornerUVs(mesh,walker=True)
   link=tuple(ob.get('link',()))
   if len(link)!=3:
    raise ValueError(f'{ob.name} missing or truncated rigid link')
   mesh_policy.check_materials(ob.name,mesh.materials)
   matrix=obj.matrix_world
   normal=matrix.to_3x3().inverted().transposed()
   if not matrix.to_3x3().determinant()>0:
    raise ValueError(f'{ob.name} invalid orientation')
   mesh.calc_loop_triangles()
   for tri in mesh.loop_triangles:
    m=mesh.materials[tri.material_index]
    a,b,d=(mesh.vertices[i].co for i in tri.vertices)
    authored=sum((mesh.corner_normals[k].vector for k in tri.loops),Vector())
    if (b-a).cross(d-a).dot(authored)<=0:
     raise ValueError(f'{c.name} {ob.name} invalid triangle {tri.index}')
    for k in tri.loops:
     p=matrix@mesh.vertices[mesh.loops[k].vertex_index].co
     n=(normal@mesh.corner_normals[k].vector).normalized()
     edge=float(.02 < abs(mesh.corner_normals[k].vector.z)<.98)
     # Broad formed shoulders are painted surfaces. Restrict the
     # exposed wear mask to small chamfers rather than every slope.
     if ob.name.startswith('Lower tub'): edge*=.14
     joint=(*link,motion)
     surface=(m.roughness,m.metallic,0,m['light'])
     detail=(edge,m['finish'],*uv.treatment(m,k))
     corner=(p.x,p.z,p.y,n.x,n.z,n.y,*m.diffuse_color,*joint,*surface,*detail)
     if not all(map(math.isfinite,corner)):
      raise ValueError(f'{ob.name} nonfinite corner {k}')
     indices.append(vertices.setdefault((corner,uv.key(k)),len(vertices)))
  finally:
   obj.to_mesh_clear()
 print(c.name,len(vertices),len(indices)//3,flush=True)
 if not 0<len(vertices)<65536:
  raise ValueError(f'{c.name} invalid split count {len(vertices)}')
 vertices=[corner for corner,_ in vertices]
 if {v[10:13] for v in vertices}!={(0,0,0)}|{(kind,f,s) for kind in range(2,6) for f in (-1,1) for s in (-1,1)}:
  raise ValueError(f'{c.name} invalid rigid link inventory')
 return vertices,indices


def export():
 dest=Path(sys.argv[-1])
 expected=collection_keys(CATALOGUE,('HeavyCU','HeavyFS'))
 check_collections(bpy.data.collections,expected)
 dest.mkdir()
 scene=bpy.context.scene
 scene.render.engine='CYCLES'
 scene.cycles.samples=3
 scene.cycles.use_denoising=True
 scene.render.resolution_x=720
 scene.render.resolution_y=570
 scene.render.resolution_percentage=100
 scene.world=bpy.data.worlds.new('Neutral')
 scene.world.color=(.32,.32,.32)
 def place(name,data,loc):
  o=bpy.data.objects.new(name,data)
  scene.collection.objects.link(o)
  o.location=loc
  o.rotation_euler=(Vector((0,0,.446))-o.location).to_track_quat('-Z','Y').to_euler()
  return o
 scene.camera=place('View',bpy.data.cameras.new('Camera'),(2.36,2.1,1.91))
 scene.camera.data.lens=48
 lamp=place('Raking',bpy.data.lights.new('Key','AREA'),(3,2,2))
 lamp.data.energy=145
 lamp.data.shape='DISK'
 lamp.data.size=1.5
 clay=bpy.data.materials.new('Neutral clay')
 clay.diffuse_color=(.55,.55,.55,1)
 for c in bpy.data.collections:
  c.hide_render=c.hide_viewport=True
 for c in bpy.data.collections:
  if c.name not in expected:continue
  c.hide_render=c.hide_viewport=False
  vertices,indices=pack(c,bpy.context.evaluated_depsgraph_get())
  with (dest/(c.name+'.bin')).open('wb') as out:
   out.write(struct.pack('<ii',len(vertices),len(indices)))
   for v in vertices: out.write(struct.pack('<22f',*v))
   out.write(struct.pack('<%dH'%len(indices),*indices))
  for reverse in ([False,True] if c.name.endswith('_LOD0') else [False]):
   scene.view_layers[0].material_override=clay if not reverse else None
   scene.camera.location=(2.62,2.33*(-1 if reverse else 1),2.07)
   scene.camera.rotation_euler=(Vector((0,0,.446))-scene.camera.location).to_track_quat('-Z','Y').to_euler()
   scene.render.filepath=str(dest/(c.name+('_back' if reverse else '')+'.png'))
   bpy.ops.render.render(write_still=True)
  c.hide_render=c.hide_viewport=True

 # Emit the swept culling envelope for this exact batch before native transfer.
 import os
 sys.path.insert(0,str(Path(__file__).resolve().parents[2]/'Atlas/motion'))
 from heavy_bounds import bake
 capture=os.environ.get('ATLAS_MOTION_CAPTURE')
 bake(dest,dest,Path(capture) if capture else None,catalogue=CATALOGUE)

if __name__=='__main__':
 export()
