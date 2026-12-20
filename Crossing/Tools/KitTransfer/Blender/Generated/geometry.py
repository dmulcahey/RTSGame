"""Build or read the editable Blender data. Run through blend.py in factory background mode."""
import json
from pathlib import Path
import sys

import bpy
import numpy as np
from mathutils import Matrix,Quaternion

HERE=Path(__file__).resolve().parent
sys.path[:0]=[str(HERE),str(HERE.parent)]
from contract import (BOOKS,BINDINGS,KEYS,decode,digest,encoded,geometry,need,position,read_group,
                      rejoin,slots)


def basis(v):
    # Unity metres (+Z forward), matching the game's other Blender masters.
    return -v[0],-v[2],v[1]


def swizzle(v):
    return np.ascontiguousarray(np.column_stack(basis(v.T)),dtype='<f4')


def native(v):
    x,y,z=v.T
    return np.column_stack((-x,z,-y))


def attributes(m):
    # Packed floats are not texture layers. Keep scalar W independent of
    # Blender's color management and preserve arbitrary signed values.
    yield 'rest normal','FLOAT_VECTOR','Normal',slice(None)
    stride=m['strides'][0]
    if stride==48:
        yield 'tangent','FLOAT_VECTOR','Tangent',slice(0,3)
        yield 'handedness','FLOAT','Tangent',3
    if stride in (44,88):
        yield 'paint','FLOAT_COLOR','Color',slice(None)
        for i,name in enumerate(('edges',) if stride==44 else ('joint','response','detail')):
            yield name,'FLOAT_VECTOR','TexCoord'+str(i),slice(0,3)
            yield name+' W','FLOAT','TexCoord'+str(i),3


def field(kind):
    return {'FLOAT_COLOR':('color',4),'FLOAT_VECTOR':('vector',3),'FLOAT':('value',1)}[kind]


def material(spec, colored):
    label=spec['name']
    key=encoded(spec)
    paint=bpy.data.materials.get(label)
    if paint is not None:
        need(paint.get('unity')==key,'Different bindings for '+label)
        return paint
    paint=bpy.data.materials.new(label)
    paint['unity']=key
    paint.diffuse_color=spec['color']
    nodes=paint.node_tree.nodes
    surface=nodes.get('Principled BSDF')
    surface.inputs['Base Color'].default_value=spec['color']
    surface.inputs['Metallic'].default_value=spec['metal']
    surface.inputs['Roughness'].default_value=1-spec['gloss']
    if colored:
        attr=nodes.new('ShaderNodeAttribute')
        attr.attribute_name='paint'
        attr.location=(-500,200)
        paint.node_tree.links.new(attr.outputs['Color'],surface.inputs['Base Color'])
    return paint


def take(array, name, width=1, kind='<f4'):
    result=np.empty((len(array),width),dtype=kind)
    array.foreach_get(name,result.ravel())
    return result


def create_mesh(m,part,points,faces):
    mesh=bpy.data.meshes.new(m['key']+' | '+part['label'])
    mesh['link']=part['link']
    mesh.vertices.add(len(points))
    mesh.vertices.foreach_set('co',swizzle(points['Position']).ravel())
    mesh.loops.add(faces.size)
    mesh.polygons.add(len(faces))
    loops=faces[:,[0,2,1]].flatten()
    mesh.loops.foreach_set('vertex_index',loops)
    mesh.polygons.foreach_set('loop_start',np.arange(0,faces.size,3,dtype=np.int32))
    mesh.update(calc_edges=True)
    for name,kind,key,col in attributes(m):
        attr=mesh.attributes.new(name,kind,'POINT')
        need(attr.name==name,'Reserved field '+name)
        a=points[key][:,col]
        if key in ('Normal','Tangent') and kind=='FLOAT_VECTOR':
            a=swizzle(a)
        if key=='Color' and a.dtype==np.uint8:
            a=a.astype(np.float32)/255
        attr.data.foreach_set(field(kind)[0],np.ascontiguousarray(a).ravel())
    if 'Tangent' in points.dtype.names:
        layer=mesh.uv_layers.new(name='Deck UV')
        layer.uv.foreach_set('vector',points['TexCoord0'][loops].ravel())
    for row in m['materials']:
        mesh.materials.append(material(row,'Color' in points.dtype.names))
    if len(m['counts'])>1:
        mesh.polygons.foreach_set('material_index',slots(m))
    # Preview normals can be quantized by Blender. Always export the exact
    # rest normal POINT field, including the original masked / unused points.
    mesh.polygons.foreach_set('use_smooth',np.ones(len(faces),dtype=np.bool_))
    mesh.normals_split_custom_set_from_vertices(swizzle(points['Normal']))
    mesh.update()
    return mesh


