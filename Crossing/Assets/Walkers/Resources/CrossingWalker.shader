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
        [HideInInspector] _RidgeSupport("Per-leg deck contact", Vector) = (0,0,0,0)
        [HideInInspector] _RidgeDeckPose("Chassis tilt, bounce and sway", Vector) = (0,0,0,0)
        [HideInInspector] _RidgeOldGait("Previous stride, weight, loss, time", Vector) = (0,0,0,-1)
        [HideInInspector] _RidgeOldDeck("Previous chassis pose", Vector) = (0,0,0,0)
        [HideInInspector] _RidgeOldPlant("Previous contact frame", Vector) = (0,0,0,0)
        [HideInInspector] _RidgeOldSwing("Previous airborne frame", Vector) = (0,0,0,0)
        [HideInInspector] _RidgeOldSupport("Previous deck contact", Vector) = (0,0,0,0)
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
            #pragma multi_compile_local_vertex _ CROSSING_WALKER_INDIRECT
            #pragma target 4.5 CROSSING_WALKER_INDIRECT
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
            #pragma multi_compile_local_vertex _ CROSSING_WALKER_INDIRECT
            #pragma target 4.5 CROSSING_WALKER_INDIRECT
            #pragma multi_compile_vertex _ _CASTING_PUNCTUAL_LIGHT_SHADOW
            #include "WalkerPose.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Shadows.hlsl"
            float3 _LightDirection;
            float3 _LightPosition;

            float4 WalkerShadow(WalkerVertex input) : SV_POSITION
            {
                SetupWalker(input);
                PoseWalker(input.positionOS, input.normalOS, input.joint);
                float3 world = WalkerWorld(input.positionOS);
                float3 normal = WalkerNormal(input.normalOS);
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
            #pragma multi_compile_local_vertex _ CROSSING_WALKER_INDIRECT
            #pragma target 4.5 CROSSING_WALKER_INDIRECT
            #include "WalkerPose.hlsl"
            ENDHLSL
        }

        Pass
        {
            Name "MotionVectors"
            Tags { "LightMode"="MotionVectors" }
            ColorMask RG
            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex WalkerMotion
            #pragma fragment WalkerVelocity
            #pragma multi_compile_instancing
            #pragma multi_compile_local_vertex _ CROSSING_WALKER_INDIRECT
            #pragma target 4.5 CROSSING_WALKER_INDIRECT
            #include "WalkerPose.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/MotionVectorsCommon.hlsl"

            // Only this pass reads history or incurs a second link solve.
            #if defined(CROSSING_WALKER_INDIRECT)
            float _RidgeWalkerPreviousTime;
            #else
            UNITY_INSTANCING_BUFFER_START(WalkerHistory)
                UNITY_DEFINE_INSTANCED_PROP(float4, _RidgeOldGait)
                UNITY_DEFINE_INSTANCED_PROP(float4, _RidgeOldDeck)
                UNITY_DEFINE_INSTANCED_PROP(float4, _RidgeOldPlant)
                UNITY_DEFINE_INSTANCED_PROP(float4, _RidgeOldSwing)
                UNITY_DEFINE_INSTANCED_PROP(float4, _RidgeOldSupport)
            UNITY_INSTANCING_BUFFER_END(WalkerHistory)
            #endif

            struct WalkerMotionSample
            {
                float4 positionCS : SV_POSITION;
                float4 currentCS : TEXCOORD0;
                float4 previousCS : TEXCOORD1;
                UNITY_VERTEX_INPUT_INSTANCE_ID
                UNITY_VERTEX_OUTPUT_STEREO
            };

            WalkerMotionSample WalkerMotion(WalkerVertex input)
            {
                WalkerMotionSample output = (WalkerMotionSample)0;
                SetupWalker(input);
                UNITY_TRANSFER_INSTANCE_ID(input,output);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);
                float3 previous = input.positionOS;
                float3 normal = input.normalOS;
                PoseWalker(input.positionOS, input.normalOS, input.joint);
                #if defined(CROSSING_WALKER_INDIRECT)
                    float3 world = WalkerWorld(input.positionOS);
                    output.positionCS = TransformWorldToHClip(world);
                    output.currentCS = mul(_NonJitteredViewProjMatrix,float4(world,1));
                    RidgeWalkerRow row = _RidgeWalkerPoses[ridgeWalkerSlot];
                    float4 gait = row.PreviousGait;
                #else
                    output.positionCS = TransformObjectToHClip(input.positionOS);
                    output.currentCS = mul(_NonJitteredViewProjMatrix, mul(UNITY_MATRIX_M,float4(input.positionOS,1)));
                    float4 gait = UNITY_ACCESS_INSTANCED_PROP(WalkerHistory, _RidgeOldGait);
                #endif
                output.previousCS = output.currentCS;
                UNITY_BRANCH if (gait.w >= 0)
                {
                    #if defined(CROSSING_WALKER_INDIRECT)
                    gait.w = _RidgeWalkerPreviousTime;
                    PoseWalkerAt(previous,normal,input.joint,gait,row.PreviousDeck,row.PreviousSupport,
                        row.PreviousPlant,row.PreviousSwing);
                    float3 oldWorld = mul(float3x4(row.PreviousX,row.PreviousY,row.PreviousZ),float4(previous,1));
                    output.previousCS = mul(_PrevViewProjMatrix,float4(oldWorld,1));
                    #else
                    PoseWalkerAt(previous,normal,input.joint,gait,
                        UNITY_ACCESS_INSTANCED_PROP(WalkerHistory, _RidgeOldDeck),
                        UNITY_ACCESS_INSTANCED_PROP(WalkerHistory, _RidgeOldSupport),
                        UNITY_ACCESS_INSTANCED_PROP(WalkerHistory, _RidgeOldPlant),
                        UNITY_ACCESS_INSTANCED_PROP(WalkerHistory, _RidgeOldSwing));
                    output.previousCS = mul(_PrevViewProjMatrix, mul(UNITY_PREV_MATRIX_M,float4(previous,1)));
                    #endif
                }
                return output;
            }

            float4 WalkerVelocity(WalkerMotionSample input) : SV_Target
            {
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
                if (input.previousCS.w <= 0) return 0;
                return float4(CalcNdcMotionVectorFromCsPositions(input.currentCS,input.previousCS),0,0);
            }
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
            #pragma multi_compile_local_vertex _ CROSSING_WALKER_INDIRECT
            #pragma target 4.5 CROSSING_WALKER_INDIRECT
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
