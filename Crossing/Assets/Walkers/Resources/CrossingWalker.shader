Shader "Crossing/RescueWalker"
{
    Properties
    {
        _StripeTint("Signal enamel", Vector) = (1, .343, .014, 1)
        [HideInInspector] _HeavyLink("Hip and knee", Vector) = (0,0,0,0)
        [HideInInspector] _HeavyFoot("Ankle and gait", Vector) = (0,0,0,0)
        [HideInInspector] _HeavySplay("Hip X, front and rear spread, roll", Vector) = (0,0,0,0)
        [ToggleUI] _HeavyFinish("Heavy armour finish", Float) = 0
        _Wear("Surface wear", 2D) = "gray" {}
        _HeavyPlant("Heavy contact frame", Vector) = (0,0,0,0)
        _HeavySwing("Heavy airborne frame", Vector) = (0,0,0,0)
        _Stride("Travel in metres", Float) = 0
        _Motion("Walking weight", Float) = 1
        _UnitSerial("Fleet index", Float) = 0
        [HideInInspector] _RidgeScar("Skin area", Vector) = (0,0,0,0)
        [HideInInspector] _RidgeLoss("Missing health", Float) = 0
    }

    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" "Queue"="Geometry" "RenderType"="Opaque" }

        Pass
        {
            Name "Walker"
            Tags { "LightMode"="UniversalForwardOnly" }
            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex WalkerForward
            #pragma multi_compile_fragment _ _ADDITIONAL_LIGHTS
            #pragma multi_compile_fragment _ _CLUSTER_LIGHT_LOOP
            #pragma multi_compile_fragment _ _ADDITIONAL_LIGHT_SHADOWS
            #pragma fragment WalkerFragment
            #pragma multi_compile_instancing
            #pragma instancing_options assumeuniformscaling
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile_fragment _ _SHADOWS_SOFT _SHADOWS_SOFT_LOW _SHADOWS_SOFT_MEDIUM _SHADOWS_SOFT_HIGH
            #include "WalkerPose.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"

            #include "WalkerSurface.hlsl"
            ENDHLSL
        }

        Pass
        {
            Name "ShadowCaster"
            Tags { "LightMode"="ShadowCaster" }
            ZWrite On
            ColorMask 0
            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex WalkerShadow
            #pragma fragment EmptyFragment
            #pragma multi_compile_instancing
            #pragma instancing_options assumeuniformscaling
            #pragma multi_compile_vertex _ _CASTING_PUNCTUAL_LIGHT_SHADOW
            #include "WalkerPose.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Shadows.hlsl"
            float3 _LightDirection;
            float3 _LightPosition;

            float4 WalkerShadow(WalkerVertex input) : SV_POSITION
            {
                UNITY_SETUP_INSTANCE_ID(input);
                PoseWalker(input.positionOS, input.normalOS, input.joint);
                float3 world = TransformObjectToWorld(input.positionOS);
                float3 normal = TransformObjectToWorldNormal(input.normalOS);
                #if _CASTING_PUNCTUAL_LIGHT_SHADOW
                    float3 direction = normalize(_LightPosition - world);
                #else
                    float3 direction = _LightDirection;
                #endif
                float3 biased = ApplyShadowBias(world, normal, direction);
                return ApplyShadowClamping(TransformWorldToHClip(biased));
            }
            ENDHLSL
        }

        Pass
        {
            Name "DepthOnly"
            Tags { "LightMode"="DepthOnly" }
            ZWrite On
            ColorMask 0
            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex DepthVertex
            #pragma fragment EmptyFragment
            #pragma multi_compile_instancing
            #pragma instancing_options assumeuniformscaling
            #include "WalkerPose.hlsl"
            ENDHLSL
        }

        Pass
        {
            Name "DepthNormals"
            Tags { "LightMode"="DepthNormalsOnly" }
            ZWrite On
            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex DepthVertex
            #pragma fragment WalkerNormals
            #pragma multi_compile_instancing
            #pragma instancing_options assumeuniformscaling
            #pragma multi_compile_fragment _ _GBUFFER_NORMALS_OCT
            #include "WalkerPose.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/PackNormalsTexture.hlsl"

            half4 WalkerNormals(WalkerDepth input) : SV_Target
            {
                return half4(PackNormalWSToTexture(normalize(input.normalWS)), 0);
            }
            ENDHLSL
        }
    }
}
