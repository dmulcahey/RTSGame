Shader "Crossing/RidgeSurveyOverlay"
{
    Properties { _MainTex ("Current and unknown coverage", 2D) = "black" {} }
    SubShader
    {
        Tags { "Queue"="Overlay" "RenderPipeline"="UniversalPipeline" }
        Pass
        {
            ZTest Always Cull Off ZWrite Off
            Blend SrcAlpha OneMinusSrcAlpha
            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex Vertex
            #pragma fragment Fragment
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            TEXTURE2D(_MainTex);
            CBUFFER_START(UnityPerMaterial)
                float4 _Unknown;
                float4 _Remembered;
                float4 _ClearCell;
                float4 _Tint;
                float4 _SightGrid;
            CBUFFER_END

            struct Varying { float4 clip : SV_POSITION; float2 uv : TEXCOORD0; };
            Varying Vertex(float3 p : POSITION, float2 uv : TEXCOORD0)
            {
                Varying o;
                o.clip = TransformObjectToHClip(p);
                o.uv = uv;
                return o;
            }

            // Decode exact cells at mip zero. Interpolate the resulting colors
            // like the old clamped, bilinear, non-mipped RGBA minimap. The
            // world's trilinear mist uses different filtering and wider mips.
            float4 Cell(int2 pixel, int2 limit)
            {
                float2 state = LOAD_TEXTURE2D(_MainTex,clamp(pixel,int2(0,0),limit)).rg;
                return state.g > .5 ? _Unknown : state.r > .5 ? _ClearCell : _Remembered;
            }

            float4 Fragment(Varying i) : SV_Target
            {
                // The native mip chain has a repeated right and top edge.
                // Map exact level-zero cells over the original survey.
                float2 q = i.uv * _SightGrid.zw - .5;
                int2 p = int2(floor(q)), limit = int2(_SightGrid.zw)-1;
                float2 f = frac(q);
                float4 a = lerp(Cell(p,limit),Cell(p+int2(1,0),limit),f.x);
                float4 b = lerp(Cell(p+int2(0,1),limit),Cell(p+int2(1,1),limit),f.x);
                return lerp(a,b,f.y) * _Tint;
            }
            ENDHLSL
        }
    }
}
