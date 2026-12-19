// Disposable inspection only. No bootstrap in shipping assemblies.
#nullable disable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace Crossing
{
    internal static class AtlasAssembly
    {
        [Serializable] sealed class Plan { public Shot[] cases=Array.Empty<Shot>(); }
        [Serializable] sealed class Shot
        {
            public string asset="", name="", view="", kit="", only="", standalone="", material="", property="", texture="";
            public int forced=-1;
            public float value=0, fov=0;
            public float[] camera=Array.Empty<float>(), shift=Array.Empty<float>();
            public bool local=false;
        }
        [Serializable] sealed class Part
        {
            public string path="", group="", mesh="";
            public int tier=-1, levels=0, draw=-1;
            public bool active, outside;
            public string[] materials, shaders;
            public float[] bounds;
        }
        [Serializable] sealed class Receipt
        {
            public string asset,name,view,image,absent,scope;
            public float[] camera, projection;
            public int frame,readback,lastDraw=-1,renders=0,forced;
            public Part[] renderers;
        }
        [Serializable] sealed class Submission
        {
            public int frame;
            public int[] instances;
            public float[] planes;
        }
        [Serializable] sealed class Motion
        {
            public int frame, instance;
            public string kit;
            public float[] matrix;
            public TransformState[] children;
        }
        [Serializable] sealed class TransformState
        {
            public string path;
            public float[] matrix;
            public bool outside;
            public float[] bounds;
        }
        static Camera lens;
        static string root;
        static Shot[] cases=Array.Empty<Shot>();
        static HashSet<string> names=new();
        static int lastFrame=-1;
        static readonly Dictionary<Transform,int> identities=new();
        static int Identity(Transform t){
            if(!identities.TryGetValue(t,out int id))identities.Add(t,id=identities.Count+1);
            return id;
        }
        static Transform[] actors=Array.Empty<Transform>();
        static string PathOf(Transform t,Transform anchor) =>
            t==anchor?t.name:PathOf(t.parent,anchor)+"/"+t.name+"["+t.GetSiblingIndex()+"]";
        static float[] Matrix(Transform t) {
            var m=t.localToWorldMatrix;
            return new[]{m.m00,m.m01,m.m02,m.m03,m.m10,m.m11,m.m12,m.m13,m.m20,m.m21,m.m22,m.m23};
        }
        static void Check(bool condition,string reason) {
            if(!condition)throw new InvalidDataException("Atlas assembly "+reason);
        }
        internal static void Begin(string directory,Camera main)
        {
            var source=Environment.GetEnvironmentVariable("ATLAS_ASSEMBLY");
            if(string.IsNullOrEmpty(source))return;
            Check(Application.isBatchMode && Path.IsPathRooted(source),"batch plan required");
            cases=JsonUtility.FromJson<Plan>(File.ReadAllText(source)).cases;
            root=directory; lens=main;
            var labels=new HashSet<string>();
            foreach(var c in cases){
                var key=c.asset+"-"+c.name;
                Check(c.asset.Length>0 && c.name.Length>0 && c.kit.Length>0 && c.view.Length>0 &&
                      key.All(ch=>char.IsLetterOrDigit(ch)||ch=='-'||ch=='_') && labels.Add(key),"case identity "+key);
                Check(c.forced>=-1 && c.forced<8 && (c.camera.Length==0||c.camera.Length==7),"invalid camera or tier");
                names.Add(c.kit);
            }
            Check(cases.Length>0,"empty plan");
            File.WriteAllText(Path.Combine(root,"atlas-plan.json"),File.ReadAllText(source));
        }
        static IEnumerable<Transform> Find() =>
            Object.FindObjectsByType<LODGroup>(FindObjectsSortMode.None).Select(g=>g.transform)
                .Where(t=>names.Contains(t.name)).Distinct();
        internal static void Observe()
        {
            if(cases.Length==0 || lastFrame==Time.frameCount)return;
            lastFrame=Time.frameCount;
            // Observe actual project transforms before each submitted proof frame.
            actors=Find().ToArray();
            var planes=GeometryUtility.CalculateFrustumPlanes(lens);
            var submission=new Submission{frame=lastFrame,instances=actors.Select(Identity).ToArray(),
                planes=planes.SelectMany(p=>new[]{p.normal.x,p.normal.y,p.normal.z,p.distance}).ToArray()};
            File.AppendAllText(Path.Combine(root,"atlas-submissions.jsonl"),JsonUtility.ToJson(submission)+"\n");
            using var f=new StreamWriter(Path.Combine(root,"atlas-motion.jsonl"),true);
            foreach(var a in actors){
                var row=new Motion{frame=lastFrame,instance=Identity(a),kit=a.name,matrix=Matrix(a),
                    children=a.GetComponentsInChildren<Renderer>().Where(r=>r.enabled && !r.forceRenderingOff)
                    .Select(r=>new TransformState{path=PathOf(r.transform,a),matrix=Matrix(r.transform),
                        bounds=new[]{r.bounds.min.x,r.bounds.min.y,r.bounds.min.z,r.bounds.max.x,r.bounds.max.y,r.bounds.max.z},
                        outside=!GeometryUtility.TestPlanesAABB(planes,r.bounds)}).ToArray()};
                f.WriteLine(JsonUtility.ToJson(row));
            }
        }
        internal static void Capture(string label,Action<string> counters,Action resubmit)
        {
            foreach(var c in cases)if(c.view==label)Run(c,counters,resubmit);
        }
        static void Run(Shot c,Action<string> counters,Action resubmit)
        {
            var target=lens.targetTexture;
            Check(target && lens.enabled,"no target");
            var candidates=Find().Where(t=>t.name==c.kit);
            var actor=candidates.OrderBy(t=>{
                var q=lens.WorldToViewportPoint(t.position);
                return q.z<=0?float.PositiveInfinity:new Vector2(q.x-.5f,q.y-.5f).sqrMagnitude;
            }).FirstOrDefault();
            Check(actor,"missing live kit "+c.kit);
            var oldEye=lens.transform.position;var oldRotation=lens.transform.rotation;
            float oldFov=lens.fieldOfView;
            var oldProjection=lens.projectionMatrix;
            var active=RenderTexture.active;
            var backing=new Texture2D(target.width,target.height,TextureFormat.RGB24,false,false);
            var saved=new Dictionary<Renderer,bool>();
            var witnesses=new Dictionary<Renderer,AtlasDrawWitness>();
            LODGroup[] groups=Array.Empty<LODGroup>();
            Transform instance=null;
            Material finish=null;
            float previous=0;
            Texture original=null;
            var key=c.asset+"-"+c.name;
            try{
                if(c.standalone.Length>0){
                    var works=actor.GetComponentInChildren<MeshRenderer>().sharedMaterial;
                    foreach(var r in actor.GetComponentsInChildren<Renderer>(true)){
                        saved.Add(r,r.forceRenderingOff);r.forceRenderingOff=true;
                    }
                    instance=RidgeKit.Place(actor.parent,c.standalone,actor.localPosition,works);
                    instance.rotation=actor.rotation;
                    actor=instance;
                }
                if(c.camera.Length==7){
                    var a=c.camera;
                    var eye=new Vector3(a[0],a[1],a[2]);
                    var aim=new Vector3(a[3],a[4],a[5]);
                    if(c.local){eye=actor.TransformPoint(eye);aim=actor.TransformPoint(aim);}
                    Check(a[6]>0 && a[6]<180 && (aim-eye).sqrMagnitude>1e-8f,"invalid projection");
                    lens.transform.SetPositionAndRotation(eye,Quaternion.LookRotation(aim-eye));
                    lens.fieldOfView=a[6];lens.ResetProjectionMatrix();
                } else if(c.fov>0){lens.fieldOfView=c.fov;lens.ResetProjectionMatrix();}
                if(c.shift.Length>0){
                    Check(c.shift.Length==2 && c.camera.Length==7,"invalid projection shift");
                    var projection=lens.projectionMatrix;
                    projection.m02=2*c.shift[0];projection.m12=2*c.shift[1]*lens.aspect;
                    lens.projectionMatrix=projection;
                }
                var renderers=actor.GetComponentsInChildren<Renderer>(true);
                groups=actor.GetComponentsInChildren<LODGroup>(true);
                Check(groups.Length>0 && renderers.Length>0,"empty assembly");
                var tiers=new Dictionary<Renderer,(LODGroup group,int tier)>();
                foreach(var g in groups){
                    if(c.forced>=0)g.ForceLOD(Math.Min(c.forced,g.lodCount-1));
                    var levels=g.GetLODs();
                    for(int i=0;i<levels.Length;i++)foreach(var r in levels[i].renderers)tiers.Add(r,(g,i));
                }
                foreach(var r in renderers){
                    saved.Add(r,r.forceRenderingOff);
                    if(c.only.Length>0 && !PathOf(r.transform,actor).Contains(c.only))r.forceRenderingOff=true;
                    var probe=r.GetComponent<AtlasDrawWitness>()??r.gameObject.AddComponent<AtlasDrawWitness>();
                    probe.lens=lens;probe.frame=-1;witnesses.Add(r,probe);
                }
                if(c.material.Length>0){
                    var m=renderers.SelectMany(r=>r.sharedMaterials).Distinct().Single(x=>x && x.name==c.material);
                    Check(m.HasProperty(c.property),"unknown property");
                    if(c.texture.Length>0){
                        var texture=Resources.Load<Texture>(c.texture);Check(texture,"unknown texture");
                        original=m.GetTexture(c.property);finish=m;m.SetTexture(c.property,texture);
                    }else{previous=m.GetFloat(c.property);finish=m;m.SetFloat(c.property,c.value);}
                }
                var pos=lens.transform.position;var q=lens.transform.rotation;
                var result=new Receipt{asset=c.asset,name=c.name,view=c.view,forced=c.forced,
                    scope=c.standalone.Length>0?"standalone":c.kit,image=key+".png",absent=key+"-absent.png",
                    projection=new[]{lens.projectionMatrix.m00,lens.projectionMatrix.m11,lens.projectionMatrix.m02,lens.projectionMatrix.m12},
                    camera=new[]{pos.x,pos.y,pos.z,q.x,q.y,q.z,q.w,lens.fieldOfView},frame=Time.frameCount};
                void End(ScriptableRenderContext ctx,Camera camera){
                    if(camera==lens){result.renders++;result.lastDraw=Time.frameCount;}
                }
                void Render(string file){
                    // Each synchronous camera request consumes its own instanced batch.
                    // Keep the gameplay body in both the test and mount-absent control.
                    resubmit();
                    RenderPipeline.SubmitRenderRequest(lens,new RenderPipeline.StandardRequest{destination=target});
                    RenderTexture.active=target;
                    backing.ReadPixels(new Rect(0,0,target.width,target.height),0,0,false);
                    backing.Apply(false,false);
                    File.WriteAllBytes(Path.Combine(root,file),backing.EncodeToPNG());
                    RenderTexture.active=active;
                }
                RenderPipelineManager.endCameraRendering+=End;
                try{Render(result.image);}finally{RenderPipelineManager.endCameraRendering-=End;}
                result.readback=Time.frameCount;
                Check(result.renders==1 && result.lastDraw==result.frame && result.readback==result.frame,"frame slip "+key);
                var planes=GeometryUtility.CalculateFrustumPlanes(lens);
                result.renderers=renderers.Select(r=>{
                    var b=r.bounds;var m=r.GetComponent<MeshFilter>();
                    var mesh=r is SkinnedMeshRenderer skin?skin.sharedMesh:m?m.sharedMesh:null;
                    var part=new Part{path=PathOf(r.transform,actor),active=r.enabled && r.gameObject.activeInHierarchy && !r.forceRenderingOff,
                        draw=witnesses[r].frame,mesh=mesh?mesh.name:"",
                        outside=!GeometryUtility.TestPlanesAABB(planes,b),
                        bounds=new[]{b.min.x,b.min.y,b.min.z,b.max.x,b.max.y,b.max.z},
                        materials=r.sharedMaterials.Select(x=>x?x.name:"").ToArray(),
                        shaders=r.sharedMaterials.Select(x=>x?x.shader.name:"").ToArray()};
                    if(tiers.TryGetValue(r,out var t)){
                        part.group=PathOf(t.group.transform,actor);part.tier=t.tier;part.levels=t.group.lodCount;
                    }
                    return part;
                }).ToArray();
                // The recorder may lag this synchronous re-render. Preserve as context only.
                counters(key);
                foreach(var r in renderers)r.forceRenderingOff=true;
                Render(result.absent);
                File.AppendAllText(Path.Combine(root,"atlas-frames.jsonl"),JsonUtility.ToJson(result)+"\n");
                Debug.Log($"ATLASASSEMBLY {key} frame={result.frame} drawn={result.renderers.Count(p=>p.draw==result.frame)}");
            }finally{
                if(finish){
                    if(c.texture.Length>0)finish.SetTexture(c.property,original);
                    else finish.SetFloat(c.property,previous);
                }
                foreach(var pair in saved)if(pair.Key)pair.Key.forceRenderingOff=pair.Value;
                foreach(var g in groups)if(g)g.ForceLOD(-1);
                if(instance){instance.gameObject.SetActive(false);Object.Destroy(instance.gameObject);}
                lens.transform.SetPositionAndRotation(oldEye,oldRotation);
                if(c.camera.Length>0 || c.fov>0){
                    lens.fieldOfView=oldFov;lens.ResetProjectionMatrix();
                    if(lens.projectionMatrix!=oldProjection)lens.projectionMatrix=oldProjection;
                }
                RenderTexture.active=active;Object.Destroy(backing);
            }
        }
    }
}