def subcollection(parent,label,hidden=False):
    part=bpy.data.collections.new(label)
    parent.children.link(part)
    part.hide_viewport=hidden
    part.hide_render=hidden
    return part


def branch(group,node,i,collections,base):
    """Hide mutually exclusive variants without offsetting their real pivots."""
    key=node['binding']
    parent=node['parent']
    if not i:
        return base
    label=None
    hidden=False
    if group in ('Lab','Walkers','Fixtures') and parent==0:
        label=node['label']
        hidden=i!=1
    elif group=='Bridge' and key:
        label=key.split('-')[1]
        hidden=label!='Ridge'
    elif group=='Sections' and key:
        label=key.split('-')[1]
        if label.isdecimal():
            label='Debris'
        hidden=label not in ('North','Flush')
    elif group=='Relay' and parent==0:
        hidden=key=='Relay-Rescue'
        label='Rescue' if hidden else 'Ridge'
    elif group=='Homes' and parent==0:
        label='Ferry market' if i==1 else 'Transfer yard'
        hidden=i!=1
    elif group in ('East','Quays','West','Access') and parent==1:
        label=node['label']
    if label is None:
        return collections[parent]
    if label not in collections:
        collections[label]=subcollection(base,label,hidden)
    return collections[label]


def local_pose(node):
    x,y,z,w=node['q']
    sx,sy,sz=node['s']
    return basis(node['p']),(w,x,z,-y),(sx,sz,sy)


def build_group(folder,doc,cache):
    group=doc['id']
    base=subcollection(bpy.context.scene.collection,group,group=='Quays')
    shapes={}
    pool={}
    for m in doc['shapes']:
        data=(folder/(m['key']+'.mesh')).read_bytes()
        need(digest(data)==m['source'],'Changed shape '+m['key'])
        m['blocks']=[]
        for part,points,faces in geometry(m,data,pool):
            key=part['link']
            if key not in cache:
                cache[key]=create_mesh(m,part,points,faces)
            m['blocks'].append(part)
        shapes[m['key']]=m
    nodes=[]
    collections={}
    for i,node in enumerate(doc['nodes']):
        coll=branch(group,node,i,collections,base)
        collections[i]=coll
        holder=bpy.data.objects.new(node['label'],None)
        coll.objects.link(holder)
        holder.empty_display_size=.07
        holder.hide_render=True
        holder['anchor']=f'{group}:{i}'
        holder['unity_layer']=node['layer']
        if node['mesh']:
            holder['native_link']=node['mesh']
        if node['stands']:
            holder['plant_instances']=len(node['stands'])
        if i:
            holder.parent=nodes[node['parent']]
        holder.rotation_mode='QUATERNION'
        holder.location,holder.rotation_quaternion,holder.scale=local_pose(node)
        nodes.append(holder)
        if not node['binding']:
            continue
        m=shapes[node['binding']]
        for j,part in enumerate(m['blocks']):
            child=bpy.data.objects.new(m['key']+' | '+part['label'],cache[part['link']])
            child['piece']=f'{group}:{i}/{j}'
            child['batch']=m['key']
            child['source']=m['source']
            child['region']=part['label']
            child.parent=holder
            child.location,child.scale=position(part)
            coll.objects.link(child)


