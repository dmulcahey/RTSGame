Shader "Crossing/RidgePatina"
{
    Properties
    {
        _Metallic("Metallic",Range(0,1))=0
        _Smoothness("Smoothness",Range(0,1))=.5
        [HDR] _EmissionColor("Emission",Color)=(0,0,0,1)
        _ClearCoatMask("Glaze",Range(0,1))=0
        _ClearCoatSmoothness("Glaze smoothness",Range(0,1))=0
        _BumpScale("Relief",Range(0,1))=.2
        [Normal] _BumpMap("Surface normal",2D)="bump" {}
        _DetailAlbedoMapScale("Finish tint (negative for glaze or brass)",Range(-1,1))=0
        _Wear("Surface roughness",2D)="gray" {}
        [HideInInspector] _Cull("Cull",Float)=0
        [HideInInspector] _BaseMap("Base",2D)="white" {}
        [HideInInspector] _BaseColor("Tint",Color)=(1,1,1,1)
    }
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" "Queue"="Geometry" "RenderType"="Opaque" }
        Pass
        {
            Name "Patina"
            Tags { "LightMode"="UniversalForwardOnly" }
            Cull [_Cull]
            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex PaintVertex
            #pragma fragment PaintFragment
            #pragma multi_compile _ _ADDITIONAL_LIGHTS
            #pragma multi_compile_fragment _ _ADDITIONAL_LIGHT_SHADOWS
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile_fragment _ _SHADOWS_SOFT _SHADOWS_SOFT_LOW _SHADOWS_SOFT_MEDIUM _SHADOWS_SOFT_HIGH
            #pragma multi_compile_fragment _ _SCREEN_SPACE_OCCLUSION
            #pragma multi_compile_fragment _ _CLUSTER_LIGHT_LOOP
            #pragma multi_compile_fragment _ _REFLECTION_PROBE_BLENDING
            #pragma multi_compile_fragment _ _REFLECTION_PROBE_BOX_PROJECTION
            #pragma multi_compile_fragment _ _REFLECTION_PROBE_ATLAS
            #pragma multi_compile_fragment _ REFLECTION_PROBE_ROTATION
            #pragma multi_compile_fragment _ _SCREEN_SPACE_REFLECTION
            #pragma multi_compile _ _EXPOSURE
            #include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Fog.hlsl"
            // Share Lit's material buffer with the depth, shadow and motion passes.
            #include "Packages/com.unity.render-pipelines.universal/Shaders/LitInput.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DistanceFog.hlsl"
            #include "Packages/com.unity.render-pipelines.core/ShaderLibrary/Random.hlsl"
            #include "../../Valley/Resources/Valley/RidgeWeather.hlsl"
            TEXTURE2D(_Wear);
            SAMPLER(sampler_Wear);
            struct SurfaceVertex
            {
                float4 clipPos:SV_POSITION;
                float3 world:TEXCOORD0;
                float3 normal:TEXCOORD1;
                float4 rest:TEXCOORD2;
            };
            SurfaceVertex PaintVertex(float3 pos:POSITION,float3 normal:NORMAL,float4 rest:TEXCOORD0)
            {
                SurfaceVertex v;
                v.world=TransformObjectToWorld(pos);
                v.clipPos=TransformWorldToHClip(v.world);
                v.normal=TransformObjectToWorldNormal(normal);
                v.rest=rest;
                return v;
            }
            half4 PaintFragment(SurfaceVertex v):SV_Target
            {
                // The wear follows the rigid part and stays registered on moving foil.
                bool foil=_DetailAlbedoMapScale>0 && _DetailAlbedoMapScale<=.5;
                bool finished=_DetailAlbedoMapScale<0;
                bool membrane=v.rest.w<-2.5;
                bool fret=v.rest.w<-1.5 && !membrane;
                bool tray=v.rest.w<0 && v.rest.w>-1.5;
                float2 uv=(v.rest.xy+v.rest.z*float2(.537,-.812))*8.1;
                // The leaves lie in local XZ. Map across the ribs and along
                // them independently, including through the Gather shapes.
                if (foil) uv=v.rest.xz*float2(13.5,19.0);
                if (tray) uv=v.rest.xz*float2(5.4,7.1);
                uv+=float2(.731,1.357)*v.rest.w;
                float2 du=ddx(uv), dv=ddy(uv);
                float2 pitSlope=0;
                float pit=0;
                if (_DetailAlbedoMapScale>.5)
                {
                    // All twelve ceramic jackets and both ferrules run along
                    // local Y. Wrap the grain once around each sleeve. Use the
                    // angular derivative so the seam never selects a coarse mip.
                    float2 radial=v.rest.xz;
                    float2 around=float2(-radial.y,radial.x);
                    float2 angleGradient=around/max(TWO_PI*dot(radial,radial),1e-8);
                    uv=float2(.5+atan2(radial.y,radial.x)/TWO_PI,v.rest.y*33.5);
                    du=float2(dot(ddx(radial),angleGradient),ddx(uv.y));
                    dv=float2(dot(ddy(radial),angleGradient),ddy(uv.y));

                    // FS-U06 pores intersect the actual three-dimensional
                    // rest surface. A projected circle stretched into a slot.
                    // Rotate the lattice off the sleeve axis without stretching
                    // the pores. Return the pit slope to the same rest frame.
                    const float3x3 axes=float3x3(-1,2,2, 2,-1,2, 2,2,-1)/3.0;
                    float3 grid=mul(axes,v.rest.xyz)*475.0+v.rest.w*17.0;
                    float fade=1.0-smoothstep(.13,.46,length(fwidth(grid)));
                    uint seed=JenkinsHash(asuint(int3(floor(grid))));
                    float3 rnd=float3(seed&255u,(seed>>8u)&255u,(seed>>16u)&255u)/255.0;
                    float radius=.14+.25*float(seed>>24u)/255.0;
                    float3 delta=frac(grid)-.5-(rnd-.5)*(1.0-2.0*radius);
                    delta=mul(delta,axes);
                    pit=fade*(1.0-smoothstep(.41*radius,radius,length(delta)));
                    float2 tangent=around*rsqrt(max(1e-8,dot(radial,radial)));
                    pitSlope=float2(dot(tangent,delta.xz),delta.y)*(4.0*pit/radius)*(1.0-pit);
                }
                float wear=SAMPLE_TEXTURE2D_GRAD(_Wear,sampler_Wear,uv,du,dv).r;
                // Preserve connected specular facets on the 50 mm leaves.
                float normalScale=foil ? .63 : 1.0;
                float3 detail=UnpackNormal(SAMPLE_TEXTURE2D_GRAD(_BumpMap,sampler_BumpMap,
                    uv*normalScale,du*normalScale,dv*normalScale));
                float tint=1.0+_DetailAlbedoMapScale*clamp((wear-177.0/255.0)*1.5,-.48,.25);
                tint*=1.0-.89*pit;
                detail.xy-=pitSlope;
                float variation=clamp((wear-177.0/255.0)*.38*_BumpScale,-.08,.08);
                float occlusion=1.0-.54*pit;
                if (finished || foil)
                {
                    // Linear scan mean 209/255. Dark fissures retain dirt,
                    // the raised faces are rubbed smooth. Fade via scan mips.
                    float polish=clamp((wear-209.0/255.0)*5.5,-.80,.48);
                    tint=1.0+abs(_DetailAlbedoMapScale)*polish;
                    variation=-polish*(foil ? .12 : .25);
                    if (tray)
                    {
                        // CU-P01. Turn the reflection up toward the four walls
                        // of April's existing 169 x 124 mm brass recess.
                        float2 edge=float2(.0845,.062)-abs(v.rest.xz);
                        float2 rim=1.0-smoothstep(.0,.013,edge);
                        detail.xy-=sign(v.rest.xz)*rim*1.15;
                        float cavity=max(rim.x,rim.y);
                        occlusion-=.52*cavity;
                        tint*=1.12-.36*cavity;
                        variation+=.14*cavity-.055;
                    }
                }
                float3 view=GetWorldSpaceNormalizeViewDir(v.world);
                float3 n=normalize(v.normal);
                if(dot(n,view)<0)n=-n;

                // ValleySurface's cotangent frame follows the skinned points.
                // These meshes carry rest positions in UV0 and no tangent stream.
                float3 a=cross(ddy(v.world),n), b=cross(n,ddx(v.world));
                float3 t=a*du.x+b*dv.x, bit=a*du.y+b*dv.y;
                float gain=rsqrt(max(1e-16,max(dot(t,t),dot(bit,bit))));
                float3 slope=(t*detail.x+bit*detail.y)*gain*_BumpScale;
                // Preserve the two-sided silhouette when a crinkle would
                // deflect the reflected ray through the grazing surface.
                float facing=dot(n,view);
                float limit=saturate(.92*facing/max(.0001,-dot(slope,view)));
                float3 bumped=normalize(n+slope*limit);

                InputData data=(InputData)0;
                data.positionWS=v.world;
                data.positionCS=v.clipPos;
                data.normalWS=bumped;
                data.viewDirectionWS=view;
                data.shadowCoord=TransformWorldToShadowCoord(v.world,false);
                data.bakedGI=SampleSH(bumped)*RidgeSkyFill(v.world,bumped);
                data.shadowMask=1;
                data.normalizedScreenSpaceUV=GetNormalizedScreenSpaceUV(v.clipPos);
                data.preExposureMultiplier=GetPreExposureMultiplier();
                SurfaceData surface=(SurfaceData)0;
                surface.albedo=saturate(_BaseColor.rgb*tint);
                surface.metallic=_Metallic;
                // Include sharp foil detail in URP specular antialiasing.
                surface.smoothness=GeometricNormalFiltering(saturate(_Smoothness-variation),foil ? bumped : n,.12,.16);
                surface.clearCoatMask=_ClearCoatMask;
                surface.clearCoatSmoothness=GeometricNormalFiltering(saturate(_ClearCoatSmoothness-variation),n,.12,.16);
                surface.emission=_EmissionColor.rgb;
                surface.occlusion=occlusion;
                if (fret || membrane)
                {
                    // CU-P01. Measure one 6 mm cell in the camera projection.
                    // The through-cut walls and membrane must agree on pitch
                    // even though their surface derivatives differ sharply.
                    float depth=abs(TransformWorldToHClip(v.world).w);
                    float pitch=.006*abs(UNITY_MATRIX_P._m11)*_ScaledScreenParams.y/max(2*depth,.00001);
                    float fine=1.0-smoothstep(2.0,5.5,pitch);
                    if (fret)
                    {
                        float brow=smoothstep(-.045,.085,v.rest.y);
                        surface.occlusion*=1.0-.33*brow;
                        surface.emission*=1.0-.55*brow;
                    }
                    // The exposed cell is about half diaphragm. Its cobalt
                    // reflectance is half that of the raised enamel. Approach
                    // their area mean before the grille drops out at distance.
                    float3 cell=_BaseColor.rgb*(fret ? .75 : 1.5);
                    surface.albedo=lerp(surface.albedo,.45*cell,fine);
                    surface.emission=lerp(surface.emission,.16*cell,fine);
                    surface.smoothness=lerp(surface.smoothness,.38,fine);
                    surface.metallic=lerp(surface.metallic,.24,fine);
                }
                surface.alpha=1;
                URP_LIGHT_ACCUM4 color=UniversalFragmentPBR(data,surface,false,true,false,
                    _ClearCoatMask>0.0,true,false,true);
                color.rgb=ClampExposed(data.preExposureMultiplier*BlendDistanceFog(color.rgb,v.clipPos));
                return color;
            }
            ENDHLSL
        }
        UsePass "Universal Render Pipeline/Lit/SHADOWCASTER"
        UsePass "Universal Render Pipeline/Lit/DEPTHONLY"
        UsePass "Universal Render Pipeline/Lit/DEPTHNORMALS"
        UsePass "Universal Render Pipeline/Lit/MOTIONVECTORS"
    }
}
