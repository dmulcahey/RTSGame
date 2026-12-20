#nullable enable
using System;
using System.Collections;
using System.IO;
using System.Linq;
using UnityEngine;

namespace Crossing
{
    // Compiled only beside SpectatorProof in an isolated player.
    internal sealed partial class RidgeEffects
    {
        internal ParticleSystem AtlasImpact=>impact;
        internal void AtlasStrike(bool ivory, Vector3 point, Vector3 normal, float force, int quality)
        {
            level=quality;
            Strike(ivory ? FinishKind.Ceramic : FinishKind.Basalt,point,normal,force);
            impact.Pause(false);
        }
    }

    internal sealed partial class RidgeFleetView
    {
        // These members exist only in the inspection assembly. Keep the
        // production fields private and type-check changes to their contract.
        private sealed partial class Wake
        {
            internal void AtlasSeed(uint seed) => random=seed;
        }
        private sealed partial class Display
        {
            internal Wake Trail => wake ?? throw new InvalidOperationException("Missing cutter wake");
        }

        [Serializable] sealed class Settings
        {
            public Sample[] samples=Array.Empty<Sample>();
        }
        [Serializable] sealed class Sample
        {
            public string surface="";
            public float speed=4,heading=0,direction=0,intensity=1,distance=12,light=1,spacing=2;
            public int quality=2,transition=2,count=1,seed=17,end=96;
            public int[] capture={0,1,6,12,18,24,30,36,48,84,90,92,93,96};
            internal void Validate()
            {
                if(!new[]{"water","basalt","ceramic"}.Contains(surface) ||
                    !(speed>0 && speed<=10 && intensity>=.2f && intensity<=2 && distance>=2 && distance<=80 &&
                      light>=0 && light<=3 && spacing>=0 && spacing<=10 && seed>0 && count>=1 && count<=16 &&
                      quality>=1 && quality<=2 && transition>=1 && transition<=2 && end>=96 && end<=180 &&
                      Math.Abs(heading)<=360 && Math.Abs(direction)<=360 && capture.All(t=>t>=0&&t<=end)))
                    throw new InvalidDataException("Bad Atlas playback settings");
            }
        }

        // Exact ordered particle data. A count alone will miss a stale lifetime.
        static ulong Snapshot(ParticleSystem[] emitters,ParticleSystem.Particle[] scratch,string id,bool write)
        {
            ulong hash=14695981039346656037UL;
            void Mix(uint i)=>hash=unchecked((hash^i)*1099511628211UL);
            void Float(float x)=>Mix(unchecked((uint)BitConverter.SingleToInt32Bits(x)));
            void Point(Vector3 v){Float(v.x);Float(v.y);Float(v.z);}
            for(int j=0;j<emitters.Length;j++)
            {
                var e=emitters[j];
                int n=e.GetParticles(scratch);
                int cap=e.main.maxParticles;
                Mix((uint)n);
                float remaining=0;
                for(int i=0;i<n;i++)
                {
                    var p=scratch[i];
                    Point(p.position);Point(p.velocity);Point(p.startSize3D);Point(p.rotation3D);
                    Float(p.startLifetime);Float(p.remainingLifetime);Mix(p.randomSeed);
                    var c=p.startColor;
                    Mix((uint)(c.r | c.g<<8 | c.b<<16 | c.a<<24));
                    remaining=Mathf.Max(remaining,p.remainingLifetime);
                }
                if(write)Debug.Log($"ATLASPART {id} layer={j} name={e.name.Replace(' ','_')} count={n} cap={cap} remaining={remaining:R}");
                if(n!=e.particleCount || n>=cap)throw new Exception("Saturation or incomplete particle readback "+id);
            }
            return hash;
        }

