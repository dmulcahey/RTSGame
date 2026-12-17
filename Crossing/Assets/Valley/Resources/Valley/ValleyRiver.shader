Shader "Crossing/ValleyRiver"
{
    Properties
    {
        _Banks("Waterline, depth and current", 2D) = "black" {}
        _Detail("Short waves and foam", 2D) = "gray" {}
        _Still("Reflection alignment check", Float) = 0
    }
    SubShader
    {
        // Opaque colour and depth must be complete before refraction. Write
        // the surface depth before the transparent droplets and windblown mist.
        Tags { "RenderPipeline"="UniversalPipeline" "RenderType"="Transparent" "Queue"="Transparent-120" }
        Pass
        {
            Tags { "LightMode"="UniversalForwardOnly" }
            ZWrite On ZTest LEqual Blend One Zero
            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex Vertex
            #pragma fragment Fragment
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile_fragment _ _SHADOWS_SOFT _SHADOWS_SOFT_LOW _SHADOWS_SOFT_MEDIUM _SHADOWS_SOFT_HIGH
            #pragma multi_compile _ _ADDITIONAL_LIGHTS
            #pragma multi_compile_fragment _ _ADDITIONAL_LIGHT_SHADOWS
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareDepthTexture.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareOpaqueTexture.hlsl"
            #include "Atmosphere.hlsl"

            TEXTURE2D(_Banks); SAMPLER(sampler_Banks);
            TEXTURE2D(_Detail); SAMPLER(sampler_Detail);
            TEXTURE2D(_ValleyWake); SAMPLER(sampler_ValleyWake);
            TEXTURE2D(_RiverViewA); SAMPLER(sampler_RiverViewA);
            TEXTURE2D(_RiverViewB); SAMPLER(sampler_RiverViewB);
            float4x4 _RiverProjectionA, _RiverProjectionB;
            float4 _RiverEyeA, _RiverEyeB;
            float _ValleySeconds, _ValleyWakeOn;
            CBUFFER_START(UnityPerMaterial)
                float _Still;
            CBUFFER_END

            struct Varying
            {
                float4 clip : SV_POSITION;
                float3 world : TEXCOORD0;
                float2 gradient : TEXCOORD1;
                float2 uv : TEXCOORD2;
                float depth : TEXCOORD3;
            };

            float4 Waterline(float2 uv)
            {
                float fade = smoothstep(0,.04,min(uv.y,1-uv.y));
                float4 bank = SAMPLE_TEXTURE2D_LOD(_Banks,sampler_Banks,uv,0);
                return lerp(float4(0,1,.5,.23),bank,fade);
            }

            // Dispersive wave trains. The vector contains height and its x,z
            // derivatives so specular motion and the displaced silhouette agree.
            float3 Wave(float2 p, float2 direction, float lengthM, float height, float phase)
            {
                float k = 6.2831853 / lengthM;
                float a = dot(direction,p) * k + _ValleySeconds * sqrt(9.81*k) + phase;
                float s,c;
                sincos(a,s,c);
                return float3(height*s, height*k*c*direction);
            }

            Varying Vertex(float3 position : POSITION)
            {
                Varying o;
                float3 world = TransformObjectToWorld(position);
                float2 p = world.xz;
                float2 uv = (p + float2(10,34)) * float2(.05,.0125);
                o.uv = uv;
                float4 bank = Waterline(uv);
                float fade = smoothstep(0, .045, min(uv.y,1-uv.y));
                float t = _ValleySeconds;
                float2 phase = p + float2(.065*sin(p.y*.82 + t*.55), t*.64 + .15*sin(p.x*1.76));
                float3 train = Wave(phase,float2(.23,.973),3.17,.038,0) +
                               Wave(phase,float2(-.55,.835),1.62,.015,1.84) +
                               Wave(phase,float2(.81,.586),1.04,.008,3.11) +
                               Wave(phase,float2(-.105,.994),.68,.005,.86);
                float3 wake = SAMPLE_TEXTURE2D_LOD(_ValleyWake,sampler_ValleyWake,uv,0).rgb * _ValleyWakeOn;
                float3 total = train * (.32 + .68 * smoothstep(.01,.58,bank.g)) + wake;
                total *= (1-_Still) * fade;
                world.y += total.x;
                o.world = world;
                // Keep analytical slopes independent of the contact field. Enabling
                // a local splash must not flatten the rest of the river for 9 s.
                o.gradient = train.yz * (.32 + .68 * smoothstep(.01,.58,bank.g)) * fade;
                o.clip = TransformWorldToHClip(world);
                o.depth = -TransformWorldToView(world).z;
                return o;
            }

            float4 Current(float2 p, float2 flow, float phase, float cycle)
            {
                float t = (phase-.5) * cycle;
                float2 q = p - flow * t;
                float4 river = SAMPLE_TEXTURE2D(_Detail,sampler_Detail,q*float2(.117,.28));
                float4 capillary = SAMPLE_TEXTURE2D(_Detail,sampler_Detail,
                    float2(q.x+q.y*.34, q.y-q.x*.41+_ValleySeconds*.17) * float2(.40,.66));
                return float4((river.rg-.5)*.14+(capillary.rg-.5)*.08,
                    (river.b-.5)*1.38 + (capillary.b-.5)*.51 + .5, capillary.a);
            }

            float3 Reflected(float3 world, float3 normal, float3 v, float foam)
            {
                float3 ray = reflect(-v, normal);
                float3 farSky = Dusk(ray, 1.6);
                float3 da = _WorldSpaceCameraPos - _RiverEyeA.xyz;
                float3 db = _WorldSpaceCameraPos - _RiverEyeB.xyz;
                bool overhead = _RiverEyeA.w > .5 && dot(da,da)<.05;
                if (!overhead && !(_RiverEyeB.w > .5 && dot(db,db)<.05)) return farSky;
                float3 planeRay = float3(-v.x,v.y,-v.z);
                float3 offset = (ray - planeRay) * min(6.4, .11 * distance(world,_WorldSpaceCameraPos) + 2.1);
                float4 projected = float4(world + clamp(offset, -2.16,2.16), 1);
                float4 clip = overhead ? mul(_RiverProjectionA,projected) : mul(_RiverProjectionB,projected);
                float2 uv = .5 + .5*clip.xy / max(.00001,clip.w);
                float2 edge = min(uv,1-uv);
                float valid = smoothstep(0,.028,min(edge.x,edge.y)) * step(.001,clip.w);
                float roughness = (1 - _Still) * (.65 + foam * 2.9 + .45 * saturate(1-v.y));
                float3 reflected = overhead
                    ? SAMPLE_TEXTURE2D_LOD(_RiverViewA,sampler_RiverViewA,uv,roughness).rgb
                    : SAMPLE_TEXTURE2D_LOD(_RiverViewB,sampler_RiverViewB,uv,roughness).rgb;
                return lerp(farSky, reflected, valid);
            }

            float3 Refracted(float2 uv, float depth, float3 n, float3 v, float shadow, float light, float caustic, out float path)
            {
                float bottom = LinearEyeDepth(SampleSceneDepth(uv), _ZBufferParams);
                float thickness = max(0, bottom-depth);
                float2 shift = TransformWorldToViewDir(float3(n.x,0,n.z), false).xy;
                float2 query = saturate(uv + shift * float2(.67,1) * min(.079,thickness*.33/max(1,depth)));
                float through = LinearEyeDepth(SampleSceneDepth(query), _ZBufferParams);
                // Reject offsets that cross the silhouette of a foreground bank.
                if (through <= depth + .025) { query = uv; through = bottom; }
                path = clamp(through-depth,0,12);
                float3 absorption = exp(-float3(.99,.405,.32)*path);
                float3 bed = SampleSceneColor(query) * float3(.61,.85,.92) * (1+caustic*shadow*1.8);
                float3 scattering = lerp(float3(.011,.057,.073),float3(.032,.161,.177),shadow);
                scattering *= lerp(.58,1.38,light) * (.59+.41*saturate(dot(n,v)));
                scattering += float3(.075,.144,.12) * caustic * shadow * exp(-.37*path);
                return absorption * bed + (1-absorption) * scattering;
            }

            half4 Fragment(Varying i) : SV_Target
            {
                float2 p = i.world.xz;
                float2 uv = GetNormalizedScreenSpaceUV(i.clip);
                float4 bank = Waterline(i.uv);
                float metres = bank.g * 4;
                float2 flow = bank.ba * 4 - 2;
                float nearBank = 1-smoothstep(.04,1.37,metres);
                float t = _ValleySeconds;
                float4 meander = SAMPLE_TEXTURE2D(_Detail,sampler_Detail,
                    float2(p.x*.074,p.y*.062+t*.059));
                flow += (meander.rg-.5)*(.12+.44*nearBank);
                float phase = frac(t*.415 + .16*meander.b);
                float4 a = Current(p,flow,phase,2.41);
                float4 b = Current(p,flow,frac(phase+.5),2.41);
                float4 fine = lerp(b,a,1-abs(2*phase-1));
                float4 wake = SAMPLE_TEXTURE2D_LOD(_ValleyWake,sampler_ValleyWake,i.uv,0) * _ValleyWakeOn;
                wake *= smoothstep(0,.04,min(i.uv.y,1-i.uv.y));
                float2 slope = i.gradient + wake.gb
                             + fine.xy * (1.2+nearBank+1.41*wake.a);
                slope *= 1 - _Still;
                float3 n = normalize(float3(-slope.x,1,-slope.y));
                float3 v = GetWorldSpaceNormalizeViewDir(i.world);
                float4 coord = TransformWorldToShadowCoord(i.world, false);
                Light sun = GetMainLight(coord, true, false);
                float shadow = lerp(sun.shadowAttenuation,1,GetMainLightShadowFade(i.world));
                // Advect strands of entrained air with the current. Slow eddies
                // collect beside projections and trail the narrowing upstream.
                // Transport thin rafts at the measured river speed. Use
                // overlapping phases to keep the bank shear bounded in time.
                float2 drift = flow - float2(0,-1.06);
                float2 q = p + float2(.44*(meander.b-.5),t*1.06) + slope*.24;
                float2 deflection = (meander.rg-.5)*.68 + (fine.xy*1.55);
                float2 uvA = q - drift * ((phase-.5)*2.41) + deflection;
                float2 uvB = q - drift * ((frac(phase+.5)-.5)*2.41) + deflection;
                float4 rafts = lerp(SAMPLE_TEXTURE2D(_Detail,sampler_Detail,uvB*float2(.132,.083)),
                                    SAMPLE_TEXTURE2D(_Detail,sampler_Detail,uvA*float2(.132,.083)),
                                    1-abs(2*phase-1));
                float4 silk = SAMPLE_TEXTURE2D(_Detail,sampler_Detail,q*float2(.175,.043));
                float4 swirl = SAMPLE_TEXTURE2D(_Detail,sampler_Detail,
                    (q + (silk.rg-.5)*.63 + float2(0,t*.26))*float2(.069,.065));
                float threads = saturate((silk.b-.43)*2.25 + (swirl.b-.44)*1.38 + .24*fine.w);
                float upstream = Waterline(i.uv + float2(0,.027)).g * 4;
                float eddy = (1-smoothstep(.02,2.45,upstream)) * saturate(metres - upstream);
                float caustic = saturate((1-abs(silk.b+fine.z-.92)*5.1)*.47+fine.w*.32);
                float irradiance = saturate(.48+.85*(swirl.b-.5)+.54*(fine.z-.5)+.37*(silk.b-.5)
                                           + dot(n.xz,sun.direction.xz)*.89);
                float path;
                float3 water = Refracted(uv,i.depth,n,v,shadow,irradiance,caustic,path);
                // Long, clear channels and aerated shallows stay visible
                // from above, where the steep view suppresses reflections.
                float channel = smoothstep(.28,.72,swirl.b*.58 + rafts.b*.42);
                water *= lerp(float3(.63,.75,.84),float3(1.32,1.18,1.07),channel);
                water += float3(.018,.041,.039)*eddy*(.34+threads);
                float3 reflection = Reflected(i.world,n,v,wake.a);
                float fresnel = .036 + .954*pow(1-saturate(dot(n,v)),5);
                float3 light = sun.color * shadow;
                float3 h = SafeNormalize(sun.direction+v);
                float glint = pow(saturate(dot(h,n)),740) * 4.36;
                glint += pow(saturate(dot(h,n)),48) * .14;
                float contact = 1-smoothstep(.03,.54,path);
                float waveFront = smoothstep(.065,.47,length(wake.gb)) * smoothstep(-.02,.19,wake.r);
                float trail = pow(saturate(wake.a),.71);
                float froth = saturate(nearBank*(.17+.52*meander.z) + trail*.78 + contact*.47
                                      + waveFront*.57 + eddy*.48);
                // Separate floating bubbles from submerged milkiness.
                // Resolve torn pocket edges with the filtered Voronoi seams.
                float patchiness = smoothstep(.29,.68,rafts.b*.68 + silk.b*.32);
                float filament = saturate((fine.z-.43)*2.55+fine.w*.51+threads*.38);
                float lace = smoothstep(.48,.82,filament*.64 + patchiness*.61);
                float bubbles = saturate(.15 + .58*fine.w + .27*rafts.a + .48*lace);
                float foam = smoothstep(.115,.68,froth*(.13+.73*lace+.49*threads)) * bubbles;
                foam += (1-foam) * smoothstep(.49,.95,threads) * (.12+.48*eddy+.55*trail)*patchiness;
                foam *= (1-_Still);
                float3 spray = float3(.58,.71,.72)*(.35+shadow*.65+fine.w*.19+.17*irradiance);
                float3 color = lerp(water,reflection,fresnel) + light*glint;
                color += float3(.048,.083,.091) * trail * (1-_Still) * (.36+patchiness) * (1-fresnel);
                #if defined(_ADDITIONAL_LIGHTS)
                uint count = GetAdditionalLightsCount();
                for (uint index=0; index<count; ++index)
                {
                    Light lamp = GetAdditionalLight(index,i.world,half4(1,1,1,1),true);
                    float nh = saturate(dot(n,SafeNormalize(lamp.direction+v)));
                    float3 direct = lamp.color * lamp.distanceAttenuation * lamp.shadowAttenuation;
                    color += direct * (.089+7.5*pow(nh,171));
                    spray += direct * (.19 + .42*saturate(dot(n,lamp.direction)));
                }
                #endif
                color = lerp(color,spray,foam*.93);
                return half4(AerialPerspective(color,i.world,v),1);
            }
            ENDHLSL
        }
    }
}
