Shader "Crossing/ValleySurface"
{
    Properties
    {
        _Stone("River rock", 2D) = "gray" {}
        _Asphalt("Asphalt", 2D) = "gray" {}
        _Plate("Deck", 2D) = "gray" {}
        _Soil("Sediment", 2D) = "grey" {}
        [Normal] _StoneBump("Stone relief", 2D) = "bump" {}
        _StoneRough("Stone roughness", 2D) = "grey" {}
        [Normal] _AsphaltBump("Asphalt relief", 2D) = "bump" {}
        _AsphaltRough("Asphalt roughness", 2D) = "grey" {}
        [Normal] _SoilBump("Soil relief", 2D) = "bump" {}
        _SoilRough("Soil roughness", 2D) = "grey" {}
        [Normal] _PlateBump("Plate relief", 2D) = "bump" {}
        _PlateRough("Plate roughness", 2D) = "grey" {}
        _Surface("Surface", Float) = 0
    }
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" "RenderType"="Opaque" "Queue"="Geometry" }
        Pass
        {
            Name "Valley"
            Tags { "LightMode"="UniversalForwardOnly" }
            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex Vertex
            #pragma multi_compile _ _ADDITIONAL_LIGHTS
            #pragma multi_compile_fragment _ _ADDITIONAL_LIGHT_SHADOWS
            #pragma fragment Fragment
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile_fragment _ _SHADOWS_SOFT _SHADOWS_SOFT_LOW _SHADOWS_SOFT_MEDIUM _SHADOWS_SOFT_HIGH
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
            #include "Atmosphere.hlsl"

            struct Input
            {
                float3 local : POSITION;
                float3 normal : NORMAL;
                float4 color : COLOR;
                float4 edges : TEXCOORD0;
            };

            struct Varying
            {
                float4 clip : SV_POSITION;
                float3 world : TEXCOORD0;
                half3 normal : TEXCOORD1;
                half4 color : COLOR;
                float3 local : TEXCOORD2;
                half3 localNormal : TEXCOORD3;
                float4 edges : TEXCOORD4;
            };

            CBUFFER_START(UnityPerMaterial)
                float _Surface;
            CBUFFER_END

            float _ValleyQuality, _ValleySeconds, _ValleyCollapse;

            Varying Vertex(Input v)
            {
                Varying o;
                o.world = TransformObjectToWorld(v.local);
                if (_Surface > 2.5)
                {
                    float weight = saturate(v.edges.x);
                    float wind = sin(dot(o.world.xz,float2(.66,.43)) + 1.76 * _ValleySeconds);
                    o.world.xz += float2(.051,.019) * weight * (wind + .37 * sin(_ValleySeconds * 3 + o.world.y * 1.6));
                }
                o.clip = TransformWorldToHClip(o.world);
                o.normal = TransformObjectToWorldNormal(v.normal);
                o.color = v.color;
                o.local = v.local;
                o.localNormal = v.normal;
                o.edges = v.edges;
                return o;
            }

            TEXTURE2D(_Stone); SAMPLER(sampler_Stone);
            TEXTURE2D(_Asphalt); SAMPLER(sampler_Asphalt);
            TEXTURE2D(_Plate); SAMPLER(sampler_Plate);
            TEXTURE2D(_StoneBump); TEXTURE2D(_StoneRough);
            TEXTURE2D(_AsphaltBump); TEXTURE2D(_AsphaltRough);
            TEXTURE2D(_SoilBump); TEXTURE2D(_SoilRough);
            TEXTURE2D(_PlateBump); TEXTURE2D(_PlateRough);
            TEXTURE2D(_Soil);

            float Stripe(float distanceToLine, float width, float aa)
            {
                return saturate((width - abs(distanceToLine)) / aa + .5) * saturate(2 * width / aa);
            }

            float RoadDistance(float2 p, float z)
            {
                float x = abs(p.x);
                float approach = z - 4.85;
                float bypass = max(abs(x - 18.5) - 3.35, abs(p.y - 13) - 13);
                // Rounded junctions where the approach meets the bypass.
                float j = saturate(.5 + .5 * (approach - bypass) / 3);
                return lerp(approach, bypass, j) - 3 * j * (1 - j);
            }

            float3 Apron(float2 p, out float paved, out float wetness)
            {
                float2 aa = max(.002, fwidth(p));
                float edge = max(aa.x, aa.y);
                float x = abs(p.x);
                float bend = max(0, x - 51);
                float center = p.y - .0038 * bend * bend;
                float z = min(abs(center), abs(center - 26));
                float ramp = RoadDistance(p, z);
                float relay = length(p - float2(32, -7));
                float yard = length((p - float2(-25, -4)) * float2(.83, 1));
                float fine = SAMPLE_TEXTURE2D(_Stone, sampler_Stone, p * .168).r;
                float3 gravel = SAMPLE_TEXTURE2D(_Stone, sampler_Stone, p * .046 + fine * .032).rgb;
                float seam = SAMPLE_TEXTURE2D(_Stone, sampler_Stone,
                                            float2(p.y + p.x * .37, p.x - p.y * .37) * .011).r;
                float dust = SAMPLE_TEXTURE2D(_Asphalt, sampler_Asphalt, p * .121).r;
                float wear = saturate((dust * 1.45 + fine - .18) * 3.4);
                float flood = saturate((seam - .17) * 4 + .12);
                float runoff = seam * 1.8 + fine * .33 - .46;
                float3 soil = lerp(float3(.55, .81, .94), float3(1.15, .98, 1.16), flood) * gravel;
                soil *= .57 + 1.95 * fine;
                float moss = saturate((gravel.r - .15) * 6 + runoff - .24);
                soil = lerp(soil, float3(.1, .112, .068) * (fine * 3 + .26), moss);
                float silt = SAMPLE_TEXTURE2D(_Stone, sampler_Stone, p * .0017 + seam * .04).r;
                float2 wind = p * .016 + float2(runoff, seam) * .095;
                float banks = SAMPLE_TEXTURE2D(_Stone, sampler_Stone, wind).r;
                float wet = smoothstep(.08, .24, banks + .48 * seam - .04 * runoff);
                soil *= lerp(float3(.47, .72, .81), float3(.9, 1.05, .86), wet) * (.69 + .82 * silt);

                float pad = min(relay - 6.5, yard - 6.4);
                float shoulderFade = 1 - smoothstep(98, 163, x + (gravel.r - .22) * 38);
                float asphalt = (1 - smoothstep(-.34, .38, min(ramp + runoff, pad))) * shoulderFade;
                float groove = Stripe(z - 2.07, .52, edge) + Stripe(z - .88, .46, edge);
                float3 lane = float3(.075, .095, .111) * (.5 + 7 * dust + .34 * fine);
                lane *= 1 + .13 * wear - .12 * groove;
                float apron = 1 - smoothstep(-.065, .065, pad);
                lane = lerp(lane, float3(.152, .159, .159) * (.78 + dust * 3.6), apron);
                float2 joints = abs(frac((p + 2) * .25) - .5) * 4;
                lane *= 1 - apron * .42 * Stripe(min(joints.x, joints.y), .017, edge);

                // Drained shoulders, staggered lane markers and chevrons. Their
                // width stays in metres and fades out below a screen pixel.
                float divider = Stripe(z, .051, aa.y) *
                                (1 - smoothstep(.64, .69, abs(frac(x * .25 + .11) - .5) * 2));
                float border = Stripe(ramp + .91, .074, edge);
                float drainage = Stripe(ramp + .29, .11, edge);
                float slots = Stripe(frac((x + p.y) * 4.7) - .5, .19, edge * 4.7);
                float crossing = saturate(abs(x - 18.5) - 2.8);
                float shoulder = Stripe(ramp + 1.19, .043, edge);
                float chevron = Stripe(abs(frac((x + z * .66) * .7) - .5), .108, edge) *
                                 Stripe(z - 3.61, .24, edge) * crossing;
                float circle = Stripe(relay - 5.35, .087, edge) + Stripe(yard - 5.86, .046, edge);
                float ring = Stripe(relay - 6.04, .056, edge) + Stripe(yard - 6.13, .105, edge);
                float threshold = Stripe(x - 12.12, .73, aa.x) * Stripe(z - 1.81, 1.35, aa.y) *
                                  Stripe(frac(z * 1.49) - .5, .15, aa.y * 1.49);
                float warning = saturate(shoulder + chevron + ring + threshold * .91);
                float paint = saturate(divider * crossing + border + circle);
                float clear = (1 - smoothstep(80, 126, x)) * (.46 + .54 * wear);
                lane *= 1 - (.33 + slots * .52) * drainage;
                lane = lerp(lane, float3(.81, .41, .094), warning * clear);
                lane = lerp(lane, float3(.74, .75, .68), paint * clear * .83);
                float3 color = lerp(soil, lane, asphalt);
                // Transport treads have worn two curved tracks in the gravel
                // where the relief column joins the west apron.
                float tread = abs(p.y + 8.5 + 4.7 * sin(p.x * .1 + 1.4));
                float track = Stripe(tread - 1.34, .33, edge) * smoothstep(0, 10, -35 - p.x) *
                              (1 - smoothstep(55, 76, -p.x)) * (1 - asphalt);
                float notch = Stripe(frac((p.x + abs(tread - 1.34) * .65) * 2.6) - .5, .18, edge * 2.6);
                color *= 1 - track * (.18 + .18 * notch);
                float occlusion = smoothstep(3.3, 5.23, relay) * .57 + .43;
                occlusion *= .78 + .22 * smoothstep(10, 11.1, x);
                paved = asphalt;
                float3 sediment = SAMPLE_TEXTURE2D(_Soil,sampler_Stone, p * .258 + float2(.44,.08)).rgb;
                color = lerp(color, color * .28 + sediment * float3(.93, .98, .90), .74 * (1-asphalt));
                float pockets = SAMPLE_TEXTURE2D(_Stone,sampler_Stone, p * .045 + float2(.1,.38)).r;
                wetness = smoothstep(.155,.26, pockets + .19 * fine + .12 * flood);
                wetness = saturate(wetness * (.52 + .38 * asphalt) + .25 * groove * asphalt);
                // The shoulders drain better than the deep wheel grooves.
                // Keep broad wet highlights broken at longer mip distances.
                float runoffBand = smoothstep(.044,.19,banks+.36*seam-.15*fine);
                wetness *= lerp(.38,1,runoffBand) * lerp(.78,1,saturate(groove+apron));
                color *= 1 - .44 * wetness;
                return color * occlusion;
            }

            float2 DominantUV(float3 p, float3 n)
            {
                float3 weights = abs(n);
                if (weights.y >= max(weights.x, weights.z)) return p.xz;
                return weights.x > weights.z ? p.zy : p.xy;
            }

            // The sections rotate on release. Use the local UV gradients
            // so the scanned tangent frame follows the steel as it falls.
            float3 Relief(float3 p, float2 uv, float3 n, float3 tangentNormal, float amount)
            {
                float3 dp1 = ddx(p), dp2 = ddy(p);
                float2 du1 = ddx(uv), du2 = ddy(uv);
                float3 a = cross(dp2,n), b = cross(n,dp1);
                float3 tangent = a * du1.x + b * du2.x;
                float3 bitangent = a * du1.y + b * du2.y;
                float gain = rsqrt(max(1e-16, max(dot(tangent,tangent),dot(bitangent,bitangent))));
                return normalize(n + (tangent * tangentNormal.x + bitangent * tangentNormal.y) * gain * amount);
            }

            half4 Fragment(Varying i) : SV_Target
            {
                float3 n = normalize(i.normal);
                float3 v = GetWorldSpaceNormalizeViewDir(i.world);
                float3 albedo = i.color.rgb;
                float roughness = .78, metal = 0, wetness = 0;
                float emission = i.color.a;
                // Moisture retained above the waterline breaks up across
                // seams. Splash darkening only starts on observed impact.
                float rise = max(0, _ValleyCollapse - .55);
                float reach = smoothstep(0,.7,rise) * exp(-.058*rise)
                            * (1 - smoothstep(5.2,10,abs(i.world.z)));
                float2 uv = DominantUV(i.local, i.localNormal);
                UNITY_BRANCH
                if (_Surface < .5)
                {
                    float paved;
                    albedo = i.color.rgb * Apron(i.world.xz, paved, wetness);
                    float2 s = i.world.xz * .258 + float2(.44,.08), t = i.world.xz * .121;
                    float3 gravelN = UnpackNormal(SAMPLE_TEXTURE2D(_SoilBump,sampler_Stone,s));
                    float3 laneN = UnpackNormal(SAMPLE_TEXTURE2D(_AsphaltBump,sampler_Stone,t));
                    float3 relief = lerp(gravelN, laneN, paved);
                    n = normalize(n + float3(relief.x,0,relief.y) * lerp(.86,.62,paved) * (1-.93*wetness));
                    float grit = SAMPLE_TEXTURE2D(_SoilRough,sampler_Stone,s).r;
                    float road = SAMPLE_TEXTURE2D(_AsphaltRough,sampler_Stone,t).r;
                    roughness = lerp(.31 + .63 * lerp(grit,road,paved), .122, wetness);
                }
                else if (_Surface < 1.5)
                {
                    float3 vein = SAMPLE_TEXTURE2D(_Stone, sampler_Stone, uv * .214).rgb;
                    float3 grit = SAMPLE_TEXTURE2D(_Stone, sampler_Stone, uv.yx * .57).rgb;
                    float damp = 1 - smoothstep(-4.2,-3.32+1.55*reach,i.world.y-.81*grit.r);
                    float open = smoothstep(-4.21, -.31, i.world.y);
                    albedo *= (vein + grit * .47) * float3(1.45, 2.06, 2.92) * (.41 + open * .68);
                    albedo *= lerp(1, .51, damp);
                    roughness = lerp(.22 + .63*SAMPLE_TEXTURE2D(_StoneRough,sampler_Stone,uv*.214).r,.165,damp);
                    n = Relief(i.world, uv, n, UnpackNormal(SAMPLE_TEXTURE2D(_StoneBump,sampler_Stone,uv*.214)), .96);
                }
                else if (_Surface < 2.5)
                {
                    bool concrete = i.color.a > .002 && i.color.a < .006;
                    float3 tile = SAMPLE_TEXTURE2D(_Plate, sampler_Plate, uv * .49).rgb;
                    float oxidized = saturate((tile.r - tile.b - .035) * 10);
                    float sheen = saturate((tile.g + tile.r) * 3.45);
                    albedo *= .61 + 2.8 * tile.r + .34 * sheen;
                    albedo = lerp(albedo, float3(.16, .049, .009), oxidized * .22);
                    float2 edges = min(i.edges.xy, i.edges.zw);
                    float clearance = min(edges.x, edges.y);
                    float visible = smoothstep(.002, .027, min(i.edges.x + i.edges.z, i.edges.y + i.edges.w));
                    float bright = Stripe(clearance, .009, max(.002, fwidth(clearance))) * visible;
                    albedo = lerp(albedo, float3(.56, .61, .64), bright * (.32 + .47 * sheen));
                    float coated = smoothstep(.015,.22, abs(i.color.r - i.color.b));
                    metal = lerp(.66, .056, coated) * (1 - .55 * oxidized);
                    metal = lerp(metal, .91, bright);
                    float finish = SAMPLE_TEXTURE2D(_PlateRough,sampler_Stone,uv*.49).r;
                    roughness = clamp(.128 + .57 * finish + .15 * oxidized - bright * .18, .13, .82);
                    n = Relief(i.world, uv, n, UnpackNormal(SAMPLE_TEXTURE2D(_PlateBump,sampler_Stone,uv*.49)), .57);
                    float stain = SAMPLE_TEXTURE2D(_Stone,sampler_Stone,uv * float2(.63,.14)).r;
                    float waterMark = -3.81 + 1.26*stain + reach*(1.61 + 1.24*stain);
                    wetness = 1-smoothstep(waterMark-.22,waterMark+.28,i.world.y);
                    if (concrete)
                    {
                        float2 wall = uv*.59;
                        float3 cement = SAMPLE_TEXTURE2D(_Asphalt,sampler_Asphalt,wall).rgb;
                        float grain = saturate(dot(cement,float3(.26,.57,.17))*3.4);
                        float casting = Stripe(frac(i.local.y*.818)-.5,.007,
                                                max(.002,fwidth(i.local.y)*.818));
                        albedo = i.color.rgb * (.46+.89*grain+.42*stain) * (1-.51*casting);
                        albedo *= lerp(1,float3(.46,.67,.48),saturate(stain*2)*wetness);
                        float3 pits = UnpackNormal(SAMPLE_TEXTURE2D(_AsphaltBump,sampler_Stone,wall));
                        n = Relief(i.world,uv,normalize(i.normal),pits,.54);
                        roughness = .51+.39*SAMPLE_TEXTURE2D(_AsphaltRough,sampler_Stone,wall).r;
                        metal = emission = 0;
                    }
                    albedo *= 1-.46*wetness;
                    roughness = lerp(roughness,.12+.21*finish,wetness);
                }
                else
                {
                    // Backlit narrow leaves.
                    albedo *= .88 + .25 * saturate(i.world.y);
                    n = normalize(n + float3(0, 1.21, 0));
                }

                float4 coord = TransformWorldToShadowCoord(i.world, false);
                Light sun = GetMainLight(coord, true, false);
                float shadow = lerp(sun.shadowAttenuation, 1, GetMainLightShadowFade(i.world));
                float3 ambient = lerp(float3(.10,.091,.078),float3(.205,.294,.382),.5+.5*n.y);
                ambient = lerp(ambient, clamp(SampleSH(n),.045,.89), .35);
                // Cool reflected sky under the span, warm indirect road light
                // on the structure above. Both use the animated surface normal.
                float facingGround = saturate(.52-.52*n.y);
                float pool = (1-smoothstep(7,12,abs(i.world.x)))*(1-smoothstep(-1.7,2.5,i.world.y));
                ambient += facingGround * lerp(float3(.115,.077,.039),float3(.049,.154,.164),pool);
                float2 cloud = i.world.xz * .0032 + float2(_ValleySeconds * .00085, 0);
                float shade = SAMPLE_TEXTURE2D(_Stone, sampler_Stone, cloud).r;
                float lightWell = smoothstep(.074,.20,shade+.078*exp(-.0018*dot(i.world.xz,i.world.xz)));
                sun.shadowAttenuation = shadow * lerp(.55,1,lightWell);
                float3 dx = ddx(n), dy = ddy(n);
                roughness = sqrt(saturate(roughness * roughness + min(.091,.145*(dot(dx,dx)+dot(dy,dy)))));
                BRDFData finish = InitializeBRDFData(albedo, metal, 0, 1-roughness, 1, false, false);
                float fresnel = Pow4(1 - saturate(dot(n,v)));
                float3 env = Dusk(reflect(-v,n), 7 * roughness * (1.7 - .7 * roughness));
                float3 lit = EnvironmentBRDF(finish, ambient, env, fresnel);
                lit += LightingPhysicallyBased(finish, sun, n, v, true, false);
                #if defined(_ADDITIONAL_LIGHTS)
                uint count = GetAdditionalLightsCount();
                for (uint index = 0; index < count; ++index)
                {
                    Light lamp = GetAdditionalLight(index, i.world, half4(1,1,1,1), true);
                    if (lamp.distanceAttenuation > .0001)
                        lit += LightingPhysicallyBased(finish, lamp, n, v, true, false);
                }
                #endif
                if (_Surface > 2.5)
                    lit += albedo * sun.color * (.09 + .51 * pow(saturate(dot(-v,sun.direction)), 5)) * shadow;
                float red = saturate((i.color.r - i.color.g - .91) * 16);
                float signal = 5.3 + red * (.86 * sin(8 * _ValleySeconds) - .42);
                lit = lerp(lit, i.color.rgb * signal, emission);
                return half4(AerialPerspective(lit, i.world, v), 1);
            }
            ENDHLSL
        }

        Pass
        {
            Name "ShadowCaster"
            Tags { "LightMode"="ShadowCaster" }
            ZWrite On ColorMask 0
            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex ShadowVertex
            #pragma multi_compile_vertex _ _CASTING_PUNCTUAL_LIGHT_SHADOW
            #pragma fragment ShadowFragment
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Shadows.hlsl"
            float3 _LightDirection;
            float3 _LightPosition;
            float4 ShadowVertex(float3 p : POSITION, float3 n : NORMAL) : SV_POSITION
            {
                float3 world = TransformObjectToWorld(p);
                #if defined(_CASTING_PUNCTUAL_LIGHT_SHADOW)
                    float3 lightDir = SafeNormalize(_LightPosition - world);
                #else
                    float3 lightDir = _LightDirection;
                #endif
                float3 biased = ApplyShadowBias(world, TransformObjectToWorldNormal(n), lightDir);
                return ApplyShadowClamping(TransformWorldToHClip(biased));
            }
            half4 ShadowFragment() : SV_Target { return 0; }
            ENDHLSL
        }
        UsePass "Universal Render Pipeline/Lit/DepthOnly"
        UsePass "Universal Render Pipeline/Lit/DepthNormals"
    }
}
