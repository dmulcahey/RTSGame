Shader "Crossing/RidgeWhitewater"
{
    Properties { _Detail("Valley wave slopes, turbulence and cells", 2D) = "gray" {} }
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" "Queue"="Transparent+10" "RenderType"="Transparent" }
        Pass
        {
            Blend SrcAlpha OneMinusSrcAlpha
            Cull Off ZWrite Off ZTest LEqual
            HLSLPROGRAM
            #pragma target 3.0
            #pragma vertex Breaker
            #pragma fragment Aerate
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            TEXTURE2D(_Detail); SAMPLER(sampler_Detail);

            struct Varying
            {
                float4 position : SV_POSITION;
                half4 tint : COLOR;
                float4 patchUV : TEXCOORD0;
                float2 water : TEXCOORD1;
            };

            // Shuriken supplies the current diameter and normalized age.
            // Keep the broad breakup in world metres and fine cells on the
            // moving sheet. No wall clock, camera history or vision buffer.
            Varying Breaker(float3 p : POSITION, half4 tint : COLOR, float4 uv : TEXCOORD0)
            {
                Varying o;
                float3 world=TransformObjectToWorld(p);
                o.position=TransformWorldToHClip(world);
                o.patchUV=float4(2*uv.xy-1,uv.zw);
                o.water=world.xz*.117;
                o.tint=tint;
                return o;
            }

            half4 Aerate(Varying i) : SV_Target
            {
                float2 p=i.patchUV.xy;
                half sheet=smoothstep(.075h,.32h,i.patchUV.z);
                half life=saturate(i.patchUV.w);
                // The same mip-filtered map and folded coordinates as
                // ValleySpray. A short arc curls outward, separates into
                // white threads then leaves cool pockets of entrained air.
                half4 eddy=SAMPLE_TEXTURE2D(_Detail,sampler_Detail,i.water+p*.029);
                float2 bend=half2(eddy.g-.5h,.5h-eddy.r);
                float2 fold=i.water.yx*float2(2.13,-2.61)+p*.072+bend*.039;
                half4 cells=SAMPLE_TEXTURE2D(_Detail,sampler_Detail,fold+life*float2(.038,-.065));
                half mass=saturate(.53h+2.8h*(eddy.b-.5h)+2.1h*(cells.b-.5h));
                half froth=saturate(.74h*cells.a+.62h*eddy.a);
                half2 q=p+bend*.32h;
                q.y+=sheet*(.36h*(q.x*q.x-.44h)+.31h*(mass-.5h));
                // Anchor the feather to the actual quad as well as the
                // warped crest so an extreme slope cannot expose a seam.
                half rim=max(abs(p.x),abs(p.y));
                half envelope=1-smoothstep(.65h,.995h,rim);
                half edge=clamp(.42h*max(fwidth(p.x),fwidth(p.y)),.04h,.41h);
                half span=dot(q,q);
                half ridge=saturate(1-abs(q.y+.07h)*2.2h);
                half wet=.5h*mass+.43h*froth+.31h*ridge-.43h*span-.25h*life;
                half film=smoothstep(.17h-edge,.52h+edge,wet);
                half lip=smoothstep(.39h-edge,.64h+edge,wet+.31h*froth);
                half drop=1-smoothstep(.18h-edge,.5h+edge,span+.21h*(cells.b-.5h));
                half alpha=lerp(drop,film*.39h+lip*.81h,sheet);
                half3 pigment=lerp(half3(.23h,.53h,.64h),i.tint.rgb,lip);
                half glint=saturate(1.35h*froth+.56h*mass-.31h);
                pigment=lerp(i.tint.rgb,pigment*(.75h+.43h*glint),sheet);
                return half4(pigment,saturate(i.tint.a*alpha*envelope));
            }
            ENDHLSL
        }
    }
}
