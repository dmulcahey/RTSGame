Shader "Crossing/FieldFeed"
{
    Properties { _MainTex ("Live view", 2D) = "white" {} }
    SubShader
    {
        Tags { "Queue"="Overlay" "RenderPipeline"="UniversalPipeline" }
        Pass
        {
            ZTest Always Cull Off ZWrite Off
            HLSLPROGRAM
            #pragma vertex Vertex
            #pragma fragment Fragment
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            TEXTURE2D(_MainTex);
            SAMPLER(sampler_MainTex);
            struct Varying { float4 clip : SV_POSITION; float2 uv : TEXCOORD0; };
            Varying Vertex(float3 p : POSITION, float2 uv : TEXCOORD0)
            {
                Varying o;
                o.clip = TransformObjectToHClip(p);
                o.uv = uv;
                return o;
            }
            half4 Fragment(Varying i) : SV_Target
            {
                float2 edge = 2 * i.uv - 1;
                float falloff = 1 - .19 * dot(edge, edge);
                half3 source = SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, i.uv).rgb;
                return half4(source * falloff, 1);
            }
            ENDHLSL
        }
    }
}