        internal static IEnumerator AtlasPlay(RidgeField field,Vector3 center,bool water,Action render,Action<string> save)
        {
            string? path=Environment.GetEnvironmentVariable("ATLAS_EFFECTS");
            if(string.IsNullOrEmpty(path))yield break;
            var tests=JsonUtility.FromJson<Settings>(File.ReadAllText(path!)).samples;
            if(tests==null||tests.Length==0)throw new InvalidDataException("No effects presets");
            var lens=field.Lens;
            var pose=lens.transform;
            var eye=pose.position;
            var orientation=pose.rotation;
            var key=RenderSettings.sun;
            float power=key.intensity;
            // Isolate the study from both the running desk and its personal profile.
            var local=new RidgeLocalSettings(new[]{"-batchmode"});
            var detail=RidgeLocalSettings.EffectsDetail;
            void Quality(int level)
            {
                if(!local.TrySet(detail.Key,level)) throw new InvalidDataException("Invalid effects detail");
            }
            var anchor=new GameObject("Atlas consumer fixture");
            try
            {
                for(int k=0;k<tests.Length;k++)
                {
                    var test=tests[k];
                    test.Validate();
                    if((test.surface=="water")!=water)continue;
                    string label="fx-"+test.surface+"-"+k;
                    Debug.Log($"ATLASPRESET {label} {JsonUtility.ToJson(test)}");
                    var expected=new ulong[test.end+1];
                    for(int replay=0;replay<2;replay++)
                    {
                        Quality(test.quality);
                        key.intensity=power*test.light;
                        using var fleet=new RidgeFleetView(anchor.transform,local);
                        using var dry=new RidgeEffects(anchor.transform,field);
                        var hulls=Enumerable.Range(0,water?test.count:0)
                            .Select(_=>new Display(fleet,Hull.Cutter,Side.FarShore,true)).ToArray();
                        var forward=Quaternion.Euler(0,test.direction,0)*Vector3.forward;
                        var rotation=Quaternion.Euler(0,test.heading,0);
                        var right=rotation*Vector3.right;
                        Vector3 Offset(int i)=>right*((i-.5f*(test.count-1))*test.spacing);
                        for(int i=0;i<hulls.Length;i++)
                        {
                            var ship=hulls[i];
                            ship.Root.SetPositionAndRotation(center+Offset(i)-forward*(test.speed*.4f),rotation);
                            ship.Root.gameObject.SetActive(true);
                            ship.Trail.Clear();
                            ship.Trail.AtlasSeed((uint)(test.seed+i));
                        }
                        var emitters=water ? hulls.SelectMany(h=>h.Root.GetComponentsInChildren<ParticleSystem>(true)).ToArray()
                            : new[]{dry.AtlasImpact};
                        if(emitters.Length!=(water?test.count*2:1))throw new Exception("Emitter inventory "+label);
                        var scratch=new ParticleSystem.Particle[emitters.Max(e=>e.main.maxParticles)];
                        for(int i=0;i<emitters.Length;i++)
                        {
                            var e=emitters[i];
                            e.Stop(false,ParticleSystemStopBehavior.StopEmittingAndClear);
                            e.useAutoRandomSeed=false;
                            e.randomSeed=(uint)(test.seed+101+i);
                            e.Play(false);
                            e.Pause(false);
                        }
                        var look=center+Vector3.up*(water ? .42f : 0f);
                        var cameraAxis=new Vector3(.68f,.55f,-1).normalized;
                        pose.SetPositionAndRotation(look+cameraAxis*test.distance,Quaternion.LookRotation(-cameraAxis));
                        for(int j=0;j<3;j++){ render();yield return new WaitForEndOfFrame(); }
                        int peak=0;
                        for(int t=0;t<=test.end;t++)
                        {
                            const float dt=1f/Duel.Rate;
                            string id=$"{label}-{replay}-{t}";
                            if(t==18)Quality(test.transition);
                            if(t==90)Quality(test.quality);
                            if(t==92)
                            {
                                foreach(var h in hulls)h.Hide();
                                dry.CutView(0);
                            }
                            bool active=t>0 && t<=30 || t>=90 && t!=92;
                            float speed=t<=24 ? test.speed : t<=30 ? test.speed*(31-t)/7 : -test.speed;
                            var delta=active ? forward*(speed*dt*test.intensity) : Vector3.zero;
                            for(int i=0;i<hulls.Length;i++)
                            {
                                var h=hulls[i];
                                if(t==93)
                                {
                                    h.Root.position=center+Offset(i)+right*.7f;
                                    h.Root.gameObject.SetActive(true);
                                    h.Trail.AtlasSeed((uint)(test.seed+i+100));
                                }
                                if(t>0 && t!=92)
                                {
                                    h.Root.position+=delta;
                                    h.Trail.Advance(dt,delta,null,false,false);
                                }
                            }
                            if(!water)
                            {
                                if(t>0&&dry.AtlasImpact.particleCount>0)dry.AtlasImpact.Simulate(dt,false,false,false);
                                if(active && ((t-1)%6==0 || t==90 || t==93))
                                    for(int i=0;i<test.count;i++)
                                    {
                                        var axis=rotation*Vector3.right;
                                        var at=center+axis*.51f+Offset(i)+(t>=93 ? Vector3.forward*.3f : Vector3.zero);
                                        dry.AtlasStrike(test.surface=="ceramic",at,(Vector3.up+forward*.88f).normalized,test.intensity,local[detail]);
                                    }
                            }
                            int total=emitters.Sum(e=>e.particleCount);
                            peak=Math.Max(peak,total);
                            if((t==0||t==84||t==92)&&total!=0)throw new Exception("Stale effect "+id);
                            var hash=Snapshot(emitters,scratch,id,true);
                            if(replay==0)expected[t]=hash;
                            else if(hash!=expected[t])throw new Exception($"Replay mismatch {id} {hash} vs {expected[t]}");
                            var pos=water?hulls[0].Root.position:center;
                            Debug.Log($"ATLASFX {id} t={t} hash={hash:x16} total={total} peak={peak} quality={local[detail]} src={pos:F5} delta={delta:F5}");
                            // Keep each receipt latched while the real render path runs.
                            bool capture=test.capture.Contains(t);
                            int frames=t==12?4:capture?2:1;
                            for(int j=0;j<frames;j++){ render();yield return new WaitForEndOfFrame(); }
                            if(Snapshot(emitters,scratch,id,false)!=hash)throw new Exception("Pause drift "+id);
                            if(capture)save(id);
                        }
                        if(peak==0)throw new Exception("Empty effect "+label);
                        fleet.root.gameObject.SetActive(false);
                        dry.CutView(0);
                        Debug.Log($"ATLASREPLAY {label} replay={replay} peak={peak} samples={test.end+1}");
                    }
                }
            }
            finally
            {
                key.intensity=power;
                pose.SetPositionAndRotation(eye,orientation);
                anchor.SetActive(false);
                UnityEngine.Object.Destroy(anchor);
            }
        }
    }
}
