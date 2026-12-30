"""Independent reach and contact sweep for the Heavy pivots. Coordinates X,Y up,Z forward."""
from math import atan2, cos, degrees, dist, hypot, pi, sin, sqrt
from pathlib import Path
import re


def require(condition, message):
    # These checks must also run when Python is started with -O.
    if not condition:
        raise AssertionError(message)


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
    require(abs(dist(H,K)-U)<1e-9 and abs(dist(K,A)-B)<1e-9, 'Heavy link length mismatch')
    if w==0 and idle==0:
        require(dist(K,k)<1e-9, 'Heavy knee differs at rest')
    if phase<=.5 and w==1:
        require(abs(A[2]+phase*cycle-a[2]-.25*cycle)<1e-9 and A[1]==a[1],
                'Heavy planted ankle path mismatch')
    floor=A[1]-a[1]*cos(theta)-.225*abs(sin(theta))
    return H,K,A,dict(extension=extend,kneeY=K[1],kneeX=abs(K[0]),kneeZ=abs(K[2]),yaw=yaw,footFloor=floor,hipKneeY=H[1]-K[1])


# Compare bound material constants against the independently checked plate pivots.
root=Path(__file__).resolve().parents[4]
walk=root/'Crossing/Assets/Walkers'
cs=(walk/'WalkerFactory.cs').read_text()
shader=(walk/'Resources/WalkerPose.hlsl').read_text()
draw=(walk/'Resources/CrossingWalker.shader').read_text()
roles=(root/'Crossing/Assets/Client/RidgeRoles.cs').read_text()
require('.017f + .0047f * Mathf.Sin(2 * phase)' in roles, 'CPU signed pitch mismatch')
require('.017 + .0047 * sin(2.0 * strideAngle)' in shader, 'GPU signed pitch mismatch')
require('public const float HeavyCycle = .40f;' in cs, 'Heavy cycle mismatch')
require('new Vector4(ankle.x, ankle.y, HeavyCycle, .050f)' in cs, 'Heavy foot vector mismatch')
require('new Vector4(hip.x, hip.y, knee.x, knee.y)' in cs, 'Heavy link vector mismatch')
for name in ('_HeavyLink','_HeavyFoot','_HeavySplay'):
    require(all(name in file for file in (cs,shader,draw)), f'Missing Heavy vector {name}')
require(shader.count('PoseWalker(input.positionOS, input.normalOS, input.joint);')==1,
        'Heavy vertex pose call mismatch')
require(draw.count('#include "WalkerPose.hlsl"')==5, 'Heavy pose shader include count mismatch')


