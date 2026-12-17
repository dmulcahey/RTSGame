Shader "Crossing/ValleySky"
{
    Properties
    {
        _Stone("Silhouette", 2D) = "gray" {}
    }
    SubShader
    {
        Tags { "Queue"="Background" "RenderType"="Background" "PreviewType"="Skybox" }
        Cull Off ZWrite Off
        Pass
        {
            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex Vertex
            #pragma fragment Fragment
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Atmosphere.hlsl"
            TEXTURE2D(_Stone); SAMPLER(sampler_Stone);

            struct Varying
            {
                float4 clip : SV_POSITION;
                float3 direction : TEXCOORD0;
            };
            Varying Vertex(float3 p : POSITION)
            {
                Varying o;
                o.clip = TransformObjectToHClip(p);
                o.clip.z = UNITY_RAW_FAR_CLIP_VALUE * o.clip.w;
                o.direction = p;
                return o;
            }

            half4 Fragment(Varying i) : SV_Target
            {
                float3 d = normalize(i.direction);
                float sun = saturate(dot(d, _ValleySun.xyz));
                float3 sky = Dusk(d, 0);
                float3 haze = lerp(float3(.31,.414,.516), float3(.825,.623,.386), pow(sun, 5));
                sky = lerp(haze, sky, smoothstep(-.035, .105, d.y) * .95);
                return half4(sky + float3(9,6.34,3.28) * smoothstep(.99984,.99994,sun), 1);
            }
            ENDHLSL
        }
    }
}
