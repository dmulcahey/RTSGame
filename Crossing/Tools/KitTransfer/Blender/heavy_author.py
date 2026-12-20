"""Initial construction only. Edit the resulting Heavy.blend for subsequent revisions."""
import bpy, bmesh, math, sys
from mathutils import Vector, Quaternion
from pathlib import Path
from math import sin,cos,pi
sys.path.insert(0,str(Path(__file__).resolve().parents[2]))
from lod import read
catalogue=read()
dest=Path(sys.argv[-1])
assert not dest.exists()
bpy.ops.wm.read_factory_settings(use_empty=True)
scene=bpy.context.scene
def material(key,rgb,rough,metal=0,kind=0,light=0):
 m=bpy.data.materials.new(key)
 m.diffuse_color=(*rgb,1)
 m.roughness=rough
 m.metallic=metal
 m['finish']=kind
 m['light']=light
 return m
ivory=material('Porcelain',(.799,.791,.745),.41,0,1)
slate=material('Cast basalt',(.095,.091,.084),.68,.1,1)
joint=material('Forged',(.036,.034,.032),.44,.62)
steel=material('Sleeve',(.4,.416,.44),.3,.87)
brass=material('Cap',(.42,.23,.075),.42,.78)
tread=material('Pad',(.021,.021,.023),.81,0,2)
warning=material('Safety',(.87,.39,.016),.52)
blue=material('Visor',(.005,.038,.32),.15,.14,0,.15)
amber=material('Receiver',(.88,.19,.005),.24,0,0,.68)
def solid(name,verts,faces,mat,loc=(0,0,0),rot=None):
 mesh=bpy.data.meshes.new(name)
 mesh.from_pydata(verts,[],faces)
 bm=bmesh.new()
 bm.from_mesh(mesh)
 bmesh.ops.recalc_face_normals(bm,faces=bm.faces[:])
 bm.to_mesh(mesh)
 bm.free()
 mesh.materials.append(mat)
 ob=bpy.data.objects.new(name,mesh)
 group.objects.link(ob)
 ob.location=loc
 if rot:
  ob.rotation_mode='QUATERNION'
  ob.rotation_quaternion=rot
 ob['link']=link
 return ob
def shell(name,sections,mat,loc=(0,0,0),rot=None):
 n=len(sections[0])
 cap=(len(sections)-1)*n
 faces=[tuple(range(n)),tuple(range(cap,cap+n))]
 for k in range(0,cap,n):
  for j in range(n):
   a,b=k+j,k+(j+1)%n
   faces.append((a,b,b+n,a+n))
 verts=sum(sections,[])
 if name=='Lower tub' and not shore:
  # Cut a four-sided aperture into each sloping shoulder. Retain the
  # original four boundary edges. Return into a dark angled plenum.
  for start in (19,9):
   ring=(3*n+start,3*n+(start+1)%n,4*n+(start+1)%n,4*n+start)
   faces.remove(ring)
   a,b,c,d=[Vector(verts[i]) for i in ring]
   s=1 if a.x>0 else -1
   def corner(y,t):
    left=a.lerp(d,t)
    right=b.lerp(c,t)
    return left.lerp(right,(y-left.y)/(right.y-left.y))
   low,high=(-.028,.232) if s==1 else (.232,-.028)
   mouth=[corner(low+.013*s,.15),corner(high-.013*s,.15),corner(high,.84),corner(low,.84)]
   prior=ring
   for offset in (0,.035):
    edge=tuple(range(len(verts),len(verts)+4))
    verts.extend([tuple(v-Vector((s*offset,0,offset*.7))) for v in mouth])
    for j in range(4):faces.append((prior[j],prior[(j+1)%4],edge[(j+1)%4],edge[j]))
    prior=edge
   faces.append(prior)
   # Reinforced louvres within the return rather than raised transfers.
   if not far:
    for t in (.30,.53,.72):
     off=Vector((s*.006,0,.004))
     rod('Horizontal fin',corner(-.022,t)-off,corner(.226,t)-off,.0045,steel,6)
   for y in (-.09,.3):
    rod('Seam',corner(y,.0)+Vector((s*.0006,0,.0006)),corner(y,1)+Vector((s*.0006,0,.0006)),.0017,joint,5)
 result=solid(name,verts,faces,mat,loc,rot)
 if name=='Lower tub' and not shore:
  result.data.materials.append(tread)
  for poly in list(result.data.polygons)[-18:]:
   if poly.index>=len(faces)-18 and (poly.index-(len(faces)-18))%9>=4:poly.material_index=1
 return result
