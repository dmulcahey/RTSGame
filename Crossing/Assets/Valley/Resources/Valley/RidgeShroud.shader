Shader "Crossing/RidgeShroud"
{
    Properties
    {
        _Sight("Current observation", 2D) = "black" {}
        _Ink("Seat exploration", 2D) = "black" {}
        _Ground("Elevation", 2D) = "black" {}
        _Top("Ceiling", Float) = 0
        _Eddies("Mist turbulence", 2D) = "gray" {}
        _Survey("Southwest origin and size", Vector) = (0,0,1,1)
        _SeaSurface("Survey water level, inlet Z, north Z, active", Vector) = (0,0,0,0)
        _MistSeconds("Field clock", Float) = 0
    }
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" "RenderType"="Transparent" "Queue"="Transparent+420" }
        Pass
        {
            Tags { "LightMode"="UniversalForwardOnly" }
            Cull Off ZWrite Off ZTest Always
            Blend SrcAlpha OneMinusSrcAlpha
            ColorMask RGB
            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex Vertex
            #pragma fragment Fragment
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareDepthTexture.hlsl"

            TEXTURE2D(_Sight); SAMPLER(sampler_Sight);
            TEXTURE2D(_Ink); SAMPLER(sampler_Ink);
            TEXTURE2D(_Ground); SAMPLER(sampler_Ground);
            TEXTURE2D(_Eddies); SAMPLER(sampler_Eddies);
            CBUFFER_START(UnityPerMaterial)
                float4 _Survey;
                float4 _SeaSurface;
                float _MistSeconds;
                float _Top;
            CBUFFER_END

            float4 Vertex(uint id : SV_VertexID) : SV_POSITION
            {
                return GetFullScreenTriangleVertexPosition(id);
            }

            // Reuse the river spray's tileable slope and density channels.
            // Each layer drifts independently, offset along the eye ray so
            // the banks roll over each other as the player orbits the field.
            half4 Fragment(float4 pixel : SV_POSITION) : SV_Target
            {
                float2 uv = pixel.xy / _ScaledScreenParams.xy;
                float d = SampleSceneDepth(uv);
                #if UNITY_REVERSED_Z
                    bool farPlane = d <= 0;
                #else
                    bool farPlane = d >= 1;
                    d = lerp(UNITY_NEAR_CLIP_VALUE, 1, d);
                #endif
                float3 world = ComputeWorldSpacePosition(uv, d, UNITY_MATRIX_I_VP);
                // RidgeClustered copies depth after opaques. At low tilt the
                // bed projects many metres past the wet sight cell. Start
                // both the gate and mist ray on the same plane as picking.
                // This also covers a ray that exits the far edge of the bed.
                float3 eye = GetCameraPositionWS();
                if (_SeaSurface.w > .5 && eye.y > _SeaSurface.x && world.y < _SeaSurface.x)
                {
                    float along = (eye.y - _SeaSurface.x) / (eye.y - world.y);
                    float3 onWater = lerp(eye,world,along);
                    if (onWater.z >= _SeaSurface.y && onWater.z <= _SeaSurface.z &&
                        onWater.x >= _Survey.x && onWater.x <= _Survey.x + _Survey.z)
                    {
                        world = onWater;
                        farPlane = false;
                    }
                }
                float2 p = world.xz - _Survey.xy;
                float2 outside = max(-p,p-_Survey.zw);
                float edge = max(outside.x,outside.y);
                // The sky and distant backdrop can share mist in front of
                // the shore. Neither has a cell in the exploration sheet.
                bool backdrop = farPlane || edge >= 106 || world.y >= _Top;
                if (backdrop && eye.y >= _Top) return 0;
                float2 mapUV = p/_Survey.zw;
                half sight = SAMPLE_TEXTURE2D_LOD(_Sight,sampler_Sight,mapUV,0).r;
                half shoulder = SAMPLE_TEXTURE2D_LOD(_Sight,sampler_Sight,mapUV,1.4).r;
                half gate = backdrop ? 1 : 1-smoothstep(.04,.97,lerp(sight,shoulder,.35));
                if(gate<.008) return 0;

                // March from the eye. At grazing angles a leaf or a rock
                // clips the last segment without shifting the foreground
                // samples across the visibility boundary.
                float3 delta = world-eye;
                float depth = max(length(delta),.001);
                float3 ray = delta/depth;
                float entry = max(0.,eye.y-_Top)/max(-ray.y,.0001);
                float end = ray.y > 0 ? min(depth,(_Top-eye.y)/max(ray.y,.0001)) : depth;
                const float reach = 74.;
                const int steps = 10;
                // From above, retain the near-ground interval on long
                // oblique rays. Low lenses share one foreground window.
                float nearGround = (eye.y-.5*_Top)/max(-ray.y,.1);
                float start = max(entry,min(end-reach,nearGround));
                float span = clamp(end-start,0.,reach);
                float3 origin = eye + ray*start;
                float grazing = 1.-smoothstep(.12,.4,abs(ray.y));
                float stepLen = lerp(span,reach,grazing)/steps;
                // Filter only the volume to the footprint of its stride.
                // The surface gate and ink remain at their original UV/LOD.
                // Fixed jitter needs no temporal history across seat swaps.
                float sightLod = 1.+grazing;
                float phase = .5 + .6*grazing*(InterleavedGradientNoise(pixel.xy,0)-.5);
                float2 wind=float2(-.26,.115)*_MistSeconds;
                half3 sum=0;
                half density=0;
                [loop] for(int i=0;i<steps;++i)
                {
                    float segment = min(stepLen,span-i*stepLen);
                    if(segment<=0. || density>=.998h) break;
                    float3 at = origin+ray*(i*stepLen+phase*segment);
                    float2 local=at.xz-_Survey.xy;
                    float2 tc=local/_Survey.zw;
                    float h=at.y-SAMPLE_TEXTURE2D_LOD(_Ground,sampler_Ground,tc,0).r;
                    float2 boundary=max(-local,local-_Survey.zw);
                    half known=SAMPLE_TEXTURE2D_LOD(_Sight,sampler_Sight,tc,sightLod).r;
                    half3 sky=SAMPLE_TEXTURE2D_LOD(_Eddies,sampler_Eddies,(at.xz+wind)/367.,1.7).rgb;
                    half3 bank=SAMPLE_TEXTURE2D_LOD(_Eddies,sampler_Eddies,(at.zx+wind.yx*1.45+float2(.51,-.32)*h)/145.+.055*(sky.gr-.5),1.25).rgb;
                    half3 curl=SAMPLE_TEXTURE2D_LOD(_Eddies,sampler_Eddies,(at.xz+wind*2.+float2(-.61,.35)*h)/63.+.043*(bank.rg-.5),1.).rgb;
                    half plume=saturate(.47+2.25*(sky.b-.5)+1.21*(bank.b-.5)+.56*(curl.b-.5));
                    float roof=6.5+13*plume;
                    half cap=smoothstep(roof-6.,roof+1.,h);
                    half skirt=1-smoothstep(0.,27.+40.*sky.b+14.*plume,max(boundary.x,boundary.y));
                    half thickness=(1-cap)*(1-known)*skirt;
                    half alpha=1.-exp2(-segment*thickness*(.185+.067*plume));
                    // Shift some rim light to the vertical gradient at low
                    // angles. Keep the command view's overhead lighting.
                    half rim=lerp(.25*cap+.18*known,.20*cap+.12*known+.16*saturate(h/roof),grazing);
                    half light=saturate(.18+.38*plume+rim+.12*(bank.r-.5)+.22*(curl.g-.5));
                    half3 tone=lerp(half3(.012,.028,.048),half3(.185,.265,.332),light);
                    tone+=half3(.085,.094,.104)*saturate(4*cap*(1-cap)+(2-grazing)*known*(1-known));
                    half contribution=(1.-density)*alpha;
                    sum+=tone*contribution;
                    density+=contribution;
                }
                if(backdrop) return half4(sum/max(density,.001h),density*smoothstep(0.,7.,_Top-eye.y));
                // Same alpha as the north-up map. Ink is solid inside
                // unsurveyed cells, even where a short ray misses the bank.
                // Old ground retains relief under a cooler, thinner veil.
                half ink=SAMPLE_TEXTURE2D_LOD(_Ink,sampler_Ink,mapUV,0).a;
                half unknown=smoothstep(.61h,.94h,ink);
                half core=unknown*(1-smoothstep(0.,70.,edge));
                unknown=max(unknown,smoothstep(0.,12.,edge));
                half3 cloud=sum/max(density,.001h);
                cloud=lerp(half3(.014,.036,.062),cloud,saturate(density*5));
                half3 memory=half3(.022,.054,.089)+cloud*.24h;
                half3 colour=lerp(memory,cloud,unknown);
                half weight=lerp(.43h+.16h*density,density,unknown);
                return half4(colour,max(weight*gate,core));
            }
            ENDHLSL
        }
    }
}
