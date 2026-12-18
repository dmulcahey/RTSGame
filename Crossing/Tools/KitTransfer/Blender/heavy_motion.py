"""Stage or collect an editor-only production shader probe in a disposable copy."""
import json
import sys
from pathlib import Path
from math import sin, cos, pi, hypot, dist
from heavy_rig_check import rest, solve, root

COMPUTE = """#pragma kernel CheckPose
#include "Assets/Walkers/Resources/WalkerPose.hlsl"
StructuredBuffer<float4> Points;
StructuredBuffer<float4> Joints;
RWStructuredBuffer<float4> Result;
[numthreads(1,1,1)]
void CheckPose(uint3 id : SV_DispatchThreadID)
{
    float3 p = Points[id.x].xyz;
    float3 n = float3(0,1,0);
    PoseWalker(p,n,Joints[id.x]);
    Result[id.x] = float4(p,1);
}
"""
EDITOR = """using System;
using UnityEditor;
using UnityEngine;

namespace Crossing.Editor {
    public static class AtlasMotion {
        [Serializable] public class Sample {
            public bool shore;
            public float stride, weight, seconds, serial;
            public Vector4[] points, joints;
            public Vector3[] expected;
        }
        [Serializable] public class Batch { public Sample[] samples; }
        public static void Verify() {
            if(!Application.isBatchMode || !SystemInfo.supportsComputeShaders)
                throw new InvalidOperationException("Requires graphics-enabled batch editor");
            var shader = AssetDatabase.LoadAssetAtPath<ComputeShader>("Assets/Editor/AtlasMotion.compute");
            int k = shader.FindKernel("CheckPose");
            var samples = JsonUtility.FromJson<Batch>(System.IO.File.ReadAllText("Assets/Editor/AtlasMotion.json")).samples;
            int tested=0;
            float peak=0, control=0, restored=0;
            foreach(bool fs in new[]{false,true}) {
                var paint=WalkerFactory.HeavyPaint(fs);
                try {
                    foreach(var key in new[]{"_HeavyLink","_HeavyFoot","_HeavySplay"})
                        shader.SetVector(key,paint.GetVector(key));
                    foreach(var s in samples) {
                        if(s.shore!=fs) continue;
                        int count=s.points.Length;
                        using var p=new ComputeBuffer(count,16);
                        using var j=new ComputeBuffer(count,16);
                        using var result=new ComputeBuffer(count,16);
                        p.SetData(s.points);
                        j.SetData(s.joints);
                        shader.SetBuffer(k,"Points",p);
                        shader.SetBuffer(k,"Joints",j);
                        shader.SetBuffer(k,"Result",result);
                        shader.SetFloat("_Stride",s.stride);
                        shader.SetFloat("_Motion",s.weight);
                        shader.SetFloat("_FieldTime",s.seconds);
                        shader.SetFloat("_UnitSerial",s.serial);
                        var baseline=new Vector4[count];
                        for(int pass=0;pass<3;pass++) {
                            var foot=paint.GetVector("_HeavyFoot");
                            if(pass==1)foot.z*=1.5f;
                            shader.SetVector("_HeavyFoot",foot);
                            shader.Dispatch(k,count,1,1);
                            var values=new Vector4[count];
                            result.GetData(values);
                            for(int i=0;i<count;i++) {
                                float e=Vector3.Distance(s.expected[i],values[i]);
                                if(!float.IsFinite(e) || values[i].w!=1) throw new Exception("Invalid readback");
                                if(pass==1) control=Mathf.Max(control,e);
                                else if(pass==2) restored=Mathf.Max(restored,Vector4.Distance(baseline[i],values[i]));
                                else {
                                    if(e>peak && e>.0001f) Debug.Log($"POSE DIFF {fs} {s.stride} joint={s.joints[i]} p={s.points[i]:F6} expected={s.expected[i]:F6} actual={values[i]:F6}");
                                    baseline[i]=values[i]; peak=Mathf.Max(peak,e); tested++;
                                }
                            }
                        }
                    }
                } finally { UnityEngine.Object.DestroyImmediate(paint); }
            }
            Debug.Log($"ATLAS MOTION samples={tested} peakMetres={peak:R} wrongCycleMetres={control:R} restorationMetres={restored:R}");
            if(tested==0 || peak>.0001f || control<.01f || restored>.000001f) throw new Exception("Invalid production pose comparison");
        }
    }
}
"""


