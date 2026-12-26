"""Check the CPU and vertex contracts for the indirect walker before a player build."""
from pathlib import Path
import re
import unittest


ASSETS = Path(__file__).resolve().parents[1] / 'Assets'
WALKERS = ASSETS / 'Walkers/Resources'
SOURCES = {'binding': ASSETS / 'Client/RidgeMetalPose.cs', 'pose': WALKERS / 'WalkerPose.hlsl',
           'compute': ASSETS / 'Resources/RidgeWalkerVisibility.compute',
           'dispatch': ASSETS / 'Client/RidgeWalkerCompute.cs', 'draws': ASSETS / 'Client/RidgeMetalWalkers.cs',
           'company': ASSETS / 'Client/RidgeCompany.cs', 'field': ASSETS / 'Client/RidgeField.cs',
           'history': ASSETS / 'Client/RidgeMetalHistory.cs', 'trays': ASSETS / 'Client/RidgeCollectors.cs',
           'surface': WALKERS / 'WalkerSurface.hlsl', 'shader': WALKERS / 'CrossingWalker.shader'}


def check(binding, pose, surface, shader, compute, dispatch, draws, company, field, history, trays):
    def compact(source):
        return re.sub(r'\s+', '', re.sub(r'//[^\n]*|/\*.*?\*/', '', source, flags=re.S))

    def require(source, *expressions):
        source = compact(source)
        for expression in expressions:
            if compact(expression) not in source:
                raise ValueError('Missing walker binding ' + expression)

    def layout(source, struct, vector):
        body = source.split('struct ' + struct, 1)[-1].split('{', 1)[-1].split('}', 1)[0]
        return [name for fields in re.findall(r'\b' + vector + r'\s+([\w, ]+);', body)
                for name in fields.replace(' ', '').split(',')]

    fields = layout(binding, 'RidgeMetalPose', 'Vector4')
    if not fields or 'Support' in fields or fields != layout(pose, 'RidgeWalkerRow', 'float4'):
        raise ValueError('Mismatched walker buffer layout')
    require(binding, '[StructLayout(LayoutKind.Sequential)]', f'Bytes={len(fields)}*4*sizeof(float)',
            'State=new Vector4(stride,weight,loss,serial)', 'Matrix4x4.Inverse3DAffine(pose,ref inverse)',
            'bool valid=previousGait.w>=0', 'PreviousGait=valid ? new Vector4(previousGait.x,previousGait.y,previousGait.z,0) : new Vector4(0,0,0,-1)')
    for i, axis in enumerate('XYZ'):
        require(binding, f'World{axis}=pose.GetRow({i})', f'Normal{axis}=inverse.GetRow({i})',
                f'Previous{axis}=valid ? previousPose.GetRow({i}) : default')
    for name in ('Deck', 'Plant', 'Swing'):
        require(binding, f'{name}={name.lower()};', f'Previous{name}=valid ? previous{name} : default;')
    require(binding, 'PreviousSupport=valid ? previousSupport : default;')

    require(field, 'interpolation:pose.Interpolation')
    require(company, 'Interpolation=interpolation',
            'walker.Deck,walker.Plane,walker.Flight,old.Pose,old.Gait,old.Deck,old.Plant,old.Swing,old.Support,walker.Interpolation',
            'if (item.direct?.Near(local,item.deployed) == true || item.reflection?.Near(local,item.deployed) == true) return false;',
            'data.Support[n] = support ? company.Contact(walker,hull,mirror) : default;',
            'vectors.Record(previous!,i,n,walker,hull,data.Motion[n],data.Support[n],shared)')
    # The inspection callback only observes properties. Check both transform
    # owners and the real Unity call, including the no-motion busy fallback.
    require(company, 'if (vectors != null) { vectors.Record(',
            'else data.Poses[n] = walker.Pose;', 'data.Transforms[n].objectToWorld = walker.Pose;',
            'data.Transforms[n].prevObjectToWorld = old.Pose;',
            'if (vectors != null) Graphics.RenderMeshInstanced(draw,hull,0,vectors.Transforms,n);'
            'else Graphics.RenderMeshInstanced(draw,hull,0,poses,n);')
    require(binding, 'NormalX.w=interpolation.To.x', 'NormalZ.w=interpolation.To.y',
            'NormalY.w=interpolation.Fraction', 'WorldX.w=interpolation.From.x', 'WorldZ.w=interpolation.From.y',
            'positions=RidgeWalkerCompute.PositionBase(visible.count,count)')
    require(draws, 'compute.Dispatch(projection,body,side,reflection,inputBuffer,poseBuffer,indices,args,count,first)',
            'RidgeMetalMaterials.Bind(props,poseBuffer,indices,command * count,body.Policy.motion[level],count,company.main.PreviousTime)')
    require(dispatch, 'Scalar("_Scratch",visible.count-ScratchCount(capacity))',
            'Scalar("_Positions",PositionBase(visible.count,capacity))',
            'shader.SetBuffer(classify,"_RidgeWalkerPoses",poses)', 'shader.SetBuffer(classify,"_Visible",visible)')
    require(compute, '#define CROSSING_WALKER_COMPUTE', '#include "../Walkers/Resources/WalkerPose.hlsl"',
            'if (_First == 0) { RidgeWalkerRow pose = _RidgeWalkerPoses[id.x];',
            'float2 start=float2(pose.WorldX.w,pose.WorldZ.w)', 'float2 end=float2(pose.NormalX.w,pose.NormalZ.w)',
            'precise float2 stepXZ=(end-start)*pose.NormalY.w', 'precise float2 sampled=start+stepXZ',
            'uint position=_Positions+2*id.x', '_Visible[position]=asuint(sampled.x)',
            '_Visible[position+1]=asuint(sampled.y)')
    for kind in ('Pose', 'Sweep'):
        require(compute, f'#pragma kernel Patch{kind}s', f'void Patch{kind}s(uint3 id : SV_DispatchThreadID) {{'
                'if (id.x >= _PatchCount) return; uint slot = _PatchSlots[id.x];'
                f'if (slot < _Capacity) _{kind}Page[slot] = _{kind}Changes[id.x]; }}')
    require(dispatch, 'shader.SetBuffer(kernel,"_PatchSlots",slots)',
            'shader.SetBuffer(kernel,pose ? "_PoseChanges" : "_SweepChanges",changes)',
            'shader.SetBuffer(kernel,pose ? "_PosePage" : "_SweepPage",destination)',
            'shader.Dispatch(kernel,Groups(count),1,1)')
    keyword = 'CROSSING_WALKER_INDIRECT'
    require(binding, f'Keyword="{keyword}"', 'material.EnableKeyword(Keyword)')
    for name, value, kind in [('Poses', 'poses', 'Buffer'), ('Visible', 'visible', 'Buffer'),
                               ('First', 'offset', 'Integer'), ('Positions', 'positions', 'Integer'),
                               ('MotionClass', 'motionClass', 'Integer')]:
        prop = '_RidgeWalker' + name
        require(binding, f'{name}=Shader.PropertyToID("{prop}")', f'block.Set{kind}({name},{value})')
        require(pose, prop)
    require(pose, 'StructuredBuffer<RidgeWalkerRow> _RidgeWalkerPoses;', 'StructuredBuffer<uint> _RidgeWalkerVisible;',
            'uint instanceID : SV_InstanceID;', 'ridgeWalkerSlot=_RidgeWalkerVisible[_RidgeWalkerFirst+instance];',
            'return _RidgeWalkerPoses[ridgeWalkerSlot].State.w;', 'return _RidgeWalkerPoses[ridgeWalkerSlot].State.z;',
            'uint position=_RidgeWalkerPositions+2*ridgeWalkerSlot;'
            'row.WorldX.w=asfloat(_RidgeWalkerVisible[position]);'
            'row.WorldZ.w=asfloat(_RidgeWalkerVisible[position+1]);'
            'return mul(float3x4(row.WorldX,row.WorldY,row.WorldZ),float4(local,1))',
            'mul(local,float3x3(row.NormalX.xyz,row.NormalY.xyz,row.NormalZ.xyz))',
            '_RidgeWalkerMotionClass==2 ? 0 : row.State.y', '_RidgeWalkerMotionClass==1 ? row.Deck : 0',
            'float4(row.State.x,weight,row.State.z,_FieldTime)', 'PoseWalkerAt(p,n,joint,gait,deck,0,row.Plant,row.Swing)')
    require(surface, 'input.joint.w>1.5 ? 0 : WalkerSerial()', 'input.joint.x==0 ? WalkerLoss() : 0')

    passes = dict(re.findall(r'Name "([^"]+)".*?HLSLPROGRAM(.*?)ENDHLSL', shader, re.S))
    for name, vertex in [('Walker', 'WalkerForward'), ('DepthOnly', 'DepthVertex'), ('DepthNormals', 'DepthVertex'),
                         ('ShadowCaster', 'WalkerShadow'), ('MotionVectors', 'WalkerMotion')]:
        program = passes.get(name, '')
        require(program, '#pragma vertex ' + vertex, '#pragma multi_compile_instancing', '#include "WalkerPose.hlsl"',
                '#pragma multi_compile_local_vertex _ ' + keyword, '#pragma target 4.5 ' + keyword)
        source = {'WalkerForward': surface, 'DepthVertex': pose}.get(vertex, program)
        entry = source.split(vertex + '(WalkerVertex input)', 1)[-1].split('\n}', 1)[0]
        require(entry, 'SetupWalker(input);', 'PoseWalker(input.positionOS,input.normalOS,input.joint);',
                'WalkerWorld(input.positionOS)')
        if vertex != 'WalkerMotion':
            require(entry, 'WalkerNormal(input.normalOS)')
    # Both draw streams run before the render-time reset. Catch a detached
    # clock or omitted lens gate cheaply here. RidgeCompanyTests and
    # RidgeMetalWalkersTests inspect the actual bound CPU and Metal poses.
    require(history, 'state.Cut=checked(state.Cut+1)', 'cut=Lenses.TryGetValue(camera,out var state) ? state.Cut : 0',
            'ReferenceEquals(lens,prior.lens) && ReferenceEquals(surface,prior.surface) && size==prior.size && cut==prior.cut',
            'continuous=next.Same(target) &&', 'frame.Follows(sample)', '&& data.resetHistory)',
            'Seconds => sample.Seconds', 'sample=frame;')
    require(company, 'RidgeMetalHistory.MotionFrames frames',
            'float time=frames.Seconds; continuous=frames.Advance(camera,displayFrame,sample);',
            'PreviousTime = continuous ? time : 0;', 'Gait=new Vector4(walker.Stride,weight,walker.Loss,frames.Seconds)')
    require(trays, 'RidgeMetalHistory.MotionFrames history', 'return history.Advance(lens,current,frame);',
            'continuous=vectors && Advance(lens,frame);')
    require(binding, 'PreviousTime=Shader.PropertyToID("_RidgeWalkerPreviousTime")',
            'block.SetFloat(PreviousTime,previousTime)')
    require(passes['MotionVectors'], 'float4 gait=row.PreviousGait;', 'output.previousCS=output.currentCS;',
            'if(gait.w>=0){ #if defined(CROSSING_WALKER_INDIRECT) gait.w=_RidgeWalkerPreviousTime; '
            'PoseWalkerAt(previous,normal,input.joint,gait,row.PreviousDeck,row.PreviousSupport,'
            'row.PreviousPlant,row.PreviousSwing);', 'float3x4(row.PreviousX,row.PreviousY,row.PreviousZ)',
            'mul(_PrevViewProjMatrix,float4(oldWorld,1))')


