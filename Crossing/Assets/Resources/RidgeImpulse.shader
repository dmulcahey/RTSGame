Shader "Crossing/RidgeImpulse"
{
    Properties
    {
        [HideInInspector] _Ribbon ("Resolved exposure", Float) = 0
        [HideInInspector] _RidgeLineSpan ("Diagnostic line UV span", Vector) = (1,1,0,0)
    }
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

            CBUFFER_START(UnityPerMaterial)
                float _Ribbon;
                float4 _RidgeLineSpan;
            CBUFFER_END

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
                // Batched traces and all particles already own their UVs.
                o.uv = half4(2 * (uv.xy * _RidgeLineSpan.xy) - 1, uv.z, uv.w);
                return o;
            }

            // The two endpoints stay at their awarded positions. U is measured
            // in scaled metres from the live port. A shallow angle can put the
            // entire line inside a pixel, so integrate the hot edge separately.
            half4 Exposure(half2 uv, half4 tint)
            {
                // Signed tiling identifies the actual mount independently of
                // heat colour. Cutwater has a warm lip and a cool wake.
                half travel = uv.x * .5h + .5h;
                half x = abs(travel);
                half bronze = step(travel, -.0001h);
                // Signed V marks a Heavy. Fold it back around the bore
                // before shading so both sides have identical coverage.
                half v = uv.y * .5h + .5h;
                half heavy = step(v, -.0001h);
                half y = abs(2 * abs(v) - 1);
                half edge = clamp(.5h * fwidth(uv.y), .045h, .62h);
                half age = 1 - tint.a;
                // A broad white release at the lip versus a sharp hot knot
                // ahead of a narrow rail. Both expose the full resolved ray
                // immediately. Only residual brightness changes along it.
                half throat = saturate(1 - abs(x - .052h) * 4.2h);
                half needle = saturate(1 - abs(x - .191h) * 3.55h);
                half release = saturate(1 - abs(x - .24h) * 1.55h);
                half flare = lerp(lerp(throat, needle, bronze), release, heavy);
                flare *= flare * (1 - smoothstep(.05h, .82h, age));
                half radius = lerp(.20h, .137h, bronze) + flare * (lerp(.56h, .25h, bronze) + .18h * heavy);
                half filament = 1 - smoothstep(radius - edge, radius + edge, y);
                half glare = saturate(1 - y * y);
                glare *= glare;
                // The hot knot fades first. Extinction changes radiance, not
                // the line's width or the point of impact. No travelling bolt.
                half distanceFade = x / (1 + x);
                half ash = age * (1 + distanceFade * lerp(.63h, .17h, bronze));
                half live = 1 - smoothstep(.04h, 1, ash);
                half skirt = .24h + .58h * flare;
                // A longer hot plume accompanies the amber rail. A shorter
                // white discharge leaves a quieter, cool vapour trace.
                half pressure = rcp(1 + x * lerp(2.6h, .77h, bronze));
                // Separate the short, broad Heavy discharge from the thin
                // Patrol rail even in monochrome. The complete contact is
                // present at onset. Its faint wake only loses energy in
                // place, never advances down the ray or delays a hit.
                half pulse = 1 - smoothstep(.02h, lerp(.46h, .74h, bronze), age);
                half wake = lerp(.13h, .27h, bronze) - .06h * heavy;
                half peak = lerp(.37h, .61h, bronze) - .18h * heavy;
                half shaft = lerp(wake, peak, pulse);
                half alpha = saturate(filament * .86h + skirt * glare) * live *
                             lerp(shaft, 1, pressure);
                half3 heat = tint.rgb * (.95h + .53h * filament + .52h * pressure + .87h * flare);
                heat += half3(.57h, .53h, .40h) * (filament * flare);
                return half4(heat, alpha);
            }

            // The existing native rotation stream supplies both material
            // class and roll speed. Expose a changing thickness in a tumble
            // instead of rotating a flat decal at a constant aspect ratio.
            half4 Flake(half2 p, half spin, half age, half4 tint, half edge)
            {
                half folded = step(spin, 0);
                half seed = frac(abs(spin) * .173h);
                half turn = abs(2 * frac(.43h * seed + age * (1.24h + seed)) - 1);
                half aspect = lerp(.27h, 1, turn);
                p.x *= sign(spin);
                half shear = p.x * (.13h + .18h * seed);
                half seam = p.y + shear;
                half cut = abs(frac(3.6h * p.x + seed) - .5h) * .15h;
                half span = lerp(.63h, .36h, folded) - .19h * p.x;
                half rim = max(p.x - .84h, -.88h - p.x);
                half end = max(.79h * p.x + .65h * p.y - .68h,
                               -.46h * p.x - .92h * p.y - .64h);
                half d = max(max(rim, end), abs(seam) - (span - cut) * aspect);
                half section = 1 - smoothstep(-edge, edge, d);
                half lip = saturate(1 - 9 * abs(d + .104h));
                half ridge = saturate(1 - 9 * abs(seam + .03h));
                half light = .46h + .39h * turn + .36h * smoothstep(-edge, edge, seam);
                half3 face = tint.rgb * light;
                face += (.11h + .58h * folded) * ridge * half3(.84h,.56h,.29h) * turn;
                face += half3(.45h, .39h, .27h) * lip * (1 - age);
                return half4(face, tint.a * section);
            }

            half4 Surface(Interpolated s) : SV_Target
            {
                if (_Ribbon > .5) return Exposure(s.uv.xy, s.pigment);
                half2 p = s.uv.xy;
                half spin = s.uv.z;
                half age = saturate(s.uv.w);
                half4 tint = s.pigment;
                half edge = clamp(max(fwidth(p.x), fwidth(p.y)) * .52h, .032h, .48h);
                // RotationSpeed has used either radians or degrees across stream paths.
                if ((abs(spin+1.25664h)<.01h || abs(spin+72.h)<.04h) && tint.r>2*tint.b)
                {
                    half u=.84h*p.x+.54h*p.y;
                    half v=-.54h*p.x+.84h*p.y;
                    half bend=sin(u*4.1h+age*2.h);
                    half z=v-.29h*bend;
                    half width=.102h+.053h*cos(5.h*u+age*3.h)+.049h*u;
                    half d=max(abs(z)-width,abs(u)-.80h);
                    half glint=pow(saturate(.5h+.5h*cos(9.h*u+age*8.h)),6.h);
                    half3 foil=half3(.96h,.438h,.055h)*(.78h+.28h*bend+z*2.h)+glint*half3(.97h,.77h,.33h);
                    return half4(foil,tint.a*(1-smoothstep(-edge,edge,d)));
                }
                // Broken squat scales. Tumble varies the exposed face but
                // always leaves a dark return and a small rolled rim.
                if(tint.b>1.45h*tint.r && (abs(spin+4.276h)<.014h || abs(spin+5.533h)<.014h ||
                    abs(spin+245.h)<.15h || abs(spin+317.h)<.15h))
                {
                    half u=p.x;
                    half v=p.y+.13h*u;
                    half breadth=.47h+.10h*cos(5.6h*age+spin);
                    half d=max(abs(u)-.79h,abs(v)-breadth);
                    d=max(d,.78h*u+.65h*v-.67h);
                    d=max(d,-.43h*u-.91h*v-.55h);
                    half glint=saturate(1-11*abs(v+.22h+.16h*u));
                    half lip=saturate(1-9*abs(d+.092h));
                    half3 face=half3(.036h,.030h,.025h)+.105h*glint+.19h*lip;
                    half coverage=1-smoothstep(-edge,edge,d);
                    return half4(face,coverage*min(1,2.45h*tint.a));
                }
                if (abs(spin) > .001h) return Flake(p, spin, age, tint, edge);

                // Remove the common fade when classifying fragments. A cooling
                // spark should never change into a second puff of smoke.
                half fade = min(1 - .23h * age, 1.49h * (1 - age));
                half hot = smoothstep(.53h, .84h, tint.a / max(.06h, fade));
                half radial = dot(p, p);
                half halo = saturate(1 - radial);
                half core = 1 - smoothstep(.007h, .088h, radial);
                half2 q = abs(p);
                half ray = saturate(1 - min(q.x, q.y) * 12);
                half glare = halo * halo;
                half pin = saturate(.48h * glare + core + .47h * ray * halo);

                // Dust swells from the contact. The slower overlapping lobes
                // take over as the much shorter luminous part extinguishes.
                half2 wisp = abs(p + half2(.09h, -.095h)) - half2(.31h, .22h);
                half cloud = saturate(1 - radial * lerp(2.6h, .96h, saturate(4 * age)));
                cloud *= (.46h + .54h * saturate(1 - 3.8h * dot(wisp, wisp))) *
                         smoothstep(.01h, .21h, age);
                half3 energy = tint.rgb * (1 + hot * (1.48h * glare + .85h * core));
                energy += half3(.95h, .86h, .72h) * (hot * core);
                return half4(energy, tint.a * lerp(cloud, pin, hot));
            }
            ENDHLSL
        }
    }
}
