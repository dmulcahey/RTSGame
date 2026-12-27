Shader "Crossing/RidgeShroud"
{
    Properties
    {
        _Sight("Current and unknown coverage", 2D) = "black" {}
        [HideInInspector] _OpaqueCoverage("Full coverage threshold", Float) = .23
        _Ground("Elevation", 2D) = "black" {}
        _BankHeight("Bank elevations", 2D) = "black" {}
        _BankBounds("Bank radius, south and extents", Vector) = (0,0,0,0)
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
            #include "Atmosphere.hlsl"

            TEXTURE2D(_Sight); SAMPLER(sampler_Sight);
            TEXTURE2D(_Ground); SAMPLER(sampler_Ground);
            TEXTURE2D(_BankHeight);
            TEXTURE2D(_Eddies); SAMPLER(sampler_Eddies);
            CBUFFER_START(UnityPerMaterial)
                float4 _Survey;
                float4 _BankBounds;
                float4 _SightGrid; // active UV extent, unpadded dimensions
                float _WaterLevel;
                float _MistDetail;
                float _MistSeconds;
                float _Top;
                float _OpaqueCoverage;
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
            // A short taper approaches the solid bank on bare land.
            static const float ShoulderLimit = .78;
            static const float SurveyRadius = .88;

            // Minimum current and maximum unknown across the four adjacent
            // cells. Use the same level-zero footprint at every distance.
            float2 SightAxes(float2 tile, float2 r, inout float tapTotal)
            {
                float2 east = SAMPLE_TEXTURE2D_LOD(_Sight,sampler_Sight,tile+float2(r.x,0.),0).rg;
                float2 west = SAMPLE_TEXTURE2D_LOD(_Sight,sampler_Sight,tile-float2(r.x,0.),0).rg;
                float2 north = SAMPLE_TEXTURE2D_LOD(_Sight,sampler_Sight,tile+float2(0.,r.y),0).rg;
                float2 south = SAMPLE_TEXTURE2D_LOD(_Sight,sampler_Sight,tile-float2(0.,r.y),0).rg;
                tapTotal = tapTotal+east.r+west.r+north.r+south.r;
                return float2(min(min(east.r,west.r),min(north.r,south.r)),
                              max(max(east.g,west.g),max(north.g,south.g)));
            }

            // The optional feather must follow ground even when a fold
            // rises faster than the exploration lattice can represent.
            // Sample from knot centre to knot centre within one bank.
            float SilhouetteGrade(float2 uv, float2 xz)
            {
                float grade = SAMPLE_TEXTURE2D_LOD(_Ground,sampler_Ground,uv,0).r;
                float2 p = float2(abs(xz.x),xz.y)-_BankBounds.xy;
                float2 edge = min(p,_BankBounds.zw-p);
                UNITY_BRANCH if(all(edge>0.))
                {
                    uint w,h;
                    _BankHeight.GetDimensions(w,h);
                    float2 n = float2(w/2,h);
                    float2 sampleUV = (.5+(p/_BankBounds.zw)*(n-1.))/float2(w,h);
                    sampleUV.x += xz.x>=0. ? .5 : 0.;
                    float preciseGrade = SAMPLE_TEXTURE2D_LOD(_BankHeight,sampler_Ground,sampleUV,0).r;
                    float2 inset = edge*_SightGrid.zw/_Survey.zw;
                    grade = lerp(grade,preciseGrade,smoothstep(0.,1.,min(inset.x,inset.y)));
                }
                return grade;
            }

            half2 Coverage(float2 uv, float surfaceY, float localView, float farView,
                           float surveyInset, float commandView, bool surveyWater)
            {
                float2 tile = uv*_SightGrid.xy;
                float2 cell = SAMPLE_TEXTURE2D_LOD(_Sight,sampler_Sight,tile,0).rg;
                float2 wide = SAMPLE_TEXTURE2D_LOD(_Sight,sampler_Sight,tile,2.18).rg;
                cell.x = 1.-cell.x;
                wide.x = 1.-wide.x;
                // Vary only the shoulder, not the sample coordinates. The
                // broad falloff stays fixed to the ground during a camera
                // move and the drifting plume cannot open a hole in a bank.
                float2 xz = uv*_Survey.zw+_Survey.xy;
                float tide = SAMPLE_TEXTURE2D_LOD(_Eddies,sampler_Eddies,xz/55.,2.).b;
                float strength = clamp(1.+1.55*(tide-.5),.83,1.20);
                const float fullShoulder = .34;
                float2 shoulder = ShoulderLimit*smoothstep(.015,fullShoulder,wide*strength);
                float2 required = smoothstep(0.,_OpaqueCoverage,cell);
                float fringe = 0.;
                // Resolve nearby opaque silhouettes above the public grade.
                // A road marking stays in the bank. Only the extra feather
                // inside a currently visible cell can yield to a raised part.
                // Memory and unknown cells have required.x == 1. This
                // adjustment cannot change either of those states.
                bool closeBank = localView>0. && required.x<1. && shoulder.x>0.;
                bool farBank = farView>0. && !surveyWater && required.y<1. && wide.x>.5*fullShoulder;
                float grade = 0.;
                UNITY_BRANCH if(closeBank || farBank)
                    grade = SilhouetteGrade(uv,xz);
                float2 axes = -1.;
                UNITY_BRANCH if(closeBank)
                {
                    float raised = smoothstep(.04,.18,surfaceY-max(grade,_WaterLevel));
                    // A thin blind row can all but disappear in the wide mip,
                    // leaving just the abrupt mandatory edge. On visible land
                    // feather toward it from the four nearest diagonal taps.
                    // Add equally to both channels so memory stays separate.
                    float land = commandView*localView*(1.-raised)*smoothstep(0.,.18,grade-_WaterLevel);
                    UNITY_BRANCH if(land>0. && shoulder.y>0.)
                    {
                        uint width, height;
                        _Sight.GetDimensions(width,height);
                        float2 r = SurveyRadius/float2(width,height);
                        float2 s = float2(r.x,-r.y);
                        float2 a = SAMPLE_TEXTURE2D_LOD(_Sight,sampler_Sight,tile+r,0).rg;
                        float2 b = SAMPLE_TEXTURE2D_LOD(_Sight,sampler_Sight,tile-r,0).rg;
                        float2 c = SAMPLE_TEXTURE2D_LOD(_Sight,sampler_Sight,tile+s,0).rg;
                        float2 d = SAMPLE_TEXTURE2D_LOD(_Sight,sampler_Sight,tile-s,0).rg;
                        float bank = a.g+b.g+c.g+d.g;
                        float diagonal = max(max(a.g,b.g),max(c.g,d.g));
                        float current = min(min(a.r,b.r),min(c.r,d.r));
                        float contact = 0.;
                        float roll = max(shoulder.y/ShoulderLimit,smoothstep(.01,.40,.25*bank*strength));
                        float lift = min(.25*ShoulderLimit,(ShoulderLimit-shoulder.x)*roll);
                        // A corner contributes just one diagonal instead of
                        // two. Follow the strongest nearby unknown sample
                        // around the turn. Include the axes for narrow spurs.
                        // Vary the reach with the fixed ground eddies, never
                        // the mandatory mask. Stop before the raised guard.
                        // Bilinear survey heights cut across a convex break
                        // in the terrain. Estimate that shortfall from the
                        // public grade on either side, only in the uncertain
                        // band below the raised guard. Keep at least one
                        // survey millimetre for the transition at its top.
                        float rise = surfaceY-grade;
                        float allowance = .015;
                        // A planar feather also wraps over steep, exposed
                        // banks and buries the feet of clear silhouettes.
                        // Estimate their downhill tilt over one survey cell.
                        // Reuse the public samples for both corrections.
                        float dry = smoothstep(.18,.36,min(grade,surfaceY)-_WaterLevel);
                        float bankWeight = smoothstep(.5*fullShoulder,fullShoulder,wide.y);
                        float face = 0.;
                        UNITY_BRANCH if((rise>allowance && rise<.04) || dry*bankWeight>0.)
                        {
                            float2 dx = float2(1./_SightGrid.z,0.);
                            float2 dz = float2(0.,1./_SightGrid.w);
                            float east = SAMPLE_TEXTURE2D_LOD(_Ground,sampler_Ground,uv+dx,0).r;
                            float west = SAMPLE_TEXTURE2D_LOD(_Ground,sampler_Ground,uv-dx,0).r;
                            float north = SAMPLE_TEXTURE2D_LOD(_Ground,sampler_Ground,uv+dz,0).r;
                            float south = SAMPLE_TEXTURE2D_LOD(_Ground,sampler_Ground,uv-dz,0).r;
                            allowance = clamp(grade-.5*min(east+west,north+south),allowance,.04-.001);
                            float2 fall = grade-float2(min(east,west),min(north,south));
                            float2 gradient = fall*_SightGrid.zw/_Survey.zw;
                            float slope = saturate(max(gradient.x,gradient.y));
                            // Squared horizontal fraction of the face normal.
                            // Ease out on gentle ground without outlining it.
                            float tilt = slope*slope;
                            face = bankWeight*tilt/(1.+tilt);
                        }
                        float bare = (1.-smoothstep(allowance,.04,rise))
                                   * smoothstep(0.,.18,surfaceY-_WaterLevel);
                        UNITY_BRANCH if(bare>0. || face>0.)
                        {
                            float tapTotal = a.r+b.r+c.r+d.r;
                            axes = SightAxes(tile,r,tapTotal);
                            float axis = axes.y;
                            float rim = max(axis,diagonal);
                            current = min(current,axes.x);
                            // Diagonals reach sqrt(2) times farther. Weight
                            // only their excess by inverse distance. Restore
                            // support as the centre enters the same cell.
                            rim = min(rim,lerp(axis,rim,rsqrt(2.))+2.*cell.y);
                            // The centre takes over as the taps pass a lone
                            // cell. Leave some transmission until the floor.
                            float bend = smoothstep(.32,.60,tide);
                            float taper = smoothstep(.06-.045*bend,.88-.20*bend,rim+3.*cell.y);
                            lift = lerp(lift,1.-shoulder.x,.84*bare*taper);

                            // A coarse bank can cover the foot of a visible tree.
                            // Require a fully current centre. All eight nearest
                            // cells must also be current (each weighs at least
                            // .25). Fade across the remaining subcell margin.
                            float interior = all(cell==0.) ? smoothstep(SurveyRadius,1.,current) : 0.;
                            float overlap = 2.*(1.-wide.x)*min(wide.x,wide.y);

                            // In a narrow opening the broad mips can bury the
                            // ground while leaving raised foliage clear. Reuse
                            // the same eight taps. Trust their local average
                            // only when it gains over two current samples and
                            // the broad bank approaches half coverage.
                            float nearby = .125*tapTotal;
                            float excess = nearby - (1.-wide.x);
                            float opening = smoothstep(.5*ShoulderLimit,.5,wide.x)
                                          * smoothstep(.25,fullShoulder,excess);
                            // Ease the optional shoulder only where the
                            // local footprint is clearer than the wide mip.
                            // Reach full slope response at the same two-tap
                            // gain that admits the narrow-opening correction.
                            // Keep it continuous up to the raised silhouette.
                            float relief = max(interior*overlap,opening);
                            float exposed = face*smoothstep(0.,.25,excess);
                            contact = land*dry*max(bare*relief,exposed)*min(shoulder.x,shoulder.y);
                        }
                        // Restore only surplus shoulder, equally on both
                        // channels. The mandatory floor stays in place even
                        // in partially covered current cells.
                        fringe = (1.-required.x)*(land*smoothstep(0.,.01,shoulder.y)*lift-contact);
                    }
                    // The public water plane has no raised silhouette. Share
                    // the remaining transmission with the outer mist as the
                    // broad footprint approaches a half-unknown shoreline.
                    // Add equally to both channels to preserve memory.
                    if (surveyWater)
                    {
                        float seaBank = smoothstep(0.,.5,wide.y*strength);
                        float seaLift = localView*(1.-required.x)*(1.-shoulder.x)*shoulder.y*seaBank;
                        fringe = max(fringe,seaLift);
                    }
                    shoulder *= 1.-localView*raised*(1.-required.x);
                }
                else if (!surveyWater && cell.x>.75 && required.y<1.)
                {
                    // Remembered land also meets the mandatory bank. A
                    // currently visible centre contributes at least a quarter
                    // to the bilinear sample, so it cannot enter this taper.
                    // Keep the unknown floor opaque and leave a fraction of
                    // memory visible even at the crest of the broad shoulder.
                    float memory = smoothstep(.75,1.,cell.x);
                    float bank = smoothstep(.5*ShoulderLimit,ShoulderLimit,shoulder.y);
                    // At a shallow pitch the strategic edge fades out. Let
                    // the remembered bank carry the remaining weight there
                    // instead of exposing the last straight row of cells.
                    float memoryView = surveyInset-farView;
                    shoulder.y += (1.-shoulder.y)*ShoulderLimit*memory*bank*memoryView;
                }
                float2 cover = lerp(shoulder,1.,required)+fringe;
                // At strategic scale a broad shoulder alone leaves a bright
                // rectangular rim on bare ground. Finish the transition only
                // where an adjacent cell confirms the same edge. Keep a
                // fraction of the ground visible, protect raised contacts and
                // never replace the mandatory surface or memory mask.
                UNITY_BRANCH if(farBank && surfaceY-grade<.04)
                {
                    float bare = (1.-smoothstep(.015,.04,surfaceY-grade))
                               * smoothstep(.18,.36,min(grade,surfaceY)-_WaterLevel);
                    UNITY_BRANCH if(axes.x<0.)
                    {
                        float tapTotal = 0.;
                        axes = SightAxes(tile,SurveyRadius*_SightGrid.xy/_SightGrid.zw,tapTotal);
                    }
                    float2 edge = smoothstep(0.,.5,float2(1.-axes.x,axes.y));
                    float2 bank = smoothstep(.5*fullShoulder,.5*ShoulderLimit,wide);
                    cover += (1.-cover)*edge*bank*(ShoulderLimit*farView*bare);
                }
                return cover;
            }

            // A bank seen almost edge-on scatters the same sky as the valley.
            // Keep it conspicuous from above. Neither the horizon nor the
            // low-detail fallback uses the silhouette depth.
            half3 MistColour(half4 volume, half3 shade, half3 air, half level)
            {
                half3 cloud=lerp(shade,volume.rgb/max(volume.a,.001h),saturate(volume.a*4));
                return lerp(cloud,air,level*(.91h-.32h*volume.a));
            }

            // CurrentDetail RG encode the positive density gradient.
            // A face falling away toward the sun receives more light.
            // Pass the bearing in the same axes as the sampled curl.
            half RollLight(half3 curl, half2 bearing)
            {
                return 1.35h*(curl.b-.475h)-.35h*dot(curl.rg-.5h,bearing);
            }

            // The mandatory bank is opaque even if the entire air column
            // in front is clear. Close its remaining transmission on a lit
            // layer at the public survey floor, never on the scene depth.
            // Two heights give the low rolls parallax against the broad sheet.
            half3 ClosedBank(half4 column, float3 origin, float3 ray, float reach, float room,
                             half rolls, float2 wind, half3 shade, half3 crown, half3 air, half level)
            {
                // A hard march limit stretches the floor into a wall at
                // grazing angles. Extend only its texture coordinates, with
                // unit slope at the limit. The extension stays below one reach.
                // Only transmitted light sees the terminal roll. Anchor
                // both layers to the public path. Moving their coordinates
                // with local opacity folded the texture at the sight edge.
                float tail = reach*(max(0.,room-reach)/max(1.,room));
                float2 foot = origin.xz + ray.xz*(reach+tail);
                half3 sheet = SAMPLE_TEXTURE2D_LOD(_Eddies,sampler_Eddies,
                    (foot+wind)/73.,1.5).rgb;
                float2 front = origin.xz+ray.xz*(.75*(reach+tail))+1.45*wind;
                float2 roll = float2(.8*front.x+.6*front.y,.8*front.y-.6*front.x);
                half3 curl = SAMPLE_TEXTURE2D_LOD(_Eddies,sampler_Eddies,roll/24.,1.).rgb;
                half2 bearing = half2(.8*_ValleySun.x+.6*_ValleySun.z,.8*_ValleySun.z-.6*_ValleySun.x);
                rolls += (1.-column.a)*RollLight(curl,bearing);
                half light = saturate(.46h+2.20h*(sheet.b-.475h)+rolls);
                half3 radiance = column.rgb*(.74h+.55h*light)
                               +(1.-column.a)*lerp(.62h*shade,crown,light);
                // Rain scatters the broad sky, softening the valley's blue
                // cast. Keep an overhead survey dark. Low rays gain depth
                // through the public path, even at the edge of a clear cell.
                half grey = dot(radiance,half3(.2126h,.7152h,.0722h));
                half scatter = .19h+.29h*_RidgeClimate.x;
                radiance = lerp(radiance,grey.xxx,scatter);
                half low = 1.-smoothstep(.32,.80,-ray.y);
                half path = low*smoothstep(8.,56.,reach);
                // At canopy height a uniform sky return washes the lee side
                // into a flat wall. Use the public density gradient to shade
                // the broad fold, then the integrated rolls for its lit rim.
                // Both are anchored to the full ray, including on a seat cut.
                half facing = dot(sheet.rg-.5h,_ValleySun.xz);
                half exposure = smoothstep(.10h,.90h,light+.72h*rolls-.55h*facing);
                half shelter = low*(1.-exposure);
                radiance *= 1.-.48h*shelter;
                radiance = lerp(radiance,crown,.34h*path*lerp(.28h,1.15h,exposure));
                return lerp(radiance,air,level*(.91h-.32h*column.a));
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
                bool surveyWater = false;
                if (eye.y > _WaterLevel && world.y < _WaterLevel)
                {
                    float along = (eye.y - _WaterLevel) / (eye.y - world.y);
                    float3 onWater = lerp(eye,world,along);
                    if (all(onWater.xz >= _Survey.xy) && all(onWater.xz <= _Survey.xy+_Survey.zw))
                    {
                        world = onWater;
                        surveyWater = true;
                        farPlane = false;
                    }
                }
                float2 p = world.xz - _Survey.xy;
                float2 outside = max(-p,p-_Survey.zw);
                float edge = max(outside.x,outside.y);
                // Derive direction from a fixed clip depth. Even rounding
                // on the eye ray must not depend on an obscured silhouette.
                float3 ray = normalize(ComputeWorldSpacePosition(uv,.5,UNITY_MATRIX_I_VP)-eye);
                // At command tilt finish the entire bank over the home
                // ward before fading to the distant hills. A partly faded
                // column can trace the paving through an otherwise solid bank.
                float commandView = smoothstep(.17,.36,-ray.y);
                float inland = 22.*commandView;
                float fade=farPlane ? 1. : smoothstep(inland,70.,edge);
                bool backdrop=fade>=1.;
                if(backdrop && (_MistDetail<.5 || min(eye.y,world.y)>=_Top)) return 0;
                float depth = dot(world-eye,ray);
                float surveyInset=smoothstep(0.,2.,-edge);
                float farWeight=smoothstep(68.,108.,depth);
                float localView=surveyInset*(1.-farWeight);
                float farView=surveyInset*farWeight*commandView;
                half2 cover=backdrop ? half2(0,0) :
                    max(Coverage(p/_Survey.zw,world.y,localView,farView,surveyInset,commandView,surveyWater),
                        smoothstep(0.,12.,edge));
                half level=1.-smoothstep(.015,.365,abs(ray.y));
                // An observed distant roof still has air between it and the
                // eye. Keep the near field and steep command rays clear.
                half distant=level*smoothstep(48.,142.,depth);
                if(!backdrop && cover.x<.001h && distant<.001h) return 0;
                float down = max(-ray.y,.0001);
                float start = max(0.,eye.y-_Top)/down;
                float room = ray.y > 0 ? (_Top-eye.y)/max(ray.y,.0001) :
                    (min(eye.y,_Top)-_WaterLevel)/down;
                float reach = clamp(room,0.,74.+38.*level);
                float surface = clamp(depth-start,0.,reach);
                // The unknown fraction always receives the full public
                // cloud colour. Shortening the ray as opacity falls drew a
                // bright line along the shoulder of the dark bank. Stop
                // the remembered fraction separately at the real surface.
                half unknown=min(cover.x,cover.y);
                float span=unknown>0 && fade<1. ? reach : surface;
                float3 origin = eye + ray*start;
                // Anchor the intervals to the eye and ceiling, independent of
                // the opaque endpoint. Fixed half intervals remove the
                // visible screen-door jitter on slow camera moves. No
                // temporal history survives a seat cut.
                int steps = _MistDetail>1.5 ? 10 : _MistDetail>.5 ? 6 : 0;
                float stepLen = reach/max(1.,steps-.5);
                float sightLod = 1.+level;
                float2 wind=float2(-.26,.115)*_MistSeconds;
                half3 daylight=lerp(half3(1,1,1),half3(.26,.36,.52),_RidgeClimate.z);
                // Open sky lights broad folds, especially along the sunward
                // face. Use only the public wind, weather and eye direction.
                half clearAir=RidgeClearAir();
                half grazing=saturate(dot(ray.xz,_ValleySun.xz));
                half forward=grazing*grazing;
                half3 crown=lerp(half3(.166,.211,.252),half3(.235,.224,.196),
                                 clearAir*(.36h+.64h*forward));
                half3 shade=half3(.066,.092,.121)*daylight;
                // Encounter the same sky as the valley through a wet bank.
                // Use only the public ray and climate, never the hidden
                // endpoint, shadow map, reflections or event lighting.
                half rain = steps>0 && _ValleySun.w>.5 ? _RidgeClimate.x : 0.;
                half3 returnLight = 0;
                UNITY_BRANCH if (rain>0.)
                    returnLight = (RidgeRainLight(ray)-crown*daylight)*RidgeLowAir(-ray.y);
                half diffuseRain = RidgeCloudReturn();
                half3 air=shade;
                UNITY_BRANCH if(level>0)
                {
                    half3 horizon=min(ValleySky(ray),1.);
                    air=lerp(horizon,horizon.ggg,.22h);
                }
                half4 column=0;
                half4 clipped=0;
                float travel=0;
                half rolls=0;
                [loop] for(int i=0;i<steps;++i)
                {
                    float segment = min(i==0 ? .5*stepLen : stepLen,span-travel);
                    if(segment<=0. || column.a>=.998h) break;
                    float3 at = origin+ray*travel;
                    float toSurface=surface-travel;
                    travel+=segment;
                    float2 local=at.xz-_Survey.xy;
                    float2 tc=local/_Survey.zw;
                    float h=at.y-SAMPLE_TEXTURE2D_LOD(_Ground,sampler_Ground,tc,0).r;
                    float2 boundary=max(-local,local-_Survey.zw);
                    half known=SAMPLE_TEXTURE2D_LOD(_Sight,sampler_Sight,tc*_SightGrid.xy,sightLod).r;
                    float2 drift=at.xz+wind;
                    half3 sky=SAMPLE_TEXTURE2D_LOD(_Eddies,sampler_Eddies,drift/239.,1.7).rgb;
                    float2 crosswind=float2(.8*drift.x+.6*drift.y,.8*drift.y-.6*drift.x);
                    half3 bank=SAMPLE_TEXTURE2D_LOD(_Eddies,sampler_Eddies,(crosswind+.45*wind+float2(.51,-.32)*h)/89.+.049*(sky.gr-.5),1.25).rgb;
                    half3 curl=SAMPLE_TEXTURE2D_LOD(_Eddies,sampler_Eddies,(at.zx+wind.yx*2.+float2(-.51,.26)*h)/37.+.036*(bank.rg-.5),1.).rgb;
                    half plume=saturate(.5+1.86*(sky.b-.475)+1.38*(bank.b-.475)+.72*(curl.b-.475));
                    float roof=7.+11*plume;
                    half cap=smoothstep(roof-7.,roof+3.,h);
                    half skirt=1-smoothstep(0.,27.+40.*sky.b+14.*plume,max(boundary.x,boundary.y));
                    half thickness=(1-cap)*(1-known)*skirt;
                    float density=.185+.067*plume;
                    float extinction=thickness*density;
                    half alpha=1.-exp2(-segment*extinction);
                    // Light the long rolls first. Keep the finer eddies in
                    // the density, leaving the visibility mask out of the light.
                    half swell=saturate(.5h+1.95h*(sky.b-.475h)+.75h*(bank.b-.475h));
                    half slope=dot(.75h*sky.rg+.25h*bank.rg-.5h,_ValleySun.xz);
                    half light=saturate(.08h+.48h*swell+.10h*plume+.27h*cap+.20h*slope);
                    half3 tone=lerp(half3(.025,.047,.072),crown,light);
                    half rim=4*cap*(1-cap);
                    tone+=half3(.044,.046,.048)*rim*(.62h+.38h*forward);
                    tone*=daylight;
                    UNITY_BRANCH if (rain>0.)
                    {
                        // The broad, diffuse component reaches the lower
                        // folds. Attenuate the directional share through
                        // the local column to the public cloud top.
                        float up = max(0.,roof-h)/max(_ValleySun.y,.001);
                        half beam = exp2(-density*up);
                        tone+=light*returnLight*lerp(diffuseRain,rain,beam);
                    }
                    // The two integrals share every sample. Only the one
                    // segment containing the surface can split in two.
                    half4 lightStep=half4(tone,1)*(1.-column.a);
                    if(toSurface>0. && toSurface<segment)
                        clipped=column+lightStep*(1.-exp2(-toSurface*extinction));
                    // Average each roll at its own scattering site. These
                    // weights and the terminal transmission sum to one.
                    // The curl lookup above is in world Z,X order.
                    rolls+=lightStep.a*alpha*RollLight(curl,_ValleySun.zx);
                    column+=lightStep*alpha;
                    if(toSurface>=segment) clipped=column;
                }
                half3 cloud=MistColour(column,shade,air,level);
                UNITY_BRANCH if (unknown>0. && fade<1. && steps>0)
                    cloud=ClosedBank(column,origin,ray,reach,room,rolls,wind,shade,
                                     crown*daylight+returnLight*diffuseRain,air,level);
                if(unknown>=1.0h && fade==0.) return half4(cloud,1);
                half3 physical=MistColour(clipped,shade,air,level);
                if(backdrop) return half4(physical,clipped.a);

                // Keep unknown, memory and the visible fraction separate.
                // Only the latter two may be influenced by the surface.
                half3 memory=half3(.022,.054,.089)+physical*.24h;
                half recalled=(cover.x-unknown)*(.43h+.16h*clipped.a);
                // Never let the aerial veil exceed the existing shoulder
                // cap or dim a clear opening as much as remembered ground.
                half veil=max(0.0h,ShoulderLimit-cover.x)*distant*(.26h+.31h*clipped.a);
                half weight=unknown+recalled+veil;
                half3 colour=cloud*unknown+memory*recalled+physical*veil;
                colour=lerp(colour,physical*clipped.a,fade);
                weight=lerp(weight,clipped.a,fade);
                // The surface rule describes the ground at the end of
                // the ray. A distant clear roof can still sit behind a
                // solid bank. Use only the column in front of the roof,
                // fading back to surface coverage at command angles.
                half screen = smoothstep(.58h,.997h,clipped.a)
                    * smoothstep(42.,98.,depth) * (1.-smoothstep(.13,.36,abs(ray.y)));
                colour=lerp(colour,physical,screen);
                weight=lerp(weight,1.,screen);
                return half4(colour/max(weight,.001h),weight);
            }
            ENDHLSL
        }
    }
}