def rect(x,y,z,r):
 r=min(r,x*.8,y*.8)
 return [(-x+r,-y,z),(x-r,-y,z),(x,-y+r,z),(x,y-r,z),(x-r,y,z),(-x+r,y,z),(-x,y-r,z),(-x,-y+r,z)]
def panel(name,p,dim,m,c=.008,rot=None):
 x,y,z=[i/2 for i in dim]
 b=min(.003,c*.42,x*.24,y*.24,z*.5)
 sections=[rect(x,y,-z,c),rect(x,y,z-b,c),rect(x-b,y-b,z,c)] if detail and c else [rect(x,y,-z,c),rect(x,y,z,c)]
 if not c or far: sections=[s[::2] for s in sections]
 return shell(name,sections,m,p,rot)
def rod(name,a,b,r,m,n=12,r2=None):
 a,b=Vector(a),Vector(b)
 d=b-a
 n=n if detail else segments
 return shell(name,[[(rad*cos(2*pi*i/n),rad*sin(2*pi*i/n),z) for i in range(n)] for rad,z in [(r,0),(r2 or r,d.length)]],m,a,d.to_track_quat('Z','Y'))
def disk(name,x,y,z,r,h,m,n=16,r2=None):
 rod(name,(x,y,z),(x,y,z+h),r,m,n,r2)
def stud(x,y,z):
 disk('Fastener',x,y,z,.008,.005,brass,6)
def body():
 # Skin follows a chamfered wedge, tapered fore and aft at each station.
 stations=[(.535,.324,.52,.08),(.635,.466,.686,.14),(.69,.467,.705,.158),(.784,.362,.605,.12)]
 if shore: stations=[(.46,.263,.425,.071),(.635,.42,.57,.124),(.743,.315,.51,.12)]
 def rounded(x,y,z,r):
  pts=[]
  for i in range(4):
   k=1 if i in (0,3) else -1
   f=1 if i<2 else -1
   for j in range(5):
    a=(i+j/4)*pi/2
    pts.append(((k*(x-r)+r*cos(a))*(.83 if f>0 else 1),f*(y-r)+r*sin(a),z))
  return pts
 if shore:
  shell('Lower tub',[rect(x,y,z,r) for z,x,y,r in stations],joint)
 else:
  shell('Lower tub',[rounded(x,y,z,r) for z,x,y,r in [(.584,.342,.574,.164),(.625,.454,.689,.195),(.66,.472,.71,.197),(.693,.469,.702,.197),(.774,.397,.613,.176),(.785,.381,.598,.165)]],paint)
 race=.254 if shore else .183
 disk('Swivel base',0,0,.74 if shore else .78,race,.07 if shore else .03,joint,40)
 if not far:
  disk('Bearing lip',0,0,.786,race+.008,.009,brass if shore else steel,40)
 if not shore:
  panel('Cobalt receiver',(0,.710,.668),(.314,.005,.033),blue,.006)
  for h in [-1,1]:
   panel('Bezel',(0,.714,.668+h*.023),(.318,.02,.012),joint,.004)
   panel('Return',(h*.16,.714,.668),(.012,.02,.054),joint,.003)
  if detail:
   for y in (-.41,.41):
    panel('Seal',(0,y,.785),(.575,.002,.001),joint,0)
    for x in (-.271,.271): stud(x,y-.018,.785)
   for s in [-1,1]:
    panel('Nose stop',(s*.165,.646,.75),(.03,.078,.026),paint,.009,Quaternion((1,0,0),-.7))
    for y in (s*.305,):
     panel('Panel gasket',(0,y,.7854),(.615,.0021,.0015),joint,0)
     for x in (-.296,.296):stud(x,y-.016,.785)
    panel('Split',(s*.256,0,.785),(.002,.82,.0015),joint,0)
    # Seat both rails inside the lower dark lip between actual bearings.
    panel('Sill',(s*.382,0,.573),(.098,.507,.078),joint,.018)
    for k in [0,1]:
     h=.554-.044*k
     rod('Exposed return',(s*.418,-.293,h),(s*.418,.293,h),.019,steel,12)
     for t in [-.21,-.11,.11,.21]:
      rod('Ferrule',(s*.418,t-.012,h),(s*.418,t+.012,h),.024,brass,8)
    for y in (-.267,.267):
     panel('Plumbing support',(s*.368,y,.526),(.15,.06,.094),joint,.016)
 else:
  for k in [-1,1]:
   for i in range(3):
    p=(0,k*(.335+.115*i),.753-.034*i)
    panel('Overlapping glacis',p,(.348-.034*i,.155,.067),paint,.024,Quaternion((1,0,0),-.224*k))
    if detail:
     for s in [-1,1]:stud(s*(.135-.017*i),p[1],p[2]+.036)
  rod('Lamp bezel',(0,.55,.607),(0,.65,.607),.064,brass,24)
  rod('Shade',(0,.65,.607),(0,.658,.607),.054,joint,24)
  rod('Amber eye',(0,.659,.607),(0,.67,.607),.042,amber,20,.024)
  rod('Filament',(0,.669,.607),(0,.673,.607),.018,warning,12,.011)
  for s in [-1,1]:
   for i in range(-2,3):
    y=i*.204
    yaw=Quaternion((0,1,0),s*(.56+.065*i))
    base=Vector((s*(.351-.011*abs(i)),y,.692-.004*abs(i)))
    panel('Shoulder scale',base,(.281,.193,.075),paint,.014,yaw)
    if detail:
     for dy in [-.074,.074]:
      for dx in [-.113,0,.113]:
       a=base+yaw@Vector((dx,dy,.037))
       rod('Plate rivet',a,a+yaw@Vector((0,0,.011)),.011,brass,6,.009)
     panel('Scale edge',base+yaw@Vector((s*.127,0,.038)),(.003,.177,.003),joint,0,yaw)
    if i==0:
     panel('Skirt',(s*.427,y,.557),(.106,.19,.164),paint,.02,Quaternion((0,1,0),-.16*s))
     if detail:
      for k in [-1,1]:
       for h in [-1,1]:
        rod('Skirt bolt',(s*.462,k*.07,.56+h*.051),(s*.496,k*.07,.56+h*.051),.012,brass,6)
 if detail:
  for i in range(20):
   a=2*pi*i/20
   stud((race-.01)*cos(a),(race-.01)*sin(a),.81)
  for s in [-1,1]:
   panel('Hose carrier',(s*.286,0,.547),(.071,.61,.125),joint)
   for k in range(2):
    y=.196+.047*k
    rod('Hydraulic line',(s*.286,-.4,.548-.03*k),(s*.286,.4,.548-.03*k),.015,steel,8)
    for t in [-1,1]:
     rod('Clamp',(s*.286,t*y,.548-.03*k),(s*.286,t*(y+.019),.548-.03*k),.022,brass,8)
