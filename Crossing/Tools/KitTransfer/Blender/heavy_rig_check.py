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
assert draw.count('#include "WalkerPose.hlsl"')==5


def check_deck(roles, company, draw, shader, surface):
    """Catch channel swaps or a stale command pose on a later inspection draw."""
    key = '_RidgeDeckPose'
    assert f'Shader.PropertyToID("{key}")' in company
    assert re.search(key + r'\([^\n]+\)\s*=\s*\(0,0,0,0\)', draw), 'Missing procedural default'
    assert f'UNITY_DEFINE_INSTANCED_PROP(float4, {key})' in shader
    assert f'UNITY_ACCESS_INSTANCED_PROP(WalkerInstance, {key})' in shader
    assert 'new Vector4(1 - 2 * tilt.x * tilt.x, 2 * tilt.x * tilt.w, bounce, sway)' in roles
    assert 'bool shared = motionClass == 1;' in company and 'draw.matProps = shared ? previous?.Posed ?? data.Posed : previous?.Procedural ?? data.Procedural;' in company
    assert 'if (shared) data.Deck[n] = walker.Deck;' in company
    assert 'if (shared) properties.SetVectorArray(DeckPose,data.Deck);' in company
    assert all(part in shader for part in ('if (deck.x == 0)', 'float2 tilt = deck.xy;',
                                          'float bounce = deck.z;', 'float sway = deck.w;'))
    for vertex in (shader, surface, draw):
        assert 'PoseWalker(input.positionOS, input.normalOS, input.joint);' in vertex
    passes = re.findall(r'Name "([^"]+)".*?HLSLPROGRAM(.*?)ENDHLSL', draw, re.S)
    assert {'Walker','ShadowCaster','DepthOnly','DepthNormals','MotionVectors'} <= {name for name,_ in passes}
    for name, program in passes:
        assert '#pragma multi_compile_instancing' in program and '#include "WalkerPose.hlsl"' in program, name
    motion = dict(passes)['MotionVectors']
    for source in (motion,dict(passes)['ShadowCaster']):
        assert 'PoseWalker(input.positionOS, input.normalOS, input.joint);' in source
    for name in ('Gait','Deck','Support','Plant','Swing'):
        key = '_RidgeOld' + name
        assert f'Shader.PropertyToID("{key}")' in company
        assert f'UNITY_ACCESS_INSTANCED_PROP(WalkerHistory, {key})' in motion
        assert f'data.{name}[n] = old.{name};' in company, name
        assert f'props.SetVectorArray(Old{name},{name});' in company, name
    # The same preceding primary sample feeds both submissions. An invalid
    # match carries no motion or prior channels through a different slot.
    compact = re.sub(r'\s+', '', company)
    assert 'FrameCut(Matrix4x4pose)=>newFrame{Pose=pose,Gait=newVector4(0,0,0,-1)};' in compact
    assert 'boolvalid=continuous&&walker.Prior>=0&&before[walker.Prior].Hull==hull;' in compact
    assert 'returnvalid?before[walker.Prior]:Frame.Cut(walker.Pose);' in compact
    assert 'varold=Record(index,walker,hull,weight,pads,shared);' in compact
    assert 'data.Transforms[n].prevObjectToWorld=old.Pose;' in compact
    assert 'varold=MotionHistory.Frame.Cut(walker.Pose);if(primary&&history!=null)' in compact
    assert ('varbody=rows.Current[index].Body;intmotionClass=body.Policy.motion[level];'
            'old=history.Record(index,walker,body.Levels[level],') in compact
    # Current support is solved on the CPU for a ramp. Indirect rows
    # retain previous support and restore the clock only for valid history.
    assert ('walker.Deck,walker.Plane,walker.Flight,old.Pose,old.Gait,old.Deck,old.Plant,'
            'old.Swing,old.Support,walker.Interpolation,cached,sameSlot,outreused);') in compact
    previous = re.sub(r'\s+', '', motion)
    assert ('if(gait.w>=0){#ifdefined(CROSSING_WALKER_INDIRECT)gait.w=_RidgeWalkerPreviousTime;'
            'PoseWalkerAt(previous,normal,input.joint,gait,row.PreviousDeck,row.PreviousSupport,'
            'row.PreviousPlant,row.PreviousSwing);') in previous
    assert 'mul(float3x4(row.PreviousX,row.PreviousY,row.PreviousZ),float4(previous,1))' in previous
    assert 'output.previousCS = output.currentCS;' in motion and 'if (gait.w >= 0)' in motion
    assert 'PoseWalkerAt(previous,normal,input.joint,gait,' in motion
    assert 'mul(_PrevViewProjMatrix, mul(UNITY_PREV_MATRIX_M,float4(previous,1)))' in motion
    assert 'CalcNdcMotionVectorFromCsPositions(input.currentCS,input.previousCS)' in motion


check_deck(roles, (root/'Crossing/Assets/Client/RidgeCompany.cs').read_text(), draw, shader,
           (walk/'Resources/WalkerSurface.hlsl').read_text())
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
