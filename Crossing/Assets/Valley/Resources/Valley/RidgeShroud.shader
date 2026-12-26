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
            #include "Atmosphere.hlsl"

            TEXTURE2D(_Sight); SAMPLER(sampler_Sight);
            TEXTURE2D(_Ground); SAMPLER(sampler_Ground);
            TEXTURE2D(_Eddies); SAMPLER(sampler_Eddies);
            CBUFFER_START(UnityPerMaterial)
                float4 _Survey;
                float4 _SightGrid; // active UV extent, unpadded dimensions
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
            // A short taper approaches the solid bank on bare land.
            static const float ShoulderLimit = .78;
            half2 Coverage(float2 uv, float surfaceY, float localView, float commandView, bool surveyWater)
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
                float2 shoulder = ShoulderLimit*smoothstep(.015,.34,wide*strength);
                float2 required = smoothstep(0.,.23,cell);
                float fringe = 0.;
                // Resolve nearby opaque silhouettes above the public grade.
                // A road marking stays in the bank. Only the extra feather
                // inside a currently visible cell can yield to a raised part.
                // Memory and unknown cells have required.x == 1. This
                // adjustment cannot change either of those states.
                UNITY_BRANCH if(localView>0. && required.x<1. && shoulder.x>0.)
                {
                    float grade = SAMPLE_TEXTURE2D_LOD(_Ground,sampler_Ground,uv,0).r;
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
                        const float radius = .88;
                        float2 r = radius/float2(width,height);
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
                        UNITY_BRANCH if(rise>allowance && rise<.04)
                        {
                            float2 dx = float2(1./_SightGrid.z,0.);
                            float2 dz = float2(0.,1./_SightGrid.w);
                            float across = SAMPLE_TEXTURE2D_LOD(_Ground,sampler_Ground,uv+dx,0).r
                                         + SAMPLE_TEXTURE2D_LOD(_Ground,sampler_Ground,uv-dx,0).r;
                            float along = SAMPLE_TEXTURE2D_LOD(_Ground,sampler_Ground,uv+dz,0).r
                                        + SAMPLE_TEXTURE2D_LOD(_Ground,sampler_Ground,uv-dz,0).r;
                            allowance = clamp(grade-.5*min(across,along),allowance,.04-.001);
                        }
                        float bare = (1.-smoothstep(allowance,.04,rise))
                                   * smoothstep(0.,.18,surfaceY-_WaterLevel);
                        UNITY_BRANCH if(bare>0.)
                        {
                            float2 east = SAMPLE_TEXTURE2D_LOD(_Sight,sampler_Sight,tile+float2(r.x,0.),0).rg;
                            float2 west = SAMPLE_TEXTURE2D_LOD(_Sight,sampler_Sight,tile-float2(r.x,0.),0).rg;
                            float2 north = SAMPLE_TEXTURE2D_LOD(_Sight,sampler_Sight,tile+float2(0.,r.y),0).rg;
                            float2 south = SAMPLE_TEXTURE2D_LOD(_Sight,sampler_Sight,tile-float2(0.,r.y),0).rg;
                            float axis = max(max(east.g,west.g),max(north.g,south.g));
                            float rim = max(axis,diagonal);
                            current = min(current,min(min(east.r,west.r),min(north.r,south.r)));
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
                            float interior = all(cell==0.) ? smoothstep(radius,1.,current) : 0.;
                            float dry = smoothstep(.18,.36,min(grade,surfaceY)-_WaterLevel);
                            // Only the overlap of current and unknown in the
                            // broad footprint contributes. Subtract the same
                            // amount from both channels to preserve memory.
                            float overlap = 2.*(1.-wide.x)*min(wide.x,wide.y);
                            contact = land*bare*dry*interior*overlap*min(shoulder.x,shoulder.y);
                        }
                        fringe = land*(1.-required.x)*smoothstep(0.,.01,shoulder.y)*lift;
                        shoulder -= contact;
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
                return lerp(shoulder,1.,required)+fringe;
            }

            // A bank seen almost edge-on scatters the same sky as the valley.
            // Keep it conspicuous from above. Neither the horizon nor the
            // low-detail fallback uses the silhouette depth.
            half3 MistColour(half4 volume, half3 shade, half3 air, half level)
            {
                half3 cloud=lerp(shade,volume.rgb/max(volume.a,.001h),saturate(volume.a*4));
                return lerp(cloud,air,level*(.91h-.32h*volume.a));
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
                float localView=smoothstep(0.,2.,-edge)*(1.-smoothstep(68.,108.,depth));
                half2 cover=backdrop ? half2(0,0) :
                    max(Coverage(p/_Survey.zw,world.y,localView,commandView,surveyWater),smoothstep(0.,12.,edge));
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
                half3 air=shade;
                UNITY_BRANCH if(level>0)
                {
                    half3 horizon=min(ValleySky(ray),1.);
                    air=lerp(horizon,horizon.ggg,.22h);
                }
                half4 column=0;
                half4 clipped=0;
                float travel=0;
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
                    float extinction=thickness*(.185+.067*plume);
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
                    // The two integrals share every sample. Only the one
                    // segment containing the surface can split in two.
                    half4 lightStep=half4(tone,1)*(1.-column.a);
                    if(toSurface>0. && toSurface<segment)
                        clipped=column+lightStep*(1.-exp2(-toSurface*extinction));
                    column+=lightStep*alpha;
                    if(toSurface>=segment) clipped=column;
                }
                half3 cloud=MistColour(column,shade,air,level);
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
