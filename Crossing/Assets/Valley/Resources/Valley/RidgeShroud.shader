Shader "Crossing/RidgeShroud"
{
    Properties
    {
        _Sight("Current and unknown coverage", 2D) = "black" {}
        _Ground("Elevation", 2D) = "black" {}
        _Top("Ceiling", Float) = 0
        _Eddies("Mist turbulence", 2D) = "gray" {}
        _Survey("Southwest origin and size", Vector) = (0,0,1,1)
        _WaterLevel("Mean water level", Float) = 0
        _MistDetail("Local mist detail", Float) = 2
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
            TEXTURE2D(_Ground); SAMPLER(sampler_Ground);
            TEXTURE2D(_Eddies); SAMPLER(sampler_Eddies);
            CBUFFER_START(UnityPerMaterial)
                float4 _Survey;
                float _WaterLevel;
                float _MistDetail;
                float _MistSeconds;
                float _Top;
            CBUFFER_END

            float4 Vertex(uint id : SV_VertexID) : SV_POSITION
            {
                return GetFullScreenTriangleVertexPosition(id);
            }

            // R is the fraction obscured, G the subset never surveyed.
            // The nearest grid cell has at least a quarter of the bilinear
            // weight, even at a diagonal corner. Saturate just below that
            // limit so the soft shoulder can only extend onto known ground.
            // Limit the wide lobe to keep narrow authorized openings legible.
            static const float ShoulderLimit = .78;
            half2 Coverage(float2 uv)
            {
                float2 cell = SAMPLE_TEXTURE2D_LOD(_Sight,sampler_Sight,uv,0).rg;
                float2 wide = SAMPLE_TEXTURE2D_LOD(_Sight,sampler_Sight,uv,1.65).rg;
                cell.x = 1.-cell.x;
                wide.x = 1.-wide.x;
                // Vary only the shoulder, not the sample coordinates. The
                // broad falloff stays fixed to the ground during a camera
                // move and the drifting plume cannot open a hole in a bank.
                float2 xz = uv*_Survey.zw+_Survey.xy;
                float tide = SAMPLE_TEXTURE2D_LOD(_Eddies,sampler_Eddies,xz/55.,2.).b;
                float strength = clamp(1.+1.55*(tide-.5),.83,1.20);
                float2 shoulder = ShoulderLimit*smoothstep(.015,.36,wide*strength);
                return lerp(shoulder,1.,smoothstep(0.,.23,cell));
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
                // RidgeClustered copies depth after opaques. Both river and
                // sea leave the bed several cells too far away at low tilt.
                // Stop only submerged rays crossing the public survey. A
                // closer bank, vessel or bridge still wins its depth test.
                float3 eye = GetCameraPositionWS();
                if (eye.y > _WaterLevel && world.y < _WaterLevel)
                {
                    float along = (eye.y - _WaterLevel) / (eye.y - world.y);
                    float3 onWater = lerp(eye,world,along);
                    if (all(onWater.xz >= _Survey.xy) && all(onWater.xz <= _Survey.xy+_Survey.zw))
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
                bool backdrop = farPlane || edge >= 106 || (edge>0 && world.y >= _Top);
                if (backdrop && (_MistDetail<.5 || (eye.y>=_Top && world.y>=_Top))) return 0;
                half2 cover = max(Coverage(p/_Survey.zw),smoothstep(0.,12.,edge));
                if(!backdrop && cover.x<.001h) return 0;

                // March from the eye. At grazing angles a leaf or a rock
                // clips the last segment without shifting the foreground
                // samples across the visibility boundary.
                // Derive direction from a fixed clip depth. Even rounding
                // on the eye ray must not depend on an obscured silhouette.
                float3 ray = normalize(ComputeWorldSpacePosition(uv,.5,UNITY_MATRIX_I_VP)-eye);
                float depth = dot(world-eye,ray);
                float down = max(-ray.y,.0001);
                float start = max(0.,eye.y-_Top)/down;
                float room = ray.y > 0 ? (_Top-eye.y)/max(ray.y,.0001) :
                    (min(eye.y,_Top)-_WaterLevel)/down;
                float reach = clamp(room,0.,74.);
                float surface = clamp(depth-start,0.,reach);
                // An opaque unknown cell replaces the surface completely.
                // Stopping the procedural colour at a roof or a railing
                // would print its outline in the cloud even at alpha one.
                // Finish the column using only public height and noise there.
                // The soft outer lobe, memory and backdrop still clip at depth.
                float opaque = backdrop ? 0. : smoothstep(ShoulderLimit,1.,cover.y)*(1.-smoothstep(0.,70.,edge));
                float span = surface*(1.-opaque)+reach*opaque;
                float3 origin = eye + ray*start;
                float grazing = 1.-smoothstep(.12,.4,abs(ray.y));
                // Anchor the intervals to the eye and ceiling, independent of
                // the opaque endpoint. A deeper fragment extends only the
                // final segment. Neither a leaf nor jitter can move an earlier
                // sample behind it. No temporal history survives a seat cut.
                int steps = _MistDetail>1.5 ? 10 : _MistDetail>.5 ? 6 : 0;
                float phase = .5 + .6*grazing*(InterleavedGradientNoise(pixel.xy,0)-.5);
                float stepLen = reach/max(1.,steps-1.+phase);
                float sightLod = 1.+grazing;
                float2 wind=float2(-.26,.115)*_MistSeconds;
                half3 sum=0;
                half density=0;
                float travel=0;
                [loop] for(int i=0;i<steps;++i)
                {
                    float segment = min(i==0 ? phase*stepLen : stepLen,span-travel);
                    if(segment<=0. || density>=.998h) break;
                    float3 at = origin+ray*travel;
                    travel+=segment;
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
                if(backdrop) return half4(sum/max(density,.001h),density);
                // A short ray, a thin plume or reduced detail cannot turn
                // unknown into a clearer patch than remembered ground. Fade
                // to the physical volume only beyond the playable survey.
                half3 cloud=sum/max(density,.001h);
                cloud=lerp(half3(.040,.075,.110),cloud,saturate(density*5));
                half3 memory=half3(.022,.054,.089)+cloud*.24h;
                half unknown=min(cover.x,cover.y);
                half3 colour=lerp(memory,cloud,unknown/max(cover.x,.001h));
                half weight=unknown+(cover.x-unknown)*(.43h+.16h*density);
                return half4(colour,lerp(weight,density,smoothstep(0.,70.,edge)));
            }
            ENDHLSL
        }
    }
}
