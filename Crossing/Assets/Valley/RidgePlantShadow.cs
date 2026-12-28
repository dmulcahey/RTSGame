#nullable enable
using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.SceneManagement;
using ShadowAdaptation=UnityEngine.AdaptivePerformance.AdaptivePerformanceRenderSettings;

namespace Crossing
{
    internal sealed partial class RidgePlanting
    {
        // Viewer only. A probe has a different origin and must take its own full
        // selection. The caller already retained direct and mirrored geometry.
        internal sealed partial class ShadowEnvelope
        {
            private readonly List<(Vector3 centre,float radiusSquared)> local = new();
            private readonly List<GameObject> roots=new();
            private readonly List<Light> branch=new();
            private readonly List<Light> rig=new();
            private Vector3 travel,receiverEye;
            private double receiverRadius;
            // RidgeLocalSky's longest sample is the fifth step of a 3x series.
            private const double Crown=.125*3*3*3*3;
            private float filter;
            private float lightSpan;
            internal bool Active { get; private set; }
            internal int Examined { get; private set; }
            internal int Rejected { get; private set; }
            internal int LocalCount => local.Count;
#if UNITY_EDITOR
            private static Light[]? staged=null;
            // A Null scene normally has a synthetic light, not a measured fade.
            // Only a lens fixture with the actual pipeline distance can opt in.
            static partial void StagedFade(ref float distance,ref bool known);
#endif
            internal void EnsureReady()
            {
                if (!Active) throw new InvalidOperationException("No validated plant shadow envelope for this viewer.");
            }

            // URP 17.7 ApplyAdaptivePerformance can change the cascade tile,
            // the atlas or the soft-shadow pass. The nominal filter and LOD
            // proofs are only valid with unchanged sampling. The separate
            // shadow distance multiplier is clamped to [0,1].
            private static bool NominalSampling(float atlasScale,int cascadeBias,int qualityBias) =>
                atlasScale==1 && cascadeBias==0 && qualityBias==0;

            internal void Capture(Camera lens)
            {
                Active=false;
                lightSpan=0;
                receiverRadius=0;
                Examined=Rejected=0;
                local.Clear();
                if (!lens || lens.orthographic || lens.stereoEnabled || lens.usePhysicalProperties ||
                    !(lens.nearClipPlane>0 && lens.farClipPlane>lens.nearClipPlane && lens.aspect>0)) return;
                var p=lens.projectionMatrix;
                if (!(p.m00>0 && p.m11>0) || p.m30!=0 || p.m31!=0 || p.m32!=-1 || p.m33!=0 ||
                    p.m01!=0 || p.m10!=0 || p.m02!=0 || p.m12!=0) return;
#if UNITY_EDITOR
                if (staged!=null)
                {
                    if (Application.isBatchMode && !Application.isPlaying &&
                        SystemInfo.graphicsDeviceType==GraphicsDeviceType.Null)
                    {
                        float distance=185;
                        bool known=false;
                        StagedFade(ref distance,ref known);
                        Active=Configure(lens,staged[0],staged,distance,4096,4,.1f,.5f,true);
                        if(Active && known) BindFade(lens,distance);
                    }
                    return;
                }
#endif
                if (GraphicsSettings.currentRenderPipeline is not UniversalRenderPipelineAsset pipeline ||
                    !pipeline.supportsMainLightShadows) return;
                // Keep every caster when the filter footprint is unknown.
                // Guarded previews still require an active proof before dispatch.
                if (pipeline.useAdaptivePerformance && !NominalSampling(
                    ShadowAdaptation.MainLightShadowmapResolutionMultiplier,
                    ShadowAdaptation.MainLightShadowCascadesCountBias,
                    ShadowAdaptation.ShadowQualityBias)) return;
                // Gather the loaded game scenes, including inactive crossing
                // lights, into reusable lists. No prefab, selection, report,
                // or hidden unit state is consulted. Unknown extra shadow
                // sources in another loaded scene prevent rejection.
                try
                {
                    for (int i=0;i<SceneManager.sceneCount;i++)
                    {
                        Scene scene=SceneManager.GetSceneAt(i);
                        if (!scene.IsValid() || !scene.isLoaded) return;
                        if (roots.Capacity<=scene.rootCount) roots.Capacity=scene.rootCount+1;
                        scene.GetRootGameObjects(roots);
                        foreach (GameObject root in roots)
                        {
                            root.GetComponentsInChildren(true,branch);
                            foreach (Light lamp in branch)
                            {
                                if (!lamp) return;
                                // FrameShops can re-enable the public market
                                // keys after capture. ValleyScene and
                                // RidgeMarketLighting mark these medium tier.
                                if (lamp.shadows==LightShadows.None &&
                                    !(lamp.type==LightType.Spot &&
                                    lamp.TryGetComponent<UniversalAdditionalLightData>(out var extra) &&
                                    extra.additionalLightsShadowResolutionTier==
                                        UniversalAdditionalLightData.AdditionalLightsShadowResolutionTierMedium)) continue;
                                if (lamp.gameObject.scene!=lens.gameObject.scene) return;
                                rig.Add(lamp);
                            }
                        }
                    }
                    Active=Configure(lens,RenderSettings.sun,rig,
                        pipeline.shadowDistance,pipeline.mainLightShadowmapResolution,pipeline.shadowCascadeCount,
                        pipeline.shadowDepthBias,pipeline.shadowNormalBias);
                    if (!pipeline.supportsSoftShadows) lightSpan=0;
                    if(Active) BindFade(lens,pipeline.shadowDistance);
                }
                finally { roots.Clear(); branch.Clear(); rig.Clear(); }
            }

