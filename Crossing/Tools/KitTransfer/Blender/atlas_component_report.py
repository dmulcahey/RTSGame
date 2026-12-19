"""Native pixel component review. Pixel coordinates in reports stay plate-relative."""
import html
import json
import math
import numpy as np
from PIL import Image, ImageDraw
from atlas_metrics import exclusions, polygon


def check_previous(config, camera, previous):
    old = json.loads((previous/'config.json').read_text())
    view = json.loads((previous/'camera.json').read_text())
    for k in ('asset','sha256','size','lod'):
        if (list(config[k]) if k=='size' else config[k])!=old[k]:
            raise ValueError(f'Previous {k} differs. Regenerate previous assembly with identical inputs.')
    if old.get('static_humans', []) != config.get('static_humans', []):
        raise ValueError('Previous static human exclusions differ. Re-register the prior comparison.')
    for k in ('eye','target','lens','shift'):
        if view.get(k,[0,0])!=camera.get(k,[0,0]):
            raise ValueError(f'Previous camera {k} differs. Rerender the prior geometry.')


def edge_pixel(mask, crop, feature, at=None):
    y,x = np.nonzero(mask)
    x += crop[0]
    y += crop[1]
    vertical = feature in ('top','bottom')
    a,b = (x,y) if vertical else (y,x)
    if at is not None:
        a,b = a[a==at],b[a==at]
    if not len(a):
        return None
    n = int(min(b) if feature in ('top','left') else max(b))
    other = float(np.median(a[b==n]))
    return [other,n] if vertical else [n,other]


def section_image(spec, segments, path):
    k = 'xyz'.index(spec['section'][0])
    plane = [i for i in range(3) if i!=k]
    im = Image.new('RGB',(720,480),'#132128')
    draw = ImageDraw.Draw(im)
    if not any(s[0]==1 for s in segments):
        draw.text((20,20),'No component crossing at this plane',fill='white')
        im.save(path)
        return None
    p = np.array([seg[1:] for seg in segments])[:,:,plane]
    lo,hi = p.min((0,1)),p.max((0,1))
    scale = np.min([680,418]/np.maximum(hi-lo,1e-8))
    draw.text((14,10), f'{spec["section"]} m   axes '+''.join('XYZ'[i] for i in plane)+
              f'   {scale:.2f} px/m   cyan component   amber adjacent',fill='white')
    pts = (p-(lo+hi)/2)*[scale,-scale]+[360,250]
    for kind,color in ((2,'#e7aa61'),(1,'cyan')):
        for i,(owner,*_) in enumerate(segments):
            if owner==kind:
                draw.line(pts[i].flatten().tolist(),fill=color,width=2)
    im.save(path)
    q = p[[s[0]==1 for s in segments]]
    return [q.min((0,1)).tolist(), q.max((0,1)).tolist()]


