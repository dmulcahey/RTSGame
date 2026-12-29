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

            // A rolling shoulder on the visible side of the bank. Opposing
            // samples cancel across a narrow lane. A corner instead has two
            // components and rounds into the clearing. Each pair spans seven
            // metres at the current survey scale. Keep every sight tap fixed.
            float GroundMist(float2 tile, float2 xz, float tide, float rise, float broad, float lip)
            {
                float2 r = 1.75*_SightGrid.xy/_SightGrid.zw;
                float east = SAMPLE_TEXTURE2D_LOD(_Sight,sampler_Sight,tile+float2(r.x,0.),1).g;
                float west = SAMPLE_TEXTURE2D_LOD(_Sight,sampler_Sight,tile-float2(r.x,0.),1).g;
                float north = SAMPLE_TEXTURE2D_LOD(_Sight,sampler_Sight,tile+float2(0.,r.y),1).g;
                float south = SAMPLE_TEXTURE2D_LOD(_Sight,sampler_Sight,tile-float2(0.,r.y),1).g;
                float reach = length(float2(east-west,north-south));
                // Only the vapour's depth varies. Ground the lobes in two
                // independent bands of the existing spray texture. Motion
                // belongs to the light above, never to the visibility edge.
                float2 along = float2(.6*xz.x-.8*xz.y,.8*xz.x+.6*xz.y);
                float pool = SAMPLE_TEXTURE2D_LOD(_Eddies,sampler_Eddies,along/float2(136.,93.),2.).b;
                float fold = smoothstep(-.105,.105,(pool-.47)+.62*(tide-.47));
                float plume = smoothstep(.04,lerp(1.05,.55,fold),reach)*smoothstep(.03,.09,broad);
                float skirt = 1.-.84*smoothstep(.055,.38,rise);
                return skirt*max(plume*lerp(.40,.83,fold),lip*lerp(.66,.86,fold));
            }

            half2 FeatheredCoverage(float2 uv, float2 tile, float2 cell, float surfaceY,
                                    float localView, float farView, float surveyInset,
                                    float commandView, bool surveyWater, float depth)
            {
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
                float fringe = 0., lip = 0.;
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
                    float above = surfaceY-max(grade,_WaterLevel);
                    float raised = smoothstep(.04,.18,above);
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
                        UNITY_BRANCH if(bare>0. || dry>0.)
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
                            // A blind pocket behind an ore bed can fit inside
                            // the wide taps. Feather the existing bank out
                            // from that lip without exposing its centre.
                            lip = smoothstep(0.,.003,shoulder.y)*smoothstep(.03,.99,rim+2.*cell.y);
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
                            // A partly open stand often has five or six clear
                            // neighbours but sits inside an opaque broad mip.
                            // Give roots and the low plants beneath them the
                            // same support as their ground. Restore only the
                            // surplus over the near footprint. The mandatory
                            // cell and all remembered ground remain intact.
                            float roots = smoothstep(.5,.94,nearby)*smoothstep(.04,.30,excess);
                            float relief = max(interior*overlap,opening);
                            float exposed = face*smoothstep(0.,.25,excess);
                            float support = max(max(bare*relief,exposed),.82*roots);
                            contact = land*dry*support*min(shoulder.x,shoulder.y);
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
                    // Carry low vapour up the foot of a trunk, then release
                    // the crown. At the very lip, follow the local unknown
                    // footprint even if the broad mip missed a thin bank.
                    // Keep the complete silhouette at inspection distance.
                    float bankEdge = max(smoothstep(.14,.44,wide.y),smoothstep(.0,.115,cell.y));
                    float suspended = commandView*smoothstep(18.,36.,depth)*bankEdge;
                    float veil = lerp(.96,.72,smoothstep(.12,1.65,above))*suspended;
                    shoulder *= 1.-localView*raised*(1.-required.x)*(1.-veil);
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
                // Spend only remaining clear transmission. Equal additions
                // preserve remembered contrast and can never open a cell.
                // Leave inspection, water, the clear interior and the distant
                // survey alone. Never consult scene colour or a second depth.
                UNITY_BRANCH if(closeBank && !surveyWater && commandView>0. && depth>26. && wide.y>0.)
                {
                    float land = smoothstep(0.,.18,grade-_WaterLevel);
                    float edge = smoothstep(26.,47.,depth);
                    // Keep both flanks of a narrow route. Opposite banks can
                    // sit beyond the near stencil when the route is off axis.
                    // Admit a skirt only in a predominantly current district.
                    float room = SAMPLE_TEXTURE2D_LOD(_Sight,sampler_Sight,tile,3).r;
                    float extra = saturate(1.-cover.x)*commandView*localView*land*edge*smoothstep(.5,.65,room);
                    cover += extra*GroundMist(tile,xz,tide,surfaceY-grade,wide.y,lip);
                }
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

            half2 Coverage(float2 uv, float surfaceY, float localView, float farView,
                           float surveyInset, float commandView, bool surveyWater, float depth)
            {
                float2 tile = uv*_SightGrid.xy;
                float2 cell = SAMPLE_TEXTURE2D_LOD(_Sight,sampler_Sight,tile,0).rg;
                // Resolve the opaque floor before looking at relief or
                // feathering. A hidden cell has at least .25 of this tap,
                // including at a corner. Detail never changes this test.
                half2 result = half2(1,1);
                UNITY_BRANCH if (cell.y < _OpaqueCoverage)
                    result = FeatheredCoverage(uv,tile,cell,surfaceY,localView,farView,
                                               surveyInset,commandView,surveyWater,depth);
                return result;
            }

            // A still lower basin of mist and two wind-sheared strata. Use
            // only the public datum and a fixed-depth eye ray even inside a
            // thin opening. A change to an unseen slope, roof or caster must
            // never print that silhouette in the bank. Return light and the
            // position of the leading wisp, never visibility.
            half4 ClosedBank(float3 eye, float3 ray, float2 wind, half3 shade,
                             half3 light, half forward)
            {
                float altitude = max(0.,eye.y-_WaterLevel);
                float down = max(.12,-ray.y);
                // Above each layer its projection stays fixed when zooming.
                // Inside it, join to the eye with continuous depth and slope.
                float3 height = float3(5.,11.,18.);
                float3 entry = saturate(altitude/(2.*height));
                float3 path = (altitude-height*entry*(2.-entry))/down;
                float2 basin = eye.xz+path.x*ray.xz;
                float2 middle = eye.xz+path.y*ray.xz+.68*wind;
                float2 front = eye.xz+path.z*ray.xz+1.23*wind;
                // CurrentDetail has eight broad folds. Keep the large cold
                // pools anchored while the long crosswind banks roll over
                // them. Turn and shear the two scales independently so the
                // repeated fine field never sets the overall silhouette.
                float footprint = path.x / (_ScaledScreenParams.y*down);
                float lod = log2(max(1.,footprint*18.));
                float2 land = float2(.8*basin.x+.6*basin.y,.8*basin.y-.6*basin.x);
                half3 swell = SAMPLE_TEXTURE2D_LOD(_Eddies,sampler_Eddies,
                    land/float2(472.,296.),max(2.,lod-3.5)).rgb;
                // Turn the rolling middle layer across the basin. The high
                // curls ride a different wind line so their light breaks up
                // long, parallel streaks during a command-height orbit.
                float2 along = float2(.6*middle.x-.8*middle.y,.8*middle.x+.6*middle.y);
                half3 roll = SAMPLE_TEXTURE2D_LOD(_Eddies,sampler_Eddies,
                    along/float2(151.,119.)+.18*(swell.rg-.5),max(1.5,lod-1.5)).rgb;
                float2 streak = float2(.96*front.x+.28*front.y,.96*front.y-.28*front.x);
                half3 wisp = SAMPLE_TEXTURE2D_LOD(_Eddies,sampler_Eddies,
                    streak/float2(69.,49.)+.105*(roll.gr-.5),max(1.,lod)).rgb;

                // Keep small-scale backscatter on the leading edge of the
                // rolls. In the interior diffuse sky and bank return dominate.
                // Use the public key in each gradient's own frame.
                half2 key = _ValleySun.xz;
                half2 lowKey = half2(.8h*key.x+.6h*key.y,.8h*key.y-.6h*key.x);
                half2 highKey = half2(.6h*key.x-.8h*key.y,.8h*key.x+.6h*key.y);
                half3 density = half3(swell.b,roll.b,wisp.b)-.475h;
                half mass = smoothstep(-.16h,.17h,.83h*density.x+.31h*density.y);
                half fold = smoothstep(-.12h,.15h,.73h*density.y+.45h*density.x);
                half tongue = smoothstep(-.08h,.16h,density.z+.36h*density.y);
                half slope = .36h*dot(swell.rg-.5h,lowKey)+.64h*dot(roll.rg-.5h,highKey);
                half sunward = saturate(.5h-2.8h*slope*RidgeClearAir());
                half rim = 4.0h*fold*(1.0h-fold)*tongue;
                half scatter = (.06h+.23h*mass+.20h*fold)*(.58h+.58h*sunward)
                             + rim*(.055h+.14h*sunward+.08h*forward);
                half3 lee = shade*lerp(half3(.55h,.60h,.61h),half3(1.18h,1.14h,1.08h),mass);
                return half4(lerp(lee,light,scatter),rim);
            }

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
                    max(Coverage(p/_Survey.zw,world.y,localView,farView,surveyInset,commandView,surveyWater,depth),
                        smoothstep(0.,12.,edge));
                half level=1.-smoothstep(.015,.365,abs(ray.y));
                // An observed distant roof still has air between it and the
                // eye. Keep the near field and steep command rays clear.
                half distant=level*smoothstep(48.,142.,depth);
                if(!backdrop && cover.x<.001h && distant<.001h) return 0;
                half unknown=min(cover.x,cover.y);
                int steps = _MistDetail>1.5 ? 10 : _MistDetail>.5 ? 6 : 0;
                float2 wind=float2(-.26,.115)*_MistSeconds;
                half3 daylight=lerp(half3(1,1,1),half3(.26,.36,.52),_RidgeClimate.z);
                // Open sky lights broad folds, especially along the sunward
                // face. Use only the public wind, weather and eye direction.
                half clearAir=RidgeClearAir();
                half grazing=saturate(dot(ray.xz,_ValleySun.xz));
                half forward=grazing*grazing;
                half3 crown=lerp(half3(.166,.211,.252),half3(.235,.224,.196),
                                 clearAir*(.36h+.64h*forward));
                // Both sides of the skyline approach the very same sky ray.
                // Separate blends on opaque banks and on distant terrain used
                // to trace the far silhouettes through the mist at low pitch.
                half3 shade=half3(.052,.074,.088)*daylight;
                half3 earth=shade*half3(.75h,.79h,.78h);
                half skyline=smoothstep(-.24,-.012,ray.y);
                half3 air=shade;
                UNITY_BRANCH if (skyline>0. && _ValleySun.w>.5)
                    air=min(ValleySky(ray),1.);
                half3 cloud=shade;
                UNITY_BRANCH if (unknown>0. && fade<1. && steps>0 && skyline<1.)
                {
                    half3 light=crown*daylight;
                    // Filter the public panorama just as the ground does.
                    // No scene probes, even when a panorama is unavailable.
                    UNITY_BRANCH if (_ValleySun.w>.5)
                    {
                        half3 dome=RidgeFilteredDome(ray,RidgeClearDay());
                        half energy=dot(dome,half3(.2126h,.7152h,.0722h));
                        light=lerp(light,dome*(.55h/(.31h+energy)),.44h);
                    }
                    half4 bank=ClosedBank(eye,ray,wind,shade,light,forward);
                    // The leading wisp rolls onto the authorized shoulder.
                    // Only its light varies. At both ends the ground and
                    // the full bank have a common tangent across the join.
                    half shoulder=smoothstep(0.0h,1.0h,unknown);
                    half lift=shoulder*(1.0h-shoulder)*(2.0h*bank.a-1.0h);
                    cloud=lerp(earth,bank.rgb,shoulder+lift);
                }
                cloud=lerp(cloud,air,skyline);
                // Closed cells and steep direct-to-unknown edges require
                // no surface integral. Only known terrain, distant views
                // and the exterior backdrop receive a clipped volume.
                if(fade==0. && (unknown>=1. || (level==0. && cover.x==unknown)))
                    return half4(cloud,unknown);

                float down = max(-ray.y,.0001);
                float start = max(0.,eye.y-_Top)/down;
                float room = ray.y > 0 ? (_Top-eye.y)/max(ray.y,.0001) :
                    (min(eye.y,_Top)-_WaterLevel)/down;
                float reach = clamp(room,0.,74.+38.*level);
                float surface = clamp(depth-start,0.,reach);
                float3 origin = eye + ray*start;
                float stepLen = reach/max(1.,steps-.5);
                float sightLod = 1.+level;
                half rain = steps>0 && _ValleySun.w>.5 ? _RidgeClimate.x : 0.;
                half3 returnLight = 0;
                UNITY_BRANCH if (rain>0.)
                    returnLight = (RidgeRainLight(ray)-crown*daylight)*RidgeLowAir(-ray.y);
                half diffuseRain = RidgeCloudReturn();
                half4 clipped=0;
                float travel=0;
                [loop] for(int i=0;i<steps;++i)
                {
                    float segment = min(i==0 ? .5*stepLen : stepLen,surface-travel);
                    if(segment<=0. || clipped.a>=.998h) break;
                    float3 at = origin+ray*travel;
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
                    clipped+=half4(tone,1)*((1.-clipped.a)*alpha);
                }
                half3 column=lerp(shade,clipped.rgb/max(clipped.a,.001h),saturate(clipped.a*4));
                half3 physical=lerp(column,air,skyline);
                if(backdrop) return half4(physical,clipped.a);

                // Keep unknown, memory and the visible fraction separate.
                // Only the latter two may be influenced by the surface.
                // Carry the same low, cool light across explored ground.
                // Preserve transmitted terrain contrast and every mask weight.
                half3 memory=lerp(earth,physical,.24h);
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
