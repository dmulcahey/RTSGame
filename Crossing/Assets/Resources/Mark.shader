Shader "Crossing/Mark"
{
    Properties { [HideInInspector] _Feather ("Particle edge", Float) = 0 }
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
            CBUFFER_START(UnityPerMaterial)
                float _Feather;
            CBUFFER_END
            struct V { float4 p : SV_POSITION; half4 c : COLOR; float2 uv : TEXCOORD0; };
            V World(float3 p : POSITION, half4 c : COLOR, float2 uv : TEXCOORD0)
            {
                V o;
                o.p = TransformObjectToHClip(p);
                o.c = c;
                o.uv = 2 * uv - 1;
                return o;
            }
            half4 Ink(V i) : SV_Target
            {
                // Ordinary lines and rescue markers retain full vertex alpha.
                half r = saturate(1 - dot(i.uv, i.uv));
                return half4(i.c.rgb, i.c.a * lerp(1, r * r, _Feather));
            }
            ENDHLSL
        }
    }
}