def check_deck(roles, company, draw, shader, surface):
    """Catch channel swaps or a stale command pose on a later inspection draw."""
    key = '_RidgeDeckPose'
    require(f'Shader.PropertyToID("{key}")' in company, 'CPU deck pose property mismatch')
    require(re.search(key + r'\([^\n]+\)\s*=\s*\(0,0,0,0\)', draw), 'Missing procedural default')
    require(f'UNITY_DEFINE_INSTANCED_PROP(float4, {key})' in shader, 'Missing deck pose instance property')
    require(f'UNITY_ACCESS_INSTANCED_PROP(WalkerInstance, {key})' in shader, 'Missing deck pose read')
    require('new Vector4(1 - 2 * tilt.x * tilt.x, 2 * tilt.x * tilt.w, bounce, sway)' in roles,
            'CPU deck pose channel mismatch')
    require('bool shared = motionClass == 1;' in company and
            'draw.matProps = shared ? previous?.Posed ?? data.Posed : previous?.Procedural ?? data.Procedural;' in company,
            'Posed and procedural deck properties are not selected by motion class')
    require('if (shared) data.Deck[n] = walker.Deck;' in company, 'Missing current deck sample')
    require('if (shared) properties.SetVectorArray(DeckPose,data.Deck);' in company, 'Missing current deck upload')
    require(all(part in shader for part in ('if (deck.x == 0)', 'float2 tilt = deck.xy;',
                                           'float bounce = deck.z;', 'float sway = deck.w;')),
            'GPU deck pose channel mismatch')
    for vertex in (shader, surface, draw):
        require('PoseWalker(input.positionOS, input.normalOS, input.joint);' in vertex, 'Missing deck vertex pose')
    passes = re.findall(r'Name "([^"]+)".*?HLSLPROGRAM(.*?)ENDHLSL', draw, re.S)
    require({'Walker','ShadowCaster','DepthOnly','DepthNormals','MotionVectors'} <= {name for name,_ in passes},
            'Missing Heavy shader pass')
    for name, program in passes:
        require('#pragma multi_compile_instancing' in program and '#include "WalkerPose.hlsl"' in program,
                f'Missing instanced pose in {name} pass')
    pass_sources = dict(passes)
    motion = pass_sources['MotionVectors']
    for name in ('MotionVectors', 'ShadowCaster'):
        require('PoseWalker(input.positionOS, input.normalOS, input.joint);' in pass_sources[name],
                f'Missing current pose in {name} pass')
    for name in ('Gait','Deck','Support','Plant','Swing'):
        key = '_RidgeOld' + name
        require(f'Shader.PropertyToID("{key}")' in company, f'Missing history property {key}')
        require(f'UNITY_ACCESS_INSTANCED_PROP(WalkerHistory, {key})' in motion, f'Missing history read {key}')
        require(f'data.{name}[n] = old.{name};' in company, f'Missing previous {name} sample')
        require(f'props.SetVectorArray(Old{name},{name});' in company, f'Missing previous {name} upload')
    # The same preceding primary sample feeds both submissions. An invalid
    # match carries no motion or prior channels through a different slot.
    compact = re.sub(r'\s+', '', company)
    require('FrameCut(Matrix4x4pose)=>newFrame{Pose=pose,Gait=newVector4(0,0,0,-1)};' in compact,
            'Motion history reset must mark the previous sample invalid')
    require('boolvalid=continuous&&walker.Prior>=0&&before[walker.Prior].Hull==hull;' in compact,
            'Motion history must match the preceding continuous hull')
    require('returnvalid?before[walker.Prior]:Frame.Cut(walker.Pose);' in compact,
            'Motion history must cut when the preceding sample is invalid')
    require('varold=Record(index,walker,hull,weight,pads,shared);' in compact,
            'Missing preceding sample in direct submission')
    require('data.Transforms[n].prevObjectToWorld=old.Pose;' in compact,
            'Missing previous transform in direct submission')
    require('varold=MotionHistory.Frame.Cut(walker.Pose);if(primary&&history!=null)' in compact,
            'Indirect draw must use a cut outside the primary history view')
    require(('varbody=rows.Current[index].Body;intmotionClass=body.Policy.motion[level];'
             'old=history.Record(index,walker,body.Levels[level],') in compact,
            'Indirect draw must record the selected detail level')
    # Current support is solved on the CPU for a ramp. Indirect rows
    # retain previous support and restore the clock only for valid history.
    require(('walker.Deck,walker.Plane,walker.Flight,old.Pose,old.Gait,old.Deck,old.Plant,'
             'old.Swing,old.Support,walker.Interpolation,cached,sameSlot,outreused);') in compact,
            'Indirect row must retain previous deck and support channels')
    previous = re.sub(r'\s+', '', motion)
    require(('if(gait.w>=0){#ifdefined(CROSSING_WALKER_INDIRECT)gait.w=_RidgeWalkerPreviousTime;'
             'PoseWalkerAt(previous,normal,input.joint,gait,row.PreviousDeck,row.PreviousSupport,'
             'row.PreviousPlant,row.PreviousSwing);') in previous, 'Indirect previous pose or clock mismatch')
    require('mul(float3x4(row.PreviousX,row.PreviousY,row.PreviousZ),float4(previous,1))' in previous,
            'Indirect previous transform mismatch')
    require('output.previousCS = output.currentCS;' in motion and 'if (gait.w >= 0)' in motion,
            'Invalid history must use current clip space')
    require('PoseWalkerAt(previous,normal,input.joint,gait,' in motion, 'Missing previous vertex pose')
    require('mul(_PrevViewProjMatrix, mul(UNITY_PREV_MATRIX_M,float4(previous,1)))' in motion,
            'Direct previous projection mismatch')
    require('CalcNdcMotionVectorFromCsPositions(input.currentCS,input.previousCS)' in motion,
            'Missing motion vector from current and previous clip positions')


check_deck(roles, (root/'Crossing/Assets/Client/RidgeCompany.cs').read_text(), draw, shader,
           (walk/'Resources/WalkerSurface.hlsl').read_text())
require('Vector2 ankle = HeavyAnkle(farShore);' in cs, 'Heavy ankle material binding mismatch')
require('paint.SetVector("_HeavySplay", HeavySplay(farShore));' in cs, 'Heavy splay material binding mismatch')
ankle=cs.split('Vector2 HeavyAnkle(bool shore) =>',1)[1].split(';',1)[0]
splay=cs.split('Vector4 HeavySplay(bool shore) =>',1)[1].split(';',1)[0]
for shore in (False,True):
    chassis = 'FS' if shore else 'CU'

    def values(line,n):
        matches=re.findall(r'new Vector'+str(n)+r'\((.*?)\)',line)
        return [float(x.strip().rstrip('f')) for x in matches[0 if shore else 1].split(',')]
    links=[values(next(x for x in cs.splitlines() if 'Vector2 '+k+' = farShore' in x),2) for k in ('hip','knee')]
    links.append(values(ankle,2))
    lateral,front,rear,roll=values(splay,4)
    require(roll==.32, f'{chassis} Heavy roll mismatch')
    for fore in (-1,1):
        for side in (-1,1):
            hip=links[0][1]
            span=links[2][1]-hip
            predicted=[(side*(lateral+(front if fore>0 else rear)*(z-hip)/span),y,fore*z) for y,z in links]
            require(max(dist(a,b) for a,b in zip(predicted,rest(shore,fore,side)))<1e-8,
                    f'{chassis} material vectors disagree with signed pivots (fore={fore}, side={side})')

print('CPU deck and GPU chassis use the signed pitch tested by reach.py')
for chassis in ('CU', 'FS'):
    print(chassis, 'material vectors reproduce 12 signed centres')