def expected(shore, f, s, t, weight, serial, seconds):
    """Rigid-link point probes in Unity axes, including points off each hinge."""
    seed = (serial*.618034) % 1
    cycle = (t/.40+seed) % 1
    phase = (cycle+(.5 if f*s<0 else 0)) % 1
    h,k,a = rest(shore,f,s)
    idle = sin(1.69*seconds+2*pi*seed)
    H,K,A,_ = solve(shore,f,s,.40,phase,weight,idle)
    for kind,p,q in [(0,h,H),(2,h,H),(2,k,K),(3,k,K),(4,a,A),(5,a,A)]:
        yield kind,p,q
    # A perpendicular offset checks yaw and sign independently of hinge centres.
    def offset(p,h,a):
        x,z = a[0]-h[0],a[2]-h[2]
        scale = .035/hypot(x,z)
        return p[0]+z*scale,p[1],p[2]-x*scale
    for kind,p,q in [(2,h,H),(3,k,K),(5,a,A)]:
        yield kind,offset(p,h,a),offset(q,H,A)
    swing = max(0,2*phase-1)
    angle = .32*(.48-swing)*weight*(4*swing*(1-swing))**2
    yield 4,(a[0],a[1],a[2]+.1),(A[0],A[1]-.1*sin(angle),A[2]+.1*cos(angle))



def vec(*v):
    return dict(zip('xyzw',v))


def samples():
    for shore in (False,True):
        for t,w,serial,seconds in [(0,0,0,0),(.03,.4,1,.5),(.12,1,0,.8),
                                  (.20,1,2,1),(.29,1,0,1.2),(.36,.6,1,1.4),
                                  (.39,0,2,2),(.22,1,0,3),(.11,1,0,4)]:
            rows = [(vec(*p,1),vec(kind,f,s,lod),vec(*(p if lod==2 else q)))
                    for f in (-1,1) for s in (-1,1)
                    for kind,p,q in expected(shore,f,s,t,w,serial,seconds)
                    for lod in (-1,-2,2)]
            points,joints,result = zip(*rows)
            yield dict(shore=shore,stride=t,weight=w,serial=serial,seconds=seconds,
                       points=points,joints=joints,expected=result)


def main():
    action, project, archive = sys.argv[1:]
    project = Path(project).resolve()
    if project.name!='Crossing' or project==root/'Crossing' or not (project/'ProjectSettings').is_dir():
        raise ValueError("Use a disposable Unity project")
    folder = project/'Assets/Editor'
    files = {'cs':EDITOR,'compute':COMPUTE,'json':json.dumps(dict(samples=list(samples())))}
    if action=='stage':
        for ext in files:
            if (folder/('AtlasMotion.'+ext)).exists():
                raise FileExistsError(ext)
        for ext,body in files.items():
            (folder/('AtlasMotion.'+ext)).write_text(body)
    elif action=='collect':
        archive = Path(archive).resolve()
        if project in archive.parents or archive==project:
            raise ValueError('Keep the probe outside the player')
        for ext,body in files.items():
            if (folder/('AtlasMotion.'+ext)).read_text()!=body:
                raise ValueError('Probe changed, preserve files for review')
        archive.mkdir(parents=True,exist_ok=False)
        for ext in files:
            for suffix in ('','.meta'):
                path=folder/('AtlasMotion.'+ext+suffix)
                if path.exists():
                    path.rename(archive/path.name)
    else:
        raise ValueError('Expected stage or collect')


if __name__=='__main__':
    main()
