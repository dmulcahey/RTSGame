Shader "Crossing/ValleySpray"
{
    Properties
    {
        _Stone("Breakup grain", 2D) = "gray" {}
    }
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" "Queue"="Transparent" "RenderType"="Transparent" }
        Blend One OneMinusSrcAlpha
        Cull Off ZWrite Off
        Pass
        {
            Tags { "LightMode" = "UniversalForwardOnly" }
            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex Vertex
            #pragma fragment Fragment
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile_fragment _ _SHADOWS_SOFT _SHADOWS_SOFT_LOW _SHADOWS_SOFT_MEDIUM _SHADOWS_SOFT_HIGH
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
            #include "Atmosphere.hlsl"
            TEXTURE2D(_Stone); SAMPLER(sampler_Stone);
            TEXTURE2D(_ValleyWake); SAMPLER(sampler_ValleyWake);
            TEXTURE2D(_ValleySprayDetail); SAMPLER(sampler_ValleySprayDetail);
            float _ValleyCollapse, _ValleyQuality, _ValleyWakeOn;

            struct Particle
            {
                float3 origin : POSITION;
                float2 offset : TEXCOORD0;
                float4 dynamics : TEXCOORD1;
                float4 schedule : TEXCOORD2;
                half4 color : COLOR;
            };

            struct Varying
            {
                float4 clip : SV_POSITION;
                float2 offset : TEXCOORD0;
                float2 drift : TEXCOORD1;
                half4 color : COLOR;
                float2 phase : TEXCOORD2;
                float3 world : TEXCOORD3;
            };

            Varying Vertex(Particle p)
            {
                Varying o = (Varying)0;
                if (_ValleyCollapse < 0)
                {
                    o.clip = float4(-2, -2, 0, 1);
                    return o;
                }
                float age = _ValleyCollapse - p.schedule.x;
                float duration = p.schedule.y;
                float t = clamp(age, 0, duration);
                float life = t / duration;
                float size = p.schedule.z;
                float mode = p.schedule.w;
                bool drop = mode > .5 && mode < 1.5;
                bool spark = mode > 1.5 && mode < 2.5;
                bool plume = mode > 4.5;
                bool sheet = (mode > 2.5 && mode < 3.5) || plume;
                float3 velocity = p.dynamics.xyz;
                float3 center = p.origin + velocity * t;
                center.y -= .5 * p.dynamics.w * t * t;
                velocity.y -= p.dynamics.w * t;
                // Whole quads can be discarded. Dormant sheet vertices stay
                // on the waterline so a curling front never spans the screen.
                if (!sheet && (age <= 0 || life >= 1 || center.y < -4.12))
                {
                    o.clip = float4(-2, -2, 0, 1);
                    return o;
                }

                o.phase = float2(life, mode);
                o.color = p.color;
                o.offset = p.offset;
                Light sun = GetMainLight();
                sun.color *= RidgeSunWindow(center,sun.direction);
                float3 view = GetWorldSpaceNormalizeViewDir(center);
                float silver = pow(saturate(dot(-view, sun.direction)), 5);
                float3 light = sun.color * (.47 + silver * .98) + float3(.45, .57, .68);
                if (sheet)
                {
                    float h = p.offset.y;
                    if (plume)
                    {
                        // Each row is a different launch. The leading lip and
                        // its satellites share one arc, the tail sags behind.
                        float flight = max(0, t - .12 * (1 - h));
                        float lift = p.dynamics.y * lerp(.49, 1, h) - .5 * p.dynamics.w * flight;
                        center.xz = p.origin.xz + velocity.xz * flight * lerp(.67, 1, h);
                        center.y = p.origin.y + max(-.17, lift * flight);
                        o.color.a *= smoothstep(0, .052, flight) * (1 - smoothstep(.49, .98, life));
                        o.drift = float2(p.offset.x * .22 + size, h * .36 - t * .14);
                    }
                    else
                    {
                        center.xz = p.origin.xz + velocity.xz * t * (.13 + .87 * h * h);
                        center.z -= .64 * t;
                        center.y = lerp(p.origin.y, center.y, h);
                        o.color.a *= smoothstep(0, .054, t) * (1 - smoothstep(.22, .75, life));
                        o.drift = float2(p.offset.x * .87 + size, h * .41 - t * .32);
                    }
                    // Anchor the foot to the displacement the river actually
                    // draws. Once airborne the tip follows gravity alone.
                    float2 wakeUV = (center.xz + float2(10, 34)) * float2(.05, .0125);
                    float wake = SAMPLE_TEXTURE2D_LOD(_ValleyWake, sampler_ValleyWake, wakeUV, 0).r;
                    center.y += wake * _ValleyWakeOn * (1 - smoothstep(.04, .45, center.y - p.origin.y)) - .035;
                    o.world = center;
                    o.clip = TransformWorldToHClip(center);
                    return o;
                }

                float3 right = UNITY_MATRIX_I_V._m00_m10_m20;
                float3 up = UNITY_MATRIX_I_V._m01_m11_m21;
                float2 delta = p.offset;
                if (drop || spark)
                {
                    float3 forward = -UNITY_MATRIX_I_V._m02_m12_m22;
                    float3 relative = center - _WorldSpaceCameraPos;
                    float depth = max(.001, dot(relative, forward));
                    // Remove motion along this particle's viewing ray, including
                    // the perspective change for drops at the edge of the lens.
                    float3 projected = velocity - relative * (dot(velocity, forward) / depth);
                    float2 screenVelocity = float2(dot(projected, right), dot(projected, up));
                    float speed = length(screenVelocity);
                    float2 axis = speed > .001 ? screenVelocity / speed : float2(0, 1);
                    float metresPerPixel = 2 * depth / max(1, _ScaledScreenParams.y * abs(UNITY_MATRIX_P._m11));
                    float width = max(size, min(.089, .72 * metresPerPixel));
                    float lengthwise = width + speed * (spark ? .023 : .0087);
                    if (drop)
                    {
                        // A finite shutter stretches highlights along projected
                        // velocity. Suppress broad glints near a lens or apex.
                        width = min(width, max(.002, .00164 * _ScaledScreenParams.y * metresPerPixel));
                        lengthwise = min(width * 1.35 + speed * .0087, width * 11);
                        float glint = sin(t * 12.7 + dot(p.dynamics.xyz, float3(4.72, .83, 1.07)));
                        o.color.rgb *= light * (.84 + .31 * glint);
                        o.color.a *= (.32 + .68 * smoothstep(.42, 4.3, speed)) *
                                     smoothstep(.78, 3.2, depth);
                    }
                    delta = float2(-axis.y, axis.x) * p.offset.x * width + axis * p.offset.y * lengthwise;
                    o.color.a *= saturate(size / width) * smoothstep(0, .021, t) *
                                 (1 - smoothstep(spark ? .21 : .86, 1, life));
                }
                else
                {
                    float angle = p.origin.x * .47 + p.origin.z + t * sin(p.origin.x * 2.6) * .57;
                    float s, c;
                    sincos(angle, s, c);
                    delta = mul(float2x2(c, -s, s, c), delta) * size * (.22 + life * 1.44);
                    if (mode < .5) delta *= float2(1.21, .78);
                    o.drift = p.origin.xz * .19 + float2(.051 * t, -.086 * t);
                    o.color.rgb *= light;
                    o.color.a *= smoothstep(0, .19, t) * (1 - smoothstep(.26, 1, life));
                }
                o.world = center + right * delta.x + up * delta.y;
                o.clip = TransformWorldToHClip(o.world);
                return o;
            }

            half4 WaterMass(Varying i)
            {
                float2 uv = i.offset;
                float life = i.phase.x;
                bool plume = i.phase.y > 4.5;
                // Advect a second, finer sample through the first. Short
                // slope changes pick up light on the edges of torn water.
                half4 broad = SAMPLE_TEXTURE2D(_ValleySprayDetail, sampler_ValleySprayDetail, i.drift);
                float2 fold = i.drift * float2(3.24, 1.91) + (broad.rg - .5) * .065;
                half4 fine = SAMPLE_TEXTURE2D(_ValleySprayDetail, sampler_ValleySprayDetail,
                                             fold + life * float2(.06, -.27));
                half ridges = saturate(.5 + 2.51 * (broad.b - .5) + 1.9 * (fine.b - .5));
                half seams = saturate(broad.a * .52 + fine.a * .71);
                half rim = uv.y + (ridges - .5) * .29;
                half ends = smoothstep(0, plume ? .21 : .068, min(uv.x, 1 - uv.x));
                half holes = smoothstep(.02, .33, ridges + .34 - .31 * uv.y - .67 * life);
                half coverage = ends * holes * (1 - smoothstep(.84, 1.08, rim));
                if (plume) coverage *= smoothstep(-.054, .22, uv.y + (ridges - .5) * .23);
                half air = saturate(.12 + uv.y * .48 + ridges * .39 + seams * .53);

                float3 view = GetWorldSpaceNormalizeViewDir(i.world);
                float3 face = SafeNormalize(cross(ddx(i.world), ddy(i.world)));
                float2 slope = (broad.rg - .5) * 1.26 + (fine.rg - .5) * .64;
                float3 normal = SafeNormalize(face + float3(slope.x, slope.y, slope.y * .71 - slope.x * .42));
                float3 ray = reflect(-view, normal);
                Light sun = GetMainLight(TransformWorldToShadowCoord(i.world, true), true, true);
                sun.color *= RidgeSunWindow(i.world,sun.direction);
                half shade = lerp(sun.shadowAttenuation, 1, GetMainLightShadowFade(i.world));
                half edge = 1 - saturate(abs(dot(normal, view)));
                half scatter = pow(saturate(dot(-view, sun.direction)), 4);
                half glint = pow(saturate(dot(ray, sun.direction)), 39);
                half wrap = .19 + .42 * abs(dot(sun.direction, normal)) + scatter * .49;
                half3 light = half3(.29, .4, .48) + sun.color * wrap * shade;
                half3 body = lerp(half3(.048, .24, .27), i.color.rgb * 1.13, air);
                half3 reflection = Dusk(ray, 2.35 + air * 1.43);
                half3 color = lerp(body * light, reflection, (.076 + edge * edge * .52) * (1 - .68 * air));
                color += sun.color * shade * (.16 * seams * air + 1.87 * glint);
                half alpha = i.color.a * coverage * (.38 + air * .61);
                return half4(color * alpha, alpha);
            }

            half4 Fragment(Varying i) : SV_Target
            {
                float life = i.phase.x;
                float mode = i.phase.y;
                float2 uv = i.offset;
                float d = dot(uv, uv);
                half3 color = i.color.rgb;
                half alpha = i.color.a;
                if ((mode > 2.5 && mode < 3.5) || mode > 4.5) return WaterMass(i);
                if (mode > .5 && mode < 1.5)
                {
                    // A translucent thread with one bright leading facet. The
                    // narrow trailing edge follows velocity even on descent.
                    half head = smoothstep(-1, .56, uv.y);
                    half taper = .54 + .41 * head;
                    half filament = 1 - smoothstep(.13, taper, abs(uv.x));
                    half highlight = (1 - smoothstep(.04, .51, abs(uv.x - .21))) * head;
                    alpha *= filament * smoothstep(-1, -.04, uv.y) * (1 - smoothstep(.4, 1, uv.y));
                    color *= .63 + .75 * highlight;
                }
                else if (mode > 1.5 && mode < 2.5)
                {
                    float core = 1 - smoothstep(0, .35, d);
                    alpha *= 1 - smoothstep(.09, 1, d);
                    color = lerp(color, half3(1, .81, .32), core * (1 - life));
                    color *= (1.58 + 4.64 * core) * (1 - .81 * life);
                    return half4(color * alpha, alpha * .31);
                }
                else if (mode < .5)
                {
                    float2 warp = i.drift + uv * float2(.25, .18);
                    half4 eddy = SAMPLE_TEXTURE2D(_ValleySprayDetail, sampler_ValleySprayDetail, warp);
                    half4 curl = SAMPLE_TEXTURE2D(_ValleySprayDetail, sampler_ValleySprayDetail,
                        warp.yx * 2.47 + .074 * (eddy.rg - .5) + life * float2(-.29, .14));
                    half density = saturate(.41 + 2.9 * (eddy.b - .5) + 2.4 * (curl.b - .5));
                    half wisp = smoothstep(.03, .73, density - .36 * d);
                    alpha *= wisp * (1 - smoothstep(.13, 1, d));
                    color *= .81 + .36 * density;
                }
                else
                {
                    float2 grainUV = i.drift + uv * .146;
                    float grain = SAMPLE_TEXTURE2D(_Stone, sampler_Stone, grainUV).r;
                    if (_ValleyQuality > .5)
                        grain = .68 * grain + .32 * SAMPLE_TEXTURE2D(_Stone, sampler_Stone,
                            grainUV.yx * 3.38 + life * float2(.13, -.33)).g;
                    float noise = smoothstep(.034, .384, grain);
                    float density = saturate(1 - d + (noise - .5) * .77);
                    alpha *= density * (1 - smoothstep(.53, 1, d));
                    color *= .71 + noise * .49;
                }
                return half4(color * alpha, alpha);
            }
            ENDHLSL
        }
    }
}
