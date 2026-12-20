Shader "Crossing/RidgeBlueprint"
{
    Properties
    {
        _Hue("Plan", Color) = (0.25,0.84,0.73,1)
        _Level("Built height", Float) = -10000
        _Etch("Shop projection", Float) = 0
    }
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" "Queue"="Transparent" "RenderType"="Transparent" }
        Pass
        {
            Name "Site"
            Tags { "LightMode"="UniversalForwardOnly" }
            Blend SrcAlpha OneMinusSrcAlpha
            Cull Back
            // Close the nearest shell over the ribs already fitted beneath it.
            // The separate building placement material keeps depth writes off.
            ZWrite [_Etch]
            ZTest LEqual
            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex SiteVertex
            #pragma fragment SiteFragment
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            CBUFFER_START(UnityPerMaterial)
                half4 _Hue;
                float _Level;
                float _Etch;
            CBUFFER_END
            struct Varying
            {
                float4 position : SV_POSITION;
                float3 world : TEXCOORD0;
                half3 normal : TEXCOORD1;
                half3 paint : TEXCOORD2;
            };
            Varying SiteVertex(float3 p : POSITION, float3 n : NORMAL, half4 color : COLOR)
            {
                Varying o;
                o.world = TransformObjectToWorld(p);
                o.position = TransformWorldToHClip(o.world);
                o.normal = TransformObjectToWorldNormal(n);
                o.paint = color.rgb;
                return o;
            }
            half4 SiteFragment(Varying i) : SV_Target
            {
                half3 n = normalize(i.normal);
                half rim = 1 - saturate(dot(n, GetWorldSpaceNormalizeViewDir(i.world)));
                float softness = max(.035, fwidth(i.world.y));
                half built = 1 - smoothstep(-softness, softness, i.world.y - _Level);
                half seam = 1 - smoothstep(.04, .04 + softness, abs(i.world.y - _Level));
                half light = .54h + .46h * saturate(n.y + .22h * n.x);
                half3 plan = _Hue.rgb * (.53h + .34h * light + .32h * rim);
                half3 colour = lerp(plan, i.paint * light + .08h * _Hue.rgb, built);
                if (_Etch > .5)
                {
                    // Fixed elevation contours fade out as their spacing drops
                    // below the pixel footprint. Seeking never moves a contour.
                    float pitch = i.world.y * 5;
                    float width = max(fwidth(pitch), .002);
                    half contour = (1 - smoothstep(.05, .05 + width, abs(frac(pitch) - .5))) *
                                (1 - smoothstep(.16, .48, width));
                    half facing = saturate(dot(n, half3(-.43h,.78h,.45h)));
                    half3 plate = i.paint * (.64h + .59h * facing) + _Hue.rgb * (.03h + .09h * rim);
                    half3 trace = plan + _Hue.rgb * (.6h * contour + .31h * rim);
                    half alpha = .094h + .18h * contour + .29h * rim;
                    return half4(lerp(trace,plate,built) + _Hue.rgb * seam, lerp(alpha,1.0h,built));
                }
                return half4(colour + _Hue.rgb * seam, lerp(.085h + .19h * rim, .90h, built));
            }
            ENDHLSL
        }
    }
}
