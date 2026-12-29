Shader "Crossing/ValleyRiver"
{
    Properties
    {
        _Banks("Waterline, depth and current", 2D) = "black" {}
        _Detail("Short waves and foam", 2D) = "gray" {}
        _Sheltered("Sheltered reach", Float) = 0
        _Still("Reflection alignment check", Float) = 0
        [HideInInspector] _RefractionLimit("Maximum refracted viewport shift", Float) = .038
        [HideInInspector] _BedrockFrame("Bedrock strike and phase in metres", Vector) = (1,0,0,0)
        [HideInInspector] _Estuary("Inlet station, inverse length and bearing", Vector) = (0,0,0,0)
    }
    SubShader
    {
        // Opaque colour and depth must be complete before refraction. Write
        // the surface depth before the transparent droplets and windblown mist.
        Tags { "RenderPipeline"="UniversalPipeline" "RenderType"="Transparent" "Queue"="Transparent-120" }
        Pass
        {
            Tags { "LightMode"="UniversalForwardOnly" }
            ZWrite On ZTest LEqual Blend One Zero
            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex Vertex
            #pragma fragment Fragment
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile_fragment _ _SHADOWS_SOFT _SHADOWS_SOFT_LOW _SHADOWS_SOFT_MEDIUM _SHADOWS_SOFT_HIGH
            #pragma multi_compile_fragment _ _ADDITIONAL_LIGHTS
            #pragma multi_compile_fragment _ _CLUSTER_LIGHT_LOOP
            #pragma multi_compile_fragment _ _ADDITIONAL_LIGHT_SHADOWS
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareDepthTexture.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareOpaqueTexture.hlsl"
            #include "Atmosphere.hlsl"

            TEXTURE2D(_Banks); SAMPLER(sampler_Banks);
            TEXTURE2D(_Detail); SAMPLER(sampler_Detail);
            TEXTURE2D(_ValleyWake); SAMPLER(sampler_ValleyWake);
            TEXTURE2D(_RiverViewA); SAMPLER(sampler_RiverViewA);
            TEXTURE2D(_RiverViewB); SAMPLER(sampler_RiverViewB);
            float4x4 _RiverProjectionA, _RiverProjectionB;
            float4 _RiverEyeA, _RiverEyeB;
            // Set only for the two sealed Watch receiver witnesses.
            float _RidgeReceiverProof;
            float _ValleyWakeOn;
            // Reported span entries only. XZ metres, age in seconds, strength.
            // One RGBAFloat texel for each active wet edge. The publisher
            // allocates two per span in the current report, including
            // high-index crossings, and unbinds the sheet on a sight cut.
            TEXTURE2D(_RidgeWaterHits);
            float _RidgeWaterCount, _RidgeWaterLifetime;
            CBUFFER_START(UnityPerMaterial)
                float _Still;
                float _RefractionLimit;
                float _Sheltered;
                float4 _Estuary;
                float4 _BedrockFrame;
            CBUFFER_END

            struct Varying
            {
                float4 clip : SV_POSITION;
                float3 world : TEXCOORD0;
                float2 gradient : TEXCOORD1;
                float2 uv : TEXCOORD2;
                float depth : TEXCOORD3;
                float4 channel : TEXCOORD4;
                float silt : TEXCOORD5;
            };

            #include "RidgeMarsh.hlsl"

            float4 Waterline(float2 uv)
            {
                float fade = smoothstep(0,.04,min(uv.y,1-uv.y));
                float4 bank = SAMPLE_TEXTURE2D_LOD(_Banks,sampler_Banks,uv,0);
                return lerp(float4(0,1,.5,.23),bank,fade);
            }

            // Dispersive wave trains. The vector contains height and its x,z
            // derivatives so specular motion and the displaced silhouette agree.
            float3 Wave(float2 p, float2 direction, float lengthM, float height, float phase)
            {
                float k = 6.2831853 / lengthM;
                float a = dot(direction,p) * k + _ValleySeconds * sqrt(9.81*k) + phase;
                float s,c;
                sincos(a,s,c);
                return float3(height*s, height*k*c*direction);
            }

            #include "ValleySea.hlsl"

            // CurrentDetail stores the gradient of a periodic height field
            // (eight main lobes per repeat) in RG and height in B. Each
            // train travels in its own basis. Rotate its slopes back to the
            // common wind frame and retain the unbent pixel derivatives.
            float3 WavePacket(float2 reach, float2 du, float2 dv, float2 axis,
                              float2 cyclesPerMetre, float2 phase, float2 tilt)
            {
                float2 advance = float2(-axis.y,axis.x);
                float2 q = float2(dot(reach,axis),dot(reach,advance));
                float2 u = float2(dot(du,axis),dot(du,advance));
                float2 v = float2(dot(dv,axis),dot(dv,advance));
                float3 detail = SAMPLE_TEXTURE2D_GRAD(_Detail,sampler_Detail,
                    q*cyclesPerMetre + phase,u*cyclesPerMetre,v*cyclesPerMetre).rgb;
                float2 slope = (detail.rg-.495)*tilt;
                return float3(axis*slope.x + advance*slope.y,detail.b);
            }

            // The broad wind patches roll over smaller opposing wave trains.
            // Change their relative strength, never their world-space phase,
            // as gusts travel over a headland or through a current seam.
            float2 WindCrests(float2 p, float2 dx, float2 dz, float pixel, float2 curls,
                              float3 sea, float2 inland, float2 flow, float3 gusts,
                              float windBias, out float crest)
            {
                float2 wind = _Estuary.zw;
                float2 lateral = float2(wind.y,-wind.x);
                float2 reach = float2(dot(p,lateral),dot(p,wind));
                float2 du = float2(dot(dx,lateral),dot(dx,wind));
                float2 dv = float2(dot(dz,lateral),dot(dz,wind));
                float t = _ValleySeconds;
                // The local current bends a packet a few centimetres. Never
                // multiply a changing bearing by world position or time.
                float2 slip = flow * rsqrt(.16+dot(flow,flow));
                float2 current = float2(dot(slip,lateral),dot(slip,wind));
                float2 bend = (curls-.47)*float2(1.32,.91)
                            + inland.x*current*(curls.y-curls.x)*.54
                            + float2(.43,-.25)*(gusts.y-.5);
                // About 90 and 39 cm between short crests. The broader
                // faces carry the quiet water. Wind opens shorter, steeper
                // patches across them. Velocities follow gravity dispersion.
                const float2 mainScale = float2(.089,.139);
                const float2 sideScale = float2(.116,.318);
                float3 mainSea = WavePacket(reach+bend,du,dv,float2(.96,-.28),
                    mainScale,float2(.04,1.18)*t*mainScale,float2(.41,.72));
                float3 sideSea = WavePacket(reach-.71*bend.yx,du,dv,float2(.8660254,.5),
                    sideScale,float2(.37,.71)+float2(-.07,.78)*t*sideScale,float2(.28,.69));
                float2 ridge = smoothstep(.377,.573,float2(mainSea.z,sideSea.z));
                float shortShare = smoothstep(.13,.91,.67*gusts.y+.33*gusts.x+.24*windBias);
                float crossing = smoothstep(.27,.82,lerp(ridge.x,ridge.y,.16+.68*shortShare));
                float2 wave = mainSea.xy*(.44+1.08*ridge.x)*(1.27-.96*shortShare)
                            + sideSea.xy*(.47+1.21*ridge.y)*(.21+1.19*shortShare);

                // Short teeth form on the windward shoulders, then vanish
                // into the rough sky lobe as their projected size falls.
                // Explicit gradients are valid even on a distance boundary.
                UNITY_BRANCH if (pixel < .084)
                {
                    const float2 shortScale = float2(.39,.78);
                    float3 teeth = WavePacket(reach+.62*bend,du,dv,float2(.8,-.6),
                        shortScale,float2(.17,.43)+float2(.02,.50)*t*shortScale,float2(.22,.43));
                    wave += teeth.xy*(.43+.90*crossing+.23*windBias)*(1-smoothstep(.022,.084,pixel));
                }
                UNITY_BRANCH if (pixel < .019)
                {
                    const float2 capScale = float2(1.71,2.86);
                    float3 capillary = WavePacket(reach-.29*bend,du,dv,float2(.8,-.6),
                        capScale,float2(.64,.13)+float2(-.01,.28)*t*capScale,float2(.15,.25));
                    wave += capillary.xy*(.22+.79*crossing)*(1-smoothstep(.004,.019,pixel));
                }
                // Wind on open pockets crosses the pool independently of
                // the current. Resolve the long fronts, break up only their
                // exposed shoulders, and lose fetch at submerged roots.
                float clearRun = smoothstep(.06,.86,sea.z);
                float opening = smoothstep(.27,.76,.49*gusts.x+.34*gusts.z+.17*gusts.y+
                    .13*windBias+.16*_RidgeClimate.x);
                float draft = clearRun*opening;
                float brook = .36+.48*smoothstep(.07,1.29,length(flow))+.21*draft;
                float pool = .115+.14*gusts.x+.57*draft;
                float stream = lerp(brook,pool,inland.y);
                float fetch = lerp(.58+.42*sea.y,stream,inland.x);
                float strength = sea.x*fetch*(.36+1.11*gusts.x+.18*gusts.z+.15*_RidgeClimate.x)
                               * (1-smoothstep(.089,.25,pixel));
                crest = saturate(crossing*strength);
                return (lateral*wave.x+wind*wave.y)*strength;
            }

            Varying Vertex(float3 position : POSITION, float4 channel : TEXCOORD0)
            {
                Varying o;
                float3 world = TransformObjectToWorld(position);
                float2 p = world.xz;
                float2 uv = (p + float2(10,34)) * float2(.05,.0125);
                o.uv = uv;
                o.channel = channel;
                o.silt = 0;
                UNITY_BRANCH
                if (channel.w < 0)
                {
                    o.silt = SiltTongue(p);
                    float3 swell = SeaSwell(p,channel);
                    world.y += swell.x;
                    o.world = world;
                    o.gradient = swell.yz;
                    o.clip = TransformWorldToHClip(world);
                    o.depth = -TransformWorldToView(world).z;
                    return o;
                }
                float4 bank = Waterline(uv);
                float fade = smoothstep(0, .045, min(uv.y,1-uv.y));
                float t = _ValleySeconds;
                float2 phase = p + float2(.065*sin(p.y*.82 + t*.55), t*.64 + .15*sin(p.x*1.76));
                float3 train = Wave(phase,float2(.23,.973),3.17,.038,0) +
                               Wave(phase,float2(-.55,.835),1.62,.015,1.84) +
                               Wave(phase,float2(.81,.586),1.04,.008,3.11) +
                               Wave(phase,float2(-.105,.994),.68,.005,.86);
                float3 wake = SAMPLE_TEXTURE2D_LOD(_ValleyWake,sampler_ValleyWake,uv,0).rgb * _ValleyWakeOn;
                if (_Sheltered > .5)
                {
                    // Ridge. The nose of the standing wave stays on the bar.
                    // Calm the long swell in its lee. Short ripples still pass
                    // over the crest independently of the source of aeration.
                    float speed = length(bank.ba * 4 - 2);
                    train *= lerp(.11,.42,smoothstep(.05,1.5,speed));
                    train += channel.w * Wave(phase,float2(.31,.951),1.27,.021,1.22);
                    train.x += .038 * channel.w;
                }
                float3 total = train * (.32 + .68 * smoothstep(.01,.58,bank.g)) + wake;
                total *= (1-_Still) * fade;
                world.y += total.x;
                o.world = world;
                // Keep analytical slopes independent of the contact field. Enabling
                // a local splash must not flatten the rest of the river for 9 s.
                o.gradient = train.yz * (.32 + .68 * smoothstep(.01,.58,bank.g)) * fade;
                o.clip = TransformWorldToHClip(world);
                o.depth = -TransformWorldToView(world).z;
                return o;
            }

            float4 Current(float2 p, float2 flow, float phase, float cycle)
            {
                float t = (phase-.5) * cycle;
                float2 q = p - flow * t;
                float4 river = SAMPLE_TEXTURE2D(_Detail,sampler_Detail,q*float2(.117,.28));
                float4 capillary = SAMPLE_TEXTURE2D(_Detail,sampler_Detail,
                    float2(q.x+q.y*.34, q.y-q.x*.41+_ValleySeconds*.17) * float2(.40,.66));
                return float4((river.rg-.5)*.14+(capillary.rg-.5)*.08,
                    (river.b-.5)*1.38 + (capillary.b-.5)*.51 + .5, capillary.a);
            }

            // Two short traces through the measured vector field, half a
            // cycle apart. Sample velocity midway so a strand turns around a
            // shoulder instead of passing through its tip. Only the departure
            // point changes. The UV.w crest never adds downstream velocity.
            float2 RidgeTrace(float2 uv, float2 flow, float outside, float dt)
            {
                // On the outer reaches the mesh already supplies the entire
                // drift. Avoid two clamped central-map reads in those pixels.
                float2 departure = flow * dt;
                UNITY_BRANCH
                if (outside < 1)
                {
                    float2 midpoint = uv - flow * dt * float2(.025,.00625);
                    float4 field = Waterline(midpoint);
                    // Dry texels carry no useful velocity. Shorten a trace if
                    // its midpoint reaches the rim rather than sampling across it.
                    float wet = (1-outside) * (1-smoothstep(.47,.5,field.r)) * smoothstep(0,.03,field.g);
                    float brake = 1-(1-outside)*smoothstep(.47,.91,field.r);
                    departure = lerp(flow*brake, field.ba*4-2, wet) * dt;
                }
                return departure;
            }

            void RidgeCurrent(float2 p, float2 drift, float2 twist, float t,
                              out float4 ripples, out float4 strands)
            {
                float2 q = p - drift;
                // Short wind waves crossing broader transverse current lines.
                // Rotate the sampled gradient back into the river frame.
                float4 broad = SAMPLE_TEXTURE2D(_Detail,sampler_Detail,
                    (q + .18*twist) * float2(.102,.306));
                float2 crossWind = float2(.80*q.x+.60*q.y, .80*q.y-.60*q.x);
                float4 fine = SAMPLE_TEXTURE2D(_Detail,sampler_Detail,
                    (crossWind + float2(-.09,.16)*t) * float2(.31,.74));
                float2 d = (fine.rg-.5) * float2(.041,.077);
                float2 slope = (broad.rg-.5) * float2(.057,.124)
                             + float2(.80*d.x-.60*d.y, .60*d.x+.80*d.y);
                ripples = float4(slope, .61*broad.b + .39*fine.b, fine.a);
                // Narrow lengthwise filaments fold around the bank vortices.
                strands = SAMPLE_TEXTURE2D(_Detail,sampler_Detail,
                    (q + twist + .13*(broad.rg-.5)) * float2(.36,.092));
            }

            // A pressure ridge and trailing dip start on each actual wet
            // rail. There is no accumulated field to survive a sight cut.
            // Return the radial surface slope and the breaking front.
            float3 SpanPressure(float2 p, float2 flow)
            {
                float3 response = 0;
                float lifetime = max(.001,_RidgeWaterLifetime);
                [loop] for (int k = 0; k < (int)_RidgeWaterCount; k++)
                {
                    float4 hit = LOAD_TEXTURE2D(_RidgeWaterHits,int2(0,k));
                    float age = hit.z;
                    if (age < 0 || age >= lifetime) continue;
                    float2 along = p - hit.xy - flow * (.31 * age);
                    float radius = age * 2.65;
                    float d2 = dot(along,along);
                    if (d2 > (radius+.48)*(radius+.48)) continue;
                    float d = sqrt(max(d2,.0001));
                    float x = (d-radius) / (.27 + .09*age);
                    float energy = saturate(hit.w) * (1-smoothstep(0,lifetime,age));
                    float front = exp2(-2*x*x);
                    float tail = exp2(-1.4*(x+1.7)*(x+1.7));
                    response.xy += along / d * energy * (.12*tail-.23*front) * smoothstep(0,.16,d);
                    response.z += energy * front;
                }
                return response;
            }

            float3 Reflected(float3 world, float3 normal, float3 v, float foam, float footprint, float anchor,
                             float2 leeSlope, out float mirrorShare)
            {
                mirrorShare = 0;
                float3 ray = reflect(-v, normal);
                float3 farSky = _Sheltered > .5 ? ValleySky(ray) : Dusk(ray, 1.6);
                float3 da = _WorldSpaceCameraPos - _RiverEyeA.xyz;
                float3 db = _WorldSpaceCameraPos - _RiverEyeB.xyz;
                float tolerance = _Sheltered > .5 ? .0001 : .05;
                bool overhead = _RiverEyeA.w > .5 && dot(da,da)<tolerance;
                if (!overhead && !(_RiverEyeB.w > .5 && dot(db,db)<tolerance)) return farSky;
                // The wall shelters short wind ripples in the mirror. Keep
                // the long swell, moving wake and rain on the reflected hull.
                UNITY_BRANCH
                if (any(leeSlope != 0))
                {
                    float3 calm = normal + normal.y * float3(leeSlope.x,0,leeSlope.y);
                    ray = reflect(-v,normalize(calm));
                }
                float3 planeRay = float3(-v.x,v.y,-v.z);
                float3 offset = (ray - planeRay) * min(6.4, .11 * distance(world,_WorldSpaceCameraPos) + 2.1);
                // Keep the mirror attached to the foot of each wall. Only
                // open water can pull the projected image far from its base.
                offset *= lerp(1, .79 * anchor * (1-.21*saturate(v.y)), _Sheltered);
                float4 projected = float4(world + clamp(offset, -2.16,2.16), 1);
                float4 clip = overhead ? mul(_RiverProjectionA,projected) : mul(_RiverProjectionB,projected);
                float2 uv = .5 + .5*clip.xy / max(.00001,clip.w);
                float2 edge = min(uv,1-uv);
                float valid = smoothstep(0,.028,min(edge.x,edge.y)) * step(.001,clip.w);
                float roughness = (1 - _Still) * (.65 + foam * 2.9 + .45 * saturate(1-v.y));
                roughness = lerp(roughness, (1-_Still) * (.13 + 1.45*footprint + 1.52*foam), _Sheltered);
                float3 reflected = overhead
                    ? SAMPLE_TEXTURE2D_LOD(_RiverViewA,sampler_RiverViewA,uv,roughness).rgb
                    : SAMPLE_TEXTURE2D_LOD(_RiverViewB,sampler_RiverViewB,uv,roughness).rgb;
                // The bridge pilot strips are five times diffuse white. Let
                // bright reflections roll off without tinting the open reach
                // or dimming the actual navigation lamps above the water.
                float excess = max(0, max(reflected.r,max(reflected.g,reflected.b)) - 1);
                float rolloff = 1 - _Sheltered * .43 * excess / (1.32 + excess);
                reflected *= rolloff;
                mirrorShare = valid * rolloff;
                return lerp(farSky, reflected, valid);
            }

            // The bilinear opaque image can see a bright rail even when the
            // single depth texel at the bent ray lies behind it. Reject the
            // whole reconstruction footprint. At half resolution each of
            // the four contributing colours already spans 2x2 depth texels.
            float FrontDepth(float2 query)
            {
                #if defined(PLATFORM_SUPPORT_GATHER)
                float nearest = 0;
                if (_Sheltered > .5)
                {
                    float2 texel = abs(_CameraOpaqueTexture_TexelSize.xy);
                    float2 q = ClampAndScaleUVForBilinear(UnityStereoTransformScreenSpaceTex(query),texel);
                    float4 depths = 0;
                    if (texel.x > 1.5 * abs(_CameraDepthTexture_TexelSize.x))
                    {
                        float2 baseUV = (floor(q * _CameraOpaqueTexture_TexelSize.zw - .5) + .5) * texel;
                        float4 a = GATHER_RED_TEXTURE2D_X(_CameraDepthTexture,sampler_PointClamp,baseUV);
                        float4 b = GATHER_RED_TEXTURE2D_X(_CameraDepthTexture,sampler_PointClamp,baseUV+float2(texel.x,0));
                        float4 c = GATHER_RED_TEXTURE2D_X(_CameraDepthTexture,sampler_PointClamp,baseUV+float2(0,texel.y));
                        float4 d = GATHER_RED_TEXTURE2D_X(_CameraDepthTexture,sampler_PointClamp,baseUV+texel);
                        #if UNITY_REVERSED_Z
                            depths = max(max(a,b),max(c,d));
                        #else
                            depths = min(min(a,b),min(c,d));
                        #endif
                    }
                    else depths = GATHER_RED_TEXTURE2D_X(_CameraDepthTexture,sampler_PointClamp,q);
                    #if UNITY_REVERSED_Z
                        nearest = max(max(depths.x,depths.y),max(depths.z,depths.w));
                    #else
                        nearest = min(min(depths.x,depths.y),min(depths.z,depths.w));
                    #endif
                }
                else nearest = SampleSceneDepth(query);
                return nearest;
                #else
                return SampleSceneDepth(query);
                #endif
            }

            float3 Refracted(float2 uv, float3 world, float depth, float pixel, float3 n, float3 v, float shadow, float daylight,
                             float light, float caustic, float sky, float3 sea, float2 inland, float2 basin, float3 banks,
                             out float path, out float shorePath, out float shelfDepth, out float washPath, out float lee,
                             out float2 bedPoint)
            {
                float bottom = LinearEyeDepth(SampleSceneDepth(uv), _ZBufferParams);
                float thickness = max(0, bottom-depth);
                // Depth is along camera forward. Measure the visible vertical
                // drop separately from the path taken by a bent light ray.
                float rayScale = rcp(max(.25,abs(TransformWorldToViewDir(v,false).z)));
                shorePath = thickness * rayScale;
                washPath = shorePath;
                lee = 0;
                float drop = shorePath * saturate(v.y);
                float2 query;
                float inclination = 1;
                float3 bent = 0;
                float projected = 0;
                float wallDrop = 0;
                float optical = 0;
                if (_Sheltered > .5)
                {
                    // Project the air-to-water ray to the first bed estimate.
                    // Bound excursions near disocclusions and the image edge.
                    bent = refract(-v,n,AirToWater);
                    inclination = max(.35,-bent.y);
                    // A vertical bank stays in the ray longer than a flat
                    // bed. Intersect the visible face, fading out grazing
                    // or receding hits and the contact fringe. A hull is
                    // still a wall when it crosses into the estuary.
                    float3 hit = world - v * shorePath;
                    float3 face = SafeNormalize(cross(ddx(hit),ddy(hit)));
                    float incoming = dot(face,v);
                    float entering = dot(face,-bent) * sign(incoming);
                    float steep = 1-smoothstep(.12,.60,abs(face.y));
                    // A ray along a pier can travel many times the width of
                    // the wash. Project onto the visible wall at water level.
                    // Keep the eye distance for uncertain silhouettes, flat
                    // beds and hits too far below the surface to touch it.
                    float wall = steep * smoothstep(.06,.20,abs(incoming))
                               * smoothstep(.04,.22,sea.z-drop) * (1-smoothstep(.5,1.1,drop));
                    float across = saturate(abs(incoming) * rsqrt(max(.64,dot(face.xz,face.xz))));
                    float wallWeight = wall * sea.x * (1-_Still);
                    washPath *= lerp(1,across,wallWeight);
                    // Orient the visible face toward the eye. Waves travel
                    // opposite the inlet bearing. Lose its shelter over the
                    // first metre or so of water beyond the wet face.
                    float downwind = saturate(-sign(incoming)*dot(face.xz,_Estuary.zw));
                    lee = wallWeight * downwind * (1-smoothstep(.28,1.42,washPath));
                    float weight = smoothstep(0,.10,entering) * smoothstep(.025,.25,shorePath);
                    float travel = shorePath * min(1.5,abs(incoming)/max(.10,entering));
                    // A steep *bed* triangle is not a wall above the sounding.
                    // Give extra path length only to a protruding receiver.
                    // Adjacent triangles of the same shoal have different
                    // derivatives even at an identical depth on their join.
                    wallDrop = lerp(steep,wall,sea.x) * weight * max(0,travel*inclination-drop);
                    // The straight eye ray can clear a submerged bar and
                    // hit the deep channel behind it. Bound both the bend
                    // and absorption by the local sea sounding in that case.
                    // Keep closer hulls, steep faces and river paths intact.
                    float bedDrop = lerp(drop,min(drop,sea.z),sea.x);
                    optical = (bedDrop+wallDrop)/inclination;
                    float3 target = world + bent * min(6,optical);
                    float2 shift = ComputeNormalizedDeviceCoordinates(target, UNITY_MATRIX_VP) - uv;
                    float2 edge = min(uv,1-uv);
                    // Squeeze the offset, not the image. Letting the shift
                    // consume most of the edge margin drags the last few
                    // rows of the bed into long vertical streaks.
                    float limit = min(_RefractionLimit,.20*min(edge.x,edge.y));
                    projected = limit * rsqrt(dot(shift,shift)+limit*limit+1e-8);
                    query = uv + shift * projected;
                }
                else
                {
                    float2 shift = TransformWorldToViewDir(float3(n.x,0,n.z), false).xy;
                    query = saturate(uv + shift * float2(.67,1) * min(.079,thickness*.33/max(1,depth)));
                }
                // FrontDepth vetoes a bent sample if *any* contributing
                // colour could be in front. It is not the sounding under
                // this pixel. On a distant shoal even an imperceptible bend
                // could select the near end of a 4x4 depth footprint and
                // alternate metres of absorption on successive screen rows.
                // Resolve displacement in actual opaque texels. Keep the
                // direct bed until a quarter texel, then blend only the
                // two valid endpoints. Never sample between them.
                float2 bendUV = query-uv;
                float2 steps = abs(bendUV * _CameraOpaqueTexture_TexelSize.zw);
                float span = max(steps.x,steps.y);
                float resolved = lerp(1,smoothstep(.25,1,span),sea.x*_Sheltered);
                float through = bottom;
                UNITY_BRANCH if (resolved > 0)
                    through = LinearEyeDepth(FrontDepth(query), _ZBufferParams);
                // Reject offsets that cross the silhouette of a foreground bank.
                // A shift sized for deep water can also land on a submerged
                // foreground ledge. That short optical path cannot support
                // the deep offset. Keep it from cloning the rim offshore.
                float front = _Sheltered > .5 ? max(.025, min(6.,thickness) * .40) : .025;
                float offsetWeight = 1;
                if (resolved <= 0 || through <= depth + front)
                {
                    query = uv;
                    through = bottom;
                    projected = 0;
                }
                else if (_Sheltered > .5 && sea.x > 0 && through <= depth + 2*front)
                {
                    // An offset reaching a ledge must lose support before
                    // the hard veto, even when the next texel remains wet.
                    offsetWeight = resolved*lerp(1.0,smoothstep(front,1.63*front,through-depth),sea.x);
                    // Keep the foreground veto. Just inside its valid side,
                    // see whether the next opaque texel along the bend hits
                    // a nearer ledge. Never fetch colour from that next tap.
                    UNITY_BRANCH
                    if (span > 1)
                    {
                        float nextDepth = LinearEyeDepth(FrontDepth(query + bendUV/span), _ZBufferParams);
                        if (nextDepth <= depth + front)
                        {
                            // Fraction of this texel still clear before the
                            // cutoff. Blend only the two valid endpoints so
                            // an intermediate sample cannot cross a pile.
                            float support = (through - (depth + front)) / (through - nextDepth);
                            offsetWeight *= lerp(1.0,smoothstep(0.0,1.0,support),sea.x);
                        }
                    }
                }
                else offsetWeight = resolved;
                through = lerp(bottom,through,offsetWeight);
                path = clamp(through-depth,0,12);
                if (_Sheltered > .5)
                {
                    float reach = max(0,through-depth)*rayScale;
                    // The displaced receiver gives the return path on a
                    // slope. Do not project the camera-facing bed triangle
                    // across a ridge into the next one. Fade in the extra
                    // distance only as the valid ray reaches deeper ground,
                    // never beyond the sounded column or a closer hull.
                    float behind = smoothstep(.035,.42,reach-shorePath);
                    float bedPath = min(sea.z/inclination,reach);
                    optical += sea.x * behind * max(0,bedPath-optical);
                    path = min(12,min(optical,reach));
                }
                // Use the unshifted visible bottom for shore contact. Otherwise
                // a rippling normal drags the waterline up and down a quay.
                // A submerged hull or pile shortens the optical path and
                // catches the contact fringe. It does not raise the seabed.
                // Blend to the public sounding over the same reach as the
                // sea material so neither silt colour nor surf follows it.
                shelfDepth = lerp(drop,sea.z,sea.x);
                // Anchor the drowned bedding to the same bounded ray. An
                // occlusion or viewport limit returns it to the direct bed.
                bedPoint = world.xz + lerp(-v.xz*shorePath,bent.xz*min(path,6.0),projected*offsetWeight);
                float3 bed = SampleSceneColor(query);
                UNITY_BRANCH
                if (offsetWeight < 1)
                {
                    // Same clamp and filter as SampleSceneColor. This tap is
                    // conditional, so specify mip zero without derivatives.
                    float2 centre = ClampAndScaleUVForBilinear(UnityStereoTransformScreenSpaceTex(uv),
                                                              _CameraOpaqueTexture_TexelSize.xy);
                    float3 direct = SAMPLE_TEXTURE2D_X_LOD(_CameraOpaqueTexture,sampler_CameraOpaqueTexture,centre,0).rgb;
                    bed = lerp(direct,bed,offsetWeight);
                }
                // Keep one defined result across the nested Metal branches.
                float3 result = bed;
                if (_Sheltered > .5)
                {
                    // Warm shallow silt follows the visible relief. Red light
                    // attenuates first along the longer refracted path.
                    float3 transmission = exp(-float3(.80,.42,.40)*path);
                    // Keep the extra depth optical. Foam and wash still
                    // follow the measured shallows at the waterline.
                    float shelf = exp(-.80*(shelfDepth+wallDrop));
                    // Only remove the diffuse sky part of scattering. The
                    // refracted bed and the direct beam already own their light.
                    float3 baseDeep = float3(.013,.038,.042);
                    float3 baseShelf = float3(.049,.063,.049);
                    float3 deep = lerp(baseDeep,float3(.036,.111,.116),shadow) - baseDeep*(1-sky);
                    float3 shallows = lerp(baseShelf,float3(.161,.191,.116),shadow) - baseShelf*(1-sky);
                    float3 haze = lerp(deep,shallows,shelf) * (.80+.39*light);
                    float3 silt = bed * (1 + 1.08*shadow*caustic*shelf*smoothstep(.02,.32,shorePath));
                    result = lerp(haze,silt,transmission);
                    UNITY_BRANCH
                    if (sea.x > 0)
                    {
                        // Keep inland identity through the shallow apron.
                        // SeaBed clears the short optical path independently.
                        float3 estuary = SeaBed(world, bent.xz, pixel, bed, path, inclination,
                                                min(sea.z,shelfDepth), sea.y, inland, basin, banks, shadow, daylight, caustic, light, sky);
                        result = lerp(result,estuary,sea.x);
                    }
                }
                else
                {
                    float3 absorption = exp(-float3(.99,.405,.32)*path);
                    bed = bed * float3(.61,.85,.92) * (1+caustic*shadow*1.8);
                    float3 darkWater = float3(.011,.057,.073);
                    float3 scattering = lerp(darkWater,float3(.032,.161,.177),shadow) - darkWater*(1-sky);
                    scattering *= lerp(.58,1.38,light) * (.59+.41*saturate(dot(n,v)));
                    scattering += float3(.075,.144,.12) * caustic * shadow * exp(-.37*path);
                    result = absorption * bed + (1-absorption) * scattering;
                }
                return result;
            }

            void RiverLamp(Light lamp, float3 n, float3 v, inout float3 color, inout float3 spray)
            {
                float nh = saturate(dot(n,SafeNormalize(lamp.direction+v)));
                float3 direct = lamp.color * lamp.distanceAttenuation * lamp.shadowAttenuation;
                color += direct * (.089+7.5*pow(nh,171));
                spray += direct * (.19 + .42*saturate(dot(n,lamp.direction)));
            }

            float WaveFootprint(float3 n)
            {
                float3 dx = ddx(n), dz = ddy(n);
                return saturate(7.5 * sqrt(dot(dx,dx)+dot(dz,dz)));
            }

            half4 Fragment(Varying i) : SV_Target
            {
                float2 p = i.world.xz;
                float2 uv = GetNormalizedScreenSpaceUV(i.clip);
                float2 inland = InlandWater(i.channel.w);
                // The last river row shares the sea vertex tag. Carry its
                // current and silt across that row, then disperse them with
                // the same public mixing reach as ValleySea.EstuaryFlow.
                // The southern outlet and closed pools retain their own flow.
                float seaMix = SeaMix(p);
                float inlet = _ValleyOutlet.z > 0 && i.channel.w < 0 ? smoothstep(-.38,-.06,(p.y-_Estuary.x)*_Estuary.y) : 0;
                inland.x = max(inland.x,inlet*(1-seaMix));
                float tidal = i.channel.w < 0 ? max(max(seaMix,inlet),inland.x) : 0;
                float exposure = lerp(saturate(-1-i.channel.w),.14*(1-inland.y),inland.x);
                float3 sea = float3(tidal,exposure,max(0,i.channel.x));
                float4 bank = Waterline(i.uv);
                // Blend the close bank scan into the mesh's shore distance,
                // two-component current and standing rock wake on the bends.
                float outside = _Sheltered * (1 - step(.001,_ValleyOutlet.w) * smoothstep(.035,.14,min(i.uv.y,1-i.uv.y))
                    * smoothstep(0,.07,min(i.uv.x,1-i.uv.x)));
                float metres = lerp(bank.g * 4, clamp(i.channel.x,.08,4),outside);
                float rapid = max(0,i.channel.w) * _Sheltered;
                float2 flow = lerp(bank.ba * 4 - 2, i.channel.yz, outside);
                float nearBank = 1-smoothstep(.04,1.37,metres);
                float shear = saturate(bank.r / .47) * smoothstep(.02,.17,metres) * _Sheltered * (1-outside);
                float4 wake = SAMPLE_TEXTURE2D_LOD(_ValleyWake,sampler_ValleyWake,i.uv,0) * _ValleyWakeOn;
                wake *= smoothstep(0,.04,min(i.uv.y,1-i.uv.y))*(1-inland.x)*(1-_Sheltered*step(_ValleyOutlet.w,0));
                float4 meander, fine, rafts, silk, swirl;
                float2 dx = ddx(p), dz = ddy(p);
                float pixel = max(length(dx),length(dz));
                // Surveyed inland reaches share the same public current
                // and bed as the wet mesh. A fixed 8-lobe detail sample
                // groups their finer rills into 38–70 m sediment fans.
                // Filter in world metres. The sampled banks do not move
                // with the advecting capillary field or camera distance.
                float2 basin = 0;
                float breeze = 0;
                UNITY_BRANCH if (_Sheltered > .5 && inland.x > 0)
                {
                    const float2 axis = float2(.8,-.6), crossAxis = float2(.6,.8);
                    const float2 scale = float2(.0032,.0018);
                    float2 broadUV = float2(dot(p,axis),dot(p,crossAxis))*scale;
                    float2 du = float2(dot(dx,axis),dot(dx,crossAxis))*scale;
                    float2 dv = float2(dot(dz,axis),dot(dz,crossAxis))*scale;
                    float3 field = SAMPLE_TEXTURE2D_GRAD(_Detail,sampler_Detail,broadUV,du,dv).rgb;
                    basin.x = smoothstep(.365,.583,field.b);
                    basin.y = smoothstep(.08,1.24,length(flow))*(1-inland.y);
                    breeze = smoothstep(.33,.65,.50*field.r+.50*field.g);
                }
                // Recover the horizontal sounding gradient from the same
                // interpolated public triangles. A vertical half metre of
                // water can otherwise whiten several metres of level mud.
                float2 change = ddx(i.channel.x)*dz-ddy(i.channel.x)*dx;
                float determinantXZ = dx.x*dz.y-dx.y*dz.x;
                float area = abs(determinantXZ);
                float2 deepening = float2(change.y,-change.x)*sign(determinantXZ)/max(area,1e-7);
                // The public sounding is continuous, its per-face slope is
                // not. Resolve a tidal facet only in the film where it sets
                // the run-up. Beyond the toe the measured upwind fetch
                // carries shelter across the triangulated chart. Keep the
                // stream gradient for directional flow and bank impacts.
                float gradeWeight = lerp(1-smoothstep(.12,.72,sea.z),1.0,inland.x);
                float bankGrade = length(deepening);
                float2 swellSlope = i.gradient;
                float angularVariance = 0;
                // Preserve the exact near-field grade, river waves and pools.
                // A grazing ray through a narrow pixel still resolves the bank.
                UNITY_BRANCH if (_Sheltered > .5 && i.channel.w < 0 && inland.x < 1 &&
                                 sea.x > 0 && _Still < .5 && area > SeaNearSpan*SeaNearSpan)
                {
                    float2 ocean = SeaViewSwell(p,i.gradient,sea,sqrt(area),pixel,angularVariance);
                    swellSlope = lerp(ocean,i.gradient,inland.x);
                    angularVariance *= 1-inland.x;
                }
                float2 slope = swellSlope + wake.gb;
                float2 facets = 0;
                float2 windWave = 0;
                float3 gusts = 0;
                float windBias = RidgeStudyAt(p,3);
                // Across a submerged bar the gradient points into deeper
                // water. Exposed facets and opposing flows keep moving.
                // Reeds and mud occupy the slack side of a measured shelf.
                float2 outflow = deepening * rsqrt(.016+dot(deepening,deepening));
                float exposureWind = lerp(2*sea.y-1,dot(outflow,_Estuary.zw),gradeWeight);
                // At command scale interpolate the fine sediment by its
                // shared world coordinates instead of the coarse mesh
                // diagonals. Distant water keeps the vertex approximation.
                float silt = i.silt;
                float localBed = sea.x*(1-_Still)*(1-smoothstep(2.75,4.72,sea.z))
                               * (1-smoothstep(.13,.42,pixel));
                UNITY_BRANCH if (localBed > 0 && _Sheltered > .5)
                    silt = lerp(silt,SiltTongue(p),localBed);
                float slack = smoothstep(.04,.69,.58*silt-.24*exposureWind
                              +.25-.13*windBias-.23*basin.y);
                float shallow = sea.x*(1-_Still)*(1-smoothstep(.46,2.65,sea.z))
                              * (1-gradeWeight*smoothstep(.28,.81,bankGrade))*(1-smoothstep(.23,.71,pixel));
                // Use the real sounding to localize the exposed face,
                // clear chute and backwater. Pools have no current, but a
                // wind can cross their surface and meet the opposite bank.
                float3 banks = 0;
                float nearBed = sea.x*(1-_Still)*(1-smoothstep(1.63,3.07,sea.z))
                              * (1-smoothstep(.17,.58,pixel));
                UNITY_BRANCH if (nearBed>0 && _Sheltered>.5)
                    banks = nearBed*MarshSorting(p,silt,windBias);
                // A sheltered patch extends beyond its emergent stems.
                // Let the lee follow the public sounding and the broad
                // deposited lobe through the mouth. A cross-current or
                // exposed gravel tongue breaks the slick back into waves.
                float shelter = smoothstep(.13,.83,.53+.51*silt-.37*basin.y-.31*sea.y
                                          +.16*inland.y-.13*windBias);
                float slick = shelter*sea.x*(1-_Still)*(1-smoothstep(.57,3.45,sea.z));
                float calm = max(slick*(1-.56*banks.y),
                    shallow*saturate(.68*slack+.63*banks.z-.46*banks.y)*(.82+.18*inland.x));
                float crest = 0;
                float pressure = 0;
                UNITY_BRANCH
                if (_Sheltered > .5)
                {
                    // Move the common texture origin with the main current.
                    // Cross-fade just the local deviation from that velocity
                    // so coherent open water never rewinds on a phase reset.
                    float t = _ValleySeconds * (1-_Still);
                    // A closed pool has no downstream conveyor. Its
                    // detail stays with the bed as wind passes over it.
                    float2 bulk = float2(0,-.98*(1-smoothstep(.10,.90,inland.y)));
                    float2 q = p - bulk*t;
                    meander = SAMPLE_TEXTURE2D(_Detail,sampler_Detail,
                        float2(p.x*.055, p.y*.041+t*.014));
                    float2 curl = float2(meander.g-.5, .5-meander.r);
                    float2 twist = curl*(.19+.41*shear+.27*nearBank+.19*rapid);
                    // Bend the continuous field across eddies instead of
                    // stamping the same straight comb on each reach. The
                    // warp lives in public world coordinates so zoom and
                    // movement cannot swim or reset the ripple pattern.
                    float2 backwater = float2(.8*curl.x-.6*curl.y,.6*curl.x+.8*curl.y);
                    q += inland.x*(1.38*backwater+flow*(meander.b-.5)*.68);
                    float phase = frac(t/1.68 + .43*meander.b);
                    float weight = smoothstep(0,1,1-abs(2*phase-1));
                    float dtA = (phase-.5)*1.68, dtB = (frac(phase+.5)-.5)*1.68;
                    float2 a = RidgeTrace(i.uv,flow,outside,dtA) - bulk*dtA;
                    float2 b = RidgeTrace(i.uv,flow,outside,dtB) - bulk*dtB;
                    float4 smallA, smallB, foamA, foamB;
                    RidgeCurrent(q,a,twist,t,smallA,foamA);
                    RidgeCurrent(q,b,twist,t,smallB,foamB);
                    fine = lerp(smallB,smallA,weight);
                    silk = lerp(foamB,foamA,weight);
                    float transit = smoothstep(.07,1.47,length(flow));
                    facets = fine.xy * (.39+.54*transit+.51*shear+.84*rapid);
                    // Resolve the current along the actual curving reach.
                    // Wind opens small patches on otherwise calm pools.
                    float gust = smoothstep(.33,.74,meander.b+.29*curl.y);
                    float2 along = flow * rsqrt(.04+dot(flow,flow));
                    float2 train = along * dot(along,facets);
                    float2 creek = (.23+.58*gust)*facets+.51*train;
                    facets = lerp(facets,lerp(creek,facets*(.13+.44*gust),inland.y),inland.x);
                    // Let the wind spectrum take over from the river strands.
                    // Subdue capillaries in the lee, never the public
                    // swell, wake texture, pressure fronts or falling rain.
                    facets *= (1-.24*sea.x)*(1-.76*slick);
                    slope += facets;
                    // Blend sampled coverage so the outer edges do not
                    // sweep sideways as the two traces exchange weight.
                    float2 drift = q + .62*twist + .27*(silk.rg-.5);
                    rafts = lerp(SAMPLE_TEXTURE2D(_Detail,sampler_Detail,(drift-b)*float2(.147,.057)),
                                 SAMPLE_TEXTURE2D(_Detail,sampler_Detail,(drift-a)*float2(.147,.057)),weight);
                    // The coarse outer strips cannot displace short waves.
                    // Tilt their reflected facets with the broader advected
                    // gradient, strongest across the fast part of each bend.
                    slope += outside * transit * (1-.55*slick) *
                        (float2(.062*(rafts.r-.5),0) - .095*flow*(rafts.g-.5));
                    swirl = SAMPLE_TEXTURE2D(_Detail,sampler_Detail,
                        (p + .51*(rafts.rg-.5) + float2(0,t*.13))*float2(.058,.035));
                    // Long disturbances turn with the current. Use
                    // crossing fronts in slack water. Withdraw the short
                    // trains at range before their texture becomes a comb.
                    UNITY_BRANCH if (inland.x > 0)
                    {
                        float2 fronts = swirl.rg-.495;
                        float2 crossFlow = float2(-along.y,along.x);
                        float2 runs = fronts.r*crossFlow + 1.8*fronts.g*along;
                        float2 surface = lerp(fronts,runs,basin.y);
                        float energy = (.26+.74*breeze)*(.19+.81*smoothstep(.04,1.63,sea.z))*(1-.65*slick);
                        float resolve = 1-smoothstep(.25,1.7,pixel);
                        // Use the same underlying normal for reflected
                        // light, refraction and the solar footprint.
                        slope += inland.x * (resolve*energy*.215*surface
                                     - (1-resolve)*.82*swellSlope);
                    }
                    UNITY_BRANCH
                    if (i.channel.w < 0 && pixel < SeaChopLimit)
                    {
                        float2 chop = SeaChop(p,curl,swirl,sea.x,sea.y,sea.z,pixel,inland,flow,windBias,gusts);
                        // Damp the short chop around sheltered stems.
                        // Keep long displacement, wake and rain independent.
                        chop *= (1-.89*calm)*(1+.57*banks.y);
                        slope += chop;
                        facets += chop;
                        UNITY_BRANCH if (pixel < .25 && _Still < .5 && sea.x > 0)
                        {
                            windWave = WindCrests(p,dx,dz,pixel,float2(swirl.b,meander.b),sea,inland,flow,
                                                  gusts,windBias,crest);
                            windWave *= (1-.91*calm)*(1+.82*banks.y);
                            // Short waves deflect the bed less than the sky.
                            // Damp the last ripples in the thin film on land.
                            slope += windWave*((.17+.12*inland.x)*smoothstep(.018,.49,sea.z));
                        }
                    }
                    UNITY_BRANCH
                    if (_RidgeWaterCount > .5 && i.channel.w >= 0)
                    {
                        float3 pulse = SpanPressure(p,flow);
                        slope += pulse.xy;
                        pressure = saturate(pulse.z);
                    }
                }
                else
                {
                    // Rescue uses its original current and contact simulation.
                    float t = _ValleySeconds;
                    meander = SAMPLE_TEXTURE2D(_Detail,sampler_Detail,
                        float2(p.x*.074,p.y*.062+t*.059));
                    flow += (meander.rg-.5)*(.12+.44*nearBank+.32*shear);
                    float phase = frac(t*.415 + .16*meander.b);
                    float4 a = Current(p,flow,phase,2.41);
                    float4 b = Current(p,flow,frac(phase+.5),2.41);
                    fine = lerp(b,a,1-abs(2*phase-1));
                    slope += fine.xy * (1.2+nearBank+1.41*wake.a);
                    float2 drift = flow - float2(0,-1.06);
                    float2 q = p + float2(.44*(meander.b-.5),t*1.06) + slope*(1-_Still)*.24;
                    float2 deflection = (meander.rg-.5)*.68 + (fine.xy*1.55);
                    float2 uvA = q - drift * ((phase-.5)*2.41) + deflection;
                    float2 uvB = q - drift * ((frac(phase+.5)-.5)*2.41) + deflection;
                    rafts = lerp(SAMPLE_TEXTURE2D(_Detail,sampler_Detail,uvB*float2(.132,.083)),
                                 SAMPLE_TEXTURE2D(_Detail,sampler_Detail,uvA*float2(.132,.083)),
                                 1-abs(2*phase-1));
                    silk = SAMPLE_TEXTURE2D(_Detail,sampler_Detail,q*float2(.175,.043));
                    swirl = SAMPLE_TEXTURE2D(_Detail,sampler_Detail,
                        (q + (silk.rg-.5)*.63 + float2(0,t*.26))*float2(.069,.065));
                }
                slope *= 1 - _Still;
                float rainTip = 0;
                float3 ring = 0;
                UNITY_BRANCH if (_RidgeClimate.x > 0 && _RainDetail > 0 && _Still < .5)
                {
                    float3 contact = RidgeRainContact(i.world,_ValleySeconds,pixel) * RidgeOpenSky(i.world);
                    slope += contact.xy * .095;
                    rainTip = contact.z;
                    // The first splash stays on the primary ray. Resolve
                    // overlapping fronts only on nearby exposed seawater.
                    UNITY_BRANCH if (_Sheltered > .5 && sea.x > 0 && pixel < .086)
                        ring = sea.x * SeaRain(i.world,flow,pixel,_ValleySeconds);
                }
                float3 n = normalize(float3(-slope.x,1,-slope.y));
                // Filter the unresolved short waves before adding the
                // separate mirror and solar responses.
                float footprint = WaveFootprint(n);
                float3 v = GetWorldSpaceNormalizeViewDir(i.world);
                float4 coord = TransformWorldToShadowCoord(i.world, true);
                Light sun = GetMainLight(coord, true, true);
                sun.color *= RidgeSunWindow(i.world,sun.direction);
                float shadow = lerp(sun.shadowAttenuation,1,GetMainLightShadowFade(i.world));
                float threads = saturate((silk.b-.43)*2.25 + (swirl.b-.44)*1.38 + .24*fine.w);
                float upstream = Waterline(i.uv + float2(0,.027)).g * 4;
                float eddy = (1-smoothstep(.02,2.45,upstream)) * saturate(metres - upstream) * (1-outside);
                float caustic = saturate((1-abs(silk.b+fine.z-.92)*5.1)*.47+fine.w*.32);
                float irradiance = saturate(.48+.85*(swirl.b-.5)+.54*(fine.z-.5)+.37*(silk.b-.5)
                                           + dot(n.xz,sun.direction.xz)*.89);
                float path, shorePath, shelfDepth, washPath, lee;
                float daylight = lerp(1, saturate(dot(sun.color,float3(.25,.50,.25))), _Sheltered);
                // A shelf is seen through the same wind packets as its
                // reflection. Resolve their bend over a clear shallow bed.
                // The contact, foreground veto and viewport bound are shared.
                float lens = sea.x*(1-_Still)*smoothstep(.08,.87,sea.z)*(1-smoothstep(3.1,6.2,sea.z));
                float2 tiltBed = lens*(.47*windWave+.31*facets);
                float3 throughFilm = normalize(n - n.y*float3(tiltBed.x,0,tiltBed.y));
                float2 bedPoint;
                float3 water = Refracted(uv,i.world,i.depth,pixel,throughFilm,v,shadow*daylight,daylight,irradiance,caustic,
                                         DeckLight(i.world,n),sea,inland,basin,banks,path,shorePath,shelfDepth,washPath,lee,bedPoint);
                float channel = smoothstep(.28,.72,swirl.b*.58 + rafts.b*.42);
                float trail = pow(saturate(wake.a),.71);
                // Separate floating bubbles from submerged milkiness.
                // Resolve torn pocket edges with the filtered Voronoi seams.
                float patchiness = smoothstep(.29,.68,rafts.b*.68 + silk.b*.32);
                float filament = saturate((fine.z-.43)*2.55+fine.w*.51+threads*.38);
                float lace = smoothstep(.48,.82,filament*.64 + patchiness*.61);
                float bubbles = saturate(.15 + .58*fine.w + .27*rafts.a + .48*lace);
                float foam, fresnel;
                float3 film = n;
                float3 sunFacet = n;
                float3 mirror = n;
                float grazing = 1-saturate(dot(n,v));
                if (_Sheltered > .5)
                {
                    // A rock facing open water catches the current. Its lee
                    // receives only the broken tails of the passing streaks.
                    // Depth limits the wash on the actual visible geometry.
                    float approach = saturate(upstream-metres) * (1-outside);
                    float edge = 1-smoothstep(.018,.25,min(shorePath,metres));
                    float shoal = 1-smoothstep(.17,1.04,shelfDepth);
                    float wash = edge * (.06+.42*approach+.21*rapid+.12*shear);
                    float breaker = saturate(1.29*rapid + .37*shear + .19*eddy);
                    float fibre = smoothstep(.43,.68,.64*silk.b+.23*rafts.b+.13*fine.z+.07*silk.a);
                    float patches = saturate(.56*fibre+.32*bubbles+.23*patchiness+.17*silk.a-.13);
                    // Long broken rafts form over the shallow fast tongue.
                    // Keep a dark gap between them and the attached bow.
                    float streak = smoothstep(.43,.70,.58*rafts.b+.42*silk.b);
                    float riffle = shoal * saturate(dot(flow,flow)-.28) * (.08+.29*streak);
                    foam = saturate((breaker + riffle)*patches + wash*(.12+.88*patches)
                                  + pressure*(.13+.41*bubbles+.28*patches));
                    // Diffuse submerged air follows the same torn edge. Keep
                    // quiet water transparent between adjacent rock groups.
                    float3 churnLight = lerp(float3(.83,.88,.93),float3(1.14,1.10,1.05),channel);
                    // In a reach dominated by wind, avoid printing the
                    // advected river fibres a second time into the volume.
                    water *= lerp(churnLight,float3(.78,.84,.79),
                                  sea.x*(1-_Still)*(.36+.64*smoothstep(.25,2.65,path)));
                    water += float3(.041,.067,.060) * (breaker + riffle) * (.14+.86*patches)
                           * (.47+.53*shadow*daylight) * (1-_Still);
                    UNITY_BRANCH
                    if (i.channel.w < 0)
                    {
                        UNITY_BRANCH if (inland.x < 1)
                            SeaWash(sea.x*(1-inland.x),sea.y,sea.z,shelfDepth,washPath,patches,swellSlope,
                                    swirl.b,float4(facets,fine.zw),shadow*daylight,water,foam);
                        // The outer bend scours the wall. Let the throat
                        // of a moving creek collect short rafts of bubbles.
                        // Standing water keeps a thin dark wet contact.
                        UNITY_BRANCH if (inland.x > 0)
                        {
                            float rock = smoothstep(.038,.46,sea.z-washPath);
                            float shore = sea.z/clamp(bankGrade,.16,1.0);
                            float contact = lerp(shore,min(washPath,shore),rock);
                            // Negative bathymetric derivative along the
                            // measured stream means flow into shallows. An
                            // oblique bank catches short tongues of wash.
                            // Keep the downstream lee and still pools calm.
                            float speed = length(flow);
                            float slip = smoothstep(.28,.98,speed);
                            float impact = smoothstep(.016,.34,-dot(flow,deepening));
                            float moving = smoothstep(.035,.36,speed)*(1-inland.y);
                            float throwback = moving*saturate(impact+.83*rock);
                            float eddies = smoothstep(.38,.61,.55*meander.b+.45*rafts.b);
                            float churn = smoothstep(.31,.72,.49*patches+.34*silk.b+.17*swirl.b);
                            // Spread a submerged plume out of an actual
                            // upstream impact, keeping the airy part close
                            // to the face. Fold the tails into slack gaps
                            // before the next stone. Calm ponds get no surf.
                            float opening = smoothstep(.22,.78,.51*basin.x+.49*eddies);
                            float run = (.15+.72*opening)*(.56+.67*slip+.33*rock)
                                      + throwback*(.44+.83*eddies);
                            float cut = 1-smoothstep(.021,run,contact);
                            float fringe = cut*smoothstep(.032,.105,contact);
                            float rush = moving*(.12+.51*slip+.38*rock);
                            float returnWash = fringe*churn*rush*(.13+.91*eddies);
                            float braid = (1-smoothstep(.18,.52+.84*opening,contact)) *
                                smoothstep(.39,.72,patches)*smoothstep(.09,.31,contact);
                            float laceEdge = smoothstep(.36,.69,.48*patches+.31*rafts.b+.21*fine.w);
                            float surge = throwback*smoothstep(.05,.24,contact)
                                        * (1-smoothstep(.26,.86+run,contact));
                            float flecks = surge*laceEdge*(.21+.46*churn);
                            float bubblesNear = 1-smoothstep(.20,.91,pixel);
                            float foamEdge = returnWash+.49*braid*rush+flecks+.14*foam*moving;
                            foam = lerp(foam,saturate(foamEdge)*bubblesNear,inland.x);
                            water *= 1-inland.x*cut*(.12+.24*meander.b+.29*rock);
                            water += float3(.057,.127,.118)*surge*(.17+.83*laceEdge)
                                   * inland.x*(.22+.78*shadow*daylight)*(1-_Still);
                        }
                        // Ground the contact in both the chart and the
                        // visible receiver. Never drag foam along a bent
                        // bed lookup or across deep water behind a pile.
                        float vertical = saturate(v.y);
                        float depthHere = min(sea.z,shorePath*vertical);
                        float face = smoothstep(.036,.53,sea.z-washPath*vertical);
                        float wet = sea.x*(1-_Still);
                        float head = smoothstep(.06,.81,exposureWind)*lerp(1.0,smoothstep(.035,.32,bankGrade),gradeWeight);
                        float surgePower = saturate(.16+.49*head+.51*face+.23*sea.y);
                        float bankRun = min(washPath,sea.z/lerp(1.0,clamp(bankGrade,.16,1.0),gradeWeight));
                        float contactFade = 1-smoothstep(.16,.64,pixel);

                        // Sort the apron into long, washed tongues of
                        // gravel and slack pockets of suspended fines.
                        // The bar is fixed to the ground. Place the gravel
                        // on the mean refracted ray below it. Use the
                        // shorter visible column on a stone, hull or pile.
                        float column = min(depthHere,path);
                        float scour = .5;
                        float gravel = .5;
                        float grooves = 0;
                        float cleft = 0;
                        float ledge = 0;
                        // Continue the surveyed strike below the wash. An
                        // intervening hull shortens the column but does not
                        // carry the submerged joints up onto its sides.
                        float slab = localBed*smoothstep(.13,.52,column)*(1-smoothstep(.14,.71,sea.z-depthHere));
                        float marsh = wet*contactFade*(1-smoothstep(.72,2.76,sea.z))
                                    * (1-gradeWeight*smoothstep(.48,.86,bankGrade));
                        float2 bar = _BedrockFrame.xy, cut = float2(-bar.y,bar.x);
                        UNITY_BRANCH if ((depthHere < 3.64 || slab > 0) && contactFade > 0 && wet > 0)
                        {
                            const float2 scale = float2(.013,.057);
                            float3 grit = SAMPLE_TEXTURE2D_GRAD(_Detail,sampler_Detail,
                                float2(dot(p,bar),dot(p,cut))*scale,
                                float2(dot(dx,bar),dot(dx,cut))*scale,
                                float2(dot(dz,bar),dot(dz,cut))*scale).rgb;
                            // Fractures in the public bed divert the inner
                            // arm of the fan back towards the main current.
                            float exposed = smoothstep(.29,.72,grit.b+.29*(grit.r-.5)-.17*(grit.g-.5)
                                                     -.19*silt+.09*exposureWind+.13*banks.x);
                            scour = lerp(.5,exposed,contactFade*(1-smoothstep(2.4,3.64,depthHere)));
                            UNITY_BRANCH if (slab > 0)
                            {
                                // Drowned courses about 1.1 m along strike
                                // and 44 cm across it. Long seams split into
                                // plates only on the scoured side of each bar.
                                const float2 course = float2(.016,.041);
                                float2 frame = float2(dot(bedPoint,bar),-dot(bedPoint,cut)) + _BedrockFrame.zw;
                                float4 slate = SAMPLE_TEXTURE2D_GRAD(_Detail,sampler_Detail,
                                    (frame+.36*(grit.rg-.5))*course,
                                    float2(dot(dx,bar),-dot(dx,cut))*course,
                                    float2(dot(dz,bar),-dot(dz,cut))*course);
                                float raised = .58*slate.b+.42*grit.b+.29*(slate.r-slate.g);
                                ledge = smoothstep(.38,.61,raised+.11*exposed-.065*silt);
                                cleft = slate.a*(1-smoothstep(.037,.20,pixel));
                            }
                            UNITY_BRANCH if (marsh > 0)
                            {
                                // The 56-cell seam channel gives submerged
                                // cobbles 14–27 cm across. Fade the small
                                // shadow slits before they alias in motion.
                                const float2 grain = float2(.067,.126);
                                float4 fleck = SAMPLE_TEXTURE2D_GRAD(_Detail,sampler_Detail,
                                    float2(dot(bedPoint,cut),dot(bedPoint,bar))*grain+.069*(grit.rg-.5),
                                    float2(dot(dx,cut),dot(dx,bar))*grain,
                                    float2(dot(dz,cut),dot(dz,bar))*grain);
                                gravel = smoothstep(.31,.69,.71*fleck.b+.29*grit.b+.21*(fleck.r-fleck.g));
                                grooves = fleck.a*(1-smoothstep(.018,.105,pixel));
                            }
                        }
                        float fines = saturate(.13+.27*slack+.37*slick+.24*basin.x-.33*scour+.26*banks.z);
                        float wade = marsh*smoothstep(.015,.29,column);
                        // At the head of each bar the receiver comes
                        // through the thin film. The coarse, raised grains
                        // catch daylight while the gaps retain dark silt.
                        float sift = smoothstep(.21,.81,.53*scour+.28*gravel+.33*banks.x-.19*fines);
                        float worn = wade*(1-smoothstep(.47,1.86,column))*sift;
                        float3 mineral = lerp(float3(.45,.71,.74),float3(1.83,1.62,1.17),gravel);
                        water *= lerp(float3(1,1,1),mineral*(1-.59*grooves),worn);
                        // Settle pearl-green fines over the exposed shelf,
                        // darker tea in the sheltered inlet. A submerged
                        // face must not borrow the light of a distant bar.
                        float beam = daylight*(.30+.70*shadow);
                        float shoalBand = smoothstep(.038,.68,column)*(1-smoothstep(1.32,3.64,depthHere));
                        float suspension = saturate(.39+.23*fines+.16*_RidgeClimate.x-.24*worn);
                        float3 vein = lerp(float3(.017,.097,.111),float3(.043,.234,.196),scour);
                        float3 pocket = lerp(float3(.021,.078,.065),float3(.109,.126,.069),gravel);
                        float3 tint = lerp(vein,pocket,fines);
                        float suspended = wet*contactFade*shoalBand*suspension*(1-.87*face)*(1-.66*slab*ledge);
                        water = lerp(water,tint*beam,suspended);
                        float deep = smoothstep(.79,3.45,column);
                        float cutWater = smoothstep(.18,.83,.5-.28*silt+.25*scour-.14*basin.x);
                        float3 trough = lerp(float3(.008,.048,.057),float3(.004,.059,.099),cutWater);
                        float loss = wet*deep*(.24+.40*cutWater)*(.73+.27*inland.x)*(1-.52*banks.x);
                        water = lerp(water,trough*daylight*(.49+.51*shadow),loss);
                        // The flooded fissures lose light between the
                        // green slate faces. The rock keeps its actual
                        // shading. A moving caustic lights the raised lip.
                        float crowns = ledge*(1-.91*cleft);
                        float3 deposit = lerp(float3(.34,.56,.57),float3(1.46,1.29,.89),crowns);
                        water *= lerp(float3(1,1,1),deposit*(1-.44*cleft),slab);
                        water += float3(.081,.092,.044)*slab*crowns*caustic*shadow*daylight
                               * RidgeClearAir()*(1-.77*fines);

                        // Run-up and the broken returning curl use the same
                        // moving packet as the short waves. At a vertical
                        // face they turn over in place. A sloping toe lets
                        // the water spread further. Leave a dark seam, clear
                        // gaps between impacts and no surf on a quiet pool.
                        float front = smoothstep(.19,.78,.54*gusts.z+.24*crest
                                              +.20*patches+.14*gusts.x+.09*windBias);
                        float push = (.29+.69*surgePower)*(.66+.49*front+.26*windBias);
                        float reach = .11+push*(.38+.68*gusts.z+.24*scour)*(1-.32*face);
                        float lip = 1-smoothstep(.022,reach,bankRun);
                        float laceTip = smoothstep(.29,.62,.37*silk.b+.37*patches+.26*fine.w);
                        float release = smoothstep(.013,.105+.04*gusts.x,bankRun);
                        float curl = abs(bankRun-reach*(.48+.43*rafts.b));
                        float rolled = 1-smoothstep(.014+.016*gusts.x,.068+.13*push,curl);
                        float pockets = smoothstep(.29,.61,.37*swirl.b+.41*rafts.b+.22*silk.a);
                        float braid = lip*(.14+.68*laceTip)+rolled*pockets*(.43+.61*fine.w);
                        // A breaker curls around the windward side of
                        // a sill. Keep the quiet pocket behind it clear.
                        float hit = head*(.28+.72*face)*(1-slack);
                        float flash = smoothstep(.32,.66,.55*swirl.b+.31*patches+.14*silk.a);
                        float thrown = wet*(1-inland.y)*(1-.77*lee)*surgePower*contactFade;
                        float washBack = thrown*release*(1-.79*calm)
                                       * (front*braid + hit*flash*rolled*(.45+.6*crest));
                        // A gust breaks against isolated upwind stones.
                        // Closed pools gather only brief wind flecks and
                        // stranded bubbles. No tidal breaker or false flow.
                        float facingBank = smoothstep(-.29,.82,-exposureWind);
                        float gustFace = smoothstep(.14,.68,.55*gusts.z+.28*front+.33*crest+.17*breeze);
                        float washSeat = saturate(.26*face+.51*facingBank+.51*banks.y-.62*banks.z);
                        float windFroth = wet*release*contactFade*washSeat*(1-.82*lee)
                                        * (1-.93*calm)*gustFace;
                        float drift = smoothstep(.37,.65,.26*rafts.b+.35*silk.b+.39*swirl.b);
                        float beads = drift*(.54*rolled+.43*lip*laceTip)*(.24+.76*flash);
                        float wavelet = windFroth*beads*(.46+.54*(1-inland.y));
                        // A short returning sheet fans out beyond the
                        // attached wash. Resolve its broken rim on exposed
                        // shelves only. No rolling swell on the inland pool.
                        float sprayRun = (.44+.78*front+.52*scour)*(.58+.65*surgePower);
                        float returnTip = abs(bankRun-sprayRun*(.63+.58*meander.b));
                        float rimWidth = .09+.23*patches;
                        float sheet = (1-smoothstep(.02,rimWidth,returnTip))
                                    * smoothstep(.11,.35,bankRun)*release;
                        float storm = thrown*(1-inland.x)*(1-.84*calm)*front;
                        float recede = sheet*storm*smoothstep(.25,.69,.39*rafts.b+.31*fine.w+.30*silk.a);
                        foam += (1-foam)*saturate(washBack+wavelet+.87*recede);
                        // A thin meniscus on visible stone and culms, broken
                        // by the finer ripples. No surf line around a still pond.
                        float seam = 1-smoothstep(.012,.076+.137*gravel,bankRun);
                        float skin = smoothstep(.004,.025,bankRun)*seam*marsh;
                        float returnLight = smoothstep(.43,.72,.53*silk.b+.29*fine.z+.18*rafts.b);
                        // A quiet wall catches a darker, glassy foot.
                        // Keep the short wet seam attached even when the
                        // first visible receiver is a steep submerged face.
                        float rim = wet*contactFade*(1-smoothstep(.018,.17+.19*gravel,bankRun));
                        float poolFoot = rim*saturate(.24*face+.28*slick+.18*fines);
                        water *= 1-wet*contactFade*lip*(.14+.29*face+.13*(1-scour));
                        float foot = wet*contactFade*(1-smoothstep(.031,.29+.31*scour,bankRun));
                        water *= (1-.34*skin)*(1-poolFoot)*(1-foot*(.23+.31*face));
                        water += float3(.194,.236,.188)*skin*returnLight*daylight*(.26+.74*shadow);
                        water += float3(.038,.121,.117)*(washBack+recede)*daylight*(.19+.81*shadow);
                        // Only the short wind field dies in the lee. Keep
                        // the measured current, wakes and rain independent.
                        float2 ripple = 1.67*facets*sea.x*(1-smoothstep(.32,.8,footprint))
                                      + windWave*(1.11+.38*crest);
                        // Short trains break up the mirror in open seams but
                        // lose energy in the silt pockets. Preserve the attached
                        // foot of a reflection and the unmodified swell outside.
                        float trains = smoothstep(.32,.65,.56*meander.b+.44*silk.b);
                        float stillGap = smoothstep(.018,.27,min(bankRun,shorePath));
                        // Short facets run along the shore on exposed
                        // reaches. The lee retains a glassier reflection.
                        float2 side = float2(-outflow.y,outflow.x);
                        float2 rill = side*fine.x + outflow*(.38*fine.y);
                        float rippleBand = marsh*stillGap*(1-.92*calm)*(1+.72*banks.y);
                        ripple *= lerp(1,.24+stillGap*(.57+trains*(1.17+.42*windBias)),marsh);
                        ripple *= (1-.84*calm)*(1+.52*banks.y);
                        ripple += gradeWeight*rippleBand*(.18+.33*trains)*rill;
                        ripple *= (1-.8*lee)*(1-_Still);
                        ripple *= rsqrt(1+3.45*dot(ripple,ripple));
                        // Wind steers the narrow solar return. Short rings
                        // turn the broad sky return and the anchored mirror
                        // without scattering the sun into subpixel sparks.
                        film = normalize(n - n.y*float3(ripple.x,0,ripple.y));
                        sunFacet = normalize(lerp(n,film,.55+.14*crest));
                        float3 tilt = n.y*float3(ring.x,0,ring.y);
                        // Resolve the low side of the same capillary field
                        // in the planar return. Its existing foot stays fixed.
                        float windReturn = .14+.18*gusts.x+.11*crest
                            + inland.x*stillGap*(.095+.21*trains+.12*_RidgeClimate.x);
                        windReturn *= 1-.72*max(calm*marsh,slick);
                        mirror = normalize(n - n.y*float3(ripple.x,0,ripple.y)*windReturn - .075*tilt);
                        film = normalize(n - n.y*float3(ripple.x,0,ripple.y) - tilt);
                        grazing = 1-saturate(dot(film,v));
                    }
                    // Dielectric water with an integrated sky return for
                    // unresolved facets. Keep the reflected light and bank
                    // silhouettes attached in the grazing waterfront view.
                    fresnel = .0204 + .9796*pow(grazing,5);
                    // The shallow receiver should read through quiet facets.
                    // Keep the sky on the grazing side of the same crests.
                    float skyReturn = .044+.19*grazing+.067*grazing*grazing;
                    // Keep the dielectric reflection, including its
                    // grazing limit. The additional unresolved wind lobe
                    // sees less sky on a calm pool than in an open gust.
                    float roughSky = saturate(.17+.48*breeze+.23*basin.y+.16*_RidgeClimate.x);
                    skyReturn *= lerp(1,roughSky,inland.x*(1-smoothstep(.23,.76,grazing))*(1-_Still));
                    // Resolve broad slicks between the short crests. Calm
                    // patches return less sky, but keep the dielectric
                    // floor and the actual reflected scene at grazing angles.
                    float facetsSeen = saturate(.41*gusts.x+.27*gusts.z+.52*crest+.17*_RidgeClimate.x);
                    float resolved = sea.x*(1-_Still)*(1-smoothstep(.12,.42,pixel));
                    skyReturn *= lerp(1,.42+1.13*facetsSeen,resolved*(1-grazing));
                    float shoalLight = .44+.56*smoothstep(.10,2.12,path);
                    fresnel += (1-fresnel)*skyReturn*lerp(1,shoalLight,sea.x*(1-_Still)*(1-grazing));
                }
                else
                {
                    water *= lerp(float3(.63,.75,.84),float3(1.32,1.18,1.07),channel);
                    water += float3(.018,.041,.039)*eddy*(.34+threads);
                    fresnel = .036 + .954*pow(grazing,5);
                    float contact = 1-smoothstep(.03,.54,path);
                    float waveFront = smoothstep(.065,.47,length(wake.gb)) * smoothstep(-.02,.19,wake.r);
                    float froth = saturate(nearBank*(.17+.52*meander.z) + trail*.78 + contact*.47
                                          + waveFront*.57 + eddy*.48);
                    foam = smoothstep(.115,.68,froth*(.13+.73*lace+.49*threads)) * bubbles;
                    foam += (1-foam) * smoothstep(.49,.95,threads) * (.12+.48*eddy+.55*trail)*patchiness;
                }
                foam *= (1-_Still);
                float anchor = smoothstep(.025,.85,min(washPath,metres));
                // The reflected scene now sees more of the capillary
                // slope than the bed. Filter its own angular variation.
                float mirrorShare;
                float3 reflection = Reflected(i.world,mirror,v,max(wake.a,foam*_Sheltered),WaveFootprint(mirror),
                                              anchor,facets*(.5*lee),mirrorShare);
                float3 light = sun.color * shadow;
                float3 h = SafeNormalize(sun.direction+v);
                float spread = 1 + _Sheltered*footprint*footprint*4;
                // Project the pixel box variance (1/12 per axis) onto
                // the two slopes. Broaden and dilute the same sun lobe.
                const float sharpness = 740;
                float3 sx = ddx(sunFacet), sy = ddy(sunFacet);
                spread += sea.x * (sharpness/24) * (dot(sx,sx)+dot(sy,sy));
                spread += sharpness * angularVariance;
                float glint = pow(saturate(dot(h,sunFacet)),sharpness/spread) * (4.36/spread);
                // Narrow the skirt over resolved crests. Move energy into
                // short glints without inventing a light or a second path.
                float skirt = 48+51*crest*(1-footprint);
                glint += pow(saturate(dot(h,film)),skirt) * (.14*(skirt+1)/49);
                // Keep a sharp path only under an actual clear key. The
                // covered sky already supplies broad light and rain rings.
                glint *= lerp(1,RidgeClearAir(),sea.x*(1-_Still));
                float3 spray = float3(.58,.71,.72)*(.35+shadow*.65+fine.w*.19+.17*irradiance);
                spray *= daylight;
                float3 color = lerp(water,reflection,fresnel);
                // A rough patch of microfacets on the impact crest
                // redistributes sky light around the reflection. Use
                // the same broad cloud bearing as the wet atmosphere.
                float spreadSky = 0;
                UNITY_BRANCH if (ring.z > 0)
                {
                    // The canopy of fine wavelets reflects a larger patch
                    // of the same sky where a resolved crest faces the eye.
                    // Only the leaning face of the expanding wave can
                    // catch the bright sky. Crossing crests interrupt the
                    // arc without moving the impact or resetting its age.
                    float facing = dot(v.xz,ring.xy)*rsqrt(.014+dot(ring.xy,ring.xy));
                    float arc = smoothstep(-.18,.74,facing+2*dot(n.xz,v.xz));
                    spreadSky = ring.z * (.12+.85*arc);
                    color = lerp(color,RidgeRainLight(reflect(-v,film)),spreadSky);
                }
                color += light*glint;
                color += float3(.75,.86,1) * rainTip;
                color += float3(.048,.083,.091) * trail * (1-_Still) * (.36+patchiness) * (1-fresnel);
                #if defined(_ADDITIONAL_LIGHTS)
                InputData inputData = (InputData)0;
                inputData.positionWS = i.world;
                inputData.normalizedScreenSpaceUV = uv;
                #if USE_CLUSTER_LIGHT_LOOP
                [loop] for (uint lightIndex = 0; lightIndex < min(URP_FP_DIRECTIONAL_LIGHTS_COUNT, MAX_VISIBLE_LIGHTS); ++lightIndex)
                {
                    CLUSTER_LIGHT_LOOP_SUBTRACTIVE_LIGHT_CHECK
                    // Ridge's extra directional is a broad bank bounce. It
                    // lights froth but must not cast a second sharp sun path.
                    Light fill = GetAdditionalLight(lightIndex,i.world,half4(1,1,1,1),true);
                    if (_Sheltered > .5)
                    {
                        float3 bounce = fill.color * fill.distanceAttenuation * fill.shadowAttenuation
                            * saturate(dot(n,fill.direction));
                        spray += .37*bounce;
                        color += float3(.009,.018,.019)*bounce;
                    }
                    else RiverLamp(fill, n, v, color, spray);
                }
                #endif
                uint count = GetAdditionalLightsCount();
                LIGHT_LOOP_BEGIN(count)
                    RiverLamp(GetAdditionalLight(lightIndex,i.world,half4(1,1,1,1),true), mirror, v, color, spray);
                LIGHT_LOOP_END
                #endif
                color = lerp(color,spray,foam*.93);
                // Compare black against coded receivers under the same
                // geometry, depth test, air, shroud and final camera response.
                // R is water even without a mirror. G needs a valid projected
                // sample. B is its mixing weight before aerial attenuation.
                UNITY_BRANCH if (_Sheltered>.5 && _RiverAirOrigin.w==0 &&
                                 (_RidgeReceiverProof==1 || _RidgeReceiverProof==2))
                {
                    float projectedWeight = mirrorShare*fresnel*(1-spreadSky)*(1-.93*foam);
                    color = .25*(_RidgeReceiverProof-1)*float3(1,mirrorShare>0 ? 1:0,saturate(projectedWeight));
                }
                return half4(AerialPerspective(color,i.world,v,_Sheltered),1);
            }
            ENDHLSL
        }
    }
}
