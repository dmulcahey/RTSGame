#nullable enable
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.Serialization;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace Crossing.Editor
{
    // Watch cannot command a seat. Exercise the real command and picking paths
    // against the three passes of ValleySurface in an isolated Metal Editor.
    public static class RidgeApertureTests
    {
        private const int Size=257; // One row of pixel centres on the optical axis.
        private const string Count="_RidgeApertureCount", Data="_RidgeApertures";

        private static void Check(bool valid,string message)
        {
            if (!valid) throw new InvalidOperationException("Aperture: "+message);
        }

        // Omit the full valley build, global quality changes and live lens subscriptions.
        // An empty landscape returns level ground outside the origin. Bind only the
        // command camera and its storage, then invoke the same per-camera callbacks.
        private static T Empty<T>() where T:class => (T)FormatterServices.GetUninitializedObject(typeof(T));

        private static void Exercise(Camera lens,Camera mirror,RenderTexture target,Material surface,Mesh quad)
        {
            const BindingFlags instance=BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public;
            var rig=Empty<ViewRig>();
            typeof(ViewRig).GetField(nameof(ViewRig.Tactical),instance)!.SetValue(rig,lens);
            typeof(ViewRig).GetField("apertures",instance)!.SetValue(rig,new Vector4[RidgeCapacity.Render.Apertures]);
            Action<ScriptableRenderContext,Camera> Callback(string name) =>
                (Action<ScriptableRenderContext,Camera>)Delegate.CreateDelegate(
                    typeof(Action<ScriptableRenderContext,Camera>),rig,typeof(ViewRig).GetMethod(name,instance)!);
            var begin=Callback("BeginApertures");
            var end=Callback("EndApertures");
            var valley=Empty<ValleyScene>();
            var motion=new RidgeMotion();
            var camera=new RidgeCamera(rig,lens.transform,mirror.transform,motion);
            var map=RidgeMap.Reference.AtScale();
            int x=RidgeLayout.OriginX+3*RidgeLayout.Bank;
            Contact Worker(int id,int offset) => new() { Id=id,Kind=Hull.Worker,X=x+offset,
                Y=map.MainY-12000,Health=10,WorldScale=true };
            var pad=new Contact { Id=1,Kind=Hull.Tower,X=x,Y=map.MainY,Health=10,WorldScale=true };
            var actor=Worker(2,0);
            var clear=Worker(3,20000);
            var view=new DuelView { Map=Arena.Ridge,Layout=map,Own=Side.Custodians,Rival=Side.FarShore,
                Units=new[]{pad,actor,clear} };
            void Observe(DuelView report)
            {
                motion.Advance(report,valley,0,0,true);
                camera.SwitchObserver(report);
            }
            Observe(view);

            // Look through the centre of the actual fallback plate at the worker.
            // Offset the aim horizontally to catch an incorrect centre or sign.
            Vector3 ground=motion[pad.Id].Position;
            Vector3 plate=ground+Vector3.up*(RidgeIndustry.PadHeight-.5f*RidgeIndustry.PlateDepth);
            Vector3 centre=motion[actor.Id].Position+Vector3.up*motion[actor.Id].Height;
            var forward=centre-plate;
            lens.transform.SetPositionAndRotation(plate-3*forward,Quaternion.LookRotation(forward)*Quaternion.Euler(0,5,0));
            mirror.CopyFrom(lens);
            mirror.transform.SetPositionAndRotation(lens.transform.position,lens.transform.rotation);
            Vector3 pixel=lens.WorldToScreenPoint(centre);
            Check(lens.pixelRect.Contains(lens.WorldToScreenPoint(motion[clear.Id].Position+Vector3.up*motion[clear.Id].Height)),
                "Clear control is offscreen.");
            var selection=new HashSet<int>{actor.Id,clear.Id};
            camera.Cutaway(view,selection);
            Check(camera.Covered(view,actor.Id) && !camera.Covered(view,clear.Id) && rig.Apertures==1,
                "Expected only the occluded selected worker to open a cutaway.");

            int middle=Mathf.FloorToInt(pixel.x);
            Vector3 Sample(int column,float depth) => new(column+.5f,Size*.5f,depth);
            Ray RayAt(int column) => lens.ScreenPointToRay(Sample(column,0));
            bool Pick(DuelView report,int column,float depth)
            {
                Ray ray=RayAt(column);
                var hit=lens.ScreenToWorldPoint(Sample(column,depth));
                return camera.CutThrough(report,ray,Vector3.Distance(ray.origin,hit));
            }
            float front=lens.WorldToScreenPoint(plate).z;
            float near=pixel.z-Mathf.Max(motion[actor.Id].Height,motion[actor.Id].Radius);
            // This distant worker uses the minimum ten-pixel radius. Test the
            // two adjacent sample centres straddling the left edge of the hole.
            int inside=Mathf.CeilToInt(pixel.x-10-.5f),outside=inside-1;
            foreach (int column in new[]{outside,inside,middle})
            {
                Ray ray=RayAt(column);
                Check(camera.StructureHit(view,pad,ground,ray,out float distance) &&
                    camera.CutThrough(view,ray,distance)==(column!=outside),$"Wrong actual plate pick at {column}.");
            }
            using var commands=new CommandBuffer { name="Command cutaway" };
            var passes=new[]{"Valley","DepthOnly","DepthNormals"};
            foreach (string name in passes)
            {
                int pass=surface.FindPass(name);
                Check(pass>=0,"Missing "+name);
                ShaderUtil.CompilePass(surface,pass,true);
                Check(!ShaderUtil.ShaderHasError(surface.shader),"Compilation failed for "+name);
            }

            void Draw(Camera source,DuelView report,float depth,bool hole,int count,bool equipment=true)
            {
                begin(default,source);
                try
                {
                    Check(Shader.GetGlobalInteger(Count)==count,"Wrong published count for "+source.name);
                    surface.SetFloat("_RidgeEquipment",equipment?1:0);
                    foreach (string name in passes)
                    {
                        commands.Clear();
                        commands.SetRenderTarget(target);
                        commands.ClearRenderTarget(true,true,new Color(.5f,.5f,.5f,.5f));
                        commands.SetViewProjectionMatrices(source.worldToCameraMatrix,source.projectionMatrix);
                        var face=source.transform;
                        commands.DrawMesh(quad,Matrix4x4.TRS(face.position+face.forward*depth,
                            face.rotation,Vector3.one*(2*depth)),surface,0,surface.FindPass(name));
                        Graphics.ExecuteCommandBuffer(commands);
                        var row=AsyncGPUReadback.Request(target,0,0,Size,Size/2,1,0,1,TextureFormat.RGBAFloat);
                        row.WaitForCompletion();
                        Check(!row.hasError,"Readback failed for "+name);
                        var pixels=row.GetData<Color>();
                        foreach (int column in new[]{outside,inside,middle})
                        {
                            Color color=pixels[column];
                            // DepthOnly writes just red. Both remaining passes write alpha.
                            bool discarded=(name=="DepthOnly"?color.r:color.a)==.5f;
                            bool expected=hole && column!=outside;
                            Check(discarded==expected && (source!=lens || !equipment || Pick(report,column,depth)==expected),
                                $"{source.name}/{name} column {column} at {depth} expected hole={expected}, saw {color}.");
                        }
                    }
                }
                finally { end(default,source); }
                Check(Shader.GetGlobalInteger(Count)==0,"Cutaway leaked past "+source.name);
            }

            Draw(lens,view,front,true,1);
            Draw(lens,view,near-.05f,true,1);
            Draw(lens,view,near+.05f,false,1);
            Draw(lens,view,front,false,1,equipment:false);
            Draw(mirror,view,front,false,0);
            camera.Cutaway(view,new HashSet<int>{clear.Id});
            Check(rig.Apertures==0 && camera.Covered(view,actor.Id),"Selection change retained a hole.");
            Draw(lens,view,front,false,0);

            // Stack the first N-1 projections to the right. Only the last
            // selected worker can punch the tested hole, including on the GPU.
            const int capacity=RidgeCapacity.Render.Apertures;
            var full=view.WithEvents(Array.Empty<BattleEvent>());
            full.Units=new Contact[capacity+1];
            full.Units[0]=pad;
            selection.Clear();
            for (int i=1;i<=capacity;i++)
            {
                var unit=i==capacity?actor:Worker(i+3,4000);
                full.Units[i]=unit;
                selection.Add(unit.Id);
            }
            Observe(full);
            camera.Cutaway(full,selection);
            Check(rig.Apertures==capacity,"Lost a full selection.");
            bool rejected=false;
            try { rig.OpenAperture(0,0,near,1); }
            catch (InvalidOperationException) { rejected=true; }
            Check(rejected && rig.Apertures==capacity,"Overflow was accepted or damaged the selection.");
            Draw(lens,full,front,true,capacity);

            var other=full.WithEvents(Array.Empty<BattleEvent>());
            other.Seat=1;
            (other.Own,other.Rival)=(full.Rival,full.Own);
            Check(!Pick(other,middle,front),"Old seat's pick survived handover.");
            Observe(other);
            camera.Cutaway(other,selection);
            Check(rig.Apertures==0 && !camera.Covered(full,actor.Id) && camera.Covered(other,actor.Id),
                "Previous seat's selection survived handover.");
            Draw(lens,other,front,false,0);
        }

#if UNITY_INCLUDE_TESTS
        [NUnit.Framework.Test, NUnit.Framework.Explicit("Requires offscreen Metal")]
#endif
        public static void VerifyGraphics()
        {
            Check(SystemInfo.graphicsDeviceType==GraphicsDeviceType.Metal && SystemInfo.supportsAsyncGPUReadback,
                "Requires offscreen Metal and GPU readback.");
            var prior=RenderTexture.active;
            bool asynchronous=ShaderUtil.allowAsyncCompilation;
            int saved=Shader.GetGlobalInteger(Count);
            var data=Shader.GetGlobalVectorArray(Data);
            var root=new GameObject("Command aperture test");
            var target=RenderTexture.GetTemporary(Size,Size,24,RenderTextureFormat.ARGBFloat,RenderTextureReadWrite.Linear);
            var surface=new Material(Resources.Load<Shader>("Valley/ValleySurface"));
            Camera Lens(string name)
            {
                var camera=new GameObject(name).AddComponent<Camera>();
                camera.transform.SetParent(root.transform,false);
                camera.enabled=false;
                camera.targetTexture=target;
                camera.aspect=1;
                return camera;
            }
            try
            {
                ShaderUtil.allowAsyncCompilation=false;
                Shader.SetGlobalInteger(Count,0);
                surface.SetFloat("_Surface",2);
                Exercise(Lens("Command"),Lens("River mirror"),target,surface,Resources.GetBuiltinResource<Mesh>("Quad.fbx"));
                Debug.Log($"RIDGE APERTURE passed picking, forward, depth, normals, mirror, resets and {RidgeCapacity.Render.Apertures} selections plus overflow.");
            }
            finally
            {
                Shader.SetGlobalInteger(Count,saved);
                Shader.SetGlobalVectorArray(Data,data is { Length: >0 }?data:new Vector4[RidgeCapacity.Render.Apertures]);
                ShaderUtil.allowAsyncCompilation=asynchronous;
                RenderTexture.active=prior;
                Object.DestroyImmediate(root);
                Object.DestroyImmediate(surface);
                RenderTexture.ReleaseTemporary(target);
            }
        }
    }
}