class WalkerIndirect(unittest.TestCase):
    def setUp(self):
        self.files = {key: path.read_text() for key, path in SOURCES.items()}

    def test_published_channels(self):
        check(**self.files)

    def test_reject_matching_stale_layout(self):
        stale = self.files.copy()
        for key in ('binding', 'pose'):
            self.assertIn('Plant, Swing;', stale[key])
            stale[key] = stale[key].replace('Plant, Swing;', 'Plant, Swing, Support;', 1)
        stale['binding'] = stale['binding'].replace('Bytes=18*4', 'Bytes=19*4')
        with self.assertRaisesRegex(ValueError, 'layout'):
            check(**stale)

    def test_reject_misbound_pass_or_actor(self):
        for source, before, after in (
                ('pose', 'WorldX, WorldY', 'WorldY, WorldX'),
                ('binding', 'stride,weight,loss,serial', 'stride,weight,serial,loss'),
                ('binding', 'valid ? previousDeck : default', 'previousDeck'),
                ('shader', 'gait.w = _RidgeWalkerPreviousTime;', 'gait.w = _FieldTime;'),
                ('draws', 'count,company.main.PreviousTime', 'count,0'),
                ('company', 'frames.Advance(camera,displayFrame,sample)', 'true'),
                ('company', 'continuous ? time : 0', 'frames.Seconds'),
                ('trays', 'history.Advance(lens,current,frame)', 'true'),
                ('history', 'ReferenceEquals(surface,prior.surface)', 'true'),
                ('history', 'cut==prior.cut', 'true'),
                ('history', '&& data.resetHistory', '&& false'),
                ('binding', 'valid ? previousSupport : default', 'default'),
                ('company', 'old.Swing,old.Support', 'old.Swing,default'),
                ('company', 'item.reflection?.Near(local,item.deployed) == true', 'false'),
                ('company', 'else data.Poses[n] = walker.Pose;', 'data.Poses[n] = walker.Pose;'),
                ('company', 'objectToWorld = walker.Pose;', 'objectToWorld = old.Pose;'),
                ('company', '0,vectors.Transforms,n', '0,poses,n'),
                ('pose', 'deck,0,row.Plant', 'deck,row.PreviousSupport,row.Plant'),
                ('shader', 'row.PreviousDeck,row.PreviousSupport', 'row.PreviousDeck,0'),
                ('binding', 'SetBuffer(Visible,visible)', 'SetBuffer(Visible,poses)'),
                ('field', 'interpolation:pose.Interpolation', 'interpolation:default'),
                ('company', 'old.Support,walker.Interpolation', 'old.Support,default'),
                ('binding', 'NormalY.w=interpolation.Fraction', 'NormalY.z=interpolation.Fraction'),
                ('binding', 'SetInteger(Positions,positions)', 'SetInteger(Positions,offset)'),
                ('draws', 'inputBuffer,poseBuffer,indices', 'inputBuffer,inputBuffer,indices'),
                ('dispatch', 'PositionBase(visible.count,capacity)', '0'),
                ('compute', '_First == 0', '_First > 0'),
                ('compute', '_PosePage[slot]', '_PosePage[id.x]'),
                ('compute', '_SweepChanges[id.x]', '_SweepChanges[slot]'),
                ('compute', 'id.x >= _PatchCount', 'id.x > _PatchCount'),
                ('dispatch', '"_PatchSlots",slots', '"_PatchSlots",changes'),
                ('compute', 'pose.NormalY.w', '0'),
                ('compute', 'asuint(sampled.y)', 'asuint(start.y)'),
                ('pose', '2 * ridgeWalkerSlot', '2 * instance'),
                ('pose', 'asfloat(_RidgeWalkerVisible[position + 1])', 'row.WorldZ.w'),
                ('pose', '_RidgeWalkerVisible[_RidgeWalkerFirst + instance]', 'instance'),
                ('pose', 'row.NormalX.xyz', 'row.WorldX.xyz'),
                ('shader', '#pragma multi_compile_local_vertex _ CROSSING_WALKER_INDIRECT', ''),
                ('shader', 'row.PreviousPlant,row.PreviousSwing', 'row.PreviousSwing,row.PreviousPlant'),
                ('surface', 'SetupWalker(input);', '')):
            with self.subTest(source=source, corruption=before):
                self.assertIn(before, self.files[source])
                with self.assertRaises(ValueError):
                    check(**(self.files | {source: self.files[source].replace(before, after, 1)}))


if __name__ == '__main__':
    unittest.main()
