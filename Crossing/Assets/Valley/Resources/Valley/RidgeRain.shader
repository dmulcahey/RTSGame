Shader "Crossing/RidgeRain"
{
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" "RenderType"="Transparent" "Queue"="Transparent+90" }
        Pass
        {
            Tags { "LightMode"="UniversalForwardOnly" }
            Cull Off ZWrite Off ZTest LEqual
            Blend SrcAlpha OneMinusSrcAlpha
            ColorMask RGB
            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex RainVertex
            #pragma fragment RainFragment
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "RidgeWeather.hlsl"

            CBUFFER_START(UnityPerMaterial)
                int _Grid;
            CBUFFER_END
            float _FieldTime;

            struct RainVaryings
            {
                float4 position : SV_POSITION;
                float2 uv : TEXCOORD0;
                float weight : TEXCOORD1;
            };

            RainVaryings RainVertex(uint id : SV_VertexID)
            {
                uint side = uint(_Grid);
                uint index = id / 6u;
                uint corner = id % 6u;
                float2 uv = float2(corner == 1u || corner == 3u || corner == 4u ? 1.0 : 0.0,
                                   corner == 2u || corner == 4u || corner == 5u ? 1.0 : 0.0);
                float2 eye = _WorldSpaceCameraPos.xz;
                float2 cell = float2(index%side,(index/side)%side) - .5*side + floor(eye/RainPitch);
                float3 code = RainColumn(cell);
                float batch = float(index/(side*side));
                // Layers tile at 12 m. Their common boundary is outside the
                // street camera, and the far ends fade before leaving the grid.
                float baseY = -6 + RainStride*batch;
                float y = baseY + RainStride*frac((RainHeight(code,_FieldTime)-baseY)/RainStride);
                float2 centre = (cell+lerp(.365,.635,code.xy))*RainPitch + RainLean*y;
                float3 drop = float3(centre.x,y,centre.y);
                float visibility = (1-smoothstep(15,20,length(centre-eye))) * RidgeOpenSky(drop);
                float distanceToEye = length(drop-_WorldSpaceCameraPos);
                visibility *= smoothstep(.8,2,distanceToEye)*(1-smoothstep(20,46,distanceToEye));
                float3 fallVector = float3(RainLean.x,1,RainLean.y);
                float3 across = cross(fallVector,drop-_WorldSpaceCameraPos);
                across *= rsqrt(max(dot(across,across),.00001));
                float px = 2*distanceToEye / max(1,_ScreenParams.y*unity_CameraProjection._m11);
                float width = max(.0021,px*.89);
                float flick = lerp(.63,1,code.x)*FallSpeed(code.y)*.014;
                float3 world = drop + across*((uv.x*2-1)*width) + fallVector*(uv.y*flick);
                RainVaryings o;
                o.position=TransformWorldToHClip(world);
                o.uv=uv;
                o.weight=visibility*_RidgeClimate.x*min(.46,.00185/width) * lerp(.48,1,code.z);
                return o;
            }

            half4 RainFragment(RainVaryings i) : SV_Target
            {
                float centre = 1-abs(i.uv.x*2-1);
                float tail = smoothstep(0,.16,i.uv.y)*(1-smoothstep(.21,1,i.uv.y));
                return half4(.86,.93,1.04,i.weight*centre*tail);
            }
            ENDHLSL
        }
    }
}