            private bool Configure(Camera lens,Light key,IReadOnlyList<Light> lights,float distance,int atlas,
                int cascades,float depthBias,float normalBias,bool inertFixture=false)
            {
                if (!key || (!inertFixture && !key.isActiveAndEnabled) || key.type!=LightType.Directional ||
                    key.shadows==LightShadows.None || !(distance>0) || atlas<=0 || cascades<1 || cascades>4)
                    return false;
                travel=key.transform.forward;
                if (!Unit(travel)) return false;
                // Resolve the larger of pipeline and per-light coefficients.
                // ShadowUtils.GetShadowBias and high quality tent PCF span at
                // most 3.5 texels per axis, with a further texel for bilinear.
                // Enclose every cascade in the full wide cone with a factor of
                // two for sphere fitting, cascade snapping and tile borders.
                float ty=Mathf.Tan(.5f*Mathf.Deg2Rad*RiverMirror.WideFieldOfView(lens.fieldOfView));
                float x=Mathf.Max(ty*lens.aspect,1/lens.projectionMatrix.m00);
                float y=Mathf.Max(ty,1/lens.projectionMatrix.m11);
                float tile=cascades==1 ? atlas : atlas*.5f;
                float texel=4*distance*Mathf.Sqrt(1+x*x+y*y)/tile;
                float bias=Mathf.Max(.05f,Mathf.Max(depthBias,key.shadowBias))+Mathf.Max(normalBias,key.shadowNormalBias);
                filter=texel*(Mathf.Sqrt(2)*4.5f+3.5f*bias);
                if (!(filter>0 && float.IsFinite(filter))) return false;
                // Compare the authored transition against the directional
                // map's projected span, independently of display resolution.
                // Use the narrower direct lens even for reflected receivers.
                // The smallest enclosing orthographic span at depth d is at
                // least the slice diagonal. Retain the production LOD bias.
                var p=lens.projectionMatrix;
                if(key.shadows==LightShadows.Soft && QualitySettings.lodBias>0)
                    lightSpan=2*Mathf.Sqrt(1/(p.m00*p.m00)+1/(p.m11*p.m11))/QualitySettings.lodBias;
                bool found=false;
                for (int i=0;i<lights.Count;i++)
                {
                    Light lamp=lights[i];
                    if (!lamp || !lamp.gameObject.scene.IsValid() || !lamp.gameObject.scene.isLoaded) return false;
                    if (lamp==key) { found=true; continue; }
                    // Spots include the dimmable shops even while switched off.
                    if (lamp.type!=LightType.Spot && lamp.shadows==LightShadows.None) continue;
                    if (lamp.type!=LightType.Point && lamp.type!=LightType.Spot) return false;
                    // Enclose every shadow slice from emitter to its far plane,
                    // including square corners. URP point faces start at 90
                    // degrees and add <=43 + 9.35 degrees of guard (low tiles).
                    // Never require the emitter itself to be visible.
                    float angle=lamp.type==LightType.Point ? 90+43+9.35f : lamp.spotAngle;
                    if (!(angle>0 && angle<180 && lamp.range>0)) return false;
                    float half=Mathf.Tan(.5f*Mathf.Deg2Rad*angle);
                    // Include caster vertices displaced into the projection.
                    // ShadowUtils permits an 8-pixel minimum hard punctual
                    // slice (16 soft), 3.5-texel kernel and no point normal bias.
                    float slope=Mathf.Max(.05f,Mathf.Max(depthBias,lamp.shadowBias));
                    float normal=lamp.type==LightType.Point ? 0 : Mathf.Max(normalBias,lamp.shadowNormalBias);
                    float offset=3.5f*(slope+normal)*half*lamp.range/8;
                    float radius=lamp.range*Mathf.Sqrt(1+2*half*half)+offset;
                    Vector3 centre=lamp.transform.position;
                    if (!Finite(centre) || !float.IsFinite(radius*radius)) return false;
                    local.Add((centre,radius*radius));
                }
                return found;
            }

