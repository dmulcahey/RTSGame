Shader "Crossing/RidgeImpulse"
{
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" "Queue"="Transparent+10" "RenderType"="Transparent" }
        Pass
        {
            Name "Contact"
            Blend SrcAlpha OneMinusSrcAlpha
            ZWrite Off
            Cull Off
            ZTest LEqual
            HLSLPROGRAM
            #pragma target 3.0
            #pragma vertex World
            #pragma fragment Surface
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            // Same stream in all four pools and the condition plume. Unity
            // supplies spin, age, opacity and the actual world-space motion.
            struct Interpolated
            {
                float4 position : SV_POSITION;
                half4 pigment : COLOR;
                half4 uv : TEXCOORD0;
            };

            Interpolated World(float3 position : POSITION, half4 pigment : COLOR, float4 uv : TEXCOORD0)
            {
                Interpolated o;
                o.position = TransformObjectToHClip(position);
                o.pigment = pigment;
                o.uv = half4(2 * uv.xy - 1, uv.z, uv.w);
                return o;
            }

            half4 Surface(Interpolated s) : SV_Target
            {
                half2 p = s.uv.xy;
                half spin = s.uv.z;
                half age = saturate(s.uv.w);
                half4 tint = s.pigment;
                half edge = clamp(max(fwidth(p.x), fwidth(p.y)) * .52h, .032h, .48h);
                if (abs(spin) > .001h)
                {
                    // Tumbling shell pieces. A clipped long face, dark break
                    // and thin return catch light as the fragment turns.
                    // Broad glazed panels roll clockwise. Dense lapped plates
                    // turn the other way and fold along a narrow raised seam.
                    half folded = step(spin, 0);
                    p.x *= sign(spin);
                    half ridge = p.y + lerp(.18h, .32h, folded) * p.x;
                    half ends = max(p.x - .80h, -.87h - p.x);
                    half bevel = max(dot(p, half2(.81h, .68h)) - .66h,
                                     dot(p, half2(-.60h, -.98h)) - .75h);
                    half d = max(max(ends, bevel), abs(ridge) - (lerp(.59h, .31h, folded) - .12h * p.x));
                    half section = 1 - smoothstep(-edge, edge, d);
                    half face = lerp(.53h, 1, smoothstep(-edge, edge, ridge + .19h));
                    face += folded * .58h * saturate(1 - abs(ridge) * 9);
                    half lip = saturate(1 - abs(d + .085h) * 8) * saturate(1 - 1.65h * age);
                    return half4(tint.rgb * face + half3(.25h, .23h, .17h) * lip, tint.a * section);
                }

                // Small, intense centre with a restrained optical skirt.
                // Transparent pressure and smoke puffs have no hot centre.
                half intensity = smoothstep(.50h, .85h, tint.a);
                half2 q = abs(p);
                half radial = dot(p, p);
                half halo = saturate(1 - radial);
                half core = saturate((.31h - radial) * 5);
                half rays = saturate(1 - min(q.x, q.y) * 13) * halo;
                half glint = saturate(.32h * halo * halo + core + .55h * rays);

                // The base of the dust spreads after contact. Four lobes
                // overlap, keeping the footprint soft at the outer edge.
                half2 offset = abs(p + half2(.09h, -.095h)) - half2(.31h, .22h);
                half wisps = saturate(1 - 2.9h * dot(offset, offset));
                half cloud = halo * (.64h + .36h * wisps) * smoothstep(-.035h, .24h, age);
                half mask = lerp(cloud, glint, intensity);
                return half4(tint.rgb * (1 + .21h * intensity * core), tint.a * mask);
            }
            ENDHLSL
        }
    }
}
