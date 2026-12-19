"""Independent reach and contact sweep for the Heavy pivots. Coordinates X,Y up,Z forward."""
from math import hypot, sin, cos, atan2, degrees, pi, dist, sqrt

def rest(shore,fore,side):
    if shore: xyz=((.424,.570,.334),(.475,.383,.589),(.500,.110,.714))
    else: xyz=tuple((.385+(.047*(z-.320)/.417 if fore<0 else 0),y,z) for y,z in ((.588,.320),(.350,.600),(.089,.737)))
    return tuple((x*side,y,z*fore) for x,y,z in xyz)

def solve(shore,fore,side,cycle,phase,w,idle,liftHeight=.050):
    h,k,a=rest(shore,fore,side)
    t=2*pi*(phase-(.5 if fore*side<0 else 0))
    pitch=(1-w)*.0028*idle+w*(.017+.0047*sin(2*t))
    bounce=(1-w)*.0017*idle+w*.0033*cos(2*t-.27)
    H=h[0]+.007*sin(t-.3)*w,.737+(h[1]-.737)*cos(pitch)-h[2]*sin(pitch)+bounce,h[2]*cos(pitch)+(h[1]-.737)*sin(pitch)
    swing=max(0,2*phase-1)
    lift=w*(4*swing*(1-swing))**2
    travel=cycle*(.25-phase+swing**2*(3-2*swing))
    A=a[0],a[1]+liftHeight*lift*(1.095-.19*swing),a[2]+w*travel
    theta=.32*(.48-swing)*lift
    U,L,D=dist(h,k),dist(k,a),dist(H,A)
    extend=max(0,D-dist(h,a))
    B=L+extend
    x,y,z=[b-a for a,b in zip(H,A)]
    r=hypot(x,z)
    along=(U**2+D**2-B**2)/(2*D)
    across=sqrt(U**2-along**2)
    distance=(along*r-across*y)/D
    K=H[0]+distance*x/r,H[1]+(along*y+across*r)/D,H[2]+distance*z/r
    yaw=degrees(atan2(x,fore*z)-atan2(a[0]-h[0],fore*(a[2]-h[2])))
    assert abs(dist(H,K)-U)<1e-9 and abs(dist(K,A)-B)<1e-9
    if w==0 and idle==0: assert dist(K,k)<1e-9
    if phase<=.5 and w==1: assert abs(A[2]+phase*cycle-a[2]-.25*cycle)<1e-9 and A[1]==a[1]
    floor=A[1]-a[1]*cos(theta)-.225*abs(sin(theta))
    return H,K,A,dict(extension=extend,kneeY=K[1],kneeX=abs(K[0]),kneeZ=abs(K[2]),yaw=yaw,footFloor=floor,hipKneeY=H[1]-K[1])


"""Compare bound material constants against the independently checked plate pivots."""
from pathlib import Path
import re

from math import dist
root=Path(__file__).resolve().parents[4]
walk=root/'Crossing/Assets/Walkers'
cs=(walk/'WalkerFactory.cs').read_text()
shader=(walk/'Resources/WalkerPose.hlsl').read_text()
draw=(walk/'Resources/CrossingWalker.shader').read_text()
roles=(root/'Crossing/Assets/Client/RidgeRoles.cs').read_text()
assert '.017f + .0047f * Mathf.Sin(2 * phase)' in roles
assert '.017 + .0047 * sin(2.0 * strideAngle)' in shader
print('CPU deck and GPU chassis use the signed pitch tested by reach.py')
assert 'public const float HeavyCycle = .40f;' in cs
assert 'new Vector4(ankle.x, ankle.y, HeavyCycle, .050f)' in cs
assert 'new Vector4(hip.x, hip.y, knee.x, knee.y)' in cs
for name in ('_HeavyLink','_HeavyFoot','_HeavySplay'):
    assert all(name in file for file in (cs,shader,draw))
assert shader.count('PoseWalker(input.positionOS, input.normalOS, input.joint);')==1
assert draw.count('#include "WalkerPose.hlsl"')==4
assert 'Vector2 ankle = HeavyAnkle(farShore);' in cs
assert 'paint.SetVector("_HeavySplay", HeavySplay(farShore));' in cs
ankle=cs.split('Vector2 HeavyAnkle(bool shore) =>',1)[1].split(';',1)[0]
splay=cs.split('Vector4 HeavySplay(bool shore) =>',1)[1].split(';',1)[0]
for shore in (False,True):
    def values(line,n):
        matches=re.findall(r'new Vector'+str(n)+r'\((.*?)\)',line)
        return [float(x.strip().rstrip('f')) for x in matches[0 if shore else 1].split(',')]
    links=[values(next(x for x in cs.splitlines() if 'Vector2 '+k+' = farShore' in x),2) for k in ('hip','knee')]
    links.append(values(ankle,2))
    lateral,front,rear,roll=values(splay,4)
    assert roll==.32
    for fore in (-1,1):
        for side in (-1,1):
            hip=links[0][1]
            span=links[2][1]-hip
            predicted=[(side*(lateral+(front if fore>0 else rear)*(z-hip)/span),y,fore*z) for y,z in links]
            assert max(dist(a,b) for a,b in zip(predicted,rest(shore,fore,side)))<1e-8
    print('FS' if shore else 'CU','material vectors reproduce 12 signed centres')
