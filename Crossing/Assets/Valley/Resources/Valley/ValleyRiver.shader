Shader "Crossing/ValleyRiver"
{
    Properties
    {
        _Banks("Waterline, depth and current", 2D) = "black" {}
        _Detail("Short waves and foam", 2D) = "gray" {}
        _Sheltered("Sheltered reach", Float) = 0
        _Still("Reflection alignment check", Float) = 0
        [HideInInspector] _RefractionLimit("Maximum refracted viewport shift", Float) = .038
        [HideInInspector] _Estuary("Inlet station, inverse length and bearing", Vector) = (0,0,0,0)
        [HideInInspector] _TidalCuts("Surveyed estuary", Float) = 0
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
            float _ValleySeconds, _ValleyWakeOn;
            // Reported span entries only. XZ metres, age in seconds, strength.
            // Two first wet edges per RidgeMap.MaxPassages slot.
            #define RIDGE_WATER_CAPACITY 60
            float4 _RidgeWaterHits[RIDGE_WATER_CAPACITY];
            float _RidgeWaterCount, _RidgeWaterLifetime;
            CBUFFER_START(UnityPerMaterial)
                float _Still;
                float _RefractionLimit;
                float _Sheltered;
                float _TidalCuts;
                float4 _Estuary;
            CBUFFER_END

            struct Varying
            {
                float4 clip : SV_POSITION;
                float3 world : TEXCOORD0;
                float2 gradient : TEXCOORD1;
                float2 uv : TEXCOORD2;
                float depth : TEXCOORD3;
                float4 channel : TEXCOORD4;
            };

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

            Varying Vertex(float3 position : POSITION, float4 channel : TEXCOORD0)
            {
                Varying o;
                float3 world = TransformObjectToWorld(position);
                float2 p = world.xz;
                float2 uv = (p + float2(10,34)) * float2(.05,.0125);
                o.uv = uv;
                o.channel = channel;
                UNITY_BRANCH
                if (channel.w < 0)
                {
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
                [loop] for (int k = 0; k < min(RIDGE_WATER_CAPACITY,(int)_RidgeWaterCount); k++)
                {
                    float4 hit = _RidgeWaterHits[k];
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

            float3 Reflected(float3 world, float3 normal, float3 v, float foam, float footprint, float anchor, float2 leeSlope)
            {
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
                reflected *= 1 - _Sheltered * .43 * excess / (1.32 + excess);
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

            float3 Refracted(float2 uv, float3 world, float depth, float3 n, float3 v, float shadow, float daylight,
                             float light, float caustic, float sky, float3 sea, out float path, out float shorePath, out float shelfDepth, out float washPath, out float lee)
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
                float wallDrop = 0;
                float optical = 0;
                float2 bedPlane = 0;
                if (_Sheltered > .5)
                {
                    // Project the air-to-water ray to the first bed estimate.
                    // Bound excursions near disocclusions and the image edge.
                    float3 bent = refract(-v,n,AirToWater);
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
                    wallDrop = steep * weight * max(0,travel*inclination-drop);
                    // The straight eye ray can clear a submerged bar and
                    // hit the deep channel behind it. Bound both the bend
                    // and absorption by the local sea sounding in that case.
                    // Keep closer hulls, steep faces and river paths intact.
                    float bedDrop = lerp(drop,min(drop,sea.z),sea.x);
                    optical = (bedDrop+wallDrop)/inclination;
                    // On a grade the shorter vertical drop underestimates
                    // extinction. Reuse the ray/plane hit for the return leg
                    // only where the visible plane reaches the charted floor.
                    // Allow centimetres of heave, then lose confidence over a
                    // broken face, a hull or a neighbouring bed triangle.
                    float miss = abs(shorePath*abs(incoming) - sea.z*abs(face.y));
                    float bedFit = weight * (1-steep) * smoothstep(.06,.20,abs(incoming))
                                  * smoothstep(.5,1.1,min(drop,sea.z)) * (1-smoothstep(.06,.24,miss));
                    bedPlane = float2(min(travel,max(drop,sea.z)/inclination),bedFit);
                    float3 target = world + bent * min(6,optical);
                    float2 shift = ComputeNormalizedDeviceCoordinates(target, UNITY_MATRIX_VP) - uv;
                    float2 edge = min(uv,1-uv);
                    // Squeeze the offset, not the image. Letting the shift
                    // consume most of the edge margin drags the last few
                    // rows of the bed into long vertical streaks.
                    float limit = min(_RefractionLimit,.20*min(edge.x,edge.y));
                    query = uv + shift * (limit * rsqrt(dot(shift,shift)+limit*limit+1e-8));
                }
                else
                {
                    float2 shift = TransformWorldToViewDir(float3(n.x,0,n.z), false).xy;
                    query = saturate(uv + shift * float2(.67,1) * min(.079,thickness*.33/max(1,depth)));
                }
                float through = LinearEyeDepth(FrontDepth(query), _ZBufferParams);
                // Reject offsets that cross the silhouette of a foreground bank.
                // A shift sized for deep water can also land on a submerged
                // foreground ledge. That short optical path cannot support
                // the deep offset. Keep it from cloning the rim offshore.
                float front = _Sheltered > .5 ? max(.025, min(6.,thickness) * .40) : .025;
                float offsetWeight = 1;
                if (through <= depth + front) { query = uv; through = bottom; bedPlane.y = 0; }
                else if (_Sheltered > .5 && sea.x > 0 && through <= depth + 2*front)
                {
                    // Keep the foreground veto. Just inside its valid side,
                    // see whether the next opaque texel along the bend hits
                    // a nearer ledge. Never fetch colour from that next tap.
                    float2 travel = query-uv;
                    float2 steps = abs(travel * _CameraOpaqueTexture_TexelSize.zw);
                    float span = max(steps.x,steps.y);
                    UNITY_BRANCH
                    if (span > 1)
                    {
                        float nextDepth = LinearEyeDepth(FrontDepth(query + travel/span), _ZBufferParams);
                        if (nextDepth <= depth + front)
                        {
                            // Fraction of this texel still clear before the
                            // cutoff. Blend only the two valid endpoints so
                            // an intermediate sample cannot cross a pile.
                            float support = (through - (depth + front)) / (through - nextDepth);
                            offsetWeight = lerp(1,smoothstep(0,1,support),sea.x);
                            through = lerp(bottom,through,offsetWeight);
                        }
                    }
                }
                path = clamp(through-depth,0,12);
                if (_Sheltered > .5)
                {
                    float reach = max(0,through-depth)*rayScale;
                    // A bent ray can miss the keel and land on the seabed.
                    // Do not light that remote sample with the centimetres
                    // of water over the hull. Leave the actual contact and
                    // foreground rejection at their measured depths.
                    float behind = smoothstep(.12,.62,reach-shorePath);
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
                        // Keep the displaced receiver as an upper bound. A
                        // foreground fallback retains its original path.
                        float extra = max(0,min(12,min(bedPlane.x,(through-depth)*rayScale)) - path);
                        float returnPath = path + bedPlane.y*offsetWeight*extra;
                        float3 estuary = SeaBed(world.xz, bed, returnPath, inclination, min(sea.z,shelfDepth),
                                                sea.y, shadow, daylight, caustic, light, sky);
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
                float3 sea = float3(i.channel.w < 0 ? SeaMix(p) : 0,
                                    saturate(-1-i.channel.w),max(0,i.channel.x));
                float4 bank = Waterline(i.uv);
                // Blend the close bank scan into the mesh's shore distance,
                // two-component current and standing rock wake on the bends.
                float outside = _Sheltered * (1 - smoothstep(.035,.14,min(i.uv.y,1-i.uv.y))
                    * smoothstep(0,.07,min(i.uv.x,1-i.uv.x)));
                float metres = lerp(bank.g * 4, clamp(i.channel.x,.08,4),outside);
                float rapid = max(0,i.channel.w) * _Sheltered;
                float2 flow = lerp(bank.ba * 4 - 2, i.channel.yz, outside);
                float nearBank = 1-smoothstep(.04,1.37,metres);
                float shear = saturate(bank.r / .47) * smoothstep(.02,.17,metres) * _Sheltered * (1-outside);
                float4 wake = SAMPLE_TEXTURE2D_LOD(_ValleyWake,sampler_ValleyWake,i.uv,0) * _ValleyWakeOn;
                wake *= smoothstep(0,.04,min(i.uv.y,1-i.uv.y));
                float4 meander, fine, rafts, silk, swirl;
                float pixel = max(length(ddx(p)),length(ddy(p)));
                float2 slope = i.gradient + wake.gb;
                float2 facets = 0;
                float pressure = 0;
                UNITY_BRANCH
                if (_Sheltered > .5)
                {
                    // Move the common texture origin with the main current.
                    // Cross-fade just the local deviation from that velocity
                    // so coherent open water never rewinds on a phase reset.
                    float t = _ValleySeconds * (1-_Still);
                    float2 bulk = float2(0,-.98);
                    float2 q = p - bulk*t;
                    meander = SAMPLE_TEXTURE2D(_Detail,sampler_Detail,
                        float2(p.x*.055, p.y*.041+t*.014));
                    float2 curl = float2(meander.g-.5, .5-meander.r);
                    float2 twist = curl*(.19+.41*shear+.27*nearBank+.19*rapid);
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
                    // Let the wind spectrum take over from the river strands.
                    facets *= 1-.24*sea.x;
                    slope += facets;
                    // Blend sampled coverage so the outer edges do not
                    // sweep sideways as the two traces exchange weight.
                    float2 drift = q + .62*twist + .27*(silk.rg-.5);
                    rafts = lerp(SAMPLE_TEXTURE2D(_Detail,sampler_Detail,(drift-b)*float2(.147,.057)),
                                 SAMPLE_TEXTURE2D(_Detail,sampler_Detail,(drift-a)*float2(.147,.057)),weight);
                    // The coarse outer strips cannot displace short waves.
                    // Tilt their reflected facets with the broader advected
                    // gradient, strongest across the fast part of each bend.
                    slope += outside * transit * (float2(.062*(rafts.r-.5),0) - .095*flow*(rafts.g-.5));
                    swirl = SAMPLE_TEXTURE2D(_Detail,sampler_Detail,
                        (p + .51*(rafts.rg-.5) + float2(0,t*.13))*float2(.058,.035));
                    UNITY_BRANCH
                    if (i.channel.w < 0)
                    {
                        float2 chop = SeaChop(p,curl,swirl,sea.x,sea.y,sea.z,pixel);
                        slope += chop;
                        facets += chop;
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
                float shadow = lerp(sun.shadowAttenuation,1,GetMainLightShadowFade(i.world));
                float threads = saturate((silk.b-.43)*2.25 + (swirl.b-.44)*1.38 + .24*fine.w);
                float upstream = Waterline(i.uv + float2(0,.027)).g * 4;
                float eddy = (1-smoothstep(.02,2.45,upstream)) * saturate(metres - upstream) * (1-outside);
                float caustic = saturate((1-abs(silk.b+fine.z-.92)*5.1)*.47+fine.w*.32);
                float irradiance = saturate(.48+.85*(swirl.b-.5)+.54*(fine.z-.5)+.37*(silk.b-.5)
                                           + dot(n.xz,sun.direction.xz)*.89);
                float path, shorePath, shelfDepth, washPath, lee;
                float daylight = lerp(1, saturate(dot(sun.color,float3(.25,.50,.25))), _Sheltered);
                float3 water = Refracted(uv,i.world,i.depth,n,v,shadow*daylight,daylight,irradiance,caustic,
                                         DeckLight(i.world,n),sea,path,shorePath,shelfDepth,washPath,lee);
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
                    water *= lerp(float3(.83,.88,.93),float3(1.14,1.10,1.05),channel);
                    water += float3(.041,.067,.060) * (breaker + riffle) * (.14+.86*patches)
                           * (.47+.53*shadow*daylight) * (1-_Still);
                    UNITY_BRANCH
                    if (i.channel.w < 0)
                    {
                        SeaWash(sea.x,sea.y,sea.z,shelfDepth,washPath,patches,i.gradient,
                                swirl.b,float4(facets,fine.zw),shadow*daylight,water,foam);
                        // Let the advected cross-waves interrupt long rows
                        // of wind glints. The wet wall shelters the wind but
                        // only actual overhead cover shelters falling rain.
                        float2 ripple = (6.1*facets + 3.8*fine.xy) * (sea.x*(1-.8*lee)*(1-_Still));
                        ripple *= 1-smoothstep(.32,.8,footprint);
                        ripple *= rsqrt(1+10*dot(ripple,ripple));
                        // Wind steers the narrow solar return. Short rings
                        // turn the broad sky return and the anchored mirror
                        // without scattering the sun into subpixel sparks.
                        film = normalize(n - n.y*float3(ripple.x,0,ripple.y));
                        sunFacet = normalize(lerp(n,film,.235));
                        float3 tilt = n.y*float3(ring.x,0,ring.y);
                        // Resolve the low side of the same capillary field
                        // in the planar return. Its existing foot stays fixed.
                        mirror = normalize(n - n.y*float3(ripple.x,0,ripple.y)*.095 - .075*tilt);
                        film = normalize(n - n.y*float3(ripple.x,0,ripple.y) - tilt);
                        grazing = 1-saturate(dot(film,v));
                    }
                    // Dielectric water with an integrated sky return for
                    // unresolved facets. Keep the reflected light and bank
                    // silhouettes attached in the grazing waterfront view.
                    fresnel = .0204 + .9796*pow(grazing,5);
                    fresnel += (1-fresnel)*(.044+.19*grazing+.067*grazing*grazing);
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
                float3 reflection = Reflected(i.world,mirror,v,max(wake.a,foam*_Sheltered),WaveFootprint(mirror),anchor,facets*(.5*lee));
                float3 light = sun.color * shadow;
                float3 h = SafeNormalize(sun.direction+v);
                float spread = 1 + _Sheltered*footprint*footprint*4;
                // Project the pixel box variance (1/12 per axis) onto
                // the two slopes. Broaden and dilute the same sun lobe.
                const float sharpness = 740;
                float3 sx = ddx(sunFacet), sy = ddy(sunFacet);
                spread += sea.x * (sharpness/24) * (dot(sx,sx)+dot(sy,sy));
                float glint = pow(saturate(dot(h,sunFacet)),sharpness/spread) * (4.36/spread);
                glint += pow(saturate(dot(h,film)),48) * .14;
                float3 spray = float3(.58,.71,.72)*(.35+shadow*.65+fine.w*.19+.17*irradiance);
                spray *= daylight;
                float3 color = lerp(water,reflection,fresnel);
                // A rough patch of microfacets on the impact crest
                // redistributes sky light around the reflection. Use
                // the same broad cloud bearing as the wet atmosphere.
                UNITY_BRANCH if (ring.z > 0)
                {
                    // The canopy of fine wavelets reflects a larger patch
                    // of the same sky where a resolved crest faces the eye.
                    // Only the leaning face of the expanding wave can
                    // catch the bright sky. Crossing crests interrupt the
                    // arc without moving the impact or resetting its age.
                    float facing = dot(v.xz,ring.xy)*rsqrt(.014+dot(ring.xy,ring.xy));
                    float arc = smoothstep(-.18,.74,facing+2*dot(n.xz,v.xz));
                    float spreadSky = ring.z * (.12+.85*arc);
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
                return half4(AerialPerspective(color,i.world,v,_Sheltered),1);
            }
            ENDHLSL
        }
    }
}
