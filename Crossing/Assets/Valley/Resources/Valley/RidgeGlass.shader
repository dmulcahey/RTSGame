Shader "Crossing/RidgeGlass"
{
    Properties
    {
        [MainColor] _BaseColor("Laminate tint and density", Color) = (.23,.42,.65,.13)
        _EdgeColor("Grazing tint", Color) = (.09,.32,.84,1)
        _Smoothness("Polish", Range(0,1)) = .91
        _LightGuide("Backlit cobalt insert", Range(0,2)) = 1
    }
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" "RenderType"="Transparent" "Queue"="Transparent" }
        Pass
        {
            Name "Pane"
            Tags { "LightMode"="UniversalForwardOnly" }
            // The arcade's single curved insert has a visible underside.
            // Ordinary windows contribute only their outward face below.
            // Leave occupant and sill depth intact for later mist.
            Cull Off ZTest LEqual ZWrite Off
            Blend One OneMinusSrcAlpha
            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex Vertex
            #pragma fragment Fragment
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile_fragment _ _SHADOWS_SOFT _SHADOWS_SOFT_LOW _SHADOWS_SOFT_MEDIUM _SHADOWS_SOFT_HIGH
            #pragma multi_compile_fragment _ _ADDITIONAL_LIGHTS
            #pragma multi_compile_fragment _ _ADDITIONAL_LIGHT_SHADOWS
            #pragma multi_compile_fragment _ _CLUSTER_LIGHT_LOOP
            #pragma multi_compile_fragment _ _REFLECTION_PROBE_BLENDING
            #pragma multi_compile_fragment _ _REFLECTION_PROBE_BOX_PROJECTION
            #pragma multi_compile_fragment _ _REFLECTION_PROBE_ATLAS
            #define _SURFACE_TYPE_TRANSPARENT 1
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
            #include "Atmosphere.hlsl"
            #include "RidgeReflections.hlsl"

            CBUFFER_START(UnityPerMaterial)
                float4 _BaseColor, _EdgeColor;
                float _Smoothness, _LightGuide;
            CBUFFER_END

            struct Input
            {
                float3 position : POSITION;
                float3 normal : NORMAL;
                half4 coating : COLOR;
                float4 edges : TEXCOORD0;
            };
            struct Varying
            {
                float4 clip : SV_POSITION;
                float3 world : TEXCOORD0;
                half3 normal : TEXCOORD1;
                half4 coating : TEXCOORD2;
                float4 edges : TEXCOORD3;
            };

            Varying Vertex(Input i)
            {
                Varying o;
                o.world = TransformObjectToWorld(i.position);
                o.clip = TransformWorldToHClip(o.world);
                o.normal = TransformObjectToWorldNormal(i.normal);
                o.coating = i.coating;
                o.edges = i.edges;
                return o;
            }

            half4 Fragment(Varying i, FRONT_FACE_TYPE facing : FRONT_FACE_SEMANTIC) : SV_Target
            {
                float side = IS_FRONT_VFACE(facing, 1.0, -1.0);
                // Only the authored blue light guide carries alpha 255.
                // A white default colour on an ordinary pane stays neutral.
                float blue = saturate(2 * (i.coating.b - i.coating.g));
                float insert = step(.99,i.coating.a) * step(.85,blue);
                float2 uv = GetNormalizedScreenSpaceUV(i.clip);
                float3 n = side * normalize(i.normal);
                float3 v = GetWorldSpaceNormalizeViewDir(i.world);
                float3 dx = ddx(n), dy = ddy(n);

                // The new arcade supplies opposing distances in local metres.
                // A narrow gasket and a feathered light return follow the real
                // bevels. Sheets with unassigned UVs have no synthetic seams.
                const float seal = .014;
                float2 span = i.edges.xy + i.edges.zw;
                float2 dist = min(i.edges.xy,i.edges.zw);
                float2 pixel = max(.002,fwidth(i.edges.xy));
                float2 marked = step(.04,span);
                float2 rim = marked * saturate(.5 + (seal-dist)/pixel) * saturate(2*seal/pixel);
                float gasket = max(rim.x,rim.y);
                float2 lip = marked * exp2(-dist*17) * saturate(.15/pixel);
                float lightReturn = max(lip.x,lip.y);

                // Eight millimetres of polished return beside the seal.
                // Resolve the world-space surface gradient as in Shader Graph
                // Normal From Height. It averages down with pixel footprint.
                float height = .008*smoothstep(seal,seal+.022,min(dist.x,dist.y));
                float3 sx = ddx(i.world), sy = ddy(i.world);
                float area = dot(n,cross(sx,sy));
                float3 slope = cross(ddx(height)*sy - ddy(height)*sx,n);
                // Finish the screen derivatives before rejecting back faces.
                UNITY_BRANCH if (side < 0 && insert < .5) return 0;
                n = normalize(n - slope * (sign(area)/max(abs(area),1e-9)));
                float3 ray = reflect(-v, n);
                float edge = 1 - saturate(dot(n,v));
                float polish = 1 - _Smoothness;
                float rough = sqrt(saturate(polish*polish + min(.09,.15*(dot(dx,dx)+dot(dy,dy)))));

                // The neutral architectural sheets have white vertex paint.
                // Preserve the authored CU-U06 cobalt shell and CU-W01 lift
                // laminate across LODs. Only the inset has an internal light.
                float deep = saturate(1 - i.coating.r);
                float3 tint = lerp(_BaseColor.rgb, i.coating.rgb, deep);
                tint = lerp(tint, _EdgeColor.rgb, edge*edge);
                float density = saturate(_BaseColor.a + .085*deep + .15*blue + .32*insert + .23*edge*edge);

                // Use URP's shadowed dielectric specular term. A black diffuse
                // lobe leaves transmission to the actual scene behind the pane.
                BRDFData finish = InitializeBRDFData(0, 0, 0, 1-rough, 1, false, false);
                float4 coord = TransformWorldToShadowCoord(i.world, true);
                Light sun = GetMainLight(coord, true, true);
                sun.shadowAttenuation = lerp(sun.shadowAttenuation, 1, GetMainLightShadowFade(i.world));
                float3 glint = LightingPhysicallyBased(finish, sun, n, v, true, false);
                #if defined(_ADDITIONAL_LIGHTS)
                    InputData inputData = (InputData)0;
                    inputData.positionWS = i.world;
                    inputData.normalizedScreenSpaceUV = uv;
                    uint count = GetAdditionalLightsCount();
                    LIGHT_LOOP_BEGIN(count)
                        Light lamp = GetAdditionalLight(lightIndex, i.world, half4(1,1,1,1), true);
                        glint += LightingPhysicallyBased(finish, lamp, n, v, true, false);
                    LIGHT_LOOP_END
                #endif
                // Compress only the brightest, subpixel reflections of task lamps.
                glint *= rcp(1 + .32 * max(0, Luminance(glint) - 1));

                float3 sky = Dusk(ray, 7*rough*(1.7-.7*rough));
                float3 env = RidgeReflection(ray, i.world, uv, rough, sky);
                // The one-shot probes precede weather changes. Respond to
                // the live key while leaving the lit interior untouched.
                float key = saturate(Luminance(sun.color));
                float3 fill = max(0, SampleSH(n)) + .17*sun.color*saturate(dot(n,sun.direction))*sun.shadowAttenuation;
                float reflected = lerp(finish.specular.r, 1, Pow4(edge)*edge);
                float coating = density * (1 - reflected);
                float opacity = reflected + coating;
                float3 lit = (env*reflected + fill*tint*coating) * lerp(.38,1,key) + glint;
                lit += insert * _LightGuide * i.coating.rgb * float3(.31,.44,1)
                     * (.44 + 1.06*lightReturn) * coating;
                lit *= 1 - .76*gasket;
                opacity = lerp(opacity,1,.72*gasket);
                // Apply aerial perspective only to this sheet's own radiance.
                // Its background is already shaded and will be blended once.
                float3 pane = AerialPerspective(lit/max(.001,opacity), i.world, v, 1);
                return half4(pane * opacity, opacity);
            }
            ENDHLSL
        }
    }
}
