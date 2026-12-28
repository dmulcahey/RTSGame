#nullable enable
#if UNITY_EDITOR
using System;
using UnityEngine;
using UnityEngine.Rendering;

namespace Crossing
{
    internal sealed partial class RidgePlanting
    {
        internal sealed partial class ShadowEnvelope
        {
            // Detached from the live lighting rig. CurrentCensus owns an
            // inactive parent and never binds a camera or render target.
            internal static IDisposable Stage(Transform basin)
            {
                if (staged!=null || !Application.isBatchMode || Application.isPlaying || !basin ||
                    basin.gameObject.activeInHierarchy || SystemInfo.graphicsDeviceType!=GraphicsDeviceType.Null)
                    throw new InvalidOperationException("Expected an inactive private Null scene.");
                var root=new GameObject("Private 111g shadow fixture");
                root.SetActive(false);
                root.transform.SetParent(basin,false);
                try
                {
                    var sun=ValleyScene.Sunlight(root.transform,true);
                    sun.shadows=LightShadows.Soft;
                    Light Lamp(Vector3 p,float range,bool point=false)
                    {
                        var holder=new GameObject("Staged crossing light");
                        holder.transform.SetParent(root.transform,false);
                        holder.transform.localPosition=p;
                        var lamp=holder.AddComponent<Light>();
                        lamp.type=point ? LightType.Point : LightType.Spot;
                        if (!point) lamp.spotAngle=123;
                        lamp.range=range;
                        lamp.shadows=LightShadows.Soft;
                        return lamp;
                    }
                    // Same public crossing positions and ranges as ValleyScene.
                    // District lights are absent in the empty census.
                    float tower=ValleyWorks.WorkLightZ(-5.13f);
                    float pier=-5.34f*ValleyWorks.PierScale;
                    staged=new[]{
                        sun,Lamp(new(-1.85f,1.03f,-1.4f),15,true),Lamp(new(27.5f,1.82f,-7),6),
                        Lamp(new(-.85f,.139f,-4.69f),8.7f),Lamp(new(.85f,.139f,4.69f),8.7f),
                        Lamp(new(-7.65f,3.58f,tower),11),Lamp(new(7.65f,3.58f,tower),11),
                        Lamp(new(-7.64f,-2.48f,pier),6.8f),Lamp(new(7.64f,-2.48f,pier),6.8f)
                    };
                    return new Fixture(root);
                }
                catch
                {
                    staged=null;
                    UnityEngine.Object.DestroyImmediate(root);
                    throw;
                }
            }

            private sealed class Fixture : IDisposable
            {
                private readonly GameObject root;
                internal Fixture(GameObject root) { this.root=root; }
                public void Dispose()
                {
                    if (!root) return;
                    staged=null;
                    UnityEngine.Object.DestroyImmediate(root);
                }
            }