def leg(s,f):
 global link
 x=s*.424
 hip=Vector((x,f*.32,.59))
 knee=Vector((x,f*.58,.33))
 ankle=Vector((x,f*.675,.089))
 def pin(p,r):
  rod('Axle',p-Vector((s*r,0,0)),p+Vector((s*r,0,0)),r,joint,20)
  if detail:
   for i,m in enumerate((steel,brass if shore else joint,joint)):
    rod('Bearing',p+Vector((s*r,0,0)),p+Vector((s*r*(1.1+i*.07),0,0)),r*(.8-i*.25),m,16)
 link=(2,f,s)
 pin(hip,.096)
 if shore and not far:
  # Fixed shell overhangs the rotary hub with a shadowed arc beneath.
  link=(0,0,0)
  for i in range(-2,3):
   a=i*.51
   p=hip+Vector((s*.023,.128*sin(a),.128*cos(a)))
   rot=Quaternion((1,0,0),-a)
   panel('Articulated cowl',p,(.177,.059,.047),paint,.008,rot)
   if detail:
    row=p+rot@Vector((s*.06,0,.021))
    rod('Cowl rivet',row,row+rot@Vector((0,0,.013)),.009,brass,6)
  link=(2,f,s)
 if detail:
  for t,r,w,m in [(.089,.093,.013,joint),(.099,.084,.014,steel),(.113,.059,.018,brass if shore else joint),(.131,.041,.014,steel)]:
   rod('Journal',hip+Vector((s*t,0,0)),hip+Vector((s*(t+w),0,0)),r,m,20)

 if detail:
  for i in range(8):
   a=2*pi*i/8
   p=hip+Vector((s*.112,.064*cos(a),.064*sin(a)))
   rod('Bearing stud',p,p+Vector((s*.01,0,0)),.008,brass,6)
  rod('Hub',hip+Vector((s*.145,0,0)),hip+Vector((s*.154,0,0)),.029,brass if shore else steel,16,.021)
 v=knee-hip
 q=v.to_track_quat('Y','Z')
 def span(name,t,dims,mat,dx=0,dz=0,c=.009):
  panel(name,start+v*t+q@Vector((dx,0,dz)),dims,mat,c,q)
 start=hip
 span('Upper spar',.5,(.134,.344,.108),joint)
 span('Pauldron',.36,(.172,.278,.104),paint,0,.063,.024)
 if detail:
  span('Cover return',.63,(.136,.164,.058),paint,0,.059,.013)
  span('Cap seam',.637,(.137,.005,.003),joint,0,.089,.001)
  for d in [-1,1]:
   for t in [.61,.73]:
    a=hip+v*t+q@Vector((d*.051,0,.087))
    rod('Pin',a,a+q@Vector((0,0,.009)),.008,brass,6)
   span('End retainer',.77,(.018,.088,.06),steel,d*.056,.039,.004)
 if not far:
  for d in [-1,1]:
   span('Link trim',.627,(.028,.238,.116),paint,d*.07,.004)
   if detail:
    for t in [.18,.62,.815]:
     p=start+v*t+q@Vector((d*.054,0,.111 if t<.8 else .061))
     rod('Bolt',p,p+q@Vector((0,0,.011)),.009,brass,6)
 link=(3,f,s)
 pin(knee,.062)
 start=knee
 v=ankle-knee
 q=v.to_track_quat('Y','Z')
 span('Sleeve',.39,(.096,.203,.073),joint)
 link=(5,f,s)
 span('Plunger',.637,(.071,.188,.048),steel)
 link=(3,f,s)
 if not far:
  for d in [-1,1]:
   p=start+q@Vector((d*.038,0,.05))
   for a,b,r,mat in [(0,.33,.023,joint),(.33,.72,.026,steel),(.279,.99,.016,brass)]:
    link=(5 if mat==brass else 3,f,s)
    rod('Ram',p+v*a,p+v*b,r,mat,12)
   link=(3,f,s)
   span('Shin plate',.405,(.021,.174,.09),paint,d*.065,0)
   if not shore and detail:
    for t in [.43,.525]:
     panel('Stripe',start+v*t+q@Vector((d*.076,0,0)),(.002,.016,.093),warning,0,q@Quaternion((1,0,0),.34))
 link=(4,f,s)
 pin(ankle,.038)
 if shore and not far:
  for d in [-1,1]:
   panel('Ankle yoke',ankle+Vector((d*.055,0,.006)),(.028,.082,.112),paint,.012)
   rod('Ankle stud',ankle+Vector((d*.068,0,0)),ankle+Vector((d*.079,0,0)),.023,brass,12)

 y=ankle.y
 disk('Sole',x,y,.001,.105,.063,tread,12,.099)
 disk('Foot crown',x,y,.042,.094,.049,paint,12,.079)
 if not far:
  for i in range(8):
   a=pi*i/4
   reach=.099+.015*abs(sin(a)) if shore else .091
   u,w=x+reach*cos(a),y+reach*sin(a)
   z=.098 if shore else .077
   shell('Toe',[rect(.039,.038,.018,.009),rect(.035,.032,z-.011,.007),rect(.027,.025,z,.005)],paint,(u,w,0),Quaternion((0,0,1),a))
   if detail:
    panel('Tread',(u,w,.012),(.074,.066,.024),tread,.01,Quaternion((0,0,1),a))
    stud(u,w,z)
    rod('Toe stud',(u+.03*cos(a),w+.03*sin(a),.046),(u+.037*cos(a),w+.037*sin(a),.046),.007,brass,6)
for shore in [False,True]:
 paint=slate if shore else ivory
 name='HeavyFS' if shore else 'HeavyCU'
 count=catalogue.count(name)
 for level,key in enumerate(catalogue.keys(name)):
  # These are construction templates. Additional tiers progressively reduce
  # radial sections. Existing masters and their authored overrides export directly.
  detail=level==0
  far=level>count//2
  segments=(6 if far else 8) if count<=3 else count+3-level
  group=bpy.data.collections.new(key)
  scene.collection.children.link(group)
  link=(0,0,0)
  body()
  for f in (-1,1):
   for s in (-1,1):leg(s,f)
  group.hide_viewport=not detail or shore
  group.hide_render=group.hide_viewport
bpy.ops.wm.save_as_mainfile(filepath=str(dest),compress=True)
