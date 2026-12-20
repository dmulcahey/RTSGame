"""Generated game geometry. Local coordinates, split points and draw order are authoring constraints."""
from collections import Counter
from hashlib import sha256
import json

# The two ward contexts share actual meshes. The other collections have
# independent owners. Keep historical scenery out of the match scene.
BOOKS = {k:(k,) for k in ('Lab','Walkers','Bridge','Sections','Relay','Fixtures','Verge','Access','East','West')}
BOOKS['Wards'] = ('Homes','Quays')
ACTIVE = ('Lab','Walkers','Bridge','Sections','Relay','Fixtures','Verge','Access','Homes')
KEYS = {
    'Lab': [side+'-'+kind for side in ('Custodians','FarShore') for kind in ('Base','Patrol','Heavy')]+['Deck'],
    'Walkers': ['Lark-LOD0','Lark-LOD1','Lark-LOD2','Carrier'],
    'Bridge': ['Rescue','Ridge-Primary','Ridge-Bypass','Free-Primary','Free-Bypass','Sills'],
    'Sections': [mode+'-'+str(i) for i in range(5) for mode in ('Flush','Rescue','North')]+[
        'Interlock','Stubs','17','18','19'],
    'Relay':['Rescue','Ridge','Windows','Aerial','Halo'],
    'Fixtures':['LoadingSlab','Reflector'],
    **{k:[f'{i:02}' for i in range(n)] for k,n in (
        ('Verge',6),('Access',11),('Homes',10),('Quays',20),('East',16),('West',18))}}
LAYOUTS = {
    24:(('Position',3),('Normal',3)),
    44:(('Position',3),('Normal',3),('Color',4),('TexCoord0',4)),
    48:(('Position',3),('Normal',3),('Tangent',4),('TexCoord0',2)),
    88:(('Position',3),('Normal',3),('Color',4),('TexCoord0',4),('TexCoord1',4),('TexCoord2',4))}
BINDINGS = 'Unity bindings.json'


def need(ok, message):
    if not ok:
        raise ValueError(message)


def digest(data):
    return sha256(data).hexdigest()


def encoded(data):
    return json.dumps(data,separators=(',',':'),sort_keys=True)


def read_group(folder, group):
    """Reject missing/duplicate outputs and unsupported stream layouts before authoring."""
    doc=json.loads((folder/(group+'.json')).read_bytes())
    keys=[group+'-'+x for x in KEYS[group]]
    need(doc['id']==group and [m['key'] for m in doc['shapes']]==keys,group+' output inventory')
    count=Counter(keys)
    if group=='Sections':
        count.update({group+'-'+k:5 for k in ('17','18','19')})
    need(Counter(n['binding'] for n in doc['nodes'] if n['binding'])==count,group+' binding inventory')
    for i,n in enumerate(doc['nodes']):
        need((-1==n['parent'] if i==0 else 0<=n['parent']<i),group+' hierarchy')
    for m in doc['shapes']:
        key=m['key']
        stride=88 if group=='Walkers' else 48 if key=='Lab-Deck' else 24 if group=='Lab' else 44
        offset=0
        need(m['strides']==[stride] and m['indexSize'] in (2,4), key+' stride')
        need(len(m['materials'])==len(m['counts'])>0 and all(c>0 and c%3==0 for c in m['counts']),key+' slots')
        attrs=m['attributes']
        need(tuple((a['name'],a['width']) for a in attrs)==LAYOUTS[stride],key+' fields')
        for a in attrs:
            byte=a['name']=='Color' and stride==44
            need(a['stream']==0 and a['offset']==offset and a['format']==('UNorm8' if byte else 'Float32'),
                 key+' field layout')
            offset+=a['width']*(1 if byte else 4)
        need(stride==offset and m['vertices']>0,key+' shape')
        data=(folder/(key+'.mesh')).read_bytes()
        need(len(data)==stride*m['vertices']+m['indexSize']*sum(m['counts']),key+' stream size')
        m['source']=digest(data)
        if m['fits']:
            m['seated']=digest((folder/(key+'.seated')).read_bytes())
    return doc


