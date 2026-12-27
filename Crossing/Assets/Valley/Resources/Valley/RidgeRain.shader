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
                // Centre the finite draw on the sightline, including the
                // wind lean of the sampled layer. Move the window only:
                // columns retain their world identity, phase and spacing.
                float3 forward = -UNITY_MATRIX_V[2].xyz;
                float span = RainStride * (_RainDetail > 1 ? 2 : 1);
                // The reduced draw is the same lower layer, even when
                // its upper neighbour is omitted to save work.
                float floorY = max(-6.,_WorldSpaceCameraPos.y-2*RainStride-6.);
                float middle = floorY+RainStride;
                float lead = clamp((_WorldSpaceCameraPos.y-middle)/max(.42,-forward.y),12.,28.);
                float2 focus = _WorldSpaceCameraPos.xz + forward.xz * lead - RainLean*middle;
                float2 cell = float2(index%side,(index/side)%side) - .5*side + floor(focus/RainPitch);
                float3 code = RainColumn(cell);
                float batch = float(index/(side*side));
                float baseY = floorY + RainStride*batch;
                float y = baseY + RainStride*frac((RainHeight(code,_FieldTime)-baseY)/RainStride);
                float2 centre = (cell+lerp(.365,.635,code.xy))*RainPitch + RainLean*y;
                float3 drop = float3(centre.x,y,centre.y);
                // Fade before a column enters or leaves the grid and
                // across the outer vertical wraps, never between layers.
                float reach = max(1.,.5*side-1.)*RainPitch;
                float margin = min(y-floorY,floorY+span-y);
                float visibility = (1-smoothstep(.75*reach,reach,length(centre-RainLean*y-focus)))
                                 * smoothstep(0,1.4,margin) * RidgeOpenSky(drop);
                float3 sight = drop-_WorldSpaceCameraPos;
                float distanceToEye = length(sight);
                visibility *= smoothstep(1.5,4,distanceToEye)*(1-smoothstep(34,54,distanceToEye));
                float3 fallVector = float3(RainLean.x,1,RainLean.y);
                float3 across = cross(fallVector,sight);
                float projection = length(across)/max(distanceToEye,.001);
                across *= rsqrt(max(dot(across,across),.00001));
                float px = 2*max(.001,dot(sight,forward))/max(1,_ScreenParams.y*unity_CameraProjection._m11);
                float width = max(.0021,px*.92);
                // Integrate the falling droplet over a short exposure.
                // At steep pitch discard unresolved traces. Limit close
                // streaks in screen pixels to keep formations legible.
                float flick = lerp(.65,1,code.x)*FallSpeed(code.y)*.025;
                visibility *= smoothstep(.65,2.4,flick*projection/px);
                flick = min(flick,21*px/max(projection,.001));
                float3 world = drop + across*((uv.x*2-1)*width) + fallVector*(uv.y*flick);
                RainVaryings o;
                o.position=TransformWorldToHClip(world);
                o.uv=uv;
                o.weight=visibility*_RidgeClimate.x*min(.38,.0032/width) * lerp(.46,1,code.z);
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
