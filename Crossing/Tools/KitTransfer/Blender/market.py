"""Edit-time market profiles in arcade-local metres. Unity axes: +X toward loading, +Y up, +Z out."""
from math import sqrt,pi,cos,sin,dist
import struct

LEFT,RIGHT=-9.18,7.11
OPEN=((-8.72,-.65),(1.13,6.52))
EAVE=4.43
LAMPS=((-3.93,3.16,1.38,1.76),(-2.4,3.28,2.27,1.24),(3.51,3.32,1.83,2.18))
BLUE=(6,32,159,255)
CLEAR=(255,255,255,0)
IVORY=(190,188,175,0)
ZINC=(64,63,57,0)
IRON=(19,23,24,0)
WARM=(180,168,148,0)
LIGHT=(104,32,10,255)
ZERO=(0.,0.,0.,0.)
def eased(t):
    t=max(0,min(1,t))
    return t*t*(3-2*t)
def seq(a,b,n):
    return [a+(b-a)*i/n for i in range(n+1)]
def unit(p):
    length=sqrt(sum(v*v for v in p))
    if length<1.e-10:raise ValueError(p)
    return tuple(v/length for v in p)
def sub(a,b):return tuple(x-y for x,y in zip(a,b))
def cross(a,b):return (a[1]*b[2]-a[2]*b[1],a[2]*b[0]-a[0]*b[2],a[0]*b[1]-a[1]*b[0])
def dot(a,b):return sum(x*y for x,y in zip(a,b))
def spring(x):
    return 1.73+.61*eased((x+.65)/1.78)
def opening(x,k):
    a,b=OPEN[k]
    t=min(1,abs(2*(x-a)/(b-a)-1))
    return (1.73+2.61*sqrt(1-t**6.25) if k==0 else 2.34+1.66*sqrt(1-abs((x-3.38)/(2.25 if x<3.38 else 3.14))**3.16))
def height(x):
    return 5.91-.88*eased((-x-2)/6.8)-1.18*eased((x-2.2)/5.0)
def depth(x,y):
    lower=3.02-.90*eased((-x-.3)/8.4)-1.57*eased((x-.45)/6.93)
    return lower+(.49+.86*eased((1.7-x)/3.72))*eased((y-2.34)/1.83)
def throat(x,k):
    h=opening(x,k)
    return (x,min(2.28 if k==0 else 3.53,h-.09),.76 if k==0 else .67)
def skin(x,t):
    # Profiles are continuous through every jamb. The arch cuts into the
    # same section. The hem and interior follow it, never the reverse.
    if t<=EAVE:return (x,t,depth(x,t))
    a=t-EAVE
    return (x,EAVE+(height(x)-EAVE)*sin(a),.29+(depth(x,EAVE)-.29)*cos(a))
def normal(x,t):
    h=.0001
    return unit(cross(sub(skin(x+h,t),skin(x-h,t)),sub(skin(x,t+h),skin(x,t-h))))
def vault(x,k,t):
    inner=throat(x,k)
    lip=opening(x,k)
    outer=(x,lip-.086,depth(x,lip)-.124)
    f=(1-(1-t)**3.52) if k==0 else t
    return (x,inner[1]+f*(outer[1]-inner[1]),inner[2]+t*(outer[2]-inner[2]))
class Part:
    def __init__(self):
        self.vertices=[]
        self.faces=[]
    def quad(self,p,col,aim,norm=None,uv=None):
        a,b,c,d=p
        n=unit(cross(sub(b,a),sub(d,a)))
        reverse=dot(n,aim)<0
        if reverse:n=tuple(-v for v in n)
        if norm is None:norm=[n]*4
        if uv is None:uv=[ZERO]*4
        s=len(self.vertices)
        self.vertices.extend((*v,*j,*col,*w) for v,j,w in zip(p,norm,uv))
        self.faces.extend(((s,s+2,s+1),(s,s+3,s+2)) if reverse else ((s,s+1,s+2),(s,s+2,s+3)))
    def pane(self,p,col,aim):
        w=dist(p[0],p[1]);h=dist(p[0],p[3])
        self.quad(p,col,aim,uv=[(0,0,w,h),(w,0,0,h),(w,h,0,0),(0,h,w,0)])
    def box(self,x,y,z,w,h,d,col,x_caps=(True,True)):
        center=(x,y,z);extent=(w*.5,h*.5,d*.5)
        for i in range(3):
            for side in (-1,1):
                if i==0 and not x_caps[int(side>0)]:continue
                pts=[]
                for a,b in ((-1,-1),(1,-1),(1,1),(-1,1)):
                    v=list(center)
                    for j,s in enumerate((side,a,b)):
                        k=(i+j)%3;v[k]+=s*extent[k]
                    pts.append(v)
                self.quad(pts,col,tuple(side if k==i else 0 for k in range(3)))
    def beam(self,a,b,w,d,color,caps=(True,True)):
        direction=unit(sub(b,a))
        across=unit(cross(direction,(0,1,0) if abs(direction[1])<.95 else (0,0,1)))
        up=cross(direction,across)
        def corners(p):
            return [tuple(v+.5*(i*w*r+j*d*t) for v,r,t in zip(p,across,up))
                    for i,j in ((-1,-1),(1,-1),(1,1),(-1,1))]
        first,last=corners(a),corners(b)
        if caps[0]:self.quad(first,color,sub(a,b))
        if caps[1]:self.quad(last,color,direction)
        for i in range(4):
            self.quad([first[i-1],first[i],last[i],last[i-1]],color,sub(first[i],a))
    def save(self,path):
        assert len(self.vertices)<65536
        with path.open('wb') as f:
            f.write(struct.pack('<ii',len(self.vertices),len(self.faces)))
            for v in self.vertices:f.write(struct.pack('<6f4B4f',*v))
            for t in self.faces:f.write(struct.pack('<3H',*t))
