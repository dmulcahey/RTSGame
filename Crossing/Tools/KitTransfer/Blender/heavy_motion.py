"""Stage or collect an editor-only production shader probe in an owned, sealed copy."""
import argparse
import gzip
import hashlib
import json
import os
import re
import sys
from pathlib import Path
from math import sin, cos, pi, hypot, dist, sqrt, isfinite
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
            public bool shore, captured;
            public Vector4 plane, swing;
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
            int tested=0, recorded=0;
            float peak=0, control=0, restored=0;
            foreach(bool fs in new[]{false,true}) {
                float badPlant=0, badSwing=0;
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
                        bool planted=Mathf.Abs(s.plane.w)>=1;
                        if(s.captured) recorded++;
                        // A/B/A for ordinary stride. A/B/A/C/A for planted
                        // movement, with one independently altered plane at a time.
                        for(int pass=0;pass<(planted?5:3);pass++) {
                            var foot=paint.GetVector("_HeavyFoot");
                            var support=s.plane;
                            var flight=s.swing;
                            if(pass==1) {
                                if(planted) support.z=0;
                                else foot.z*=1.5f;
                            }
                            if(pass==3) flight.x+=.05f;
                            // Compute dispatches share state. Bind the two zero
                            // defaults on ordinary and frozen controls as well.
                            shader.SetVector("_HeavyPlant",support);
                            shader.SetVector("_HeavySwing",flight);
                            shader.SetVector("_HeavyFoot",foot);
                            shader.Dispatch(k,count,1,1);
                            var values=new Vector4[count];
                            result.GetData(values);
                            for(int i=0;i<count;i++) {
                                float e=Vector3.Distance(s.expected[i],values[i]);
                                if(!float.IsFinite(e) || values[i].w!=1) throw new Exception("Invalid readback");
                                if(pass==1 && planted) badPlant=Mathf.Max(badPlant,e);
                                else if(pass==1) control=Mathf.Max(control,e);
                                else if(pass==3) badSwing=Mathf.Max(badSwing,e);
                                else if(pass>0) restored=Mathf.Max(restored,Vector4.Distance(baseline[i],values[i]));
                                else {
                                    if(e>peak && e>.0001f) Debug.Log($"POSE DIFF {fs} {s.stride} joint={s.joints[i]} p={s.points[i]:F6} expected={s.expected[i]:F6} actual={values[i]:F6}");
                                    baseline[i]=values[i]; peak=Mathf.Max(peak,e); tested++;
                                }
                            }
                        }
                    }
                    Debug.Log($"ATLAS PLANES shore={fs} wrongYawMetres={badPlant:R} wrongSwingMetres={badSwing:R}");
                    if(badPlant<.01f || badSwing<.01f)
                        throw new Exception("Contact controls did not detect both input errors");
                } finally {
                    shader.SetVector("_HeavyPlant",Vector4.zero);
                    shader.SetVector("_HeavySwing",Vector4.zero);
                    UnityEngine.Object.DestroyImmediate(paint);
                }
            }
            Debug.Log($"ATLAS MOTION samples={tested} capturedStates={recorded} peakMetres={peak:R} wrongCycleMetres={control:R} restorationMetres={restored:R}");
            if(tested==0 || peak>.0001f || control<.01f || restored>.000001f) throw new Exception("Invalid production pose comparison");
        }
    }
}
"""


ZERO = (0., 0., 0., 0.)


def planted(h, k, a, H, f, s, plane, swing):
    """Move the ankle in XZ. Intersect the link-length spheres in the leg plane."""
    support = f*s*plane[3] > 0
    dx, dz, sine, _ = plane if support else swing
    cosine = sqrt(1-sine*sine)
    lift = 0 if support else .05*(abs(plane[3])-1)
    A = (cosine*a[0]-sine*a[2]+dx, a[1]+lift, sine*a[0]+cosine*a[2]+dz)
    length = dist(H,A)
    upper = dist(h,k)
    piston = dist(k,a) + max(0, length-dist(h,a))
    along = (upper**2 + length**2 - piston**2)/(2*length)
    bend = sqrt(upper**2 - along**2)
    x,y,z = (v-u for u,v in zip(H,A))
    radius = hypot(x,z)
    reach = (along*radius-bend*y)/length
    K = (H[0]+reach*x/radius, H[1]+(along*y+bend*radius)/length, H[2]+reach*z/radius)
    toe = (A[0]-.1*sine, A[1], A[2]+.1*cosine)
    return K,A,toe


def expected(shore, f, s, t, weight, serial, seconds, plane=ZERO, swing=ZERO):
    """Rigid-link point probes in Unity axes, including points off each hinge."""
    seed = (serial*.618034) % 1
    cycle = (t/.40+seed) % 1
    phase = (cycle+(.5 if f*s<0 else 0)) % 1
    h,k,a = rest(shore,f,s)
    idle = sin(1.69*seconds+2*pi*seed)
    H,K,A,_ = solve(shore,f,s,.40,phase,weight,idle)
    if abs(plane[3]) >= 1:
        K,A,toe = planted(h,k,a,H,f,s,plane,swing)
    else:
        step = max(0,2*phase-1)
        angle = .32*(.48-step)*weight*(4*step*(1-step))**2
        toe = (A[0],A[1]-.1*sin(angle),A[2]+.1*cos(angle))
    for kind,p,q in [(0,h,H),(2,h,H),(2,k,K),(3,k,K),(4,a,A),(5,a,A)]:
        yield kind,p,q
    # A perpendicular offset checks yaw and sign independently of hinge centres.
    def offset(p,h,a):
        x,z = a[0]-h[0],a[2]-h[2]
        scale = .035/hypot(x,z)
        return p[0]+z*scale,p[1],p[2]-x*scale
    for kind,p,q in [(2,h,H),(3,k,K),(5,a,A)]:
        yield kind,offset(p,h,a),offset(q,H,A)
    yield 4,(a[0],a[1],a[2]+.1),toe


def vec(*v):
    return dict(zip('xyzw',v))


def captured(path):
    """Read direct instance inputs, or derive them from RidgeCompany actor logs."""
    with (gzip.open if path.suffix=='.gz' else open)(path,'rt') as stream:
        lines = [line.strip() for line in stream if line.startswith(
            ('ATLASPOSE ', 'EVERYMARCH ', 'EVERYFACE ', 'HEAVYGAIT ', 'FACEQA '))]
    if not lines:
        raise ValueError(f"No captured Heavy states in {path}")
    if any(line.startswith("ATLASPOSE ") for line in lines):
        lines = [line for line in lines if line.startswith("ATLASPOSE ")]
    elif any(line.startswith("EVERY") for line in lines):
        lines = [line for line in lines if line.startswith("EVERY")]
    for line in lines:
        try:
            tag, actor, text = line.split(maxsplit=2)
            fields = dict(re.findall(r'(\w+)=(\([^)]*\)|\S+)',text))
            if tag=="ATLASPOSE":
                shore = {"CU":False,"FS":True}[actor]
                stride,serial = float(fields["stride"]),int(fields["serial"])
            else:
                shore = {"charge0":True,"charge1":False}[actor]
                stride,serial = float(fields["travel"])/.75,int(fields["id"])-1
            weight,seconds = float(fields["weight"]),float(fields["clock"])
            plane,swing = (tuple(map(float,fields[name].strip("()").split(",")))
                           for name in ("plane","swing"))
            if (len(plane)!=4 or len(swing)!=4 or serial<0 or not 0<=weight<=1 or
                not all(map(isfinite,(stride,weight,seconds,*plane,*swing))) or
                max(abs(plane[2]),abs(swing[2]))>1 or
                not (1<=abs(plane[3])<=2 or plane==swing==ZERO)):
                raise ValueError("Invalid contact input")
        except (KeyError, ValueError) as error:
            raise ValueError(f"Invalid Heavy capture in {path}: {line}") from error
        yield shore,stride,weight,serial,seconds,plane,swing


def states():
    for shore in (False,True):
        for t,w,serial,seconds in [(0,0,0,0),(.03,.4,1,.5),(.12,1,0,.8),
                                  (.20,1,2,1),(.29,1,0,1.2),(.36,.6,1,1.4),
                                  (.39,0,2,2),(.22,1,0,3),(.11,1,0,4)]:
            yield shore,t,w,serial,seconds,ZERO,ZERO
        # Independent diagonals and opposite turn signs, including turning
        # at zero walking weight and settling without a return to neutral.
        yield shore,-.07,1,1,.25,(.012,-.03,.052,1.7),(-.01,.04,-.048,.08)
        yield shore,.13,0,2,.5,(0,0,-.09,-1.4),(.008,-.002,.078,.05)
        yield shore,.13,0,2,.9,(0,.04,.002,-1.),(0,-.025,-.001,.12)
        yield shore,0,0,0,0,ZERO,ZERO


def samples(capture=None):
    for recorded,inputs in ((False,states()),(True,captured(capture) if capture else ())):
        for shore,t,w,serial,seconds,plane,swing in inputs:
            rows = [(vec(*p,1),vec(kind,f,s,lod),vec(*(p if lod==2 else q)))
                    for f in (-1,1) for s in (-1,1)
                    for kind,p,q in expected(shore,f,s,t,w,serial,seconds,plane,swing)
                    for lod in (-1,-2,2)]
            points,joints,result = zip(*rows)
            yield dict(shore=shore,stride=t,weight=w,serial=serial,seconds=seconds,
                       plane=vec(*plane),swing=vec(*swing),captured=recorded,
                       points=points,joints=joints,expected=result)


# Match the rig and motion sources and both scripts that generate the probe.
# The bounds baker also imports this module outside a workspace.
INPUTS = (
    'Crossing/Tools/KitTransfer/Blender/heavy_motion.py',
    'Crossing/Tools/KitTransfer/Blender/heavy_rig_check.py',
    'Crossing/Assets/Walkers/WalkerFactory.cs',
    'Crossing/Assets/Walkers/Resources/WalkerPose.hlsl',
    'Crossing/Assets/Walkers/Resources/WalkerSurface.hlsl',
    'Crossing/Assets/Walkers/Resources/CrossingWalker.shader',
    'Crossing/Assets/Client/RidgeRoles.cs',
    'Crossing/Assets/Client/RidgeCompany.cs',
    'Crossing/Assets/Client/RidgeMotion.cs',
    'Crossing/Assets/Editor.meta',
    'Crossing/ProjectSettings/ProjectVersion.txt',
)


def _probe(capture, trace, source, archive):
    # Pin the original trace too. Two traces can yield identical samples.
    batch = dict(samples=list(samples(capture)), captureSha256=trace,
                 sourceSha256=source, archive=archive.name)
    files = {}
    for ext, body in (('cs', EDITOR), ('compute', COMPUTE), ('json', json.dumps(batch, allow_nan=False))):
        key = 'Crossing/Assets/Editor/AtlasMotion.' + ext
        files[key] = body.encode()
        # Own the sidecars from the start. Never collect arbitrary Editor files.
        guid = hashlib.sha256(key.encode()).hexdigest()[:32]
        files[key+'.meta'] = f'fileFormatVersion: 2\nguid: {guid}\n'.encode()
    return files


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__, allow_abbrev=False)
    parser.add_argument("action", choices=("stage", "collect"))
    parser.add_argument("project", type=Path)
    parser.add_argument("archive", type=Path)
    parser.add_argument("--owner", required=True, help="Owner from workspace.py create")
    parser.add_argument("--capture", type=Path, help="Player trace (.log or .gz)")
    args = parser.parse_args(argv)
    if str(root/'Crossing/Tools') not in sys.path:
        sys.path.insert(0, str(root/'Crossing/Tools'))
    import workspace as ws

    project, archive = args.project, args.archive
    copy = project.parent
    ws.require(project.name == 'Crossing' and project.resolve() == project and
               (project/'Assets/Editor').is_dir(), 'Use a direct sealed Crossing project')
    parent = copy.parent.stat()
    ws.require(parent.st_uid == os.getuid() and not parent.st_mode & 0o077 and
               archive.parent == copy.parent and archive.resolve() == archive and
               not os.path.lexists(archive), 'Use an unused archive beside the copy in private scratch')
    with ws.mutation(copy, args.owner) as seal:
        ws.require(not os.path.lexists(project/'Temp/UnityLockfile'), 'Editor still owns workspace')
        marker = ws.input_path(copy, ws.SEAL)
        source = ws.sha(marker)
        pins = {ws.input_path(root, key):seal['files'].get(key) for key in INPUTS}
        ws.require(all(ws.is_digest(digest) for digest in pins.values()), 'Missing Heavy input')
        pins[marker] = source
        trace = None
        if args.capture:
            path = ws.input_path(args.capture.parent, args.capture.name)
            ws.require(path not in pins and not path.is_relative_to(copy),
                       'Use an external player trace')
            pins[path] = trace = ws.sha(path)
        files = _probe(args.capture, trace, source, archive)
        paths = {key:ws.input_path(copy, key) for key in files}
        ws.require(files.keys().isdisjoint(seal['files']), 'Probe overlaps sealed source')
        hashes = {key:hashlib.sha256(body).hexdigest() for key, body in files.items()}
        staged = dict(seal, files=seal['files'] | hashes)
        ws.validate_assets(staged['files'])
        if args.action == 'stage':
            ws.verify(copy, seal)
            ws.unchanged(pins | dict.fromkeys(paths.values()))
            for key, path in paths.items():
                with path.open('xb') as stream:
                    stream.write(files[key])
            ws.verify(copy, staged)
        else:
            ws.require(all(ws.sha(path) == hashes[key] for key, path in paths.items()),
                       'Probe changed, preserve files for review')
            ws.verify_stage_import(copy, staged, source)
            ws.unchanged(pins | {path:hashes[key] for key, path in paths.items()})
            archive.mkdir(mode=0o700)
            for path in paths.values():
                path.rename(archive/path.name)
            ws.verify_stage_import(copy, seal, source)


if __name__=='__main__':
    main()