            // URP 17.7 GetMainLightShadowFade is radial about the viewing eye.
            // Each lens uses its own eye, including the planar river camera.
            // ColumnSun fades at its displaced entries.
            // RidgeLocalSky instead fades at its parent pixel, so include the
            // entire crown offset, both forks and the full bias/PCF allowance.
            private void BindFade(Camera lens,float distance)
            {
                receiverEye=lens.transform.position;
                if(Finite(receiverEye) && distance>0 && float.IsFinite(distance))
                    receiverRadius=FadeRadius(distance);
            }
            private double FadeRadius(float distance)=>distance+.1+1.02*(Crown+filter);

#if CROSSING_DIAGNOSTICS && !UNITY_EDITOR
            internal float BoundDistance(Camera lens)
            {
                if(!Active || !(receiverRadius>0) || !receiverEye.Equals(lens.transform.position) ||
                   GraphicsSettings.currentRenderPipeline is not UniversalRenderPipelineAsset pipeline ||
                   receiverRadius!=FadeRadius(pipeline.shadowDistance))
                    throw new InvalidOperationException("Unbound landscape shadow distance.");
                return pipeline.shadowDistance;
            }
#endif

            // Test the swept box, never the caster origin. Even a very distant
            // up-light tree may reach a nearby receiver. Use the nearest centre
            // on the feasible ray interval and enclose the wind-expanded box.
            private bool WithinFade(Vector3 c,Vector3 e,double lo,double hi,bool reflected)
            {
                if(!(receiverRadius>0)) return true;
                double x=(double)c.x-receiverEye.x,y=(double)c.y-receiverEye.y,z=(double)c.z-receiverEye.z;
                // Reflected(area) already put the caster in source-camera
                // space. Reflect its travel too. This preserves distance to
                // the mirror eye independently of its oblique depth planes.
                double dx=travel.x,dy=reflected ? -travel.y : travel.y,dz=travel.z;
                double t=-(x*dx+y*dy+z*dz)/(dx*dx+dy*dy+dz*dz);
                t=Math.Max(lo,Math.Min(t,hi));
                x+=dx*t; y+=dy*t; z+=dz*t;
                double r=receiverRadius+Math.Sqrt((double)e.x*e.x+(double)e.y*e.y+(double)e.z*e.z);
                return !(x*x+y*y+z*z>r*r);
            }

            // Keep all receiver types, including air and moving geometry.
            // Local lamps are resolved before either directional ray test.
            internal bool CouldCast(Plane[] direct,Plane[] mirror,Bounds area)
            {
                if (!Active) return true;
                Examined++;
                if (Receivers(direct,mirror,area)!=0) return true;
                Rejected++;
                return false;
            }

            // Directional receiver rays belong to particular cameras. Local
            // lights keep both until the light's entire influence can be
            // excluded. Invalid inputs retain work, never erase a shadow.
            internal int Receivers(Plane[] direct,Plane[] mirror,Bounds area)
            {
                Vector3 e=area.extents;
                if (!Active || !Finite(area.center) || !Finite(e) || e.x<0 || e.y<0 || e.z<0 ||
                    direct==null || mirror==null || direct.Length!=6 || mirror.Length!=6) return 3;
                for (int i=0;i<local.Count;i++)
                {
                    var lamp=local[i];
                    if (area.SqrDistance(lamp.centre)<=lamp.radiusSquared) return 3;
                }
                return (Reaches(direct,area,false) ? 1 : 0) |
                    (Reaches(mirror,Reflected(area),true) ? 2 : 0);
            }

            private static bool Finite(Vector3 v) =>
                float.IsFinite(v.x) && float.IsFinite(v.y) && float.IsFinite(v.z);
            private static bool Unit(Vector3 v) => v.sqrMagnitude>=.99f && v.sqrMagnitude<=1.01f;