def build(folder,output,book):
    bpy.ops.wm.read_factory_settings(use_empty=True)
    scene=bpy.context.scene
    scene.name='Crossing | '+book
    scene.unit_settings.system='METRIC'
    scene.unit_settings.scale_length=1
    scene['book']=book
    cache={}
    groups=[read_group(folder,g) for g in BOOKS[book]]
    for doc in groups:
        build_group(folder,doc,cache)
    bpy.data.texts.new(BINDINGS).write(encoded(groups))
    bpy.context.view_layer.update()
    for screen in bpy.data.screens:
        for area in screen.areas:
            for space in area.spaces:
                if space.type=='VIEW_3D':
                    space.shading.color_type='VERTEX' if book!='Lab' else 'MATERIAL'
                    space.overlay.show_extras=False
                    space.clip_start=.005
                    space.clip_end=3000
                    space.region_3d.view_distance={'Lab':4,'Walkers':3,'Sections':32,'Bridge':48,
                        'Verge':45,'Relay':12,'Access':45,'Wards':50,'East':85,'West':85}.get(book,6)
                    space.region_3d.view_location={'Relay':(-32,7,2),'Sections':(0,-12,0),
                        'Verge':(0,-13,0),'Access':(0,-13,0),'West':(32,-83,8),'East':(-20,74,8)}.get(book,(0,0,0))
    import portable
    portable.prepare(bpy)
    path=output/(book+'.blend')
    need(not path.exists(),'Refusing to replace '+str(path))
    need(bpy.ops.wm.save_as_mainfile(filepath=str(path),compress=True)=={'FINISHED'},'Blender save')