            // Independent geometric controls. Offscreen origins and oblique
            // mirror-only receivers must survive. A distant lateral miss
            // catches a no-op filter even if all positive cases succeeded.
            internal static void Check()
            {
                static void Need(bool value,string label)
                {
                    if (!value) throw new InvalidOperationException("Plant shadow control failed for "+label);
                }
                static Plane[] Slab(float x,float y) => new[]{
                    new Plane(Vector3.right,1-x),new Plane(Vector3.left,1+x),
                    new Plane(Vector3.up,1-y),new Plane(Vector3.down,1+y),
                    new Plane(Vector3.forward,1),new Plane(Vector3.back,1)
                };
                Need(Stand.ShadowPair("NurseryGreen",true,false) &&
                    Stand.ShadowPair("StrandSedge",true,false) &&
                    Stand.ShadowPair("QuayUprightLeaf",false,true),"authored middle shadow meshes");
                Need(!Stand.ShadowPair("NurseryGreen",true,true) &&
                    !Stand.ShadowPair("StrandSedge",false,true) &&
                    !Stand.ShadowPair("NurseryBloom",true,false) &&
                    !Stand.ShadowPair("QuayTierLeaf",false,false) &&
                    !Stand.ShadowPair("QuayTierWood",false,true) &&
                    !Stand.ShadowPair(null,true,false),"unqualified shadow tiers");
                // An atlas shrink increases texel span. Never reuse the
                // nominal guard for it, changed cascades or hard-shadow bias.
                Need(NominalSampling(1,0,0),"nominal atlas and soft shadows");
                Need(!NominalSampling(.5f,0,0) && !NominalSampling(float.NaN,0,0),"reduced or unknown atlas");
                Need(!NominalSampling(1,1,0) && !NominalSampling(1,-1,0),"cascade bias");
                Need(!NominalSampling(1,0,1),"adaptive shadow quality");
                var direct=Slab(0,0);
                var mirror=Slab(100,20);
                var proof=new ShadowEnvelope();
                bool Hit(float x,float y,float z=0,float size=1) =>
                    proof.CouldCast(direct,mirror,new Bounds(new Vector3(x,y,z),Vector3.one*size));
                Need(!proof.Active && Hit(500,0) && proof.Receivers(direct,mirror,
                    new Bounds(Vector3.zero,Vector3.one))==3,"inactive proof must retain both routes");
                bool rejected=false;
                try { proof.EnsureReady(); }
                catch (InvalidOperationException) { rejected=true; }
                Need(rejected,"missing proof cannot pass");
                proof.travel=Vector3.down;
                proof.filter=.25f;
                proof.Active=true;
                proof.EnsureReady();
                Need(Hit(0,2000),"distant directional caster");
                Need(Hit(100,2*ValleyFall.Water-20+150,200),"reflected-only caster beyond oblique depth");
                Need(!Hit(100,2*ValleyFall.Water-20-150,200),"opposite reflected ray");
                Need(!Hit(0,-200),"opposite directional ray");
                Need(Hit(8,20,0,8),"edge of broad canopy");
                Need(!Hit(400,0),"lateral miss");
                Need(Hit(float.NaN,0),"invalid bounds");
                // Force a silhouette too large for the projected-size path.
                // A one-metre crown against a one-metre half-width slab needs
                // its full half-extent plus the quarter-metre filter clearance.
                proof.lightSpan=1;
                bool Reduced(Vector3 p,int mask=1) =>
                    proof.CanFilter(direct,mirror,new Bounds(p,Vector3.one),mask,100,.01f);
                // Small foliage near the camera keeps LOD0 across the filter
                // footprint, even when its object origin is offscreen.
                bool Ground(float height) => proof.CanFilter(direct,mirror,
                    new Bounds(new Vector3(0,height,0),Vector3.one),1,1,.072f*.072f);
                Need(!Ground(1.75f) && Ground(1.8f),"understory contact margin");
                Need(!Reduced(new(0,1.75f,0)) && Reduced(new(0,1.8f,0)),"soft shadow contact margin");
                Need(!Reduced(new(0,0,0)) && !Reduced(new(0,3,0),3),"every receiving lens");
                Need(Reduced(new(100,2*ValleyFall.Water-20+8,0),2),"reflected upper crown");
                Need(!Reduced(new(100,2*ValleyFall.Water-20,200),2),"no oblique depth shortcut");
                // A normal camera without surveyed occlusion must still stage
                // offscreen silhouettes before admission. Test both sides of
                // a tier boundary, including wider authored replacement leaves.
                var views=new Views();
                views.Set(direct,mirror);
                views.Shadows=proof;
                bool Separate(Vector3 site,Vector3 next,int cameras=3) =>
                    Stand.IndependentShade(views,cameras,new Bounds(site,Vector3.one),
                        new Bounds(next,Vector3.one),100,.01f);
                var high=new Vector3(0,4,0);
                var wet=new Vector3(100,2*ValleyFall.Water-20,0);
                var back=wet+8*Vector3.up;
                Need(Separate(high,high) && Separate(back,back),"frustum-only shadow tiers");
                Need(!Separate(high,high,2) && !Separate(back,back,1),"missing receiving eye");
                Need(!Separate(high,Vector3.zero) && !Separate(Vector3.zero,high) &&
                    !Separate(back,wet) && !Separate(wet,back),"both meshes outside colour views");
                Need(!Separate(high,new Vector3(0,1.75f,0)),"shadow shoulder touches filter");
                views.Shadows=null;
                Need(!Separate(high,high),"absence of a receiving proof");
                views.Shadows=proof;
                proof.travel=Vector3.forward;
                Need(Reduced(new(0,0,-5)) && !Reduced(new(0,0,-1.75f)),"rear shadow contact");
                proof.local.Add((new Vector3(0,0,-5),1));
                Need(!Reduced(new(0,0,-5)),"punctual light retains crown");
                Need(!Separate(new(0,0,-5),new(0,0,-5)),"local lamp keeps original");
                proof.local.Clear();
                proof.lightSpan=0;
                Need(!Reduced(new(0,0,-5)),"hard light retains crown");
                Need(!Separate(new(0,0,-5),new(0,0,-5)),"hard shadows keep original");
                proof.travel=Vector3.right;
                Need(Hit(-200,10),"overhead canopy chord");
                Need(Hit(9,0),"sunward half chord");
                Need(!Hit(200,0),"sunward miss");
                proof.local.Add((new Vector3(320,0,0),25));
                Need(Hit(325.5f,0),"local grazing bounds");
                Need(!Hit(326,0),"local outside bounds");
                Need(proof.Examined>proof.Rejected && proof.Rejected>0,"active rejections");
                Debug.Log("CURRENT SHADOW controls=pass directional+mirror+chord+local+fallback+rear-contact+adaptive");
            }
        }
    }
}
#endif
