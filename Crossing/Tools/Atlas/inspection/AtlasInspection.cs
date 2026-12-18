// Private player overlay. Call from a settled proof camera, outside gameplay updates.
#nullable disable
using System;
using System.Collections;
using System.IO;
using System.Linq;
using UnityEngine;

namespace Crossing
{
    internal static class AtlasInspection
    {
        [Serializable] sealed class Plan { public Case[] cases = Array.Empty<Case>(); }
        [Serializable] sealed class Case
        {
            public string view="", name="", channel="", material="", property="", texture="";
            public float value=0;
            public float[] sun=Array.Empty<float>(), camera=Array.Empty<float>();
            public int environment=0;
        }
        static readonly string[] Channels={"final","base","geometry","normal","metal","rough","ao",
                                            "direct","indirect","reflection","transparency","emission","neutral","coverage"};
        const string Embedded = "";
        static bool Worker(Material m) => m && (m.name=="FreightEast" || m.name=="FreightWest" ||
                                                m.name=="HarborEast" || m.name=="HarborWest");
        static void Check(bool ok,string msg)
        {
            if(!ok)throw new InvalidDataException("Atlas inspection "+msg);
        }
        internal static IEnumerable Run(string view,Camera lens,Action step,Action render,Action paint,Action<string> save)
        {
            var path=Environment.GetEnvironmentVariable("ATLAS_INSPECTION");
            if(string.IsNullOrEmpty(path))yield break;
            Check(Application.isBatchMode && (Path.IsPathRooted(path)||path=="embedded"),"requires batch and absolute plan");
            Check(path!="embedded" || Embedded.Length>0,"no embedded plan");
            var plan=JsonUtility.FromJson<Plan>(path=="embedded"?Embedded:File.ReadAllText(path));
            var list=plan.cases.Where(x=>x.view==view).ToArray();
            if(list.Length==0)yield break;
            Check(list.Select(x=>x.name).Distinct().Count()==list.Length,"duplicate label");
            var sun=RenderSettings.sun;
            Check(sun!=null,"missing key");
            var key=sun.transform.rotation;
            var eye=lens.transform.position;
            var turn=lens.transform.rotation;
            var fov=lens.fieldOfView;
            var projection=lens.projectionMatrix;
            float channel=Shader.GetGlobalFloat("_AtlasChannel");
            float env=Shader.GetGlobalFloat("_AtlasEnvironment");
            foreach(var c in list)
            {
                Check(c.name.Length>0 && c.name.All(k=>char.IsLetterOrDigit(k)||k=='-'),"unsafe label");
                var mode=Array.IndexOf(Channels,c.channel);
                Check(mode>=0 && Math.Abs(c.environment)<=1,"channel or environment");
                Check(c.sun.Length==0 || c.sun.Length==2,"sun requires pitch,yaw");
                Check(c.camera.Length==0 || (c.camera.Length==7 && c.camera[6]>0 && c.camera[6]<180),"camera requires world eye,target,fov");
                bool binding=c.property.Length>0;
                Check(binding==(c.material.Length>0) && (binding||c.texture.Length==0),"incomplete binding");
                Check((binding?1:0)+(c.sun.Length>0?1:0)+(c.environment!=0?1:0)+(c.camera.Length>0?1:0)<=1,
                      "change one variable at a time");
                Material m=null;
                Texture previous=null, replacement=null;
                float old=0;
                if(binding)
                {
                    m=Resources.FindObjectsOfTypeAll<Material>().Single(x=>x.name==c.material);
                    Check(m.HasProperty(c.property),"missing "+c.property);
                    if(c.texture.Length>0)
                    {
                        previous=m.GetTexture(c.property);
                        replacement=Resources.Load<Texture2D>(c.texture);
                        Check(replacement && previous!=replacement,"missing or unchanged texture");
                    }
                    else
                    {
                        old=m.GetFloat(c.property);
                        Check(!Mathf.Approximately(old,c.value),"unchanged value");
                    }
                }
                var people=(mode==12 || mode==13)
                    ? UnityEngine.Object.FindObjectsByType<SkinnedMeshRenderer>()
                        .Where(r=>r.sharedMaterials.Any(Worker)).Select(r=>(skin:r,slots:r.sharedMaterials)).ToArray()
                    : Array.Empty<(SkinnedMeshRenderer skin,Material[] slots)>();
                try
                {
                    if(people.Length>0)
                    {
                        var matte=Resources.Load<Material>("Valley/RidgeWorks");
                        Check(matte && matte.shader.name=="Crossing/ValleySurface","missing neutral proxy");
                        foreach(var entry in people)
                        {
                            Check(entry.slots.All(Worker),"unsupported mixed worker slots");
                            entry.skin.sharedMaterials=entry.slots.Select(_=>matte).ToArray();
                        }
                        Debug.Log($"ATLASWORKERS {view} {c.name} renderers={people.Length} materials="+
                            string.Join(",",people.SelectMany(e=>e.slots).Select(m=>m.name).Distinct()));
                    }
                    if(mode==12 && view.StartsWith("ward"))Check(people.Length>0,"no neutral market workers");
                    if(binding)
                    {
                        if(replacement)m.SetTexture(c.property,replacement);
                        else m.SetFloat(c.property,c.value);
                    }
                    Shader.SetGlobalFloat("_AtlasChannel",mode);
                    Shader.SetGlobalFloat("_AtlasEnvironment",c.environment);
                    for(int i=0;i<4;i++)
                    {
                        step();
                        if(c.sun.Length==2)sun.transform.rotation=Quaternion.Euler(c.sun[0],c.sun[1],0);
                        if(c.camera.Length==7)
                        {
                            var a=c.camera;
                            var pos=new Vector3(a[0],a[1],a[2]);
                            lens.transform.SetPositionAndRotation(pos,Quaternion.LookRotation(new Vector3(a[3],a[4],a[5])-pos));
                            lens.fieldOfView=a[6];
                            lens.ResetProjectionMatrix();
                        }
                        else
                        {
                            lens.transform.SetPositionAndRotation(eye,turn);
                            lens.fieldOfView=fov;
                            lens.projectionMatrix=projection;
                        }
                        render();
                        yield return new WaitForEndOfFrame();
                        paint();
                    }
                    if(binding)Check(replacement ? m.GetTexture(c.property)==replacement : Mathf.Approximately(m.GetFloat(c.property),c.value),"override lost");
                    var label=view+"-inspect-"+c.name;
                    save(label);
                    Debug.Log($"ATLASINSPECT {label} frame={Time.frameCount} eye={lens.transform.position:F5} rotation={lens.transform.rotation:F6} fov={lens.fieldOfView:R} sun={sun.transform.rotation:F6} case={JsonUtility.ToJson(c)}");
                }
                finally
                {
                    foreach(var entry in people)entry.skin.sharedMaterials=entry.slots;
                    Shader.SetGlobalFloat("_AtlasChannel",channel);
                    Shader.SetGlobalFloat("_AtlasEnvironment",env);
                    sun.transform.rotation=key;
                    lens.transform.SetPositionAndRotation(eye,turn);
                    lens.fieldOfView=fov;
                    lens.ResetProjectionMatrix();
                    if(binding)
                    {
                        if(replacement)m.SetTexture(c.property,previous);
                        else m.SetFloat(c.property,old);
                    }
                }
            }
        }
    }
}