def component(out,config,key,s,previous):
    path = out/'components'/key
    actual = json.loads((path/'evaluated.json').read_text())
    box = s['crop']
    l,t,r,b = box
    height,width = b-t,r-l
    def crop(source,name):
        with Image.open(source/name) as im:
            if list(im.size)!=list(config['size']):
                raise ValueError(f'Invalid size of {source/name}')
            return im.crop(box)
    ref = crop(out,'original.png').convert('RGB')
    clay = crop(out,'clay.png').convert('RGBA')
    source = 'finish.png' if (out/'finish.png').is_file() and (
        not previous or (previous/'finish.png').is_file()) else 'clay.png'
    ref.save(path/'reference.png')
    clay.save(path/'clay.png')
    crop(out,source).save(path/'candidate.png')
    if previous:
        crop(previous,source).save(path/'previous.png')
    base = ref.convert('RGBA')
    Image.blend(base,Image.alpha_composite(base,clay),.5).save(path/'overlay.png')
    owner = np.fromfile(path/'owners.raw',np.uint8).reshape(height,width)
    hit = owner==1
    Image.fromarray(hit).save(path/'mask.png')
    colors = np.array(clay.convert('RGB'))*.35
    colors[hit] = [0,200,230]
    colors[owner==2] = [238,171,77]
    Image.fromarray(colors.astype(np.uint8)).save(path/'neighbors.png')
    def region(areas):
        im = Image.new('L',tuple(config['size']))
        for area in areas:
            polygon(im,area,255)
        return np.array(im.crop(box))>0
    excluded = region(exclusions(config)+exclusions(s))
    warnings = []
    diff = np.zeros((height,width,3),np.uint8)
    stats = None
    if s.get('outline'):
        target = region([s['outline']]) & ~region(s.get('holes',[]))
        diff[target & hit] = [90,105,118]
        diff[target & ~hit] = [250,88,45]
        diff[hit & ~target] = [0,207,239]
        diff[excluded] = [149,94,199]
        Image.fromarray(diff).save(path/'difference.png')
        stats = {k:int((a & ~excluded).sum()) for k,a in
                 [('missing',target & ~hit),('extra',hit & ~target),('shared',target & hit)]}
        if stats['missing']+stats['shared']==0:
            warnings.append('Empty trace after exclusions')
    else:
        warnings.append('No component trace. Signed difference unavailable.')
    if not hit.any():
        warnings.append('Component occluded or outside crop')
    if not previous:
        warnings.append('First observation. No previous candidate.')
    offsets = {}
    draw = ImageDraw.Draw(ref)
    for label,item in s.get('landmarks',{}).items():
        x,y = item['pixel']
        row = offsets[label] = dict(reference=[x,y],feature=item['feature'])
        if not(l<=x<r and t<=y<b) or excluded[int(y-t),int(x-l)]:
            row['unavailable'] = 'Excluded reference'
            continue
        if label in actual['landmarks']:
            u,v = actual['landmarks'][label]['pixel']
        else:
            mark = edge_pixel(hit,box,item['feature'],item.get('at'))
            if not mark:
                row['unavailable'] = 'No visible edge'
                continue
            u,v = mark
        if not(l<=u<r and t<=v<b) or excluded[int(v-t),int(u-l)]:
            row['unavailable'] = 'Excluded projection'
            continue
        row.update(projected=[u,v],dx=u-x,dy=v-y,pixels=math.hypot(u-x,v-y))
        draw.line((x-l,y-t,u-l,v-t),fill='yellow',width=2)
        for i,j,color in [(x-l,y-t,'orange'),(u-l,v-t,'cyan')]:
            draw.ellipse((i-2,j-2,i+2,j+2),fill=color)
        draw.text((x-l+4,y-t),label,fill='white',stroke_width=1,stroke_fill='black')
    ref.save(path/'offsets.png')
    if not offsets or any('unavailable' in row for row in offsets.values()):
        warnings.append('Landmark evidence incomplete')
    bounds = section_image(s,actual.pop('section'),path/'section.png')
    if bounds is None:
        warnings.append('No evaluated section')
    info = dict(component=key,crop=box,candidate_source=source,previous=str(previous) if previous else None,
                actual=actual,section_bounds_m=bounds,reference=s.get('reference'),
                intended=s.get('intended'),pixels=stats,visible_px=int(hit.sum()),
                offsets=offsets,warnings=warnings,confidence=config.get('confidence'),verdict=None)
    (path/'measurements.json').write_text(json.dumps(info,indent=2,allow_nan=False))
    return info


def report(out,config,previous):
    body = ['<!doctype html><meta charset="utf-8"><title>Component review</title>',
            '<style>body{background:#132128;color:white;font:16px system-ui}a{color:cyan}'
            'figure{display:inline-block;margin:8px}img{max-width:440px;display:block}</style>',
            '<a href="../index.html">Whole assembly</a><p>Diagnostics only. Orange missing, cyan extra, '
            'gray shared, purple excluded. Neighbors in amber. Check occlusion and camera confidence.</p>']
    for key,s in config['components'].items():
        row = component(out,config,key,s,previous)
        body.append(f'<h2><a href="{key}/measurements.json">{key}</a></h2>')
        body.append(html.escape(' '.join(row['warnings'])))
        for name in ('reference','previous','candidate','clay','mask','neighbors','overlay',
                     'difference','offsets','section'):
            if (out/'components'/key/(name+'.png')).exists():
                body.append(f'<figure><img src="{key}/{name}.png" alt="{name}">{name}</figure>')
    (out/'components/index.html').write_text('\n'.join(body))
    page = out/'index.html'
    page.write_text(page.read_text().replace('</nav>','<a href="components/index.html">Components</a></nav>'))
