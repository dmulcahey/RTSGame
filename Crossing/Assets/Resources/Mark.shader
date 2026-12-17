Shader "Crossing/Mark"
{
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" "Queue"="Transparent+10" "RenderType"="Transparent" }
        Pass
        {
            Blend SrcAlpha OneMinusSrcAlpha
            ZWrite Off
            Cull Off
            ZTest LEqual
            Offset -1, -2
            HLSLPROGRAM
            #pragma vertex World
            #pragma fragment Ink
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            struct V { float4 p : SV_POSITION; half4 c : COLOR; };
            V World(float3 p : POSITION, half4 c : COLOR)
            {
                V o;
                o.p = TransformObjectToHClip(p);
                o.c = c;
                return o;
            }
            half4 Ink(V i) : SV_Target { return i.c; }
            ENDHLSL
        }
    }
}