def header_caps(points,i):
    # Within a horizontal rail run the adjacent sections share corners.
    # Keep both end faces at changes of direction and at the two ends.
    a,b=points[i:i+2]
    if a[1:]!=b[1:]:return True,True
    return i==0 or points[i-1][1:]!=a[1:], i+2==len(points) or points[i+2][1:]!=b[1:]

def generate(level):
    face,room,glass=Part(),Part(),Part()
    arch=(48,32,16)[level]
    turn=(16,10,6)[level]
    spans=((LEFT,-8.72,None),(-8.72,-.65,0),(-.65,1.13,None),(1.13,6.52,1),(6.52,RIGHT,None))
    rows=[]
    # Interior boundary of the roof window is a real opening in the shell.
    lo,hi=EAVE+pi*.26,EAVE+pi*.46
    def trim(x,t,d):
        return tuple(a+b*d for a,b in zip(skin(x,t),normal(x,t)))
    def line(part,pts,w,h,c):
        for a,b in zip(pts,pts[1:]):part.beam(a,b,w,h,c)
    edges=(-.65,1.13)
    def return_lip(x,k):
        p=skin(x,opening(x,k))
        end=vault(x,k,1)
        return [p]+[(x,p[1]-.086*sin(t),p[2]-.124*(1-cos(t)))
                    for t in seq(0,pi/2,(5,4,2)[level])[1:-1]]+[end]
    divisions=(8,6,4)[level]
    paths=seq(0,1,divisions)
    ribs=(2,5,8,10,12,14,15)
    for k,(a,b) in enumerate(OPEN):
        if k==0:
            for i in ribs:
                x=a+(b-a)*(1-cos(pi*i/16))*.5
                line(room,[vault(x,k,t) for t in paths],.060,.087,IRON)

    for l,r,k in spans:
        count=arch if k is not None else max(4,arch//4)
        columns=[]
        for i in range(count+1):
            u=i/count
            x=l+(r-l)*((1-cos(pi*u))*.5 if k is not None else u)
            if i==0:x=l
            if i==count:x=r
            y=opening(x,k) if k is not None else spring(x)
            ts=seq(y,EAVE,turn)+seq(EAVE,EAVE+pi/2,turn)[1:]
            if k is None:ts=seq(.005,y,6)[:-1]+ts
            ts=sorted(set(ts+[lo,hi]))
            columns.append((x,ts))
        if k==0:
            grid=[[vault(x,k,t) for t in paths] for x,ts in columns]
            header=[row[0] for row in grid]
            def lengths(row):
                out=[0]
                for a,b in zip(row,row[1:]):out.append(out[-1]+dist(a,b))
                return out
            along=[lengths(row) for row in grid]
            across=[lengths(row) for row in zip(*grid)]
            seams=[0]+[i*arch//16 for i in ribs]+[arch]
            bands=[0,2,4,6,8] if level==0 else [0,divisions//2,divisions]
        if k is not None and level!=2:
            # Follow the actual arch into the returns. A moulded cover
            # segment continues down each jamb without a horizontal break.
            path=[(l,.005)]+[(v,times[0]) for v,times in columns]+[(r,.005)]
            offsets=[]
            for i,(v,h) in enumerate(path):
                dx,dy=unit(sub(path[min(len(path)-1,i+1)],path[max(0,i-1)]))
                offsets.append([trim(v-d*dy,h+d*dx,.011) for d in (.174,.190)])
            for a,b in zip(offsets,offsets[1:]):
                face.quad([*a,*reversed(b)],ZINC,(0,0,1))
        for i,((x,ts),(X,Ts)) in enumerate(zip(columns,columns[1:])):
            rows.append((x,X))
            for j in range(len(ts)-1):
                samples=((x,ts[j]),(X,Ts[j]),(X,Ts[j+1]),(x,ts[j+1]))
                ns=[normal(*v) for v in samples]
                if l==edges[0] and ts[j]>=lo and ts[j+1]<=hi:
                    glass.quad([trim(*v,-.093) for v in samples],CLEAR,ns[0],
                               uv=[(x-edges[0],dist(trim(x,t,-.093),trim(x,lo,-.093)),
                                    edges[1]-x,dist(trim(x,t,-.093),trim(x,hi,-.093))) for x,t in samples])
                    room.quad([trim(*v,-.174) for v in samples],IRON,ns[0])
                    for m,edge in enumerate((ts[j]==lo,X==edges[1],ts[j+1]==hi,x==edges[0])):
                        if edge:
                            a,b=samples[m],samples[(m+1)%4]
                            room.quad([skin(*a),skin(*b),trim(*b,-.174),trim(*a,-.174)],ZINC,
                                      sub(skin(.2,(lo+hi)*.5),skin(*a)))
                            face.beam(skin(*a),skin(*b),.047,.044,IVORY)
                else:
                    face.quad([skin(*v) for v in samples],IVORY,ns[0],ns)
                    if level!=2 and i>0 and i%(arch//8 if k is not None else count//2)==0 and r-l>.6:
                        face.quad([trim(x+d,t,.009) for d,t in ((-.008,ts[j]),(.008,ts[j]),(.008,ts[j+1]),(-.008,ts[j+1]))], ZINC,ns[0])
            if level!=2:
                for t in (1.55,2.89,3.95,EAVE+.36,EAVE+.81):
                    if t<=min(ts[0],Ts[0])+.01:continue
                    left,right=x,X
                    if t<=max(ts[0],Ts[0])+.01:
                        end=x+(X-x)*(t-.01-ts[0])/(Ts[0]-ts[0])
                        if ts[0]>Ts[0]:left=end
                        else:right=end
                    face.quad([trim(v,u,.007) for v,u in ((left,t-.007),(right,t-.007),(right,t+.007),(left,t+.007))],ZINC,normal(x,t))
            if k is None:continue
            left,right=return_lip(x,k),return_lip(X,k)
            for a,b,c,d in zip(left,right,right[1:],left[1:]):
                face.quad([a,b,c,d],IVORY,(0,-1,1))
            room.beam(left[-1],right[-1],.052,.064,IRON)
            for j,(t,T) in enumerate(zip(paths,paths[1:])):
                p=[vault(x,k,t),vault(X,k,t),vault(X,k,T),vault(x,k,T)]
                if k==0:
                    room.quad([(v,h+.029,z-.018) for v,h,z in p],(2,7,27,0),(0,-1,0))
                    # UV distances reach the physical rib, not a tessellation edge.
                    u=max(s for s in seams if s<=i)
                    U=min(s for s in seams if s>i)
                    v=max(s for s in bands if s<=j)
                    V=min(s for s in bands if s>j)
                    uv=[(across[b][a]-across[b][u],along[a][b]-along[a][v],
                         across[b][U]-across[b][a],along[a][V]-along[a][b])
                        for a,b in ((i,j),(i+1,j),(i+1,j+1),(i,j+1))]
                    glass.quad(p,BLUE,(0,-1,0),uv=uv)
                    if t in (0,.5) or level==0 and t in (.25,.75):
                        room.beam(*p[:2],.061,.081,IRON,header_caps(header,i) if t==0 else (True,True))
                else:room.quad(p,WARM,(0,-1,0))
            a,b=throat(x,k),throat(X,k)
            room.quad([a,b,(X,3.67,b[2]),(x,3.67,a[2])],WARM,(0,0,1))
        if k is not None:
            for x,side in ((l,1),(r,-1)):
                curve=[vault(x,k,t) for t in paths]+list(reversed(return_lip(x,k)[:-1]))
                for a,b in zip(curve,curve[1:]):
                    room.quad([(x,.005,a[2]),(x,.005,b[2]),b,a],WARM,(side,0,0))
                if x!=OPEN[1][0]:
                    u=x
                    room.quad([(u,.005,-1.82),(u,.005,curve[0][2]),(u,3.67,curve[0][2]),(u,3.67,-1.82)],WARM,(side,0,0))
    # Return the delivery case into a recess ahead of the rear wall.
    room.box(.24,1.834,.622,1.78,3.66,.086,WARM)
    room.box(1.112,3.24,-.62,.042,.867,2.4,WARM)
    for i in (-1,1):
        room.box(2.03+i*.412,1.16,-1.808,.797,2.31,.023,ZINC)
        room.box(2.03+i*.412,1.16,-1.783,.742,2.24,.025,(73,82,81,0))
        room.box(2.03+i*.412,1.74,-1.752,.55,.72,.056,IRON)
        room.box(2.03+i*.14,.97,-1.741,.189,.049,.061,(124,85,35,0))
    room.box(2.03,2.58,-1.794,1.71,.49,.044,ZINC)
    room.box(2.03,2.58,-1.752,1.62,.395,.045,(32,42,47,0))
    room.box(2.03,2.84,-1.755,1.88,.075,.10,IRON)
    room.box(2.03,2.80,-1.724,1.76,.025,.032,(92,41,10,205))
    for x in (1.18,2.03,2.88):
        room.box(x,2.58,-1.72,.052,.482,.024,IRON)
    # A closed rear and ceiling. The original aperture and scale route
    # remain free between x=1.27 and 2.80.
    room.box((LEFT+RIGHT)/2,-.025,1.02,RIGHT-LEFT,.06,6.0,(78,73,68,0))
    room.box((LEFT+RIGHT)/2,3.72,-.59,RIGHT-LEFT-.16,.10,2.98,WARM)
    for x,X in rows:
        p,q=skin(x,EAVE+pi/2),skin(X,EAVE+pi/2)
        a=(x,p[1]-.18,-2.10);b=(X,q[1]-.18,-2.10)
        face.quad([p,q,b,a],IVORY,(0,1,0))
        room.quad([a,b,(X,0,-2.1),(x,0,-2.1)],IVORY,(0,0,-1))
        room.quad([(x,3.67,-1.82),(X,3.67,-1.82),(X,0,-1.82),(x,0,-1.82)],WARM,(0,0,1))
    for x,side in ((LEFT,-1),(RIGHT,1)):
        y=spring(x)
        ts=seq(.005,y,6)[:-1]+seq(y,EAVE,turn)+seq(EAVE,EAVE+pi/2,turn)[1:]
        if x==LEFT:ts=sorted(set(ts+[.38,2.84]))
        for t,T in zip(ts,ts[1:]):
            a,b=skin(x,t),skin(x,T)
            def back(p):
                return (x,p[1]-.18*max(0,(p[1]-EAVE)/(height(x)-EAVE)),-2.10)
            if x==LEFT and t>=.38 and T<=2.84:
                face.quad([a,b,(x,T,1.74),(x,t,1.74)],IVORY,(side,0,0))
                face.quad([(x,t,-1.68),(x,T,-1.68),back(b),back(a)],IVORY,(side,0,0))
            else:
                face.quad([a,b,back(b),back(a)],IVORY,(side,0,0))

    # The full CU-W01 plate shows a lower glazed continuation on the tree
    # side. Turn the case heads around the end within the usable apron.
    ends=(-1.68,-.59,.54,1.74)
    for z,Z in zip(ends,ends[1:]):
        x=LEFT+.078
        glass.pane([(x,.38,z),(x,.38,Z),(x,2.84,Z),(x,2.84,z)],CLEAR,(-1,0,0))
    for z in ends:room.box(LEFT+.064,1.61,z,.146,2.51,.068,ZINC)
    for y in (.38,2.84):room.box(LEFT+.084,y,.03,.18,.086,3.48,IRON)
    room.box(LEFT+.15,1.98,1.78,.29,1.96,.12,WARM)
    room.box(LEFT+.15,1.98,-1.74,.29,1.96,.12,WARM)
    # Treated as a closed return. The shop-front clearances are independent
    # of this blind opening on the other side of the last display case.
    room.box(LEFT+.28,1.62,.03,.06,2.57,3.49,(55,51,43,0))
    for y in (.55,1.22,1.89,2.54):
        room.box(LEFT+.165,y,.03,.17,.048,3.38,ZINC)
        if level!=2 and y<2.5:room.box(LEFT+.16,y+.043,.03,.048,.023,3.25,(100,53,23,95))
    canopy=seq(0,pi/2,8 if level!=2 else 4)
    def curve(t,z):
        return (LEFT+.012-.45*sin(t),2.94+.41*cos(t),z)
    for a,b in zip(canopy,canopy[1:]):
        face.quad([curve(a,-1.95),curve(b,-1.95),curve(b,2.0),curve(a,2.0)],IVORY,(-1,1,0))
        for z,side in ((-1.95,-1),(2.0,1)):
            face.quad([curve(a,z),curve(b,z),(curve(b,z)[0],2.90,z),(curve(a,z)[0],2.90,z)],IVORY,(0,0,side))
    room.box(LEFT-.213,2.91,.025,.451,.062,3.95,WARM)
    # Two closed delivery leaves on the rear aisle. Neither the loading
    # approach nor the street glazing depends on these exterior details.
    for x in (1.625,2.445):
        room.box(x,1.19,-2.118,.804,2.38,.045,ZINC)
        room.box(x,1.24,-2.151,.742,2.18,.035,IVORY)
        room.box(x,1.75,-2.177,.61,.66,.052,IRON)
        glass.pane([(x-.30,1.43,-2.207),(x+.30,1.43,-2.207),
                    (x+.30,2.07,-2.207),(x-.30,2.07,-2.207)],CLEAR,(0,0,-1))
        if level==0:
            room.box(x+(.30 if x<2 else -.30),1.05,-2.20,.047,.42,.098,ZINC)
    room.box(2.035,2.47,-2.185,1.92,.15,.18,ZINC)
    room.box(2.035,2.437,-2.28,1.68,.041,.036,(104,32,10,155))
    if level!=2:
        for x in (-8.24,-6.17,-3.67,-1.17,1.13,2.93,4.84,6.54):
            y=height(x)-.18
            room.box(x,y*.5,-2.105,.019,y,.016,ZINC)
        for y in (1.55,2.89,3.95):
            for x,X in ((LEFT,1.13),(2.93,RIGHT)):
                room.box((x+X)*.5,y,-2.104,X-x,.019,.017,ZINC)
    room.box((LEFT+RIGHT)*.5,.082,-2.126,RIGHT-LEFT,.164,.058,ZINC)

    # A recessed folding leaf and a second set of shop windows behind
    # the outer colonnade. The weigh counter remains accessible.
    posts=[-8.72,-8.33,-7.05,-5.52,-4.63,-3.90]
    header=[throat(x,0) for x in posts]
    for i,(x,X) in enumerate(zip(posts,posts[1:])):
        a,b=throat(x,0),throat(X,0)
        glass.pane([(x,.04,.76),(X,.04,.76),b,a],CLEAR,(0,0,1))
        room.box(X,b[1]*.5,.78,.054,b[1],.078,ZINC)
        room.box((x+X)*.5,.046,.76,X-x,.082,.084,ZINC,x_caps=(i==0,i==len(posts)-2))
        room.beam(a,b,.081,.12,IRON,header_caps(header,i))
    glass.pane([(-3.9,.04,.76),(-3.84,.04,1.33),(-3.84,2.28,1.33),(-3.9,2.28,.76)],CLEAR,(1,0,0))
    room.box(-3.84,1.14,1.33,.064,2.28,.067,ZINC)
    for y in (.04,2.28):
        room.beam((-3.90,y,.76),(-3.84,y,1.33),.075,.085,ZINC)
    for x,y,z,w in LAMPS:
        room.box(x,y+.072,z,w,.066,.16,ZINC)
        room.box(x,y+.027,z,w-.072,.046,.114,LIGHT)
        for u in (x-w*.39,x+w*.39):
            k=int(u>1)
            t=(z-throat(u,k)[2])/(vault(u,k,1)[2]-throat(u,k)[2])
            end=vault(u,k,t)[1]+.03
            assert end>y+.105, (u,end,y)
            room.box(u,(end+y+.10)*.5,z,.026,end-y-.10,.026,IRON)
    return face,room,glass

def export(directory):
    """Generate disposable native transfer streams outside Assets."""
    directory.mkdir(parents=True,exist_ok=True)
    for level in range(3):
        shell,room,glass=generate(level)
        offset=len(shell.vertices)
        shell.faces.extend(tuple(i+offset for i in f) for f in room.faces)
        shell.vertices.extend(room.vertices)
        for key,part in [('CourtArcade',shell),('CourtArcadeGlass',glass)]:
            for f in part.faces:
                a,b,c=(part.vertices[i] for i in f)
                area=cross(sub(b,a),sub(c,a))
                if dot(area,area)<=1.e-15 or dot(area,a[3:6])<=0:
                    raise ValueError((key,level,f,'winding or collapse'))
            name=f'{key}_LOD{level}'
            part.save(directory/(name+'.bin'))
            print(name,len(part.vertices),'vertices',len(part.faces),'triangles')

if __name__=='__main__':
    from pathlib import Path
    import sys
    export(Path(sys.argv[1]))