def write_block(mesh,m,part,points):
    """Read live Blender point and face data, including exact signed shader components."""
    label=mesh.name
    need(mesh.get('link')==part['link'] and mesh.shape_keys is None,label+' shared data')
    need(len(mesh.vertices)==len(points) and len(mesh.loops)==part['last']-part['first'] and
         len(mesh.polygons)*3==len(mesh.loops),label+' topology')
    need([p.get('unity') for p in mesh.materials]==[encoded(row) for row in m['materials']],label+' paint slots')
    need(np.array_equal(take(mesh.polygons,'material_index',kind=np.int32).ravel(),
          slots(m)[part['first']//3:part['last']//3]),label+' face binding')
    points['Position']=native(take(mesh.vertices,'co',3))
    faces=take(mesh.loops,'vertex_index',kind=np.int32).reshape(-1,3)
    need(np.array_equal(take(mesh.polygons,'loop_start',kind=np.int32).ravel(),
         np.arange(0,faces.size,3)),label+' polygon order')
    need(faces.min()>=0 and faces.max()<len(points),label+' indices')
    for name,kind,key,col in attributes(m):
        attr=mesh.attributes.get(name)
        need(attr is not None and attr.data_type==kind and attr.domain=='POINT',label+' '+name)
        field_name,width=field(kind)
        v=take(attr.data,field_name,width)
        if key in ('Normal','Tangent') and kind=='FLOAT_VECTOR':
            v=native(v)
        if width==1:
            v=v.ravel()
        if key=='Color' and points[key].dtype==np.uint8:
            need(v.min()>=0 and v.max()<=1,label+' paint range')
            v=np.rint(v*255)
        points[key][:,col]=v
    if 'Tangent' in points.dtype.names:
        need(list(mesh.uv_layers.keys())==['Deck UV'],label+' UV inventory')
        uv=take(mesh.uv_layers['Deck UV'].uv,'vector',2)
        points['TexCoord0'][faces.ravel()]=uv
        need(np.array_equal(points['TexCoord0'][faces.ravel()],uv),label+' unwelded UV seam')
    else:
        need(not mesh.uv_layers,label+' unsupported texture layer')
    rejoin(part,points)
    for name in points.dtype.names:
        need(np.isfinite(points[name]).all(),label+' non-finite '+name)
    return faces[:,[0,2,1]].ravel()+part['start']


def validate_pose(ob,parent,p,q,s):
    need(ob.parent==parent and not ob.modifiers and not ob.constraints and not ob.animation_data,
         ob.name+' hierarchy or unapplied changes')
    need(np.allclose(ob.matrix_parent_inverse,Matrix.Identity(4),rtol=0,atol=1e-7) and
         np.allclose(ob.matrix_basis,Matrix.LocRotScale(p,Quaternion(q),s),rtol=0,atol=1e-6),ob.name+' pivot')


def reopen_group(doc,anchors,pieces,shared,output,edited):
    prefix=doc['id']
    need([m['key'] for m in doc['shapes']]==[prefix+'-'+k for k in KEYS[prefix]],prefix+' output inventory')
    lookup={m['key']:m for m in doc['shapes']}
    used=set()
    for i,node in enumerate(doc['nodes']):
        key=f'{prefix}:{i}'
        ob=anchors[key]
        parent=anchors[f"{prefix}:{node['parent']}"] if i else None
        validate_pose(ob,parent,*local_pose(node))
        need(ob.get('native_link','')==node['mesh'] and ob['unity_layer']==node['layer'] and
             ob.get('plant_instances',0)==len(node['stands']),key+' native binding')
        if not node['binding']:
            continue
        m=lookup[node['binding']]
        count=m['vertices']*m['strides'][0]+sum(m['counts'])*m['indexSize']
        data=bytearray(count)
        points,_=decode(m,data)
        indices=np.frombuffer(data,'<u'+str(m['indexSize']),offset=points.nbytes)
        used.add(m['key'])
        for j,part in enumerate(m['blocks']):
            piece=pieces.pop(key+'/'+str(j))
            link=part['link']
            pos,sc=position(part)
            validate_pose(piece,ob,pos,(1,0,0,0),sc)
            need(piece['batch']==m['key'] and piece['source']==m['source'] and
                 piece['region']==part['label'] and
                 all(slot.link=='DATA' for slot in piece.material_slots),key+' piece')
            need(shared.setdefault(link,piece.data)==piece.data,key+' split shared master')
            if piece['region']=='Grate':
                need(len(m['materials'])==1,key+' unexpected grate palette')
            indices[part['first']:part['last']]=write_block(
                piece.data,m,part,points[part['start']:part['end']])
        path=output/(m['key']+'.mesh')
        if path.exists():
            need(path.read_bytes()==data,key+' instance differs')
        else:
            if digest(data)!=m['source']:
                edited.append(m['key'])
            path.write_bytes(data)
    need(used==set(lookup),prefix+' missing output')
    for m in doc['shapes']:
        del m['blocks']
    (output/(prefix+'.json')).write_text(encoded(doc))


def export_open(output,book,edited):
    scene=bpy.context.scene
    need(len(bpy.data.scenes)==1 and not bpy.data.libraries and scene['book']==book and
         scene.unit_settings.system=='METRIC' and scene.unit_settings.scale_length==1,book+' scene')
    groups=json.loads(bpy.data.texts[BINDINGS].as_string())
    need([d['id'] for d in groups]==list(BOOKS[book]),book+' groups')
    anchors={o['anchor']:o for o in scene.objects if o.type=='EMPTY'}
    pieces={o['piece']:o for o in scene.objects if o.type=='MESH'}
    need(len(anchors)+len(pieces)==len(scene.objects)==len(bpy.data.objects) and
         len(anchors)==sum(len(g['nodes']) for g in groups),book+' Blender assembly inventory')
    shared={}
    for doc in groups:
        reopen_group(doc,anchors,pieces,shared,output,edited)
    need(not pieces and len(shared)==len(bpy.data.meshes),book+' mesh inventory')


def export(source,output,book,edited):
    bpy.ops.wm.open_mainfile(filepath=str(source/(book+'.blend')),load_ui=False,use_scripts=False)
    export_open(output,book,edited)


def main():
    mode,src,out,books,edits=sys.argv[sys.argv.index('--')+1:]
    source,output=Path(src),Path(out)
    result=dict(books={},blender=bpy.app.version_string,edited=[])
    for book in books.split(','):
        if mode=='author':
            build(source/'meshes',output,book)
        else:
            export(source,output,book,result['edited'])
        result['books'][book]=dict(objects=len(bpy.data.objects),geometry=len(bpy.data.meshes),
            points=sum(len(mesh.vertices) for mesh in bpy.data.meshes),
            triangles=sum(len(mesh.polygons) for mesh in bpy.data.meshes))
    requested=[] if edits=='-' else edits.split(',')
    need(sorted(requested)==sorted(result['edited']),f"Expected {requested}, got {result['edited']}")
    (output.parent/'result.json').write_text(json.dumps(result,indent=1))


if __name__=='__main__':
    main()