def chunks(m):
    """Independent, contiguous regions. Coordinates stay in the live local frame."""
    marks=[dict(label=m['label'],vertex=0,index=0,origin=[0,0,0]),*m['parts'],
           dict(vertex=m['vertices'],index=sum(m['counts']))]
    for p,q in zip(marks,marks[1:]):
        a,b=p['vertex'],q['vertex']
        x,y=p['index'],q['index']
        if (a,x)==(b,y):
            continue
        need(a<b and x<y and x%3==y%3==0,m['key']+' nonmonotonic parts')
        fit=next((f for f in m['fits'] if f['start']==a),None)
        need(fit is None or fit['count']==b-a,m['key']+' fit boundary')
        yield dict(label=p['label'],origin=p['origin'],fit=fit,start=a,end=b,first=x,last=y)


def slots(m):
    import numpy as np
    return np.repeat(np.arange(len(m['counts']),dtype=np.int32),np.array(m['counts'])//3)


def decode(m, data):
    import numpy as np
    # Native point record, one interleaved stream. Never normalize the shader vectors.
    fields=np.dtype([(a['name'],'u1' if a['format']=='UNorm8' else '<f4',a['width']) for a in m['attributes']])
    points=np.frombuffer(data,fields,count=m['vertices'])
    indices=np.frombuffer(data,'<u'+str(m['indexSize']),offset=points.nbytes).astype(np.int32)
    need(indices.size==sum(m['counts']) and indices.min()>=0 and indices.max()<len(points),m['key']+' indices')
    return points,indices


def geometry(m, data, pool):
    """Split without welding. Link identical complete chunks, across LODs and placements."""
    import numpy as np
    points,indices=decode(m,data)
    result=[]
    for part in chunks(m):
        a,b=part['start'],part['end']
        x,y=part['first'],part['last']
        section=points[a:b].copy()
        faces=(indices[x:y]-a).reshape(-1,3)
        need(faces.min()>=0 and faces.max()<len(section),m['key']+' triangle crosses a part boundary')
        original=section['Position'].copy()
        origin=np.array(part['origin'],dtype='<f4')
        if np.any(origin):
            section['Position']-=origin
        # Four production baskets, one shared local design. Each is evaluated in
        # single precision at a different station and has a shore-specific stripe.
        if part['label']=='Grate':
            first=pool.setdefault('grate',section.copy())
            need(np.allclose(section['Position'],first['Position'],rtol=0,atol=3e-6),'Grate changed')
            section['Position']=first['Position']
            mask=np.any(section['Color']!=first['Color'],axis=1)
            if mask.any():
                palette=np.unique(section['Color'][mask],axis=0)
                need(len(palette)==1 and mask.sum()==48,'Grate accent')
                part['accent']=dict(where=np.flatnonzero(mask).tolist(),color=palette[0].tolist())
                section['Color']=first['Color']
            need(section.tobytes()==first.tobytes(),'Grate channels')
        if np.any(origin):
            # Preserve native rounding without keeping duplicate points.
            delta=(original-(section['Position']+origin)).ravel()
            changes=np.flatnonzero(delta)
            need(np.abs(delta).max()<=4e-6,m['key']+' placement precision')
            if changes.size:
                part['rounding']=dict(where=changes.tolist(),amount=delta[changes].tolist())
        part['link']=digest(encoded([m['strides'],m['materials']]).encode()+
                            section.tobytes()+faces.tobytes())
        result.append((part,section,faces))
    return result


def position(part):
    fit=part['fit']
    if fit:
        return (0,-fit['offset'],-fit['lower']),(1,fit['scale'],1)
    x,y,z=part['origin']
    return (-x,-z,y),(1,1,1)


def rejoin(part, points):
    import numpy as np
    if any(part['origin']):
        points['Position']+=np.array(part['origin'],dtype='<f4')
        if 'rounding' in part:
            d=part['rounding']
            points['Position'].flat[d['where']]+=np.array(d['amount'],dtype='<f4')
    if 'accent' in part:
        stripe=part['accent']
        points['Color'][stripe['where']]=stripe['color']