            // Only soft directional shadows may borrow another authored tier.
            // Keep the normal one-tier projection or contact test. A compact
            // canopy also needs the complete crown outside both the receiver
            // contact band and the sky sampling reach, for each receiving eye.
            internal bool CanFilter(Plane[] direct,Plane[] mirror,Bounds area,int cameras,
                float diameter,float threshold,bool canopy=false)
            {
                if (!Active || !(lightSpan>0) || !float.IsFinite(lightSpan) || (uint)(cameras-1)>2 ||
                    !(diameter>0 && threshold>0 && filter>0) || !float.IsFinite(diameter) ||
                    !float.IsFinite(threshold) || !float.IsFinite(filter)) return false;
                for(int i=0;i<local.Count;i++)
                    if(area.SqrDistance(local[i].centre)<=local[i].radiusSquared) return false;
                double gap=canopy ? Math.Max(Crown,diameter) : 0;
                bool Eligible(double nearest,bool outside) => canopy ?
                    outside && FitsLight(diameter,threshold,nearest,lightSpan) :
                    outside || FitsLight(diameter,threshold,nearest,lightSpan);
                if ((cameras&1)!=0 && (!Reaches(direct,area,false,out var main,out var outsideMain,true,gap) ||
                    !Eligible(main,outsideMain))) return false;
                if ((cameras&2)!=0 && (!Reaches(mirror,Reflected(area),true,out var water,out var outsideWater,true,gap) ||
                    !Eligible(water,outsideWater))) return false;
                return true;
            }

            internal static bool FitsLight(float diameter,float threshold,double nearest,float span)
            {
                double width=nearest*span;
                return diameter>0 && float.IsFinite(diameter) && threshold>0 && float.IsFinite(threshold) &&
                    span>0 && nearest>0 && double.IsFinite(width) && (double)diameter*diameter<threshold*width*width;
            }

            private bool Reaches(Plane[] planes,Bounds area,bool reflected) =>
                Reaches(planes,area,reflected,out _,out _,false);

            private bool Reaches(Plane[] planes,Bounds area,bool reflected,out double nearest,
                out bool outsideContact,bool measure=true,double gap=0)
            {
                nearest=0;
                outsideContact=false;
                bool separated=false;
                // Atmosphere.hlsl RidgeLocalSky also samples p+axis*reach
                // and two forks at 6 m +/- 2.75 m. Allow the largest half
                // chord on the sunward side. No downstream cap on shadow rays.
                const double crown=Crown;
                double lo=-crown, hi=double.PositiveInfinity;
                var c=area.center;
                var e=area.extents;
                // The oblique water projection alters its depth planes.
                // Use all four side planes without a mirror depth cutoff.
                int count=reflected ? 4 : 6;
                for (int i=0;i<count;i++)
                {
                    var n=planes[i].normal;
                    double d=planes[i].distance;
                    if (!Unit(n) || !double.IsFinite(d)) return true;
                    double ny=reflected ? -n.y : n.y;
                    // Support of -.5*(up+normal) in this plane, valid for
                    // every receiver normal. Include the forks and low wings.
                    double axis=.5*(1.01-ny);
                    double sky=Math.Max(crown*axis,6*axis+2.75*1.02);
                    double bound=d+(double)n.x*c.x+(double)n.y*c.y+(double)n.z*c.z+
                        Math.Abs((double)n.x)*e.x+Math.Abs((double)n.y)*e.y+Math.Abs((double)n.z)*e.z;
                    double guard=1.01*filter;
                    // Both wind-expanded leaf tiers lie beyond a side plane
                    // or behind the direct eye, even including PCF and bias.
                    // Keep the shadow ray and overhead samples at full reach.
                    // Never infer separation from a far or oblique depth cut.
                    if(measure && i<5 && bound < -guard-gap) separated=true;
                    double reach=bound+sky+guard;
                    double speed=(double)n.x*travel.x+ny*travel.y+(double)n.z*travel.z;
                    if (speed>0) lo=Math.Max(lo,-reach/speed);
                    else if (speed<0) hi=Math.Min(hi,-reach/speed);
                    else if (reach<0) return false;
                    if (lo>hi) return false;
                }
                if (!measure) return WithinFade(c,e,lo,hi,reflected);
                // Plane four belongs to the symmetric source projection in
                // both cases. Its signed distance understates view depth by
                // nearClipPlane. Bias toward detail by allowing the complete
                // atmospheric chord, filtering and wind-expanded union bound.
                var axisNear=planes[4].normal;
                if(!Unit(axisNear)) return true;
                outsideContact=separated;
                double dot=axisNear.x*travel.x+(reflected ? -axisNear.y : axisNear.y)*travel.y+
                    axisNear.z*travel.z;
                double advance=dot<0 ? hi : lo;
                if (double.IsFinite(advance))
                    nearest=planes[4].GetDistanceToPoint(c)-
                        Math.Abs(axisNear.x)*e.x-Math.Abs(axisNear.y)*e.y-Math.Abs(axisNear.z)*e.z+
                        advance*dot-crown-1.01*filter;
                return true;
            }
        }
    }
}
